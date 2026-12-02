# ADR-0209 — A forensic rebuild cut short resumes from its last checkpoint

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-MAN-009 (amended: a forensic rebuild cut short resumes where it last checkpointed, and records what one never cut short records); NFR-PERF-012 (a rebuild of scale M takes hours, and one cut short no longer starts them over); NFR-PERF-001 (what the scan keeps still costs no memory that grows with the repository)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) (what the scan keeps beside the catalogue, now in a file of its own: Amendment 3), [ADR-0208](0208-a-catalogue-holds-each-finding-once.md) (a finding met again is held once, which a resumed scan relies on), [ADR-0010 Amendment 2](0010-local-store-separation.md) (the catalogue's commits are atomic but not flushed), [ADR-0012 Amendment 5](0012-storage-provider-contract.md) (a listing resumes after a key), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` keeps the trees walked, what the scan found and what the walk needs, and how far the rebuild has got, in a file beside the catalogue, bound to it and to the target.
- The catalogue: `Repository.Catalogue/Catalogue` names the scan running into it, stops naming it when its source is set, and makes its commits durable before a checkpoint.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` resumes at the stage it was cut short in and checkpoints every 64 footers (`FootersPerCheckpoint`), and as the catalogue commits each batch of a walk ([Amendment 1](#amendment-1-2026-12--a-walk-resumes-at-the-folders-it-had-not-committed)).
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
- **The walk** is walked again whole, from the first snapshot, without reading the metadata footers again. *(Since [Amendment 1](#amendment-1-2026-12--a-walk-resumes-at-the-folders-it-had-not-committed), it resumes at the folders it had not committed.)* A walk notes a tree as walked when it reaches it, before what is beneath it is committed. So what a walk cut short noted cannot say which of its folders the catalogue holds, and resuming from it could skip a folder that was never recorded. The walk is about three quarters of a pass (phase-0 §6), so this is the stage that loses most. Resuming within it needs trees noted once committed, which is left for a later change.
- **What is reported missing** is reported again in full if a rebuild was cut short while reporting it, and the catalogue holds each once.

> **2026-12, extended by [ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md).** A fourth stage follows the data footers: writing what every footer located into the catalogue. A rebuild cut short in it resumes in it, neither listing a footer nor walking again, writes the ledger's rows and the locations again, and the catalogue holds each once. What is reported missing is reported again in full, as above.

> **2026-12, noted by [ADR-0217](0217-a-forensic-walk-notes-what-it-needs-unsorted.md).** What the walk notes it needs is committed with its other notes, so a walk resumed notes again only what it had not committed, and the notes are put in identifier order as the walk ends. A whole rebuild strikes what its footers located once the last is read, and the strike is committed with the checkpoint that begins the fourth stage: a rebuild cut short before it reads the footers left after its last checkpoint and strikes again, and one cut short after it does not. The scan's file is at layout 4.

> **2026-12, extended by [ADR-0218](0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md).** The fourth stage also writes each file version the walk kept, its row and then what it needs. A rebuild cut short while it writes them resumes in the stage and writes the ledger's rows, the locations and the versions again; the catalogue holds each once. What the walk keeps of each version is committed with its other notes, and the catalogue's batch still commits every 4 096 versions the walk keeps, so a walk resumes from as close a point as before. The scan's file is at layout 5.

> **2026-12, noted by [ADR-0219](0219-a-forensic-scan-notes-what-it-found-unsorted.md).** What the metadata footers found is noted as each is applied and committed with the scan's checkpoints, and put in identifier order in the transaction that begins the walk. A rebuild cut short in its metadata footers notes again what it applies after its last checkpoint, and the first noting of an object still decides where it is read from. The scan's file is at layout 6.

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

> **2026-12, amended by [ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md) §4.** The scan's file also states its layout, and a rebuild resumes only a file of this build's layout. A file an earlier build wrote says only which blob holds each record, and is started over.

### 5. A resumed rebuild reports the whole rebuild

The counts in a resumed rebuild's report are the whole rebuild's: those checkpointed, and this run's since. Its findings are counted the same way. The report holds the first findings this run met, and says that it resumed (`ForensicReport.Resumed`).

> **2026-12.** `rebuild-index --forensic` says so too: a rebuild that
> resumed prints that it resumed one cut short in this catalogue and that
> its counts are the whole rebuild's, before its summary. Set in
> `Cli/CliApplication`, held by `Cli.Tests/CommandTests`.

## Consequences

- A rebuild cut short in its footers loses at most 64 footers' work. One cut short in its walk loses the walk. Before, either lost everything. *(Since Amendment 1, one cut short in its walk loses what the catalogue had not committed, at most a batch of versions and the folders the walk was in.)*
- The scan's tables are written to a file with a write-ahead log rather than to temporary tables, and are flushed at each checkpoint. Phase-0 §6 measures what that costs a pass.
- The scan's file holds what the temporary tables held, at most the same pages, and goes when the rebuild finishes. A rebuild cut short and never resumed leaves it. The next rebuild into that catalogue resumes it or deletes it.
- A scan resumed against another copy of the repository takes what it read from the first as read. The scan is bound to its catalogue and its target, not to a store.
- The command line rebuilds into the catalogue it already has, so running `rebuild-index --forensic` again after an interruption resumes. To start over, a person deletes the catalogue, which is a cache.

## Alternatives considered

- **Keep the scan's tables in the catalogue's own file.** One connection, so every checkpoint would be atomic with what it covers, and no flush would be needed. But the tables are tens of millions of rows at scale M, and the catalogue would keep their pages as free space after the rebuild. ADR-0207 already put them beside the catalogue for that reason.
- **Attach the scan's file to the catalogue's connection.** A transaction across attached files is atomic for each file but not across them when the catalogue writes ahead, and the order in which they commit is not something SQLite promises. The scan would rely on an order it was not promised.
- **Resume within the walk.** It needs the walk to note a tree once its folders are committed, and to commit the scan's notes in step with the catalogue's batches. The walk is the larger part of a pass, so this is worth doing, separately.
- **Resume only on request.** A rebuild cut short is the rebuild a person runs again. Starting over is one deletion away, and a resume that was not wanted costs nothing it would not have redone.

## Amendment 1 (2026-12) — a walk resumes at the folders it had not committed

The walk was walked again whole when cut short, because it noted a tree as walked when it reached it, before the folders and versions beneath it were committed. The walk is about three quarters of a pass, so that was most of what a rebuild cut short lost.

A tree is now noted as walked when the walk leaves it: once its folder, every folder beneath it, and every version they hold are recorded. The skip asks the same question it did, whether this rebuild has walked the tree whole, and a tree two snapshots share is still walked once. The walk notes trees after the catalogue has the rows that cover them, so the notes never run ahead of the rows in the order they are written.

The notes must also not run ahead of what is committed. The catalogue's batch now says each time it commits (`Catalogue.Batch`), between its transactions. The scan checkpoints there, after the same flush as any checkpoint, and at no other time during the walk: its own commits wait for the catalogue's, which bounds them as the batch bounds the catalogue's. So what a scan cut short had committed covers only what the catalogue had committed. That holds for an exception, whose batch commits as it ends, and for a process killed with neither file's last transaction committed.

A walk cut short resumes with what it had noted:

- trees noted are not read again;
- the snapshot rows and the trees not noted are recorded again, and nothing is recorded twice;
- what a version needs, noted with it, stays noted.

> **2026-12, extended by [ADR-0215](0215-a-forensic-walk-reads-each-file-version-once.md).** The walk also marks each version it recorded whole, and the mark is committed as a tree's note is, so a version a walk cut short had marked is not read again. The scan's file is at layout 2.

The findings a rebuild counts stay exact. A finding met in a tree noted as walked is not met again. The checkpoint therefore counts those findings, and the findings met before the walk. It does not count findings met in a folder the walk was still in, or met reading a snapshot, because the resumed walk meets those again.

`Repository.Tests/ForensicResumeTests` holds it with three cases:

- a walk cut a fifth of the way into a snapshot, with the scan allowed to commit every row;
- a walk copied partway into its second snapshot, as a process killed there would leave each file;
- a walk cut among findings.

Each resumed walk reads less than a walk from the start, and records and counts what one never cut short does. `Repository.Tests/CatalogueBatchTests` holds that a batch says when it commits, once what it committed can be read.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. A forensic rebuild keeps its scan's state in a file beside the catalogue, bound to it and its target, checkpoints every 64 footers after flushing the catalogue, and resumes its footers after the last key checkpointed; a walk cut short is walked again. Held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--a-walk-resumes-at-the-folders-it-had-not-committed): a tree is noted as walked once everything beneath it is recorded, and the scan commits what the walk noted only after each of the catalogue's batch commits, so a walk cut short resumes at the folders it had not committed, and counts its findings once. Set in `Repository.Catalogue/Forensic/ForensicRebuilder`, `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicResumeTests` and `Repository.Tests/CatalogueBatchTests`. |
| 2026-12 | Accepted (noted) | §5: `rebuild-index --forensic` prints that it resumed a rebuild cut short, and a rebuild after one that finished does not. Set in `Cli/CliApplication`, held by `Cli.Tests/CommandTests`. |
| 2026-12 | Amended | §4: a scan's file states its layout, and one of another layout, as every file an earlier build wrote is, starts over ([ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md) §4). Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | Amendment 1: a version the walk recorded whole is marked, the mark committed as a tree's note is, and a resumed walk reads no version marked before the cut; the scan's file is at layout 2 ([ADR-0215](0215-a-forensic-walk-reads-each-file-version-once.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicFoundRecordTests` and `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | §3: a fourth stage writes what every footer located into the catalogue, in key order, and a rebuild cut short in it resumes there; the scan's file is at layout 3 ([ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | §3: the walk's notes of what it needs are committed with its other notes and put in order as it ends, and a whole rebuild's one strike of what its footers located is committed with the checkpoint that begins the fourth stage; the scan's file is at layout 4 ([ADR-0217](0217-a-forensic-walk-notes-what-it-needs-unsorted.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | §3: the fourth stage also writes the file versions the walk kept, and a rebuild cut short while it writes them resumes there; the walk's batch still commits every 4 096 versions; the scan's file is at layout 5 ([ADR-0218](0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | §3: what the metadata footers found is noted as each is applied and put in identifier order as the walk begins; the scan's file is at layout 6 ([ADR-0219](0219-a-forensic-scan-notes-what-it-found-unsorted.md)). Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | §3: a rebuild cut short while it copies its locations resumes in the same stage, numbers them again and copies them all again, each held once ([ADR-0220](0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicResumeTests`. |
