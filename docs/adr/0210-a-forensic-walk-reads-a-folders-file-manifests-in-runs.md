# ADR-0210 — A forensic walk reads a folder's file manifests in runs

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (a version cost the walk a ranged read of its own, the largest of its costs); FR-MAN-009 (a rebuild records what it recorded, and a damaged manifest is the finding it was); NFR-PERF-001 (the walk holds one run, of at most a mebibyte)
**Related:** [ADR-0068](0068-the-catalogue-directed-restore-read.md) (a restore reads a file's records together the same way, through `BlobRun`), [ADR-0207 Amendment 4](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md#amendment-4-2026-12--a-walk-holds-one-piece-of-a-folders-chain-at-a-time) (what else the walk holds), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (a walk cut short resumes), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The reader: `Repository.Packing/BlobReader` reads a record named by a footer's entry from a run its caller holds, and says how long a record is.
- The walk: `Repository.Catalogue/Forensic/ForensicRebuilder` reads the manifests of a folder's next files with the one it needs, and holds that run while it covers what it reads.
- The tests: `Repository.Tests/ForensicManifestRunTests` — a folder's manifests are read in a few reads and each once, no run is larger than its window, a damaged manifest among its neighbours is a finding against it alone, a run the store will not serve leaves each to be read alone, a second snapshot's manifests are read from their own blob once the walk has moved to it, and a walk confined to a path reads no manifest beside its own

---

## Context

A forensic walk records each file version a snapshot holds, and to do that it reads the version's manifest. It read each with a ranged read of its own, one after another. Phase-0 §6 puts the walk at three quarters of a pass, 242 to 254 µs a version, and scale M has ten million versions.

Timing the walk's calls in `rebuild-rate 4000 10 changing`, where it cost 175 µs a version, the record read was 77 µs of it: about 10 µs to find the blob the scan found the record in, and the rest the read itself and its checks. The catalogue's rows for the version were 68 µs. On a local disk each read opens the blob's file, seeks, and fills a 64 KiB buffer to take a few hundred bytes. Through an object store each read is a request. The pass made 40 740 ranged reads, half a read for every record it indexed.

The manifests of a folder's files lie together. A capture writes them as it archives the folder, and the walk reads a folder's files in the order the capture wrote them. A restore already reads a file's records together for the same reason ([ADR-0068](0068-the-catalogue-directed-restore-read.md)), through a `BlobRun` that a record read is served from when it covers the record.

## Decision

### 1. A manifest is read with those of the files after it

When the walk reads a file's manifest and the run it holds does not cover it, it reads a run. The run starts at the manifest and reaches to the end of the furthest of the folder's next files' manifests that lie in the same blob and end within the window. The window is a mebibyte.

- The next files are those of the piece of the folder being walked (ADR-0207 Amendment 4), in the order the walk reads them. The run looks at the next 4 096 at most, so a piece whose files lie in other blobs costs a run's planning no more than that.
- A walk confined to a path reads only the files at or beneath it, and a run reaches only those.
- A manifest larger than the window is read alone, as before.

> **2026-12, changed by [ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md).** The walk reads a piece's file manifests in order of blob and offset, so a run reaches the furthest of the piece's manifests after it in the same blob that ends within the window, and no lookahead bounds its planning. A folder costs a run for each blob its manifests lie in, within each mebibyte.

### 2. One run is held

The walk holds the run it read last, while it reads from the blob that holds it. The run is released before the next is read, and when the walk moves to another blob. Any record the walk reads from that blob is read from the run when the run covers it: a subfolder's file manifests, a tree manifest, a large file's reference runs. Only a file's manifest starts a run. A record the run does not cover is read alone.

A subfolder's manifests lie between its folder's when the capture wrote the subfolder there, and the walk descends into it there. A run that reaches over them serves the subfolder's reads too. So the run has no bound on the gap it reaches over, other than the window.

### 3. A record from a run is checked as one read alone

The run changes where a record's bytes come from, not how they are checked. The record's header is checked against the footer's entry, its tag is authenticated, and its plaintext is hashed again, as for a record read alone (`BlobReader.ReadRecordAsync`). A damaged manifest among its neighbours is the finding it was, against it alone. A run that will not read leaves each record to be read alone, which says what is wrong with it, if anything is.

## Consequences

- `rebuild-rate 4000 10 changing` makes 1 370 ranged reads where it made 40 740. Its walk costs 93 to 96 µs a version where it cost 170 to 181, and the pass runs at 12 161 to 12 807 records/s where it ran at 8 298 to 8 658 ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- Through an object store a folder's manifests are a request or a few, not one a file.
- The walk holds a run of at most a mebibyte, besides a piece for each folder on its way down.
- A run reads what lies between the manifests it reaches, up to the window. That is mostly what the walk reads next, but not always: a record the walk does not read, such as one in a tree it has already walked, is read and dropped.
- A folder whose files' manifests lie in several blobs still moves between blobs as it reads them, and opens a blob's footer again each time it returns to one. A folder whose files mostly did not change since an earlier snapshot is like that. This is not changed here.

  > **2026-12, changed by [ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md).** The walk reads each record from where its scan found it, framing its blob from the envelope the scan kept, and opens no footer. It reads a piece's manifests a blob at a time.

  > **2026-12, measured.** `rebuild-rate 4000 10 percent=1` publishes ten snapshots incrementally, a hundredth of the files rewritten before each. Its walk opened a footer 2 486 times over 10 metadata blobs, and read 20 864 manifests for 4 360 versions, re-reading each unchanged file in a folder that changed. It cost 1 358 to 1 449 µs a version, where the every-file-changed shape cost about 50. At 40 000 files it cost 8 272 µs a version ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- `Repository.Tests/ForensicResumeTests` cuts a walk at one of its reads and garbles a record at the read of it, so it reads each record alone, with the window at nothing (`ForensicRebuilder.ManifestRunBytes`). `Repository.Tests/ForensicWalkOrderTests` and `Repository.Tests/ForensicRebuildMemoryTests` look at the catalogue and the live set at more of the walk's reads, because there are fewer.

## Alternatives considered

- **Read a folder's manifests all at once, as a restore prefetches a plan's.** A restore takes runs until a budget of 64 MiB and holds them across files ([ADR-0068](0068-the-catalogue-directed-restore-read.md)). The walk reads a folder's manifests in order, once each, so holding one run at a time loses nothing and holds less.
- **Bound the gap a run reaches over, as a restore does.** A restore bridges at most a mebibyte, because what lies between the records it wants is what it does not want. What lies between a folder's manifests is mostly what the walk reads next, and a bound would end the run there and read it again.
- **Share the restore's `PrefetchPolicy`.** It is in `FallbackPlan.Repository`, which the catalogue's assembly does not reference, and its window is sized for a budget held across many blobs.
- **Read a metadata blob whole.** A blob can be 128 MiB, and a walk confined to a path reads a few of its records.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The walk reads a file's manifest in a run with its folder's next files' that lie within a mebibyte of it in the same blob, holds one run, and checks a record from a run as one read alone. Set in `Repository.Packing/BlobReader` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicManifestRunTests`. |
| 2026-12 | Amended | [ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md): the walk reads each record from where its scan found it, with its blob's framing and no footer, and reads a piece's file manifests in order of blob and offset, so §1's runs are planned over the piece's manifests in each blob rather than over the next 4 096 in the order the piece names them. §2's held run is kept. Set in `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicFoundRecordTests` and `Repository.Tests/ForensicManifestRunTests`. |
