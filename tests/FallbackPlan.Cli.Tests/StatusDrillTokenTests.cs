using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The last restore drill on a destination's row of <c>status</c>
/// (FR-DRL-002, ADR-0054): never run, run and passed, run and failed, three
/// states rather than two. A passed drill whose row kept what it read says so
/// beside it (contract 1.108, ADR-0054 Amendment 9), since that read is what a
/// destination that bills its reads charged for the drill.
/// </summary>
/// <remarks>
/// A row that kept no read, from a drill that counted nothing or a service
/// before 1.108, says nothing of it, which is not nothing read. A failed
/// drill's token is its failure alone.
/// </remarks>
[TestClass]
public sealed class StatusDrillTokenTests
{
    private static readonly ulong Drilled =
        (ulong)DateTimeOffset.Parse("2026-12-06T12:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    [TestMethod]
    public void APassedDrillWhoseRowKeptItsRead_SaysWhatItRead() =>
        Assert.AreEqual("drill:ok@2026-12-06 (read 1863 bytes)", CliApplication.DescribeDrill(Row(Drilled, failure: null, readBytes: 1_863)));

    [TestMethod]
    public void APassedDrillWhoseRowKeptNoRead_SaysOnlyThatItPassed() =>
        Assert.AreEqual("drill:ok@2026-12-06", CliApplication.DescribeDrill(Row(Drilled, failure: null, readBytes: null)));

    [TestMethod]
    public void AFailedDrill_SaysOnlyThatItFailed() =>
        Assert.AreEqual("drill:FAILED@2026-12-06", CliApplication.DescribeDrill(Row(Drilled, failure: "the replica would not open", readBytes: 512)));

    [TestMethod]
    public void ADestinationNeverDrilled_SaysSo() =>
        Assert.AreEqual("drill:never", CliApplication.DescribeDrill(Row(drilledAt: null, failure: null, readBytes: null)));

    private static DestinationStatusDescriptor Row(ulong? drilledAt, string? failure, long? readBytes) =>
        new("vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null, "other-drive", "verified",
            DrilledAt: drilledAt, DrillFiles: 1, DrillFailure: failure, DrillReadBytes: readBytes);
}
