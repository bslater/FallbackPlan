using Bodu;
using System.Formats.Cbor;

namespace FallbackPlan.Repository.Format.Cbor;

/// <summary>
/// Writes deterministic CBOR per the format's profile (specification 00
/// §4.1–§4.2). The surface exposes only what the specification's objects need
/// — unsigned and signed integers, byte strings, text, booleans, arrays, and
/// integer-keyed maps — so a document containing a float, a tag, or an
/// indefinite length cannot be produced: the method does not exist.
/// </summary>
/// <remarks>
/// Map entries may be written in any order; the underlying canonical encoder
/// sorts them by encoded key bytes when the map is closed, which for the
/// unsigned-integer keys the format permits is identical to numeric order.
/// The wrapped <c>System.Formats.Cbor</c> types never appear in this API, so
/// the recovery tool's closure carries no third-party surface (NFR-PORT-003).
/// <para>
/// A writer is spent once it has encoded. The encoder under it is then kept
/// on its thread for the next writer made there, cleared, unless it encoded
/// more than <see cref="KeptAtMost"/> bytes (ADR-0003 Amendment 1).
/// </para>
/// </remarks>
public sealed class CanonicalCborWriter
{
    // An encoder's buffer grows to the largest document it has written and
    // never shrinks, so one that wrote more is let go: what a thread keeps
    // stays within twice this, however large a document it once wrote.
    private const int KeptAtMost = 16 * 1024;

    [ThreadStatic]
    private static CborWriter? t_kept;

    private CborWriter? _encoder;

    /// <summary>Begins a document, on the encoder this thread kept if it kept one.</summary>
    public CanonicalCborWriter()
    {
        _encoder = t_kept ?? new CborWriter(CborConformanceMode.Ctap2Canonical, convertIndefiniteLengthEncodings: false);
        t_kept = null;
    }

    private CborWriter Encoder
    {
        get
        {
            ObjectDisposedException.ThrowIf(_encoder is null, this);
            return _encoder;
        }
    }

    /// <summary>Begins a definite-length map of <paramref name="entryCount"/> key–value pairs.</summary>
    public void WriteStartMap(int entryCount)
    {
        ThrowHelper.ThrowIfNegative(entryCount);
        Encoder.WriteStartMap(entryCount);
    }

    /// <summary>Ends the current map.</summary>
    public void WriteEndMap() => Encoder.WriteEndMap();

    /// <summary>Begins a definite-length array of <paramref name="itemCount"/> items.</summary>
    public void WriteStartArray(int itemCount)
    {
        ThrowHelper.ThrowIfNegative(itemCount);
        Encoder.WriteStartArray(itemCount);
    }

    /// <summary>Ends the current array.</summary>
    public void WriteEndArray() => Encoder.WriteEndArray();

    /// <summary>Writes an unsigned-integer map key (specification 00 §4.2).</summary>
    public void WriteKey(uint key) => Encoder.WriteUInt32(key);

    /// <summary>Writes an unsigned integer value.</summary>
    public void WriteUnsignedInteger(ulong value) => Encoder.WriteUInt64(value);

    /// <summary>
    /// Writes a signed integer value, for the few fields the specification
    /// declares as <c>i64</c> (for example observed clock skew, 06 §6).
    /// </summary>
    public void WriteSignedInteger(long value) => Encoder.WriteInt64(value);

    /// <summary>Writes a definite-length byte string.</summary>
    public void WriteByteString(ReadOnlySpan<byte> value) => Encoder.WriteByteString(value);

    /// <summary>Writes a definite-length UTF-8 text string.</summary>
    public void WriteTextString(string value)
    {
        ThrowHelper.ThrowIfNull(value);
        Encoder.WriteTextString(value);
    }

    /// <summary>Writes a boolean.</summary>
    public void WriteBoolean(bool value) => Encoder.WriteBoolean(value);

    /// <summary>Returns the encoded document; the writer is spent.</summary>
    public byte[] Encode()
    {
        var encoder = Encoder;
        var encoded = encoder.Encode();
        _encoder = null;

        if (encoder.BytesWritten <= KeptAtMost)
        {
            encoder.Reset();
            t_kept = encoder;
        }

        return encoded;
    }
}
