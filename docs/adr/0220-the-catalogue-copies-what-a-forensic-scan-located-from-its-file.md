# ADR-0220 — The catalogue copies what a forensic scan located from its file

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each location a forensic rebuild wrote cost a read out of the scan and a statement of its own on the catalogue); FR-MAN-009 (the catalogue locates what it did, each once, and a rebuild cut short while writing resumes as it did); NFR-PERF-001 (the copy holds no location in memory)
**Related:** [ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md) (what the footers locate is kept in the scan and written in key order once they are read), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (how a rebuild resumes), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` puts what its footers located, for each delta the catalogue took, in the order of the catalogue's locations table, numbered in that order in a table of its own, and commits it.
- The catalogue: `Repository.Catalogue/Catalogue` attaches the scan's file and copies the numbered locations a range at a time, one statement and one deferred transaction a range, telling the rebuild after each commit how many it has copied.
- The tests: `Repository.Tests/ForensicLocationsCopyTests` — twenty thousand locations are written in under a hundred statements on the catalogue's connection, where row by row each was one or more, reading under a thousand pages of a catalogue given 64 KiB of cache back, where in the footers' order they read 22 219; seven thousand to a commit, the copy is told 7 000, 14 000 and 20 000; each location is where its footer said, and copied again is held once. `Repository.Tests/ForensicResumeTests` — a rebuild cut short while it writes its locations resumes there.

---

## Context

Once a forensic scan has read every footer, the rebuild writes what they located into the catalogue in the order of the locations table ([ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)). It read each location out of the scan's file, sorted, into a value of its own, and bound it into an insert on the catalogue's connection: one statement a location, 65 536 to a transaction. At 80 000 files that took 10.21 s for 1.6 million locations, about 2.6 µs to read each back and 3 µs to insert it. At scale M's sixty million locations it was the largest part of a pass.

Both files are SQLite's. The catalogue's connection can attach the scan's file and copy rows across in one statement, which reads and writes no value outside SQLite. A prototype that copied every location in one statement took 4.23 s where row by row took 10.21. The scan keeps a write transaction open on its own file, and an immediate transaction asks for a write lock on every attached file, so the copy's transactions are deferred: they take a write lock on the catalogue alone.

## Decision

### 1. The scan numbers what its footers located in the catalogue's order

Once the ledger's rows are written and their numbers noted, the scan puts what its footers located into a table of its own, numbered from one in the order of the catalogue's locations table, and commits it. A rebuild cut short and resumed numbers them again.

### 2. The catalogue copies them a range at a time

The catalogue attaches the scan's file and copies the numbered locations into its locations table a range at a time, in number order, one statement and one deferred transaction a range of the configured size, 65 536 unless told otherwise, so its log stays bounded as before. After each commit it says how many it has copied. A location already held is held once, so a copy repeated after a cut leaves the catalogue as one never cut short.

## Consequences

- Back to back with the build before, the phase that ends with the writing takes 20.87 s at 80 000 files where it took 25.43, and 43.65 s at 160 000 where it took 51.09. A location costs about 4.0 µs to write where it cost 6.3. That is less than the one statement saved, since numbering them in order is a copy of its own. Scale M at those costs is about 0.33 hours, where the build before's run beside it gives 0.37 ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- In the tests, the copy reads 14 pages of a catalogue given 64 KiB of cache back for twenty thousand locations; copied in the order the footers were read, it read 22 219.
- The scan's file holds what the footers located twice for the rest of the rebuild: kept as each footer was read, and numbered in order.
- Nothing in the scan's file changes before the locations are written, so a scan file the build before wrote resumes as it did.

## Alternatives considered

- **One statement for every location.** It is the prototype, and it holds every location in one transaction: at scale M, gigabytes in the catalogue's log before it commits.
- **Copy a range by the locations' own order with a limit.** Each range would sort every location again; numbering them once is one sort.
- **Have the scan's connection attach the catalogue and write into it.** It would put the catalogue's writes on a connection the catalogue does not own.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The scan numbers what its footers located in the catalogue's order, and the catalogue attaches the scan's file and copies them a range at a time, in deferred transactions. Set in `Repository.Catalogue/Forensic/ForensicScan`, `Repository.Catalogue/Catalogue` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicLocationsCopyTests` and `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | The versions' rows a forensic walk kept are copied the same way, through the same copy ([ADR-0221](0221-the-catalogue-copies-the-versions-a-forensic-walk-kept-from-its-scan.md)). Set in `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicVersionRowsTests`. |
