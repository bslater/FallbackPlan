# ADR-0242 — A full load opens eight blobs at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps NFR-PERF-001 (what a load holds beyond what it admits is bounded by how many it opens at once); keeps NFR-REL-004 (a blob that will not open is skipped, the same blobs in the same order, and the rest load); keeps FR-ARCH-006 and FR-MAN-007 (the read side still rests on footers alone)
**Related:** [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) (the window this widens to any fetch), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild) (the footer scan, which already opens eight at a time), [architecture 05 §5](../architecture/05-storage-providers.md#5-request-economics) (what a request costs), [ADR-0041](0041-guided-restore-and-peer-retrieval.md) (the targeted load, which this does not change)

> **Amendment 1 (2026-12):** the recovery tool opens eight blobs and reads eight snapshots at a time, through the same window. See [Amendment 1](#amendment-1-2026-12--the-recovery-tool-opens-eight-blobs-and-reads-eight-snapshots-at-a-time).
>
> **Amendment 2 (2026-12):** a catalogue projection and a publication survey read eight snapshots at a time, through the same window. See [Amendment 2](#amendment-2-2026-12--a-catalogue-projection-and-a-publication-survey-read-eight-snapshots-at-a-time).
>
> **Amendment 3 (2026-12):** an index load reads eight deltas and eight checkpoints at a time, through the same window. See [Amendment 3](#amendment-3-2026-12--an-index-load-reads-eight-deltas-and-eight-checkpoints-at-a-time).
>
> **Amendment 4 (2026-12):** a delta retirer reads eight checkpoints and eight deltas at a time, through the same window. See [Amendment 4](#amendment-4-2026-12--a-delta-retirer-reads-eight-checkpoints-and-eight-deltas-at-a-time).
>
> **Amendment 5 (2026-12):** what the window reads whole, it holds to 16 MiB of listed bytes at once, the largest metadata object. See [Amendment 5](#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object).
>
> **Amendment 6 (2026-12):** a delta retirer deletes eight deltas at a time, and reports what it retired in the order it judged it. See [Amendment 6](#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time).
>
> **Amendment 7 (2026-12):** the targeted load opens eight named blobs at a time too, and admits or skips each in the order it was named. See [Amendment 7](#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time).
>
> **Amendment 8 (2026-12):** a direct-ship run retires at every destination it wrote at once, rather than at one after another. See [Amendment 8](#amendment-8-2026-12--a-direct-ship-run-retires-at-every-destination-it-wrote-at-once).
>
> **Amendment 9 (2026-12):** a compaction opens eight candidates at a time, and carries each in the order it was named. See [Amendment 9](#amendment-9-2026-12--a-compaction-opens-eight-candidates-at-a-time).

**Built:**
- The window: `Storage.Abstractions/ListingReadAhead`, which now fetches whatever a reader asks for each listed object, up to the number it is given at once, and releases each value it fetched and never handed back.
- The load: `Repository/RepositoryReader`. Its full load opens up to `FootersInFlight` blobs at once, eight unless told otherwise, and admits or skips each in the order the store listed it.
- The tests:
  - `Repository.Tests/EndToEnd/BlobLoadReadAheadTests`:
    - Through a store with a round trip, a full load holds eight footer reads at once, and a load one wide holds one.

      > **2026-12 ([ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** An open now asks for its envelope beside its footer, so the test counts sixteen reads held at once, and two one wide. It still opens eight blobs at once.
    - A blob copied under a key that lists before the original, whose reads are held until the original's have begun, still serves every record the two share, as a load one at a time does.
    - Two blobs that will not open are skipped in listing order, and the rest load as a load one at a time loads them.
    - A width below one is refused, and eight is the default.
  - `Storage.ContractTests/ListingReadAheadTests`: a value fetched and never taken is released, whether the reader stopped early or a fetch before it failed, and a value the reader took is not.
- Since Amendment 1, the recovery tool: `Recovery/RecoverySession` opens eight blobs at once and admits or notes each in listing order, and reads eight snapshots at once. Held by `Repository.Tests/EndToEnd/RecoveryReadAheadTests`.
- Since Amendment 2, the snapshots a catalogue rebuild projects and a survey counts: `Repository/CatalogueProjector` and `Agent/FanOut` read eight snapshots at once and take each in listing order. Held by `Repository.Tests/EndToEnd/SnapshotReadAheadTests`.
- Since Amendment 3, the index plane a catalogue rebuild loads: `Repository.Index/IndexLoader` reads eight deltas, and eight checkpoints, at once and opens each in listing order. Held by `Repository.Tests/Index/IndexLoadReadAheadTests`.
- Since Amendment 4, the checkpoints and deltas a retirement judges: `Repository.Index/DeltaRetirer` reads eight checkpoints, and eight settled deltas at their keys, at once and judges each in listing order. Held by `Repository.Tests/Index/RetirementReadAheadTests`.
- Since Amendment 6, the deletes a retirement makes: `Repository.Index/DeltaRetirer` sends up to eight at once, reports what it retired in the order it judged it, and returns only once every delete it sent is answered. Held by `Repository.Tests/Index/RetirementReadAheadTests`.
- Since Amendment 5, the window holds what it reads whole to a budget of listed bytes, the largest metadata object unless told otherwise, and reads one larger than the budget alone. Held by `Storage.ContractTests/ListingReadAheadTests`.
- Since Amendment 7, the targeted load: `Repository/RepositoryReader` asks the metadata of up to `FootersInFlight` named blobs at once, opens each, and admits or skips each in the order it was named. Held by `Repository.Tests/EndToEnd/BlobLoadReadAheadTests`.
- Since Amendment 9, the compaction: `Repository/BlobCompactor` asks the metadata of up to eight candidates at once, opens each, and carries each in the order it was named. Held by `Repository.Tests/Packing/CompactionReadAheadTests`.

---

## Context

Many readers load every blob a repository holds: each retention pass, each check, each restore of a whole snapshot, a destination's convergence, staging's retirement and the recovery tool.

> **Corrected 2026-12 ([Amendment 1](#amendment-1-2026-12--the-recovery-tool-opens-eight-blobs-and-reads-eight-snapshots-at-a-time)):** the recovery tool is not among the full load's callers. It loads every blob through a loop of its own, so this decision did not reach it. Amendment 1 opens its blobs through the same window.

`RepositoryReader`'s full load lists `blobs/` and opens each blob through its recovery footer. An open is three ranged reads, one after another: the footer locator at the tail, the footer it points at, and the envelope at the head.

Until now the load opened one blob, admitted it, and only then asked for the next. On a local path that costs nothing: 14 blobs load in under 5 ms. Through a store with a 30 ms round trip, the same 14 blobs took 1.38 to 1.41 s, three round trips a blob. A repository of 10 000 blobs, about 1.3 TB at the default 128 MiB blob, would wait about 15 minutes on every load.

> **2026-12 ([ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** An open now asks for its envelope beside its footer, once its locator has answered, so it waits two round trips rather than three. Its reads are the same three.

The forensic scan already opens eight footers at once ([architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)), with the same `BlobReader` and the same kind of object-identifier deriver. ADR-0241 built a window for the journal, and its Amendment 1 shared it with the snapshot survey. That window read each object whole, and an open is not a whole read.

## Decision

1. **The window takes any fetch.** `ListingReadAhead.FetchAsync` takes a listing, a fetch for each entry, how many fetches to hold at once, and a release.
   - It starts a fetch as each entry is listed. Once that many are held, it waits for the first one listed before starting another.
   - It hands back each value in listing order.
   - When it stops early, or a fetch fails, it cancels what is still in flight and waits for it. It then releases every value that was fetched and not handed back.
   - Reading an object whole is one such fetch, and `ReadAsync` is now that.
2. **A full load opens through it.** `RepositoryReader.LoadBlobsAsync` opens up to `FootersInFlight` blobs at once, eight unless told otherwise.
   - Opens that fail for damage or because the store has archived the blob come back as skips, not as failures.
   - Each blob is admitted or skipped in listing order, and a skip is logged then, as before.
   - A store fault still fails the load, as it did.
   - A blob opened and never admitted, because the load ended first, is disposed.
3. **Order is kept because it decides.** A record two blobs hold is served by the first blob admitted. The duplicate is legitimate: the same segment archived twice. So which blob serves a record must not depend on which open answered first.
4. **Eight, the footer scan's width.** An open holds its blob's record table, and the reader keeps every blob it admits in any case. So the window adds at most eight blobs' tables, held a little early, to what the load holds at its end.

## Consequences

- Through a 30 ms round trip, the 14 blobs above load in 221 to 227 ms where they took 1 376 to 1 407 ms, each measured twice. The repository of 10 000 blobs would wait about 2 minutes rather than 15.
- Every caller of the full load gains, because each takes the reader as it is.
- The requests are unchanged: three a blob, as before. A store sees up to eight blobs being opened at once, as the forensic scan already asks of it.

  > **2026-12 ([ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** An open asks for its envelope beside its footer, so eight blobs being opened at once are up to sixteen reads at once. The requests are still three a blob.
- Nothing changes on a local path.
- A load fails on a store fault as it did, though the fault may now come from a blob opened ahead of the one being admitted. The blobs before it are admitted first, as they were.

## Alternatives considered

- **Admit each blob as its open comes back.** It would save no time, since the window already waits on the slowest of eight. And it would let a record two blobs hold be served from whichever answered first, so a restore or a check would differ from one run to the next.
- **Open the targeted load several at a time too.** The targeted load ([ADR-0041](0041-guided-restore-and-peer-retrieval.md)) asks for each named blob's metadata before opening it, so it does not start from a listing. Its main caller reads through a peer, whose client serialises its requests in any case. It stays as it is.

  > **2026-12, later.** Reversed by [Amendment 7](#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time). The targeted load's callers read through object stores as well as peers, and it opens eight named blobs at a time.
- **Fold the forensic scan's window into this one.** The scan reads its hinted parts and its listing through two loops and resumes from a checkpoint. Moving it is a refactor with nothing to gain at present.

## What remains

- The targeted load, as above.
- The forensic scan keeps its own window, as above.

> **2026-12, later.** The targeted load opens through the window since [Amendment 7](#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time).

---

## Amendment 1 (2026-12) — the recovery tool opens eight blobs and reads eight snapshots at a time

**Context.** The recovery tool is what a person runs on a clean machine. It reads the archive through a path: a disk, offline media, or a share the machine mounts, such as the network drive a local destination was kept on. It loads every blob before it restores a byte. `RecoverySession` keeps a load of its own, apart from `RepositoryReader`'s, because it holds a recovery credential rather than a repository's keys and reports a skipped blob as a note. So the decision above did not reach it: it still opened one blob after another, and then read one snapshot after another to list them. Through a share, each of those reads is a round trip. In a repository of 32 blobs and 10 snapshots, through a 30 ms round trip, the load took 3 104 to 3 121 ms and the listing 350 to 360 ms.

**Decision.**

1. **Its load opens through the window.** `RecoverySession.LoadBlobsAsync` opens eight blobs at once through `ListingReadAhead.FetchAsync`.
   - A blob that will not open comes back as its note.
   - Each blob is admitted, or its note taken, in the order the store listed it. A record two blobs hold is restored from the first admitted, as decision 3 holds.
   - A blob opened and never admitted is disposed.
   - Any other failure still fails the load, as before.
2. **Its listing reads through the window.** `ListSnapshotsAsync` reads eight snapshots at once through `ListingReadAhead.ReadAsync`. It already sorted them newest first, so the order they come back in decides nothing.
3. **No setting.** The tool has no configuration to carry a width, so it opens at the window's default of eight.

**Consequences.**

- Through the 30 ms round trip, the 32 blobs load in 425 to 448 ms and the 10 snapshots list in 96 to 111 ms, each measured twice.
- Nothing changes on a local disk, where the reads cost almost nothing either way.
- The reads are unchanged. A share sees up to eight at once from the tool.

**Tests.** `Repository.Tests/EndToEnd/RecoveryReadAheadTests`:

- Through a store with a round trip, the load holds eight footer reads at once, and so does the snapshot listing.

  > **2026-12 ([ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** The load's eight opens now hold up to sixteen reads at once, each its footer's and its envelope's. The snapshot listing still holds eight.
- A blob copied under a key that lists before the original, with its reads held until the original's have begun, serves every record the restore reads from the two. The original is never read.
- Two blobs that will not open are noted in listing order, and the rest load.

---

## Amendment 2 (2026-12) — a catalogue projection and a publication survey read eight snapshots at a time

**Context.** Two readers still listed `snapshots/` and read one snapshot, one round trip apiece, before asking for the next.

- **The catalogue projection.** A catalogue rebuilt over a replica projects every snapshot it finds there: for a restore source or a drill, a heal from a destination, or an adoption. It runs straight after the full load above, which already opens eight blobs at once.
- **The publication survey.** It reads each snapshot's cleartext counter: for every archive that discovery finds on a destination, and again before an adoption.

On a destination a round trip away, each of those reads waited out its own round trip. Through 30 ms, in a repository of 10 snapshots, the projection's snapshot reads took 372 to 433 ms and the survey 354 to 356 ms.

**Decision.**

1. **Both read through the window.** Each reads eight snapshots at once through `ListingReadAhead.ReadAsync`.
2. **Each snapshot is taken in listing order.**
   - The projection depends on that order. Of two snapshots that share a folder, the first listed reads it and the second takes it as held ([ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md) Amendment 1). The findings it records come in that order too.
   - The survey names the first listed of two snapshots with the highest counter, as it did.
3. **Nothing else changes.** A snapshot listed and gone by the time it is read is skipped, and the survey still counts it.

**Consequences.**

- Through the 30 ms round trip, the projection's snapshot reads take 102 to 169 ms, and the survey takes 95 to 98 ms, each measured twice.
- The trees a projection walks are read through the reader, record by record, as before. They are not measured here.

  > **2026-12 ([ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md)):** a projection now fetches the records each tree page names, and the page after it, before reading them, through the locations the rebuild gives its reader.
- Nothing changes where the survey runs after each pass. There it reads the set's own metadata store on the machine, where the reads cost almost nothing either way.
- The reads are unchanged. A destination sees up to eight at once.

**Tests.** `Repository.Tests/EndToEnd/SnapshotReadAheadTests`:

- Through a store with a round trip, a projection holds eight snapshot reads at once and projects every snapshot. A survey does the same and finds the newest.
- Two snapshots that will not authenticate are recorded in listing order, though the first listed is read last.
- Of the newest snapshot and a copy filed under the key listed next, the survey names the first listed, though that one is read last.

---

## Amendment 3 (2026-12) — an index load reads eight deltas and eight checkpoints at a time

**Context.** A catalogue rebuilt over a replica loads the replica's index plane before it projects the snapshots: for a restore source or a drill, a heal from a destination, or an adoption. The load lists the deltas, then lists and reads every checkpoint, then reads each delta no checkpoint carries. It read each of those objects, one round trip apiece, before asking for the next.

A checkpoint is published once 64 deltas are uncovered, so a load can read up to 63 deltas beside every checkpoint. Through a 30 ms round trip, 40 deltas loaded in 1 345 to 1 441 ms, and 12 checkpoints in 451 to 459 ms.

**Decision.**

1. **Both read through the window.** The deltas no checkpoint carries, and the checkpoints, are read eight at once through `ListingReadAhead.ReadAsync`.
2. **Each object is opened in listing order.**
   - What a load finds wrong is reported in that order.
   - Of two checkpoints carrying one delta, the first listed gives the copy that is applied, as before.
   - A checkpoint is marked seen as it is listed, so the second listing, which looks for the carrier of a delta found gone, still reads only the checkpoints that are new.
3. **Nothing else changes.** A delta no checkpoint carries is still read from its key, and a carried one is not. A delta or checkpoint listed and gone by the time it is read is answered as before.

**Consequences.**

- Through the 30 ms round trip, 40 deltas load in 237 to 317 ms, and 12 checkpoints in 139 to 143 ms, each measured twice.
- A checkpoint may be as large as a metadata object, 16 MiB. A load holds up to eight objects' bytes at once rather than one. Every delta and checkpoint it opens stays in the state it returns, so the window holds early only what the load would hold by its end.
- The reads are unchanged. A destination sees up to eight at once.
- A load over the set's own metadata store, as at open, reads on the machine, where the reads cost almost nothing either way.

> **2026-12, later.** A load holds no more than 16 MiB of listed bytes at once since [Amendment 5](#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object).

**What remains.** Two other readers of the index plane still read one object at a time. The checkpointer runs after a backup, over the set's own metadata store. The delta retirer judges a replica's deltas, over a destination or a peer.

> **2026-12, later.** The delta retirer reads eight at a time since [Amendment 4](#amendment-4-2026-12--a-delta-retirer-reads-eight-checkpoints-and-eight-deltas-at-a-time). The checkpointer still reads one at a time.

**Tests.** `Repository.Tests/Index/IndexLoadReadAheadTests`:

- Through a store with a round trip, a load holds eight delta reads at once and loads every delta. A load holds eight checkpoint reads at once and loads every checkpoint and the deltas they carry.
- Two deltas that will not authenticate are reported in listing order, though the first listed is read last.
- Two checkpoints that will not authenticate are reported in listing order, though the first listed is read last, and the deltas they carried are read from their own keys.

---

## Amendment 4 (2026-12) — a delta retirer reads eight checkpoints and eight deltas at a time

**Context.** A delta retirer judges which deltas a store may let go. It runs over the set's own plane after a backup, and at each replica after a sync or a direct-ship run, over a destination or a peer. It reads two kinds of object, each one round trip apiece before asking for the next:

- **Checkpoints.** It opens each checkpoint it has not read before, and each it knows carries a delta still at its key. After a restart, at a replica no backup has filled the coverage for, that is every checkpoint.
- **Deltas.** It reads each settled delta at its key, to compare it with the copy its checkpoint carries. Once a checkpoint settles, that can be 64 deltas.

Through a 30 ms round trip, a judgement of a checkpoint carrying 64 settled deltas took 2 236 to 2 257 ms. Opening 12 checkpoints, as a retirer with nothing in its coverage does, took 416 to 417 ms.

**Decision.**

1. **Both read through the window.** The checkpoints, and the settled deltas at their keys, are read eight at once through `ListingReadAhead.ReadAsync`.
2. **Each is judged in listing order.** The checkpoints are opened in listing order, which is the order the deltas they carry are judged in. Each delta is judged in that order too, so the retirable deltas, and the order they are deleted in, are what a judgement one at a time names.
3. **The deletes stay one at a time.** Each is a request that changes the store, and a failed one ends the pass where it stands.

   > **2026-12, later.** Superseded by [Amendment 6](#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time): a retirer sends up to eight deletes at once. A failed one ends the pass once those sent beside it are answered.

**Consequences.**

- Through the 30 ms round trip, the judgement of 64 settled deltas takes 402 to 432 ms, and opening the 12 checkpoints 102 ms, each measured twice.
- A peer answers its retrieval session's requests one at a time, so the reads queue there as they did.
- A checkpoint may be 16 MiB. A retirer now holds up to eight checkpoints' bytes at once rather than one. It keeps what it read of a checkpoint only where the checkpoint carries a delta it judges, so one carrying none is held only while it is read. After a restart that is at most 128 MiB at once, bounded by the window and by the size of a metadata object rather than by the repository (NFR-PERF-001).

**What remains.**

- The deletes: 64 of them through the same round trip take about 2 s.
- The window bounds how many objects it holds at once, not their bytes. A bound on the bytes listed in flight would cap the memory of every reader through it.

> **2026-12, later.** The window holds no more than 16 MiB of listed bytes at once since [Amendment 5](#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object), so a retirer after a restart holds what it held reading one checkpoint at a time.
>
> **2026-12, later.** A retirer deletes eight at a time since [Amendment 6](#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time). The 64 deletes take about 250 ms through the same round trip.

**Tests.** `Repository.Tests/Index/RetirementReadAheadTests`:

- Through a store with a round trip, opening the checkpoints holds eight reads at once. A judgement holds eight delta reads at once.
- A delta read last is judged in its place, and so is a checkpoint read last: the retirable deltas come in the order a judgement over the same store, unheld, gives.

---

## Amendment 5 (2026-12) — the window holds no more listed bytes than the largest metadata object

**Context.** The window bounds how many fetches it holds at once, eight unless told otherwise, but not their bytes. What it reads whole is always a metadata object: a journal record, a tombstone, a snapshot, a delta or a checkpoint. Each may be up to 16 MiB.

- Read one at a time, a reader held at most one of them.
- Through the window it could hold eight, up to 128 MiB, beside whatever it keeps.
- That was likeliest in a retirer after a restart, which drops each checkpoint once it has noted what it carries ([Amendment 4](#amendment-4-2026-12--a-delta-retirer-reads-eight-checkpoints-and-eight-deltas-at-a-time)).

**Decision.**

1. **A whole read is held to a budget of listed bytes.** A read starts while fewer than eight are held and its listed length fits beside theirs. The budget is 16 MiB unless a reader is told otherwise. That is the largest metadata object, so the window never holds more than the largest single read did.
2. **One larger than the budget is read alone.** It starts once every read before it has been taken, and nothing starts beside it until it is taken. A listed length above the budget counts as the budget.
3. **A fetch of less than the whole object is held to the count alone.** A footer read takes a few kilobytes of a blob listed at 128 MiB, so the listed length says nothing about what the fetch holds.
4. **Each object is still taken in listing order.**

**Consequences.**

- Most metadata objects are a few kilobytes, and those still go eight at a time. Every width test of the amendments above holds unchanged.
- Checkpoints near the limit go one or two at a time. At 100 Mbit/s a read of 16 MiB takes over a second, beside which a 30 ms round trip is small.
- A read is counted at the length the store listed. An object that holds more than its listing says is still read whole, as it was.
- Every reader of whole objects through the window holds to it: the journal, the survey and a deletion's requests, the recovery tool's snapshots, a catalogue projection, a publication survey, a forensic rebuild, `restore-file`'s lookup, an index load and a retirer.

**Tests.** `Storage.ContractTests/ListingReadAheadTests`:

- Under a 100-byte budget, whole reads of 40 bytes go two at a time. One of 150 bytes is read with nothing beside it, and the reads go two at a time again after it. Each is taken in listing order.
- Objects listed at 6 MiB go two at a time under the default, which is the largest metadata object.
- A fetch of one byte from objects listed at 64 MiB still holds eight at once.
- A budget below one byte is refused.

## Amendment 6 (2026-12) — a delta retirer deletes eight deltas at a time

**Context.** Since [Amendment 4](#amendment-4-2026-12--a-delta-retirer-reads-eight-checkpoints-and-eight-deltas-at-a-time) a retirer reads eight checkpoints, and eight settled deltas, at a time. It still deleted the deltas it judged retirable one at a time, and through a 30 ms round trip 64 deletes took about 2 s, longer than the judgement before them. Every sync and every direct-ship run retires at the replica it wrote.

Amendment 4 kept the deletes one at a time because each changes the store, and a failed one ended the pass where it stood. Neither reason binds:

- Every delete a pass sends is of a delta that a settled checkpoint at the same store carries. No delete depends on another, and a reader racing them recovers whichever lands first: it lists the deltas before the checkpoints, and looks among the checkpoints for a listed delta that is gone (07 §5.2).
- Nothing reads where a failed pass stopped. Its caller notes that retirement was deferred, and the next pass judges again from what the store holds.

**Decision.**

1. **Up to eight deletes are sent at once.** They are sent in the order the deltas were judged.
2. **What was retired is reported in the order it was judged.** A delete that finds the key already gone, because another pass deleted it first, is not reported, as before.
3. **A pass that fails or is cancelled sends no further delete.** Before, a cancelled pass stopped only if the store gave up the delete it was sending.
4. **A pass returns only once every delete it sent is answered.** A delete already sent is not taken back, and none reaches the store after the pass has ended.

**Consequences.**

- Through the 30 ms round trip, a retirement of 64 settled deltas takes 653 to 679 ms rather than 2 479 to 2 494 ms, each measured twice. The deletes in it take about 250 ms rather than about 2 s.
- A destination sees up to eight deletes at once from a retirer, as it sees up to eight reads.
- A pass that fails may still have deleted up to seven deltas sent beside the failed one. Each was judged retirable. The pass reports none of them, as a failed pass reports nothing, and the next pass does not find them.

**What remains.** A direct-ship run retires at each destination it reached one after another.

> **2026-12, later.** It retires at every destination it wrote at once since [Amendment 8](#amendment-8-2026-12--a-direct-ship-run-retires-at-every-destination-it-wrote-at-once).

**Tests.** `Repository.Tests/Index/RetirementReadAheadTests`:

- Through a store with a round trip, a retirement holds eight deletes at once and deletes every settled delta.
- A delete answered last is reported in its place: what was retired comes in the order it was judged.
- A delta another pass deleted first is not reported as retired.
- A delete that fails leaves no delete running once the pass has thrown. So does a cancelled pass, which sends no delete after it is cancelled.

## Amendment 7 (2026-12) — a targeted load opens eight named blobs at a time

**Context.** The targeted load ([ADR-0041](0041-guided-restore-and-peer-retrieval.md)) opens only the blobs it is named. For each blob it asks the store's metadata, which says whether the store holds the blob, how long it is and whether it is archived. Then it opens the blob through its footer. That is four round trips a blob, and it made them one blob at a time.

The Alternatives above kept it so because its main caller read through a peer. That is no longer so:

- `Agent/CatalogueRebuild` opens every metadata blob through it to rebuild a catalogue for a restore source, an adoption, or a heal from a destination. Each of those may read an object store.
- `Replication/ReplicaVerifier` opens the blobs its sampled records are in, after a sync to a local path or an object store.

Through a 30 ms round trip, 13 named blobs took 1 679 to 1 711 ms to load. A restore source of 500 metadata blobs would wait about a minute before its catalogue was rebuilt.

**Decision.**

1. **The targeted load opens through the window.** `RepositoryReader.LoadBlobsAsync`, given blob keys, works on up to `FootersInFlight` blobs at once, as the full load does. For each it asks the metadata and then opens the blob.
   - A blob's length is not known until its metadata answers. So an open is held to the count alone, as the full load's is ([Amendment 5](#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object)).
2. **Order is the order named.** Each blob is admitted or skipped in the order the caller named it, whichever open answered first, for the reason decision 3 gives. That order need not be the store's listing order.
   - A blob the store does not hold or holds archived is skipped, as before. So is a blob that will not open.
   - A store fault still fails the load once every open in flight has answered. A blob opened and never admitted is disposed.

**Consequences.**

- Through the 30 ms round trip, the 13 blobs load in 256 to 268 ms rather than 1 679 to 1 711 ms, each measured three times.
- A catalogue rebuilt from an object store gains, whether for a restore source, an adoption or a heal. So does a replica's proof after a sync.
- Through a peer, the opens wait their turn in its client, one request at a time, as they did.
- The requests are unchanged: four a blob. A store sees up to eight blobs opened at once, as it does from the full load.

**What remains.** A replica's proof reads one record of each blob it opened, one blob after another.

> **2026-12 ([ADR-0245](0245-a-read-back-proves-eight-blobs-at-a-time.md)):** a replica's proof now reads the records of up to eight blobs at once.

**Tests.** `Repository.Tests/EndToEnd/BlobLoadReadAheadTests`:

- Through a store with a round trip, a targeted load holds eight reads at once, and a load one wide holds one.

  > **2026-12 ([ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** An open asks for its envelope beside its footer, so the test counts sixteen reads held at once, and two one wide.
- A blob is named before its copy, which lists before it, and its reads are held until the copy's have begun. It still serves every record the two share, as a load one at a time does.
- Two blobs that will not open and one the store does not hold are skipped in the order named. The rest load as a load one at a time loads them.
- A read that fails fails the load and leaves no read running.

A load that drops the dispose of a blob opened and never admitted still passes. Disposal only zeroes key material, which no test can read. The window's own release is held by `Storage.ContractTests/ListingReadAheadTests`.

## Amendment 8 (2026-12) — a direct-ship run retires at every destination it wrote at once

**Context.** A direct-ship run writes its own journal record to each destination it reaches. So the checkpoint it has just settled in the set's metadata store is settled there too. The sync after the run skips, because the run left each pair level, so the run retires at those destinations itself ([ADR-0098](0098-a-store-retires-what-its-own-checkpoints-carry.md)). It retired at the first destination, then at the next. Each retirement lists that destination's checkpoints and journal, opens what it has not read, reads each settled delta and deletes it. Every one of those requests is a round trip through that destination alone, and the run waited out each destination's in turn. Through a 30 ms round trip, a run that wrote two destinations spent 403 to 413 ms between its last put and its last retirement delete, each measured three times.

**Decision.**

1. **Every destination at once.** `Agent/BackupRunner` starts the retirement at every destination the run wrote together, and waits until each has answered. Each judges from what it holds, as before, and nothing it judges depends on another destination.
2. **A retirement deferred at one destination is deferred there alone.** A destination whose retirement fails keeps its deltas until a later run, as before. The others finish theirs.
3. **Nothing written is shared.** Each retirement has a retirer of its own. The checkpoint coverage they share takes a lock on every read and write of it, and the credential is only read.

**Consequences.**

- Through the same round trip, the same run spends 212 to 229 ms between its last put and its last retirement delete, each measured three times. A run's retirement now takes as long as its slowest destination's, rather than the sum of them all.
- What a run retires, and where, is unchanged. So are the requests. Each destination still sees at most eight at once from its own retirer ([Amendment 6](#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time)).
- The run holds the set gate until every retirement has answered, as it held it until the last one had.

**Alternatives considered.**

- **List the plane once for every destination.** Each retirement still lists the deltas the set's metadata store holds, so that it retires only what the store has let go. That listing is of the hub's own disk. Sharing it would save one local listing a destination, at the cost of every retirement agreeing on when it was read.

**Tests.** `Hosts.Tests/DirectShipRetirementAheadTests`. A set ships straight to two local paths, and its third run settles the checkpoint its second wrote.

- Each delta delete a destination is asked is held, and both destinations hold one at once. It was red before the change, at one destination at a time. Every carried delta goes, from the metadata store and from both destinations.
- A destination whose deletes fail at once keeps every carried delta. The other, whose deletes are each held for 500 ms, still retires all of them before the run ends.

Each mutant turns a test red:

| Mutant | Tests red |
|---|---|
| one destination after another | 1 |
| the retirements not awaited | 5 (three in `Hosts.Tests/DeltaRetirementServiceTests`) |
| only the first retirement to answer awaited | 1 |
| the first destination only | 3 (one in `Hosts.Tests/DeltaRetirementServiceTests`) |

## Amendment 9 (2026-12) — a compaction opens eight candidates at a time

**Context.** A compaction rewrites the live records of each candidate into fresh blobs ([ADR-0067](0067-the-keyless-compactor.md)). Since [ADR-0256](0256-a-compaction-reads-each-candidates-live-records-in-runs.md) it reads a candidate's live records in runs, but it opens each candidate first, and it opened them one after another. An open asks the store's metadata for the blob's length, then reads the footer's locator, the footer and the envelope: four round trips before the first run. ADR-0256's What remains counted them: in its four-candidate shape, 12 of the 16 reads opened a candidate.

The compaction reads through the set's ship sink, which reads an object store where the set writes through one ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md)). A pass takes up to 256 MiB of candidates, which may be a few large blobs or hundreds of small ones. Through a 30 ms round trip, 32 candidates of six records of 1 KiB, every other one live, took 5 153 to 5 184 ms to compact, four fifths of it opening them.

**Decision.**

1. **The compaction opens through the window.** `BlobCompactor.CompactAsync` works on up to eight candidates at once. For each it asks the metadata and then opens the blob, as the targeted load does ([Amendment 7](#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time)). The candidate being carried is one of the eight, so while it is carried, the seven named after it are opened.
   - A candidate with nothing live is never opened, as before.
   - An open is held to the count alone, since a blob's length is not known until its metadata answers.
2. **Order is the order named.** Each candidate is carried in the order the plan named it, whichever open answered first. The records go into the same destination blobs with the same ordinals, so the output is unchanged, byte for byte.
   - A candidate the store no longer holds, or that will not open, is refused in its turn, with the message it had. The candidates before it have been carried by then, as before.
   - A compaction that stops, because a candidate was refused or a record was damaged, leaves no open running. A candidate opened and never carried is disposed.
3. **The class keys are held under a lock.** The compactor derives each key generation's class key once and holds it for its life. Candidates opening at once ask for those keys together, so the cache is guarded.
4. **No setting.** `BlobCompactor.SourcesInFlight` is internal. A test sets it to one to open one candidate at a time.

**Consequences.**

- The measurements, for the compaction alone, three times each, through a 30 ms round trip:

  | Shape | Time before → after |
  |---|---|
  | four candidates of 128 records of 16 KiB, every other one live | 665–791 → 289–293 ms |
  | 16 candidates of six records of 1 KiB, every other one live | 2 569–2 605 → 643–656 ms |
  | 32 such candidates | 5 153–5 184 → 1 150–1 167 ms |

- The requests are unchanged: a metadata ask and three reads to open a candidate, and the same runs. A store sees up to eight requests at once, as it does from a load: seven opens and one run of the candidate being carried.

  > **2026-12 ([ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** An open asks for its envelope beside its footer, so a store sees up to sixteen requests at once from a compaction, as from a load: the opens' footers and envelopes, or seven opens' and one run.
- The compactor holds up to eight candidates' footers and keys at once, where it held one. A footer is the candidate's record table, so eight are a small part of the 256 MiB a pass may take, and the run held is still one, of the candidate being carried (NFR-PERF-001).

**Alternatives considered.**

- **Open every candidate at once.** A pass may take hundreds of small candidates. It would hold every footer, and send the store every open together. The window bounds both, at the width every load uses.
- **Read the next candidate's runs while this one is carried.** The runs would leave as soon as a candidate opened, rather than in its turn. But a run can be 8 MiB, and the compactor would hold one for each candidate in the window: up to 64 MiB where it holds 8.

**What remains.** A candidate's runs are still read in its turn, one candidate after another. In the 32-candidate shape, they are 32 of the 36 round trips the compaction waits for.

**Tests.** `Repository.Tests/Packing/CompactionReadAheadTests`:

- Through a store with a round trip, a compaction of ten candidates holds eight reads at once, and one wide holds one.

  > **2026-12 ([ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** An open asks for its envelope beside its footer, so the test counts sixteen reads held at once, and two one wide.
- The first of four candidates is held until the others have been asked for. They are still carried in the order named, and the output is what one wide produces, record for record and byte for byte.
- Of six candidates, the second and the fifth are gone, and the second is held while the fifth fails. The second is refused, with the message one wide gives.
- A damaged record in the first of nine candidates stops the compaction while the seven after it are held mid-open. Each of the seven is cancelled, and none is left running.
- Ten candidates of five key generations, opened at once, produce what one wide produces.
- A candidate with nothing live is never asked for.

Each mutant turns a test red:

| Mutant | Tests red |
|---|---|
| one candidate opened at a time | 3 |
| carried in the order the opens come back | 5 |
| the opens not cancelled when the compaction stops | 1 |
| a candidate with nothing live opened | 1 |

Two changes still pass. A compaction that drops the dispose of a candidate opened and never carried passes, since disposal only zeroes key material, as Amendment 7 found. One that drops the lock on its class keys passes too. It races only when two candidates ask for a generation not yet derived at the same moment, which no test can arrange on demand; the five-generation test runs that path.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A full load opens up to eight blobs at once through `Storage.Abstractions/ListingReadAhead` and admits or skips each in listing order; through a 30 ms round trip, 14 blobs load in 221 to 227 ms rather than 1 376 to 1 407 ms |
| 2026-12 | Amendment 1 | The recovery tool opens eight blobs and reads eight snapshots at a time through `Storage.Abstractions/ListingReadAhead`, admitting its blobs in listing order; through a 30 ms round trip, 32 blobs load in 425 to 448 ms rather than 3 104 to 3 121 ms. The Context's count of the tool among the full load's callers is corrected where it stands |
| 2026-12 | Amendment 2 | A catalogue projection and a publication survey read eight snapshots at a time through `Storage.Abstractions/ListingReadAhead`, taking each in listing order; through a 30 ms round trip, 10 snapshots project in 102 to 169 ms rather than 372 to 433 ms, and survey in 95 to 98 ms rather than 354 to 356 ms |
| 2026-12 | Amendment 3 | An index load reads eight deltas and eight checkpoints at a time through `Storage.Abstractions/ListingReadAhead`, opening each in listing order; through a 30 ms round trip, 40 deltas load in 237 to 317 ms rather than 1 345 to 1 441 ms, and 12 checkpoints in 139 to 143 ms rather than 451 to 459 ms |
| 2026-12 | Amendment 4 | A delta retirer reads eight checkpoints and eight settled deltas at a time through `Storage.Abstractions/ListingReadAhead`, judging each in listing order, and deletes one at a time; through a 30 ms round trip, a judgement of 64 settled deltas takes 402 to 432 ms rather than 2 236 to 2 257 ms |
| 2026-12 | Amendment 5 | What `Storage.Abstractions/ListingReadAhead` reads whole it holds to 16 MiB of listed bytes at once, the largest metadata object, reading one larger alone; a fetch of less than the whole object is held to the count alone |
| 2026-12 | Amendment 6 | A delta retirer, `Repository.Index/DeltaRetirer`, deletes up to eight settled deltas at once and reports what it retired in the order it judged it; through a 30 ms round trip, a retirement of 64 settled deltas takes 653 to 679 ms rather than 2 479 to 2 494 ms. Amendment 4's decision 3 carries a scoped note |
| 2026-12 | Amendment 7 | The targeted load, `Repository/RepositoryReader` given blob keys, opens up to eight named blobs at once through `Storage.Abstractions/ListingReadAhead` and admits or skips each in the order named; through a 30 ms round trip, 13 blobs load in 256 to 268 ms rather than 1 679 to 1 711 ms. The Alternatives and What remains carry scoped notes |
| 2026-12 | Amendment 8 | A direct-ship run, `Agent/BackupRunner`, retires at every destination it wrote at once, each judging from what it holds; through a 30 ms round trip, two destinations retire in 212 to 229 ms rather than 403 to 413 ms. Amendment 6's What remains carries a scoped note |
| 2026-12 | Amendment 9 | A compaction, `Repository/BlobCompactor`, opens up to eight candidates at once through `Storage.Abstractions/ListingReadAhead` and carries each in the order named; through a 30 ms round trip, 32 candidates compact in 1 150 to 1 167 ms rather than 5 153 to 5 184 ms. ADR-0256's What remains carries a scoped note |
| 2026-12 | Accepted (related) | [ADR-0257](0257-an-open-reads-a-blobs-envelope-beside-its-footer.md): an open asks for a blob's envelope beside its footer, so it waits two round trips rather than three, and eight opens at once hold up to sixteen reads. The Context, the Consequences, Amendment 9's Consequences and four test bullets carry scoped notes |
