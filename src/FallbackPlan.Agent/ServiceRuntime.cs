using System.Globalization;
using Bodu;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FallbackPlan.Diagnostics;

namespace FallbackPlan.Agent;

/// <summary>How a service is configured at start-up.</summary>
public sealed record ServiceOptions
{
    /// <summary>The directory holding a staging archive per staging-mode backup set, each under its set id (ADR-0034); a direct-ship set keeps nothing here (ADR-0046).</summary>
    public required string ArchivesRoot { get; init; }

    /// <summary>The state directory whose writer role the service holds.</summary>
    public required string StateDirectory { get; init; }

    /// <summary>How often the scheduler evaluates due-ness.</summary>
    public int PollSeconds { get; init; } = 60;

    /// <summary>
    /// An explicit backup-pool width (1..5), taking precedence over the
    /// configuration's <c>max_concurrent_backups</c> — a host's or a test
    /// harness's knob for a deterministic pool. Null reads the configuration.
    /// </summary>
    public int? MaxConcurrentBackupsOverride { get; init; }

    /// <summary>
    /// How long a preempted run may stay suspended before it self-cancels to
    /// the interruption-safe re-run path (ADR-0047 Amendment 1 rule 5). An
    /// hour when null — a host's or a test harness's knob, deliberately not
    /// configuration: the bound guards the service's own memory and intents.
    /// </summary>
    public TimeSpan? MaxPauseOverride { get; init; }

    /// <summary>
    /// Wraps the store a ship-sink opens per destination — the fault-injection
    /// seam the 04 §5.1 kill sweep runs through the direct-ship path
    /// (destination name, real store) → store the run writes. Null, the
    /// production value, writes the replica directly.
    /// </summary>
    internal Func<string, Storage.Abstractions.IObjectStore, Storage.Abstractions.IObjectStore>?
        ReplicaStoreDecorator { get; init; }

    /// <summary>
    /// Overrides the free-space probe behind the ship-sink's capacity floor
    /// (FR-DEST-010) and a restore's room (FR-RST-003): directory → available
    /// bytes, null meaning "the platform will not say", which is answered as
    /// room. Null, the production value, asks <see cref="DriveInfo"/>.
    /// </summary>
    internal Func<string, long?>? AvailableBytesProbe { get; init; }

    /// <summary>
    /// Overrides the volume-identity probe behind destination placement
    /// (ADR-0051, FR-DEST-017) and the failure-domain comparison
    /// (ADR-0018): path → volume id, null meaning "the platform will not
    /// say". A test harness's knob — a fixture's every path shares one real
    /// volume, which would refuse every fixture set. Null, the production
    /// value, asks the filesystem via the nearest existing ancestor.
    /// </summary>
    internal Func<string, ulong?>? VolumeIdentityOverride { get; init; }

    /// <summary>
    /// Overrides the physical-drive probe behind destination placement
    /// (ADR-0051, ADR-0233 §5): path → the drives its volume lives on, null
    /// meaning they cannot be established. Null, the production value, asks
    /// <see cref="Filesystem.Local.PhysicalDisk"/>, unless
    /// <see cref="VolumeIdentityOverride"/> is set: then each volume it names
    /// is a drive of its own.
    /// </summary>
    internal Func<string, IReadOnlyCollection<string>?>? PhysicalDiskOverride { get; init; }

    /// <summary>
    /// Overrides whether a local destination may be chosen on a volume or
    /// physical drive one of its set's roots lives on (ADR-0051 Amendment 2):
    /// true allows it and says so, false refuses it. A test harness's knob,
    /// so a suite says which build it means rather than inheriting the one it
    /// runs in. Null, the production value, is the build's own answer:
    /// allowed in a Debug build, refused in a Release build.
    /// </summary>
    internal bool? SameDrivePlacementOverride { get; init; }

    /// <summary>
    /// How the mail server's certificate is judged when a warning is sent by
    /// email (ADR-0233 §4). A test harness's knob, for a loopback server whose
    /// certificate no machine trusts. Null, the production value, is this
    /// machine's trust and the server's name.
    /// </summary>
    internal System.Net.Security.RemoteCertificateValidationCallback? EmailCertificateValidation { get; init; }

    /// <summary>
    /// Whether the runtime converts every staging set to ship straight to its
    /// destinations (ADR-0233 §2): at start, and at each pass for one written
    /// into the configuration file by hand. Every runtime the agent starts
    /// over a set does: the service, <c>agent run</c> and each one-shot verb;
    /// <c>agent setup</c> runs before any set exists. Off by
    /// default because the staging code stays until ADR-0233's last slice
    /// removes it, and a runtime a test starts to exercise it must find its
    /// staging sets as it wrote them.
    /// </summary>
    public bool ConvertsStagingSets { get; init; }

    /// <summary>
    /// How many uncovered index deltas make a checkpoint due after a format-5
    /// set's backup (ADR-0097). A test harness's knob, so a suite reaches a
    /// checkpoint in a few backups; null, the production value, is
    /// <see cref="Repository.Index.IndexCheckpointer.DefaultThreshold"/>.
    /// </summary>
    internal int? CheckpointThresholdOverride { get; init; }

    /// <summary>
    /// The bytes a direct-ship run beside a peer alone may keep on this
    /// machine while it sends its blobs on to the set's stores (ADR-0196
    /// Amendment 8). A test harness's knob, so a suite can fill the room with
    /// one blob; null, the production value, is
    /// <see cref="WriteBehindRoom.DefaultCapacityBytes"/>.
    /// </summary>
    internal long? WriteBehindRoomOverride { get; init; }

    /// <summary>
    /// The installation's state directory, where a restore in direct mode
    /// that named none says it is under way (ADR-0172 Amendment 7). A test
    /// harness's knob, so a suite never looks at the machine's; null, the
    /// production value, finds it as every path-less process does
    /// (<see cref="Api.InstallationDefaults.StateDirectoryWithoutMaking"/>).
    /// </summary>
    internal string? InstallationStateDirectoryOverride { get; init; }

    /// <summary>
    /// A test harness's view of the destination-sync ledger: each row as it
    /// is written, so every state a reader could have read — which polling
    /// can only hope to catch. Null, the production value, observes nothing.
    /// </summary>
    internal Action<DestinationSyncRecord>? DestinationSyncObserver { get; init; }

    /// <summary>
    /// Awaited by every backup run the moment it enters Scanning, with the
    /// run's job id and cancellation token: a test harness's way to hold a
    /// run live at a known point, so a test that acts on a running job is not
    /// racing it to the finish. A cancel that lands while it waits takes the
    /// run's own cancellation path. Null, the production value, holds nothing.
    /// </summary>
    internal Func<string, CancellationToken, ValueTask>? EnteredScanning { get; init; }

    /// <summary>
    /// Asked with a restore run's name once the run is under way and before
    /// it writes: a test harness's view of what the service says of a run
    /// while it runs, which no answer and no probe reaches, the room being
    /// measured before the run begins. Null, the production value, observes
    /// nothing.
    /// </summary>
    internal Action<string>? RestoreBegun { get; init; }

    /// <summary>
    /// What says which of a set's folders changed between its backups
    /// (ADR-0188): on Windows the volume's change journal, on Linux the
    /// process's own watch of the sets' folders (ADR-0190), on macOS the
    /// volume's event history (ADR-0191), and elsewhere none, so every backup
    /// walks in full. A test harness gives its own.
    /// </summary>
    internal IChangeJournal? ChangeJournal { get; init; } =
        OperatingSystem.IsWindows() ? new WindowsChangeJournal()
        : OperatingSystem.IsLinux() ? LinuxChangeJournal.Shared
        : OperatingSystem.IsMacOS() ? new MacChangeJournal()
        : null;

    /// <summary>
    /// Wraps the source every backup reads its set's files through: a test
    /// harness's way to make files online-only and their provider fail, which
    /// no runner can (ADR-0193). Null, the production value, reads the device
    /// as it is.
    /// </summary>
    internal Func<Filesystem.IFileSystemSource, Filesystem.IFileSystemSource>? WrapSource { get; init; }

    /// <summary>
    /// Awaited by every backup run of a format-5 set as it begins to
    /// checkpoint its index after the commit (ADR-0097), with the run's job id
    /// and cancellation token: a test harness's way to hold a committed run at
    /// the last thing it does. Null, the production value, holds nothing.
    /// </summary>
    internal Func<string, CancellationToken, ValueTask>? EnteredCheckpointing { get; init; }

    /// <summary>
    /// Called with a set id and a destination name whenever a drill of that
    /// pair joins the one already under way (FR-DRL-003): a test harness's
    /// way to know the join happened before it lets the first drill finish.
    /// Null, the production value, observes nothing.
    /// </summary>
    internal Action<string, string>? DrillJoined { get; init; }

    /// <summary>
    /// Called as a pass's drill phase begins, after its transfers and before
    /// it asks whether a set holds a snapshot, with the token the phase runs
    /// under: a test harness's way to hold the phase where the service's stop
    /// must wait for it (ADR-0049 Amendment 2). Null, the production value,
    /// observes nothing.
    /// </summary>
    internal Action<CancellationToken>? DrillPhaseBegun { get; init; }

    /// <summary>
    /// The clock the byte-rate limits pace on (NFR-PERF-013, ADR-0074) — a
    /// test harness's way to prove a rate by the waits it asked for rather
    /// than by sleeping through them. Null, the production value, paces on
    /// the monotonic clock with real delays.
    /// </summary>
    internal PacingClock? PacingClock { get; init; }

    /// <summary>
    /// What the CPU limit measures (NFR-PERF-013, ADR-0200) — a test harness's
    /// way to state the processor time spent rather than spend it. Null, the
    /// production value, reads this process on this machine.
    /// </summary>
    internal CpuMeter? CpuMeter { get; init; }

