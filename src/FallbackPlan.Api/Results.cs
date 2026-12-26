using System.Text.Json.Serialization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.Api.Resources;

namespace FallbackPlan.Api;

/// <summary>Why a command did not succeed. A closed set, so a client can branch on it.</summary>
public enum ServiceErrorReason
{
    /// <summary>The command named something that does not exist.</summary>
    NotFound = 0,

    /// <summary>The command was malformed or its arguments were invalid.</summary>
    InvalidArgument = 1,

    /// <summary>The service declined on policy grounds — not a failure, a rule.</summary>
    Refused = 2,

    /// <summary>The service could not do this now, but might later.</summary>
    Unavailable = 3,

    /// <summary>The operation ran and failed.</summary>
    Failed = 4,

    /// <summary>The operation was cancelled.</summary>
    Cancelled = 5,

    /// <summary>The client and service speak incompatible contract versions.</summary>
    VersionMismatch = 6,
}

/// <summary>
/// Why a refusal came for want of a session, so a client knows to ask the
/// person to sign in by a mark rather than by the refusal's words, which are
/// a resource and may be in any language (ADR-0045 2026-12 amendment).
/// </summary>
public enum SessionRefusal
{
    /// <summary>The command came with no session, and it needs one.</summary>
    NotSignedIn = 0,

    /// <summary>The command came with a session that has lapsed, ended or was never issued.</summary>
    NotCurrent = 1,
}

/// <summary>
/// A command's outcome. Expected outcomes are <b>results, not exceptions</b>
/// (NFR-PORT-004): an exception crossing a process boundary loses its type, its
/// stack means nothing on the other side, and the client is left to parse a
/// message. Every failure a caller might reasonably handle is
/// <see cref="ServiceError"/>.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "result")]
[JsonDerivedType(typeof(ServiceError), "error")]
[JsonDerivedType(typeof(AcknowledgedResult), "acknowledged")]
[JsonDerivedType(typeof(BackupSetsResult), "backup_sets")]
[JsonDerivedType(typeof(JobAcceptedResult), "job_accepted")]
[JsonDerivedType(typeof(JobsResult), "jobs")]
[JsonDerivedType(typeof(JobChangesResult), "job_changes")]
[JsonDerivedType(typeof(JobFailuresResult), "job_failures")]
[JsonDerivedType(typeof(SnapshotsResult), "snapshots")]
[JsonDerivedType(typeof(DirectoryResult), "directory")]
[JsonDerivedType(typeof(RestorePlanResult), "restore_plan")]
[JsonDerivedType(typeof(RestoreResult), "restore")]
[JsonDerivedType(typeof(RestoreRunsResult), "restore_runs")]
[JsonDerivedType(typeof(RestoreReceiptsResult), "restore_receipts")]
[JsonDerivedType(typeof(RestoreReceiptResult), "restore_receipt")]
[JsonDerivedType(typeof(RestoreSourceOpenedResult), "restore_source")]
[JsonDerivedType(typeof(VerificationResult), "verification")]
[JsonDerivedType(typeof(CheckResult), "check")]
[JsonDerivedType(typeof(RetentionResult), "retention")]
[JsonDerivedType(typeof(DeleteSnapshotsResult), "snapshots_deleted")]
[JsonDerivedType(typeof(SyncResult), "sync")]
[JsonDerivedType(typeof(VerifyDestinationResult), "verify_destination")]
[JsonDerivedType(typeof(DrillResult), "drill")]
[JsonDerivedType(typeof(StatusResult), "status")]
[JsonDerivedType(typeof(ConfigurationResult), "configuration")]
[JsonDerivedType(typeof(ServiceDescriptionResult), "service_description")]
[JsonDerivedType(typeof(ArchivesDiscoveredResult), "archives_discovered")]
[JsonDerivedType(typeof(ArchiveAdoptedResult), "archive_adopted")]
[JsonDerivedType(typeof(ConfigurationChangeResult), "configuration_change")]
[JsonDerivedType(typeof(DestinationsResult), "destinations")]
[JsonDerivedType(typeof(ServiceSettingsResult), "service_settings")]
[JsonDerivedType(typeof(PairingsResult), "pairings")]
[JsonDerivedType(typeof(ReplicaAttributionsResult), "replica_attributions")]
[JsonDerivedType(typeof(ReceiptsResult), "receipts_listed")]
[JsonDerivedType(typeof(FolderListingResult), "folder_listing")]
[JsonDerivedType(typeof(SetDraftValidationResult), "set_draft_validation")]
[JsonDerivedType(typeof(SetChangePreviewResult), "set_change_preview")]
[JsonDerivedType(typeof(AdoptionPreviewResult), "adoption_preview")]
[JsonDerivedType(typeof(NoticesResult), "notices")]
[JsonDerivedType(typeof(NoticeNamesResult), "notice_names")]
[JsonDerivedType(typeof(PairingInviteResult), "pairing_invite")]
[JsonDerivedType(typeof(PairingInvitesResult), "pairing_invites")]
[JsonDerivedType(typeof(PairingCompletedResult), "pairing_completed")]
[JsonDerivedType(typeof(DiagnosticsResult), "diagnostics")]
[JsonDerivedType(typeof(LogRecordsResult), "log_records")]
[JsonDerivedType(typeof(DiagnosticBundleResult), "diagnostic_bundle")]
[JsonDerivedType(typeof(SessionResult), "session")]
[JsonDerivedType(typeof(UserListResult), "users")]
public abstract record ServiceResult;

/// <summary>A command that did not succeed, with a reason a client can branch on.</summary>
/// <param name="Reason">The closed-set reason.</param>
/// <param name="Message">What to tell the user.</param>
public sealed record ServiceError(ServiceErrorReason Reason, string Message) : ServiceResult
{
    /// <summary>
    /// Set on a <see cref="ServiceErrorReason.Refused"/> that came for want of
    /// a session, and on no other refusal; null where none was wanted, and
    /// from a pre-1.115 service always.
    /// </summary>
    public SessionRefusal? SessionRefusal { get; init; }
}

/// <summary>A command that succeeded and has nothing to report.</summary>
public sealed record AcknowledgedResult : ServiceResult;

/// <summary>
/// One retention policy, as the contract carries it (ADR-0037). Every field
/// optional; a declared value must be positive — zero is refused as a typo,
/// absent is how "no rule" is said (FR-GC-001's never-destructive default).
/// The deleted-file duration alone reads zero as "none", since its absence
/// already means "as it stands".
/// </summary>
/// <param name="KeepDaily">Keep one snapshot per calendar day, this many days.</param>
/// <param name="KeepWeekly">Keep one per ISO week, this many weeks.</param>
/// <param name="KeepMonthly">Keep one per calendar month, this many months.</param>
/// <param name="MinGenerations">The floor the other rules cannot override.</param>
/// <param name="DeferralDays">How long retention may wait on a lagging destination before warning (FR-GC-009).</param>
/// <param name="KeepDeletedDays">
/// How many days a file deleted from the sources stays restorable (FR-GC-014,
/// contract 1.62). On an upsert, null keeps what stands, because a pre-1.62
/// client cannot see the field to send it back, and zero clears it.
/// </param>
public sealed record RetentionPolicyDescriptor(
    int? KeepDaily = null,
    int? KeepWeekly = null,
    int? KeepMonthly = null,
    int? MinGenerations = null,
    int? DeferralDays = null,
    int? KeepDeletedDays = null)
{
    /// <summary>Whether every field is absent, the duration's clearing zero aside — the "no policy" spelling.</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        KeepDaily is null && KeepWeekly is null && KeepMonthly is null
        && MinGenerations is null && DeferralDays is null && KeepDeletedDays is null or 0;
}

/// <summary>One capture root of a backup set (ADR-0040).</summary>
/// <param name="Path">The folder to capture.</param>
/// <param name="Label">
/// The root's name inside multi-root snapshots and the first component of
/// its rule subjects; the service materialises one at save time when the
/// caller does not choose.
/// </param>
public sealed record BackupRootDescriptor(string Path, string? Label = null);

/// <summary>One configured backup set, as a client sees it.</summary>
/// <param name="Id">The set's 32-hex identity.</param>
/// <param name="Name">The set's name.</param>
/// <param name="Root">
/// The first captured directory — the pre-1.10 single root, kept for older
/// clients. On an upsert it is read only when <paramref name="Roots"/> is
/// absent.
/// </param>
/// <param name="Schedule">Its schedule expression, or null for manual-only.</param>
/// <param name="IncludeRules">Include rules, in rules-v1 dialect.</param>
/// <param name="ExcludeRules">Exclude rules, in rules-v1 dialect.</param>
/// <param name="Destinations">The declared destination names the set replicates to (FR-DEST-001).</param>
/// <param name="Retention">
/// The set's retention policy. On an upsert, null preserves whatever the set
/// already has (what a 1.6 client always sends), and a policy with every
/// field absent clears it — the difference between not speaking and saying
/// "none" (ADR-0037).
/// </param>
/// <param name="DestinationRetention">
/// Per-destination overrides by destination name. An entry fully replaces the
/// set policy for that destination (FR-GC-010) — there is no field merge. On
/// an upsert, null preserves existing overrides; an empty-policy entry clears
/// that destination's override.
/// </param>
/// <param name="Roots">
/// The capture roots (ADR-0040). Listings always carry them; on an upsert
/// they win over <paramref name="Root"/> when present, and at least one of
/// the two forms must be spoken.
/// </param>
/// <param name="Priority">
/// The set's priority (ADR-0047, contract 1.17): among waiting backups of
/// the same initiation, higher runs first; it never outranks a person. On an
/// upsert, null preserves what the set already has — what a pre-1.17 client
/// always sends.
/// </param>
/// <param name="DirectShip">
/// The set's storage shape (ADR-0046, contract 1.23): true publishes
/// straight into the destinations with no staging archive. No set stages
/// (ADR-0233 §1), so a listing says true of every set, whatever the
/// configuration file says, and an upsert asking for false is refused;
/// null and true both leave the set shipping straight. A service before
/// ADR-0233 may list false, for a set that staged locally and fanned out
/// after.
/// </param>
/// <param name="KdfSalt">
/// The set's archive's Argon2id salt, lowercase hex (contract 1.30): the
/// public half of the derivation a restore grant for THIS set needs. An
/// installation's sets normally share the installation's salt
/// (<c>describe_service</c>), but a set adopted from a destination
/// (ADR-0061) keeps the salt its archive was born under, so a client that
/// derives per set is right for both. Null when the set has no archive
/// yet, and from services before 1.30; on an upsert it is ignored.
/// </param>
/// <param name="KdfMemoryKib">Argon2id memory cost, KiB; null with <paramref name="KdfSalt"/>.</param>
/// <param name="KdfIterations">Argon2id time cost; null with <paramref name="KdfSalt"/>.</param>
/// <param name="KdfParallelism">Argon2id lanes; null with <paramref name="KdfSalt"/>.</param>
/// <param name="SealingPublicKey">
/// The archive's X25519 sealing public key, lowercase hex — the verifier a
/// client compares its derivation against before sending a grant. Null
/// with <paramref name="KdfSalt"/>.
/// </param>
/// <param name="FullWalk">
/// When the set is walked in full whatever the change journal says
/// (ADR-0189, contract 1.82), in the grammar <paramref name="Schedule"/>
/// uses; null in a listing means the default, a week after the last. On an
/// upsert, null preserves what the set already has — what every pre-1.82
/// client sends — empty clears it back to the default, and one that does not
/// read is refused.
/// </param>
/// <param name="LeaveOnlineOnly">
/// Whether the set leaves its online-only files to their cloud provider
/// (ADR-0195, contract 1.89): its backups fetch none, and leave one new or
/// changed out of the snapshot without failing it. A listing says true or
/// false. On an upsert, null preserves what the set already has — what every
/// pre-1.89 client sends.
/// </param>
/// <param name="CaptureThroughVolumeSnapshot">
/// Whether the set's backups capture through a volume snapshot, taken by the
/// snapshot helper (ADR-0072 Amendment 7, contract 1.113): a root none is
/// taken for is read live, and its backup says why. A listing says true or
/// false. On an upsert, null preserves what the set already has — what every
/// pre-1.113 client sends — and a new set that sends none does not ask.
/// </param>
public sealed record BackupSetDescriptor(
    string Id,
    string Name,
    string Root,
    string? Schedule,
    IReadOnlyList<string> IncludeRules,
    IReadOnlyList<string> ExcludeRules,
    IReadOnlyList<string> Destinations,
    RetentionPolicyDescriptor? Retention = null,
    IReadOnlyDictionary<string, RetentionPolicyDescriptor>? DestinationRetention = null,
    IReadOnlyList<BackupRootDescriptor>? Roots = null,
    int? Priority = null,
    bool? DirectShip = null,
    string? KdfSalt = null,
    uint? KdfMemoryKib = null,
    uint? KdfIterations = null,
    byte? KdfParallelism = null,
    string? SealingPublicKey = null,
    string? FullWalk = null,
    bool? LeaveOnlineOnly = null,
    bool? CaptureThroughVolumeSnapshot = null);

