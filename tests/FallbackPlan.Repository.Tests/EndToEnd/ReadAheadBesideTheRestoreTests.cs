using System.Collections.Concurrent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using Microsoft.Extensions.Logging;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore's read ahead fills its next batch while the restore works
/// through the one before (ADR-0231): the next batch's records are located,
/// fetched and their keys opened before the restore reaches them
/// (NFR-PERF-009), what is restored and the receipt in plan order are what
/// one batch at a time gave (FR-RST-004, FR-RST-002), a resumed run still
/// leaves every file it finds in place as it stands (FR-RST-008), and a
/// stopped run returns only once its read ahead has stopped. A read from
/// what the reader holds is not held up by its location source answering
/// another.
/// </summary>
/// <remarks>
/// A batch of the read ahead is 1 024 items, so each plan here has more
/// than one and fewer than two; its last item is in the second.
/// </remarks>
[TestClass]
public sealed class ReadAheadBesideTheRestoreTests : ArchiveTestHarness
{
    private const int Files = 1_100;

    /// <summary>The event the restore logs as it lands a file beside one in the way.</summary>
    private const int WroteBeside = 2805;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task TheNextBatch_IsReadAhead_WhileTheRestoreWorksThroughTheOneBefore()
    {
        var (plan, catalogue, store, keys, contents) = await PublishAsync("next", 0xE1);
        using var held = keys;
        using var _ = catalogue;
        var last = plan.Items[^1].ObjectId;
        var askedForLast = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(objectId =>
        {
            if (objectId == last)
            {
                askedForLast.TrySetResult();
            }

            return catalogue.ResolveLocation(objectId);
        });

        // A file in the way of one early in the first batch, so the restore
        // says so as it lands it, and is held there until the second batch
        // is asked for or patience runs out.
        var output = Path.Combine(SpoolDirectory, "next-out");
        Land(output, "data/file-0005.bin", [1, 2, 3]);
        bool? askedBeforeItLanded = null;
        var logger = new HoldingLogger(WroteBeside, () => askedBeforeItLanded = askedForLast.Task.Wait(Patience));

        var receipt = await new RestoreExecutor(reader, RestoreTargetProfile.ForLocalPlatform(), logger).ExecuteAsync(
            plan, output, Options("next-run") with { ExistingDestination = ExistingDestinationPolicy.WriteBeside }, CancellationToken.None);

        Assert.IsTrue(askedBeforeItLanded == true, "the last item's manifest was asked for while the restore was in the first batch");
        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        AssertRestored(output, contents, besideOf: "data/file-0005.bin");
    }

