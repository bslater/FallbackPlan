using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// Each token of the status matrix is a resource: a drill's and a sweep's, a
/// set's full walks, the changes waiting and the files the next backup must
/// fetch, what the last could not fetch or list, and how the set captures
/// (NFR-UX-002, ADR-0031 Amendment 104).
/// </summary>
/// <remarks>
/// In English each reads as it did, which the suite for each token holds: a
/// short key and its value, for a person scanning the matrix and for a script
/// reading it. A translation may keep a token or say it otherwise, so each is
/// read here in the pseudo culture as that culture's own, with its date or
/// count kept as it came.
/// </remarks>
[TestClass]
public sealed partial class StatusTokenWordsTests
{
    private const ulong At = 1_793_097_600_000;

    private static readonly Dictionary<string, Func<string>> Tokens = new(StringComparer.Ordinal)
    {
        ["a destination never drilled"] = () => CliApplication.DescribeDrill(Row(drilledAt: null)),
        ["a drill passed"] = () => CliApplication.DescribeDrill(Row(drilledAt: At)),
        ["a drill failed"] = () => CliApplication.DescribeDrill(Row(drilledAt: At, failure: "the replica would not open")),
        ["a sweep stalled"] = () => CliApplication.DescribeSweep(Row(sweep: new DeepSweepDescriptor(
            IntervalDays: 7, CircuitClosedAt: At, ReadThisCircuit: 1, LastReadAt: At, Stalls: 2, StalledOn: "blobs/data/ab/abcdef"))),
        ["a sweep closed past archived blobs"] = () => CliApplication.DescribeSweep(Row(sweep: new DeepSweepDescriptor(
            IntervalDays: 7, CircuitClosedAt: At, CircuitArchived: 3))),
        ["a sweep closed"] = () => CliApplication.DescribeSweep(Row(sweep: new DeepSweepDescriptor(IntervalDays: 7, CircuitClosedAt: At))),
        ["a sweep under way"] = () => CliApplication.DescribeSweep(Row(sweep: new DeepSweepDescriptor(
            IntervalDays: 7, CircuitClosedAt: null, ReadThisCircuit: 4, LastReadAt: At))),
        ["a sweep only asked for"] = () => CliApplication.DescribeSweep(Row(sweep: new DeepSweepDescriptor(IntervalDays: null, CircuitClosedAt: null))),
        ["a sweep never closed"] = () => CliApplication.DescribeSweep(Row(sweep: new DeepSweepDescriptor(IntervalDays: 7, CircuitClosedAt: null))),
        ["the last full walk"] = () => CliApplication.DescribeFullWalk(Set() with { LastFullWalkAt = At }),
        ["a full walk due"] = () => CliApplication.DescribeNextFullWalk(Set() with { NextFullWalkAt = At }, At),
        ["the next full walk"] = () => CliApplication.DescribeNextFullWalk(Set() with { NextFullWalkAt = At + 3_600_000 }, At),
        ["the changes waiting"] = () => CliApplication.DescribePending(Set() with { PendingChanges = new PendingChangesDescriptor(12, null, 5_000) }),
        ["a full walk waiting"] = () => CliApplication.DescribePending(
            Set() with { PendingChanges = new PendingChangesDescriptor(null, "its full walk is due", 5_000) }),
        ["the files to fetch"] = () => CliApplication.DescribeToFetch(
            Set() with { PendingChanges = new PendingChangesDescriptor(12, null, 5_000, FilesToFetch: 3, BytesToFetch: 2_048) }),
        ["the files not fetched"] = () => CliApplication.DescribeNotFetched(
            Set() with { NotFetched = new NotFetchedDescriptor(3, 2, 5_000, "docs/a.docx", "timed out") }),
        ["the folders not listed"] = () => CliApplication.DescribeNotListed(
            Set() with { NotFetched = new NotFetchedDescriptor(0, 0, 5_000, "docs/drive", "timed out", Folders: 2, FoldersKeptEarlier: 1, Listing: true) }),
        ["online-only files left to their provider"] = () => CliApplication.DescribeLeavesOnlineOnly(Set() with { LeavesOnlineOnly = true }),
        ["a capture through a volume snapshot"] = () => CliApplication.DescribeCapturesThroughVolumeSnapshot(Set() with { CapturesThroughVolumeSnapshot = true }),
        ["a root read live"] = () => CliApplication.DescribeReadLive(Set() with { ReadLiveBecause = ["the volume would not snapshot"] }),
    };

    /// <summary>The name of each token read here.</summary>
    public static IEnumerable<object[]> Names => Tokens.Keys.Select(name => new object[] { name });

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void InAnotherCulture_EachTokenIsThatCulturesOwn_ItsValueKept(string name)
    {
        var english = Tokens[name]();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = PseudoLocalisedReading.Culture;
        string said;
        try
        {
            said = Tokens[name]();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Assert.AreNotEqual(english, said, "a token the code writes itself");
        Assert.StartsWith("\u27e6", said, StringComparison.Ordinal);
        foreach (Match value in Value().Matches(english))
        {
            Assert.Contains(value.Value, said, StringComparison.Ordinal);
        }
    }

    private static DestinationStatusDescriptor Row(ulong? drilledAt = null, string? failure = null, DeepSweepDescriptor? sweep = null) =>
        new("vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null, "other-drive", "proven",
            DrilledAt: drilledAt, DrillFiles: 1, DrillFailure: failure, DeepSweep: sweep);

    private static BackupSetStatusDescriptor Set() =>
        new("docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: []);

    [GeneratedRegex(@"\d[\d:T-]*")]
    private static partial Regex Value();
}