/// <summary>
/// One declared destination, as the configuration surface sees it
/// (ADR-0037). Which fields apply depends on <paramref name="Kind"/>:
/// <c>local-path</c> takes a path; <c>peer</c> takes a fingerprint and an
/// endpoint; <c>s3</c> takes an endpoint URL, a bucket, a region and a prefix
/// (contract 1.60); the other schema-reserved cloud kinds take none yet.
/// </summary>
/// <param name="Id">The destination's 32-hex identity; null on an upsert declares a new one.</param>
/// <param name="Name">Its unique name — what sets reference.</param>
/// <param name="Kind">Its kind, in the configuration's spelling.</param>
/// <param name="Path">The directory, for <c>local-path</c>.</param>
/// <param name="Fingerprint">The paired peer's fingerprint, for <c>peer</c>.</param>
/// <param name="Endpoint">
/// The peer's <c>host:port</c>, for <c>peer</c>; the store's base URL, for
/// <c>s3</c>; the account's blob endpoint, for <c>azure-blob</c>, where null
/// means the account's host at the public service.
/// </param>
/// <param name="FailureDomain">The declared failure domain, or null to derive by kind (ADR-0018).</param>
/// <param name="DeepVerifyIntervalDays">How often the deep sweep re-reads it; null takes the default.</param>
/// <param name="AddressDefect">
/// What is syntactically wrong with the declared address, when anything is —
/// reported, never a refusal to load (ADR-0035 §1). Ignored on an upsert.
/// </param>
/// <param name="Priority">
/// The destination's priority (ADR-0047, contract 1.17): among waiting
/// transfers of the same initiation, higher ships first, and a prioritised
/// backup writes to its destinations in this order. On an upsert, null
/// preserves what the declaration already has.
/// </param>
/// <param name="TransferLimit">
/// The rate background work may move bytes to or from it at (ADR-0074,
/// contract 1.44), or null for none. On an upsert, null preserves what the
/// declaration has and an empty text removes the limit.
/// </param>
/// <param name="DrillIntervalDays">
/// How often a restore drill reads from it, in days (ADR-0054, contract 1.44),
/// or null where the declaration states none — the default for a local path,
/// never for a peer. On an upsert, null preserves what the declaration has and
/// zero removes the cadence.
/// </param>
/// <param name="Bucket">The bucket, for <c>s3</c> (contract 1.60, ADR-0091).</param>
/// <param name="Region">The region its signatures are scoped to, for <c>s3</c>; null means the API's default.</param>
/// <param name="Prefix">Where in the bucket or container it writes, for <c>s3</c> or <c>azure-blob</c>; null means its top.</param>
/// <param name="Addressing">How requests name the bucket, <c>path</c> or <c>virtual-host</c>, for <c>s3</c>.</param>
/// <param name="AccessKeyStored">
/// Whether the service holds a credential for it, for <c>s3</c> and
/// <c>azure-blob</c>; the credential itself never crosses back. Ignored on an
/// upsert: <c>set_destination_credentials</c> is how one arrives.
/// </param>
/// <param name="Account">The storage account, for <c>azure-blob</c> (contract 1.61, ADR-0093).</param>
/// <param name="Container">The container in the account, for <c>azure-blob</c>.</param>
/// <param name="AuthorisedBy">
/// Which credential the service holds: <c>access-key</c> for <c>s3</c>;
/// <c>shared-key</c> (the account key) or <c>sas</c> (a shared access
/// signature) for <c>azure-blob</c>; null when it holds none. Ignored on an upsert.
/// </param>
/// <param name="SignatureExpires">
/// When the held shared access signature stops being honoured, as the token
/// states it, ISO 8601 in UTC; null for any other credential or a signature
/// that states none. Ignored on an upsert.
/// </param>
/// <param name="NewBackupProofShare">
/// The most of a new backup's blobs one pass proves there (ADR-0199
/// Amendment 13, contract 1.94), or null where the declaration states none
/// and the service's default applies. On an upsert, null preserves what the
/// declaration has and zero removes the share.
/// </param>
/// <param name="RotationSample">
/// How many keys a pass's rotating sample asks about there (ADR-0035
/// Amendment 4, contract 1.96), or null where the declaration states none and
/// the service's default applies. On an upsert, null preserves what the
/// declaration has and zero removes the sample.
/// </param>
/// <param name="OfflineWarningDays">
/// How many days it may go unanswered before it is warned of (ADR-0233
/// Amendment 7, contract 1.110), or null where the declaration states none and
/// the service's default applies. On an upsert, null preserves what the
/// declaration has and zero removes the time.
/// </param>
public sealed record DestinationDescriptor(
    string? Id,
    string Name,
    string Kind,
    string? Path,
    string? Fingerprint,
    string? Endpoint,
    string? FailureDomain = null,
    int? DeepVerifyIntervalDays = null,
    string? AddressDefect = null,
    int? Priority = null,
    string? TransferLimit = null,
    int? DrillIntervalDays = null,
    string? Bucket = null,
    string? Region = null,
    string? Prefix = null,
    string? Addressing = null,
    bool? AccessKeyStored = null,
    string? Account = null,
    string? Container = null,
    string? AuthorisedBy = null,
    string? SignatureExpires = null,
    int? NewBackupProofShare = null,
    int? RotationSample = null,
    int? OfflineWarningDays = null);

/// <summary>Every declared destination, referenced by a set or not.</summary>
/// <param name="Destinations">The declarations, in configuration order.</param>
public sealed record DestinationsResult(IReadOnlyList<DestinationDescriptor> Destinations) : ServiceResult;

/// <summary>
/// The installation's own settings (contract 1.44), each as the configuration
/// file states it — null where it states none and the default applies.
/// </summary>
/// <param name="BackgroundWindow">The background window's text, or null for none (ADR-0069).</param>
/// <param name="BackgroundReadLimit">The background read limit's text, or null for none (ADR-0074).</param>
/// <param name="MaxConcurrentBackups">The stored pool width, or null for the default (ADR-0047).</param>
/// <param name="EffectiveMaxConcurrentBackups">
/// The width the running pool has. It differs from the stored one after a
/// change the service has not yet restarted to apply.
/// </param>
/// <param name="BackgroundCpuLimit">
/// The background CPU limit's text, or null for none (contract 1.98,
/// ADR-0200) — which is also what a pre-1.98 service says.
/// </param>
/// <param name="WriteBehindRoom">
/// The write-behind room's size as the file states it, or null for none, which
/// is 1 GiB (contract 1.101, ADR-0196 Amendment 10) — and what a pre-1.101
/// service says.
/// </param>
public sealed record ServiceSettingsResult(
    string? BackgroundWindow,
    string? BackgroundReadLimit,
    int? MaxConcurrentBackups,
    int EffectiveMaxConcurrentBackups,
    string? BackgroundCpuLimit = null,
    string? WriteBehindRoom = null) : ServiceResult;

/// <summary>A configuration change that succeeded and owes the operator facts.</summary>
/// <param name="Lines">
/// What the change did <em>not</em> do, mostly: the copies and archives that
/// remain after a removal (FR-DEST-007), stated rather than inferred.
/// </param>
public sealed record ConfigurationChangeResult(IReadOnlyList<string> Lines) : ServiceResult;

/// <summary>One paired peer, as the grant store records it.</summary>
/// <param name="Fingerprint">The peer's fingerprint.</param>
/// <param name="Label">What this device calls it.</param>
/// <param name="Role">The role recorded for it: <c>stores-here</c>, <c>stores-for-us</c>, or <c>both</c>.</param>
/// <param name="PairedAt">When it was pinned, Unix milliseconds.</param>
public sealed record PairingDescriptor(string Fingerprint, string Label, string Role, ulong PairedAt);

/// <summary>This device's paired peers.</summary>
/// <param name="Pairings">The grants, oldest first.</param>
public sealed record PairingsResult(IReadOnlyList<PairingDescriptor> Pairings) : ServiceResult;

/// <summary>One replica stored here, and whose it is (contract 1.31).</summary>
/// <param name="RepositoryId">The replica's repository id, lower-hex.</param>
/// <param name="OwnerFingerprint">The fingerprint of the peer it is attributed to.</param>
/// <param name="OwnerLabel">What this device calls that peer, or null when no pairing with it remains.</param>
/// <param name="Claimable">
/// Whether a claim public key is on record for it — in which case its owner
/// can claim it with the passphrase alone (peer-protocol 03 §6) and the
/// operator's override is refused. The key itself never crosses.
/// </param>
/// <param name="ClaimAwaitingAcknowledgement">
/// Whether a claim moved it here to its owner and this machine's owner has
/// not yet acknowledged the claim (contract 1.41, FR-DR-005): the owner may
/// read it and may not instruct retention for it. False from a pre-1.41
/// service, which never held a claim.
/// </param>
public sealed record ReplicaAttributionDescriptor(
    string RepositoryId,
    string OwnerFingerprint,
    string? OwnerLabel,
    bool Claimable,
    bool ClaimAwaitingAcknowledgement = false);

/// <summary>The replicas stored here, ids ascending.</summary>
/// <param name="Attributions">One row per attributed repository.</param>
public sealed record ReplicaAttributionsResult(IReadOnlyList<ReplicaAttributionDescriptor> Attributions) : ServiceResult;

/// <summary>
/// One filed peer receipt (contract 1.35), as facts: what the signed bytes
/// attest and the service's verdict on whether the signature still holds
/// over the bytes on disk. Neither the file's path nor any byte of the
/// signed statement or of a key crosses — a client that needs those reads
/// the file on the machine that holds it.
/// </summary>
/// <param name="Kind"><c>deletion</c> or <c>replication</c>.</param>
/// <param name="Role"><c>destination</c> (this device signed it) or <c>commander</c> (this device verified it).</param>
/// <param name="FiledAt">When it was filed here, Unix milliseconds by the filer's clock.</param>
/// <param name="Status"><c>verified</c>, <c>signature-invalid</c> or <c>unreadable</c>.</param>
/// <param name="Verified">Whether the signature verifies under the named signer over the bytes on disk now.</param>
/// <param name="Problem">Why the file could not be read as a receipt, or why it is not verified; null when verified.</param>
/// <param name="SignerFingerprint">The fingerprint of the device the file names as the signer.</param>
/// <param name="Set">The commander's set name, when the commander filed it.</param>
/// <param name="Destination">The commander's destination name, when the commander filed it.</param>
/// <param name="RepositoryId">The repository the receipt names, lower-hex; null when unreadable.</param>
/// <param name="IssuedAt">When the destination issued it, Unix milliseconds; null when unreadable.</param>
/// <param name="SessionPrefix">The first eight bytes of the session it was issued in, lower-hex; null when unreadable.</param>
/// <param name="DeletedCount">A deletion receipt's count of objects deleted.</param>
/// <param name="NotHeld">A deletion receipt's count of instructed keys the destination did not hold.</param>
/// <param name="CommittedCount">A replication receipt's count of objects the push created.</param>
/// <param name="HeldObjects">A replication receipt's count of objects held for the repository after the push.</param>
/// <param name="HeldBytes">A replication receipt's bytes held for the repository after the push.</param>
public sealed record ReceiptDescriptor(
    string Kind,
    string Role,
    ulong FiledAt,
    string Status,
    bool Verified,
    string? Problem,
    string SignerFingerprint,
    string? Set,
    string? Destination,
    string? RepositoryId,
    ulong? IssuedAt,
    string? SessionPrefix,
    ulong? DeletedCount,
    ulong? NotHeld,
    ulong? CommittedCount,
    ulong? HeldObjects,
    ulong? HeldBytes);

/// <summary>The receipts filed here, newest first by issue time (contract 1.35).</summary>
/// <param name="Receipts">One row per filed receipt, both kinds interleaved.</param>
/// <param name="Total">
/// How many receipts are on file for the kind and repository asked for,
/// counted from file names (contract 1.35) — so a client can say how much of
/// the pile it is showing, and a retention rule that is working is visible
/// rather than inferred. It is counted before the set filter, which can only
/// be answered by reading a receipt, so a listing narrowed by set may return
/// fewer rows than the limit while the total is larger than both. A pre-1.35
/// service answers zero.
/// </param>
public sealed record ReceiptsResult(IReadOnlyList<ReceiptDescriptor> Receipts, int Total = 0) : ServiceResult;

/// <summary>One directory on the service's machine, for a folder picker.</summary>
/// <param name="Name">The directory's name.</param>
/// <param name="Path">Its full path, as a later command would use it.</param>
/// <param name="Hidden">Whether the platform marks it hidden.</param>
/// <param name="Inaccessible">Whether listing inside it failed; shown, never thrown.</param>
public sealed record FolderDescriptor(string Name, string Path, bool Hidden, bool Inaccessible);

/// <summary>One file on the service's machine, for a selection tree.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="Hidden">Whether the platform marks it hidden.</param>
public sealed record FileEntryDescriptor(string Name, long Length, bool Hidden);

/// <summary>One directory listing on the service's machine (ADR-0037 §6).</summary>
/// <param name="Path">The directory listed, or null when the roots were.</param>
/// <param name="Parent">The directory above it, or null at a root.</param>
/// <param name="Folders">The child directories, sorted by name.</param>
/// <param name="Files">The files, when they were asked for; null otherwise.</param>
public sealed record FolderListingResult(
    string? Path,
    string? Parent,
    IReadOnlyList<FolderDescriptor> Folders,
    IReadOnlyList<FileEntryDescriptor>? Files = null) : ServiceResult;

/// <summary>What a set draft means, before anything is saved.</summary>
/// <param name="Defects">Everything wrong, rules and schedule alike, named verbatim; empty when the draft is sound.</param>
/// <param name="NextRuns">The schedule's next occurrences (ISO-8601, the service's clock frame); empty for manual-only or a defective schedule.</param>
/// <param name="Warnings">
/// What is sound but unwise — kept apart from <paramref name="Defects"/>
/// because a defect refuses the save and a warning does not (FR-SNP-007).
/// The first of these is a set whose every destination sits inside its
/// source's own failure domain, which is the difference between
/// <c>captured</c> and <c>protected</c> and is worth knowing before the
/// first backup rather than after it.
/// </param>
/// <param name="RootVolumes">
/// For each root the draft names, in its order, the volume it is on, what
/// that volume offers, and what the setting to capture through a volume
/// snapshot would give it (contract 1.114, ADR-0072 Amendment 8). Given
/// whether or not the draft asks, since what a volume offers is worth seeing
/// before asking. Null where the draft names no roots, and from a pre-1.114
/// service.
/// </param>
public sealed record SetDraftValidationResult(
    IReadOnlyList<string> Defects,
    IReadOnlyList<string> NextRuns,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<RootVolumeDescriptor>? RootVolumes = null) : ServiceResult;

/// <summary>
/// One root of a draft, as a backup would read it (contract 1.114, ADR-0072
/// Amendment 8): the volume the service's own account finds it on, what that
/// volume offers, and what the setting would give it.
/// </summary>
/// <param name="Root">The root, as the draft declares it.</param>
/// <param name="MountPoint">Where its volume is mounted; null where the volume could not be identified.</param>
/// <param name="FileSystem">The volume's filesystem as the platform names it, <c>ext4</c>, <c>btrfs</c>, <c>ntfs</c>; <c>unknown</c> where it could not be identified.</param>
/// <param name="Offers">
/// The kind of volume snapshot the volume offers: <c>vss</c>, <c>apfs</c>,
/// <c>btrfs</c>, <c>zfs</c> or <c>lvm</c>; null where it offers none.
/// </param>
/// <param name="ThroughVolumeSnapshot">
/// Where the draft asks: true where a backup would read the root through a
/// volume snapshot, the helper taking what its volume offers, and false where
/// it would read it live. Null where the draft does not ask, and the helper
/// was asked nothing.
/// </param>
/// <param name="LiveBecause">
/// Why a backup would read the root live, in the service's words, which end
/// as every reason to read live does: the probe's reason where its volume
/// offers none, whether or not the draft asks; and, where the draft asks, the
/// helper's answer, or why it could not be asked. Null where it would not be
/// read live for want of a volume snapshot.
/// </param>
public sealed record RootVolumeDescriptor(
    string Root,
    string? MountPoint,
    string FileSystem,
    string? Offers,
    bool? ThroughVolumeSnapshot,
    string? LiveBecause);

/// <summary>One bucket of a set-change preview: the exact count, and at most the sample cap of paths.</summary>
/// <param name="Count">Every file the bucket matched — exact, never truncated.</param>
/// <param name="Sample">The first paths encountered, capped by <see cref="SetChangePreviewResult.SampleLimit"/>.</param>
public sealed record ChangeBucketDescriptor(long Count, IReadOnlyList<string> Sample);

/// <summary>
/// What the source holds now versus the set's latest snapshot (ADR-0038,
/// FR-SVC-009). Deletion keeps its two honest faces apart: <paramref name="Deleted"/>
/// is a file the disk lost; <paramref name="NoLongerIncluded"/> is a file the
/// rules stopped capturing.
/// </summary>
/// <param name="SetName">The set compared.</param>
/// <param name="BaselineSnapshotId">The snapshot compared against, hex; null when the set has never backed up — everything reads as new.</param>
/// <param name="BaselineCapturedAt">When that snapshot was captured, Unix milliseconds; null with no baseline.</param>
/// <param name="Unchanged">Files identical in content and metadata.</param>
/// <param name="New">Files the last snapshot does not hold.</param>
/// <param name="Updated">Files whose content changed.</param>
/// <param name="MetadataOnly">Files whose bytes are unchanged but whose metadata moved — a chmod, an owner change.</param>
/// <param name="Moved">Files found at a different path by stable identity.</param>
/// <param name="Deleted">Files the last snapshot holds that are gone from disk and still captured by the rules.</param>
/// <param name="NoLongerIncluded">Files the last snapshot holds that the rules no longer capture — they leave future snapshots because of the rules, not the disk.</param>
/// <param name="Failures">Paths the walk could not read.</param>
/// <param name="SampleLimit">The per-bucket sample cap that was applied.</param>
/// <param name="NamesWithheld">
/// Whether the deleted and no-longer-included buckets were counted without
/// their names (contract 1.56, FR-WOR-007): those files are named only by the
/// backup, and the ask carried no source unlocked with the passphrase. A
/// pre-1.56 service never withholds, and answers false.
/// </param>
public sealed record SetChangePreviewResult(
    string SetName,
    string? BaselineSnapshotId,
    ulong? BaselineCapturedAt,
    long Unchanged,
    ChangeBucketDescriptor New,
    ChangeBucketDescriptor Updated,
    ChangeBucketDescriptor MetadataOnly,
    ChangeBucketDescriptor Moved,
    ChangeBucketDescriptor Deleted,
    ChangeBucketDescriptor NoLongerIncluded,
    long Failures,
    int SampleLimit,
    bool NamesWithheld = false) : ServiceResult;

