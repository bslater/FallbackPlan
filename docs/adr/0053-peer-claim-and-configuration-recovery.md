# ADR-0053 — A rebuilt machine claims its peer replica, and its backup set's shape survives with it

**Status:** Amended (2026-09) — decisions 1–3 built, decision 4 will not be done; see [Amendment 1](#amendment-1-2026-09--the-claim-key-is-the-installations-and-the-ceremony-is-one-message), [Amendment 2](#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else), [Amendment 3](#amendment-3-2026-09--the-operators-re-attribution-is-a-stated-verb), [Amendment 4](#amendment-4-2026-09--a-claim-is-held-until-the-destinations-operator-acknowledges-it) and [Amendment 5](#amendment-5-2026-10--a-write-only-installation-is-armed-at-setup)
**Date:** 2026-09
**Requirements:** FR-REP-001, FR-KIT-006, FR-DEST-006, NFR-OPS-005, FR-DR-005 (Amendment 4)
**Related:** [ADR-0013](0013-recovery-kit.md), [ADR-0020](0020-ed25519-signing-key-semantics.md), [ADR-0030](0030-peer-identity-and-pairing.md), [ADR-0034](0034-hub-and-spoke-destinations.md), [ADR-0042](0042-write-only-repositories.md), [peer-protocol 05 §2](../../specifications/peer-protocol/05-quotas.md#2-ownership), [peer-protocol 07 §4](../../specifications/peer-protocol/07-retrieval.md)

---

## Context

The product's claim is that recovery is the product. A machine dies; a new one
is bought; the backups come home. The 2026-09 architecture review put that
claim to the case it is weakest in — a set whose only destination is a peer —
and found two separate reasons it does not hold. Neither is a bug. Both are
places where a decision was never taken.

**A peer will not give a rebuilt machine its own replica.** Attribution is
keyed by repository to a *pinned peer identity*
([05 §2](../../specifications/peer-protocol/05-quotas.md#2-ownership)), and
`ReplicationResponder` refuses an offer for a repository attributed elsewhere.
Retrieval is gated the same way
([07 §4](../../specifications/peer-protocol/07-retrieval.md)), and refuses
"someone else's replica" and "one never stored here" identically, so the
rebuilt machine cannot even tell which it is being told. The specification is
explicit that this survives re-pairing: *"Re-pairing does not transfer
attributions; they are keyed by repository, not by grant."*

That rule is right. It is what stops one household's archive being counted
against another's quota, and what stops a stranger who pairs with your peer
from asking for your repository by id. It simply has no exit: a device
keypair is per-installation, a rebuilt machine has a new one, and nothing in
the protocol lets the same *person* prove they are the same *owner*.

The existing drills do not catch this because they preserve the state
directory (`Hosts.Tests/AlternateSiteTests`), which is exactly the thing a
dead machine does not preserve.

**And the set's shape does not travel at all.** Name, roots, schedule,
retention and destinations live only in `config.json`. The repository carries
the *capture* settings — the policy manifest records segmentation,
compression, encryption, dedup domain and the include/exclude rules
([06 §7](../../specifications/repository-format/06-manifests.md#7-policy-manifest))
— but nothing says what the set was called, which directories it watched, how
often, how long it kept things, or where else it shipped. A recovered
repository restores every byte and cannot say what it was for.

The second half is the more general failure: it costs the same whether the
destination is a peer, a drive, or a cloud bucket, and it is felt by anyone who
recovers anything.

## Decision

### 1 A claim is a signature the peer can check without holding a key

At the first `ReplicationOffer` for a repository, the source presents a
**claim public key**, and the destination records it beside the attribution.
Later, a machine holding the repository passphrase can present a signature
over a destination-issued nonce and have the attribution re-pointed at its new
device identity.

The claim key is derived from the repository's key hierarchy, on a domain of
its own, so it is available to anyone who can open the repository and to
nobody else:

```text
claim_key = Ed25519 from HKDF-Expand(master_key, "fbp/claim/v1" ‖ repository_id)
```

> **Amended (2026-09): a claimant cannot reach that key.** Building the
> ceremony found the derivation above unreachable at the moment it is wanted.
> A machine claiming a replica has lost the repository, and what it holds is an
> **installation** kit — which carries no repository id and no key object at
> all, because every key re-derives from the passphrase and the kit's public
> salt. There is no master key to expand from until the repository is open, and
> the repository is what is being claimed. The claim key is therefore derived
> from the **installation**: `"fbp/claim/v2"` off the root
> `Argon2id(passphrase, installation salt, params)`, with `"fbp/claim/v1"` off
> the master key kept for a claimant holding a format-v1 per-repository kit.
> The destination neither knows nor cares which produced the public key it
> recorded. See [Amendment 1](#amendment-1-2026-09--the-claim-key-is-the-installations-and-the-ceremony-is-one-message).

The destination stores the **public** half. That is what makes this workable
at all: a peer holds no repository keys by design, so it cannot verify a
signature made with the repository's ordinary signing key
([ADR-0020](0020-ed25519-signing-key-semantics.md) — verification derives from
the hierarchy, which is inside the key boundary). A key published in the clear
at attribution time is the one thing a keyless host can check later.

**What this authorises, stated plainly.** Whoever holds the repository
passphrase can take the replica's attribution. That is the correct boundary
and not a weakening: they can already decrypt every byte of it. The claim
grants no new power over the data — only over who the destination will hand it
to and whose quota it counts against.

### 2 The claim ceremony

1. The claimant pairs with the destination as an ordinary new peer
   ([ADR-0030](0030-peer-identity-and-pairing.md)); pairing establishes who is
   speaking and nothing more.
2. The claimant sends `ReplicationClaim { repository_id }`.
3. The destination answers with a fresh random nonce, or refuses identically
   to [07 §4](../../specifications/peer-protocol/07-retrieval.md) when it holds
   no such replica — the refusal must not confirm that a repository is stored
   here, which is the same reconnaissance rule as retrieval.
4. The claimant returns a signature over `repository_id ‖ nonce ‖
   claimant_fingerprint` under the claim key.
5. The destination verifies against the stored claim public key and, on
   success, re-points the attribution at the claimant's fingerprint. The old
   attribution is replaced, not duplicated: one repository, one owner here.

The nonce is per-claim and single-use, so a recorded exchange replays into
nothing. Binding the claimant's fingerprint into the signed material is what
stops an observer re-using a captured signature to point the replica at
themselves.

> **Amended (2026-09): steps 2–4 collapse into one message, and the claim
> names no repository.** Two changes, both found by building it.
>
> The nonce round trip is unnecessary. [ADR-0059](0059-session-bound-deletion-authority.md)
> surfaced the **session identifier**
> ([02 §3.5](../../specifications/peer-protocol/02-session.md)), which is
> already fresh per connection, already derived from both sides' contributions
> including both TLS keys, and already known to both ends before the claim —
> so signing over it buys the same freshness for one message instead of three.
>
> And step 2's `repository_id` cannot be supplied. The claimant holds an
> installation kit, which names no repository; nor can it ask, because the
> owner-inventory path is itself gated on attribution and answers a fresh
> device identity with an empty page. So the **claim public key is the
> selector**: the destination re-attributes every repository it recorded that
> key against — which for one installation may be several at once — and its
> answer says which. The signed material is
> `"fbp-peer-v1:replica-claim" ‖ session_id ‖ claimant_fingerprint`.
> The identical-refusal rule of step 3 is unchanged and is what
> `Agent/ClaimResponder` implements.

> **Amended again (2026-09): the ceremony is two phases, because the
> claimant holds the passphrase and nothing else.** With the recovery kit
> withdrawn ([Amendment 2](#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else)), the claimant has no salt to derive the claim
> key with — the salt is inside the replica, behind the attribution gate it
> is trying to pass. So the destination speaks first: an empty
> `ReplicationClaimOpen` is answered by `ReplicationClaimParameters`, the
> distinct KDF salt-and-cost pairs behind every claimable replica here, and
> the claimant sends one `ReplicationClaim` entry per pair. Signed material,
> selector and refusal rule are as the paragraph above says.

### 3 A replica attributed before this exists is claimed by a person

A destination running an older build, or one that accepted a repository before
the claim key was published, holds an attribution with no key to check against.
Those are **not** claimable cryptographically, and inventing a weaker proof for
them would put the weakest path in front of every attacker.

They are claimable by the destination's operator, out of band: a stated verb
that re-points an attribution, with the repository named, requiring the
operator's own authority on their own machine. A recovery that needs a phone
call to a friend is a poor recovery; a recovery that is impossible is worse,
and this is the one case where the poor one is all that is available.

> **Built (2026-09).** The verb is `reattribute_replica` on the command
> contract (1.31), `fallbackplan-agent reattribute` at the destination's
> shell, and the Re-point control on its console — Owner-only, local callers
> only, and refused by name for any replica that *does* carry a claim key. See
> [Amendment 3](#amendment-3-2026-09--the-operators-re-attribution-is-a-stated-verb).

### 4 The set's shape travels in the recovery kit

> **Closed as will-not-do (2026-09).** There is no recovery kit to carry it:
> the passphrase is the whole recovery credential ([Amendment 2](#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else)). The
> set is re-declared after a rebuild, and the flow the owner's recovery model
> implies — add an existing destination, discover its archives by descriptor,
> adopt them under their original ids — is the named follow-up, not this
> record's. **Built as [ADR-0061](0061-adopt-a-destinations-archives.md):**
> the shape travels in the archive itself (policy-manifest keys 10–12), and a
> rebuilt machine adopts a claimed replica back under its original ids over
> the retrieval session.

Name, roots, schedule, retention, and the destinations it shipped to go into
the recovery kit ([ADR-0013](0013-recovery-kit.md)), which is already the
artefact that exists to make clean-machine recovery possible and already
carries destination locators. A kit rebuilt after a configuration change
carries the new shape; the console already offers that rebuild.

**Not into the repository**, and the reason is a rule this record will not
bend. [FR-DEST-006](../requirements/functional.md) keeps destination addresses
out of the repository plane so that a store learns nothing about where else its
tenant keeps copies. Publishing the set's destination list into the repository
would put that map into every replica — including a replica held by the very
peer the list describes. The kit is an artefact the *user* holds, off the
machine and off every store, which is the only place this can safely live.

The consequence is honest and belongs on the recovery screen: **a kit is only
as current as its last rebuild.** A set reconfigured after a kit was printed
recovers under the old shape, and the recovery must say when the kit was
issued rather than presenting stale configuration as fact.

### 5 What is built now, and what is not

**Nothing here is built yet, and the attempt found why.** Decision 4 looked
free — the kit is a local artefact, no wire protocol to bump — and it is not,
for two reasons discovered by trying it.

The kit that a service builds is an **installation** kit, by ADR-0042's
2026-08 amendment: setup provisions the installation rather than the first
set, and it is `BuildForInstallation` that the console, the agent and the
restore gate all call. The per-repository builder has exactly one production
caller, the CLI's `kit` verb, which is pointed at a repository path and has no
configured set to read a shape from. So the set's shape has no producer on the
repository kit at all; carrying it means the **installation** kit carrying one
shape per set, which is a larger change to a printed artefact than this record
scoped.

And the kit's version number cannot currently grow, because it means two
things. `IsInstallationKit` was a threshold — version 2 or above — so the next
repository-kit version would have read as an installation kit and been parsed
for fields it does not carry. That test is now an equality, which is the one
change this record lands: it is a latent trap in the artefact every recovery
depends on, it blocks any future kit field rather than only this one, and it
costs a predicate.

**What the next slice has to decide before it writes any code:** whether the
installation kit carries an array of set shapes, and whether the kit's shape
discriminator becomes a field of its own rather than a version number doing
two jobs. The second is the prerequisite for the first.

Decisions 1–3 need a new peer-protocol message, a new derivation, and a durable
field on the attribution ledger: a protocol version bump with its own drill.

The record exists now anyway, because the drill that would have caught the
claim gap preserves the state directory, and every future drill written before
the decision would preserve it too. Naming the ceremony is what lets the drill
be written against something.

## Amendment 1 (2026-09) — the claim key is the installation's, and the ceremony is one message

Decisions 1–3 are built. Building them changed two of them, and the changes
are recorded here rather than edited silently into the decisions above.

### The claim key is derived from the installation

§1's `HKDF-Expand(master_key, "fbp/claim/v1" ‖ repository_id)` is unreachable
by the party that needs it. A claimant has lost the repository — that is what
it is claiming — and what it still holds is an installation kit, which carries
a KDF salt, Argon2 parameters and a sealing public key, and no repository id
and no key object at all. `Recovery/RecoverySession` says so in as many words:
an installation kit "names no repository", and the path that opens one needs
the archive.

So the authority is the **installation's**, which is already the product's
model: [ADR-0044](0044-first-run-setup.md)'s one passphrase stamps every
archive, an installation kit opens every archive that passphrase wrote, and
`ServiceRuntime.OpenFromInstallationAsync` creates every new set from the
installation credential. "Whoever holds this installation's kit and passphrase"
and "whoever can open this repository" name the same person.

| Claimant holds | Root | Domain |
|---|---|---|
| An installation kit (the provisioned default) | `WriteOnlyDerivation`'s installation root | `fbp/claim/v2` |
| A per-repository kit (format v1) | the repository master key | `fbp/claim/v1` |

> **Amended 2026-09.** The second row is gone with format 1
> ([ADR-0014 Amendment 1](0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)): `fbp/claim/v2` off the installation root is the only
> claim key, and a format-1 kit is refused by name rather than yielding
> one. The single-entry-point remark below now describes one shape.

`Repository/RecoveryKitClaim` answers both through one entry point, because
the person holding the kit should not have to know which kind they were given
and the destination cannot tell either — it recorded a public key and nothing
about where it came from.

> **Amended 2026-09.** That class is gone with the kit. The claimant derives
> in the `claim` verb itself, from the passphrase and each salt the
> destination serves ([Amendment 2](#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else)).

**The key takes no generation**, alone among the derived keys, and the reason
is its carrier rather than its cryptography. `Application/ReplicaOwnerStore`
records it at first attribution and never replaces it — the same
irreplaceability the reclaim key relies on under
[ADR-0055](0055-reclaim-authority.md) §5 — so a key that turned over with the
generation would go stale on the first rotation with no way to tell the peer.
It could not be generational anyway: an installation root knows nothing of any
one repository's generations.

**The private half is withheld from the write credential**, exactly as the
reclaim seed is, and from every grant besides. A service that could author a
claim could re-point a replica's attribution to a machine of its choosing; the
decision of which machine a peer hands the backups back to belongs to the
person holding the passphrase and the kit.

### The ceremony is one message and its answer

§2's nonce round trip existed only for freshness, and
[ADR-0059](0059-session-bound-deletion-authority.md) surfaced something
fresher: the session identifier
([02 §3.5](../../specifications/peer-protocol/02-session.md)) is per
connection, derived from both sides' contributions including both TLS keys,
and known to both ends before the claim.

And the claim names no repository, because the claimant holds no repository
id. The claim public key is the selector: `Agent/ClaimResponder` re-attributes
every repository recorded against it and names them in
`ReplicationClaimAccepted`, which is also the list the claimant could not have
known to ask for. `ReplicaOwnerStore.Reattribute` is the first writer in that
ledger that changes a fingerprint, and the one place the "already stored here
for another peer" rule is set aside — on proof the ledger itself cannot check,
since it holds no cryptography.

Gating on the negotiated `replica-claim` feature is safe in a way it was not
for `signed-retention` ([ADR-0059](0059-session-bound-deletion-authority.md)):
withholding it can only make the destination refuse, so a party that omits it
is asking for less authority rather than more. A destination that does not
offer it refuses by name, so the half of the pair that needs updating is
identified rather than guessed at.

### What is still not built, said plainly

~~**§3's operator re-attribution is not built.**~~ Built since
([Amendment 3](#amendment-3-2026-09--the-operators-re-attribution-is-a-stated-verb)).
The rest of this paragraph stands as the reason it is needed: a replica
attributed before the claim key existed has no key to check against. It
self-heals the moment an updated source makes one more offer, because
`TryAttribute` fills an absence — but if the machine died before that offer,
there is nothing, and §3's verb is the only answer.

**§4 is untouched**, and §5 still says why: the kit a service builds is an
installation kit, and carrying one shape per set is a larger change to a
printed artefact than this record scoped. The decision above does not reopen
it — the claim needs nothing new in the kit, only the salt and parameters an
installation kit already carries.

**A passphrase change would invalidate every recorded claim key.** Nothing in
the product rotates a passphrase today, so this costs nothing now. It is a
constraint on whoever adds one: rotation must re-publish the claim key, or
claims made before it stop verifying.

## Amendment 2 (2026-09) — the claim takes the passphrase and nothing else

Slice 12's decision is that the passphrase is the recovery credential and the
recovery kit is withdrawn ([ADR-0014 Amendment 1](0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)
took format 1 first; the kit follows). Amendment 1's ceremony rested on the kit
in one place: the claimant derived its claim key from the passphrase and *the
kit's* salt. Without a kit, a rebuilt machine holds a passphrase and nothing
else, and the salt it needs is inside the replica — behind the very
attribution gate the claim exists to pass.

### The destination serves the derivations

The ceremony becomes two phases in one session
([03 §6](../../specifications/peer-protocol/03-replication.md#6-the-claim)):

1. The claimant sends an empty `ReplicationClaimOpen`.
2. The destination answers `ReplicationClaimParameters`: the **distinct**
   `(salt, Argon2id costs)` pairs behind every replica it holds whose
   attribution carries a claim public key, read from each replica's own
   descriptor, sorted by salt, at most 16.
3. The claimant derives one claim key per pair — Argon2id runs after the
   dial, because the inputs came over it — and sends one `ReplicationClaim`
   with one entry per pair, all over the same session-bound bytes.
4. The destination verifies every entry, collects every match, and only then
   decides: re-attribute all matches and answer `ReplicationClaimAccepted`,
   or refuse identically for "nothing matched" and "a signature is wrong".

The `replica-claim` feature is **redefined, not versioned**: nothing outside
this repository ever spoke the one-message shape, which was unreleased. A
claim arriving as the first payload frame is refused as `malformed`, so a
peer speaking the old shape learns that rather than being told its key is
unknown.

### What this hands a paired peer, for the record

To a peer that is **paired** — and only such a peer, since the parameters are
a payload of an authenticated session — the destination reveals how many
installations have claimable replicas here, their public salts and their KDF
costs. That is exactly what such a peer could learn by holding any one of
those replicas: a descriptor is served unencrypted within an authorised
retrieval. It does **not** reveal repository ids, sealing public keys, or
which fingerprint each pair belongs to. A salt without a verifier beside it is
no offline oracle for the passphrase; the only oracle is the claim, one per
session, refusing identically.

The cost, stated: at a peer, a wrong passphrase reads as *no replica here is
claimable*, not *wrong passphrase*. Nothing on the claimant's side can tell
the two apart, and the destination must not. A claimant can only be told the
latter with one of its own archives mounted, where the sealing public key in
the descriptor verifies the passphrase offline.

The reader caps what the destination may ask for — memory to 1 GiB,
iterations and parallelism to 64 — and refuses an entry outside them as
`malformed` rather than clamping it. The claimant runs Argon2id on parameters
the destination chose, and a destination naming a terabyte of memory would be
naming a denial of service.

### Alternatives considered here

**Serve `repository-format` through retrieval to a paired peer**, so the
claimant reads each descriptor itself. Rejected: the descriptor carries the
sealing public key, which is a real offline wrong-passphrase verifier, and it
would hand every tenant's to a non-storing pair.

**A constant-salt claim key**, derived from the passphrase alone so no salt
is needed. Rejected: a product-wide precomputation target for the one key that
re-points ownership.

**Keep a kit for the claim alone.** Rejected by the owner's decision: one
credential, and the product does not ask a person to keep an artefact whose
only purpose is to carry sixteen public bytes the peer already holds.

### Decision 4 closes

The set's shape was to travel in the kit. There is no kit; the set is
re-declared after a rebuild, and the flow that would make that cheap — add an
existing destination, discover its archives by descriptor, adopt them under
their original ids with the passphrase — is the named follow-up, since built
as [ADR-0061](0061-adopt-a-destinations-archives.md). §4 is
**will not do** as written, and the *Negative* consequence about a kit that
goes stale goes with it.

## Amendment 3 (2026-09) — the operator's re-attribution is a stated verb

§3 named the case the claim cannot reach and left the verb unspecified. It is
now specified and built, on three surfaces with one logic behind them
(`Agent/ReplicaReattribution`), and the record says what it is, what it
refuses, and the one limit it has.

### What it is

`list_replica_attributions` (contract 1.31) answers every replica stored here
with its owner's fingerprint and pairing label and whether a claim key is on
record — `claimable` — with the key itself never crossing.
`reattribute_replica {repository_id, fingerprint}` points one replica at a
different paired device and answers the ordinary `configuration_change`,
saying whom it now belongs to and whom it was attributed to. The same verb is
`fallbackplan-agent reattribute --state <dir> --repository <hex> --to
<fingerprint>` at the destination's shell, and a Re-point control in the
"Replicas stored here" table on its console. A prefix of the fingerprint
resolves exactly as `unpair`'s does, and a re-point raises a notice,
`replica-reattributed:<id>`, that is never auto-resolved: an attribution moved
by hand is a fact the next person reading this machine should see.

Building it moved one thing first. The attribution ledger the listener served
from was one the listener opened for itself; a verb on the service would have
opened a second instance over the same file, and the two would each have
written the whole file from their own picture — the override moving the file
while the live retrieval gate went on refusing from what it read at start.
The ledger is therefore the runtime's (`ServiceRuntime.ReplicaOwners`) and
the listener borrows it, so what the operator re-points is what the gate
consults, without a restart. `Hosts.Tests/ReplicaReattributionTests` proves
this by retrieval rather than by reading the file.

### What it refuses, in order

The id's shape (the directory name under `replicas`); a repository nothing
here is attributed to — the operator's own disk, so [07 §4](../../specifications/peer-protocol/07-retrieval.md#4-authorization)'s
reconnaissance rule does not apply and the answer is plain; a device not
paired here ("pair it here first"); an ambiguous prefix; a device paired only
as a destination this machine stores at, which holds nothing here and must
not gain a retrieval gate; and — last, because it is the one that matters —
**a replica that carries a claim key**. Its owner can claim it with the
passphrase (Amendment 2), and an operator who could bypass that proof would
make the weakest path stand in for the strongest on every replica, not just
the orphaned one the override exists for. §3's own argument, applied to §3's
own verb.

It is Owner-only in the authenticating gate, beside `restart_service`, refused
before any account exists for the same reason, and local callers only: whose
replica this machine holds is its own operator's decision, not a paired
console's.

### The one limit

The agent's verb goes through the running service when one is listening — the
`notices` shape, for the reason above — and directly to the ledger when none
is. Once the installation has accounts, the service's socket answers only a
signed-in owner, and the shell verb carries no session. It does not then fall
back to the file, which would be the race the routing exists to avoid; it
prints the service's refusal and the two honest ways on: the console's
control, or stopping the service and running the verb again. Pinned by a test
that stands the gate in front of the handler and checks that neither the
runtime's ledger nor the file moved.

## Amendment 4 (2026-09) — a claim is held until the destination's operator acknowledges it

Amendment 2's claim re-pointed an attribution outright, and from that moment
the claimant could instruct retention like any owner. The record this one
superseded had decided otherwise, in its seventh decision: reading is
unattended and deleting is not ([ADR-0070](0070-replica-claim-after-total-loss.md)
decision 7). The peer protocol carried that across ([07 §5.9](../../specifications/peer-protocol/07-retrieval.md#59-what-a-claim-does-and-does-not-carry),
[06 §3](../../specifications/peer-protocol/06-retention.md#3-what-the-spoke-validates)),
and so did the threat model ([T-21](../threat-model.md#t-21-a-stolen-passphrase-claims-a-peers-replica)).
The ceremony built here did not. FR-DR-005 is that property, and it is now
built on this record's ceremony rather than the superseded one's.

### What it is

A claim that moves an attribution is **held**. The ledger records it as
awaiting acknowledgement (`Application/ReplicaOwnerStore`'s `Claim`, beside
the operator's unheld `Reattribute`). A re-claim by the device that already
owns the replica moves nothing and holds nothing, and the operator's own
re-point (Amendment 3) is not held, because the operator is the person the
hold waits for.

Every claim that moves an attribution raises a durable notice,
`replica-claimed:<id>`, naming the claimant, the former owner and the two
ways to answer it. It is raised after the ledger moves and before the
claimant is told the claim succeeded, so nothing the claimant learns runs
ahead of what the operator is shown.

While the hold stands, a retention instruction for the replica is refused
whole, as `terms_refused`, before any page of it is weighed. The refusal
names the unacknowledged claim within the 256 bytes a refusal's reason
carries, because that is all the claimant sees, and nothing is deleted.
Reading is untouched, and so is pushing: the rebuilt machine restores, adopts
and backs up while the far household sleeps.

The acknowledgement is `acknowledge_replica_claim {repository_id}` (contract
1.41), `fallbackplan-agent acknowledge-claim --state <dir> --repository <hex>`
at the destination's shell, and an Acknowledge claim control on the console,
beside the replica's row and beside the claim's notice. It takes the same gate
as Amendment 3's verb: Owner-only, refused before any account exists, local
callers only. It resolves the notice, and from then on the claimant's
instructions are served like any owner's, still held to its grant's floor.
The listing says which replicas are held (`claim_awaiting_acknowledgement`).

### Acknowledging the notice is not acknowledging the claim

The notice has its own Acknowledge, as every notice does, and it says only
that the notice was seen. It releases nothing. The console offers an
"acknowledge all" for notices, and a hold that a sweep of the notice list
could release would be a hold nobody looked at. The notice's text and the
console's control both name the difference.

### What building it moved first

The listener raised its notices by opening the notice ledger afresh beside
the one the runtime holds. That ledger keeps its list in memory and writes it
whole, so the listener's notices were a second copy: the running service
never listed them until it restarted, and its next write of its own dropped
them. A claim's notice could not be allowed that fate. The listener now raises
into the runtime's ledger (`ServiceRuntime.Notices`), as Amendment 3 made it
serve from the runtime's attribution ledger. The same move fixed the same loss
for the two notices it already raised, an invite redeemed and a peering
ended.

### The limit

A friend who never acknowledges leaves the claimant unable to age its replica
there. At the claimant, that is a destination refusing retention with the
reason in its words, which is the stated cost: it is preferred to a stolen
passphrase deleting a household's last copy unattended. An attacker who holds
the passphrase *and* the operator's acknowledgement ages the replica within
the floor, which is the owner's own authority. T-21 records that residual,
and nothing the recovery model preserves could decide between the two.

## Amendment 5 (2026-10) — a write-only installation is armed at setup

Open question
[Q23](../open-questions.md#q23--arming-disaster-recovery-on-a-write-only-repository)
asked how a write-only set arms its disaster recovery when its service never
holds the passphrase, and offered three answers. It was written against
[ADR-0070](0070-replica-claim-after-total-loss.md)'s design, in which each
destination minted a token and the claim key was derived from the passphrase
and that token. Under that design, only a session that happened to run while
the passphrase was present could register the key.

Amendment 1 had already answered it, without saying so. The claim key is the
installation's. It is derived once, at setup, when the passphrase is present,
and its public half is kept in the write credential the service runs on.
Every offer publishes it
([03 §3.1](../../specifications/peer-protocol/03-replication.md#31-replicationoffer),
key 5). Nothing has to coincide with the passphrase being present, and none of
Q23's three answers is needed.

### The evidence

`Hosts.Tests/PeerClaimTests` takes the order the token design could not
survive:
1. provision the installation;
2. clear the passphrase from everything the process can reach;
3. pair a peer and configure it;
4. back up to it;
5. destroy the machine;
6. claim with the passphrase alone, and open the replica.

It runs for a staging set and for a direct-ship set, because they arm by
different offers. A staging set arms only by its sync's. A direct-ship set
arms by its ship sink's as well, and a destination fills an absence from
whichever offer comes first. The test passes in both shapes, and Q23 closes
on it.

### What the merge left behind

ADR-0070's status history says its implementation "is removed rather than
carried across". Its specification text and three pieces of code were carried
across anyway. They are removed now:

- **Peer-protocol 03 §3.2.1 and the inventory's key 4,** which carried the
  token and had the source register a credential in reply. Key 4 is reserved,
  and a reader skips it.
- **Peer-protocol 07 §5.1–5.8,** the token ceremony. Its message numbers
  278–281 collided with chunk possession and with repair
  ([ADR-0100](0100-a-peer-replaces-what-its-own-check-finds-damaged.md)).
  The sections are withdrawn, and §5.9, which this record's Amendment 4
  relies on, is kept where it is.
- **`ReplicationInventory.ClaimToken`, `ArchiveHandle.OpenedWithPassphrase`
  and `PeerSession.TranscriptHash`.** Nothing set, read or answered any of
  them.

### What the token was for, and what does that job now

The token separated one destination's claim key from another's, so that a
proof captured at one would be inert at the next. The installation's key is
the same at every destination, so separation now rests on the session
binding of [03 §6.2](../../specifications/peer-protocol/03-replication.md#62-replicationclaim-and-replicationclaimaccepted).
A claim signs the session identifier, which no other connection shares, at
this destination or any other. A claim signed for another session is refused
in the same terms as a wrong passphrase; the forged case in
`Hosts.Tests/PeerClaimTests` signs for the wrong session. T-21 now says so.

Amendment 1's constraint on rotation stands unchanged: a passphrase change
must re-publish the claim key, or every recorded one stops verifying.

## Consequences

**Positive**

- A peer-only set stops being a set that cannot be recovered, which is the
  shape the product recommends to anyone without a second drive.
- The claim's authority is exactly the passphrase's, so it introduces no new
  secret to lose and no new thing to store.
- A recovered repository can say what it was for, on every destination kind
  rather than only for peers.

**Negative**

- A destination now stores one more durable fact per attribution, and a
  destination that has never seen a claim key must fall back to its operator
  — whose re-attribution ([Amendment 3](#amendment-3-2026-09--the-operators-re-attribution-is-a-stated-verb))
  is a judgement made on their own machine, not a proof, which is why it is
  refused wherever a proof exists.
- ~~The kit gains state that goes stale.~~ Closed with §4
  ([Amendment 2](#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else)): there is no kit.
- A paired peer learns the salts and KDF costs of every claimable installation
  here, and a wrong passphrase at a peer reads as "nothing claimable"
  ([Amendment 2](#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else)).
- Losing the passphrase now loses the claim as well as the plaintext. That was
  already total loss; it is stated because the claim key makes it look like a
  separate capability and it is not.

## Alternatives considered

**Let re-pairing transfer attributions.** The obvious move, and it hands any
repository to anyone who can pair with the destination and name an id.
Attribution exists to stop precisely that. Rejected.

**Prove the claim by producing bytes the destination holds.** Elegant for a
possession check and useless here: the claimant has lost the data, which is
why it is claiming.

**Put the set's shape in the repository.** Simplest to keep current, since
every publication would refresh it, and it puts each destination's address
list inside every replica — including the replica held by a peer on that list.
FR-DEST-006 forbids it, correctly. Rejected.

**Leave configuration recovery to the operator's memory.** What happens today.
It works for one set with one root and fails for the person who had eleven, in
the week they are least able to reconstruct them.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Amended (related) | [ADR-0031 Amendment 13](0031-exception-messages-are-resources.md#amendment-13-2026-12--the-peer-exchanges-lines-are-resources): what a re-pointed replica and an acknowledged claim say, and the notice a claim raises, are resources. An owner is named by its label and fingerprint while it is paired here and by its fingerprint after, as before. |
| 2026-10 | Amended (write-only armed) | [Amendment 5](#amendment-5-2026-10--a-write-only-installation-is-armed-at-setup): Q23 closes, because Amendment 1's installation key arms a write-only installation at setup, and `Hosts.Tests/PeerClaimTests` claims back from a destination paired after the passphrase left the service. The superseded token design's specification text (peer-protocol 03 §3.2.1, 07 §5.1–5.8) and its three leftover code members are removed; inventory key 4 is reserved |
| 2026-09 | Amended (claims held) | [Amendment 4](#amendment-4-2026-09--a-claim-is-held-until-the-destinations-operator-acknowledges-it): a claim that moves an attribution is held until the destination's operator acknowledges it, FR-DR-005 and ADR-0070's decision 7 carried onto this record's ceremony. The ledger's `Claim` records the hold, `Agent/ClaimResponder` raises the notice before answering, `Agent/ReplicationResponder` refuses the claimant's retention whole until the acknowledgement, which is contract 1.41's `acknowledge_replica_claim`, the agent's `acknowledge-claim` and the console's Acknowledge claim control. The listener raises into the runtime's notices. `Hosts.Tests/ClaimedReplicaRetentionTests`, `Hosts.Tests/ClaimAcknowledgementTests`, `Application.Tests/ReplicaOwnerStoreTests`, `Hosts.Tests/UnpairCommandTests`, `Web.Tests/ConsolePairingScriptTests` |
| 2026-09 | Amended (§3 built) | [Amendment 3](#amendment-3-2026-09--the-operators-re-attribution-is-a-stated-verb): the operator's re-attribution is `reattribute_replica` / `list_replica_attributions` (contract 1.31), `fallbackplan-agent reattribute` and the console's Re-point control, with `Agent/ReplicaReattribution` behind all three and the ledger now the runtime's (`ServiceRuntime.ReplicaOwners`); refused by name for a replica that carries a claim key. `Hosts.Tests/ReplicaReattributionTests`, `Hosts.Tests/AgentPairingVerbsTests`, `Web.Tests/ConsolePairingScriptTests`. Every decision of this record is now built or closed |
| 2026-09 | Amended | The intent of §4 is met otherwise: the set's shape travels in the archive's policy manifest and a rebuilt machine adopts a claimed replica back under its original ids ([ADR-0061](0061-adopt-a-destinations-archives.md)); `Hosts.Tests/PeerAdoptionTests` runs the drill after the claim. §3's operator re-attribution remains unbuilt |
| 2026-09 | Amended (passphrase only) | [Amendment 2](#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else): the kit is withdrawn, so the claimant holds the passphrase and nothing else. The ceremony is two phases in one session — `ReplicationClaimOpen`, `ReplicationClaimParameters` (the destination serves the distinct KDF salts and costs behind its claimable replicas), a multi-entry `ReplicationClaim`, `ReplicationClaimAccepted` — with `replica-claim` redefined rather than versioned. `Protocol/PeerReplicationMessages`, `Agent/ClaimResponder` and `Cli/CliApplication` carry it; `Hosts.Tests/PeerClaimTests` runs the drill with the state directory destroyed. §4 closes as will-not-do |
| 2026-09 | Amended | The `fbp/claim/v1` root went with format 1 ([ADR-0014 Amendment 1](0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)); the installation's claim key is the only one |
| 2026-09 | Amended (derivation and ceremony) | Decisions 1–3 built. [Amendment 1](#amendment-1-2026-09--the-claim-key-is-the-installations-and-the-ceremony-is-one-message) records two changes the attempt forced: §1's repository-derived claim key is unreachable by a claimant that has lost the repository, so the key is derived from the **installation** (`fbp/claim/v2`, with `fbp/claim/v1` for a format-v1 kit); and §2's nonce round trip is replaced by the session identifier from [ADR-0059](0059-session-bound-deletion-authority.md), with the claim naming no repository because the claimant holds no repository id. `Protocol/PeerReplicationMessages`, `Agent/ClaimResponder`, `Repository/RecoveryKitClaim` and `Application/ReplicaOwnerStore` carry it; `Hosts.Tests/PeerClaimTests` runs the drill. §3's operator re-attribution and §4 remain unbuilt |
| 2026-09 | Proposed | In response to the 2026-09 architecture review's R2. Nothing is built: decisions 1–3 need a peer-protocol message, a new derivation and a ledger field; decision 4 was attempted and found to need the *installation* kit to carry a shape per set, because the per-repository builder has one caller and no configuration to read. The attempt did land one fix — `Repository.Format/RecoveryKit` — where the kit's version number doubled as its shape discriminator and would have misread the next version as an installation kit |
