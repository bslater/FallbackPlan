using System.Security.Cryptography;
using Bodu;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Replication;

/// <summary>One key and range to challenge (specification peer-protocol 04).</summary>
/// <param name="Key">The store key.</param>
/// <param name="Offset">The range's byte offset.</param>
/// <param name="Length">The range's length.</param>
public sealed record VerificationSample(string Key, ulong Offset, uint Length);

/// <summary>What one verification run established.</summary>
/// <param name="Passed">Ranges the destination proved.</param>
/// <param name="Failed">Keys the destination could not prove, or proved wrongly.</param>
/// <remarks>
/// <see cref="Passed"/> is counted rather than inferred from the absence of
/// failures, because a sample whose ground truth this side could not read is
/// skipped — and a run where every sample skipped would otherwise be spelled
/// exactly like a run where every sample passed. Proving nothing and proving
/// everything must not look alike (FR-VER-003).
/// </remarks>
/// <param name="Sealed">
/// How many of <paramref name="Passed"/> were proved by opening a record's
/// AEAD tag rather than by comparing bytes against another copy. The strong
/// half: a tag was computed by the writer under a key the destination has
/// never held, so it cannot be forged and rot cannot survive it.
/// </param>
/// <param name="Digest">
/// How many of <paramref name="Passed"/> were proved by hashing the whole
/// sealed blob at the replica against the digest the writer signed into the
/// index (07 §2.2) — the proof a write-only set's data plane has, since its
/// records are sealed to a key this side does not hold (FR-WOR-003). Weaker
/// than a tag only in cost: it reads the whole blob rather than one record.
/// </param>
/// <param name="Chunk">
/// How many of <paramref name="Passed"/> were proved by asking the party
/// that holds the replica for one leaf of the blob's Merkle commitment and
/// its authentication path, checked against the root the writer signed into
/// the index (07 §2.3). It proves possession of <b>that leaf</b>, not of the
/// whole blob — a sampled proof, and named separately from
/// <paramref name="Digest"/> for that reason rather than folded into it.
/// </param>
public sealed record VerificationOutcome(
    int Passed, IReadOnlyList<string> Failed, int Sealed = 0, int Digest = 0, int Chunk = 0)
{
    /// <summary>Whether this run established anything at all.</summary>
    public bool ProvedSomething => Passed > 0;

    /// <summary>
    /// The keys the replica holds only in an archival tier, which serves
    /// nothing until they are rehydrated (ADR-0104): counted neither way,
    /// because nothing here was read and nothing says their bytes changed.
    /// </summary>
    public IReadOnlyList<string> Archived { get; init; } = [];

    /// <summary>
    /// The keys behind <see cref="Passed"/>, for a caller that must know
    /// which were proven rather than how many: a new backup's proof moves on
    /// only past blobs that were (ADR-0199).
    /// </summary>
    public IReadOnlyList<string> Proved { get; init; } = [];
}

/// <summary>
/// Reads exactly one sampled range from a store — the single answer to "these
/// bytes, or nothing" that both destination kinds and both ends of the peer
/// challenge rest on.
/// </summary>
public static class RangeReader
{
    /// <summary>
    /// Reads exactly the sampled range, or null when the store cannot produce
    /// it — absent key, unsatisfiable range, a copy shorter than the range
    /// claims, or a read that faulted. What that null <b>means</b> is the
    /// caller's to decide: for a replica it is the finding; for the source it
    /// means there is no ground truth and the sample proves nothing either way.
    /// </summary>
    /// <param name="store">The store to read.</param>
    /// <param name="key">The store key.</param>
    /// <param name="offset">The range's byte offset.</param>
    /// <param name="length">The range's length.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Exactly <paramref name="length"/> bytes, or null.</returns>
    public static async Task<byte[]?> ReadAsync(
        IObjectStore store, string key, ulong offset, uint length, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNullOrWhiteSpace(key);

        if (!ObjectKey.TryParse(key, out var parsed))
        {
            return null;
        }

        return (await ReadOrArchivedAsync(store, parsed, offset, length, cancellationToken).ConfigureAwait(false)).Bytes;
    }

