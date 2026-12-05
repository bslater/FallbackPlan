using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Filesystem;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What the service keeps to tell a set's next backup what changed
/// (ADR-0188) goes with the set (ADR-0188 Amendment 1, ADR-0190 Amendment 1,
/// FR-SNP-012). A set deleted lets go of the places its last backup kept, and
/// its folders are let go of in the change journal, where no other set still
/// names them; a set edited to name other folders lets go of the ones it no
/// longer names; and at start, places kept for a set the configuration no
/// longer names, as one removed from the file by hand, are let go of too.
/// A set removed from the file by hand, or edited there to name other
/// folders, is let go of so by the next pass that reads the file
/// (ADR-0190 Amendment 2).
/// </summary>
/// <remarks>
/// The journal here is scripted and remembers what it was told to let go of,
/// so this runs on every platform. Which watches the Linux journal then
/// drops, and which a folder still asked needs, is held by
/// <c>Filesystem.Tests/LinuxChangeJournalTests</c>.
/// </remarks>
[TestClass]
public sealed class DeletedSetChangeTrackingTests : IDisposable
{
    private const string OtherSetId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly RememberingJournal _journal = new();

    private CancellationToken Timeout => _timeout.Token;

    private string ConfigurationPath => Path.Combine(_harness.StateDirectory, "config.json");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task DeletingASet_LetsGoOfThePlacesItsLastBackupKept()
    {
        _harness.WriteConfiguration("every 1h");
        _harness.WriteSourceFile("docs/a.txt", "alpha");
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime);
        Assert.IsTrue(File.Exists(PlacesOf(_harness.DocsSetId)), "the backup kept its places");

        await DeleteAsync(runtime, "docs");

