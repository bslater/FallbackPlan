# Phase 2 benchmarks — throughput, attributed

**Status:** F1 and G2 measured on a container; the reference-machine run is still owed · **Requirement:** NFR-PERF-007 · **Decision:** [ADR-0029 §6](adr/0029-pipeline-and-service-concurrency.md)

---

ADR-0029 §6 makes measurement step 1 and says why: the pipeline is doing about
128 `fsync`s and 128 checkpoint sidecar rewrites per blob, and *"parallelising an
fsync-bound pipeline mostly multiplies fsyncs"*. So this is what the throughput
work is aimed at, taken before any of it.

```
dotnet run --project tests/FallbackPlan.PerformanceTests -c Release -- throughput 32
```

The argument is MiB per configuration. Every table on this page was taken at 32;
the command here said 64 until the third run noticed the tables could not have
been produced by it.

## First run

Container, 4 logical cores, 32 MiB per configuration. **Not the reference
machine** — NFR-PERF-007's ≥400 MB/s target is stated against that, and this is
not it. These numbers are for comparing configurations against each other, which
is what attribution needs.

| Configuration | MiB/s |
|---|---|
| fixed-v1, concurrency 1 | 60.6 |
| fixed-v1, concurrency 2 | 61.3 |
| fixed-v1, concurrency 4 | 73.8 |
| fixed-v1, concurrency 8 | 82.1 |
| cdc-v1, concurrency 1 | 56.8 |
| cdc-v1, concurrency 4 | 59.1 |
| fixed-v1, no compression | 87.2 |

## Second run — after upload left the archive loop

Same machine and inputs, after ADR-0029 §2 landed.

| Configuration | before | after |
|---|---|---|
| fixed-v1, concurrency 1 | 60.6 | 60.1 |
| fixed-v1, concurrency 2 | 61.3 | 68.3 |
| fixed-v1, no compression | 87.2 | 71.6 |

**Against `NullObjectStore` the change is a wash, and that is the expected
result.** That store consumes and discards, so a PUT costs nothing and cannot
stall a loop; removing a stall that was not there buys nothing.

### The rows that can see it

`SlowObjectStore` imposes a fixed latency per PUT, and the `stalled` column
reports the total it imposed. When that exceeds what the run could have absorbed
serially, the uploads provably overlapped the archive loop — they could not
otherwise have fitted.

| Configuration | seconds | MiB/s | stalled |
|---|---|---|---|
| fixed-v1, concurrency 1 (free store) | 0.63 | 50.5 | — |
| slow store 200 ms, concurrency 1 | 0.67 | 48.0 | **0.40** |
| slow store 200 ms, concurrency 2 | 0.69 | 46.5 | **0.40** |
| slow store 200 ms, concurrency 4 | 0.65 | 49.3 | **0.40** |

0.40 s of store latency lands inside a 0.67 s run. Inline — the behaviour this
replaced — the same work would have taken about 0.63 + 0.40 = **1.03 s**, and
throughput would have fallen from 50.5 to roughly 31 MiB/s. It did not fall: it
went to 48.0, within the run-to-run noise of the free store. The stall is gone,
and the arithmetic rather than the assertion says so.

The effect scales with how slow the destination is and how many blobs a job
seals, which is why the claim was always about remote destinations and never
about local NVMe.

What the run *did* catch is worth more than a number: the first version sized
the hand-off channel at exactly `Concurrency`, so at 1 the archive loop and the
single upload worker ran in lock-step and throughput fell to **36.2 MiB/s** —
materially *worse* than the inline upload it replaced. Capacity is now
`Concurrency + 1`, which is what makes a hand-off a hand-off rather than a
rendezvous. The memory bound stays statable; it is bounded by a number the
setting still names.

## Third run — after F1 removed the per-record `fsync` and sidecar rewrite

**A different container from the two runs above, so this section stands alone.**
Its absolute numbers are roughly twice theirs — 127 MiB/s where the first run saw
60.6 — because the machine is faster, not because anything got twice as quick.
Read the before and after columns below against each other and against nothing
else on this page.

