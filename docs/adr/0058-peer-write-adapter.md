# ADR-0058 — A direct-ship set ships to a peer over a session it holds open for the run

**Status:** Accepted
**Date:** 2026-09
**Requirements:** FR-DEST-013, FR-DEST-015, FR-REP-001, FR-VER-001
**Related:** [ADR-0034](0034-hub-and-spoke-destinations.md), [ADR-0041](0041-guided-restore-and-peer-retrieval.md), [ADR-0046](0046-direct-to-destination-publication.md), [ADR-0047](0047-backup-pool-and-priorities.md), [ADR-0055](0055-reclaim-authority.md), [ADR-0057](0057-resumable-object-transfer.md)

---

## Context

[ADR-0046](0046-direct-to-destination-publication.md) removed the local
staging copy: a set flagged `direct_ship` captures into its destinations and
keeps metadata alone on the machine being backed up. It shipped with one
stated tail, named in its own consequences and repeated in its last three
status rows — *peer destinations are not yet served by the sink*. Three lines
in `Agent/DestinationShipSink` enforced it, skipping any destination whose
kind was not `LocalPath` as `NotSupported`.

That tail cost more than it sounds. A destination that is skipped is a
destination that is not seeded, and a run with nothing seeded finds nowhere to
write and refuses. So a set whose only destination was a peer — a household
that keeps its backups at a friend's house and nowhere else, which is the
configuration the peer protocol was built for — could not capture at all. The
configuration boundary papered over it by forcing such a set to the staging
shape, which means keeping a whole second copy of the backup on the machine
the backup exists to survive.

The 2026-09 architecture review listed the peer write adapter among the items
genuinely still open under its R0. It is the last of them that direct-ship
itself depends on.

## Decision

### 1 The adapter is an object store over a live push session

`Agent/PeerShipStore` implements `IObjectStore` over one replication exchange
([peer-protocol 03](../../specifications/peer-protocol/03-replication.md)) held
open for the length of a run: the offer and the destination's inventory when
the run resolves its targets, one `ReplicationObject` and its chunks per put,
and the completion and its acknowledgement when the run closes its books.

The sink already fans out through `IObjectStore`, so this is the whole of the
integration: a peer becomes a shipment like any other, priority-ordered with
its siblings, dropped by the same rule, and recorded in the same ledger.

### 2 Live, because the alternative is the copy this record's parent removed

The obvious shape is to buffer the run's objects locally and push them
afterwards, which needs no session held open and reuses
`Agent/ReplicationInitiator` unchanged. It also reintroduces a local copy of
the backup — with a different name and a shorter life, but the same bytes on
the same disk — which is the thing ADR-0046 exists to remove. A set that ships
to a peer because it cannot afford a staging archive cannot afford a spool of
the same size either.

The cost is that a run holds an authenticated TLS session for its whole
duration, which for a large capture is hours. That is what the peer's own
listener is built to serve, and a session that dies is the destination's drop,
not the run's.

### 3 The inventory answers what is already there, before any read

`PutAsync` consults the inventory read at the session's start, plus whatever
this session has itself sent, and answers `AlreadyExists` without touching the
wire. This is the same diff the fan-out's push computes, arriving one object at
a time instead of all at once.

It is also what keeps the seeding probe free: a peer with a fresh replica holds
nothing, so nothing is asked of it beyond the objects themselves.

### 4 A ship session does not offer `partial-object-resume`

[ADR-0057](0057-resumable-object-transfer.md)'s resumption finishes an object
the source still holds. A direct-ship run holds none — its objects are sealed as
they are produced, and a run cut mid-blob seals a differently identified blob
the next time, because blob identity comes from the writer's sequence. A prefix
staged for this session could therefore never be finished.

Offering the feature anyway would have the destination keep those prefixes for
a week, charged against this peer's quota (ADR-0057 decision 6), waiting for a
second half that is never sent. So the ship session narrows what it offers, and
the destination stages nothing. The fan-out's own push is unaffected and still
resumes: it reads from a store that keeps its objects.

### 5 Reads travel a second session, and only when something asks

The replication exchange has no read in it. A peer shipment therefore answers
reads through `Agent/PeerRetrievalObjectStore` over a retrieval session
([07](../../specifications/peer-protocol/07-retrieval.md),
[ADR-0041](0041-guided-restore-and-peer-retrieval.md)) dialled the first time
bytes are actually wanted — and a key the opening inventory did not list is
answered absent without dialling at all, which is every probe a new
destination gets.