/// <summary>A freshly issued pairing invite — the one time the code exists in the clear.</summary>
/// <param name="Code">The code to speak to the other operator. Never persisted, never shown again.</param>
/// <param name="InviteId">The invite's identifier, for the listing and revocation.</param>
/// <param name="ExpiresAt">When it stops being redeemable, Unix milliseconds.</param>
/// <param name="ListeningEndpoint">
/// Where the peer should dial — the remote binding's endpoint, or null when
/// the binding is off, in which case <paramref name="Warning"/> says what to do.
/// </param>
/// <param name="Warning">What stands between this invite and a successful dial, when anything does.</param>
public sealed record PairingInviteResult(
    string Code, string InviteId, ulong ExpiresAt, string? ListeningEndpoint, string? Warning) : ServiceResult;

/// <summary>One pairing invite, as the listing shows it — never its code.</summary>
/// <param name="InviteId">The invite's identifier.</param>
/// <param name="Label">The label the redeemer will be recorded under.</param>
/// <param name="Role">The role committed at issue time.</param>
/// <param name="ExpiresAt">When it stops being redeemable, Unix milliseconds.</param>
/// <param name="ConsumedBy">The fingerprint that redeemed it, when one has.</param>
public sealed record PairingInviteDescriptor(
    string InviteId, string Label, string Role, ulong ExpiresAt, string? ConsumedBy);

/// <summary>The pending and consumed pairing invites.</summary>
/// <param name="Invites">The invites, oldest first.</param>
public sealed record PairingInvitesResult(IReadOnlyList<PairingInviteDescriptor> Invites) : ServiceResult;

/// <summary>A pairing that completed over an invite (ADR-0030 Amendment 3).</summary>
/// <param name="Fingerprint">The paired service's fingerprint, now pinned.</param>
/// <param name="Label">What this device calls it.</param>
/// <param name="TheirRole">The role the far side recorded for this device.</param>
/// <param name="QuotaBytes">The storage ceiling the far side granted, when it stores for us; null or 0 is no ceiling.</param>
public sealed record PairingCompletedResult(
    string Fingerprint, string Label, string TheirRole, ulong? QuotaBytes) : ServiceResult;

/// <summary>The configured backup sets.</summary>
/// <param name="Sets">The sets.</param>
public sealed record BackupSetsResult(IReadOnlyList<BackupSetDescriptor> Sets) : ServiceResult;

/// <summary>A job the service has queued.</summary>
/// <param name="JobId">The job's identity, for progress and cancellation.</param>
public sealed record JobAcceptedResult(string JobId) : ServiceResult;

/// <summary>One job, as a client sees it.</summary>
/// <param name="Id">The job's identity.</param>
/// <param name="BackupSetId">The set it belongs to.</param>
/// <param name="State">Its state in the architecture 10 §3 machine.</param>
/// <param name="StartedAt">When it began, Unix milliseconds.</param>
/// <param name="UpdatedAt">When it last transitioned, Unix milliseconds.</param>
/// <param name="SnapshotId">The snapshot it committed, when it did.</param>
/// <param name="Detail">What the service wants the user to know.</param>
/// <param name="FilesSeen">Files the run saw. Contract 1.22; null from an older service or a pre-1.22 row.</param>
/// <param name="FilesDone">Files captured, reused ones included. Contract 1.22.</param>
/// <param name="FilesReused">Of the done files, how many were unchanged. Contract 1.22.</param>
/// <param name="FilesFailed">Files the run could not read. Contract 1.22.</param>
/// <param name="BytesSeen">Logical bytes read. Contract 1.22.</param>
/// <param name="BytesStored">Bytes newly stored after reuse and compression. Contract 1.22.</param>
/// <param name="TotalFiles">The counted plan, when the run fixed one (ADR-0048). Contract 1.22.</param>
/// <param name="TotalBytes">The counted plan's bytes. Contract 1.22.</param>
/// <param name="BytesBackedUp">
/// Of the plan's bytes, how many the run had backed up when it settled
/// (ADR-0088). Contract 1.54; null from an older service or a pre-1.54 row.
/// </param>
/// <param name="FilesBackedUp">
/// Of the plan's files, how many the run had backed up when it settled
/// (ADR-0088 Amendment 1); a file that failed is not among them. Contract
/// 1.55; null from an older service or a pre-1.55 row.
/// </param>
/// <param name="DetailLanguage">
/// The language <paramref name="Detail"/> is said in, by name (ADR-0238
/// Amendment 3). Contract 1.119; null for a row with no detail, one kept
/// before rows said one, and from an older service.
/// </param>
public sealed record JobDescriptor(
    string Id,
    string BackupSetId,
    JobState State,
    ulong StartedAt,
    ulong UpdatedAt,
    string? SnapshotId,
    string? Detail,
    long? FilesSeen = null,
    long? FilesDone = null,
    long? FilesReused = null,
    long? FilesFailed = null,
    long? BytesSeen = null,
    long? BytesStored = null,
    long? TotalFiles = null,
    long? TotalBytes = null,
    long? BytesBackedUp = null,
    long? FilesBackedUp = null,
    string? DetailLanguage = null);

/// <summary>The known jobs.</summary>
/// <param name="Jobs">The jobs, oldest first.</param>
public sealed record JobsResult(IReadOnlyList<JobDescriptor> Jobs) : ServiceResult;

/// <summary>
/// What a run changed against its predecessor (contract 1.22, ADR-0050),
/// from the catalogue alone. Deliberately coarser than
/// <see cref="SetChangePreviewResult"/>'s live-scan buckets, and each
/// coarsening is a stated limit of after-the-fact comparison:
/// <c>Changed</c> does not split content from metadata-only (equal object
/// ids are the exact "unchanged"; telling the two changes apart needs
/// manifest reads), there is no <c>Moved</c> (file identity is a scan-time
/// local fact, null in a rebuilt catalogue), and <c>Removed</c> does not
/// split deleted-from-disk from no-longer-included (that needs both runs'
/// rules re-evaluated). Counts are exact; samples are bounded.
/// </summary>
/// <param name="SetName">The set the run belonged to.</param>
/// <param name="SnapshotId">The run's committed snapshot.</param>
/// <param name="BaselineSnapshotId">The predecessor compared against; null for a first backup — everything reads new.</param>
/// <param name="BaselineCapturedAt">When the predecessor was captured, Unix milliseconds.</param>
/// <param name="Unchanged">Files whose recorded object is identical in both.</param>
/// <param name="New">Files only the run's snapshot holds.</param>
/// <param name="Changed">Files present in both under different recorded objects.</param>
/// <param name="Removed">Files only the predecessor holds.</param>
/// <param name="SampleLimit">The applied per-bucket cap, echoed.</param>
public sealed record JobChangesResult(
    string SetName,
    string SnapshotId,
    string? BaselineSnapshotId,
    ulong? BaselineCapturedAt,
    long Unchanged,
    ChangeBucketDescriptor New,
    ChangeBucketDescriptor Changed,
    ChangeBucketDescriptor Removed,
    int SampleLimit) : ServiceResult;

/// <summary>
/// One capture failure from a snapshot's error manifest, as a client shows
/// it. The path is UTF-8 with replacement characters where the recorded name
/// bytes have no faithful decoding — display truth; the raw bytes stay in
/// the manifest.
/// </summary>
/// <param name="Path">The failed entry's path within its root.</param>
/// <param name="Reason">
/// The typed reason, kebab-cased: <c>permission</c>, <c>not-found</c>,
/// <c>io-error</c>, <c>changed-during-read</c>, <c>unsupported-type</c>,
/// <c>too-large</c>, <c>excluded-by-limit</c>, <c>name-not-representable</c>.
/// </param>
/// <param name="Detail">The scanner's own words.</param>
public sealed record CaptureFailureDescriptor(string Path, string Reason, string Detail);

/// <summary>
/// What a run could not capture (contract 1.22, ADR-0050): the error
/// manifest read back on demand. The count is exact; the listing is bounded
/// — 1000 failures at the spec's worst-case path lengths would still be far
/// under the 8 MiB frame, but a manifest may hold a million, and "send me
/// everything" is not a thing this verb offers.
/// </summary>
/// <param name="SetName">The set the run belonged to.</param>
/// <param name="SnapshotId">The run's committed snapshot.</param>
/// <param name="Failures">The exact failure count; zero for a clean run.</param>
/// <param name="Sample">The first failures, up to <paramref name="SampleLimit"/>.</param>
/// <param name="SampleLimit">The applied cap, echoed.</param>
public sealed record JobFailuresResult(
    string SetName,
    string SnapshotId,
    long Failures,
    IReadOnlyList<CaptureFailureDescriptor> Sample,
    int SampleLimit) : ServiceResult;

/// <summary>One committed snapshot.</summary>
/// <param name="SnapshotId">The snapshot's hex identity.</param>
/// <param name="BackupSetId">The set it belongs to.</param>
/// <param name="CapturedAt">When it was captured, Unix milliseconds.</param>
/// <param name="CaptureStatus">1 complete, 2 partial.</param>
/// <param name="Files">How many files it holds.</param>
/// <param name="Destinations">
/// Where this snapshot stands at each of its set's destinations, one
/// <c>name: state</c> line per destination with the FR-SNP-003 vocabulary
/// (<c>pending</c>, <c>replicating</c>, <c>durable</c>, <c>verified</c>,
/// <c>degraded</c>); null from a service that could not derive it.
/// </param>
/// <param name="ConsistencyMethod">
/// How the capture was taken: 1 live, 2 VSS, 3 filesystem snapshot,
/// 4 application-quiesced (specification 06 §6). Null from a service too old
/// to report it, which is not the same fact as 1 — "captured live" and "would
/// not say" send a person restoring a database to different places, and this
/// value exists precisely because those are different promises.
/// </param>
/// <param name="ObservedClockSkewMs">
/// How far the capturing machine's clock stood from a peer's when the snapshot
/// was taken, as its manifest records it (specification 06 §6 key 14,
/// NFR-TIME-002): the peer's clock minus the capturing one's, in milliseconds,
/// so a positive value is a clock that was behind. Null when the capture had
/// no reading to record, and from a service older than 1.47 — never 0, which
/// is a clock in step.
/// </param>
/// <param name="ImplausibleCaptureTime">
/// Whether <paramref name="CapturedAt"/> is out of step with the order the
/// snapshot's writer published it in, and which way (FR-GC-012, contract
/// 1.48). <c>behind</c> means dated before snapshots published ahead of it,
/// and <c>ahead</c> means dated after snapshots published after it.
/// Retention keeps such a snapshot and never expires it. Null for a capture
/// that fits, and from a service older than 1.48 or a listing that cannot
/// judge (a restore source's), which a client reads as nothing to report.
/// </param>
/// <param name="DeletionPending">
/// A person has asked for this snapshot to be deleted, and it waits on the
/// destinations named: the copies not yet brought in line since the request
/// (FR-GC-013, contract 1.51). Empty when nothing holds it and it goes at the
/// next pass. Null when nobody asked, and from a service older than 1.51.
/// </param>
public sealed record SnapshotDescriptor(
    string SnapshotId,
    string BackupSetId,
    ulong CapturedAt,
    byte CaptureStatus,
    long Files,
    IReadOnlyList<string>? Destinations = null,
    byte? ConsistencyMethod = null,
    long? ObservedClockSkewMs = null,
    string? ImplausibleCaptureTime = null,
    IReadOnlyList<string>? DeletionPending = null);

/// <summary>The committed snapshots.</summary>
/// <param name="Snapshots">
/// Each set's snapshots newest first by capture time, the sets in the order
/// the configuration lists them. The reverse of what a restore source
/// answers (<see cref="RestoreSourceOpenedResult"/>).
/// </param>
public sealed record SnapshotsResult(IReadOnlyList<SnapshotDescriptor> Snapshots) : ServiceResult;

/// <summary>One durable notice, as the ledger holds it (FR-DEST-008).</summary>
/// <param name="Id">The identifier acknowledgement acts on.</param>
/// <param name="Key">The stable machine key — one notice per (kind, subject); a re-raise refreshes the message under the same key.</param>
/// <param name="Message">The prose a person reads.</param>
/// <param name="RaisedAt">When the condition was first seen, Unix milliseconds.</param>
/// <param name="AcknowledgedAt">When a person acknowledged it, Unix milliseconds; null while it still awaits one.</param>
/// <param name="SetId">
/// The set whose passphrase names the files the message leaves out (contract
/// 1.59); null when it leaves none out.
/// </param>
/// <param name="NamesWithheld">
/// How many of a backup's file names the message leaves out (contract 1.59):
/// <c>notice_names</c> answers them through a source <paramref name="SetId"/>'s
/// passphrase unlocked. Zero when it names no files, and from a pre-1.59
/// service, whose message may name them itself.
/// </param>
/// <param name="Language">
/// The language <paramref name="Message"/> is said in, by name (contract
/// 1.118). Null for a notice the service kept before it said one, and from a
/// pre-1.118 service.
/// </param>
public sealed record NoticeDescriptor(
    string Id, string Key, string Message, ulong RaisedAt, ulong? AcknowledgedAt,
    string? SetId = null, int NamesWithheld = 0, string? Language = null);

/// <summary>The notices, oldest first.</summary>
/// <param name="Notices">The listed notices.</param>
public sealed record NoticesResult(IReadOnlyList<NoticeDescriptor> Notices) : ServiceResult;

/// <summary>The backup's file names a notice left out (FR-WOR-007, contract 1.59).</summary>
/// <param name="Names">The files, as the backup names them; empty for a notice that names none.</param>
public sealed record NoticeNamesResult(IReadOnlyList<string> Names) : ServiceResult;

/// <summary>One entry inside a snapshot directory.</summary>
/// <param name="Name">The entry's name.</param>
/// <param name="Kind">One of <c>file</c>, <c>directory</c>, <c>symlink</c>, <c>special</c>.</param>
/// <param name="Length">The logical length, for files.</param>
/// <param name="ModifiedAt">The recorded modification time, Unix milliseconds; null for directories and rebuilt catalogues.</param>
/// <param name="Change">
/// How this entry compares with the set's previous snapshot: <c>new</c>,
/// <c>changed</c> (its recorded object differs — content, metadata, or a
/// restated manifest), or <c>same</c>. Null when the snapshot has no
/// predecessor — and always null for directories, whose recorded head mixes
/// in access times the scan itself perturbs: a folder makes no claim, and
/// its own listing answers instead.
/// </param>
public sealed record DirectoryEntryDescriptor(
    string Name, string Kind, long Length, ulong? ModifiedAt = null, string? Change = null);

