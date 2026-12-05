using System.Text;
using FallbackPlan.Domain;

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
    /// Each item whose whole path where it lands would be past
    /// <paramref name="maxPathBytes"/>, in the slices' order. An item whose
    /// own path is already past it is the plan's conflict, and is left out.
    /// </summary>
    /// <param name="slices">The run's slices.</param>
    /// <param name="mode">Where the run lands.</param>
    /// <param name="maxPathBytes">The most bytes the target opens in one path; null judges nothing.</param>
    /// <returns>A conflict for each item, named as the plan names it.</returns>
    public static IReadOnlyList<RestoreConflict> TooLong(
        IReadOnlyList<RestoreSlice> slices, RestoreDestinationMode mode, uint? maxPathBytes)
    {
        ArgumentNullException.ThrowIfNull(slices);

        if (maxPathBytes is not { } limit)
        {
            return [];
        }

        var spoolBytes = Encoding.UTF8.GetByteCount(RestorePaths.SpoolName(string.Empty, "restore"));
        var conflicts = new List<RestoreConflict>();
        foreach (var slice in slices)
        {
            ArgumentNullException.ThrowIfNull(slice);
            // A root such as / already ends in the separator its items follow.
            var landsIn = LandsIn(slice, mode);
            landsIn = Path.TrimEndingDirectorySeparator(CountsThroughLinks ? RestorePaths.ThroughLinks(landsIn) : landsIn);
            var landsInBytes = Encoding.UTF8.GetByteCount(landsIn) + (Path.EndsInDirectorySeparator(landsIn) ? 0 : 1);
            foreach (var item in slice.Plan.Items)
            {
                var named = slice.LabelPrefix + item.Path;
                if (Encoding.UTF8.GetByteCount(named) > limit)
                {
                    continue;
                }

                var itemBytes = Encoding.UTF8.GetByteCount(item.Path);
                var longest = landsInBytes + itemBytes;
                if (item.Kind == EntryKind.File)
                {
                    var nameBytes = Encoding.UTF8.GetByteCount(item.Path[(item.Path.LastIndexOf('/') + 1)..]);
                    longest = Math.Max(longest, landsInBytes + itemBytes - nameBytes + spoolBytes);
                }

                if (longest > limit)
                {
                    conflicts.Add(new RestoreConflict(
                        named,
                        $"Where it lands the restore writes it under a path of {longest} bytes, past the {limit} bytes "
                        + "this platform opens in one path."));
                }
            }
        }

        return conflicts;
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
}
