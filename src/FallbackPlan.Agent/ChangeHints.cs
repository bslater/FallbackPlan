using System.Text;
using System.Text.Json;
using Bodu;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;

namespace FallbackPlan.Agent;

/// <summary>
/// What a set's last backup kept for the next (ADR-0188): which backup it
/// was, when the set was last walked in full, and where the change journal
/// stood for each of the set's folders before that backup walked.
/// </summary>
internal sealed record KeptJournalPlaces(
    string SnapshotId, ulong LastFullWalk, IReadOnlyList<(string Root, JournalPosition Place)> Places)
{
    /// <summary>
    /// Whether that backup's snapshot may lack an online-only file the set
    /// left to its provider (ADR-0195): one left there, or in a backup before
    /// it that walked in full, with every backup since told what changed.
    /// </summary>
    public bool LeftOnlineOnly { get; init; }
}

/// <summary>
/// What one backup is told, and what it will keep (ADR-0188): the folders
/// that changed since the set's last backup, or null to walk in full; where
/// the journal stood for each folder before this walk, or null where it
/// keeps none for one; and when the set was last walked in full.
/// </summary>
internal sealed record ChangeHintPlan(
    IReadOnlyCollection<string>? ChangedFolders,
    IReadOnlyList<(string Root, JournalPosition Place)>? Places,
    ulong? LastFullWalk)
{
    /// <summary>
    /// Whether the last backup's snapshot may lack an online-only file the set
    /// left (ADR-0195), as that backup kept it. A backup told what changed
    /// carries it on.
    /// </summary>
    public bool LeftOnlineOnly { get; init; }
}

/// <summary>
/// What changed since a set's last backup, as its next backup will be told
/// (ADR-0192): the folders named, as the snapshot spells them, or null with
/// why it will walk in full instead.
/// </summary>
internal sealed record ChangesSinceLast(HashSet<string>? Folders, string? WalksInFullBecause)
{
    /// <summary>A next backup that walks every folder, for the reason given.</summary>
    public static ChangesSinceLast WalksInFull(string because) => new(null, because);
}

/// <summary>
/// How the service tells a backup what changed since the set's last one,
/// from the change journal (ADR-0188). Every doubt walks in full.
/// </summary>
internal static class ChangeHints
{
    /// <summary>
    /// What a backup of <paramref name="set"/> is told, and where the journal
    /// stands now for each of its folders. The places are taken first, before
    /// the walk, so what changes while it walks is the next backup's to hear.
    /// <paramref name="now"/> is a wall-clock time, as a schedule's is.
    /// </summary>
    public static ChangeHintPlan Plan(
        IChangeJournal? journal, KeptJournalPlaces? kept, BackupSetConfiguration set,
        ReadOnlyMemory<byte>? prior, DateTimeOffset now, bool full)
    {
        ThrowHelper.ThrowIfNull(set);
        if (journal is null)
        {
            return new ChangeHintPlan(null, null, null);
        }

        var roots = SetChangeScan.ScanRootsOf(set);
        List<(string Root, JournalPosition Place)>? places = [];
        foreach (var root in roots)
        {
            if (journal.PositionOf(root.Path) is not { } place)
            {
                places = null;
                break;
            }

            places.Add((root.Path, place));
        }

        var changed = full ? null : WhatChanged(journal, kept, set, prior, now).Folders;
        return new ChangeHintPlan(changed, places, kept?.LastFullWalk) { LeftOnlineOnly = kept?.LeftOnlineOnly ?? false };
    }

    /// <summary>
    /// The folders that changed since the set's last backup, as its next
    /// backup will be told them, or why that backup will walk in full, in
    /// words for a person (ADR-0192): the set has no backup, the places kept
    /// are none or another backup's, the set no longer leaves online-only files
    /// its last snapshot may lack (ADR-0195), a full walk is due, the set's
    /// folders are not the ones kept, or the journal cannot say for one. It
    /// moves no place.
    /// </summary>
    public static ChangesSinceLast WhatChanged(
        IChangeJournal journal, KeptJournalPlaces? kept, BackupSetConfiguration set,
        ReadOnlyMemory<byte>? prior, DateTimeOffset now)
    {
        ThrowHelper.ThrowIfNull(journal);
        ThrowHelper.ThrowIfNull(set);
        if (prior is not { } priorId)
        {
            return ChangesSinceLast.WalksInFull("the set has no backup yet");
        }

        if (kept is null)
        {
            return ChangesSinceLast.WalksInFull("its last backup kept no place in the change journal");
        }

        if (!string.Equals(kept.SnapshotId, Convert.ToHexStringLower(priorId.Span), StringComparison.Ordinal))
        {
            return ChangesSinceLast.WalksInFull("the places kept in the change journal are another backup's");
        }

        // A file left earlier, and unchanged since, is in no folder the
        // journal will name.
        if (kept.LeftOnlineOnly && !set.LeaveOnlineOnly)
        {
            return ChangesSinceLast.WalksInFull("it left online-only files to their provider, and no longer does");
        }

        if (FullWalkDue(set.FullWalk, kept.LastFullWalk, now))
        {
            return ChangesSinceLast.WalksInFull("its full walk is due");
        }

        var roots = SetChangeScan.ScanRootsOf(set);
        if (!kept.Places.Select(place => place.Root).SequenceEqual(roots.Select(root => root.Path), StringComparer.Ordinal))
        {
            return ChangesSinceLast.WalksInFull("its folders changed since its last backup");
        }

        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (root, place) in kept.Places)
        {
            if (journal.ChangedSince(place, [root]) is not { } named)
            {
                return ChangesSinceLast.WalksInFull("the change journal cannot say what changed");
            }

            foreach (var folder in named)
            {
                changed.Add(SnapshotPath(roots, folder));
            }
        }

