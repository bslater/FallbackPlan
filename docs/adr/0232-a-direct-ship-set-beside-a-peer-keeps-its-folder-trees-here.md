# ADR-0232 — A direct-ship set beside a peer keeps its folder trees here, and retention reads them by location

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** FR-GC-005 (the report, which today says why such a set lets nothing go), FR-GC-006 (a retention pass deletes what no kept backup reaches), FR-DEST-021 (a set keeps a copy of each metadata blob it ships, today only where its stores are all it has), FR-DEST-004 (a sync's source holds the newest backup whole)
**Related:** [Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer), which this answers as its option (a); [ADR-0058](0058-peer-write-adapter.md) §9, the cost this removes; [ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendments 3 and 5, the copies this widens; [ADR-0068](0068-the-catalogue-directed-restore-read.md), the located read this gives retention; [ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) Amendment 1, whose check this keeps true; [ADR-0080](0080-a-person-deletes-a-snapshot.md) Amendment 1, the catalogue forgetting what retention deletes

**Built:** §5, by the deleted blob's state ([Amendment 1](#amendment-1-2026-12--5-is-built-by-the-blobs-state)): a blob a retention pass deletes is marked deleted in the set's catalogue, which no longer counts it among the blobs it locates anything in. §1 and §2 ([Amendment 2](#amendment-2-2026-12--1-and-2-are-built)): every direct-ship set that names no local path keeps a copy of each metadata blob it ships, of the folder trees its staging archive held when it is made direct-ship, and of each tree a run reads from a peer once it verifies. §3 and §4 for the pass here ([Amendment 3](#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here)): a retention pass reads each record where the catalogue says it is, through a view of the archive that finds a metadata blob kept here, and a backup whose trees are nowhere here stops it with a line that says so. A peer's keep-set reads by location too ([Amendment 4](#amendment-4-2026-12--a-peers-keep-set-reads-by-location)): the peer lets go of the snapshots its policy drops. Q32 answered as (a) ([Amendment 6](#amendment-6-2026-12--the-catalogue-vouches-for-a-blob-at-a-peer)): the peer also lets go of a blob the catalogue places something in and the keep-set does not keep, and keeps one the catalogue knows nothing of.

---

## Context

A retention pass marks what the backups it keeps still need. It reads their folder trees and file manifests through the set's archive, and for a direct-ship set the archive is the ship sink. Outside a run the sink reads a local path, and the stores of a set whose stores are all it has. It reads no peer, and no store beside a peer.

So a direct-ship set that names a peer and no local path cannot be walked. Every pass vetoes itself, "NO DELETION — protected closure would not walk", and the set keeps everything it ever backed up. Since 2026-12 the report says why ([ADR-0058](0058-peer-write-adapter.md) §9's note). [Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer) asked how such a set's retention should walk, and laid out three options. The owner chose (a).

Two findings from Q31 shape the decision:
- **Keeping the trees here is not enough on its own.** A scratch build kept a copy of each metadata blob for every set that names no local path, as a set of stores alone does, and the walk still failed. The retention reader loads blobs from a listing, and a kept copy is never listed ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 3: a listing says what the destinations hold).
- **ADR-0198 Amendment 1 follows.** It brings a store beside a peer current without the peer where the store holds every blob the catalogue locates any object in. The catalogue keeps a blob's locations after retention lets the blob go. So once retention lets anything go, no store holds every located blob, and the store waits for the peer again.

## Decision

### 1. Every direct-ship set that names no local path keeps a copy of each metadata blob it ships

[ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 3's rule, widened. It applied to a set whose stores are all it has; it now applies to every direct-ship set that names no local path, a peer among its destinations or not. Everything else in it stands:
- the copy is made once the blob has landed at a destination, and a data blob is never kept;
- a read of a metadata blob is answered from the copy first;
- whether a blob is held is still the destinations' to say, and a copy is never listed;
- a delete of a metadata blob removes the copy first, then the destinations' object.

A set with a local path is unchanged: it reads its trees there.

> **Built 2026-12 ([Amendment 2](#amendment-2-2026-12--1-and-2-are-built)).** The rule is read from the destinations the set names, at a run's start and outside one. A set made direct-ship from staging copies its staging archive's trees too, as ADR-0196 Amendment 4 has a set of stores alone do.

### 2. A tree read from a peer is kept once it verifies

[ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 5's rule, widened the same way. A run that builds on a folder tree it has no copy of reads the tree over the peer's retrieval session, as it does today, and keeps it once it verifies. So a set made direct-ship before this keeps the trees its runs write or read from then on.

> **Built 2026-12 ([Amendment 2](#amendment-2-2026-12--1-and-2-are-built)).** A run reads a tree it has no copy of from the first destination in it that holds it, the peer among them, and keeps it once the sweep's own check passes. Outside a run nothing reads the peer, so nothing is kept from it.

### 3. A retention pass reads a record where the catalogue says it is

The retention reader is handed the catalogue's location source, as a restore's reader is ([ADR-0068](0068-the-catalogue-directed-restore-read.md), NFR-PERF-009). It reads a record from the blob the catalogue names, through the set's archive, which answers a metadata blob from the copy here. A record the catalogue does not locate is read as today, from the listing.

The sweep is unchanged. What it condemns is still drawn from the listing, the destinations' word for what they hold.

> **Built 2026-12 for the pass here ([Amendment 3](#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here)).** A reader asks whether a blob is there before it reads from where a location names, and the archive answers that from the destinations alone. So the reader reads through a view of the archive that finds a metadata blob kept here. A peer's keep-set reads this way too ([Amendment 4](#amendment-4-2026-12--a-peers-keep-set-reads-by-location)), and keeps every blob the catalogue places a reached object in.

### 4. A backup whose trees are nowhere here still stops the pass

A backup kept from before §1 and §2 may name a tree with no copy here, at a peer alone. Its walk still fails, and the pass still vetoes itself and lets nothing go. The report's line beside it says so: the set keeps its folder trees here from this build on, and a backup it keeps whose trees were neither written nor read since is not yet walked. Once every backup the set keeps was written or read since, its retention walks.

> **Built 2026-12 ([Amendment 3](#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here)).** The line names the set's shape. It says the set keeps its folder trees here from this build on, and that a backup whose trees were neither written nor read here since is not walked until a backup that builds on them reads them, so the pass lets nothing go.

### 5. The catalogue forgets the locations in a blob retention deletes

When a retention pass deletes a blob, the catalogue forgets every location in it, as it forgets a snapshot the pass deletes ([ADR-0080](0080-a-person-deletes-a-snapshot.md) Amendment 1). [ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) Amendment 1's check, whether a store holds every blob the catalogue locates any object in, then asks only about blobs that still exist.

> **Built 2026-12 ([Amendment 1](#amendment-1-2026-12--5-is-built-by-the-blobs-state)).** The catalogue marks the blob deleted rather than removing its locations. A read already passes over a location in a blob known deleted, and the list of located blobs that ADR-0198 Amendment 1's check reads now leaves one out.

## Consequences

- **A direct-ship set beside a peer lets backups go.** Its retention walks the trees here, the sweep condemns what no kept backup reaches, and a peer converges on the hub's instruction as before.
- **The machine holds such a set's metadata blobs.** They are small beside its data, which stays at the destinations alone.
- **A set made direct-ship before this walks only once every backup it keeps was written or read since.** Until then it keeps everything, and says why.
- **A store beside a peer stays current without the peer** after retention has let blobs go, as ADR-0198 Amendment 1 meant.
- **ADR-0058 §9's fourth cost goes,** once §1 to §4 are built.

## Alternatives considered

- **(b) Let retention read the peer.** A pass would dial the peer's retrieval session and read the trees there. Nothing more would be kept on the machine, but a pass with the peer away would walk nothing, and every pass would cost a session and the trees' bytes over the peer's link. Not chosen.
- **(c) Leave it, and say so.** The set would keep everything for ever. Not chosen.
- **List the copies.** A copy listed would say a blob is held where only the machine holds it, and a catch-up copied from that listing would put back at a destination what it had dropped. Not chosen: §3 reads by location instead.

## Building it

1. **§5, the catalogue forgets a deleted blob's locations.** It stands alone, and holds for every set.
2. **§1 and §2, the copies.** Held by a peer-only set's backup leaving a copy of each metadata blob here, and a run that reads a tree from the peer keeping it.
3. **§3 and §4, the located read.** Held by `Hosts.Tests/DirectShipPeerTests`: a peer-only set's retention lets an expired backup go where today it lets nothing go, and the peer converges. The line [ADR-0058](0058-peer-write-adapter.md) §9's note added becomes §4's.

> **2026-12 ([Amendment 3](#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here)).** Step 3 is built for the pass here: the set lets expired backups go here, and its walk names no cause. The peer's convergence is held back to a step of its own. Its keep-set maps objects to blobs through the listing, which for this set outside a run names none.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--a-peers-keep-set-reads-by-location)).** The peer converges for its snapshots: its keep-set reads by location, and the peer lets go of the snapshots its policy drops. It keeps every blob it was sent. A peer drops only what this machine lists ([ADR-0034](0034-hub-and-spoke-destinations.md) §6), and whether the catalogue may vouch for a blob instead is [Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer).

## Amendment 1 (2026-12) — §5 is built by the blob's state

**Context.** §5 said the catalogue forgets every location in a blob retention deletes. The catalogue keeps no index of locations by blob ([ADR-0203](0203-the-catalogue-keeps-no-index-of-locations-by-blob.md)), so removing them would read every location it holds on each pass that deletes anything. It already keeps each blob's state, and a location in a blob known deleted serves no read ([specification 07 §3](../../specifications/repository-format/07-index.md#3-precedence), rule 3).

**Decision.** When a retention pass deletes a blob, the service marks the blob deleted in the set's catalogue. It does so in the same command that forgets the snapshots the pass deleted ([ADR-0080](0080-a-person-deletes-a-snapshot.md) Amendment 1). The blob's locations stay, as every other location does, and no longer count:
- a lookup passes over a location in a deleted blob, as it always has, and serves the one before it;
- the list of blobs the catalogue locates anything in leaves a deleted one out. That list is what [ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) Amendment 1's check reads, so the check asks only about blobs that still exist.

Which blobs went is the sweep's own word. A blob whose delete threw, was refused or reported nothing to delete is not marked. A catalogue rebuilt from a listing already marks deleted every blob no store holds, so a rebuild reaches the same answer.

**What it does not do.**
- **A pass cut between its sweep and the marking leaves the blobs unmarked,** as it leaves a deleted snapshot's row. A store beside a peer then waits for the peer again, as before this record, until the catalogue is rebuilt.
- **The catalogue does not shrink by the deleted blobs' locations.** They stay until the catalogue is rebuilt.

**Held by.**
- `Repository.Tests/CatalogueReachTests`: a blob marked deleted is not among the blobs the catalogue locates anything in, and one tombstoned still is.
- `Retention.Tests/RetentionCycleTests`: a full cycle's second pass names each blob it deleted once, as many as left the store.
- `Hosts.Tests/RetentionForgetsWhatItSweepsTests`: after a pass that deleted blobs, the set's catalogue locates objects in as many blobs as staging holds.

Before the change, the first and third failed: 3 located blobs where 2 were left, and 8 where staging held 5. The second did not compile. Each of four mutants was caught: leaving out the marking, leaving out the record of a deleted blob, and two changes to the query's filter.

## Amendment 2 (2026-12) — §1 and §2 are built

**Decision, as built.** Whether a set keeps its metadata blobs here is one rule: it names no local path among its destinations. Before, the rule was that it writes through its stores, so it named no peer either. The same rule now decides three things:
- **A run.** Its start reads the rule. A metadata blob that lands at a destination is kept here, and a tree the run has no copy of is read from the first destination in the run that holds it. That includes a peer over the run's session. The tree is kept once the sweep's own check passes.
- **Outside a run.** A metadata blob put through the archive outside a run, as compaction puts what it packs, is kept here by the same rule.
- **Made direct-ship from staging.** A set copies its staging archive's folder trees with its metadata at its first open, as [ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 4 had a set of stores alone do.

Nothing else in ADR-0196 Amendments 3 and 5 changes:
- a data blob is never kept;
- a copy is never listed;
- whether a blob is held is the destinations' to say;
- a delete removes the copy first.

A set beside a peer and a store keeps these copies beside the write-behind room's ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 8). The room's copies still go once the store has each blob.

**What it does not do.**
- **Keep a tree outside a run from a peer.** Outside a run the archive reads no peer, so a tree no run has read since stays at the peer alone. §4 is about such a backup.
- **Copy the trees of a set adopted from a peer.** Adoption copies a replica's trees only from a store ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 3). A set adopted from a peer keeps the trees its runs ship or read from then on.

**Held by.**
- `Hosts.Tests/DirectShipPeerTests`:
  - a set whose only destination is a peer keeps a copy of each metadata blob the peer took, and no data blob;
  - with no tree kept here, a backup that builds on the first backup's trees reads them from the peer and keeps each one, alongside those it ships;
  - a staging set beside a peer, made direct-ship, keeps every tree its staging archive holds;
  - a set beside a local path keeps none.
- `Hosts.Tests/StoreBesideAPeerTests`: a run beside a peer and a store keeps a copy of each metadata blob the peer took, and no data blob, in the set's metadata store.

The first three cases and the store case failed before the change: nothing was kept. The guard passed before and after.

Four of five mutants were caught:
- the run's flag taken from the old rule;
- a peer counted as a local path;
- every set keeping;
- the migration taking the old rule.

The fifth, the old rule outside a run, is equivalent. The rules differ only for a set that names a peer and no local path, and outside a run such a set's archive reads no destination, so nothing it puts lands and nothing it reads is found to keep.

## Amendment 3 (2026-12) — §3 and §4 are built for the pass here

**Decision, as built.** A retention pass, an expiry or a person's deletion, is handed two things:
- the catalogue's location source, which the reader asks before the blobs the listing loaded;
- for a direct-ship set, a view of the archive that finds a metadata blob kept here (`Agent/KeptMetadataFirstStore`).

The view is needed because a reader asks whether a blob is there before it reads a record from where a location names. The archive answers that from the destinations alone ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 3), and outside a run a set beside a peer has none to ask. The view is the reader's alone. It reads; it writes and deletes nothing. The listing, the survey, what the sweep condemns and every probe of whether a blob is held still go to the archive.

Where the walk fails for a set that names a peer and no local path, the report's line is §4's. It names the set's shape and says the set keeps its folder trees here from this build on. It says a backup whose trees were neither written nor read here since is not walked until a backup that builds on them reads them, so the pass lets nothing go. It cites no open question.

**What it does not do.**
- **Converge the peer.** A destination's keep-set marks its closure with a reader of its own, then keeps each blob the listing loaded that holds a reachable record. For a set beside a peer, outside a run the listing loads none. Given only the location source, that walk would succeed and keep no blob: every blob at the peer would be dropped. So the keep-set reads the listing alone, as before. Its walk fails, and the peer is sent a whole copy and keeps everything. A notice says the keep-set's closure would not walk. The next slice maps each reachable object to every blob the catalogue locates it in, and refuses where one has no location.
- **Let blobs go here.** For such a set the listing names no blob outside a run, so the sweep condemns snapshots and no blob. Its data is at the peer alone.

**Held by** `Hosts.Tests/DirectShipPeerTests`:
- after one backup, a dry run walks and names no cause;
- with the trees kept here removed, the walk fails and the line says they were neither written nor read here since, and cites no open question;
- three backups of one day under a daily policy, two passes and a backup between: two snapshots remain here, and the peer still holds every one the set kept;
- a person's deletion of the older of two backups walks and names no cause.

All four failed before the change. The first, third and fourth failed on the walk, the second on the line.

Nine mutants were run against `Hosts.Tests/DirectShipPeerTests`, and all nine were caught:
- the runner without the location source;
- the runner reading through the archive;
- the view never finding a kept blob;
- the view replaced by the archive;
- each of the two callers without the location source, and each without the view;
- the report's old line.

The deletion's two were caught by the fourth test alone.

## Amendment 4 (2026-12) — a peer's keep-set reads by location

**Decision, as built.** A peer's keep-set for a direct-ship set is drawn from the set's catalogue (`Agent/FanOut`, `Retention/DestinationConvergence`):
- its walk reads each record where the catalogue says it is, through Amendment 3's view of the archive;
- it keeps every blob a live location of a reached object names (`Repository.Catalogue/Catalogue`), each copy and not only the one a read would take, as a data blob and as a metadata blob, since a location names no class;
- a reached object the catalogue places nowhere takes the whole copy, with a reason and a notice of its own.

A staging set's keep-set is unchanged: its archive lists all it holds. The keep-set still keeps every blob the listing names.

**What it does not do.**
- **Let blobs go at the peer.** A peer drops a key only where this machine lists it ([ADR-0034](0034-hub-and-spoke-destinations.md) §6). A key only the peer holds may be the one copy left of something trimmed here, and nothing computed here can vouch for it. Outside a run this set lists no blob, so the peer lets go of the snapshots its policy drops and keeps every blob it was sent. The data an expired backup alone held stays at the peer. Whether the catalogue may vouch for a blob it locates is a decision about deleting what may be the only copy, and it is [Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer).

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--the-catalogue-vouches-for-a-blob-at-a-peer)).** Q32 is answered as (a): the peer also lets go of a blob the catalogue places something in and the keep-set does not keep.

**Held by:**
- `Repository.Tests/CatalogueReachTests`: every live location of an object is named, a blob known deleted left out, and none for an object nothing places;
- `Retention.Tests/DestinationConvergenceTests`: a keep-set given every location keeps each blob a reached object is placed in, beside every blob listed, and no blob nothing places a reached object in. One reached object placed nowhere takes the whole copy, though one asked about before it was placed;
- `Hosts.Tests/DirectShipPeerTests`: a peer-only set, three backups of one day under a daily policy, two passes and a backup between. The peer lets go of the two older backups, holds no snapshot the set let go, keeps every blob it was sent, and every backup it keeps restores from it.

The first two failed to compile before the change. The third failed on the peer, which still held the two backups the set let go: its walk failed, and it was sent a whole copy.

Eleven mutants were run, and ten were caught:
- the keep-set ignoring every location;
- an object placed nowhere refusing nothing;
- keeping no metadata blob, or no data blob, by location;
- the keep-set reading through the archive, or without the location source, caught by the host test alone;
- the fan-out without the location source, or without the view;
- the catalogue counting a deleted blob's location, or naming only the first.

The eleventh, the fan-out not passing every location, is equivalent today. Without it the keep-set names no blob by location, and the peer drops only keys this machine lists, which for this set is no blob, so nothing at the peer changes. It would matter the moment the catalogue vouched for a blob ([Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer)), and a test of that would hold it.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--a-reached-object-placed-nowhere-is-held-end-to-end)).** It was not equivalent. Without every location the keep-set never takes the whole copy for an object placed nowhere, so a catalogue that has lost where file content is lets the peer converge on it. A test of exactly that now holds it.

## Amendment 5 (2026-12) — a reached object placed nowhere is held end to end

**What changed.** Nothing in the product. Amendment 4's refusal, a keep-set that reaches an object the catalogue places nowhere takes the whole copy, was held by a unit test of the keep-set alone. Its wiring through the fan-out and the notice's wording were held by nothing.

**Held by** `Hosts.Tests/DirectShipPeerTests`: a peer-only set, two backups of one day under a daily policy. The catalogue then forgets every location it holds in a data blob, so the trees still walk but the file content they reach is placed nowhere. A granted apply sends the peer a whole copy: it still holds both backups. The notice for the peer says it received a whole copy, and that the keep-set reaches an object the catalogue places in no blob.

Three mutants were caught by it:
- the notice without a reason of its own for an object placed nowhere;
- the keep-set refusing nothing for an object placed nowhere;
- the fan-out passing no locations. This is Amendment 4's eleventh mutant, recorded there as equivalent. It was not: without every location, the keep-set never refuses, and a catalogue that has lost where file content is lets the peer converge on it.

## Amendment 6 (2026-12) — the catalogue vouches for a blob at a peer

[Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer) is answered as its option (a). The maintainer chose it.

**Decision, as built.** For a direct-ship set that names a peer and no local path, the peer also lets go of a blob the set's catalogue places something in and the keep-set does not keep (`Agent/FanOut`, `Agent/ReplicationInitiator`, `Repository.Catalogue/Catalogue`):
- the catalogue names each blob it places something in and does not know deleted, once, with the store key recorded for it, or none where none is and the key derives from the blob;
- the fan-out reads them before the keep-set, so a blob a backup lands after that read is not vouched for, and the keep-set never judges less than is vouched for;
- each is vouched for under both classes' keys, as the keep-set keeps a location's blob, since a location names no class and a blob is held under one key or the other;
- the drop half names a key the peer declared where this machine lists it or the catalogue vouches for it, and the keep-set does not keep it. Only a blob key may be vouched for.

> **2026-12 ([ADR-0233 Amendment 1](0233-every-set-ships-straight-to-its-destinations.md#amendment-1-2026-12--1-is-built)).** A pass that dropped a vouched-for blob then proved the peer from the keys it declared before the push, that blob among them, and found it unproven. A person's deletion at a peer-only set failed to converge for it, and the peer counted as failed. The read-back now samples only what the peer still holds once its drops are instructed (`Agent/ReplicationInitiator`). `Hosts.Tests/PeerSnapshotDeletionTests` found it, once the peer-site tests shipped straight to the peer.

Nothing else is dropped that was not before. A pass whose inventory says this machine rolled back, a push with no grant, and a keep-set that takes the whole copy instruct no drop at all. A blob the catalogue knows nothing of, written by another machine or not yet projected, is not vouched for and stays. A set with a local path is unchanged: what a run lands there, that path lists.

Q32 named the risk: a blob whose contents the catalogue knows only in part. An object the peer holds only in one blob, which the catalogue places only in another the peer lacks, would go with the first. The writer records a blob's entries in the delta that seals it, and no location is removed once recorded, so the catalogue knows all of a blob's records or none of them. Every blob it vouches for is one whose every record it places, and the keep-set keeps a blob wherever a reached record is placed.

**What it does not do.**
- **Vouch for a blob the catalogue knows deleted.** This machine lists no blob of such a set, not even the metadata blobs it keeps a copy of, since the sink lists blobs only where a local path or a store holds them. So the catalogue vouches for those too, and the peer lets an expired backup's trees go in the pass that drops its snapshot, before the grace a pass here waits out. A blob a pass here has already deleted is no longer located, and a peer that missed every pass between holds it still.
- **Read a blob before it drops it.** Option (c) would have the peer drop a blob only once its footer showed nothing reached. The catalogue's word stands instead.
- **Vouch for a set with a local path.** Its local path lists what a run lands there, and the decision is for a set that lists no blob its peer alone holds.

**Held by:**
- `Repository.Tests/CatalogueReachTests`: each blob the catalogue places something in is named once, with the store key on record for it, or none where none is or only a placeholder row is; a blob known deleted, and one nothing is placed in, are not named;
- `Hosts.Tests/DirectShipPeerTests`: a peer-only set, three backups of one day under a daily policy, two granted passes and a backup between. The peer lets go of the data only the second backup held, holds no snapshot the set let go, and every backup it keeps restores from it. Where the catalogue forgets that data, the peer keeps it.

The first failed to compile before the change. The second failed on the peer, which still held the second backup's data. The guard passed before the change, as it must after.

Twelve mutants were run, and nine were caught:
- the drop half ignoring what the catalogue vouches for; naming a key only where it is both listed and vouched for, caught by both host tests;
- the fan-out vouching for every blob, caught by the guard alone;
- the scope turned round, so a peer-only set vouches for nothing;
- no data key vouched for; no metadata key vouched for, caught by the peer letting the second backup's trees go;
- the fan-out passing nothing;
- the catalogue naming a blob known deleted, or taking a placeholder's id for a store key.

Three survived, each for a stated reason:
- the drop half asking only of a blob key. The catalogue vouches for blob keys alone, so the guard can change nothing today; it keeps a later filter from naming anything else.
- vouching for a set with a local path too. That path lists what a run lands there, so the scope is the decision's and no test tells the two apart.
- deriving every key rather than taking the one recorded. The writer records the key it derives, so the two agree wherever a blob was written here.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Noted (fix) | After a pass drops a blob the catalogue vouched for, the read-back samples only what the peer still holds: it had sampled the keys the peer declared before the push, so a person's deletion at a peer-only set failed its proof and did not converge (`Agent/ReplicationInitiator`). Found by `Hosts.Tests/PeerSnapshotDeletionTests` under [ADR-0233 Amendment 1](0233-every-set-ships-straight-to-its-destinations.md#amendment-1-2026-12--1-is-built). |
| 2026-12 | Accepted (built) | [Amendment 6](#amendment-6-2026-12--the-catalogue-vouches-for-a-blob-at-a-peer): [Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer) answered as (a). For a direct-ship set that names a peer and no local path, the peer also lets go of a blob the catalogue places something in and the keep-set does not keep (`Agent/FanOut`, `Agent/ReplicationInitiator`, `Repository.Catalogue/Catalogue`); a blob the catalogue knows nothing of stays. Held by `Repository.Tests/CatalogueReachTests` and `Hosts.Tests/DirectShipPeerTests`. Every section is built. |
| 2026-12 | Accepted (specified only) | Q31 answered as (a). Nothing built yet. |
| 2026-12 | Accepted (partly built) | [Amendment 1](#amendment-1-2026-12--5-is-built-by-the-blobs-state): §5 is built by the blob's state. A blob a retention pass deletes is marked deleted in the set's catalogue (`Retention/StagingSweep`, `Agent/ServiceCommandHandler`), and the list of located blobs leaves it out (`Repository.Catalogue/Catalogue`). Held by `Repository.Tests/CatalogueReachTests`, `Retention.Tests/RetentionCycleTests` and `Hosts.Tests/RetentionForgetsWhatItSweepsTests`. §1 to §4 are next. |
| 2026-12 | Accepted (partly built) | [Amendment 2](#amendment-2-2026-12--1-and-2-are-built): §1 and §2 are built. A set keeps its metadata blobs here where it names no local path (`Agent/DestinationShipSink`), at a run, outside one and when made direct-ship from staging (`Agent/ServiceRuntime`), and a run keeps a tree it reads from a peer once it verifies. Held by `Hosts.Tests/DirectShipPeerTests` and `Hosts.Tests/StoreBesideAPeerTests`. §3 and §4 are next. |
| 2026-12 | Accepted (partly built) | [Amendment 5](#amendment-5-2026-12--a-reached-object-placed-nowhere-is-held-end-to-end): Amendment 4's refusal for a reached object placed nowhere is held end to end, with its notice, by `Hosts.Tests/DirectShipPeerTests`; the mutant Amendment 4 called equivalent is caught. No change to the product. |
| 2026-12 | Accepted (partly built) | [Amendment 4](#amendment-4-2026-12--a-peers-keep-set-reads-by-location): a peer's keep-set reads by location (`Retention/DestinationConvergence`, `Agent/FanOut`, `Repository.Catalogue/Catalogue`). The peer lets go of the snapshots its policy drops and keeps every blob it was sent; whether the catalogue may vouch for a blob is [Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer). Held by `Hosts.Tests/DirectShipPeerTests`, `Retention.Tests/DestinationConvergenceTests`, `Repository.Tests/CatalogueReachTests`. |
| 2026-12 | Accepted (partly built) | [Amendment 3](#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here): §3 and §4 are built for the pass here. A retention pass reads by the catalogue's locations through a view of the archive that finds a metadata blob kept here (`Retention/RetentionRunner`, `Agent/KeptMetadataFirstStore`), and the report's line is §4's (`Agent/ServiceCommandHandler`). A destination's keep-set still reads the listing alone, so a peer keeps a whole copy; mapping its closure by location is next. Held by `Hosts.Tests/DirectShipPeerTests`. |
