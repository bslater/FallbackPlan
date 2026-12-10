using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// What a Windows volume's change journal says changed in a set's folders
/// since a place in it (ADR-0187, FR-SNP-011): the folder a file was written
/// in, a folder made, moved or deleted and the folders around it, a folder
/// whose permissions changed, and every folder holding a name of a file
/// changed through another. A folder outside the roots is never named, and a
/// root spelled in another case or by its short name is still the root. A
/// place in another journal, or one older than the journal still holds,
/// cannot be answered, and neither can a place on a path that keeps none. A
/// folder elsewhere deleted as the records are followed is no doubt
/// (Amendment 2), and nor are folders made and deleted elsewhere on the
/// volume throughout the read (Amendment 4), nor one elsewhere deleted while
/// another program holds it open; a folder whose deletion is pending is
/// going, not refused, and gone once it is deleted.
/// </summary>
/// <remarks>
/// These read the real journal of the volume the temporary folder is on, so
/// they run where Windows does. Each works in a folder of its own, so the
/// rest of the volume's traffic is only ever outside the roots.
/// <see cref="ReFSChangeJournalTests"/> asks every one of them again of a
/// ReFS volume. How an answer is made from its readings is
/// <see cref="JournalAnswerTests"/>', on every platform.
/// </remarks>
[TestClass]
public partial class WindowsChangeJournalTests : IDisposable
{
    private readonly string _root;
    private readonly string? _missing;

    public WindowsChangeJournalTests()
        : this(Path.GetTempPath(), missing: null)
    {
    }

    /// <summary>
    /// The tests in a folder of their own under <paramref name="volumeFolder"/>,
    /// or, where none is given, inconclusive for the reason
    /// <paramref name="missing"/> gives.
    /// </summary>
    protected WindowsChangeJournalTests(string? volumeFolder, string? missing)
    {
        _missing = volumeFolder is null ? missing : null;
        _root = Path.Combine(volumeFolder ?? Path.GetTempPath(), "fbp-journal", Guid.NewGuid().ToString("n"));
        if (volumeFolder is not null)
        {
            _root = Directory.CreateDirectory(_root).FullName;
        }
    }

