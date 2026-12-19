using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Cli.Resources;

namespace FallbackPlan.Cli;

/// <summary>
/// What <c>restore --plan</c> prints (FR-RST-003, ADR-0107): the plan a run
/// would follow, with nothing restored. One rendering whichever gateway made
/// the plan, so a plan the service made and one made here read alike
/// (ADR-0028 §3).
/// </summary>
/// <remarks>
/// The report is a success only where the run would restore every file the
/// plan names, fit, and open none wider than it was (ADR-0178 Amendment 1),
/// so a script can plan before it restores. A conflict is not a failure: the
/// existing-file policy settles it.
/// </remarks>
internal static class RestorePlanReport
{
    /// <summary>
    /// The plan's lines, and whether the run would restore every file and fit;
    /// the plan kept as JSON too, where the request names a file for it.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="request">The restore it plans, as it was asked for.</param>
    public static OperationReport Describe(RestorePlanResult plan, RestoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);
        if (request.AsPlanned is { } kept)
        {
            return HeldTo(plan, kept);
        }

        // A run to the original location names no folder: each file goes
        // back into the root it was captured from.
        var files = OperationGateway.Count(plan.Files);
        var written = OperationGateway.Count(plan.WriteBytes ?? plan.Bytes);
        string?[] head =
        [
            request.ToOriginal
                ? Strings.FormatRestorePlanReport_PlanBackWhereCaptured(files, written)
                : Strings.FormatRestorePlanReport_PlanTo(files, request.OutputDirectory, written),
            plan.ReadBytes is { } read ? Strings.FormatRestorePlanReport_PlanRead(OperationGateway.Count(read)) : null,
        ];
        List<string> lines = [string.Join(", ", head.OfType<string>())];

        // Where the run reads what the store it plans from does not serve
        // (FR-RST-003; ADR-0075 Amendment 1): only a plan that reads around
        // names any other copy, and then the store's own share beside them.
        // A service before contract 1.103 gives no copy's bytes (Amendment
        // 3), and then none are said.
        if (plan.ReadFrom is { Count: > 0 } copies && plan.Blobs is { } blobs)
        {
            var own = OperationGateway.Count(blobs - copies.Sum(copy => copy.Blobs));
            var shares = string.Join(", ", copies.Select(copy => copy.ReadBytes is { } given && plan.ReadBytes is not null
                ? Strings.FormatRestorePlanReport_ReadFromCopyBytes(OperationGateway.Count(copy.Blobs), OperationGateway.Count(given), copy.Name)
                : Strings.FormatRestorePlanReport_ReadFromCopy(OperationGateway.Count(copy.Blobs), copy.Name)));
            lines.Add(plan.ReadBytes is { } all && copies.All(copy => copy.ReadBytes is not null)
                ? Strings.FormatRestorePlanReport_ReadFromSized(
                    own,
                    OperationGateway.Count(blobs),
                    OperationGateway.Count(all - copies.Sum(copy => copy.ReadBytes ?? 0)),
                    OperationGateway.Count(all),
                    shares)
                : Strings.FormatRestorePlanReport_ReadFrom(own, OperationGateway.Count(blobs), shares));
        }

        // A resume leaves what its run landed, which needs no room (ADR-0120);
        // the length says which, and the resume's hash check has the last word.
        if (plan.Landed is { } landed)
        {
            lines.Add(Strings.FormatRestorePlanReport_Resume(OperationGateway.Count(landed)));
        }

        var fits = true;
        foreach (var need in plan.Space ?? [])
        {
            var room = need.AvailableBytes is not { } free || free >= need.NeededBytes;
            fits &= room;
            var needs = need.Working
                ? Strings.FormatRestorePlanReport_RoomWorking(need.Directory, OperationGateway.Count(need.NeededBytes))
                : Strings.FormatRestorePlanReport_Room(need.Directory, OperationGateway.Count(need.NeededBytes));
            var available = need.AvailableBytes is { } known
                ? Strings.FormatRestorePlanReport_RoomFree(OperationGateway.Count(known))
                : Strings.RestorePlanReport_RoomFreeUnknown;
            var line = $"{needs}, {available}";
            lines.Add(room ? line : $"{line} — {Strings.RestorePlanReport_RoomShort}");
        }

        if (plan.MissingObjects.Count > 0)
        {
            lines.Add(Strings.FormatRestorePlanReport_Missing(OperationGateway.Count(plan.MissingObjects.Count)));
            lines.AddRange(plan.MissingObjects.Select(path => "  " + path));
        }

        if (plan.ArchivedObjects is { Count: > 0 } archived)
        {
            lines.Add(Strings.FormatRestorePlanReport_Archived(OperationGateway.Count(archived.Count)));
            lines.AddRange(archived.Select(path => "  " + path));
        }

        // They restore: what they restore is older than the file was when its
        // backup ran, which the person learns here rather than after
        // (ADR-0194).
        if (plan.EarlierVersions is { Count: > 0 } earlier)
        {
            lines.Add(Strings.FormatRestorePlanReport_Earlier(OperationGateway.Count(earlier.Count)));
            lines.AddRange(earlier.Select(version => $"  {version.Path} — {version.Detail}"));
        }

        // Read through a destination where the backup is not proven
        // (ADR-0199 Amendments 6, 9 and 10): said, and the backup proven
        // there named for a run of it, holding nothing back. The service
        // never says this of the backup proven there, so the one named is
        // another, and a resume continues the backup its run restores, so it
        // is offered no other.
        if (plan.NotProvenAt is { } notProven)
        {
            lines.Add(NotProven(notProven, request.SnapshotId));
            if (!request.Resume && notProven.Proof?.ProvenSnapshotId is { } provenId)
            {
                lines.Add(Strings.FormatRestorePlanReport_ProvenThere(notProven.Destination, provenId));
            }
        }

