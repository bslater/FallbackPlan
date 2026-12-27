# ADR-0245 — A read-back proves eight blobs at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-VER-001 (each blob is still proved by bytes read back from the destination, against a tag the destination never held), NFR-PERF-001 (the record reads held at once hold no more than 16 MiB between them)
**Related:** [ADR-0199](0199-a-backup-is-proven-at-each-destination-it-lands-at.md) (the new backup's blobs a pass proves), [ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md) (the window the records are read through, its byte budget since [Amendment 5](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object), and the blobs' opens since [Amendment 7](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time)), [architecture 09 §5.3](../architecture/09-replication-and-peers.md#53-sampling-policy) (what a pass samples)

**Built:**
- The proof: `Replication/ReplicaVerifier`. It reads the record it proves each blob by for up to eight blobs at once, within 16 MiB, and tallies each in the order the blobs were named. The chunk and digest tiers stay one blob at a time, in that order.
- The tests: `Replication.Tests/ReadBackProofAheadTests`.
  - Through a store with a round trip, a proof holds eight record reads at once and proves every blob by its tag.
  - Records of 6 MiB are read two at a time, whether stored as they open or compressed to a fraction of that.
  - Two blobs whose records fail are named in the order the blobs were named, though the later one's read answers first.
  - The digest tier spends its budget on the sealed blobs in the order named.
  - A record read that fails fails the proof and leaves no read running.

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

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A read-back's proof, `Replication/ReplicaVerifier`, reads the records it proves blobs by eight at a time through `Storage.Abstractions/ListingReadAhead`, within 16 MiB, and tallies each in the order the blobs were named; the chunk and digest tiers stay one blob at a time. Through a 30 ms round trip, a proof of 64 blobs takes 1 277 to 1 285 ms rather than 3 072 to 3 219 ms |
