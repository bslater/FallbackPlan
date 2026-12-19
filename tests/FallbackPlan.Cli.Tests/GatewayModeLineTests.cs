using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The line a verb's report opens with, saying who runs it, read whole
/// (NFR-UX-002, ADR-0031 Amendment 76): the service holding the writer role
/// over the state, the paired service over the remote binding, or this
/// command itself.
/// </summary>
[TestClass]
public sealed class GatewayModeLineTests
{
    [TestMethod]
    public void TheLocalServicesLine_NamesTheStateItHolds() =>
        Assert.AreEqual(
            "mode: service — the service holding the writer role for '/var/lib/fallbackplan' will run this.",
            OperationGateway.LocalMode("/var/lib/fallbackplan"));

    [TestMethod]
    public void ThePairedServicesLine_NamesWhereItIs() =>
        Assert.AreEqual(
            "mode: service (remote) — the paired service at hub.example:17443 will run this.",
            OperationGateway.RemoteMode("hub.example", 17443));

    [TestMethod]
    public void DirectModesLine_NamesTheStateThisCommandHolds() =>
        Assert.AreEqual(
            "mode: direct — this command holds the writer role for '/var/lib/fallbackplan'.",
            DirectGateway.ModeOf("/var/lib/fallbackplan"));
}
