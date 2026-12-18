using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Whether a destination's last drill was held at the sealed content, as the
/// status matrix says it (FR-DRL-002, ADR-0054 Amendment 13): by the pair's
/// row where the row says, whatever language its limit is in, and by the
/// limit's words where the row was written before it could say.
/// </summary>
/// <remarks>
/// A row written before ledger schema 17 holds a limit the drill wrote in
/// English, so its words are a reading of it. A row written since says, and
/// its words are not read. A drill that stated no limit, or failed, says
/// nothing of one.
/// </remarks>
[TestClass]
public sealed class DrillContentSealedTests
{
    private const string SealedWords =
        "content sealed: this set is write-only, so the service could prove the road back only as far as the sealed content.";

    private const string ArchivedWords =
        "content archived: the store holds what 2 sampled file(s) need only in an archival tier.";

    [TestMethod]
    [DataRow(SealedWords, true, DisplayName = "an older row's sealed words")]
    [DataRow(ArchivedWords, false, DisplayName = "an older row's other limit")]
    public void AnOlderRow_IsReadByItsLimitsWords(string limit, bool expected) =>
        Assert.AreEqual(expected, ServiceCommandHandler.DrillContentSealed(Row(limit, mark: null)));

    [TestMethod]
    [DataRow("contenu scellé : cet ensemble est en écriture seule.", true, DisplayName = "a sealed limit in another language")]
    [DataRow(SealedWords, false, DisplayName = "the sealed words on a row that says otherwise")]
    public void ARowThatSays_IsReadByWhatItSays(string limit, bool mark) =>
        Assert.AreEqual(mark, ServiceCommandHandler.DrillContentSealed(Row(limit, mark)));

    [TestMethod]
    public void ADrillWithNoLimit_SaysNothingOfOne()
    {
        Assert.IsNull(ServiceCommandHandler.DrillContentSealed(Row(limit: null, mark: true)));
        Assert.IsNull(ServiceCommandHandler.DrillContentSealed(null));
    }

    private static DestinationSyncRecord Row(string? limit, bool? mark) => new()
    {
        SetId = new string('a', 32),
        Destination = "vault",
        State = DestinationSyncState.InSync,
        LastAttemptAt = 1_000,
        DrilledAt = 900,
        DrillFiles = 3,
        DrillLimit = limit,
        DrillContentSealed = mark,
    };
}
