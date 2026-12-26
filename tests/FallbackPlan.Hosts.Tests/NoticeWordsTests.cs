using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Repository;
using FallbackPlan.Retention;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What the agent says unasked, in each of the cases it chooses between, is
/// one whole sentence of its own (NFR-UX-002, ADR-0031 Amendment 7).
/// </summary>
/// <remarks>
/// A notice, a warning mail or a ledger row's reason that once joined a
/// clause to a sentence by a condition now chooses between whole sentences,
/// one resource each, so that a translation reads each case as a person
/// does. Each test here names the cases and the words each one says; the
/// scenarios that raise these notices are held where they are built.
/// </remarks>
[TestClass]
public sealed class NoticeWordsTests
{
    private const string Remedy =
        "Restore what is left with `restore-resume r1`, or let it go with `restore-resume r1 --forget`; "
        + "what it landed stays where it landed either way.";

    [TestMethod]
    [DataRow("docs", "/out", "A restore of snapshot abc of set 'docs' to '/out' did not finish (run r1).")]
    [DataRow("docs", null, "A restore of snapshot abc of set 'docs' to where its files came from did not finish (run r1).")]
    [DataRow(null, "/out", "A restore of snapshot abc to '/out' did not finish (run r1).")]
    [DataRow(null, null, "A restore of snapshot abc to where its files came from did not finish (run r1).")]
    public void AnUnfinishedRestore_IsSaid_ForItsSetAndWhereItWent(string? set, string? output, string first)
    {
        var record = new RestoreRunRecord { Run = "r1", SnapshotId = "abc", SetName = set, OutputDirectory = output, BeganAt = 1 };

        Assert.AreEqual(first + " " + Remedy, UnfinishedRestoreNotice.MessageOf(record));
    }

