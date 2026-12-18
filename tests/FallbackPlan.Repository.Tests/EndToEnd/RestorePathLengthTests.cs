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
/// plan's conflict, and is not named twice. Where something already stands
/// where an item lands, the path the policy then makes is judged too: the
/// run's displaced store under the output when it is moved aside, and the
/// dated name beside it when the copy is kept beside it (ADR-0170 Amendment
/// 11), or, where that is taken, the next the run would give it (ADR-0170
/// Amendment 12).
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

        var conflicts = RestorePathLengths.TooLong([new RestoreSlice(plan, output)], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.Preserve, Target(limit));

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
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.Preserve, Target(limit)));

        Assert.AreEqual(past, conflict.Path);
        Assert.AreEqual(
            $"Where it lands the restore writes it under a path of {OutputBytes + 1 + 41} bytes, past the {limit} bytes "
            + "this platform opens in one path.",
            conflict.Reason);
    }

    [TestMethod]
    public void AFileWhoseSpoolIsLongerThanItsName_IsJudgedByItsSpool_AndAFolderOrLinkByItsOwnPath()
    {
        var limit = (uint)(OutputBytes + 1 + 20);
        var plan = Plan(("b.txt", EntryKind.File), ("folder", EntryKind.DirectoryPlaceholder), ("link", EntryKind.Symlink));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.Preserve, Target(limit)));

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
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.Quarantine, ExistingDestinationPolicy.Preserve, Target(limit)));
        Assert.AreEqual(past, conflict.Path);
        Assert.Contains($"{OutputBytes + quarantine + 1 + 41} bytes", conflict.Reason, StringComparison.Ordinal);

        // The same limit in place leaves room for both.
        Assert.IsEmpty(RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.Preserve, Target(limit)));
    }

    [TestMethod]
    public void Resumed_TheFolderOfTheRunItContinuesIsCounted()
    {
        var resumed = Path.Combine(Output, RestoreExecutionOptions.DefaultQuarantineDirectory, "an-earlier-run-with-a-longer-name");
        var limit = (uint)(Bytes(resumed) + 1 + 40);
        var plan = Plan((new string('f', 40), EntryKind.File), (new string('p', 41), EntryKind.File));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output, resumed)], RestoreDestinationMode.Quarantine, ExistingDestinationPolicy.Preserve, Target(limit)));

        Assert.AreEqual(new string('p', 41), conflict.Path);
    }

    [TestMethod]
    public void AnItemThePlanAlreadyNamesForItsOwnPath_IsNotNamedTwice_AndASlicesLabelIsPartOfItsPath()
    {
        var limit = (uint)(OutputBytes + 1 + 40);
        var ownPathPast = new string('o', (int)limit + 1);
        var plan = Plan((ownPathPast, EntryKind.File), (new string('p', 41), EntryKind.File));

        var conflict = Assert.ContainsSingle(
            RestorePathLengths.TooLong([new RestoreSlice(plan, Output, LabelPrefix: "home/")], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.Preserve, Target(limit)));

        Assert.AreEqual("home/" + new string('p', 41), conflict.Path);
    }

    [TestMethod]
    public void InPlace_AFileAlreadyWhereOneLands_IsJudgedWhereThePolicyPutsIt_AsideUnderPreserve_BesideUnderRename()
    {
        // Forty bytes of name, and a file already where it lands. Moved
        // aside, that file goes under the run's own folder of the displaced
        // store, thirty-two bytes deeper; kept beside it, the copy's name is
        // twenty-two bytes longer. The item beside it has nothing in its way.
        var name = new string('f', 40);
        Directory.CreateDirectory(Output);
        File.WriteAllBytes(Path.Combine(Output, name), [1]);
        var plan = Plan((name, EntryKind.File), (new string('g', 40), EntryKind.File));
        var aside = OutputBytes + 1 + Bytes(RestoreExecutionOptions.DefaultDisplacedDirectory) + 1
            + RestoreExecutionOptions.RunIdLength + 1 + 40;
        var beside = OutputBytes + 1 + 40 + Bytes(" (restored 0000-00-00)");

        var preserved = Assert.ContainsSingle(TooLong(plan, ExistingDestinationPolicy.Preserve, aside - 1));
        Assert.AreEqual(name, preserved.Path);
        Assert.AreEqual(
            $"The file already where it lands would be moved aside under a path of {aside} bytes, past the {aside - 1} "
            + "bytes this platform opens in one path.",
            preserved.Reason);
        Assert.IsEmpty(TooLong(plan, ExistingDestinationPolicy.Preserve, aside), "at the limit it fits");

        var renamed = Assert.ContainsSingle(TooLong(plan, ExistingDestinationPolicy.WriteBeside, beside - 1));
        Assert.AreEqual(name, renamed.Path);
        Assert.AreEqual(
            $"Kept beside what already stands where it lands, it would be written under a path of {beside} bytes, past "
            + $"the {beside - 1} bytes this platform opens in one path.",
            renamed.Reason);
        Assert.IsEmpty(TooLong(plan, ExistingDestinationPolicy.WriteBeside, beside));

        // Overwritten or failed, it is written nowhere else.
        Assert.IsEmpty(TooLong(plan, ExistingDestinationPolicy.Replace, OutputBytes + 1 + 40));
        Assert.IsEmpty(TooLong(plan, ExistingDestinationPolicy.Fail, OutputBytes + 1 + 40));

        // Past the limit where it lands, each is named for that, once.
        var landing = TooLong(plan, ExistingDestinationPolicy.Preserve, OutputBytes + 1 + 39);
        Assert.HasCount(2, landing);
        Assert.IsTrue(landing.All(conflict => conflict.Reason.StartsWith("Where it lands", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ACopyKeptBeside_IsJudgedByTheNameTheRunWouldGiveIt_ItsStemCutToTheTargetsLongestName()
    {
        // " (restored 0000-00-00).txt" is twenty-six bytes; a target whose
        // longest name is fifty keeps twenty-four bytes of the forty-byte stem.
        var name = new string('f', 40) + ".txt";
        Directory.CreateDirectory(Output);
        File.WriteAllBytes(Path.Combine(Output, name), [1]);
        var plan = Plan((name, EntryKind.File));
        var beside = OutputBytes + 1 + 50;
        RestoreTargetProfile Fifty(int limit) => Target((uint)limit) with { MaxNameBytes = 50 };

        Assert.IsEmpty(RestorePathLengths.TooLong(
            [new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.WriteBeside, Fifty(beside)));
        var conflict = Assert.ContainsSingle(RestorePathLengths.TooLong(
            [new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.WriteBeside, Fifty(beside - 1)));
        Assert.Contains($"{beside} bytes", conflict.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ACopyKeptBeside_WhereItsDatedNameIsTaken_IsJudgedByTheNameTheRunWouldTakeInstead()
    {
        // The dated name is taken, so the run gives the copy "-2", two bytes
        // longer. Taken on both sides of midnight, so the plan's day is one.
        var name = new string('f', 40);
        Directory.CreateDirectory(Output);
        File.WriteAllBytes(Path.Combine(Output, name), [1]);
        foreach (var day in new[] { DateTime.UtcNow, DateTime.UtcNow.AddDays(1) })
        {
            var date = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllBytes(Path.Combine(Output, $"{name} (restored {date})"), [2]);
        }

        var plan = Plan((name, EntryKind.File));
        var second = OutputBytes + 1 + 40 + Bytes(" (restored 0000-00-00-2)");

        var conflict = Assert.ContainsSingle(TooLong(plan, ExistingDestinationPolicy.WriteBeside, second - 1));
        Assert.Contains($"{second} bytes", conflict.Reason, StringComparison.Ordinal);
        Assert.IsEmpty(TooLong(plan, ExistingDestinationPolicy.WriteBeside, second), "at the limit the name it takes fits");
    }

    [TestMethod]
    public void ALinkWhereAFolderAlreadyStands_IsJudgedWhereThatFolderIsMovedAside_AFileThereIsNot()
    {
        var name = new string('l', 40);
        Directory.CreateDirectory(Path.Combine(Output, name));
        var plan = Plan((name, EntryKind.Symlink));
        var aside = OutputBytes + 1 + Bytes(RestoreExecutionOptions.DefaultDisplacedDirectory) + 1
            + RestoreExecutionOptions.RunIdLength + 1 + 40;

        var conflict = Assert.ContainsSingle(TooLong(plan, ExistingDestinationPolicy.Preserve, aside - 1));
        Assert.Contains("moved aside", conflict.Reason, StringComparison.Ordinal);

        // A file meets only a file in its way: a folder there is not moved aside for it.
        Assert.IsEmpty(TooLong(Plan((name, EntryKind.File)), ExistingDestinationPolicy.Preserve, aside - 1));
    }

    [TestMethod]
    public void Resumed_WhatStandsWhereTheRunItContinuesLanded_IsJudged_NotWhatStandsInTheOutput()
    {
        // The run it continues landed in its own folder under the output, so
        // what is in the way is there. The displaced store is the output's.
        var name = new string('f', 40);
        var resumed = Path.Combine(Output, RestoreExecutionOptions.DefaultQuarantineDirectory, "r");
        Directory.CreateDirectory(resumed);
        File.WriteAllBytes(Path.Combine(Output, name), [1]);
        var plan = Plan((name, EntryKind.File));
        var aside = OutputBytes + 1 + Bytes(RestoreExecutionOptions.DefaultDisplacedDirectory) + 1
            + RestoreExecutionOptions.RunIdLength + 1 + 40;
        IReadOnlyList<RestoreConflict> Judged() => RestorePathLengths.TooLong(
            [new RestoreSlice(plan, Output, resumed)], RestoreDestinationMode.Quarantine, ExistingDestinationPolicy.Preserve,
            Target((uint)(aside - 1)));

        Assert.IsEmpty(Judged(), "nothing stands where the resumed run landed");

        File.WriteAllBytes(Path.Combine(resumed, name), [1]);
        var conflict = Assert.ContainsSingle(Judged());
        Assert.Contains($"{aside} bytes", conflict.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void WithNoLimit_NothingIsJudged()
    {
        var plan = Plan((new string('p', 4_000), EntryKind.File));

        Assert.IsEmpty(RestorePathLengths.TooLong([new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, ExistingDestinationPolicy.Preserve, Target(null)));
    }

    [TestMethod]
    public void ARunsId_IsAsLongAsTheJudgementCountsIt()
    {
        Assert.HasCount(RestoreExecutionOptions.RunIdLength, RestoreExecutionOptions.NewRunId());
        Assert.AreNotEqual(RestoreExecutionOptions.NewRunId(), RestoreExecutionOptions.NewRunId());
    }

    private static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    /// <summary>The local platform's target, judged against <paramref name="limit"/>.</summary>
    private static RestoreTargetProfile Target(uint? limit) =>
        RestoreTargetProfile.ForLocalPlatform() with { MaxPathBytes = limit };

    /// <summary>The plan judged in place under <paramref name="existing"/> against <paramref name="limit"/>.</summary>
    private IReadOnlyList<RestoreConflict> TooLong(RestorePlan plan, ExistingDestinationPolicy existing, int limit) =>
        RestorePathLengths.TooLong(
            [new RestoreSlice(plan, Output)], RestoreDestinationMode.InPlace, existing, Target((uint)limit));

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
