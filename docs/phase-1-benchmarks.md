# Phase-1 benchmarks — path lookup (NFR-PERF-004)

Reduced-scale measurement of the catalogue v2 lookup paths, run with
`dotnet run --project tests/FallbackPlan.PerformanceTests -c Release -- pathlookup`.
The same caveat discipline as [phase 0](phase-0-benchmarks.md): these are
single-machine numbers at reduced scale, honestly labelled — evidence of
shape, not a guarantee of production latency.

## Setup

100 000 tree entries and file versions in one snapshot — 1/10 of
NFR-PERF-004's stated scale — in a realistic shape (50 files per
directory, 40 subdirectories per parent), seeded through the same
`RecordTreeEntry`/`RecordFileVersion` path live publication uses.
Measured on the CI-class Linux container this repository builds on.

## Results (2026-08, schema v3)

| Operation | Latency | What it is |
|-----------|---------|------------|
| `LookupPath` | ~29 µs/op | One path resolved with its file-version columns — the query the NFR-PERF-003 incremental short-circuit issues per file |
| `ListDirectory` | ~0.28 ms/op (50 entries) | One directory's immediate children — the `ls` query |

At these latencies a 100 000-file incremental backup spends ~3 s on
prior-snapshot lookups; NFR-PERF-004's interactive-browse bound is met
with two orders of magnitude of headroom at this scale.

## What the measurement caught

The first run showed `ListDirectory` at **15 ms/op** — a full scan of
every path in the snapshot per listing. SQLite's planner preferred the
`(snapshot_id, path)` primary key (whose order satisfies the query's
`ORDER BY` for free) over the parent index, because using the parent
index required a per-row table fetch for the selected columns. Schema v3
makes `ix_tree_entries_parent` a covering index
(`snapshot_id, parent, path, entry_kind, object_id`); the planner now
searches it directly — a 54× improvement, and the reason this wave
measures instead of assuming. The schema version bump forces existing
caches to rebuild; a cache is never migrated.

> **2026-10, schema v16 ([ADR-0148](adr/0148-a-tree-entry-is-keyed-by-its-folder-and-name.md)).** `ix_tree_entries_parent`
> is gone. A tree entry is keyed by its snapshot, folder and name, so a
> folder's listing reads the key itself in name order, and a path is
> looked up by its folder and name. These are three runs each, before
> and after, at the same 100 000 files:
>
> - `LookupPath`: 35–41 µs/op before, and 37–47 after.
> - `ListDirectory`: 345–417 µs/op before, and 309–426 after.
> - `EnumerateLeaves`, a snapshot's leaves in path order and now measured
>   too: 683–732 ms before, and 670–773 after. It now sorts what the key
>   no longer orders.
>
> None of them changes beyond what this machine varies by between runs.

> **2026-10, schema v17 ([ADR-0151](adr/0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md)).** A folder's entries are
> kept under its tree, so a path is followed from the snapshot's root a
> name at a time, and the folder the last lookup resolved is remembered for
> the next. At the same 100 000 files, against schema 16 on the same
> machine:
>
> - `LookupPath`, a folder's files asked in turn: 37 µs/op, against 45.
> - `LookupPath`, each in a folder the last lookup did not ask, now
>   measured too: 116 µs/op.
> - `ListDirectory`: 353 µs/op, against 303.
> - `EnumerateLeaves`: 525 ms, against 533.
>
> The seeding records each folder's entries under its tree, through
> `RecordFolder`.

> **2026-11, at scale M**
> ([phase-0 §4](phase-0-benchmarks.md#4-catalogue-lookups-cataloguebenchmarks--nfr-perf-004---010-at-1500-scale)).
> `LookupPath` is now measured where NFR-PERF-004 states it, as a p99 in a
> catalogue of a million files over ten snapshots, ten million versions,
> each probe in a folder the last did not ask: 146 µs with the file in the
> operating system's cache, and 357 µs with its pages evicted first,
> against 10 ms.

Segmentation-profile dedup numbers live in
[segmentation-benchmark.md](segmentation-benchmark.md); phase-0 engine
numbers in [phase-0-benchmarks.md](phase-0-benchmarks.md).
