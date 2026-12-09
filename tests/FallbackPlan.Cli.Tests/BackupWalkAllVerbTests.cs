using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// <c>backup --walk-all</c> asks the service for a backup that walks every
/// folder, told nothing of what changed, without re-reading an unchanged file
/// (FR-SNP-012, ADR-0189 Amendment 6). <c>--full</c> asks for the full
/// backup, which walks every folder and reads every file again; with it the
/// flag changes nothing, so the two are taken together. A backup asked for
/// with neither lets the change journal say.
/// </summary>
[TestClass]
public sealed class BackupWalkAllVerbTests : IDisposable
{
    private readonly CliHarness _cli = new();

    [TestMethod]
    public async Task WalkAll_AsksTheServiceForAFullWalk_NotAFullBackup()
    {
        var sent = await BackUpAsync("--walk-all");

        Assert.IsTrue(sent.WalkInFull);
        Assert.IsFalse(sent.Full);
    }

    [TestMethod]
    public async Task Full_AsksForAFullBackup_WithOrWithoutWalkAll()
    {
        var full = await BackUpAsync("--full");
        Assert.IsTrue(full.Full);
        Assert.IsFalse(full.WalkInFull);

        var both = await BackUpAsync("--full", "--walk-all");
        Assert.IsTrue(both.Full, "a full backup walks every folder already, and reads every file again");
    }

    [TestMethod]
    public async Task ABackupAskedForWithNeither_LetsTheChangeJournalSay()
    {
        var plain = await BackUpAsync();

        Assert.IsFalse(plain.WalkInFull);
        Assert.IsFalse(plain.Full);
    }

    [TestMethod]
    public async Task TheHelp_SaysWhatWalkAllDoes()
    {
        var help = await CliHarness.RunRawAsync("backup", "--help");

        Assert.AreEqual(0, help.ExitCode, help.All);
        Assert.Contains("--walk-all", help.Output, StringComparison.Ordinal);

        // Help wraps a description to the width it is given.
        Assert.Contains(
            "Walk every folder, finding changes the change journal missed, without re-reading unchanged files.",
            Regex.Replace(help.Output, @"\s+", " "),
            StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public void Dispose() => _cli.Dispose();

    /// <summary>Runs <c>backup --set docs</c> with <paramref name="flags"/> against a scripted service, and gives back what it was asked.</summary>
    private async Task<RunBackupCommand> BackUpAsync(params string[] flags)
    {
        var state = Path.Combine(_cli.WorkPath, Guid.NewGuid().ToString("n")[..8]);
        var service = new ScriptedService();
        await using (LocalServiceListener.Start(service, state))
        {
            var result = await CliHarness.RunRawAsync(["backup", "--set", "docs", .. flags, "--state", state]);
            Assert.AreEqual(0, result.ExitCode, result.All);
        }

        return Assert.ContainsSingle(service.Received.OfType<RunBackupCommand>());
    }

    /// <summary>A service that accepts the backup and reports it complete at once.</summary>
    private sealed class ScriptedService : IFallbackPlanService
    {
        private const string JobId = "job-1";

        /// <summary>Every command asked of it, in order.</summary>
        public List<ServiceCommand> Received { get; } = [];

        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken)
        {
            lock (Received)
            {
                Received.Add(command);
            }

            return ValueTask.FromResult<ServiceResult>(command switch
            {
                RunBackupCommand => new JobAcceptedResult(JobId),
                ListJobsCommand => new JobsResult(
                    [new JobDescriptor(JobId, new string('a', 32), JobState.Complete, 1, 2, new string('e', 32), "2 file(s), 2 unchanged")]),
                _ => new ServiceError(ServiceErrorReason.NotFound, "not scripted"),
            });
        }

        public async IAsyncEnumerable<JobProgressEvent> WatchAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            yield break;
        }
    }
}
