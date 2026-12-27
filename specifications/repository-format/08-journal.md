# 08 — Journal

**Normative.** Derived from [`04-concurrency-and-publication.md` §4](../../docs/architecture/04-concurrency-and-publication.md#4-write-intent) and [ADR-0009](../../docs/adr/0009-garbage-collection-safety.md).

---

## 1 Purpose

The journal at `/journal/<writer-id>/<sequence>` carries per-writer records that make in-flight work visible to other participants.

Its central job is closing a window that the publication order necessarily creates. A writer uploads blobs, then publishes index deltas, then publishes a snapshot. Between the first upload and the delta publication — potentially hours on an initial backup — those blobs are durable in the store and referenced by nothing. To a garbage collector walking reachability, they are indistinguishable from garbage.

**A write-intent record is the durable statement that they are in flight.**

## 2 Record framing

Journal records are metadata records ([04](04-record.md)) stored as standalone objects rather than inside blobs, because they must be readable before any blob exists.

| Key | Type | Value |
|-----|------|-------|
| 1 | u16 | `record_kind` — 1 write-intent, 2 intent-extension, 3 intent-retirement, 4 audit |
| 2 | bytes[16] | `writer_id` |
| 3 | u64 | `sequence` |
| 4 | u64 | `issued_at` |
| 5 | map | `payload` — per kind, §3–§6 |
| 6 | bytes[64] | `signature` — Ed25519 over the canonical encoding of keys 1–5; semantics as [06 §6.1](06-manifests.md#61-signature). The record carries no generation field, so a reader verifies against the signing key of each generation from the repository's current generation downward and accepts the first that verifies — generations are few and monotonic |

`sequence` shares the writer's single monotonic gapless sequence space with index deltas ([07 §4](07-index.md#4-sequence-gaps-and-void-deltas)). One sequence per writer, not one per record type — a gap is then detectable regardless of which kind of record is missing.

> **Erratum (phase 0).** Two resolutions pending normative edits, per [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md): (1) a standalone object has no blob envelope, so "metadata records" is under-specified — the `FBPKSREC` framing (Decision 1) supplies the encryption context, with object type `0x0A`; (2) the shared sequence space also feeds **blob counters** ([02 §4](02-identifiers.md#4-blob-identifier)), which publish no sequence-addressed object, so gap accounting needs a definition — Decision 7 gives it: a sequence number is accounted for by a delta, a journal record, a void delta, or a blob whose structured identifier embeds that counter named by an intent; nothing else.

> **Erratum, amended (2026-10).** [ADR-0092](../../docs/adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md) adds a fifth to (2): a number an intent or one of its extensions named, once that intent's retirement with outcome 1, completed, is durable — whether or not a blob embeds it. A writer that names blob numbers before it uses them (§4) then owes no void delta for one it never used, once its intent is retired as completed.

> **Erratum, amended again (2026-10).** (2)'s blob case no longer needs the blob: a number any intent or extension names is accounted for whether or not a blob embeds it, which subsumes the fifth ([ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 7, amended again). A collector may remove a blob an intent named, and its number stays accounted for. A reader counts only records that open and verify; an object under a journal key that does not verify accounts for nothing.

**Advisory hint objects are outside this space.** A placement hint ([06 §10](06-manifests.md#10-placement-hint)), a source-identity hint ([06 §11](06-manifests.md#11-source-identity)) or a source-identity pack ([06 §11.5](06-manifests.md#115-the-pack)) carries the sequence number of the write intent it was published under, and allocates none of its own. Drawing a number per hint would make a gapless space account for objects whose absence is never damage — and, where hints are per file version, would cost a durable allocation and a void-delta obligation for every changed file. Nothing is weakened by it: a hint sits under `/hints/`, no gap scan enumerates it, and record-key uniqueness rests on the per-object CSPRNG salt rather than on the counter ([03 §5](03-keys.md#5-per-blob-keys)).

> **Erratum (phase 0).** "The repository's current generation" (§7 condition 1) is never defined in this specification. [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 5 defines it: the highest generation directory observed under `/index/…` — a lower bound that can only delay expiry, never hasten it. (The key bundle's two recorded generations, which the definition also took into account, went with format 1; a repository opens at generation zero and only the index moves it.)

> **Implementation note (2026-12).** Which generation key 6 is tried at first is the reader's. This implementation tries first the generation the record's standalone framing was sealed at ([ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) Decision 1), when that is at or below the current generation, since its writer signs at the generation it seals at. It then descends from the current generation, skipping that one. Each generation's key verifies only its own signatures, so it accepts exactly the records the descent accepts ([ADR-0246](../../docs/adr/0246-a-journal-read-verifies-each-record-at-the-generation-it-was-sealed-at-first.md)).

## 3 Write intent

`record_kind = 1`.

| Key | Type | Value |
|-----|------|-------|
| 1 | bytes[16] | `backup_set_id` |
| 2 | array | `intended_blob_ids` — array of bytes[16] |
| 3 | u64 | `declared_max_duration_ms` |
| 4 | u64 | `expiry_generation` |
| 5 | u16 | `purpose` — 1 backup, 2 compaction, 3 healing, 4 import |

### 3.1 The ordering obligation

**A writer MUST NOT upload a blob before an unretired intent naming that blob is durable in the store.**

This is the whole mechanism. Everything else about intents is bookkeeping.

Naming blobs in advance is possible only because blob identifiers are writer-allocated rather than content-derived ([02 §4](02-identifiers.md#4-blob-identifier)). A content-derived identifier cannot be known before the content exists, and this mechanism would be unimplementable.

### 3.2 Collectors are writers

`purpose = 2` exists because the garbage collector creates blobs during compaction, and **any component that creates a blob publishes an intent first, with no exception for maintenance**.

Without this, a replacement blob is unreferenced between its creation and the publication of its index entries — exactly the window intents protect writers from. A second concurrent collector, permitted because no routine operation requires a global exclusive lock, would not mark it and could delete it. The first collector then publishes index entries pointing into a deleted blob and tombstones the originals, destroying both copies of every record in the batch. → [PT-3](../../docs/review/2026-08-fix-pressure-test.md#pt-3--compaction-output-blobs-are-unprotected-between-creation-and-index-publication)

## 4 Intent extension

`record_kind = 2`. A job's blob set is rarely known up front.

| Key | Type | Value |
|-----|------|-------|
| 1 | u64 | `extends_sequence` — the original intent's sequence |
| 2 | array | `additional_blob_ids` |
| 3 | u64 | `declared_max_duration_ms` — revised, MAY extend the original |

The ordering obligation of §3.1 applies to each extension independently: the extension naming a blob must be durable before that blob is uploaded.

> **Implementation note ([ADR-0092](../../docs/adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md)).** This writer names blob numbers before it uses them, a batch at a time: the write intent names the first 8, and when they run out one extension names the next batch, twice the last up to 64, durable before the first blob numbered from it is uploaded. A compaction pass seals its output before uploading any of it and names it all in one extension. The obligation above holds blob by blob throughout; what changes is how many blobs one record names.

## 5 Intent retirement

`record_kind = 3`.

| Key | Type | Value |
|-----|------|-------|
| 1 | u64 | `retires_sequence` |
| 2 | u16 | `outcome` — 1 completed, 2 abandoned, 3 force-expired |

A writer retires its intent once the work it covered is reachable — for a backup, after the snapshot manifest is published; for compaction, after the index entries are durable.

Retirement is an **event**, not the absence of a heartbeat. That distinction is why intents work where leases do not.

## 6 Audit record

`record_kind = 4`. Written for destructive operations: retention reduction, bulk snapshot deletion, garbage collection passes, force-expiry.

| Key | Type | Value |
|-----|------|-------|
| 1 | u16 | `action` |
| 2 | text | `actor` |
| 3 | map | `parameters` |
| 4 | u64 | `objects_affected` |

Audit records make destructive actions attributable. They do not make them preventable.

> **Erratum (phase 0).** Key 1's values and key 3's shape are not assigned here. Pending a normative edit, [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 6 pins them: `action` = 1 retention-reduction, 2 bulk-snapshot-deletion, 3 gc-pass, 4 force-expiry; `parameters` is a uint-keyed map, per-action, empty in phase 0.
>
> **Amended 2026-10 ([ADR-0080](../../docs/adr/0080-a-person-deletes-a-snapshot.md)).** Action 2's parameter 1 is an array of `bytes[16]`, the snapshot ids ([06 §6](06-manifests.md#6-snapshot-manifest) key 1) the deletion was asked for, and `objects_affected` is their count. `actor` is the account signed in when the request was made, or `cli` where none was. No other action carries a parameter, and a writer MUST NOT give one parameter 1. A reader MUST skip a parameter it has no meaning for, as it did when every parameter map was empty, so a record carrying parameter 1 reads correctly in a build that predates it.

## 7 Expiry

An intent expires only when **both** conditions hold:

1. the repository's current generation exceeds `expiry_generation`; **and**
2. `declared_max_duration_ms` has elapsed since `issued_at`, plus a configured skew margin.

Either alone is wrong.

**Generation alone** couples one writer's liveness to other writers' activity. Generations advance when *others* publish, so a laptop running a three-week initial backup over a domestic uplink can be expired in two days by three siblings backing up hourly — and have its blobs collected mid-job.

**Wall-clock alone** reintroduces the clock dependency the design exists to remove.

The duration is declared by the writer rather than fixed globally, because a 4 TB first backup and a 20 MB incremental have no single safe constant between them. → [PT-5](../../docs/review/2026-08-fix-pressure-test.md#pt-5--intent-expiry-mixes-generation-and-wall-clock-and-couples-slow-writers-to-busy-repositories)

### 7.1 Force expiry

An operator MAY force-expire an intent whose writer is genuinely gone. This MUST write an audit record and MUST NOT be automatic — a heuristic that decides a writer is dead is a heuristic that will eventually decide a slow writer is dead.

## 8 Collector obligations

A collector MUST:

- enumerate `/journal/` before marking, and treat **every blob covered by an unretired, unexpired intent as reachable** — no exceptions, no heuristics;
- publish its own intent before creating compaction output (§3.2);
- read `/journal/` before the snapshot set it revalidates against, and tombstone and delete no blob while a publication is in flight ([11 §3.2](11-lifecycle-objects.md#32-what-a-collector-must-do-before-deleting));
- treat an intent it cannot parse as **live**, not as absent.

The last rule matters. An unparseable intent means the collector is older than the writer, or the record is damaged. Both call for the conservative reading: failing to collect wastes space, and collecting wrongly loses data.

> **2026-12.** No collector deletes a journal record. A retired one still accounts for its own number and for the blob numbers it named (§2), so the index loader would report a gap where it was, and each writer's newest key is a witness of how far that writer had got. What could let a retired record go is an open question ([Q36](../../docs/open-questions.md#q36--what-lets-a-retired-journal-record-go)).

## 9 Leases

`/leases/<scope>/<lease-id>` holds advisory coordination records so two collectors do not duplicate work.

**No correctness property may depend on a lease.** Losing one costs efficiency and nothing else.

Leases are not load-bearing because four things independently break them: clock skew with no trusted time source; eventual consistency, which may simply not show a collector a lease written seconds ago; suspension, where a closed laptop lid loses a lease while its blobs remain legitimate; and the absence of any binding between a lease and the blobs it supposedly protects.

An intent has none of those properties — it is durable, self-describing, names its blobs explicitly, and its retirement is an event. → [`04-concurrency-and-publication.md` §4.3](../../docs/architecture/04-concurrency-and-publication.md#43-why-leases-are-not-enough)

The lease **object format** is [11 §2](11-lifecycle-objects.md#2-lease), alongside the two other namespaces the collector owns.

## 10 Publication order

For reference, the full order a snapshot becomes visible in ([`04-concurrency-and-publication.md` §5](../../docs/architecture/04-concurrency-and-publication.md#5-publication-order)):

| Step | Action |
|------|--------|
| 1 | Publish write intent naming the blobs about to be created |
| 2 | Scan source; construct file-version and tree objects |
| 3 | Segment, hash, compare, compress, encrypt, assemble blobs |
| 4 | Seal and upload blobs |
| 5 | Verify acknowledgements |
| 6 | Publish index deltas referencing the now-durable blobs |
| 7 | Publish the signed snapshot manifest referencing an already-published root tree |
| 8 | Retire the write intent; publish the audit record |
| 9 | Mark the local job complete |

The invariant underneath: **every object a published object references is already durable.** Steps 4 → 6 → 7 are the ordering that guarantees it.

---

**Previous:** [07 — Index](07-index.md) · **Next:** [09 — Segmentation](09-segmentation.md)
