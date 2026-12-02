# ADR-0214 — A forensic walk reads each record from where its scan found it

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (in a set that changes a few files between backups, the walk opened a blob's footer again each time a folder's files moved between blobs); FR-MAN-009 (a record is checked against the entry its blob's footer holds for it, as before, and one the store no longer holds is the finding it was); NFR-PERF-001 (the walk holds a configured number of blobs' framings, and what the scan keeps of each record is on disk)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) and [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (the scan's file beside the catalogue), [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) (a folder's manifests are read in runs), [ADR-0167](0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md) (a restore reads a metadata record by its location, and frames its blob without reading the blob's envelope), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The scan: `Repository.Catalogue/Forensic/ForensicScan` keeps, for each metadata record it finds, the entry its blob's footer holds for it, and for each metadata blob its length and envelope; its file states its layout, and a file of another layout is started over.
- The walk: `Repository.Catalogue/Forensic/ForensicRebuilder` reads each record with its blob's framing, made from the envelope the scan kept; it reads a piece's file manifests a blob at a time, in the order each blob holds them. `Repository.Catalogue/Forensic/HeldFramings` holds the sixteen framings it used most recently, and the walk lets go of them as it ends.
- The tests: `Repository.Tests/ForensicFoundRecordTests` — over three incremental snapshots of a folder, the walk reads nothing of a metadata blob but its records and asks the store nothing about a blob first; each snapshot's folder costs at most a read for each blob its manifests lie in; each blob is framed once while the framings held cover them; holding one framing, the walk records what holding sixteen does; a walk holding none is refused; a metadata blob gone before the walk, or before the scan, is a finding against what the walk needed of it; and the walk holds no framing once it ends. `Repository.Tests/HeldFramingsTests` — a blob held is not framed again, one more than the bound lets go of the least recently used and disposes it, and a bound of nothing is refused. `Repository.Tests/ForensicResumeTests` — a scan file an earlier build laid out starts over, and a metadata footer applied again on resuming records what one never cut short records. `Repository.Tests/CataloguePreparedCommandTests` — where a scan found a record is the entry its footer held, and its blob's framing is what the footer was read with

---

## Context

A forensic walk reads each metadata record by opening the footer of the blob the scan found it in. That costs an envelope read, a locator read and a footer read, and the decryption and decoding of a record table that can hold 65 536 entries. The walk held one blob's footer at a time ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)), because a footer's table can reach 16 MiB.

That was enough while each snapshot rewrote every file, so that a folder's manifests lay together in one blob. A set changes a few of its files between backups. A folder with one changed file names its other files at the versions earlier snapshots wrote, in those snapshots' blobs. The walk read a folder's files in the order the folder names them, so it moved from one blob to another and back at each changed file, and opened the footer again each time it returned.

`rebuild-rate 4000 10 percent=1` publishes ten snapshots incrementally, rewriting a hundredth of the files before each. Its walk opened a footer 2 486 times over 10 metadata blobs. It cost 1 358 to 1 449 µs a version, against about 50 when every file changed. At 40 000 files it cost 8 272 µs a version, and the pass ran at 250 records/s ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).

The scan has already read every one of those footers. It authenticated each, and kept from each only which blob holds each record.

## Decision

### 1. The scan keeps where each record is

For each metadata record it finds, the scan keeps the entry its blob's footer holds for the record: its offset, its stored and logical lengths, its ordinal, its type and its profiles. It names the blob by a number of its own. For each metadata blob, it keeps the blob's length and its envelope as the footer was read with: 88 bytes, or 168. An object found in more than one blob is read from the first, as before.

### 2. The walk frames a blob from what the scan kept

To read a record, the walk frames its blob from the envelope the scan kept: the keys the envelope implies, and a decompressor (`BlobReader.OpenFramingFrom`). Framing reads nothing from the store. The walk holds the blobs it framed last, sixteen unless told otherwise (`ForensicRebuilder.FramingsHeld`), each a few keys and a decompressor's context.

A record is checked as it was. Its header is checked against the footer's entry, its tag is authenticated, and its plaintext is hashed again (`BlobReader.ReadRecordAsync`). The envelope is the one the footer authenticated under, since a footer's key derives from the envelope's salt, writer and counter.

A record the store no longer holds where the scan found it is not read: its blob is gone, or shorter than the footer said. It is the finding that a record not found is. The walk no longer asks the store for a blob's length before reading from it, so this is how a blob gone since the scan is met.

### 3. A piece's manifests are read a blob at a time

For each piece of a folder's chain, the walk finds where the scan found each of its files' manifests. Then it reads them in order of blob and offset, and records each, before it descends into the piece's subfolders. A run reaches from a manifest to the furthest after it in the same blob that ends within the window ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) §1). So a folder costs a run for each blob its manifests lie in, within each mebibyte, wherever its changed files fall.

The walk holds the run it read last, and reads from it any record of that blob it covers, as before (ADR-0210 §2). A file the scan did not find is a finding, as before.

### 4. A scan's file states its layout

A scan's file records its layout (`PRAGMA user_version`). A rebuild does not resume a file of another layout: it starts over, as it does with a file that will not read. Every file an earlier build wrote is of another layout, since those said only which blob holds a record.

## Consequences

- `rebuild-rate 4000 10 percent=1` takes 1.53 and 1.56 s, where it took 6.11 and 6.50. The walk costs 307 and 308 µs a version, where it cost 1 358 and 1 449, and makes 1 498 ranged reads where it made 10 159. At 40 000 files the pass takes 14.18 s, where it took 361.69. The walk costs 297 µs a version, where it cost 8 272, and the pass runs at 6 381 records/s, where it ran at 250 ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).
- A version in that shape still costs five or six times what it costs when every file changes. The walk reads again, and records again, every unchanged file's manifest in a folder that changed: 20 864 manifests for 4 360 versions at 4 000 files, as counted on the build before. Which manifests it reads is not changed here.
- With every file changed, measured back to back with the build before:
  - at 4 000 files the two are within their spread. The metadata footers take a tenth of a second longer, because each record's row in the scan's file holds its place.
  - At 80 000 files the pass takes 129.24 s where it took 136.91, and the walk costs 115 µs a version where it cost 124. A metadata record costs 15 µs where it cost 14. Scale M at these costs is 0.79 hours. That is one run of each build.
