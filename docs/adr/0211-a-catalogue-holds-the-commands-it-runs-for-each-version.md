# ADR-0211 — A catalogue holds the commands it runs for each version

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each version a rebuild walked, and each record a footer named, prepared its statements again); NFR-PERF-001 (what is held is fourteen commands, whatever the repository); NFR-PERF-010 (amended by [Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held): the reuse lookup a publish makes for each segment and manifest is prepared once); NFR-PERF-004 (amended by [Amendment 3](#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position): where a record is, which a restore asks of each record it reads, is bound by position)
**Related:** [ADR-0010](0010-local-store-separation.md) (the catalogue is a SQLite file of its own), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (the scan's file beside it), [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) (the walk's reads, the cost before this one), [ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md) (the locations left on the projection after a publish's walk, [Amendment 2](#amendment-2-2026-12--a-deltas-locations-are-bound-by-position)), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The catalogue: `Repository.Catalogue/Catalogue` holds the commands for a version's row and contents, an object's location, a folder's entries, its access time and a chain's continuation, and counts every command it makes.
- The scan: `Repository.Catalogue/Forensic/ForensicScan` holds the commands for what it found, what the walk needs, and the trees walked, and counts the same.
- The dedup lookups ([Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held)): `Repository.Catalogue/Catalogue` holds the reuse candidate's query, the query for a writer's own copy, and the note that an object was verified, each joined to the batch open at the call.
- A delta's locations ([Amendment 2](#amendment-2-2026-12--a-deltas-locations-are-bound-by-position)): `Repository.Catalogue/PositionalStatement` is the location insert, prepared once on the catalogue's connection and bound by position.
- The lookups for each record ([Amendment 3](#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position)): where a record is, the reuse candidate, whether a writer holds its own copy, and the note that an object was verified are each a `Repository.Catalogue/PositionalStatement`, read in place and reset after every run.
- The tests: `Repository.Tests/CataloguePreparedCommandTests` — recording more versions, in a batch or alone, and a scan's lookups for more versions, make no more commands, nor does asking the dedup gate's three questions of more segments; `Repository.Tests/ForensicRebuildCostTests` — twice the files walked make no more of the catalogue's commands; `Repository.Tests/LocationBindingTests` — a delta's locations allocate nothing for each, prepare nothing more, and hold what the delta gave them; `Repository.Tests/LookupBindingTests` — each of those lookups allocates only its answer, and a failed step leaves its statement to run again

---

## Context

The catalogue made a command for each statement it ran, at each call. SQLite prepares a command's statement when it first runs it: it parses the text and plans it. So every call prepared its statements again.

For each version a forensic walk records, that was six:

- the catalogue's row for the version;
- for its contents, a read of what the version holds, the next block's number and the block itself;
- in the scan, where the manifest was found and a note of what the version needs.

For each record a footer names, the catalogue's location for it was three more: its blob, its writer and the location. Each folder the walk reaches added its entries and access time, and each tree its two notes.

Timed inside `rebuild-rate 4000 10 changing`, preparing the version's row was 8 µs of the 22 the call took. After [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md), the walk cost 93 to 104 µs a version at that size. A capture records each version and each location through the same calls.

## Decision

### 1. What runs for each version, record, folder or tree is held

The catalogue and the scan each hold a command for each statement they run once a version, a record, a folder piece or a tree. The command is made the first time its text is asked for, joined to the transaction open at each call, and disposed with the catalogue or the scan.

- **The catalogue:** a version's row; its contents (the read, the next block and the insert); an object's location; a folder piece's entries; a folder's access time; a chain's continuation.
- **The scan:** what a footer found; where an object was found; what the walk needs; what a data footer strikes; whether a tree was walked, and noting that it was.

Statements run once a blob, a snapshot or a lookup are made at each call as before. Holding them would save nothing a pass can measure.

> **2026-12-14, later, amended by [Amendment 3](#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position).** The lookups a restore makes for each record it reads, and the dedup gate's for each segment a publish writes, are no longer held commands either. Each is a statement of its own, prepared once and bound by position, and reads its rows where SQLite holds them.

> **2026-12-14, amended by [Amendment 2](#amendment-2-2026-12--a-deltas-locations-are-bound-by-position).** An object's location is no longer a held command. It is a statement of its own, prepared once as before, and bound by position, so a run no longer looks up and copies each of its parameters' names.

> **2026-12, amended by [Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held).** Not every lookup. A publish asks the dedup gate's for every segment and manifest it writes, one file after another, and holding those does measure. They are held too. [ADR-0227](0227-a-restore-asks-the-catalogue-where-a-record-is-once.md) holds the lookup a restore makes for every record it reads, for the same reason.

### 2. Every command made is counted

The catalogue and the scan each count every command they make (`CommandsPrepared`). That is how many statements they have prepared, apart from a held one run again. A test asserts on this count, not on a time.

## Consequences

- `rebuild-rate 4000 10 changing`, measured against [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)'s build:
  - the pass takes 3.80 to 4.16 s where it took 6.69 to 6.73;
  - the walk costs 59 to 64 µs a version where it cost 98 to 104;
  - the pass runs at 19 380 to 21 232 records/s where it ran at 11 990 to 12 055.
  - The footers' phases fall too, because each record's location is prepared once.
  - Figures at 80 000 files are in [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012).
- A capture records versions and locations through the same held commands, so it prepares less. This record does not measure what that saves.
- A catalogue holds eight commands, ten statements prepared, and a scan six, for as long as each is open.
- A held command is not disposed by its caller. A method that reads through one finishes its reader before the method returns.

## Alternatives considered

- **A field for each command.** One field per statement, each disposed by name. A map keyed by the statement's text keeps the making, the joining and the disposing in one place.
- **A statement cache in the data provider.** `Microsoft.Data.Sqlite` keeps a command's statements prepared for as long as its text is not changed, and keeps none between commands.
- **Insert many rows in one statement.** Fewer statements would run, not just fewer be prepared. But it changes what each call writes and when, and the batch's commits are counted in versions ([ADR-0209 Amendment 1](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md#amendment-1-2026-12--a-walk-resumes-at-the-folders-it-had-not-committed)).

## Amendment 1 (2026-12) — the lookups a publish makes for each segment are held

§1 left a lookup made at each call: run once a lookup, holding it would save nothing a pass can measure. That holds for a rebuild, which asks few. It does not hold for a publish.

A capture writes one file after another. For every segment it prepares and every manifest it appends, the dedup gate asks the catalogue for a reuse candidate (NFR-PERF-010). That is two lookups for a small file, each on that file's path. A profile of `restore-rate` publishing 20 000 files of 8 000 bytes put 1 058 samples in the reuse lookup, about seven in ten of them in SQLite preparing its statement again.

### What is held

> **2026-12-14, amended by [Amendment 3](#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position).** The three are still prepared once, and no longer held commands: each is a statement bound by position, run in the transaction the connection has open.

The catalogue holds the three commands the dedup gate runs for a segment:

- the reuse candidate's query;
- whether a writer holds a live copy of its own, asked when the candidate is another writer's;
- the note that an object was read back and verified.

Each is made the first time it is asked for, joined to the batch open at the call, and disposed with the catalogue, as §1's are. The gate reaches the catalogue through one lock, so no two calls share a held command at once. Whether an object has any live location, which no publish asks, is made at each call as before.

### Consequences

- `restore-rate` publishes 80 000 files of 8 000 bytes as one snapshot through a catalogue. Run alternately with the build before, on memory-backed storage ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)), the publish takes 18.1 and 19.8 s at format 10 where it took 25.3 and 25.8, and 15.8 and 18.2 s at format 2 where it took 21.8 and 21.9. That is about a quarter of the publish, 60 to 80 µs a file. The restore that follows did not move.
- A catalogue holds three more commands, for as long as it is open.

`Repository.Tests/CataloguePreparedCommandTests` asks all three of 200 segments, in a batch and alone. It makes no more commands than asking of one did, where it made five a segment.

## Amendment 2 (2026-12) — a delta's locations are bound by position

§1 holds the command for an object's location, so SQLite prepares that statement once. A held command still binds its parameters by name each time it runs. `Microsoft.Data.Sqlite` looks each name up in the statement, copies it, and makes a binder for it and a box for its number. A location has ten parameters.

[ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md) left the locations on the projection a publish waits for after its walk: a location is recorded only once the delta carrying it is published. It measured them at 0.67 to 1.01 s of that projection, 161 253 locations for 80 000 small files. Two profiles of `restore-rate` attributed the cost:
- A profile of 40 000 files put 291 samples in the location insert, on the projection's one thread. 139 of them were binding parameters and 151 were running the statement.
- An allocation trace of 20 000 files put about 44 MiB of the publish's 467 MiB in that insert's binders, copied names and boxes.

### What changes

The location insert is a statement of its own, bound by position (`Repository.Catalogue/PositionalStatement`). The catalogue prepares it on its connection at the first location it records, and binds and runs it for each location after that.

- **It joins the open transaction.** SQLite keeps one transaction per connection, so the statement runs in the one `ApplyDelta` holds open. The ledger row's insert has already taken the write lock. No other writer can keep the statement waiting, and it needs no retry.
- **A failed run fails as a command's would.** It throws `SqliteException` with SQLite's code. The statement is reset whether the run succeeded or not, so it is ready for the next location.
- **It is counted and disposed like a command.** It counts as a command made (§2). The catalogue disposes it before its connection, because a connection closed under a statement not yet finalised stays open, and keeps its file, until the statement is.
- **The other held statements still bind by name.** They run on the walk's threads beside other work, once a delta, or once a lookup. This amendment does not measure what binding them by position would save.

> **2026-12-14, later, amended by [Amendment 3](#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position).** Four of those lookups were measured and are bound by position: where a record is, and the three the dedup gate asks.

### Consequences

- `restore-rate 80000 12 4 parts` on memory-backed storage, alternated for ten rounds with the build before ([phase-0 §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)), medians:
  - **The projection:** 0.68 s where it took 1.09, faster in every round by 0.22 to 0.57 s.
  - **The publish:** 9.68 s where it took 10.05, but round by round it moved by a median of −0.17 s (−1.11 to +0.67), faster in six rounds of ten. The walk's own spread between runs is wider than what the projection gives back.
  - **Allocation:** 22.4 KiB a file where it was 25.2, over 17.5 collections where it took 20.5.
  - **The restore** does not apply deltas and did not move.
- `Repository.Tests/LocationBindingTests`:
  - a delta's locations allocate 1 474 bytes each before this change and under 64 after, the median of five deltas of 1 000 locations;
  - a delta prepares no statement beyond its ledger row's;
  - every column holds what the delta gave it, including values past 32 bits;
  - a run that fails throws, and the statement runs again;
  - a position the statement lacks is refused;
  - a disposed catalogue lets go of its file.
- 15 of 15 mutants were killed: 10 on what each position is bound to, plus the statement left open at disposal, the statement prepared again for each location, the reset left out, and a failed run or a failed bind ignored.
- Alternatives:
  - **Several locations a statement** was refused because [ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md) measured it twice as slow.
  - **Parameters named by number through the data provider** (`?1`) was refused because the provider still looks each name up and makes a binder at every run.

## Amendment 3 (2026-12) — the lookups a restore and a publish make for each record are bound by position

[Amendment 2](#amendment-2-2026-12--a-deltas-locations-are-bound-by-position) bound the location insert by position and left the other held statements binding by name, unmeasured. Four of them run once for each record a restore reads or each segment a publish writes:

- **Where a record is.** This is the query [ADR-0227](0227-a-restore-asks-the-catalogue-where-a-record-is-once.md) holds, asked for each record a restore reads. `RepositoryReader` asks it under one lock, so a restore's window of four files waits on it one lookup at a time.
- **The reuse candidate,** and **whether a writer holds a copy of its own**, which the dedup gate asks for each segment and manifest a publish writes ([Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held)).
- **The note that an object was verified,** also from Amendment 1.

Each lookup paid what Amendment 2 measured for the insert: its parameters bound by name at every run. It then read its rows back through a data reader, which makes an object of each value it reads and an array of each blob: the writer's id, the blob's id and its store key. A lookup ranked its rows on those arrays, and copied the winner's again into what it returned. Before this change, `Repository.Tests/LookupBindingTests` measured, as the median of five rounds of 1 000 lookups:

| Lookup | Allocated a call |
|---|---:|
| Where a record is | 776 bytes |
| The reuse candidate, where there is none | 584 bytes |
| Whether a writer holds its own copy | 744 bytes |
| The note that an object was verified | 352 bytes |

### What changes

The four are statements of their own, bound by position, as the location insert is (`Repository.Catalogue/PositionalStatement`). Each is prepared at its first run and disposed before the connection.

- **Rows are read where SQLite holds them.** The statement gives a row's numbers, and its bytes as SQLite holds them until the next step. A lookup ranks the rows by 07 §3's order on those bytes. It copies only the winner's ids into what it returns.
- **Every run is reset.** A lookup resets its statement whether it read every row, needed only the first, or failed. So between calls it holds nothing of the file. A step that fails throws `SqliteException` with SQLite's code, as a command's would.
- **They run in the connection's open transaction,** as the held commands joined the batch open at the call.
- **The ranking is unchanged:** the later generation, then the writer whose id sorts higher, then the later sequence. Both winners are ranked from the same rows as before, the one among all locations and the one among those whose blob is not deleted.
- **What still binds by name** runs once a version, a folder, a tree or a delta's ledger row, or on a path no restore or publish takes for each record.

### Consequences

- `restore-rate 80000 12 4 parts` on memory-backed storage, alternated for ten rounds with the build before ([phase-0 §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)), medians:
  - **The restore's lookups:** 161 250 answered in 0.91 s where they took 1.29, faster in every round by 0.27 to 0.60 s.
  - **The restore:** 5.76 s where it took 5.78. Round by round it moved by a median of −0.14 s (−0.97 to +0.68), faster in six rounds of ten, so what the lookups give back is inside the restore's own spread. Its processor moved by a median of −0.42 s a round.
  - **The publish:** 9.72 s where it took 9.54, a median of +0.12 s a round (−0.47 to +0.72), faster in five rounds of ten. The dedup gate's lookups run on the walk's threads beside other work, and binding them by position does not show in the publish's time.
  - **Allocation:** the restore 35.2 KiB a file where it was 36.4, and the publish 21.3 where it was 22.4.
- `Repository.Tests/LookupBindingTests`:
  - where a record is allocates only the answer, under 256 bytes where it was 776;
  - the reuse candidate where there is none, whether a writer holds its own copy, and the note that an object was verified each allocate nothing, where they allocated 584, 744 and 352 bytes;
  - a step that fails throws, and the statement reads again;
  - a catalogue that answered each lookup lets go of its file when disposed.
- 20 of 20 mutants were killed: the object's id not copied into what either ranked lookup binds; the generation, writer and sequence comparisons each turned; the live winner taken from a deleted blob; the verified flag read as always set; a writer's own copy asked by the object's id, or read as always there; the verified note not run; each of the four statements left open at disposal; each of the three lookups left unreset; a null column read as present; a failed step ignored; and a reset that does nothing.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The catalogue and the scan hold the commands they run for each version, record, folder piece and tree, and count every command they make. Set in `Repository.Catalogue/Catalogue` and `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/CataloguePreparedCommandTests` and `Repository.Tests/ForensicRebuildCostTests`. |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held): the three lookups the dedup gate makes for each segment and manifest a publish writes are held, and join the batch open at the call. Set in `Repository.Catalogue/Catalogue`, held by `Repository.Tests/CataloguePreparedCommandTests`. |
| 2026-12-14 | Amended | [Amendment 2](#amendment-2-2026-12--a-deltas-locations-are-bound-by-position): the location insert is a statement prepared once on the catalogue's connection and bound by position, run in the transaction its delta holds, reset after every run, counted as a command and disposed before the connection. `restore-rate`, 80 000 small files: the projection from a median of 1.09 to 0.68 s, faster in every round; the publish within the walk's spread, 10.05 to 9.68 s. Set in `Repository.Catalogue/PositionalStatement` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/LocationBindingTests`; 15 of 15 mutants killed. |
| 2026-12-14 | Amended | [Amendment 3](#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position): where a record is, the reuse candidate, whether a writer holds its own copy and the note that an object was verified are statements prepared once and bound by position, their rows read where SQLite holds them and each run reset. `restore-rate`, 80 000 small files: the restore's 161 250 lookups from a median of 1.29 to 0.91 s, faster in every round; the restore and the publish within their spread. Set in `Repository.Catalogue/PositionalStatement` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/LookupBindingTests`; 20 of 20 mutants killed. |
