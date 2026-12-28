using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using Bodu;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FallbackPlan.Repository.Packing.Resources;

namespace FallbackPlan.Repository.Packing;

/// <summary>
/// Where a record sits and how long it is — the part of a
/// <see cref="RecordTableEntry"/> a location cache can answer, without the
/// ordinal, the logical length or the object type that only the
/// authenticated footer states.
/// </summary>
/// <remarks>
/// Those three are exactly the fields the record's own protection already
/// covers: the object type and (before format 3) the ordinal are AAD
/// inputs, so a header that lies about either fails its tag; the logical
/// length is what 04 §6 step 7's plaintext re-hash checks. So a read from a
/// span is not a read with three checks missing — it is a read whose three
/// remaining checks moved from the footer to the cipher.
/// </remarks>
public readonly record struct RecordSpan(
    ObjectId ObjectId,
    ulong PhysicalOffset,
    uint StoredLength,
    ushort CompressionProfileValue,
    ushort EncryptionProfileValue)
{
    /// <summary>The span a footer's table entry describes.</summary>
    public static RecordSpan From(RecordTableEntry entry) => new(
        entry.ObjectId,
        entry.PhysicalOffset,
        entry.StoredLength,
        entry.CompressionProfileValue,
        entry.EncryptionProfileValue);
}

/// <summary>
/// A contiguous stretch of one blob a caller already holds — what a single
/// coalesced ranged read fetched (NFR-PERF-009). Records whose framing falls
/// inside it are opened from these bytes instead of from a read of their own.
/// </summary>
/// <remarks>
/// Holding bytes changes only where they came from. Everything a record read
/// checks — the header cross-check, the AEAD tag, the plaintext re-hash of
/// 04 §6 step 7 — runs identically on a slice of a run and on a read of one
/// record, because a bigger read is a transport decision and never a
/// verification one.
/// </remarks>
/// <param name="Offset">Where these bytes start within the blob.</param>
/// <param name="Bytes">The bytes themselves.</param>
public readonly record struct BlobRun(long Offset, ReadOnlyMemory<byte> Bytes)
{
    /// <summary>Where these bytes end within the blob, exclusive.</summary>
    public long End => Offset + Bytes.Length;

    /// <summary>
    /// The stretch at <paramref name="offset"/>, when this run covers all of
    /// it. A run that covers only part of a record answers false: a short
    /// slice would read as a truncated record, which is a damage finding
    /// about the blob rather than about the prefetch.
    /// </summary>
    public bool TrySlice(long offset, long length, out ReadOnlyMemory<byte> slice)
    {
        if (offset >= Offset && length >= 0 && offset + length <= End)
        {
            slice = Bytes.Slice((int)(offset - Offset), (int)length);
            return true;
        }

        slice = default;
        return false;
    }
}

/// <summary>
/// Reads a sealed blob through its recovery footer alone (specification
/// 05 §4, 04 §6; FR-ARCH-006, FR-MAN-007): the locator and footer are
/// reached in exactly two range reads, one further small read fetches the
/// envelope's key-derivation selectors, and from there every record is
/// locatable and verifiable with no index and no catalogue.
/// </summary>
/// <remarks>
/// Every record read ends with 04 §6 step 7: the decrypted, decompressed
/// plaintext is re-hashed and its implied object identifier compared — a
/// reader that skips that step restores corrupt data and reports success.
/// Corruption is local: each record resolves to its own
/// <see cref="RecordReadResult"/>.
/// <para>
/// One reader may be read from several threads at once, which is the whole
/// point of caching it: the objects a publication wants cluster into a few
/// blobs. Everything a record read touches is either immutable or local to
/// the call, with one exception — the zstd context, which is a stateful
/// native decoder and is guarded below. The one count a read adds to is
/// atomic.
/// </para>
/// </remarks>
public sealed class BlobReader : IDisposable
{
    private readonly IObjectStore _store;
    private readonly ObjectKey _key;
    private readonly long _blobLength;
    private readonly RepositoryId _repositoryId;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly byte[] _blobKey;

    // How this blob's records are keyed, which its envelope decides and its
    // caller does not. Format 1 and 2: one key for every record — the blob
    // key, or the content key a grant opened — in _recordKey. Format 3: a key
    // per record, expanded from _classKey on the structure plane, or opened
    // one share at a time through _opener in the sealed data plane. Exactly
    // one of the three is non-null; all three null means the records are
    // sealed to an authority this reader was not given.
    private readonly byte[]? _recordKey;
    private readonly byte[]? _classKey;
    private readonly SealedContentKeyOpener? _opener;
    private readonly int _recordPrefixLength;

    // True for a reader framed before its envelope was read: its envelope's
    // stamp is a guess, so each record's is taken from its own header instead
    // — a stated length meaning format 3 and none meaning format 9 — and the
    // record's associated data, which names the stamp, checks the guess.
    private readonly bool _stampFromHeader;
    private readonly ZstdSegmentDecompressor _decompressor = new();
    private readonly Lock _decompressorGate = new();
    private long _rawFramesCopied;

    /// <summary>
    /// Where a record whose payload a decoder or a copy reads from is opened
    /// (ADR-0224 Amendment 2). A test sets it before the reads it watches.
    /// </summary>
    internal ArrayPool<byte> OpenedPayloads { get; set; } = ArrayPool<byte>.Shared;

