using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// A load of the index plane reads eight deltas, and eight checkpoints, at a
/// time, as a full load opens its blobs (ADR-0242 Amendment 3; FR-MAN-002),
/// and takes each in the order the store lists it, so what it finds wrong is
/// reported in that order whichever read comes back first.
/// </summary>
/// <remarks>
/// A catalogue rebuilt over a replica loads the index plane from it: for a
/// restore source or a drill, a heal, or an adoption. A checkpoint is due only
/// once 64 deltas are uncovered, so a load reads up to 63 deltas, and every
/// checkpoint, each a round trip through a destination. It read them one
/// after another.
/// </remarks>
[TestClass]
public sealed class IndexLoadReadAheadTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-index-load-read-ahead", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public async Task ALoad_ReadsEightDeltasAtOnce_ThroughAStoreWithARoundTrip()
    {
        var store = CreateStore();
        await PublishDeltasAsync(store, Sequence(), count: 20);
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));

        var state = await LoadAsync(latent);

        Assert.HasCount(20, state.Deltas);
        Assert.IsEmpty(state.Findings);
        Assert.AreEqual(8, latent.PeakReadsHeld);
    }

    [TestMethod]
    public async Task ALoad_ReadsEightCheckpointsAtOnce_ThroughAStoreWithARoundTrip()
    {
        var store = CreateStore();
        await CheckpointedAsync(store, checkpoints: 10);
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));

        var state = await LoadAsync(latent);

        Assert.HasCount(10, state.Checkpoints);
        Assert.HasCount(20, state.Deltas);
        Assert.IsEmpty(state.Findings);
        Assert.AreEqual(8, latent.PeakReadsHeld);
    }

    [TestMethod]
    public async Task DeltasThatWillNotOpen_AreReportedInListingOrder_ThoughTheFirstListedIsReadLast()
    {
        var store = CreateStore();
        await PublishDeltasAsync(store, Sequence(), count: 12);
        var listed = await ListedAsync(store, "index/delta/");
        Tamper(listed[0]);
        Tamper(listed[1]);

        var state = await LoadAsync(new HeldStore(store, key => key == listed[0] ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero));

        var findings = state.Findings.Where(finding => finding.Detail.Contains("index/delta/", StringComparison.Ordinal)).ToList();
        Assert.HasCount(2, findings);
        Assert.Contains(listed[0].Value, findings[0].Detail, StringComparison.Ordinal);
        Assert.Contains(listed[1].Value, findings[1].Detail, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task CheckpointsThatWillNotOpen_AreReportedInListingOrder_ThoughTheFirstListedIsReadLast()
    {
        var store = CreateStore();
        await CheckpointedAsync(store, checkpoints: 10);
        var listed = await ListedAsync(store, "index/checkpoint/");
        Tamper(listed[0]);
        Tamper(listed[1]);

        var state = await LoadAsync(new HeldStore(store, key => key == listed[0] ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero));

        Assert.HasCount(8, state.Checkpoints);
        Assert.HasCount(20, state.Deltas, "the deltas the two carried are read from their own keys");
        // A checkpoint takes a number of its writer's, so one that will not
        // open may also leave a gap, reported once it is old enough.
        var findings = state.Findings.Where(finding => finding.Detail.Contains("index/checkpoint/", StringComparison.Ordinal)).ToList();
        Assert.HasCount(2, findings);
        Assert.Contains(listed[0].Value, findings[0].Detail, StringComparison.Ordinal);
        Assert.Contains(listed[1].Value, findings[1].Detail, StringComparison.Ordinal);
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

    private WriterSequence Sequence() =>
        new(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));

    private static IndexEntry Entry(int ordinal)
    {
        var objectBytes = new byte[32];
        BitConverter.GetBytes(ordinal).CopyTo(objectBytes, 0);
        objectBytes[31] = 0x5A;

        return new IndexEntry(
            ObjectId.FromBytes(objectBytes),
            BlobId.FromBytes(Enumerable.Repeat((byte)(ordinal % 200), 16).ToArray()),
            PhysicalOffset: 88,
            StoredLength: 4096,
            CompressionProfileValue: 0x0001,
            EncryptionProfileValue: 0x0001,
            IndexEntryType.Insertion);
    }

    private static async Task PublishDeltasAsync(IObjectStore store, WriterSequence sequence, int count, int first = 0)
    {
        using var publisher = new IndexPublisher(store, Repo, Writer, TestAuthority.Shared.Credential, sequence, highestIndexGenerationSeen: 0);
        for (var index = 0; index < count; index++)
        {
            await publisher.PublishDeltaAsync(0, [], [Entry(first + index)], CancellationToken.None);
        }
    }

    /// <summary>Publishes two deltas and a checkpoint carrying them, <paramref name="checkpoints"/> times.</summary>
    private async Task CheckpointedAsync(LocalFileSystemObjectStore store, int checkpoints)
    {
        var sequence = Sequence();
        for (var round = 0; round < checkpoints; round++)
        {
            await PublishDeltasAsync(store, sequence, count: 2, first: round * 2);
            using var checkpointer = new IndexCheckpointer(store, Repo, Writer, TestAuthority.Shared.Credential, sequence);
            Assert.ContainsSingle(await checkpointer.CheckpointAsync(0, threshold: 2, CancellationToken.None));
        }
    }

    private static async Task<IndexState> LoadAsync(IObjectStore store)
    {
        using var loader = new IndexLoader(store, Repo, TestAuthority.Shared.Credential);
        return await loader.LoadAsync(
            currentGeneration: 0, IndexLoader.GapPatienceGenerations, isSequenceAccountedAsync: null, blobState: null,
            CancellationToken.None);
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

    /// <summary>Flips an object's last byte, so it frames but does not authenticate.</summary>
    private void Tamper(ObjectKey key)
    {
        var path = Path.Combine(_root, "store", key.Value);
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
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
}
