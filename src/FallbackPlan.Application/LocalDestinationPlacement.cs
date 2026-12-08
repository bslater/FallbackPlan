using Bodu;

namespace FallbackPlan.Application;

/// <summary>How a local destination fails the placement condition (ADR-0051, ADR-0233 §5).</summary>
public enum PlacementFinding
{
    /// <summary>It sits on a root's volume.</summary>
    SameVolume,

    /// <summary>Its volume is not a root's, but it shares a physical disk with one.</summary>
    SamePhysicalDisk,

    /// <summary>No probe can establish the physical disks it is on, as for a network share or a virtual disk.</summary>
    DisksNotEstablished,
}

/// <summary>
/// What a placement judgement found: how the destination fails, and the
/// first root it fails against.
/// </summary>
/// <param name="Finding">How it fails.</param>
/// <param name="Root">
/// The set root the destination conflicts with; null for
/// <see cref="PlacementFinding.DisksNotEstablished"/>, which is the
/// destination's own.
/// </param>
public sealed record PlacementConflict(PlacementFinding Finding, string? Root);

/// <summary>A placement judgement's answer.</summary>
/// <param name="Conflict">The destination's failure, or null when the placement is acceptable.</param>
/// <param name="RootsNotCompared">
/// The roots whose physical disks could not be established, so were judged
/// by volume alone. The answer says so (ADR-0233 §5).
/// </param>
public sealed record PlacementJudgement(PlacementConflict? Conflict, IReadOnlyList<string> RootsNotCompared);

/// <summary>
/// The condition of choosing a local destination (ADR-0051, FR-DEST-017): a
/// backup on the drive the source lives on dies with it, so a local-path
/// destination must sit on a different volume than every root, on physical
/// disks the platform can name, none of them a root's (ADR-0233 §5). Judged
/// purely with the platform probes injected; the command boundary supplies
/// the real ones and composes the refusal.
/// </summary>
public static class LocalDestinationPlacement
{
    /// <summary>Judges one destination path against a set's roots.</summary>
    /// <param name="roots">The set's root paths.</param>
    /// <param name="destinationPath">The local-path destination's directory.</param>
    /// <param name="volumeIdOf">The volume a path sits on, or null when the platform will not say.</param>
    /// <param name="diskIdOf">The physical drives behind a path's volume, all of them for a volume over several, or null when they cannot be established — a virtual disk, a network mount.</param>
    /// <returns>The first conflict, if any, and the roots judged by volume alone.</returns>
    /// <remarks>
    /// A destination's unknown answer refuses, because a drive that cannot
    /// be named cannot be shown to be apart from the roots'. A root's does
    /// not: a root on a network share is still backed up, and is judged by
    /// its volume. Same volume is judged first, as the sharper finding a
    /// person can act on.
    /// </remarks>
    public static PlacementJudgement Judge(
        IReadOnlyList<string> roots,
        string destinationPath,
        Func<string, ulong?> volumeIdOf,
        Func<string, IReadOnlyCollection<string>?> diskIdOf)
    {
        ThrowHelper.ThrowIfNull(roots);
        ThrowHelper.ThrowIfNullOrWhiteSpace(destinationPath);
        ThrowHelper.ThrowIfNull(volumeIdOf);
        ThrowHelper.ThrowIfNull(diskIdOf);

        var judged = roots.Where(root => !string.IsNullOrWhiteSpace(root)).ToList();

        if (volumeIdOf(destinationPath) is { } destinationVolume
            && judged.FirstOrDefault(root => volumeIdOf(root) == destinationVolume) is { } sharing)
        {
            return new PlacementJudgement(new PlacementConflict(PlacementFinding.SameVolume, sharing), []);
        }

        if (diskIdOf(destinationPath) is not { } destinationDisk)
        {
            return new PlacementJudgement(new PlacementConflict(PlacementFinding.DisksNotEstablished, null), []);
        }

        PlacementConflict? conflict = null;
        List<string> notCompared = [];
        foreach (var root in judged)
        {
            if (diskIdOf(root) is not { } rootDisk)
            {
                notCompared.Add(root);
                continue;
            }

            // A volume over several drives dies with any of them (ADR-0233 §5).
            if (conflict is null && destinationDisk.Intersect(rootDisk, StringComparer.Ordinal).Any())
            {
                conflict = new PlacementConflict(PlacementFinding.SamePhysicalDisk, root);
            }
        }

        return new PlacementJudgement(conflict, notCompared);
    }
}
