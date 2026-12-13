using FallbackPlan.Domain.Identifiers;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests;

/// <summary>
/// The writer a publish hands each new file version to as its walk publishes
/// it (ADR-0236 §1–§3). It records versions in the order they are handed. It
/// holds no batch open while nothing waits. At most
/// <see cref="VersionWriter.MostVersionsWaiting"/> versions and
/// <see cref="VersionWriter.MostContentsWaiting"/> objects of their contents
/// wait, and the walk waits past either bound. A version whose contents alone
/// pass the second bound goes alone, once nothing else waits. A writer that
/// fails holds the walk no longer and fails its finish. A disposed writer
/// records nothing more. NFR-PERF-002 (what the ordered stage needs no record
/// for is done beside it) and NFR-PERF-001 (what waits is bounded by stated
/// numbers); this does not establish FR-MAN-002.
/// </summary>
[TestClass]
public sealed class VersionWriterTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    [TestMethod]
    public async Task HandedVersions_AreRecordedInTheOrderHanded_AndFinishWaitsForThem()
    {
        var rows = new HeldRows();
        await using var writer = new VersionWriter(rows);

        for (var i = 0; i < 300; i++)
        {
            writer.Hand(Facts(i), [Id(100_000 + i)]);
        }

        await writer.FinishAsync();

        SequenceAssert.AreEqual(Enumerable.Range(0, 300).Select(Id), rows.Recorded);
        Assert.AreEqual(0, rows.OpenBatches);
    }

    [TestMethod]
    public async Task AWriterWithNothingWaiting_HoldsNoBatchOpen()
    {
        var rows = new HeldRows();
        await using var writer = new VersionWriter(rows);

        writer.Hand(Facts(0), [Id(10)]);
        writer.Hand(Facts(1), [Id(11)]);
        writer.Hand(Facts(2), [Id(12)]);
        Eventually(() => rows.RecordedCount == 3, "the three versions recorded");

        // Nothing waits now, and the walk may not hand another for minutes:
        // another connection's write must not wait that out.
        Eventually(() => rows.OpenBatches == 0, "the batch committed once nothing more waited");

        writer.Hand(Facts(3), [Id(13)]);
        writer.Hand(Facts(4), [Id(14)]);
        await writer.FinishAsync();

        Assert.AreEqual(5, rows.RecordedCount);
        Assert.IsGreaterThanOrEqualTo(2, rows.BatchesOpened, "a batch for what waited each time");
        Assert.AreEqual(0, rows.OpenBatches);
    }

    [TestMethod]
    public async Task AWriterGathersWhatItIsHanded_BeforeItOpensATransaction()
    {
        // A writer that kept up with the walk opened a transaction for every
        // few versions it was handed: 28 557 for 80 000 small files.
        var rows = new HeldRows();
        await using var writer = new VersionWriter(rows, gatherAtMost: TimeSpan.FromHours(1));

        for (var i = 0; i < 10; i++)
        {
            writer.Hand(Facts(i), [Id(20_000 + i)]);
            await Task.Delay(10);
        }

        Assert.AreEqual(0, rows.BatchesOpened, "nothing opened while fewer than the gathered number wait");

        for (var i = 10; i < VersionWriter.GatherBeforeWriting; i++)
        {
            writer.Hand(Facts(i), [Id(20_000 + i)]);
        }

        Eventually(() => rows.RecordedCount == VersionWriter.GatherBeforeWriting, "the gathered versions recorded");
        Assert.AreEqual(1, rows.BatchesOpened, "in one transaction");
        Eventually(() => rows.OpenBatches == 0, "committed once nothing more waited");

        writer.Hand(Facts(VersionWriter.GatherBeforeWriting), [Id(30_000)]);
        await writer.FinishAsync();
        Assert.AreEqual(VersionWriter.GatherBeforeWriting + 1, rows.RecordedCount, "a finish writes what waits at once");
        Assert.AreEqual(2, rows.BatchesOpened);
    }

    [TestMethod]
    public async Task AWalkHeldAtABound_EndsTheGathering()
    {
        // Three versions fill the contents bound long before the gathered
        // number of versions waits; the walk must not wait out the window.
        // The pause after the first lets the writer begin to gather before
        // the walk reaches the bound.
        var rows = new HeldRows();
        await using var writer = new VersionWriter(rows, gatherAtMost: TimeSpan.FromHours(1));
        var each = (VersionWriter.MostContentsWaiting / 2) - 1;

        var walk = Task.Factory.StartNew(
            () =>
            {
                for (var i = 0; i < 4; i++)
                {
                    writer.Hand(Facts(i), Contents(i, each));
                    if (i == 0)
                    {
                        Thread.Sleep(200);
                    }
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        await walk.WaitAsync(Patience);
        await writer.FinishAsync();
        Assert.AreEqual(4, rows.RecordedCount);
    }

    [TestMethod]
    public async Task AWalkHeldAtABound_BeforeTheWriterGathers_IsNotGatheredFor()
    {
        // The walk can reach a bound after the writer is woken and before it
        // begins to gather; it hands nothing more until the writer takes one.
        // Handed at once, three versions reach it there more often than not.
        var each = (VersionWriter.MostContentsWaiting / 2) - 1;
        ObjectId[][] contents = [Contents(0, each), Contents(1, each), Contents(2, each)];

        for (var attempt = 0; attempt < 50; attempt++)
        {
            var rows = new HeldRows();
            await using var writer = new VersionWriter(rows, gatherAtMost: TimeSpan.FromHours(1));

            var walk = Task.Factory.StartNew(
                () =>
                {
                    for (var i = 0; i < contents.Length; i++)
                    {
                        writer.Hand(Facts(i), contents[i]);
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            await walk.WaitAsync(Patience);
            await writer.FinishAsync();
            Assert.AreEqual(3, rows.RecordedCount, $"attempt {attempt}");
        }
    }

    [TestMethod]
    public void WhatAWriterGathers_IsWrittenOnceItsWindowCloses()
    {
        var rows = new HeldRows();
        var writer = new VersionWriter(rows, gatherAtMost: TimeSpan.FromMilliseconds(100));
        try
        {
            writer.Hand(Facts(0), [Id(40_000)]);
            writer.Hand(Facts(1), [Id(40_001)]);

            Eventually(() => rows.RecordedCount == 2, "the versions recorded, though fewer than the gathered number wait");
            Eventually(() => rows.OpenBatches == 0, "and committed");
        }
        finally
        {
            writer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [TestMethod]
    public async Task TheWalkWaits_OnceMostVersionsWait()
    {
        var rows = new HeldRows { HoldFirst = true };
        await using var writer = new VersionWriter(rows);
        var handed = 0;
        const int Total = VersionWriter.MostVersionsWaiting + 2;

        var walk = Task.Factory.StartNew(
            () =>
            {
                for (var i = 0; i < Total; i++)
                {
                    writer.Hand(Facts(i), [Id(1_000_000 + i)]);
                    Interlocked.Increment(ref handed);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        // The first is taken and held in its recording; behind it, the bound.
        Eventually(() => Volatile.Read(ref handed) == VersionWriter.MostVersionsWaiting + 1, "every version the bound admits handed");
        Thread.Sleep(300);
        Assert.AreEqual(VersionWriter.MostVersionsWaiting + 1, Volatile.Read(ref handed), "the walk waited at the bound");
        Assert.IsFalse(walk.IsCompleted);

        rows.Release();
        await walk.WaitAsync(Patience);
        await writer.FinishAsync();
        Assert.AreEqual(Total, rows.RecordedCount);
    }

    [TestMethod]
    public async Task TheWalkWaits_OnceMostContentsWait()
    {
        var rows = new HeldRows { HoldFirst = true };
        await using var writer = new VersionWriter(rows);
        var handed = 0;
        const int Half = VersionWriter.MostContentsWaiting / 2;

        var walk = Task.Factory.StartNew(
            () =>
            {
                writer.Hand(Facts(0), [Id(9)]);
                Interlocked.Increment(ref handed);
                for (var i = 1; i <= 3; i++)
                {
                    writer.Hand(Facts(i), Contents(i, Half));
                    Interlocked.Increment(ref handed);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        // Two halves fill the bound; the third waits for the first to be taken.
        Eventually(() => Volatile.Read(ref handed) == 3, "the held version and two halves handed");
        Thread.Sleep(300);
        Assert.AreEqual(3, Volatile.Read(ref handed), "the walk waited at the contents bound");

        rows.Release();
        await walk.WaitAsync(Patience);
        await writer.FinishAsync();
        Assert.AreEqual(4, rows.RecordedCount);
    }

    [TestMethod]
    public async Task AVersionLargerThanTheContentsBound_GoesAloneOnceNothingElseWaits()
    {
        var rows = new HeldRows { HoldFirst = true };
        await using var writer = new VersionWriter(rows);
        var bigHanded = false;

        writer.Hand(Facts(0), [Id(9)]);
        Eventually(() => rows.Taken == 1, "the first version taken and held");
        writer.Hand(Facts(1), [Id(10)]);

        var walk = Task.Factory.StartNew(
            () =>
            {
                writer.Hand(Facts(2), Contents(2, VersionWriter.MostContentsWaiting + 1_000));
                Volatile.Write(ref bigHanded, true);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        Thread.Sleep(300);
        Assert.IsFalse(Volatile.Read(ref bigHanded), "a version past the bound waits while another waits");

        rows.Release();
        await walk.WaitAsync(Patience);
        await writer.FinishAsync();
        SequenceAssert.AreEqual([Id(0), Id(1), Id(2)], rows.Recorded);
        Assert.AreEqual(VersionWriter.MostContentsWaiting + 1_000, rows.ContentsOf(Id(2)));
    }

    [TestMethod]
    public async Task AWriterThatFails_FailsItsFinish_AndHoldsTheWalkNoLonger()
    {
        var rows = new HeldRows { FailAt = 2 };
        await using var writer = new VersionWriter(rows);

        var walk = Task.Factory.StartNew(
            () =>
            {
                for (var i = 0; i < VersionWriter.MostVersionsWaiting * 2; i++)
                {
                    writer.Hand(Facts(i), [Id(2_000_000 + i)]);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        await walk.WaitAsync(Patience);
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => writer.FinishAsync());
        Assert.AreEqual(HeldRows.Failure, failure.Message);
    }

    [TestMethod]
    public async Task ADisposedWriter_RecordsNothingThatWaits()
    {
        var rows = new HeldRows { HoldFirst = true };
        var writer = new VersionWriter(rows);

        for (var i = 0; i < 10; i++)
        {
            writer.Hand(Facts(i), [Id(3_000_000 + i)]);
        }

        Eventually(() => rows.Taken == 1, "the first version taken and held");
        var disposing = writer.DisposeAsync().AsTask();
        Thread.Sleep(200);
        Assert.IsFalse(disposing.IsCompleted, "the version in hand is let finish");

        rows.Release();
        await disposing.WaitAsync(Patience);
        SequenceAssert.AreEqual([Id(0)], rows.Recorded);
        Assert.IsTrue(rows.Disposed, "the writer's connection went with it");
    }

    private static CapturedFileFacts Facts(int i) =>
        new(Id(i), (ulong)i, (ulong)i, null, null, false, null, null);

    private static ObjectId[] Contents(int version, int count) =>
        [.. Enumerable.Range(0, count).Select(i => Id((version * 1_000_000) + 10_000_000 + i))];

    private static ObjectId Id(int value)
    {
        Span<byte> bytes = stackalloc byte[ObjectId.Size];
        BitConverter.TryWriteBytes(bytes, value);
        return ObjectId.FromBytes(bytes);
    }

    private static void Eventually(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"not within {Patience.TotalSeconds} s: {what}");
            }

            Thread.Sleep(5);
        }
    }

    /// <summary>
    /// Rows that record what they are given, can hold the first recording
    /// until released, and can fail at a stated recording.
    /// </summary>
    private sealed class HeldRows : IVersionRows
    {
        public const string Failure = "the catalogue refused a version";

        private readonly Lock _lock = new();
        private readonly List<ObjectId> _recorded = [];
        private readonly Dictionary<ObjectId, int> _contents = [];
        private readonly ManualResetEventSlim _released = new(false);
        private int _taken;
        private int _openBatches;
        private int _batchesOpened;

        public bool HoldFirst { get; init; }

        public int FailAt { get; init; }

        public bool Disposed { get; private set; }

        public int Taken => Volatile.Read(ref _taken);

        public int OpenBatches => Volatile.Read(ref _openBatches);

        public int BatchesOpened => Volatile.Read(ref _batchesOpened);

        public int RecordedCount
        {
            get
            {
                lock (_lock)
                {
                    return _recorded.Count;
                }
            }
        }

        public List<ObjectId> Recorded
        {
            get
            {
                lock (_lock)
                {
                    return [.. _recorded];
                }
            }
        }

        public int ContentsOf(ObjectId version)
        {
            lock (_lock)
            {
                return _contents[version];
            }
        }

        public void Release() => _released.Set();

        public IDisposable Batch()
        {
            Interlocked.Increment(ref _batchesOpened);
            Interlocked.Increment(ref _openBatches);
            return new Closing(this);
        }

        public void Record(in CapturedFileFacts facts, IReadOnlyList<ObjectId> contents)
        {
            var taken = Interlocked.Increment(ref _taken);
            if (taken == 1 && HoldFirst)
            {
                Assert.IsTrue(_released.Wait(Patience), "the test released the held version");
            }

            if (taken == FailAt)
            {
                throw new InvalidOperationException(Failure);
            }

            lock (_lock)
            {
                _recorded.Add(facts.ObjectId);
                _contents[facts.ObjectId] = contents.Count;
            }
        }

        public void Dispose()
        {
            Disposed = true;
            _released.Dispose();
        }

        private sealed class Closing(HeldRows rows) : IDisposable
        {
            public void Dispose() => Interlocked.Decrement(ref rows._openBatches);
        }
    }
}
