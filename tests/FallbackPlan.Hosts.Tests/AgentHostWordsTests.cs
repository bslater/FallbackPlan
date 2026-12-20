using System.Globalization;
using FallbackPlan.Agent;
using Resources = FallbackPlan.Agent.Resources;
using FallbackPlan.Protocol;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What the agent's verbs print, in each of the cases they choose between, is
/// one whole sentence of its own (NFR-UX-002, ADR-0031 Amendment 8).
/// </summary>
/// <remarks>
/// A line that once filled a phrase into another sentence — how to apply a
/// service definition, whom the snapshot helper admits, which role a peer
/// records — now chooses between whole sentences, one resource each, so that
/// a translation reads each case as a person does. The verbs that print them
/// are held where they are tested; these name the cases and the words.
/// </remarks>
[TestClass]
public sealed class AgentHostWordsTests
{
    [TestMethod]
    [DataRow(
        "systemd",
        "# To apply: write it to /etc/systemd/system/fp.service, then "
        + "`sudo systemctl daemon-reload && sudo systemctl enable --now fp`.")]
    [DataRow(
        "launchd",
        "# To apply: write it to /Library/LaunchDaemons/com.fp.plist (owned by root), then "
        + "`sudo launchctl load /Library/LaunchDaemons/com.fp.plist`.")]
    [DataRow("windows", "# To apply: run the commands above from an elevated prompt.")]
    public void HowToApplyADefinition_IsOneSentence_ForEachTarget(string target, string expected) =>
        Assert.AreEqual(expected, AgentHost.ApplyLine(target, "fp", "com.fp"));

    [TestMethod]
    [DataRow(
        "windows", null, "S-1-5-80-1",
        "# It runs as LocalSystem and admits the administrators and NT SERVICE\\FallbackPlan, the agent's "
        + "account, by its security identifier, S-1-5-80-1.")]
    [DataRow(
        "windows", "DOMAIN\\backup", "DOMAIN\\backup",
        "# It runs as LocalSystem and admits the administrators and DOMAIN\\backup, the account the agent's "
        + "service runs as.")]
    [DataRow(
        "systemd", "backup", "backup",
        "# It runs as root and admits root and backup, the account the agent's service runs as.")]
    public void WhomTheSnapshotHelperAdmits_IsOneSentence(
        string target, string? account, string admitted, string expected) =>
        Assert.AreEqual(expected, AgentHost.HelperAdmits(target, account, "FallbackPlan", admitted));

    [TestMethod]
    [DataRow(PeerRole.StoresHere, "stores-here (this device may store objects there)")]
    [DataRow(PeerRole.StoresForUs, "stores-for-us (this device is a client or a source they store for)")]
    [DataRow(PeerRole.Both, "both (this device may store objects there, and is a client or a source they store for)")]
    public void TheRoleAPeerRecords_IsNamedWithWhatItMeans(PeerRole role, string expected) =>
        Assert.AreEqual(expected, AgentHost.DescribeRole(role));

    [TestMethod]
    public void ARoleThisBuildHasNeverHeardOf_IsSaidAsItsNumber() =>
        Assert.AreEqual("9", AgentHost.DescribeRole((PeerRole)9));

    [TestMethod]
    public void ALineTheAgentLabels_IsSaidWhole_ItsLabelAWordOfTheMessage()
    {
        // ADR-0031 Amendment 108: a label is a word a translation says too.
        Assert.AreEqual("error: the reason", Resources.Strings.FormatAgentHost_ErrorLine("the reason"));
        Assert.AreEqual("warning: the reason", Resources.Strings.FormatAgentHost_WarningLine("the reason"));
        Assert.AreEqual("acknowledged 1b8abb44.", Resources.Strings.FormatAgentHost_Acknowledged("1b8abb44"));
        Assert.AreEqual("owner          ben", Resources.Strings.FormatAgentHost_OwnerCreated("ben"));
    }

    [TestMethod]
    public void APairingThatDidNotComplete_SaysWhy_OrThatThePeerWentAway()
    {
        Assert.AreEqual(
            "pairing did not complete: The operator declined the pairing.",
            AgentHost.PairingFailed("The operator declined the pairing."));
        Assert.AreEqual("pairing did not complete: the peer went away.", AgentHost.PairingFailed(null));
    }

    [TestMethod]
    public void ARunLinesTime_IsTheGregorianUtcStamp_InEveryCulture()
    {
        var at = new DateTimeOffset(2026, 12, 18, 1, 2, 3, TimeSpan.FromHours(10));
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            Assert.AreEqual("2026-12-17 15:02:03Z", AgentHost.Stamp(at));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
