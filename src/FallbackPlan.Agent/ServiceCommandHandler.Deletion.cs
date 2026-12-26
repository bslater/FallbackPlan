using System.Globalization;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Api;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Retention;

namespace FallbackPlan.Agent;

/// <summary>
/// The <c>delete_snapshots</c> verb (FR-GC-013, contract 1.51,
/// [ADR-0080](../../docs/adr/0080-a-person-deletes-a-snapshot.md)).
/// </summary>
public sealed partial class ServiceCommandHandler
{
    /// <summary>What the audit record says asked, when no session put a name on the command.</summary>
    private const string UnnamedActor = "cli";

    /// <summary>
    /// Deletes snapshots a person named, from this machine and every copy, or says
    /// what it would do.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An apply runs in this order, and each step needs the one before. The
    /// request is written, and its audit record is the publication its grace
    /// waits for. Then every destination of the set converges under the grant,
    /// and the ledger records where each began. Then a pass that carries out
    /// requests and nothing else deletes each snapshot every copy has let go,
    /// and condemns what only it held. Last, a pass-closing audit record ends
    /// that garbage's grace, so a second pass removes it in the same command
    /// rather than at a retention run nobody may ever start.
    /// </para>
    /// <para>
    /// Nothing the set's policy would expire is touched: that is a retention
    /// run's to do, when someone asks for one. A copy that cannot be reached
    /// holds the deletion, and asking again finishes it, because the request
    /// stands and a second request for the same snapshot is a resume.
    /// </para>
    /// </remarks>
    private async ValueTask<ServiceResult> DeleteSnapshotsAsync(
        DeleteSnapshotsCommand command, CancellationToken cancellationToken)
    {
        var archives = await runtime.ExistingArchivesAsync(cancellationToken).ConfigureAwait(false);
        var match = archives.FirstOrDefault(pair => string.Equals(pair.Set.Id, command.SetId, StringComparison.OrdinalIgnoreCase));
        if (match.Set is null)
        {
            var configured = runtime.Configuration.BackupSets.FirstOrDefault(set =>
                string.Equals(set.Id, command.SetId, StringComparison.OrdinalIgnoreCase));
            return new ServiceError(
                ServiceErrorReason.NotFound,
                Strings.FormatServiceCommandHandler_NoArchiveToDeleteFrom(configured?.Name ?? command.SetId));
        }

        var (set, archive) = match;
        if (command.SnapshotIds is not { Count: > 0 })
        {
            return new ServiceError(ServiceErrorReason.InvalidArgument, Strings.ServiceCommandHandler_NameASnapshot);
        }

        var survey = await StagingMark.SurveyAsync(archive.Store, archive.Repository, cancellationToken)
            .ConfigureAwait(false);
        var named = new List<SurveyedSnapshot>();
        var unknown = new List<string>();
        foreach (var id in command.SnapshotIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var found = survey.Snapshots.FirstOrDefault(snapshot =>
                string.Equals(snapshot.Fact.SnapshotId, id, StringComparison.OrdinalIgnoreCase));
            if (found is null)
            {
                unknown.Add(id);
            }
            else
            {
                named.Add(found);
            }
        }

        if (unknown.Count > 0)
        {
            return new ServiceError(
                ServiceErrorReason.NotFound,
                Strings.FormatServiceCommandHandler_SetHoldsNoSuchSnapshot(set.Name, string.Join(", ", unknown)));
        }

        // The one rule a person cannot override: a set keeps something to
        // restore from. A request already standing counts as gone.
        var facts = survey.Snapshots.Select(snapshot => snapshot.Fact).ToList();
        if (SnapshotDeletion.WouldLeaveNothing(facts, [.. named.Select(snapshot => snapshot.Fact.SnapshotId)]))
        {
            return new ServiceError(
                ServiceErrorReason.Refused,
                facts.Any(fact => fact.IsComplete && fact.DeletionRequest is null)
                    ? Strings.FormatServiceCommandHandler_SetWouldLeaveNoCompleteSnapshot(set.Name)
                    : Strings.FormatServiceCommandHandler_SetWouldLeaveNoSnapshot(set.Name));
        }

        if (!command.Apply)
        {
            var preview = new SaidLines();
            preview.AddRange(named.Select(snapshot => HoldersOf(set, snapshot.Fact) is { Count: > 0 } holders
                ? Strings.FormatServiceCommandHandler_WouldDeleteHereAndFrom(set.Name, Short(snapshot), string.Join(", ", holders))
                : Strings.FormatServiceCommandHandler_WouldDeleteHere(set.Name, Short(snapshot))));
            return new DeleteSnapshotsResult(
                set.Id,
                Applied: false,
                [.. named.Select(snapshot => new SnapshotDeletionOutcome(
                    snapshot.Fact.SnapshotId,
                    snapshot.Fact.DeletionRequest is null ? "would-delete" : "pending",
                    HoldersOf(set, snapshot.Fact)))],
                preview.Lines,
                preview.Parts);
        }

        var (grant, _, refusal) = await OpenReclaimGrantAsync(
            set, archive, apply: true, command.ReclaimGrant, reclaimGrants: null,
            Strings.FormatServiceCommandHandler_DeletingNeedsReclaimGrant, cancellationToken)
            .ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        using (grant)
        {
            // A request every pass must honour has to be one every pass can
            // verify, and a pass without a grant verifies it against the public
            // half the credential carries. One that carries none could record a
            // request no scheduled sync would ever act on.
            if (archive.Repository.Descriptor.RequiredFeatures.Contains(RepositoryDescriptorCodec.FeatureReclaimAuthority)
                && archive.Repository.Credential.ReclaimPublicKey.IsEmpty)
            {
                return new ServiceError(
                    ServiceErrorReason.Refused,
                    Strings.FormatServiceCommandHandler_CredentialPredatesReclaimKey(set.Name));
            }

            // The set gate, as retention takes it: a sync mid-flight and a
            // deletion must not interleave, and the writer lane must not stall
            // behind a sync that may run for hours.
            var gate = runtime.SetGate(set.Id);
            if (!gate.Wait(0, CancellationToken.None))
            {
                return new ServiceError(
                    ServiceErrorReason.Refused,
                    Strings.FormatServiceCommandHandler_SetSyncInFlight(set.Name));
            }

            try
            {
                return await ApplyDeletionAsync(command, set, archive, named, grant, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private async ValueTask<ServiceResult> ApplyDeletionAsync(
        DeleteSnapshotsCommand command,
        Application.BackupSetConfiguration set,
        ArchiveHandle archive,
        IReadOnlyList<SurveyedSnapshot> named,
        Repository.Crypto.ReclaimAuthority? grant,
        CancellationToken cancellationToken)
    {
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var actor = command.Actor ?? UnnamedActor;
        var lines = new SaidLines();

        // The set's catalogue on a connection of the command's own: a deletion
        // runs on the writer pool, whose other worker can be running this
        // set's backup through the archive's (ADR-0010 Amendment 5).
        using var catalogue = archive.OpenWritableCatalogue();

        var request = await SnapshotDeletion.RequestAsync(
            archive.Store, archive.Repository, runtime.Writer, archive.Sequence, named, actor, now,
            cancellationToken, grant).ConfigureAwait(false);
        lines.Add(request.SnapshotIds.Count > 0
            ? Strings.FormatServiceCommandHandler_DeletionRequestedBy(
                set.Name, request.SnapshotIds.Count.ToString(CultureInfo.InvariantCulture), actor)
            : Strings.FormatServiceCommandHandler_DeletionAlreadyRequested(set.Name));

        if (grant is not null)
        {
            lines.AddRange(
                (await FanOut.ConvergeForDeletionAsync(runtime, set, archive, grant, now, cancellationToken)
                    .ConfigureAwait(false))
                .Select(line => SaidPart.Within(said => $"{set.Name}: {said}", line)));
        }

        var report = await DeletionPassAsync(set, archive, catalogue, grant, now, cancellationToken).ConfigureAwait(false);
        lines.AddRange(report.Lines.Select(line => $"{set.Name}: {line}"));

        // What only the deleted snapshots held was condemned by that pass and
        // waits for a publication past it. A pass-closing audit record is
        // that publication, and the second pass removes it.
        if (report.Swept is { Deleted: > 0 } swept)
        {
            using (var journal = new JournalPublisher(
                archive.Store, archive.Repository.RepositoryId, runtime.Writer, archive.Repository.Credential,
                archive.Sequence))
            {
                await journal.PublishAsync(
                    JournalRecordKind.Audit,
                    new JournalPayload.Audit(AuditAction.GcPass, actor, (ulong)swept.Deleted),
                    now,
                    Math.Max(archive.Repository.CurrentDataGeneration.Value, archive.Repository.CurrentMetadataGeneration.Value),
                    cancellationToken).ConfigureAwait(false);
            }

            report = await DeletionPassAsync(set, archive, catalogue, grant, now, cancellationToken).ConfigureAwait(false);
            lines.AddRange(report.Lines.Select(line => $"{set.Name}: {line}"));
        }

        // The catalogue is a cache of the store: a snapshot deleted here is
        // one nothing should list, offer to restore, or trace damage to.
        var after = await StagingMark.SurveyAsync(archive.Store, archive.Repository, cancellationToken)
            .ConfigureAwait(false);
        var outcomes = new List<SnapshotDeletionOutcome>();
        var forgotten = new List<byte[]>();
        foreach (var snapshot in named)
        {
            if (after.Snapshots.All(remaining => remaining.ManifestObjectId != snapshot.ManifestObjectId))
            {
                forgotten.Add(snapshot.Manifest.SnapshotId.ToArray());
                outcomes.Add(new SnapshotDeletionOutcome(snapshot.Fact.SnapshotId, "deleted", []));
                continue;
            }

            var held = report.Held.FirstOrDefault(holding => holding.Snapshot.SnapshotId == snapshot.Fact.SnapshotId);
            outcomes.Add(new SnapshotDeletionOutcome(snapshot.Fact.SnapshotId, "pending", held?.AwaitingDestinations ?? []));
        }

        catalogue.ForgetSnapshots(forgotten);
        return new DeleteSnapshotsResult(set.Id, Applied: true, outcomes, lines.Lines, lines.Parts);
    }

    /// <summary>A pass that carries out the set's requests and nothing else (ADR-0080).</summary>
    private async ValueTask<RetentionReport> DeletionPassAsync(
        Application.BackupSetConfiguration set,
        ArchiveHandle archive,
        Repository.Catalogue.Catalogue catalogue,
        Repository.Crypto.ReclaimAuthority? grant,
        ulong now,
        CancellationToken cancellationToken) =>
        await RetentionRunner.RunAsync(
            archive.Store,
            archive.Repository,
            set.Retention,
            set.Destinations,
            name => runtime.DestinationSync.Find(set.Id, name),
            runtime.Writer,
            apply: true,
            now,
            cancellationToken,
            set.Name,
            runtime.LoggerFor(typeof(RetentionRunner)),
            grant,
            objectId => catalogue.ResolveLocation(objectId)?.BlobId,
            clockSkewMargin: runtime.Configuration.EffectiveClockSkewMargin,
            requestsOnly: true,
            backupInFlight: Scheduler.LiveBackupOf(runtime, set.Id) is not null,
            restoreInFlight: runtime.RestoreUnderWayOf(set, archive),
            locationSource: catalogue.ResolveLocation,
            readFrom: archive.ShipSink.ForReading()).ConfigureAwait(false);

    /// <summary>
    /// The destinations a deletion of <paramref name="snapshot"/> waits on:
    /// every declared one that has not converged since the request, or, with
    /// no request yet, every declared one, as the replication gate holds it.
    /// </summary>
    private List<string> HoldersOf(Application.BackupSetConfiguration set, SnapshotFact snapshot) =>
        [.. set.Destinations
            .Select(reference => reference.Ref)
            .Where(name => snapshot.DeletionRequest is not { } requested
                || (runtime.DestinationSync.Find(set.Id, name)?.ConvergedSequence ?? 0) < requested)];

    private static string Short(SurveyedSnapshot snapshot) => $"{snapshot.Fact.SnapshotId[..12]}…";
}