/// <summary>One directory's contents.</summary>
/// <param name="Path">The directory listed.</param>
/// <param name="Entries">Its entries.</param>
/// <param name="Deleted">
/// Names present in the previous snapshot's same directory and absent here —
/// deletion is absence between snapshots (FR-SNP-002), and this is where the
/// absence is computed. Null when the snapshot has no predecessor.
/// </param>
/// <param name="PreviousSnapshotId">The snapshot the markers compare against, hex; null when there is none.</param>
public sealed record DirectoryResult(
    string Path,
    IReadOnlyList<DirectoryEntryDescriptor> Entries,
    IReadOnlyList<string>? Deleted = null,
    string? PreviousSnapshotId = null) : ServiceResult;

/// <summary>What a restore would do.</summary>
/// <param name="Files">How many files the plan covers.</param>
/// <param name="Bytes">How many logical bytes it would write.</param>
/// <param name="MissingObjects">Objects the plan needs and cannot find.</param>
/// <param name="Conflicts">
/// How many plan-time conflicts need an operator decision — case collisions
/// on a case-folding target, path-length overruns, prefixes the snapshot
/// does not hold (FR-RST-003; ADR-0041).
/// </param>
/// <param name="ConflictSample">At most twenty conflicts, as <c>path — reason</c> lines.</param>
/// <param name="Degradations">
/// Declared metadata shortfalls on this target, one line each. Since 1.53
/// these include each captured attribute the tree carries and the target
/// will not get back, with how many files carry it (FR-RST-003, ADR-0083).
/// </param>
/// <param name="WriteBytes">
/// The bytes the files will write: their logical lengths less the holes a
/// sparse file keeps (contract 1.53). Null from a service before 1.53.
/// </param>
/// <param name="Space">
/// The room the run needs on each volume it would write to, against what is
/// free there (contract 1.53, FR-RST-003). Null unless the plan was told
/// where the run would write. A volume short of room is a conflict too, so
/// a client that predates this field still hears of it.
/// </param>
/// <param name="ReadBytes">
/// The bytes the run will read from where it restores from: each record it
/// needs that a copy holds, once, as stored, and the envelope of each blob
/// they sit in (contract 1.64, FR-RST-003). Content stored compressed, once
/// however many files repeat it, and not at all where a file keeps a hole,
/// is read in fewer bytes than it writes; content that does none of those
/// is read in a little more, for its sealing. Null from a service before
/// 1.64, which is unknown and never nothing to read.
/// </param>
/// <param name="ArchivedObjects">
/// Paths whose manifest or content every copy that holds it holds only in an
/// archival tier, which serves nothing until it is rehydrated at the store
/// (contract 1.65, FR-RST-003). Apart from <paramref name="MissingObjects"/>:
/// these come back once rehydrated. Null when there are none, and from a
/// service before 1.65.
/// </param>
/// <param name="Landed">
/// For a plan of a resume, how many files the run it resumes already landed
/// where the resume will look, at their length (contract 1.72, FR-RST-008,
/// ADR-0120). The resume checks each by its whole-file hash and leaves it as
/// it stands, and the room is measured without them. Null for a plan of a
/// run that resumes nothing, and from a service before 1.72.
/// </param>
/// <param name="OpenedWider">
/// How many files the folder they land in would open wider than they were
/// (contract 1.80, FR-RST-003, ADR-0178 Amendment 1): their descriptors name
/// an account the machine does not know, and the folder gives some account
/// access their own did not. The run is refused for them unless it
/// acknowledges wider access; <paramref name="Degradations"/> names the
/// folders and the accounts. Null where there are none, and from a service
/// before 1.80.
/// </param>
/// <param name="OpenedWiderFolders">
/// How many folders the run would make that what passes to them would open
/// wider than they were (contract 1.81, FR-RST-003, ADR-0178 Amendment 4),
/// counted apart from <paramref name="OpenedWider"/>. The run is refused for
/// them as for files. Null where there are none, and from a service before
/// 1.81.
/// </param>
/// <param name="EarlierVersions">
/// The files the plan restores as a version backed up before, standing in
/// for one their backup could not fetch from its cloud provider, each with
/// what the backup said of it (contract 1.85, FR-RST-003, ADR-0194). They
/// restore; what they restore is older than the file was when that backup
/// ran. Null where there are none, and from a service before 1.85.
/// </param>
/// <param name="NotProvenAt">
/// For a plan read through a destination, that destination where the backup
/// the plan restores is not proven there (contract 1.93, FR-RST-003,
/// ADR-0199 Amendment 6): the backup whose proof is under way there, and any
/// backup taken after the newest proven there. It restores as any backup
/// does, each file checked as it is written; the person learns before the
/// restore that no check has yet found all of it whole there. Null for a
/// plan read from the set's own archive, for a backup proven there or taken
/// before it, where the service recorded no proof there, and from a service
/// before 1.93.
/// </param>
/// <param name="Blobs">
/// How many blobs the run opens (contract 1.102, FR-RST-003, ADR-0075
/// Amendment 1): every blob holding a record the plan needs, readable or held
/// only in an archival tier. Null from a service before 1.102.
/// </param>
/// <param name="ReadFrom">
/// The set's other copies the run reads from, in the order it asks them,
/// each with how many of <paramref name="Blobs"/> it is the first copy to
/// hold readable, which is where the run reads them while nothing is damaged
/// (contract 1.102, FR-RST-003, ADR-0075 Amendment 1). The store the plan
/// reads serves the rest. Null where it serves them all, for a plan read
/// from one copy alone, and from a service before 1.102.
/// </param>
public sealed record RestorePlanResult(
    long Files,
    long Bytes,
    IReadOnlyList<string> MissingObjects,
    long Conflicts = 0,
    IReadOnlyList<string>? ConflictSample = null,
    IReadOnlyList<string>? Degradations = null,
    long? WriteBytes = null,
    IReadOnlyList<RestoreSpaceDescriptor>? Space = null,
    long? ReadBytes = null,
    IReadOnlyList<string>? ArchivedObjects = null,
    long? Landed = null,
    long? OpenedWider = null,
    long? OpenedWiderFolders = null,
    IReadOnlyList<EarlierVersionDescriptor>? EarlierVersions = null,
    NotProvenAtDescriptor? NotProvenAt = null,
    long? Blobs = null,
    IReadOnlyList<RestoreCopyDescriptor>? ReadFrom = null) : ServiceResult;

/// <summary>
/// Another copy a restore's run reads from, how many of its blobs that copy
/// serves (contract 1.102, ADR-0075 Amendment 1), and how many of the plan's
/// read bytes (contract 1.103, Amendment 3).
/// </summary>
/// <param name="Name">The copy's name, as the set names its destination.</param>
/// <param name="Blobs">How many of the run's blobs it is the first copy to hold readable.</param>
/// <param name="ReadBytes">
/// How many of the plan's read bytes those blobs are; null from a service
/// before 1.103.
/// </param>
public sealed record RestoreCopyDescriptor(string Name, long Blobs, long? ReadBytes = null);

/// <summary>
/// The destination a restore's plan reads through, where the backup it
/// restores is not proven (contract 1.93, ADR-0199 Amendment 6).
/// </summary>
/// <param name="Destination">The destination's declared name.</param>
/// <param name="Proof">
/// Where that destination's proof of new backups stands, as its status row
/// reports it: the newest backup proven there, and the backup whose proof is
/// under way, which need not be the one the plan restores.
/// </param>
public sealed record NotProvenAtDescriptor(string Destination, NewBackupProofDescriptor? Proof);

/// <summary>
/// A file a restore gives back as a version backed up before, standing in
/// for one its backup could not fetch (contract 1.85, ADR-0194).
/// </summary>
/// <param name="Path">The file, as the snapshot names it.</param>
/// <param name="Detail">
/// What the backup said of it: why it was not fetched, and when the version
/// restored was last modified. For a file below a folder kept from before,
/// what the backup said of the folder, in the restore's words that name it.
/// </param>
/// <param name="Said">
/// What the backup said, as its snapshot keeps it, in no language the
/// snapshot names (contract 1.121, ADR-0238 Amendment 5): the whole of
/// <paramref name="Detail"/> for the file itself, and the folder's own words
/// for a file below it. Null from a service before 1.121.
/// </param>
/// <param name="Folder">
/// The folder kept from before whose words <paramref name="Said"/> are, as
/// the snapshot names it (contract 1.121). Null where they are the file's
/// own, and from a service before 1.121.
/// </param>
public sealed record EarlierVersionDescriptor(string Path, string Detail, string? Said = null, string? Folder = null);

/// <summary>The room a restore needs on one volume it writes to (contract 1.53, FR-RST-003).</summary>
/// <param name="Directory">
/// The folder the run writes to on that volume, on the service's machine, or
/// the engine's working directory when that volume holds none of the run's
/// folders.
/// </param>
/// <param name="NeededBytes">
/// The bytes the run needs there: each file's written bytes in whole 4 KiB
/// clusters, a cluster for each directory it creates, and room where the
/// engine holds each file while its hash verifies, to assemble the files one
/// at a time.
/// </param>
/// <param name="AvailableBytes">What the platform says is free there; null when it will not say, which never counts as short.</param>
/// <param name="Working">
/// Whether this is the engine's working directory alone, needing room only to
/// assemble the files one at a time: the most that remains of any one, which
/// is the largest unless a resume's part holds some of it.
/// </param>
public sealed record RestoreSpaceDescriptor(
    string Directory,
    long NeededBytes,
    long? AvailableBytes,
    bool Working = false);

/// <summary>What a restore did.</summary>
/// <param name="Restored">Files written.</param>
/// <param name="Failed">Files that could not be written.</param>
/// <param name="OutputDirectory">Where they were written, on the service's machine.</param>
/// <param name="Outcome">
/// The receipt outcome — <c>complete</c>, <c>partial</c>, <c>failed</c> or
/// <c>cancelled</c> (FR-RST-005). Carried explicitly because a caller cannot
/// reconstruct it from <paramref name="Failed"/>: a restore that skipped a
/// required item failed nothing yet is not complete, and a remote client told
/// only <c>Failed = 0</c> would report success for it.
/// </param>
/// <param name="Skipped">Items recorded but not materialised on this target (declared in the plan).</param>
/// <param name="Degraded">Files restored short of what was captured — main stream only.</param>
/// <param name="Displaced">Existing files moved into the displaced store to make room.</param>
/// <param name="WrittenBeside">Restored copies written beside a kept existing file under the rename policy (ADR-0041).</param>
/// <param name="ReceiptPath">The persisted machine-readable receipt (FR-RST-004), on the service's machine.</param>
/// <param name="FailedSample">At most twenty failures, as <c>path — detail</c> lines.</param>
/// <param name="ReadAround">
/// Files restored from another copy than the one first read, because that
/// copy held them damaged or would not read them (FR-RST-007, contract
/// 1.45). Each was verified as any other. Files read from a destination only
/// because the copy first read does not hold them are not counted: that is
/// where their bytes were meant to come from.
/// </param>
/// <param name="ReadAroundSample">
/// At most twenty of them, as <c>path — read from …, around …</c> lines
/// naming the copy each came from and what was wrong with the copies passed
/// over.
/// </param>
/// <param name="NotApplied">
/// The captured metadata the restored items came back without, one line an
/// attribute with how many items it was left off, such as
/// <c>accessed_at not applied to 12 item(s)</c> (contract 1.53, FR-RST-004).
/// The receipt names it item by item. Null when nothing was left out.
/// </param>
/// <param name="FoundInPlace">
/// Files a resumed run found already holding the snapshot's content and left
/// as they stood (contract 1.67, ADR-0109), counted among
/// <paramref name="Restored"/>. The receipt names them.
/// </param>
/// <param name="Run">
/// The name a resume of this run gives as <c>resume</c> (contract 1.68,
/// ADR-0110): the run's own, or, for a resumed quarantined run, the run it
/// continued, whose folder it landed in. Null from a service before 1.68.
/// </param>
/// <param name="ResumedWithin">
/// Files a resumed run wrote from the part an earlier run had assembled of
/// each, reading again only what the part lacked (contract 1.76, ADR-0130),
/// counted among <paramref name="Restored"/>. The receipt says where each was
/// resumed. Zero from a service before 1.76.
/// </param>
/// <param name="EarlierVersions">
/// Files restored as a version backed up before, standing in for one their
/// backup could not fetch from its cloud provider (contract 1.87, ADR-0194
/// Amendment 1), as the plan said they would be. The receipt names each with
/// what the backup said of it. Zero from a service before 1.87.
/// </param>
/// <param name="EarlierVersionsSample">
/// At most twenty of them, as <c>path — what the backup said</c> lines. Null
/// where there are none.
/// </param>
/// <param name="ReadFrom">
/// Each of the set's other copies the run read from, in the order it asks
/// them, with the blobs it served a record from and every byte its store gave
/// the run (contract 1.104, ADR-0075 Amendment 4), named as the set declares
/// its destination. The store the run read serves the rest. Null where it
/// read from no other copy, and from a service before 1.104.
/// </param>
/// <param name="ReadBytes">
/// Every byte the run's stores gave it (contract 1.105, ADR-0075 Amendment
/// 5): the store it restores from and each other copy, manifests, footers and
/// records alike, and a record that then failed its checks. More than its
/// plan's read where the run read a manifest or a footer, or read around
/// damage. Null from a service before 1.105.
/// </param>
/// <param name="EarlierVersionsListed">
/// The files <paramref name="EarlierVersionsSample"/> names, in its order,
/// each with what the backup said of it apart from the restore's words and
/// the folder whose words they are (contract 1.121, ADR-0238 Amendment 5).
/// Null where there are none, and from a service before 1.121.
/// </param>
public sealed record RestoreResult(
    long Restored,
    long Failed,
    string OutputDirectory,
    string Outcome,
    long Skipped = 0,
    long Degraded = 0,
    long Displaced = 0,
    long WrittenBeside = 0,
    string? ReceiptPath = null,
    IReadOnlyList<string>? FailedSample = null,
    long ReadAround = 0,
    IReadOnlyList<string>? ReadAroundSample = null,
    IReadOnlyList<string>? NotApplied = null,
    long FoundInPlace = 0,
    string? Run = null,
    long ResumedWithin = 0,
    long EarlierVersions = 0,
    IReadOnlyList<string>? EarlierVersionsSample = null,
    IReadOnlyList<RestoreCopyDescriptor>? ReadFrom = null,
    long? ReadBytes = null,
    IReadOnlyList<EarlierVersionDescriptor>? EarlierVersionsListed = null) : ServiceResult;

/// <summary>
/// One restore run the service began and has not seen finish (contract 1.71,
/// ADR-0115), as a person chooses whether to resume it: what it restores and
/// where, never the paths within the snapshot it was asked for, which are
/// the backup's file names (ADR-0089).
/// </summary>
/// <param name="Run">The run's name, which <see cref="ResumeRestoreCommand"/> takes.</param>
/// <param name="SnapshotId">The snapshot it restores, hex-encoded.</param>
/// <param name="Set">The name of the set the snapshot is of; null where the service did not know it.</param>
/// <param name="OutputDirectory">Where it writes, on the service's machine; null or empty where it lands where the files came from.</param>
/// <param name="BeganAt">When the run under this name last began, Unix milliseconds.</param>
/// <param name="Target">Its target, as <see cref="RunRestoreCommand"/> takes it; null where none was asked.</param>
/// <param name="Existing">Its existing-file policy, as <see cref="RunRestoreCommand"/> takes it; null for the default.</param>
/// <param name="InPlace">Whether it lands in place rather than under quarantine.</param>
/// <param name="Held">
/// The bytes the parts it kept hold under the service's state directory
/// (contract 1.77, ADR-0133): what it had assembled of the files it was cut
/// short in, which a resume takes up and letting the run go removes. Zero
/// from a service before 1.77.
/// </param>
public sealed record RestoreRunDescriptor(
    string Run,
    string SnapshotId,
    string? Set,
    string? OutputDirectory,
    ulong BeganAt,
    string? Target = null,
    string? Existing = null,
    bool InPlace = false,
    long Held = 0);

