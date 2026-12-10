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
/// The committed <c>fixture-repository-v11</c> bytes
/// ([ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md);
/// NFR-COMP-004, NFR-SEC-001, FR-ARCH-009, FR-MAN-003): format 11 lets a
/// folder's tree name, in key 6, the accounts and groups its files' access
/// lists name by number, and changes nothing else a reader meets. The
/// descriptor names format 11 and requires <c>account-names</c> after format
/// 10's features, so a reader that predates it refuses by name. The file's
/// Linux access ACL grants uid 1001 and gid 1002, and the root tree names
/// exactly those, <c>fixture-user</c> and <c>fixture-group</c>, in key 6's
/// order. Read as the service's restore reads a folder's names, they
/// translate the ACL into the numbers those names have on another machine.
/// Every blob is stamped 9 and every record padded but a full segment, as
/// format 10's are, and every data record's share carries an ephemeral key of
/// its own, as formats 3 to 11 seal it; the index is format 5's, the failure format 7's, a
/// file's runs format 8's, and every file restores byte for byte.
/// </summary>
/// <remarks>Does not establish FR-MAN-017: nothing here deletes a delta.</remarks>
[TestClass]
public sealed class FixtureRepositoryV11Tests : IDisposable
{
    private readonly string _scratch =
        Path.Combine(Path.GetTempPath(), "fbp-fixture-v11-tests", Guid.NewGuid().ToString("n"));

    private static string CommittedFixturePath([CallerFilePath] string sourceFile = "")
    {
        var root = LocateRoot(AppContext.BaseDirectory) ?? LocateRoot(Path.GetDirectoryName(sourceFile));
        Assert.IsNotNull(root);
        return Path.Combine(
            root, "specifications", "repository-format", "conformance", "fixtures", "fixture-repository-v11");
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
        Assert.IsTrue(bootstrap || Directory.Exists(committed), $"The committed v11 fixture is absent at {committed}.");
        if (!Directory.Exists(committed))
        {
            // Bootstrap: materialise the fixture so it can be committed, and
            // fail loudly. A green run must never silently create what it
            // was supposed to read.
            await FixtureRepositoryV11.GenerateAsync(committed, CancellationToken.None);
            Assert.Fail($"The committed v11 fixture was absent and has been generated at {committed} — review and commit it.");
        }

        return committed;
    }

    private static async Task<IndexState> LoadAsync(IObjectStore store)
    {
        using var authority = FixtureRepositoryV11.DeriveAuthority();
        using var loader = new IndexLoader(store, FixtureRepositoryV11.Repo, authority.Credential);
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
    public async Task FixtureRepositoryV11_TheCommittedBytes_DeclareFormatEleven_NameTheAccountsAFilesAclGrants_AndRestore()
    {
        var committed = await CommittedFixtureAsync(bootstrap: true);
        var store = new LocalFileSystemObjectStore(committed);

        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(store, CancellationToken.None);
        Assert.AreEqual(FormatVersions.AccountNames, descriptor.FormatVersion);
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
            ],
            descriptor.RequiredFeatures);

