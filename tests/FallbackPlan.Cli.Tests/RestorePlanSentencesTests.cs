using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What a restore's plan says, read whole (FR-RST-003, NFR-UX-002, ADR-0031
/// Amendments 95 and 96): how many files it lands and where, what it writes
/// and reads; what it reads from the set's other copies; what a resume leaves
/// as it stands; the room each volume needs, how much is free and whether the
/// run fits; the files it counts as missing, held archived, restored as an
/// earlier version or in conflict, each counted in a line of its own before
/// the files it names; the backup proven where it reads, the files and
/// folders it would open wider, the file it kept the plan in and that nothing
/// was restored; and, held to a kept plan, whether it is the plan kept.
/// </summary>
[TestClass]
public sealed class RestorePlanSentencesTests
{
    private const string Planned = "nothing was restored: this was a plan";
    private static readonly string SnapshotId = new('e', 32);
    private static readonly RestoreRequest ToAFolder = new(SnapshotId, null, "/out");

    [TestMethod]
    public void APlanToAFolder_SaysWhatItWrites_AndWhatItReads() =>
        Said(
            new RestorePlanResult(2, 4_096, [], WriteBytes: 5_000, ReadBytes: 9_216),
            ToAFolder,
            "plan: 2 file(s) to /out, 5000 byte(s) written, 9216 byte(s) read",
            Planned);

    [TestMethod]
    public void APlanBackWhereTheFilesWereCaptured_SaysSo() =>
        Said(
            new RestorePlanResult(2, 4_096, []),
            ToAFolder with { Target = "original" },
            "plan: 2 file(s) back where they were captured, 4096 byte(s) written",
            Planned);

    [TestMethod]
    public void APlanThatReadsFromOtherCopies_SaysEachOnesShare_WithTheirBytes() =>
        Said(
            new RestorePlanResult(
                2, 4_096, [], ReadBytes: 10_000, Blobs: 15,
                ReadFrom: [new RestoreCopyDescriptor("vault", 3, ReadBytes: 2_000), new RestoreCopyDescriptor("site-b", 1, ReadBytes: 1_000)]),
            ToAFolder,
            "plan: 2 file(s) to /out, 4096 byte(s) written, 10000 byte(s) read",
            "read from: 11 of 15 blob(s) (7000 of 10000 byte(s)) from the store this plan reads, 3 (2000 byte(s)) from vault, "
            + "1 (1000 byte(s)) from site-b",
            Planned);

    [TestMethod]
    public void APlanThatReadsFromOtherCopies_NotCountingTheirBytes_SaysEachOnesBlobs() =>
        Said(
            new RestorePlanResult(
                2, 4_096, [], Blobs: 15, ReadFrom: [new RestoreCopyDescriptor("vault", 3), new RestoreCopyDescriptor("site-b", 1)]),
            ToAFolder,
            "plan: 2 file(s) to /out, 4096 byte(s) written",
            "read from: 11 of 15 blob(s) from the store this plan reads, 3 from vault, 1 from site-b",
            Planned);

    [TestMethod]
    public void AResumesPlan_SaysWhatItLeavesAsItStands() =>
        Said(
            new RestorePlanResult(2, 4_096, [], Landed: 1),
            ToAFolder,
            "plan: 2 file(s) to /out, 4096 byte(s) written",
            "resume: 1 file(s) already landed at their length; the resume checks each by its hash and leaves it as it stands",
            Planned);

    [TestMethod]
    public void APlan_SaysTheRoomEachVolumeNeeds_WhatIsFree_AndWhetherItFits()
    {
        var report = RestorePlanReport.Describe(
            new RestorePlanResult(
                2, 4_096, [],
                Space:
                [
                    new RestoreSpaceDescriptor("/out", 4_096, 10_000),
                    new RestoreSpaceDescriptor("/state/parts", 4_096, 1_000, Working: true),
                    new RestoreSpaceDescriptor("/elsewhere", 512, null),
                ]),
            ToAFolder);

        Assert.IsFalse(report.Ok, "a run that would not fit is not planned as one that would");
        CollectionAssert.AreEqual(
            new[]
            {
                "plan: 2 file(s) to /out, 4096 byte(s) written",
                "room: /out needs 4096 byte(s), 10000 free",
                "room: /state/parts needs 4096 byte(s) to assemble its files one at a time, 1000 free — the restore would not fit; "
                + "--ignore-free-space restores anyway",
                "room: /elsewhere needs 512 byte(s), free space unknown",
                Planned,
            },
            report.Lines.ToList(),
            string.Join(" | ", report.Lines));
    }

    [TestMethod]
    public void APlan_CountsWhatWouldFail_WhatRestoresEarlier_AndWhatConflicts_BeforeNamingEach() =>
        Said(
            new RestorePlanResult(
                4, 4_096, ["gone.txt", "nested/gone.txt"], Conflicts: 1, ConflictSample: ["here.txt"],
                ArchivedObjects: ["cold.txt"], EarlierVersions: [new EarlierVersionDescriptor("older.txt", "the device would not give it")]),
            ToAFolder,
            "plan: 4 file(s) to /out, 4096 byte(s) written",
            "missing: 2 file(s) need content no copy holds, and would fail:",
            "  gone.txt",
            "  nested/gone.txt",
            "archived: 1 file(s) are held only in an archival tier, and would fail until the store rehydrates them:",
            "  cold.txt",
            "earlier: 1 file(s) restore the version backed up before, since their backup could not fetch the one on the device:",
            "  older.txt — the device would not give it",
            "conflicts: 1",
            "  here.txt",
            Planned);

