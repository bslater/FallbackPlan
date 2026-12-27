using System.Collections.Concurrent;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Replication.Tests;

/// <summary>
/// A read-back reads the record it proves each blob by for several blobs at
/// once, and tallies each in the order the blobs were named (ADR-0245;
/// FR-VER-001, NFR-PERF-001), so it proves and fails the same blobs, in the
/// same order, as a read-back one blob at a time.
/// </summary>
/// <remarks>
/// <para>
/// A pass proves up to 256 of a new backup's blobs at a destination
/// (ADR-0199) besides its rotating sample, each by one record read from it
/// once it is open. Read one blob after another, through an object store,
/// that was a round trip a blob after the opens were done.
/// </para>
/// <para>
/// What is read at once is bounded twice: eight reads, and the window's
/// budget of bytes, so eight of the largest records are never held
/// together. The digest tier, which reads whole blobs against a budget of
/// its own, is spent in the order named, as before.
/// </para>
/// </remarks>
[TestClass]
public sealed class ReadBackProofAheadTests
{
    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("b0b1b2b3b4b5b6b7b8b9babbbcbdbebf"));

    private string _root = null!;
    private string _replicaPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"fbp-proof-ahead-{Guid.NewGuid():N}");
        _replicaPath = Path.Combine(_root, "replica");
        Directory.CreateDirectory(_replicaPath);
    }

    [TestCleanup]
    public void TearDown()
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

    [TestMethod]
    public async Task AProof_HoldsEightRecordReadsInFlight_ThroughAStoreWithARoundTrip_AndProvesEveryBlobByItsTag()
    {
        var local = new LocalFileSystemObjectStore(_replicaPath);
        var (repository, blobs) = await SeedAsync(local, count: 12, recordLength: 2048);
        using (repository)
        {
            var replica = new ProofStore(local, TimeSpan.FromMilliseconds(100));

            var outcome = await ReplicaVerifier.ProveSealedAsync(
                replica, [.. blobs.Select(blob => blob.Key.Value)], repository, CancellationToken.None);

            Assert.AreEqual(12, outcome.Passed);
            Assert.AreEqual(12, outcome.Sealed, "each blob is proved by its own record's tag");
            Assert.IsEmpty(outcome.Failed);
            Assert.AreEqual(8, replica.PeakRecordReads);
        }
    }

    [TestMethod]
    [DataRow(false, DisplayName = "stored as they open")]
    [DataRow(true, DisplayName = "compressed to a fraction of what they open to")]
    public async Task RecordsOfSixMebibytes_AreReadTwoAtATime_WithinTheWindowsBudget(bool compressed)
    {
        var local = new LocalFileSystemObjectStore(_replicaPath);
        var (repository, blobs) = await SeedAsync(local, count: 4, recordLength: 6 * 1024 * 1024, compressed: compressed);
        using (repository)
        {
            var replica = new ProofStore(local, TimeSpan.FromMilliseconds(100));

            var outcome = await ReplicaVerifier.ProveSealedAsync(
                replica, [.. blobs.Select(blob => blob.Key.Value)], repository, CancellationToken.None);

            Assert.AreEqual(4, outcome.Passed);
            Assert.AreEqual(2, replica.PeakRecordReads, "two of them fit the 16 MiB window, and a third does not");
        }
    }

    [TestMethod]
    public async Task FailuresAreNamedInTheOrderTheBlobsWereNamed_ThoughTheirReadsAnswerOutOfOrder()
    {
        var local = new LocalFileSystemObjectStore(_replicaPath);
        var (repository, blobs) = await SeedAsync(local, count: 6, recordLength: 2048);
        using (repository)
        {
            var named = blobs.Select(blob => blob.Key).Reverse().ToList();
            Rot(named[1]);
            Rot(named[4]);
            var replica = new ProofStore(local, TimeSpan.FromMilliseconds(20), held: named[1], later: named[4]);

            var outcome = await ReplicaVerifier.ProveSealedAsync(
                replica, [.. named.Select(key => key.Value)], repository, CancellationToken.None);

            Assert.IsTrue(replica.LaterAskedWhileHeld, "the later blob's record was read while the earlier one's was held");
            CollectionAssert.AreEqual(new[] { named[1].Value, named[4].Value }, outcome.Failed.ToArray());
            Assert.AreEqual(4, outcome.Passed);
            Assert.AreEqual(4, outcome.Sealed);
        }
    }

    [TestMethod]
    public async Task TheDigestTier_SpendsItsBudgetOnTheSealedBlobsInTheOrderNamed()
    {
        var local = new LocalFileSystemObjectStore(_replicaPath);
        var (repository, blobs) = await SeedAsync(local, count: 4, recordLength: 2048, sealedContent: true);
        using (repository)
        {
            var named = Enumerable.Reverse(blobs).ToList();
            var digests = named.ToDictionary(blob => blob.BlobId, blob => blob.Digest);
            var preimage = new FileInfo(PathFor(named[0].Key)).Length - 16;
            Assert.IsTrue(named.All(blob => new FileInfo(PathFor(blob.Key)).Length - 16 == preimage), "the blobs are the same size");
            var replica = new ProofStore(local, TimeSpan.FromMilliseconds(20));

            var outcome = await ReplicaVerifier.ProveSealedAsync(
                replica, [.. named.Select(blob => blob.Key.Value)], repository, CancellationToken.None,
                signedDigestOf: id => digests.GetValueOrDefault(id),
                digestByteBudget: (2 * preimage) + 1);

            Assert.AreEqual(2, outcome.Digest);
            CollectionAssert.AreEquivalent(new[] { named[0].Key.Value, named[1].Key.Value }, outcome.Proved.ToArray());
            Assert.IsEmpty(outcome.Failed);
        }
    }

    [TestMethod]
    public async Task ARecordReadThatFails_FailsTheProof_AndLeavesNoReadRunning()
    {
        var local = new LocalFileSystemObjectStore(_replicaPath);
        var (repository, blobs) = await SeedAsync(local, count: 6, recordLength: 2048);
        using (repository)
        {
            var replica = new ProofStore(local, TimeSpan.FromMilliseconds(200), failsAt: blobs[2].Key);

            await Assert.ThrowsExactlyAsync<IOException>(async () => await ReplicaVerifier.ProveSealedAsync(
                replica, [.. blobs.Select(blob => blob.Key.Value)], repository, CancellationToken.None));

            Assert.IsGreaterThan(1, replica.PeakRecordReads, "the failing read was not one of several in flight");
            Assert.AreEqual(0, replica.ReadsRunning);
        }
    }

    /// <summary>Flips a byte inside a blob's one record, which its footer does not cover.</summary>
    private void Rot(ObjectKey key)
    {
        var path = PathFor(key);
        var bytes = File.ReadAllBytes(path);
        bytes[1000] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
    }

    private string PathFor(ObjectKey key) =>
        Path.Combine(_replicaPath, key.Value.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// A repository at the replica and <paramref name="count"/> blobs in it of
    /// one record each: metadata blobs whose records this side can open, or
    /// write-only data blobs sealed to a key it does not hold, with the
    /// digest the writer would sign for each.
    /// </summary>
    private async Task<(OpenedRepository Repository, List<(ObjectKey Key, BlobId BlobId, byte[] Digest)> Blobs)> SeedAsync(
        LocalFileSystemObjectStore replica, int count, int recordLength, bool sealedContent = false, bool compressed = false)
    {
        var repository = await RepositoryLifecycle.CreateAsync(
            replica, TestAuthority.Shared.Credential.Clone(), new byte[16], Argon2Parameters.CreationMinimums,
            createdBy: "proof-ahead-tests", 1_722_600_000_000, CancellationToken.None);

        var spool = Path.Combine(_root, "spool");
        Directory.CreateDirectory(spool);
        var classKey = repository.Keys.DeriveClassKey(BlobClass.Metadata, KeyGeneration.Zero);
        using var ids = new ObjectIdDeriver(repository.Keys.ContentIdKey);
        using var storeKeys = new StoreBlobKeyDeriver(repository.Keys.KeyIdKey);
        var blobs = new List<(ObjectKey Key, BlobId BlobId, byte[] Digest)>();
        for (var index = 0; index < count; index++)
        {
            var version = FormatVersions.ContainerVersion(repository.Descriptor.FormatVersion, dataClass: false);
            await using var writer = sealedContent
                ? BlobWriter.CreateSealed(
                    repository.RepositoryId, Writer, KeyGeneration.Zero, classKey, repository.Keys.SealingPublicKey,
                    blobCounter: (ulong)index + 1, EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, spool, version)
                : BlobWriter.Create(
                    repository.RepositoryId, Writer, KeyGeneration.Zero, BlobClass.Metadata, classKey,
                    blobCounter: (ulong)index + 1, EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, spool, version);

            var payload = new byte[recordLength];
            if (compressed)
            {
                payload.AsSpan().Fill((byte)index);
                var frame = new byte[recordLength];
                using var codec = new ZstdSegmentCodec(level: 3, maximumSegmentBytes: recordLength);
                Assert.IsTrue(codec.TryCompressForStorage(payload, 500, frame, out var written), "a run of one byte compresses");
                await writer.AppendRecordAsync(
                    ObjectType.SegmentRecord, ids.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(payload)),
                    CompressionProfile.ZstdV1, (ulong)payload.Length, frame.AsMemory(0, written), CancellationToken.None);
            }
            else
            {
                Random.Shared.NextBytes(payload);
                await writer.AppendRecordAsync(
                    ObjectType.SegmentRecord, ids.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(payload)),
                    CompressionProfile.None, (ulong)payload.Length, payload, CancellationToken.None);
            }

            await using var sealedBlob = await writer.SealAsync(CancellationToken.None);
            var key = BlobStoreKeys.ForBlob(sealedBlob.BlobClass, storeKeys.Derive(sealedBlob.BlobId));
            var put = await replica.PutAsync(key, sealedBlob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
            Assert.AreEqual(PutOutcome.Created, put.Outcome);

            var bytes = File.ReadAllBytes(PathFor(key));
            blobs.Add((key, sealedBlob.BlobId, SHA256.HashData(bytes.AsSpan(0, bytes.Length - 16))));
        }

        return (repository, blobs);
    }

    /// <summary>
    /// Holds every read a fixed time, and counts as a record read each read
    /// of a blob after the three its open makes. It can hold one blob's
    /// record read until another's is asked for, or two seconds have passed,
    /// and fail one blob's record read after a short wait while holding the
    /// rest beyond it.
    /// </summary>
    private sealed class ProofStore(
        IObjectStore inner, TimeSpan hold, ObjectKey? held = null, ObjectKey? later = null, ObjectKey? failsAt = null)
        : IObjectStore
    {
        private const int OpenReads = 3;

        private readonly ConcurrentDictionary<ObjectKey, int> _readsOf = new();
        private readonly TaskCompletionSource _laterAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _recordReads;
        private int _peakRecordReads;
        private int _reads;
        private int _holding;

        public int PeakRecordReads => Volatile.Read(ref _peakRecordReads);

        public int ReadsRunning => Volatile.Read(ref _reads);

        public bool LaterAskedWhileHeld { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var record = _readsOf.AddOrUpdate(key, 1, (_, reads) => reads + 1) > OpenReads;
            Interlocked.Increment(ref _reads);
            if (record)
            {
                var running = Interlocked.Increment(ref _recordReads);
                int peak;
                while (running > (peak = Volatile.Read(ref _peakRecordReads))
                    && Interlocked.CompareExchange(ref _peakRecordReads, running, peak) != peak)
                {
                }
            }

            try
            {
                if (record && key == later && !_laterAsked.Task.IsCompleted)
                {
                    LaterAskedWhileHeld = Volatile.Read(ref _holding) > 0;
                    _laterAsked.TrySetResult();
                }

                if (record && key == failsAt)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
                    throw new IOException($"the read of {key} failed");
                }

                if (record && key == held)
                {
                    Interlocked.Increment(ref _holding);
                    try
                    {
                        await Task.WhenAny(_laterAsked.Task, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _holding);
                    }
                }

                await Task.Delay(hold, record && failsAt is not null ? CancellationToken.None : cancellationToken);
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                if (record)
                {
                    Interlocked.Decrement(ref _recordReads);
                }

                Interlocked.Decrement(ref _reads);
            }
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