        // Every blob is stamped 9 and no record's header states its length;
        // every record is padded but a full segment, as format 10's are. Each
        // data record's share took an agreement of its own: one blob's
        // agreement is format 12's, and a builder that wrote it here would
        // regenerate a fixture whose shares this would find sharing a key.
        var padded = 0;
        var paddedData = 0;
        var fullSegments = 0;
        var dataRecords = 0;
        var ephemeralKeys = new HashSet<string>(StringComparer.Ordinal);
        using (var authority = FixtureRepositoryV11.DeriveAuthority())
        using (var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, FixtureRepositoryV11.Repo))
        using (var keys = RepositoryKeySet.FromWriteCredential(authority.Credential))
        using (var deriver = new ObjectIdDeriver(keys.ContentIdKey))
        {
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
            {
                var bytes = await ReadAllAsync(store, entry.Key, entry.Length);
                var envelope = BlobEnvelope.Parse(bytes);
                Assert.AreEqual(FormatVersions.UnstatedRecordLengths, envelope.FormatVersion);

                using var reader = await BlobReader.OpenAsync(
                    store, entry.Key, entry.Length, FixtureRepositoryV11.Repo, keys.DeriveClassKey,
                    deriver, CancellationToken.None, opener);
                using var framing = await BlobReader.OpenFramingAsync(
                    store, entry.Key, entry.Length, FixtureRepositoryV11.Repo, keys.DeriveClassKey,
                    deriver, CancellationToken.None, opener);
                foreach (var record in reader.RecordTable)
                {
                    var header = RecordHeader.Parse(
                        bytes.AsSpan((int)record.PhysicalOffset, RecordHeader.Length), FormatVersions.UnstatedRecordLengths);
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

                    if (envelope.BlobClass == BlobClass.Data)
                    {
                        dataRecords++;
                        ephemeralKeys.Add(Convert.ToHexString(
                            bytes,
                            (int)record.PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset,
                            ContentSealing.KeyLength));
                    }
                }
            }
        }

        Assert.AreEqual(4, dataRecords, "fixture.bin's four segments");
        Assert.HasCount(dataRecords, ephemeralKeys, "every record key sealed under an agreement of its own");
        Assert.AreEqual(3, fullSegments, "fixture.bin's three full 64 KiB segments");
        Assert.AreEqual(1, paddedData, "and its last segment, framed raw and padded");
        Assert.IsGreaterThan(paddedData, padded, "every metadata record is padded too");

        // The index is format 5's: its one delta is carried in a checkpoint.
        var state = await LoadAsync(store);
        Assert.IsEmpty(state.Findings);
        Assert.ContainsSingle(Assert.ContainsSingle(state.Checkpoints).Checkpoint.SubsumedDeltas);

        using (var authority = FixtureRepositoryV11.DeriveAuthority())
        {
            using var loader = new IndexLoader(store, FixtureRepositoryV11.Repo, authority.Credential);
            using var catalogue = Catalogue.Catalogue.Open(Path.Combine(_scratch, "catalogue.db"), FixtureRepositoryV11.Repo);
            var report = await new CatalogueRebuilder(loader)
                .RebuildAsync(catalogue, currentGeneration: 0, IndexLoader.GapPatienceGenerations,
                    isSequenceAccountedAsync: null, CancellationToken.None);
            Assert.IsEmpty(report.Findings);
        }

        using var passphrase = FixtureRepositoryV11.CreatePassphrase();
        var (repository, openedAuthority) = await RepositoryLifecycle.OpenForReadAsync(
            store, passphrase, CancellationToken.None);
        using (repository)
        using (openedAuthority)
        {
            Assert.AreEqual(FormatVersions.AccountNames, repository.EffectiveFormatVersion);

            using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store, openedAuthority);
            await reader.LoadBlobsAsync(CancellationToken.None);

            // The root tree's key 6 names exactly the uid and the gid, in
            // key 6's order: by kind, then by number.
            var tree = await RootTreeAsync(reader);
            Assert.IsNotNull(tree.AccountNames);
            SequenceAssert.AreEqual(
                [
                    AccountName.Posix(AccountNameKind.LinuxAccount, 1001, "fixture-user"),
                    AccountName.Posix(AccountNameKind.LinuxGroup, 1002, "fixture-group"),
                ],
                tree.AccountNames);

            // The file's ACL grants exactly the numbers the tree names, and
            // every number any entry of the tree grants is named there.
            List<FileVersionManifest> entries = [];
            foreach (var entry in tree.Entries)
            {
                entries.Add(await ManifestAsync(reader, entry));
            }

            var file = Assert.ContainsSingle(entries.Where(manifest =>
                manifest.EntryKind == EntryKind.File && manifest.ReferenceRuns.Count == 0));
            Assert.AreEqual("fixture.bin", System.Text.Encoding.UTF8.GetString(file.Name.Span));
            CollectionAssert.AreEqual(FixtureRepositoryBuilder.AccessAcl(1001, 1002), AccessAclOf(file));
            SequenceAssert.AreEqual(
                [(AccountNameKind.LinuxAccount, 1001u), (AccountNameKind.LinuxGroup, 1002u)],
                MetadataRules.NumberedAccountsOf(file.Metadata));
            SequenceAssert.AreEqual(
                [.. entries.SelectMany(manifest => MetadataRules.NumberedAccountsOf(manifest.Metadata)).Distinct().Order()],
                tree.AccountNames.Select(name => (name.Kind, name.Number)).ToList());

            // A file's own manifest is unchanged by key 6: its flag and its
            // link form are format 6's, and it restores byte for byte.
            Assert.AreEqual(FileFlagBits.NoDump, file.Metadata.FileFlags);
            Assert.AreEqual(LinkForm.SymbolicLink, file.LinkForm);
            using var restored = new MemoryStream();
            var restore = await new RestoreEngine(reader).RestoreFileAsync(file, restored, CancellationToken.None);
            Assert.IsTrue(restore.Success, restore.FailureDetail);
            SequenceAssert.AreEqual(FixtureRepositoryV11.FileContent(), restored.ToArray());

            // The file of two runs restores through them.
            var runsFile = Assert.ContainsSingle(entries.Where(manifest => manifest.ReferenceRuns.Count > 0));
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
            SequenceAssert.AreEqual(FixtureRepositoryV11.RunsFileContent(), restoredRuns.ToArray());

            var junction = Assert.ContainsSingle(entries.Where(manifest => manifest.EntryKind == EntryKind.Symlink));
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

            var errorRead = await reader.ReadSegmentAsync(snapshot.ErrorManifest!.Value, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, errorRead.Outcome);
            var failure = Assert.ContainsSingle(ErrorManifestCodec.Decode(errorRead.Plaintext!).Failures);
            Assert.AreEqual("fixture.bin", System.Text.Encoding.UTF8.GetString(Assert.ContainsSingle(failure.PathComponents).Span));
            Assert.AreEqual(CaptureFailureReason.IoError, failure.Reason);
            Assert.IsTrue(failure.StandsIn);
        }
    }

    [TestMethod]
    public async Task FixtureRepositoryV11_ItsFoldersNames_TranslateItsFilesAcl_ForAMachineThatDidNotCaptureIt()
    {
        // Read as the service's restore reads a folder's names: the whole
        // chain merged, then the ACL translated by them into the numbers the
        // names have on the target (ADR-0234 §3).
        var store = new LocalFileSystemObjectStore(await CommittedFixtureAsync(bootstrap: false));
        using var passphrase = FixtureRepositoryV11.CreatePassphrase();
        var (repository, authority) = await RepositoryLifecycle.OpenForReadAsync(store, passphrase, CancellationToken.None);
        using (repository)
        using (authority)
        {
            using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store, authority);
            await reader.LoadBlobsAsync(CancellationToken.None);

            var tree = await RootTreeAsync(reader);
            Assert.IsNull(tree.Continuation, "the fixture's root is one manifest, so its head is its whole chain");
            var names = FolderAccountNames.Of(TreeChain.AccountNamesOf([tree]));
            Assert.IsNull(names.Unreadable);
            Assert.AreEqual("fixture-user", names.NameOf(AccountNameKind.LinuxAccount, 1001));
            Assert.AreEqual("fixture-group", names.NameOf(AccountNameKind.LinuxGroup, 1002));
            Assert.IsNull(names.NameOf(AccountNameKind.LinuxGroup, 1001), "an account and a group of one number are apart");

            var file = await ManifestAsync(
                reader,
                tree.Entries.Single(entry => entry.Name.Span.SequenceEqual("fixture.bin"u8)));
            var translated = PosixAclTranslation.Translate(
                AccessAclOf(file),
                names,
                (kind, name) => (kind, name) switch
                {
                    (AccountNameKind.LinuxAccount, "fixture-user") => 2001u,
                    (AccountNameKind.LinuxGroup, "fixture-group") => 2002u,
                    _ => null,
                });

            Assert.IsNull(translated.NotTranslated, translated.Why);
            CollectionAssert.AreEqual(FixtureRepositoryBuilder.AccessAcl(2001, 2002), translated.Value);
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
