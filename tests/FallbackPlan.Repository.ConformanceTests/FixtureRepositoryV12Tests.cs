using System.Runtime.CompilerServices;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// The committed <c>fixture-repository-v12</c> bytes
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md);
/// NFR-COMP-004, NFR-SEC-003, FR-WOR-003, FR-ARCH-009): format 12 seals a
/// data blob's record keys under one key agreement, each record's wrapping
/// key derived with its object, and changes nothing else a reader meets. The
/// descriptor names format 12 and requires <c>blob-sealing-agreements</c>
/// after format 11's features, so a reader that predates it refuses by name.
/// The data blob is stamped 12, and every record's share in it carries the
/// one ephemeral key its writer agreed for the blob; each opens by format
/// 12's derivation with its own object and by no other, and a grant opens
/// them all with one key agreement (Amendment 4). The metadata blob is
/// stamped 9, every record is padded but a full segment, the root tree names
/// the accounts its file's ACL grants as format 11's does, and every file
/// restores byte for byte.
/// </summary>
/// <remarks>Does not establish FR-MAN-017: nothing here deletes a delta.</remarks>
[TestClass]
public sealed class FixtureRepositoryV12Tests : IDisposable
{
    private readonly string _scratch =
        Path.Combine(Path.GetTempPath(), "fbp-fixture-v12-tests", Guid.NewGuid().ToString("n"));

    private static string CommittedFixturePath([CallerFilePath] string sourceFile = "")
    {
        var root = LocateRoot(AppContext.BaseDirectory) ?? LocateRoot(Path.GetDirectoryName(sourceFile));
        Assert.IsNotNull(root);
        return Path.Combine(
            root, "specifications", "repository-format", "conformance", "fixtures", "fixture-repository-v12");
    }

    private static string? LocateRoot(string? start)
    {
        if (string.IsNullOrEmpty(start))
        {
            return null;
        }

        var directory = new DirectoryInfo(start);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FallbackPlan.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName;
    }

    private static async Task<string> CommittedFixtureAsync(bool bootstrap)
    {
        var committed = CommittedFixturePath();
        Assert.IsTrue(bootstrap || Directory.Exists(committed), $"The committed v12 fixture is absent at {committed}.");
        if (!Directory.Exists(committed))
        {
            // Bootstrap: materialise the fixture so it can be committed, and
            // fail loudly. A green run must never silently create what it
            // was supposed to read.
            await FixtureRepositoryV12.GenerateAsync(committed, CancellationToken.None);
            Assert.Fail($"The committed v12 fixture was absent and has been generated at {committed} — review and commit it.");
        }

        return committed;
    }

    private static async Task<IndexState> LoadAsync(IObjectStore store)
    {
        using var authority = FixtureRepositoryV12.DeriveAuthority();
        using var loader = new IndexLoader(store, FixtureRepositoryV12.Repo, authority.Credential);
        return await loader.LoadAsync(
            currentGeneration: 0, IndexLoader.GapPatienceGenerations, isSequenceAccountedAsync: null, blobState: null,
            CancellationToken.None);
    }

    /// <summary>The snapshot's root tree, read through the real reader and decoded by the real codec.</summary>
    private static async Task<TreeManifest> RootTreeAsync(RepositoryReader reader)
    {
        var snapshotRecord = Assert.ContainsSingle(reader.AllRecords.Where(record => record.ObjectType == ObjectType.SnapshotManifest));
        var snapshotRead = await reader.ReadSegmentAsync(snapshotRecord.ObjectId, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, snapshotRead.Outcome);
        var snapshot = SnapshotManifestCodec.Decode(snapshotRead.Plaintext!).Manifest;

        var treeRead = await reader.ReadSegmentAsync(snapshot.RootTree, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, treeRead.Outcome);
        return TreeManifestCodec.Decode(treeRead.Plaintext!);
    }