    /// <summary>
    /// Where this service's diagnostics go (ADR-0043). Null runs silent,
    /// which is what a test wants and what a host must not leave as its
    /// default.
    /// </summary>
    /// <remarks>
    /// This replaced an <c>Action&lt;string, Exception?&gt;</c> whose only
    /// consumer was the job lane's last-resort catch. That delegate wrote a
    /// bare timestamp to a <c>TextWriter</c> with no level and no category,
    /// so it could not be filtered, could not be read by a client, and could
    /// not be turned down when it was noisy.
    /// </remarks>
    public LoggingComposition? Logging { get; init; }
}

/// <summary>
/// The long-lived service (ADR-0028 §2): sole holder of the state directory
/// and, per backup set, of that set's archive — its staging archive, or a
/// direct-ship set's local metadata store (ADR-0046) — with its writer
/// sequence, its catalogue, its spool (ADR-0034, ADR-0028 amendment).
/// </summary>
/// <remarks>
/// <para>
/// Archives open lazily, one per set on its first use, because opening costs
/// an Argon2id derivation and a many-set hub should pay it per set actually
/// touched, not per set configured. The passphrase is therefore held for the
/// service's lifetime — the ADR-0028 §9 posture, extended from "unlock at
/// start" to "unlock as needed".
/// </para>
/// <para>
/// Each archive's <see cref="WriterSequence"/> exists on its handle and
/// nowhere else. The guard is an in-process lock per archive, which is right
/// for a sequence space owned by this one process; the state-directory lock
/// is what keeps it owned by this one process.
/// </para>
/// </remarks>
public sealed class ServiceRuntime : IAsyncDisposable
{
    /// <summary>
    /// The repository format version a set's archive is created at:
    /// <see cref="Domain.FormatLimits.FormatVersion"/>, the latest this build
    /// can read. It is a property rather than the constant so a suite can
    /// stand an archive up at an older format through the real pipeline —
    /// which is what the digest tier and the upgrade record both need, since
    /// neither has anything to say about a repository already at the latest.
    /// The service never sets it. A value set belongs to the flow that set it
    /// and to the work that flow starts afterwards, so a test sets it before
    /// starting its runtime and runs beside any other: an archive created
    /// anywhere else is still created at the latest.
    /// </summary>
    internal static ushort ArchiveFormatVersion
    {
        get => ArchiveFormatVersionInFlow.Value ?? Domain.FormatLimits.FormatVersion;
        set => ArchiveFormatVersionInFlow.Value = value;
    }

    private static readonly AsyncLocal<ushort?> ArchiveFormatVersionInFlow = new();

    private readonly StateDirectoryLock _writerRole;
    private readonly Dictionary<string, ArchiveHandle> _archives = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _archivesGate = new(1, 1);
    private bool _disposed;

    /// <summary>Cancelled when disposal begins: what runs beside the queue is told to stop.</summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Work started beside the queue that disposal waits for, guarded by <see cref="_backgroundGate"/>.</summary>
    private readonly List<Task> _background = [];
    private readonly Lock _backgroundGate = new();

    /// <summary>Guards <see cref="_configurationFingerprint"/> and <see cref="_configurationRead"/>.</summary>
    private readonly Lock _configurationAnnounced = new();

    /// <summary>The canonical-content hash of the last configuration announced (event 3742).</summary>
    private byte[]? _configurationFingerprint;

    /// <summary>The configuration <see cref="LoadConfiguration"/> last read, against which a changed reading is judged.</summary>
    private ClientConfiguration? _configurationRead;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _setGates =
        new(StringComparer.Ordinal);

    private ServiceRuntime(
        ServiceOptions options,
        StateDirectoryLock writerRole,
        LocalState state,
        JobStateStore jobs)
    {
        Options = options;
        _writerRole = writerRole;
        State = state;
        Jobs = jobs;
        Progress = new ProgressHub();
        BackupPoolWidth = ConfiguredBackupPoolWidth(options);
        PendingChanges = new PendingChangesBoard(this);
        Queue = new JobScheduler(
            Logger(options, typeof(JobScheduler)), BackupPoolWidth, options.MaxPauseOverride);
        GrantRecipient = GrantRecipient.Open(options.StateDirectory);
        WriteCredentials = new WriteCredentialStore(options.StateDirectory);
        DestinationCredentials = new DestinationCredentialStore(options.StateDirectory);
        InstallationCredential = new InstallationCredentialStore(options.StateDirectory);
        ReplicaOwners = ReplicaOwnerStore.Open(options.StateDirectory);
        Pacing = new BackgroundPacing(options.PacingClock ?? PacingClock.System, options.CpuMeter ?? CpuMeter.System);
        Drills = new DrillFlights(options.DrillJoined);
        Stopping = _stopping.Token;
    }

    /// <summary>
    /// Cancelled when the runtime begins to stop (ADR-0049 Amendment 2). A
    /// pass's phases and every drill run beside the queue, so draining it
    /// stops none of them: they run under this, and disposal waits for them.
    /// </summary>
    internal CancellationToken Stopping { get; }

    /// <summary>How much work <see cref="Track"/> keeps now, ended or not: what a long-running service must not let grow.</summary>
    internal int KeptBackgroundWork
    {
        get
        {
            lock (_backgroundGate)
            {
                return _background.Count;
            }
        }
    }

    /// <summary>
    /// Keeps <paramref name="work"/>, started beside the queue, for disposal
    /// to wait for before it lets go of the archives the work reads.
    /// </summary>
    /// <param name="work">The work, which guards its own failures.</param>
    /// <returns><paramref name="work"/>.</returns>
    internal Task Track(Task work)
    {
        lock (_backgroundGate)
        {
            _background.RemoveAll(running => running.IsCompleted);
            _background.Add(work);
        }

        return work;
    }

    /// <summary>How this service was started.</summary>
    public ServiceOptions Options { get; }

    /// <summary>
    /// The width this service's backup pool was built with (ADR-0047). The
    /// configuration may since say otherwise; the pool follows at the next
    /// start, and <c>get_service_settings</c> reports both.
    /// </summary>
    public int BackupPoolWidth { get; }

    /// <summary>A logger for <paramref name="category"/>, or a silent one.</summary>
    private static ILogger Logger(ServiceOptions options, Type category) =>
        options.Logging?.Factory.CreateLogger(category.FullName!) ?? NullLogger.Instance;

    /// <summary>
    /// The backup pool's width (ADR-0047), read once when the service starts
    /// — the workers spawn here, so a configuration change applies at the
    /// next start. A configuration that will not load answers the default:
    /// the pool's width must never be the reason a service refuses to start,
    /// and the load path re-validates loudly everywhere else.
    /// </summary>
    // Internal, not private: the host's startup configuration record
    // (ADR-0049) reports the same width the queue was built with.
    internal static int ConfiguredBackupPoolWidth(ServiceOptions options)
    {
        if (options.MaxConcurrentBackupsOverride is { } width)
        {
            return Math.Clamp(width, 1, 5);
        }

        try
        {
            return Math.Clamp(
                ClientConfiguration.Load(Path.Combine(options.StateDirectory, "config.json"))
                    .EffectiveMaxConcurrentBackups,
                1,
                5);
        }
        catch (ClientStateException)
        {
            return 2;
        }
    }

    /// <summary>A logger for <typeparamref name="T"/>, or a silent one.</summary>
    internal ILogger LoggerFor<T>() => LoggerFor(typeof(T));

    /// <summary>
    /// A logger for a category named by type, for the static classes
    /// <see cref="LoggerFor{T}"/> cannot express.
    /// </summary>
    /// <param name="category">The type whose full name names the category.</param>
    internal ILogger LoggerFor(Type category) =>
        Options.Logging?.Factory.CreateLogger(category.FullName!) ?? NullLogger.Instance;

    /// <summary>Durable local state — device and writer identity.</summary>
    public LocalState State { get; }

    /// <summary>The job journal.</summary>
    public JobStateStore Jobs { get; }

    /// <summary>The per-(set, destination) sync ledger (FR-DEST-004).</summary>
    public DestinationSyncStore DestinationSync { get; private set; } = null!;

    /// <summary>Each staging set's sweep of its own staging archive (FR-VER-009).</summary>
    public StagingSweepStore StagingSweeps { get; private set; } = null!;

    /// <summary>When each destination was first seen and last reached by a probe (ADR-0233 §4).</summary>
    public DestinationContactStore DestinationContacts { get; private set; } = null!;

    /// <summary>What each cloud destination's store was asked, by day (FR-DEST-019, ADR-0111).</summary>
    public StoreRequestLedger StoreRequests { get; private set; } = null!;

    /// <summary>The durable notices ledger (architecture 10 §3.1's third channel).</summary>
    public NoticeStore Notices { get; private set; } = null!;

    /// <summary>The restore runs this service began and has not seen finish (FR-RST-008, ADR-0115).</summary>
    public RestoreRunJournal RestoreRuns { get; private set; } = null!;

    /// <summary>Where progress goes.</summary>
    public ProgressHub Progress { get; }

    /// <summary>What each sync under way has delivered so far, in files (ADR-0088 Amendment 1).</summary>
    public LiveHoldings Holdings { get; } = new();

    /// <summary>What each destination holds of its set's newest backup, at rest (ADR-0088 Amendment 1).</summary>
    public DeliveredFiles Delivered { get; } = new();

    /// <summary>What each peer declared holding at the end of a push, for a staging archive a pass is to retire (ADR-0233 §2).</summary>
    internal PeerDeclarations PeerDeclarations { get; } = new();

    /// <summary>What is running and what is waiting.</summary>
    public JobScheduler Queue { get; }

    /// <summary>
    /// Serialises backup enqueues (ADR-0027 §1 via ADR-0047 Amendment 3):
    /// the already-running check, the journal begin and the queue insert
    /// must be one atomic step, or two triggers arriving together — a
    /// manual click racing the upsert's first backup, two clicks, a click
    /// racing the pass — both pass the check and the set runs twice over
    /// one spool directory.
    /// </summary>
    internal object BackupEnqueueGate { get; } = new();

