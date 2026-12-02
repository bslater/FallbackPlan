# ADR-0207 — A forensic rebuild keeps what it found and what it needs beside the catalogue

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-001 (a rebuild's memory does not grow with the repository); NFR-PERF-012 (a data footer's cost does not grow with what the scan has found); NFR-PERF-015 (amended: the time measured at scale M left out a cost that grew with it); FR-MAN-009 (a rebuild counts as found only what its own scan read)
**Related:** [ADR-0010](0010-local-store-separation.md) (the catalogue is a cache, and the one a rebuild runs into may be stale), [ADR-0201](0201-a-snapshots-bookkeeping-waits-in-its-spool.md) (a capture's bookkeeping waits in its spool, the same bound on the capture's side), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)

**Built:**
- The tables: `Repository.Catalogue/Forensic/ForensicScan` keeps a forensic rebuild's walked trees, what its scan found and what it still needs in a file beside the catalogue, cleared as each rebuild that does not resume one starts ([Amendment 3](#amendment-3-2026-12--the-tables-are-kept-in-a-file-of-their-own)); `Repository.Catalogue/Catalogue` kept them in temporary tables on its connection until then.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` notes each metadata footer's records as found, reads a walked record from the blob its scan found it in, notes what each version needs, and strikes each data footer's own records from what is needed. Its walk records each folder as it reaches it ([Amendment 1](#amendment-1-2026-12--a-walk-records-each-folder-as-it-reaches-it)).
- The tests:
  - `Repository.Tests/ForensicRebuildMemoryTests` — five times the files hold under 48 bytes a file more live; 330 to 342 before
  - `Repository.Tests/ForensicHeldCatalogueTests` — a data blob lost since an earlier rebuild located it is still reported missing, by a whole rebuild and by one targeted at a snapshot, and what an earlier rebuild needed is not needed by the next
  - `Repository.Tests/ForensicMissingTests` — each object needed and not found is reported missing: an alternate stream as a segment is, and more than a page of them; a report holds the first findings it is told to and counts them all (Amendment 2)
  - `Cli.Tests/CommandTests` — a forensic rebuild that meets more findings than it shows says how many it met (Amendment 2)
  - `Repository.Tests/ForensicWalkOrderTests` — each folder committed while the walk goes on is reached from its snapshot (Amendment 1)
  - `Repository.Tests/ForensicBrokenChainTests` — a folder whose chain breaks keeps the entries that read (Amendment 1)
  - `Repository.Tests/ForensicWideFolderTests` — a wide folder's chain is walked a piece at a time, and a walk cut between its pieces resumes with the whole folder (Amendment 4)

---

## Context

A forensic rebuild reads every metadata footer, walks the snapshots through the records those footers name, and then reads data footers until what the walk needs is found. It kept two collections in memory for the whole scan:

- a map from every object any footer named to the blob holding it, which the walk read its records through;
- a set of every object a walked version needed.

At scale M that is about sixty million entries. The map cost 72 bytes an entry, so it alone was over four gigabytes, against an agent bound of one gigabyte at scale L (NFR-PERF-001).

The set was also struck after each data footer by walking the whole map again. With the metadata plane's ten million records found, that pass took about 340 ms of CPU. A scan targeted at one file reads half the data footers on average, about 12 000 at scale M, so the pass alone came to over an hour, against NFR-PERF-015's ten minutes. A whole rebuild's map grows to sixty million entries as it goes, and the pass grew with it.

The catalogue already records each footer's records as locations. But the catalogue a rebuild runs into is the one the index or an earlier scan left. The CLI rebuilds into the catalogue it already has, and a location there may name a blob the store has since lost, which is the damage a forensic rebuild is run to find. Precedence may also keep an earlier location over the one a scan reads ([specification 07 §3](../../specifications/repository-format/07-index.md#3-precedence)). So the catalogue's locations cannot say what this rebuild found.

## Decision

### 1. What a rebuild found and needs is kept beside the catalogue

The rebuild keeps three temporary tables on the catalogue's connection:

- the trees it has walked whole (since 2026-12, so a tree is walked once however many snapshots name it);
- each record its scan found, with the blob it was found in;
- each object a walked version needs and the scan has not yet found.

> **2026-12, changed by [ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md).** The scan keeps, with each metadata record, the entry its blob's footer holds for it, and for each metadata blob its length and envelope, so the walk reads a record from where the scan found it without opening the blob's footer.

