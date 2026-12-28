# Phase 0 benchmarks — reduced scale, honestly labelled

**Status:** measured · **Wave:** F4 · **Requirements:** NFR-PERF-001, -002, -004, -010, -011, -012 (shape); the full NFR-PERF-001..015 set remains open at scale
**Harness:** [`tests/FallbackPlan.PerformanceTests/`](../tests/FallbackPlan.PerformanceTests/)

---

## What this document is — and is not

These are the first published numbers for the phase-0 engine, produced by
BenchmarkDotNet 0.15.8's **ShortRun** job (3 warmup + 3 measurement
iterations) and a non-BenchmarkDotNet memory proof, on a machine well below
the reference machine, at scales far below scale M. They
exist so that wave F4 publishes *measurements* instead of promises, and so
that later revisions of the targets have a recorded starting point
([Q7](open-questions.md#q7--performance-targets): revise targets with the
revision recorded, never silently).

They are **not** verification of the NFR targets:

- **The scales are reduced.** NFR-PERF-004/010 state p99 targets at scale M
  (10 M file versions, 50 M segment references) and scale L. The catalogue
  here holds 100 000 locations and 100 000 dedup rows — **1/500 of scale M**.
  A B-tree lookup degrades roughly logarithmically, so the reduced-scale
  numbers are informative, but *the targets at scale M and L are not verified
  by this document*. *2026-11:* both are now measured as p99s at scale M
  itself, in [§4](#4-catalogue-lookups-cataloguebenchmarks--nfr-perf-004---010-at-1500-scale); scale L is still not.
- **ShortRun is a coarse job.** Three warmup and three measurement iterations
  per benchmark; error bars are wide. The numbers below are order-of-magnitude
  evidence, not publication-grade statistics.
- **The machine is below reference.** The [reference
  machine](requirements/non-functional.md#reference-machine) is 8 physical
  cores with AES-NI, 32 GB RAM, NVMe at ≥ 2 GB/s. These runs used a
  4-core Intel Xeon @ 2.80 GHz cloud container, 15 GB RAM, with
  container-grade storage. Absolute throughput here is expected to be well
  under reference-machine throughput.
- **The pipeline is single-streamed.** Phase 0 archives one stream with no
  concurrency; NFR-PERF-002's saturation target assumes the concurrency that
  later phases add.

## How to reproduce

```bash
cd tests/FallbackPlan.PerformanceTests
dotnet run -c Release -- --filter '*' --job short   # BenchmarkDotNet suite
dotnet run -c Release -- membound 3                 # NFR-PERF-001 proof, 3 GiB
dotnet run -c Release -- catalogue-size 100000      # NFR-PERF-011, by plane
dotnet run -c Release -- catalogue-lookups          # NFR-PERF-004 / -010, p99s at scale M
dotnet run -c Release -- rebuild-rate 4000          # NFR-PERF-012, timed
dotnet run -c Release -- rebuild-rate 4000 10       # the same files as ten snapshots
dotnet run -c Release -- rebuild-rate 40000 10 changing # every file changed in each, scale M's shape
dotnet run -c Release -- forensic-first-file 1600 30 # NFR-PERF-015, through a 30 ms round trip
TMPDIR=/dev/shm/fbp dotnet run -c Release -- restore-rate 80000 10 # a whole snapshot of small files restored, at format 10
TMPDIR=/dev/shm/fbp dotnet run -c Release -- restore-rate 80000 10 4 # the same, its publish at concurrency 4, with the live catalogue's projection under it
TMPDIR=/dev/shm/fbp dotnet run -c Release -- restore-rate 80000 12 4 # the same at format 12, the walk timed and the shares' ephemeral keys counted
dotnet run -c Release -- sync-pass 80000 1000 0.01 # NFR-PERF-016, one pass's listings, requests and live set at scale M's object count
dotnet run -c Release -- sync-pass-local 80000 1000 0.01 # NFR-PERF-016, the same passes between two local stores laid out on disk, and what each store holds while it lists
```

`BenchmarkDotNet.Artifacts/` output is gitignored; the numbers in this file
are the durable record, per the Q7 rule.

---

## 1. Memory bound (NFR-PERF-001 shape, exit criterion 1)

`MemoryBoundProof` streams a synthetic pseudorandom input — generated on the
fly, never materialised — through the full `FileArchiver` pipeline (cdc-v1
segmentation, SHA-256 content ids, zstd attempt, AES-256-GCM, blob packing
with spool checkpoints) into a store that discards every byte. Managed-heap
live-set samples are taken with forced collections every 5 s; the raw heap
and process working set are sampled every 250 ms.

| Input | Elapsed | Throughput | Segments | Blobs | Peak live set | Peak raw heap | Peak working set | Verdict |
|---|---|---|---|---|---|---|---|---|
| 1 GiB | 37.6 s | 27 MiB/s | 813 | 16 | **89.1 MiB** | 228.7 MiB | 270.0 MiB | PASS |
| 3 GiB | 111.3 s | 28 MiB/s | 2 437 | 48 | **103.3 MiB** | 253.9 MiB | 297.7 MiB | PASS |

> **2026-11: gated in CI.** The CI job `memory-bound` runs this harness
> over 32 GiB on every push and fails the build on its verdict. The harness
> measures the idle working set and live set before archiving, and stamps
> every sample with the time it was taken. It sets aside the first 45 s and
> splits the rest of the run in two by time. What a run fills once, it fills
> over a length of time, not an amount of input: until the zstd codec
> changed, the live set held about seventy mebibytes more for its first 35
> to 40 seconds whether the machine read 104 MiB/s or 213. Those were
> compress-bound scratch buffers the shared array pool kept. It fails on any
> of these:
> - the later half's live set more than 16 MiB above the earlier half's;
> - the later half's working set more than 64 MiB above the earlier half's;
> - the first 45 s's live set more than 16 MiB above the later half's;
> - a live set past 256 MiB;
> - more than 32 MiB left live once the archive returns;
> - more than 512 MB over idle, and since 2026-11-28 more than 256 MB;
> - a run shorter than 85 s, too short to have two halves of at least 20 s.
>
> **The input repeated until 2026-11-28.** The synthetic stream's
> per-mebibyte salt was a byte, so its content came round again every
> 256 MiB. Every run stored 271 MB whatever its length, and the windows
> judged only the path a duplicate segment takes. Each 256 MiB is now keyed
> apart, and a 32 GiB run stores 34.4 GB in 504 blobs.
>
> Planted leaks, in a detached worktree. The store-path leaks keep a copy of
> every Nth record appended to a blob, which only stored content reaches; the
> others keep every Nth segment, which every segment reaches:
>
> | Leak | Input | Live set, halves | Left live | Working set, halves | Fails on |
> |---|---|---|---|---|---|
> | one stored record in 512, heap | 16 GiB | 77.7, 96.2 MiB | 33.0 MiB | 419.1, 492.2 MiB | live growth, working-set growth, left live |
> | the same, on the repeating input | 16 GiB | 58.7, 58.7 MiB | 2.5 MiB | 127.1, 127.2 MiB | nothing |
> | one stored record in 128, native | 16 GiB | 64.8, 68.0 MiB | 4.9 MiB | 415.4, 473.3 MiB | nothing: 57.9 MiB of growth, inside 64 |
> | one stored record in 128, native | 32 GiB | 71.0, 76.2 MiB | 8.4 MiB | 515.6, 643.6 MiB | working-set growth, over idle |
> | one segment in 128, heap (repeating input) | 24 GiB | 183.2, 255.2 MiB | 200.3 MiB | 293.3, 329.1 MiB | live growth, left live |
> | one segment in 512, heap (repeating input) | 24 GiB | 93.3, 107.0 MiB | 47.4 MiB | 244.4, 174.7 MiB | left live |
> | one segment in 64, native (repeating input) | 24 GiB | 58.7, 60.0 MiB | 7.8 MiB | 348.8, 514.8 MiB | working-set growth |
>
> Clean runs, cdc-v1, unique content:
>
> | Where | Input | Throughput | Live set: warm-up; halves | Working set: halves | Left live | Over idle |
> |---|---|---|---|---|---|---|
> | container | 32 GiB | 103 MiB/s | 58.3; 69.2, 74.1 MiB | 377.3, 410.9 MiB | 8.4 MiB | 385 MB |
> | container | 32 GiB | 102 MiB/s | 58.3; 64.3, 70.1 MiB | 366.1, 372.6 MiB | 8.4 MiB | 344 MB |
> | CI runner | 32 GiB | 138 MiB/s | 66.5; 71.5, 75.8 MiB | 394.5, 427.1 MiB | 8.4 MiB | 400 MB |
> | container, record tables spilled | 32 GiB | 95 MiB/s | 64.1; 69.3, 73.7 MiB | 396.4, 429.8 MiB | 8.0 MiB | 404 MB |
>
> On unique content the live set grows with what the run stores, by about
> 0.4 to 0.6 MiB per GiB, and the working set with it. That is the
> snapshot's bookkeeping for each object it stores, held until it publishes,
> and it is inside the gate's allowances at 32 GiB. At 2 TiB it would be on
> the order of a gigabyte → [Q24](open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores).
> Since [ADR-0201](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md)
> the uploaded blobs' record tables wait in the session's spool. This run
> barely shows it: the tables were about 2 MiB of its 26 000 records, and a
> single-file archive reads them back at the end. Over a hundred thousand
> one-record files, `Repository.Tests/SessionRetentionTests` measures what a
> session keeps per stored record falling from 160.6 bytes to 78. The
> over-idle figure is **above** the 256 MB NFR-PERF-001 states for a 2 TiB
> file. That is why the 256 MiB clause below is asserted on the live set. The
> 32 GiB run replaces 3 GiB below as the largest input this page measures.

> **2026-11-28: a record is sealed into a buffer kept for the next.** The
> blob writer allocated each record it sealed, about a mebibyte a segment at
> the default policy, wrote it out and let it go. Those were large objects,
> which only a full collection takes back, and the working set held them
> until one did: archiving allocated 1.1 MB for each mebibyte of unique
> content (`Repository.Tests/ArchiveAllocationTests`). A session's data
> writers now share one buffer, grown to the longest record, and the median
> mebibyte a session archives allocates 2 KB, which the test holds to
> 32 KiB, where sealing each record into a buffer of its own reads 1.05 MB
> the same way. (Re-measured 2026-11-28. First read as 61 KB a mebibyte and
> held to 128 KiB: a mean, through a session made for the file alone, which
> spread the session's set-up, and the segment buffers it makes as it goes,
> over the 160 MiB it archived.)
> The gate fails past NFR-PERF-001's own 256 MB over idle rather than twice
> it. Its own run over 32 GiB on the CI
> runner, twice the input, read 126 MB over idle.
>
> | Where | Input | Throughput | Live set: warm-up; halves | Raw heap | Working set: halves | Left live | Over idle |
> |---|---|---|---|---|---|---|---|
> | container, before | 16 GiB | 131 MiB/s | 66.5; 70.2, 66.7 MiB | 317.3 MiB | 411.0, 402.1 MiB | 5.7 MiB | 384 MB |
> | container, after | 16 GiB | 131 MiB/s | 66.0; 66.7, 66.7 MiB | 78.6 MiB | 165.6, 164.8 MiB | 13.7 MiB | 127 MB |
> | CI runner, after | 32 GiB | 135 MiB/s | 65.7; 66.7, 68.1 MiB | 77.4 MiB | 165.7, 166.3 MiB | 18.3 MiB | 126 MB |
>
> **2026-11-29: the gate's live set reads 85 MiB.** Once the cdc-v1 reader
> stopped rolling below each segment's minimum it reads fast enough to keep the
> pipeline's channel full, and a session makes one or two more of its 8 MiB
> segment buffers. The gate's runs on that change read a live set of 82.8; 83.6,
> 85.0 MiB, a raw heap of 97.7 MiB, a working set of 162.7, 165.8 MiB and 130 MB
> over idle, at 169 MiB/s ([phase-2 benchmarks, fifth run](phase-2-benchmarks.md#fifth-run--after-the-cdc-v1-reader-stopped-rolling-below-each-minimum)).
>
> **2026-11-29: the gate's live set reads 101 MiB, at 287 MiB/s.** The gate's
> input cost the reader more than its scan did, until it gave its bytes eight
> at a time and answered each read where it was asked ([phase-2 benchmarks,
> seventh run](phase-2-benchmarks.md#seventh-run--after-the-gates-source-stopped-costing-the-reader)). The faster reader brings the
> pool of segment buffers nearer its bound again. Over 32 GiB in this container
> the gate read a live set of 99.5; 100.9, 101.0 MiB, a raw heap of 127.6 MiB, a
> working set of 186.6, 187.2 MiB, 19.2 MiB left live and 151 MB over idle, in
> 114.2 s, and passed. A run is judged only past its first 45 s, over two halves
> of at least 20 s. So once the pipeline reads 32 GiB faster than about 385
> MiB/s, the run is too short to judge, and the job's input must grow before
> the pipeline gets there.
>
> **2026-11-29: the gate archives 64 GiB.** Once the cdc-v1 scan took its push
> lookups four bytes at a step, the gate read 407 MiB/s over 32 GiB here and
> finished in 80.6 s, too short to judge ([phase-2 benchmarks, ninth
> run](phase-2-benchmarks.md#ninth-run--after-the-cdc-v1-scan-took-its-lookups-four-bytes-at-a-step)).
> Over 64 GiB it read a live set of 91.7; 92.9, 95.7 MiB, a raw heap of 128.0
> MiB, a working set of 177.5, 179.3 MiB, 28.2 MiB left live and 147 MB over
> idle, in 166.6 s, and passed.
>
> What is left live grows with the input: 10.3 MiB after 4 GiB, 19.2 after 32,
> 28.2 after 64. That is the gate's own result, not the pipeline. The gate
> archives through `FileArchiver.ArchiveAsync`, whose one-file result holds the
> file's references, its content identifiers and every blob's record table, read
> back from the session's spill before the session's end deletes it. Heap dumps
> after 8 and 16 GiB find one archived blob, and one record table, for each blob
> stored. A snapshot keeps the same in its spool. The gate fails past 32 MiB left
> live, which this would reach at about 72 GiB.
>
> **2026-11-29, later: the gate reads what is left live once its result has
> gone.** Measured, a clean run crossed the 32 MiB between 64 and 96 GiB, not
> at 72: over 96 GiB it left 33.6 MiB and failed. Dropping the result was not
> enough, since a run that kept only the counts it reports left 33.6 too. The
> pool thread that ran the archive's last continuation goes on holding the task
> it completed, and the result with it, until it runs other work. The gate now
> keeps only those counts and has every pool thread run something else before it
> reads. A clean 96 GiB run then leaves 12.2 MiB and passes, with a live set of
> 91.5; 95.6, 95.9 MiB and 147 MB over idle.
>
> What is left live still grows with the run, 2.3 MiB after 4 GiB to 12.2 after
> 96, and what holds it is not established. A dump finds no root SOS can name
> for what remains: chains of reference and content-identifier arrays of the
> sizes a file's in-memory chunk grows through, and the discarding store's
> buffers. Limiting the shared array pool to one array a partition moved it only
> from 4.5 MiB to 4.1. The live set does not grow while the archive runs. A
> planted leak of one segment in 512 still fails the gate three ways over 64
> GiB: the live set grows from 173.1 to 222.1 MiB, 133.8 MiB is left live, and
> 272 MB is added over idle.

The claim this proves is the *shape* of NFR-PERF-001: tripling the input
moved the peak live set by ~14 MiB (sampling noise and GC timing), not by
gigabytes — memory is a function of segment size and blob buffers, not input
length. The raw-heap number is an allocation-rate artefact (garbage awaiting
collection), which is why the bound is asserted on the live set. The proof
fails its process exit code if the live set exceeds 256 MiB — the figure
NFR-PERF-001 allows a 2 TiB single file to add over idle.

**Not verified here:** the 2 TiB single-file case itself, scale-L RSS (≤ 1 GB
with default profiles), and behaviour under concurrency. The 3 GiB run is the
largest this environment affords in reasonable wall-clock; the streaming
architecture gives no reason to expect a different curve at 2 TiB, but that
is an expectation, not a measurement.

## 2. Pipeline throughput (`PipelineBenchmarks`)

The full record path — segment, hash, compress-or-skip, encrypt, pack, seal —
through `FileArchiver` to the discarding store, over 32 MiB of incompressible
pseudorandom input. Incompressible input is the *worst* case for the
compression threshold (the zstd attempt is paid and then discarded).

| Method | Input | Mean | StdDev | Throughput (mean) | Allocated/op |
|---|---|---:|---:|---:|---:|
| `ArchiveFixedV1` | 32 MiB | 629.6 ms | 38.7 ms | ≈ 51 MiB/s | 32.84 MB |
| `ArchiveCdcV1` | 32 MiB | 863.2 ms | 37.1 ms | ≈ 37 MiB/s | 40.83 MB |

cdc-v1 costs ~1.37× fixed-v1 end to end on this input — the rolling window
plus smaller average segments. The allocated-per-op figure is dominated by
the input copy the benchmark itself makes and the pipeline's transient
buffers; the *retention* story is §1's live-set numbers, not this column.
These throughputs are single-streamed on a 4-core container without
reference-machine storage; they say nothing yet about NFR-PERF-002's
saturation target on reference hardware.

## 3. Raw segmentation (`SegmentationBenchmarks`)

fixed-v1 against cdc-v1 over the same 64 MiB, measuring exactly the price of
the rolling Rabin window (ADR-0023). CPU cost only — the *deduplication*
comparison the freeze gate turns on is published separately in
[`segmentation-benchmark.md`](segmentation-benchmark.md).

| Method | Input | Mean | StdDev | Throughput (mean) | Allocated/op |
|---|---|---:|---:|---:|---:|
| `FixedV1` | 64 MiB | 9.82 ms | 0.36 ms | ≈ 6.4 GiB/s | 256 B |
| `CdcV1` | 64 MiB | 434.1 ms | 19.3 ms | ≈ 148 MiB/s | 8.0 MB |

fixed-v1 is a memcpy-rate cursor; cdc-v1's ~148 MiB/s is the table-driven
Rabin roll, single-threaded, and is the segmentation profile's intrinsic
price (its 8 MB/op allocation is the max-size carry buffer). At ~148 MiB/s
the roller is not the pipeline bottleneck on this machine (§2's whole
pipeline runs at ~37 MiB/s), but it would become one near reference-machine
storage rates — worth re-measuring there before drawing conclusions.

## 4. Catalogue lookups (`CatalogueBenchmarks` — NFR-PERF-004 / -010 at 1/500 scale)

A catalogue seeded through the engine's own `ApplyDelta` path with 100 000
object locations (100 deltas of 1 000 entries) and 100 000 dedup rows,
probed with the exact SQL the engine runs (`ResolveLocation` — the
precedence-honouring path-resolution query; `LookupByContent` — the dedup
lookup).

| Method | Rows | Mean | StdDev | Allocated/op |
|---|---|---:|---:|---:|
| `ResolveLocation` | 100 000 | 62.2 µs | 3.6 µs | 4.36 KB |
| `DedupLookup` | 100 000 | 13.9 µs | 1.0 µs | 1.10 KB |

> **2026-10 ([ADR-0145](adr/0145-the-catalogue-keeps-no-map-from-content-to-object.md)).** `DedupLookup` measured `LookupByContent`,
> a lookup of a map nothing in the product read. It now measures the reuse
> candidate's lookup by object identifier, the one a backup makes for each
> segment: 37.7 µs on the same seeding, default job. `ResolveLocation`, which
> this change does not touch, measured 85.5 µs in the same run against 61.4
> in ADR-0144's, which is how far one machine varies between runs.

Both sit two orders of magnitude under the scale-M p99 targets — but these
are *means at 1/500 scale*, not p99s at scale M. SQLite B-tree depth grows
logarithmically, so the margin is encouraging rather than conclusive: a
500× larger tree adds a few levels, and p99 (cold pages, checkpoint
interference) is the number the target actually names.

Targets for context, **not** verified at this scale: NFR-PERF-004 p99
≤ 10 ms at scale M; NFR-PERF-010 p99 ≤ 1 ms at scale M.

> **2026-11, at scale M.** The targets are p99s at scale M, and the figures
> above are means at a five-hundredth of it. The `catalogue-lookups` pass
> measures them as the targets state them. It seeds a catalogue at scale M's
> shape through the seeding the size measurement uses: a million files over
> ten snapshots, every file changing in each, so ten million versions and
> fifty million segment references, 8.2 GiB on disk. It then times each
> lookup on its own, 20 000 probes drawn at random from the whole catalogue,
> each path in a folder the last did not ask. Each operation runs on a
> connection opened afresh, once with the file in the operating system's
> cache and once with the file's pages evicted first, so that a cold probe
> reads what it needs from this container's disk.
>
> | Lookup | Target | Warm p99 | Cold p50 | Cold p99 | Cold p99.9 | Cold p99 at 1 M versions |
> |---|---|---:|---:|---:|---:|---:|
> | `LookupPath`, a path in the newest snapshot | NFR-PERF-004, ≤ 10 ms | 146 µs | 176 µs | 357 µs | 644 µs | 372 µs |
> | `FindReuseCandidate`, content held | NFR-PERF-010, ≤ 1 ms | 46 µs | 98 µs | 294 µs | 43.8 ms | 198 µs |
> | `FindReuseCandidate`, new content | NFR-PERF-010, ≤ 1 ms | 38 µs | 86 µs | 170 µs | 443 µs | 177 µs |
> | `ResolveLocation`, where a read finds an object | none of its own | 102 µs | 142 µs | 313 µs | 650 µs | 239 µs |
>
> **Both targets are met at scale M on this machine**, read from disk: a
> path at 357 µs against 10 ms, and a reuse candidate at 294 µs against
> 1 ms, 3 times inside it. Ten times the catalogue costs each lookup little,
> because a lookup asks for the pages its key leads to and nothing else: 24
> for a path, eight searches of about three pages, 9 for a reuse candidate
> held, and 4 for new content. `Repository.Tests/CatalogueLookupCostTests`
> asserts those counts are the same in a catalogue sixteen times another,
> where a scan would ask for about sixteen times as many.
>
> Four things this does not say:
>
> - The machine is below reference, and its disk is a container's rather
>   than NVMe, so the cold figures should be conservative on the reference
>   machine.
> - A spinning disk pays a seek of several milliseconds for each page a cold
>   probe reads, which would put a cold reuse lookup outside NFR-PERF-010.
> - One pass had a heavier tail. Cold, the slowest tenth of a percent of
>   reuse lookups for content held took 43.8 ms to 57.7 ms, where every
>   other pass at this scale held its p99.9 within 650 µs, and this one at a
>   tenth of the scale within 457 µs. Twenty-odd lookups that slow are a
>   pause of about a second, and a lookup for content held asks for nine
>   pages, so this reads as a stall of this container's disk; the run does
>   not prove it. Outside that pass, the slowest probes, up to 33.1 ms, are
>   single events the p99.9 does not reach.
> - Scale L, a hundred million versions, is not measured. Its catalogue
>   would be about 82 GiB, more than this container's disk.


## 5. Catalogue size per file version (NFR-PERF-011)

`CatalogueSizeBenchmark` seeds through the catalogue's own
`RecordFileVersion`, `RecordTreeEntry`, `ApplyDelta` and
`RecordSegmentDedup` calls — so what is measured is the schema's cost, not a
model's guess at it — at the shape the [reference
scales](requirements/non-functional.md#reference-scales) themselves state:
10 M file versions against 50 M segment references is **five references per
version**, each version named by one path in one snapshot.

| Planes held | B/version |
|---|---:|
| `file_versions` and its two indexes | 375 |
| `tree_entries` and its two indexes | 642 |
| `object_locations` and `ix_locations_blob` | 1 174 |
| `segment_dedup` | 427 |
| **all four, at scale M's shape** | **2 520** |
| **the floor — no segments at all** | **1 174** |

**The 400 B/version budget is missed by 6.3×**, and the shortfall is
structural rather than a corpus's bad luck: the *floor* — one file version,
the one path that makes it reachable, and its own manifest's location, with
no segment anywhere — is already 1 174 B/version. A version no snapshot
names is not restorable and is not one of scale M's ten million, so nothing
below that floor is a catalogue anybody could restore from.

At this ratio scale **M** is ~25 GB and scale **L** ~250 GB, against the
4 GB and 40 GB the requirement's own sentence works out to — and that
sentence ends *"a number that must fit on a consumer laptop"*.

**The ratio is flat**, which is what lets a small measurement speak for a
large one: 2 537 B/version at 2 000 versions, 2 486 at 40 000 — within 1.2%
over a 20× range, and *falling* as the B-trees fill, so the cheap
measurement is the conservative one. That is asserted and not merely
observed, by `Repository.Tests/CatalogueSizeTests`.

**Where the bytes are** decides what could be done about it, which is why
the total is broken out. The two segment planes are 62% of the cost, at
~256 B per segment reference — exactly the term
[the segmentation benchmark](segmentation-benchmark.md) named in passing as
*"the real cost of smaller segments … which quadruples between 1 MiB and
256 KiB targets"*. That was written as a caveat on a segmentation decision;
it turns out to be the main term.

> **Re-measured 2026-10 ([ADR-0144](adr/0144-the-catalogue-names-a-locations-blob-and-writer-by-number.md)).** A location names its blob
> and its writer by a number of the catalogue's own, so neither sixteen-byte
> id is stated twice in each location. At 20 000 versions, the schema before
> and after:
>
> | Planes held | Before | After |
> |---|---:|---:|
> | `file_versions` and its two indexes | 345 | 346 |
> | `tree_entries` and its two indexes | 612 | 613 |
> | `object_locations` and `ix_locations_blob` | 1 137 | 662 |
> | `segment_dedup` | 399 | 400 |
> | **all four, at scale M's shape** | **2 477** | **2 001** |
> | **the floor — no segments at all** | **1 129** | **1 052** |
>
> The budget is missed by 5.0× now, not 6.3×. The other planes are as they
> were, and `tree_entries`, which holds each path in its row and both its
> indexes, is now the largest. A lookup of one object costs what it did:
> `ResolveLocation` measured 61 µs against 65 before on the same machine,
> since such a lookup ranks the object's locations itself rather than
> sorting by the writer's id in the query.

> **Re-measured 2026-10 ([ADR-0145](adr/0145-the-catalogue-keeps-no-map-from-content-to-object.md)).** The catalogue keeps no
> `segment_dedup`, which publication wrote and nothing read. At 20 000
> versions the three planes left cost 345, 613 and 661 B/version, **1 607
> in all**, against 2 001 with it; the floor is unchanged at 1 052. The
> budget is missed by 4.0×.

> **Re-measured 2026-10 ([ADR-0146](adr/0146-the-catalogue-folds-a-paths-case-when-asked-not-when-stored.md)).** A tree entry keeps no
> fold of its path and no index on one. At 20 000 versions `tree_entries`
> costs 379 B/version, against 613, and the catalogue **1 373 in all**,
> with the floor at 818. The budget is missed by 3.4×. `object_locations`,
> at 661, is the largest plane again.

> **Re-measured 2026-10 ([ADR-0147](adr/0147-a-file-versions-catalogue-row-keeps-only-what-is-asked-of-it.md)).** A file version's row
> keeps no name, kind, whole-file hash, parent version or segment count,
> and no index on the hash. At 20 000 versions `file_versions` and its
> identity index cost 155 B/version, against 345, and the catalogue
> **1 183 in all**, with the floor at 636. The budget is missed by 3.0×.

> **Re-measured 2026-10 ([ADR-0148](adr/0148-a-tree-entry-is-keyed-by-its-folder-and-name.md)).** A tree entry is keyed by
> its folder and name, and keeps no path and no covering index. At
> 20 000 versions `tree_entries` costs 138 B/version, against 378, and
> the catalogue **942 in all**. The floor is **395**, inside the budget
> for the first time, so what is over it is the segment references:
> `object_locations`, at 661, is about 110 B for each of a version's six
> locations. The budget is missed by 2.4×.

> **Measured 2026-10: the snapshots a set keeps.** The shape above names
> each version by one path in one snapshot, which is a set whose every file
> changes in every snapshot. A set lists every file in every snapshot it
> keeps, so where fewer change it takes more snapshots, and more tree
> entries, to reach scale M's ten versions per file. `catalogue-size` now
> measures that too, at 20 000 versions:
>
> | Files changed per snapshot | Snapshots | Tree entries per version | B/version |
> |---|---:|---:|---:|
> | 100% | 10 | 1.0 | 940 |
> | 10% | 91 | 9.1 | 2 005 |
> | 1% | 901 | 90.1 | 12 590 |
>
> Each tree entry past the first costs about 131 B, and
> `Repository.Tests/Catalogue/CatalogueSizeTests` pins what a snapshot
> costs for each file it left alone. At a tenth of the files changing,
> scale M is ~20 GB; at a hundredth, ~126 GB. The tree plane, the smallest
> at the headline's shape, is then the largest by far.

> **Re-measured 2026-10 ([ADR-0151](adr/0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md)).** A folder's entries
> are kept once, under its tree, so snapshots that hold a folder unchanged
> share them, and a snapshot pays for the folders it changed, each whole,
> and each folder above them. At 20 000 versions the tree plane costs
> 115 B/version, against 138, the catalogue **919 in all**, and the floor
> **372**. The snapshot shapes:
>
> | Files changed per snapshot | Snapshots | Snapshots holding each version | B/version |
> |---|---:|---:|---:|
> | 100% | 10 | 1.0 | 920 |
> | 10% | 91 | 9.1 | **930** |
> | 1% | 901 | 90.1 | **1 428** |
>
> The seeding puts a hundred files in a folder and changes them in turn,
> so a snapshot changing a hundredth of 2 000 files changes one folder
> whole, its parent and the four above. At a tenth changing, scale M is
> ~9 GB; at a hundredth, ~14 GB. What a snapshot still costs is the folders
> it changed, restated whole, and the measurement seeds no
> `snapshot_structure`, which still names every tree of every snapshot.

> **Re-measured 2026-11 ([ADR-0203](adr/0203-the-catalogue-keeps-no-index-of-locations-by-blob.md)).** A location is kept
> under its own key alone. An index by blob restated each location's key, and
> answered only which blobs hold anything, which the blob numbers answer, and
> what a damaged blob holds, which a damage trace now finds in one read of
> every location. At 100 000 versions, before and after:
>
> | Planes held | Before | After |
> |---|---:|---:|
> | `file_versions` and its identity index | 151 | 151 |
> | `folder_entries` | 112 | 112 |
> | `object_locations` | 667 | 377 |
> | **all three, at scale M's shape** | **928** | **638** |
> | **the floor — no segments at all** | **372** | **322** |
>
> | Files changed per snapshot | Before | After |
> |---|---:|---:|
> | 100% | 926 | 636 |
> | 10% | 933 | 643 |
> | 1% | 1 017 | 727 |
>
> The budget is missed by 1.6×, and scale M is ~6.4 GB. What is over it is
> the segment references, at about 63 B each.

> **Measured 2026-11: a kept snapshot's structure.** The measurement now
> seeds what publication records of each snapshot's structure: its manifest,
> the set's policy, and the tree of every folder it holds, changed or not,
> so that damage to a tree is traced to each snapshot holding it. Until now
> it seeded none. A snapshot that changes nothing costs **81.9 B for each
> folder it holds**, which
> `Repository.Tests/Catalogue/CatalogueSizeTests` pins. At 100 000 versions:
>
> | Files changed per snapshot | Snapshots | Measured before | With the structure |
> |---|---:|---:|---:|
> | 100% | 10 | 636 | 636 |
> | 10% | 91 | 643 | 649 |
> | 1% | 901 | 727 | **791** |
>
> The headline, one snapshot, is 639 against 638, and the floor 323 against
> 322. The seeding puts a hundred files in a folder, so the 901 snapshots
> each name 105 trees. A set of smaller folders names proportionately more:
> at ten files a folder, the structure alone would be about ten times this.

> **Re-measured 2026-11 ([ADR-0204](adr/0204-a-snapshots-structure-names-only-its-own-records.md)).** A snapshot's
> structure names only its own records, its manifest, its policy and its
> error manifest, and its trees are reached from its root, a chained
> folder's continuations through its head. A snapshot that changes nothing
> costs its folders nothing, which
> `Repository.Tests/Catalogue/CatalogueSizeTests` now pins. At 100 000
> versions:
>
> | Files changed per snapshot | Snapshots | With every tree in the structure | Own records alone |
> |---|---:|---:|---:|
> | 100% | 10 | 636 | 636 |
> | 10% | 91 | 649 | 644 |
> | 1% | 901 | 791 | **729** |
>
> The headline is 638 and the floor 322. Against the shapes before any
> structure was seeded, 643 and 727, what a snapshot keeps is two rows,
> a byte or two a version. What it still costs is the folders it changed,
> restated whole.

> **Measured 2026-11: each version's contents.** For each version it
> creates, publication records the content objects the version needs, its
> segments and its alternate streams' content, so that damage to one is
> traced to the version (FR-VER-005): a `version_contents` row for each
> segment reference, keyed by the segment and the version. The measurement never
> seeded the table, and now seeds what publication records of each version.
> At 100 000 versions:
>
> | Planes held | Before | With each version's contents |
> |---|---:|---:|
> | `file_versions` and its identity index | 151 | 151 |
> | `folder_entries` | 112 | 112 |
> | `object_locations` | 377 | 377 |
> | `version_contents` | — | 397 |
> | **all four, at scale M's shape** | **638** | **1 034** |
> | **the floor — no segments at all** | **322** | **322** |
>
> | Files changed per snapshot | Before | With each version's contents |
> |---|---:|---:|
> | 100% | 636 | 1 031 |
> | 10% | 644 | 1 039 |
> | 1% | 729 | 1 124 |
>
> A segment reference costs 79 B in `version_contents`, a 64-byte key and
> the B-tree's own overhead on random keys, beside its 63 B location, so
> the plane is the largest. The budget is missed by 2.6×, and scale M is
> ~10 GB. What is over it is the segment references, at about 142 B each
> across the two planes.

> **Re-measured 2026-11 ([ADR-0205](adr/0205-a-versions-contents-are-kept-under-the-version.md)).** A version's contents
> are keyed by the version, then the content, as every read of them but a
> damage trace's asks. At 100 000 versions the plane costs 406 B/version
> where it cost 397, the same rows in another order, and the catalogue
> **1 043**. A tenth of the files changing per snapshot costs 1 048, and a
> hundredth 1 133.

> **Re-measured 2026-11 ([ADR-0206](adr/0206-a-versions-contents-are-kept-in-blocks.md)).** A version's contents are
> kept in blocks of sixteen identifiers under the version, so a version of
> five segments is one row stating its identifier once. At 100 000 versions:
>
> | Planes held | A row a content | Blocks |
> |---|---:|---:|
> | `version_contents` | 406 | 235 |
> | **all four, at scale M's shape** | **1 043** | **873** |
>
> | Files changed per snapshot | A row a content | Blocks |
> |---|---:|---:|
> | 100% | 1 041 | 870 |
> | 10% | 1 048 | 878 |
> | 1% | 1 133 | 963 |
>
> The budget is missed by 2.2×, and scale M is ~8.7 GB. What is over it is
> a segment's location, about 63 B, and its 47 B in the contents.

> **2026-11: what is left is a decision.** A version's row and the folder
> entry that reaches it cost 263 B, so six locations would have to cost
> under 23 B each, less than a location's 32-byte key. The budget cannot be
> met while the catalogue keeps a location for each object at this shape.
> [Q26](open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference)
> sets out the choice and models each option.

> **2026-12: the decision is made.** The maintainer chose Q26's option (a),
> and NFR-PERF-011 now asks for at most **900 B/version at scale M's own
> shape**: scale M under about 9 GB, scale L under about 90 GB. The
> measurement above meets it, 873 B/version at 100 000 versions. A tenth of
> the files changing per snapshot costs 878, and a hundredth 963, which the
> row records beside its target. Smaller catalogues cost slightly more,
> their trees less full: 904 B/version at 3 000 versions.

Every segment reference here is a **distinct** object, which is the no-dedup
upper bound on `object_locations`; a corpus with cross-version dedup holds
fewer rows there for the same reference count. The floor is unaffected by
that and is the honest lower bound.

---

## 6. Forensic rebuild rate (NFR-PERF-012)

`RebuildRateBenchmark` publishes a tree, deletes its **whole index plane** —
the premise a forensic rebuild runs under — and times the rebuild from
recovery footers alone.

| Files | Blobs | Records | Elapsed | records/s | blobs/s | reads/record |
|---:|---:|---:|---:|---:|---:|---:|
| 2 000 | 2 | 4 035 | 1.30 s | 3 104 | 1.5 | 0.51 |
| 4 000 | 2 | 8 066 | 2.37 s | 3 402 | 0.8 | 0.51 |

**The blob is the wrong unit, and the table shows why.** A blob holds up to
65 536 records, so blobs per second varies with how full the blobs are —
4 033 records per blob here. Reported in blobs/s this pass looks like a
catastrophic 0.8 against a ≥ 500 target while doing 3 402 records/s. A
rebuild's work is per record.

**And the requirement's two clauses disagree by about two orders of
magnitude.** Scale **M** is roughly 24 000 blobs at the default 128 MiB blob
size; at ≥ 500 blobs/s that is under a minute, not the ≤ 2 hours the same
row states. One of the two numbers was written about a different blob size,
and the row cannot be marked met until that is settled.

**The measurement found a defect on the way.** The targeted walk opened a
fresh `BlobReader` per record — three ranged reads, a footer decrypt and a
record-table decode each time, then a linear scan of that table — so an
added file cost 4.4 ranged reads where it now costs 1.1. Holding one blob
across the walk fixed it; `Repository.Tests/ForensicRebuildCostTests` is
what keeps it fixed, and it asserts the **work** rather than the rate,
because a rate target is unreachable on any disk if the scan re-reads.

> **2026-12, re-measured.** The same pass at 4 000 files now takes 1.88 to
> 1.94 s, 4 152 to 4 290 records/s. Half of that was the catalogue: each
> version the walk recorded was two writes, each its own transaction. With
> those writes taken out the pass took 0.8 to 1.1 s. A rebuild now records
> them in a batch that commits every 4 096 versions, and the pass takes
> 1.36 to 1.48 s, 5 441 to 5 928 records/s. A capture records its versions
> the same way. On 200 files, a capture commits 10 times where it committed
> at least 400, and a rebuild 11 (`Repository.Tests/CatalogueBatchUseTests`).
> The unit the requirement states is still unsettled, and the two-hour
> clause is still not measured at scale M.

> **2026-12, many snapshots.** A rebuild walked every snapshot from its
> root, so a file that did not change was read again in every snapshot
> that held it. A tree is named by its content, so a tree the rebuild has
> already walked whole holds nothing a second walk would find, and the
> walk now enters each tree once per rebuild. Every snapshot is still
> recorded and still resolves every path it holds
> (`Repository.Tests/ForensicWalkOnceTests`). `rebuild-rate 4000 10`
> publishes the same 4 000 files as ten snapshots. It took 7.43 to 7.44 s
> and 40 719 ranged reads, 0.50 per record; it now takes 3.54 to 3.55 s
> and 8 204 reads, 0.10 per record. Scale M holds ten versions of each
> file, so its rebuild walks at least ten snapshots, and this is nearer
> its shape than the single snapshot above.

> **2026-12, memory.** A rebuild held two collections in memory for the
> whole scan: a map from every object any footer named to the blob
> holding it, and a set of everything its walk needed. Measured on the
> rebuilder's own identifier types, the map costs 72 bytes an entry, so
> at scale M's sixty million objects it alone is over four gigabytes
> (NFR-PERF-001). Each data footer also struck the set by walking the
> whole map, which over ten million entries, the metadata plane at scale
> M, took about 340 ms a footer. Both now wait in temporary tables beside
> the catalogue, and each data footer strikes only its own records
> ([ADR-0207](adr/0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md)).
> `Repository.Tests/ForensicRebuildMemoryTests` reads 9 to 19 bytes a
> file more live at five times the files, where it read 330 to 342. The
> tables cost a little time: `rebuild-rate 4000` takes 1.67 to 1.72 s
> where it took 1.52 to 1.66, and `rebuild-rate 4000 10` 3.80 to 3.81 s
> where it took 3.59 to 3.74.
>
> The walk also held a snapshot's folders until the snapshot's end,
> about 120 bytes a file. It now records each folder as it reaches it
> (ADR-0207 Amendment 1), and the same test, reading the live set as the
> walk reads, finds 3 to 11 bytes a file more at five times the files
> where it found 117 to 131. The walk reads the same records, 4 074 and
> 8 204 ranged reads at one snapshot and ten, and its times are within
> what two runs of either build differ by.

> **2026-12, at scale M's shape.** Scale M is ten versions of each file,
> so `rebuild-rate` with `changing` rewrites every file before each of
> ten snapshots. Each version is one 8 KB file of one segment, so the
> records are about two a version:
>
> | Files | Versions | Records | Elapsed | records/s |
> |---:|---:|---:|---:|---:|
> | 2 000 | 20 000 | 40 350 | 4.84 s | 8 345 |
> | 10 000 | 100 000 | 201 600 | 24.84 s | 8 116 |
> | 20 000 | 200 000 | 403 160 | 57.34 s | 7 031 |
> | 40 000 | 400 000 | 806 280 | 123.43 s | 6 532 |
>
> Every pass reads 0.50 ranged reads a record. **The rate falls as the
> repository grows**, by 13 % from 200 000 records to 400 000 and by 7 %
> from there to 800 000. Scale M is about sixty million records: ten
> million versions and fifty million segment references. At 6 532
> records/s that is 2.55 hours, so the two-hour clause is missed on this
> machine even if the rate fell no further; if it falls as it has, four
> to six hours. If a segment record cost nothing beside its version's,
> ten million versions at this pass's 3 266 a second would take 0.85
> hours. Which of those the requirement asks for depends on its unit,
> which is [Q28](open-questions.md#q28--what-a-forensic-rebuilds-rate-is-stated-in).
>
> `rebuild-rate` now divides a pass by the listings a rebuild makes: it
> lists the snapshots as its walk begins and the data blobs as the walk
> ends. Over ten changing snapshots, in runs up to a fifth slower than
> the table above on the same container:
>
> | Files | Metadata footers | Walk | a version | Data footers | a data record |
> |---:|---:|---:|---:|---:|---:|
> | 10 000 | 3.66 s | 21.70 s | 217 µs | 4.18 s | 42 µs |
> | 20 000 | 6.62 s | 42.81 s | 214 µs | 8.99 s | 45 µs |
> | 40 000 | 14.20 s | 96.87 s | 242 µs | 23.15 s | 58 µs |
>
> The walk is three quarters of a pass. A version there is a record read
> and opened, about 70 µs, and the catalogue's rows for it, about
> 95 µs, measured once by timing those calls inside it. A segment's
> record costs the data footers about a quarter of what a version costs
> the walk, so the 0.85 to 2.55 hours above narrow: scale M at the
> 40 000-file costs is 1.6 hours. The data footers' cost a record rose
> the most with the repository, and scale M has fifty million.
>
> **2026-12, twice the files.** The same pass at 80 000 files, with a
> rebuild's state in a file of its own beside the catalogue
> ([ADR-0209](adr/0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md)),
> 1 612 530 records in 280.06 s, 5 758 records/s:
>
> | Files | Metadata footers | a metadata record | Walk | a version | Data footers | a data record |
> |---:|---:|---:|---:|---:|---:|---:|
> | 40 000 | 14.20 s | 35 µs | 96.87 s | 242 µs | 23.15 s | 58 µs |
> | 80 000 | 31.22 s | 38 µs | 203.29 s | 254 µs | 45.54 s | 57 µs |
>
> The data footers' cost a record, which had risen fastest, held: 57 µs
> where it was 58. The walk's rose 5 %, and a metadata record's 10 %.
> Scale M at the 80 000-file costs is 1.6 hours, as it was at 40 000:
> ten million versions walked at 254 µs and their metadata records at
> 38 µs, and fifty million data records at 57 µs. Twice the repository
> moved the estimate by under a minute. That is one more point, not a
> curve, and scale M is twelve and a half times this pass's versions.

> **2026-12, a folder's manifests read together.** The walk read each
> file's manifest with a ranged read of its own. Timing its calls in
> `rebuild-rate 4000 10 changing`, where it cost 175 µs a version, the
> record read was 77 µs of that, the largest part. It now reads a manifest
> in a run with those of the folder's next files that lie within a
> mebibyte of it in the same blob
> ([ADR-0210](adr/0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)).
> Two runs of each build, alternately:
>
> | Build | Elapsed | Walk | a version | records/s | Ranged reads |
> |---|---:|---:|---:|---:|---:|
> | Before | 9.72 s, 9.32 s | 7.26 s, 6.79 s | 181 µs, 170 µs | 8 298, 8 658 | 40 740 |
> | After | 6.63 s, 6.30 s | 3.85 s, 3.74 s | 96 µs, 93 µs | 12 161, 12 807 | 1 370 |
>
> At 80 000 files, in one run with nothing else on the machine,
> 1 612 530 records took 207.44 s where they took 280.06 s, 7 773
> records/s, in 25 540 ranged reads:
>
> | Files | Metadata footers | a metadata record | Walk | a version | Data footers | a data record |
> |---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | 32.37 s | 40 µs | 131.49 s | 164 µs | 43.58 s | 54 µs |
>
> The walk's cost a version fell by half at 4 000 files and by a third at
> 80 000. What is left of it grows with the repository, from 93 to 96 µs
> at 4 000 files to 164 at 80 000. Scale M at the
> 80 000-file costs is 1.3 hours where it was 1.6: ten million versions
> walked at 164 µs and their metadata records at 40 µs, and fifty million
> data records at 54 µs.

> **2026-12, each statement prepared once.** The catalogue made a
> command for each statement it ran, at each call, so SQLite prepared
> each again: six for each version the walk recorded, and three for each
> location a footer named. Timed inside the same pass, preparing a
> version's row was 8 µs of the 22 its call took. The catalogue and the
> scan now hold what they run for each version, record, folder and tree
> ([ADR-0211](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md)).
> `rebuild-rate 4000 10 changing`, two runs of each build, alternately:
>
> | Build | Elapsed | Metadata footers | Walk | a version | Data footers | records/s |
> |---|---:|---:|---:|---:|---:|---:|
> | Before | 6.69 s, 6.73 s | 1.59 s, 1.21 s | 3.90 s, 4.16 s | 98 µs, 104 µs | 1.20 s, 1.36 s | 12 055, 11 990 |
> | After | 4.16 s, 3.80 s | 0.72 s, 0.71 s | 2.57 s, 2.34 s | 64 µs, 59 µs | 0.87 s, 0.75 s | 19 380, 21 232 |
>
> At 80 000 files, in one run with nothing else on the machine,
> 1 612 530 records took 162.74 s where they took 207.44 s, 9 909
> records/s:
>
> | Files | Metadata footers | a metadata record | Walk | a version | Data footers | a data record |
> |---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | 19.66 s | 24 µs | 107.49 s | 134 µs | 35.58 s | 44 µs |
>
> Scale M at these costs is 1.05 hours: ten million versions walked at
> 134 µs and their metadata records at 24 µs, and fifty million data
> records at 44 µs. Each cost still rises with the repository: a version
> 59 to 64 µs at 4 000 files and 134 at 80 000, a data record 19 to 22
> and 44.

> **2026-12, a footer's blob and writer numbered once.** Each location a
> footer named ran three statements: numbering its blob, numbering its
> writer, and the location, which looked both numbers up again. A
> footer's locations share both. A delta now numbers its writer and each
> blob once, and each location is one statement
> ([ADR-0212](adr/0212-a-deltas-locations-name-their-blob-and-writer-once.md)).
> A delta of 200 locations in one blob runs 207 statements where it ran
> 603. `rebuild-rate 4000 10 changing`, two runs of each build,
> alternately: the metadata footers take 0.60 and 0.51 s where they took
> 0.71 and 0.73, the data footers 0.56 and 0.51 where they took 0.79 and
> 0.73, and the pass runs at 23 565 and 23 463 records/s where it ran at
> 19 766 and 20 872. At 80 000 files, in one run with nothing else on the
> machine, 1 612 530 records took 152.73 s, 10 558 records/s:
>
> | Files | Metadata footers | a metadata record | Walk | a version | Data footers | a data record |
> |---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | 14.35 s | 18 µs | 108.46 s | 136 µs | 29.92 s | 37 µs |
>
> Scale M at these costs is 0.94 hours: ten million versions walked at
> 136 µs and their metadata records at 18 µs, and fifty million data
> records at 37 µs. The data records are most of that, 31 of its 56
> minutes, and their cost rose most with the repository: 13 to 14 µs at
> 4 000 files, 37 at 80 000.

> **2026-12, a page cache for the rebuild.** A rebuild inserts at random
> places, keyed by content hashes, in tables that outgrow SQLite's
> default page cache of about two mebibytes from the first footers. A
> rebuild now gives its catalogue's connection and its scan's 32 MiB each
> while it runs, and the catalogue caches what it did before once it ends
> ([ADR-0213](adr/0213-a-forensic-rebuild-gives-its-connections-a-page-cache.md)).
> `rebuild-rate 20000 10 changing`, two runs of each build, alternately:
> the pass takes 21.08 and 21.23 s where it took 24.87 and 25.89, the
> walk 75 and 76 µs a version where it took 86 and 92. At 80 000 files,
> in one run with nothing else on the machine, 1 612 530 records took
> 142.82 s where they took 152.73, 11 291 records/s:
>
> | Files | Metadata footers | a metadata record | Walk | a version | Data footers | a data record |
> |---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | 10.64 s | 13 µs | 104.66 s | 131 µs | 27.52 s | 34 µs |
>
> The cache saves less here, 6 % of the pass where it saved 17 % at
> 20 000 files: the tables outgrow 32 MiB further. Scale M at these costs
> is 0.87 hours: ten million versions walked at 131 µs and their metadata
> records at 13 µs, and fifty million data records at 34 µs.

> **2026-12, a hundredth of the files changed in each snapshot.** Every
> figure above rewrites every file before each snapshot, scale M's ten
> versions of each. A set between backups changes a few of its files.
> `rebuild-rate` with `percent=1` rewrites a hundredth of them, chosen at
> random, before each further snapshot, and publishes as the service
> does: each snapshot incremental against the one before through a
> catalogue, so a file not rewritten keeps its version and its segments,
> and a folder holding a changed file names the others' versions from
> the snapshots that wrote them. The shapes before publish each snapshot
> whole, as they were measured.
>
> | Files | Versions | Records | Elapsed | Walk | a version | records/s | Ranged reads |
> |---:|---:|---:|---:|---:|---:|---:|---:|
> | 4 000 | 4 360 | 9 069 | 6.11 s, 6.50 s | 5.92 s, 6.32 s | 1 358 µs, 1 449 µs | 1 484, 1 395 | 10 159 |
> | 40 000 | 43 600 | 90 501 | 361.69 s | 360.65 s | 8 272 µs | 250 | 99 596 |
>
> A version costs the walk 27 to 29 times what it costs in the
> every-file-changed shape at 4 000 files, and about six times as much
> again at 40 000, and the walk is nearly all of the pass. Counted once inside the 4 000-file pass,
> the walk opened a footer 2 486 times over 10 metadata blobs, where the
> every-file-changed pass opened each once, and read 20 864 manifests for
> 4 360 versions. A folder with one changed file holds the rest at the
> versions earlier snapshots wrote, in those snapshots' blobs, so its walk
> moves between blobs, and the walk holds one blob's footer at a time
> ([ADR-0210](adr/0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)):
> each return opens and decodes it again, and a footer grows with the
> repository. The walk also reads again the manifest of every unchanged
> file in a folder that changed.

> **2026-12, a record read from where the scan found it.** The scan now
> keeps each metadata record's entry from its blob's footer, and each
> metadata blob's envelope. The walk frames a blob from those and opens
> no footer, and it reads a folder's manifests a blob at a time
> ([ADR-0214](adr/0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md)).
> With a hundredth of the files changed:
>
> | Files | Elapsed | Walk | a version | records/s | Ranged reads |
> |---:|---:|---:|---:|---:|---:|
> | 4 000 | 1.53 s, 1.56 s, where 6.11 and 6.50 | 1.35 s, 1.34 s | 308 µs, 307 µs, where 1 358 and 1 449 | 5 918, 5 798 | 1 498, where 10 159 |
> | 40 000 | 14.18 s, where 361.69 | 12.94 s | 297 µs, where 8 272 | 6 381 | 14 219, where 99 596 |
>
> A version now costs the walk the same at 40 000 files as at 4 000.
> It still costs five or six times what it costs when every file
> changes. The walk still reads 20 864 manifests for 4 360 versions at
> 4 000 files, as counted on the build before: each changed folder's
> unchanged files are read again and recorded again.
>
> With every file changed, measured back to back with the build before:
>
> | Files | Build | Elapsed | Metadata footers | Walk | a version | Data footers | Ranged reads |
> |---:|---|---:|---:|---:|---:|---:|---:|
> | 4 000 | before | 3.18 s, 2.98 s | 0.49 s, 0.43 s | 2.19 s, 2.11 s | 55 µs, 53 µs | 0.49 s, 0.44 s | 1 370 |
> | 4 000 | this | 3.37 s, 3.07 s | 0.55 s, 0.57 s | 2.32 s, 2.01 s | 58 µs, 50 µs | 0.50 s, 0.49 s | 1 340 |
> | 80 000 | before | 136.91 s | 11.20 s | 99.09 s | 124 µs | 26.62 s | 25 540 |
> | 80 000 | this | 129.24 s | 12.52 s | 91.92 s | 115 µs | 24.79 s | 25 390 |
>
> At 4 000 files the two are within their own spread, with the metadata
> footers a tenth of a second slower: each record's row in the scan's
> file holds its place now. At 80 000 files the pass is 6 % faster, the
> walk most of that: 115 µs a version where 124. A metadata record costs
> 15 µs where it cost 14, and a data record 31 where it cost 33, though
> the data footers do nothing differently. Scale M at these costs is 0.79 hours: ten
> million versions walked at 115 µs and their metadata records at
> 15 µs, and fifty million data records at 31 µs. That is one run of each
> build at 80 000 files.

> **2026-12, each version read once.** The walk now marks a version it
> recorded whole, by where the scan found it, and reads no version so
> marked, however many folders name it
> ([ADR-0215](adr/0215-a-forensic-walk-reads-each-file-version-once.md)).
> With a hundredth of the files changed:
>
> | Files | Elapsed | Walk | a version | records/s | Ranged reads |
> |---:|---:|---:|---:|---:|---:|
> | 4 000 | 0.75 s, 0.74 s, where 1.45 and 1.39 | 0.57 s, 0.54 s | 130 µs, 125 µs, where 281 and 278 | 12 055, 12 261 | 803, where 1 498 |
> | 40 000 | 5.66 s, where 14.18 | 4.71 s | 108 µs, where 297 | 15 983 | 7 282, where 14 219 |
>
> A version there costs the walk two and a half times what it costs
> when every file changes, where it cost five or six times: a folder that
> changed is still read and recorded whole. With every file changed, the
> marks cost about 2 µs a version, alternately with the build before: the
> walk took 50 and 52 µs a version at 4 000 files where it took 48 and
> 50, and 73 at 20 000 files where it took 71. At 80 000 files, back to
> back, the pass took 132.58 s where it took 131.93, and the walk 119 µs a
> version where it took 118; a metadata record cost 15 µs and a data
> record 32. Scale M at these costs is 0.82 hours, where the build
> before's run beside it gives 0.81: the two runs of the build before at
> 80 000 files, 129.24 s and 131.93 s, differ by more.

> **2026-12, twice the files again.** The same pass at 160 000 files,
> 1.6 million versions, 16 % of scale M's: 3 225 030 records, of which
> 1 625 030 metadata and 1 600 000 data. `rebuild-rate` now takes
> `cache=MiB`, the page cache each of the rebuild's two connections is
> given ([ADR-0213](adr/0213-a-forensic-rebuild-gives-its-connections-a-page-cache.md)).
> At this scale one run of each misleads. The first run at 160 000 files
> took 337.49 s, 15 % longer than the slowest of four later runs of the
> same build and shape, and a first pair at the two caches made the larger look
> twice as good as it is. These runs were taken one after another,
> alternating what they compare:
>
> | Files | Page cache | Runs | Elapsed | a metadata record | a version | a data record |
> |---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | 32 MiB | 2 | 128.37 s, 125.69 s | 14 µs, 14 µs | 116 µs, 113 µs | 30 µs, 30 µs |
> | 160 000 | 32 MiB | 4 | 285.53 s to 292.85 s | 16 µs to 17 µs | 127 µs to 131 µs | 35 µs to 36 µs |
> | 160 000 | 128 MiB | 2 | 256.91 s, 285.29 s | 13 µs, 16 µs | 116 µs, 129 µs | 31 µs, 34 µs |
>
> At the default cache, twice the repository took 2.28 times as long:
> a version cost about an eighth more and a record about a fifth more.
> Scale M at the 160 000-file costs is 0.90 hours: ten million versions
> walked at 129 µs and their metadata records at 17 µs, and fifty
> million data records at 35 µs. The 80 000-file runs beside them give
> 0.77. Scale M is six times this pass's versions. If each doubling still
> raised the costs by a sixth, as this one did, scale M would take about
> 1.3 hours. Four times the cache took 3 to 10 % less, 0.83 hours at
> scale M. One run at 1 GiB a connection took 340.61 s, as long as that
> first run at 32 MiB: nothing here says a larger cache buys more.

> **2026-12, what each phase reads and writes.** On Linux `rebuild-rate`
> now reports, for each phase, what the process read and wrote, from
> `/proc/self/io`: bytes and calls at the interface, whether or not a disk
> was reached. That counts the store's reads too, since the store here is
> local files, but they are few: the 160 000-file pass makes 50 730
> ranged reads against 25.7 million read calls. The counts do not move
> with the host: two runs at 80 000 files, either side of a restart onto a
> slower one, agree within 0.1 %. At the default cache, each unit's share:
>
> | Files | Walk, a version: read, written | calls | Data footers, a record: read, written | calls | Metadata footers, a record: read, written |
> |---:|---:|---:|---:|---:|---:|
> | 10 000 | 5.5 KiB, 7.3 KiB | 3.7 | 1.6 KiB, 3.0 KiB | 1.5 | 0.4 KiB, 0.7 KiB |
> | 20 000 | 9.5 KiB, 11.4 KiB | 6.5 | 2.3 KiB, 4.3 KiB | 2.2 | 0.4 KiB, 0.7 KiB |
> | 40 000 | 20.8 KiB, 18.3 KiB | 12.9 | 3.8 KiB, 6.1 KiB | 3.2 | 0.5 KiB, 0.9 KiB |
> | 80 000 | 34.4 KiB, 25.4 KiB | 19.8 | 10.5 KiB, 8.2 KiB | 6.5 | 1.9 KiB, 2.0 KiB |
> | 160 000 | 46.0 KiB, 31.6 KiB | 25.6 | 14.9 KiB, 10.9 KiB | 8.8 | 5.2 KiB, 4.6 KiB |
>
> What rises with the repository is what each unit reads and writes:
> from 10 000 files to 160 000, a version's walk reads eight times as much
> and writes four times as much, and a data record reads nine times as
> much. That reads as inserts into tables keyed by a hash outgrowing the
> page cache: each insert lands on a leaf no other insert near it shares,
> reads it if the cache has let it go, and dirties it, so the log and the
> checkpoint each write a page for it. The time follows the calls. On one
> host, from 10 000 files to 80 000, the walk took 61, 67, 81 and 97 µs a
> version as it made 3.7 to 19.8 calls. Here every read is served from
> memory, since the container's 15 GiB holds the files. Where a
> catalogue outgrows memory, each of those reads is a read from disk.

> **2026-12, locations written in key order.** What each footer locates
> now waits in the scan's file as the footer is read, and is written into
> the catalogue once every footer the scan will read is read, the
> locations in the order of their table's key
> ([ADR-0216](adr/0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)).
> The data footers' phase now ends with that writing. Back to back with
> the build before:
>
> | Files | Build | Elapsed | Metadata footers | Walk | Data footers and the writing | Footers' reads |
> |---:|---|---:|---:|---:|---:|---:|
> | 80 000 | before | 119.55 s | 11.40 s | 86.24 s | 21.91 s | 9.5 GiB |
> | 80 000 | this | 107.77 s | 6.77 s | 87.00 s | 14.00 s | 1.4 GiB |
> | 160 000 | before | 271.80 s | 24.64 s | 191.54 s | 55.63 s | 30.9 GiB |
> | 160 000 | this | 253.87 s | 16.29 s | 203.97 s | 33.61 s | 7.9 GiB |
>
> The walk is unchanged, and reads and writes what it did to within
> 0.1 %; its 12 s at 160 000 files are the runs' own spread. One run
> that timed the writing apart puts it at 9.92 s for 1 612 530 locations
> and 20.21 s for 3 225 030, 6.2 and 6.3 µs a location with the scan's
> sort of them, so it does not grow with the repository. What does is
> left in the scan's own file. A metadata record costs 8.3 µs at
> 80 000 files and 10.0 at 160 000, chiefly as the scan notes where it
> found it, by its identifier. A data record costs the scan 5.5 µs and
> 8.0, chiefly as it strikes its identifier from what the walk needs.
> With the walk at the build before's 120 µs a version, scale M at
> these costs is about 0.58 hours, where the build before's run beside
> it gives 0.86: ten million versions walked and their metadata records
> at 10.0 µs, fifty million data records at 8.0, and sixty million
> locations written at 6.3.

> **2026-12, what the walk needs noted in the order it meets it.** The
> walk now notes each object a version needs at the end of a table kept
> in the order noted, and puts the notes in identifier order, each once,
> as it ends. A whole rebuild strikes what its data footers located once,
> after the last, rather than as it reads each
> ([ADR-0217](adr/0217-a-forensic-walk-notes-what-it-needs-unsorted.md)).
> Back to back with the build before:
>
> | Files | Build | Elapsed | Metadata footers | Walk | a version | Walk's reads, a version | Data footers and the writing | Their reads |
> |---:|---|---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | before | 94.58 s | 5.99 s | 76.20 s | 95 µs | 34.4 KiB | 12.39 s | 707 MiB |
> | 80 000 | this | 83.57 s | 5.80 s | 64.18 s | 80 µs | 30.4 KiB | 13.58 s | 734 MiB |
> | 160 000 | before | 274.42 s | 17.19 s | 223.91 s | 140 µs | 46.0 KiB | 33.31 s | 4 014 MiB |
> | 160 000 | this | 248.44 s | 18.37 s | 201.16 s | 126 µs | 40.4 KiB | 28.91 s | 1 479 MiB |
>
> The pass takes about a tenth less at both sizes. At 160 000 files a
> version's walk writes 25.2 KiB where it wrote 31.6. The data footers'
> phase reads under half what it did there. At 80 000 files it takes a
> second longer: the table the footers struck from still fitted the
> cache, and the one strike at the end costs about what those strikes
> did. The metadata footers are unchanged and read and write what they
> did to within 0.1 %, so their second at 160 000 files is the runs' own
> spread. Scale M at these costs is about 0.56 hours, where the build
> before's run beside it gives 0.64. That is ten million versions walked
> at 126 µs and their metadata records at 11.3, fifty million data
> records at 5.4, and sixty million locations written at the 6.3 µs
> measured before. What still grows with the repository is the walk: it
> reads 30.4 KiB a version at 80 000 files and 40.4 at 160 000, as it
> looks up where the scan found each record and records each version in
> the catalogue, both kept by identifier.

> **2026-12, each version's catalogue rows kept until the end.** The
> walk no longer records a file version in the catalogue as it reads it.
> Each version's row and what it needs wait in the scan's file, and are
> written into the catalogue in the order of their tables after the
> locations ([ADR-0218](adr/0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md)). A probe of
> the build before at 80 000 files counted each connection's cache
> misses: 1.53 million of the walk's were the catalogue's, 1.9 a
> version, against 0.33 million in the scan's file. Back to back with
> the build before:
>
> | Files | Build | Elapsed | Metadata footers | Walk | a version | Walk's reads, a version | Data footers and the writing | Their reads |
> |---:|---|---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | before | 117.28 s | 8.69 s | 92.99 s | 116 µs | 30.3 KiB | 15.60 s | 670 MiB |
> | 80 000 | this | 69.46 s | 7.65 s | 29.87 s | 37 µs | 4.6 KiB | 31.94 s | 1 040 MiB |
> | 160 000 | before | 251.33 s | 19.01 s | 201.22 s | 126 µs | 40.5 KiB | 31.10 s | 1 350 MiB |
> | 160 000 | this | 127.95 s | 18.94 s | 59.39 s | 37 µs | 6.0 KiB | 49.62 s | 2 090 MiB |
>
> At 160 000 files the pass takes about half as long. The walk costs
> 37 µs a version at both sizes, where it cost 116 and 126, and writes
> 1.4 KiB a version, where it wrote 20.6 and 25.2. The data footers'
> phase now ends by writing the versions too. That takes 16.3 s more at
> 80 000 files and 18.5 at 160 000, the runs' own spread among it: about
> 12 µs a version for its row and its contents at the larger.
>
> Scale M at these costs is about 0.37 hours, where the build before's
> run beside it gives 0.58. That is:
> - ten million versions walked at 37 µs, and their metadata records at
>   11.7;
> - fifty million data records at 6.8;
> - sixty million locations written at 6.3;
> - ten million versions written at 12.
>
> The walk's reads still rise, from 4.6 KiB a version at 80 000 files to
> 6.0 at 160 000, as it looks up where the scan found each record. Its
> time did not rise.

> **2026-12, what the metadata footers found noted unsorted.** The scan
> now notes each record a metadata footer names at the end of a table
> kept in the order noted. It puts the notes in identifier order, each
> object once as first noted, as the walk begins
> ([ADR-0219](adr/0219-a-forensic-scan-notes-what-it-found-unsorted.md)). Back to back with the
> build before:
>
> | Files | Build | Elapsed | Metadata footers | a record | Their reads | Walk | Data footers and the writing |
> |---:|---|---:|---:|---:|---:|---:|---:|
> | 80 000 | before | 59.88 s | 7.13 s | 8.8 µs | 776 MiB | 28.25 s | 24.50 s |
> | 80 000 | this | 60.54 s | 6.52 s | 8.0 µs | 372 MiB | 28.90 s | 25.12 s |
> | 160 000 | before | 127.09 s | 18.19 s | 11.2 µs | 4 027 MiB | 59.11 s | 49.80 s |
> | 160 000 | this | 120.11 s | 11.55 s | 7.1 µs | 644 MiB | 58.55 s | 50.01 s |
>
> The metadata phase includes putting the notes in order. Where the
> table still fitted the cache, at 80 000 files, the pass is within its
> own spread. At 160 000 files a metadata record costs 7.1 µs, where it
> cost 11.2, and the phase reads a sixth of what it did. A record cost
> the build before 8.8 µs and then 11.2, and costs this one 8.0 and then
> 7.1, so it no longer rises with the repository. Scale M at the
> 160 000-file costs is about 0.36 hours, where the build before's run
> beside it gives 0.37.

> **2026-12, locations copied by the catalogue.** The catalogue now
> copies what the footers located from the scan's file in SQL. The scan
> numbers the locations in the locations table's order, and the
> catalogue attaches its file and copies them a range of 65 536 at a
> time ([ADR-0220](adr/0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md)). Row by row,
> each location was read out of the scan and inserted on its own: a
> probe at 80 000 files put that at 10.21 s for 1.6 million locations,
> and a single copying statement at 4.23. Back to back with the build
> before:
>
> | Files | Build | Elapsed | Metadata footers | Walk | Data footers and the writing |
> |---:|---|---:|---:|---:|---:|
> | 80 000 | before | 59.80 s | 6.38 s | 27.99 s | 25.43 s |
> | 80 000 | this | 57.99 s | 6.87 s | 30.25 s | 20.87 s |
> | 160 000 | before | 121.55 s | 11.91 s | 58.55 s | 51.09 s |
> | 160 000 | this | 118.25 s | 12.47 s | 62.13 s | 43.65 s |
>
> The last phase takes 4.6 s less at 80 000 files and 7.4 s less at
> 160 000. A location now costs about 4.0 µs to write where it cost 6.3.
> That is less than the single statement saved: numbering the locations
> in order is a copy of its own, and the phase reads and writes a sixth
> more for it. The walk is unchanged, and its 2 to 4 s are the runs' own
> spread. Scale M at the 160 000-file costs is about 0.33 hours, where
> the build before's run beside it gives 0.37. That is:
> - ten million versions walked at 37 µs, and their metadata records at
>   7.3;
> - fifty million data records at 7.6, the strike of what was located
>   included;
> - sixty million locations written at 4.0;
> - ten million versions written at 11.6.

> **2026-12, versions' rows copied by the catalogue.** The versions' rows
> the walk kept are now copied from the scan's file as the locations are
> ([ADR-0221](adr/0221-the-catalogue-copies-the-versions-a-forensic-walk-kept-from-its-scan.md)). Back to back with the
> build before:
>
> | Files | Build | Elapsed | Metadata footers | Walk | Data footers and the writing |
> |---:|---|---:|---:|---:|---:|
> | 80 000 | before | 54.48 s | 6.97 s | 27.94 s | 19.57 s |
> | 80 000 | this | 52.74 s | 6.64 s | 27.99 s | 18.11 s |
> | 160 000 | before | 115.51 s | 12.24 s | 61.47 s | 41.80 s |
> | 160 000 | this | 115.84 s | 13.00 s | 62.71 s | 40.13 s |
>
> The last phase takes 1.5 s less at 80 000 files and 1.7 s less at
> 160 000, about 1 µs a version at the larger. The whole pass at 160 000
> files is within the runs' own spread. Scale M at these costs moves by
> about ten seconds, and stays about 0.33 hours.

> **2026-12, the unit settled.** [Q28](open-questions.md#q28--what-a-forensic-rebuilds-rate-is-stated-in) is
> settled as records per second: NFR-PERF-012 asks for at least 8 333 a
> second, sustained to scale M's catalogue, which is sixty million records
> in two hours. On the costs above at 160 000 files, scale M takes about
> 0.33 hours at its own shape, about 50 000 records/s, six times what the
> row asks. The pass itself, two records a version, ran at 27 841
> records/s at 160 000 files, and with a hundredth of the files rewritten
> at 15 983 at 40 000 files.
>
> No pass has run at scale M. The largest is 16 % of its versions.
> Between 80 000 and 160 000 files a version's walk rose from 35 to 39 µs
> and the last phase's cost a version from 22.6 to 25.1 µs, about a
> tenth, and a metadata record's held at about 8 µs. If every cost rose
> by a fifth at each of the 2.6 doublings still to come, scale M would
> take about 0.53 hours, about 31 000 records/s. These are this
> container's figures, with the store's reads served from memory, and not
> the reference machine's ([Q8](open-questions.md#q8--reference-machine-definition)).

> **2026-12-04, at the format this build creates.** Every rebuild above
> was of a repository the benchmark published at format 2, which no
> backup has been written as for several formats. It publishes at the
> format this build creates now, format 10: format 9's containers,
> headers that state no plaintext length, and every record padded to a
> Padmé length behind a skippable frame. The same build at each format,
> `rebuild-rate N 10 changing`, run in the order the table gives:
>
> | Files | Format | Elapsed | Metadata footers | Walk | Data footers | Walk read | records/s |
> |---:|---:|---:|---:|---:|---:|---:|---:|
> | 80 000 | 2 | 50.20 s | 6.48 s | 25.25 s | 18.47 s | 3 644 MiB | 32 125 |
> | 80 000 | 10 | 52.27 s | 6.64 s | 27.15 s | 18.48 s | 3 691 MiB | 30 851 |
> | 160 000 | 10 | 104.19 s | 12.24 s | 54.04 s | 37.90 s | 9 395 MiB | 30 954 |
> | 160 000 | 2 | 92.47 s | 10.44 s | 49.37 s | 32.66 s | 9 355 MiB | 34 875 |
> | 160 000 | 2 | 99.03 s | 12.07 s | 52.56 s | 34.40 s | 9 357 MiB | 32 566 |
> | 160 000 | 10 | 98.25 s | 11.07 s | 53.22 s | 33.96 s | 9 397 MiB | 32 825 |
>
> The rebuild costs the same at both formats. A rebuild reads 0.6 to
> 1.2 % more at format 10 in all (5 402 MiB against 5 339 at 80 000
> files, 12 735 against 12 662 in the first pair at 160 000), the
> padding on records it reads by their span, and the first pair at 160 000 files, which ran format 10 first,
> made it look 13 % slower; run the other way round, the two were within
> a second. At 160 000 files a version's walk costs 33 to 34 µs at
> format 10 and 31 to 33 at format 2, so scale M's estimate, about 0.33 hours and
> about 50 000 records/s, does not move. NFR-PERF-012 is met on the
> format a backup is written as.
>
> **Publishing the repository the rebuild reads is not the same.** At
> format 10 it took 1.39 to 1.47 times as long at every size and in
> either order: 21.4 s against 15.4 at 4 000 files, 419.8 against 286.1
> at 80 000, and 802.0 and 835.5 against 574.4 and 576.0 at 160 000. Each
> file here is 8 000 bytes and is published as its own version, ten
> times over, so that is a cost per small file and not per byte: the
> memory gate's 64 GiB, one file, archived at the same rate at both
> formats (phase-2 benchmarks, twelfth run). No requirement states a rate
> for many small files, and what in the formats between 2 and 10 costs
> it is not yet attributed.
>
> **2026-12-04, later: the cost found, and most of it removed.** Built at
> each format from 2 to 10, `rebuild-rate 8000 10 changing` published in
> 30.0 to 31.5 s at format 2 and 42.0 to 45.5 s at every format from 3
> on: the cost arrived with format 3, and nothing after it added to it.
> Format 3 seals a key into every data record, and each seal made an
> ephemeral X25519 key and agreed it with the repository's sealing key on
> the archive session's ordered stage, where nothing runs beside it. A
> scratch build that skipped that seal published at formats 3 and 10 in
> 34.1 to 35.4 s, so the seal was about four fifths of what format 3
> added. [ADR-0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)
> makes the ephemeral key and its agreement ahead, on a producer of the
> session's own, and leaves the stage the key derivation and the AEAD.
> Run alternately with the build before it, at format 10:
>
> | Files | Before | After | Format 2, earlier |
> |---:|---:|---:|---:|
> | 8 000 | 45.0 s, 44.3 s | 32.1 s, 33.4 s | 30.0 s, 31.5 s |
> | 80 000 | 412.2 s | 294.5 s | 286.1 s |
>
> Format 10 now publishes within 3 % of format 2 at 80 000 files, where
> it took 1.44 times as long. Of the 8 000-file run's 80 000 shares,
> 1 383 were made at the take because the producer had none ready. The
> rebuild that follows did not move: 4.70 to 5.19 s against 4.76 to 4.81
> at 8 000 files, and 48.02 s against 51.83 at 80 000.

> **2026-12-04, later still: the reuse lookup prepared once**
> ([ADR-0211](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md)
> Amendment 1). `rebuild-rate` publishes every file changed without a
> catalogue, as its figures above were measured, so it asks no reuse
> lookup. The service publishes through one, and so does `restore-rate`
> ([§8](#8-a-whole-snapshot-restore-of-many-small-files)). For every
> segment and manifest, the dedup gate asked that catalogue for a reuse
> candidate (NFR-PERF-010) through a command made anew, so SQLite prepared
> the statement again every time. That is two lookups a small file, each on
> the path of a publish that writes one file after another. A sampled
> profile of 20 000 files put 1 058 samples in the lookup, about seven in
> ten of them preparing. The catalogue now holds the lookup, and the
> gate's other two. `restore-rate`'s publish of 80 000 files of 8 000 bytes
> as one snapshot, the builds alternating on memory-backed storage:
>
> | Format | Before | After |
> |---:|---:|---:|
> | 10 | 25.3 s, 25.8 s | 18.1 s, 19.8 s |
> | 2 | 21.8 s, 21.9 s | 15.8 s, 18.2 s |
>
> About a quarter of the publish went, 60 to 80 µs a file for its two
> lookups. The restore that follows did not move: 14.5 to 16.5 s at
> format 10 and 13.2 to 13.7 s at format 2, before and after.

> **2026-12-04, later still: a file of one segment not staged**
> ([ADR-0029](adr/0029-pipeline-and-service-concurrency.md) Amendment 12).
> Timed with scratch probes, that publish spent 187 µs on each file. Archiving
> it took 143 of them: about 47 preparing its one segment, 51 appending it,
> and most of the rest in the staged pipeline's tasks and the waits between
> them, which a file of one segment has nothing to overlap. Its segment is now
> prepared and appended on the task archiving the file. The builds alternated
> six times at each format on memory-backed storage:
>
> | Format | Before | After | Medians |
> |---:|---:|---:|---:|
> | 2 | 16.1 to 19.9 s | 14.3 to 15.6 s | 17.0 s, then 15.25 s |
> | 10 | 14.5 to 27.2 s | 13.7 to 19.5 s | 19.65 s, then 16.2 s |
>
> At format 2 every run after was faster than every run before, by about
> 22 µs a file. At format 10 the container spread the runs too far for the
> ranges to separate, so only the medians compare. The restore did not move.

> **2026-12-04, later still: what the publish leaves of the processor.**
> `restore-rate` now prints the publish's processor time beside its elapsed
> time. Over the same 80 000 files, after the two changes above:
>
> | Format | Elapsed | Processor | Cores busy of 4 |
> |---:|---:|---:|---:|
> | 10 | 16.8 s, 18.6 s | 34.4 s, 38.2 s | 2.05 |
> | 2 | 18.1 s, 17.6 s | 25.0 s, 24.3 s | 1.38 |
>
> What is left on the publish's serial path is spread across many costs,
> each a tenth of a file or less. What remains is the processor the publish
> does not use, since it still takes one file after another.
> [ADR-0229](adr/0229-small-files-are-archived-several-at-a-time.md) takes
> its headroom from these figures: at most about half the time at format 10,
> and about two thirds at format 2, unless what a file costs falls too.

> **2026-12-05: small files archived several at a time**
> ([ADR-0229](adr/0229-small-files-are-archived-several-at-a-time.md)
> Amendment 1). `restore-rate` takes the publish's concurrency as its fourth
> argument. Over the same 80 000 files, the builds and settings alternating
> on memory-backed storage, against the build before the walk's window:
>
> | Build | Format 10 | Format 2 |
> |---|---:|---:|
> | Before the window, one file at a time | 15.5 s, 17.1 s; 2.0 cores | 14.4 s, 13.4 s; 1.4 cores |
> | Concurrency 1 | 16.4 s, 17.0 s; 2.0 cores | 13.5 s, 14.7 s; 1.4 cores |
> | Concurrency 2, the default | 12.2 s, 13.5 s; 2.2 cores | 11.1 s, 10.8 s; 1.8–1.9 cores |
> | Concurrency 4 | 12.2 s, 11.1 s; 2.4 cores | 8.4 s, 8.7 s; 2.1–2.2 cores |
>
> At concurrency 1 the publish is what it was. At the default of 2 about a
> fifth of it goes at both formats. At 4 more than a quarter goes at format
> 10 and two fifths at format 2. It keeps 2.4 and 2.2 cores of 4 busy, not four. What
> is left is done once a file on one thread: the walk's scan, lookups and
> recording, and the appends under the two writers' locks. Which of them
> binds is not measured yet. The processor time did not rise, and the
> restore did not move.

> **2026-12-05, later: what holds the small-file publish**
> ([ADR-0229](adr/0229-small-files-are-archived-several-at-a-time.md)
> Amendment 2). Neither of the two above. The engine now times the
> publication's last step, projecting what was published into the live
> catalogue, and `restore-rate` prints it under the publish:
>
> | Format, concurrency | Publish | Cores | Of which, the projection |
> |---|---:|---:|---:|
> | 10, 4 | 10.96 s, 10.91 s | 2.45–2.49 | 1.95 s, 2.05 s (18–19 %) |
> | 10, 1 | 16.10 s | 2.06 | 2.01 s (12 %) |
> | 2, 4 | 9.13 s | 2.13 | 1.89 s (21 %) |
>
> The projection takes about 2 s at every setting, and it runs on one
> thread once the walk is done. The rest was attributed with timing probes
> in a scratch build and a sampled profile. At format 10 and concurrency 4
> the walk takes 8.0 to 8.5 s at 3.0 to 3.1 cores of 4, so it is
> processor-bound. Its own work is about 20 µs a file. A file waited 79 to
> 90 µs for the data writer's lock and held it 50 to 54. A prototype that
> sealed each record before taking the lock cut that to 14 and 17.5 µs, and
> the publish did not move. Neither did windows of 8 and 16. A file costs
> the walk about 300 to 330 µs of processor. About 30 % of that is the
> X25519 share each data record is sealed with, about 78 µs alone on this
> machine.

> **2026-12-09: what one agreement a blob buys**
> ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
> Amendment 2). Format 12 seals a data blob's records under one key
> agreement. `restore-rate` now prints the walk's elapsed and processor
> time, the records and data blobs it wrote, and how many ephemeral keys the
> stored shares carry. The same 80 000 files at concurrency 4, formats 11,
> 12 and 2 alternated for twelve rounds on a 4-core Xeon at 2.30 GHz,
> medians:
>
> | Format | Walk | Its processor | Cores | Publish | Agreements |
> |---:|---:|---:|---:|---:|---:|
> | 11 | 8.82 s | 26.07 s | 2.96 | 11.79 s | 80 000 |
> | 12 | 7.46 s | 19.45 s | 2.60 | 10.38 s | 10 |
> | 2 | 6.29 s | 16.16 s | 2.61 | 9.26 s | none a record |
>
> Format 12 takes out the agreement, 87 µs of processor a record, about
> what a key and its agreement cost alone here. Its walk keeps 2.6 cores
> busy, as format 2's does, where format 11's keeps 3.0, so the processor
> it saves takes 1.4 s off the walk where at 3.0 it would take 2.3. A
> window of 8 did not change that. The restore did not move.

> **2026-12-10: a reader keeps a blob's agreement**
> ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
> Amendment 4). A restore grant keeps the X25519 secret a format-12 blob's
> first share gives and opens the blob's other records under it.
> `restore-rate` now prints the agreements the grant made. The same 80 000
> files, formats 11, 12 and 2 alternated for twelve rounds on the same
> machine, the restore's medians:
>
> | Format | Restore | Its processor | Cores | Agreements |
> |---:|---:|---:|---:|---:|
> | 11 | 6.58 s | 16.93 s | 2.57 | 80 000 |
> | 12 | 6.28 s | 10.32 s | 1.65 | 10 |
> | 2 | 5.75 s | 8.75 s | 1.51 | 10, one a blob's envelope |
>
> Format 12 takes 6.60 s off the restore's processor, 83 µs a record, what
> an agreement costs alone here, and 0.29 s off its time, in every round.
> The opens already ran across the cores beside the restore, so the
> processor they took was not what held its time.

> **2026-12-10, later: what still separates format 12 from format 2**
> ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
> Amendment 5). The same 80 000 files at formats 2, 3, 8, 9, 10, 11 and
> 12, the order rotated each round, for eight rounds on the same machine,
> medians:
>
> | Format | Walk | Its processor | Publish | Restore | Its processor |
> |---:|---:|---:|---:|---:|---:|
> | 2 | 6.03 s | 15.81 s | 8.85 s | 5.67 s | 8.59 s |
> | 3 | 8.60 s | 24.98 s | 11.41 s | 6.33 s | 16.67 s |
> | 8 | 8.29 s | 24.73 s | 11.17 s | 6.47 s | 16.84 s |
> | 9 | 8.65 s | 25.10 s | 11.59 s | 6.42 s | 16.73 s |
> | 10 | 8.39 s | 24.77 s | 11.32 s | 6.55 s | 16.89 s |
> | 11 | 8.58 s | 24.70 s | 11.38 s | 6.57 s | 16.95 s |
> | 12 | 7.05 s | 18.34 s | 9.97 s | 6.23 s | 10.33 s |
>
> Round by round, format 12 walks 0.95 s longer than format 2 on 2.73 s
> more processor, and restores 0.51 s later on 1.74 s more. No step from 3
> to 11 moves either by more than its rounds spread either side of zero.
> Probes in a scratch build, not committed, put the walk's difference under
> the archive session's lock: each data record's share sealed under its
> blob's agreement, 9 to 10 µs in place and 4.4 alone, and the data
> record's and its manifest's own nonce, key and cipher, 5.6 to 6.3 µs
> each. They put the restore's in its loop: format 10's padding read
> through the decoder into a second buffer, 3.2 to 3.9 µs a file, and the
> loop finding again the keys its read ahead opened, 1.8 µs. With padding
> turned off, format 12 restored in 6.13 s against 6.37. Four changes that
> keep the format would take back about a third of a second of the
> restore and 0.15 to 0.25 s of the walk; none is built. `restore-rate`
> now prints what the collector did in each half: the restore allocates
> 45.2 KiB a file at format 12 against 35.6 at format 2, and pauses for
> 0.6 to 0.8 s of it at either.

> **2026-12-10, later still: a padded raw frame read without the decoder**
> ([ADR-0224](adr/0224-format-10-a-records-stored-length-is-padded.md)
> Amendment 1). A reader copies a padded record's raw frame out without
> the decoder and outside its lock, and `restore-rate` prints how many it
> copied: at format 12, all 161 250 records the restore reads. Format 12
> with the copy, format 12 on the build before it and format 2, the order
> rotated each round, for ten rounds on the same machine, the restore's
> medians:
>
> | Arm | Restore | Its processor | Allocated a file |
> |---|---:|---:|---:|
> | 12, the copy | 6.95 s | 11.59 s | 45.3 KiB |
> | 12, before it | 6.58 s | 10.96 s | 45.3 KiB |
> | 2 | 6.14 s | 9.55 s | 35.7 KiB |
>
> Round by round the copy moved the restore by +0.05 s (−0.99 to +1.05),
> within noise, on runs that spread two to five times as wide as the
> series before. Alone, the decoder reads a raw frame of 8 000 bytes in
> 92 ns and the copy in 53, and allocating the plaintext takes 0.9 to
> 1.0 µs, an allocation the copy keeps. The unpadding Amendment 5 timed in
> place is that second buffer, not the decoder, and the 0.2 s expected of
> this change was not there to take.

> **2026-12-10, later again: a held key asked for by object**
> ([ADR-0228](adr/0228-a-restore-opens-record-keys-ahead-of-their-reads.md)
> Amendment 1). Measured in place before it was built, in two scratch
> builds, not committed: at format 12 every key a file's own prefetch
> asked about was already held, and its step that finds keys to open took
> 2.06 to 2.09 µs a file. Asking the opener by object first took 0.79 to
> 0.82 µs of that, within each run and across runs, about 0.06 s of the
> restore on its serial loop, where ADR-0235 Amendment 5 expected 1.8 µs:
> it skips locating the record and slicing its share, and in place the
> lookup under the opener's lock cost most of what asking with the share
> had, though alone it is 0.09 µs against 0.53 to 0.56. Built, and
> `restore-rate` now prints the shares its read ahead found, 80 000 at
> format 12, and the keys it found held by object, 80 000. Format 12 with
> the change, format 12 on the build before it and format 2, the order
> rotated each round, for ten rounds on the same machine, the restore's
> medians:
>
> | Arm | Restore | Its processor | Allocated a file |
> |---|---:|---:|---:|
> | 12, asking first | 6.63 s | 11.14 s | 44.85 KiB |
> | 12, before it | 6.46 s | 11.05 s | 45.30 KiB |
> | 2 | 5.95 s | 9.12 s | 35.6 KiB |
>
> Round by round the change moved the restore by −0.08 s (−1.80 to
> +1.46), within noise on runs that each spread about two seconds, and
> took 0.45 KiB a file off what it allocates in every run.

> **2026-12-10, last: the agreement's extract kept, nonces drawn in
> blocks** ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
> Amendment 6). Measured in place before they were built, in a scratch
> build, not committed, whose files took the treatments by turns inside
> each run, eight rounds at formats 12 and 2. At format 12 a file held the
> archive session's lock 41.66 µs as built, 37.66 with the agreement's HKDF
> extract kept, 38.16 with its nonce from a block and 35.17 with both, and
> the manifest builder's 12.32 as built and 9.89 with nonces from a block;
> at format 2 the arms, one piece of work there, differed by under 0.2 µs.
> A 12-byte nonce drawn alone took 3.15 µs for a data record and 2.48 for a
> manifest's, against 0.69 alone, and from a block 0.21 and 0.16. A share
> opened under a kept agreement on the restore took 9.77 µs as built and
> 6.84 with the extract kept. Both built; nothing written changes. Format
> 12 with them, format 12 on the build before them and format 2, the order
> rotated each round, for ten rounds on the same machine, medians:
>
> | Arm | Walk | Its processor | Publish | Restore | Its processor |
> |---|---:|---:|---:|---:|---:|
> | 12, with them | 7.14 s | 18.62 s | 10.25 s | 6.62 s | 10.75 s |
> | 12, before them | 7.54 s | 19.38 s | 10.62 s | 6.60 s | 10.88 s |
> | 2 | 6.62 s | 16.87 s | 9.66 s | 6.29 s | 9.47 s |
>
> Round by round they moved the walk by −0.35 s (−1.53 to +1.37), less in
> eight rounds of ten, its processor by −0.72 s (−4.11 to +3.37) and the
> restore's processor by −0.36 s (−1.82 to +0.65), less in eight. Each
> arm's walk spread over a second across its rounds, so this is consistent
> with the 0.5 s of the session's lock and 0.2 s of the builder's given up
> in place rather than a finer measure of it. The walk's gap to format 2
> went from 0.90 s to 0.53 s at the medians of the rounds' differences.

---

## 7. Time to the first restored file (NFR-PERF-015)

*2026-12.* NFR-PERF-015 asks for the first restored file within ten minutes
at scale M once every index object is lost. A targeted scan opens every
metadata footer, then data footers in the order the store lists them until
its target is located. Each footer is three ranged reads: the locator, the
footer and the envelope (`Repository.Tests/ForensicScanWaitTests`). So its
time is the number of footers before the target, times three round trips,
divided by how many footers it reads at once.

`ForensicFirstFileBenchmark` measures it. It publishes 1 600 small data
blobs, deletes the index plane, and times a scan targeted at one record
through a store that holds every request a fixed round trip. The record is
in the middle data blob the store lists, the average case, then in the
last, the worst. Each time is scaled to scale M's 24 000 data blobs (§6):

| Round trip | Target | One footer at a time | Eight at a time |
|---|---|---:|---:|
| none (local files) | middle | 0.2 min | 0.1 min |
| none (local files) | last | 0.3 min | 0.2 min |
| 30 ms | middle | 19.3 min | **2.5 min** |
| 30 ms | last | 38.5 min | **4.9 min** |
| 60 ms | middle | 36.6 min | **4.7 min** |
| 60 ms | last | 73.1 min | **9.2 min** |

**Read eight at a time, the target is met at scale M through a round trip
of up to 60 ms, and just: the worst case at 60 ms is 9.2 minutes.** Read
one at a time, as the scan did until it was made parallel and bounded
([02 §8.2](architecture/02-repository-format.md#82-forensic-rebuild)), it
is missed by about two to seven times.

Three things this does not say:
- The scaling is linear in footers, which holds while a round trip
  dominates a footer's cost. A footer at scale M holds about 128 records
  to these four, so its bytes take longer to arrive. At a slow link that
  adds to every case above.
- A round trip past 60 ms, or a store that throttles eight requests at
  once, misses the worst case.
- Nothing orders the footers by the target. The placement hint
  ([06 §10](../specifications/repository-format/06-manifests.md#10-placement-hint))
  would, and would make the worst case the average or better. It is not
  built, and on these figures the target does not wait on it.

> **2026-12, corrected.** A fourth, which this should have said: until
> [ADR-0207](adr/0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md), each
> data footer the scan applied also walked every object found so far to
> strike them from what it needed. The benchmark's metadata plane is
> small, so here that cost nothing. At scale M the metadata plane alone is
> about ten million records, a walk over them took about 340 ms (§6), and
> a scan reading 12 000 data footers spent over an hour on it. So the
> figures above were not met at scale M by the rebuilder they were
> measured on. Each footer now strikes only its own records, about 128 at
> scale M, so its cost no longer grows with the repository and the
> scaling holds as stated. The target is met from that change on.

> **2026-12-04, at the format this build creates.** The figures above
> are of a repository the benchmark published at format 2. It publishes
> at format 10 now. Run back to back, the two read the same to within
> 0.03 s on every case: eight footers at a time, a target in the middle
> data blob in 9.89 s at both, about 2.5 minutes at scale M, and one in
> the last in 19.44 and 19.46 s, about 4.9 minutes. A footer is read in
> one round trip at either format, and the round trips are the time.

> **2026-12, with the placement hint.** A backup now names where it put
> each data object it created, and a targeted scan reads those parts and
> opens the footers they name for its target before it lists any other
> ([ADR-0240](adr/0240-a-backup-publishes-where-it-put-what-it-made.md)).
> The benchmark times each case with the backup's hint, then deletes the
> hints and times it again:
>
> | Round trip | Target | Hinted, one at a time | Hinted, eight at a time | Listed, eight at a time |
> |---|---|---:|---:|---:|
> | none (local files) | middle | 0.08 s | 0.04 s | 0.15 s |
> | none (local files) | last | 0.03 s | 0.03 s | 0.20 s |
> | 30 ms | middle | 0.44 s | **0.32 s** | 9.92 s |
> | 30 ms | last | 0.41 s | **0.32 s** | 19.46 s |
> | 60 ms | middle | 0.81 s | **0.59 s** | 18.80 s |
> | 60 ms | last | 0.74 s | **0.58 s** | 36.85 s |
>
> Hinted, the scan opened one data footer wherever its target was listed:
> after the two metadata footers, it read the hint's one part and the
> target's footer. Listed, the same runs reproduced the table above to
> within 0.1 minutes once scaled, 9.2 minutes at worst through 60 ms.
>
> A hinted scan's time is not scaled by the data blobs, which no longer
> enter it. At scale M it is three terms, estimated and not measured
> there. The metadata footers: at least 153 of them at 65 536 records a
> blob over ten million records, three reads each, about 3.4 s eight at a
> time through 60 ms. The hint's parts, one read each: one a backup and 23
> for a first backup of three million data objects, about 115 MB between
> them, which a 100 Mbit/s link fetches in about 9 s. And the footers of
> the blobs that hold the target, a few for a file. Together they come to
> well under a minute, where the listed scan's worst case was 9.2.

> **2026-12, an open's envelope beside its footer.** An open now asks for
> a blob's envelope beside its footer, once its locator has answered, so
> each footer is three reads in two round trips rather than three
> ([ADR-0257](adr/0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).
> Run back to back at 30 ms, before and after:
>
> | Target | Hinted, eight at a time | Listed, one at a time | Listed, eight at a time |
> |---|---:|---:|---:|
> | middle | 0.32 → 0.27 s | 77.27 → 51.54 s | 9.93 → **6.67 s** |
> | last | 0.32 → 0.26 s | 154.17 → 102.75 s | 19.48 → **13.05 s** |
>
> Scaled to scale M, the listed scan eight at a time is about 1.7 minutes
> for a target in the middle and 3.3 for one in the last, where it was 2.5
> and 4.9. The figures before reproduce those above to within 0.1
> minutes once scaled.

---

> **2026-12, the snapshots a file target reads.** This benchmark targets a
> record, which reads no snapshot. A file target also reads its snapshot to
> walk from it, and until
> [ADR-0243](adr/0243-a-targeted-forensic-rebuild-reads-the-snapshot-its-target-names.md) it read
> every snapshot in the repository, one round trip each, to keep that one.
> None of the figures above counted them. With the hint they were the
> larger part: a thousand snapshots through 30 ms is half a minute. A
> target now reads the snapshot its key names. Through 30 ms, a file
> target in 10 snapshots rebuilds in 585 to 697 ms where it took 868 to
> 976 ms (`Repository.Tests/EndToEnd/ForensicSnapshotReadTests`).

## 8. A whole-snapshot restore of many small files

*2026-12-04.* No requirement states how fast a snapshot of many small files
restores. This was measured because format 3 gave every data record a sealed
key of its own, and opening one is an X25519 agreement. The publish side paid
for its seal on the archive session's ordered stage, and it was found and taken
off that stage ([§6](#6-forensic-rebuild-rate-nfr-perf-012), [ADR-0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)).
The question was whether the read side pays the same.

`RestoreRateBenchmark` publishes files of 8 000 bytes as one snapshot through a
catalogue and plans a restore of the whole snapshot from it. It reads each
record from where the catalogue says it is, as the service's restore does, with
no blob loaded through its footer, and runs the plan through the restore
executor into an empty folder. It reports the restore's elapsed and processor
time, its coalesced reads, and how often and for how long it asked the
catalogue where a record is. Each file is one data record and one manifest.

**On this container's disk the restore cannot be measured.** Each run was
slower than the one before, whatever its format: 80 000 files took 22.9, 43.4,
48.7 and 46.3 s run in the order 2, 10, 10, 2, and 8 000 files spread from 3.9
to 6.8 s. The disk holds back a burst of small writes, so what grew was the
disk. Everything below ran with its files on memory-backed storage
(`TMPDIR=/dev/shm/...`), the formats alternating, and each run agreed with its
twins:

| Files | Format | Elapsed | Processor |
|---:|---:|---:|---:|
| 8 000 | 2 | 4.85 s, 4.66 s, 4.17 s | 6.26 s, 6.30 s, 5.40 s |
| 8 000 | 10 | 5.25 s, 5.60 s, 5.15 s | 6.56 s, 7.14 s, 6.29 s |
| 80 000 | 2 | 40.97 s, 40.58 s, 40.30 s, 39.42 s | 45.08 s, 45.02 s, 44.86 s, 43.82 s |
| 80 000 | 10 | 46.93 s, 46.66 s, 45.72 s, 45.57 s | 51.54 s, 50.75 s, 49.87 s, 49.77 s |

Every record was read from 250 coalesced reads, none through a footer.

**Two costs, and the format is the smaller.** At 80 000 files format 10 takes
1.14 times format 2's median time, about 5.8 s or 72 µs a file. A probe around the
record-key open, not committed, counted 80 000 opens taking 7.45 s at format
10, 93 µs each, more than the difference; some of the opens overlap the work
beside them. The larger cost is the same at both formats. The restore asked the
catalogue where a record is 402 500 times, five times a file, and those queries
took 24.4 to 25.5 s: over half of every restore. The prefetch asks for a file's
manifest, the read asks again, and the same happens for its segment.

For comparison, the same restore read through each blob's footer, every blob
loaded first, as the benchmark's first version did by mistake. It took 22.9 to
24.2 s at format 2 and 31.3 to 32.3 s at format 10. That asks the catalogue
nothing, and there the 7.8 to 8.4 s of opens are the whole difference between
the formats. It is not the answer, because on a store across a network the
locations are what keep a restore's reads within NFR-PERF-009's budget. Asking
the catalogue once a record rather than five times is the answer.

Neither cost is taken off yet. In order of size:
- the catalogue lookups;
- then the record-key opens on the serial path, the restore's counterpart to
  [ADR-0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md),
  which left the reader as it was.

> **2026-12-04, later: the lookups taken off** ([ADR-0227](adr/0227-a-restore-asks-the-catalogue-where-a-record-is-once.md)).
> A lookup is now one query the catalogue holds, and a reader remembers what
> it was told for the reads that follow its read ahead. The same restore of
> 80 000 files, the builds alternating on memory-backed storage:
>
> | Format | Before | After | Asked of the catalogue |
> |---:|---:|---:|---:|
> | 10 | 44.47 s, 43.91 s | 21.03 s, 21.10 s | 402 500 in 24.0–24.2 s, then 161 250 in 1.06–1.15 s |
> | 2 | 38.59 s, 38.00 s | 12.68 s, 12.62 s | 402 500 in 24.6–25.3 s, then 161 250 in 1.02–1.06 s |
>
> Each file's manifest and segment is asked for once, and each folder once.
> A lookup costs about 7 µs where it cost 61. Format 10 now restores in 1.67
> times format 2's time. Its 8.4 s of difference is the record-key opens on
> the serial path, which is what is left.

> **2026-12-04, later still: the opens taken off the serial path**
> ([ADR-0228](adr/0228-a-restore-opens-record-keys-ahead-of-their-reads.md)).
> The keys of the records a read ahead fetches are opened together across the
> processor, each held for its read:
>
> | Format | Before | After | Keys opened ahead |
> |---:|---:|---:|---:|
> | 10 | 21.78 s, 21.08 s | 15.77 s, 15.59 s | 80 000 of 80 000 |
> | 2 | 13.08 s, 12.41 s | 12.98 s, 12.63 s | none: a format-2 blob has one key |
>
> The processor time did not change, about 26 s at format 10: the opens ran
> on the cores instead of one after another. Format 10 now restores in 1.24
> times format 2's time.

> **2026-12-05: what holds the restore now**
> ([ADR-0230](adr/0230-small-files-are-restored-several-at-a-time.md)).
> On the build where small files are archived several at a time, the same
> restore takes 13.2 s at format 10, 22.1 s of processor, so 1.67 cores of 4
> are busy. It takes 11.3 s at format 2. Scratch probes, not committed,
> split a file's 165 µs at format 10:
>
> | Stage | Format 10 | Format 2 |
> |---|---:|---:|
> | Writing its content into its spool and verifying it | 78 µs | 78 µs |
> | Reading its manifest, mostly waiting for the read ahead | 49 µs | 26 µs |
> | Writing back its streams and metadata | 9 µs | 9 µs |
> | The policy checks and the move into place | 6.5 µs | 6.4 µs |
> | Everything else | about 22 µs | about 22 µs |
>
> The executor takes one item after another. The content is about half a
> file, and it is the one stage that depends on no other file. The record-key
> opens are about a quarter of the restore's busy time, already across the
> cores. Calls into the operating system take a fifth, and the collector
> another fifth. ADR-0230 writes small files' content several at a time and
> records them in plan order.

> **2026-12-05: a file of one segment is written once.** Every product
> restore keeps parts, through the service and in direct mode, and
> `restore-rate` kept none. With a folder of parts and without, on the same
> build, the restore took the same time: 13.96 and 14.39 s with, 14.40 and
> 13.88 s without, at format 10. So the figures above stand for the
> service's path, and `restore-rate` now keeps parts as it does (`no-parts`
> restores without).
>
> On that path each file was assembled in its part, copied into the spool
> beside where it lands, and its part deleted. A file of one segment has
> nothing within it to resume from, so it is now assembled in its spool and
> written once ([ADR-0129 Amendment 1](adr/0129-a-restore-cut-short-resumes-within-a-file.md#amendment-1-2026-12-a-file-of-one-segment-is-assembled-where-it-lands)).
> Alternated three times with the build before:
>
> | 80 000 files of 8 000 bytes | Format 10 | Format 2 |
> |---|---|---|
> | Restore, before | 13.37, 13.74, 13.70 s | 12.30, 11.66, 11.49 s |
> | Restore, after | 11.08, 10.32, 10.23 s | 8.23, 7.98, 8.42 s |
> | Processor, before | 22.08, 22.38, 22.60 s | 16.65, 15.62, 15.79 s |
> | Processor, after | 16.83, 16.17, 15.87 s | 9.00, 8.72, 9.14 s |
>
> Reproduce: `TMPDIR=/dev/shm dotnet run -c Release --project tests/FallbackPlan.PerformanceTests -- restore-rate 80000 10 4`.

> **2026-12-05: small files several at a time, measured and held back.** With a file of one segment written once, ADR-0230's window of up to eight small files in flight was built and measured against a window of one, alternated twice:
>
> | 80 000 files of 8 000 bytes | Window of one | Window of eight |
> |---|---|---|
> | Format 10, restore | 10.83, 10.94 s | 9.55, 10.15 s |
> | Format 10, processor | 17.0, 17.1 s | 22.3, 23.7 s |
> | Format 2, restore | 8.71, 8.47 s | 7.34, 7.29 s |
> | Format 2, processor | 9.5, 9.2 s | 14.5, 15.0 s |
>
> The content of a file is now a small part of its time, so a window of files buys 7 to 14 % for 30 to 60 % more processor time. It is not merged ([ADR-0230 Amendment 1](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-1-2026-12-the-window-measured-and-held-back)). The executor's own work for each file is what holds the restore.

> **2026-12-05: the read ahead's next batch filled beside the restore** ([ADR-0231](adr/0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md)). Scratch probes, not committed, split a small file's 131 µs at format 10. The largest piece was the wait for the read ahead's next batch, 52–54 µs, and 26–27 µs at format 2: the restore filled a batch of up to 1 024 items and only then took the first. The next batch is now filled on the thread pool while the restore works through the one before, and the catalogue is asked under a lock of its own, so the restore's reads do not wait on its questions. Alternated three times with the build before:
>
> | 80 000 files of 8 000 bytes | Format 10 | Format 2 |
> |---|---|---|
> | Restore, before | 10.56, 10.48, 10.78 s | 8.20, 8.08, 9.35 s |
> | Restore, after | 7.00, 7.19, 7.08 s | 6.49, 6.45, 6.72 s |
> | Processor, before | 16.44, 16.37, 16.85 s | 9.04, 8.79, 10.13 s |
> | Processor, after | 17.31, 17.41, 17.23 s | 9.71, 9.70, 9.87 s |
>
> The reads are the same, 249 or 250 coalesced, and every data record's key is still opened ahead. Format 10 now restores in 1.08 times format 2's time.

> **2026-12-05, later: the window measured again** ([ADR-0230 Amendment 2](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-2-2026-12-the-window-measured-again-after-the-read-ahead-was-moved-beside-the-restore)). With the batch wait gone, a file's content is about half of its 96 µs at format 10. ADR-0230's window of small files in flight was rebuilt on that restore and alternated three times with a window of one:
>
> | 80 000 files of 8 000 bytes | Window of one | Window of four |
> |---|---|---|
> | Format 10, restore | 7.75, 7.21, 7.38 s | 7.90, 9.07, 7.52 s |
> | Format 10, processor | 18.51, 17.53, 17.90 s | 22.92, 26.80, 21.97 s |
> | Format 2, restore | 6.85, 7.45, 6.64 s | 7.57, 8.35, 7.62 s |
> | Format 2, processor | 10.35, 11.10, 9.82 s | 18.31, 20.54, 18.82 s |
>
> A file now makes 43.6 calls into the operating system under `strace`, half of them checking its path, and allocates about 110 KB, 64 KiB of it the spool's buffer. No single step is more than a fifth of its time.
>
> Two of those questions are now asked only where they matter: the fence asks a folder whether it is a link before reading its target, and the check for a name the target takes for one asks the disk only where the run landed a name the path folds onto. Under `strace`, 8 000 files at format 10: the calls that look up a path fell from 22.4 a file (`stat` 10.2, `readlink` 7.2, `lstat` 5.1) to 13.3 (`lstat` 10.2, `stat` 3.0), and all calls from 43.6 to 39.6, `File.GetAttributes` asking `geteuid` beside each `lstat`. On memory-backed storage the difference is below what a whole restore's time tells apart here; a path lookup costs more on a slower disk, a share or Windows.
>
> A restored file's metadata now settles in fewer calls ([ADR-0084 Amendment 1](adr/0084-a-restore-writes-back-the-times-it-can-set.md#amendment-1-2026-12-both-times-in-one-call-on-linux-and-macos), [ADR-0085 Amendment 2](adr/0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md#amendment-2-2026-12-owner-and-group-in-one-call-where-the-account-may-give-both)). Its two times go in one `utimensat` on Linux and macOS, where .NET's setters each read the entry and then wrote one time, and its owner and group in one `lchown` where the account may give both. Under `strace`, 8 000 files at format 10 with their 125 folders, restored as root:
>
> | Calls a file | Before | After |
> |---|---:|---:|
> | `lstat` | 10.22 | 8.19 |
> | `utimensat` | 2.03 | 1.02 |
> | `lchown` | 2.03 | 1.02 |
> | All | 39.59 | 35.53 |
>
> Three alternated runs of 80 000 files on memory-backed storage took 6.59, 6.93 and 7.25 s before and 6.78, 6.74 and 7.21 s after: below what a whole restore's time tells apart here.
>
> The spool's stream now holds no buffer, and each segment is written in the call ([ADR-0230 Amendment 3](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-3-2026-12-the-last-two-trims)). A small file assembled where it lands allocates 21 040 bytes for the median, against 86 760. Three alternated runs of 80 000 files took 16.88, 18.30 and 17.76 s of processor time before and 17.57, 18.14 and 16.85 s after, at 10 743–11 360 files a second before and 10 759–11 916 after. Written through the thread pool instead, the same restore took 20.5–22.8 s of processor time.

> **2026-12-11: the window measured at format 12** ([ADR-0230 Amendment 4](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-4-2026-12-the-window-measured-at-format-12-where-files-in-flight-overlap)). With format 12 the default and a blob's key agreement kept, the restore keeps about 1.6 of four cores busy. A scratch window, not committed, wrote small files' content on the thread pool and recorded them in plan order. Windows of one and four were alternated, and two and eight run beside them:
>
> | 80 000 files of 8 000 bytes | Restore | Processor |
> |---|---|---|
> | Format 12, window of one | 7.77, 6.69, 6.52, 6.45, 6.26, 6.56 s | 12.16, 10.87, 10.71, 10.42, 10.24, 10.66 s |
> | Format 12, window of two | 5.78, 5.63, 5.76 s | 14.58, 14.43, 13.96 s |
> | Format 12, window of four | 5.41, 5.70, 6.23, 5.23, 5.64, 4.90 s | 13.94, 14.46, 15.52, 14.09, 14.12, 12.90 s |
> | Format 12, window of eight | 5.01, 5.42, 5.42 s | 13.08, 13.85, 13.62 s |
> | Format 2, window of one | 6.52, 6.17, 6.58 s | 10.08, 9.18, 9.80 s |
> | Format 2, window of four | 6.22, 5.30, 5.61 s | 15.17, 14.24, 14.18 s |
>
> Files in flight now overlap: about 15 % off at format 12 and 12 % at format 2, for about a third more processor time, as much at a window of two as of eight. With the thread pool's spinning turned off, a window of four was slower than one: 7.30 and 7.13 s against 6.67 and 7.26 s.
>
> Reproduce the window of one: `TMPDIR=/dev/shm dotnet run -c Release --project tests/FallbackPlan.PerformanceTests -- restore-rate 80000 12`.

> **2026-12-11, later: small files restored several at a time, built** ([ADR-0230 Amendment 5](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-5-2026-12-the-window-built)). A restore now writes up to the processor count of small files' content at once, never more than eight, and records every item in plan order. Alternated after a warm-up run, against the same build asked for a window of one:
>
> | 80 000 files of 8 000 bytes | Restore | Processor |
> |---|---|---|
> | Format 12, window of one | 6.17, 5.91, 6.02, 5.92, 5.93 s | 10.18, 9.67, 9.61, 9.82, 9.64 s |
> | Format 12, window of four | 4.83, 4.73, 4.61, 4.64, 4.48 s | 12.84, 12.89, 12.59, 12.53, 11.98 s |
> | Format 2, window of one | 5.50, 5.44, 5.51 s | 8.34, 8.30, 8.42 s |
> | Format 2, window of four | 4.09, 4.28, 4.12 s | 11.22, 11.44, 11.35 s |
>
> That is 22 % off at format 12 and 25 % at format 2, for about 3 s, 30 %, more processor time. Measured before the build named each file's spool once, it took 6.64 to 6.09 s at format 12: the check against files in flight then hashed each name a second time and folded four copies of its paths on the executor's own task.
>
> Reproduce: `TMPDIR=/dev/shm dotnet run -c Release --project tests/FallbackPlan.PerformanceTests -- restore-rate 80000 12 4 parts window=1` for a window of one, and the same without `window=` for the executor's own.

> **2026-12-11: what the publish's projection takes** ([ADR-0236](adr/0236-a-publish-records-its-file-versions-beside-the-walk.md)). The same command's publish of 80 000 files at format 12, concurrency 4, spends 2.10 to 2.72 s projecting into the live catalogue once its walk is done, 18 to 23 % of the publish. Scratch probes, not committed, split it:
>
> | Part of the projection | Rows | Time |
> |---|---:|---:|
> | The locations of the run's index delta | 161 253 | 0.67–1.01 s |
> | Each new file version's row | 80 000 | 0.47–0.61 s |
> | Each new version's contents | 80 000 | 0.61–0.73 s |
> | The snapshot's folders | | 0.17–0.31 s |
>
> Writing 32 locations a statement was twice as slow, and key order moved nothing beyond the runs' spread. A scratch build that recorded each new version's row and contents through a second connection while the walk ran was alternated five times with the build before:
>
> | | Publish | Projection | Processor |
> |---|---|---|---|
> | Versions after the walk | 12.23, 11.92, 11.16, 11.65, 12.43 s | 2.29, 2.31, 2.10, 2.17, 2.72 s | 27.48, 26.15, 24.26, 25.54, 26.59 s |
> | Versions beside the walk | 12.13, 11.16, 10.50, 11.01, 10.61 s | 1.40, 0.96, 1.15, 1.08, 0.98 s | 30.25, 28.27, 25.93, 27.28, 26.07 s |
>
> The median publish fell from 11.92 to 11.01 s for a median of 1.1 s more processor time. ADR-0236 records how a build does that safely.
>
> Reproduce the projection's total: `TMPDIR=/dev/shm dotnet run -c Release --project tests/FallbackPlan.PerformanceTests -- restore-rate 80000 12 4 parts`, its "of which" line.
>
> **2026-12-11: versions recorded beside the walk, built** ([ADR-0236 Amendment 1](adr/0236-a-publish-records-its-file-versions-beside-the-walk.md#amendment-1-2026-12-11-the-writer-built-and-it-gathers-before-it-writes)). As first built, the writer committed whenever nothing more waited. Keeping up with the walk, it opened 28 557 transactions for 80 000 versions, and the walk took back most of what the projection gave up. Gathering until 1 024 versions wait or 50 ms pass, it opened 124. Alternated with the build before, the same command, medians:
>
> | | Publish | Projection | Walk | Processor |
> |---|---:|---:|---:|---:|
> | Format 12, before (5 runs) | 10.83 s | 2.21 s | 7.72 s | 23.19 s |
> | Format 12, beside the walk (5 runs) | 9.55 s | 1.06 s | 7.55 s | 22.92 s |
> | Format 2, before (10 runs) | 9.97 s | 2.15 s | 6.77 s | 20.99 s |
> | Format 2, beside the walk (10 runs) | 9.65 s | 1.07 s | 7.68 s | 22.53 s |
>
> At format 12 the publish is 12 % shorter for no more processor time. At format 2 it moved within its spread, 8.23 to 10.58 s against 9.34 to 11.75 s, the walk taking back most of the projection's saving; that is not attributed.
>
> **2026-12-13: a record opened into a buffer the reader rents** ([ADR-0224 Amendment 2](adr/0224-format-10-a-records-stored-length-is-padded.md#amendment-2-2026-12--a-reader-opens-a-record-into-a-buffer-it-rents-and-clears-it)). A padded or compressed record is opened into a rented buffer, cleared before it goes back, so its content is allocated once. The same command's restore at format 12, ten rounds alternated with the build before in both orders, medians:
>
> | | Allocated a file | Restore | Processor | Pauses |
> |---|---:|---:|---:|---:|
> | Before | 44.7 KiB | 6.51 s | 16.23 s | 0.68 s |
> | Rented | 36.5 KiB | 6.72 s | 17.00 s | 0.81 s |
>
> Round by round the restore moved by a median of −0.02 s (−0.91 to +1.19): the allocation is format 2's now, and the time is within noise.

> **2026-12-13, later: a file the walk reads keeps no buffer of the stream's own** ([ADR-0229 Amendment 3](adr/0229-small-files-are-archived-several-at-a-time.md#amendment-3-2026-12--a-file-the-walk-reads-keeps-no-buffer-of-the-streams-own)). The same command's publish, against the build before, alternated for ten rounds, medians:
>
> | | Allocated a file | Publish | Processor | Pauses |
> |---|---:|---:|---:|---:|
> | Before | 34.9 KiB | 10.22 s | 24.12 s | 0.24 s |
> | No stream buffer | 30.65 KiB | 9.80 s | 22.46 s | 0.20 s |
>
> The 4.25 KiB a file is the stream's buffer, made at the read past each small file's end. Round by round the publish moved by a median of −0.64 s (−1.02 to +0.29), faster in eight rounds of ten. The restore is unchanged at 36.5 KiB a file.

> **2026-12-14: an encode reuses the encoder its thread kept** ([ADR-0003 Amendment 1](adr/0003-canonical-metadata-encoding.md#amendment-1-2026-12--an-encode-reuses-the-encoder-its-thread-kept-from-the-last)). The same command's publish, against the build before, alternated for ten rounds, medians:
>
> | | Allocated a file | Publish | Processor | Pauses |
> |---|---:|---:|---:|---:|
> | Before | 30.6 KiB | 9.80 s | 22.43 s | 0.21 s |
> | Kept encoder | 25.2 KiB | 9.71 s | 22.64 s | 0.25 s |
>
> The publish allocates a sixth less; round by round its time moved by a median of +0.01 s (−2.30 to +0.58), within noise. The restore is unchanged at 36.5 KiB a file.

> **2026-12-14, later: a delta's locations are bound by position** ([ADR-0211 Amendment 2](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-2-2026-12--a-deltas-locations-are-bound-by-position)). The same command's publish, against the build before, alternated for ten rounds, medians:
>
> | | Projection | Publish | Allocated a file | Pauses |
> |---|---:|---:|---:|---:|
> | Before | 1.09 s | 10.05 s | 25.2 KiB | 0.23 s |
> | By position | 0.68 s | 9.68 s | 22.4 KiB | 0.12 s |
>
> The projection, which runs on one thread once the walk is done, was faster in every round, by 0.22 to 0.57 s. The publish moved by a median of −0.17 s a round (−1.11 to +0.67), within the walk's own spread. The restore is unchanged at 36.5 KiB a file.

> **2026-12-14, later again: the lookups for each record are bound by position** ([ADR-0211 Amendment 3](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position)). The same command, against the build before, alternated for ten rounds, medians:
>
> | | The restore's lookups | Restore | Restore processor | Publish | Allocated a file, restore / publish |
> |---|---:|---:|---:|---:|---:|
> | Before | 1.29 s | 5.78 s | 15.41 s | 9.54 s | 36.4 / 22.4 KiB |
> | By position | 0.91 s | 5.76 s | 15.05 s | 9.72 s | 35.2 / 21.3 KiB |
>
> The restore's 161 250 lookups, asked one at a time under the reader's lock, were faster in every round, by 0.27 to 0.60 s. The restore moved by a median of −0.14 s a round (−0.97 to +0.68), and the publish by +0.12 s (−0.47 to +0.72): neither moved by more than its own spread.

> **2026-12-14, last: what holds the walk at format 12** ([ADR-0229 Amendment 4](adr/0229-small-files-are-archived-several-at-a-time.md#amendment-4-2026-12--what-holds-the-small-file-walk-at-format-12)). The same command's walk waits 5.55 s of 7.71 for its oldest file, and no shared section is saturated: the data writer's lock is held for 39 % of it. A window of 8 leaves the walk at 7.35 s. A thread pool told to spin before it sleeps takes the walk from 7.36 to 6.45 s and the restore from 5.70 to 5.04 s, in one run each, at more than a quarter more processor. A file in flight runs as 4.8 of the pool's work items, three of them its reads. Reading synchronously cut that to 1.8, and over ten alternated rounds moved the walk by a median of −0.19 s a round (−0.68 to +0.34), within its spread. Handing files in flight to the pool eight at a time left the walk where it was, and slowed the restore from 6.0 to 6.55 s by interleaving the blobs' records.

---

## 9. A sync pass at scale M's object count (NFR-PERF-016)

*2026-12-14.* NFR-PERF-016 bounds what a replication pass costs by what
changed, and its [proof obligation](proof-obligations.md) asks for a
repository at scale M with a 0.01 % delta, counting listings, requests and
peak memory. `SyncPassBenchmark` lays that namespace out in two stores that
answer from memory, and runs over it each of the copier's two entry points
as the fan-out calls them. A destination with no retention rules is copied
to (`CopyAsync`). A destination with rules is converged (`ConvergeAsync`):
the same push, then a drop half that deletes what its keep-set leaves out.
Each runs three ways: an incremental pass with the delta to carry, an
incremental pass with nothing to carry, and a reconciling pass with nothing
to carry. The keep-set the convergence is given keeps everything, so it
drops nothing and lists as any keep-set does. A pass over a pair the last
one left level needs no measurement: the gate answers it from the ledger and
lists nothing (`Application.Tests/ReconciliationGateTests`).

The keys follow [specification 01 §2](../specifications/repository-format/01-object-layout.md#2-namespace).
Scale M is a million files over ten million versions and 5 TB. At the 64 MiB
a local destination seals a blob at, with nothing deduplicated or
compressed, that is 80 000 data blobs. A thousand runs, three years of daily
backups, each add two metadata blobs, a journal record, an index delta, a
snapshot record, a placement hint and an identity pack, and every twentieth
a checkpoint; twelve audit records and the descriptor sit beside them. That
is 87 063 objects, and a run after them adds 15 the destination lacks: nine
data blobs, a hundredth of a per cent of the archive's objects, a metadata
blob and the run's five records. At an object store's 128 MiB target the
data blobs halve, and so does every cost below that grows with them.

Three runs at that size, each listed key a string of its own as a provider's
listing decodes it, gave the same counts and these times:

| Pass | Copied | Entries listed, source / destination | Pages at 1 000 keys, source / destination | Time | Live set | Allocated |
|---|---:|---:|---:|---:|---:|---:|
| Copy, incremental, the delta to carry | 15 | 87 078 / 87 063 | 96 / 91 | 0.41–0.50 s | 15.5 MiB | 97.3 MiB, 586 B an entry |
| Copy, incremental, nothing to carry | 0 | 87 078 / 87 078 | 96 / 96 | 0.22–0.34 s | 15.5 MiB | 97.3 MiB, 586 B an entry |
| Copy, reconciling, nothing to carry | 0 | 174 156 / 87 078 | 184 / 96 | 0.32–0.37 s | 15.5 MiB | 151.8 MiB, 609 B an entry |
| Converge, incremental, the delta to carry | 15 | 174 156 / 174 141 | 192 / 187 | 0.51–0.62 s | 40.3 MiB | 197.2 MiB, 594 B an entry |
| Converge, incremental, nothing to carry | 0 | 174 156 / 174 156 | 192 / 192 | 0.46–0.50 s | 40.3 MiB | 197.7 MiB, 595 B an entry |
| Converge, reconciling, nothing to carry | 0 | 348 312 / 261 234 | 368 / 280 | 0.77–0.84 s | 40.3 MiB | 346.7 MiB, 596 B an entry |

The live set is the most of the readings taken halfway through each listing
of the source's data blobs, over what the two stores hold themselves. A
copy's reading falls while the destination's keys under `blobs/` are held. A
convergence's falls in its drop half, which holds the destination's keys
under `blobs/` with their lengths while it gathers the source's. Besides
their listings the two passes with the delta made 15 reads at the source and
15 puts at the destination, and neither store was asked for an object's
metadata; the others made no request but their listings. A copy lists the
nine named phases' prefixes a side. A convergence lists them twice, once for
its push and again, in reverse order, for its drop half. A reconciling pass
adds the whole namespace, once to each half, for its catch-all sweep.

At ten times the archive, 800 000 data blobs over 10 000 runs, 870 606
objects with 93 the destination lacks, every figure grew ten times. The
copies listed 879 and 874 pages with the delta, 879 a side with nothing to
carry, and 1 750 and 879 when reconciling, in 3.67, 3.16 and 4.21 s, with
151.7 MiB live. The convergences listed 1 758 and 1 753, 1 758 a side, and
3 500 and 2 629, in 7.11, 6.87 and 10.65 s, with 393.6 MiB live. Each
allocated 582 to 607 B an entry.

What the measurement says:

- **What a pass moves is the delta.** The reads and puts are the delta's
  15, and nothing is asked of an object the pass does not carry.
- **What a copy with work lists is the archive, once a side.** It lists
  every object at both stores whether it has 15 to carry or none: 96 pages a
  side at scale M, 879 at ten times. That meets NFR-PERF-016's acceptance as
  written, each object enumerated at most once a side, and it is not
  proportional to what changed. [ADR-0056](adr/0056-incremental-reconciliation.md)
  chose it: the alternatives that would list only the delta were turned down
  there, and the pass it set out to make free is the one with nothing to
  carry, which the gate skips ([Amendment 2](adr/0056-incremental-reconciliation.md#amendment-2-2026-12--what-a-pass-with-work-costs-at-scale-m)).
- **A convergence lists each side twice.** Its drop half reads both sides
  again, phase by phase, after the push: the source so that nothing is
  condemned on a listing an hours-long push has made stale
  ([ADR-0029 Amendment 2](adr/0029-pipeline-and-service-concurrency.md#amendment-2-2026-08-the-transfer-lanes-premise-and-the-set-gate)),
  and the destination to find what it now holds. That is 192 and 187 pages
  with the delta, and it holds both sides' blob keys at once, 40.3 MiB. It is
  what every pass with work costs a destination with retention rules, and it
  misses NFR-PERF-016's "once per side" by one listing of each.
- **A reconciling pass lists the source once more, for each half.** The
  catch-all sweep lists the whole namespace to find what no phase names, and
  sets aside every key a phase did name: 88 pages each time at scale M. A
  reconciling copy lists the source twice, 184 pages; a reconciling
  convergence lists it four times and the destination three, 368 and 280.
- **The live set is the largest phase, and the largest phase is nearly the
  archive.** The destination's keys under `blobs/` are 82 000 of its 87 063,
  about 200 bytes each held: 15.5 MiB in a copy at scale M and 151.7 MiB at
  ten times, and a convergence holds the source's beside them. Neither is a
  whole-namespace key set, which is what NFR-PERF-016 rules out, and a copy's
  is 94 % of one.

What it does not say:

- The stores answer from memory, so the times are the copier's own work and
  none of a provider's. On an object store each page is a request and a
  round trip, and a phase's pages are read one after another. With work, a
  copy makes 187 listing requests at scale M and a convergence 379; a
  reconciling copy makes 280 and a reconciling convergence 648. At 100 ms a
  page that is about 19, 38, 28 and 65 seconds.
- The delta is one run's. A destination several runs behind carries each
  run's objects and lists the same.
- Nothing here goes red. The benchmark measures and does not gate; what is
  held by test is the shape, each phase listed under its own prefix
  (`Replication.Tests/CopierListingCostTests`).

> **2026-12-14, after a pass reads both listings in step**
> ([ADR-0056 Amendment 3](adr/0056-incremental-reconciliation.md#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set)).
> A phase is now answered by reading the source's and the destination's
> listings side by side, and a convergence's drop half reads the source only
> to confirm a key it would drop. So the stores are written while one of
> their listings is open. The benchmark's stores now serve a listing a page at
> a time, each page read from where the last ended, as a provider serves one,
> and count the pages they serve. Run back to back on those stores, three runs
> of each build at scale M:
>
> | Pass | Live set, before → after | Source pages, before → after | Destination pages, before → after | Time, before → after |
> |---|---:|---:|---:|---:|
> | Copy, incremental, the delta to carry | 15.5 → 0.0 MiB | 96 → 96 | 91 → 90 | 0.40–0.57 → 0.35–0.46 s |
> | Copy, incremental, nothing to carry | 15.5 → 0.0 MiB | 96 → 96 | 96 → 95 | 0.24–0.33 → 0.19–0.27 s |
> | Copy, reconciling, nothing to carry | 15.5 → 0.0 MiB | 184 → 184 | 96 → 95 | 0.35–0.39 → 0.28 s |
> | Converge, incremental, the delta to carry | 40.3 → 0.0 MiB | 192 → 96 | 187 → 186 | 0.59–0.62 → 0.26–0.28 s |
> | Converge, incremental, nothing to carry | 40.3 → 0.0 MiB | 192 → 96 | 192 → 191 | 0.52–0.60 → 0.22–0.24 s |
> | Converge, reconciling, nothing to carry | 40.3 → 0.0 MiB | 368 → 184 | 280 → 279 | 0.85–0.87 → 0.37–0.44 s |
>
> The destination is listed one page less because a phase with nothing at
> the source no longer opens the destination's listing. Allocation fell from
> 595 to 546 B an entry listed. At ten times the archive the live set stayed
> at 0.0 MiB, an incremental copy took 2.37 s where it took 3.93, and an
> incremental convergence 3.04 s where it took 7.28, listing the source in 879
> pages where it took 1 758. A convergence still lists the destination twice,
> and a reconciling pass still lists the whole source for its catch-all sweep.
>
> **2026-12 — at local stores ([ADR-0012 Amendment 10](adr/0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time)).**
> The stores above page, as the network providers do, and a local store did
> not: it walked every folder under a prefix and sorted every key before it
> gave the first. `sync-pass-local` lays the same keys out as empty files in
> two local stores and runs the same passes between them. Each pass is timed
> and then run again to read its live set, because a reading forces a full
> collection, whose cost grows with what is live. Three runs of each build at
> scale M:
>
> | At local stores | Live set, before → after | Time, before → after |
> |---|---:|---:|
> | A listing of the data blobs | 16.3 → 3.0 MiB | first entry 0.98–1.00 → 0.25–0.35 s; last 1.00–1.01 → 1.13–1.37 s |
> | A listing of the whole namespace | 17.6 → 4.1 MiB | first entry 0.74–0.87 s → under 1 ms; last 0.75–0.87 → 0.85–0.97 s |
> | Copy, incremental, the delta to carry | 33.3 → 8.2 MiB | 2.86–3.15 → 2.00–2.10 s |
> | Copy, incremental, nothing to carry | 33.3 → 8.2 MiB | 2.71–2.85 → 1.70–1.83 s |
> | Copy, reconciling, nothing to carry | 33.3 → 8.2 MiB | 3.58–4.03 → 2.68–3.00 s |
> | Converge, incremental, the delta to carry | 33.3 → 8.2 MiB | 4.42–4.49 → 2.59–2.97 s |
> | Converge, incremental, nothing to carry | 33.3 → 8.2 MiB | 3.97–4.26 → 2.54–2.81 s |
> | Converge, reconciling, nothing to carry | 33.3 → 8.2 MiB | 5.73–5.95 → 4.44–4.78 s |
>
> One reading of the copy with the delta was 11.3 MiB. What a listing holds
> now is the folder its walk is in at each depth. The most is `blobs/data/`,
> one folder for each four-character shard a blob's key opens with, some
> 77 000 at scale M, at about 41 B a name. Allocation fell from 2 012–2 371 to
> 1 403–1 468 B an entry listed in a pass. A listing read alone ends later
> than it did, by a tenth to a third, because each shard folder is read through
> an enumeration of its own; a pass ends sooner all the same. The listings
> counted are the same as before, in number and in entries.
>
> **2026-12 — the catch-all sweep resumes past each named range ([ADR-0056 Amendment 4](adr/0056-incremental-reconciliation.md#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)).**
> A reconciling pass's catch-all sweep listed the whole namespace and set
> aside what a phase named. It now stops at the first key a named phase or a
> staging prefix holds and resumes after the prefix and `~`, so it reads one
> key of each range and what no range holds. The benchmark now names a resumed
> listing by where it resumed. Three runs of each build back to back at scale
> M, on both sets of stores:
>
> | A reconciling pass, nothing to carry | Source, before → after | Destination, before → after | Time, before → after |
> |---|---:|---:|---:|
> | Copy, stores that page | 184 → 105 pages | 95 → 95 pages | 0.32–0.36 → 0.17–0.22 s |
> | Convergence, stores that page | 184 → 105 pages | 279 → 200 pages | 0.45–0.49 → 0.26 s |
> | Copy, local stores | 174 156 in 10 → 87 086 in 18 listings | 87 078 in 8 → 87 078 in 8 | 2.71–2.90 → 1.91–2.17 s |
> | Convergence, local stores | 174 156 in 10 → 87 086 in 18 listings | 261 234 in 18 → 174 164 in 26 | 4.66–5.07 → 3.14–3.47 s |
>
> The sweep makes nine listing requests: the first, then one after each of
> the eight ranges this archive holds. It reads one entry from each range, 8
> in all, where it read 87 078 in 88 pages. A pass on stores that page
> allocated 90.8 MiB where it allocated 146.0 for a copy, and 133.6 where it
> allocated 236.6 for a convergence. The incremental passes and the live sets
> are unchanged, since an incremental pass leaves the catch-all out.
>
> **2026-12 — a convergence lists again only the phases where it found something to drop ([ADR-0056 Amendment 5](adr/0056-incremental-reconciliation.md#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop)).**
> A convergence's drop half listed every phase of the destination again after
> the push. The push half now asks the destination's listing about each key the
> policy drops, and the drop half lists only the phases in which the
> destination holds one. The keep-set here keeps everything, so the drop half
> lists nothing. Three runs of each build back to back at scale M, on both sets
> of stores:
>
> | A convergence | Destination, before → after | Time, before → after |
> |---|---:|---:|
> | Incremental, the delta to carry, stores that page | 186 → 90 pages | 0.30–0.33 → 0.18–0.21 s |
> | Incremental, nothing to carry, stores that page | 191 → 95 pages | 0.25–0.28 → 0.15–0.17 s |
> | Reconciling, nothing to carry, stores that page | 200 → 95 pages | 0.23–0.27 → 0.15–0.17 s |
> | Incremental, the delta to carry, local stores | 174 141 in 17 → 87 063 in 8 listings | 2.75–2.83 → 1.83–2.07 s |
> | Incremental, nothing to carry, local stores | 174 156 in 17 → 87 078 in 8 listings | 2.67–2.77 → 1.74–1.88 s |
> | Reconciling, nothing to carry, local stores | 174 164 in 26 → 87 078 in 8 listings | 2.79–3.03 → 1.91–2.12 s |
>
> Each convergence now lists the destination exactly as the matching copy
> does. Nothing changed at the source. A convergence allocated 90.7 MiB where
> it allocated 133.4 on stores that page, and 234 MiB where it allocated 350
> between local stores. The copies and the live sets are unchanged. A
> convergence that has something to drop lists again the phases that hold it;
> no row here measures one, and `Replication.Tests/CopierDropListingTests`
> holds which phases it lists.

---

## Q7 ledger — target revisions arising from these measurements

**Two targets are now contradicted, and neither is revised here** — which is
the honest answer rather than a dodge. A revision needs a replacement number,
and in both cases the replacement follows from a decision this round does not
make. What the round does is stop them being unmeasured, and record what
forced the question.

| Date | Target | Old | New | Evidence |
|------|--------|-----|-----|----------|
| 2026-09 | NFR-PERF-011 | ≤ 400 B/file version at scale M | **contradicted, not yet replaced** — measured 2 520 B, with a structural floor of ~1 175 B | §5. The floor is reached with no segment at all, so no corpus brings the schema inside 400 B. A replacement number is a schema or segmentation-target decision, not a measurement. |
| 2026-09 | NFR-PERF-012 | ≥ 500 blobs/s **and** scale M in ≤ 2 hours | **internally inconsistent, and in the wrong unit** — the two clauses differ by ~100×, and a rebuild's work is per record | §6. Scale M is ~24 000 blobs at the default blob size, so ≥ 500 blobs/s is under a minute. Settling the unit is what the row needs before a number can be set. |
| 2026-10 | NFR-PERF-011 | contradicted, with a structural floor of ~1 175 B | **still missed, by 2.4×, and no longer structural.** It measured 942 B, with the floor at 395 B, inside the budget ([ADR-0148](adr/0148-a-tree-entry-is-keyed-by-its-folder-and-name.md)) | §5. A version with no segments now fits, so what is over the budget is the ~110 B each segment reference costs in `object_locations`, five of them at scale M's shape. A replacement number is still a location-schema or segmentation-target decision. |
| 2026-10 | NFR-PERF-011 | still missed, by 2.4×, and no longer structural | **missed by more than the headline says, by a term the target does not state.** 2 005 B/version where a tenth of the files change per snapshot, and 12 590 where a hundredth do | §5. The headline names each version in one snapshot, but a set lists every file in every snapshot it keeps, at ~131 B a file. A replacement number needs a stated number of snapshots, and a decision on what a kept snapshot costs. |
| 2026-10 | NFR-PERF-011 | missed by more than the headline says | **missed by 2.3× at the headline and by 2.3× to 3.6× across the snapshot shapes.** 919 B/version, 930 where a tenth of the files change per snapshot, and 1 428 where a hundredth do ([ADR-0151](adr/0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md)) | §5. A folder's entries are kept once, under its tree, so what a snapshot costs is the folders it changed. A replacement number is still a location-schema or segmentation-target decision. |
| 2026-12 | NFR-PERF-012 | internally inconsistent, and in the wrong unit | **≥ 8 333 records/s sustained to scale M's catalogue, so scale M in ≤ 2 hours; met.** About 50 000 records/s at scale M's shape on the 160 000-file costs, scale M in about 0.33 hours | §6. The maintainer chose the record as the unit ([Q28](open-questions.md#q28--what-a-forensic-rebuilds-rate-is-stated-in), option (a)), and the blob rate is withdrawn. Measured in a container to 16 % of scale M's versions and scaled, not on the reference machine. |
| 2026-12 | NFR-PERF-011 | ≤ 400 B/file version at scale M, missed by 2.2× | **≤ 900 B/file version at scale M's own shape; met.** 873 B/version at 100 000 versions, scale M under ~9 GB and scale L under ~90 GB | §5. No change to what the catalogue keeps meets 400 B alone, each modelled; the maintainer chose to revise the target to what the schema costs ([Q26](open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference), option (a)). |
| 2026-12 | NFR-PERF-014 | ≤ 80 B per distinct segment object after checkpoint compaction, and a reader fetching only one file's shards | **≤ 80 B for each entry the index was given; met.** 69.8 B an entry, published, carried and retired, and the same per entry once every object is relocated. The shard clause is withdrawn | `Repository.Tests/IndexStoredSizeTests`. Nothing removes an entry, so per object the index grows with every relocation and collection; the maintainer chose to record that growth rather than bound it ([Q27](open-questions.md#q27--what-the-index-keeps-of-an-object-it-no-longer-locates), option (a)). |
