using System.CommandLine;
using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Filesystem;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// How the service tells a backup what changed since the set's last one,
/// from the change journal (ADR-0188, FR-SNP-012). A backup keeps where the
/// journal stood before it walked, taken before it asked the journal what
/// changed (ADR-0187 Amendment 4); the next asks the journal from there, and
/// walks only what it names. It walks in full where it has nothing to ask
/// from, where the journal cannot say, where the set's folders changed, where
/// a full walk was asked for, and when the set's full walk falls due whatever
/// the journal says: a week after the last, or on the schedule the set names
/// for it (ADR-0189 and its Amendment 5), and due wherever it cannot be told.
/// Which backup that is, whatever started it, is held here; that a scheduled
/// set's full walk starts one of its own is <c>ScheduledFullWalkTests</c>'
/// (Amendment 6). A backup that kept no place, or whose kept place is damaged
/// or names an earlier backup than the set's last, leaves the next nothing to
/// ask from. The status says when the set was last walked in full, and when
/// its next full walk falls due (ADR-0189 Amendment 2).
/// </summary>
/// <remarks>
/// The journal here is scripted, so this runs on every platform: what the
/// service does with an answer is the same whichever journal gives it. The
/// Windows journal itself is held by <c>WindowsChangeJournalTests</c>.
/// </remarks>
[TestClass]
public sealed class ChangeJournalRunTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly ScriptedJournal _journal = new();

    private CancellationToken Timeout => _timeout.Token;

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task AFirstBackup_WalksInFull_AndAsksNothing()
    {
        WriteTree();
        await using var runtime = await StartAsync();

        var first = await BackUpAsync(runtime, DateTimeOffset.Now);

        Assert.IsEmpty(_journal.Asked);
        Assert.AreEqual("2 file(s), 0 unchanged", first.Detail);
    }

    [TestMethod]
    public async Task ABackupAfterAnother_AsksFromWhereThatOneStarted_AndWalksOnlyWhatChanged()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        var kept = _journal.Given.Single();

        _harness.WriteSourceFile("docs/a.txt", "alpha, changed");
        _journal.Answer = _ => [new ChangedFolder(_harness.SourceRoot, "docs")];
        var second = await BackUpAsync(runtime, start.AddHours(1));

        Assert.AreEqual(kept, Assert.ContainsSingle(_journal.Asked), "from where the first backup stood before it walked");
        Assert.AreEqual("1 file(s), 0 unchanged, 1 folder(s) not walked", second.Detail);
    }

    [TestMethod]
    public async Task ABackup_TakesThePlaceItKeeps_BeforeItAsksTheJournalWhatChanged()
    {
        // An answer holds the records up to where the journal was first read
        // for it, and takes from a later reading only which folders were
        // deleted (ADR-0187 Amendment 4). What it leaves is the next backup's
        // to hear because that backup asks from a place taken before this
        // one asked.
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        await BackUpAsync(runtime, start.AddHours(1));
        await BackUpAsync(runtime, start.AddHours(2));

        Assert.HasCount(3, _journal.Given);
        var (first, second, third) = (_journal.Given[0], _journal.Given[1], _journal.Given[2]);
        CollectionAssert.AreEqual(
            new[] { ("gave", first), ("gave", second), ("asked", first), ("gave", third), ("asked", second) },
            _journal.Calls);
    }

    [TestMethod]
    public async Task AChangeTheJournalDoesNotName_WaitsForAFullWalk()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        // Told nothing changed, the run takes photos as it was: that is the
        // trust a journal is given, and why a full walk stays on schedule.
        _harness.WriteSourceFile("photos/b.jpg", "bravo, changed where the journal says nothing");
        var told = await BackUpAsync(runtime, start.AddHours(1));
        Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", told.Detail);

        // A week after the last full walk, not after the last backup: a set
        // backed up hourly is still walked in full weekly.
        var walked = await BackUpAsync(runtime, start.AddDays(7).AddMinutes(30));
        Assert.AreEqual("2 file(s), 1 unchanged", walked.Detail, "the full walk finds it");
    }

    [TestMethod]
    public async Task AJournalThatCannotSay_WalksInFull()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        _harness.WriteSourceFile("docs/a.txt", "alpha, changed");
        _journal.Answer = _ => null;
        var second = await BackUpAsync(runtime, start.AddHours(1));

        Assert.HasCount(1, _journal.Asked);
        Assert.AreEqual("2 file(s), 1 unchanged", second.Detail);
    }

    [TestMethod]
    public async Task AWeekAfterTheLastFullWalk_WalksInFull_AndAsksAgainAfter()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        var due = await BackUpAsync(runtime, start.AddDays(7));
        Assert.IsEmpty(_journal.Asked, "a full walk is due, whatever the journal would say");
        Assert.AreEqual("2 file(s), 2 unchanged", due.Detail);

        var after = await BackUpAsync(runtime, start.AddDays(7).AddHours(1));
        Assert.AreEqual(_journal.Given[1], Assert.ContainsSingle(_journal.Asked), "from where the full walk stood");
        Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", after.Detail);
    }

    [TestMethod]
    public async Task ASetBackedUpDaily_AsksTheJournal_UntilAWeekAfterItsLastFullWalk()
    {
        // The day was the default until ADR-0189 Amendment 5, and it made
        // every backup of a set backed up daily, or less often, a full walk.
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        for (var day = 1; day < 7; day++)
        {
            var told = await BackUpAsync(runtime, start.AddDays(day));
            Assert.HasCount(day, _journal.Asked, $"day {day} asks the journal");
            Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", told.Detail, $"day {day}");
        }

        var walked = await BackUpAsync(runtime, start.AddDays(7));
        Assert.HasCount(6, _journal.Asked, "the seventh day's is due, and asks nothing");
        Assert.AreEqual("2 file(s), 2 unchanged", walked.Detail);
    }

    [TestMethod]
    public async Task ABackupAskedForInFull_WalksInFull()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        var full = await BackUpAsync(runtime, start.AddHours(1), full: true);

        Assert.IsEmpty(_journal.Asked);
        Assert.AreEqual("2 file(s), 0 unchanged", full.Detail, "a full backup reads every file again");
    }

    [TestMethod]
    public async Task AVolumeKeepingNoJournal_WalksInFullEveryTime()
    {
        WriteTree();
        _journal.Keeps = false;
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        var second = await BackUpAsync(runtime, start.AddHours(1));

        Assert.IsEmpty(_journal.Asked);
        Assert.AreEqual("2 file(s), 2 unchanged", second.Detail);
        var kept = Path.Combine(_harness.StateDirectory, "change-journal");
        Assert.IsFalse(Directory.Exists(kept) && Directory.EnumerateFiles(kept).Any(), "nothing is kept where no place was found");
    }

    [TestMethod]
    public async Task ABackupThatKeptNoPlace_LeavesTheNextNothingToAskFrom()
    {
        WriteTree();
        await using (var runtime = await StartAsync())
        {
            await BackUpAsync(runtime, DateTimeOffset.Now);
        }

        // The backup between finds no place of its own, though it may still
        // ask from the one the first kept, which is its last backup's.
        var start = DateTimeOffset.Now.AddHours(1);
        _journal.Keeps = false;
        await using (var runtime = await StartAsync())
        {
            await BackUpAsync(runtime, start);
        }

        // The place the first backup kept is older than the backup between,
        // which kept none, so it no longer says what changed since the last.
        var asked = _journal.Asked.Count;
        _journal.Keeps = true;
        await using (var runtime = await StartAsync())
        {
            await BackUpAsync(runtime, start.AddHours(1));
        }

        Assert.HasCount(asked, _journal.Asked, "the third backup had nothing to ask from");
    }

    [TestMethod]
    public async Task APlaceKeptForAnEarlierBackup_IsNotUsed()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        var kept = Assert.ContainsSingle(Directory.GetFiles(Path.Combine(_harness.StateDirectory, "change-journal")));
        var earlier = File.ReadAllText(kept);
        await BackUpAsync(runtime, start.AddHours(1));
        var asked = _journal.Asked.Count;

        // As a backup another writer took would leave it: the place names a
        // backup that is no longer the set's last.
        File.WriteAllText(kept, earlier);
        var third = await BackUpAsync(runtime, start.AddHours(2));

        Assert.HasCount(asked, _journal.Asked, "nothing asked from a place kept for another backup");
        Assert.AreEqual("2 file(s), 2 unchanged", third.Detail);
    }

    [TestMethod]
    public async Task ADamagedKeptPlace_IsNoPlace()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        var kept = Assert.ContainsSingle(Directory.GetFiles(Path.Combine(_harness.StateDirectory, "change-journal")));
        File.WriteAllText(kept, "{ not what was kept");
        var second = await BackUpAsync(runtime, start.AddHours(1));

        Assert.IsEmpty(_journal.Asked);
        Assert.AreEqual("2 file(s), 2 unchanged", second.Detail, "walked in full, and failed nothing");
    }

    [TestMethod]
    public async Task ASetWhoseFoldersChanged_WalksInFull()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        var other = Path.Combine(_harness.WorkPath, "other");
        Directory.CreateDirectory(other);
        var path = Path.Combine(_harness.StateDirectory, "config.json");
        var configuration = ClientConfiguration.Load(path);
        (configuration with
        {
            BackupSets =
            [
                configuration.BackupSets.Single() with
                {
                    Roots =
                    [
                        new BackupRootConfiguration { Path = _harness.SourceRoot, Label = "Source" },
                        new BackupRootConfiguration { Path = other, Label = "Other" },
                    ],
                },
            ],
        }).Save(path);
        await BackUpAsync(runtime, start.AddHours(1));

        Assert.IsEmpty(_journal.Asked, "no place was kept for the folder the set now holds");
    }

    [TestMethod]
    public async Task ASetWalkedInFullEveryFewHours_WalksInFullOnItsOwnSchedule()
    {
        WriteTree();
        WalkInFull("every 2h");
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        var hinted = await BackUpAsync(runtime, start.AddHours(1));
        Assert.HasCount(1, _journal.Asked);
        Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", hinted.Detail);

        var due = await BackUpAsync(runtime, start.AddHours(2));
        Assert.HasCount(1, _journal.Asked, "two hours after the last full walk, not a day");
        Assert.AreEqual("2 file(s), 2 unchanged", due.Detail);
    }

    [TestMethod]
    public async Task ASetWalkedInFullDailyAtAnHour_WalksInFullAtTheFirstBackupAfterIt()
    {
        WriteTree();
        var start = DateTimeOffset.Now;
        WalkInFull(string.Create(CultureInfo.InvariantCulture, $"daily at {start.AddHours(2):HH:mm}"));
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime, start);

        var before = await BackUpAsync(runtime, start.AddHours(1));
        Assert.HasCount(1, _journal.Asked);
        Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", before.Detail);

        // The set's next backup after the hour, whatever started it, is the
        // one that walks in full.
        var after = await BackUpAsync(runtime, start.AddHours(3));
        Assert.HasCount(1, _journal.Asked);
        Assert.AreEqual("2 file(s), 2 unchanged", after.Detail);
    }

    [TestMethod]
    public async Task AFullWalkThatDoesNotRead_WalksInFullEveryTime()
    {
        // Not refused at load (ADR-0035 §1's blast radius): a typo in one
        // set's file must not stop it backing up, and every doubt walks in full.
        WriteTree();
        WalkInFull("fortnightly");
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        var second = await BackUpAsync(runtime, start.AddHours(1));

        Assert.IsEmpty(_journal.Asked);
        Assert.AreEqual("2 file(s), 2 unchanged", second.Detail);
    }

    [TestMethod]
    public async Task TheStatus_SaysWhenTheSetWasLastWalkedInFull()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        Assert.IsNull((await StatusAsync(runtime)).LastFullWalkAt, "a set never backed up was never walked in full");

        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        await BackUpAsync(runtime, start.AddHours(1));

        Assert.AreEqual(
            (ulong)start.ToUnixTimeMilliseconds(), (await StatusAsync(runtime)).LastFullWalkAt,
            "the first backup walked in full; the second walked only what the journal named");
    }

    [TestMethod]
    public async Task TheStatus_SaysWhenTheSetsNextFullWalkFallsDue()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        Assert.IsNull((await StatusAsync(runtime)).NextFullWalkAt, "a set never backed up has nothing to count from");

        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);

        // A week after the last full walk, which a set naming none has.
        var next = (await StatusAsync(runtime)).NextFullWalkAt;
        Assert.IsNotNull(next);
        Assert.AreEqual(start.AddDays(7).ToUnixTimeMilliseconds(), (long)next.Value, 1_000d);
    }

    [TestMethod]
    public async Task TheCommandLinesStatus_PrintsWhenTheSetWasWalkedInFull_AndWhenItNextFallsDue_OnTheSetsLine()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime, DateTimeOffset.Now);
        var status = await StatusAsync(runtime);

        var line = await SetLineAsync(runtime);

        Assert.Contains($"  full-walk@{Minute(status.LastFullWalkAt!.Value)}Z", line, StringComparison.Ordinal);
        Assert.Contains($"  next-full-walk@{Minute(status.NextFullWalkAt!.Value)}Z", line, StringComparison.Ordinal);
        Assert.DoesNotContain("full-walk-due", line, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task TheCommandLinesStatus_SaysOnTheSetsLineThatItsFullWalkIsDue()
    {
        // Walked in full eight days ago, so the default week has come and gone.
        WriteTree();
        await using var runtime = await StartAsync();
        var walked = DateTimeOffset.Now.AddDays(-8);
        await BackUpAsync(runtime, walked);

        var line = await SetLineAsync(runtime);

        Assert.Contains($"  full-walk@{Minute((ulong)walked.ToUnixTimeMilliseconds())}Z", line, StringComparison.Ordinal);
        Assert.Contains("  full-walk-due", line, StringComparison.Ordinal);
        Assert.DoesNotContain("next-full-walk@", line, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task TheStatus_OfASetWhoseBackupsAskNoJournal_SaysNothingOfAFullWalk()
    {
        // Every backup of such a set walks in full, and the set's last
        // completed backup already says when that was.
        WriteTree();
        _journal.Keeps = false;
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime, DateTimeOffset.Now);

        Assert.IsNull((await StatusAsync(runtime)).LastFullWalkAt);
        Assert.IsNull((await StatusAsync(runtime)).NextFullWalkAt, "every backup of such a set walks in full");
    }

    [TestMethod]
    public void FullWalkDue_ByDefault_IsAWeekAfterTheLastFullWalk()
    {
        var last = new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

        Assert.IsFalse(ChangeHints.FullWalkDue(null, Ms(last), last.AddDays(1)), "a day is no longer the default");
        Assert.IsFalse(ChangeHints.FullWalkDue(null, Ms(last), last.AddDays(7).AddMinutes(-1)));
        Assert.IsTrue(ChangeHints.FullWalkDue(null, Ms(last), last.AddDays(7)));
        Assert.IsFalse(ChangeHints.FullWalkDue("   ", Ms(last), last.AddDays(1)), "blank names none");
        Assert.AreEqual("every 7d", BackupSetConfiguration.DefaultFullWalk);
    }

    [TestMethod]
    public void FullWalkDue_OnASchedule_IsWhenTheScheduleSays()
    {
        var last = new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

        Assert.IsFalse(ChangeHints.FullWalkDue("every 7d", Ms(last), last.AddDays(6)));
        Assert.IsTrue(ChangeHints.FullWalkDue("every 7d", Ms(last), last.AddDays(7)));
        Assert.IsTrue(ChangeHints.FullWalkDue("every 30m", Ms(last), last.AddMinutes(30)));
    }

    [TestMethod]
    public void NextFullWalk_ByDefault_IsAWeekAfterTheLast_AndOnAScheduleWhenItSays()
    {
        var last = new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

        Assert.AreEqual(last.AddDays(7), ChangeHints.NextFullWalk(null, Ms(last), last.AddHours(23)));
        Assert.AreEqual(last.AddDays(1), ChangeHints.NextFullWalk("every 1d", Ms(last), last.AddHours(23)));
        Assert.AreEqual(last.AddDays(7), ChangeHints.NextFullWalk("every 7d", Ms(last), last.AddDays(2)));
        Assert.AreEqual(last.AddHours(6), ChangeHints.NextFullWalk("every 6h", Ms(last), last.AddHours(1)));
    }

    [TestMethod]
    public void NextFullWalk_OnceDue_OrWhereItCannotBeTold_IsNow()
    {
        var last = new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

        Assert.AreEqual(last.AddDays(8), ChangeHints.NextFullWalk(null, Ms(last), last.AddDays(8)), "past due: the next backup walks in full");
        Assert.AreEqual(last.AddMinutes(1), ChangeHints.NextFullWalk("fortnightly", Ms(last), last.AddMinutes(1)), "a schedule that does not read");
        Assert.AreEqual(last.AddMinutes(-1), ChangeHints.NextFullWalk(null, Ms(last), last.AddMinutes(-1)), "a clock that went back");
    }

    [TestMethod]
    public void FullWalkDue_WhereItCannotBeTold_IsDue()
    {
        var last = new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

        Assert.IsTrue(ChangeHints.FullWalkDue("fortnightly", Ms(last), last.AddMinutes(1)), "a schedule that does not read");
        Assert.IsTrue(ChangeHints.FullWalkDue("every 4000000000d", Ms(last), last.AddMinutes(1)), "an interval too large to mean anything");
        Assert.IsTrue(ChangeHints.FullWalkDue(null, Ms(last), last.AddMinutes(-1)), "a clock that went back");
    }

    [TestMethod]
    public void SnapshotPath_InASetOfOneFolder_IsThePathBelowIt()
    {
        ScanRoot[] roots = [new ScanRoot(@"C:\Data")];

        Assert.AreEqual("docs/q3", ChangeHints.SnapshotPath(roots, new ChangedFolder(@"C:\Data", "docs/q3")));
        Assert.AreEqual(string.Empty, ChangeHints.SnapshotPath(roots, new ChangedFolder(@"C:\Data", string.Empty)));
    }

    [TestMethod]
    public void SnapshotPath_InASetOfSeveralFolders_BeginsWithTheFoldersLabel()
    {
        ScanRoot[] roots = [new ScanRoot(@"C:\Data", "Documents"), new ScanRoot(@"D:\Pictures", "Photos")];

        Assert.AreEqual("Photos/2026/june", ChangeHints.SnapshotPath(roots, new ChangedFolder(@"D:\Pictures", "2026/june")));
        Assert.AreEqual("Documents", ChangeHints.SnapshotPath(roots, new ChangedFolder(@"C:\Data", string.Empty)));
    }

    private static ulong Ms(DateTimeOffset at) => (ulong)at.ToUnixTimeMilliseconds();

    private void WalkInFull(string schedule)
    {
        var path = Path.Combine(_harness.StateDirectory, "config.json");
        var configuration = ClientConfiguration.Load(path);
        (configuration with
        {
            BackupSets = [configuration.BackupSets.Single() with { FullWalk = schedule }],
        }).Save(path);
    }

    private async Task<BackupSetStatusDescriptor> StatusAsync(ServiceRuntime runtime)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<StatusResult>(await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);
        return status.Sets.Single();
    }

    private static string Minute(ulong at) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)at).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The line <c>status</c> prints for the set, asked of the service as a person would.</summary>
    private async Task<string> SetLineAsync(ServiceRuntime runtime)
    {
        await using var listener = LocalServiceListener.Start(
            new ServiceCommandHandler(runtime, RemoteBindingState.Off), _harness.StateDirectory);
        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        return Assert.ContainsSingle(
            result.Output.Split('\n').Where(line => line.StartsWith("docs ", StringComparison.Ordinal)),
            result.Output);
    }

    private void WriteTree()
    {
        _harness.WriteConfiguration("every 1h");
        _harness.WriteSourceFile("docs/a.txt", "alpha");
        _harness.WriteSourceFile("photos/b.jpg", "bravo");
    }

    private async Task<BackupOutcome> BackUpAsync(ServiceRuntime runtime, DateTimeOffset now, bool full = false)
    {
        var set = runtime.Configuration.BackupSets.Single();
        var job = runtime.Jobs.Begin(set.Id, (ulong)now.ToUnixTimeMilliseconds());
        var outcome = await BackupRunner.RunAsync(
            runtime, set, job.Id, now, userInitiated: true, full: full, cancellationToken: Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        return outcome;
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ChangeJournal = _journal,
            },
            Timeout);
    }

    /// <summary>A journal that answers as the test says, and remembers what it gave and was asked.</summary>
    private sealed class ScriptedJournal : IChangeJournal
    {
        private long _next = 100;

        /// <summary>Whether the volume keeps a journal at all.</summary>
        public bool Keeps { get; set; } = true;

        /// <summary>What it says changed since a place; nothing, unless told.</summary>
        public Func<JournalPosition, IReadOnlyList<ChangedFolder>?> Answer { get; set; } = _ => [];

        /// <summary>Every place it gave, in order.</summary>
        public List<JournalPosition> Given { get; } = [];

        /// <summary>Every place it was asked from, in order.</summary>
        public List<JournalPosition> Asked { get; } = [];

        /// <summary>Every place it gave or was asked from, in the order of both.</summary>
        public List<(string Call, JournalPosition Place)> Calls { get; } = [];

        public JournalPosition? PositionOf(string folder)
        {
            if (!Keeps)
            {
                return null;
            }

            var place = new JournalPosition(@"\\?\Volume{test}\", 7, _next++);
            Given.Add(place);
            Calls.Add(("gave", place));
            return place;
        }

        public IReadOnlyList<ChangedFolder>? ChangedSince(JournalPosition since, IReadOnlyCollection<string> roots)
        {
            Asked.Add(since);
            Calls.Add(("asked", since));
            return Answer(since);
        }
    }
}
