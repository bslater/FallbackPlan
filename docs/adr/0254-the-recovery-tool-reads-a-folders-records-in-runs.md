# ADR-0254 — The recovery tool reads a folder's records in runs

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:**
- keeps FR-RST-005: a damaged manifest fails the one file that needs it, and the restore says so.
- keeps NFR-REL-004: the damage is localised to the record, as it was.
- keeps NFR-PERF-001: the tool holds one run, of at most a mebibyte.

**Related:**
- [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md): a forensic walk reads a folder's file manifests in runs, and holds one.
- [ADR-0242 Amendment 1](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-1-2026-12--the-recovery-tool-opens-eight-blobs-and-reads-eight-snapshots-at-a-time): the tool opens eight blobs and reads eight snapshots at a time.
- [ADR-0253](0253-a-retention-mark-fetches-each-folders-records-before-reading-them.md) and [ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md): a retention mark and a catalogue projection fetch each folder's records before reading them.
- [ADR-0068](0068-the-catalogue-directed-restore-read.md): `BlobRun`, which a record read is served from when it covers the record.

**Built:**
- The walk: `Recovery/RecoverySession` reads a file's manifest in a run with the records the walk reads after it, and holds that run while it covers what the walk reads.
- The tests: `Repository.Tests/RecoveryManifestRunTests`.
  - A restore of four folders of twelve files reads the metadata blob 4 times, and so does one whose folders are written as chains of pages.
  - It restores what a restore reading each record alone restores, from more than one blob, and reads no blob past its end.
  - A damaged manifest is the one record noted, with the note it was.
  - A run the store will not serve leaves each record to be read alone.
  - No run is longer than its window, or than the one record it starts at.

---

## Context

The recovery tool is what a person runs on a clean machine, against a copy of an archive on a disk, offline media or a share ([architecture 08](../architecture/08-restore-and-recovery.md) §5). It restores a snapshot by walking its tree. For each page of a folder, it read each file's manifest with a ranged read of its own, one round trip apiece, before it read the file's content.

The rest of the system reads a folder's records together. A forensic walk reads a folder's manifests in runs ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)). A catalogue projection and a retention mark fetch them through their reader's prefetch ([ADR-0251](0251-a-catalogue-projection-fetches-each-folders-records-before-reading-them.md), [ADR-0253](0253-a-retention-mark-fetches-each-folders-records-before-reading-them.md)). The tool shares neither: it loads its blobs itself, from their footers, through a recovery credential ([ADR-0242 Amendment 1](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-1-2026-12--the-recovery-tool-opens-eight-blobs-and-reads-eight-snapshots-at-a-time)).

In a snapshot of four folders of twelve small files, a restore made 54 reads of the metadata blob. Through a 30 ms round trip it took 3 311 to 3 355 ms.

## Decision

1. **A file's manifest is read with what the walk reads after it.** When the walk needs a file's manifest and the run it holds does not cover it, it reads a run of the manifest's blob. The run covers the manifest and each of the records the walk reads next that lies in the same blob and keeps the run within the window, a mebibyte.
   - What the walk reads next is, in order: the later entries of the page the file is on, the page after it in the folder's chain, then what the walk reads once the folder is done. That last is the later entries of each folder above it, nearest first.
   - The run looks at the next 1 024 of those at most, so a walk whose records lie in many blobs costs a run's planning no more than that.
   - A run may reach back before the manifest as well as past it. A folder's manifests are not always written in the order the walk reads them.
   - A manifest with nothing beside it in the window is read alone, as before.
2. **One run is held.** The walk holds the run it read last. Any record it reads is read from that run when the run is of the record's blob and covers the record: a file's manifest, or a folder's page. Only a file's manifest starts a run. A page the run does not cover is read alone, and the run is kept. The run is let go when the restore ends.
3. **A record from a run is checked as one read alone.** The run changes where a record's bytes come from, not how they are checked (`BlobReader.ReadRecordAsync`). A damaged manifest among its neighbours is the one record noted, with the note it was. A run that will not read leaves each record to be read alone, which says what is wrong with it, if anything is.
4. **No setting.** The tool has no configuration to carry a window. `RecoverySession.ManifestRunBytes` is internal; a test sets it to nothing to read each record alone.

## Consequences

- The measurements:

  | Shape | Reads before → after | Through 30 ms before → after |
  |---|---|---|
  | one snapshot, four folders of twelve files, one metadata blob | 54 → 4 | 3 311–3 355 → 1 687–1 692 ms |
  | the same, each folder written as a chain of pages | 67 → 4 | 3 716–3 769 → 1 690–1 724 ms |
  | the same as the first, with only the folder's own entries planned | 54 → 10 | 3 319–3 331 → 1 895–1 916 ms |

  The times were measured three times each, for the restore alone, after the load and the listing.
- The four reads are the root's page, the page of the folder of folders, the first folder's page, and one run from the first folder's first manifest. Every later folder's page and manifests lie in that run.
- A run reads what lies between the records it covers, up to the window. In the first shape the restore read 12 721 bytes of the metadata blob where it read 12 044: the first folder's page, read before the run, is read again inside it. A record the walk will not read, such as one of another snapshot's, is read and dropped.
- The tool holds one run, of at most a mebibyte (NFR-PERF-001). For each folder on its way down, it holds the ids the folder's page names.
  > **2026-12 ([ADR-0255](0255-the-recovery-tool-reads-a-files-content-in-runs.md)).** Beside it, the tool now holds one run of a file's content, of at most 8 MiB.

## Alternatives considered

- **Plan only the folder's own entries, as a forensic walk does ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) §1).** Each folder's page is then read alone before its files, and its files in a run of their own: 10 reads, not 4.
- **Share the reader's prefetch, as a projection and a mark do.** The tool does not read through the repository's reader, which is in an assembly it does not reference. And the prefetch holds up to its budget across many blobs, where the walk reads each record once and in order.
- **Read a metadata blob whole.** A blob can be 128 MiB.

## What remains

- Each file's content is still read a segment at a time, and the files one after another. Most of the 1.7 s left in the first shape is the 48 files' content. The executor restores small files several at a time ([ADR-0230](0230-small-files-are-restored-several-at-a-time.md)); the tool does not.
  > **2026-12 ([ADR-0255](0255-the-recovery-tool-reads-a-files-content-in-runs.md)).** A file's content is now read in runs with the segments the walk reads next, learned from the run of records the walk holds. The files are still restored one after another.
- The pages above a folder's first file are read alone, one round trip apiece, until a file's manifest starts a run.
- A file's alternate streams and reference runs are read a record at a time.

| Mutant | Tests red |
|---|---|
| no run | 4 |
| the window not held | 3 |
| a run of another blob served | 1 |
| another blob's record planned into the run | 1 |
| a refused run not caught | 1 |
| the run reaching only forward | 1 |
| the run let go after each read | 3 |
| what follows the folder left out | 2 |
| the subfolder not handed what follows it | 2 |
| the page after it left out | 1 |
| the page's later entries left out | 4 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | The recovery tool reads a file's manifest in a run with what its walk reads next in the same blob, within a mebibyte, and holds that run while it covers what the walk reads. Four folders of 48 files read the metadata blob 4 times rather than 54, and through a 30 ms round trip restore in 1 687 to 1 692 ms rather than 3 311 to 3 355 ms. `Recovery/RecoverySession`; `Repository.Tests/RecoveryManifestRunTests` |
