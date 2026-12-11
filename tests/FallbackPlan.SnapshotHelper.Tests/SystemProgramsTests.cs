using System.Runtime.Versioning;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Where the helper finds the programs it runs as root on Linux (ADR-0072
/// Amendment 18; FR-SNP-017): in the system's own directories, in order, and
/// only a regular file root owns and only root may write, reached through
/// directories root owns and only root may write, every link on the way
/// among them. A program found nowhere it may run is an
/// <see cref="IOException"/> naming each place and why it was passed over,
/// the failure a machine without a file system's tools already answers with.
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class SystemProgramsTests
{
    private const uint Root = 0;

    [TestMethod]
    public void TheDirectoriesLookedIn_AreTheSystemsOwn_InOrder()
    {
        SequenceAssert.AreEqual(["/usr/sbin", "/sbin", "/usr/bin", "/bin"], SystemPrograms.Places);
    }

    [TestMethod]
    public void AProgramAtUsrSbin_IsFoundThere()
    {
        var tree = new Tree().File("/usr/sbin/zfs").File("/sbin/zfs");

        Assert.AreEqual("/usr/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AProgramOnlyAtSbin_IsFoundThere()
    {
        // A system that has not merged /sbin into /usr keeps its volume tools
        // there, LVM's among them.
        var tree = new Tree().Dir("/usr/sbin").File("/sbin/lvm");

        Assert.AreEqual("/sbin/lvm", tree.Programs.Find("lvm"));
    }

    [TestMethod]
    public void AProgramOnlyAtBin_IsFoundThere()
    {
        var tree = new Tree().Dir("/usr/sbin").Dir("/sbin").Dir("/usr/bin").File("/bin/mount");

        Assert.AreEqual("/bin/mount", tree.Programs.Find("mount"));
    }

    [TestMethod]
    public void AProgramReachedThroughLinks_IsRunByThePathItWasFoundAt()
    {
        // A merged system links /sbin to usr/sbin, and an alternatives
        // system links a program to its chosen version. Every link is
        // judged, and the program is run by its own name, not its target's.
        var tree = new Tree()
            .Link("/sbin", "usr/sbin")
            .Link("/usr/sbin/zfs", "/etc/alternatives/zfs")
            .Link("/etc/alternatives/zfs", "../../usr/lib/zfs/zfs")
            .File("/usr/lib/zfs/zfs");

        Assert.AreEqual("/usr/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AProgramThatIsALinkToAnotherName_KeepsItsOwnName()
    {
        // A program that serves several names reads which it is from the
        // name it is run by: mkfs.ext4 is mke2fs, which run as mke2fs makes
        // ext2, and a busybox system's mount is busybox.
        var tree = new Tree().Link("/usr/sbin/mkfs.ext4", "mke2fs").File("/usr/sbin/mke2fs");

        Assert.AreEqual("/usr/sbin/mkfs.ext4", tree.Programs.Find("mkfs.ext4"));
    }

    [TestMethod]
    public void AProgramFoundThroughALinkedFolder_IsRunThroughIt()
    {
        var tree = new Tree().Dir("/usr/sbin").Link("/sbin", "usr/lib/sbin").File("/usr/lib/sbin/lvm");

        Assert.AreEqual("/sbin/lvm", tree.Programs.Find("lvm"));
    }

    [TestMethod]
    public void AProgramRootDoesNotOwn_IsPassedOver_ForTheNext()
    {
        var tree = new Tree().File("/usr/sbin/zfs", uid: 1000).File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AProgramOthersMayWrite_IsPassedOver_ForTheNext()
    {
        var tree = new Tree().File("/usr/sbin/zfs", mode: "775").File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AProgramEveryoneButItsGroupMayWrite_IsPassedOver_ForTheNext()
    {
        var tree = new Tree().File("/usr/sbin/zfs", mode: "757").File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AProgramInADirectoryOthersMayWrite_IsPassedOver_ForTheNext()
    {
        var tree = new Tree().Dir("/usr/sbin", mode: "1777").File("/usr/sbin/zfs").File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AProgramBeneathADirectoryRootDoesNotOwn_IsPassedOver_ForTheNext()
    {
        var tree = new Tree().Dir("/usr", uid: 1000).File("/usr/sbin/zfs").File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void ALinkEndingInADirectoryOthersMayWrite_IsPassedOver_ForTheNext()
    {
        var tree = new Tree()
            .Dir("/tmp", mode: "1777")
            .File("/tmp/zfs")
            .Link("/usr/sbin/zfs", "/tmp/zfs")
            .File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void ALinkPassingThroughADirectoryOthersMayWrite_IsPassedOver_ForTheNext()
    {
        // Whoever may write a directory a link passes through may point it
        // at another of root's programs, so the link is not root's to follow.
        var tree = new Tree()
            .Dir("/var/tmp", mode: "1777")
            .Link("/var/tmp/zfs", "/usr/lib/zfs/zfs")
            .File("/usr/lib/zfs/zfs")
            .Link("/usr/sbin/zfs", "/var/tmp/zfs")
            .File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AFolderOfTheProgramsName_IsPassedOver_ForTheNext()
    {
        var tree = new Tree().Dir("/usr/sbin/zfs").File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void APipeOfTheProgramsName_IsPassedOver_ForTheNext()
    {
        var tree = new Tree().Pipe("/usr/sbin/zfs").File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void LinksThatDoNotEnd_ArePassedOver_ForTheNext()
    {
        var tree = new Tree().Link("/usr/sbin/zfs", "/usr/sbin/zfs-again").Link("/usr/sbin/zfs-again", "/usr/sbin/zfs").File("/sbin/zfs");

        Assert.AreEqual("/sbin/zfs", tree.Programs.Find("zfs"));
    }

    [TestMethod]
    public void AProgramFoundNowhere_IsAnIOException_NamingEachPlace_AndWhy()
    {
        var tree = new Tree()
            .File("/usr/sbin/zfs", uid: 1000)
            .Dir("/sbin", mode: "777")
            .File("/sbin/zfs")
            .Dir("/usr/bin/zfs")
            .Dir("/bin");

        var refused = Assert.ThrowsExactly<IOException>(() => tree.Programs.Find("zfs"));

        Assert.Contains("'zfs'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("/usr/sbin/zfs is not root's", refused.Message, StringComparison.Ordinal);
        Assert.Contains("/sbin may be written by others than root", refused.Message, StringComparison.Ordinal);
        Assert.Contains("/usr/bin/zfs is not a file", refused.Message, StringComparison.Ordinal);
        Assert.Contains("/bin/zfs is not there", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void UnderARootFolderOthersMayWrite_NothingIsRun()
    {
        var tree = new Tree().Dir("/", mode: "777").File("/usr/sbin/zfs").File("/sbin/zfs");

        var refused = Assert.ThrowsExactly<IOException>(() => tree.Programs.Find("zfs"));

        Assert.Contains("/ may be written by others than root", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AFoldersParent_IsReadByItsSlashes_OnEveryPlatform()
    {
        // The tree is POSIX's whichever platform runs the test, and the
        // platform's own path methods would read its slashes as its own.
        Assert.AreEqual("/usr", SystemPrograms.ParentOf("/usr/sbin"));
        Assert.AreEqual("/", SystemPrograms.ParentOf("/usr"));
        Assert.AreEqual("/", SystemPrograms.ParentOf("/"));
    }

    [TestMethod]
    public void ANameWithAPath_IsRefused()
    {
        // Only a bare name is looked for: a path would reach outside the
        // places the helper trusts.
        var tree = new Tree().File("/usr/sbin/zfs");

        Assert.ThrowsExactly<ArgumentException>(() => tree.Programs.Find("../sbin/zfs"));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "The helper looks for its programs on Linux")]
    public void OnThisMachine_MountIsFound_AsAFileRootOwns_AndOnlyRootMayWrite()
    {
        var mount = SystemPrograms.Standard.Find("mount");

        Assert.IsTrue(LocalFileSystemSource.TryStat(mount, out var stat), mount);
        Assert.IsTrue(stat.IsRegularFile, mount);
        Assert.AreEqual(Root, stat.Uid, mount);
        Assert.AreEqual(0u, stat.PermissionBits & Octal("022"), mount);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "The helper looks for its programs on Linux")]
    public void OnThisMachine_AProgramThatIsALink_IsFoundByItsOwnName()
    {
        // sh is a link to the system's shell on every runner this suite
        // knows; found, it keeps its name.
        var sh = SystemPrograms.Standard.Find("sh");

        Assert.AreEqual("sh", Path.GetFileName(sh), sh);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "The helper looks for its programs on Linux")]
    public void OnThisMachine_AProgramInAFolderOthersMayWrite_IsNotRun()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fbp-" + Guid.NewGuid().ToString("n")[..12]);
        Directory.CreateDirectory(folder);
        try
        {
            File.SetUnixFileMode(folder, (UnixFileMode)Octal("777"));
            File.WriteAllText(Path.Combine(folder, "fbp-tool"), "#!/bin/sh\n");
            File.SetUnixFileMode(Path.Combine(folder, "fbp-tool"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var programs = new SystemPrograms([folder], SystemPrograms.Standard.Stat, SystemPrograms.Standard.LinkOf);

            var refused = Assert.ThrowsExactly<IOException>(() => programs.Find("fbp-tool"));
            // The folder, or the temporary folder above it, is the first
            // on the way that others may write.
            Assert.Contains("may be written by others than root", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static uint Octal(string digits) => Convert.ToUInt32(digits, 8);

    /// <summary>A file tree held in memory: every folder root's and 755 unless said otherwise.</summary>
    private sealed class Tree
    {
        private const uint Folder = 0x4000;
        private const uint Regular = 0x8000;
        private const uint Symlink = 0xA000;
        private const uint Fifo = 0x1000;

        private readonly Dictionary<string, (StatResult Stat, string? Link)> _entries = new(StringComparer.Ordinal)
        {
            ["/"] = (Entry(Folder, Root, "755"), null),
        };

        public SystemPrograms Programs => new(SystemPrograms.Places, Stat, LinkOf);

        public Tree Dir(string path, uint uid = Root, string mode = "755")
        {
            Parents(path);
            _entries[path] = (Entry(Folder, uid, mode), null);
            return this;
        }

        public Tree File(string path, uint uid = Root, string mode = "755")
        {
            Parents(path);
            _entries[path] = (Entry(Regular, uid, mode), null);
            return this;
        }

        public Tree Pipe(string path)
        {
            Parents(path);
            _entries[path] = (Entry(Fifo, Root, "755"), null);
            return this;
        }

        public Tree Link(string path, string target)
        {
            Parents(path);
            _entries[path] = (Entry(Symlink, Root, "777"), target);
            return this;
        }

        private StatResult? Stat(string path) => _entries.TryGetValue(path, out var entry) ? entry.Stat : null;

        private string? LinkOf(string path) => _entries.TryGetValue(path, out var entry) ? entry.Link : null;

        private void Parents(string path)
        {
            for (var parent = SystemPrograms.ParentOf(path); parent.Length > 1; parent = SystemPrograms.ParentOf(parent))
            {
                _entries.TryAdd(parent, (Entry(Folder, Root, "755"), null));
            }
        }

        private static StatResult Entry(uint type, uint uid, string mode) => new(
            Device: 1,
            FileId: 1,
            LinkCount: 1,
            Mode: type | Octal(mode),
            Uid: uid,
            Gid: 0,
            Size: 0,
            ModifiedAtMs: null,
            CreatedAtMs: null,
            AccessedAtMs: null,
            RdevMajor: 0,
            RdevMinor: 0);
    }
}
