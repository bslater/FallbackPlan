using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Manifests;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// The placement hint codec (specification 06 §10, ADR-0240), for NFR-PERF-015:
/// one part of where a publication put the data objects it made, as the
/// blobs it wrote and, for each object, which of them holds it. It
/// round-trips exactly, encodes to one byte string whatever order its
/// placements arrive in, and the reader refuses an unknown schema, a field
/// of the wrong width, an order a writer does not write and a position that
/// names no blob rather than interpreting any of them. A hint is never
/// evidence, so a body the reader refuses costs a rebuild only the blobs it
/// would have read first.
/// </summary>
[TestClass]
public sealed class PlacementHintCodecTests
{
    private static readonly byte[] PublicationId = [.. Enumerable.Repeat((byte)0x7A, 16)];

    private static ObjectId TestObjectId(byte seed)
    {
        var bytes = new byte[ObjectId.Size];
        Array.Fill(bytes, seed);
        return ObjectId.FromBytes(bytes);
    }

    private static BlobId TestBlobId(byte seed)
    {
        var bytes = new byte[BlobId.Size];
        Array.Fill(bytes, seed);
        return BlobId.FromBytes(bytes);
    }

    private static readonly PlacedBlob Large = new(TestBlobId(0x51), 1_000);
    private static readonly PlacedBlob Small = new(TestBlobId(0x42), 300);

    private static PlacementHint Sample(params Placement[] placements) => new()
    {
        PublicationId = PublicationId,
        Part = 0,
        Placements = placements.Length == 0
            ? [new(TestObjectId(0xA1), Large), new(TestObjectId(0xB2), Small), new(TestObjectId(0xC3), Large)]
            : placements,
    };

    /// <summary>
    /// The sample hint, encoded by hand from the specification's text rather
    /// than by this codec: a five-entry map, then the two blobs ascending by
    /// blob identifier with their lengths, then three placements ascending by
    /// object identifier, each naming its blob by position.
    /// </summary>
    private const string SampleHex =
        "a5"
        + "0101"
        + "0250" + "7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a"
        + "0300"
        + "0482"
        + "8250" + "42424242424242424242424242424242" + "19012c"
        + "8250" + "51515151515151515151515151515151" + "1903e8"
        + "0583"
        + "825820" + "a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1" + "01"
        + "825820" + "b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2" + "00"
        + "825820" + "c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3" + "01";

    [TestMethod]
    public void PlacementHint_EncodedAndDecoded_RoundTripsExactly()
    {
        var decoded = PlacementHintCodec.Decode(PlacementHintCodec.Encode(Sample() with { Part = 7 }));

        Assert.IsTrue(PublicationId.AsSpan().SequenceEqual(decoded.PublicationId.Span));
        Assert.AreEqual(7u, decoded.Part);
        Assert.HasCount(3, decoded.Placements);
        Assert.AreEqual(new Placement(TestObjectId(0xA1), Large), decoded.Placements[0]);
        Assert.AreEqual(new Placement(TestObjectId(0xB2), Small), decoded.Placements[1]);
        Assert.AreEqual(new Placement(TestObjectId(0xC3), Large), decoded.Placements[2]);
    }

    [TestMethod]
    public void PlacementHint_Encoded_IsTheBodyTheSpecificationDescribes()
    {
        Assert.AreEqual(SampleHex, Convert.ToHexStringLower(PlacementHintCodec.Encode(Sample())));
    }

    [TestMethod]
    public void PlacementHint_PlacementsGivenOutOfOrder_EncodeInObjectOrder()
    {
        // One body for one set of facts, whatever order the blobs were
        // sealed in: the encoding is canonical.
        var encoded = PlacementHintCodec.Encode(Sample(
            new(TestObjectId(0xC3), Large), new(TestObjectId(0xA1), Large), new(TestObjectId(0xB2), Small)));

        Assert.AreEqual(SampleHex, Convert.ToHexStringLower(encoded));
    }

    [TestMethod]
    public void PlacementHint_AnObjectPlacedTwice_IsRefused()
    {
        var hint = Sample(new(TestObjectId(0xA1), Large), new(TestObjectId(0xA1), Small));

        Assert.ThrowsExactly<ArgumentException>(() => PlacementHintCodec.Encode(hint));
    }

    [TestMethod]
    public void PlacementHint_OneBlobGivenTwoLengths_IsRefused()
    {
        var hint = Sample(new(TestObjectId(0xA1), Large), new(TestObjectId(0xB2), Large with { Length = 999 }));

        Assert.ThrowsExactly<ArgumentException>(() => PlacementHintCodec.Encode(hint));
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(-1L)]
    public void PlacementHint_ABlobOfNoLength_IsRefused(long length)
    {
        var hint = Sample(new Placement(TestObjectId(0xA1), Large with { Length = length }));

        Assert.ThrowsExactly<ArgumentException>(() => PlacementHintCodec.Encode(hint));
    }

