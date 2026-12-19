using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What the command line says when a verb that names a backup's files is
/// asked without a passphrase, and when the set or the destination it reads
/// from will not answer, each read whole (FR-WOR-007, NFR-UX-002, ADR-0031
/// Amendment 75). Each ask opens with a sentence of its own; how to name the
/// passphrase follows it, the same for every ask.
/// </summary>
[TestClass]
public sealed class PassphraseAskSentencesTests
{
    private const string HowToName =
        " Name --passphrase-env <VAR>, the environment variable holding it, so a restore grant can be derived here (FR-WOR-007).";

    [TestMethod]
    [DataRow(nameof(PassphraseAsk.Restore), "A restore names the files a backup holds, so it needs the passphrase.")]
    [DataRow(nameof(PassphraseAsk.RestorePlan), "Planning a restore names the files a backup holds, so it needs the passphrase.")]
    [DataRow(nameof(PassphraseAsk.NoticeFiles), "A notice's files are named only by the backup, so naming them needs the passphrase.")]
    [DataRow(nameof(PassphraseAsk.Comparison), "A comparison names deleted files only from the backup, so naming them needs the passphrase.")]
    [DataRow(nameof(PassphraseAsk.RunChanges), "A run's changes name the files a backup holds, so they need the passphrase.")]
    [DataRow(nameof(PassphraseAsk.RunFailures), "A run's failures name the files a backup holds, so they need the passphrase.")]
    [DataRow(nameof(PassphraseAsk.SnapshotListing), "Listing a snapshot names the files a backup holds, so it needs the passphrase.")]
    [DataRow(nameof(PassphraseAsk.Receipt), "A restore receipt names the files a backup holds, so it needs the passphrase.")]
    public void AnAskWithoutAPassphrase_SaysWhatItNamesAndHowToNameIt(string ask, string opening) =>
        Assert.AreEqual(opening + HowToName, GrantedSources.NeedsPassphrase(Enum.Parse<PassphraseAsk>(ask)));

    [TestMethod]
    public async Task AnOpenWithoutAPassphrase_IsRefusedBeforeTheServiceIsAsked()
    {
        await using var client = new ScriptedClient();

        var refused = await Assert.ThrowsExactlyAsync<CliFailureException>(
            () => GrantedSources.OpenAsync(client, null, PassphraseAsk.NoticeFiles, _ => true, CancellationToken.None).AsTask());

        Assert.AreEqual(GrantedSources.NeedsPassphrase(PassphraseAsk.NoticeFiles), refused.Message);
        Assert.IsEmpty(client.Received, "nothing is asked of the service before the passphrase is named");
    }

    [TestMethod]
    public async Task ASetThatDoesNotAnswer_IsSaidWhole()
    {
        await using var client = new ScriptedClient();

        // A variable of this test's own, so no concurrent class reads it.
        var variable = "FBP_TEST_ASK_" + Guid.NewGuid().ToString("N")[..8];
        Environment.SetEnvironmentVariable(variable, "a passphrase no set is asked under");
        try
        {
            var refused = await Assert.ThrowsExactlyAsync<CliFailureException>(
                () => GrantedSources.OpenAsync(client, variable, PassphraseAsk.Comparison, _ => true, CancellationToken.None).AsTask());

            Assert.AreEqual("No backup set here answers to that name.", refused.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [TestMethod]
    public void ADestinationThatRefuses_IsSaidWhole() =>
        Assert.AreEqual(
            "The service would not open the copy at 'vault': Destination 'vault' is not configured.",
            GrantedSources.RefusedAt("vault", "Destination 'vault' is not configured."));

    /// <summary>
    /// Keeps what it was asked, and answers as an installation that publishes
    /// a grant recipient and holds no set.
    /// </summary>
    private sealed class ScriptedClient : IFallbackPlanClient
    {
        public List<ServiceCommand> Received { get; } = [];

        public ContractVersion ServiceContractVersion => ContractVersion.Current;

        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken)
        {
            Received.Add(command);
            return ValueTask.FromResult<ServiceResult>(command switch
            {
                DescribeServiceCommand => new ServiceDescriptionResult(
                    ContractVersion.Current.ToString(), "test", "machine", "/state", false, 0,
                    RestoreGrantRecipient: new string('0', 64)),
                ListBackupSetsCommand => new BackupSetsResult([]),
                _ => new AcknowledgedResult(),
            });
        }

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<JobProgressEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
