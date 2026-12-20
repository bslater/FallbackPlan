using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// A job's state, a snapshot's state at each of its destinations and a
/// destination row's state and proof are said in words of the command line's
/// own, not in the names the service sends them by (NFR-UX-002, FR-SNP-003,
/// ADR-0031 Amendment 103).
/// </summary>
/// <remarks>
/// The service sends each as a name a client matches on, and the web console
/// matches its chips on them, so the names stay on the wire and the words are
/// the command line's to say. In English each word is the name the
/// requirement or architecture 10 spells, but a job's: the jobs list printed
/// the name the code gives the state. A name this build has never heard of is
/// said as it came, since a newer service may send one. A destination's kind
/// and failure domain are not words of the command line's: they are the
/// configuration's spellings, which a person writes and reads back alike.
/// </remarks>
[TestClass]
public sealed class ServiceStateWordsTests
{
    private const ulong StartedAt = 1_793_097_600_000;

    private static readonly string[] RowStates = ["in-sync", "behind", "unavailable", "failed", "not-supported"];

    private static readonly string[] Proofs = ["proven", "unprovable (accepted)", "unproven", "stale"];

    private static readonly string[] Replications = ["pending", "replicating", "durable", "verified", "degraded"];

    [TestMethod]
    [DataRow(JobState.Pending, "pending")]
    [DataRow(JobState.Scanning, "scanning")]
    [DataRow(JobState.Reading, "reading")]
    [DataRow(JobState.Segmenting, "segmenting")]
    [DataRow(JobState.Packing, "packing")]
    [DataRow(JobState.Uploading, "uploading")]
    [DataRow(JobState.Publishing, "publishing")]
    [DataRow(JobState.Verifying, "verifying")]
    [DataRow(JobState.Complete, "complete")]
    [DataRow(JobState.Paused, "paused")]
    [DataRow(JobState.Retrying, "retrying")]
    [DataRow(JobState.Cancelled, "cancelled")]
    [DataRow(JobState.FailedRecoverable, "failed (recoverable)")]
    [DataRow(JobState.FailedPermanent, "failed")]
    [DataRow(JobState.CompletedWithFailures, "partial")]
    [DataRow(JobState.Skipped, "skipped")]
    public void EachJobState_IsSaidInAWordOfItsOwn(JobState state, string word) =>
        Assert.AreEqual(word, ServiceGateway.StateWord(state));

    [TestMethod]
    public void NoTwoJobStates_ShareAWord() =>
        Assert.HasCount(
            Enum.GetValues<JobState>().Length,
            Enum.GetValues<JobState>().Select(ServiceGateway.StateWord).Distinct(StringComparer.Ordinal));

    [TestMethod]
    public void AJobStateThisBuildHasNeverHeardOf_IsSaidAsItsNumber() =>
        Assert.AreEqual("99", ServiceGateway.StateWord((JobState)99));

    [TestMethod]
    public void AJobStillRunning_IsSaidOnItsReportsStatusLine_InItsWord() =>
        Assert.AreEqual("uploading", ServiceGateway.Describe(JobState.Uploading));

    [TestMethod]
    public void TheJobsList_SaysEachJobsStateInItsWord()
    {
        var job = new JobDescriptor("job-1", "docs", JobState.CompletedWithFailures, StartedAt, StartedAt + 60_000, null, "2 files unreadable");

        Assert.AreEqual($"job-1  2026-10-27 10:40:00  {"partial",-21}  2 files unreadable", CliApplication.DescribeJobRow(job));
    }

    [TestMethod]
    [DataRow("pending")]
    [DataRow("replicating")]
    [DataRow("durable")]
    [DataRow("verified")]
    [DataRow("degraded")]
    public void ASnapshotsStateAtADestination_IsSaidInTheWordTheRequirementSpells(string state) =>
        Assert.AreEqual($"vault: {state}", CliApplication.DescribeSnapshotDestination($"vault: {state}"));

    [TestMethod]
    [DataRow("vault: mirrored")]
    [DataRow("vault")]
    public void ASnapshotsEntryThisBuildCannotRead_IsSaidAsItCame(string entry) =>
        Assert.AreEqual(entry, CliApplication.DescribeSnapshotDestination(entry));

    [TestMethod]
    public void TheSnapshotListing_SaysTheSnapshotsStateAtEachDestinationInItsWord()
    {
        var snapshot = new SnapshotDescriptor(
            "0a1b", "docs", StartedAt, CaptureStatus: 0, Files: 3, Destinations: ["vault: verified", "offsite: pending"], ConsistencyMethod: 1);

        Assert.AreEqual(
            "0a1b  2026-10-27 10:40:00  partial   3 file(s)  live  vault: verified, offsite: pending",
            CliApplication.DescribeSnapshot(snapshot));
    }

    [TestMethod]
    [DataRow("in-sync")]
    [DataRow("behind")]
    [DataRow("unavailable")]
    [DataRow("failed")]
    [DataRow("not-supported")]
    public void EachRowState_IsSaidInTheWordArchitectureTenSpells(string state) =>
        Assert.AreEqual(state, CliApplication.RowStateWord(state));

    [TestMethod]
    [DataRow("proven")]
    [DataRow("unprovable (accepted)")]
    [DataRow("unproven")]
    [DataRow("stale")]
    public void EachProof_IsSaidInTheWordTheMatrixSpells(string proof) =>
        Assert.AreEqual(proof, CliApplication.ProofWord(proof));

    [TestMethod]
    public void ARowStateOrAProofThisBuildHasNeverHeardOf_IsSaidAsItCame()
    {
        Assert.AreEqual("drifting", CliApplication.RowStateWord("drifting"));
        Assert.AreEqual("sampled", CliApplication.ProofWord("sampled"));
    }

    [TestMethod]
    public void ADestinationsRow_SaysItsStateAndProofInWords_AndItsKindAndDomainAsTheConfigurationSpellsThem()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);

        CliApplication.WriteDestinationRow(
            output, new DestinationStatusDescriptor("vault", "local-path", "behind", LastSuccessAt: null, Detail: null, "same-machine", "unproven"));

        Assert.StartsWith(
            $"  -> {"vault",-18} {"local-path",-11} {"behind",-13} {"same-machine",-13} {"unproven",-21} drill:never",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [TestMethod]
    public void InAnotherCulture_EachWordIsThatCulturesOwn_AndAKindOrADomainIsNot()
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = PseudoLocalisedReading.Culture;
        try
        {
            var words = Enum.GetValues<JobState>().Select(ServiceGateway.StateWord)
                .Append(ServiceGateway.Describe(JobState.Uploading))
                .Concat(RowStates.Select(CliApplication.RowStateWord))
                .Concat(Proofs.Select(CliApplication.ProofWord))
                .Concat(Replications.Select(state => CliApplication.DescribeSnapshotDestination($"vault: {state}")));
            foreach (var word in words)
            {
                Assert.Contains("\u27e6", word, StringComparison.Ordinal);
            }

            var output = new StringWriter(CultureInfo.InvariantCulture);
            CliApplication.WriteDestinationRow(
                output, new DestinationStatusDescriptor("vault", "local-path", "in-sync", LastSuccessAt: 1, Detail: null, "same-volume", "proven"));
            Assert.Contains(" local-path ", output.ToString(), StringComparison.Ordinal);
            Assert.Contains(" same-volume ", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("in-sync", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("proven", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
