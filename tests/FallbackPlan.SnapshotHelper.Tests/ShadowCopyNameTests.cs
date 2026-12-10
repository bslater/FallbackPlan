using System.Runtime.Versioning;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The name the helper gives a shadow copy's device in the object manager
/// (ADR-0072 Amendment 9; FR-SNP-017): while held, its root lists and reads
/// as the root of the device it names, by the file APIs that would not open
/// the device's own path as a folder; once disposed it is gone; and a second
/// name for the same shadow copy is refused, naming it. Any device serves, so
/// the volume the temporary folder is on stands for a shadow copy's, and the
/// test needs neither VSS nor an elevated process. That it goes with the
/// process holding it is <see cref="VssVolumeSnapshotTests"/>'.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class ShadowCopyNameTests : IDisposable
{
    private const string OnWindows = "the object manager is Windows's";

    private readonly string _folder = Directory.CreateTempSubdirectory("fbp-name-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, OnWindows)]
    public void AName_ReadsAsTheRootOfTheDeviceItNames_UntilItIsDisposed()
    {
        var file = Path.Combine(_folder, "notes.txt");
        File.WriteAllText(file, "through the name");
        var drive = Path.GetPathRoot(_folder)!;
        var device = VssVolume.DeviceOf(drive);
        Assert.IsNotNull(device, $"{drive} names no device");
        var beneath = Path.GetRelativePath(drive, _folder);

        var name = ShadowCopyName.Create(Guid.NewGuid(), @"\\?\GLOBALROOT" + device);
        var root = name.Root;
        try
        {
            Assert.AreEqual(device, VssVolume.DeviceOf(root));
            Assert.IsTrue(Directory.Exists(root), $"{root} is not a folder while it is held");
            var top = beneath.Split(Path.DirectorySeparatorChar)[0];
            Assert.Contains(top, Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).ToList());
            Assert.AreEqual("through the name", File.ReadAllText(Path.Combine(root, beneath, "notes.txt")));
        }
        finally
        {
            name.Dispose();
        }

        Assert.IsNull(VssVolume.DeviceOf(root), $"{root} is still named once disposed");
        Assert.IsFalse(Directory.Exists(root), $"{root} is still a folder once disposed");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, OnWindows)]
    public void ASecondNameForTheSameShadowCopy_IsRefused_NamingIt()
    {
        var device = VssVolume.DeviceOf(Path.GetPathRoot(_folder)!);
        var snapshot = Guid.NewGuid();
        using var first = ShadowCopyName.Create(snapshot, @"\\?\GLOBALROOT" + device);

        var refused = Assert.ThrowsExactly<IOException>(() => ShadowCopyName.Create(snapshot, @"\\?\GLOBALROOT" + device));

        Assert.Contains(ShadowCopyName.NameOf(snapshot), refused.Message, StringComparison.Ordinal);
        Assert.AreEqual(device, VssVolume.DeviceOf(first.Root), "the first is untouched");
    }
}
