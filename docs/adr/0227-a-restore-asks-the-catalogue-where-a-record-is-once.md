# ADR-0227 — A restore asks the catalogue where a record is once

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-009 (a restore reads its records from where the catalogue says they are; amended: it asks that once a record), NFR-PERF-004 (the lookup a catalogue answers), NFR-PERF-001 (what a reader holds is bounded by a stated number)
**Related:** [ADR-0068](0068-the-catalogue-directed-restore-read.md) (the catalogue-directed restore read), [ADR-0211](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md) (a catalogue holds the commands it runs again), [ADR-0017](0017-index-entry-supersession.md) and [specification 07 §3](../../specifications/repository-format/07-index.md#3-precedence) (which location wins), [ADR-0172](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md) (a location that has gone stale), [phase-0 benchmarks §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)

**Built:**
- The catalogue: `Repository.Catalogue/Catalogue` resolves a location with one query held for its life, ranking the winner among all of an object's locations and the winner among those whose blob is not deleted from the same rows.
- The reader: `Repository/RememberedLocations` holds up to a stated number of answers, the oldest let go first, and `Repository/RepositoryReader` asks its location source through it, so a read after the read ahead that asked is answered from what it was told.
- The tests: `Repository.Tests/CataloguePreparedCommandTests` (resolving 200 locations, in a batch and out of one, prepares nothing the first lookup did not, and an unknown object still answers null), `Repository.Tests/RestoreBreadthTests` (a restore of 24 small files asks where each of its objects is once) and `Repository.Tests/RememberedLocationsTests` (recall without asking, the bound and its order, one place for a record remembered twice, forgetting, a capacity below one refused). `Repository.Tests/CatalogueTests` still holds rule 3: a winner on a deleted blob gives way to the live one and is recorded.

---

## Context

A restore reads each record from where the catalogue says it is, rather than opening each blob through its footer ([ADR-0068](0068-the-catalogue-directed-restore-read.md)). That keeps a restore from a store across a network within NFR-PERF-009's read budget.

`restore-rate` measured what it costs ([phase-0 §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)). Restoring 80 000 files of 8 000 bytes asked the catalogue where a record is 402 500 times, five times a file. The answers took 24.4 to 25.5 s of a 40 to 47 s restore, at either format. Two things made it:

- **Each lookup was two queries, built anew.** `ResolveLocation` ran the winner query once over every location, to see whether the winner sits on a deleted blob (07 §3 rule 3), and again over the live ones. Each run built its own command, so SQLite compiled the statement every time.
- **The restore asked again what it had just been told.** The executor's read ahead asks where a file's manifest is, and then reads it, which asks again. It asks where the file's segments are; the file's own prefetch asks again; the read asks a third time.

## Decision

### 1. One query, held

The catalogue resolves a location with one query that returns every location of the object and whether its blob is deleted. It ranks two winners from those rows in one pass: the winner among all of them and the winner among the live ones. Rule 3 is decided exactly as before: where the two differ, the live one is the answer and the anomaly is recorded.

The query is held for the catalogue's life and run again with each object, as the commands a catalogue runs for each version are ([ADR-0211](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md)). It joins the catalogue's batch when one is open.

> **2026-12-14, amended by [ADR-0211 Amendment 3](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position).** The query is still prepared once and held for the catalogue's life, but as a statement bound by position rather than a command. It reads each row where SQLite holds it, ranks the two winners on those bytes, and copies only the winners' ids. It runs in the transaction the connection has open, and is reset after every lookup.

### 2. A reader remembers what its source answered

A reader keeps the locations its source answered, up to 8 192 of them, the oldest let go first. A read ahead's answers are there for the reads that follow it, so each record costs its catalogue one query.

8 192 is a read ahead's worth with room to spare. The executor reads ahead over up to 1 024 files and up to half its 64 MiB budget in segments, which over records of 8 KiB is about 4 096 segments and their 1 024 manifests. At a couple of hundred bytes an entry it holds about two megabytes. A restore that outruns it asks again what it let go, which is what it did before.

### 3. What is remembered is a hint, as the catalogue's answer was

The reader only ever remembers an answer. A record the source did not know is asked again, never taken as known to be nowhere.

A remembered location is what a location always was to a reader: never authoritative. One that has gone stale, because a compaction moved the record or its blob has gone, fails its fast read, and the footer or the record's other copies answer. That is exactly what a stale answer straight from the catalogue did ([ADR-0172](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md)). A new location source starts with nothing remembered.

## Consequences

**Positive**
- `restore-rate`'s 80 000 files restore in 21.03 and 21.10 s at format 10, against 44.47 and 43.91 s before, and in 12.68 and 12.62 s at format 2, against 38.59 and 38.00 s, run alternately on memory-backed storage. The catalogue was asked 161 250 times, in 1.02 to 1.15 s: once for each file's manifest, once for its segment, and once for each folder. Before, it was asked 402 500 times, in 24.0 to 25.3 s. A lookup now costs about 7 µs where it cost 61, because a held statement is not compiled again.
- Format 10 now restores in 1.67 times format 2's time. Its 8.4 s of difference is the record-key opens on the restore's serial path, which were hidden behind the lookups before.
- Nothing changes for a reader without a location source, nor for what any read decides.

**Negative**
- A reader holds up to 8 192 locations, about two megabytes, for as long as it reads.

## Alternatives considered

- **Resolve a read ahead's records in one query.** One statement for a thousand objects would cost less again. But the read ahead and the read are separate steps of the reader, and the second would still ask. This record removes the repeats; batching what is left is open to a later one.
- **Pass the location from the read ahead to the read.** The reader's interface takes an object, not a location, and its callers would all change to carry one. The memory does the same job behind the interface.
- **Remember without a bound.** A restore of scale M names millions of records. NFR-PERF-001 states what a reader holds by a number, and this keeps it one.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A catalogue resolves a location with one held query ranking both winners from the same rows, and a reader remembers up to 8 192 of its source's answers, so a restore asks where each record is once. `Repository.Catalogue/Catalogue`; `Repository/RememberedLocations`; `Repository/RepositoryReader` |
| 2026-12-14 | Amended | [ADR-0211 Amendment 3](0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position): the query is a statement bound by position, still prepared once, reading its rows where SQLite holds them and copying only the winners' ids; the restore's 161 250 lookups of 80 000 small files from a median of 1.29 to 0.91 s. A blockquote at §1. `Repository.Catalogue/PositionalStatement`; `Repository.Tests/LookupBindingTests` |
