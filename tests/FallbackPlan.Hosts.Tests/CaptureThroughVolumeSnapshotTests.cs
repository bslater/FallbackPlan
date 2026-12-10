using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Diagnostics;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A set's setting to capture through a volume snapshot, as the service's
/// backups honour it (FR-SNP-018, ADR-0072 Amendment 6). A backup of a set
/// that asks takes its volume snapshots through the snapshot helper; where it
/// cannot, it reads the roots live, records 1, completes, and says why in its
/// job's detail and in the log (event 2037). A set that does not ask reads
/// live, as every set did before, and says nothing of it. An edit through the
/// service, which carries no field for the setting yet, keeps what the file
/// says.
/// </summary>
/// <remarks>
/// No helper listens where these backups ask, so what a root is read live
/// for is what this machine's temporary volume makes it: on a volume that
/// offers no volume snapshot, as a Linux runner's ext4 is, the probe's reason,
/// and elsewhere that no helper is installed. The backups through a real
/// helper are <c>SnapshotHelper.Tests/BtrfsSetBackupTests</c>, as root.
/// </remarks>
[TestClass]
public sealed class CaptureThroughVolumeSnapshotTests : IDisposable
{
    private const int RootReadLive = 2037;

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly LoggingComposition _logging =
        LoggingComposition.Create(new LoggingOptions { Default = LogLevel.Information, RingCapacity = 4096 });

    /// <summary>
    /// An address no helper listens at: a folder no helper made, short enough
    /// to name a socket in on macOS, or a pipe no helper holds.
    /// </summary>
    private readonly string _nowhere = OperatingSystem.IsWindows()
        ? $"fbp-no-helper-{Guid.NewGuid():N}"
        : $"/tmp/fbp-nh-{Guid.NewGuid().ToString("N")[..12]}";

    private CancellationToken Timeout => _timeout.Token;

    public void Dispose()
    {
        _timeout.Dispose();
        _logging.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ASetThatAsks_WhereNoVolumeSnapshotCanBeTaken_IsReadLive_AndItsBackupCompletesSayingWhy()
    {
        WriteTree(asks: true);
        await using var runtime = await StartAsync();
        var why = WhyLive();

        var outcome = await BackUpAsync(runtime);

        Assert.AreEqual($"2 file(s), 0 unchanged; read live: {why}", outcome.Detail);
        var job = runtime.Jobs.Jobs.Last(job => job.BackupSetId == _harness.DocsSetId);
        Assert.AreEqual(JobState.Complete, job.State, "reading live is never a failure");
        Assert.AreEqual(outcome.Detail, job.Detail);
        Assert.AreEqual((byte)ConsistencyMethod.Live, Assert.ContainsSingle(await ListAsync(runtime)).ConsistencyMethod);
        var logged = Assert.ContainsSingle(record => record.EventId == RootReadLive, Records());
        Assert.AreEqual(why, Value(logged, "Reason"));
        Assert.AreEqual(_harness.SourceRoot, Value(logged, "Path"), "naming the root where it is declared");
    }

    [TestMethod]
    public async Task ASetThatDoesNotAsk_IsReadLive_AndItsBackupSaysNothingOfIt()
    {
        WriteTree(asks: false);
        await using var runtime = await StartAsync();

        var outcome = await BackUpAsync(runtime);

        Assert.AreEqual("2 file(s), 0 unchanged", outcome.Detail);
        Assert.AreEqual((byte)ConsistencyMethod.Live, Assert.ContainsSingle(await ListAsync(runtime)).ConsistencyMethod);
        Assert.DoesNotContain(record => record.EventId == RootReadLive, Records(), "a set that did not ask is not told why");
    }

    [TestMethod]
    public async Task ASetThatAsks_AndIsPartial_SaysWhyItWasReadLiveToo()
    {
        WriteTree(asks: true);
        await using var runtime = await StartAsync(wrap: source => new FailingOneFile(source, "docs/b.txt"));
        var why = WhyLive();

        var set = runtime.Configuration.BackupSets.Single();
        var job = runtime.Jobs.Begin(set.Id, (ulong)DateTimeOffset.Now.ToUnixTimeMilliseconds());
        var outcome = await BackupRunner.RunAsync(
            runtime, set, job.Id, DateTimeOffset.Now, userInitiated: true, cancellationToken: Timeout);

        Assert.AreEqual($"partial: 1 failure(s); read live: {why}", runtime.Jobs.Jobs.Last(row => row.Id == job.Id).Detail);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    [TestMethod]
    public async Task AnEditThroughTheService_KeepsTheSetting_WhichItCarriesNoFieldFor()
    {
        WriteTree(asks: true);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"])),
            Timeout));

        var saved = ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!;
        Assert.AreEqual("every 2h", saved.Schedule, "the edit landed");
        Assert.IsTrue(saved.CaptureThroughVolumeSnapshot, "and kept what the file said");
    }