    private BlobReader(
        IObjectStore store,
        ObjectKey key,
        long blobLength,
        RepositoryId repositoryId,
        ObjectIdDeriver objectIdDeriver,
        BlobEnvelope envelope,
        byte[] blobKey,
        byte[]? recordKey,
        byte[]? classKey,
        SealedContentKeyOpener? opener,
        IReadOnlyList<RecordTableEntry> recordTable,
        bool stampFromHeader = false)
    {
        _store = store;
        _key = key;
        _blobLength = blobLength;
        _repositoryId = repositoryId;
        _objectIdDeriver = objectIdDeriver;
        Envelope = envelope;
        _blobKey = blobKey;
        _recordKey = recordKey;
        _classKey = classKey;
        _opener = opener;
        _recordPrefixLength = RecordFraming.PrefixLength(envelope.FormatVersion, envelope.BlobClass);
        _stampFromHeader = stampFromHeader;
        RecordTable = recordTable;
    }

    /// <summary>
    /// The keys an envelope implies — shared by the full open and the
    /// framing-only one, so a blob opened either way is keyed identically.
    /// </summary>
    /// <remarks>
    /// Three ways a record is keyed, and the envelope picks one. A format-3
    /// blob keys per record, so nothing is opened here: a structure-plane
    /// record expands the class key (kept for the reads), and a data
    /// record's share is opened one at a time, where a refusal costs that
    /// record and not the blob.
    /// </remarks>
    private static (byte[] BlobKey, byte[]? RecordKey, byte[]? ClassKey, SealedContentKeyOpener? Opener) DeriveKeys(
        BlobEnvelope envelope,
        Func<BlobClass, KeyGeneration, byte[]> classKeyProvider,
        SealedContentKeyOpener? sealedContentKeyOpener,
        ILogger log)
    {
        // A sealed data blob's STRUCTURE lives on the metadata plane
        // (ADR-0042 §2) in both formats that have one: its footer key derives
        // from the metadata class key, and only its records need a content
        // key. Asked by version and class rather than by "at least version
        // 2", because format 3 seals per record and would answer the second
        // question wrongly.
        var isData = envelope.BlobClass == BlobClass.Data;
        var sealedPerBlob = FormatVersions.SealsContentPerBlob(envelope.FormatVersion, isData);
        var sealedPerRecord = FormatVersions.SealsContentPerRecord(envelope.FormatVersion, isData);
        var structureClass = sealedPerBlob || sealedPerRecord ? BlobClass.Metadata : envelope.BlobClass;

        var classKey = classKeyProvider(structureClass, envelope.KeyGeneration);
        var blobKey = new byte[BlobKeyDeriver.BlobKeyLength];
        BlobKeyDeriver.Derive(classKey, envelope.BlobSalt, envelope.WriterId, envelope.BlobCounter, blobKey);

        byte[]? recordKey = null;
        byte[]? retainedClassKey = null;
        SealedContentKeyOpener? recordOpener = null;

        if (FormatVersions.HasRelocatableRecords(envelope.FormatVersion))
        {
            if (sealedPerRecord)
            {
                recordOpener = sealedContentKeyOpener;
            }
            else
            {
                retainedClassKey = classKey.AsSpan().ToArray();
            }
        }
        else if (!sealedPerBlob)
        {
            recordKey = blobKey;
        }
        else if (sealedContentKeyOpener is not null)
        {
            try
            {
                recordKey = sealedContentKeyOpener.OpenBlobKey(envelope);
            }
            catch (Exception refusal) when (refusal is SealedContentException or ArgumentException)
            {
                // Every call site proves the authority against the descriptor
                // before constructing an opener, so a share that still does
                // not open is THIS blob's damage — tampered, transplanted, or
                // a low-order ephemeral. Contained to the blob exactly as a
                // failed footer is (ADR-0042 §7): one hostile object must not
                // abort loading every other blob.
                CryptographicOperations.ZeroMemory(blobKey);
                Log.SealedShareRefused(log, envelope.BlobId);
                throw new BlobFormatException(Strings.BlobReader_SealedShareDoesNotOpen);
            }
            catch
            {
                CryptographicOperations.ZeroMemory(blobKey);
                throw;
            }
        }

        return (blobKey, recordKey, retainedClassKey, recordOpener);
    }

    /// <summary>
    /// Opens a blob's <b>framing</b> alone: one ranged read of the envelope,
    /// no locator and no footer, so <see cref="RecordTable"/> is empty and
    /// only <see cref="ReadRecordAsync(RecordSpan, CancellationToken)"/> can
    /// be used. For a caller that already knows where its records are
    /// (NFR-PERF-009), this is the whole per-blob cost: one read instead of
    /// three, and nothing scattered across the object.
    /// </summary>
    /// <remarks>
    /// A format-3 blob needs the envelope only for its format version and
    /// key generation; a format-2 blob needs its salt, writer and counter
    /// too, because the per-blob key derives from them
    /// (<see cref="BlobKeyDeriver"/>). Either way it is the same 88 or 168
    /// bytes at offset 0, and the same fact for every record in the blob.
    /// </remarks>
    public static async ValueTask<BlobReader> OpenFramingAsync(
        IObjectStore store,
        ObjectKey key,
        long blobLength,
        RepositoryId repositoryId,
        Func<BlobClass, KeyGeneration, byte[]> classKeyProvider,
        ObjectIdDeriver objectIdDeriver,
        CancellationToken cancellationToken,
        SealedContentKeyOpener? sealedContentKeyOpener = null,
        ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(classKeyProvider);
        ThrowHelper.ThrowIfNull(objectIdDeriver);

        if (blobLength < BlobEnvelope.Length + BlobFooter.HeaderLength + RecordCipher.TagLength + FooterLocator.Length)
        {
            throw new BlobFormatException(Strings.FormatBlobReader_ByteObjectTooShortSealed(blobLength));
        }

        var envelopeLength = Math.Min(BlobEnvelope.MaxLength, blobLength - FooterLocator.Length);
        var envelopeBytes = await ReadRangeAsync(store, key, 0, envelopeLength, cancellationToken).ConfigureAwait(false);

        return OpenFramingFrom(
            store, key, blobLength, repositoryId, classKeyProvider, objectIdDeriver, envelopeBytes,
            sealedContentKeyOpener, logger);
    }

