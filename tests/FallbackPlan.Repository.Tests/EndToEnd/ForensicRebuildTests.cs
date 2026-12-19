using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository.Tests.EndToEnd;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;
using FallbackPlan.TestSupport;
using FallbackPlan.Filesystem;

/// <summary>
/// E2/E3/E4 (specification 07 §10, 05 §8, 06 §4.2; FR-MAN-009/010/011/012/014,
/// FR-RST-002; NFR-PERF-015, NFR-REL-003/006): forensic rebuild succeeds with every index
/// object deleted, a targeted recovery stops without a whole-repository
/// scan, the scan leaves every store byte identical, and the whole-file
/// hash catches assembly corruption that per-record verification cannot.
/// </summary>
[TestClass]
public sealed class ForensicRebuildTests : ArchiveTestHarness
{
    private async Task<(byte[] Data, PublishedSnapshot Published, RepositoryKeySet Keys, RepositoryWriteCredential Credential, Storage.Local.LocalFileSystemObjectStore Store)>
        PublishAsync(int regions = 6)
    {
        var data = BuildTestFile(regions: regions);
        var store = CreateStore();
        var keys = CreateKeys();
        var credential = CreateCredential();

        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new FallbackPlan.Repository.Index.WriterSequence(
                new FallbackPlan.Repository.Index.FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        using var source = new MemoryStream(data);
        var published = await orchestrator.PublishAsync(
            new BackupJob(
                source,
                "report.bin"u8.ToArray(),
                Enumerable.Repeat((byte)0x22, 16).ToArray(),
                Enumerable.Repeat((byte)0x33, 16).ToArray(),
                Enumerable.Repeat((byte)0x11, 16).ToArray(),
                1_722_600_000_000, 3_600_000, 5, "tests/1.0"),
            CancellationToken.None);

        return (data, published, keys, credential, store);
    }

    private string[] AllStoreFiles() =>
        [.. Directory.EnumerateFiles(StoreRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

    private byte[] StoreFingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in AllStoreFiles())
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(file));
            hash.AppendData(File.ReadAllBytes(file));
        }