- A record's row in the scan's file names its blob by a number where it held the blob's sixteen-byte identity, and holds the record's place beside it.
- The walk records a piece's files before it walks its subfolders, where it took the piece's entries in the order the piece names them. Each folder is still recorded before anything beneath it, which is the order the catalogue's readers rely on ([ADR-0207 Amendment 1](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md#amendment-1-2026-12--a-walk-records-each-folder-as-it-reaches-it)).
- While it reads a piece's manifests, the walk holds where each lies: an entry and a number a file, beside the piece it holds already.
- A rebuild cut short by the build before this one starts over rather than resuming.

## Alternatives considered

- **Hold more footers.** A footer's table can reach 16 MiB decoded, so a bound worth having would hold a great deal. Each footer opened would still cost three reads and decode a table the scan has already decoded.
- **Frame a blob by reading its envelope** (`BlobReader.OpenFramingAsync`). That costs one small read for each blob framed. The envelope the scan kept is at most 168 bytes a blob, and the walk then reads nothing but records.
- **Frame a blob from its key generation alone, as a restore does** ([ADR-0167](0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md)). That reads only records of format 3 or later. A repository may hold older blobs, and the envelope serves every format.
- **Keep only a record's offset and lengths.** The header would then be checked against fewer of the entry's fields. The cipher and the plaintext's hash would still catch a record that is not the one wanted, but a rebuild should check a record as fully as it did before.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. The scan keeps each metadata record's entry and each metadata blob's length and envelope, and states its file's layout. The walk frames a blob from what the scan kept, holding sixteen, and reads a piece's file manifests a blob at a time. Set in `Repository.Catalogue/Forensic/ForensicScan`, `Repository.Catalogue/Forensic/ForensicRebuilder` and `Repository.Catalogue/Forensic/HeldFramings`, held by `Repository.Tests/ForensicFoundRecordTests`, `Repository.Tests/HeldFramingsTests`, `Repository.Tests/ForensicResumeTests` and `Repository.Tests/CataloguePreparedCommandTests`. |
| 2026-12 | Accepted (noted) | Since [ADR-0215](0215-a-forensic-walk-reads-each-file-version-once.md) the walk reads each version once, so in the three incremental snapshots it no longer returns to a blob it has left, and holding one framing frames each blob once there: the test holds that it records what holding sixteen does, and `Repository.Tests/HeldFramingsTests` holds which framing is let go of. The scan's file is at layout 2. |
| 2026-12 | Accepted (noted) | Where the scan found each record is noted in the order the footers are read and put in identifier order as the walk begins, an object two blobs name still read from the first ([ADR-0219](0219-a-forensic-scan-notes-what-it-found-unsorted.md)). Set in `Repository.Catalogue/Forensic/ForensicScan`, held by `Repository.Tests/ForensicFoundTests`. |
