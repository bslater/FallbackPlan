using System.CommandLine;
using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The <c>jobs</c> verb against a running service (FR-SVC-018; ADR-0050): the
/// history newest first, one run's report read off its journal row — how
/// much of its plan it backed up included (FR-SVC-006, ADR-0088) — and
/// <c>jobs &lt;id&gt; --changes --failures</c> printing exactly what the
/// drill-down verbs answer — the requirement's "answers the same from the
/// CLI", held to the service's own answer rather than to a description of it
/// — and only with the passphrase named (FR-WOR-007, ADR-0089). Each listed
/// job says the language its detail was said in (NFR-UX-002, ADR-0238
/// Amendment 3), so a console reading another can mark it.
/// </summary>
/// <remarks>
/// <c>Cli.Tests/JobsVerbTests</c> holds the other half: the verb's wiring, and
/// its refusals with no service listening. Everything here needs the service,
/// because the journal is the running service's to write and the details are
/// read from the repository on demand.
/// </remarks>
[TestClass]
public sealed class JobsVerbServiceTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task Jobs_AgainstARunningService_ListsTheHistoryNewestFirstAndReportsARunFromItsRow()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        _harness.WriteSourceFile("one.txt", "1");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        var first = await RunBackupAsync(runtime, handler);
        _harness.WriteSourceFile("two.txt", "2");
        var second = await RunBackupAsync(runtime, handler);

        var history = await JobsAsync();
        Assert.AreEqual(0, history.ExitCode, history.All);
        var newer = history.Output.IndexOf(second.Id, StringComparison.Ordinal);
        var older = history.Output.IndexOf(first.Id, StringComparison.Ordinal);
        Assert.IsTrue(newer >= 0 && older >= 0, $"both runs belong in the history: {history.Output}");
        Assert.IsTrue(newer < older, $"the history reads newest first: {history.Output}");

        // A committed run backed up its whole plan (FR-SVC-006, ADR-0088),
        // and its row says so in those terms.
        Assert.IsNotNull(second.BytesBackedUp);
        Assert.AreEqual(second.TotalBytes, second.BytesBackedUp);
        Assert.IsNotNull(second.FilesBackedUp, "the row says how many of its files a run stored (contract 1.55)");
        Assert.AreEqual(second.TotalFiles, second.FilesBackedUp);

        // One run's report, in the words and numbers of its own row; its
        // state in the command line's word for it (ADR-0031 Amendment 103).
        Assert.AreEqual(JobState.Complete, second.State);
        var report = await JobsAsync(second.Id);
        Assert.AreEqual(0, report.ExitCode, report.All);
        var planned = second.TotalFiles is { } total ? Invariant($" of {total} planned") : string.Empty;
        foreach (var line in new[]
        {
            "state          complete",
            Invariant($"files          {second.FilesDone ?? 0}{planned} ({second.FilesReused ?? 0} unchanged, {second.FilesFailed ?? 0} failed)"),
            Invariant($"bytes          {second.BytesSeen ?? 0} read, {second.BytesStored ?? 0} newly stored"),
            Invariant($"backed up      {second.BytesBackedUp} of {second.TotalBytes} planned bytes"),
            Invariant($"stored         {second.FilesBackedUp} of {second.TotalFiles} planned files"),
            Invariant($"snapshot       {second.SnapshotId}"),
            Invariant($"detail         {second.Detail}"),
        })
        {
            AssertLine(report.Output, line);
        }

        AssertLineMatches(report.Output, "^started        [0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}$");
        AssertLineMatches(report.Output, "^took           [0-9]{2}:[0-9]{2}:[0-9]{2}$");
    }

    [TestMethod]
    public async Task Jobs_ChangesAndFailures_PrintWhatTheDrilldownVerbsAnswer()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        _harness.WriteSourceFile("keep.txt", "stays the same");
        var change = _harness.WriteSourceFile("change.txt", "first content");
        var gone = _harness.WriteSourceFile("gone.txt", "will be deleted");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
        var first = await RunBackupAsync(runtime, handler);

        // One of each kind of change, and more arrivals than a sample holds,
        // so the line owning up to the rest is printed too.
        File.WriteAllText(change, "second content, longer than the first");
        File.Delete(gone);
        for (var i = 0; i < 22; i++)
        {
            _harness.WriteSourceFile($"fresh-{i:d2}.txt", "newly arrived");
        }

        var second = await RunBackupAsync(runtime, handler);

        var source = (await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, _timeout.Token)).SourceId;
        Assert.IsInstanceOfType<JobChangesResult>(
            await handler.ExecuteAsync(new JobChangesCommand(second.Id, Source: source), _timeout.Token), out var changes);
        Assert.IsInstanceOfType<JobFailuresResult>(
            await handler.ExecuteAsync(new JobFailuresCommand(second.Id, Source: source), _timeout.Token), out var failures);
        Assert.IsTrue(
            changes.New.Count > changes.New.Sample.Count,
            "the case needs more arrivals than the default sample shows");

        // A run's files are the backup's, so asking for them takes the
        // passphrase (FR-WOR-007); without it the verb says which option
        // brings it.
        var refused = await JobsAsync(second.Id, "--changes");
        Assert.AreNotEqual(0, refused.ExitCode, refused.All);
        Assert.Contains("--passphrase-env", refused.All, StringComparison.Ordinal);
        Assert.DoesNotContain("fresh-00.txt", refused.All, StringComparison.Ordinal);

        var drilldown = await JobsAsync(
            second.Id, "--changes", "--failures", "--passphrase-env", _harness.PassphraseVariable);
        Assert.AreEqual(0, drilldown.ExitCode, drilldown.All);
        var printed = drilldown.Output;

        AssertLine(printed, Invariant($"vs {changes.BaselineSnapshotId}: {changes.Unchanged} unchanged"));
        foreach (var (label, bucket) in new[] { ("new", changes.New), ("changed", changes.Changed), ("removed", changes.Removed) })
        {
            AssertLine(printed, Invariant($"{bucket.Count} {label}"));
            foreach (var path in bucket.Sample)
            {
                AssertLine(printed, $"  {path}");
            }
        }

        AssertLine(printed, Invariant($"  … and {changes.New.Count - changes.New.Sample.Count} more"));
        AssertLine(printed, Invariant($"{failures.Failures} failure(s)"));

        // The set's first run has no predecessor, and says so instead of
        // diffing against nothing.
        var firstRun = await JobsAsync(first.Id, "--changes", "--passphrase-env", _harness.PassphraseVariable);
        Assert.AreEqual(0, firstRun.ExitCode, firstRun.All);
        AssertLine(firstRun.Output, "the set's first backup — everything is new");
    }

    [TestMethod]
    public async Task Jobs_AnIdTheJournalDoesNotHold_IsRefusedNamingIt()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

        var history = await JobsAsync();
        Assert.AreEqual(0, history.ExitCode, history.All);
        Assert.Contains("no jobs recorded yet.", history.Output, StringComparison.Ordinal);

        var unknown = new string('0', 32);
        var refused = await JobsAsync(unknown);
        Assert.AreNotEqual(0, refused.ExitCode);
        Assert.Contains($"No job '{unknown}' is in the journal", refused.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ListedJobs_SayTheLanguageEachDetailWasSaidIn()
    {
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var pseudo = runtime.Jobs.Begin("set-a", 1_000);
        var english = runtime.Jobs.Begin("set-b", 1_000);
        var silent = runtime.Jobs.Begin("set-c", 1_000);

        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("qps-ploc");
            runtime.Jobs.Transition(pseudo.Id, JobState.FailedPermanent, 2_000, "⟦Ţĥé ķéý ŵàš ŕéƒûšéð.⟧");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-NZ");
            runtime.Jobs.Transition(english.Id, JobState.FailedPermanent, 2_000, "The key was refused.");
            runtime.Jobs.Transition(silent.Id, JobState.Cancelled, 2_000);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Assert.IsInstanceOfType<JobsResult>(
            await handler.ExecuteAsync(new ListJobsCommand(ActiveOnly: false), _timeout.Token), out var listed);
        Assert.AreEqual("qps-ploc", listed.Jobs.Single(job => job.Id == pseudo.Id).DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("en", listed.Jobs.Single(job => job.Id == english.Id).DetailLanguage);
        Assert.IsNull(listed.Jobs.Single(job => job.Id == silent.Id).DetailLanguage, "a row that says nothing is in no language");
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private Task<HostHarness.Invocation> JobsAsync(params string[] arguments) =>
        HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            ["jobs", .. arguments, "--state", _harness.StateDirectory]);

    private async Task<JobDescriptor> RunBackupAsync(ServiceRuntime runtime, ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<JobAcceptedResult>(
            await handler.ExecuteAsync(new RunBackupCommand(null, Full: false), _timeout.Token),
            out var accepted);

        while (!runtime.Jobs.Jobs.Any(job =>
            job.Id == accepted.JobId && JobStateStore.HasSettled(job.State)))
        {
            await Task.Delay(25, _timeout.Token);
        }

        Assert.IsInstanceOfType<JobsResult>(
            await handler.ExecuteAsync(new ListJobsCommand(ActiveOnly: false), _timeout.Token), out var jobs);
        return jobs.Jobs.Single(job => job.Id == accepted.JobId);
    }

    private async Task<ServiceRuntime> StartAsync()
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

    private static string[] Lines(string text) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static void AssertLine(string text, string line) =>
        Assert.ContainsSingle(Lines(text).Where(said => said == line), text);

    private static void AssertLineMatches(string text, string pattern) =>
        Assert.ContainsSingle(Lines(text).Where(said => System.Text.RegularExpressions.Regex.IsMatch(said, pattern)), text);
}
