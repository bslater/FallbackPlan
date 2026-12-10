using System.Runtime.CompilerServices;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// The engine's seam for capture through a volume snapshot (ADR-0072
/// Amendment 1, FR-SNP-016): what a provider answers for a publication's roots,
/// the one consistency method several roots record, the release that ends a
/// set, and the walk reading each root from where its capture names, told
/// where the root is declared where that is elsewhere (Amendment 4).
/// </summary>
/// <remarks>
/// Nothing here takes a volume snapshot. What is held is the part every
/// mechanism leans on: a root read through a volume snapshot is walked from
/// its path and still named by its own, and a set never records a stronger
/// method than its weakest root got.
/// </remarks>
[TestClass]
public sealed class VolumeSnapshotSetTests
{
    private static readonly ScanRoot Documents = new("/home/someone/Documents", "Documents");
    private static readonly ScanRoot Photos = new("/srv/photos", "Photos");

    [TestMethod]
    public void TheFloor_OfRootsOneOfWhichWasReadLive_IsLive()
    {
        // The live root is neither first nor last, so a floor that read one
        // end of the list would not find it.
        Assert.AreEqual(
            ConsistencyMethod.Live,
            ConsistencyFloor.Of([ConsistencyMethod.FilesystemSnapshot, ConsistencyMethod.Live, ConsistencyMethod.FilesystemSnapshot]));
    }

    [TestMethod]
    [DataRow(ConsistencyMethod.Vss)]
    [DataRow(ConsistencyMethod.FilesystemSnapshot)]
    public void TheFloor_OfRootsAllReadThroughVolumeSnapshots_IsTheirMethod(ConsistencyMethod method)
    {
        Assert.AreEqual(method, ConsistencyFloor.Of([method]));
        Assert.AreEqual(method, ConsistencyFloor.Of([method, method]));
    }

    [TestMethod]
    public void ASetOfRootsOneOfWhichWasReadLive_RecordsLive()
    {
        var set = new VolumeSnapshotSet(
        [
            new RootCapture(Documents with { ReadPath = "/run/volume-snapshot/Documents" }, ConsistencyMethod.FilesystemSnapshot),
            new RootCapture(Photos, ConsistencyMethod.Live, "on a volume that offers no snapshot"),
        ]);

        Assert.AreEqual(ConsistencyMethod.Live, set.ConsistencyMethod);
    }

    [TestMethod]
    public void ALiveSet_ReadsEveryRootWhereItIsDeclared_AndSaysWhy()
    {
        var set = VolumeSnapshotSet.Live([Documents, Photos], "the provider failed");

        Assert.AreEqual(ConsistencyMethod.Live, set.ConsistencyMethod);
        Assert.HasCount(2, set.Roots);
        foreach (var capture in set.Roots)
        {
            Assert.AreEqual(capture.Root.Path, capture.Root.ReadPath);
            Assert.AreEqual(ConsistencyMethod.Live, capture.Method);
            Assert.AreEqual("the provider failed", capture.LiveBecause);
        }

        SequenceAssert.AreEqual([Documents, Photos], set.ScanRoots);
    }

    [TestMethod]
    public async Task TheLiveProvider_ReadsEveryRootWhereItIsDeclared_AndRecordsLive()
    {
        await using var set = await LiveCapture.Instance.TakeAsync([Documents, Photos], CancellationToken.None);

        Assert.AreEqual(ConsistencyMethod.Live, set.ConsistencyMethod);
        SequenceAssert.AreEqual([Documents, Photos], set.ScanRoots);
        Assert.IsTrue(set.Roots.All(capture => capture.LiveBecause is null), "the live provider took no volume snapshot, and gives no reason");
    }

    [TestMethod]
    public async Task ASet_ReleasesWhatItTook_ExactlyOnce()
    {
        var releases = 0;
        var set = new VolumeSnapshotSet(
            [new RootCapture(Documents with { ReadPath = "/run/volume-snapshot/Documents" }, ConsistencyMethod.FilesystemSnapshot)],
            () =>
            {
                releases++;
                return ValueTask.CompletedTask;
            });

        await set.DisposeAsync();
        await set.DisposeAsync();

        Assert.AreEqual(1, releases);
    }

    [TestMethod]
    public void ARootClaimingAVolumeSnapshot_ThatReadsWhereItIsDeclared_IsRefused()
    {
        // The one direction that would make key 10 lie: a stronger method
        // recorded for a root that was read live.
        Assert.ThrowsExactly<ArgumentException>(() =>
            new VolumeSnapshotSet([new RootCapture(Documents, ConsistencyMethod.Vss)]));
    }

