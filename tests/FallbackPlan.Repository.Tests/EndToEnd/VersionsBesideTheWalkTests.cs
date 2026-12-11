using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using Microsoft.Data.Sqlite;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A publish records each new file version in the live catalogue as its walk
/// publishes it, through a connection of its own, and the projection after
/// the walk records the rest once that writer has finished (ADR-0236). The
/// catalogue holds the versions as before. Another connection sees them while
/// the walk is still held, and writes without waiting for the walk. A run cut
/// short leaves versions no snapshot reaches, and the next run publishes as
/// before. A publish returns only once every version is recorded.
/// NFR-PERF-002 (what the ordered stage needs no record for is done beside
/// it) and NFR-PERF-003 (the short-circuit reads these rows, unchanged).
/// </summary>
[TestClass]
public sealed class VersionsBesideTheWalkTests : ArchiveTestHarness
{
    private const int Files = 60;
    private const int HeldAt = 40;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly byte[] First = Enumerable.Repeat((byte)0xA1, 16).ToArray();
    private static readonly byte[] Second = Enumerable.Repeat((byte)0xB2, 16).ToArray();

    [TestMethod]
    public async Task APublish_RecordsEveryNewVersion_AsBefore()
    {
        var source = Tree(out _);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = OpenCatalogue();

        var published = await CreateOrchestrator(store, keys, credential, catalogue)
            .PublishAsync(Job(source, First), CancellationToken.None);

        Assert.AreEqual(Files, published.FileCount);
        for (var i = 0; i < Files; i++)
        {
            var entry = catalogue.LookupPath(First, Name(i));
            Assert.IsNotNull(entry, Name(i));
            Assert.AreEqual((ulong)Length(i), entry.LogicalLength, Name(i));
        }

        Assert.AreEqual(Files, Count("file_versions"));
        Assert.AreEqual(Files, Scalar("SELECT COUNT(DISTINCT version_id) FROM version_contents"));
        Assert.IsEmpty(Directory.GetFiles(SpoolDirectory, "record-tables-*"), "the run's spool went with it");

        // The next run takes every file as the first left it, from those rows.
        var second = await CreateOrchestrator(store, keys, credential, catalogue)
            .PublishAsync(Job(source, Second, now: 1_722_700_000_001) with { PriorSnapshotId = First, ParentSnapshots = [First] }, CancellationToken.None);
        Assert.AreEqual(Files, second.FilesReused);
    }

    [TestMethod]
    public async Task Versions_AreSeenThroughAnotherConnection_WhileTheWalkIsHeld()
    {
        var source = Tree(out var held);
        using var release = new ManualResetEventSlim(false);
        held.OnOpened = _ => release.Wait(Patience);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = OpenCatalogue();

        var publish = CreateOrchestrator(store, keys, credential, catalogue)
            .PublishAsync(Job(source, First), CancellationToken.None);
        try
        {
            Eventually(() => Count("file_versions") > 0, "versions recorded while the walk is held");
            Assert.AreEqual(0, Count("snapshots"), "and no snapshot yet");
            Assert.IsLessThanOrEqualTo((long)HeldAt, Count("file_versions"), "none past the held file");
        }
        finally
        {
            release.Set();
        }

        await publish;
        Assert.AreEqual(Files, Count("file_versions"));
    }

    [TestMethod]
    public async Task AnotherConnection_WritesWhileTheWalkIsHeld_WithoutWaitingForIt()
    {
        var source = Tree(out var held);
        using var release = new ManualResetEventSlim(false);
        held.OnOpened = _ => release.Wait(Patience);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = OpenCatalogue();

        var publish = CreateOrchestrator(store, keys, credential, catalogue)
            .PublishAsync(Job(source, First), CancellationToken.None);
        try
        {
            Eventually(() => Count("file_versions") > 0, "versions recorded while the walk is held");

            // A set's sync or retention writes through a connection of its own
            // beside the backup. Two seconds is what this one waits for the
            // catalogue's write lock before it is refused.
            using var other = Connect(timeoutSeconds: 2);
            using var write = other.CreateCommand();
            write.CommandText = "BEGIN IMMEDIATE; COMMIT;";
            write.ExecuteNonQuery();
        }
        finally
        {
            release.Set();
        }

        await publish;
    }

    [TestMethod]
    public async Task ARunCutShort_LeavesVersionsNoSnapshotReaches_AndTheNextRunIsAsBefore()
    {
        var source = Tree(out var held);
        using var release = new ManualResetEventSlim(false);
        held.OnOpened = _ => release.Wait(Patience);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = OpenCatalogue();
        using var stop = new CancellationTokenSource();

        var cut = CreateOrchestrator(store, keys, credential, catalogue).PublishAsync(Job(source, First), stop.Token);
        Eventually(() => Count("file_versions") > 0, "versions recorded while the walk is held");
        await stop.CancelAsync();
        release.Set();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cut);

        Assert.AreEqual(0, Count("snapshots"), "the cut run published nothing");
        var left = Count("file_versions");
        Assert.IsGreaterThan(0L, left, "the versions its writer committed stay, reached by nothing");