Listings go through retrieval rather than being synthesised from the inventory,
because a listing entry carries a length and an inventory page does not. A
listing whose lengths were all zero would be read by the copier and the sampler
as a replica full of empty objects, which is worse than answering nothing.

Outside a run the sink does not resolve peers at all. A peer shipment is a live
session rather than a directory, and dialling one per read would put a TLS
handshake behind a presence probe; a peer's replica is read back on the
restore-source path, which is what that path is for.

> **2026-11 ([ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)).** The sink still does not. A sync whose
> only whole source is a peer dials it once, over the retrieval session, and
> reads the blobs the sink lacks from it, never for the destination it seeds.

### 6 Every wire failure leaves the adapter as an `IOException`

The sink's drop rule — one destination's failure is that destination's, never
the run's, while a sibling remains — is written against the storage exceptions.
Rather than teach it a second vocabulary, the adapter translates: a refusal, a
severed connection, a session that desynchronised, all arrive at the sink as
the same kind of fault a full disk does, and are dropped, named and healed by
the same catch-up.

A peer that fails is also poisoned for the rest of the run. A half-written
frame leaves a stream nothing can be trusted to read, so later puts to that
destination fail immediately instead of desynchronising the exchange.

### 7 The acknowledgement is part of closing the books

`CompleteRunAsync` sends the completion, reads the acknowledgement, and holds
the two counts to agreement — the hard fault `Agent/ReplicationInitiator`
already makes of it. A destination that acknowledges fewer objects than it was
sent, without refusing, has either a bug or a desynchronised stream, and in
both cases the objects this run believes are there may not be. Such a peer is
recorded failed even though the run itself committed, because the ledger's
claim is about the replica and not about the capture.

