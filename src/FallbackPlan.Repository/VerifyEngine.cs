using Bodu;
using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>The three verification levels (specification 05 §8, verbatim).</summary>
public enum VerifyLevel
{
    /// <summary>Two range reads: the blob is structurally intact and its record table authentic.</summary>
    LocatorAndFooter = 1,

    /// <summary>Whole blob: nothing has been altered since sealing.</summary>
    FooterAndDigest = 2,

    /// <summary>Whole blob plus decryption: every record is authentic and its content identifier truthful.</summary>
    EveryRecord = 3,
}

/// <summary>The outcome of verifying one blob.</summary>
/// <param name="Ok">Whether everything that could be checked passed.</param>
/// <param name="Level">The level that ran.</param>
/// <param name="RecordsVerified">How many records were content-verified (level 3).</param>
/// <param name="Detail">What went wrong, or the stated incapacity when records were sealed.</param>
/// <param name="RecordsSealed">
/// How many records could not be content-verified because they are sealed
/// to the repository public key (ADR-0042 §7). Not damage and not a pass:
/// their structure and the blob's digest verified; their content needs a
/// restore grant.
/// </param>
public sealed record BlobVerifyResult(bool Ok, VerifyLevel Level, int RecordsVerified, string? Detail, int RecordsSealed = 0);

/// <summary>The outcome of verifying one file version (E4).</summary>
/// <param name="Ok">Whether the file verified end to end.</param>
/// <param name="Detail">What went wrong, or what could not be checked.</param>
/// <param name="NeedsRestoreGrant">
/// The file's segments are sealed (ADR-0042 §7): nothing was found wrong —
/// content verification needs a restore grant. Distinct from damage so a
/// caller never reports a sealed file as a corrupt one.
/// </param>
public sealed record FileVerifyResult(bool Ok, string? Detail, bool NeedsRestoreGrant = false);

/// <summary>
/// The verification engine (specification 05 §8; FR-RST-002, NFR-REL-004):
/// routine verification uses level 1, replication receipts level 2, a full
/// check level 3 — and file verification proves the two distinct things
/// 06 §4.2 requires: each part authentic (per-record step 7) <b>and</b>
/// assembled correctly (the whole-file hash).
/// </summary>
public sealed class VerifyEngine : IDisposable
{
    private readonly RepositoryId _repositoryId;
    private readonly RepositoryKeySet _keys;
    private readonly IObjectStore _store;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly StoreBlobKeyDeriver _storeKeys;

    /// <summary>Creates an engine.</summary>
    public VerifyEngine(RepositoryId repositoryId, RepositoryKeySet keys, IObjectStore store)
    {
        ThrowHelper.ThrowIfNull(keys);
        ThrowHelper.ThrowIfNull(store);

        _repositoryId = repositoryId;
        _keys = keys;
        _store = store;
        _objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);