Method, because the result depends on it. Both sides were built from the same
tree: `786324f` (the commit before F1) against the branch tip, with
`git diff` confirming the benchmark harness byte-identical between them, so the
comparison measures the product rather than the instrument. **Ten sweeps per
side** — five run before-then-after, five run after-then-before. The second
ordering is the point: alternating sides guards against drift over time but not
against position within a round, and running the baseline first every time would
let a warm page cache read as an improvement. Medians of all ten, with the full
range in brackets.

| Configuration | before | after | change |
|---|---|---|---|
| fixed-v1, concurrency 1 | 127.0 (111–135) | 136.2 (99–141) | **+7%** |
| fixed-v1, concurrency 2 | 132.9 (88–142) | 140.1 (131–144) | **+5%** |
| fixed-v1, concurrency 4 | 159.2 (111–174) | 175.7 (166–190) | **+10%** |
| fixed-v1, concurrency 8 | 165.2 (113–176) | 192.1 (178–195) | **+16%** |
| cdc-v1, concurrency 1 | 95.6 (76–102) | 102.3 (97–107) | **+7%** |
| cdc-v1, concurrency 4 | 100.7 (89–103) | 105.0 (96–107) | **+4%** |
| fixed-v1, no compression | 202.9 (158–215) | 225.6 (213–246) | **+11%** |
| slow store 200 ms, concurrency 1 | 64.5 (59–65) | 65.6 (64–66) | +2% |
| slow store 200 ms, concurrency 2 | 83.4 (71–85) | 85.8 (73–88) | +3% |
| slow store 200 ms, concurrency 4 | 78.3 (71–86) | 85.5 (69–89) | +9% |

**The result is the unanimity, not any single row.** Look at the brackets: the
before column swings as much as 40% of its own median, which is wider than most
of the changes beside it, so no individual percentage here is safe on its own.
What is not noise is that **all ten configurations improved, in both run
orders** — twenty comparisons, twenty the same direction. Noise does not do that.

The largest gains sit at high concurrency (+16% at 8) and with compression off
(+11%), which is the shape the change predicts: the more the pipeline could
otherwise be doing per second, the more a synchronous `fsync` and a whole-file
sidecar rewrite per record were in the way.

**The three slow-store rows say almost nothing, as expected**, and are kept
because a row that cannot show an effect is worth seeing. At 200 ms per PUT the
store dominates, so removing microseconds of spool work moves +2% and +3%; the
+9% at concurrency 4 is inside that row's own spread.

### The quieter finding, which may be the better one

The before side is not just slower, it is **far less predictable**. Spread across
ten runs, as a percentage of the median:

| Configuration | before | after |
|---|---|---|
| fixed-v1, concurrency 2 | 40.6% | **9.4%** |
| fixed-v1, concurrency 4 | 40.2% | **14.2%** |
| fixed-v1, concurrency 8 | 38.1% | **9.2%** |
| cdc-v1, concurrency 1 | 27.3% | **10.1%** |
| fixed-v1, no compression | 28.2% | **14.3%** |

Seven of the ten configurations tightened. That is what removing an `fsync` from
a hot loop should do and is hard to explain any other way: `fsync` latency is a
function of disk scheduling and journal commits rather than of the work being
done, so a pipeline issuing thousands of them inherits the disk's variance.
A backup whose throughput is predictable is worth something on its own, and this
was not the property the change was aimed at.

One caveat kept in view: the sweep pins `TargetSizeBytes` to 8 MiB, so a blob
holds far fewer records than the "~128 `fsync`s per 128 MiB blob" figure quoted
at the top of this page. The rate per mebibyte is what is unchanged, and what
these rows see.

**Still a container, still not the reference machine.** NFR-PERF-007's ≥400 MB/s
target is stated against that machine and remains untested.

## Fourth run — after G2 staged the pipeline

Same container as the third run, same method: both sides built from one tree with
`ThroughputBenchmarks` confirmed byte-identical between them, ten sweeps per side,
five run before-then-after and five after-then-before. Medians of all ten, full
range in brackets.

