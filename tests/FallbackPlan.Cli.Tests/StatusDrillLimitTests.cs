using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// A drill that passed with a stated limit, on a destination's row of
/// <c>status</c> (FR-DRL-002, ADR-0054 Amendment 2, ADR-0054 Amendment 10).
/// The limit is the second answer with a qualifier, so the token still says
/// the drill passed. It must not read as a plain pass, which overstates by
/// exactly what the limit says. A write-only set's drill proves the road back
/// as far as the sealed content and says that on its token. Any other limit
/// says the drill had one. Either way the limit's own words go on a line of
/// their own under the row. From contract 1.116 the row says whether its limit
/// is the sealed content, whatever language the limit is in, and only a row
/// from an older service is read by its words (ADR-0054 Amendment 13).
/// </summary>
/// <remarks>
/// A failed drill's token is its failure alone, whatever its row holds, and a
/// destination never drilled has no limit to give.
/// </remarks>
[TestClass]
public sealed class StatusDrillLimitTests
{
    private const string Sealed =
        "content sealed: this set is write-only, so the service could prove the road back only as far as the sealed content.";

    private const string Archived =
        "content archived: the store holds what 2 sampled file(s) need only in an archival tier.";

    private static readonly ulong Drilled =
        (ulong)DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    [TestMethod]
    public void APassToTheSealedContent_SaysHowFarItProved() =>
        Assert.AreEqual(
            "drill:ok@2026-12-06 (as far as the sealed content)",
            CliApplication.DescribeDrill(Row(Drilled, failure: null, limit: Sealed, readBytes: null)));

    [TestMethod]
    public void APassToTheSealedContent_WhoseRowKeptItsRead_SaysBoth() =>
        Assert.AreEqual(
            "drill:ok@2026-12-06 (as far as the sealed content, read 1863 bytes)",
            CliApplication.DescribeDrill(Row(Drilled, failure: null, limit: Sealed, readBytes: 1_863)));

    [TestMethod]
    public void APassTheRowCallsSealed_InAnotherLanguage_SaysHowFarItProved() =>
        Assert.AreEqual(
            "drill:ok@2026-12-06 (as far as the sealed content)",
            CliApplication.DescribeDrill(Row(Drilled, failure: null, limit: "contenu scellé : cet ensemble est en écriture seule.",
                readBytes: null, contentSealed: true)));

    [TestMethod]
    public void APassTheRowCallsOtherwise_WhoseWordsOpenAsSealed_SaysItHadALimit() =>
        Assert.AreEqual(
            "drill:ok@2026-12-06 (with a limit)",
            CliApplication.DescribeDrill(Row(Drilled, failure: null, limit: Sealed, readBytes: null, contentSealed: false)));

    [TestMethod]
    public void APassWithAnyOtherLimit_SaysItHadOne() =>
        Assert.AreEqual(
            "drill:ok@2026-12-06 (with a limit, read 1863 bytes)",
            CliApplication.DescribeDrill(Row(Drilled, failure: null, limit: Archived, readBytes: 1_863)));

    [TestMethod]
    public void APassWithALimit_GivesTheLimitsWordsUnderTheRow() =>
        Assert.AreEqual(
            $"drill limit: {Archived}",
            CliApplication.DescribeDrillLimit(Row(Drilled, failure: null, limit: Archived, readBytes: null)));

    [TestMethod]
    public void APassWithNoLimit_GivesNoLineUnderTheRow() =>
        Assert.IsNull(CliApplication.DescribeDrillLimit(Row(Drilled, failure: null, limit: null, readBytes: 1_863)));

    [TestMethod]
    public void AFailedDrill_GivesNoLimit_OnItsTokenOrUnderTheRow()
    {
        var row = Row(Drilled, failure: "the replica would not open", limit: Sealed, readBytes: 512);
        Assert.AreEqual("drill:FAILED@2026-12-06", CliApplication.DescribeDrill(row));
        Assert.IsNull(CliApplication.DescribeDrillLimit(row));
    }

    [TestMethod]
    public void ADestinationNeverDrilled_GivesNoLineUnderTheRow() =>
        Assert.IsNull(CliApplication.DescribeDrillLimit(Row(drilledAt: null, failure: null, limit: null, readBytes: null)));

    private static DestinationStatusDescriptor Row(
        ulong? drilledAt, string? failure, string? limit, long? readBytes, bool? contentSealed = null) =>
        new("vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null, "other-drive", "verified",
            DrilledAt: drilledAt, DrillFiles: 1, DrillFailure: failure, DrillLimit: limit, DrillReadBytes: readBytes,
            DrillContentSealed: contentSealed);
}
