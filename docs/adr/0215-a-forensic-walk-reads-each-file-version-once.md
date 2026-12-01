# ADR-0215 — A forensic walk reads each file version once

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (in a set that changes a few files between backups, the walk read and recorded again every version a changed folder named); FR-MAN-009 (a rebuild records what it recorded, and a version that will not read is the finding it was, in each folder that names it); NFR-PERF-001 (what the walk remembers of the versions it has read is a table in the scan's file, not memory)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) §1 (a tree is walked once however many snapshots name it), [ADR-0209 Amendment 1](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md#amendment-1-2026-12--a-walk-resumes-at-the-folders-it-had-not-committed) (what the walk notes is committed with the catalogue's batch), [ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md) (where the scan found each record), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` keeps where it found each file version the walk recorded whole, answers with where it found a record whether the walk has, and lays out its file at layout 2.
- The walk: `Repository.Catalogue/Forensic/ForensicRebuilder` reads no version so marked, and marks each it recorded without meeting a finding.
- The tests: `Repository.Tests/ForensicFoundRecordTests` — three incremental snapshots of a 200-file folder read 220 manifests, where they read 600; a walk cut as the second snapshot is read reads 20 on resuming, where it read 400; a version two folders name is read once and recorded at both; a version that will not read is a finding in each of the three folders that name it, and the catalogue holds it once. `Repository.Tests/ReferenceRunReachTests` — a version whose run will not read is met in each of two folders that name it. `Repository.Tests/ForensicResumeTests` — a scan file at layout 0 or 1 starts over. `Repository.Tests/CataloguePreparedCommandTests` — a version marked is answered marked, and marking 199 more prepares nothing more

---

## Context

A forensic walk walks each tree once, however many snapshots name it ([ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) §1). A tree that changed is walked whole: every version it names is read and recorded. In a set that changes a few files between backups, nearly every version a changed folder names was read already, in an earlier snapshot's folder. `rebuild-rate 4000 10 percent=1` reads 20 864 manifests for 4 360 versions. Since the walk reads each record from where its scan found it ([ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md)), a version there costs the walk 307 µs, five or six times what it costs when every file changes.

A version is named by its content. One the walk has recorded whole, its row, its contents, what it needs and its reference runs, holds nothing a second read would find.

## Decision

### 1. The walk marks a version it recorded whole

When the walk has recorded a version and walked its reference runs without meeting a finding, it marks the version: it notes where the scan found it, its blob's number and its offset, in a table of the scan's file kept for that. The walk reads a folder's versions in order of blob and offset, so the marks it writes lie together. The mark is written as a tree walked is noted, and committed with it: after the catalogue commits the batch that holds the version's rows ([ADR-0209 Amendment 1](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md#amendment-1-2026-12--a-walk-resumes-at-the-folders-it-had-not-committed)). So a mark a walk cut short had committed covers what the catalogue had committed.

### 2. The walk reads no version so marked

Where the scan found a record answers, in the same lookup, whether it is marked. A folder that names a marked version records it in its piece as before, and the walk reads nothing more of it.

### 3. A version that met a finding is met again

A version whose manifest will not read, or whose reference runs will not, is not marked. Each folder that names it meets it again, as before, and the rebuild counts what it counted.

### 4. The scan's file is at layout 2

A scan file at another layout starts over ([ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md) §4), including one ADR-0214's build wrote, which keeps no marks.

## Consequences

- `rebuild-rate 4000 10 percent=1` takes 0.75 and 0.74 s, where the build before took 1.45 and 1.39. The walk costs 125 to 130 µs a version where it cost 278 to 281, in 803 ranged reads where it made 1 498. At 40 000 files the pass takes 5.66 s where it took 14.18, the walk 108 µs a version where it cost 297, and the pass runs at 15 983 records/s where it ran at 6 381 ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- A version in that shape still costs the walk two and a half times what it costs when every file changes. A folder that changed is still read and recorded whole, each of its entries a row, however few of its files changed.
- Each version the walk records costs a row of the marks' table, which the every-file-changed shape pays for every version and saves nothing by. Measured alternately with the build before, the walk costs 50 and 52 µs a version at 4 000 files where it cost 48 and 50, and 73 at 20 000 files where it cost 71. At 80 000 files, back to back, the pass takes 132.58 s where it took 131.93, and the walk 119 µs a version where it took 118. Scale M at these costs is 0.82 hours, where the build before's run beside it gives 0.81.
- A rebuild cut short by the build before this one starts over rather than resuming.

## Alternatives considered

- **Mark the version's row of what the scan found.** That costs no table of its own, but the rows are kept by object id, so a mark dirtied a page of the scan's largest table for nearly every version, written again at each of the walk's checkpoints. Measured with every file changed, it cost 7 µs a version: the walk took 56 and 58 µs a version at 4 000 files where it took 49 and 51, and 143.12 s at 80 000 files where it took 129.24. Marks kept by blob and offset cost 2 µs a version: 50 and 52 where it took 48 and 50, alternately with the build before, and 73 µs at 20 000 files where it took 71.
- **Keep the versions walked by their identity,** as trees walked are kept. Each mark would then need a lookup of its own as well as the one that finds the record, and the identities are content hashes, so the marks would land at random places as the row marks did.
- **Mark a version whatever the walk met in it.** Each folder naming a damaged version would then meet it once rather than each time, and a rebuild would count fewer findings than it did. The findings a rebuild counts stay as they were.
- **Skip a version the catalogue already holds.** The catalogue a rebuild runs into may hold versions no blob of this repository still holds, so whether it holds one says nothing about this rebuild ([ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) §2).

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The walk marks a version it recorded whole without a finding, the mark committed with the catalogue's batch, and reads no version so marked; the scan's file is at layout 2. Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicFoundRecordTests`, `Repository.Tests/ReferenceRunReachTests`, `Repository.Tests/ForensicResumeTests` and `Repository.Tests/CataloguePreparedCommandTests`. |
