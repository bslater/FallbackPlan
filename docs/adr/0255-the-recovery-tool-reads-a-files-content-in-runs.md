# ADR-0255 — The recovery tool reads a file's content in runs

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:**
- keeps FR-RST-005: a damaged segment fails the one file that needs it, and the restore says so.
- keeps NFR-REL-004: the damage is localised to the record, as it was.
- keeps NFR-PERF-001: the tool holds one run of content, of at most 8 MiB, beside its one run of records, of at most a mebibyte.

**Related:**
- [ADR-0254](0254-the-recovery-tool-reads-a-folders-records-in-runs.md): the tool reads a folder's records in runs. Its What remains named the content, and the run of records it holds is what this plan learns from.
- [ADR-0068](0068-the-catalogue-directed-restore-read.md): the executor reads a file's records in coalesced runs, within the window and bridge `PrefetchPolicy` names, toward NFR-PERF-009's budget of reads.
- [ADR-0230](0230-small-files-are-restored-several-at-a-time.md): the executor restores small files several at a time; the tool does not.

**Built:**
- The walk: `Recovery/RecoverySession` reads a segment in a run with the segments its walk reads after it in the same blob, learned from the records it holds, and holds that run while it covers what the walk reads.
- The tests: `Repository.Tests/RecoveryContentRunTests`.
  - A restore of four folders of twelve files reads the data blob once, and so does one whose folders are written as chains of pages.
  - A file of sixteen segments over four blobs is read in one run of each.
  - A file whose second segment lies before its first is read in one run.
  - It restores what a restore reading each segment alone restores, from more than one blob. It reads no blob past its end, no more bytes than reading alone, and the same records of the metadata blobs.
  - A damaged segment is the one file noted, with the note it was.
  - A run the store will not serve leaves each segment to be read alone.
  - No run is longer than its window, or than the one segment it starts at, and none bridges a gap wider than its bridge.

---

## Context

Since [ADR-0254](0254-the-recovery-tool-reads-a-folders-records-in-runs.md) the recovery tool reads a folder's pages and manifests in runs. It still read each file's content a segment at a time, with a ranged read of its own, one round trip apiece. In a snapshot of four folders of twelve small files, most of the 1.7 s a restore took through a 30 ms round trip was the 48 files' content. A file of many segments cost a round trip a segment.

The executor reads a file's records in runs: the catalogue-directed read coalesces them within an 8 MiB window, across gaps of no more than a mebibyte ([ADR-0068](0068-the-catalogue-directed-restore-read.md)). The tool shares none of that. It does not reference the assembly it is in, and it has no plan of its restore: it learns what it reads next only as it walks.

## Decision

1. **A segment is read with the segments the walk reads after it.** When the walk needs a segment and the run of content it holds does not cover it, it reads a run of the segment's blob. The run covers the segment and the segments the walk reads next, taken in the order it reads them. Each joins while it lies in the same blob, no further than a mebibyte from the run, and keeps the run within 8 MiB: the window and bridge the executor's coalesced read uses. The first that does not join ends the plan.
   - What the walk reads next is the rest of the file, then the files the walk reaches after it: the rest of the folder, with the folders in it and the pages after it, then the later entries of each folder above.
   - A file read a reference run at a time is planned a stretch at a time. What follows its stretch is more of the file, which the walk learns only by reading the file's next run.
   - A run may reach back before the segment as well as past it.
   - A segment with nothing beside it is read alone, as before.
2. **What the walk reads next is learned only from what the tool holds.** The plan reads the pages and manifests ahead from the run of records the walk holds ([ADR-0254](0254-the-recovery-tool-reads-a-folders-records-in-runs.md) §2), and reads nothing of the store for itself. It ends at the first page or manifest that run does not hold whole, or that will not read, and at a file read a reference run at a time.
   - Every segment the walk reads next is offered, and more. A file the walk will refuse, or a later name of a hard-link group, is offered as any file is, and where the run covers it, it is read and dropped.
   - The plan ends at the first thing it cannot learn, rather than passing over it. So no segment the walk reads lies between two the run was planned for, and the walk reads all it was planned for before it lets the run go.
