using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// How an answer is made from a Windows change journal's readings
/// (ADR-0187 and its Amendment 4, FR-SNP-011). The folders the first reading
/// names are found by their identities and named under the roots they are
/// in; a file changed in one of them names every folder holding one of its
/// names, and a file elsewhere is never opened. A folder that cannot be
/// found because it is gone or going, or because opening it was refused,
/// which is how Windows answers opening one being deleted, is not yet doubt:
/// the journal is read
/// on from where the last reading ended, up to nine readings in all with a
/// pause before each after the first, growing by fifty milliseconds and
/// under two seconds all told, and a folder whose deletion one of
/// them holds is passed over, as is one whose name a reading says was
/// removed, which is how ReFS records a folder deleted while a handle holds
/// it; one whose name was removed that still opens is found as any other.
/// A later reading names nothing: what it alone
/// holds is the next backup's to hear, which asks from a place taken before
/// this one's first reading. A folder still unfound after the ninth
/// reading is doubt, naming what each reading left unfound; so is any other
/// failure to find one, at once, a later reading that cannot be read, and a
/// reading naming more entries than a walk would cost.
/// </summary>
/// <remarks>
/// The volume here is scripted, so this runs on every platform: the answer
/// decides from records and from what each identity opened to, never from
/// the machine. The Windows journal itself is held by
/// <see cref="WindowsChangeJournalTests"/>.
/// </remarks>
[TestClass]
public sealed class JournalAnswerTests
{
    private const string Root = @"C:\Data";
    private const long Since = 100;

    private const ulong RootFolder = 0x5;
    private const ulong Docs = 0x10;
    private const ulong Photos = 0x11;
    private const ulong Elsewhere = 0x20;
    private const ulong Passing = 0x21;
    private const ulong AlsoPassing = 0x22;
    private const ulong Later = 0x40;
    private const ulong LaterInside = 0x41;

    private const uint DirectoryAttribute = 0x10;
    private const uint FileAttribute = 0x20;
    private const uint DataExtend = 0x2;
    private const uint FileCreate = 0x100;
    private const uint FileDelete = 0x200;
    private const uint HardLinkChange = 0x1_0000;
    private const uint Close = 0x8000_0000;

    [TestMethod]
    public void AFolderTheRecordsName_IsNamedUnderTheRootItIsIn_HoweverItsCaseIsSpelled()
    {
        var volume = new ScriptedVolume(Reading(500, Written(0x100, RootFolder), Written(0x101, Docs), Written(0x102, Photos)));
        volume.Paths[RootFolder] = @"C:\Data\";
        volume.Paths[Docs] = @"C:\Data\Docs";
        volume.Paths[Photos] = @"C:\DATA\Photos\2024";

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.HasCount(3, named);
        Assert.Contains(new ChangedFolder(Root, string.Empty), named, "the root itself");
        Assert.Contains(new ChangedFolder(Root, "Docs"), named, "below it, as the volume spells it");
        Assert.Contains(new ChangedFolder(Root, "Photos/2024"), named, "the root spelled in another case is still the root");
    }

