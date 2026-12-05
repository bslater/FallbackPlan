using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// One reader serves several files' records at once (ADR-0230 §4): each
/// file is restored to its own bytes and verified as one restored alone is
/// (FR-RST-002), each record still read from where the catalogue says it is
/// and its key given only to its own read (NFR-PERF-009; ADR-0228), what is
/// held ahead still bounded by the prefetch budget while reads take from it
/// (NFR-PERF-001), and a record read around to another copy recorded once
/// whatever else is read beside it (FR-RST-007).
/// </summary>
/// <remarks>
/// Each test starts its reads together on the thread pool, so they race
/// for whatever the reader holds; one at a time, every one of them passes
/// against a reader that holds nothing behind a lock.
/// </remarks>
[TestClass]
public sealed class SeveralReadsAtOnceTests : ArchiveTestHarness
{
    private const int Files = 160;

    private const int InFlight = 8;

    [TestMethod]
    public async Task SeveralFilesRestoredAtOnce_ThroughOneReader_EachGetsItsOwnBytes()
    {
        var (plan, catalogue, store, keys, contents) = await PublishAsync("own-bytes", 0xD1);
        using var held = keys;
        using var _ = catalogue;
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(OneAtATime(catalogue));

        var restored = await RestoreAtOnceAsync(reader, plan, "own-bytes-spool");

        Assert.HasCount(Files, restored);
        foreach (var (path, bytes) in restored)
        {
            CollectionAssert.AreEqual(contents[path], bytes, $"{path} was restored to another file's bytes");
        }

        Assert.AreEqual(2L * Files, reader.RecordsRead, "each file's manifest and its one segment, every read counted");
    }

    [TestMethod]
    public async Task SeveralFilesRestoredAtOnce_EachRecordsKeyGoesToItsOwnRead_AsOneAtATimeDoes()
    {
        var (plan, catalogue, store, keys, contents) = await PublishAsync("keys", 0xD2);
        using var held = keys;
        using var _ = catalogue;

        long alone;
        using (var control = new RepositoryReader(Repo, keys, store, Authority))
        {
            control.UseLocationSource(catalogue.ResolveLocation);
            var first = await RestoreAtOnceAsync(control, plan, "keys-control-warm", take: 1, inFlight: 1);
            var rest = await RestoreAtOnceAsync(control, plan, "keys-control", skip: 1, inFlight: 1);
            Assert.HasCount(Files, first.Concat(rest).ToList());
            alone = control.RecordKeysAnsweredAhead;
        }

        // The first file's key opens at its read, before any envelope has
        // said the blobs carry shares.
        Assert.IsGreaterThanOrEqualTo(Files - 1L, alone, "the control: one at a time, every later data record's key was opened ahead");

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(OneAtATime(catalogue));

        // The first file frames what the rest are read under, as it does one
        // at a time; the rest then race.
        var warm = await RestoreAtOnceAsync(reader, plan, "keys-warm", take: 1, inFlight: 1);
        var restored = await RestoreAtOnceAsync(reader, plan, "keys-spool", skip: 1);

        foreach (var (path, bytes) in warm.Concat(restored))
        {
            CollectionAssert.AreEqual(contents[path], bytes, $"{path} was opened with another record's key");
        }

        Assert.AreEqual(alone, reader.RecordKeysAnsweredAhead, "as many reads took a key opened ahead as one at a time");
    }

    [TestMethod]
    public async Task UnderABudgetThatEvicts_SeveralFilesRestoredAtOnce_EachStillGetsItsOwnBytes()
    {
        var (plan, catalogue, store, keys, contents) = await PublishAsync("evicting", 0xD3);
        using var held = keys;
        using var _ = catalogue;
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(OneAtATime(catalogue));

        // A few files' records at most, so what one read holds ahead is let
        // go while another is reading from what it holds.
        reader.UsePrefetchPolicy(PrefetchPolicy.Default with { BudgetBytes = 48 * 1024 });

        var restored = await RestoreAtOnceAsync(reader, plan, "evicting-spool");

        Assert.HasCount(Files, restored);
        foreach (var (path, bytes) in restored)
        {
            CollectionAssert.AreEqual(contents[path], bytes, $"{path} was restored to another file's bytes");
        }

        Assert.AreEqual(2L * Files, reader.RecordsRead);
    }

    [TestMethod]
    public async Task SeveralRecordsReadAroundAtOnce_AreEachServedByTheCopy_AndEachRecordedOnce()
    {
        var (plan, catalogue, store, keys, contents) = await PublishAsync("around", 0xD4);
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, Path.Combine(StoreRoot, "..", "spare-at-once"));

