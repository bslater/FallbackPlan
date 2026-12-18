using System.Security.Cryptography;
using Bodu;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Protocol;
using FallbackPlan.Replication;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Agent;

/// <summary>
/// The source half of replication (specification peer-protocol 03): over an open
/// peer session, offer a repository, learn what the destination already holds,
/// and stream the objects it lacks. It reads raw objects and never decrypts one
/// — replication forwards ciphertext (03 §8).
/// </summary>
internal static class ReplicationInitiator
{
    /// <summary>The repository format capability this build speaks (03 §3.1).</summary>
    public const uint FormatCapability = 1;

    /// <summary>Pushes every object the destination lacks, and returns how many it committed.</summary>
    /// <param name="source">The raw object store to read from.</param>
    /// <param name="repositoryId">The repository the objects belong to (16 bytes).</param>
    /// <param name="stream">The open session stream.</param>
    /// <param name="cancellationToken">Cancels the push.</param>
    /// <returns>The count the destination acknowledged committing.</returns>
    public static async Task<long> PushAllAsync(
        IObjectStore source, ReadOnlyMemory<byte> repositoryId, Stream stream, CancellationToken cancellationToken)
    {
        var outcome = await PushAndConvergeAsync(source, repositoryId, stream, keeps: null, cancellationToken)
            .ConfigureAwait(false);
        return outcome.Committed;
    }

    /// <summary>What one push-and-converge session moved and removed.</summary>
    /// <param name="Committed">Objects the spoke acknowledged committing.</param>
    /// <param name="Deleted">Objects the spoke acknowledged deleting under the retention instruction.</param>
    /// <param name="HeldAtStart">
    /// How many keys the spoke declared holding before the push — its own
    /// account of itself, and the only evidence a source gets that a
    /// destination has quietly lost what it was given. A spoke that answers
    /// zero here after a recorded success has been emptied.
    /// </param>
    /// <param name="Headroom">
    /// Bytes the spoke could still accept under its quota when the inventory
    /// was taken, or null when no quota bounds it — or when the spoke speaks
    /// a build that does not say. Null therefore means "not told", never "no
    /// room": the two must not be spelled the same.
    /// </param>
    /// <param name="BytesSent">
    /// Object bytes this push put on the wire. The count a resumed transfer
    /// exists to reduce, and the only number that can tell "the object crossed
    /// again" from "its tail crossed" — the object counts cannot, because both
    /// commit exactly one object ([ADR-0057](../../docs/adr/0057-resumable-object-transfer.md)).
    /// </param>
    /// <param name="ResumedObjects">How many objects began at a non-zero offset.</param>
    /// <param name="HeldKeys">
    /// The keys the spoke declared holding, when the caller asked for them —
    /// the same account <paramref name="HeldAtStart"/> counts, kept rather
    /// than discarded so a verifier can draw a sample from it — less those
    /// this push instructed it to drop.
    /// </param>
    /// <remarks>
    /// Sampling from the spoke's own declaration sounds like letting the
    /// examined party choose the questions, and is not: a key it omits to
    /// avoid being asked about is a key this same session re-ships, because
    /// the declaration is also the push's diff. Hiding a loss repairs it.
    /// </remarks>
    /// <param name="ConvergenceWithheld">
    /// Whether a keep filter was given and then set aside on the inventory's
    /// evidence (<see cref="PushAndConvergeAsync"/>'s <c>onInventory</c>): the
    /// push went whole and no instruction was sent.
    /// </param>
    /// <param name="Instructed">Whether a retention instruction was sent this session at all.</param>
    /// <param name="Receipt">
    /// The destination's deletion receipt, verified
    /// ([ADR-0063](../../docs/adr/0063-deletion-receipts.md)); null when none
    /// arrived or the one that did was rejected.
    /// </param>
    /// <param name="ReceiptProblem">
    /// Why the receipt that arrived was rejected, or null. A destination that
    /// sends none is older, not wrong: no receipt is a fact and not a fault,
    /// and this is null then too.
    /// </param>
    /// <param name="OwedBytes">
    /// The bytes the destination is owed by this source's policy — every
    /// replicable object the keep filter admits, held already or sent now.
    /// What a verified <paramref name="ReplicationReceipt"/> lets the ledger
    /// count the destination as holding in full.
    /// </param>
    /// <param name="WithheldBytes">
    /// Of <paramref name="OwedBytes"/>, the bytes of the records this push
    /// held back (ADR-0198 Amendment 3): owed, and not sent, so a verified
    /// receipt does not stand for them.
    /// </param>
    /// <param name="ReplicationReceipt">
    /// The destination's statement of what this push created and what it
    /// holds now, when one arrived and passed every check
    /// ([ADR-0064](../../docs/adr/0064-replication-receipts.md)); null when
    /// none arrived or it was rejected.
    /// </param>
    /// <param name="ReplicationReceiptProblem">
    /// Why the replication receipt that arrived was rejected, or null — as
    /// for <paramref name="ReceiptProblem"/>, none is a fact and not a fault.
    /// </param>
    /// <param name="ObservedClock">
    /// How far the destination's clock stood from this one's, read from the
    /// verified receipt's <c>issued_at</c> against this clock either side of
    /// the exchange (NFR-TIME-002); null with no verified receipt.
    /// </param>
    /// <param name="SentKeys">
    /// The keys this push sent, each of which the destination acknowledged
    /// committing: beside <paramref name="HeldKeys"/>, what it holds once the
    /// push ends.
    /// </param>
    public sealed record PushOutcome(
        long Committed,
        long Deleted,
        long HeldAtStart,
        ulong? Headroom = null,
        long BytesSent = 0,
        long ResumedObjects = 0,
        IReadOnlyCollection<string>? HeldKeys = null,
        bool ConvergenceWithheld = false,
        bool Instructed = false,
        VerifiedReceipt? Receipt = null,
        string? ReceiptProblem = null,
        long OwedBytes = 0,
        VerifiedReplicationReceipt? ReplicationReceipt = null,
        string? ReplicationReceiptProblem = null,
        ClockObservation? ObservedClock = null,
        long WithheldBytes = 0,
        IReadOnlyCollection<string>? SentKeys = null);

