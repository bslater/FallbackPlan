using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A tree publication reading its roots through volume snapshots (ADR-0072
/// Amendment 1, FR-SNP-016): what a volume snapshot holds is what the
/// snapshot captures, under the root's own paths; the snapshot records where the root
/// is declared and the weakest consistency method any root got; a provider
/// that fails takes the backup live and says so; and what was taken is
/// released once, however the publication ends. The publication's result says
/// why its roots were read live, each reason once, which a backup's job says
/// in its detail (FR-SNP-018, ADR-0072 Amendment 6).
/// </summary>
/// <remarks>
/// <para>
/// The provider here is a double, because no mechanism exists yet. Its volume
/// snapshot of a root is another subtree of the fake filesystem, holding what
/// the declared folder held when the volume snapshot was taken: a file since changed, one
/// since deleted, and none of the files made since. Reading the wrong one is
/// therefore visible in what the snapshot holds, not only in which paths
/// were opened.
/// </para>
/// <para>
/// The fake lists folders by their path in the fake, across both walks a run
/// makes, so a declared folder that never appears there was read by neither
/// the count nor the capture.
/// </para>
/// </remarks>
[TestClass]
public sealed class VolumeSnapshotCaptureTests : ArchiveTestHarness
{
    private const int VolumeSnapshotsNotTaken = 2036;
    private const int RootReadLive = 2037;
    private const int VolumeSnapshotsNotReleased = 2038;

    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x72, 16)];

    /// <summary>
    /// What a mechanism would answer, without one: a volume snapshot's path and
    /// a method for each root it has one for, live otherwise, counting what it
    /// takes and releases.
    /// </summary>
    private sealed class FakeVolumeSnapshots : IVolumeSnapshotProvider
    {
        /// <summary>The volume snapshot it takes of each declared root it has one for.</summary>
        public Dictionary<string, (string ReadPath, ConsistencyMethod Method)> Taken { get; } = new(StringComparer.Ordinal);

        /// <summary>Why it reads each declared root named here live.</summary>

        public Dictionary<string, string> LiveBecause { get; } = new(StringComparer.Ordinal);

        public Exception? TakeFailure { get; init; }

        public Exception? ReleaseFailure { get; init; }

        /// <summary>When set, the roots the set answers for, in place of those it was asked about.</summary>
        public Func<IReadOnlyList<ScanRoot>, IReadOnlyList<ScanRoot>>? AnswerFor { get; init; }

        public int Takes { get; private set; }

        public int Releases { get; private set; }

        public ValueTask<VolumeSnapshotSet> TakeAsync(IReadOnlyList<ScanRoot> roots, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Takes++;
            if (TakeFailure is { } failure)
            {
                throw failure;
            }

            var captures = (AnswerFor?.Invoke(roots) ?? roots)
                .Select(root => Taken.TryGetValue(root.Path, out var taken)
                    ? new RootCapture(root with { ReadPath = taken.ReadPath }, taken.Method)
                    : new RootCapture(root, ConsistencyMethod.Live, LiveBecause.GetValueOrDefault(root.Path)))
                .ToList();

            return ValueTask.FromResult(new VolumeSnapshotSet(captures, () =>
            {
                Releases++;
                return ReleaseFailure is { } releaseFailure
                    ? throw releaseFailure
                    : ValueTask.CompletedTask;
            }));
        }
    }

    /// <summary>Runs an action after each step the publication completes.</summary>
    private sealed class AfterEachStep(Action<PublicationStep> action) : IPublicationObserver
    {
        public void AfterStep(PublicationStep completedStep) => action(completedStep);
    }

    private static byte[] Bytes(int length, byte seed)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = (byte)(seed + i * 31);
        }

        return data;
    }

    /// <summary>
    /// A declared folder <c>live</c> as it stands now, and its volume snapshot
    /// <c>frozen</c> as it stood when that was taken.
    /// </summary>
    private static FakeFileSystemSource ChangedSinceTheVolumeSnapshot()
    {
        var source = new FakeFileSystemSource();
        source.AddFile("live/notes.txt", Bytes(4_000, 1));
        source.AddFile("live/made-since.txt", Bytes(1_000, 2));
        source.AddFile("frozen/notes.txt", Bytes(3_000, 3));
        source.AddFile("frozen/deleted-since.txt", Bytes(2_000, 4));
        return source;
    }

    /// <summary>Publishes one job into a fresh archive, projected into <paramref name="catalogue"/>.</summary>
    private async Task<PublishedTreeSnapshot> PublishAsync(
        SnapshotJob job,
        CatalogueDb catalogue,
        IPublicationObserver? observer = null,
        RecordingLogger? log = null,
        CancellationToken cancellationToken = default)
    {
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        return await new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, CreateStore(),
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory, FormatVersions.SealedDataPlane, observer, catalogue, progress: null, logger: log)
            .PublishAsync(job, cancellationToken);
    }

    private CatalogueDb OpenCatalogue(string name = "catalogue") =>
        CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private static SnapshotJob Job(
        FakeFileSystemSource source, IVolumeSnapshotProvider provider, params ScanRoot[] roots) => new()
    {
        Source = source,
        Roots = roots,
        VolumeSnapshots = provider,
        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
        SnapshotId = SnapshotId,
        NowUnixMilliseconds = 1_722_600_000_000,
        DeclaredMaxDurationMs = 3_600_000,
        ExpiryGeneration = 5,
        ClientVersion = "volume-snapshot-tests/1.0",
    };

    private static FakeVolumeSnapshots Taking(string declared, string readPath, ConsistencyMethod method = ConsistencyMethod.FilesystemSnapshot)
    {
        var provider = new FakeVolumeSnapshots();
        provider.Taken[declared] = (readPath, method);
        return provider;
    }

    [TestMethod]
    public async Task ARootReadThroughAVolumeSnapshot_CapturesWhatTheVolumeSnapshotHolds_UnderTheDeclaredRootsPaths()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        using var catalogue = OpenCatalogue();

        await PublishAsync(
            Job(source, Taking("live", "frozen"), new ScanRoot("live")), catalogue);

        var snapshot = Assert.ContainsSingle(catalogue.EnumerateSnapshots()).SnapshotId;

        // The file as the volume snapshot holds it, at the path the declared
        // folder gives it: that length, not today's.
        Assert.AreEqual(3_000UL, catalogue.LookupPath(snapshot.Span, "notes.txt")?.LogicalLength);
        Assert.IsNotNull(catalogue.LookupPath(snapshot.Span, "deleted-since.txt"), "the volume snapshot still holds it");
        Assert.IsNull(catalogue.LookupPath(snapshot.Span, "made-since.txt"), "the volume snapshot never held it");

        Assert.Contains("frozen/notes.txt", source.OpenedPaths);
        Assert.DoesNotContain("live/notes.txt", source.OpenedPaths);
    }

    [TestMethod]
    public async Task BothWalks_ReadTheRootFromTheVolumeSnapshot_AndNeitherReadsWhereItIsDeclared()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        using var catalogue = OpenCatalogue();

        await PublishAsync(
            Job(source, Taking("live", "frozen"), new ScanRoot("live")), catalogue);

        // Counted from the volume snapshot and captured from it: the plan and
        // the capture agree because they read one frozen tree.
        Assert.AreEqual(2, source.ListedFolders.Count(folder => folder == "frozen"));
        Assert.DoesNotContain("live", source.ListedFolders);
    }

    [TestMethod]
    public async Task ThePolicyManifest_RecordsTheRootWhereItIsDeclared_NotWhereItWasRead()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        var published = await new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory, FormatVersions.SealedDataPlane).PublishAsync(
                Job(source, Taking("live", "frozen"), new ScanRoot("live")), CancellationToken.None);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var policyRead = await reader.ReadSegmentAsync(published.PolicyObjectId, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, policyRead.Outcome);

        var root = Assert.ContainsSingle(PolicyManifestCodec.Decode(policyRead.Plaintext!).Roots);
        Assert.AreEqual("live", root.Path);
        Assert.IsNull(root.Label);
    }

    [TestMethod]
    [DataRow(ConsistencyMethod.Vss)]
    [DataRow(ConsistencyMethod.FilesystemSnapshot)]
    public async Task ASnapshotReadThroughAVolumeSnapshot_RecordsItsMethod_InItsManifestAndTheCatalogue(ConsistencyMethod method)
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        using (var catalogue = OpenCatalogue("projected"))
        {
            await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue).PublishAsync(
                    Job(source, Taking("live", "frozen", method), new ScanRoot("live")), CancellationToken.None);

            Assert.AreEqual((byte)method, Assert.ContainsSingle(catalogue.EnumerateSnapshots()).ConsistencyMethod);
        }

        // The manifest itself says so: a catalogue rebuilt from the store
        // alone reads the method from the signed snapshot.
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        using var rebuilt = OpenCatalogue("rebuilt");
        var report = await rebuilder.RebuildAsync(rebuilt, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual((byte)method, Assert.ContainsSingle(rebuilt.EnumerateSnapshots()).ConsistencyMethod);
    }

    [TestMethod]
    public async Task SeveralRoots_OneReadLive_RecordLive_AndTheLiveRootSaysWhy()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        source.AddFile("pics/beach.jpg", Bytes(900, 5));
        var provider = Taking("live", "frozen");
        provider.LiveBecause["pics"] = "on ext4 with no volume manager";
        var log = new RecordingLogger();
        using var catalogue = OpenCatalogue();

        await PublishAsync(
            Job(source, provider, new ScanRoot("live", "Documents"), new ScanRoot("pics", "Photos")), catalogue, log: log);

        var snapshot = Assert.ContainsSingle(catalogue.EnumerateSnapshots());
        Assert.AreEqual((byte)ConsistencyMethod.Live, snapshot.ConsistencyMethod);

        // Each root read as its capture says, under its own label.
        Assert.AreEqual(3_000UL, catalogue.LookupPath(snapshot.SnapshotId.Span, "Documents/notes.txt")?.LogicalLength);
        Assert.IsNotNull(catalogue.LookupPath(snapshot.SnapshotId.Span, "Photos/beach.jpg"));

        var why = Assert.ContainsSingle(record => record.EventId == RootReadLive, log.Records);
        Assert.Contains("on ext4 with no volume manager", why.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ThePublication_SaysWhyItsRootsWereReadLive_EachReasonOnce_InTheRootsOrder()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        source.AddFile("pics/beach.jpg", Bytes(900, 5));
        source.AddFile("music/song.ogg", Bytes(700, 6));
        source.AddFile("films/reel.mkv", Bytes(500, 7));
        source.AddFile("misc/note.txt", Bytes(300, 8));
        var provider = Taking("live", "frozen");
        provider.LiveBecause["pics"] = "no snapshot helper is installed; captures will be live";
        provider.LiveBecause["music"] = "this root is on ext4 with no volume manager; captures will be live";
        provider.LiveBecause["films"] = "no snapshot helper is installed; captures will be live";
        using var catalogue = OpenCatalogue();

        var published = await PublishAsync(
            Job(
                source,
                provider,
                new ScanRoot("live", "Documents"),
                new ScanRoot("pics", "Photos"),
                new ScanRoot("music", "Music"),
                new ScanRoot("films", "Films"),
                new ScanRoot("misc", "Misc")),
            catalogue);

        // The root read through a volume snapshot says nothing, and so does
        // one read live with no reason given.
        SequenceAssert.AreEqual(
            [
                "no snapshot helper is installed; captures will be live",
                "this root is on ext4 with no volume manager; captures will be live",
            ],
            published.ReadLiveBecause);
    }

    [TestMethod]
    public async Task APublicationThatReadEveryRootThroughAVolumeSnapshot_OrLiveWithNoReason_SaysNoReason()
    {
        using var throughOne = OpenCatalogue("through");
        var through = await PublishAsync(
            Job(ChangedSinceTheVolumeSnapshot(), Taking("live", "frozen"), new ScanRoot("live")), throughOne);
        using var liveOne = OpenCatalogue("live");
        var live = await PublishAsync(
            Job(ChangedSinceTheVolumeSnapshot(), LiveCapture.Instance, new ScanRoot("live")), liveOne);

        Assert.IsEmpty(through.ReadLiveBecause);
        Assert.IsEmpty(live.ReadLiveBecause);
    }

    [TestMethod]
    public async Task APublicationWhoseProviderThrew_SaysWhyItWasReadLive()
    {
        var provider = new FakeVolumeSnapshots { TakeFailure = new InvalidOperationException("the helper did not answer") };
        using var catalogue = OpenCatalogue();

        var published = await PublishAsync(Job(ChangedSinceTheVolumeSnapshot(), provider, new ScanRoot("live")), catalogue);

        Assert.AreEqual("the helper did not answer", Assert.ContainsSingle(published.ReadLiveBecause));
    }

    [TestMethod]
    public async Task SeveralRoots_AllReadThroughVolumeSnapshots_RecordTheirMethod()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        source.AddFile("pics/beach.jpg", Bytes(900, 5));
        source.AddFile("pics-frozen/beach.jpg", Bytes(800, 6));
        var provider = Taking("live", "frozen");
        provider.Taken["pics"] = ("pics-frozen", ConsistencyMethod.FilesystemSnapshot);
        using var catalogue = OpenCatalogue();

        await PublishAsync(
            Job(source, provider, new ScanRoot("live", "Documents"), new ScanRoot("pics", "Photos")), catalogue);

        var snapshot = Assert.ContainsSingle(catalogue.EnumerateSnapshots());
        Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, snapshot.ConsistencyMethod);
        Assert.AreEqual(800UL, catalogue.LookupPath(snapshot.SnapshotId.Span, "Photos/beach.jpg")?.LogicalLength);
    }

    [TestMethod]
    public async Task AProviderThatThrowsWhileTaking_TakesTheBackupLive_AndRecordsLive()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var provider = new FakeVolumeSnapshots { TakeFailure = new InvalidOperationException("the helper did not answer") };
        provider.Taken["live"] = ("frozen", ConsistencyMethod.FilesystemSnapshot);
        var log = new RecordingLogger();
        using var catalogue = OpenCatalogue();

        await PublishAsync(
            Job(source, provider, new ScanRoot("live")), catalogue, log: log);

        var snapshot = Assert.ContainsSingle(catalogue.EnumerateSnapshots());
        Assert.AreEqual((byte)ConsistencyMethod.Live, snapshot.ConsistencyMethod);
        Assert.AreEqual(4_000UL, catalogue.LookupPath(snapshot.SnapshotId.Span, "notes.txt")?.LogicalLength);
        Assert.IsNotNull(catalogue.LookupPath(snapshot.SnapshotId.Span, "made-since.txt"));
        Assert.DoesNotContain("frozen", source.ListedFolders);

        var warning = Assert.ContainsSingle(record => record.EventId == VolumeSnapshotsNotTaken, log.Records);
        Assert.Contains("the helper did not answer", warning.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AProviderThatAnswersForOtherRoots_TakesTheBackupLive_AndReleasesWhatItTook()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var provider = new FakeVolumeSnapshots { AnswerFor = _ => [new ScanRoot("elsewhere")] };
        provider.Taken["elsewhere"] = ("frozen", ConsistencyMethod.FilesystemSnapshot);
        var log = new RecordingLogger();
        using var catalogue = OpenCatalogue();

        await PublishAsync(
            Job(source, provider, new ScanRoot("live")), catalogue, log: log);

        Assert.AreEqual((byte)ConsistencyMethod.Live, Assert.ContainsSingle(catalogue.EnumerateSnapshots()).ConsistencyMethod);
        Assert.DoesNotContain("frozen", source.ListedFolders);
        Assert.AreEqual(1, provider.Releases);
        Assert.ContainsSingle(record => record.EventId == VolumeSnapshotsNotTaken, log.Records);
    }

    [TestMethod]
    public async Task ACancelledTake_CancelsTheBackup_RatherThanTakingItLive()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var provider = Taking("live", "frozen");
        using var catalogue = OpenCatalogue();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await PublishAsync(
            Job(source, provider, new ScanRoot("live")), catalogue, cancellationToken: cancelled.Token));

        Assert.IsEmpty(source.ListedFolders, "a cancelled backup walks nothing");
        Assert.IsEmpty(catalogue.EnumerateSnapshots());
    }

    [TestMethod]
    public async Task TheVolumeSnapshots_AreReleasedOnce_AsSoonAsTheCaptureWalkEnds()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var provider = Taking("live", "frozen");
        var releasesByStep = new Dictionary<PublicationStep, int>();
        using var catalogue = OpenCatalogue();

        await PublishAsync(
            Job(source, provider, new ScanRoot("live")),
            catalogue,
            new AfterEachStep(step => releasesByStep[step] = provider.Releases));

        // Held through both walks, and given back before the upload and the
        // index: nothing after the walk reads the roots.
        Assert.AreEqual(0, releasesByStep[PublicationStep.PublishIntent]);
        Assert.AreEqual(1, releasesByStep[PublicationStep.ScanSource]);
        Assert.AreEqual(1, provider.Takes);
        Assert.AreEqual(1, provider.Releases);
    }

    [TestMethod]
    [DataRow(PublicationStep.PublishIntent)]
    [DataRow(PublicationStep.UploadBlobs)]
    public async Task TheVolumeSnapshots_AreReleasedOnce_WhenThePublicationThrows(PublicationStep failingStep)
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var provider = Taking("live", "frozen");
        using var catalogue = OpenCatalogue();
        var observer = new AfterEachStep(step =>
        {
            if (step == failingStep)
            {
                throw new InvalidOperationException("the publication failed here");
            }
        });

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await PublishAsync(
            Job(source, provider, new ScanRoot("live")), catalogue, observer));

        Assert.AreEqual(1, provider.Releases);
    }

    [TestMethod]
    public async Task TheVolumeSnapshots_AreReleasedOnce_WhenThePublicationIsCancelled()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var provider = Taking("live", "frozen");
        using var catalogue = OpenCatalogue();
        using var stop = new CancellationTokenSource();

        // Cancelled once the intent is durable: the volume snapshot is held,
        // the count is done, and the capture walk has not begun.
        var observer = new AfterEachStep(step =>
        {
            if (step == PublicationStep.PublishIntent)
            {
                stop.Cancel();
            }
        });

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await PublishAsync(
            Job(source, provider, new ScanRoot("live")), catalogue, observer, cancellationToken: stop.Token));

        Assert.AreEqual(1, provider.Takes);
        Assert.AreEqual(1, provider.Releases);
        Assert.IsEmpty(catalogue.EnumerateSnapshots());
    }

    [TestMethod]
    public async Task AReleaseThatThrows_LeavesTheBackupPublished()
    {
        var source = ChangedSinceTheVolumeSnapshot();
        var provider = new FakeVolumeSnapshots { ReleaseFailure = new IOException("the volume snapshot would not go") };
        provider.Taken["live"] = ("frozen", ConsistencyMethod.FilesystemSnapshot);
        var log = new RecordingLogger();
        using var catalogue = OpenCatalogue();

        var published = await PublishAsync(
            Job(source, provider, new ScanRoot("live")), catalogue, log: log);

        Assert.AreEqual(2, published.FileCount);
        Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, Assert.ContainsSingle(catalogue.EnumerateSnapshots()).ConsistencyMethod);
        Assert.AreEqual(1, provider.Releases);

        var warning = Assert.ContainsSingle(record => record.EventId == VolumeSnapshotsNotReleased, log.Records);
        Assert.IsInstanceOfType<IOException>(warning.Exception);
    }
}