    private static async Task<FileVersionManifest> ManifestAsync(RepositoryReader reader, TreeEntry entry)
    {
        var read = await reader.ReadSegmentAsync(entry.ObjectId, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome);
        return FileVersionManifestCodec.Decode(read.Plaintext!);
    }

    private static byte[] AccessAclOf(FileVersionManifest manifest) =>
        Assert.ContainsSingle(manifest.Metadata.ExtendedAttributes.Where(attribute =>
            System.Text.Encoding.UTF8.GetString(attribute.Name.Span) == FixtureRepositoryBuilder.AccessAclName))
            .Value.ToArray();

    [TestMethod]
    public async Task FixtureRepositoryV12_TheCommittedBytes_DeclareFormatTwelve_SealADataBlobsKeysUnderOneAgreement_AndRestore()
    {
        var committed = await CommittedFixtureAsync(bootstrap: true);
        var store = new LocalFileSystemObjectStore(committed);

        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(store, CancellationToken.None);
        Assert.AreEqual(FormatVersions.BlobSealingAgreements, descriptor.FormatVersion);
        SequenceAssert.AreEqual<ushort>(
            [
                RepositoryDescriptorCodec.FeatureSealedDataPlane,
                RepositoryDescriptorCodec.FeatureReclaimAuthority,
                RepositoryDescriptorCodec.FeatureRelocatableRecords,
                RepositoryDescriptorCodec.FeatureIndexGenerations,
                RepositoryDescriptorCodec.FeatureDeltaCheckpoints,
                RepositoryDescriptorCodec.FeatureFileFlagsAndLinkForms,
                RepositoryDescriptorCodec.FeatureStandInFailures,
                RepositoryDescriptorCodec.FeatureReferenceRuns,
                RepositoryDescriptorCodec.FeatureUnstatedRecordLengths,
                RepositoryDescriptorCodec.FeaturePaddedRecords,
                RepositoryDescriptorCodec.FeatureAccountNames,
                RepositoryDescriptorCodec.FeatureBlobSealingAgreements,
            ],
            descriptor.RequiredFeatures);

        // The data blob is stamped 12 and the metadata blob 9; no record's
        // header states its length, and every record is padded but a full
        // segment, as format 11's are. Every data record's share carries the
        // blob's one ephemeral key, and opens by format 12's derivation with
        // its own object and not by formats 3 to 11's.
        var padded = 0;
        var paddedData = 0;
        var fullSegments = 0;
        var dataRecords = 0;
        var stamps = new List<(BlobClass Class, ushort Stamp)>();
        var ephemeralKeysByBlob = new List<HashSet<string>>();
        using (var authority = FixtureRepositoryV12.DeriveAuthority())
        using (var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, FixtureRepositoryV12.Repo))
        using (var keys = RepositoryKeySet.FromWriteCredential(authority.Credential))
        using (var deriver = new ObjectIdDeriver(keys.ContentIdKey))
        {
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
            {
                var bytes = await ReadAllAsync(store, entry.Key, entry.Length);
                var envelope = BlobEnvelope.Parse(bytes);
                stamps.Add((envelope.BlobClass, envelope.FormatVersion));

                using var reader = await BlobReader.OpenAsync(
                    store, entry.Key, entry.Length, FixtureRepositoryV12.Repo, keys.DeriveClassKey,
                    deriver, CancellationToken.None, opener);
                using var framing = await BlobReader.OpenFramingAsync(
                    store, entry.Key, entry.Length, FixtureRepositoryV12.Repo, keys.DeriveClassKey,
                    deriver, CancellationToken.None, opener);
                var ephemeralKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var record in reader.RecordTable)
                {
                    var header = RecordHeader.Parse(
                        bytes.AsSpan((int)record.PhysicalOffset, RecordHeader.Length), envelope.FormatVersion);
                    Assert.IsFalse(header.StatesLogicalLength);

                    var read = await framing.ReadRecordAsync(RecordSpan.From(record), CancellationToken.None);
                    Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
                    Assert.AreEqual(record.LogicalLength, (ulong)read.Plaintext!.Length);
                    if (header.CompressionProfile == Domain.Profiles.CompressionProfile.ZstdPadmeV1)
                    {
                        padded++;
                        paddedData += record.ObjectType == ObjectType.SegmentRecord ? 1 : 0;
                        Assert.AreEqual(header.StoredLength, (uint)RecordPadding.Padme(header.StoredLength), "a Padmé length");
                    }
                    else
                    {
                        Assert.AreEqual(Domain.Profiles.CompressionProfile.None, header.CompressionProfile);
                        Assert.AreEqual(ObjectType.SegmentRecord, record.ObjectType);
                        Assert.AreEqual(64UL * 1024, record.LogicalLength);
                        Assert.AreEqual(64u * 1024, header.StoredLength);
                        fullSegments++;
                    }

                    if (envelope.BlobClass != BlobClass.Data)
                    {
                        continue;
                    }

                    dataRecords++;
                    var share = bytes.AsSpan(
                        (int)record.PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset,
                        SealedRecordKey.SealedLength).ToArray();
                    ephemeralKeys.Add(Convert.ToHexString(share, 0, ContentSealing.KeyLength));

                    var contentKey = SealedRecordKey.Open(
                        authority.SealingPrivateKey, share, FixtureRepositoryV12.Repo, record.ObjectId,
                        FormatVersions.BlobSealingAgreements);
                    Assert.HasCount(32, contentKey);
                    Assert.ThrowsExactly<SealedContentException>(
                        () => SealedRecordKey.Open(
                            authority.SealingPrivateKey, share, FixtureRepositoryV12.Repo, record.ObjectId,
                            FormatVersions.UnstatedRecordLengths),
                        "a stamp-12 share opened by the derivation of formats 3 to 11");
                }

                if (envelope.BlobClass == BlobClass.Data)
                {
                    ephemeralKeysByBlob.Add(ephemeralKeys);
                }
            }
        }

        CollectionAssert.AreEquivalent(
            new[] { (BlobClass.Data, FormatVersions.BlobSealingAgreements), (BlobClass.Metadata, FormatVersions.UnstatedRecordLengths) },
            stamps,
            "a format-12 repository stamps its data blobs 12 and its metadata blobs 9");
        Assert.AreEqual(4, dataRecords, "fixture.bin's four segments");
        Assert.HasCount(
            1, Assert.ContainsSingle(ephemeralKeysByBlob), "one agreement sealed every record key of the blob");
        Assert.AreEqual(3, fullSegments, "fixture.bin's three full 64 KiB segments");
        Assert.AreEqual(1, paddedData, "and its last segment, framed raw and padded");
        Assert.IsGreaterThan(paddedData, padded, "every metadata record is padded too");

        // The index is format 5's: its one delta is carried in a checkpoint.
        var state = await LoadAsync(store);
        Assert.IsEmpty(state.Findings);
        Assert.ContainsSingle(Assert.ContainsSingle(state.Checkpoints).Checkpoint.SubsumedDeltas);

        using (var authority = FixtureRepositoryV12.DeriveAuthority())
        {
            using var loader = new IndexLoader(store, FixtureRepositoryV12.Repo, authority.Credential);
            using var catalogue = Catalogue.Catalogue.Open(Path.Combine(_scratch, "catalogue.db"), FixtureRepositoryV12.Repo);
            var report = await new CatalogueRebuilder(loader)
                .RebuildAsync(catalogue, currentGeneration: 0, IndexLoader.GapPatienceGenerations,
                    isSequenceAccountedAsync: null, CancellationToken.None);
            Assert.IsEmpty(report.Findings);
        }

        using var passphrase = FixtureRepositoryV12.CreatePassphrase();
        var (repository, openedAuthority) = await RepositoryLifecycle.OpenForReadAsync(
            store, passphrase, CancellationToken.None);
        using (repository)
        using (openedAuthority)
        {
            Assert.AreEqual(FormatVersions.BlobSealingAgreements, repository.EffectiveFormatVersion);

            using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store, openedAuthority);
            await reader.LoadBlobsAsync(CancellationToken.None);

            // The names are format 11's: the root tree's key 6 names exactly
            // the uid and the gid the file's ACL grants, in key 6's order.
            var tree = await RootTreeAsync(reader);
            Assert.IsNotNull(tree.AccountNames);
            SequenceAssert.AreEqual(
                [
                    AccountName.Posix(AccountNameKind.LinuxAccount, 1001, "fixture-user"),
                    AccountName.Posix(AccountNameKind.LinuxGroup, 1002, "fixture-group"),
                ],
                tree.AccountNames);

            List<FileVersionManifest> entries = [];
            foreach (var entry in tree.Entries)
            {
                entries.Add(await ManifestAsync(reader, entry));
            }

            var file = Assert.ContainsSingle(entries.Where(manifest =>
                manifest.EntryKind == EntryKind.File && manifest.ReferenceRuns.Count == 0));
            Assert.AreEqual("fixture.bin", System.Text.Encoding.UTF8.GetString(file.Name.Span));
            CollectionAssert.AreEqual(FixtureRepositoryBuilder.AccessAcl(1001, 1002), AccessAclOf(file));
            Assert.AreEqual(FileFlagBits.NoDump, file.Metadata.FileFlags);

            // Every file restores byte for byte, its segments' keys opened
            // from shares one agreement sealed.
            using var restored = new MemoryStream();
            var restore = await new RestoreEngine(reader).RestoreFileAsync(file, restored, CancellationToken.None);
            Assert.IsTrue(restore.Success, restore.FailureDetail);
            SequenceAssert.AreEqual(FixtureRepositoryV12.FileContent(), restored.ToArray());

            var runsFile = Assert.ContainsSingle(entries.Where(manifest => manifest.ReferenceRuns.Count > 0));
            Assert.AreEqual(FixtureRepositoryBuilder.RunsFileName, System.Text.Encoding.UTF8.GetString(runsFile.Name.Span));
            Assert.HasCount(2, runsFile.ReferenceRuns);
            using var restoredRuns = new MemoryStream();
            var runsRestore = await new RestoreEngine(reader).RestoreFileAsync(runsFile, restoredRuns, CancellationToken.None);
            Assert.IsTrue(runsRestore.Success, runsRestore.FailureDetail);
            SequenceAssert.AreEqual(FixtureRepositoryV12.RunsFileContent(), restoredRuns.ToArray());

            var junction = Assert.ContainsSingle(entries.Where(manifest => manifest.EntryKind == EntryKind.Symlink));
            Assert.AreEqual(LinkForm.MountPoint, junction.LinkForm);
            Assert.AreEqual(
                FixtureRepositoryBuilder.JunctionTarget,
                System.Text.Encoding.UTF8.GetString(junction.LinkTarget!.Value.Span));

            // The snapshot is partial, and its one failure names the file
            // the tree holds, saying what stands there is what the snapshot
            // before held.
            var snapshotRecord = Assert.ContainsSingle(reader.AllRecords.Where(record => record.ObjectType == ObjectType.SnapshotManifest));
            var snapshotRead = await reader.ReadSegmentAsync(snapshotRecord.ObjectId, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, snapshotRead.Outcome);
            var snapshot = SnapshotManifestCodec.Decode(snapshotRead.Plaintext!).Manifest;
            Assert.AreEqual((byte)2, snapshot.CaptureStatus);
            var errorRead = await reader.ReadSegmentAsync(snapshot.ErrorManifest!.Value, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, errorRead.Outcome);
            var failure = Assert.ContainsSingle(ErrorManifestCodec.Decode(errorRead.Plaintext!).Failures);
            Assert.IsTrue(failure.StandsIn);
        }
    }

    [TestMethod]
    public async Task FixtureRepositoryV12_ADataRecordsShare_OpensForItsOwnObjectAlone()
    {
        // The object is in the derivation as well as in the associated data,
        // so a share presented for another record of the blob, which carries
        // the same ephemeral key, opens to nothing (05 §2.2).
        var store = new LocalFileSystemObjectStore(await CommittedFixtureAsync(bootstrap: false));
        using var authority = FixtureRepositoryV12.DeriveAuthority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, FixtureRepositoryV12.Repo);
        using var keys = RepositoryKeySet.FromWriteCredential(authority.Credential);
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);

        var data = Assert.ContainsSingle(await ListAsync(store, "blobs/data/"));
        var bytes = await ReadAllAsync(store, data.Key, data.Length);
        using var reader = await BlobReader.OpenAsync(
            store, data.Key, data.Length, FixtureRepositoryV12.Repo, keys.DeriveClassKey,
            deriver, CancellationToken.None, opener);
        var first = reader.RecordTable[0];
        var second = reader.RecordTable[1];
        var share = bytes.AsSpan(
            (int)first.PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset,
            SealedRecordKey.SealedLength).ToArray();

        _ = SealedRecordKey.Open(
            authority.SealingPrivateKey, share, FixtureRepositoryV12.Repo, first.ObjectId, FormatVersions.BlobSealingAgreements);
        Assert.ThrowsExactly<SealedContentException>(() => SealedRecordKey.Open(
            authority.SealingPrivateKey, share, FixtureRepositoryV12.Repo, second.ObjectId, FormatVersions.BlobSealingAgreements));

        // A reader that holds no envelope opens it by either derivation, and
        // learns from the one that opens it that its container is stamped 12.
        _ = SealedRecordKey.OpenUnderEitherDerivation(
            authority.SealingPrivateKey, share, FixtureRepositoryV12.Repo, first.ObjectId, out var underBlobAgreement);
        Assert.IsTrue(underBlobAgreement);
    }

    [TestMethod]
    public async Task FixtureRepositoryV12_TheDataBlobsRecords_OpenUnderOneKeyAgreement()
    {
        // The four records' shares carry the blob's one ephemeral key, and a
        // grant reading them keeps the agreement it makes for the first
        // (ADR-0235 Amendment 4): one X25519 agreement opens all four.
        var store = new LocalFileSystemObjectStore(await CommittedFixtureAsync(bootstrap: false));
        using var authority = FixtureRepositoryV12.DeriveAuthority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, FixtureRepositoryV12.Repo);
        using var keys = RepositoryKeySet.FromWriteCredential(authority.Credential);
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);

        var data = Assert.ContainsSingle(await ListAsync(store, "blobs/data/"));
        using var reader = await BlobReader.OpenAsync(
            store, data.Key, data.Length, FixtureRepositoryV12.Repo, keys.DeriveClassKey,
            deriver, CancellationToken.None, opener);
        using var framing = await BlobReader.OpenFramingAsync(
            store, data.Key, data.Length, FixtureRepositoryV12.Repo, keys.DeriveClassKey,
            deriver, CancellationToken.None, opener);
        Assert.HasCount(4, reader.RecordTable);
        foreach (var record in reader.RecordTable)
        {
            var read = await framing.ReadRecordAsync(RecordSpan.From(record), CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        }

        Assert.AreEqual(1L, opener.AgreementsMade);
    }

    private static async Task<List<ObjectEntry>> ListAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var entries = new List<ObjectEntry>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            entries.Add(entry);
        }

        return entries;
    }

    private static async Task<byte[]> ReadAllAsync(LocalFileSystemObjectStore store, ObjectKey key, long length)
    {
        using var read = await store.OpenReadAsync(key, new ObjectRange(0, length), CancellationToken.None);
        using var memory = new MemoryStream();
        await read.Content!.CopyToAsync(memory, CancellationToken.None);
        return memory.ToArray();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }
}
