# ADR-0206 — A version's contents are kept in blocks

**Status:** Accepted
**Date:** 2026-11
**Requirements:** NFR-PERF-011 (amended: re-measured at 873 B/version; still not met); FR-VER-005 (a damage trace reads every version's contents once)
**Related:** [ADR-0205](0205-a-versions-contents-are-kept-under-the-version.md) (a version's contents are keyed by the version, which named this as the option left for the size decision), [ADR-0203](0203-the-catalogue-keeps-no-index-of-locations-by-blob.md) (a damage trace reads every location once), [ADR-0010](0010-local-store-separation.md) (the catalogue is a cache, rebuilt on a schema change)

**Built:**
- The schema: `Repository.Catalogue/CatalogueSchema` at version 21, with `version_contents` keyed by the version and a block's number, each row a block of identifiers.
- The writes and reads: `Repository.Catalogue/Catalogue` records a version's contents in blocks of sixteen, each content once, and unpacks the blocks wherever it reads them: the joins by version in SQL, a damage trace as it reads.
- The tests:
  - `Repository.Tests/Catalogue/CatalogueTests` — a version's contents are kept under the version in blocks, a version rewritten from another needs what that one needs and nothing else, and a version of more contents than a block is read back whole by a closure and a trace
  - `Repository.Tests/Catalogue/CatalogueSizeTests` — the plane and the headline cost what blocks cost

---

## Context

`version_contents` records the content objects each file version needs, so that damage to one is traced to the version (FR-VER-005). Keyed by the version since [ADR-0205](0205-a-versions-contents-are-kept-under-the-version.md), it was still a row for each content, and each row stated the version's 32-byte identifier beside the content's. At 100 000 versions the plane cost 406 B/version for five segment references, the largest plane in the catalogue, and NFR-PERF-011 was missed by 2.6×.

Every read of the plane asks by the version, except a damage trace, which reads it all. Neither needs a content to be a row of its own.

## Decision

### 1. A version's contents are kept in blocks

Schema 21 keys `version_contents` by the version and a block's number. Each row holds up to sixteen content identifiers end to end. A version of five segments is one row, stating its own identifier once. A catalogue of an older schema is replaced and rebuilt from the repository (ADR-0010).

Sixteen keeps a full block's row, about 550 bytes, inside what a page of a table without a rowid holds in place, so no block spills to an overflow page. A version of many contents is written as many small rows as its contents stream, never as one value held whole.

### 2. Each content is stated once

Recording a version's contents reads what the version already needs, leaves out what it would state twice, and appends the rest in blocks after its last. A content named twice, or a version recorded again, is still stated once, as the row-per-content table's key kept it. The copy for a version rewritten from another appends that one's contents the same way. A version's contents are what one manifest names, so what is read to leave out repeats is never more than a manifest's worth.

### 3. The blocks are unpacked where they are read

The joins that ask by version unpack each block in SQL, through a common table of a block's sixteen slots. A damage trace reads every block once, as it read every row, and unpacks it as it reads.

## Consequences

- At 100 000 versions the plane costs 235 B/version where it cost 406, and the catalogue 873 where it cost 1 043, about 8.7 GB at scale M. Where a tenth of the files change per snapshot it costs 878, and where a hundredth do, 963.
- A trace of one damaged blob at 100 000 versions takes 94 ms where it took 118, and of ten 128 where they took 186: there are fewer rows to read.
- A snapshot's closure at 32 000 versions takes 712 ms where it took 665, and its content 775 where it took 684, for the unpacking.
- The copy for a renamed file takes 0.06 to 0.24 ms where it took 0.03, and still does not grow with the catalogue.
- A catalogue of schema 20 is rebuilt.

## What this does not do

- **Meet NFR-PERF-011.** The catalogue is still 2.2 times its budget. What is over it is a segment's location, about 63 B, and its 47 B in the contents.
  > **2026-12 ([Q26](../open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference), settled as option (a)).** The target was revised to what the schema costs, ≤ 900 B/version at scale M's own shape, and is met at 873.
- **Change what a trace or a closure reaches.**
- **Change the format or the wire.** The table was local.

## Alternatives considered

- **One row for each version, its contents packed whole.** Rejected. A version of a quarter of a million segments would be one value of 8 MiB, held whole to write it and spilled across overflow pages to keep it, where blocks stream.
- **A row for each content under a number for the version.** Not built. It would replace the version's 32 bytes with a few in each row, but needs a numbering of versions, itself an index restating each version's identifier, and still states each content's identifier in a row of its own.
- **Larger blocks.** Rejected. Past about thirty identifiers a block's row no longer fits where a page holds it in place, and a version of five segments gains nothing.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first. Catalogue schema 21 keeps a version's contents in blocks of sixteen identifiers under the version, each content stated once. At 100 000 versions the plane costs 235 B/version where it cost 406, and the catalogue 873 where it cost 1 043. NFR-PERF-011 is still not met. |
