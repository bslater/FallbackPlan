# ADR-0247 — A sweep deletes eight condemned blobs at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-GC-006 (a blob is deleted only after its tombstone, its grace and its revalidation, and a snapshot whose delete failed still holds back the blobs it reaches), keeps FR-GC-003 (beside a backup in flight no blob is deleted)
**Related:** [ADR-0009 Amendment 8](0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names) (snapshots before blobs, and a refused snapshot's hold), [ADR-0046](0046-direct-to-destination-publication.md) (the ship sink a sweep's deletes go through), [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) (the window), [ADR-0242 Amendment 6](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time) and [ADR-0244 Amendment 1](0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-1-2026-12--a-convergence-deletes-eight-objects-of-a-phase-at-a-time) (the other deletes sent eight at a time), [specification 11 §3.2](../../specifications/repository-format/11-lifecycle-objects.md#32-what-a-collector-must-do-before-deleting) (what a collector must do before deleting)

> **Amendment 1 (2026-12):** the collectors beside the sweep read and delete eight hints, packs and parts at a time as well. See [Amendment 1](#amendment-1-2026-12--a-pass-collects-eight-hints-packs-and-parts-at-a-time).
>
> **Amendment 2 (2026-12):** the snapshot half opens its tombstones and deletes their snapshots eight at a time too. See [Amendment 2](#amendment-2-2026-12--a-sweep-deletes-eight-condemned-snapshots-at-a-time).

**Built:**
- The sweep: `Retention/StagingSweep`. Its blob half judges up to eight condemned blobs at once, each probed and then deleted, and tells what each found in the order its tombstone was listed. The snapshot half before it, and its read of every tombstone, are unchanged.
- The tests: `Retention.Tests/SweepDeleteAheadTests`.
  - Through a store that holds each blob delete, a sweep holds eight at once, and every blob it sent a delete for goes.
  - Blob deletes the store refuses, answered later the earlier each was asked, are named in the order their tombstones are listed, and each counts once as deferred.
  - A sweep cancelled while its first delete is held throws, and leaves no delete running.
- Since Amendment 1, the collectors beside the sweep: `Retention/PlacementHintCollector`, `Retention/IdentityPackCollector` and `Retention/IdentityHintCollector` read up to eight parts or packs at once, then delete up to eight of what they judged at once through `Retention/CollectorDeletes`. Held by `Retention.Tests/CollectorDeleteAheadTests`.
- Since Amendment 2, the snapshot half, and its read of every tombstone, are no longer as the first bullet says: `Retention/StagingSweep` opens and judges up to eight tombstones at once, each deleting the snapshot it names or clearing itself where that is due, and tells what each found in the order listed. The blob half starts once every one has answered. Held by `Retention.Tests/SweepDeleteAheadTests`.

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

> **[ADR-0171 Amendment 7](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-7-2026-12--a-sinks-delete-is-sent-to-every-destination-at-once) (2026-12):** the sink now sends each delete to every destination at once. Its length is still asked of one destination at a time.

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

  > **Amendment 2:** the tombstones are now opened eight at a time, each in the judgement that acts on it, so that a snapshot's delete is sent as soon as its tombstone is judged. Their reads are still local, and save nothing by it.
- **Walk the standing snapshots before the window.** It would walk them on every pass that refused a snapshot, though no condemned blob may still be there to ask.
- **Delete the condemned snapshots in the same window.** Each snapshot's answer decides which blobs it holds back, so every snapshot delete must be answered before any blob is judged. A pass condemns fewer snapshots than the blobs they alone reach.

## What remains

- A sweep's snapshot deletes still go one at a time.

> **Amendment 2:** they now go eight at a time.

## Amendment 1 (2026-12) — a pass collects eight hints, packs and parts at a time

**Context.** After its sweep, a pass that deletes collects three kinds of hint object:

- each placement hint part none of whose blobs is stored, reading each part the catalogue does not already know ([ADR-0240 Amendment 2](0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone));
- beside no backup, each identity pack whose snapshot is gone and none of whose versions is held, reading each pack whose kept witness is no longer held ([ADR-0090](0090-a-backups-hints-are-one-pack.md) Amendment 1);
- beside no backup, each per-file identity hint no listed snapshot is answered by, judged from its key alone (ADR-0090 Amendment 2).

Each was read and then deleted, one object after another, through the set's store. A delete there goes to every destination in turn, and a read to the first that holds the object. A pass that let go a dozen snapshots, or that met an archive whose older installation left a hint for every file it backed up, waited out a round trip for each. Through a 30 ms round trip, a pass collecting twelve of each kind spent 2 007 to 2 038 ms on them, measured three times.

**Decision.**

1. **Eight reads at a time.** A collector reads the parts or packs it must read through `ListingReadAhead`, eight at once, within the window's 16 MiB. A part the catalogue knows, and a pack whose kept witness is still held, is judged with nothing read, as before.
2. **Then eight deletes at a time.** Once every object of its kind is judged, a collector deletes what it judged collectable eight at once, through one helper the three share, `Retention/CollectorDeletes`.
3. **The catalogue asked and told in one place.** The catalogue is one connection, which answers one question at a time. A collector asks it before the window and records what a read found, or forgets what a delete took, only as each answer is taken, in the order listed.
4. **Counted as before.** A delete the store fails leaves its object for the next pass and is not counted. An object already gone is forgotten by the catalogue and not counted.
5. **A pass that stops leaves nothing running.** Each window returns only once every read or delete it sent has been answered.

**Consequences.**

- Through the same round trip, the same pass spends 330 to 334 ms on its hint objects, and takes 994 to 1 022 ms in all rather than 2 684 to 2 815 ms, each measured three times.
- What a pass collects is unchanged: every object is judged against the same listing and the same mark as before, and the judging is done before any delete is sent.
- The requests are unchanged: one read for each object that needs one, one delete for each collected. A store sees up to eight at once. Through a peer they wait their turn in its client.
- A pass cut part way may have sent up to eight deletes of a kind. What it did not delete is judged again by the next pass, as for a pass cut after one.

**Alternatives considered.**

- **Delete each object as soon as it is judged, in the same window as the reads.** The catalogue would be told of a delete while other reads are still in flight, which is no harm, but each judgement would then hold a read's bytes until its delete answered.
- **One window across the three kinds.** They are judged against different things, the packs and hints only beside no backup, and the parts against a blob listing the sweep has narrowed. Each is small enough that a window of its own costs at most one round trip more.

**Tests.** `Retention.Tests/CollectorDeleteAheadTests`, over two backups and a dozen of each kind for a pass to collect:

- A pass holds eight part reads, eight pack reads, and eight deletes of each kind at once, and collects all thirty-six. It was red before the change, at one part read at a time.
- A delete the store fails, one of each kind, leaves its object and is not counted, while the rest go.
- A pass cancelled at its first held delete throws, and leaves no read or delete running.

Six mutants each turn a test red:

| Mutant | Tests red |
|---|---|
| deletes one at a time | 1 |
| part reads one at a time | 1 |
| pack reads one at a time | 1 |
| every hint delete counted | 1 |
| a part the catalogue knows read anyway | 1 (`Retention.Tests/PlacementHintCollectionTests`) |
| a pack's held witness ignored | 1 (`Retention.Tests/IdentityPackCollectionTests`) |

## Amendment 2 (2026-12) — a sweep deletes eight condemned snapshots at a time

**Context.** The snapshot half still went one tombstone at a time. It opened each tombstone in turn, and for one naming a condemned snapshot sent the snapshot's delete. Through a set's ship sink, that delete goes to every destination in turn and then to the metadata store. A tombstone whose snapshot was already gone, once its grace had passed, had its own delete sent the same way. A pass that let go a year of daily snapshots waited out each snapshot's round trips before it opened the next tombstone. Through a 30 ms round trip, a pass that deleted nine snapshots spent 556 to 558 ms between its first snapshot delete and the last answer, and took 3 550 to 3 579 ms in all, each measured three times.

**Decision.**

1. **Eight tombstones at a time.** The sweep judges its tombstones through `ListingReadAhead`, eight at once. Each judgement opens and verifies its tombstone, then acts as before. It counts a tombstone whose grace has not run, hands a blob's tombstone to the blob half, and clears one whose snapshot is gone once its grace has passed. Otherwise it deletes the snapshot the tombstone names where the fresh plan still condemns it, and finds it protected again where the plan does not.
2. **Told in the order listed.** As in the blob half, each judgement gathers its own findings and deferrals, and the sweep takes them in the order the tombstones were listed.
3. **Every snapshot answered before any blob is judged.** The blob half starts only once every tombstone judgement has answered. Every snapshot a refused delete leaves standing is then known before the first blob is probed, as [ADR-0009 Amendment 8](0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names) requires.
4. **Opened in the judgement that acts on it.** A tombstone's read is local, and reading it ahead saves no round trip. It is read in the judgement that acts on it so that the snapshot's delete is sent as soon as its tombstone is judged, from one listing of the tombstones.
5. **Nothing shared that is written.** Each judgement verifies under a signer of its own. The fresh plan, the survey's snapshots and the grant are only read.
6. **A sweep that stops leaves nothing running.** The window returns only once every judgement it started has answered, cancelled or not.

**Consequences.**

- Through the same round trip, the same pass spends 103 to 110 ms on its snapshot deletes, and takes 2 617 to 2 674 ms in all, each measured three times.
- What a pass deletes, holds and finds is unchanged. Every verdict is against the same fresh plan, survey and grace clock as before.
- The requests are unchanged: one read of each tombstone, and one delete for each condemned snapshot and each tombstone cleared. A snapshot whose delete was refused is still asked its length once. A store sees up to eight at once. Through a peer they wait their turn in its client.
- A fault a test arms on the first snapshot delete it is asked must claim that delete in one step. Two deletes asked together could otherwise each find none refused yet, and both be refused. `Retention.Tests/SweepFailureTests` claims it so.
- A judgement that sends nothing, for a tombstone whose grace has not run, keeps its place in the window until those listed before it have been taken. A pass whose tombstones are mostly not yet due has fewer than eight deletes in flight.
- A pass cut part way may have sent up to eight snapshot deletes. Each tombstone stays until a later pass clears it, so the next pass finds its snapshot gone or deletes it, as for a pass cut after one delete.

**Alternatives considered.**

- **Judge every tombstone first, then delete the condemned snapshots eight at a time,** as the collectors do (Amendment 1). The findings of judging and of deleting would then be told in two runs rather than in the order listed, and no delete would be sent until the last tombstone had been read.
- **One window across snapshots and blobs.** Still refused, as above: every snapshot delete must be answered before any blob is judged.

**Tests.** `Retention.Tests/SweepDeleteAheadTests`. Its world grows to eleven daily backups, so a pass has nine condemned snapshots. Its measured pass keeps the newest two, so every tombstone it lists is one it acts on.

- A sweep holds eight snapshot deletes at once, and every snapshot it sent a delete for goes. It was red before the change, at one at a time.
- Snapshot deletes the store refuses, answered later the earlier each was asked, are named in the order their tombstones are listed. Each counts once as deferred, and every blob a refused snapshot reaches stays.
- A sweep cancelled while its first snapshot delete is held throws, and leaves no delete running.
- The tombstones of the snapshots a pass deleted are cleared by the next pass, eight at once. It was red before the change, at one at a time.

Six of seven mutants each turn a test red:

| Mutant | Tests red |
|---|---|
| tombstones one at a time | 2 |
| every judgement sent at once, and told as answered | 4 |
| a judgement's deferrals dropped | 2 (one in `Retention.Tests/SweepFailureTests`) |
| a refused snapshot not kept standing | 4 (three in `Retention.Tests/SweepFailureTests`) |
| a request the gate holds told as damage | 1 (`Retention.Tests/SnapshotDeletionCycleTests`) |
| a tombstone not yet due left uncounted | 1 (`Retention.Tests/RetentionCycleTests`) |
| a gone snapshot's tombstone cleared at its grace, not a generation past it | none |

The last survives every suite, and the rule it breaks was untested before the change too. A backup writes two journal records, so the grace clock passes a tombstone's grace by two at the first backup after it. No sweep in these suites finds a snapshot gone at the very generation its tombstone fell due.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A sweep judges and deletes up to eight condemned blobs at once and tells what each found in the order its tombstone was listed; through a 30 ms round trip, nine blobs took 160 to 168 ms rather than 708 to 724 ms |
| 2026-12 | Amendment 1 | The collectors beside the sweep, `Retention/PlacementHintCollector`, `Retention/IdentityPackCollector` and `Retention/IdentityHintCollector`, read up to eight parts or packs at once through `Storage.Abstractions/ListingReadAhead`, then delete up to eight of what they judged at once through `Retention/CollectorDeletes`; through a 30 ms round trip, twelve of each kind took 330 to 334 ms rather than 2 007 to 2 038 ms |
| 2026-12 | Amendment 2 | The sweep's snapshot half, in `Retention/StagingSweep`, opens and judges up to eight tombstones at once through `Storage.Abstractions/ListingReadAhead`, each deleting the snapshot it names, and tells what each found in the order listed; the blob half starts once every one has answered; through a 30 ms round trip, nine snapshots took 103 to 110 ms rather than 556 to 558 ms |
| 2026-12 | Related | [ADR-0171 Amendment 7](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-7-2026-12--a-sinks-delete-is-sent-to-every-destination-at-once): each delete the sweep and its collectors send through a set's ship sink now goes to every destination at once, so the Context's "to every destination in turn" no longer holds for deletes. `Agent/DestinationShipSink` |
