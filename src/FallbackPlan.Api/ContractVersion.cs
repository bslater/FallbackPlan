using System.Globalization;
using FallbackPlan.Api.Resources;

namespace FallbackPlan.Api;

/// <summary>
/// The client↔service contract version (ADR-0028 §7).
/// </summary>
/// <remarks>
/// <para>
/// Versioned independently of the repository format and of the peer protocol.
/// ADR-0003 anticipates exactly this: repository encoding is canonical CBOR,
/// while "wire protocols are versioned independently and may use a different
/// encoding". Nothing here is durable — a contract change never touches a byte
/// already written.
/// </para>
/// <para>
/// Compatibility is by <b>major</b>. A client and service that disagree on the
/// major version must refuse to proceed with both versions named (FR-SVC-007),
/// because the failure users of a legacy backup service met was an
/// unexplained blank window. A
/// console in topology 3 routinely meets services at several versions at once,
/// so the refusal is per service and never stops the console starting.
/// </para>
/// </remarks>
/// <param name="Major">Incompatible changes.</param>
/// <param name="Minor">Additive changes an older peer can ignore.</param>
public readonly record struct ContractVersion(int Major, int Minor)
{
    /// <summary>The version this build speaks.</summary>
    /// <remarks>
    /// 1.7 added the configuration surface: set and destination CRUD, the
    /// folder browser, draft validation, and the pairing-invite verbs
    /// (ADR-0037). 1.8 added preview_set_changes / set_change_preview, made
    /// upsert_backup_set answer a material root-or-rules edit with
    /// configuration_change, and honours run_backup's full flag over the
    /// service (ADR-0038). 1.9 added the operator-loop verbs —
    /// list_notices / acknowledge_notice over the notices ledger and unpair
    /// for ending a pairing from a console — and enriched list_directory
    /// with modification times, change markers against the set's previous
    /// snapshot, and the names deleted since it (ADR-0039). 1.10 added
    /// multi-root sets (ADR-0040): roots on the set descriptor and on
    /// preview_set_changes — upsert accepts roots or root, roots winning —
    /// and the preview answers a draft with no saved set against an empty
    /// baseline. 1.11 added the guided restore (ADR-0041):
    /// open_restore_source / close_restore_source over per-set staging,
    /// replica and peer sources; source, several paths, target, existing
    /// and in-place options on the restore verbs; plan conflicts and the
    /// persisted-receipt summary on their results; and the archives root on
    /// describe_service. 1.12 added write-only repositories (ADR-0042):
    /// provision_write_only_set carrying the sealed write bundle for both the
    /// create and adopt ceremonies, the optional sealed restore-grant
    /// envelope on open_restore_source, the grant-recipient public key on
    /// describe_service, and the sealed-record count on verification results
    /// so a records-level sweep of a write-only set reads as neither damage
    /// nor a clean content check.
    /// 1.13 added first-run setup (ADR-0044): provision_installation
    /// carrying the sealed write bundle for the installation rather than for
    /// a named set — a service on its first run has no sets — and the setup
    /// state on describe_service, so a client learns it must capture the
    /// passphrase before anything else. Local callers only; a paired remote
    /// console is refused.
    /// 1.14 finished that ceremony (ADR-0044's amendment, ADR-0013's):
    /// confirm_recovery_kit records that the installation's kit was saved,
    /// describe_service gains a kit_required state between setup_required
    /// and ready plus this device's public identity for the kit to record,
    /// and validate_set_draft answers a draft's roots and destinations with
    /// a failure-domain warning (FR-SNP-007).
    /// 1.15 opened the diagnostics the engine had been writing to nobody
    /// (ADR-0043 §6, FR-SVC-010): get_diagnostics reports the levels in
    /// force and whether a durable sink exists — never where it is (T-16);
    /// read_log serves the in-memory ring by cursor, paginated because
    /// FrameCodec caps a frame at 8 MiB and "send me everything" is not a
    /// thing a log reader may ask; and set_log_level changes a level
    /// without a restart, which matters because the level a machine needs
    /// is only known once it has already misbehaved. Records cross
    /// rendered rather than as their name/value state, because rendering
    /// is where redaction happens: a local caller is served in full, a
    /// paired remote console redacted, and set_log_level is refused to a
    /// remote caller outright. describe_service carries the effective
    /// level so a console can show it without a second round trip.
    /// 1.15 also carries the recovery kit's status on describe_service
    /// (FR-KIT-005): never_saved or saved, with when it was confirmed. Two
    /// values rather than the three the requirement's wording implies —
    /// an installation kit carries no destinations, so the stated staleness
    /// trigger cannot fire, and its salt, parameters and sealing key are
    /// fixed for the installation's life, so nothing else can make it
    /// stale either (ADR-0013 as amended). Surfaced continuously rather
    /// than only during the ceremony, which is what "continuously" means.
    /// 1.16 gave the product a way to say who is acting (ADR-0045,
    /// FR-USR-001..006): login mints a session, resume_session presents an
    /// existing one on a new connection — which the web console needs,
    /// because it opens a fresh connection for every request it relays —
    /// logout revokes it, and list_users / create_user / delete_user /
    /// change_password manage the accounts. describe_service carries who is
    /// signed in and their role, and reports users_required when an
    /// installation has finished setup but has no accounts yet. Sessions are
    /// held in the service's memory alone, so a restart signs everyone out;
    /// there is no session file, which is the stale-credential failure
    /// ADR-0028 §5 rejected. A session token crosses on the two verbs that
    /// mint and present it and nowhere else, and no password or hash reaches
    /// any result or any log record.
    /// 1.17 added claim_replicas (ADR-0070), the verb a
    /// machine rebuilt from bare metal uses to get its data back. A
    /// destination serves a replica only to the identity its attribution
    /// ledger names, and that identity died with the state directory, so the
    /// passphrase proves the household instead. The command carries the
    /// Argon2id root sealed to the service's recipient key — derived on the
    /// client from the passphrase and the recovery kit's salt and parameters,
    /// because a rebuilt machine has the kit and no repository to read the
    /// salt from — and names a pairing rather than a destination, since
    /// configuration is one of the things a claim exists to recover. Null
    /// claims from every pairing. claimed_replicas answers per peer, an
    /// unreachable one reported beside the rest rather than aborting them.
    /// claim_replicas is withdrawn as of this merge and no service answers
    /// it: the property it served — the passphrase claims the replica and the
    /// device identity does not — is built instead under ADR-0053 Amendment 2,
    /// reached by the reclaim path. The number is not reused; a client that
    /// sends the verb is answered as it would be for any verb this service
    /// does not implement.
    /// 1.18 added consistency_method to snapshot_descriptor: 1 live, 2 VSS,
    /// 3 filesystem snapshot, 4 application-quiesced. The snapshot manifest
    /// has carried it since the format was written and nothing read it, while
    /// specification 06 §6 and architecture 06 §5 both said it was surfaced.
    /// Every snapshot this build takes reports 1, honestly; the value exists
    /// on the contract now so that the day a snapshot provider lands, what it
    /// records is already visible. Null from an older service, which is not
    /// the same fact as 1 — "captured live" and "would not say" are different
    /// answers to a person deciding whether to trust a restored database.
    /// 1.19 carries the backup pool's ordering (ADR-0047): backup sets and
    /// destinations gain an optional priority on their descriptors — higher
    /// runs or ships first among waiting work of the same initiation, and a
    /// person still outranks any priority. Null on an upsert preserves, so a
    /// pre-1.19 client edits nothing it cannot see. Alongside (no wire
    /// change): saving a new set queues its first backup at once, and a set
    /// gaining a destination queues that destination's seed.
    /// 1.20 carries retire_staging (ADR-0046): a migrated direct-ship set's
    /// staging archive is deleted only by this explicit verb, and only when
    /// deletion would lose nothing the live history needs (the refusal's
    /// condition as ADR-0046 Amendment 2 states it; no wire change).
    /// 1.21 puts the full-backup facts on the status matrix (ADR-0047 §§5–6):
    /// each destination row says when its baseline completed and whether the
    /// pair is still owed its seed, so a console can render "awaiting full
    /// backup" instead of a bare "behind". Additive with defaults — a
    /// pre-1.21 client simply does not see the fields.
    /// 1.22 puts the counted plan on the progress stream (FR-SVC-006's
    /// determinate half): a backup first counts what it will process, and
    /// every progress report then carries total_files and total_bytes — the
    /// denominator a client divides by for a percentage and a time estimate.
    /// Null until the count completes and from producers that never count
    /// (the single-stream path, verification sweeps, pre-1.22 services), so
    /// additive with defaults: a client seeing null falls back to the
    /// indeterminate meter it always had. The watch frame also gains the
    /// client's session token: a watch takes its own connection with its own
    /// authentication gate, and without the session every watch on an
    /// installation with accounts was anonymous — answered with an empty
    /// stream, so no progress ever reached a signed-in console. Additive the
    /// same way: a pre-1.22 service ignores the field, a pre-1.22 client
    /// keeps its anonymous watch.
    /// 1.23 adds restart_service (ADR-0049): an in-process recycle of the
    /// running service — Owner-only, local callers only, refused before
    /// setup and under --once. The acknowledgement is flushed before the
    /// teardown, and the restart signs every session out (the FR-USR-003
    /// contract, unchanged).
    /// 1.24 is the completed-run record and its drill-down (ADR-0050,
    /// FR-SVC-018), plus the carried behind-reason (ADR-0027 §4). The job
    /// row gains the run's terminal numbers — files_seen/done/reused/failed,
    /// bytes_seen/stored, total_files/total_bytes — all nullable with null
    /// defaults, so an old service's rows and a pre-1.24 journal's rows read
    /// as "not recorded", never as zeroes. list_jobs gains an optional limit
    /// (null keeps the ask-for-everything meaning; the journal outgrows a
    /// frame eventually). Two new read verbs serve the details on demand:
    /// job_changes (the run's snapshot against its predecessor — exact
    /// counts, bounded samples) and job_failures (the error manifest's
    /// paths and typed reasons). The live feed gains current_file — the one
    /// path being processed, to exactly the authenticated audience
    /// list_directory already shows every path to; null from older
    /// services. And the status matrix stops summarising the
    /// most common degradation away: destination rows gain a machine cause
    /// (reason) beside the prose, and the set row gains last_completed_at —
    /// the operand the behind-demotion compares against — both additive with
    /// null defaults.
    /// 1.25 surfaces the storage shape (ADR-0046): the set descriptor
    /// gains direct_ship — null preserves, the semantics every additive
    /// field on this surface shares, so a pre-1.25 client's upsert cannot
    /// silently convert a set between staging and direct-ship. An explicit
    /// value sets it: a direct-ship set must reference at least one
    /// local-path destination (the sink does not serve peers yet), the
    /// change is refused while the set has a live run, and a staging set
    /// flipped on migrates at its next open in the same process — no
    /// service restart — with staging retained as a read-only seed source
    /// until retire_staging.
    /// 1.26 puts a completion figure on each destination row: held bytes,
    /// owed bytes, and when they were counted. Counted by the sync pass,
    /// which lists both sides anyway, rather than by the status poll, which
    /// would have to list a whole replica to answer. Owed is by the
    /// destination's OWN retention policy, so a narrow override reads
    /// complete when it holds its own keep-set. Additive with defaults, and
    /// the timestamp is what separates "holds none of it" from "nobody has
    /// counted" — a client without it must not draw an empty gauge.
    /// 1.27 adds the restore drill's answer to each destination row: when a
    /// drill last brought a sampled file back out of that destination's own
    /// replica, how many files it restored, and why it could not when it
    /// could not (ADR-0054). Three states a client must keep apart — never
    /// drilled (drilled_at null), drilled and passed (a stamp, no failure),
    /// and drilled and failed (a stamp AND a failure) — because the first
    /// and the third both mean "this has not been shown to work" while only
    /// the third means something is wrong. The failure is separate from the
    /// sync state on purpose: a destination can hold every byte it was sent,
    /// prove possession of them, and still not restore. Additive with
    /// defaults.
    /// 1.28 adds `reclaim_grant` to the retention command (ADR-0055 §6): a
    /// collection run's authority to author deletions on a write-only set —
    /// the derived reclaim sub-root, sealed end-to-end to this service's
    /// recipient key and rendered as hex, the same permitted shape under
    /// NFR-SEC-009 as 1.x's restore grant. Null is correct for a dry run,
    /// which authors nothing (and was, until format 1 went, for a set whose
    /// service derived the key itself). A write-only set applying without one
    /// is refused by name rather than falling back to the key it publishes
    /// with. Additive:
    /// a pre-1.28 client's retention command still parses, and still reports.
    /// 1.29 adds `drill_limit` to each destination row (ADR-0054 Amendment
    /// 2): what a passing drill could not prove. A write-only set's replica
    /// seals its content to a key the service does not hold, so its drill
    /// proves the road back as far as the sealed content — the replica
    /// opens, its index and catalogue rebuild, every sampled file's manifest
    /// and segment records are found — and states that limit instead of
    /// reporting the passphrase's absence as damage. A limit rides beside a
    /// null failure: it is a pass, and a client must not render it as a
    /// failure. Additive with a default: a pre-1.29 client reads such a row
    /// as a plain pass, which overstates by exactly the limit it cannot see.
    /// 1.30 puts the installation's public derivation parameters on
    /// describe_service — the Argon2id salt and parameters, and the sealing
    /// public key — so a client holding the passphrase can derive the
    /// restore grant a set-up installation's restore needs (ADR-0042 §5)
    /// without holding the archive: the paired console's ceremony, now
    /// possible from the CLI, locally and over the remote binding. Every
    /// value is public by construction (each archive's descriptor records the
    /// same three facts) and null until setup has run. Additive with
    /// defaults.
    /// 1.31 withdraws the recovery kit (ADR-0060): `confirm_recovery_kit`
    /// is gone, `describe_service` no longer carries `kit_status` or
    /// `kit_confirmed_at`, and `setup_state` is two-valued again —
    /// `setup_required` or `ready`. A minor with removals, admitted under
    /// the pre-release rule stated at the top of these remarks: the only
    /// clients are this repository's, a client reads a missing `kit_status`
    /// exactly as it read one from a pre-1.15 service, and a client that
    /// still knows `kit_required` treats it as an unfinished ceremony. A
    /// 2.0 would protect a client nobody has.
    /// 1.32 adds adoption of a destination's archives (ADR-0061):
    /// `discover_archives` lists what a declared destination holds by
    /// descriptor alone — repository id, format, creation facts, the public
    /// derivation parameters and sealing key, snapshot count and highest
    /// publication counter, which configured set already owns it, whether
    /// this installation wrote it — and `adopt_archive` takes one back under
    /// its original repository and set ids with the same sealed provisioning
    /// envelope `provision_write_only_set` carries, derived against the
    /// discovered archive's salt; the set is re-declared from the shape the
    /// archive records, overridable field by field. The set descriptor gains
    /// the archive's own public derivation parameters and sealing key, so a
    /// client derives a restore grant per set: an adopted set keeps the salt
    /// its archive was born under, which is not the installation's. Additive.
    /// 1.33 adds the operator's re-attribution (ADR-0053 §3):
    /// `list_replica_attributions` answers every replica stored here with
    /// its owner's fingerprint and label and whether a claim key is on
    /// record — never the key — and `reattribute_replica` points one at a
    /// different paired device, for the replica attributed before the claim
    /// key existed by a machine that died before publishing one. Owner-only
    /// and local callers only, like `restart_service`; refused by name for a
    /// replica its owner can claim with the passphrase. Additive.
    /// 1.34 adds the verification tiers to each destination row:
    /// `verified_sealed` and `verified_digest` say how many of the proved
    /// objects a record's AEAD tag proved and how many the signed
    /// whole-blob digest proved — the latter being the proof a write-only
    /// set's data plane has, its records being sealed to a key the service
    /// does not hold. Additive with zero defaults; a pre-1.34 client reads
    /// the row as before, with the coverage it always had.
    /// 1.35 adds `list_receipts` (ADR-0063, ADR-0064): every receipt filed
    /// under the state directory — deletion and replication, the ones this
    /// device signed as a destination and the ones it verified as a
    /// commander — answered as `receipts_listed` rows of facts newest
    /// first: kind, role, the service's verdict on the signature over the
    /// bytes on disk now, the signer's fingerprint, the set and destination
    /// the commander filed under, the repository, issue time and session
    /// prefix, and the kind's counts. No path and no signed or key bytes
    /// cross. Narrowed by kind, set, repository and count. Any signed-in
    /// role, any caller scope: it is an audit listing of what a peer already
    /// said under its own signature. Additive.
    /// <para>
    /// 1.36 adds `verified_chunk` to each destination row (ADR-0065): of the
    /// objects the last passed verification proved, how many were proved by
    /// asking the destination for one leaf of the blob's Merkle commitment
    /// and its authentication path, checked against the root the writer
    /// signed into the index. It is a <b>sampled</b> proof of the blob and
    /// is counted apart from `verified_digest`, which reads every byte, so
    /// that the cheaper tier cannot be rendered as the stronger one.
    /// Additive with a zero default; a pre-1.36 client reads the row as it
    /// did and a pre-1.36 service answers zero, which is true of it.
    /// </para>
    /// <para>
    /// 1.37 adds `total` to `receipts_listed`: how many receipts are on file
    /// for the kind and repository asked for, counted from names rather than
    /// from what was read, so `limit` can bound the reading and a client can
    /// still say what share of the pile it is showing. Peer receipts are now
    /// swept under a stated retention rule (NFR-OPS-008), and a count beside
    /// the rows is what makes a bound that is working visible. The count
    /// precedes the set filter, which can only be answered by reading a
    /// receipt, so a listing narrowed by set may return fewer rows than its
    /// limit while the total is larger than both. Additive with a zero
    /// default; a pre-1.37 client ignores it and a pre-1.37 service answers
    /// zero, which reads as "this service does not count", not as "nothing
    /// is on file".
    /// </para>
    /// <para>
    /// 1.38 adds `upgrade_set_format` (ADR-0066): one set's repository is
    /// moved to the latest format this build writes, by appending a signed
    /// format-upgrade record rather than by rewriting the descriptor — which
    /// no destination would ever accept, since each seeds a descriptor only
    /// if absent and commits an object it lacks while keeping the one it
    /// has. It answers `configuration_change`, so no result shape moves. It
    /// takes no version: the service upgrades to the one version it writes,
    /// so a client cannot ask for a format this build could not read back.
    /// Refused by name for a set already at that version and for a set with
    /// no archive yet, which is born at the latest format anyway. Note that
    /// `discover_archives` reads descriptors without a credential, so it
    /// cannot verify an upgrade record and goes on reporting the version
    /// each archive was **created** at.
    /// </para>
    /// <para>
    /// 1.39 puts the background window's state on `get_status` (ADR-0069):
    /// the configured text, whether background work may start right now, and
    /// when that next changes. The window is the first of NFR-PERF-013's four
    /// named limits to exist, and it can hold every backup on an installation
    /// for hours; before this a person could only find out by reading the
    /// service's log, which is not where "why did nothing run last night" gets
    /// asked. One nullable descriptor rather than three loose fields, so a
    /// client tests "is there a window" once. Null from a service with no
    /// window configured AND from one older than 1.39 — deliberately the same
    /// answer, because a client does nothing different in the two cases and an
    /// absent window has always meant always open. Reporting only: the window
    /// is edited in the configuration file, as `max_concurrent_backups` is,
    /// and a console control for it is owed rather than smuggled in behind a
    /// status field. The state is evaluated at the instant `observed_at` names,
    /// from the same parsed window the scheduler's pass uses, so a client
    /// cannot catch the two disagreeing across a boundary.
    /// </para>
    /// <para>
    /// 1.40 adds `retention` to `archive_adopted` (FR-DR-006): the set's own
    /// retention policy as the adopted set is now configured, taken from the
    /// archive's newest policy manifest, which records it since this version.
    /// Adoption re-declares a set that will delete by that policy, so the
    /// answer says what it is before anything runs under it. The same
    /// descriptor the set listing carries, null when the set defers retention.
    /// A destination's override is not in it and cannot be: it names the
    /// destination, and the repository carries no destination identity
    /// (FR-DEST-006). Additive with a null default. A pre-1.40 client ignores
    /// the field, and a pre-1.40 service never sends it, which a client reads
    /// as "the archive recorded none", as it could not have.
    /// </para>
    /// <para>
    /// 1.41 adds `acknowledge_replica_claim` and `claim_awaiting_acknowledgement`
    /// on each `replica_attributions` row (FR-DR-005). A claim that moves a
    /// replica stored here is held: the claimant reads it at once, and its
    /// retention instructions are refused, deleting nothing, until this
    /// machine's owner acknowledges the claim with the new command. The
    /// command is owner-only and local, like `reattribute_replica` beside it.
    /// The flag is additive with a false default. A pre-1.41 client ignores
    /// it, and a pre-1.41 service never sends it, which is true of a service
    /// that never held a claim.
    /// </para>
    /// <para>
    /// 1.42 adds `preview_adoption` and its answer, `adoption_preview`
    /// (FR-DR-009). A recovered configuration takes effect only as a person was
    /// shown it. The preview takes the same sealed envelope adoption takes,
    /// proves it the same way, and writes nothing. It answers with:
    /// - the shape the archive recorded, and each root's recorded path as a
    ///   hint flagged `resolves` or not on this machine;
    /// - the set's own retention, which the set would delete by;
    /// - a `confirmation`, a digest of all of it.
    ///
    /// `adopt_archive` gains `confirmation` and requires it. Without one it
    /// is refused before any envelope is opened. With one the archive no
    /// longer matches, because it gained a snapshot or a different recorded
    /// shape since the preview, it is refused as changed and leaves nothing
    /// behind.
    ///
    /// The refusal is the one part that is not additive. A pre-1.42 client
    /// that adopts in one call is refused, by name, rather than adopting a
    /// set nobody was shown: that one-call adoption is the behaviour FR-DR-009
    /// exists to end. The console and the CLI ship with the service and preview
    /// first.
    /// </para>
    /// <para>
    /// 1.43 adds `background_limits` to `status` (NFR-PERF-013, ADR-0074): the
    /// byte rates background work is held to, beside the window 1.39 reports.
    /// `read_limit` is the rate background captures read their sources at, and
    /// `transfer_limits` lists each limited destination with its rate, as the
    /// configured `text` and as `bytes_per_second`. Reporting only: both are
    /// edited in the configuration file, and a person's work is never held to
    /// either. Additive with a null default. A pre-1.43 service never sends it,
    /// which a client reads as "nothing limited" — what a 1.43 service with no
    /// limit configured says too.
    /// </para>
    /// <para>
    /// 1.44 lets the settings 1.39 and 1.43 report be set through the service
    /// (ADR-0037 Amendment 1), which ADR-0069 §8 and ADR-0074 §7 named as
    /// owed. `get_service_settings` answers `service_settings`: the background
    /// window, the background read limit and `max_concurrent_backups` as the
    /// configuration file states them, with `effective_max_concurrent_backups`
    /// — the width the running pool has, since the pool is sized when the
    /// service starts. `update_service_settings` changes them: null keeps a
    /// setting, an empty text or a zero width clears it, a value the parser
    /// refuses refuses the whole request, and the answer is a
    /// `configuration_change` saying when each change applies. The destination
    /// descriptor gains `transfer_limit` and `drill_interval_days`, both ways,
    /// under the same rule — null keeps, empty or zero clears. Additive: a
    /// pre-1.44 client's upsert carries neither, and keeps both.
    /// </para>
    /// <para>
    /// 1.45 adds `read_around` and `read_around_sample` to `restore`
    /// (FR-RST-007). A restore of a set's own archive that meets a copy it
    /// cannot use reads the record from the set's next copy, and the answer
    /// counts the files that came from another copy because a copy passed
    /// over was damaged or would not read, with up to twenty lines naming the
    /// copy each came from and what was wrong with those passed over. A file
    /// read from a destination only because staging no longer holds it is not
    /// counted. Additive with defaults: a pre-1.45 service sends neither,
    /// which a client reads as nothing read around, and that is what a
    /// pre-1.45 service did.
    /// </para>
    /// <para>
    /// 1.46 adds `deep_sweep` to each destination row of `status` (ADR-0035
    /// Amendment 3, FR-VER-003). It holds when a circuit of the deep sweep
    /// last closed (`circuit_closed_at`), the one fact that supports "every
    /// stored object was read back and matched its seal". Beside it are
    /// `read_this_circuit` and `last_read_at` for the circuit under way, and
    /// `stalls` and `stalled_on` for one stopped at a blob that will not read.
    /// `interval_days` is the cadence the scheduler keeps, null for a peer
    /// read in full only when a person asks. The object is null where no
    /// sweep exists — a kind nothing reads back in full, a destination no
    /// longer declared. Additive with a null default: a pre-1.46 service sends
    /// none, which a client reads as no sweep reported and draws nothing for,
    /// never as a sweep that has not run.
    /// </para>
    /// <para>
    /// 1.47 adds `observed_clock_skew_ms` to each snapshot descriptor of
    /// `list_snapshots` and `open_restore_source` (ADR-0077, NFR-TIME-002):
    /// how far the capturing machine's clock stood from a peer's when the
    /// snapshot was taken, as its manifest records it — the peer's clock minus
    /// the capturing one's, in milliseconds, so positive is a clock that was
    /// behind. Additive with a null default: a capture with no reading and a
    /// pre-1.47 service both send none, which a client reads as nothing to
    /// report, never as a clock in step.
    /// </para>
    /// <para>
    /// 1.48 adds `implausible_capture_time` to each snapshot descriptor of
    /// `list_snapshots` (ADR-0078, FR-GC-012). It says whether the snapshot's
    /// capture time is out of step with the order its writer published it in,
    /// by more than the configured clock skew margin, and which way: `behind`
    /// is dated before snapshots published ahead of it, and `ahead` is dated
    /// after snapshots published after it. Retention keeps such a snapshot and
    /// never expires it, and the retention report says so on its keep line.
    /// Additive with a null default: a capture that fits, a restore source
    /// (which does not judge) and a pre-1.48 service all send none, which a
    /// client reads as nothing to report.
    /// </para>
    /// <para>
    /// 1.49 adds `set_id` to `validate_set_draft` (ADR-0037 Amendment 2,
    /// FR-DEST-017): the set the draft edits, or the one it would create. With
    /// it, the answer names the placement refusal (ADR-0051) the save would
    /// meet, judged as the save judges it: every local destination of a set
    /// the configuration does not hold, and for one it does, the destinations
    /// the draft newly references, or all of them when its roots change.
    /// Additive with a null default: a pre-1.49 client names no set, and its
    /// draft is not judged for placement, because a standing binding the save
    /// would leave alone cannot be told from a new one.
    /// </para>
    /// <para>
    /// 1.50 adds `reclaim_grants` to `retention` (ADR-0055 Amendment 3,
    /// FR-GC-008): a reclaim grant per set, keyed by set id, because a set
    /// adopted from a destination keeps the salt it was born under and the
    /// installation's grant is not its authority. A set the map leaves out
    /// falls back to `reclaim_grant`; with neither, it is reported and not
    /// applied, and the report says why. A command with no map is refused for
    /// want of a grant exactly as before. Every grant is proved against the
    /// reclaim public key its archive's credential carries before the run
    /// authors anything, so a wrong one is refused even on an archive with no
    /// tombstone yet. Additive with a null default: a pre-1.50 client sends
    /// one grant or none, and is answered as before.
    /// </para>
    /// <para>
    /// 1.51 adds `delete_snapshots` (FR-GC-013, ADR-0080): a person deletes
    /// snapshots of one set from staging and every copy. A dry run says what
    /// would go and where it is held; an apply, under the set's reclaim grant,
    /// requests the deletion, converges every copy it can reach, and takes the
    /// snapshots and what only they held out of staging, answering
    /// `snapshots_deleted` with each snapshot's state. It refuses an id the set
    /// does not hold and a request that would leave the set no complete
    /// snapshot. Who asked is not on the wire: the connection's gate supplies
    /// it from the session. `list_snapshots` gains `deletion_pending`, the
    /// copies a requested snapshot still waits on. Additive: a pre-1.51 client
    /// never sends the command and reads the listing as before.
    /// </para>
    /// <para>
    /// 1.52 adds `export_diagnostics` (NFR-PRIV-003, ADR-0081): the service
    /// builds one diagnostic bundle — its log, versions, configuration,
    /// status, open notices and recent jobs, as a zip — and answers
    /// `diagnostic_bundle` with the bytes, a suggested file name, whether
    /// paths are in it, and how many log records it carries and left out.
    /// Paths are a per-bundle opt-in, `include_paths`, which a paired console
    /// may not set. `read_log` withholds from a paired caller an exception's
    /// message and every value no type declares safe, where it had passed
    /// them as written. Additive: a pre-1.52 client never sends the command,
    /// and a paired one reads the withheld text as `(withheld)`.
    /// </para>
    /// <para>
    /// 1.53 makes a restore say whether it fits and what it will not write
    /// back (FR-RST-003, FR-RST-004, ADR-0083). `plan_restore` takes the
    /// run's shape, `output_directory`, `target`, `existing` and `in_place`,
    /// and with a folder or the original location named, `restore_plan`
    /// answers `space`: each volume the run would write to, with the bytes it
    /// needs there, what is free, and whether it is only the engine's working
    /// directory. A volume short of room is also a conflict. `restore_plan`
    /// gains `write_bytes`, which is the logical bytes less a sparse file's
    /// holes, and its degradations now count each captured attribute the
    /// target will not get back. `run_restore` refuses a run that will not
    /// fit before writing anything, unless told `ignore_free_space`, and
    /// `restore` gains `not_applied`, a line an attribute. Additive: a
    /// pre-1.53 client names no folder and is planned as before. It never
    /// sends `ignore_free_space`, so its restore that will not fit is
    /// refused, as it should be.
    /// </para>
    /// <para>
    /// 1.54 makes a backup's percentage what it has backed up (FR-SVC-006,
    /// ADR-0088). `JobProgress` gains `bytes_backed_up`: the plan's bytes the
    /// store has acknowledged at every destination the run writes to, and
    /// those it already held, which a client divides by `total_bytes` in
    /// place of files read. A run backs up its whole plan before its snapshot
    /// is published, so a client shows 99% until the job settles. While the
    /// run finishes, `hints_total` and `hints_written` count the
    /// source-identity hints it writes after its last content byte. The job
    /// row gains `bytes_backed_up` too: how far a failed or cancelled run
    /// got. Additive: a pre-1.54 service sends none of them, and a client
    /// that sees null divides by files as before.
    /// </para>
    /// <para>
    /// 1.55 keeps two figures apart (FR-SVC-006, ADR-0088 Amendment 1). A
    /// job's progress is three equal stages over its counted plan's files:
    /// scanned, processed, and stored, which `JobProgress` and the job row
    /// now count as `files_backed_up`. How much of a backup a destination
    /// holds is a separate figure. Each status row gains `files_held` and
    /// `files_total`: of the set's newest backup's files, how many have all
    /// their content at that destination. `holds_newest` says whether the
    /// destination holds that backup whole, snapshot record included, and is
    /// the only thing that lets a client draw 100%. `in_run` says the set's
    /// live run writes to the destination, so that run's stored files are
    /// gaining there. `syncing` says a sync to it is under way, and the count
    /// is then that sync's own. Additive: a pre-1.55 service sends none of
    /// them. A client reads null `files_held` as not counted, never as none.
    /// </para>
    /// <para>
    /// 1.56 names a backup's files only to a caller who proved its set's
    /// passphrase for the action at hand (FR-WOR-007, ADR-0089). The proof is
    /// a restore source opened under a verified grant, and it serves only the
    /// session that opened it. `job_changes`, `job_failures` and
    /// `preview_set_changes` gain `source` to name one. `preview_set_changes`
    /// answers without one, counting deleted and no-longer-included files and
    /// leaving out their names, and `names_withheld` says so.
    ///
    /// The rest is not additive, as 1.42's refusal was not. `open_restore_source`
    /// without an `envelope` is refused. `list_directory`, `plan_restore`,
    /// `run_restore`, `job_changes` and `job_failures` without such a source
    /// are refused. So is a source another session unlocked, and one of
    /// another set. A pre-1.56 client that browsed, planned or read a run's
    /// files on its sign-in alone is refused, by name, rather than shown names
    /// nobody proved the passphrase for: that is the behaviour FR-WOR-007
    /// exists to end. The console and the CLI ship with the service and
    /// unlock first. The session a command came from is the connection's
    /// gate's to say, so it is never on the wire.
    /// </para>
    /// <para>
    /// 1.57 gives a destination row of a set with no snapshot yet its own
    /// reason (FR-DEST-004, ADR-0050 Amendment 2): `reason` may be
    /// `awaiting-first-backup`, on a row that reads `behind`. Before it, a row
    /// an earlier service wrote after copying the empty archive of a set whose
    /// first backup had not committed read `in-sync`. Additive: a pre-1.57
    /// client that does not know the value shows the row's `detail`, which
    /// says the same in words.
    /// </para>
    /// <para>
    /// 1.58 adds `run_drill` (FR-DRL-003, ADR-0054 Amendment 6): a person
    /// runs a destination's restore drill now, outside its cadence. It names
    /// its pair as `sync` does, `backup_set_name` and `destination_name`, and
    /// either left out means every one. The answer, `drill`, carries a line
    /// per pair and two counts, `failed` and `not_drilled`, so an exit code is
    /// never read from the prose. The drill is recorded on the pair's row and
    /// raises or clears its notice exactly as a scheduled one does. Additive:
    /// a pre-1.58 client never sends the command.
    /// </para>
    /// <para>
    /// 1.59 names a backup's files in a notice only behind the passphrase
    /// (FR-WOR-007, ADR-0089 Amendment 1). A notice about a drill or about
    /// damage counts what it found and leaves the names out; the drill's
    /// failure on a status row and in `drill` does too. `NoticeDescriptor`
    /// gains `set_id` and `names_withheld`, and `notice_names` answers the
    /// names, `names`, through a `source` of that set unlocked with its
    /// passphrase by the caller's session. Additive: a pre-1.59 client reads
    /// messages that name no files, and has no way to ask for the names.
    /// </para>
    /// <para>
    /// 1.60 serves the <c>s3</c> destination kind (FR-DEST-005, ADR-0091).
    /// `DestinationDescriptor` gains `bucket`, `region`, `prefix` and
    /// `addressing`, which address it, its `endpoint` is the store's base URL,
    /// and `access_key_stored` says whether the service holds its access key.
    /// `set_destination_credentials` hands the service that key: its
    /// `access_key_id` in clear, and the secret only as an `envelope` sealed
    /// to the service's recipient key, a verb added to those that carry one by
    /// decision (NFR-SEC-009). The service keeps it in its state directory and never
    /// answers it back. Additive: a pre-1.60 client sends none of the fields,
    /// and its upsert of another kind is read as before.
    /// </para>
    /// <para>
    /// 1.61 serves the <c>azure-blob</c> destination kind (FR-DEST-005,
    /// ADR-0093). `DestinationDescriptor` gains `account` and `container`,
    /// which address it with the `prefix` and `endpoint` it already had — an
    /// absent endpoint is the account's host at the public service — and
    /// `authorised_by` and `signature_expires`, which say which credential
    /// the service holds and when a shared access signature lapses;
    /// `access_key_stored` now answers for both object-store kinds.
    /// `set_destination_credentials` gains `kind`: `access-key`,
    /// which is what a request naming none means, `shared-key` for the
    /// account key, or `sas` for a shared access signature, each sealed under
    /// a purpose of its own; `access_key_id` is required for an access key
    /// and refused for the other two. Additive: a pre-1.61 client sends none
    /// of the fields, and its access key is stored as before.
    /// </para>
    /// <para>
    /// 1.62 serves deleted-file history (FR-GC-014, ADR-0094).
    /// `RetentionPolicyDescriptor` gains `keep_deleted_days`, on a set's
    /// retention and on a destination's override alike: how many days a file
    /// deleted from the sources stays restorable. Null keeps what stands,
    /// because a pre-1.62 client cannot see the field to send it back; zero
    /// clears it, and a descriptor holding only a zero is still the empty
    /// "no policy". Additive: a pre-1.62 client's edits leave the duration as
    /// they found it.
    /// </para>
    /// <para>
    /// 1.63 reports the sweep of a staging set's own staging archive
    /// (FR-VER-009, ADR-0095). `BackupSetStatusDescriptor` gains
    /// `staging_sweep`, a `DeepSweepDescriptor` read as a destination row's
    /// `deep_sweep` is: when its circuit last closed, how far the one under
    /// way has read, and whether it has stopped. A set with no staging
    /// archive reports none. Damage found there and not yet replaced is in
    /// the set's warnings, which already crossed. Additive: a pre-1.63 client
    /// ignores the field, and a pre-1.63 service's sets read as reporting no
    /// staging sweep.
    /// </para>
    /// <para>
    /// 1.64 says what a restore will read (FR-RST-003, ADR-0083 Amendment
    /// 2). `RestorePlanResult` gains `read_bytes`: the bytes the run will
    /// read from where it restores from, each record it needs once as stored
    /// and each blob's envelope once, beside `write_bytes`. Additive: a
    /// pre-1.64 client ignores the field, and a pre-1.64 service's plan
    /// reads as not saying, never as nothing to read.
    /// </para>
    /// <para>
    /// 1.65 names what is held only in an archival tier (FR-RST-003,
    /// ADR-0103). `RestorePlanResult` gains `archived_objects`: the paths
    /// whose manifest or content every copy that holds it holds only in a
    /// tier that serves nothing until it is rehydrated, apart from
    /// `missing_objects`. Additive: a pre-1.65 client ignores the field, and
    /// a pre-1.65 service's plan names none.
    /// </para>
    /// <para>
    /// 1.66 says what a closed circuit did not read (FR-VER-003, ADR-0106).
    /// `DeepSweepDescriptor` gains `circuit_archived`: how many blobs the
    /// circuit that last closed passed over because the store holds them
    /// only in an archival tier. Only a circuit that passed over none says
    /// every stored object was read back. Additive: a pre-1.66 client ignores
    /// the field, and a pre-1.66 service's circuit reads as passing over none.
    /// </para>
    /// <para>
    /// 1.67 resumes a restore cut short (FR-RST-008, ADR-0109).
    /// `RunRestoreCommand` gains `resume`: the run it continues, named as the
    /// folder that run landed in under the quarantine is named. A file already
    /// holding the snapshot's content is left as it stands. `RestoreResult`
    /// gains `found_in_place`, how many were. Additive: a pre-1.67 client
    /// sends no run and its restore resumes nothing, and a pre-1.67 service's
    /// result reads as finding none.
    /// </para>
    /// <para>
    /// 1.68 names the run a resume continues (FR-RST-008, ADR-0110).
    /// `RestoreResult` gains `run`: the name a resume of it gives as
    /// `resume`, the run's own or, for a resumed quarantined run, the run it
    /// continued. Additive: a pre-1.68 client ignores the field, and a
    /// pre-1.68 service's result names none and offers no resume.
    /// </para>
    /// <para>
    /// 1.69 says what a cloud destination's store was asked (FR-DEST-019,
    /// ADR-0111). `DestinationStatusDescriptor` gains `requests`: the
    /// requests sent to the store over the thirty days ending today, by
    /// operation, with the bytes they carried both ways and, where counting
    /// began inside the window, when. Null for a destination no store bills
    /// by the request. Additive: a pre-1.69 client ignores the field, and a
    /// pre-1.69 service's row reads as nothing counted, never as nothing asked.
    /// </para>
    /// <para>
    /// 1.70 says when a store holds a replica's metadata only in an archival
    /// tier (FR-DEST-020, ADR-0112). `DestinationStatusDescriptor` gains
    /// `archived_metadata`, the replica's object a reader found so, keyed
    /// under its root, and `archived_metadata_since`. Nothing restores from
    /// such a replica until the object is rehydrated. Additive: a pre-1.70
    /// client ignores the fields, and a pre-1.70 service's row names none.
    /// </para>
    /// <para>
    /// 1.71 names a restore run left unfinished, and resumes it by its name
    /// alone (FR-RST-008, ADR-0115). `list_restore_runs` answers
    /// `restore_runs`: each run the service began and has not seen finish,
    /// with its snapshot, set, destination and when it began, never the
    /// paths it was asked for. `resume_restore` takes a run's name, a source
    /// and `ignore_free_space`, and runs the run again as it was asked, as a
    /// resume, answering `restore`. `forget_restore_run` lets a run go.
    /// Additive: a pre-1.71 client never asks, and a pre-1.71 service names
    /// no run, so its runs are resumed by their folders' names as before.
    /// </para>
    /// <para>
    /// 1.72 plans a resume (FR-RST-008, ADR-0120). `plan_restore` gains
    /// `resume`, the run the planned run continues: the plan is measured where
    /// that run landed, as the resume will meet it. `plan_resume_restore`
    /// takes a run's name and a source and plans the run as it was asked, as
    /// a resume, answering `restore_plan`, which gains `landed`: how many
    /// files the run already landed at their length. Nothing is restored.
    /// Additive: a pre-1.72 client never asks, and a pre-1.72 service plans a
    /// resume as a run afresh and names nothing landed.
    /// </para>
    /// <para>
    /// 1.73 lists the restore receipts the service keeps (FR-RST-004,
    /// ADR-0125). `list_restore_receipts` takes `limit` and answers
    /// `restore_receipts`: the newest under the limit, each with its `run`,
    /// `outcome`, `ended_at`, `snapshot_id`, `written_to`, the counts of its
    /// files `restored`, `found_in_place`, `skipped`, `failed` and
    /// `degraded`, and `problem` where it does not read, never the paths it
    /// restored; and `total`, how many are kept. Additive: a pre-1.73 client
    /// never asks, and a pre-1.73 service refuses the verb, which a console
    /// reads as none listed.
    /// </para>
    /// <para>
    /// 1.74 names the set a restore receipt's run restored (FR-RST-004,
    /// ADR-0126). `RestoreReceiptDescriptor` gains `set`, null where the
    /// receipt names none: one kept before receipt schema 9, or by a run that
    /// knew no set. Additive: a pre-1.74 client ignores the field, and a
    /// pre-1.74 service's row names no set.
    /// </para>
    /// <para>
    /// 1.75 shows what a restore did not restore, through the passphrase
    /// (FR-RST-004, FR-WOR-007, ADR-0127). `RestoreReceiptDescriptor` gains
    /// `set_id`, the identity of the set the receipt records.
    /// `get_restore_receipt` takes `run`, `source` and `limit`, and answers
    /// `restore_receipt`: the `receipt`, the `items` its run failed, skipped
    /// or degraded, each with `path`, `outcome` and `detail`, and `unlisted`,
    /// how many more there are. It is answered only through a source of the
    /// receipt's set, unlocked by the session that asks, and refused for a
    /// receipt that records no set. Additive: a pre-1.75 client never asks,
    /// and a pre-1.75 service refuses the verb.
    /// </para>
    /// <para>
    /// 1.76 says which files a resume took up from the parts its run had
    /// assembled (FR-RST-008, ADR-0130). `RestoreResult` gains
    /// `resumed_within`, how many of the files it restored it wrote from a
    /// part, reading again only what the part lacked. Additive: a pre-1.76
    /// client ignores the field, and a pre-1.76 service's result says none.
    /// </para>
    /// <para>
    /// 1.77 says what each run left unfinished holds of the files it was cut
    /// short in (FR-RST-008, ADR-0133). `RestoreRunDescriptor` gains `held`,
    /// the bytes the parts it kept hold under the service's state directory,
    /// which a resume takes up and letting the run go removes. Additive: a
    /// pre-1.77 client ignores the field, and a pre-1.77 service's runs say
    /// none.
    /// </para>
    /// <para>
    /// 1.78 says, of each receipt the service keeps, how many of its run's
    /// files were resumed within (FR-RST-004, ADR-0134).
    /// `RestoreReceiptDescriptor` gains `resumed_within`, counted from the
    /// receipt's items as found in place is. Additive: a pre-1.78 client
    /// ignores the field, and a pre-1.78 service's receipts say none.
    /// </para>
    /// <para>
    /// 1.79 lets a receipt the service keeps go (FR-RST-004, ADR-0140).
    /// `forget_restore_receipt` names the run alone, and the service removes
    /// that run's receipt and no other, answering `acknowledged`; a run it
    /// keeps no receipt of is not found, and what is not a run's name is
    /// refused. Additive: a pre-1.79 service refuses the command as unknown.
    /// </para>
    /// <para>
    /// 1.80 refuses a run that a folder would open a file wider in, unless it
    /// is acknowledged (FR-RST-003, ADR-0178 Amendment 1). `run_restore` and
    /// `resume_restore` take `acknowledge_wider_access`; without it, a run
    /// whose file's descriptor will not be written, and whose folder gives
    /// some account access the file's own did not, is refused before anything
    /// is written, naming the files, the folders and the accounts that gain.
    /// `restore_plan` says how many such files there are in `opened_wider`.
    /// Additive on the wire, and a client that never sends the field is
    /// refused, never passed: a pre-1.80 service ignores the field and runs.
    /// </para>
    /// <para>
    /// 1.81 judges a folder the run would make as it judges a file
    /// (FR-RST-003, ADR-0178 Amendment 4). `restore_plan` says how many such
    /// folders there are in `opened_wider_folders`, apart from the files, and
    /// a run with any is refused unless it acknowledges wider access, as one
    /// with such files is. Additive: a pre-1.81 service judges no folder.
    /// </para>
    /// <para>
    /// 1.82 makes a set's full walk a setting of the set (FR-SNP-012,
    /// ADR-0189). `backup_set` gains `full_walk`, when the set is walked in
    /// full whatever the change journal says, in the grammar its schedule
    /// uses; an upsert that sends none keeps what the set has, empty clears it
    /// back to daily, and one that does not read is refused. A set's status
    /// gains `last_full_walk_at`. Additive: a pre-1.82 service walks every
    /// set in full daily and says nothing of when it last did.
    /// </para>
    /// <para>
    /// 1.83 says how many changed files a set's next backup will take
    /// (FR-SNP-013, ADR-0192). A set's status gains `pending_changes`:
    /// `files`, counted over the folders the change journal named since the
    /// set's last backup, or `walks_in_full_because` where the next backup will
    /// walk every folder, and `counted_at`. Additive: a pre-1.83 service counts
    /// nothing, and a set whose backups ask no journal has none.
    /// </para>
    /// <para>
    /// 1.84 says which online-only files a set's last backup could not fetch
    /// from their provider (FR-SNP-014, ADR-0193). A set's status gains
    /// `not_fetched`: how many `files`, how many `kept_earlier` the version
    /// backed up before, `since` the first of the backups that have each
    /// missed some, and the `path` and `reason` of the fetch that failed.
    /// Additive: a pre-1.84 service says nothing, as a service does of a set
    /// whose last backup fetched every one.
    /// </para>
    /// <para>
    /// 1.85 has a restore's plan name the files it restores as a version
    /// backed up before, standing in for one their backup could not fetch
    /// (FR-RST-003, ADR-0194). `restore_plan` gains `earlier_versions`, each
    /// with its `path` and the backup's `detail`. They restore, and nothing
    /// is refused for them. Additive: a pre-1.85 service names none.
    /// </para>
    /// <para>
    /// 1.86 says how much a set's next backup must fetch (FR-SNP-013,
    /// ADR-0192 Amendment 2). A set's `pending_changes` gains
    /// `files_to_fetch`, how many of the changed files are online-only ones
    /// whose content that backup must fetch from their provider, and
    /// `bytes_to_fetch`, their bytes. Both null where nothing is counted.
    /// Additive: a pre-1.86 service says nothing of them.
    /// </para>
    /// <para>
    /// 1.87 has a restore's run say how many files it restored as a version
    /// backed up before, as its plan said it would (FR-RST-004, ADR-0194
    /// Amendment 1). `restore` gains `earlier_versions`, the count, and
    /// `earlier_versions_sample`, at most twenty `path — detail` lines; the
    /// receipt names each. Additive: a pre-1.87 service says none.
    /// </para>
    /// <para>
    /// 1.88 has the listing of kept receipts count each run's files restored
    /// as a version backed up before (FR-RST-004, ADR-0194 Amendment 2). A
    /// `restore_receipts` entry gains `earlier_versions`. Additive: a pre-1.88
    /// service says none.
    /// </para>
    /// <para>
    /// 1.89 lets a set leave its online-only files to their cloud provider
    /// (FR-SNP-015, ADR-0195). `backup_set` gains `leave_online_only`; an
    /// upsert that sends none keeps what the set has, and a listing says true
    /// or false. A set's status gains `leaves_online_only`, true where the set
    /// leaves them. Additive: a pre-1.89 service fetches them, and its status
    /// says nothing of it.
    /// </para>
    /// <para>
    /// 1.90 has a set's status count the folders its last backup could not
    /// list, as well as the files it could not fetch (FR-SNP-014, ADR-0193
    /// Amendment 3). `not_fetched` gains `folders`, how many folders its
    /// provider holds the backup could not list; `folders_kept_earlier`, how
    /// many of them keep what was backed up before; and `listing`, true where
    /// the failure it names is a folder's listing rather than a file's fetch.
    /// A record of files alone carries none of them. Additive: a pre-1.90
    /// service names files alone.
    /// </para>
    /// <para>
    /// 1.91 has a destination's status row say where its proof of new
    /// backups stands (FR-VER-003, ADR-0199 Amendment 2). The row gains
    /// `new_backup_proof`: `proven_snapshot_id` and `proven_captured_at`, the
    /// backup it was last proven through; `proving_snapshot_id` and
    /// `proving_captured_at`, the backup whose proof is under way; and
    /// `blobs_proven` and `blobs_left`, how far that proof has got in the
    /// backup's blobs. Null where there is neither. Additive: a pre-1.91
    /// service says nothing of it.
    /// </para>
    /// <para>
    /// 1.92 has a failed proof of a new backup name the blob that failed it
    /// (FR-VER-005, ADR-0199 Amendment 4). `new_backup_proof` gains
    /// `failed_blob`, the store key of the blob of the backup under proof
    /// that did not prove at the last pass that asked about it. Additive: a
    /// pre-1.92 service names none, and its proof reads as under way.
    /// </para>
    /// <para>
    /// 1.93 has a restore's plan read through a destination say when the
    /// backup it restores is not proven there (FR-RST-003, ADR-0199
    /// Amendment 6). `RestorePlanResult` gains `not_proven_at`: the
    /// destination's name, and `proof`, where its proof of new backups stands,
    /// as its status row's `new_backup_proof` says it. Null for a plan read
    /// from the set's own archive, and for a backup proven there or taken
    /// before it. Additive: a pre-1.93 service says nothing, and a client
    /// warns of nothing.
    /// </para>
    /// <para>
    /// 1.94 makes the most of a new backup's blobs one pass proves at a
    /// destination a setting of that destination (FR-VER-002, ADR-0199
    /// Amendment 13). `DestinationDescriptor` gains `new_backup_proof_share`,
    /// null where the declaration states none and the service's default
    /// applies. On an upsert, null preserves what the declaration has and
    /// zero removes it. Additive: a pre-1.94 client's save keeps the share
    /// the file states, and a pre-1.94 service's listing reads as none
    /// stated.
    /// </para>
    /// <para>
    /// 1.95 has a proof under way say at least how many more passes it needs
    /// (FR-VER-003, ADR-0199 Amendment 14). `new_backup_proof` gains
    /// `passes_left`: the blobs left over the destination's share a pass,
    /// rounded up. Null with `blobs_left`. Additive: a pre-1.95 service
    /// counts none, and a client says nothing of them.
    /// </para>
    /// <para>
    /// 1.96 makes how many keys a pass's rotating sample asks about at a
    /// destination a setting of that destination (FR-VER-002, ADR-0035
    /// Amendment 4). `DestinationDescriptor` gains `rotation_sample`, null
    /// where the declaration states none and the service's default applies.
    /// On an upsert, null preserves what the declaration has and zero removes
    /// it. Additive: a pre-1.96 client's save keeps the sample the file
    /// states, and a pre-1.96 service's listing reads as none stated.
    /// </para>
    /// <para>
    /// 1.97 reports the CPU limit background work is held to (NFR-PERF-013,
    /// ADR-0200). `background_limits` gains `cpu_limit`: the configured `text`
    /// and the `percent` of the machine's processors together it is. A CPU
    /// limit alone is a limit in force, so `background_limits` is sent with
    /// no byte limit beside it. Reporting only: the limit is edited in the
    /// configuration file. Additive with a null default: a pre-1.97 service
    /// never sends it, which a client reads as no CPU limit.
    /// </para>
    /// <para>
    /// 1.98 sets the CPU limit through the service with the other settings
    /// (FR-SVC-021, ADR-0200 Amendment 1). `update_service_settings` and
    /// `service_settings` gain `background_cpu_limit`: on the update, null
    /// keeps what the configuration file says and an empty text clears it; on
    /// the answer, the limit as the file states it, or null for none.
    /// Additive: a pre-1.98 client's update keeps the limit, and a pre-1.98
    /// service's answer reads as none stated.
    /// </para>
    /// <para>
    /// 1.99 says when a set's next full walk falls due (FR-SNP-012, ADR-0189
    /// Amendment 2). A set's status gains `next_full_walk_at`: a day after
    /// `last_full_walk_at`, or when the set's full walk says, and the time the
    /// status was taken once it is due or where it cannot be told. Null where
    /// `last_full_walk_at` is. Additive: a pre-1.99 service says nothing of
    /// when the next falls due.
    /// </para>
    /// <para>
    /// 1.100 checks a set's full walk in a draft (FR-SNP-012, ADR-0189
    /// Amendment 4). `validate_set_draft` gains `full_walk`: named, a full
    /// walk that does not read is a defect worded as the save refuses it.
    /// Additive: a pre-1.100 client's draft asks nothing of the full walk,
    /// and a pre-1.100 service ignores it, so the save still refuses.
    /// </para>
    /// <para>
    /// 1.101 sets the write-behind room through the service with the other
    /// settings (FR-SVC-021, FR-DEST-021, ADR-0196 Amendment 10).
    /// `update_service_settings` and `service_settings` gain
    /// `write_behind_room`: on the update, null keeps what the configuration
    /// file says and an empty text clears it back to 1 GiB; on the answer, the
    /// room as the file states it, or null for none. Additive: a pre-1.101
    /// client's update keeps the room, and a pre-1.101 service's answer reads as
    /// none stated.
    /// </para>
    /// <para>
    /// 1.102 names the copies a restore's plan reads from (FR-RST-003,
    /// ADR-0075 Amendment 1). `restore_plan` gains `blobs`, how many blobs
    /// the run opens, and `read_from`, each other copy the run reads from in
    /// the order it asks them with how many of those blobs it serves.
    /// Additive: a pre-1.102 service's plan says nothing of either.
    /// </para>
    /// <para>
    /// 1.103 says how much of a restore's plan's read each other copy serves
    /// (FR-RST-003, ADR-0075 Amendment 3). Each `read_from` entry gains
    /// `read_bytes`, the bytes of the plan's `read_bytes` read from the
    /// blobs that copy serves. Additive: a pre-1.103 service's copy says
    /// nothing of its bytes.
    /// </para>
    /// <para>
    /// 1.104 says what a restore's run read from each other copy (FR-RST-004,
    /// ADR-0075 Amendment 4). `restore` gains `read_from`, each other copy the
    /// run read from with the blobs it served a record from and every byte its
    /// store gave the run. Additive: a pre-1.104 service's run says nothing of
    /// them.
    /// </para>
    /// <para>
    /// 1.105 says how many bytes a restore's run read in all (FR-RST-004,
    /// ADR-0075 Amendment 5). `restore` gains `read_bytes`, every byte the
    /// run's stores gave it: the store it restores from and each other copy,
    /// manifests and footers among them. Additive: a pre-1.105 service's run
    /// says nothing of it.
    /// </para>
    /// <para>
    /// 1.106 lists what each kept restore read (FR-RST-004, ADR-0075 Amendment
    /// 7). `RestoreReceiptDescriptor` gains `read_bytes`, as the run's receipt
    /// keeps it, null where it kept none. Additive: a pre-1.106 service's
    /// listing says nothing of it.
    /// </para>
    /// <para>
    /// 1.107 lists which other copies each kept restore read from (FR-RST-004,
    /// ADR-0075 Amendment 9). `RestoreReceiptDescriptor` gains `read_from`, as
    /// the run's receipt keeps it in `copies_read`: each copy's `name`, `blobs`
    /// and `read_bytes`, null where it read from none. Additive: a pre-1.107
    /// service's listing names no copy.
    /// </para>
    /// <para>
    /// 1.108 says what each pair's last drill read (FR-DRL-002, ADR-0054
    /// Amendment 8). `DestinationStatusDescriptor` gains `drill_read_bytes`,
    /// as the pair's row keeps it, null where that drill failed or counted
    /// nothing. Additive: a pre-1.108 service's status says nothing of it.
    /// </para>
    /// <para>
    /// 1.109 adds the job state `Skipped` (15), a scheduled run that could
    /// reach none of its set's destinations and was skipped over (FR-DEST-015,
    /// ADR-0233 §3). The job's detail names each destination and why. A run a
    /// person asks for is never skipped, so a pre-1.109 client awaiting the job
    /// it started never meets the value.
    /// </para>
    /// <para>
    /// 1.110 makes how long a destination may go unanswered before it is
    /// warned of a setting a client can see and change (FR-DEST-022, ADR-0233
    /// Amendment 7). `DestinationDescriptor` gains `offline_warning_days`,
    /// null where the declaration states none and the service's default of
    /// seven days applies. On an upsert, null preserves what the declaration
    /// has, zero removes it and a value below zero is refused. Additive: a
    /// pre-1.110 client's save keeps the time the file states, and a
    /// pre-1.110 service's listing reads as none stated.
    /// </para>
    /// <para>
    /// 1.111 withdraws the sweep of a set's own staging archive (FR-VER-009
    /// withdrawn, ADR-0233 Amendment 14). `BackupSetStatusDescriptor` no
    /// longer carries `staging_sweep`, and a set's status no longer reads
    /// degraded for damage found there. A minor with a removal, admitted
    /// under the pre-release rule as 1.31 was: no set has stayed staging
    /// since 1.110's service, so its sweep had nothing to report, and a
    /// client reading a pre-1.111 service skips the member as it skips any
    /// it does not know.
    /// </para>
    /// <para>
    /// 1.112 lets a person ask for a full walk without a full backup
    /// (FR-SNP-012, ADR-0189 Amendment 6). `run_backup` gains `walk_in_full`:
    /// the backup walks every folder, told nothing of what changed, and still
    /// reuses each file unchanged by its metadata, as a set's full walk does.
    /// `full` keeps its meaning, every file read again, and walks every folder
    /// too. Additive: a pre-1.112 client sends nothing, which reads as false
    /// and lets the change journal say, and a pre-1.112 service ignores it and
    /// runs an ordinary backup.
    /// </para>
    /// <para>
    /// 1.113 lets a client see and change a set's setting to capture through
    /// a volume snapshot (FR-SNP-018, ADR-0072 Amendment 7). `backup_set`
    /// gains `capture_through_volume_snapshot`: an upsert that sends none
    /// keeps what the set has, and a new set that sends none does not ask;
    /// true or false sets it, and a listing says true or false. A set's status
    /// gains `captures_through_volume_snapshot`, true where the set asks, and
    /// `read_live_because`, the reasons its last backup read a root live, each
    /// once, null where it gave none. Additive: a pre-1.113 client's save keeps
    /// the setting, a pre-1.113 service ignores the field and keeps what its
    /// file says, and its status says nothing of either.
    /// </para>
    /// <para>
    /// 1.114 reports, before a set is saved, what each of a draft's roots
    /// would be read through (FR-SNP-018, ADR-0072 Amendment 8).
    /// `validate_set_draft` gains `capture_through_volume_snapshot`: true asks
    /// the snapshot helper whether it takes what each root's volume offers,
    /// and false or none asks it nothing. Its answer gains `root_volumes`,
    /// one for each root the draft names, in its order, whether or not the
    /// draft asks: the `root` as declared, its volume's `mount_point` and
    /// `file_system`, the kind of volume snapshot it `offers` (vss, apfs,
    /// btrfs, zfs or lvm, null for none), `through_volume_snapshot`, true or
    /// false where the draft asks and null where it does not, and
    /// `live_because`, why it would be read live, in the words a backup would
    /// give. Additive: a pre-1.114 client asks nothing of the helper and is
    /// sent a field it skips, and a pre-1.114 service ignores the question and
    /// reports nothing.
    /// </para>
    /// <para>
    /// 1.115 marks a refusal that came for want of a session (FR-USR-001,
    /// ADR-0045 2026-12 amendment). An `error` gains `session_refusal`:
    /// NotSignedIn (0) where the command needed a session and came with none,
    /// NotCurrent (1) where the session presented has lapsed, ended or was
    /// never issued, and null on every other refusal, so a client asks the
    /// person to sign in by the mark and not by the refusal's words, which
    /// may be in any language. Additive: a pre-1.115 client skips the
    /// field and reads the words as before, and a pre-1.115 service sends
    /// none, so a client reads its words.
    /// </para>
    /// <para>
    /// 1.116 marks a drill whose stated limit is the sealed content (FR-DRL-002,
    /// ADR-0054 Amendment 13). A destination's status row gains
    /// `drill_content_sealed`: true where the sealed content is among what the
    /// last drill could not prove, false where its limit is of another kind,
    /// and null where it stated none. A client tells a write-only set's drill
    /// from any other limit by it, and not by the limit's words, which may be
    /// in any language. Additive: a pre-1.116 client skips the field and reads
    /// how the limit opens, and a pre-1.116 service sends none, so a client
    /// reads that.
    /// </para>
    /// <para>
    /// 1.117 names the language a request is answered in (NFR-UX-002,
    /// ADR-0238). A `request` frame gains `language`: the caller's UI
    /// culture, by name, and null where the caller reads the invariant
    /// culture. The service says the words of its answer, a refusal's message
    /// and a result's lines, in that culture where it is one the machine
    /// knows or the pseudo-localised culture, and in its own otherwise.
    /// Additive: a pre-1.117 service skips the field and answers in its own
    /// culture, and a pre-1.117 client sends none, so it is answered as before.
    /// </para>
    /// <para>
    /// 1.118 names the language a notice was said in (NFR-UX-002, ADR-0238
    /// Amendment 2). A notice gains `language`: the language of its message's
    /// words, by name, as the service kept it when it raised the notice, and
    /// null for a notice kept before it said one. A client marks the message
    /// with it. Additive: a pre-1.118 client skips the field, and a pre-1.118
    /// service sends none, so a client knows no language for its notices.
    /// </para>
    /// <para>
    /// 1.119 names the language a job's detail was said in (NFR-UX-002,
    /// ADR-0238 Amendment 3). A job gains `detail_language`: the language of
    /// its detail's words, by name, as the service kept it when it said the
    /// detail, and null for a job with no detail or one kept before it said
    /// one. A client marks the detail with it. Additive: a pre-1.119 client
    /// skips the field, and a pre-1.119 service sends none, so a client knows
    /// no language for a job's detail.
    /// </para>
    /// <para>
    /// 1.120 names the language a restore receipt's files were said in
    /// (NFR-UX-002, ADR-0238 Amendment 4). A kept restore receipt gains
    /// `language`: the language of the words its run said why each file was
    /// not restored in, by name, as the receipt keeps it from schema 14, and
    /// null for one kept before. A client marks each file's reason with it.
    /// Additive: a pre-1.120 client skips the field, and a pre-1.120 service
    /// sends none, so a client knows no language for a receipt's reasons.
    /// </para>
    /// <para>
    /// 1.121 says what a backup said of a file restored as an earlier version
    /// apart from what the restore says around it (NFR-UX-002, ADR-0238
    /// Amendment 5). An earlier version in a plan gains `said`, the backup's
    /// words as its snapshot keeps them, in no language the snapshot names,
    /// and `folder`, the folder kept from before whose words they are, null
    /// where they are the file's own. A restore's result gains
    /// `earlier_versions_listed`: the files its sample names, each so. A
    /// client marks the backup's words as of a language not known, and the
    /// restore's as its own. Additive: a pre-1.121 client skips the fields,
    /// and a pre-1.121 service sends none, so a client knows no part of an
    /// earlier version's detail from another.
    /// </para>
    /// <para>
    /// 1.122 says a log record's words apart from what fills them (NFR-UX-002,
    /// ADR-0238 Amendment 6). A record read from the log gains `parts`: its
    /// message as its template's words and what fills each of its holes, each
    /// rendered as the message is, with the `language` it is said in. The
    /// template's words are the log's own and name English; what fills a hole
    /// names none. Joined, the parts are the message without its exception,
    /// which the record carries apart. Additive: a pre-1.122 client skips the
    /// field, and a pre-1.122 service sends none, so a client knows no word of
    /// a record's message from a value.
    /// </para>
    /// <para>
    /// 1.123 says the language of what a destination's row shows of its last
    /// sync and its last drill (NFR-UX-002, ADR-0238 Amendment 7). A row of a
    /// set's status gains `detail_language`, the language its `detail` is
    /// said in: the one its ledger kept beside its own words, or the
    /// request's where the service says why as the status is read. It gains
    /// `drill_language` too, the language its last drill said its failure or
    /// its limit in. Additive: a pre-1.123 client skips the fields, and a
    /// pre-1.123 service sends none, so a client marks those words as of a
    /// language not known.
    /// </para>
    /// <para>
    /// 1.124 says a set's warnings in their parts (NFR-UX-002, ADR-0238
    /// Amendment 8). A set's status gains `warning_parts`: each warning, in
    /// the order of `warnings`, as its pieces, each a `text` with the
    /// `language` it is said in. A warning is said in the request's language,
    /// and one that quotes a destination's detail quotes it in the language
    /// the detail was said in. Joined, each warning's parts are the warning.
    /// Additive: a pre-1.124 client skips the field, and a pre-1.124 service
    /// sends none, so a client marks each warning whole as of a language not
    /// known.
    /// </para>
    /// <para>
    /// 1.125 says the lines of a sync's, a retention pass's and a deletion's
    /// answer in their parts (NFR-UX-002, ADR-0238 Amendment 9). Each of the
    /// three results gains `line_parts`: each line, in the order of `lines`,
    /// as its pieces, each a `text` with the `language` it is said in. A line
    /// is said in the request's language, and one that quotes why a
    /// destination did not sync or converge quotes it in the language its
    /// ledger kept it with. Joined, each line's parts are the line. Additive:
    /// a pre-1.125 client skips the field, and a pre-1.125 service sends none,
    /// so a client marks each line whole as of a language not known.
    /// </para>
    /// </remarks>
    public static ContractVersion Current { get; } = new(1, 125);

    /// <summary>Whether a peer at <paramref name="other"/> can be spoken to.</summary>
    /// <param name="other">The peer's version.</param>
    /// <returns><see langword="true"/> when the major versions match.</returns>
    public bool IsCompatibleWith(ContractVersion other) => Major == other.Major;

    /// <summary>Renders as <c>major.minor</c>.</summary>
    /// <returns>The rendered version.</returns>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");

    /// <summary>Parses a <c>major.minor</c> rendering.</summary>
    /// <param name="text">The text to parse.</param>
    /// <param name="version">The parsed version.</param>
    /// <returns><see langword="true"/> when <paramref name="text"/> was well formed.</returns>
    public static bool TryParse(string? text, out ContractVersion version)
    {
        version = default;
        if (text is null)
        {
            return false;
        }

        var separator = text.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0)
        {
            return false;
        }

        if (!int.TryParse(text[..separator], CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(text[(separator + 1)..], CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        version = new ContractVersion(major, minor);
        return true;
    }

    /// <summary>
    /// The refusal message for an incompatible peer — it names both versions,
    /// because "cannot connect" is what makes this failure infamous.
    /// </summary>
    /// <param name="clientVersion">The client's version.</param>
    /// <param name="serviceVersion">The service's version.</param>
    /// <returns>The message to show.</returns>
    public static string DescribeMismatch(ContractVersion clientVersion, ContractVersion serviceVersion) =>
        Strings.FormatContractVersion_Mismatch(clientVersion.ToString(), serviceVersion.ToString());
}
