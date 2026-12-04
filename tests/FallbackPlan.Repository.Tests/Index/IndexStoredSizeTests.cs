using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// What a repository's index costs per distinct object as the product writes
/// it (NFR-PERF-014): the stored bytes of every object under the index
/// prefix, as published by <see cref="IndexPublisher"/>, carried by
/// <see cref="IndexCheckpointer"/> and retired by <see cref="DeltaRetirer"/>,
/// over the objects a loaded index resolves.
/// </summary>
/// <remarks>
/// <para>
/// <c>IndexSizeTests</c> measures a checkpoint that states its own entries.
/// From format 5 no checkpoint does: one carries its deltas whole
/// (ADR-0097), so the index a repository stores is its deltas, once each
/// carried delta is retired (ADR-0098). An entry states a 32-byte object
/// identifier, a 16-byte blob, an offset, a length and profiles, about 68
/// bytes of CBOR; a blob it covers adds its identifier, digest and root
/// once, among the objects it holds.
/// </para>
/// <para>
/// <b>The index keeps every entry it was ever given.</b> A checkpoint
/// restates nothing and is never retired, so nothing drops an entry: an
/// object relocated by compaction keeps the entry that located it before,
/// and, by the same rule, an object whose blob retention collected keeps
/// its entry once nothing holds it. So the bytes per distinct object grow
/// with each relocation and collection after a repository is first written,
/// and the requirement bounds the bytes per entry the index was given
/// instead, recording that growth rather than bounding it (Q27, settled as
/// option (a)).
/// </para>
/// <para>
/// The entries are shaped as at scale M's defaults: one-mebibyte segments
/// in 64 MiB local blobs, so 64 objects to a blob, published in 64 deltas,
/// the number that makes the service checkpoint.
/// </para>
/// </remarks>
[TestClass]
public sealed class IndexStoredSizeTests : IDisposable
{
    private const int Objects = 32_768;

    private const int ObjectsPerBlob = 64;

    private const int Deltas = 64;

    /// <summary>
    /// NFR-PERF-014's bound, now per entry the index was given (Q27, settled
    /// as option (a)): per distinct object while each object has one entry,
    /// as an index first written does.
    /// </summary>
    private const int BytesPerEntryBound = 80;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-index-stored-size", Guid.NewGuid().ToString("n"));

    private readonly LocalFileSystemObjectStore _store;

    private readonly WriterSequence _sequence;

