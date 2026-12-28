# ADR-0251 — A catalogue projection fetches each folder's records before reading them

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-MAN-002 (a rebuild records what it read, the same findings in the same order, and one that could not read a record is tried again at the next open); keeps NFR-PERF-001 (what the projection holds of the blobs is bounded by its reader's prefetch budget)
**Related:** [ADR-0068](0068-the-catalogue-directed-restore-read.md) (the catalogue as a reader's location source, the coalesced read, and the footer fallback), [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) (a forensic walk reads a folder's file manifests in runs), [ADR-0242 Amendment 2](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-2-2026-12--a-catalogue-projection-and-a-publication-survey-read-eight-snapshots-at-a-time) (the projection reads eight snapshots at a time), [ADR-0151 Amendment 1](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md#amendment-1-2026-12--a-projection-reads-a-folder-several-snapshots-hold-once) (a folder several snapshots hold is read once)

**Built:**
- The walk: `Repository/CatalogueProjector` asks its reader to fetch the records a tree page names, and the page after it, before it reads the first of them.
- The rebuild: `Agent/CatalogueRebuild` gives its reader the locations of the index plane it rebuilt, for each record placed in a blob the load opened.
- The tests:
  - `Repository.Tests/ProjectionPrefetchTests`. A projection reads two snapshots of four folders in 8 reads of the 2 metadata blobs, and folders written as chains of pages in 8 too. It records what a projection reading one record at a time records. A damaged manifest is the same single finding. A copy that lost a blob is not asked for it at each record the index places there, and the projection records what one reading a record at a time records.
  - `Hosts.Tests/CatalogueRebuildPrefetchTests`: a catalogue rebuilt over a direct-ship set's vault reads its 40 files' manifests in at most 6 reads of the vault's one metadata blob.

---

## Context

A catalogue rebuilt over a copy of a repository projects every snapshot the copy holds: for a restore source or a drill, a heal from a destination, and an adoption (`Agent/CatalogueRebuild`). Since [ADR-0242 Amendment 2](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-2-2026-12--a-catalogue-projection-and-a-publication-survey-read-eight-snapshots-at-a-time), the projection reads eight snapshots at a time. It then walks each snapshot's tree. For each page of a folder, it read the page and then each record the page names, one at a time: a file's manifest or a subfolder's page. Each was a ranged read of its blob, and each waited out a round trip before the next was asked for.

The rebuild's reader loads every metadata blob's footer first, and reads a record through its footer with one ranged read a record. A reader given a location source can instead fetch the records a caller names in a few coalesced reads, and hold them for the reads that follow ([ADR-0068](0068-the-catalogue-directed-restore-read.md)). A restore does that for a file's segments, and the forensic walk does the same for a folder's manifests ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)). The rebuild gave its reader no location source, though it rebuilds the catalogue's index plane, which says where every record is, before it projects.

In a repository of two snapshots of four folders of twelve small files, the projection made 71 reads of the copy's 2 metadata blobs. Through a 30 ms round trip it took 2 430 to 2 510 ms.

## Decision

1. **A page's records are fetched before they are read.** Once the walk has decoded a tree page, it asks its reader to fetch every record the page names, and the page after it in the folder's chain, before it reads the first.
   - The reader plans the fetch under its prefetch policy ([ADR-0068](0068-the-catalogue-directed-restore-read.md) §3). Records in one blob coalesce into runs, the runs are held for the reads that follow, and one call fetches no more than the budget.
   - A reader without a location source fetches nothing, and the walk reads as it did.
2. **The rebuild gives its reader the index plane's locations.** Once the index plane is rebuilt, the reader asks the catalogue where a record is. A record read from a location fails closed, and falls back to its blob's footer ([ADR-0068](0068-the-catalogue-directed-restore-read.md) §2). So a wrong location costs a read, not the record.
3. **Only for records in a blob the load opened.** The index can place a record in a blob the copy does not hold while a loaded footer lists it in another. A record written again by a later publication, whose blob the copy lost, is one.
   - The location source answers nothing for a record the index places in a blob the load did not open, and such a record is read through the footers, as it was.
   - Without this, the reader looked for the missing blob three times for each such record, for the fetch, the read and the fallback, and asked under both of its keys each time. An unread record would also have been recorded as one whose blob is gone, where the rebuild records it as one no loaded blob holds.
