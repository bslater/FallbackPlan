using FallbackPlan.Application;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// The condition of choosing a local destination (ADR-0051, FR-DEST-017):
/// it must sit on a different volume than every one of the set's roots, and
/// on physical disks none of them is on. A volume over several disks is all
/// of them, and is refused where any is a root's. A destination whose disks
/// cannot be established is refused, and a root whose disks cannot be is
/// judged by its volume and named as not compared (ADR-0233 §5). Judged
/// purely, with the platform probes injected, so every answer is testable
/// on a machine with one volume.
/// </summary>
[TestClass]
public sealed class LocalDestinationPlacementTests
{
    private static ulong? Volume(string path) => path.StartsWith("/mnt/b", StringComparison.Ordinal) ? 2UL
        : path.StartsWith("/mnt/c", StringComparison.Ordinal) ? 3UL
        : 1UL;

    /// <summary>Each volume its own disk: the compliant install's shape.</summary>
    private static IReadOnlyCollection<string>? DiskPerVolume(string path) => [$"disk-{Volume(path)}"];

    [TestMethod]
    public void ADestinationOnARootsVolume_IsRefusedNamingTheRoot()
    {
        var conflict = LocalDestinationPlacement.Judge(
            ["/home/user/docs", "/mnt/b/pics"], "/home/user/vault", Volume, DiskPerVolume).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual("/home/user/docs", conflict.Root);
        Assert.AreEqual(PlacementFinding.SameVolume, conflict.Finding);
    }

    [TestMethod]
    public void ADestinationOnARootsVolume_IsNamedAsSuch_EvenWhereItsDisksCannotBeEstablished()
    {
        // Same volume is the sharper finding, and the one a person can act
        // on: the drive cannot be named, but the volume plainly is shared.
        var conflict = LocalDestinationPlacement.Judge(
            ["/home/user/docs"], "/home/user/vault", Volume, _ => null).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual(PlacementFinding.SameVolume, conflict.Finding);
        Assert.AreEqual("/home/user/docs", conflict.Root);
    }

    [TestMethod]
    public void ADestinationOnItsOwnDisk_IsAccepted_WithEveryRootCompared()
    {
        var judgement = LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", Volume, DiskPerVolume);

        Assert.IsNull(judgement.Conflict);
        Assert.IsEmpty(judgement.RootsNotCompared);
    }

    [TestMethod]
    public void DifferentVolumesOnOneDisk_AreRefused()
    {
        // Two partitions of one drive: the volumes differ, the failure does
        // not.
        static IReadOnlyCollection<string>? Disk(string path) => ["disk-a"];

        var conflict = LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", Volume, Disk).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual("/home/user/docs", conflict.Root);
        Assert.AreEqual(PlacementFinding.SamePhysicalDisk, conflict.Finding);
    }

    [TestMethod]
    public void SeveralRootsOnTheDestinationsDisk_NameTheFirst()
    {
        // The refusal names a root a person can find, in the order the set
        // names its roots: the first, not whichever was judged last.
        static IReadOnlyCollection<string>? Disk(string path) => ["disk-a"];

        var conflict = LocalDestinationPlacement.Judge(
            ["/home/user/docs", "/mnt/c/pics"], "/mnt/b/vault", Volume, Disk).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual("/home/user/docs", conflict.Root);
    }

    [TestMethod]
    public void AVolumeOverSeveralDisks_IsRefused_WhereAnyIsARoots()
    {
        // A mirror of disk-b and disk-a dies with disk-a's root as surely as
        // a partition of disk-a would (ADR-0233 §5).
        static IReadOnlyCollection<string>? Disk(string path) =>
            path.StartsWith("/mnt/b", StringComparison.Ordinal) ? ["disk-b", "disk-a"] : ["disk-a"];

        var conflict = LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", Volume, Disk).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual(PlacementFinding.SamePhysicalDisk, conflict.Finding);
    }

    [TestMethod]
    public void ARootOverSeveralDisks_RefusesADestinationOnAnyOfThem()
    {
        static IReadOnlyCollection<string>? Disk(string path) =>
            path.StartsWith("/mnt/b", StringComparison.Ordinal) ? ["disk-c"] : ["disk-a", "disk-c"];

        var conflict = LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", Volume, Disk).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual(PlacementFinding.SamePhysicalDisk, conflict.Finding);
    }

