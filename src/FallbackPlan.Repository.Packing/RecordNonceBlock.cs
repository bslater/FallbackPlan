using System.Security.Cryptography;
using FallbackPlan.Repository.Format.Records;

namespace FallbackPlan.Repository.Packing;

/// <summary>
/// A writer's format-3 record nonces (specification 04 §3), drawn from the
/// CSPRNG a block at a time rather than one a record
/// ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
/// Amendment 6). Each is CSPRNG output, given to one record and never again.
/// </summary>
/// <remarks>
/// One writer's, taken from by one record at a time as the writer seals
/// them, so no two records are given one nonce; never shared with another
/// writer, whose records of the same object are sealed under the same key
/// and are kept apart only by the nonces each draws. What is left of a block
/// is zeroed when its writer is disposed, as the writer's keys are: a nonce
/// is written in the clear with its record, but one not yet given is nothing
/// anyone needs to read.
/// </remarks>
internal sealed class RecordNonceBlock : IDisposable
{
    /// <summary>How many nonces one draw from the CSPRNG holds: 768 bytes.</summary>
    public const int NoncesPerDraw = 64;

    private readonly byte[] _nonces = new byte[RecordNonce.AesGcmLength * NoncesPerDraw];
    private int _next = NoncesPerDraw;

    /// <summary>How many times this block has been drawn from the CSPRNG.</summary>
    public long Draws { get; private set; }

    /// <summary>Gives the next nonce to one record, into its 12 bytes, drawing a block first where none is left.</summary>
    public void Take(Span<byte> destination)
    {
        if (_next == NoncesPerDraw)
        {
            RandomNumberGenerator.Fill(_nonces);
            _next = 0;
            Draws++;
        }

        _nonces.AsSpan(_next * RecordNonce.AesGcmLength, RecordNonce.AesGcmLength).CopyTo(destination);
        _next++;
    }

    /// <summary>The block, as the array that holds it: for a test to see it zeroed.</summary>
    internal byte[] Held() => _nonces;

    /// <summary>Zeroes the block; a nonce taken after is drawn afresh.</summary>
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_nonces);
        _next = NoncesPerDraw;
    }
}
