# ADR-0241 — A read of the journal fetches eight records at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps NFR-PERF-001 (what a read holds while it fetches is bounded by how many it fetches at once); keeps FR-GC-003 (a collector learns the same records, in the same order, and counts the same ones unparseable)
**Related:** [Q36](../open-questions.md#q36--what-lets-a-retired-journal-record-go) (what lets a retired record go, which this does not answer), [architecture 07 §3.8](../architecture/07-retention-and-gc.md#38-the-journal) (what reads the journal), [specification 08 §8](../../specifications/repository-format/08-journal.md#8-collector-obligations) (what a collector must read), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild) (the footer scan, whose width this takes)

**Built:**
- The read: `Repository.Index/Journal/JournalStore`, whose `JournalReader` lists `journal/` and fetches up to `RecordsInFlight` records at once, eight unless told otherwise. It opens and verifies each in the order the store listed them.
- The tests: `Repository.Tests/Index/JournalReadAheadTests`:
  - Through a store with a round trip, a read holds eight fetches at once, and a read one wide holds one.
  - A record whose fetch comes back after the seven listed behind it is still read in its place.
  - A read eight wide returns what a read one wide returns: the same records, the same count of unparseable ones and the same findings. The journal read holds a record that is not one and a record that fails authentication.

> **Amendment 1 (2026-12):** the window is no longer the journal reader's own. `Storage.Abstractions/ListingReadAhead` holds it, and the snapshot survey and its read of deletion requests fetch through it too ([Amendment 1](#amendment-1-2026-12--the-survey-fetches-eight-at-a-time-through-the-same-window)).

---

## Context

Every retention pass, a person's deletion of a snapshot, a check and a catalogue rebuild read every journal record, and nothing collects one ([architecture 07 §3.8](../architecture/07-retention-and-gc.md#38-the-journal)). Until now the read fetched them one after another: it listed `journal/`, then fetched each key, then opened and verified the record.

On a local path a fetch costs little: 2 002 records read in 280 to 350 ms. Through an object store each fetch is a round trip, and the read waited for each in turn. Through a store with a 30 ms round trip, 400 records took 13.0 s. A set backed up every hour writes 17 520 records a year, which at that rate is about nine and a half minutes of every pass.

[Q36](../open-questions.md#q36--what-lets-a-retired-journal-record-go) asks what would let a retired record go, and each answer it offers is a format change. Whichever is chosen, a read of what is left still fetches one object per record, and a journal written before the change is read as now.

## Decision

A read of the journal fetches up to eight records at once (`RecordsInFlight`). It starts a record's fetch as it lists the key. Once eight are in flight, it waits for the first one listed before starting another.

Each record is opened, verified and counted in the order the store listed it, whatever order the fetches come back in. So what a collector learns is exactly what a read one at a time learns. A fetch the store answers *not found* is counted unparseable, as before.

Eight is the footer scan's width, `FootersInFlight` ([architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)). A fetch holds one record's bytes, a few hundred of them, so what eight in flight hold is small beside the records the read returns.

A read that is cancelled, or whose fetch fails, starts no more fetches. It cancels those in flight and waits for them before it returns, so none outlives it.

## Consequences

- Through a 30 ms round trip, 400 records read in 1.66 s where they took 13.0 s; each was measured twice, alike. The year of hourly backups above costs about 73 s a pass rather than nine and a half minutes.
- Every reader gains, because each takes the reader as it is: the retention pass, a deletion, a check, and the catalogue rebuild's sequence accounting.
- A store sees eight requests at once where it saw one, which is well inside any provider's request rate.
- Nothing changes on a local path, where a fetch is a file read.
- Opening and verifying stay one at a time, in listing order. They cost about 0.15 ms a record, and the object-identifier deriver they use is not safe to share across threads.

> **Corrected 2026-12 ([ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md)):** the deriver is safe to share. It hashes with the static HMAC over a key it only reads, and the forensic scan already shares one across the footers it opens at once. Opening and verifying stay one at a time all the same, since what a collector counts and in what order is what a read one at a time gives, and they are a small part of the read.

## Alternatives considered

- **Open and verify inside each fetch.** It would spread the reader's own work, which is a small part of the read, and would need a deriver for each fetch.
- **A wider read.** It is a setting away. Eight follows the footer scan, whose width was measured against the forensic target. A journal read waits on records far smaller than footers, so a store's round trip is all it waits on, and eight already removes seven eighths of that wait.
- **Wait for Q36.** Either option it offers reads fewer objects, but changes the format, and a journal written before the change would still be read as now.

## What remains

- [Q36](../open-questions.md#q36--what-lets-a-retired-journal-record-go): what lets a retired record go.
- After a key rotation, each record is tried at every generation above its own before its own ([specification 08 §2](../../specifications/repository-format/08-journal.md#2-record-framing)). Three generations on, a local read of 2 002 records took 916 ms rather than 280 to 350. A record's framing states the generation it was sealed at, which a reader could try first.

  > **2026-12, later.** Each record is tried first at the generation its framing was sealed at since [ADR-0246](0246-a-journal-read-verifies-each-record-at-the-generation-it-was-sealed-at-first.md). Three generations on, the read costs what one at generation 0 does.

## Amendment 1 (2026-12) — the survey fetches eight at a time, through the same window

The journal is not the only thing every pass lists and reads whole. Every retention pass and every deletion first surveys the set's snapshots (`Retention/StagingMark`). It reads each person's request to delete a snapshot, under `tombstones/` (`Retention/SnapshotDeletion`), and then every snapshot record under `snapshots/`. Both read one object after another. A set keeps a snapshot record for each snapshot it holds, so at 30 ms a round trip a set holding 1 000 snapshots waited 30 s a pass on the survey alone.

**The decision.**
- The window this record built for the journal is now `Storage.Abstractions/ListingReadAhead`, for whatever lists a prefix and reads every object whole.
- It behaves as the journal reader's did:
  - Fetches start as their keys are listed, up to eight at once by default.
  - Each object comes back in the order the store listed it.
  - An object the store no longer holds comes back with no content.
  - A reader that stops early, or a fetch that fails, cancels the fetches still in flight and waits for them.
- `JournalReader` reads through it at `RecordsInFlight`, eight unless told otherwise. So do the survey's snapshot records and its read of requests, at eight.
- The survey still decodes, verifies and records each object in listing order. It finds the same snapshots, the same requests and the same undecodable records, named in the same order.

**What it costs.** One set of 12 snapshots and 10 requests was surveyed through a store with a 30 ms round trip, twice each way. The survey took 192 to 196 ms where it took 766 to 769 ms. Of that, the request read took 95 to 96 ms where it took 351 ms. On a local path both are under 10 ms either way. A survey holds at most eight records' bytes at once beyond what it returns, a few hundred bytes to a few kilobytes each.

**Built:**
- The window: `Storage.Abstractions/ListingReadAhead`, with the journal reader's own window removed from `Repository.Index/Journal/JournalStore`.
- The readers: `Retention/StagingMark` (snapshot records) and `Retention/SnapshotDeletion` (requests). Both decode through `Retention/StagingSweep`, whose tombstone decoding is now separate from its fetch.
- The tests:
  - `Storage.ContractTests/ListingReadAheadTests`: objects come back in listing order though a later fetch returns first. As many fetches are held as the reader is given, eight by default. An object gone before its fetch comes back with no content. A reader that stops early cancels the fetches it did not take and leaves none running, as does a fetch that fails. A width below one is refused.
  - `Retention.Tests/SurveyReadAheadTests`: a survey holds eight request reads and eight snapshot-record reads at once through stores with a round trip, each counted apart. A record that will not open, and one that fails authentication, are named in listing order, and the rest are surveyed as before.
  - Nine mutants each turn at least one of these tests red, or the journal's own: one at a time, uncapped, the tail returned in reverse, no cancel, no wait, an unchecked width, a default of seven, and each survey read one wide.

**What remains.**
- The sweep's own read of every tombstone, on a pass that deletes, still reads one at a time. Its grant check reads only until the first tombstone that opens, so reading ahead there would fetch objects it never uses.
- The catalogue rebuild's projector still reads snapshot records one at a time. It reads each snapshot's trees after its record, and those reads, not the records, are most of its wait.
- Placement hint parts and identity packs are read once each and kept in the catalogue (ADR-0240 Amendment 2, ADR-0090 Amendment 1), so a pass reads only those written since the last.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A read of the journal fetches up to eight records at once and opens each in listing order; through a 30 ms round trip, 400 records read in 1.66 s rather than 13.0 s |
| 2026-12 | Amendment 1 | The window is `Storage.Abstractions/ListingReadAhead`, shared with the snapshot survey and its read of deletion requests, eight at a time in listing order; through a 30 ms round trip, a survey of 12 snapshots and 10 requests took 192 to 196 ms rather than 766 to 769 ms |
| 2026-12 | Noted | The Consequences note that the object-identifier deriver is not safe to share across threads was wrong, and is corrected where it stands ([ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md)); what was decided is unchanged |
| 2026-12 | Scoped note | What remains: each record's signature is tried first at the generation its framing was sealed at since [ADR-0246](0246-a-journal-read-verifies-each-record-at-the-generation-it-was-sealed-at-first.md) |
