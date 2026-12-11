using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore writes small files' content several at a time and records every
/// item in plan order (ADR-0230 §1–§3, §5): the content of files of one
/// segment is in flight together, and the receipt, what is moved aside or
/// written beside, the hard-link groups and the names a target takes for one
/// are what restoring one file at a time gives, item for item (FR-RST-004),
/// each file verified as it always was (FR-RST-002). An item refused before
/// its content is written is recorded in its turn too, and so is a file a
/// resumed run finds already in place. No more files are in
/// flight than the window, and never more than eight, so what they hold is
/// bounded by a stated number (NFR-PERF-001). A run stopped with files in
/// flight records a whole prefix of the plan, lands nothing it does not count
/// and leaves no spool behind, so a resume finds what it would after a run
/// stopped between files (FR-RST-008), and it returns only once every file in
/// flight has stopped writing; a fault the run does not contain leaves no
/// spool of a file in flight either.
/// </summary>
[TestClass]
public sealed class SmallFilesAtOnceTests : ArchiveTestHarness
{
    private const ulong Shared = 15_050;

    // ADR-0230 §2: the most small files in flight, whatever is asked.
    private const int MostAtOnce = 8;

    [TestMethod]
    public async Task SmallFiles_HaveTheirContentWrittenSeveralAtATime()
    {
        var source = new FakeFileSystemSource();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < 16; index++)
        {
            var content = Bytes(3_000 + index, 100 + index);
            contents[$"small/f-{index:D2}.bin"] = content;
            source.AddFile($"small/f-{index:D2}.bin", content, fileId: (ulong)(14_000 + index));
        }

        var (plan, target, keys) = await PublishAsync(source, "in-flight", 0xA1);
        using var held = keys;

