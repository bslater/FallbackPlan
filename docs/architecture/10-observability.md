# 10 — Observability

**Status:** draft · **Supersedes:** [original proposal](../review/2026-08-original-proposal.md) §17 · **Relates to:** [H5](../review/2026-08-architecture-review.md#h5--there-are-no-quantitative-performance-targets-anywhere)

**Built:** Partly — the status model, job states and instrumentation are implemented; §5's silence is held by test rather than by nobody having broken it; §6's logging is built end to end (abstraction in every library, sinks and ring in `FallbackPlan.Diagnostics`, a level from flag, environment or `config.json`, and contract 1.15's read/level verbs reaching a CLI verb and a console view); and §4's diagnostic bundle is built, from the CLI and the console's Diagnostics view, on a redacted rendering that withholds whatever no type declares ([ADR-0081](../adr/0081-diagnostic-bundle.md)), and from the standalone recovery tool through the same rule ([ADR-0082](../adr/0082-the-recovery-tools-diagnostic-bundle.md)); and §1's rows for what a cloud destination's store was asked and whether anything restores from it are built ([ADR-0111](../adr/0111-a-cloud-destination-says-what-its-store-was-asked.md), [ADR-0112](../adr/0112-a-store-that-archives-a-replicas-metadata-restores-nothing.md)) — see [implementation status](../implementation-status.md).

---

## 1. User-level status

The user-facing view answers the six questions in [`00-overview.md` §2](00-overview.md#2-product-promise) and nothing else. It does not expose blobs, segments, generations, or index deltas.

| Shown | Source |
|-------|--------|
| Last protected time, per backup set | Latest locally committed snapshot |
| Next scheduled run | Schedule |
| Files awaiting backup | Scan queue depth |
| Destination health, **per destination** | Replication state ([`04-concurrency-and-publication.md` §6.1](04-concurrency-and-publication.md#61-the-distinction)) |
| Full-backup standing, **per destination** — when its baseline completed, and whether it is still owed its seed | Sync ledger schema 2 ([ADR-0047 §6](../adr/0047-backup-pool-and-priorities.md)), surfaced by contract 1.19 |
| Completeness, **per destination** — the bytes it holds of what it is owed, and when they were counted | Sync ledger (contract 1.24): counted by the pass at a local path, which lists both sides; at a peer, only under the peer's signed replication receipt ([ADR-0064](../adr/0064-replication-receipts.md)) — the peer's attestation, never possession; uncounted, and drawn as uncounted, where neither has happened |
| Full read-back, **per destination** — when a circuit of the deep sweep last closed, how far the one under way has read, whether it has stopped at a blob, and the cadence it runs on, or that only a person's request reads it | Sync ledger (contract 1.46, [ADR-0035](../adr/0035-destination-fitness.md) Amendment 3): the sweep of [`09-replication-and-peers.md` §5.5](09-replication-and-peers.md#55-re-reading-what-is-held-and-repairing-it); none at all for a destination nothing reads back in full |
| Full read-back of the **staging archive**, per staging set — when its circuit last closed, how far the one under way has read, and whether it has stopped | Withdrawn by contract 1.111 ([ADR-0233 Amendment 14](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed)): no set stages, so none is swept or reported. From contract 1.63 to 1.110 it was the staging sweep record ([ADR-0095](../adr/0095-the-staging-archive-heals.md)) |
| What a cloud destination's **store was asked**, per destination — its puts, gets, heads, listing pages and deletes over the thirty days ending today, the bytes both ways, and when counting began where that falls inside them | Store request ledger (contract 1.69, [ADR-0111](../adr/0111-a-cloud-destination-says-what-its-store-was-asked.md)): every request the providers sent, once an attempt; none for a local path or a peer, which bill nothing by the request |
| Whether anything restores from a cloud destination, **per destination** — the object of the replica's own its store holds only in an archival tier, and since when | Sync ledger schema 13 (contract 1.70, [ADR-0112](../adr/0112-a-store-that-archives-a-replicas-metadata-restores-nothing.md)): the sync's look at the replica's format, its read-back and the deep sweep; none while no reader met one. The row's state stays in sync, since the copy landed, and the console's card carries a badge on its summary |
| The backup each destination was last **proven through**, and how far a proof under way has got, per destination | Sync ledger schema 15 (contract 1.91, [ADR-0199](../adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md) Amendment 2): the proof of each new backup's blobs of [`09-replication-and-peers.md` §5](09-replication-and-peers.md#5-destination-verification), counted in the backup's blobs by each pass that asks, and the blob that failed it (contract 1.92, Amendment 4); none for a destination proven through no backup with none under way |
| Last verified restore point | Verification coverage ([`09-replication-and-peers.md` §5](09-replication-and-peers.md#5-destination-verification)) |
| Warnings requiring action | Damage reports, quota exhaustion, unusual deletion rates |

> **2026-12 ([ADR-0088 Amendment 2](../adr/0088-a-backups-percentage-is-what-it-has-backed-up.md#amendment-2-2026-12--how-far-behind-a-destination-is-is-the-files-not-backed-up-there)).** How far behind a destination
> is, is the number of the set's newest backup's files it does not hold
> whole: the row's files held of files total (contract 1.55, §3). The
> console's card and the CLI's `status` say it as files **not backed up**
> there. The completeness row above, in bytes, stays as a detail; for a peer
> holding a set's only copy it counts the set's records, index and journal
> and no blob.

A set's warnings travel with its state. Every surface that shows the state shows the warnings beside it: the console's expanded card, and the CLI's `status`, whether it read the state itself or a service answered it (NFR-OPS-002). The state says what is wrong; only the warnings say why and what to do.

### 1.1 States must be distinguishable

The status vocabulary is normative, because collapsing any two of these is how a user comes to believe they are protected when they are not. It has two layers: the **derived states** the service computes and every surface carries, and the console's **glance words** — a five-word grouping for the collapsed overview row, with the derived state one expand away.

> **Amendment (2026-08).** `replicated` and `policy-compliant` were retired from the derived vocabulary: neither was ever emitted — `replicated` said nothing the `captured`/`protected` failure-domain distinction does not say more precisely, and `policy-compliant` presupposed a durability policy the product does not have (it may return with one). Their wire numbers stay reserved (`ProtectionState`). The glance layer was added at the same time.

**Derived states** (`ProtectionState` — the wire's words, exhaustively):

| State | Meaning |
|-------|---------|
| `never backed up` | No committed snapshot exists for the set |
| `captured` | Snapshot committed to a replica — a same-volume destination, or a staging archive before [ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md) ended staging — but only on the drive the files live on: real, and **not** a defence against losing that drive ([ADR-0051](../adr/0051-local-destination-placement.md): such a destination can no longer be newly chosen, except in a Debug build, which says so: [Amendment 2](../adr/0051-local-destination-placement.md#amendment-2-2026-10--a-debug-build-lets-the-binding-stand-and-says-so)) |
| `protected` | Durable at a replica **separate from the drive the source lives on** — a second drive, a same-site machine, or an independent store, the best copy's residual risk always named beside the badge ([`04-concurrency-and-publication.md` §6.4](04-concurrency-and-publication.md#64-protected-requires-an-independent-failure-domain) as amended by [ADR-0051](../adr/0051-local-destination-placement.md)) |
| `verified` | Independently confirmed at that destination, with coverage and age |
| `degraded` | Recoverable, but below policy — an offline destination, failed verification, or quota exhaustion |
| `unrecoverable` | Required objects are missing or damaged with no replica able to heal them |

**Glance words** (the console's collapsed row; every grouping below respects the never-merge rules):

| Glance | Derived states it covers | Meaning at a glance |
|--------|--------------------------|---------------------|
| ○ Never backed up | `never backed up` | No recoverable backup has ever completed |
| ● Healthy | `protected`, `verified` | Current and recoverable at a replica that survives losing the drive the files live on |
| ◐ Backing up · N% | any, while a run is live | A backup is actively running — the meter rides the glance line |
| ▲ Needs attention | `captured`, `degraded` | Recoverable, but something is below what protection requires — the expanded card says exactly what |
| ✖ Unrecoverable | `unrecoverable` | Required data is missing or damaged with no replica able to restore it |

`captured` sits under **Needs attention**, never under **Healthy**: a copy that dies with the source's own drive reading "Healthy" would be [PT-8](../review/2026-08-fix-pressure-test.md#pt-8--protected-does-not-require-a-replica-outside-the-sources-failure-domain)'s false confidence verbatim. The expanded card always leads with the derived state and its meaning.

**Destination rows** (per set × destination — the matrix the badge is derived from):

| Row state | Meaning |
|-----------|---------|
| `in-sync` | Held everything the archive held, as of the last attempt |
| `behind` | The archive has moved on since this destination's last success. Carries a reason: `catching-up` (a backup completed after its last sync — the self-healing window, rendered as a `syncing` chip), `awaiting-seed`, `never-synced`, `awaiting-first-backup` (the set has no snapshot yet, so there is nothing to hold — rendered as a neutral `waiting for first backup` chip; [ADR-0050](../adr/0050-completed-run-record-and-drill-down.md) Amendment 2), or `reported` (the ledger's own words) |
| `awaiting seed` | Owed its first full backup (`needs_full` — [ADR-0047 §5](../adr/0047-backup-pool-and-priorities.md)): deliberately skipped by incrementals and being seeded by catch-up. Not `behind` — nothing it was ever sent is missing — and not `degraded` |
| `unavailable` | Could not be reached — a gap that closes itself when it returns (FR-DEST-003) |
| `failed` | Reached, and the attempt failed anyway |
| `not-supported` | The kind is accepted by configuration and not yet served — a stated incapacity, never a failure (FR-DEST-005) |

`degraded` and `unrecoverable` are materially different and are never merged into a single "problem" indicator. The first means act soon; the second means data is already gone.

`awaiting seed` and `behind` are not merged either: "has not yet received its first full copy" and "has fallen behind on copies it held" call for different patience and different alarm. The console renders the former as its own chip for exactly this reason.

`behind` inside the post-backup catch-up window is not `degraded` either ([ADR-0050](../adr/0050-completed-run-record-and-drill-down.md)'s amendment): what the destination holds is the previous backup, present and restorable, so the set keeps the badge that copy earns while the row still reads behind and says why (`catching-up`, rendered as a `syncing` chip). `degraded` stays what its definition says — a fault, not the minute a successful backup itself opens.

`captured` and `protected` are likewise never merged. A repository sitting on the same disk as the source is a real safeguard against deleting a file by mistake and no safeguard at all against the disk failing — and the most common consumer configuration produces exactly that state. Reporting it as `protected` would be the false-confidence failure this project names as a major risk ([PT-8](../review/2026-08-fix-pressure-test.md#pt-8--protected-does-not-require-a-replica-outside-the-sources-failure-domain)).

### 1.2 Honest degradation

Two rules follow from §23 of the original proposal listing "consumer UI hides degraded state → false confidence" as a major risk:

- **Never show a single green tick derived from an unverified claim.** "Verified" always carries coverage and age ([`09-replication-and-peers.md` §5.3](09-replication-and-peers.md#53-sampling-policy)).
- **Never show "backed up" when only some destinations hold it.** Per-destination state is the display unit; a summary is derived from it, never a substitute for it.

## 2. Technical metrics

Exported via OpenTelemetry. These exist to make the performance targets in [`../requirements/non-functional.md`](../requirements/non-functional.md#performance) measurable in production, not only in benchmarks.

**Pipeline** — scanned files and bytes · changed files · logical versus unique bytes · deduplication ratio · compression ratio · segment and blob rates · per-stage queue depth · stage stall time.

**Storage** — blob utilisation (fill fraction at seal) · upload and download throughput · **provider request counts by operation** · provider error and throttle counts · **PUTs and requests per GB written**. Per destination, the request counts are also on `get_status` from contract 1.69, as §1's store-requests row ([ADR-0111](../adr/0111-a-cloud-destination-says-what-its-store-was-asked.md)). The providers tell the service's ledger through an observer of their own, never through a listener on the meter, so §5 is unchanged.

**Catalogue** — path-resolution latency percentiles · deduplication-lookup latency percentiles · cache hit rate · **catalogue size in bytes and bytes per file version** · applied generation watermark · rebuild progress and rate · the time a publication spends projecting what it published into the live catalogue, its last step, timed apart from the publication's whole time ([ADR-0229](../adr/0229-small-files-are-archived-several-at-a-time.md) Amendment 2).

**Repository** — snapshot publication latency · verification coverage and challenge age · damaged and missing object counts · retention and GC estimates · reclaimable bytes.

**Peers** — connectivity path (direct or relayed) · relay bytes · per-set fairness share · resumed-transfer count.

**Jobs and the pool** ([ADR-0047](../adr/0047-backup-pool-and-priorities.md)) — pool occupancy · queue depth and time-to-slot by priority band · preemption count · pause age against the max-pause bound · resumes versus expiries.

**Background limits** ([ADR-0069](../adr/0069-the-background-window.md)) — whether the configured time
window is open, and when it next changes · runs the window parked, and runs it held out of starting ·
parks that expired against the max-pause bound while the window stayed shut, which is the figure that
says a window is set wider than the work it is holding · the byte rates in force
([ADR-0074](../adr/0074-background-byte-rate-limits.md)): the source-read limit and each destination's
transfer limit, and the bytes each limiter has paced. NFR-PERF-013 names four limits and three exist;
its CPU counterpart has nothing to report because there is nothing configured to observe. The window's state is not only a metric: it is on `get_status` from contract 1.39
and on the console and CLI, because "why did nothing run last night" is a question a window creates and
answering it should not require reading the service's log — and the byte rates are on `get_status`
from contract 1.43, because a paced sync reads as a slow one until something says it is paced.

The emphasised metrics are the ones tied directly to NFR-PERF thresholds. Without them, "object-store request amplification" — a named major risk with packing as its mitigation — has no way of being detected when the mitigation stops working.

## 3. Job state machine

```text
Pending
  → Scanning
  → Reading
  → Segmenting
  → Packing
  → Uploading
  → Publishing
  → Verifying
  → Complete
  → CompletedWithFailures   (terminal; committed, but not everything could be read)

Scanning
  → Skipped                 (terminal; a scheduled run that could reach no destination)

Any active state
  → Retrying
  → Cancelled
  → FailedRecoverable
  → FailedPermanent

Any active state ⇄ Paused    (live, not an exit:)
  Paused → Publishing         (resumed — a pool slot freed)
  Paused → Cancelled          (shutdown, or the max-pause age)
```

Every transition and checkpoint is durable and idempotent. `Segmenting` replaces the original `Chunking` per the terminology rule in [`01-domain-model.md` §2](01-domain-model.md#2-terms-we-do-not-use).

`FailedRecoverable` and `FailedPermanent` are separated because the user action differs: the first resolves itself or resumes, the second needs intervention and should say what kind.

`Paused` is deliberately **not** terminal ([ADR-0047 Amendment 1](../adr/0047-backup-pool-and-priorities.md#amendment-1--preemption-true-suspendresume-2026-08)): a run suspended for a higher-priority one holds its in-memory state, resumes unattended when a slot frees, and finishes — so a client awaiting the job keeps waiting, the console keeps it in the live list, and the one-run-per-set rule counts it as running. Its two exits are resumption (back to `Publishing`, detail "resumed") and cancellation, which shutdown and the max-pause age both take.

`CompletedWithFailures` is terminal and distinct from `Complete` because "backed up your 40 000 files" and "backed up 39 998 of them" are different outcomes a caller must tell apart without parsing English; the snapshot is committed and anchors the schedule, but the surface never reports it as a clean success.

> **2026-11 ([ADR-0193 Amendment 1](../adr/0193-a-sets-status-says-which-online-only-files-its-last-backup-could-not-fetch.md#amendment-1-2026-11--a-backup-that-kept-every-earlier-version-is-behind-not-partial)).** A backup whose every failure is an online-only file its provider did not deliver, whose version backed up before it kept, holds a version of all 40 000 and is `Complete`, behind: its detail says on how many, and the set's status says what it is behind on with no PARTIAL warning. A file new to the set that it did not fetch, or a file on the device that would not read, is still `CompletedWithFailures`.

> **2026-12 ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-2-2026-12--3-is-built) Amendment 2).** `Skipped` is terminal and is neither a failure nor a backup: a scheduled run whose set could reach none of its destinations, which read nothing from the source. It is not retried on the next pass, as `FailedRecoverable` is; it anchors the set's schedule, so the next attempt is the set's next scheduled time. A run a person asked for is never skipped: with nowhere to write it is `FailedRecoverable`, and says why.

### 3.1 How a client learns any of this

Status and progress are computed inside the service and reach a UI over the
command surface ([ADR-0028](../adr/0028-service-boundary-and-deployment-topologies.md)),
not by a client reading the engine's files. A front end that parsed `jobs.json`
would be a second implementation of §1's derivation rules, free to drift from
the first — and the never-merge rules of §1.2 only hold if one place decides
them.

Three channels, deliberately distinct:

| | **Status** | **Progress events** | **Notices** |
|---|---|---|---|
| Answers | "am I protected?" (§1) | "what is happening right now?" | "what happened while I was not looking?" |
| Shape | Queried, derived on demand | Streamed while a job runs | Durable records, held until acknowledged |
| Carries | The §1.1 vocabulary, per set and per destination, plus each destination's baseline facts (contract 1.19) | Job identity, §3 state, counts of files and bytes — a paused job's card says why it is suspended and that it resumes by itself | The event and its consequence: a peering ended, terms narrowed, a quota was hit, a removed destination still holds data, the staging archive an older build left awaits retirement |
| Survives a restart | Yes — derived from durable state | No — a job restarted is a new stream | Yes — that is the point |

Notices exist because hub-and-spoke ([ADR-0034](../adr/0034-hub-and-spoke-destinations.md))
creates events that are neither a state nor a moment: a friend ending a peering
at 3 a.m. must still be known at breakfast, after a reboot, without the
condition needing to re-occur. A notice is raised once, surfaces in `status`
and its own listing until a human acknowledges it, and names the action it
asks for. It is not a log line — a log line is what nobody reads until
afterwards.

Anyone signed in reads a notice, so a notice about a backup's files counts
them. The names it leaves out are kept beside it, with the set they belong
to, and answered only through a source that set's passphrase unlocked; a
listed notice says how many it withheld, so a client knows to ask for the
passphrase ([ADR-0089](../adr/0089-a-backups-file-names-need-the-passphrase.md)
Amendment 1).

**Progress events are not telemetry.** They may carry job identity because they
travel to an authenticated local caller or a paired remote client and are shown
to the person whose data it is; the OpenTelemetry instruments keep their closed
attribute allowlist untouched ([ADR-0027](../adr/0027-services-scheduling-status-telemetry.md) §3,
NFR-PRIV-002). Conflating the two is how a path or a filename ends up in a
metrics backend, so they stay separate channels with separate rules.

The §3 states are what progress reports. A pipeline that announces `Scanning`
and then says nothing for ten hours is the failure this state machine was
specified to prevent, so a state that is never emitted is a state that is not
implemented.

Since [ADR-0048](../adr/0048-determinate-backup-progress.md), a backup's
reports also carry the run's **counted plan**: the publication walks the
source once, under the capture's own rules, before archiving begins, and
every report thereafter states `total_files` and `total_bytes` (contract
1.20) — the fixed denominator a client divides for a percentage and a time
estimate. The counting tally is itself reported while the walk runs, so the
determinate meter costs no silent stretch; the totals are null from
producers that never count (the single-stream path, sweeps) and a client
seeing null falls back to an indeterminate meter. The progress hub replays
each live job's latest report to a subscriber arriving mid-run — never the
missed sequence, nothing for settled jobs — and a watcher that disconnects
releases its subscription immediately.

Since [ADR-0088](../adr/0088-a-backups-percentage-is-what-it-has-backed-up.md),
what a client divides by the plan is what is **backed up**, not what has been
read: each report carries `bytes_backed_up` (contract 1.54), the plan's bytes
whose content the store has acknowledged — every destination the run writes
to, for a direct-ship set — or already held. A file read but still in a
queued upload is not counted, and neither is a publication still writing.
Every byte is backed up before the snapshot is published, so a client holds
the meter at 99% until the job settles, and while the run finishes its
reports count the source-identity hints it is writing, which a client shows
beside the meter. They are one pack since
[ADR-0090](../adr/0090-a-backups-hints-are-one-pack.md), so the count lands
whole when the pack does. A report reaches the hub each time an acknowledged blob
moves the figure, so the meter moves while one large file is still being read.

[ADR-0088](../adr/0088-a-backups-percentage-is-what-it-has-backed-up.md)
Amendment 1 splits that one figure into two. A job's bar is its **three
stages** over the plan's files, scanned, processed and backed up, where the
last is `files_backed_up` (contract 1.55), counted as the bytes are. Each
destination's status row carries a second figure, **files held**: how many of
the set's newest backup's files have all their content there. The service
works it out from the ledger's watermark and the catalogue, with no listing,
except while a sync fills the destination, when the sync's own count takes
over. `holds_newest` says whether the destination holds that backup whole,
and only then may a client draw 100%. `in_run` names the destinations a live
run writes to, so a console can fold the run's stored files into their
circles; it folds in what the run found unchanged for the rest. The set's
circle is its least complete destination's.

> **2026-12 ([ADR-0088 Amendment 2](../adr/0088-a-backups-percentage-is-what-it-has-backed-up.md#amendment-2-2026-12--how-far-behind-a-destination-is-is-the-files-not-backed-up-there)).** The newest backup's files a
> destination does not hold, `files_total` less `files_held`, are how far
> behind it is. A client says them as not backed up, and reads none short
> only where `holds_newest` says the destination holds the backup whole.

**A console watching several machines** ([ADR-0028](../adr/0028-service-boundary-and-deployment-topologies.md) §8)
aggregates only by derivation: a machine's summary is computed from its per-set,
per-destination detail, the detail stays reachable, and no roll-up invents a
state the §1.1 vocabulary does not have. A service the console cannot currently
reach is shown as **stale, with the age of the last contact** — never healthy,
never failed, because neither is known. "Unknown" displayed honestly is worth
more than a green tick that means "I have not heard bad news".

## 4. Diagnostics

A diagnostic bundle omits, by default: credentials · keys and recovery material · plaintext paths · repository identifiers that could correlate a user across stores.

Redaction is **by type**, not by string pattern. A field is marked secret at the point it is declared, so a new secret-bearing field is redacted by construction rather than by someone remembering to add it to a filter list. String-based redaction fails silently and fails exactly when it matters (NFR-SEC-006).

Including plaintext paths requires explicit per-bundle opt-in, with the consequence stated plainly — path names frequently reveal more about a person than file contents do.

The boundary that decides this is the one the record **crosses**, not the one it was written at ([ADR-0043](../adr/0043-structured-logging-and-diagnostics.md) §4). The service's own log file sits inside the trust boundary — in a state directory only the service account may read, on the machine that already holds the files themselves — and records plaintext paths, because a support log that cannot name the file that failed answers almost none of the questions it exists to answer. Everything that leaves — a paired console's diagnostics feed, an exported bundle — is rendered redacted, and a bundle that includes plaintext paths is the per-bundle opt-in above.

A redacted rendering is **fail-closed** ([ADR-0081](../adr/0081-diagnostic-bundle.md)): a value crosses only when its declared type says how. A path renders as a short digest, an identifier as a short prefix, a label (words a call site vouches for: the code's own vocabulary, or a name a person gave something) as written, and anything else — a bare string, an exception's message — is withheld. The exception's message matters most here, because the platform's words for an unreadable folder repeat its full path.

The bundle is one zip, asked of the running service and saved by the client: its log in the line format of the service's own file, its versions and environment, its configuration, its status, its open notices and its recent jobs, with a README saying in words what it carries and what it leaves out. It never holds a passphrase, password, key, session or pairing secret, nor the installation's salt and public keys or the machine's name. The opt-in to paths also releases the text no type classifies, chiefly errors, and every surface says so before the bundle is built. A paired console may ask for a bundle, redacted, and never for one with paths.

The standalone recovery tool has a bundle of its own ([ADR-0082](../adr/0082-the-recovery-tools-diagnostic-bundle.md)), because it has no service, no ring and no state to ask. Every verb takes a bundle file, and the tool writes a report of that run however it ended: what was asked, what the archive's descriptor said, whether the passphrase reproduced the keys, which blobs did not open, the snapshots, what a restore did with every file it could not restore, and where the run stopped and why. It renders every field through the same rule, which lives beside the types it reads in Domain so the tool can reach it without leaving its closure. It never holds the passphrase or the name of the variable holding it, a key, the archive's salt or sealing public key, the archive's recorded creator, or the machine's name. Paths come by the same per-bundle opt-in, stated before the run starts.

## 5. Telemetry

No telemetry is transmitted off the device without explicit opt-in. When enabled, what is collected is enumerated in the UI, and it never includes paths, filenames, repository identifiers, destination endpoints, or anything derived from file content (NFR-PRIV-001..003).

A backup product is trusted with the shape of a person's entire life. The default is that it tells nobody anything.

That sentence used to rest on the absence of a commit. It now rests on two tests, which answer different questions and are both needed ([ADR-0027](../adr/0027-services-scheduling-status-telemetry.md) §3, amended 2026-09). **The build contains no means**: no assembly under `src/` references an HTTP client, outbound capability is confined to the five that are the peer protocol and the loopback IPC, nothing attaches a listener to §2's in-box instruments — publishing to a `Meter` nobody subscribes to tells nobody anything, and a listener is the line that would change that with no package reference appearing anywhere — and the packages the product ships are pinned as a set, because what an update check, a crash reporter and a usage beacon have in common is not a name but a new dependency. **And a default run is captured**: an installation set up, backing up to a local path, answering for its status and snapshots, restoring a file and planning a retention pass, all through the loopback transport a terminal and this console use, while the runtime's own network instrumentation records everything that crossed a socket — and nothing reached an IP address, resolved a name or made a request.

The limit is stated rather than left to be found: that capture observes one process. It is not a packet capture on the host and it cannot see a child process, which is why the build-level half is what makes one observed run worth generalising from, and why the proof obligation is recorded as partly proved.

## 6. Logging

Logging answers the engineer's question, not the operator's. Status, progress and notices (§3.1) keep their jobs unchanged: anything a person must act on is a notice, and a log line is never the fix for a missing one. What logging adds is the record that lets someone reconstruct, days later and on a machine they cannot reach, why a blob was skipped, why deduplication stopped reusing, or why a resume restarted.

Every shipped assembly emits through one abstraction, `ILogger`. Libraries reference the abstraction package only; the `LoggerFactory` and the sinks belong to the hosts — the same division §2's instruments already make, where the `Meter` is in-box and the exporter is somebody else's business. Every message is a source-generated `[LoggerMessage]` partial carrying a **stable event id**, so a log stays greppable by someone holding a number from a bug report rather than a sentence (NFR-OPS-007).

Levels carry their ordinary meanings, tiered by layer. `Trace` is per-record and per-segment detail and the codecs go no higher, so the recovery tool stays quiet on a machine where quiet is the point. `Debug` is per-file and per-blob steps, resume decisions, discard reasons. `Information` is lifecycle. `Warning` is degraded and still going. `Error` and `Critical` mean what they say.

Two sinks, both ours. A **rolling file** in the state directory is the durable record, size-capped with a retained-file count. A bounded **ring buffer** with a monotonic sequence — the same drop-oldest-and-say-so shape as the progress hub, for the same reason — is what a client reads. A client never receives a path to a log file: the service exposes no raw filesystem access (threat T-16), and a log reader is not where to make an exception.

> **2026-12 ([ADR-0072 Amendment 5](../adr/0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** The snapshot helper, which may not reference `FallbackPlan.Diagnostics`, has one sink of its own: the service's line, less the sequence, written to its output for its service manager to keep — the journal, a file of `/var/log`, or the Windows event log — under events 4200–4299. No client reads it.

The effective level comes from a flag, the environment, `config.json`, then `Information` — and it is changeable while the service runs. The level a machine needs is only known once it has already misbehaved, and requiring a restart to raise it is requiring someone to destroy the evidence first. A level changed over the contract lasts until the service stops rather than being written back, so an afternoon of tracing cannot become a machine that has been at trace for eight months.

What crosses to a client is **rendered**, never the record's raw name/value state: rendering is where redaction happens, so handing over the values would hand over exactly what redaction withholds. A local caller is served in full and a paired console redacted, and a paired console may read the log but not decide what goes into it.

The web console's page keeps its own trace, and it is deliberately not a third sink. Lines go to the browser's `console.debug` and to a bounded in-page ring that `fbpTraceDump()` renders for a bug report; nothing is relayed to the console process or the service, because a browser-originated log line would widen a relay surface that is deliberately narrow. State reaches a trace line only through a redacting projector — the setup ceremony's state holds the passphrase while it is being typed, and the projector hands a trace lengths and booleans, never values.

The two processes a request crosses keep trace tiers of their own, and each reports only what its own process knows, so the two never give competing accounts of one event. The service leaves one line per command at the seam every verb crosses, naming the command's type, the result's type and the time taken, so a trace read end to end is the conversation. The console leaves the server half of the page's trace: which endpoint answered with which status and how quickly, which command it relayed and what came back, how a setup ceremony was classified, and which embedded asset it served at what size. A page tracing one asset version while the console served another settles a staleness question from both sides. Both tiers log names and outcomes only, and no message in either takes a request body ([ADR-0043](../adr/0043-structured-logging-and-diagnostics.md)).

---

**Previous:** [09 — Replication and peers](09-replication-and-peers.md) · **Next:** [11 — Solution structure](11-solution-structure.md)