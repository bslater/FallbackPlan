# ADR-0056 — A sync pass costs what changed, and reads through on a cadence

**Status:** Accepted
**Date:** 2026-09
**Requirements:** FR-REP-005, FR-DEST-003, FR-GC-009, NFR-PERF-016
**Related:** [ADR-0029](0029-pipeline-and-service-concurrency.md), [ADR-0034](0034-hub-and-spoke-destinations.md), [ADR-0046](0046-direct-to-destination-publication.md), [ADR-0047](0047-backup-pool-and-priorities.md), [ADR-0009](0009-garbage-collection-safety.md)

---

## Context

A replication pass has always been written as a diff: read what the
destination holds, read what the source holds, carry the difference. The diff
is the right idea and the reading was not. `Replication/StoreToStoreCopier`
ordered its work into eight dependency phases — blobs before the index, the
index before the snapshots that assert completeness — and implemented that by
listing the **entire source namespace once per phase** and discarding
seven-eighths of each listing. A ninth listing took the destination's whole
inventory into a hash set held for the length of the pass; convergence took a
tenth for its drop half.

So a pass cost the archive's object count multiplied by the number of
dependency classes, and it paid that whether or not anything had changed. The
comments excusing it were honest about the intent and wrong about the price:
*"the pass is cheap when there is nothing to carry — an inventory diff"*. An
inventory diff over a million objects is eight million listing entries and a
million-key set resident in memory, on every poll, on a store that charges by
the thousand keys.

The 2026-09 architecture review's R6 named all three parts: the per-phase full
listings, the four full key sets, and — the part that matters most — that
`synced_sequence` is *"a retention watermark the copier never reads"*. The
ledger has recorded, since the staging model, exactly the fact each pass was
re-deriving: everything published at or before this sequence is at this
destination. [ADR-0047](0047-backup-pool-and-priorities.md)'s decision 6 went
further and declared `baseline_snapshot_id` and `last_reconciled_at` for the
record that would fill them. No record did.

## Decision

### 1 Each phase lists under its own prefix

A dependency phase is a prefix, and a listing takes a prefix. Listing the
whole namespace and filtering is the same work with the discarded part left
in. Both sides are read per phase, and the destination's inventory for a phase
is released when the phase ends — so a pass's peak memory is the largest
phase rather than the archive, and the cross-phase duplicate set disappears
with it: prefixes that partition the namespace cannot yield the same key
twice.

