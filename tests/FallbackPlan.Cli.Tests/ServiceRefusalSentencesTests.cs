using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What the command line says when the service refuses a request, read whole
/// for each request it sends (NFR-UX-002, ADR-0031 Amendment 74): the sentence
/// names what was refused, and the service's own reason follows it unchanged.
/// An answer of the wrong kind names the request and the answer by their
/// types, which is what a report of that defect needs.
/// </summary>
[TestClass]
public sealed class ServiceRefusalSentencesTests
{
    private const string Reason = "No backup set named 'nonesuch' is configured.";

    /// <summary>Each request the command line sends, and how its refusal opens.</summary>
    public static IEnumerable<object[]> Requests =>
    [
        Row(new VerifyCommand("quick"), "The service refused the verification: "),
        Row(new CheckCommand("quick"), "The service refused the check: "),
        Row(new RunRestoreCommand("0123", null, "/restored"), "The service refused the restore: "),
        Row(new ResumeRestoreCommand("run-1"), "The service refused the restore: "),
        Row(new PlanRestoreCommand("0123", null), "The service refused the restore's plan: "),
        Row(new PlanResumeRestoreCommand("run-1"), "The service refused the restore's plan: "),
        Row(new ListRestoreRunsCommand(), "The service refused to list the restore runs left unfinished: "),
        Row(new ForgetRestoreRunCommand("run-1"), "The service refused to let the restore run go: "),
        Row(new VerifyDestinationCommand("docs", "vault", Full: false), "The service refused the destination's verification: "),
        Row(new RunDrillCommand("docs", "vault"), "The service refused the restore drill: "),
        Row(new ListNoticesCommand(IncludeAcknowledged: true), "The service refused to list the notices: "),
        Row(new NoticeNamesCommand("notice-1"), "The service refused to name the notice's files: "),
        Row(new SyncCommand("docs", "vault"), "The service refused the sync: "),
        Row(new ListBackupSetsCommand(), "The service refused to list the backup sets: "),
        Row(new PreviewSetChangesCommand("docs"), "The service refused the change preview: "),
        Row(new RetentionCommand(Apply: false), "The service refused the retention pass: "),
        Row(new DeleteSnapshotsCommand("set-1", ["0123"]), "The service refused the snapshot deletion: "),
        Row(new DescribeServiceCommand(), "The service refused to describe itself: "),
    ];

    [TestMethod]
    [DynamicData(nameof(Requests))]
    public void ARefusal_NamesWhatWasRefused_AndGivesTheServicesReason(ServiceCommand request, string opening) =>
        Assert.AreEqual(opening + Reason, ServiceGateway.Refused(request, Reason));

    [TestMethod]
    public void ARefusalOfARequestNotNamedHere_NamesItByItsType() =>
        Assert.AreEqual(
            "The service refused ListJobsCommand: " + Reason,
            ServiceGateway.Refused(new ListJobsCommand(ActiveOnly: true), Reason));

    [TestMethod]
    public async Task AVerificationTheServiceRefuses_IsSaidWhole()
    {
        await using var client = new ScriptedClient(new ServiceError(ServiceErrorReason.NotFound, Reason));
        var gateway = new ServiceGateway(client, "scripted", client);

        var refused = await Assert.ThrowsExactlyAsync<CliFailureException>(
            () => gateway.VerifyAsync("quick", CancellationToken.None).AsTask());

        Assert.AreEqual("The service refused the verification: " + Reason, refused.Message);
    }

    [TestMethod]
    public async Task ARestoreRunListTheServiceRefuses_IsSaidWhole()
    {
        await using var client = new ScriptedClient(new ServiceError(ServiceErrorReason.NotFound, Reason));
        var gateway = new ServiceGateway(client, "scripted", client);

        var refused = await Assert.ThrowsExactlyAsync<CliFailureException>(
            () => gateway.RestoreRunsAsync(CancellationToken.None).AsTask());

        Assert.AreEqual("The service refused to list the restore runs left unfinished: " + Reason, refused.Message);
    }

    [TestMethod]
    public async Task AnAnswerOfTheWrongKind_NamesTheRequestAndTheAnswer()
    {
        await using var client = new ScriptedClient(new AcknowledgedResult());
        var gateway = new ServiceGateway(client, "scripted", client);

        var refused = await Assert.ThrowsExactlyAsync<CliFailureException>(
            () => gateway.CheckAsync("quick", CancellationToken.None).AsTask());

        Assert.AreEqual("The service answered CheckCommand with AcknowledgedResult.", refused.Message);
    }

    private static object[] Row(ServiceCommand request, string opening) => [request, opening];

    /// <summary>Answers every request with <paramref name="answer"/>.</summary>
    private sealed class ScriptedClient(ServiceResult answer) : IFallbackPlanClient
    {
        public ContractVersion ServiceContractVersion => ContractVersion.Current;

        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            ValueTask.FromResult(answer);

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<JobProgressEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