> **2026-12 ([Amendment 1](#amendment-1-2026-12--a-run-that-ships-straight-to-a-peer-hears-its-refusals)).** Under
> [ADR-0233](0233-every-set-ships-straight-to-its-destinations.md) no set
> stages. When the peer is a set's only destination, a refusal found here
> means the run committed somewhere that does not hold it. The quota, the
> refusal a run is most likely to meet, now stops the run where it is sent.
> The rest is [Q33](../open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close).

> **2026-12: kept.** The maintainer closed [Q33](../open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close) as option (c), as
> built. A run whose only peer refuses at the close stands, and the ledger
> records the peer failed, as this decision says. Until the peer is healed
> it holds a backup the metadata copy names and the peer lacks.

### 8 A peer that holds the only copy is not claimed verified

This is the decision's uncomfortable half, and it is stated rather than
discovered later.

A destination challenge ([04](../../specifications/peer-protocol/04-verification.md))
is answered by the peer and judged against bytes this side reads for itself. A
direct-ship set whose only destination is this peer has no such bytes: the
sink can offer the metadata plane, which it keeps locally, and no content at
all. Sampling would then draw a population of small metadata objects, prove
them, and stamp the pair verified — reporting a proven replica while the part
a restore actually needs went unexamined.

That is exactly the emptiness the verification-independence work found in the
local-path path, arriving by a new road. So the pass challenges nothing in
that case, stamps nothing, and raises a durable notice saying that this
installation has no second copy to check the content against and does not
claim to have checked it. A set with a local-path sibling is unaffected: the
sink answers blob reads from the sibling, which is a genuinely independent
copy.

What would close it is the record-tag proof — opening sampled records read
back from the replica under the repository's own keys, which needs no second
copy — extended to reach a peer through the retrieval session. That is a
separate piece of work and is recorded as a gap rather than implied away.

> **Amended (2026-09): the gap is closed.** The read-back this paragraph
> nominated is built. A pass with no ground truth to challenge against now
> dials the retrieval session decision 5 already provides, opens a sample of
> the blobs the spoke declared holding, and authenticates a record inside each
> under the repository's own key — which the peer has never held, so no second
> copy is needed. The stamp is written from that; the notice is raised only
> when the peer will not serve the read-back at all. The sample is drawn from
> the spoke's own declaration and that is a closed loop rather than letting
> the examined party choose the questions: the declaration is also the push's
> diff, so a key omitted to avoid being asked about is a key the same session
> re-ships. Held by `Hosts.Tests/PeerReadBackVerificationTests`.

> **2026-12 ([Amendment 2](#amendment-2-2026-12--a-peer-holding-a-sets-only-copy-has-the-newest-backups-record-read-back)).** The
> read-back sampled blobs only, so the newest backup's own record, which
> FR-VER-002 puts in every sample, went unchecked at such a peer. It is now
> compared with the copy kept here.

> **Note (2026-09): the sealed data plane, and how far it reaches a peer.**
> The record-tag proof stops at the container on a write-only set, whose
> records are sealed to a key the service does not hold (FR-WOR-003). The
> **digest tier** proves those: the whole blob short of its locator is
> hashed at the destination and compared with the digest the writer signed
> into the index ([07 §2.2](../../specifications/repository-format/07-index.md)),
> which a rebuilt catalogue now keeps. The tier reads whole blobs and is
> budgeted per pass, and the ledger says which tier proved what (contract
> 1.32). Over a peer it runs through the same read-back — a whole-blob read
> over the retrieval session — which is correct and costs the peer's link
> the blob. Held at a local path by `Hosts.Tests/DirectShipVerificationTests`
> and at a peer by `Hosts.Tests/PeerReadBackVerificationTests`.

> **Amended 2026-09: the digest challenge will not be built as named.** The
> note above first ended by naming a *digest challenge* — a message in which
> the peer hashes its own copy and answers with the digest, sparing the link
> the blob — as the follow-up. Planning it found that it cannot be a proof.
> The source holds only the digest the writer signed, `SHA-256` over the
> sealed bytes, so it can verify nothing keyed to a nonce; the only answer it
> could check is the bare digest, and a bare digest is a **self-report**: a
> peer that computed it once at receipt and discarded the bytes answers it
> correctly for ever. That is exactly the property the keyed random-range
> challenge ([04 §2](../../specifications/peer-protocol/04-verification.md#2-the-challenge))
> exists to avoid, and the posture this record already takes at §8 — the
> examined party must not be the one supplying the evidence. The read-back
> is a proof because the bytes cross the wire. So the read-back stays the
> proof, and it now **rotates**: the sample walks the peer's declared
> inventory on the same cursor the local path walks its listing
> (`Replication/VerificationSampler`'s `Rotate`), with a peer's reservoir
> share, under a per-pass byte budget of its own
> (`Replication/ReplicaVerifier`'s `PeerDigestByteBudget`, 64 MiB), so a
> smaller budget adds up across passes instead of starving the same blobs.
> What *would* make a digest challenge sound is a commitment the source can
> open without the bytes — the covered-blob digest published as a **Merkle
> root** over fixed-size chunks, so the source can ask for random leaves
> with their authentication paths and verify them against the signed root.
> That is a change to what the index carries, and it is recorded as
> [ADR-0052](0052-relocatable-records-format-v3.md)'s open question 4 for
> the v3 window rather than built on the wire against the flat digest.

### 9 A peer-only set still *defaults* to staging

The capability and the default are different questions, and letting them
collapse into one another would be the quiet regression in this record.

For a set whose only destination is a peer, the staging archive buys three
things direct-ship gives up: a capture that does not wait on the link, a
transfer that resumes after the link dies inside an object (decision 4), and —
the one that matters most — an independent copy to check the replica's content
against, without which decision 8 says no pass can honestly call it verified.
A new peer-only set therefore still defaults to staging, exactly as before.

What changes is that the configuration boundary no longer *forces* it. A
machine with no room for a second copy of its own backups can flag the set
direct-ship and have it work, which it could not before. That is a choice with
three stated costs, and it is the person's to make rather than a default to
impose on them.

> **2026-12 ([Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer)).** There is a fourth, unstated: retention cannot
> walk such a set. Outside a run the sink reads no peer, so its folder trees
> are nowhere a retention pass reads, and every pass reports that the
> protected closure would not walk and lets nothing go. Q31 asks how it should.
>
> **2026-12.** Until Q31 is answered, the report says why beside what it
> failed on: the set ships straight to its destinations and names a peer and
> no local path, so its archive reads neither the peer nor a store beside it.

> **2026-12 ([ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)).** Q31 is answered as its option (a), specified and not yet built: such a set will keep its folder trees here and its retention will read them by location, so this cost goes once that is built.

> **2026-12 ([ADR-0232 Amendment 3](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here)).**
> Q31 is answered, and the fourth cost is gone from the pass here. A
> retention pass walks the folder trees such a set keeps on the machine, by
> location, and lets an expired backup go here. The peer keeps a whole copy
> until its keep-set reads by location too. A backup whose trees are at the
> peer alone still stops the pass, and the line now says so.
> The set's card says nothing yet.

> **2026-12 ([ADR-0232 Amendment 4](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-4-2026-12--a-peers-keep-set-reads-by-location)).**
> The peer's keep-set reads by location too, and the peer lets go of the
> snapshots its policy drops. It keeps every blob it was sent, since it drops
> only what this machine lists; whether the catalogue may vouch for a blob is
> [Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer).

> **2026-12 ([ADR-0232 Amendment 6](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-6-2026-12--the-catalogue-vouches-for-a-blob-at-a-peer)).**
> Q32 is answered as (a), and built: the catalogue vouches for each blob it
> places something in, so the peer lets go of the data only an expired backup
> held. A blob the catalogue knows nothing of stays.

> **2026-12 ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md), specified only).** Superseded. The owner
> decided that no set stages, so a new peer-only set is born direct-ship and
> a staging one is converted at upgrade. Of the costs above, verification
> and retention are already gone. A capture that waits on the link and a blob
> re-sent from its start remain. The capture with every destination away is
> answered by ADR-0233 §3 and §4: a scheduled run is skipped, and a
> destination offline too long is warned of on the console and by email.
>
> **2026-12 ([ADR-0233 Amendment 1](0233-every-set-ships-straight-to-its-destinations.md#amendment-1-2026-12--1-is-built)).** A new peer-only set is born
> direct-ship, and a save asking for staging is refused.

### 10 A peer deletes nothing through the store

`DeleteAsync` answers not-found. A replica shrinks when its owner instructs it
to, over the retention exchange
([06](../../specifications/peer-protocol/06-retention.md)) and within the floor
the peer agreed to — never as a side effect of a store call the peer cannot
refuse per object.

Answering rather than throwing is the load-bearing part: the sink's sweep
deletes through every destination in turn, and a throw would take the sweep
down. The truthful answer leaves the object listed, re-condemned on the next
pass, and carried out by the instruction that is entitled to carry it.

> **[ADR-0171 Amendment 7](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-7-2026-12--a-sinks-delete-is-sent-to-every-destination-at-once) (2026-12):**
> the sink now asks every destination at once rather than in turn. A throw
> still fails the delete, once every other destination has answered.

## Consequences

**Positive**

- A set can keep its backups at a paired peer and nowhere else, without a
  staging copy on the machine it is protecting. The shape the peer protocol
  was built for is now the shape the default storage mode supports.
- Peer and local-path destinations mix in one set and advance independently,
  which is ADR-0046's fan-out promise with one of the fans being a peer.
- ADR-0046's last stated tail is discharged: the configuration boundary stops
  *forcing* peer-only sets into staging, and a machine with no room for a
  second copy can choose otherwise.

**Negative**

- A run holds an authenticated session per peer destination for its whole
  length, and the peer holds the matching listener connection. A capture that
  runs for hours is a connection open for hours.
- A peer-only direct-ship set cannot be *challenge*-verified, by decision 8.
  Since that decision's 2026-09 amendment it is verified by read-back instead,
  which costs a dialled session and a few ranged reads per sampled blob on the
  verification cadence — more than a challenge, and the only proof such a set
  can have.
- Outside a run the sink cannot read a peer, so a catch-up copy that would
  source bytes from a peer has nothing to read. For a mixed set the local
  sibling answers; for a peer-only set there is nothing to catch up to.

  > **2026-11 ([ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)).** The local sibling answers only where it
  > holds the newest backup whole. A store beside a peer, a path that missed a
  > run, and a second peer were each sent snapshots without their blobs and
  > recorded in sync. A sync now reads such blobs from the whole peer.
- Reads during a run cost a second dialled session. It is opened lazily and
  most runs never open one.

## Alternatives considered

**Buffer the run, then push it.** Rejected in decision 2: it is a local copy of
the backup wearing a different name.

**One session per object.** A handshake, an offer and an inventory per object,
which for a capture with thousands of blobs is thousands of handshakes and
thousands of full inventories. The session is held open precisely so the
inventory is read once.

**Let the sink dial peers outside a run.** It would make a peer's replica
readable through the union everywhere, including for the catch-up copy and the
challenge — and the challenge would then compare a peer's replica against
itself, which is the vacuity decision 8 refuses to create. The readability is
real and wanted; the way to get it is the record-tag proof, not a read path
that quietly launders a replica into being its own witness.

**Carry writes on the retrieval session.** One session for both halves,
avoiding the second dial. The retrieval exchange is deliberately read-only —
its responder holds no write path and its grant role says so — and widening it
would put replication's authority behind a verb whose whole security argument
is that it has none.

## Amendment 1 (2026-12) — a run that ships straight to a peer hears its refusals

**Context.** A sync's push hears a peer's refusal when the peer sends it. It
records the refusal by its reason code (peer-protocol 02 §8) and raises the
notice that reason owes. A run that ships straight to the peer did none of
that. Decision 6 makes every wire failure an `IOException`, and the sink's
drop rule read only that.

- The ledger line lost the reason code.
- A peer that could not store was recorded failed, not unavailable.
- No notice was raised.
- The terms a peer narrowed were adopted without the notice peer-protocol 05
  §6 requires.

Worse, a quota is enforced when an object's header arrives, and decision 1's
session reads nothing until the run closes it. The run went on sending into a
refusal it had not read and reported a backup that ran. With the peer as the
set's only destination, nothing held that backup.

`Hosts.Tests/PeerQuotaTests` found all of this when it was moved to a set
that ships straight, as every set does under
[ADR-0233](0233-every-set-ships-straight-to-its-destinations.md).

**Decision.**

1. The ship session keeps the headroom the destination states with its
   inventory (05 §3.1). It does not send an object whose declared length
   exceeds what is left of it, less what the session has sent. It treats that
   as the destination would: a `terms_refused` refusal. The run drops the peer
   at that object, where the destination would have refused it. If no
   destination is left, the run fails before it commits. The stop is never
   sooner than the destination's: an object that fills the quota exactly is
   sent. 05 §3.1 is noted to say why this is not the early refusal it forbids.
2. A refusal that drops a peer from a run is judged as the push judges it,
   with one rule for both (`Agent/FanOut`):
   - a peer that cannot store is unavailable, retried under back-off, and
     raises no notice;
   - every other refusal is failed, with its reason code in the line;
   - a refusal on terms, a revoked peering, or a peer that will not prove
     itself raises the notice it always raised.
3. The ship session raises the narrowing notice when the peer's hello narrows
   the terms on record, as the push does.

**Consequences.**

- A set whose only destination is a peer with no room left fails its run.
  The run names the quota, and a notice tells the person who can raise it.
  The first run after the lender relents backs up.
- Whether a peer is reached by a run or by a sync, its refusals read the same
  in the ledger, in the notices and in status.

**What it does not do.** A refusal the stated headroom cannot foresee is
still read only when the run closes the exchange:

- another session of this source spending the same quota;
- a peer whose storage fails part way through.

Where that peer is the set's only destination, the run has already been
reported, and what the peer refused is held nowhere. Decision 7 accepted this
when a staging archive held every run. It is
[Q33](../open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close).

> **2026-12.** Q33 is closed as option (c), as built: the maintainer kept
> decision 7's behaviour for a set that ships straight, so the run stands
> and the peer is recorded failed. Nothing more is built for it.

**Built:** `Agent/PeerShipStore` keeps and spends the headroom and raises the
narrowing notice. `Agent/DestinationShipSink` judges a dropped peer's refusal.
`Agent/FanOut` holds the one rule for both paths.

The tests are in `Hosts.Tests/PeerQuotaTests`, which now ships straight:

- A run whose only destination is a peer stops at the quota. It is stopped
  either by the repository's descriptor or part way through, at the file.
  Either way the run fails, the ledger line names the quota and its code,
  and a notice is raised. The next run after the lender relents backs up.
- A peer that cannot store is unavailable and raises no notice.
- A narrowing is noticed.
- A ship session takes an object that fills the quota exactly and stops at
  the byte past it.

All four restated tests were red. Nine mutants were killed:

- the stop removed;
- the stop moved to equality;
- the headroom not spent;
- the headroom not read;
- the narrowing notice removed;
- the sink's judgement removed;
- storage trouble recorded as failure;
- the terms notice removed;
- the reason code dropped from the line.

## Amendment 2 (2026-12) — a peer holding a set's only copy has the newest backup's record read back

**Context.** A peer that holds a set's only copy of its content cannot be
challenged: a challenge is judged against bytes this side reads for itself,
and this side holds none of the content (§8). It is proved instead by
reading its blobs back over the retrieval session. A challenge always
carries the newest backup's own record, which FR-VER-002 puts in every
sample, but the read-back sampled blobs only. That record is the first thing
a restore of the newest recovery point opens.

`Hosts.Tests/DestinationVerificationTests`, moved to sets that ship
straight ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md)),
inverted the record's bytes at the peer. The next sync recorded the peer in
sync.

**Decision.** After the blobs, the read-back reads the newest backup's
record from the peer and compares it with the copy kept here. A set that
ships only to peers keeps every metadata object it ships
([ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)),
so the copy here is the ground truth a challenge would have used. A record
that differs fails the pass, as a failed blob does: the ledger row is failed
and the notice is the verification failure's. A record that matches proves
no file content, so it adds nothing to what the pass counts as proven.

**Built:** `Agent/FanOut`. The tests:

- `Hosts.Tests/DestinationVerificationTests`, which now ships straight. It
  was red: the peer's tampered record was in sync.
- `Hosts.Tests/PeerReadBackVerificationTests` passes unchanged.

Three mutants were killed: the record not checked, its failure dropped, and
the record compared with the peer's own copy. One survives: counting a
matching record as proven. It changes the outcome only for a pass whose
blobs proved nothing. That is a write-only set whose blobs carry no signed
digest, which only an older build writes, and no test stands one up.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-09 | Accepted | In response to the 2026-09 architecture review's R0, and the discharge of [ADR-0046](0046-direct-to-destination-publication.md)'s stated tail. Built: `Agent/PeerShipStore` is the adapter, `Agent/DestinationShipSink` admits peer destinations and closes their sessions when the run's books close, `Agent/BackupRunner` awaits that close, `Agent/FanOut` withholds the verification stamp from a pair with no independent copy, and `Agent/ServiceCommandHandler` stops refusing a direct-ship set for having a peer where a local path was demanded, while leaving the peer-only default at staging. Held by `Hosts.Tests/DirectShipPeerTests` and `Hosts.Tests/DirectShipTests` |
| 2026-09 | Amended (will not do) | The digest challenge named beside the digest tier is refused as a self-report the source cannot verify: a bare digest is precomputable by the examined party, and the source holds nothing it could key an answer to. The §8 read-back stays the proof and rotates through the peer's inventory on a cursor (`Replication/VerificationSampler`, `Agent/FanOut`) under `Replication/ReplicaVerifier`'s peer byte budget; a possession-proving digest challenge needs a Merkle-root commitment in the index, recorded as ADR-0052's open question 4 and built as [ADR-0065](0065-merkle-commitment-and-chunk-possession.md) — where the answer carries the leaf's **bytes** rather than a hash of them, which is what a destination cannot produce from a cache. Held by `Hosts.Tests/PeerReadBackVerificationTests` |
| 2026-09 | Noted | The digest tier (`Replication/ReplicaVerifier`, fed by `Repository.Catalogue/Catalogue`'s signed digests) proves a write-only set's sealed data plane at a destination; over a peer it rides the §8 read-back as a whole-blob read |
| 2026-09 | Amended (the proof arrives) | Amendment at §8: a set whose only destination is a peer is no longer unprovable. `Replication/ReplicaVerifier` gained `ProveSealedAsync`, the copy-free half of its own verification exposed on its own, and `Agent/FanOut` reaches it through the retrieval session when there is no ground truth to challenge against. The red that named the gap is the one worth remembering: every data blob at the peer rotted, a pass ran, and the destination was recorded in sync. `Hosts.Tests/PeerReadBackVerificationTests` holds it |
| 2026-11 | Amended (related) | [ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md): a sync whose only whole source is a peer reads that peer's blobs over the retrieval session, and a destination none can seed is left behind with nothing copied; §5's consequence that the local sibling answers holds only where the sibling is whole. |
| 2026-12 | Noted | [Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer) opened: retention cannot walk a direct-ship set that names a peer and no local path, since outside a run the sink reads no peer, so nothing is ever let go of; §9 noted with this fourth cost. |
| 2026-12 | Noted | Until [Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer) is answered, a retention pass over such a set says why it lets nothing go. `Retention/RetentionRunner`'s report says when the kept backups' closure would not walk, and `Agent/ServiceCommandHandler` names the set's shape and Q31 beside what the walk failed on, for that shape alone: a local path anywhere in the set, or a staged set, is walked and names no such cause. Held by `Hosts.Tests/DirectShipPeerTests`, `Hosts.Tests/RetentionWalkShapeTests` and `Retention.Tests/RetentionCycleTests`. Q31 stays open |
| 2026-12 | Noted | [ADR-0232 Amendment 3](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here): a retention pass over such a set walks the trees kept here by location (`Retention/RetentionRunner`, `Agent/KeptMetadataFirstStore`) and lets an expired backup go here; the line beside a walk that fails is §4's. The peer keeps a whole copy until its keep-set reads by location. |
| 2026-12 | Noted | [ADR-0232 Amendment 4](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-4-2026-12--a-peers-keep-set-reads-by-location): a peer of such a set lets go of the snapshots its policy drops, its keep-set read by location (`Retention/DestinationConvergence`, `Agent/FanOut`); it keeps every blob it was sent, which is [Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer). |
| 2026-12 | Noted | [Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer) answered as option (a) by [ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md), specified only: every direct-ship set that names no local path will keep its folder trees here, and retention will read them by location. §9's fourth cost stands until it is built. |
| 2026-12 | Superseded in part | §9 superseded by [ADR-0233](0233-every-set-ships-straight-to-its-destinations.md), specified only: no set stages, so a new peer-only set is born direct-ship and a staging set is converted at upgrade. |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--a-run-that-ships-straight-to-a-peer-hears-its-refusals): a run that ships straight to a peer stops at the headroom the peer stated, at the object the peer would refuse, so a peer-only run with no room left fails rather than reporting a backup nothing holds; a peer dropped from a run is recorded and noticed by its refusal's reason, as a sync's push records it; a narrowing is noticed at the run. Peer-protocol 05 §3.1 noted. A refusal the headroom cannot foresee is still read at the close, [Q33](../open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close); §7 noted. `Agent/PeerShipStore`, `Agent/DestinationShipSink`, `Agent/FanOut`; `Hosts.Tests/PeerQuotaTests` |
| 2026-12 | Amended | [Amendment 2](#amendment-2-2026-12--a-peer-holding-a-sets-only-copy-has-the-newest-backups-record-read-back): a peer holding a set's only copy of its content, proved by read-back, also has the newest backup's record compared with the copy kept here, as FR-VER-002 asks of every sample; a record that differs fails the pass, and one that matches counts as no proof of content. §8 noted. `Agent/FanOut`; `Hosts.Tests/DestinationVerificationTests` |
| 2026-12 | Noted | [Q34](../open-questions.md#q34--how-does-this-machine-count-what-a-peer-holding-a-sets-only-copy-is-owed) opened: a peer holding a set's only copy is counted owed the set's records, index and journal and no blob, because a sync's push sums what this machine lists and a set that ships straight lists no blob a peer alone holds. The figure says the peer holds everything it is owed, and understates how much. Pinned by `Hosts.Tests/PeerReplicationTests`, now shipping straight |
| 2026-12 | Noted | [Q33](../open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close) closed as option (c), as built: the maintainer kept §7's behaviour. A run whose only peer refuses at the close stands, and the ledger records the peer failed. §7 and Amendment 1 noted; nothing built |
| 2026-12 | Noted | [Q34](../open-questions.md#q34--how-does-this-machine-count-what-a-peer-holding-a-sets-only-copy-is-owed) closed by [ADR-0088 Amendment 2](0088-a-backups-percentage-is-what-it-has-backed-up.md#amendment-2-2026-12--how-far-behind-a-destination-is-is-the-files-not-backed-up-there): how far behind a destination is, is the newest backup's files it does not hold whole, which the ledger already counts for a peer holding a set's only copy as for any other. The bytes held of owed stay a detail, and for such a peer still count no blob |
| 2026-12 | Noted | [ADR-0171 Amendment 7](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-7-2026-12--a-sinks-delete-is-sent-to-every-destination-at-once): the ship sink asks every destination at once rather than in turn, so a peer is asked a delete beside the set's other destinations; a throw still fails the delete once every other has answered |
