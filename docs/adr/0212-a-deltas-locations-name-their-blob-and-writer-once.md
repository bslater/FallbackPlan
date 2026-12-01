# ADR-0212 — A delta's locations name their blob and writer once

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (a rebuild applying a footer recorded its blob and its writer once a record); FR-MAN-002 (the catalogue holds each location as it did)
**Related:** [ADR-0203](0203-the-catalogue-keeps-no-index-of-locations-by-blob.md) (a location names its blob and writer by number), [ADR-0211](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md) (the statements are held), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The catalogue: `Repository.Catalogue/Catalogue` numbers a delta's writer, and each blob it names, once a delta, and records each location in one statement.
- The tests: `Repository.Tests/CatalogueDeltaStatementTests` — a delta of 200 locations in one blob runs fewer than 210 statements, counted through SQLite's trace; where deltas by two writers share a blob, each location still names its own blob, writer and offset; a delta with no locations numbers no writer and no blob

---

## Context

A location names its blob and its writer by number, from `location_blobs` and `location_writers` ([ADR-0203](0203-the-catalogue-keeps-no-index-of-locations-by-blob.md)). Each location the catalogue recorded ran three statements:
- one numbering its blob, if it had no number yet;
- one numbering its writer, likewise;
- the location, which looked up both numbers again.

A delta's locations all have the same writer. A forensic rebuild applies a footer as one delta, so its locations also share one blob. A footer of thousands of records numbered its blob and its writer thousands of times. A capture applies its deltas through the same call.

## Decision

`Catalogue.ApplyDelta` numbers the delta's writer when its first location needs it, and each blob when the first location in it does. It keeps the blob numbers for the rest of the delta. Each location is then one statement, given both numbers.

- A delta with no locations numbers nothing, as before, so a writer or a blob is numbered only if a location names it.
- The numbers a delta keeps are one for each blob it names, and are let go when it is applied.

## Consequences

- A delta of 200 locations in one blob runs 207 statements, where it ran 603.
- `rebuild-rate 4000 10 changing`, measured against [ADR-0211](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md)'s build, two runs each:

  | Phase | Before | After |
  |---|---|---|
  | Metadata footers | 0.71 s, 0.73 s | 0.60 s, 0.51 s |
  | Data footers | 0.79 s, 0.73 s | 0.56 s, 0.51 s |
  | Pass | 19 766, 20 872 records/s | 23 565, 23 463 records/s |

  Figures at 80 000 files are in [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012).
- A capture applies its deltas the same way. This record does not measure what that saves.

## Alternatives considered

- **Number blobs as a footer is opened.** The rebuilder knows a footer's blob before it applies the footer. But the numbering belongs to the catalogue, and a delta from the index plane names many blobs.
- **Keep the numbers for the catalogue's life.** That saves the two statements a delta still runs for each blob and writer. But it holds a number for every blob a catalogue has seen, which grows with the repository.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. A delta numbers its writer and each blob it names once, and records each location in one statement. Set in `Repository.Catalogue/Catalogue`, held by `Repository.Tests/CatalogueDeltaStatementTests`. |
