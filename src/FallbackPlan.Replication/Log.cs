using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Replication;

/// <summary>
/// Replication diagnostics (ADR-0043; event ids 3000–3049).
/// </summary>
/// <remarks>
/// The counts these carry are the ones the copier actually computes. It never
/// totals the work up front — it streams from a listing, so a "{Bytes} to copy"
/// figure would have to be invented — and what it does know at the start is the
/// destination's opening inventory, which is exactly what makes a catch-up pass
/// cheap or expensive.
/// </remarks>
internal static partial class Log
{
    // The opening inventory count this used to carry is gone, and its absence
    // is the point: it was a listing of the destination's whole namespace,
    // taken before any work, purely so the first line could say a number
    // (ADR-0056). The same figure arrives in ReplicationComplete's
    // {AlreadyHeld}, after the fact and at no cost.
    [LoggerMessage(
        EventId = 3000, Level = LogLevel.Information,
        Message = "Replicating to {Destination}: {Pass} pass starting")]
    internal static partial void ReplicationStarting(ILogger logger, LogLabel destination, LogLabel pass);

    [LoggerMessage(
        EventId = 3001, Level = LogLevel.Trace,
        Message = "Copied {Key}")]
    internal static partial void ObjectCopied(ILogger logger, ObjectKey key);

    // Not "copy failed": a put that fails throws and stops the pass, because a
    // re-run resumes from the destination's inventory and costs only the gap.
    // The genuinely silent failure here is the other half — a delete the
    // destination declined during convergence, which today is counted as
    // not-deleted and never mentioned, leaving a replica holding an object its
    // policy dropped with nothing to say why.
    [LoggerMessage(
        EventId = 3002, Level = LogLevel.Warning,
        Message = "Converging {Destination} did not delete {Key}: the store answered {Outcome}. "
            + "The replica still holds it; the next pass will try again")]
    internal static partial void ConvergeDeleteRefused(
        ILogger logger, LogLabel destination, ObjectKey key, DeleteOutcome outcome);

    // A delete the store answered with a refusal (ADR-0171): a write-once
    // policy, an immutable blob, a credential without the right to delete.
    [LoggerMessage(
        EventId = 3006, Level = LogLevel.Warning,
        Message = "Converging {Destination} did not delete {Key}: the store refused. "
            + "The replica still holds it, and the next pass will try again")]
    internal static partial void ConvergeDeleteRefusedByStore(
        ILogger logger, LogLabel destination, ObjectKey key, Exception exception);

    [LoggerMessage(
        EventId = 3007, Level = LogLevel.Warning,
        Message = "Converging {Destination} left {Phase} and every phase beneath it as it was: "
            + "{Refused} delete(s) above were not carried out, and what they kept may reach it. "
            + "It held back {HeldBack} object(s) there that its policy released, {HeldBackBytes} byte(s)")]
    internal static partial void ConvergeStoppedShort(
        ILogger logger, LogLabel destination, LogLabel phase, long refused, long heldBack, long heldBackBytes);

    // Information, not warning: the store releases what it keeps by itself,
    // and nothing a person does brings it back sooner (ADR-0171 Amendment 4).
    [LoggerMessage(
        EventId = 3008, Level = LogLevel.Information,
        Message = "Converging {Destination} deleted {Count} object(s) the store keeps under soft delete, "
            + "{Bytes} byte(s), until its own retention period ends")]
    internal static partial void ConvergeSoftDeleted(
        ILogger logger, LogLabel destination, long count, long bytes);

    [LoggerMessage(
        EventId = 3003, Level = LogLevel.Information,
        Message = "Replication to {Destination} finished ({Pass}): {Copied} copied, "
            + "{AlreadyHeld} already present, {Deleted} deleted")]
    internal static partial void ReplicationComplete(
        ILogger logger, LogLabel destination, LogLabel pass, long copied, long alreadyHeld, long deleted);

    // Information, not warning: the spare is retention working as specified
    // (FR-GC-009's direct-ship shape), and the count is how an operator sees
    // an offline sibling costing this replica disk before wondering why the
    // destination holds more than its policy keeps.
    [LoggerMessage(
        EventId = 3004, Level = LogLevel.Information,
        Message = "Converging {Destination} spared {Spared} object(s) its policy dropped: "
            + "a sibling destination has not yet received the snapshots they belong to")]
    internal static partial void ConvergeSpared(ILogger logger, LogLabel destination, long spared);

    // A delta its source retired between the listing and the read: its
    // checkpoint was durable at the source first and is copied in its own
    // phase, so nothing is lost and nothing is said above Debug.
    [LoggerMessage(
        EventId = 3005, Level = LogLevel.Debug,
        Message = "Skipped {Key}: the source retired it after listing it, and its checkpoint is copied instead")]
    internal static partial void RetiredDeltaSkipped(ILogger logger, ObjectKey key);

    // Warning: the backup the record names is not whole at the destination,
    // and the sync that asked says why in the destination's own row
    // (ADR-0198 Amendment 3).
    [LoggerMessage(
        EventId = 3009, Level = LogLevel.Warning,
        Message = "Held back {Key} from {Destination}: it lacks blobs the backup needs, and the record would say it holds them")]
    internal static partial void RecordWithheld(ILogger logger, ObjectKey key, LogLabel destination);
}