    /// <summary>The folder the tests work in.</summary>
    protected string Root => _missing is null ? _root : throw new AssertInconclusiveException(_missing);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_NothingDone_NamesNothing()
    {
        Make("docs");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        var changed = journal.ChangedSince(since, [_root]);

        Assert.IsNotNull(changed);
        Assert.IsEmpty(changed);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFileWritten_NamesTheFolderHoldingIt_AndNoOther()
    {
        Make("docs");
        Make("photos");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        File.WriteAllText(Path.Combine(_root, "docs", "a.txt"), "new");

        AssertNamed(Changed(journal, since), named: ["docs"], notNamed: ["photos"]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFolderMade_NamesItAndTheFolderHoldingIt()
    {
        Make("docs");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        Make("docs/quarterly");

        AssertNamed(Changed(journal, since), named: ["docs", "docs/quarterly"], notNamed: []);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFolderMoved_NamesWhereItWasAndWhereItIs()
    {
        Make("docs/old");
        Make("photos");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        Directory.Move(Path.Combine(_root, "docs", "old"), Path.Combine(_root, "photos", "old"));

        AssertNamed(Changed(journal, since), named: ["docs", "photos", "photos/old"], notNamed: ["docs/old"]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFolderDeletedWithWhatItHeld_NamesTheFolderThatHeldIt()
    {
        Make("docs/gone/deeper");
        Make("photos");
        File.WriteAllText(Path.Combine(_root, "docs", "gone", "deeper", "a.txt"), "soon gone");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        Directory.Delete(Path.Combine(_root, "docs", "gone"), recursive: true);

        // The records from inside it name folders no longer there, which is
        // no doubt: the journal says they went.
        AssertNamed(Changed(journal, since), named: ["docs"], notNamed: ["photos", "docs/gone", "docs/gone/deeper"]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFoldersPermissionsChanged_NamesIt()
    {
        Make("photos");
        Make("docs");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        var photos = new DirectoryInfo(Path.Combine(_root, "photos"));
        var security = photos.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ReadData, AccessControlType.Allow));
        photos.SetAccessControl(security);

        AssertNamed(Changed(journal, since), named: ["photos"], notNamed: ["docs"]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFileChangedThroughOneOfItsNames_NamesEveryFolderHoldingOne()
    {
        Make("docs");
        Make("photos");
        Make("music");
        var original = Path.Combine(_root, "docs", "a.txt");
        File.WriteAllText(original, "one file");
        Assert.IsTrue(
            CreateHardLink(Path.Combine(_root, "photos", "a-too.txt"), original, 0),
            $"CreateHardLinkW failed with error {Marshal.GetLastPInvokeError()}");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        File.AppendAllText(original, ", two names");

        AssertNamed(Changed(journal, since), named: ["docs", "photos"], notNamed: ["music"]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFolderOutsideTheRoots_IsNotNamed()
    {
        Make("docs");
        Make("photos");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        File.WriteAllText(Path.Combine(_root, "docs", "a.txt"), "inside");
        File.WriteAllText(Path.Combine(_root, "photos", "b.txt"), "outside");

        var docs = Path.Combine(_root, "docs");
        var changed = WindowsChangeJournal.ChangedSince(since, [docs], out var doubt);
        Assert.IsNotNull(changed, $"the journal could not say: {doubt}");
        Assert.AreEqual(new ChangedFolder(docs, string.Empty), Assert.ContainsSingle(changed), "the root itself, and nothing beside it");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFolderElsewhereDeletedAsTheJournalIsRead_IsNoDoubt()
    {
        // Another program deletes a folder after its records were read and
        // before they were followed: the journal is read on, and holds the
        // deletion then.
        Make("docs");
        Make("elsewhere/passing");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        File.WriteAllText(Path.Combine(_root, "elsewhere", "passing", "a.txt"), "soon gone");
        File.WriteAllText(Path.Combine(_root, "docs", "a.txt"), "inside");

        var docs = Path.Combine(_root, "docs");
        var changed = WindowsChangeJournal.ChangedSince(
            since, [docs], out var doubt,
            afterReading: () => Directory.Delete(Path.Combine(_root, "elsewhere", "passing"), recursive: true));

        Assert.IsNotNull(changed, $"the journal could not say: {doubt}");
        Assert.AreEqual(new ChangedFolder(docs, string.Empty), Assert.ContainsSingle(changed));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_FoldersMadeAndDeletedElsewhereThroughoutTheRead_IsNoDoubt()
    {
        // Folders are made and deleted elsewhere on the volume the whole time
        // the journal is read, as the other suites do on CI: a reading names
        // a folder that is gone by the time it is found, and every reading
        // after it names more. Each answer races them, so one that settles
        // proves little: the journal is asked forty times.
        Make("docs");
        Make("churn");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);
        File.WriteAllText(Path.Combine(_root, "docs", "a.txt"), "inside");

        var docs = Path.Combine(_root, "docs");
        var churn = new Churn(Path.Combine(_root, "churn"));
        try
        {
            churn.Start();
            for (var asked = 1; asked <= 40; asked++)
            {
                var changed = WindowsChangeJournal.ChangedSince(since, [docs], out var doubt);
                if (changed is null)
                {
                    churn.Stop();
                    Assert.Fail($"asked {asked} time(s), the journal could not say: {doubt}{Explain(since, doubt, churn)}");
                }

                Assert.AreEqual(new ChangedFolder(docs, string.Empty), Assert.ContainsSingle(changed));
            }
        }
        finally
        {
            churn.Stop();
        }

        Assert.IsNull(churn.Failed, $"making and deleting folders elsewhere failed: {churn.Failed?.Message}");
        Assert.IsGreaterThan(10, churn.Deleted, "folders were made and deleted throughout");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_AFolderElsewhereDeletedWhileAnotherProgramHoldsIt_IsNoDoubt()
    {
        // Another program holds a folder elsewhere open while it is deleted,
        // and goes on holding it throughout the answer. The churn test met
        // one on ReFS that opened by its identity and had no path to read
        // (ADR-0187 Amendment 4).
        Make("docs");
        Make("elsewhere");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);
        File.WriteAllText(Path.Combine(_root, "docs", "a.txt"), "inside");
        var held = Path.Combine(_root, "elsewhere", "held");
        Directory.CreateDirectory(held);
        using var holder = CreateFile(held, ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        Assert.IsFalse(holder.IsInvalid, $"opening the folder failed with error {Marshal.GetLastPInvokeError()}");
        Directory.Delete(held);

        var docs = Path.Combine(_root, "docs");
        var changed = WindowsChangeJournal.ChangedSince(since, [docs], out var doubt);

        Assert.IsNotNull(changed, $"the journal could not say: {doubt}; the folder held: {Describe(holder)}");
        Assert.AreEqual(new ChangedFolder(docs, string.Empty), Assert.ContainsSingle(changed));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void AFolderDeletedOnceItIsOpened_IsFoundElsewhereOrGoing_NotADoubt()
    {
        // An answer opens a folder by its identity and then reads its path;
        // another program deleting it between the two left the churn test,
        // on ReFS, a folder that opened and had no path (ADR-0187 Amendment
        // 4). Here the folder is opened as the answer opens it, deleted, and
        // its path read as the answer reads it.
        var folder = Path.Combine(Root, "opened");
        Directory.CreateDirectory(folder);
        using var opened = CreateFile(folder, 0, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        Assert.IsFalse(opened.IsInvalid, $"opening the folder failed with error {Marshal.GetLastPInvokeError()}");
        Directory.Delete(folder);

        var path = WindowsChangeJournal.PathOf(opened, out var error);

        Assert.IsTrue(
            path is not null || JournalAnswer.GoneOrGoing(error),
            $"deleted once opened, it was neither found nor going: error {error}; the folder held: {Describe(opened)}");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void AFolderWhoseDeletionIsPending_IsGoing_NotRefused_AndGoneOnceItIsDeleted()
    {
        // Windows refuses to open a folder whose deletion is pending as it
        // refuses one it may not open, with access denied; taken at its word
        // that is doubt at once. The churn test met it on NTFS (ADR-0187
        // Amendment 4).
        var folder = Path.Combine(Root, "going");
        Directory.CreateDirectory(folder);
        UInt128 id;
        using (var held = CreateFile(folder, Delete | ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0))
        {
            Assert.IsFalse(held.IsInvalid, $"opening the folder failed with error {Marshal.GetLastPInvokeError()}");
            id = IdOf(held);
            var delete = (byte)1;
            Assert.IsTrue(
                SetFileInformationByHandle(held, FileDispositionInfo, ref delete, sizeof(byte)),
                $"marking the folder for deletion failed with error {Marshal.GetLastPInvokeError()}");

            Assert.AreEqual(303, WindowsChangeJournal.ErrorOpening(Root, id), "a deletion pending is going, not refused");
        }

        var gone = WindowsChangeJournal.ErrorOpening(Root, id);
        Assert.IsTrue(JournalAnswer.GoneOrGoing(gone), $"deleted, it is gone: error {gone}");
        Assert.IsFalse(Directory.Exists(folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_ARootSpelledInAnotherCase_IsStillTheRoot()
    {
        Make("Docs");
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        File.WriteAllText(Path.Combine(_root, "Docs", "a.txt"), "new");

        // Named as the folder is on the volume, which is how a walk names it.
        var root = _root.ToUpperInvariant();
        var changed = journal.ChangedSince(since, [root]);
        Assert.IsNotNull(changed);
        Assert.Contains(new ChangedFolder(root, "Docs"), changed);
        Assert.IsTrue(changed.All(folder => folder.Root == root), "every folder under the root as it was asked");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the change journal is NTFS's")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void ChangedSince_APlaceInAnotherJournal_CannotBeAnswered()
    {
        var journal = new WindowsChangeJournal();
        var since = PositionOf(journal);

        Assert.IsNull(journal.ChangedSince(since with { JournalId = since.JournalId ^ 1 }, [_root]));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "volume paths are Windows'")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void PositionOf_APathThatIsNoFolder_IsNone()
    {
        Assert.IsNull(new WindowsChangeJournal().PositionOf(Path.Combine(Root, "not-there")));
    }

    [TestMethod]
    public void Covers_APlaceTheJournalStillHolds()
    {
        var since = new JournalPosition(@"\\?\Volume{0}\", JournalId: 7, Usn: 500);

        Assert.IsTrue(JournalCoverage.Covers(since, journalId: 7, lowestValid: 100, next: 900));
        Assert.IsTrue(JournalCoverage.Covers(since, journalId: 7, lowestValid: 500, next: 500), "the oldest record and the next");
    }

    [TestMethod]
    public void Covers_NotAPlaceInAnotherJournal_OrOneTheJournalNoLongerHolds()
    {
        var since = new JournalPosition(@"\\?\Volume{0}\", JournalId: 7, Usn: 500);

        Assert.IsFalse(JournalCoverage.Covers(since, journalId: 8, lowestValid: 100, next: 900), "another journal");
        Assert.IsFalse(JournalCoverage.Covers(since, journalId: 7, lowestValid: 501, next: 900), "its records since then are gone");
        Assert.IsFalse(JournalCoverage.Covers(since, journalId: 7, lowestValid: 100, next: 499), "a place the journal has not reached");
    }

    /// <summary>
    /// A place after which nothing in the folder has changed for a moment.
    /// A handle another program still holds on what a test made, as a
    /// scanner's, closes later, and the journal records that close then.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private JournalPosition PositionOf(WindowsChangeJournal journal)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var since = journal.PositionOf(Root) ?? throw NoPlace();
            Thread.Sleep(100);
            if (journal.ChangedSince(since, [_root]) is { Count: 0 })
            {
                return since;
            }
        }

        throw new AssertFailedException($"the folder {_root} never went quiet");
    }

    /// <summary>
    /// A volume that keeps no journal is a machine this cannot be tested on.
    /// Any other reason there is no place is this reader failing.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private Exception NoPlace() => WindowsChangeJournal.WhyNoPosition(_root) is { } why
        && !why.EndsWith("error 1179", StringComparison.Ordinal)
        ? new AssertFailedException($"no place in the journal of the volume holding {_root}, {why}")
        : new AssertInconclusiveException($"the volume holding {_root} keeps no change journal");

    private static void AssertNamed(string[] changed, string[] named, string[] notNamed)
    {
        foreach (var folder in named)
        {
            Assert.Contains(folder, changed, $"{folder} is named among {string.Join(", ", changed)}");
        }

        // A folder above one named may be named too, which costs nothing:
        // a run walks every folder above one it was told of anyway.
        foreach (var folder in notNamed)
        {
            Assert.DoesNotContain(folder, changed, $"{folder} is not named among {string.Join(", ", changed)}");
        }
    }

    [SupportedOSPlatform("windows")]
    private string[] Changed(WindowsChangeJournal journal, JournalPosition since)
    {
        var changed = WindowsChangeJournal.ChangedSince(since, [_root], out var doubt);
        Assert.IsNotNull(changed, $"the journal could not say: {doubt}");
        Assert.IsTrue(changed.All(folder => folder.Root == _root), "every folder under the root it was asked of");
        return [.. changed.Select(folder => folder.Path)];
    }

    private void Make(string path) => Directory.CreateDirectory(Path.Combine(Root, path));

    /// <summary>
    /// What the journal holds of each folder a doubt left unfound: every
    /// record naming it since <paramref name="since"/>, whether its deletion
    /// is recorded within ten seconds more, and what opening it gives then,
    /// so a failure says whether the deletion came late or never came under
    /// that identity.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private string Explain(JournalPosition since, string? doubt, Churn churn)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"\nthe folders elsewhere were deleted {churn.Deleted} time(s); making them failed: {churn.Failed?.Message ?? "no"}");
        const string Unfound = "unfound after each of ";
        var at = doubt?.IndexOf(Unfound, StringComparison.Ordinal) ?? -1;
        if (doubt is null || at < 0)
        {
            return text.ToString();
        }

        var last = doubt[(doubt.IndexOf(':', at) + 1)..].Split('|')[^1];
        foreach (var hex in last.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3))
        {
            var id = UInt128.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var records = WindowsChangeJournal.RecordsNaming(since, id);
            if (records is null)
            {
                text.Append(CultureInfo.InvariantCulture, $"\n{hex}: the journal could not be read again");
                continue;
            }

            text.Append(CultureInfo.InvariantCulture, $"\n{hex}: {records.Count} record(s) name it since the place");
            var shown = records.Count <= 12 ? records : [.. records.Take(6), .. records.TakeLast(6)];
            foreach (var record in shown)
            {
                text.Append(CultureInfo.InvariantCulture, $"\n  usn {record.Usn}: {record.FileId:X} in {record.ParentId:X}, reason {record.Reason:X8}, attributes {record.Attributes:X}, '{record.Name}'");
            }

            var waited = Stopwatch.StartNew();
            var deleted = false;
            while (!deleted && waited.Elapsed < TimeSpan.FromSeconds(10))
            {
                deleted = WindowsChangeJournal.RecordsNaming(since, id)?.Any(record => record.FileId == id && record.IsDeleted) == true;
                if (!deleted)
                {
                    Thread.Sleep(100);
                }
            }

            if (deleted)
            {
                text.Append(CultureInfo.InvariantCulture, $"\n  its deletion is recorded {waited.ElapsedMilliseconds} ms after the doubt");
            }
            else
            {
                text.Append("\n  no deletion of it is recorded in the 10 s after the doubt");
            }

            text.Append(CultureInfo.InvariantCulture, $"; opening it then: error {WindowsChangeJournal.ErrorOpening(Root, id)}");
        }

        return text.ToString();
    }

    /// <summary>
    /// Another program making a folder in <paramref name="folder"/>, a folder
    /// in that and a file in it, and deleting the whole of it, again and
    /// again until stopped. It is running once <see cref="Start"/> returns.
    /// </summary>
    private sealed class Churn(string folder)
    {
        private Thread? _thread;
        private volatile bool _stop;
        private volatile Exception? _failed;
        private int _deleted;

        /// <summary>How many times it has deleted what it made.</summary>
        public int Deleted => Volatile.Read(ref _deleted);

        /// <summary>Why it stopped before it was told to, if it did.</summary>
        public Exception? Failed => _failed;

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true };
            _thread.Start();
            Assert.IsTrue(
                SpinWait.SpinUntil(() => Deleted >= 3 || _failed is not null, TimeSpan.FromSeconds(30)),
                "the folders elsewhere began to be made and deleted");
        }

        public void Stop()
        {
            _stop = true;
            _thread?.Join();
        }

        private void Run()
        {
            try
            {
                for (var made = 0; !_stop; made++)
                {
                    var passing = Path.Combine(folder, made.ToString(CultureInfo.InvariantCulture));
                    var inner = Directory.CreateDirectory(Path.Combine(passing, "inner"));
                    File.WriteAllText(Path.Combine(inner.FullName, "a.txt"), "passing");
                    Directory.Delete(passing, recursive: true);
                    Interlocked.Increment(ref _deleted);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _failed = exception;
            }
        }
    }

    private const uint Delete = 0x0001_0000;
    private const uint ReadAttributes = 0x80;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x0200_0000;
    private const int FileStandardInfo = 1;
    private const int FileDispositionInfo = 4;
    private const int FileIdInfo = 18;

    /// <summary>An entry's identity as <c>FILE_ID_INFO</c> gives it, all 128 bits of it on NTFS and ReFS alike.</summary>
    [SupportedOSPlatform("windows")]
    private static unsafe UInt128 IdOf(SafeFileHandle handle)
    {
        var information = stackalloc byte[24];
        Assert.IsTrue(
            GetFileInformationByHandleEx(handle, FileIdInfo, information, 24),
            $"reading the folder's identity failed with error {Marshal.GetLastPInvokeError()}");
        return BinaryPrimitives.ReadUInt128LittleEndian(new ReadOnlySpan<byte>(information + 8, 16));
    }

    /// <summary>
    /// What a handle to a deleted folder says of it: its path or why there is
    /// none, whether its deletion is pending, and how many names it has.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static unsafe string Describe(SafeFileHandle handle)
    {
        var path = new char[1024];
        uint length;
        fixed (char* buffer = path)
        {
            length = GetFinalPathNameByHandle(handle, buffer, (uint)path.Length, 0);
        }

        var named = length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"no path (error {Marshal.GetLastPInvokeError()}, status {RtlGetLastNtStatus():X8})")
            : $"path {new string(path, 0, (int)Math.Min(length, (uint)path.Length))}";
        var standard = stackalloc byte[24];
        var described = GetFileInformationByHandleEx(handle, FileStandardInfo, standard, 24)
            ? string.Create(CultureInfo.InvariantCulture, $"names {BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(standard + 16, 4))}, deletion pending {standard[20] != 0}")
            : string.Create(CultureInfo.InvariantCulture, $"its standard information unread (error {Marshal.GetLastPInvokeError()})");
        return $"{named}; {described}";
    }

    [LibraryImport("kernel32", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);

    [LibraryImport("ntdll")]
    [SupportedOSPlatform("windows")]
    private static partial int RtlGetLastNtStatus();

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [SupportedOSPlatform("windows")]
    private static partial SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [SupportedOSPlatform("windows")]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte information, uint length);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [SupportedOSPlatform("windows")]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, byte* information, uint length);

    [LibraryImport("kernel32", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [SupportedOSPlatform("windows")]
    private static partial bool CreateHardLink(string fileName, string existingFileName, nint securityAttributes);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing && Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
