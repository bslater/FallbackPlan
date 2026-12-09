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
/// The committed <c>fixture-repository-v10</c> bytes
/// ([ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md);
/// NFR-COMP-004, NFR-SEC-001, FR-ARCH-009): format 10 pads every record a
/// writer frames and changes nothing else a reader meets. The descriptor
/// names format 10 and requires <c>padded-records</c>, so a reader that
/// predates it refuses by name. Every blob is stamped 9, as format 9's are,
/// and no record's header states a length. Every record is stored under
/// <c>zstd-padme-v1</c> at its frame's Padmé length — the metadata records
/// compressed, the file's last segment framed raw — except the file's full
/// segments, whose 64 KiB is left as it is. A record read by its span alone
/// finds its length in its frame, past its padding. The index is format 5's,
/// its delta carried in a checkpoint, the failure format 7's, a file's runs
/// format 8's, and every file restores byte for byte. No tree names an
/// account, since key 6 is format 11's.
/// </summary>
/// <remarks>Does not establish FR-MAN-017: nothing here deletes a delta.</remarks>
[TestClass]
public sealed class FixtureRepositoryV10Tests : IDisposable
{
    private readonly string _scratch =
        Path.Combine(Path.GetTempPath(), "fbp-fixture-v10-tests", Guid.NewGuid().ToString("n"));

    private static string CommittedFixturePath([CallerFilePath] string sourceFile = "")
    {
        var root = LocateRoot(AppContext.BaseDirectory) ?? LocateRoot(Path.GetDirectoryName(sourceFile));
        Assert.IsNotNull(root);
        return Path.Combine(
            root, "specifications", "repository-format", "conformance", "fixtures", "fixture-repository-v10");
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
        Assert.IsTrue(bootstrap || Directory.Exists(committed), $"The committed v10 fixture is absent at {committed}.");
        if (!Directory.Exists(committed))
        {
            // Bootstrap: materialise the fixture so it can be committed, and
            // fail loudly. A green run must never silently create what it
            // was supposed to read.
            await FixtureRepositoryV10.GenerateAsync(committed, CancellationToken.None);
            Assert.Fail($"The committed v10 fixture was absent and has been generated at {committed} — review and commit it.");
        }

        return committed;
    }

