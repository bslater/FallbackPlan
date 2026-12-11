# ADR-0230 — Small files are restored several at a time

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-RST-004 (the receipt lists every item, and still does so in plan order), FR-RST-002 (each file is verified before it is reported, unchanged), FR-RST-008 (a restore cut short is resumable, unchanged), NFR-PERF-001 (what files in flight hold is bounded by a stated number), NFR-PERF-009 (the located, coalesced read this rides)
**Related:** [ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md) (record keys opened ahead; Alternatives considered, where restoring several files at once was set aside), [ADR-0229](0229-small-files-are-archived-several-at-a-time.md) (its counterpart on the write side), [ADR-0068](0068-the-catalogue-directed-restore-read.md) (the read ahead), [ADR-0102](0102-a-restore-gives-a-hard-link-group-back-as-one-file.md) (a hard-link group's later names), [ADR-0109](0109-a-restore-cut-short-is-resumed.md) and [ADR-0129](0129-a-restore-cut-short-resumes-within-a-file.md) (resumption), [ADR-0170](0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md) Amendment 3 (names the target takes for one), [ADR-0173](0173-a-files-spool-is-named-within-any-limit-its-own-name-meets.md) (a file's spool name), [ADR-0200](0200-the-background-cpu-limit.md) (the processor limit), [phase-0 §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)

