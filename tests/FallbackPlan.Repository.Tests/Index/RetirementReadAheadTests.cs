using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// A retirer reads eight checkpoints, and eight carried deltas, at a time, and
/// judges each in the order the store lists it, so what it judges retirable
/// is what it judged one at a time (ADR-0242 Amendment 4; FR-MAN-017). It
/// deletes eight at a time too, reports what it retired in the order it
/// judged it, and leaves no delete running once a pass ends, fails or is
/// cancelled (ADR-0242 Amendment 6).
/// </summary>
/// <remarks>
/// Every sync and every direct-ship run retires at the replica it wrote. A
/// retirer that has not read a checkpoint before opens it there, which after
/// a restart is every checkpoint, and it reads each settled delta at its key
/// before it lets the delta go: up to 64 once a checkpoint settles. Each read,
/// and each delete after them, was a round trip through the destination, one
/// after another.
/// </remarks>
[TestClass]
public sealed class RetirementReadAheadTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("c0c1c2c3c4c5c6c7c8c9cacbcccdcecf"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-retirement-read-ahead", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public async Task AskingWhatIsCarried_ReadsEightCheckpointsAtOnce_ThroughAStoreWithARoundTrip()
    {
        var store = CreateStore();
        var deltas = await CheckpointedAsync(store, checkpoints: 10, deltasEach: 2);
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));

        using var retirer = new DeltaRetirer(latent, Repo, TestAuthority.Shared.Credential);
        var carried = await retirer.CarriedAsync(deltas, CancellationToken.None);

        Assert.IsTrue(carried.SetEquals(deltas));
        Assert.AreEqual(8, latent.PeakReadsHeld);
    }

    [TestMethod]
    public async Task AJudgement_ReadsEightSettledDeltasAtOnce_ThroughAStoreWithARoundTrip()
    {
        var store = CreateStore();
        var deltas = await CheckpointedAsync(store, checkpoints: 1, deltasEach: 20);
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));

        var judged = await JudgeAsync(latent);

        Assert.IsTrue(judged.Retirable.Select(retirable => retirable.DeltaId).ToHashSet().SetEquals(deltas));
        Assert.AreEqual(0, judged.Unsettled);
        Assert.AreEqual(8, latent.PeakReadsHeld, "one checkpoint read, then the deltas eight at a time");
    }

    [TestMethod]
    public async Task ADeltaReadLast_IsJudgedInItsPlace()
    {
        var store = CreateStore();
        _ = await CheckpointedAsync(store, checkpoints: 1, deltasEach: 20);
        var expected = await JudgeAsync(store);
        var first = expected.Retirable[0].Key;

        var judged = await JudgeAsync(new HeldStore(store, key => key == first ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero));

        Assert.HasCount(20, expected.Retirable);
        CollectionAssert.AreEqual(
            expected.Retirable.Select(retirable => retirable.DeltaId).ToArray(),
            judged.Retirable.Select(retirable => retirable.DeltaId).ToArray());
    }

    [TestMethod]
    public async Task ACheckpointReadLast_IsJudgedInItsPlace()
    {
        var store = CreateStore();
        _ = await CheckpointedAsync(store, checkpoints: 10, deltasEach: 2);
        var first = (await ListedAsync(store, "index/checkpoint/"))[0];
        var expected = await JudgeAsync(store);

        var judged = await JudgeAsync(new HeldStore(store, key => key == first ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero));

        Assert.HasCount(20, expected.Retirable);
        CollectionAssert.AreEqual(
            expected.Retirable.Select(retirable => retirable.DeltaId).ToArray(),
            judged.Retirable.Select(retirable => retirable.DeltaId).ToArray(),
            "the deltas of the first checkpoint listed come first, though it is read last");
    }

    [TestMethod]
    public async Task ARetirement_DeletesEightSettledDeltasAtOnce_ThroughAStoreWithARoundTrip()
    {
        var store = CreateStore();
        var deltas = await CheckpointedAsync(store, checkpoints: 1, deltasEach: 20);
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));

        var retirement = await RetireAsync(latent, CancellationToken.None);

        Assert.IsTrue(retirement.Retired.ToHashSet().SetEquals(deltas));
        Assert.IsEmpty(await ListedAsync(store, "index/delta/"));
        Assert.AreEqual(8, latent.PeakDeletesHeld);
    }

    [TestMethod]
    public async Task ADeleteAnsweredLast_IsReportedInItsPlace()
    {
        var store = CreateStore();
        _ = await CheckpointedAsync(store, checkpoints: 1, deltasEach: 20);
        var expected = await JudgeAsync(store);
        var first = expected.Retirable[0].Key;
        var watched = new DeleteWatchingStore(store, key => key == first ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero);

        var retirement = await RetireAsync(watched, CancellationToken.None);

        CollectionAssert.AreEqual(
            expected.Retirable.Select(retirable => retirable.DeltaId).ToArray(),
            retirement.Retired.ToArray(),
            "the first judged is reported first, though its delete is answered last");
    }

    [TestMethod]
    public async Task ADeltaAnotherPassDeletedFirst_IsNotReportedRetired()
    {
        var store = CreateStore();
        _ = await CheckpointedAsync(store, checkpoints: 1, deltasEach: 20);
        var expected = await JudgeAsync(store);
        var raced = expected.Retirable[3];
        var watched = new DeleteWatchingStore(store, _ => TimeSpan.Zero) { Raced = raced.Key };

        var retirement = await RetireAsync(watched, CancellationToken.None);

        CollectionAssert.AreEqual(
            expected.Retirable.Where(retirable => retirable != raced).Select(retirable => retirable.DeltaId).ToArray(),
            retirement.Retired.ToArray());
    }

    [TestMethod]
    public async Task ADeleteThatFails_LeavesNoDeleteRunning_OnceThePassHasThrown()
    {
        var store = CreateStore();
        _ = await CheckpointedAsync(store, checkpoints: 1, deltasEach: 20);
        var failing = (await JudgeAsync(store)).Retirable[2].Key;
        var watched = new DeleteWatchingStore(store, _ => TimeSpan.FromMilliseconds(200), failing);

        _ = await Assert.ThrowsExactlyAsync<IOException>(() => RetireAsync(watched, CancellationToken.None));

        Assert.AreEqual(0, watched.Running, "a delete still running would land after the pass reported its failure");
    }

    [TestMethod]
    public async Task ACancelledRetirement_StartsNoFurtherDelete_AndLeavesNoneRunning()
    {
        var store = CreateStore();
        _ = await CheckpointedAsync(store, checkpoints: 1, deltasEach: 20);
        using var cancel = new CancellationTokenSource();
        var watched = new DeleteWatchingStore(store, _ => TimeSpan.FromMilliseconds(200))
        {
            Started = count =>
            {
                if (count == 10)
                {
                    cancel.Cancel();
                }
            },
        };

        _ = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => RetireAsync(watched, cancel.Token));

        Assert.AreEqual(10, watched.Count, "a delete sent is not taken back, and none is sent once the pass is cancelled");
        Assert.AreEqual(0, watched.Running);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    private LocalFileSystemObjectStore CreateStore() => new(Path.Combine(_root, "store"));

    private static IndexEntry Entry(int ordinal)
    {
        var objectBytes = new byte[32];
        BitConverter.GetBytes(ordinal).CopyTo(objectBytes, 0);
        objectBytes[31] = 0x7C;

        return new IndexEntry(
            ObjectId.FromBytes(objectBytes),
            BlobId.FromBytes(Enumerable.Repeat((byte)(ordinal % 200), 16).ToArray()),
            PhysicalOffset: 88,
            StoredLength: 4096,
            CompressionProfileValue: 0x0001,
            EncryptionProfileValue: 0x0001,
            IndexEntryType.Insertion);
    }

    /// <summary>
    /// Publishes <paramref name="deltasEach"/> deltas and a checkpoint carrying
    /// them, <paramref name="checkpoints"/> times, then the writer's next
    /// publication, which settles every one.
    /// </summary>
    private async Task<List<DeltaId>> CheckpointedAsync(LocalFileSystemObjectStore store, int checkpoints, int deltasEach)
    {
        var sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));
        var deltas = new List<DeltaId>();
        for (var round = 0; round < checkpoints; round++)
        {
            using (var publisher = new IndexPublisher(
                store, Repo, Writer, TestAuthority.Shared.Credential, sequence, highestIndexGenerationSeen: 0))
            {
                for (var index = 0; index < deltasEach; index++)
                {
                    deltas.Add(await publisher.PublishDeltaAsync(0, [], [Entry((round * deltasEach) + index)], CancellationToken.None));
                }
            }

            using var checkpointer = new IndexCheckpointer(store, Repo, Writer, TestAuthority.Shared.Credential, sequence);
            Assert.ContainsSingle(await checkpointer.CheckpointAsync(0, threshold: deltasEach, CancellationToken.None));
        }

        using var journal = new JournalPublisher(store, Repo, Writer, TestAuthority.Shared.Credential, sequence);
        _ = await journal.PublishAsync(
            JournalRecordKind.Audit, new JournalPayload.Audit(AuditAction.GcPass, "test", 1), 1000, 0, CancellationToken.None);
        return deltas;
    }

    private static async Task<DeltaJudgement> JudgeAsync(IObjectStore store)
    {
        using var retirer = new DeltaRetirer(store, Repo, TestAuthority.Shared.Credential);
        return await retirer.JudgeAsync(admit: null, CancellationToken.None);
    }

    private static async Task<DeltaRetirement> RetireAsync(IObjectStore store, CancellationToken cancellationToken)
    {
        using var retirer = new DeltaRetirer(store, Repo, TestAuthority.Shared.Credential);
        return await retirer.RetireAsync(admit: null, cancellationToken);
    }

    private static async Task<List<ObjectKey>> ListedAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var listed = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            listed.Add(entry.Key);
        }

        return listed;
    }

    /// <summary>Holds each read for what <c>hold</c> gives its key.</summary>
    private sealed class HeldStore(IObjectStore inner, Func<ObjectKey, TimeSpan> hold) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (hold(key) is { } wait && wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            return await inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>
    /// Holds each delete for what <c>hold</c> gives its key, as a request
    /// already sent is held, whatever the pass's token says; fails the delete
    /// of <c>failing</c>; lets another party delete <see cref="Raced"/> first;
    /// and counts the deletes sent and those still running.
    /// </summary>
    private sealed class DeleteWatchingStore(IObjectStore inner, Func<ObjectKey, TimeSpan> hold, ObjectKey? failing = null)
        : IObjectStore
    {
        private int _count;
        private int _running;

        public Action<int>? Started { get; init; }

        public ObjectKey? Raced { get; init; }

        public int Count => Volatile.Read(ref _count);

        public int Running => Volatile.Read(ref _running);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public async ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _running);
            try
            {
                Started?.Invoke(Interlocked.Increment(ref _count));
                if (hold(key) is { } wait && wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, CancellationToken.None);
                }

                if (key == Raced)
                {
                    _ = await inner.DeleteAsync(key, conditions, CancellationToken.None);
                }

                return key == failing
                    ? throw new IOException("The destination refused the delete.")
                    : await inner.DeleteAsync(key, conditions, CancellationToken.None);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}