| Configuration | before | after | change |
|---|---|---|---|
| fixed-v1, concurrency 1 | 140.1 (117–142) | 320.9 (298–357) | **+129%** |
| fixed-v1, concurrency 2 | 139.4 (121–144) | 360.8 (341–415) | **+159%** |
| fixed-v1, concurrency 4 | 166.9 (156–186) | 356.9 (310–419) | **+114%** |
| fixed-v1, concurrency 8 | 186.1 (168–200) | 459.8 (321–535) | **+147%** |
| cdc-v1, concurrency 1 | 102.2 (96–104) | 137.7 (133–144) | **+35%** |
| cdc-v1, concurrency 4 | 104.2 (98–106) | 142.5 (127–150) | **+37%** |
| fixed-v1, no compression | 232.9 (145–242) | 343.6 (328–377) | **+48%** |
| slow store 200 ms, concurrency 1 | 65.5 (64–66) | 72.1 (69–73) | +10% |
| slow store 200 ms, concurrency 2 | 87.1 (84–88) | 116.6 (98–120) | **+34%** |
| slow store 200 ms, concurrency 4 | 87.3 (82–90) | 114.8 (110–121) | **+32%** |

**Unlike the F1 measurement, this one does not need the unanimity argument.**
There the per-row change sat inside the run-to-run spread and only the direction
across all rows was safe to report. Here the before and after ranges do not
overlap on any row — fixed-v1 at concurrency 2 ranges 121–144 before and 341–415
after — so each figure stands on its own. Ten of ten configurations improved, in
both run orders, as before.

**fixed-v1 throughput roughly doubled.** Two things did that: compression left
the serial path, and so did the per-segment SHA-256. That second one is the
"second hash" ADR-0029 §6 step 2 named and F1 did not reach — the pipeline was
running two SHA-256 passes over every byte on one thread, the whole-file hash and
the content id, and only the whole-file hash has to be there.

