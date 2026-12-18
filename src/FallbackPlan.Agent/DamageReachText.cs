using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Agent;

/// <summary>
/// How a notice or a line says what damaged objects reach (FR-VER-005,
/// specification 04 §7): the snapshots and the files a restore of which
/// needs them, counted, so the damage has a scope a person can act on.
/// </summary>
/// <remarks>
/// <para>
/// Counts in the words, names behind the passphrase: the files are a bounded
/// sample a notice keeps beside its message, for a caller who unlocks the set
/// (FR-WOR-007, ADR-0089 Amendment 1), because anyone signed in reads the
/// words.
/// </para>
/// <para>
/// What could not be traced is said as such, with what it costs: every
/// snapshot there is counted as needing it, because not knowing is not
/// evidence that none does.
/// </para>
/// </remarks>
internal static class DamageReachText
{
    /// <summary>The sentences a notice carries after naming the damaged objects.</summary>
    public static string Sentences(DamageReach reach)
    {
        List<string> said = [];
        if (NeededBy(reach) is { } neededBy)
        {
            said.Add(neededBy);
        }

        if (!reach.Complete)
        {
            said.Add(Strings.FormatDamageReachText_Untraced(reach.Untraced));
        }

        if (reach.FileSample.Count > 0)
        {
            said.Add(Strings.DamageReachText_Withheld);
        }

        return said.Count == 0 ? Strings.DamageReachText_NeededByNone : string.Join(" ", said);
    }

    /// <summary>
    /// The files a notice keeps beside its message: the bounded sample the
    /// trace named, of <paramref name="setId"/>'s backup, or null when it
    /// named none.
    /// </summary>
    public static NoticeNames? Names(string setId, DamageReach reach) =>
        reach.FileSample.Count == 0 ? null : new NoticeNames(setId, reach.FileSample);

    /// <summary>The same, as one clause for verify-destination's line.</summary>
    public static string Clause(DamageReach reach) =>
        (reach.Snapshots.Count == 0, reach.Files > 0, reach.Structures > 0, reach.Complete) switch
        {
            (true, _, _, true) => Strings.DamageReachText_ClauseNeededByNone,
            (true, _, _, false) => Strings.FormatDamageReachText_ClauseUntraced(reach.Untraced),
            (false, true, false, true) => Strings.FormatDamageReachText_ClauseFiles(reach.Snapshots.Count, reach.Files),
            (false, true, false, false) => Strings.FormatDamageReachText_ClauseFilesUntraced(
                reach.Snapshots.Count, reach.Files, reach.Untraced),
            (false, false, _, true) => Strings.FormatDamageReachText_ClauseStructures(reach.Snapshots.Count, reach.Structures),
            (false, false, _, false) => Strings.FormatDamageReachText_ClauseStructuresUntraced(
                reach.Snapshots.Count, reach.Structures, reach.Untraced),
            (false, true, true, true) => Strings.FormatDamageReachText_ClauseFilesAndStructures(
                reach.Snapshots.Count, reach.Files, reach.Structures),
            (false, true, true, false) => Strings.FormatDamageReachText_ClauseFilesAndStructuresUntraced(
                reach.Snapshots.Count, reach.Files, reach.Structures, reach.Untraced),
        };

    // A snapshot the trace counts is one that holds a damaged file or one
    // whose directory structure needs a damaged object, so a snapshot is
    // never counted with neither.
    private static string? NeededBy(DamageReach reach) =>
        (reach.Snapshots.Count == 0, reach.Files > 0, reach.Structures > 0) switch
        {
            (true, _, _) => null,
            (false, true, false) => Strings.FormatDamageReachText_NeededForFiles(reach.Snapshots.Count, reach.Files),
            (false, false, _) => Strings.FormatDamageReachText_NeededForStructures(reach.Snapshots.Count, reach.Structures),
            (false, true, true) => Strings.FormatDamageReachText_NeededForFilesAndStructures(
                reach.Snapshots.Count, reach.Files, reach.Structures),
        };
}