    /// <summary>
    /// The same framing open from envelope bytes already in hand — a caller
    /// whose coalesced read began at offset 0 has them, and the envelope is
    /// then folded into that run rather than paid for separately
    /// (NFR-PERF-009). Identical in every other respect: the same parse and
    /// the same <see cref="DeriveKeys"/>, so a blob framed either way is
    /// keyed the same.
    /// </summary>
    public static BlobReader OpenFramingFrom(
        IObjectStore store,
        ObjectKey key,
        long blobLength,
        RepositoryId repositoryId,
        Func<BlobClass, KeyGeneration, byte[]> classKeyProvider,
        ObjectIdDeriver objectIdDeriver,
        ReadOnlyMemory<byte> envelopeBytes,
        SealedContentKeyOpener? sealedContentKeyOpener = null,
        ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(classKeyProvider);
        ThrowHelper.ThrowIfNull(objectIdDeriver);

        if (blobLength < BlobEnvelope.Length + BlobFooter.HeaderLength + RecordCipher.TagLength + FooterLocator.Length)
        {
            throw new BlobFormatException(Strings.FormatBlobReader_ByteObjectTooShortSealed(blobLength));
        }

        var envelope = BlobEnvelope.Parse(envelopeBytes.Span);

        var (blobKey, recordKey, retainedClassKey, recordOpener) =
            DeriveKeys(envelope, classKeyProvider, sealedContentKeyOpener, logger ?? NullLogger.Instance);

        return new BlobReader(
            store, key, blobLength, repositoryId, objectIdDeriver, envelope, blobKey, recordKey, retainedClassKey,
            recordOpener, []);
    }

    /// <summary>
    /// A data blob framed as format 3 frames it, from nothing read
    /// (NFR-PERF-009, ADR-0166): a format-3 data record carries its own nonce
    /// and its own sealed key, so its version, its class and its blob's id
    /// are all an envelope would add to a read by its span. A record of an
    /// older format read this way fails closed, at its share or its tag, and
    /// its caller frames the blob from its envelope instead. Format 9 frames
    /// its records as format 3 does, and each record's stamp is taken from
    /// its header: one that states its length is format 3's and one that
    /// states none format 9's, which the tag then checks (ADR-0223). One that
    /// states none may be stamp 12's too, whose share takes its blob's
    /// agreement: the construction that opens the share says which, and the
    /// tag checks that as well (ADR-0235).
    /// </summary>
    /// <remarks>
    /// Nothing is taken on trust that an envelope would have proved: a
    /// framing open authenticates nothing of the envelope, and a record's
    /// additional data binds the repository, the version, the type and the
    /// object id however its blob was framed.
    /// </remarks>
    public static BlobReader AssumingRelocatableData(
        IObjectStore store,
        ObjectKey key,
        long blobLength,
        RepositoryId repositoryId,
        ObjectIdDeriver objectIdDeriver,
        BlobId blobId,
        SealedContentKeyOpener sealedContentKeyOpener)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(objectIdDeriver);
        ThrowHelper.ThrowIfNull(sealedContentKeyOpener);

