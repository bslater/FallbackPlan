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
/// at a path of that many bytes opens there, and one a byte longer does not.
/// Windows opens a path far longer than any other platform here, and a plan
/// there is not judged by one.
/// </remarks>
[TestClass]
public sealed class RestorePathLengthTests : IDisposable
{
    /// <summary>The spool a file is first written under: <c>.fbp-restore-</c>, sixteen hex digits and <c>.tmp</c>.</summary>
    private const int SpoolNameBytes = 33;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-path-length", Guid.NewGuid().ToString("n"))).FullName;

    private string Output => Path.Combine(_root, "out");

    private int OutputBytes => Bytes(Output);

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

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "Linux and macOS each state the longest path they open")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void TheLimitThisPlatformStates_IsTheLongestPathItOpens()
    {
        var limit = RestoreTargetProfile.ForLocalPlatform().MaxPathBytes;
        Assert.IsNotNull(limit);
        Assert.AreEqual(RestorePathLengths.OfThisPlatform, limit);

        var longest = PathOfBytes((int)limit.Value);
        File.WriteAllBytes(longest, [1]);
        Assert.AreEqual(1L, new FileInfo(longest).Length);

        var past = PathOfBytes((int)limit.Value + 1);
        Assert.ThrowsExactly<PathTooLongException>(() => File.WriteAllBytes(past, [1]));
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
    /// A path of exactly <paramref name="bytes"/> bytes under the test's own
    /// folder, its folders made and the file not, so a write there fails for
    /// its length alone.
    /// </summary>
    private string PathOfBytes(int bytes)
    {
        var path = _root;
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
