using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The agent's verbs that a running service answers only for a signed-in
/// owner know that refusal by its mark, not its words (FR-USR-001, ADR-0045's
/// 2026-12 amendment).
/// </summary>
/// <remarks>
/// <c>reattribute</c> and <c>acknowledge-claim</c> carry no session, so the
/// service's gate refuses them once the installation has accounts. The verb
/// then says how to do it instead. It once told that refusal by finding
/// "signed in" in its message, which a translated message no longer holds,
/// and which another refusal could hold by chance. These answer the verbs
/// from a stand-in service, so the refusal's words are whatever the test
/// says.
/// </remarks>
[TestClass]
public sealed class SignInRefusalTests : IDisposable
{
    private const string RepositoryIdHex = "0123456789abcdef0123456789abcdef";

    private readonly HostHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [TestMethod]
    [DataRow("reattribute", "Re-point the replica from the console")]
    [DataRow("acknowledge-claim", "Acknowledge the claim from the console")]
    public async Task AVerbRefusedForWantOfASession_SaysWhatToDoInstead_WhateverTheRefusalsWords(
        string verb, string insteadSays)
    {
        const string Translated = "Cette connexion ne s'est pas identifiée.";
        var result = await RunAgainstAsync(
            new ServiceError(ServiceErrorReason.Refused, Translated) { SessionRefusal = SessionRefusal.NotSignedIn },
            verb);

        Assert.AreEqual(1, result.ExitCode, result.Output);
        Assert.Contains(Translated, result.Error, StringComparison.Ordinal);
        Assert.Contains(insteadSays, result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow("reattribute", "Re-point the replica from the console")]
    [DataRow("acknowledge-claim", "Acknowledge the claim from the console")]
    public async Task ARefusalThatOnlyMentionsSigningIn_IsNotTakenForTheGates(string verb, string insteadSays)
    {
        const string Mentions = "Only the owner, signed in, may do this.";
        var result = await RunAgainstAsync(new ServiceError(ServiceErrorReason.Refused, Mentions), verb);

        Assert.AreEqual(1, result.ExitCode, result.Output);
        Assert.Contains(Mentions, result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(insteadSays, result.Error, StringComparison.Ordinal);
    }

    private async Task<HostHarness.Invocation> RunAgainstAsync(ServiceError answer, string verb)
    {
        Directory.CreateDirectory(_harness.StateDirectory);
        await using var socket = LocalServiceListener.Start(new Refusing(answer), _harness.StateDirectory);
        string[] args = verb == "reattribute"
            ? [verb, "--state", _harness.StateDirectory, "--repository", RepositoryIdHex, "--to", "ABCDEF"]
            : [verb, "--state", _harness.StateDirectory, "--repository", RepositoryIdHex];
        return await HostHarness.RunAsync(AgentHost.RunAsync, args);
    }

    /// <summary>Answers every command with one refusal.</summary>
    private sealed class Refusing(ServiceError answer) : IFallbackPlanService
    {
        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ServiceResult>(answer);

        public async IAsyncEnumerable<JobProgressEvent> WatchAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }
    }
}
