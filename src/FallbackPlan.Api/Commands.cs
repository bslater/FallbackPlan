using System.Text.Json.Serialization;

namespace FallbackPlan.Api;

/// <summary>
/// One operation a front end invokes (ADR-0028 §7). The surface is specified in
/// commands, results, and an event stream — never in terms of a transport
/// binding, so the same contract serves the local socket today and a remote
/// binding later without changing.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "command")]
[JsonDerivedType(typeof(ListBackupSetsCommand), "list_backup_sets")]
[JsonDerivedType(typeof(UpsertBackupSetCommand), "upsert_backup_set")]
[JsonDerivedType(typeof(DeleteBackupSetCommand), "delete_backup_set")]
[JsonDerivedType(typeof(ListDestinationsCommand), "list_destinations")]
[JsonDerivedType(typeof(UpsertDestinationCommand), "upsert_destination")]
[JsonDerivedType(typeof(DeleteDestinationCommand), "delete_destination")]
[JsonDerivedType(typeof(GetServiceSettingsCommand), "get_service_settings")]
[JsonDerivedType(typeof(UpdateServiceSettingsCommand), "update_service_settings")]
[JsonDerivedType(typeof(ListPairingsCommand), "list_pairings")]
[JsonDerivedType(typeof(BrowseFoldersCommand), "browse_folders")]
[JsonDerivedType(typeof(ValidateSetDraftCommand), "validate_set_draft")]
[JsonDerivedType(typeof(PreviewSetChangesCommand), "preview_set_changes")]
[JsonDerivedType(typeof(ListNoticesCommand), "list_notices")]
[JsonDerivedType(typeof(AcknowledgeNoticeCommand), "acknowledge_notice")]
[JsonDerivedType(typeof(NoticeNamesCommand), "notice_names")]
[JsonDerivedType(typeof(SetDestinationCredentialsCommand), "set_destination_credentials")]
[JsonDerivedType(typeof(UnpairCommand), "unpair")]
[JsonDerivedType(typeof(ListReplicaAttributionsCommand), "list_replica_attributions")]
[JsonDerivedType(typeof(ReattributeReplicaCommand), "reattribute_replica")]
[JsonDerivedType(typeof(AcknowledgeReplicaClaimCommand), "acknowledge_replica_claim")]
[JsonDerivedType(typeof(ListReceiptsCommand), "list_receipts")]
[JsonDerivedType(typeof(CreatePairingInviteCommand), "create_pairing_invite")]
[JsonDerivedType(typeof(ListPairingInvitesCommand), "list_pairing_invites")]
[JsonDerivedType(typeof(RevokePairingInviteCommand), "revoke_pairing_invite")]
[JsonDerivedType(typeof(PairWithInviteCommand), "pair_with_invite")]
[JsonDerivedType(typeof(RunBackupCommand), "run_backup")]
[JsonDerivedType(typeof(CancelJobCommand), "cancel_job")]
[JsonDerivedType(typeof(ListJobsCommand), "list_jobs")]
[JsonDerivedType(typeof(JobChangesCommand), "job_changes")]
[JsonDerivedType(typeof(JobFailuresCommand), "job_failures")]
[JsonDerivedType(typeof(ListSnapshotsCommand), "list_snapshots")]
[JsonDerivedType(typeof(ListDirectoryCommand), "list_directory")]
[JsonDerivedType(typeof(PlanRestoreCommand), "plan_restore")]
[JsonDerivedType(typeof(RunRestoreCommand), "run_restore")]
[JsonDerivedType(typeof(ListRestoreRunsCommand), "list_restore_runs")]
[JsonDerivedType(typeof(ListRestoreReceiptsCommand), "list_restore_receipts")]
[JsonDerivedType(typeof(GetRestoreReceiptCommand), "get_restore_receipt")]
[JsonDerivedType(typeof(ResumeRestoreCommand), "resume_restore")]
[JsonDerivedType(typeof(PlanResumeRestoreCommand), "plan_resume_restore")]
[JsonDerivedType(typeof(ForgetRestoreRunCommand), "forget_restore_run")]
[JsonDerivedType(typeof(ForgetRestoreReceiptCommand), "forget_restore_receipt")]
[JsonDerivedType(typeof(OpenRestoreSourceCommand), "open_restore_source")]
[JsonDerivedType(typeof(ProvisionWriteOnlySetCommand), "provision_write_only_set")]
[JsonDerivedType(typeof(ProvisionInstallationCommand), "provision_installation")]
[JsonDerivedType(typeof(DiscoverArchivesCommand), "discover_archives")]
[JsonDerivedType(typeof(AdoptArchiveCommand), "adopt_archive")]
[JsonDerivedType(typeof(PreviewAdoptionCommand), "preview_adoption")]
[JsonDerivedType(typeof(GetDiagnosticsCommand), "get_diagnostics")]
[JsonDerivedType(typeof(SetLogLevelCommand), "set_log_level")]
[JsonDerivedType(typeof(ReadLogCommand), "read_log")]
[JsonDerivedType(typeof(ExportDiagnosticsCommand), "export_diagnostics")]
[JsonDerivedType(typeof(CloseRestoreSourceCommand), "close_restore_source")]
[JsonDerivedType(typeof(VerifyCommand), "verify")]
[JsonDerivedType(typeof(CheckCommand), "check")]
[JsonDerivedType(typeof(RetentionCommand), "retention")]
[JsonDerivedType(typeof(DeleteSnapshotsCommand), "delete_snapshots")]
[JsonDerivedType(typeof(SyncCommand), "sync")]
[JsonDerivedType(typeof(VerifyDestinationCommand), "verify_destination")]
[JsonDerivedType(typeof(RunDrillCommand), "run_drill")]
[JsonDerivedType(typeof(RetireStagingCommand), "retire_staging")]
[JsonDerivedType(typeof(UpgradeSetFormatCommand), "upgrade_set_format")]
[JsonDerivedType(typeof(GetStatusCommand), "get_status")]
[JsonDerivedType(typeof(ExportConfigurationCommand), "export_configuration")]
[JsonDerivedType(typeof(DescribeServiceCommand), "describe_service")]
[JsonDerivedType(typeof(LoginCommand), "login")]
[JsonDerivedType(typeof(ResumeSessionCommand), "resume_session")]
[JsonDerivedType(typeof(LogoutCommand), "logout")]
[JsonDerivedType(typeof(ListUsersCommand), "list_users")]
[JsonDerivedType(typeof(CreateUserCommand), "create_user")]
[JsonDerivedType(typeof(DeleteUserCommand), "delete_user")]
[JsonDerivedType(typeof(ChangePasswordCommand), "change_password")]
[JsonDerivedType(typeof(RestartServiceCommand), "restart_service")]
public abstract record ServiceCommand
{
    /// <summary>
    /// Which signed-in session sent this, as the connection's gate knows it:
    /// an opaque id derived from the session, never its token. A restore
    /// source serves only the session that unlocked it (FR-WOR-007, ADR-0089),
    /// and this is how the service tells. Never on the wire, so a client
    /// cannot claim somebody else's session; null in process and where the
    /// installation has no accounts yet.
    /// </summary>
    [JsonIgnore]
    public string? SessionId { get; init; }
}

/// <summary>
/// Restarts the service in place (contract 1.21; ADR-0049): the host tears
/// the runtime down — listeners, queue, archives, the writer role — and
/// starts it again in the same process, so the outcome is identical on
/// every platform whatever the service manager's restart policy says.
/// </summary>
/// <remarks>
/// Owner-only (the second such privilege after account management,
/// ADR-0045), local callers only (a paired console must not cut a machine
/// it cannot see, ADR-0028 §6), and refused before setup. The reply is
/// flushed before teardown begins; everything that lives in service memory
/// — sessions above all — dies with the old runtime, which is the
/// documented FR-USR-003 contract: a restart signs everybody out.
/// </remarks>
public sealed record RestartServiceCommand : ServiceCommand;