    /// <summary>
    /// Reads exactly the range as <see cref="ReadAsync(IObjectStore, string, ulong, uint, CancellationToken)"/>
    /// does, and says apart a store that holds the object only in an archival
    /// tier (ADR-0104), which is not a fault of the replica's.
    /// </summary>
    internal static async Task<(byte[]? Bytes, bool Archived)> ReadOrArchivedAsync(
        IObjectStore store, ObjectKey parsed, ulong offset, uint length, CancellationToken cancellationToken)
    {
        try
        {
            using var read = await store.OpenReadAsync(
                parsed, new ObjectRange((long)offset, checked((long)length)), cancellationToken)
                .ConfigureAwait(false);
            if (read.Outcome != OpenReadOutcome.Found)
            {
                return (null, false);
            }

            var bytes = new byte[length];
            var filled = 0;
            int got;
            while (filled < bytes.Length
                && (got = await read.Content!.ReadAsync(bytes.AsMemory(filled), cancellationToken)
                    .ConfigureAwait(false)) > 0)
            {
                filled += got;
            }

            // A short copy cannot prove the range — which is exactly what the
            // challenge exists to catch.
            return (filled == bytes.Length ? bytes : null, false);
        }
        catch (StoreObjectArchivedException)
        {
            return (null, true);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, false);
        }
    }

    /// <summary>Reads exactly the sample's range, or null.</summary>
    /// <param name="store">The store to read.</param>
    /// <param name="sample">The key and range.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<byte[]?> ReadAsync(
        IObjectStore store, VerificationSample sample, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(sample);
        return ReadAsync(store, sample.Key, sample.Offset, sample.Length, cancellationToken);
    }
}

/// <summary>
/// One party's answer to a Merkle chunk challenge (peer-protocol 07 §3.6).
/// </summary>
/// <param name="Held">Whether the leaf could be produced.</param>
/// <param name="Leaf">The leaf's bytes.</param>
/// <param name="Path">The sibling hashes carrying the leaf to the root.</param>
public readonly record struct ChunkAnswer(
    bool Held, ReadOnlyMemory<byte> Leaf, IReadOnlyList<ReadOnlyMemory<byte>> Path);

/// <summary>
/// Asks whoever holds the replica for one leaf of a blob and its path, or
/// answers <see langword="null"/> when this replica cannot be challenged
/// that way at all — a local path, or a peer that does not offer the
/// feature. This project stays free of the peer protocol; the caller closes
/// over the session.
/// </summary>
/// <param name="storeKey">The blob's key at the replica.</param>
/// <param name="leafIndex">Which leaf to produce.</param>
/// <param name="cancellationToken">Cancels the challenge.</param>
public delegate ValueTask<ChunkAnswer?> SealedChunkProver(
    string storeKey, uint leafIndex, CancellationToken cancellationToken);

/// <summary>
/// The local twin of the peer challenge (specification peer-protocol 04):
/// where a peer proves possession over the wire, a destination this side can
/// read is verified by reading the sampled ranges straight back off it and
/// comparing them to the source's own bytes. Both kinds earn the verified word
/// from bytes on the destination's disk, never from a copy having reported
/// success (FR-VER-001).
/// </summary>
public static class ReplicaVerifier
{
    /// <summary>
    /// The most the digest tier will read in one run. A whole-blob read is
    /// the price of proving a payload nobody here can open, and a run that
    /// read every sampled blob could pull gigabytes; past the budget a blob
    /// is left unproved for a later cursor, never looped over.
    /// </summary>
    public const long DigestByteBudget = 256L * 1024 * 1024;

