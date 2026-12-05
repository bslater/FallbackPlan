# ADR-0203 — The catalogue keeps no index of locations by blob

**Status:** Accepted
**Date:** 2026-11
**Requirements:** NFR-PERF-011 (amended: re-measured at 638 B/version; still not met); FR-VER-005 (a damage trace reads every location once)
**Related:** [ADR-0144](0144-the-catalogue-names-a-locations-blob-and-writer-by-number.md) (a location names its blob and writer by number, which this record's question is answered by), [ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md) (the catalogue keeps a folder's entries once, and a damage trace already walks every snapshot's folders), [ADR-0010](0010-local-store-separation.md) (the catalogue is a cache, rebuilt on a schema change)

**Built:**
- The schema: `Repository.Catalogue/CatalogueSchema` at version 18, with no `ix_locations_blob`.
- The reads: `Repository.Catalogue/Catalogue` answers which blobs hold anything from `location_blobs` alone, and a damage trace reads every location once for all the blobs it traces.
- The tests:
  - `Repository.Tests/Catalogue/CatalogueSizeTests` — a location is kept under its own key alone, and each plane, the headline and the floor cost what they now cost
  - `Repository.Tests/Catalogue/CatalogueReachTests` — each blob something is placed in is named once, however often and by whom its objects are placed there again, and a damage trace reaches what it reached

---

## Context

`object_locations` is a table without a rowid, keyed by the object first, then the generation, the writer, the sequence and the blob. Every read of a location asks by object: whether it is held, whether this writer holds it, and which location wins (07 §3).

It also kept `ix_locations_blob`, an index by blob. On a table without a rowid an index holds the row's whole key, so each location stated its 32-byte object a second time. At 100 000 versions the index was 290 of the 667 B/version the locations plane cost, and the locations plane is most of what is over NFR-PERF-011's budget ([ADR-0148](0148-a-tree-entry-is-keyed-by-its-folder-and-name.md)).

The index served two questions by blob:

- **Which blobs hold anything.** A store's keys are matched against them, to scope damage and to tell whether a destination holds every blob.
- **What a damaged blob holds.** A damage trace starts there (FR-VER-005).

## Decision

### 1. The index goes

Schema 18 has no `ix_locations_blob`. A catalogue of an older schema is replaced and rebuilt from the repository (ADR-0010).

### 2. Which blobs hold anything is the blob numbers themselves

A blob is numbered in `location_blobs` only in the command that places a location in it, and no location is ever removed, so every blob numbered holds one. The question reads `location_blobs` alone.

> **2026-12 ([ADR-0212](0212-a-deltas-locations-name-their-blob-and-writer-once.md)).** A blob is now numbered by a statement of its own, once a delta, as the first location in it is placed and in the same transaction. It is still numbered only where a location is placed, so every blob numbered still holds one.

### 3. A damage trace reads every location once

A trace asks what each damaged blob holds. It now reads every location once for all the blobs it traces, where it looked each blob up in the index. The blobs' numbers go into the query as numbers, since the catalogue gives them and nothing else does.

A trace runs only while damage is outstanding, and already walks every snapshot's folders to name the paths it reaches ([ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md)). At 100 000 versions, 600 000 locations, a trace of one damaged blob took 28 ms where it took 2, and of ten 58 to 73 ms where it took 22. At scale M's sixty million locations a trace's read of them is about three seconds.

## Consequences

- At 100 000 versions the catalogue falls from 928 B/version to 638, about 6.4 GB at scale M. The locations plane falls from 667 to 377.
- The floor, a version with no segment anywhere, falls from 372 to 322, and is inside the budget at every size measured.
- Where a tenth of the files change per snapshot it costs 643 B/version, against 933. Where a hundredth do, 727, against 1 017.
- A publication writes one index entry fewer for each location it records.
- A damage trace reads every location, once.

## What this does not do

- **Meet NFR-PERF-011.** The catalogue is still 1.6 times its budget. What is over it is the segment references, at about 63 B each now.
  > **2026-12 ([Q26](../open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference), settled as option (a)).** The target was revised to what the schema costs, ≤ 900 B/version at scale M's own shape, and is met at 873.
- **Change what a trace reaches.** It reaches the objects whose winning location is in a damaged blob, as before.
- **Change the format or the wire.** The index was local, and never left the catalogue.

## Alternatives considered

- **Keep the index for the damage trace.** Rejected. It was nearly half the catalogue's largest plane, for a question asked only while damage is outstanding, where the trace already walks every snapshot's folders.
- **Key the table by blob first, and index it by object.** Rejected. Every read but the damage trace asks by object, and the index by object would restate each key as this one did.
- **A rowid table with two narrow indexes.** Not measured, and rejected. A rowid table keeps its key unique through an index of its own, which restates every key once, and that restatement is what this record removes.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first. Catalogue schema 18 has no ix_locations_blob, which blobs hold anything is read from location_blobs, and a damage trace reads every location once for all its blobs. At 100 000 versions the catalogue falls from 928 B/version to 638 and the floor from 372 to 322. NFR-PERF-011 is still not met. |
| 2026-12 | Accepted (noted) | §2: a blob is numbered once a delta, by a statement of its own in the transaction that places a location in it, so every blob numbered still holds one ([ADR-0212](0212-a-deltas-locations-name-their-blob-and-writer-once.md)). Set in `Repository.Catalogue/Catalogue`, held by `Repository.Tests/CatalogueDeltaStatementTests`. |
