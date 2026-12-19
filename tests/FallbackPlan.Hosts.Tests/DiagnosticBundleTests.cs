using System.CommandLine;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Diagnostics;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Domain.Identifiers;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The diagnostic bundle (contract 1.52, ADR-0081): one file a person can send
/// to whoever is helping them, built by a running service and inspected byte
/// for byte. Establishes NFR-PRIV-003, and the CLI half of it through
/// <c>diagnostics-export</c>. Its configuration carries a destination's share
/// of a new backup's blobs a pass, so a bundle explains a slow proof
/// (FR-VER-002, ADR-0199 Amendment 15), its rotating sample a pass
/// (ADR-0035 Amendment 4), and how long it may be away before it is warned of
/// (FR-DEST-022, ADR-0233 Amendment 7), and whether each set asks that its
/// backups capture through a volume snapshot (FR-SNP-018, ADR-0072
/// Amendment 7). Its status carries what each destination's last
/// drill read, which a destination that bills its reads charged for it
/// (FR-DRL-002, ADR-0054 Amendment 12). An object store's address travels by the class of
/// each part: its region and addressing as written, its prefix as a path, its
/// bucket, account and container only as identifiers that do not spell them,
/// and which credential the service holds and when a signature lapses, never
/// the credential (NFR-PRIV-003, FR-DEST-005, ADR-0081 Amendment 2).
/// </summary>
/// <remarks>
/// <para>
/// Each test plants what must not travel where a careless bundle would pick it
/// up: the passphrase and the owner's password in the environment the service
/// runs in, the installation's salt and keys behind the describe verb, a
/// repository identity and a peer's fingerprint in typed log records, and a
/// folder whose name says more about its owner than its files do — in the
/// configuration, in a real backup's own records, in an unreadable-folder
/// record whose platform message repeats the path, and in a notice. Every
/// entry is then read back whole, a JSON entry as the strings it decodes to as
/// well as its text. A message the code formats from a resource, with a path
/// in its hole, is withheld like one the platform wrote: a backup of a root
/// that has gone keeps the root out of its job's detail, and the source's own
/// refusal keeps it out of the log (NFR-PRIV-003).
/// </para>
/// <para>
/// The scratch directory's random name is in every path the harness makes, so
/// it is the canary: if it appears anywhere in a default bundle, some path
/// crossed. The opt-in test is the positive control that keeps that assertion
/// honest — the same planted paths do appear once a person asks for them.
/// </para>
/// </remarks>
[TestClass]
public sealed class DiagnosticBundleTests : IDisposable
{
    /// <summary>A folder name that could only reach a bundle as a path.</summary>
    private const string TellingFolder = "a-folder-named-for-a-diagnosis";

    private const string PlantedFingerprint = "N7DO2WYKYWPZLJFJG3EPZYAURA";

    private static readonly byte[] PlantedRepository = [.. Enumerable.Range(0x40, RepositoryId.Size).Select(value => (byte)value)];

