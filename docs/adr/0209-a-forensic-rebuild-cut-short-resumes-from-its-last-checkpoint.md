# ADR-0209 — A forensic rebuild cut short resumes from its last checkpoint

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-MAN-009 (amended: a forensic rebuild cut short resumes where it last checkpointed, and records what one never cut short records); NFR-PERF-012 (a rebuild of scale M takes hours, and one cut short no longer starts them over); NFR-PERF-001 (what the scan keeps still costs no memory that grows with the repository)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) (what the scan keeps beside the catalogue, now in a file of its own: Amendment 3), [ADR-0208](0208-a-catalogue-holds-each-finding-once.md) (a finding met again is held once, which a resumed scan relies on), [ADR-0010 Amendment 2](0010-local-store-separation.md) (the catalogue's commits are atomic but not flushed), [ADR-0012 Amendment 5](0012-storage-provider-contract.md) (a listing resumes after a key), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` keeps the trees walked, what the scan found and what the walk needs, and how far the rebuild has got, in a file beside the catalogue, bound to it and to the target.
- The catalogue: `Repository.Catalogue/Catalogue` names the scan running into it, stops naming it when its source is set, and makes its commits durable before a checkpoint.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` resumes at the stage it was cut short in and checkpoints every 64 footers (`FootersPerCheckpoint`).
- The tests: `Repository.Tests/ForensicResumeTests` — a rebuild cut short in its metadata footers, its walk or its data footers resumes where this record says and records, counts and reports missing what one never cut short does; a checkpoint every few footers resumes after the last; another target, a catalogue created since and one written since each start over; a rebuild that finished leaves nothing beside the catalogue

---

## Context

Architecture 02 §8.2 asks that a forensic scan be "parallel, bounded, resumable, and locally checkpointed". Parallel and bounded were built ([ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md), CW). Resumable was not: a scan cut short started again from the first blob.

That cost grows with the repository. Phase-0 §6 puts a rebuild of scale M at about 1.6 hours on this container, and through an object store it waits out round trips on top. A rebuild is the operation run when the index is lost, so the machine running it may be the one that failed, and an interruption is not unlikely.

What a rebuild writes to the catalogue is durable as it goes. Each footer's records are applied in transactions of their own, and the walk commits every few thousand versions. What it could not resume without is its own state: what the scan had found, what the walk still needed, which trees it had walked, and how far it had got. [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) kept those in temporary tables, which go when the connection closes.

## Decision

### 1. The scan's state is kept in a file of its own beside the catalogue

The three tables ADR-0207 kept as temporary tables move to a SQLite file beside the catalogue: the catalogue's path with `.forensic` after it. Beside them is one row of progress:

- the stage the rebuild has reached: metadata footers, walk, or data footers;
- the key of the last footer applied in that stage;
- whether the walk found its target;
- the counts the report gives: metadata and data blobs scanned, records indexed, findings met.

A rebuild that finishes deletes the file. While the file is a scan's, the catalogue names it, by a random token in its information table that the progress row repeats.

### 2. A checkpoint follows a flush of the catalogue

The rebuild checkpoints every 64 footers, as each stage begins, and as the walk ends. A checkpoint commits the progress row and whatever the scan wrote since the last.

The catalogue's commits are atomic but not flushed ([ADR-0010 Amendment 2](0010-local-store-separation.md)), so a power loss can take its newest. The scan's file must never say a footer is applied when the catalogue could lose what the footer wrote. If it did, a resumed scan would list past that footer, and its records would be missing with no finding to say so. So a checkpoint first commits one transaction in the catalogue with `synchronous = FULL`. That forces its write-ahead log to disk, and the log holds every commit before it. This is argued, not tested: no test here can cut the power between two commits, and a rebuild without the flush passes every one.

The scan's own commits need no flush. A lost one puts the rebuild back to an earlier checkpoint, and applying footers again records nothing twice:

- a footer's delta is one the catalogue's ledger already holds, keyed by the blob's writer and counter, and is not applied twice;
- a blob, a folder entry, a version's row and its contents are each kept once;
- a finding is held once ([ADR-0208](0208-a-catalogue-holds-each-finding-once.md)).

### 3. Each stage resumes as its work allows

- **Metadata and data footers** are listed again after the last key checkpointed ([ADR-0012 Amendment 5](0012-storage-provider-contract.md)), so a resumed scan reads at most 64 footers again.
- **The walk** is walked again whole, from the first snapshot, without reading the metadata footers again. A walk notes a tree as walked when it reaches it, before what is beneath it is committed. So what a walk cut short noted cannot say which of its folders the catalogue holds, and resuming from it could skip a folder that was never recorded. The walk is about three quarters of a pass (phase-0 §6), so this is the stage that loses most. Resuming within it needs trees noted once committed, which is left for a later change.
- **What is reported missing** is reported again in full if a rebuild was cut short while reporting it, and the catalogue holds each once.

### 4. A scan resumes only into what it left

A rebuild resumes a scan only if all three hold:

- the catalogue names the scan's token;
- the scan's file reads;
- the scan's target is the rebuild's: everything, a snapshot, a path in one, or a set of objects.

Otherwise it deletes the file and starts over. So:

- a rebuild for another target starts over;
- a catalogue created since starts over, whatever the scan's file says, because it names no scan;
- a catalogue whose source has been set since, by a backup's publication or a rebuild of either kind finishing, starts over. Setting the source stops the catalogue naming a scan, because the catalogue is no longer the one the scan left.

The token is written to the catalogue before the scan's file is created. A file therefore never names a token that no catalogue gave it.

### 5. A resumed rebuild reports the whole rebuild

The counts in a resumed rebuild's report are the whole rebuild's: those checkpointed, and this run's since. Its findings are counted the same way. The report holds the first findings this run met, and says that it resumed (`ForensicReport.Resumed`).

## Consequences

- A rebuild cut short in its footers loses at most 64 footers' work. One cut short in its walk loses the walk. Before, either lost everything.
- The scan's tables are written to a file with a write-ahead log rather than to temporary tables, and are flushed at each checkpoint. Phase-0 §6 measures what that costs a pass.
- The scan's file holds what the temporary tables held, at most the same pages, and goes when the rebuild finishes. A rebuild cut short and never resumed leaves it. The next rebuild into that catalogue resumes it or deletes it.
- A scan resumed against another copy of the repository takes what it read from the first as read. The scan is bound to its catalogue and its target, not to a store.
- The command line rebuilds into the catalogue it already has, so running `rebuild-index --forensic` again after an interruption resumes. To start over, a person deletes the catalogue, which is a cache.

## Alternatives considered

- **Keep the scan's tables in the catalogue's own file.** One connection, so every checkpoint would be atomic with what it covers, and no flush would be needed. But the tables are tens of millions of rows at scale M, and the catalogue would keep their pages as free space after the rebuild. ADR-0207 already put them beside the catalogue for that reason.
- **Attach the scan's file to the catalogue's connection.** A transaction across attached files is atomic for each file but not across them when the catalogue writes ahead, and the order in which they commit is not something SQLite promises. The scan would rely on an order it was not promised.
- **Resume within the walk.** It needs the walk to note a tree once its folders are committed, and to commit the scan's notes in step with the catalogue's batches. The walk is the larger part of a pass, so this is worth doing, separately.
- **Resume only on request.** A rebuild cut short is the rebuild a person runs again. Starting over is one deletion away, and a resume that was not wanted costs nothing it would not have redone.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. A forensic rebuild keeps its scan's state in a file beside the catalogue, bound to it and its target, checkpoints every 64 footers after flushing the catalogue, and resumes its footers after the last key checkpointed; a walk cut short is walked again. Held by `Repository.Tests/ForensicResumeTests`. |
