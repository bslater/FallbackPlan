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

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// A compaction reads each candidate's live records in runs
/// ([ADR-0256](../../../docs/adr/0256-a-compaction-reads-each-candidates-live-records-in-runs.md)):
/// a record the run it holds does not cover is read with the live records
/// named after it in the same blob, within the window and bridge a
/// coalesced read uses, and carried exactly as a read of it alone would
/// carry it. Keeps FR-GC-011: the rewrite carries what is live and nothing
/// else. Keeps NFR-PERF-001: a run is held one at a time, and is never longer
/// than its window or than the one record it starts at.
/// </summary>
[TestClass]
public sealed class CompactionRunTests : IDisposable
{
    private const int RecordsInABlob = 12;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("4142434445464748494a4b4c4d4e4f50"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("e0e1e2e3e4e5e6e7e8e9eaebecedeeef"));

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private static readonly PrefetchPolicy Alone = PrefetchPolicy.Default with { CoalesceWindowBytes = 0 };

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-compaction-run-tests", Guid.NewGuid().ToString("n"));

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
    public async Task ACandidatesLiveRecords_AreReadInOneRun()
    {
        using var world = await WorldAsync(blobs: 1);
        var source = world.Sources[0];

        var compacted = await CompactAsync(world, [Every(source, other: 2)]);

        Assert.AreEqual(1, compacted.RecordReads(source).Count, "the six live records were not read in one run");
        Assert.AreEqual(6, (await CompactAsync(world, [Every(source, other: 2)], Alone)).RecordReads(source).Count);
    }

    [TestMethod]
    public async Task EachCandidate_IsReadInARunOfItsOwn()
    {
        using var world = await WorldAsync(blobs: 2);

        var compacted = await CompactAsync(world, [.. world.Sources.Select(source => Every(source, other: 2))]);

        foreach (var source in world.Sources)
        {
            Assert.AreEqual(1, compacted.RecordReads(source).Count, "a candidate was not read in one run");
        }
    }

    [TestMethod]
    public async Task ACompactionInRuns_ProducesWhatACompactionReadingEachRecordAloneProduces()
    {
        using var world = await WorldAsync(blobs: 2);
        CompactionSource[] candidates =
        [
            Every(world.Sources[0], other: 2),
            new(world.Sources[1].Key, world.Sources[1].BlobId, [.. world.Sources[1].Table.Where((_, at) => at % 3 != 1)]),
        ];

        var alone = await CompactAsync(world, candidates, Alone);
        var runs = await CompactAsync(world, candidates);

        Assert.AreEqual(alone.Produced, runs.Produced);
        Assert.IsLessThan(alone.Reads.Count, runs.Reads.Count);
        foreach (var (key, offset, length) in runs.Reads)
        {
            var blob = world.Sources.Single(source => source.Key == key);
            Assert.IsLessThanOrEqualTo(blob.Length, offset + length, "a read ran past its blob's end");
        }
    }

    [TestMethod]
    public async Task LiveRecordsNamedOutOfTheirOrder_AreReadInOneRun_AndCarriedInTheOrderNamed()
    {
        using var world = await WorldAsync(blobs: 1);
        var source = world.Sources[0];
        var named = Every(source, other: 2).Live.Reverse().ToArray();

        var compacted = await CompactAsync(world, [new CompactionSource(source.Key, source.BlobId, named)]);

        Assert.AreEqual(1, compacted.RecordReads(source).Count, "a run did not reach back for the records named after it");
        CollectionAssert.AreEqual(
            named.Select(entry => entry.ObjectId.ToString()).ToArray(),
            compacted.Produced.Split('|')[0].Split(',').Select(carried => carried.Split(':')[0]).ToArray());
    }