**cdc-v1 gains much less (+35% against fixed-v1's +129%)**, and the reason is
structural rather than incidental: `CdcSegmentReader`'s rolling window chains
across segment boundaries, so the reader cannot be parallelised at all and stays
the whole serial floor. Segmentation was measured at 6.4 GiB/s in isolation, so
this is not the Rabin scan being slow — it is that under cdc-v1 more of the
remaining work is on the one thread that cannot move.

> **2026-11-29: two corrections to the paragraph above.** The 6.4 GiB/s is
> fixed-v1's segmentation, as the section below says; timed alone, the cdc-v1
> scan ran at 269 to 274 MiB/s, so it was the Rabin scan being slow. And the
> window does not chain across boundaries in any way that holds the reader to
> one thread: the fingerprint at a position is a function of the 64 bytes ending
> there alone. What does is the cut, since each segment begins where the one
> before it ended. See the [fifth run](#fifth-run--after-the-cdc-v1-reader-stopped-rolling-below-each-minimum).

**Raising the setting past 2 buys little on this machine**, which is the honest
reading of 360.8 at 2 against 356.9 at 4. Four logical cores, with a
single-threaded reader and a single-threaded barrier both on them, is not many
spare threads to give the concurrent stage. The default of 2 looks well chosen
rather than lucky.

### One thing the number hides

**Concurrency 1 improved by 129%, and it is not a serial configuration any
more.** The channel holds `Concurrency + 1` items, so even at 1 one segment is
hashed and compressed while the previous is appended. The ordering barrier is
still one thread and everything it protects still holds — but "1" no longer means
"one thing at a time", and NFR-PERF-013's CPU cap is stated against a 4-core
laptop. That should be measured rather than inferred from the setting's name.

**Still a container, still not the reference machine.** NFR-PERF-007's ≥400 MB/s
is stated against that machine. The fixed-v1 rows here now pass 400 *MiB/s* at
concurrency 8 on some sweeps, which is a different unit on a different machine
and is not the same claim.

## Fifth run — after the cdc-v1 reader stopped rolling below each minimum

**2026-11-29.** The reader rolled its window over every byte. No position below
a segment's minimum can end it, and the fingerprint at a position needs only the
64 bytes ending there, so it now starts each segment's scan at the last byte of
a minimum segment, with the fingerprint taken from the window ending there. It
rolls each later byte out of the segment itself rather than from a ring beside
it. And it asks its source for a target's worth at a time, where it asked for up
to the maximum segment and carried the rest, about 6.75 MiB copied out and back
for each segment at the default parameters. No boundary moves: the committed
conformance vectors reproduce, and `Repository.FuzzTests/CdcPropertyTests` holds
the reader to the definition rolled from the stream's start.

Measured in the same kind of container, not this page's sweep: at 64 MiB a row
its cdc-v1 rows moved within their own spread. So:

| Measurement | before | after |
|---|---|---|
| The scan alone, 512 MiB of random bytes, default parameters, five runs | 269–274 MiB/s | 414–417 MiB/s |
| The pipeline over the memory gate's 4 GiB of unique content, cdc-v1 defaults, two runs | 125, 125 MiB/s | 151, 154 MiB/s |

Both sides cut the same segments (399 and 3,214). The scan is half as fast
again. The pipeline is a fifth faster, which says how much of cdc-v1's serial
thread the scan was.

> **2026-11-29.** Both sides of the pipeline row read the gate's input in series
> with the reader, at 343 MiB/s, and that input cost the reader's thread more
> than its scan did. So the comparison stands and both figures understate the
> pipeline. See the [seventh run](#seventh-run--after-the-gates-source-stopped-costing-the-reader).

**It holds more in flight for it.** A faster reader keeps the pipeline's
bounded channel fuller, so a session makes more of its segment buffers before
its pool stops growing: 9 of 8 MiB where it made 8, counted over 2 GiB. The
memory gate's peak live set rises by one or two of them. Over 4 GiB here it
read 65.8 and 73.8 MiB before, 81.5 and 89.8 after; the gate's own 32 GiB runs
on this change read 85.0 MiB, where the run before it read 68.8. The working
set moves much less, 162 to 164–166 MiB here and 171 to 167–169 on the runner,
and what is added over idle stays at 128 to 130 MB. The buffers stay within
the bound NFR-PERF-001 names, concurrency times the segment size times a small
constant; the reader was too slow before to bring the pool as near it.

## Sixth run — after a sealed blob was forced to disk by its upload

**2026-11-29.** A sampled trace of the memory gate's archive over 2 GiB, after
the fifth run, put a tenth of the busy samples in the flush that ends a data
blob's seal, on the ordering barrier. [ADR-0029 Amendment 9](adr/0029-pipeline-and-service-concurrency.md#amendment-9-2026-11-a-sealed-blob-is-forced-to-disk-by-its-upload-not-by-the-archive-loop)
moves that flush to the upload worker, before the put, in the same order.

| Measurement | before | after |
|---|---|---|
| The pipeline over the memory gate's 4 GiB of unique content, cdc-v1 defaults, two runs | 150, 151 MiB/s | 161, 162 MiB/s |

A run with the flush left out altogether, for comparison only and never as a
proposal, went at 170 and 171: the flush still costs the disk, now on a worker.

> **2026-11-29.** These runs too read the gate's input in series with the
> reader, so they compare and understate alike; see the [seventh run](#seventh-run--after-the-gates-source-stopped-costing-the-reader).

## Seventh run — after the gate's source stopped costing the reader

**2026-11-29.** The pipeline rows of the fifth and sixth runs archive the memory
gate's input, `TestSupport/SyntheticStream`. It built each byte on its own and
answered an asynchronous read through the thread pool, and the cdc-v1 reader
awaits each read before it scans. Timed alone over 2 GiB in 64 KiB asks, it
read 343 MiB/s, below the scan's 416. A sampled trace of the gate over 2 GiB
after the sixth run put about 27% of the busy samples in it, on the reader's
own thread. It now gives the same bytes eight at a time and answers each read
where it is asked. Its tests hold every byte to its definition, through every
way of asking.

| Measurement | before | after |
|---|---|---|
| The source alone, 2 GiB in 64 KiB asks, five runs | 341–347 MiB/s | 23,315–26,334 MiB/s |
| The pipeline over the memory gate's 4 GiB, cdc-v1 defaults | 162, 164 MiB/s | 282, 269 MiB/s |
| The gate's own 32 GiB, cdc-v1 defaults | | 287 MiB/s, passing |

Both sides cut the same 3,214 segments. No product code changed. The pipeline
was this fast all along over a source that cost it nothing, and the figures
before this run measured the source with it.

**What the trace shows now.** The source is 1.5% of the busy samples, and the
cdc-v1 scan is the reader's floor at about 29%. Beside it on the same thread,
the SHA-256 of the file's whole content takes about 7%. On the ordering barrier
are the blob writer's hashing and its Merkle accumulator, about 13%, and the
checkpoint written and forced to disk as each blob writer is opened, about 6%. The upload workers' flush, 12%,
and the spool's unlink after each put, 5%, are on neither thread.

**It holds more in flight again**, as it did after the fifth run: a live set
of 89.7 MiB over 4 GiB where it read 73.7, and over 32 GiB 99.5 MiB in the
warm-up and 100.9, 101.0 over the judged halves. The working set is 188.6 MiB
and 151 MB is added over idle, inside NFR-PERF-001's 256 MB. See the
[phase-0 memory bound](phase-0-benchmarks.md#1-memory-bound-nfr-perf-001-shape-exit-criterion-1).

## Eighth run — after the whole-file hash left the reader's thread

**2026-11-29.** After the seventh run the cdc-v1 reader's thread is the floor.
On it are the scan and, beside the scan, the SHA-256 of the file's whole content,
fed as each segment was read and before it was handed on: about 7% of the busy
samples. The ordering barrier sees every segment in the reader's order, reused
ones included, so the hash is now fed there and the reader only scans.
`Repository.Tests/EndToEnd/WholeFileHashTests` holds the hash to the file's bytes
on every path a segment can take: written as a new record, reused from the prior
version by position or by content, or reused within the run, at one upload
worker and at eight.

| Measurement | before | after |
|---|---|---|
| The pipeline over the memory gate's 4 GiB, cdc-v1 defaults, alternated | 268, 272 MiB/s | 293, 289 MiB/s |

Both sides cut the same 3,214 segments. The gain is less than the reader's
share promised, because the barrier is now nearly as busy as the reader. In a
trace after the change, the barrier holds the whole-file hash at about 6% of the
busy samples and the blob writer's own hashing and Merkle accumulator at about
13%. It also holds the checkpoint forced to disk as each blob writer is opened,
at about 4%.

## Ninth run — after the cdc-v1 scan took its lookups four bytes at a step

**2026-11-29.** After the eighth run the reader is the scan alone, and the scan
was a chain of dependencies. Each byte's step shifts the state, looks up the
push table at its top byte and folds the entry in, and the next lookup waits for
that fold. But a push entry is `(b·x⁶⁴) mod P` for a `P` whose low part is of
degree four, so it fits in twelve bits and does not reach the top byte for six
more steps. `RabinFingerprint.AdvanceFour` therefore indexes all four of the next
lookups from the state before them, and the scan waits on one load where it
waited on four. `Repository.Tests/Segmentation/RabinFingerprintTests` holds four
steps at once to four single steps from any state. The conformance vectors and
`Repository.FuzzTests/CdcPropertyTests` hold the boundaries where they were.

| Measurement | before | after |
|---|---|---|
| The scan alone, 512 MiB of random bytes, default parameters, five runs | 404–415 MiB/s | 851–896 MiB/s |
| The pipeline over the memory gate's 4 GiB, cdc-v1 defaults, alternated | 315, 312 MiB/s | 373, 374 MiB/s |

Both sides cut the same segments (399 and 3,214). The pipeline gains a fifth,
not twice, because the ordering barrier now bounds it: the reader is no longer
the slower of the two serial threads.

**The memory gate's input had to grow for it.** Over 32 GiB the gate read 407
MiB/s in this container and finished in 80.6 s. The harness judges a run only
past its first 45 s, over two halves of at least 20 s, so a run that short is
refused. The `memory-bound` job now archives 64 GiB. Here that takes 166.6 s at
393 MiB/s and passes, and a run stays long enough to judge up to about 770 MiB/s.
See the [phase-0 memory bound](phase-0-benchmarks.md#1-memory-bound-nfr-perf-001-shape-exit-criterion-1).

## Tenth run — after a blob's writer stopped forcing its envelope to disk

**2026-11-29.** After the ninth run the ordering barrier bounds the pipeline, and
its largest item was the flush of each new blob's envelope, about a hundred bytes,
before its checkpoint was written: 8.2% of the busy samples in a trace of the
gate's archive. A resume restarts a blob whose envelope never reached the disk, so
[ADR-0029 Amendment 10](adr/0029-pipeline-and-service-concurrency.md#amendment-10-2026-11-a-data-blobs-writer-forces-nothing-to-disk-as-it-opens)
drops the flush.

| Measurement | before | after |
|---|---|---|
| The pipeline over the memory gate's 4 GiB, cdc-v1 defaults, alternated four times | 339–353 MiB/s | 361–402 MiB/s |

Both sides cut the same 3,214 segments. A trace after the change finds every
flush on the upload workers. The barrier holds the blob writer's hashing at about
6% of the busy samples, its Merkle accumulator at about 5%, the whole-file hash at
about 6% and the spool's writes at about 2%.

## Eleventh run — after the barrier's three hashes ran beside each other

**2026-11-29.** After the tenth run the barrier was busy for about three quarters
of the wall time, and about three quarters of that was SHA-256 over nearly the
same bytes three times: the whole-file hash, then the blob's flat digest, then its
Merkle leaves. Between them it waited for each record's spool write.
[ADR-0029 Amendment 11](adr/0029-pipeline-and-service-concurrency.md#amendment-11-2026-11-the-barriers-three-hashes-run-beside-each-other)
runs them beside each other for a record or segment of 256 KiB or more, and the
barrier waits for all of them before it moves on.

| Measurement | before | after |
|---|---|---|
| The pipeline over the memory gate's 4 GiB, cdc-v1 defaults, alternated four times | 380–405 MiB/s | 473–511 MiB/s |
| The memory gate's own 64 GiB | | 520 MiB/s, passing in 126.1 s |

Both sides cut the same 3,214 segments. Over 64 GiB the gate read:

- a live set of 93.2 MiB in the warm-up and 95.7, 95.7 MiB over the judged halves;
- 7.1 MiB left live;
- 152 MB over idle.

A trace after the change puts the barrier at about a third of the wall time and
the reader at about two thirds, so neither is saturated. About two and a half of
the container's four cores are busy, and the upload workers spend most of theirs
forcing each blob to disk and unlinking it after the put. This is still container
measurement, and says nothing of NFR-PERF-007 on the reference machine.

## Twelfth run — the gate and the writer benchmarks at the format this build creates

**2026-12-04.** The memory gate (`MemoryBoundProof`), `ThroughputBenchmarks` and `PipelineBenchmarks` had archived at format 2 since the archiver first took a format, while a backup has been written at each newer format as it became the default, format 10 today. They now archive at the format this build creates. Every run on this page before this one was measured at format 2.

| Measurement | format 2 | format 10 |
|---|---|---|
| The memory gate's 64 GiB, `cdc-v1` defaults | 462 MiB/s, passing in 141.7 s | 458 MiB/s, passing in 143.0 s |
| Live set: warm-up; judged halves | 91.9; 95.5, 95.7 MiB | 92.0; 93.3, 95.7 MiB |
| Left live | 7.1 MiB | 7.1 MiB |
| Over idle | 146.2 MiB (153 MB) | 146.6 MiB (154 MB) |
| Stored ÷ logical; blobs | 1.0001; 1,008 | 1.0116; 1,020 |
| `throughput` over 64 MiB, `fixed-v1` concurrency 2, two runs | 367.8, 428.3 MiB/s | 369.1, 386.2 MiB/s |
| `throughput`, `cdc-v1` concurrency 4, two runs | 225.7, 326.6 MiB/s | 327.8, 285.7 MiB/s |
| `throughput`, `fixed-v1` without compression, two runs | 400.9, 425.6 MiB/s | 533.6, 570.3 MiB/s |

**Memory is unchanged.** Format 10 frames and pads each segment that does not compress, assembling the padded payload where its ciphertext goes, and the gate shows no cost for it: the same live set, the same working set over idle to the megabyte, the same left live.

**Time is too.** The gate's rates differ by under 1 %. `throughput`'s 64 MiB runs last about a sixth of a second each, and two runs of one configuration differ by up to 45 %, more than any difference between the formats: the widest, 30 % without compression, runs format 10's way, which padding cannot explain.

**Bytes are what padding costs, as measured before.** The gate's 52,426 `cdc-v1` segments are each framed raw and padded, which stores 1.16 % more, inside the 1.2 to 1.3 % that `PaddingCostBenchmark` measured for segments framed raw ([padding model](padding-model.md#what-it-costs-the-writer-measured)).

`RebuildRateBenchmark` and `ForensicFirstFileBenchmark` still build their repositories at format 2, which is what NFR-PERF-012's and NFR-PERF-015's figures were measured on.

> **2026-12-04, later:** they build at format 10 too, and a rebuild and a first restored file cost the same there ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012), [§7](phase-0-benchmarks.md#7-time-to-the-first-restored-file-nfr-perf-015)). Publishing their many small files takes 1.39 to 1.47 times as long at format 10, which is not yet attributed.
>
> **2026-12-04, later still:** it was the key agreement in the seal format 3 gives every data record, on the ordered stage. Made ahead since [ADR-0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md), 80 000 small files publish in 294.5 s against 412.2, where format 2 took 286.1 ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)).

## What this does and does not say

**The concurrency rows still mean very little, and the table is left in so that
stays visible.** `Concurrency` now sizes the upload workers (ADR-0029 §2), but
the staged pipeline of §1 — the part that would let read, hash and compress run
concurrently — does not exist, so the stages that dominate this measurement are
still sequential at every setting. The spread across those rows is therefore
mostly *measurement noise plus warm cache*, and it is a useful calibration: any
future concurrency result inside that spread has proven nothing.

**Compression is worth about 30%** on this data (87.2 against 60.6). That is a
real attribution and it bounds what removing the compressor could ever buy — it
is not where the order of magnitude went.

**cdc-v1 costs about 6%** against fixed-v1, which matches the phase-0
segmentation benchmark's finding that the rolling Rabin window is a modest tax.
Segmentation is not the constraint: raw `fixed-v1` segmentation runs at
**6.4 GiB/s** in `SegmentationBenchmarks`, two orders of magnitude above the
whole pipeline.

So the gap is not in any stage this sweep can vary. It is in the serial costs
ADR-0029 §6 step 2 names — the per-record `fsync` and checkpoint rewrite, and the
blob upload awaited inline in the archive loop — and that is where the next work
goes. One of them is already gone: `RecordCipher` now takes a cached `AesGcm`
per blob rather than constructing one per record, which removes an AES key
schedule per record. It does not show above the noise here, which is itself the
result: it was worth doing and it was not the problem.

## Re-run this when

- ~~the spool checkpoint stops being rewritten per record~~ — **done, and
  measured: see the third run above.** Note that the first and second runs'
  tables were taken against the per-record `fsync` and sidecar rewrite, which no
  longer exist; they are kept as the record of what was measured when, not as a
  current description of the engine.
- ~~the staged pipeline lands and the concurrency rows start to mean something~~ —
  **done, and measured: see the fourth run.** The rows mean something now, and
  what they mean is that the setting matters much less than staging the pipeline
  did: doubling throughput came from moving work off the serial thread, not from
  raising the number.
- **the reference machine is available.** Everything on this page is container
  measurement, useful for comparing configurations and versions against each
  other and useless against NFR-PERF-007's ≥400 MB/s, which has still never been
  tested.

Each of those should move a number in this table, and if it does not, that is the
finding.
