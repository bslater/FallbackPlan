using System.CommandLine;
using System.Security.Cryptography;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What the CLI becomes (ADR-0028 §3): a client, with an explicit direct mode
/// when no service is running.
/// Establishes FR-SVC-008, the CLI half of FR-SVC-021, the CLI half of
/// FR-VER-003's report of a circuit, the CLI half of FR-GC-008's granted
/// collection run, the CLI half of FR-GC-013's snapshot deletion, the
/// CLI half of FR-DRL-003's drill on request, the CLI half of
/// FR-DEST-005's access key for an S3-compatible destination, the CLI
/// half of NFR-OPS-002's warnings beside a set's state, and the CLI half of
/// FR-VER-002's share of a new backup's blobs one pass proves at a
/// destination, and of its rotating sample a pass. And the CLI half of
/// FR-DEST-022's time a destination may be away before it is warned of.
/// Its notes of where a verb ran are read whole (NFR-UX-002, ADR-0031
/// Amendment 81).
/// </summary>
[TestClass]
public sealed class ClientModeTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));

    [TestMethod]
    public async Task WriteCommand_NoServiceIsRunning_TakesDirectModeAndSaysSo()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "backup", _harness.SourceRoot,
            "--repo", _harness.RepositoryPath,
            "--passphrase-env", _harness.PassphraseVariable,
            "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode);
        Assert.Contains("mode: direct", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectWrite_AServiceHoldsTheWriterRole_IsRefusedNamingTheHolder()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "backup", _harness.SourceRoot,
            "--repo", _harness.RepositoryPath,
            "--passphrase-env", _harness.PassphraseVariable,
            "--state", _harness.StateDirectory);

        // FR-SVC-002: it never proceeds anyway. Before the writer role existed
        // this command would have run, drawn from the same sequence space as
        // the service, and the first sign would have been a T-18 alarm.
        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("writer role", result.All, StringComparison.Ordinal);
        Assert.Contains(StateDirectoryLock.ServiceRole, result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ReadCommand_AServiceIsRunning_StillSucceeds()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();

        await using var runtime = await StartServiceAsync();

        // Read paths do not take the writer role, so they are not blocked by
        // one. Refusing them would be exclusion for its own sake.
        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "snapshots",
            "--repo", _harness.RepositoryPath,
            "--passphrase-env", _harness.PassphraseVariable,
            "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode);
    }

    [TestMethod]
    public async Task RepoLessVerbs_AreAnsweredByTheServiceAlone()
    {
        // FR-SVC-016's client half: a command that names no repository is
        // service-only — the same connection the web console makes, no
        // passphrase involved — so `status` and `snapshots` against a
        // running installation need nothing but the state (and not even
        // that, when it is the shared default).
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        foreach (var verb in new[] { "status", "snapshots" })
        {
            var result = await HostHarness.RunAsync(
                (a, o, e, c) => Cli.CliApplication.RunAsync(
                    a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
                verb, "--state", _harness.StateDirectory);

            Assert.AreEqual(0, result.ExitCode, $"{verb}: {result.All}");
            Assert.Contains(
                $"mode: service — the service holding the writer role for '{_harness.StateDirectory}' answered this.",
                result.All,
                StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Status_WithABackgroundWindow_SaysWhetherItIsShut()
    {
        // The window governs every row the matrix prints, so a person asking
        // `status` gets the answer to "why is this due set not running"
        // without a second verb (contract 1.39, ADR-0069). The configuration
        // is rewritten with a window that is shut right now, against the real
        // clock rather than a fixed hour, so the case says what it means
        // wherever it runs.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        var opens = DateTimeOffset.Now.AddHours(3);
        var shut = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{opens:HH\\:mm}-{opens.AddHours(1):HH\\:mm}");
        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        (ClientConfiguration.Load(configuration) with { BackgroundWindow = shut }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        AssertLineMatches(
            result, $"^background window {System.Text.RegularExpressions.Regex.Escape(shut)} — SHUT, opens [0-9]{{4}}-[0-9]{{2}}-[0-9]{{2}} [0-9]{{2}}:[0-9]{{2}}:[0-9]{{2}}Z$");
    }

    [TestMethod]
    public async Task Status_InsideTheBackgroundWindow_SaysItIsOpenAndWhenItShuts()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        var now = DateTimeOffset.Now;
        var open = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{now.AddHours(-1):HH\\:mm}-{now.AddHours(2):HH\\:mm}");
        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        (ClientConfiguration.Load(configuration) with { BackgroundWindow = open }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        AssertLineMatches(
            result, $"^background window {System.Text.RegularExpressions.Regex.Escape(open)} — open, shuts [0-9]{{4}}-[0-9]{{2}}-[0-9]{{2}} [0-9]{{2}}:[0-9]{{2}}:[0-9]{{2}}Z$");
    }

    [TestMethod]
    public async Task Status_WithNoBackgroundWindow_PrintsNoLineAtAll()
    {
        // Every installation written before schema 6 has no window, so a
        // line that appeared anyway — or printed "undefined" — would be a
        // regression visible everywhere at once.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.DoesNotContain("background window", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Status_WithBackgroundLimits_SaysWhatIsHeldToWhat()
    {
        // A paced sync looks like a slow one, so the limits are said where
        // the window is (contract 1.43, NFR-PERF-013): above the matrix,
        // one line per limit, with the destination named.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        var loaded = ClientConfiguration.Load(configuration);
        (loaded with
        {
            BackgroundReadLimit = "40 MiB/s",
            BackgroundCpuLimit = "25%",
            Destinations = [.. loaded.Destinations.Select(destination => destination with { TransferLimit = "2 MiB/s" })],
        }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        AssertLine(result, "background reads limited to 40 MiB/s");
        AssertLine(result, "background transfers to 'vault' limited to 2 MiB/s");

        // The CPU limit is the machine's, so its line says of what (ADR-0200).
        AssertLine(result, "background work limited to 25% of this machine's processors");
    }

    [TestMethod]
    public async Task Status_WithNoBackgroundLimits_PrintsNoLimitLine()
    {
        // Every installation written before schema 7 limits nothing, so a
        // line that appeared anyway would be a regression visible everywhere.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.DoesNotContain("limited to", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Status_PrintsEachOfASetsWarnings_UnderItsLine_AsOfflineStatusDoes()
    {
        // A set's state says it is not protected; its warnings say why and
        // what to do about it. The service's answer carries them, the console
        // shows them and offline status always printed them, so the line a
        // service answers must not drop them.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        Assert.IsInstanceOfType<StatusResult>(await handler.ExecuteAsync(new GetStatusCommand(), _timeout.Token), out var answered);
        var warnings = Assert.ContainsSingle(answered.Sets).Status.Warnings;
        Assert.IsNotEmpty(warnings, "the control: the set's state comes with a warning to print");

        var result = await ServiceCliAsync("status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        var lines = result.Output.ReplaceLineEndings("\n").Split('\n');
        var setLine = Array.FindIndex(lines, line => line.StartsWith("docs ", StringComparison.Ordinal));
        Assert.IsGreaterThanOrEqualTo(0, setLine, result.Output);
        for (var index = 0; index < warnings.Count; index++)
        {
            Assert.AreEqual(
                $"{string.Empty,-20} warning: {warnings[index]}", lines[setLine + 1 + index],
                "each warning sits under the set's line, ahead of its destinations");
        }
    }

    [TestMethod]
    public async Task Status_SaysWhenADestinationWasLastReadBackInFull_AndNeverBeforeItWas()
    {
        // Contract 1.46: the row's sweep token, from the service's own ledger.
        // Before, the matrix could not tell a replica read back last night
        // from one never read back at all.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var before = await ServiceCliAsync("status", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, before.ExitCode, before.All);
        Assert.Contains("sweep:never", before.All, StringComparison.Ordinal);

        var synced = await ServiceCliAsync("sync", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, synced.ExitCode, synced.All);
        var verified = await ServiceCliAsync("verify-destination", "--full", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, verified.ExitCode, verified.All);

        var closed = runtime.DestinationSync.Find(runtime.Configuration.BackupSets.Single().Id, "vault")?.SweepCompletedAt;
        Assert.IsNotNull(closed, $"the control: verify-destination --full read the whole replica back — {synced.All} | {verified.All}");

        var after = await ServiceCliAsync("status", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, after.ExitCode, after.All);
        Assert.Contains(
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"sweep:ok@{DateTimeOffset.FromUnixTimeMilliseconds((long)closed.Value):yyyy-MM-dd}"),
            after.All,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Drill_WithAServiceRunning_IsRunByTheService_AndRecordedOnItsLedger()
    {
        // FR-DRL-003 end to end: the verb crosses the local binding, the
        // service drills the pair from its own replica, and the answer and
        // the exit code come back from the service's count.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        // The configured set's own backup, run by the service: a drill asks
        // the set's archive for a snapshot of that set. The run's fan-out
        // copies it to the vault, and the drill needs it there.
        var backedUp = await ServiceCliAsync("backup", "--set", "docs", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, backedUp.ExitCode, backedUp.All);
        var setId = runtime.Configuration.BackupSets.Single().Id;
        while (runtime.DestinationSync.Find(setId, "vault")?.LastSuccessAt is null)
        {
            await Task.Delay(50, _timeout.Token);
        }

        var drilled = await ServiceCliAsync("drill", "--set", "docs", "--destination", "vault", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, drilled.ExitCode, drilled.All);
        Assert.Contains("docs -> vault", drilled.All, StringComparison.Ordinal);
        var record = runtime.DestinationSync.Find(setId, "vault");
        Assert.IsNotNull(record?.DrilledAt, drilled.All);
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
    }

    [TestMethod]
    public async Task Backup_ASetNamedWithAServiceRunning_IsRunByTheService()
    {
        // ADR-0028 §3 is unconditional: "the CLI connects to the service when
        // one is running. Every command that reads or mutates repository or
        // job state is served by the service." A backup does both, and this
        // is the one shape of it an operator most often wants from a terminal
        // — run my configured set, now.
        //
        // It used to be the one shape with no route at all. `--repo` means
        // direct mode, which this very service would refuse because it holds
        // the writer role, and `--connect` means a REMOTE service; so asking
        // your own running service to back up your own configured set
        // answered "--repo is required", naming the argument that could not
        // have helped. The read verbs above already took the service-only
        // path; backup simply never got the same branch.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "the words worth keeping");
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "backup", "--set", "docs", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains("mode: service", result.All, StringComparison.Ordinal);

        // The service ran it, so the service's own journal is where it shows
        // up — the proof that this was not direct mode wearing a label.
        Assert.IsInstanceOfType<JobsResult>(
            await handler.ExecuteAsync(new ListJobsCommand(ActiveOnly: false, Limit: null), _timeout.Token), out var jobs);
        Assert.IsNotEmpty(jobs.Jobs, "the service's journal records nothing, so the CLI did the work itself");
    }

    [TestMethod]
    public async Task Backup_ASetNamedWithNothingListening_RefusesWithBothWaysForward()
    {
        // The same refusal the read verbs give, and for the same reason:
        // direct mode is never a silent fallback (ADR-0028 §3), so a missing
        // service is stated rather than worked around — and the message names
        // the argument that WOULD help, which the old one did not.
        _harness.WriteConfiguration("every 1h");

        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "backup", "--set", "docs", "--state", _harness.StateDirectory);

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("no service is listening", result.All, StringComparison.Ordinal);
        Assert.Contains("--repo", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ARepoLessVerb_NothingListening_RefusesWithDirections()
    {
        // Without --repo there is no direct fallback to guess at: the only
        // honest answer is a stated refusal that names both ways forward.
        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("no service is listening", result.All, StringComparison.Ordinal);
        Assert.Contains("--repo", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ReadCommand_AskedOfClientAndService_ReturnsTheSameAnswer()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        await using var client = await LocalServiceClient.ConnectAsync(
            _harness.StateDirectory, "test", _timeout.Token);

        Assert.IsInstanceOfType<SnapshotsResult>(await client.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var overWire);
        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var inProcess);

        Assert.AreEqual(inProcess.Snapshots.Count, overWire.Snapshots.Count);
        Assert.AreEqual(inProcess.Snapshots[0].SnapshotId, overWire.Snapshots[0].SnapshotId);
    }

    [TestMethod]
    public async Task Backup_AServiceIsListening_IsRunByTheService()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunBackupAsync("--set", "docs");

        // The verb that used to fail outright while a service held the role now
        // asks the service to run it — which is what "the CLI becomes a client"
        // has to mean to be worth anything (ADR-0028 §3).
        Assert.AreEqual(0, result.ExitCode);
        Assert.Contains("mode: service", result.All, StringComparison.Ordinal);
        Assert.Contains("status         complete", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AdHocRoot_AServiceHoldsTheWriterRole_IsRefusedWithRemedialAdvice()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunBackupAsync(_harness.SourceRoot);

        // A service runs what its configuration names. Running the ad-hoc root
        // here instead would be direct mode by the back door, against state the
        // service owns — so it is refused, and the refusal says what to do.
        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("--set", result.All, StringComparison.Ordinal);
        Assert.Contains("--direct", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectMode_AServiceHoldsTheWriterRole_IsRefused()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunBackupAsync("--set", "docs", "--direct");

        // --direct asks to bypass the service, not to bypass the role. Two
        // processes writing as one writer is the hazard the role exists for, and
        // an explicit flag does not make it safe (FR-SVC-002).
        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("writer role", result.All, StringComparison.Ordinal);
        Assert.Contains(StateDirectoryLock.ServiceRole, result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Backup_RunDirectlyAndThroughTheService_CapturesIdentically()
    {
        // The direct run writes the repository it is named. The service writes
        // the set's own store and ships it, so the two captures land apart; the
        // direct one is kept out of the archives root, where the service would
        // take it for a staging archive an older build left and drain it.
        var directRepository = Path.Combine(_harness.WorkPath, "direct");
        await _harness.CreateRepositoryAsync(directRepository);
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        // Nothing is listening, so the CLI does the work itself.
        var direct = await RunCliAtAsync(directRepository, "backup", "--set", "docs");
        Assert.AreEqual(0, direct.ExitCode, direct.All);
        Assert.Contains("mode: direct", direct.All, StringComparison.Ordinal);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        // Naming no repository is how a client asks the service to run a set.
        var viaService = await ServiceCliAsync("backup", "--set", "docs", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, viaService.ExitCode, viaService.All);
        Assert.Contains("mode: service", viaService.All, StringComparison.Ordinal);

        // What the two paths *print* differs on purpose — direct mode holds the
        // published snapshot, a client holds a job the service ran — so parity
        // is asserted where it is meant to hold: on what each capture recorded.
        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(
            new LocalFileSystemObjectStore(directRepository), _timeout.Token);
        IReadOnlyList<Repository.Catalogue.CatalogueSnapshot> directSnapshots;
        using (var catalogue = Repository.Catalogue.Catalogue.Open(
            Path.Combine(_harness.StateDirectory, $"catalogue-{descriptor.RepositoryId}.db"), descriptor.RepositoryId))
        {
            directSnapshots = catalogue.EnumerateSnapshots();
        }

        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var serviced);

        var directSnapshot = Assert.ContainsSingle(directSnapshots);
        var servicedSnapshot = Assert.ContainsSingle(serviced.Snapshots);
        Assert.AreEqual(1, directSnapshot.CaptureStatus);
        Assert.AreEqual(1, servicedSnapshot.CaptureStatus);
        Assert.AreEqual(_harness.DocsSetId, Convert.ToHexStringLower(directSnapshot.BackupSetId.Span));
        Assert.AreEqual(_harness.DocsSetId, servicedSnapshot.BackupSetId);
    }

    [TestMethod]
    public async Task ReadVerb_AServiceIsListening_IsAnsweredByTheService()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        // With nothing listening the CLI reads the repository itself.
        var direct = await RunCliAsync("check");
        Assert.AreEqual(0, direct.ExitCode);
        Assert.Contains("mode: direct", direct.All, StringComparison.Ordinal);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        // With one listening it asks. A read path never takes the writer role,
        // so this is a choice about who does the reading rather than about who
        // is permitted to — which is why it can fall back without apology.
        var routed = await RunCliAsync("check");
        Assert.AreEqual(0, routed.ExitCode);
        Assert.Contains("mode: service", routed.All, StringComparison.Ordinal);
        Assert.Contains("check: OK", routed.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Restore_RoutedThroughTheService_WritesTheFiles()
    {
        // A set-up installation holds no content key (ADR-0042 §7): the CLI
        // derives the restore grant from the passphrase it was given — the
        // console's ceremony, at the shell — and the service restores under
        // it. A routed restore that sent no grant would write nothing.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var snapshots);
        var destination = Path.Combine(_harness.WorkPath, "routed-restore");

        var result = await RunCliAsync(
            "restore", snapshots.Snapshots[0].SnapshotId, "--output", destination);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains("mode: service", result.All, StringComparison.Ordinal);

        // The service wrote them, on its own machine (ADR-0028 §6) — which on
        // the local binding is this one, so the files are here to read. Under
        // the quarantine directory, per FR-RST-006, which is why the CLI has
        // to print where they went rather than echo what was asked for.
        var written = Directory.EnumerateFiles(destination, "notes.txt", SearchOption.AllDirectories).Single();
        Assert.AreEqual("hello", await File.ReadAllTextAsync(written, _timeout.Token));
        Assert.Contains(Path.GetDirectoryName(written)!, result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RestorePlan_RoutedThroughTheService_SaysWhatTheRunWould_AndWritesNothing()
    {
        // FR-RST-003, ADR-0107: the plan the service makes for the run the
        // CLI would ask for, under the grant the passphrase gives, with
        // nothing restored.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var snapshots);
        var destination = Path.Combine(_harness.WorkPath, "planned-restore");

        var result = await RunCliAsync(
            "restore", snapshots.Snapshots[0].SnapshotId, "--output", destination, "--plan");

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains("mode: service", result.All, StringComparison.Ordinal);
        Assert.Contains("1 file(s)", result.All, StringComparison.Ordinal);
        Assert.Contains("nothing was restored", result.All, StringComparison.Ordinal);
        Assert.IsFalse(Directory.Exists(destination), "a plan writes nothing, not even the folder");
    }

    [TestMethod]
    public async Task RestoreResume_RoutedThroughTheService_ContinuesTheRunItNames()
    {
        // FR-RST-008, ADR-0109: the folder a routed restore lands in is the
        // run's own, and the CLI names it to the service to continue it.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteSourceFile("more.txt", "more");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var snapshots);
        var snapshot = snapshots.Snapshots[0].SnapshotId;
        var destination = Path.Combine(_harness.WorkPath, "resumed-restore");

        var first = await RunCliAsync("restore", snapshot, "--output", destination);
        Assert.AreEqual(0, first.ExitCode, first.All);
        var folder = Path.GetDirectoryName(
            Directory.EnumerateFiles(destination, "more.txt", SearchOption.AllDirectories).Single())!;
        File.Delete(Path.Combine(folder, "more.txt"));

        var resumed = await RunCliAsync("restore", snapshot, "--output", destination, "--resume", Path.GetFileName(folder));

        Assert.AreEqual(0, resumed.ExitCode, resumed.All);
        Assert.Contains(folder, resumed.All, StringComparison.Ordinal);
        Assert.Contains("1 file(s) already in place", resumed.All, StringComparison.Ordinal);
        Assert.AreEqual("more", await File.ReadAllTextAsync(Path.Combine(folder, "more.txt"), _timeout.Token));
    }

    [TestMethod]
    public async Task RestoreResume_RoutedThroughTheService_NamesARunLeftUnfinished_AndResumesItByThatNameAlone()
    {
        // FR-RST-008, ADR-0115: a run that failed files is named by the
        // service, listed without asking the passphrase, and resumed by its
        // name with nothing else said of it; another is let go.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var snapshots);
        var destination = Path.Combine(_harness.WorkPath, "unfinished-restore");
        var blobs = Directory.GetFiles(Path.Combine(_harness.RepositoryPath, "blobs", "data"), "*", SearchOption.AllDirectories);
        var sound = blobs.ToDictionary(path => path, File.ReadAllBytes);
        foreach (var path in blobs)
        {
            var bytes = File.ReadAllBytes(path);
            for (var i = 200; i < bytes.Length; i++)
            {
                bytes[i] ^= 0xFF;
            }

            File.WriteAllBytes(path, bytes);
        }

        var failed = await RunCliAsync("restore", snapshots.Snapshots[0].SnapshotId, "--output", destination);
        Assert.AreNotEqual(0, failed.ExitCode, failed.All);
        var run = Assert.ContainsSingle(runtime.RestoreRuns.Unfinished).Run;
        var elsewhere = Path.Combine(_harness.WorkPath, "abandoned-restore");
        Assert.AreNotEqual(0, (await RunCliAsync("restore", snapshots.Snapshots[0].SnapshotId, "--output", elsewhere)).ExitCode);
        var abandoned = runtime.RestoreRuns.Unfinished.Single(candidate => candidate.Run != run).Run;

        var listed = await RunCliAsync("restore-resume");
        Assert.AreEqual(0, listed.ExitCode, listed.All);
        Assert.Contains(run, listed.Output, StringComparison.Ordinal);
        Assert.Contains(destination, listed.Output, StringComparison.Ordinal);
        Assert.Contains(abandoned, listed.Output, StringComparison.Ordinal);

        var forgotten = await RunCliAsync("restore-resume", abandoned, "--forget");
        Assert.AreEqual(0, forgotten.ExitCode, forgotten.All);
        Assert.AreEqual(run, Assert.ContainsSingle(runtime.RestoreRuns.Runs).Run, "the run let go is named no more");

        foreach (var (path, bytes) in sound)
        {
            await File.WriteAllBytesAsync(path, bytes, _timeout.Token);
        }

        var resumed = await RunCliAsync("restore-resume", run);

        Assert.AreEqual(0, resumed.ExitCode, resumed.All);
        Assert.Contains("mode: service", resumed.All, StringComparison.Ordinal);
        Assert.AreEqual("hello", await File.ReadAllTextAsync(Path.Combine(destination, ".fbp-quarantine", run, "notes.txt"), _timeout.Token));
        Assert.IsEmpty(runtime.RestoreRuns.Runs, "a run that finished is named no more");
    }

    [TestMethod]
    public async Task RestoreToTheOriginalLocation_RoutedThroughTheService_PutsAFileBackWhereItWasCaptured()
    {
        // FR-RST-001, ADR-0117: the command line asks the original location,
        // which only the service knows, as the console does.
        await _harness.CreateRepositoryAsync();
        var original = _harness.WriteSourceFile("notes.txt", "as captured");
        _harness.WriteSourceFile("more.txt", "more");
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        var backedUp = await ServiceCliAsync("backup", "--set", "docs", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, backedUp.ExitCode, backedUp.All);
        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var snapshots);
        File.WriteAllText(original, "edited since the backup");
        File.WriteAllText(Path.Combine(_harness.SourceRoot, "more.txt"), "more, edited");

        var restored = await RunCliAsync(
            "restore", snapshots.Snapshots[0].SnapshotId, "notes.txt", "--target", "original", "--existing", "overwrite");

        Assert.AreEqual(0, restored.ExitCode, restored.All);
        Assert.Contains("mode: service", restored.All, StringComparison.Ordinal);
        Assert.AreEqual("as captured", await File.ReadAllTextAsync(original, _timeout.Token));
        Assert.AreEqual(
            "more, edited", await File.ReadAllTextAsync(Path.Combine(_harness.SourceRoot, "more.txt"), _timeout.Token),
            "a path not asked is left as it stands");
    }

    [TestMethod]
    public async Task RetentionApply_RoutedThroughTheService_DerivesTheReclaimGrantHere()
    {
        // FR-GC-008: the service holds the key that publishes and not the key
        // that authorises a deletion (ADR-0055 §6), so the CLI derives the
        // reclaim grant from the passphrase it was given, as a routed restore
        // derives its restore grant, and the service applies under it. Before
        // this the apply went bare, and every set refused it.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunAgainstServiceAsync(
            "retention", "--apply", "--passphrase-env", _harness.PassphraseVariable, "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains("mode: service", result.All, StringComparison.Ordinal);
        Assert.Contains("docs: ", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("reclaim grant", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RetentionApply_RoutedWithASetUnderASaltOfItsOwn_DerivesThatSetsGrantUnderIt()
    {
        // A set provisioned under a salt of its own, as a set adopted from a
        // destination keeps the salt it was born under (ADR-0061): the
        // installation's grant is not its authority, so the CLI derives one
        // per set, under the facts the service publishes for each.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h", withSecondSet: true);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "extra",
                    SealProvision(
                        description.RestoreGrantRecipient!,
                        Environment.GetEnvironmentVariable(_harness.PassphraseVariable)!,
                        RandomNumberGenerator.GetBytes(KekDerivation.SaltLength))),
                _timeout.Token));

        var result = await RunAgainstServiceAsync(
            "retention", "--apply", "--passphrase-env", _harness.PassphraseVariable, "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains("extra: ", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("no reclaim grant", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RetentionApply_RoutedWithoutAPassphrase_SaysToNameOne_WhileADryRunNeedsNone()
    {
        // The refusal is the CLI's own, naming the flag, rather than the
        // service's, which is written for a console and names none.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var dry = await RunAgainstServiceAsync("retention", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, dry.ExitCode, dry.All);

        var refused = await RunAgainstServiceAsync("retention", "--apply", "--state", _harness.StateDirectory);
        Assert.AreEqual(1, refused.ExitCode, refused.All);
        Assert.Contains("--passphrase-env", refused.All, StringComparison.Ordinal);
        Assert.Contains("authorises a deletion", refused.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RetentionApply_RoutedWithAnotherPassphrase_IsRefusedHere_AndNothingIsSent()
    {
        // The passphrase is checked against the sealing key the service
        // publishes before anything is sealed, as a routed restore checks it.
        var variable = "FBP_CLIENT_RETENTION_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, "not this installation's passphrase at all");
        try
        {
            await _harness.CreateRepositoryAsync();
            _harness.WriteSourceFile("notes.txt", "hello");
            await _harness.BackUpAsync();
            _harness.WriteConfiguration("every 1h");

            await using var runtime = await StartServiceAsync();
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            var result = await RunAgainstServiceAsync(
                "retention", "--apply", "--passphrase-env", variable, "--state", _harness.StateDirectory);

            Assert.AreEqual(1, result.ExitCode, result.All);
            Assert.Contains("does not reproduce this installation's credential", result.All, StringComparison.Ordinal);
            Assert.Contains("nothing was sent", result.All, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [TestMethod]
    public async Task DeleteSnapshots_RoutedThroughTheService_DerivesTheSetsGrantHere_AndTheSnapshotGoes()
    {
        // FR-GC-013: as with retention, the grant is derived where the
        // passphrase was typed. The dry run needs none and changes nothing.
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteSourceFile("notes.txt", "hello again");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        // The set's vault is plugged in. One that no copy has reached would
        // hold the deletion until it is (ADR-0080), which is the service's
        // concern and pinned there; this test is about the route.
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        var oldest = (await SnapshotIdsAsync(handler))[0];

        var dry = await RunAgainstServiceAsync(
            "delete-snapshots", "--set", "docs", oldest, "--state", _harness.StateDirectory);
        Assert.AreEqual(0, dry.ExitCode, dry.All);
        Assert.Contains("would delete", dry.Output, StringComparison.Ordinal);
        Assert.Contains(oldest, await SnapshotIdsAsync(handler));

        var applied = await RunAgainstServiceAsync(
            "delete-snapshots", "--set", "docs", oldest, "--apply",
            "--passphrase-env", _harness.PassphraseVariable, "--state", _harness.StateDirectory);
        Assert.AreEqual(0, applied.ExitCode, applied.All);
        Assert.Contains("deleted", applied.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(oldest, await SnapshotIdsAsync(handler));
    }

    [TestMethod]
    public async Task DeleteSnapshots_RoutedWithoutAPassphrase_SaysToNameOne()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteSourceFile("notes.txt", "hello again");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        var oldest = (await SnapshotIdsAsync(handler))[0];

        var refused = await RunAgainstServiceAsync(
            "delete-snapshots", "--set", "docs", oldest, "--apply", "--state", _harness.StateDirectory);

        Assert.AreEqual(1, refused.ExitCode, refused.All);
        Assert.Contains("--passphrase-env", refused.All, StringComparison.Ordinal);
        Assert.Contains(oldest, await SnapshotIdsAsync(handler));
    }

    /// <summary>The snapshots the service lists, oldest first.</summary>
    private async Task<IReadOnlyList<string>> SnapshotIdsAsync(ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var listed);
        return [.. listed.Snapshots.OrderBy(snapshot => snapshot.CapturedAt).Select(snapshot => snapshot.SnapshotId)];
    }

    [TestMethod]
    public async Task Verify_OneFileVersion_StaysDirectAndSaysWhy()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        await _harness.BackUpAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        // The contract's verify takes a level and sweeps the store; there is no
        // way to name one manifest. Rather than pretend the flag routes, this
        // branch stays direct and says so.
        var result = await RunCliAsync("verify", "--file", new string('0', 64));

        Assert.Contains("mode: direct — verifying one file version has no service equivalent.", result.All, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    /// <summary>Runs any CLI verb against this harness.</summary>
    private Task<HostHarness.Invocation> RunCliAsync(params string[] verbAndArguments) =>
        RunCliAtAsync(_harness.RepositoryPath, verbAndArguments);

    private Task<HostHarness.Invocation> RunCliAtAsync(string repository, params string[] verbAndArguments) =>
        HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            [
                .. verbAndArguments,
                "--repo", repository,
                "--passphrase-env", _harness.PassphraseVariable,
                "--state", _harness.StateDirectory,
            ]);

    /// <summary>Runs <c>backup</c> against this harness with the given extra arguments.</summary>
    private static void AssertLineMatches(HostHarness.Invocation result, string pattern) =>
        Assert.ContainsSingle(
            result.Output.ReplaceLineEndings("\n").Split('\n').Where(said => System.Text.RegularExpressions.Regex.IsMatch(said, pattern)),
            result.All);

    private static void AssertLine(HostHarness.Invocation result, string line) =>
        Assert.ContainsSingle(result.Output.ReplaceLineEndings("\n").Split('\n').Where(said => said == line), result.All);

    private Task<HostHarness.Invocation> RunBackupAsync(params string[] extra) =>
        RunCliAsync(["backup", .. extra]);

    [TestMethod]
    public async Task Settings_WithNoOptions_ShowsEachSettingAndTheWidthThePoolRuns()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunAgainstServiceAsync("settings", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        AssertLine(result, "background window: none");
        AssertLine(result, "background read limit: none");
        AssertLine(result, "background CPU limit: none");
        AssertLine(result, "write-behind room: 1 GiB (the default)");
        AssertLine(result, "max concurrent backups: 2 (the default)");
    }

    [TestMethod]
    public async Task Settings_WithOptions_ChangesThemAndPrintsWhatTheServiceSaid()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunAgainstServiceAsync(
            "settings", "--state", _harness.StateDirectory,
            "--window", "22:00-06:00", "--read-limit", "40 MiB/s", "--max-backups", "3", "--cpu-limit", "25%",
            "--write-behind-room", "256 MiB");

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains("22:00-06:00", result.All, StringComparison.Ordinal);
        Assert.Contains("restart", result.All, StringComparison.Ordinal);
        Assert.Contains("25% of this machine's processors", result.All, StringComparison.Ordinal);
        var saved = ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json"));
        Assert.AreEqual("22:00-06:00", saved.BackgroundWindow);
        Assert.AreEqual("40 MiB/s", saved.BackgroundReadLimit);
        Assert.AreEqual(3, saved.MaxConcurrentBackups);
        Assert.AreEqual("25%", saved.BackgroundCpuLimit);
        Assert.AreEqual("256 MiB", saved.WriteBehindRoom);

        var shown = await RunAgainstServiceAsync("settings", "--state", _harness.StateDirectory);
        AssertLine(shown, "background window: 22:00-06:00");
        AssertLine(shown, "background read limit: 40 MiB/s");
        AssertLine(shown, "background CPU limit: 25% of this machine's processors");
        AssertLine(shown, "write-behind room: 256 MiB");
        AssertLine(shown, "max concurrent backups: 3 (the pool runs 2 until the service restarts)");
    }

    [TestMethod]
    public async Task Settings_AnUnreadableValue_FailsNamingTheDefect()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunAgainstServiceAsync("settings", "--state", _harness.StateDirectory, "--read-limit", "10 MB/s");

        Assert.AreNotEqual(0, result.ExitCode, result.All);
        Assert.Contains("MiB/s", result.All, StringComparison.Ordinal);
        Assert.IsNull(ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json")).BackgroundReadLimit);

        var cpu = await RunAgainstServiceAsync("settings", "--state", _harness.StateDirectory, "--cpu-limit", "100%");

        Assert.AreNotEqual(0, cpu.ExitCode, cpu.All);
        Assert.Contains("background_cpu_limit", cpu.All, StringComparison.Ordinal);
        Assert.IsNull(ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json")).BackgroundCpuLimit);

        var room = await RunAgainstServiceAsync("settings", "--state", _harness.StateDirectory, "--write-behind-room", "1 GB");

        Assert.AreNotEqual(0, room.ExitCode, room.All);
        Assert.Contains("write_behind_room", room.All, StringComparison.Ordinal);
        Assert.Contains("GiB", room.All, StringComparison.Ordinal);
        Assert.IsNull(ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json")).WriteBehindRoom);
    }

    [TestMethod]
    public async Task DestinationSettings_SettingALimitAndACadence_KeepsEverythingElseTheDestinationSays()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        var loaded = ClientConfiguration.Load(configuration);
        (loaded with
        {
            Destinations = [.. loaded.Destinations.Select(destination => destination with { DeepVerifyIntervalDays = 5, Priority = 4 })],
        }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var before = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, before.ExitCode, before.All);
        AssertLine(before, "transfer limit: none");
        AssertLine(before, "drill every: the default cadence");

        var result = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory,
            "--transfer-limit", "2 MiB/s", "--drill-days", "7");

        Assert.AreEqual(0, result.ExitCode, result.All);
        var vault = ClientConfiguration.Load(configuration).Destinations.Single();
        Assert.AreEqual("2 MiB/s", vault.TransferLimit);
        Assert.AreEqual(7, vault.DrillIntervalDays);
        Assert.AreEqual(5, vault.DeepVerifyIntervalDays, "the edit must carry back what it did not change");
        Assert.AreEqual(4, vault.Priority, "the edit must carry back what it did not change");

        var shown = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, shown.ExitCode, shown.All);
        AssertLine(shown, "transfer limit: 2 MiB/s");
        AssertLine(shown, "drill every: 7 days");

        // One day is said as one, as the offline warning says it.
        var daily = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory, "--drill-days", "1");
        Assert.AreEqual(0, daily.ExitCode, daily.All);
        AssertLine(await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory), "drill every: 1 day");
    }

    [TestMethod]
    public async Task DestinationSettings_AnEmptyLimitAndAZeroCadence_ClearBoth()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        var loaded = ClientConfiguration.Load(configuration);
        (loaded with
        {
            Destinations = [.. loaded.Destinations.Select(destination => destination with { TransferLimit = "2 MiB/s", DrillIntervalDays = 3 })],
        }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory,
            "--transfer-limit", "", "--drill-days", "0");

        Assert.AreEqual(0, result.ExitCode, result.All);
        var vault = ClientConfiguration.Load(configuration).Destinations.Single();
        Assert.IsNull(vault.TransferLimit);
        Assert.IsNull(vault.DrillIntervalDays);
    }

    [TestMethod]
    public async Task DestinationSettings_AProofShare_IsSetAndShown_AndZeroReturnsItToTheDefault()
    {
        // The most of a new backup's blobs one pass proves there (ADR-0199
        // Amendment 13). Set alone, it keeps the destination's other
        // settings; zero removes it, as for the drill cadence.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        var loaded = ClientConfiguration.Load(configuration);
        (loaded with
        {
            Destinations = [.. loaded.Destinations.Select(destination => destination with { TransferLimit = "2 MiB/s", DrillIntervalDays = 3 })],
        }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var unset = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, unset.ExitCode, unset.All);
        AssertLine(unset, $"proof share: the default, {DestinationConfiguration.DefaultNewBackupProofShare} blobs a pass");

        var result = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory, "--proof-share", "32");

        Assert.AreEqual(0, result.ExitCode, result.All);
        var vault = ClientConfiguration.Load(configuration).Destinations.Single();
        Assert.AreEqual(32, vault.NewBackupProofShare);
        Assert.AreEqual("2 MiB/s", vault.TransferLimit, "the edit must carry back what it did not change");
        Assert.AreEqual(3, vault.DrillIntervalDays, "the edit must carry back what it did not change");

        var shown = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, shown.ExitCode, shown.All);
        AssertLine(shown, "proof share: 32 blobs a pass");

        var cleared = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory, "--proof-share", "0");

        Assert.AreEqual(0, cleared.ExitCode, cleared.All);
        Assert.IsNull(ClientConfiguration.Load(configuration).Destinations.Single().NewBackupProofShare);
    }

    [TestMethod]
    public async Task DestinationSettings_AnOfflineWarningTime_IsSetAndShown_AndZeroReturnsItToTheDefault()
    {
        // How long a destination may be away before it is warned of
        // (ADR-0233 Amendment 7). Set alone, it keeps the destination's other
        // settings.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        var loaded = ClientConfiguration.Load(configuration);
        (loaded with
        {
            Destinations = [.. loaded.Destinations.Select(destination => destination with { RotationSample = 48 })],
        }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var unset = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, unset.ExitCode, unset.All);
        AssertLine(unset, $"offline warning: the default, after {DestinationConfiguration.DefaultOfflineWarningDays} days away");

        var result = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory, "--offline-warning-days", "3");

        Assert.AreEqual(0, result.ExitCode, result.All);
        var vault = ClientConfiguration.Load(configuration).Destinations.Single();
        Assert.AreEqual(3, vault.OfflineWarningDays);
        Assert.AreEqual(48, vault.RotationSample, "the edit must carry back what it did not change");

        var shown = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, shown.ExitCode, shown.All);
        AssertLine(shown, "offline warning: after 3 days away");

        var one = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory, "--offline-warning-days", "1");
        Assert.AreEqual(0, one.ExitCode, one.All);
        var shownOne = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        AssertLine(shownOne, "offline warning: after 1 day away");

        var cleared = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory, "--offline-warning-days", "0");

        Assert.AreEqual(0, cleared.ExitCode, cleared.All);
        Assert.IsNull(ClientConfiguration.Load(configuration).Destinations.Single().OfflineWarningDays);
    }

    [TestMethod]
    public async Task DestinationSettings_ARotationSample_IsSetAndShown_AndZeroReturnsItToTheDefault()
    {
        // How many keys a pass's rotating sample asks about there (ADR-0035
        // Amendment 4). Set alone, it keeps the destination's other settings.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var configuration = Path.Combine(_harness.StateDirectory, "config.json");
        var loaded = ClientConfiguration.Load(configuration);
        (loaded with
        {
            Destinations = [.. loaded.Destinations.Select(destination => destination with { NewBackupProofShare = 32 })],
        }).Save(configuration);

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var unset = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, unset.ExitCode, unset.All);
        AssertLine(unset, $"rotating sample: the default, {DestinationConfiguration.DefaultRotationSample} keys a pass");

        var result = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory, "--rotation-sample", "48");

        Assert.AreEqual(0, result.ExitCode, result.All);
        var vault = ClientConfiguration.Load(configuration).Destinations.Single();
        Assert.AreEqual(48, vault.RotationSample);
        Assert.AreEqual(32, vault.NewBackupProofShare, "the edit must carry back what it did not change");

        var shown = await RunAgainstServiceAsync("destination-settings", "vault", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, shown.ExitCode, shown.All);
        AssertLine(shown, "rotating sample: 48 keys a pass");

        var cleared = await RunAgainstServiceAsync(
            "destination-settings", "vault", "--state", _harness.StateDirectory, "--rotation-sample", "0");

        Assert.AreEqual(0, cleared.ExitCode, cleared.All);
        Assert.IsNull(ClientConfiguration.Load(configuration).Destinations.Single().RotationSample);
    }

    [TestMethod]
    public async Task DestinationSettings_AnObjectStoreWithNoCadence_IsSaidNeverToBeDrilled()
    {
        // A bucket or a container is drilled only on a cadence written for
        // it, as a peer is: every read there is a request its provider may
        // charge for (ADR-0091, ADR-0093). The scheduler keeps that rule, so
        // the read-out may not promise the local path's default instead.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        DeclareStore();
        DeclareContainer();

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        foreach (var name in new[] { "cloud", "container" })
        {
            var shown = await RunAgainstServiceAsync("destination-settings", name, "--state", _harness.StateDirectory);
            Assert.AreEqual(0, shown.ExitCode, shown.All);
            var drill = shown.All.Split('\n').Single(line => line.StartsWith("drill every:", StringComparison.Ordinal));
            Assert.IsTrue(
                System.Text.RegularExpressions.Regex.IsMatch(
                    drill.TrimEnd('\r'), "^drill every: never — a [a-z0-9-]+ destination is drilled only on a cadence written for it$"),
                drill);
        }
    }

    [TestMethod]
    public async Task DestinationSettings_ANameNothingDeclares_FailsNamingIt()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var result = await RunAgainstServiceAsync(
            "destination-settings", "nowhere", "--state", _harness.StateDirectory, "--transfer-limit", "2 MiB/s");

        Assert.AreNotEqual(0, result.ExitCode, result.All);
        Assert.Contains("nowhere", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DestinationCredentials_SealsTheSecretFromTheEnvironment_AndTheServiceHoldsIt()
    {
        // The secret is named by an environment variable, never typed as an
        // argument a process listing or a shell history would keep, and it
        // reaches the service sealed to its recipient key (NFR-SEC-009).
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        DeclareStore();
        var secretVariable = "FBP_HOST_TEST_S3_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(secretVariable, "fbp/cli+secret=key/0123456789abcdef");
        try
        {
            await using var runtime = await StartServiceAsync();
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            var result = await RunAgainstServiceAsync(
                "destination-credentials", "cloud", "--state", _harness.StateDirectory,
                "--access-key-id", "FBPKEYID0001", "--secret-env", secretVariable);

            Assert.AreEqual(0, result.ExitCode, result.All);
            Assert.Contains("FBPKEYID0001", result.All, StringComparison.Ordinal);
            Assert.DoesNotContain("cli+secret", result.All, StringComparison.Ordinal);

            var held = runtime.DestinationCredentials.TryLoad(StoreId);
            Assert.IsNotNull(held);
            Assert.AreEqual("FBPKEYID0001", held.AccessKeyId);
            Assert.AreEqual("fbp/cli+secret=key/0123456789abcdef", held.SecretAccessKey);
        }
        finally
        {
            Environment.SetEnvironmentVariable(secretVariable, null);
        }
    }

    [TestMethod]
    public async Task DestinationCredentials_WithTheSecretVariableUnset_FailsNamingIt_AndStoresNothing()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        DeclareStore();

        await using var runtime = await StartServiceAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var unset = "FBP_HOST_TEST_UNSET_" + Guid.NewGuid().ToString("N");
        var result = await RunAgainstServiceAsync(
            "destination-credentials", "cloud", "--state", _harness.StateDirectory,
            "--access-key-id", "FBPKEYID0001", "--secret-env", unset);

        Assert.AreNotEqual(0, result.ExitCode, result.All);
        Assert.Contains(unset, result.All, StringComparison.Ordinal);
        Assert.IsFalse(runtime.DestinationCredentials.Holds(StoreId));
    }

    [TestMethod]
    public async Task DestinationCredentials_AnAccountKeyFromTheEnvironment_IsSealed_AndTheServiceHoldsIt()
    {
        // An Azure Blob container's account key, read the way a secret
        // access key is: from a variable the person names, never an argument
        // (NFR-SEC-009, ADR-0093).
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        DeclareContainer();
        var keyVariable = "FBP_HOST_TEST_AZURE_KEY_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(keyVariable, AzureBlobTestServer.DefaultAccountKey);
        try
        {
            await using var runtime = await StartServiceAsync();
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            var result = await RunAgainstServiceAsync(
                "destination-credentials", "container", "--state", _harness.StateDirectory, "--account-key-env", keyVariable);

            Assert.AreEqual(0, result.ExitCode, result.All);
            Assert.Contains("account key", result.All, StringComparison.Ordinal);
            Assert.DoesNotContain(AzureBlobTestServer.DefaultAccountKey, result.All, StringComparison.Ordinal);

            var held = runtime.DestinationCredentials.TryLoadAzureBlob(ContainerId);
            Assert.IsNotNull(held);
            Assert.AreEqual(Storage.AzureBlob.AzureBlobCredentialKind.SharedKey, held.Kind);
            Assert.AreEqual(AzureBlobTestServer.DefaultAccountKey, held.Secret);
        }
        finally
        {
            Environment.SetEnvironmentVariable(keyVariable, null);
        }
    }

    [TestMethod]
    public async Task DestinationCredentials_ASharedAccessSignatureFromTheEnvironment_IsSealed_AndItsExpiryIsSaid()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        DeclareContainer();
        const string token = "sv=2024-11-04&sr=c&sp=racwdl&se=2099-12-31T00%3A00%3A00Z&spr=https&sig=AbC%2Bd%2Fe%3D";
        var tokenVariable = "FBP_HOST_TEST_AZURE_SAS_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(tokenVariable, token);
        try
        {
            await using var runtime = await StartServiceAsync();
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            var result = await RunAgainstServiceAsync(
                "destination-credentials", "container", "--state", _harness.StateDirectory, "--sas-env", tokenVariable);

            Assert.AreEqual(0, result.ExitCode, result.All);
            Assert.Contains("2099-12-31", result.All, StringComparison.Ordinal);
            Assert.DoesNotContain("AbC", result.All, StringComparison.Ordinal);

            var held = runtime.DestinationCredentials.TryLoadAzureBlob(ContainerId);
            Assert.IsNotNull(held);
            Assert.AreEqual(Storage.AzureBlob.AzureBlobCredentialKind.SharedAccessSignature, held.Kind);
            Assert.AreEqual(token, held.Secret);
        }
        finally
        {
            Environment.SetEnvironmentVariable(tokenVariable, null);
        }
    }

    [TestMethod]
    public async Task DestinationCredentials_NamingTwoSecretsOrNone_IsRefusedBeforeAnythingIsSent()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        DeclareContainer();
        var keyVariable = "FBP_HOST_TEST_AZURE_KEY_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(keyVariable, AzureBlobTestServer.DefaultAccountKey);
        try
        {
            await using var runtime = await StartServiceAsync();
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            var both = await RunAgainstServiceAsync(
                "destination-credentials", "container", "--state", _harness.StateDirectory,
                "--account-key-env", keyVariable, "--sas-env", keyVariable);
            Assert.AreNotEqual(0, both.ExitCode, both.All);
            Assert.Contains("--account-key-env", both.All, StringComparison.Ordinal);
            Assert.Contains("--sas-env", both.All, StringComparison.Ordinal);

            var none = await RunAgainstServiceAsync(
                "destination-credentials", "container", "--state", _harness.StateDirectory);
            Assert.AreNotEqual(0, none.ExitCode, none.All);
            Assert.Contains("--secret-env", none.All, StringComparison.Ordinal);

            var orphanedId = await RunAgainstServiceAsync(
                "destination-credentials", "container", "--state", _harness.StateDirectory,
                "--access-key-id", "FBPKEYID0001", "--account-key-env", keyVariable);
            Assert.AreNotEqual(0, orphanedId.ExitCode, orphanedId.All);
            Assert.Contains("--access-key-id", orphanedId.All, StringComparison.Ordinal);

            Assert.IsFalse(runtime.DestinationCredentials.Holds(ContainerId));
        }
        finally
        {
            Environment.SetEnvironmentVariable(keyVariable, null);
        }
    }

    private const string ContainerId = "4141414141414141414141414141414a";

    /// <summary>Adds an Azure Blob destination named "container" beside the harness's vault.</summary>
    private void DeclareContainer()
    {
        var path = Path.Combine(_harness.StateDirectory, "config.json");
        var configuration = ClientConfiguration.Load(path);
        (configuration with
        {
            Destinations =
            [
                .. configuration.Destinations,
                new DestinationConfiguration
                {
                    Id = ContainerId, Name = "container", Kind = DestinationKind.AzureBlob,
                    Account = "fbptestaccount", Container = "family-backups",
                },
            ],
        }).Save(path);
    }

    private const string StoreId = "5353535353535353535353535353535a";

    /// <summary>Adds an S3-compatible destination named "cloud" beside the harness's vault.</summary>
    private void DeclareStore()
    {
        var path = Path.Combine(_harness.StateDirectory, "config.json");
        var configuration = ClientConfiguration.Load(path);
        (configuration with
        {
            Destinations =
            [
                .. configuration.Destinations,
                new DestinationConfiguration
                {
                    Id = StoreId, Name = "cloud", Kind = DestinationKind.S3,
                    Endpoint = "https://objects.example.net", Bucket = "family-backups",
                },
            ],
        }).Save(path);
    }

    /// <summary>
    /// The client half of the provisioning ceremony, under a salt the caller
    /// chooses: the write bundle sealed to the service's recipient key, as hex.
    /// </summary>
    private static string SealProvision(string recipientHex, string passphraseText, byte[] salt)
    {
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        using var passphrase = Passphrase.Create(passphraseText);
        using var authority = WriteOnlyDerivation.Derive(passphrase, parameters, salt, KdfValidationMode.OpenRepository);
        return Convert.ToHexStringLower(
            WriteOnlyProvisioning.SealProvision(Convert.FromHexString(recipientHex), authority, salt, parameters));
    }

    /// <summary>Runs a CLI verb against the service this harness started, with no direct-mode flags.</summary>
    private static Task<HostHarness.Invocation> RunAgainstServiceAsync(params string[] args) =>
        HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            args);

    /// <summary>Runs a CLI verb as a client of the running service: no direct-mode options appended.</summary>
    private static Task<HostHarness.Invocation> ServiceCliAsync(params string[] args) =>
        HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            args);

    private async Task<ServiceRuntime> StartServiceAsync()
    {
        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
            },
            _timeout.Token);
    }
}