    /// <summary>This machine's clock, for bracketing an exchange a peer stamps.</summary>
    internal static ulong UnixMillisecondsNow() => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>
    /// What a commander holds a deletion receipt against
    /// ([ADR-0063](../../docs/adr/0063-deletion-receipts.md)): the peer this
    /// session was opened to, the session itself, and this device's own key.
    /// </summary>
    /// <param name="Peer">The destination's pinned identity — the only signer a receipt may have.</param>
    /// <param name="SessionId">
    /// This session's identifier (02 §3.5), whatever the negotiated features:
    /// a receipt for another session is a recording, however well it verifies.
    /// </param>
    /// <param name="CommanderPublicKey">This device's public key, which the receipt must be addressed to.</param>
    public sealed record ReceiptExpectation(
        PeerIdentity Peer, ReadOnlyMemory<byte> SessionId, ReadOnlyMemory<byte> CommanderPublicKey);

    /// <summary>A deletion receipt that passed every check, with what is needed to file it.</summary>
    /// <param name="Receipt">The statement.</param>
    /// <param name="SignedBytes">Its exact signed encoding — the artefact; the statement is a reading of it.</param>
    /// <param name="Signature">The destination's signature over <paramref name="SignedBytes"/>.</param>
    /// <param name="Signer">The destination that signed it.</param>
    public sealed record VerifiedReceipt(
        DeletionReceipt Receipt, ReadOnlyMemory<byte> SignedBytes, ReadOnlyMemory<byte> Signature, PeerIdentity Signer);

    /// <summary>A replication receipt that passed every check, with what is needed to file it.</summary>
    /// <param name="Receipt">The statement.</param>
    /// <param name="SignedBytes">Its exact signed encoding — the artefact; the statement is a reading of it.</param>
    /// <param name="Signature">The destination's signature over <paramref name="SignedBytes"/>.</param>
    /// <param name="Signer">The destination that signed it.</param>
    public sealed record VerifiedReplicationReceipt(
        ReplicationReceipt Receipt, ReadOnlyMemory<byte> SignedBytes, ReadOnlyMemory<byte> Signature, PeerIdentity Signer);

    /// <summary>The prefix of snapshot records, which a push sends after everything else.</summary>
    private const string RecordPrefix = "snapshots/";

