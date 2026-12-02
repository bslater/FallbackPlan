# ADR-0221 — The catalogue copies the versions a forensic walk kept from its scan

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (each file version's row a forensic rebuild wrote cost a read out of the scan and a statement of its own on the catalogue); FR-MAN-009 (the catalogue holds each version the walk read as it did, and a rebuild cut short while writing resumes as it did)
**Related:** [ADR-0218](0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md) (the walk keeps each version's rows in the scan until the end), [ADR-0220](0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md) (the catalogue copies the locations from the scan's file), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` puts each file version's row its walk kept in the order of the catalogue's versions table, and for a version kept twice in the order kept, numbered in that order in a table of its own, and commits it.
- The catalogue: `Repository.Catalogue/Catalogue` copies the numbered rows from the scan's file a range at a time, as it copies the locations.
- The tests: `Repository.Tests/ForensicVersionRowsTests` — twenty thousand versions' rows are written in under a hundred statements on the catalogue's connection, where row by row each was one or more, and what the catalogue holds once written is what recording each as the walk met it records, row for row, written seven to a commit. `Repository.Tests/ForensicResumeTests` — a rebuild cut short while it writes the versions resumes there.

---

## Context

Once the footers are read, the rebuild writes each file version's row its walk kept in the scan ([ADR-0218](0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md)). It read each out of the scan's file into a value of its own and bound it into a statement on the catalogue's connection: at 80 000 files, 4.39 s for 800 000 versions. The locations are copied from the scan's file by the catalogue's own connection, a range to a statement ([ADR-0220](0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md)); a version's row is the same kind of copy. What a version needs stays as it is written now: it is appended to what the version already needs, each once, which one statement over packed identifiers does not do.

## Decision

### 1. The scan numbers the versions' rows in the catalogue's order

After the locations are copied, the scan puts each version's row its walk kept into a table of its own, numbered from one in the order of the catalogue's versions table, a version kept twice in the order kept, and commits it.

### 2. The catalogue copies them a range at a time

The catalogue attaches the scan's file and copies the numbered rows a range at a time, as it copies the locations: one statement and one deferred transaction a range, 65 536 unless told otherwise, telling the rebuild after each commit how many it has copied. A row replaces one the catalogue holds for the same version, so a version kept twice is held as kept last, and a copy repeated after a cut leaves the catalogue as one never cut short.

## Consequences

- Back to back with the build before, the phase that ends with the writing takes 18.11 s at 80 000 files where it took 19.57, and 40.13 s at 160 000 where it took 41.80: about 1 µs a version at the larger. The whole pass at 160 000 files is within the runs' own spread, and scale M stays about 0.33 hours ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). The gain is small because the rows are few beside the locations: one a version, where a version at scale M has six locations.
- The scan's file holds the versions' rows twice for the rest of the rebuild, as it does the locations.
- Nothing in the scan's file changes before the versions are written, so a scan file the build before wrote resumes as it did.

## Alternatives considered

- **Copy what each version needs the same way.** A version's contents are appended to what it already needs, each once, in blocks of sixteen; a statement over packed identifiers does neither.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The scan numbers the versions' rows its walk kept in the catalogue's order, and the catalogue copies them from the scan's file a range at a time, as it copies the locations. Set in `Repository.Catalogue/Forensic/ForensicScan`, `Repository.Catalogue/Catalogue` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicVersionRowsTests` and `Repository.Tests/ForensicResumeTests`. |