    private static readonly string[] ExpectedEntries =
    [
        "README.txt", "manifest.json", "environment.json", "configuration.json",
        "status.json", "notices.json", "jobs.json", "log.txt",
    ];

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));
    private LoggingComposition? _logging;

    public void Dispose()
    {
        _logging?.Dispose();
        _timeout.Dispose();
        _harness.Dispose();
    }

    /// <summary>The scratch directory's random name, which every harness path carries.</summary>
    private string Canary => Path.GetFileName(Path.GetDirectoryName(_harness.StateDirectory))!;

    private string SourceFolder => Path.Combine(_harness.SourceRoot, TellingFolder);

    private string DeniedMessage => $"Access to the path '{SourceFolder}' is denied.";

    /// <summary>What a backup says of a root that has gone, the root interpolated.</summary>
    private string MissingRootMessage => $"root '{SourceFolder}' does not exist";

    /// <summary>The source's resource for a root it cannot scan, its hole filled with the root.</summary>
    private string ScannableMessage => $"'{SourceFolder}' is not a scannable directory.";

    private static ServiceCommandHandler Handler(ServiceRuntime runtime, CallerScope scope) =>
        new(runtime, RemoteBindingState.Off, scope);

    private async Task<ServiceRuntime> StartAsync(
        int ringCapacity = 1024, bool withLogging = true, bool durable = true, RetentionConfiguration? retention = null,
        int? proofShare = null, int? rotationSample = null, bool stores = false, string? cpuLimit = null,
        string? writeBehindRoom = null, int? offlineWarningDays = null, bool captureThroughVolumeSnapshot = false)
    {
        if (withLogging)
        {
            _logging = LoggingComposition.Create(new LoggingOptions
            {
                Default = LogLevel.Trace,
                Directory = durable ? Path.Combine(_harness.StateDirectory, "logs") : null,
                RingCapacity = ringCapacity,
            });
        }

        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile($"{TellingFolder}/scan-2026.pdf", "what the scan said");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            BackgroundCpuLimit = cpuLimit,
            WriteBehindRoom = writeBehindRoom,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('d', 32),
                    Name = "vault",
                    Kind = DestinationKind.LocalPath,
                    Path = Path.Combine(_harness.StateDirectory, "vault"),
                    NewBackupProofShare = proofShare,
                    RotationSample = rotationSample,
                    OfflineWarningDays = offlineWarningDays,
                },
                .. (stores
                    ?
                    [
                        new DestinationConfiguration
                        {
                            Id = StoreId, Name = "cloud", Kind = DestinationKind.S3,
                            Endpoint = "https://objects.example.net", Bucket = TellingBucket, Region = "eu-west-2",
                            Prefix = TellingPrefix, Addressing = BucketAddressing.VirtualHost,
                        },
                        new DestinationConfiguration
                        {
                            Id = ContainerId, Name = "container", Kind = DestinationKind.AzureBlob,
                            Account = TellingAccount, Container = TellingContainer, Prefix = TellingPrefix,
                        },
                    ]
                    : Array.Empty<DestinationConfiguration>()),
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = SourceFolder, Label = "scans" }],
                    ExcludeRules = [$"**/{TellingFolder}/drafts/**"],
                    Schedule = "every 1h",
                    Retention = retention,
                    CaptureThroughVolumeSnapshot = captureThroughVolumeSnapshot,
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                Logging = _logging,
                // The fixture's every path shares one real volume; the vault is
                // told apart by name, the compliant install's shape (ADR-0051).
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            _timeout.Token);
    }

    /// <summary>A real backup, then the records and the notice a careless bundle would carry.</summary>
    private async Task MakeHistoryAsync(ServiceRuntime runtime)
    {
        Assert.IsInstanceOfType<JobAcceptedResult>(
            await Handler(runtime, CallerScope.Local)
                .ExecuteAsync(new RunBackupCommand("docs", Full: false), _timeout.Token),
            out _);

        while (runtime.Jobs.Jobs.Any(job => job.State is not (
            Domain.Jobs.JobState.Complete
            or Domain.Jobs.JobState.CompletedWithFailures
            or Domain.Jobs.JobState.Cancelled
            or Domain.Jobs.JobState.FailedRecoverable
            or Domain.Jobs.JobState.FailedPermanent)))
        {
            await Task.Delay(10, _timeout.Token);
        }

#pragma warning disable CA1848, CA1873, CA2254 // Planted records; the bundle is what is under test.
        var log = _logging!.Factory.CreateLogger("FallbackPlan.Test");
        log.Log(
            LogLevel.Warning, new EventId(4242), new UnauthorizedAccessException(DeniedMessage),
            "could not list {Directory} ({Reason})", new LogPath(SourceFolder), DeniedMessage);
        log.Log(
            LogLevel.Information, new EventId(4243), "peer {Fingerprint} holds {Repository}",
            LogId.Fingerprint(PlantedFingerprint), RepositoryId.FromBytes(PlantedRepository));
#pragma warning restore CA1848, CA1873, CA2254

        runtime.Notices.Raise(
            $"terms-narrowed:{PlantedFingerprint}",
            $"Peer 'vault' could not read '{SourceFolder}'.",
            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>Everything a careless bundle would carry, by name.</summary>
    private async Task<Dictionary<string, string>> PlantedSecretsAsync(ServiceRuntime runtime)
    {
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await Handler(runtime, CallerScope.Local).ExecuteAsync(new DescribeServiceCommand(), _timeout.Token),
            out var description);

        var secrets = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["passphrase"] = Environment.GetEnvironmentVariable(_harness.PassphraseVariable)!,
            ["owner password"] = HostHarness.OwnerPassword,
            ["installation salt"] = description.KdfSalt!,
            ["sealing public key"] = description.SealingPublicKey!,
            ["grant recipient"] = description.RestoreGrantRecipient!,
            ["device id"] = description.DeviceId!,
            ["repository id"] = Convert.ToHexStringLower(PlantedRepository),
            ["peer fingerprint"] = PlantedFingerprint,
        };

        // Only a name long enough to be unmistakable is asserted on: a short
        // one like "vm" is a word any bundle might contain by chance.
        if (Environment.MachineName.Length >= 8)
        {
            secrets["machine name"] = Environment.MachineName;
        }

        return secrets;
    }

    private static Dictionary<string, string> Open(DiagnosticBundleResult bundle) =>
        BundleInspection.Open(Convert.FromBase64String(bundle.ContentBase64));

    private static void AssertNowhere(string what, string value, DiagnosticBundleResult bundle, Dictionary<string, string> entries) =>
        BundleInspection.AssertNowhere(what, value, bundle.FileName, entries);

    private async Task<DiagnosticBundleResult> ExportAsync(ServiceRuntime runtime, bool includePaths, CallerScope scope = CallerScope.Local)
    {
        Assert.IsInstanceOfType<DiagnosticBundleResult>(
            await Handler(runtime, scope).ExecuteAsync(new ExportDiagnosticsCommand(includePaths), _timeout.Token),
            out var bundle);
        return bundle;
    }

    [TestMethod]
    public async Task ExportDiagnostics_ByDefault_CarriesNoSecretNoPathAndNoIdentifierInFull()
    {
        await using var runtime = await StartAsync();
        await MakeHistoryAsync(runtime);
        var secrets = await PlantedSecretsAsync(runtime);

        var bundle = await ExportAsync(runtime, includePaths: false);
        var entries = Open(bundle);

        CollectionAssert.AreEquivalent(ExpectedEntries, entries.Keys.ToArray());
        CollectionAssert.AreEquivalent(ExpectedEntries, bundle.Entries.ToArray());
        Assert.IsFalse(bundle.IncludesPaths);

        AssertNowhere("scratch directory (so a path)", Canary, bundle, entries);
        AssertNowhere("telling folder name", TellingFolder, bundle, entries);
        foreach (var (what, value) in secrets)
        {
            AssertNowhere(what, value, bundle, entries);
        }

        // What makes the bundle worth sending survives, shortened where it
        // correlates and withheld where no type said it may cross.
        Assert.Contains("docs", entries["configuration.json"], StringComparison.Ordinal);
        Assert.Contains("vault", entries["status.json"], StringComparison.Ordinal);
        Assert.Contains("path#", entries["configuration.json"], StringComparison.Ordinal);
        Assert.Contains("terms-narrowed", entries["notices.json"], StringComparison.Ordinal);
        Assert.Contains("repo#40414243", entries["log.txt"], StringComparison.Ordinal);
        Assert.Contains("peer#N7DO2WYK", entries["log.txt"], StringComparison.Ordinal);
        Assert.Contains("System.UnauthorizedAccessException", entries["log.txt"], StringComparison.Ordinal);
        Assert.Contains(RedactedRendering.Withheld, entries["log.txt"], StringComparison.Ordinal);
        Assert.IsGreaterThan(0, bundle.LogRecords, "A real backup ran, so the ring holds its records.");

        using var manifest = JsonDocument.Parse(entries["manifest.json"]);
        Assert.IsFalse(manifest.RootElement.GetProperty("includes_paths").GetBoolean());
        Assert.AreEqual(bundle.LogRecords, manifest.RootElement.GetProperty("log_records").GetInt32());
    }

    [TestMethod]
    public async Task Telemetry_AnExceptionMessageFormattedFromAResource_RedactsTheUserPathsItInterpolated()
    {
        // Messages are resources whose holes the code fills (ADR-0031), and
        // many are filled with paths. Two real ones, not planted text: a set
        // whose root has gone fails, saying which root, and the source asked
        // to scan that root refuses it in its own resource's words.
        await using var runtime = await StartAsync();
        Directory.Delete(SourceFolder, recursive: true);

        var refused = await Assert.ThrowsExactlyAsync<DirectoryNotFoundException>(async () =>
        {
            await foreach (var _ in new Filesystem.Local.LocalFileSystemSource().ScanAsync(
                SourceFolder, new Filesystem.ScanOptions(), _timeout.Token))
            {
            }
        });
        Assert.AreEqual(ScannableMessage, refused.Message);
#pragma warning disable CA1848, CA1873 // A component's record of a refusal; the bundle is what is under test.
        _logging!.Factory.CreateLogger("FallbackPlan.Test").LogWarning(new EventId(4244), refused, "the source refused a root");
#pragma warning restore CA1848, CA1873

        Assert.IsInstanceOfType<JobAcceptedResult>(
            await Handler(runtime, CallerScope.Local)
                .ExecuteAsync(new RunBackupCommand("docs", Full: false), _timeout.Token),
            out _);
        while (runtime.Jobs.Jobs.Any(job => job.State is not (
            Domain.Jobs.JobState.Complete
            or Domain.Jobs.JobState.CompletedWithFailures
            or Domain.Jobs.JobState.Cancelled
            or Domain.Jobs.JobState.FailedRecoverable
            or Domain.Jobs.JobState.FailedPermanent)))
        {
            await Task.Delay(10, _timeout.Token);
        }

        // The positive control: asked for paths, both are there, path and all.
        var withPaths = Open(await ExportAsync(runtime, includePaths: true));
        Assert.Contains(MissingRootMessage, BundleInspection.Readable(withPaths, "jobs.json"), StringComparison.Ordinal);
        Assert.Contains(ScannableMessage, withPaths["log.txt"], StringComparison.Ordinal);

        // By default, neither the folder's name nor any path crosses.
        var bundle = await ExportAsync(runtime, includePaths: false);
        var entries = Open(bundle);
        AssertNowhere("telling folder name", TellingFolder, bundle, entries);
        AssertNowhere("scratch directory (so a path)", Canary, bundle, entries);
    }

    [TestMethod]
    public async Task ExportDiagnostics_WithPaths_CarriesThePathsAndStillNoSecretOrIdentifierInFull()
    {
        await using var runtime = await StartAsync();
        await MakeHistoryAsync(runtime);
        var secrets = await PlantedSecretsAsync(runtime);

        var bundle = await ExportAsync(runtime, includePaths: true);
        var entries = Open(bundle);

        Assert.IsTrue(bundle.IncludesPaths);

        // The positive control for the default test's absences: these are the
        // same planted paths, and once asked for they are there.
        Assert.Contains(SourceFolder, BundleInspection.Readable(entries, "configuration.json"), StringComparison.Ordinal);
        Assert.Contains(SourceFolder, entries["log.txt"], StringComparison.Ordinal);
        Assert.Contains(DeniedMessage, entries["log.txt"], StringComparison.Ordinal);
        Assert.Contains(SourceFolder, BundleInspection.Readable(entries, "notices.json"), StringComparison.Ordinal);

        // A path the configuration does not have is null, not a word that
        // reads like one: this set has its roots and no legacy root.
        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        Assert.AreEqual(
            JsonValueKind.Null,
            configuration.RootElement.GetProperty("backup_sets")[0].GetProperty("root").ValueKind);

        // The opt-in is to paths. Secrets never depended on it, and
        // identifiers still shorten because correlation was never offered.
        foreach (var (what, value) in secrets)
        {
            AssertNowhere(what, value, bundle, entries);
        }

        Assert.Contains("repo#40414243", entries["log.txt"], StringComparison.Ordinal);

        // And the bundle says what it is, where a recipient reads first.
        using var manifest = JsonDocument.Parse(entries["manifest.json"]);
        Assert.IsTrue(manifest.RootElement.GetProperty("includes_paths").GetBoolean());
        Assert.Contains("paths", entries["README.txt"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("included", entries["README.txt"], StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task ExportDiagnostics_FromAPairedRemoteConsole_IsRedactedAndRefusesPaths()
    {
        await using var runtime = await StartAsync();
        await MakeHistoryAsync(runtime);

        // A paired console reads the log redacted and nothing else (ADR-0043
        // §6), so a bundle with paths is not something it may ask for.
        Assert.IsInstanceOfType<ServiceError>(
            await Handler(runtime, CallerScope.Remote)
                .ExecuteAsync(new ExportDiagnosticsCommand(IncludePaths: true), _timeout.Token),
            out var refused);
        Assert.AreEqual(ServiceErrorReason.Refused, refused.Reason);

        var bundle = await ExportAsync(runtime, includePaths: false, CallerScope.Remote);
        var entries = Open(bundle);

        Assert.IsFalse(bundle.IncludesPaths);
        AssertNowhere("scratch directory (so a path)", Canary, bundle, entries);
        AssertNowhere("telling folder name", TellingFolder, bundle, entries);
    }

    [TestMethod]
    public async Task ExportDiagnostics_TheConfiguration_CarriesTheSetsRetention_DeletedFileDurationIncluded()
    {
        // What a set may delete, and how long it keeps a deleted file, is
        // the first thing to ask about a snapshot that was not there.
        await using var runtime = await StartAsync(
            retention: new RetentionConfiguration { KeepDaily = 7, KeepDeletedDays = 90 });

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        var retention = configuration.RootElement.GetProperty("backup_sets")[0].GetProperty("retention");
        Assert.AreEqual(7, retention.GetProperty("keep_daily").GetInt32());
        Assert.AreEqual(90, retention.GetProperty("keep_deleted_days").GetInt32());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ExportDiagnostics_TheConfiguration_CarriesWhetherASetCapturesThroughAVolumeSnapshot(bool asks)
    {
        // A backup that read live, or one that did not, is first asked about
        // by whether its set asked for a volume snapshot (ADR-0072 Amendment
        // 7); a set that does not ask is said to, false, not left unsaid.
        await using var runtime = await StartAsync(captureThroughVolumeSnapshot: asks);

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        var set = configuration.RootElement.GetProperty("backup_sets")[0];
        Assert.IsTrue(
            set.TryGetProperty("capture_through_volume_snapshot", out var stated),
            "the bundle says nothing of the setting");
        Assert.AreEqual(asks, stated.GetBoolean());
    }

    [TestMethod]
    [DataRow(1_863L)]
    [DataRow(null)]
    public async Task ExportDiagnostics_TheStatus_CarriesWhatADestinationsLastDrillRead(long? read)
    {
        // What a drill read is what a destination that bills its reads
        // charged for it (ADR-0054 Amendment 12); a bundle sent about a cloud
        // bill must carry it. A row that kept none is said as none.
        await using var runtime = await StartAsync();
        runtime.DestinationSync.RecordDrill(
            _harness.DocsSetId, "vault", files: 1, bytes: 0, failure: null, limit: null,
            (ulong)DateTimeOffset.Now.ToUnixTimeMilliseconds(), readBytes: read);

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var status = JsonDocument.Parse(entries["status.json"]);
        var vault = status.RootElement.GetProperty("sets")[0].GetProperty("destinations")[0];
        Assert.IsTrue(vault.TryGetProperty("drill_read_bytes", out var stated), "the bundle says nothing of the drill's read");
        if (read is { } value)
        {
            Assert.AreEqual(value, stated.GetInt64());
        }
        else
        {
            Assert.AreEqual(JsonValueKind.Null, stated.ValueKind);
        }
    }

    [TestMethod]
    [DataRow(32)]
    [DataRow(null)]
    public async Task ExportDiagnostics_TheConfiguration_CarriesADestinationsProofShare(int? share)
    {
        // How many of a new backup's blobs a pass proves at a destination is
        // the first thing to ask about a proof that is taking a long time;
        // none stated is said as none, the service's default applying.
        await using var runtime = await StartAsync(proofShare: share);

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        var vault = configuration.RootElement.GetProperty("destinations")[0];
        Assert.IsTrue(vault.TryGetProperty("new_backup_proof_share", out var stated), "the bundle says nothing of the share");
        if (share is { } value)
        {
            Assert.AreEqual(value, stated.GetInt32());
        }
        else
        {
            Assert.AreEqual(JsonValueKind.Null, stated.ValueKind);
        }
    }

    [TestMethod]
    [DataRow(3)]
    [DataRow(null)]
    public async Task ExportDiagnostics_TheConfiguration_CarriesADestinationsOfflineWarningTime(int? days)
    {
        await using var runtime = await StartAsync(offlineWarningDays: days);

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        var vault = configuration.RootElement.GetProperty("destinations")[0];
        Assert.IsTrue(
            vault.TryGetProperty("offline_warning_days", out var stated), "the bundle says nothing of the offline time");
        if (days is { } value)
        {
            Assert.AreEqual(value, stated.GetInt32());
        }
        else
        {
            Assert.AreEqual(JsonValueKind.Null, stated.ValueKind);
        }
    }

    [TestMethod]
    [DataRow(48)]
    [DataRow(null)]
    public async Task ExportDiagnostics_TheConfiguration_CarriesADestinationsRotationSample(int? sample)
    {
        await using var runtime = await StartAsync(rotationSample: sample);

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        var vault = configuration.RootElement.GetProperty("destinations")[0];
        Assert.IsTrue(vault.TryGetProperty("rotation_sample", out var stated), "the bundle says nothing of the sample");
        if (sample is { } value)
        {
            Assert.AreEqual(value, stated.GetInt32());
        }
        else
        {
            Assert.AreEqual(JsonValueKind.Null, stated.ValueKind);
        }
    }

    [TestMethod]
    [DataRow("256 MiB")]
    [DataRow(null)]
    public async Task ExportDiagnostics_TheConfiguration_CarriesTheWriteBehindRoom(string? room)
    {
        // A store beside a peer left behind after every run is the first
        // thing the room is asked about (ADR-0196 Amendment 10); none stated
        // is said as none, which is 1 GiB.
        await using var runtime = await StartAsync(writeBehindRoom: room);

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        Assert.IsTrue(
            configuration.RootElement.TryGetProperty("write_behind_room", out var stated),
            "the bundle says nothing of the write-behind room");
        if (room is { } value)
        {
            Assert.AreEqual(value, stated.GetString());
        }
        else
        {
            Assert.AreEqual(JsonValueKind.Null, stated.ValueKind);
        }
    }

    [TestMethod]
    [DataRow("25%")]
    [DataRow(null)]
    public async Task ExportDiagnostics_TheConfiguration_CarriesTheBackgroundCpuLimit(string? cpuLimit)
    {
        // A background run that took far longer than its bytes explain is
        // the first thing the CPU limit is asked about (ADR-0200); none
        // stated is said as none, which is unlimited.
        await using var runtime = await StartAsync(cpuLimit: cpuLimit);

        var entries = Open(await ExportAsync(runtime, includePaths: false));

        using var configuration = JsonDocument.Parse(entries["configuration.json"]);
        Assert.IsTrue(
            configuration.RootElement.TryGetProperty("background_cpu_limit", out var stated),
            "the bundle says nothing of the CPU limit");
        if (cpuLimit is { } value)
        {
            Assert.AreEqual(value, stated.GetString());
        }
        else
        {
            Assert.AreEqual(JsonValueKind.Null, stated.ValueKind);
        }
    }

    private const string StoreId = "5353535353535353535353535353535a";
    private const string ContainerId = "5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a";
    private const string TellingBucket = "the-harrisons-medical-scans";
    private const string TellingAccount = "harrisonsfamily";
    private const string TellingContainer = "medical-scans";
    private const string TellingPrefix = "harrison-laptop/scans";
    private const string PlantedKeyId = "AKIAPLANTEDKEYID0001";
    private const string PlantedSecret = "planted-secret-access-key-never-to-travel";

    [TestMethod]
    public async Task ExportDiagnostics_AnObjectStoresAddress_TravelsByItsClass_AndItsNamesOnlyAsIdentifiers()
    {
        // A store that will not answer is a question a bundle is sent to have
        // answered, and where the store is and how it is reached is most of
        // the answer. A bucket's or an account's name is chosen by a person
        // and, at a public service, unique the world over: it travels only as
        // an identifier that two bundles can match and neither spells.
        await using var runtime = await StartAsync(stores: true);
        runtime.DestinationCredentials.Save(StoreId, new Storage.S3.S3Credentials(PlantedKeyId, PlantedSecret));

        var text = Open(await ExportAsync(runtime, includePaths: false))["configuration.json"];

        using var configuration = JsonDocument.Parse(text);
        var cloud = DestinationNamed(configuration, "cloud");
        Assert.AreEqual("eu-west-2", cloud.GetProperty("region").GetString());
        Assert.AreEqual("virtual-host", cloud.GetProperty("addressing").GetString());
        Assert.AreEqual(Identifier("bucket", TellingBucket), cloud.GetProperty("bucket").GetString());
        Assert.AreNotEqual(TellingPrefix, cloud.GetProperty("prefix").GetString(), "a prefix travelled without the person's opt-in to paths");
        Assert.IsTrue(cloud.GetProperty("credential_stored").GetBoolean());
        Assert.AreEqual("access-key", cloud.GetProperty("credential_kind").GetString());
        Assert.AreEqual(JsonValueKind.Null, cloud.GetProperty("credential_expires").ValueKind);

        var container = DestinationNamed(configuration, "container");
        Assert.AreEqual(Identifier("account", TellingAccount), container.GetProperty("account").GetString());
        Assert.AreEqual(Identifier("container", TellingContainer), container.GetProperty("container").GetString());
        Assert.IsFalse(container.GetProperty("credential_stored").GetBoolean(), "a container the service holds no credential for");
        Assert.AreEqual(JsonValueKind.Null, container.GetProperty("credential_kind").ValueKind);

        var vault = DestinationNamed(configuration, "vault");
        Assert.AreEqual(JsonValueKind.Null, vault.GetProperty("bucket").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, vault.GetProperty("credential_stored").ValueKind, "a local path signs nothing, and lacks nothing");

        foreach (var planted in new[] { TellingBucket, TellingAccount, TellingContainer, TellingPrefix, PlantedKeyId, PlantedSecret })
        {
            Assert.DoesNotContain(planted, text, StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task ExportDiagnostics_AContainersSignature_SaysItsKindAndWhenItLapses_NeverItself()
    {
        // A lapsed signature is the commonest reason a container stops
        // answering; when it lapses is what the token states, and travels.
        const string PlantedSignatureValue = "cGxhbnRlZC1zaWduYXR1cmUtdmFsdWU";
        await using var runtime = await StartAsync(stores: true);
        runtime.DestinationCredentials.Save(
            ContainerId,
            Storage.AzureBlob.AzureBlobCredentials.SharedAccessSignature(
                $"sv=2022-11-02&sr=c&sp=racwdl&se=2027-01-02T03:04:05Z&sig={PlantedSignatureValue}"));

        var text = Open(await ExportAsync(runtime, includePaths: true))["configuration.json"];

        using var configuration = JsonDocument.Parse(text);
        var container = DestinationNamed(configuration, "container");
        Assert.IsTrue(container.GetProperty("credential_stored").GetBoolean());
        Assert.AreEqual("sas", container.GetProperty("credential_kind").GetString());
        Assert.AreEqual("2027-01-02T03:04:05Z", container.GetProperty("credential_expires").GetString());
        Assert.DoesNotContain(PlantedSignatureValue, text, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ExportDiagnostics_WithPaths_CarriesAStoresPrefix_AndStillNotItsNames()
    {
        await using var runtime = await StartAsync(stores: true);

        var text = Open(await ExportAsync(runtime, includePaths: true))["configuration.json"];

        using var configuration = JsonDocument.Parse(text);
        Assert.AreEqual(TellingPrefix, DestinationNamed(configuration, "cloud").GetProperty("prefix").GetString());
        Assert.AreEqual(Identifier("bucket", TellingBucket), DestinationNamed(configuration, "cloud").GetProperty("bucket").GetString());
        foreach (var planted in new[] { TellingBucket, TellingAccount, TellingContainer })
        {
            Assert.DoesNotContain(planted, text, StringComparison.Ordinal, "the opt-in is to paths, not to correlation");
        }
    }

    /// <summary>A name as the bundle carries it: its digest, shortened as an identifier is.</summary>
    private static string Identifier(string kind, string name) =>
        $"{kind}#{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8]}";

    private static JsonElement DestinationNamed(JsonDocument configuration, string name) =>
        configuration.RootElement.GetProperty("destinations").EnumerateArray()
            .Single(destination => destination.GetProperty("name").GetString() == name);

    [TestMethod]
    public async Task ExportDiagnostics_OnAServiceWithoutLogging_IsStillBuiltAndSaysItHoldsNoLog()
    {
        await using var runtime = await StartAsync(withLogging: false);

        var bundle = await ExportAsync(runtime, includePaths: false);
        var entries = Open(bundle);

        // Configuration, status, notices and jobs answer most questions on
        // their own; refusing them because the log is missing would be the
        // wrong kind of strict.
        CollectionAssert.AreEquivalent(ExpectedEntries, entries.Keys.ToArray());
        Assert.AreEqual(0, bundle.LogRecords);
        Assert.Contains("logging", entries["log.txt"], StringComparison.OrdinalIgnoreCase);
        Assert.AreEqual(DiagnosticBundle.NoLog, entries["log.txt"].TrimEnd());
        Assert.Contains("docs", entries["configuration.json"], StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ExportDiagnostics_ALogLargerThanAFrameCarries_KeepsTheNewestAndSaysWhatItLeftOut()
    {
        await using var runtime = await StartAsync(ringCapacity: 16_384, durable: false);

        // Labels cross every rendering as written, so these lines reach the
        // bundle at full size, and random hex compresses poorly enough that
        // ten thousand of them cannot fit.
#pragma warning disable CA1848, CA1873, CA2254 // Filler records; the bundle's size is what is under test.
        var log = _logging!.Factory.CreateLogger("FallbackPlan.Test");
        for (var index = 0; index < 10_000; index++)
        {
            log.Log(
                LogLevel.Information, new EventId(4244), "filler {Index} {Noise}",
                index, LogLabel.Of(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(600))));
        }
#pragma warning restore CA1848, CA1873, CA2254

        var bundle = await ExportAsync(runtime, includePaths: false);
        var entries = Open(bundle);

        Assert.IsLessThanOrEqualTo(
            DiagnosticBundleResult.MaximumContentBytes, Convert.FromBase64String(bundle.ContentBase64).Length);
        Assert.IsGreaterThan(0, bundle.LogRecordsLeftOut);
        Assert.StartsWith(DiagnosticBundle.LeftOutLine(bundle.LogRecordsLeftOut), entries["log.txt"], StringComparison.Ordinal);
        Assert.Contains("filler 9999 ", entries["log.txt"], StringComparison.Ordinal);
        Assert.DoesNotContain("filler 0 ", entries["log.txt"], StringComparison.Ordinal);

        using var manifest = JsonDocument.Parse(entries["manifest.json"]);
        Assert.AreEqual(bundle.LogRecordsLeftOut, manifest.RootElement.GetProperty("log_records_left_out").GetInt32());

        // The verb says what the bundle left out where it says what it wrote.
        await using var listener = LocalServiceListener.Start(
            new ServiceCommandHandler(runtime, RemoteBindingState.Off), _harness.StateDirectory);
        Directory.CreateDirectory(_harness.WorkPath);
        var file = Path.Combine(_harness.WorkPath, "large.zip");
        var written = await RunCliAsync("diagnostics-export", file, "--state", _harness.StateDirectory);
        Assert.AreEqual(0, written.ExitCode, written.All);
        Assert.ContainsSingle(
            Matching(
                written.Output,
                $"^wrote {Regex.Escape(file)} \\([0-9]+ bytes\\): [0-9]+ log record\\(s\\), [1-9][0-9]* older one\\(s\\) left out; paths left out\\.$"),
            written.All);
    }

    [TestMethod]
    public async Task DiagnosticsExportVerb_AgainstARunningService_WritesTheBundleAndStatesTheOptIn()
    {
        await using var runtime = await StartAsync();
        await MakeHistoryAsync(runtime);
        await using var listener = LocalServiceListener.Start(
            new ServiceCommandHandler(runtime, RemoteBindingState.Off), _harness.StateDirectory);

        Directory.CreateDirectory(_harness.WorkPath);
        var plain = Path.Combine(_harness.WorkPath, "plain.zip");
        var withPaths = Path.Combine(_harness.WorkPath, "with-paths.zip");

        var first = await RunCliAsync("diagnostics-export", plain, "--state", _harness.StateDirectory);
        Assert.AreEqual(0, first.ExitCode, first.All);
        Assert.ContainsSingle(
            Matching(first.Output, $"^wrote {Regex.Escape(plain)} \\([0-9]+ bytes\\): [0-9]+ log record\\(s\\); paths left out\\.$"),
            first.All);
        Assert.IsFalse(ReadManifest(plain).GetProperty("includes_paths").GetBoolean());

        var second = await RunCliAsync(
            "diagnostics-export", withPaths, "--include-paths", "--state", _harness.StateDirectory);
        Assert.AreEqual(0, second.ExitCode, second.All);
        Assert.IsTrue(ReadManifest(withPaths).GetProperty("includes_paths").GetBoolean());

        // The consequence is said where the person typing the flag reads it.
        Assert.ContainsSingle(
            Lines(second.Error).Where(line => line ==
                "This bundle will include plaintext paths: the folders you back up, where your destinations are, the names "
                + "of files in the log, and the text of errors. Path names can say more about a person than the files' "
                + "contents do; send it only to someone you would show those names to."),
            second.All);
        Assert.ContainsSingle(
            Matching(second.Output, $"^wrote {Regex.Escape(withPaths)} \\([0-9]+ bytes\\): [0-9]+ log record\\(s\\); paths included\\.$"),
            second.All);

        // A file already there is somebody's; the verb does not write over it.
        var before = await File.ReadAllBytesAsync(plain);
        var third = await RunCliAsync("diagnostics-export", plain, "--state", _harness.StateDirectory);
        Assert.AreNotEqual(0, third.ExitCode);
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(plain));
    }

    private static string[] Lines(string text) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static IEnumerable<string> Matching(string text, string pattern) =>
        Lines(text).Where(line => Regex.IsMatch(line, pattern));

    private static Task<HostHarness.Invocation> RunCliAsync(params string[] args) =>
        HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            args);

    private static JsonElement ReadManifest(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var stream = archive.GetEntry("manifest.json")!.Open();
        return JsonDocument.Parse(stream).RootElement.Clone();
    }
}
