using System.Globalization;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// The records one reading of a change journal took in, and the place it
/// read to, where a reading after it starts (ADR-0187 Amendment 4).
/// </summary>
internal sealed record JournalReading(JournalChanges Changes, long End);

/// <summary>
/// What an answer asks of a volume (ADR-0187): a folder's path by its
/// identity, the folders holding a file's other names, and the journal's
/// records from a place to its end.
/// </summary>
internal interface IJournalVolume
{
    /// <summary>
    /// The path of the folder whose identity is <paramref name="id"/>, as the
    /// volume spells it, or null with the platform's error: why it would not
    /// open, or why its path could not be read once it had.
    /// </summary>
    string? FolderPath(UInt128 id, out int error);

    /// <summary>
    /// The folders holding the names of a file with several: none for a file
    /// with one or one gone, and null, with why, where they cannot be told.
    /// </summary>
    IReadOnlyList<UInt128>? LinkParents(UInt128 file, out string? doubt);

    /// <summary>Every record from <paramref name="from"/> to the journal's end now, or null with why.</summary>
    JournalReading? Read(long from, out string? doubt);

    /// <summary>Waits before the journal is read again.</summary>
    void Pause(TimeSpan pause);
}

/// <summary>
/// How a change journal's answer is made from its readings (ADR-0187 and its
/// Amendment 4): which folders under the roots the first reading names, and
/// whether a folder that could not be found was deleted. It decides from the
/// records and from what each identity opened to, never from the machine,
/// so it is the same everywhere and tested everywhere.
/// </summary>
/// <remarks>
/// The answer is the first reading's. A reading after it is taken only to
/// learn whether a folder the first named, gone as it was found, was
/// deleted; it names nothing. What it alone holds is the next backup's to
/// hear, because that backup asks from a place taken before this answer's
/// first reading (<c>ChangeHints.Plan</c> takes the places first).
/// </remarks>
internal static class JournalAnswer
{
    /// <summary>The most entries one reading names before a walk is the cheaper way to find them.</summary>
    public const int MostEntriesNamed = 200_000;

    /// <summary>How many times the journal is read for one answer, while a folder it named is unfound.</summary>
    /// <remarks>
    /// A folder's deletion is recorded only once the last handle on it
    /// closes, and on a loaded machine a program holding one, as a scanner of
    /// a folder just made may, outlasts a third of a second. The pauses grow
    /// by fifty milliseconds, so nine readings wait 1.8 seconds at most:
    /// still a small part of the walk that doubt costs.
    /// </remarks>
    public const int Readings = 9;

    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorPathNotFound = 3;
    private const int ErrorInvalidParameter = 87;
    private const int ErrorDeletePending = 303;

    /// <summary>
    /// Every folder under <paramref name="roots"/>, each the caller's root and
    /// how the volume spells it, that the records from <paramref name="since"/>
    /// name, or null with why.
    /// </summary>
    public static IReadOnlyList<ChangedFolder>? Find(
        long since, IReadOnlyList<(string Root, string OnVolume)> roots, IJournalVolume volume, out string? doubt)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(volume);
        if (volume.Read(since, out doubt) is not { } first)
        {
            return null;
        }

        var changes = first.Changes;
        if (changes.Folders.Count + changes.Files.Count > MostEntriesNamed)
        {
            doubt = "it names more entries than a walk would cost";
            return null;
        }

        var named = new HashSet<ChangedFolder>();
        var inTheSet = new HashSet<UInt128>();

        // A folder gone, going or refused as it is found, with the error it
        // gave: its deletion may be past the records read.
        var unfound = new SortedDictionary<UInt128, int>();
        string? failure = null;

        // Folders first, so that only a file changed in one of the set's
        // folders is opened to find its other names: a file another program
        // is writing elsewhere on the volume is never held open under it.
        foreach (var folder in changes.Folders.Where(folder => !changes.Gone.Contains(folder)))
        {
            if (!Found(folder, out var path))
            {
                doubt = failure;
                return null;
            }

            if (path is not null && Name(path))
            {
                inTheSet.Add(folder);
            }
        }

