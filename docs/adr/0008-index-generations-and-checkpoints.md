# ADR-0008 — Index generations, deltas, and checkpoints

**Status:** Accepted (amended 2026-08 after [pressure test](../review/2026-08-fix-pressure-test.md); amended 2026-10, 2026-11 and 2026-12) · Partly built — see [implementation status](../implementation-status.md#0008-0017--the-deltas-are-built-format-5-checkpoints-them-and-two-writers-are-ranked-by-id)
**Date:** 2026-08
**Requirements:** FR-MAN-008, FR-MAN-013, NFR-SEC-005, NFR-PERF-005
**Review finding:** [C6](../review/2026-08-architecture-review.md#c6--checkpoint-compaction-requires-a-complete-listing-the-design-forbids-relying-on)

---

## Context

The index maps object identifiers to physical locations. It must grow incrementally, support many concurrent writers, and be reconstructable — and §7.9 required it to have "no correctness dependency on object-listing freshness or eventual-consistency timing".

Checkpoint compaction contradicted that. Compacting "prior deltas" means knowing what they are, and the only discovery mechanism offered was listing `/index/delta/`. On an eventually consistent store, a listing can omit a delta written moments ago; the compactor then produces a checkpoint that silently drops it, and every reader that trusts the checkpoint and retires the superseded deltas loses the index entries for a set of blobs. Those blobs are intact and readable — the repository just no longer knows what is in them, and the next collection sees them as unreachable.

The design was also silent on two writers publishing a checkpoint at the same generation: no election rule, no tie-break, no guidance for a reader that finds both.

## Decision

### Deltas form per-writer chains

```text
index_delta {
  writer_id
  sequence               // strictly increasing per writer, no gaps
  predecessor_delta_id
  generation, shard
  covered_blob_ids
  entries[]              // object_identifier → (blob, offset, stored_length, profiles)
}
```

A reader holding any delta from a writer can walk backwards, and can **detect** a missing sequence number rather than assuming it has seen everything. Absence becomes observable.

### Gaps are closed explicitly

Detection alone is not enough, and the original ADR stopped there. A writer that prepares delta *N*, crashes, and resumes at *N+1* leaves a gap that will never be filled: readers that block on it lose that writer's contributions forever, and readers that ignore it throw away the truncation defence the chain was built for ([PT-6](../review/2026-08-fix-pressure-test.md#pt-6--a-crashed-writer-can-permanently-block-readers-through-a-sequence-gap)).

A writer that discovers it has skipped a sequence publishes a signed **void delta** at that number, declaring it intentionally empty. Readers treat a gap as unresolved until either the delta or its void record appears, and after a bounded number of generations with neither, surface it as a damage finding rather than blocking indefinitely. **Silence is never interpreted as "empty".**

> **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).** Void deltas and
> detection are built. The patience is counted in generations, which never
> advance, so a gap a service rebuild finds stays unresolved and is never
> reported as damage. No load the product runs accounts for the journal and
> blob numbers in the same sequence space, so those count as gaps too.

> **Amended 2026-10 ([ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md) §Decision 7, amended).**
> The product's two rebuilds now pass that accounting, so a number spent on
> a journal record, or on a blob an intent named, is not a gap. The patience
> still never runs out.

> **Amended 2026-10 ([ADR-0096](0096-format-4-an-index-generation-per-delta.md) §4).**
> From format 4 it does. Every delta carries an index generation, and a gap
> ages per gap: the highest any loaded delta carries, less that of the first
> delta its writer published above the gap. A production reader judges it at
> 8 (`Repository.Index/IndexLoader`'s `GapPatienceGenerations`). A gap in
> format-3 history, whose next delta carries none, is not aged by them.

### Checkpoints enumerate what they subsume

```text
index_checkpoint {
  generation
  subsumed_delta_ids[]          // exactly which deltas
  writer_watermarks[]           // per writer: highest sequence covered
  shard_set[], shard_hashes[]
  predecessor_checkpoint_id
}
```

A reader applies any delta whose sequence exceeds the checkpoint's watermark for that writer, whether or not a listing revealed it.

> **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).** Nothing in the
> product publishes a checkpoint. The loader applies what a listing returns:
> a delta the listing omits is detected as a gap once a later number is
> seen, never fetched. It drops every delta at or below a watermark without
> reading `subsumed_delta_ids`, and it ignores `shard_set`, so a watermark is
> only as safe as the accounting behind it.

> **Amended 2026-10 ([Amendment 2](#amendment-2-2026-10--format-5-meets-five-of-the-six); [ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md)).**
> From format 5 a checkpoint carries the deltas it subsumes, verbatim, beside
> their identifiers, and nothing of its own. A loader reads each carried delta
> from the checkpoint and fetches only the listed deltas no verified copy
> carries. No watermark is acted on, so a delta a builder's listing missed is
> applied when it is listed, and gap accounting starts from 1.

### Retirement requires uncontested coverage

The original rule — retire a delta once "a checkpoint explicitly naming it" has been durable for the safety window — is ambiguous when two checkpoints exist at the same generation naming different delta sets. If `CP-a` names `{D1, D2, D3}` and concurrent `CP-b` names `{D1, D2}`, retiring `D3` on `CP-a`'s authority strands its entries for any reader holding only `CP-b` ([PT-7](../review/2026-08-fix-pressure-test.md#pt-7--delta-retirement-is-ambiguous-under-concurrent-checkpoints)).

A delta may therefore be retired only when it is named by a checkpoint that **no live checkpoint at or above its generation contradicts** — in practice, when every retained checkpoint at that generation names it, or a later checkpoint supersedes them all. Retirement is a deletion and takes the same tombstone-and-grace treatment as any other.

> **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).** No delta is retired,
> at staging or at a destination. Constraint 6 of the amendment says what
> retirement would have to survive first.

> **Amended 2026-10 ([Amendment 3](#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry)).** This rule is
> replaced at format 5, where a checkpoint restates nothing and so contradicts
> nothing by omitting a delta. A store retires a delta when a checkpoint *at
> that store* carries an identical copy that opens, and its writer has
> published there since. Checkpoints are never retired, so a delta retired on
> one concurrent checkpoint's authority is still applied from it by every
> reader of the store. No tombstone is written ([ADR-0098](0098-a-store-retires-what-its-own-checkpoints-carry.md)).

### Conflicting checkpoints are merged under explicit precedence

Two checkpoints at the same generation are **both retained and both applied**.

The original justification — that deltas are "immutable, idempotent, and commutative" — was **false**, and had to be withdrawn. [ADR-0007](0007-logical-object-identifiers-in-manifests.md) made the index the sole authority on physical location, so blob compaction republishes an object identifier at a new location. Two deltas mapping one identifier to different blobs are not commutative: order decides, and the losing order resolves to a blob that has been tombstoned and deleted ([PT-2](../review/2026-08-fix-pressure-test.md#pt-2--c6s-commutativity-claim-is-false-once-c1-is-in-place)).

Precedence is therefore explicit — see [ADR-0017](0017-index-entry-supersession.md):

- every entry carries the **generation** at which it was published;
- for a given object identifier, the **highest generation wins**, with a documented deterministic tie-break;
- relocation entries are typed as **supersessions**, distinguishing "this object moved" from "two writers independently recorded the same new object".

Merging is then safe for the reason that actually holds: the winner is a property of the entries, not of arrival order, so any application order converges. Still no election, no lock, no leader — but now for a stated reason rather than an incorrect one.

> **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first); [ADR-0017 Amendment 1](0017-index-entry-supersession.md#amendment-1-2026-10--precedence-as-built-and-the-writer-it-favours)).**
> No entry carries a generation, and the generation never advances, so the
> writer id decides between writers. A checkpoint's entries all rank at its
> own writer and watermark, so a merge is safe only once constraint 1 of the
> amendment is met.

> **Amended 2026-10 ([Amendment 2](#amendment-2-2026-10--format-5-meets-five-of-the-six)).** Met at format 5 by carrying
> deltas rather than entries: every carried entry ranks as its own delta does,
> and a checkpoint's own entries are ranked nowhere. Two checkpoints carrying
> one delta apply it once.

## Consequences

**Positive**

- Correctness no longer depends on listing freshness. Listing remains a useful accelerator for finding a recent checkpoint.
- Missing deltas are detected rather than silently tolerated.
- Concurrent compaction needs no coordination at all — the property falls out of immutability rather than being engineered on top of it.
- Truncation and rollback are detectable through sequence gaps (NFR-SEC-005).

**Negative**

- Checkpoints are larger, carrying the subsumed delta set and per-writer watermarks. Bounded by writer count and compaction interval, both small.
- A reader must track per-writer watermarks rather than a single global generation.
- Prior checkpoints are retained for a safety window, costing some space.

> **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).** None of these costs is
> paid, because no checkpoint is written. The cost paid instead is that every
> full load reads every delta.

> **Amended 2026-10 ([Amendment 2](#amendment-2-2026-10--format-5-meets-five-of-the-six)).** A format-5 set writes
> checkpoints, and pays different costs from these: no watermark is tracked,
> and every carried delta is stored twice, at its key and in its checkpoint,
> until a delta can be retired.

> **Amended 2026-10 ([Amendment 3](#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry)).** A carried delta
> is stored twice only until its checkpoint's writer publishes again; then
> staging, a metadata store and every local-path and object-store destination
> retire it. A peer still keeps it.

## Alternatives considered

**Single global index rewritten periodically.** Rejected — violates NFR-PERF-005 and reproduces the monolithic-manifest failure the project exists to avoid.

**Listing-based compaction with a settle delay.** Rejected. A delay makes the race less likely without eliminating it, and "less likely" is the wrong property for a silent data-loss path.

**Leader election for compaction.** Rejected. Requires a coordination primitive object stores do not uniformly provide, and merging is strictly simpler and needs nothing.

**Last-writer-wins on conflicting checkpoints.** Rejected. Needs a trusted ordering — that is, a trusted clock — and would discard the losing checkpoint's coverage.

## Amendment 1 (2026-10) — what is built, and what a checkpoint must satisfy first

The status history called this record built. The delta half is. The
checkpoint half is a codec and a publisher with no caller in the product:
nothing publishes a checkpoint, and nothing retires a delta. This amendment
says which half is which. It then states what any checkpoint must satisfy
before the product publishes one. It does not decide how checkpoints are
built; that design comes next, under this record.

### What is built

- **Deltas and their chains.** Each delta carries its writer, sequence and
  predecessor, and is published only after the blobs it covers are durable
  (`Repository.Index/IndexPublisher`). A number a writer skips is closed by
  a void delta.
- **One loader.** `Repository.Index/IndexLoader` is the only decoder of index
  objects. It lists every checkpoint and every delta, opens each, and checks
  its signature. Then it applies them.
- **Gap detection, without the patience running out.** A missing number is
  detected and never read as empty. The patience is counted in generations,
  and the generation never advances
  ([ADR-0017 Amendment 1](0017-index-entry-supersession.md#amendment-1-2026-10--precedence-as-built-and-the-writer-it-favours)).
  So a gap a service rebuild finds stays unresolved for good and is never
  reported as damage. The numbers a writer spends on journal records and
  blobs share the deltas' sequence space
  ([ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md)
  §Decision 7). No load the product runs passes the accounting that would
  tell them apart, so those numbers count as gaps too.

  > **Amended 2026-10 ([ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md) §Decision 7, amended).**
  > The service's catalogue rebuild and the CLI's `rebuild-index` now pass
  > it (`Repository.Index/SequenceAccounting`), so only a number nothing
  > accounts for is a gap. `ArchitectureTests/IndexLoadAccountingTests` holds
  > that in the compiled code, because no rebuild's output can show it while
  > the patience never runs out.

  > **Amended 2026-10 ([ADR-0096](0096-format-4-an-index-generation-per-delta.md) §4).**
  > At format 4 the patience runs out. A gap ages in index generations from
  > the first later delta of its writer, and the rebuilds judge it at 8.
- **The checkpoint codec and publisher.** `Repository.Index/CheckpointCodec`
  and `IndexPublisher.PublishCheckpointAsync` round-trip a checkpoint, and
  the loader applies any checkpoint it finds. Only tests publish one.
- **The rollback witness.** It reads the deltas' sequences and the journal
  keys. It would read checkpoint watermarks too, but none is ever written.

  > **Amended 2026-11 ([Amendment 4](#amendment-4-2026-11--the-witness-counts-the-number-a-checkpoint-drew)).** Checkpoints are written from
  > format 5 and carry deltas rather than watermarks. The witness counts the
  > deltas a checkpoint carries and, since this amendment, the number the
  > checkpoint itself drew.

### What is not built

- **No checkpoint is published.** Every repository's index is its deltas.
  A normal rebuild applies every delta, and "the latest checkpoint" that
  [architecture 02 §8.1](../architecture/02-repository-format.md#81-normal-rebuild)
  starts from does not exist.

  > **Amended 2026-10 ([Amendment 2](#amendment-2-2026-10--format-5-meets-five-of-the-six)).** A format-5 set publishes
  > them after its backups, carrying its deltas.
- **No delta is retired**, at staging or at a destination. A destination
  never deletes an index key: convergence keeps every key outside `blobs/`
  and `snapshots/`.
- **"Whether or not a listing revealed it" promises less than it sounds.**
  The loader applies what a listing returns. A delta's key carries a random
  identifier, so a delta the listing omits cannot be fetched. It can only be
  detected, as a gap, once a later number of its writer is seen. What does
  hold is that a checkpoint never hides a delta above its watermark. That is
  tested only with a checkpoint a test published.

### What a checkpoint would buy

A full index load happens at these points:
- archive open;
- a catalogue rebuild;
- a rollback heal;
- adoption;
- a restore source opened from a destination, which every recovery drill
  opens.

It never happens per backup, per retention pass or per sync: the live
catalogue takes each delta as it is published. The loader fetches every
delta it lists, checkpoint or not. So a checkpoint saves work only once the
deltas it covers are retired, or once the loader learns to skip them. Every
load at a destination gains nothing until a destination retires deltas too.

### What a checkpoint must satisfy before one is published

A checkpoint published over today's code, as the codec stands, would be wrong
in six ways. Each one below constrains the design. None of them is a design.

1. **Its entries must rank where the entries they stand for ranked.** The
   loader ranks every entry of a checkpoint at the checkpoint's own
   generation, its writer, and that writer's watermark. The catalogue ranks
   them the same way. The generation never advances, so the checkpoint
   writer's id decides against every delta and every other checkpoint.

   > **Amended 2026-10 ([ADR-0096](0096-format-4-an-index-generation-per-delta.md)).**
   > From format 4 a delta's entries rank at its index generation, which
   > advances, and a checkpoint's still rank at the checkpoint's generation.
   > So a checkpoint published today would rank below every format-4 delta.
   > The constraint stands: a checkpoint must keep each entry's rank.
   - A checkpoint by a writer whose id sorts high would outrank a later
     relocation by a writer whose id sorts low. That is
     [PT-2](../review/2026-08-fix-pressure-test.md#pt-2--c6s-commutativity-claim-is-false-once-c1-is-in-place)
     again, at the checkpoint level.
   - Two checkpoints would be ranked by their writers' ids.
   - Two entries for one object inside one checkpoint would tie, and arrival
     order would decide them.

   [Specification 07](../../specifications/repository-format/07-index.md)
   says how entries rank (§3) and that concurrent checkpoints are both
   applied (§6). It says nothing about how a checkpoint's entries rank
   against a delta's. That rule has to be written first.
2. **Every entry must keep its writer and sequence.** A catalogue credits a
   location to the writer of the row that wins it, and two things read that
   credit:
   - **The reuse shortcut.** A segment credited to this writer is reused
     with no read ([ADR-0006](0006-object-identifiers-and-dedup-trust-domains.md)).
   - **The files-delivered status.** It compares each location's sequence
     with a destination's watermark.

   A checkpoint row credits every location it holds to the checkpoint's
   writer, at its watermark. One that won another writer's segment would let
   its writer reuse that segment unread. That includes the `device` domain,
   where another writer's segment is refused outright.
3. **A watermark must stand only where every number below it is accounted
   for.** The loader drops the entries of every delta at or below the
   highest watermark any checkpoint gives its writer. It also starts gap
   detection above that watermark. It reads `subsumed_delta_ids` for
   neither.

   Suppose a builder places a watermark past a delta its listing missed.
   That delta is then hidden from every loader: its entries are dropped
   when it does appear, and its absence is never detected. That is
   [C6](../review/2026-08-architecture-review.md#c6--checkpoint-compaction-requires-a-complete-listing-the-design-forbids-relying-on)
   again, the failure this record was written to close.

   The numbers below a watermark are not all deltas. Journal records and
   blob counters take numbers from the same space, and nothing the product
   runs can tell them from a missed delta. So one of two things must hold:
   - the loader skips only the deltas a checkpoint names; or
   - a builder accounts for every number before it places a watermark.
4. **It must be readable at the size it is.** A standalone record over
   16 MiB is refused at read (`Repository.Format/Records/StandaloneRecordFraming`),
   so one checkpoint holds about 210 000 objects at most. A larger index
   needs checkpoints split by shard, and the loader ignores `shard_set`. A
   checkpoint covering some shards would, through its per-writer watermark,
   drop the entries of the shards it does not cover. Watermarks then have to
   apply per shard.
5. **The blob digests and Merkle roots must survive it.** Only deltas carry
   each covered blob's signed digest and root
   ([07 §2.2](../../specifications/repository-format/07-index.md#22-covered-blob-digests),
   [§2.3](../../specifications/repository-format/07-index.md#23-covered-blob-merkle-roots)),
   and a catalogue rebuilt from the index takes both from them. They are what
   a destination's verification proves a sealed blob against.

   A checkpoint has no field for either, and the codec refuses a key it does
   not know. Carrying them is a format change, gated on the format version
   the way §2.3's roots were. Until then, no delta that carries them may be
   retired.
6. **Retiring a delta must survive the copies.** Nothing in the product
   deletes an index object today.
   - **No identity.** A tombstone names a 32-byte object identifier. A delta
     is found by the 16-byte random identifier in its key, and nothing maps
     one to the other without opening every delta. The collector acts on
     blob and snapshot tombstones only.
     [Specification 11 §3](../../specifications/repository-format/11-lifecycle-objects.md#3-tombstone)
     already records *retired delta* as unreachable.
   - **The copies bring it back.** Destinations never delete index keys.
     The rollback heal and adoption copy every index key from a destination
     back into the set's own plane, and migration copies every one from
     staging into the set's metadata store. So a delta retired in one place
     comes back from another.
   - **Readers mid-flight.** Staging retirement refuses while staging holds
     an index object the set's metadata store lacks. A delta retired from
     the store and not from staging would therefore hold it back for ever.
     A peer push lists everything before it reads anything, so a delta
     retired during the push fails it.
   - **A delete through the sink is partial.** For a direct-ship set it
     reaches local-path destinations before the metadata store, and never
     reaches a peer or an object store. Interrupted, it leaves the delta at
     some destinations and not others:
     - the next copy re-sends it silently;
     - a verification on a pass with nothing to copy can sample it and fail
       the destination;
     - a copy a destination still holds after the metadata store's is gone
       is never listed again.

Until the design meets these six, the index stays deltas only. That is safe,
because nothing the product does depends on a checkpoint. The cost is that a
full load reads every delta, and that cost grows with the number of backups
and compaction passes.

> **Amended 2026-10 ([Amendment 2](#amendment-2-2026-10--format-5-meets-five-of-the-six)).** Format 5 meets constraints 1
> to 5. Constraint 6 stands: nothing retires a delta.

> **Amended 2026-10 ([Amendment 3](#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry)).** Constraint 6 is
> met for every store this hub reads and deletes at itself. Each of its five
> parts is answered there; a peer still keeps every delta.

> **Amended 2026-10 ([ADR-0098 Amendment 1](0098-a-store-retires-what-its-own-checkpoints-carry.md#amendment-1-2026-10--a-peer-retires-under-a-persons-grant)).** A peer
> retires too, under a person's grant: it is judged by the same rule from its
> own copies, and told in the signed drop list. Constraint 6 is met at every
> store.

## Amendment 2 (2026-10) — format 5 meets five of the six

[ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md) is the design
Amendment 1 said would come next. A format-5 checkpoint carries the deltas it
subsumes as their stored objects, verbatim, at key 10 beside their identifiers
in key 2, and carries nothing of its own. A loader opens each copy exactly as
it would the object at the delta's key and fetches only the listed deltas no
verified copy carries.

Against the six constraints:
1. **Rank.** A carried delta's entries rank at its own index generation,
   writer and sequence. A checkpoint's own entries, the earlier form, are
   ranked nowhere, by the loader or the catalogue.
2. **Writer and sequence.** Kept, because the copy is the delta. A catalogue
   rebuilt through a checkpoint credits each location as one rebuilt from the
   deltas does.
3. **Watermarks.** No watermark is acted on. The loader skips only what a
   verified copy carries, so nothing a builder's listing missed is hidden,
   and gap accounting starts from 1.
4. **Size.** Each checkpoint is held under the metadata limit, and a delta too
   large for one is never carried. Nothing depends on `shard_set`.
5. **Digests and roots.** Kept: they are signed inside each delta, and the
   delta is carried whole.
6. **Retirement.** Not met. Nothing retires a delta, so every carried delta is
   stored twice. Retirement is owed under FR-MAN-017.

   > **Amended 2026-10 ([Amendment 3](#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry)).** Met, except
   > at a peer.

The service checkpoints a format-5 set after a committed backup, inside the
run, once 64 of its deltas sit outside every checkpoint
(`Repository.Index/IndexCheckpointer`). A set below format 5 publishes none,
because a reader that predates key 10 would report the checkpoint as damage.

What a checkpoint buys, as Amendment 1 put it, is now bought at the loader:
it no longer fetches a delta a checkpoint carries, so every full load
gains, at staging and at every destination, without a delta being retired.

## Amendment 3 (2026-10) — a store retires what its own checkpoints carry

[ADR-0098](0098-a-store-retires-what-its-own-checkpoints-carry.md) meets
constraint 6. A delta is deleted from a store only on facts read from that
store, at that moment:
- a checkpoint there carries a copy of it that opens;
- the copy is byte for byte the object at the delta's key;
- the checkpoint's writer has a journal key there above the checkpoint's own
  number;
- the store's listing shows every put that completed before it began.

Checkpoints are never deleted, and no tombstone is written. The rule in
§Retirement, "no live checkpoint contradicts it", was for checkpoints that
restated their deltas. A format-5 checkpoint restates nothing, so omitting a
delta contradicts nothing. PT-7's stranded reader would need a store without
the checkpoint the delta went on, which the first condition rules out.

Against constraint 6's five parts:
- **No identity.** No tombstone is needed. A delta goes on the proof of a
  carrier at the same store, and a reader lists the deltas before the
  checkpoints and looks for one found gone in a second listing of them
  ([07 §5.2](../../specifications/repository-format/07-index.md#52-reading-a-checkpoint)).
- **The copies bring it back.** A destination retires only what the set's
  plane no longer lists, so a sync never copies a delta back to it. A heal
  that copies one back to the plane, from a destination that still holds it,
  is undone by the plane's next run.
- **Readers mid-flight.** A loader is covered by its listing order. A copier
  and a copy-back skip a delta retired under them and still carry its
  checkpoint. A sync, a sweep and retention hold the set gate, and the run
  retires at the plane only when the gate is free.
- **retire_staging.** A delta the metadata store retired is carried there,
  and is not counted as unmigrated.
- **A delete through the sink.** Nothing is deleted through it. Staging or the
  metadata store retires after the run's checkpoint. A destination retires in
  its own sync, or in the direct-ship run that wrote to it, each from what it
  holds.

What is not met: a peer keeps every delta. The hub deletes at a peer only by
an instruction signed under the reclaim grant, which only a person's retention
apply or deletion carries, and a peer is told to drop only what staging still
lists ([ADR-0034](0034-hub-and-spoke-destinations.md) §6).

> **Amended 2026-10.** Met since [ADR-0098 Amendment 1](0098-a-store-retires-what-its-own-checkpoints-carry.md#amendment-1-2026-10--a-peer-retires-under-a-persons-grant):
> under the grant, the hub judges the peer's replica over retrieval by
> ADR-0098 §1's rule and names what passes in the signed drop list.

## Amendment 4 (2026-11) — the witness counts the number a checkpoint drew

**Requirements:** NFR-SEC-005

A checkpoint draws a number from its writer's sequence, as every record does,
and draws it after the deltas it carries
([ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md)). The witness
read at archive open counted three things:
- the deltas' sequences, carried or not;
- the gaps still inside the patience;
- the journal keys.

Nothing counted the checkpoint's own number. So a backup that checkpointed
left that number above everything else the repository attested for its
writer, until the writer's next run wrote a journal key past it. A writer
whose sequence file was lost or restored in that window adopted a head one
short and handed the checkpoint's number out again. A sweep of the records
found it: after a backup that checkpointed, the sequence file said 13, and
the head adopted once it was lost said 12.

Nothing collided. Every record's key is derived from a salt of its own as
well as its counter, and the reissued number went to a journal key or a
delta, under keys no checkpoint uses. But the witness promises that a writer
never reissues a number its own history holds, and the proof obligation that
says so was proved before any checkpoint was written.

- **The loader keeps each checkpoint's writer and number.** It already read
  them from the record's prefix, for gap accounting. The index it returns now
  carries them.
- **The head counts them.** A writer's observed head is the highest of its
  deltas' sequences, its gaps still inside the patience and its checkpoints'
  numbers, beside its journal keys. The number is bound into the checkpoint's
  seal, since the record's key is derived from it, so a checkpoint that opens
  attests it.
- **A destination's witness is unchanged.** A fan-out pass reads the
  destination's journal keys alone
  ([ADR-0062](0062-the-destination-is-the-rollback-witness.md)). A rollback
  it detects is healed from the destination, checkpoints included, and the
  archive's next opening counts them.

**Not done.** A state directory restored from an image taken during a run,
after its delta and before its checkpoint, holds no checkpoint. A
destination's journal keys say nothing that image does not, so nothing brings
the checkpoint back before the next run reissues its number.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks)).**
> Done for a local path and an object store. A fan-out pass reads the
> cleartext prefix of each checkpoint the destination holds and the archive
> lacks, and counts the number this writer's drew. A peer still witnesses
> journal keys alone.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks)).**
> Done for a peer too, over its retrieval session.

**Built:** `Repository.Index/IndexLoader`, `Repository.Index/ObservedHead`:

- `InterruptionTests/SequenceRollbackTests`: a checkpoint that drew a
  writer's last number is counted in its head.
- `Hosts.Tests/ObservedHeadAdoptionTests`: a set whose sequence file is lost
  after a backup that checkpointed adopts past the checkpoint's number.

## Amendment 5 (2026-12) — a destination counts the checkpoints the archive lacks

**Requirements:** NFR-SEC-005, FR-DEST-018

Amendment 4 left one window open. A run's checkpoint draws its number after
the run's delta. A state directory imaged between the two holds the delta,
no checkpoint, and a sequence file whose next number is the checkpoint's. A
fan-out pass asked the destination for its journal keys alone
([ADR-0062](0062-the-destination-is-the-rollback-witness.md) §1), and those
stop below the checkpoint's number. A test that models the image found the
sequence still at 12, the checkpoint's own number, after the pass that
should have noticed.

- **A destination's checkpoints are counted where the archive lacks them.**
  The pass lists the checkpoints at the destination and in the archive. A
  checkpoint's key names no writer, so for each one the archive lacks it
  reads the checkpoint's 72-byte cleartext prefix, which names the writer
  and the number it drew. This writer's numbers count toward the head the
  destination attests, beside its journal keys.
- **The ordinary pass reads nothing more.** Nothing deletes a checkpoint, so
  an archive that is not behind holds every one its destination does, and
  the question costs two listings. A checkpoint the archive lacks costs one
  ranged read of its prefix on each pass until the archive holds it.

  > **2026-12 ([Amendment 7](#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination)).**
  > Once at each destination while the service holds the archive open.
  > Another writer's checkpoint, which the archive never holds, is no longer
  > read on every pass.
- **The prefix is taken as a journal key is.** Neither is authenticated. A
  wrong one can only raise the writer's next number, which leaves numbers
  unused and hands none out twice.
- **The heal follows.** A destination that attests past the archive's
  journal head is healed from (ADR-0062 §3). The checkpoint is copied back,
  and the archive's next opening counts it, as Amendment 4 has it.

**Not done.** A peer is asked from the inventory a push declares
([ADR-0062 Amendment 1](0062-the-destination-is-the-rollback-witness.md#amendment-1--the-peer-is-a-witness-too-from-the-inventory-it-already-declares-2026-09)).
The inventory names a checkpoint's key and not its prefix, so a peer still
witnesses journal keys alone. A set whose only destination is a peer is
still open to this window.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks)).**
> Done. The prefix is read over the retrieval session, after the push.

**Built:** `Repository.Index/ObservedHead`,
`Repository.Format/Records/StandaloneRecordFraming`, `Agent/FanOut`:

- `Hosts.Tests/DirectoryRollbackTests`: a state directory imaged between a
  run's delta and its checkpoint moves past the checkpoint at the
  destination, raises the notice, and gets the checkpoint back.
- `Repository.Tests/ObservedHeadTests`: a checkpoint the archive lacks counts
  the number it drew; one the archive holds is not read; another writer's is
  not this writer's; one whose prefix does not read is skipped, from a store
  that serves ranges and from one that does not; one below the journal head
  does not lower it; only its prefix is read.
- `Repository.Tests/StandaloneRecordTests`: a prefix alone names its writer
  and counter; one cut short or without its magic names nothing.

## Amendment 6 (2026-12) — a peer counts the checkpoints the archive lacks

**Requirements:** NFR-SEC-005, FR-DEST-018

Amendment 5 left a peer witnessing journal keys alone. A peer is asked from
the inventory it declares at the start of a push
([ADR-0062 Amendment 1](0062-the-destination-is-the-rollback-witness.md#amendment-1--the-peer-is-a-witness-too-from-the-inventory-it-already-declares-2026-09)),
and the inventory names a checkpoint by its key, which names no writer. A
test that models the image at a peer-only set found the sequence still at
12, the checkpoint's own number, after the pass.

- **The inventory says which checkpoints to ask about.** The push already
  hands the pass every key the peer holds. The checkpoints among them that
  the archive lacks are the only ones whose number a state directory can
  have missed, since nothing deletes a checkpoint.
- **Their prefixes are read over the retrieval session, after the push.**
  The session the heal dials serves ranged reads, so each costs one read of
  72 bytes. This writer's numbers count toward the head the peer attests,
  beside its journal keys, and the heal follows as it does for them.
- **No session is dialled where the archive lacks none.** An archive that
  is not behind holds every checkpoint its peer does, so the ordinary pass
  costs one listing of the archive's checkpoints and nothing at the peer.
- **After the push, not before it.** The inventory is answered before the
  push, and nothing is dialled while the push holds its session. Moving the
  answer after the push risks nothing: the keep filter judges blobs and
  snapshots alone, so a checkpoint the archive lacks is never dropped at
  the peer, and the push draws no number.
- **A peer that will not serve the session leaves the prefixes unread.**
  The pass goes on, says so in the log (event 3800), and the next pass
  asks again, as a prefix that does not read is skipped at a local path.

**Not done.**

- **Remember what it read.** Another writer's checkpoint that the archive
  never holds is read on every pass, and costs a session where the archive
  lacks nothing else. A repository with two writers into one peer is the
  case.
- **Tell the peer's inventory more.** The wire is as it was.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination)).**
> The first is done. What a prefix said is kept for each destination while
> the service holds the archive open, and no session is dialled for a
> checkpoint already read at that peer.

**Built:** `Repository.Index/ObservedHead`, `Agent/FanOut`:

- `Hosts.Tests/PeerRollbackTests`: a peer-only set's state directory imaged
  between a run's delta and its checkpoint moves past the checkpoint at the
  peer, raises the notice, gets the checkpoint back, and deletes nothing at
  the peer.
- `Repository.Tests/ObservedHeadTests`: of an inventory's keys, only the
  checkpoints the archive lacks are named; of the checkpoints named, only
  those are read, and only this writer's numbers count.

## Amendment 7 (2026-12) — a checkpoint's prefix is read once at each destination

**Requirements:** NFR-SEC-005, FR-DEST-018

Amendments 5 and 6 read the prefix of each checkpoint a destination holds
and the archive lacks, on every pass until the archive holds it. Another
writer's checkpoint is one the archive never holds. A repository with two
writers paid one read for each of the other's checkpoints on every pass, and
at a peer a retrieval session dialled for nothing else.

- **What a prefix said is kept.** A checkpoint's key names one immutable
  object, so what its prefix named once it names on every later read of that
  copy. The set's archive keeps, for each destination, the writer and the
  number each prefix read there named. A later pass reads only the
  checkpoints not yet read there, and counts the rest from what was kept.
- **No session is dialled for what was read.** A peer's pass dials the
  retrieval session only where a checkpoint its inventory names and the
  archive lacks has not been read at that peer.
- **Kept per destination.** A prefix is read unauthenticated, from one copy.
  What the vault's copy of a checkpoint said is not taken for the peer's
  copy, so a damaged copy at one destination hides nothing another
  destination's copy says. The cost is one read of each checkpoint at each
  destination, not one in all.
- **A prefix that did not read is not kept.** It is asked again on the next
  pass, as before. So is each prefix a peer left unread because it would not
  serve the session (event 3800).
- **Kept in memory, while the service holds the archive open.** A service
  started again reads each once more. Nothing is written to the state
  directory, so a state directory rolled back takes nothing of this with it.
  What is kept grows with the checkpoints a destination holds and the
  archive lacks, which every pass already lists.

**Not done.**

- **Keep it across a restart.** The first pass after a start reads each
  again.
- **Tell the peer's inventory more.** The wire is as it was (Amendment 6).

**Built:** `Repository.Index/CheckpointPrefixes`, `Repository.Index/ObservedHead`,
`Agent/ArchiveHandle`, `Agent/FanOut`:

- `Hosts.Tests/DirectoryRollbackTests` and `Hosts.Tests/PeerRollbackTests`:
  another writer's checkpoint planted beside this writer's is read by the
  first pass. Its prefix is then rewritten to name this writer far ahead,
  which nothing in the product does, and the next pass does not move the
  sequence. A service started again reads it and does.
- `Hosts.Tests/PeerRollbackTests`: what the vault's copy of a checkpoint said
  is not taken for the peer's copy.
- `Repository.Tests/ObservedHeadTests`: with what it read, a witness reads
  each prefix once, a prefix that did not read is asked again, only the
  unread are read, and the head counts only the checkpoints named.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Partly built (amended) | [Amendment 7](#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination): each destination's checkpoint prefixes are read once while the service holds the archive open, so another writer's checkpoint is no longer read on every pass, and a peer's pass dials no session for a checkpoint already read there; what one destination's copy said is not taken for another's (`Repository.Index/CheckpointPrefixes`, `Agent/ArchiveHandle`, `Agent/FanOut`, `Hosts.Tests/PeerRollbackTests`, `Hosts.Tests/DirectoryRollbackTests`, `Repository.Tests/ObservedHeadTests`) |
| 2026-12 | Partly built (amended) | [Amendment 6](#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks): a peer's checkpoints that its inventory names and the archive lacks are read for their prefixes over the retrieval session after the push, and this writer's numbers count, so a peer-only set imaged between a run's delta and its checkpoint moves past it; no session is dialled where the archive lacks none (`Repository.Index/ObservedHead`, `Agent/FanOut`, `Hosts.Tests/PeerRollbackTests`, `Repository.Tests/ObservedHeadTests`) |
| 2026-12 | Partly built (amended) | [Amendment 5](#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks): a fan-out pass to a local path or an object store counts the number each of this writer's checkpoints drew where the destination holds the checkpoint and the archive does not, read from its cleartext prefix, so a state directory imaged between a run's delta and its checkpoint moves past it (`Repository.Index/ObservedHead`, `Agent/FanOut`, `Hosts.Tests/DirectoryRollbackTests`, `Repository.Tests/ObservedHeadTests`). A peer witnesses journal keys alone |
| 2026-11 | Partly built (amended) | [Amendment 4](#amendment-4-2026-11--the-witness-counts-the-number-a-checkpoint-drew): the rollback witness counts the number each checkpoint drew from its writer's sequence, so a writer whose sequence file is lost just after a backup that checkpointed adopts past it. `Repository.Index/IndexLoader` keeps each checkpoint's writer and number, and the head counts them (`InterruptionTests/SequenceRollbackTests`, `Hosts.Tests/ObservedHeadAdoptionTests`) |
| 2026-10 | Partly built (amended) | Constraint 6 is met at a peer too, under a person's grant: the hub judges the peer's replica over retrieval and names what passes in the signed drop list ([ADR-0098 Amendment 1](0098-a-store-retires-what-its-own-checkpoints-carry.md#amendment-1-2026-10--a-peer-retires-under-a-persons-grant); `Hosts.Tests/PeerDeltaRetirementTests`) |
| 2026-10 | Partly built (amended) | [Amendment 3](#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry): constraint 6 is met at staging, a metadata store, a local path and an object store, which each retire the deltas their own settled checkpoints carry; a reader lists deltas first and looks again for one gone ([ADR-0098](0098-a-store-retires-what-its-own-checkpoints-carry.md); `Repository.Index/DeltaRetirer`, `Repository.Index/IndexLoader`, `Agent/BackupRunner`, `Agent/FanOut`). A peer keeps every delta |
| 2026-10 | Partly built (amended) | [Amendment 2](#amendment-2-2026-10--format-5-meets-five-of-the-six): format 5's checkpoint carries the deltas it subsumes, verbatim, and a load reads each carried delta from it and fetches only the rest ([ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md); `Repository.Index/CheckpointCodec`, `Repository.Index/IndexLoader`, `Repository.Index/IndexCheckpointer`). No watermark and no checkpoint entry is acted on. Constraints 1 to 5 are met; retirement, constraint 6, is not built |
| 2026-10 | Partly built (amended) | Every delta a writer publishes is one a reader can open. A backup put every record it wrote into one delta, so one past about 245 000 records published a delta over the 16 MiB metadata bound that every reader refused. A publication now cuts its entries into deltas at blob boundaries under that bound, the cut compaction already made (`Repository/IndexDeltaBudget`), and the publisher refuses any index object over it (`Repository.Tests/DeltaSplitPublicationTests`, `Repository.Tests/Index/OversizedIndexObjectTests`; 07 §2) |
| 2026-10 | Partly built (amended) | The gap patience runs out at format 4: every delta carries an index generation, a gap ages per gap from the first later delta of its writer, and the product's rebuilds judge it at 8 (`Repository.Index/IndexLoader`, `Repository.Tests/Index/IndexGenerationTests`, [ADR-0096](0096-format-4-an-index-generation-per-delta.md) §4). Checkpoints are still unpublished |
| 2026-10 | Partly built (amended) | The product's index loads pass sequence accounting ([ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md) §Decision 7, amended), so a journal record or a named blob is not a gap (`Repository.Index/SequenceAccounting`, `ArchitectureTests/IndexLoadAccountingTests`). The patience still never runs out |
| 2026-10 | Partly built (amended) | [Amendment 1](#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first): the deltas, their chains, void deltas and the loader are built. Nothing publishes a checkpoint, nothing retires a delta, and the gap patience never runs out because the generation never advances. The 2026-09 row's "Built" read the codec as the decision. The amendment states six constraints a checkpoint must meet before one is published: rank, writer attribution, watermark accounting, a readable size, digests and roots, and retirement across copies |
| 2026-09 | Built (witness extended) | The rollback witness read at archive open reaches only the plane the writer publishes into, and for a direct-ship set that plane is the state directory itself; [ADR-0062](0062-the-destination-is-the-rollback-witness.md) reads the same journal keys at the destination on every fan-out pass (`Repository.Index/ObservedHead`'s `JournalHeadAsync`), which is the one copy a state directory rolled back whole does not take with it |
| 2026-08 | Proposed | |
| 2026-08 | Accepted (amended) | Commutativity justification withdrawn as false and replaced by explicit generation precedence (PT-2, critical). Void deltas added for gap closure (PT-6); retirement now requires uncontested coverage (PT-7). Chain mechanism itself unchanged. |