**Built:**
- §4, the reader serving several reads at once, in `Repository/RepositoryReader`, held by `Repository.Tests/EndToEnd/SeveralReadsAtOnceTests`.
- §3's split, a file's content written apart from what the executor records of it, in `Restore/RestoreExecutor`. Nothing a restore records changes, and the suites that hold the executor are the guard.
- §1, §2, §3 and §5, the window of small files in flight, in `Restore/RestoreExecutor`, held by `Repository.Tests/EndToEnd/SmallFilesAtOnceTests` ([Amendment 5](#amendment-5-2026-12-the-window-built)).

Small files are restored several at a time, and every decision is built ([Amendment 5](#amendment-5-2026-12-the-window-built)). It took `restore-rate`'s restore of 80 000 small files from a median of 5.93 to 4.64 s at format 12, for about 30 % more processor time. Before that, the window was built and measured, and held back: it bought 7 to 14 % for 30 to 60 % more processor time once a file of one segment was written once ([Amendment 1](#amendment-1-2026-12-the-window-measured-and-held-back)). Measured again once the read ahead's next batch was filled beside the restore, it is slower than one file at a time ([Amendment 2](#amendment-2-2026-12-the-window-measured-again-after-the-read-ahead-was-moved-beside-the-restore)). Measured at format 12, files in flight overlap: a window takes about 15 % off for about a third more processor time, and it is the next build ([Amendment 4](#amendment-4-2026-12-the-window-measured-at-format-12-where-files-in-flight-overlap)).

---

## Context

A restore takes one item of its plan after another. For a file, it:

1. reads the file's manifest from the read ahead;
2. checks the names the run has landed and the file's hard-link group;
3. writes the file's content into a spool beside its destination, verifying it as it goes;
4. applies the existing-destination policy and moves the spool into place;
5. writes back the file's streams and metadata, and records the file in the receipt.

Only then does it take the next item.

[ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md) moved the record-key opens onto the processor's cores. It set restoring several files at once aside, because doing so changes the executor's order, its receipt and its resumption, for a cost opening the keys ahead removed without touching them. That cost is gone. What is left is the executor's own per-file work, and it runs on one task.

`restore-rate`'s restore of 80 000 files of 8 000 bytes on four cores takes 13.2 s at format 10 and 11.3 s at format 2. At format 10 that is 22.1 s of processor time, so 1.67 cores are busy. Scratch probes split one file's 165 µs at format 10:

| Stage | Format 10 | Format 2 |
|---|---:|---:|
| Writing its content into the spool and verifying it | 78 µs | 78 µs |
| Reading its manifest, mostly waiting for the read ahead's next batch | 49 µs | 26 µs |
| Writing back its streams and metadata | 9 µs | 9 µs |
| The policy checks and the move into place | 6.5 µs | 6.4 µs |
| Everything else: paths, links, the receipt | about 22 µs | about 22 µs |

> **2026-12 ([ADR-0129 Amendment 1](0129-a-restore-cut-short-resumes-within-a-file.md#amendment-1-2026-12-a-file-of-one-segment-is-assembled-where-it-lands)).** These figures are from before a file of one segment was written once. Until then each file was assembled in its part and copied into its spool, and the first row paid for both. The same restore, with a folder of parts as the service keeps, now takes 10.2–11.1 s at format 10, with 15.9–16.8 s of processor time, and 8.0–8.4 s at format 2. The build's measurement is against that.

A sampled profile of the same restore puts the opens at about a quarter of its busy time, spread across the cores already. Calls into the operating system to create, write and set files take a fifth, all on the executor's task. The collector takes another fifth.

The content is about half of a file's time, and it is the one stage that depends on no other file. Everything else a file does is decided against what the run has already done:

- **The receipt.** Its items are in plan order. A stop between items leaves a whole prefix, and the receipt accounts for exactly what landed.
- **Names.** A volume that takes two of the snapshot's names for one meets the first where the second lands. The run keeps what it landed and refuses the second ([ADR-0170](0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md) Amendment 3). A file's spool name follows from its own name ([ADR-0173](0173-a-files-spool-is-named-within-any-limit-its-own-name-meets.md)). On such a volume, two names that differ only in case share a spool.
- **Hard-link groups.** A group's later names are made links to the first name the run landed ([ADR-0102](0102-a-restore-gives-a-hard-link-group-back-as-one-file.md)).
- **The existing-destination policy.** What stands at a destination decides whether a file fails, is moved aside, replaces it or lands beside it. What a run moves aside, and the order it does so, is in the receipt.
- **Resumption.** A resumed run leaves a file that already holds the snapshot's content as it stands, and continues one it had partly assembled ([ADR-0109](0109-a-restore-cut-short-is-resumed.md), [ADR-0129](0129-a-restore-cut-short-resumes-within-a-file.md)).
- **Folders.** A folder is made when its item is reached, and given its own metadata last, once nothing more will land in it.
- **The read ahead.** It is read in plan order. The reader behind it, with its prefetched runs and the keys opened ahead, is used by one read at a time.

## Decision

### 1. Which files may be in flight together

A **small file** is a file item whose manifest names exactly one segment and states a length of no more than 1 MiB. In addition:

- it is in no hard-link group;
- a resumed run did not find it already in place;
- there is no part of it left from an earlier run;
- no file in flight has the same destination, or the same spool, under the target's naming rules.

Small files may have their content written several at a time. Every other item is restored as it is now, once every file in flight before it has been recorded:

- a folder;
- a link;
- a larger file;
- a hard-link group's name;
- a resumed file;
- a file whose destination or spool is already in flight.

### 2. How many

At most the processor count of files are in flight, and never more than eight. A restore a person starts uses the cores ([ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md) §4). A drill or a verification paced by the processor limit ([ADR-0200](0200-the-background-cpu-limit.md)) is charged for what its files in flight spend, as for any other work, and waits accordingly.

### 3. What a file in flight does, and what the executor keeps

A file in flight does only its own content:

- creates its spool;
- reads and opens its record;
- verifies it;
- writes it to the spool.

It returns the result and changes nothing of the executor's.

The executor keeps everything that depends on order, on its own task:

- **Before it starts a file:** the name and spool refusals, the destination, the manifest read, the landed-names check, the hard-link group, the resumed-in-place check, and the parent folder.
- **After a file's content is written:** the check for a folder at the destination, the existing-destination policy, the move aside, the move into place, the streams, the metadata, the hard-link group's first name, the flags list and the receipt item.

A file is **recorded in plan order**. Its result is applied only once every item before it in the plan has been recorded, whichever finished first. So the receipt, what is moved aside, the hard-link groups and the flags are what restoring one file at a time gives.

### 4. One read at a time becomes many

The reader serves records to several files at once. Its prefetched runs and its keys opened ahead are taken under a lock held for the take and nothing longer. The fetches and the opens stay where they are. A record is still read once, from where the catalogue says it is ([ADR-0068](0068-the-catalogue-directed-restore-read.md)), and a key is still given only to a read of the share it came from.

> **As built (2026-12, build 1):** one lock covers everything the reader holds for the run, not only its runs:
> - the framings it has opened and the blobs it has located;
> - the runs held ahead;
> - the locations it remembers.
>
> The keys opened ahead were already behind the opener's own lock.
>
> The location source is asked under the reader's lock, one question at a time, because the catalogue answers through one connection.
>
> Two reads can do the same work at once. When they do, the reader keeps one result:
> - A run two reads fetch at once is held once.
> - A framing or a footer two reads open at once is kept once, and the other is disposed.
>
> A run a read has taken stays whole for that read even after the budget lets it go, because the budget forgets a run and never reuses its bytes.
>
> A record this store will not serve is read around to another copy one record at a time. That path keeps what it learns of each copy across awaits, and it is taken only where this store has failed.
>
> The reader keeps its counts atomically. What it lists as read around or refused is a copy taken under the lock.

> **2026-12 ([ADR-0231](0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) §1).** The location source is no longer asked under the reader's lock. It is still asked one question at a time, under a lock that guards nothing else, so a read the reader can serve from what it holds does not wait while another read's question is answered. The read-around path asks under the same lock. Measured with the restore's next batch filled beside it, asking under the reader's lock took the restore's own reads from 45 to 80 µs a file.

### 5. Stopping

A stop asked while files are in flight lets them finish or fail. The executor then records, in plan order, those that finished up to the first that did not, and removes the spools of the rest. So a stopped restore's receipt is still a whole prefix of the plan. Every file it counts landed, and a resumed run finds nothing of the files it does not count beyond the parts resumption already keeps.

### 6. Memory

A file in flight holds its one record's plaintext, at most 1 MiB, and its spool's handle. Eight files in flight hold at most 16 MiB of buffers beside the read ahead's 64 MiB budget, which is unchanged.

### 7. Failures

A file's own failure, a record that does not open, a verification that fails or a spool that cannot be written, is recorded as it is now, as the file is recorded, in plan order. A fault of the reader or the store behind it is contained to the items it reaches, as it is now.

## Consequences

**Positive**
- A small file's content is written beside those of the files around it. How much that buys is bounded by the executor's own share of a file:
  - at format 10, about 87 of 165 µs once the content is in flight, so the restore can fall from 13.2 s to about 7 s;
  - below that is the processor itself: 22 s over four cores is 5.5 s.

  The build measures it.
- Folders, links, larger files, hard-link groups, resumed files and every order-sensitive effect behave as they do now. A receipt is what one file at a time gives, item for item.

**Negative**
- The executor gains a window of files in flight and a recording order kept separate from finishing order. The reader gains a lock over what it holds ahead.
- A stop waits for the files in flight.
- A restore of small files keeps more of the processor busy, as a capture of them now does.

## Alternatives considered

- **Every file, not only small ones.** A large file in flight holds its segments and its part. Several would multiply that, and resuming within one, part by part, assumes one writer at a time.
- **Restore sibling folders at once.** The plan is one depth-first order, and a folder's metadata goes on last. Files within a folder are where small files are.
- **A pool of executors over disjoint parts of the plan.** Each would keep its own receipt, names and groups. Two names the target takes for one, or a hard-link group spread over both, would then be judged by two executors that cannot see each other.

## Building it

1. **The reader made safe for several reads at once, with files still restored one at a time.** Its prefetched runs and its keys held ahead are taken under a lock. The tests restore several files' records at once through one reader and hold each to its bytes, and each key to its own read.
2. **The executor writes small files' content several at a time and records them in plan order.** A stop records a whole prefix. The tests hold a receipt item for item, what is moved aside, the hard-link groups and a stopped run's receipt to what one at a time gives, under every existing-destination policy and on a target that takes two names for one.
3. **Measured.** `restore-rate` at formats 10 and 2, against the build before. This record is then amended with what it bought.

> **2026-12 ([Amendment 1](#amendment-1-2026-12-the-window-measured-and-held-back)).** Build 1 and §3's split are built. The window was built, tested and measured, and is not merged: the executor's own work for each file now holds the restore, which no window of files overlaps.

> **2026-12 ([Amendment 5](#amendment-5-2026-12-the-window-built)).** Build 2's window is built, and build 3's measurement is taken: every step is built.

## Amendment 1 (2026-12): the window measured, and held back

The window of build 2 was built and tested. Measured after [ADR-0129 Amendment 1](0129-a-restore-cut-short-resumes-within-a-file.md#amendment-1-2026-12-a-file-of-one-segment-is-assembled-where-it-lands), which writes a file of one segment once, it buys little, and it is not merged.

**What was built.** The executor kept up to the processor count of small files in flight, never more than eight. Every other item, and any file whose destination or spool folded onto one in flight, was restored once those before it were recorded. A stop recorded the files that finished up to the first that did not, and removed the spools of the rest. Its tests held:
- small files' content read at once;
- a receipt and a restored tree the same, item for item, as one file at a time gave, under each existing-destination policy, with a hard-link group's names and two names a folding target takes for one among small files in flight;
- a stopped run's receipt a whole prefix of its plan, with no spool left.

Three changes were each caught: a window of one, no drain before a hard-link group's name, and recording files after one the run was stopped in.

**What it bought.** `restore-rate`'s 80 000 files of 8 000 bytes on four cores, with a folder of parts as the service keeps, alternated twice with a window of one:

| | Window of one | Window of eight |
|---|---|---|
| Format 10, restore | 10.83, 10.94 s | 9.55, 10.15 s |
| Format 10, processor | 17.0, 17.1 s | 22.3, 23.7 s |
| Format 2, restore | 8.71, 8.47 s | 7.34, 7.29 s |
| Format 2, processor | 9.5, 9.2 s | 14.5, 15.0 s |

That is 7 to 14 % off the restore for 30 to 60 % more processor time. At format 10, single runs at windows of 1, 2, 4 and 8 took 10.69, 10.56, 9.87 and 9.60 s, with 16.7, 23.9, 22.6 and 22.0 s of processor time. Turning the thread pool's spinning off took 1.4 s off the processor time at a window of four.

**Why.** This record weighed a window against a file's content being about half its time. A file of one segment is now assembled in its spool and written once, so its content is a small part of a file's time. What holds the restore is the executor's own work for each file, before and after its content, on the executor's task, and a window of files cannot overlap that.

**So:**
- The window is not merged.
- Build 2 stops at §3's split, which is built.
- §4's reader stays as built: several reads at once cost a restore read one at a time nothing measurable.
- §1, §2 and §5 stay as written. They are taken up again if the executor's own work for each file becomes small beside its content.
- The next target is that work, attributed.

## Amendment 2 (2026-12): the window measured again, after the read ahead was moved beside the restore

Amendment 1 named the executor's own work for each file as the next target. Its largest piece was the wait for the read ahead's next batch, and [ADR-0231](0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) moved the batch beside the restore. A file's content is now about half its time, so the condition Amendment 1 set for the window was met. The window was measured again, and attributed again.

**What a file costs now.** Scratch probes of `restore-rate`'s 80 000 files of 8 000 bytes at format 10, with a folder of parts as the service keeps, split a file's 96 µs:

| Stage | Per file |
|---|---:|
| Writing its content into the spool and verifying it | 47–56 µs |
| … reading and verifying its one record | 17–19 µs |
| … setting the spool's length, which writes its buffered bytes, and finishing the whole-file hash | 11–12 µs |
| … hashing and buffering the write | 6–7 µs |
| … opening, closing and prefetching | 8–10 µs |
| The checks at its destination, the move into place, its metadata and its receipt item | 14–16 µs |
| Its path resolved and fenced against links that leave the root | 9–10 µs |
| The names the target takes for one | 4 µs |
| The manifest decoded, its folder made, its spool named | 6 µs |
| Its manifest taken from the read ahead | 0.5 µs |

A file costs 43.6 calls into the operating system, under `strace`. Half check paths:
- The fence asks `stat` and `readlink` of every component from the file system's root to the file's folder, 12 calls here, and 10 of them for the restore's root, the same answer for every file.
- The check for a name the target takes for one asks three questions of the destination ([ADR-0170](0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md) Amendment 3). The answer matters only where the run landed a name that folds onto it.

The rest: `lchown` twice, `utimensat` and `lstat` twice each, `chmod`, `flock` twice, `lseek` twice, and one each of `mkdir`, `unlink`, `openat`, `pwrite`, `ftruncate`, `fstat`, `close` and `rename`.

A file allocates about 110 KB, 64 KiB of it the spool's buffer, which is made afresh for each file and used for one write. A spool written without the buffer, synchronously, halved the allocation. The restore did not get faster.

**The window, measured again.** Three rounds, alternated, at windows of one and four:

| 80 000 files of 8 000 bytes | Window of one | Window of four |
|---|---|---|
| Format 10, restore | 7.75, 7.21, 7.38 s | 7.90, 9.07, 7.52 s |
| Format 10, processor | 18.51, 17.53, 17.90 s | 22.92, 26.80, 21.97 s |
| Format 2, restore | 6.85, 7.45, 6.64 s | 7.57, 8.35, 7.62 s |
| Format 2, processor | 10.35, 11.10, 9.82 s | 18.31, 20.54, 18.82 s |

The window is now slower than one file at a time, at both formats, for 23 to 53 % more processor time at format 10 and 77 to 92 % more at format 2. Why files in flight do not overlap, now that content is half of a file's time, is not attributed here.

**So:**
- The window stays held back, and §1, §2 and §5 stay as written. Content outweighing the executor's own work is no longer the condition for taking them up; a measurement that shows files in flight overlapping is.
- No single step of a file is more than a fifth of its time; the largest, reading and verifying its one record, is 17 to 19 µs of 96. What is left is a set of trims of a few microseconds each:
  - the fence asking one question of each component, `readlink` only of a link;
  - the check for a name the target takes for one asked only where the run landed a name that folds onto it;
  - the metadata's calls;
  - the spool's buffer.

  Scratch builds of the first two took 1 and 3 µs off a file. That is below what single runs of `restore-rate` can tell apart here.

> **2026-12 ([Amendment 3](#amendment-3-2026-12-the-last-two-trims)).** All four trims are now built.

> **2026-12 ([Amendment 4](#amendment-4-2026-12-the-window-measured-at-format-12-where-files-in-flight-overlap)).** Measured at format 12, files in flight overlap, so the condition above is met, and the window is the next build.

## Amendment 3 (2026-12): the last two trims

The first two trims were built and recorded in this record's status history. The other two are built now.

**The metadata's calls** were taken by [ADR-0084 Amendment 1](0084-a-restore-writes-back-the-times-it-can-set.md#amendment-1-2026-12-both-times-in-one-call-on-linux-and-macos) and [ADR-0085 Amendment 2](0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md#amendment-2-2026-12-owner-and-group-in-one-call-where-the-account-may-give-both). A file's two times go in one `utimensat` on Linux and macOS, and its owner and group in one `lchown` where the account may give both. A file's calls fell from 39.6 to 35.5 under `strace`.

**The spool's buffer** is gone. The stream a restore writes a file's spool through, and the one the recovery tool writes through, holds no buffer of its own: its writers write whole segments, and the 64 KiB buffer it made for every file was used for one write. Each segment is written in the call, not handed to the thread pool. The handle is synchronous, so an asynchronous write without the buffer only moved the same `pwrite` to another thread. Built that way first, the restore of 80 000 files spent 20.5–22.8 s of processor time against 18.4–18.7 s.

As built:
- assembling a small file where it lands allocates 21 040 bytes for the median of 47 files of 8 000 bytes, against 86 760 before, its segment held ahead as the read ahead holds a batch's (`Repository.Tests/RestoreAllocationTests`);
- `restore-rate`'s 80 000 files of 8 000 bytes at format 10, alternated three times on memory-backed storage, took 16.88, 18.30 and 17.76 s of processor time before and 17.57, 18.14 and 16.85 s after, at 11 360, 10 743 and 10 755 files a second before and 11 247, 10 759 and 11 916 after. That is the same, within what single runs tell apart here.

A mutant that gave the stream its 64 KiB buffer back failed the allocation test. Whether a segment is written in the call or handed to the thread pool shows only in time, so no test holds it.

None of §1, §2 or §5 changes: the window stays held back, on Amendment 2's condition.

## Amendment 4 (2026-12): the window measured at format 12, where files in flight overlap

Since Amendment 2, format 12 is the format this build creates ([ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) Amendment 3), and a reader keeps a format-12 blob's key agreement (ADR-0235 Amendment 4). The restore this record measures keeps about 1.6 of four cores busy: `restore-rate`'s 80 000 files of 8 000 bytes took 6.77 and 6.83 s for 10.8 s of processor time.

**What was measured.** A scratch window on the executor as built, not committed:
- a file of one segment of at most 1 MiB, in no hard-link group and taking up no part, has its content written on the thread pool;
- files are recorded in plan order through §3's record step as the window fills;
- every other item drains the window first.

It has none of Amendment 1's tests, and none of §1's checks for a destination or spool shared with a file in flight, which the benchmark never meets. Every run restored all 81 250 items.

At format 12, windows of one and four alternated six times, and windows of two and eight three times:

| 80 000 files of 8 000 bytes | Restore | Processor |
|---|---|---|
| Window of one | 7.77, 6.69, 6.52, 6.45, 6.26, 6.56 s | 12.16, 10.87, 10.71, 10.42, 10.24, 10.66 s |
| Window of two | 5.78, 5.63, 5.76 s | 14.58, 14.43, 13.96 s |
| Window of four | 5.41, 5.70, 6.23, 5.23, 5.64, 4.90 s | 13.94, 14.46, 15.52, 14.09, 14.12, 12.90 s |
| Window of eight | 5.01, 5.42, 5.42 s | 13.08, 13.85, 13.62 s |

At format 2, alternated three times:

| 80 000 files of 8 000 bytes | Window of one | Window of four |
|---|---|---|
| Restore | 6.52, 6.17, 6.58 s | 6.22, 5.30, 5.61 s |
| Processor | 10.08, 9.18, 9.80 s | 15.17, 14.24, 14.18 s |

**What it shows.**
- Files in flight now overlap. At format 12 a window of four took the restore from a median of 6.54 s to 5.53 s, about 15 % off, and at format 2 about 12 %. Amendment 2 found a window of four slower than one at both formats.
- A window of two takes most of it, and eight measured as four did on four cores. What is left, 4.90 to 5.64 s, is about 65 µs a file of the executor's own work, which no window overlaps.
- The processor time rises by about 3.4 s, a third, and as much at a window of two as at eight. It is the cost of handing each file to the thread pool, about 43 µs a file, not of how many are in flight.
- With the thread pool's spinning turned off (`DOTNET_ThreadPool_UnfairSemaphoreSpinLimit=0`), a window of four took 7.30 and 7.13 s for 16.53 and 16.19 s of processor time, against 6.67 and 7.26 s for 11.10 and 11.77 s at a window of one. The spinning is not where the extra time goes: without it each handoff waits for a thread to be woken, and the window is slower than none.
- Why files in flight overlap now and did not then is attributed no further than what was built in between: the four trims of Amendment 3, format 12, and the kept key agreement.

**So:**
- Amendment 2's condition, a measurement that shows files in flight overlapping, is met. §1, §2 and §5 are taken up again, and the window is the next build, with Amendment 1's tests.
- Its width stays §2's: the processor count, and no more than eight.
- What handing a file to the thread pool costs is recorded here; a window that hands files over in batches is not specified.

> **2026-12 ([Amendment 5](#amendment-5-2026-12-the-window-built)).** The window is built. Built with §1's checks, it took more off than this scratch window did once two costs it added to the executor's own task were taken away.

## Amendment 5 (2026-12): the window built

Amendment 4 found files in flight overlapping at format 12 and made the window the next build. It is built, with Amendment 1's tests and more, and it is what a restore does: nothing a person sets turns it off.

**What is built.** `Restore/RestoreExecutor` keeps a window of small files in flight:
- A file of one segment of at most 1 MiB, in no hard-link group, not found in place by a resumed run and with no part left of it, has its content written on the thread pool (§1, §3).
- At most the processor count of them are in flight, and never more than eight (§2). `RestoreExecutionOptions.SmallFilesAtOnce` sets a narrower window; one restores a file at a time.
- Files are recorded in plan order through §3's record step. The oldest is recorded as the window fills. Every other item, and any item refused before its content is written, is recorded once every file in flight before it has been.
- A file whose destination or spool folds, under any case or normalisation a target may apply, onto one in flight waits for it to be recorded, and then meets it as landed (§1).
- A stop records, in plan order, the files that finished up to the first that did not, and removes the spools of the rest, each once it has finished or failed (§5). A fault the run does not contain waits for every file in flight to stop writing, and removes their spools.

`restore-rate` takes `window=N` to measure a narrower window.

**What holds it.** `Repository.Tests/EndToEnd/SmallFilesAtOnceTests`, red on main as a compile error, `RestoreExecutionOptions` having no `SmallFilesAtOnce`:
- small files' content read several at a time;
- a receipt and a restored tree the same, item for item, as one file at a time gives, under each existing-destination policy, with a file of several segments, a hard-link group's names, two names a case-folding target takes for one, and an item refused because the run spools under its name, among small files in flight;
- the same for a resumed run that finds files in place among them;
- no more files' content read at once than the window asks, and never more than eight when 64 are asked;
- a stopped run's receipt a whole prefix of its plan, with no spool left;
- a stopped run returning only once every file in flight has stopped reading and writing;
- a fault the run does not contain leaving no spool behind.

**Two tests now ask for one file at a time.** With the window on, two tests failed, each on an order only one file at a time makes:
- `RestoreOverwriteMatrixTests.RestoreExecution_CancelledMidItem_StillProducesAnHonestReceiptForWhatLanded` stops a run at its fourth read. One file at a time, that is the second file's manifest, after the first file landed. With files in flight, the first file's content and the second file's manifest are read together, and the fourth read can be the first file's content: it then does not land, and the test found it missing. The receipt was honest either way. `SmallFilesAtOnceTests` stops a run with files in flight.
- `RestoreFolderMetadataTests.Receipt_AFolderSwappedForALinkWhileTheRestoreRuns_IsNotGivenItsMetadataThroughTheLink` moves a folder aside and puts a link in its place when the first file's content is read. One file at a time puts that between the folder's two files. With files in flight, the second file's check could fall before the swap and its write after. In both full runs of the suite here, though in none of eighteen runs of the test alone, twelve of them with every processor kept busy, the second file was written through the link, which moved the time of the folder the link named. That is the gap between a check and the write it guards which the [threat model](../threat-model.md) states for every write a restore makes by path; files in flight widen it, and the threat model now says so. The folder's own metadata, which the test is about, is checked as it is given, and did not go through the link.

Neither test was changed otherwise.

**One fault found before merging.** As first built, a stop removed the spools of the files after the one it was stopped in without waiting for them. A file's spool is made before its content is read, so such a file could still be writing it: the run returned with them still reading, three of three times, and on a volume that will not remove a file held open, the spool would have stayed. Each is now let finish or fail before its spool goes.

**Mutants.** Twenty were run against the tests above, and the wider restore suites where they reach. Fourteen fail them:
- a window of one, a cap of more than eight, and the window not held;
- no wait before a hard-link group's name, before an item that may not fly, before a file restored alone, before a file found in place, and before a refusal;
- files after the one a run was stopped in recorded, or their spools removed while they were still written; the last files in flight not recorded; and the spools of abandoned files kept;
- a folder or a hard-link group's name let fly.

Six do not:
- **No wait for a destination or spool folding onto one in flight.** Here two names never share a destination or a spool. Only a target that takes two names for one reaches it, and the comparison test that holds it runs on the macOS and Windows legs.
- **No wait before a record whose kind is not a file.** Only a plan whose item and record disagree on what the entry is reaches it, and the catalogue a plan is made from never gives one.
- **A file with a part left of it let fly.** A file of one segment has been written where it lands, with no part, since ADR-0129 Amendment 1. Only a part an older build left reaches it.
- **The 1 MiB bound lifted, a file of several segments let fly, and a window of one handed to the thread pool.** Each restores the same files and records the same items. They cost memory or time, which no test here measures.

**What it bought.** `restore-rate`'s 80 000 files of 8 000 bytes on four cores, on memory-backed storage, with a folder of parts as the service keeps, alternated after a warm-up run:

| 80 000 files of 8 000 bytes | Window of one | Window of four, the executor's own here |
|---|---|---|
| Format 12, restore | 6.17, 5.91, 6.02, 5.92, 5.93 s | 4.83, 4.73, 4.61, 4.64, 4.48 s |
| Format 12, processor | 10.18, 9.67, 9.61, 9.82, 9.64 s | 12.84, 12.89, 12.59, 12.53, 11.98 s |
| Format 2, restore | 5.50, 5.44, 5.51 s | 4.09, 4.28, 4.12 s |
| Format 2, processor | 8.34, 8.30, 8.42 s | 11.22, 11.44, 11.35 s |

At format 12 the median restore fell from 5.93 to 4.64 s, 22 %, and at format 2 from 5.50 to 4.12 s, 25 %. Each took about 3 s more processor time, about 30 % more. Amendment 4's scratch window took 15 % off for a third more.

The build was measured once before that. Then it named each file's spool twice, and folded four copies of its paths for the check against files in flight, all on the executor's own task, which no window overlaps. Three alternated rounds gave format-12 medians of 6.64 s at a window of one and 6.09 s at four, with 10.68 and 16.04 s of processor time. The spool is now named once, and a name of plain ASCII is compared without a folded copy. The two sets were taken at different times, and runs here drift from one session to the next, so only the columns within a set compare.

**So:**
- Build 2 is built, and with build 3's measurement above, every decision of this record is built.
- What handing a file to the thread pool costs stays as Amendment 4 records it.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | Small files' content is written several at a time, at most the processor count of them and no more than eight, and every item is recorded in plan order. Every other item is restored alone once those before it are recorded, and a stop records a whole prefix. It revisits ADR-0228's alternative now that the key opens are off the serial path: the executor's own work is about 87 of a small file's 165 µs at format 10, and the content 78. Specified only; [Building it](#building-it) orders the slices. |
| 2026-12 | Accepted (partly built) | Build 1 is built. One reader serves several files' reads at once, with one lock over what it holds for the run and the location source asked under it. Reading around to another copy is done one record at a time. Held by `Repository.Tests/EndToEnd/SeveralReadsAtOnceTests`: 160 small files restored eight at a time through one reader, each to its own bytes. The tests also hold each key to its own read, a budget that evicts, and every segment read around and recorded once. Before it, all four failed on every run, because the location source was asked while it was answering. Each of the two locks was then left out in turn, five runs each. Without the lock over the runs, at least one of the four failed on every run, on a list of runs changed while it was searched. Without reading around one record at a time, the read-around test failed on every run. Files are still restored one at a time. |
| 2026-12 | Accepted (partly built) | Related: [ADR-0129 Amendment 1](0129-a-restore-cut-short-resumes-within-a-file.md#amendment-1-2026-12-a-file-of-one-segment-is-assembled-where-it-lands) writes a file of one segment once, in its spool. The restore this record measured got faster by about a quarter at format 10, so its Context figures predate it; a scoped note says so, and the build's measurement is against the restore after it. |
| 2026-12 | Accepted (partly built) | Build 2's first step: §3's split. The executor writes a file's content in a step of its own, which returns the engine's result or the fault that stopped it, and records the file in another: the checks at its destination, the policy, the move into place, its streams and metadata, its hard-link group's first name, its flags and its receipt item. Nothing a restore records changes; the suites that hold the executor are the guard. The window, which starts small files' content and records them in plan order, is next. |
| 2026-12 | Accepted (partly built) | Amendment 1: the window was built and tested, then measured after ADR-0129 Amendment 1. It took 7 to 14 % off `restore-rate`'s restore of 80 000 small files, for 30 to 60 % more processor time. It is not merged. Build 2 stops at §3's split, and the next target is the executor's own work for each file, attributed. |
| 2026-12 | Accepted (partly built) | Related: [ADR-0231](0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) takes the largest piece of the executor's own work for each file, the wait for the read ahead's next batch, off the restore's task: the next batch is filled beside the restore. §4's reader asks its location source under a lock of its own, not under the lock over what it holds; a scoped note at §4 says so. |
| 2026-12 | Accepted (partly built) | Amendment 2: the window measured again after ADR-0231, which moved the read ahead's next batch beside the restore. It is now slower than one file at a time, at both formats, for 23 to 92 % more processor time, so it stays held back. A file's work after ADR-0231 is attributed: no single step is more than a fifth of its 96 µs at format 10; 43.6 calls into the operating system a file, half of them checking paths; 110 KB allocated a file, 64 KiB of it the spool's buffer. |
| 2026-12 | Accepted (partly built) | Two of Amendment 2's trims are built: the fence asks a folder one question and the check for a name the target takes for one asks the disk only where a landed name folds onto the path. A restored file's path lookups fell from 22.4 to 13.3 under `strace`, all its calls from 43.6 to 39.6. |
| 2026-12 | Accepted (partly built) | Amendment 3: the last two trims are built. The metadata's calls were taken by ADR-0084 Amendment 1 and ADR-0085 Amendment 2, from 39.6 calls a file to 35.5. The spool's stream holds no buffer and its writers write each segment in the call (`Domain/SparseFile`, `Repository/RestoreEngine`, `Recovery/RecoverySession`): a small file assembled where it lands allocates 21 040 bytes against 86 760 (`Repository.Tests/RestoreAllocationTests`), and `restore-rate`'s 80 000 files take the same processor time and the same elapsed time. |
| 2026-12 | Accepted (partly built) | Amendment 4: the window measured at format 12, from a scratch build. Files in flight now overlap: a window of four took the restore of 80 000 small files from a median of 6.54 to 5.53 s at format 12, and about 12 % off at format 2, for about a third more processor time, the cost of handing each file to the thread pool. With the pool's spinning off, the window was slower than none. Amendment 2's condition is met, and the window is the next build. |
| 2026-12 | Accepted (built) | Amendment 5: the window is built, and every decision with it. `Restore/RestoreExecutor` writes up to the processor count of small files' content at once, never more than eight, and records every item in plan order; a refusal, a file found in place and a stop are recorded in their turn. Held by `Repository.Tests/EndToEnd/SmallFilesAtOnceTests`, red on main as a compile error; a stop that took later files' spools without waiting for them was found and fixed, its test red three of three first; 14 of 20 mutants fail it, and the six that do not are reached only by a case-folding target, a plan that disagrees with its records or a part an older build left, or cost only memory or time. Two tests whose order only one file at a time makes now ask for it, and the threat model notes the wider gap between a check and its write. `restore-rate`'s 80 000 small files: medians 5.93 to 4.64 s at format 12 and 5.50 to 4.12 s at format 2, each for about 30 % more processor time. |
