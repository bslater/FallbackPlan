using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;

using FallbackPlan.TestSupport;

namespace FallbackPlan.PerformanceTests;

/// <summary>
/// The NFR-PERF-001 shape at phase-0 scale: a multi-GiB synthetic stream —
/// never materialised — through the full <see cref="FileArchiver"/> pipeline
/// to a discarding store, with managed-heap and working-set samples taken
/// throughout. Memory must be a function of segment size and blob buffers,
/// not of input length; the proof is that the peak does not grow with the
/// gigabytes. Run with <c>dotnet run -c Release -- membound [gibibytes]</c>.
/// </summary>
public static class MemoryBoundProof
{
    private const int SampleEveryMs = 250;

    private const int LiveSampleEveryMs = 5000;

    private const long Mebibyte = 1024 * 1024;

    /// <summary>The live-set bound NFR-PERF-001 demands at scale.</summary>
    private const long LiveSetBound = 256 * Mebibyte;

    /// <summary>What NFR-PERF-001 says processing a 2 TiB file may add over idle: 256 MB.</summary>
    private const long RequirementOverIdleBytes = 256_000_000;

    /// <summary>
    /// How long into a run its memory is not judged for growth. What a run
    /// fills once (a pool, a cache, the collector's first budgets) it fills
    /// over a length of time, not an amount of input: the zstd codec's
    /// pooled scratch buffers held 70 MiB for 35 to 40 s whether the
    /// machine read 104 MiB/s or 213. Judged by the input's position, a
    /// faster machine carried that into the stretch being compared and hid
    /// a leak behind it, so the windows are measured in time.
    /// </summary>
    private static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(45);

    /// <summary>
    /// The shortest each of the two judged windows may be: four live
    /// samples, so that a window's peak is a reading rather than one
    /// collection's timing.
    /// </summary>
    private static readonly TimeSpan ShortestWindow = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How far the later window's peak working set may stand above the
    /// earlier one's. A pipeline that buffered its input would add gigabytes
    /// between them; clean 32 GiB runs add 7 to 34 MiB, and one that copied
    /// one stored record in 128 to native memory added 128. The working set
    /// is the only reading that sees native memory, which the live set does
    /// not.
    /// </summary>
    private const long GrowthAllowance = 64 * Mebibyte;

    /// <summary>
    /// How far the later window's peak live set may stand above the earlier
    /// one's. What a snapshot keeps for each object it stores, until it
    /// publishes, adds 4 to 6 MiB from one half of a clean 32 GiB run to the
    /// next (open question Q24); a 16 GiB run that kept one stored record in
    /// 512 added 18.
    /// </summary>
    private const long LiveGrowthAllowance = 16 * Mebibyte;

    /// <summary>
    /// How much a run past its warm-up may leave live, over idle, once the
    /// archive has returned and its result has gone. Clean runs leave 2.3 MiB
    /// after 4 GiB and 12.2 after 96, and one that kept one segment in 512 of
    /// a 24 GiB input left 47. Until 2026-11-29 the gate measured with its
    /// one-file result still live, and a clean 96 GiB run left 33.6.
    /// </summary>
    private const long LeftLiveAllowance = 32 * Mebibyte;

    /// <summary>What one run measured.</summary>
    /// <param name="Elapsed">How long the archive took.</param>
    /// <param name="IdleWorkingSet">The working set before a byte was archived.</param>
    /// <param name="PeakWorkingSet">The peak working set over the whole run.</param>
    /// <param name="PeakWorkingSetEarlier">The peak working set over the earlier judged window.</param>
    /// <param name="PeakWorkingSetLater">The peak working set over the later judged window.</param>
    /// <param name="PeakLive">The peak forced-collection live set over the whole run.</param>
    /// <param name="PeakLiveWarmUp">The peak live set over the warm-up, before the judged windows.</param>
    /// <param name="PeakLiveEarlier">The peak live set over the earlier judged window.</param>
    /// <param name="PeakLiveLater">The peak live set over the later judged window.</param>
    /// <param name="LeftLive">What stayed live, over idle, once the archive had returned.</param>
    public sealed record Readings(
        TimeSpan Elapsed,
        long IdleWorkingSet,
        long PeakWorkingSet,
        long PeakWorkingSetEarlier,
        long PeakWorkingSetLater,
        long PeakLive,
        long PeakLiveWarmUp,
        long PeakLiveEarlier,
        long PeakLiveLater,
        long LeftLive);