        // Built here, not when first needed: verifications binding keys at
        // once would each build one, and only one would be disposed.
        _storeKeys = new StoreBlobKeyDeriver(keys.KeyIdKey);
    }

    /// <summary>
    /// Verifies each blob <paramref name="blobs"/> lists at the requested
    /// level, up to eight at once, and answers each in listing order
    /// (ADR-0249).
    /// </summary>
    /// <remarks>
    /// A read the store refuses, rather than a blob that fails, is thrown in
    /// that blob's turn, once every blob listed before it is answered, and no
    /// read is left running.
    /// </remarks>
    /// <param name="blobs">The blobs, in the order they are answered.</param>
    /// <param name="level">How much of each blob to verify.</param>
    /// <param name="cancellationToken">Cancels the listing and every verification.</param>
    public IAsyncEnumerable<(ObjectEntry Blob, BlobVerifyResult Result)> VerifyBlobsAsync(
        IAsyncEnumerable<ObjectEntry> blobs, VerifyLevel level, CancellationToken cancellationToken) =>
        VerifyBlobsAsync(blobs, level, ListingReadAhead.DefaultInFlight, cancellationToken);

    /// <summary>
    /// Verifies each blob <paramref name="blobs"/> lists, at most
    /// <paramref name="inFlight"/> at once.
    /// </summary>
    internal IAsyncEnumerable<(ObjectEntry Blob, BlobVerifyResult Result)> VerifyBlobsAsync(
        IAsyncEnumerable<ObjectEntry> blobs, VerifyLevel level, int inFlight, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(blobs);

        // A verification holds the blob's footer and one read at a time, not
        // the blob, so the window is held to its count alone.
        return ListingReadAhead.FetchAsync(
            blobs,
            async (blob, token) => (blob, await VerifyBlobAsync(blob.Key, blob.Length, level, token).ConfigureAwait(false)),
            inFlight,
            release: null,
            cancellationToken);
    }

    /// <summary>Verifies one blob at the requested level.</summary>
    public ValueTask<BlobVerifyResult> VerifyBlobAsync(
        ObjectKey storeKey,
        long blobLength,
        VerifyLevel level,
        CancellationToken cancellationToken) =>
        VerifyBlobAsync(storeKey, blobLength, level, bindKey: false, cancellationToken);

    /// <summary>
    /// Verifies one blob at the requested level and, when
    /// <paramref name="bindKey"/> is set, that its envelope names the blob its
    /// store key derives from.
    /// </summary>
    /// <remarks>
    /// Every level authenticates a blob's bytes against its own footer, and
    /// none of them asks whether the blob is the one its key was given to. A
    /// sound blob stored under another blob's key passes them all. Binding the
    /// key catches it from the envelope the first read opens anyway, with no
    /// second store to compare lengths against, which is the check a store
    /// with nothing beside it has.
    /// </remarks>
    /// <param name="storeKey">The blob's store key.</param>
    /// <param name="blobLength">The blob's length in bytes.</param>
    /// <param name="level">How much of the blob to verify.</param>
    /// <param name="bindKey">Whether the envelope must name the blob <paramref name="storeKey"/> derives from.</param>
    /// <param name="cancellationToken">Cancels the verification.</param>
    public async ValueTask<BlobVerifyResult> VerifyBlobAsync(
        ObjectKey storeKey,
        long blobLength,
        VerifyLevel level,
        bool bindKey,
        CancellationToken cancellationToken)
    {
        // Level 1 — and the entry point for every level: locator, footer,
        // authentication, table validation, in two range reads plus the
        // envelope read.
        BlobReader reader;
        try
        {
            reader = await BlobReader.OpenAsync(
                _store, storeKey, blobLength, _repositoryId, _keys.DeriveClassKey, _objectIdDeriver, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BlobFormatException exception)
        {
            return new BlobVerifyResult(false, VerifyLevel.LocatorAndFooter, 0, exception.Message);
        }

        using (reader)
        {
            if (bindKey && KeyBindingDefect(reader, storeKey) is { } defect)
            {
                return new BlobVerifyResult(false, VerifyLevel.LocatorAndFooter, 0, defect);
            }

            if (level == VerifyLevel.LocatorAndFooter)
            {
                return new BlobVerifyResult(true, level, 0, null);
            }

            return await ReadThroughAsync(reader, storeKey, blobLength, level, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Verifies one file version end to end (E4; 06 §4.2; FR-RST-002): every
    /// segment authentic and truthfully identified, then the whole-file hash
    /// over the reassembled plaintext — sparse extents materialised as
    /// zeroes. The two checks are different and both required: per-segment
    /// verification cannot catch a wrong assembly of individually valid
    /// parts.
    /// </summary>
    public async ValueTask<FileVerifyResult> VerifyFileAsync(
        FileVersionManifest manifest,
        RepositoryReader reader,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(manifest);
        ThrowHelper.ThrowIfNull(reader);

        using var wholeFile = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        try
        {
            // A large file is read a reference run at a time (ADR-0202).
            await foreach (var pieces in RestorePart.StretchesAsync(manifest, reader, cancellationToken).ConfigureAwait(false))
            {
                foreach (var (_, reference, extent) in pieces)
                {
                    if (reference is { } segment)
                    {
                        var read = await reader.ReadSegmentAsync(segment.ObjectId, cancellationToken).ConfigureAwait(false);

                        if (read.Outcome == RecordReadOutcome.ContentSealed)
                        {
                            // Nothing is wrong with the file; nothing about its
                            // content can be checked from here (ADR-0042 §7).
                            return new FileVerifyResult(false,
                                Strings.VerifyEngine_FileSealed,
                                NeedsRestoreGrant: true);
                        }

                        if (read.Outcome != RecordReadOutcome.Ok)
                        {
                            return new FileVerifyResult(false,
                                Strings.FormatSegment_Unread(segment.LogicalOffset, read.Outcome, read.Detail));
                        }

                        wholeFile.AppendData(read.Plaintext!);
                    }
                    else if (extent is { } sparse)
                    {
                        var zeroes = new byte[Math.Min(sparse.Length, 64 * 1024)];
                        var remaining = sparse.Length;
                        while (remaining > 0)
                        {
                            var take = (int)Math.Min(remaining, (ulong)zeroes.Length);
                            wholeFile.AppendData(zeroes.AsSpan(0, take));
                            remaining -= (ulong)take;
                        }
                    }
                }
            }
        }
        catch (ManifestValidationException damaged)
        {
            // A run that did not read, or does not follow the one before it.
            return new FileVerifyResult(false, damaged.Message);
        }

        Span<byte> hash = stackalloc byte[32];
        wholeFile.GetHashAndReset(hash);

        return hash.SequenceEqual(manifest.WholeFileHash.Span)
            ? new FileVerifyResult(true, null)
            : new FileVerifyResult(false,
                Strings.VerifyEngine_ReassemblyMismatch);
    }

    /// <summary>
    /// Reads the blob <paramref name="reader"/> opened once, front to back,
    /// and checks it against the digest its locator carries (specification
    /// 05 §8). At the every-record level each record is verified from its
    /// bytes as they pass, and one sealed to a key this engine does not hold
    /// has its framing checked against the footer instead (ADR-0042 §7).
    /// </summary>
    /// <remarks>
    /// A record is judged before the digest, so a damaged record that would
    /// open is named by its offset. A record the pass cannot hold, one
    /// outside the bytes still to come or longer than any record may be, is
    /// read on its own, with that read's guards.
    /// </remarks>
    private async ValueTask<BlobVerifyResult> ReadThroughAsync(
        BlobReader reader, ObjectKey storeKey, long blobLength, VerifyLevel level, CancellationToken cancellationToken)
    {
        // The digest preimage is [0, blobLength − 16) — the locator cannot be
        // inside its own preimage (05 §5 erratum); its stored prefix is the
        // comparison surface here, and the full digest's durable home is the
        // catalogue (Q16).
        var preimageLength = blobLength - FooterLocator.Length;
        RecordTableEntry[] records = level == VerifyLevel.EveryRecord
            ? [.. reader.RecordTable.OrderBy(entry => entry.PhysicalOffset)]
            : [];

        using var read = await _store.OpenReadAsync(storeKey, new ObjectRange(0, blobLength), cancellationToken)
            .ConfigureAwait(false);

        // A blob collected since it was opened, which a sweep beside a
        // collection can meet, is answered as unread rather than judged.
        if (read.Outcome != OpenReadOutcome.Found)
        {
            return new BlobVerifyResult(false, level, 0, Strings.FormatVerifyEngine_BlobNotReadWhole(read.Outcome));
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var content = read.Content!;
        var buffer = new byte[64 * 1024];
        var held = Array.Empty<byte>();
        var passed = 0L;
        var verified = 0;
        var contentSealed = 0;

        foreach (var entry in records)
        {
            var start = (long)entry.PhysicalOffset;
            var length = reader.RecordLength(entry);
            BlobRun? run = null;
            if (start >= passed && entry.StoredLength <= FormatLimits.MaxRecordStoredLength && start + length <= preimageLength)
            {
                await HashAsync(content, hash, start - passed, buffer, cancellationToken).ConfigureAwait(false);

                // A record read decrypts into an array of its own and keeps
                // nothing of the run it is given, so one array serves each.
                if (held.Length < length)
                {
                    held = new byte[length];
                }

                var bytes = held.AsMemory(0, (int)length);
                await content.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                hash.AppendData(bytes.Span);
                passed = start + length;
                run = new BlobRun(start, bytes);
            }

            var result = await reader.ReadRecordAsync(entry, run, cancellationToken).ConfigureAwait(false);

            // A sealed record on a write-only holder is a stated incapacity,
            // never a failure and never a silent pass (ADR-0042 §7): its
            // framing is checked here and its bytes are in the digest; its
            // content needs a restore grant.
            if (result.Outcome == RecordReadOutcome.ContentSealed)
            {
                result = await reader.CheckFramingAsync(entry, run, cancellationToken).ConfigureAwait(false) ?? result;
            }

            if (result.Outcome == RecordReadOutcome.ContentSealed)
            {
                contentSealed++;
                continue;
            }

            if (result.Outcome != RecordReadOutcome.Ok)
            {
                return new BlobVerifyResult(false, level, verified,
                    Strings.FormatVerifyEngine_RecordUnread(entry.ObjectId, entry.PhysicalOffset, result.Outcome, result.Detail),
                    contentSealed);
            }

            verified++;
        }

        await HashAsync(content, hash, preimageLength - passed, buffer, cancellationToken).ConfigureAwait(false);
        var locatorBytes = new byte[FooterLocator.Length];
        await content.ReadExactlyAsync(locatorBytes, cancellationToken).ConfigureAwait(false);

        var digest = new byte[32];
        hash.GetHashAndReset(digest);
        if (BinaryPrimitives.ReadUInt64BigEndian(digest) != FooterLocator.Parse(locatorBytes, blobLength).DigestPrefix)
        {
            return new BlobVerifyResult(false, level, verified, Strings.VerifyEngine_BlobAltered, contentSealed);
        }

        return new BlobVerifyResult(true, level, verified,
            contentSealed == 0
                ? null
                : Strings.FormatVerifyEngine_RecordsSealed(contentSealed.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            contentSealed);
    }

    private static async ValueTask HashAsync(
        Stream content, IncrementalHash hash, long count, byte[] buffer, CancellationToken cancellationToken)
    {
        while (count > 0)
        {
            var take = (int)Math.Min(count, buffer.Length);
            await content.ReadExactlyAsync(buffer.AsMemory(0, take), cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer.AsSpan(0, take));
            count -= take;
        }
    }

    /// <summary>
    /// Why the blob <paramref name="reader"/> opened is not the one
    /// <paramref name="storeKey"/> names, or null when it is.
    /// </summary>
    private string? KeyBindingDefect(BlobReader reader, ObjectKey storeKey)
    {
        var named = BlobStoreKeys.ForBlob(reader.Envelope.BlobClass, _storeKeys.Derive(reader.Envelope.BlobId));
        return string.Equals(named.Value, storeKey.Value, StringComparison.Ordinal)
            ? null
            : Strings.FormatVerifyEngine_DifferentBlob(named.Value);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _objectIdDeriver.Dispose();
        _storeKeys.Dispose();
    }
}
