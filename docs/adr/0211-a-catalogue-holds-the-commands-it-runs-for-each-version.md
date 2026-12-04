# ADR-0211 — A catalogue holds the commands it runs for each version

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each version a rebuild walked, and each record a footer named, prepared its statements again); NFR-PERF-001 (what is held is fourteen commands, whatever the repository); NFR-PERF-010 (amended by [Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held): the reuse lookup a publish makes for each segment and manifest is prepared once)
**Related:** [ADR-0010](0010-local-store-separation.md) (the catalogue is a SQLite file of its own), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (the scan's file beside it), [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) (the walk's reads, the cost before this one), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The catalogue: `Repository.Catalogue/Catalogue` holds the commands for a version's row and contents, an object's location, a folder's entries, its access time and a chain's continuation, and counts every command it makes.
- The scan: `Repository.Catalogue/Forensic/ForensicScan` holds the commands for what it found, what the walk needs, and the trees walked, and counts the same.
- The dedup lookups ([Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held)): `Repository.Catalogue/Catalogue` holds the reuse candidate's query, the query for a writer's own copy, and the note that an object was verified, each joined to the batch open at the call.
- The tests: `Repository.Tests/CataloguePreparedCommandTests` — recording more versions, in a batch or alone, and a scan's lookups for more versions, make no more commands, nor does asking the dedup gate's three questions of more segments; `Repository.Tests/ForensicRebuildCostTests` — twice the files walked make no more of the catalogue's commands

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

The catalogue holds the three commands the dedup gate runs for a segment:

- the reuse candidate's query;
- whether a writer holds a live copy of its own, asked when the candidate is another writer's;
- the note that an object was read back and verified.

Each is made the first time it is asked for, joined to the batch open at the call, and disposed with the catalogue, as §1's are. The gate reaches the catalogue through one lock, so no two calls share a held command at once. Whether an object has any live location, which no publish asks, is made at each call as before.

### Consequences

- `restore-rate` publishes 80 000 files of 8 000 bytes as one snapshot through a catalogue. Run alternately with the build before, on memory-backed storage ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)), the publish takes 18.1 and 19.8 s at format 10 where it took 25.3 and 25.8, and 15.8 and 18.2 s at format 2 where it took 21.8 and 21.9. That is about a quarter of the publish, 60 to 80 µs a file. The restore that follows did not move.
- A catalogue holds three more commands, for as long as it is open.

`Repository.Tests/CataloguePreparedCommandTests` asks all three of 200 segments, in a batch and alone. It makes no more commands than asking of one did, where it made five a segment.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The catalogue and the scan hold the commands they run for each version, record, folder piece and tree, and count every command they make. Set in `Repository.Catalogue/Catalogue` and `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/CataloguePreparedCommandTests` and `Repository.Tests/ForensicRebuildCostTests`. |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held): the three lookups the dedup gate makes for each segment and manifest a publish writes are held, and join the batch open at the call. Set in `Repository.Catalogue/Catalogue`, held by `Repository.Tests/CataloguePreparedCommandTests`. |
