using System.Buffers.Binary;
using FallbackPlan.Repository.Segmentation;

namespace FallbackPlan.Repository.Tests.Segmentation;

/// <summary>
/// The cdc-v1 rolling fingerprint taken four bytes at a step (ADR-0023;
/// specification 09 §3.1; FR-ARCH-014). Each step's push lookup is indexed by
/// the top byte of the state before it, and a push entry is
/// <c>(b·x⁶⁴) mod P</c> for a modulus whose low part is of degree four, so
/// it never reaches past its twelfth bit. The top bytes of the next four
/// states are therefore fixed by the state before them and the bytes entering
/// and leaving, and their four lookups can be taken together. That is only a
/// way of computing the same states: four steps at once give exactly the four
/// states four single steps give, from any state.
/// </summary>
[TestClass]
public sealed class RabinFingerprintTests
{
    [TestMethod]
    public void EveryPushEntry_FitsInTwelveBits()
    {
        foreach (var entry in RabinFingerprint.PushTable)
        {
            Assert.IsLessThan(1UL << 12, entry);
        }
    }

    [TestMethod]
    public void FourStepsAtOnce_AreFourSingleSteps_FromAnyState()
    {
        var random = new Random(23);
        Span<byte> word = stackalloc byte[8];
        var incoming = new byte[4];
        var outgoing = new byte[4];

        for (var trial = 0; trial < 200_000; trial++)
        {
            random.NextBytes(word);
            var state = BinaryPrimitives.ReadUInt64LittleEndian(word);
            if (trial % 5 == 0)
            {
                // Every top byte the push table is indexed by, set and clear.
                state = (state & 0x00FF_FFFF_FFFF_FFFFUL) | ((ulong)(trial / 5 % 256) << 56);
            }

            random.NextBytes(incoming);
            random.NextBytes(outgoing);

            var first = RabinFingerprint.Advance(state, incoming[0], outgoing[0]);
            var second = RabinFingerprint.Advance(first, incoming[1], outgoing[1]);
            var third = RabinFingerprint.Advance(second, incoming[2], outgoing[2]);
            var fourth = RabinFingerprint.Advance(third, incoming[3], outgoing[3]);

            var stepped = RabinFingerprint.AdvanceFour(state, incoming, outgoing);

            if (stepped != (first, second, third, fourth))
            {
                Assert.Fail($"from {state:X16}: {stepped} where four steps give {(first, second, third, fourth)}");
            }
        }
    }
}
