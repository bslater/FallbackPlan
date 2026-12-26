using Bodu;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Repository.Resources;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Repository;

/// <summary>The ordered steps of one compaction pass (ADR-0067; 08 §3.1, §5).</summary>
public enum CompactionStep
{
    /// <summary>0 — nothing is durable yet. Not a step: what a failure carries when the pass died choosing.</summary>
    Preparing = 0,

    /// <summary>1 — the compaction write intent is durable.</summary>
    PublishIntent = 1,

    /// <summary>2 — the candidates are read and their live records sealed into new blobs, still local.</summary>
    SealBlobs = 2,

    /// <summary>3 — every produced blob is durable, all of them named by one extension before the first put.</summary>
    UploadBlobs = 3,

    /// <summary>4 — the supersessions are published and applied; readers now resolve to the new blobs.</summary>
    PublishIndex = 4,

    /// <summary>5 — retirement, after the index and never before it.</summary>
    RetireIntent = 5,

    /// <summary>6 — the pass is complete.</summary>
    Complete = 6,
}

/// <summary>Observes step completion, so a test can cut a pass where it likes.</summary>
public interface ICompactionObserver
{
    /// <summary>Called once each step is durable.</summary>
    /// <param name="completedStep">The step that just finished.</param>
    void AfterStep(CompactionStep completedStep);
}

/// <summary>What one compaction pass did.</summary>
/// <param name="Published">The blobs it produced and uploaded.</param>
/// <param name="Drained">The source blobs whose live records now live elsewhere.</param>
/// <param name="DeltaIds">The deltas carrying the supersessions.</param>
/// <param name="IntentSequence">The journal sequence of its write intent.</param>
/// <param name="RecordsMoved">How many sealed records were relocated.</param>
public sealed record CompactionOutcome(
    IReadOnlyList<BlobId> Published,
    IReadOnlyList<BlobId> Drained,
    IReadOnlyList<DeltaId> DeltaIds,
    ulong IntentSequence,
    long RecordsMoved)
{
    /// <summary>A pass that had nothing to do.</summary>
    public static CompactionOutcome Nothing { get; } = new([], [], [], 0, 0);

    /// <summary>
    /// The candidates left whole because their relocation would not stand
    /// (<see cref="CompactionPass.RelocationStands"/>): neither read nor
    /// drained, and named by no intent.
    /// </summary>
    public IReadOnlyList<BlobId> Declined { get; init; } = [];
}

/// <summary>
/// One compaction pass, in the order that makes an interruption safe
/// ([ADR-0067](../../docs/adr/0067-the-keyless-compactor.md); ADR-0025 exit
/// criteria 4, 7 and 12).
/// </summary>
/// <remarks>
/// <para>
/// The order is the whole of it, and every step is one the engine already
/// had: the intent is durable before a blob byte moves, one extension naming
/// every blob the pass sealed is durable before the first of them is put
/// (ADR-0092), the supersessions are published, and only then is the intent
/// retired. Cut anywhere before the last step and the produced blobs are
/// covered by an unretired intent, so a collector running concurrently treats
/// them as reachable (08 §8, FR-GC-003) rather than as the unreferenced
/// garbage they otherwise look exactly like; the drained blobs are untouched,
/// so nothing a reader needs has moved.
/// </para>
/// <para>
/// Retiring before publishing would invert that. The window between
/// retirement and the delta landing is one in which the produced blobs are
/// covered by nothing and named by nothing — a collector may delete them,
/// and the delta then names blobs no store holds, which is ADR-0025 exit
/// criterion 12 exactly.
/// </para>
/// <para>
/// It deletes nothing. The drained blobs are condemned by the collector on
/// its own terms — every record they hold resolves elsewhere now, so the
/// ordinary plan finds them dead — and the tombstone's grace and the sweep's
/// revalidation apply to them as to any other blob. A compactor that deleted
/// its own sources would be asserting a conclusion the collector is built to
/// reach.
/// </para>
/// </remarks>
public static class CompactionPass
{
    private const int PublicationIdLength = 16;