    /// <summary>What a run's readings say, and every bound they broke.</summary>
    /// <param name="OverIdle">The peak working set over the whole run, less the idle one.</param>
    /// <param name="Failures">Each bound broken, said; empty when the run passes.</param>
    public sealed record Verdict(long OverIdle, IReadOnlyList<string> Failures);

    /// <summary>
    /// Where the two judged windows meet: the run after its warm-up, split in
    /// two by time.
    /// </summary>
    public static TimeSpan MidpointOf(TimeSpan elapsed) => WarmUp + ((elapsed - WarmUp) / 2);

    /// <summary>Whether a run lasted long enough to have two judged windows after its warm-up.</summary>
    public static bool IsLongEnoughToJudge(TimeSpan elapsed) => elapsed >= WarmUp + ShortestWindow + ShortestWindow;

    /// <summary>
    /// Judges a run's readings: the live set within its bound; neither the
    /// live set nor the working set growing from the earlier judged window to
    /// the later; no more live in the warm-up than after it; little left live
    /// once the archive returned; and what processing added over idle within
    /// the 256 MB NFR-PERF-001 states. Until each record was sealed into a
    /// buffer kept for the next it added 344 to 400 MB, and this was judged
    /// only against twice the figure; at 16 GiB it now adds 127 MB. A run too short to
    /// have two judged windows fails rather than passing unjudged.
    /// </summary>
    public static Verdict Judge(Readings readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var failures = new List<string>();
        var overIdle = readings.PeakWorkingSet - readings.IdleWorkingSet;
        if (readings.PeakLive > LiveSetBound)
        {
            failures.Add(string.Create(CultureInfo.InvariantCulture,
                $"peak live set {Mib(readings.PeakLive)} MiB exceeds the {Mib(LiveSetBound)} MiB bound"));
        }

        if (!IsLongEnoughToJudge(readings.Elapsed))
        {
            failures.Add(string.Create(CultureInfo.InvariantCulture,
                $"the run took {readings.Elapsed.TotalSeconds:f1} s, too short to judge: growth is judged after the first {WarmUp.TotalSeconds:f0} s, over two windows of at least {ShortestWindow.TotalSeconds:f0} s each, so archive a larger input"));
        }
        else
        {
            // The live set is the cleaner signal: the working set is mostly
            // the collector's uncollected garbage, whose swings hide a slow
            // leak.
            if (readings.PeakLiveLater > readings.PeakLiveEarlier + LiveGrowthAllowance)
            {
                failures.Add(string.Create(CultureInfo.InvariantCulture,
                    $"the live set grew with the input: {Mib(readings.PeakLiveEarlier)} MiB over the earlier window, {Mib(readings.PeakLiveLater)} MiB over the later"));
            }

            // The peak is what NFR-PERF-001 bounds, and a run that holds more
            // early than it settles to has its peak set by whatever it was
            // holding: buffers a pool kept, a cache filled once.
            if (readings.PeakLiveWarmUp > readings.PeakLiveLater + LiveGrowthAllowance)
            {
                failures.Add(string.Create(CultureInfo.InvariantCulture,
                    $"the run held {Mib(readings.PeakLiveWarmUp)} MiB live in its first {WarmUp.TotalSeconds:f0} s and {Mib(readings.PeakLiveLater)} MiB once settled"));
            }

            if (readings.PeakWorkingSetLater > readings.PeakWorkingSetEarlier + GrowthAllowance)
            {
                failures.Add(string.Create(CultureInfo.InvariantCulture,
                    $"the working set grew with the input: {Mib(readings.PeakWorkingSetEarlier)} MiB over the earlier window, {Mib(readings.PeakWorkingSetLater)} MiB over the later"));
            }

            if (readings.LeftLive > LeftLiveAllowance)
            {
                failures.Add(string.Create(CultureInfo.InvariantCulture,
                    $"the run left {Mib(readings.LeftLive)} MiB live once the archive returned, past the {Mib(LeftLiveAllowance)} MiB allowed"));
            }
        }

        if (overIdle > RequirementOverIdleBytes)
        {
            failures.Add(string.Create(CultureInfo.InvariantCulture,
                $"processing added {overIdle / 1_000_000.0:f0} MB over idle, past the {RequirementOverIdleBytes / 1_000_000} MB NFR-PERF-001 states"));
        }

        return new Verdict(overIdle, failures);
    }