/// <summary>
/// Authenticates a person and mints a session (FR-USR-001, FR-USR-003;
/// ADR-0045 §5).
/// </summary>
/// <param name="User">The account name.</param>
/// <param name="Password">The password, as typed.</param>
/// <remarks>
/// One of the three verbs an unauthenticated connection may speak, alongside
/// <see cref="DescribeServiceCommand"/> — a login screen has to know whether
/// the installation is even set up — and <see cref="ResumeSessionCommand"/>.
/// </remarks>
public sealed record LoginCommand(string User, string Password) : ServiceCommand;

/// <summary>
/// Presents an existing session token on a new connection.
/// </summary>
/// <param name="Token">The token a previous <see cref="LoginCommand"/> returned.</param>
/// <remarks>
/// The session is minted once and lives in the service's memory; a connection
/// is what presents it. That separation is what lets the web console work at
/// all, because it opens a fresh connection for every request it relays — a
/// session welded to one transport connection would log the operator out
/// between clicking two buttons.
/// </remarks>
public sealed record ResumeSessionCommand(string Token) : ServiceCommand;

/// <summary>Ends the session this connection presented, everywhere (FR-USR-003).</summary>
/// <remarks>
/// Revokes the session itself, not just this connection's use of it, because
/// the operator pressing "sign out" means the person, not the socket.
/// </remarks>
public sealed record LogoutCommand : ServiceCommand;

/// <summary>Enumerates the installation's accounts, without any credential.</summary>
public sealed record ListUsersCommand : ServiceCommand;

/// <summary>Creates an account (FR-USR-004 — owner only, for now).</summary>
/// <param name="Name">The account name.</param>
/// <param name="Password">Its password.</param>
/// <param name="Role">The role, by name. Ignored for the first account, which is always the owner.</param>
public sealed record CreateUserCommand(string Name, string Password, string? Role = null) : ServiceCommand;

/// <summary>Removes an account (FR-USR-004 — owner only, and never the owner).</summary>
/// <param name="Name">The account to remove.</param>
public sealed record DeleteUserCommand(string Name) : ServiceCommand;

/// <summary>Changes the signed-in account's own password.</summary>
/// <param name="CurrentPassword">The password in force, proved before anything changes.</param>
/// <param name="NewPassword">Its replacement.</param>
/// <remarks>
/// Always the caller's own account, never a named one: an owner who could set
/// somebody else's password could become them, which would make every
/// attributable action attributable to the wrong person.
/// </remarks>
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword) : ServiceCommand;

/// <summary>Enumerates the configured backup sets.</summary>
public sealed record ListBackupSetsCommand : ServiceCommand;

/// <summary>Adds or replaces one backup set.</summary>
/// <param name="Set">The set to store.</param>
public sealed record UpsertBackupSetCommand(BackupSetDescriptor Set) : ServiceCommand;

/// <summary>
/// Removes one backup set from the configuration (ADR-0037 §4). Nothing else
/// is touched: the set's staging archive stays on disk and every destination
/// keeps what it holds — the result says so, because a removal that looked
/// like an erasure would be the more dangerous misreading.
/// </summary>
/// <param name="Name">The set to remove.</param>
public sealed record DeleteBackupSetCommand(string Name) : ServiceCommand;

/// <summary>
/// Enumerates every declared destination — referenced by a set or not — with
/// its declaration and any address defect (ADR-0037). The status matrix shows
/// only what sets reference; a configuration surface needs the rest.
/// </summary>
public sealed record ListDestinationsCommand : ServiceCommand;

/// <summary>Adds or replaces one declared destination (ADR-0037).</summary>
/// <param name="Destination">The declaration; a null id declares a new destination.</param>
public sealed record UpsertDestinationCommand(DestinationDescriptor Destination) : ServiceCommand;

/// <summary>
/// Reads the installation's own settings (contract 1.44): the background
/// window, the background read limit and the backup pool's width, as the
/// configuration file states them, with the width the running pool has.
/// </summary>
public sealed record GetServiceSettingsCommand : ServiceCommand;

/// <summary>
/// Changes the installation's own settings (contract 1.44). Null keeps what
/// the configuration file says; an empty text or a zero width clears a
/// setting back to its default. The request is one decision: a value the
/// parser refuses refuses the whole of it, and nothing is written.
/// </summary>
/// <param name="BackgroundWindow">
/// The hours background work may start in, <c>HH:mm-HH:mm</c> local time
/// (ADR-0069); empty clears it, so background work may start at any hour.
/// </param>
/// <param name="BackgroundReadLimit">
/// The rate background captures read their sources at, e.g. <c>40 MiB/s</c>
/// (ADR-0074); empty clears it, so reads are unlimited.
/// </param>
/// <param name="MaxConcurrentBackups">
/// The backup pool's width, 1 to 5 (ADR-0047); zero clears it to the default.
/// The pool is sized when the service starts, so a change applies at the next
/// restart.
/// </param>
/// <param name="BackgroundCpuLimit">
/// The share of the machine's processors background work is held to, a whole
/// percentage such as <c>25%</c> (contract 1.98, ADR-0200 Amendment 1); empty
/// clears it, so background work is not held to one. Null keeps it, which is
/// what a pre-1.98 client's request says by never naming it.
/// </param>
/// <param name="WriteBehindRoom">
/// How much the write-behind room may hold, a whole number and a binary unit
/// such as <c>256 MiB</c> (contract 1.101, ADR-0196 Amendment 10); <c>0 B</c>
/// keeps no copy, and empty clears it back to 1 GiB. Null keeps it, which is
/// what a pre-1.101 client's request says by never naming it.
/// </param>
public sealed record UpdateServiceSettingsCommand(
    string? BackgroundWindow, string? BackgroundReadLimit, int? MaxConcurrentBackups,
    string? BackgroundCpuLimit = null, string? WriteBehindRoom = null) : ServiceCommand;

/// <summary>
/// Removes one declared destination (FR-DEST-007). Refused while any set
/// references it, naming the sets; when it proceeds, the result names what
/// remains at the address, because removal stops the hub managing the data —
/// it deletes none of it.
/// </summary>
/// <param name="Name">The destination to remove.</param>
public sealed record DeleteDestinationCommand(string Name) : ServiceCommand;

/// <summary>
/// Lists this device's paired peers (ADR-0030's grants) — what a peer
/// destination declaration can point at.
/// </summary>
public sealed record ListPairingsCommand : ServiceCommand;

/// <summary>
/// Lists the directories under a path on the service's machine, for a client
/// building a folder picker (ADR-0037 §6). Names and sizes only, never
/// content; null lists the platform's roots.
/// </summary>
/// <param name="Path">The directory to list, or null for the roots.</param>
/// <param name="IncludeFiles">
/// Whether to list the files too — what a selection tree needs and a root
/// picker does not.
/// </param>
public sealed record BrowseFoldersCommand(string? Path, bool IncludeFiles = false) : ServiceCommand;

