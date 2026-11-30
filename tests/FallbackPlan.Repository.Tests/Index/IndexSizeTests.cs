using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// NFR-PERF-014, for the checkpoint that states its own entries: it would
/// cost no more than 80 stored bytes per distinct object.
/// </summary>
/// <remarks>
/// <para>
/// This is the structure that grew when physical location moved out of
/// manifests and into the index ([ADR-0007](../../../docs/adr/0007-logical-object-identifiers-in-manifests.md)),
/// and nothing bounded it before. It is measured on the sealed object as it
/// sits in the store — after encoding, signing and encryption — because
/// that is what a repository actually pays for, and an in-memory entry count
/// would not have noticed a framing that doubled it.
/// </para>
/// <para>
/// A checkpoint's size has two terms and only one of them scales. The
/// entries scale with the object count; the <c>shard_hashes</c> table does
/// not — [07 §8](../../../specifications/repository-format/07-index.md)
/// fixes 65 536 shards, so a fully populated table is a constant ~2.4 MiB
/// however large the repository grows. Both are measured: the marginal cost
/// of one more object is what the requirement bounds, and the total at half
/// a million objects is what a repository that size actually pays.
/// </para>
/// <para>
/// Below roughly 200 000 objects the fixed table dominates and the total
/// exceeds 80 bytes per object — 104 at four thousand. That is inherent in
/// choosing 65 536 shards, and it is not what the requirement is about: a
/// repository with four thousand objects has a 426 KiB index, which is
/// nobody's problem. The number that would be a problem is the marginal one,
/// and it is flat.
/// </para>
/// <para>
/// What this measures is the checkpoint the specification first defined,
/// not a repository's index. The product has never published one: from
/// format 5 a checkpoint carries its deltas whole (ADR-0097), and
/// <c>IndexStoredSizeTests</c> measures the index that leaves a repository
/// with. And the larger checkpoint here, about
/// 38 MB, is over the 16 MiB a standalone record may be. The publisher
/// refuses to put one (FR-MAN-008), so each checkpoint is signed and sealed
/// in memory, exactly as the publisher would seal it, and measured there. A
/// checkpoint a reader accepts holds about 210 000 objects.
/// </para>
/// </remarks>
[TestClass]
public sealed class IndexSizeTests
{
    private const int BytesPerObjectBound = 80;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    /// <summary>
    /// One entry per distinct object, keyed on a hash of the ordinal so the
    /// identifiers spread across the shard space the way a real repository's
    /// do. A run of adjacent values would land in a handful of shards and
    /// understate the table this exists to account for.
    /// </summary>
    private static IndexEntry Entry(int ordinal)
    {
        var objectBytes = SHA256.HashData(BitConverter.GetBytes(ordinal));

        // One blob per 512 objects, roughly what a real publication produces.
        var blobBytes = SHA256.HashData(BitConverter.GetBytes(ordinal / 512))[..16];

        return new IndexEntry(
            ObjectId.FromBytes(objectBytes),
            BlobId.FromBytes(blobBytes),
            PhysicalOffset: (ulong)(ordinal * 4_096),
            StoredLength: 65_536,
            CompressionProfileValue: 0x0001,
            EncryptionProfileValue: 0x0001,
            IndexEntryType.Insertion);
    }

    [TestMethod]
    public void Checkpoint_AtScale_CostsNoMoreThanEightyStoredBytesPerDistinctObject()
    {
        const int smaller = 131_072;
        const int larger = 524_288;

        var small = MeasureCheckpoint(smaller, generation: 1);
        var large = MeasureCheckpoint(larger, generation: 2);

        // The marginal cost: what one more distinct object adds, with the
        // fixed shard table cancelling out of both sides.
        var marginal = (large - small) / (double)(larger - smaller);
        var total = large / (double)larger;

        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"marginal {marginal:f1} B/object; total at {larger} objects {total:f1} B/object.");

        Assert.IsTrue(marginal <= BytesPerObjectBound, $"An additional object costs too much index. {detail}");
        Assert.IsTrue(total <= BytesPerObjectBound, $"The whole index is over the bound at scale. {detail}");
    }

    private static long MeasureCheckpoint(int objects, ulong generation)
    {
        using var credential = TestAuthority.Shared.Credential.Clone();

        var entries = new List<IndexEntry>(objects);
        for (var ordinal = 0; ordinal < objects; ordinal++)
        {
            entries.Add(Entry(ordinal));
        }

        // Distinctness is the denominator, so it is checked rather than
        // assumed — a generator that collided would flatter the result.
        Assert.AreEqual(objects, entries.Select(entry => entry.ObjectId).Distinct().Count());

        var (shardSet, hashes) = ShardHashes.Compute(entries);
        var checkpoint = new Checkpoint
        {
            Generation = generation,
            SubsumedDeltaIds = [DeltaId.NewRandom()],
            WriterWatermarks = [new WriterWatermark(Writer, 1)],
            ShardSet = shardSet,
            ShardHashesList = [.. hashes.Select(hash => (ReadOnlyMemory<byte>)hash)],
            Entries = entries,
            WriterId = Writer,
        };

        // Signed, encoded and sealed as the publisher seals it, so what is
        // measured is what a store would hold: framing, header and tag
        // included.
        var keyGeneration = new KeyGeneration((uint)generation);
        using var signer = RepositorySigner.Create(credential, keyGeneration);
        var encoded = CheckpointCodec.Encode(checkpoint, signer.Sign(CheckpointCodec.EncodeForSigning(checkpoint)));
        var metadataKey = credential.DeriveMetadataKey(keyGeneration);
        try
        {
            return StandaloneRecordCipher.Seal(
                Repo, metadataKey, keyGeneration, Writer, counter: 2, ObjectType.IndexCheckpoint,
                ObjectId.FromBytes(SHA256.HashData(encoded)), encoded).Length;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(metadataKey);
        }
    }
}
