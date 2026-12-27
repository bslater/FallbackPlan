# ADR-0244 — A sync sends eight puts of a phase at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-REP-003 (a pass that stops leaves a lagging but valid replica, and the next goes on from what the destination holds), NFR-PERF-016 (a pass still lists each store once a side and puts only what it carries) and NFR-PERF-001 (the puts held at once hold no more listed bytes than the largest blob)
**Related:** [ADR-0012 Amendment 2](0012-storage-provider-contract.md#amendment-2-2026-08--the-contract-is-also-the-fan-out-seam) (the copy order a sync keeps), [ADR-0056](0056-incremental-reconciliation.md) (what a pass lists), [ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md) (the window the puts are sent through, and its byte budget since [Amendment 5](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object)), [ADR-0198 Amendment 3](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-3-2026-11--a-copy-that-leaves-a-destination-short-sends-it-no-record-of-that-backup) (a record held back is asked about once every blob has been offered), [architecture 09 §1.1](../architecture/09-replication-and-peers.md#11-what-a-pass-costs)

> **Amendment 1 (2026-12):** a convergence's drop half deletes eight objects of a phase at a time as well. See [Amendment 1](#amendment-1-2026-12--a-convergence-deletes-eight-objects-of-a-phase-at-a-time).

> **Amendment 2 (2026-12):** a copy-back, which heals a set's metadata store from a destination and adopts an archive, puts eight objects of a phase at a time too. See [Amendment 2](#amendment-2-2026-12--a-copy-back-puts-eight-objects-of-a-phase-at-a-time).

**Built:**
- The window: `Storage.Abstractions/ListingReadAhead` fetches with a byte budget, for a fetch that holds its whole object.
- The copier: `Replication/StoreToStoreCopier`.
  - A copy's push half and a convergence's send up to eight puts of a phase at once, within the largest blob's length of listed bytes.
  - Each answer is counted and told in listing order.
  - A phase's puts are all answered before the next phase is listed.
- The tests: `Replication.Tests/CopierPutAheadTests`.
  - A copy and a convergence each hold eight puts at once through a store with a round trip.
  - No put of a later phase is sent until every put of the earlier phases is answered.
  - A put answered last is told in its place.
  - The puts hold no more listed bytes than the largest blob, and one listed larger is sent alone.
  - A put that fails, and a pass that is cancelled, leave no put running, and a cancelled pass sends no further put.
- `Storage.ContractTests/ListingReadAheadTests` holds a fetch to the byte budget it is given.
- Since Amendment 1, the drop half: `Replication/StoreToStoreCopier` sends up to eight deletes of a phase at once, counts and logs each answer in listing order, and lists the next phase down only once every delete of the one above is answered. Held by `Replication.Tests/CopierDeleteAheadTests`.
- Since Amendment 2, the copy-back: `Agent/ServiceRuntime` sends up to eight puts of a phase at once, within the same 512 MiB of listed bytes, and sends the next phase only once every put of the one before is answered. Held by `Hosts.Tests/CopyBackAheadTests`.

---

## Context

A sync carries what a local path or an object store lacks, phase by phase: the repository's descriptor, then the blobs, then the journal, the index and the rest, and the snapshots last ([ADR-0012 Amendment 2](0012-storage-provider-contract.md#amendment-2-2026-08--the-contract-is-also-the-fan-out-seam)). Within a phase it put each object the destination lacked, and waited for the answer before it looked at the next. To an object store, or to a path behind a slow link, each put is at least one round trip. So a pass waited out a round trip for every object it carried: a destination's first sync of a repository's thousands of objects, and a catch-up after an outage, cost the round trip times the object count, on top of the bytes.

The reads of a listing fetch eight at a time through the window [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) and [ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md) built, and a delta retirer deletes eight at a time ([ADR-0242 Amendment 6](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time)). The sync's puts still went one at a time.

What the copy order guarantees is about phases, not about the order inside one. A snapshot's presence at the destination means everything it references arrived because snapshots are the last phase. The copier's own documentation says that within a phase the order carries no meaning. Nothing reads which keys of a phase a stopped pass left behind: the next pass lists each phase whole and puts whatever the destination lacks ([ADR-0056](0056-incremental-reconciliation.md)).

## Decision

1. **Eight puts of a phase at a time.** Each push half sends a phase's puts through `ListingReadAhead`, eight at once, as the reads of a listing are fetched.
2. **A phase ends when its puts are answered.** The next phase is listed only once every put of the one before is answered. So a snapshot is still sent only once everything it references is held, and a record the sync holds back is still asked about once every blob has been offered ([ADR-0198 Amendment 3](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-3-2026-11--a-copy-that-leaves-a-destination-short-sends-it-no-record-of-that-backup)).
3. **No more listed bytes than the largest blob.** The puts held at once hold no more than 512 MiB of listed bytes between them, the largest a blob may be, and one listed larger is sent with nothing beside it. This is the window's byte budget ([ADR-0242 Amendment 5](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object)) at the blob limit rather than the metadata limit, because a put carries data blobs. An S3 or Azure store spools a source it cannot seek to disk while it hashes it. Under this budget it spools no more at once than the one largest put did.
4. **Answers in listing order.** Each put's answer is counted, logged and told to the caller in the order the source listed it, as before. A key the destination already holds is counted and told as it is listed, ahead of the answers still awaited.
5. **A pass that stops leaves no put running.** A put that fails fails the pass once the puts listed before it are answered, and a cancelled pass sends no further put. Either way the pass returns only once every put it sent is answered, so none lands after the caller is told the pass is over.

## Consequences

- Through a 30 ms round trip, a first copy of 64 objects takes 380 to 413 ms, where it took 2 189 to 2 224 ms, measured twice. The objects were 40 blobs, 16 journal records and 8 snapshots. A convergence of the same takes 374 to 382 ms, where it took 2 170 to 2 192 ms. A phase costs a round trip for every eight of its objects rather than for each one.
- A phase of data blobs at a local path's 64 MiB target sends about eight at once, and one at an object store's 128 MiB target about four ([architecture 02 §5.1](../architecture/02-repository-format.md#51-purpose-and-sizing)). Metadata objects and journal records are small, so they go eight at a time.
- A pass that stops part way through a phase can leave gaps among that phase's objects rather than a prefix of them. Nothing reads the order inside a phase. The next pass lists the phase whole and fills them, and a later phase is not begun.
- A pass that fails may land up to seven of the puts it sent beside the one that failed. They are not in the pass's figures, and the next pass finds them held.
- A destination is asked to take eight puts at once. A local path, an S3 bucket and an Azure container each take concurrent puts of distinct keys. A source read over a peer's retrieval session answers one request at a time, so eight puts reading from it take their turns on the session.
- A background sync's pace is shared by its puts, so eight at once move no more bytes a second than the destination's limit allows ([ADR-0074](0074-background-byte-rate-limits.md)).

## Alternatives considered

- **Send puts across phases too, holding back only the snapshots.** It would save the wait at the end of each phase, about a round trip a phase. It would also let a destination hold journal and index records whose blobs had not all arrived. The order is what makes an interrupted destination a replica rather than debris.
- **Hold the puts to the metadata budget.** The largest blob is thirty-two times the largest metadata object. Every data blob at either target is larger than 16 MiB, so each would be sent alone, and the phase that carries the most bytes would gain nothing.
- **A different width for puts.** Eight is the width every walk of a listing uses. On a long round trip a wider window would save more, but it would ask more of the destination and the link at once. A pass that carries large blobs is bounded by its bytes, not its round trips, and the byte budget already narrows it there.

## What remains

- A convergence's drop half still deletes one object at a time, in reverse phase order.

  > **2026-12, later.** It deletes eight objects of a phase at a time since [Amendment 1](#amendment-1-2026-12--a-convergence-deletes-eight-objects-of-a-phase-at-a-time).

- A sync to a peer runs the peer exchange ([peer-protocol 03](../../specifications/peer-protocol/03-replication.md)), not this copier, and is not changed here.
- A copy-back, the same order run from a destination into a set's metadata store ([ADR-0062](0062-the-destination-is-the-rollback-witness.md) §3), still puts one object at a time.

  > **2026-12, latest.** It puts eight objects of a phase at a time since [Amendment 2](#amendment-2-2026-12--a-copy-back-puts-eight-objects-of-a-phase-at-a-time).

---

## Amendment 1 (2026-12) — a convergence deletes eight objects of a phase at a time

**Context.** What remained above: a convergence's drop half deleted each object its policy released, and waited for the answer before it looked at the next. A retention change that released a year of snapshots, and the blobs only they reached, cost a round trip for every object let go.

The drop half's order is the push half's reversed, snapshots first and blobs last. So a destination stopped part way through a convergence lists no snapshot whose objects are gone ([ADR-0012 Amendment 2](0012-storage-provider-contract.md#amendment-2-2026-08--the-contract-is-also-the-fan-out-seam)). A refused delete holds back every phase beneath it in that pass, so the replica still restores every snapshot it lists ([ADR-0171](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md), FR-GC-006). Both rules are about phases, as the push half's order is.

**Decision.**

1. **Eight deletes of a phase at a time.** The drop half sends a phase's deletes through `ListingReadAhead`, eight at once. A delete carries no bytes, so the window holds them to the count alone.
2. **A phase ends when its deletes are answered.** The next phase down is listed only once every delete of the one above is answered. So a refusal is known before anything beneath it is listed, and it still holds back every phase beneath it, however late in its phase it is answered.
3. **Answers in listing order.** Each delete's answer is counted and logged in the order the destination listed the object, as before. A spare, and a key held back beneath a refusal, are counted as they are listed. Where a delete is refused, or answered with nothing found, the length the destination still holds is read as part of that delete.
4. **A pass that stops leaves no delete running.** A delete that fails for any reason but a refusal fails the pass once the deletes listed before it are answered. A cancelled pass sends no further delete. Either way the pass returns only once every delete it sent is answered.

**Consequences.**

- Through a 30 ms round trip, a convergence that lets go 64 objects takes 449 to 498 ms, where it took 2 253 to 2 286 ms, measured twice. The objects were 8 snapshots, 16 index deltas and 40 blobs.
- A pass that stops part way through a phase can leave gaps among what it meant to delete there, rather than a run of it. What the phase still holds is reached by nothing a phase above still lists, because those went first. The next pass lists the phase again and deletes the rest.
- A pass whose delete fails may complete up to seven deletes it sent beside it. They are not in the pass's figures, and the next pass does not list them.
- A destination is asked to take eight deletes at once. A local path, an S3 bucket and an Azure container each take concurrent deletes of distinct keys.

**Tests.** `Replication.Tests/CopierDeleteAheadTests`:

- A convergence holds eight deletes at once through a store with a round trip.
- No delete of an earlier phase is sent until every delete of the later phases is answered.
- A refusal answered last in its phase still holds back every phase beneath it.
- Refusals answered out of order are logged in listing order.
- A delete that fails leaves none running and drops nothing beneath.
- A cancelled convergence sends no further delete and leaves none running.

## Amendment 2 (2026-12) — a copy-back puts eight objects of a phase at a time

**Context.** A copy-back copies what a destination holds and a set's metadata store lacks. It heals a set's metadata store from the destination that witnessed a rollback ([ADR-0062](0062-the-destination-is-the-rollback-witness.md) §3). Adopting an archive ([ADR-0061](0061-adopt-a-destinations-archives.md)) and migrating staging ([ADR-0046](0046-direct-to-destination-publication.md)) run the same copy from other sources. It keeps this copier's order: the descriptor, the blobs it admits, the journal, the index, everything else, and the snapshots last. So an interrupted copy-back leaves no snapshot in place without what it references (FR-GC-009).

Within a phase it put each object and waited for the answer before it looked at the next. Through a destination with a round trip, healing a set or adopting an archive waited out one round trip for every journal record, index object and snapshot the destination held.

**Decision.**

1. **Eight puts of a phase at a time.** A copy-back sends a phase's puts through `ListingReadAhead`, eight at once, within the copier's 512 MiB of listed bytes. Adoption from an object store admits a set's folder-tree blobs, which are blobs.
2. **A phase ends when its puts are answered.** The next phase is sent only once every put of the one before is answered. When a delta in the index phase is found retired, the checkpoints listed again after it are copied the same way, before the next phase.
3. **What is counted is unchanged.** A put that creates an object counts it and its listed length. A key the metadata store already holds is not counted.
4. **A copy-back that stops leaves no put running.** An object gone when read, other than a retired delta, still fails the copy-back. It fails once the puts listed before it are answered. A cancelled copy-back sends no further put. Either way it returns only once every put it sent is answered.

**Consequences.**

- Through a 30 ms round trip at the destination, a copy-back of 64 objects takes 326 to 341 ms, where it took 2 082 to 2 109 ms. Each figure was measured three times. The objects were the descriptor, 24 journal records, 24 index deltas, 7 hints and 8 snapshots, of 4 KiB each.
- A copy-back that stops part way through a phase can leave gaps among that phase's objects rather than a prefix of them. Every put is if-absent. The next copy-back lists the destination whole and fills the gaps, and a later phase is not begun.
- A copy-back that fails may land up to seven puts it sent beside the one that failed. They are not in its figures, and the next copy-back finds them held.
- The metadata store is a local path, which takes concurrent puts of distinct keys.

**Tests.** `Hosts.Tests/CopyBackAheadTests`:

- A copy-back holds eight puts at once.
- No put of a later phase is sent until every put of the earlier phases is answered.
- The puts hold no more than 512 MiB of listed bytes, so two listed at 200 MiB go together and a third waits.
- What the metadata store holds is not counted.
- An object gone when read fails the copy-back with no put left running and no later phase sent.
- A cancelled copy-back leaves no put running and sends no later phase.

Before the change, the first and third were red. Four mutants each turn at least one red:

| Mutant | Tests red |
|---|---|
| one put at a time | 2 |
| no byte budget | 1 |
| every phase sent through one window | 1 |
| every answer counted | 1 |

The existing copy-back tests in `Hosts.Tests/DeltaRetirementServiceTests` still pass: a delta retired under the copy is skipped and the checkpoint published since is copied, and any other object that vanishes fails it.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A copy's and a convergence's push halves send up to eight puts of a phase at once through `Storage.Abstractions/ListingReadAhead`, within 512 MiB of listed bytes, count and tell each answer in listing order, and finish a phase's puts before the next phase is listed; held by `Replication.Tests/CopierPutAheadTests` |
| 2026-12 | Amendment 1 | A convergence's drop half sends up to eight deletes of a phase at once through `Storage.Abstractions/ListingReadAhead`, counts and logs each answer in listing order, and lists the next phase down only once every delete above is answered, so a refusal still holds back every phase beneath it; held by `Replication.Tests/CopierDeleteAheadTests` |
| 2026-12 | Amendment 2 | A copy-back sends up to eight puts of a phase at once through `Storage.Abstractions/ListingReadAhead`, within 512 MiB of listed bytes, and sends the next phase only once every put of the one before is answered; through a 30 ms round trip, 64 objects in 326 to 341 ms rather than 2 082 to 2 109 ms; held by `Hosts.Tests/CopyBackAheadTests` |