    [TestMethod]
    public void AFolderOutsideEveryRoot_IsNotNamed_NorOneWhoseNameOnlyBeginsLikeARoots()
    {
        var volume = new ScriptedVolume(Reading(500, Written(0x100, Docs), Written(0x101, Elsewhere), Written(0x102, Photos)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Paths[Elsewhere] = @"C:\Elsewhere";
        volume.Paths[Photos] = @"C:\Data2\photos";

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
    }

    [TestMethod]
    public void AFolderGoneAsItIsFound_WhoseDeletionALaterReadingHolds_IsPassedOver()
    {
        // Another program deletes the folder after the records naming it are
        // read and before it is found: the reading after holds its deletion.
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs), Written(0x101, Passing)),
            Reading(560, Deleted(0x101, Passing), Deleted(Passing, Elsewhere)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Errors[Passing] = 87;

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        CollectionAssert.AreEqual(new long[] { Since, 500 }, volume.ReadFrom, "read on from where the first reading ended");
        CollectionAssert.AreEqual(new[] { TimeSpan.FromMilliseconds(50) }, volume.Pauses);
    }

    [TestMethod]
    public void AFolderGoneAsItIsFound_WhoseNameTheFirstReadingSaysWasRemoved_IsPassedOver_WithoutReadingOn()
    {
        // ReFS recorded a folder deleted while another handle held it open as
        // the removal of its one name, and no deletion of it in the ten
        // seconds after: CI's churn test showed it twice.
        var volume = new ScriptedVolume(Reading(
            500,
            Written(0x100, Docs),
            Made(Passing, Elsewhere),
            Written(0x101, Passing),
            Deleted(0x101, Passing),
            Unnamed(Passing, Elsewhere)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Paths[Elsewhere] = @"C:\Elsewhere";
        volume.Errors[Passing] = 87;

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        Assert.ContainsSingle(volume.ReadFrom, "nothing left to wait for");
        Assert.IsEmpty(volume.Pauses);
    }

    [TestMethod]
    public void AFolderGoneAsItIsFound_WhoseNameALaterReadingSaysWasRemoved_IsPassedOver()
    {
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs), Written(0x101, Passing)),
            Reading(560, Unnamed(Passing, Elsewhere)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Errors[Passing] = 87;

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        CollectionAssert.AreEqual(new long[] { Since, 500 }, volume.ReadFrom);
    }

    [TestMethod]
    public void AFolderWhoseNameWasRemoved_ThatStillOpens_IsFoundAsAnyOther()
    {
        // The removal of a name is taken for a deletion only of a folder that
        // will not open: one that does is found, and named where it is.
        var volume = new ScriptedVolume(Reading(500, Unnamed(Passing, Docs)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Paths[Passing] = @"C:\Data\docs\passing";

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.HasCount(2, named);
        Assert.Contains(new ChangedFolder(Root, "docs/passing"), named);
        Assert.Contains((UInt128)Passing, volume.Looked);
    }

    [TestMethod]
    public void ALaterReading_NamesNothing_ItOnlySaysWhichFolderUnfoundWasDeleted()
    {
        // Elsewhere on the volume folders are made and deleted throughout the
        // read. The reading after the first holds the deletion it waits for,
        // and folders made since, one of them gone already and one under the
        // root: none is looked for, since the next backup hears them all.
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs), Written(0x101, Passing)),
            Reading(
                560,
                Deleted(Passing, Elsewhere),
                Made(Later, Elsewhere),
                Written(0x102, AlsoPassing),
                Made(LaterInside, Docs)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Paths[Elsewhere] = @"C:\Elsewhere";
        volume.Paths[LaterInside] = @"C:\Data\docs\later";
        volume.Errors[Passing] = 87;
        volume.Errors[Later] = 87;
        volume.Errors[AlsoPassing] = 87;

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        CollectionAssert.AreEquivalent(new UInt128[] { Docs, Passing }, volume.Looked, "only the first reading's folders are looked for");
        Assert.HasCount(2, volume.ReadFrom);
    }

    [TestMethod]
    public void AFolderWhoseDeletionIsRecordedOnlyAfterTheFourthReading_IsPassedOver()
    {
        // Another program holds the folder from its deletion for longer than
        // a third of a second, as CI's churn test met: its deletion is only
        // recorded once the last handle closes.
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs), Written(0x101, Passing)),
            Reading(560),
            Reading(610),
            Reading(700),
            Reading(760),
            Reading(820, Deleted(0x101, Passing), Deleted(Passing, Elsewhere)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Errors[Passing] = 303;

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        CollectionAssert.AreEqual(new long[] { Since, 500, 560, 610, 700, 760 }, volume.ReadFrom, "read on until a reading holds its deletion");
    }

    [TestMethod]
    public void AFolderStillUnfoundAfterTheNinthReading_IsDoubt_NamingWhatEachReadingLeftUnfound()
    {
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs), Written(0x101, Passing), Made(AlsoPassing, Elsewhere)),
            Reading(560, Deleted(AlsoPassing, Elsewhere)),
            Reading(610),
            Reading(700));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Paths[Elsewhere] = @"C:\Elsewhere";
        volume.Errors[Passing] = 87;
        volume.Errors[AlsoPassing] = 2;

        var named = Answer(volume, out var doubt);

