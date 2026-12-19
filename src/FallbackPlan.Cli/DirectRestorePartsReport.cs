using System.Globalization;
using FallbackPlan.Cli.Resources;
using FallbackPlan.Restore;

namespace FallbackPlan.Cli;

/// <summary>
/// What <c>restore-parts</c> prints (FR-RST-008, ADR-0142): each destination
/// a restore in direct mode left unfinished under a state directory, by the
/// name of the folder its parts are kept in, with what its run restores,
/// where, and what the parts hold, or one destination's parts let go by that
/// name, or every destination's at once but where a run is under way
/// (ADR-0158). It names none of the backup's files, as the service's listing
/// of its runs does not.
/// </summary>
internal static class DirectRestorePartsReport
{
    /// <summary>Writes each destination left unfinished under <paramref name="stateDirectory"/>, newest first.</summary>
    public static void WriteKept(TextWriter output, string stateDirectory)
    {
        var root = DirectRestoreParts.RootUnder(stateDirectory);
        var kept = DirectRestoreParts.ReadKept(stateDirectory);
        if (kept.Count == 0)
        {
            output.WriteLine(Strings.FormatDirectRestorePartsReport_NoneLeft(root));
            return;
        }

        foreach (var entry in kept)
        {
            output.WriteLine(Describe(entry));
        }

        output.WriteLine(kept.Count == 1
            ? Strings.FormatDirectRestorePartsReport_KeepsPartsOne(root)
            : Strings.FormatDirectRestorePartsReport_KeepParts(OperationGateway.Count(kept.Count), root));
        output.WriteLine(Strings.FormatDirectRestorePartsReport_ResumeOrLetGo(stateDirectory));
    }

    /// <summary>
    /// Lets the parts the folder <paramref name="name"/> keeps under
    /// <paramref name="stateDirectory"/> go, and says so.
    /// </summary>
    /// <exception cref="CliFailureException">When the name is not a folder's, none of that name is kept, or it is not all removed.</exception>
    public static void LetGo(TextWriter output, string stateDirectory, string name)
    {
        // Checked before it is joined to a path: what is not a folder's name
        // could name any file the state directory holds, or one outside it.
        if (!DirectRestoreParts.IsName(name))
        {
            throw new CliFailureException(Strings.FormatDirectRestorePartsReport_NotAPartsName(name));
        }

        long? held;
        bool underWay;
        try
        {
            held = DirectRestoreParts.Forget(stateDirectory, name, out underWay);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CliFailureException(Strings.FormatDirectRestorePartsReport_PartsNotLetGo(name, exception.Message));
        }

        // A run there would lose what it is assembling (ADR-0143).
        if (underWay)
        {
            throw new CliFailureException(Strings.FormatDirectRestorePartsReport_RunUnderWay(name));
        }

        var root = DirectRestoreParts.RootUnder(stateDirectory);
        if (held is not { } bytes)
        {
            throw new CliFailureException(Strings.FormatDirectRestorePartsReport_NoPartsKept(name, root));
        }

        output.WriteLine(LetGoLine(Path.Combine(root, name), bytes));
    }