/// <summary>The restore runs left unfinished, oldest first (contract 1.71, ADR-0115).</summary>
/// <param name="Runs">Each run, as <see cref="RestoreRunDescriptor"/> describes it.</param>
public sealed record RestoreRunsResult(IReadOnlyList<RestoreRunDescriptor> Runs) : ServiceResult;

/// <summary>
/// One restore receipt the service keeps (contract 1.73, FR-RST-004,
/// ADR-0125): what became of its run's files and where it wrote them, never
/// the paths within the snapshot, which are the backup's file names
/// (ADR-0089).
/// </summary>
/// <param name="Run">The run it is kept under.</param>
/// <param name="Outcome">What the run as a whole achieved, as <see cref="RestoreResult"/> words it; null where the receipt does not read.</param>
/// <param name="EndedAt">When the run ended, Unix milliseconds; null where the receipt does not read.</param>
/// <param name="SnapshotId">The snapshot it restored, hex-encoded; null where the receipt does not read.</param>
/// <param name="WrittenTo">Where it wrote, on the service's machine; null where the receipt does not read.</param>
/// <param name="Restored">Its files restored, those found in place among them.</param>
/// <param name="FoundInPlace">Its files a resume found already holding the snapshot's content and left as they stood.</param>
/// <param name="Skipped">Its files skipped.</param>
/// <param name="Failed">Its files that failed.</param>
/// <param name="Degraded">Its files restored without everything captured with them.</param>
/// <param name="Problem">Why the receipt does not read, or null where it does.</param>
/// <param name="Set">
/// The name of the set whose snapshot the run restored (contract 1.74,
/// ADR-0126); null where the receipt names none, kept before receipt schema 9
/// or by a run that knew none.
/// </param>
/// <param name="SetId">
/// That set's identity, as 32 hex digits (contract 1.75, ADR-0127): the set
/// whose passphrase shows the receipt's files. Null where the receipt records
/// none, kept before receipt schema 10 or by a run that knew no set.
/// </param>
/// <param name="ResumedWithin">
/// Its files a resume wrote from the part an earlier run had assembled of
/// each (contract 1.78, ADR-0134), counted among <paramref name="Restored"/>.
/// Zero from a service before 1.78, and for a receipt kept before receipt
/// schema 11, which says nothing of it.
/// </param>
/// <param name="EarlierVersions">
/// Its files restored as a version backed up before, standing in for one
/// their backup could not fetch (contract 1.88, ADR-0194 Amendment 2): the
/// files written that its receipt names so. Zero from a service before 1.88,
/// and for a receipt kept before receipt schema 12, which says nothing of it.
/// </param>
/// <param name="ReadBytes">
/// Every byte its run's stores gave it, as its receipt keeps it (contract
/// 1.106, ADR-0075 Amendment 7). Null where the receipt kept none, as a
/// direct-mode run's and one kept before receipt schema 13 do not, and from a
/// service before 1.106.
/// </param>
/// <param name="ReadFrom">
/// Each of the set's other copies its run read from, with the blobs it served
/// and the bytes it gave, as its receipt keeps them (contract 1.107, ADR-0075
/// Amendment 9). The store the run restored from gave the rest of
/// <paramref name="ReadBytes"/>. Null where the run read from no other copy,
/// where the receipt kept none, and from a service before 1.107.
/// </param>
/// <param name="Language">
/// The language its run said why each file was not restored in, as its
/// receipt keeps it (contract 1.120, ADR-0238 Amendment 4), such as
/// <c>en</c> or <c>qps-ploc</c>. Null for a receipt kept before receipt
/// schema 14, and from a service before 1.120.
/// </param>
public sealed record RestoreReceiptDescriptor(
    string Run,
    string? Outcome,
    ulong? EndedAt,
    string? SnapshotId,
    string? WrittenTo,
    long Restored,
    long FoundInPlace,
    long Skipped,
    long Failed,
    long Degraded,
    string? Problem = null,
    string? Set = null,
    string? SetId = null,
    long ResumedWithin = 0,
    long EarlierVersions = 0,
    long? ReadBytes = null,
    IReadOnlyList<RestoreCopyDescriptor>? ReadFrom = null,
    string? Language = null);

/// <summary>
/// One file a restore did not restore, as its kept receipt says (contract
/// 1.75, ADR-0127).
/// </summary>
/// <param name="Path">The file's path within the snapshot: one of the backup's file names.</param>
/// <param name="Outcome"><c>failed</c>, <c>skipped</c> or <c>degraded</c>.</param>
/// <param name="Detail">Why, as the receipt says it; null where it says nothing.</param>
public sealed record RestoreReceiptItemDescriptor(string Path, string Outcome, string? Detail);

/// <summary>
/// What one kept restore receipt says its run did not restore (contract 1.75,
/// ADR-0127), answered through a source of the set it records.
/// </summary>
/// <param name="Receipt">The receipt, as the listing describes it.</param>
/// <param name="Items">The files it did not restore, in the receipt's order, under the limit asked.</param>
/// <param name="Unlisted">How many more it did not restore beyond the limit.</param>
public sealed record RestoreReceiptResult(
    RestoreReceiptDescriptor Receipt, IReadOnlyList<RestoreReceiptItemDescriptor> Items, int Unlisted) : ServiceResult;

/// <summary>The restore receipts the service keeps, newest first (contract 1.73, ADR-0125).</summary>
/// <param name="Receipts">The newest under the limit asked, each as <see cref="RestoreReceiptDescriptor"/> describes it.</param>
/// <param name="Total">How many the service keeps, whatever the limit.</param>
public sealed record RestoreReceiptsResult(IReadOnlyList<RestoreReceiptDescriptor> Receipts, int Total) : ServiceResult;

/// <summary>
/// An opened restore source (ADR-0041): the handle the source-aware verbs
/// take, and the snapshots the source holds — which is everything the guided
/// flow's effective-date step needs, resolved client-side against
/// <see cref="SnapshotDescriptor.CapturedAt"/>.
/// </summary>
/// <param name="SourceId">The handle; expires after idle disuse, closed by <c>close_restore_source</c>.</param>
/// <param name="SetName">The set whose repository this is.</param>
/// <param name="Location"><c>metadata store</c> (<c>staging</c> from an older service), or the destination's declared name.</param>
/// <param name="Snapshots">
/// The snapshots this source holds, oldest first: the guided flow reads them
/// as a timeline, taking the last at or before a date. The reverse of
/// <c>list_snapshots</c>.
/// </param>
/// <param name="Warnings">
/// What opening had to note — catalogue-rebuild findings, blobs that would
/// not open. A warned source still answers; the operator decides with the
/// facts in view.
/// </param>
public sealed record RestoreSourceOpenedResult(
    string SourceId,
    string SetName,
    string Location,
    IReadOnlyList<SnapshotDescriptor> Snapshots,
    IReadOnlyList<string> Warnings) : ServiceResult;

/// <summary>What a verification run found.</summary>
/// <param name="ObjectsChecked">How many objects were examined.</param>
/// <param name="Failures">How many failed.</param>
/// <param name="Level">The level that was run.</param>
/// <param name="SealedRecords">
/// How many records could not be content-verified because they are sealed
/// to a write-only repository's public key (ADR-0042). Not failures and not
/// passes: structure verified, content needs a restore grant — reported
/// separately so a records-level sweep of a write-only set never reads as
/// either damage or a clean content check.
/// </param>
public sealed record VerificationResult(
    long ObjectsChecked, long Failures, string Level, long SealedRecords = 0) : ServiceResult;

/// <summary>What a health check found.</summary>
/// <param name="Findings">The findings, in the order they matter.</param>
public sealed record CheckResult(IReadOnlyList<string> Findings) : ServiceResult;

/// <summary>A retention pass's report, per set in configuration order (FR-GC-005).</summary>
/// <param name="Lines">The report — what is protected and why, what is held for a laggard, what went.</param>
/// <param name="LineParts">
/// Each line in its parts, in the order of <paramref name="Lines"/>: the
/// service's words in the language they are said in, and the words of a
/// destination's ledger they quote in the language those were kept with
/// (contract 1.125, ADR-0238 Amendment 9). Joined, each line's parts are the
/// line. Null from an older service.
/// </param>
public sealed record RetentionResult(
    IReadOnlyList<string> Lines, IReadOnlyList<IReadOnlyList<SaidPart>>? LineParts = null) : ServiceResult;

/// <summary>What a deletion did, or would do, snapshot by snapshot (FR-GC-013, contract 1.51).</summary>
/// <param name="SetId">The set.</param>
/// <param name="Applied">Whether this was an apply; false for a dry run.</param>
/// <param name="Snapshots">Each snapshot named, in the order named.</param>
/// <param name="Lines">The pass's report, the convergence of each copy included.</param>
/// <param name="LineParts">
/// Each line in its parts, in the order of <paramref name="Lines"/>: the
/// service's words in the language they are said in, and the words of a
/// destination's ledger they quote in the language those were kept with
/// (contract 1.125, ADR-0238 Amendment 9). Joined, each line's parts are the
/// line. Null from an older service.
/// </param>
public sealed record DeleteSnapshotsResult(
    string SetId,
    bool Applied,
    IReadOnlyList<SnapshotDeletionOutcome> Snapshots,
    IReadOnlyList<string> Lines,
    IReadOnlyList<IReadOnlyList<SaidPart>>? LineParts = null) : ServiceResult;

/// <summary>Where one snapshot's deletion stands.</summary>
/// <param name="SnapshotId">The snapshot.</param>
/// <param name="State">
/// <c>deleted</c>, gone from this machine and every copy reached; <c>pending</c>,
/// requested and held for the copies in <paramref name="Awaiting"/>; or
/// <c>would-delete</c>, a dry run's answer.
/// </param>
/// <param name="Awaiting">
/// The destinations that have not been brought in line since the request,
/// or, for a dry run, the ones that would have to be. Empty when none.
/// </param>
public sealed record SnapshotDeletionOutcome(string SnapshotId, string State, IReadOnlyList<string> Awaiting)
{
    /// <summary>
    /// The outcome as one line a person reads, the same from the CLI and the
    /// agent's verb: deleted, what would go and where it is held, or what
    /// the deletion still waits on.
    /// </summary>
    /// <returns>The line.</returns>
    public string Describe()
    {
        var held = Awaiting.Count > 0 ? string.Join(", ", Awaiting) : null;
        return State switch
        {
            "deleted" => Strings.FormatSnapshotDeletionOutcome_Deleted(SnapshotId),
            "would-delete" => held is null
                ? Strings.FormatSnapshotDeletionOutcome_WouldDelete(SnapshotId)
                : Strings.FormatSnapshotDeletionOutcome_WouldDeleteAndFrom(SnapshotId, held),
            _ => held is null
                ? Strings.FormatSnapshotDeletionOutcome_Pending(SnapshotId)
                : Strings.FormatSnapshotDeletionOutcome_PendingWaitingOn(SnapshotId, held),
        };
    }
}

/// <summary>An on-demand sync's report, one line per (set, destination) pair (FR-DEST-002/004).</summary>
/// <param name="Lines">Where each pair stands after its sync ran — read from the refreshed ledger.</param>
/// <param name="LineParts">
/// Each line in its parts, in the order of <paramref name="Lines"/>: the
/// service's words in the language they are said in, and the words of a
/// destination's ledger they quote in the language those were kept with
/// (contract 1.125, ADR-0238 Amendment 9). Joined, each line's parts are the
/// line. Null from an older service.
/// </param>
public sealed record SyncResult(
    IReadOnlyList<string> Lines, IReadOnlyList<IReadOnlyList<SaidPart>>? LineParts = null) : ServiceResult;

/// <summary>
/// What a deep verification found, one line per (set, destination) pair.
/// </summary>
/// <param name="Lines">The per-pair report.</param>
/// <param name="Damaged">
/// Objects that no longer match what was sealed, across every pair. Separate
/// from the lines because an exit code must not be recovered by parsing prose.
/// </param>
public sealed record VerifyDestinationResult(IReadOnlyList<string> Lines, long Damaged) : ServiceResult;

/// <summary>
/// What drills run on request found, one line per <c>(set, destination)</c>
/// pair (FR-DRL-003): what each restored, why it could not, or why the pair
/// was not drilled.
/// </summary>
/// <param name="Lines">The per-pair report.</param>
/// <param name="Failed">
/// Drills that could not restore. Separate from the lines because an exit
/// code must not be recovered by parsing prose.
/// </param>
/// <param name="NotDrilled">
/// Pairs asked about and not drilled, because there was nothing there to
/// restore. Counted apart from a failure: nothing was recorded against them
/// and no notice raised, but nothing was proved either.
/// </param>
public sealed record DrillResult(IReadOnlyList<string> Lines, int Failed, int NotDrilled) : ServiceResult;