        Assert.IsNull(named);
        Assert.AreEqual(
            "finding folder 21: error 87, and no reading held its deletion; unfound after each of 9 readings: 21 22 | 21 | 21 | 21 | 21 | 21 | 21 | 21 | 21",
            doubt);
        CollectionAssert.AreEqual(new long[] { Since, 500, 560, 610, 700, 700, 700, 700, 700 }, volume.ReadFrom, "each reading from where the one before it ended");
        CollectionAssert.AreEqual(
            Enumerable.Range(1, 8).Select(step => TimeSpan.FromMilliseconds(50 * step)).ToArray(),
            volume.Pauses,
            "growing by fifty milliseconds, under two seconds all told");
        Assert.IsLessThan(TimeSpan.FromSeconds(2), volume.Pauses.Aggregate(TimeSpan.Zero, (all, pause) => all + pause));
    }

    [TestMethod]
    public void AFolderThatCannotBeFoundAndIsNotGone_IsDoubtAtOnce()
    {
        var volume = new ScriptedVolume(Reading(500, Written(0x100, Docs), Written(0x101, Passing)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Errors[Passing] = 21;

        var named = Answer(volume, out var doubt);

        Assert.IsNull(named);
        Assert.AreEqual("finding folder 21: error 21", doubt);
        Assert.ContainsSingle(volume.ReadFrom, "not read again");
        Assert.IsEmpty(volume.Pauses);
    }

    [TestMethod]
    public void AFolderRefusedAsItIsFound_WhoseDeletionALaterReadingHolds_IsPassedOver()
    {
        // Opening a folder being deleted is refused as opening one the account
        // may not open is, and the status that tells them apart is not always
        // there to read: CI's churn test met one.
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs), Written(0x101, Passing)),
            Reading(560, Deleted(0x101, Passing), Deleted(Passing, Elsewhere)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Errors[Passing] = 5;

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        CollectionAssert.AreEqual(new long[] { Since, 500 }, volume.ReadFrom, "read on from where the first reading ended");
    }

    [TestMethod]
    public void AFolderRefusedAsItIsFound_ThatNoReadingSaysWasDeleted_IsDoubt_NamingTheRefusal()
    {
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs), Written(0x101, Passing)),
            Reading(560),
            Reading(610),
            Reading(700));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Errors[Passing] = 5;

        var named = Answer(volume, out var doubt);

        Assert.IsNull(named);
        Assert.AreEqual(
            "finding folder 21: error 5, and no reading held its deletion; unfound after each of 9 readings: 21 | 21 | 21 | 21 | 21 | 21 | 21 | 21 | 21",
            doubt);
    }

    [TestMethod]
    public void AFolderIsGoneOrGoing_WhereItIsNotFound_HasNoSuchPath_IsNoLongerHeld_OrIsDeletePending()
    {
        Assert.IsTrue(JournalAnswer.GoneOrGoing(2), "not found");
        Assert.IsTrue(JournalAnswer.GoneOrGoing(3), "no such path");
        Assert.IsTrue(JournalAnswer.GoneOrGoing(87), "the volume no longer holds the identity");
        Assert.IsTrue(JournalAnswer.GoneOrGoing(303), "a delete is pending");
        Assert.IsFalse(JournalAnswer.GoneOrGoing(5), "access denied");
        Assert.IsFalse(JournalAnswer.GoneOrGoing(0), "the path could not be read");
    }

    [TestMethod]
    public void AnEntryTheFirstReadingSaysWasDeleted_IsNotLookedFor()
    {
        var volume = new ScriptedVolume(Reading(
            500,
            Made(Passing, Docs),
            Written(0x101, Docs),
            Deleted(0x101, Docs),
            Deleted(Passing, Docs)));
        volume.Paths[Docs] = @"C:\Data\docs";

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        Assert.AreEqual((UInt128)Docs, Assert.ContainsSingle(volume.Looked), "not the folder deleted");
        Assert.IsEmpty(volume.LinksAsked, "not the file deleted, though it was changed in the set");
    }

    [TestMethod]
    public void AFileChangedInTheSet_NamesEveryFolderHoldingOneOfItsNames_AndAFileElsewhereIsNotOpened()
    {
        var volume = new ScriptedVolume(Reading(500, Written(0x100, Docs), Written(0x200, Elsewhere)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Paths[Photos] = @"C:\Data\photos";
        volume.Paths[Elsewhere] = @"C:\Elsewhere";
        volume.Links[0x100] = [Docs, Photos];
        volume.Links[0x200] = [Elsewhere, Photos];

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.HasCount(2, named);
        Assert.Contains(new ChangedFolder(Root, "docs"), named);
        Assert.Contains(new ChangedFolder(Root, "photos"), named, "it holds another name of the file changed in docs");
        Assert.AreEqual((UInt128)0x100, Assert.ContainsSingle(volume.LinksAsked));
    }

    [TestMethod]
    public void AFolderHoldingAFilesOtherName_GoneAsItIsFound_IsWaitedForAsAnyOther()
    {
        var volume = new ScriptedVolume(
            Reading(500, Written(0x100, Docs)),
            Reading(560, Deleted(Passing, Elsewhere)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Links[0x100] = [Docs, Passing];
        volume.Errors[Passing] = 87;

        var named = Answer(volume, out var doubt);

        Assert.IsNotNull(named, doubt);
        Assert.AreEqual(new ChangedFolder(Root, "docs"), Assert.ContainsSingle(named));
        Assert.HasCount(2, volume.ReadFrom);
    }

    [TestMethod]
    public void AFilesNamesThatCannotBeTold_AreDoubt()
    {
        var volume = new ScriptedVolume(Reading(500, Written(0x100, Docs)));
        volume.Paths[Docs] = @"C:\Data\docs";
        volume.Untellable.Add(0x100);

        var named = Answer(volume, out var doubt);

        Assert.IsNull(named);
        Assert.AreEqual("no names for 100", doubt);
    }

    [TestMethod]
    public void AReadingThatCannotBeRead_IsDoubt_TheFirstOrALaterOne()
    {
        var first = new ScriptedVolume([null]);
        Assert.IsNull(Answer(first, out var doubt));
        Assert.AreEqual("reading the journal: error 38", doubt);

        var later = new ScriptedVolume(Reading(500, Written(0x100, Docs), Written(0x101, Passing)), null);
        later.Paths[Docs] = @"C:\Data\docs";
        later.Errors[Passing] = 87;
        Assert.IsNull(Answer(later, out doubt));
        Assert.AreEqual("reading the journal: error 38", doubt);
    }

    [TestMethod]
    public void AReadingNamingMoreEntriesThanAWalkWouldCost_IsDoubt()
    {
        // Files changed in a folder outside the roots, so none is opened.
        var atTheBound = new ScriptedVolume(Reading(500, Files(JournalAnswer.MostEntriesNamed - 1)));
        atTheBound.Paths[Elsewhere] = @"C:\Elsewhere";
        Assert.IsNotNull(Answer(atTheBound, out var doubt), doubt);

        var past = new ScriptedVolume(Reading(500, Files(JournalAnswer.MostEntriesNamed)));
        past.Paths[Elsewhere] = @"C:\Elsewhere";
        Assert.IsNull(Answer(past, out doubt));
        Assert.AreEqual("it names more entries than a walk would cost", doubt);
        Assert.IsEmpty(past.Looked, "nothing is looked for");

        static UsnRecord[] Files(int count) =>
            [.. Enumerable.Range(0, count).Select(file => Written(0x1_0000 + (ulong)file, Elsewhere))];
    }

    private static IReadOnlyList<ChangedFolder>? Answer(ScriptedVolume volume, out string? doubt) =>
        JournalAnswer.Find(Since, [(Root, Root)], volume, out doubt);

    private static JournalReading Reading(long end, params UsnRecord[] records)
    {
        var changes = new JournalChanges();
        foreach (var record in records)
        {
            changes.Add(record);
        }

        return new JournalReading(changes, end);
    }

    private static UsnRecord Written(ulong file, ulong folder) => new(0, file, folder, DataExtend, FileAttribute, "a.txt");

    private static UsnRecord Made(ulong folder, ulong parent) => new(0, folder, parent, FileCreate, DirectoryAttribute, "made");

    private static UsnRecord Deleted(ulong entry, ulong parent) => new(0, entry, parent, FileDelete, 0, "gone");

    private static UsnRecord Unnamed(ulong folder, ulong parent) => new(0, folder, parent, Close | HardLinkChange, DirectoryAttribute, "inner");

    /// <summary>
    /// A volume that answers as the test says: a folder's path where it is
    /// given one and its error where it is not, a file's names where they are
    /// given, one name where they are not, and none that can be told where it
    /// says so, and the readings given, in order, then readings of nothing
    /// more. It remembers what it was asked.
    /// </summary>
    private sealed class ScriptedVolume(params JournalReading?[] readings) : IJournalVolume
    {
        private readonly Queue<JournalReading?> _readings = new(readings);

        public Dictionary<UInt128, string> Paths { get; } = [];

        public Dictionary<UInt128, int> Errors { get; } = [];

        public Dictionary<UInt128, UInt128[]> Links { get; } = [];

        public HashSet<UInt128> Untellable { get; } = [];

        public List<UInt128> Looked { get; } = [];

        public List<UInt128> LinksAsked { get; } = [];

        public List<long> ReadFrom { get; } = [];

        public List<TimeSpan> Pauses { get; } = [];

        public string? FolderPath(UInt128 id, out int error)
        {
            Looked.Add(id);
            if (Paths.TryGetValue(id, out var path))
            {
                error = 0;
                return path;
            }

            error = Errors.TryGetValue(id, out var given) ? given : throw new AssertFailedException($"folder {id:X} was not to be looked for");
            return null;
        }

        public IReadOnlyList<UInt128>? LinkParents(UInt128 file, out string? doubt)
        {
            LinksAsked.Add(file);
            doubt = Untellable.Contains(file) ? $"no names for {file:X}" : null;
            return doubt is not null ? null : Links.TryGetValue(file, out var parents) ? parents : [];
        }

        public JournalReading? Read(long from, out string? doubt)
        {
            ReadFrom.Add(from);
            var reading = _readings.Count > 0 ? _readings.Dequeue() : new JournalReading(new JournalChanges(), from);
            doubt = reading is null ? "reading the journal: error 38" : null;
            return reading;
        }

        public void Pause(TimeSpan pause) => Pauses.Add(pause);
    }
}
