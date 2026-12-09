using FallbackPlan.Application;
using FallbackPlan.Repository;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a build from before ADR-0233 left behind for a set that staged: the
/// set's backups in a staging archive under the archives root, made from the
/// installation's credential as that build's service made it, and, where
/// that build's sync had reached a local path, a copy of the archive there
/// and the ledger's word that it holds a full backup. This build stages
/// nothing (ADR-0233 §1), so a test of how a staging set is converted,
/// drained and retired stands the archive up here, backing the configured set
/// up into it through the command-line tool's direct mode.
/// </summary>
internal static class OlderBuildStaging
{
    /// <summary>
    /// Backs the configured "docs" set up into its staging archive, creating
    /// the archive at the first call. The configuration must name the set.
    /// </summary>
    /// <param name="harness">The installation.</param>
    /// <returns>Each blob the staging archive then holds, by its key from <c>blobs/</c> on.</returns>
    public static async Task<List<string>> BackUpAsync(HostHarness harness)
    {
        ArgumentNullException.ThrowIfNull(harness);
        await harness.CreateRepositoryAsync();
        var exitCode = await Cli.CliApplication.RunAsync(
        [
            "backup", "--set", "docs",
            "--repo", harness.RepositoryPath, "--passphrase-env", harness.PassphraseVariable,
            "--state", harness.StateDirectory,
        ]);
        Assert.AreEqual(0, exitCode, "the older build's backup did not run");
        return Blobs(harness);
    }

    /// <summary>Each blob the "docs" set's staging archive holds, by its key from <c>blobs/</c> on.</summary>
    /// <param name="harness">The installation.</param>
    public static List<string> Blobs(HostHarness harness)
    {
        ArgumentNullException.ThrowIfNull(harness);
        var blobs = Path.Combine(harness.RepositoryPath, "blobs");
        return Directory.Exists(blobs)
            ? [.. Directory.GetFiles(blobs, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(harness.RepositoryPath, path).Replace('\\', '/'))]
            : [];
    }

    /// <summary>
    /// Copies the "docs" set's staging archive to a local path as that
    /// build's sync left it there: every object, under the archive's
    /// repository id, and the ledger's record of a sync that succeeded.
    /// </summary>
    /// <param name="harness">The installation.</param>
    /// <param name="destinationName">The destination's name in the configuration.</param>
    /// <param name="destinationPath">The local path the set synced to.</param>
    /// <param name="cancellationToken">Cancels the read of the archive's descriptor.</param>
    /// <returns>The copy's root.</returns>
    public static async Task<string> SyncAsync(
        HostHarness harness, string destinationName, string destinationPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(harness);
        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(
            new LocalFileSystemObjectStore(harness.RepositoryPath), cancellationToken);
        var replica = Path.Combine(destinationPath, descriptor.RepositoryId.ToString());
        var objects = 0L;
        foreach (var file in Directory.GetFiles(harness.RepositoryPath, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(replica, Path.GetRelativePath(harness.RepositoryPath, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            objects++;
        }

        DestinationSyncStore.Open(harness.StateDirectory).RecordSuccess(
            harness.DocsSetId, destinationName, objects, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return replica;
    }
}