/// <summary>
/// Validates a set draft without saving anything: rule defects named
/// verbatim, and a parseable schedule answered with its next occurrences so
/// an editor can show what it means rather than what it says (ADR-0037 §2).
/// </summary>
/// <param name="Schedule">The schedule expression, or null/empty for manual-only.</param>
/// <param name="IncludeRules">rules-v1 include rules.</param>
/// <param name="ExcludeRules">rules-v1 exclude rules.</param>
/// <param name="Roots">
/// The draft's source folders. Supplied together with
/// <paramref name="Destinations"/> so the answer can say where this set
/// would actually be durable (FR-SNP-007); omitted, the durability question
/// is simply not asked.
/// </param>
/// <param name="Destinations">The destination names the draft references, by name.</param>
/// <param name="SetId">
/// The set this draft edits, or the id it would be created under (contract
/// 1.49). Named, the draft is judged for the placement condition (ADR-0051)
/// as its save would be; omitted, as a pre-1.49 client omits it, placement is
/// not judged.
/// </param>
/// <param name="FullWalk">
/// The draft's full walk, in the schedule's grammar (contract 1.100,
/// ADR-0189 Amendment 4). Named, a full walk that does not read is a defect
/// in the words its save would refuse it with; omitted or empty, as a
/// pre-1.100 client omits it, nothing is asked of it.
/// </param>
/// <param name="CaptureThroughVolumeSnapshot">
/// Whether the draft asks that its backups capture through a volume snapshot
/// (contract 1.114, ADR-0072 Amendment 8). True, the snapshot helper is asked
/// whether it takes what each root's volume offers, so the answer can say
/// what the setting would give each root; false or omitted, as a pre-1.114
/// client omits it, the helper is asked nothing.
/// </param>
public sealed record ValidateSetDraftCommand(
    string? Schedule,
    IReadOnlyList<string> IncludeRules,
    IReadOnlyList<string> ExcludeRules,
    IReadOnlyList<string>? Roots = null,
    IReadOnlyList<string>? Destinations = null,
    string? SetId = null,
    string? FullWalk = null,
    bool? CaptureThroughVolumeSnapshot = null) : ServiceCommand;

/// <summary>
/// Walks a set's source now — under its saved root and rules, or a draft's —
/// and reports what changed against the set's latest snapshot: new, updated,
/// metadata-only, moved, deleted, and no-longer-included files, counts always
/// exact and paths sampled per bucket (ADR-0038, FR-SVC-009). A dry scan on
/// the reader lane; no content is opened and nothing is captured.
/// </summary>
/// <param name="SetName">
/// The set to compare; null compares the default (first) set. A name that
/// resolves to no set is still answered when draft roots are given — the
/// walk classifies against an empty baseline, which is what an editor
/// building a brand-new set needs (ADR-0040).
/// </param>
/// <param name="Root">A draft root to walk instead of the saved ones; null walks the saved roots.</param>
/// <param name="IncludeRules">Draft include rules; null compares under the saved rules.</param>
/// <param name="ExcludeRules">Draft exclude rules; null compares under the saved rules.</param>
/// <param name="SampleLimit">The most paths any bucket carries; null takes 20, capped at 200.</param>
/// <param name="Roots">Draft roots (ADR-0040); wins over <paramref name="Root"/> when present.</param>
/// <param name="Source">
/// A restore source of the set the caller unlocked with the passphrase
/// (contract 1.56, FR-WOR-007): with one, the deleted and no-longer-included
/// buckets name their files. Without one they are counted and their names
/// withheld, because only the backup holds them; every other bucket names
/// what is on disk now either way.
/// </param>
public sealed record PreviewSetChangesCommand(
    string? SetName,
    string? Root = null,
    IReadOnlyList<string>? IncludeRules = null,
    IReadOnlyList<string>? ExcludeRules = null,
    int? SampleLimit = null,
    IReadOnlyList<BackupRootDescriptor>? Roots = null,
    string? Source = null) : ServiceCommand;

/// <summary>
/// Issues a one-time pairing invite (ADR-0030 Amendment 3): the code this
/// returns, spoken to the other operator, is what authenticates their
/// device's pairing dial. Issuing it is this side's approval — role, label
/// and terms are committed here, not at connection time.
/// </summary>
/// <param name="Label">What to call the peer that redeems it.</param>
/// <param name="Role">The role recorded for that peer: <c>stores-here</c>, <c>stores-for-us</c>, or <c>both</c>.</param>
/// <param name="QuotaBytes">The storage ceiling offered when the peer stores here; null or 0 declares none.</param>
/// <param name="TimeToLiveMinutes">How long the invite stays redeemable; null takes the default day.</param>
public sealed record CreatePairingInviteCommand(
    string Label, string Role, ulong? QuotaBytes, int? TimeToLiveMinutes) : ServiceCommand;

/// <summary>Lists pending and consumed pairing invites — never their codes.</summary>
public sealed record ListPairingInvitesCommand : ServiceCommand;

/// <summary>Revokes one pending pairing invite.</summary>
/// <param name="InviteId">The invite's identifier, from the listing.</param>
public sealed record RevokePairingInviteCommand(string InviteId) : ServiceCommand;

/// <summary>
/// Pairs with a remote service using an invite its operator issued (ADR-0030
/// Amendment 3): this service dials the endpoint, proves possession of the
/// code, verifies the far side proves it too, and pins the grant. Entering
/// the code is this side's approval.
/// </summary>
/// <param name="Code">The invite code, as spoken by the other operator.</param>
/// <param name="Host">The remote service's host.</param>
/// <param name="Port">The remote service's port.</param>
/// <param name="Label">What to call the paired peer here.</param>
public sealed record PairWithInviteCommand(string Code, string Host, int Port, string Label) : ServiceCommand;

/// <summary>
/// Lists the durable notices — the events awaiting a person (FR-DEST-008),
/// structured so a client can show age and acknowledge by identity rather
/// than parsing the status strings.
/// </summary>
/// <param name="IncludeAcknowledged">
/// Whether to include notices a person has already acknowledged — they stay
/// on record; the default answers only what still awaits one.
/// </param>
public sealed record ListNoticesCommand(bool IncludeAcknowledged = false) : ServiceCommand;

/// <summary>
/// Acknowledges one notice (FR-DEST-008): a person has seen it. The notice
/// stays on record; it merely stops demanding attention.
/// </summary>
/// <param name="Id">The notice's identifier, from the listing.</param>
public sealed record AcknowledgeNoticeCommand(string Id) : ServiceCommand;

/// <summary>
/// Names the backup's files a notice left out (FR-WOR-007, ADR-0089
/// Amendment 1): a notice counts what it found, and the names are answered
/// only through a source the notice's set's passphrase unlocked, held by the
/// caller's session — the proof every look at a backup's files asks for.
/// </summary>
/// <param name="NoticeId">The notice's identifier, from the listing.</param>
/// <param name="Source">
/// A source of the notice's set, opened under a verified restore grant by
/// this session. Not needed for a notice that names no files, which answers
/// none.
/// </param>
public sealed record NoticeNamesCommand(string NoticeId, string? Source = null) : ServiceCommand;

/// <summary>
/// Stores the credential an object-store destination's requests are
/// authorised by (contract 1.60, ADR-0091; contract 1.61, ADR-0093): an
/// S3-compatible store's access key, or an Azure Blob container's account
/// key or shared access signature. The secret arrives only as an envelope
/// sealed to the service's published recipient key, where it was typed, as
/// every secret that crosses this surface does (NFR-SEC-009); the service
/// opens it into its own state directory, owner-only, and never into the
/// configuration file, an export, a diagnostic bundle or a log (NFR-SEC-006,
/// NFR-SEC-012). Nothing ever answers it back.
/// </summary>
/// <param name="DestinationName">The <c>s3</c> or <c>azure-blob</c> destination, by name.</param>
/// <param name="AccessKeyId">
/// The access key id the store knows the key by, which every request carries
/// in clear — for an access key, and for nothing else.
/// </param>
/// <param name="Envelope">The secret, sealed to the service's recipient key for its kind, as hex.</param>
/// <param name="Kind">
/// What the envelope carries: <c>access-key</c> (an S3-compatible store's
/// secret access key, and what a pre-1.61 request that names no kind means),
/// <c>shared-key</c> (an Azure Blob account key) or <c>sas</c> (a shared
/// access signature for the container).
/// </param>
public sealed record SetDestinationCredentialsCommand(
    string DestinationName, string? AccessKeyId, string Envelope, string? Kind = null) : ServiceCommand;

