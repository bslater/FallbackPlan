# ADR-0034 — Hub-and-spoke destinations: per-set staging archives, whole-archive replicas

**Status:** Accepted
**Date:** 2026-08
**Requirements:** FR-DEST-001..008, FR-SNP-003, FR-REP-001, FR-GC-007, FR-GC-009, NFR-OPS-002, NFR-OPS-006
**Related:** [ADR-0011](0011-commit-versus-replication-semantics.md), [ADR-0018](0018-replica-failure-domains.md), [ADR-0028](0028-service-boundary-and-deployment-topologies.md), [ADR-0030](0030-peer-identity-and-pairing.md), [architecture 09](../architecture/09-replication-and-peers.md), [peer-protocol 03](../../specifications/peer-protocol/03-replication.md)

---

## Context

The product's shape has always been hub-and-spoke: a household's service instance
backs its machine up to several places at once — a folder on a removable drive, a
friend's machine across town, eventually a cloud bucket — and each of those places
is supposed to hold a copy that survives the loss of every other one. The
requirements already speak per-destination (FR-SNP-003's replication state is per
`(snapshot, destination)`, FR-REP-001 replicates to "one or more" of them), the
status vocabulary was built for it (ADR-0027 §4 keeps per-destination detail as
the source of every summary), and the wire protocol that moves objects between two
services exists and is proven (peer-protocol 03).

What was never designed is the middle: **how one service fans a backup set out to
N destinations.** At the time of this decision the service opened exactly one repository at one path
(`ServiceOptions.RepositoryPath`), every backup set published into it, a second
copy existed only when an operator ran the since-retired `replicate` verb by hand,
and a `BackupSetConfiguration` carried sources and a schedule but no destinations
and no retention. The one archive was simultaneously the working store, the only
replica, and — because architecture 04 §6.3 and 09 §4 made a durable *local*
repository the precondition for everything else — a mandatory one. A user whose
only destination is a friend's machine could not be expressed at all.

Giving a set N destinations forces the data-model question this record settles,
because everything else — orchestration, retention, status, quota — follows from
it: **what, exactly, does a destination hold?**

Two families of answer exist. Either every destination holds a *complete
repository archive* and the fan-out unit is the archive; or all sets share one
archive and each destination holds a *filtered subset* of it — the objects
reachable from the snapshots of the sets routed there. The second preserves
repository-wide deduplication and was the incumbent assumption. It also breaks the
format's spine: an archive is self-verifying because its journal is gapless and
every record it references is present (architecture 04 §9). A filtered copy is a
repository whose journal names blobs that are deliberately absent — verification
cannot pass on it, GC cannot mark it, and the recovery tool cannot treat it as
what it claims to be. The format has no vocabulary for a partial replica, and
inventing one would touch every reader.

## Decision

### 1. Each backup set publishes into its own staging archive

> **Superseded by [ADR-0046](0046-direct-to-destination-publication.md) for
> direct-ship sets.** A set flagged `direct_ship` has no staging archive:
> publication writes through the ship sink to the destinations directly, the
> agent keeps only the set's metadata store and a bounded spool, and this
> section's closing property — a backup never blocks on destination
> availability — is consciously given up there (ADR-0046 §4: with no
> reachable destination the capture refuses). This section remains the record
> for unflagged sets, which are the default until the flag flips. §2's
> invariant — one snapshot history, N lawful whole-repository copies —
> survives the staging archive's removal unchanged, as ADR-0046 §1 records;
> §4 and §5 stand for both shapes.

A backup set owns a repository archive on the hub — its **staging archive**,
under the service's archives root — with its own writer sequence, catalogue and
spool. Capture publishes into it exactly as capture publishes today; nothing
about the publication order, the intent journal, or commit semantics changes.
The staging archive is internal: it is where publication lands and what fan-out
reads from, not a destination a user configures, and it exists whether or not
any local destination does. A backup therefore never blocks on destination
availability — ADR-0011's separation of commit from replication, kept under the
new topology.

### 2. A destination holds a whole-archive replica

