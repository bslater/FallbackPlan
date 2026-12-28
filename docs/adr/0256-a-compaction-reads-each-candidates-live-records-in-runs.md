# ADR-0256 — A compaction reads each candidate's live records in runs

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:**
- keeps FR-GC-011: the rewrite carries each live record's sealed bytes verbatim, and nothing else.
- keeps FR-WOR-003: the compactor holds no key that could open a record.
- keeps NFR-PERF-001: the compactor holds one run of a candidate at a time, of at most 8 MiB or the one record it starts at.

**Related:**
- [ADR-0067](0067-the-keyless-compactor.md): the keyless compactor. `BlobReader.ReadSealedRecordAsync` was written for it, and its header and table cross-check is what keeps a compactor from relocating corruption.
- [ADR-0248 Amendment 3](0248-a-restore-plan-reads-eight-manifests-at-a-time.md#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs): a restore plan reads each blob's manifests in runs, within the window and bridge `PrefetchPolicy` names.
- [ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md): a set that writes through object stores reads them outside a run, each read a request.

**Built:**
- The rewrite: `Repository/BlobCompactor` reads a live record its run does not cover in a run with the live records named after it in the same candidate, and holds that run while it covers the records it carries.
- The read: `Repository.Packing/BlobReader` reads a record's sealed bytes from a run it is given, with the checks a read of it alone makes.
- The tests: `Repository.Tests/CompactionRunTests`.
  - A candidate's six live records of twelve are read in one run, and each of two candidates in a run of its own.
  - It produces what a compaction reading each record alone produces, record for record and byte for byte, and reads no blob past its end.
  - Live records named out of their order are read in one run and carried in the order named.
  - A damaged record among its neighbours is refused as it is alone, with the same message.
  - A run the store will not serve leaves each record to be read alone.
  - No run is longer than its window or than the one record it starts at, none bridges a gap wider than its bridge, and a run ends at the first record that does not join, so no record is read twice.

---

## Context

A compaction rewrites a blob that holds a live minority by copying its live records' sealed bytes into a fresh one ([ADR-0067](0067-the-keyless-compactor.md)). It read each live record with a ranged read of its own, one round trip apiece, in the order the plan named them. A candidate is a blob of up to 64 MiB by default, with dozens of segments or thousands of small files in it, and at least half of it dead. A pass takes up to 256 MiB of candidates.

The compaction reads through the set's ship sink. For a set that writes through object stores it reads them, each read a request ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md)). Through a 30 ms round trip, a candidate of 128 records of 16 KiB, every other one live, took 2.2 s to compact, nearly all of it in 64 round trips.

The restore paths already read a blob's records in runs. The catalogue-directed read and a restore plan's manifests coalesce records within an 8 MiB window, across gaps of no more than a mebibyte (`PrefetchPolicy`; [ADR-0248 Amendment 3](0248-a-restore-plan-reads-eight-manifests-at-a-time.md#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs)). The compactor knows every record it will read before it reads the first, and in which blob: the plan names them.

## Decision

1. **A live record is read with the live records named after it.** When the compactor needs a live record and the run it holds does not cover it, it reads a run of the candidate. The run covers the record and the live records named after it, taken in the order named. Each joins while it lies no further than a mebibyte from the run and keeps the run within 8 MiB: the window and bridge `PrefetchPolicy.Default` names. The first that does not join ends the plan.
   - The plan names a candidate's live records in the order they lie, so a run usually reaches forward. It may reach back before the record as well.
   - A record with nothing beside it is read alone, as before.
2. **One run is held, and only for its candidate.** The compactor holds the run it read last while it reads the candidate's records, and lets it go when it moves to the next candidate. A record is read from it when the run covers it.
3. **A record from a run is checked as one read alone.** `BlobReader.ReadSealedRecordAsync` now takes the run, as `BlobReader.CheckFramingAsync` does. The run changes where a record's bytes come from, not how they are checked: the header and table cross-check is the one [ADR-0067](0067-the-keyless-compactor.md) §1 relies on. A damaged record among its neighbours is refused rather than relocated, with the message it had. A run the store will not serve, or that comes back short, leaves each record to be read alone, which says what is wrong with it, if anything is.
4. **The order of the rewrite is unchanged.** The records are carried in the order the plan names them, into the same destination blobs, with the same ordinals. A compaction in runs produces what a compaction reading each record alone produces, byte for byte.
5. **No setting.** `BlobCompactor.RunPolicy` is internal. A test sets the window to nothing to read each record alone.

## Consequences

- The measurements, for the compaction alone, three times each, through a 30 ms round trip:

  | Shape | Reads before → after | Time before → after | Bytes read before → after |
  |---|---|---|---|
  | one candidate of 128 records of 16 KiB, every other one live | 67 → 4 | 2 215–2 270 → 166–176 ms | 1.07 → 2.11 MB |
  | four such candidates | 268 → 16 | 8 837–8 882 → 664–674 ms | 4.27 → 8.44 MB |
  | one candidate of 64 records of 256 KiB, every other one live | 35 → 5 | 1 160–1 176 → 222–235 ms | 8.40 → 16.27 MB |
  | one candidate of 128 records of 16 KiB, one in four live | 35 → 4 | 1 157–1 174 → 164–169 ms | 0.54 → 2.08 MB |

  Three reads open each candidate, before and after: its footer's locator, its footer and its envelope. The 16 MiB candidate is read in two runs.
- A run reads the dead records between the live ones, up to the bridge. A pass reads more bytes, up to every byte of each candidate. Its budget counted every byte of each candidate already, live and dead (`Retention/CompactionPolicy`), so a pass still reads no more than its budget. An object store that charges for bytes read charges for those dead bytes. One that charges a request charges for a run where it charged for a record.
- The compactor holds one run of at most 8 MiB, or the one record it starts at where that is longer, beside the record it is carrying (NFR-PERF-001). It had held one record.
- A run is planned only from the records the plan names. A record named for another candidate, or a dead record, is never planned for, though a run may read across dead records.

## Alternatives considered

- **Read each candidate whole.** The budget already counts every byte of it. But a candidate can be larger than any run, and the compactor would hold it all. The window bounds what is held.
- **Bridge no gap, so a run reads only live bytes.** Only live records that touch would join. In the shapes above, where live and dead records alternate, nothing joins, and every record costs a round trip again.
- **Read eight records at a time, as a read-back proves eight blobs at a time ([ADR-0245](0245-a-read-back-proves-eight-blobs-at-a-time.md)).** It reads only live bytes. But it keeps a request a record, and holds eight reads where a run holds one.
- **Plan past a record that does not join, rather than end there.** The run would cover records on both sides of one it does not, and reading that one would let the run go. The records after it would be read again.

## What remains

- A candidate is still opened with three reads of its own, and the candidates are compacted one after another. In the four-candidate shape, 12 of the 16 reads open a candidate.

  > **2026-12 ([ADR-0242 Amendment 9](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-9-2026-12--a-compaction-opens-eight-candidates-at-a-time)).** A compaction now opens up to eight candidates at once, while it carries the first of them. Each is still opened with three reads of its own, and carried in its turn.
- The records are still carried one after another into the destination blob, which writes to a local spool.

| Mutant | Tests red |
|---|---|
| no run | 7 |
| the window not held | 3 |
| the bridge not held | 1 |
| the run reaching only forward | 1 |
| a refused run not caught | 1 |
| a run read again for each record | 6 |
| a run held from one candidate to the next | 5 |
| planning past a record that does not join | 1 |
| the run not served | 6 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A compaction reads a live record in a run with the live records named after it in the same candidate, within 8 MiB and across gaps of no more than a mebibyte, and holds that run while it covers what it carries. Each record is checked as one read alone. A candidate of 64 live records of 128 is read in one run rather than 64 reads, and through a 30 ms round trip compacts in 166 to 176 ms rather than 2 215 to 2 270 ms. `Repository/BlobCompactor`, `Repository.Packing/BlobReader`; `Repository.Tests/CompactionRunTests` |
| 2026-12 | Accepted (related) | [ADR-0242 Amendment 9](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-9-2026-12--a-compaction-opens-eight-candidates-at-a-time): a compaction opens up to eight candidates at once and carries each in the order named. What remains carries a scoped note |