    [TestMethod]
    public void ImplausibleCaptures_AreNamedEach_WithTheirDirection_AndTheRestCounted()
    {
        const string Tail = ". Retention keeps them and never expires them, and they fill no min_generations place. "
            + "The clock of the machine that took them was probably wrong at the time; check its date and time "
            + "synchronisation (FR-GC-012).";
        var at = (ulong)new DateTimeOffset(2026, 3, 4, 5, 6, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var behind = new ImplausibleCapture(new SnapshotFact("aaaaaaaaaaaaaaaa", at), ImplausibleCaptureTime.Behind);
        var ahead = new ImplausibleCapture(new SnapshotFact("bbbbbbbbbbbb", at), ImplausibleCaptureTime.Ahead);

        Assert.AreEqual(
            "Set 'docs' keeps 2 snapshot(s) whose capture time does not fit the order they were published in: "
            + "aaaaaaaaaaaa recorded 2026-03-04 05:06 UTC, dated before snapshots published ahead of it; "
            + "bbbbbbbbbbbb recorded 2026-03-04 05:06 UTC, dated after snapshots published after it" + Tail,
            ImplausibleCaptureNotice.Message("docs", [behind, ahead]));
        Assert.AreEqual(
            "Set 'docs' keeps 7 snapshot(s) whose capture time does not fit the order they were published in: "
            + string.Join("; ", Enumerable.Repeat("aaaaaaaaaaaa recorded 2026-03-04 05:06 UTC, dated before snapshots published ahead of it", 5))
            + "; and 2 more" + Tail,
            ImplausibleCaptureNotice.Message("docs", [.. Enumerable.Repeat(behind, 7)]));
    }

    [TestMethod]
    public void AnAwayDestination_IsSaid_WithItsDays_AndOneSetOrSeveral()
    {
        Assert.AreEqual(
            "Destination 'vault' has not answered for 8 days, longer than the 7 days it may be away before this "
            + "warning. Set 'docs' backs up to it, and nothing reaches it until it answers (ADR-0233).",
            OfflineWatch.Warning("vault", TimeSpan.FromDays(8.5), TimeSpan.FromDays(7), ["docs"]));
        Assert.AreEqual(
            "Destination 'vault' has not answered for 2 days, longer than the 1 day it may be away before this "
            + "warning. Sets 'docs', 'photos' back up to it, and nothing reaches it until it answers (ADR-0233).",
            OfflineWatch.Warning("vault", TimeSpan.FromDays(2), TimeSpan.FromDays(1), ["docs", "photos"]));
    }

    [TestMethod]
    public void AWarningMail_IsTitledByItsOneDestinationOrHowMany_AndClosesWithWhatItIs()
    {
        Assert.AreEqual("FallbackPlan: destination 'vault' is away", WarningMail.Subject(1, "vault"));
        Assert.AreEqual("FallbackPlan: 3 destinations are away", WarningMail.Subject(3, "vault"));
        Assert.AreEqual(
            "first\n\nsecond\n\nEach warning is sent once, when it is raised. The service's console shows it until "
            + "the destination answers.\n",
            WarningMail.Body(["first", "second"]));
    }

    [TestMethod]
    public void ASharedAccessSignature_IsSaid_AsExpiringOrExpired()
    {
        var lapses = new DateTimeOffset(2026, 5, 6, 7, 8, 0, TimeSpan.Zero);

        Assert.AreEqual(
            "The shared access signature stored for destination 'vault' expires at 2026-05-06 07:08 UTC, and nothing "
            + "is sent under it after then. Store a new one before then, in the console's destination editor or with "
            + "`fallbackplan destination-credentials vault --sas-env`.",
            SignatureLapseWatch.MessageFor("vault", lapses, lapses.AddDays(-1)));
        Assert.AreEqual(
            "The shared access signature stored for destination 'vault' expired at 2026-05-06 07:08 UTC, so nothing "
            + "is sent under it. Store a new one in the console's destination editor, or with "
            + "`fallbackplan destination-credentials vault --sas-env`.",
            SignatureLapseWatch.MessageFor("vault", lapses, lapses.AddDays(1)));
    }

    [TestMethod]
    public void ASharedAccessSignaturesTime_IsWrittenTheSame_InACultureOfAnotherCalendar()
    {
        var lapses = new DateTimeOffset(2026, 5, 6, 7, 8, 0, TimeSpan.Zero);
        var was = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
        try
        {
            Assert.Contains("2026-05-06 07:08 UTC", SignatureLapseWatch.MessageFor("vault", lapses, lapses.AddDays(1)), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = was;
        }
    }

    [TestMethod]
    public void ARetiredStagingArchive_IsSaid_WithTheBlobsThatWentWithIt()
    {
        const string First = "Set 'docs': the staging archive this machine kept for it was retired, now that its "
            + "destinations hold every backup it held";
        const string Rest = ". The set ships straight to its destinations and keeps no copy of its backups here (ADR-0233).";

        Assert.AreEqual(First + Rest, StagingRetirement.Retired("docs", 0));
        Assert.AreEqual(First + "; 3 blob(s) no remaining backup used went with it" + Rest, StagingRetirement.Retired("docs", 3));
    }

    [TestMethod]
    public void AReconfiguredSet_IsSummarised_WithWhatCouldNotBeRead()
    {
        static SourceChangeBucket Of(long count) => new(count, []);
        var read = new SourceComparison(10, 0, Of(1), Of(2), Of(3), Of(4), Of(5), Of(6));
        const string Rest = ". A backup under the new settings was queued with the edit, and this stands until one "
            + "completes; the 'changes' verb lists the paths.";
        const string Counts = "Backup set 'docs' was reconfigured: compared with its last backup, 1 new, 2 updated "
            + "(3 metadata-only), 4 moved, 5 deleted, 6 no longer included";

        Assert.AreEqual(Counts + Rest, SetChangeScan.Summarise("docs", read));
        Assert.AreEqual(Counts + ", 7 unreadable" + Rest, SetChangeScan.Summarise("docs", read with { Failures = 7 }));
    }

    [TestMethod]
    public void AStoreTheSyncFills_IsNamedByItsKind()
    {
        Assert.AreEqual(
            "an azure-blob destination is filled by the sync that follows the run, from what the run shipped",
            DestinationShipSink.FilledBySync(DestinationKind.AzureBlob));
        Assert.AreEqual(
            "an s3 destination is filled by the sync that follows the run, from what the run shipped",
            DestinationShipSink.FilledBySync(DestinationKind.S3));
    }

    [TestMethod]
    public void APeersNarrowedTerms_AreSaid_AsASizeOrUnbounded()
    {
        const string Rest = " Replication continues under the new terms; review retention if they no longer fit.";

        Assert.AreEqual("Peer 'friend' narrowed its terms — it now lends 1024 bytes." + Rest, FanOut.TermsNarrowed("friend", 1024));
        Assert.AreEqual("Peer 'friend' narrowed its terms — it now lends unbounded space." + Rest, FanOut.TermsNarrowed("friend", 0));
    }

    [TestMethod]
    public void LostDataCopiedBack_IsSaid_ByHowItWasFoundLost()
    {
        const string Rest = ", though a previous sync had succeeded against it. 4 object(s) were copied back, so the "
            + "destination is current again, but it discarded a backup once and may do so again: check the device, the "
            + "filesystem, and anything else that writes there before counting on it.";

        Assert.AreEqual(
            "destination 'vault' of set 'docs' had lost this set's data — its replica directory was gone" + Rest,
            FanOut.LostDataCopiedBack("vault", "docs", replicaRootMissing: true, 4));
        Assert.AreEqual(
            "destination 'vault' of set 'docs' had lost this set's data — it declared holding nothing" + Rest,
            FanOut.LostDataCopiedBack("vault", "docs", replicaRootMissing: false, 4));
    }

    [TestMethod]
    public void AFailedVerification_IsSaid_WithWhatItSaysOfTheBackupUnderProof()
    {
        const string Notice = "Destination 'vault' failed verification for set 'docs': 1 of 8 sampled range(s) unproven (first: 'blobs/x').";
        const string Last = "Its copy may be damaged or withheld; it does not count toward protection until a sync verifies clean.";
        var proven = FanOut.FailedProofOf("blobs/x", "2026-12-02 08:30 UTC (ab12cd34)", "2026-12-01 08:30 UTC (cd34ef56)");
        var none = FanOut.FailedProofOf("blobs/x", "2026-12-02 08:30 UTC (ab12cd34)", null);

        Assert.AreEqual(
            ("verification failed: 1 of 8 sampled range(s) could not be proven, first 'blobs/x'", Notice + " " + Last),
            FanOut.VerificationFailure("vault", "docs", 1, 8, "blobs/x", null));
        Assert.AreEqual(
            ("verification failed: 1 of 8 sampled range(s) could not be proven, first 'blobs/x'; 'blobs/x' belongs to "
                + "the backup 2026-12-02 08:30 UTC (ab12cd34), which is not proven here; the newest backup proven here is "
                + "2026-12-01 08:30 UTC (cd34ef56)",
             Notice + " Of the backup under proof there, 'blobs/x' belongs to the backup 2026-12-02 08:30 UTC (ab12cd34), "
                + "which is not proven here; the newest backup proven here is 2026-12-01 08:30 UTC (cd34ef56). " + Last),
            FanOut.VerificationFailure("vault", "docs", 1, 8, "blobs/x", proven));
        Assert.AreEqual(
            "'blobs/x' belongs to the backup 2026-12-02 08:30 UTC (ab12cd34), which is not proven here; no backup is proven "
            + "here yet",
            none.Clause);
        Assert.AreEqual(
            "Of the backup under proof there, 'blobs/x' belongs to the backup 2026-12-02 08:30 UTC (ab12cd34), which is not "
            + "proven here; no backup is proven here yet.",
            none.Sentence);
    }

    [TestMethod]
    public void AGrantedRunsLine_SaysWhetherALocalDestinationConverged_AndWhyNot()
    {
        static DestinationSyncRecord Row(DestinationSyncState state, string? error) =>
            new() { SetId = "s", Destination = "vault", State = state, LastAttemptAt = 1, LastError = error };

        Assert.AreEqual("destination 'vault' converged", SaidPart.Joined(FanOut.LocalConvergence("vault", Row(DestinationSyncState.InSync, null))));
        Assert.AreEqual(
            "destination 'vault' did not converge: the disk was full",
            SaidPart.Joined(FanOut.LocalConvergence("vault", Row(DestinationSyncState.Failed, "the disk was full"))));
        Assert.AreEqual(
            "destination 'vault' did not converge: Unavailable",
            SaidPart.Joined(FanOut.LocalConvergence("vault", Row(DestinationSyncState.Unavailable, null))));
        Assert.AreEqual("destination 'vault' did not converge: no ledger row", SaidPart.Joined(FanOut.LocalConvergence("vault", null)));
    }

    [TestMethod]
    public void ADestinationAheadOfThisMachine_IsSaid_WithWhatTheCopyBackDid()
    {
        const string First = "destination 'vault' of set 'docs' attests writer sequence 9; this machine's state said 4. "
            + "The state directory was restored from an older copy or rolled back wholesale, and the destination holds "
            + "history the local state has never heard of. The writer has moved past 9, so the next backup will not "
            + "collide with it; nothing at the destination was deleted on this pass and its retention policy was not "
            + "applied.";

        Assert.AreEqual(
            First + " The destination's metadata was copied back into the set's metadata store and the catalogue was "
            + "rebuilt from it, so the set is current again and the next backup is incremental. Anything else kept "
            + "beside the state directory deserves the same suspicion.",
            FanOut.DestinationAhead("vault", "docs", 9, 4, null));
        Assert.AreEqual(
            First + " The destination's metadata could not be copied back (it was locked); nothing at the destination "
            + "was changed, this destination was not recorded as synced, and the next pass tries again.",
            FanOut.DestinationAhead("vault", "docs", 9, 4, "it was locked"));
    }

    [TestMethod]
    public void ACatalogueRebuiltShort_IsSaid_ByWhatTheRebuildCouldNotRead()
    {
        const string Rest = " Until a rebuild reads all of it, the set lists its snapshots with fewer files than they "
            + "hold, or none at all, and a backup stores again what it cannot find. The repository itself is unchanged. "
            + "The service log says what was not read, and the next time the service opens the set it tries again.";

        Assert.AreEqual(
            "The catalogue of set 'docs' was rebuilt from its repository when the service opened it, and 3 record(s) it "
            + "needed could not be read." + Rest,
            ServiceRuntime.IncompleteRebuild("docs", 3, unread: false));
        Assert.AreEqual(
            "The catalogue of set 'docs' was rebuilt from its repository when the service opened it, and the repository "
            + "could not be read." + Rest,
            ServiceRuntime.IncompleteRebuild("docs", 0, unread: true));
    }
}
