using System.Globalization;
using FallbackPlan.Cli;
using FallbackPlan.Domain.Status;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// A set's verification claim on its line of <c>status</c>, read whole
/// (NFR-UX-002, ADR-0031 Amendment 88): a coverage and the time of the pass
/// that proved it, never a bare tick, and nothing where no pass has proven
/// anything.
/// </summary>
[TestClass]
public sealed class StatusVerificationClaimTests
{
    private static readonly ulong Verified =
        (ulong)DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    [TestMethod]
    public void AClaim_IsItsCoverageAndWhenItWasProven() =>
        Assert.AreEqual(
            "  verified: 50 % of objects at 2026-12-06 12:00",
            CliApplication.DescribeVerification(new VerificationDetail(0.5, Verified)));

    [TestMethod]
    public void NoClaim_IsNothing() =>
        Assert.AreEqual(string.Empty, CliApplication.DescribeVerification(null));
}