    [TestMethod]
    public void APlanReadingABackupNotProven_NamesTheBackupProvenThere_ForARunOfIt()
    {
        var notProven = new NotProvenAtDescriptor("vault", new NewBackupProofDescriptor(new string('f', 32), 1_793_097_600_000));

        Said(
            new RestorePlanResult(2, 4_096, [], NotProvenAt: notProven),
            ToAFolder,
            "plan: 2 file(s) to /out, 4096 byte(s) written",
            RestorePlanReport.NotProven(notProven, SnapshotId),
            $"proven there: to restore the newest backup proven at vault instead, run restore {new string('f', 32)} "
            + "with the same paths and --from vault",
            Planned);
    }

    [TestMethod]
    [DataRow(2L, null, "2 file(s)")]
    [DataRow(null, 1L, "1 folder(s)")]
    [DataRow(2L, 1L, "2 file(s) and 1 folder(s)")]
    public void APlanThatWouldOpenAnythingWider_SaysWhat_AndThatTheRestoreWouldBeRefused(long? files, long? folders, string opened)
    {
        var report = RestorePlanReport.Describe(
            new RestorePlanResult(2, 4_096, [], OpenedWider: files, OpenedWiderFolders: folders), ToAFolder);

        Assert.IsFalse(report.Ok, "a run that would be refused is not planned as one that would not");
        CollectionAssert.AreEqual(
            new[]
            {
                "plan: 2 file(s) to /out, 4096 byte(s) written",
                $"wider access: {opened} would be opened wider than they were, so the restore would be refused; "
                + "--acknowledge-wider-access restores anyway",
                Planned,
            },
            report.Lines.ToList(),
            string.Join(" | ", report.Lines));
    }

    [TestMethod]
    public void APlanKeptInAFile_SaysWhichFile()
    {
        var file = Path.Combine(Path.GetTempPath(), "fbp-plan-words-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Said(
                new RestorePlanResult(2, 4_096, []),
                ToAFolder with { PlanExport = file },
                "plan: 2 file(s) to /out, 4096 byte(s) written",
                $"plan kept in {file}",
                Planned);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    public void APlanHeldToTheOneKept_AndStillAsKept_SaysSo_WithWhenItWasPlanned() =>
        Said(
            new RestorePlanResult(2, 4_096, ["gone.txt"], Conflicts: 1),
            ToAFolder with { AsPlanned = Kept(new RestorePlanResult(2, 4_096, ["gone.txt"], Conflicts: 1), PlannedAt) },
            "plan: as kept in /plans/approved.json, planned 2026-10-27 10:40 UTC: 2 file(s), 1 missing, 0 archived, 1 conflict(s)");

    [TestMethod]
    public void APlanHeldToOneKeptWithoutItsTime_AndStillAsKept_SaysSo() =>
        Said(
            new RestorePlanResult(2, 4_096, []),
            ToAFolder with { AsPlanned = Kept(new RestorePlanResult(2, 4_096, []), plannedAt: null) },
            "plan: as kept in /plans/approved.json: 2 file(s), 0 missing, 0 archived, 0 conflict(s)");

    [TestMethod]
    public void APlanHeldToOneKept_ThatHasChanged_SaysWhat_AndThatNothingWasRestored()
    {
        var then = new RestorePlanResult(2, 4_096, []);
        var now = new RestorePlanResult(3, 4_096, ["gone.txt"]);

        Said(
            now,
            ToAFolder with { AsPlanned = Kept(then, PlannedAt) },
            [
                "plan: no longer as kept in /plans/approved.json, planned 2026-10-27 10:40 UTC:",
                .. RestorePlanFile.Changes(then, now).Select(change => "  " + change),
                "nothing was restored: the plan has changed since it was kept; plan the restore again",
            ]);
        Assert.IsGreaterThan(0, RestorePlanFile.Changes(then, now).Count, "the plan read here changed");
    }

    private static readonly DateTimeOffset PlannedAt = new(2026, 10, 27, 10, 40, 0, TimeSpan.Zero);

    /// <summary>A plan kept, as restore --export keeps one, and when it was planned where that was kept.</summary>
    private static KeptPlan Kept(RestorePlanResult plan, DateTimeOffset? plannedAt)
    {
        var read = RestorePlanFile.Read(RestorePlanFile.Serialize(
            new PlanRestoreCommand(SnapshotId, null, OutputDirectory: "/out"), plan, plannedAt ?? DateTimeOffset.UnixEpoch));
        return new("/plans/approved.json", read with { PlannedAt = plannedAt });
    }

    private static void Said(RestorePlanResult plan, RestoreRequest request, params string[] lines)
    {
        var report = RestorePlanReport.Describe(plan, request);
        CollectionAssert.AreEqual(lines, report.Lines.ToList(), string.Join(" | ", report.Lines));
    }
}
