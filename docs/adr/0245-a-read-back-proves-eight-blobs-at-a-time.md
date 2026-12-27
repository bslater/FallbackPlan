# ADR-0245 — A read-back proves eight blobs at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-VER-001 (each blob is still proved by bytes read back from the destination, against a tag the destination never held), NFR-PERF-001 (the record reads held at once hold no more than 16 MiB between them)
**Related:** [ADR-0199](0199-a-backup-is-proven-at-each-destination-it-lands-at.md) (the new backup's blobs a pass proves), [ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md) (the window the records are read through, its byte budget since [Amendment 5](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object), and the blobs' opens since [Amendment 7](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time)), [architecture 09 §5.3](../architecture/09-replication-and-peers.md#53-sampling-policy) (what a pass samples)

> **Amendment 1 (2026-12):** the comparison half compares eight samples at a time as well. See [Amendment 1](#amendment-1-2026-12--a-read-backs-comparison-compares-eight-samples-at-a-time).

**Built:**
- The proof: `Replication/ReplicaVerifier`. It reads the record it proves each blob by for up to eight blobs at once, within 16 MiB, and tallies each in the order the blobs were named. The chunk and digest tiers stay one blob at a time, in that order.
- The tests: `Replication.Tests/ReadBackProofAheadTests`.
  - Through a store with a round trip, a proof holds eight record reads at once and proves every blob by its tag.
  - Records of 6 MiB are read two at a time, whether stored as they open or compressed to a fraction of that.
  - Two blobs whose records fail are named in the order the blobs were named, though the later one's read answers first.
  - The digest tier spends its budget on the sealed blobs in the order named.
  - A record read that fails fails the proof and leaves no read running.
- Since Amendment 1, the comparison half: `Replication/ReplicaVerifier` compares up to eight samples with the source at once, within 16 MiB counting both copies of each range, reads a sample's replica only once its source has answered, and tallies each in the order named. Held by `Replication.Tests/ReadBackComparisonAheadTests`.

---

## Context

A pass that syncs a set to a local path or an object store reads the destination back before it says the destination holds the set. A pass to a peer whose blobs cannot be challenged reads it back the same way. The read-back opens the sampled blobs where they sit and reads one record from each, chosen at random. The record's tag was computed under a key the destination never held, so a record that reads proves its blob ([architecture 09 §5.4](../architecture/09-replication-and-peers.md#54-what-this-does-not-prove)).

The sample is the destination's rotating share, sixteen keys where it states none. Beside it are the new backup's blobs that no backup proven there before needed, up to 256 a pass ([ADR-0199](0199-a-backup-is-proven-at-each-destination-it-lands-at.md)). So a pass after a backup that wrote 256 blobs opens and reads 256 blobs at every destination it lands at.

The opens go eight at a time since [ADR-0242 Amendment 7](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time). The records were still read one blob after another, a round trip each. Through a 30 ms round trip, a proof of 64 blobs took 3 072 to 3 219 ms. About 1.9 s of that was the record reads.

A blob's proof can go on to two further tiers when its record is sealed to a key this side does not hold:

- The chunk tier challenges one leaf of the blob. It runs only at a peer that offers it, and its client answers one request at a time in any case.
- The digest tier reads the whole blob and hashes it. It spends a byte budget across the pass, so which blobs it reaches depends on the order it reaches them in.

Both ask the caller's catalogue for what the writer signed. That catalogue is one connection, which answers one question at a time.

## Decision

1. **Eight record reads at a time.** The proof reads each blob's chosen record through `ListingReadAhead`, eight at once.
2. **No more than 16 MiB at once.** Each read is counted at the larger of its record's stored length and the length it opens to, within the window's budget. A record may be stored at up to 64 MiB, and a compressed one opens to more than it stores. So eight of the largest records are never held together, and one larger than the budget is read alone.
3. **Tallied in the order named.** Each blob is counted proved or failed in the order the blobs were named, whichever read answered first. So the failures a pass names come in the same order as from a pass one blob at a time.
4. **The further tiers stay one blob at a time.** A record that reads as sealed goes to the chunk tier and then the digest tier as before, one blob after another in the order named. The digest budget is spent on the same blobs, and the catalogue is asked one question at a time.
5. **A failure leaves no read running.** A read that fails fails the proof once the reads named before it are answered, and the proof returns only once every read it started is answered.

## Consequences

- Through the 30 ms round trip, the proof of 64 blobs takes 1 277 to 1 285 ms rather than 3 072 to 3 219 ms, each measured three times. The record reads in it take about 250 ms rather than about 1.9 s.
- A pass that proves 256 of a new backup's blobs through the same round trip waits about 1 s for their records rather than about 8 s, at each local path and object store it lands at.
- Through a peer, the reads wait their turn in its client, one request at a time, as they did.
- The requests are unchanged: one read a blob, after its open. A store sees up to eight records read at once.
- A proof that fails may have read up to seven records beside the failed one. Their blobs are neither proved nor failed, as when a proof fails one blob at a time.

## Alternatives considered

- **Run the chunk and digest tiers in the window too.** The chunk tier runs only at a peer, whose client takes one request at a time, so nothing would be gained. The digest tier reads whole blobs under a budget spent in order, and is bounded by bytes, not round trips. Both ask the catalogue, which would have to answer from several threads.
- **Count a read at its stored length alone.** A compressed record opens to more than it stores, and the opened bytes are what a read holds at its largest.

## What remains

- A read-back's comparison half reads each sample it has left, at the source and at the destination, one after another ([architecture 09 §5.3](../architecture/09-replication-and-peers.md#53-sampling-policy)).

  > **2026-12, later.** It compares eight samples at a time since [Amendment 1](#amendment-1-2026-12--a-read-backs-comparison-compares-eight-samples-at-a-time).

## Amendment 1 (2026-12) — a read-back's comparison compares eight samples at a time

**Context.** What remained above. The samples the tag proof does not reach are compared byte for byte with the source: the metadata objects of the rotating sample, the newest backup's own record, and every sample where no repository is handed in. Each is a read of its range at the source and then one at the destination. One sample after another, that was two round trips a sample. Through a 30 ms round trip at each side, sixteen samples took 1 024 to 1 036 ms, measured three times.

**Decision.**

1. **Eight samples at a time.** The comparison reads its samples through `ListingReadAhead`, eight at once.
2. **No more than 16 MiB at once.** Each sample is counted at twice its range's length, since it holds the range from each side until they are compared. A range is at most 4 KiB as the sampler draws it, but the verifier takes whatever range it is given.
3. **The source first.** A sample's destination is read only once its source has answered. A range the source cannot read is no ground truth, and asks nothing of the destination, as before.
4. **Tallied in the order named.** Each sample is counted passed, failed or archived in the order the samples were named, whichever answered first.
5. **A pass that stops leaves no read running.** The comparison returns only once every read it started is answered, cancelled or not.

**Consequences.**

- Through the same round trips, sixteen samples take 125 to 132 ms, measured three times.
- A destination that states a larger rotating sample ([ADR-0035 Amendment 4](0035-destination-fitness.md#amendment-4-2026-11--a-destinations-rotating-sample-is-a-setting)) pays two round trips for every eight samples rather than for each one.
- The requests are unchanged: one read at each side a sample. A store sees up to eight ranges read at once.

**Alternatives considered.**

- **Read both sides of a sample at once.** It would save a round trip for every eight samples. It would also read the destination for a range the source cannot vouch for. A destination that failed that read could fail a pass that the source had nothing to say about.

**Tests.** `Replication.Tests/ReadBackComparisonAheadTests`:

- Through stores with a round trip, the comparison holds eight samples' reads at once at each side and passes every one in the order named.
- Ranges of 3 MiB are compared two at a time.
- Two damaged samples are named failed in the order named, though the later one's read answers first.
- A sample the source cannot read is passed over without its destination being asked. This is a guard: it passed before and after.
- A cancelled comparison leaves no read running at either side.

Four of the five were red before the change. Five mutants were tried, and each turned at least one test red:

| Mutant | Tests red |
|---|---|
| one sample at a time | 4 |
| no byte budget | 2 |
| each sample counted at one copy of its range | 1 |
| the destination read beside the source | 1 |
| failures tallied as they answer | 1 |

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A read-back's proof, `Replication/ReplicaVerifier`, reads the records it proves blobs by eight at a time through `Storage.Abstractions/ListingReadAhead`, within 16 MiB, and tallies each in the order the blobs were named; the chunk and digest tiers stay one blob at a time. Through a 30 ms round trip, a proof of 64 blobs takes 1 277 to 1 285 ms rather than 3 072 to 3 219 ms |
| 2026-12 | Amendment 1 | The comparison half, `Replication/ReplicaVerifier`, compares up to eight samples with the source at once through `Storage.Abstractions/ListingReadAhead`, within 16 MiB counting both copies of each range, reads a sample's destination only once its source has answered, and tallies each in the order named. Through a 30 ms round trip at each side, sixteen samples take 125 to 132 ms rather than 1 024 to 1 036 ms |
