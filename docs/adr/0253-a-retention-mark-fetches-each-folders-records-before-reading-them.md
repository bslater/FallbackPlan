# ADR-0253 — A retention mark fetches each folder's records before reading them

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:**
- keeps FR-GC-002: the mark reaches what it reached.
- keeps FR-GC-005: a closure that will not walk still lets nothing go, and the same record is named.
- keeps NFR-PERF-001: what the mark holds of the blobs is bounded by its reader's prefetch budget.

**Related:**
- [ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md): a catalogue projection fetches each folder's records the same way.
- [ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md) §3: a retention pass reads a record where the catalogue says it is.
- [ADR-0068](0068-the-catalogue-directed-restore-read.md): the location source, the coalesced read and the footer fallback.
- [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md): a forensic walk reads a folder's file manifests in runs.

**Built:**
- The walk: `Retention/StagingMark` asks its reader to fetch the records a tree page names that the walk has not reached, and the page after it, before it reads the first of them.
- The tests: `Repository.Tests/MarkPrefetchTests`.
  - A mark over two snapshots of four folders reads in 8 reads of the 2 metadata blobs, and folders written as chains of pages in 8 too.
  - With no gap bridged, it reads in 17.
  - It reaches what a mark reading one record at a time reaches.
  - A damaged manifest is the same single record it cannot walk.
  - An older snapshot's walk, under a budget too small to keep the newer's runs, fetches no more than the records only it reaches.

---

## Context

A retention pass marks the closure of every snapshot it keeps ([architecture 07](../architecture/07-retention-and-gc.md) §3, step 3). The service runs one for an expiry and for a person's deletion. Its sweep walks the standing snapshots before a condemned blob goes. A whole-copy peer's keep-set is marked the same way. For each of these the reader is given the catalogue's locations, and reads a metadata blob from the copy kept here first ([ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md) §3, Amendments 3 and 4).

The mark walks each snapshot's tree. For each page of a folder, it read the page and then each record the page names, one at a time: a file's manifest or a subfolder's page. Each was a ranged read of its blob, and each waited out a round trip before the next was asked for. A reader given a location source can instead fetch the records a caller names in a few coalesced reads, and hold them for the reads that follow ([ADR-0068](0068-the-catalogue-directed-restore-read.md)). A catalogue projection now does that for the same walk ([ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md)). The mark did not.

In a repository of two snapshots of four folders of twelve small files, the mark made 60 reads of the 2 metadata blobs. Through a 30 ms round trip, a whole mark took 2 082 to 2 093 ms, its survey and the reader's load included. A metadata copy kept here answers from local disk, where a record read cost about 77 µs ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)). But a pass reads every record of every snapshot it keeps.

## Decision

1. **A page's records are fetched before they are read.** Once the walk has decoded a tree page, it asks its reader to fetch each record the page names, and the page after it in the folder's chain, before it reads the first.
   - The reader plans the fetch under its prefetch policy ([ADR-0068](0068-the-catalogue-directed-restore-read.md) §3). Records in one blob coalesce into runs, the runs are held for the reads that follow, and one call fetches no more than the budget.
   - A reader without a location source fetches nothing, and the walk reads as it did.
2. **What the walk has reached is not fetched.** The walk reads a record once, the first time a snapshot reaches it. So a record already reached is left out of the fetch. Snapshots share most of their folders: without this, an older snapshot's walk fetched again each folder the newer's walk had read, once its runs were evicted.
3. **The walk is otherwise unchanged.** It reads the same records in the same order, and reaches the same set. A record read from a held run is checked as one read alone is. A damaged record fails closed, falls back to its blob's footer ([ADR-0068](0068-the-catalogue-directed-restore-read.md) §2), and is the record the mark cannot walk, as it was.

## Consequences

- The measurements:

  | Shape | Reads before → after | Through 30 ms before → after |
  |---|---|---|
  | two snapshots, four folders of twelve files, two metadata blobs | 60 → 8 | 2 082–2 093 → 608–713 ms |
  | the same, each folder written as a chain of pages | 73 → 8 (17 when the next page is not fetched) | not measured |
  | the same, with no gap bridged | 60 → 17 (60 when the files are left out) | not measured |

  The times were measured three times each, for a whole mark: the survey, the reader's load and the walk.
- Under a budget of 4 KiB, the older snapshot's walk fetched 1 416 bytes. The 4 records only it reaches are at most 1 639 bytes. Without decision 2 it fetched 10 049.
- What the reader fetches it holds until its budget evicts it: at most the prefetch budget, 64 MiB (NFR-PERF-001).
- A run reads what lies between the records it coalesces, up to the reader's bridge bound.

## Alternatives considered

- **Fetch what the walk reached again.** This is what [ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md) does for a projection, where no test could tell the difference. Here it costs the bytes the measurements show.
- **Fetch a snapshot's records all at once.** The walk learns what a page names only by reading the page.

## What remains

- A file's reference runs are still read one at a time. A file needs runs only past 262 144 pieces, about 256 GiB.
- One blob's runs are fetched one after another, as for every caller of the reader's fetch.
- Three marks are given no locations, so they fetch nothing and read a record at a time: a replica's keep-set at copy time, a destination's spares, and a staging archive's retirement. Whether the catalogue's locations hold for the store each reads is a question for each.
- Where a policy keeps deleted files, the survey a keep-set makes first reads each snapshot's tree a record at a time, and fetches nothing ahead.

| Mutant | Tests red |
|---|---|
| no prefetch | 4 |
| what the walk reached fetched again | 1 |
| the next page left out | 1 |
| folders left out of the prefetch | 1 |
| files left out of the prefetch | 1 |
| the prefetch after the page's entries are walked | 4 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A retention mark fetches the records each tree page names that it has not reached, and the page after it, before reading them. Two snapshots of 48 files read in 8 reads rather than 60, and through a 30 ms round trip in 608 to 713 ms rather than 2 082 to 2 093 ms. `Retention/StagingMark`; `Repository.Tests/MarkPrefetchTests` |
