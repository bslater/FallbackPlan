using FallbackPlan.Domain;
using FallbackPlan.Restore;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What stands in a restore's way, and a path past the platform's limit, are
/// each one whole sentence for each case the plan meets (NFR-UX-002, ADR-0031
/// Amendment 21): a folder held by its flags, a file the run would replace or
/// move aside, and a path too long where an item lands, where what stands
/// there would be moved aside, or where a copy would be kept beside it.
/// </summary>
/// <remarks>
/// The lines once chose a phrase for what the run cannot do and filled it in,
/// and joined a folder's or a file's flags with "and". Each case is now a
/// resource of the restore project's own; the flags' names are parted by
/// commas, as a receipt's are. When a folder or a file holds a run back, and
/// when a path is too long, is held by <see cref="RestoreFolderHeldTests"/>,
/// <see cref="RestoreHeldInPlaceTests"/> and <see cref="RestorePathLengthTests"/>;
/// this class does not establish FR-RST-003.
/// </remarks>
[TestClass]
public sealed class RestoreWaySentencesTests
{
    [TestMethod]
    public void AFolderHeldImmutable_SaysTheRestoreCanAddNothingToIt()
    {
        Assert.AreEqual(
            "/x/locked — immutable: the restore can add nothing to it, nor move or replace what is in it, so the 4 "
            + "item(s) the run would land there fail. Clear the flag first.",
            RestoreInTheWay.Describe(new FolderHeld("/x/locked", FileFlagBits.Immutable, 4)));
        Assert.AreEqual(
            "/x/locked — immutable, append-only: the restore can add nothing to it, nor move or replace what is in "
            + "it, so the 3 item(s) the run would land there fail. Clear the flag first.",
            RestoreInTheWay.Describe(new FolderHeld("/x/locked", FileFlagBits.Immutable | FileFlagBits.AppendOnly, 3)));
    }

    [TestMethod]
    public void AFolderHeldAppendOnly_SaysItRefusesTheRenameAFileLandsBy()
    {
        Assert.AreEqual(
            "/x/logs — append-only: a restored file lands by a rename, which it refuses, as it does moving aside or "
            + "replacing what is in it, so the 2 item(s) the run would land there fail. Clear the flag first.",
            RestoreInTheWay.Describe(new FolderHeld("/x/logs", FileFlagBits.AppendOnly, 2)));
    }

    [TestMethod]
    public void AFileHeldInPlace_SaysWhatTheRunCannotDoToIt()
    {
        Assert.AreEqual(
            "/x/kept.txt — immutable: the restore cannot move it aside, so it fails there. Clear the flag first, or "
            + "keep both, writing the restored copy beside it.",
            RestoreInTheWay.Describe(new HeldInPlace("/x/kept.txt", FileFlagBits.Immutable), ExistingDestinationPolicy.Preserve));
        Assert.AreEqual(
            "/x/kept.txt — immutable, append-only: the restore cannot replace it, so it fails there. Clear the flag "
            + "first, or keep both, writing the restored copy beside it.",
            RestoreInTheWay.Describe(
                new HeldInPlace("/x/kept.txt", FileFlagBits.Immutable | FileFlagBits.AppendOnly), ExistingDestinationPolicy.Replace));
    }

    [TestMethod]
    public void APathPastTheLimit_SaysWhereAndHowLong()
    {
        Assert.AreEqual(
            "Where it lands the restore writes it under a path of 4100 bytes, past the 4095 bytes this platform "
            + "opens in one path.",
            RestorePathLengths.PastTheLimitWhereItLands(4100, 4095));
        Assert.AreEqual(
            "The file already where it lands would be moved aside under a path of 4101 bytes, past the 4095 bytes "
            + "this platform opens in one path.",
            RestorePathLengths.PastTheLimitMovedAside(folder: false, 4101, 4095));
        Assert.AreEqual(
            "The folder already where it lands would be moved aside under a path of 4102 bytes, past the 4095 bytes "
            + "this platform opens in one path.",
            RestorePathLengths.PastTheLimitMovedAside(folder: true, 4102, 4095));
        Assert.AreEqual(
            "Kept beside what already stands where it lands, it would be written under a path of 4103 bytes, past "
            + "the 4095 bytes this platform opens in one path.",
            RestorePathLengths.PastTheLimitKeptBeside(4103, 4095));
    }
}