> **2026-12, changed by [ADR-0215](0215-a-forensic-walk-reads-each-file-version-once.md).** A version the walk has recorded whole is marked by where the scan found it, so it is read once however many folders name it, as a tree is walked once however many snapshots name it.

> **2026-12, changed by [ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md).** The scan also keeps what each footer locates, its row of the delta ledger and its locations, in the order the footers are read; once every footer it will read is read, the rebuild writes them into the catalogue, the locations in key order.

> **2026-12, changed by [ADR-0217](0217-a-forensic-walk-notes-what-it-needs-unsorted.md).** What each version needs is noted in the order the walk meets it, each time it is needed, and put in identifier order, each once, as the walk ends; nothing looks an object up by its identifier while the walk notes it.

> **2026-12, changed by [ADR-0218](0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md).** The scan also keeps each file version the walk reads, its row and what it needs, in the order the walk reads them; once every footer it will read is read, the rebuild writes them into the catalogue in key order, after the locations.

> **2026-12, changed by [ADR-0219](0219-a-forensic-scan-notes-what-it-found-unsorted.md).** What each metadata footer names is noted in the order the footers are read, and put in identifier order, each object once as first noted, as the walk begins; nothing looks a record up by its identifier while the scan notes it.

SQLite holds temporary tables in pages of its own, spilled to a file in its temporary directory, so what the rebuild remembers costs memory that does not grow with the repository. The tables are created on first use and cleared as each rebuild starts.

### 2. Found means found by this rebuild

A record is found when this rebuild's own scan has read the footer naming it. The walk reads a record from the blob its scan found it in, and nothing the catalogue already held counts as found. A rebuild into a catalogue that locates an object in a lost blob still reports the object missing.

### 3. Each data footer strikes only its own records

After the walk, everything the metadata footers found is struck from what is needed in one statement. Each data footer then strikes each of its own records, and only while something is still needed. What a footer costs is its records, not everything found before it. A whole rebuild still strikes as it goes, and what is left once the last footer is read is missing.

> **2026-12, changed by [ADR-0217](0217-a-forensic-walk-notes-what-it-needs-unsorted.md).** A whole rebuild strikes nothing as it reads its data footers. Once the last is read, what every footer located is struck in one pass, in identifier order, and what is left is missing. A targeted rebuild strikes each footer's records as it reads it, as above, since that is what stops it at the footer that satisfies its target.

## Consequences

