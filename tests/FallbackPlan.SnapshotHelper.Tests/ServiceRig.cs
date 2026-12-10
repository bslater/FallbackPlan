using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Diagnostics;
using FallbackPlan.Filesystem;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// An installation set up with the agent's own setup verb, holding one set,
/// <c>docs</c>, of one folder the test names, which ships to a local path of
/// the installation's own; and the service's runtime over it, whose backups
/// ask the snapshot helper at the address the test gives. A backup is the
/// service's own runner, as the scheduler starts one.
/// </summary>
internal sealed class ServiceRig : IAsyncDisposable
{
    /// <summary>The installation's one account, which a client signs in as.</summary>
    public const string Owner = "owner";

    /// <summary>Its password.</summary>
    public const string Password = "The-0wner-passw0rd";

    private const string Passphrase = "The snapshot-helper tests' Passphrase 72 of this installation!";

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "fbp-sh-service", Guid.NewGuid().ToString("n"));
    private readonly LoggingComposition _logging =
        LoggingComposition.Create(new LoggingOptions { Default = LogLevel.Information, RingCapacity = 4096 });

    private ServiceRig()
    {
    }

    /// <summary>The service's runtime.</summary>
    public ServiceRuntime Runtime { get; private set; } = null!;

    private string StateDirectory => Path.Combine(_scratch, "state");

    private string ArchivesRoot => Path.Combine(_scratch, "archives");

    /// <summary>Sets an installation up with <c>docs</c> over <paramref name="folder"/>, and starts its runtime.</summary>
    /// <param name="folder">The set's one root.</param>
    /// <param name="asks">Whether the set asks to capture through a volume snapshot.</param>
    /// <param name="helperAddress">Where the service's backups ask the snapshot helper.</param>
    /// <param name="wrap">Wraps the source every backup reads through, where the test acts on a walk.</param>
    /// <returns>The rig.</returns>
    public static async Task<ServiceRig> StartAsync(
        string folder, bool asks, string helperAddress, Func<IFileSystemSource, IFileSystemSource>? wrap = null)
    {
        var rig = new ServiceRig();
        try
        {
            await InstallAsync(rig.StateDirectory, rig.ArchivesRoot, folder, asks);
            rig.Runtime = await ServiceRuntime.StartAsync(
                new ServiceOptions
                {
                    ArchivesRoot = rig.ArchivesRoot,
                    StateDirectory = rig.StateDirectory,
                    ChangeJournal = null,
                    Logging = rig._logging,
                    SnapshotHelperAddressOverride = helperAddress,
                    WrapSource = wrap,
                },
                CancellationToken.None);
            return rig;
        }
        catch
        {
            await rig.DisposeAsync();
            throw;
        }
    }

    /// <summary>A backup of <c>docs</c> a person asked for, by the service's runner, which must run.</summary>
    /// <returns>Its outcome.</returns>
    public async Task<BackupOutcome> BackUpAsync()
    {
        var set = Runtime.Configuration.BackupSets.Single();
        var now = DateTimeOffset.Now;
        var job = Runtime.Jobs.Begin(set.Id, (ulong)now.ToUnixTimeMilliseconds());
        var outcome = await BackupRunner.RunAsync(Runtime, set, job.Id, now, userInitiated: true);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.AreEqual(Domain.Jobs.JobState.Complete, Runtime.Jobs.Jobs.Single(row => row.Id == job.Id).State, outcome.Detail);
        return outcome;
    }

    /// <summary>The one snapshot the service lists.</summary>
    /// <returns>It, as the service describes it.</returns>
    public async Task<SnapshotDescriptor> OnlySnapshotAsync()
    {
        var result = await new ServiceCommandHandler(Runtime, RemoteBindingState.Off)
            .ExecuteAsync(new ListSnapshotsCommand(), CancellationToken.None);
        Assert.IsInstanceOfType<SnapshotsResult>(result, out var listed, (result as ServiceError)?.Message);
        return Assert.ContainsSingle(listed.Snapshots);
    }

    /// <summary>The logical length the set's catalogue records for a file of a snapshot, or null where it holds none.</summary>
    /// <param name="snapshotId">The snapshot, in hex.</param>
    /// <param name="relativePath">The file, relative to the root.</param>
    /// <returns>Its length.</returns>
    public async Task<ulong?> LengthAsync(string snapshotId, string relativePath)
    {
        var archive = await Runtime.ArchiveForAsync(Runtime.Configuration.BackupSets.Single(), CancellationToken.None);
        using var catalogue = archive.OpenReadCatalogue();
        return catalogue.LookupPath(Convert.FromHexString(snapshotId), relativePath)?.LogicalLength;
    }

    /// <summary>What the service logged, from Information up.</summary>
    /// <returns>The records.</returns>
    public IReadOnlyList<LogRecord> Records() => _logging.Ring.Read(0, 4096, LogLevel.Information).Records;

    public async ValueTask DisposeAsync()
    {
        if (Runtime is not null)
        {
            await Runtime.DisposeAsync();
        }

        _logging.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    /// <summary>
    /// Sets an installation up with the agent's own setup verb, holding
    /// <c>docs</c> over <paramref name="folder"/> as <see cref="StartAsync"/>
    /// describes, and starts nothing over it.
    /// </summary>
    /// <param name="stateDirectory">The installation's state directory.</param>
    /// <param name="archivesRoot">Its archives root.</param>
    /// <param name="folder">The set's one root.</param>
    /// <param name="asks">Whether the set asks to capture through a volume snapshot.</param>
    /// <returns>A task that completes once the installation is set up.</returns>
    public static async Task InstallAsync(string stateDirectory, string archivesRoot, string folder, bool asks)
    {
        // Setup makes only a default location; one typed is the person's to
        // make, and the commands install prints grant it to the service.
        Directory.CreateDirectory(stateDirectory);
        Directory.CreateDirectory(archivesRoot);
        var passphraseVariable = "FBP_SH_TEST_" + Guid.NewGuid().ToString("N");
        var passwordVariable = "FBP_SH_TEST_PW_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(passphraseVariable, Passphrase);
        Environment.SetEnvironmentVariable(passwordVariable, Password);
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = await AgentHost.RunAsync(
                [
                    "setup", "--archives", archivesRoot, "--state", stateDirectory,
                    "--passphrase-env", passphraseVariable, "--acknowledge-loss",
                    "--user", Owner, "--password-env", passwordVariable,
                ],
                output,
                error);
            Assert.AreEqual(0, exit, $"setup failed: {output}{error}");
        }
        finally
        {
            Environment.SetEnvironmentVariable(passphraseVariable, null);
            Environment.SetEnvironmentVariable(passwordVariable, null);
        }

        var vault = Path.Combine(stateDirectory, "vault");
        Directory.CreateDirectory(vault);
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('d', 32),
                    Name = "vault",
                    Kind = DestinationKind.LocalPath,
                    Path = vault,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = new string('a', 32),
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = folder }],
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                    DirectShip = true,
                    CaptureThroughVolumeSnapshot = asks,
                },
            ],
        }.Save(Path.Combine(stateDirectory, "config.json"));
    }
}

