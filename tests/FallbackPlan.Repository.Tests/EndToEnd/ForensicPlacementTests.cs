using System.Collections.Concurrent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A targeted forensic rebuild reads first the data blobs the placement
/// hints name (specification 06 §10, ADR-0240; NFR-PERF-015, FR-MAN-010):
/// with every index object gone, a scan for one file reads the footers of
/// the blobs that hold it and no other, where the store's listing order
/// would have had it read data footers until it met them.
/// </summary>
/// <remarks>
/// <para>
/// A hint is never evidence. Each footer it leads to is applied as the
/// listing would apply it, and strikes from what is needed only what its own
/// authenticated table holds. A hint that names the wrong blob, a blob that
/// is gone, a part that will not read and a part filed under another key
/// each leave the rebuild to the listing, which reads every footer the
/// hints did not and reports what neither found as it always did. None is
/// a finding. A whole rebuild reads every footer, and reads no hint.
/// </para>
/// <para>
/// The hints are read as a stage of the scan's own, and the footers they
/// named as another (ADR-0209). A rebuild cut short reading the hints reads
/// them again; one cut short reading the footers they named resumes after
/// the last it applied, without reading the hints again.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicPlacementTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x5C, 16)];

    /// <summary>One 64 KiB segment to a blob, so each file's content is in blobs of its own.</summary>
    private static CapturePolicy OneSegmentBlobs { get; } = SmallBlobPolicy with
    {
        BlobWriteProfile = SmallBlobPolicy.BlobWriteProfile with { TargetSizeBytes = 32 * 1024 },
    };

    [TestMethod]
    public async Task AFileTarget_ReadsTheFootersOfTheBlobsThatHoldIt_AndNoOther()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var watched = new Watch(store);
        using var catalogue = Open("file");

        var report = await RebuildAsync(watched, credential, catalogue, FileTarget);

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.IsEmpty(report.Findings);
        var holding = DataBlobsOfTheFile(catalogue);
        Assert.HasCount(2, holding, "the fixture's premise: the file is two segments, a blob each");
        Assert.AreEqual(holding.Count, report.DataBlobsScanned);
        CollectionAssert.AreEquivalent(holding, watched.Opened("blobs/data/"));
        Assert.IsFalse(watched.Listed("blobs/data/"), "the hints answered, so the data blobs were never listed");
    }

    [TestMethod]
    public async Task WithNoHint_AFileTarget_ReadsDataFootersInListingOrder_UntilItHasTheFile()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        await DeleteUnderAsync(store, "hints/placement/");
        using var catalogue = Open("unhinted");

        var report = await RebuildAsync(store, credential, catalogue, FileTarget);

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        var listing = await KeysAsync(store, "blobs/data/");
        var last = DataBlobsOfTheFile(catalogue).Max(key => listing.IndexOf(key));
        Assert.AreEqual(last + 1, report.DataBlobsScanned, "every footer the store listed up to the file's last");
    }

    [TestMethod]
    public async Task AnObjectTarget_InTheLastBlobListed_ReadsThatBlobsFooterAlone()
    {
        // The benchmark's shape (NFR-PERF-015): without a hint, a record in
        // the last blob listed costs every data footer.
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var listing = await KeysAsync(store, "blobs/data/");
        var target = new ForensicTarget.Objects(new HashSet<ObjectId> { await FirstRecordAsync(store, listing[^1]) });
        var watched = new Watch(store);
        using var catalogue = Open("object");

        var report = await RebuildAsync(watched, credential, catalogue, target);

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.AreEqual(1, report.DataBlobsScanned);
        SequenceAssert.AreEqual([listing[^1]], watched.Opened("blobs/data/"));

        await DeleteUnderAsync(store, "hints/placement/");
        using var unhinted = Open("object-unhinted");
        Assert.AreEqual(listing.Count, (await RebuildAsync(store, credential, unhinted, target)).DataBlobsScanned);
    }

    [TestMethod]
    public async Task AHintThatNamesTheWrongBlob_IsVerified_AndTheListingFindsWhatItMisplaced()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        using var keys = CreateKeys();
        var holding = await DataBlobsOfTheFileAsync(store, credential);
        var listing = await KeysAsync(store, "blobs/data/");
        var wrong = listing.First(key => !holding.Contains(key));

        // Every object the backup placed, placed in a blob that holds none
        // of the file: a hint gone stale as compaction would leave one.
        await ReplaceHintAsync(store, keys, everything => everything.Select(placement => placement with { Blob = wrong }));
        var watched = new Watch(store);
        using var catalogue = Open("stale");

        var report = await RebuildAsync(watched, credential, catalogue, FileTarget);

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.IsEmpty(report.Findings, "a stale hint is not damage");
        CollectionAssert.IsSubsetOf(holding, watched.Opened("blobs/data/"));
        Assert.AreEqual(1, watched.Opens(wrong), "the footer the hint led to is not read again by the listing");
        Assert.AreEqual(watched.Opened("blobs/data/").Count, report.DataBlobsScanned);
    }

    [TestMethod]
    public async Task AHintedBlobThatIsGone_IsPassedOver_AndTheListingReadsEveryOtherFooterOnce()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var listing = await KeysAsync(store, "blobs/data/");
        await store.DeleteAsync(ObjectKey.Parse(listing[3]), DeleteConditions.None, CancellationToken.None);
        var snapshot = new ForensicTarget.Snapshot(SnapshotId);

        await using var unhintedStore = await CopyWithoutHintsAsync(store);
        using var unhinted = Open("gone-unhinted");
        var expected = await RebuildAsync(unhintedStore, credential, unhinted, snapshot);
        var watched = new Watch(store);
        using var catalogue = Open("gone");

        var report = await RebuildAsync(watched, credential, catalogue, snapshot);

        // What the listing alone finds and reports, and nothing about the
        // blob a hint named that was not there.
        Assert.IsFalse(report.TargetSatisfied);
        Assert.AreEqual(listing.Count - 1, report.DataBlobsScanned);
        Assert.AreEqual(expected.DataBlobsScanned, report.DataBlobsScanned);
        Assert.AreEqual(expected.FindingsRecorded, report.FindingsRecorded);
        Assert.IsTrue(report.Findings.All(finding => finding.Kind == DamageKind.MissingBlob), Findings(report));
        Assert.IsTrue(watched.Listed("blobs/data/"), "what the hints could not find, the listing looked for");
        Assert.IsTrue(listing.Where(key => key != listing[3]).All(key => watched.Opens(key) == 1), "a footer was read twice");
    }

    [TestMethod]
    public async Task AHintThatWillNotRead_IsPassedOver_AndIsNoFinding()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var part = Assert.ContainsSingle(await KeysAsync(store, "hints/placement/"));
        var path = Path.Combine(StoreRoot, part.Replace('/', Path.DirectorySeparatorChar));
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[bytes.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes);
        using var catalogue = Open("garbled");

        var report = await RebuildAsync(store, credential, catalogue, FileTarget);

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.IsEmpty(report.Findings, "a hint is never evidence, so one that will not read is no finding");
        Assert.AreEqual(await UnhintedDataBlobsScannedAsync(store, credential), report.DataBlobsScanned);
    }

    [TestMethod]
    public async Task AHintFiledUnderAnotherSnapshotsKey_IsNotBelieved()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var part = Assert.ContainsSingle(await KeysAsync(store, "hints/placement/"));
        var moved = MetadataStoreKeys.PlacementHint(Enumerable.Repeat((byte)0x99, 16).ToArray(), part: 0).Value;
        var from = Path.Combine(StoreRoot, part.Replace('/', Path.DirectorySeparatorChar));
        var to = Path.Combine(StoreRoot, moved.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to);
        using var catalogue = Open("moved");

        var report = await RebuildAsync(store, credential, catalogue, FileTarget);

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.IsEmpty(report.Findings);
        Assert.AreEqual(await UnhintedDataBlobsScannedAsync(store, credential), report.DataBlobsScanned);
    }

    [TestMethod]
    public async Task AWholeRebuild_ReadsNoHint()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var watched = new Watch(store);
        using var catalogue = Open("whole");

        var report = await RebuildAsync(watched, credential, catalogue, new ForensicTarget.Everything());

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.IsFalse(watched.Listed("hints/placement/"));
        Assert.IsEmpty(watched.Opened("hints/"));
        Assert.AreEqual((await KeysAsync(store, "blobs/data/")).Count, report.DataBlobsScanned);
    }

    [TestMethod]
    public async Task ACutWhileReadingTheHints_ReadsThemAgain_AndRebuildsWhatOneNeverCutShortDoes()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var snapshot = new ForensicTarget.Snapshot(SnapshotId);
        using var whole = Open("uncut");
        var expected = await RebuildAsync(store, credential, whole, snapshot);

        using (var cut = Open("cut"))
        {
            using var rebuilder = new ForensicRebuilder(new Watch(store) { CutAt = ("hints/placement/", 1) }, Repo, credential)
            {
                FootersInFlight = 1, FootersPerCheckpoint = 1,
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => rebuilder.RebuildAsync(cut, snapshot, CancellationToken.None).AsTask());
        }

        var watched = new Watch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue, snapshot);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsFalse(watched.Listed("blobs/meta/"), "the metadata footers were listed again");
        Assert.IsTrue(watched.Listed("hints/placement/"), "a cut in the hints reads them again");
        Assert.IsTrue(resumed.TargetSatisfied, Findings(resumed));
        Assert.AreEqual(expected.DataBlobsScanned, resumed.DataBlobsScanned);
        Assert.AreEqual(expected.RecordsIndexed, resumed.RecordsIndexed);
    }

    [TestMethod]
    public async Task ACutInTheHintedFooters_ResumesAfterTheLastApplied_WithoutReadingTheHintsAgain()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var snapshot = new ForensicTarget.Snapshot(SnapshotId);
        using var whole = Open("uncut");
        var expected = await RebuildAsync(store, credential, whole, snapshot);
        var hinted = (await KeysAsync(store, "blobs/data/")).Order(StringComparer.Ordinal).ToList();

        using (var cut = Open("cut"))
        {
            using var rebuilder = new ForensicRebuilder(new Watch(store) { CutAt = ("blobs/data/", 4) }, Repo, credential)
            {
                FootersInFlight = 1, FootersPerCheckpoint = 1,
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => rebuilder.RebuildAsync(cut, snapshot, CancellationToken.None).AsTask());
        }

        var watched = new Watch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue, snapshot);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsFalse(watched.Listed("hints/placement/"), "the hints were read again");
        Assert.IsTrue(resumed.TargetSatisfied, Findings(resumed));
        CollectionAssert.AreEquivalent(hinted.Skip(3).ToList(), watched.Opened("blobs/data/"), "resumed after the third footer, in key order");
        Assert.AreEqual(expected.DataBlobsScanned, resumed.DataBlobsScanned);
        Assert.AreEqual(expected.RecordsIndexed, resumed.RecordsIndexed);
    }

    private static ForensicTarget FileTarget { get; } = new ForensicTarget.SnapshotPath(SnapshotId, "docs/file-5.bin");

    /// <summary>
    /// Publishes eight files of two segments each, a segment to a blob, then
    /// deletes every index object, the premise a forensic rebuild runs under.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync()
    {
        var source = new FakeFileSystemSource();
        for (var index = 0; index < 8; index++)
        {
            var content = new byte[100_000];
            new Random(40 + index).NextBytes(content);
            source.AddFile($"docs/file-{index}.bin", content);
        }

        var store = CreateStore();
        using var keys = CreateKeys();
        var credential = CreateCredential();
        await new PublicationOrchestrator(
            OneSegmentBlobs, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane).PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = SnapshotId,
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-placement-tests/1.0",
            },
            CancellationToken.None);

        await DeleteUnderAsync(store, "index/");
        return (store, credential);
    }

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private static async Task<ForensicReport> RebuildAsync(
        IObjectStore store, RepositoryWriteCredential credential, CatalogueDb catalogue, ForensicTarget target)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential) { FootersInFlight = 1, FootersPerCheckpoint = 1 };
        return await rebuilder.RebuildAsync(catalogue, target, CancellationToken.None);
    }

    /// <summary>What the file target costs through the listing alone, measured in a copy of the store without its hints.</summary>
    private async Task<int> UnhintedDataBlobsScannedAsync(LocalFileSystemObjectStore store, RepositoryWriteCredential credential)
    {
        await using var copy = await CopyWithoutHintsAsync(store);
        using var catalogue = Open("unhinted-" + Guid.NewGuid().ToString("n"));
        var report = await RebuildAsync(copy, credential, catalogue, FileTarget);
        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        return report.DataBlobsScanned;
    }

    /// <summary>The store keys of the data blobs the file's content is read from, as a catalogue the rebuild wrote holds them.</summary>
    private static List<string> DataBlobsOfTheFile(CatalogueDb catalogue)
    {
        var content = catalogue.ContentOf(SnapshotId);
        var file = Assert.ContainsSingle(content.FileBlobs.Where(blobs => blobs.Length > 0));
        return [.. file
            .Select(index => content.Blobs[index])
            .Where(blob => blob.Class == BlobClass.Data)
            .Select(blob => BlobStoreKeys.ForBlob(BlobClass.Data, blob.StoreBlobKey!.Value).Value)];
    }

    private async Task<List<string>> DataBlobsOfTheFileAsync(LocalFileSystemObjectStore store, RepositoryWriteCredential credential)
    {
        using var probe = Open("probe");
        var report = await RebuildAsync(store, credential, probe, FileTarget);
        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        return DataBlobsOfTheFile(probe);
    }

    /// <summary>
    /// Writes the backup's hint again with its placements changed, in place
    /// of the one it wrote: what a writer holding the keys could have put.
    /// </summary>
    private async Task ReplaceHintAsync(
        LocalFileSystemObjectStore store,
        RepositoryKeySet keys,
        Func<IEnumerable<(ObjectId ObjectId, string Blob)>, IEnumerable<(ObjectId ObjectId, string Blob)>> change)
    {
        var lengths = new Dictionary<string, (BlobId BlobId, long Length)>(StringComparer.Ordinal);
        var placed = new List<(ObjectId ObjectId, string Blob)>();
        using (var deriver = new ObjectIdDeriver(keys.ContentIdKey))
        {
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/data/"), ListOptions.Default, CancellationToken.None))
            {
                using var reader = await BlobReader.OpenAsync(store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
                lengths[entry.Key.Value] = (reader.Envelope.BlobId, entry.Length);
                placed.AddRange(reader.RecordTable.Select(record => (record.ObjectId, entry.Key.Value)));
            }
        }

        await DeleteUnderAsync(store, "hints/placement/");
        var blobs = change(placed)
            .GroupBy(placement => placement.Blob, StringComparer.Ordinal)
            .Select(group => new ArchivedBlob(
                lengths[group.Key].BlobId, StoreBlobKey.FromBytes(new byte[StoreBlobKey.Size]), ObjectKey.Parse(group.Key), [], [],
                group.Count(), lengths[group.Key].Length,
                [.. group.Select((placement, ordinal) => new RecordTableEntry(placement.ObjectId, (uint)ordinal, 0, 1, 1, 0, 0, ObjectType.SegmentRecord))]))
            .ToList();
        await using var builder = new ManifestBuilder(
            Repo, Writer, KeyGeneration.Zero, keys, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "forger-sequence.txt"))),
            SpoolDirectory, OneSegmentBlobs.BlobWriteProfile, FormatVersions.SealedDataPlane);
        await builder.WritePlacementHintsAsync(SnapshotId, blobs, intentSequence: 1, CancellationToken.None);
    }

    private static async Task<ObjectId> FirstRecordAsync(LocalFileSystemObjectStore store, string key)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var length = (await store.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Metadata!.Length;
        using var reader = await BlobReader.OpenAsync(store, ObjectKey.Parse(key), length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
        return reader.RecordTable[0].ObjectId;
    }

    /// <summary>A copy of the store's every object but its hints, under a directory of its own.</summary>
    private async Task<DisposableStore> CopyWithoutHintsAsync(LocalFileSystemObjectStore store)
    {
        var root = Path.Combine(SpoolDirectory, "copy-" + Guid.NewGuid().ToString("n"));
        foreach (var file in Directory.EnumerateFiles(StoreRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(StoreRoot, file);
            if (relative.StartsWith("hints", StringComparison.Ordinal))
            {
                continue;
            }

            var to = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        await Task.CompletedTask;
        return new DisposableStore(new LocalFileSystemObjectStore(root));
    }

    private static async Task DeleteUnderAsync(LocalFileSystemObjectStore store, string prefix)
    {
        foreach (var key in await KeysAsync(store, prefix))
        {
            await store.DeleteAsync(ObjectKey.Parse(key), DeleteConditions.None, CancellationToken.None);
        }
    }

    private static async Task<List<string>> KeysAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return keys;
    }

    private static string Findings(ForensicReport report) => string.Join("; ", report.Findings.Select(finding => finding.Detail));

    /// <summary>A store copied for one comparison, standing in for the original.</summary>
    private sealed class DisposableStore(LocalFileSystemObjectStore inner) : IObjectStore, IAsyncDisposable
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// A store that notes what was listed and how often each object was
    /// opened, and cuts a rebuild short as it opens the given count of
    /// distinct objects under a prefix.
    /// </summary>
    private sealed class Watch(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentDictionary<string, bool> _listed = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _opens = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _seen = new(StringComparer.Ordinal);

        public (string Prefix, int Count)? CutAt { get; init; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public bool Listed(string prefix) => _listed.ContainsKey(prefix);

        /// <summary>The distinct objects under <paramref name="prefix"/> whose footer or body was read.</summary>
        public List<string> Opened(string prefix) =>
            [.. _seen.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        /// <summary>How many times reading <paramref name="key"/> began: a footer's first read is its last bytes'.</summary>
        public int Opens(string key) => _opens.TryGetValue(key, out var count) ? count : 0;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var name = key.Value;
            if (_seen.TryAdd(name, true)
                && CutAt is { } cut
                && name.StartsWith(cut.Prefix, StringComparison.Ordinal)
                && _seen.Keys.Count(seen => seen.StartsWith(cut.Prefix, StringComparison.Ordinal)) == cut.Count)
            {
                throw new OperationCanceledException("cut short");
            }

            if (await IsFooterStartAsync(key, range, cancellationToken))
            {
                _opens.AddOrUpdate(name, 1, (_, count) => count + 1);
            }

            return await inner.OpenReadAsync(key, range, cancellationToken);
        }

        private async ValueTask<bool> IsFooterStartAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (range is null)
            {
                return true;
            }

            var length = (await inner.GetMetadataAsync(key, cancellationToken)).Metadata?.Length;
            return length is { } total && range.Value.Offset + range.Value.Length == total;
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken)
        {
            _listed.TryAdd(prefix.Value, true);
            return inner.ListAsync(prefix, options, cancellationToken);
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
