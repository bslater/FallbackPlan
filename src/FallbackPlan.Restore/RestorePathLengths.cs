using System.Globalization;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Restore.Resources;

namespace FallbackPlan.Restore;

/// <summary>
/// The whole path each item of a restore is written under where it lands,
/// held to the longest path the platform opens (FR-RST-003; ADR-0170
/// Amendment 10).
/// </summary>
/// <remarks>
/// Where an item lands is the folder the run writes to, then the item's path
/// below it: the output in place; otherwise the run's own quarantine folder
/// under the output, or the folder of the run it continues. A file is written
/// first under a spool name beside it (ADR-0173), so it is held to the longer
/// of the two. The folder is counted as the platform counts it
/// (<see cref="CountsThroughLinks"/>); what the run makes below it holds no
/// link of its own.
/// <para>
/// Where something already stands where an item lands, the policy writes
/// elsewhere too (ADR-0170 Amendment 11): preserved, what stands there is
/// moved aside into the run's own folder of the displaced store under the
/// output; kept beside, the copy lands under a dated name beside it.
/// </para>
/// </remarks>
public static class RestorePathLengths
{
    /// <summary>
    /// The most bytes this platform opens in one path: Linux's and macOS's
    /// path limits, less the terminating zero each counts. Null on Windows,
    /// which opens a path past any length a restore is likely to meet.
    /// </summary>
    public static uint? OfThisPlatform { get; } =
        OperatingSystem.IsLinux() ? 4095u : OperatingSystem.IsMacOS() ? 1023u : null;

    /// <summary>
    /// Whether this platform counts a path against <see cref="OfThisPlatform"/>
    /// with each link in it followed. macOS does: it joins a link's target to
    /// the rest of the path within the one limit. Linux counts the path as it
    /// is written, and follows a link without adding it to that count.
    /// </summary>
    public static bool CountsThroughLinks { get; } = OperatingSystem.IsMacOS();

    /// <summary>
    /// Each item whose whole path where it lands, or the path its policy
    /// writes beside it, would be past the target's
    /// <see cref="RestoreTargetProfile.MaxPathBytes"/>, in the slices' order.
    /// An item whose own path is already past it is the plan's conflict, and
    /// is left out.
    /// </summary>
    /// <param name="slices">The run's slices.</param>
    /// <param name="mode">Where the run lands.</param>
    /// <param name="existing">What the run does about something already where an item lands.</param>
    /// <param name="target">The target, whose limit on a path judges and whose rule for a name gives a copy kept beside its name.</param>
    /// <returns>A conflict for each item, named as the plan names it.</returns>
    public static IReadOnlyList<RestoreConflict> TooLong(
        IReadOnlyList<RestoreSlice> slices, RestoreDestinationMode mode, ExistingDestinationPolicy existing,
        RestoreTargetProfile target)
    {
        ArgumentNullException.ThrowIfNull(slices);
        ArgumentNullException.ThrowIfNull(target);

        if (target.MaxPathBytes is not { } limit)
        {
            return [];
        }

        var spoolBytes = Encoding.UTF8.GetByteCount(RestorePaths.SpoolName(string.Empty, "restore"));

        // Between the output and the item's own path: the displaced store,
        // the run's id, and a separator after each.
        var asideBytes = Encoding.UTF8.GetByteCount(RestoreExecutionOptions.DefaultDisplacedDirectory) + 1
            + RestoreExecutionOptions.RunIdLength + 1;

        // Every date the run may give a copy is as long as today's.
        var mark = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var conflicts = new List<RestoreConflict>();
        foreach (var slice in slices)
        {
            ArgumentNullException.ThrowIfNull(slice);
            var landsInBytes = CountedBytes(LandsIn(slice, mode));
            var root = new DirectoryInfo(slice.OutputDirectory).FullName;
            var outputBytes = CountedBytes(root);
            foreach (var item in slice.Plan.Items)
            {
                var named = slice.LabelPrefix + item.Path;
                if (Encoding.UTF8.GetByteCount(named) > limit)
                {
                    continue;
                }

                var itemBytes = Encoding.UTF8.GetByteCount(item.Path);
                var nameBytes = Encoding.UTF8.GetByteCount(item.Path[(item.Path.LastIndexOf('/') + 1)..]);
                var longest = landsInBytes + itemBytes;
                if (item.Kind == EntryKind.File)
                {
                    longest = Math.Max(longest, landsInBytes + itemBytes - nameBytes + spoolBytes);
                }

                if (longest > limit)
                {
                    conflicts.Add(new RestoreConflict(
                        named,
                        PastTheLimitWhereItLands(longest, limit)));
                    continue;
                }

                if (existing is not (ExistingDestinationPolicy.Preserve or ExistingDestinationPolicy.WriteBeside)
                    || item.Kind is not (EntryKind.File or EntryKind.Symlink)
                    || RestoreSpace.DestinationOf(slice, mode, root, item) is not { } destination)
                {
                    continue;
                }

                // A file meets only a file in its way; a link meets a folder too.
                var folder = item.Kind == EntryKind.Symlink && Directory.Exists(destination);
                if (!folder && !File.Exists(destination))
                {
                    continue;
                }

                if (existing == ExistingDestinationPolicy.Preserve)
                {
                    var aside = outputBytes + asideBytes + itemBytes;
                    if (aside > limit)
                    {
                        conflicts.Add(new RestoreConflict(
                            named,
                            PastTheLimitMovedAside(folder, aside, limit)));
                    }

                    continue;
                }

                // The name the run would take: the dated one, or the first of
                // the longer ones after it that is free. Where none is, the
                // run refuses the copy for that, not for its length.
                if (RestoreExecutor.FreeBesideName(destination, mark, target) is not { } free)
                {
                    continue;
                }

                var beside = landsInBytes + itemBytes - nameBytes + Encoding.UTF8.GetByteCount(Path.GetFileName(free));
                if (beside > limit)
                {
                    conflicts.Add(new RestoreConflict(
                        named,
                        PastTheLimitKeptBeside(beside, limit)));
                }
            }
        }

        return conflicts;
    }

