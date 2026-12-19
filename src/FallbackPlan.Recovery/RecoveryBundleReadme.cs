using System.Globalization;
using System.Text;

namespace FallbackPlan.Recovery;

/// <summary>
/// The README a diagnostic bundle carries: what each of its entries holds,
/// and what it never holds, for whoever is helping to read beside them.
/// </summary>
internal static class RecoveryBundleReadme
{
    /// <param name="run">The run the bundle describes.</param>
    /// <param name="createdAt">When the bundle was made.</param>
    /// <returns>The README's text.</returns>
    internal static string Of(RecoveryRun run, DateTimeOffset createdAt)
    {
        var text = new StringBuilder();
        text.AppendLine("FallbackPlan recovery tool diagnostic bundle");
        text.AppendLine(CultureInfo.InvariantCulture, $"Made {createdAt.UtcDateTime:u} by {RecoveryBundle.ToolVersion}.");
        text.AppendLine();
        text.AppendLine("This describes one run of the standalone recovery tool, so that whoever is helping can");
        text.AppendLine("see what the archive said and where the run stopped without being sent the archive:");
        text.AppendLine();
        text.AppendLine("  run.json        the verb, the options it was given, the exit code, and why it stopped");
        text.AppendLine("  archive.json    what the archive's descriptor said, whether the passphrase reproduced its");
        text.AppendLine("                  keys, and which blobs did not open");
        text.AppendLine("  snapshots.json  the snapshots the archive lists, when the run listed them");
        text.AppendLine("  restore.json    what a restore did, every file it could not restore, and how many");
        text.AppendLine("                  files and folders did not get each captured attribute back, when one ran");
        text.AppendLine("  environment.json  the tool's version, the runtime and the operating system");
        text.AppendLine();
        text.AppendLine("It never holds the passphrase or the name of the variable holding it, any key, the");
        text.AppendLine("archive's salt or sealing public key (the same in every archive an installation writes),");
        text.AppendLine("the archive's recorded creator, or the machine's name. Identifiers are shortened to a");
        text.AppendLine("prefix: enough to tell two apart, not enough to follow one between stores.");
        text.AppendLine();

        if (run.IncludePaths)
        {
            text.AppendLine("Paths are INCLUDED, because the person who made it asked for them. The archive's");
            text.AppendLine("location, the output folder, the names of files that could not be restored, and the");
            text.AppendLine("text of errors appear as written. Paths can say more about a person than their files do.");
        }
        else
        {
            text.AppendLine("Paths are left out: each appears as a short digest, path#xxxxxxxx, which tells two");
            text.AppendLine("apart without saying either. The text of errors is withheld, because it often repeats a");
            text.AppendLine("path. The person who made it can make one with --include-paths if paths are needed.");
        }

        return text.ToString();
    }
}
