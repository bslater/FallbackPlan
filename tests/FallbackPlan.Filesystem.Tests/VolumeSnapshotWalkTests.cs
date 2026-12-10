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
/// descriptor or by its path.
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

    public void Dispose()
    {
        foreach (var folder in new[] { Declared, Read })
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
    private async Task<List<ScanEntry>> WalkAsync(ScanOptions options, bool detach = false)
    {
        List<ScanEntry> entries = [];
        await foreach (var scanEvent in _source.ScanAsync(Read, options, CancellationToken.None))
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
}