/// <summary>One destination's row in a set's status matrix (FR-DEST-004).</summary>
/// <param name="Name">The destination's declared name.</param>
/// <param name="Kind">Its declared kind, in the configuration's spelling.</param>
/// <param name="State">Where the pair stands: <c>in-sync</c>, <c>behind</c>, <c>unavailable</c>, <c>failed</c>, or <c>not-supported</c>.</param>
/// <param name="LastSuccessAt">When it last synced, Unix milliseconds; null when never.</param>
/// <param name="Detail">What the last failure said, or null.</param>
/// <param name="FailureDomain">Where it sits relative to the source: <c>same-volume</c>, <c>same-machine</c>, <c>same-site</c>, or <c>independent</c> (FR-SNP-007).</param>
/// <param name="Verification">
/// Where it stands on proving possession (FR-VER-006): <c>proven</c>,
/// <c>stale</c> (proven once, but not for what it was last sent),
/// <c>unproven</c> (no challenge has ever succeeded), or
/// <c>unprovable (accepted)</c> (knowingly kept without proof).
/// </param>
/// <param name="BaselineCompletedAt">
/// When this destination first held a full backup (ADR-0047 §6), Unix
/// milliseconds; null while it never has. Contract 1.19.
/// </param>
/// <param name="NeedsFull">
/// Whether the pair is owed its full backup (ADR-0047 §5) — a gained
/// destination waiting on its seed, skipped by incrementals until it
/// holds one. Contract 1.19.
/// </param>
/// <param name="Reason">
/// The machine cause behind a not-in-sync state (contract 1.22, ADR-0027
/// §4): <c>catching-up</c> (a backup completed after the last sync; the
/// next pass heals it unaided), <c>awaiting-seed</c>, <c>never-synced</c>,
/// <c>awaiting-first-backup</c> (the set has no snapshot yet, so there is
/// nothing to hold; contract 1.57), or <c>reported</c>
/// (<paramref name="Detail"/> carries the ledger's own words). Null on a
/// healthy row and from older services.
/// </param>
/// <param name="HeldBytes">
/// Bytes this destination holds of what it is owed, as the last pass counted
/// them (contract 1.24). Meaningless without
/// <paramref name="MeasuredAt"/>, which says whether anything counted at all.
/// </param>
/// <param name="OwedBytes">
/// Bytes it is owed in total, by its own retention policy rather than by the
/// set's (FR-GC-010): a narrow override is complete when it holds its own
/// keep-set.
/// </param>
/// <param name="MeasuredAt">
/// When the pair of byte figures was counted, Unix milliseconds; null when
/// nothing has counted them and from services predating contract 1.24. Null
/// is not zero: a destination no pass has reached holds an unknown amount,
/// and a client that draws that as empty claims it holds nothing when nobody
/// has looked.
/// </param>
/// <param name="DrilledAt">
/// When a restore drill last brought a sampled file back out of this
/// destination's replica, Unix milliseconds; null when none ever has, and
/// from services before contract 1.25 (ADR-0054). Null is not a failure:
/// "nobody has tried" and "we tried and it did not work" are different
/// answers, and the second is <paramref name="DrillFailure"/>.
/// </param>
/// <param name="DrillFiles">Files that drill restored whole; zero when it restored none.</param>
/// <param name="DrillFailure">
/// Why the last drill could not bring a file back, in its own words; null
/// when it could, and null when none has run. A destination may hold every
/// byte it was sent, prove possession of them, and still fail this — which
/// is the whole reason the field is separate from the sync state.
/// </param>
/// <param name="DrillLimit">
/// What the last drill could not prove when it passed with a stated limit
/// (contract 1.27, ADR-0054 Amendment 2): on a write-only set the service
/// holds no content key, so its drill proves the road back as far as the
/// sealed content — replica opens, index and catalogue rebuild, manifests
/// and segment records found — and says so here. Null when the drill proved
/// everything, when it failed, when none has run, and from services before
/// 1.27. A limit is not a failure: <paramref name="DrillFailure"/> is null
/// beside it, and a client must not render it as one.
/// </param>
/// <param name="VerifiedSealed">
/// Of the objects the last passed verification proved, how many were proved
/// by opening a record's AEAD tag at the destination (contract 1.32). Zero
/// from services before 1.32, which had the tier and did not count it.
/// </param>
/// <param name="VerifiedChunk">
/// Of the objects the last passed verification proved, how many were proved
/// by asking the destination for one leaf of the blob's Merkle commitment
/// and its authentication path, checked against the root the writer signed
/// into the index (contract 1.34). A sampled proof of the blob, not a
/// whole-blob one, and counted apart from <paramref name="VerifiedDigest"/>
/// for that reason. Zero from services before 1.34.
/// </param>
/// <param name="VerifiedDigest">
/// Of the objects the last passed verification proved, how many were proved
/// by hashing the whole sealed blob at the destination against the digest
/// the writer signed into the index (contract 1.32) — the proof a write-only
/// set's data plane has, since its records are sealed to a key the service
/// does not hold. Zero from services before 1.32, which had no such tier.
/// </param>
/// <param name="DeepSweep">
/// The destination's deep sweep: when its stored bytes were last read back
/// in full, how far the circuit under way has read, and how often one runs
/// (contract 1.46, ADR-0035 Amendment 3). Null where there is no sweep to
/// report — a kind nothing reads back in full, a destination no longer
/// declared — and from services before 1.46. Null is not "never swept": a
/// client draws nothing for it, and a sweep that has not run is a descriptor
/// with nothing closed.
/// </param>
/// <param name="FilesHeld">
/// Of the set's newest backup's files, how many have all their content at
/// this destination (contract 1.55, ADR-0088 Amendment 1): what a client's
/// circle shows. Worked out from what the ledger says the destination was
/// last delivered, or counted as a sync under way lands its content. Null
/// when nothing has ever been delivered there and no sync is counting it,
/// and when the set has no backup yet. Null is not zero: a client draws it as
/// not counted, never as holding none.
/// </param>
/// <param name="FilesTotal">
/// The newest backup's files: the denominator of <paramref name="FilesHeld"/>.
/// Null when the set has no backup yet.
/// </param>
/// <param name="HoldsNewest">
/// Whether the destination holds the newest backup whole, snapshot record
/// included. A copy sends that record last, so a destination can hold every
/// file's content and not yet the backup: only this lets a client draw 100%.
/// </param>
/// <param name="InRun">
/// Whether the set's live backup writes to this destination: the run's
/// stored files are gaining here as it goes, which a client folds into the
/// circle from the run's own progress.
/// </param>
/// <param name="Syncing">
/// Whether a sync to this destination is under way, so that
/// <paramref name="FilesHeld"/> and <paramref name="FilesTotal"/> are that
/// sync's own live count.
/// </param>
/// <param name="Requests">
/// What the destination's store was asked over the window a bill is read in
/// (contract 1.69, ADR-0111): every request this service sent it, for every
/// set that uses it. Null for a destination no store bills by the request —
/// a local path, a peer — and from services before 1.69. Null is not zero: a
/// client draws nothing for it, never a store asked nothing.
/// </param>
/// <param name="ArchivedMetadata">
/// An object of the replica's own, not a data blob, that the destination's
/// store holds only in an archival tier, keyed under the replica's root —
/// <c>repository-format</c>, an index object, a metadata blob (contract 1.70,
/// ADR-0112). Every opening of the replica reads such objects, so nothing
/// restores from there until it is rehydrated, whatever the row's state
/// says of the copy. Null where none was found, and from services before
/// 1.70.
/// </param>
/// <param name="ArchivedMetadataSince">
/// When <paramref name="ArchivedMetadata"/> was first found so, Unix
/// milliseconds; null with it.
/// </param>
/// <param name="NewBackupProof">
/// Where the destination's proof of new backups stands (contract 1.91,
/// ADR-0199 Amendment 2): the backup it was last proven through, and the
/// backup whose proof is under way with how far it has got. Null where it
/// has neither, and from services before 1.91. Null is not "proven through
/// nothing": a client draws nothing for it.
/// </param>
/// <param name="DrillReadBytes">
/// Every byte the last drill's restores read from the replica, as the pair's
/// row keeps it (contract 1.108, ADR-0054 Amendment 8). Null where that drill
/// failed or counted nothing, where none has run, and from services before
/// 1.108. Null is not nothing read.
/// </param>
/// <param name="DrillContentSealed">
/// Whether the sealed content is among what the last drill could not prove,
/// beside <paramref name="DrillLimit"/> (contract 1.116, ADR-0054 Amendment
/// 13): true where it is, false where the limit is of another kind, null where
/// the drill stated no limit, and from services before 1.116, whose limit a
/// client reads by how it opens (<see cref="DrillLimits.SealedContentPrefix"/>).
/// The limit's words may be in any language, so a client tells the sealed
/// content from any other limit by this and not by them.
/// </param>
/// <param name="DetailLanguage">
/// The language <paramref name="Detail"/> is said in, by name (contract 1.123,
/// ADR-0238 Amendment 7): the one the destination's ledger kept beside its own
/// words, or the request's where the service says why as the status is read.
/// Null with no detail, for words a ledger row kept before it said one, and
/// from services before 1.123; a client marks those as of a language not
/// known.
/// </param>
/// <param name="DrillLanguage">
/// The language the last drill said its <paramref name="DrillFailure"/> or its
/// <paramref name="DrillLimit"/> in, by name (contract 1.123, ADR-0238
/// Amendment 7). Null where it said neither, for words a ledger row kept
/// before it said one, and from services before 1.123.
/// </param>
public sealed record DestinationStatusDescriptor(
    string Name,
    string Kind,
    string State,
    ulong? LastSuccessAt,
    string? Detail,
    string FailureDomain,
    string Verification,
    ulong? BaselineCompletedAt = null,
    bool NeedsFull = false,
    string? Reason = null,
    long HeldBytes = 0,
    long OwedBytes = 0,
    ulong? MeasuredAt = null,
    ulong? DrilledAt = null,
    int DrillFiles = 0,
    string? DrillFailure = null,
    string? DrillLimit = null,
    int VerifiedSealed = 0,
    int VerifiedDigest = 0,
    int VerifiedChunk = 0,
    DeepSweepDescriptor? DeepSweep = null,
    long? FilesHeld = null,
    long? FilesTotal = null,
    bool HoldsNewest = false,
    bool InRun = false,
    bool Syncing = false,
    StoreRequestsDescriptor? Requests = null,
    string? ArchivedMetadata = null,
    ulong? ArchivedMetadataSince = null,
    NewBackupProofDescriptor? NewBackupProof = null,
    long? DrillReadBytes = null,
    bool? DrillContentSealed = null,
    string? DetailLanguage = null,
    string? DrillLanguage = null);

/// <summary>
/// Where a destination's proof of new backups stands, as its status row
/// reports it (contract 1.91, FR-VER-003, ADR-0199 Amendment 2): every blob a
/// backup needs that the backup proven there before it did not, proven where
/// it sits, a share a pass.
/// </summary>
/// <remarks>
/// A backup is named as the snapshot listing names it, and dated by when it
/// was taken. The counts are of the blobs the backup under proof needs beyond
/// the backup proven before it, as the last pass that asked about them
/// counted them: progress, which a client never renders as proof of the
/// backup.
/// </remarks>
/// <param name="ProvenSnapshotId">
/// The newest backup proven whole at the destination, hex; null when none
/// has been.
/// </param>
/// <param name="ProvenCapturedAt">
/// When that backup was taken, Unix milliseconds; null with it, and when the
/// service no longer holds it, a person or retention having deleted it.
/// </param>
/// <param name="ProvingSnapshotId">The backup whose proof is under way, hex; null when none is.</param>
/// <param name="ProvingCapturedAt">When that backup was taken, Unix milliseconds; null with it.</param>
/// <param name="BlobsProven">
/// Of the blobs that backup needs, how many are proven; null when no proof
/// is under way, and when the pass that last asked did not count them.
/// </param>
/// <param name="BlobsLeft">Of them, how many are left to prove; null with <paramref name="BlobsProven"/>.</param>
/// <param name="FailedBlob">
/// The store key of the blob of the backup under proof that did not prove at
/// the last pass that asked about it (contract 1.92, ADR-0199 Amendment 4):
/// that backup is not proven at the destination, and the one named by
/// <paramref name="ProvenSnapshotId"/> is the newest that is. Null while none
/// has failed, and from services before 1.92.
/// </param>
/// <param name="PassesLeft">
/// At least how many more passes the proof needs at the destination
/// (contract 1.95, ADR-0199 Amendment 14): the blobs left over the
/// destination's share a pass, rounded up. A pass proves no more than the
/// share, and fewer where the digest tier's byte budget leaves some over, so
/// the proof takes no fewer. Null with <paramref name="BlobsLeft"/>, and from
/// services before 1.95.
/// </param>
public sealed record NewBackupProofDescriptor(
    string? ProvenSnapshotId,
    ulong? ProvenCapturedAt,
    string? ProvingSnapshotId = null,
    ulong? ProvingCapturedAt = null,
    int? BlobsProven = null,
    int? BlobsLeft = null,
    string? FailedBlob = null,
    int? PassesLeft = null);

/// <summary>
/// What a cloud destination's store was asked, as its status row reports it
/// (contract 1.69, FR-DEST-019, ADR-0111): the requests this service sent it,
/// as the store would count them on its bill.
/// </summary>
/// <remarks>
/// Counted once an attempt, because a store bills each attempt: a retried put
/// is as many puts as it took, and a listing as many as it had pages. The
/// bytes received are what each answer said its body was, read or not.
/// </remarks>
/// <param name="Days">The days the window spans, today among them, in UTC.</param>
/// <param name="Puts">Puts sent.</param>
/// <param name="Gets">Gets sent: whole objects and ranges alike.</param>
/// <param name="Heads">Heads sent.</param>
/// <param name="Lists">Listing pages asked for.</param>
/// <param name="Deletes">Deletes sent.</param>
/// <param name="BytesSent">The bodies the requests carried.</param>
/// <param name="BytesReceived">The bodies the store said its answers carried.</param>
/// <param name="Since">
/// When counting began, Unix milliseconds, where that falls inside the
/// window: what was sent before it was never counted, so a client says the
/// count is partial rather than that the store was asked less. Null when the
/// count covers the whole window.
/// </param>
public sealed record StoreRequestsDescriptor(
    int Days,
    long Puts,
    long Gets,
    long Heads,
    long Lists,
    long Deletes,
    long BytesSent,
    long BytesReceived,
    ulong? Since = null);

/// <summary>
/// A destination's deep sweep as its status row reports it (contract 1.46,
/// ADR-0035 Amendment 3): the re-read of every stored blob against the digest
/// sealed into its own footer, carried over consecutive passes as a circuit.
/// </summary>
/// <remarks>
/// The sweep answers a different question from the sampled challenges
/// behind <see cref="DestinationStatusDescriptor.Verification"/>: not how
/// much of what was last sent has been proven, but when every stored object
/// was last read back. Only <paramref name="CircuitClosedAt"/> supports that
/// claim. A count read in the circuit under way is progress, and a client
/// must never render it as coverage.
/// </remarks>
/// <param name="IntervalDays">
/// Days between the close of one circuit and the start of the next, as the
/// scheduler keeps them; null when nothing sweeps this destination on a
/// schedule — a peer whose operator stated no cadence, read in full only when
/// a person asks through <c>verify_destination</c>.
/// </param>
/// <param name="CircuitClosedAt">
/// When a circuit last closed — every stored blob read back and matched to
/// its seal — Unix milliseconds; null when none ever has.
/// </param>
/// <param name="ReadThisCircuit">Blobs read in the circuit under way; zero when none is.</param>
/// <param name="LastReadAt">When the sweep last read anything, Unix milliseconds; null when it never has.</param>
/// <param name="Stalls">
/// Segments in a row that stopped short, at a blob that would not read or at
/// a replica that could not be read; zero once one gets through. The circuit
/// is retried under back-off meanwhile, and three in a row raise a notice.
/// </param>
/// <param name="StalledOn">
/// The store key of the blob the last stalled segment could not read; null
/// when the replica itself could not be read, and when nothing is stalled.
/// </param>
/// <param name="CircuitArchived">
/// Blobs the circuit that last closed passed over because the store holds
/// them only in an archival tier, unread (contract 1.66, ADR-0106). Zero
/// when it read every one; then, and only then, the close says every stored
/// object was read back. A service before 1.66 sends none.
/// </param>
public sealed record DeepSweepDescriptor(
    int? IntervalDays,
    ulong? CircuitClosedAt,
    int ReadThisCircuit = 0,
    ulong? LastReadAt = null,
    int Stalls = 0,
    string? StalledOn = null,
    int CircuitArchived = 0);