    /// <summary>
    /// Archives <paramref name="source"/> and keeps only the counts the run
    /// reports. The one-file result holds the file's references, its content
    /// identifiers and every blob's record table, by design, so what it holds
    /// grows with the input. Kept until the gate measures what is left live,
    /// it would be measured as the pipeline's, and a clean run long enough
    /// would fail for it.
    /// </summary>
    private static async Task<(int Segments, int Blobs)> ArchiveCountingAsync(FileArchiver archiver, Stream source)
    {
        var result = await archiver.ArchiveAsync(source, CancellationToken.None);
        return (result.SegmentReferences.Count, result.Blobs.Count);
    }

    /// <summary>
    /// Has every pool thread run something else. The thread that ran the
    /// archive's last continuation goes on holding the task it completed,
    /// and the one-file result with it, until it runs other work: measured
    /// at once, a clean 96 GiB run left 33.6 MiB live, and once the pool
    /// had moved on a 32 GiB one left 4.6.
    /// </summary>
    private static Task LetThePoolMoveOnAsync() =>
        Task.WhenAll(Enumerable.Range(0, Environment.ProcessorCount * 64)
            .Select(_ => Task.Run(() => Thread.SpinWait(20_000))));

    private static string Mib(long bytes) => (bytes / (double)Mebibyte).ToString("f1", CultureInfo.InvariantCulture);

    private static long PeakBetween(IEnumerable<(TimeSpan At, long Bytes)> samples, TimeSpan from, TimeSpan to) =>
        samples.Where(sample => sample.At >= from && sample.At < to).Select(sample => sample.Bytes).DefaultIfEmpty(0).Max();