    /// <summary>
    /// How many bytes <paramref name="folder"/> and the separator after it
    /// count for, as this platform counts them. A root such as / already ends
    /// in the separator its items follow.
    /// </summary>
    private static int CountedBytes(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(CountsThroughLinks ? RestorePaths.ThroughLinks(folder) : folder);
        return Encoding.UTF8.GetByteCount(folder) + (Path.EndsInDirectorySeparator(folder) ? 0 : 1);
    }

    /// <summary>The folder <paramref name="slice"/> writes its items under, in full.</summary>
    private static string LandsIn(RestoreSlice slice, RestoreDestinationMode mode)
    {
        var output = new DirectoryInfo(slice.OutputDirectory).FullName;
        return mode == RestoreDestinationMode.InPlace
            ? output
            : slice.ResumedIn is { } resumed
                ? new DirectoryInfo(resumed).FullName
                : Path.Combine(
                    output, RestoreExecutionOptions.DefaultQuarantineDirectory, new string('0', RestoreExecutionOptions.RunIdLength));
    }

    /// <summary>Why an item cannot land: the path it lands under is <paramref name="bytes"/> long, past <paramref name="limit"/>.</summary>
    public static string PastTheLimitWhereItLands(long bytes, long limit) =>
        Strings.FormatRestorePathLengths_WhereItLands(bytes, limit);

    /// <summary>
    /// Why what already stands where an item lands, a folder or a file, cannot
    /// be moved aside: the path it would take is <paramref name="bytes"/> long,
    /// past <paramref name="limit"/>.
    /// </summary>
    public static string PastTheLimitMovedAside(bool folder, long bytes, long limit) => folder
        ? Strings.FormatRestorePathLengths_FolderMovedAside(bytes, limit)
        : Strings.FormatRestorePathLengths_FileMovedAside(bytes, limit);

    /// <summary>Why a copy cannot be kept beside what stands: its path would be <paramref name="bytes"/> long, past <paramref name="limit"/>.</summary>
    public static string PastTheLimitKeptBeside(long bytes, long limit) =>
        Strings.FormatRestorePathLengths_KeptBeside(bytes, limit);
}