Every destination of a set holds a complete replica of that set's staging
archive. Not a filtered subset: a *repository*, with the full journal, index,
snapshots and blobs, independently restorable by the recovery tool with no
knowledge of the hub. This is the property peer replication already proves
whole-repo (peer-protocol 03's completeness rule), and per-set archives are what
let whole-archive replication *be* per-set fan-out — no snapshot-scoped filter,
no partial-replica concept, no new reader semantics anywhere.

This is not ADR-0011's rejected "per-destination snapshot objects" returning.
That alternative made the snapshot's identity ambiguous by minting distinct
metadata per destination. Here there is one snapshot, one archive, one journal —
and N byte-identical copies of it. A destination is a *replica*, never a
divergent archive; the only way two copies may lawfully differ is that a
lagging one is a prefix of the truth and a retention-trimmed one holds a subset
chosen by the hub (§4), both of which the replication inventory already
expresses.

### 3. Publish once; fan out immutable objects; destinations never allocate

> **Superseded in part by [ADR-0046](0046-direct-to-destination-publication.md)
> for direct-ship sets.** Publish-once survives — content is still scanned,
> split, compressed and sealed exactly one time — but for a direct-ship set
> the sealed objects ship from the spool to every in-scope destination
> directly, and "writes originate in staging, always" no longer holds: they
> originate in the spool and land through the sink. Fan-out itself survives
> as the *catch-up and seeding* pump (running through the sink, reading from
> whichever sibling holds each object), no longer the write path. Destinations
> still never allocate, for both shapes.

A snapshot is captured and sealed exactly once, into the staging archive, under
that archive's single writer sequence. Fan-out copies immutable objects — the
same diff-inventory-then-copy the replication protocol performs, generalised so
its source and target are any two object stores. Nothing is re-published per
destination: there is no per-destination writer sequence to keep gapless, no
N-fold Argon2id-and-seal cost, and no way for two destinations to disagree about
what snapshot *n* contains. Writes originate in staging, always — including
future compaction, which re-seals in staging and propagates as ordinary new
objects (ADR-0025). What the hub does *to* a destination is copy objects in
dependency order and, under retention, delete them; it never asks a destination
to create anything. The fan-out runs after every backup and on every scheduler
pass, and the `sync` verb — agent and paired console alike — drives the same
path on demand, answering from the per-pair sync ledger.

### 4. The hub orchestrates; retention at a destination is hub-planned deletion

The hub is the only party that can read the set's manifests, so the hub plans:
which snapshots a destination's retention policy keeps, and therefore which
objects the destination should hold. Against a local-path destination it
executes the plan directly; against a peer it instructs, and the peer deletes
only what it is told, bounded by its own granted floor (ADR-0030 §3's
`RetentionFloorGenerations` — a spoke refuses an instruction that would take it
below what it promised to keep). Retention must still never outrun replication:
an object leaves staging only once every configured destination holds it or the
deferral bound of ADR-0011 Amendment 2 has been raised as a warning.

> **Direct-ship note (2026-08).** For a set with no staging archive
> ([ADR-0046](0046-direct-to-destination-publication.md)), the hub-planned
> deletion at one destination gained a second veto: the closure of any
> snapshot a sibling destination is still owed is **spared** from the drop,
> because the replicas are the only holders and a narrow override trimming
> them would delete the last copy of history a wide sibling has not received
> — see ADR-0046 Amendment 1.

> **Refusal note (2026-10).** A destination may refuse a delete the plan asks
> for: a store under a write-once or object-lock policy, or a credential
> without the right to delete. That delete is counted, logged and noticed, and
> no longer fails the sync. Nothing beneath a refused delete is dropped that
> pass, so the replica still restores every snapshot it lists — see
> [ADR-0171](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md).

### 5. Destinations are named configuration, referenced by sets

Destinations are declared once, at the top level of the client configuration,
and referenced by name from each set: a `local-path` destination is a directory,
a `peer` destination is a pinned fingerprint plus the endpoint to dial, and the
cloud kinds (`s3`, `azure-blob`, `dropbox`) are accepted by the schema now and
refused by the runtime with a stated "not yet supported" until a provider
exists, so configuration, status and retention are designed once rather than
re-opened per provider. Endpoints live here and only here — a pairing grant
holds a key and terms, never an address (ADR-0030), and the repository holds no
destination list (ADR-0010's rejected alternative stays rejected). The
configuration is thereby the hub's address book, which is a privacy statement as
much as a convenience: the file now names who stores your backups and where,
and the export guidance says so.

> **Amended 2026-10 ([ADR-0091](0091-an-s3-compatible-destination.md)).**
> `s3` has its provider and is served; `azure-blob` and `dropbox` are still
> refused as stated. An `s3` declaration's address is its endpoint, bucket,
> region and prefix. Its access key is held in the service's state directory,
> never here, so the address book names where backups go and still holds no
> secret.

> **Amended 2026-10 ([ADR-0093](0093-an-azure-blob-destination.md)).**
> `azure-blob` is served too, and `dropbox` alone is refused as stated. An
> `azure-blob` declaration's address is its account, container and prefix,
> with an endpoint only for an account the public service does not host. Its
> account key or shared access signature is held where an access key is,
> never here.

A set must reference at least one destination. **None of them has to be local**
— the durability policy of architecture 09 §4 becomes "at least one configured
destination outside the source's failure domain", and a local directory is just
one destination kind among several. ADR-0018's domains now attach to
destinations, declared in the same configuration entry.

### 6. The costs, accepted

> **Moot for direct-ship sets
> ([ADR-0046](0046-direct-to-destination-publication.md)).** With no staging
> copy there is nothing to trim: per-destination retention convergence is the
> deleting half, and the sink ignores staging-trim blob deletes by design. A
> migrated set's leftover staging archive leaves by the explicit
> `retire_staging` verb (contract 1.18), not by this section's trim. The
> dedup-narrows-to-the-set cost stays true for both shapes.

> **2026-12: the sink did not ignore the trim's deletes.** Since the
> trimming drill made the sink's delete reach every destination (so that
> retention converges there), a direct-ship set's applied retention ran
> this section's trim against its destinations. It took the historic data
> blobs every destination had proved it held, from those destinations: the
> copies the trim was licensed by, and the only ones. A snapshot retention
> kept then lost its data. A direct-ship set's pass now plans no trim
> (`Retention/RetentionRunner`, told so by `Agent/ServiceCommandHandler`).
> Held by `Hosts.Tests/DirectShipTests`.

> **2026-12: the trim is removed ([ADR-0233 Amendment 13](0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed)).**
> No set stages, and a converted set's staging archive is kept whole as the
> seed its catch-up reads until it is retired, so nothing is trimmed from a
> staging archive. What follows describes a staging archive's costs while
> the trim ran.

**Deduplication narrows from the repository to the set.** Two sets with
overlapping roots store overlapping content twice, once per staging archive, and
again per destination copy. Accepted deliberately: ADR-0006 already frames dedup
scope as a trust-domain choice rather than a maximum, the overlap case is the
exception in household use, and what it buys — every destination copy a complete
archive, blast radius of one set, per-destination quota that is simply the bytes
of the archives assigned there — is the architecture. **Staging pays same-disk storage only for the current
generation** now that the trim FR-GC-009's gate enables is built: a retention
pass under `--apply` deletes HISTORIC data blobs from staging once every
destination entitled to them verifiably holds them — a reachable local-path
replica probed key by key, and, for every destination kind, a verification
proof covering the pass's sequence (Amendment 1 below; FR-VER-006). The word
"verifiably" was load-bearing and, for a peer, was once satisfied by the
sync-ledger claim alone. The newest snapshot's closure stays
deliberately: the dedup trust gate probes staging before every reuse, so
trimming the current generation would make the next backup re-store every
unchanged file and fan the duplicates out again — and the convergence rule
that protects trimmed objects (a key staging no longer lists is never
condemned, because it may be the only copy left) would let those superseded
copies accumulate at destinations without bound. Keeping the current closure
cached makes trim converge pass over pass: what leaves staging is history, and
history does not come back.

> **Amended 2026-10.** One key staging no longer lists is condemned: a delta
> the plane retired, named to a peer under a person's grant only after the
> peer's own copies were judged to carry it ([ADR-0098 Amendment 1](0098-a-store-retires-what-its-own-checkpoints-carry.md#amendment-1-2026-10--a-peer-retires-under-a-persons-grant)). It
> is never the only copy left, because the checkpoint carrying it stays.

> **2026-12 ([ADR-0232 Amendment 6](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-6-2026-12--the-catalogue-vouches-for-a-blob-at-a-peer)).**
> A second kind of key this machine does not list may be condemned at a peer:
> for a direct-ship set that names the peer and no local path, a blob the
> set's catalogue places something in and the keep-set does not keep. Such a
> set lists no blob its peer alone holds. A blob the catalogue knows nothing
> of is still kept.

Two residual costs, accepted and stated: restoring
a trimmed snapshot **from staging** is impossible and the restore plan says so
(`MissingObjects` names the files whose data lives only at destinations — the
destination replica is the restore path, which is the architecture); and a
**destination added after a trim** converges from subset staging, so it misses
the trimmed history until destination-aware verification (peer-protocol 04)
can seed it from a complete replica. **N archives mean N key derivations** on
a many-set hub, bounded by opening archives lazily.

> **Amended 2026-09 ([ADR-0075](0075-a-restore-reads-around-damage.md)).** The
> first residual cost is retired. A restore of the set's own archive reads the
> history staging trimmed from the set's destinations, record by record and
> verified as any other read, and the plan names a file among its missing
> objects only when no copy of the set holds what it needs. The destination
> replica is still the restore path for that history; the restore takes it
> without a person having to choose it.

## Consequences

**Positive.** Every destination copy is a full, self-verifying, independently
restorable repository — the recovery story is the existing recovery story, N
times. Fan-out reuses the proven replication planner rather than new publication
machinery. Per-destination divergence is confined to deletion, so the
"per-destination writer sequence" problem never exists. A corrupt archive
damages one set. The spoke side needs nothing: a responder already stores
replicas per source repository, so N set archives from one hub land as N replica
stores unmodified.

**Negative.** Cross-set dedup is gone (§6). The service's single
`RepositoryPath` becomes an archives root, which reshapes state-directory layout
and every test that assumed one repository. The recovery kit must enumerate a
set of archives rather than one. And "one writer per repository" (ADR-0028)
multiplies into one writer role per set archive, all held by the same process —
the rule is unchanged, its instances are counted differently.

> **Amended 2026-10.** The kit no longer enumerates anything: it was withdrawn
> ([ADR-0060](0060-the-passphrase-is-the-recovery-credential.md)), and a rebuilt machine discovers a destination's archives by their
> descriptors ([ADR-0061](0061-adopt-a-destinations-archives.md)).

**Neutral.** The repository format is untouched: no new object types, no reader
changes, no fixture movement. The peer protocol grows messages (roles,
termination, retention instructions) but its session and replication layers
carry over as-is.

## Alternatives considered

**One shared archive, per-destination replication filters.** Preserves
repository-wide dedup. Rejected for the Context's reason: destinations become
partial repositories that cannot verify, cannot be GC-marked, and cannot be
restored from without hub-side knowledge — surrendering the property that makes
a backup a backup. The filter machinery (snapshot-scoped closure computation on
every sync) would also be new, subtle, and load-bearing.

**Re-publish per destination.** Each destination an independent archive built by
running publication N times. Rejected: N gapless writer sequences to keep, N
times the seal cost, and N archives whose contents can lawfully diverge — which
of them is *the* backup? It also re-opens ADR-0011's rejected per-destination
snapshot objects at archive scale.

**Destination-side retention autonomy.** Let each spoke apply its own policy.
Rejected as impossible where it matters: a peer cannot read manifests, so it
cannot compute a keep-set; only the hub can plan. The spoke's authority is its
floor and its quota — what it promised and what it will hold — not the policy.

**Keep a mandatory local repository.** The status quo, minus the pain. Rejected
because it makes the friend's-machine-only user — the founding scenario of the
peer protocol — unconfigurable, and because "local" was never the point:
*off-domain and in-sync* is what protects data, and ADR-0018 already said so.

## Amendment 1 (2026-08) — the trim gate takes proof, and destinations must be provable

§6 said the trim removes what every entitled destination "verifiably holds",
and for a local-path replica that was a per-key probe. For a peer it was the
sync-ledger claim — a record of what the hub **sent**, never of what the
destination still has. Staging therefore deleted its last copy of a historic
data blob on a peer's say-so, and the verification stamps that
[peer-protocol 04](../../specifications/peer-protocol/04-verification.md)
produces were consulted nowhere in the retention engine.

Both bases now additionally require a verification proof covering the pass's
publication sequence. A local path keeps its per-key probe as well, because the
two establish different things: the probe says *this key is present*, the stamp
says *this destination holds real bytes*. Freshness needs no new configuration:
the last **successful** sync must itself have proven something, so a success
recorded after the last proof leaves the proof behind the state it would vouch
for, and it stops counting.

Two consequences worth stating plainly. A destination knowingly kept without
proof (FR-VER-006) never satisfies the gate, so staging keeps history for it
indefinitely — refusing to prove and authorising deletion are not both
available, and the disk cost of that choice belongs to whoever makes it. And
the deletion pass re-reads the ledger per candidate rather than treating a
ledger claim as monotonic: a synced sequence only advances, but a proof can be
withdrawn by a failure between planning and deleting.

Because that first consequence is a **standing** cost rather than a transient
one, the retention report names every destination that stalled the trim and
why: declared unprovable, unreachable right now, reachable but unproven, or
holding less than staging would drop. Only the reasons that clear on their own
say "right now"; a declared-unprovable destination is told the three ways out —
make it verifiable, remove it, or give it retention rules so it is not entitled
to the history at all. A bare held-back count was the shape an operator could
not act on. For the same reason the acknowledgement is refused outright on a
`local-path` destination: the hub reads a directory it owns to verify it, so
the excuse buys nothing measurable there and costs the trim its licence.

## Amendment 2 (2026-08) — a destination is never inside the sources

§5 declares destinations by name and lets a `local-path` destination be any
directory. Nothing stopped that directory being *inside a backup set's source
root* — a layout under which every backup captures its own archive and the
next capture re-captures the copies of the last, growing without bound. The
same circle exists for the service's own state directory and archives root
under a source root.

The guard (FR-DEST-011) refuses the layout **at the configuration
boundaries** — `upsert_backup_set` and `upsert_destination`, and as a live
defect in the editor's draft validation — naming both paths, with the file
untouched. Deliberately **not** on the configuration load path: load-path
validation re-runs on every property access, and a new refusal there would
stop an installation that already carries the layout from loading at all.
Such an installation keeps loading; the next edit of the offending set or
destination is what gets refused.

Two boundaries of the judgement, both stated rather than implied:

- **The carve-out.** A folder the set's own exclude rules provably fence off
  is not captured, so the layout is allowed — judged with the very rule
  evaluation the scanner walks under (`PathRuleSet.IsExcluded`, in the
  label-prefixed coordinates of ADR-0040), never a second opinion. Rules
  change independently of destinations, so the rule edit that stops
  excluding the folder re-enters the guard and is refused then.
- **Lexical only.** Containment is decided from the strings (the
  restore executor's separator-fenced prefix, case folded conservatively);
  a layout only a symlink makes circular is out of this guard's scope, and
  recorded as such rather than half-checked with disk reads the
  configuration paths are forbidden to make.

Alongside, the address rule is tightened one notch (FR-DEST-012): a relative
`local-path` declared at the boundary is resolved to absolute **at
declaration time** and the resolution said back to the declarer, and a
stored relative path that bypassed the boundary (a hand-edit) is refused by
the fan-out as `failed` — a defect needing a person — instead of being
resolved against the process working directory at copy time, which is how a
replica tree once appeared beside the service's logs while the intended
folder stayed empty.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-09 | Built (qualified) | A staging archive that turns out to be behind a destination — the whole machine restored from an older image — is healed from that destination by the fan-out pass ([ADR-0062 Amendment 2](0062-the-destination-is-the-rollback-witness.md#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09)): the closure of the snapshots it lacks copied back, blobs first, and never the historic data blobs §6's trim shed. `Agent/ServiceRuntime`; `Hosts.Tests/DirectoryRollbackTests` |
| 2026-08 | Accepted | Decided ahead of implementation, with the config, orchestration and retention slices to follow. Amends ADR-0009/0010/0011/0012/0018/0025/0027/0028/0029/0030 as recorded in each. |
| 2026-08 | Built | All eleven arc slices landed, the §6 staging trim included, plus the sync/retention operator verbs; the trim's convergence hazard is closed by the per-set gate of [ADR-0029 Amendment 2](0029-pipeline-and-service-concurrency.md#amendment-2-2026-08-the-transfer-lanes-premise-and-the-set-gate). |
| 2026-08 | Built (amended) | Amendment 1: destination verification ([peer-protocol 04](../../specifications/peer-protocol/04-verification.md)) is built and required, and the §6 trim gate now takes a proof rather than a claim for every destination kind. |
| 2026-08 | Built | Whether a destination is *fit* to be relied on — admission, capacity, shortfall detection and confirmation on a schedule — is settled separately by [ADR-0035](0035-destination-fitness.md), which builds on this record's topology rather than changing it. |
| 2026-08 | Built (amended) | Amendment 2: a `local-path` destination (or the service's own state/archives directory) at or under a source root is refused at the configuration boundaries unless the set's excludes provably fence it off (FR-DEST-011); relative destination paths are pinned absolute at declaration and refused by the fan-out when hand-edited in (FR-DEST-012). The free-space floor now measures the destination's own volume rather than the OS root on Unix. |
| 2026-08 | Superseded in part | [ADR-0046](0046-direct-to-destination-publication.md) removes the staging archive for direct-ship sets: §1 and §6 no longer apply there, §3's fan-out becomes the catch-up/seeding pump rather than the write path (the blockquotes at each section scope the change), and the capture-never-blocks property is consciously traded away (ADR-0046 §4). §2, §4 and §5 stand for both shapes; this record remains authoritative for unflagged sets until the `direct_ship` default flips. |
| 2026-09 | Built (amended) | §6's first residual cost retired by [ADR-0075](0075-a-restore-reads-around-damage.md): a restore of the set's own archive reads what staging trimmed from the set's destinations, and the plan counts a file missing only when no copy of the set holds it. `Agent/SetCopies`; `Hosts.Tests/RestoreReadAroundTests` |
| 2026-10 | Amended (§5) | `s3` is served ([ADR-0091](0091-an-s3-compatible-destination.md)): its address is in the configuration and its access key in the service's state directory; `azure-blob` and `dropbox` stay reserved |
| 2026-10 | Amended (§5) | `azure-blob` is served ([ADR-0093](0093-an-azure-blob-destination.md)): its address is in the configuration and its account key or shared access signature in the service's state directory; `dropbox` alone stays reserved |
| 2026-10 | Amended (§4) | A delete a destination refuses no longer fails the sync, and holds back every deeper phase that pass ([ADR-0171](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md)). `Replication/StoreToStoreCopier`; `Replication.Tests/ConvergeRefusalTests` |
| 2026-12 | Amended (§6) | A direct-ship set's applied retention ran §6's trim through the sink, whose delete reaches every destination, and took the historic blobs every destination proved it held from those destinations. `Retention/RetentionRunner` plans no trim for a set whose store is not a staging archive, and `Agent/ServiceCommandHandler` says which it is. Held by `Hosts.Tests/DirectShipTests` |
| 2026-12 | Amended (§6) | §6's trim removed by [ADR-0233 Amendment 13](0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed): no set stages, and a converted set's staging archive is kept whole as its seed until it is retired. `Retention/RetentionRunner`; `Hosts.Tests/RetentionApplyVerbTests` |
