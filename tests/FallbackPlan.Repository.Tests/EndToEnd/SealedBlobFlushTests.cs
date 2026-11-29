using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// Where a sealed data blob is forced to disk (specification 05 §6;
/// ADR-0029 Amendment 9; NFR-PERF-007, NFR-REL-001): by the upload that will
/// put it, not by the archive loop that sealed it. The loop seals a blob and
/// goes on to the next while the blob waits for an upload worker with its
/// spool checkpoint still beside it, so a crash then leaves state a resume may
/// take and nothing uploaded; and no blob is put while its checkpoint remains.
/// </summary>
[TestClass]
public sealed class SealedBlobFlushTests : ArchiveTestHarness
{
    /// <summary>A file of many small blobs at <see cref="ArchiveTestHarness.SmallBlobPolicy"/>.</summary>
    private const int ContentBytes = 3 * 1024 * 1024;

    /// <summary>One upload worker, so that a held put holds the queue behind it.</summary>
    private static CapturePolicy OneUploader { get; } = SmallBlobPolicy with { Concurrency = 1 };

    private static byte[] Content()
    {
        var content = new byte[ContentBytes];
        new Random(7).NextBytes(content);
        return content;
    }

    private FileArchiver CreateArchiver(CapturePolicy policy, RepositoryKeySet keys, IObjectStore store) => new(
        policy, Repo, Writer, KeyGeneration.Zero, keys, store,
        new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

    private int Checkpoints() =>
        Directory.Exists(SpoolDirectory) ? Directory.GetFiles(SpoolDirectory, "blob-*.spool.checkpoint").Length : 0;

    [TestMethod]
    public async Task ASealedBlobWaitingForItsUpload_KeepsItsCheckpoint_WhileTheArchiveGoesOn()
    {
        using var keys = CreateKeys();
        var store = new HeldUploadStore(new DiscardingObjectStore());
        var archiver = CreateArchiver(OneUploader, keys, store);
        var content = Content();

        var session = archiver.OpenSession();
        await using (session)
        {
            using var source = new MemoryStream(content, writable: false);
            var archive = session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None).AsTask();

            // The one worker holds the first blob's put. The loop seals the
            // blobs after it into the queue, where each waits for the worker
            // with its checkpoint, beside the writer the loop goes on with.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await store.WaitForHeldAsync(timeout.Token);

            var most = 0;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (most < 2 && DateTime.UtcNow < deadline && !archive.IsCompleted)
            {
                most = Math.Max(most, Checkpoints());
                await Task.Delay(10, CancellationToken.None);
            }

            store.Release();
            await archive;
            await session.FlushAsync(CancellationToken.None);

            Assert.IsGreaterThanOrEqualTo(
                2,
                most,
                string.Create(CultureInfo.InvariantCulture,
                    $"spool checkpoints seen while the first upload was held: {most}"));
        }

        Assert.AreEqual(0, Checkpoints(), "no checkpoint outlives the uploads");
    }

    [TestMethod]
    public async Task NoBlobIsPut_WhileItsCheckpointRemains()
    {
        using var keys = CreateKeys();
        var store = new CheckpointWatchingStore(new DiscardingObjectStore(), SpoolDirectory);
        var archiver = CreateArchiver(SmallBlobPolicy, keys, store);
        var content = Content();

        var session = archiver.OpenSession();
        await using (session)
        {
            using var source = new MemoryStream(content, writable: false);
            await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);
            await session.FlushAsync(CancellationToken.None);
        }

        Assert.IsGreaterThan(4, store.DataPuts, "the file is many blobs");
        Assert.IsEmpty(store.PutWithCheckpoint, "blobs put while their checkpoint was still beside them");
    }

    /// <summary>Holds the first data blob's put until the test lets it through; everything else passes.</summary>
    private sealed class HeldUploadStore(IObjectStore inner) : IObjectStore
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _first;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public Task WaitForHeldAsync(CancellationToken cancellationToken) => _held.Task.WaitAsync(cancellationToken);

        public void Release() => _release.TrySetResult();

        public async ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken)
        {
            if (key.Value.StartsWith("blobs/data/", StringComparison.Ordinal) && Interlocked.Exchange(ref _first, 1) == 0)
            {
                _held.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
            }

            return await inner.PutAsync(key, openContent, conditions, cancellationToken);
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(
            ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(
            ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>
    /// Reads the blob identifier out of each data blob it is handed and notes
    /// any whose spool checkpoint is still on disk as it is put.
    /// </summary>
    private sealed class CheckpointWatchingStore(IObjectStore inner, string spoolDirectory) : IObjectStore
    {
        private readonly Lock _gate = new();
        private readonly List<BlobId> _putWithCheckpoint = [];
        private int _dataPuts;

        public int DataPuts => Volatile.Read(ref _dataPuts);

        public IReadOnlyList<BlobId> PutWithCheckpoint
        {
            get
            {
                lock (_gate)
                {
                    return [.. _putWithCheckpoint];
                }
            }
        }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public async ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken)
        {
            if (key.Value.StartsWith("blobs/data/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _dataPuts);
                var head = new byte[BlobEnvelope.MaxLength];
                await using (var content = await openContent(cancellationToken))
                {
                    await content.ReadExactlyAsync(head, cancellationToken);
                }

                var blobId = BlobEnvelope.Parse(head).BlobId;
                if (File.Exists(Path.Combine(spoolDirectory, $"blob-{blobId}.spool.checkpoint")))
                {
                    lock (_gate)
                    {
                        _putWithCheckpoint.Add(blobId);
                    }
                }
            }

            return await inner.PutAsync(key, openContent, conditions, cancellationToken);
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(
            ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(
            ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
