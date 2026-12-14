using FallbackPlan.Repository.Format.Cbor;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Cbor;

/// <summary>
/// An encode reuses the encoder its thread kept from the last
/// ([ADR-0003](../../../docs/adr/0003-canonical-metadata-encoding.md)
/// Amendment 1). A writer made for each encode allocated its buffer, its
/// nesting stack and the canonical key ordering's sets afresh, several times
/// what most documents come to. One kept writes the same canonical bytes as a
/// fresh one, whatever it wrote before; a writer is spent once it has encoded;
/// two open at once on one thread each write their own; and one that wrote a
/// large document is let go rather than kept, so what a thread keeps stays
/// small. NFR-PERF-001 (what an encode holds is bounded), NFR-PORT-003 and
/// NFR-COMP-004 (the encoding stays canonical).
/// </summary>
[TestClass]
public sealed class KeptCborWriterTests
{
    // {1: h'AABB', 2: 65536, 3: "x"}, whatever order its keys are written in.
    private static readonly byte[] SmallDocument =
        [0xA3, 0x01, 0x42, 0xAA, 0xBB, 0x02, 0x1A, 0x00, 0x01, 0x00, 0x00, 0x03, 0x61, 0x78];

    [TestMethod]
    public void AnEncode_AfterAnotherOnItsThread_AllocatesLittleBeyondWhatItReturns()
    {
        for (var warm = 0; warm < 8; warm++)
        {
            EncodeSmall();
        }

        var allocations = new long[16];
        for (var round = 0; round < allocations.Length; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            EncodeSmall();
            allocations[round] = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Array.Sort(allocations);
        var median = allocations[allocations.Length / 2];
        Assert.IsLessThan(512L, median, $"an encode of {SmallDocument.Length} bytes allocated {median} bytes");
    }

    [TestMethod]
    public void AWriterKeptFromAnEarlierEncode_WritesWhatAFreshOneWrites()
    {
        SequenceAssert.AreEqual(SmallDocument, EncodeSmall());

        // A document of another shape first: nested maps and arrays, keys
        // out of order, so that anything left behind would show.
        var other = new CanonicalCborWriter();
        other.WriteStartMap(2);
        other.WriteKey(9);
        other.WriteStartArray(2);
        other.WriteStartMap(2);
        other.WriteKey(5);
        other.WriteBoolean(true);
        other.WriteKey(4);
        other.WriteSignedInteger(-7);
        other.WriteEndMap();
        other.WriteTextString("left behind");
        other.WriteEndArray();
        other.WriteKey(8);
        other.WriteByteString(new byte[300]);
        other.WriteEndMap();
        other.Encode();

        SequenceAssert.AreEqual(SmallDocument, EncodeSmall());
    }

    [TestMethod]
    public void AWriter_OnceItHasEncoded_IsSpent()
    {
        var writer = new CanonicalCborWriter();
        writer.WriteStartMap(0);
        writer.WriteEndMap();
        SequenceAssert.AreEqual(new byte[] { 0xA0 }, writer.Encode());

        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.WriteKey(1));
        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.Encode());
    }

    [TestMethod]
    public void TwoWritersOpenAtOnceOnOneThread_EachWriteTheirOwn()
    {
        // The thread holds a kept encoder before the outer writer is made,
        // so the outer and the inner could only share it by mistake.
        EncodeSmall();

        var outer = new CanonicalCborWriter();
        outer.WriteStartMap(1);
        outer.WriteKey(1);

        var inner = EncodeSmall();
        var after = EncodeSmall();

        outer.WriteByteString(inner);
        outer.WriteEndMap();
        var encoded = outer.Encode();

        SequenceAssert.AreEqual(SmallDocument, inner);
        SequenceAssert.AreEqual(SmallDocument, after);
        SequenceAssert.AreEqual(
            new byte[] { 0xA1, 0x01, 0x4E }.Concat(SmallDocument).ToArray(), encoded);
    }

    [TestMethod]
    public void AWriterThatWroteALargeDocument_IsLetGo()
    {
        var large = new CanonicalCborWriter();
        large.WriteStartMap(1);
        large.WriteKey(1);
        large.WriteByteString(new byte[1024 * 1024]);
        large.WriteEndMap();
        large.Encode();

        // The next encode on this thread makes its writer afresh: the one
        // that held a mebibyte was not kept for it.
        var before = GC.GetAllocatedBytesForCurrentThread();
        EncodeSmall();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsGreaterThan(1024L, allocated, $"the encode after a large one allocated only {allocated} bytes");
        Assert.IsLessThan(64L * 1024, allocated, $"the encode after a large one allocated {allocated} bytes");
    }

    private static byte[] EncodeSmall()
    {
        var writer = new CanonicalCborWriter();
        writer.WriteStartMap(3);
        writer.WriteKey(3);
        writer.WriteTextString("x");
        writer.WriteKey(1);
        writer.WriteByteString([0xAA, 0xBB]);
        writer.WriteKey(2);
        writer.WriteUnsignedInteger(65_536);
        writer.WriteEndMap();
        return writer.Encode();
    }
}
