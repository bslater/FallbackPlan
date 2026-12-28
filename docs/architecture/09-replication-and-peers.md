# 09 — Replication and peers

**Status:** draft · **Supersedes:** [original proposal](../review/2026-08-original-proposal.md) §8.3–8.4, §16.2 · **Resolves:** [H6](../review/2026-08-architecture-review.md#h6--independently-verified-trusts-the-destination-to-report-on-itself), [C5](../review/2026-08-architecture-review.md#c5--snapshot-commit-is-defined-so-that-one-offline-destination-stalls-all-protection)

**Built:** A transfer cut inside an object resumes where it stopped (§1.2, [ADR-0057](../adr/0057-resumable-object-transfer.md)). What a pass costs is bounded by what changed where nothing did, and a pass with work moves only the delta (§1.1, [ADR-0056](../adr/0056-incremental-reconciliation.md)): phase-scoped listings, a gate that skips a pair the last pass left level, and a reading-through that comes due on its own cadence; a pass with work still lists the archive, once a side for a copy and for a convergence with nothing to drop, a convergence listing again only the phases in which it met a key to drop ([Amendment 5](../adr/0056-incremental-reconciliation.md#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop)), measured at scale M's object count, and holds no key set, reading both stores' listings in step ([Amendment 3](../adr/0056-incremental-reconciliation.md#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set)), a local store holding only the names of the folders its listing is in ([ADR-0012 Amendment 10](../adr/0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time)), and a reading-through's catch-all sweep reading one key of each named range ([Amendment 4](../adr/0056-incremental-reconciliation.md#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)), and the puts of a phase sent eight at a time, each phase's all answered before the next is listed ([ADR-0244](../adr/0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md)), as a convergence's deletes are ([Amendment 1](../adr/0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-1-2026-12--a-convergence-deletes-eight-objects-of-a-phase-at-a-time)) ([Amendment 2](../adr/0056-incremental-reconciliation.md#amendment-2-2026-12--what-a-pass-with-work-costs-at-scale-m)). Identity, pairing and the session layer built and carried over a real TLS socket; the object exchange (§1) built for the whole-repository scope ([peer-protocol 03](../../specifications/peer-protocol/03-replication.md)); quotas and their distinct exhaustion reporting (§6) built ([peer-protocol 05](../../specifications/peer-protocol/05-quotas.md)); destination verification (§5) built ([peer-protocol 04](../../specifications/peer-protocol/04-verification.md)): every sync challenges a bounded sample with the newest snapshot always included, local-path replicas answer to direct read-back, which reads the records it proves blobs by eight at a time ([ADR-0245](../adr/0245-a-read-back-proves-eight-blobs-at-a-time.md)), full verification on demand sweeps eight blobs at a time ([ADR-0249](../adr/0249-a-verify-sweep-checks-eight-blobs-at-a-time.md)) and checks each blob's digest at its digest and every-record levels alike ([ADR-0250](../adr/0250-the-every-record-level-reads-each-blob-once-and-checks-its-digest.md)), and a failed proof is a durable finding, and for a direct-ship set the challenge's ground truth and the verifier's reads run **through the ship sink** against destination-held objects ([ADR-0046](../adr/0046-direct-to-destination-publication.md)); the direct write path of §4.1 is built (`direct_ship`, contract 1.23), serves peer destinations too since the write adapter of §4.2 ([ADR-0058](../adr/0058-peer-write-adapter.md)), and is every set's path since no set stages ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md)); a retention instruction is signed over the session it is sent in and required by any spoke holding the repository's reclaim key, never by a negotiated feature ([ADR-0059](../adr/0059-session-bound-deletion-authority.md)); and a rebuilt machine that has claimed its replica adopts it back under its original ids over the retrieval session, the owner inventory naming what it may adopt ([ADR-0061](../adr/0061-adopt-a-destinations-archives.md)); and a destination is the witness for a whole state directory rolled back — a local path by listing its journal head for this writer, a peer from the inventory every push already declares before it filters or drops anything — the sequence moved past it, nothing deleted there, and the set healed from it — its metadata and catalogue — over the retrieval session for a peer, one chunk at a time ([ADR-0062](../adr/0062-the-destination-is-the-rollback-witness.md) and its Amendment 1; its Amendment 2's staging heal is gone, [ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)); a write-only set's sealed data plane is proved at a destination by the digest tier, and the ledger says which tier proved what (contract 1.32); a peer is drilled on a cadence its source's operator states, under a byte cap ([ADR-0054 Amendment 3](../adr/0054-scheduled-restore-drills.md#amendment-3--a-peer-is-drilled-on-a-stated-cadence-and-under-a-byte-cap-2026-09)); and a push ends with the peer's signed replication receipt — what it committed and what it holds afterwards — verified by the commander, filed by both, and the one record on which the ledger counts a peer complete, as the peer's attestation and never as possession ([ADR-0064](../adr/0064-replication-receipts.md)); and a format-3 set's sealed blobs at a peer are proved by **one leaf** of the Merkle commitment its index publishes, checked against the signed root, instead of the blob crossing the wire — the leaf's bytes being what a cached path cannot supply ([ADR-0065](../adr/0065-merkle-commitment-and-chunk-possession.md), contract 1.34); and a local-path replica is re-read in full by the deep sweep, a circuit carried on every pass, with damage it finds repaired from a copy proven sound first — another local path, or a peer's replica over the retrieval session — and kept and held against the pair where none exists (§5.5, [ADR-0035 Amendment 1](../adr/0035-destination-fitness.md#amendment-1-2026-09--a-circuit-is-carried-to-its-end-and-damage-is-repaired)); each blob a sweep reads is bound to its key (§5.5, [ADR-0095](../adr/0095-the-staging-archive-heals.md)), and no staging archive is swept since no set stages ([ADR-0233 Amendment 14](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed)); a peer's replica is re-read the same way over the retrieval session, only on a cadence its source's operator states ([Amendment 2](../adr/0035-destination-fitness.md#amendment-2-2026-09--a-peer-is-swept-on-a-stated-cadence-and-what-is-found-there-is-held)), with what it finds replaced from a copy here that the peer takes only where its own keyless check finds its copy damaged, and held and named where it will not ([ADR-0100](../adr/0100-a-peer-replaces-what-its-own-check-finds-damaged.md)), and an S3-compatible store's likewise only on a stated cadence, over its API, with what it finds repaired by delete and put ([ADR-0091 Amendment 1](../adr/0091-an-s3-compatible-destination.md#amendment-1-2026-10--a-store-is-swept-on-a-stated-cadence-and-adopted-from)), and each destination's status row reports its circuit ([Amendment 3](../adr/0035-destination-fitness.md#amendment-3-2026-09--a-circuit-is-reported-where-the-status-is)); and damage that stands is traced to the snapshots and files that need it, which alone it degrades while it is all that is wrong with the pair (§5.6, [ADR-0076](../adr/0076-damage-is-traced-to-what-needs-it.md)); and the receipt's signed stamp is read, against this clock either side of the exchange, as how far this machine's clock stands from the peer's, which the set's next snapshot records ([ADR-0077](../adr/0077-observed-clock-skew.md)); and a direct-ship set's sync copies only from a source that holds the newest backup whole, a peer's replica read over the retrieval session where only a peer does, and copies nothing where none can be read ([ADR-0198](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)); any sync records a destination in sync only once it holds every blob a restore of the newest backup reads ([Amendment 2](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-2-2026-11--a-destination-is-in-sync-only-once-it-holds-the-newest-backup-whole)), and sends one it leaves short no record of that backup ([Amendment 3](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-3-2026-11--a-copy-that-leaves-a-destination-short-sends-it-no-record-of-that-backup)) — see [implementation status](../implementation-status.md). A backup is proven at each local path, store and peer it lands at, every blob it adds, a share a pass, and each destination's status says how far that has got; the blobs a proven backup needed are remembered past its deletion, and a restore's plan read through a destination says when its backup is not proven there (§5.3, [ADR-0199](../adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md) and its Amendments 1 to 6).

---

## 1. What replication moves

Peers exchange immutable repository objects — blobs, manifests, snapshots, and index generations. They never reconcile live folders, and there is no notion of a single "current" global file state. This is the distinction from a file synchroniser set out in [`00-overview.md` §5.2](00-overview.md#52-peer-synchronisation-protocols).

Scope note ([ADR-0046](../adr/0046-direct-to-destination-publication.md)):
this peer exchange is the write path for **staging sets'** peer destinations
and the catch-up path generally. A **direct-ship** set's captures write
through the ship sink (§4.1), which does not yet serve peer destinations —
a peer on a direct-ship set is a stated `NotSupported` in the sync ledger,
never a silent skip, until the peer write adapter lands.

> **2026-09 ([ADR-0058](../adr/0058-peer-write-adapter.md)).** It has landed:
> the ship sink serves a peer through a session it holds open for the run,
> so a direct-ship set's captures write to its peers too. A set whose only
> destinations are peers still defaults to staging
> ([ADR-0058](../adr/0058-peer-write-adapter.md) §9).
>
> **2026-12 ([ADR-0233 Amendment 1](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-1-2026-12--1-is-built)).** No longer: every new
> set is born direct-ship, a peer-only one too.
>
> **2026-12 ([ADR-0233 Amendment 3](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-3-2026-12--2s-conversion-is-built)).** And a staging set made
> before is converted: the service makes it direct-ship as it starts and at
> each pass, its staging archive staying as a seed source.

> **2026-11 ([ADR-0196](../adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md)).** A direct-ship set
> whose only destinations are object stores writes through them as it goes,
> and keeps no data on the machine. Beside a local path or a peer, a store is
> still filled by the sync after the run.

> **2026-11 ([ADR-0196 Amendment 6](../adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path)).** Beside a local
> path the run also sends each blob it lands there on to the store as it goes,
> never waiting on it: the store's write-behind. The snapshot is still the
> sync's, so the store is behind until the sync after the run.

> **2026-11 ([ADR-0196 Amendment 8](../adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-8-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-peer-from-a-copy-kept-here)).** Beside a peer
> alone the run does the same, reading each blob back from a copy it keeps in
> a bounded room under the state directory until the store has it. A blob
> that finds the room full is the sync's, read from the peer.

> **2026-12 ([ADR-0232 Amendment 2](../adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-2-2026-12--1-and-2-are-built)).** A direct-ship set
> that names no local path, a peer among its destinations or not, keeps a copy
> of each metadata blob it ships on the machine, and each folder tree a run
> reads from a peer once it verifies. Its data stays at the destinations.

Exchange sequence:

1. repository identity and compatible format capabilities;
2. authorised snapshot scopes;
3. generation summaries and compact object-set filters;
4. missing snapshot declarations;
5. missing index generations;
6. missing blobs or blob ranges;
7. verification receipts.

Steps 3–6 are ordered so the cheapest discovery happens first: a filter exchange establishes most of what is missing without enumerating anything.

**Built so far (peer-protocol 03, first slice).** The exchange runs for the widest scope — the source offers a whole repository, the destination declares the object keys it holds as an explicit inventory, and the source streams the rest, each object committed whole under a create-if-absent write so a re-run resumes with no checkpoint. Three decisions this section left open were settled there rather than in the architecture, because they are encoding and placement, not behaviour: the destination keeps each source's replica in a store it names locally by repository id (a storage path never crosses the wire, §3); an object commits atomically, so resumption is a property of the exchange rather than a negotiated position; and step 3's compact object-set filter is an *optional negotiated feature* layered over the explicit inventory, so a v1 implementation is complete without it. Snapshot scoping (steps 2, 4, 5) and the filter are a later slice; quotas (§6) are built per [peer-protocol 05](../../specifications/peer-protocol/05-quotas.md); verification (§5) follows.

### 1.1 What a pass costs

A pass is a diff, and until [ADR-0056](../adr/0056-incremental-reconciliation.md)
it re-derived the diff from scratch every time: the source's whole namespace
listed once per dependency phase, the destination's whole inventory held in
memory beside it. That cost the archive's object count multiplied by the number
of dependency classes, whether or not anything had changed, which on the poll
cadence is the wrong constant to be multiplying by anything.

Three rules now bound it, and the order matters because each one only makes
sense given the one before:

1. **A phase lists under its own prefix.** A dependency phase *is* a prefix,
   and both stores list in key order, so a phase is answered by reading the
   two listings in step — a pass holds no key set of either store
   ([ADR-0056 Amendment 3](../adr/0056-incremental-reconciliation.md#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set)).
2. **A pass decides before it reads.** The sync ledger records the publication
   sequence a destination provably holds and when its inventory was last read
   through. A pair with nothing published since, an unmoved keep-set and an
   unexpired reading-through is answered from those records: the pass carries
   nothing and lists nothing.
3. **A reading-through comes due.** The watermark describes what the *source*
   published and can say nothing about what the destination still holds, so
   the skip has a shelf life — a day — after which both inventories are read
   through whether or not anything has happened.

Rule 3 is the one that keeps rule 2 honest, and it is not alone: destination
verification (§5) reads bytes at the destination on its own cadence and the
scheduled drill ([ADR-0054](../adr/0054-scheduled-restore-drills.md)) restores
a file from it. A pair that fails either stops claiming to be level, and a pair
that is not level is never skipped.

What the rules leave is measured ([phase-0 §9](../phase-0-benchmarks.md#9-a-sync-pass-at-scale-ms-object-count-nfr-perf-016)).
At scale M's object count, 87 063 objects, a pass with work reads and puts
only what it carries. A copy lists every object once a side to find it: 96
pages a side at a thousand keys a page, whether it carries one run's 15
objects or none. A convergence, which a destination with retention rules is
given, lists the destination again for its drop half (§4) only in the phases
in which its push half met a key the policy drops, and the source only as far
as each key it would drop. One with nothing to drop lists each store once, as a
copy does ([ADR-0056 Amendment 5](../adr/0056-incremental-reconciliation.md#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop)). A
reading-through lists each store as an incremental pass does, and makes a
request more for each range a phase names: its catch-all sweep has no prefix,
so it lists the whole namespace and resumes past each named range at that
range's first key ([ADR-0056 Amendment 4](../adr/0056-incremental-reconciliation.md#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)), 105 source
pages at scale M where it took 184. The pass holds nothing of
either store: 0.0 MiB on stores that page, where holding the largest phase,
`blobs/`, would be 94 % of the archive's keys. A local store holds the names
of the folders its listing is in, the most being the shard folders under the
data blobs: 8.2 MiB for a convergence between two local stores, where it held
33.3 while each listing was read whole before its first entry
([ADR-0012 Amendment 10](../adr/0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time)). Only rule 2's skip costs nothing that grows with the archive.

What a pass carries, it puts eight objects of a phase at a time
([ADR-0244](../adr/0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md)),
holding no more than the largest blob's 512 MiB of listed bytes at once. So a
phase costs a round trip for every eight objects rather than for each one:
through a 30 ms round trip, 64 objects in 380 to 413 ms where they took 2 189
to 2 224. The phases still go one after another, each one's puts answered
before the next is listed, so a snapshot arrives only after everything it
references. A pass that stops inside a phase may leave gaps among that
phase's objects rather than a prefix of them, and the next pass fills them.
A convergence's drop half deletes the same way, eight of a phase at a time
in reverse phase order, each phase's deletes answered before the next phase
down is listed, so a refused delete still holds back every phase beneath it
([ADR-0244 Amendment 1](../adr/0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-1-2026-12--a-convergence-deletes-eight-objects-of-a-phase-at-a-time)):
64 objects let go in 449 to 498 ms where they took 2 253 to 2 286. A
copy-back, which heals a set's metadata store from a destination and adopts
an archive, keeps the same order and puts the same way
([ADR-0244 Amendment 2](../adr/0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md#amendment-2-2026-12--a-copy-back-puts-eight-objects-of-a-phase-at-a-time)):
64 objects in 326 to 341 ms where they took 2 082 to 2 109.

### 1.2 What an interruption costs

A cut transfer costs its tail, not the object
([ADR-0057](../adr/0057-resumable-object-transfer.md)). The destination stages
an incoming object outside its replica store, keyed by the object it belongs
to; if the link dies the bytes stay, and on the next session the destination
declares what it part holds along with a digest of exactly those bytes.

The **source** decides whether to begin there. It hashes its own prefix of the
same object and compares; on a match it sends the remainder, and on any
disagreement it sends the object whole. The destination cannot make that check
itself — it holds no repository keys, and a store key is a keyed rendering of
an identifier rather than of the bytes — so the side that has the object is
the side that decides, and a peer cannot talk a source into skipping bytes it
has not proved it holds.

Everything §1's atomicity rests on is unchanged: the destination still commits
whole or not at all, under a create-if-absent write, and staged bytes are in no
store, answer no read, appear in no inventory and cannot satisfy a possession
challenge (§5). They are counted against the peer's quota, because they are
real disk it is costing its host, and swept when nothing can resume them.

A local-path destination has none of this and needs none: a copy cut there
re-reads local disk, where the restart costs seconds.

## 2. Transport

Specified in [`specifications/peer-protocol/02`](../../specifications/peer-protocol/02-session.md).

Direct QUIC or TLS · mutually authenticated peer identity · relay fallback where the relay cannot decrypt · restart from verified ranges · dynamic concurrency · bandwidth schedules · source selection across multiple replicas · end-to-end content verification · optional local-network preference · fairness between backup sets.

Fairness matters more than it sounds: without it, one large backup set starves every other set on the same link indefinitely, and the user sees a set that has simply stopped making progress with no explanation.

**TLS carries the session; it does not establish who is on it.** Both sides present a certificate generated for that connection and discarded with it, and neither makes a trust decision about it. Identity is proved inside the protocol, by each side signing a transcript that binds its pinned Ed25519 key to the certificates this connection actually used — so a man in the middle, who must terminate TLS with certificates of its own, cannot produce or relay a proof that verifies. The original design put this in the transport with RFC 7250 raw public keys; that is unreachable on the platform, and [ADR-0030 Amendment 1](../adr/0030-peer-identity-and-pairing.md#amendment-1-2026-08--authentication-moves-out-of-tls) records the move and why the guarantee survives it.

A consequence worth stating where an architect will look for it: **a completed handshake is not an authenticated peer**, and the session's states are named so that no code can quietly assume otherwise ([02 §2](../../specifications/peer-protocol/02-session.md#2-session-states)).

The converse holds as well: **a handshake that does not complete is a transport failure and nothing more.** Since no trust decision rides on the handshake, its failure cannot mean the peer was refused. Each end raises it as an I/O failure that says the handshake did not complete, naming the platform's own reason, whatever that platform's TLS stack called it. So a dialler names the peer unreachable, and a listener ends that one connection, logs why, and stops cleanly later.

**A handshake that never ends is the same failure.** An address can accept a connection and never answer. Each step of establishment, the dial with its TLS, the TLS accept, the authenticated hello and a listener's wait for the opening frame, is given up after thirty seconds as an I/O failure naming the deadline ([02 §4.1](../../specifications/peer-protocol/02-session.md#41-establishment-deadline), [ADR-0225](../adr/0225-a-peer-connection-not-established-within-thirty-seconds-is-not-reachable.md)). Without it a sync to such an address waited until the service stopped, its pair's later syncs folded into it and its row still saying what it last said.

**A listener holds a bounded number of connections it has not established.** At most sixty-four, and eight from one source; an arrival past either is closed before TLS, and its dialler reads the peer not reachable ([ADR-0225 Amendment 1](../adr/0225-a-peer-connection-not-established-within-thirty-seconds-is-not-reachable.md#amendment-1-2026-12--a-listener-holds-at-most-sixty-four-connections-not-yet-established-eight-from-one-source)). A party that never authenticates holds a bounded share of the listener and nothing of the rest of the service.

### 2.1 Version skew

Paired peers may run different agent versions. The protocol negotiates a common feature set at connection time; a peer that cannot satisfy the other's **required** features refuses the connection with a clear reason rather than proceeding into an undefined state mid-transfer (NFR-COMP-006).

Repository format compatibility is negotiated separately from protocol compatibility, because they version independently ([ADR-0014](../adr/0014-format-versioning-and-stability.md)).

## 3. Pairing

Specified in [`specifications/peer-protocol/01`](../../specifications/peer-protocol/01-identity-and-pairing.md); the decisions behind it in [ADR-0030](../adr/0030-peer-identity-and-pairing.md). The properties this section fixes are the ones that specification is written to satisfy:

- Both sides see the same short authentication string — six base32 characters, per [01 §2.3](../../specifications/peer-protocol/01-identity-and-pairing.md) — and both must approve. An earlier draft specified words from a wordlist and shipped no wordlist; the characters say what they mean and need nothing carried.
- Identity is pinned on approval; a changed identity is a hard failure requiring explicit re-approval, not a prompt that can be clicked through.
- Direct connection is negotiated first; relay is a fallback and is reported as such.
- The **destination** sets quota, storage path, schedule window, and retention floor. These are its terms: a source may operate under narrower ones of its own choosing and can never ask for more generous. The storage path is deliberately not on the wire at all — a source that knew it would be a source that could name it.
- A source never receives unrestricted filesystem access to a destination — it speaks the repository protocol ([`05-storage-providers.md` §4.2](05-storage-providers.md#42-fallbackplan-peer)).
- A destination cannot read source content. Holding blobs conveys no ability to decrypt them.
- **The direction of storage is part of what is approved.** The ceremony's offer proposes which side stores for which — one way, the other, or both — and the acceptance confirms it inside the authenticated transcript, so the two grants cannot disagree about who lends the disk ([ADR-0030 Amendment 2](../adr/0030-peer-identity-and-pairing.md#amendment-2-2026-08--the-pairing-lifecycle-completes-roles-on-the-wire-endings-announced-terms-enforced)).

That pair of properties above — protocol-only access, ciphertext-only holding — is what makes "back up to a friend's computer" a reasonable thing to ask of a friend. Neither party has to trust the other with anything.

### 3.1 Ending a peering

Either side may end a peering unilaterally, at any time, for any reason — revocation is a local act and no protocol round-trip is ever a precondition for it ([peer-protocol 01 §3](../../specifications/peer-protocol/01-identity-and-pairing.md)). What the ending must not be is *silent*. The ender sends a best-effort **termination notice** when the peer is reachable (feature-gated, so an older peer is simply not sent what it cannot parse); a peer that was unreachable learns the same thing from the `Revoked` refusal at its next dial. Both paths produce a **durable notice** the user sees until acknowledged: the hub that lost a destination is told to reconfigure the sets that counted on it, and the spoke left holding a departed hub's ciphertext is told the data is now its own to evict, after a stated grace period. Eviction is the storing side's own decision on its own timetable — the notice creates awareness, never an obligation.

## 4. Durability policy

A backup set declares one or more named destinations, and its policy is evaluated over per-destination replication state ([`04-concurrency-and-publication.md` §6](04-concurrency-and-publication.md#6-commit-versus-replication), [ADR-0034](../adr/0034-hub-and-spoke-destinations.md)). **None of the destinations has to be local.** For a staging set, publication lands in the set's staging archive on the hub — that is what makes its capture unconditional — but staging is a cache the hub manages, not a destination a policy may count. For a direct-ship set (§4.1) publication lands at the destinations themselves, and "captured" means committed to at least one:

```text
Snapshot captured when:
  - staging set:     committed to the set's staging archive
  - direct-ship set: committed to at least one destination

Snapshot protected when:
  - at least one destination outside the source's failure domain: durable

Snapshot policy-compliant when:
  - every destination the set's policy requires: durable

Snapshot healthy when:
  - a local-path destination: verified within 7 days,  and
  - a peer destination:       verified within 30 days, and
  - an s3 destination:        verified within 7 days, as a local path is
  - an azure-blob destination: verified within 7 days, as a local path is
  - another cloud destination: durable within 24 hours (reserved; not served)
```

> **2026-12 ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md#1-no-set-stages)).** No set stages, so the
> staging row no longer applies: every snapshot is captured once it is
> committed to at least one destination. The staging archive an older build
> left is read as a seed until it is retired, and counts for no policy.

An `s3` or `azure-blob` destination is read back by the hub at every sync, as
a local path is, so it is held to the local bound
([ADR-0091](../adr/0091-an-s3-compatible-destination.md),
[ADR-0093](../adr/0093-an-azure-blob-destination.md)).

The verification bounds are no longer an illustration. They are the values the
status derivation compares each destination's proof against
([ADR-0035 §7](../adr/0035-destination-fitness.md)), and the local bound is
chosen against the deep sweep's weekly default cadence rather than in the
abstract — a bound shorter than the cadence meant to satisfy it would be
permanently unmet.

Passing the bound produces a **warning and no change of state**. An old proof
is still a proof, and demoting a set over its age would say the data is at risk
when what is true is that nobody has looked lately. The warning is worth
reading because it fires only where nothing else is already complaining: an
unproven, sequence-stale or knowingly-unprovable destination each earns its own
line naming that situation. It is checked for every destination, including
those inside the source's failure domain that can never earn `protected` — a
local path's proof is what licenses reclaiming a last copy (per-destination
convergence; the staging trim did for staging sets until ADR-0233 removed it), so an
overdue proof there quietly stops space being reclaimed.

Two other fitness facts join the policy at the same place, on the same terms —
reported, never enforced by refusing a configuration
([ADR-0035](../adr/0035-destination-fitness.md)):

- **Admission.** A destination's declared address is checked for the defects
  findable without touching the world, and can be probed on demand to confirm
  it would accept a backup before one has ever been sent there.
- **Capacity.** A quota-bound peer reports its remaining headroom, and a source
  warns below a tenth of the loan. A local copy does not begin when the
  destination volume is under the floor the hub leaves for the machine that
  owns it.

For a staging set, because commit is to staging and replication is per destination, a destination that is offline delays *policy compliance* without blocking *capture*; the status display can say "captured, waiting on the offsite copy" — a true statement the original design could not make, because it would have had no snapshot to report at all. For a direct-ship set one offline destination still does not block a run — the run writes to the reachable ones and catch-up heals the rest — but with **no** reachable in-scope destination the capture refuses as a stated recoverable failure: [ADR-0046 §4](../adr/0046-direct-to-destination-publication.md) consciously gives up capture-unconditionally in exchange for holding no local copy.

> **2026-12 ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md#1-no-set-stages), [Amendment 2](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-2-2026-12--3-is-built)).** No set stages, so every set takes the direct-ship path here. A scheduled run that can reach none of its destinations is skipped, not failed: it reads nothing from the source, raises no failure, and the next scheduled time tries again. A person's run is still refused.

`protected` deliberately requires a destination outside the source's failure domain, so that a repository directory sharing a disk with the source data never reads as safe — and a staging archive, which shares the source's domain by construction, never counts at all (no set stages now, and the one an older build left is only a seed; a set's same-domain *destinations* are what can never earn `protected`) ([ADR-0018 Amendment 1](../adr/0018-replica-failure-domains.md#amendment-1-2026-08--the-domain-is-declared-per-configured-destination)). Domains and rationale in [`04-concurrency-and-publication.md` §6.4](04-concurrency-and-publication.md#64-protected-requires-an-independent-failure-domain).

**The destination is also the rollback witness** ([ADR-0062](../adr/0062-the-destination-is-the-rollback-witness.md)). A direct-ship set's metadata plane lives in the state directory, so a state directory restored from an older copy rolls the catalogue, the sequence file, the sync ledger and the metadata store back together and no local witness can notice. The destination did not roll back, and its journal keys carry the writer's sequence in the clear, as does the prefix of each checkpoint it holds ([ADR-0008 Amendment 5](../adr/0008-index-generations-and-checkpoints.md#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks)). Every fan-out pass to a local-path or object-store destination reads that head for this writer, counting a checkpoint only where the archive lacks it and reading its prefix once at each destination ([ADR-0008 Amendment 7](../adr/0008-index-generations-and-checkpoints.md#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination)), and offers it to the writer sequence, which only ever rises: a destination attesting a number the writer has not yet allocated is a rollback of the allocation state and nothing else. The detecting pass computes no keep-set, so it converges nothing and deletes nothing at the destination — the harm it exists to prevent is a pass that trims the destination to the keep-set its rolled-back metadata can see — raises a notice that is never auto-resolved, and for a direct-ship set copies the destination's metadata back, rebuilds the catalogue in place and moves the writer past what the healed archive attests. A staging set is healed too — the content its missing snapshots need and their metadata, bounded by that closure — and a peer is witnessed from the inventory every push declares and healed over the retrieval session ([Amendment 1](../adr/0062-the-destination-is-the-rollback-witness.md#amendment-1--the-peer-is-a-witness-too-from-the-inventory-it-already-declares-2026-09), [Amendment 2](../adr/0062-the-destination-is-the-rollback-witness.md#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09)).

> **Withdrawn 2026-12 ([ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).** No set stages, so the staging heal is gone. Every set is healed as a direct-ship set is: the destination's metadata into the metadata store, and the catalogue rebuilt from the destination. A peer is still witnessed from its inventory and healed over the retrieval session.

### 4.1 The direct write path

A set flagged `direct_ship` ([ADR-0046](../adr/0046-direct-to-destination-publication.md))
publishes through the **ship sink** — an `IObjectStore` the publication
pipeline writes exactly as it wrote the staging store, with routing by key:
`blobs/` objects go to the set's in-scope destinations and never to local
disk; every other object (descriptor, keys, journal, index, snapshots,
hints) goes to the local **metadata store** (`<state>/sets/<setId>/`) *and*
the destinations. Each destination therefore holds a whole, independently
restorable repository — ADR-0034 §2's invariant, kept without the staging
archive. Reads route to whoever holds the bytes: metadata answers locally; a
blob read is answered by the first destination holding the key in
**priority order**; a blob listing is the **union** across destinations,
merged in key order ([05 §2.3](05-storage-providers.md#23-continuation-belongs-to-the-enumerator)).
The union is sufficient because a capture refuses to run with no reachable
destination, so every committed snapshot's closure exists at at least one
destination — which is also what lets a sibling seed a destination that
missed a run. Outside a run, though, the union reads only the local paths
plugged in, and the stores where they are all the set has, never a peer. So
a sync reads it only while one of those holds the newest backup whole, by
the ledger. Where only a peer does, it reads the peer's blobs over the
retrieval session, behind the union; where no whole destination can be
read, it copies nothing and leaves the destination behind, naming where the
backup is held ([ADR-0198](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)),
unless the destination's own listing shows every blob the index locates, when
the metadata here brings it current ([Amendment 1](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-1-2026-11--a-destination-that-holds-every-blob-is-brought-current-without-the-peer)).
Whatever the source, a pass records a destination in
sync only once it holds every blob a restore of the newest backup the pass
carried reads, crossed off from the keys the pass already sees; one left
short is failed, naming the first blob, and its watermark does not move
([Amendment 2](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-2-2026-11--a-destination-is-in-sync-only-once-it-holds-the-newest-backup-whole)),
and it is sent no record of that backup, so it lists none it cannot restore;
a push to a peer sends records after everything else
([Amendment 3](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-3-2026-11--a-copy-that-leaves-a-destination-short-sends-it-no-record-of-that-backup)).
Every backup a pass carries is held to the same: a destination that missed
several, or was added after them, is sent no record of one it is short of,
and the pass is failed
([Amendment 4](../adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-4-2026-12--a-pass-checks-every-backup-it-carries)).

**Run scope.** A run writes to the set's defect-free, reachable destinations
that hold a **baseline** — or all reachable ones when the set
has never captured, because that first capture is every destination's full
backup. A baseline-less destination on a set with history is *skipped* by
the run (an incremental would hand it a snapshot without its closure) and
**seeded by catch-up instead**: the existing exchange, running through the
sink, copying from whichever sibling holds each object. The sync ledger
(schema 2, [ADR-0047 §6](../adr/0047-backup-pool-and-priorities.md)) carries
the facts this turns on — `baseline_completed_at`, `needs_full`,
`baseline_snapshot_id`, `last_reconciled_at` — and contract 1.19 surfaces
the first two on every status row.

**Failure mid-run.** A destination that fails during a run is dropped and
named in the ledger and the log (event 3758); its replica is
lagging-but-valid — a journal intent nothing retired, exactly an
interrupted copy's state — healed by the next catch-up. Only the last
destination failing fails the run, through the pipeline's ordinary
interruption safety. Fan-out and this section's peer exchange survive as
the catch-up and seeding pump; they are no longer the write path for these
sets.

### 4.2 Shipping to a peer

A peer destination is a shipment like any other
([ADR-0058](../adr/0058-peer-write-adapter.md)): `PeerShipStore` presents one
live replication push session (§1) as an `IObjectStore`. The offer and the
destination's inventory are exchanged when the run resolves its targets, each
put writes a `ReplicationObject` and its chunks, and the run's books close
with the completion and its acknowledgement — whose count must equal what the
run sent, or the destination is recorded failed however the run itself ended.
The acknowledgement also carries the peer's replication receipt
([ADR-0064](../adr/0064-replication-receipts.md)), and the run verifies it
through the same seam the sync pass uses, files its copy and counts the pair
on its strength. That the run does it rather than waiting for a later pass is
the point: a source cannot cheaply list a peer's replica, so the
acknowledgement closing the run is the only measurement that shipment gets,
and it is worth most now — the capture has just arrived. A rejected receipt is
a notice and never a refusal; a peer that sends none leaves the pair uncounted,
as every peer was before receipts.
The receipt's signed `issued_at` is also this installation's one reading of
the peer's clock. The run brackets the exchange with its own clock, as the
sync pass does, and keeps the difference on the ledger for the set's next
capture to record ([ADR-0077](../adr/0077-observed-clock-skew.md)).
The inventory answers "already there" without touching the wire; every wire
failure reaches the sink as an `IOException`, so a peer is dropped, named and
healed by exactly the rule a full disk is.

The session is held open rather than the run being spooled and pushed
afterwards, because a spool of the run is a local copy of the backup, which is
what the direct write path exists to remove. It deliberately does **not**
negotiate `partial-object-resume` (§1.2): a run holds no object it could
resume, so a prefix staged for it would be charged to the peer's quota for a
week awaiting a second half that never comes.

Reads travel a second retrieval session (§7 of
[peer-protocol 07](../../specifications/peer-protocol/07-retrieval.md)),
dialled only when bytes are actually wanted, and a key the inventory never
listed is answered absent without dialling. Outside a run the sink does not
resolve peers at all; a peer's replica is read back on the restore-source
path. **A set whose content lives only at a peer therefore has no independent
copy to verify against, and the pass says so rather than stamping a proof
drawn from the metadata it happens to keep locally** — see §5.4.

## 5. Destination verification

### 5.1 The problem with asking

"When was the last independently verified recoverable snapshot?" is the product's central promise ([`00-overview.md` §2](00-overview.md#2-product-promise)). It is also the one status a destination can fabricate for free.

A peer that lost the data to a failed disk, deleted it to reclaim space, or is running buggy software can answer "verified" while holding nothing. The obvious implementations do not help: asking it to hash a blob lets it cache the answer from the first challenge and reuse it forever; asking for the whole blob back defeats the purpose of not transferring it.

### 5.2 Keyed random-range challenge

The verifier selects a blob, a random byte range within it, and a fresh nonce, then requests:

```text
response = MAC(challenge_key, nonce ‖ blob_id ‖ range ‖ bytes_at_range)
```

The verifier recomputes the expected value from its own copy, or from another replica holding the same blob.

Because the nonce is fresh and the range unpredictable, the response cannot be precomputed, cached, or replayed. Producing it requires actually holding those bytes at that moment. The bandwidth cost is one MAC per challenge rather than one blob.

### 5.3 Sampling policy

Full verification of every blob on every cycle is prohibitive; verifying nothing is what we are fixing. The policy is therefore a coverage-versus-cost trade with the trade made visible:

- a bounded random sample per verification interval, of as many keys as the destination states, sixteen where it states none ([ADR-0035 Amendment 4](../adr/0035-destination-fitness.md#amendment-4-2026-11--a-destinations-rotating-sample-is-a-setting));
- weighted towards blobs longest since their last successful challenge;
- always covering the objects a *recent* snapshot depends on, so the newest recovery point is the best-verified one: at a local path, a store and a peer, the pass that finds the newest backup whole proves every blob it needs that the backup last proven there did not, a share a pass (the destination's own where it states one, [ADR-0199 Amendment 13](../adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-13-2026-11--a-destinations-share-of-a-new-backups-proof-is-a-setting)) and carried over the passes after it, beside the rotation, at a peer by the challenge or the read-back, the status naming the backup each destination was proven through and counting a proof under way in the backup's blobs and in at least the passes it still needs ([ADR-0199 Amendment 14](../adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-14-2026-11--a-proof-under-way-says-how-many-passes-it-still-needs)), and a pass that brought a destination current from the metadata here leaving the proof owed for the next, a failed proof naming the backup and the newest proven, and a proof that ends keeping the names of its backup's blobs, so a deletion of that backup, or a catalogue rebuilt without it or short of its records, does not make the next proof ask about them again ([ADR-0199 Amendment 12](../adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-12-2026-11--a-rebuilt-catalogue-re-asks-nothing-proven-there-already)), and a restore's plan read through a destination saying when the backup it restores is not proven there ([ADR-0199](../adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md) and its Amendments 1 to 6);
- full verification available on demand and before a recovery drill;
- never an object the pass did not carry: a pass between readings-through leaves objects under unknown prefixes for the reconciling one, and asking about those would fail a healthy destination ([ADR-0056](../adr/0056-incremental-reconciliation.md) Amendment 1).

A read-back opens the blobs it proves eight at a time and reads the record each is proved by eight at a time too, within 16 MiB, tallying each in the order it was named ([ADR-0245](../adr/0245-a-read-back-proves-eight-blobs-at-a-time.md)). So a pass that proves 256 of a new backup's blobs through a 30 ms round trip waits about a second for their records, rather than about eight. A record sealed to a key this side does not hold goes on to the chunk and digest tiers one blob at a time, so the digest budget is spent on the same blobs as before. What the tag proof does not reach is compared with the source eight samples at a time too, each sample's source read before its destination, so a range with no ground truth still asks nothing of the destination ([ADR-0245 Amendment 1](../adr/0245-a-read-back-proves-eight-blobs-at-a-time.md#amendment-1-2026-12--a-read-backs-comparison-compares-eight-samples-at-a-time)).

Full verification on demand sweeps every blob it lists eight at a time, at whichever level it is asked for, and names what fails in the order the blobs were listed ([ADR-0249](../adr/0249-a-verify-sweep-checks-eight-blobs-at-a-time.md)). So the service's sweep of a set that ships straight to its destination, which reads each blob there, waits out about an eighth of the round trips it did. At the digest and every-record levels it reads each blob once, and at both it checks the blob's digest ([ADR-0250](../adr/0250-the-every-record-level-reads-each-blob-once-and-checks-its-digest.md)).

Status reports **coverage and challenge age**, not a boolean. "Verified" with no indication of how much was checked or how long ago is the kind of green light §23 of the original proposal warned about under "consumer UI hides degraded state".

### 5.4 What this does not prove

A challenge proves the destination holds those bytes **now**. It does not prove it will return them when asked to restore — a destination can pass every challenge and then refuse or fail at restore time. Nothing short of an actual restore proves that, which is why recovery drills exist ([`08-restore-and-recovery.md` §4.4](08-restore-and-recovery.md#44-lifecycle)).

It also cannot be issued at all without an independent copy to judge the answer against. The expected proof is computed from this side's own bytes, so a direct-ship set whose only destination is a peer (§4.2) can challenge its metadata plane and nothing else — and a stamp drawn from that population would report a proven replica while the part a restore needs went unexamined. Such a pass therefore challenges nothing and **reads the replica back instead**: it opens a sample of the blobs the spoke declared holding, over the retrieval session of §4.2, and authenticates a record inside each under the repository's own key — which the peer has never held, so no second copy is involved. The sample comes from the spoke's own declaration, which is a closed loop rather than the examined party choosing the questions: that declaration is also the push's diff, so a key omitted to avoid being asked about is a key the same session re-ships. A peer that will not serve the read-back leaves the content unchecked, and the pass says so durably rather than stamping anything ([ADR-0058](../adr/0058-peer-write-adapter.md) §8).

The tag proof stops at the container on a write-only set, whose records are sealed to a key the service does not hold. Those are proved by the **digest tier**: the whole blob short of its locator hashed at the destination and compared with the digest the writer signed into the index ([07 §2.2](../../specifications/repository-format/07-index.md)), which a catalogue rebuilt from the index plane alone still holds. The tier reads whole blobs, so it is bounded in bytes per pass and a blob above the budget is left unproved and said rather than looped; the ledger and the status matrix carry how many objects each tier proved (contract 1.32). Over a peer, a format-2 blob is read back the same way, costing the peer's link the blob, under a smaller per-pass budget and on a cursor that walks the peer's declared inventory so passes add up. A digest challenge in which the peer hashes its own copy was considered and refused: the source holds only the flat digest and could check nothing keyed to a nonce, so the answer would be a claim the peer could have cached at receipt.

At format 3 the index carries more, and the challenge gets cheaper without getting weaker. A format-3 delta publishes a **Merkle root** beside the flat digest — an RFC 6962 tree over one-mebibyte chunks of the same preimage, with the preimage's length bound into the root ([ADR-0065](../adr/0065-merkle-commitment-and-chunk-possession.md), [07 §2.3](../../specifications/repository-format/07-index.md#23-covered-blob-merkle-roots)) — so the source can ask for **one leaf and its authentication path** instead of the blob. What makes that a proof rather than the refused self-report is that the answer carries the leaf's *bytes*: a path is public arithmetic over hashes the peer may freely cache, while the chunk it commits to cannot be produced without being held. The leaf is drawn at random, an inability to produce one for a blob the peer itself declared holding is a finding, and the tree's size comes from the length the peer declares — which the bound root makes fail closed rather than let an understated copy exempt its last leaf. A peer that does not offer the feature is read back whole, as before: its absence costs the destination bandwidth, never the source a check. A chunk proof **samples** the blob, so it is counted apart from the whole-blob tier and never summed with it (contract 1.34).

Recorded in [`../threat-model.md`](../threat-model.md#t-8-destination-withholding-data).

### 5.5 Re-reading what is held, and repairing it

A challenge samples, and between syncs nothing reads at all. The **deep sweep**
is the other half for a destination whose disk this side owns: every stored
blob of a local-path replica re-read against the digest sealed into its own
footer, in
bounded runs resuming from a cursor, a circuit carried on every pass until it
closes and the destination's interval resting between circuits
([ADR-0035](../adr/0035-destination-fitness.md) §4 and Amendment 1). A run is
bounded in blobs and in bytes, because it holds the process's one transfer
worker while it reads; under a transfer limit it reads about a minute's worth.
A run checks up to eight of its blobs at once and says what a run of one at a
time would ([ADR-0249 Amendment 1](../adr/0249-a-verify-sweep-checks-eight-blobs-at-a-time.md#amendment-1-2026-12--a-segment-of-a-replica-sweep-checks-eight-blobs-at-a-time)).

What it finds is **repaired** (FR-VER-007). A copy is proven sound where it
sits — its digest intact, and its envelope naming the blob its key derives
from, which a valid blob stored under another's key fails — before anything at
the damaged destination is touched. Sources run nearest first: a staging set's
staging archive, the set's other local paths, then its peers over the
retrieval session of §4.2, dialled only when needed. The damaged destination is
never a source, and neither is a direct-ship set's own read path, which may
answer from it. With no sound copy the damaged object is kept, since its other
records still restore, and the ledger holds the pair failed until the sync that
re-checks it finds the damage gone.

> **2026-12 ([ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).**
> No set stages, so a staging archive is never a source: a repair reads the
> set's other local paths, then its peers.

Each blob is bound to its key as well: its envelope must name the blob its
key derives from, which a sound blob stored under another blob's key fails
whatever its length ([ADR-0095](../adr/0095-the-staging-archive-heals.md)). So a destination's blob that passes is the
blob, and a length that differs from the staging archive's is staging's copy
to prove. One that proves unsound is the staging archive's finding, repaired
from the destination there and then, and the destination is not failed for it.

A staging set's **staging archive** is swept the same way, a week resting
between circuits, with no source beside it to compare against: the key is its
only witness to a swap (FR-VER-009). What it finds is repaired in reverse, from
the set's destinations nearest first, each copy proven before anything in
staging is touched; with none, the blob is kept, named, and the set reads
degraded until a destination holds it sound. Damage a destination's sweep or a
restore finds there goes on the same record. Each key a repair is replacing
is recorded first and kept until its repair returns, because a backup takes no
gate and may reference it: found empty after a stop or a refused put between
the delete and the put, it is refilled, while a key the trim let go is not.

> **Withdrawn 2026-12 ([ADR-0233 Amendment 14](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed)).**
> No set stages, so no staging archive is swept, and a destination's sweep
> repairs no staging copy: a length that differs because the source's copy is
> unsound is still the source's finding, and the destination is not failed
> for it. A converted set's staging archive is a seed its catch-up reads,
> proven where what it held lands.

A blob that will not be read is not damage, since a disk gone from under the
run fails every read the same way one bad sector fails one. The run stops at
it, keeping what it read, and the next attempt waits the sync's back-off
instead of meeting it again on the next pass. Three such stalls in a row are
said, until a run reads past it.

> **2026-10 ([ADR-0104](../adr/0104-a-replicas-readers-take-an-archived-object-as-archived.md)).** A blob its store holds only in an
> archival tier is not a stall: it reads no differently next time, so the run
> passes over it, names it and closes its circuit, and nothing repairs it. A
> sync's read-back counts such a sample neither proven nor failed. One notice
> for the pair, dated from when the readers first met one, says so until a
> circuit meets none.

A peer's replica is swept only on a cadence its source's operator states for
it, because re-reading all of it is a standing cost on somebody else's link
(Amendment 2, FR-VER-008). The read runs over the retrieval session, paced by
the peer's transfer limit and bounded per run to about a minute's worth at it,
and the bytes crossing the wire are the proof. What it finds is **repaired**
where the peer's build takes a repair ([ADR-0100](../adr/0100-a-peer-replaces-what-its-own-check-finds-damaged.md)), over a repair session of its own
([peer-protocol 08](../../specifications/peer-protocol/08-repair.md)): a copy
this installation reads without dialling a peer is proven sound and offered,
and the peer takes it only where its own **locator check** of its copy — the
one check a holder with no key can make — finds the copy damaged, and only
when the replacement passes the same check and states the locator its copy
still states. A source can therefore put back only the bytes that were sealed,
and only where they are no longer there, so the repair needs no authority the
pairing does not give. What the peer took is proven again over the retrieval
session where it landed. The segment that finds the damage repairs it, and
each sync of a pair still holding damage offers it again. What the peer will
not take, what no copy here could replace, and everything at a peer whose
build takes no repair is held against the pair, and the finding names the
objects and the remedy the peer's owner can carry out — remove them, and the
next push sends them again whole, which is what clears them. A peer that will not serve the
session is said to be unreadable, and never blamed; one that has gone between
syncs is recorded unreachable by the run that meets it, as a sync would record
it, so the next pass does not dial it again.

An object store, a bucket or a container, is swept on the peer's rule, for a
reason of its own: every read at a provider is a request it may charge for
([ADR-0091](../adr/0091-an-s3-compatible-destination.md) Amendment 1,
[ADR-0093](../adr/0093-an-azure-blob-destination.md), FR-VER-008). The read runs over the store's API on a peer's share per run. What
it finds is repaired as a local path's is, except that the damaged object is
deleted and a sound copy put in its place, since a put there never overwrites.
A store that does not answer is recorded unavailable, as a sync records it. One
that refuses is a stall, waited out under the back-off rather than asked again
on every pass.

Each destination's row in the status says where its sweep stands (Amendment 3,
FR-VER-003, contract 1.46). It gives when a circuit last closed, the one fact
that supports every stored object having been read back, and how far the
circuit under way has read. It says whether the circuit has stopped at a blob,
and gives the cadence, or that only a person's request reads the destination.
A destination nothing reads back in full reports no sweep, rather than one
that has not run.

> **2026-10 ([ADR-0106](../adr/0106-a-closed-circuit-says-what-it-did-not-read.md)).** A circuit closes past what the store holds only in an archival tier, so the row also says how many blobs the closed circuit passed over (contract 1.66). Only a circuit that passed over none supports every stored object having been read back.

### 5.6 What damage reaches

Damage that stands — a peer's, which nothing here can replace, or a local
path's with no sound copy anywhere — is **traced to what needs it**
([ADR-0076](../adr/0076-damage-is-traced-to-what-needs-it.md), FR-VER-005).
The catalogue keeps the reverse of the manifests: the content objects each
file version needs, and the records each snapshot is made of. From a damaged
blob the trace reaches the versions that need it, and so the snapshots and
paths that hold them.

The per-snapshot status degrades those snapshots at that destination. While
the damage is all that is wrong with the pair, it degrades no others. The
trace runs when the status is read, so a snapshot taken since the finding that
reuses the damaged content is counted too. A failure of another kind still
degrades every snapshot there. Damage the catalogue cannot trace counts
against every snapshot.

The sweep's notice, a restore's and `verify-destination`'s line name the
reach: how many snapshots, how many files, and the first of their paths. A
peer's finding also says whether the staging archive or a local path holds
the objects sound. It proves them there without writing, and never dials
another peer to find out.

> **2026-12 ([ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).**
> No set stages, so a peer's finding names only a local path that holds the
> objects sound, never a staging archive.

## 6. Quotas and exhaustion

A destination enforces its quota. When a source reaches it:

- the transfer stops cleanly at a blob boundary — never mid-blob, and never leaving a partial object visible;
- the source is told **why**, distinguishing quota exhaustion from disk-full and from a transient error, because the three call for entirely different user actions;
- previously durable snapshots at that destination are unaffected;
- the backup set reports `degraded` for that destination while continuing to protect locally;
- retention at the destination proceeds under its own floor, which may in time free space.

Disk-full on the *destination's* underlying store is reported distinctly from quota exhaustion. Quota is a policy the destination chose; disk-full is a fault it needs to fix.

> **2026-12 ([ADR-0012 Amendment 9](../adr/0012-storage-provider-contract.md#amendment-9-2026-12--a-local-destination-over-its-quota-says-so)).** A local destination keeps the same distinction: a volume with no room reads unavailable, and a quota on the volume that refuses a put reads failed with a notice for the person who can raise it, as an object store's quota does.

> **2026-12 ([ADR-0058 Amendment 1](../adr/0058-peer-write-adapter.md#amendment-1-2026-12--a-run-that-ships-straight-to-a-peer-hears-its-refusals)).** No set stages any more ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md)), so "continuing to protect locally" holds only where another destination holds the run. A run shipping straight to a peer stops itself at the headroom the peer stated, before the object the peer would refuse. Where the peer is the set's only destination, the run fails and names the quota. A peer's refusal reads the same in the ledger and the notices whether it reached a run or a sync. A refusal the headroom cannot foresee is still read only when the run closes the exchange ([Q33](../open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close)).

## 7. Relay

A relay forwards encrypted traffic between peers that cannot connect directly. It:

- cannot decrypt content or metadata;
- learns which device identities are communicating, and how much — traffic analysis is the residual exposure and is recorded in [`../threat-model.md`](../threat-model.md#t-13-relay-traffic-analysis);
- is optional, self-hostable, and reported in the connection path so a user always knows whether they are relayed;
- applies quotas and rate limits, since an open relay is otherwise an abuse vector.

Relay use is never silent. A user paying for metered bandwidth, or expecting LAN-speed transfer, needs to know when traffic is going the long way round.

---

**Previous:** [08 — Restore and recovery](08-restore-and-recovery.md) · **Next:** [10 — Observability](10-observability.md)
