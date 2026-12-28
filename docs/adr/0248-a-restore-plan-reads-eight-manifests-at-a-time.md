# ADR-0248 — A restore plan reads eight manifests at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-RST-003 (the plan names what is missing and what is held archived before any byte moves, as before and in the same order), keeps FR-RST-007 (a plan reads around what its own store does not hold, unchanged), NFR-PERF-001 (what the plan holds at once is bounded by stated numbers)
**Related:** [ADR-0068](0068-the-catalogue-directed-restore-read.md) (the run's read, which the plan comes before), [ADR-0231](0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) (the run's read ahead), [ADR-0075 Amendment 1](0075-a-restore-reads-around-damage.md#amendment-1-2026-12--a-plan-names-the-copies-that-serve-it) (the plan's view of the set's copies), [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) and [ADR-0242 Amendment 5](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object) (the numbers the plan's batches keep)

**Built:**
- The plan's reachability pass: `Restore/RestoreBlobSet`. It reads up to eight of its manifests at once, within the largest metadata object's bytes, and judges each in plan order.
- The tests: `Repository.Tests/PlanReadAheadTests`.
  - Through a store with a round trip, a plan of 64 files holds eight manifest reads at once and no more. It names the same files missing and archived, the same blobs and the same read bytes as a plan reading one manifest at a time.
  - A budget three of its largest manifests fill holds three reads at once. A budget smaller than any manifest reads each alone, and still reads every one.
  - With every file's content gone, and each batch's reads answering last first, the files are named missing in plan order.
  - A plan whose manifests sit in more metadata blobs than it keeps open still reads the file whose blob its batch pushed out while reading it.
  - A manifest read the store refuses fails the plan, and only once every other read of its batch has answered.

---

## Context

Before a restore moves a byte, its plan names what cannot be restored (FR-RST-003). Its reachability pass reads every manifest the plan names and probes every blob they reference. A file's manifest names its segments, and a folder's tree its own metadata.

Each manifest is one ranged read of its metadata blob, through a reader the plan opens once a blob and keeps among up to 32. The pass read one manifest, judged it, and read the next. So a plan of a whole snapshot through an object store waited out one round trip for every file and folder in it, before a person saw what the restore would do. The run that follows reads the same manifests coalesced, a batch ahead of itself ([ADR-0068](0068-the-catalogue-directed-restore-read.md), [ADR-0231](0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md)).

Through a 30 ms round trip, a plan of 64 files and their folder took 2 401 to 2 410 ms, measured three times. That is 65 manifests in one metadata blob, beside one data blob.

## Decision

1. **Up to eight manifests at a time, within the largest metadata object's bytes.** These are the read ahead's numbers (`ListingReadAhead.DefaultInFlight` and `ListingReadAhead.DefaultBytesInFlight`). Each manifest is counted at the length of the record read from the store, which the catalogue gives before anything is read. A manifest is written uncompressed, so that is what its read holds. One larger than the budget is read alone.
2. **A batch is found before any of it is read.** In plan order, one item after another as before, each item has its location resolved, its blob's holding asked, and its metadata blob opened or taken from those open. Only then are the batch's manifests read, all at once. Finding a blob through the plan's view of the set's copies writes down which copy holds it, and every read consults that, so nothing is found while a read is out.
3. **Judged in plan order.** Once every read of the batch has answered, each item is judged in plan order exactly as before: its segments and streams probed, its facts taken, and it named missing or archived. So a plan names what it named before, in the order it named it.
4. **A reader pushed out while its batch reads is closed only afterwards.** Opening the batch's next blob may push out of the 32 one the batch is about to read from. Read through a closed reader, a manifest does not decrypt, and its file would drop out of the plan without being named missing. A reader pushed out while a batch is found and read is closed once the batch's reads are done.
5. **A failed read fails the plan once its batch has answered.** A manifest read the store refuses fails the plan, as it did. It is thrown only once every other read of the batch has answered, so the plan has nothing out once it returns.

## Consequences

- The same plan through the same round trip took 611 to 625 ms, measured three times, with eight reads held at once.
- The requests are unchanged: one ranged read a manifest, one probe or two for each blob, and one open for each metadata blob. A store sees up to eight manifest reads at once. Through a peer they wait their turn in its client, which sends one request at a time.
- What a plan says is unchanged: the files it names missing and archived and their order, the facts it takes, the blobs it names and the bytes it counts as read.
- What the plan holds at once is up to eight manifests within 16 MiB, beside the 32 readers it keeps open and up to eight it has pushed out while a batch reads.

## Alternatives considered

- **A window that slides, as the read ahead elsewhere does.** It would read one item's manifest while finding another's blob. Finding a blob writes down which copy holds it (decision 2) while reads consult that, and the view is not built to be written beside its reads.
- **Coalesced reads, as the run makes.** One read a blob for every manifest of a batch in it would send fewer requests ([NFR-PERF-009](../requirements/non-functional.md) holds the run to them, not the plan). It would mean reading through the run's location source and reader, a larger change than this, which removes the round trips.

## What remains

- The probe for a data blob asks for it under its metadata key first, then its data key, so each data blob costs two round trips. The plan asks for each new blob in turn.
- A plan's manifests are read one ranged read each, not coalesced as the run reads them.

| Mutant | Tests red |
|---|---|
| one manifest at a time | 3 |
| no byte budget | 1 |
| judged in the order the reads answered | 1 |
| a pushed-out reader closed at once | 1 |
| a failure thrown before its batch has answered | 1 |
| pushed-out readers kept open until the plan ends | 0 |

The survivor changes nothing a plan says. What it costs is a reader kept open for every metadata blob a plan pushed out, memory no test observes.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A restore plan's reachability pass reads up to eight of its manifests at once, within the largest metadata object's bytes, each batch found in plan order before it is read and judged in plan order once it is. Through a 30 ms round trip, 65 manifests took 611 to 625 ms rather than 2 401 to 2 410 ms. `Restore/RestoreBlobSet`; `Repository.Tests/PlanReadAheadTests` |
