# ADR-0248 — A restore plan reads eight manifests at a time

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-RST-003 (the plan names what is missing and what is held archived before any byte moves, as before and in the same order), keeps FR-RST-007 (a plan reads around what its own store does not hold, unchanged), NFR-PERF-001 (what the plan holds at once is bounded by stated numbers)
**Related:** [ADR-0068](0068-the-catalogue-directed-restore-read.md) (the run's read, which the plan comes before), [ADR-0231](0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) (the run's read ahead), [ADR-0075 Amendment 1](0075-a-restore-reads-around-damage.md#amendment-1-2026-12--a-plan-names-the-copies-that-serve-it) (the plan's view of the set's copies), [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) and [ADR-0242 Amendment 5](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object) (the numbers the plan's batches keep)

> **Amendment 1 (2026-12):** the plan asks for each blob it probes once, under the key of the class its record is kept in first. See [Amendment 1](#amendment-1-2026-12--a-restore-plan-asks-for-each-blob-once-under-its-classs-key).
>
> **Amendment 2 (2026-12):** the plan asks for up to eight of the blobs a batch's files keep their segments in at once, before it judges any of them. See [Amendment 2](#amendment-2-2026-12--a-restore-plan-asks-for-eight-new-blobs-at-a-time).
>
> **Amendment 3 (2026-12):** a batch's manifests that lie together in one metadata blob are one read, each checked as one read alone. See [Amendment 3](#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs).

**Built:**
- The plan's reachability pass: `Restore/RestoreBlobSet`. It reads up to eight of its manifests at once, within the largest metadata object's bytes, and judges each in plan order.
- The tests: `Repository.Tests/PlanReadAheadTests`.
  - Through a store with a round trip, a plan of 64 files holds eight manifest reads at once and no more. It names the same files missing and archived, the same blobs and the same read bytes as a plan reading one manifest at a time.
  - A budget three of its largest manifests fill holds three reads at once. A budget smaller than any manifest reads each alone, and still reads every one.
  - With every file's content gone, and each batch's reads answering last first, the files are named missing in plan order.
  - A plan whose manifests sit in more metadata blobs than it keeps open still reads the file whose blob its batch pushed out while reading it.
  - A manifest read the store refuses fails the plan, and only once every other read of its batch has answered.
- Since Amendment 1, the same pass asks for each blob it probes once: under its data key first for a segment, under its metadata key first for anything else, and a metadata blob it found is opened at the length it was given. Held by `Repository.Tests/PlanBlobProbeTests`.
- Since Amendment 2, it asks for up to eight of the blobs a batch's files keep their segments in at once, before it judges any file, and the view over the set's copies takes several of those questions at once. Held by `Repository.Tests/PlanProbeAheadTests`.
- Since Amendment 3, a batch's manifests that lie together in one metadata blob, within the bounds the run coalesces under, are one read, and each is checked as one read alone. A batch holds eight reads. Held by `Repository.Tests/PlanManifestRunTests`.

---

## Context

Before a restore moves a byte, its plan names what cannot be restored (FR-RST-003). Its reachability pass reads every manifest the plan names and probes every blob they reference. A file's manifest names its segments, and a folder's tree its own metadata.

Each manifest is one ranged read of its metadata blob, through a reader the plan opens once a blob and keeps among up to 32. The pass read one manifest, judged it, and read the next. So a plan of a whole snapshot through an object store waited out one round trip for every file and folder in it, before a person saw what the restore would do. The run that follows reads the same manifests coalesced, a batch ahead of itself ([ADR-0068](0068-the-catalogue-directed-restore-read.md), [ADR-0231](0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md)).

Through a 30 ms round trip, a plan of 64 files and their folder took 2 401 to 2 410 ms, measured three times. That is 65 manifests in one metadata blob, beside one data blob.

## Decision

1. **Up to eight manifests at a time, within the largest metadata object's bytes.** These are the read ahead's numbers (`ListingReadAhead.DefaultInFlight` and `ListingReadAhead.DefaultBytesInFlight`). Each manifest is counted at the length of the record read from the store, which the catalogue gives before anything is read. A manifest is written uncompressed, so that is what its read holds. One larger than the budget is read alone.
2. **A batch is found before any of it is read.** In plan order, one item after another as before, each item has its location resolved, its blob's holding asked, and its metadata blob opened or taken from those open. Only then are the batch's manifests read, all at once. Finding a blob through the plan's view of the set's copies writes down which copy holds it, and every read consults that, so nothing is found while a read is out.
3. **Judged in plan order.** Once every read of the batch has answered, each item is judged in plan order exactly as before: its segments and streams probed, its facts taken, and it named missing or archived. So a plan names what it named before, in the order it named it.
4. **A reader pushed out while its batch reads is closed only afterwards.** Opening the batch's next blob may push out of the 32 one the batch is about to read from. Read through a closed reader, a manifest does not decrypt, and its file would drop out of the plan without being named missing. A reader pushed out while a batch is found and read is closed once the batch's reads are done.
5. **A failed read fails the plan once its batch has answered.** A manifest read the store refuses fails the plan, as it did. It is thrown only once every other read of the batch has answered, so the plan has nothing out once it returns.

> **2026-12 ([Amendment 3](#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs)).** Decision 1's eight are reads, and a read may be a run of the batch's manifests that lie together in one blob. The budget counts each run's length.

## Consequences

- The same plan through the same round trip took 611 to 625 ms, measured three times, with eight reads held at once.
- The requests are unchanged: one ranged read a manifest, one probe or two for each blob, and one open for each metadata blob. A store sees up to eight manifest reads at once. Through a peer they wait their turn in its client, which sends one request at a time.

  > **2026-12 ([Amendment 3](#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs)).** A batch's manifests that lie together in one metadata blob are now one ranged read.
- What a plan says is unchanged: the files it names missing and archived and their order, the facts it takes, the blobs it names and the bytes it counts as read.
- What the plan holds at once is up to eight manifests within 16 MiB, beside the 32 readers it keeps open and up to eight it has pushed out while a batch reads.

## Alternatives considered

- **A window that slides, as the read ahead elsewhere does.** It would read one item's manifest while finding another's blob. Finding a blob writes down which copy holds it (decision 2) while reads consult that, and the view is not built to be written beside its reads.
- **Coalesced reads, as the run makes.** One read a blob for every manifest of a batch in it would send fewer requests ([NFR-PERF-009](../requirements/non-functional.md) holds the run to them, not the plan). It would mean reading through the run's location source and reader, a larger change than this, which removes the round trips.

  > **2026-12 ([Amendment 3](#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs)).** Built without the run's reader: the plan reads a run of its own through the footers it already holds.

## What remains

- The probe for a data blob asks for it under its metadata key first, then its data key, so each data blob costs two round trips. The plan asks for each new blob in turn.

  > **Amendment 1:** a data blob is now asked for under its data key first, and costs one round trip where it is there. Each new blob is still asked for in turn.
- A plan's manifests are read one ranged read each, not coalesced as the run reads them.

  > **2026-12 ([Amendment 3](#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs)).** A batch's manifests that lie together in one metadata blob are one read.

| Mutant | Tests red |
|---|---|
| one manifest at a time | 3 |
| no byte budget | 1 |
| judged in the order the reads answered | 1 |
| a pushed-out reader closed at once | 1 |
| a failure thrown before its batch has answered | 1 |
| pushed-out readers kept open until the plan ends | 0 |

The survivor changes nothing a plan says. What it costs is a reader kept open for every metadata blob a plan pushed out, memory no test observes.

## Amendment 1 (2026-12) — a restore plan asks for each blob once, under its class's key

**Context.** A blob is kept under one of two keys, by its class: a metadata blob holds manifests, folders' trees and large files' reference runs, and a data blob holds segments ([specification 05 §2](../../specifications/repository-format/05-blob.md#2-cleartext-envelope)). The catalogue a plan reads may not record which a blob is, as a rebuilt one does not, so the plan's probe asked for every blob under its metadata key first, then under its data key.

So every data blob the plan probed cost a round trip that could not find it before the one that did. A plan reading around its store asks each other copy for a key its own store does not hold. The data blob's miss was asked of every other copy too, and each was opened, which for a peer means dialling it, before the data key was asked at all. A metadata blob the probe had found was then asked for again, for the length its reader opens at.

Through a 30 ms round trip, a plan of 16 files of 200 KiB each, whose segments sit in 13 data blobs, asked 28 times, 13 of them under a key the blob was not under. It took 1 199 to 1 222 ms. With one other copy that holds nothing, it took 1 543 to 1 553 ms and opened that copy. Each was measured three times.

**Decision.**

1. **Its class's key first.** Every record a plan probes is kept in a metadata blob except a segment, which is kept in a data blob. The probe asks for a segment's blob under its data key first, and for any other under its metadata key first. This is the rule the run's targeted record reader already follows.
2. **The other key second.** A blob not under the key its class names is asked for under the other, as before, so a plan finds every blob it found before.
3. **A metadata blob opened at the length it was found at.** A manifest's blob the probe found under its metadata key is opened at the length the probe was given. It is asked for again only where the probe found it under another key, or did not probe it. The plan's read of earlier versions is one such case.

**Consequences.**

- Through the same round trip, the same plan asks 14 times, once for each blob, and none under a key the blob is not under. It takes 745 to 752 ms. With the other copy it takes 675 to 679 ms, and opens no copy. Each was measured three times.
- A plan reading around its store asks another copy only for a blob its own store does not hold, so a peer its store does not need is not dialled for it.
- What a plan says is unchanged: what is missing and archived, the facts it takes, the blobs it names and the bytes it counts as read.
- A blob kept under the other class's key, which nothing writes, costs the round trip it cost before.

**Alternatives considered.**

- **The class from the catalogue's blob row.** A catalogue rebuilt from index deltas has locations but no blob rows, which is every other device's starting state. The record a plan wants says the class wherever the plan runs.
- **Both keys at once.** That costs one round trip, but two requests a blob, one of which always misses, and a request is billed as well as waited on ([NFR-PERF-009](../requirements/non-functional.md)).

**What remains.**

- The run's reader asks for every blob under its data key first, then its metadata key, whatever record it wants from it. It remembers where each blob is, so a metadata blob it reads from costs it one round trip more, once. A snapshot's manifests sit in a few metadata blobs, so that is a few round trips a run.
- The plan still asks for each new blob in turn, as it measures each file in order.

  > **Amendment 2:** the blobs a batch's files keep their segments in are now asked for up to eight at once. A large file's reference runs, and a file's alternate streams, are still asked for in turn.

**Tests.** `Repository.Tests/PlanBlobProbeTests`, over 24 small files whose segments sit in a data blob and whose manifests sit in a metadata blob:

- The plan asks for each blob once, and only under a key it is kept under. It was red before the change: the data blob was asked for under its metadata key first, and the metadata blob was asked for twice.
- A plan reading around a store that holds every blob opens no other copy. It was red before the change, at one copy opened.
- With every data blob moved under its metadata key, the plan still names no file missing.

Six mutants each turn a test red:

| Mutant | Tests red |
|---|---|
| metadata key first for every blob | 2 |
| data key first for every blob | 2 |
| no other class asked | 1 |
| a segment asked as a metadata blob | 2 |
| a manifest's blob asked again before it opens | 1 |
| the probed length never passed | 1 |

## Amendment 2 (2026-12) — a restore plan asks for eight new blobs at a time

**Context.** The plan judges each file by measuring it in its order, and asks for each segment's blob as the measure reaches it. Amendment 1 made each blob cost one round trip, but the plan still asked for each new blob in turn. A large file's segments sit in many blobs, and a snapshot of large files in many more, so a plan through an object store still waited one round trip for every data blob the run would read, one after another.

Through a 30 ms round trip, a plan of 16 files of 768 KiB each, whose segments sit in 48 data blobs, took 1 791 to 1 886 ms. With half of those blobs held only by one other copy, it took 2 590 to 2 597 ms. Each was measured three times.

**Decision.**

1. **The batch's blobs asked before it is judged.** Once a batch's manifests are read, the plan collects the blobs its files' segments are kept in that no file before them named. It asks for up to eight of them at once, under their data key first (Amendment 1), and writes down what each answer found.
2. **Judged in plan order, from what was found.** Each file is then measured, judged and its reads counted in plan order, as before. A segment's blob is looked up in what was written down. Nothing a plan names, counts or orders depends on which answer came first.
3. **Several questions at once at the set's copies.** The plan's view over the set's copies takes several questions at once. What it writes down about which copy holds a key is guarded, and a copy is opened once, however many questions reach it while it opens.

**Consequences.**

- Through the same round trip, the same plan takes 478 to 575 ms, and 640 to 651 ms with the other copy. Each was measured three times. Both plans name the same 49 blobs and no file missing, and the copy serves the same 24 blobs, as before.
- A file the plan names missing may have had blobs asked for that its measure no longer reached once a segment was lost. That costs requests, not a different answer.
- What a plan says is unchanged: what is missing and archived, the facts it takes, the blobs it names and the bytes it counts as read.

**Alternatives considered.**

- **The window across batches.** Asking for the next batch's blobs while this one is judged saves more, but the next batch's manifests are not read until this one is judged. Reading them sooner holds two batches' manifests at once.
- **A file's blobs asked while it is measured.** One file's segments are often in a few blobs, so a window per file stays mostly empty. A batch holds up to eight files.

**What remains.**

- A large file whose segments are named by reference runs ([ADR-0202](0202-format-8-a-large-files-references-are-written-in-runs.md)) has its runs read, and each run's segments' blobs asked for, in turn as the file is measured. Only files of more than 262 144 pieces have runs.
- A file's alternate streams are asked for in turn after the file is measured.

**Tests.** `Repository.Tests/PlanProbeAheadTests`, over eight files of 768 KiB of random bytes, whose segments sit in more data blobs than a window holds:

- Through a store holding each data blob's question, the plan holds eight questions at once and no more, and asks for each blob once. It says what a plan asking one blob at a time says.
- With every third data blob gone, and each run of eight questions answered last first, the plan names the files that lost a blob, in plan order, as a plan reading one manifest and asking one blob at a time does.
- With half the data blobs held only by another copy, the plan names no file missing, and the copy serves each of those blobs. It is opened once, though the first two blobs the store does not hold reach it together and its open works before it first yields.

Six mutants each turn a test red. Before the change the plan asked for one blob at a time, which the first mutant restores:

| Mutant | Tests red |
|---|---|
| no blob asked ahead | 3 |
| one blob at a time always | 3 |
| every new blob at once | 1 |
| a blob already found asked again | 2 |
| answers written down against the wrong blobs | 1 |
| a copy opened unguarded | 1 |

## Amendment 3 (2026-12) — a restore plan reads each blob's manifests in runs

**Context.** Each manifest a plan read was one ranged read of its metadata blob, eight held at once. A backup writes a snapshot's manifests end to end in the few metadata blobs it fills. So a plan of a whole snapshot sent a request for every file and folder in it, and waited out a round trip for every eight. The run reads the same manifests coalesced ([ADR-0068](0068-the-catalogue-directed-restore-read.md)), and a forensic walk reads a folder's in runs ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)). The plan did not.

Through a 30 ms round trip, a plan of 64 files and their folder made 69 ranged reads of the one metadata blob holding their 65 manifests, and took 477 to 592 ms. A plan of 512 files made 517 and took 2 273 to 2 307 ms. Each was measured three times.

**Decision.**

1. **A batch's manifests that lie together in a blob are one read.** As a batch is found, each manifest joins a run of the batch in the same blob when the run, with it, spans no more than a window, and the manifest lies no more than a bridge from it. These are the bounds the run coalesces under (`PrefetchPolicy`): 8 MiB and 1 MiB. A manifest that joins none starts a run of its own. Each is placed where the catalogue locates it, at the length a read of it fetches at most.
2. **A batch holds eight reads.** A batch counts its runs, not its manifests, and its budget counts each run's length, the gaps it bridges included. A run of one manifest is read alone, as before, and one larger than the window is a run of its own.
3. **Each record is checked as one read alone.** A run is fetched from the first of its manifests to the end of the last, as the blob's footer places them. Each manifest is read from it by `BlobReader.ReadRecordAsync` with the run held, as ADR-0210 §3 reads a forensic walk's. Its header is checked against the footer, its tag authenticated and its plaintext hashed again. A damaged manifest among its neighbours is not read, and they are.
4. **A run that will not read leaves each to be read alone.** A run the store refuses or ends short has each of its manifests read alone. That says what is wrong with each, if anything, and fails the plan where the store refuses one, as decision 5 says. So does a footer that places a manifest outside the stretch the catalogue's locations planned, so a run never fetches more than its batch counted.

**Consequences.**

- Through the same round trip, the 65 manifests are one read and the plan takes 223 to 237 ms. The 513 are one read too, and take 237 to 250 ms. Either plan makes five ranged reads of the blob, four of them its envelope and footer. Each was measured three times.
- What a plan says is unchanged: the files it names missing and archived and their order, the facts it takes, the blobs it names and the bytes it counts as read.
- A run reads what lies between its manifests, up to the bridge. A plan of a snapshot whose unchanged files lie among an earlier backup's rewritten ones reads those earlier manifests and drops them.
- A batch holds up to 16 MiB of runs and the manifests read from them. It may hold many more items than eight, and the blobs its files' segments are kept in are still asked for eight at a time ([Amendment 2](#amendment-2-2026-12--a-restore-plan-asks-for-eight-new-blobs-at-a-time)).

**Alternatives considered.**

- **The run's reader and location source.** The plan already holds each metadata blob's footer and reads each manifest through it. A run of its own needs only where to start and where to end.
- **A run reaching past its batch.** A whole blob's manifests in one read would hold more than the batch's budget, and judging them waits for the batch.

**What remains.**

- A large file's reference runs, a folder's names for an ACL, and a snapshot's own manifest and failures are each still read alone.

**Tests.** `Repository.Tests/PlanManifestRunTests`:

- 65 manifests in one metadata blob are one read, and the plan says what a plan reading each alone says.
- A window three of the largest manifests fill holds no longer run. A window smaller than any manifest reads each alone.
- A batch's budget three of the largest manifests fill holds no longer run.
- A second backup rewrites all but the first and last of ten files, which leaves those two in the first backup's blob with the others' earlier manifests between them. A bridge one byte short of that gap reads the two apart, and one that reaches it reads them in one read.
- A manifest damaged among its neighbours is the only one the plan does not read.
- A store that refuses every run has each of its manifests read alone, and the plan says the same.

`Repository.Tests/PlanReadAheadTests` counts the reads a batch holds at once, and now reads each manifest alone to do it.

Six of seven mutants each turn a test red. Before the change the plan joined no run, which the first mutant restores:

| Mutant | Tests red |
|---|---|
| no run joined | 6 |
| the window not held | 3 |
| the bridge not held | 1 |
| a run's growth not counted against the budget | 1 |
| a refused run thrown, not read alone | 1 |
| a run fetched and its records read alone | 5 |
| a footer outside the planned stretch read in the run | 0 |

The survivor changes nothing a plan says while the catalogue and the footer agree on where each manifest is, as they do in every repository a test writes. Where they disagree, it costs a read longer than its batch counted.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A restore plan's reachability pass reads up to eight of its manifests at once, within the largest metadata object's bytes, each batch found in plan order before it is read and judged in plan order once it is. Through a 30 ms round trip, 65 manifests took 611 to 625 ms rather than 2 401 to 2 410 ms. `Restore/RestoreBlobSet`; `Repository.Tests/PlanReadAheadTests` |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--a-restore-plan-asks-for-each-blob-once-under-its-classs-key): the plan asks for each blob it probes once, under its class's key first, the other key second, and opens a metadata blob it found at the length it was given. Through a 30 ms round trip, a plan over 13 data blobs asked 14 times rather than 28 and took 745 to 752 ms rather than 1 199 to 1 222 ms. `Restore/RestoreBlobSet`; `Repository.Tests/PlanBlobProbeTests` |
| 2026-12 | Amended | [Amendment 2](#amendment-2-2026-12--a-restore-plan-asks-for-eight-new-blobs-at-a-time): the plan asks for up to eight of the blobs a batch's files keep their segments in at once, before it judges any file in plan order, and the view over the set's copies takes several questions at once. Through a 30 ms round trip, a plan over 48 data blobs took 478 to 575 ms rather than 1 791 to 1 886 ms. `Restore/RestoreBlobSet`; `Restore/FirstHolderStore`; `Repository.Tests/PlanProbeAheadTests` |
| 2026-12 | Amended | [Amendment 3](#amendment-3-2026-12--a-restore-plan-reads-each-blobs-manifests-in-runs): a batch's manifests that lie together in one metadata blob, within the run's 8 MiB window and 1 MiB bridge, are one read, each checked as one read alone, and a run that will not read leaves each to be read alone. Through a 30 ms round trip, 513 manifests were one read rather than 513 and took 237 to 250 ms rather than 2 273 to 2 307 ms. `Restore/RestoreBlobSet`; `Repository.Tests/PlanManifestRunTests` |