    public static async Task<int> RunAsync(long gibibytes)
    {
        var totalBytes = gibibytes * 1024L * 1024 * 1024;
        var policy = CapturePolicy.Default with
        {
            DedupTrustDomain = DedupTrustDomain.Device,
            SegmentationProfile = Domain.Profiles.SegmentationProfile.CdcV1,
            CdcParameters = CdcParameters.Default,
        };

        var spool = Path.Combine(Path.GetTempPath(), "fbp-membound-spool", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(spool);

        using var keys = RepositoryKeySet.FromWriteCredential(TestAuthority.Shared.Credential);
        var store = new DiscardingObjectStore();
        var archiver = new FileArchiver(
            policy,
            RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10")),
            WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf")),
            KeyGeneration.Zero,
            keys,
            store,
            new MonotonicBlobCounterAllocator(1),
            spool,
            // The format this build creates, so what is measured is what a backup writes.
            FormatLimits.FormatVersion);

        // What the process holds before a byte is archived: the runtime, the
        // pipeline's construction and nothing else. NFR-PERF-001 bounds what
        // processing adds over idle, so every working-set figure below is
        // judged against this one.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var idleWorkingSet = Process.GetCurrentProcess().WorkingSet64;
        var idleLive = GC.GetTotalMemory(forceFullCollection: true);

        // Two cadences: the fast sampler watches the raw heap (which includes
        // garbage not yet collected — an allocation-rate number, not a
        // retention number) and the working set; the slow sampler forces a
        // collection and records the LIVE set, which is what NFR-PERF-001
        // actually bounds. Each sample keeps when it was taken, because the
        // windows it is judged in are measured in time.
        using var source = new SyntheticStream(totalBytes, seed: 42);
        var peakHeap = 0L;
        var workingSets = new ConcurrentQueue<(TimeSpan At, long Bytes)>();
        var liveSets = new ConcurrentQueue<(TimeSpan At, long Bytes)>();
        var stopwatch = Stopwatch.StartNew();
        using var sampler = new Timer(_ =>
        {
            peakHeap = Math.Max(peakHeap, GC.GetTotalMemory(forceFullCollection: false));
            workingSets.Enqueue((stopwatch.Elapsed, Process.GetCurrentProcess().WorkingSet64));
        }, null, 0, SampleEveryMs);
        using var liveSampler = new Timer(_ =>
        {
            var live = GC.GetTotalMemory(forceFullCollection: true);
            liveSets.Enqueue((stopwatch.Elapsed, live));
        }, null, LiveSampleEveryMs, LiveSampleEveryMs);

        try
        {
            var (segments, blobs) = await ArchiveCountingAsync(archiver, source);
            stopwatch.Stop();
            await sampler.DisposeAsync();
            await liveSampler.DisposeAsync();
            var elapsed = stopwatch.Elapsed;

            // What the pipeline left live once the archive returned: a few
            // mebibytes for a clean run, and all of it for one that kept
            // part of its input. The one-file result is gone by now, and so
            // is the completed task a pool thread held it by.
            await LetThePoolMoveOnAsync();
            var leftLive = GC.GetTotalMemory(forceFullCollection: true) - idleLive;
            var end = elapsed + TimeSpan.FromTicks(1);
            var midpoint = MidpointOf(elapsed);
            var peakLive = Math.Max(PeakBetween(liveSets, TimeSpan.Zero, end), leftLive + idleLive);

            var readings = new Readings(
                elapsed,
                idleWorkingSet,
                PeakBetween(workingSets, TimeSpan.Zero, end),
                PeakBetween(workingSets, WarmUp, midpoint),
                PeakBetween(workingSets, midpoint, end),
                peakLive,
                PeakBetween(liveSets, TimeSpan.Zero, WarmUp),
                PeakBetween(liveSets, WarmUp, midpoint),
                PeakBetween(liveSets, midpoint, end),
                leftLive);
            var verdict = Judge(readings);
            var throughput = totalBytes / Math.Max(elapsed.TotalSeconds, 0.001) / (1024 * 1024);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"input:            {gibibytes} GiB ({totalBytes} bytes, synthetic, never materialised)"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"elapsed:          {elapsed.TotalSeconds:f1} s ({throughput:f0} MiB/s)"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"segments:         {segments}"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"blobs sealed:     {blobs} ({store.BytesConsumed} stored bytes discarded)"));
            Console.WriteLine(IsLongEnoughToJudge(elapsed)
                ? string.Create(CultureInfo.InvariantCulture,
                    $"judged windows:   {WarmUp.TotalSeconds:f0} to {midpoint.TotalSeconds:f1} s, and {midpoint.TotalSeconds:f1} to {elapsed.TotalSeconds:f1} s")
                : "judged windows:   none, the run was too short");
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"peak live set:    {Mib(peakLive)} MiB (forced-collection samples; {Mib(readings.PeakLiveWarmUp)} MiB in the warm-up, {Mib(readings.PeakLiveEarlier)} and {Mib(readings.PeakLiveLater)} MiB over the judged windows)"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"peak raw heap:    {Mib(peakHeap)} MiB (includes uncollected garbage)"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"left live:        {Mib(leftLive)} MiB after the archive returned, over the idle live set"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"idle working set: {Mib(idleWorkingSet)} MiB"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"peak working set: {Mib(readings.PeakWorkingSet)} MiB ({Mib(PeakBetween(workingSets, TimeSpan.Zero, WarmUp))} MiB in the warm-up, {Mib(readings.PeakWorkingSetEarlier)} and {Mib(readings.PeakWorkingSetLater)} MiB over the judged windows)"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"over idle:        {Mib(verdict.OverIdle)} MiB ({verdict.OverIdle / 1_000_000.0:f0} MB; "
                + $"NFR-PERF-001 states {RequirementOverIdleBytes / 1_000_000} MB for a 2 TiB file)"));

            foreach (var failure in verdict.Failures)
            {
                Console.WriteLine($"FAIL: {failure}");
            }

            if (verdict.Failures.Count > 0)
            {
                return 1;
            }

            Console.WriteLine("PASS: memory bounded by pipeline buffers, not input size");
            return 0;
        }
        finally
        {
            await sampler.DisposeAsync();
            if (Directory.Exists(spool))
            {
                Directory.Delete(spool, recursive: true);
            }
        }
    }
}