    [TestMethod]
    public void VolumesOverSeveralDisks_SharingNone_AreAccepted()
    {
        static IReadOnlyCollection<string>? Disk(string path) =>
            path.StartsWith("/mnt/b", StringComparison.Ordinal) ? ["disk-c", "disk-d"] : ["disk-a", "disk-b"];

        Assert.IsNull(LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", Volume, Disk).Conflict);
    }

    [TestMethod]
    public void ADestinationWhoseDisksCannotBeEstablished_IsRefused()
    {
        // A network share mounted as a folder, or a virtual disk: its volume
        // differs from every root's, and that proves nothing about the drive
        // it is on (ADR-0233 §5).
        static IReadOnlyCollection<string>? Disk(string path) =>
            path.StartsWith("/mnt/b", StringComparison.Ordinal) ? null : ["disk-a"];

        var conflict = LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", Volume, Disk).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual(PlacementFinding.DisksNotEstablished, conflict.Finding);
        Assert.IsNull(conflict.Root, "the finding is the destination's own, against no root");
    }

    [TestMethod]
    public void ADestinationTheVolumeProbeCannotName_IsJudgedByItsDisks()
    {
        static IReadOnlyCollection<string>? Disk(string path) =>
            path.StartsWith("/mnt/b", StringComparison.Ordinal) ? ["disk-b"] : ["disk-a"];

        Assert.IsNull(LocalDestinationPlacement.Judge(
            ["/home/user/docs"], "/mnt/b/vault", _ => null, Disk).Conflict);
        Assert.AreEqual(
            PlacementFinding.SamePhysicalDisk,
            LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", _ => null, _ => ["disk-a"])
                .Conflict?.Finding);
        Assert.AreEqual(
            PlacementFinding.DisksNotEstablished,
            LocalDestinationPlacement.Judge(["/home/user/docs"], "/mnt/b/vault", _ => null, _ => null)
                .Conflict?.Finding,
            "nothing known of the destination is not a destination known to be apart");
    }

    [TestMethod]
    public void ARootWhoseDisksCannotBeEstablished_IsJudgedByItsVolume_AndNamedAsNotCompared()
    {
        // A root on a network share is judged as it always was, by volume,
        // and the answer says its drive could not be compared (ADR-0233 §5).
        static IReadOnlyCollection<string>? Disk(string path) =>
            path.StartsWith("/mnt/c", StringComparison.Ordinal) ? null : DiskPerVolume(path);

        var judgement = LocalDestinationPlacement.Judge(
            ["/home/user/docs", "/mnt/c/share"], "/mnt/b/vault", Volume, Disk);

        Assert.IsNull(judgement.Conflict);
        Assert.AreEqual("/mnt/c/share", Assert.ContainsSingle(judgement.RootsNotCompared));
    }

    [TestMethod]
    public void ARootWhoseDisksCannotBeEstablished_StillRefusesADestinationOnItsVolume()
    {
        var conflict = LocalDestinationPlacement.Judge(
            ["/mnt/c/share"], "/mnt/c/vault", Volume,
            path => path.StartsWith("/mnt/c/share", StringComparison.Ordinal) ? null : ["disk-c"]).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual(PlacementFinding.SameVolume, conflict.Finding);
    }

    [TestMethod]
    public void EveryRootIsJudged_PastOneNotCompared()
    {
        // A root whose drive is unknown does not end the judgement: a later
        // root on the destination's drive still refuses it.
        static IReadOnlyCollection<string>? Disk(string path) =>
            path.StartsWith("/mnt/c", StringComparison.Ordinal) ? null : ["disk-a"];

        var conflict = LocalDestinationPlacement.Judge(
            ["/mnt/c/share", "/home/user/docs"], "/mnt/b/vault", Volume, Disk).Conflict;

        Assert.IsNotNull(conflict);
        Assert.AreEqual(PlacementFinding.SamePhysicalDisk, conflict.Finding);
        Assert.AreEqual("/home/user/docs", conflict.Root);
    }
}