    private string ConfigurationPath => Path.Combine(_harness.StateDirectory, "config.json");

    /// <summary>Why a root of this machine's temporary volume is read live where no helper listens.</summary>
    private string WhyLive() =>
        new LocalFileSystemSource().DescribeVolume(_harness.SourceRoot).Offer is VolumeSnapshotOffer.None none
            ? none.Reason
            : SnapshotHelperUnavailableException.NoHelper().Message;

    private void WriteTree(bool asks)
    {
        _harness.WriteConfiguration("every 1h");
        _harness.WriteSourceFile("docs/a.txt", "alpha");
        _harness.WriteSourceFile("docs/b.txt", "bravo");
        var configuration = ClientConfiguration.Load(ConfigurationPath);
        (configuration with
        {
            BackupSets = [configuration.BackupSets.Single() with { CaptureThroughVolumeSnapshot = asks }],
        }).Save(ConfigurationPath);
    }

    private async Task<ServiceRuntime> StartAsync(Func<IFileSystemSource, IFileSystemSource>? wrap = null)
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ChangeJournal = null,
                Logging = _logging,
                SnapshotHelperAddressOverride = _nowhere,
                WrapSource = wrap,
            },
            Timeout);
    }

    private async Task<BackupOutcome> BackUpAsync(ServiceRuntime runtime)
    {
        var set = runtime.Configuration.BackupSets.Single();
        var now = DateTimeOffset.Now;
        var job = runtime.Jobs.Begin(set.Id, (ulong)now.ToUnixTimeMilliseconds());
        var outcome = await BackupRunner.RunAsync(runtime, set, job.Id, now, userInitiated: true, cancellationToken: Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        return outcome;
    }

    private async Task<IReadOnlyList<SnapshotDescriptor>> ListAsync(ServiceRuntime runtime)
    {
        var result = await new ServiceCommandHandler(runtime, RemoteBindingState.Off).ExecuteAsync(new ListSnapshotsCommand(), Timeout);
        Assert.IsInstanceOfType<SnapshotsResult>(result, out var listed, (result as ServiceError)?.Message);
        return listed.Snapshots;
    }

    private IReadOnlyList<LogRecord> Records() => _logging.Ring.Read(0, 4096, LogLevel.Information).Records;

    private static string? Value(LogRecord record, string key) =>
        record.Values.Single(value => value.Key == key).Value?.ToString();

    /// <summary>The real source, with one file's content refusing to open.</summary>
    private sealed class FailingOneFile(IFileSystemSource inner, string relativePath) : IFileSystemSource
    {
        public SourceFilesystemInfo Probe(string rootPath) => inner.Probe(rootPath);

        public RevalidationProbe? Revalidate(ScanEntry entry) => inner.Revalidate(entry);

        public IAsyncEnumerable<ScanEvent> ScanAsync(string rootPath, ScanOptions options, CancellationToken cancellationToken) =>
            inner.ScanAsync(rootPath, options, cancellationToken);

        public Stream OpenRead(ScanEntry entry) =>
            string.Equals(entry.RelativePath, relativePath, StringComparison.Ordinal)
                ? throw new IOException("the file could not be read")
                : inner.OpenRead(entry);

        public Stream OpenAlternateStream(ScanEntry entry, string streamName) => inner.OpenAlternateStream(entry, streamName);

        public ulong? DeviceOf(string path) => inner.DeviceOf(path);

        public VolumeDescription DescribeVolume(string rootPath) => inner.DescribeVolume(rootPath);

        public ScanEntry Detach(ScanEntry entry) => inner.Detach(entry);

        public string? FreeAgain(ScanEntry entry) => inner.FreeAgain(entry);

        public string? NameAccount(Domain.AccountNameKind kind, uint number) => inner.NameAccount(kind, number);

        public Domain.AccountName? NameAccount(ReadOnlySpan<byte> sid) => inner.NameAccount(sid);
    }
}
