# ADR-0217 — A forensic walk notes what it needs unsorted

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each object a walk needed cost a lookup by identifier as it was noted, and another as a footer struck it, both dearer as the repository grew); FR-MAN-009 (a rebuild still reports missing exactly what no footer located, and resumes as it did); NFR-PERF-001 (what the walk notes is kept in the scan's file, not memory)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) §3 (each data footer strikes only its own records), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (how a rebuild resumes), [ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md) (what the footers locate is kept until the end), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` notes what the walk needs at the end of a table kept in the order noted, puts it in identifier order, each once, as the walk ends, strikes what the footers located in one pass through a table of their identifiers in order, counts the pages its file has read, and lays out its file at layout 4.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` strikes nothing as a whole rebuild reads its data footers, and strikes what they located once, after the last; a targeted rebuild strikes as it reads, as before.
- The tests: `Repository.Tests/ForensicNeededTests` — a scan given 64 KiB of cache notes twenty thousand needed objects reading under a hundred pages of its file back, where the build before read 18 585, and puts them in identifier order as the walk ends reading under 2 000, where unsorted they read 20 205; what the walk needed, less what the metadata footers found and what the footers located, is what is still needed, each once. `Repository.Tests/ForensicResumeTests` — a scan file at layout 3 starts over.

---

## Context

The walk notes each object a version needs, its segments and its alternate streams, in a table of the scan's kept by the object's identifier, a content hash. Each note was an insert at a random place, and once the table outgrew the page cache each one read its leaf back. Each data footer then struck its records from the table, each a delete at a random place ([ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) §3). Left out altogether, the table cost the walk 133 µs a version at 160 000 files where it would cost 101, and 94 µs at 80 000 where it would cost 77: a quarter of the pass at the larger, and rising.

Nothing reads the table until the walk ends, and a whole rebuild reads every data footer whatever it still needs. Only a targeted rebuild uses the strikes as it goes, to stop at the footer that satisfies its target.

## Decision

### 1. The walk notes what it needs at the end of what it has noted

Each object a version needs is noted at the end of a table kept in the order noted, so noting it touches no page but the last. An object needed twice is noted twice. What is noted is committed as the walk's other notes are ([ADR-0209 Amendment 1](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md#amendment-1-2026-12--a-walk-resumes-at-the-folders-it-had-not-committed)), so a walk cut short and resumed notes again what it had not committed, and nothing it had.

### 2. As the walk ends, what it noted is put in identifier order, each once

The notes are sorted, entered in the table kept by identifier each once, and let go of; what the metadata footers found is then struck, as before. Both passes go through the table in key order.

### 3. A whole rebuild strikes what its footers located once, after the last

A whole rebuild's data footers strike nothing as they are read. Once the last is read, the identifiers of everything the footers located ([ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)) are put in order in a table of their own and struck from what is needed in one pass. What is left is what the rebuild reports missing, as before. A targeted rebuild strikes each footer's records as it reads it, so that it stops at the footer that satisfies its target.

### 4. The scan's file is at layout 4

A scan file at another layout starts over, including one the build before wrote, which kept what the walk needed by identifier.

## Consequences

- Back to back with the build before at 80 000 files, the pass takes 83.57 s where it took 94.58, and the walk 80 µs a version where it took 95, its reads 30.4 KiB a version where they were 34.4. The data footers take 13.58 s where they took 12.39: they strike nothing as they are read, and the one pass at the end costs about what the strikes did there. At 160 000 files the pass takes 248.44 s where it took 274.42, and the walk 126 µs a version where it took 140, its reads 40.4 KiB a version where they were 46.0. The data footers take 28.91 s where they took 33.31, and read 1 479 MiB where they read 4 014. Scale M at those costs is about 0.56 hours, where the build before's run beside it gives 0.64 ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- Putting the locations' identifiers in order before striking matters. Struck through an IN over the kept locations themselves, SQLite indexed them as they came, and the data footers' phase read 21 GiB at 160 000 files where it had read 4.
- An object needed by many versions is noted as many times as the walk meets it, where the build before kept it once. As the walk ends the notes, the sort's own temporary file and the table they are put in are all on disk at once, and the scan's file does not shrink when the notes are let go of: at scale M, a few gigabytes more for the rest of the rebuild.
- A targeted rebuild costs what it did: its strikes are what stop it early.
- A rebuild cut short by the build before this one starts over rather than resuming.

## Alternatives considered

- **Strike as before, but in identifier order a footer at a time.** A footer's records are spread over the whole table, so in order or not each lands on a leaf of its own.
- **Keep the needed table only for a targeted rebuild.** A whole rebuild would then report missing by comparing what its walk needed with what its footers located at the end, which is what §3 does through the table, without a second way of working the rebuild out.
- **A larger page cache.** Every read here is served from memory already ([ADR-0213](0213-a-forensic-rebuild-gives-its-connections-a-page-cache.md)).

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The walk notes what it needs at the end of a table kept in the order noted, put in identifier order each once as it ends; a whole rebuild strikes what its footers located once, after the last, through their identifiers in order; the scan's file is at layout 4. Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicNeededTests` and `Repository.Tests/ForensicResumeTests`. |
