using System.Runtime.CompilerServices;

namespace FallbackPlan.Repository.Segmentation;

/// <summary>
/// The <c>cdc-v1</c> Rabin fingerprint over GF(2) with a 64-bit state
/// (specification 09 §3.1; ADR-0023): modulus
/// <c>P(x) = x⁶⁴ + x⁴ + x³ + x + 1</c>, 64-byte window, tables derived from
/// the polynomial alone at type initialisation — so the committed vector
/// tables and these can only agree because the derivation rule agrees.
/// </summary>
/// <remarks>
/// The state after consuming the byte at position <em>p</em> equals the
/// window's 64 bytes (ending at and including <em>p</em>) interpreted
/// most-significant-byte-first as a GF(2) polynomial, reduced mod P. The
/// window rolls continuously and is never reset — a boundary must be a pure
/// function of local content, which is the entire resynchronisation property
/// (09 §3.2).
/// </remarks>
public static class RabinFingerprint
{
    /// <summary>The low 64 coefficient bits of P(x); the x⁶⁴ term is implicit (ADR-0023).</summary>
    public const ulong PolynomialLow = 0x1B;

    /// <summary>The fixed v1 window size in bytes.</summary>
    public const int WindowSize = 64;

    private static readonly ulong[] Push = BuildTable(XPower64());
    private static readonly ulong[] Pop = BuildTable(XPower512());

    /// <summary>The push table, <c>push_table[b] = (b·x⁶⁴) mod P</c> — exposed for conformance checks.</summary>
    public static ReadOnlySpan<ulong> PushTable => Push;

    /// <summary>The pop table, <c>pop_table[b] = (b·x⁵¹²) mod P</c> — exposed for conformance checks.</summary>
    public static ReadOnlySpan<ulong> PopTable => Pop;

    /// <summary>
    /// Advances the rolling state by one byte:
    /// <c>H′ = ((H &lt;&lt; 8) ⊕ push[H ≫ 56]) ⊕ incoming ⊕ pop[outgoing]</c>,
    /// where <paramref name="outgoing"/> is the byte leaving the 64-byte
    /// window (zero while the window is still filling).
    /// </summary>
    public static ulong Advance(ulong state, byte incoming, byte outgoing) =>
        unchecked((state << 8) ^ Push[(int)(state >> 56)] ^ incoming ^ Pop[outgoing]);

    /// <summary>
    /// Advances the rolling state by four bytes, returning the state after
    /// each: exactly what four calls of <see cref="Advance"/> return, taken
    /// with the four push lookups together rather than each after the one
    /// before.
    /// </summary>
    /// <remarks>
    /// A push entry is <c>(b·x⁶⁴) mod P</c> for a <c>P</c> whose low part is
    /// of degree four, so it fits in twelve bits. Folded in and shifted up a
    /// byte a step, it does not reach the top byte for six more steps. So the
    /// top byte of each of the next four states, which is what each step's
    /// lookup is indexed by, is the top byte of the state with only the
    /// entering and leaving bytes folded in. Every lookup is indexed from
    /// <paramref name="state"/>, and the scan waits on one load where it waited
    /// on four.
    /// </remarks>
    /// <param name="state">The state before the four bytes.</param>
    /// <param name="incoming">The four bytes entering the window, in order.</param>
    /// <param name="outgoing">The four bytes leaving it, in order.</param>
    /// <returns>The state after each of the four bytes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (ulong First, ulong Second, ulong Third, ulong Fourth) AdvanceFour(
        ulong state, ReadOnlySpan<byte> incoming, ReadOnlySpan<byte> outgoing)
    {
        unchecked
        {
            var a = Pop[outgoing[0]] ^ incoming[0];
            var b = Pop[outgoing[1]] ^ incoming[1];
            var c = Pop[outgoing[2]] ^ incoming[2];
            var d = Pop[outgoing[3]] ^ incoming[3];

            // The states with no push entry folded in: each has the top byte
            // the true state at that step has.
            var bare1 = (state << 8) ^ a;
            var bare2 = (state << 16) ^ (a << 8) ^ b;
            var bare3 = (state << 24) ^ (a << 16) ^ (b << 8) ^ c;
            var bare4 = (state << 32) ^ (a << 24) ^ (b << 16) ^ (c << 8) ^ d;

            var p0 = Push[(int)(state >> 56)];
            var p1 = Push[(int)(bare1 >> 56)];
            var p2 = Push[(int)(bare2 >> 56)];
            var p3 = Push[(int)(bare3 >> 56)];

            return (
                bare1 ^ p0,
                bare2 ^ (p0 << 8) ^ p1,
                bare3 ^ (p0 << 16) ^ (p1 << 8) ^ p2,
                bare4 ^ (p0 << 24) ^ (p1 << 16) ^ (p2 << 8) ^ p3);
        }
    }

    private static ulong[] BuildTable(ulong multiplier)
    {
        var table = new ulong[256];

        for (var b = 1; b < 256; b++)
        {
            table[b] = MultiplyMod((ulong)b, multiplier);
        }

        return table;
    }

    // x^64 ≡ P(x) − x^64 = x^4 + x^3 + x + 1 (mod P), i.e. the low bits.
    private static ulong XPower64() => PolynomialLow;

    private static ulong XPower512()
    {
        var x128 = MultiplyMod(XPower64(), XPower64());
        var x256 = MultiplyMod(x128, x128);
        return MultiplyMod(x256, x256);
    }

    /// <summary>Carry-less multiplication of two GF(2) polynomials, reduced mod P.</summary>
    private static ulong MultiplyMod(ulong a, ulong b)
    {
        var result = 0UL;

        while (b != 0)
        {
            if ((b & 1) != 0)
            {
                result ^= a;
            }

            b >>= 1;

            var overflow = (a & 0x8000_0000_0000_0000UL) != 0;
            a <<= 1;

            if (overflow)
            {
                a ^= PolynomialLow;
            }
        }

        return result;
    }
}
