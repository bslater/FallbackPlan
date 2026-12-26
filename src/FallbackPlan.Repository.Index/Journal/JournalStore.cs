using Bodu;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Repository.Index.Resources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Repository.Index.Journal;

/// <summary>
/// Publishes journal records (specification 08 §1–§2): signed keys 1–5,
/// sealed under FBPKSREC with the record's sequence as the counter, stored
/// at <c>/journal/&lt;writer-id&gt;/&lt;sequence&gt;</c>. The put is awaited
/// and its outcome checked before the caller proceeds — durability first is
/// the whole mechanism (08 §3.1).
/// </summary>
public sealed class JournalPublisher : IDisposable
{
    private readonly IObjectStore _store;
    private readonly RepositoryId _repositoryId;
    private readonly WriterId _writerId;
    private readonly RepositoryWriteCredential _credential;
    private readonly WriterSequence _sequence;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly ILogger _log;

    /// <summary>Creates a publisher for one writer.</summary>
    public JournalPublisher(
        IObjectStore store,
        RepositoryId repositoryId,
        WriterId writerId,
        RepositoryWriteCredential credential,
        WriterSequence sequence,
        ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(credential);
        ThrowHelper.ThrowIfNull(sequence);

        _log = logger ?? NullLogger.Instance;
        _store = store;
        _repositoryId = repositoryId;
        _writerId = writerId;
        _credential = credential;
        _sequence = sequence;
        _objectIdDeriver = new ObjectIdDeriver(credential.ContentIdKey.ToArray());
    }

    /// <summary>
    /// Publishes one record, allocating the next sequence from the shared
    /// space. Returns the sequence once the object is durable.
    /// </summary>
    public async ValueTask<ulong> PublishAsync(
        JournalRecordKind kind,
        JournalPayload payload,
        ulong issuedAtMs,
        uint signingGeneration,
        CancellationToken cancellationToken)
    {
        var sequence = _sequence.AllocateNext();
        var record = new JournalRecord(kind, _writerId, sequence, issuedAtMs, payload);

        byte[] stored;
        using (var signer = RepositorySigner.Create(_credential, new KeyGeneration(signingGeneration)))
        {
            stored = JournalRecordCodec.Encode(record, signer.Sign(JournalRecordCodec.EncodeForSigning(record)));
        }

        var keyGeneration = new KeyGeneration(signingGeneration);
        var objectId = _objectIdDeriver.Derive(ObjectType.JournalRecord, ContentHasher.Hash(stored));
        var metadataKey = _credential.DeriveMetadataKey(keyGeneration);

        byte[] sealedObject;
        try
        {
            sealedObject = StandaloneRecordCipher.Seal(
                _repositoryId, metadataKey, keyGeneration, _writerId, sequence,
                ObjectType.JournalRecord, objectId, stored);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(metadataKey);
        }

        var put = await _store.PutAsync(
            MetadataStoreKeys.Journal(_writerId, sequence),
            _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
            PutConditions.IfNotExists,
            cancellationToken).ConfigureAwait(false);

        if (put.Outcome == PutOutcome.PreconditionFailed)
        {
            throw new IOException(Strings.FormatJournalPublisher_StoreRefusedJournalRecordWith(sequence));
        }

        // This sequence number was freshly allocated, so an existing object
        // under its journal key means the sequence state regressed and the
        // store holds another run's record there (08 §2). Only a
        // byte-identical re-put — a provider retry of this same record — may
        // be treated as success (01 §4); anything else must refuse before
        // the publication builds on an intent that was never written.
        if (put.Outcome == PutOutcome.AlreadyExists &&
            !await StoredBytesMatchAsync(sealedObject, sequence, cancellationToken).ConfigureAwait(false))
        {
            // The T-18 alarm, and the reason it is Critical rather than an
            // exception message alone: the throw reaches the caller, but the
            // record reaches whoever reads the log afterwards, which is who
            // needs to know a device key may be in two places.
            Log.SequenceAnomaly(_log, _writerId, sequence);
            throw new IOException(Strings.FormatJournalStore_StoreHeldDifferentRecordAtSequence(sequence));
        }

        _sequence.MarkAccounted(sequence);
        return sequence;
    }

    private async ValueTask<bool> StoredBytesMatchAsync(
        byte[] sealedObject,
        ulong sequence,
        CancellationToken cancellationToken)
    {
        using var read = await _store.OpenReadAsync(
            MetadataStoreKeys.Journal(_writerId, sequence), range: null, cancellationToken).ConfigureAwait(false);

        if (read.Outcome != OpenReadOutcome.Found)
        {
            return false;
        }

        using var stored = new MemoryStream();
        await read.Content!.CopyToAsync(stored, cancellationToken).ConfigureAwait(false);

        return stored.TryGetBuffer(out var buffer)
            && buffer.AsSpan().SequenceEqual(sealedObject);
    }

    /// <inheritdoc />
    public void Dispose() => _objectIdDeriver.Dispose();
}

/// <summary>
/// Reads the journal (specification 08 §8): every record under
/// <c>/journal/</c>, decrypted, signature-verified by generation descent,
/// content-verified per 04 §6 step 7 — and every record that cannot be
/// parsed counted, because a collector MUST treat an unparseable intent as
/// live.
/// </summary>
public sealed class JournalReader : IDisposable
{
    private readonly IObjectStore _store;
    private readonly RepositoryId _repositoryId;
    private readonly RepositoryWriteCredential _credential;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly int _recordsInFlight = 8;

