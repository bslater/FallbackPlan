# ADR-0012 — Storage provider contract

**Status:** Accepted (amended) · Partly implemented — see [implementation status](../implementation-status.md#by-decision)
**Date:** 2026-08
**Requirements:** NFR-PORT-004 (amended by [Amendment 8](#amendment-8-2026-11--a-store-in-front-of-others-lists-in-key-order): a store in front of others lists in key order, as each of them does), NFR-REL-005, NFR-COMP-005 (amended by [Amendment 13](#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read): a listing is held to its promises as it is read, and by [Amendment 14](#amendment-14-2026-12--a-peers-listing-is-held-to-its-promises-as-it-is-read): a peer's too), FR-REP-002, FR-QUOTA-001 (amended by [Amendment 7](#amendment-7-2026-11--a-local-destination-with-no-room-left-says-so): a local destination with no room left says so); FR-DEST-001 (amended by [Amendment 6](#amendment-6-2026-11--a-local-destination-on-a-drive-that-holds-no-links): a local destination on a FAT32 or exFAT drive is written and read as any other)
**Review finding:** [H7](../review/2026-08-architecture-review.md#h7--the-sample-interfaces-contradict-the-requirements-they-illustrate)

---

## Context

`IObjectStore` is the boundary between the repository engine and every storage backend. The proposal's sketch was explicitly conceptual, but three of its properties were semantic rather than cosmetic, and each encodes a decision that gets expensive to reverse once several providers are implemented against it.

1. **`PutAsync(ObjectKey, Stream, …)` cannot be retried.** After a failed upload the stream is partially consumed, and the caller — who has been streaming encrypted segment records through it — usually cannot reproduce it. Yet NFR-REL-005, throttling handling, and FR-REP-003 all assume retry. Left ambiguous, each provider invents its own buffering workaround and they differ.
2. **Errors are exceptions.** Nothing returns a status, so conditional create — the primitive publication depends on — reports "already exists" by throwing. That makes the most common *expected* outcome an exception path, contradicting NFR-PORT-004.
3. **Continuation is expressed twice.** `IAsyncEnumerable` already models resumable iteration; a continuation-token parameter beside it means every provider must decide which wins.

## Decision

```csharp
public interface IObjectStore
{
    StoreCapabilities Capabilities { get; }

    ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken ct);

    ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken ct);

    ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken ct);

    IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken ct);

    ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken ct);
}

public enum PutOutcome { Created, AlreadyExists, PreconditionFailed }
```

1. **Content is a re-openable factory.** The caller guarantees it can produce the content again; the provider may call it as many times as its retry policy requires.
2. **Expected outcomes are results; faults are exceptions.** `Created`, `AlreadyExists`, `PreconditionFailed` are results. Network failure, authentication failure, and provider errors remain exceptions.
3. **Continuation belongs to the enumerator.** Callers needing to persist a position across process restarts read a resume token from `ObjectEntry`.
4. **Capabilities are probed once** and exposed as a property, never on the data path.

### The core assumes nothing

No filesystem rename. No strong listing consistency. No provider checksums. No mutable objects. Each is absent from at least one provider we intend to support, and designing around their absence is why the format works on all of them.

Two capabilities change engine behaviour rather than merely informing it: `ConditionalCreate = false` (publication relies on unique final identifiers instead) and `RangedReads = false` (restore fetches whole blobs, and the restore plan reports the cost up front rather than surprising the user with a slow transfer).

## Consequences

**Positive**

- Retry semantics are stated once, in the contract, rather than reinvented per provider.
- Conditional create — used on every publication path — stops being an exception path.
- Callers cannot accidentally depend on capabilities a provider lacks, because the capability is visible.

**Negative**

- Callers must supply re-openable content, which occasionally means spooling to disk before upload. The blob spool already does this ([`../architecture/02-repository-format.md` §5.3](../architecture/02-repository-format.md#53-spooling-and-sealing)), so the cost is already paid.
- `StoreCapabilities` will grow as providers are added. Additive, and better than discovering the difference at runtime.

## Contract suite

A provider is not supported until it passes, including the simulated-fault cases: conditional creation · range reads · interrupted upload · listing pagination · duplicate writes · stale metadata · eventual-visibility simulation · deletion batching · retries and throttling · checksum mismatch · credential expiry mid-operation · multipart abandonment and cleanup · object-size limits · disk-full and quota exhaustion.

The eventual-visibility and quota cases matter most: the engine's correctness arguments explicitly depend on handling both, and neither reproduces reliably against a real provider on demand.

## Alternatives considered

**Seekable-stream requirement instead of a factory.** Simpler, but forces every caller to materialise content as a seekable stream even when it could be regenerated more cheaply.

**Result types for everything, no exceptions.** Rejected as noise: it forces every caller to handle transport faults inline where an exception is the right tool.

**Provider-specific interfaces.** Rejected — it is how provider capabilities leak into repository semantics, which NFR-COMP-005 forbids.

## Amendment 1 — the concrete shapes, as implemented (Wave A6)

The first implementation (`FallbackPlan.Storage.Abstractions` + the local filesystem provider) fixed the supporting-type shapes this ADR named but did not define. Recorded here because the next provider author will look here first:

- **`ObjectKey` grammar** — one or more `/`-separated components of `[a-z0-9._-]`, no component starting with `.`, component ≤ 255 chars, total ≤ 1024. Traversal (`..`) and hidden paths are *unconstructible*, which is the first line of the local provider's path-safety defence; providers get the same guarantee for free.
- **Immutability at the contract level** — a put against any existing key reports `PutOutcome.AlreadyExists` (never overwrites, never throws), unconditionally: store objects are immutable (spec 01 §4) and the idempotent-retry read of §2.2 applies to the unconditional path too. `PutConditions.IfNotExists` exists for providers whose conditional-create needs to be explicit; `PreconditionFailed` is reserved for genuinely conditional operations arriving with later providers.
- **Results** — `GetMetadataResult` (found/not-found + `ObjectMetadata(Length, LastModified?)`), `OpenReadResult` (`Found`/`NotFound`/`RangeNotSatisfiable`, disposable, owning the stream when found), `DeleteResult` (`Deleted`/`NotFound`/`PreconditionFailed`).
- **Listing** — ordinal key order is part of the contract; `ObjectEntry.ResumeToken` is opaque (the local provider uses the key itself) and `ListOptions.ResumeAfter` resumes strictly after the token's entry across enumerator instances and process restarts.
- **Local provider durability** — contents are flushed to disk before the temp-to-final rename publishes an object; the directory *entry* is best-effort (no directory fsync in .NET), which is acceptable because write intents and publication ordering (Waves C–D) make entry loss detectable.

The contract suite named below now exists as `ObjectStoreContractTests`, inherited per provider; the simulated-fault cases (throttling, credential expiry, eventual visibility, quota) remain to be added alongside the first remote provider.

## Amendment 2 (2026-08) — the contract is also the fan-out seam

[ADR-0034](0034-hub-and-spoke-destinations.md) makes every destination an
object store holding a whole-archive replica, which promotes this contract from
"the engine's storage boundary" to **the seam the hub copies archives across**:
a store-to-store copier reads from the staging archive's store and writes to a
destination's through nothing but this interface. That is the design working as
intended — a cloud provider becomes a destination kind by implementing
`IObjectStore` and passing the contract suite, with no fan-out code knowing
which kind it is — and it firms up two obligations that were latent:

- **`DeleteAsync` gets its first production caller** in hub-planned retention
  against local-path destinations, so the deletion semantics of Amendment 1
  (`Deleted`/`NotFound`/`PreconditionFailed`) stop being test-only surface.
- **The copier's ordering discipline is a caller obligation, stated here:**
  objects are copied in dependency order (blobs before the metadata that
  references them, heads last) and deleted in the reverse, so a destination
  interrupted at any byte is a lagging-but-valid replica, never a corrupt one.
  The contract itself stays order-free; the guarantee is the copier's, built on
  `PutOutcome.AlreadyExists` idempotency.

The simulated-fault cases the contract suite still lacks — throttling,
credential expiry, eventual visibility, quota — remain scheduled with the first
remote provider, and matter more now that a provider failure is a destination
failure a status matrix must classify.

## Amendment 3 (2026-09) — the capabilities are read, and one promise is withdrawn

This record has said since it was written that two capabilities "change engine
behaviour rather than merely informing it": `ConditionalCreate = false`, where
"publication relies on unique final identifiers instead", and
`RangedReads = false`, where "restore fetches whole blobs, and the restore plan
reports the cost up front". **Neither behaviour was ever built.** Every reader
of `Capabilities` in the product asked for `MaximumObjectSize`, and
`ListingConsistency` — the capability the correctness arguments lean on
hardest — was read by nothing at all.

**The withdrawal.** Those two alternative engine paths are not built and will
not be. Every provider this product intends to support has had conditional
create since 2024 (S3 `If-None-Match: *`, Azure `If-None-Match`, MinIO), so
they would be dead code guarding a case that does not arise, and a decision
record promising behaviour the code does not have is worse than a stated
incapacity. In their place the engine **checks**: `Repository/StoreAdmission`
answers why a store cannot be used, and `Repository/RepositoryLifecycle`
refuses by name on every create and open path.

Three things about that gate are decisions rather than details.

**It lives beside the engine, not beside `IObjectStore`.** The requirement
belongs to the consumer; an abstraction that stated what its consumers need
would have stopped being one, and the next consumer's needs would have had to
go there too. It is also not a seam in the service layer, because there is
none — `new LocalFileSystemObjectStore(...)` appears at twenty-three sites
across four projects, and a gate called at twenty-three sites is a gate that
will be forgotten. `RepositoryLifecycle` is the one place an arbitrary store is
handed to the engine.

**Reading and writing ask different questions.** A reader never puts, so
conditional create is nothing to it, and one real store here has no put at all:
a peer's replica over the retrieval session
([07 §1](../../specifications/peer-protocol/07-retrieval.md)), which is what an
adoption or a restore from a peer opens. A single requirement refused peer
adoption outright — `Hosts.Tests/PeerAdoptionTests` went red the first time the
gate ran — so the caller states its `StoreUse`, defaulting to writing because
that is the direction that fails closed.

**Discovery is not gated.** `ReadDescriptorAsync` is credential-free and
read-only ([ADR-0061](0061-adopt-a-destinations-archives.md)), and refusing a
store before the product can say what it found would help nobody.

**Listing consistency is now load-bearing too, and what it gates is deletion.**
Collection reasons from **absence** end to end — a blob is garbage because
nothing reachable names it, and what is reachable is what a listing of
`snapshots/` could enumerate. Against a store that cannot promise a listing
reflects what it holds, absence is not a fact, and a snapshot the listing has
not caught up to is indistinguishable from one that was never written: it
decodes perfectly, so it vetoes nothing, while its blobs read as fully dead.
Measured, three protected snapshots, newest concealed from `snapshots/` alone:
a pass that would have deleted nothing proposed two blobs and wrote the
tombstones. So `Retention/CollectionPlanner` vetoes on anything but
`Strong`, and `Retention/DestinationConvergence` refuses to build a keep-set
from such a listing — the same reasoning executed at a destination that may
hold the only other copy. Operations that reason from **presence** are
untouched and were pinned rather than changed, because they survive: a
replication pass re-offers and is refused, a stale head collides, an unseen
delta is an unresolved gap.

**The obligations this leaves.** The veto is not a permanent answer, and
lifting it needs an attested witness of completeness for the snapshot plane —
something that says "there are N snapshots" without enumerating them. The
catalogue cannot be it: it is a cache, and this design has always said it is
never the authority a deletion hangs off. ~~Second,
`Agent/DestinationShipSink.Capabilities` forwards the local metadata store's,
so a sink shipping to remote destinations reports the local filesystem's
promises; harmless while every destination is a local path, and owed as the
**intersection** of the metadata store's capabilities and every destination's
before one is an object store.~~ *(Done — Amendment 4.)* Third, this record stays *Proposed* for the
reason it always has — the second provider that disagrees with the contract
has not been written, and the eventual-visibility fault case is now an
instrument (`TestSupport/LaggingObjectStore`) and an answer rather than a
scheduled item, but still not a provider.

### Amendment 4 (2026-09): a store that stands in front of others promises the weakest answer they give

Amendment 3 recorded the ship sink's forwarded capabilities as owed and the
slice that recorded it deliberately did not fix them, on the grounds that
doing so would be a change with no test that could fail. That was true and
stopped being true in the same slice: `TestSupport/DegradedObjectStore`, built
there to drive the admission gate, is a store that promises less while
delegating everything — which is exactly the destination this rule needs.

`Storage.Abstractions/StoreCapabilities.Intersect` is the rule.
`Agent/DestinationShipSink` computes it once, where a run's targets are
resolved, over the metadata store's capabilities and every target's. Outside a
run it answers the metadata store's: nothing is being shipped and there is
nothing to promise less. A destination dropped mid-run is deliberately not
recomputed — dropping one can only remove a constraint, so the cached answer
stays at least as conservative as the survivors', which is the direction that
cannot mislead.

Booleans **and**. The listing consistency is the laggiest. The object and
metadata ceilings are the smallest accepted anywhere. The minimum storage
duration is the **longest** wait, being the one numeric member where weakest
means larger — a caller planning around early-deletion charges has to satisfy
every target.

`ArchivalTiers` is **or**ed, and the asymmetry is a decision rather than a
slip. It is a hazard, not a promise: it says rehydration latency applies.
Intersecting it away would have a fan-out claim that nothing it writes
archives while one of its targets does, which is the opposite of the
conservative answer every other member gives.

> **2026-10 ([ADR-0103](0103-a-restore-plan-names-what-is-held-only-in-an-archival-tier.md)).** The S3-compatible and Azure Blob providers now declare it, and `ObjectMetadata` says which object a store holds only in an archival tier. A read of one is refused with `Storage.Abstractions/StoreObjectArchivedException`, and a restore's plan names what every copy holds archived.

**The find, and why it belongs in this record.** With the sink telling the
truth, thirty-three tests went red at once: both peer adapters declared
`MaximumObjectSize = 0` — not as a statement, but by leaving the member at its
struct default — so every direct-ship run to a peer validated its capture
policy against a ceiling of nought and refused itself. It had been invisible
for exactly as long as the sink forwarded somebody else's answer. That is the
second defect of this shape in two slices (Amendment 3 found `PeerShipStore`
declaring no conditional create while implementing one), and both say the same
thing about this contract: **a capability nobody reads is a capability nobody
has to get right.** Making one load-bearing is what makes the declarations
true, and it finds the untrue ones by breaking.

Both adapters now declare what a local path declares, because the peer wire
sets no ceiling of its own — `ReplicationObject` carries a u64 length and
chunking is the transport's business. Declaring the format's own limit was
considered and rejected: it would turn another layer's constant into a promise
this adapter cannot keep updated.

## Amendment 5 (2026-10) — the revisit: three providers, and the faults this record named

This record asked to be revisited once two providers were implemented. There
are three: the local filesystem, an S3-compatible store
([ADR-0091](0091-an-s3-compatible-destination.md)) and an Azure Blob
container ([ADR-0093](0093-an-azure-blob-destination.md)). The question the
revisit asks is whether the contract held against providers that disagree
with it. It did. Each network provider bridges its API to the contract
inside itself: a 409 and a 412 are both read as `AlreadyExists`, a range is
asked in a header, a listing pages by a marker. Nothing above the contract
learned which API it was speaking. The decision is accepted.

The revisit changed two things the contract left unsaid, and found one cost
the code had been paying without anyone seeing it.

**A resume token is its entry's key.** Amendment 1 called the token opaque.
Every store has always made it the key, and the peer retrieval wire depends
on that: a page resumes after a key the far side keeps
([07](../../specifications/peer-protocol/07-retrieval.md)). So the contract
now says it. `ListOptions.ResumeAfter` takes any key and resumes strictly
after it in ordinal order, whether or not an object still has the key. A
provider asks its store to start there rather than reading the pages before
it: S3's `start-after`, and List Blobs' `startFrom` from version 2023-05-03,
which includes the key itself and so is asked for one entry more. The shared
suite holds every provider to it (`Storage.ContractTests/ObjectStoreContractTests`),
and each network provider's own tests check that the request carries the
position.

**What that found.** The deep sweep listed every blob for each segment it
read, and sorted them itself, believing the contract promised no order. The
contract has promised ordinal order since Amendment 1. The note the sweep
cited, in the copier, says only that the copier makes no use of the order.
At a store, where each listing page is a request its owner pays for, a
circuit over n blobs asked for about n²/4,000 pages: some 2.5 million for an
archive of 100,000 blobs. A segment now lists from its cursor and stops one
key past its budget, the key that says whether the circuit goes on. That is
a page a segment, beside the one that checks the replica is there. Held by
`Hosts.Tests/ObjectStoreDestinationTests` for both network providers: a
circuit over ten blobs, a segment each, asked for 60 pages before and is
bound to two a segment now.

This is not the Phase 3 exit criterion "no object listing required per
segment", which is about a backup's segments. That one was met by
construction: a backup never lists a store, and a sync lists each of a
replica's planes once, however many objects it copies
(`Replication.Tests/CopierListingCostTests`).

**A refusal is told apart where what a person can do differs** (FR-QUOTA-001).
Before this, everything a store answered that was not an outage became the
same fault, recorded failed. That included a throttle that outlasted a
request's attempts, which told a person to act on something waiting fixes.
The contract's assembly now has:

| Type | Is | The service records |
|------|----|---------------------|
| `Storage.Abstractions/StoreUnavailableException` | the store did not serve, and nothing about the request was wrong | unavailable: a gap that closes itself (FR-DEST-003) |
| `Storage.Abstractions/StoreUnreachableException` | no connection, no answer, after every attempt | unavailable |
| `Storage.Abstractions/StoreBusyException` | an answer, on every attempt, that the store was too busy: a 503 SlowDown, SlowDownWrite or ServerBusy, a 500 OperationTimedOut | unavailable |
| `Storage.Abstractions/StoreFullException` | a 507: no room for the object | unavailable, until room is made |
| `Storage.Abstractions/StoreQuotaExceededException` | a quota the store's owner set would be crossed | failed, with a notice for the person who can raise it |

The second, third and fourth are kinds of the first. The quota is not: it
holds until a person changes something. The sync, the sweep, the probe,
restore and adoption all catch the first where they caught an outage before.
The quota notice is `quota-exceeded:` and the destination's name, and the
next sync that lands resolves it. Each kind's message says what a person can
do.

The codes come from the stores' own sources, not from memory. MinIO's
`cmd/api-errors.go` answers 507 `XMinioStorageFull`, 400
`XMinioAdminBucketQuotaExceeded` and 503 `SlowDownWrite`. Ceph RGW's S3
error table in `rgw_common.cc` answers 507 `InsufficientCapacity`, 403
`QuotaExceeded` and 503 `SlowDown`. Azure Blob has no answer of its own for
a container that is full or over a quota, so that provider tells only the
busy store apart.

**The fault cases this record listed, each answered:**

| Case | Answer |
|------|--------|
| Conditional creation | The shared suite, every provider |
| Range reads | The shared suite |
| Interrupted upload | A put lands whole or not at all. A sync cut off partway is unavailable, and the next one finishes and proves the replica (`Hosts.Tests/ObjectStoreDestinationTests`) |
| Listing pagination | Each network provider's own tests |
| Duplicate writes | The shared suite: `AlreadyExists`, never an overwrite |
| Stale metadata | Both APIs read their own writes. Nothing holds an object's metadata across a request |
| Eventual-visibility simulation | Instrumented by `TestSupport/LaggingObjectStore` (Amendment 3) and now through both network providers: a sync under a retention policy, while the store's snapshot listing lags its writes, deletes nothing a kept snapshot needs (`Hosts.Tests/ObjectStoreDestinationTests`). A sync deletes only keys a listing shows and the staging archive's keep-set rejects, so an object a listing hides is offered again, never judged absent |
| Deletion batching | Not used. Deletions are one request each, and few |
| Retries and throttling | Each network provider's own tests, and the busy store above |
| Checksum mismatch | The store checks every put's body: an S3 signature covers its SHA-256, and an Azure put carries its MD5. A read is checked against the digest sealed into the blob, never against the store's |
| Credential expiry mid-operation | Failed by name, what landed stays, and the next sync finishes (`Hosts.Tests/ObjectStoreDestinationTests`). A shared access signature's own expiry is read and kept to (ADR-0093) |
| Multipart abandonment and cleanup | Not applicable. Neither provider starts a multipart or block upload: every object is one put, inside the single-put ceiling each declares as its `MaximumObjectSize` |
| Object-size limits | `MaximumObjectSize`, read by `Repository/StoreAdmission` |
| Disk-full and quota exhaustion | The table above (`Hosts.Tests/S3DestinationTests`) |

**Two limits, stated.** The direct-ship sink's listing is a union of its
holders: each holder's keys arrive in order, but they are not merged, so the
union is not in ordinal order. Nothing resumes a listing of the sink, and
nothing may until it merges them. And an Azure account with a hierarchical
namespace sorts `/` before every other character. The one listing the
product resumes against a store is a sweep's listing of blobs, whose keys
all have the same shape, so the two orders agree on them.

> **2026-11: the first limit is gone ([Amendment 8](#amendment-8-2026-11--a-store-in-front-of-others-lists-in-key-order)).** The sink merges its parts, and so does the one store of the same shape that came since, so either may be resumed. The Azure limit stands.

> **2026-12: the second limit reaches further ([Amendment 11](#amendment-11-2026-12--a-listing-resumes-after-any-string-not-only-a-key)).** The sweep's listing of blobs is no longer the only listing resumed against a store. The copier's catch-all sweep resumes past each named prefix across keys of every shape, and on an account with a hierarchical namespace it can pass over a key under a prefix no phase names.

> **2026-12: the second limit is closed by refusal ([Amendment 12](#amendment-12-2026-12--an-account-that-cannot-list-in-key-order-is-refused)).** The Azure provider asks an account whether it has a hierarchical namespace before its first listing and refuses to list from one that has, so nothing the product reads is listed in that order.

## Amendment 6 (2026-11) — a local destination on a drive that holds no links

The local provider refuses a key whose path runs through a linked folder inside its root (Amendment 1; [05 §4.1](../architecture/05-storage-providers.md#41-local-filesystem)). It asked each folder on the path that exists for the link it holds, through `Directory.ResolveLinkTarget`. A FAT32 or exFAT volume holds no links and cannot say so: Windows refuses the request as a function the volume lacks ("Incorrect function"), and .NET throws on that refusal where an NTFS folder answers that it holds none.

A key's first write into a new folder passed, because a folder not there yet is not asked. The next write into the same folder failed. A set may have a removable drive as its only destination (FR-DEST-001), and such a drive is often formatted FAT32. On one, every backup dropped the destination at its second blob, and nothing could be read back from it, since a read takes the same path.

**Decision.** The provider asks a folder for its link only where the folder carries the reparse-point attribute.

- Every link carries it, and .NET reports a Unix symlink with it too, so the guard refuses what it refused before.
- A FAT or exFAT folder never carries it, so it is not asked.

**Built:** `Storage.Local/LocalFileSystemObjectStore`:

- `Storage.ContractTests/Fat32LocalFileSystemObjectStoreContractTests` runs the whole provider contract on a FAT32 volume of its own, a virtual disk mounted on a folder, with a second write into a folder an earlier write made. It runs where an elevated Windows process runs it, as CI's Windows runner is, and is skipped by name elsewhere. Before the change, every case that wrote twice failed.
- `Storage.ContractTests/LocalFileSystemSecurityTests` still refuses a write through a linked folder, on every platform.

**Not done.** exFAT is not tested; it answers the request as FAT32 does.

> **2026-11: tested now.** `Storage.ContractTests/ExFatLocalFileSystemObjectStoreContractTests` runs the same contract, and the same second write, on an exFAT volume of its own, beside the FAT32 one; both stand on `Storage.ContractTests/MountedVolumeContractTests`.

## Amendment 7 (2026-11) — a local destination with no room left says so

Amendment 5 told a store with no room apart for the two network providers: `Storage.Abstractions/StoreFullException`, unavailable until room is made (FR-QUOTA-001). The local provider never answered so.

- **Before a run,** a local destination under the free-space floor is turned away and read unavailable, saying how much is free (FR-DEST-010).
- **Part way through,** a drive that filled answered as any fault did: the platform's own words in a bare I/O failure. A staging set's sync read failed. A direct-ship run dropped the destination as failed, as for a fault a person must fix.

**Decision.** The local provider answers a volume with no room as an object store with none does.

- **The refusal.** A put the volume has no room for is `Storage.Abstractions/StoreFullException`, naming the object and the volume's root, with the platform's words after. No room is ENOSPC on Linux and macOS, and Windows' disk-full and handle-disk-full errors.
- **Nothing is left behind.** What the put spooled is removed first, so the room it took is there again (FR-QUOTA-002).
- **How a destination reads.** A local destination a store with no room refuses reads unavailable, in the store's words, as the floor's does: at a staging sync, and when a direct-ship run drops it, at seeding or at any later put. Any other fault still reads failed. A direct-ship drop for an unreachable or busy store reads unavailable the same way.
- **A test can stand a store in.** The staging sync's local store passes through the service's store decorator, as the direct-ship sink's always has.

**Not done.** A local quota is not told apart: a volume's user quota still reads as any fault does. No served install was seen to meet one.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--a-local-destination-over-its-quota-says-so)).** It is now: a put a volume's quota refuses is `Storage.Abstractions/StoreQuotaExceededException`, and the destination reads as an object store over its quota does.

**Built:** `Storage.Local/LocalFileSystemObjectStore`; `Agent/FanOut`; `Agent/DestinationShipSink`:

- `Storage.ContractTests/LocalStoreFullTests`, on a real volume of a test's own: a small virtual disk where an elevated Windows process runs it, a memory-backed one where Linux's root may mount one.
  - A put larger than the room left is `Storage.Abstractions/StoreFullException` naming the object, and leaves no object and nothing spooled.
  - A put of half the volume after it lands, in the room the refused put gave back.
- `Hosts.Tests/LocalDestinationFullTests`, with a store that answers as a full one does:
  - a staging sync to a local destination that fills reads unavailable, in the store's words;
  - a direct-ship run drops such a destination as unavailable, whether it filled part way through or was full before its first byte.

## Amendment 8 (2026-11) — a store in front of others lists in key order

Amendment 5 stated a limit: the direct-ship sink lists each of its parts in turn, so its listing is not in key order, and nothing may resume one until it merges them. A second store of that shape came since. `Agent/PeerFilledObjectStore`, the archive with a whole peer behind it that a sync reads ([ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)), listed the archive whole and then the peer's blobs.

- **What that would cost.** A reader that resumes after a key is listed only what sorts after it. A key a later part lists, sorting before one an earlier part listed, is never seen. A blob only the peer held, resumed past at the archive's index, was lost.
- **Who relied on it.** Nothing resumes either listing today. The deep sweep, the one reader that resumes against a store, lists a destination, not the sink. The two readers that list the whole of either, the copy back from a destination and the push to a peer, put what they list in buckets of their own, and the sampler keeps its own order.

**Decision.** A store in front of others lists in key order, as each of them does.

- **The merge.** `Storage.Abstractions/ListingMerge` merges listings that are each in key order into one that is, comparing keys ordinally.
- **A key two parts hold** is listed once, as the earliest part lists it. So a store puts first the part that answers for a key. The sink puts its metadata first, then its destinations in read order, then the staging copy awaiting retirement. The peer-filled store puts its archive, then the peer.
- **An early stop** lets go of every part, not only the one being read.
- **What went with it.** Each store kept every key it had listed so far, so as to list a key once; the merge keeps none. Two comments that said a listing of either might come in any order now say why their readers bucket what they list.

**Not done.** An Azure account with a hierarchical namespace still sorts `/` first (Amendment 5).

> **2026-12 ([Amendment 12](#amendment-12-2026-12--an-account-that-cannot-list-in-key-order-is-refused)).** Such an account is refused before its first listing.

**Built:** `Storage.Abstractions/ListingMerge`; `Agent/DestinationShipSink`; `Agent/PeerFilledObjectStore`:

- `Storage.ContractTests/ListingMergeTests`:
  - listings interleaved in ordinal order, where a culture would order them otherwise;
  - a key two hold listed once, as the first lists it;
  - nothing from nothing;
  - every part let go when the reader stops early, and each let go once when it reads to the end.
- `Hosts.Tests/UnionListingOrderTests`:
  - the peer-filled store lists first a blob only the peer holds, and a listing resumed after its second key lists the rest;
  - a direct-ship set's archive, after a real backup, lists in ordinal order with no key twice, and resumed halfway lists exactly the rest.

  Before the change, those three failed. Four more hold what each part answers for, which the rewrite could have lost and no test had held: the archive answers for a blob both it and the peer hold; the peer gives blobs only; the sink takes blobs only from its destinations and nothing else from them, and never lists its own copy of a metadata blob; and a peer that stops answering part way through a listing is named in the failure.

## Amendment 9 (2026-12) — a local destination over its quota says so

Amendment 7 left one condition untold: a volume that holds the account to a quota, a share's or a server's limit for each user. A put the quota refused reached the local provider as any fault does, the platform's words in a bare I/O failure. A sync read failed in those words, with no notice, and a person could not tell it from a damaged disk. FR-QUOTA-001 asks for each condition to be told apart, with its own status and action.

**Decision.** The local provider answers a quota with no room as an object store over its quota does.

- **The refusal.** A put the quota refuses is `Storage.Abstractions/StoreQuotaExceededException`, naming the object and the volume's root, saying to raise the quota or keep less there, with the platform's words after. A quota is EDQUOT, which Linux numbers 122 and macOS 69, and on Windows the storage-quota error, 1295. A volume with no room is still no room (Amendment 7), and any other fault neither.
- **Nothing is left behind.** What the put spooled is removed first, as for a full volume (FR-QUOTA-002).
- **How a destination reads.** A staging sync a local destination's quota refuses reads failed in the store's words and raises the notice an object store's quota raises, one for each destination, for the person who can raise the quota or keep less there. The next sync the destination takes whole resolves it. A direct-ship run drops such a destination as failed, as it drops an object store over its quota. A quota holds until a person acts, so it is not unavailable, as a full volume is.
- **One notice, one way.** The sync's two paths, a local destination's and an object store's, raise and resolve the notice through one helper, so they cannot drift.

**Not done.**

- **A quota answered as a full disk.** A volume whose quota answers a write as a full disk does, rather than with its quota error, is read as a full volume and the destination unavailable: the platform's answer is all the provider has to go on.
- **No real quota is crossed in a test.** Root and an elevated account are not held to one, no runner's volume keeps one, and this container's kernel keeps no quota on a memory-backed volume. The store's reading of each code is held to the platform's own message for that code instead.

**Built:** `Storage.Local/LocalFileSystemObjectStore`; `Agent/FanOut`:

- `Storage.ContractTests/LocalStoreQuotaTests`, on each platform the suite runs on:
  - the code read as a quota is the one the platform names a quota, and the one read as no room the one it names no space;
  - an answer carrying the quota code, as .NET raises one, is `Storage.Abstractions/StoreQuotaExceededException`, naming the object and the volume in the platform's words;
  - one carrying no room is still `Storage.Abstractions/StoreFullException`;
  - any other fault is neither.
- `Hosts.Tests/LocalDestinationQuotaTests`, with a store that answers as one over its quota does:
  - a staging sync reads failed in the store's words and raises the quota notice, naming the destination and the set;
  - once the quota is raised, the next sync is in sync and resolves the notice;
  - a direct-ship run drops the destination as failed, in the store's words.

  Before the change, the first two failed: the sync failed, and no notice was raised.

## Amendment 10 (2026-12) — a local store lists as it walks, one folder at a time

The local provider answered a listing by walking every folder under the
prefix, collecting every key it found and sorting them. Only then did it give
the first. [ADR-0056 Amendment 3](0056-incremental-reconciliation.md#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set)
has a pass read the two stores' listings in step so that it holds no key set,
and measured that on stores that page, as the network providers do. A local
store held the key set for it.

- **What it held.** At scale M's object count, a listing of the data blobs
  held 16.3 MiB until it ended. A convergence between two local stores held
  33.3 MiB.
- **When it answered.** Its first entry came only once the walk had ended,
  0.98 to 1.00 s in.
- **A resumed listing** walked every folder before the key it resumed after.

**Decision.** The local provider lists as it walks.

- **A folder is read when the listing reaches the keys under it.** Its entries
  are sorted as the keys they hold sort: a folder sorts as its name and a `/`
  would. They are taken in that order. A listing holds the names of the
  folders it is inside, one at each depth, and none of the keys it has given
  or has still to give.
- **A folder no wanted key can be under is not read.** That is a folder whose
  keys the prefix rules out, or one whose keys all sort at or before the key
  the listing resumes after. A listing stopped early has read no folder past
  where it stopped.
- **A folder that is a link is not entered.** A read or a put through one is
  refused, by the test the store applies to every key's path, so a key under
  one names an object nobody can reach through this store. On Linux the walk
  this replaced followed such a link and listed what was under it. A file
  that is a link is listed as before, at the link's own length.
- **A folder gone when the walk reaches it holds nothing**, as a search root
  missing when the listing starts lists nothing. It does not end the listing.
- **What is written while a listing is open.** A folder's entries are read
  when the walk enters it. A put into a folder the walk has not reached may be
  listed; one into a folder it has read is not. Neither ends the listing, as on
  every provider that pages.

Measured at scale M's object count, two local stores laid out as empty files
under the same keys as phase-0 §9's stores, three runs of each build, each
pass timed and then run again to read its live set:

| At scale M | Before | After |
|---|---:|---:|
| A listing of the data blobs: live set | 16.3 MiB | 3.0 MiB |
| — its first entry | 0.98–1.00 s | 0.25–0.35 s |
| — its last entry | 1.00–1.01 s | 1.13–1.37 s |
| A listing of the whole namespace: first entry | 0.74–0.87 s | under 1 ms |
| A pass between two local stores: live set | 33.3 MiB | 8.2 MiB, 11.3 in one run |
| An incremental copy, the delta to carry | 2.86–3.15 s | 2.00–2.10 s |
| An incremental convergence, the delta to carry | 4.42–4.49 s | 2.59–2.97 s |
| A reconciling convergence | 5.73–5.95 s | 4.44–4.78 s |
| Allocated a listed entry, in a pass | 2 012–2 371 B | 1 403–1 468 B |

**What it still holds.** It holds the folder its walk is in at each depth.
Under `blobs/data/` that is one folder for each four-character shard a
blob's key opens with: some 77 000 at scale M, 3.0 MiB, the most any listing
holds. The shard space bounds that folder at 32⁴ names, about 41 MiB at the
same cost a name. So what a listing holds grows with the archive until the
shards are full, and not past.

**Not done.** A listing read on its own ends later than it did: 1.13 to
1.37 s for the data blobs, where it took 1.00. The walk reads each of the
77 000 shard folders through an enumeration of its own. A pass ends sooner all
the same, by the figures above.

**Built:** `Storage.Local/LocalFileSystemObjectStore`;
`Storage.ContractTests/LocalStoreListingWalkTests`:

- a file beside a folder its name begins comes in the keys' ordinal order;
- the first entry comes before a later folder is read;
- a listing resumed after a key reads no folder wholly before it, and one
  resumed after a folder's name still lists the keys under it;
- a listing under a prefix reads no folder the prefix rules out;
- a name outside the key grammar is neither listed nor entered;
- a listing stopped early reads no folder past where it stopped;
- a folder that is a link is not entered, and a read through it is still
  refused;
- a folder removed while the listing is open does not end it, and each entry
  carries its object's length.

Against the walk this replaced, seven of the ten failed. It read every folder
before its first entry, in the platform's order, and listed the key under the
link. The order, the folder removed and the lengths passed before and after,
and guard the change. `PerformanceTests/SyncPassBenchmark` measures it
(`sync-pass-local`).

## Amendment 11 (2026-12) — a listing resumes after any string, not only a key

Amendment 5 made a resume token its entry's key, and let
`ListOptions.ResumeAfter` take any key, held or not.
[ADR-0056 Amendment 4](0056-incremental-reconciliation.md#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)
resumes the copier's catch-all sweep past the whole range a named prefix
holds. It resumes after the prefix followed by `~`, a character above every
one the key grammar admits ([specification 01 §2](../../specifications/repository-format/01-object-layout.md#2-namespace)),
so `blobs/~` sorts after every key under `blobs/` and before every key that
follows them. That point is not a key.

**Decision.** `ListOptions.ResumeAfter` takes any string. A listing resumed
after one lists exactly the keys that sort strictly after it in ordinal
order.

Every provider already does this. Nothing had asked it of them:

- S3's `start-after` takes any string.
- List Blobs' `startFrom` takes any blob name. The Azure provider follows it
  with the ordinal comparison it applies to every resumed listing.
- The local walk compares names as strings, folders included.
- The peer's `after` is text of at most 1 024 bytes, which the responder hands
  to its own store ([peer-protocol 07 §3.3](../../specifications/peer-protocol/07-retrieval.md#33-retrieve_list-274--retrieve_list_page-275)).
- The stores in front of others pass a listing's options to each part.

The shared suite now holds every provider to it, a test that resumes after a
prefix and `~` with keys on either side
(`Storage.ContractTests/ObjectStoreContractTests`).

**What it widens.** Amendment 5 stated that an Azure account with a
hierarchical namespace sorts `/` before every other character. It argued the
limit harmless: the one listing the product resumed was a sweep's listing of
blobs, whose keys all have one shape, and on those the two orders agree. The
catch-all sweep resumes across keys of every shape, so the argument no longer
covers everything resumed.

Take such an account as the source of a reconciling pass, and a key under a
prefix no phase names whose name follows a named prefix's up to its `/` and
then has a `-` or `.` there, such as `blobs-x/1` beside `blobs/`. That
account lists the key after the named range. Ordinal order puts it before
the point the sweep resumes after, so the provider's comparison passes over
it, and the pass does not carry it.

Nothing this build writes is such a key. The sweep is for keys a later build
might write. The limit stands as Amendment 5 left it, with this reach.

> **2026-12 ([Amendment 12](#amendment-12-2026-12--an-account-that-cannot-list-in-key-order-is-refused)).** The limit is closed by refusal: the Azure provider refuses to list from an account with a hierarchical namespace, so the sweep never reads such an account.

> **2026-12 ([Amendment 13](#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read)).** The suite holds each provider to this against a server on this machine; an endpoint the person names is under no suite. A provider now passes over what a store sends at or before the point it was asked to resume after, so a store that ignores the point costs the reading of what it repeats and never a key passed.

## Amendment 12 (2026-12) — an account that cannot list in key order is refused

Amendment 5 stated that an Azure account with a hierarchical namespace sorts
`/` before every other character, and left it as a limit. Amendment 11 found
the catch-all sweep widened its reach. The service's documentation says one
thing more: such an account lists each folder its blobs' names make as a
zero-length blob. No listing of it is in key order, and none holds only the
store's objects.

**Decision.** A provider whose store cannot keep a listing's promises refuses
to list, by name, rather than list in another order. The Azure provider asks
its account whether it has a hierarchical namespace before its first listing
and refuses one that has ([ADR-0093 Amendment 2](0093-an-azure-blob-destination.md#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name)).
The refusal is an `IOException` naming the account and saying to use one
without a hierarchical namespace, so it reads as a failure wherever a
listing does, in a probe first.

So the ordering limit Amendment 5 stated is closed by refusal: no listing the
product reads comes from such an account. Supporting one is not built. It
would mean listing through the account's folder operations and merging the
folders' entries, a request a folder.

The contract is unchanged. Every listing a provider gives is in ordinal key
order and holds only keys the provider stores, and the shared suite holds
each provider to it. A store that cannot is refused, not described.

> **2026-12 ([ADR-0091 Amendment 2](0091-an-s3-compatible-destination.md#amendment-2-2026-12--a-directory-bucket-is-refused-by-name)).** The S3 provider keeps the rule too. A directory bucket lists out of key order and cannot resume a listing after a key, and its name says what it is, so a bucket whose name ends with `--x-s3` is a defect of the address before any request is sent.

> **2026-12 ([Amendment 13](#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read)).** Where neither a store's name nor a question to it can tell, the listing itself does: a key that comes at or before the one listed ahead of it ends the listing, naming the store and both keys.

## Amendment 13 (2026-12) — a listing is held to its promises as it is read

The shared suite holds each provider to ordinal key order and to resuming
strictly after the point it is given (Amendment 11). It runs against a
server on this machine that speaks the provider's API as its documentation
says the service does. But the S3 provider speaks to any endpoint that
speaks that API ([ADR-0091](0091-an-s3-compatible-destination.md)), and an
endpoint the person names is under no suite. One that lists out of key
order, or that ignores `start-after` and lists from the start, would have
been read as it answered, and nothing would have said so:

- **A listing out of key order.** A pass reads both stores' listings in
  step ([ADR-0056 Amendment 3](0056-incremental-reconciliation.md#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set)),
  and a key out of its place is read as one the store does not list: it is
  put again, or kept where it could be let go. The catch-all sweep resumes
  past each named range ([ADR-0056 Amendment 4](0056-incremental-reconciliation.md#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds)),
  so a key a listing out of order gives after a range has begun, and that
  sorts before the point the sweep resumes at, is never read. Against such
  a store, a sync reported the destination in step.
- **A listing that ignores where to resume.** The deep sweep takes the keys
  after its cursor that a listing gives first (`Repository/ReplicaSweep`).
  From a store that lists from the start whatever it is asked, those are
  the first keys every circuit, and the circuit never passes them.

**Decision.** A provider reading a store it does not control holds each
listing to the contract as it reads it, through one shared check,
`Storage.Abstractions/ListingContract`. What lies at or before the point a
listing was asked to resume after is passed over, whatever the store sent,
so a store that ignores the point costs the reading of what it repeats and
never a key the caller has passed. A key that comes at or before the one
listed ahead of it ends the listing with an `IOException`, which names the
store and both keys and says to use a store that lists in key order. Every
key is held to the order, the ones passed over included: a store that put
one out of its place keeps no order to rely on.

The S3 and Azure Blob providers list through it. The Azure provider's own
test for the key it starts at, which the API includes, is the same check and
is gone. The local provider makes its listing by walking in key order
(Amendment 10), and the stores in front of others merge listings each held
so (Amendment 8), so neither reads a listing it did not make.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--a-peers-listing-is-held-to-its-promises-as-it-is-read)).** A peer's replica is a
> third store the product reads and does not control. Its listing is held the
> same way, naming the peer.

The refusal is a failure wherever a listing is. A sync to a store that
lists out of order is failed with the sentence and deletes nothing. This is
Amendment 12's rule, read from the listing itself where neither the store's
name nor a question to it can tell.

**What it leaves.** The check sees only the listings the product reads. A
store whose order differs only among keys the product never lists together
is not caught, and does no harm that a listing shows. A listing that omits a
key it holds is not an order fault; it is the lag Amendment 3 already
reasons about.

**Built:** `Storage.Abstractions/ListingContract`, `Storage.S3/S3ObjectStore`
and `Storage.AzureBlob/AzureBlobObjectStore`. The tests:

- `Storage.ContractTests/ListingContractTests`: a listing in key order is
  listed whole; one from a store that ignores where to resume starts after
  the point asked, a point no key holds included; a key before the one
  ahead of it, or the same key twice, ends the listing naming the store and
  both keys, among the keys passed over too; keys are compared ordinally,
  whatever the culture.
- `Storage.ContractTests/S3ObjectStoreTests` and
  `Storage.ContractTests/AzureBlobObjectStoreTests`: each provider, against
  a server that ignores where to resume, starts after the point asked, and
  against one that lists out of order, is refused naming its bucket or
  container and the keys.
- `Hosts.Tests/ObjectStoreDestinationTests`, for each store API: a sync to a
  store that lists out of key order is failed with the sentence and deletes
  nothing.

The test servers gain the two faults, `IgnoresWhereToResume` and
`ListsOutOfOrder`, on `TestSupport/ObjectStoreTestServer`. Against the code
before, the S3 resume test and both order tests failed, and the host test
found the sync in step on both store APIs. The Azure resume test passed
before, because that provider already passed over what came at or before
the point. Ten mutants of the check and the two providers were each killed.

## Amendment 14 (2026-12) — a peer's listing is held to its promises as it is read

Amendment 13 held to the contract the listings of the two providers that read
a store the product does not control. A peer's replica is a third such store.
The owner reads it over the retrieval session a page at a time and resumes
after the last key of each page ([peer-protocol 07 §3.3](../../specifications/peer-protocol/07-retrieval.md#33-retrieve_list-274--retrieve_list_page-275),
`Agent/PeerRetrievalObjectStore`). The peer is another machine. A peer of this
build lists its own local replica, in key order, but the owner cannot know
what answers it, and it read each page as sent:

- **A page out of key order** was read as the providers' listings were before
  Amendment 13: in step with the source's, so a key out of its place was read
  as one the replica does not hold.
- **A page sent again.** A peer that ignored `after`, sent the same page and
  said more followed, was asked for the next page without end. The listing
  never finished, and neither did the pass that read it.
- **A peer that ignored where to resume** gave keys at or before the point
  the owner asked for, and the owner yielded them.

**Decision.** The peer adapter lists through `Storage.Abstractions/ListingContract`
as the S3 and Azure providers do. It names the peer as the destination it is
configured as and the address dialled (`Agent/PeerRetrievalClient`). A page
sent again is refused at its first key, which comes at or before the last key
listed. The adapter reads the session through `Agent/IRetrievalSession`, the
two requests a replica answers, so that a peer that breaks the contract can be
played in a test.

**What it leaves.** The name a refusal gives is held by a test of its form, not
by a dial: no peer of this build breaks the contract, so no live session can
show the sentence.

**Built:** `Agent/PeerRetrievalObjectStore`, `Agent/PeerRetrievalClient`,
`Agent/IRetrievalSession`. `Hosts.Tests/PeerListingOrderTests`, against a
scripted session:

- a listing over several pages yields every key and resumes after each page's
  last;
- a peer that sends a page again is refused at its first key, naming the peer
  and both keys;
- a peer that lists out of key order is refused, naming the peer and the keys,
  and gives nothing past the fault;
- a peer that ignores where to resume still starts after the point asked, and
  is asked to resume there;
- a peer is named by its destination and its address.

Against the adapter before, three failed: the page sent again was asked for its
thousandth page, the listing out of order was read whole, and the keys before
the resume point were given. Five mutants were each killed.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Revisit after the first two providers are implemented |
| 2026-08 | Proposed (amended) | Amendment 1: concrete type shapes fixed by the Wave A6 implementation |
| 2026-08 | Proposed (amended) | Amendment 2: the contract is the fan-out seam — copier ordering stated, deletion activated by retention ([ADR-0034](0034-hub-and-spoke-destinations.md)) |
| 2026-09 | Proposed (amended) | Amendment 3: the two unimplemented capability behaviours withdrawn for a named refusal at `Repository/StoreAdmission`, split by whether the caller reads or writes; `ListingConsistency` made load-bearing, vetoing deletion that reasons from absence; the ship sink's forwarded capabilities and an attested completeness witness recorded as owed. Still *Proposed*: there is still one provider |
| 2026-09 | Proposed (amended) | Amendment 4: `Storage.Abstractions/StoreCapabilities`'s `Intersect` and `Agent/DestinationShipSink` promising the weakest answer its destinations give, Amendment 3's owed item discharged; the archival-tier hazard **or**ed where every other member is **and**ed; `Agent/PeerShipStore` and `Agent/PeerRetrievalObjectStore` found declaring a zero object ceiling by struct default, which nothing read until the sink stopped forwarding. Still *Proposed*: there is still one provider (`Storage.ContractTests/CapabilityIntersectionTests`, `Hosts.Tests/ShipSinkCapabilityTests`) |
| 2026-10 | Proposed (amended) | Two providers beyond the local one now pass the shared suite: S3-compatible ([ADR-0091](0091-an-s3-compatible-destination.md)) and Azure Blob ([ADR-0093](0093-an-azure-blob-destination.md)), each bridging its API to the contract in the provider while the contract itself stayed unchanged. The contract's assembly gains what the two network providers share, `Storage.Abstractions/IPrefixedObjectStore`, a store under a prefix that names the folders beneath it, and `Storage.Abstractions/StoreUnreachableException`, a store that never answered told apart from one that refused, so the service reads either provider through one seam (`Storage.ContractTests/AzureBlobObjectStoreContractTests`). Still *Proposed*: the revisit this record asked for once two providers existed is due, and is not made here |
| 2026-10 | Accepted (amended) | Amendment 5: the revisit this record asked for, made against three providers, and the decision accepted. A resume token is its entry's key and `ListOptions.ResumeAfter` takes any key, so a provider starts a resumed listing at the store; the deep sweep, which listed every blob for each segment, lists from its cursor (`Repository/ReplicaSweep`, `Hosts.Tests/ObjectStoreDestinationTests`). A refusal is told apart where a person's action differs: `Storage.Abstractions/StoreUnavailableException` and its kinds, a busy store and a full one, are unavailable, and `Storage.Abstractions/StoreQuotaExceededException` is a failure with a notice (`Hosts.Tests/S3DestinationTests`). Every fault case the contract suite named is answered, by a test or as not applicable |
| 2026-10 | Accepted (amended, related) | [ADR-0103](0103-a-restore-plan-names-what-is-held-only-in-an-archival-tier.md): `ObjectMetadata` says whether a store holds an object only in an archival tier, a read of one is refused with `Storage.Abstractions/StoreObjectArchivedException`, and both cloud providers declare `ArchivalTiers`. |
| 2026-10 | Accepted (amended, related) | [ADR-0171 Amendment 2](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-2-2026-10--a-delete-a-bucket-keeps-is-said): `DeleteResult` says how many bytes a store kept although it answered the delete, as a bucket that keeps versions does behind a delete marker, and is null where it kept none or does not say. An expected outcome, so a result rather than a fault. |
| 2026-10 | Accepted (amended, related) | [ADR-0171 Amendment 4](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-4-2026-10--a-delete-an-account-keeps-under-soft-delete-is-counted-and-noticed-nowhere): `DeleteResult` also says whether the store keeps what it deleted only for a period of its own, as an account under soft delete does, and may leave the bytes unsaid beside it. |
| 2026-11 | Accepted (amended) | Amendment 6: the local provider asks a folder for its link only where the folder carries the reparse-point attribute, so a FAT32 or exFAT drive, which refuses the request, is written and read as any other. `Storage.Local/LocalFileSystemObjectStore`; `Storage.ContractTests/Fat32LocalFileSystemObjectStoreContractTests` |
| 2026-11 | Accepted (amended) | Amendment 6's exFAT is tested: the provider contract runs on an exFAT volume as on the FAT32 one, where an elevated Windows process runs it. `Storage.ContractTests/ExFatLocalFileSystemObjectStoreContractTests`; `Storage.ContractTests/MountedVolumeContractTests` |
| 2026-11 | Accepted (amended) | Amendment 7: a local destination's volume with no room is `Storage.Abstractions/StoreFullException`, naming the object, with nothing spooled left; such a destination reads unavailable, at a staging sync and when a direct-ship run drops it, as the free-space floor's does. `Storage.Local/LocalFileSystemObjectStore`; `Agent/FanOut`; `Agent/DestinationShipSink`; `Storage.ContractTests/LocalStoreFullTests`; `Hosts.Tests/LocalDestinationFullTests` |
| 2026-11 | Accepted (amended) | Amendment 8: a store in front of others lists in key order, as each of them does. `Storage.Abstractions/ListingMerge` merges its parts, and a key more than one holds is listed once, as the first lists it. `Agent/DestinationShipSink` and `Agent/PeerFilledObjectStore` list through it, so Amendment 5's first stated limit is gone. `Storage.ContractTests/ListingMergeTests`; `Hosts.Tests/UnionListingOrderTests` |
| 2026-12 | Accepted (amended) | Amendment 9: a put a local volume's quota refuses is `Storage.Abstractions/StoreQuotaExceededException`, naming the object and the volume, from the platform's EDQUOT or Windows' storage-quota error, with nothing spooled left; a staging sync to such a destination reads failed with the quota notice an object store's raises, resolved by the next sync it takes whole, through one helper for both paths in `Agent/FanOut`. Held by `Storage.ContractTests/LocalStoreQuotaTests` and `Hosts.Tests/LocalDestinationQuotaTests`. A quota a volume answers as a full disk is read as one. |
| 2026-12 | Accepted (amended) | Amendment 10: the local provider lists as it walks, reading a folder when the listing reaches its keys and holding one folder's names at each depth, never the keys; a folder no wanted key can be under is not read, and a folder that is a link is not entered. At scale M a listing of the data blobs holds 3.0 MiB where it held 16.3, and a pass between two local stores 8.2 where it held 33.3. `Storage.Local/LocalFileSystemObjectStore`; `Storage.ContractTests/LocalStoreListingWalkTests` |
| 2026-12 | Accepted (amended) | Amendment 11: `ListOptions.ResumeAfter` takes any string and a listing resumed after one lists the keys sorting strictly after it, which every provider already did and the shared suite now holds (`Storage.ContractTests/ObjectStoreContractTests`), so a sweep resumes past a whole named range at its prefix and `~` (`Replication/StoreToStoreCopier`). Amendment 5's argument that the hierarchical-namespace order harmed nothing resumed no longer covers the catch-all sweep, which resumes across keys of every shape |
| 2026-12 | Accepted (amended) | Amendment 12: a provider whose store cannot keep a listing's promises refuses to list, by name. The Azure provider asks its account before the first listing whether it has a hierarchical namespace, which sorts `/` first and lists each folder as a blob, and refuses one that has, closing the limit Amendment 5 stated ([ADR-0093 Amendment 2](0093-an-azure-blob-destination.md#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name); `Storage.AzureBlob/AzureBlobObjectStore`; `Storage.ContractTests/AzureBlobObjectStoreTests`) |
| 2026-12 | Accepted (amended, related) | [ADR-0091 Amendment 2](0091-an-s3-compatible-destination.md#amendment-2-2026-12--a-directory-bucket-is-refused-by-name): the S3 provider applies Amendment 12 from a bucket's name, refusing a directory bucket, which lists out of key order and cannot resume a listing after a key (`Storage.S3/S3Location`, `Application/DestinationConfiguration`) |
| 2026-12 | Accepted (amended) | Amendment 13: a provider reading a store it does not control holds each listing to the contract as it reads it, through `Storage.Abstractions/ListingContract`: what lies at or before the point it resumes after is passed over, and a key at or before the one ahead of it ends the listing with an `IOException` naming the store and both keys. `Storage.S3/S3ObjectStore` and `Storage.AzureBlob/AzureBlobObjectStore` list through it, so an endpoint that ignores where to resume no longer holds the deep sweep at its first keys, and a sync to one that lists out of key order is failed rather than read in step (`Storage.ContractTests/ListingContractTests`; `Hosts.Tests/ObjectStoreDestinationTests`) |
| 2026-12 | Accepted (amended) | Amendment 14: a peer's listing is held to the contract as it is read, through `Storage.Abstractions/ListingContract`, naming the peer by its destination and the address dialled; a peer that sends a page again, ignoring where to resume, is refused at its first key rather than asked for the next page without end (`Agent/PeerRetrievalObjectStore`, `Agent/PeerRetrievalClient`; `Hosts.Tests/PeerListingOrderTests`) |
