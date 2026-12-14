# ADR-0236 — A publish records its file versions beside the walk

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** NFR-PERF-002 (what the ordered stage needs no record for is done beside it), NFR-PERF-001 (what waits to be recorded is bounded by stated numbers), NFR-PERF-003 (the short-circuit's comparison key is these rows, unchanged), FR-MAN-002 (the catalogue a cache, disposable and rebuildable, unchanged)
**Related:** [ADR-0229](0229-small-files-are-archived-several-at-a-time.md) (Amendment 2, which found the projection serial and fixed after the walk), [ADR-0201](0201-a-snapshots-bookkeeping-waits-in-its-spool.md) (Amendment 4, each captured file's catalogue facts waiting in the spool), [ADR-0010 Amendment 5](0010-local-store-separation.md#amendment-5-2026-10--a-sets-backup-has-the-catalogues-connection-to-itself) (each of a set's jobs on a connection of its own), [ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md) (a folder recorded after the row that reaches it), [ADR-0205](0205-a-versions-contents-are-kept-under-the-version.md) and [ADR-0206](0206-a-versions-contents-are-kept-in-blocks.md) (a version's contents), [ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md) (locations in key order), [ADR-0200](0200-the-background-cpu-limit.md) (the processor limit), [phase-0 §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)

**Built:** every decision ([Amendment 1](#amendment-1-2026-12-11-the-writer-built-and-it-gathers-before-it-writes)). Each new file version is handed to `Repository/VersionWriter` as the walk publishes it, and the projection after the walk waits for it. The writer gathers what it is handed before it opens a transaction, which §3 as first written did not ask for.

---

## Context

[ADR-0229 Amendment 2](0229-small-files-are-archived-several-at-a-time.md) found two costs bounding a publish of many small files. One was a share for each record, which format 12 took ([ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)). The other was the live catalogue's projection. It runs on one thread once the walk is done, so no window reaches it. That record decided neither.

On the build where format 12 is the default, `restore-rate` publishes 80 000 files of 8 000 bytes at concurrency 4 on memory-backed storage. The projection takes 2.10 to 2.72 s of an 11.2 to 12.4 s publish, 18 to 23 %. Scratch probes, not committed, split it:

| Part of the projection | Rows | Time |
|---|---:|---:|
| The locations of the run's index delta | 161 253 | 0.67–1.01 s |
| Each new file version's row | 80 000 | 0.47–0.61 s |
| Each new version's contents | 80 000 | 0.61–0.73 s |
| The snapshot's folders | | 0.17–0.31 s |
| Its blobs, its own rows, its folders' access times | | under 0.02 s |

Each row costs a few microseconds, most of it one statement bound and run. Three ways of making rows cheaper were tried and none moved the publish:
- **32 locations a statement.** It was twice as slow: 1.40 and 1.41 s against 0.67 to 0.75 s.
- **Locations in key order**, as [ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md) writes a forensic rebuild's. Into a fresh catalogue the projection moved within the runs' spread.
- **A new version's contents written without first reading back what it holds.** A new version holds nothing, so the read is wasted. The contents fell from 0.61–0.66 s to 0.46–0.57 s, and the projection within its spread.

> **2026-12-14, noted from [ADR-0211 Amendment 2](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-2-2026-12--a-deltas-locations-are-bound-by-position).** A fourth way did make a row cheaper: binding the location insert by position rather than by name. About half of each location's cost was the provider looking up and copying its ten parameters' names. Alternated for ten rounds, the projection fell from a median of 1.09 to 0.68 s, faster in every round. The locations stay after the walk, under §4.

So the rows cost what they cost, and what can move is when they are written. The walk keeps about three of four cores busy ([ADR-0229 Amendment 2](0229-small-files-are-archived-several-at-a-time.md)). The projection keeps one busy once the walk is done.

A scratch build, not committed, recorded each new version's row and contents through a second connection while the walk ran. Alternated five times with the build before:

| | Publish | Projection | Processor |
|---|---|---|---|
| Versions recorded after the walk | 12.23, 11.92, 11.16, 11.65, 12.43 s | 2.29, 2.31, 2.10, 2.17, 2.72 s | 27.48, 26.15, 24.26, 25.54, 26.59 s |
| Versions recorded beside the walk | 12.13, 11.16, 10.50, 11.01, 10.61 s | 1.40, 0.96, 1.15, 1.08, 0.98 s | 30.25, 28.27, 25.93, 27.28, 26.07 s |

The median publish fell from 11.92 to 11.01 s, 8 %, and the median projection from 2.29 to 1.08 s. The processor time rose by a median of 1.1 s. The writer had finished within 15 ms of the walk's end.

Building it showed two things this record must settle:
- SQLite lets one connection write at a time. The first scratch build began the projection's own writes before the writer beside it had finished. The projection waited until its statement's time ran out, then failed with the catalogue locked.
- A transaction held open while the writer waits for the walk holds the catalogue's one write lock for that long. A set's sync, retention and deletion each write the catalogue through a connection of their own, beside its backup ([ADR-0010 Amendment 5](0010-local-store-separation.md#amendment-5-2026-10--a-sets-backup-has-the-catalogues-connection-to-itself)).

## Decision

### 1. A new file version is recorded as the walk publishes it

As the walk publishes a file version no earlier snapshot created, it hands the version to a writer beside the walk. The writer records the version's row, its contents, and the version it was rewritten from, as the projection records them now. A version taken unchanged from an earlier snapshot has its rows already and is handed nothing.

The writer has a connection of its own to the set's catalogue. The backup's connection is still asked the walk's questions, through the gate.

### 2. What waits for the writer is bounded

At most 4 096 versions wait, and at most 65 536 objects of their contents. The walk waits when either bound is reached. A version whose contents alone pass the second bound waits until nothing else does, then goes alone. The captured-file spool of [ADR-0201 Amendment 4](0201-a-snapshots-bookkeeping-waits-in-its-spool.md) goes: what it held for the projection is handed to the writer instead.

### 3. The writer holds no transaction while it waits

The writer records whatever is waiting in one transaction, and commits when nothing more is waiting, or at 4 096 versions. It opens the next transaction only when more arrives. A sync, retention or deletion beside the backup therefore waits for one of the writer's transactions at most, never for the walk.

> **Amended 2026-12-11 ([Amendment 1](#amendment-1-2026-12-11-the-writer-built-and-it-gathers-before-it-writes)).** "Only when more arrives" opened a transaction for every 2.8 versions, the writer keeping up with the walk. Once woken, the writer now gathers until 1 024 versions wait or 50 ms have passed, still holding no transaction, and writes them in one. A walk held at either bound of §2, and the projection's wait for the writer, end the gathering at once.

### 4. Everything else is recorded after the walk, once the writer has finished

The projection after the walk records the run's blobs, the locations of its index deltas, the snapshot's own rows, its folders and their access times, as it does now. It first waits for the writer to finish, since only one connection writes at a time.
- **Locations stay after the walk.** A location names a blob, and it is recorded only once the delta carrying it is published. A sync, a restore, or the next backup's reuse could otherwise take a location whose blob was never made durable.
- **Folders stay after the snapshot's row** ([ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md)). Forgetting a snapshot lets go of every folder no recorded snapshot reaches, and a set's retention may run beside its backup.

### 5. A run that does not publish leaves its versions reached by nothing

A run cut short or failed leaves the versions its writer committed. No snapshot reaches them, as none reaches the versions of a forgotten snapshot: forgetting a snapshot lets go of its folders but not of its versions. Nothing asks for a version except through a snapshot's folder, or by an object that a damage trace has already found:
- a path's version is looked up through the folders;
- a rename is found by an identity in the previous snapshot's folders;
- a damage trace names only snapshots and paths that reach a version.

A later run that publishes the same version replaces its row and adds nothing to its contents twice. A failure of the writer fails the projection, as a failed projection does now: after the snapshot is durable, over committed work, in a cache ([architecture 04 §5.1](../architecture/04-concurrency-and-publication.md#51-interruption-at-each-step)).

### 6. A new version's contents are not read back before they are written

A version that holds no block yet is given its contents without first reading what it holds. It is the third of the trials above, kept, since the writer pays for every statement in processor time if no longer in elapsed time.

## Consequences

- A publish of many small files ends sooner after its walk. In the scratch build, the projection fell from a median of 2.29 to 1.08 s, and the publish from 11.92 to 11.01 s.
- The writer takes about 1.1 s of processor time beside the walk, on a core the walk leaves free. On a machine with fewer cores it competes with the walk. The processor limit charges it, being process-wide ([ADR-0200](0200-the-background-cpu-limit.md)).
- A run that does not publish leaves rows behind in the live catalogue. They are reached by nothing, and a rebuild does not make them.
- A new file can share its identity with a version recorded earlier in the same run, as a second name of a hard link does. Its identity lookup then finds that version's row and walks the previous snapshot's folders, instead of answering from the identity index alone. It finds what it would have found.
- A test that holds the walk mid-run can see the versions recorded so far, through another connection.

## Alternatives considered

- **Cheaper rows.** Three ways were tried, under [Context](#context). One statement for many rows was slower; key order and leaving out the read-back stayed within the runs' spread. The last is kept, under §6, for the processor time it saves.
- **Record the locations beside the walk too.** Refused under §4: a location before its delta is published names a blob a reader could take before it is durable.
- **Record the folders beside the walk too.** Refused under §4: a folder recorded before the snapshot that reaches it can be let go of by a retention pass beside the backup.
- **One transaction over the whole walk, on the backup's own connection.** It would keep a failed run's versions out of the catalogue. It would also hold the catalogue's one write lock through the walk, so a set's sync or retention would wait the walk out.
- **Project beside the steps after the walk:** the hints, the standalone copy, the intent's retirement. They take about 0.4 s, so that is all such an overlap could save.

## Building it

1. **The writer, its bound and its transactions; the spool goes.** The tests:
   - a publish's catalogue rows are what the projection after the walk recorded, row for row;
   - versions are seen through another connection while the walk is held mid-run;
   - another connection writes while the walk is held, and is not kept waiting;
   - the walk waits at each bound;
   - a run cut short leaves versions reached by nothing, and the next run's lookups, snapshots and restores are as before;
   - the projection's own writes begin only once the writer has finished.
2. **Measured.** `restore-rate` at formats 12 and 2, against the build before. This record is then amended with what it bought.

> **2026-12-11:** both done, in one change ([Amendment 1](#amendment-1-2026-12-11-the-writer-built-and-it-gathers-before-it-writes)).

## Amendment 1 (2026-12-11): the writer built, and it gathers before it writes

Every decision is built, and the publish measured against the build before. The writer as §3 first described it opened a transaction for every 2.8 versions it was handed. It now gathers first, and §3 says so.

**What is built.**
- `Repository/VersionWriter` takes each new version the walk hands it, with its contents, and records it through a connection of its own to the catalogue's file, opened by `Repository.Catalogue/Catalogue`'s `Beside`. It also records the version a rewritten one shares its contents with. At most 4 096 versions and 65 536 objects of their contents wait, and the walk waits at either bound. A version whose contents alone pass the second bound goes alone once nothing else waits (§1, §2).
- Once woken, it gathers until 1 024 versions wait or 50 ms have passed, holding no transaction, and then writes what waits in one. It commits when nothing more waits, or at 4 096 versions. A walk held at either bound, and the wait below, end the gathering at once. A walk the writer finds already held is not gathered for at all (§3).
- `Repository/SnapshotPublication` hands the writer each version the walk creates, at the point the captured-file log was written before. Step 9 waits for the writer, then projects the rest as before. A writer that failed fails that wait, after the snapshot is durable (§4, §5).
- A version that holds no block of contents yet is given its contents without reading back what it holds (§6).
- The captured-file log of [ADR-0201 Amendment 4](0201-a-snapshots-bookkeeping-waits-in-its-spool.md) is gone. `Repository/RecordTableSpill` still sweeps one an older build left.
- `Repository/PublicationOrchestrator` has a hook a test sets to hold the writer before each transaction it opens.

**What holds it.** Red first as compile errors: no `VersionWriter`, and no hook on the orchestrator.
- `Repository.Tests/VersionWriterTests`: versions recorded in the order handed, a finish waiting for them; no transaction held while nothing waits; the walk waiting at each bound; a version past the contents bound going alone; what is handed gathered before a transaction opens, and written once the window closes; a walk held at a bound ending the gathering, and a walk held before the writer begins to gather not gathered for; a failed writer failing its finish and holding the walk no longer; a disposed writer recording nothing more.
- `Repository.Tests/VersionsBesideTheWalkTests`: a publish's versions recorded as before; seen through another connection while the walk is held; another connection writing meanwhile without waiting for the walk; a run cut short leaving versions no snapshot reaches, and the next run's lookups and restores as before; a publish returning only once the writer has finished.
- `Repository.Tests/SpilledRecordTableTests` now holds the sweep of what a crashed session left beside its spill, the old log included, which the log's own tests held before.

**§3 as first built.** It wrote what waited and committed whenever nothing more did. The writer kept up with the walk, so it was woken, wrote two or three versions and committed, over and over: 28 557 transactions for 80 000 versions. Alternated five times with the build before, at format 12:

| Format 12, medians of five | Before | Versions beside the walk, ungathered |
|---|---:|---:|
| Publish | 11.71 s | 11.51 s |
| Projection | 2.32 s | 1.05 s |
| Walk | 8.28 s | 9.18 s |
| Processor | 25.23 s | 27.65 s |

The projection halved, and the walk took most of it back. Gathering took the transactions to 124 at format 12 and 110 at format 2.

**Measured, gathering.** `restore-rate` publishes 80 000 files of 8 000 bytes at concurrency 4 on memory-backed storage. Alternated with the build before:

| Medians | Before | Versions beside the walk |
|---|---:|---:|
| Format 12, five runs each: publish | 10.83 s (10.63–12.06) | 9.55 s (9.49–10.36) |
| projection | 2.21 s | 1.06 s |
| walk | 7.72 s | 7.55 s |
| processor | 23.19 s | 22.92 s |
| Format 2, ten runs each: publish | 9.97 s (9.34–11.75) | 9.65 s (8.23–10.58) |
| projection | 2.15 s | 1.07 s |
| walk | 6.77 s | 7.68 s |
| processor | 20.99 s | 22.53 s |

- **At format 12**, the format this build creates, the publish is 12 % shorter. The projection halved, and the walk and the processor time stayed where they were. The scratch build's 8 % is bettered.
- **At format 2**, the publish moved within its spread. The walk took back most of what the projection gave up, and the processor time rose by a median of 1.5 s. Neither is attributed: the writer's work is the same at both formats, and five runs at format 2 spread over 2 s.

**Found by CI.** As first pushed, the writer could begin to gather after the walk had reached a bound and found no one gathering to wake. The walk hands nothing more until the writer takes one, so both waited out the window. On a busy Windows runner, the walk reached the bound in that gap. The writer now gathers only while the walk has room, and a test that hands three versions at once reached the gap in every one of three runs without that check.

**Mutants.** Seventeen were run against the tests above, and the incremental, folder-reuse and damage-reach suites where the publish reaches them. Sixteen fail them:
- each bound, and a version past the contents bound never going alone;
- one transaction held until the writer finishes;
- a finish that throws nothing, a failed writer that keeps taking, a stopped writer that still queues, and a disposed writer that records what waits;
- the writer sharing the backup's connection, the walk handing nothing, and the projection not waiting for the writer;
- no gathering, a window that never closes, a gathered number never reached, a walk held at a bound waking no one, and a walk already held gathered for.

One does not: a new version's contents read back before they are written (§6). Reading back a version with no block yet returns nothing, so the rows are the same and only the time differs.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A publish hands each new file version to a writer beside the walk, which records its row and contents through a connection of its own. At most 4 096 versions and 65 536 objects of their contents wait. The writer holds no transaction while it waits. The projection after the walk waits for it, then records the locations, the snapshot's rows and its folders as before. A run that does not publish leaves versions reached by nothing, as a forgotten snapshot does. Measured in a scratch build: the projection of 80 000 small files from a median of 2.29 to 1.08 s, the publish from 11.92 to 11.01 s, for about 1.1 s more processor time. Specified only; [Building it](#building-it) orders the slices. |
| 2026-12-11 | Built | [Amendment 1](#amendment-1-2026-12-11-the-writer-built-and-it-gathers-before-it-writes): every decision built. `Repository/VersionWriter` records each new file version beside the walk through a connection of its own, gathering until 1 024 versions wait or 50 ms pass before each transaction (§3 amended: as first built it opened 28 557 transactions for 80 000 versions); `Repository/SnapshotPublication` waits for it before the projection; the captured-file log is gone. `restore-rate`, 80 000 small files: at format 12 the publish from a median of 10.83 to 9.55 s, the projection from 2.21 to 1.06 s, processor time unchanged; at format 2 within the runs' spread, 9.97 to 9.65 s. Held by `Repository.Tests/VersionWriterTests` and `Repository.Tests/VersionsBesideTheWalkTests`; 16 of 17 mutants killed, the survivor cost-only. |
| 2026-12-14 | Noted | [ADR-0211 Amendment 2](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-2-2026-12--a-deltas-locations-are-bound-by-position) binds the location insert by position; the projection of 80 000 small files from a median of 1.09 to 0.68 s. A note at the context's list of what was tried. Nothing here changes. |