/// <summary>
/// Ends a pairing (ADR-0030 Amendment 2): announces the termination to the
/// peer when asked and reachable, then revokes the grant locally, leaving a
/// tombstone so the peer's next dial is told <c>revoked</c> rather than
/// <c>never paired</c>. Refused while a configured destination references
/// the fingerprint — a revocation must not silently break what sets sync to.
/// </summary>
/// <param name="Fingerprint">The pairing's fingerprint, or an unambiguous prefix of it.</param>
/// <param name="Notify">Whether to announce the ending to the peer before revoking.</param>
/// <param name="Endpoint">
/// Where to dial the announcement, as <c>host:port</c>; null consults the
/// configured destinations — which the honest order (destination deleted
/// first) has usually just emptied, so a caller that knows the address says
/// it here, exactly as the agent verb's <c>--to</c> does.
/// </param>
public sealed record UnpairCommand(string Fingerprint, bool Notify = true, string? Endpoint = null) : ServiceCommand;

/// <summary>
/// Every replica stored here and whose it is (contract 1.31;
/// [ADR-0053](../../docs/adr/0053-peer-claim-and-configuration-recovery.md)
/// §3) — the operator's view of the attribution ledger. Local callers only.
/// </summary>
public sealed record ListReplicaAttributionsCommand : ServiceCommand;

/// <summary>
/// The receipts filed under this installation's state directory (contract
/// 1.33): deletion receipts
/// ([ADR-0063](../../docs/adr/0063-deletion-receipts.md)) and replication
/// receipts ([ADR-0064](../../docs/adr/0064-replication-receipts.md)), the
/// ones this device signed as a destination and the ones it verified as a
/// commander, interleaved newest first. An audit listing of facts the peer
/// already stated under its own signature, so any signed-in role and any
/// caller scope may read it.
/// </summary>
/// <param name="Kind"><c>deletion</c> or <c>replication</c>, or null for both.</param>
/// <param name="Set">Only receipts this installation filed as the commander of the named set, or null.</param>
/// <param name="Repository">Only receipts for one repository, by its id as 32 hex digits, or null.</param>
/// <param name="Limit">At most this many, newest first; null for every one.</param>
public sealed record ListReceiptsCommand(
    string? Kind = null, string? Set = null, string? Repository = null, int? Limit = null) : ServiceCommand;

/// <summary>
/// Points a replica stored here at a different paired device (contract 1.31;
/// [ADR-0053](../../docs/adr/0053-peer-claim-and-configuration-recovery.md)
/// §3): the operator's override for the one replica the passphrase-only
/// claim cannot reach — one attributed before the claim key existed, by a
/// machine that died before any later offer could publish one. Owner-only,
/// local callers only, and refused by name for a replica that carries a
/// claim key: its owner proves ownership with the passphrase, and the
/// override must not stand in for that proof.
/// </summary>
/// <param name="RepositoryId">The replica's repository id, lower-hex — the name of its directory under <c>replicas</c>.</param>
/// <param name="Fingerprint">The new owner's fingerprint, or an unambiguous prefix of it; it must be paired here as a device that stores here.</param>
public sealed record ReattributeReplicaCommand(string RepositoryId, string Fingerprint) : ServiceCommand;

/// <summary>
/// Acknowledges the claim that moved a replica stored here (contract 1.41,
/// FR-DR-005): the device that proved the owner's passphrase may then
/// instruct retention for it, held to its grant's retention floor like any
/// owner. Until then its instructions are refused whole
/// (peer-protocol 06 §3). Reading was never held. Owner-only and local
/// callers only, like the operator's re-attribution: whether to trust a
/// claim is this machine's owner's decision. A replica with no claim
/// awaiting acknowledgement answers that nothing changed.
/// </summary>
/// <param name="RepositoryId">The replica's repository id, lower-hex — the name of its directory under <c>replicas</c>.</param>
public sealed record AcknowledgeReplicaClaimCommand(string RepositoryId) : ServiceCommand;

/// <summary>Runs a backup now, outside the schedule.</summary>
/// <param name="SetName">The set to run; null runs the default set.</param>
/// <param name="Full">
/// Whether to ignore prior versions and re-capture everything, reading every
/// file again. A full backup walks every folder too.
/// </param>
/// <param name="WalkInFull">
/// Whether the backup walks every folder, told nothing of what changed, as a
/// set's full walk does (contract 1.112, ADR-0189 Amendment 6). A file
/// unchanged by its metadata is still reused, not read again. False, which a
/// client before 1.112 sends by saying nothing, lets the change journal say.
/// </param>
public sealed record RunBackupCommand(string? SetName, bool Full, bool WalkInFull = false) : ServiceCommand;

/// <summary>
/// Stops a running job. Cancellation is a first-class command (ADR-0029 §4),
/// not a signal — a cancelled job records <c>Cancelled</c> rather than staying
/// in whatever state it happened to reach.
/// </summary>
/// <param name="JobId">The job to stop.</param>
public sealed record CancelJobCommand(string JobId) : ServiceCommand;

/// <summary>Lists jobs, most recent last.</summary>
/// <param name="ActiveOnly">Whether to omit finished jobs.</param>
/// <param name="Limit">
/// Keep only the newest this-many rows (contract 1.22). Null keeps the
/// pre-1.22 meaning — everything — but the journal grows for the life of the
/// installation and <see cref="Transport.FrameCodec.MaximumFrameBytes"/> caps
/// a reply, so a history view should bound its ask.
/// </param>
public sealed record ListJobsCommand(bool ActiveOnly, int? Limit = null) : ServiceCommand;

/// <summary>
/// What a completed run changed, against its predecessor (contract 1.22,
/// ADR-0050): the committed snapshot diffed with the set's previous one in
/// the catalogue — exact counts, bounded samples. Refused for a run that
/// committed no snapshot: a failed or cancelled run has nothing to diff.
/// </summary>
/// <param name="JobId">The journal row whose run is asked about.</param>
/// <param name="SampleLimit">Paths per bucket; clamped by the service.</param>
/// <param name="Source">
/// A restore source of the run's set the caller unlocked with the passphrase
/// (contract 1.56, FR-WOR-007). Required: the paths are the backup's.
/// </param>
public sealed record JobChangesCommand(string JobId, int? SampleLimit = null, string? Source = null) : ServiceCommand;

/// <summary>
/// What a completed run could not capture (contract 1.22, ADR-0050): the
/// snapshot's error manifest read back — each failure's path, typed reason
/// and the scanner's own words. A clean run answers zero.
/// </summary>
/// <param name="JobId">The journal row whose run is asked about.</param>
/// <param name="SampleLimit">Failures listed; clamped by the service.</param>
/// <param name="Source">
/// A restore source of the run's set the caller unlocked with the passphrase
/// (contract 1.56, FR-WOR-007). Required: the paths are the backup's.
/// </param>
public sealed record JobFailuresCommand(string JobId, int? SampleLimit = null, string? Source = null) : ServiceCommand;

/// <summary>Lists committed snapshots.</summary>
public sealed record ListSnapshotsCommand : ServiceCommand;

