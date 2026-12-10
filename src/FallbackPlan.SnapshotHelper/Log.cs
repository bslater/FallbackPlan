using FallbackPlan.Domain.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// The snapshot helper's log (ADR-0043; event ids 4200–4299; ADR-0072
/// Amendment 5).
/// </summary>
/// <remarks>
/// Every record is an event: the helper starting and stopping, a caller it
/// refused, and each volume snapshot it took, released or reaped, by name.
/// Its sweep logs only what it reaps, so a quiet helper writes nothing. It
/// reads no file's content and holds no secret, so neither can reach a hole
/// here; a path it is asked for, and where it shows a volume snapshot, are
/// <see cref="LogPath"/>s.
/// </remarks>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 4200, Level = LogLevel.Information,
        Message = "Listening at {Address}, admitting {Admitted}, root and the administrators")]
    internal static partial void Started(ILogger logger, LogPath address, string admitted);

    [LoggerMessage(
        EventId = 4201, Level = LogLevel.Information,
        Message = "Stopped, having released the {Released} volume snapshots it held")]
    internal static partial void Stopped(ILogger logger, int released);

    [LoggerMessage(
        EventId = 4202, Level = LogLevel.Warning,
        Message = "Refused a caller it does not admit: {Peer}")]
    internal static partial void NotAdmitted(ILogger logger, string peer);

    [LoggerMessage(
        EventId = 4203, Level = LogLevel.Information,
        Message = "Took volume snapshot {Name} of the volume holding {RequestedPath}, shown at {ShownRoot}")]
    internal static partial void Taken(ILogger logger, string name, LogPath requestedPath, LogPath shownRoot);

    [LoggerMessage(
        EventId = 4204, Level = LogLevel.Information,
        Message = "Released volume snapshot {Name}")]
    internal static partial void Released(ILogger logger, string name);

    [LoggerMessage(
        EventId = 4205, Level = LogLevel.Information,
        Message = "Reaped volume snapshot {Name}, which a helper before this one left")]
    internal static partial void ReapedLeftBehind(ILogger logger, string name);

    [LoggerMessage(
        EventId = 4206, Level = LogLevel.Information,
        Message = "Reaped volume snapshot {Name}, held longer than {LongestHeld}")]
    internal static partial void ReapedExpired(ILogger logger, string name, TimeSpan longestHeld);

    [LoggerMessage(
        EventId = 4207, Level = LogLevel.Warning,
        Message = "Refused a volume snapshot of the volume holding {RequestedPath}: {Reason}")]
    internal static partial void TakeRefused(ILogger logger, LogPath requestedPath, string reason);

    [LoggerMessage(
        EventId = 4208, Level = LogLevel.Warning,
        Message = "Refused to release {Name}: {Reason}")]
    internal static partial void ReleaseRefused(ILogger logger, string name, string reason);

    [LoggerMessage(
        EventId = 4209, Level = LogLevel.Warning,
        Message = "Refused a request outside its protocol: {Reason}")]
    internal static partial void RequestRefused(ILogger logger, string reason);

    [LoggerMessage(
        EventId = 4210, Level = LogLevel.Warning,
        Message = "Could not reap volume snapshot {Name}; the next sweep asks again")]
    internal static partial void NotReaped(ILogger logger, string name, Exception failure);

    [LoggerMessage(
        EventId = 4211, Level = LogLevel.Warning,
        Message = "Could not release volume snapshot {Name} as it stopped; the next start reaps it")]
    internal static partial void NotReleasedAtStop(ILogger logger, string name, Exception failure);

    [LoggerMessage(
        EventId = 4212, Level = LogLevel.Error,
        Message = "Did not start: {Reason}")]
    internal static partial void NotStarted(ILogger logger, string reason);
}