    /// <summary>
    /// The digest tier's budget when the replica is a peer's: the bytes
    /// cross the peer's link, one round trip per mebibyte, so a pass may pull
    /// a quarter of what it would read off a local disk. The rotation the
    /// read-back walks is what makes a smaller budget add up over passes
    /// rather than starve the same blobs for ever.
    /// </summary>
    public const long PeerDigestByteBudget = 64L * 1024 * 1024;

    /// <summary>
    /// Compares each sampled range at the replica against the source.
    /// </summary>
    /// <param name="source">The store the sync read from — the ground truth.</param>
    /// <param name="replica">The destination's store.</param>
    /// <param name="samples">The keys and ranges to check.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <param name="repository">
    /// The opened repository, when the caller has one. Present, sampled
    /// blobs are proved at the replica by their own AEAD tags, which needs
    /// no independent copy; absent, every sample falls to the comparison,
    /// which proves nothing where the source is the replica.
    /// </param>
    /// <param name="signedDigestOf">
    /// The signed whole-blob digest for a blob id, or null when none is on
    /// record — the digest tier's input, read from the catalogue by the
    /// caller so this project stays free of it. Absent, sealed content is
    /// neither proved nor failed.
    /// </param>
    /// <param name="digestByteBudget">The most the digest tier may read this run.</param>
    /// <returns>
    /// What was proven and what was not. A range the <b>source</b> cannot read
    /// is skipped — it counts neither way — so a run that skipped everything
    /// answers <see cref="VerificationOutcome.ProvedSomething"/> false rather
    /// than passing vacuously. Absent, short, or differing bytes at the replica
    /// are findings.
    /// </returns>
    public static async Task<VerificationOutcome> VerifyAsync(
        IObjectStore source, IObjectStore replica,
        IReadOnlyList<VerificationSample> samples, CancellationToken cancellationToken,
        Repository.OpenedRepository? repository = null,
        Func<BlobId, ReadOnlyMemory<byte>?>? signedDigestOf = null,
        long digestByteBudget = DigestByteBudget)
    {
        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(replica);
        ThrowHelper.ThrowIfNull(samples);

        var passed = 0;
        var failed = new List<string>();
        var archived = new List<string>();

        // The blob half, proved at the replica and against nothing else.
        // Comparison needs an independent copy, and a direct-ship set does not
        // have one: its working store reads blobs back from the destinations
        // themselves, so comparing would put a replica against itself. The
        // AEAD tag needs no second copy, because the destination never held
        // the key that computed it.
        var sealedProof = repository is null
            ? new SealedProof([], 0, 0, 0)
            : await SealedProofAsync(
                replica, samples, repository, failed, archived, signedDigestOf, digestByteBudget, cancellationToken)
                .ConfigureAwait(false);
        var sealedKeys = sealedProof.Proved;
        passed += sealedKeys.Count;
        var compared = new List<string>();

        // The rest are compared with the source, eight samples at a time,
        // each counted at both copies of its range, and tallied in the order
        // named. A key that names no object has no ground truth to read.
        var toCompare = new Dictionary<ObjectKey, VerificationSample>();
        var entries = new List<ObjectEntry>();
        foreach (var sample in samples)
        {
            if (sealedKeys.Contains(sample.Key) || failed.Contains(sample.Key) || archived.Contains(sample.Key)
                || !ObjectKey.TryParse(sample.Key, out var key))
            {
                continue;
            }

            toCompare[key] = sample;
            entries.Add(new ObjectEntry(key, 2L * sample.Length, key.Value));
        }

        await foreach (var (sample, verdict) in ListingReadAhead.FetchAsync(
            entries.ToAsyncEnumerable(),
            (entry, token) => CompareAsync(source, replica, entry.Key, toCompare[entry.Key], token),
            ListingReadAhead.DefaultInFlight,
            ListingReadAhead.DefaultBytesInFlight,
            release: null,
            cancellationToken).ConfigureAwait(false))
        {
            switch (verdict)
            {
                case Comparison.Matched:
                    passed++;
                    compared.Add(sample.Key);
                    break;
                case Comparison.Differed:
                    failed.Add(sample.Key);
                    break;
                case Comparison.Archived:
                    archived.Add(sample.Key);
                    break;
                default:
                    break;
            }
        }

        return new VerificationOutcome(
            passed, failed, sealedProof.ByTag, sealedProof.ByDigest, sealedProof.ByChunk)
        {
            Archived = archived,
            Proved = [.. sealedKeys, .. compared],
        };
    }

