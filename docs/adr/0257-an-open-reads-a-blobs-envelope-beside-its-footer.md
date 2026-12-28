# ADR-0257 — An open reads a blob's envelope beside its footer

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:**
- keeps FR-ARCH-012: an open still authenticates its footer from the blob and the repository keys alone, and decodes the same record table.
- keeps NFR-PERF-009: an open makes the same three reads of the same ranges, and asks for a blob that is gone once.
- serves NFR-PERF-015: a targeted forensic scan opens each footer it reads in two round trips rather than three.
- keeps NFR-PERF-001: an open holds its envelope's read, at most 168 bytes, while its footer arrives.

**Related:**
- [ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md): a full load opens eight blobs at a time, and its amendments carry the window to the recovery tool, the targeted load and a compaction. Each of those opens took three round trips; it now takes two. Its Context and Consequences carry scoped notes.
- [ADR-0252](0252-a-reader-asks-for-a-blob-its-store-does-not-hold-once.md): a reader asks for a blob its store does not hold once. The locator is read alone so that this stays true.
- [ADR-0168](0168-a-prefetch-takes-a-blobs-envelope-only-where-the-read-may-want-it.md): the restore read path takes a blob's envelope in the run that reads its records. That path does not open the blob, and is unchanged.

**Built:**
- The open: `Repository.Packing/BlobReader` asks for a blob's envelope beside its footer once its locator has answered. It judges the footer first, and cancels and awaits the envelope's read when the footer is refused.
- The tests: `Repository.Tests/EnvelopeBesideFooterTests`.
  - The locator is asked for alone, and the footer once it has answered. The envelope is asked for while the footer is held. No more than two reads are held, and the record table opens.
  - A blob that is gone is asked for once.
  - A blob gone after its locator is refused at its footer, with the message given when only the footer is refused. The envelope's read, still held, is cancelled and has answered before the open does.
  - An envelope read that fails at once does not take the place of the footer's refusal, or of a footer that declares the wrong table length.
  - An envelope that will not read refuses the open once the footer has answered.
  - An open cancelled while both reads are held cancels both and leaves neither running.
- The tests that count reads held at once now count an open's two: `Repository.Tests/BlobLoadReadAheadTests`, `Repository.Tests/CompactionReadAheadTests`, `Repository.Tests/RecoveryReadAheadTests` and `Repository.Tests/ForensicScanWaitTests`. `Repository.Tests/PlanReadAheadTests` counts a plan's manifests and leaves its opens' envelopes out of the count.

---

## Context

Every reader that opens a blob opens it through `BlobReader.OpenAsync`:
- the full and targeted loads;
- the recovery tool;
- the forensic rebuild;
- a compaction;
- a verify sweep;
- a restore plan, for its metadata blobs;
- the command line's lookups.

An open reads three ranges, and each read waited for the one before it:

1. the footer locator, the last 16 bytes, which says where the footer starts;
2. the footer, from there to the locator;
3. the envelope, up to its first 168 bytes, whose key-derivation selectors the footer's authentication needs.

Nothing the first two reads find decides the third. The envelope starts at offset 0, and how much of it is read depends only on the blob's length. So an open waited out three round trips where two would do.

[ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md) and its amendments open eight blobs at once wherever a reader opens many. A load then waits about three round trips for every eight blobs, and the third of each three is this one. Through a 30 ms round trip:
- one open took 94 to 96 ms;
- a full load of 14 blobs took 221 to 229 ms, eight at a time.
- A targeted forensic scan took 19.48 s, eight at a time. It had no placement hint, and its target was in the last of 1 600 data blobs. That is about 4.9 minutes at scale M ([phase-0 benchmarks §7](../phase-0-benchmarks.md#7-time-to-the-first-restored-file-nfr-perf-015)).

## Decision

1. **The envelope is asked for beside the footer.** Once the locator has answered, the open asks for the footer and the envelope together, and judges the footer as it arrives.
2. **The locator is read alone.** It is the read that finds a blob gone. If the envelope were asked for beside it, a blob that is not there would get a second request. A reader that remembers a miss asks for such a blob once ([ADR-0252](0252-a-reader-asks-for-a-blob-its-store-does-not-hold-once.md)), and so does an open.
3. **The footer is judged first.** The footer's read, its header and the table length it declares are each judged before the envelope, whichever answers first. So an open refuses a blob for the same reason, with the same message, as it did when it read them one after another. When the footer is refused, the envelope's read is cancelled and awaited before the open answers, so no read outlives the open.
4. **The same reads.** The ranges and their number are unchanged: three reads an open, of the same bytes.

## Consequences

- Each shape was measured back to back with the open as it was, through a 30 ms round trip:

  | Shape | Before → after |
  |---|---|
  | one open | 94–96 → 63–68 ms |
  | a full load of 14 blobs, eight at a time | 221–229 → 159–166 ms |
  | a compaction of 32 candidates of six records of 1 KiB, every other one live | 1 157–1 159 → 1 123–1 126 ms |
  | a targeted forensic scan without its hint, target in the middle of 1 600 data blobs, eight at a time | 9.93 → 6.67 s |
  | the same, target in the last data blob | 19.48 → 13.05 s |
  | the same, one footer at a time | 154.17 → 102.75 s |
  | a targeted forensic scan with its hint, eight at a time | 0.32 → 0.26–0.27 s |

  Scaled to scale M's 24 000 data blobs, the scan's worst case without its hint is about 3.3 minutes through 30 ms rather than 4.9.
- A compaction gains little. Its opens already run while it carries the candidate before them, and its runs are most of what it waits for ([ADR-0242 Amendment 9](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-9-2026-12--a-compaction-opens-eight-candidates-at-a-time), What remains).
- An open holds two reads at once where it held one, so eight opens at once hold up to sixteen. A store now sees up to sixteen requests from a load, where it saw eight, and the tests that count reads held say so. ADR-0242's eight is unchanged, since it counts opens.
- A footer that is refused may cost a request for an envelope the open does not use. The read is cancelled, but a store may already have served it. A footer is refused when its blob went after its locator was read, or when it is damaged. Both are rare.
- An open holds at most 168 more bytes while its footer arrives (NFR-PERF-001).
- A peer's retrieval client serves one request at a time ([ADR-0041](0041-guided-restore-and-peer-retrieval.md)). So over a peer, the envelope's read waits behind the footer's, and an open is neither faster nor slower.
- On a local path, nothing changes that can be measured.

## Alternatives considered

- **Ask for the envelope beside the locator.** It would also take two round trips. But a blob that is gone would be asked for twice, and so would one whose locator is damaged or points outside it. A restore around lost blobs asks for each lost blob it meets, and ADR-0252 brought those asks from 194 to 10.
- **Read the tail speculatively.** The first read would take the last 64 KiB or so, so a small enough footer would arrive with its locator. Opening a small blob would then take one round trip, with its envelope beside it. But a footer's size is not known until its locator is read. A footer at scale M holds about 128 records, a few KiB, while a metadata blob's can reach 16 MiB. A guess too large reads bytes nobody wanted, and one too small still needs a second read. It changes what an open reads and how much, which this record keeps. It is left open.
- **Leave it.** The third round trip is a third of what every load waits for.

## What remains

- The locator and the footer still follow each other, so an open still waits two round trips. A speculative tail read, as above, would take that to one for a small footer.
- Over a peer, the two reads queue on the retrieval session.

Each mutant turns a test red:

| Mutant | Tests red |
|---|---|
| the envelope asked for beside the locator | 3 |
| the envelope judged before the footer | 3 |
| the footer's length judged after the envelope | 1 |
| the envelope not cancelled when the footer is refused | 1 |
| the envelope not awaited before the refusal | 2 |
| the envelope asked for after the footer, as it was | 8 |

A store can take a while to answer a cancelled read, as one tearing down a request does, and the tests' store is made to. Without that lag, an open that cancels the envelope's read but does not wait for it would pass, since the read would answer before the open did.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | An open, `Repository.Packing/BlobReader`, asks for a blob's envelope beside its footer once its locator has answered, and judges the footer first. Through a 30 ms round trip, one open takes 63 to 68 ms rather than 94 to 96 ms. A forensic scan without its hint, eight at a time over 1 600 data blobs, takes 13.05 s rather than 19.48 s. ADR-0242's Context and Consequences carry scoped notes. `Repository.Tests/EnvelopeBesideFooterTests` |