    [TestMethod]
    public void PlacementHint_WithNoPlacements_IsRefused()
    {
        Assert.ThrowsExactly<ArgumentException>(() => PlacementHintCodec.Encode(Sample() with { Placements = [] }));
    }

    [TestMethod]
    public void PlacementHint_WithMorePlacementsThanAPartHolds_IsRefused()
    {
        var placements = Enumerable.Range(0, PlacementHint.MaxPlacements + 1)
            .Select(index => new Placement(ObjectIdOf(index), Large))
            .ToArray();

        Assert.ThrowsExactly<ArgumentException>(() => PlacementHintCodec.Encode(Sample(placements)));
    }

    [TestMethod]
    [DataRow(15)]
    [DataRow(17)]
    public void PlacementHint_APublicationIdentifierOfTheWrongWidth_IsRefused(int length)
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => PlacementHintCodec.Encode(Sample() with { PublicationId = new byte[length] }));
    }

    [TestMethod]
    public void PlacementHint_AtItsLargest_FitsTheMetadataObjectCeiling()
    {
        // The largest a part can be: as many placements as it holds, each in
        // a blob of its own whose length takes the widest integer. Sealing
        // adds a header, a salt and a tag, well under the slack left.
        var placements = Enumerable.Range(0, PlacementHint.MaxPlacements)
            .Select(index => new Placement(ObjectIdOf(index), new PlacedBlob(BlobIdOf(index), long.MaxValue)))
            .ToArray();

        var encoded = PlacementHintCodec.Encode(Sample(placements));

        Assert.IsLessThan(FormatLimits.MaxMetadataObjectSize - 4_096, encoded.Length);
    }

    [TestMethod]
    public void PlacementHint_SchemaVersionIsUnknown_IsRefusedRatherThanGuessed()
    {
        var encoded = PlacementHintCodec.Encode(Sample());

        // Key 1's value is the third byte of the body: map header, key, value.
        encoded[2] = 0x02;

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(encoded));
    }

    [TestMethod]
    public void PlacementHint_PlacementsOutOfOrder_AreRefusedByTheReader()
    {
        var descending = Hex(SampleHex.Replace(Repeat("a1", 32), Repeat("d4", 32), StringComparison.Ordinal));

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(descending));
    }

    [TestMethod]
    public void PlacementHint_AnObjectPlacedTwice_IsRefusedByTheReader()
    {
        var repeated = Hex(SampleHex.Replace(Repeat("b2", 32), Repeat("a1", 32), StringComparison.Ordinal));

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(repeated));
    }

    [TestMethod]
    public void PlacementHint_BlobsOutOfOrder_AreRefusedByTheReader()
    {
        var descending = Hex(SampleHex.Replace(Repeat("42", 16), Repeat("61", 16), StringComparison.Ordinal));

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(descending));
    }

    [TestMethod]
    public void PlacementHint_APositionThatNamesNoBlob_IsRefusedByTheReader()
    {
        var beyond = Hex(SampleHex[..^2] + "02");

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(beyond));
    }

    [TestMethod]
    public void PlacementHint_ABlobNoPlacementNames_IsRefusedByTheReader()
    {
        // A third blob, after the other two and named by nothing: a writer
        // lists only the blobs its placements name.
        var unnamed = Hex(SampleHex
            .Replace("0482", "0483", StringComparison.Ordinal)
            .Replace("1903e8", "1903e8" + "8250" + Repeat("60", 16) + "05", StringComparison.Ordinal));

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(unnamed));
    }

    [TestMethod]
    public void PlacementHint_ABlobOfNoLength_IsRefusedByTheReader()
    {
        var empty = Hex(SampleHex.Replace("19012c", "00", StringComparison.Ordinal));

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(empty));
    }

    [TestMethod]
    public void PlacementHint_AnEmptyPlacementList_IsRefusedByTheReader()
    {
        var emptied = Hex(SampleHex[..(SampleHex.IndexOf("0583", StringComparison.Ordinal) + 2)] + "80");

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(emptied));
    }

    [TestMethod]
    public void PlacementHint_TrailingBytes_AreRefused()
    {
        var encoded = PlacementHintCodec.Encode(Sample());
        var padded = new byte[encoded.Length + 1];
        encoded.CopyTo(padded, 0);

        Assert.ThrowsExactly<ManifestValidationException>(() => PlacementHintCodec.Decode(padded));
    }

    private static ObjectId ObjectIdOf(int index)
    {
        var bytes = new byte[ObjectId.Size];
        BitConverter.TryWriteBytes(bytes, index);
        return ObjectId.FromBytes(bytes);
    }

    private static BlobId BlobIdOf(int index)
    {
        var bytes = new byte[BlobId.Size];
        BitConverter.TryWriteBytes(bytes, index);
        return BlobId.FromBytes(bytes);
    }

    private static string Repeat(string hex, int count) => string.Concat(Enumerable.Repeat(hex, count));

    private static byte[] Hex(string hex) => Convert.FromHexString(hex);
}
