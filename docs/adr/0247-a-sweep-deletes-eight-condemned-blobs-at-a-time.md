# ADR-0247 — A sweep deletes eight condemned blobs at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-GC-006 (a blob is deleted only after its tombstone, its grace and its revalidation, and a snapshot whose delete failed still holds back the blobs it reaches), keeps FR-GC-003 (beside a backup in flight no blob is deleted)
**Related:** [ADR-0009 Amendment 8](0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names) (snapshots before blobs, and a refused snapshot's hold), [ADR-0046](0046-direct-to-destination-publication.md) (the ship sink a sweep's deletes go through), [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) (the window), [ADR-0242 Amendment 6](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time) and [ADR-0244 Amendment 1](0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-1-2026-12--a-convergence-deletes-eight-objects-of-a-phase-at-a-time) (the other deletes sent eight at a time), [specification 11 §3.2](../../specifications/repository-format/11-lifecycle-objects.md#32-what-a-collector-must-do-before-deleting) (what a collector must do before deleting)

**Built:**
- The sweep: `Retention/StagingSweep`. Its blob half judges up to eight condemned blobs at once, each probed and then deleted, and tells what each found in the order its tombstone was listed. The snapshot half before it, and its read of every tombstone, are unchanged.
- The tests: `Retention.Tests/SweepDeleteAheadTests`.
  - Through a store that holds each blob delete, a sweep holds eight at once, and every blob it sent a delete for goes.
  - Blob deletes the store refuses, answered later the earlier each was asked, are named in the order their tombstones are listed, and each counts once as deferred.
  - A sweep cancelled while its first delete is held throws, and leaves no delete running.

---

## Context

A retention pass that deletes runs a sweep once the grace of earlier passes' tombstones has run out. The sweep lists every tombstone and opens each. It deletes the condemned snapshots first. A snapshot whose delete fails holds back every blob it reaches, since it is still listed and must still restore ([ADR-0009 Amendment 8](0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names)).

Then it judges each blob tombstone in turn:

1. It asks the store the length of the blob under its data key, and under its metadata key if the data key is not there.
2. A blob that is gone has its tombstone cleared once the tombstone's grace has passed.
3. A blob the fresh plan no longer condemns is a damage finding, and stays.
4. A blob that a refused snapshot reaches stays, counted with its bytes.
5. The rest are deleted.

Tombstones are local, so the listing and opens are local reads. The blobs are not. Through a set's ship sink, a length is asked of each destination that holds the set in turn, and a delete is sent to every destination in turn ([ADR-0046](0046-direct-to-destination-publication.md)). Each condemned blob therefore cost at least two round trips at every destination, and a pass that let go a year of daily snapshots deleted every blob they alone reached one after another.

Through a 30 ms round trip, a pass that deleted five snapshots and the nine blobs they alone reached spent 708 to 724 ms between its first blob probe and its last blob delete, measured three times. The whole pass took 3 397 to 3 465 ms.

The delta retirer and a sync's convergence already send their deletes eight at a time ([ADR-0242 Amendment 6](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time), [ADR-0244 Amendment 1](0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-1-2026-12--a-convergence-deletes-eight-objects-of-a-phase-at-a-time)).

## Decision

1. **Eight blobs at a time.** The sweep judges its blob tombstones through `ListingReadAhead`, eight at once. Each judgement probes its blob, then clears its tombstone, holds it, or deletes it as before.
2. **Told in the order listed.** Each judgement gathers its own findings and counts. The sweep tells them in the order the tombstones were listed, whichever answered first, so a pass's findings read as they did one blob at a time.
3. **Keys derived before the window.** Each blob's two storage keys are derived in listing order before any judgement starts.
4. **The standing snapshots walked once.** Where a snapshot's delete was refused, the blobs it reaches are walked once, when the first condemned blob that is still there asks. Every judgement that needs the walk waits for it, so no condemned blob is deleted before the walk has said whether a standing snapshot reaches it. A pass with no such blob walks nothing, as before.
5. **Nothing judged beside a backup.** Beside a publication or a restore in flight, every blob tombstone is held, and nothing is probed.
6. **A sweep that stops leaves nothing running.** The sweep returns only once every judgement it started has answered, cancelled or not. The walk runs on the sweep's own token, and each judgement waits for it whole, so it never outlives the sweep.

## Consequences

- Through the same round trip, the same pass spends 160 to 168 ms on its blobs rather than 708 to 724 ms, and takes 2 846 to 2 939 ms in all, each measured three times.
- A pass that deletes a few hundred blobs through a destination with a round trip waits for one batch of eight at a time, not for each blob.
- What a pass deletes, holds and finds is unchanged. Revalidation is against the fresh plan computed before the sweep began, as it was, so judging eight at once changes no verdict ([specification 11 §3.2](../../specifications/repository-format/11-lifecycle-objects.md#32-what-a-collector-must-do-before-deleting)).
- The requests are unchanged: one or two probes a blob, then one delete. A store sees up to eight blob probes and deletes at once. Through a peer, they wait their turn in its client, which sends one request at a time.
- A pass cut part way may have sent up to eight blob deletes. Each is complete or not at its destination, and its tombstone stays, so the next pass finds the blob gone or deletes it, as for a pass cut after one delete.

## Alternatives considered

- **Read the tombstones ahead too.** They are local, so a read ahead saves no round trip. The grant check that opens them reads only until the first that opens ([ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md), What remains).
- **Walk the standing snapshots before the window.** It would walk them on every pass that refused a snapshot, though no condemned blob may still be there to ask.
- **Delete the condemned snapshots in the same window.** Each snapshot's answer decides which blobs it holds back, so every snapshot delete must be answered before any blob is judged. A pass condemns fewer snapshots than the blobs they alone reach.

## What remains

- A sweep's snapshot deletes still go one at a time.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A sweep judges and deletes up to eight condemned blobs at once and tells what each found in the order its tombstone was listed; through a 30 ms round trip, nine blobs took 160 to 168 ms rather than 708 to 724 ms |
