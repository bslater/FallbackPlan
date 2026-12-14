# ADR-0029 — Pipeline and service concurrency: the ordering barrier, the bound, and the order of work

**Status:** Accepted
**Date:** 2026-08
**Requirements:** NFR-PERF-001, NFR-PERF-002, NFR-PERF-007, NFR-PERF-013, NFR-OPS-001, NFR-OPS-004, NFR-SEC-003, NFR-PORT-004
**Related:** [ADR-0005](0005-aead-suite-and-nonce-construction.md), [ADR-0028](0028-service-boundary-and-deployment-topologies.md), [architecture 04 §5](../architecture/04-concurrency-and-publication.md#5-publication-order), [specification 05 §6](../../specifications/repository-format/05-blob.md), [phase-0 benchmarks](../phase-0-benchmarks.md)

---

## Context

Three requirements already assume a concurrent pipeline. **NFR-PERF-002**: "the
pipeline shall parallelise read, hash, compress, encrypt, and write while
preserving deterministic segment order", accepted when "restored bytes [are]
identical regardless of concurrency setting". **NFR-PERF-001** bounds memory by
"configured concurrency". **NFR-PORT-004** requires "bounded concurrency".
**NFR-OPS-001** requires *queue depth* to be observable.

None of it exists. Capture is one sequential `await foreach` over scan events;
there is no concurrency setting anywhere in `src/`; there is no queue to have a
depth. `CapturePolicy` has seven knobs and none of them is this one. The whole
tree contains no `Task.Run`, no `Task.WhenAll`, no `Parallel.*`, no `Channel<T>`,
no `SemaphoreSlim` — the only lock is `WriterSequence`'s.

Measured throughput is **≈51 MiB/s** (`fixed-v1`) and **≈37 MiB/s** (`cdc-v1`)
single-streamed on a 4-core container, against NFR-PERF-007's ≥400 MB/s on the
reference machine. That is roughly an order of magnitude, and the temptation is
to close it with threads.

The measurements say otherwise. Raw `fixed-v1` segmentation runs at **6.4 GiB/s**
— two orders of magnitude above the whole pipeline — so segmentation is not the
constraint, and neither is any other purely CPU-bound stage at these rates.
Three serial costs are visible in the code before any thread is added:

1. `FileArchiver` always constructs its blob writers **pinned**, so every data
   record costs a synchronous `fsync` *and* a full checkpoint sidecar rewrite
   (`File.WriteAllBytes` then `File.Move`) — about 128 of each per 128 MiB blob,
   both blocking calls inside `async` methods. `ManifestBuilder` passes no
   pinning and pays neither, which is why metadata is cheap and data is not.
2. Blob upload is `await`ed **inline in the archive loop**, so the entire
   pipeline stalls for the duration of every blob PUT — the largest structural
   stall in the design, and worst precisely where it matters most, on a slow or
   remote destination.
3. Each segment is hashed **twice** (segment identity, then the whole-file
   digest), and `RecordCipher.Seal` constructs a **new `AesGcm` per record**,
   paying a key schedule per record.

Parallelising an fsync-bound pipeline mostly multiplies fsyncs. So this ADR
settles the *shape* of concurrency — because the shape has correctness
consequences that must be decided before anyone writes the code — while
committing to fix the serial costs first.

There is also a second, independent axis that the service of ADR-0028 introduces:
how many *jobs* run at once, and what happens when a user asks for a restore
while a scheduled backup is running. That question did not exist when the CLI ran
one command and exited.

## Decision

### 1. The ordering barrier sits at ordinal assignment, and everything upstream may be concurrent

The load-bearing constraint is narrower than "the pipeline is ordered". What
correctness actually requires:

- **`(blob_key, ordinal)` must never cover two byte strings.** The ordinal is
  the AEAD nonce and is bound into the AAD (ADR-0005; specification 05 §6.1 calls
  this rule load-bearing and its violation "a catastrophic cryptographic failure
  under ordinary operating conditions"). `BlobWriter.AppendRecordAsync` derives
  the ordinal from `_entries.Count` and is **not re-entrant**: two concurrent
  callers race to the same ordinal, which is exactly the catastrophe.
- **Ordinals must be dense, ascending and gapless, with strictly increasing
  physical offsets**, because `BlobWriter.TryResume` walks the spool and rejects
  any gap, and specification 05 §3.1 requires the footer's record table to be in
  ascending ordinal order with increasing offsets.
- **A resumed blob must re-emit its sealed bytes verbatim** (NFR-SEC-003:
  "resume produces byte-identical blobs").

What correctness does **not** require, and which is therefore free:

- **Segment processing order within a file.** `SegmentReference` carries an
  explicit `(LogicalOffset, LogicalLength, ObjectId)`, and the manifest is
  validated on the *sortedness of the encoded list*, not on the order the
  segments were produced.
- Which blob a record lands in, where blob boundaries fall, and what salt a run
  draws — restart is explicitly permitted to differ.
- Which duplicate segment wins the within-session dedup race (identifiers are
  content-derived, so every winner yields identical bytes).
- The order of `walker.Files`, the `IndexEntry` list, and catalogue projection.
- The relative order of work across **sibling directories**, provided each
  directory's own frame closes with byte-sorted entries and before its parent's.

So the pipeline is staged, with one barrier:

```text
   read ──┐
   hash ──┼── CONCURRENT, bounded by the concurrency setting
compress ─┘
          │
    ╔═════▼══════════════════════════════════════════╗
    ║  ORDERED, single-threaded per blob writer:      ║
    ║  assign ordinal → encrypt → append → digest     ║
    ╚════════════════════════════════════════════════╝
          │
        seal ── upload  (CONCURRENT with the above, see §2)
```

> **Amended 2026-11 ([Amendment 11](#amendment-11-2026-11-the-barriers-three-hashes-run-beside-each-other)).** The digest step
> keeps its order but no longer has one thread to itself. For a large record the
> Merkle leaves and the spool write run beside the flat digest, and the
> whole-file hash beside the append. The barrier waits for all of them before
> the next record.
>
> **Related 2026-12 ([ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)).**
> The encrypt step of a format-3 data record seals the record's key, and that
> seal's key agreement no longer runs here. It is made ahead, on a producer of
> the session's own, and the barrier is left with the key derivation and the
> AEAD, which need the blob only the barrier chooses.
>
> **Amended 2026-12 ([Amendment 12](#amendment-12-2026-12-a-file-of-at-most-one-segment-is-not-staged)).**
> A file of one segment or none is not staged. There is nothing to overlap, so
> its segment runs the same stages in the same order on the task archiving the
> file, which is then the only thread touching the writer. The stages and their
> order are the diagram's; only the tasks between them are gone.
>
> **Related 2026-12 ([ADR-0229](0229-small-files-are-archived-several-at-a-time.md) §4).**
> "Single-threaded per blob writer" now holds across files as well as within
> one. Each writer takes one append at a time under a lock, whichever file
> asks, held across a blob's open, a record's append and a blob's seal. The
> barrier still orders one file's segments; the lock orders the files'
> appends against each other.

Encryption sits **below** the barrier, not above it, because it consumes the
ordinal it is nonced with. A design that encrypted concurrently would have to
reserve ordinals first and then reorder — buying little, since compression is
the expensive part, and risking the one mistake that is unrecoverable.

The scanner stays a single depth-first walk: its `Stack<Frame>` machine assumes
DFS order, and its byte-sorted sibling order is what the tree encoding requires.
Its per-entry metadata IO (stat, xattrs, hole probing, ADS enumeration) may
overlap the archiving of previously scanned files — the readahead is the
opportunity, not reordering the walk.

### 2. Upload leaves the archive loop

A sealed blob is handed to a bounded set of upload workers and the archive loop
continues. This is separable from §1 and is the larger win on any destination
slower than local NVMe.

The publication invariants are unchanged and must be enforced per blob rather
than per job: the covering **write intent must be durable before that blob's
PUT** (architecture 04 §4.2), and step 6's index deltas may not be published
until every blob they name is durable. With *N* uploads in flight the job's
completion barrier is "all uploads acknowledged", and each in-flight blob is
independently in the "durable but unreferenced" state the interruption matrix
already describes — a state row 4 of architecture 04 §5.1 covers, now reachable
*N* at a time.

### 3. One concurrency setting, defaulting to modest

A single **`Concurrency`** value joins `CapturePolicy`, bounding the concurrent
stage of §1 and the upload workers of §2 together, because NFR-PERF-001 bounds
memory by "configured concurrency" and two independent knobs would make that
bound unstatable. Memory is then `concurrency × segment size × a small constant`,
plus the blobs in flight — the property the memory-bound proof already measures.

The default must satisfy **NFR-OPS-004** ("defaults meet NFR-PERF-013 on a
4-core laptop") and **NFR-PERF-013** (a 25% CPU cap holds measured agent CPU
≤30% over any 60 s window). A backup that makes the machine unpleasant to use
gets switched off, and a switched-off backup protects nothing — so the default
is deliberately below the machine's capacity, and saturating hardware is an
opt-in for someone who has decided this machine is a backup machine.

`Concurrency = 1` must remain a valid, tested setting: it is the configuration
in which the ordering barrier is trivially satisfied, and it is the control case
for NFR-PERF-002's acceptance test.

### 4. Service-level concurrency: one writer, several jobs, explicit priority

ADR-0028 gives the service the sole writer role, which makes this a scheduling
question inside one process rather than a locking question across several.

- **Backup sets run one at a time by default.** They contend for the same disk
  and the same writer sequence, and two sets at once mostly makes both slower
  while doubling the memory bound. *(Superseded by Amendment 4 below: per-set
  archives dissolved the shared writer sequence, and the lane is now a
  configurable pool of 1..5 — [ADR-0047](0047-backup-pool-and-priorities.md).)*
- **Restore and verification are separately queued and may run alongside a
  backup.** A user waiting on a restore must not wait for a scheduled backup to
  finish; a restore is a read path and does not take the writer role.
- **A user-initiated operation outranks a scheduled one.** Where they contend,
  background work yields — the concrete meaning of NFR-PERF-013's "background
  activity shall observe configured limits".
- **Cancellation is a first-class command** (ADR-0028 §7), and it must land in
  the job journal. `JobState.Cancelled` exists in the vocabulary and is written
  nowhere in `src/`; today a cancelled job stays `Publishing` forever. A
  cancelled job records `Cancelled`, and the sequence numbers it allocated
  become void-delta obligations discharged by the next publication, exactly as a
  crash's would.

#### Amendment (2026-08): a third lane for fan-out

[ADR-0034](0034-hub-and-spoke-destinations.md) adds a kind of work the two
lanes above cannot honestly carry: copying a set's staging archive out to its
destinations. It takes no writer role — fan-out reads sealed, immutable objects
— so the writer lane is wrong for it; and it is long-running background
transfer that must never make a user's restore wait, so the reader lane is
wrong for it too. Fan-out therefore runs in its own **transfer lane**: one
worker to start (destinations mostly contend for the same uplink), at most one
queued-or-running job per `(set, destination)` so a slow destination coalesces
its backlog instead of queueing it — the coalescing rule of ADR-0027 §1,
applied to transfers — and the same yield-to-user-initiated priority as
everything else. Widening the lane per destination is the anticipated axis if
measurement ever shows independent links idling; it is not done speculatively.

#### Amendment 2 (2026-08): the transfer lane's premise, and the set gate

The paragraph above justified a free-running transfer lane on "fan-out reads
sealed, immutable objects". The staging trim ([ADR-0034 §6](0034-hub-and-spoke-destinations.md#6-the-costs-accepted))
quietly broke that premise: a retention apply now deletes historic data blobs
from staging, so staging is immutable per object but not per archive, and two
operations that each hold half the truth can run at once. The concrete hazard
is a lost blob: the trim verifies a replica holds it, a concurrent convergence
— computed against the staging archive the same pass's sweep is mutating, and
therefore against a narrower keep-set than the trim's entitlement — drops it
at the replica, and the trim then removes the staging copy of a blob that no
longer exists anywhere.

The rule: **a destructive retention apply and a sync for the same set are
mutually exclusive**, on a per-set gate the runtime owns. The asymmetry
matters as much as the exclusion. A sync *waits* for the gate — a retention
pass is minutes, and the sync was going to read the post-retention truth
anyway. A retention apply *tries* the gate and, when a sync holds it, runs
that set report-only and says so — a first sync can run for hours, and the
writer lane, where backups queue, must never stall behind one. Two
belt-and-braces guards back the gate for the mutations it cannot see: the
trim re-verifies each replica-probed copy at the moment of deletion, and both
convergence drop paths list staging immediately before condemning rather than
trusting an opening inventory an hours-long push has made stale.

> **Note (2026-12):** the staging trim this amendment was written against is
> removed, and no set stages
> ([ADR-0233 Amendment 13](0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed)).
> The first guard went with it. The gate stays: a retention apply still
> deletes from the set's archive, the snapshots its policy drops and what
> only they reach at each destination, and a sync draws its keep-set and
> its read-back sample from that archive. The second guard stands, read
> against the set's archive: a converge lists its source after the push
> and before it drops anything.
>
> **Note (2026-12, [ADR-0056 Amendment 5](0056-incremental-reconciliation.md#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop)):**
> a converge's drop half now lists only the phases in which its push half met
> a key to drop. The guard holds in each phase it lists. A key that became one
> to drop while the pass ran is kept, and the next pass drops it.

> **Amended (2026-10):** the gate keeps a sync from a retention apply, and
> keeps neither from the set's backup, which may be running beside both. A
> sync, retention, a snapshot deletion and a heal all used the backup's own
> catalogue connection, which is not safe to share between threads. Each
> now opens a connection of its own
> ([ADR-0010 Amendment 5](0010-local-store-separation.md#amendment-5-2026-10--a-sets-backup-has-the-catalogues-connection-to-itself)).

#### Amendment 3 (2026-08): a third scheduler phase, on the transfer lane

The pass had two phases — backups, then fan-out. It gains a third: the deep
sweep that re-reads a local-path replica's stored objects and checks them
against their seals ([ADR-0035 §4](0035-destination-fitness.md)). It attaches
after the fan-out wait, and it runs on the **transfer lane**.

Not the reader lane, which is the lane its work superficially resembles. A
reader-lane sweep would read the replica while a concurrent convergence is
putting and deleting in it — the reader lane runs alongside transfer by design
— and would manufacture failures out of a healthy destination, setting the pair
failed and raising a notice about damage that never existed. The transfer lane
is correct by serialisation for exactly the reason §4's fan-out is.

The cost is that the transfer lane still has one worker for the whole process,
so a long sweep would starve replication. That is why the sweep takes a bounded
budget per pass and resumes from a persisted cursor rather than running to
completion. The cursor exists more for this than for the coverage claim it also
supports.

#### Amendment 4 (2026-08): the writer lane becomes a pool, priorities enter the key, and a run can park

[ADR-0047](0047-backup-pool-and-priorities.md) revises §4's first bullet: the
writer lane is now a **pool** of 1..5 workers (`max_concurrent_backups`,
default 2), safe because §4's stated reason for serialising no longer holds —
under per-set archives (ADR-0034 §1) two sets share no writer sequence, no
spool and no catalogue, only the disk, and the cap plus the modest default are
the disk's guard. One run per set at a time survives as its own rule, enforced
by the journal. The queue's ordering widens from "user-initiated outranks
scheduled" to the full key `(initiation, -priority, arrival)` — a person still
outranks any priority, then the configured set or destination priority, then
arrival so nothing starves. And under priority pressure a running backup can
now **park**: ADR-0047 Amendment 1's pause gate sits inside §1's pipeline at
the scan loop's file boundary, suspending a run with its in-memory state held
and its worker freed, resuming it — not restarting it — when a slot frees.
The scheduler pass also stopped awaiting its own transfer phases inline
(`AgentPassResult.Transfers`), so due-ness evaluation is never hostage to a
multi-hour copy. The reader and transfer lanes stay one worker each, for this
record's original reasons.

#### Amendment 5 (2026-09): a queued cancel is immediate

Cancelling a job that had not started was truthful about the token and silent
about the state. The token flipped and the acknowledgement went out, but the
journal stayed `Pending` until a worker reached the job. Behind a long backup,
under a pool narrowed to one, that could be hours after the person clicked,
and it came with a `Scanning` flash on the way to `Cancelled`. A queued job
that knows how to record its own cancellation is now taken out of play at the
command. Its queue entry is removed, it is journalled `Cancelled` ("cancelled
before it started") there and then, the progress stream hears it, whoever is
awaiting the run's outcome is answered, and a second cancel gets the honest
not-found.

A job that has started keeps the cooperative path: cancellation remains a
command whose effect the runner records (§4). A job queued without the
callback keeps it too. It stays queued and runs, when its turn comes, with a
token already cancelled, and fan-out and the sweep rely on that, their
runners settling their own cancellation. Removing an entry leaves its
semaphore token behind, and a worker that wakes to it finds nothing queued
and waits again, as every lane's pump already does. If the cancelled arrival
had outranked a running backup, it may already have asked that run to park.
The run still parks at its next file boundary, and is resumed at once, since
nothing outranks it any more. The ask is not tracked well enough to withdraw,
and the park costs one boundary.

The line merged in at 9fb5ab6 had made this change as its own Amendment 4 to
this record, in the job scheduler this branch replaced. The merge kept this
branch's scheduler, so the change went with the other one, along with the
tests that held it, and the merge recorded that as a real loss. This amendment
builds it into the scheduler that stayed, and the tests are back:
`Hosts.Tests/JobSchedulerTests` drills the three cases against the queue, and
`Hosts.Tests/ServiceTests` drills the journal end to end.

#### Amendment 6 (2026-09): a job answers once it has left the queue

The coalescing rule counts a job as queued-or-running until a worker releases
its identity, and the worker released it only after the run had returned.
Fan-out and the sweep answered whoever was waiting on them from inside the
run, so for a moment after a sync said it was over, its pair still counted as
running. A request for the same pair in that moment was coalesced into a run
that had already finished, and came back with nothing queued. The next pass
picks the pair up again, so the scheduler lost nothing but a pass; a person
who pressed *sync now* was told the pair was already syncing, and nothing ran.
`Hosts.Tests/IncrementalSyncTests` caught it, asking for a sync straight after
the last one answered.

A queued job may now carry a settlement callback. The queue calls it on every
lane once the run has ended, however it ended, and only after the identity is
released. Fan-out and the sweep answer from it, a failed sync's exception
carried across unchanged. A job taken out of play before it started is not
settled; Amendment 5's callback is that job's ending. Backups and the command
jobs on the reader and writer lanes still answer from inside the run: their
identities are new every time, so nothing can be coalesced into one that has
finished. `Hosts.Tests/JobSchedulerTests` drills settlement on all three lanes,
including a run that throws.

#### Amendment 7 (2026-11): a stopping queue answers what it never started

The queue runs nothing it had not started by the time it stops. Each lane's
pump leaves its loop, and whatever was still queued was dropped without a
word. Amendment 5's callback, a job's own record of a cancellation before it
started, was called only by a cancel command. So a pass whose backup was still
queued when the service stopped waited for ever on an outcome nothing would
give.

Once its workers and parked runs have ended, so that nothing can start a job,
the stopping queue now takes every job still queued out of its lane and calls
its callback, once. A callback that throws is logged as the job's fault, as
settlement is, and is never thrown out of the stop. A job without the callback
keeps its path. Fan-out and the sweep are waited on under their askers' tokens,
and a pass's transfer phases under the service's stop.

> **Amended 2026-11 ([Amendment 8](#amendment-8-2026-11-the-stop-answers-a-queued-sync-through-a-callback-of-its-own)).**
> A person's sync waits under their own token, which the stop does not end. A
> queued job may now carry a callback of the stop's own. Fan-out's answers a
> sync the stop never started cancelled, and the backup's stop branch below
> moved into its own.

A backup answers whoever awaits it "cancelled", with "the service stopped
before it started". Its journal row is left as it was.
[ADR-0049](0049-service-lifecycle-hygiene.md) Decision 1 gives the
queued-but-never-started shutdown case to the next start's sweep, which lands
it on `FailedRecoverable` with a notice, because nobody cancelled it. So the
progress stream is not told otherwise, and no follow-up is asked of a queue
that would refuse it. A cancel at the command keeps Amendment 5's path. A pass
the stop has answered starts no transfer or drill phase, because the stop has
already counted the phases it waits for.

A backup asked of a queue that has stopped is refused. A fresh identity can
draw no other refusal, so the refusal is no longer read as one a job already
active draws. The asker is answered cancelled with the stop's words, and the
row begun for the ask settles `Cancelled`, as a refused row always has: the
ask never entered the queue.

`Hosts.Tests/JobSchedulerTests` drills the queue on every lane: each job it
never started is answered once and none runs, and a job it had started is not
answered that way. One job's callback throwing escapes nothing, and the jobs
behind it are still answered.
`Hosts.Tests/BackgroundWorkAtStopTests` drills the service. A pass whose backup
waits behind every held writer worker is answered at the stop and starts no
phase, and its row is `Pending` until the next start lands it on
`FailedRecoverable` with the notice. A backup asked of a stopped queue is
answered cancelled.

#### Amendment 8 (2026-11): the stop answers a queued sync through a callback of its own

Amendment 7 answered what the stopping queue never started only through a
job's record of its own cancellation. Fan-out has none, by Amendment 5's
design: a cancel command leaves a queued sync to run with its token already
cancelled, and the runner settles that. A person's *sync now* waits for each
pair's job under their own request's token, which the service's stop does not
end. So a sync still queued at the stop left the person waiting until their
request gave up. And a stopped queue's refusal of a new sync was read as the
one a pair whose sync is under way draws, so a sync asked during the stop was
told the pair was already syncing.

A queued job may now carry a callback for the stop alone. The stopping queue
calls it, once, in place of the cancel-before-start record, and falls back to
that record for a job without it. A cancel command never calls it. Fan-out's
answers whoever waits on the sync cancelled, so the person is told the
operation was cancelled and the pair's ledger says nothing of a sync that
never ran. A stopped queue's refusal of a new sync is answered the same way. A
coalesced pair still returns no task.

The backup's stop branch from Amendment 7 moved into its own stop callback,
unchanged in what it does: it answers the run's waiter with "the service
stopped before it started", and leaves the row to ADR-0049's sweep. Its
cancel-before-start record again records only a cancel at the command. The
pending-changes count carries no stop callback, and is answered through its
record at the stop as before. The sweep carries none either. Its only waiter
is a pass's transfer phase, which waits under the service's stop.

`Hosts.Tests/JobSchedulerTests` drills the queue. The stop answers a job it
never started through the stop's callback, not its cancel record. A cancel
command leaves a job carrying only the stop's callback to the cooperative
path. `Hosts.Tests/BackgroundWorkAtStopTests` drills the service. A person's
sync queued behind a held transfer lane is answered cancelled at the stop,
with the ledger unchanged. A sync asked of a stopped queue is answered
cancelled, not as already syncing.

#### Amendment 9 (2026-11): a sealed blob is forced to disk by its upload, not by the archive loop

§2 took the upload out of the archive loop; the seal before it stayed. Sealing
a data blob ends by forcing the blob's spool to disk, and the session seals from
its ordering barrier, so every seal stopped the one thread that appends records
for the flush of a whole blob, 64 MiB at the local default. In a sampled trace of
the memory gate's archive over 2 GiB that flush was a tenth of the busy samples.

The flush is kept, and so is its order: the sealed bytes on disk, then the
spool's checkpoint gone, then the put. A checkpoint gone over bytes not yet on
disk could be brought back by a crash after the blob was uploaded, and a resume
would then seal different records under ordinals the store's copy already used
(specification 05 §6.1). What changes is the thread that waits for it.

- `Repository.Packing/BlobWriter` seals a data blob for the session without
  forcing it to disk, and hands the open spool and its checkpoint to the sealed
  blob.
- `Repository.Packing/SealedBlob` forces the bytes to disk, closes the spool and
  deletes the checkpoint, once and under a lock, before it is first opened for a
  put. The session's upload worker asks for that before the intent and the put.
- A sealed blob dropped before it was made durable takes its checkpoint with its
  spool. Nothing uploaded it, and the run that sealed it did not finish. A
  session whose upload workers all died drops the blobs still queued as it
  ends, and a loop cancelled while it waited for room in the queue drops the
  blob in its hand, so none is held open against the session after it; a closed
  spool with no checkpoint was what such a blob left before, for the next
  session to sweep.
- Every other seal, the compactor's and the manifest builder's, seals and
  flushes on one thread as before.

A crash leaves only what it could leave before, in a wider window. A blob
waiting in the upload queue keeps its checkpoint, so after a crash its spool is
resumable state that nothing uploaded, the state a crash in the middle of a
seal always left. Several such checkpoints may be on disk at once. A session
resumes the first, and the sessions after it take the rest.

`Repository.Tests/SealedBlobFlushTests` holds the order and the thread: with the
one upload worker's first put held, the archive goes on sealing blobs into the
queue, each with its checkpoint, and no blob is put while its checkpoint is beside
it; and when that put fails instead, or the archive is cancelled while the loop
waits for the queue, the session ends holding none of the blobs it sealed open. `Repository.Tests/Packing/SpoolCheckpointTests` holds the
sealed blob's side of it. Over the memory gate's 4 GiB at cdc-v1's defaults the archive went at 161
and 162 MiB/s, where it went at 150 and 151 ([phase-2 benchmarks, sixth run](../phase-2-benchmarks.md#sixth-run--after-a-sealed-blob-was-forced-to-disk-by-its-upload)).

#### Amendment 10 (2026-11): a data blob's writer forces nothing to disk as it opens

A writer that pins its configuration wrote its envelope into the spool, forced
the spool to disk, and only then wrote the checkpoint beside it, so that a
checkpoint stood only over an envelope on disk. The session opens its writers
from the ordering barrier, so every blob waited there for the journal commit of
an envelope of about a hundred bytes. Once the cdc-v1 scan took its lookups four
bytes at a step, that was the barrier's largest item: 8.2% of the busy samples in
a trace of the memory gate's archive.

The flush protected resumability, not safety. What a power loss can leave of a
spool whose envelope never reached the disk is a spool gone, an empty one, or one
whose envelope was never filled in. A resume restarts the blob under a fresh
salt in each case, which is the safe failure (specification 05 §6.2) and reuses
no ordinal under a salt. So the writer now writes the envelope and the checkpoint
and forces nothing.

- A blob a power loss catches in its first moments restarts where it would have
  resumed.
- The seal's flush is untouched. The upload forces the sealed bytes to disk
  before the checkpoint goes and before the put (Amendment 9).
- The compactor and the manifest builder write no checkpoint, never flushed at
  open, and are unchanged.

`Repository.Tests/Packing/SpoolCheckpointTests` holds the three restarts. The
interruption suite, which kills the process at every step of publication, still
passes. Over the memory gate's 4 GiB at cdc-v1's defaults, alternated four times
with the tree before, the archive went at 361 to 402 MiB/s where it went at 339
to 353 ([phase-2 benchmarks, tenth run](../phase-2-benchmarks.md#tenth-run--after-a-blobs-writer-stopped-forcing-its-envelope-to-disk)).

#### Amendment 11 (2026-11): the barrier's three hashes run beside each other

After Amendment 10 the ordering barrier still bounded the pipeline, and about
three quarters of what it did was SHA-256 over nearly the same bytes three times,
one pass after another:

- the file's whole-file hash, over each segment's plaintext;
- the blob's flat digest, over each sealed record;
- the blob's Merkle leaves ([ADR-0065](0065-merkle-commitment-and-chunk-possession.md)), over the same record.

Between them it waited for the record's spool write. A trace of the memory gate's
archive put the barrier at three quarters of the wall time, with about two of
four cores busy.

None of the three needs another, and none changes what it reads. So the barrier
now runs them beside each other, and waits for all of them before it moves on:

- For a record of 256 KiB or more, the blob writer starts the spool write, hands
  the Merkle leaves to another thread and feeds the flat digest itself. It
  returns only once all three have finished.
- A segment of 256 KiB or more that needs a record has its whole-file hash fed
  on another thread beside its append, and the hash has finished before the
  barrier returns the segment's buffers.
- Below 256 KiB a record or segment is hashed as before, since SHA-256 over it
  costs less than handing it to another thread. So is a reused segment, whose
  append leaves nothing to run beside.

What §1 orders stays ordered. Each hash still takes one record or segment at a
time, in the reader's order. Each ordinal is still assigned, and each record
encrypted and appended, by the barrier alone. The session's record buffer is
sealed into again only once every reader of the record before has let go of it.

No buffer is held that was not already held, so the bound §3's setting states is
unchanged. The work is the same, done sooner. Where a background CPU limit is set
([ADR-0200](0200-the-background-cpu-limit.md)), it meters the process's CPU,
whichever thread spends it.

`Repository.Tests/EndToEnd/WholeFileHashTests` holds the whole-file hash at
fixed-v1's mebibyte and cdc-v1's defaults, new and changed, at one upload worker
and at eight. `Repository.Tests/Packing/BlobWriterAndReaderTests` holds each
blob's digest and root to its bytes, over records from a byte to past a leaf
sealed through one shared buffer. Over the memory gate's 4 GiB at cdc-v1's
defaults, alternated four times with the tree before, the archive went at 473 to
511 MiB/s where it went at 380 to 405 ([phase-2 benchmarks, eleventh run](../phase-2-benchmarks.md#eleventh-run--after-the-barriers-three-hashes-ran-beside-each-other)).
A trace after the change puts the barrier at about a third of the wall time and
the reader at about two thirds, so neither is now saturated.

#### Amendment 12 (2026-12): a file of at most one segment is not staged

§1 stages a file so that one segment's hashing, reuse test and compression run
while the barrier appends the segment before. A file of one segment has nothing
to overlap, but it still paid for the staging: a task for the barrier, a channel,
a yield to the thread pool before its one preparation, and the wakeups between
them, with the reader waiting on the barrier at the end. Most files are that
small. Timed with scratch probes on `restore-rate`'s publish of 80 000 files of
8 000 bytes, one file after another, the archive cost 143 µs a file: about 47
preparing the segment, 51 appending it, and most of the rest in the staging and
the waits between its tasks.

So the first two segments are read before anything is staged:

- **None or one:** the segment, if there is one, is prepared and appended on the
  task archiving the file, through the same preparation and the same
  hash-and-append the barrier runs, in the same order. Nothing yields, and no
  barrier task or channel is made.
- **Two or more:** both are handed to the pipeline, in order, and it reads on
  from the third, as before.

What §1 requires still holds. Ordinals are still assigned, and each record
encrypted and appended, by one thread at a time: the barrier for a staged file,
the file's own task for an unstaged one, and a session archives one file at a
time. Reuse from the prior version, by position and by content, and the dedup
gate's answer are the preparation's own, so they decide as they did. Two
segments are held before the pipeline starts, which it would have held in
flight anyway, so the bound §3's setting states is unchanged.

`Repository.Tests/EndToEnd/OneSegmentFileTests` holds it at fixed-v1 and
cdc-v1, through a count the session keeps of the files it staged:

- files of none, one byte, a thousand bytes and exactly one segment are not
  staged, hash as their bytes, write one record each, and read back as their
  bytes;
- a file of more than one segment is staged once and hashes as its bytes;
- an unchanged file of one segment, archived in a second session against its
  prior version, reuses its segment from that version without staging.

The same publish, alternated with the build before on memory-backed storage six
times at each format ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)):

- **Format 2:** 14.3 to 15.6 s where it took 16.1 to 19.9, medians 15.25 and
  17.0 s, about 22 µs a file and a tenth of the publish. Every run after was
  faster than every run before.
- **Format 10:** 13.7 to 19.5 s against 14.5 to 27.2. The container spread
  those runs too far for the ranges to separate; the medians were 16.2 and
  19.65 s.

The restore that follows did not move.

### 5. Progress is emitted, not inferred

The client contract needs per-job progress that nothing currently produces.
`IPublicationObserver` is nine payload-free callbacks serving the interruption
harness — a ten-hour tree backup fires nine of them — and `EngineDiagnostics` is
job-anonymous by enforced policy (NFR-PRIV-002), so neither can be bent into a
progress feed.

The engine therefore emits **progress events carrying job identity, the
architecture 10 §3 state, and counts** (files and bytes seen, done, reused,
failed). Two constraints:

- Progress events are a **client-facing channel, not telemetry**. They may carry
  job identity because they travel to an authenticated local or paired client;
  the OTel instruments keep their four-attribute allowlist untouched. Conflating
  the two is how a path or a filename would end up in a metrics backend.
- The **10 §3 states become real**. Eight of fourteen are currently written
  nowhere; a pipeline that reports `Scanning` and then nothing for ten hours is
  the reason the state machine was specified in the first place.

### 6. Order of work: measure, remove serial cost, then parallelise

Stated as a decision because the sequence is the point:

1. **Measure first** — establish where the ≈51 MiB/s actually goes, on the
   reference machine rather than a container, with the pinned-mode fsync,
   checkpoint rewrite, inline upload, double hash and per-record `AesGcm` each
   attributed.
2. **Remove serial cost** — pinning is a *policy* (resumability of data blobs),
   not a physical necessity, and its cost per record was never measured against
   its benefit; upload can leave the loop (§2) without any of §1's machinery;
   the second hash and the per-record cipher construction are ordinary
   optimisations.
3. **Then parallelise** under §1 and §3, against a bottleneck that has been
   measured rather than assumed.

> **Amended 2026-11 ([Amendment 9](#amendment-9-2026-11-a-sealed-blob-is-forced-to-disk-by-its-upload-not-by-the-archive-loop)).**
> Step 2's serial costs had one more: the flush that ends a data blob's seal,
> which ran on the ordering barrier. It runs on the upload worker now, before
> the put, in the same order.
>
> **Amended 2026-11 ([Amendment 10](#amendment-10-2026-11-a-data-blobs-writer-forces-nothing-to-disk-as-it-opens)).** And one at the other end: the
> flush of the envelope as each writer opened. It is gone, since a resume
> restarts a blob whose envelope never reached the disk.

`ThroughputBenchmarks` — named in the traceability matrix for NFR-PERF-007 and
**never written** — is step 1's deliverable, and must report throughput at
several concurrency settings so NFR-PERF-002's acceptance is a measurement
rather than an assertion.

## Consequences

**Positive.** The one mistake that cannot be recovered from — two records under
one `(blob_key, ordinal)` — is placed behind a barrier stated in the design
rather than discovered in review. The correctness boundary is written down
precisely, so a future contributor can see that reordering segments *within a
file* is free while reordering *records into a blob* is catastrophic. Upload
leaving the archive loop helps most on the destinations that need it most.
Bounding concurrency, memory and CPU with one setting keeps NFR-PERF-001
statable. And the sequencing means the first performance work is aimed at
measured cost.

**Negative.** A staged pipeline with a reorder barrier is materially more complex
than an `await foreach`, and it makes the interruption matrix larger: *N*
in-flight blobs multiply the "durable but unreferenced" states, and multiple
simultaneously-open spools break `BlobWriter.TryResume`'s assumption that a spool
directory holds at most one checkpoint — a method with **no production caller
today**, so resumption must be wired up and re-proved as part of this, not
assumed. Progress events are a new client-facing surface with its own privacy
obligations, adjacent to but deliberately not part of the telemetry allowlist.
Deferring parallelism behind measurement means the throughput gap closes later
than it otherwise might.

**Neutral.** The repository format is untouched: this changes how bytes are
produced, never what they are. `Concurrency = 1` reproduces today's behaviour.
Repository-level multi-writer semantics are unaffected.

### Amendment (2026-09): the CPU cap this record anticipated was never built

> **2026-09, scoped to this amendment.** One of the four now exists. The
> **time window** was built as [ADR-0069](0069-the-background-window.md), and
> it was built out of this record's own machinery rather than beside it: the
> pause gate §4 gives a running capture is what a closing window asks for, and
> [ADR-0047](0047-backup-pool-and-priorities.md)'s max-pause cap — which
> self-cancels a long-parked run into the interruption-safe re-run path — is
> exactly the behaviour a closure lasting all night needs, already written and
> already tested. So the sentence below should be read as naming **three**
> limits that do not exist, not four, and the last paragraph's "scoped
> decision somebody takes on purpose" is what taking one looked like. What the
> paragraph says about the CPU cap in particular is unchanged: its acceptance
> is machine-dependent in a way this project cannot settle from a container,
> and it is the figure NFR-PERF-007 already discounts for the same reason.

> **2026-09, scoped to this amendment ([ADR-0074](0074-background-byte-rate-limits.md)).**
> Two more exist: the **disk** and **network** limits, as byte rates. They are
> the installation's source-read limit and a destination's transfer limit,
> and they pace the same scheduler-started work the window governs, never a
> person. So the sentence below now names **one** limit that does not exist:
> the CPU cap, for the reason the paragraph above gives. Neither rate bounds
> CPU, and `CapturePolicy.Concurrency` still bounds parallel work rather than
> CPU.

> **2026-11, scoped to this amendment ([ADR-0200](0200-the-background-cpu-limit.md)).**
> The last exists: the **CPU limit**, a share of the machine's processors held
> against the service's own processor time. The paragraph above is still right
> that its acceptance is machine-dependent; what changed is that the limit was
> separated from that measurement. The meter is injected and the arithmetic
> over it is proved, while the real-machine figure stays unmeasured, as
> NFR-PERF-007's is. So the sentence below names none of the four as missing.
> `CapturePolicy.Concurrency` still bounds parallel work, and the CPU limit is
> what bounds CPU.

§3's default was chosen to satisfy **NFR-OPS-004** and **NFR-PERF-013**, and
the 2026-08 amendment above ends by saying that "NFR-PERF-013's CPU cap
should be measured against that rather than assumed from the number".
Measuring it, in the round that filled the last unmeasured performance rows,
found there is nothing to measure: **none of the four limits NFR-PERF-013
names — CPU, disk, network, time window — exists anywhere in `src/`.**

`CapturePolicy.Concurrency` is the only configured bound in the product, and
it bounds *parallel work* and the memory that follows from it. It is not a
CPU cap, and this record should not be read as implying one: the sentence
above asks for a measurement of something a reader could reasonably think
exists.

What §4 *does* deliver against NFR-PERF-013 is its other clause, and this
record already states it plainly — **"a user-initiated operation outranks a
scheduled one. Where they contend, background work yields — the concrete
meaning of NFR-PERF-013's 'background activity shall observe configured
limits'"** — built as [ADR-0047](0047-backup-pool-and-priorities.md)'s
priorities and pause gate. So the requirement is *partly built*, and the half
that is missing is the half its acceptance criterion is written about.

A configured CPU, disk, bandwidth or time-window plane is a feature with its
own contract surface and console control, and its acceptance ("with a 25%
CPU cap, measured agent CPU stays ≤ 30% over any 60 s window") is
machine-dependent in a way this project cannot settle from a container. It is
named as a scoped decision somebody takes on purpose, rather than left
looking like a measurement nobody got round to.

## Alternatives considered

**Parallelise per file rather than within one.** Archive several files
concurrently into one blob writer. Rejected: it puts concurrent callers straight
onto the non-re-entrant `AppendRecordAsync`, which is the catastrophic race, and
solves nothing that §1 does not solve more safely.

> **Revisited 2026-12 ([ADR-0229](0229-small-files-are-archived-several-at-a-time.md)).**
> For small files it solves what §1 cannot: a file of one segment has nothing
> for §1 to overlap. ADR-0229 archives small files several at a time, at most
> the concurrency setting of them. The race this paragraph names is still
> excluded: each blob writer takes one append at a time across files, behind a
> lock held for the append and nothing longer. Large files are still captured
> alone.

**A blob writer per worker.** Gives each worker its own ordinal space and salt,
which is legal — `N` concurrent writers must produce pairwise-distinct salts, and
NFR-SEC-003 already anticipates exactly that. Not chosen *now* because it
multiplies open spools, in-flight intents and partially filled blobs (hurting
blob fill, which NFR-PERF-008 cares about), and because §6 says the current
bottleneck is not the ordered stage. It remains the natural next step if
measurement shows the barrier is the constraint, and §1's shape does not preclude
it.

**Reserve ordinals, encrypt concurrently, append in order.** Legal, and it moves
encryption above the barrier. Rejected for now: encryption is not where the time
goes at these rates, and it puts the nonce-assignment invariant into the hands of
a reorder buffer for a gain that has not been measured.

**Add threads first, measure later.** The fastest-looking path. Rejected: the
pipeline is currently doing ~128 fsyncs and ~128 sidecar rewrites per blob, and
concurrency multiplies that work rather than removing it. Optimising the wrong
layer first also makes the real cost harder to see afterwards.

**Leave the pipeline sequential and declare NFR-PERF-002 aspirational.**
Rejected: the requirement has an acceptance criterion and a phase, and a
requirement nobody intends to meet should be deleted rather than left to imply a
guarantee that is not tracked.

## Implementation status (2026-08)

**All of it is built.**

§3's `Concurrency` setting, validated on `CapturePolicy` with `1` a tested value.
§4's service-level scheduling — the writer pool of Amendment 4 (formerly
sets serialised), read work in its own lane, user-initiated work ahead of
scheduled with priorities beneath it, and cancellation recording
`JobState.Cancelled` — with §4's full acceptance now held by tests: the five
T-2 cancellation tests (`InterruptionTests/CancellationTests`,
`Hosts.Tests/ServiceTests`), and "discharged by the next publication, exactly
as a crash's would" held **in the same process** by
`InterruptionTests/SequenceAccountingTests` after the base-hardening round
made `WriterSequence` read its live pending set. §5's progress events, with
the states beyond `Scanning` actually emitted. §6's order of work, all three
steps, with results in [`phase-2-benchmarks.md`](../phase-2-benchmarks.md).

§2's upload workers: a sealed blob is handed to a bounded worker set and the
archive loop continues, with the covering intent made durable per blob before
its own PUT.

§1's staged pipeline: content id, prior-version reuse, object id, the dedup claim
and compression run concurrently; assign ordinal → encrypt → append → digest stay
strictly ordered on one thread. Ordering is by construction rather than
reconstruction — segments enter a bounded channel in reader order and the barrier
takes them out in it — so the reorder buffer this ADR anticipated is the channel
itself. The reader stays single-threaded, as §1 requires and `CdcSegmentReader`'s
rolling window makes mandatory.

> **2026-11-29.** Not the window: the fingerprint at a position is a function of
> the 64 bytes ending there alone. What keeps the reader on one thread is the
> cut, since each segment begins where the one before it ended. The reader now
> rolls only from each segment's minimum, which no earlier position can end, and
> scans half as fast again for it ([phase-2 benchmarks, fifth run](../phase-2-benchmarks.md#fifth-run--after-the-cdc-v1-reader-stopped-rolling-below-each-minimum)).
> It now takes the rolling step's push lookups four bytes at a time, each
> indexed from the state before the four, and scans twice as fast again; the
> cut still holds it to one thread ([phase-2 benchmarks, ninth run](../phase-2-benchmarks.md#ninth-run--after-the-cdc-v1-scan-took-its-lookups-four-bytes-at-a-step)).

Three things the implementation decided that the decision did not.

**The second hash was the bigger serial cost, not the cipher.** §6 step 2 named
the per-record `AesGcm` construction and "the second hash" together. The cipher
measured below the noise, which was reported as a result. The second hash — a
per-segment SHA-256 running on the same thread as the whole-file SHA-256 — moved
above the barrier with the rest of the concurrent stage, and the combined effect
more than doubled throughput.

> **2026-11-29.** The whole-file SHA-256 has moved since, from the reader's
> thread to the barrier. The barrier sees every segment in the reader's order,
> reused ones included, and holds each one's plaintext until it returns the
> buffer. It is still one pass, in order, on one thread, but it now runs beside
> the reader's scan, cdc-v1's serial floor, rather than after it ([phase-2
> benchmarks, eighth run](../phase-2-benchmarks.md#eighth-run--after-the-whole-file-hash-left-the-readers-thread)).
>
> **Amended 2026-11 ([Amendment 11](#amendment-11-2026-11-the-barriers-three-hashes-run-beside-each-other)).** It is still one
> pass, in order, but no longer always on one thread. A segment of 256 KiB or
> more that needs a record is hashed on another thread beside its append, and
> the barrier waits for the hash before it returns the segment's buffers.

**`Concurrency = 1` is no longer strictly serial**, and this is worth being
explicit about. The channel holds `Concurrency + 1` items, so at 1 one segment is
hashed and compressed while the previous one is appended. The barrier is still a
single thread, so everything §1 protects still holds, and this mirrors what §2's
upload channel already does for the same reason. But a reader who takes "1" to
mean "one thing at a time" would be wrong, and NFR-PERF-013's CPU cap should be
measured against that rather than assumed from the number.

**Alternative "reserve ordinals, encrypt concurrently" stays rejected**, and the
measurement supports it: with compression moved off the ordered stage, the
barrier is not the constraint at these rates.

**Q20 is [closed](../open-questions.md#closed)**, and by measurement rather than
opinion on both halves. **`Concurrency` stays at 2**: it was chosen below a
4-core laptop's capacity because a backup that makes the machine unpleasant to
use gets switched off, and a switched-off backup protects nothing — and 360.8
MiB/s at 2 against 356.9 at 4 says the reasoning cost nothing, because with a
single-threaded reader and a single-threaded barrier there is little left to give
the concurrent stage anyway. **Pinning survives** too, at one `fsync` and one
sidecar write per blob rather than per record; at that price whether it earns its
cost is no longer a question worth asking.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Written alongside ADR-0028, after benchmarks showed the gap is serial cost rather than thread count |
| 2026-08 | Accepted | The shape is settled; §6's sequence is under way and its status is recorded above |
| 2026-08 | Accepted | §6 steps 1 and 2 measured; Q20 closed on both halves, with the concurrency default and pinning's cost each settled by a number |
| 2026-08 | Accepted (amended) | §4 gains the transfer lane: fan-out to destinations is neither writer nor reader work, coalesced per `(set, destination)` ([ADR-0034](0034-hub-and-spoke-destinations.md)) |
| 2026-08 | Accepted (amended) | Amendment 3: the pass gains a third phase — the scheduled deep sweep — on the transfer lane, bounded and resumable so one worker still serves replication ([ADR-0035](0035-destination-fitness.md)) |
| 2026-08 | Accepted (amended) | Amendment 4: the writer lane is a pool of 1..5 with priorities in the queue key and a pause gate at the pipeline's file boundary, and the pass no longer awaits its transfer phases ([ADR-0047](0047-backup-pool-and-priorities.md)) |
| 2026-09 | Accepted (amended) | The 2026-09 amendment: NFR-PERF-013's CPU cap was never built, and neither were its disk, network or time-window limits — `Domain/Configuration/CapturePolicy`'s `Concurrency` is the only configured bound and bounds parallel work rather than CPU. The requirement's yielding half is built; its measurable half does not exist |
| 2026-09 | Accepted (amended) | One of the four is now built: the **time window** ([ADR-0069](0069-the-background-window.md)), out of this record's own §4 pause gate rather than beside it. CPU, disk and network remain unbuilt, and the CPU cap's acceptance stays machine-dependent in a way a container cannot settle |
| 2026-09 | Accepted (amended) | Amendment 5: a job cancelled before it has started is taken out of the queue and journalled `Cancelled` at the command, when it carries its own record of cancellation; started jobs, and queued ones without that record, keep the cooperative path. `Agent/JobScheduler`, `Agent/Scheduler`; `Hosts.Tests/JobSchedulerTests` |
| 2026-09 | Accepted (amended) | Amendment 6: a job answers whoever waits on it only once the queue has released its identity, so the next request for the same pair is queued rather than coalesced into a run that has already ended. `Agent/JobScheduler`, `Agent/FanOut`, `Agent/ReplicaSweepJob`; `Hosts.Tests/JobSchedulerTests` |
| 2026-09 | Accepted (amended) | Two more of the four are built: the **disk** and **network** limits ([ADR-0074](0074-background-byte-rate-limits.md)), byte rates pacing the same scheduler-started work the window governs. CPU alone remains unbuilt, for the reason the amendment gives |
| 2026-10 | Accepted (amended) | Amendment 2 notes that the set gate keeps neither a sync nor a retention apply from the set's backup. The jobs that run beside a backup now use catalogue connections of their own ([ADR-0010 Amendment 5](0010-local-store-separation.md#amendment-5-2026-10--a-sets-backup-has-the-catalogues-connection-to-itself)), held by `ArchitectureTests/CatalogueConnectionTests` |
| 2026-11 | Accepted (related) | [ADR-0049 Amendment 2](0049-service-lifecycle-hygiene.md#amendment-2-2026-11--nothing-started-beside-the-queue-outlives-a-stop): a command waiting on a job in the reader or writer lane is answered cancelled once the queue stops, since the queue still runs nothing it had not started by then. `Agent/ServiceCommandHandler`; `Hosts.Tests/BackgroundWorkAtStopTests` |
| 2026-11 | Accepted (amended) | Amendment 7: a stopping queue answers each job it never started through its callback once its workers have ended; a backup's waiter is answered cancelled ("the service stopped before it started") and its row is left to ADR-0049's sweep; a pass the stop has answered starts no phase; a backup asked of a stopped queue is answered cancelled, not as already running. `Agent/JobScheduler`, `Agent/Scheduler`; `Hosts.Tests/JobSchedulerTests`, `Hosts.Tests/BackgroundWorkAtStopTests` |
| 2026-11 | Accepted (amended) | Amendment 8: a queued job may carry a callback for the stop alone, which the stopping queue calls in place of the cancel-before-start record and a cancel command never calls; fan-out's answers a person's sync the stop never started cancelled, a stopped queue's refusal of a sync is no longer read as one already under way, and the backup's stop branch moved into its own. `Agent/JobScheduler`, `Agent/FanOut`, `Agent/Scheduler`; `Hosts.Tests/JobSchedulerTests`, `Hosts.Tests/BackgroundWorkAtStopTests` |
| 2026-11 | Accepted (amended) | The last of the four is built: the **CPU limit** ([ADR-0200](0200-the-background-cpu-limit.md)), a share of the machine's processors held against the service's own processor time at the seams the byte limits pace, never a person; the arithmetic is proved over an injected meter and the real-machine figure stays unmeasured |
| 2026-11 | Accepted | Implementation status: what keeps the reader on one thread is the cut, not the window, and the cdc-v1 reader rolls only from each segment's minimum ([phase-2 benchmarks, fifth run](../phase-2-benchmarks.md#fifth-run--after-the-cdc-v1-reader-stopped-rolling-below-each-minimum)) |
| 2026-11 | Accepted (amended) | Amendment 9: a sealed data blob is forced to disk by its upload, before the intent and the put, rather than by the ordering barrier that sealed it; the order on disk is unchanged |
| 2026-11 | Accepted (amended) | Amendment 10: a data blob's writer forces nothing to disk as it opens, since a resume restarts a blob whose envelope never reached the disk; the seal's flush is unchanged |
| 2026-11 | Accepted | Implementation status: the whole-file hash is fed at the barrier, in the reader's order, rather than on the reader's thread, so it runs beside the scan; held by `Repository.Tests/EndToEnd/WholeFileHashTests` |
| 2026-11 | Accepted | Implementation status: the cdc-v1 scan takes its push lookups four bytes at a step, every one indexed from the state before the four, and scans twice as fast; held by `Repository.Tests/Segmentation/RabinFingerprintTests` and the conformance vectors |
| 2026-11 | Accepted (amended) | Amendment 11: for a record or segment of 256 KiB or more, the barrier's three hashes and the record's spool write run beside each other, and the barrier waits for all of them before it moves on; what §1 orders stays ordered; held by `Repository.Tests/EndToEnd/WholeFileHashTests` and `Repository.Tests/Packing/BlobWriterAndReaderTests` |
| 2026-12 | Accepted (related) | [ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md): the key agreement that seals a format-3 data record's key is made ahead, off the ordering barrier, which keeps the key derivation and the AEAD; §1's order is unchanged |
| 2026-12 | Accepted (amended) | Amendment 12: a file of at most one segment is not staged; its segment is prepared and appended on the task archiving it, through the same stages in the same order, and a file of two segments or more is staged as before; held by `Repository.Tests/EndToEnd/OneSegmentFileTests` |
| 2026-12 | Accepted (related) | [ADR-0229](0229-small-files-are-archived-several-at-a-time.md) revisits the rejected alternative of per-file parallelism for small files only. At most the concurrency setting of them are in flight, recorded in walk order, with one appender per blob writer under a lock. Specified only |
| 2026-12 | Accepted (related) | [ADR-0229](0229-small-files-are-archived-several-at-a-time.md) §4 is built: each blob writer takes one append at a time under a lock, across files as within one; held by `Repository.Tests/EndToEnd/FilesAtOnceTests` |
| 2026-12 | Accepted (noted) | Amendment 2's set gate outlives the staging trim it was written against ([ADR-0233 Amendment 13](0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed)): a retention apply still deletes from the set's archive, and a sync reads it. `Agent/ServiceRuntime` holds the gate; `Replication/StoreToStoreCopier` lists its source before it drops |
| 2026-12-14 | Accepted (noted) | Amendment 2's second guard holds for every phase a converge's drop half lists, and the drop half lists only the phases in which the push half met a key to drop ([ADR-0056 Amendment 5](0056-incremental-reconciliation.md#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop), `Replication/StoreToStoreCopier`) |
