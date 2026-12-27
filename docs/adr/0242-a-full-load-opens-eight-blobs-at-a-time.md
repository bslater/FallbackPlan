# ADR-0242 — A full load opens eight blobs at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps NFR-PERF-001 (what a load holds beyond what it admits is bounded by how many it opens at once); keeps NFR-REL-004 (a blob that will not open is skipped, the same blobs in the same order, and the rest load); keeps FR-ARCH-006 and FR-MAN-007 (the read side still rests on footers alone)
**Related:** [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) (the window this widens to any fetch), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild) (the footer scan, which already opens eight at a time), [architecture 05 §5](../architecture/05-storage-providers.md#5-request-economics) (what a request costs), [ADR-0041](0041-guided-restore-and-peer-retrieval.md) (the targeted load, which this does not change)

**Built:**
- The window: `Storage.Abstractions/ListingReadAhead`, which now fetches whatever a reader asks for each listed object, up to the number it is given at once, and releases each value it fetched and never handed back.
- The load: `Repository/RepositoryReader`. Its full load opens up to `FootersInFlight` blobs at once, eight unless told otherwise, and admits or skips each in the order the store listed it.
- The tests:
  - `Repository.Tests/EndToEnd/BlobLoadReadAheadTests`:
    - Through a store with a round trip, a full load holds eight footer reads at once, and a load one wide holds one.
    - A blob copied under a key that lists before the original, whose reads are held until the original's have begun, still serves every record the two share, as a load one at a time does.
    - Two blobs that will not open are skipped in listing order, and the rest load as a load one at a time loads them.
    - A width below one is refused, and eight is the default.
  - `Storage.ContractTests/ListingReadAheadTests`: a value fetched and never taken is released, whether the reader stopped early or a fetch before it failed, and a value the reader took is not.

---

## Context

Many readers load every blob a repository holds: each retention pass, each check, each restore of a whole snapshot, a destination's convergence, staging's retirement and the recovery tool. `RepositoryReader`'s full load lists `blobs/` and opens each blob through its recovery footer. An open is three ranged reads, one after another: the footer locator at the tail, the footer it points at, and the envelope at the head.

Until now the load opened one blob, admitted it, and only then asked for the next. On a local path that costs nothing: 14 blobs load in under 5 ms. Through a store with a 30 ms round trip, the same 14 blobs took 1.38 to 1.41 s, three round trips a blob. A repository of 10 000 blobs, about 1.3 TB at the default 128 MiB blob, would wait about 15 minutes on every load.

The forensic scan already opens eight footers at once ([architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)), with the same `BlobReader` and the same kind of object-identifier deriver. ADR-0241 built a window for the journal, and its Amendment 1 shared it with the snapshot survey. That window read each object whole, and an open is not a whole read.

## Decision

1. **The window takes any fetch.** `ListingReadAhead.FetchAsync` takes a listing, a fetch for each entry, how many fetches to hold at once, and a release.
   - It starts a fetch as each entry is listed. Once that many are held, it waits for the first one listed before starting another.
   - It hands back each value in listing order.
   - When it stops early, or a fetch fails, it cancels what is still in flight and waits for it. It then releases every value that was fetched and not handed back.
   - Reading an object whole is one such fetch, and `ReadAsync` is now that.
2. **A full load opens through it.** `RepositoryReader.LoadBlobsAsync` opens up to `FootersInFlight` blobs at once, eight unless told otherwise.
   - Opens that fail for damage or because the store has archived the blob come back as skips, not as failures.
   - Each blob is admitted or skipped in listing order, and a skip is logged then, as before.
   - A store fault still fails the load, as it did.
   - A blob opened and never admitted, because the load ended first, is disposed.
3. **Order is kept because it decides.** A record two blobs hold is served by the first blob admitted. The duplicate is legitimate: the same segment archived twice. So which blob serves a record must not depend on which open answered first.
4. **Eight, the footer scan's width.** An open holds its blob's record table, and the reader keeps every blob it admits in any case. So the window adds at most eight blobs' tables, held a little early, to what the load holds at its end.

## Consequences

- Through a 30 ms round trip, the 14 blobs above load in 221 to 227 ms where they took 1 376 to 1 407 ms, each measured twice. The repository of 10 000 blobs would wait about 2 minutes rather than 15.
- Every caller of the full load gains, because each takes the reader as it is.
- The requests are unchanged: three a blob, as before. A store sees up to eight blobs being opened at once, as the forensic scan already asks of it.
- Nothing changes on a local path.
- A load fails on a store fault as it did, though the fault may now come from a blob opened ahead of the one being admitted. The blobs before it are admitted first, as they were.

## Alternatives considered

- **Admit each blob as its open comes back.** It would save no time, since the window already waits on the slowest of eight. And it would let a record two blobs hold be served from whichever answered first, so a restore or a check would differ from one run to the next.
- **Open the targeted load several at a time too.** The targeted load ([ADR-0041](0041-guided-restore-and-peer-retrieval.md)) asks for each named blob's metadata before opening it, so it does not start from a listing. Its main caller reads through a peer, whose client serialises its requests in any case. It stays as it is.
- **Fold the forensic scan's window into this one.** The scan reads its hinted parts and its listing through two loops and resumes from a checkpoint. Moving it is a refactor with nothing to gain at present.

## What remains

- The targeted load, as above.
- The forensic scan keeps its own window, as above.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A full load opens up to eight blobs at once through `Storage.Abstractions/ListingReadAhead` and admits or skips each in listing order; through a 30 ms round trip, 14 blobs load in 221 to 227 ms rather than 1 376 to 1 407 ms |
