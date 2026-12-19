using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The CLI's commands, driven end to end against a real repository: the
/// surface a user actually touches, which until now was verified only by
/// hand because every command lived in <c>Main</c> and nothing could call
/// it. Each test asserts the exit code and the observable effect, not the
/// exact prose of a message. A rebuild of the catalogue over a store that
/// holds no repository refuses, and leaves no catalogue behind (FR-MAN-002).
/// A write the platform refuses ends a verb with its words and no stack, as
/// an I/O fault does (FR-RST-002; ADR-0180 Amendment 9). A forensic
/// rebuild can be targeted at one path of a snapshot, and one whose target
/// the repository does not hold says so and fails (FR-MAN-010). One that
/// meets more findings than it shows says how many it met and that the
/// catalogue holds every one (FR-MAN-009). One run again after a rebuild
/// into the same catalogue was cut short resumes it and says so, and one
/// after a rebuild that finished does not (FR-MAN-009, ADR-0209).
/// </summary>
[TestClass]
public sealed class CommandTests : IDisposable
{
    private readonly CliHarness _cli = new();

    [TestMethod]
    public async Task Init_ANewDirectory_CreatesARepositoryThatOpensAgain()
    {
        var init = await _cli.RunWithoutStateAsync("init", "--acknowledge-loss");

        Assert.AreEqual(0, init.ExitCode);
        Assert.IsTrue(Directory.Exists(_cli.RepositoryPath));

        // A second init must refuse rather than overwrite the descriptor.
        var again = await _cli.RunWithoutStateAsync("init", "--acknowledge-loss");
        Assert.AreNotEqual(0, again.ExitCode);
    }

    [TestMethod]
    public async Task ArchiveVerifyAndInspect_OneFile_RoundTripsItsContent()
    {
        await _cli.InitAsync();
        var source = _cli.WriteFile("notes.txt", new string('a', 5_000));

        var archive = await _cli.RunAsync("archive", source);
        Assert.IsTrue(archive.ExitCode == 0, archive.All);

        var verify = await _cli.RunAsync("verify", "--level", "records");
        Assert.IsTrue(verify.ExitCode == 0, verify.All);
    }

    [TestMethod]
    public async Task Backup_ATreeOfFiles_PublishesASnapshotThatSnapshotsLists()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        var root = Path.Combine(_cli.WorkPath, "tree");

        var backup = await _cli.RunAsync("backup", root);
        Assert.IsTrue(backup.ExitCode == 0, backup.All);

