# ADR-0249 — A verify sweep checks eight blobs at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-VER-004 (full verification on demand reports per-object results, the same results in the same order as before), NFR-PERF-001 (what a sweep holds at once is bounded by stated numbers)
**Related:** [ADR-0042](0042-write-only-repositories.md) §7 (what a sweep can verify without a restore grant), [ADR-0245](0245-a-read-back-proves-eight-blobs-at-a-time.md) (the read-back, which proves a destination's blobs eight at a time), [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) and [ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md) (the window the sweep shares)

**Built:**
- The sweep: `Repository/VerifyEngine`. It verifies up to eight of the blobs it is given at once, at any level, and answers each in the order it was given.
- Its callers: the command line's `verify` and `check` in direct mode (`Cli/OperationGateway`), and the service's (`Agent/ServiceCommandHandler`).
- The tests:
  - `Repository.Tests/VerifySweepAheadTests`, through a store that holds each blob's reads. At each level, a sweep holds eight blobs at once and no more, and says what a sweep of one blob at a time says, in the same order. With every fourth blob damaged where the level sees it, and the answers of each run of eight coming back last first, the damaged blobs fail in listing order. A read the store refuses fails the sweep in its blob's turn, with every earlier blob answered and no read left running.
  - `Cli.Tests/DirectVerifySweepAheadTests`: direct mode's `verify` and `check` hold eight blobs at once, and name the damaged blobs in listing order.
  - `Hosts.Tests/ServiceVerifySweepAheadTests`: the service's `verify` of a set that ships straight to its destination holds eight of the destination's blobs at once and counts every one. Its `check` names the damaged blobs in listing order.

---

## Context

Full verification on demand (FR-VER-004) sweeps every blob a repository lists. The command line runs it in direct mode, over a repository on a local path. The service runs it for each set, over the destinations the set ships its blobs to, each a round trip away.

Each blob is verified at the level asked for ([specification 05 §8](../../specifications/repository-format/05-blob.md#8-verification)). Every level opens the blob, reading its locator, footer and envelope. The second then reads the whole blob and its locator again, and the third each of its records in turn. The sweep verified one blob, judged it, and verified the next. So a sweep through an object store waited out every round trip of every blob in turn.

Through a 30 ms round trip, a sweep of 21 blobs took 2 046 to 2 083 ms at the first level, 3 391 to 3 396 ms at the second and 2 495 to 2 499 ms at the third, measured three times. The blobs are 20 data blobs whose records are sealed and one metadata blob of 14 records.

## Decision

1. **Up to eight blobs at a time.** The sweep is the engine's (`VerifyEngine.VerifyBlobsAsync`), through the window the journal's reads and a full load use (`ListingReadAhead.FetchAsync`, `ListingReadAhead.DefaultInFlight`). The window counts blobs only: a verification holds one read at a time, never the blob, so a blob's length says nothing about what it holds.
2. **Answered in listing order.** Each blob's answer is given in the order the store listed it, whichever came back first. So the command line names the blobs that fail in the order it named them before, the service's check gives its findings in that order, and every count is what it was.
3. **A refused read fails the sweep in its blob's turn.** A blob that fails is an answer. A read the store refuses is not, and fails the sweep as it did. It is thrown once every blob listed before it has been answered, and no verification is left running when it is.
4. **The callers keep their words.** Direct mode and the service each take the engine's answers as they took their own loop's, so what each says, counts and returns is unchanged.
5. **A test can hold direct mode's reads.** A local path answers at once, so the command line's session takes a flow-scoped wrapper for its store (`CliSession.StoreInFlow`), as the service takes one for a destination's. It is null in production.

## Consequences

- Through the same round trip, the same sweep took 321 to 330 ms at the first level, 509 to 514 ms at the second and 765 to 770 ms at the third, measured three times, with eight blobs held at once. At the third level the metadata blob's 14 records, read in turn, are most of what is left.
- The requests are unchanged: what each level reads of each blob. A store sees up to eight blobs' reads at once. Through a peer they wait their turn in its client, which sends one request at a time.
- What a sweep says is unchanged: the blobs it counts, the blobs it names failed and their order, and the records it counts as sealed.
- What a sweep holds at once is up to eight blobs' footers. At the second level each also holds a 64 KiB buffer, and at the third one record, which is a segment or a metadata object. So the third level holds at most eight of those beside the footers.

## Alternatives considered

- **Counting each blob's length against a byte budget.** A blob is up to 512 MiB and the sweep holds none of it, so a budget of what it lists would hold the sweep to one blob without bounding anything it holds.
- **Answers as they come.** A slow blob would not hold up the window behind it, so a sweep could finish a little sooner. But the names the command line prints and the findings the service gives would change order from one sweep to the next.

## What remains

- At the third level, a blob whose records are sealed to a key the sweep does not hold has its structure verified, and its records are answered as needing a restore grant ([ADR-0042](0042-write-only-repositories.md) §7). Its digest is not read at that level, though the second level reads it. So a sweep of every record does not see a byte changed inside a sealed record. This is as it was, and is recorded here for a decision of its own.

  > **2026-12 ([ADR-0250](0250-the-every-record-level-reads-each-blob-once-and-checks-its-digest.md)).** The third level now reads each blob once and checks its digest, and checks a sealed record's framing against the footer, so it fails a blob with a byte changed inside a sealed record.

- A blob's records are read in turn, so a sweep of every record takes at least as long as reading the records of the blob that has most, one after another.

  > **2026-12 ([ADR-0250](0250-the-every-record-level-reads-each-blob-once-and-checks-its-digest.md)).** A blob's records now come in the one read of the whole blob, so the requests are gone. Each record is still decrypted after the one before it.

| Mutant | Tests red |
|---|---|
| the engine one blob at a time | 12 |
| the engine wider than eight | 6 |
| answers as they come | 9 |
| a refused read answered as a failed blob | 1 |
| direct mode's `verify` one blob at a time | 2 |
| direct mode's `check` one blob at a time | 2 |
| the service's `verify` one blob at a time | 1 |
| the service's `check` one blob at a time | 1 |

## Amendment 1 (2026-12) — a segment of a replica sweep checks eight blobs at a time

**Built:**
- `Repository/ReplicaSweep`: a segment of the deep sweep checks up to eight of its blobs at once, through the same window, and tallies each in key order.
- `Repository/VerifyEngine` builds the deriver that binds a blob to its key when the engine is made, so the eight share one.
- The tests: `Repository.Tests/ReplicaSweepAheadTests`, through a store that holds each blob's reads.
  - A segment holds eight blobs at once and no more, and says what a segment of one blob at a time says: the same blobs read, the same findings in key order, the same cursor. That holds with every third blob damaged, and with the answers of each run of eight coming back last first.
  - A blob that will not read stops the segment at it. The blobs before it stand, a damaged blob after it is not named, and no read is left running.
  - The byte budget ends a segment where one blob at a time ends it, in two cases. In one, a blob passed over as archived is still being checked when a later blob is weighed. In the other, the first blob is archived, so the next is read whatever its size.

  `Repository.Tests/ReplicaSweepTests` is unchanged and passes.

**Context.** The deep sweep ([ADR-0035](0035-destination-fitness.md) §4 and Amendment 1) re-reads a replica's blobs in segments, resuming from a cursor. A segment does three things for each blob:
- checks it at the digest level;
- binds it to its key;
- asks the set's archive for its length.

It did all three for one blob, then for the next. A segment holds the process's one transfer worker while it reads, so fan-out to every destination waits behind it. Over a replica a round trip away, a segment waited out about five round trips a blob.

**Decisions.**

1. **A segment checks up to eight blobs at once and tallies them in key order.** Each blob's whole judgement runs in the window: its digest and key, then the source's length and, where that differs, the source's copy. The segment reads the answers in the order it listed the blobs. So it reads the same blobs, names the same findings in the same order, and leaves the cursor where a segment of one at a time would.
2. **A blob that will not read stops the segment in its turn.** The segment answers with what was read before that blob ([ADR-0035](0035-destination-fitness.md) Amendment 1, decision 6). What the window read of the blobs after it is not said, and no read is left running.
3. **The byte budget is judged as one blob at a time judges it.** A blob is admitted when it is the first the segment reads, or when its length fits what the budget has left. A blob passed over as archived spends none of the budget ([ADR-0104](0104-a-replicas-readers-take-an-archived-object-as-archived.md)).
   - The window admits blobs before they answer, so it counts a blob still being checked as read.
   - Where it refuses a blob, it waits for every blob admitted before it and weighs the refused blob again with what they said. If the blob fits now, the segment goes on from it.

   So a segment ends at the blob where a segment of one at a time would end.
4. **One deriver binds keys for the whole engine.** Binding a blob to its key derives the key its envelope names. The engine built that deriver when it was first needed. Eight verifications at once could each build one, and only one of those would be disposed. It is now built with the engine.

**Consequences.**
- A segment of 21 blobs was swept three times, and the whole measurement run twice, with a 30 ms round trip at both the replica and the source. Each segment took 509 to 565 ms rather than 3 391 to 3 440 ms.
- A segment holds at once eight blobs' footers and eight 64 KiB buffers, rather than one of each. The byte budget bounds what a segment reads and is unchanged.
- A transfer limit and the CPU limit each pace the sweep's reads through one limiter ([ADR-0074](0074-background-byte-rate-limits.md), [ADR-0200](0200-the-background-cpu-limit.md)). So eight reads at once share the same rate.
- A blob that will not read costs at most the reads of the seven blobs after it, which a retry then reads again.

**Alternatives considered.**
- **Choosing a segment's blobs before reading any.** The budget would then count every archived blob. A replica whose blobs are archived would be passed over a few blobs a segment rather than a segment's worth at a time.
- **The sweep the command line and the service share.** It throws a read the store refuses. An archived blob would then end the segment rather than be passed over.

**What remains.**
- The repairs a segment's findings call for are made after the segment, one blob at a time.

| Mutant | Tests red |
|---|---|
| a segment one blob at a time | 3 |
| no second look at a refused blob | 3 |
| an archived blob keeps its bytes | 3 |
| the tally goes on past a stall | 4 |
| the first blob read weighed like the rest | 1 |
| the source never asked | 1 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A verify sweep checks up to eight of the blobs it lists at once, at any level, and answers each in listing order, for the command line's verify and check and the service's. Through a 30 ms round trip, 21 blobs took 321 to 330 ms rather than 2 046 to 2 083 ms at the first level, and 509 to 514 ms rather than 3 391 to 3 396 ms at the second. `Repository/VerifyEngine`; `Cli/OperationGateway`; `Agent/ServiceCommandHandler`; `Repository.Tests/VerifySweepAheadTests`; `Cli.Tests/DirectVerifySweepAheadTests`; `Hosts.Tests/ServiceVerifySweepAheadTests` |
| 2026-12 | Amended | Amendment 1: a segment of a replica sweep checks up to eight of its blobs at once and tallies them in key order. It stops at a blob that will not read in that blob's turn, and judges its byte budget as one blob at a time judges it. Through a 30 ms round trip, a segment of 21 blobs took 509 to 565 ms rather than 3 391 to 3 440 ms. `Repository/ReplicaSweep`; `Repository/VerifyEngine`; `Repository.Tests/ReplicaSweepAheadTests` |