/// <summary>
/// The real source, which does something once, as the first walk begins: after
/// the probe and the volume snapshots are taken, and before either walk reads
/// a root.
/// </summary>
/// <param name="inner">The source.</param>
/// <param name="first">What is done as the first walk begins.</param>
internal sealed class BeforeTheWalk(IFileSystemSource inner, Action first) : IFileSystemSource
{
    private int _walked;

    public SourceFilesystemInfo Probe(string rootPath) => inner.Probe(rootPath);

    public RevalidationProbe? Revalidate(ScanEntry entry) => inner.Revalidate(entry);

    public IAsyncEnumerable<ScanEvent> ScanAsync(string rootPath, ScanOptions options, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _walked, 1) == 0)
        {
            first();
        }

        return inner.ScanAsync(rootPath, options, cancellationToken);
    }

    public Stream OpenRead(ScanEntry entry) => inner.OpenRead(entry);

    public Stream OpenAlternateStream(ScanEntry entry, string streamName) => inner.OpenAlternateStream(entry, streamName);

    public ulong? DeviceOf(string path) => inner.DeviceOf(path);

    public VolumeDescription DescribeVolume(string rootPath) => inner.DescribeVolume(rootPath);

    public ScanEntry Detach(ScanEntry entry) => inner.Detach(entry);

    public string? FreeAgain(ScanEntry entry) => inner.FreeAgain(entry);

    public string? NameAccount(Domain.AccountNameKind kind, uint number) => inner.NameAccount(kind, number);

    public Domain.AccountName? NameAccount(ReadOnlySpan<byte> sid) => inner.NameAccount(sid);
}
