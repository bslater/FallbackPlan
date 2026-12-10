using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Where a walk reads a root through a volume snapshot (ADR-0072 Amendment 3;
/// FR-SNP-016): the snapshot's root joined with the part of the root's path
/// beyond the mount point or subvolume root the helper answered, matched by
/// whole components, and nowhere for a root the volume snapshot does not hold.
/// A pure function of strings, so Windows' shapes are checked on every
/// platform.
/// </summary>
[TestClass]
public sealed class SnapshotReadPathTests
{
    private const string Snapshot = "/run/fallbackplan-snapshot-helper/fallbackplan-20261210T000000Z-0badf00d";
    private const string ShadowCopy = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy3\";
    private const string VolumeGuid = @"\\?\Volume{0b1e5d1a-7c3e-4f6a-9d2b-1e0f3a5c7b9d}\";

    [TestMethod]
    [DataRow("/home", "/home", Snapshot, DisplayName = "at the mount point")]
    [DataRow("/home/me", "/home", Snapshot + "/me", DisplayName = "below it")]
    [DataRow("/home/me/docs", "/home/", Snapshot + "/me/docs", DisplayName = "below it, its base ending in a separator")]
    [DataRow("/", "/", Snapshot, DisplayName = "the root folder at the root mount")]
    [DataRow("/etc/x", "/", Snapshot + "/etc/x", DisplayName = "below the root mount")]
    [DataRow("/mnt/pool/data/sub", "/mnt/pool/data", "/mnt/pool/data/.zfs/snapshot/n/sub", "/mnt/pool/data/.zfs/snapshot/n", DisplayName = "a snapshot root inside its own volume")]
    public void APosixRootTheVolumeSnapshotHolds_IsReadBeneathItsRoot(string declared, string @base, string expected, string? root = null) =>
        Assert.AreEqual(expected, SnapshotHelperCapture.ReadPath(declared, root ?? Snapshot, @base, windows: false));

    [TestMethod]
    [DataRow("/homes/me", "/home", DisplayName = "beside it, sharing its first letters")]
    [DataRow("/var/x", "/home", DisplayName = "beside it")]
    [DataRow("/", "/home", DisplayName = "above it")]
    [DataRow("/Home/me", "/home", DisplayName = "under another case, which POSIX names another folder")]
    public void APosixRootTheVolumeSnapshotDoesNotHold_IsReadNowhereThroughIt(string declared, string @base) =>
        Assert.IsNull(SnapshotHelperCapture.ReadPath(declared, Snapshot, @base, windows: false));

    [TestMethod]
    [DataRow(@"C:\", @"C:\", ShadowCopy, DisplayName = "a drive's root, read at the shadow copy's own")]
    [DataRow(@"C:\Users\me", @"C:\", ShadowCopy + @"Users\me", DisplayName = "below a drive's root")]
    [DataRow(@"c:\users\ME", @"C:\", ShadowCopy + @"users\ME", DisplayName = "in another case, which Windows names the same folder")]
    [DataRow(@"C:/Users/me", @"C:\", ShadowCopy + @"Users\me", DisplayName = "with forward separators")]
    [DataRow(@"C:\mnt\data\x", @"C:\mnt\data\", ShadowCopy + "x", DisplayName = "below a volume mounted at a folder")]
    [DataRow(VolumeGuid + "Users", VolumeGuid, ShadowCopy + "Users", DisplayName = "below a volume GUID path")]
    public void AWindowsRootTheShadowCopyHolds_IsReadBeneathItsDevicePath(string declared, string @base, string expected) =>
        Assert.AreEqual(expected, SnapshotHelperCapture.ReadPath(declared, ShadowCopy, @base, windows: true));

    [TestMethod]
    [DataRow(@"C:\mnt\database", @"C:\mnt\data\", DisplayName = "beside a folder a volume is mounted at")]
    [DataRow(@"D:\x", @"C:\", DisplayName = "on another drive")]
    [DataRow(@"C:\mnt", @"C:\mnt\data\", DisplayName = "above it")]
    public void AWindowsRootTheShadowCopyDoesNotHold_IsReadNowhereThroughIt(string declared, string @base) =>
        Assert.IsNull(SnapshotHelperCapture.ReadPath(declared, ShadowCopy, @base, windows: true));
}
