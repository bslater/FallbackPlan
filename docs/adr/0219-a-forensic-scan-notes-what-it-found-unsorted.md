# ADR-0219 — A forensic scan notes what it found unsorted

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each record a metadata footer named cost a lookup by identifier as the scan noted it, dearer as the repository grew); FR-MAN-009 (an object two blobs name is still read from the first, and a rebuild resumes as it did); NFR-PERF-001 (what the scan notes is kept in its file, not memory)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) §1 (what the scan found is kept beside the catalogue), [ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md) (the walk reads each record from where its scan found it), [ADR-0217](0217-a-forensic-walk-notes-what-it-needs-unsorted.md) (what the walk needs is noted unsorted), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (how a rebuild resumes), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` notes each record a metadata footer names at the end of a table kept in the order noted, puts them in identifier order, each object once as the first footer that named it said, as the walk begins, and lays out its file at layout 6.
- The tests: `Repository.Tests/ForensicFoundTests` — a scan given 64 KiB of cache notes twenty thousand records found reading under a thousand pages of its file back, where the build before read 25 337; putting them in order as the walk begins reads under 2 000; an object two blobs name is read from the first. `Repository.Tests/ForensicResumeTests` — a scan file at layout 5 starts over.

---

## Context

The scan noted each record a metadata footer names, and where, in a table of its own kept by the record's identifier, a content hash ([ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md)). Each note was an insert at a random place, and once the table outgrew the page cache each read its leaf back. A metadata record cost the rebuild 9.4 µs at 80 000 files and 11.7 at 160 000; the metadata phase took 7.65 s and then 18.94 s for twice the records, and read 776 MiB and then 4 027.

Nothing reads the table until the walk begins, after the last metadata footer. The walk looks each record up there; the data footers' phase strikes what it holds from what the walk needs.

## Decision

### 1. The scan notes what each metadata footer names at the end of what it has noted

Each record is noted at the end of a table kept in the order noted, so noting it touches no page but the last. An object two footers name is noted twice. What is noted is committed as the scan's other notes are, so a scan resumed after its last checkpoint notes again only what it had not committed, and a footer applied again notes its records after their first noting.

### 2. As the walk begins, what was noted is put in identifier order, each object once

The notes are sorted by identifier and, for an object noted twice, by when it was noted, and entered in the table kept by identifier, each object once as it was first noted; then they are let go of. So an object two blobs name is read from the first that named it, as before. This is done in the transaction that begins the walk, so a rebuild cut short before the walk begins notes and orders again, and one cut short after it does not.

### 3. The scan's file is at layout 6

A scan file at another layout starts over, including one the build before wrote, which kept what the footers found by identifier as each was read.

## Consequences

- Back to back with the build before, the metadata phase takes 11.55 s at 160 000 files where it took 18.19, putting the notes in order included, and reads 644 MiB where it read 4 027. A metadata record costs 7.1 µs where it cost 11.2; at 80 000 files, where the table still fitted the cache, it costs 8.0 where it cost 8.8, so it no longer rises with the repository. The pass takes 120.11 s at 160 000 files where it took 127.09, and scale M at those costs is about 0.36 hours, where the build before's run beside it gives 0.37 ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- What the footers found is kept twice over for a moment as the walk begins: noted, and in order. The scan's file does not shrink when the notes are let go of.
- A rebuild cut short by the build before this one starts over rather than resuming.

## Alternatives considered

- **Keep the table by identifier and give it a larger cache.** The inserts would still land each on a leaf of its own once the table outgrew it.
- **Let the walk look records up in the notes themselves.** Without a key a lookup is a scan of every note.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The scan notes what each metadata footer names at the end of a table kept in the order noted, and puts it in identifier order, each object once as first noted, as the walk begins; the scan's file is at layout 6. Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicFoundTests` and `Repository.Tests/ForensicResumeTests`. |
