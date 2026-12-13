# 04 — Concurrency and publication

**Status:** draft · **Supersedes:** [original proposal](../review/2026-08-original-proposal.md) §7.10, §8.1–8.2 · **Resolves:** [C4](../review/2026-08-architecture-review.md#c4--garbage-collection-can-delete-blobs-belonging-to-an-in-flight-snapshot), [C5](../review/2026-08-architecture-review.md#c5--snapshot-commit-is-defined-so-that-one-offline-destination-stalls-all-protection), [C6](../review/2026-08-architecture-review.md#c6--checkpoint-compaction-requires-a-complete-listing-the-design-forbids-relying-on)

**Built:** Publication yes — including the direct-ship shape ([ADR-0046](../adr/0046-direct-to-destination-publication.md)), where step 4 fans one sealed spool file to N destinations through the ship sink; the writer pool and preemption of [ADR-0047](../adr/0047-backup-pool-and-priorities.md) are built (§9, §5.1); the collector this section also constrains is built too — deletion-only, in `FallbackPlan.Retention`, honouring the write-intent rules below; blob compaction is built too, run by a set's retention pass once it has collected ([ADR-0067](../adr/0067-the-keyless-compactor.md), [07 §3.2](07-retention-and-gc.md#32-step-7-is-only-possible-because-of-c1)), while checkpoint compaction is not, nothing needing it while every checkpoint is kept (§8); each snapshot records how far its machine's clock stood from a peer's where one was read (§7, [ADR-0077](../adr/0077-observed-clock-skew.md)); a snapshot whose recorded time does not fit its writer's publication order is flagged and kept (§7, [ADR-0078](../adr/0078-implausible-capture-times.md)); a write intent names its blobs a batch at a time (§4.2, [ADR-0092](../adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md)); and a set's backup has the archive's catalogue connection to itself, with every job that may run beside it opening its own (§9, [ADR-0010 Amendment 5](../adr/0010-local-store-separation.md#amendment-5-2026-10--a-sets-backup-has-the-catalogues-connection-to-itself)); and a publish records each new file version in the live catalogue beside its walk, through a connection of its own, the projection after the walk recording the rest once that writer has finished (`Repository/VersionWriter`, [ADR-0236](../adr/0236-a-publish-records-its-file-versions-beside-the-walk.md)) — see [implementation status](../implementation-status.md).

---

## 1. Repository ownership modes

**Direct-store mode.** Multiple trusted clients hold store credentials and write immutable objects directly. Appropriate for personal repositories and object stores. This is the mode that makes multi-writer correctness a day-one concern rather than an edge case.

**Repository-server mode.** Clients authenticate to a FallbackPlan Repository Server which authorises devices, quotas, policies, and operations. Clients still encrypt before upload; the server never needs plaintext. Appropriate where store credentials should not be distributed, or where destination-side policy must be enforced against the source's wishes.

Both modes use the same repository format. The server is a gatekeeper, not a different design.

## 2. Writer identity

Each writer holds a device keypair, a repository authorisation grant, a writer ID, and a monotonically increasing journal sequence. Everything it publishes is signed.

The journal sequence is per-writer and gapless. That property does real work in three places: delta chain-walking ([`02-repository-format.md` §7.2](02-repository-format.md#72-deltas-and-checkpoints-without-a-global-listing)), rollback detection ([`03-crypto.md` §6](03-crypto.md#6-authentication-of-repository-state)), and write-intent retirement (§4). A duplicate or regressing sequence means identity cloning or rollback and raises a security alert.

## 3. Object visibility rules

Two invariants govern everything below:

> **I1.** A published object never references an object that is not already durable in the same replica.
>
> **I2.** Published objects are immutable. Correction is by publishing new objects, never by rewriting old ones.

I1 is the write-ordering rule of the content-addressed repositories in [`00-overview.md` §5.3](00-overview.md#53-content-addressed-snapshot-repositories), and it is the most valuable single import from the prior art.

## 4. Write intent

### 4.1 The window

I1 creates a window. A writer uploads blobs, then publishes index deltas, then publishes the snapshot. Between the first blob upload and the delta publication — potentially hours on an initial backup — those blobs are durable in the store and referenced by nothing. To a mark-and-sweep collector they are indistinguishable from garbage.

The original design closed this with leases. That does not hold (§4.3), and the consequence is data loss inside a completed snapshot, discovered at restore.

### 4.2 The record

Before uploading its first blob, a writer publishes a **write-intent record** to `/journal/<writer-id>/<sequence>`:

```text
write-intent {
  writer_id, sequence, issued_at,
  backup_set_id,
  intended_blob_ids  [extended by further intent records as the job grows],
  declared_max_duration,
  expiry_generation
}
```

The rules are then simple:

- The collector treats every blob covered by an **unretired** intent record as reachable. No exceptions, no heuristics.
- The writer **retires** the intent when its snapshot is published.
- An abandoned job's intent expires only when **both** conditions below are met.

Because a job's blob set is not known up front, intents are extended incrementally: a writer publishes an additional intent record naming further blobs before uploading them. The ordering obligation is only that the intent covering a blob is durable **before** that blob is uploaded.

A blob's identifier is the writer's number, so a writer can name blobs it has not made yet. This one names them a batch at a time ([ADR-0092](../adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md)): it reserves blob counters before it uses them, the write intent names the first eight, and when they run out one extension names the next batch, twice the last up to 64. A blob therefore costs no journal request of its own. The intent's Completed retirement accounts for every reserved number the backup never used, so only a job that dies or is cancelled leaves numbers for the next run to void, and then at most the rest of one batch beyond the blobs it had in flight.

An intent names the blobs a writer creates and not the ones it reuses. A backup builds on both, so two rules cover what the intent does not name: a writer never builds on a blob that carries a tombstone, and a collector collects no blob while a publication of the set is in flight ([`07-retention-and-gc.md` §3.4](07-retention-and-gc.md#34-beside-a-backup-of-the-same-set), [ADR-0009 Amendment 8](../adr/0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names)).

Naming blobs in advance is only possible because **blob identifiers are writer-allocated rather than content-derived** ([`02-repository-format.md` §5.3](02-repository-format.md#53-spooling-and-sealing), [ADR-0016](../adr/0016-blob-identifier-formation.md)). A content-derived identifier cannot be known before the content exists, and this mechanism would be unimplementable.

### 4.2.1 Expiry needs two conditions, not one

An intent expires only when the repository has advanced past `expiry_generation` **and** `declared_max_duration` has elapsed with a configured skew margin.

Either condition alone fails. Generation alone couples one writer's liveness to other writers' activity: generations advance when *others* publish, so a laptop running a three-week initial backup over a domestic uplink can be expired in two days by three siblings backing up hourly, and have its blobs collected mid-job. Wall-clock alone reintroduces the clock dependency §4.3 exists to remove.

`declared_max_duration` is declared by the writer rather than fixed globally, because "the longest permitted job duration" is not a constant — a 4 TB first backup and a 20 MB incremental differ by orders of magnitude, and any single value is either unsafe for the first or wasteful for the second. A writer extends its declaration by publishing an extension. An administrative force-expire exists for genuinely abandoned jobs and is audited ([PT-5](../review/2026-08-fix-pressure-test.md#pt-5--intent-expiry-mixes-generation-and-wall-clock-and-couples-slow-writers-to-busy-repositories)).

### 4.3 Why leases are not enough

A lease is a *liveness* signal, and four independent things break it:

- **Clock skew.** A lease is a timed record and there is no trusted time source. Skew between writer and collector translates directly into blobs swept while in use.
- **Eventual consistency.** The store may simply not show the collector a lease written seconds ago — and the format explicitly permits that.
- **Suspension.** A laptop lid, a suspended VM, or a scheduler hiccup loses a lease while the blobs it covered remain perfectly legitimate.
- **No binding.** Nothing ties a lease to *which* blobs it protects, so a collector cannot act on one except by declining to collect at all.

An intent record has none of these properties: it is durable, self-describing, names its blobs explicitly, and its retirement is an event rather than the absence of a heartbeat.

Leases remain — as an advisory optimisation that stops two collectors doing the same work. They are never load-bearing. See [`07-retention-and-gc.md` §4](07-retention-and-gc.md#4-why-leases-are-not-load-bearing).

## 5. Publication order

A snapshot becomes visible in a replica in exactly this order:

1. **Publish write intent** naming the blobs about to be created.
2. Scan the source and construct file-version and tree objects.
3. Segment, hash, compare, compress, encrypt, and assemble data and metadata blobs.
4. Seal and upload blobs to the replica.
5. Verify acknowledgements; optionally sample-read uploaded ranges.
6. **Publish index deltas** referencing the now-durable blobs.
7. **Publish the signed snapshot manifest** referencing an already-published root tree.
8. **Retire the write intent** and publish the audit/journal record.
9. Mark the local job complete.

Steps 1 and 8 are the additions to the original ordering. Steps 4→6→7 are unchanged, and are the invariant everything else protects.

Readers go the other way: enumerate a stable snapshot set first, then load the index generation needed to resolve it. A reader therefore never observes a snapshot whose objects are not resolvable.

For a **direct-ship set** ([ADR-0046](../adr/0046-direct-to-destination-publication.md))
the order is unchanged and two things about step 4 are: the replica is
plural — one sealed spool file is written to every in-scope destination,
re-opened per destination from the spool, with a destination that fails
mid-run dropped and named in the ledger rather than failing the run — and
step 4 has a precondition the staging shape never needed: **a reachable
in-scope destination, or the run refuses** before a byte moves (a stated
recoverable failure the next pass retries; ADR-0046 §4). Steps 6–8 then run
per destination plus the local metadata store, in the same order. The
capture pipeline also honours a **pause gate** between scan events inside
steps 2–3 ([ADR-0047 Amendment 1](../adr/0047-backup-pool-and-priorities.md#amendment-1--preemption-true-suspendresume-2026-08)):
a run suspended for a higher-priority one parks at a file boundary with its
walker, session and spool held in memory, and resumes without re-scanning.

> **2026-12 ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md#1-no-set-stages)).**
> Every set takes this path: no set stages, and a staging set an older build
> left is converted at upgrade. A scheduled run with no reachable destination
> is skipped, not failed, and reads nothing from the source
> ([Amendment 2](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-2-2026-12--3-is-built));
> a person's run is still refused.

### 5.1 Interruption at each step

| Interrupted after | State | Recovery |
|-------------------|-------|----------|
| 1 | Intent published, no blobs | Intent expires after grace; nothing collectable was written |
| 2 | Scan complete. Single-stream: identical to row 1. Tree path: uploads may already be in flight during the walk, so row 4's state can exist here too | As rows 1 and 4 — the boundary adds no state of its own |
| 3 | Data blobs sealed and durable, metadata not yet flushed | Intent covers what was uploaded; the *mid-step* state — a partial spool, nothing uploaded — is the spool suite's row: resume from spool checkpoint or discard — [`02-repository-format.md` §5.3](02-repository-format.md#53-spooling-and-sealing) |
| 4 | Blobs durable, unreferenced | Intent keeps them reachable; job resumes or blobs expire with the intent |
| 5 | Identical to row 4 — acknowledgements were checked per put | As row 4 |
| 6 | Deltas published, no snapshot | Index entries are harmless; blobs remain intent-covered until retirement or expiry |
| 7 | Snapshot published, intent live | Snapshot is valid and restorable; intent retires on next run or expires |
| 8 | Publication complete: snapshot durable, intent retired | The caller sees a failure over committed work; the live catalogue may be unprojected, which costs nothing — it is a cache |
| 9 | Complete | — |
| Any pause point (steps 2–3) | **Paused** — parked at a file boundary by the scheduler, state held in memory, worker freed ([ADR-0047 A1](../adr/0047-backup-pool-and-priorities.md#amendment-1--preemption-true-suspendresume-2026-08)) | Resumes in place when a slot frees; shutdown or the max-pause age cancels it through the job's own token, degrading to the ordinary cancelled → re-run path — on disk it is indistinguishable from any interrupted run |
| Any step, direct-ship: one destination fails mid-run | That destination holds a lagging-but-valid replica — a journal intent nothing retired, exactly an interrupted copy's state | Dropped from the run and named in the ledger (event 3758); healed by the next catch-up through the sink. Only the **last** destination failing fails the run itself |

> **2026-12 ([ADR-0236](../adr/0236-a-publish-records-its-file-versions-beside-the-walk.md) §5).** The live catalogue
> is not only projected at row 8 now. A publish records each new file version
> as its walk publishes it, so a run interrupted at any row before 7 leaves
> versions in the catalogue that no snapshot reaches, as a forgotten
> snapshot's are. Nothing asks for a version except through a snapshot's
> folders, and the next run that publishes the same version records it once.

No interruption at any step can make a previously committed snapshot unreadable (NFR-REL-001), and none can leave a published snapshot referencing a collectable blob.

The boundaries are not the only interruption points: a store can die at *every individual put* inside a step. The put-budget sweep (`StorePutSweepTests`, and its tree twin in `TreeSnapshotInterruptionTests`) kills the publication after each put in turn and holds the same three claims at all of them — nothing durable is collectable, no partial snapshot can exist, and a fresh process completes with no repair. Cancellation is the same matrix by another door: a cancelled publication lands in the row its progress had reached (`CancellationTests`), with in-flight uploads drained and intent-covered.

## 6. Commit versus replication

### 6.1 The distinction

**Commit** is per-replica. A snapshot is committed to a replica once every object it references is durable *in that replica*, following §5. This is a local invariant, always achievable, and it is what makes a replica independently restorable.

**Replication** is separate state. Each `(snapshot, destination)` pair carries its own status:

| Status | Meaning |
|--------|---------|
| `pending` | Not yet started for this destination |
| `replicating` | Transfer in progress |
| `durable` | All referenced objects durable at the destination |
| `verified` | Durability independently confirmed — [`09-replication-and-peers.md` §5](09-replication-and-peers.md#5-destination-verification) |
| `degraded` | Previously durable, now failing verification or partially missing |

A pass that proves what it copied records the copy and the proof in one
ledger write. Were they two, the first would call the pair in sync with
nothing yet saying the copy was proved, and a reader between them would
report as `durable` a snapshot the pass did verify (FR-SNP-003).

Two per-pair facts ride beside these states since sync-ledger schema 2
([ADR-0047 §6](../adr/0047-backup-pool-and-priorities.md)), surfaced by
contract 1.19: **when the destination's baseline completed** — its first
full copy — and whether the pair is currently **owed its seed**
(`needs_full`). A destination awaiting its first full backup is not
`pending` on one snapshot and not `degraded`; it is a pair incrementals
deliberately skip until catch-up seeds it, and the status matrix says so
rather than showing a bare "behind".

### 6.2 Why they were separated

The original FR-SNP-001 required publication "only after all required blobs and index deltas are durable". Read against a multi-destination policy, "required" makes a snapshot hostage to the least available destination: a peer switched off for a fortnight's holiday means no snapshot is published for a fortnight. Local protection that is working perfectly is withheld because a remote destination is unavailable — and because there is then no recent snapshot to compare against, the eventual catch-up costs far more than a series of incrementals would have.

Under the split, a snapshot commits locally and is immediately protective. It becomes *policy-compliant* when its destinations catch up.

### 6.3 Policy evaluation

A backup set declares one or more named destinations — none of which has to be local ([ADR-0034](../adr/0034-hub-and-spoke-destinations.md)) — and its durability policy is evaluated over their replication state. For a **staging set**, commit is against the set's staging archive on the hub, which is what keeps its capture unconditional; staging is internal and no policy counts it. For a **direct-ship set** ([ADR-0046](../adr/0046-direct-to-destination-publication.md)) there is no staging archive: commit is per destination through the ship sink, "captured" means committed to at least one destination, and a capture with no reachable destination refuses rather than fabricating the state — capture is deliberately *not* unconditional there (ADR-0046 §4):

```text
Snapshot captured when:
  - staging set:     committed to the set's staging archive
  - direct-ship set: committed to at least one destination

Snapshot protected when:
  - at least one destination outside the source's failure domain: durable

Snapshot policy-compliant when:
  - every destination the set's policy requires: durable

Snapshot healthy when (example policy):
  - a local-path destination: verified within 7 days,  and
  - a peer destination:       verified within 30 days, and
  - a cloud destination:      durable within 24 hours
```

This gives the status model in [`10-observability.md`](10-observability.md) something truthful to say. "Captured, waiting on the offsite copy" is a real state that the original design could not express — it would have shown no recent backup at all.

> **2026-12 ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md#1-no-set-stages)).** No set stages, so the staging row no longer applies: every snapshot is captured once it is committed to at least one destination. The staging archive an older build left is read as a seed until it is retired, and no snapshot is committed to it.

### 6.4 `protected` requires an independent failure domain

Decoupling commit from replication was necessary, but it must not make the reassuring word mean less than a user assumes. A local repository on the same disk as the source data is not a backup — the disk fails and both copies go with it.

Replicas therefore declare a **failure domain**, and `protected` requires at least one replica whose domain is disjoint from the source's:

| Domain | Example | Independent of source? |
|--------|---------|------------------------|
| `same-volume` | Repository directory on the source volume | No |
| `same-machine` | Second internal disk | Partially — survives disk failure, not theft, fire, or ransomware |
| `same-site` | NAS or peer on the same LAN | Survives machine loss, not site loss |
| `independent` | Offsite peer, cloud store | Yes |

A snapshot committed only to staging, or replicated only to a same-volume destination, is `captured`, never `protected` — the staging archive shares the source's domain by construction and never counts ([ADR-0018 Amendment 1](../adr/0018-replica-failure-domains.md#amendment-1-2026-08--the-domain-is-declared-per-configured-destination)). A direct-ship snapshot starts one rung up: its first commit is already at a destination, so `captured` there means "held only within the source's failure domain" — a same-volume or same-machine destination — and `protected` is earned exactly as below. The first-run flow warns when all of a set's configured destinations share a failure domain with the source.

> **Amended by [ADR-0051](../adr/0051-local-destination-placement.md) (2026-08).** The boundary `protected` asks about moved from the machine to the **volume**: a `same-machine` destination — a second drive — now earns `protected`, with its residual risk (drive failure yes; theft, fire, machine loss no) named beside the badge, and drive separation became the condition of *choosing* a local destination in the first place. Only `same-volume` still caps at `captured`, and it can no longer be newly chosen — so PT-8's same-disk false confidence stays impossible from both ends. **2026-10 ([ADR-0051 Amendment 2](../adr/0051-local-destination-placement.md#amendment-2-2026-10--a-debug-build-lets-the-binding-stand-and-says-so)):** a Debug build lets a developer choose one anyway and says so. It still caps at `captured`, and every build that ships refuses it.

> **2026-12 ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md#1-no-set-stages)).** No snapshot is committed to staging now, since no set stages. Every snapshot starts where the direct-ship one does, at a destination.

Without this, the most common consumer setup — accept the default local repository, never bring the offsite peer online — reads as `protected` right up until the disk dies. That is the "consumer UI hides degraded state → false confidence" risk the original proposal named as a major risk, and it would have been reintroduced by the fix for it ([PT-8](../review/2026-08-fix-pressure-test.md#pt-8--protected-does-not-require-a-replica-outside-the-sources-failure-domain), [ADR-0018](../adr/0018-replica-failure-domains.md)).

## 7. Time and clock skew

No component treats wall-clock time as authoritative for correctness. Specifically:

- **GC safety** depends on generations, intent records, and grace periods — never on comparing timestamps across machines (§4.3).
- **Ordering** within a writer is by journal sequence, not timestamp.
- **Retention** does use wall-clock time, because "keep daily snapshots for 30 days" is inherently a wall-clock policy. It is applied to the *capture* timestamps recorded in snapshot manifests, and a snapshot whose recorded time is implausible relative to its neighbours is flagged rather than silently expired.
- Snapshot manifests record **observed clock skew** where a peer or store exposes a time reference, so a device with a badly wrong clock is diagnosable after the fact.
- Grace periods are expressed with enough margin to absorb realistic skew, and the margin is a configured value rather than an assumption.

> **Proved 2026-09 (NFR-TIME-001, `Retention.Tests/ClockSkewTests`):** a collector a day ahead of the writer, a day behind, or a year ahead sweeps nothing without a publication, keeps the newest snapshot the floor protects, and expires no write intent whose generation has not passed. What a window keeps moves with the collector's clock, as a window's must. One statement above was not built then: a snapshot with an implausible timestamp was not flagged (it is now, ADR-0078 below). Observed skew was the other, until ADR-0077 below.
>
> **Configured 2026-09 ([ADR-0009 Amendment 7](../adr/0009-garbage-collection-safety.md#amendment-7-2026-09--the-skew-margin-configured)):** the intent margin is `clock_skew_margin_hours`, a day when the configuration file states none, where it had been a fixed five minutes. Each retention pass and the check read it. It binds only once a generation passes, and the key generation expiry is measured in never advances today.
>
> **Recorded 2026-09 ([ADR-0077](../adr/0077-observed-clock-skew.md)):** the one routine time reference is a paired peer's replication receipt. The peer signs its `issued_at` between the hub's `ReplicationComplete` and its acknowledgement, and the hub reads its own clock either side. A verified receipt's stamp against the midpoint says how far the two clocks stood apart, to within half the round trip. The set's next capture records the freshest such reading, no older than a day, as its manifest's `observed_clock_skew_ms` — the peer's clock minus this one's — and every catalogue route and `list_snapshots` read it back per snapshot. A capture with no peer to compare with records nothing, never 0. No store exposes a time reference yet.
>
> **Flagged 2026-09 ([ADR-0078](../adr/0078-implausible-capture-times.md), FR-GC-012):** "implausible relative to its neighbours" is judged against the one order a clock cannot move: the writer's publication sequence. The yardstick is the longest run of a writer's snapshots whose times never fall as the sequence rises, with ties going to the later times. A snapshot off it by more than `clock_skew_margin_hours` is implausible, dated behind or ahead. This machine's clock only decides which captures may anchor the run; nothing is flagged on it alone, and nothing is judged across writers. Retention keeps a flagged snapshot and never expires it, and it fills no min-generations place, so a misdated capture can no longer take the floor from the real newest. The dry-run report, `list_snapshots` (contract 1.48) and a notice name it.

## 8. Concurrent maintenance

Multiple writers may run backup jobs concurrently with no coordination — this is the normal case, not an exceptional one.

Maintenance operations (compaction, garbage collection, healing) take advisory leases to avoid duplicated work, and are individually safe to run concurrently regardless:

- **Checkpoint compaction** — conflicting same-generation checkpoints are merged, not elected ([`02-repository-format.md` §7.2](02-repository-format.md#72-deltas-and-checkpoints-without-a-global-listing)). Specified only: nothing publishes a checkpoint yet ([ADR-0008 Amendment 1](../adr/0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).

  > **Amended 2026-10 ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md), [ADR-0098](../adr/0098-a-store-retires-what-its-own-checkpoints-carry.md)).** A
  > format-5 set publishes checkpoints, each carrying its deltas whole. Two
  > that carry one delta are both kept and both applied, the delta once, so
  > a load merges them and nothing has to compact them. No checkpoint is
  > ever deleted ([ADR-0008 Amendment 3](../adr/0008-index-generations-and-checkpoints.md#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry)).

- **Blob compaction** — republishes index entries only; manifests are untouched, so two compactors converge ([`02-repository-format.md` §6.2](02-repository-format.md#62-manifests-hold-logical-facts-only)).
- **Garbage collection** — bounded by generation cut-off, intent coverage, and grace periods, all of which are evaluated independently by each collector ([`07-retention-and-gc.md` §3](07-retention-and-gc.md#3-garbage-collection)).

No routine operation requires a global exclusive lock. That was an explicit improvement target over the prior art ([`00-overview.md` §5.3](00-overview.md#53-content-addressed-snapshot-repositories)) and the mechanisms above are what deliver it.

## 9. Two different concurrencies, and why conflating them is dangerous

Everything above concerns **repository-level concurrency**: many *devices*
writing one repository, each with its own writer identity, coordinating through
immutable objects, write intents and generation precedence rather than through
locks. That is designed in, deliberately lock-free, and is the normal case.

**Local process concurrency is a different question with a different answer.**
A writer in §2 is a *device* — a keypair, an authorisation grant, a writer ID and
a journal sequence. Nothing in that definition says how many *processes* on one
machine may hold it, and the answer is exactly one:

> **A device's writer role is held by one process at a time.** While a service
> is running it is that process; any other local process is a client of it
> ([ADR-0028](../adr/0028-service-boundary-and-deployment-topologies.md)).

Under [ADR-0034](../adr/0034-hub-and-spoke-destinations.md) the hub holds one
such archive — and therefore one writer role, one gapless sequence, one spool —
**per backup set**, all inside the one process the state-directory lock
protects; the role, sequence and spool attach to the set's metadata store
([ADR-0046](../adr/0046-direct-to-destination-publication.md)), since every
set ships straight ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md)).
The rule's arithmetic changes; the rule does not. Destinations never hold a
writer role at all: every object at a destination was **sealed on the hub** —
in the spool and shipped through the sink, or, by an older build, in a
staging archive and copied out — so nothing at a destination ever allocates
a sequence number ([ADR-0034 §3](../adr/0034-hub-and-spoke-destinations.md), ADR-0046 §1).

Per-set writer roles are also what make the **backup pool** safe
([ADR-0047 §3](../adr/0047-backup-pool-and-priorities.md)): the writer lane
runs 1..5 captures concurrently (`max_concurrent_backups`, default 2), and
two sets' runs share no sequence, no spool and no catalogue — only the disk,
which is why the cap and the modest default exist. One run per set at a time
still holds, enforced by the journal. The reader and transfer lanes stay one
worker each, and under priority pressure a running capture can park at its
pause gate and hand its slot on — the preemption of ADR-0047 Amendment 1,
whose interruption row §5.1 carries.

The rule is not fastidiousness. Two processes sharing a state directory share a
writer identity, and therefore share the single monotonic gapless sequence
space §2 requires. Duplicate allocations from it collide on blob identity,
defeat the store's idempotent-retry handling so that a write intent is *reported
durable when it was never written*, and let one process publish void deltas for
sequence numbers another is still using — durable index damage under a valid
signature. And because §2 classifies a duplicate or regressing sequence as
identity cloning, the first symptom is [T-18](../threat-model.md)'s security
alert: an alarm built for a stolen device key, raised by a user running two
commands at once.

So the two rules coexist without contradiction:

| | Repository level | Local process level |
|---|---|---|
| Unit | Device (writer identity) | Process |
| Concurrency | Many, uncoordinated, normal | One holds the writer role |
| Mechanism | Immutable objects, intents, precedence | Exclusive lock on the state directory |
| Lock scope | None — §8's improvement target | The state directory only; never the repository |

The exclusion is on the **state directory**, because that is what carries the
writer identity. The repository itself stays lock-free, so §8's guarantee — no
routine operation requires a global exclusive lock — is untouched: a second
device may still back up to the same repository at the same moment, from
anywhere, with no coordination at all.

Inside the process there is one more sharing to keep apart. A set's backup is
not the only work on its set: its sync runs on the transfer lane beside it,
retention and a snapshot deletion take the pool's other worker, and the set
gate keeps a sync from a retention apply but neither from the backup. So the
set's backup has the archive's catalogue connection to itself, and each of
the others opens one of its own. A SQLite connection shared between threads
corrupts its own bookkeeping; separate connections are kept apart by SQLite,
which lets one write at a time and shows a reader the last commit
([ADR-0010 Amendment 5](../adr/0010-local-store-separation.md#amendment-5-2026-10--a-sets-backup-has-the-catalogues-connection-to-itself)).

---

**Previous:** [03 — Cryptography](03-crypto.md) · **Next:** [05 — Storage providers](05-storage-providers.md)
