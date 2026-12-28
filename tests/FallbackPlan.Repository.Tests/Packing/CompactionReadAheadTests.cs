using System.Collections.Concurrent;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// A compaction opens eight candidates at a time
/// ([ADR-0242 Amendment 9](../../../docs/adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-9-2026-12--a-compaction-opens-eight-candidates-at-a-time)):
/// while it carries one candidate's records, it opens the candidates named
/// after it, and it carries each in the order named, whatever order the
/// opens come back in. A candidate that will not open is refused in its
/// turn, as it is one wide. Keeps FR-GC-011: the rewrite carries what is
/// live, byte for byte as one wide carries it. Keeps NFR-PERF-001: no more
/// than eight candidates are held open at once.
/// </summary>
[TestClass]
public sealed class CompactionReadAheadTests : IDisposable
{
    private const int RecordsInABlob = 6;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("5152535455565758595a5b5c5d5e5f60"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff"));

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-compaction-read-ahead-tests", Guid.NewGuid().ToString("n"));

    private string SpoolDirectory => Path.Combine(_root, "spool");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public async Task ACompaction_OpensEightCandidatesAtOnce_AndOneWideOne()
    {
        using var world = await WorldAsync(blobs: 10);

        var oneWide = new LatentObjectStore(world.Store, TimeSpan.FromMilliseconds(5));
        await CompactAsync(world, oneWide, sourcesInFlight: 1);
        var eightWide = new LatentObjectStore(world.Store, TimeSpan.FromMilliseconds(100));
        await CompactAsync(world, eightWide);

        Assert.AreEqual(2, oneWide.PeakReadsHeld, "one open at a time, its footer and envelope asked for together");
        Assert.AreEqual(16, eightWide.PeakReadsHeld, "eight opens at once, each holding its footer and envelope");
    }

    [TestMethod]
    public async Task CandidatesOpenedAtOnce_AreCarriedInTheOrderNamed_ThoughTheFirstOpensLast()
    {
        using var world = await WorldAsync(blobs: 4);
        var oneWide = await CompactAsync(world, world.Store, sourcesInFlight: 1);

        var first = world.Sources[0].Key;
        var holding = new HoldingStore(world.Store) { Holds = key => key == first, Hold = TimeSpan.FromMilliseconds(300) };
        var eightWide = await CompactAsync(world, holding);

        Assert.AreEqual(oneWide, eightWide);
        Assert.IsTrue(holding.OthersAskedWhileHeld, "the candidates after the first were not opened while it was");
    }

    [TestMethod]
    public async Task TheFirstCandidateInOrderThatWillNotOpen_IsTheOneRefused_ThoughALaterOneFailsFirst()
    {
        using var world = await WorldAsync(blobs: 6);
        await world.Store.DeleteAsync(world.Sources[1].Key, DeleteConditions.None, CancellationToken.None);
        await world.Store.DeleteAsync(world.Sources[4].Key, DeleteConditions.None, CancellationToken.None);

        var oneWide = await Assert.ThrowsExactlyAsync<BlobFormatException>(async () =>
            await CompactAsync(world, world.Store, sourcesInFlight: 1));
        var second = world.Sources[1].Key;
        var holding = new HoldingStore(world.Store) { Holds = key => key == second, Hold = TimeSpan.FromMilliseconds(300) };
        var eightWide = await Assert.ThrowsExactlyAsync<BlobFormatException>(async () =>
            await CompactAsync(world, holding));

        Assert.AreEqual(oneWide.Message, eightWide.Message);
        Assert.Contains(world.Sources[1].Key.Value, eightWide.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ACompactionStoppedByADamagedRecord_CancelsTheOpensStillRunning_AndLeavesNoneRunning()
    {
        using var world = await WorldAsync(blobs: 9);
        var damaged = world.Sources[0].Bytes.ToArray();
        damaged[(int)world.Sources[0].Table[0].PhysicalOffset + RecordHeader.Length - 1] ^= 0xFF;
        await OverwriteAsync(world.Store, world.Sources[0].Key, damaged);

        var first = world.Sources[0].Key;
        var holding = new HoldingStore(world.Store) { Holds = key => key != first, Hold = TimeSpan.FromSeconds(30) };
        await Assert.ThrowsExactlyAsync<BlobFormatException>(async () => await CompactAsync(world, holding));

        Assert.AreEqual(7, holding.Cancelled, "the seven candidates after the first were not each cancelled mid-open");
        Assert.AreEqual(0, holding.Running, "an open was left running once the compaction had refused");
    }

    [TestMethod]
    public async Task CandidatesOfSeveralKeyGenerations_OpenedAtOnce_CompactAsTheyDoOneWide()
    {
        using var world = await WorldAsync(blobs: 10, generations: 5);

        var oneWide = await CompactAsync(world, world.Store, sourcesInFlight: 1);
        var eightWide = await CompactAsync(world, new LatentObjectStore(world.Store, TimeSpan.FromMilliseconds(20)));

        Assert.AreEqual(oneWide, eightWide);
    }

    [TestMethod]
    public async Task ACandidateWithNothingLive_IsNeverOpened()
    {
        using var world = await WorldAsync(blobs: 3);
        var holding = new HoldingStore(world.Store);
        CompactionSource[] candidates =
        [
            Every(world.Sources[0]),
            new(world.Sources[1].Key, world.Sources[1].BlobId, []),
            Every(world.Sources[2]),
        ];

        await CompactAsync(world, holding, candidates: candidates);

        Assert.DoesNotContain(world.Sources[1].Key, holding.Asked);
        Assert.HasCount(2, holding.Asked);
    }

    private static CompactionSource Every(WrittenBlob source) =>
        new(source.Key, source.BlobId, [.. source.Table.Where((_, at) => at % 2 == 0)]);

    private async Task<World> WorldAsync(int blobs, int generations = 1)
    {
        var authority = DeriveAuthority();
        var keys = RepositoryKeySet.FromWriteCredential(authority.Credential);
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        var sources = new List<WrittenBlob>();
        for (var blob = 0; blob < blobs; blob++)
        {
            var random = new Random(blob + 1);
            var payloads = Enumerable.Range(0, RecordsInABlob).Select(index =>
            {
                var payload = new byte[512 + (index * 32)];
                random.NextBytes(payload);
                return payload;
            }).ToList();
            sources.Add(await WriteBlobAsync(
                store, keys, authority, payloads, counter: (ulong)blob + 1, new KeyGeneration((uint)(blob % generations))));
        }

        return new World(authority, keys, store, sources);
    }

    /// <summary>
    /// Compacts every other record of each source, or of
    /// <paramref name="candidates"/> where given, through
    /// <paramref name="through"/>; and describes what it produced, each record
    /// as its identity, framing and sealed bytes and each blob with what it
    /// drained.
    /// </summary>
    private async Task<string> CompactAsync(
        World world, IObjectStore through, int? sourcesInFlight = null, IReadOnlyList<CompactionSource>? candidates = null)
    {
        using var compactor = sourcesInFlight is { } width
            ? new BlobCompactor(
                Repo, Writer, KeyGeneration.Zero, world.Keys, CapturePolicy.Default, through, new SequentialCounters(),
                SpoolDirectory, FormatVersions.RelocatableRecords) { SourcesInFlight = width }
            : new BlobCompactor(
                Repo, Writer, KeyGeneration.Zero, world.Keys, CapturePolicy.Default, through, new SequentialCounters(),
                SpoolDirectory, FormatVersions.RelocatableRecords);

        var produced = await compactor.CompactAsync(
            candidates ?? [.. world.Sources.Select(Every)], CancellationToken.None);
        var described = new List<string>();
        foreach (var blob in produced)
        {
            var bytes = await BytesOfAsync(blob.Sealed);
            described.Add(string.Join(',', blob.Sealed.RecordTable.Select(entry =>
                $"{entry.ObjectId}:{entry.Ordinal}:{entry.PhysicalOffset}:{entry.StoredLength}:"
                + Convert.ToHexString(bytes.AsSpan(
                    (int)entry.PhysicalOffset + RecordHeader.Length,
                    RecordFraming.PrefixLength(FormatVersions.RelocatableRecords, BlobClass.Data)
                        + (int)entry.StoredLength + RecordCipher.TagLength))))
                + ";" + string.Join(',', blob.Drained));
            await blob.Sealed.DisposeAsync();
        }

        return string.Join('|', described);
    }

    private static RepositoryReadAuthority DeriveAuthority()
    {
        using var passphrase = Passphrase.Create("a repository compacted eight wide");
        var salt = Enumerable.Repeat((byte)0x4D, KekDerivation.SaltLength).ToArray();
        return WriteOnlyDerivation.Derive(passphrase, TinyParameters, salt, KdfValidationMode.OpenRepository);
    }

    private async ValueTask<WrittenBlob> WriteBlobAsync(
        LocalFileSystemObjectStore store,
        RepositoryKeySet keys,
        RepositoryReadAuthority authority,
        IReadOnlyList<byte[]> payloads,
        ulong counter,
        KeyGeneration generation)
    {
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var structureKey = authority.Credential.DeriveMetadataKey(generation);
        SealedBlob sealedBlob;
        try
        {
            var writer = BlobWriter.CreateSealed(
                Repo,
                Writer,
                generation,
                structureKey,
                authority.Credential.SealingPublicKey,
                counter,
                EncryptionProfile.Aes256GcmV1,
                BlobWriteProfile.LocalDefault,
                SpoolDirectory,
                formatVersion: FormatVersions.RelocatableRecords);

            await using (writer.ConfigureAwait(false))
            {
                foreach (var payload in payloads)
                {
                    await writer.AppendRecordAsync(
                        ObjectType.SegmentRecord,
                        deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(payload)),
                        CompressionProfile.None,
                        (ulong)payload.Length,
                        payload,
                        CancellationToken.None);
                }

                sealedBlob = await writer.SealAsync(CancellationToken.None);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }

        await using (sealedBlob.ConfigureAwait(false))
        {
            var bytes = await BytesOfAsync(sealedBlob);
            using var keyDeriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
            var key = BlobStoreKeys.ForBlob(sealedBlob.BlobClass, keyDeriver.Derive(sealedBlob.BlobId));
            var put = await store.PutAsync(key, sealedBlob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
            Assert.AreEqual(PutOutcome.Created, put.Outcome);
            return new WrittenBlob(key, sealedBlob.BlobId, bytes, [.. sealedBlob.RecordTable]);
        }
    }

    private static async Task<byte[]> BytesOfAsync(SealedBlob blob)
    {
        await using var content = await blob.OpenContentAsync(CancellationToken.None);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, CancellationToken.None);
        return buffer.ToArray();
    }

    private static async Task OverwriteAsync(LocalFileSystemObjectStore store, ObjectKey key, byte[] bytes)
    {
        await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
        var put = await store.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false)),
            PutConditions.IfNotExists,
            CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
    }

    private sealed record WrittenBlob(ObjectKey Key, BlobId BlobId, byte[] Bytes, IReadOnlyList<RecordTableEntry> Table);

    private sealed record World(
        RepositoryReadAuthority Authority,
        RepositoryKeySet Keys,
        LocalFileSystemObjectStore Store,
        IReadOnlyList<WrittenBlob> Sources) : IDisposable
    {
        public void Dispose()
        {
            Keys.Dispose();
            Authority.Dispose();
        }
    }

    /// <summary>
    /// Which blobs a compaction asked about, and how many of its requests
    /// are still running; the metadata of each blob <see cref="Holds"/>
    /// names is answered only after <see cref="Hold"/>, and whether another
    /// blob was asked about meanwhile, and how many holds were cancelled,
    /// are kept.
    /// </summary>
    private sealed class HoldingStore(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentQueue<ObjectKey> _asked = new();
        private int _running;
        private int _holding;
        private int _askedWhileHeld;
        private int _cancelled;

        public Func<ObjectKey, bool> Holds { get; init; } = _ => false;

        public TimeSpan Hold { get; init; }

        public IReadOnlyList<ObjectKey> Asked => [.. _asked];

        public int Running => Volatile.Read(ref _running);

        public bool OthersAskedWhileHeld => Volatile.Read(ref _askedWhileHeld) > 0;

        public int Cancelled => Volatile.Read(ref _cancelled);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public async ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
        {
            _asked.Enqueue(key);
            Interlocked.Increment(ref _running);
            try
            {
                if (Holds(key))
                {
                    Interlocked.Increment(ref _holding);
                    try
                    {
                        await Task.Delay(Hold, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref _cancelled);
                        throw;
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _holding);
                    }
                }
                else if (Volatile.Read(ref _holding) > 0)
                {
                    Interlocked.Increment(ref _askedWhileHeld);
                }

                return await inner.GetMetadataAsync(key, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _running);
            try
            {
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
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

    private sealed class SequentialCounters : IBlobCounterAllocator
    {
        private ulong _next = 2000;

        public ulong AllocateNext() => ++_next;

        public void MarkAccounted(ulong blobCounter)
        {
        }
    }
}
