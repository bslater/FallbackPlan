using FallbackPlan.Restore;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// Why a restore would not fit is one whole clause for each volume it is short
/// on, and one sentence around them (NFR-UX-002, ADR-0031 Amendment 19): room
/// on a volume or working room to assemble files, with what is free there or
/// with the free space unknown.
/// </summary>
/// <remarks>
/// The clause once began at its verb, and the handler's conflict line and the
/// refusal each put "it" in front of it; the refusal joined several with
/// "and". Each case is now a resource of the restore project's own, beginning
/// "it needs", and the refusal parts them with semicolons. When a restore is
/// short, and by how much, is held by <see cref="RestoreSpaceTests"/>; this
/// class does not establish FR-RST-003.
/// </remarks>
[TestClass]
public sealed class RestoreSpaceSentencesTests
{
    [TestMethod]
    public void AVolumeNeed_SaysWhereAndWhatIsFree_OrThatItIsUnknown()
    {
        Assert.AreEqual(
            "it needs 8192 bytes (8.0 KiB) on the volume holding '/out', which has 1000 bytes free",
            new RestoreSpaceNeed("/out", 8192, 1_000).Describe());
        Assert.AreEqual(
            "it needs 8192 bytes (8.0 KiB) on the volume holding '/out', where the free space is unknown",
            new RestoreSpaceNeed("/out", 8192, null).Describe());
    }

    [TestMethod]
    public void AWorkingNeed_SaysWhereAndWhatIsFree_OrThatItIsUnknown()
    {
        Assert.AreEqual(
            "it needs 8192 bytes (8.0 KiB) of working space in '/state/restore-parts' to assemble its files one at a "
            + "time, which has 1000 bytes free",
            new RestoreSpaceNeed("/state/restore-parts", 8192, 1_000, Working: true).Describe());
        Assert.AreEqual(
            "it needs 8192 bytes (8.0 KiB) of working space in '/state/restore-parts' to assemble its files one at a "
            + "time, where the free space is unknown",
            new RestoreSpaceNeed("/state/restore-parts", 8192, null, Working: true).Describe());
    }

    [TestMethod]
    public void ARestoreThatFits_SaysSo()
    {
        Assert.AreEqual(
            "The restore fits.",
            new RestoreSpaceReport([new RestoreSpaceNeed("/out", 8192, 1_000_000)], 8192, Exact: true).Refusal());
    }

    [TestMethod]
    public void ARestoreShortOnOneVolume_SaysThatVolume()
    {
        Assert.AreEqual(
            "The restore would not fit: it needs 8192 bytes (8.0 KiB) on the volume holding '/out', which has "
            + "1000 bytes free.",
            new RestoreSpaceReport(
                [new RestoreSpaceNeed("/out", 8192, 1_000), new RestoreSpaceNeed("/other", 4096, 1_000_000)],
                8192,
                Exact: true).Refusal());
    }

    [TestMethod]
    public void ARestoreShortOnSeveral_SaysEachInTurn()
    {
        Assert.AreEqual(
            "The restore would not fit: it needs 8192 bytes (8.0 KiB) on the volume holding '/out', which has "
            + "1000 bytes free; it needs 4096 bytes (4.0 KiB) of working space in '/state/restore-parts' to "
            + "assemble its files one at a time, which has 10 bytes free.",
            new RestoreSpaceReport(
                [new RestoreSpaceNeed("/out", 8192, 1_000), new RestoreSpaceNeed("/state/restore-parts", 4096, 10, Working: true)],
                12288,
                Exact: true).Refusal());
    }
}