4. **The walk is otherwise unchanged.** It reads the same records in the same order and records the same entries, versions and findings. It takes a folder it already projected as held ([ADR-0151 Amendment 1](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md#amendment-1-2026-12--a-projection-reads-a-folder-several-snapshots-hold-once)). A damaged record is the finding it was, read through its footer.

## Consequences

- The measurements:

  | Shape | Reads before → after | Through 30 ms before → after |
  |---|---|---|
  | two snapshots, four folders of twelve files, two metadata blobs | 71 → 8 | 2 430–2 510 → 612–635 ms |
  | the same, each folder written as a chain of pages | — → 8 (18 when the next page is not fetched) | not measured |
  | a direct-ship set's vault, four folders of ten files, one metadata blob | 46 → 5 | not measured |

  The times were measured three times each.
- A copy that lost the blob the newer snapshot published was asked for blobs 406 times, with the locations unqualified, while the projection read every file of the older snapshot through the footers. With decision 3 it was asked twice, both for the blob it holds.
- What the reader fetches it holds until its budget evicts it: at most the prefetch budget, 64 MiB (NFR-PERF-001). The reader lasts the rebuild, so a run fetched for one snapshot serves the next one's reads of the same records.
- A run reads what lies between the records it coalesces, up to the reader's bridge bound.
- The reader asks the catalogue where each record is, so it must not outlive the catalogue. Every caller holds the catalogue open while it uses the reader. An adoption reads the recorded shape through the same reader afterwards, and those reads go through the locations too.

## Alternatives considered

- **Plan the fetch from the loaded footers, with no location source.** The footers say where every record of a loaded blob is, and they are what the copy holds. But a loaded reader with no location source is how most restores read, and the reader fetches nothing for it. Planning from the footers would change every one of those reads.
- **The index plane's locations, unqualified.** Decision 3 says what that costs a copy that lost a blob.
- **Leave out a folder the pass already projected.** It is not read again, so fetching it is wasted. In the measurements it made no difference, even with a budget small enough to evict: its page lay in a run already held, or in one fetched for its neighbours. No test could hold it.

  > **2026-12 ([ADR-0253](0253-a-retention-mark-fetches-each-folders-records-before-reading-them.md) decision 2):** a retention mark leaves out what its walk reached. There a test holds it: under a 4 KiB budget, an older snapshot's walk fetched 1 416 bytes, and 10 049 without it.
- **Fetch a snapshot's records all at once.** The walk learns what a page names only by reading the page.

## What remains

- The reader asks the store for a blob under its data key first, so each metadata blob costs a request that misses.
- The reader remembers where a blob is, not that its store lacks one. A reader whose location source names a blob its store does not hold asks for it at each record it reads from there. Decision 3 keeps the rebuild clear of that. A restore over a copy that lost a blob is not.

  > **2026-12 ([ADR-0252](0252-a-reader-asks-for-a-blob-its-store-does-not-hold-once.md)):** a reader now remembers a blob its store does not hold, for its life, and asks for it once.

| Mutant | Tests red |
|---|---|
| no prefetch | 3 |
| folders left out of the prefetch | 1 |
| files left out of the prefetch | 1 |
| the next page left out | 1 |
| no locations in the rebuild | 1 |
| locations in blobs the load did not open | 1 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A catalogue projection fetches each tree page's records, and the page after it, before reading them, through the locations the rebuild's index plane gives its reader for records in blobs the load opened. Two snapshots of 48 files read in 8 reads rather than 71, and through a 30 ms round trip in 612 to 635 ms rather than 2 430 to 2 510 ms. `Repository/CatalogueProjector`; `Agent/CatalogueRebuild`; `Repository.Tests/ProjectionPrefetchTests`; `Hosts.Tests/CatalogueRebuildPrefetchTests` |
