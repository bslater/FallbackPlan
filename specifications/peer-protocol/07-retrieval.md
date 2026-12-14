# 07 — Retrieval

**Normative.** Rationale in [ADR-0041](../../docs/adr/0041-guided-restore-and-peer-retrieval.md); the restore surface it serves in [architecture 08](../../docs/architecture/08-restore-and-recovery.md).

---

This document lets an owner read its own replica **back** from a destination,
over the same authenticated session replication pushed it through. Everything
served is the owner's ciphertext returning home: the destination decrypts
nothing, learns nothing new about the content, and serves nobody but the peer
its attribution ledger says the replica belongs to. What retrieval buys is a
restore path that needs no shared disk and nothing but the passphrase — a hub with no
local copy of the content (its staging archive lost, or a direct-ship set,
for which that is the designed steady state —
[ADR-0046](../../docs/adr/0046-direct-to-destination-publication.md)) opens
the replica as a repository over the wire, rebuilds a catalogue from its
index plane, and fetches only the objects a restore plan actually needs.

## 1 Posture

A replica is **read-only** over retrieval. The message set has no write and no
delete on purpose: writing travels replication (03), aging travels retention
instructions (06), and a session that could do either through the read path
would be one state machine wearing two hats.

The observable cost is stated rather than hidden: a destination serving
retrieval learns **which objects** the owner reads and when. It already holds
the ciphertext; access patterns are the only new information, and an owner for
whom that is too much should restore from a local replica instead.

## 2 Feature and negotiation