        Assert.IsFalse(File.Exists(PlacesOf(_harness.DocsSetId)));
    }

    [TestMethod]
    public async Task DeletingASet_LetsGoOfItsFolders_SayingWhatTheOtherSetsStillName()
    {
        var mine = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "mine")).FullName;
        var theirs = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "theirs")).FullName;
        _harness.WriteConfiguration("every 1h");
        Roots(_harness.DocsSetId, mine);
        _harness.AddConfiguredSet(OtherSetId, "other", "vault");
        Roots(OtherSetId, theirs);
        await using var runtime = await StartAsync();

        await DeleteAsync(runtime, "docs");

        var (folders, stillAsked) = Assert.ContainsSingle(_journal.LetGoOf);
        CollectionAssert.AreEquivalent(new[] { mine }, folders.ToArray());
        CollectionAssert.AreEquivalent(new[] { theirs }, stillAsked.ToArray());
    }

    [TestMethod]
    public async Task EditingASetToNameAnotherFolder_LetsGoOfTheOneItNamedBefore()
    {
        var before = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "before")).FullName;
        var after = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "after")).FullName;
        _harness.WriteConfiguration("every 1h");
        Roots(_harness.DocsSetId, before);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var edited = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", after, "every 1h", [], [], ["vault"])),
            Timeout);
        Assert.IsNotInstanceOfType<ServiceError>(edited, (edited as ServiceError)?.Message);

        var (folders, stillAsked) = _journal.LetGoOf.Last();
        CollectionAssert.AreEquivalent(new[] { before }, folders.ToArray());
        CollectionAssert.AreEquivalent(new[] { after }, stillAsked.ToArray());
    }

    [TestMethod]
    public async Task AtStart_PlacesKeptForASetNoLongerConfigured_AreLetGo_AndAConfiguredSetsAreKept()
    {
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.GetDirectoryName(PlacesOf(OtherSetId))!);
        File.WriteAllText(PlacesOf(OtherSetId), "{}");
        File.WriteAllText(PlacesOf(_harness.DocsSetId), "{}");

        await using var runtime = await StartAsync();

        Assert.IsFalse(File.Exists(PlacesOf(OtherSetId)), "a set removed from the file by hand");
        Assert.IsTrue(File.Exists(PlacesOf(_harness.DocsSetId)));
    }

    [TestMethod]
    public async Task ASetRemovedFromTheFileByHand_IsLetGoOfByTheNextPass_ItsFoldersAndItsPlaces()
    {
        var mine = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "mine")).FullName;
        var theirs = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "theirs")).FullName;
        File.WriteAllText(Path.Combine(mine, "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(theirs, "b.txt"), "beta");
        _harness.WriteConfiguration("every 1h");
        Roots(_harness.DocsSetId, mine);
        _harness.AddConfiguredSet(OtherSetId, "other", "vault", schedule: "every 1h");
        Roots(OtherSetId, theirs);
        await using var runtime = await StartAsync();
        await PassAsync(runtime);
        Assert.IsTrue(File.Exists(PlacesOf(_harness.DocsSetId)), "the pass backed the set up and kept its places");
        Assert.IsTrue(File.Exists(PlacesOf(OtherSetId)), "and the other set's");
        Assert.IsEmpty(_journal.LetGoOf, "a pass that reads the file as it was lets nothing go");

        RemoveByHand(_harness.DocsSetId);
        await PassAsync(runtime);

        var (folders, stillAsked) = Assert.ContainsSingle(_journal.LetGoOf);
        CollectionAssert.AreEquivalent(new[] { mine }, folders.ToArray());
        CollectionAssert.AreEquivalent(new[] { theirs }, stillAsked.ToArray());
        Assert.IsFalse(File.Exists(PlacesOf(_harness.DocsSetId)), "the places the removed set's last backup kept");
        Assert.IsTrue(File.Exists(PlacesOf(OtherSetId)), "the places a set still configured kept");

        // The file read again as it now is lets nothing more go.
        await PassAsync(runtime);
        Assert.ContainsSingle(_journal.LetGoOf);
    }

    [TestMethod]
    public async Task ASetBackedUpBeforeTheFirstPass_AndRemovedByHand_IsLetGoOfByThatPass()
    {
        var mine = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "mine")).FullName;
        File.WriteAllText(Path.Combine(mine, "a.txt"), "alpha");
        _harness.WriteConfiguration("every 1h");
        Roots(_harness.DocsSetId, mine);
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime);

        RemoveByHand(_harness.DocsSetId);
        await PassAsync(runtime);

        var (folders, _) = Assert.ContainsSingle(_journal.LetGoOf);
        CollectionAssert.AreEquivalent(new[] { mine }, folders.ToArray());
        Assert.IsFalse(File.Exists(PlacesOf(_harness.DocsSetId)));
    }

    [TestMethod]
    public async Task ASetEditedInTheFileByHandToNameAnotherFolder_LetsGoOfTheOneItNamedBefore_AtTheNextPass()
    {
        var before = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "before")).FullName;
        var after = Directory.CreateDirectory(Path.Combine(_harness.SourceRoot, "after")).FullName;
        _harness.WriteConfiguration("every 1h");
        Roots(_harness.DocsSetId, before);
        await using var runtime = await StartAsync();
        await PassAsync(runtime);

        // An edit that names the same folders lets none go.
        Reschedule(_harness.DocsSetId, "every 2h");
        await PassAsync(runtime);
        Assert.IsEmpty(_journal.LetGoOf);

        Roots(_harness.DocsSetId, after);
        await PassAsync(runtime);

        var (folders, stillAsked) = Assert.ContainsSingle(_journal.LetGoOf);
        CollectionAssert.AreEquivalent(new[] { before }, folders.ToArray());
        CollectionAssert.AreEquivalent(new[] { after }, stillAsked.ToArray());
        Assert.IsTrue(File.Exists(PlacesOf(_harness.DocsSetId)), "a set still configured keeps its places");
    }

    private string PlacesOf(string setId) => Path.Combine(_harness.StateDirectory, "change-journal", setId + ".json");

    private void Roots(string setId, string root)
    {
        var configuration = ClientConfiguration.Load(ConfigurationPath);
        (configuration with
        {
            BackupSets =
            [
                .. configuration.BackupSets.Select(set => string.Equals(set.Id, setId, StringComparison.Ordinal)
                    ? set with { Roots = [new BackupRootConfiguration { Path = root }] }
                    : set),
            ],
        }).Save(ConfigurationPath);
    }

    private void Reschedule(string setId, string schedule)
    {
        var configuration = ClientConfiguration.Load(ConfigurationPath);
        (configuration with
        {
            BackupSets =
            [
                .. configuration.BackupSets.Select(set => string.Equals(set.Id, setId, StringComparison.Ordinal)
                    ? set with { Schedule = schedule }
                    : set),
            ],
        }).Save(ConfigurationPath);
    }

    private void RemoveByHand(string setId)
    {
        var configuration = ClientConfiguration.Load(ConfigurationPath);
        (configuration with
        {
            BackupSets = [.. configuration.BackupSets.Where(set => !string.Equals(set.Id, setId, StringComparison.Ordinal))],
        }).Save(ConfigurationPath);
    }

    private async Task PassAsync(ServiceRuntime runtime)
    {
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
        Assert.AreEqual(0, pass.Failed, string.Join("; ", pass.Sets.Select(set => set.Detail)));
    }

    private async Task DeleteAsync(ServiceRuntime runtime, string name)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(new DeleteBackupSetCommand(name), Timeout));
    }

    private async Task BackUpAsync(ServiceRuntime runtime)
    {
        var now = DateTimeOffset.Now;
        var set = runtime.Configuration.FindSet("docs")!;
        var job = runtime.Jobs.Begin(set.Id, (ulong)now.ToUnixTimeMilliseconds());
        var outcome = await BackupRunner.RunAsync(
            runtime, set, job.Id, now, userInitiated: true, full: false, cancellationToken: Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
                ChangeJournal = _journal,
            },
            Timeout);
    }

    /// <summary>A journal that gives a place for every folder and remembers what it was told to let go of.</summary>
    private sealed class RememberingJournal : IChangeJournal
    {
        private long _next = 100;

        /// <summary>Each time it was told to let go: of which folders, and which are still asked about.</summary>
        public List<(IReadOnlyCollection<string> Folders, IReadOnlyCollection<string> StillAsked)> LetGoOf { get; } = [];

        public JournalPosition? PositionOf(string folder) => new(@"\\?\Volume{test}\", 7, Interlocked.Increment(ref _next));

        public IReadOnlyList<ChangedFolder>? ChangedSince(JournalPosition since, IReadOnlyCollection<string> roots) => [];

        public void LetGo(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> stillAsked)
        {
            lock (LetGoOf)
            {
                LetGoOf.Add(([.. folders], [.. stillAsked]));
            }
        }
    }
}
