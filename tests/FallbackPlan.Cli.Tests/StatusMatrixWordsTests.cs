using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain.Status;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The status matrix says a set's state, when it was last protected and when
/// it runs next in words of its own, and a line written beneath a set or on
/// standard error is labelled in words of its own (NFR-UX-002, NFR-OPS-002,
/// ADR-0031 Amendment 99).
/// </summary>
/// <remarks>
/// A state is said as the web console labels it, so the derived vocabulary of
/// architecture 10 §1.1 reads alike on both surfaces and no two states share a
/// word. The pseudo-localised run reads each label in a run whole; these read
/// each in English, through the service's answer and through a repository
/// read here.
/// </remarks>
[TestClass]
public sealed class StatusMatrixWordsTests : IDisposable
{
    private const ulong ObservedAt = 1_793_097_600_000;

    private readonly CliHarness _cli = new();

    [TestMethod]
    [DataRow(ProtectionState.NeverBackedUp, "Never backed up")]
    [DataRow(ProtectionState.Captured, "Captured")]
    [DataRow(ProtectionState.Protected, "Protected")]
    [DataRow(ProtectionState.Verified, "Verified")]
    [DataRow(ProtectionState.Degraded, "Degraded")]
    [DataRow(ProtectionState.Unrecoverable, "Unrecoverable")]
    public void EachState_IsSaidInAWordOfItsOwn(ProtectionState state, string word) =>
        Assert.AreEqual(word, CliApplication.StateWord(state));

    [TestMethod]
    public void AStateThisBuildHasNeverHeardOf_IsPrintedAsItsNumber_RatherThanGuessedAt() =>
        Assert.AreEqual("3", CliApplication.StateWord((ProtectionState)3));

    [TestMethod]
    public void AServicesSet_IsSaidByItsState_AndWhenItRunsNext_WithEachWarningLabelledBeneathIt()
    {
        var lines = ServiceLines(Set(ProtectionState.Captured, "2026-10-28 03:00", "only on the drive the files live on"));

        CollectionAssert.AreEqual(
            new[]
            {
                $"{"docs",-20} {"Captured",-15} next: 2026-10-28 03:00",
                $"{string.Empty,-20} warning: only on the drive the files live on",
            },
            lines);
    }

    [TestMethod]
    public void AServicesSetWithNoSchedule_IsSaidToRunByHand()
    {
        var lines = ServiceLines(Set(ProtectionState.NeverBackedUp, nextRun: null));

        CollectionAssert.AreEqual(new[] { $"{"docs",-20} {"Never backed up",-15} next: manual" }, lines);
    }

    [TestMethod]
    public void AServicesNotice_IsLabelled_AboveTheMatrix()
    {
        var lines = ServiceLines(Set(ProtectionState.Protected, "2026-10-28 03:00"), "a restore drill is overdue");

        CollectionAssert.AreEqual(
            new[]
            {
                "notice: a restore drill is overdue",
                $"{"docs",-20} {"Protected",-15} next: 2026-10-28 03:00",
            },
            lines);
    }

    [TestMethod]
    public void ASetReadHere_IsSaidByItsState_WhenItWasLastProtected_AndWhenItRunsNext()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);

        CliApplication.WriteLocalSetStatus(
            output, "docs", new BackupSetStatus(ProtectionState.Captured, null, ["only on the drive the files live on"]),
            lastCapturedAt: ObservedAt, nextRun: "2026-10-28 03:00");

        CollectionAssert.AreEqual(
            new[]
            {
                $"{"docs",-20} {"Captured",-15} last: 2026-10-27 10:40:00  next: 2026-10-28 03:00",
                $"{string.Empty,-20} warning: only on the drive the files live on",
            },
            Lines(output.ToString()));
    }

    [TestMethod]
    public async Task ARepositoryNeverBackedUp_SaysSoOfItsDefaultSet_InWordsAPersonReads()
    {
        await _cli.InitAsync();

        var status = await _cli.RunAsync("status");

        Assert.AreEqual(0, status.ExitCode, status.All);
        CollectionAssert.Contains(
            Lines(status.Output),
            $"{"(default)",-20} {"Never backed up",-15} last: never  next: manual",
            status.Output);
    }

    public void Dispose() => _cli.Dispose();

    private static BackupSetStatusDescriptor Set(ProtectionState state, string? nextRun, params string[] warnings) =>
        new("docs", new BackupSetStatus(state, null, warnings), nextRun, []);

    private static string[] ServiceLines(BackupSetStatusDescriptor set, params string[] notices)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);
        CliApplication.WriteServiceStatus(output, new StatusResult("hub", [set], ObservedAt, notices));
        return Lines(output.ToString());
    }

    private static string[] Lines(string text) =>
        text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToArray();
}
