# ADR-0216 — A forensic rebuild writes its locations in key order

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each location a rebuild wrote cost more as the catalogue grew, and was most of its data footers' time); FR-MAN-009 (a rebuild locates what it located, and a rebuild cut short resumes); NFR-PERF-001 (what a rebuild keeps until it writes it is kept in the scan's file, not memory)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) (what a rebuild keeps beside the catalogue), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (how it resumes), [ADR-0212](0212-a-deltas-locations-name-their-blob-and-writer-once.md) (a delta's blob and writer are numbered once), [ADR-0213](0213-a-forensic-rebuild-gives-its-connections-a-page-cache.md) (the page cache), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` keeps each footer's row of the delta ledger and its locations, appended in the order the footers are read, gives them back in the order of the catalogue's locations table, and lays out its file at layout 3, with a stage for writing them.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` keeps a footer's locations as it reads the footer, and once every footer it will read is read writes the ledger's rows, then the locations in key order, 65 536 to a transaction.
- The catalogue: `Repository.Catalogue/Catalogue` writes a forensic rebuild's ledger rows in one transaction, by the rule it applies a delta by, and its locations in the order they come.
- The tests: `Repository.Tests/ForensicResumeTests` — at the walk's listing and at the data footers' the catalogue has committed no location, and at the end it holds exactly the record and blob each footer names; a rebuild cut short while it writes its locations resumes there, listing and walking nothing again, and ends as one never cut short; a scan file at layout 2 starts over. `Repository.Tests/ForensicHeldCatalogueTests` — a footer whose writer and counter the catalogue's ledger holds as another delta locates nothing, and the rest are located, as before

---

## Context

A forensic rebuild applied each footer it read to the catalogue as a delta: a row of the ledger, and a location for each record the footer names, one footer to a transaction. The locations table is keyed by a record's object identifier, a content hash. So each insert landed on a leaf no other insert near it shared, and once the table outgrew the page cache each one read its leaf back and dirtied it, for the log and then the checkpoint to write.

`rebuild-rate` reports what each phase reads and writes ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). From 10 000 files to 160 000, a data record's share grew from 1.6 KiB read and 3.0 written to 14.9 KiB and 10.9. Left out, the data blobs' locations took the 80 000-file data footers from 22.31 s to 2.17, and their reads from 8.2 GiB to 0.2. The locations were the phase. And they are needed by nothing before the rebuild ends: the walk reads each record from where the scan found it ([ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md)), not from the catalogue.

## Decision

### 1. A footer's locations wait in the scan's file

As the rebuild reads a footer, it keeps the footer's row of the ledger and its locations in the scan's file, in two tables kept in the order the footers are read. Keeping one touches no page but the last. A footer applied again as a rebuild resumes keeps nothing twice. What the rebuild keeps is committed with the scan's own writes, so it lies within the checkpoints [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) sets.

### 2. Once every footer the scan will read is read, they are written in key order

After its last footer, the rebuild writes the ledger's rows, in the order the footers were read and in one transaction, numbering each blob and writer as [ADR-0212](0212-a-deltas-locations-name-their-blob-and-writer-once.md) numbers them. It then writes the locations in the order of the locations table's key, 65 536 to a transaction. In that order each of the table's pages is filled once, rather than read and written again for every insert that lands on it. Until then the catalogue locates nothing the rebuild has read.


> **2026-12, changed by [ADR-0220](0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md).** The locations are no longer read out of the scan and written back a row at a time. The scan numbers them in the locations table's order in a table of its own, and the catalogue attaches the scan's file and copies them a range of 65 536 at a time, one statement and one deferred transaction a range.
### 3. The ledger keeps the rule a delta is applied by

A delta the ledger holds under its own identity is held, as one written before a rebuild was cut short is. A footer whose writer and counter the ledger holds as another delta locates nothing, as when each footer was applied as it was read.

### 4. A rebuild cut short while it writes them resumes there

The scan checkpoints as the writing begins. A rebuild cut short from then on resumes at that stage, neither listing a footer nor walking again. It writes the ledger's rows and the locations again, and the catalogue holds each once. What is reported missing is reported again in full, as [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) §3 has it.

### 5. The scan's file is at layout 3

A scan file at another layout starts over ([ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md) §4), including one the build before wrote, which keeps no locations.

## Consequences

- Back to back with the build before, at the default cache, the footers and the writing of their locations take 20.77 s at 80 000 files where they took 33.31, and 49.90 s at 160 000 where they took 80.27. The passes take 107.77 s and 253.87 where they took 119.55 and 271.80. At 160 000 files those phases read 7.9 GiB where they read 30.9. The walk is unchanged, and reads and writes what it did to within 0.1 % ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- Writing the locations costs 6.2 µs a location at 80 000 files and 6.3 at 160 000, the sort the scan's file makes of them included. It does not grow with the repository.
- Two costs in the footers still grow, and read as the same cause in the scan's own file. A metadata record costs 8.3 µs at 80 000 files and 10.0 at 160 000, chiefly as the scan notes where it found each, in a table keyed by its identifier. A data record costs the scan 5.5 µs and 8.0, chiefly as each strikes its identifier from what the walk needs, a table keyed the same way.
- With the walk at the 120 µs a version the build before's run beside it took, scale M at the 160 000-file costs is about 0.58 hours, where it was 0.86. That puts ten million metadata records at 10.0 µs, fifty million data records at 8.0 and sixty million locations at 6.3, the last two from one run that timed them apart.
- Until a rebuild writes its locations the catalogue locates nothing it has read. A rebuild returns only after it has written them, so a restore waits on nothing it did not wait on before.
- The scan's file holds every location until the end, and the sort of them needs temporary files of about their size. At scale M that is a few gigabytes beside the catalogue for the length of a rebuild.
- What a test can hold is what the rebuild locates and when, not the order it writes in. That is the benchmark's to show.
- A rebuild cut short by the build before this one starts over rather than resuming.

## Alternatives considered

- **Sort each footer's locations before writing them.** A footer's records still land on leaves no other insert near them shares, so a footer in key order dirties as many pages as one out of order.
- **A larger page cache.** Every read here is served from memory already. Four times the cache bought 3 to 10 %, and a gibibyte nothing ([ADR-0213](0213-a-forensic-rebuild-gives-its-connections-a-page-cache.md)).
- **Commit fewer, larger transactions.** Inserts share leaves only once a transaction holds a good share of the table, which at scale M is tens of millions of rows to a transaction.
- **Keep them in the catalogue and copy them across in one statement.** That saves binding each location as it is written, but gives the catalogue's schema a table of a rebuild's scratch, and ties resuming to the catalogue's commits as well as the scan's.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. A footer's locations wait in the scan's file, at layout 3, and are written into the catalogue in key order once every footer the scan will read is read, after the ledger's rows; a rebuild cut short while writing them resumes there. Set in `Repository.Catalogue/Forensic/ForensicScan`, `Repository.Catalogue/Forensic/ForensicRebuilder` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicResumeTests` and `Repository.Tests/ForensicHeldCatalogueTests`. |
| 2026-12 | Accepted (noted) | The stage that writes the locations then writes the file versions the walk kept in the scan, their rows and then what they need, each in its table's order ([ADR-0218](0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicVersionRowsTests` and `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | The catalogue copies the locations from the scan's file a range at a time, in SQL, rather than having each read out and written back ([ADR-0220](0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicLocationsCopyTests`. |