        // Read through the blobs' footers, with no read ahead, so every
        // file's content is a read of its own at the store.
        var meeting = new MeetingStore(CreateStore(), waitFor: 2);
        using var reader = new RepositoryReader(Repo, keys, meeting, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        meeting.Arm();

        var output = Path.Combine(SpoolDirectory, "in-flight-out");
        var receipt = await new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output, Options("in-flight", window: 4), CancellationToken.None);

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        Assert.IsTrue(meeting.Met, "a second file's content was read while the first's was");
        foreach (var (path, content) in contents)
        {
            SequenceAssert.AreEqual(content, File.ReadAllBytes(Path.Combine(output, path)));
        }
    }

    [TestMethod]
    [DataRow(ExistingDestinationPolicy.Preserve)]
    [DataRow(ExistingDestinationPolicy.Fail)]
    [DataRow(ExistingDestinationPolicy.Replace)]
    [DataRow(ExistingDestinationPolicy.WriteBeside)]
    public async Task ARestoreWithFilesInFlight_IsWhatOneFileAtATimeGives_ItemForItem(ExistingDestinationPolicy policy)
    {
        var source = new FakeFileSystemSource();

        // Small files that sort before a name the run writes a later file's
        // content under first, which is refused in its turn, after them.
        for (var index = 0; index < 4; index++)
        {
            source.AddFile($"a/!-{index:D2}.bin", Bytes(1_200 + index, 190 + index), fileId: (ulong)(14_900 + index));
        }

        source.AddFile("a/" + RestorePaths.SpoolName("f-00.bin", "restore"), Bytes(900, 199), fileId: 14_950);
        for (var index = 0; index < 12; index++)
        {
            source.AddFile($"a/f-{index:D2}.bin", Bytes(2_000 + index, 200 + index), fileId: (ulong)(15_000 + index));
        }

        // A file of several segments, which is restored alone, among them.
        source.AddFile("a/g-big.bin", Bytes(200_000, 300), fileId: 15_100);
        // A hard-link group's names, with small files between them, which
        // are in flight as the later name is linked to the first.
        source.AddFile("a/h-link-1.bin", Bytes(4_000, 301), linkCount: 2, fileId: Shared);
        for (var index = 0; index < 3; index++)
        {
            source.AddFile($"a/h-link-1x-{index:D2}.bin", Bytes(1_800 + index, 310 + index), fileId: (ulong)(15_110 + index));
        }

        source.AddFile("a/h-link-2.bin", Bytes(4_000, 301), linkCount: 2, fileId: Shared);

        // Two names a target that folds case takes for one.
        source.AddFile("a/i-Case.bin", Bytes(2_500, 302), fileId: 15_101);
        source.AddFile("a/i-case.bin", Bytes(2_600, 303), fileId: 15_102);
        for (var index = 0; index < 12; index++)
        {
            source.AddFile($"a/j-{index:D2}.bin", Bytes(1_500 + index, 400 + index), fileId: (ulong)(15_200 + index));
        }

        for (var index = 0; index < 6; index++)
        {
            source.AddFile($"b/k-{index:D2}.bin", Bytes(1_000 + index, 500 + index), fileId: (ulong)(15_300 + index));
        }

        var (plan, target, keys) = await PublishAsync(source, $"items-{policy}", 0xA2);
        using var held = keys;

        var alone = await RestoreBesideExistingAsync(plan, target, keys, policy, $"alone-{policy}", window: 1);
        var together = await RestoreBesideExistingAsync(plan, target, keys, policy, $"together-{policy}", window: 4);

        Assert.AreEqual(alone.Receipt, together.Receipt, "the receipts differ item for item");
        CollectionAssert.AreEqual(
            alone.Tree.Keys.ToList(), together.Tree.Keys.ToList(), "the trees hold different names");
        foreach (var (path, bytes) in alone.Tree)
        {
            CollectionAssert.AreEqual(bytes, together.Tree[path], $"{path} holds different bytes");
        }
    }

    [TestMethod]
    public async Task AStopWithFilesInFlight_RecordsAWholePrefix_AndLeavesNoSpool()
    {
        var source = new FakeFileSystemSource();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < 40; index++)
        {
            var content = Bytes(2_000 + index, 600 + index);
            contents[$"c/f-{index:D2}.bin"] = content;
            source.AddFile($"c/f-{index:D2}.bin", content, fileId: (ulong)(16_000 + index));
        }

        var (plan, target, keys) = await PublishAsync(source, "stopped", 0xA3);
        using var held = keys;

        using var stop = new CancellationTokenSource();

        // The ninth file's read is held until the tenth's is served, and is
        // then stopped: a file after the one the run was stopped in has
        // finished, and must not be recorded.
        var stopping = new StoppingStore(CreateStore(), atContentRead: 9, stop);
        using var reader = new RepositoryReader(Repo, keys, stopping, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        stopping.Arm();

        var output = Path.Combine(SpoolDirectory, "stopped-out");
        var receipt = await new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output, Options("stopped", window: 4), stop.Token);

        Assert.AreEqual(RestoreOutcome.Cancelled, receipt.Outcome);
        Assert.IsLessThan(plan.Items.Count, receipt.Items.Count, "the run stopped before the end of its plan");
        CollectionAssert.AreEqual(
            plan.Items.Take(receipt.Items.Count).Select(item => item.Path).ToList(),
            receipt.Items.Select(item => item.Path).ToList(),
            "the receipt is a whole prefix of the plan");

        var restored = receipt.Items
            .Where(item => item.Outcome == "restored" && contents.ContainsKey(item.Path))
            .Select(item => item.Path)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var path in restored)
        {
            SequenceAssert.AreEqual(contents[path], File.ReadAllBytes(Path.Combine(output, path)));
        }

        var standing = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(output, file).Replace('\\', '/'))
            .ToList();
        CollectionAssert.AreEquivalent(
            restored.ToList(), standing,
            "every file standing is one the receipt counts restored, and no spool is left");
    }

    [TestMethod]
    [DataRow(2, 2)]
    [DataRow(64, MostAtOnce)]
    public async Task NoMoreSmallFilesThanTheWindow_AreWrittenAtOnce_AndNeverMoreThanEight(int asked, int most)
    {
        var source = new FakeFileSystemSource();
        for (var index = 0; index < 40; index++)
        {
            source.AddFile($"d/f-{index:D2}.bin", Bytes(1_000 + index, 700 + index), fileId: (ulong)(17_000 + index));
        }

        var (plan, target, keys) = await PublishAsync(source, $"bounded-{asked}", (byte)(0xB0 + asked % 16));
        using var held = keys;

        var counting = new CountingStore(CreateStore());
        using var reader = new RepositoryReader(Repo, keys, counting, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        counting.Arm();

        var output = Path.Combine(SpoolDirectory, $"bounded-{asked}-out");
        var receipt = await new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output, Options($"bounded-{asked}", window: asked), CancellationToken.None);

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        Assert.IsGreaterThanOrEqualTo(2, counting.Most, "files' content was read one at a time");
        Assert.IsLessThanOrEqualTo(most, counting.Most, "more files' content was read at once than the window holds");
    }

    [TestMethod]
    public async Task AStoppedRun_ReturnsOnlyOnceEveryFileInFlightHasStoppedWriting()
    {
        var source = new FakeFileSystemSource();
        for (var index = 0; index < 40; index++)
        {
            source.AddFile($"g/f-{index:D2}.bin", Bytes(1_400 + index, 850 + index), fileId: (ulong)(18_500 + index));
        }

        var (plan, target, keys) = await PublishAsync(source, "lingering", 0xA6);
        using var held = keys;

        // The run is stopped in the first file to read, once four are
        // reading, which the window lets begin whichever is the oldest. The
        // other three go on reading well past the stop: a run that took
        // their spools away without waiting for them would return while
        // they were still reading.
        using var stop = new CancellationTokenSource();
        var lingering = new LingeringStore(CreateStore(), inFlight: 4, stop);
        using var reader = new RepositoryReader(Repo, keys, lingering, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        lingering.Arm();

        var output = Path.Combine(SpoolDirectory, "lingering-out");
        var receipt = await new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output, Options("lingering", window: 4), stop.Token);

        Assert.AreEqual(RestoreOutcome.Cancelled, receipt.Outcome);
        Assert.IsGreaterThanOrEqualTo(4, lingering.Begun, "fewer files were reading than the window holds");
        Assert.AreEqual(0, lingering.UnderWay, "the run returned while a file in flight was still reading");
        var spools = Directory.EnumerateFiles(output, ".fbp-restore-*", SearchOption.AllDirectories).ToList();
        Assert.IsEmpty(spools, "a file in flight when the run was stopped kept its spool");
    }

    [TestMethod]
    public async Task AFaultTheRunDoesNotContain_LeavesNoSpoolOfAFileInFlight()
    {
        var source = new FakeFileSystemSource();
        for (var index = 0; index < 40; index++)
        {
            source.AddFile($"e/f-{index:D2}.bin", Bytes(1_100 + index, 800 + index), fileId: (ulong)(18_000 + index));
        }

        var (plan, target, keys) = await PublishAsync(source, "faulted", 0xA4);
        using var held = keys;

        // The ninth file's read is held until the tenth's is served, and then
        // fails as no restore expects: the fault leaves the run, with files
        // in flight after the one it reached.
        var faulting = new StoppingStore(
            CreateStore(), atContentRead: 9, () => new InvalidOperationException("a fault the run does not contain"));
        using var reader = new RepositoryReader(Repo, keys, faulting, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        faulting.Arm();

        var output = Path.Combine(SpoolDirectory, "faulted-out");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output, Options("faulted", window: 4), CancellationToken.None).AsTask());

        var spools = Directory.EnumerateFiles(output, ".fbp-restore-*", SearchOption.AllDirectories).ToList();
        Assert.IsEmpty(spools, "a file in flight when the fault left the run kept its spool");
    }

    [TestMethod]
    public async Task AResumeWithFilesInFlight_IsWhatOneFileAtATimeGives_ItemForItem()
    {
        var source = new FakeFileSystemSource();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < 16; index++)
        {
            var content = Bytes(1_300 + index, 900 + index);
            contents[$"r/f-{index:D2}.bin"] = content;
            source.AddFile($"r/f-{index:D2}.bin", content, fileId: (ulong)(19_000 + index));
        }

        var (plan, target, keys) = await PublishAsync(source, "resumed", 0xA5);
        using var held = keys;

        // What an earlier run landed, among files still to restore: each is
        // left as it stands, in its turn.
        async Task LandSomeAsync(string output)
        {
            Directory.CreateDirectory(Path.Combine(output, "r"));
            foreach (var path in new[] { "r/f-03.bin", "r/f-07.bin", "r/f-08.bin", "r/f-13.bin" })
            {
                await File.WriteAllBytesAsync(Path.Combine(output, path), contents[path]);
            }
        }

        var alone = await RestoreIntoAsync(
            plan, target, keys, "resumed-alone", window: 1, LandSomeAsync, options => options with { Resume = true });
        var together = await RestoreIntoAsync(
            plan, target, keys, "resumed-together", window: 4, LandSomeAsync, options => options with { Resume = true });

        Assert.Contains("\"found_in_place\": true", alone.Receipt, StringComparison.Ordinal);
        Assert.AreEqual(alone.Receipt, together.Receipt, "the receipts differ item for item");
        CollectionAssert.AreEqual(
            alone.Tree.Keys.ToList(), together.Tree.Keys.ToList(), "the trees hold different names");
        foreach (var (path, bytes) in alone.Tree)
        {
            CollectionAssert.AreEqual(bytes, together.Tree[path], $"{path} holds different bytes");
        }
    }

    /// <summary>
    /// Restores <paramref name="plan"/> into a folder that already holds
    /// files at some of its names, under <paramref name="policy"/>, with
    /// <paramref name="window"/> small files in flight at most.
    /// </summary>
    private Task<(string Receipt, SortedDictionary<string, byte[]> Tree)> RestoreBesideExistingAsync(
        RestorePlan plan, RestoreTargetProfile target, RepositoryKeySet keys, ExistingDestinationPolicy policy,
        string name, int window) =>
        RestoreIntoAsync(
            plan, target, keys, name, window,
            async output =>
            {
                Directory.CreateDirectory(Path.Combine(output, "a"));
                foreach (var existing in new[] { "a/f-03.bin", "a/f-04.bin", "a/j-07.bin", "a/i-case.bin" })
                {
                    await File.WriteAllBytesAsync(Path.Combine(output, existing), Bytes(777, existing.Length));
                }
            },
            options => options with { ExistingDestination = policy });

    /// <summary>
    /// Restores <paramref name="plan"/> into a folder <paramref name="prepare"/>
    /// sets up first, with <paramref name="window"/> small files in flight at
    /// most, and answers the receipt as JSON and every file the folder holds.
    /// </summary>
    private async Task<(string Receipt, SortedDictionary<string, byte[]> Tree)> RestoreIntoAsync(
        RestorePlan plan, RestoreTargetProfile target, RepositoryKeySet keys, string name, int window,
        Func<string, Task> prepare, Func<RestoreExecutionOptions, RestoreExecutionOptions> adjust)
    {
        var output = Path.Combine(SpoolDirectory, name);
        await prepare(output);

        using var reader = new RepositoryReader(Repo, keys, CreateStore(), Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var receipt = await new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output, adjust(Options("same-run", window)), CancellationToken.None);

        var tree = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            tree[Path.GetRelativePath(output, file).Replace('\\', '/')] = await File.ReadAllBytesAsync(file);
        }

        return ((receipt with { WrittenTo = "REDACTED" }).ToJson().ReplaceLineEndings("\n"), tree);
    }

    private static RestoreExecutionOptions Options(string runId, int window) => new()
    {
        DestinationMode = RestoreDestinationMode.InPlace,
        RunId = runId,
        NowUnixMilliseconds = 1_722_700_000_000,
        SmallFilesAtOnce = window,
    };

    private async Task<(RestorePlan Plan, RestoreTargetProfile Target, RepositoryKeySet Keys)> PublishAsync(
        FakeFileSystemSource source, string name, byte seed)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"catalogue-{name}.db"), Repo);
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
                    ClientVersion = "small-files-at-once-tests/1.0",
                },
                CancellationToken.None);

        var target = RestoreTargetProfile.ForLocalPlatform() with { SupportsAlternateStreams = false, SupportsExtendedAttributes = false };
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat(seed, 16).ToArray(), string.Empty, target);
        return (plan, target, keys);
    }

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static bool IsContentRead(ObjectKey key, ObjectRange? range) =>
        range is not null && key.Value.StartsWith("blobs/data/", StringComparison.Ordinal);

    /// <summary>
    /// Holds the first ranged read of content, once armed, until
    /// <c>waitFor</c> of them are under way at once or ten seconds pass, and
    /// says which.
    /// </summary>
    private sealed class MeetingStore(IObjectStore inner, int waitFor) : IObjectStore
    {
        private readonly TaskCompletionSource _gathered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        private int _arrived;

        public bool Met { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _armed) == 1 && IsContentRead(key, range) && !_gathered.Task.IsCompleted)
            {
                if (Interlocked.Increment(ref _arrived) >= waitFor)
                {
                    Met = true;
                    _gathered.TrySetResult();
                }
                else
                {
                    await Task.WhenAny(_gathered.Task, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None))
                        .ConfigureAwait(false);
                    _gathered.TrySetResult();
                }
            }

            return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> content, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, content, conditions, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);
    }

    /// <summary>
    /// Once armed, holds each ranged read of content a little while and
    /// counts the most that were under way at once.
    /// </summary>
    private sealed class CountingStore(IObjectStore inner) : IObjectStore
    {
        private int _armed;
        private int _underWay;
        private int _most;

        public int Most => Volatile.Read(ref _most);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _armed) == 0 || !IsContentRead(key, range))
            {
                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }

            var now = Interlocked.Increment(ref _underWay);
            for (var seen = Volatile.Read(ref _most); now > seen; seen = Volatile.Read(ref _most))
            {
                if (Interlocked.CompareExchange(ref _most, now, seen) == seen)
                {
                    break;
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25), CancellationToken.None).ConfigureAwait(false);
                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _underWay);
            }
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> content, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, content, conditions, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);
    }

    /// <summary>
    /// Once armed, holds the first ranged read of content until
    /// <c>inFlight</c> reads have begun, or ten seconds pass, then stops the
    /// run and refuses it. Every other read waits for the stop and a while
    /// after it before it is served, and the reads under way are counted.
    /// </summary>
    private sealed class LingeringStore(IObjectStore inner, int inFlight, CancellationTokenSource stop) : IObjectStore
    {
        private readonly TaskCompletionSource _allBegan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        private int _reads;
        private int _underWay;

        public int Begun => Volatile.Read(ref _reads);

        public int UnderWay => Volatile.Read(ref _underWay);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _armed) == 0 || !IsContentRead(key, range))
            {
                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }

            var read = Interlocked.Increment(ref _reads);
            Interlocked.Increment(ref _underWay);
            try
            {
                if (read >= inFlight)
                {
                    _allBegan.TrySetResult();
                }

                if (read == 1)
                {
                    await Task.WhenAny(_allBegan.Task, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None))
                        .ConfigureAwait(false);
                    await stop.CancelAsync().ConfigureAwait(false);
                    _stopped.TrySetResult();
                    throw new OperationCanceledException(stop.Token);
                }

                await Task.WhenAny(_stopped.Task, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None))
                    .ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(300), CancellationToken.None).ConfigureAwait(false);
                return await inner.OpenReadAsync(key, range, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _underWay);
            }
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> content, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, content, conditions, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);
    }

    /// <summary>
    /// Once armed, holds the <c>atContentRead</c>th ranged read of content
    /// until the next one has been served, or ten seconds pass, then fails
    /// the read it held with what <c>fault</c> makes.
    /// </summary>
    private sealed class StoppingStore(IObjectStore inner, int atContentRead, Func<Exception> fault) : IObjectStore
    {
        /// <summary>Stops the run through <paramref name="stop"/> at that read, and refuses it as stopped.</summary>
        public StoppingStore(IObjectStore inner, int atContentRead, CancellationTokenSource stop)
            : this(inner, atContentRead, () =>
            {
                stop.Cancel();
                return new OperationCanceledException(stop.Token);
            })
        {
        }

        private readonly TaskCompletionSource _nextServed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;
        private int _reads;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _armed) == 0 || !IsContentRead(key, range))
            {
                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }

            var read = Interlocked.Increment(ref _reads);
            if (read == atContentRead)
            {
                await Task.WhenAny(_nextServed.Task, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None))
                    .ConfigureAwait(false);
                throw fault();
            }

            var served = await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            if (read == atContentRead + 1)
            {
                _nextServed.TrySetResult();
            }

            return served;
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> content, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, content, conditions, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);
    }
}