/// <summary>Lists one directory inside a snapshot.</summary>
/// <param name="SnapshotId">The snapshot, hex-encoded.</param>
/// <param name="Path">The directory within the snapshot; null lists the root.</param>
/// <param name="Source">An open restore source to read from (ADR-0041); null reads the staging archives.</param>
public sealed record ListDirectoryCommand(
    string SnapshotId, string? Path, string? Source = null) : ServiceCommand;

/// <summary>Plans a restore without performing it.</summary>
/// <param name="SnapshotId">The snapshot, hex-encoded.</param>
/// <param name="Path">The subtree to restore; null plans the whole snapshot.</param>
/// <param name="Source">An open restore source to read from (ADR-0041); null reads the staging archives.</param>
/// <param name="Paths">
/// Several subtrees in one plan — one run, one receipt (ADR-0041). Wins over
/// <paramref name="Path"/> when present, exactly as the set descriptor's
/// roots win over its root.
/// </param>
/// <param name="OutputDirectory">
/// Where the run would write, as <see cref="RunRestoreCommand"/> names it
/// (contract 1.53, FR-RST-003). With this or an <c>original</c>
/// <paramref name="Target"/>, the plan measures the room the run needs there
/// against what is free, and a shortfall is a conflict too. Without either,
/// it measures nothing, as before 1.53.
/// </param>
/// <param name="Target">The run's target, as <see cref="RunRestoreCommand"/> takes it.</param>
/// <param name="Existing">The run's existing-file policy, as <see cref="RunRestoreCommand"/> takes it.</param>
/// <param name="InPlace">Whether the run would land in place, as <see cref="RunRestoreCommand"/> takes it.</param>
/// <param name="Resume">
/// The run the planned run resumes, as <see cref="RunRestoreCommand"/> takes
/// it (contract 1.72, FR-RST-008, ADR-0120): the plan is measured where that
/// run landed, as the resume will meet it, crediting each file already there
/// at its length, and says how many there are. A quarantined run's folder
/// must be there. Null plans a run that resumes nothing.
/// </param>
public sealed record PlanRestoreCommand(
    string SnapshotId,
    string? Path,
    string? Source = null,
    IReadOnlyList<string>? Paths = null,
    string? OutputDirectory = null,
    string? Target = null,
    string? Existing = null,
    bool InPlace = false,
    string? Resume = null) : ServiceCommand;

/// <summary>
/// Performs a restore. The output directory is a path <b>on the machine running
/// the service</b>: a restore commanded remotely writes there and the client is
/// told what happened, never sent the files (ADR-0028 §6).
/// </summary>
/// <param name="SnapshotId">The snapshot, hex-encoded.</param>
/// <param name="Path">The subtree to restore; null restores the whole snapshot.</param>
/// <param name="OutputDirectory">Where to write, on the service's machine.</param>
/// <param name="Source">An open restore source to read from (ADR-0041); null reads the staging archives.</param>
/// <param name="Paths">Several subtrees in one run; wins over <paramref name="Path"/> when present.</param>
/// <param name="Target">
/// <c>folder</c> (default) writes under <paramref name="OutputDirectory"/>;
/// <c>original</c> writes each subtree back where it was captured — the set's
/// configured root folders, label-mapped for a multi-root set (ADR-0040) —
/// and ignores <paramref name="OutputDirectory"/>. Original is in-place by
/// definition.
/// </param>
/// <param name="Existing">
/// What to do about a file already at a destination: null preserves it into
/// the displaced store (today's default), <c>rename</c> keeps it untouched
/// and writes the restored copy beside it with a dated suffix, and
/// <c>overwrite</c> replaces it — destructive, and never a default
/// (FR-RST-006's explicit choice).
/// </param>
/// <param name="InPlace">
/// Whether restored content lands directly where pointed rather than under
/// the quarantine directory. False keeps today's quarantine default; the
/// wizard's confirmed flow sends true.
/// </param>
/// <param name="IgnoreFreeSpace">
/// Whether to run although the volume it writes to looks too small (contract
/// 1.53, FR-RST-003). False, the default, refuses such a run before anything
/// is written, naming the space needed, the space free and where. The
/// estimate errs high, and a volume that compresses what it stores can hold
/// more than it says, so a person who knows theirs does may go on.
/// </param>
/// <param name="Resume">
/// The run this one resumes (contract 1.67, FR-RST-008, ADR-0109), by its
/// sixteen lowercase hex digits: the name of the folder it landed in under
/// the quarantine. A quarantined run lands in that folder, which must be
/// there; one in place or at the original location lands where any run
/// does. Either way a file already holding the snapshot's content is left as
/// it stands, and the rest land as any run lands them. Under <c>rename</c>
/// that includes a copy beside a file in the way, under a name the restore
/// writes beside (ADR-0109 Amendment 1). Null resumes nothing.
/// </param>
/// <param name="AcknowledgeWiderAccess">
/// Whether to run although a folder it writes to would open a file wider than
/// it was (contract 1.80, FR-RST-003, ADR-0178 Amendment 1): the file's
/// descriptor names an account the machine does not know, so it is not
/// written, and the folder gives some account access the file's own did not.
/// False, the default, refuses such a run before anything is written, naming
/// the files, the folders and the accounts that gain, as the plan does.
/// </param>
public sealed record RunRestoreCommand(
    string SnapshotId,
    string? Path,
    string OutputDirectory,
    string? Source = null,
    IReadOnlyList<string>? Paths = null,
    string? Target = null,
    string? Existing = null,
    bool InPlace = false,
    bool IgnoreFreeSpace = false,
    string? Resume = null,
    bool AcknowledgeWiderAccess = false) : ServiceCommand;

/// <summary>
/// Lists the restore runs the service began and has not seen finish
/// (contract 1.71, FR-RST-008, ADR-0115): each one stopped, failed files, or
/// was cut short with the service, and none under way.
/// </summary>
/// <remarks>
/// It names none of the backup's files, so it needs no restore source: what
/// each run was asked stays with the service, which asks it again on a
/// resume.
/// </remarks>
public sealed record ListRestoreRunsCommand : ServiceCommand;

/// <summary>
/// Lists the restore receipts the service keeps (contract 1.73, FR-RST-004,
/// ADR-0125), newest first by when each run ended.
/// </summary>
/// <remarks>
/// It names none of the backup's files, so it needs no restore source: each
/// receipt is answered as what became of its run's files and where it wrote
/// them, never the paths.
/// </remarks>
/// <param name="Limit">At most this many of the newest, or null for every one kept.</param>
public sealed record ListRestoreReceiptsCommand(int? Limit = null) : ServiceCommand;

/// <summary>
/// Reads one kept restore receipt's files that its run did not restore
/// (contract 1.75, FR-RST-004, ADR-0127): those that failed, were skipped or
/// were degraded, with what became of each and why.
/// </summary>
/// <remarks>
/// A receipt's paths are the backup's file names, so this is answered only
/// through a source of the set the receipt records, unlocked with that set's
/// passphrase by the session that asks (FR-WOR-007).
/// </remarks>
/// <param name="Run">The run whose receipt to read, as <see cref="ListRestoreReceiptsCommand"/> names it.</param>
/// <param name="Source">An open restore source of the receipt's set, unlocked with its passphrase.</param>
/// <param name="Limit">At most this many of the files, in the receipt's order, or null for the service's own bound.</param>
public sealed record GetRestoreReceiptCommand(string Run, string? Source = null, int? Limit = null) : ServiceCommand;

