# ADR-0229 — Small files are archived several at a time

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-002 (the pipeline parallelises its work while preserving deterministic order; this record extends that across files), NFR-PERF-001 (what files in flight hold is bounded by the concurrency setting), NFR-PERF-013 and NFR-OPS-004 (the setting stays the one bound on processor and memory, and its default stays modest)
**Related:** [ADR-0029](0029-pipeline-and-service-concurrency.md) §1 (one appender per blob writer), §3 (one concurrency setting), Alternatives considered (per-file parallelism, rejected then) and Amendment 12 (a file of one segment is not staged), [ADR-0047](0047-backup-pool-and-priorities.md) Amendment 1 (a run parks at a file boundary), [ADR-0185](0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md) Amendment 7 (a provider that failed is asked for nothing more), [ADR-0201](0201-a-snapshots-bookkeeping-waits-in-its-spool.md) (what the walk writes to its spool), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- §4, each blob writer taking one append at a time across files, in `Repository/ArchiveSession` and `Repository/ManifestBuilder`, held by `Repository.Tests/EndToEnd/FilesAtOnceTests`.
- §5's first half, a claim its claimant never appends being released, in `Repository/WrittenSet` and `Repository/ArchiveSession`, held by `Repository.Tests/EndToEnd/UnwrittenClaimTests`.
- §5's second half, a reuse waiting for its claimant, in `Repository/WrittenSet`, `Repository/ArchiveSession` and `Repository/ClaimantFailedException`, held by `Repository.Tests/EndToEnd/ClaimantWaitTests`. The walk does not yet archive again a file told its claimant failed: it cannot be told, while files are archived one at a time.
- §6's budgets, each file in flight counting against its own planned length, in `Repository/BackedUpTally` and `Repository/FileTally`, held by `Repository.Tests/EndToEnd/FilesInFlightProgressTests`. A segment waiting on a claimant that lets the claim go counts at the release. The walk keeps the share of the one file it is on.
- §3's split, in `Repository/SnapshotPublication`: a leaf's capture returns its outcome with its own archive, and the walk records it. Nothing else of the walk's is touched by a capture. The suites that hold what a walk records guard it unchanged.
- §1–§3, §5's second capture and §8, the walk's window, in `Repository/SnapshotPublication`. Small files are started up to the concurrency setting and recorded in walk order. A file told its claimant failed is captured again, alone, once the files before it have finished. A pause lets the files in flight finish and records them first. Held by `Repository.Tests/EndToEnd/WalkWindowTests`: small files are read several at a time, and a snapshot taken at concurrency 4 holds the trees, error manifest, failures in order and next snapshot that concurrency 1 gives. A file in flight reads through a descriptor of its own, detached from the walk's by `Filesystem/ScanModel` and `Filesystem.Local/LocalFileSystemSource`, held by `Filesystem.Tests/LocalScanTests`.
- §6's file ends, in `Repository/BackedUpTally`: a file in flight ends after its own last record, and counts once that is acknowledged, held by `Repository.Tests/EndToEnd/FilesInFlightProgressTests`.
- §9 for the metadata writer, in `Repository/ManifestBuilder`: a seal or put that failed fails every append after it the same way, held by `Repository.Tests/EndToEnd/SharedWriterFailureTests`.

