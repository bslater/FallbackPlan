using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Where a walk reads a root through a volume snapshot (ADR-0072 Amendment 3;
/// FR-SNP-016): the snapshot's root joined with the part of the root's path
/// beyond the mount point or subvolume root the helper answered, matched by
/// whole components, and nowhere for a root the volume snapshot does not hold.
/// On macOS a root a firmlink reaches the data volume by is at the same path
/// beneath the data volume's mount point, once its links are resolved
/// (ADR-0072 Amendment 14). Pure functions of strings, so each platform's
/// shapes are checked on every platform, but for the one that resolves
/// macOS's own <c>/tmp</c>.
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

    [TestMethod]
    [DataRow("/Users/me/docs", "/System/Volumes/Data/Users/me/docs", DisplayName = "a user's folder, which /Users reaches the data volume by")]
    [DataRow("/private/var/folders/x/T/fbp", "/System/Volumes/Data/private/var/folders/x/T/fbp", DisplayName = "a temporary folder, through /private")]
    [DataRow("/System/Volumes/Data/Users/me", "/System/Volumes/Data/Users/me", DisplayName = "declared beneath the data volume's own mount point")]
    [DataRow("/System/Volumes/Data", "/System/Volumes/Data", DisplayName = "the data volume's mount point itself")]
    [DataRow("/System/Volumes/Database/x", "/System/Volumes/Data/System/Volumes/Database/x", DisplayName = "a path only beginning as the mount point's, matched by whole components")]
    public void AMacRootTheDataVolumeHolds_IsAtTheSamePathBeneathItsMountPoint(string declared, string expected) =>
        Assert.AreEqual(expected, SnapshotHelperCapture.OnDataVolume(declared, "/System/Volumes/Data"));

    [TestMethod]
    [DataRow("/Volumes/Archive/x", "/Volumes/Archive", DisplayName = "on another volume, beneath its own mount point")]
    [DataRow("/Users/me", "/", DisplayName = "on a volume mounted at the root")]
    [DataRow("/Users/me", "/System/Volumes/Data2", DisplayName = "on a volume whose mount point only begins as the data volume's")]
    public void AMacRootOnAnotherVolume_IsAsDeclared(string declared, string mountPoint) =>
        Assert.AreEqual(declared, SnapshotHelperCapture.OnDataVolume(declared, mountPoint));

    [TestMethod]
    public void AUsersFolder_IsReadBeneathTheDataVolumesSnapshot_AtItsPathWithinTheVolume() =>
        Assert.AreEqual(
            Snapshot + "/Users/me/docs",
            SnapshotHelperCapture.ReadPath(
                SnapshotHelperCapture.OnDataVolume("/Users/me/docs", "/System/Volumes/Data"), Snapshot, "/System/Volumes/Data", windows: false));

    [TestMethod]
    [PlatformCondition(TestPlatforms.MacOs, "/tmp is a link on macOS's system volume, which no volume snapshot of the data volume holds")]
    public void AMacRootDeclaredBeneathTmp_IsReadBeneathPrivateTmp_OnTheDataVolume()
    {
        var declared = Path.Combine("/tmp", "fbp-read-" + Guid.NewGuid().ToString("n")[..12]);
        Directory.CreateDirectory(declared);
        try
        {
            Assert.AreEqual(
                Snapshot + "/private" + declared,
                SnapshotHelperCapture.ReadPath(
                    SnapshotHelperCapture.OnDataVolume(SnapshotHelperCapture.Resolved(declared), "/System/Volumes/Data"),
                    Snapshot,
                    "/System/Volumes/Data",
                    windows: false));
        }
        finally
        {
            Directory.Delete(declared);
        }
    }
}