/// <summary>One set's derived protection status, with the per-destination matrix beneath it.</summary>
/// <param name="SetName">The set's name.</param>
/// <param name="Status">The derived status — computed from the matrix, never beside it (ADR-0028 §8).</param>
/// <param name="NextRun">When the schedule next fires, ISO-8601, or null for manual-only.</param>
/// <param name="LastCompletedAt">
/// When the set's last committed backup settled, Unix milliseconds — the
/// operand every destination's catch-up demotion compares against, so a
/// client can render "behind the backup that finished at …" without
/// re-deriving anything (contract 1.22). Null when no run has committed,
/// and from older services.
/// </param>
/// <param name="Destinations">The matrix rows, in declaration order.</param>
/// <param name="LastFullWalkAt">
/// When the set was last walked in full, every folder looked at whatever the
/// change journal said, Unix milliseconds (contract 1.82, FR-SNP-012). Null
/// for a set whose backups ask no journal — every one of them walks in full,
/// and <paramref name="LastCompletedAt"/> says when the last did — for a set
/// never backed up, and from older services.
/// </param>
/// <param name="PendingChanges">
/// How many changed files the set's next backup will take, or why it will
/// walk in full, as last counted (contract 1.83, FR-SNP-013). Null for a set
/// whose backups ask no change journal, before the first count, and from
/// older services.
/// </param>
/// <param name="NotFetched">
/// The online-only files the set's last backup could not fetch from their
/// provider, and since when backups have been missing some (contract 1.84,
/// FR-SNP-014). Null where the last backup fetched every one, before the
/// first backup, and from older services.
/// </param>
/// <param name="LeavesOnlineOnly">
/// True where the set leaves its online-only files to their cloud provider
/// (contract 1.89, FR-SNP-015): its backups fetch none, so a file new or
/// changed there is kept only by its provider. Null for a set that fetches
/// them, and from older services.
/// </param>
/// <param name="NextFullWalkAt">
/// When the set's next full walk falls due, Unix milliseconds (contract 1.99,
/// FR-SNP-012, ADR-0189 Amendment 2): when the set's own full walk says, or
/// a week after <paramref name="LastFullWalkAt"/> where it names none (a day
/// before ADR-0189 Amendment 5).
/// The first backup at or after it walks in full. Once it is due, or where it
/// cannot be told, the time the status was taken. Null where
/// <paramref name="LastFullWalkAt"/> is, and from older services.
/// </param>
/// <param name="CapturesThroughVolumeSnapshot">
/// True where the set asks that its backups capture through a volume snapshot
/// (contract 1.113, FR-SNP-018, ADR-0072 Amendment 7). Null for a set that
/// does not ask, and from older services.
/// </param>
/// <param name="ReadLiveBecause">
/// Why the set's last backup read a root live rather than through a volume
/// snapshot, in words for a person, each reason once, in the order of the
/// first root read live for it (contract 1.113): the reasons its job's detail
/// gives after <c>read live:</c>. Null where that backup gave none — every
/// root read through a volume snapshot, or a set that does not ask — before
/// the set's first backup, and from older services.
/// </param>
public sealed record BackupSetStatusDescriptor(
    string SetName,
    BackupSetStatus Status,
    string? NextRun,
    IReadOnlyList<DestinationStatusDescriptor> Destinations,
    ulong? LastCompletedAt = null,
    ulong? LastFullWalkAt = null,
    PendingChangesDescriptor? PendingChanges = null,
    NotFetchedDescriptor? NotFetched = null,
    bool? LeavesOnlineOnly = null,
    ulong? NextFullWalkAt = null,
    bool? CapturesThroughVolumeSnapshot = null,
    IReadOnlyList<string>? ReadLiveBecause = null);

/// <summary>
/// The changed files a set's next backup will take (contract 1.83,
/// FR-SNP-013, ADR-0192): counted over the folders the change journal named
/// since the set's last backup, judged as that backup will judge them.
/// </summary>
/// <param name="Files">
/// The files new, changed, changed only in their metadata, or moved, that the
/// next backup will write. Null where it will walk in full, and
/// <paramref name="WalksInFullBecause"/> says why.
/// </param>
/// <param name="WalksInFullBecause">
/// Why the next backup will walk every folder rather than those named, in
/// words for a person: no backup yet, its full walk due, a journal that
/// cannot say. Null where <paramref name="Files"/> is counted.
/// </param>
/// <param name="CountedAt">When it was counted, Unix milliseconds.</param>
/// <param name="FilesToFetch">
/// How many of <paramref name="Files"/> are online-only files the next backup
/// must fetch from their cloud provider: one new, or whose content changed
/// (contract 1.86, ADR-0192 Amendment 2). Null where nothing is counted, and
/// from a service before 1.86.
/// </param>
/// <param name="BytesToFetch">The bytes of those files, as the count found them; null where they are.</param>
public sealed record PendingChangesDescriptor(
    long? Files,
    string? WalksInFullBecause,
    ulong CountedAt,
    long? FilesToFetch = null,
    long? BytesToFetch = null);

/// <summary>
/// The online-only files a set's last backup could not fetch from their
/// provider (contract 1.84, FR-SNP-014, ADR-0193). A run stops asking the
/// provider after the first fetch that fails (ADR-0185), so one failure is
/// what <paramref name="Path"/> and <paramref name="Reason"/> name.
/// </summary>
/// <param name="Files">How many online-only files the last backup did not fetch.</param>
/// <param name="KeptEarlier">
/// How many of them keep the version backed up before, as it was then; the
/// rest are not in that backup at all (ADR-0185 Amendment 3): a file new to
/// the set, or any where the backup was asked to walk in full.
/// </param>
/// <param name="Since">
/// When the first of the backups that have each missed some ran, Unix
/// milliseconds: kept while every backup after it misses some, and let go of
/// by the first that fetches every one.
/// </param>
/// <param name="Path">
/// What the provider failed first, as the set's backup names it: the file
/// whose fetch failed, or since contract 1.90 the folder whose listing failed.
/// </param>
/// <param name="Reason">The provider's words for that failure.</param>
/// <param name="Folders">
/// How many folders its provider holds the last backup could not list
/// (contract 1.90, ADR-0193 Amendment 3), or null where it missed none and
/// from an older service.
/// </param>
/// <param name="FoldersKeptEarlier">
/// How many of those folders keep what was backed up before (ADR-0185
/// Amendment 6); the rest are empty in that backup. Null where
/// <paramref name="Folders"/> is.
/// </param>
/// <param name="Listing">
/// True where <paramref name="Path"/> is a folder whose listing failed,
/// rather than a file whose fetch did; null otherwise and from an older
/// service.
/// </param>
public sealed record NotFetchedDescriptor(
    long Files,
    long KeptEarlier,
    ulong Since,
    string Path,
    string Reason,
    long? Folders = null,
    long? FoldersKeptEarlier = null,
    bool? Listing = null);

/// <summary>
/// The background window's state at the instant the status was observed
/// (ADR-0069, NFR-PERF-013). Reporting only, in this contract version: the
/// window is edited in the configuration file, as <c>max_concurrent_backups</c>
/// is, and a console control for it is owed rather than built.
/// </summary>
/// <param name="Text">The configured window, <c>HH:mm-HH:mm</c> in the service machine's local time.</param>
/// <param name="Open">
/// Whether background work may start right now. Evaluated at the instant
/// <see cref="StatusResult.ObservedAt"/> names and from the same parsed window
/// the scheduler's pass uses, so a client cannot see the two disagree.
/// </param>
/// <param name="ChangesAt">
/// When the state next changes, Unix milliseconds: the next opening when shut,
/// the next closing when open. One boundary rather than both, because the
/// other is not the one a person is waiting on; and an instant rather than a
/// duration, because a duration computed at the service goes stale in the
/// client's hands.
/// </param>
public sealed record BackgroundWindowDescriptor(string Text, bool Open, ulong ChangesAt);

/// <summary>A byte rate as configured (contract 1.43, NFR-PERF-013).</summary>
/// <param name="Text">The configured text, e.g. <c>40 MiB/s</c> — what a person wrote, for display.</param>
/// <param name="BytesPerSecond">The same rate in bytes a second, for a client that computes with it.</param>
public sealed record ByteRateDescriptor(string Text, long BytesPerSecond);

/// <summary>One destination's transfer limit, as configured (contract 1.43, NFR-PERF-013).</summary>
/// <param name="DestinationName">The declared destination the limit is on.</param>
/// <param name="Text">The configured text, e.g. <c>2 MiB/s</c>.</param>
/// <param name="BytesPerSecond">The same rate in bytes a second.</param>
public sealed record DestinationTransferLimitDescriptor(string DestinationName, string Text, long BytesPerSecond);

/// <summary>A share of the machine's processors as configured (contract 1.97, NFR-PERF-013).</summary>
/// <param name="Text">The configured text, e.g. <c>25%</c> — what a person wrote, for display.</param>
/// <param name="Percent">The same share as a whole percentage of every processor together, 1 to 99.</param>
public sealed record CpuShareDescriptor(string Text, int Percent);

/// <summary>
/// The limits background work is held to (contract 1.43, ADR-0074,
/// NFR-PERF-013): the read limit on background captures, each limited
/// destination's transfer limit and, since 1.97, the share of the machine's
/// processors (ADR-0200). A person's work is never held to any of them.
/// </summary>
/// <param name="ReadLimit">The rate background captures read their sources at, or null for none.</param>
/// <param name="TransferLimits">Each limited destination's rate, in declaration order; empty when none is limited.</param>
/// <param name="CpuLimit">
/// The share of the machine's processors background work is held to, or null
/// for none — which is also what a pre-1.97 service says.
/// </param>
public sealed record BackgroundLimitsDescriptor(
    ByteRateDescriptor? ReadLimit,
    IReadOnlyList<DestinationTransferLimitDescriptor> TransferLimits,
    CpuShareDescriptor? CpuLimit = null);

/// <summary>
/// One machine's status. Always the per-set detail: a summary is derived from
/// this and never stored beside it, so the never-merge rules (NFR-OPS-002) hold
/// wherever the summary is computed.
/// </summary>
/// <param name="MachineName">The machine this service speaks for.</param>
/// <param name="Sets">Per-set detail.</param>
/// <param name="ObservedAt">When the service produced this, Unix milliseconds.</param>
/// <param name="Notices">Durable events awaiting a human — surfaced here until acknowledged (10 §3.1).</param>
/// <param name="BackgroundWindow">
/// The background window in force, or null (contract 1.39, ADR-0069). Null
/// means the same thing from a service that has no window configured and from
/// one older than 1.39: draw no line. Conflating them is honest here rather
/// than lossy, because a client does nothing different in the two cases — and
/// "no window" is itself the compatibility rule, an absent window being always
/// open.
/// </param>
/// <param name="BackgroundLimits">
/// The limits in force, or null when nothing is limited (contract 1.43,
/// ADR-0074; the CPU limit since 1.97, ADR-0200). Null from a service with no limit configured and from one
/// older than 1.43 alike, for the window's reason: both mean draw no line, and
/// an absent limit has always meant unlimited.
/// </param>
public sealed record StatusResult(
    string MachineName,
    IReadOnlyList<BackupSetStatusDescriptor> Sets,
    ulong ObservedAt,
    IReadOnlyList<string> Notices,
    BackgroundWindowDescriptor? BackgroundWindow = null,
    BackgroundLimitsDescriptor? BackgroundLimits = null) : ServiceResult;

/// <summary>The client configuration as JSON.</summary>
/// <param name="Json">The configuration document.</param>
public sealed record ConfigurationResult(string Json) : ServiceResult;

/// <summary>What a service is, for a client deciding whether it can talk to it.</summary>
/// <param name="ContractVersion">The contract version the service speaks.</param>
/// <param name="ServiceVersion">The service build's version.</param>
/// <param name="MachineName">The machine it speaks for.</param>
/// <param name="StateDirectory">The state directory whose writer role it holds.</param>
/// <param name="RemoteBindingEnabled">Whether the remote binding is on.</param>
/// <param name="ActiveJobs">How many jobs are running now.</param>
/// <param name="ArchivesRoot">
/// The root an older build kept the per-set staging archives under (ADR-0034), on the
/// service's machine. A path, not a secret — a console on the same machine
/// uses it to verify a restore passphrase locally, without the passphrase
/// ever crossing this contract (ADR-0041, NFR-SEC-009).
/// </param>
/// <param name="RestoreGrantRecipient">
/// The public half of this service's envelope recipient keypair (ADR-0042
/// §4), lowercase hex. What a client seals write-only provisioning and
/// restore-grant envelopes to — public by construction, never sensitive.
/// </param>
/// <param name="SetupState">
/// How far first-run setup has got — <c>"setup_required"</c> or
/// <c>"ready"</c> (ADR-0044 §7 as amended by ADR-0060, FR-SVC-011). A
/// client meeting the unfinished state shows the ceremony in place of its
/// normal views. Null from a service older than contract 1.13, which a
/// client reads as "cannot tell" and so as no reason to interrupt anybody.
/// Contract 1.14 to 1.30 had a third value, <c>"kit_required"</c>, between
/// the two; the recovery kit it waited for is withdrawn, and a client that
/// still knows the word treats it as the ceremony being unfinished.
/// </param>
/// <param name="DeviceId">
/// This device's public identity, lowercase hex. Public by construction;
/// the device's private key never leaves the service (ADR-0010).
/// </param>
/// <param name="LogLevel">
/// The default level in force, by name (ADR-0043 §6). Carried here so a
/// console can show what the service is logging without a second round trip,
/// the same way the Maintenance card already reads this result. Null from a
/// service older than contract 1.15.
/// </param>
/// <param name="SignedInUser">
/// Whose session this connection has presented, or null when it has presented
/// none — which is how a client learns it must show a login screen rather than
/// its normal views (FR-USR-001). Null also from a service older than contract
/// 1.16, where nobody was ever signed in and everyone was "the operator".
/// </param>
/// <param name="SignedInRole">
/// That account's role, by name, so a console can hide the account-management
/// controls it would only be refused for. The refusal is still enforced at the
/// service — this saves a round trip, it does not decide anything.
/// </param>
/// <param name="KdfSalt">
/// The installation's Argon2id salt, lowercase hex (contract 1.28): the
/// public half of its key derivation, which every archive it writes records
/// in its own descriptor. With the three parameters beside it and the
/// passphrase, a client derives the same authority the console's restore
/// ceremony derives — and seals the grant a set-up installation's restore
/// needs (ADR-0042 §5) without holding the archive. Null until first-run
/// setup has run, and from services before 1.28.
/// </param>
/// <param name="KdfMemoryKib">Argon2id memory cost, KiB; null with <paramref name="KdfSalt"/>.</param>
/// <param name="KdfIterations">Argon2id time cost; null with <paramref name="KdfSalt"/>.</param>
/// <param name="KdfParallelism">Argon2id lanes; null with <paramref name="KdfSalt"/>.</param>
/// <param name="SealingPublicKey">
/// The installation's X25519 sealing public key, lowercase hex — the
/// verifier a client compares its derivation against before sending
/// anything, so a wrong passphrase is caught where it was typed. Public by
/// construction: it is what content is sealed <em>to</em>. Null with
/// <paramref name="KdfSalt"/>.
/// </param>
public sealed record ServiceDescriptionResult(
    string ContractVersion,
    string ServiceVersion,
    string MachineName,
    string StateDirectory,
    bool RemoteBindingEnabled,
    int ActiveJobs,
    string? ArchivesRoot = null,
    string? RestoreGrantRecipient = null,
    string? SetupState = null,
    string? DeviceId = null,
    string? LogLevel = null,
    string? SignedInUser = null,
    string? SignedInRole = null,
    string? KdfSalt = null,
    uint? KdfMemoryKib = null,
    uint? KdfIterations = null,
    byte? KdfParallelism = null,
    string? SealingPublicKey = null) : ServiceResult;

