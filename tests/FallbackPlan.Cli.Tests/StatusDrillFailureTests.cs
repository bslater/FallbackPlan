using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// Why a destination's last drill failed, on a line of its own under its row
/// of <c>status</c> (FR-DRL-002, ADR-0054 Amendment 11). The token says only
/// <c>drill:FAILED@date</c>, which tells a person that recovery from there is
/// not known to work and nothing of what to look at. The drill's own words
/// say that, and they name no file, so they go wherever the status matrix
/// goes.
/// </summary>
/// <remarks>
/// A passed drill has no failure line, whatever else its row holds. A
/// destination never drilled has none either.
/// </remarks>
[TestClass]
public sealed class StatusDrillFailureTests
{
    private const string Failure = "a restore drill found 1 object(s) missing from the replica";

    private static readonly ulong Drilled =
        (ulong)DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    [TestMethod]
    public void AFailedDrill_GivesItsWordsUnderTheRow() =>
        Assert.AreEqual(
            $"drill failed: {Failure}",
            CliApplication.DescribeDrillFailure(Row(Drilled, failure: Failure, limit: null)));

    [TestMethod]
    public void APassedDrill_GivesNoFailureLine_EvenWithALimit() =>
        Assert.IsNull(CliApplication.DescribeDrillFailure(Row(Drilled, failure: null, limit: "content sealed: this set is write-only.")));

    [TestMethod]
    public void ADestinationNeverDrilled_GivesNoFailureLine() =>
        Assert.IsNull(CliApplication.DescribeDrillFailure(Row(drilledAt: null, failure: null, limit: null)));

    private static DestinationStatusDescriptor Row(ulong? drilledAt, string? failure, string? limit) =>
        new("vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null, "other-drive", "verified",
            DrilledAt: drilledAt, DrillFiles: 0, DrillFailure: failure, DrillLimit: limit);
}