    /// <summary>
    /// Proves blobs at a replica with no second copy to compare against: open
    /// each one where it sits and authenticate a record inside it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The comparison half of <see cref="VerifyAsync"/> needs an independent
    /// copy and this needs none, which is the whole reason it exists: the
    /// AEAD tag was computed by the writer under a key the destination has
    /// never held, so the destination can neither forge it nor survive rot
    /// beneath it. It is what a set whose only destination is a peer has
    /// instead of a challenge ([ADR-0058](../../docs/adr/0058-peer-write-adapter.md) §8).
    /// </para>
    /// <para>
    /// Reads are targeted — the named blobs' footers and one record each — so
    /// this costs a handful of ranged reads per blob rather than a transfer,
    /// which is what makes it affordable over a peer's retrieval session.
    /// </para>
    /// <para>
    /// There is no comparison half behind this one, so the outcomes that fall
    /// through it are reported by nothing. That is deliberate and worth
    /// stating: a sealed data plane this service cannot open is not damage
    /// (ADR-0042 §5), and the two outcomes that mean the *plaintext* is wrong
    /// — a framing violation and a content-identifier mismatch — describe
    /// records whose tag verified, so they are damage the writer committed
    /// rather than damage the replica did. Blaming a destination for them
    /// would accuse the wrong party; they belong to the dedup trust gate at
    /// write time and to the local sweep.
    /// </para>
    /// </remarks>
    /// <param name="replica">The destination's store, however it is reached.</param>
    /// <param name="blobKeys">The blob store keys to prove.</param>
    /// <param name="repository">The opened repository, whose keys authenticate the records.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <param name="signedDigestOf">The signed whole-blob digest for a blob id, or null; see <see cref="VerifyAsync"/>.</param>
    /// <param name="digestByteBudget">The most the digest tier may read this run.</param>
    /// <param name="signedMerkleRootOf">The signed Merkle root for a blob id, or null when none is on record (07 §2.3).</param>
    /// <param name="chunkProver">Asks whoever holds the replica for one leaf and its path, or null where that cannot be asked.</param>
    /// <returns>What was proven and what was not.</returns>
    public static async Task<VerificationOutcome> ProveSealedAsync(
        IObjectStore replica,
        IReadOnlyList<string> blobKeys,
        Repository.OpenedRepository repository,
        CancellationToken cancellationToken,
        Func<BlobId, ReadOnlyMemory<byte>?>? signedDigestOf = null,
        long digestByteBudget = DigestByteBudget,
        Func<BlobId, ReadOnlyMemory<byte>?>? signedMerkleRootOf = null,
        SealedChunkProver? chunkProver = null)
    {
        ThrowHelper.ThrowIfNull(replica);
        ThrowHelper.ThrowIfNull(blobKeys);
        ThrowHelper.ThrowIfNull(repository);

        var failed = new List<string>();
        var archived = new List<string>();
        var samples = blobKeys.Select(key => new VerificationSample(key, 0, 0)).ToList();
        var proof = await SealedProofAsync(
            replica, samples, repository, failed, archived, signedDigestOf, digestByteBudget, cancellationToken,
            signedMerkleRootOf, chunkProver)
            .ConfigureAwait(false);

        return new VerificationOutcome(proof.Proved.Count, failed, proof.ByTag, proof.ByDigest, proof.ByChunk)
        {
            Archived = archived,
            Proved = [.. proof.Proved],
        };
    }