    /// <summary>
    /// Each set's settings generation, and which a completed run captured
    /// (FR-SVC-009, ADR-0038 Amendment 2): what decides whether a run may
    /// resolve the set-changed notice and whether a rescan may raise it.
    /// </summary>
    internal SetSettingsGenerations SetSettings { get; } = new();

    /// <summary>
    /// How many changed files each set's next backup will take, as last
    /// counted (ADR-0192): what a set's status reads.
    /// </summary>
    internal PendingChangesBoard PendingChanges { get; }

    /// <summary>The open restore sources (ADR-0041).</summary>
    internal RestoreSourceRegistry RestoreSources { get; } = new();

    /// <summary>The restore drills under way, one per (set, destination) pair (FR-DRL-003).</summary>
    internal DrillFlights Drills { get; }

    /// <summary>
    /// The byte-rate limiters background work is paced through (NFR-PERF-013,
    /// ADR-0074): one per limited destination and one for source reads, each
    /// shared by every background job its limit governs.
    /// </summary>
    internal BackgroundPacing Pacing { get; }

    /// <summary>The service's envelope recipient keypair (ADR-0042 §4).</summary>
    internal GrantRecipient GrantRecipient { get; }

    /// <summary>The per-set write credentials this service holds (ADR-0042 §5).</summary>
    internal WriteCredentialStore WriteCredentials { get; }

    /// <summary>The credentials this service authorises object-store destinations' requests with (ADR-0091, ADR-0093).</summary>
    internal DestinationCredentialStore DestinationCredentials { get; }

    /// <summary>
    /// Which peer each replica stored here belongs to (peer-protocol 05 §2).
    /// </summary>
    /// <remarks>
    /// The runtime's, and the one instance in the process: the remote
    /// binding borrows it rather than opening its own, because the
    /// attribution the retrieval gate consults and the attribution the
    /// operator re-points (ADR-0053 §3) must be the same object. Two stores
    /// over one file would each write the whole file from its own picture,
    /// and the override would be undone by the next offer the listener
    /// recorded.
    /// </remarks>
    public ReplicaOwnerStore ReplicaOwners { get; }

    /// <summary>
    /// What first-run setup provisioned, from which every set's archive —
    /// staging, or a direct-ship set's metadata store — is created
    /// (ADR-0044 §2).
    /// </summary>
    internal InstallationCredentialStore InstallationCredential { get; }