    [TestMethod]
    [DataRow((byte)0)]
    [DataRow((byte)4)]
    public void ARootClaimingAMethodNoVolumeSnapshotGives_IsRefused(byte method)
    {
        // 4 is application-quiesced capture, which needs a hook contract of
        // its own (ADR-0072); 0 is no method at all.
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new VolumeSnapshotSet([new RootCapture(Documents with { ReadPath = "/run/volume-snapshot" }, (ConsistencyMethod)method)]));
    }

    [TestMethod]
    public void AScanRoot_IsReadWhereItIsDeclared_UntilItsCaptureSaysOtherwise()
    {
        var declared = new ScanRoot("/home/someone/Documents", "Documents");
        var throughOne = declared with { ReadPath = "/run/volume-snapshot/home/someone/Documents" };

        Assert.AreEqual("/home/someone/Documents", declared.ReadPath);
        Assert.AreEqual("/home/someone/Documents", throughOne.Path);
        Assert.AreEqual("Documents", throughOne.Label);
        Assert.AreEqual("/run/volume-snapshot/home/someone/Documents", throughOne.ReadPath);
    }

    [TestMethod]
    public async Task ASingleRootScan_WalksTheRootFromItsReadPath()
    {
        var source = new ByRootSource();
        var root = new ScanRoot("/home/someone/Documents") { ReadPath = "/run/volume-snapshot/Documents" };

        var events = await CollectAsync(source, [root]);

        SequenceAssert.AreEqual(["/run/volume-snapshot/Documents"], source.Walked);
        Assert.AreEqual("notes.txt", Assert.ContainsSingle(events.OfType<ScanEvent.Leaf>()).Entry.RelativePath);
    }

    [TestMethod]
    public async Task AMultiRootScan_WalksEachRootFromItsReadPath_UnderItsOwnLabel()
    {
        var source = new ByRootSource();
        var roots = new[]
        {
            Documents with { ReadPath = "/run/volume-snapshot/Documents" },
            Photos,
        };

        var events = await CollectAsync(source, roots);

        SequenceAssert.AreEqual(["/run/volume-snapshot/Documents", "/srv/photos"], source.Walked);
        SequenceAssert.AreEqual(
            ["Documents/notes.txt", "Photos/notes.txt"],
            events.OfType<ScanEvent.Leaf>().Select(leaf => leaf.Entry.RelativePath));
    }

    [TestMethod]
    public async Task ASingleRootScan_TellsTheWalkWhereTheRootIsDeclared_OnlyWhereItIsReadElsewhere()
    {
        var through = new ByRootSource();
        var live = new ByRootSource();

        await CollectAsync(through, [new ScanRoot("/home/someone/Documents") { ReadPath = "/run/volume-snapshot/Documents" }]);
        await CollectAsync(live, [new ScanRoot("/home/someone/Documents")]);

        Assert.AreEqual("/home/someone/Documents", Assert.ContainsSingle(through.Declared));
        Assert.IsNull(Assert.ContainsSingle(live.Declared), "a root read where it is declared is walked as it always was");
    }

    [TestMethod]
    public async Task AMultiRootScan_TellsEachRootsWalkWhereItIsDeclared_OnlyWhereItIsReadElsewhere()
    {
        var source = new ByRootSource();
        var roots = new[]
        {
            Documents with { ReadPath = "/run/volume-snapshot/Documents" },
            Photos,
        };

        await CollectAsync(source, roots);

        SequenceAssert.AreEqual(["/home/someone/Documents", null], source.Declared);
    }

    private static async Task<List<ScanEvent>> CollectAsync(IFileSystemSource source, IReadOnlyList<ScanRoot> roots)
    {
        var collected = new List<ScanEvent>();
        await foreach (var scanEvent in MultiRootScan.ScanAsync(source, roots, new ScanOptions(), CancellationToken.None))
        {
            collected.Add(scanEvent);
        }

        return collected;
    }

    /// <summary>A source that answers any root with one file, and keeps the paths it was asked to walk.</summary>
    private sealed class ByRootSource : IFileSystemSource
    {
        public List<string> Walked { get; } = [];

        /// <summary>Where each walk was told its root is declared, in the order the roots were walked.</summary>
        public List<string?> Declared { get; } = [];

        public SourceFilesystemInfo Probe(string rootPath) => throw new NotSupportedException();

        public ulong? DeviceOf(string path) => null;

        public string? FreeAgain(ScanEntry entry) => null;

        public string? NameAccount(AccountNameKind kind, uint number) => null;

        public AccountName? NameAccount(ReadOnlySpan<byte> sid) => null;

        public RevalidationProbe? Revalidate(ScanEntry entry) => throw new NotSupportedException();

        public Stream OpenRead(ScanEntry entry) => throw new NotSupportedException();

        public Stream OpenAlternateStream(ScanEntry entry, string streamName) => throw new NotSupportedException();

        public async IAsyncEnumerable<ScanEvent> ScanAsync(
            string rootPath, ScanOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Walked.Add(rootPath);
            Declared.Add(options.DeclaredRoot);
            await Task.Yield();

            var root = Entry(string.Empty, ScanEntryKind.Directory, rootPath);
            yield return new ScanEvent.EnterDirectory(root);
            yield return new ScanEvent.Leaf(Entry("notes.txt", ScanEntryKind.File, rootPath + "/notes.txt"));
            yield return new ScanEvent.LeaveDirectory(root);
        }

        private static ScanEntry Entry(string relativePath, ScanEntryKind kind, string fullPath) => new()
        {
            RelativePath = relativePath,
            NameBytes = Encoding.UTF8.GetBytes(relativePath),
            NameNormalisation = NameNormalisation.Nfc,
            Kind = kind,
            Length = 0,
            Metadata = EntryMetadata.Empty,
            FullPath = fullPath,
        };
    }
}
