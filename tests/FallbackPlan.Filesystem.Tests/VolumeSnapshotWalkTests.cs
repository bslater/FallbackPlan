using System.Diagnostics;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// A walk told where its root is declared, reading it from elsewhere, reports
/// the declared root's device in every identity, so that the unchanged-file
/// short-circuit and rename detection (NFR-PERF-003) find through a volume
/// snapshot what they found live (ADR-0072 Amendment 4, FR-SNP-016). The
/// device it read is kept beside the identity, and revalidation answers in the
/// identity's terms, whether it reads the object through the walk's
/// descriptor or by its path. A folder over which the declared tree has
/// another volume mounted is recorded as the live walk records it: from its
/// own stat where it is declared, with the boundary's diagnostic and nothing
/// beneath, though the volume snapshot holds the folder the mount covers,
/// files and all (ADR-0072 Amendment 16).
/// </summary>
/// <remarks>
/// A volume snapshot is a device of its own, which only root can make. These
/// tests stand a copy of the declared folder on another device in for one:
/// memory, at <c>/dev/shm</c>, against the temporary directory's disk. A copy
/// keeps no inode numbers, so what they hold is the device alone; the Btrfs
/// tests in <c>SnapshotHelper.Tests</c> hold the rest, through a real volume
/// snapshot.
/// </remarks>
[TestClass]
public sealed class VolumeSnapshotWalkTests : IDisposable
{
    private const string OnLinux = "/dev/shm is Linux's memory-backed folder, the other device these tests read from";

    private readonly string _name = $"fbp-walk-{Guid.NewGuid():n}";
    private readonly LocalFileSystemSource _source = new();

    private string Declared => Path.Combine(Path.GetTempPath(), _name);

    private string Read => Path.Combine("/dev/shm", _name);

    private string Beside => Declared + "-copy";

    private readonly List<string> _mounted = [];

