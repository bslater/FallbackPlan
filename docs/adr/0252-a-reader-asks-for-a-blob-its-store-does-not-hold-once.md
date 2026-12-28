# ADR-0252 — A reader asks for a blob its store does not hold once

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-RST-007 (a record the own store will not serve is read from the next copy that will, and the own store is passed over as not holding the blob); keeps FR-RST-005 (with no copy to read it from, each file such a record belongs to fails as not held, and the run keeps its receipt). NFR-PERF-009 counts reads, which are unchanged.
**Related:** [ADR-0068](0068-the-catalogue-directed-restore-read.md) (the catalogue-directed read and its lookup of a record's blob), [ADR-0172](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md) §2 (a blob that goes during the run), [ADR-0075](0075-a-restore-reads-around-damage.md) §5 (what a copy passed over is called), [ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md) (whose What remains named this)

**Built:**
- The reader: `Repository/RepositoryReader` remembers a blob its own store does not hold, as it remembers one it does, for as long as it reads. A blob found gone during the run is remembered as not held rather than forgotten.
- The tests:
  - `Repository.Tests/ReadAroundTests`. A restore that reads 16 records around four data blobs its own store does not hold asks for each blob's keys once. A blob that goes after the reader first read from it is asked for once more, and not again at the records after it. With no other copy, each record of a blob the store does not hold still fails as not held, and the blob is asked for once.
  - `Repository.Tests/CountingObjectStore` records the key of each metadata request.

---

## Context

A reader given a location source finds a record's blob by asking its store for the blob's metadata: under its data key first, then under its metadata key. It remembered each blob it found. It did not remember one it did not find, so every record placed in such a blob asked again. The record's read asks once. The fallback that opens the blob's footer asks again ([ADR-0068](0068-the-catalogue-directed-restore-read.md)). A restore's prefetch asks for each file's records as well. Each request is a round trip, made before the reader turns to another copy.

A blob the reader found gone during the run fared the same. The reader forgot where it was ([ADR-0172](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md) §2), and each record after that asked again.

The other copies were already spared this: what a copy holds, or does not, the reader remembers for its life ([ADR-0172 Amendment 1](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-1-2026-10--at-another-copy-too)).

A restore of four files whose data blobs the own store no longer holds made 194 metadata requests of it, for 16 records read from a copy. Through a 30 ms round trip at each store it took 7 008 to 7 167 ms.

## Decision

1. **A blob not held is remembered.** When neither of a blob's keys finds it, the reader keeps that answer as it keeps a blob it found. Each later record placed there is read from another copy, or fails as not held, without asking again.
2. **A blob that goes is remembered as gone.** When a read fails as damage fails and the store says it no longer holds the blob, the reader keeps the blob as one not held, where it had forgotten it. Its framing and footer stay, as [ADR-0172](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md) §2 has them.
3. **For the reader's life.** A blob is written before anything places a record in it. A publication tells the live catalogue where its records are only once its blobs are durable. A rebuilt catalogue reads index deltas, which are published after their blobs. So a blob the store does not hold when the reader asks is not one still to come: it is gone, and stays gone while this reader reads. Every reader with a location source lasts one run: a restore, a retention pass, a convergence, or a rebuild.
4. **Nothing else changes.** Records are read in the same order, from the same copies, with the same outcomes. A copy passed over is named as before ([ADR-0075](0075-a-restore-reads-around-damage.md) §5).

## Consequences

- The measurements, each taken three times:

  | Shape | Metadata requests of the own store, before → after | Through 30 ms at each store, before → after |
  |---|---|---|
  | a restore reading 16 records around 4 data blobs the own store does not hold | 194 → 10 | 7 008–7 167 → 1 120–1 257 ms |
  | 4 records read after their blob went from the own store | 15 → at most 1 | not measured |
  | 5 records of a blob the own store does not hold, with no other copy | 20 → at most 2 | not measured |

  The 10 that remain are each lost blob's two keys and the metadata blob's two.
- A direct-ship set's store asks its own copy and then each destination in turn for a blob none holds. There, each request spared is spared at every destination.
- A blob brought back to the own store while a run reads, by a copy-back, is still one that store does not hold for the rest of that run. Its records are read from another copy, or fail as not held where there is none. Before, a record after the copy-back could have found it back. The next run finds it.

## Alternatives considered

- **Ask under the blob's class first.** It would spare the first request for each metadata blob. But a location does not say which class its blob is. A rebuilt catalogue has no blob rows, and the one encryption profile is shared by both classes.
- **Remember a miss for a while.** A reader lasts one run, and nothing that run does brings back a blob it lost. A time limit would only bring back the requests.

## What remains

- A reader still asks for a metadata blob under its data key first, a request that misses for each such blob ([ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md) What remains).

| Mutant | Tests red |
|---|---|
| a miss not remembered | 2 |
| a blob gone forgotten, not remembered as not held | 1 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A reader remembers, for its life, a blob its own store does not hold, and a blob found gone during the run, as not held. A restore reading 16 records around 4 lost data blobs asks its own store 10 times rather than 194, and through a 30 ms round trip takes 1 120 to 1 257 ms rather than 7 008 to 7 167 ms. `Repository/RepositoryReader`; `Repository.Tests/ReadAroundTests` |
