using FallbackPlan.Domain.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Retention;

/// <summary>
/// Retention and collection diagnostics (ADR-0043; event ids 2900–2949).
/// </summary>
/// <remarks>
/// Deletion is the one thing a backup product does that cannot be undone, so
/// what was reclaimed — and what was deliberately spared — belongs in a record
/// that outlives the run. These are diagnostics, not the audit trail: spec 08
/// §6's signed journal records remain the durable account of destructive
/// operations, and nothing here replaces them.
/// </remarks>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 2900, Level = LogLevel.Information,
        Message = "Retention planning for set {SetName}: {Snapshots} snapshots considered")]
    internal static partial void PlanningRetention(ILogger logger, LogLabel setName, int snapshots);

    [LoggerMessage(
        EventId = 2901, Level = LogLevel.Information,
        Message = "Retention plan for {SetName}: {Keep} kept, {Retire} to retire")]
    internal static partial void RetentionPlanned(ILogger logger, LogLabel setName, int keep, int retire);

    [LoggerMessage(
        EventId = 2902, Level = LogLevel.Warning,
        Message = "Retention held back for {SetName}: {Reason} — nothing was deleted")]
    internal static partial void RetentionHeld(ILogger logger, LogLabel setName, string reason);

    // The sweep deletes objects and counts them; it knows no byte total, so
    // the event states none rather than inventing one.
    [LoggerMessage(
        EventId = 2903, Level = LogLevel.Information,
        Message = "Collection complete: {Deleted} deleted, {AwaitingGrace} awaiting grace, "
            + "{TombstonesCleared} tombstone(s) cleared")]
    internal static partial void CollectionComplete(
        ILogger logger,
        int deleted,
        int awaitingGrace,
        int tombstonesCleared);

    [LoggerMessage(
        EventId = 2905, Level = LogLevel.Information,
        Message = "Collected {Collected} of {Listed} placement hint part(s) of {Set}: no blob they name is stored")]
    internal static partial void PlacementPartsCollected(ILogger logger, LogLabel set, int collected, int listed);

    [LoggerMessage(
        EventId = 2906, Level = LogLevel.Information,
        Message = "Collected {Collected} of {Listed} source-identity pack(s) of {Set}: their snapshot is gone and no version they name is held")]
    internal static partial void IdentityPacksCollected(ILogger logger, LogLabel set, int collected, int listed);

    [LoggerMessage(
        EventId = 2907, Level = LogLevel.Information,
        Message = "Collected {Collected} of {Listed} per-file source-identity hint(s) of {Set}: their snapshot is gone and no snapshot still listed is answered by them")]
    internal static partial void IdentityHintsCollected(ILogger logger, LogLabel set, int collected, int listed);

    // The generation beside the margin, because the margin binds only once an
    // intent's generation has passed: together they are what decided which
    // intents were live.
    [LoggerMessage(
        EventId = 2904, Level = LogLevel.Debug,
        Message = "Write intents for {SetName}: {LiveIntents} live at generation {Generation}, "
            + "surveyed with a {ClockSkewMargin} clock skew margin")]
    internal static partial void IntentsSurveyed(
        ILogger logger, LogLabel setName, int liveIntents, ulong generation, TimeSpan clockSkewMargin);
}
