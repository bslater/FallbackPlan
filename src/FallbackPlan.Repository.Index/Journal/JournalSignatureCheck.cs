using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.Index.Journal;

/// <summary>
/// Verifies journal signatures for one read (specification 08 §2 key 6). A
/// signature names no generation, so it is accepted at the first generation
/// at or below the repository's current one whose signing key verifies it.
/// The generation the record's framing was sealed at is tried before the
/// rest, since a writer signs at the generation it seals at, and each
/// generation's key is derived once for the whole check.
/// </summary>
/// <remarks>
/// Which generation is tried first decides what a check costs, never what it
/// accepts: each generation's key is its own, so at most one verifies. A
/// sealing generation above the current one is not tried, as a descent does
/// not try it. A check holds the signing keys it derived until it is
/// disposed, and is used from one thread at a time.
/// </remarks>
public sealed class JournalSignatureCheck : IDisposable
{
    private readonly RepositoryWriteCredential _credential;
    private readonly uint _maxGeneration;
    private readonly Dictionary<uint, RepositorySigner> _signers = [];

    /// <summary>Creates a check for signatures at or below <paramref name="maxGeneration"/>.</summary>
    /// <param name="credential">The credential the signing keys derive from.</param>
    /// <param name="maxGeneration">The repository's current generation, the highest tried.</param>
    public JournalSignatureCheck(RepositoryWriteCredential credential, uint maxGeneration)
    {
        ThrowHelper.ThrowIfNull(credential);
        _credential = credential;
        _maxGeneration = maxGeneration;
    }

    /// <summary>How many verifications the check has tried.</summary>
    public int Attempts { get; private set; }

    /// <summary>How many generations' signing keys the check has derived.</summary>
    public int KeysDerived => _signers.Count;

    /// <summary>
    /// Verifies one record's signature: at <paramref name="sealedAt"/> first
    /// when it is at or below the current generation, then from the current
    /// generation down, each generation tried once.
    /// </summary>
    /// <param name="signedBytes">The bytes the signature covers.</param>
    /// <param name="signature">The signature.</param>
    /// <param name="sealedAt">The generation the record's framing names, or null to descend alone.</param>
    /// <returns>The generation that verified, or null when none did.</returns>
    public uint? Verify(ReadOnlySpan<byte> signedBytes, ReadOnlySpan<byte> signature, KeyGeneration? sealedAt)
    {
        uint? first = sealedAt is { } sealedGeneration && sealedGeneration.Value <= _maxGeneration
            ? sealedGeneration.Value
            : null;
        if (first is { } own && Verifies(own, signedBytes, signature))
        {
            return own;
        }

        for (var generation = (long)_maxGeneration; generation >= 0; generation--)
        {
            if (generation != first && Verifies((uint)generation, signedBytes, signature))
            {
                return (uint)generation;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var signer in _signers.Values)
        {
            signer.Dispose();
        }

        _signers.Clear();
    }

    private bool Verifies(uint generation, ReadOnlySpan<byte> signedBytes, ReadOnlySpan<byte> signature)
    {
        if (!_signers.TryGetValue(generation, out var signer))
        {
            signer = RepositorySigner.Create(_credential, new KeyGeneration(generation));
            _signers.Add(generation, signer);
        }

        Attempts++;
        return signer.Verify(signedBytes, signature);
    }
}