        if (plan.Conflicts > 0)
        {
            lines.Add(Strings.FormatRestorePlanReport_Conflicts(OperationGateway.Count(plan.Conflicts)));
            lines.AddRange((plan.ConflictSample ?? []).Select(conflict => "  " + conflict));
        }

        lines.AddRange(plan.Degradations ?? []);

        // The run it plans is refused for these unless a person goes on
        // (ADR-0178 Amendments 1 and 4), as one that will not fit is.
        var opened = OpenedWider(plan);
        if (opened is not null)
        {
            lines.Add(Strings.FormatRestorePlanReport_WiderAccess(opened));
        }

        if (request.PlanExport is { } file)
        {
            RestorePlanExport.Write(file, request, plan);
            lines.Add(Strings.FormatRestorePlanReport_PlanKept(file));
        }

        lines.Add(Strings.RestorePlanReport_NothingRestored);

        return new OperationReport(
            fits && plan.MissingObjects.Count == 0 && plan.ArchivedObjects is not { Count: > 0 } && opened is null,
            lines);
    }

    /// <summary>
    /// The files and the folders a plan counts as opened wider, said as a
    /// person reads them, or null where it counts none.
    /// </summary>
    private static string? OpenedWider(RestorePlanResult plan)
    {
        return (plan.OpenedWider, plan.OpenedWiderFolders) switch
        {
            ( > 0 and var files, > 0 and var folders) => Strings.FormatRestorePlanReport_OpenedFilesAndFolders(
                OperationGateway.Count(files), OperationGateway.Count(folders)),
            ( > 0 and var files, _) => Strings.FormatRestorePlanReport_OpenedFiles(OperationGateway.Count(files)),
            (_, > 0 and var folders) => Strings.FormatRestorePlanReport_OpenedFolders(OperationGateway.Count(folders)),
            _ => null,
        };
    }

    /// <summary>
    /// A plan held to a kept one (ADR-0114): a success only where nothing a
    /// person approved has changed — the files, what is missing, what is held
    /// archived, the conflicts — so the run that follows is the run that was
    /// approved. What the kept plan already said would fail was approved too,
    /// and is not news.
    /// </summary>
    /// <remarks>
    /// Room is left to the run, which refuses a restore that will not fit
    /// unless told otherwise, whatever the kept plan said of it.
    /// </remarks>
    /// <param name="now">The plan made now.</param>
    /// <param name="kept">The plan kept, and its file.</param>
    private static OperationReport HeldTo(RestorePlanResult now, KeptPlan kept)
    {
        var then = kept.Plan.Plan;
        var planned = kept.Plan.PlannedAt?.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        var changed = RestorePlanFile.Changes(then, now);
        if (changed.Count == 0)
        {
            return new OperationReport(
                true,
                [
                    planned is null
                        ? Strings.FormatRestorePlanReport_AsKept(
                            kept.File,
                            OperationGateway.Count(now.Files),
                            OperationGateway.Count(now.MissingObjects.Count),
                            OperationGateway.Count(now.ArchivedObjects?.Count ?? 0),
                            OperationGateway.Count(now.Conflicts))
                        : Strings.FormatRestorePlanReport_AsKeptPlanned(
                            kept.File,
                            planned,
                            OperationGateway.Count(now.Files),
                            OperationGateway.Count(now.MissingObjects.Count),
                            OperationGateway.Count(now.ArchivedObjects?.Count ?? 0),
                            OperationGateway.Count(now.Conflicts)),
                ]);
        }

        return new OperationReport(
            false,
            [
                planned is null
                    ? Strings.FormatRestorePlanReport_NoLongerAsKept(kept.File)
                    : Strings.FormatRestorePlanReport_NoLongerAsKeptPlanned(kept.File, planned),
                .. changed.Select(change => "  " + change),
                Strings.RestorePlanReport_PlanChanged,
            ]);
    }

    /// <summary>
    /// The plan's line for a backup not proven where it is read (contract
    /// 1.93): its own check counted only when the check under way is this
    /// backup's, and the newest backup proven there.
    /// </summary>
    /// <param name="notProven">What the service said.</param>
    /// <param name="planned">The snapshot the plan restores, hex.</param>
    internal static string NotProven(NotProvenAtDescriptor notProven, string planned)
    {
        ArgumentNullException.ThrowIfNull(notProven);
        var proof = notProven.Proof;
        var own = proof?.ProvingSnapshotId is { } proving && string.Equals(proving, planned, StringComparison.OrdinalIgnoreCase);
        var check = !own
            ? Strings.RestorePlanReport_NoCheckFinished
            : proof switch
            {
                { FailedBlob: { } failed } => Strings.FormatRestorePlanReport_CheckFailedAt(failed),
                { BlobsProven: { } done, BlobsLeft: { } left } => Strings.FormatRestorePlanReport_CheckProven(
                    OperationGateway.Count(done), OperationGateway.Count(done + left)),
                _ => Strings.RestorePlanReport_CheckUnderWay,
            };
        var standing = proof?.ProvenSnapshotId is { } proven
            ? Strings.FormatRestorePlanReport_NewestProvenThere(CliApplication.BackupName(proven, proof.ProvenCapturedAt))
            : Strings.RestorePlanReport_NoneProvenThere;
        return Strings.FormatRestorePlanReport_NotProven(notProven.Destination, check, standing);
    }

}