/// <summary>
/// One archive a destination holds, as discovery reads it from the
/// descriptor and the cleartext object names (ADR-0061 §2, contract 1.30).
/// </summary>
/// <param name="RepositoryId">The repository id, lowercase hex — the directory's name at the destination.</param>
/// <param name="FormatVersion">The descriptor's format version.</param>
/// <param name="CreatedAt">When the repository was created, Unix milliseconds (informational).</param>
/// <param name="CreatedBy">The implementation that created it (informational).</param>
/// <param name="KdfSalt">The archive's Argon2id salt, lowercase hex — public, recorded in its descriptor.</param>
/// <param name="KdfMemoryKib">Argon2id memory cost, KiB.</param>
/// <param name="KdfIterations">Argon2id time cost.</param>
/// <param name="KdfParallelism">Argon2id lanes.</param>
/// <param name="SealingPublicKey">
/// The archive's X25519 sealing public key, lowercase hex: the verifier a
/// client compares its derivation against before sending an envelope.
/// </param>
/// <param name="SnapshotObjects">How many snapshot objects the archive holds.</param>
/// <param name="HighestPublicationSequence">The highest publication counter among them; zero with none.</param>
/// <param name="OwnedBySet">The configured set whose archive this already is, by name; null when nobody's.</param>
/// <param name="SameInstallation">Whether this installation's own credential wrote it — the sealing keys agree.</param>
public sealed record DiscoveredArchiveDescriptor(
    string RepositoryId,
    int FormatVersion,
    ulong CreatedAt,
    string CreatedBy,
    string KdfSalt,
    uint KdfMemoryKib,
    uint KdfIterations,
    byte KdfParallelism,
    string SealingPublicKey,
    int SnapshotObjects,
    ulong HighestPublicationSequence,
    string? OwnedBySet,
    bool SameInstallation);

/// <summary>The archives a destination holds (ADR-0061 §2).</summary>
/// <param name="DestinationName">The destination looked in.</param>
/// <param name="Archives">Every readable archive, in repository-id order.</param>
/// <param name="Warnings">Directories that looked like archives and did not read, one line each.</param>
public sealed record ArchivesDiscoveredResult(
    string DestinationName,
    IReadOnlyList<DiscoveredArchiveDescriptor> Archives,
    IReadOnlyList<string> Warnings) : ServiceResult;

/// <summary>
/// The set an archive was adopted as (ADR-0061 §3): what the archive
/// recorded, what the caller overrode, and what the service did about the
/// writer identity.
/// </summary>
/// <param name="SetId">The set's id — the archive's own, or freshly minted when it held no snapshot.</param>
/// <param name="SetName">The set's name as configured.</param>
/// <param name="RepositoryId">The adopted repository, lowercase hex.</param>
/// <param name="Roots">The roots as configured, labels materialised.</param>
/// <param name="MissingRoots">Recorded root paths that do not exist on this machine — reported, not refused.</param>
/// <param name="Schedule">The schedule as configured; null for manual-only.</param>
/// <param name="IncludeRules">The include rules the archive's newest snapshot recorded.</param>
/// <param name="ExcludeRules">The exclude rules it recorded.</param>
/// <param name="SnapshotCount">How many snapshots the archive holds.</param>
/// <param name="NewestSnapshotId">The newest snapshot's id, hex; null with none.</param>
/// <param name="NewestSnapshotAt">When it completed, Unix milliseconds; null with none.</param>
/// <param name="WriterIdentityResumed">
/// Whether this installation now writes under the archive's writer identity.
/// True only when nothing here had published yet and the archive has one
/// writer; otherwise the next run re-sends unchanged content once (ADR-0006's
/// device domain), and <paramref name="Lines"/> says so.
/// </param>
/// <param name="AlreadyAdopted">The set was already configured against this archive; nothing was repeated.</param>
/// <param name="Lines">What was done, for a person.</param>
/// <param name="Retention">
/// The set's own retention policy as configured — what it will now delete
/// by, taken from the archive's newest record (FR-DR-006, contract 1.40).
/// Null when the set defers retention, and from a service older than 1.40.
/// A destination's override is never in an archive to recover (FR-DEST-006).
/// </param>
public sealed record ArchiveAdoptedResult(
    string SetId,
    string SetName,
    string RepositoryId,
    IReadOnlyList<BackupRootDescriptor> Roots,
    IReadOnlyList<string> MissingRoots,
    string? Schedule,
    IReadOnlyList<string> IncludeRules,
    IReadOnlyList<string> ExcludeRules,
    int SnapshotCount,
    string? NewestSnapshotId,
    ulong? NewestSnapshotAt,
    bool WriterIdentityResumed,
    bool AlreadyAdopted,
    IReadOnlyList<string> Lines,
    RetentionPolicyDescriptor? Retention = null) : ServiceResult;

/// <summary>One root as an archive recorded it, and whether it is here (FR-DR-009).</summary>
/// <param name="RecordedPath">The path the root had where the archive was written — a hint, not an instruction.</param>
/// <param name="Label">The root's persisted label (ADR-0040); null for a set that recorded a single unlabelled root.</param>
/// <param name="Resolves">Whether the path names an existing folder on this machine.</param>
public sealed record RecoveredRootDescriptor(string RecordedPath, string? Label, bool Resolves);

/// <summary>
/// What adopting an archive would declare, before anything takes effect
/// (FR-DR-009, contract 1.42): the answer to <c>preview_adoption</c>.
/// </summary>
/// <remarks>
/// Every field is what the archive's newest record says, not what the
/// caller asked for: the overrides <c>adopt_archive</c> takes are applied
/// by the person on top of this, and the confirmation is over the recorded
/// shape alone. A preview writes nothing.
/// </remarks>
/// <param name="DestinationName">The destination the archive was read at.</param>
/// <param name="RepositoryId">The archive, lowercase hex.</param>
/// <param name="SetId">The set id the newest snapshot recorded; null when the archive holds no snapshot.</param>
/// <param name="SetName">The recorded name; null when the archive records none and adoption needs one given.</param>
/// <param name="Roots">Each recorded root with its path and whether that path resolves here.</param>
/// <param name="Schedule">The recorded schedule; null for manual-only.</param>
/// <param name="IncludeRules">The recorded include rules.</param>
/// <param name="ExcludeRules">The recorded exclude rules.</param>
/// <param name="Retention">
/// The set's own retention policy as recorded — what the adopted set would
/// delete by. Null when it defers retention, or when the recorded policy is
/// refused (a rule of zero), which <paramref name="Lines"/> says.
/// </param>
/// <param name="SnapshotCount">How many snapshots the archive holds.</param>
/// <param name="NewestSnapshotId">The newest snapshot's id, hex; null with none.</param>
/// <param name="NewestSnapshotAt">When it completed, Unix milliseconds; null with none.</param>
/// <param name="AlreadyAdopted">A set is already configured against this very archive.</param>
/// <param name="Confirmation">
/// The token <c>adopt_archive</c> must carry: a digest of the recorded shape
/// above, so an archive that changes between the preview and the adoption
/// is refused rather than adopted as something nobody saw.
/// </param>
/// <param name="Lines">What the preview found, for a person.</param>
public sealed record AdoptionPreviewResult(
    string DestinationName,
    string RepositoryId,
    string? SetId,
    string? SetName,
    IReadOnlyList<RecoveredRootDescriptor> Roots,
    string? Schedule,
    IReadOnlyList<string> IncludeRules,
    IReadOnlyList<string> ExcludeRules,
    RetentionPolicyDescriptor? Retention,
    int SnapshotCount,
    string? NewestSnapshotId,
    ulong? NewestSnapshotAt,
    bool AlreadyAdopted,
    string Confirmation,
    IReadOnlyList<string> Lines) : ServiceResult;

/// <summary>
/// What this service is logging and where it is putting it (ADR-0043 §6,
/// FR-SVC-010) — the answer to <see cref="GetDiagnosticsCommand"/>.
/// </summary>
/// <remarks>
/// There is no path anywhere in this result, and that is the point. A service
/// that exposes no raw filesystem access to clients (threat T-16) does not
/// start by handing one out to say where it writes; whoever may read the file
/// already knows the state directory, and a remote console could not open it
/// anyway.
/// </remarks>
/// <param name="DefaultLevel">The level in force where no category rule matches, by name.</param>
/// <param name="CategoryLevels">
/// The category prefixes with their own level, longest-prefix wins. Empty when
/// one level covers everything.
/// </param>
/// <param name="DurableSink">
/// Whether records are being written to a file that survives a restart. False
/// means the ring is all there is, which is what a client needs to know before
/// telling somebody to "send us the log".
/// </param>
/// <param name="RetainFiles">How many rolled files are kept, newest first.</param>
/// <param name="MaximumFileBytes">How large one file may grow before it rolls.</param>
/// <param name="RingCapacity">How many records the readable ring holds.</param>
/// <param name="OldestSequence">
/// The oldest sequence still in the ring — a cursor older than this has missed
/// records.
/// </param>
/// <param name="NextSequence">The sequence the next record will take.</param>
public sealed record DiagnosticsResult(
    string DefaultLevel,
    IReadOnlyDictionary<string, string> CategoryLevels,
    bool DurableSink,
    int RetainFiles,
    long MaximumFileBytes,
    int RingCapacity,
    long OldestSequence,
    long NextSequence) : ServiceResult;

/// <summary>
/// One log record as it crosses the command surface (ADR-0043 §4).
/// </summary>
/// <remarks>
/// Rendered, not structured. The service holds each record as its name/value
/// state so it can be rendered twice — in full for the local file, redacted for
/// anything crossing the boundary — and handing the raw values to a client
/// would hand across exactly what redaction exists to withhold. What a client
/// receives is the rendering it is entitled to (NFR-SEC-006, NFR-PRIV-003).
/// Its parts are renderings too: what fills a hole crosses as the caller may
/// see it, never as the value it was logged with.
/// </remarks>
/// <param name="Sequence">The record's monotonic sequence — the cursor, and what correlates it with the on-disk line.</param>
/// <param name="TimestampUnixMilliseconds">When it was captured, UTC.</param>
/// <param name="Level">The level, by name.</param>
/// <param name="EventId">The stable event id (ADR-0043 §3) — what a bug report quotes.</param>
/// <param name="Category">The logger category, which is the declaring type's full name.</param>
/// <param name="Message">The rendered message, redacted or not according to who asked.</param>
/// <param name="ExceptionType">The exception's type name, when one was logged.</param>
/// <param name="ExceptionMessage">The exception's message, when one was logged.</param>
/// <param name="Parts">
/// The message as its template's words and what fills its holes, apart, each
/// rendered as <paramref name="Message"/> is and with the language it is said
/// in (contract 1.122, ADR-0238 Amendment 6). Joined, they are the message
/// without its exception, which this record carries apart. Null from an
/// older service.
/// </param>
public sealed record LogRecordDescriptor(
    long Sequence,
    long TimestampUnixMilliseconds,
    string Level,
    int EventId,
    string Category,
    string Message,
    string? ExceptionType = null,
    string? ExceptionMessage = null,
    IReadOnlyList<LogMessagePart>? Parts = null);

/// <summary>
/// A piece of a log record's message: its template's words, or what filled
/// one of its holes (contract 1.122, ADR-0238 Amendment 6).
/// </summary>
/// <param name="Text">The piece, rendered for whoever asked.</param>
/// <param name="Language">
/// The language the piece is said in, by name: English for the template's
/// words, which are the log's own. Null for what fills a hole, which names
/// none.
/// </param>
public sealed record LogMessagePart(string Text, string? Language);

/// <summary>
/// A page of the log ring — the answer to <see cref="ReadLogCommand"/>.
/// </summary>
/// <param name="Records">The page, oldest first.</param>
/// <param name="NextSequence">The cursor to pass next. Unchanged when nothing new arrived.</param>
/// <param name="Dropped">
/// Whether the reader's cursor was older than anything still held, so records
/// were missed. A different fact from an empty page, and worth showing: a
/// client that silently treats the two alike will one day report a quiet
/// service that was in fact logging faster than anyone was reading.
/// </param>
public sealed record LogRecordsResult(
    IReadOnlyList<LogRecordDescriptor> Records,
    long NextSequence,
    bool Dropped) : ServiceResult;

/// <summary>
/// One diagnostic bundle — the answer to <see cref="ExportDiagnosticsCommand"/>
/// (contract 1.52, ADR-0081).
/// </summary>
/// <remarks>
/// The bundle is a zip whose <c>README.txt</c> says, in words, what it carries
/// and what it leaves out, and whose <c>manifest.json</c> says the same to a
/// tool. The fields beside the bytes are what a client prints without opening
/// them.
/// </remarks>
/// <param name="FileName">
/// The name the service suggests for the file: the product and the moment it
/// was built, and nothing that names the machine or its owner.
/// </param>
/// <param name="ContentBase64">
/// The bundle's bytes, base64. Text rather than a byte array because no
/// contract member carries raw bytes: that is how key material would cross
/// without being named as such.
/// </param>
/// <param name="IncludesPaths">Whether its person opted in to plaintext paths for this bundle.</param>
/// <param name="Entries">The files inside, in the order they were written.</param>
/// <param name="LogRecords">How many log records the bundle carries.</param>
/// <param name="LogRecordsLeftOut">
/// How many records the ring held that the bundle does not, oldest first, to
/// keep within <see cref="MaximumContentBytes"/>. Zero when it carries all of them.
/// </param>
public sealed record DiagnosticBundleResult(
    string FileName,
    string ContentBase64,
    bool IncludesPaths,
    IReadOnlyList<string> Entries,
    int LogRecords,
    int LogRecordsLeftOut) : ServiceResult
{
    /// <summary>
    /// The largest bundle the service builds, in bytes before encoding. A
    /// frame carries 8 MiB, and the bytes travel as base64 — four characters
    /// for every three — inside the result's envelope, so a bundle at this size
    /// still clears the cap with room to spare. The service drops the log's
    /// oldest records until it fits.
    /// </summary>
    public const int MaximumContentBytes = 5 * 1024 * 1024;
}

/// <summary>
/// A minted or resumed session (FR-USR-003; ADR-0045 §5).
/// </summary>
/// <param name="Token">
/// The opaque session token. Held in the service's memory only — a restart
/// ends every session — and presented on each new connection through
/// <see cref="ResumeSessionCommand"/>.
/// </param>
/// <param name="User">Whose session it is.</param>
/// <param name="Role">That account's role, by name.</param>
/// <param name="IdleExpiresAtUnixMilliseconds">When the session lapses if nothing uses it.</param>
/// <param name="AbsoluteExpiresAtUnixMilliseconds">When it ends regardless of use.</param>
/// <remarks>
/// The token is a credential and is treated as one: it crosses on the verb
/// that mints it and on the verb that presents it, and nowhere else. It is not
/// carried on <see cref="ServiceDescriptionResult"/> and never reaches a log —
/// the session records name the account, never the token.
/// </remarks>
public sealed record SessionResult(
    string Token,
    string User,
    string Role,
    long IdleExpiresAtUnixMilliseconds,
    long AbsoluteExpiresAtUnixMilliseconds) : ServiceResult;

/// <summary>One account as a client may see it — never a credential.</summary>
/// <param name="Name">The account name.</param>
/// <param name="Role">Its role, by name.</param>
/// <param name="CreatedAtUnixMilliseconds">When it was created.</param>
/// <param name="IsOwner">Whether this is the account that cannot be deleted.</param>
public sealed record UserDescriptor(
    string Name, string Role, long CreatedAtUnixMilliseconds, bool IsOwner);

/// <summary>The installation's accounts.</summary>
/// <param name="Users">Every account, oldest first.</param>
public sealed record UserListResult(IReadOnlyList<UserDescriptor> Users) : ServiceResult;
