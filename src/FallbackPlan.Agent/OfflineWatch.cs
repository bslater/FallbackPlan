using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;

namespace FallbackPlan.Agent;

/// <summary>
/// Warns of a destination that has not answered for longer than it may be
/// away, and lets the warning go once it answers (ADR-0233 §4).
/// </summary>
/// <remarks>
/// No set stages, so a set whose destinations are away backs up nothing, and
/// each scheduled run is skipped without a failure. This is what tells its
/// owner. A destination answered when a sync to it succeeded, which its
/// ledger rows record, or when a probe reached it, which the contact store
/// does. One never reached is measured from when the service first saw it,
/// so a lost contact store delays a warning and never raises a false one.
/// </remarks>
internal static class OfflineWatch
{
    /// <summary>The notice a destination away too long raises, keyed by its identifier, which a rename keeps.</summary>
    internal const string NoticePrefix = "destination-offline:";

    /// <summary>Raises or resolves each destination's warning as of <paramref name="now"/>.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="now">The pass's clock.</param>
    internal static void Check(ServiceRuntime runtime, DateTimeOffset now)
    {
        var nowMs = (ulong)now.ToUnixTimeMilliseconds();
        var configuration = runtime.Configuration;
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var destination in configuration.Destinations)
        {
            declared.Add(destination.Id);
            var key = NoticePrefix + destination.Id;
            var contact = runtime.DestinationContacts.Seen(destination.Id, nowMs);

            // A destination no set backs up to holds nothing anybody waits on.
            var sets = configuration.BackupSets
                .Where(set => set.Destinations.Any(reference => reference.Ref == destination.Name))
                .ToList();
            if (sets.Count == 0)
            {
                runtime.Notices.Resolve(key, nowMs);
                continue;
            }

            var since = Math.Max(contact.FirstSeenAt, contact.AnsweredAt ?? 0);
            foreach (var set in sets)
            {
                if (runtime.DestinationSync.Find(set.Id, destination.Name)?.LastSuccessAt is { } synced)
                {
                    since = Math.Max(since, synced);
                }
            }

            var away = TimeSpan.FromMilliseconds(nowMs > since ? nowMs - since : 0);
            if (away <= destination.OfflineWarningAfter)
            {
                runtime.Notices.Resolve(key, nowMs);
                continue;
            }

            runtime.Notices.Raise(
                key,
                Warning(destination.Name, away, destination.OfflineWarningAfter, [.. sets.Select(set => set.Name)]),
                nowMs);
        }

        // A destination taken out of the configuration is not away.
        foreach (var notice in runtime.Notices.Unacknowledged.Where(notice =>
            notice.Key.StartsWith(NoticePrefix, StringComparison.Ordinal)
            && !declared.Contains(notice.Key[NoticePrefix.Length..])))
        {
            runtime.Notices.Resolve(notice.Key, nowMs);
        }
    }

    /// <summary>The warning: how long a destination has not answered, the time it may be away, and the sets that back up to it.</summary>
    /// <param name="destinationName">The destination.</param>
    /// <param name="away">How long it has not answered.</param>
    /// <param name="allowed">How long it may be away before this warning.</param>
    /// <param name="setNames">The sets that back up to it; at least one.</param>
    internal static string Warning(string destinationName, TimeSpan away, TimeSpan allowed, IReadOnlyList<string> setNames)
    {
        var named = string.Join(", ", setNames.Select(name => $"'{name}'"));
        return Strings.FormatOfflineWatch_DestinationHasNotAnswered(destinationName, Days(away), Days(allowed))
            + " "
            + (setNames.Count == 1
                ? Strings.FormatOfflineWatch_SetBacksUpToIt(named)
                : Strings.FormatOfflineWatch_SetsBackUpToIt(named));
    }

    /// <summary>A span in whole days, as a person reads it: "1 day", "8 days".</summary>
    private static string Days(TimeSpan span)
    {
        var days = (long)Math.Floor(span.TotalDays);
        return days == 1 ? Strings.OfflineWatch_OneDay : Strings.FormatOfflineWatch_Days(days);
    }
}