    [TestMethod]
    public async Task AStoppedRestore_ReturnsOnlyOnceItsReadAheadHasStopped()
    {
        var (plan, catalogue, store, keys, _) = await PublishAsync("stopped", 0xE2);
        using var held = keys;
        using var __ = catalogue;
        var last = plan.Items[^1].ObjectId;
        var aheadAsking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(objectId =>
        {
            if (objectId == last)
            {
                aheadAsking.TrySetResult();
                release.Task.Wait(2 * Patience);
                order.Enqueue("the read ahead's question answered");
            }

            return catalogue.ResolveLocation(objectId);
        });

        var output = Path.Combine(SpoolDirectory, "stopped-out");
        Land(output, "data/file-0005.bin", [1, 2, 3]);
        using var stop = new CancellationTokenSource();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new HoldingLogger(WroteBeside, () =>
        {
            _ = aheadAsking.Task.Wait(Patience);
            stop.Cancel();
            stopped.TrySetResult();
        });

        Task<RestoreReceipt> run;
        bool returnedWhileAsking;
        try
        {
            run = new RestoreExecutor(reader, RestoreTargetProfile.ForLocalPlatform(), logger).ExecuteAsync(
                plan, output, Options("stopped-run") with { ExistingDestination = ExistingDestinationPolicy.WriteBeside }, stop.Token).AsTask();

            // From the stop, long enough for a run that does not wait for its
            // read ahead to have returned.
            Assert.IsTrue(await Task.WhenAny(stopped.Task, Task.Delay(2 * Patience)) == stopped.Task, "the run was stopped");
            await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(2)));
            returnedWhileAsking = run.IsCompleted;
        }
        finally
        {
            release.TrySetResult();
        }

        var receipt = await run;
        order.Enqueue("the run returned");

        Assert.IsFalse(returnedWhileAsking, "the stopped run returned while its read ahead was still asking");
        Assert.AreEqual(RestoreOutcome.Cancelled, receipt.Outcome);
        CollectionAssert.AreEqual(
            new[] { "the read ahead's question answered", "the run returned" },
            order.ToArray());
    }

    [TestMethod]
    public async Task AReadFromWhatTheReaderHolds_IsNotHeldUpByItsLocationSourceAnsweringAnother()
    {
        var (plan, catalogue, store, keys, _) = await PublishAsync("held", 0xE3);
        using var held = keys;
        using var __ = catalogue;
        var files = plan.Items.Where(item => item.Kind == EntryKind.File).ToList();
        var first = files[0].ObjectId;
        var other = files[1].ObjectId;
        var asking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(objectId =>
        {
            if (objectId == other)
            {
                asking.TrySetResult();
                release.Task.Wait(2 * Patience);
            }

            return catalogue.ResolveLocation(objectId);
        });

        // The first file's manifest located and held, as a read ahead leaves it.
        await reader.PrefetchAsync([first], CancellationToken.None);

        Task<RecordReadResult> answering;
        Task<RecordReadResult> fromHeld;
        bool servedWhileAnswering;
        try
        {
            answering = Task.Run(async () => await reader.ReadSegmentAsync(other, CancellationToken.None));
            Assert.IsTrue(await Task.WhenAny(asking.Task, Task.Delay(Patience)) == asking.Task, "the other read asked the location source");

            fromHeld = Task.Run(async () => await reader.ReadSegmentAsync(first, CancellationToken.None));
            servedWhileAnswering = await Task.WhenAny(fromHeld, Task.Delay(Patience)) == fromHeld;
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.IsTrue(servedWhileAnswering, "the read from what the reader holds waited for the location source to answer another");
        Assert.AreEqual(RecordReadOutcome.Ok, (await fromHeld).Outcome);
        Assert.AreEqual(RecordReadOutcome.Ok, (await answering).Outcome);
    }

    [TestMethod]
    public async Task UnderABudgetThatEvicts_ARestoreReadAheadOfItself_GivesEveryFileItsBytes_InPlanOrder()
    {
        var (plan, catalogue, store, keys, contents) = await PublishAsync("evicting", 0xE4);
        using var held = keys;
        using var _ = catalogue;
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);

        // A few files' records a batch, so the batch read ahead lets go of
        // runs the restore has still to read.
        reader.UsePrefetchPolicy(PrefetchPolicy.Default with { BudgetBytes = 48 * 1024 });

        var output = Path.Combine(SpoolDirectory, "evicting-out");
        var receipt = await new RestoreExecutor(reader, RestoreTargetProfile.ForLocalPlatform()).ExecuteAsync(
            plan, output, Options("evicting-run"), CancellationToken.None);

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        CollectionAssert.AreEqual(
            plan.Items.Select(item => item.Path.TrimStart('/')).ToList(),
            receipt.Items.Select(item => item.Path.TrimStart('/')).ToList(),
            "the receipt is in plan order");
        AssertRestored(output, contents);
    }

    [TestMethod]
    public async Task AResumedRestoreReadAheadOfItself_LeavesEveryFileItFindsInPlace_AndRestoresTheRest()
    {
        var (plan, catalogue, store, keys, contents) = await PublishAsync("resumed", 0xE5);
        using var held = keys;
        using var _ = catalogue;
        var output = Path.Combine(SpoolDirectory, "resumed-out");

        // Every other file already landed, in both batches.
        var landed = contents.Keys.Where((_, index) => index % 2 == 0).ToHashSet(StringComparer.Ordinal);
        foreach (var path in landed)
        {
            Land(output, path, contents[path]);
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        var receipt = await new RestoreExecutor(reader, RestoreTargetProfile.ForLocalPlatform()).ExecuteAsync(
            plan, output, Options("resumed-run") with { Resume = true }, CancellationToken.None);

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        foreach (var item in receipt.Items.Where(item => contents.ContainsKey(item.Path.TrimStart('/'))))
        {
            Assert.AreEqual("restored", item.Outcome, item.Path);
            Assert.AreEqual(landed.Contains(item.Path.TrimStart('/')), item.FoundInPlace, item.Path);
        }

        AssertRestored(output, contents);
    }

    private static RestoreExecutionOptions Options(string runId) => new()
    {
        DestinationMode = RestoreDestinationMode.InPlace,
        RunId = runId,
        NowUnixMilliseconds = 1_722_700_000_000,
    };

    private static void Land(string root, string path, byte[] content)
    {
        var landed = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(landed)!);
        File.WriteAllBytes(landed, content);
    }

    private static void AssertRestored(string output, Dictionary<string, byte[]> contents, string? besideOf = null)
    {
        foreach (var (path, content) in contents)
        {
            var landed = Path.Combine(output, path);
            if (path == besideOf)
            {
                var beside = Directory.EnumerateFiles(Path.GetDirectoryName(landed)!, Path.GetFileNameWithoutExtension(landed) + "*")
                    .Where(candidate => Path.GetFileName(candidate) != Path.GetFileName(landed))
                    .ToList();
                Assert.ContainsSingle(beside, $"{path} was restored beside the file in the way");
                landed = beside[0];
            }

            CollectionAssert.AreEqual(content, File.ReadAllBytes(landed), $"{path} was restored to other bytes");
        }
    }

    /// <summary>
    /// <see cref="Files"/> small incompressible files of one segment each at
    /// the format this build creates, with their catalogue.
    /// </summary>
    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, LocalFileSystemObjectStore Store, RepositoryKeySet Keys, Dictionary<string, byte[]> Contents)>
        PublishAsync(string name, byte seed)
    {
        var source = new FakeFileSystemSource();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < Files; index++)
        {
            var content = new byte[300 + (index % 97)];
            new Random((seed * 10_000) + index).NextBytes(content);
            contents[$"data/file-{index:D4}.bin"] = content;
            source.AddFile($"data/file-{index:D4}.bin", content, fileId: (ulong)(20_000 + index));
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
                    ClientVersion = "read-ahead-beside-the-restore-tests/1.0",
                },
                CancellationToken.None);

        var plan = RestorePlanner.Plan(
            catalogue, Enumerable.Repeat(seed, 16).ToArray(), string.Empty, RestoreTargetProfile.ForLocalPlatform());
        Assert.HasCount(Files, plan.Items.Where(item => item.Kind == EntryKind.File).ToList());
        Assert.IsGreaterThan(1_024, plan.Items.Count, "more than one batch of the read ahead");
        Assert.IsLessThanOrEqualTo(2_048, plan.Items.Count, "fewer than two more");
        return (plan, catalogue, store, keys, contents);
    }

    /// <summary>A logger that runs <c>onEvent</c> on the restore's own task as it logs one event.</summary>
    private sealed class HoldingLogger(int heldEvent, Action onEvent) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id == heldEvent)
            {
                onEvent();
            }
        }
    }
}