        var digest = new byte[32];
        hash.GetHashAndReset(digest);
        return digest;
    }

    [TestMethod]
    public async Task ForensicRebuild_EveryIndexObjectDeleted_StillRestoresTheSnapshot()
    {
        var (data, _, keys, credential, store) = await PublishAsync();
        using var _keys = keys;
        using var _credential = credential;

        // The E2 premise: EVERY index object is gone.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        var fingerprintBefore = StoreFingerprint();

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var catalogue = Catalogue.Open(Path.Combine(SpoolDirectory, "forensic.db"), Repo);

        var report = await rebuilder.RebuildAsync(
            catalogue,
            new ForensicTarget.Snapshot(Enumerable.Repeat((byte)0x11, 16).ToArray()),
            CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied, string.Join("; ", report.Findings.Select(finding => finding.Detail)));

        // E3: the scan is read-only — every store byte identical.
        SequenceAssert.AreEqual(fingerprintBefore, StoreFingerprint());

        // Restore through the graph the rebuild located.
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        var snapshotBytes = await ReadSnapshotStandaloneAsync(store, keys);
        var decoded = SnapshotManifestCodec.Decode(snapshotBytes);
        var treeRead = await reader.ReadSegmentAsync(decoded.Manifest.RootTree, CancellationToken.None);
        var tree = TreeManifestCodec.Decode(treeRead.Plaintext!);
        var manifestRead = await reader.ReadSegmentAsync(tree.Entries[0].ObjectId, CancellationToken.None);
        var manifest = FileVersionManifestCodec.Decode(manifestRead.Plaintext!);

        using var restored = new MemoryStream();
        var restore = await new RestoreEngine(reader).RestoreFileAsync(manifest, restored, CancellationToken.None);

        Assert.IsTrue(restore.Success, restore.FailureDetail);
        SequenceAssert.AreEqual(data, restored.ToArray());
    }

    /// <summary>
    /// A rebuild is complete per <b>record</b>, not per blob. The catalogue's
    /// delta ledger is unique on (writer, sequence) and every record of a blob
    /// shares the blob's counter, so a rebuild that filed one synthetic delta
    /// per record had each after the first taken for a re-application of the
    /// first and dropped — reporting a satisfied target over an index holding
    /// one record per blob. Found by [ADR-0025](../../../docs/adr/0025-compaction-reseals-records.md)
    /// exit criterion 9.
    /// </summary>
    [TestMethod]
    public async Task ForensicRebuild_ABlobHoldingSeveralRecords_IndexesEveryOneOfThem()
    {
        var (_, _, keys, credential, store) = await PublishAsync(regions: 16);
        using var _keys = keys;
        using var _credential = credential;

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var catalogue = Catalogue.Open(Path.Combine(SpoolDirectory, "per-record.db"), Repo);
        await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        var blobs = reader.Blobs.ToList();
        Assert.IsGreaterThan(
            1,
            blobs.Max(blob => blob.Records.Count),
            "every blob held one record, so this case cannot see the defect it exists for");

        foreach (var (_, blobId, records) in blobs)
        {
            foreach (var record in records)
            {
                Assert.IsNotNull(
                    catalogue.ResolveLocation(record.ObjectId),
                    $"record {record.ObjectId} of blob {blobId} was lost by the rebuild");
            }
        }
    }

    [TestMethod]
    public async Task ForensicRebuild_TargetedAtOneSnapshot_StopsBeforeScanningEveryDataBlob()
    {
        var (_, published, keys, credential, store) = await PublishAsync(regions: 16);
        using var _keys = keys;
        using var _credential = credential;

        var totalDataBlobs = Directory
            .EnumerateFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories)
            .Count();
        Assert.IsTrue(totalDataBlobs > 2, "the scenario needs several data blobs to make targeting observable");

        // The target is taken from the first blob the scan will reach, not
        // from the first segment of the file. Which blob holds segment 0
        // depends on which concurrent worker sealed first, and the scan order
        // is by store key — keyed, so effectively unrelated to write order.
        // Asserting "fewer than all" against an arbitrary target therefore
        // fails whenever it lands in the last blob enumerated, about one run
        // in `totalDataBlobs`, and it did: the suite went red under whole-
        // solution load and green on its own.
        //
        // Pinning the target to the first blob makes the claim exact instead
        // of probabilistic — one blob scanned, not merely "not all of them" —
        // which is the stronger statement NFR-PERF-015 actually wants.
        var target = await FirstSegmentInScanOrderAsync(store, keys);

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var catalogue = Catalogue.Open(Path.Combine(SpoolDirectory, "targeted.db"), Repo);

        var report = await rebuilder.RebuildAsync(
            catalogue,
            new ForensicTarget.Objects(new HashSet<Domain.Identifiers.ObjectId> { target }),
            CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual(1, report.DataBlobsScanned,
            $"targeting must stop at the blob that satisfies it, of {totalDataBlobs} data blobs");
        Assert.IsNotNull(catalogue.ResolveLocation(target));
    }

    /// <summary>
    /// A segment object living in the first data blob the forensic scan
    /// reaches — the store enumerates <c>blobs/data/</c> in key order and the
    /// rebuilder walks it in that order.
    /// </summary>
    private static async Task<Domain.Identifiers.ObjectId> FirstSegmentInScanOrderAsync(
        Storage.Local.LocalFileSystemObjectStore store, RepositoryKeySet keys)
    {
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse("blobs/data/"), ListOptions.Default, CancellationToken.None))
        {
            var metadata = await store.GetMetadataAsync(entry.Key, CancellationToken.None);

            if (!metadata.Found)
            {
                continue;
            }

            using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
            using var reader = await FallbackPlan.Repository.Packing.BlobReader.OpenAsync(
                store, entry.Key, metadata.Metadata!.Length, Repo, keys.DeriveClassKey, deriver,
                CancellationToken.None);

            foreach (var record in reader.RecordTable)
            {
                if (record.ObjectType == ObjectType.SegmentRecord)
                {
                    return record.ObjectId;
                }
            }
        }

        throw new InvalidOperationException("no data blob carries a segment record");
    }

    [TestMethod]
    public async Task ForensicRebuild_ADataBlobIsDeleted_SurfacesAMissingBlobFinding()
    {
        var (_, _, keys, credential, store) = await PublishAsync();
        using var _keys = keys;
        using var _credential = credential;

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var catalogue = Catalogue.Open(Path.Combine(SpoolDirectory, "missing.db"), Repo);

        var report = await rebuilder.RebuildAsync(
            catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        // Every segment the snapshot references is now missing — each is a
        // distinctly named MissingBlob finding, not a generic failure.
        Assert.IsFalse(report.TargetSatisfied);
        Assert.Contains(finding => finding.Kind == DamageKind.MissingBlob, report.Findings);
        Assert.Contains(finding => finding.Kind == DamageKind.MissingBlob, catalogue.Findings());
    }

    [TestMethod]
    public async Task ForensicRebuild_AFooterIsCorrupted_ScopesTheFindingAndContinuesScanning()
    {
        var (_, _, keys, credential, store) = await PublishAsync();
        using var _keys = keys;
        using var _credential = credential;

        // Corrupt one data blob's footer region (truncate its locator).
        var victim = Directory
            .EnumerateFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .First();
        var bytes = await File.ReadAllBytesAsync(victim);
        await File.WriteAllBytesAsync(victim, bytes[..^16]);

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var catalogue = Catalogue.Open(Path.Combine(SpoolDirectory, "corrupt.db"), Repo);

        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.Contains(finding => finding.Kind == DamageKind.CorruptRecord, report.Findings);

        // The blob's own reason follows its key; the locator it read is the
        // truncated blob's last bytes, so the offset it names is whatever
        // they hold.
        var key = Path.GetRelativePath(StoreRoot, victim).Replace(Path.DirectorySeparatorChar, '/');
        StringAssert.Matches(
            report.Findings.First(finding => finding.Kind == DamageKind.CorruptRecord).Detail,
            new System.Text.RegularExpressions.Regex(
                "^Blob object '" + System.Text.RegularExpressions.Regex.Escape(key) + "': Footer offset [0-9]+ does not fall inside "
                + "a [0-9]+-byte blob — the locator is damaged \\(specification 05 §4\\)\\.$"));

        // Corruption is local (04 §7): the other blobs' records still indexed.
        Assert.IsTrue(report.RecordsIndexed > 0);
    }

    [TestMethod]
    public async Task ForensicRebuild_ASnapshotThatFailsAuthentication_IsAFindingNamingIt()
    {
        var (_, _, keys, credential, store) = await PublishAsync();
        using var _keys = keys;
        using var _credential = credential;
        var (key, path) = await OnlySnapshotAsync(store);
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes);

        var finding = await OnlyCorruptRecordAsync(store, credential);

        Assert.AreEqual($"Snapshot object '{key}' failed authentication.", finding.Detail);
    }

    [TestMethod]
    public async Task ForensicRebuild_ASnapshotThatIsNoRecord_IsAFindingSayingWhy()
    {
        var (_, _, keys, credential, store) = await PublishAsync();
        using var _keys = keys;
        using var _credential = credential;
        var (key, path) = await OnlySnapshotAsync(store);
        byte[] garbage = [.. "not a record"u8];
        await File.WriteAllBytesAsync(path, garbage);
        var why = Assert.ThrowsExactly<Repository.Format.Records.RecordFormatException>(
            () => Repository.Format.Records.StandaloneRecordFraming.Parse(garbage)).Message;

        var finding = await OnlyCorruptRecordAsync(store, credential);

        Assert.AreEqual($"Snapshot object '{key}': {why}", finding.Detail);
    }

    private async Task<(string Key, string Path)> OnlySnapshotAsync(Storage.Local.LocalFileSystemObjectStore store)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("snapshots/"), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        var key = Assert.ContainsSingle(keys);
        return (key, Path.Combine(StoreRoot, key.Replace('/', Path.DirectorySeparatorChar)));
    }

    private async Task<DamageFinding> OnlyCorruptRecordAsync(
        Storage.Local.LocalFileSystemObjectStore store, RepositoryWriteCredential credential)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var catalogue = Catalogue.Open(Path.Combine(SpoolDirectory, "snapshot.db"), Repo);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
        return Assert.ContainsSingle(report.Findings.Where(finding => finding.Kind == DamageKind.CorruptRecord));
    }

    [TestMethod]
    public async Task Restore_SegmentsAreAssembledWrongThoughEveryTagPasses_IsCaughtByTheWholeFileHash()
    {
        var (data, published, keys, credential, store) = await PublishAsync();
        using var _keys = keys;
        using var _credential = credential;

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        // Build a manifest whose references SWAP the object ids of two
        // same-length segments: coverage validates, every AEAD tag passes,
        // every record's content identifier is truthful — and the file is
        // still wrong. Only the whole-file hash can say so (06 §4.2's "the
        // two check different things and both are required").
        var references = published.Archive.SegmentReferences.ToArray();
        var first = Array.FindIndex(references, r => r.LogicalLength == references[0].LogicalLength);
        var second = Array.FindIndex(
            references, first + 1,
            r => r.LogicalLength == references[first].LogicalLength && r.ObjectId != references[first].ObjectId);
        Assert.IsTrue(second > first, "the scenario needs two same-length segments with different content");

        (references[first], references[second]) = (
            references[first] with { ObjectId = references[second].ObjectId },
            references[second] with { ObjectId = references[first].ObjectId });

        var forged = new FileVersionManifest
        {
            EntryKind = EntryKind.File,
            Name = "forged.bin"u8.ToArray(),
            NameNormalisation = NameNormalisation.Unknown,
            LogicalLength = (ulong)data.Length,
            SegmentReferences = references,
            WholeFileHash = SHA256.HashData(data),
            SegmentationProfile = 0x0001,
        };

        using var verify = new VerifyEngine(Repo, keys, store);
        var result = await verify.VerifyFileAsync(forged, reader, CancellationToken.None);

        Assert.IsFalse(result.Ok);
        Assert.IsNotNull(result.Detail);
        Assert.Contains("whole_file_hash", result.Detail, StringComparison.Ordinal);

        // The restore engine refuses the same forgery before emitting a byte.
        using var destination = new MemoryStream();
        var restore = await new RestoreEngine(reader).RestoreFileAsync(forged, destination, CancellationToken.None);

        Assert.IsFalse(restore.Success);
        Assert.AreEqual(0, destination.Length);
    }

    [TestMethod]
    public async Task Verify_AnIntactBlobAndASilentlyAlteredOne_PassesTheFirstAndCatchesTheSecondAtLevelTwo()
    {
        var (_, published, keys, credential, store) = await PublishAsync();
        using var _keys = keys;
        using var _credential = credential;

        var blob = published.Archive.Blobs[0];
        using var verify = new VerifyEngine(Repo, keys, store);

        foreach (var level in new[] { VerifyLevel.LocatorAndFooter, VerifyLevel.FooterAndDigest, VerifyLevel.EveryRecord })
        {
            var result = await verify.VerifyBlobAsync(blob.StoreKey, blob.Length, level, CancellationToken.None);
            Assert.IsTrue(result.Ok, $"{level}: {result.Detail}");
        }

        // Flip one ciphertext byte: level 1 still passes (the footer is
        // intact), level 2 catches the alteration without any decryption.
        var path = Path.Combine(StoreRoot, blob.StoreKey.Value.Replace('/', Path.DirectorySeparatorChar));
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[100] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes);

        var level1 = await verify.VerifyBlobAsync(blob.StoreKey, blob.Length, VerifyLevel.LocatorAndFooter, CancellationToken.None);
        var level2 = await verify.VerifyBlobAsync(blob.StoreKey, blob.Length, VerifyLevel.FooterAndDigest, CancellationToken.None);

        Assert.IsTrue(level1.Ok, "structural checks cannot see a body flip — that is what level 2 is for");
        Assert.IsFalse(level2.Ok);
    }

    [TestMethod]
    public async Task ForensicRebuild_ATreeSnapshot_RepopulatesThePathTables()
    {
        // A multi-directory tree snapshot, then a forensic rebuild into a
        // fresh catalogue: `ls` must work from footers alone (wave T2 —
        // the v2 tables are part of what "rebuilt" means).
        var treeSource = new FakeFileSystemSource();
        treeSource.AddFile("docs/inner/deep.bin", [1, 2, 3, 4]);
        treeSource.AddFile("docs/top.bin", [5, 6, 7]);
        treeSource.AddFile("root.bin", [8, 9]);

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new Repository.Index.WriterSequence(
                new Repository.Index.FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence-tree.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = treeSource,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0x77, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-tests/1.0",
            },
            CancellationToken.None);

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var catalogue = Catalogue.Open(Path.Combine(SpoolDirectory, "forensic-tree.db"), Repo);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);

        var snapshotId = Enumerable.Repeat((byte)0x77, 16).ToArray();
        var snapshot = Assert.ContainsSingle(row => row.SnapshotId.Span.SequenceEqual(snapshotId), catalogue.EnumerateSnapshots());
        Assert.AreEqual(1, snapshot.SignatureState);
        Assert.AreEqual(1_722_600_000_000ul, snapshot.CapturedAt);

        SequenceAssert.AreEqual(
            ["docs", "root.bin"],
            catalogue.ListDirectory(snapshotId, string.Empty).Select(entry => entry.Path));
        SequenceAssert.AreEqual(
            ["docs/inner", "docs/top.bin"],
            catalogue.ListDirectory(snapshotId, "docs").Select(entry => entry.Path));

        var deep = catalogue.LookupPath(snapshotId, "docs/inner/deep.bin");
        Assert.IsNotNull(deep);
        Assert.AreEqual(4ul, deep!.LogicalLength);
        Assert.IsNotNull(deep.ModifiedAt);
        Assert.IsNull(deep.IdentityDevice); // identity is never durable (02 §2)
    }

    private static async Task<byte[]> ReadSnapshotStandaloneAsync(Storage.Local.LocalFileSystemObjectStore store, RepositoryKeySet keys)
    {
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("snapshots/"), ListOptions.Default, CancellationToken.None))
        {
            using var read = await store.OpenReadAsync(entry.Key, range: null, CancellationToken.None);
            using var memory = new MemoryStream();
            await read.Content!.CopyToAsync(memory);

            var record = Repository.Format.Records.StandaloneRecordFraming.Parse(memory.ToArray());
            var metadataKey = keys.DeriveClassKey(BlobClass.Metadata, record.KeyGeneration);
            Assert.IsTrue(Repository.Packing.StandaloneRecordCipher.TryOpen(
                record, Repo, metadataKey, out var plaintext));
            return plaintext;
        }

        throw new InvalidOperationException("No snapshot object found.");
    }
}