/// <summary>
/// Resumes a restore run left unfinished by its name alone (contract 1.71,
/// FR-RST-008, ADR-0115): the service runs it again as it was asked, as a
/// resume (ADR-0109), and answers as <see cref="RunRestoreCommand"/> does.
/// </summary>
/// <param name="Run">The run, as <see cref="ListRestoreRunsCommand"/> or the run's own result names it.</param>
/// <param name="Source">An open restore source of the run's snapshot to read from; null reads the staging archives.</param>
/// <param name="IgnoreFreeSpace">Whether to run although the volume looks too small, as <see cref="RunRestoreCommand"/> takes it.</param>
/// <param name="AcknowledgeWiderAccess">
/// Whether to run although a folder would open a file wider than it was, as
/// <see cref="RunRestoreCommand"/> takes it (contract 1.80). The run's own
/// acknowledgement is not kept with it, so a resume asks again.
/// </param>
public sealed record ResumeRestoreCommand(
    string Run, string? Source = null, bool IgnoreFreeSpace = false, bool AcknowledgeWiderAccess = false) : ServiceCommand;

/// <summary>
/// Plans the resume of a restore run left unfinished, by its name alone
/// (contract 1.72, FR-RST-008, ADR-0120): the service plans the run as it was
/// asked, as <see cref="PlanRestoreCommand"/> with <c>resume</c> naming it,
/// and answers as that does. Nothing is restored, and the run stays
/// unfinished.
/// </summary>
/// <param name="Run">The run, as <see cref="ListRestoreRunsCommand"/> names it.</param>
/// <param name="Source">An open restore source of the run's snapshot to read from; null reads the staging archives.</param>
public sealed record PlanResumeRestoreCommand(string Run, string? Source = null) : ServiceCommand;

/// <summary>
/// Lets a restore run left unfinished go (contract 1.71, ADR-0115): the
/// service names it no more and resolves its notice. What it landed stays
/// where it landed, and is still resumed by its folder's name (ADR-0109).
/// </summary>
/// <param name="Run">The run, as <see cref="ListRestoreRunsCommand"/> names it.</param>
public sealed record ForgetRestoreRunCommand(string Run) : ServiceCommand;

/// <summary>
/// Lets a restore receipt the service keeps go (contract 1.79, FR-RST-004,
/// ADR-0140): the service removes that run's receipt, and every other run's
/// stays.
/// </summary>
/// <param name="Run">The run whose receipt to let go, as <see cref="ListRestoreReceiptsCommand"/> names it.</param>
public sealed record ForgetRestoreReceiptCommand(string Run) : ServiceCommand;

/// <summary>
/// Opens a restore source (ADR-0041): the place a guided restore reads from —
/// the set's own staging archive, a local-path destination's replica, or a
/// paired peer's replica over the retrieval session. The service opens the
/// repository, prepares a catalogue for it, and answers a handle plus the
/// snapshots it holds; the handle feeds the source-aware verbs until closed
/// or idle-expired.
/// </summary>
/// <param name="SetName">The backup set whose repository to open — sources are per-set, one repository each (ADR-0034).</param>
/// <param name="DestinationName">The destination whose replica to read; null opens the set's staging archive.</param>
/// <param name="Envelope">
/// A restore grant for a write-only set (ADR-0042 §5): the derived sealing
/// scalar, sealed end-to-end to this service's published recipient key and
/// rendered as hex. The one shape of key material NFR-SEC-009 permits on the
/// contract — opaque to every relay, opened only inside the service, held
/// only for the source handle's life. Null opens the structure plane only.
/// </param>
public sealed record OpenRestoreSourceCommand(
    string SetName, string? DestinationName = null, string? Envelope = null) : ServiceCommand;

/// <summary>
/// Provisions a backup set as a write-only repository (ADR-0042 §4, §10) —
/// both ceremonies in one verb. The admin client derives the write bundle
/// from the passphrase, seals it to this service's published recipient key,
/// and sends the envelope; the service opens it and either <b>creates</b> the
/// v2 repository (no descriptor at the staging path yet) or <b>adopts</b> an
/// existing one (descriptor present — a moved archive or a lost state
/// directory — after proving the derived sealing public key matches the
/// descriptor's; a mismatch is a wrong passphrase and is refused). The
/// passphrase itself never crosses this contract.
/// </summary>
/// <param name="SetName">The backup set to provision.</param>
/// <param name="Envelope">
/// The provisioning envelope — write bundle plus KDF salt and parameters —
/// sealed to the service's recipient key and rendered as hex (NFR-SEC-009's
/// permitted shape).
/// </param>
public sealed record ProvisionWriteOnlySetCommand(string SetName, string Envelope) : ServiceCommand;

/// <summary>
/// First-run setup: gives this installation the passphrase everything
/// derives from (ADR-0044 §2, FR-SVC-011).
/// </summary>
/// <remarks>
/// <para>
/// The same ceremony as <see cref="ProvisionWriteOnlySetCommand"/> and the
/// same sealed shape, addressed to the <b>installation</b> rather than to a
/// named set — because a service on its first run has no sets, which is
/// precisely the state this verb exists to leave behind. The client mints the
/// salt, derives in its own process, seals to this service's published
/// recipient key, and sends hex; the passphrase never crosses this contract.
/// </para>
/// <para>
/// Every set's staging archive is then created from the stored credential on
/// that set's first backup. There is no second setup: a v2 passphrase can
/// never change (ADR-0042 §11), so a repeat is refused rather than obeyed —
/// obeying it would mint a second, unrelated root and strand every archive
/// written under the first.
/// </para>
/// <para>
/// <b>Local callers only.</b> Choosing the one secret that can never be
/// changed sits inside the line ADR-0028 §6 already draws around remote
/// clients; a paired remote console is refused.
/// </para>
/// </remarks>
/// <param name="Envelope">
/// The provisioning envelope — write bundle plus KDF salt and parameters —
/// sealed to the service's recipient key and rendered as hex (NFR-SEC-009's
/// permitted shape, NFR-SEC-011).
/// </param>
public sealed record ProvisionInstallationCommand(string Envelope) : ServiceCommand;

/// <summary>
/// Lists the archives a declared destination holds, by descriptor alone
/// (ADR-0061 §2, contract 1.30): what a rebuilt machine pointed at the drive
/// its backups are on sees before it holds any credential.
/// </summary>
/// <remarks>
/// Credential-free by construction. Every fact in the answer is read from
/// the unencrypted descriptor or counted from cleartext object names, so the
/// verb reveals nothing a directory listing of the destination would not;
/// the sealing public key it carries is the verifier a client compares its
/// own derivation against before sending anything.
/// </remarks>
/// <param name="DestinationName">The declared destination to look in.</param>
public sealed record DiscoverArchivesCommand(string DestinationName) : ServiceCommand;