        return new ChangesSinceLast(changed, null);
    }

    /// <summary>
    /// What a backup that published <paramref name="snapshotId"/> keeps for
    /// the next, or null where it found no place for one of its folders.
    /// <paramref name="leftOnlineOnly"/> is whether it left any online-only
    /// file to its provider (ADR-0195).
    /// </summary>
    public static KeptJournalPlaces? Kept(ChangeHintPlan plan, ReadOnlySpan<byte> snapshotId, ulong nowMs, bool leftOnlineOnly)
    {
        ThrowHelper.ThrowIfNull(plan);
        return plan.Places is { } places
            ? new KeptJournalPlaces(
                Convert.ToHexStringLower(snapshotId),
                plan.ChangedFolders is null || plan.LastFullWalk is not { } last ? nowMs : last,
                places)
            {
                // A backup told what changed walked only that, so a file the
                // last one left may still be missing from this one.
                LeftOnlineOnly = leftOnlineOnly || (plan.ChangedFolders is not null && plan.LeftOnlineOnly),
            }
            : null;
    }

    /// <summary>
    /// Whether a set's full walk is due at <paramref name="now"/>, a
    /// wall-clock time, given when it was last walked in full (ADR-0189): its
    /// own schedule says, or a week after the last where it names none. It is
    /// due wherever that cannot be told: a schedule that does not read, or a
    /// clock behind the last full walk.
    /// </summary>
    public static bool FullWalkDue(string? fullWalk, ulong lastFullWalk, DateTimeOffset now) =>
        FullWalkSchedule(fullWalk, lastFullWalk, now) is not { } schedule
        || schedule.IsDue(Local(lastFullWalk), now);

    /// <summary>
    /// Whether a set's full walk starts a backup of its own at
    /// <paramref name="now"/>, a wall-clock time (ADR-0189 Amendment 6): its
    /// schedule says it is due from <paramref name="lastFullWalk"/>, and no
    /// backup of the set has begun since it fell due.
    /// <paramref name="lastBegun"/> is when the set's latest backup began, if
    /// one has. A full walk that cannot be told when it falls due starts none,
    /// since it would be due at every pass; every backup of such a set walks
    /// in full instead.
    /// </summary>
    public static bool FullWalkStartsBackup(string? fullWalk, ulong lastFullWalk, ulong? lastBegun, DateTimeOffset now)
    {
        if (FullWalkSchedule(fullWalk, lastFullWalk, now) is not { } schedule
            || !schedule.IsDue(Local(lastFullWalk), now))
        {
            return false;
        }

        // Once due, a full walk stays due until one is recorded, so a backup
        // that began where it was already due began since it fell due. That
        // backup walked in full or ended without publishing, and the set's
        // next backup walks in full either way: one run each time it falls
        // due, however that run ends. A backup begun before the last full walk
        // is older than anything this counts.
        return lastBegun is not { } begun
            || begun < lastFullWalk
            || !schedule.IsDue(Local(lastFullWalk), Local(begun));
    }

    /// <summary>
    /// When a set's next full walk falls due, given when it was last walked in
    /// full (ADR-0189 Amendment 2): the first time <see cref="FullWalkDue"/>
    /// says it is. Once it is due, or where that cannot be told,
    /// <paramref name="now"/>.
    /// </summary>
    public static DateTimeOffset NextFullWalk(string? fullWalk, ulong lastFullWalk, DateTimeOffset now) =>
        FullWalkSchedule(fullWalk, lastFullWalk, now) is { } schedule
            ? schedule.NextRun(Local(lastFullWalk), now)
            : now;

    /// <summary>
    /// The schedule a set's full walk is judged by: its own, or
    /// <see cref="BackupSetConfiguration.DefaultFullWalk"/> where it names none. Null where it cannot be told when the walk falls due: a
    /// schedule that does not read, or a clock behind the last full walk.
    /// </summary>
    private static Schedule? FullWalkSchedule(string? fullWalk, ulong lastFullWalk, DateTimeOffset now)
    {
        if (now.ToUnixTimeMilliseconds() < 0 || (ulong)now.ToUnixTimeMilliseconds() < lastFullWalk)
        {
            return null;
        }

        try
        {
            return Schedule.TryParse(
                string.IsNullOrWhiteSpace(fullWalk) ? BackupSetConfiguration.DefaultFullWalk : fullWalk,
                out var schedule, out _)
                ? schedule
                : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// A time the service recorded, the last full walk or a backup's start,
    /// in the frame the set's own schedule is judged in
    /// (JobStateStore.ScheduleAnchor).
    /// </summary>
    private static DateTimeOffset Local(ulong recorded) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)recorded).ToLocalTime();

    /// <summary>Every folder <paramref name="sets"/> name, as each set spells it.</summary>
    internal static IReadOnlyCollection<string> FoldersOf(IEnumerable<BackupSetConfiguration> sets) =>
        [.. sets.SelectMany(set => set.Roots).Select(root => root.Path)];

    /// <summary>
    /// A folder the journal named, as the snapshot spells it: its path below
    /// its root, after the root's label in a set of several folders.
    /// </summary>
    internal static string SnapshotPath(IReadOnlyList<ScanRoot> roots, ChangedFolder folder)
    {
        ThrowHelper.ThrowIfNull(roots);
        ThrowHelper.ThrowIfNull(folder);
        if (roots.Count == 1)
        {
            return folder.Path;
        }

        var label = roots.First(root => string.Equals(root.Path, folder.Root, StringComparison.Ordinal)).Label
            ?? throw new ArgumentException(Strings.ChangeHints_SeveralFoldersNeedLabels, nameof(roots));
        return folder.Path.Length == 0 ? label : label + "/" + folder.Path;
    }
}

