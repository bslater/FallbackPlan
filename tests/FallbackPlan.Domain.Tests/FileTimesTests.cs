using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// The times a restore writes back onto a file it landed (FR-RST-004;
/// architecture 06 §3). A creation time is set where the platform has a call
/// that sets one, and nowhere else. .NET's own setter writes the modification
/// time instead on Linux, and on macOS whenever a volume keeps no creation
/// times, so using it would silently replace the time a restore had just put
/// back. A file's or folder's modification and access times are set together
/// in one call on Linux and macOS, onto the entry itself and never through a
/// final link (ADR-0084 Amendment 1).
/// </summary>
/// <remarks>
/// A captured time arrives from a manifest, which a restore treats as
/// untrusted input. One beyond the last instant a file can carry is answered
/// as nothing to apply, never as an exception that would end the run.
/// </remarks>
[TestClass]
public sealed class FileTimesTests : IDisposable
{
    private static readonly DateTime Created = new(2024, 7, 14, 9, 30, 15, 123, DateTimeKind.Utc);

    private static readonly DateTime Modified = new(2024, 8, 1, 17, 5, 42, 456, DateTimeKind.Utc);

    private static readonly DateTime Accessed = new(2024, 9, 2, 6, 40, 1, 789, DateTimeKind.Utc);