- A rebuild's memory is its configured footers in flight, the one blob it reads records from, one snapshot's folders as its walk records them, and the findings it reports. None grows with the repository's objects. The folders grow with the largest snapshot and the findings with the damage met, which are separate bounds.

  > **Amended 2026-12 ([Amendment 1](#amendment-1-2026-12--a-walk-records-each-folder-as-it-reaches-it)).** The walk records each folder as it reaches it, so it holds the folders on its way down, not a snapshot's. The findings still grow with the damage met.
  >
  > **Amended 2026-12 ([Amendment 2](#amendment-2-2026-12--a-rebuild-holds-the-first-thousand-findings-and-counts-the-rest)).** Nor do the findings: the report holds the first thousand and counts the rest, and the catalogue records every one.
- The tables cost disk: at scale M about ten million found records and fifty million needed objects, a few gigabytes in SQLite's temporary directory for the rebuild's length. The catalogue it rebuilds is larger.
- Each record a metadata footer names is now a row written, and each record the walk reads a row looked up. At 4 000 files a rebuild takes about a twentieth longer than it did, over one snapshot or ten ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- NFR-PERF-015's time at scale M was measured by scaling round trips alone ([phase-0 §7](../phase-0-benchmarks.md#7-time-to-the-first-restored-file-nfr-perf-015)). Before this decision the pass over everything found was a further cost that grew with the repository, so the requirement was met from this decision on, not before it.

## Alternatives considered

- **Keep them in memory, smaller.** A map by a short prefix of the identifier, or a filter, would cut the bytes an entry costs but not the growth with the repository. It is the bound NFR-PERF-001 states, not the constant.
- **Read the catalogue's own locations.** Cheaper, since they are written anyway, but wrong: they may name lost blobs, and precedence may keep an earlier location over the scan's. A rebuild would report found what it never read.
- **A spool file of the rebuild's own, as a capture keeps.** A capture has a session spool to put one in; a rebuild has no directory of its own, and a file beside the catalogue would outlive a rebuild cut short. Temporary tables need no path, go with the connection, and share the walk's batch transaction.

## Amendment 1 (2026-12) — a walk records each folder as it reaches it

A rebuild's walk gathered every folder of a snapshot, each with its entries' names, kinds and objects, and recorded them, their access times and their chains' continuations only once the whole snapshot was walked. So the walk held every file of the snapshot it was in: about 120 bytes a file in `Repository.Tests/ForensicRebuildMemoryTests`, and a snapshot at scale L holds ten million.

The walk now reads a folder's whole chain, records the folder, its access time and its continuations, and only then reads what the folder holds, descending into each subfolder in its turn. The entries are read in the order they were. Only a chained folder's continuations are read before its entries rather than after them, and the records a walk reads are the same ones.

Forgetting a snapshot lets go of every folder no recorded snapshot reaches ([ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md)), so a writer records what reaches a folder before the folder. Gathering a snapshot's folders recorded them together, after its row. The walk records each folder before anything beneath it, so each folder the catalogue holds is reached from the snapshot's row through folders it already holds, at each of the walk's batch commits as at its end. Recording a folder, its access times and its continuations joins the walk's batch when one is open, as recording a version does.

What the walk holds is the folders on its way down, each a chain's worth of entries: the depth of the tree times its widest folder, not its files. The test now reads 3 to 11 bytes a file more at five times the files, where it read 117 to 131.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--a-walk-holds-one-piece-of-a-folders-chain-at-a-time)).**
> The walk now holds a piece of each folder's chain, not the chain: it
> records and walks each piece before it reads the next.

## Amendment 2 (2026-12) — a rebuild holds the first thousand findings and counts the rest

A rebuild recorded each finding in the catalogue as it met it, and also kept every one in the list its report returns, which `rebuild-index --forensic` printed a line at a time. A repository that has lost its data blobs at scale M has some fifty million segments missing, each a finding: gigabytes held by the rebuild and as many lines printed, when the rebuild most needs to finish and say what happened.

The report now holds the first findings the rebuild meets, `ForensicRebuilder.FindingsHeld` of them, a thousand unless set otherwise, and counts every one in `ForensicReport.FindingsRecorded`. Each is still recorded in the catalogue as it is met, so nothing a damaged repository shows is lost: only the copy the report carries is bounded. The command prints the findings the report holds and, when there were more, how many it showed of how many and that the catalogue holds every one. It exits 2 on any finding recorded.

A thousand is enough to say what kind of damage a repository has and where it starts. Past that the catalogue is where the findings are read, as the health check reads them.

## Amendment 3 (2026-12) — the tables are kept in a file of their own

The three tables were temporary tables on the catalogue's connection, which go when it closes, so a rebuild cut short kept nothing to resume from. They now live in a SQLite file beside the catalogue, the catalogue's path with `.forensic` after it, written by a connection of the scan's own (`Repository.Catalogue/Forensic/ForensicScan`). Beside them is a row recording how far the rebuild has got. The rebuild deletes the file when it finishes. A rebuild cut short resumes from it ([ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md)).

What §1 decided still holds. The tables are the rebuild's own and not the catalogue's, they cost no memory that grows with the repository, and found still means found by this rebuild's scan, now one that may span runs. Clearing them as each rebuild starts becomes clearing them as each rebuild that does not resume starts: a rebuild for another target, or into a catalogue that does not name the scan, deletes the file first.

## Amendment 4 (2026-12) — a walk holds one piece of a folder's chain at a time

Amendment 1 left the walk holding a chain's worth of entries for each folder on its way down. A folder too wide for one tree manifest is a chain of them, each up to 15 MiB (06 §9), so a folder of a million entries is about ten pieces. The walk read all of them before it recorded or walked any, and held them all, decoded.

The walk now records one piece's entries, then walks what that piece names, descending into each subfolder in its turn, and only then reads the next piece. It holds a piece for each folder on its way down, so what it holds is bounded by the format's piece and the depth of the tree, not by the widest folder. The entries are read in the order they were. A continuation is still named before it is read, now as it is reached, and a piece's access time is recorded with its entries.

> **2026-12 ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)).** Besides those pieces, the walk holds one run of a folder's file manifests, of at most a mebibyte, which it reads them from.

Each piece is recorded before anything it names, so Amendment 1's order holds piece by piece: each folder the catalogue holds at any of the walk's commits is reached from the snapshot's row through entries it already holds.

A folder recorded a piece at a time is one a walk cut short may have recorded in part. `Catalogue.RecordFolders` records none of a folder the catalogue already holds, which is right for a writer that records a folder whole. So a walk resuming a folder through it would keep only the part a walk cut short had committed. The walk adds each piece's entries to what is held instead (`Catalogue.RecordFolderPiece`), and the entries a folder already holds are kept as they are.

`Repository.Tests/ForensicWideFolderTests` holds it. A folder of 250 files is written as a chain of hundred-byte pieces. Read whole first, two tree manifests were read after the walk's first file. Read a piece at a time, more than two hundred are. A walk cut halfway through the folder resumes with every one of its entries, once.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built, tests first: what a rebuild's scan found and what its walk still needs wait in temporary tables beside the catalogue, the rebuild's own, and each data footer strikes only its own records. Held by `Repository.Tests/ForensicRebuildMemoryTests`, `Repository.Tests/ForensicHeldCatalogueTests` and `Repository.Tests/ForensicMissingTests`. A walk still held a snapshot's folders until its end. |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--a-walk-records-each-folder-as-it-reaches-it): the walk records each folder as it reaches it, before anything beneath it, so it holds the folders on its way down and not a snapshot's. Held by `Repository.Tests/ForensicRebuildMemoryTests`, `Repository.Tests/ForensicWalkOrderTests` and `Repository.Tests/ForensicBrokenChainTests`. |
| 2026-12 | Amended | [Amendment 2](#amendment-2-2026-12--a-rebuild-holds-the-first-thousand-findings-and-counts-the-rest): a rebuild's report holds the first thousand findings and counts the rest, and the catalogue records every one; the command says how many it showed of how many. Held by `Repository.Tests/ForensicMissingTests` and `Cli.Tests/CommandTests`. |
| 2026-12 | Amended | [Amendment 3](#amendment-3-2026-12--the-tables-are-kept-in-a-file-of-their-own): the tables move from temporary tables on the catalogue's connection to a file of the scan's own beside the catalogue, with a row of how far the rebuild has got, so that a rebuild cut short resumes ([ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md)). Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Amended | [Amendment 4](#amendment-4-2026-12--a-walk-holds-one-piece-of-a-folders-chain-at-a-time): the walk records and walks each piece of a folder's chain before it reads the next, so it holds a piece for each folder on its way down rather than the chain, and a folder recorded in part by a walk cut short is finished by the one that resumes it. Set in `Repository.Catalogue/Forensic/ForensicRebuilder` and `Repository.Catalogue/Catalogue`, held by `Repository.Tests/ForensicWideFolderTests`. |
| 2026-12 | Accepted (noted) | Amendment 4: the walk also holds one run of a folder's file manifests, at most a mebibyte ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)). Set in `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicManifestRunTests`. |
| 2026-12 | Accepted (noted) | §1: the scan keeps each metadata record's entry and each metadata blob's length and envelope, and the walk reads from them without a footer ([ADR-0214](0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md)). Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicFoundRecordTests`. |
| 2026-12 | Accepted (noted) | §1: a version the walk recorded whole is marked by where the scan found it, and read once however many folders name it ([ADR-0215](0215-a-forensic-walk-reads-each-file-version-once.md)). Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicFoundRecordTests`. |
| 2026-12 | Accepted (noted) | §1: the scan keeps what each footer locates until every footer it will read is read, and the rebuild then writes it into the catalogue in key order ([ADR-0216](0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicResumeTests`. |
| 2026-12 | Accepted (noted) | §1 and §3: the walk notes what each version needs in the order it meets it and puts it in identifier order as it ends, and a whole rebuild strikes what its footers located once, after the last ([ADR-0217](0217-a-forensic-walk-notes-what-it-needs-unsorted.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicNeededTests`. |
| 2026-12 | Accepted (noted) | §1: the scan keeps each file version the walk reads, its row and what it needs, and the rebuild writes them into the catalogue in key order once the footers are read ([ADR-0218](0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md)). Set in `Repository.Catalogue/Forensic/ForensicScan` and `Repository.Catalogue/Forensic/ForensicRebuilder`, held by `Repository.Tests/ForensicVersionRowsTests`. |
| 2026-12 | Accepted (noted) | §1: the scan notes what the metadata footers found in the order they are read and puts it in identifier order as the walk begins ([ADR-0219](0219-a-forensic-scan-notes-what-it-found-unsorted.md)). Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicFoundTests`. |