    /// <summary>What the sealed half proved, and by which tier.</summary>
    private sealed record SealedProof(HashSet<string> Proved, int ByTag, int ByDigest, int ByChunk);

    /// <summary>
    /// Proves sampled blobs at the replica by opening them: the footer
    /// authenticates the container, and a record read from it authenticates
    /// its own bytes (specification 04 §6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A blob the reader cannot open at all is a failure — its footer did not
    /// authenticate where it sits, which is exactly the damage a challenge
    /// exists to find.
    /// </para>
    /// <para>
    /// A blob that opens but whose records are sealed is proved by the
    /// <b>digest tier</b> when the caller can name the digest the writer
    /// signed for it: the whole blob short of its locator is streamed through
    /// SHA-256 at the replica and compared in fixed time. A match proves the
    /// payload bytes are the ones the writer sealed; a mismatch is rot under
    /// a tag nobody here can open, and is a failure. Without a known digest,
    /// or once the byte budget is spent, the blob is counted neither way. In a
    /// write-only repository (ADR-0042) the service holds the structure key
    /// and not the content key, so its data records are unreadable by
    /// construction rather than by damage; saying "proved" of the payloads
    /// without the digest would be a claim nobody checked. Such keys fall
    /// through to the comparison half, which reports honestly when it has no
    /// independent side.
    /// </para>
    /// </remarks>
    private static async Task<SealedProof> SealedProofAsync(
        IObjectStore replica,
        IReadOnlyList<VerificationSample> samples,
        Repository.OpenedRepository repository,
        List<string> failed,
        List<string> archived,
        Func<BlobId, ReadOnlyMemory<byte>?>? signedDigestOf,
        long digestByteBudget,
        CancellationToken cancellationToken,
        Func<BlobId, ReadOnlyMemory<byte>?>? signedMerkleRootOf = null,
        SealedChunkProver? chunkProver = null)
    {
        var blobKeys = samples
            .Select(sample => sample.Key)
            .Where(key => key.StartsWith("blobs/", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Select(ObjectKey.Parse)
            .ToList();

        var proved = new HashSet<string>(StringComparer.Ordinal);
        var byTag = 0;
        var byDigest = 0;
        var byChunk = 0;
        if (blobKeys.Count == 0)
        {
            return new SealedProof(proved, 0, 0, 0);
        }

        using var reader = new Repository.RepositoryReader(
            repository.RepositoryId, repository.Keys, replica);
        await reader.LoadBlobsAsync(blobKeys, cancellationToken).ConfigureAwait(false);

        // An archived blob was not read, so it is neither proved nor failed.
        foreach (var skipped in reader.SkippedBlobs)
        {
            (skipped.Archived ? archived : failed).Add(skipped.Key.Value);
        }

        // One record per blob, chosen at random rather than always the
        // first: rot is rarely at the front, and a fixed choice is a choice a
        // damaged replica could survive for ever.
        var chosen = new Dictionary<ObjectKey, (BlobId BlobId, ObjectId Record)>();
        var toRead = new List<ObjectEntry>();
        foreach (var (storeKey, blobId, records) in reader.Blobs)
        {
            if (records.Count == 0)
            {
                continue;
            }

            var record = records[System.Random.Shared.Next(records.Count)];
            chosen[storeKey] = (blobId, record.ObjectId);
            var held = Math.Max(record.StoredLength, (long)Math.Min(record.LogicalLength, long.MaxValue));
            toRead.Add(new ObjectEntry(storeKey, held, storeKey.Value));
        }

        // The records are read eight at a time, each counted at the larger
        // of its stored and opened lengths, and tallied in the order the
        // blobs were admitted. The chunk and digest tiers stay here, one
        // blob after another: the digest tier spends a budget in that order,
        // and both ask the caller's catalogue, which answers one question at
        // a time.
        var budget = digestByteBudget;
        await foreach (var (storeKey, blobId, outcome) in ListingReadAhead.FetchAsync(
            toRead.ToAsyncEnumerable(),
            async (entry, token) =>
            {
                var (id, record) = chosen[entry.Key];
                var read = await reader.ReadSegmentAsync(record, token).ConfigureAwait(false);
                return (entry.Key, id, read.Outcome);
            },
            ListingReadAhead.DefaultInFlight,
            ListingReadAhead.DefaultBytesInFlight,
            release: null,
            cancellationToken).ConfigureAwait(false))
        {
            switch (outcome)
            {
                case Repository.Packing.RecordReadOutcome.Ok:
                    proved.Add(storeKey.Value);
                    byTag++;
                    break;

                case Repository.Packing.RecordReadOutcome.AuthenticationFailed:
                    failed.Add(storeKey.Value);
                    break;

                case Repository.Packing.RecordReadOutcome.ContentSealed:
                    // The chunk tier first, because it is the cheap one: one
                    // leaf and a path instead of every byte. It answers
                    // Unavailable when this replica cannot be challenged
                    // that way, and the whole-blob digest decides then.
                    var chunk = signedMerkleRootOf?.Invoke(blobId) is { Length: SHA256.HashSizeInBytes } root
                        ? await ChunkProofAsync(replica, storeKey, root, chunkProver, cancellationToken)
                            .ConfigureAwait(false)
                        : DigestVerdict.OverBudget;

                    if (chunk == DigestVerdict.Proved)
                    {
                        proved.Add(storeKey.Value);
                        byChunk++;
                        break;
                    }

                    if (chunk == DigestVerdict.Failed)
                    {
                        failed.Add(storeKey.Value);
                        break;
                    }

                    if (signedDigestOf?.Invoke(blobId) is not { Length: SHA256.HashSizeInBytes } digest)
                    {
                        // A sealed data plane with neither commitment to
                        // check it against leaves the key to the comparison
                        // half.
                        break;
                    }

                    switch (await DigestProofAsync(replica, storeKey, digest, budget, cancellationToken).ConfigureAwait(false))
                    {
                        case (DigestVerdict.Proved, var spent):
                            proved.Add(storeKey.Value);
                            byDigest++;
                            budget -= spent;
                            break;

                        case (DigestVerdict.Failed, var spent):
                            failed.Add(storeKey.Value);
                            budget -= spent;
                            break;

                        // Over budget: left for a later run's cursor, and
                        // never blamed.
                    }

                    break;
            }
        }

        return new SealedProof(proved, byTag, byDigest, byChunk);
    }

    /// <summary>
    /// Challenges one random leaf of a blob at the replica and checks the
    /// answer against the root the writer signed (07 §2.3, peer-protocol
    /// 07 §3.6).
    /// </summary>
    /// <remarks>
    /// The <b>bytes</b> are what is checked. A path is public arithmetic
    /// over hashes the examined party may cache, so it proves nothing on its
    /// own; hashing the leaf it commits to is what makes this a proof of
    /// possession rather than the self-report [ADR-0058] refuses. The tree's
    /// size comes from the length the replica declares for its own copy,
    /// which can only fail closed: the published root binds the preimage's
    /// length, so an understated copy produces a root that does not match.
    /// </remarks>
    private static async ValueTask<DigestVerdict> ChunkProofAsync(
        IObjectStore replica,
        ObjectKey storeKey,
        ReadOnlyMemory<byte> root,
        SealedChunkProver? prover,
        CancellationToken cancellationToken)
    {
        const int LocatorLength = 16;

        if (prover is null)
        {
            return DigestVerdict.OverBudget;
        }

        var metadata = await replica.GetMetadataAsync(storeKey, cancellationToken).ConfigureAwait(false);
        if (metadata.Metadata is not { } found || found.Length <= LocatorLength)
        {
            return DigestVerdict.Failed;
        }

        var preimageLength = found.Length - LocatorLength;
        var leafCount = Repository.Crypto.BlobMerkle.LeafCount(preimageLength);

        // Drawn at random rather than fixed: a party that discarded part of
        // a blob survives a fixed choice for ever, and rotation across
        // passes is what turns one leaf a pass into coverage.
        var leafIndex = (uint)System.Random.Shared.Next(leafCount);

        var answer = await prover(storeKey.Value, leafIndex, cancellationToken).ConfigureAwait(false);
        if (answer is not { } given)
        {
            return DigestVerdict.OverBudget;
        }

        // "Cannot produce" from a party that declared it holds this blob is
        // a finding, not a shrug — it is the truncation the challenge exists
        // to catch (peer-protocol 04 §2).
        if (!given.Held)
        {
            return DigestVerdict.Failed;
        }

        return Repository.Crypto.BlobMerkle.VerifyLeaf(
            root.Span, preimageLength, (int)leafIndex, given.Leaf.Span, given.Path)
            ? DigestVerdict.Proved
            : DigestVerdict.Failed;
    }

    /// <summary>
    /// Reads one sample's range at the source and, once it has answered, at
    /// the replica, and says how the two compare. A range the source cannot
    /// read is no ground truth, and its replica is not asked.
    /// </summary>
    private static async Task<(VerificationSample Sample, Comparison Verdict)> CompareAsync(
        IObjectStore source, IObjectStore replica, ObjectKey key, VerificationSample sample,
        CancellationToken cancellationToken)
    {
        var (expected, _) = await RangeReader.ReadOrArchivedAsync(
            source, key, sample.Offset, sample.Length, cancellationToken).ConfigureAwait(false);
        if (expected is null)
        {
            return (sample, Comparison.Unread);
        }

        var (actual, archivedThere) = await RangeReader.ReadOrArchivedAsync(
            replica, key, sample.Offset, sample.Length, cancellationToken).ConfigureAwait(false);
        return (sample, archivedThere ? Comparison.Archived
            : actual is not null && expected.AsSpan().SequenceEqual(actual) ? Comparison.Matched
            : Comparison.Differed);
    }

    private enum Comparison
    {
        Unread,
        Matched,
        Differed,
        Archived,
    }

    private enum DigestVerdict
    {
        Proved,
        Failed,
        OverBudget,
    }

    /// <summary>
    /// Hashes the blob at the replica, short of its sixteen-byte locator —
    /// the digest's preimage (07 §2.2) — and compares in fixed time. A blob
    /// the replica cannot produce whole is a failure, exactly as a short
    /// range is for the comparison half.
    /// </summary>
    /// <returns>The verdict and the bytes it cost.</returns>
    private static async Task<(DigestVerdict Verdict, long Spent)> DigestProofAsync(
        IObjectStore replica,
        ObjectKey storeKey,
        ReadOnlyMemory<byte> expected,
        long budget,
        CancellationToken cancellationToken)
    {
        const int LocatorLength = 16;

        var metadata = await replica.GetMetadataAsync(storeKey, cancellationToken).ConfigureAwait(false);
        if (metadata.Metadata is not { } found || found.Length <= LocatorLength)
        {
            return (DigestVerdict.Failed, 0);
        }

        var length = found.Length - LocatorLength;
        if (length > budget)
        {
            return (DigestVerdict.OverBudget, 0);
        }

        using var read = await replica.OpenReadAsync(storeKey, new ObjectRange(0, length), cancellationToken)
            .ConfigureAwait(false);
        if (read.Outcome != OpenReadOutcome.Found || read.Content is null)
        {
            return (DigestVerdict.Failed, 0);
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        var remaining = length;
        while (remaining > 0)
        {
            var count = await read.Content.ReadAsync(
                buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return (DigestVerdict.Failed, length - remaining);
            }

            hash.AppendData(buffer, 0, count);
            remaining -= count;
        }

        Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
        hash.GetHashAndReset(actual);
        return (CryptographicOperations.FixedTimeEquals(actual, expected.Span) ? DigestVerdict.Proved : DigestVerdict.Failed, length);
    }
}