/// <summary>
/// Adopts one of a destination's archives under its original repository id
/// and set id (ADR-0061 §3): the set is re-declared from the shape the
/// archive records — name, roots, schedule, rules — the metadata is copied
/// beside the state, the credential stored, and the destination's ledger
/// seeded so the next backup is incremental against the replica.
/// </summary>
/// <remarks>
/// <para>
/// The same sealed shape as <see cref="ProvisionWriteOnlySetCommand"/>, but
/// derived against the <em>discovered</em> archive's salt and parameters
/// rather than the installation's: the rebuilt machine's own salt is new,
/// and only a credential derived under the archive's opens it. The service
/// proves the derived sealing public key against the descriptor before it
/// stores anything.
/// </para>
/// <para>
/// The optional fields override what the archive records, field by field,
/// and are required exactly when the archive records nothing to take —
/// an archive written for no configured set, or before the shape was
/// recorded. A recorded root that does not exist on this machine is
/// reported, never refused: the preview flags it, and the person re-points
/// it through <paramref name="Roots"/> at confirmation or edits the set.
/// </para>
/// <para>
/// Since 1.42 an adoption is confirmed (FR-DR-009): <paramref name="Confirmation"/>
/// is the token <see cref="PreviewAdoptionCommand"/> answered with, so the
/// shape that takes effect is the shape a person was shown. Without one the
/// command is refused, and with one the archive no longer matches it is
/// refused as changed.
/// </para>
/// </remarks>
/// <param name="DestinationName">The declared destination holding the archive.</param>
/// <param name="RepositoryId">The archive's repository id, 32 hex, as discovery listed it.</param>
/// <param name="Envelope">
/// The provisioning envelope — write bundle plus the archive's KDF salt and
/// parameters — sealed to the service's recipient key and rendered as hex
/// (NFR-SEC-009's permitted shape).
/// </param>
/// <param name="SetName">The set's name; null takes the recorded one.</param>
/// <param name="Roots">The set's roots; null takes the recorded ones.</param>
/// <param name="Schedule">The set's schedule; null takes the recorded one.</param>
/// <param name="Priority">The set's priority (ADR-0047); null means none.</param>
/// <param name="Confirmation">The preview's confirmation token (FR-DR-009); required.</param>
public sealed record AdoptArchiveCommand(
    string DestinationName,
    string RepositoryId,
    string Envelope,
    string? SetName = null,
    IReadOnlyList<BackupRootDescriptor>? Roots = null,
    string? Schedule = null,
    int? Priority = null,
    string? Confirmation = null) : ServiceCommand;

/// <summary>
/// Shows what adopting one of a destination's archives would declare, and
/// changes nothing (FR-DR-009, contract 1.42): the configuration the archive
/// records — name, each root's recorded path and whether it resolves on this
/// machine, schedule, rules and the set's own retention — answered with the
/// confirmation token <see cref="AdoptArchiveCommand"/> must carry.
/// </summary>
/// <remarks>
/// The same envelope and the same proof as adoption: the recorded shape is
/// sealed metadata, so only the passphrase's derivation reads it. Nothing is
/// written — not the catalogue, the metadata copy, the credential, the
/// configuration or the ledger — so a preview can be repeated, abandoned or
/// taken on the wrong archive without anything to undo.
/// </remarks>
/// <param name="DestinationName">The declared destination holding the archive.</param>
/// <param name="RepositoryId">The archive's repository id, 32 hex, as discovery listed it.</param>
/// <param name="Envelope">The provisioning envelope, exactly as <see cref="AdoptArchiveCommand"/> carries it.</param>
public sealed record PreviewAdoptionCommand(
    string DestinationName,
    string RepositoryId,
    string Envelope) : ServiceCommand;

/// <summary>
/// Asks what this service is logging and where it is putting it (ADR-0043 §6,
/// FR-SVC-010).
/// </summary>
/// <remarks>
/// The answer says whether a durable sink exists and <b>never where it is</b>.
/// A client that learned the log's path would have learned a filesystem path
/// from a service that exposes no filesystem access to clients (threat T-16),
/// and a remote console would have learned one on a machine it cannot see.
/// Whoever may read the file already knows the state directory.
/// </remarks>
public sealed record GetDiagnosticsCommand : ServiceCommand;

/// <summary>
/// Changes a level while the service runs (ADR-0043 §6).
/// </summary>
/// <remarks>
/// <para>
/// The reason this is a verb rather than a configuration edit and a restart:
/// the level a machine needs is only ever known once it has already
/// misbehaved, and asking somebody to restart the service to find out why it
/// failed is asking them to destroy the evidence first.
/// </para>
/// <para>
/// The change is <b>in force, not persisted</b>. It lasts until the service
/// stops, at which point <c>config.json</c>'s level applies again — so an
/// afternoon of tracing cannot become a machine that has been logging at trace
/// for eight months because nobody remembered to put it back.
/// </para>
/// <para>
/// <b>Local callers only.</b> Turning the logging up is how an operator makes
/// this machine write more about itself to its own disk; a paired remote
/// console may read the log but not decide what goes into it (ADR-0028 §6).
/// </para>
/// </remarks>
/// <param name="Category">
/// The category prefix to set, matched by longest declared prefix — so
/// <c>FallbackPlan.Repository</c> covers its children. Null sets the default
/// level that applies where no prefix matches.
/// </param>
/// <param name="Level">
/// The level by name: trace, debug, information, warning, error, critical or
/// none. A name nobody recognises is refused naming the ones that exist.
/// </param>
public sealed record SetLogLevelCommand(string? Category, string Level) : ServiceCommand;

/// <summary>
/// Reads a page of the service's in-memory log ring (ADR-0043 §6).
/// </summary>
/// <remarks>
/// <para>
/// Paginated, and not as a courtesy: <c>FrameCodec</c> caps a frame at 8 MiB,
/// so "send me everything" is not a request this contract can answer. A client
/// walks the ring with the cursor the previous page returned.
/// </para>
/// <para>
/// The ring is bounded and drops its oldest records, so a reader that falls far
/// enough behind will find its cursor older than anything still held. That is
/// reported rather than papered over — <c>LogRecordsResult.Dropped</c> says
/// records were missed, which is a different fact from "nothing happened".
/// </para>
/// </remarks>
/// <param name="SinceSequence">
/// The cursor: records after this sequence. Zero starts at the oldest record
/// still held.
/// </param>
/// <param name="MaxRecords">
/// The most records to return in this page. Clamped to a ceiling the frame can
/// carry rather than refused, because a client asking for too many is asking
/// for a page, not committing an error.
/// </param>
/// <param name="MinimumLevel">
/// Records below this level are skipped. Null means everything the ring holds.
/// </param>
public sealed record ReadLogCommand(long SinceSequence, int MaxRecords, string? MinimumLevel = null)
    : ServiceCommand;

/// <summary>
/// Builds one diagnostic bundle: a file a person can send to whoever is helping
/// them (contract 1.52, ADR-0081, architecture 10 §4).
/// </summary>
/// <remarks>
/// <para>
/// The bundle carries the service's log, its versions and environment, its
/// configuration, its status, its open notices and its recent jobs — each
/// rendered the way a record leaving the machine is rendered (ADR-0043 §4 as
/// amended): credentials, keys and recovery material never, identifiers that
/// could correlate the person across stores shortened, and paths, together
/// with any text no type classifies, withheld.
/// </para>
/// <para>
/// The bundle travels back in the result; the service writes no file. A
/// client saves it where its own person chose, which is the only reading of
/// T-16 — the service exposes no filesystem access to clients — that lets a
/// paired console ask for one at all.
/// </para>
/// </remarks>
/// <param name="IncludePaths">
/// The per-bundle opt-in to plaintext paths (NFR-PRIV-003): the folders backed
/// up, where the destinations are, the file and folder names in the log, and
/// the text of errors, which names them more often than not. False, and absent,
/// leaves them out. A paired remote console may not ask for it (ADR-0043 §6).
/// </param>
public sealed record ExportDiagnosticsCommand(bool IncludePaths = false) : ServiceCommand;

/// <summary>
/// Closes a restore source. Idempotent — closing an unknown or already-closed
/// handle acknowledges rather than errors, because a page unloading fires
/// this without awaiting anything.
/// </summary>
/// <param name="SourceId">The handle to release.</param>
public sealed record CloseRestoreSourceCommand(string SourceId) : ServiceCommand;

/// <summary>Verifies stored objects.</summary>
/// <param name="Level">One of <c>locator</c>, <c>digest</c>, <c>records</c>.</param>
public sealed record VerifyCommand(string Level) : ServiceCommand;

/// <summary>Checks repository health and reports findings.</summary>
/// <param name="Level">One of <c>locator</c>, <c>digest</c>, <c>records</c>.</param>
public sealed record CheckCommand(string Level) : ServiceCommand;

