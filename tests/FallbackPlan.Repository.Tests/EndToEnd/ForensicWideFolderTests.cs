using System.Collections.Concurrent;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic walk holds one piece of a folder's chain at a time (FR-MAN-009,
/// NFR-PERF-001; ADR-0207 Amendment 4). A folder too wide for one tree
/// manifest is a chain of them, each up to 15 MiB, so a folder of a million
/// entries is about ten; the walk read every piece before it walked any, and
/// held them all. It now records a piece's entries and walks them before it
/// reads the next, so it holds a piece for each folder on its way down.
/// </summary>
/// <remarks>
/// <para>
/// A folder recorded a piece at a time is one a walk cut short may have
/// recorded in part. A catalogue keeps a folder's entries once, and records
/// none of a folder it already holds, so a resumed walk that asked it to
/// would keep the part; the walk adds each piece's entries to what is held
/// instead, and a walk cut between a folder's pieces resumes with the whole
/// folder.
/// </para>
/// <para>
/// Folders are written as chains of pieces of a hundred bytes, so a folder
/// of a few hundred files is a chain of many.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicWideFolderTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x57, 16)];

    [TestMethod]
    public async Task AWideFoldersChain_IsWalkedAPieceAtATime()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        var types = await RecordTypesAsync(store);
        var watched = new WalkWatch(store, types);
        using var catalogue = Open("order");

        var report = await RebuildAsync(watched, credential, catalogue);

        // The wide folder is the walk's first. Read whole first, every piece
        // of its chain came before the first file it names, and only the two
        // folders after it were read later; read a piece at a time, nearly
        // all of its pieces were.
        Assert.IsTrue(report.TargetSatisfied);
        var read = watched.Read;
        var firstFile = read.IndexOf(ObjectType.FileVersionManifest);
        Assert.IsGreaterThan(200, read.Skip(firstFile).Count(type => type == ObjectType.TreeManifest), "the walk read the folder's whole chain before the files it names");
        Assert.HasCount(251, catalogue.ListDirectory(SnapshotId, "wide"));
    }

    [TestMethod]
    public async Task AWalkCutBetweenAFoldersPieces_ResumesWithTheWholeFolder()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        var types = await RecordTypesAsync(store);
        var whole = new WalkWatch(store, types);
        using (var probe = Open("probe"))
        {
            await RebuildAsync(whole, credential, probe);
        }

        using (var cut = Open("cut"))
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                RebuildAsync(new WalkWatch(store, types) { CutAt = whole.WalkReads / 2 }, credential, cut));
        }

        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(store, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsTrue(resumed.TargetSatisfied);
        var listed = catalogue.ListDirectory(SnapshotId, "wide").Select(entry => entry.Path).ToList();
        Assert.HasCount(251, listed);
        Assert.AreEqual(251, listed.Distinct(StringComparer.Ordinal).Count());
    }

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private static async Task<ForensicReport> RebuildAsync(IObjectStore store, RepositoryWriteCredential credential, CatalogueDb catalogue)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential) { FootersInFlight = 1, FootersPerCheckpoint = 1 };
        return await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
    }

    /// <summary>What each metadata record is, by where it starts in which blob.</summary>
    private static async Task<Dictionary<(string Key, long Offset), ObjectType>> RecordTypesAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var types = new Dictionary<(string, long), ObjectType>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            foreach (var record in reader.RecordTable)
            {
                types[(entry.Key.ToString(), (long)record.PhysicalOffset)] = record.ObjectType;
            }
        }

        return types;
    }

    /// <summary>
    /// Publishes a folder of 250 files and a folder beside it that sorts after
    /// it, the wide one
    /// written as a chain of pieces of a hundred bytes; then deletes every
    /// index object.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishWithoutTheIndexAsync()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var source = new FakeFileSystemSource();
        for (var file = 0; file < 250; file++)
        {
            source.AddFile(string.Create(CultureInfo.InvariantCulture, $"wide/f{file:D3}.bin"), BitConverter.GetBytes(file));
        }

        source.AddFile("wide/inner/deep.bin", [1, 2, 3]);
        source.AddFile("zbeside/one.bin", [4, 5, 6]);

        PublicationOrchestrator.TreeShardBudget = 100;
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);
        await orchestrator.PublishAsync(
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
                ClientVersion = "forensic-wide-folder-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return store;
    }

    /// <summary>
    /// Passes everything through, notes what each record the walk reads is,
    /// and, told to, cuts the rebuild short at that read of a metadata blob
    /// once the snapshots are listed.
    /// </summary>
    private sealed class WalkWatch(IObjectStore inner, IReadOnlyDictionary<(string Key, long Offset), ObjectType> types) : IObjectStore
    {
        private readonly ConcurrentQueue<ObjectType> _read = new();
        private int _walking;
        private int _walkReads;

        public int? CutAt { get; init; }

        public List<ObjectType> Read => [.. _read];

        public int WalkReads => Volatile.Read(ref _walkReads);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var name = key.ToString();
            if (Volatile.Read(ref _walking) == 1 && name.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _walkReads) == CutAt)
                {
                    throw new OperationCanceledException("cut short in the walk");
                }

                if (range is { } at && types.TryGetValue((name, at.Offset), out var type))
                {
                    _read.Enqueue(type);
                }
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken)
        {
            if (prefix.Value == "snapshots/")
            {
                Volatile.Write(ref _walking, 1);
            }

            return inner.ListAsync(prefix, options, cancellationToken);
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
