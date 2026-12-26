using Bodu;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Cbor;
using FallbackPlan.Repository.Format.Resources;

namespace FallbackPlan.Repository.Format.Manifests;

/// <summary>
/// A data blob a placement hint names: its identity, and its length, which a
/// reader opens its footer by without asking the store first (specification
/// 06 §10).
/// </summary>
public sealed record PlacedBlob(BlobId BlobId, long Length);

/// <summary>Where a publication put one data object: the blob it wrote it into (specification 06 §10).</summary>
public readonly record struct Placement(ObjectId ObjectId, PlacedBlob Blob);

/// <summary>
/// One part of the advisory placement hint (specification 06 §10, ADR-0240):
/// where one publication put the data objects it wrote, at
/// <c>/hints/placement/&lt;publication-id&gt;/&lt;part&gt;</c>. A backup's
/// publication places the objects it created; a compaction pass's places the
/// records it moved.
/// </summary>
/// <remarks>
/// <para>
/// It exists for single-file recovery when the index is gone: a scan that
/// knows which objects it needs reads the footers of the blobs a hint names
/// rather than every data footer until it meets them (NFR-PERF-015). It is
/// never evidence. A reader verifies what it finds exactly as it would have
/// without the hint. A part is never updated: the pass that moves its
/// records writes a part of its own, and the older one names a blob that a
/// sweep may since have taken.
/// </para>
/// <para>
/// The store key repeats the publication and the part, and the body repeats
/// them deliberately: a store key is not covered by the AEAD, so a reader
/// must be able to check that the object it fetched is the object that key
/// promised.
/// </para>
/// </remarks>
public sealed record PlacementHint
{
    /// <summary>The schema version; only 1 exists.</summary>
    public const ushort CurrentSchemaVersion = 1;

    /// <summary>
    /// The most placements one part holds. A publication that created more
    /// writes further parts. A full part whose every object is in a blob of
    /// its own is under 9 MB, well inside the 16 MiB a standalone metadata
    /// object may be (<see cref="FallbackPlan.Domain.FormatLimits.MaxMetadataObjectSize"/>).
    /// </summary>
    public const int MaxPlacements = 131_072;

    /// <summary>
    /// The publication that wrote the objects, 16 bytes: a backup's snapshot
    /// identifier, or one a compaction pass draws for itself, since it writes
    /// no snapshot.
    /// </summary>
    public required ReadOnlyMemory<byte> PublicationId { get; init; }

    /// <summary>Which part of the publication's placements this is, from 0.</summary>
    public required uint Part { get; init; }

    /// <summary>The placements; the codec writes them ascending by object identifier.</summary>
    public required IReadOnlyList<Placement> Placements { get; init; }
}

/// <summary>Encodes and decodes placement hints (specification 06 §10).</summary>
public static class PlacementHintCodec
{
    private const int IdentifierLength = 16;