        // A file's every name is in a folder its records may not name.
        foreach (var file in changes.FilesIn(inTheSet.Contains).Where(file => !changes.Gone.Contains(file)).ToList())
        {
            if (volume.LinkParents(file, out doubt) is not { } parents)
            {
                return null;
            }

            foreach (var folder in parents.Where(parent => !inTheSet.Contains(parent) && !unfound.ContainsKey(parent)))
            {
                if (!Found(folder, out var path))
                {
                    doubt = failure;
                    return null;
                }

                if (path is not null)
                {
                    Name(path);
                }
            }
        }

        // A folder whose name the records say was removed is gone where it
        // will not open, though no deletion of it may ever be recorded.
        unfound.PassOver(changes.Unnamed);

        // Read on from where the last reading ended, for the deletions alone.
        var end = first.End;
        var left = new List<string>();
        for (var reading = 1; unfound.Count > 0; reading++)
        {
            left.Add(string.Join(' ', unfound.Keys.Select(static folder => folder.ToString("X", CultureInfo.InvariantCulture))));
            if (reading == Readings)
            {
                var (folder, error) = unfound.First();
                doubt = string.Create(
                    CultureInfo.InvariantCulture,
                    $"finding folder {folder:X}: error {error}, and no reading held its deletion; unfound after each of {Readings} readings: {string.Join(" | ", left)}");
                return null;
            }

            volume.Pause(TimeSpan.FromMilliseconds(50 * reading));
            if (volume.Read(end, out doubt) is not { } later)
            {
                return null;
            }

            unfound.PassOver(later.Changes.Gone);
            unfound.PassOver(later.Changes.Unnamed);

            end = later.End;
        }

        doubt = null;
        return [.. named];

        // Whether the folder was found, its path null where it is gone or
        // going; false, with why, where it could not be found otherwise.
        bool Found(UInt128 folder, out string? path)
        {
            path = volume.FolderPath(folder, out var error);
            if (path is not null)
            {
                return true;
            }

            // Opening an entry being deleted is refused as opening one the
            // account may not open is, and the status beneath that tells them
            // apart is not always there to read. A refused folder is held for
            // the readings after, as one gone or going is, and is doubt only
            // where none of them holds its deletion.
            if (GoneOrGoing(error) || error == ErrorAccessDenied)
            {
                unfound.TryAdd(folder, error);
                return true;
            }

            failure = string.Create(CultureInfo.InvariantCulture, $"finding folder {folder:X}: error {error}");
            return false;
        }

        // Whether the folder is in the set: under one of its roots.
        bool Name(string found)
        {
            var path = found.TrimEnd('\\');
            var inside = false;
            foreach (var (root, onVolume) in roots)
            {
                if (string.Equals(path, onVolume, StringComparison.OrdinalIgnoreCase))
                {
                    named.Add(new ChangedFolder(root, string.Empty));
                    inside = true;
                }
                else if (path.Length > onVolume.Length + 1
                    && path.StartsWith(onVolume, StringComparison.OrdinalIgnoreCase)
                    && path[onVolume.Length] == '\\')
                {
                    named.Add(new ChangedFolder(root, path[(onVolume.Length + 1)..].Replace('\\', '/')));
                    inside = true;
                }
            }

            return inside;
        }
    }

    private static void PassOver(this SortedDictionary<UInt128, int> unfound, IReadOnlySet<UInt128> gone)
    {
        foreach (var folder in gone)
        {
            unfound.Remove(folder);
        }
    }

    /// <summary>
    /// Whether an identity that would not open names what is gone or going:
    /// not found, no such path, an identity the volume no longer holds, or a
    /// delete pending.
    /// </summary>
    public static bool GoneOrGoing(int error) =>
        error is ErrorFileNotFound or ErrorPathNotFound or ErrorInvalidParameter or ErrorDeletePending;
}
