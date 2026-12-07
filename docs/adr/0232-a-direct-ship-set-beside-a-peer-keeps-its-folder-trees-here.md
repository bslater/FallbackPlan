# ADR-0232 — A direct-ship set beside a peer keeps its folder trees here, and retention reads them by location

**Status:** Accepted (partly built)
**Date:** 2026-12
**Requirements:** FR-GC-005 (the report, which today says why such a set lets nothing go), FR-GC-006 (a retention pass deletes what no kept backup reaches), FR-DEST-021 (a set keeps a copy of each metadata blob it ships, today only where its stores are all it has), FR-DEST-004 (a sync's source holds the newest backup whole)
**Related:** [Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer), which this answers as its option (a); [ADR-0058](0058-peer-write-adapter.md) §9, the cost this removes; [ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendments 3 and 5, the copies this widens; [ADR-0068](0068-the-catalogue-directed-restore-read.md), the located read this gives retention; [ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) Amendment 1, whose check this keeps true; [ADR-0080](0080-a-person-deletes-a-snapshot.md) Amendment 1, the catalogue forgetting what retention deletes

**Built:** §5, by the deleted blob's state ([Amendment 1](#amendment-1-2026-12--5-is-built-by-the-blobs-state)): a blob a retention pass deletes is marked deleted in the set's catalogue, which no longer counts it among the blobs it locates anything in. §1 to §4 are not built; [Building it](#building-it) orders them.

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

### 2. A tree read from a peer is kept once it verifies

[ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 5's rule, widened the same way. A run that builds on a folder tree it has no copy of reads the tree over the peer's retrieval session, as it does today, and keeps it once it verifies. So a set made direct-ship before this keeps the trees its runs write or read from then on.

### 3. A retention pass reads a record where the catalogue says it is

The retention reader is handed the catalogue's location source, as a restore's reader is ([ADR-0068](0068-the-catalogue-directed-restore-read.md), NFR-PERF-009). It reads a record from the blob the catalogue names, through the set's archive, which answers a metadata blob from the copy here. A record the catalogue does not locate is read as today, from the listing.

The sweep is unchanged. What it condemns is still drawn from the listing, the destinations' word for what they hold.

### 4. A backup whose trees are nowhere here still stops the pass

A backup kept from before §1 and §2 may name a tree with no copy here, at a peer alone. Its walk still fails, and the pass still vetoes itself and lets nothing go. The report's line beside it says so: the set keeps its folder trees here from this build on, and a backup it keeps whose trees were neither written nor read since is not yet walked. Once every backup the set keeps was written or read since, its retention walks.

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

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (specified only) | Q31 answered as (a). Nothing built yet. |
| 2026-12 | Accepted (partly built) | [Amendment 1](#amendment-1-2026-12--5-is-built-by-the-blobs-state): §5 is built by the blob's state. A blob a retention pass deletes is marked deleted in the set's catalogue (`Retention/StagingSweep`, `Agent/ServiceCommandHandler`), and the list of located blobs leaves it out (`Repository.Catalogue/Catalogue`). Held by `Repository.Tests/CatalogueReachTests`, `Retention.Tests/RetentionCycleTests` and `Hosts.Tests/RetentionForgetsWhatItSweepsTests`. §1 to §4 are next. |