    /// <summary>
    /// Pushes the objects the destination lacks and the policy keeps, then —
    /// when a keep filter is given — instructs the spoke to drop what its
    /// policy no longer keeps (peer-protocol 06). The drop-list is computed
    /// from the spoke's own inventory, so an instruction can only name keys
    /// the spoke itself declared, and it is ordered snapshots-first so an
    /// interruption leaves the replica lagging-but-valid.
    /// </summary>
    /// <param name="source">The store the push reads (ADR-0198).</param>
    /// <param name="repositoryId">The repository the objects belong to (16 bytes).</param>
    /// <param name="stream">The open session stream.</param>
    /// <param name="keeps">The destination's keep filter, or null to push whole and instruct nothing.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <param name="reclaimPublicKey">
    /// The repository's reclaim public key
    /// ([ADR-0055](../../docs/adr/0055-reclaim-authority.md) §5), published on
    /// the offer so the destination can record it at first attribution; empty
    /// when this source has none. Public by nature and authorising nothing —
    /// what it buys is a keyless destination that can tell a real deletion
    /// instruction from a forged one.
    /// </param>
    /// <param name="claimPublicKey">
    /// The installation's claim public key
    /// ([ADR-0053](../../docs/adr/0053-peer-claim-and-configuration-recovery.md) §1),
    /// published on the same offer and recorded by the same attribution;
    /// empty when this source has none. What a machine rebuilt after total
    /// loss proves the replica is its own with — so it has to be published
    /// now, while there is still somebody to publish it.
    /// </param>
    /// <param name="signer">
    /// Signs each retention page's canonical bytes under the repository's
    /// reclaim key (ADR-0055 §5), or null when this commander holds none —
    /// a write-only set without a grant, or a build that publishes no key.
    /// </param>
    /// <param name="sessionBinding">
    /// This session's identifier (02 §3.5), covered by each retention
    /// signature so that a recording of the exchange cannot be replayed into a
    /// later one. Empty signs the older unbound encoding, which is what a
    /// spoke too old to verify the bound one expects — the caller decides from
    /// the negotiated features, because that is a question about what the
    /// other side can understand.
    /// </param>
    /// <param name="resumeNegotiated">
    /// Whether the session's features admit a transfer beginning part-way
    /// through an object (03 §5; [ADR-0057](../../docs/adr/0057-resumable-object-transfer.md)).
    /// Without it the destination declares nothing and every object starts at
    /// zero, which is what every build before this one did.
    /// </param>
    /// <param name="logger">Where a resumed — or refused — prefix is reported.</param>
    /// <param name="onInventory">
    /// Sees the destination's complete inventory once, after it is read and
    /// before anything is pushed, and answers whether the keep filter may
    /// still be applied. The inventory names every journal key the
    /// destination holds, so this is where a source learns that the
    /// destination attests history the source's own state has never heard
    /// of ([ADR-0062](../../docs/adr/0062-the-destination-is-the-rollback-witness.md)
    /// Amendment 1) — and a keep filter computed from that state would then
    /// condemn the very history the destination is keeping safe. False sets
    /// the filter aside for the whole session: the push goes whole and no
    /// instruction is sent.
    /// </param>
    /// <param name="expectReceipt">
    /// What to hold the destination's receipts against — the replication
    /// receipt on every push
    /// ([ADR-0064](../../docs/adr/0064-replication-receipts.md)) and the
    /// deletion receipt on an instruction
    /// ([ADR-0063](../../docs/adr/0063-deletion-receipts.md)) — or null when
    /// this caller cannot check one: a receipt then goes unverified and is
    /// reported as such rather than believed.
    /// </param>
    /// <param name="pushOnly">
    /// The filter narrows the push and no drop is instructed: for a pass that
    /// holds no authority to delete and must still not send what a person has
    /// asked to delete (FR-GC-013).
    /// </param>
    /// <param name="delivered">
    /// Told each key once it has been sent whole, so a caller can count a
    /// backup's files as their content reaches the destination. Sent is not
    /// yet acknowledged: the acknowledgement covers the whole push.
    /// </param>
    /// <param name="retire">
    /// Delta keys the caller judged retirable at this destination from the
    /// destination's own copies (ADR-0098 Amendment 1), named in the drop
    /// half beside what the keep filter drops. Named only under a signer and
    /// never in a session whose inventory <paramref name="onInventory"/>
    /// answered false, whether or not a filter was given, and only those the
    /// destination declared holding.
    /// </param>
    /// <param name="withholds">
    /// Asked of each snapshot record the destination lacks; a record it names
    /// is not sent (ADR-0198 Amendment 3). The source lists in ordinal key
    /// order, so every blob has been offered before the first record is asked
    /// about.
    /// </param>
    /// <param name="vouches">
    /// Answers for a blob key the source does not list: true where the
    /// caller's own record places something in that blob, so the keep filter
    /// may drop it beside what the source lists (ADR-0232 Amendment 6).
    /// Asked only of a blob key the destination declared; null vouches for
    /// nothing, and only what the source lists is dropped (ADR-0034 §6).
    /// </param>
    /// <returns>What moved and what went.</returns>
    public static async Task<PushOutcome> PushAndConvergeAsync(
        IObjectStore source, ReadOnlyMemory<byte> repositoryId, Stream stream,
        Func<string, bool>? keeps, CancellationToken cancellationToken,
        ReadOnlyMemory<byte> reclaimPublicKey = default,
        Func<byte[], byte[]>? signer = null,
        bool resumeNegotiated = false,
        ILogger? logger = null,
        ReadOnlyMemory<byte> sessionBinding = default,
        ReadOnlyMemory<byte> claimPublicKey = default,
        Func<IReadOnlyCollection<string>, bool>? onInventory = null,
        ReceiptExpectation? expectReceipt = null,
        bool pushOnly = false,
        Action<string>? delivered = null,
        IReadOnlyCollection<string>? retire = null,
        Func<string, bool>? withholds = null,
        Func<string, bool>? vouches = null)
    {
        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(stream);

        var log = logger ?? NullLogger.Instance;

        try
        {
            await PeerFrame.WriteAsync(
                stream,
                new ReplicationOffer(
                    repositoryId, FormatCapability, "all", reclaimPublicKey, claimPublicKey),
                cancellationToken)
                .ConfigureAwait(false);

            var (held, headroom) = await ReadInventoryAsync(stream, cancellationToken).ConfigureAwait(false);

            // Asked before the listing loop, because the filter gates the
            // push as well as the drop half: a keep-set left on the push
            // would still skip objects the destination is owed.
            var rolledBack = onInventory is not null && !onInventory(held);
            var convergenceWithheld = false;
            if (rolledBack && keeps is not null)
            {
                keeps = null;
                convergenceWithheld = true;
            }

            // What the destination part holds, when both sides agreed a cut
            // object may be finished rather than started again (ADR-0057). A
            // claim, not an instruction: each one is checked against this
            // source's own bytes before anything is skipped.
            var partials = resumeNegotiated
                ? await ReadPartialsAsync(stream, cancellationToken).ConfigureAwait(false)
                : [];

            // What went is kept by key, because the receipt the destination
            // answers with lists what it committed and every key it lists
            // must be one this commander sent (ADR-0064); what is owed is
            // summed in bytes, held or sent alike, because that is the figure
            // a verified receipt lets the ledger count the destination
            // complete against.
            var sentKeys = new HashSet<string>(StringComparer.Ordinal);
            var owedBytes = 0L;
            var bytesSent = 0L;
            var resumed = 0L;
            var withheldBytes = 0L;

            // Records go last, as a copy sends them: a record's presence is what
            // says the backup is there (ADR-0011), and where a record sorts
            // among the keys it names is not what puts it after them.
            var records = new List<ObjectEntry>();
            await foreach (var entry in source.ListAsync(ObjectPrefix.All, ListOptions.Default, cancellationToken)
                .ConfigureAwait(false))
            {
                var key = entry.Key.Value;
                if (IsStagingOnly(key) || (keeps is not null && !keeps(key)))
                {
                    continue;
                }

                if (key.StartsWith(RecordPrefix, StringComparison.Ordinal))
                {
                    records.Add(entry);
                    continue;
                }

                await OfferAsync(entry).ConfigureAwait(false);
            }

            foreach (var record in records)
            {
                // A record the destination would hold without the blobs it
                // names says the backup is there when it is not.
                if (!held.Contains(record.Key.Value) && withholds is not null && withholds(record.Key.Value))
                {
                    owedBytes += record.Length;
                    withheldBytes += record.Length;
                    continue;
                }

                await OfferAsync(record).ConfigureAwait(false);
            }

            async ValueTask OfferAsync(ObjectEntry entry)
            {
                var key = entry.Key.Value;
                owedBytes += entry.Length;
                if (held.Contains(key))
                {
                    return;
                }

                var from = await SendObjectAsync(
                    source, entry, stream, partials, log, cancellationToken).ConfigureAwait(false);
                sentKeys.Add(key);
                bytesSent += entry.Length - (long)from;
                if (from > 0)
                {
                    resumed++;
                }

                delivered?.Invoke(key);
            }

            var sent = (long)sentKeys.Count;

            // This clock either side of the one exchange a peer stamps with
            // its own (03 §3.5): the receipt is issued between the two, so
            // they bracket its issued_at (NFR-TIME-002, ADR-0077).
            var exchangeSent = UnixMillisecondsNow();
            await PeerFrame.WriteAsync(stream, new ReplicationComplete((ulong)sent), cancellationToken)
                .ConfigureAwait(false);

            var ack = await ReplicationWire.ReadAsync(
                stream, PeerMessageType.ReplicationAck, ReplicationAck.Read, cancellationToken).ConfigureAwait(false);
            var exchangeReceived = UnixMillisecondsNow();

            // The two counts must agree. A spoke commits each object whole or
            // refuses (03 §5) — a quota trip throws rather than under-counting
            // — so a spoke that acknowledges fewer than it was sent, without
            // refusing, is either buggy or the stream has desynchronised, and
            // in both cases the objects we believe are there may not be. This
            // is a hard fault, not a soft warning: a warning here would be
            // recorded beside a successful sync and learned to be ignored,
            // while the ledger went on claiming a coverage nobody has.
            if ((long)ack.Count < sent)
            {
                throw new PeerProtocolException(
                    PeerRefusalReason.Malformed,
                    Strings.FormatReplicationInitiator_AcknowledgedFewer(ack.Count, sent));
            }

            // The receipt is held against the push before the exchange goes
            // on to anything else, because every push has one to expect and
            // most pushes end here.
            var (replicationReceipt, replicationReceiptProblem) = expectReceipt is null
                ? (null, ack.Receipt.IsEmpty ? null : NothingToVerifyAgainst)
                : VerifyReplicationReceipt(ack, expectReceipt, repositoryId, sentKeys, held.Count);

            // Only a receipt that verified is a reading: an unverified stamp is
            // anyone's number.
            var observedClock = replicationReceipt is { } verified
                ? ClockObservation.FromExchange(
                    exchangeSent, exchangeReceived, verified.Receipt.IssuedAtUnixMilliseconds)
                : null;

            // A delta is named only where the destination's inventory let the
            // filter stand, or would have let one stand where none was given:
            // a destination attesting history this side's state has never
            // heard of is left holding everything (ADR-0062).
            var retiring = signer is not null && !rolledBack && retire is not null
                ? retire.Where(held.Contains).ToList()
                : [];

            // A push-only filter narrows what is sent and instructs nothing:
            // the pass holds no authority to delete (ADR-0055 §6), and what it
            // leaves out is only what a person has asked to delete (FR-GC-013).
            if ((keeps is null || pushOnly) && retiring.Count == 0)
            {
                return new PushOutcome(
                    (long)ack.Count, 0, held.Count, headroom, bytesSent, resumed, held, convergenceWithheld)
                {
                    OwedBytes = owedBytes,
                    WithheldBytes = withheldBytes,
                    SentKeys = sentKeys,
                    ReplicationReceipt = replicationReceipt,
                    ObservedClock = observedClock,
                    ReplicationReceiptProblem = replicationReceiptProblem,
                };
            }

            // The drop half (06 §2): inventory minus keep-closure, snapshots
            // before anything they reference — and only keys THE SOURCE STILL
            // LISTS. A key the spoke holds that the source does not is an
            // object whose only remaining home may be that spoke;
            // a filter computed from the source cannot vouch for it, and the
            // unknown is kept (ADR-0034 §6). The source is listed afresh HERE,
            // after the push: an hours-long exchange must not condemn on the
            // strength of a stale opening walk (ADR-0029 Amendment 2). A
            // retired delta is the one key named that the source does not list:
            // it was judged from the spoke's own copies, not from the source's. A
            // blob the caller vouches for is named as though the source listed
            // it: a direct-ship set lists no blob its peer alone holds, and
            // its catalogue says which of those it placed what in (ADR-0232
            // Amendment 6).
            var filtering = keeps is not null && !pushOnly;
            var sourceKeys = new HashSet<string>(StringComparer.Ordinal);
            if (filtering)
            {
                await foreach (var entry in source.ListAsync(ObjectPrefix.All, ListOptions.Default, cancellationToken)
                    .ConfigureAwait(false))
                {
                    sourceKeys.Add(entry.Key.Value);
                }
            }

            var drops = held
                .Where(key => filtering
                    && (sourceKeys.Contains(key) || (vouches is not null && IsBlobKey(key) && vouches(key)))
                    && (!keeps!(key) || IsStagingOnly(key)))
                .Concat(retiring)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(DropRank)
                .ThenBy(key => key, StringComparer.Ordinal)
                .ToList();
            if (drops.Count == 0)
            {
                return new PushOutcome((long)ack.Count, 0, held.Count, headroom, bytesSent, resumed, held)
                {
                    OwedBytes = owedBytes,
                    WithheldBytes = withheldBytes,
                    SentKeys = sentKeys,
                    ReplicationReceipt = replicationReceipt,
                    ObservedClock = observedClock,
                    ReplicationReceiptProblem = replicationReceiptProblem,
                };
            }

            // Each page's signed bytes are digested as it goes out, because
            // that is what the destination's receipt commits to (ADR-0063):
            // the same bytes its signature covered, hashed on both sides.
            var pageDigests = new List<byte[]>();
            for (var offset = 0; offset < drops.Count; offset += RetentionOffer.MaximumKeys)
            {
                var page = drops.Skip(offset).Take(RetentionOffer.MaximumKeys).ToList();
                var instruction = new RetentionOffer(
                    repositoryId, page, More: offset + RetentionOffer.MaximumKeys < drops.Count);
                var signedBytes = instruction.EncodeForSigning(sessionBinding.Span);
                pageDigests.Add(SHA256.HashData(signedBytes));

                // Signed under the reclaim key (ADR-0055 §5), so a spoke can
                // tell an instruction authorised by whoever holds that key
                // from one sent by whoever merely holds this session. A
                // commander with no signer makes none, and a spoke that
                // recorded this repository's reclaim key refuses such a page
                // rather than acting on it — whatever the session negotiated,
                // because a check the sender can opt out of is not a check.
                if (signer is not null)
                {
                    instruction = instruction with { Signature = signer(signedBytes) };
                }

                await PeerFrame.WriteAsync(stream, instruction, cancellationToken).ConfigureAwait(false);
            }

            var retentionAck = await ReplicationWire.ReadAsync(
                stream, PeerMessageType.RetentionAck, RetentionAck.Read, cancellationToken).ConfigureAwait(false);
            var (receipt, receiptProblem) = expectReceipt is null
                ? (null, retentionAck.Receipt.IsEmpty ? null : NothingToVerifyAgainst)
                : VerifyReceipt(
                    retentionAck, expectReceipt, repositoryId, pageDigests, drops.ToHashSet(StringComparer.Ordinal));

            // What the spoke was told to let go is no longer one of the keys a
            // read-back may ask it about: it was asked to delete them.
            var dropped = drops.ToHashSet(StringComparer.Ordinal);
            return new PushOutcome(
                (long)ack.Count, (long)retentionAck.Deleted, held.Count, headroom, bytesSent, resumed,
                [.. held.Where(key => !dropped.Contains(key))])
            {
                Instructed = true,
                Receipt = receipt,
                ReceiptProblem = receiptProblem,
                OwedBytes = owedBytes,
                WithheldBytes = withheldBytes,
                SentKeys = sentKeys,
                ReplicationReceipt = replicationReceipt,
                ObservedClock = observedClock,
                ReplicationReceiptProblem = replicationReceiptProblem,
            };
        }
        catch (PeerProtocolException exception)
        {
            if (!exception.ReceivedFromPeer)
            {
                await ReplicationWire.TryRefuseAsync(stream, exception).ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>
    /// Why a receipt that arrived where none was expected is not filed: this
    /// commander had no peer, session or key to hold it against.
    /// </summary>
    internal static string NothingToVerifyAgainst => Strings.ReplicationInitiator_NothingToVerifyAgainst;

    /// <summary>
    /// Holds a deletion receipt against everything this commander knows
    /// ([ADR-0063](../../docs/adr/0063-deletion-receipts.md)). The signature
    /// first — nothing else is worth reading until it is the peer's — then
    /// the session, so a recording of another exchange is refused however
    /// well it verifies; the repository and the addressee; the pages, digest
    /// for digest in order, so the receipt attests the instruction actually
    /// sent; the count, which must be what the acknowledgement said; and the
    /// keys, every one of which must have been instructed. (That the keys
    /// listed do not outnumber the count is the receipt's own shape, held
    /// where it is parsed.) A receipt that fails any one of these is a
    /// different lie and is named as such.
    /// </summary>
    /// <param name="ack">The acknowledgement that carried the receipt.</param>
    /// <param name="expected">The peer, the session and this device's key.</param>
    /// <param name="repositoryId">The repository instructed.</param>
    /// <param name="pageDigests">SHA-256 of each page's signed bytes, in the order sent.</param>
    /// <param name="instructed">Every key the instruction named.</param>
    /// <returns>The verified receipt, or why it was rejected; both null when none arrived.</returns>
    internal static (VerifiedReceipt? Receipt, string? Problem) VerifyReceipt(
        RetentionAck ack, ReceiptExpectation expected, ReadOnlyMemory<byte> repositoryId,
        IReadOnlyList<byte[]> pageDigests, IReadOnlySet<string> instructed)
    {
        ThrowHelper.ThrowIfNull(ack);
        ThrowHelper.ThrowIfNull(expected);
        ThrowHelper.ThrowIfNull(pageDigests);
        ThrowHelper.ThrowIfNull(instructed);

        if (ack.Receipt.IsEmpty)
        {
            return (null, null);
        }

        if (!expected.Peer.Verify(ack.Receipt.Span, ack.Signature.Span))
        {
            return (null, Strings.ReplicationInitiator_NotThePeersSignature);
        }

        var receipt = DeletionReceipt.Parse(ack.Receipt.Span);
        if (!receipt.SessionId.Span.SequenceEqual(expected.SessionId.Span))
        {
            return (null, Strings.ReplicationInitiator_OtherSession);
        }

        if (!receipt.RepositoryId.Span.SequenceEqual(repositoryId.Span))
        {
            return (null, Strings.ReplicationInitiator_OtherRepositoryInstructed);
        }

        if (!receipt.CommanderPublicKey.Span.SequenceEqual(expected.CommanderPublicKey.Span))
        {
            return (null, Strings.ReplicationInitiator_OtherCommander);
        }

        if (receipt.PageDigests.Count != pageDigests.Count
            || receipt.PageDigests.Where((digest, index) => !digest.Span.SequenceEqual(pageDigests[index])).Any())
        {
            return (null, Strings.FormatReplicationInitiator_PagesNotSent(receipt.PageDigests.Count, pageDigests.Count));
        }

        if (receipt.DeletedCount != ack.Deleted)
        {
            return (null, Strings.FormatReplicationInitiator_CountDisagrees(receipt.DeletedCount, ack.Deleted));
        }

        foreach (var key in receipt.Deleted)
        {
            if (!instructed.Contains(key))
            {
                return (null, Strings.FormatReplicationInitiator_NeverInstructed(key));
            }
        }

        return (new VerifiedReceipt(receipt, ack.Receipt, ack.Signature, expected.Peer), null);
    }

    /// <summary>
    /// Holds a replication receipt against everything this commander knows
    /// ([ADR-0064](../../docs/adr/0064-replication-receipts.md)). The
    /// signature first — nothing else is worth reading until it is the
    /// peer's — then the session, so a recording of an earlier push is
    /// refused however well it verifies; the repository and the addressee;
    /// the count, which must be what the acknowledgement said; the keys,
    /// every one of which must have been sent this session; and the held
    /// figure, which can be no smaller than what the destination declared
    /// before the push plus what it committed during it — a smaller one
    /// means something declared has gone, and a figure the ledger must not
    /// count on. (That the keys listed do not outnumber the count, and that
    /// the held figure is at least the count, are the receipt's own shape,
    /// held where it is parsed.) A receipt that fails any one of these is a
    /// different lie and is named as such.
    /// </summary>
    /// <param name="ack">The acknowledgement that carried the receipt.</param>
    /// <param name="expected">The peer, the session and this device's key.</param>
    /// <param name="repositoryId">The repository pushed.</param>
    /// <param name="sent">Every key sent this session.</param>
    /// <param name="heldAtStart">How many objects the destination's inventory declared before the push.</param>
    /// <returns>The verified receipt, or why it was rejected; both null when none arrived.</returns>
    internal static (VerifiedReplicationReceipt? Receipt, string? Problem) VerifyReplicationReceipt(
        ReplicationAck ack, ReceiptExpectation expected, ReadOnlyMemory<byte> repositoryId,
        IReadOnlySet<string> sent, long heldAtStart)
    {
        ThrowHelper.ThrowIfNull(ack);
        ThrowHelper.ThrowIfNull(expected);
        ThrowHelper.ThrowIfNull(sent);

        if (ack.Receipt.IsEmpty)
        {
            return (null, null);
        }

        if (!expected.Peer.Verify(ack.Receipt.Span, ack.Signature.Span))
        {
            return (null, Strings.ReplicationInitiator_NotThePeersSignature);
        }

        var receipt = ReplicationReceipt.Parse(ack.Receipt.Span);
        if (!receipt.SessionId.Span.SequenceEqual(expected.SessionId.Span))
        {
            return (null, Strings.ReplicationInitiator_OtherSession);
        }

        if (!receipt.RepositoryId.Span.SequenceEqual(repositoryId.Span))
        {
            return (null, Strings.ReplicationInitiator_OtherRepositoryPushed);
        }

        if (!receipt.CommanderPublicKey.Span.SequenceEqual(expected.CommanderPublicKey.Span))
        {
            return (null, Strings.ReplicationInitiator_OtherCommander);
        }

        if (receipt.CommittedCount != ack.Count)
        {
            return (null, Strings.FormatReplicationInitiator_CountDisagrees(receipt.CommittedCount, ack.Count));
        }

        foreach (var key in receipt.Committed)
        {
            if (!sent.Contains(key))
            {
                return (null, Strings.FormatReplicationInitiator_NeverSent(key));
            }
        }

        var expectedHeld = (ulong)heldAtStart + receipt.CommittedCount;
        if (receipt.HeldObjects < expectedHeld)
        {
            return (null,
                Strings.FormatReplicationInitiator_HeldFewer(receipt.HeldObjects, heldAtStart, receipt.CommittedCount));
        }

        return (new VerifiedReplicationReceipt(receipt, ack.Receipt, ack.Signature, expected.Peer), null);
    }

    /// <summary>
    /// Issues keyed random-range challenges after the exchange (peer-protocol
    /// 04): for each sample, the expected proof is computed from this side's
    /// own bytes and compared against the destination's answer. A wrong or
    /// missing proof is a FINDING for the caller to record, never a protocol
    /// error — the session continues to the next sample.
    /// </summary>
    /// <param name="source">The store the push read — the ground truth.</param>
    /// <param name="repositoryId">The repository the keys belong to (16 bytes).</param>
    /// <param name="stream">The open session stream, post-acknowledgement.</param>
    /// <param name="samples">What to challenge.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>What was proven and what was not.</returns>
    public static async Task<VerificationOutcome> ChallengeAsync(
        IObjectStore source, ReadOnlyMemory<byte> repositoryId, Stream stream,
        IReadOnlyList<VerificationSample> samples, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(stream);
        ThrowHelper.ThrowIfNull(samples);

        try
        {
            var passed = new List<string>();
            var failed = new List<string>();
            foreach (var sample in samples)
            {
                var expected = await RangeReader.ReadAsync(source, sample, cancellationToken)
                    .ConfigureAwait(false);
                if (expected is null)
                {
                    // The source itself could not read the range — there is no
                    // ground truth to compare against, so the sample proves
                    // nothing either way.
                    continue;
                }

                var nonce = System.Security.Cryptography.RandomNumberGenerator.GetBytes(
                    VerificationChallenge.NonceLength);
                var challengeKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(
                    VerificationChallenge.ChallengeKeyLength);

                await PeerFrame.WriteAsync(
                    stream,
                    new VerificationChallenge(
                        repositoryId, sample.Key, sample.Offset, sample.Length, nonce, challengeKey),
                    cancellationToken).ConfigureAwait(false);

                var proof = await ReplicationWire.ReadAsync(
                    stream, PeerMessageType.VerificationProof, VerificationProof.Read, cancellationToken)
                    .ConfigureAwait(false);

                var want = RangeChallenge.Compute(
                    challengeKey, nonce, sample.Key, sample.Offset, sample.Length, expected);
                if (proof.Held
                    && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(proof.Proof.Span, want))
                {
                    passed.Add(sample.Key);
                }
                else
                {
                    failed.Add(sample.Key);
                }
            }

            return new VerificationOutcome(passed.Count, failed) { Proved = passed };
        }
        catch (PeerProtocolException exception)
        {
            if (!exception.ReceivedFromPeer)
            {
                await ReplicationWire.TryRefuseAsync(stream, exception).ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>Lifecycle objects never replicate: destinations are converged, never collected.</summary>
    private static bool IsStagingOnly(string key) =>
        key.StartsWith("tombstones/", StringComparison.Ordinal)
        || key.StartsWith("leases/", StringComparison.Ordinal);

    /// <summary>Whether a key names a blob, the one kind of key a caller may vouch for.</summary>
    private static bool IsBlobKey(string key) => key.StartsWith("blobs/", StringComparison.Ordinal);

    /// <summary>Reverse dependency order for deletion: snapshots first, blobs last.</summary>
    private static int DropRank(string key) =>
        key.StartsWith("snapshots/", StringComparison.Ordinal) ? 0
        : key.StartsWith("index/checkpoint/", StringComparison.Ordinal) ? 2
        : key.StartsWith("index/delta/", StringComparison.Ordinal) ? 3
        : key.StartsWith("journal/", StringComparison.Ordinal) ? 4
        : key.StartsWith("blobs/", StringComparison.Ordinal) ? 5
        : 1;

    /// <summary>Reads the destination's partial declaration (03 §3.4).</summary>
    /// <param name="stream">The session stream.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Staged length and prefix digest per object key.</returns>
    private static async Task<Dictionary<string, (ulong Staged, ReadOnlyMemory<byte> Digest)>> ReadPartialsAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        var declaration = await ReplicationWire.ReadAsync(
            stream, PeerMessageType.ReplicationPartial, ReplicationPartial.Read, cancellationToken)
            .ConfigureAwait(false);

        var partials = new Dictionary<string, (ulong, ReadOnlyMemory<byte>)>(StringComparer.Ordinal);
        for (var index = 0; index < declaration.Keys.Count; index++)
        {
            // Last wins rather than refusing a repeated key: a duplicate is a
            // peer being untidy, and both entries get checked against the same
            // bytes anyway.
            partials[declaration.Keys[index]] = (declaration.StagedLengths[index], declaration.Digests[index]);
        }

        return partials;
    }

    /// <summary>
    /// Where this object's transfer may begin: the destination's claim, once
    /// this source has checked it against its own bytes.
    /// </summary>
    /// <remarks>
    /// The check is the decision (ADR-0057). The destination cannot verify what
    /// it staged — it holds no repository keys and the store key is a keyed
    /// rendering of an identifier rather than of the bytes — so the only side
    /// that can tell a good prefix from a rotted one is the side that has the
    /// object. A mismatch is not a refusal: the transfer simply starts at zero,
    /// which is what it would have done anyway.
    /// </remarks>
    /// <param name="source">The store holding the object.</param>
    /// <param name="entry">Its listing entry.</param>
    /// <param name="partials">What the destination declared.</param>
    /// <param name="log">Where the decision is reported.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    private static async Task<ulong> ResumePointAsync(
        IObjectStore source,
        ObjectEntry entry,
        IReadOnlyDictionary<string, (ulong Staged, ReadOnlyMemory<byte> Digest)> partials,
        ILogger log,
        CancellationToken cancellationToken)
    {
        if (!partials.TryGetValue(entry.Key.Value, out var claim)
            || claim.Staged == 0
            || claim.Staged >= (ulong)entry.Length)
        {
            return 0;
        }

        // Below one chunk there is nothing worth the hash: the saving is
        // bounded by what a single frame would have carried anyway.
        if (claim.Staged < ReplicationChunk.MaximumBytes)
        {
            return 0;
        }

        using var read = await source.OpenReadAsync(
            entry.Key, new ObjectRange(0, (long)claim.Staged), cancellationToken).ConfigureAwait(false);
        if (read.Outcome != OpenReadOutcome.Found || read.Content is null)
        {
            return 0;
        }

        var mine = await SHA256.HashDataAsync(read.Content, cancellationToken).ConfigureAwait(false);
        if (mine.AsSpan().SequenceEqual(claim.Digest.Span))
        {
            Log.ObjectResumed(log, entry.Key, claim.Staged);
            return claim.Staged;
        }

        Log.ObjectResumeRefused(log, entry.Key, claim.Staged);
        return 0;
    }

    private static async Task<(HashSet<string> Held, ulong? Headroom)> ReadInventoryAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);
        ulong? headroom = null;
        while (true)
        {
            var page = await ReplicationWire.ReadAsync(
                stream, PeerMessageType.ReplicationInventory, ReplicationInventory.Read, cancellationToken)
                .ConfigureAwait(false);

            foreach (var objectKey in page.Keys)
            {
                held.Add(objectKey);
            }

            // Every page carries it, and a destination that speaks an older
            // build carries it on none — so the last one seen wins and null
            // means "not told", never "no room".
            headroom = page.Headroom ?? headroom;

            if (!page.More)
            {
                return (held, headroom);
            }
        }
    }

    /// <summary>
    /// Sends one object and answers the offset it began at — zero today, and
    /// the resume point once the destination can say it holds a prefix
    /// ([ADR-0057](../../docs/adr/0057-resumable-object-transfer.md)).
    /// </summary>
    /// <param name="source">The store holding the object.</param>
    /// <param name="entry">Its listing entry — the length comes from here.</param>
    /// <param name="stream">The session stream.</param>
    /// <param name="partials">What the destination declared it part holds.</param>
    /// <param name="log">Where a resumed or refused prefix is reported.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    private static async Task<ulong> SendObjectAsync(
        IObjectStore source,
        ObjectEntry entry,
        Stream stream,
        IReadOnlyDictionary<string, (ulong Staged, ReadOnlyMemory<byte> Digest)> partials,
        ILogger log,
        CancellationToken cancellationToken)
    {
        var from = await ResumePointAsync(source, entry, partials, log, cancellationToken).ConfigureAwait(false);

        // A ranged read of exactly the tail. The range cannot say "to the end"
        // (its length is required), which is no obstacle: the listing already
        // said how long the object is.
        using var read = from > 0
            ? await source.OpenReadAsync(
                entry.Key, new ObjectRange((long)from, entry.Length - (long)from), cancellationToken)
                .ConfigureAwait(false)
            : await source.OpenReadAsync(entry.Key, range: null, cancellationToken).ConfigureAwait(false);
        if (read.Outcome != OpenReadOutcome.Found || read.Content is null)
        {
            // Immutable objects are never deleted in this build, so a key that
            // just listed must still read; treating the impossible as a fault is
            // honest rather than silently shipping a short object.
            throw new PeerProtocolException(
                PeerRefusalReason.Malformed, Strings.FormatReplicationInitiator_ListedUnreadable(entry.Key.Value));
        }

        await PeerFrame.WriteAsync(
            stream, new ReplicationObject(entry.Key.Value, (ulong)entry.Length, from), cancellationToken)
            .ConfigureAwait(false);

        var buffer = new byte[ReplicationChunk.MaximumBytes];
        var offset = from;
        int got;
        while ((got = await read.Content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await PeerFrame.WriteAsync(
                stream, new ReplicationChunk(offset, buffer.AsMemory(0, got)), cancellationToken).ConfigureAwait(false);
            offset += (ulong)got;
        }

        return from;
    }
}
