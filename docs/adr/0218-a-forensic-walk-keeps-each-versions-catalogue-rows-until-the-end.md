# ADR-0218 — A forensic walk keeps each version's catalogue rows until the end

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each file version a walk recorded cost the catalogue a lookup by identifier in each of three trees, dearer as the repository grew); FR-MAN-009 (a rebuild still records each version the walk read, and resumes as it did); NFR-PERF-001 (what the walk keeps is kept in the scan's file, not memory)
**Related:** [ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md) (what the footers locate is kept until the end and written in key order), [ADR-0217](0217-a-forensic-walk-notes-what-it-needs-unsorted.md) (what the walk needs is noted unsorted), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (how a rebuild resumes), [ADR-0205](0205-a-versions-contents-are-kept-under-the-version.md) and [ADR-0206](0206-a-versions-contents-are-kept-in-blocks.md) (the contents table), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` keeps each file version's row and what it needs, as the walk records them, at the end of two tables kept in the order kept, gives them back in the order of the catalogue's tables, and lays out its file at layout 5.
- The catalogue: `Repository.Catalogue/Catalogue` writes what the scan kept, a configured number of rows to a transaction, as recording each version one at a time would; counts a version kept elsewhere toward an open batch's next commit; and counts the pages its file has read.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` records no file version in the catalogue as it walks; once every footer it will read is read, it writes the versions' rows and then what they need, after the locations.
- The tests: `Repository.Tests/ForensicVersionRowsTests` — a scan given 64 KiB of cache keeps twenty thousand versions reading under a thousand pages of its file back, a catalogue given as little writes them reading under 2 000 where written in the order the walk met them it read 161 352, and what it holds once they are written is what recording each as the walk met it records, row for row. `Repository.Tests/ForensicResumeTests` — the catalogue holds no file version as the data footers are listed and every one the footers name at the end; a rebuild cut short while it writes them resumes there; a scan file at layout 4 starts over.

---

## Context

The walk recorded each file version it read in the catalogue as it read it: a row in the versions table, an entry for it in that table's identity index, and its contents in the contents table. All three are kept by the version's identifier, a content hash, so each version landed on leaves of its own in each. The forensic walk leaves a version's identity unset, so the index is kept by the identifier too. Once the tables outgrew the catalogue's page cache, each version read those leaves back.

At 80 000 files, ten versions of each, the walk missed the catalogue's cache 1 528 013 times, 1.9 times a version. The scan's own file missed 326 396 times. Of the catalogue's misses, the versions' rows and their index came to 923 629, the contents to 551 462, and the folders to 45 642. With the index dropped for the probe, the rows came to 420 291 and the walk took 89 µs a version where it took 106.

Nothing reads either table before the rebuild ends. A folder's listing reads the versions table through a left join, so a folder read while the walk goes on lists its files all the same.

## Decision

### 1. The walk keeps each version's row and what it needs in the scan

Each version the walk reads is kept at the end of a table of the scan's, its row as the catalogue would hold it. What it needs is kept at the end of another, as its manifest names it and then as each of its runs does. Keeping either touches no page but the last. A version the walk meets twice, as one that met a finding is in each folder that names it, is kept twice. What is kept is committed with the walk's other notes, so a walk resumed keeps again only what it had not committed.

### 2. The walk's batch commits as often as it did

The catalogue's batch still holds what the walk records there: the folders, their access times and the findings. Each version the walk keeps is counted toward the batch's next commit, so the batch commits every 4 096 versions as before. The walk notes a tree as walked after each commit, so it resumes from as close a point.

### 3. Once every footer is read, the rows are written in key order

After the ledger and the locations ([ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)), the rebuild writes each version's row in the order of the versions table, the identity index's order with it, and then what each needs in the order of the contents table. Each is written 65 536 rows to a transaction. A version kept twice is written as kept last, and what a version is already recorded as needing is not recorded again. A rebuild cut short while it writes them resumes in the same stage and writes them all again; the catalogue holds each once.


> **2026-12, changed by [ADR-0221](0221-the-catalogue-copies-the-versions-a-forensic-walk-kept-from-its-scan.md).** The versions' rows are no longer read out of the scan and written back a row at a time. The scan numbers them in the versions table's order in a table of its own, and the catalogue copies them from the scan's file a range at a time, as it copies the locations. What each version needs is still written as before.
### 4. The scan's file is at layout 5

A scan file at another layout starts over, including one the build before wrote, which recorded each version in the catalogue as its walk read it.

## Consequences

- Back to back with the build before, a version costs the walk 37 µs at 80 000 files and at 160 000 alike, where it cost 116 and 126. The walk reads 4.6 and 6.0 KiB a version where it read 30.3 and 40.5, and writes 1.4 where it wrote 20.6 and 25.2. At 160 000 files the pass takes 127.95 s where it took 251.33.
- The stage after the footers takes longer, since it writes the versions too: 16.3 s more at 80 000 files and 18.5 at 160 000, about 12 µs a version for its row and its contents at the larger. Scale M at these costs is about 0.37 hours, where the build before's run beside it gives 0.58 ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- The scan's file holds each version's row and contents until the rebuild ends, and the sorts that give them back need temporary files about as large: at scale M's ten million versions, a few gigabytes more.
- The catalogue holds no file version until the rebuild's last stage. A catalogue read while a rebuild runs lists a folder's files with no length or time, as it lists a file whose version is not recorded.
- A rebuild cut short by the build before this one starts over rather than resuming.

## Alternatives considered

- **Drop the identity index for the rebuild and build it again at the end.** It would take the index off the walk, but not the rows or the contents, and a rebuild cut short would leave a catalogue without it. Written in the versions table's order, the index fills in order too, since the forensic walk leaves the identity unset.
- **Write the versions as the walk ends, before the data footers.** It would need a stage of its own to resume in. The stage after the footers already writes what the scan kept and resumes by writing it again.
- **A larger page cache.** Four times the cache bought 3 to 10 % at 160 000 files ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)); the misses grow with the repository whatever the cache.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The walk keeps each file version's row and what it needs in the scan, the catalogue's batch still committing every 4 096 versions, and the rebuild writes them in key order after the locations; the scan's file is at layout 5. Set in `Repository.Catalogue/Forensic/ForensicScan`, `Repository.Catalogue/Forensic/ForensicRebuilder` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicVersionRowsTests` and `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | §3: the catalogue copies the versions' rows from the scan's file a range at a time, in SQL ([ADR-0221](0221-the-catalogue-copies-the-versions-a-forensic-walk-kept-from-its-scan.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicVersionRowsTests`. |