        // The own store keeps its metadata and loses every data blob, so
        // each file's segment is read around and nothing else is.
        var dataBlobs = Directory.EnumerateFiles(Path.Combine(StoreRoot, "blobs"), "*", SearchOption.AllDirectories)
            .Where(path => BlobStoreKeys.ClassOf(
                ObjectKey.Parse(Path.GetRelativePath(StoreRoot, path).Replace('\\', '/'))) == BlobClass.Data)
            .ToList();
        Assert.IsNotEmpty(dataBlobs, "the fixture writes data blobs");
        foreach (var path in dataBlobs)
        {
            File.Delete(path);
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(OneAtATime(catalogue));
        reader.UseOtherCopies("the staging archive", [new CopySource("destination 'spare'", _ => ValueTask.FromResult<IObjectStore?>(spare))]);

        var restored = await RestoreAtOnceAsync(reader, plan, "around-spool");

        Assert.HasCount(Files, restored);
        foreach (var (path, bytes) in restored)
        {
            CollectionAssert.AreEqual(contents[path], bytes, $"{path} was restored to another file's bytes");
        }

        Assert.HasCount(Files, reader.ReadAround, "each segment read around is recorded once");
        Assert.HasCount(Files, reader.ReadAround.Select(around => around.ObjectId).Distinct().ToList());
        Assert.HasCount(Files, reader.Refusals, "the own store's refusal of each, once");
        Assert.IsTrue(reader.ReadAround.All(around => around.ReadFrom == "destination 'spare'"));
    }

    /// <summary>
    /// The catalogue as a location source that fails a read asking while
    /// another is: a catalogue is one connection, and the reader asks its
    /// source one question at a time however many reads it serves.
    /// </summary>
    private static Func<ObjectId, Repository.Catalogue.ResolvedLocation?> OneAtATime(CatalogueDb catalogue)
    {
        var asking = 0;
        return objectId =>
        {
            if (Interlocked.Increment(ref asking) != 1)
            {
                Interlocked.Decrement(ref asking);
                throw new InvalidOperationException("the location source was asked while it was answering");
            }

            try
            {
                return catalogue.ResolveLocation(objectId);
            }
            finally
            {
                Interlocked.Decrement(ref asking);
            }
        };
    }

    /// <summary>
    /// Restores the plan's files, <paramref name="inFlight"/> at a time
    /// through the one reader, each reading its own manifest and then its
    /// content as the restore engine does; every file's bytes, by path.
    /// </summary>
    private async Task<List<(string Path, byte[] Bytes)>> RestoreAtOnceAsync(
        RepositoryReader reader, RestorePlan plan, string spoolName, int skip = 0, int take = int.MaxValue,
        int inFlight = InFlight)
    {
        var spool = Path.Combine(SpoolDirectory, spoolName);
        Directory.CreateDirectory(spool);
        var engine = new RestoreEngine(reader, spool);
        var files = plan.Items.Where(item => item.Kind == EntryKind.File).Skip(skip).Take(take).ToList();

        var restored = new List<(string Path, byte[] Bytes)>[inFlight];
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = Enumerable.Range(0, inFlight).Select(worker => Task.Run(async () =>
        {
            await start.Task;
            var mine = new List<(string Path, byte[] Bytes)>();
            for (var index = worker; index < files.Count; index += inFlight)
            {
                var item = files[index];
                var read = await reader.ReadSegmentAsync(item.ObjectId, CancellationToken.None);
                Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, $"{item.Path}'s manifest: {read.Detail}");
                var manifest = FileVersionManifestCodec.Decode(read.Plaintext!);

                using var destination = new MemoryStream();
                var result = await engine.RestoreFileAsync(manifest, destination, CancellationToken.None);
                Assert.IsTrue(result.Success, $"{item.Path}: {result.FailureDetail}");
                mine.Add((item.Path.TrimStart('/'), destination.ToArray()));
            }

            restored[worker] = mine;
        })).ToList();

        start.SetResult();
        await Task.WhenAll(workers);
        return [.. restored.SelectMany(list => list)];
    }

    /// <summary>
    /// <see cref="Files"/> small incompressible files of one segment each at
    /// the format this build creates, with their catalogue, so their records
    /// share data blobs and every record carries its own key share.
    /// </summary>
    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, LocalFileSystemObjectStore Store, RepositoryKeySet Keys, Dictionary<string, byte[]> Contents)>
        PublishAsync(string name, byte seed)
    {
        var source = new FakeFileSystemSource();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < Files; index++)
        {
            var content = new byte[3_000 + (index * 7)];
            new Random((seed * 1_000) + index).NextBytes(content);
            contents[$"data/file-{index:D3}.bin"] = content;
            source.AddFile($"data/file-{index:D3}.bin", content, fileId: (ulong)(12_000 + index));
        }

        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"catalogue-{name}.db"), Repo);
        var spool = Path.Combine(SpoolDirectory, name);
        Directory.CreateDirectory(spool);
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool, FormatLimits.FormatVersion, observer: null, catalogue)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat(seed, 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "several-reads-at-once-tests/1.0",
                },
                CancellationToken.None);

        var plan = RestorePlanner.Plan(
            catalogue, Enumerable.Repeat(seed, 16).ToArray(), string.Empty, RestoreTargetProfile.ForLocalPlatform());
        Assert.HasCount(Files, plan.Items.Where(item => item.Kind == EntryKind.File).ToList());
        return (plan, catalogue, store, keys, contents);
    }

    private static async Task<LocalFileSystemObjectStore> MirrorAsync(LocalFileSystemObjectStore from, string root)
    {
        Directory.CreateDirectory(root);
        var mirror = new LocalFileSystemObjectStore(root);
        await foreach (var entry in from.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None))
        {
            using var read = await from.OpenReadAsync(entry.Key, range: null, CancellationToken.None);
            var bytes = new byte[entry.Length];
            await read.Content!.ReadExactlyAsync(bytes, CancellationToken.None);
            await mirror.PutAsync(
                entry.Key,
                _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false)),
                PutConditions.None,
                CancellationToken.None);
        }

        return mirror;
    }
}