/// <summary>
/// Runs a retention pass over every configured set (architecture 07). The
/// dry-run report is always produced; with <paramref name="Apply"/> the
/// condemned are tombstoned and the grace-expired swept — the destructive
/// half, which is why it is not the default (FR-GC-005).
/// </summary>
/// <param name="Apply">False reports only; true tombstones and sweeps.</param>
/// <param name="ReclaimGrant">
/// A collection run's authority to author deletions on a write-only set
/// ([ADR-0055](../../docs/adr/0055-reclaim-authority.md) §6): the derived
/// reclaim sub-root, sealed end-to-end to this service's published recipient
/// key and rendered as hex — the same shape, and the same permitted exception
/// under NFR-SEC-009, as ADR-0042 §5's restore grant. Held for the run and
/// zeroed with it.
/// <para>
/// Null is correct for a dry run, which authors nothing. A set declaring
/// <c>reclaim-authority</c> and applying without one is refused by name
/// rather than falling back to the key it publishes with.
/// </para>
/// </param>
/// <param name="ReclaimGrants">
/// One grant per set, keyed by set id, each in <paramref name="ReclaimGrant"/>'s
/// shape (contract 1.50). A set adopted from a destination keeps the salt it
/// was born under (ADR-0061), so a grant derived under the installation's salt
/// is not its authority. A set the map names is collected under its own entry;
/// one it leaves out falls back to <paramref name="ReclaimGrant"/>, and with
/// neither it is reported and not applied, because a passphrase that opens
/// some sets and not others still lets those it opens be collected. Without
/// a map the command is answered as before 1.50: one grant for every set, or
/// a refusal by name for want of one.
/// </param>
public sealed record RetentionCommand(
    bool Apply,
    string? ReclaimGrant = null,
    IReadOnlyDictionary<string, string>? ReclaimGrants = null) : ServiceCommand;

/// <summary>
/// Deletes snapshots a person names, from the set's staging archive and from
/// every copy of it (FR-GC-013, contract 1.51,
/// [ADR-0080](../../docs/adr/0080-a-person-deletes-a-snapshot.md)). A dry run
/// says what would go and where it is held, and writes nothing. An apply
/// records the request, brings every copy that can be reached in line, and
/// takes the snapshots, and what only they held, out of staging. A copy that
/// cannot be reached holds the deletion until it can, and asking again
/// finishes it.
/// </summary>
/// <param name="SetId">The set the snapshots belong to.</param>
/// <param name="SnapshotIds">The snapshots, as lowercase hex ids.</param>
/// <param name="Apply">False reports only; true requests and carries out the deletion.</param>
/// <param name="ReclaimGrant">
/// The set's reclaim grant, in <see cref="RetentionCommand.ReclaimGrant"/>'s
/// shape (ADR-0055 §6). Needed to apply on a set declaring
/// <c>reclaim-authority</c>, and not for a dry run.
/// </param>
public sealed record DeleteSnapshotsCommand(
    string SetId,
    IReadOnlyList<string> SnapshotIds,
    bool Apply = false,
    string? ReclaimGrant = null) : ServiceCommand
{
    /// <summary>
    /// Who asked, as the connection's gate knows it: the account signed in.
    /// Never on the wire, so a client cannot name somebody else, and the audit
    /// record says <c>cli</c> where no session put a name here.
    /// </summary>
    [JsonIgnore]
    public string? Actor { get; init; }
}

/// <summary>
/// Converges destinations now, outside the schedule (ADR-0034 §3,
/// FR-DEST-002): one sync per matching <c>(set, destination)</c> pair,
/// answered when they have run so the result reflects the refreshed ledger.
/// </summary>
/// <param name="BackupSetName">The set to sync; null syncs every configured set.</param>
/// <param name="DestinationName">The destination to sync; null syncs each set's every destination.</param>
public sealed record SyncCommand(string? BackupSetName, string? DestinationName) : ServiceCommand;

/// <summary>
/// Asks what a destination can still be trusted for, at one of three depths
/// (FR-DEST-001, FR-VER-002, FR-VER-004).
/// </summary>
/// <remarks>
/// One verb with a depth, rather than several that drift apart: probe asks
/// whether the destination could take a backup at all, the default reads one
/// bounded segment of its stored bytes, and full reads every one of them.
/// Aimed at a <i>destination</i>, where <see cref="VerifyCommand"/> sweeps the
/// hub's own staging archives at a chosen level.
/// </remarks>
/// <param name="BackupSetName">The set to verify; null takes every configured set.</param>
/// <param name="DestinationName">The destination to verify; null takes each set's every destination.</param>
/// <param name="Full">
/// False reads one bounded segment, as the scheduled sweep does; true keeps
/// going until the circuit closes, which is what a recovery drill wants
/// (FR-VER-004). Ignored when <paramref name="Probe"/> is set.
/// </param>
/// <param name="Probe">
/// Reads nothing: confirms only that the destination could take a backup —
/// the address is usable, the directory exists and accepts writes, or the peer
/// is reachable and still honours the grant. The one depth that answers before
/// the first sync has ever run, which is when a destination is least proven
/// and most trusted.
/// </param>
public sealed record VerifyDestinationCommand(
    string? BackupSetName, string? DestinationName, bool Full, bool Probe = false) : ServiceCommand;

/// <summary>
/// Runs a restore drill now, outside the cadence (FR-DRL-003, ADR-0054
/// Amendment 6): the drill the schedule runs, for each matching
/// <c>(set, destination)</c> pair, answered once each has been recorded.
/// </summary>
/// <remarks>
/// A pair already being drilled is joined rather than drilled twice, and the
/// drill belongs to the service, so a caller who stops waiting does not cut it
/// short. A pair with nothing there to restore — a set with no snapshot yet, a
/// destination nothing has been copied to — is said and not drilled.
/// </remarks>
/// <param name="BackupSetName">The set to drill; null drills every configured set.</param>
/// <param name="DestinationName">The destination to drill; null drills each set's every destination.</param>
public sealed record RunDrillCommand(string? BackupSetName, string? DestinationName) : ServiceCommand;

/// <summary>
/// Retires a direct-ship set's staging archive (ADR-0046, contract 1.18):
/// deletes the local copy a migrated set no longer publishes into. Refused
/// by name while the set is not direct-ship, or while staging holds any
/// object that has not reached a destination — retirement must never be the
/// act that loses the last copy of anything.
/// </summary>
/// <param name="SetName">The set whose staging archive to retire.</param>
public sealed record RetireStagingCommand(string SetName) : ServiceCommand;

/// <summary>
/// Upgrades one set's repository to the latest format this build writes
/// (ADR-0066, contract 1.36): appends a signed format-upgrade record, so
/// the set writes the newer format from its next blob or index delta while
/// everything already sealed stays readable exactly as it is. There is no version
/// parameter — the service upgrades to the one version it can write, so a
/// client cannot ask for a format this build would not understand. The act
/// cannot be undone: nothing removes the record and nothing rewrites a
/// sealed blob.
/// </summary>
/// <param name="SetName">The set whose repository to upgrade.</param>
public sealed record UpgradeSetFormatCommand(string SetName) : ServiceCommand;

/// <summary>Reports the user-level protection status per set (architecture 10 §1).</summary>
public sealed record GetStatusCommand : ServiceCommand;

/// <summary>Exports the client configuration, which holds no secrets.</summary>
public sealed record ExportConfigurationCommand : ServiceCommand;

/// <summary>Reports what this service is and what it is doing.</summary>
public sealed record DescribeServiceCommand : ServiceCommand;
