# ADR-0201 — A snapshot's bookkeeping waits in its spool, not in memory

**Status:** Accepted
**Date:** 2026-11
**Requirements:** NFR-PERF-001, FR-ARCH-002, FR-MAN-008
**Related:** [ADR-0029](0029-pipeline-and-service-concurrency.md), [Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores), [02 §3.4](../architecture/02-repository-format.md#34-capture-algorithm), [07 — Index](../../specifications/repository-format/07-index.md)

**Built:**
- The spill: `Repository/RecordTableSpill`, a session's file of the record
  tables of the blobs it has uploaded, opened exclusively in its spool and
  deleted when it closes.
- The session: `Repository/ArchiveSession` writes each uploaded blob's table
  to its spill, and its `ArchivedBlob` reads it back from there; the spill is
  the last thing the session disposes. `Repository/FileArchiver`, whose
  single-file result outlives its session, reads its tables back first.
- Publication: `Repository/IndexDeltaBudget` cuts deltas as it reads blobs,
  and `Repository/PublicationOrchestrator` projects each blob's entries as the
  cut reaches it.
- The tests: `Repository.Tests/SessionRetentionTests`,
  `Repository.Tests/SpilledRecordTableTests` and
  `Repository.Tests/IndexDeltaBudgetTests`, with
  `Repository.Tests/DeltaSplitPublicationTests` reading a tree's tables from
  its blobs' footers.
- The written set ([Amendment 1](#amendment-1-2026-11--the-written-set-waits-in-the-spool)):
  `Repository/WrittenSet`, which keeps the claims and the records of blobs not
  yet uploaded in memory and the rest in `Repository.Catalogue/SpooledObjectSet`,
  an SQLite table beside the spill; held by `Repository.Tests/WrittenSetTests`
  and `Repository.Tests/SessionRetentionTests`.
- The files' references ([Amendment 2](#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool)):
  `Repository/ArchiveSession` writes each captured file's segment references
  to the same spill once the file's manifest is written and lets its content
  ids go, and `Repository/SnapshotPublication` keeps the file's result with
  its references there; held by `Repository.Tests/SpilledReferenceTests` and
  `Repository.Tests/SessionRetentionTests`.
  > **Amended 2026-11-28 ([Amendment 4](#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool)).** The walk keeps no file's
  > result now. A file's references are read into the captured files' log
  > once its manifest is written, and the spill after the manifest is gone.
- A file's references as it is archived ([Amendment 3](#amendment-3-2026-11-28--a-files-references-wait-in-the-spool-as-it-is-archived)):
  `Repository/SpooledList` holds a chunk of a file's references and content
  ids in memory and the rest in the spill, which `Repository/RecordTableSpill`
  now holds content ids in too; `Repository/ArchiveSession` archives every
  file into it, and `Repository/FileArchiver` copies a single file's lists
  out. Held by `Repository.Tests/SpooledReferencesTests` and
  `Repository.Tests/SessionRetentionTests`.
- Each captured file's catalogue facts ([Amendment 4](#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool)):
  CapturedFileLog, a log beside the spill. The walk in
  `Repository/SnapshotPublication` writes each version it creates to it, and
  the catalogue's projection reads it back. `Repository/ManifestBuilder`
  spills its metadata blobs' record tables through `Repository/ArchiveSession`.
  The published tree snapshot counts its files rather than listing them. Held
  by CapturedFileLogTests and
  `Repository.Tests/SessionRetentionTests`.
  > **Amended 2026-12-11 ([ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md)).** The log and its
  > tests are gone. The walk hands each version it creates to
  > `Repository/VersionWriter`, which records it in the live catalogue beside
  > the walk with at most 4 096 versions and 65 536 objects waiting, so the
  > projection has nothing of the files to read back. Held by
  > `Repository.Tests/VersionWriterTests` and
  > `Repository.Tests/VersionsBesideTheWalkTests`.
- The walk's hints and folders ([Amendment 5](#amendment-5-2026-11-28--a-tree-snapshots-walk-keeps-its-hints-and-folders-in-the-spool)):
  `Repository.Catalogue/SpooledHintSet` keeps the source-identity hints a
  snapshot owes, and `Repository/CapturedFolderLog` each folder's entries,
  both beside the spill. `Repository/SnapshotPublication`'s walk claims and
  appends to them, and `Repository/ManifestBuilder` writes the hint packs from
  them in order. Held by `Repository.Tests/SpooledHintSetTests`,
  `Repository.Tests/CapturedFolderLogTests` and
  `Repository.Tests/SessionRetentionTests`.
- A file's holes ([Amendment 6](#amendment-6-2026-11-28--a-files-holes-are-found-as-the-archive-reaches-them)):
  `Filesystem/ScanModel` gives them as an enumeration, which
  `Filesystem.Local/SparseProbe` finds in the file as it is enumerated.
  `Repository/ArchiveSession` asks for each as it reaches the one before and
  keeps them as it keeps a file's references, in `Repository/SpooledList` and
  `Repository/RecordTableSpill`; `Repository/ArchiveResult` carries them to
  the manifest. Held by `Filesystem.Tests/ScannedHolesTests`,
  `Repository.Tests/SpooledHolesTests`, `Repository.Tests/LocalTreeBackupTests`
  and `Repository.Tests/SessionRetentionTests`.
- The walk's trees and their access times ([Amendment 7](#amendment-7-2026-11-28--a-tree-snapshots-walk-keeps-its-trees-and-their-access-times-in-the-spool)):
  `Repository/ArchiveSession` makes the two lists, a chunk of each in memory
  and the rest in `Repository/RecordTableSpill`; `Repository/SnapshotPublication`'s
  walk adds to them and the catalogue reads them back as it records them.
  Held by `Repository.Tests/SpooledWalkTests` and
  `Repository.Tests/SessionRetentionTests`.

  > **Amended 2026-11-29 ([ADR-0204](0204-a-snapshots-structure-names-only-its-own-records.md)).** The walk keeps
  > its access times alone. A snapshot's structure names no tree, so there is
  > no list of them to keep.
- A folder taken as the snapshot before held it ([Amendment 8](#amendment-8-2026-11-28--a-folder-taken-as-the-snapshot-before-held-it-waits-in-a-spool)):
  `Repository.Catalogue/Catalogue` reads the folder into a sink as it reads
  it, and `Repository/FolderReuse` writes it to a `Repository/ReusedFolderSpool`
  of the run's and keeps where it starts; `Repository/SnapshotPublication`'s
  walk takes it from there. Held by `Repository.Tests/ReusedFolderSpoolTests`,
  `Repository.Tests/FolderReuseTests` and
  `Repository.Tests/SessionRetentionTests`.

## Context

A snapshot runs in one archive session, and the session keeps a little for
every record it stores and every segment it reads until the snapshot
publishes. Over 32 GiB of unique content the memory gate measured the live
set growing by about 0.4 to 0.6 MiB per GiB, which [Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
recorded and put to the maintainer. A heap dump partway through a 16 GiB
run, 10,440 stored records in, says where it goes:

| Held | Bytes | Per stored record | Until |
|---|---|---|---|
| The session's written set: one node a record, and its buckets | 959 KB | about 92 | the session ends |
| The record tables of the blobs uploaded: one array a blob | 926 KB | about 89 | the session ends |
| Each file's segment references and content ids | 1.31 MB | about 125 a segment | publication, because `PublishedFileVersion` keeps each file's `ArchiveResult` for the catalogue |

None of it is a leak, since publication reads every byte of it. But all of it
grows with what one snapshot stores. At 2 TiB it would be on the order of a
gigabyte, past NFR-PERF-001's 256 MB for the file and its 1 GB for the agent.
Publication made a second copy besides: it projected every blob's table into
one list of index entries before it cut a single delta.

The maintainer chose the direction: spill to the spool. The spool is on disk
already, private to the installation, and sized for blobs.

## Decisions

### 1. A blob's record table waits in the session's spool

When a data blob has been uploaded, its record table is written to the
session's spill and dropped from memory. What the session keeps for the blob
is its identity, digest, Merkle root, record count and length, and the
position of its table in the spill. Reading the table reads it back from
there, whole, one positional read.

The spill is fixed-width, 61 bytes an entry, and written once per blob, so a
table is a position and a count. A snapshot of two million records keeps
about 120 MB of it on the spool's volume, beside the blobs that volume
already holds.

### 2. Publication streams the tables

Deltas are cut at blob boundaries under the delta budget, as before (07 §2,
FR-MAN-008). The cut now reads blobs as it goes and hands each delta out as
soon as the next blob would not fit it, and each blob's entries are projected
from its table as the cut reaches it. So publication holds one delta's
entries and one blob's table at a time, rather than the snapshot's. The cut
is the same one: `Split` is `SplitAsItGoes` taken whole.

### 3. The written set keeps only what is in flight

> **Amended 2026-11 ([Amendment 1](#amendment-1-2026-11--the-written-set-waits-in-the-spool)).** Built, and without the
> in-memory filter this decision proposed: a lookup in the spooled set costs
> microseconds, so a filter in front of it would save nothing a segment
> notices.

The written set settles which of two concurrent duplicates is written
(ADR-0029 §1), and remembers every record the session has stored so that a
later duplicate is reused. Only the claims still in flight need memory. The
rest can live in the spool, behind an in-memory filter that lets a lookup
which misses skip the disk.

### 4. Files' references and content ids *(not yet decided in detail)*

> **Amended 2026-11 ([Amendment 2](#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool)).** Built, in
> the session's spill beside the record tables. The catalogue reads the
> references in the shape it always did, a list per file, read back from the
> spill rather than held. The content ids are not spilled but let go, because
> nothing reads them once the manifest is written. What a file being archived
> holds of its own references is outside this decision, and stays open under
> Q24.

What the catalogue projects at the end of a snapshot is each file's segment
references and content ids. These can wait in the spool too once the file's
manifest is written. That is the same direction, and it needs its own
amendment, because the catalogue reads them in a different shape.

### 5. What a spill is, and how long it lives

A spill is the session's alone. It is opened exclusively and deleted when it
closes, and the session closes it last, after the upload workers that append
to it have stopped. So a blob's table is readable while its session runs,
and not after.

The single-file archive's result outlives its session. It reads its tables
back into memory before the session ends, because a single file's tables are
that file's to hold. A tree snapshot's published blobs keep their counts and
lengths. Their tables are in their footers, and asking a spilled table after
its session ends says so by name.

A session that dies cannot delete its spill. So the first spill each session
makes removes every spill its spool holds that no live session has open:
holding one exclusively is what makes "no live session" observable on every
platform. A spill holds object identifiers and positions, which name content
without revealing it, so one left until the next session leaks nothing.

## Consequences

- What a session keeps per stored record fell from 160.6 bytes to 78.0 to
  78.5, measured by `SessionRetentionTests` over a hundred thousand
  one-record files. The rest is the written set's, which decision 3
  addresses.
  > **Amended 2026-11 ([Amendment 1](#amendment-1-2026-11--the-written-set-waits-in-the-spool)).** With decision 3
  > built it is 1.7 bytes.
  > **Amended 2026-11 ([Amendment 2](#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool)).** And what a tree
  > snapshot keeps for each segment its files reference fell from 84 bytes to
  > 3.8.
  > **Corrected 2026-11-28 ([Amendment 2](#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool)).** Read once the
  > publication's own frames have unwound, it fell from 81.0 bytes to 1.0.
- Publication reads the spill once, sequentially, in the order the blobs were
  uploaded. The disk traffic is 61 bytes a record written once and read once.
- The format is unchanged. Nothing durable is written differently, and a
  crashed session's spill is removed by the next.
- A caller that read a tree snapshot's content blobs' tables after
  publication now reads their footers. One test did; no production code did.

## Alternatives considered

- **Publish deltas as the snapshot goes.** This would bound the tables
  without the disk, but it makes deltas visible before their snapshot, and
  the collector would have to protect objects that no published snapshot
  names yet. Q24 put it to the maintainer, who chose the spool.
- **State the cost instead.** Amending the requirements to a per-object cost
  is honest about what was built, but it leaves a 2 TiB file at a gigabyte.
- **Trim the in-memory tables.** A table's array is about 45% list headroom,
  and trimming it would halve what decision 1 removes entirely.

## Amendment 1 (2026-11) — the written set waits in the spool

Decision 3 is built. `Repository/WrittenSet` is the session's written set. It
keeps in memory the claims still in flight and the records whose blob has not
yet uploaded. When a blob uploads, its records go into
`Repository.Catalogue/SpooledObjectSet` and leave memory. That is one SQLite
table, keyed by object identifier, in a file beside the session's spill and
named for it: `record-tables-<id>.written`.

**No filter.** The decision proposed an in-memory filter in front of the
spooled set, so that a lookup which misses would skip the disk. A lookup is a
point read of an SQLite key through a fixed page cache, which costs
microseconds, while a segment takes milliseconds to prepare. So a filter would
cost memory, about a byte per record, to save time nobody would see.
`Repository.Tests/SessionRetentionTests` runs a hundred thousand files, a claim
and a lookup each, in the same five seconds with the set spooled as with it in
memory.

**The race.** A record leaves memory only once it is in the spooled set, and a
claim looks in the spooled set again after taking its place in memory. A claim
can find the record in neither place, because the record moved between its two
looks. That claim takes the place the record left, sees the record in the
spooled set on its second look, and is undone rather than written. Only a
concurrent run reaches this. The tests hold the common case: a duplicate of a
record whose blob has uploaded is reused, not written again
(`Repository.Tests/WrittenSetTests`).

**What it is on disk.** The spooled set keeps no journal and never waits on a
flush, because nothing in it outlives its session. It holds its lock
exclusively for as long as it is open. The session creates it after its spill
and deletes it first, so a set beside a spill belongs to the spill's session.
A set with no spill beside it belongs to a session that is gone, and the first
spill each session makes removes both.

**What it costs.** What a session keeps per stored record fell from 78 bytes
to 1.7, measured by `Repository.Tests/SessionRetentionTests`, whose bound is
now 16. The rest is each blob's own identity, shared by every record in it.
The spooled set's pages, a mebibyte of them at most, are native memory. The
heap measurement does not see them, and they do not grow with the set. On
disk the set is about 32 bytes a record plus its B-tree, beside the spill's
61.

## Amendment 2 (2026-11) — a tree snapshot's files' references wait in the spool

Decision 4 is built. When a tree snapshot has written a captured file's
manifest, `Repository/ArchiveSession` writes the file's segment references to
the session's spill, and the file's result keeps their position and count.
That is the same spill as the record tables, 48 bytes a reference: the object
id and the logical offset and length. So it shares the spill's exclusive hold,
its deletion when the session ends, and the next session's removal of what a
crashed one left.

**The content ids are let go, not spilled.** The decision named them with the
references, and the first build wrote them to the spill too. But nothing reads
a captured file's content ids once its manifest is written: the catalogue
records object ids, and comparing against a prior version reads the prior
version's, not this one's. Mutation testing showed it, since no test could
tell a content id written wrongly from one written right. So the file's result
keeps only how many there were.

**What the catalogue reads.** The catalogue's projection at the end of the
snapshot runs inside the session, and reads each file's references back as it
records the file: one positional read a file. Nothing else reads them while
the session runs. Every other part of a file's result stays in memory,
because the snapshot's progress and its summary read them: its length, its
blobs, its whole-file hash, and how many segments and content ids it has.

**After the session.** The published snapshot outlives its session. Asking one
of its files for its references then says to read the file's manifest, which
declares the same references. Asking for its content ids, then or before, says
that they were let go once the manifest was written, and that content ids are
never written anywhere durable, which 02 §2 requires, so nothing else holds
them. A single file's archive is unchanged: its result is the caller's to
hold, and it carries both in memory.

> **Amended 2026-11-28 ([Amendment 4](#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool)).** A published tree snapshot no
> longer lists its files, so no caller holds a file's result after the
> session. The walk reads a file's references into the captured files' log
> once its manifest is written and keeps nothing of it, so this spill after
> the manifest, and its answers after the session, are gone.

**What it costs.** `Repository.Tests/SessionRetentionTests` measures what a tree
snapshot's published result holds over eight files of 1,024 segments each.
That is 3.8 bytes a segment, where it was 84.0. The rest is each file's own
result, shared by its segments. On disk it is 48 bytes a segment, beside the
record tables' 61 a record. `Repository.Tests/SpilledReferenceTests` holds that
damage to a snapshot's content blobs still reaches every file that needs
them, so the catalogue still learns what each version is made of.

> **Corrected 2026-11-28.** Those two figures were read while the
> publication's own frames were still on the thread beneath the test. The
> publication's last step had run the test's code on, and its frames still
> held what it used, its index entries and source-identity hints among them,
> so the reading counted those as the result's. The test now waits for that
> thread to unwind before it reads. Read that way it is 1.0 byte a segment,
> where it was 81.0.

**What it leaves.** Two costs still grow with what a snapshot holds, and
[Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
stays open for them:
- A file holds its own references and content ids while it is archived, and
  its manifest is built from them whole. That is about 80 bytes a segment of
  the one file, released when its manifest is written. A single 2 TiB file
  still costs on that order, about 160 MB at 1 MiB segments.
  > **Amended 2026-11-28 ([Amendment 3](#amendment-3-2026-11-28--a-files-references-wait-in-the-spool-as-it-is-archived)).**
  > A file's references and content ids now wait in the spool as it is
  > archived, a chunk at a time, and its manifest, or its reference runs, are
  > made from them read back in order. A file of any size costs a session one
  > chunk of them.
- Each captured file's own result stays in memory until the snapshot
  publishes, for the catalogue: its path and name, its identity, its digests
  and its result, and its manifest's entry in the metadata blobs' tables. Over
  20,000 one-segment files the published result holds about 1.2 KB a file,
  which grows with how many files a snapshot captures, not what they hold:
  around 1.2 GB at a million files. The walk holds a little more besides, for
  the source-identity hints and the folders, which that figure leaves out.
  > **Corrected 2026-11-28.** Read once the publication's frames have
  > unwound, as above, the published result holds 652 bytes a file, where it
  > held 1,004 before this amendment: around 650 MB at a million files.

  > **Amended 2026-11-28 ([Amendment 4](#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool)).** Each captured file's
  > catalogue facts now wait in the spool, and the published result counts the
  > files rather than listing them: 0.6 bytes a file.

## Amendment 3 (2026-11-28) — a file's references wait in the spool as it is archived

Amendment 2 left a file's own references and content ids in memory while it is
archived, about 80 bytes a segment of that file. That mattered less while a
file too large for one manifest could not be backed up at all. Since
[ADR-0202](0202-format-8-a-large-files-references-are-written-in-runs.md)'s
writer, a file of any size is backed up at format 8, so the file's archive was
what still grew with it: about 160 MB for a 2 TiB file at 1 MiB segments,
which FR-ARCH-002's bound on such a file does not allow.

**A chunk in memory, the rest in the spill.** A session now archives each file
into `Repository/SpooledList`, one for its references and one for its content
ids, on both the dense and the sparse paths. Each holds at most
`ArchiveSession.ReferencesHeldPerFile`, 65,536, in memory, about 5 MB for the
two. Each chunk that fills is appended to the session's spill, the same spill
as the record tables and Amendment 2's references, and kept as a position and
a count. A new list is started after each spill rather than the old one
cleared, since a cleared list keeps its capacity.

**Read back in order.** A list read in order reads the spill a chunk at a time,
so walking a file of any size holds one chunk. The manifest is encoded from it
that way. ADR-0202's cut makes reference runs from it that way too, so a large
file costs one chunk of its references and one run while its runs are written.
The manifest codec's check that references ascend, and the cut, walk the list
rather than index it, since an indexed read past the chunk in memory is a read
of the spill. When the file's manifest is written, Amendment 2's spill writes
only the chunk still held.

> **Amended 2026-11-28 ([Amendment 4](#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool)).** That spill is gone. Once the
> manifest is written the file's references are read, in order, into the
> captured files' log, and the chunk still held goes with the file's result.

**Content ids are spilled this time.** Amendment 2 let a captured file's content
ids go once its manifest was written, since nothing reads them after. While
the file is archived they are still the file's result, and a single file's
archive returns them for comparing a later version against. So they wait in
the spill beside the references, 32 bytes each. Once the session has ended,
reading one says that content ids are never durable, which 02 §2 requires.
`Repository.Tests/SpooledReferencesTests` reads both back, in order and by
index, across every chunk's edge.

**A single file's archive.** `Repository/FileArchiver` returns a result that
outlives its session. It copies the file's references and content ids out of
the spill before the session ends, as it already copies record tables, so a
single file holds its own lists as before.

**What it costs.** `Repository.Tests/SessionRetentionTests` archives a file of
262,244 one-byte segments and measures what its result holds: 0.04 bytes a
segment, where it was 159.9. That is about 11.7 KB, the hundred entries of the
chunk still held and the chunks' handles, where it was 42 MB of list arrays.
On disk it is 80 bytes a segment, written once.

**What it leaves.** A file's holes are still given by the scanner as one list,
so a file of millions of holes holds them in memory as it is captured. And each
captured file's own result stays in memory until the snapshot publishes, as
Amendment 2 says; [Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
stays open for both.

> **Amended 2026-11-28 ([Amendment 4](#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool)).** Each captured file's result
> no longer stays: its catalogue facts wait in the spool. The holes stay with
> Q24.

> **Amended 2026-11-28 ([Amendment 6](#amendment-6-2026-11-28--a-files-holes-are-found-as-the-archive-reaches-them)).** Nor are the holes one list
> now. The scanner finds them as the archive asks for them, and the archive
> keeps them as it keeps the file's references.

## Amendment 4 (2026-11-28) — each captured file's catalogue facts wait in the spool

Amendment 2 left each captured file's own result in memory until the snapshot
published: its path and name, its identity, its digests, its archive's
handles, and its manifest's entry in a metadata blob's record table. That was
652 bytes a file over 20,000 one-segment files, around 650 MB at a million,
and it grows with how many files a snapshot captures. The maintainer chose to
spill each file's catalogue facts, and to have the published snapshot count
its files rather than list them ([Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)).

**The result counts its files.** A published tree snapshot states how many
files the run published a version of, how many of them it took unchanged, and
the bytes it archived. Those counts are all that was read outside the engine,
by the service's run detail, the command line's history and report, and the
publication's log record, and those now read the counts. A test that inspects
what a snapshot captured reads its trees and manifests, or the catalogue.

> **Amended 2026-12-11 ([ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md)).** What follows
> under this heading no longer holds. The walk hands each version it created to
> a writer beside it, which records the version in the live catalogue through
> a connection of its own. What waits for the writer is bounded by 4 096
> versions and 65 536 objects of their contents, so it does not grow with the
> files a snapshot captures, and the log is gone.

**What the catalogue records waits in the spool.** As the walk publishes each
version it created, it writes to `Repository/CapturedFileLog` what the
catalogue records of it. The log is a file beside the session's spill and
named for it. Each entry holds:
- the version's length, identity, modification time, alternate streams and
  metadata digest;
- the objects it needs: the segments it archived or inherited, the runs it was
  written in, and its streams' content;
- for a version restated from a manifest that lists runs, the version whose
  contents it shares instead.

The objects go in blocks of 1,024, so a version of any size is written as its
references are read back from the spill, without being counted first. Nothing
of the file is kept after that.

What is not written:
- A version taken unchanged, since an earlier snapshot created it and it
  already has its rows.
- Anything at all when there is no catalogue to read it.

The catalogue's projection reads the log back once, in order. The log shares
the spill's life: opened exclusively, deleted on close, and, with no spill
beside it, removed by the next session that spills.

**Metadata blobs' tables too.** A tree snapshot's metadata blobs hold an entry
in their record tables for every manifest, one a file.
`Repository/ManifestBuilder` now spills each table through the session, as the
session does a data blob's, and the session is opened first so that it can.

**What goes.** Amendment 2 spilled a file's references once its manifest was
written, and let its content ids go, so that the result the walk kept held
neither. Nothing keeps that result now. The spill goes, and with it the answer
a tree file's result gave once its session had ended. A single file's archive
is unchanged.

**What it costs.** `Repository.Tests/SessionRetentionTests` publishes 20,000
files of 64 bytes and measures what the published result keeps:
- 0.6 bytes a file, where it was 995.6;
- over its eight files of 1,024 segments, 0.4 bytes a referenced segment,
  where it was 1.0.

On disk a version costs about 130 bytes and 32 for each object it needs,
written once and read once.

**What it leaves.** The measurement sees what the published result keeps,
not what the walk holds while it runs. Until the snapshot publishes, the walk
still holds something for each file, and that grows with how many files a
snapshot captures. Among it:
- each folder's entries, for the catalogue's folders;
- the source-identity hint of each version it creates, for the hint packs.

A probe of the walk, outside the suite, read about 390 bytes a file held as
the walk ran over 40,000 files of 64 bytes. Some 70 of those were its test
source's record of what it opened, and most of the rest is not yet traced. A
file's holes are still given by the scanner as one list. Q24 stays open for
these.

> **Amended 2026-11-28 ([Amendment 5](#amendment-5-2026-11-28--a-tree-snapshots-walk-keeps-its-hints-and-folders-in-the-spool)).** Traced and built: the rest
> was the two things this names. Both wait in the spool now, and the walk
> holds nothing that grows with its files. The holes stay with Q24.

> **Amended 2026-11-28 ([Amendment 6](#amendment-6-2026-11-28--a-files-holes-are-found-as-the-archive-reaches-them)).** The holes are built too: the
> scanner finds them as the archive asks for them, and the archive keeps them
> as it keeps the file's references.

## Amendment 5 (2026-11-28) — a tree snapshot's walk keeps its hints and folders in the spool

Amendment 4 measured what a tree snapshot's published result keeps per file,
not what its walk holds while it runs. The walk held two things for every
file until the snapshot published: the source-identity hint of each version
it created, in a dictionary by source key, for the hint packs (06 §11.5); and
each folder's entries, as catalogue entries in a list by folder, for the
catalogue's folders (ADR-0151).

**How it is measured.** `Repository.Tests/SessionRetentionTests` walks 20,000
files of 64 bytes, in folders of a hundred. It reads the heap through the
job's pause gate, which the walk asks between scan events, a quarter of the
way through the walk's files and again three quarters of the way. What grows
between the two readings, over the files walked between them, is what the
walk holds per file. What it takes once, whatever its size, has been taken
by the first reading:
- the session's spool buffers;
- the walk's first reflection and code;
- a few large arrays.

A reading from the intent's publication to the scan's end counted those as
each file's, tens of bytes over 20,000 files. Heap dumps at the two points
showed nothing of the walk's that grew with its files. The test source does
not record the paths it opens for this measurement, since that record is its
own, one path a file.

**Hints.** `Repository.Catalogue/SpooledHintSet` is an SQLite table beside the
spill, keyed by source key, like the written set's table. A claim waits in a
batch of 1,024 and is written in one transaction with the rest. A key claimed
again keeps its version only if the claim names the same one, and otherwise
names none, which is the rule the dictionary kept: a hardlink group's two
names answer nothing. The publication reads the keys back in ascending order,
the order a pack holds them in. `Repository/ManifestBuilder` writes the packs
as it reads, one pack held at a time, and refuses a key out of order or named
twice.

**Folders.** `Repository/CapturedFolderLog` is a log beside the spill. The
walk writes each folder to it as it closes the folder, or takes it as the
snapshot before held it (ADR-0186). Each folder is its head tree, then its
entries in blocks of 256, each a kind, an object and a name. The catalogue's
projection reads them back once, in order, and reads past any entries it does
not read, as for a folder it already holds. Nothing is written when there is
no catalogue.

Both are opened by the session when first needed, closed with it, and removed
with an abandoned spill, as the captured files' log is.

**What it costs.** The walk held 214.9 bytes for each file it walked. It now
holds nothing that grows with them: the reading is -27.0 bytes a file, the
heap a little smaller at the second reading than the first, as a large array
the first caught is let go. On disk a hint costs its key and version, and a
folder's entry its name and 36 bytes.

**What it leaves.** For each folder, the walk still keeps its trees'
identifiers, for the catalogue's record of what the snapshot is made of, and
the access time its head tree states. Those are tens of bytes a folder,
which grows with folders, not with what is in them. A file's holes are still
given by the scanner as one list. [Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
stays open for the holes.

> **Amended 2026-11-28 ([Amendment 6](#amendment-6-2026-11-28--a-files-holes-are-found-as-the-archive-reaches-them)).** The holes are no longer one
> list. Q24 stays open for the folders alone.

> **Amended 2026-11-28 ([Amendment 7](#amendment-7-2026-11-28--a-tree-snapshots-walk-keeps-its-trees-and-their-access-times-in-the-spool)).** The folders' trees and access
> times wait in the spool too.

## Amendment 6 (2026-11-28) — a file's holes are found as the archive reaches them

Amendment 5 left one cost of a capture that grows with what it captures: a
file's holes. The local scanner found every hole of a file when it named the
file, a pair of seeks a hole, and kept them in the file's scan entry as a
list. The archive checked the list whole before it read a byte, and the
manifest took it again once the file was archived. So the list lived, whole,
from the scan to the file's manifest, 16 bytes a hole, and a disk image of
millions of holes held them all. The scanner built it on the counting pass
too, which reads no content, and for every file it named, changed or not.

**The scanner.** A scan entry's holes are an enumeration now, not a list
(`Filesystem/ScanModel`). The local source's `Filesystem.Local/SparseProbe`
finds them in the file as they are enumerated, opening it by its path as the
scan did, and from the file's start again each time. An online-only file's
are still none, so nothing opens it to look. The archive asks for them while
the walk handles the file's entry, as the scan's probe ran then, so they
describe the file the archive reads. The counting pass asks for none.

**The archive.** `Repository/ArchiveSession`'s sparse archive asks for each
hole once it has reached the one before, and holds each to the scanner's
contract as it comes: some length, after the one before, inside the file. One
that breaks it sends the file back to be archived dense from its start, as a
malformed list always did; what the attempt stored by then is referenced by
nothing, and a collection takes it. A file whose first answer is none is
archived dense, through the staged pipeline (ADR-0029), so
`Repository/SnapshotPublication` hands every file it can seek in to the sparse
archive and no longer asks first whether it has a hole. A file's holes are
found once, as it is archived, and a file the walk does not archive is never
probed. The holes the archive reads past wait as the file's references do
(Amendment 3): a chunk of 65,536 in memory and the rest in the spill, which
`Repository/RecordTableSpill` holds holes in too, 16 bytes each.
`Repository/ArchiveResult` carries them, and the manifest's holes are the
archive's, not the scan's. Read after the session has ended, a spilled hole
is refused, naming the manifest as where to read it.

**How it is measured.** `Filesystem.Tests/ScannedHolesTests` writes a real
sparse file of 8,192 holes, scans its folder with the local source, and reads
the heap with the file's entry held and again once it is let go, the least of
three releases. The file's allocated size, from an oracle apart from the
scanner's probe, says whether the filesystem kept the holes: where it did they
must be found, and the test is inconclusive only where it did not.
`Repository.Tests/SessionRetentionTests`' reading of a file's archive, a hole
after each of 262,244 segments, now counts the holes its result keeps.
`Repository.Tests/SpooledHolesTests` reads the holes back in order and by
index across each chunk's edge, finds a hole out of order, past the file or of
no length as it comes, and has a file with none archived dense, its length
what it read. `Repository.Tests/LocalTreeBackupTests` backs up
a real sparse file through the local source and restores it byte for byte,
its holes in the manifest.

**What it costs.** A scanned entry kept 16.1 bytes for each hole of its file.
It now keeps 0.1, the entry's own few hundred bytes spread over its file's
holes. A file's archive keeps 0.05 bytes a segment with a hole after each,
where Amendment 3 read 0.04 with its holes the caller's. On disk a spilled
hole is 16 bytes.

**What it leaves.** A file's holes are no longer one list anywhere in a
capture. What stays is the walk's for each folder: its trees' identifiers and
the access time its head tree states, tens of bytes a folder (Amendment 5).
[Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
stays open for those alone.

> **Amended 2026-11-28 ([Amendment 7](#amendment-7-2026-11-28--a-tree-snapshots-walk-keeps-its-trees-and-their-access-times-in-the-spool)).** Those wait in the spool too.
> Q24 stays open for a folder taken as the snapshot before held it, which is
> read whole and kept.

## Amendment 7 (2026-11-28) — a tree snapshot's walk keeps its trees and their access times in the spool

Amendment 6 left the walk keeping two things for every folder until the
snapshot published. One was the identifier of every tree it wrote: each
folder's head and its continuations, and every tree of a folder taken as the
snapshot before held it. They are for the catalogue's record of what the
snapshot is made of. The other was the access time each head tree states, for
the catalogue's folder times (ADR-0153). Both were lists in memory.

**The lists.** `Repository/ArchiveSession` makes both as it makes a file's
references (Amendment 3): a `Repository/SpooledList` holding a chunk in memory
and each full chunk in the spill. `Repository/RecordTableSpill` holds tree
identifiers too, 32 bytes each, and access times, a tree's identifier and 8
bytes. Their chunk is 1,024 trees, not a file's 65,536, because a walk writes
a tree a folder. What stays of a spilled chunk is its place in the spill, a
few dozen bytes for a thousand folders. Read after the session has ended, a
spilled one is refused, naming the snapshot's trees from its root as where to
look. `Repository/SnapshotPublication`'s walk makes them only where there is a
catalogue to record them, as it does its folders' log.

**The catalogue reads them back** as it records them. A snapshot's structure
is its own record, its policy and its error manifest where it has one, then
the walk's trees, enumerated into the one transaction that records them. The
access times are read the same way, so neither is one list at publication
either. The tree chain writer reports each manifest it appends to a callback
rather than into a collection, so the walk hands it the list's add.

> **Amended 2026-11-29 ([ADR-0204](0204-a-snapshots-structure-names-only-its-own-records.md)).** The walk keeps
> no list of its trees. A snapshot's structure is its own record, its policy
> and its error manifest where it has one, and the catalogue reaches its trees
> from its root. What the walk keeps of its trees is each continuation of a
> folder written as a chain, under the chain's head, for the catalogue's
> record of them. A chain is written only past the shard budget of 15 MiB, so
> that is 64 bytes for each 15 MiB of a folder's tree manifest, in memory.
> The access times wait in the spool as above, and
> `Repository.Tests/SpooledWalkTests` reads them back alone. The snapshot it
> backs up names its three own records as what it is made of.

**How it is measured.** `Repository.Tests/SessionRetentionTests` walks 20,000
folders of a file each, in folders of a hundred, each stating when it was
last read. It reads the heap through the job's pause gate a quarter and three
quarters of the way through the files the walk opens, as Amendment 5's
reading of files does. The test source keeps no record of the folders it
lists, which was its own, a path a folder. Where the suite's open blobs of
256 KiB stand at the two readings moves the reading by some twenty bytes a
folder. So it holds the walk to nothing like what it held, though not to the
last list: `Repository.Tests/SpooledWalkTests` holds the chunk itself. Its
tests read both lists back in order and by index across each chunk's edge,
refuse them once the session has ended, and back up 2,051 folders, more than
two chunks. That snapshot's catalogue holds every folder's access time and,
as what the snapshot is made of, its record, policy, error manifest and every
one of its 2,074 trees.

**What it costs.** The walk held 36.5 bytes for each folder it walked, 94.7
with the test source's own record of them. It now holds nothing that grows
with them: the reading is -20.6 bytes a folder, the heap a little smaller at
the second reading than the first. On disk a tree's identifier is 32 bytes
and an access time 40.

**What it leaves.** A folder the walk takes as the snapshot before held it
(ADR-0186) is read from the catalogue whole by `Repository/FolderReuse`, every
folder below it with its entries, and kept until the walk ends. That grows
with what a run takes without walking, and it is not yet measured.
[Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
stays open for it.

> **Amended 2026-11-28 ([Amendment 8](#amendment-8-2026-11-28--a-folder-taken-as-the-snapshot-before-held-it-waits-in-a-spool)).** Measured and built: such a
> folder waits in a spool of the run's between the decision and the walk.

## Amendment 8 (2026-11-28) — a folder taken as the snapshot before held it waits in a spool

A run told what changed takes every other folder as the snapshot before held
it (ADR-0186). `Repository/FolderReuse` decides so on the counting pass,
which asks it of each folder as the walk does. As it decided, it read the
folder from the catalogue whole: every folder below it, every entry of each,
and each one's access time. It did so in one read, so that a forget on
another connection takes all of the folder or none of it (ADR-0151 §4). It
kept what it read until the walk ended, and the walk took it from there. So
a run that walks one changed folder of a large tree held the rest of the
tree's entries from the count's start to the walk's end.

**The read** is still one read at the decision, and settles as before
whether the folder is there whole and what it holds. `Repository.Catalogue/Catalogue`
reads it into a sink rather than into lists. Its rows come ordered by tree,
by SQLite in its own memory and temporary storage, so each folder's entries
come together and the read holds none of the subtree in managed memory. A
folder that turns out to have been written as a chain still ends the read
with nothing. The read that returns the subtree whole is the same read with
a sink that keeps it all.

**The spool.** `Repository/ReusedFolderSpool` is a file of the run's in its
spool directory, opened exclusively and deleted when it closes. The first a
run makes removes any no live run holds, which is what a crashed one leaves.
The session is not yet open when the count decides, so the spool is the
run's, not the session's. Each reused folder is one stretch in it: how many
folders it is, then each folder's tree, the access time it states, and its
entries, each folder written as the catalogue reaches the next. A stretch
the read abandons is let go, and the next is written over it.
`Repository/FolderReuse` keeps only each reused folder's head and where its
stretch starts. The walk's take reads the stretch back a folder at a time
into the session's spool, as it did from memory, and the run disposes the
spool once it has published: the publication the run's, and the walk the
one it makes for a folder whose listing did not come.

**How it is measured.** `Repository.Tests/SessionRetentionTests` backs up
20,000 files in folders of a hundred, with a folder beside them. It then runs
again told only that folder changed, so the run takes the whole tree
unwalked as one folder. The counting pass reads no content, so the heap is
read as each of the second run's two walks starts. What grows between is
what the decision keeps for the walk, over the 20,200 entries it takes.
`Repository.Tests/ReusedFolderSpoolTests` reads stretches back as written,
lets an abandoned one go, and removes a spool no run holds.
`Repository.Tests/FolderReuseTests` and the online-only tests require no
spool to outlive a run.

**What it costs.** The run held 104.6 bytes for each entry it took unwalked,
the same in all three releases. It now holds 2.6, the spool's own buffers
spread over the entries. On disk an entry is its name and 36 bytes, a folder
53 bytes more.

**What it leaves.** Every cost this record and Q24 have named is built and
measured, and nothing a snapshot holds grows with what it stores beyond what
its configuration bounds. The memory gate over 32 GiB of unique content
(`PerformanceTests/MemoryBoundProof`) read its live set at 62.5 MiB over its
first judged half and 63.6 MiB over its second on 2026-11-28, where it once
grew 0.4 to 0.6 MiB a GiB. That 1.1 MiB is the chunk of its one file's
references and content identifiers Amendment 3 holds, 80 bytes a segment. The
file's 26,263 segments are fewer than the 65,536 at which a chunk spills, so
the chunk grows across the whole run. It stops at the chunk, about 5 MiB
however long the file. [Q24](../open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
is closed. What processing adds over idle, 340 MiB on that run, is the
pipeline's working set and not this record's: the proof obligation for
bounded memory holds it.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-11 | Accepted | Decisions 1, 2 and 5 built, tests first: `Repository/RecordTableSpill`, `Repository/ArchiveSession`, `Repository/FileArchiver`, `Repository/IndexDeltaBudget` and `Repository/PublicationOrchestrator`, held by `Repository.Tests/SessionRetentionTests`, `Repository.Tests/SpilledRecordTableTests` and `Repository.Tests/IndexDeltaBudgetTests`. Decisions 3 and 4 are not yet built. |
| 2026-11 | Amended | [Amendment 1](#amendment-1-2026-11--the-written-set-waits-in-the-spool): decision 3 built, without the filter it proposed. `Repository/WrittenSet` keeps claims and records of blobs not yet uploaded in memory and the rest in `Repository.Catalogue/SpooledObjectSet`, beside the spill. A session keeps 1.7 bytes per stored record where it kept 78. Held by `Repository.Tests/WrittenSetTests` and `Repository.Tests/SessionRetentionTests`. Decision 4 is not yet built. |
| 2026-11 | Amended | [Amendment 2](#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool): decision 4 built. `Repository/ArchiveSession` writes a captured file's references to `Repository/RecordTableSpill` once `Repository/SnapshotPublication` has written its manifest, and lets its content ids go, which nothing reads again. A tree snapshot keeps 3.8 bytes per referenced segment where it kept 84.0. Held by `Repository.Tests/SpilledReferenceTests` and `Repository.Tests/SessionRetentionTests`. Every decision is built. A file's own references while it is archived, and each captured file's result, still grow with the snapshot (Q24). |
| 2026-11-28 | Corrected | [Amendment 2](#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool)'s measurements re-read once the publication's own frames have unwound, which `Repository.Tests/SessionRetentionTests` now waits for: 81.0 bytes per referenced segment before it and 1.0 after, where it said 84.0 and 3.8, and 652 bytes per captured file, 1,004 before it, where it said about 1.2 KB. |
| 2026-11-28 | Amended | [Amendment 3](#amendment-3-2026-11-28--a-files-references-wait-in-the-spool-as-it-is-archived): a file's references and content ids wait in the spill as it is archived, a chunk at a time. `Repository/SpooledList`, `Repository/RecordTableSpill`, `Repository/ArchiveSession` and `Repository/FileArchiver`. A file's archive keeps 0.04 bytes per segment where it kept 159.9. Held by `Repository.Tests/SpooledReferencesTests` and `Repository.Tests/SessionRetentionTests`. |
| 2026-11-28 | Amended | [Amendment 4](#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool): each captured file's catalogue facts wait in the spool. `Repository/CapturedFileLog`, `Repository/SnapshotPublication`, `Repository/ManifestBuilder`, `Repository/ArchiveSession` and `Repository/RecordTableSpill`. The published tree snapshot counts its files rather than listing them, and keeps 0.6 bytes per captured file where it kept 995.6. Held by `Repository.Tests/CapturedFileLogTests` and `Repository.Tests/SessionRetentionTests`. |
| 2026-11-28 | Amended | [Amendment 5](#amendment-5-2026-11-28--a-tree-snapshots-walk-keeps-its-hints-and-folders-in-the-spool): a tree snapshot's walk keeps its hints and its folders' entries in the spool. `Repository.Catalogue/SpooledHintSet`, `Repository/CapturedFolderLog`, `Repository/SnapshotPublication`, `Repository/ManifestBuilder`, `Repository/ArchiveSession` and `Repository/RecordTableSpill`. The walk held 214.9 bytes for each file it walked, and now holds nothing that grows with them. Held by `Repository.Tests/SpooledHintSetTests`, `Repository.Tests/CapturedFolderLogTests` and `Repository.Tests/SessionRetentionTests`. |
| 2026-11-28 | Amended | [Amendment 6](#amendment-6-2026-11-28--a-files-holes-are-found-as-the-archive-reaches-them): a file's holes are found as the archive reaches them, and kept as its references are. `Filesystem/ScanModel`, `Filesystem.Local/SparseProbe`, `Repository/ArchiveSession`, `Repository/ArchiveResult`, `Repository/RecordTableSpill` and `Repository/SnapshotPublication`. A scanned entry kept 16.1 bytes for each hole of its file, and now keeps 0.1. Held by `Filesystem.Tests/ScannedHolesTests`, `Repository.Tests/SpooledHolesTests`, `Repository.Tests/LocalTreeBackupTests` and `Repository.Tests/SessionRetentionTests`. |
| 2026-11-28 | Amended | [Amendment 7](#amendment-7-2026-11-28--a-tree-snapshots-walk-keeps-its-trees-and-their-access-times-in-the-spool): a tree snapshot's walk keeps its trees and their access times in the spool. `Repository/ArchiveSession`, `Repository/RecordTableSpill` and `Repository/SnapshotPublication`. The walk held 36.5 bytes for each folder it walked, and now holds nothing that grows with them. Held by `Repository.Tests/SpooledWalkTests` and `Repository.Tests/SessionRetentionTests`. A folder taken as the snapshot before held it is still read whole and kept (Q24). |
| 2026-11-28 | Amended | [Amendment 8](#amendment-8-2026-11-28--a-folder-taken-as-the-snapshot-before-held-it-waits-in-a-spool): a folder taken as the snapshot before held it waits in a spool of the run's between the decision and the walk. `Repository.Catalogue/Catalogue`, `Repository/ReusedFolderSpool`, `Repository/FolderReuse` and `Repository/SnapshotPublication`. A run held 104.6 bytes for each entry it took unwalked, and now holds 2.6. Held by `Repository.Tests/ReusedFolderSpoolTests`, `Repository.Tests/FolderReuseTests` and `Repository.Tests/SessionRetentionTests`. Every cost Q24 named is built, and Q24 is closed. |
| 2026-11-29 | Amended | [ADR-0204](0204-a-snapshots-structure-names-only-its-own-records.md): a snapshot's structure names only its own records, so the walk keeps no list of its trees (Amendment 7). `Repository/ArchiveSession`, `Repository/RecordTableSpill` and `Repository/SnapshotPublication`. The walk keeps each continuation of a chained folder under its head, 64 bytes for each 15 MiB of a folder's tree manifest, and its access times in the spool. Held by `Repository.Tests/SpooledWalkTests`. |
| 2026-12-11 | Amended | [ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md): each captured file's catalogue facts no longer wait in the spool. The walk hands each version it creates to `Repository/VersionWriter`, which records it in the live catalogue beside the walk, with at most 4 096 versions and 65 536 objects of their contents waiting; the captured files' log and its tests are gone. Held by `Repository.Tests/VersionWriterTests` and `Repository.Tests/VersionsBesideTheWalkTests`. |