    /// <summary>
    /// Whether this installation has a passphrase behind it — the state
    /// <c>describe_service</c> reports so a client knows to run setup
    /// (FR-SVC-011).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A set provisioned the older per-set way counts. An installation that
    /// predates ADR-0044 is already working, and telling it to set itself up
    /// would offer a ceremony whose only possible outcome is a second,
    /// unrelated derivation root.
    /// </para>
    /// <para>
    /// <b>A configuration that will not load is not an answer of "no".</b>
    /// This is read by <c>describe_service</c>, which is the first thing a
    /// console asks and the verb that decides whether it can talk to this
    /// service at all — so a typo in <c>config.json</c> must not take it
    /// down, and must certainly not present a set-up installation with a
    /// ceremony that would mint it a second root. The installation credential
    /// is a file on disk and answers without the configuration; the per-set
    /// fallback is what needs the set list, and it simply does not get
    /// consulted when the list cannot be read.
    /// </para>
    /// </remarks>
    public bool IsSetUp
    {
        get
        {
            if (InstallationCredential.Holds)
            {
                return true;
            }

            try
            {
                return Configuration.BackupSets.Any(set => WriteCredentials.Holds(set.Id));
            }
            catch (ClientStateException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// How far first-run setup has got: <c>setup_required</c> or
    /// <c>ready</c> (FR-SVC-011).
    /// </summary>
    /// <remarks>
    /// Two states, because "has a passphrase" and "is finished" are the same
    /// thing: the passphrase is the whole recovery credential (ADR-0060),
    /// and nothing else has to be produced or saved for the ceremony to be
    /// complete. There was a third, <c>kit_required</c>, while the ceremony
    /// ended with a saved recovery kit; it went with the kit.
    /// </remarks>
    public string SetupState => IsSetUp ? "ready" : "setup_required";

    /// <summary>
    /// The volume a path sits on, or null when the platform will not say —
    /// consulted via the nearest existing ancestor, so a destination
    /// directory that is not created yet still answers for where it would
    /// land. One probe for the failure-domain comparison (ADR-0018) and the
    /// placement condition (ADR-0051), so status and choosing cannot
    /// disagree about what shares a drive.
    /// </summary>
    internal Func<string, ulong?> VolumeIdOf => Options.VolumeIdentityOverride ?? DefaultVolumeIdOf;

    /// <summary>The physical disks behind a path's volume, or null where they cannot be established (ADR-0051, ADR-0233 §5).</summary>
    /// <remarks>
    /// A harness that overrides the volume probe and not this one has every
    /// fixture path on one real disk too: each volume it names is taken as a
    /// disk of its own, or the pretended volumes would share a drive.
    /// </remarks>
    internal Func<string, IReadOnlyCollection<string>?> DiskIdOf =>
        Options.PhysicalDiskOverride
        ?? (Options.VolumeIdentityOverride is { } volumes
            ? path => volumes(path) is { } volume ? [string.Create(CultureInfo.InvariantCulture, $"volume-{volume}")] : null
            : Filesystem.Local.PhysicalDisk.Identify);

    /// <summary>
    /// Whether choosing a local destination on a root's volume or drive is
    /// allowed, and said, rather than refused (ADR-0051 Amendment 2). It
    /// relaxes the choosing only: <see cref="VolumeIdOf"/> still answers
    /// truly, so status and the draft's durability warning are unchanged.
    /// </summary>
    internal bool AllowsSameDrivePlacement =>
        Options.SameDrivePlacementOverride ?? BuildConfiguration.AllowsSameDrivePlacement;

    /// <summary>
    /// How a restore asks this machine about room (FR-RST-003, ADR-0083): the
    /// free-space probe the destination floor asks, and the volume identity
    /// placement asks, so a restore and placement agree on what shares a
    /// drive. The working space is where the service's runs keep their
    /// parts, since every file a run here restores is assembled in one
    /// (ADR-0129, ADR-0131).
    /// </summary>
    internal Restore.RestoreSpaceProbe RestoreSpaceProbe => new()
    {
        AvailableBytes = Options.AvailableBytesProbe ?? Restore.RestoreSpaceProbe.PlatformAvailableBytes,
        VolumeOf = VolumeIdOf,
        WorkingDirectory = RestorePartsRoot,
    };

    private static ulong? DefaultVolumeIdOf(string path)
    {
        var current = Path.GetFullPath(path);
        while (current is not null && !Directory.Exists(current) && !File.Exists(current))
        {
            current = Path.GetDirectoryName(current);
        }

        return current is not null && Filesystem.Local.LocalFileSystemSource.TryStat(current, out var stat)
            ? stat.Device
            : null;
    }

    /// <summary>The throwaway per-source catalogue root, purged at start.</summary>
    internal string RestoreCacheRoot => Path.Combine(Options.StateDirectory, "restore-cache");

    /// <summary>
    /// Whether the service has begun stopping: its disposal has started, or
    /// its queue has stopped taking work. A check that ends in a cancellation
    /// or a disposed object asks this before it says anything, because only a
    /// stop makes those endings mean nothing (ADR-0054 Amendment 4).
    /// </summary>
    internal bool IsStopping => Volatile.Read(ref _disposed) || Queue.HasStopped;

    /// <summary>Where persisted restore receipts land (FR-RST-004).</summary>
    internal string ReceiptsRoot => Path.Combine(Options.StateDirectory, "receipts");

    /// <summary>Where each restore run keeps the parts of the files it was cut short in (ADR-0129).</summary>
    internal string RestorePartsRoot => RestoreParts.RootUnder(Options.StateDirectory);

    /// <summary>
    /// Whether a restore of <paramref name="set"/> is under way: one this
    /// service runs (ADR-0172 Amendment 3), or one in direct mode of the
    /// set's repository that says so in this service's state directory
    /// (ADR-0172 Amendment 6) or, where this service runs on a state
    /// directory of its own, in the installation's (ADR-0172 Amendment 7).
    /// Asked before a retention pass collects, a sync drops at a destination
    /// or a peer is instructed.
    /// </summary>
    /// <param name="set">The set.</param>
    /// <param name="archive">The set's archive, whose repository a restore in direct mode is said by.</param>
    /// <returns>Whether one is.</returns>
    internal bool RestoreUnderWayOf(BackupSetConfiguration set, ArchiveHandle archive)
    {
        var repository = archive.Repository.RepositoryId;
        return RestoreRuns.IsUnderWayFor(set.Name)
            || RestoresUnderWay.AnyFor(Options.StateDirectory, repository)
            || (InstallationStateDirectoryBesideOwn() is { } installation && UnderWayIn(installation, repository));
    }

    /// <summary>
    /// The installation's state directory where it stands and is not this
    /// service's own; null otherwise. Looking makes nothing.
    /// </summary>
    private string? InstallationStateDirectoryBesideOwn()
    {
        var installation = Options.InstallationStateDirectoryOverride ?? Api.InstallationDefaults.StateDirectoryWithoutMaking;
        static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Directory.Exists(installation)
            && !string.Equals(Full(installation), Full(Options.StateDirectory), StringComparison.OrdinalIgnoreCase)
                ? installation
                : null;
    }

    /// <summary>
    /// Whether a restore in direct mode of <paramref name="repository"/> says
    /// it is under way in <paramref name="stateDirectory"/>, which is not this
    /// service's own: one this process may not read holds nothing it can see,
    /// and a pass goes ahead rather than fail over it.
    /// </summary>
    private static bool UnderWayIn(string stateDirectory, RepositoryId repository)
    {
        try
        {
            return RestoresUnderWay.AnyFor(stateDirectory, repository);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>This device's writer identity — one per device, shared by every archive it writes.</summary>
    public WriterId Writer => WriterId.FromBytes(State.WriterId);

    /// <summary>Where the client configuration lives.</summary>
    public string ConfigurationPath => Path.Combine(Options.StateDirectory, "config.json");

    /// <summary>The current configuration, re-read so an edit takes effect without a restart.</summary>
    /// <remarks>
    /// Deliberately unlogged. This re-reads on every access, which is what
    /// makes an edit take effect without a restart — and is also why a record
    /// here would be a record several times a pass, turning "the configuration
    /// was loaded" from a fact into noise. The load that is worth a line is
    /// the one a person can point at: <see cref="LoadConfiguration"/>, called
    /// when the service starts and when an edit is applied.
    /// </remarks>
    public ClientConfiguration Configuration => ClientConfiguration.Load(ConfigurationPath);

    /// <summary>
    /// Reads the configuration through the logged path: every read leaves its
    /// Debug record, and the first read — or one whose content differs from
    /// the last — is announced at Information (event 3742).
    /// </summary>
    /// <remarks>
    /// The scheduler reads through here every pass, so the announcement has
    /// to be change-detected rather than unconditional: unconditional, the
    /// one message was 98% of a real installation's Information tier, saying
    /// each time that nothing had happened. The runtime is the right holder
    /// of the memory because <see cref="ClientConfiguration.Load"/> is a pure
    /// function of the file and must stay one. The fingerprint is of the
    /// canonical export rather than the raw bytes, so reformatting the file
    /// is not an event but changing what it says is.
    /// </remarks>
    /// <exception cref="ClientStateException">The file is invalid — the message names the defect.</exception>
    public ClientConfiguration LoadConfiguration()
    {
        var configuration = ClientConfiguration.Load(ConfigurationPath, LoggerFor<ClientConfiguration>());

        var fingerprint = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(configuration.ExportJson()));
        ClientConfiguration? before;
        lock (_configurationAnnounced)
        {
            if (_configurationFingerprint is { } seen && fingerprint.AsSpan().SequenceEqual(seen))
            {
                return configuration;
            }

            _configurationFingerprint = fingerprint;
            before = _configurationRead;
            _configurationRead = configuration;
        }

        if (before is not null)
        {
            LetGoOfWhatNoSetNames(before, configuration);
        }

        var announce = LoggerFor<ServiceRuntime>();
        Log.ConfigurationChanged(
            announce,
            configuration.SchemaVersion,
            configuration.BackupSets.Count,
            configuration.Destinations.Count);
        return configuration;
    }

    /// <summary>
    /// Lets go of what <paramref name="before"/>'s sets kept to tell a backup
    /// what changed and <paramref name="after"/>'s no longer need: the
    /// journal's watch of each folder no set names now, and the places kept
    /// for a set no longer configured (ADR-0190 Amendment 2). A set removed
    /// from the file by hand, or edited there, is let go of as the service's
    /// own commands let go of one; letting go of what they already let go of
    /// lets go of nothing.
    /// </summary>
    private void LetGoOfWhatNoSetNames(ClientConfiguration before, ClientConfiguration after)
    {
        var named = ChangeHints.FoldersOf(after.BackupSets);
        var stillNamed = new HashSet<string>(named, StringComparer.Ordinal);
        IReadOnlyCollection<string> gone =
            [.. ChangeHints.FoldersOf(before.BackupSets).Where(folder => !stillNamed.Contains(folder)).Distinct(StringComparer.Ordinal)];
        if (gone.Count > 0)
        {
            Options.ChangeJournal?.LetGo(gone, named);
        }

        try
        {
            new JournalPlaceStore(Options.StateDirectory).LetGoOfAllBut(after.BackupSets.Select(set => set.Id));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The per-set exclusion between a destructive retention apply and a
    /// running sync (ADR-0029 Amendment 2). The transfer lane was justified
    /// by "fan-out reads sealed, immutable objects"; the staging trim made
    /// staging mutable, so the two operations that can now disagree about
    /// one set's objects — a trim that verified a replica holds a blob, and
    /// a convergence that is about to drop that blob there — serialise on
    /// this gate. Fan-out waits (a retention pass is minutes); a retention
    /// apply tries and defers, because a first sync can run for hours and
    /// the writer lane must never stall behind it.
    /// </summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    public SemaphoreSlim SetGate(string setId)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(setId);
        return _setGates.GetOrAdd(setId, _ => new SemaphoreSlim(1, 1));
    }

    /// <summary>The directory holding one set's staging archive.</summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    public string ArchivePath(string setId) => Path.Combine(Options.ArchivesRoot, setId);

    /// <summary>
    /// The directory holding a direct-ship set's metadata store (ADR-0046):
    /// descriptor, keys, journal, index, snapshots — never blob content.
    /// </summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    public string SetMetadataPath(string setId) => Path.Combine(Options.StateDirectory, "sets", setId);

    /// <summary>
    /// The directory a set's repository is actually read and written at: its
    /// metadata store when it publishes directly, its staging archive
    /// otherwise (ADR-0046). One name for the mapping, because a caller that
    /// spelled it a second time and got it wrong would write into a
    /// repository nothing opens.
    /// </summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    public string SetStorePath(string setId) =>
        FindConfiguredSet(setId)?.DirectShip == true ? SetMetadataPath(setId) : ArchivePath(setId);

    /// <summary>
    /// Whether a set's archive exists on disk yet — its staging archive, or
    /// a direct-ship set's metadata store (ADR-0046); which of the two also
    /// decides which mode <see cref="ArchiveForAsync(BackupSetConfiguration, CancellationToken)"/> opens.
    /// </summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    public bool ArchiveExists(string setId) =>
        File.Exists(Path.Combine(ArchivePath(setId), RepositoryLifecycle.DescriptorKey.Value))
        || File.Exists(Path.Combine(SetMetadataPath(setId), RepositoryLifecycle.DescriptorKey.Value));

    /// <summary>
    /// Takes the writer role. No archive opens here: each set's archive —
    /// its staging archive, or a direct-ship set's metadata store — opens,
    /// or is created, on first use, so start-up cost does
    /// not scale with sets configured. Failure to take the role is refused
    /// with the holder named — never worked around (FR-SVC-002).
    /// </summary>
    /// <param name="options">How to start.</param>
    /// <param name="cancellationToken">Cancels start-up.</param>
    /// <returns>The running service.</returns>
    public static ValueTask<ServiceRuntime> StartAsync(ServiceOptions options, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var writerRole = StateDirectoryLock.Acquire(options.StateDirectory, StateDirectoryLock.ServiceRole);
        try
        {
            var state = LocalState.LoadOrCreate(options.StateDirectory);
            var jobs = JobStateStore.Open(options.StateDirectory);
            var notices = NoticeStore.Open(options.StateDirectory, Logger(options, typeof(NoticeStore)));

            // The journal's own crash leftovers (ADR-0049): rows a previous
            // process left mid-run would otherwise claim to be running for
            // ever — the queue that owned them died with that process. Safe
            // exactly here, because the writer role acquired above means no
            // other live process owns any of them. Not silent: somebody's
            // 3 a.m. run was interrupted, and that is a notice at breakfast.
            var nowMs = (ulong)DateTimeOffset.Now.ToUnixTimeMilliseconds();
            var settled = jobs.SettleUnfinished(
                nowMs, "interrupted — the service stopped while this run was live; it retries on the next pass");
            if (settled.Count > 0)
            {
                notices.Raise(
                    "jobs-interrupted",
                    $"{settled.Count} backup run(s) were interrupted by a service stop and will retry on the next pass.",
                    nowMs);
            }

            // Restore runs a previous process began and never saw finish
            // (ADR-0115): one cut short with the machine ended before it could
            // say so, so it is said here, and once acknowledged not again.
            var restoreRuns = RestoreRunJournal.Open(options.StateDirectory);
            foreach (var run in restoreRuns.Runs)
            {
                notices.RaiseUnlessAcknowledged(
                    UnfinishedRestoreNotice.KeyOf(run.Run), UnfinishedRestoreNotice.MessageOf(run), nowMs);
            }

            RestoreParts.Sweep(RestoreParts.RootUnder(options.StateDirectory), restoreRuns.Runs.Select(run => run.Run));

            // Crash leftovers: per-source catalogue caches are worthless
            // without their (gone) handles, and a failed purge is only noise.
            try
            {
                var restoreCache = Path.Combine(options.StateDirectory, "restore-cache");
                if (Directory.Exists(restoreCache))
                {
                    Directory.Delete(restoreCache, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            // Peer receipts are filed one per exchange at both ends and bound
            // themselves as they are written (NFR-OPS-008). This is what
            // reaches a pair that has stopped filing — a set deleted, a
            // pairing ended, a peer gone — and a pile a build without a bound
            // left behind. Names only, so it costs a listing; a failure is
            // housekeeping's, never a reason a service will not start.
            try
            {
                var now = DateTimeOffset.UtcNow;
                var deletions = Protocol.DeletionReceiptStore.Open(options.StateDirectory).Sweep(now);
                var replications = Protocol.ReplicationReceiptStore.Open(options.StateDirectory).Sweep(now);
                if (deletions + replications > 0)
                {
                    var log = Logger(options, typeof(ServiceRuntime));
                    Log.ReceiptsSwept(log, deletions, replications);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            // A set removed from the configuration file by hand, which the
            // service never saw deleted, leaves the places its last backup
            // kept, naming a backup no set holds (ADR-0188 Amendment 1). A
            // configuration that will not load lets nothing go. What it
            // names is what the first pass's reading is judged against, so
            // a set removed between the start and that pass is let go of by
            // it (ADR-0190 Amendment 2).
            ClientConfiguration? started = null;
            try
            {
                started = ClientConfiguration.Load(Path.Combine(options.StateDirectory, "config.json"));

                // No run is live and no archive open yet, so a staging set is
                // converted here by saving the configuration alone; its next
                // open migrates it, and the first pass seeds it.
                if (options.ConvertsStagingSets)
                {
                    started = StagingConversion.Convert(
                        Path.Combine(options.StateDirectory, "config.json"),
                        started,
                        _ => false,
                        Logger(options, typeof(ServiceRuntime))).Configuration;
                }

                new JournalPlaceStore(options.StateDirectory).LetGoOfAllBut(started.BackupSets.Select(set => set.Id));
            }
            catch (Exception exception) when (exception is ClientStateException or IOException or UnauthorizedAccessException)
            {
            }

            return ValueTask.FromResult(
                new ServiceRuntime(options, writerRole, state, jobs)
                {
                    _configurationRead = started,
                    DestinationSync = DestinationSyncStore.Open(options.StateDirectory, options.DestinationSyncObserver),
                    StagingSweeps = StagingSweepStore.Open(options.StateDirectory),
                    DestinationContacts = DestinationContactStore.Open(options.StateDirectory),
                    StoreRequests = StoreRequestLedger.Open(options.StateDirectory),
                    Notices = notices,
                    RestoreRuns = restoreRuns,
                });
        }
        catch
        {
            writerRole.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The set's archive, opened on first use — its staging archive, or a
    /// direct-ship set's metadata store fronted by the ship sink (ADR-0046)
    /// — and created on first backup, because neither is something anybody
    /// runs `init` for (ADR-0034 §1).
    /// </summary>
    /// <param name="set">The set whose archive to resolve.</param>
    /// <param name="cancellationToken">Cancels an open or create.</param>
    /// <returns>The archive, held open by the runtime until disposal.</returns>
    /// <exception cref="RepositoryOpenException">The archive on disk refused to open, or no credential this service holds opens it.</exception>
    public async ValueTask<ArchiveHandle> ArchiveForAsync(
        BackupSetConfiguration set, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(set);
        return await ArchiveForAsync(set.Id, createIfMissing: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A set's archive — staging or direct-ship metadata store — when it
    /// already exists on disk; null when the set has never been backed up. Read paths use this so that listing
    /// snapshots never mints an empty archive as a side effect.
    /// </summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    /// <param name="cancellationToken">Cancels an open.</param>
    /// <returns>The archive, or null when none exists.</returns>
    public async ValueTask<ArchiveHandle?> ExistingArchiveAsync(string setId, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(setId);
        return ArchiveExists(setId)
            ? await ArchiveForAsync(setId, createIfMissing: false, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// Whether a set's archive holds a snapshot of it, which is what gives a
    /// destination something to hold: the pass copies, sweeps and drills only
    /// such a set (ADR-0054 Amendment 5). The archive exists from the moment
    /// the set's first backup starts, and stays when that backup ends before
    /// it commits, so its existence is not enough.
    /// </summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    /// <param name="cancellationToken">Cancels an open.</param>
    /// <returns>
    /// False when the set has no archive or its archive lists no snapshot of
    /// it. True when the archive will not open either: whatever opens it next
    /// meets the fault and reports it, as it did before this was asked.
    /// </returns>
    internal async ValueTask<bool> HasSnapshotAsync(string setId, CancellationToken cancellationToken)
    {
        if (!ArchiveExists(setId))
        {
            return false;
        }

        try
        {
            var archive = await ArchiveForAsync(setId, createIfMissing: false, cancellationToken).ConfigureAwait(false);
            using var catalogue = archive.OpenReadCatalogue();
            var id = Convert.FromHexString(setId);
            return catalogue.EnumerateSnapshots().Any(row => row.BackupSetId.Span.SequenceEqual(id));
        }
        catch (Exception exception) when (
            exception is RepositoryOpenException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Every configured set whose archive exists on disk — staging or
    /// direct-ship — with the archive open — the enumeration behind snapshots, status, verify and check.
    /// </summary>
    /// <param name="cancellationToken">Cancels the opens.</param>
    /// <returns>Pairs of set and open archive, in configuration order.</returns>
    public async ValueTask<IReadOnlyList<(BackupSetConfiguration Set, ArchiveHandle Archive)>> ExistingArchivesAsync(
        CancellationToken cancellationToken)
    {
        var result = new List<(BackupSetConfiguration, ArchiveHandle)>();
        foreach (var set in Configuration.BackupSets)
        {
            if (await ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false) is { } archive)
            {
                result.Add((set, archive));
            }
        }

        return result;
    }

    /// <summary>
    /// Copies a staging archive's metadata — everything except blob content
    /// and the lifecycle objects that never leave staging — into a
    /// direct-ship set's metadata store, once, at the first open after the
    /// flip (ADR-0046). Idempotent: every put is if-absent.
    /// </summary>
    /// <remarks>
    /// A set that names no local path keeps its folder trees here too
    /// (ADR-0232 §1). Its staging archive holds every tree it wrote, so they
    /// come with the metadata (ADR-0196 Amendment 4).
    /// </remarks>
    private async ValueTask MigrateStagingMetadataAsync(
        string setId, LocalFileSystemObjectStore metadata, CancellationToken cancellationToken)
    {
        var keepsTrees = FindConfiguredSet(setId) is { } set
            && DestinationShipSink.NamesNoLocalPath(Configuration, set);
        _ = await CopyBackAsync(
            new LocalFileSystemObjectStore(ArchivePath(setId), LoggerFor<LocalFileSystemObjectStore>()),
            metadata,
            keepsTrees ? key => key.StartsWith("blobs/meta/", StringComparison.Ordinal) : null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies a repository's metadata — everything except blob content and
    /// the lifecycle objects that never leave the writer's side — from one
    /// store into a direct-ship set's metadata store. The staging migration
    /// (ADR-0046) and archive adoption (ADR-0061) are the same copy from
    /// different sources. Idempotent: every put is if-absent.
    /// </summary>
    internal static async ValueTask CopyMetadataAsync(
        Storage.Abstractions.IObjectStore from, LocalFileSystemObjectStore metadata, CancellationToken cancellationToken) =>
        _ = await CopyBackAsync(from, metadata, admitBlob: null, cancellationToken).ConfigureAwait(false);

    /// <summary>What a copy-back moved: objects and bytes, for the notice and the log.</summary>
    internal readonly record struct CopiedBack(long Objects, long Bytes);

    /// <summary>
    /// Copies what <paramref name="from"/> holds and <paramref name="to"/>
    /// lacks, if-absent, in publication order: the descriptor, the blobs
    /// admitted, the journal and index, everything else, and the snapshot
    /// manifests last — so an interrupted copy never leaves a manifest in
    /// place without the blobs it references, and an archive never lists
    /// history it cannot restore (FR-GC-009,
    /// [ADR-0062 Amendment 2](../../docs/adr/0062-the-destination-is-the-rollback-witness.md)).
    /// Tombstones and leases are the writer's own and never travel.
    /// </summary>
    /// <param name="from">The destination's copy, the newer one.</param>
    /// <param name="to">The set's own store — a metadata store or a staging archive.</param>
    /// <param name="admitBlob">Which blob keys travel; null admits none, which is the metadata-only copy.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <returns>What was copied.</returns>
    internal static async ValueTask<CopiedBack> CopyBackAsync(
        Storage.Abstractions.IObjectStore from, Storage.Abstractions.IObjectStore to,
        Func<string, bool>? admitBlob, CancellationToken cancellationToken)
    {
        // Listed once and bucketed, because a store lists in key order, which
        // is not this order, and the order here is a correctness property,
        // not a preference.
        var phases = new List<Storage.Abstractions.ObjectEntry>[CopyBackPhases.Length + 1];
        for (var index = 0; index < phases.Length; index++)
        {
            phases[index] = [];
        }

        await foreach (var entry in from.ListAsync(
            Storage.Abstractions.ObjectPrefix.All, Storage.Abstractions.ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            var key = entry.Key.Value;
            if (key.StartsWith("tombstones/", StringComparison.Ordinal)
                || key.StartsWith("leases/", StringComparison.Ordinal))
            {
                continue;
            }

            if (key.StartsWith("blobs/", StringComparison.Ordinal) && (admitBlob is null || !admitBlob(key)))
            {
                continue;
            }

            phases[CopyBackPhaseOf(key)].Add(entry);
        }

        var objects = 0L;
        var bytes = 0L;
        for (var index = 0; index < phases.Length; index++)
        {
            var retired = false;
            foreach (var entry in phases[index])
            {
                if (await CopyBackOneAsync(from, to, entry.Key, cancellationToken).ConfigureAwait(false) is not { } put)
                {
                    retired = true;
                }
                else if (put.Outcome == Storage.Abstractions.PutOutcome.Created)
                {
                    objects++;
                    bytes += entry.Length;
                }
            }

            // A delta gone since the listing was retired after a checkpoint
            // carrying it was durable there (07 §7), and that checkpoint may
            // postdate the listing. It is looked for before anything that
            // follows the index, so no manifest arrives ahead of its entries.
            if (retired)
            {
                await foreach (var entry in from.ListAsync(
                    Storage.Abstractions.ObjectPrefix.Parse("index/checkpoint/"),
                    Storage.Abstractions.ListOptions.Default, cancellationToken).ConfigureAwait(false))
                {
                    if (await CopyBackOneAsync(from, to, entry.Key, cancellationToken).ConfigureAwait(false)
                        is { Outcome: Storage.Abstractions.PutOutcome.Created })
                    {
                        objects++;
                        bytes += entry.Length;
                    }
                }
            }
        }

        return new CopiedBack(objects, bytes);
    }

    // One object, if-absent; null for a delta gone since it was listed, which
    // its source retired. Anything else gone is a store losing what it listed.
    private static async ValueTask<Storage.Abstractions.PutResult?> CopyBackOneAsync(
        Storage.Abstractions.IObjectStore from, Storage.Abstractions.IObjectStore to,
        Storage.Abstractions.ObjectKey key, CancellationToken cancellationToken)
    {
        try
        {
            return await to.PutAsync(
                key,
                async token =>
                {
                    var read = await from.OpenReadAsync(key, range: null, token).ConfigureAwait(false);
                    if (read.Outcome == Storage.Abstractions.OpenReadOutcome.Found && read.Content is not null)
                    {
                        return read.Content;
                    }

                    throw key.Value.StartsWith("index/delta/", StringComparison.Ordinal)
                        ? new RetiredDeltaException()
                        : new IOException($"Object {key.Value} listed but could not be read to copy.");
                },
                Storage.Abstractions.PutConditions.IfNotExists,
                cancellationToken).ConfigureAwait(false);
        }
        catch (RetiredDeltaException)
        {
            return null;
        }
    }

    // Thrown out of a put's content factory, so the store abandons the put.
    private sealed class RetiredDeltaException : Exception;

    /// <summary>Publication order for a copy-back; the catch-all phase sits between the named prefixes and the manifests.</summary>
    private static readonly string[] CopyBackPhases =
        ["repository-format", "blobs/", "journal/", "index/", "hints/", "audit/", "snapshots/"];

    private static int CopyBackPhaseOf(string key)
    {
        if (key is "repository-format")
        {
            return 0;
        }

        if (key.StartsWith("snapshots/", StringComparison.Ordinal))
        {
            return CopyBackPhases.Length;
        }

        for (var index = 1; index < CopyBackPhases.Length - 1; index++)
        {
            if (key.StartsWith(CopyBackPhases[index], StringComparison.Ordinal))
            {
                return index;
            }
        }

        // Anything unnamed lands after the named prefixes and before the
        // manifests, which is where the copier's own catch-all phase sits.
        return CopyBackPhases.Length - 1;
    }

    /// <summary>The set as configured, or null when the id names none — or the file will not load.</summary>
    private BackupSetConfiguration? FindConfiguredSet(string setId)
    {
        try
        {
            return Configuration.BackupSets.FirstOrDefault(set =>
                string.Equals(set.Id, setId, StringComparison.Ordinal));
        }
        catch (ClientStateException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens — or creates — a set's archive from the installation
    /// credential first-run setup provisioned (ADR-0044 §2), or returns null
    /// when this installation has none or this set is not its business.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Returning null rather than throwing is what keeps the ladder in
    /// <see cref="ArchiveForAsync(string, bool, CancellationToken)"/> a ladder: two of the three ways out of
    /// here are "not mine", and the arm below still has a passphrase to try.
    /// </para>
    /// <para>
    /// A format 1 archive is one of those ways out. An installation set up
    /// after such a set already existed keeps opening it with the passphrase;
    /// nothing is migrated, because write-only is chosen at creation
    /// (ADR-0042).
    /// </para>
    /// </remarks>
    /// <summary>
    /// The write credential a set opens with, for a caller that needs the
    /// credential itself rather than an open archive: the set's own where it
    /// was provisioned per set (ADR-0042 §5), otherwise the installation's
    /// (ADR-0044 §2), which is what every set created after setup was
    /// written under. Null when the service holds neither. The caller owns
    /// and disposes what it gets; the installation's is a copy, so the
    /// stored provisioning is never handed out.
    /// </summary>
    internal RepositoryWriteCredential? TryLoadCredentialFor(string setId)
    {
        if (WriteCredentials.TryLoad(setId) is { } perSet)
        {
            return perSet;
        }

        using var provisioning = InstallationCredential.TryLoad();
        return provisioning is null ? null : RepositoryWriteCredential.FromBytes(provisioning.Credential.ToBytes());
    }

    private async ValueTask<OpenedRepository?> OpenFromInstallationAsync(
        string setId, LocalFileSystemObjectStore store, bool descriptorExists, bool createIfMissing,
        CancellationToken cancellationToken)
    {
        using var provisioning = InstallationCredential.TryLoad();
        if (provisioning is null)
        {
            return null;
        }

        if (!descriptorExists)
        {
            if (!createIfMissing)
            {
                return null;
            }

            // The first backup of a set on a set-up installation: the set is
            // created from the installation credential, under the
            // installation's salt, because the installation is what holds a
            // passphrase's authority — not because anybody remembered a
            // dialog (ADR-0044).
            return await RepositoryLifecycle.CreateAsync(
                    store, provisioning.Credential, provisioning.KdfSalt.ToArray(), provisioning.KdfParameters,
                    createdBy: Environment.MachineName,
                    (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), cancellationToken,
                    LoggerFor(typeof(RepositoryLifecycle)),
                    ArchiveFormatVersion)
                .ConfigureAwait(false);
        }

        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(store, cancellationToken)
            .ConfigureAwait(false);

        if (!provisioning.Credential.SealingPublicKey.SequenceEqual(descriptor.SealingPublicKey.Span))
        {
            // A write-only archive under a DIFFERENT root — a replica moved
            // in from another installation, or a state directory restored
            // over the top of one. Opening it with the wrong credential
            // would write records this archive's passphrase can never read
            // back, so it is refused by name and adoption is the remedy.
            throw new RepositoryOpenException(
                $"Set '{setId}' has a write-only staging archive derived from a different passphrase than "
                + "this installation's — adopt the set with that passphrase (ADR-0042 §10).");
        }

        return await RepositoryLifecycle.OpenAsync(
                store, provisioning.Credential, cancellationToken, LoggerFor(typeof(RepositoryLifecycle)))
            .ConfigureAwait(false);
    }

    private async ValueTask<ArchiveHandle> ArchiveForAsync(
        string setId, bool createIfMissing, CancellationToken cancellationToken)
    {
        await _archivesGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_archives.TryGetValue(setId, out var open))
            {
                return open;
            }

            // Which mode: the configuration's direct_ship flag decides, and a
            // direct-ship set's local store holds metadata only (ADR-0046). A
            // flagged set that still has a staging archive is mid-migration:
            // its metadata is copied into the metadata store at this first
            // open, and the staging archive stays on disk — a read-only seed
            // source the sink falls back to — until the explicit
            // retire_staging verb proves nothing would be lost and deletes it.
            var stagingExists = File.Exists(
                Path.Combine(ArchivePath(setId), RepositoryLifecycle.DescriptorKey.Value));
            var directShip = FindConfiguredSet(setId)?.DirectShip == true;

            var path = directShip ? SetMetadataPath(setId) : ArchivePath(setId);
            Directory.CreateDirectory(path);
            var store = new LocalFileSystemObjectStore(path, LoggerFor<LocalFileSystemObjectStore>());
            var descriptorExists = File.Exists(Path.Combine(path, RepositoryLifecycle.DescriptorKey.Value));

            if (directShip && stagingExists && !descriptorExists)
            {
                await MigrateStagingMetadataAsync(setId, store, cancellationToken).ConfigureAwait(false);
                descriptorExists = true;
                Notices.Raise(
                    $"staging-retirable:{setId}",
                    $"Set '{setId}' now publishes straight to its destinations; its staging archive remains as "
                    + "a seed source. The service retires it once a pass has seeded every destination from "
                    + "it; the retire_staging verb retires it sooner, and says what that would cost (ADR-0233).",
                    (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }

            OpenedRepository repository;
            if (WriteCredentials.TryLoad(setId) is { } credential)
            {
                // A provisioned write-only set (ADR-0042 §5): the credential
                // is the open, no passphrase involved — and the archive's
                // descriptor was written at provisioning, so absence here is
                // damage to name, never something to quietly re-create.
                using (credential)
                {
                    repository = descriptorExists
                        ? await RepositoryLifecycle.OpenAsync(
                                store, credential, cancellationToken, LoggerFor(typeof(RepositoryLifecycle)))
                            .ConfigureAwait(false)
                        : throw new RepositoryOpenException(
                            $"Set '{setId}' is provisioned write-only but its staging archive is missing — "
                            + "adopt it again with the passphrase (ADR-0042 §10).");
                }
            }
            else if (await OpenFromInstallationAsync(setId, store, descriptorExists, createIfMissing, cancellationToken)
                .ConfigureAwait(false) is { } fromInstallation)
            {
                repository = fromInstallation;
            }
            else
            {
                // No per-set credential and no installation credential: the
                // service holds nothing that opens or creates an archive.
                // A service never holds a passphrase (ADR-0042 §5), so the
                // remedies are the two ceremonies that leave a credential
                // behind, named here rather than guessed at.
                throw new RepositoryOpenException(
                    $"Set '{setId}' is not provisioned and this installation has not run first-run setup; run "
                    + "setup to give this installation its passphrase, or provision the set (ADR-0044, ADR-0042 §10).");
            }

            // A repository below the latest format this build writes can be
            // upgraded in place (ADR-0066), and a person only learns that
            // from a notice. Raised at open and resolved by the verb, so an
            // upgrade that did not take asks again at the next open rather
            // than going quiet.
            // A set a newer build upgraded is opened and read, and written by
            // nothing here (11 §5.3). Each refusal names the versions where
            // it happens; this says it once, at open, for a person who never
            // asked for a backup and would otherwise only see one fail.
            var newerKey = $"format-newer:{setId}";
            if (!repository.WritableByThisBuild)
            {
                Notices.Raise(
                    newerKey,
                    $"Set '{setId}' is at repository format {repository.EffectiveFormatVersion}, which a newer "
                    + $"build wrote; this build writes up to format {FormatLimits.LatestFormatVersion}. Its snapshots "
                    + "can still be browsed, restored, verified and copied to its destinations, but this build "
                    + "writes nothing to it: no backup, retention, compaction or deletion runs, and no "
                    + "destination is trimmed to its policy. Run a build that writes format "
                    + $"{repository.EffectiveFormatVersion} to back it up again (ADR-0066 Amendment 1).",
                    (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }
            else
            {
                Notices.Resolve(newerKey, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }

            if (repository.EffectiveFormatVersion < FormatLimits.FormatVersion)
            {
                Notices.Raise(
                    $"format-upgradable:{setId}",
                    $"Set '{setId}' writes repository format {repository.EffectiveFormatVersion}; this build "
                    + $"creates {FormatLimits.FormatVersion} and can move it there. Upgrading appends a signed "
                    + "record and takes effect at the set's next backup: blobs already sealed are left exactly as "
                    + "they are, and nothing "
                    + "undoes it — a build older than this one would read what the set writes next as damage "
                    + "(ADR-0066).",
                    (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }

            ArchiveHandle archive;
            try
            {
                // Per-archive client state is keyed by REPOSITORY id, not set
                // id, so the CLI's direct mode and this service name the same
                // sequence file for the same archive — two names would be two
                // sequence spaces under one writer identity (ADR-0034).
                var repositoryIdHex = repository.RepositoryId.ToString();
                var cataloguePath = Path.Combine(Options.StateDirectory, $"catalogue-{repositoryIdHex}.db");
                var catalogueLogger = LoggerFor<CatalogueDb>();

                // A direct-ship set's working store is the sink: blobs to the
                // destinations, metadata locally AND to the destinations
                // (ADR-0046). The repository was opened/created against the
                // metadata store above, so its descriptor and keys are the
                // planning copy the sink seeds outward from.
                var sink = directShip
                    ? new DestinationShipSink(
                        this, store, setId, repositoryIdHex, LoggerFor<DestinationShipSink>(),
                        stagingFallback: stagingExists
                            ? new LocalFileSystemObjectStore(
                                ArchivePath(setId), LoggerFor<LocalFileSystemObjectStore>())
                            : null)
                    : null;

                if (sink is not null)
                {
                    // What a tree read from a store must pass before the sink
                    // keeps a copy: the sweep's own check, bound to the key
                    // (ADR-0196 Amendment 5).
                    var opened = repository;
                    sink.VerifiesMetadataBlob = async (holder, key, length, token) =>
                    {
                        using var verifier = new VerifyEngine(opened.RepositoryId, opened.Keys, holder);
                        return (await verifier.VerifyBlobAsync(key, length, VerifyLevel.FooterAndDigest, bindKey: true, token)
                            .ConfigureAwait(false)).Ok;
                    };
                }

                archive = new ArchiveHandle
                {
                    Store = (Storage.Abstractions.IObjectStore?)sink ?? store,
                    ShipSink = sink,
                    Plane = store,
                    Repository = repository,
                    Catalogue = CatalogueDb.Open(cataloguePath, repository.RepositoryId, catalogueLogger),
                    CatalogueLogger = catalogueLogger,
                    Sequence = new WriterSequence(
                        new FileSequenceStateStore(Path.Combine(Options.StateDirectory, $"sequence-{repositoryIdHex}.txt"))),
                    SpoolDirectory = Path.Combine(Options.StateDirectory, "spool", repositoryIdHex),
                    CataloguePath = cataloguePath,
                };
            }
            catch
            {
                repository.Dispose();
                throw;
            }

            await AdoptObservedHeadAsync(setId, archive, cancellationToken).ConfigureAwait(false);

            // Before the handle is shared: a catalogue created here, or in
            // place of one another schema wrote, is empty whatever the
            // repository holds, and everything that reads it would take that
            // for a set with no history (FR-MAN-002).
            if (archive.Catalogue.NeedsRebuild)
            {
                try
                {
                    await RebuildCatalogueAsync(setId, archive, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    archive.Dispose();
                    throw;
                }
            }

            _archives.Add(setId, archive);
            return archive;
        }
        finally
        {
            _archivesGate.Release();
        }
    }

    /// <summary>
    /// Heals a direct-ship set whose local metadata has fallen behind a
    /// destination (ADR-0062): copies the destination's metadata into the
    /// set's metadata store, rebuilds the catalogue in place from it, and
    /// moves the writer past whatever the healed archive now attests.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The three steps are each idempotent and each safe to repeat after a
    /// failure: the copy is if-absent, the rebuild upserts, and the sequence
    /// only ever rises. So a heal that fails halfway leaves a state
    /// directory the next pass heals again, and the caller decides that by
    /// the same test that decided this one — the destination's journal head
    /// still exceeds the local one.
    /// </para>
    /// <para>
    /// Runs inside the fan-out pass, under the set gate, and rebuilds the
    /// set's catalogue in place: the rebuild adds what is missing and
    /// disturbs nothing, which is what lets it run without evicting the
    /// archive under a read path. It writes on a connection of its own,
    /// because the set gate does not keep the set's backup out, and that
    /// backup may be writing through the archive's (ADR-0010 Amendment 5).
    /// </para>
    /// </remarks>
    /// <param name="setId">The set's 32-hex identity.</param>
    /// <param name="archive">The set's open archive — a direct-ship one, whose store is the sink, or a staging one.</param>
    /// <param name="replica">The destination's replica, the newer copy.</param>
    /// <param name="cancellationToken">Cancels the heal.</param>
    /// <returns>What was copied back, or why the heal did not happen, in a sentence for the notice.</returns>
    internal async ValueTask<HealOutcome> HealFromDestinationAsync(
        string setId, ArchiveHandle archive, Storage.Abstractions.IObjectStore replica, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(setId);
        ThrowHelper.ThrowIfNull(archive);
        ThrowHelper.ThrowIfNull(replica);

        try
        {
            CopiedBack copied;
            Storage.Abstractions.IObjectStore rebuildFrom;
            if (archive.ShipSink is null)
            {
                // A staging set lacks content as well as metadata, and the
                // content it is owed is exactly the closure of the snapshots
                // it does not list — never everything the destination holds,
                // because staging retirement sheds historic data blobs on
                // purpose and a heal must not bring history back. Metadata
                // blobs all travel: retirement keeps every one, and the
                // rebuild needs them.
                var needed = await ClosureOfMissingSnapshotsAsync(archive, replica, cancellationToken)
                    .ConfigureAwait(false);
                copied = await CopyBackAsync(
                    replica, archive.Store,
                    key => key.StartsWith("blobs/meta/", StringComparison.Ordinal) || needed.Contains(key),
                    cancellationToken).ConfigureAwait(false);
                rebuildFrom = archive.Store;
            }
            else
            {
                var metadata = new LocalFileSystemObjectStore(SetMetadataPath(setId), LoggerFor<LocalFileSystemObjectStore>());
                copied = await CopyBackAsync(replica, metadata, admitBlob: null, cancellationToken).ConfigureAwait(false);
                rebuildFrom = replica;
            }

            var warnings = new List<string>();
            using (var catalogue = archive.OpenWritableCatalogue())
            using (var reader = await CatalogueRebuild.OpenMetadataReaderAsync(rebuildFrom, archive.Repository, cancellationToken)
                .ConfigureAwait(false))
            {
                await CatalogueRebuild.RebuildIntoAsync(
                    this, catalogue, rebuildFrom, archive.Repository, reader, warnings, cancellationToken)
                    .ConfigureAwait(false);
            }

            var log = LoggerFor<ServiceRuntime>();
            var healedSet = LogId.BackupSet(setId);
            foreach (var warning in warnings)
            {
                Log.HealRebuildFinding(log, healedSet, warning);
            }

            // Over the healed sink now, so the index plane's watermarks count
            // too: the pass moved the writer past the destination's journal
            // head before calling this, and this only ever raises further.
            await AdoptObservedHeadAsync(setId, archive, cancellationToken).ConfigureAwait(false);
            return new HealOutcome(null, copied.Objects, copied.Bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new HealOutcome(exception.Message, 0, 0);
        }
    }

    /// <summary>
    /// Fills the catalogue of a set being opened from the set's own
    /// repository: its index plane for the locations, then its manifests for
    /// the snapshots and their paths (FR-MAN-002).
    /// </summary>
    /// <remarks>
    /// Read through the set's own store, which for a direct-ship set answers
    /// its metadata blobs from whichever destination holds them. A rebuild
    /// that could not read the repository, or could not see every record it
    /// needed, leaves the catalogue marked and the set open: a backup into a
    /// catalogue short of its history stores again what it cannot find, which
    /// costs a rewrite and never a restore, and the next open tries again. A
    /// notice says so until one does.
    /// </remarks>
    private async ValueTask RebuildCatalogueAsync(string setId, ArchiveHandle archive, CancellationToken cancellationToken)
    {
        var log = LoggerFor<ServiceRuntime>();
        var rebuiltSet = LogId.BackupSet(setId);
        var warnings = new List<string>();
        string? shortfall;
        try
        {
            using var reader = await CatalogueRebuild
                .OpenMetadataReaderAsync(archive.Store, archive.Repository, cancellationToken)
                .ConfigureAwait(false);
            var projected = await CatalogueRebuild.RebuildIntoAsync(
                this, archive.Catalogue, archive.Store, archive.Repository, reader, warnings, cancellationToken)
                .ConfigureAwait(false);
            Log.CatalogueRebuiltAtOpen(log, rebuiltSet, projected.Snapshots, projected.FileVersions, projected.Missing);
            shortfall = projected.Missing == 0
                ? null
                : string.Create(
                    CultureInfo.InvariantCulture, $"{projected.Missing} record(s) it needed could not be read");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or FormatException or System.Security.Cryptography.CryptographicException)
        {
            // Damage included: a record the rebuild cannot decode must not
            // keep the set from opening at every attempt, which would deny
            // the backup and the restore that are the way out of it.
            Log.CatalogueRebuildAtOpenFailed(log, rebuiltSet, exception.Message);
            shortfall = "the repository could not be read";
        }

        foreach (var warning in warnings)
        {
            Log.CatalogueRebuildAtOpenFinding(log, rebuiltSet, warning);
        }

        ReportIncompleteRebuild(setId, shortfall);
    }

    /// <summary>
    /// Says that a set's catalogue was rebuilt at open short of its history,
    /// or stops saying so once a rebuild has read all of it (ADR-0010
    /// Amendment 7). The set lists what the catalogue holds, so a snapshot
    /// listed with none of its files, or no snapshot at all, would otherwise
    /// carry its reason only in the log.
    /// </summary>
    /// <param name="setId">The set.</param>
    /// <param name="shortfall">What the rebuild could not read, or null when it read everything it needed.</param>
    private void ReportIncompleteRebuild(string setId, string? shortfall)
    {
        var key = $"catalogue-rebuild-incomplete:{setId}";
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (shortfall is null)
        {
            Notices.Resolve(key, now);
            return;
        }

        Notices.Raise(
            key,
            $"The catalogue of set '{FindConfiguredSet(setId)?.Name ?? setId}' was rebuilt from its repository when "
            + $"the service opened it, and {shortfall}. Until a rebuild reads all of it, the set lists its snapshots "
            + "with fewer files than they hold, or none at all, and a backup stores again what it cannot find. The "
            + "repository itself is unchanged. The service log says what was not read, and the next time the service "
            + "opens the set it tries again.",
            now);
    }

    /// <summary>How a heal from a destination ended.</summary>
    /// <param name="Failure">Why it did not happen, or null when it did.</param>
    /// <param name="CopiedObjects">Objects brought back.</param>
    /// <param name="CopiedBytes">Bytes brought back.</param>
    internal sealed record HealOutcome(string? Failure, long CopiedObjects, long CopiedBytes);

    /// <summary>
    /// The blob keys a staging archive is owed: the closure, walked at the
    /// destination under the metadata key, of every snapshot the destination
    /// lists and the archive does not. A destination snapshot that will not
    /// decode, or a closure that will not walk, fails the heal rather than
    /// narrowing it: the pass then converges nothing, which is the protection,
    /// and the damage is the verifier's to name.
    /// </summary>
    private static async ValueTask<HashSet<string>> ClosureOfMissingSnapshotsAsync(
        ArchiveHandle archive, Storage.Abstractions.IObjectStore replica, CancellationToken cancellationToken)
    {
        var listed = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var entry in archive.Store.ListAsync(
            Storage.Abstractions.ObjectPrefix.Parse("snapshots/"), Storage.Abstractions.ListOptions.Default,
            cancellationToken).ConfigureAwait(false))
        {
            listed.Add(entry.Key.Value);
        }

        var survey = await Retention.StagingMark.SurveyAsync(replica, archive.Repository, cancellationToken)
            .ConfigureAwait(false);
        if (survey.Undecodable.Count > 0)
        {
            throw new InvalidDataException(
                $"the destination holds a snapshot that will not decode ({survey.Undecodable[0]}), so what its history needs cannot be told");
        }

        var missing = survey.Snapshots.Where(snapshot => !listed.Contains(snapshot.StoreKey.Value)).ToList();
        var needed = new HashSet<string>(StringComparer.Ordinal);
        if (missing.Count == 0)
        {
            return needed;
        }

        using var reader = new Repository.RepositoryReader(archive.Repository.RepositoryId, archive.Repository.Keys, replica);
        await reader.LoadBlobsAsync(cancellationToken).ConfigureAwait(false);
        var (reachable, unwalkable) = await Retention.StagingMark.MarkAsync(reader, missing, cancellationToken)
            .ConfigureAwait(false);
        if (unwalkable.Count > 0)
        {
            throw new InvalidDataException(
                $"the destination's newer history would not walk ({unwalkable[0]}), so what it needs cannot be told");
        }

        foreach (var blob in reader.Blobs)
        {
            if (blob.Records.Any(record => reachable.Contains(record.ObjectId)))
            {
                needed.Add(blob.StoreKey.Value);
            }
        }

        return needed;
    }

    /// <summary>
    /// Asks the repository how far this writer had got, and moves the local
    /// sequence past it when local state turns out to be behind (NFR-SEC-005).
    /// </summary>
    /// <remarks>
    /// The sequence file is allocation state and lives in the state directory;
    /// the repository's own signed index and its journal keys carry the same
    /// fact and live at every destination. Consulting them at open is what
    /// turns a state directory that was lost, restored from an older copy, or
    /// replaced by a rebuilt machine into a recovery rather than an I/O error
    /// halfway through the next backup. It never lowers the sequence: a writer
    /// ahead of the published head is the ordinary case.
    /// </remarks>
    internal async ValueTask AdoptObservedHeadAsync(
        string setId, ArchiveHandle archive, CancellationToken cancellationToken)
    {
        SequenceAdoption adoption;
        try
        {
            var loader = new IndexLoader(
                archive.Store, archive.Repository.RepositoryId, archive.Repository.Credential,
                LoggerFor<IndexLoader>());
            var index = await loader.LoadAsync(
                currentGeneration: 0, gapPatienceGenerations: 0, isSequenceAccountedAsync: null,
                blobState: null, cancellationToken).ConfigureAwait(false);

            adoption = archive.Sequence.AdoptObservedHead(
                await ObservedHead.OfAsync(archive.Store, Writer, index, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            // A repository too damaged to read its own index is a problem the
            // damage surfaces name properly. Refusing the open over it would
            // deny the restore that is the way out of that state, and the
            // colliding-put refusal still stands behind this.
            Log.ObservedHeadUnavailable(LoggerFor<ServiceRuntime>(), LogId.BackupSet(setId), exception.Message);
            return;
        }

        if (adoption is not SequenceAdoption.Adopted adopted)
        {
            return;
        }

        Log.ObservedHeadAdopted(LoggerFor<ServiceRuntime>(), LogId.BackupSet(setId), adopted.From, adopted.To);
        Notices.Raise(
            $"sequence-adopted:{setId}",
            $"Set '{setId}' would have re-used writer sequence numbers its own history already holds: local "
            + $"state said {adopted.From}, the repository attests {adopted.To - 1}. The writer has moved past "
            + "it, so backups continue — but the state directory was lost, restored from an older copy, or "
            + "belongs to a rebuilt machine, and anything else kept beside it deserves the same suspicion.",
            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Appends a set's format-upgrade record and drops the cached handle
    /// (ADR-0066). The two belong to one method because the effective format
    /// version is fixed when an archive opens: a write without the eviction
    /// would leave this service sealing the older format until it restarted,
    /// having told the person otherwise.
    /// </summary>
    /// <remarks>
    /// The record is written to the set's own store — never through the ship
    /// sink, which outside a run holds no destinations in scope and would
    /// throw on a single unreachable one. Propagation is the next
    /// reconciling pass's business: the record is an ordinary immutable
    /// object, which is what every copy path already carries.
    /// </remarks>
    /// <param name="setId">The set to upgrade.</param>
    /// <param name="toVersion">The format version to move to.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The version the repository was on before the record was written.</returns>
    public async ValueTask<ushort> UpgradeSetFormatAsync(
        string setId, ushort toVersion, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(setId);

        var archive = await ExistingArchiveAsync(setId, cancellationToken).ConfigureAwait(false)
            ?? throw new RepositoryOpenException($"Set '{setId}' holds no archive to upgrade.");
        var from = archive.Repository.EffectiveFormatVersion;

        var store = new LocalFileSystemObjectStore(SetStorePath(setId), LoggerFor<LocalFileSystemObjectStore>());
        await RepositoryLifecycle.WriteFormatUpgradeAsync(
            store,
            archive.Repository.Descriptor,
            archive.Repository.Credential,
            toVersion,
            State.WriterId,
            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            cancellationToken).ConfigureAwait(false);

        await EvictArchiveAsync(setId, cancellationToken).ConfigureAwait(false);
        return from;
    }

    /// <summary>
    /// Closes and forgets a set's open archive handle so the next open reads
    /// the configuration fresh — the storage-shape flip's seam (ADR-0046,
    /// contract 1.23): a flagged staging set migrates at that next open, in
    /// this process, no restart. The caller must have ensured no run holds
    /// the handle; the command boundary refuses the flip while one is live.
    /// </summary>
    /// <param name="setId">The set whose handle to evict; absent is a no-op.</param>
    /// <param name="cancellationToken">Cancels waiting for the archive gate.</param>
    /// <returns>A task that completes once the handle is closed and forgotten.</returns>
    public async ValueTask EvictArchiveAsync(string setId, CancellationToken cancellationToken)
    {
        await _archivesGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_archives.Remove(setId, out var open))
            {
                open.Dispose();
            }
        }
        finally
        {
            _archivesGate.Release();
        }
    }

    /// <summary>Stops the service and releases the writer role.</summary>
    /// <returns>A task that completes when everything is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        // A host that stopped the runtime deliberately and then leaves an
        // await-using scope disposes twice; the second call must be a no-op.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _stopping.CancelAsync().ConfigureAwait(false);
        await Queue.DisposeAsync().ConfigureAwait(false);

        // Then what runs beside the queue: a pass's drill phase and every
        // drill in flight, each told to stop above. None may outlive the
        // archives and sources let go of below (ADR-0049 Amendment 2).
        await BackgroundStoppedAsync().ConfigureAwait(false);
        Progress.Complete();
        await RestoreSources.DisposeAsync().ConfigureAwait(false);

        foreach (var archive in _archives.Values)
        {
            archive.Dispose();
        }

        _archives.Clear();
        GrantRecipient.Dispose();
        _archivesGate.Dispose();

        // After the queue has drained: nothing can be waiting on a set gate.
        foreach (var gate in _setGates.Values)
        {
            gate.Dispose();
        }

        _setGates.Clear();

        // After the queue has drained too: no job is left to send a request
        // this would not count.
        StoreRequests.Dispose();
        _writerRole.Dispose();
        _stopping.Dispose();
    }

    /// <summary>Waits for the work kept by <see cref="Track"/> and every drill in flight to end.</summary>
    private async Task BackgroundStoppedAsync()
    {
        Task[] work;
        lock (_backgroundGate)
        {
            work = [.. _background];
        }

        try
        {
            await Task.WhenAll([.. work, Drills.LandedAsync()]).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Each guards its own failures, and a drill's answer carries its
            // own to whoever asked; this wait is for the order of the stop,
            // not for any outcome.
        }
    }
}
