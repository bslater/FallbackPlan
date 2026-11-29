# ADR-0205 — A version's contents are kept under the version

**Status:** Accepted
**Date:** 2026-11
**Requirements:** NFR-PERF-011 (amended: re-measured at 1 043 B/version; still not met); FR-VER-005 (a damage trace reads every version's contents once)
**Related:** [ADR-0203](0203-the-catalogue-keeps-no-index-of-locations-by-blob.md) (a damage trace reads every location once, the pattern this record's trace follows), [ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md) (a damage trace walks every snapshot's folders), [ADR-0010](0010-local-store-separation.md) (the catalogue is a cache, rebuilt on a schema change)

**Built:**
- The schema: `Repository.Catalogue/CatalogueSchema` at version 20, with `version_contents` keyed by the version, then the content.
- The reads: `Repository.Catalogue/Catalogue` takes a version's contents by key wherever it asks by the version, and a damage trace reads every version's contents once for all the objects it traces.
- The tests:
  - `Repository.Tests/Catalogue/CatalogueTests` — a version's contents are kept under the version, with no index by content, and a version rewritten from another needs what that one needs and nothing else
  - `Repository.Tests/Catalogue/CatalogueReachTests` — a trace of several damaged segments reaches the versions each is content of and none other

---

## Context

`version_contents` records the content objects each file version needs, its segments and its alternate streams' content, so that damage to one can be traced to the version and through it to the snapshots and paths holding it (FR-VER-005). It is a row for each segment reference, a table without a rowid keyed by the content first, then the version.

Only a damage trace asks by content. Every other read asks by the version:

- **The copy for a rewritten version.** A version rewritten from another without its content being read, as a rename is, is recorded as needing what that one needs, copied from that one's rows.
- **A snapshot's closure**, its content for a sync, and what a destination still lacks of it, each joined from the snapshot's files to their versions' contents.

Keyed by content, each of those read the whole table to answer for one version. On the catalogue the size tests seed, the copy for one renamed file took 0.5 ms at 2 000 versions, 3.1 ms at 8 000 and 9.6 ms at 32 000. It grew with the catalogue, and at scale M would be about three seconds for each file a moved folder holds.

## Decision

### 1. The table is keyed by the version

Schema 20 keys `version_contents` by the version, then the content. Each read by the version takes that version's rows by key. A catalogue of an older schema is replaced and rebuilt from the repository (ADR-0010).

> **Amended 2026-11 ([ADR-0206](0206-a-versions-contents-are-kept-in-blocks.md)).** Schema 21 keeps the key's lead: the table is keyed by the version and a block's number, each row a block of up to sixteen contents, so a version states its identifier once a block rather than once a content.

### 2. A damage trace reads every version's contents once

A trace asked what each object it reached is content of, one lookup an object. It now writes those objects to a temporary table of its connection's and reads every version's contents once for all of them, as it reads every location once ([ADR-0203](0203-the-catalogue-keeps-no-index-of-locations-by-blob.md)). A trace runs only while damage is outstanding.

## Consequences

- The copy for one renamed file takes 0.03 ms however large the catalogue, where it took 9.6 ms at 32 000 versions.
- A snapshot's closure at 32 000 versions takes 665 ms where it took 1 048, and its content 684 where it took 977.
- A trace of one damaged blob at 100 000 versions takes 118 ms where it took 48, and of ten blobs 186 where it took 85. The read adds about 70 ms at 100 000 versions, so about seven seconds at scale M's fifty million segment references, beside its read of every location.
- The plane costs 406 B/version at 100 000 versions where it cost 397, 2% more for the same rows in another order. The catalogue costs 1 043 B/version, where it cost 1 034.
- A catalogue of schema 19 is rebuilt.

## What this does not do

- **Make the plane smaller.** Each row still states the segment's 32-byte identifier and the version's.
- **Change what a trace reaches.** A damaged segment reaches the versions needing it, as before.
- **Change the format or the wire.** The table was local.

## Alternatives considered

- **Keep the key and add an index by version.** Rejected. On a table without a rowid an index holds the row's whole key, so it would restate each row, about 80 B a segment reference, for reads the key itself can serve.
- **Keep a version's contents as one row, its segments packed into one value.** Not built here. It would drop a version's identifier from every row but one, but the joins that ask by version read each content's location, and SQLite cannot unpack a value into rows without a recursive query for each version. It belongs with a decision on what the catalogue keeps per segment reference, which NFR-PERF-011 still needs.

  > **Amended 2026-11 ([ADR-0206](0206-a-versions-contents-are-kept-in-blocks.md)).** Built in part: a version's contents are kept in blocks of sixteen, each unpacked in SQL through a common table of a block's slots, so no value is held whole however many contents a version has.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first. Catalogue schema 20 keys version_contents by the version, and a damage trace reads every version's contents once for all the objects it traces. The copy for a renamed file takes 0.03 ms where it took 9.6 at 32 000 versions and grew with the catalogue; a trace of one damaged blob at 100 000 versions takes 118 ms where it took 48. NFR-PERF-011 is still not met. |
| 2026-11 | Amended | [ADR-0206](0206-a-versions-contents-are-kept-in-blocks.md): a version's contents are kept in blocks of sixteen under the version, schema 21. At 100 000 versions the plane costs 235 B/version where it cost 406, and the catalogue 873 where it cost 1 043. |