        held.OnOpened = null;
        var next = await CreateOrchestrator(store, keys, credential, catalogue)
            .PublishAsync(Job(source, Second, now: 1_722_700_000_001), CancellationToken.None);

        Assert.AreEqual(Files, next.FileCount);
        Assert.AreEqual(1, Count("snapshots"));
        Assert.AreEqual(Files, Count("file_versions"), "the next run's versions are the same ones, recorded once each");

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var engine = new RestoreEngine(reader);
        for (var i = 0; i < Files; i++)
        {
            var entry = catalogue.LookupPath(Second, Name(i));
            Assert.IsNotNull(entry, Name(i));
            Assert.AreEqual((ulong)Length(i), entry.LogicalLength, Name(i));

            var manifest = await reader.ReadSegmentAsync(entry.ObjectId, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, manifest.Outcome, Name(i));
            using var restored = new MemoryStream();
            var restore = await engine.RestoreFileAsync(
                FileVersionManifestCodec.Decode(manifest.Plaintext!), restored, CancellationToken.None);
            Assert.IsTrue(restore.Success, restore.FailureDetail);
            SequenceAssert.AreEqual(Deterministic(Length(i), (byte)i), restored.ToArray());
        }
    }

    [TestMethod]
    public async Task APublishReturns_OnlyOnceEveryVersionIsRecorded()
    {
        var source = Tree(out _);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = OpenCatalogue();
        var steps = new Steps();
        using var writerMayGo = new ManualResetEventSlim(false);

        var orchestrator = CreateOrchestrator(store, keys, credential, catalogue, observer: steps);
        orchestrator.BeforeVersionsWritten = () => writerMayGo.Wait(Patience);
        var publish = orchestrator.PublishAsync(Job(source, First), CancellationToken.None).AsTask();
        try
        {
            await steps.Retired.Task.WaitAsync(Patience);
            var settled = await Task.WhenAny(publish, Task.Delay(TimeSpan.FromMilliseconds(500)));
            Assert.AreNotSame(publish, settled, "the publish waits for its writer");
        }
        finally
        {
            writerMayGo.Set();
        }

        await publish;
        Assert.AreEqual(Files, Count("file_versions"));
        Assert.IsNotNull(catalogue.LookupPath(First, Name(Files - 1)));
    }

    /// <summary>
    /// Sixty small files in one folder, named so the walk meets them in
    /// order; the one at <see cref="HeldAt"/> comes back as <paramref name="held"/>.
    /// </summary>
    private static FakeFileSystemSource Tree(out FakeFileSystemSource.Node held)
    {
        var source = new FakeFileSystemSource();
        FakeFileSystemSource.Node? at = null;
        for (var i = 0; i < Files; i++)
        {
            var node = source.AddFile(Name(i), Deterministic(Length(i), (byte)i));
            if (i == HeldAt)
            {
                at = node;
            }
        }

        held = at!;
        return source;
    }

    private static string Name(int i) => "files/f" + i.ToString("D2", CultureInfo.InvariantCulture) + ".bin";

    private static int Length(int i) => 1_000 + (i * 37);

    private static byte[] Deterministic(int length, byte seed)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = (byte)(seed + (i * 31));
        }

        return data;
    }

    private static SnapshotJob Job(FakeFileSystemSource source, byte[] snapshotId, ulong now = 1_722_600_000_000) => new()
    {
        Source = source,
        Roots = [new ScanRoot("/")],
        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
        SnapshotId = snapshotId,
        NowUnixMilliseconds = now,
        DeclaredMaxDurationMs = 3_600_000,
        ExpiryGeneration = 5,
        ClientVersion = "fallbackplan-tests/1.0",
    };

    private static void Eventually(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"not within {Patience.TotalSeconds} s: {what}");
            }

            Thread.Sleep(10);
        }
    }

    private string CataloguePath => Path.Combine(SpoolDirectory, "catalogue.db");

    private CatalogueDb OpenCatalogue() => CatalogueDb.Open(CataloguePath, Repo);

    /// <summary>A connection beside the one under test, as another of the set's jobs holds.</summary>
    private SqliteConnection Connect(int timeoutSeconds = 30)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = CataloguePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = timeoutSeconds,
        }.ToString());
        connection.Open();
        return connection;
    }

    private long Count(string table) => Scalar($"SELECT COUNT(*) FROM {table}");

    private long Scalar(string sql)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private PublicationOrchestrator CreateOrchestrator(
        IObjectStore store,
        RepositoryKeySet keys,
        RepositoryWriteCredential credential,
        CatalogueDb catalogue,
        IPublicationObserver? observer = null) =>
        new(
            SmallBlobPolicy,
            Repo,
            Writer,
            KeyGeneration.Zero,
            keys,
            credential,
            store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane,
            observer,
            catalogue);

    private sealed class Steps : IPublicationObserver
    {
        public TaskCompletionSource Retired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void AfterStep(PublicationStep completedStep)
        {
            if (completedStep == PublicationStep.RetireIntent)
            {
                Retired.TrySetResult();
            }
        }
    }
}