    /// <summary>What an entry carries before a test writes onto it: 2001-09-09, long before anything the test writes.</summary>
    private static readonly DateTime Before = new(2001, 9, 9, 1, 46, 40, DateTimeKind.Utc);

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-file-times-tests", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    public void CanSetCreationTime_IsTrueOnWindowsAndMacOsAlone() =>
        Assert.AreEqual(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), FileTimes.CanSetCreationTime);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows | TestPlatforms.MacOs, "only Windows and macOS can set a file's creation time")]
    [PlatformTrait(TestPlatforms.Windows | TestPlatforms.MacOs)]
    public void TrySetCreationTime_WhereThePlatformCan_SetsIt_AndLeavesTheModificationTimeAlone()
    {
        var path = Landed("created.bin");
        File.SetLastWriteTimeUtc(path, Modified);

        Assert.IsTrue(FileTimes.TrySetCreationTime(path, Created));

        Assert.AreEqual(Created, File.GetCreationTimeUtc(path));
        Assert.AreEqual(Modified, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows | TestPlatforms.MacOs, "only Windows and macOS can set a folder's creation time")]
    [PlatformTrait(TestPlatforms.Windows | TestPlatforms.MacOs)]
    public void TrySetCreationTime_OnAFolder_SetsItWhereThePlatformCan()
    {
        // A restore gives a folder its own times back as it does a file's
        // (ADR-0086). Windows opens a folder for its times differently from a
        // file, so the file's call alone is refused there.
        var folder = Directory.CreateDirectory(Path.Combine(_root, "folder")).FullName;
        Directory.SetLastWriteTimeUtc(folder, Modified);

        Assert.IsTrue(FileTimes.TrySetCreationTime(folder, Created));

        Assert.AreEqual(Created, Directory.GetCreationTimeUtc(folder));
        Assert.AreEqual(Modified, Directory.GetLastWriteTimeUtc(folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux has no call that sets a file's creation time")]
    [PlatformTrait(TestPlatforms.Linux)]
    public void TrySetCreationTime_OnLinux_SetsNothing_AndLeavesTheModificationTimeAlone()
    {
        var path = Landed("created.bin");
        File.SetLastWriteTimeUtc(path, Modified);

        Assert.IsFalse(FileTimes.TrySetCreationTime(path, Created));

        Assert.AreEqual(Modified, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    public void CanSetBothTimesAtOnce_IsTrueOnLinuxAndMacOsInA64BitProcess() =>
        Assert.AreEqual(
            (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && Environment.Is64BitProcess,
            FileTimes.CanSetBothTimesAtOnce);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "Linux and macOS set both times in one call")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void TrySetTimes_WritesBothOntoAFile()
    {
        var path = Landed("both.bin");

        Assert.IsTrue(FileTimes.TrySetTimes(path, Modified, Accessed));

        Assert.AreEqual(Modified, File.GetLastWriteTimeUtc(path));
        Assert.AreEqual(Accessed, File.GetLastAccessTimeUtc(path));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "Linux and macOS set both times in one call")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void TrySetTimes_WritesBothOntoAFolder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "folder")).FullName;

        Assert.IsTrue(FileTimes.TrySetTimes(folder, Modified, Accessed));

        Assert.AreEqual(Modified, Directory.GetLastWriteTimeUtc(folder));
        Assert.AreEqual(Accessed, Directory.GetLastAccessTimeUtc(folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "Linux and macOS set both times in one call")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void TrySetTimes_WithOneTimeAlone_LeavesTheOtherAsItWas()
    {
        var path = Landed("one.bin");
        Assert.IsTrue(FileTimes.TrySetTimes(path, Modified, Accessed));

        Assert.IsTrue(FileTimes.TrySetTimes(path, modifiedUtc: null, accessedUtc: Before));
        Assert.AreEqual(Modified, File.GetLastWriteTimeUtc(path));
        Assert.AreEqual(Before, File.GetLastAccessTimeUtc(path));

        Assert.IsTrue(FileTimes.TrySetTimes(path, modifiedUtc: Before, accessedUtc: null));
        Assert.AreEqual(Before, File.GetLastWriteTimeUtc(path));
        Assert.AreEqual(Before, File.GetLastAccessTimeUtc(path));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a link needs no privilege to create only on a POSIX host")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void TrySetTimes_NeverFollowsAFinalLink_WhatItPointsAtKeepsItsOwn()
    {
        // Something standing where a restore landed a file, swapped in after
        // the landing, is given the times itself and leads them nowhere.
        var target = Landed("target.bin");
        File.SetLastWriteTimeUtc(target, Before);
        File.SetLastAccessTimeUtc(target, Before);
        var link = Path.Combine(_root, "link");
        File.CreateSymbolicLink(link, target);

        Assert.IsTrue(FileTimes.TrySetTimes(link, Modified, Accessed));

        var status = LinkStatus.Of(link);
        Assert.AreEqual(Modified, status.ModifiedUtc);
        Assert.AreEqual(Accessed, status.AccessedUtc);
        Assert.AreEqual(Before, File.GetLastWriteTimeUtc(target), "the times went through the link");
        Assert.AreEqual(Before, File.GetLastAccessTimeUtc(target), "the times went through the link");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "Linux and macOS set both times in one call")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void TrySetTimes_WhereNothingIsThere_AnswersFalse() =>
        Assert.IsFalse(FileTimes.TrySetTimes(Path.Combine(_root, "absent.bin"), Modified, Accessed));

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "Windows has no one call for both times; the writer sets them through .NET")]
    [PlatformTrait(TestPlatforms.Windows)]
    public void TrySetTimes_OnWindows_WritesNothing()
    {
        var path = Landed("windows.bin");
        File.SetLastWriteTimeUtc(path, Before);

        Assert.IsFalse(FileTimes.TrySetTimes(path, Modified, Accessed));

        Assert.AreEqual(Before, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    public void FromUnixMilliseconds_AnInstantAFileCanCarry_IsThatInstant()
    {
        Assert.AreEqual(Modified, FileTimes.FromUnixMilliseconds((ulong)new DateTimeOffset(Modified).ToUnixTimeMilliseconds()));
        Assert.AreEqual(
            new DateTime(9999, 12, 31, 23, 59, 59, 999, DateTimeKind.Utc),
            FileTimes.FromUnixMilliseconds(253_402_300_799_999));
    }

    [TestMethod]
    public void FromUnixMilliseconds_BeyondTheLastInstantAFileCanCarry_IsNothing()
    {
        Assert.IsNull(FileTimes.FromUnixMilliseconds(253_402_300_800_000));
        Assert.IsNull(FileTimes.FromUnixMilliseconds(ulong.MaxValue));
        Assert.IsNull(FileTimes.FromUnixMilliseconds(null));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A straggling handle on a temp directory is not a test failure.
        }
    }

    private string Landed(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }
}