    /// <summary>
    /// Compacts the chosen candidates and moves the index onto the result.
    /// </summary>
    /// <param name="candidates">The blobs to drain, with the live records worth carrying.</param>
    /// <param name="repository">The opened archive — its effective format version decides whether this is possible at all.</param>
    /// <param name="source">Where the candidates are read from.</param>
    /// <param name="destination">Where the produced blobs are put — the archive store, or a direct-ship set's sink.</param>
    /// <param name="writerId">This device's writer identity.</param>
    /// <param name="policy">Sizing and profile for the blobs produced.</param>
    /// <param name="sequence">The writer's sequence — blob counters and journal numbers come from it.</param>
    /// <param name="catalogue">The catalogue the published deltas are applied to.</param>
    /// <param name="spoolDirectory">Where produced blobs spool before they are sealed.</param>
    /// <param name="nowUnixMilliseconds">Informational stamp for the journal records.</param>
    /// <param name="declaredMaxDurationMs">How long the intent claims it may take (08 §4).</param>
    /// <param name="expiryGeneration">The generation past which the intent is stale.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <param name="observer">Sees each step complete.</param>
    /// <param name="logger">Diagnostics.</param>
    /// <param name="deltaByteBudget">Overrides the delta size budget; tests only.</param>
    /// <returns>What the pass did.</returns>
    /// <exception cref="InvalidOperationException">The repository is below format 3, where relocation is impossible.</exception>
    /// <exception cref="NewerFormatException">The repository is at a format newer than this build writes.</exception>
    public static async ValueTask<CompactionOutcome> RunAsync(
        IReadOnlyList<CompactionSource> candidates,
        OpenedRepository repository,
        IObjectStore source,
        IObjectStore destination,
        WriterId writerId,
        CapturePolicy policy,
        WriterSequence sequence,
        Catalogue.Catalogue catalogue,
        string spoolDirectory,
        ulong nowUnixMilliseconds,
        ulong declaredMaxDurationMs,
        uint expiryGeneration,
        CancellationToken cancellationToken,
        ICompactionObserver? observer = null,
        ILogger? logger = null,
        int? deltaByteBudget = null)
    {
        ThrowHelper.ThrowIfNull(candidates);
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(destination);
        ThrowHelper.ThrowIfNull(sequence);
        ThrowHelper.ThrowIfNull(catalogue);

        // Before the empty pass returns, so the refusal is the repository's
        // and never depends on what the plan offered (specification 11 §5.3).
        NewerFormatException.ThrowIfNewer(repository.EffectiveFormatVersion);

        if (!FormatVersions.HasRelocatableRecords(repository.EffectiveFormatVersion))
        {
            throw new InvalidOperationException(
                Strings.FormatCompactionPass_NeedsFormatThree(repository.EffectiveFormatVersion));
        }

        if (candidates.Count == 0)
        {
            return CompactionOutcome.Nothing;
        }

        var generation = PublicationGeneration(repository);

        // Decided before the intent, so a pass that declines every candidate
        // writes nothing at all.
        var stands = RelocationStandsAt(PublicationRankGeneration(repository, catalogue), writerId, catalogue);
        var taken = new List<CompactionSource>(candidates.Count);
        var declined = new List<BlobId>();
        foreach (var candidate in candidates)
        {
            if (candidate.Live.All(record => stands(record.ObjectId)))
            {
                taken.Add(candidate);
            }
            else
            {
                declined.Add(candidate.BlobId);
            }
        }

        if (declined.Count > 0)
        {
            Log.CompactionDeclined(
                logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, declined.Count);
        }

        if (taken.Count == 0)
        {
            return CompactionOutcome.Nothing with { Declined = declined };
        }

        using var journal = new JournalPublisher(
            destination, repository.RepositoryId, writerId, repository.Credential, sequence, logger);

        // Step 1: the intent, durable before a blob byte moves. Purpose
        // Compaction, because a collector is a writer too and 08 §3.2 makes
        // no exception for maintenance.
        var intentSequence = await journal.PublishAsync(
            JournalRecordKind.WriteIntent,
            new JournalPayload.WriteIntent(
                repository.RepositoryId.ToArray(), [], declaredMaxDurationMs, expiryGeneration,
                IntentPurpose.Compaction),
            nowUnixMilliseconds,
            generation,
            cancellationToken).ConfigureAwait(false);

        var scope = new ExtensionIntentScope(
            journal, intentSequence, declaredMaxDurationMs, nowUnixMilliseconds, generation);
        observer?.AfterStep(CompactionStep.PublishIntent);

        // Step 2: the rewrite. No key that could open a record is constructed
        // anywhere below this line.
        IReadOnlyList<CompactedBlob> produced;
        using (var compactor = new BlobCompactor(
            repository.RepositoryId, writerId, new KeyGeneration(generation), repository.Keys, policy,
            source, sequence, spoolDirectory, repository.EffectiveFormatVersion, logger))
        {
            produced = await compactor.CompactAsync(taken, cancellationToken).ConfigureAwait(false);
        }

        observer?.AfterStep(CompactionStep.SealBlobs);

        try
        {
            using var keyDeriver = new StoreBlobKeyDeriver(repository.Keys.KeyIdKey);
            using var publisher = new IndexPublisher(
                destination, repository.RepositoryId, writerId, repository.Credential, sequence, logger,
                HighestIndexGenerationSeen(repository, catalogue));

            // Every blob is sealed before any is put, so one extension can
            // name them all and be durable before the first upload
            // (ADR-0092; 08 §3.1).
            await scope.NameAllAsync(
                [.. produced.Select(blob => blob.Sealed.BlobId)], cancellationToken).ConfigureAwait(false);

            // Steps 3 and 4. They are one call because the publication's own
            // order — every blob durable before any entry names one — is the
            // half of criterion 12 that lives inside it. The seam between
            // them is real and the observer is told about it there, not
            // afterwards: it is the window the retirement must not be moved
            // into, and a cut that cannot land in it proves nothing.
            var published = await CompactionPublication.PublishAsync(
                produced, destination, keyDeriver, publisher, catalogue, generation, cancellationToken,
                deltaByteBudget, scope, sequence,
                afterUploads: () => observer?.AfterStep(CompactionStep.UploadBlobs)).ConfigureAwait(false);

            observer?.AfterStep(CompactionStep.PublishIndex);

            // The part the backup wrote names the blob a sweep will take, so
            // the pass places what it moved (06 §10, ADR-0240 Amendment 1).
            // While the intent is open, because the part carries its sequence
            // as a backup's carries its own.
            await WritePlacementHintAsync(
                produced, destination, repository, writerId, generation, intentSequence, cancellationToken)
                .ConfigureAwait(false);

            // Step 5: retirement — after the index, never before it.
            await journal.PublishAsync(
                JournalRecordKind.IntentRetirement,
                new JournalPayload.IntentRetirement(intentSequence, IntentOutcome.Completed),
                nowUnixMilliseconds,
                generation,
                cancellationToken).ConfigureAwait(false);
            observer?.AfterStep(CompactionStep.RetireIntent);

            var moved = produced.Sum(blob => (long)blob.Superseding.Count);
            Log.CompactionComplete(
                logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                published.Published.Count,
                published.Drained.Count,
                moved);

            observer?.AfterStep(CompactionStep.Complete);
            return new CompactionOutcome(
                published.Published, published.Drained, published.DeltaIds, intentSequence, moved)
            {
                Declined = declined,
            };
        }
        finally
        {
            foreach (var blob in produced)
            {
                await blob.Sealed.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Writes where the pass put the records it moved (specification 06
    /// §10), under an identifier the pass draws for itself, since it writes
    /// no snapshot. Every blob a pass produces is a data blob. A part is
    /// sealed as the pass's index deltas are, and is as advisory as a
    /// backup's: a store that refuses it costs a later rebuild a listing,
    /// never the pass.
    /// </summary>
    private static async ValueTask WritePlacementHintAsync(
        IReadOnlyList<CompactedBlob> produced,
        IObjectStore destination,
        OpenedRepository repository,
        WriterId writerId,
        uint generation,
        ulong intentSequence,
        CancellationToken cancellationToken)
    {
        var keyGeneration = new KeyGeneration(generation);
        var metadataKey = repository.Credential.DeriveMetadataKey(keyGeneration);
        try
        {
            using var objectIds = new ObjectIdDeriver(repository.Credential.ContentIdKey.ToArray());
            await PlacementHintWriter.WriteAsync(
                destination,
                RandomNumberGenerator.GetBytes(PublicationIdLength),
                produced.Select(blob => new WrittenDataBlob(
                    new PlacedBlob(blob.Sealed.BlobId, blob.Sealed.Length), blob.Sealed.RecordTable)),
                (objectId, encoded) => StandaloneRecordCipher.Seal(
                    repository.RepositoryId,
                    metadataKey,
                    keyGeneration,
                    writerId,
                    intentSequence,
                    ObjectType.PlacementHint,
                    objectId,
                    encoded),
                objectIds,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(metadataKey);
        }
    }

    /// <summary>
    /// Whether a relocation <paramref name="writerId"/> published now would
    /// stand: whether its supersession would outrank the entry that holds
    /// each object, so the next plan reads the object where the pass put it
    /// (ADR-0017 Amendment 2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every entry ranks at its generation, writer and sequence (07 §3). At
    /// format 4 the generation is its delta's index generation, and a pass
    /// publishes one above the highest its catalogue holds
    /// ([ADR-0096](../../docs/adr/0096-format-4-an-index-generation-per-delta.md)),
    /// so its relocation outranks every entry it relocates and always stands.
    /// </para>
    /// <para>
    /// Below format 4 no delta carries one, every entry ranks at zero, and
    /// between two writers the writer id's bytes decide. A supersession
    /// published under the lower of two ids loses to the insertion it
    /// relocates. The drained blob stays live, the produced one is garbage,
    /// and the next pass chooses the drained blob again: nothing is lost and
    /// nothing is reclaimed. Declining the blob leaves its dead bytes where
    /// they are until its live records die or a writer whose relocation
    /// would stand rewrites it.
    /// </para>
    /// <para>
    /// An object the catalogue does not locate stands, because the
    /// supersession would be its only entry. The catalogue must therefore be
    /// the one the pass's plan resolved through, holding every writer's
    /// deltas.
    /// </para>
    /// </remarks>
    /// <param name="repository">The opened archive, whose effective format decides what the pass ranks at.</param>
    /// <param name="writerId">The writer that would publish the relocation.</param>
    /// <param name="catalogue">The catalogue the pass's plan resolved through.</param>
    /// <returns>A predicate over the objects a pass would relocate.</returns>
    public static Func<ObjectId, bool> RelocationStands(
        OpenedRepository repository, WriterId writerId, Catalogue.Catalogue catalogue)
    {
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(catalogue);

        return RelocationStandsAt(PublicationRankGeneration(repository, catalogue), writerId, catalogue);
    }

    private static Func<ObjectId, bool> RelocationStandsAt(
        ulong rankGeneration, WriterId writerId, Catalogue.Catalogue catalogue) =>
        objectId => catalogue.WinningLocation(objectId) is not { } incumbent
            || IndexPrecedence.WouldOutrank(rankGeneration, writerId, incumbent.Generation, incumbent.WriterId);

    /// <summary>
    /// The highest index generation the pass has seen, which its deltas
    /// publish above, or null below format 4, where they carry none (07 §2.4).
    /// </summary>
    private static ulong? HighestIndexGenerationSeen(OpenedRepository repository, Catalogue.Catalogue catalogue) =>
        FormatVersions.HasIndexGenerations(repository.EffectiveFormatVersion) ? catalogue.MaxIndexGeneration() : null;

    /// <summary>
    /// The least generation a pass's supersessions rank at (07 §3): one above
    /// the highest index generation its catalogue holds, or zero below
    /// format 4. Its deltas may rank higher still, when the writer's own last
    /// index generation is above the catalogue's highest; never lower.
    /// </summary>
    private static ulong PublicationRankGeneration(OpenedRepository repository, Catalogue.Catalogue catalogue) =>
        HighestIndexGenerationSeen(repository, catalogue) is { } highest ? checked(highest + 1) : 0;

    /// <summary>The generation a pass publishes its intent and its supersessions at.</summary>
    private static uint PublicationGeneration(OpenedRepository repository) =>
        Math.Max(repository.CurrentDataGeneration.Value, repository.CurrentMetadataGeneration.Value);

    /// <summary>
    /// Covers blobs by intent-extension (08 §4): the extension naming a blob
    /// is durable before that blob is uploaded. The pass names everything it
    /// sealed in one (<see cref="NameAllAsync"/>); a blob it did not name is
    /// named alone.
    /// </summary>
    private sealed class ExtensionIntentScope(
        JournalPublisher journal,
        ulong intentSequence,
        ulong declaredMaxDurationMs,
        ulong nowUnixMilliseconds,
        uint generation) : IIntentScope
    {
        private readonly HashSet<BlobId> _covered = [];

        public async ValueTask NameAllAsync(IReadOnlyList<BlobId> blobIds, CancellationToken cancellationToken)
        {
            IReadOnlyList<BlobId> unnamed = [.. blobIds.Where(blobId => !_covered.Contains(blobId)).Distinct()];
            if (unnamed.Count == 0)
            {
                return;
            }

            await PublishAsync(unnamed, cancellationToken).ConfigureAwait(false);
            _covered.UnionWith(unnamed);
        }

        public async ValueTask EnsureCoveredAsync(BlobId blobId, CancellationToken cancellationToken)
        {
            if (_covered.Contains(blobId))
            {
                return;
            }

            await PublishAsync([blobId], cancellationToken).ConfigureAwait(false);
            _covered.Add(blobId);
        }

        private ValueTask<ulong> PublishAsync(IReadOnlyList<BlobId> blobIds, CancellationToken cancellationToken) =>
            journal.PublishAsync(
                JournalRecordKind.IntentExtension,
                new JournalPayload.IntentExtension(intentSequence, blobIds, declaredMaxDurationMs),
                nowUnixMilliseconds,
                generation,
                cancellationToken);
    }
}
