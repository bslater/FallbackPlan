# ADR-0213 — A forensic rebuild gives its connections a page cache

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-012 (a rebuild read again pages it had just written, at random places in tables that outgrow SQLite's default cache); NFR-PERF-001 (what the cache may hold is a configured bound, and only while the rebuild runs)
**Related:** [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) and [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (the scan's file beside the catalogue), [ADR-0211](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md) and [ADR-0212](0212-a-deltas-locations-name-their-blob-and-writer-once.md) (what a rebuild runs for each record), [phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder` gives the catalogue's connection and the scan's a page cache of `PageCacheBytes` while it runs, 32 MiB each unless told otherwise.
- The catalogue: `Repository.Catalogue/Catalogue` caches what it is asked to until the request is disposed, then caches what it did before; `Repository.Catalogue/SqlitePageCache` reads and sets a connection's cache.
- The tests: `Repository.Tests/ForensicPageCacheTests` — a rebuild given 8 MiB has the catalogue caching 8 MiB as its walk begins, and its scan 8 MiB, and the catalogue caching what it did before once it ends; a scan caches what it is given, begun or resumed; a rebuilder caches 32 MiB a connection unless told otherwise and refuses less than nothing

---

## Context

A forensic rebuild records each record it finds, and each version it walks, by keys that are content hashes. So it inserts at random places:
- in the catalogue's locations, versions and contents;
- in the scan's tables of what it found and what it needs.

These tables outgrow SQLite's default page cache, about two mebibytes a connection, within the first footers. After that, nearly every insert reads a page the cache has let go of.

With the catalogue's connection and the scan's each given a 64 MiB cache, `rebuild-rate 20000 10 changing` ran 17 % faster: 25.22 and 23.74 s became 20.93 and 19.46. With 32 MiB each, it took 20.95 and 19.38 s, the same.

## Decision

A forensic rebuild gives each of its two connections a page cache of `ForensicRebuilder.PageCacheBytes`, 32 MiB unless told otherwise.

- **The catalogue** caches that much for the rebuild alone. It gives back what it cached before when the rebuild ends, whether it finishes or is cut short. A capture, a restore or the service's own reads use the catalogue on the same terms as before.
- **The scan's file** caches that much for as long as the scan is open. Its connection is the rebuild's own.
- **Nothing** (zero) leaves each connection's own cache. Less than nothing is refused.

## Consequences

- `rebuild-rate 20000 10 changing`, two runs of each build, alternately:
  - the pass took 21.08 and 21.23 s, where it took 24.87 and 25.89;
  - the walk cost 75 and 76 µs a version, where it cost 86 and 92;
  - 19 129 and 18 991 records/s, where it was 16 210 and 15 569.

- At 80 000 files the pass took 142.82 s, where it took 152.73: 6 %, where at 20 000 files it was 17 %. The tables outgrow 32 MiB further there, and a larger cache would buy more at the price of more memory. [Phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012) has each phase's figures.

  > **2026-12, measured at 160 000 files.** At the default the pass took 337.49 s, and every cost had risen by a quarter to a third from 80 000 files. Given 128 MiB a connection it took 294.51 s, and the costs took back more than half of that rise: a version 132 µs where 149, a metadata record 16 where 20, a data record 36 where 42. The default stays; what a larger one buys, and costs, is [Q28](../open-questions.md#q28--what-a-forensic-rebuilds-rate-is-stated-in)'s to weigh.
- A rebuild may hold up to 64 MiB more than it did, by default, while it runs. That memory is a setting, not something that grows with the repository.

## Alternatives considered

- **Give the catalogue a larger cache always.** The cache would be held whenever the catalogue is open, a capture's included, and a capture's memory is gated (`PerformanceTests/MemoryBoundProof`).
- **Map the files into memory.** That bounds nothing the process can configure, and the files grow with the repository.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. A forensic rebuild gives its catalogue's connection and its scan's a page cache of a configured size, 32 MiB each by default, and the catalogue caches what it did before once the rebuild ends. Set in `Repository.Catalogue/Forensic/ForensicRebuilder`, `Repository.Catalogue/Catalogue` and `Repository.Catalogue/SqlitePageCache`, held by `Repository.Tests/ForensicPageCacheTests`. |