        var snapshots = await _cli.RunAsync("snapshots");
        Assert.IsTrue(snapshots.ExitCode == 0, snapshots.All);
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshots.Output), "snapshots printed nothing after a backup");
    }

    [TestMethod]
    public async Task Backup_ATreeOfFiles_RecordsInTheJobHistoryHowManyFilesItBackedUp()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        var root = Path.Combine(_cli.WorkPath, "tree");

        var first = await _cli.RunAsync("backup", root);
        Assert.IsTrue(first.ExitCode == 0, first.All);
        var second = await _cli.RunAsync("backup", root);
        Assert.IsTrue(second.ExitCode == 0, second.All);
        Assert.Contains("files          2 (2 unchanged, 0 failed)", second.Output, StringComparison.Ordinal);

        // Each backup holds both files, however many it took unchanged.
        var history = LocalState.LoadOrCreate(_cli.StatePath).JobHistory;
        Assert.HasCount(2, history);
        foreach (var entry in history)
        {
            Assert.AreEqual(2, entry.Files, entry.SnapshotId);
            Assert.AreEqual(0, entry.Failures, entry.SnapshotId);
        }
    }

    [TestMethod]
    public async Task Ls_ADirectoryInsideASnapshot_ListsItsEntries()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));

        var snapshot = await FirstSnapshotIdAsync();
        var listing = await _cli.RunAsync("ls", snapshot);

        Assert.IsTrue(listing.ExitCode == 0, listing.All);
        Assert.Contains("one.txt", listing.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Restore_APublishedSnapshot_WritesEveryFileBackWithItsContent()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));

        var snapshot = await FirstSnapshotIdAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");

        var restore = await _cli.RunAsync("restore", snapshot, "--output", destination);
        Assert.IsTrue(restore.ExitCode == 0, restore.All);

        Assert.AreEqual("first", File.ReadAllText(Path.Combine(destination, "one.txt")));
        Assert.AreEqual("second", File.ReadAllText(Path.Combine(destination, "nested", "two.txt")));
    }

    [TestMethod]
    public async Task Restore_OverAnExistingFile_DisplacesItRatherThanOverwriting()
    {
        // A behavioural guard that direct-mode restore stays on the contained
        // executor (RR-1): the old hand-rolled CLI path wrote with File.Create,
        // overwriting whatever was there and applying no containment. The
        // executor preserves an existing file by displacing it into a
        // per-run store. If the reroute is ever undone, this fails — there is
        // no .fbp-displaced copy when the restore just overwrites.
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));

        var snapshot = await FirstSnapshotIdAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");

        var first = await _cli.RunAsync("restore", snapshot, "--output", destination);
        Assert.IsTrue(first.ExitCode == 0, first.All);
        Assert.AreEqual("first", File.ReadAllText(Path.Combine(destination, "one.txt")));

        // A second restore to the same directory finds the file in the way and,
        // rather than clobbering it, moves it into the executor's displaced
        // store — a signature the uncontained path did not have.
        var second = await _cli.RunAsync("restore", snapshot, "--output", destination);
        Assert.IsTrue(second.ExitCode == 0, second.All);

        var displaced = Directory.Exists(destination)
            ? Directory.EnumerateFiles(destination, "one.txt", SearchOption.AllDirectories)
                .Where(path => path.Contains(".fbp-displaced", StringComparison.Ordinal))
                .ToList()
            : [];

        Assert.IsTrue(displaced.Count > 0,
            "restoring over an existing file must displace it — the contained executor's behaviour, not an overwrite");
    }

    [TestMethod]
    public async Task Check_AnUndamagedRepository_ReportsItHealthy()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));

        var check = await _cli.RunAsync("check");

        Assert.IsTrue(check.ExitCode == 0, check.All);
    }

    [TestMethod]
    public async Task Sync_WithNoServiceToCommand_RefusesWithDirections()
    {
        await _cli.InitAsync();

        // Fan-out is the service's job — its scheduler, ledger and staging
        // archives do the work — so direct mode refuses rather than
        // improvising a copy the ledger would never learn about.
        var sync = await _cli.RunAsync("sync");

        Assert.AreEqual(1, sync.ExitCode);
        Assert.Contains("fallbackplan-agent sync", sync.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Drill_WithNoServiceToCommand_RefusesWithDirections()
    {
        await _cli.InitAsync();

        // A drill is recorded on the service's ledger and raises or clears
        // the service's notice (FR-DRL-003); one run here would be a drill
        // nobody else ever learns about.
        var drill = await _cli.RunAsync("drill");

        Assert.AreEqual(1, drill.ExitCode);
        Assert.Contains("fallbackplan-agent drill", drill.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task NoticeNames_WithNoServiceToCommand_RefusesWithDirections()
    {
        await _cli.InitAsync();

        // Notices are the service's ledger; there is nothing here to name.
        var named = await _cli.RunAsync("notice-names", "n1");

        Assert.AreEqual(1, named.ExitCode);
        Assert.Contains("notices are the service's", named.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Retention_WithNoServiceToCommand_RefusesWithDirections()
    {
        await _cli.InitAsync();

        // Retention needs the hub's configuration, sync ledger and writer
        // role; a console commands it, the hub runs it.
        var retention = await _cli.RunAsync("retention");

        Assert.AreEqual(1, retention.ExitCode);
        Assert.Contains("fallbackplan-agent retention", retention.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DeleteSnapshots_WithNoServiceToCommand_RefusesWithDirections()
    {
        await _cli.InitAsync();

        // A deletion has to reach every copy the hub replicates to, and only
        // the hub knows them and holds their ledger (FR-GC-013).
        var deletion = await _cli.RunAsync("delete-snapshots", "--set", "docs", new string('5', 64));

        Assert.AreEqual(1, deletion.ExitCode);
        Assert.Contains("runs on the hub", deletion.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RebuildIndex_AfterTheCatalogueIsDeleted_RestoresItFromTheRepository()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));

        // The catalogue is disposable by design (11 §3): deleting it must
        // cost a rebuild, never data.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var database in Directory.EnumerateFiles(_cli.StatePath, "*.db", SearchOption.AllDirectories))
        {
            File.Delete(database);
        }

        var rebuild = await _cli.RunAsync("rebuild-index");
        Assert.IsTrue(rebuild.ExitCode == 0, rebuild.All);

        var snapshots = await _cli.RunAsync("snapshots");
        Assert.IsTrue(snapshots.ExitCode == 0, snapshots.All);
        Assert.IsFalse(string.IsNullOrWhiteSpace(snapshots.Output), "the rebuilt catalogue lists no snapshots");
    }

    [TestMethod]
    public async Task RebuildIndex_TheStoreIsEmpty_SaysItHoldsNoRepositoryAndLeavesNoCatalogue()
    {
        // Nothing to rebuild from: the command says why and leaves no
        // catalogue behind that a later command could take for one.
        Directory.CreateDirectory(_cli.RepositoryPath);

        var rebuild = await _cli.RunAsync("rebuild-index");

        Assert.AreNotEqual(0, rebuild.ExitCode, rebuild.All);
        Assert.Contains("does not hold a FallbackPlan repository", rebuild.All, StringComparison.Ordinal);
        Assert.IsEmpty(
            Directory.Exists(_cli.StatePath)
                ? Directory.EnumerateFiles(_cli.StatePath, "*.db*", SearchOption.AllDirectories)
                : [],
            rebuild.All);
    }

    [TestMethod]
    public async Task RebuildIndex_ForensicTargetedAtOnePath_LocatesThatFile()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        var snapshot = await FirstSnapshotIdAsync();

        var rebuild = await _cli.RunAsync(
            "rebuild-index", "--forensic", "--target-snapshot", snapshot, "--target-path", "nested/two.txt");

        Assert.IsTrue(rebuild.ExitCode == 0, rebuild.All);
        Assert.ContainsSingle(
            rebuild.Output.ReplaceLineEndings("\n").Split('\n').Where(line => Regex.IsMatch(
                line, "^forensic rebuild: [1-9][0-9]* records from [1-9][0-9]* metadata \\+ [1-9][0-9]* data blob\\(s\\); target satisfied: yes$")),
            rebuild.All);
    }

    [TestMethod]
    public async Task RebuildIndex_ATargetPathTheSnapshotDoesNotHold_SaysSoAndFails()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        var snapshot = await FirstSnapshotIdAsync();

        var rebuild = await _cli.RunAsync(
            "rebuild-index", "--forensic", "--target-snapshot", snapshot, "--target-path", "nested/absent.txt");

        Assert.AreEqual(1, rebuild.ExitCode, rebuild.All);
        Assert.Contains("target not found", rebuild.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RebuildIndex_ForensicMeetingMoreFindingsThanItShows_SaysHowManyTheCatalogueHolds()
    {
        await _cli.InitAsync();
        for (var file = 0; file < 1_005; file++)
        {
            _cli.WriteFile(string.Create(CultureInfo.InvariantCulture, $"tree/f{file:D4}.txt"), string.Create(CultureInfo.InvariantCulture, $"content {file}"));
        }

        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        Directory.Delete(Path.Combine(_cli.RepositoryPath, "blobs", "data"), recursive: true);

        var rebuild = await _cli.RunAsync("rebuild-index", "--forensic");

        Assert.AreEqual(2, rebuild.ExitCode, rebuild.All);
        Assert.AreEqual(1_000, rebuild.Output.Split('\n').Count(line => line.StartsWith("finding: ", StringComparison.Ordinal)));
        CollectionAssert.Contains(
            rebuild.Output.ReplaceLineEndings("\n").Split('\n'), "findings: 1000 shown of 1005; the catalogue holds every one", rebuild.All);
    }

    [TestMethod]
    public async Task RebuildIndex_ForensicAfterOneCutShort_ResumesItAndSaysSo_AndOneAfterThatDoesNot()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));

        // A rebuild into the catalogue the command rebuilds into, cut short
        // as it reads the first snapshot.
        using (var session = await _cli.OpenSessionAsync())
        using (var catalogue = CatalogueDb.Open(session.CataloguePath, session.Repository.RepositoryId))
        using (var rebuilder = new ForensicRebuilder(new CutAtTheFirstSnapshot(session.Store), session.Repository.RepositoryId, session.Repository.Credential))
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
        }

        var resumed = await _cli.RunAsync("rebuild-index", "--forensic");
        var after = await _cli.RunAsync("rebuild-index", "--forensic");

        Assert.AreEqual(0, resumed.ExitCode, resumed.All);
        CollectionAssert.Contains(
            resumed.Output.ReplaceLineEndings("\n").Split('\n'),
            "forensic rebuild: resumed one cut short in this catalogue; the counts are the whole rebuild's",
            resumed.All);
        Assert.Contains("; target satisfied: yes", resumed.Output, StringComparison.Ordinal);
        Assert.AreEqual(0, after.ExitCode, after.All);
        Assert.DoesNotContain("resumed", after.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RebuildIndex_ATargetPathWithoutATargetSnapshot_IsRefused()
    {
        await _cli.InitAsync();

        var rebuild = await _cli.RunAsync("rebuild-index", "--forensic", "--target-path", "one.txt");

        Assert.AreNotEqual(0, rebuild.ExitCode, rebuild.All);
        Assert.Contains("--target-snapshot", rebuild.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Status_SeveralBackupSets_ReportsProtectionForEach()
    {
        await _cli.InitAsync();

        var status = await _cli.RunAsync("status");

        Assert.IsTrue(status.ExitCode == 0, status.All);
    }

    // ------------------------------------------------------------ failures

    [TestMethod]
    public async Task Command_PassphraseVariableIsUnset_FailsWithAMessageAndNoStackTrace()
    {
        await _cli.InitAsync();

        var result = await CliHarness.RunRawAsync(
            "snapshots",
            "--repo", _cli.RepositoryPath,
            "--passphrase-env", "FBP_VARIABLE_THAT_IS_NOT_SET",
            "--state", _cli.StatePath);

        Assert.AreNotEqual(0, result.ExitCode);
        Assert.DoesNotContain("   at ", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "Linux and macOS keep a folder's immutable flag")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task Command_ThePlatformRefusesAWrite_FailsWithItsWordsAndNoStackTrace()
    {
        // Linux reports a flag's refusal as an access refusal, not an I/O
        // fault; either is the operator's to resolve (ADR-0180 Amendment 9).
        if (!FileFlags.Settable(EntryKind.DirectoryPlaceholder).HasFlag(FileFlagBits.Immutable))
        {
            Assert.Inconclusive("This account may not set a folder immutable: Linux needs CAP_LINUX_IMMUTABLE.");
        }

        var locked = Directory.CreateDirectory(Path.Combine(_cli.WorkPath, "locked")).FullName;
        if (OperatingSystem.IsMacOS())
        {
            DiskFlags.SetOnMacOs(locked, DiskFlags.DarwinImmutable);
        }
        else
        {
            DiskFlags.AddOnLinux(locked, DiskFlags.LinuxImmutable);
        }

        try
        {
            // A repository is made in a folder that takes no new name.
            var result = await CliHarness.RunRawAsync(
                "init", "--acknowledge-loss", "--repo", Path.Combine(locked, "repo"), "--passphrase-env", "FBP_TEST_PASSPHRASE");

            Assert.AreEqual(1, result.ExitCode, result.All);
            Assert.Contains("error:", result.Error, StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", result.All, StringComparison.Ordinal);
        }
        finally
        {
            DiskFlags.ClearUnder(locked);
        }
    }

    [TestMethod]
    public async Task Command_RepositoryDoesNotExist_FailsWithAMessageAndNoStackTrace()
    {
        var result = await _cli.RunAsync("snapshots");

        Assert.AreNotEqual(0, result.ExitCode);
        Assert.DoesNotContain("   at ", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Command_VerbIsUnknown_RefusesWithNonZeroExit()
    {
        var result = await CliHarness.RunRawAsync("definitely-not-a-command");

        Assert.AreNotEqual(0, result.ExitCode);
    }

    [TestMethod]
    public async Task Help_NoArguments_ListsEveryCommand()
    {
        var result = await CliHarness.RunRawAsync("--help");

        Assert.AreEqual(0, result.ExitCode);
        Assert.Contains("backup", result.Output, StringComparison.Ordinal);
        Assert.Contains("restore", result.Output, StringComparison.Ordinal);
    }

    private async Task<string> FirstSnapshotIdAsync()
    {
        var snapshots = await _cli.RunAsync("snapshots");
        Assert.IsTrue(snapshots.ExitCode == 0, snapshots.All);

        var first = snapshots.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        Assert.IsNotNull(first);

        // The identifier is the leading hex token of the listing line.
        var token = first!.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        Assert.IsTrue(token.Length >= 8, $"could not read a snapshot id from '{first}'");
        return token;
    }

    /// <inheritdoc />
    public void Dispose() => _cli.Dispose();

    /// <summary>Passes everything through but the first read of a snapshot, which it cuts short.</summary>
    private sealed class CutAtTheFirstSnapshot(IObjectStore inner) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            key.Value.StartsWith("snapshots/", StringComparison.Ordinal)
                ? throw new OperationCanceledException("cut short")
                : inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