    private static async Task<IndexState> LoadAsync(IObjectStore store)
    {
        using var authority = FixtureRepositoryV10.DeriveAuthority();
        using var loader = new IndexLoader(store, FixtureRepositoryV10.Repo, authority.Credential);
        return await loader.LoadAsync(
            currentGeneration: 0, IndexLoader.GapPatienceGenerations, isSequenceAccountedAsync: null, blobState: null,
            CancellationToken.None);
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
        }
    }

    [TestMethod]
    public async Task FixtureRepositoryV10_TheCommittedBytes_DeclareFormatTen_PadEveryRecordButAFullSegment_AndRestore()
    {
        var committed = await CommittedFixtureAsync(bootstrap: true);
        var store = new LocalFileSystemObjectStore(committed);

        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(store, CancellationToken.None);
        Assert.AreEqual(FormatVersions.PaddedRecords, descriptor.FormatVersion);
        Assert.Contains(RepositoryDescriptorCodec.FeatureRelocatableRecords, descriptor.RequiredFeatures);
        Assert.Contains(RepositoryDescriptorCodec.FeatureIndexGenerations, descriptor.RequiredFeatures);
        Assert.Contains(RepositoryDescriptorCodec.FeatureDeltaCheckpoints, descriptor.RequiredFeatures);
        Assert.Contains(RepositoryDescriptorCodec.FeatureFileFlagsAndLinkForms, descriptor.RequiredFeatures);
        Assert.Contains(RepositoryDescriptorCodec.FeatureStandInFailures, descriptor.RequiredFeatures);
        Assert.Contains(RepositoryDescriptorCodec.FeatureReferenceRuns, descriptor.RequiredFeatures);
        Assert.Contains(RepositoryDescriptorCodec.FeatureUnstatedRecordLengths, descriptor.RequiredFeatures);
        Assert.Contains(RepositoryDescriptorCodec.FeaturePaddedRecords, descriptor.RequiredFeatures);

        // Every blob is stamped 9 and no record's header states its length;
        // every record is padded but a full segment, which is left at 64 KiB.
        var padded = 0;
        var paddedData = 0;
        var fullSegments = 0;
        using (var authority = FixtureRepositoryV10.DeriveAuthority())
        using (var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, FixtureRepositoryV10.Repo))
        using (var keys = RepositoryKeySet.FromWriteCredential(authority.Credential))
        using (var deriver = new ObjectIdDeriver(keys.ContentIdKey))
        {
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
            {
                var bytes = await ReadAllAsync(store, entry.Key, entry.Length);
                Assert.AreEqual(FormatVersions.UnstatedRecordLengths, BlobEnvelope.Parse(bytes).FormatVersion);

                using var reader = await BlobReader.OpenAsync(
                    store, entry.Key, entry.Length, FixtureRepositoryV10.Repo, keys.DeriveClassKey,
                    deriver, CancellationToken.None, opener);
                using var framing = await BlobReader.OpenFramingAsync(
                    store, entry.Key, entry.Length, FixtureRepositoryV10.Repo, keys.DeriveClassKey,
                    deriver, CancellationToken.None, opener);
                foreach (var record in reader.RecordTable)
                {
                    var header = RecordHeader.Parse(
                        bytes.AsSpan((int)record.PhysicalOffset, RecordHeader.Length), FormatVersions.UnstatedRecordLengths);
                    Assert.IsFalse(header.StatesLogicalLength);

                    // Read by its span alone, with no footer to say how long
                    // it is: a padded record's frame says, past its padding.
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
                        // Only a full segment is left as it is.
                        Assert.AreEqual(Domain.Profiles.CompressionProfile.None, header.CompressionProfile);
                        Assert.AreEqual(ObjectType.SegmentRecord, record.ObjectType);
                        Assert.AreEqual(64UL * 1024, record.LogicalLength);
                        Assert.AreEqual(64u * 1024, header.StoredLength);
                        fullSegments++;
                    }
                }
            }
        }

        Assert.AreEqual(3, fullSegments, "fixture.bin's three full 64 KiB segments");
        Assert.AreEqual(1, paddedData, "and its last segment, framed raw and padded");
        Assert.IsGreaterThan(paddedData, padded, "every metadata record is padded too");

        // The index is format 5's: its one delta is carried in a checkpoint.
        var state = await LoadAsync(store);
        Assert.IsEmpty(state.Findings);
        Assert.ContainsSingle(Assert.ContainsSingle(state.Checkpoints).Checkpoint.SubsumedDeltas);

        using (var authority = FixtureRepositoryV10.DeriveAuthority())
        {
            using var loader = new IndexLoader(store, FixtureRepositoryV10.Repo, authority.Credential);
            using var catalogue = Catalogue.Catalogue.Open(Path.Combine(_scratch, "catalogue.db"), FixtureRepositoryV10.Repo);
            var report = await new CatalogueRebuilder(loader)
                .RebuildAsync(catalogue, currentGeneration: 0, IndexLoader.GapPatienceGenerations,
                    isSequenceAccountedAsync: null, CancellationToken.None);
            Assert.IsEmpty(report.Findings);
        }

        using var passphrase = FixtureRepositoryV10.CreatePassphrase();
        var (repository, openedAuthority) = await RepositoryLifecycle.OpenForReadAsync(
            store, passphrase, CancellationToken.None);
        using (repository)
        using (openedAuthority)
        {
            Assert.AreEqual(FormatVersions.PaddedRecords, repository.EffectiveFormatVersion);

            using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store, openedAuthority);
            await reader.LoadBlobsAsync(CancellationToken.None);

            List<FileVersionManifest> manifests = [];
            foreach (var record in reader.AllRecords.Where(record => record.ObjectType == ObjectType.FileVersionManifest))
            {
                var read = await reader.ReadSegmentAsync(record.ObjectId, CancellationToken.None);
                Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome);
                manifests.Add(FileVersionManifestCodec.Decode(read.Plaintext!));
            }

            Assert.HasCount(3, manifests);

            // No entry carries an extended attribute, an ACL among them, and
            // the tree below names nobody: key 6 is format 11's (ADR-0234 §5).
            Assert.IsTrue(manifests.All(manifest => manifest.Metadata.ExtendedAttributes.Count == 0));

            var file = manifests.Single(manifest => manifest.EntryKind == EntryKind.File && manifest.ReferenceRuns.Count == 0);
            Assert.AreEqual(FileFlagBits.NoDump, file.Metadata.FileFlags);
            Assert.AreEqual(LinkForm.SymbolicLink, file.LinkForm);
            using var restored = new MemoryStream();
            var restore = await new RestoreEngine(reader).RestoreFileAsync(file, restored, CancellationToken.None);
            Assert.IsTrue(restore.Success, restore.FailureDetail);
            SequenceAssert.AreEqual(FixtureRepositoryV10.FileContent(), restored.ToArray());

            // The file of two runs: its manifest lists them and holds no
            // reference of its own, the first is full and the second ends at
            // the file's length, and the file restores through them.
            var runsFile = manifests.Single(manifest => manifest.ReferenceRuns.Count > 0);
            Assert.AreEqual(FixtureRepositoryBuilder.RunsFileName, System.Text.Encoding.UTF8.GetString(runsFile.Name.Span));
            Assert.HasCount(2, runsFile.ReferenceRuns);
            Assert.IsEmpty(runsFile.SegmentReferences);
            List<ReferenceRun> runs = [];
            await foreach (var run in ReferenceRunReader.ReadAsync(runsFile, reader.ReadReferenceRunAsync, CancellationToken.None))
            {
                runs.Add(run);
            }

            Assert.AreEqual(ReferenceRunCodec.MaxPieces, runs[0].SegmentReferences.Count + runs[0].SparseExtents.Count);
            Assert.AreEqual(runsFile.LogicalLength, runs[1].Start + runs[1].Length);
            using var restoredRuns = new MemoryStream();
            var runsRestore = await new RestoreEngine(reader).RestoreFileAsync(runsFile, restoredRuns, CancellationToken.None);
            Assert.IsTrue(runsRestore.Success, runsRestore.FailureDetail);
            SequenceAssert.AreEqual(FixtureRepositoryV10.RunsFileContent(), restoredRuns.ToArray());

            var junction = manifests.Single(manifest => manifest.EntryKind == EntryKind.Symlink);
            Assert.AreEqual(LinkForm.MountPoint, junction.LinkForm);
            Assert.AreEqual(FileFlagBits.None, junction.Metadata.FileFlags);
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

            var treeRead = await reader.ReadSegmentAsync(snapshot.RootTree, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, treeRead.Outcome);
            Assert.IsNull(
                TreeManifestCodec.Decode(treeRead.Plaintext!).AccountNames,
                "a format-10 tree names nobody, or a format-10 reader refuses it for an unknown key");

            var errorRead = await reader.ReadSegmentAsync(snapshot.ErrorManifest!.Value, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, errorRead.Outcome);
            var failure = Assert.ContainsSingle(ErrorManifestCodec.Decode(errorRead.Plaintext!).Failures);
            Assert.AreEqual("fixture.bin", System.Text.Encoding.UTF8.GetString(Assert.ContainsSingle(failure.PathComponents).Span));
            Assert.AreEqual(CaptureFailureReason.IoError, failure.Reason);
            Assert.IsTrue(failure.StandsIn);
        }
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