> **Measured 2026-12 ([Amendment 2](#amendment-2-2026-12--what-a-pass-with-work-costs-at-scale-m)).**
> At scale M's object count the largest phase is `blobs/`, 94 % of the
> archive, so the key set a pass holds is most of the archive's: 15.5 MiB in
> a copy, and more in a convergence, whose drop half holds both sides'. And a
> copy with work lists every object once a side, whatever it carries; a
> convergence lists each side twice.

> **Amended 2026-12 ([Amendment 3](#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set)).**
> Neither side's keys are gathered now. Both listings are read in step, so a
> pass holds no key set at all, and a convergence reads the source only to
> confirm a key it would drop.

### 2 The namespace's own prefixes are all named

The catch-all phase exists so an object under a prefix no phase names is
copied rather than silently skipped. It was also carrying `hints/` and
`audit/` — parts of the namespace [specification 01 §2](../../specifications/repository-format/01-object-layout.md#2-namespace)
defines, reaching their destinations only because the net caught them. Both
are named phases now. The catch-all is for a repository written by a version
this one has never heard of, which is the only thing it should ever find.

> **Amended 2026-12 ([Amendment 4](#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)).**
> The catch-all no longer reads the whole namespace to find what no phase
> names. It resumes past each named range, so it reads one key of each range
> and the keys no range holds.

This matters more than tidiness: decision 3 leaves the catch-all out of the
ordinary pass, and that is only correct if everything this build writes is
named. The first full test run after the change failed a verification on a
hint object that had stopped crossing, which is the check that has to exist
for this rule to be safe.

> **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--every-prefix-this-build-writes-is-named-and-a-pass-is-asked-only-about-what-it-carries)).**
> The rule was broken by the next prefix the product added: `format-upgrade/`
> ([ADR-0066](0066-the-format-upgrade-record.md)) was never named, and the
> verification that should have caught it sampled the whole listing. It is
> named now, and a pass's verification asks only about what that pass carries.

### 3 A pass decides what to do before it reads anything

`Application/ReconciliationGate` answers from the ledger row, the source's
publication sequence and the clock:

- **Skip** — nothing published since this pair was last read through, its
  keep-set has not moved, and the reading-through is inside its interval. The
  pass costs the sequence read that established it.
- **Incremental** — something published, or a keep-set that moved with the
  clock. The named phases carry it; the catch-all sweep waits.
- **Reconcile** — everything else: no row, a pair owed its baseline, a pair
  not claiming to be level, a reading-through that has come due or never
  happened, a source sequence *behind* the destination's, a clock that went
  backwards, or a caller that knows the source holds more than the watermark
  can speak for.

Every arm errs towards reading. A skip is a claim about a destination made
without looking at it, so it is made only from facts a pass that did look
wrote down.

### 4 A reading-through expires

Only a reconciling pass stamps `last_reconciled_at`, and the stamp is good for
a day. This is the decision's safety rail rather than a tuning knob: a
watermark describes what was **published** and can say nothing about the
destination's own side. A file deleted out of the replica, a half-finished
copy from a build with a bug in it, a stray under an unknown prefix — none of
them move a publication sequence, and all of them are found by reading the
inventories through.

A day is where the cost of a full pass on a large archive and the time a
destination can be quietly wrong meet. It is not the product's only net:
verification reads bytes at the destination on its own cadence and the restore
drill ([ADR-0054](0054-scheduled-restore-drills.md)) restores a file from it,
and both are stronger tests of a replica than any listing.

### 5 The ship sink records the sequence it published

A direct-ship set's run is its own fan-out, so nothing else is in a position to
say what the destinations now hold — and `DestinationShipSink` recorded its
success without a sequence at all. The ledger's watermark therefore sat at
whatever the last copy pass had written, which on a set that never needs a copy
pass is its first value for ever.

The sink reads the publication sequence out of the snapshot record's own
cleartext prefix as it ships it ([specification 08 §2](../../specifications/repository-format/08-journal.md)),
which needs no keys and no catalogue, and records it with the run's success.
This is a correctness fix in its own right: the replication gate of
[FR-GC-009](../requirements/functional.md) compares snapshot publication
sequences against that watermark, and a watermark frozen at 1 under-claims
what the destination holds.

### 6 A keep-set and a spare set are fingerprinted

Two of a pass's inputs move for reasons no publication sequence records. A
retention window expires with the clock, so a destination can be owed a
deletion while nothing at all is published. And a **spare** — a copy this
destination holds only because a sibling has not received it yet
(FR-GC-009's direct-ship shape) — is released when that sibling catches up.

Both sets are therefore rendered as a stable fingerprint the ledger carries
and the gate compares: order-independent, sixteen bytes of SHA-256 per key
combined by exclusive-or, with the count. A change detector and not a security
control — the keys digested are the product's own, and a collision costs a
convergence deferred to the next reading-through, never a deletion that should
not have happened.

### 7 A migrating set reads through every pass, unchanged

A direct-ship set that migrated keeps its staging archive until retirement.
Its runs record success for the objects they ship, which says nothing about
the older history only staging holds ([ADR-0046](0046-direct-to-destination-publication.md) §3),
so the gate is told to read through until the archive is gone. That is exactly
today's behaviour and the cost is bounded by the migration, which ends when
`retire_staging` succeeds.

## Consequences

**Positive**

- A converged pair's pass costs one sequence read rather than nine listings of
  the whole archive, so the poll cadence stops scaling with the archive.
- Peak memory during a pass is the largest phase, not the object count.
- `synced_sequence` becomes true on direct-ship sets, which is what the
  replication gate needs to reclaim a source copy at all.
- `last_reconciled_at` and `baseline_snapshot_id` are written, three records
  after they were declared.

**Negative**

- A destination that loses an object can stay wrong for up to a day, where
  before every pass would have found it. Verification and the drill still
  read that destination on their own cadences, and a pair that fails either
  stops claiming to be level — which takes the next pass off the skip path
  regardless of any interval.
- A stray under a prefix no phase names waits for a reading-through rather
  than crossing on the next pass.
- One more durable field per destination, and two more inputs the gate can be
  wrong about. Both are fingerprints of sets the pass already computes.
- The reconciliation age is not on the status contract, so an operator cannot
  yet see when a destination was last read through. It is recorded; surfacing
  it is a contract addition and has not been made.

## Alternatives considered

**Resume listings after the last synced key.** Ordinal listing order is
chronological for `index/` and `journal/`, whose keys are zero-padded
sequences — and is meaningless for `blobs/` and `snapshots/`, whose keys are
keyed renderings ([02 §4.3](../../specifications/repository-format/02-identifiers.md#43-not-leaking-writer-identity)).
The prefixes where most of the objects are are exactly the ones this cannot
help, which is a consequence of the naming rule that hides writer identity and
is not worth reversing for a listing optimisation.

**Keep a durable per-destination inventory.** The exact answer, and a
placement catalogue by another name — which [ADR-0052](0052-relocatable-records-format-v3.md) §5
already proposes for format v3, on a much larger scope than replication. A
second one built here would have to be reconciled with that one later.

**Enumerate new objects from the index plane.** The index knows what each
generation added, so a pass could carry exactly that. It couples the copier to
the index plane's decoding — the copier today needs no keys at all, which is
what lets it run against a store it cannot read — and the coupling buys
nothing on the pass that matters, which is the one with nothing to carry.

**Skip on the watermark alone, with no expiry.** Cheapest, and it makes the
ledger authoritative about a destination it never looks at. The ledger is
metadata about the destination; the destination is the ground truth. An
unexpiring skip inverts that quietly, and the inversion is invisible until
somebody needs the data.

## Amendment 1 (2026-10) — every prefix this build writes is named, and a pass is asked only about what it carries

§2's rule held for the namespace as it stood in 2026-09. The format-upgrade
record ([ADR-0066](0066-the-format-upgrade-record.md)) arrived later under a
prefix of its own, and nothing named it. It fell to the catch-all phase, and an
incremental pass left it behind.

§2 said the check that made the rule safe was a verification that fails when
an object stops crossing. That check was looking at the wrong population. The
verification sample was drawn from the whole staging listing, catch-all keys
included, while an incremental pass carried only the named phases. So the
missing name produced no clean failure pointing at the copier. It produced a
false failure at the destination instead. The first sync after an upgraded
set's next backup asked the destination for the record, found it absent, and
marked a healthy destination Failed until the reconciling pass up to a day
later.

Two things change:

- **`format-upgrade/` is a named phase.** It sits beside the descriptor it
  qualifies, so a destination learns of a move before the objects written
  under it arrive. The record crosses on the sync after the set's next
  backup.
- **A pass is asked only about what it carries.** The sampler takes the pass's
  scope and leaves out what that scope does not carry, through the copier's
  own phase list (`Replication/StoreToStoreCopier`, `Replication/VerificationSampler`).
  A pass that skips samples as an incremental one does: a stray written since
  the last reconciliation is not at the destination either. This holds for
  any prefix, not only the ones this build names. A store a newer build has
  written to is still synced by this one, which reads it and never writes it,
  and may hold objects under prefixes nothing here knows.

§2's check is narrower for the second change, and still exists in the form it
needs. `Replication.Tests/CopierScopeTests` copies one object under every
prefix of specification 01 §2 this build writes, on an incremental pass, and
fails if any is left behind. A new prefix that is not named now fails that
test, not a customer's destination.

## Amendment 2 (2026-12) — what a pass with work costs at scale M

This amendment records a measurement. No decision changes.

§1 bounded a pass's peak memory by its largest phase rather than the
object count, and the consequences repeat it. Nothing measured that, or what
a pass with work lists, at scale M.
`PerformanceTests/SyncPassBenchmark` does now
([phase-0 §9](../phase-0-benchmarks.md#9-a-sync-pass-at-scale-ms-object-count-nfr-perf-016)).
It lays out scale M's object count under the namespace's own prefixes:
87 063 objects, 80 000 of them data blobs at a local destination's 64 MiB,
written by a thousand runs. A run after them adds 15 objects the destination
lacks, a hundredth of a per cent of the archive in data blobs. Over two
stores that answer from memory it runs both of the copier's entry points as
the fan-out calls them: a copy, for a destination with no retention rules,
and a convergence, for one with rules. It found five things:

- **A pass moves the delta.** A pass carrying it made 15 reads at the
  source and 15 puts at the destination, and asked neither store for an
  object's metadata.
- **A copy with work lists the archive once a side.** An incremental copy
  listed every object at both stores, 96 pages a side at a thousand keys a
  page, whether it carried the 15 or nothing. That is §1's design, and the
  alternatives below turned down the ways of listing only the delta. What is
  proportional to what changed is §3's skip, which lists nothing.
- **A convergence lists each side twice.** Its drop half reads both sides
  again after the push, phase by phase, the source because a converge lists
  it before it drops anything
  ([ADR-0029 Amendment 2](0029-pipeline-and-service-concurrency.md#amendment-2-2026-08-the-transfer-lanes-premise-and-the-set-gate)).
  An incremental convergence listed 192 and 187 pages, and held both sides'
  blob keys at once, 40.3 MiB. Every pass with work that a destination with
  retention rules is given costs that, and it misses NFR-PERF-016's "once per
  side" by one listing of each.
- **The largest phase is nearly the archive.** The destination's keys under
  `blobs/` are 82 000 of its 87 063, held while that phase is listed:
  15.5 MiB in a copy at scale M and 151.7 MiB at ten times. §1's bound holds
  as written, and at this shape it saves a sixteenth of the whole-archive set
  it replaced.
- **A reconciling pass lists the source once more for each half.** The
  catch-all phase lists the whole namespace, because "every key no named
  phase claims" is not a prefix, and sets aside every key a phase did name:
  88 pages each time at scale M. That is the waste the context above
  describes, kept for the one phase with no prefix of its own. A reconciling
  copy lists the source twice, and a reconciling convergence four times and
  the destination three.

Every figure grew ten times at ten times the archive. The times are the
copier's own work, 0.22 to 0.84 s at scale M, since the stores answer from
memory. On an object store each page is a request and a round trip: a copy
with work makes 187 of them at scale M and a convergence 379.

Neither second listing has a cheap way out, and neither is built. The
catch-all could list only the gaps between the named prefixes, resuming
after each named range. Object stores honour a resume point at the provider,
but the local store walks its whole tree for every listing and filters, so
there the gaps would cost a walk each. And a drop half has something new to
condemn only when the keep-set lost a key since the last convergence that
dropped all it condemned. The fingerprint (§6) cannot say that: it moves
with every publication, since the newest backup is kept, and moves the same
whether the keep-set grew or shrank. Leaving the drop half out would need
what the keep-set lost, not its fingerprint, and would be a decision about
the second guard of ADR-0029 Amendment 2.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)).**
> The first is built. Once the local store resumed a listing at the folder
> it resumes in, a sweep of the gaps cost it a request for each named range
> and no walk, so the catch-all resumes past each range. A reconciling pass
> lists the source in 105 pages at scale M where it took 184.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop)).**
> The second is built without the fingerprint. The push half meets every key
> the drop half could let go and notes the phases that hold one, so the drop
> half lists only those phases. The second guard is kept: in each phase it
> lists, the drop half still lists the source after the push. A convergence
> with nothing to drop lists the destination in 90 pages at scale M where it
> took 186.

## Amendment 3 (2026-12) — a pass reads both listings in step and holds no key set

Amendment 2 measured what a pass holds while it compares the two stores. A
copy held the destination's keys under its largest phase, 15.5 MiB at scale
M's object count, and a convergence's drop half held both sides' at once,
40.3 MiB. Each was ten times that at ten times the archive. A convergence
also listed the source twice, once for each half.

Every store lists in ordinal key order. `IObjectStore.ListAsync` states it,
the shared contract suite holds each provider to it, and the key grammar is
lowercase ASCII, in which every provider's order is the same. So neither side
need be gathered to answer the other:

- **A phase is answered by reading the two listings in step.** The push half
  walks the source's listing and reads the destination's beside it, only as
  far as the key in hand (`Replication/StoreToStoreCopier`). The drop half
  walks the destination's listing and confirms each key at the source the
  same way. What a pass keeps of either listing is the key it stands at.
- **The drop half reads the source only to confirm a key the policy drops.**
  The source's listing for a phase is opened at the first such key, so a
  phase in which the destination holds nothing to drop reads the destination
  alone. A convergence with nothing to drop lists the source once.
- **A listing read out of order errs the way the decisions above already
  chose.** A key asked of a listing that has read past it is answered as not
  listed. The push half then puts an object again, and the drop half keeps
  one it could have let go. Neither deletes an object the source does not
  list, which ADR-0034 §6 requires.
- **A store is read while it is written.** The push half puts, and the drop
  half deletes, while that store's listing of the phase is open. Every
  provider pages from where the last page ended. The local store reads its
  listing whole before it yields any of it. So a write behind the listing is
  not seen and one ahead of it may be, and neither ends the listing.

> **2026-12 ([ADR-0012 Amendment 10](0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time)).**
> The local store no longer reads its listing whole. It reads each folder when
> the listing reaches it, so a write into a folder it has not reached may be
> seen, as on a store that pages. The nothing held that this amendment
> measured was measured on stores that page. A local store held each listing
> for the pass until then: 33.3 MiB for a convergence between two of them at
> scale M's object count. It holds 8.2 MiB now, the names of the folders its
> walks are in.

ADR-0029 Amendment 2's second guard holds, and more tightly than before. The
source is read after the push, and each key is confirmed just before its
delete. Before, the drop half read the whole phase before any delete.

Measured on the same stores (phase-0 benchmarks §9), at scale M's object
count:

- Nothing is held: the live set while the source's data blobs are listed is
  0.0 MiB, where it was 15.5 for a copy and 40.3 for a convergence.
- An incremental convergence lists the source in 96 pages where it took 192,
  and a reconciling one in 184 where it took 368.
- The times are the copier's own work. An incremental copy took 0.35 to 0.46 s
  where it took 0.40 to 0.57. An incremental convergence took 0.26 to 0.28 s
  where it took 0.59 to 0.62.
- At ten times the archive nothing is held still. A convergence took 3.0 s
  where it took 7.3.

A convergence still lists the destination twice, once for its push and once
for its drop half. The catch-all sweep still lists the whole source.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)).**
> The catch-all sweep lists only what no named range holds, and one key of each
> range.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop)).**
> A convergence lists the destination again only for the phases in which its
> push half met a key to drop, so one with nothing to drop lists each store
> once.

## Amendment 4 (2026-12) — a reconciling pass's catch-all sweep lists only what no phase holds

Amendment 2 measured a reconciling pass listing the source once more for each
half. The catch-all phase listed the whole namespace, because "every key no
named phase claims" is not a prefix, and set aside every key a phase named:
88 pages at scale M's object count each time. Amendment 3 took the drop
half's second reading of the source away, but the sweep still listed the
whole source, and a convergence's drop half the whole destination.

Amendment 2 named the way out and why it was not taken. The sweep could list
only the gaps between the named prefixes, resuming after each named range,
but the local store walked its whole tree for every listing. It no longer
does: a local listing resumed after a key reads no folder wholly before it
([ADR-0012 Amendment 10](0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time)).

**Decision.** The catch-all sweep resumes past each range a named phase or a
staging prefix holds (`Replication/StoreToStoreCopier`).

- **It lists the whole namespace and stops at the first key a range holds.**
  It then resumes the listing after the end of that range: the range's prefix
  followed by `~`, a character above every one the key grammar admits. So
  `blobs/~` sorts after every key under `blobs/` and before every key after
  them. The phase that is one key, `repository-format`, is resumed after that
  key. `tombstones/` and `leases/` are passed over the same way, since no
  pass carries them.
- **So a range costs the sweep one entry and one listing request**, the entry
  that shows the range has begun. At scale M the sweep reads 8 entries in 9
  listings where it read 87 078 in 88 pages.
- **A resume point need not be a key**
  ([ADR-0012 Amendment 11](0012-storage-provider-contract.md#amendment-11-2026-12--a-listing-resumes-after-any-string-not-only-a-key)).
  `blobs/~` is no key. Every provider resumes strictly after the string it is
  given, in ordinal order, and the shared contract suite holds each to it.
- **A store that ignores the resume point** costs the sweep a reading of the
  keys before it again for each range, and the sweep still ends. It skips
  every key at or before where it resumed, and each resumption is further on
  than the last.
- **Each half reads the sweep as it reads a phase.** The push half sweeps the
  source and asks the destination about each key it finds, one at a time, as
  before. The drop half sweeps the destination and confirms each key it would
  drop in step with the same sweep of the source.

Measured on phase-0 §9's stores at scale M's object count, three runs of each
build back to back:

| A reconciling pass, nothing to carry | Source pages, before → after | Destination pages, before → after | Time, before → after |
|---|---:|---:|---:|
| Copy, stores that page | 184 → 105 | 95 → 95 | 0.32–0.36 → 0.17–0.22 s |
| Convergence, stores that page | 184 → 105 | 279 → 200 | 0.45–0.49 → 0.26 s |
| Copy, local stores | 174 156 → 87 086 entries | 87 078 → 87 078 | 2.71–2.90 → 1.91–2.17 s |
| Convergence, local stores | 174 156 → 87 086 entries | 261 234 → 174 164 | 4.66–5.07 → 3.14–3.47 s |

An incremental pass is unchanged, since it leaves the catch-all out. A
reconciling pass now lists each store as an incremental pass does, and adds a
request for each named range it passes over. A convergence still lists the
destination twice, once for each half.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop)).**
> Only where it has something to drop. A convergence lists the destination
> again only for the phases in which its push half met a key to drop. A
> reconciling one with nothing to drop lists the destination in 95 pages
> where it took 200, and no longer sweeps the destination's namespace.

**What it costs.** An account with a hierarchical namespace lists in another
order from the one the contract states. On such an account the sweep can pass
over a key under an unnamed prefix whose name continues a named prefix's with
`-` or `.` where the named one has `/`. ADR-0012 Amendment 11 states that
limit.

> **2026-12 ([ADR-0012 Amendment 12](0012-storage-provider-contract.md#amendment-12-2026-12--an-account-that-cannot-list-in-key-order-is-refused)).** Closed by refusal: the Azure provider refuses to list from an account with a hierarchical namespace, so the sweep never reads one.

**Built:** `Replication/StoreToStoreCopier`; `Replication.Tests/CopierCatchAllSweepTests`:

- a reconciling copy carries every key no phase claims, placed before the
  first range, between two ranges that share a folder, just past a range,
  beside the phase that is a key, and after the last;
- it carries no key under `tombstones/` or `leases/`;
- the sweep reads, at the source and at a convergence's destination, each
  unclaimed key and at most one key of each range;
- a convergence drops an unclaimed key its policy lets go, confirmed through
  the source's sweep;
- a copy from a store that ignores the resume point still carries every
  unclaimed key, and ends.

Against the sweep this replaced, the two that count what the sweep reads
failed, each having read every key at its store. `Replication.Tests/CopierListingCostTests`
holds that the whole-namespace listings come together, between the phases
before the catch-all and `snapshots/`.

## Amendment 5 (2026-12) — a convergence lists again only the phases where it found something to drop

Amendment 2 measured a convergence listing the destination twice, once for
its push and once for its drop half. Amendments 3 and 4 left that second
listing in place. Amendment 2 said why it had no cheap way out: the drop half
has something new to condemn only when the keep-set lost a key, and the
keep-set's fingerprint cannot say whether it did.

The pass need not ask the fingerprint, because it has just read the answer.
The drop half lets go only a key that the destination holds, the source lists
and the policy drops. The push half walks the source's listing of each phase
and reads the destination's listing beside it, so it passes every such key.

**Decision.** The push half asks the destination's listing about each key the
source lists and the policy drops, as it already asks about each key it keeps.
It notes each phase in which the destination holds such a key. The drop half
lists only the phases noted (`Replication/StoreToStoreCopier`).

- **The asking costs the push half little it was not already reading.** The
  keys come in the source's order, so the destination's listing is read no
  further than the key asked. The drop half used to read every key of a phase
  anyway. A phase whose last keys the policy drops is now read to its end in
  the push half, and not read again unless the destination holds one of them.
- **A convergence with nothing to drop lists each store once,** as a copy
  does. This is a convergence on any pass in which the keep-set lost nothing
  the destination still holds. Its drop half lists nothing, and that includes
  the catch-all sweep of the destination.
- **A convergence with something to drop lists again only the phases that
  hold it.** When the policy drops one snapshot record and no blob, the drop
  half lists `snapshots/` and nothing else. It used to list every phase,
  `blobs/` among them, and at scale M that phase is nearly the whole archive.
- **What the drop half condemns is unchanged, and so is the guard behind it.**
  For each phase it lists, it still lists the source after the push and
  confirms each key just before deleting it
  ([ADR-0029 Amendment 2](0029-pipeline-and-service-concurrency.md#amendment-2-2026-08-the-transfer-lanes-premise-and-the-set-gate)).
  What the push half saw decides only which phases are listed again. A key can
  become one to drop while the pass runs: the source comes to list it, or the
  destination comes to hold it, after the push half has passed it. This pass
  keeps that key and the next pass drops it, because the next pass's push half
  meets it. Keeping is the side
  [ADR-0034 §6](0034-hub-and-spoke-destinations.md#6-the-costs-accepted)
  errs to.
- **A refusal still names the same phase.** A refused delete holds back every
  phase beneath it. The log names the first phase beneath the refusal, as it
  did before, whether or not that phase has anything to drop.
- **The catch-all phase has no destination listing for the push half to read
  in step.** The push half asks about each unclaimed key the policy drops with
  a request of its own, as it already did for each unclaimed key it keeps.
  There are normally no unclaimed keys.

Measured on phase-0 §9's stores at scale M's object count, three runs of each
build back to back. The benchmark's keep-set keeps everything, so these are
the passes with nothing to drop:

| A convergence, nothing to drop | Destination, before → after | Time, before → after |
|---|---:|---:|
| Incremental, the delta to carry, stores that page | 186 → 90 pages | 0.30–0.33 → 0.18–0.21 s |
| Incremental, nothing to carry, stores that page | 191 → 95 pages | 0.25–0.28 → 0.15–0.17 s |
| Reconciling, nothing to carry, stores that page | 200 → 95 pages | 0.23–0.27 → 0.15–0.17 s |
| Incremental, the delta to carry, local stores | 174 141 in 17 → 87 063 in 8 listings | 2.75–2.83 → 1.83–2.07 s |
| Incremental, nothing to carry, local stores | 174 156 in 17 → 87 078 in 8 listings | 2.67–2.77 → 1.74–1.88 s |
| Reconciling, nothing to carry, local stores | 174 164 in 26 → 87 078 in 8 listings | 2.79–3.03 → 1.91–2.12 s |

At the source nothing changed: 96 pages for an incremental convergence and
105 for a reconciling one. A convergence on stores that page allocated
90.7 MiB where it allocated 133.4, and one between local stores 234 MiB where
it allocated 350. Each convergence row now lists exactly what the matching
copy lists. The live sets are unchanged: 0.0 MiB on stores that page and
8.2 MiB between local stores.

**Built:** `Replication/StoreToStoreCopier`; `Replication.Tests/CopierDropListingTests`:

- a convergence with work and nothing to drop lists each destination phase
  once, and a reconciling one does not sweep the destination's namespace;
- dropping one snapshot lists `snapshots/` again and `blobs/` once;
- a key the policy drops after every key it keeps is still let go, and so is
  one followed by a dropped key the destination lacks;
- a dropped key the destination lacks is nothing to drop;
- an unclaimed key the policy drops is still let go;
- a refusal names the phase beneath it, though that phase has nothing to drop.

Against the copier this replaced, four failed: each phase was listed twice, or
the destination's namespace was swept. `Replication.Tests/CopierCatchAllSweepTests`
now has its convergence drop an unclaimed key, so that the drop half has the
catch-all to sweep, and still holds that the sweep reads only what no phase
claims.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12-14 | Accepted (amended) | [Amendment 5](#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop): the push half asks the destination's listing about each key the policy drops and notes each phase in which the destination holds one, and the drop half lists only those phases; a convergence with nothing to drop lists each store once, as a copy does, at scale M's object count the destination in 90 pages with the delta where it took 186, and a reconciling one in 95 where it took 200 (`Replication/StoreToStoreCopier`; `Replication.Tests/CopierDropListingTests`) |
| 2026-12-14 | Accepted (amended, related) | [ADR-0012 Amendment 12](0012-storage-provider-contract.md#amendment-12-2026-12--an-account-that-cannot-list-in-key-order-is-refused): the Azure provider refuses to list from an account with a hierarchical namespace, so the limit Amendment 4 stated for the catch-all sweep is closed by refusal ([ADR-0093 Amendment 2](0093-an-azure-blob-destination.md#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name), `Storage.AzureBlob/AzureBlobObjectStore`) |
| 2026-12-14 | Accepted (amended) | [Amendment 4](#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds): the catch-all sweep resumes past each range a named phase or a staging prefix holds, at the prefix and `~`, so it reads one key of each range and what no range holds; a reconciling pass at scale M's object count lists the source in 105 pages where it took 184 and a convergence's destination in 200 where it took 279 (`Replication/StoreToStoreCopier`; `Replication.Tests/CopierCatchAllSweepTests`). On an account with a hierarchical namespace the sweep can pass over a key under an unnamed prefix ([ADR-0012 Amendment 11](0012-storage-provider-contract.md#amendment-11-2026-12--a-listing-resumes-after-any-string-not-only-a-key)) |
| 2026-12-14 | Accepted (amended, related) | [ADR-0012 Amendment 10](0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time): the nothing held that Amendment 3 measured was measured on stores that page; a local store held each listing whole until it listed as it walked, 33.3 MiB for a convergence between two at scale M's object count, and holds 8.2 MiB now (`Storage.Local/LocalFileSystemObjectStore`; `Storage.ContractTests/LocalStoreListingWalkTests`) |
| 2026-12-14 | Accepted (amended) | [Amendment 3](#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set): a phase is answered by reading the two stores' listings in step, so a pass holds no key set, and the drop half reads the source only to confirm a key it would drop; at scale M's object count a convergence's live set 40.3 → 0.0 MiB and its source listing 192 → 96 pages (`Replication/StoreToStoreCopier`; `Replication.Tests/CopierInStepListingTests`) |
| 2026-12-14 | Accepted (amended) | [Amendment 2](#amendment-2-2026-12--what-a-pass-with-work-costs-at-scale-m): a pass measured at scale M's object count, no decision changed. A pass moves the delta; a copy with work lists the archive once a side and a convergence twice; the largest phase is 94 % of the archive; and a reconciling pass lists the source once more for each half, its catch-all sweep listing the whole namespace (`PerformanceTests/SyncPassBenchmark`) |
| 2026-10 | Accepted (amended) | [Amendment 1](#amendment-1-2026-10--every-prefix-this-build-writes-is-named-and-a-pass-is-asked-only-about-what-it-carries): `format-upgrade/` is a named phase, and a pass's verification asks only about what the pass carries (`Replication/StoreToStoreCopier`, `Replication/VerificationSampler`, `Agent/FanOut`; `Replication.Tests/CopierScopeTests`, `Replication.Tests/VerificationSamplerTests`, `Hosts.Tests/FormatUpgradeTests`) |
| 2026-09 | Accepted | In response to the 2026-09 architecture review's R6. Built: `Replication/StoreToStoreCopier` lists per phase and takes a `CopyScope`, `Application/ReconciliationGate` decides, `Application/DestinationSyncStore` carries `keep_fingerprint` and stamps `last_reconciled_at`, `Agent/DestinationShipSink` records the sequence it published, and `Retention/DestinationConvergence` renders the keep and spare sets. Takes up the `baseline_snapshot_id` and `last_reconciled_at` that [ADR-0047](0047-backup-pool-and-priorities.md) decision 6 left to a later record |