    /// <summary>
    /// Lets every destination's parts under <paramref name="stateDirectory"/>
    /// go at once (ADR-0158), but one with a run under way, or only those
    /// whose run began more than <paramref name="olderThanDays"/> days ago
    /// (ADR-0165), and says what became of each.
    /// </summary>
    /// <exception cref="CliFailureException">When none could be let go, or one was not all removed.</exception>
    public static void LetGoAll(TextWriter output, string stateDirectory, int? olderThanDays)
    {
        var root = DirectRestoreParts.RootUnder(stateDirectory);
        IReadOnlyList<DirectRestoreLetGo> outcomes;
        try
        {
            outcomes = DirectRestoreParts.ForgetAll(
                stateDirectory, olderThanDays is { } days ? OlderThanDays.Cutoff(days) : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CliFailureException(Strings.FormatDirectRestorePartsReport_NoneLetGo(root, exception.Message));
        }

        if (outcomes.Count == 0)
        {
            output.WriteLine(Strings.FormatDirectRestorePartsReport_NoneLeft(root));
            return;
        }

        foreach (var outcome in outcomes)
        {
            var parts = Path.Combine(root, outcome.Name);
            if (outcome.UnderWay)
            {
                output.WriteLine(Strings.FormatDirectRestorePartsReport_KeptUnderWay(parts));
            }
            else if (outcome.Undated)
            {
                output.WriteLine(Strings.FormatDirectRestorePartsReport_KeptUndated(parts));
            }
            else if (outcome.Younger)
            {
                continue;
            }
            else if (outcome.Problem is null)
            {
                output.WriteLine(LetGoLine(parts, outcome.Held));
            }
        }

        var letGo = outcomes
            .Where(outcome => !outcome.UnderWay && !outcome.Undated && !outcome.Younger && outcome.Problem is null)
            .ToList();
        output.WriteLine(LetGoSummary(
            letGo.Count,
            letGo.Sum(outcome => outcome.Held),
            outcomes.Count(outcome => outcome.UnderWay),
            olderThanDays,
            outcomes.Count(outcome => outcome.Younger)));

        var failed = outcomes.Where(outcome => outcome.Problem is not null).ToList();
        if (failed.Count > 0)
        {
            throw new CliFailureException(Strings.FormatDirectRestorePartsReport_NotAllLetGo(
                failed.Count, string.Join("; ", failed.Select(outcome => $"'{Path.Combine(root, outcome.Name)}': {outcome.Problem}"))));
        }
    }

    /// <summary>
    /// What a letting go of every destination's parts did: how many went and
    /// what they held, how many a run under way kept, and how many stay
    /// because their run began within <paramref name="olderThanDays"/> days.
    /// </summary>
    internal static string LetGoSummary(int letGo, long held, int kept, int? olderThanDays, int younger)
    {
        var bytes = RestoreSpace.Bytes((ulong)held);
        string?[] clauses =
        [
            letGo == 1
                ? Strings.FormatDirectRestorePartsReport_LetGoOne(bytes)
                : Strings.FormatDirectRestorePartsReport_LetGo(OperationGateway.Count(letGo), bytes),
            kept switch
            {
                0 => null,
                1 => Strings.DirectRestorePartsReport_KeptOne,
                _ => Strings.FormatDirectRestorePartsReport_Kept(OperationGateway.Count(kept)),
            },
            olderThanDays is { } within && younger > 0
                ? younger == 1
                    ? Strings.FormatDirectRestorePartsReport_StaysOne(OlderThanDays.Days(within))
                    : Strings.FormatDirectRestorePartsReport_Stay(OperationGateway.Count(younger), OlderThanDays.Days(within))
                : null,
        ];
        return string.Join("; ", clauses.OfType<string>());
    }

    private static string LetGoLine(string parts, long held) =>
        Strings.FormatDirectRestorePartsReport_PartsLetGo(parts, RestoreSpace.Bytes((ulong)held));

    /// <summary>A destination left unfinished, as a person chooses whether to resume it or let it go.</summary>
    internal static string Describe(KeptDirectRestoreParts kept)
    {
        var holding = kept.Held > 0
            ? Strings.FormatDirectRestorePartsReport_Holding(RestoreSpace.Bytes((ulong)kept.Held))
            : null;
        var underWay = kept.UnderWay ? Strings.DirectRestorePartsReport_UnderWay : null;
        if (kept.Run is not { } run)
        {
            string?[] unaccounted = [holding ?? Strings.DirectRestorePartsReport_HoldingNothing, Strings.DirectRestorePartsReport_RunNotKept, underWay];
            return $"{kept.Name}  {string.Join("; ", unaccounted.OfType<string>())}";
        }

        var began = DateTimeOffset.FromUnixTimeMilliseconds((long)run.BeganAt).UtcDateTime
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var to = run.OutputDirectory ?? Strings.DirectRestorePartsReport_ToWhereItsFilesCameFrom;
        string?[] clauses =
        [
            run.Set is { } set
                ? Strings.FormatDirectRestorePartsReport_PartsOfSet(kept.Name, run.SnapshotId, set, to)
                : Strings.FormatDirectRestorePartsReport_Parts(kept.Name, run.SnapshotId, to),
            run.Existing is { } existing ? Strings.FormatDirectRestorePartsReport_Existing(existing) : null,
            Strings.FormatDirectRestorePartsReport_Begun(began),
            holding,
        ];
        var line = string.Join(", ", clauses.OfType<string>());
        return underWay is null ? line : $"{line}; {underWay}";
    }
}