/// <summary>
/// Where each set's last backup kept its journal places (ADR-0188): one file
/// per set under <c>&lt;state&gt;/change-journal/</c>, by the set's id,
/// replaced atomically. A file that does not read is no place, and the next
/// backup walks in full, which is all a lost place costs.
/// </summary>
internal sealed class JournalPlaceStore(string stateDirectory)
{
    private string Root => Path.Combine(stateDirectory, "change-journal");

    /// <summary>What the set's last backup kept, or null where it kept nothing that reads.</summary>
    public KeptJournalPlaces? Read(string setId)
    {
        var path = PathFor(setId);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(AtomicFile.ReadAllText(path));
            var root = document.RootElement;
            return new KeptJournalPlaces(
                root.GetProperty("snapshot").GetString() ?? throw new FormatException(Strings.JournalPlaceStore_NoSnapshot),
                root.GetProperty("lastFullWalk").GetUInt64(),
                [.. root.GetProperty("places").EnumerateArray().Select(static place => (
                    place.GetProperty("root").GetString() ?? throw new FormatException(Strings.JournalPlaceStore_NoRoot),
                    new JournalPosition(
                        place.GetProperty("volume").GetString() ?? throw new FormatException(Strings.JournalPlaceStore_NoVolume),
                        place.GetProperty("journal").GetUInt64(),
                        place.GetProperty("usn").GetInt64())))])
            {
                // Absent from what was kept before it was said (ADR-0195).
                LeftOnlineOnly = root.TryGetProperty("leftOnlineOnly", out var left) && left.GetBoolean(),
            };
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Keeps what a backup leaves the next, or lets go of what an earlier one kept where it leaves nothing.</summary>
    public void Keep(string setId, KeptJournalPlaces? kept)
    {
        var path = PathFor(setId);
        if (kept is null)
        {
            File.Delete(path);
            return;
        }

        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("snapshot", kept.SnapshotId);
            writer.WriteNumber("lastFullWalk", kept.LastFullWalk);
            if (kept.LeftOnlineOnly)
            {
                writer.WriteBoolean("leftOnlineOnly", true);
            }

            writer.WriteStartArray("places");
            foreach (var (root, place) in kept.Places)
            {
                writer.WriteStartObject();
                writer.WriteString("root", root);
                writer.WriteString("volume", place.Volume);
                writer.WriteNumber("journal", place.JournalId);
                writer.WriteNumber("usn", place.Usn);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        AtomicFile.WriteAllText(path, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    /// <summary>
    /// Lets go of what every set but <paramref name="setIds"/> kept: a set no
    /// longer configured, whose places name a backup no set holds
    /// (ADR-0188 Amendment 1). Only a file named for a set is a set's.
    /// </summary>
    /// <param name="setIds">The sets still configured.</param>
    public void LetGoOfAllBut(IEnumerable<string> setIds)
    {
        ThrowHelper.ThrowIfNull(setIds);
        if (!Directory.Exists(Root))
        {
            return;
        }

        var configured = new HashSet<string>(setIds.Select(id => id.ToLowerInvariant()), StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Root, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (id.Length == 32 && id.All(Uri.IsHexDigit) && !configured.Contains(id.ToLowerInvariant()))
            {
                File.Delete(file);
            }
        }
    }

    private string PathFor(string setId)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(setId);
        if (setId.Length != 32 || !setId.All(Uri.IsHexDigit))
        {
            throw new ArgumentException(Strings.FormatJournalPlaceStore_SetIdNotHex(setId), nameof(setId));
        }

        return Path.Combine(Root, $"{setId.ToLowerInvariant()}.json");
    }
}
