using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Restore;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore's plan judges each item by the whole path it is written under
/// where it lands, against the longest path the platform opens (FR-RST-003;
/// ADR-0170 Amendment 10). Where it lands is the folder the run writes to:
/// the output in place, the run's own quarantine folder under it otherwise,
/// and the folder of the run it continues on a resume. A file is written first
/// under a spool name beside it, which is judged too where it is the longer.
/// An item whose own path in the snapshot is already past the limit is the
/// plan's conflict, and is not named twice.
/// </summary>
/// <remarks>
/// The limit stated for Linux and macOS is held to the platform itself: a file
/// at a path of that many bytes, through no link, opens there, and one a byte
/// longer does not. So is how each counts a path through a link: macOS with
/// the link followed, so a path short of the limit as written but past it so
/// counted is refused, and Linux as written, so the same path opens. Windows
/// opens a path far longer than any other platform here, and a plan there is
/// not judged by one.
/// </remarks>
[TestClass]
public sealed class RestorePathLengthTests : IDisposable
{
    /// <summary>The spool a file is first written under: <c>.fbp-restore-</c>, sixteen hex digits and <c>.tmp</c>.</summary>
    private const int SpoolNameBytes = 33;

    // Where it really is: macOS's temporary folder lies through a link, and
    // the arithmetic below counts the path as written.
    private readonly string _root = RestorePaths.ThroughLinks(
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-path-length", Guid.NewGuid().ToString("n"))).FullName);

    private string Output => Path.Combine(_root, "out");

    private int OutputBytes => Bytes(Output);

    public void Dispose()
    {
        try
        {
            // A tree made through the link is let go through it: by its real
            // name it may lie past the longest path the platform opens.
            var link = Path.Combine(_root, "l");
            if (Directory.Exists(link))
            {
                foreach (var made in Directory.EnumerateDirectories(link))
                {
                    Directory.Delete(made, recursive: true);
                }
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A straggling handle on a temp directory is not a test failure.
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "Linux and macOS each state the longest path they open")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void TheLimitThisPlatformStates_IsTheLongestPathItOpens()
    {
        var limit = RestoreTargetProfile.ForLocalPlatform().MaxPathBytes;
        Assert.IsNotNull(limit);
        Assert.AreEqual(RestorePathLengths.OfThisPlatform, limit);

        var longest = PathOfBytes(_root, (int)limit.Value);
        File.WriteAllBytes(longest, [1]);
        Assert.AreEqual(1L, new FileInfo(longest).Length);

        var past = PathOfBytes(_root, (int)limit.Value + 1);
        Assert.ThrowsExactly<PathTooLongException>(() => File.WriteAllBytes(past, [1]));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a link to a folder is made without a privilege on Linux and macOS")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void APathThroughALink_IsCountedAsThePlatformCountsIt()
    {
        Assert.AreEqual(OperatingSystem.IsMacOS(), RestorePathLengths.CountsThroughLinks);
        var limit = (int)RestoreTargetProfile.ForLocalPlatform().MaxPathBytes!.Value;

        // Through a link to a folder a hundred bytes longer: fifty short of
        // the limit as written, fifty past it with the link followed.
        var link = Path.Combine(_root, "l");
        Directory.CreateSymbolicLink(link, Directory.CreateDirectory(Path.Combine(_root, new string('r', 101))).FullName);
        var path = PathOfBytes(link, limit - 50);

        if (RestorePathLengths.CountsThroughLinks)
        {
            Assert.ThrowsExactly<PathTooLongException>(() => File.WriteAllBytes(path, [1]));
        }
        else
        {
            File.WriteAllBytes(path, [1]);
            Assert.AreEqual(1L, new FileInfo(path).Length);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a link to a folder is made without a privilege on Linux and macOS")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void AnOutputReachedThroughALink_IsCountedAsThePlatformCountsIt()
    {
        var real = Directory.CreateDirectory(Path.Combine(_root, new string('r', 101))).FullName;
        var link = Path.Combine(_root, "l");
        Directory.CreateSymbolicLink(link, real);
        var output = Path.Combine(link, "out");
        var limit = (uint)(Bytes(output) + 1 + 40);
        var plan = Plan((new string('f', 40), EntryKind.File));

        var conflicts = RestorePathLengths.TooLong([new RestoreSlice(plan, output)], RestoreDestinationMode.InPlace, limit);

        if (RestorePathLengths.CountsThroughLinks)
        {
            var conflict = Assert.ContainsSingle(conflicts);
            Assert.Contains($"{Bytes(Path.Combine(real, "out")) + 1 + 40} bytes", conflict.Reason, StringComparison.Ordinal);
        }
        else
        {
            Assert.IsEmpty(conflicts);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows opens a path past any limit a plan judges by")]
    [PlatformTrait(TestPlatforms.Windows)]
    public void OnWindows_NoLimitIsStated()
    {
        Assert.IsNull(RestorePathLengths.OfThisPlatform);
        Assert.IsNull(RestoreTargetProfile.ForLocalPlatform().MaxPathBytes);
    }

    [TestMethod]
    public void InPlace_AFilePastTheLimitWhereItLands_IsAConflict_NamingItsBytesAndTheLimit()
    {
        var limit = (uint)(OutputBytes + 1 + 40);
        var fits = new string('f', 40);
        var past = new string('p', 41);
        var plan = Plan((fits, EntryKind.File), (past, EntryKind.File));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, limit));

        Assert.AreEqual(past, conflict.Path);
        Assert.Contains($"{OutputBytes + 1 + 41} bytes", conflict.Reason, StringComparison.Ordinal);
        Assert.Contains($"{limit} bytes", conflict.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AFileWhoseSpoolIsLongerThanItsName_IsJudgedByItsSpool_AndAFolderOrLinkByItsOwnPath()
    {
        var limit = (uint)(OutputBytes + 1 + 20);
        var plan = Plan(("b.txt", EntryKind.File), ("folder", EntryKind.DirectoryPlaceholder), ("link", EntryKind.Symlink));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, limit));

        Assert.AreEqual("b.txt", conflict.Path);
        Assert.Contains($"{OutputBytes + 1 + SpoolNameBytes} bytes", conflict.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Quarantined_TheRunsOwnFolderIsCounted()
    {
        var quarantine = 1 + Bytes(RestoreExecutionOptions.DefaultQuarantineDirectory) + 1 + RestoreExecutionOptions.RunIdLength;
        var limit = (uint)(OutputBytes + quarantine + 1 + 40);
        var fits = new string('f', 40);
        var past = new string('p', 41);
        var plan = Plan((fits, EntryKind.File), (past, EntryKind.File));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.Quarantine, limit));
        Assert.AreEqual(past, conflict.Path);
        Assert.Contains($"{OutputBytes + quarantine + 1 + 41} bytes", conflict.Reason, StringComparison.Ordinal);

        // The same limit in place leaves room for both.
        Assert.IsEmpty(RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, limit));
    }

    [TestMethod]
    public void Resumed_TheFolderOfTheRunItContinuesIsCounted()
    {
        var resumed = Path.Combine(Output, RestoreExecutionOptions.DefaultQuarantineDirectory, "an-earlier-run-with-a-longer-name");
        var limit = (uint)(Bytes(resumed) + 1 + 40);
        var plan = Plan((new string('f', 40), EntryKind.File), (new string('p', 41), EntryKind.File));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output, resumed)], RestoreDestinationMode.Quarantine, limit));

        Assert.AreEqual(new string('p', 41), conflict.Path);
    }

    [TestMethod]
    public void AnItemThePlanAlreadyNamesForItsOwnPath_IsNotNamedTwice_AndASlicesLabelIsPartOfItsPath()
    {
        var limit = (uint)(OutputBytes + 1 + 40);
        var ownPathPast = new string('o', (int)limit + 1);
        var plan = Plan((ownPathPast, EntryKind.File), (new string('p', 41), EntryKind.File));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output, LabelPrefix: "home/")], RestoreDestinationMode.InPlace, limit));

        Assert.AreEqual("home/" + new string('p', 41), conflict.Path);
    }

    [TestMethod]
    public void WithNoLimit_NothingIsJudged()
    {
        var plan = Plan((new string('p', 4_000), EntryKind.File));

        Assert.IsEmpty(RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, null));
    }

    [TestMethod]
    public void ARunsId_IsAsLongAsTheJudgementCountsIt()
    {
        Assert.HasCount(RestoreExecutionOptions.RunIdLength, RestoreExecutionOptions.NewRunId());
        Assert.AreNotEqual(RestoreExecutionOptions.NewRunId(), RestoreExecutionOptions.NewRunId());
    }

    private static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    /// <summary>
    /// A path of exactly <paramref name="bytes"/> bytes as written, under
    /// <paramref name="under"/>, its folders made and the file not, so a
    /// write there fails for its length alone.
    /// </summary>
    private static string PathOfBytes(string under, int bytes)
    {
        var path = under;
        while (bytes - Bytes(path) - 1 > 200)
        {
            path = Path.Combine(path, new string('d', Math.Min(200, bytes - Bytes(path) - 1 - 200)));
        }

        Directory.CreateDirectory(path);
        var name = new string('f', bytes - Bytes(path) - 1);
        var file = Path.Combine(path, name);
        Assert.AreEqual(bytes, Bytes(file));
        return file;
    }

    private static RestorePlan Plan(params (string Path, EntryKind Kind)[] entries) => new()
    {
        SnapshotId = new byte[16],
        Items =
        [
            .. entries.Select((entry, index) => new RestorePlanItem(
                entry.Path, entry.Kind, ObjectId.FromBytes(Enumerable.Repeat((byte)(index + 1), 32).ToArray()),
                entry.Kind == EntryKind.File ? 5ul : 0ul)),
        ],
        Conflicts = [],
        Degradations = [],
    };
}