    /// <summary>Creates a reader.</summary>
    public JournalReader(IObjectStore store, RepositoryId repositoryId, RepositoryWriteCredential credential)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(credential);

        _store = store;
        _repositoryId = repositoryId;
        _credential = credential;
        _objectIdDeriver = new ObjectIdDeriver(credential.ContentIdKey.ToArray());
    }

    /// <summary>
    /// How many records a read fetches at once (ADR-0241). Each is a round
    /// trip to an object store, and every retention pass, deletion, check and
    /// catalogue rebuild fetches every record. Records are opened one at a
    /// time in the order the store lists them, whatever this is.
    /// </summary>
    public int RecordsInFlight
    {
        get => _recordsInFlight;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _recordsInFlight = value;
        }
    }

    /// <summary>Loads every journal record, counting the unparseable separately.</summary>
    public async ValueTask<(IReadOnlyList<JournalRecord> Records, int Unparseable, IReadOnlyList<DamageFinding> Findings)> LoadAsync(
        uint maxGeneration,
        CancellationToken cancellationToken)
    {
        var records = new List<JournalRecord>();
        var findings = new List<DamageFinding>();
        var unparseable = 0;

        await foreach (var (entry, fetched) in FetchAheadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (fetched is not { } bytes)
            {
                unparseable++;
                continue;
            }

            try
            {
                var record = StandaloneRecordFraming.Parse(bytes);

                if (record.Header.ObjectType != ObjectType.JournalRecord)
                {
                    unparseable++;
                    continue;
                }

                var metadataKey = _credential.DeriveMetadataKey(record.KeyGeneration);
                byte[] plaintext;
                try
                {
                    if (!StandaloneRecordCipher.TryOpen(record, _repositoryId, metadataKey, out plaintext))
                    {
                        unparseable++;
                        findings.Add(new DamageFinding(
                            DamageKind.CorruptRecord,
                            Strings.FormatJournalReader_NotAuthenticated(entry.Key)));
                        continue;
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(metadataKey);
                }

                var implied = _objectIdDeriver.Derive(ObjectType.JournalRecord, ContentHasher.Hash(plaintext));
                if (implied != record.Header.ObjectId)
                {
                    unparseable++;
                    findings.Add(new DamageFinding(
                        DamageKind.CorruptRecord,
                        Strings.FormatJournalReader_ContentNotIdentifier(entry.Key)));
                    continue;
                }

                var decoded = JournalRecordCodec.Decode(plaintext);

                if (JournalRecordCodec.VerifyByDescent(
                    decoded.SignedBytes.Span, decoded.Signature.Span, _credential, maxGeneration) is null)
                {
                    unparseable++;
                    findings.Add(new DamageFinding(
                        DamageKind.SecurityFinding,
                        Strings.FormatJournalReader_SignatureFailed(entry.Key, maxGeneration.ToString(CultureInfo.InvariantCulture))));
                    continue;
                }

                records.Add(decoded.Record);
            }
            catch (FormatException exception)
            {
                // 08 §8: an unparseable intent means the collector is older
                // than the writer, or the record is damaged — both call for
                // the conservative reading.
                unparseable++;
                findings.Add(new DamageFinding(
                    DamageKind.CorruptRecord,
                    Strings.FormatJournalReader_Unparsed(entry.Key, exception.Message)));
            }
        }

        return (records, unparseable, findings);
    }

    /// <inheritdoc />
    public void Dispose() => _objectIdDeriver.Dispose();

    /// <summary>
    /// Each listed record's bytes, in listing order, with up to
    /// <see cref="RecordsInFlight"/> being fetched at once; null where the
    /// store no longer holds the record. A consumer that stops early leaves
    /// those it had not taken fetched and dropped.
    /// </summary>
    private async IAsyncEnumerable<(ObjectEntry Entry, byte[]? Bytes)> FetchAheadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var ahead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Queue<(ObjectEntry Entry, Task<byte[]?> Bytes)>();
        try
        {
            await foreach (var entry in _store.ListAsync(ObjectPrefix.Parse("journal/"), ListOptions.Default, cancellationToken)
                .ConfigureAwait(false))
            {
                pending.Enqueue((entry, FetchAsync(entry.Key, ahead.Token)));
                if (pending.Count == RecordsInFlight)
                {
                    var (next, bytes) = pending.Dequeue();
                    yield return (next, await bytes.ConfigureAwait(false));
                }
            }

            while (pending.Count > 0)
            {
                var (next, bytes) = pending.Dequeue();
                yield return (next, await bytes.ConfigureAwait(false));
            }
        }
        finally
        {
            await ahead.CancelAsync().ConfigureAwait(false);
            await ((Task)Task.WhenAll(pending.Select(fetch => fetch.Bytes)))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task<byte[]?> FetchAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        using var read = await _store.OpenReadAsync(key, range: null, cancellationToken).ConfigureAwait(false);
        if (read.Outcome != OpenReadOutcome.Found)
        {
            return null;
        }

        using var memory = new MemoryStream();
        await read.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }
}
