# ADR-0062 — The destination is the rollback witness

**Status:** Accepted
**Date:** 2026-09
**Requirements:** FR-DEST-018, NFR-SEC-005
**Related:** [ADR-0046](0046-direct-to-destination-publication.md), [ADR-0008](0008-index-generations-and-checkpoints.md), [ADR-0056](0056-incremental-reconciliation.md), [ADR-0058](0058-peer-write-adapter.md), [ADR-0061](0061-adopt-a-destinations-archives.md), [architecture 03 §6](../architecture/03-crypto.md#6-authentication-of-repository-state), [architecture 09 §4](../architecture/09-replication-and-peers.md#4-durability-policy)

**Built:** `Agent/FanOut` (the detector, the protection and the heal's trigger in the local-path pass and, since Amendment 1, in the peer push — for every set since Amendment 2), `Agent/ReplicationInitiator` (the inventory hook a push consults before it filters or drops anything), `Agent/ServiceRuntime` (`HealFromDestinationAsync`, over a local replica or a `PeerRetrievalObjectStore`; since Amendment 2 its staging arm and `CopyBackAsync`, the ordered if-absent copy bounded by the closure of the history the archive lacks), `Agent/PeerRetrievalObjectStore` (a read served one chunk at a time, since Amendment 2), `Repository.Index/ObservedHead` (`JournalHeadAsync`, `JournalHeadOf` over keys already in hand, and since [ADR-0008 Amendment 5](0008-index-generations-and-checkpoints.md#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks) `WitnessHeadAsync`, which counts the checkpoints the archive lacks), `Agent/CatalogueRebuild` (the rebuild in place); `Hosts.Tests/DirectoryRollbackTests`, `Hosts.Tests/PeerRollbackTests`, `Repository.Tests/ObservedHeadTests`.

---

## Context

The proof-obligation table has carried this row since it was written:

> **A whole state directory rolled back together is detected** — *falsified
> by:* restore state directory *and* metadata store from one older copy,
> leaving the destinations ahead — **Unproved** (NFR-SEC-005): the observed
> head is read from the repository the writer publishes into, and for a
> direct-ship set that plane is local, so a consistent rollback of the whole
> directory rolls back the witness with it. The destinations hold the newer
> index and nothing consults them.

Slice 3.2 built the rollback witness [ADR-0008](0008-index-generations-and-checkpoints.md)
implied: at archive open the service asks the repository how far this
writer had got — signed checkpoint watermarks, signed delta sequences,
journal keys — and moves the local sequence past it when local allocation
state turns out to be behind its own published history
(`Hosts.Tests/ObservedHeadAdoptionTests`). That closed the case of a lost
or rolled-back **sequence file**.

> **Note (2026-10, [ADR-0008 Amendment 1](0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).**
> Nothing writes a checkpoint, so the witness read at archive open is the
> delta sequences and the journal keys. The watermarks are read only if a
> checkpoint exists, and none does.

> **Note (2026-10, [ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md)).**
> No watermark is read now: a format-5 checkpoint carries deltas rather
> than watermarks, and the witness reads the sequence of every delta a load
> applies, carried or not, beside the journal keys.

> **Note (2026-11, [ADR-0008 Amendment 4](0008-index-generations-and-checkpoints.md#amendment-4-2026-11--the-witness-counts-the-number-a-checkpoint-drew)).**
> It counts the number each checkpoint drew too. A backup's checkpoint holds
> that number above every delta it carries until the writer's next run, and
> nothing else attested it.

It could not close the case of a whole
state directory restored from an older copy, because for a direct-ship set
([ADR-0046](0046-direct-to-destination-publication.md)) the archive's
metadata plane *is* the state directory: the catalogue, the sequence file,
the sync ledger and the metadata store roll back together, and the archive
then attests exactly what the rolled-back sequence file says. Every local
witness agrees with the rollback because every local witness was rolled
back with it.

The harm is concrete, and worse than a collision. A collision — the next
backup handing out sequence numbers the destination already holds — is
caught by the store's refusal of a colliding put, partway through a run,
as an I/O error. Before that run happens, though, the next **fan-out pass**
runs, and under a per-destination retention policy it computes the
destination's keep-set from the metadata it has (FR-GC-010). Rolled-back
metadata knows only the older history, so the keep-set is the older
history, and the pass converges the destination down to it — deleting the
newest backup from the only place that holds it, and reporting a clean
pass. The one copy that survived the rollback is destroyed by the machinery
that exists to keep destinations current.

One thing did not roll back: the destination. It holds every object the
writer published, and its journal keys carry the writer's sequence in the
clear (`journal/<writer>/<sequence>`, [repository format 08 §1](../../specifications/repository-format/08-journal.md)).
This record makes the destination the witness.

## Decision

### 1. The allocator is the detector

On every fan-out pass to a local-path destination, once the replica store
exists, the pass reads the highest journal sequence the destination attests
**for this writer** — `ObservedHead.JournalHeadAsync`, one prefix listing,
no reads, no credential — and offers it to the writer sequence's
`AdoptObservedHead`. That method only ever raises, and it answers `Adopted`
only when the attested head reaches the next number the writer would hand
out. Numbers are allocated before anything is written, so a destination
attesting a number this writer has not yet allocated is a rollback of the
allocation state and nothing else: not a destination ahead of a slow
sibling, not a run in flight, not a second device. The sequence moves past
the attested head, durably, before the pass does anything else.

Per writer, deliberately. Two devices writing one repository is a supported
shape ([ADR-0008](0008-index-generations-and-checkpoints.md)), and a
survey of *all* sequences at the destination — snapshot counters, other
writers' journals — would trip on the second device's ordinary progress.
The question is only ever "how far had **I** got, as far as this replica
knows", and the journal key answers it per writer by construction.

> **Amended 2026-12 ([ADR-0008 Amendment 5](0008-index-generations-and-checkpoints.md#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks)).**
> The journal key does not answer it alone. A state directory imaged between
> a run's delta and its checkpoint is behind by the checkpoint's number, and
> no journal key reaches it. A pass to a local path or an object store now
> also reads the cleartext prefix of each checkpoint the destination holds
> and the archive lacks, and counts this writer's number from it. Still per
> writer: another writer's checkpoint names that writer. A peer is still
> asked from its inventory's journal keys alone.

> **Amended 2026-12 ([ADR-0008 Amendment 6](0008-index-generations-and-checkpoints.md#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks)).**
> A peer is asked the same: the checkpoints its inventory names and the
> archive lacks are read for their prefixes over the retrieval session.

The detector runs before the reconciliation gate
([ADR-0056](0056-incremental-reconciliation.md)). The gate reads the sync
ledger, and the ledger rolled back with everything else; left to itself it
would answer "nothing to look at" from the rollback's own opinion of itself.

### 2. The detecting pass never deletes

A pass that has detected a rollback keeps everything at the destination:
no keep-set is computed, so no convergence runs and no spares are needed
— `StoreToStoreCopier.CopyAsync` never deletes; only `ConvergeAsync` does
— and the scope is forced to read through. The retention policy is simply
not applied on that pass. It is applied on the next one, over metadata the
heal below has made current, which is the order that makes it safe.

The pass raises a notice, `destination-ahead:<set>:<destination>`, that is
never auto-resolved — the posture of the destination-shortfall notice: the
next pass is quiet because the writer moved, not because the rollback did
not happen, and an operator whose machine was restored from an older image
should learn it from the product rather than from a collision. The notice
names the sequence the destination attests and the one local state said,
and says what was done. Log event 3773 carries the same fact.

### 3. A direct-ship set is healed in place, from the destination

For a direct-ship set the pass then makes the local state current again,
under the set gate, inside the same pass, in three steps that are each
idempotent and each safe to repeat after a failure:

1. **The destination's metadata is copied back** into the set's metadata
   store — the same if-absent copy archive adoption
   ([ADR-0061](0061-adopt-a-destinations-archives.md)) and the staging
   migration use. Every metadata key is append-only (`index/delta/<gen>/<id>`,
   `index/checkpoint/<gen>/<id>`, `journal/<writer>/<seq>`,
   `snapshots/<device>/<set>/<snapshot>`), so nothing newer can be
   overwritten by something older, and a copy interrupted halfway resumes.

   > **2026-12.** The copy puts eight objects of a phase at a time, each phase whole before the next ([ADR-0244 Amendment 2](0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-2-2026-12--a-copy-back-puts-eight-objects-of-a-phase-at-a-time)). What it copies, and in what order, is unchanged.
2. **The catalogue is rebuilt in place** over the runtime's live handle,
   reading the index plane and the metadata blobs from the replica. Every
   write the rebuild makes is an upsert or an insert-or-ignore, so it adds
   what is missing and disturbs nothing that is there — which is what lets
   it run without evicting the archive under a read path.
3. **The writer is moved past whatever the healed archive now attests**,
   through the same adoption archive open performs, so the index plane's
   watermarks count as well as the journal's.

   > **Note (2026-10, [ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md)).**
   > The index plane's delta sequences, carried in a checkpoint or not;
   > no checkpoint watermark is read.

**What triggers the heal is the metadata plane, not the allocator.** The
pass heals whenever the destination's journal head for this writer exceeds
the *local metadata store's*. The distinction matters for one case: a heal
that fails halfway. The sequence moved durably on the first pass and would
never detect again, so a retry keyed on detection would never happen;
keyed on the metadata still being behind, it happens on every pass until
the copy succeeds. A failed heal changes nothing at the destination,
records the pair as failed with the reason rather than as synced, and the
notice says what could not be copied back and that the next pass retries.

**The sequence moves before the copy.** If the machine dies between the
two, the next backup still cannot collide, and the next pass finds the
metadata still behind and copies again. The other order would leave a
window in which a healed catalogue sat beside an allocation state that was
about to hand out a number the destination holds.

### 4. What this does not do, stated

- **A staging set is protected and told, not healed.** Its archive lives
  outside the state directory, so a rollback of the state directory alone
  is the case slice 3.2 already handles at open. A machine restored whole
  — state directory and archives root together — is witnessed here the
  same way, and the detecting pass deletes nothing; but what the staging
  archive lacks is *content*, not metadata, and copying snapshot manifests
  back without the blobs they reference would produce an archive that
  lists history it cannot restore and a replication gate (FR-GC-009) that
  believes it holds that history. The notice therefore says the one thing
  that is true and unwelcome: the newer history is only at the
  destination, and the next converging pass will trim the destination to
  the staging archive's keep-set — restore or copy it aside first if it
  matters. A content copy-back is the same seam reversed and is the named
  follow-up if a staging set ever wants it.

  > **Amended 2026-09.** Built, as the same seam reversed: a staging set is
  > healed too — content and metadata, blobs before the manifests that
  > reference them, bounded by the closure of the snapshots the archive
  > lacks so that history staging shed on purpose never comes back. See
  > [Amendment 2](#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09).
  > The reason this bullet gave is what shaped the copy, and the
  > "next converging pass will trim" consequence is what it closes.
- **Peers are not asked.** The read is a journal listing over the replica,
  which a peer serves through the retrieval session
  ([peer-protocol 07](../../specifications/peer-protocol/07-retrieval.md)); the
  same head read over a `PeerRetrievalObjectStore` opened once per pass is
  the follow-up, and until it lands a set whose only destination is a peer
  is witnessed by nothing but the colliding-put refusal.

  > **Amended 2026-09.** Built, and not the way this bullet expected: a peer
  > is asked nothing, because it already answers. See
  > [Amendment 1](#amendment-1--the-peer-is-a-witness-too-from-the-inventory-it-already-declares-2026-09).
- **A rollback that reaches the only destination too is undetectable.** If
  the state directory and every destination are restored from one older
  image, nothing is ahead of anything, and there is no witness. That is
  not a limit of this design but of the question: a system restored
  consistently to an earlier point has not been rolled back from
  anything it still knows about.
- **Blob counters are not consulted**, for the reason
  [ADR-0008](0008-index-generations-and-checkpoints.md)'s witness already
  states: they sit inside sealed payloads, and a run interrupted after its
  blobs and before its delta is an unaccounted obligation the index reports
  as a gap. The colliding-put refusal remains the last line behind this
  witness as it was behind the first.

## Consequences

**Positive**

- Proof-obligation row 86 is proved, for local-path destinations: a
  direct-ship set whose state directory was restored from an image taken
  between two backups notices on the next pass, keeps the newest backup at
  the destination, and is current again before the next backup.
- The mechanism is a listing per pass and no cryptography: the journal key
  already carries the fact in the clear, which is why the witness costs
  nothing at the destination and nothing on the wire.
- The heal reuses three things that existed — the adoption copy, the
  restore-source rebuild, the open-time adoption — rather than adding a
  fourth way to make a catalogue.

**Negative**

- One more listing per fan-out pass per local-path destination, on the
  journal prefix alone. Bounded by the writer's history, not the repository.
- A rollback under a per-destination policy leaves the destination holding
  its keep-set *plus* whatever the rollback's older metadata still lists;
  the next pass converges it. One pass of slack, by design.
- ~~A staging set gets a warning where a direct-ship set gets a repair. The
  asymmetry is the archive's, not the witness's, and is written above
  rather than smoothed over.~~ Closed by [Amendment 2](#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09):
  both kinds of set are healed, each from what it is owed.
- A staging heal reads the destination's snapshots and walks their closure
  there — a survey and a mark over the replica, over the wire for a peer —
  before it copies a byte. It is a rare pass and the cost is stated rather
  than avoided, because the bound is what keeps a heal from undoing
  staging retirement.

## Alternatives considered

**A survey of every sequence at the destination** — the snapshot counter,
every writer's journal — compared with the local publication counter. It
would have fired on a second device's ordinary progress into a shared
repository, and it would have compared a number the rollback rolled back
with one it did not, which is a weaker test than "has this writer allocated
this number yet".

**Evict the archive and rebuild the catalogue at next open.** Simpler than
rebuilding in place, and wrong on timing: the pass holds the archive under
the set gate, a read path may hold a read catalogue, and the window between
eviction and reopen is a window in which the next backup could run against
a stale catalogue. The in-place rebuild is what the catalogue's own write
semantics already permit, and it is kept in one place with its two existing
callers so it cannot drift from them. Evict-and-reopen remains the fallback
if the projector ever stops being idempotent.

**A witness file at the destination** — a small record the writer stamps
with its head on every pass, read back before the next. It would have been
a new artefact, per destination, with its own integrity question (who
signs it, against what key a destination cannot hold), and it would have
told the pass nothing the journal keys do not already say. The keys are
the record; they were simply never read from this side.

**Refuse the pass rather than protect it.** Honest, and worse: the pass
that refuses leaves the destination one scheduled pass away from the same
convergence, with nothing healed. Protecting the pass and healing inside it
turns a refusal into a repair and leaves a notice where the refusal would
have left a log line.

## Amendment 1 — the peer is a witness too, from the inventory it already declares (2026-09)

§4 left a peer destination out and named a retrieval-session read as the
follow-up. Building it found a cheaper witness already on the wire: every
push opens by reading the peer's **complete** inventory — every key it holds
for the repository, journal keys included
([peer-protocol 03 §3.2](../../specifications/peer-protocol/03-replication.md)).
The journal head for this writer is a fold over that list
(`ObservedHead.JournalHeadOf`), so the peer is witnessed on every sync pass
with no second session and no read at all.

> **2026-12 ([ADR-0008 Amendment 6](0008-index-generations-and-checkpoints.md#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks)).**
> Not every number is in a journal key. Where the inventory names a
> checkpoint the archive lacks, its prefix is read over the retrieval
> session after the push, and a second session is dialled for that alone.

> **2026-12 ([ADR-0008 Amendment 7](0008-index-generations-and-checkpoints.md#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination)).**
> Once at that peer while the service holds the archive open: a later pass
> dials no session for a checkpoint whose prefix was read there.

What made it more than a listing was the order of events inside a push. The
retention instruction is decided **before** the inventory arrives: the
keep-set is computed from local — possibly rolled-back — metadata, filters
the push, and drives the drop half in the same session. A detector that ran
after the push would have watched the rolled-back keep-set act. So
`ReplicationInitiator.PushAndConvergeAsync` takes a hook invoked once, after
the inventory and before anything is filtered or dropped: `FanOut` offers
the attested head to the allocator exactly as decision 1 does for a local
path, and when it is adopted the hook withholds convergence for the whole
session — the push goes unfiltered, no instruction is sent, and the outcome
says so (`ConvergenceWithheld`). The granted collection run
([ADR-0055](0055-reclaim-authority.md) §6) reaches the peer through the same
push, so one hook protects both paths.

The harm on the peer path is not the local path's, and the drill that pins
it is shaped accordingly. A peer keeps what the source no longer lists
([ADR-0034 §6](0034-hub-and-spoke-destinations.md)), so a rolled-back
keep-set cannot condemn the newer history's *metadata* — only keys the
source lists can be dropped. What it can reach is a blob the older history
owns and the newer history shares: a direct-ship set lists its blobs
through the destinations themselves, so under a keep-newest policy the
granted convergence run would drop that blob at the peer while keeping the
manifests that point at it. And short of any deletion, the next backup
hands out sequences the peer already holds under different bytes: the push
skips a key the inventory declares, and the replica's journal silently
stops matching the source's. `Hosts.Tests/PeerRollbackTests` holds both —
three backups reverting to the first, so the third dedups against a blob
the rolled-back policy no longer keeps; and a third backup after the heal
whose every journal record is at the peer byte for byte.

The heal is decision 3's, over the retrieval session: keyed on the metadata
plane being behind the peer's attested head, `FanOut` dials
`PeerRetrievalClient`, wraps a `PeerRetrievalObjectStore`, and hands it to
`HealFromDestinationAsync` unchanged. A dial or protocol failure is a heal
failure — the pair recorded as failed with the reason, no success stamp, the
next pass retrying — and never a finding against the peer. A staging set is
protected and told, as at a local path; its notice says the peer keeps what
the staging archive no longer lists. *(Since [Amendment 2](#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09)
it is healed from the peer too, over the same session.)*

What stays out: `PeerShipStore` reads the same inventory at run open and is
left alone — detection belongs to the sync pass on both kinds of
destination, and a run is not the place to start healing. The last stated
limit stands: a rollback that reaches every destination too has no witness
anywhere.

## Amendment 2 — a staging set is healed too, bounded by the history it lacks (2026-09)

> **2026-12: withdrawn with the staging sets it served ([ADR-0233 Amendment 17](0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).** No set stages, so every heal is the direct-ship one of §4: the destination's metadata copied into the set's metadata store and the catalogue rebuilt from the destination. The bounded content copy, its closure walk and its notice are gone.

§4 left a staging set protected and told, and told it the one thing that
was true: the newer history was only at the destination, and the next
converging pass would trim the destination to the staging archive's
keep-set. That sentence described a deletion one pass away. The detecting
pass deletes nothing because the keep filter is set aside; the pass after
it computes the filter from an archive that still lacks the newer
snapshots, and convergence removes them from the only place that holds
them. The record's reason for not copying — manifests without their blobs
would produce an archive that lists history it cannot restore and a
replication gate (FR-GC-009) that believes it holds it — is not a reason
against a copy-back; it is the shape of one.

**Decisions.**

1. **The trigger is unchanged.** The destination's journal head for this
   writer above the staging archive's own, keyed on the metadata plane so
   a heal that failed is retried on every pass. Only the guard that
   excluded a staging set goes, at both call sites.
2. **Content and metadata together, blobs first, manifests last.**
   `ServiceRuntime.CopyBackAsync` lists the destination once and copies in
   publication order — the descriptor, the blobs admitted, the journal and
   index, everything else, the snapshot manifests — every put if-absent.
   An interrupted heal therefore never leaves a manifest in the archive
   without the blobs it references, and the gate stays honest at every
   point. The metadata-only copy a direct-ship set gets is the same routine
   with no blob admitted.
3. **Bounded by the history being brought back.** Staging retirement
   ([ADR-0034 §6](0034-hub-and-spoke-destinations.md)) sheds historic data
   blobs on purpose and keeps every metadata record, so a heal that copied
   back everything the destination holds would undo it on every pass. The
   staging arm surveys the destination's snapshots, takes the ones the
   archive does not list, walks their closure at the destination under the
   metadata key — the same `StagingMark` walk convergence uses — and admits
   exactly the data blobs that closure lives in, plus every metadata blob.
   A stray or historic blob at the destination does not come back. A
   destination snapshot that will not decode, or a closure that will not
   walk, fails the heal rather than narrowing it: the pass converges
   nothing, which is the protection, and the damage is the verifier's to
   name.
4. **The catalogue is rebuilt over the healed archive** and the writer
   moved past what it attests, as for a direct-ship set. What the rebuild
   reads is authenticated — every copied blob's footer under the metadata
   key, every manifest's signature — and a footer that fails is a finding,
   not a silent copy. Records are not opened here; the set's ordinary
   verification covers them on later passes.
5. **A peer heals over the retrieval session, one chunk at a time.** The
   same dial Amendment 1 made; and `PeerRetrievalObjectStore` now serves a
   read of any size as a stream that fetches the next chunk as the previous
   is consumed, so a blob copied back — or restored to a person — holds one
   chunk in memory and never the object (NFR-PERF-001). That was a limit
   restore already carried and this heal would have made worse.
6. **This is not the healing of [architecture 07 §6](../architecture/07-retention-and-gc.md#6-healing-from-replicas).**
   That section's rule — explicitly invoked, never a silent side effect of
   a verification pass — is about repairing damage a verifier found. A
   rollback heal repairs no damage: it is the fan-out pass making its own
   source of truth current again from a destination that is ahead,
   invoked by the detection, reported by a notice that is never withdrawn,
   and bounded by the closure of the history restored. 07 §6 now says so,
   and its doctrine stands.

**What stays out.** A rollback that reaches every destination too has no
witness anywhere, as before. A destination that holds *less* than the
archive is not a rollback and is the copier's ordinary work. And the heal
does not verify what it did not copy: a staging archive whose own blobs
rotted while it was rolled back is verification's to find.

**Held by** `Hosts.Tests/DirectoryRollbackTests` — the staging case as a
heal that converges right afterwards and restores the second backup; the
bound, with the destination kept wide and the first backup's data blobs
deleted from the rolled-back archive as a trim would have, still gone
after the heal while the newer closure is whole; and the ordering, a heal
that fails at a blob leaving no manifest behind and the next pass healing
— and `Hosts.Tests/PeerRollbackTests`, the same over the retrieval session
with a file longer than one chunk, byte for byte against the peer's copy.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Noted | [ADR-0244 Amendment 2](0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-2-2026-12--a-copy-back-puts-eight-objects-of-a-phase-at-a-time): §3 step 1's copy puts eight objects of a phase at a time, each phase whole before the next |
| 2026-12 | Amended (related) | [ADR-0233 Amendment 17](0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go): Amendment 2's staging heal is withdrawn, since no set stages; `Agent/ServiceRuntime` heals every set by copying the destination's metadata into its metadata store. |
| 2026-12 | Amended | [ADR-0008 Amendment 7](0008-index-generations-and-checkpoints.md#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination): a checkpoint's prefix is read once at each destination while the service holds the archive open, and a peer's pass dials no session for one already read there (`Repository.Index/CheckpointPrefixes`, `Agent/ArchiveHandle`, `Agent/FanOut`, `Hosts.Tests/PeerRollbackTests`, `Hosts.Tests/DirectoryRollbackTests`) |
| 2026-12 | Amended | [ADR-0008 Amendment 6](0008-index-generations-and-checkpoints.md#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks): a peer's witness counts, beside its journal keys, the number each of this writer's checkpoints drew where the inventory names the checkpoint and the archive lacks it, read over the retrieval session after the push (`Agent/FanOut`, `Hosts.Tests/PeerRollbackTests`) |
| 2026-12 | Amended | [ADR-0008 Amendment 5](0008-index-generations-and-checkpoints.md#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks): the witness at a local path or an object store counts, beside its journal keys, the number each of this writer's checkpoints drew where the destination holds the checkpoint and the archive does not, read from the checkpoint's cleartext prefix (`Repository.Index/ObservedHead`, `Agent/FanOut`, `Hosts.Tests/DirectoryRollbackTests`). A peer is witnessed from journal keys alone |
| 2026-09 | Amended | [Amendment 2](#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09): a staging set is healed too — its content and metadata copied back from the destination that is ahead, blobs before the manifests that reference them, bounded by the closure of the snapshots the archive lacks so that history staging retirement shed never returns; over the retrieval session for a peer, which `Agent/PeerRetrievalObjectStore` now serves one chunk at a time. `Agent/ServiceRuntime` (`CopyBackAsync`, the staging arm of `HealFromDestinationAsync`), `Agent/FanOut`; `Hosts.Tests/DirectoryRollbackTests` and `Hosts.Tests/PeerRollbackTests` are the drills |
| 2026-09 | Amended | [Amendment 1](#amendment-1--the-peer-is-a-witness-too-from-the-inventory-it-already-declares-2026-09): a peer destination is witnessed from the inventory every push already reads, before the push filters or drops anything. `Agent/ReplicationInitiator` takes the inventory hook and reports a withheld convergence; `Agent/FanOut` adopts, protects both the sync pass and the granted collection run, and heals a direct-ship set over the retrieval session; `Repository.Index/ObservedHead` folds the head from keys already in hand. `Hosts.Tests/PeerRollbackTests` is the drill, including the mixed-set convergence that would have dropped a shared blob |
| 2026-09 | Accepted | Built over four commits: the journal head on its own and the catalogue rebuild in one place (`Repository.Index/ObservedHead`, `Agent/CatalogueRebuild`); the detector, the protection and the notice in `Agent/FanOut`; the heal in `Agent/ServiceRuntime`; `Hosts.Tests/DirectoryRollbackTests` is the drill — a direct-ship set's state directory restored from a copy taken between two backups, the next pass noticing, deleting nothing, healing and running a third backup, plus the cry-wolf guard, the staging variant and a failed copy-back retried — with `Repository.Tests/ObservedHeadTests` on the primitive. `eng/recovery-drill.sh` green on the Release binaries |