    /// <summary>
    /// Encodes a part canonically: the blobs its placements name ascending by
    /// blob identifier, then its placements ascending by object identifier,
    /// whatever order they are given in.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The publication identifier is the wrong length, the part places no
    /// object or more than <see cref="PlacementHint.MaxPlacements"/>, places
    /// one object twice, gives one blob two lengths, or names a blob of no
    /// length.
    /// </exception>
    public static byte[] Encode(PlacementHint hint)
    {
        ThrowHelper.ThrowIfNull(hint);
        ThrowHelper.ThrowIfNull(hint.Placements);

        if (hint.PublicationId.Length != IdentifierLength)
        {
            throw new ArgumentException(Strings.PlacementHintCodec_PublicationIdentifierExactlyBytes, nameof(hint));
        }

        if (hint.Placements.Count is 0 or > PlacementHint.MaxPlacements)
        {
            throw new ArgumentException(
                Strings.FormatPlacementHintCodec_PlacementCountOutOfRange(PlacementHint.MaxPlacements, hint.Placements.Count),
                nameof(hint));
        }

        var lengths = new Dictionary<BlobId, long>();
        foreach (var placement in hint.Placements)
        {
            ThrowHelper.ThrowIfNull(placement.Blob);
            if (placement.Blob.Length <= 0)
            {
                throw new ArgumentException(Strings.PlacementHintCodec_BlobLengthMustBePositive, nameof(hint));
            }

            if (lengths.TryGetValue(placement.Blob.BlobId, out var length))
            {
                if (length != placement.Blob.Length)
                {
                    throw new ArgumentException(Strings.PlacementHintCodec_BlobGivenTwoLengths, nameof(hint));
                }
            }
            else
            {
                lengths.Add(placement.Blob.BlobId, placement.Blob.Length);
            }
        }

        var blobs = lengths
            .Select(blob => (Id: blob.Key.ToArray(), blob.Key, Length: blob.Value))
            .OrderBy(blob => blob.Id, ByteOrder.Instance)
            .ToArray();
        var positions = new Dictionary<BlobId, int>(blobs.Length);
        for (var position = 0; position < blobs.Length; position++)
        {
            positions.Add(blobs[position].Key, position);
        }

        var placements = hint.Placements
            .Select(placement => (Id: placement.ObjectId.ToArray(), Blob: positions[placement.Blob.BlobId]))
            .OrderBy(placement => placement.Id, ByteOrder.Instance)
            .ToArray();
        for (var index = 1; index < placements.Length; index++)
        {
            if (placements[index - 1].Id.AsSpan().SequenceEqual(placements[index].Id))
            {
                throw new ArgumentException(Strings.PlacementHintCodec_ObjectPlacedTwice, nameof(hint));
            }
        }

        var writer = new CanonicalCborWriter();
        writer.WriteStartMap(5);
        writer.WriteKey(1);
        writer.WriteUnsignedInteger(PlacementHint.CurrentSchemaVersion);
        writer.WriteKey(2);
        writer.WriteByteString(hint.PublicationId.Span);
        writer.WriteKey(3);
        writer.WriteUnsignedInteger(hint.Part);
        writer.WriteKey(4);
        writer.WriteStartArray(blobs.Length);
        foreach (var blob in blobs)
        {
            writer.WriteStartArray(2);
            writer.WriteByteString(blob.Id);
            writer.WriteUnsignedInteger((ulong)blob.Length);
            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteKey(5);
        writer.WriteStartArray(placements.Length);
        foreach (var placement in placements)
        {
            writer.WriteStartArray(2);
            writer.WriteByteString(placement.Id);
            writer.WriteUnsignedInteger((ulong)placement.Blob);
            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteEndMap();

        return writer.Encode();
    }

    /// <summary>Decodes and validates one part of a placement hint.</summary>
    /// <exception cref="ManifestValidationException">The bytes violate specification 06 §10.</exception>
    public static PlacementHint Decode(ReadOnlyMemory<byte> data)
    {
        try
        {
            return DecodeCore(data);
        }
        catch (CborFormatException exception)
        {
            throw new ManifestValidationException(
                Strings.FormatPlacementHintCodec_PlacementHintNotCanonical(exception.Message), exception);
        }
    }

    private static PlacementHint DecodeCore(ReadOnlyMemory<byte> data)
    {
        var reader = new CanonicalCborReader(data);

        if (reader.ReadStartMap() != 5)
        {
            throw new ManifestValidationException(Strings.PlacementHintCodec_PlacementHintCarriesExactly);
        }

        ExpectKey(reader, 1);
        var schemaVersion = reader.ReadUInt16();
        if (schemaVersion != PlacementHint.CurrentSchemaVersion)
        {
            throw new ManifestValidationException(
                Strings.FormatPlacementHintCodec_PlacementHintSchemaUnknownReader(
                    schemaVersion, PlacementHint.CurrentSchemaVersion));
        }

        ExpectKey(reader, 2);
        var publicationId = reader.ReadFixedByteString(IdentifierLength);

        ExpectKey(reader, 3);
        var part = reader.ReadUInt32();

        ExpectKey(reader, 4);
        var blobCount = reader.ReadStartArray(PlacementHint.MaxPlacements);
        if (blobCount == 0)
        {
            throw new ManifestValidationException(
                Strings.FormatPlacementHintCodec_BlobCountOutOfRange(PlacementHint.MaxPlacements, blobCount));
        }

        var blobs = new PlacedBlob[blobCount];
        byte[]? previousBlob = null;
        for (var index = 0; index < blobCount; index++)
        {
            if (reader.ReadStartArray(2) != 2)
            {
                throw new ManifestValidationException(Strings.PlacementHintCodec_BlobIsIdentifierAndLength);
            }

            var blobId = reader.ReadFixedByteString(BlobId.Size);
            var length = reader.ReadUnsignedInteger();
            reader.ReadEndArray();

            if (length is 0 or > long.MaxValue)
            {
                throw new ManifestValidationException(Strings.PlacementHintCodec_BlobLengthMustBePositive);
            }

            if (previousBlob is not null && previousBlob.AsSpan().SequenceCompareTo(blobId) >= 0)
            {
                throw new ManifestValidationException(Strings.PlacementHintCodec_BlobsAscendByIdentifier);
            }

            previousBlob = blobId;
            blobs[index] = new PlacedBlob(BlobId.FromBytes(blobId), (long)length);
        }

        reader.ReadEndArray();

        ExpectKey(reader, 5);
        var count = reader.ReadStartArray(PlacementHint.MaxPlacements);
        if (count == 0)
        {
            throw new ManifestValidationException(
                Strings.FormatPlacementHintCodec_PlacementCountOutOfRange(PlacementHint.MaxPlacements, count));
        }

        var named = new bool[blobCount];
        var placements = new Placement[count];
        byte[]? previousObject = null;
        for (var index = 0; index < count; index++)
        {
            if (reader.ReadStartArray(2) != 2)
            {
                throw new ManifestValidationException(Strings.PlacementHintCodec_PlacementIsObjectAndBlob);
            }

            var objectId = reader.ReadFixedByteString(ObjectId.Size);
            var position = reader.ReadUInt32();
            reader.ReadEndArray();

            if (position >= (uint)blobCount)
            {
                throw new ManifestValidationException(
                    Strings.FormatPlacementHintCodec_PlacementNamesNoBlob(position, blobCount));
            }

            // Strictly ascending: an object placed twice in one part names
            // two blobs for it, and which a reader tried first would depend
            // on whoever wrote the body.
            if (previousObject is not null && previousObject.AsSpan().SequenceCompareTo(objectId) >= 0)
            {
                throw new ManifestValidationException(Strings.PlacementHintCodec_PlacementsAscendByObject);
            }

            previousObject = objectId;
            named[position] = true;
            placements[index] = new Placement(ObjectId.FromBytes(objectId), blobs[position]);
        }

        reader.ReadEndArray();
        reader.ReadEndMap();
        reader.AssertEndOfDocument();

        var unnamed = Array.IndexOf(named, false);
        if (unnamed >= 0)
        {
            throw new ManifestValidationException(Strings.FormatPlacementHintCodec_BlobNamedByNoPlacement(unnamed));
        }

        return new PlacementHint
        {
            PublicationId = publicationId,
            Part = part,
            Placements = placements,
        };
    }

    private static void ExpectKey(CanonicalCborReader reader, uint expected)
    {
        var key = reader.ReadKey();
        if (key != expected)
        {
            throw new ManifestValidationException(
                Strings.FormatPlacementHintCodec_PlacementHintKeyOutOfPlace(key, expected));
        }
    }

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y.AsSpan());
    }
}