    public void Dispose()
    {
        foreach (var mounted in _mounted)
        {
            Run("umount", mounted);
        }

        foreach (var folder in new[] { Declared, Read, Beside })
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, OnLinux)]
    public async Task AWalkReadingElsewhere_ReportsTheDeclaredRootsDevice_InEveryIdentity_AndKeepsTheDeviceItRead()
    {
        var (declared, read) = Devices();

        var entries = await WalkAsync(new ScanOptions { DeclaredRoot = Declared });

        Assert.HasCount(4, entries, "the root, a folder and a file in each");
        foreach (var entry in entries)
        {
            Assert.AreEqual(declared, entry.Identity?.Device, $"'{entry.RelativePath}' names the declared root's device");
            Assert.AreEqual(read, entry.ReadDevice, $"'{entry.RelativePath}' keeps the device it was read on");
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, OnLinux)]
    public async Task Revalidation_OfAnEntryReadElsewhere_AnswersInTheIdentitysTerms_ThroughTheDescriptorAndByPath()
    {
        var (declared, _) = Devices();
        var file = (await WalkAsync(new ScanOptions { DeclaredRoot = Declared }, detach: true))
            .Single(entry => entry.RelativePath == "notes.txt");

        try
        {
            Assert.IsNotNull(file.ContentHandle, "the walk's own descriptor, detached");
            Assert.AreEqual(declared, _source.Revalidate(file)?.Identity?.Device, "through the descriptor");
            Assert.AreEqual(declared, _source.Revalidate(file with { ContentHandle = null })?.Identity?.Device, "by its path");
            Assert.AreEqual(file.Identity?.FileId, _source.Revalidate(file)?.Identity?.FileId);
        }
        finally
        {
            file.ContentHandle?.Dispose();
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, OnLinux)]
    public async Task AWalkReadingWhereItIsDeclared_ReportsTheDeviceItRead_AndKeepsNoOther()
    {
        var (_, read) = Devices();

        var entries = await WalkAsync(new ScanOptions());

        Assert.IsTrue(entries.All(entry => entry.Identity?.Device == read && entry.ReadDevice is null));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, OnLinux)]
    public async Task AWalkWhoseDeclaredRootIsGone_ReportsTheDeviceItRead()
    {
        var (_, read) = Devices();
        Directory.Delete(Declared, recursive: true);

        var entries = await WalkAsync(new ScanOptions { DeclaredRoot = Declared });

        Assert.IsTrue(entries.All(entry => entry.Identity?.Device == read && entry.ReadDevice is null),
            "with no declared device to name, the walk names the one it read rather than guess");
    }

    [TestMethod]
    [TestCategory("VolumeSnapshot")]
    [PrivilegedPlatformCondition(TestPlatforms.Linux, OnLinux)]
    public async Task AFolderAVolumeIsMountedOverWhereItIsDeclared_IsRecordedAsTheLiveWalkRecordsIt_ItsBoundaryAndNothingBeneath()
    {
        Devices();

        // What a volume snapshot holds there: the folder the mount covers,
        // and what was put in it before the mount.
        Directory.CreateDirectory(Path.Combine(Read, "mounted"));
        File.WriteAllText(Path.Combine(Read, "mounted", "covered.txt"), "beneath the mount");
        var mounted = Path.Combine(Declared, "mounted");
        Directory.CreateDirectory(mounted);
        Run("mount", "-t", "ramfs", "-o", "mode=0700", "ramfs", mounted);
        _mounted.Add(mounted);
        File.WriteAllText(Path.Combine(mounted, "inside.txt"), "on the mounted volume");

        var live = (await WalkAsync(Declared, new ScanOptions())).Single(entry => entry.RelativePath == "mounted");
        var entries = await WalkAsync(Read, new ScanOptions { DeclaredRoot = Declared });

        var through = Assert.ContainsSingle(entry => entry.RelativePath == "mounted", entries);
        SequenceAssert.AreEqual(live.Diagnostics, through.Diagnostics);
        Assert.Contains("mount-boundary: ramfs", through.Diagnostics, "the mounted volume's boundary, not the copy's tmpfs");
        Assert.AreEqual(live.Identity, through.Identity, "named as the mounted volume's root is named live");
        Assert.AreEqual(live.Metadata.PosixMode, through.Metadata.PosixMode, "the mounted volume's mode, not the covered folder's");
        Assert.AreEqual(live.Metadata.ModifiedAt, through.Metadata.ModifiedAt);
        Assert.DoesNotContain(entry => entry.RelativePath.StartsWith("mounted/", StringComparison.Ordinal), entries, "nothing beneath, covered or mounted");
        Assert.AreEqual(Path.Combine(Read, "docs"), entries.Single(entry => entry.RelativePath == "docs").FullPath, "a folder no mount covers is still read through the copy");
    }

    [TestMethod]
    [TestCategory("VolumeSnapshot")]
    [PrivilegedPlatformCondition(TestPlatforms.Linux, OnLinux)]
    public async Task OnlyAFolderBothTheCopyAndTheDeclaredTreeHold_IsABoundaryTheCopyCannotSeePast()
    {
        Devices();

        // A folder in the copy where the declared tree now has a file of
        // another volume mounted: the copy's folder is read.
        Directory.CreateDirectory(Path.Combine(Read, "swapped"));
        File.WriteAllText(Path.Combine(Read, "swapped", "kept.txt"), "in the copy");
        var source = Path.Combine(Read, "elsewhere.txt");
        File.WriteAllText(source, "a file of the copy's device");
        var swapped = Path.Combine(Declared, "swapped");
        File.WriteAllText(swapped, "the declared tree's file");
        Run("mount", "--bind", source, swapped);
        _mounted.Add(swapped);

        // A file in the copy where the declared tree now has a folder of
        // another volume mounted: the copy's file is read.
        File.WriteAllText(Path.Combine(Read, "was-a-file"), "a file in the copy");
        var mounted = Path.Combine(Declared, "was-a-file");
        Directory.CreateDirectory(mounted);
        Run("mount", "-t", "ramfs", "ramfs", mounted);
        _mounted.Add(mounted);

        var entries = await WalkAsync(Read, new ScanOptions { DeclaredRoot = Declared });

        var folder = Assert.ContainsSingle(entry => entry.RelativePath == "swapped", entries);
        Assert.AreEqual(ScanEntryKind.Directory, folder.Kind);
        Assert.DoesNotContain(diagnostic => diagnostic.StartsWith("mount-boundary", StringComparison.Ordinal), folder.Diagnostics);
        Assert.ContainsSingle(entry => entry.RelativePath == "swapped/kept.txt", entries);
        var file = Assert.ContainsSingle(entry => entry.RelativePath == "was-a-file", entries);
        Assert.AreEqual(ScanEntryKind.File, file.Kind);
        Assert.DoesNotContain(diagnostic => diagnostic.StartsWith("mount-boundary", StringComparison.Ordinal), file.Diagnostics);
    }

    [TestMethod]
    [TestCategory("VolumeSnapshot")]
    [PrivilegedPlatformCondition(TestPlatforms.Linux, OnLinux)]
    public async Task ACopyOnTheDeclaredRootsOwnDevice_IsReadThroughEveryFolder_AsAShadowCopyIs()
    {
        // A shadow copy keeps its volume's serial (Amendment 11), so a walk
        // through one names no device it reads and has nothing to compare.
        foreach (var folder in new[] { Declared, Beside })
        {
            Directory.CreateDirectory(Path.Combine(folder, "docs"));
            File.WriteAllText(Path.Combine(folder, "docs", "plan.txt"), "the same words in each");
        }

        var entries = await WalkAsync(Beside, new ScanOptions { DeclaredRoot = Declared });

        Assert.AreEqual(Path.Combine(Beside, "docs", "plan.txt"), entries.Single(entry => entry.RelativePath == "docs/plan.txt").FullPath);
    }

    /// <summary>The declared folder and its copy on another device, and each one's device.</summary>
    private (ulong Declared, ulong Read) Devices()
    {
        foreach (var folder in new[] { Declared, Read })
        {
            Directory.CreateDirectory(Path.Combine(folder, "docs"));
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "the same words in each");
            File.WriteAllText(Path.Combine(folder, "docs", "plan.txt"), "and here");
        }

        var declared = _source.DeviceOf(Declared)!.Value;
        var read = _source.DeviceOf(Read)!.Value;
        if (declared == read)
        {
            Assert.Inconclusive($"{Read} and {Declared} are on one device here, so nothing tells their devices apart");
        }

        return (declared, read);
    }

    /// <summary>Every entry the walk of the copy emits, the root's included, each once.</summary>
    private Task<List<ScanEntry>> WalkAsync(ScanOptions options, bool detach = false) => WalkAsync(Read, options, detach);

    /// <summary>Every entry a walk of a folder emits, the root's included, each once.</summary>
    private async Task<List<ScanEntry>> WalkAsync(string root, ScanOptions options, bool detach = false)
    {
        List<ScanEntry> entries = [];
        await foreach (var scanEvent in _source.ScanAsync(root, options, CancellationToken.None))
        {
            switch (scanEvent)
            {
                case ScanEvent.EnterDirectory enter:
                    entries.Add(enter.Entry);
                    break;
                case ScanEvent.Leaf leaf:
                    entries.Add(detach ? _source.Detach(leaf.Entry) : leaf.Entry);
                    break;
                case ScanEvent.Failure failure:
                    Assert.Fail($"{failure.Detail.RelativePath}: {failure.Detail.Detail}");
                    break;
                default:
                    break;
            }
        }

        return entries;
    }

    private static void Run(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, $"{file} {string.Join(' ', arguments)}: {error}");
    }
}