The exchange is gated by the feature **`retrieval`**
([02 §6](02-session.md#6-feature-negotiation)). An owner MUST NOT send a
retrieval frame unless the feature is in the session's intersection, and MUST
name it in the hello's required set when the session's purpose is retrieval,
so an older destination refuses at negotiation with `feature_unsupported`
rather than at the first unknown frame.

Retrieval frames are payload messages: they are permitted only once the
session is **Open** ([02 §2](02-session.md#2-session-states)), and the roles
are those of replication — the dialling owner must hold a grant whose role
admits storing here (`stores-here` or `both`), because what it reads is what
that role stored.

## 3 Messages

All messages are CBOR maps with integer keys, framed as every other peer
message ([00 §2](00-conventions.md#2-what-differs)). Limits are those of
[00 §2.3](00-conventions.md#23-limits-are-the-protocols-own); the chunk bound is `ReplicationChunk`'s
1 MiB.

### 3.1 `retrieve_open` (272)

| Key | Type | Value |
|-----|------|-------|
| 1 | bytes[16] | `repository_id` — the replica to open, or all zeros for the owner inventory (§3.5) |
| 2 | uint | `format_capability` — the repository format the owner expects |

The first payload frame of a retrieval session. A destination that cannot
serve the named format refuses `feature_unsupported`.

### 3.2 `retrieve_ready` (273)

An empty map. The destination's grant: the replica is this owner's to read,
and the session is retrieval-only from here — any later frame that is not
`retrieve_list` or `retrieve_read` is refused `malformed`.

### 3.3 `retrieve_list` (274) / `retrieve_list_page` (275)

`retrieve_list`: key 1 `prefix` (text, ≤1024 bytes), key 2 `after` (text,
≤1024 bytes; empty starts at the beginning). `retrieve_list_page`: key 1
`keys` (array of text, ≤4096), key 2 `lengths` (array of uint, parallel to
`keys`), key 3 `more` (bool). Keys come in ordinal order; the owner resumes
by sending the last key of a page as `after`.

> **2026-12 ([ADR-0012 Amendment 11](../../docs/adr/0012-storage-provider-contract.md#amendment-11-2026-12--a-listing-resumes-after-any-string-not-only-a-key)).**
> `after` need not be a key. A destination lists the keys that sort strictly
> after it in ordinal order, whatever it is. An owner may send a prefix
> followed by `~` to resume past every key under that prefix, because `~`
> sorts above every character a key may hold.

> **2026-12 ([ADR-0012 Amendment 14](../../docs/adr/0012-storage-provider-contract.md#amendment-14-2026-12--a-peers-listing-is-held-to-its-promises-as-it-is-read)).**
> The owner holds a listing to this as it reads it. It passes over a key at or
> before the `after` it sent, and a key at or before the one listed ahead of it,
> on the same page or the next, ends the listing with an error naming the
> destination. So a destination that sends a page again, ignoring `after`, is
> refused at the page's first key.

A listing MUST show every object the destination committed before it received
the `retrieve_list`. A replication session commits each object before
acknowledging it ([03 §5](03-replication.md#5-resumption-and-atomicity)), so an
owner may treat the listing as strong: what it judges from a listing, a
retirement included, rests on that.

### 3.4 `retrieve_read` (276) / `retrieve_data` (277)

`retrieve_read`: key 1 `key` (text, ≤1024 bytes), key 2 `offset` (uint64), key 3 `length`
(uint64, ≤ the chunk bound; 0 asks for existence and total length only).
`retrieve_data`: key 1 `found` (bool), key 2 `total_length` (uint64), key 3
`bytes` (bytes, ≤ the chunk bound).

Strictly request/response, one outstanding request: every read is answered by
exactly one data frame. A read past the object's end answers the bytes that
exist rather than refusing, so an owner never has to guess lengths; a longer
range is fetched by further reads.

### 3.5 Owner inventory

A `retrieve_open` whose `repository_id` is all zeros opens the **owner
inventory**: `retrieve_list` pages then answer the repository ids (lowercase
hex, as listing keys with length 0) the destination's attribution ledger
assigns to the dialling identity — and nothing else. This is how a hub with no
local content — its staging lost, or none by design — learns what to ask for. `retrieve_read` is refused
`malformed` in an inventory session. A rebuilt machine's new identity is assigned nothing here until it has
claimed ([03 §6](03-replication.md#6-the-claim)), which is why the claim asks the destination which
derivations to run rather than asking this page which repositories to name.

### 3.6 `merkle_challenge` (278) / `merkle_proof` (279)

Gated by the `chunk-possession` feature ([02 §6](02-session.md#6-feature-negotiation)).

`merkle_challenge`: key 1 `repository_id` (bytes[16]), key 2 `key` (text, ≤1024 bytes), key 3 `leaf_index` (uint32).
`merkle_proof`: key 1 `status` (uint: `0` produced, `1` cannot produce), key 2 `leaf` (bytes, 1…1 MiB), key 3 `path` (array of bytes[32], at most 32 entries).

Strictly request/response, one outstanding challenge: each challenge is answered by exactly one proof, and the verifier MUST NOT send a second before the first is answered. Status `1` carrying key 2 or key 3, status `0` carrying neither, a `path` step that is not 32 bytes, a `path` longer than the bound, or a `leaf` outside 1…1 MiB is `malformed` — a step of the wrong width is the check this message exists for, arriving broken, and dropping it would turn a verification into a shrug. An **empty** `path` with status `0` is not an error: a blob of one leaf has none.

The destination reads its own copy of the blob, hashes its leaves, and answers with the challenged leaf's **bytes** and the sibling hashes that carry them to the root ([repository-format 05 §5.2](../repository-format/05-blob.md#52-the-merkle-commitment)). A key it does not hold, or a `leaf_index` beyond its copy, is not an error — it is status `1`, and it is the interesting answer. A key under `tombstones/` or `leases/` is refused as it is for [04 §4.1](04-verification.md#4-messages)'s challenge.

**The bytes are the proof and the path is not.** A path is public arithmetic over hashes a destination may freely cache, so producing one establishes nothing; producing the chunk it commits to establishes that the chunk is held. That is the whole difference between this message and the bare digest answer [ADR-0058](../../docs/adr/0058-peer-write-adapter.md) refuses as a self-report.

**The verifier checks against the root the writer signed**, published in the index delta ([repository-format 07 §2.3](../repository-format/07-index.md#23-covered-blob-merkle-roots)) and never against anything the destination said. The tree's size comes from the length the destination declares for its own copy, which can only fail closed: the published root binds the preimage's length, so a length that disagrees with the one the writer signed produces a root that does not match, and a destination that understates its copy to exempt its last leaf is refused rather than excused.

**A wrong proof is a finding, not a protocol error**, exactly as [04 §2](04-verification.md#2-the-challenge) requires: the session continues and the verifier records the failure durably.

## 4 Authorization

The destination MUST serve a replica only when **both** hold: the attribution
ledger ([05 §2](05-quotas.md#2-ownership)) assigns the named repository to
the dialling peer's pinned identity, and the replica exists on disk. Both
failure shapes — someone else's replica, and one never stored here — MUST
refuse identically (`terms_refused`, one message), because which of the two it
was is reconnaissance the requester is not owed.

A machine rebuilt after total loss holds a new device identity, so this gate
refuses it — correctly, since the gate is what stops a stranger asking for a
repository by name. The exit is the claim ([03 §6](03-replication.md#6-the-claim)),
which re-points the attribution before retrieval is attempted; the claim
refuses in these same identical terms and for this same reason. An attribution recorded without a claim key has no such exit here; it is re-pointed by the destination's operator through their own command contract ([ADR-0053 Amendment 3](../../docs/adr/0053-peer-claim-and-configuration-recovery.md#amendment-3-2026-09--the-operators-re-attribution-is-a-stated-verb)), and this gate then serves the new identity on its next open.

Within an authorised replica every key is servable, the descriptor
included: it carries only public parameters, indistinguishable in
sensitivity from every other object the destination already holds for it.

**The attribution the ledger assigns can move, and only two things move it.**
A device that has lost its durable local state is a new identity to every
destination ([01 §1](01-identity-and-pairing.md#1-peer-identity)), and under
this section alone its recovery is unreachable — the ledger names a
fingerprint that no longer exists. The claim (§5, [03 §6](03-replication.md#6-the-claim))
lets the holder of the repository passphrase re-point that attribution to its
current identity, and an attribution recorded without a claim key is
re-pointed by the destination's own operator, as above. Nothing else does:
re-pairing does not, and nothing the source asserts does.

## 5 Claiming a replica

**Disaster recovery.** The case is total loss — the machine is gone, not
degraded, and the surviving copy is here. The claim that re-points a replica's
attribution to the rebuilt machine is specified in
[03 §6](03-replication.md#6-the-claim), and the key a destination checks it
against rides every offer ([03 §3.1](03-replication.md#31-replicationoffer),
key 5) → [ADR-0053](../../docs/adr/0053-peer-claim-and-configuration-recovery.md),
[the disaster-recovery rows](../../docs/requirements/functional.md#disaster-recovery).
This section says what a claim changes for retrieval.

> **Sections 5.1–5.8 are withdrawn (2026-10).** They specified an earlier
> ceremony ([ADR-0070](../../docs/adr/0070-replica-claim-after-total-loss.md)):
> a token each destination minted per replica, a claim key derived from the
> passphrase and that token and registered in answer to the inventory, and four
> messages numbered 278–281. ADR-0053 superseded that design before any build
> sent it. Those numbers belong to chunk possession (§3.6) and to repair
> ([08](08-repair.md)), and the numbering below is kept so that what cites §5.9
> still finds it.

### 5.9 What a claim does and does not carry

A claim moves attribution and nothing else.

- The **quota denominator moves with it** ([05 §1](05-quotas.md#1-what-the-quota-bounds)):
  the bytes counted against the old identity are counted against the new one,
  because they are the same bytes and the same household.
- The **grant's terms do not change.** The claimant is bounded by the terms of
  the grant it holds now, not by those the lost identity held.
- **Reading is available immediately.** A destination MUST NOT require an
  operator action at its end before serving a claimed replica. A disaster is
  when the far household is least reachable, and a recovery that waits on a
  sleeping friend is a recovery that fails.
- **Deleting is not.** Retention instructions from the claiming identity are
  refused until the destination's operator acknowledges the claim
  ([06 §3](06-retention.md#3-what-the-spoke-validates)). Reading grants an
  attacker holding the passphrase nothing they did not already have; deleting
  a household's last copy is a different act, and it waits for the person who
  owns the disk.

A destination MUST raise a durable operator notice on every claim that moves
an attribution.

## 6 Flow and termination

```
owner                          destination
  retrieve_open  ─────────────▶
                 ◀─────────────  retrieve_ready | session_refuse
  retrieve_list  ─────────────▶
                 ◀─────────────  retrieve_list_page
  retrieve_read  ─────────────▶
                 ◀─────────────  retrieve_data
  …                              …
  (close)        ─────────────▶  (session ends)
```

The owner ends the session by closing the stream, exactly as replication's
post-acknowledgement phase ends. There is no goodbye frame to lose.

## 7 Refusals

`feature_unsupported` — the format capability or the feature itself;
`terms_refused` — not this owner's replica (§4); `malformed` — a frame that
violates this document or arrives outside its state; every refusal is a
`session_refuse` written before the destination closes, per
[02 §8](02-session.md#8-errors-and-refusal).

## 8 Security considerations

Nothing here weakens the confidentiality story: ciphertext out is ciphertext
back. The destination gains read-pattern knowledge (§1) and nothing else; the
owner gains no way to read another peer's replicas (§4, enforced by
attribution, with no-reconnaissance refusals); and a stolen device that was
never paired gains nothing at all, because retrieval sits behind the session's
pinned-identity authentication like every other payload. Availability is the
honest limit: a destination can refuse or stall a retrieval exactly as it
could withhold data at any restore — which is what verification (04) and
multiple destinations exist to bound.

A source may also use retrieval to **drill** a restore from this replica on a
cadence, and to read whole blobs back for the digest proof of
[04 §5.1](04-verification.md#51-what-a-source-with-no-copy-of-its-own-can-prove).
No read budget is a term of pairing in this revision: what bounds those reads
is the source's own policy — a drill cadence its operator states per peer,
never a default, and a byte cap per drill and per verification pass — and a
destination that finds them excessive has the same remedy it has for any
retrieval, which is to refuse or stall it.