        var assumed = new BlobEnvelope(
            FormatVersions.RelocatableRecords,
            BlobClass.Data,
            KeyGeneration.Zero,
            blobId,
            new byte[32],
            blobCounter: 0,
            WriterId.FromBytes(new byte[16]));
        return new BlobReader(
            store, key, blobLength, repositoryId, objectIdDeriver, assumed, new byte[BlobKeyDeriver.BlobKeyLength],
            recordKey: null, classKey: null, sealedContentKeyOpener, [], stampFromHeader: true);
    }

    /// <summary>
    /// A metadata blob framed as format 3 frames it, from nothing read but
    /// the key generation its caller was told the blob was written at
    /// (NFR-PERF-009, ADR-0167): a format-3 metadata record carries its own
    /// nonce and is keyed by its type and id under that generation's class
    /// key, so the generation is all an envelope would add that the record
    /// does not. A record of an older format, or one written at another
    /// generation, fails closed at its tag, and its caller frames the blob
    /// from its envelope instead. A format-9 record's stamp is taken from its
    /// header, as <see cref="AssumingRelocatableData"/> takes it.
    /// </summary>
    /// <remarks>
    /// The generation is taken as a hint and nothing more. A record keyed
    /// under the wrong one does not open, and a record's additional data
    /// binds the repository, the version, the type and the object id however
    /// its blob was framed.
    /// </remarks>
    public static BlobReader AssumingRelocatableMetadata(
        IObjectStore store,
        ObjectKey key,
        long blobLength,
        RepositoryId repositoryId,
        Func<BlobClass, KeyGeneration, byte[]> classKeyProvider,
        ObjectIdDeriver objectIdDeriver,
        BlobId blobId,
        KeyGeneration keyGeneration)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(classKeyProvider);
        ThrowHelper.ThrowIfNull(objectIdDeriver);

        var assumed = new BlobEnvelope(
            FormatVersions.RelocatableRecords,
            BlobClass.Metadata,
            keyGeneration,
            blobId,
            new byte[32],
            blobCounter: 0,
            WriterId.FromBytes(new byte[16]));
        return new BlobReader(
            store, key, blobLength, repositoryId, objectIdDeriver, assumed, new byte[BlobKeyDeriver.BlobKeyLength],
            recordKey: null, classKeyProvider(BlobClass.Metadata, keyGeneration), opener: null, [],
            stampFromHeader: true);
    }

    /// <summary>The longest leading stretch this blob's envelope can occupy.</summary>
    public static long EnvelopeReadLength(long blobLength) =>
        Math.Min(BlobEnvelope.MaxLength, blobLength - FooterLocator.Length);

    /// <summary>The store key this blob was opened from.</summary>
    public ObjectKey StoreKey => _key;

    /// <summary>The blob's cleartext envelope.</summary>
    public BlobEnvelope Envelope { get; }

    /// <summary>The authenticated record table from the recovery footer.</summary>
    public IReadOnlyList<RecordTableEntry> RecordTable { get; }

    /// <summary>
    /// Opens a blob: locator (range read one), then footer (range read two)
    /// with the envelope (one further small read) asked for beside it, then
    /// footer authentication and record-table validation.
    /// </summary>
    /// <param name="store">The object store.</param>
    /// <param name="key">The blob's store key.</param>
    /// <param name="blobLength">The object's length, from the listing or metadata.</param>
    /// <param name="repositoryId">The repository identity the footer must authenticate against.</param>
    /// <param name="classKeyProvider">
    /// Supplies the data or metadata key for a generation; the caller owns
    /// the returned buffer. A sealed v2 data blob's structure derives from
    /// the METADATA class key (ADR-0042 §2), and the provider is asked for
    /// exactly that — a write-only holder never needs a data key.
    /// </param>
    /// <param name="objectIdDeriver">The caller-owned deriver used for content verification.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <param name="sealedContentKeyOpener">
    /// A restore grant's capability to open sealed content keys: one per blob
    /// from a format-2 envelope, one per record from a format-3 record's
    /// prefix. Null means structure-only — the record table opens and record
    /// reads answer <see cref="RecordReadOutcome.ContentSealed"/>.
    /// </param>
    /// <param name="logger">Where the open and any contained sealed-share refusal are recorded.</param>
    /// <exception cref="BlobFormatException">The blob is damaged — every refusal names its finding.</exception>
    public static async ValueTask<BlobReader> OpenAsync(
        IObjectStore store,
        ObjectKey key,
        long blobLength,
        RepositoryId repositoryId,
        Func<BlobClass, KeyGeneration, byte[]> classKeyProvider,
        ObjectIdDeriver objectIdDeriver,
        CancellationToken cancellationToken,
        SealedContentKeyOpener? sealedContentKeyOpener = null,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;

        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(classKeyProvider);
        ThrowHelper.ThrowIfNull(objectIdDeriver);

        if (blobLength < BlobEnvelope.Length + BlobFooter.HeaderLength + RecordCipher.TagLength + FooterLocator.Length)
        {
            throw new BlobFormatException(Strings.FormatBlobReader_ByteObjectTooShortSealed(blobLength));
        }

        // Range read one: the locator — the last 16 bytes.
        var locatorBytes = await ReadRangeAsync(
            store, key, blobLength - FooterLocator.Length, FooterLocator.Length, cancellationToken).ConfigureAwait(false);
        var locator = FooterLocator.Parse(locatorBytes, blobLength);

        // Range read two: the footer — everything between its offset and the
        // locator. The footer is then in hand: two range reads, as specified.
        // Beside it, one further small read: the envelope's key-derivation
        // selectors, at offset 0, which nothing read so far decides. The
        // largest envelope is read unconditionally, since the version that
        // decides its shape sits inside it. The two are asked for at once and
        // judged footer first, so which refusal an open gives does not depend
        // on which answers first; the locator is read alone, so a blob that is
        // gone is asked for once (ADR-0257).
        var footerLength = blobLength - FooterLocator.Length - (long)locator.FooterOffset;
        var footerRead = ReadRangeAsync(store, key, (long)locator.FooterOffset, footerLength, cancellationToken);
        using var envelopeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var envelopeRead = ReadRangeAsync(
            store, key, 0, EnvelopeReadLength(blobLength), envelopeCancellation.Token).AsTask();

        byte[] footerBytes;
        uint recordCount;
        uint cborLength;
        try
        {
            footerBytes = await footerRead.ConfigureAwait(false);
            (recordCount, cborLength) = BlobFooter.ParseHeader(footerBytes);

            if (footerLength != BlobFooter.HeaderLength + cborLength + RecordCipher.TagLength)
            {
                throw new BlobFormatException(Strings.BlobReader_FooterSDeclaredTableLength);
            }
        }
        catch
        {
            await envelopeCancellation.CancelAsync().ConfigureAwait(false);
            await ((Task)envelopeRead).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }

        var envelope = BlobEnvelope.Parse(await envelopeRead.ConfigureAwait(false));

        // A sealed data blob's STRUCTURE lives on the metadata plane
        // (ADR-0042 §2) in both formats that have one: its footer key derives
        // from the metadata class key, and only its records need a content
        // key. Asked by version and class rather than by "at least version
        // 2", because format 3 seals per record and would answer the second
        // question wrongly.
        var isData = envelope.BlobClass == BlobClass.Data;
        var sealedPerBlob = FormatVersions.SealsContentPerBlob(envelope.FormatVersion, isData);
        var sealedPerRecord = FormatVersions.SealsContentPerRecord(envelope.FormatVersion, isData);
        var structureClass = sealedPerBlob || sealedPerRecord ? BlobClass.Metadata : envelope.BlobClass;

        var classKey = classKeyProvider(structureClass, envelope.KeyGeneration);
        var blobKey = new byte[BlobKeyDeriver.BlobKeyLength];
        BlobKeyDeriver.Derive(classKey, envelope.BlobSalt, envelope.WriterId, envelope.BlobCounter, blobKey);

        Span<byte> nonce = stackalloc byte[RecordNonce.AesGcmLength];
        RecordNonce.WriteFooterNonce(nonce);
        Span<byte> aad = stackalloc byte[FooterAad.Length];
        FooterAad.Write(repositoryId, envelope.FormatVersion, envelope.BlobId, recordCount, aad);

        var table = new byte[cborLength];
        var authenticated = RecordCipher.TryOpen(
            blobKey,
            nonce,
            aad,
            footerBytes.AsSpan(BlobFooter.HeaderLength, (int)cborLength),
            footerBytes.AsSpan(BlobFooter.HeaderLength + (int)cborLength, RecordCipher.TagLength),
            table);

        if (!authenticated)
        {
            CryptographicOperations.ZeroMemory(blobKey);
            throw new BlobFormatException(Strings.BlobReader_RecoveryFooterFailedAuthentication);
        }

        var entries = BlobFooter.DecodeRecordTable(
            table, recordCount, blobLength, RecordFraming.PrefixLength(envelope.FormatVersion, envelope.BlobClass));

        var (_, recordKey, retainedClassKey, recordOpener) =
            DeriveKeys(envelope, classKeyProvider, sealedContentKeyOpener, log);

        Log.BlobOpened(log, envelope.BlobId, entries.Count);

        return new BlobReader(
            store, key, blobLength, repositoryId, objectIdDeriver, envelope, blobKey, recordKey, retainedClassKey,
            recordOpener, entries);
    }

    /// <summary>
    /// Reads one record's sealed bytes — prefix, ciphertext and tag, exactly
    /// as this blob holds them — without opening it, for
    /// <c>BlobWriter.AppendSealedRecordAsync</c> to copy verbatim into
    /// another blob (ADR-0052 §4, ADR-0067).
    /// </summary>
    /// <remarks>
    /// There is no key path here at all, which is the point: a format-3
    /// record's key is its object's and its nonce rides its own prefix, so
    /// relocation needs nothing this reader would have to hold. The
    /// header-against-table cross-check still runs, because a compactor that
    /// skipped it would relocate corruption faithfully.
    /// </remarks>
    /// <param name="entry">The record's footer-table entry.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The sealed bytes, or the finding that stopped the read.</returns>
    public ValueTask<SealedRecordReadResult> ReadSealedRecordAsync(
        RecordTableEntry entry, CancellationToken cancellationToken) =>
        ReadSealedRecordAsync(entry, held: null, cancellationToken);

    /// <summary>
    /// The same read, served from <paramref name="held"/> when it covers the
    /// record and from a read of its own when it does not. The record is
    /// checked exactly as one read alone (ADR-0256).
    /// </summary>
    /// <param name="entry">The record's footer-table entry.</param>
    /// <param name="held">Bytes of this blob the caller already holds, or null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The sealed bytes, or the finding that stopped the read.</returns>
    public async ValueTask<SealedRecordReadResult> ReadSealedRecordAsync(
        RecordTableEntry entry, BlobRun? held, CancellationToken cancellationToken)
    {
        var framed = await ReadFramedAsync(entry, held, cancellationToken).ConfigureAwait(false);
        return framed.Bytes is { } bytes
            ? SealedRecordReadResult.Success(bytes[RecordHeader.Length..].ToArray())
            : SealedRecordReadResult.Failure(framed.Outcome, framed.Detail!);
    }

    /// <summary>
    /// Checks one record's framing without opening it: the profile and length
    /// guards and the header-against-table cross-check every record read
    /// begins with, none of which needs a key (ADR-0042 §7), from
    /// <paramref name="held"/> when it covers the record and from a read of
    /// its own when it does not.
    /// </summary>
    /// <param name="entry">The record's footer-table entry.</param>
    /// <param name="held">Bytes of this blob the caller already holds, or null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Null when the framing is sound; otherwise the finding, as a read of the record would answer it.</returns>
    public async ValueTask<RecordReadResult?> CheckFramingAsync(
        RecordTableEntry entry, BlobRun? held, CancellationToken cancellationToken)
    {
        var framed = await ReadFramedAsync(entry, held, cancellationToken).ConfigureAwait(false);
        return framed.Bytes is null ? RecordReadResult.Failure(framed.Outcome, framed.Detail!) : null;
    }

    /// <summary>
    /// The read every record read begins with: the profile and length
    /// guards, one ranged read of the whole framed record, and the
    /// header-against-table cross-check of 05 §3.1. Shared so that opening a
    /// record and relocating one cannot disagree about what a well-formed
    /// record is.
    /// </summary>
    private async ValueTask<FramedRecord> ReadFramedAsync(
        RecordTableEntry entry, BlobRun? held, CancellationToken cancellationToken)
    {
        var framed = await ReadFramedAsync(
            RecordSpan.From(entry), entry.LogicalLength, held, cancellationToken).ConfigureAwait(false);
        if (framed.Header is not { } header)
        {
            return framed;
        }

        // The three a span cannot state, checked here because a footer did.
        // A format-9 header states no length to check, and the record is held
        // to the footer's instead.
        if (header.Ordinal != entry.Ordinal ||
            (header.StatesLogicalLength && header.LogicalLength != entry.LogicalLength) ||
            header.ObjectType != entry.ObjectType)
        {
            return FramedRecord.Refused(
                RecordReadOutcome.FormatViolation,
                Strings.FormatBlobReader_HeaderDisagreesWithFooter(entry.PhysicalOffset.ToString(CultureInfo.InvariantCulture)));
        }

        return framed with { LogicalLength = entry.LogicalLength };
    }

    /// <summary>
    /// The same read from a <see cref="RecordSpan"/>: a caller that knows
    /// where a record is but holds no footer. The four fields a span states
    /// are cross-checked against the header exactly as the footer's are; the
    /// other three are left to the cipher and to step 7, which is what
    /// <see cref="RecordSpan"/>'s own remarks explain.
    /// </summary>
    private async ValueTask<FramedRecord> ReadFramedAsync(
        RecordSpan entry, ulong logicalLengthGuard, BlobRun? held, CancellationToken cancellationToken)
    {
        if (!EncryptionProfile.TryFromValue(entry.EncryptionProfileValue, out var encryptionProfile) ||
            encryptionProfile != EncryptionProfile.Aes256GcmV1)
        {
            return FramedRecord.Refused(
                RecordReadOutcome.UnsupportedProfile,
                Strings.FormatBlobReader_UnsupportedEncryption(entry.EncryptionProfileValue.ToString("x4", CultureInfo.InvariantCulture)));
        }

        if (logicalLengthGuard > (ulong)FormatLimits.MaxRecordStoredLength)
        {
            return FramedRecord.Refused(
                RecordReadOutcome.FormatViolation,
                Strings.FormatBlobReader_LengthPastSegmentBound(logicalLengthGuard.ToString(CultureInfo.InvariantCulture)));
        }

        long recordLength = RecordHeader.Length + _recordPrefixLength + entry.StoredLength + RecordCipher.TagLength;

        // Bytes already in hand when a prefetch coalesced this record's blob
        // into a run that covers it; one ranged read of its own otherwise.
        // Which of the two it was changes nothing below: the same
        // cross-check, the same cipher, the same step 7.
        var recordBytes = held is { } run && run.TrySlice((long)entry.PhysicalOffset, recordLength, out var slice)
            ? slice
            : await ReadRangeAsync(
                _store, _key, (long)entry.PhysicalOffset, recordLength, cancellationToken).ConfigureAwait(false);

        var containerVersion = _stampFromHeader && recordBytes.Length >= RecordHeader.Length
            ? StampImpliedBy(recordBytes.Span[..RecordHeader.Length])
            : Envelope.FormatVersion;

        RecordHeader header;
        try
        {
            header = RecordHeader.Parse(recordBytes.Span[..RecordHeader.Length], containerVersion);
        }
        catch (RecordFormatException exception)
        {
            return FramedRecord.Refused(RecordReadOutcome.FormatViolation, exception.Message);
        }

        if (header.ObjectId != entry.ObjectId ||
            header.StoredLength != entry.StoredLength ||
            header.CompressionProfile.Value != entry.CompressionProfileValue ||
            header.EncryptionProfile.Value != entry.EncryptionProfileValue)
        {
            return FramedRecord.Refused(
                RecordReadOutcome.FormatViolation,
                Strings.FormatBlobReader_HeaderDisagreesWithEntry(entry.PhysicalOffset.ToString(CultureInfo.InvariantCulture)));
        }

        return new FramedRecord(
            recordBytes,
            header,
            containerVersion,
            header.StatesLogicalLength ? header.LogicalLength : null,
            RecordReadOutcome.Ok,
            null);
    }

    /// <summary>
    /// The container a record framed before its envelope was read was
    /// sealed in, as its header implies it: format 9's states no length and
    /// format 3's states one. A guess the tag checks, since the stamp is in
    /// the record's associated data. A data record whose header states no
    /// length may be stamp 12's too, which its share then says.
    /// </summary>
    private static ushort StampImpliedBy(ReadOnlySpan<byte> header) =>
        BinaryPrimitives.ReadUInt64BigEndian(header[10..]) == 0
            ? FormatVersions.UnstatedRecordLengths
            : FormatVersions.RelocatableRecords;

    /// <summary>
    /// One framed record: its bytes and header, the stamp of the container
    /// it was read as sealed in, and the plaintext length an authenticated
    /// source states for it — the footer's, a header that states one, or
    /// none yet, when the record's own frame must say once it is opened.
    /// </summary>
    private readonly record struct FramedRecord(
        ReadOnlyMemory<byte>? Bytes,
        RecordHeader? Header,
        ushort ContainerVersion,
        ulong? LogicalLength,
        RecordReadOutcome Outcome,
        string? Detail)
    {
        public static FramedRecord Refused(RecordReadOutcome outcome, string detail) =>
            new(null, null, 0, null, outcome, detail);
    }

    /// <summary>
    /// Reads, authenticates, decompresses, and content-verifies one record —
    /// the 04 §6 sequence in order, step 7 included.
    /// </summary>
    public ValueTask<RecordReadResult> ReadRecordAsync(RecordTableEntry entry, CancellationToken cancellationToken) =>
        ReadRecordAsync(entry, held: null, cancellationToken);

    /// <summary>
    /// The same read, served from a <see cref="BlobRun"/> the caller already
    /// fetched when that run covers the record: a caller holding the footer
    /// that reads several records lying together in one read (ADR-0210). A
    /// run that does not cover it falls through to a read of its own.
    /// </summary>
    public ValueTask<RecordReadResult> ReadRecordAsync(
        RecordTableEntry entry, BlobRun? held, CancellationToken cancellationToken) =>
        ReadRecordCoreAsync(
            () => ReadFramedAsync(entry, held, cancellationToken), cancellationToken);

    /// <summary>
    /// How many padded records this reader took out of their raw frames
    /// without the decoder: those whose content did not compress, framed as
    /// specification 10 §4.2 frames it (ADR-0224 Amendment 1).
    /// </summary>
    public long RawFramesCopied => Interlocked.Read(ref _rawFramesCopied);

    /// <summary>
    /// The whole length of <paramref name="entry"/>'s record in this blob:
    /// header, prefix, ciphertext and tag, which is what a read of it
    /// fetches.
    /// </summary>
    public long RecordLength(RecordTableEntry entry) =>
        RecordHeader.Length + _recordPrefixLength + (long)entry.StoredLength + RecordCipher.TagLength;

    /// <summary>
    /// Reads one record from a <see cref="RecordSpan"/> — a caller that knows
    /// where the record is and holds no footer, which is what makes a read
    /// possible after <see cref="OpenFramingAsync"/> (NFR-PERF-009).
    /// </summary>
    /// <remarks>
    /// Identical to the footer's overload from the cipher onwards: the same
    /// nonce and AAD construction, the same decompression, and the same
    /// 04 §6 step 7 content verification. What differs is only which of the
    /// header's fields were cross-checked before it, and
    /// <see cref="RecordSpan"/> says why the remainder is safe.
    /// </remarks>
    public ValueTask<RecordReadResult> ReadRecordAsync(RecordSpan span, CancellationToken cancellationToken) =>
        ReadRecordAsync(span, held: null, cancellationToken);

    /// <summary>
    /// The same read, served from a <see cref="BlobRun"/> the caller already
    /// fetched when that run covers the record — the coalescing half of
    /// NFR-PERF-009. A run that does not cover it falls through to a read of
    /// its own, so a prefetch is an optimisation that cannot fail a read.
    /// </summary>
    public ValueTask<RecordReadResult> ReadRecordAsync(
        RecordSpan span, BlobRun? held, CancellationToken cancellationToken) =>
        ReadRecordCoreAsync(
            () => ReadFramedAsync(span, logicalLengthGuard: 0, held, cancellationToken), cancellationToken);

    private async ValueTask<RecordReadResult> ReadRecordCoreAsync(
        Func<ValueTask<FramedRecord>> read, CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        if (_recordKey is null && _classKey is null && _opener is null)
        {
            return RecordReadResult.Failure(RecordReadOutcome.ContentSealed, Strings.BlobReader_ContentKeySealed);
        }

        var framed = await read().ConfigureAwait(false);
        if (framed.Bytes is not { } recordBytes)
        {
            return RecordReadResult.Failure(framed.Outcome, framed.Detail!);
        }

        var header = framed.Header!.Value;

        Span<byte> nonce = stackalloc byte[RecordNonce.AesGcmLength];
        Span<byte> aad = stackalloc byte[RecordAad.Length];
        Span<byte> derived = stackalloc byte[RecordKeyDeriver.RecordKeyLength];
        scoped ReadOnlySpan<byte> aadForRecord;
        scoped ReadOnlySpan<byte> keyForRecord;

        if (_recordPrefixLength == 0)
        {
            RecordNonce.Write(header.Ordinal, nonce);
            RecordAad.Write(
                _repositoryId, framed.ContainerVersion, header.ObjectType, header.ObjectId, header.Ordinal, aad);
            aadForRecord = aad;
            keyForRecord = _recordKey!;
        }
        else
        {
            // Format 3: the nonce travels in the prefix and the key is the
            // object's, so neither depends on where the record now sits —
            // which is why these same bytes read identically after being
            // copied into another blob (04 §3, 05 §2.2).
            recordBytes.Span.Slice(RecordHeader.Length + RecordFraming.NonceOffset, RecordNonce.AesGcmLength)
                .CopyTo(nonce);
            var containerVersion = framed.ContainerVersion;

            if (_classKey is not null)
            {
                RecordKeyDeriver.Derive(_classKey, header.ObjectType, header.ObjectId, derived);
            }
            else
            {
                var share = recordBytes.Span.Slice(
                    RecordHeader.Length + RecordFraming.SealedKeyOffset, SealedRecordKey.SealedLength);
                byte[] shareKey;
                try
                {
                    // Read before its envelope, a header that states no
                    // length is stamp 9's or stamp 12's, and the share's
                    // construction says which (ADR-0235). The associated
                    // data below names the stamp the share opened as, so
                    // the record's tag checks the answer.
                    shareKey = _stampFromHeader && FormatVersions.HasUnstatedRecordLengths(containerVersion)
                        ? _opener!.OpenRecordKeyOfStampNineOrLater(share, header.ObjectId, out containerVersion)
                        : _opener!.OpenRecordKey(share, header.ObjectId, containerVersion);
                }
                catch (Exception refusal) when (refusal is SealedContentException or ArgumentException)
                {
                    // Contained to the record, not the blob: a share
                    // transplanted onto another object's record refuses here
                    // while every other record in the blob still reads. The
                    // per-blob equivalent has to fail the open, because there
                    // the one share is the whole plane.
                    return RecordReadResult.Failure(
                        RecordReadOutcome.AuthenticationFailed, Strings.BlobReader_RecordShareDoesNotOpen);
                }

                shareKey.CopyTo(derived);
                CryptographicOperations.ZeroMemory(shareKey);
            }

            RecordAad.WriteRelocatable(
                _repositoryId, containerVersion, header.ObjectType, header.ObjectId,
                aad[..RecordAad.RelocatableLength]);
            aadForRecord = aad[..RecordAad.RelocatableLength];
            keyForRecord = derived;
        }

        // A payload stored as it is opens into the plaintext the read returns.
        // One a decoder or a copy reads from is opened into a rented buffer,
        // which held what was decrypted, so it is cleared before it goes back
        // to a pool other readers rent from, whatever the read says.
        var storedLength = (int)header.StoredLength;
        var decoded = header.CompressionProfile == CompressionProfile.ZstdV1 ||
            header.CompressionProfile == CompressionProfile.ZstdPadmeV1;
        var pool = OpenedPayloads;
        var opening = decoded ? pool.Rent(storedLength) : new byte[storedLength];
        try
        {
            var payload = opening.AsSpan(0, storedLength);
            var opened = RecordCipher.TryOpen(
                keyForRecord,
                nonce,
                aadForRecord,
                recordBytes.Span.Slice(RecordHeader.Length + _recordPrefixLength, (int)header.StoredLength),
                recordBytes.Span.Slice(
                    RecordHeader.Length + _recordPrefixLength + (int)header.StoredLength, RecordCipher.TagLength),
                payload);

            CryptographicOperations.ZeroMemory(derived);

            if (!opened)
            {
                return RecordReadResult.Failure(
                    RecordReadOutcome.AuthenticationFailed,
                    Strings.FormatBlobReader_NotAuthenticated(header.ObjectId, Envelope.BlobId));
            }

            // The length the plaintext must have: the footer's, or the header's
            // where it states one, or — for a format-9 record read by its span —
            // the one its opened payload states. Bounded before anything is
            // allocated for it whichever said it, because a header's length is
            // not in the associated data and a frame's is the writer's word.
            var logicalLength = framed.LogicalLength
                ?? RecordFraming.PlaintextLengthOf(header.CompressionProfile, payload);
            if (logicalLength is not { } expected)
            {
                return RecordReadResult.Failure(
                    RecordReadOutcome.FormatViolation,
                    Strings.FormatBlobReader_NoLengthStated(header.ObjectId));
            }

            if (expected is 0 or > FormatLimits.MaxRecordStoredLength)
            {
                return RecordReadResult.Failure(
                    RecordReadOutcome.FormatViolation,
                    Strings.FormatBlobReader_LengthOutsideRecordBound(header.ObjectId, expected.ToString(CultureInfo.InvariantCulture)));
            }

            // A padded record's frame follows its padding, which is held to what a
            // conforming writer puts there before anything is decompressed (10
            // §4.2). Its length was taken from that frame above when the footer
            // did not state one.
            var frameOffset = 0;
            if (header.CompressionProfile == CompressionProfile.ZstdPadmeV1 &&
                !RecordPadding.TryFindFrame(payload, out frameOffset, out var paddingRefusal))
            {
                return RecordReadResult.Failure(
                    RecordReadOutcome.FormatViolation, Strings.FormatBlobReader_PaddingRefused(header.ObjectId, paddingRefusal));
            }

            byte[] plaintext;
            if (header.CompressionProfile == CompressionProfile.ZstdV1 ||
                header.CompressionProfile == CompressionProfile.ZstdPadmeV1)
            {
                plaintext = new byte[expected];

                // A padded record whose content did not compress is one raw frame
                // of the shape 10 §4.2 gives, and its content is copied out here,
                // outside the decoder's lock: the copy reads the opened payload
                // and writes the plaintext, both this read's own. Any other frame
                // is the decoder's to read or refuse, as it always was.
                if (header.CompressionProfile == CompressionProfile.ZstdPadmeV1 &&
                    RecordPadding.TryCopyRawFrame(payload[frameOffset..], plaintext))
                {
                    Interlocked.Increment(ref _rawFramesCopied);
                }
                else
                {
                    try
                    {
                        // The one piece of shared mutable state in a record read.
                        // Concurrent calls on one native decoder do not fail
                        // loudly — they produce plausible garbage, which then
                        // fails step 7 below and reads as corruption in the
                        // repository rather than as a bug here. Held only across
                        // the decompress: the range read above, the copy of a raw
                        // frame and the hash below stay outside it. A copy that
                        // declined may have written part of the plaintext; the
                        // decoder writes all of it or refuses the record.
                        lock (_decompressorGate)
                        {
                            _decompressor.Decompress(payload[frameOffset..], plaintext);
                        }
                    }
                    catch (CompressionFormatException exception)
                    {
                        return RecordReadResult.Failure(RecordReadOutcome.FormatViolation, exception.Message);
                    }
                }
            }
            else if (expected != (ulong)storedLength)
            {
                return RecordReadResult.Failure(
                    RecordReadOutcome.FormatViolation,
                    Strings.FormatBlobReader_UncompressedLengthDiffers(header.ObjectId, storedLength.ToString(CultureInfo.InvariantCulture), expected.ToString(CultureInfo.InvariantCulture)));
            }
            else
            {
                plaintext = opening;
            }

            // 04 §6 step 7: verify the plaintext hashes to the content identifier
            // the object identifier implies. Not redundant with the tag — this is
            // what catches an honest-writer bug or a poisoned reused segment.
            var impliedObjectId = _objectIdDeriver.Derive(header.ObjectType, ContentHasher.Hash(plaintext));
            if (impliedObjectId != header.ObjectId)
            {
                return RecordReadResult.Failure(
                    RecordReadOutcome.ContentMismatch,
                    Strings.FormatBlobReader_ContentNotIdentifier(header.ObjectId));
            }

            return RecordReadResult.Success(plaintext);
        }
        finally
        {
            if (decoded)
            {
                CryptographicOperations.ZeroMemory(opening.AsSpan(0, storedLength));
                pool.Return(opening);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_blobKey);
        if (_recordKey is not null && !ReferenceEquals(_recordKey, _blobKey))
        {
            CryptographicOperations.ZeroMemory(_recordKey);
        }

        if (_classKey is not null)
        {
            CryptographicOperations.ZeroMemory(_classKey);
        }

        _decompressor.Dispose();
    }

    /// <summary>
    /// One ranged read, filled or refused — the whole of what this reader
    /// asks of a store. Public so a caller that coalesces several records
    /// into one read (NFR-PERF-009) fetches its run the same way, with the
    /// same short-read refusal rather than a second fill loop of its own.
    /// </summary>
    public static async ValueTask<byte[]> ReadRangeAsync(
        IObjectStore store,
        ObjectKey key,
        long offset,
        long length,
        CancellationToken cancellationToken)
    {
        using var result = await store.OpenReadAsync(key, new ObjectRange(offset, length), cancellationToken).ConfigureAwait(false);

        if (result.Outcome != OpenReadOutcome.Found)
        {
            throw new BlobFormatException(Strings.FormatBlobReader_RangeBlobObjectCouldNot(offset, offset + length, key, result.Outcome));
        }

        var buffer = new byte[length];
        var filled = 0;

        while (filled < buffer.Length)
        {
            var read = await result.Content!.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);

            if (read == 0)
            {
                throw new BlobFormatException(Strings.FormatBlobReader_RangeReadEndedBytesEarly(key, buffer.Length - filled));
            }

            filled += read;
        }

        return buffer;
    }
}
