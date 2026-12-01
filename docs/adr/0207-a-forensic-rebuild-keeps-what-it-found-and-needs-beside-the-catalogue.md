# ADR-0207 — A forensic rebuild keeps what it found and what it needs beside the catalogue

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-001 (a rebuild's memory does not grow with the repository); NFR-PERF-012 (a data footer's cost does not grow with what the scan has found); NFR-PERF-015 (amended: the time measured at scale M left out a cost that grew with it); FR-MAN-009 (a rebuild counts as found only what its own scan read)
**Related:** [ADR-0010](0010-local-store-separation.md) (the catalogue is a cache, and the one a rebuild runs into may be stale), [ADR-0201](0201-a-snapshots-bookkeeping-waits-in-its-spool.md) (a capture's bookkeeping waits in its spool, the same bound on the capture's side), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)

**Built:**
- The tables: `Repository.Catalogue/Catalogue` keeps a forensic rebuild's walked trees, what its scan found and what it still needs in temporary tables on its connection, cleared as each rebuild starts.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` notes each metadata footer's records as found, reads a walked record from the blob its scan found it in, notes what each version needs, and strikes each data footer's own records from what is needed.
- The tests:
  - `Repository.Tests/ForensicRebuildMemoryTests` — five times the files hold under 48 bytes a file more live; 330 to 342 before
  - `Repository.Tests/ForensicHeldCatalogueTests` — a data blob lost since an earlier rebuild located it is still reported missing, by a whole rebuild and by one targeted at a snapshot, and what an earlier rebuild needed is not needed by the next
  - `Repository.Tests/ForensicMissingTests` — each object needed and not found is reported missing: an alternate stream as a segment is, and more than a page of them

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

SQLite holds temporary tables in pages of its own, spilled to a file in its temporary directory, so what the rebuild remembers costs memory that does not grow with the repository. The tables are created on first use and cleared as each rebuild starts.

### 2. Found means found by this rebuild

A record is found when this rebuild's own scan has read the footer naming it. The walk reads a record from the blob its scan found it in, and nothing the catalogue already held counts as found. A rebuild into a catalogue that locates an object in a lost blob still reports the object missing.

### 3. Each data footer strikes only its own records

After the walk, everything the metadata footers found is struck from what is needed in one statement. Each data footer then strikes each of its own records, and only while something is still needed. What a footer costs is its records, not everything found before it. A whole rebuild still strikes as it goes, and what is left once the last footer is read is missing.

## Consequences

- A rebuild's memory is its configured footers in flight, the one blob it reads records from, one snapshot's folders as its walk records them, and the findings it reports. None grows with the repository's objects. The folders grow with the largest snapshot and the findings with the damage met, which are separate bounds.
- The tables cost disk: at scale M about ten million found records and fifty million needed objects, a few gigabytes in SQLite's temporary directory for the rebuild's length. The catalogue it rebuilds is larger.
- Each record a metadata footer names is now a row written, and each record the walk reads a row looked up. At 4 000 files a rebuild takes about a twentieth longer than it did, over one snapshot or ten ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- NFR-PERF-015's time at scale M was measured by scaling round trips alone ([phase-0 §7](../phase-0-benchmarks.md#7-time-to-the-first-restored-file-nfr-perf-015)). Before this decision the pass over everything found was a further cost that grew with the repository, so the requirement was met from this decision on, not before it.

## Alternatives considered

- **Keep them in memory, smaller.** A map by a short prefix of the identifier, or a filter, would cut the bytes an entry costs but not the growth with the repository. It is the bound NFR-PERF-001 states, not the constant.
- **Read the catalogue's own locations.** Cheaper, since they are written anyway, but wrong: they may name lost blobs, and precedence may keep an earlier location over the scan's. A rebuild would report found what it never read.
- **A spool file of the rebuild's own, as a capture keeps.** A capture has a session spool to put one in; a rebuild has no directory of its own, and a file beside the catalogue would outlive a rebuild cut short. Temporary tables need no path, go with the connection, and share the walk's batch transaction.