3. **One run of content is held, beside the run of records.** The walk holds the run of content it read last. A segment is read from it when the run is of the segment's blob and covers the segment. The run is let go when the restore ends.
4. **A segment from a run is checked as one read alone.** The run changes where a segment's bytes come from, not how they are checked (`BlobReader.ReadRecordAsync`). A damaged segment among its neighbours is the one file noted, with the note it was. A run that will not read leaves each segment to be read alone, which says what is wrong with it, if anything is.
5. **No setting.** `RecoverySession.ContentRunBytes` and `RecoverySession.ContentRunBridgeBytes` are internal. A test sets the window to nothing to read each segment alone.

## Consequences

- The measurements:

  | Shape | Data reads before → after | Through 30 ms before → after |
  |---|---|---|
  | one snapshot, four folders of twelve 1 KiB files, one data blob | 48 → 1 | 1 676–1 751 → 167–171 ms |
  | the same, each folder written as a chain of pages | 48 → 1 | 1 687–1 703 → 166–168 ms |
  | the first, with a file of sixteen 64 KiB segments after the folders, four data blobs in all | 64 → 4 | 2 193–2 209 → 258–304 ms |
  | the first, with only the rest of the file's folder planned | 48 → 4 | 1 677–1 753 → 257–259 ms |

  The times were measured three times each, for the restore alone, after the load and the listing.
- The one read of the first shape is planned at the first folder's first file. Every later folder's page and manifests lie in the run of records the walk holds by then, so the plan learns every later file's content from it.
- A run reads what lies between the segments it covers, up to the bridge. A segment the walk will not read, such as one of another snapshot's, is read and dropped.
- The tool holds one run of content, of at most 8 MiB, and one run of records, of at most a mebibyte (NFR-PERF-001). For each folder a plan descends into, it holds that folder's page while it plans, as the walk does when it reaches it.
- A page or manifest read ahead for a plan is decoded again when the walk reaches it. A plan starts where the walk needs a segment no run covers, after whatever ended the plan before it, so no record is read ahead for more than one plan.

## Alternatives considered

- **Plan only the rest of the file's folder, as a forensic walk plans a folder's manifests ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) §1).** Each folder's content is then a run of its own: in the first shape, 4 reads rather than 1, and 257 to 259 ms through 30 ms rather than 167 to 171 ms.
- **Read for the plan what the tool does not hold.** A plan would pay a round trip to save one, for a record the walk reads again when it reaches it.
- **Pass over what the plan cannot learn, rather than end there.** The walk then reads that file's content from elsewhere, lets the run go, and reads again what the run held for the files after it.
- **Bound the run's span alone, as the run of records is bounded.** A run could then fetch 8 MiB for two small segments at either end of it.
- **Restore small files several at a time, as the executor does ([ADR-0230](0230-small-files-are-restored-several-at-a-time.md)).** That changes the order the tool lands files in, the order of its notes and what it holds. Runs save the round trips without it.

## What remains

- A folder whose manifests lie before the run of records the walk holds when it reaches the folder is not planned into. Where the last of four folders is renamed so it is walked first, its page is new, and the run of records starts at its first manifest, after the other folders' manifests. The restore reads the data blob twice, not once. Reading the pages above a folder's first file in a run would carry the plan further ([ADR-0254](0254-the-recovery-tool-reads-a-folders-records-in-runs.md) What remains).
- A file read a reference run at a time is planned a stretch at a time, and what follows it is read in a run of its own. No test reaches it: a file needs a reference run only past 262 144 pieces, about 256 GiB.
- Each segment is still decrypted after the one before it, and the files are restored one after another.
- A file's alternate streams are read a record at a time.

| Mutant | Tests red |
|---|---|
| no run | 8 |
| the window not held | 8 |
| the bridge not held | 1 |
| a run of another blob served | 5 |
| another blob's segment planned into the run | 1 |
| a refused run not caught | 2 |
| the run reaching only forward | 1 |
| the run let go after each read | 7 |
| the rest of the stretch left out | 2 |
| what follows the file left out | 7 |
| the folders above left out | 3 |
| a folder's files not offered | 3 |
| the page after it not followed | 1 |
| a file it cannot learn about passed over | 1 |
| a record the walk does not hold read for the plan | 2 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | The recovery tool reads a segment in a run with the segments its walk reads next in the same blob, within 8 MiB and across gaps of no more than a mebibyte, learned from the run of records it holds. It holds that run while it covers what the walk reads. Four folders of 48 files read the data blob once rather than 48 times, and through a 30 ms round trip restore in 167 to 171 ms rather than 1 676 to 1 751 ms. `Recovery/RecoverySession`; `Repository.Tests/RecoveryContentRunTests` |