    public IndexStoredSizeTests()
    {
        _store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        _sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public async Task AnIndexAsPublished_StoresUnderEightyBytesAnObject()
    {
        await PublishAsync(Placement.First);

        var stored = await BytesPerObjectAsync();

        // Measured 69.8: an entry of about 68 bytes, and a sixty-fourth of
        // its blob's identifier, digest and root, which come to 85.
        Assert.IsInRange(69.0, 72.0, stored, "an entry, and its share of its blob's identifier, digest and root");
        Assert.IsLessThanOrEqualTo(BytesPerEntryBound, stored);
    }

    [TestMethod]
    public async Task AnIndexCheckpointedAndRetired_StoresWhatItsDeltasDid()
    {
        await PublishAsync(Placement.First);
        var published = await BytesPerObjectAsync();

        await CheckpointAsync();
        var carried = await BytesPerObjectAsync();

        await PublishAgainAndRetireAsync();
        var retired = await BytesPerObjectAsync();

        // A checkpoint carries each delta whole, so until the delta is
        // retired the index holds it twice; once retired, the checkpoint is
        // the delta's bytes and a header. Measured 69.8 published, 139.6
        // carried, 69.8 retired.
        Assert.IsInRange(published * 1.95, published * 2.05, carried, $"carried {carried:F1} against {published:F1} published");
        Assert.IsInRange(published, published * 1.01, retired, $"retired {retired:F1} against {published:F1} published");
        Assert.IsLessThanOrEqualTo(BytesPerEntryBound, retired);
    }

    [TestMethod]
    public async Task EveryObjectRelocatedOnce_KeepsBothEntries_AndTheIndexDoubles()
    {
        await PublishAsync(Placement.First);
        await CheckpointAsync();
        await PublishAgainAndRetireAsync();
        var once = await BytesPerObjectAsync();

        // A compaction's supersessions, for every object, into new blobs.
        await PublishAsync(Placement.Relocated);
        await CheckpointAsync();
        await PublishAgainAndRetireAsync();
        var relocated = await BytesPerObjectAsync();

        var state = await LoadAsync();
        Assert.HasCount(Objects, state.Resolved, "each object resolves once");
        Assert.HasCount(2 * Objects, state.AllEntries, "and both its entries are kept");
        Assert.IsTrue(
            state.Resolved.Values.All(entry => entry.Entry.EntryType == IndexEntryType.Supersession),
            "each resolves to where it was relocated");

        // Measured 139.7 an object, from 69.8: per distinct object the index
        // grows with every relocation, and that growth is recorded rather than
        // bounded. Per entry it is given it holds the bound (Q27, settled as
        // option (a)).
        Assert.IsInRange(once * 1.95, once * 2.05, relocated, $"relocated {relocated:F1} against {once:F1}");
        Assert.IsGreaterThan(BytesPerEntryBound, relocated, "per distinct object it is over the bound");
        Assert.IsLessThanOrEqualTo(BytesPerEntryBound, relocated / 2, "and per entry within it");
    }

    private enum Placement
    {
        First,
        Relocated,
    }

    /// <summary>
    /// Publishes an entry for each object, in <see cref="Deltas"/> deltas
    /// covering whole blobs with their digests and roots, as a backup's
    /// publication or a compaction's would.
    /// </summary>
    private async Task PublishAsync(Placement placement)
    {
        // A compaction publishes above every entry it relocates.
        using var publisher = new IndexPublisher(
            _store, Repo, Writer, TestAuthority.Shared.Credential, _sequence,
            highestIndexGenerationSeen: placement == Placement.First ? 0UL : 1_000UL);
        const int each = Objects / Deltas;
        for (var delta = 0; delta < Deltas; delta++)
        {
            var entries = new List<IndexEntry>(each);
            var blobs = new List<BlobId>();
            var digests = new List<ReadOnlyMemory<byte>>();
            var roots = new List<ReadOnlyMemory<byte>>();
            for (var ordinal = delta * each; ordinal < (delta + 1) * each; ordinal++)
            {
                var slot = ordinal % ObjectsPerBlob;
                var blob = BlobOf(placement, ordinal / ObjectsPerBlob);
                if (slot == 0)
                {
                    blobs.Add(blob);
                    digests.Add(Hash(placement, ordinal / ObjectsPerBlob, "digest"));
                    roots.Add(Hash(placement, ordinal / ObjectsPerBlob, "root"));
                }

                entries.Add(new IndexEntry(
                    ObjectOf(ordinal), blob,
                    PhysicalOffset: 88 + ((ulong)slot * 1_048_576),
                    StoredLength: 1_048_576 + (uint)(ordinal % 4_096),
                    CompressionProfileValue: 0x0003,
                    EncryptionProfileValue: 0x0001,
                    placement == Placement.First ? IndexEntryType.Insertion : IndexEntryType.Supersession));
            }

            _ = await publisher.PublishDeltaDetailedAsync(0, blobs, entries, digests, roots, CancellationToken.None);
        }
    }

    private async Task CheckpointAsync()
    {
        using var checkpointer = new IndexCheckpointer(_store, Repo, Writer, TestAuthority.Shared.Credential, _sequence);
        Assert.IsNotEmpty(await checkpointer.CheckpointAsync(0, threshold: Deltas, CancellationToken.None));
    }

    // A checkpoint's deltas are retired once its writer has published
    // there again, as its next backup's journal record would.
    private async Task PublishAgainAndRetireAsync()
    {
        using (var journal = new JournalPublisher(_store, Repo, Writer, TestAuthority.Shared.Credential, _sequence))
        {
            _ = await journal.PublishAsync(
                JournalRecordKind.Audit, new JournalPayload.Audit(AuditAction.GcPass, "test", 1), 1000, 0, CancellationToken.None);
        }

        using var retirer = new DeltaRetirer(_store, Repo, TestAuthority.Shared.Credential);
        var retirement = await retirer.RetireAsync(admit: null, CancellationToken.None);
        Assert.HasCount(Deltas, retirement.Retired);
    }

    /// <summary>The stored bytes under the index prefix, journal records aside, over the objects indexed.</summary>
    private async Task<double> BytesPerObjectAsync()
    {
        long bytes = 0;
        foreach (var prefix in new[] { "index/delta/", "index/checkpoint/" })
        {
            await foreach (var entry in _store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
            {
                bytes += entry.Length;
            }
        }

        return bytes / (double)Objects;
    }

    private async Task<IndexState> LoadAsync()
    {
        using var loader = new IndexLoader(_store, Repo, TestAuthority.Shared.Credential);
        return await loader.LoadAsync(
            currentGeneration: 0, IndexLoader.GapPatienceGenerations, isSequenceAccountedAsync: null, blobState: null,
            CancellationToken.None);
    }

    private static ObjectId ObjectOf(int ordinal) =>
        ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    private static BlobId BlobOf(Placement placement, int blob) =>
        BlobId.FromBytes(Hash(placement, blob, "blob").AsSpan(0, 16).ToArray());

    private static byte[] Hash(Placement placement, int blob, string what) =>
        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{placement}/{blob}/{what}"));
}