    [TestMethod]
    public async Task ADamagedRecord_AmongItsNeighbours_IsRefusedAsItIsAlone()
    {
        using var world = await WorldAsync(blobs: 1);
        var source = world.Sources[0];
        var damaged = source.Bytes.ToArray();
        damaged[(int)source.Table[6].PhysicalOffset + RecordHeader.Length - 1] ^= 0xFF;
        await OverwriteAsync(world.Store, source.Key, damaged);

        var alone = await Assert.ThrowsExactlyAsync<BlobFormatException>(async () =>
            await CompactAsync(world, [Every(source, other: 2)], Alone));
        var runs = await Assert.ThrowsExactlyAsync<BlobFormatException>(async () =>
            await CompactAsync(world, [Every(source, other: 2)]));

        Assert.AreEqual(alone.Message, runs.Message);
        Assert.Contains(source.Table[6].ObjectId.ToString(), runs.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ARunTheStoreWillNotServe_LeavesEachRecordToBeReadAlone()
    {
        using var world = await WorldAsync(blobs: 1);
        var source = world.Sources[0];
        var alone = await CompactAsync(world, [Every(source, other: 2)], Alone);

        var refusing = await CompactAsync(world, [Every(source, other: 2)], refuseLongerThan: world.LongestRecord);

        Assert.IsGreaterThan(0, refusing.Refused, "no run was asked for");
        Assert.AreEqual(alone.Produced, refusing.Produced);
        Assert.AreEqual(6 + refusing.Refused, refusing.RecordReads(source).Count);
    }

    [TestMethod]
    public async Task NoRun_IsLongerThanItsWindow_OrThanTheOneRecordItStartsAt()
    {
        using var world = await WorldAsync(blobs: 1);
        var source = world.Sources[0];
        const int window = 4 * 1024;

        var compacted = await CompactAsync(
            world, [new CompactionSource(source.Key, source.BlobId, source.Table)], PrefetchPolicy.Default with { CoalesceWindowBytes = window });

        var reads = compacted.RecordReads(source);
        Assert.IsGreaterThan(1, reads.Count, "the window let one run cover the blob");
        Assert.IsLessThan(RecordsInABlob, reads.Count, "the window let no run cover two records");
        foreach (var (_, _, length) in reads)
        {
            Assert.IsLessThanOrEqualTo(Math.Max(window, world.LongestRecord), length);
        }
    }

    [TestMethod]
    public async Task ARun_BridgesNoGapWiderThanItsBridge()
    {
        using var world = await WorldAsync(blobs: 1);
        var source = world.Sources[0];
        var live = new CompactionSource(
            source.Key, source.BlobId, [source.Table[0], source.Table[1], source.Table[2], source.Table[6], source.Table[7]]);

        var bridged = await CompactAsync(world, [live]);
        var unbridged = await CompactAsync(world, [live], PrefetchPolicy.Default with { MaximumBridgeBytes = 0 });

        Assert.AreEqual(1, bridged.RecordReads(source).Count, "the default bridge did not cross three dead records");
        var reads = unbridged.RecordReads(source);
        Assert.HasCount(2, reads);
        foreach (var dead in source.Table.Skip(3).Take(3))
        {
            Assert.IsFalse(
                reads.Any(read => read.Offset <= (long)dead.PhysicalOffset && (long)dead.PhysicalOffset < read.Offset + read.Length),
                "a run bridged a gap wider than its bridge");
        }
    }

    [TestMethod]
    public async Task ARunEndsAtTheFirstRecordThatDoesNotJoin_SoNoRecordIsReadTwice()
    {
        // Record 1 lies against record 0, but is named after record 6, which
        // lies beyond the bridge: a run planned past record 6 would be let go
        // when record 6 is read, and record 1 read again.
        using var world = await WorldAsync(blobs: 1);
        var source = world.Sources[0];
        var live = new CompactionSource(source.Key, source.BlobId, [source.Table[0], source.Table[6], source.Table[1]]);

        var compacted = await CompactAsync(world, [live], PrefetchPolicy.Default with { MaximumBridgeBytes = 0 });

        foreach (var entry in live.Live)
        {
            Assert.AreEqual(
                1,
                compacted.RecordReads(source).Count(read =>
                    read.Offset <= (long)entry.PhysicalOffset && (long)entry.PhysicalOffset < read.Offset + read.Length),
                $"record {entry.Ordinal} was not read exactly once");
        }
    }

    private static CompactionSource Every(WrittenBlob source, int other) =>
        new(source.Key, source.BlobId, [.. source.Table.Where((_, at) => at % other == 0)]);

    private async Task<World> WorldAsync(int blobs)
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
                var payload = new byte[1024 + (index * 16)];
                random.NextBytes(payload);
                return payload;
            }).ToList();
            sources.Add(await WriteBlobAsync(store, keys, authority, payloads, counter: (ulong)blob + 1));
        }

        long longest = 0;
        foreach (var source in sources)
        {
            using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
            using var reader = await BlobReader.OpenAsync(
                store, source.Key, source.Length, Repo, StructureKeys(authority.Credential), deriver,
                CancellationToken.None, sealedContentKeyOpener: null);
            longest = Math.Max(longest, source.Table.Max(reader.RecordLength));
        }

        return new World(authority, keys, store, sources, longest);
    }

    private async Task<Compacted> CompactAsync(
        World world, IReadOnlyList<CompactionSource> candidates, PrefetchPolicy? runs = null, long? refuseLongerThan = null)
    {
        var recording = new RecordingStore(world.Store) { RefuseLongerThan = refuseLongerThan };
        using var compactor = new BlobCompactor(
            Repo,
            Writer,
            KeyGeneration.Zero,
            world.Keys,
            CapturePolicy.Default,
            recording,
            new SequentialCounters(),
            SpoolDirectory,
            FormatVersions.RelocatableRecords);
        if (runs is not null)
        {
            compactor.RunPolicy = runs;
        }

        var produced = await compactor.CompactAsync(candidates, CancellationToken.None);
        var described = new List<string>();
        foreach (var blob in produced)
        {
            var bytes = await BytesOfAsync(blob.Sealed);
            described.Add(string.Join(',', blob.Sealed.RecordTable.Select(entry =>
                $"{entry.ObjectId}:{entry.Ordinal}:{entry.PhysicalOffset}:{entry.StoredLength}:"
                + Convert.ToHexString(SealedBytesOf(bytes, entry))))
                + ";" + string.Join(',', blob.Drained));
            await blob.Sealed.DisposeAsync();
        }

        return new Compacted(string.Join('|', described), recording.Reads, recording.Refused, world.Sources);
    }

    private static RepositoryReadAuthority DeriveAuthority()
    {
        using var passphrase = Passphrase.Create("a repository compacted in runs");
        var salt = Enumerable.Repeat((byte)0x3C, KekDerivation.SaltLength).ToArray();
        return WriteOnlyDerivation.Derive(passphrase, TinyParameters, salt, KdfValidationMode.OpenRepository);
    }

    private static Func<BlobClass, KeyGeneration, byte[]> StructureKeys(RepositoryWriteCredential credential) =>
        (blobClass, generation) => blobClass == BlobClass.Metadata
            ? credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException("a write-only holder was asked for a data key");

    private async ValueTask<WrittenBlob> WriteBlobAsync(
        LocalFileSystemObjectStore store,
        RepositoryKeySet keys,
        RepositoryReadAuthority authority,
        IReadOnlyList<byte[]> payloads,
        ulong counter)
    {
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var structureKey = authority.Credential.DeriveMetadataKey(KeyGeneration.Zero);
        SealedBlob sealedBlob;
        try
        {
            var writer = BlobWriter.CreateSealed(
                Repo,
                Writer,
                KeyGeneration.Zero,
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
            return new WrittenBlob(key, sealedBlob.BlobId, sealedBlob.Length, bytes, [.. sealedBlob.RecordTable]);
        }
    }

    private static byte[] SealedBytesOf(byte[] blob, RecordTableEntry entry) =>
        blob.AsSpan(
            (int)entry.PhysicalOffset + RecordHeader.Length,
            RecordFraming.PrefixLength(FormatVersions.RelocatableRecords, BlobClass.Data)
                + (int)entry.StoredLength + RecordCipher.TagLength).ToArray();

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

    private sealed record WrittenBlob(
        ObjectKey Key, BlobId BlobId, long Length, byte[] Bytes, IReadOnlyList<RecordTableEntry> Table);

    private sealed record World(
        RepositoryReadAuthority Authority,
        RepositoryKeySet Keys,
        LocalFileSystemObjectStore Store,
        IReadOnlyList<WrittenBlob> Sources,
        long LongestRecord) : IDisposable
    {
        public void Dispose()
        {
            Keys.Dispose();
            Authority.Dispose();
        }
    }

    /// <summary>
    /// What a compaction produced, each record as its identity, framing and
    /// sealed bytes and each blob with what it drained; and every ranged read
    /// it asked of its source.
    /// </summary>
    private sealed record Compacted(
        string Produced,
        IReadOnlyList<(ObjectKey Key, long Offset, long Length)> Reads,
        int Refused,
        IReadOnlyList<WrittenBlob> Sources)
    {
        /// <summary>The reads of <paramref name="source"/> that began at one of its records, rather than at its envelope or footer.</summary>
        public IReadOnlyList<(ObjectKey Key, long Offset, long Length)> RecordReads(WrittenBlob source) =>
            [.. Reads.Where(read => read.Key == source.Key && source.Table.Any(entry => (long)entry.PhysicalOffset == read.Offset))];
    }

    /// <summary>
    /// The ranged reads asked of a store, where each began and how long it
    /// was; one longer than <see cref="RefuseLongerThan"/> is answered as not
    /// found.
    /// </summary>
    private sealed class RecordingStore(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentQueue<(ObjectKey Key, long Offset, long Length)> _reads = new();
        private int _refused;

        public long? RefuseLongerThan { get; init; }

        public int Refused => Volatile.Read(ref _refused);

        public IReadOnlyList<(ObjectKey Key, long Offset, long Length)> Reads => [.. _reads];

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (range is { } ranged)
            {
                _reads.Enqueue((key, ranged.Offset, ranged.Length));
                if (ranged.Length > RefuseLongerThan)
                {
                    Interlocked.Increment(ref _refused);
                    return ValueTask.FromResult(OpenReadResult.NotFound);
                }
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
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
        private ulong _next = 1000;

        public ulong AllocateNext() => ++_next;

        public void MarkAccounted(ulong blobCounter)
        {
        }
    }
}
