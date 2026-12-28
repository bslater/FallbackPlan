# ADR-0231 — A restore's read ahead fills its next batch beside it

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-009 (the located, coalesced read this rides; one read a blob, unchanged), NFR-PERF-001 (what the read ahead holds is bounded by stated numbers), FR-RST-004 (the receipt in plan order, unchanged), FR-RST-002 (each file verified before it is reported, unchanged), FR-RST-008 (a resumed run leaves what it finds in place, unchanged)
**Related:** [ADR-0068](0068-the-catalogue-directed-restore-read.md) (the read ahead), [ADR-0230](0230-small-files-are-restored-several-at-a-time.md) (§4, the reader serving several reads at once; Amendment 1, which named the executor's own work for each file as the next target), [ADR-0227](0227-a-restore-asks-the-catalogue-where-a-record-is-once.md) (the catalogue asked once a record), [ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md) (record keys opened ahead), [ADR-0109](0109-a-restore-cut-short-is-resumed.md) (resumption), [ADR-0200](0200-the-background-cpu-limit.md) (the processor limit), [phase-0 §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)

**Built:**
- §1, the location source asked under a lock of its own, in `Repository/RepositoryReader`.
- §2 and §3, the next batch filled on the thread pool while the restore works through the one before, and stopped and waited for when the run ends, in `Restore/RestoreExecutor`.
- The tests: `Repository.Tests/EndToEnd/ReadAheadBesideTheRestoreTests` (the next batch asked for while the restore is held in the first; a stopped run returning only once its read ahead has stopped; a read from what the reader holds not held up by the location source answering another; under a budget that evicts, every file its bytes and the receipt in plan order; a resumed run over both batches leaving what it finds in place) and `Repository.Tests/EndToEnd/SeveralReadsAtOnceTests` (the location source never asked while it is answering, the read-around path included).

---

## Context

[ADR-0230 Amendment 1](0230-small-files-are-restored-several-at-a-time.md#amendment-1-2026-12-the-window-measured-and-held-back) held the window of small files back and named the next target: the executor's own work for each file, attributed. Scratch probes of `restore-rate`'s 80 000 files of 8 000 bytes on four cores, with a folder of parts as the service keeps, split one file's 131 µs at format 10 into:

| Stage | Format 10 | Format 2 |
|---|---:|---:|
| Reading its manifest from the read ahead | 52–54 µs | 26–27 µs |
| Writing its content into the spool and verifying it | 44–45 µs | 41–42 µs |
| The checks at its destination, the move into place, its metadata and its receipt item | 13 µs | 13 µs |
| Its path resolved and checked against the run's own spools | 8.8 µs | 8.2 µs |
| The names the target takes for one, the manifest decoded, its folder | 7.5 µs | 7.7 µs |

Almost all of the first row is waiting. The read ahead ([ADR-0068](0068-the-catalogue-directed-restore-read.md)) fills a batch of up to 1 024 items: their manifests located and fetched, read and decoded, their segments located and fetched, and at format 10 their record keys opened ([ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md)). Only then does the restore take the first of them. A batch took 56 ms at format 10, 37 of it fetching the segments and opening their keys, and 28 ms at format 2. The restore did nothing else meanwhile, so 4.5 s of a 10.5 s loop at format 10, and 2.3 s of 8.3 at format 2, was the loop waiting for its next batch.

The reader has served several reads at once since [ADR-0230](0230-small-files-are-restored-several-at-a-time.md) §4, under one lock over what it holds for the run. The location source was asked under that lock too, because a catalogue answers through its one connection. A scratch build that filled the next batch on the thread pool showed what that costs: the restore's own reads waited at the lock while the batch ahead asked the catalogue, about 6 µs a question and 2 048 questions a batch, and the content stage went from 45 to 80 µs a file. The restore took 10.4 s at format 10 against 11.0, and 9.7 s at format 2 against 8.3. With the catalogue asked under a lock of its own, the same build took 7.6 s and 6.3 s.

## Decision

### 1. The location source is asked under a lock of its own

The reader asks its location source one question at a time, as it did, and under a lock that guards nothing else. What the reader holds for the run is still taken and added to under its own lock, held for the take and nothing longer. A read that the reader can serve from a location it remembers and runs it holds does not wait while another read's question is answered. The read-around path asks under the same lock as every other question.

An answer from a source that was replaced while it was asked is not remembered against the one that replaced it.

### 2. The next batch is filled while the restore works through the one before

As the restore takes a batch, the read ahead starts filling the next on the thread pool, from where the batch it took ends. It fills it exactly as it filled one before: in plan order, bounded by items and by bytes, with the same reads, the same prefetches and the same key opens. The restore takes the next batch only once it is filled, and reads from it what it would have read one batch at a time. Whatever filling it threw is thrown where the restore takes it, where filling it then would have thrown it.

A batch the restore has passed, because the items it covers were refused before their manifests were read, is not used: the read ahead fills one from where the restore is.

At most two batches are held: the one the restore is in and the next. Each is bounded as before, at 1 024 items and at half the reader's prefetch budget in segment bytes, so the two together are within the budget, beside the keys opened ahead, whose capacity of 8 192 is four times two batches of files of one segment. A batch filled ahead can still let go of runs the batch before it has not yet given up, where a batch overshoots its half by its last prefetch. The restore then reads them again as it reaches them, one file at a time, and nothing it restores changes.

### 3. A run returns only once its read ahead has stopped

A batch the restore never reaches, because the run was stopped or ended early, is stopped and waited for before the run returns, however the run ends. Nothing the run started reads from the store or asks the catalogue once the run has returned. What stopped the batch, or what it threw, is not reported: the restore never reached the items it covered.

### 4. What a resumed run finds in place is decided ahead of the restore, as before

A resumed run decides where it finds each file already landed as the read ahead reaches it, so none of its content is read ([ADR-0109](0109-a-restore-cut-short-is-resumed.md)). That was always before the files ahead of it in the same batch had landed. It is now also before the files of the batch before it have all landed. What the run decides is the same: a file found where the run would land it holds the snapshot's content, whoever put it there. The decisions and the folders listed for copies beside a file are kept where the batch ahead and the restore can both reach them at once.

### 5. The cores are a restore's to use, as before

The batch ahead runs on the thread pool, its key opens on the processor's cores as [ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md) §4 has them. A restore a person starts is never paced. A drill or a verification paced by the CPU limit ([ADR-0200](0200-the-background-cpu-limit.md)) is charged for what the batch ahead spends, as for any other work, and waits accordingly. The work is the same as before; only when it is done moves.

## Consequences

**Positive**
- `restore-rate`'s 80 000 files of 8 000 bytes, with a folder of parts as the service keeps, alternated three times with the build before on memory-backed storage:

  | | Before | After |
  |---|---|---|
  | Format 10, restore | 10.56, 10.48, 10.78 s | 7.00, 7.19, 7.08 s |
  | Format 10, processor | 16.44, 16.37, 16.85 s | 17.31, 17.41, 17.23 s |
  | Format 2, restore | 8.20, 8.08, 9.35 s | 6.49, 6.45, 6.72 s |
  | Format 2, processor | 9.04, 8.79, 10.13 s | 9.71, 9.70, 9.87 s |

  A third off at format 10 and a fifth or more at format 2, for about the same processor time: the work is the same, and the batch's share of it now runs beside the restore. The reads are the same, 249 or 250 coalesced reads either way, and every one of the 80 000 data records' keys is still opened ahead. Format 10 now restores in 1.08 times format 2's time, where it took 1.3.
- A drill and a verification restore through the same executor and reader, and their batches are filled ahead too.

**Negative**
- A restore holds two batches' manifests instead of one: at most 2 048 records' plaintexts, each no more than the 16 MiB a manifest may be, and in practice a few hundred bytes for a small file.
- A stop now waits for the batch ahead to reach its next await. A key-opening pass already under way runs to its end, a batch's worth at most.

## Alternatives considered

- **Restore several files at once** ([ADR-0230](0230-small-files-are-restored-several-at-a-time.md)). Measured and held back: a window of eight bought 7 to 14 % for 30 to 60 % more processor time, because the executor's own work for each file stayed on one task. Filling the next batch beside the restore takes that work's largest piece off the task without changing the executor's order, its receipt or its resumption.
- **Smaller batches.** A smaller batch waits for less, but as often, and coalesces less: it asks for each blob's stretch in more reads, which is what NFR-PERF-009 bounds.
- **Fill the next batch beside the restore, with the catalogue still asked under the reader's one lock.** Measured: it moved the wait from the batch onto every read the restore made, and was slower at format 2 than one batch at a time.
- **Ask the catalogue through a connection of the read ahead's own.** It would let questions be answered at once, but a catalogue's questions are about 6 µs, and two connections to one file would each keep their own cache of its pages. One question at a time, off the reader's lock, is enough.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A restore's read ahead fills its next batch on the thread pool while the restore works through the one before, at most two batches held, each bounded as before; the restore takes a batch only once it is filled and reads from it what it read one batch at a time; a run returns only once its batch ahead has stopped. The reader asks its location source one question at a time under a lock of its own. Built: `Repository/RepositoryReader`, `Restore/RestoreExecutor`; held by `Repository.Tests/EndToEnd/ReadAheadBesideTheRestoreTests`. |
| 2026-12 | Accepted (related) | [ADR-0248](0248-a-restore-plan-reads-eight-manifests-at-a-time.md): the plan a run comes after reads up to eight of its manifests at once too, each batch found in plan order before it is read and judged in plan order. `Restore/RestoreBlobSet` |