- §7, buffers at the small-file bound, in `Repository/ArchiveSession`, `Repository/InFlightSegmentReader` and `Repository/SmallFileGrewException`. A file in flight is read as the one segment it can be, into buffers of the bound, and one that reads longer is captured again alone. Held by `Repository.Tests/EndToEnd/SmallFileBufferTests` and `Repository.Tests/EndToEnd/WalkWindowTests`.
- [Amendment 3](#amendment-3-2026-12--a-file-the-walk-reads-keeps-no-buffer-of-the-streams-own), a file the walk reads and an alternate stream opened with no buffer of the stream's own, in `Filesystem.Local/LocalFileSystemSource`, held by `Filesystem.Tests/OpenedFileBufferTests`.

Every decision is built. The measurement, which amends this record with what the window bought, is under [Building it](#building-it). What holds the publish after it ([Amendment 2](#amendment-2-2026-12--what-holds-the-small-file-publish)) is timed in part by the engine: the live catalogue's projection, in `Repository/SnapshotPublication` and `Domain/Diagnostics/EngineDiagnostics`, held by `Repository.Tests/EndToEnd/TelemetryPrivacyTests`.

---

## Context

A tree snapshot publishes one file after another. The walk takes a file and decides what it needs. It reads and archives the file, appends the file's manifest, and records the tree entry. Only then does it take the next file. [ADR-0029](0029-pipeline-and-service-concurrency.md) made a single file's segments concurrent. It rejected archiving several files at once into one blob writer, because the writer's append assigns the record's ordinal and is not re-entrant. It also judged then that per-file parallelism "solves nothing that §1 does not solve more safely".

For small files it solves what §1 cannot. A file of one segment has nothing for §1 to overlap. The work since then has cut what a small file costs. The share that seals its key is made ahead ([ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)), the dedup lookup is held ([ADR-0211](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md) Amendment 1), and a one-segment file is not staged ([ADR-0029](0029-pipeline-and-service-concurrency.md) Amendment 12). Yet the publish still does one file at a time. `restore-rate` publishing 80 000 files of 8 000 bytes on four cores showed this:

| Format | Elapsed | Processor | Cores busy |
|---:|---:|---:|---:|
| 10 | 16.8 s, 18.6 s | 34.4 s, 38.2 s | 2.05 |
| 2 | 18.1 s, 17.6 s | 25.0 s, 24.3 s | 1.38 |

Scratch probes split one file's 190 µs. About 47 µs is preparing its segment and 51 appending it, 19 appending its manifest, and about 10 recording it. The rest is reading, revalidating and the walk.

What a file's publish shares with the next was inventoried before this record was written. Most of it is safe to share already:
- the catalogue gate;
- the targeted reader;
- the dedup gate;
- the written set's claims;
- the counter allocator;
- the codec pool;
- the spill;
- the processor and byte-rate limiters.

What is not:

- **The two blob writers.** The session's data writer and the manifest builder's metadata writer each assign ordinals from their record count. Each has a record buffer used one record at a time and a single sealer feeding a single-writer upload channel.
- **The walk's own state.** This is the frame a tree entry joins, the last archive, the file count and the failures. It is also the first provider to fail, the captured-file log and the hint set. Some of it is order-sensitive, and none of it is thread-safe. Tree entries must be in raw-byte order, and every file of a folder must be published before the folder's tree. Which provider failed first decides what is fetched after it. The error manifest's bytes follow the order failures were recorded.
- **The progress tally.** It holds one current file's budget and queues each file's end in archive order. When a file ends, it also takes any segment still waiting for its claimant to be that file's own.
- **A claim reused while its claimant is in flight.** Nothing releases a claim. A file that reused a segment another file claimed would name a record that is never written if the claimant failed first. Today a file sees another's claims only once that file has finished.
- **The pause gate.** It is checked between scan events, and a paused run parks with the walk's whole state held.

## Decision

### 1. Which files may be in flight together

A **small file** is one the scan measured at no more than the shortest segment its policy can cut:
- the segment size, under fixed-v1;
- the minimum segment, under cdc-v1.

It must also be read from the local source, and must not be online-only. It is one segment or none however it is read, unless it grows between the scan and the read.

Small files may be archived several at a time. Every other file is captured alone, once every file in flight has been recorded, as it is now:
- a larger file;
- an online-only file, whose fetch the first failed provider must be able to stop ([ADR-0185](0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md) Amendment 7);
- a file inherited from the snapshot before.

> **As built (2026-12, build 2):** a small file with alternate streams is captured alone too. A stream's length is not part of the file's scanned length, and a stream that cannot be archived is recorded on the walk as it is met, which a file in flight must not do. A file in flight is read through a descriptor of its own, detached from the walk's while the walk is on it. The walk's own closes as the walk moves on, and read by its name a file could be one the walk never classified.

### 2. How many

At most **the concurrency setting** of files are in flight at once ([ADR-0029](0029-pipeline-and-service-concurrency.md) §3). One setting still bounds the processor and the memory a capture uses, and its default stays modest. At the default of 2, two small files are in flight. A person who raises the setting raises this with it.

### 3. What a file in flight does, and what the walk keeps

A file in flight does only its own work:
- opens and reads its content and revalidates it;
- archives it;
- appends its reference runs and its manifest.

It returns what the walk needs to record it, and changes nothing of the walk's.

The walk keeps everything that depends on order, on its own task:
- **Before it starts a file:** the prior version, the unchanged short-circuit, the include rules and the online-only rules.
- **After a file finishes:** the tree entry, the version's facts in the captured-file log, its hint, any failure, the counters and the file's end in the progress tally.

> **Amended 2026-12-11 ([ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md)).** The captured-file log is gone. The walk hands the version's facts to a writer beside it instead, at the same point and in the same order, and that writer records them in the live catalogue through a connection of its own.

A file is **recorded in walk order**. Its outcome is applied only once every file started before it has been recorded, whichever finished first. A folder closes only once every file started inside it has been recorded. So the tree's entries are in the order the scanner gave them, each tree is appended after the manifests it names, and the error manifest lists failures in walk order. All of these are the same as a run that captured one file at a time.

### 4. One appender per writer, across files

[ADR-0029](0029-pipeline-and-service-concurrency.md) §1's barrier is one appender per blob writer. Across files in flight it becomes a lock that each writer holds while it appends a record, seals a blob or opens one.

- **The session's data writer.** The lock is taken by:
  - a file of one segment, around its append;
  - a staged file's barrier, per record;
  - the alternate-stream and sparse paths, per record.

  The record buffer, the upload channel's single writer and the sealing-share pool's first creation stay behind it.
- **The manifest builder's metadata writer.** It has a lock of its own, so data appends and manifest appends overlap.

Each lock is held for an append and nothing longer. The prepare stage, the reuse test and compression stay outside it. The append is about 44 µs of a small file's work. At format 10 the processor floor on four cores is about 108 µs a file (34.4 s over 80 000 files, spread across four cores). So the lock does not bind before the processor does.

### 5. A reuse waits for its claimant

A file that reuses a segment another file in flight has claimed, but not yet appended, is recorded only once that claimant has appended it. A claimant that fails releases the claims it never appended. A file that waited on one of them is captured again, alone, after the window drains. No manifest ever names a record nobody wrote.

A file waits only on another file's append, never on another file being recorded. Appends do not wait on recording, so a file and its claimant cannot wait on each other.

### 6. Progress counts each file in flight

The progress tally keeps a budget for each file in flight, not one current budget. A segment's append or reuse is charged to its own file. A file's end is queued when it is recorded, in walk order, so the ends the tally counts backed up in order never go backwards. A segment waiting for a claimant is counted when that claimant appends it or fails, not when some other file ends.

> **As built (2026-12, build 2):** a file in flight ends after its own last record, not at every record appended when it is recorded, since a later file may have appended since. A file open alone for its whole life still ends at every record appended by then, its alternate streams' included. Files count as their own ends are acknowledged, not in the order they were recorded. Files in flight append in either order, and counted in walk order, the files and the bytes counted named different files at a blob's edge. The count still never goes backwards.

### 7. Memory

A small file in flight rents its buffers at the small-file bound of §1, not at the policy's largest segment. That is the fixed-v1 segment size, or the cdc-v1 minimum, which is 256 KiB at cdc-v1's defaults where the largest segment is 8 MiB. Files in flight therefore hold at most the setting × 2 × that bound: plaintext and compressed for each.

A small file that turns out larger when read is a file that grew after it was scanned. It stops, releases what it claimed, and is captured again alone after the window drains. So the bound NFR-PERF-001 states remains a product of the setting, the segment size and a small constant.

> **Amended 2026-12-13 ([Amendment 3](#amendment-3-2026-12--a-file-the-walk-reads-keeps-no-buffer-of-the-streams-own)).** The stream a file is read through holds no buffer of its own. Until then each file the walk read, small or not, was opened with a stream buffer of 4 KiB beside the reader's, made at the read past a small file's end.

> **As built (2026-12):** a file in flight is read as the one segment it can be, by a reader of its own holding at most the bound, rather than the policy's segment reader. That is the segment either profile cuts: no more than the fixed-v1 segment size is one segment, and cdc-v1 never cuts before its minimum, so it takes no carry either. Its plaintext and compressed forms are rented from a second pool of the session's, of the bound. Under fixed-v1 the bound is the segment size and that pool is never used. A file that reads longer is found before its segment is prepared, either as it opens or by the read after the segment, so it has claimed nothing and there is nothing to release.

### 8. Pausing, and the limits

The pause gate stops the walk starting files. A pause asked while files are in flight lets them finish, at most the concurrency setting of them, and records them before the run parks. So it still parks at a file boundary ([ADR-0047](0047-backup-pool-and-priorities.md) Amendment 1), the boundary after the last file started.

> **As built (2026-12, build 2):** the walk asks the gate whether a pause is asked before each event, and records the files in flight if it is. A gate that cannot say is never drained for, and a pause asked between that look and the park parks with files in flight; they finish while it is parked and are recorded once it resumes. The service's gate can say.

The processor limit ([ADR-0200](0200-the-background-cpu-limit.md)) and the byte-rate limit ([ADR-0074](0074-background-byte-rate-limits.md)) are already shared and charge each read and look as it happens. Files in flight share one budget, which is what they are for.

### 9. Failures

A file's own failure is recorded as it is now, as the file is recorded, in walk order. A failure of a shared writer's own spool or upload is no one file's: it fails the run, however it surfaces. Upload failures already do. The writers' own I/O failures are classified the same way.

> **As built (2026-12, build 2):** the manifest builder remembers a metadata blob's seal or put that failed and throws it to every append and flush after it. Otherwise a file in flight appending next met the writer already sealed, and failed as a disposed object.

## Consequences

**Positive**
- A small file's archive, append and manifest overlap those of the files beside it, up to the setting. How much that buys is bounded by the processor the publish spends:
  - at format 10, 2.05 of 4 cores are already busy, so at most about half the time can go;
  - at format 2, 1.38 are busy, so at most about two thirds.

  The build measures it at the default of 2 and at 4.
- A large file, the alternate-stream and sparse paths, and every order-sensitive effect behave as they do now. A snapshot's trees, error manifest and catalogue rows are byte for byte what one file at a time produces.

**Negative**
- The walk gains a window of files in flight and a recording order kept separate from finishing order. The two writers gain a lock each. The progress tally holds a budget per file in flight.
- "The file being backed up now", which progress shows, becomes one of several.
- A pause waits for the files in flight before it parks.

## Alternatives considered

- **A blob writer per worker.** [ADR-0029](0029-pipeline-and-service-concurrency.md) named it the natural next step "if measurement shows the barrier is the constraint". It does not show that: the append is about 44 µs of a file against a processor floor of about 108 µs on four cores. A writer per worker would also multiply open spools, partly filled blobs (NFR-PERF-008) and salts, for no gain the processor would allow.
- **Overlap only the next file's read with this file's append.** This is the window at a depth of two, without the generality. The setting already says how deep to go.
- **Every file, not only small ones.** Each large file in flight holds up to twice the setting plus six segment buffers. Files in flight would multiply that, and the memory bound would stop being a statement about the setting.
- **Walk sibling folders at once.** The scanner is one depth-first walk, and its order is what the tree encoding needs. Files within a folder are where small files are.

## Building it

1. **Shared state made safe for files in flight, still one file at a time:**
   - the two writers' locks (built: many files archived at once through one session, and many manifests appended at once through one builder, each read back as its bytes from blobs that load);
   - per-file progress budgets (built: each file's share of the count is its own, handed to its archive and its end);
   - each file's own archive result in place of the walk's last one (built: a capture returns its outcome, archive included, and the walk records it);
   - claims released by a claimant that fails (built: a file that fails partway releases every segment it claimed and never appended, so the next file with one writes it), and a reuse that waits for its claimant (built: a file waits, once its own appends are done, for each segment it reused while another file had it pending, and is told its claimant failed if the claim is let go).

   The tests archive several files at once through one session and hold the records, manifests and tallies to what one at a time gives.
2. **The walk starts small files up to the setting and records them in walk order.** A folder closes after its files, and a pause waits for those in flight. The tests hold a snapshot's trees, error manifest and catalogue rows byte for byte to a run of one at a time. (Built. Building it took three more fixes. A file in flight reads through a descriptor of its own. A file's end in the progress tally is its own. The manifest builder remembers a failed seal or put. §7's buffers came last.)
3. **Measured.** `restore-rate` at the default of 2 and at 4, at formats 10 and 2, against the build before. This record is then amended with what it bought. (Measured: [Amendment 1](#amendment-1-2026-12--what-the-window-bought).)

## Amendment 1 (2026-12) — what the window bought

`restore-rate` takes a concurrency as its fourth argument. Its publish of 80 000 files of 8 000 bytes, as one snapshot through a catalogue on four cores, was run twice at each setting with its files on memory-backed storage. The builds and settings alternated, and the build before is the one that merged §6's budgets and the leaf split, where the walk took one file at a time ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). Elapsed time, and the cores the publish kept busy:

| Build | Format 10 | Format 2 |
|---|---:|---:|
| Before the window, one file at a time | 15.5 s, 17.1 s; 2.0 cores | 14.4 s, 13.4 s; 1.4 cores |
| Concurrency 1 | 16.4 s, 17.0 s; 2.0 cores | 13.5 s, 14.7 s; 1.4 cores |
| Concurrency 2, the default | 12.2 s, 13.5 s; 2.2 cores | 11.1 s, 10.8 s; 1.8–1.9 cores |
| Concurrency 4 | 12.2 s, 11.1 s; 2.4 cores | 8.4 s, 8.7 s; 2.1–2.2 cores |

- **At concurrency 1 the publish is what it was.** The window, the writers' locks, the claim waits and the per-file shares cost nothing these runs can see.
- **At the default of 2, about a fifth of the publish goes** at both formats: 3.5 s of 16.3 at format 10, and 3.0 of 13.9 at format 2.
- **At 4, more than a quarter at format 10 and two fifths at format 2.** The medians are 11.6 against 16.3 s, and 8.6 against 13.9 s.
- **It does not fill four cores.** The Context found 2.05 cores of 4 busy at format 10 and 1.38 at format 2. At concurrency 4 the publish keeps 2.4 and 2.2 busy. What holds the rest is work done on one thread for every file: the walk's own share, which is the scan, the prior version and hint lookups, and recording a file. Then come the appends under the two writers' locks. Which of these binds is not attributed here.

  > **Corrected 2026-12 ([Amendment 2](#amendment-2-2026-12--what-holds-the-small-file-publish)).**
  > Neither binds. The walk is processor-bound at concurrency 4: 3.0 to 3.1 cores of 4 while files are in flight. The publish averages less because its last 2.4 to 2.6 s run on one core, most of them projecting it into the live catalogue.
- **No more processor.** At format 10 it took 26.9 to 29.9 s against 31.6 to 34.6 s before, and at format 2 18.3 to 20.2 s against 18.7 to 20.1.
- The restore that follows did not move.

## Amendment 2 (2026-12) — what holds the small-file publish

The engine now times the publication's last step, projecting what was published into the live catalogue, as `fallbackplan.catalogue.projection_duration` ([ADR-0027](0027-services-scheduling-status-telemetry.md) §3, amended). `restore-rate` prints it beside the publish. Held by `Repository.Tests/EndToEnd/TelemetryPrivacyTests`: one projection is timed for a publish with a catalogue, inside the publication's own time, and none for a publish without one.

The rest was attributed in a scratch build, not committed. It had timing probes around the walk loop, the walk's own steps, the two writers' locks, the written set, the catalogue gate and each step after the walk, plus a sampled profile. The runs match Amendment 1's: 80 000 files of 8 000 bytes at format 10 and concurrency 4, on four cores, with the files on memory-backed storage. Where a publish of 10.9 to 11.6 s goes:

| Part | Elapsed | Cores busy |
|---|---:|---:|
| Before the walk | about 0.5 s | — |
| The walk, with files in flight | 8.0–8.5 s | 3.0–3.1 |
| After the walk | 2.4–2.6 s | about 1 |
| — of which, projecting into the live catalogue | 1.9–2.05 s | |
| — of which, index deltas | 0.21 s | |
| — of which, source-identity hints and the standalone copy | 0.14 s | |
| — of which, sealing and uploading the last data blob | 0.06 s | |

- **The walk is processor-bound.** At concurrency 4, 3.0 to 3.1 cores of 4 are busy while files are in flight, against 2.2 to 2.3 at concurrency 1. The 2.4 to 2.5 cores the whole publish averages include the time after the walk, which runs on one.
- **Its own work does not bind it.** The walk spends about 5 µs a file on the scan, and about 15 µs recording a file and starting the next. The rest of its time, 78 to 88 µs a file, it waits for the oldest file in flight.
- **Nor do the writers' locks.** A file waited 79 to 90 µs for the data writer's lock and held it 50 to 54 µs. A third of that hold was taking a sealing share the pool had none ready for ([ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)). The manifest writer's lock was waited on for 3 µs, and the written set and the catalogue gate for 1.4 to 3. A prototype sealed each data record before taking the lock. It cut the wait to 14 µs and the hold to 17.5, and the publish did not move: 10.9 and 11.3 s against 12.2 and 11.3. Windows of 8 and 16 did not move it either: 10.6 to 11.7 s. Taking work out from under the lock only moves it.
- **What a file costs is processor.** The walk takes about 300 to 330 µs of processor a file. About 30 % of its busy samples are sealing shares: one X25519 key and agreement for each data record, about 78 µs on its own on this machine. They come from a producer that runs flat out and still leaves 6 100 to 7 400 of the 80 000 to be made at the take. Then come:

  | Cost | Share of busy samples |
  |---|---:|
  | Reading the files | 11 % |
  | The collector | 9.5 % |
  | Compression | 5 % |
  | Sealing each record's key | 5 % |
  | Catalogue lookups | 5 % |
  | Manifests | 4.6 % |
  | The written set | 3.5 % |
  | Writing and digesting records | 3.5 % |
- **After the walk, the live catalogue.** Projecting the publish into the catalogue takes 1.9 to 2.05 s at every setting measured. That is 18 to 19 % of the publish at concurrency 4 and format 10, 21 % at format 2, and 12 % at concurrency 1. It runs on one thread once the walk is done, so the window does not reach it.

So two costs bound a publish of small files from here. One is serial and fixed: the projection. The other is a third of the walk's processor: a share for each record. Each is its own decision. This record decides neither.

> **2026-12: the projection is decided** ([ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md)). On the build where format 12 is the default, it takes 2.10 to 2.72 s of the publish. A publish is to hand each new file version to a writer beside the walk, through a connection of its own. The projection after the walk then records the rest. Specified, not yet built.

> **2026-12-14: at format 12 the walk is no longer processor-bound** ([Amendment 4](#amendment-4-2026-12--what-holds-the-small-file-walk-at-format-12)). It keeps about 2.6 cores of 4 busy, and neither its work nor the writers' locks hold it.

## Amendment 3 (2026-12) — a file the walk reads keeps no buffer of the stream's own

The local source opened each file a publish reads as a buffered stream, through the walk's descriptor and by its name alike, with the platform's default buffer of 4 KiB. Every reader of that stream reads into a buffer of its own: the segment readers into the session's segment buffers, a file in flight into a buffer of the small-file bound (§7), an alternate stream into one segment. So the stream's buffer only ever held a second copy. A buffered stream makes it at the first read shorter than itself, and every small file has one: the one-byte read past its end that tells a file in flight it did not grow. Each small file the walk read allocated 4 KiB that held nothing.

`Filesystem.Local/LocalFileSystemSource` now opens a file, through the walk's descriptor or by its name, and an alternate stream, with no buffer of the stream's own. A read goes to the handle. Every read a reader makes is already at least the segment it fills, but for the read past the end, so none takes more calls than it did.

Held by `Filesystem.Tests/OpenedFileBufferTests`. It reads a file of 8 000 bytes as a file in flight does, the whole file into a buffer of its own and then one byte past it, and holds that this allocates less than 512 bytes, through the walk's descriptor and by the file's name. Both allocated 4 120 bytes before: the buffer and its header. A third holds the same of an alternate stream, on Windows alone. Of the mutants, opening through the descriptor with the default buffer and by name without stating none were each killed by its own test. A buffer of one byte survives, and is the same thing: the platform reads a buffer of 0 or 1 as none.

Measured with `restore-rate`'s publish of 80 000 files of 8 000 bytes at format 12 and concurrency 4, the build before and this one alternated for ten rounds, medians:

| | Allocated a file | Collections | Pauses | Publish | Processor |
|---|---:|---:|---:|---:|---:|
| Before | 34.9 KiB | 27 | 0.24 s | 10.22 s | 24.12 s |
| No stream buffer | 30.65 KiB | 22 | 0.20 s | 9.80 s | 22.46 s |

The 4.25 KiB a file is the buffer. Round by round the publish moved by a median of −0.64 s (−1.02 to +0.29), faster in eight rounds of ten, and its processor fell in nine; the walk's fell from 274 to 253 µs a file. The fewer collections account for 0.04 s of pauses; the rest of the processor saved is not attributed. The restore reads no file through this source, and allocates 36.5 KiB a file in both.

## Amendment 4 (2026-12) — what holds the small-file walk at format 12

Amendment 2 found the walk processor-bound at format 10, at 3.0 to 3.1 cores of 4. Format 12 seals a data blob's record keys under one agreement ([ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)), and the builds since have taken more off each file. The walk now keeps about 2.6 cores of 4 busy, and a window of 8 does not shorten it ([ADR-0235 Amendment 2](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-2-2026-12--what-one-agreement-a-blob-buys-measured)). This amendment attributes what holds it now. Nothing is built.

It was measured in a scratch build, not committed. The build had timing probes around the walk loop, the wait for the oldest file, the two writers' locks and the catalogue gate, and a count of the thread pool's work items; a sampled profile went beside it. Each run is `restore-rate 80000 12 4 parts`: 80 000 files of 8 000 bytes at format 12 and concurrency 4, on four cores, with the files on memory-backed storage.

- **The walk waits for its files.** In a walk of 7.71 s, the walk's own loop spent 0.62 s on the scan and 0.91 s recording files. It spent 5.55 s, 69 µs a file, waiting for the oldest file in flight to finish.
- **No shared section is saturated.**

  | Section | Taken | Held | Waited for |
  |---|---:|---:|---:|
  | The data writer's lock | 80 000 | 3.00 s | 2.79 s |
  | The manifest writer's lock | 81 251 | 0.82 s | 0.18 s |
  | The catalogue gate | 161 251 | 0.78 s | 0.24 s |

  The data writer's lock is held for 39 % of the walk, 37.5 µs at a time. A window of 8 left the walk at 7.35 s, against 7.48 at 4. Taking the writers' locks synchronously, so that a lock let go passes to a thread already waiting rather than through the pool, left it at 7.67 and 7.58 s.
- **The pool's hand-offs cost the time.** A file in flight runs as 4.8 of the thread pool's work items on average: 381 000 of them for 80 000 files. Each is a hand-off to a pool thread. With cores idle, the profile finds the pool's threads asleep, waiting to be woken for the next item. Told to spin before it sleeps (`DOTNET_ThreadPool_UnfairSemaphoreSpinLimit`), the pool took the walk from 7.36 to 6.45 s, in one run each, and the restore that follows from 5.70 to 5.04 s. It spent more than a quarter more processor to do it: the walk's 19.33 s became 24.69. A background capture is held to a processor limit ([ADR-0200](0200-the-background-cpu-limit.md)), so it cannot take that trade.
- **The reads are three of those items, and taking them off the pool does not show.** A file in flight makes three reads: its content, the read that finds its end, and the one-byte read past its end that tells it the file did not grow (§7). Each is an asynchronous read, which the platform runs as a work item of the pool. Reading synchronously instead cut the work items to 146 000, 1.8 a file. Alternated for ten rounds with the build before, medians:
  - the walk moved by −0.19 s a round (−0.68 to +0.34);
  - the publish moved by −0.22 s (−0.61 to +0.51);
  - the restore did not move.

  That is inside the walk's own spread. It is not free either. A source read through the installation's read limit is a paced stream. A paced stream's synchronous read waits for its budget on a pool thread, out of reach of the job's cancellation. A stop holds while a paced job waits only because every paced stream's consumer reads asynchronously under its job's token ([ADR-0049 Amendment 2](0049-service-lifecycle-hygiene.md#amendment-2-2026-11--nothing-started-beside-the-queue-outlives-a-stop), its 2026-11 row). So it is not built.
- **Nor is the walk's own hand-off the one.** The walk hands each file in flight to the pool as a work item of its own, and wakes for each as it records it. A prototype handed them over eight or sixteen at a time instead, each batch captured in turn on one work item, with as many batches in flight as the setting allows files.
  - It cut the prototype's work items only from 5.3 to 4.4 a file, since most of them are within a file's capture.
  - It cut the times the walk woke for a file from 44 000 to 20 000.
  - It left the walk where it was: 8.14 and 8.02 s with batches of eight, against 8.12 and 8.36 with one, in runs whose probes cost both alike.
  - It made the restore that follows slower, 6.55 s against 6.0. Files captured out of the walk's order interleave their records in the blobs, and the restore reads them in the walk's order.

So neither work nor a lock holds the walk. A pool kept awake shortens it, so waking its sleeping threads costs time. But no one hand-off accounts for that: neither the reads' nor the walk's own moves it when taken away. Which wakes the spinning saves is not attributed here. This record decides nothing more.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | The maintainer chose to archive files concurrently (2026-12-04). This record is the design within that choice: small files only, at most the concurrency setting of them, recorded in walk order, one appender per writer under a lock, a reuse waiting for its claimant, progress per file, buffers at the small-file bound, and a pause waiting for the files in flight. Specified only; [Building it](#building-it) orders the slices. |
| 2026-12 | Accepted (partly built) | §4 is built. Each blob writer takes one append at a time, whichever file asks, under a lock held across a blob's open, a record's append and a blob's seal. Before it, many files archived at once through one session failed on every run: the record cipher refused concurrent use, and one append's seal disposed what another was using. Held by `Repository.Tests/EndToEnd/FilesAtOnceTests`. The walk still archives one file at a time. |
| 2026-12 | Accepted (partly built) | §5's first half is built. A claim its claimant never appends is released: when its preparation fails after the claim, when the barrier drains it after the file has failed, or when its append fails. This was wrong before any concurrency. A staged file that failed partway kept every later segment it had claimed. The walk survives a file's I/O failure, and a later file in the same session holding one of those segments named a record no blob held. Held by `Repository.Tests/EndToEnd/UnwrittenClaimTests`. A reuse waiting for its claimant is not built yet. |
| 2026-12 | Accepted (partly built) | §5's second half is built. A claim refused because another file holds it and has not appended it marks the reuse as waiting. The file waits for each such segment once its own appends are done, so two files never wait on each other. It finishes after the claimant appends, and throws `Repository/ClaimantFailedException` if the claim is let go, rather than return a reference to a record nobody wrote. The written set makes a waiter only for a claim someone waits on, and settles it as the claimant appends or releases. Held by `Repository.Tests/EndToEnd/ClaimantWaitTests`. Before it, a file reusing another in-flight file's claim finished at once, in both tests. |
| 2026-12 | Accepted (partly built) | §6's budgets are built. `BeginFile` hands each file its own share of the count, which its archive charges and its end closes, so files archived at once never spend each other's planned lengths. A segment waiting on a claimant now counts where that claim is appended or let go, not at whichever file ends next. Held by `Repository.Tests/EndToEnd/FilesInFlightProgressTests`; with one share handed to every file instead, it counted 198 605 of 894 168 bytes. |
| 2026-12 | Accepted (partly built) | Build 1 is complete. A leaf's capture returns its outcome, the file's own archive included, and the walk records it: its tree entry, its facts and its source-identity hint, or its failure, or a provider that did not deliver. The walk's last-archive slot is gone, and nothing else of the walk's is touched by a capture. Nothing a walk records changes; the suites that hold it are the guard. Build 2, the walk's window, is next. |
| 2026-12 | Accepted (partly built) | Build 2 is built, but for §7. The walk starts small files up to the concurrency setting and records them in walk order. It captures again, alone, a file told its claimant failed, and lets the files in flight finish before it parks. Building it found three faults, each fixed. A file in flight was read through the walk's descriptor after the walk had closed it. Its end in the progress tally included later files' records. The manifest builder kept a writer it had sealed when the put failed. Held by `Repository.Tests/EndToEnd/WalkWindowTests`, `Repository.Tests/EndToEnd/SharedWriterFailureTests` and `Filesystem.Tests/LocalScanTests`. A small file with alternate streams is captured alone. Buffers at the small-file bound and the measurement remain. |
| 2026-12 | Accepted (built) | §7 is built, and with it every decision. A file in flight is read as the one segment it can be, into buffers of the small-file bound, from a pool of the session's of that size. Under cdc-v1 that is the minimum segment, which at the conformance parameters is 8 KiB against a 512 KiB maximum. One that reads longer than the bound grew after it was scanned: it is refused with `Repository/SmallFileGrewException` before anything of it is claimed, and captured again alone. Held by `Repository.Tests/EndToEnd/SmallFileBufferTests`: sixteen small files in flight hold no more than two buffers of the bound each. Renting at the largest segment instead failed it. `Repository.Tests/EndToEnd/WalkWindowTests` holds that a file that grew is captured as one at a time captures it, and that cdc-v1 snapshots are the same at concurrency 1 and 4. The measurement remains. |
| 2026-12 | Accepted (built) | Amendment 1: what the window bought. `restore-rate`'s publish of 80 000 small files, against the build before: at concurrency 1 unchanged, at the default of 2 about a fifth faster at both formats, and at 4 more than a quarter faster at format 10 and two fifths at format 2. It keeps 2.4 and 2.2 cores of 4 busy at 4, so the walk's own work and the writers' locks bound it next. |
| 2026-12 | Accepted (built) | Amendment 2: what holds the small-file publish. The engine times the live catalogue's projection on its own, held by `Repository.Tests/EndToEnd/TelemetryPrivacyTests`. At concurrency 4 the walk is processor-bound, at 3.0 to 3.1 cores of 4. Neither the walk's own work nor the writers' locks bind it: sealing records outside the data writer's lock, and windows of 8 and 16, left the publish where it was. A share for each record is about 30 % of the walk's processor. After the walk, 1.9 to 2.05 s go to projecting the publish into the live catalogue on one thread, 18 to 19 % of the publish. Amendment 1's guess at what binds is corrected in place. |
| 2026-12 | Accepted (related) | Of Amendment 2's two costs, the share a record is decided: [ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) seals a data blob's record keys under one key agreement from format 12. Its wire is built and format 12 is created on request; what it buys the small-file publish is that record's third step to measure |
| 2026-12 | Accepted (related) | Of Amendment 2's two costs, the share a record is measured at format 12 ([ADR-0235 Amendment 2](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-2-2026-12--what-one-agreement-a-blob-buys-measured)), on this publish alternated at formats 11, 12 and 2 for twelve rounds. Ten agreements seal the 80 000 records. The walk's processor falls from 26.07 to 19.45 s, the walk from 8.82 to 7.46 s and the publish from 11.79 to 10.38 s, where format 2 takes 9.26. At 12 the walk keeps 2.6 cores of 4 busy, not 3.0, and a window of 8 does not change it. The projection, the other cost, is unchanged at about 2 s |
| 2026-12 | Accepted (related) | Of Amendment 2's two costs, the share a record is gone from a set created or upgraded now: format 12 is what this build creates and what an upgrade moves a set to ([ADR-0235 Amendment 3](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-3-2026-12--format-12-is-what-this-build-creates)), and it seals a data blob's record keys under one agreement |
| 2026-12 | Accepted (related) | Of Amendment 2's two costs, the projection is decided: [ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md) records each new file version beside the walk, through a connection of its own, and leaves the locations, the snapshot's rows and its folders to the projection after the walk. In a scratch build the projection of 80 000 small files fell from a median of 2.29 to 1.08 s. Specified only. |
| 2026-12-11 | Amended | [ADR-0236](0236-a-publish-records-its-file-versions-beside-the-walk.md): §3's captured-file log is gone. The walk hands each version's facts, at the same point and in the same order, to `Repository/VersionWriter`, which records them in the live catalogue beside the walk. |
| 2026-12-13 | Amended | Amendment 3: a file the walk reads, through its descriptor or by its name, and an alternate stream are opened with no buffer of the stream's own, in `Filesystem.Local/LocalFileSystemSource`. Held by `Filesystem.Tests/OpenedFileBufferTests`: reading a small file and one byte past it allocated 4 120 bytes before and none now. `restore-rate`'s publish allocates 34.9 → 30.65 KiB a file, and was faster in eight rounds of ten (medians 10.22 → 9.80 s). |
| 2026-12-14 | Amended | [Amendment 4](#amendment-4-2026-12--what-holds-the-small-file-walk-at-format-12): what holds the small-file walk at format 12, attributed in a scratch build; records only. The walk waits 5.55 s of 7.71 for its oldest file. No shared section is saturated: the data writer's lock is held for 39 % of the walk. A window of 8, and the writers' locks taken synchronously, leave the walk where it was. A pool told to spin takes it from 7.36 to 6.45 s at more than a quarter more processor. Reading a file in flight synchronously cuts the pool's work items from 4.8 to 1.8 a file and moves the walk within its spread, and would read a paced source out of reach of its job's cancellation; not built. Handing files in flight to the pool in batches moves it neither, and slows the restore by interleaving the blobs' records. Which wakes the spinning saves is not attributed. |
