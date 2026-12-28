# 05 — Storage providers

**Status:** draft · **Supersedes:** [original proposal](../review/2026-08-original-proposal.md) §9 · **Resolves:** [H7](../review/2026-08-architecture-review.md#h7--the-sample-interfaces-contradict-the-requirements-they-illustrate)

**Built:** Contract and local provider built, and the capabilities the engine depends on are now **read** rather than declared and ignored: `Repository/StoreAdmission` refuses a store lacking conditional create or ranged reads by name, split by whether the caller writes or only reads, and `Retention/CollectionPlanner` and `Retention/DestinationConvergence` refuse to act on absence where a listing may lag ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 3, NFR-PORT-005). The S3-compatible provider (§4.4, [ADR-0091](../adr/0091-an-s3-compatible-destination.md)) and the Azure Blob provider (§4.3, [ADR-0093](../adr/0093-an-azure-blob-destination.md)) are built and pass the shared contract suite, every fault case §6 names answered for both, a resume token their entry's key and a store's refusals told apart where what a person can do differs ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 5). A store standing in front of others lists in key order as a provider does (§2.3, Amendment 8). Both object-store providers hold each listing to its promises as they read it, through `Storage.Abstractions/ListingContract`: what a store sends at or before the point a listing resumes after is passed over, and a listing out of key order is refused by name (§2.3, Amendment 13). The local provider lists as it walks, reading a folder when the listing reaches its keys and holding one folder's names at each depth (§4.1, Amendment 10). Each tells an observer of every request it sends, and a cloud destination's status says what its store was asked (§5, [ADR-0111](../adr/0111-a-cloud-destination-says-what-its-store-was-asked.md)), and whether its store holds the replica's metadata archived, from which nothing restores (§3, [ADR-0112](../adr/0112-a-store-that-archives-a-replicas-metadata-restores-nothing.md)) — see [implementation status](../implementation-status.md).

---

## 1. Principles

The repository engine depends on a deliberately small interface. The core must **not** assume filesystem rename, strong listing consistency, provider checksums, or mutable objects — every one of those is absent from at least one provider we intend to support.

Provider capabilities are probed once and reported separately from the data path, so a capability check never sits inside a hot loop, and no provider-specific behaviour leaks into snapshot or file-version semantics (NFR-COMP-005).

**Not assuming a capability is not the same as tolerating its absence**, and the difference is where the engine says which it means. Two capabilities are required, and a store declaring either absent is refused by name before it is used rather than failing somewhere deep: **conditional create**, because every durable step of a publication is an if-absent put and without it "created" stops meaning "nothing was there"; and **ranged reads**, because opening a blob costs three of them before a record is read. A reader is held only to the second — a peer's replica over the retrieval session has no put at all ([peer-protocol 07 §1](../../specifications/peer-protocol/07-retrieval.md)) — so the caller states which it is doing, defaulting to writing.

**Strong listing consistency is the one the core genuinely does not assume, and what that costs is deletion.** Anything that reasons from an object's *presence* works against a lagging listing and is pinned doing so: a replication pass re-offers what it already sent and is refused, a stale writer head collides on its conditional put, an unseen index delta is reported as an unresolved gap rather than assumed away. Anything that reasons from an object's **absence** cannot: collection calls a blob garbage because nothing reachable names it, and a snapshot a listing has not caught up to is indistinguishable from one that was never written. So against anything but a `Strong` promise a collection pass reports the plan it would have acted on and condemns nothing, and a destination's keep-set is refused rather than built ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 3, NFR-PORT-005). Lifting that needs an attested witness of completeness for the snapshot plane, which does not exist; the catalogue cannot be it, being a cache and never the authority a deletion hangs off.

> **Terminology.** A **repository blob** is our immutable container ([`01-domain-model.md`](01-domain-model.md#1-glossary)). A **store object** is the provider's unit of storage. Azure calls the latter a blob; this document does not.

## 2. The store interface

```csharp
public interface IObjectStore
{
    StoreCapabilities Capabilities { get; }

    ValueTask<GetMetadataResult> GetMetadataAsync(
        ObjectKey key,
        CancellationToken cancellationToken);

    ValueTask<OpenReadResult> OpenReadAsync(
        ObjectKey key,
        ObjectRange? range,
        CancellationToken cancellationToken);

    // Content is a factory, not a Stream: a retry must be able to produce it again.
    ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken);

    // Continuation is owned by the enumerator. Entries carry a resume token
    // for callers that must persist a position across process restarts.
    IAsyncEnumerable<ObjectEntry> ListAsync(
        ObjectPrefix prefix,
        ListOptions options,
        CancellationToken cancellationToken);

    ValueTask<DeleteResult> DeleteAsync(
        ObjectKey key,
        DeleteConditions conditions,
        CancellationToken cancellationToken);
}
```

Three corrections to the original shape, each of which encodes a decision that would be expensive to reverse once providers exist.

### 2.1 Content is a factory

`PutAsync(… Stream content …)` cannot be retried. After a failed upload the stream is partially consumed, and the caller — who by then has streamed encrypted segment records through it — usually cannot reproduce it.

Every requirement around this method assumes retry: NFR-REL-005 ("resumable, cancellable, idempotent where practical"), throttling handling (§4.2), and FR-REP-003's resume at verified boundaries. Left ambiguous, each provider would invent its own buffering workaround and they would differ.

A factory states the contract explicitly: the caller guarantees it can produce the content again, and the provider may call it as many times as its retry policy requires.

### 2.2 Results, not exceptions

```csharp
public enum PutOutcome { Created, AlreadyExists, PreconditionFailed }
```

Conditional create is the primitive that publication and index compaction depend on ([`04-concurrency-and-publication.md` §5](04-concurrency-and-publication.md#5-publication-order)). "Already exists" is its most common *expected* outcome — an idempotent retry of a write that in fact succeeded. Reporting that by throwing makes the normal path an exception path and contradicts NFR-PORT-004's requirement for explicit result types.

Exceptions remain for genuine faults: network failure, authentication failure, provider error. The distinction is *expected outcome* versus *fault*.

Faults are typed where what a person can do differs ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 5, FR-QUOTA-001). A `StoreUnavailableException` is a store that did not serve when nothing about the request was wrong. It is a gap that closes itself, recorded as unavailable (FR-DEST-003), and has three kinds:
- **unreachable**: no connection or no answer;
- **busy**: an answer, on every attempt, that it was too busy to serve;
- **full**: no room for the object.

A `StoreQuotaExceededException` is a limit the store's owner set. It holds until a person raises it or keeps less there, so it is a failure with a notice for that person. Any other refusal, such as a credential the store will not take, is a plain fault.

> **2026-10.** A delete's result says how many bytes a store kept although it answered the delete, as a bucket that keeps versions does behind a delete marker ([ADR-0171 Amendment 2](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-2-2026-10--a-delete-a-bucket-keeps-is-said)). That is an expected outcome, so it is a result rather than a fault. The S3 provider reads it from the delete's answer.

> **2026-10.** A delete's result also says whether the store keeps what it deleted only for a period of its own, as an Azure Blob account under soft delete does ([ADR-0171 Amendment 4](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-4-2026-10--a-delete-an-account-keeps-under-soft-delete-is-counted-and-noticed-nowhere)). The Azure Blob provider reads it from the delete's own answer, in the one request it sends.

### 2.3 Continuation belongs to the enumerator

`IAsyncEnumerable` already models resumable iteration. A continuation-token parameter alongside it forces every provider to decide which wins and leaves callers unable to tell whether re-enumerating resumes or restarts. Callers needing to persist a position across process restarts read a resume token from `ObjectEntry`.

A resume token is its entry's key ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 5). `ListOptions.ResumeAfter` takes any key and resumes strictly after it in ordinal order, whether or not an object still has the key. A provider asks its store to start there rather than reading the pages before it.

> **2026-12 ([ADR-0012 Amendment 11](../adr/0012-storage-provider-contract.md#amendment-11-2026-12--a-listing-resumes-after-any-string-not-only-a-key)).** `ListOptions.ResumeAfter` takes any string, not only a key, and a listing resumed after one lists the keys that sort strictly after it. A prefix followed by `~`, which sorts above every character a key may hold, resumes past every key under the prefix. That is how the copier's catch-all sweep passes over each range a named phase holds.

A store standing in front of others lists in the same order ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 8). `Storage.Abstractions/ListingMerge` merges its parts' listings, each already in key order, rather than reading them one after another; a key more than one part holds is listed once, as the first of them lists it. The direct-ship sink (§4) and the archive a sync reads with a peer's blobs behind it are the two such stores.

A provider reading a store it does not control holds each listing to these promises as it reads it ([ADR-0012 Amendment 13](../adr/0012-storage-provider-contract.md#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read)). `Storage.Abstractions/ListingContract` passes over whatever the store sends at or before the point the listing was asked to resume after, so a store that ignores the point costs the reading of what it repeats and never a key the caller has passed. A key at or before the one listed ahead of it ends the listing with an `IOException` naming the store and both keys, so a store that lists out of key order fails the sync that reads it rather than being read in step with another. The S3 and Azure Blob providers list through it, and so does the adapter that reads a peer's replica, naming the peer ([ADR-0012 Amendment 14](../adr/0012-storage-provider-contract.md#amendment-14-2026-12--a-peers-listing-is-held-to-its-promises-as-it-is-read)); the local provider and the stores in front of others make their listings in key order themselves.

## 3. Capabilities

```csharp
public sealed record StoreCapabilities
{
    public bool ConditionalCreate { get; init; }
    public bool ConditionalReplace { get; init; }
    public bool RangedReads { get; init; }
    public bool MultipartUpload { get; init; }
    public bool BatchDelete { get; init; }
    public bool ObjectVersioning { get; init; }
    public bool ObjectLock { get; init; }
    public bool ServerSideChecksums { get; init; }
    public ListingConsistency ListingConsistency { get; init; }
    public TimeSpan? MinimumStorageDuration { get; init; }
    public bool ArchivalTiers { get; init; }
    public long MaximumObjectSize { get; init; }
    public int MaximumMetadataBytes { get; init; }
}
```

Two capabilities change engine behaviour rather than merely informing it:

- **`ConditionalCreate = false`** — publication cannot rely on create-if-absent, so it relies on unique final object identifiers followed by index-delta and snapshot publication instead ([`02-repository-format.md` §5.3](02-repository-format.md#53-spooling-and-sealing)). This is why the format was designed not to need it.
- **`RangedReads = false`** — restore must fetch whole blobs rather than the ranges it needs. Correct but much more expensive, and the cost is surfaced in the restore plan ([`08-restore-and-recovery.md` §2](08-restore-and-recovery.md#2-restore-planning)) rather than discovered as a slow transfer.

`MinimumStorageDuration` and `ArchivalTiers` inform retention and garbage collection about early-deletion charges and rehydration latency. They never change what is *correct* to delete — only what is *advisable*, and when.

> **2026-10 ([ADR-0103](../adr/0103-a-restore-plan-names-what-is-held-only-in-an-archival-tier.md)).** The S3-compatible and Azure Blob providers declare `ArchivalTiers`, and an object's metadata says whether the store holds it only in an archival tier, from which nothing is read until it is rehydrated. A read of one is refused as archived (`Storage.Abstractions/StoreObjectArchivedException`), and a restore's plan names what every copy holds archived.

> **2026-10 ([ADR-0112](../adr/0112-a-store-that-archives-a-replicas-metadata-restores-nothing.md)).** Only a replica's data blobs may be held archived and the replica still open: every opening reads its format, its index, its snapshots and its metadata blobs first. Every sync to an object store asks after the replica's format with a head, and the sync's read-back and the deep sweep tell an archived metadata blob from a data blob. The first such object met is named on the destination's status, with a notice that nothing restores from there until it is rehydrated and that a lifecycle rule must leave everything but `blobs/data/` served.

**Capabilities of a composed store are an open edge.** The ship sink (§4.5)
is itself an `IObjectStore` over N provider stores, and nothing yet defines
whether such a store reports the intersection of its members' capabilities,
its weakest member's, or its highest-priority member's. Today the question
is moot in practice — every sink member is the local filesystem provider —
but it becomes real with the first cloud or peer member, and the answer
belongs here when it is needed. Stated so the gap is a decision awaiting a
forcing case rather than an assumption nobody made.

## 4. Providers

A provider is how a **destination kind** ([ADR-0034](../adr/0034-hub-and-spoke-destinations.md))
touches bytes: `local-path` is the local filesystem provider aimed at a
directory the user named, `peer` reaches a paired instance over the peer
protocol, `s3` speaks the S3 API to a bucket (§4.4), `azure-blob` speaks the
Azure Blob API to a container (§4.3), and `dropbox`, the one kind still
reserved, would arrive as a further `IObjectStore` implementation behind the
same contract. The two that reach a store across a network are **object
stores**: the service asks whether a destination is one, never which, so a
container is served by every routine that serves a bucket. Fan-out neither knows nor cares which
kind it is copying to — that indifference is the seam
([ADR-0012 Amendment 2](../adr/0012-storage-provider-contract.md#amendment-2-2026-08--the-contract-is-also-the-fan-out-seam)),
and it is why a cloud bucket is one more destination rather than a feature.
The same indifference is what the ship sink (§4.5) inherits: it writes
providers through the same contract, so a direct-ship set gains a new
destination kind the day its provider exists.

### 4.1 Local filesystem

Durable file creation with explicit flush · atomic temp-to-final rename where the filesystem supports it · permissions hardening on the repository directory · removable-media detection · filesystem capability reporting · protection against path traversal and symlink redirection when the repository path is attacker-influenced.

> **2026-11 ([ADR-0012 Amendment 6](../adr/0012-storage-provider-contract.md#amendment-6-2026-11--a-local-destination-on-a-drive-that-holds-no-links)).** The guard against a linked folder asks a folder for its link only where the folder carries the reparse-point attribute. A FAT32 or exFAT drive holds no links and refuses that request, so asking every folder failed every write into a folder that was already there; such a drive is now written and read as any other.
>
> **2026-11 ([ADR-0012 Amendment 7](../adr/0012-storage-provider-contract.md#amendment-7-2026-11--a-local-destination-with-no-room-left-says-so)).** A volume with no room left is refused as an object store with none is, naming the object and leaving nothing spooled, and the destination reads unavailable until room is made.
>
> **2026-12 ([ADR-0012 Amendment 10](../adr/0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time)).** A listing is answered as the walk reaches each folder, its entries sorted as the keys they hold sort, rather than collected and sorted whole before the first is given. A listing holds the names of the folder it is in at each depth and none of its keys, reads no folder its prefix rules out or a resumed listing has passed, and does not enter a folder that is a link, through which no read or put is allowed.

### 4.2 FallbackPlan peer

Speaks the [peer protocol](../../specifications/peer-protocol/README.md) rather than exposing raw filesystem access. Quota and authorisation controls, streamed uploads, ranged downloads, peer-side integrity verification, optional store-and-forward. A source device never receives unrestricted filesystem access to a destination ([`09-replication-and-peers.md` §3](09-replication-and-peers.md#3-pairing)). A peer destination is served by fan-out and catch-up today; the ship sink does not yet write to peers — on a direct-ship set a peer is a stated `NotSupported` in the sync ledger until the peer write adapter lands ([ADR-0046](../adr/0046-direct-to-destination-publication.md)).

> **2026-09 ([ADR-0058](../adr/0058-peer-write-adapter.md)).** It has landed. A direct-ship set ships to a peer through a session it holds open for the run, and a peer on such a set is written by its captures rather than recorded `NotSupported`. A set whose only destinations are peers still defaults to staging ([ADR-0046](../adr/0046-direct-to-destination-publication.md) §8).

> **2026-12 ([ADR-0233 Amendment 1](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-1-2026-12--1-is-built)).** No longer: every new set is born direct-ship, a peer-only one too, and a staging set made before is converted ([Amendment 3](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-3-2026-12--2s-conversion-is-built)). A peer destination is written by every set's captures.

### 4.3 Azure Blob Storage

> **Rewritten 2026-10 ([ADR-0093](../adr/0093-an-azure-blob-destination.md)).**
> This section described a provider built on the vendor's SDK, with staged
> block uploads, access tiers and every credential source the SDK knows. What
> was built is narrower, and this is it.

`Storage.AzureBlob` speaks the Blob REST API, pinned at one version, over the platform's HTTP client with a Shared Key signer of its own, so the product's package set is unchanged; it is the second assembly allowed an HTTP client, on the first's terms. A destination names a storage account, a container and an optional prefix, and an endpoint only for an account the public service does not host — whose path is the account's name, as a store on this machine is addressed. Its credential is the account key, which signs each request and is never sent, or a shared access signature for the container, which is sent with each request as issued and whose stated expiry the service reads and keeps to. Either is held in the service's state directory and arrives only sealed to the service.

- **Every put is a create** (`If-None-Match: *`), and carries its body's `Content-MD5`; a 409 or a 412 is `AlreadyExists`.
- **One request per blob**, up to 5000 MiB, so block lists are not used.
- **A range is asked in `x-ms-range`**, and the range served is read back from the response; one the store answers short is refused as the contract says.
- **A delete is one request**, a 404 being `NotFound`, and a missing container is a fault, never an empty replica.
- **Listing pages by the store's own marker** and is declared strong. A resume after a named key asks the store to start there (`startFrom`), and asks for one entry more, because the API includes the key itself.
- **An account with a hierarchical namespace is refused** before its first listing, by name. Such an account sorts `/` first and lists each folder as a blob, so its listings are in no order the contract allows; the provider asks the account once which namespace it has ([ADR-0093 Amendment 2](../adr/0093-an-azure-blob-destination.md#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name)).
- **A refusal that may not last is retried** from the content already read. A store that never answers, and one too busy to serve through every attempt, are each told apart from one that refuses. The API has no answer of its own for a container that is full or over a quota.

A replica lands under `<prefix>/<repository id>/`, the layout a bucket gives it. The shared suite (§6) runs against an in-process store that checks every signature, under each credential, and against any real container named in the environment.

### 4.4 S3-compatible object storage

> **Rewritten 2026-10 ([ADR-0091](../adr/0091-an-s3-compatible-destination.md)).**
> This section described a provider built on a vendor SDK, with multipart
> upload and every credential source the SDK knows. What was built is
> narrower, and this is it.

`Storage.S3` speaks the S3 API over the platform's HTTP client with a request signer of its own, so the product's package set is unchanged; it is the one assembly allowed an HTTP client, and only the service composes it. A destination names an endpoint (`https`, except on this machine), a bucket, a region, an optional prefix and path or virtual-host addressing; its access key is held in the service's state directory and arrives only sealed to the service.

- **Every put is a create** (`If-None-Match: *`), so nothing the service writes overwrites anything; a 412 is `AlreadyExists`.
- **One request per blob**, up to five GiB; the format's blobs are a fraction of that, so multipart upload is not used.
- **Content is hashed before it is sent**, which the signature needs: rewound when it can seek, spooled while it is hashed when it cannot, and read once either way (§2.1).
- **A range that runs past the end is answered short**, and the range served is read back from the response; a body that ends early is a fault.
- **Listing is declared strong**, which the API has promised of every operation since 2020.
- **A directory bucket is refused by name.** Its name ends with `--x-s3`, and it lists out of key order and cannot resume a listing after a key, so the address is a defect before any request is sent ([ADR-0091 Amendment 2](../adr/0091-an-s3-compatible-destination.md#amendment-2-2026-12--a-directory-bucket-is-refused-by-name)).
- **A refusal that may not last is retried** a few times from the content already read; one that will last is a fault at once. A store that never answers, one too busy to serve through every attempt, and one out of room (a 507) are each told apart from one that refuses. So is a quota: the S3-compatible stores that hold one each name it, 403 `QuotaExceeded` at one and 400 `XMinioAdminBucketQuotaExceeded` at another.

A replica lands under `<prefix>/<repository id>/`, the layout a local path gives it. The shared suite (§6) runs against an in-process store that checks every signature, and against any real store named in the environment; a store that does not honour the conditional create fails it.

The deep sweep reads a store's replica back whole only on a cadence its operator states, as it reads a peer's, because every read is a request the provider may charge for. What it finds is repaired as at a local path, except that the damaged object is deleted and a sound copy put in its place, since nothing here overwrites. An archive is adopted from a store as from a directory ([ADR-0091](../adr/0091-an-s3-compatible-destination.md) Amendment 1). The adopted set is direct-ship, keeping only its metadata on the machine, since a run writes through a store that is all its set has ([ADR-0196](../adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it) Amendment 2).

### 4.5 The ship sink — a composed store, not a provider

A direct-ship set's publication writes a `DestinationShipSink`
([ADR-0046](../adr/0046-direct-to-destination-publication.md)): an
`IObjectStore` composed over the set's in-scope destination stores plus its
local metadata store, living in `Agent` beside the runtime that composes it
([`11-solution-structure.md` §2](11-solution-structure.md#2-dependency-rules)).
It is not a provider — providers stay dumb byte stores and never know it
exists — and the pipeline above it cannot tell it from the staging store it
replaced, which is the whole trick. Routing is by key prefix: `blobs/`
objects go to the destinations and never to local disk; every other object
goes to the metadata store *and* the destinations. Reads answer from whoever
holds the bytes — metadata locally, a blob from the first destination
holding the key in priority order, a listing as the union across
destinations, merged in key order (§2.3). §2.1's re-openable content factory is what makes the fan-write
affordable: one sealed spool file re-opens per destination instead of
buffering N copies. An object store is the one served kind the sink does not
write through, by decision: a run records it behind, and the sync that follows
the run fills it from what the run shipped
([ADR-0091](../adr/0091-an-s3-compatible-destination.md),
[ADR-0093](../adr/0093-an-azure-blob-destination.md)).

## 5. Request economics

Object stores charge per request, so request count is a first-class design concern, not a tuning detail.

- **Never one request per segment.** Segments are packed into blobs of 128 MiB by default ([`02-repository-format.md` §5.1](02-repository-format.md#51-purpose-and-sizing)).
- **Never enumerate to resolve a lookup.** The catalogue and index answer lookups; listing is an accelerator for finding recent checkpoints and a fallback for forensic rebuild ([`02-repository-format.md` §7](02-repository-format.md#7-index-architecture)).
- **Range reads on restore** so a single needed segment does not drag its whole blob across the network.
- **Never open a blob to read from it.** Opening one through its locator and recovery footer costs three ranged reads before a byte of payload, so a restore reads each record straight from the location the catalogue already holds, and opens the footer only when that read fails — which is also how damage keeps being described by the reader built to describe it ([ADR-0068](../adr/0068-the-catalogue-directed-restore-read.md); [`04-concurrency-and-publication.md` §7](04-concurrency-and-publication.md)). A format-3 data record is read without its blob's envelope as well, which is read only for a blob of an older format or a metadata blob ([ADR-0166](../adr/0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md)). So is a format-3 metadata record, at the key generation the catalogue recorded for its blob; only a metadata blob the catalogue knows by a placeholder row still has its envelope read ([ADR-0167](../adr/0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md)).
- **Open what must be opened several at a time.** A reader that loads every blob still opens each through its footer: every retention pass, check and whole restore does, and so does the recovery tool. The three reads of one open follow each other, but eight blobs are opened at once and admitted in the order the store listed them, so a load waits about three round trips for every eight blobs rather than for each one. It makes the same requests it made one blob at a time ([ADR-0242](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md), and its Amendment 1 for the recovery tool). The snapshots a catalogue rebuilt over a replica projects, and those a survey of a destination counts, are read eight at a time in the same way ([ADR-0242 Amendment 2](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-2-2026-12--a-catalogue-projection-and-a-publication-survey-read-eight-snapshots-at-a-time)). So are the deltas and checkpoints of the index plane that catalogue loads first ([ADR-0242 Amendment 3](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-3-2026-12--an-index-load-reads-eight-deltas-and-eight-checkpoints-at-a-time)). So are the checkpoints a retirer opens at a replica, and the deltas it reads there before it lets them go ([ADR-0242 Amendment 4](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-4-2026-12--a-delta-retirer-reads-eight-checkpoints-and-eight-deltas-at-a-time)). It deletes them eight at a time as well ([ADR-0242 Amendment 6](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time)). What is read whole is held to 16 MiB of listed bytes at once, the largest metadata object, so the window never holds more than the largest single read did ([ADR-0242 Amendment 5](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-5-2026-12--the-window-holds-no-more-listed-bytes-than-the-largest-metadata-object)). A reader that opens only the blobs it is named, as a catalogue rebuilt for a restore source or an adoption does, opens eight at a time too, and admits each in the order it was named ([ADR-0242 Amendment 7](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-7-2026-12--a-targeted-load-opens-eight-named-blobs-at-a-time)). A direct-ship run that wrote several destinations retires at all of them at once, so it waits on the slowest rather than on each in turn ([ADR-0242 Amendment 8](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-8-2026-12--a-direct-ship-run-retires-at-every-destination-it-wrote-at-once)).

  > **2026-12 ([ADR-0257](../adr/0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).** An open now asks for its envelope beside its footer once its locator has answered, so it waits two round trips rather than three, and a load about two for every eight blobs. The locator is read alone, so a blob that is gone is still asked for once. A store sees up to sixteen reads at once from eight opens.
- **Coalesce neighbouring reads, under stated bounds.** A file's records sit next to each other in the blob they were written into, so they are fetched together — and the run that fetches the first of them reaches down to offset 0 to collect the blob's envelope on the way past, which is the difference between two requests a blob and one. It does so only where the read may want the envelope: once an envelope the reader framed shows format 3, a run over records read without one starts at the first of them ([ADR-0168](../adr/0168-a-prefetch-takes-a-blobs-envelope-only-where-the-read-may-want-it.md)). The bounds are what keep the saving honest: a window, so a large file does not become one buffer (NFR-PERF-001); and a cap on the bytes a read may *waste*, so a gap between two wanted records is bridged only when bridging is cheaper than a second request. Without that second bound a request budget is simply paid for in bandwidth.
- **Never list to find a place.** A resumed listing starts at the store, not at its first page (§2.3). The deep sweep lists from its cursor, a page a segment. It once listed every blob for each segment, which made a circuit's requests grow with the square of the archive ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 5).
- **Batch deletes** where a provider supports them, in bounded batches. Neither network provider does yet: deletion is rare, as retention's drops and a repair's replacement are, and each is one request.

Requests and PUTs per GB are measured against explicit targets — see [`../requirements/non-functional.md`](../requirements/non-functional.md#performance) NFR-PERF-008/009 — because §23 of the original proposal named request amplification as a major risk and named packing as the mitigation, without any way to detect the mitigation ceasing to work. There is one now for the GET half: `Repository.Tests/RestoreBreadthTests` measures a whole-snapshot restore's requests against the blobs it needs, and the three terms that made the budget reachable are held apart so each can be lost on its own. The PUT half is measured too, since [ADR-0090](../adr/0090-a-backups-hints-are-one-pack.md): `Repository.Tests/UploadBudgetTests` counts every request a first backup and an incremental make, by the kind of object each was for, and builds the per-GiB figure from the terms. Two findings came out of it. One was a request per file: a hint per new file version (06 §11), about 2 000 per GB, now one pack per backup. The other was a request per blob: every blob was preceded by its own intent extension (08 §4), so blobs cost two requests each and the total was 23–27 per GiB against 20. Since [ADR-0092](../adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md) a backup names its blobs a batch at a time, the first eight in its write intent and each later batch in one extension, so a GiB's blobs cost one extension and the total is 15–18 per GiB. NFR-PERF-008 is met.

Those tests measure a fixture. What a person's own store was sent is counted too, since [ADR-0111](../adr/0111-a-cloud-destination-says-what-its-store-was-asked.md). Each network provider tells an `IStoreRequestObserver` of every request at the one place it sends one: once an attempt, because a store bills each attempt, with its body's length and the length its answer said its body was. The service keeps the count by destination and by UTC day. A cloud destination's status row says what its store was asked over the thirty days ending today, in the store's own units, so a bill can be checked against it (FR-DEST-019). Nothing listens to the in-box meter for it ([`10-observability.md` §5](10-observability.md#5-telemetry)).

## 6. Contract tests

Every provider runs the same suite, including the simulated-fault cases. A provider is not supported until it passes:

conditional creation · range reads · interrupted upload · listing pagination · duplicate writes · stale metadata · eventual-visibility simulation · deletion batching · retries and throttling · checksum mismatch · credential expiry mid-operation · multipart abandonment and cleanup · object-size limits · **disk-full and quota exhaustion** (FR-QUOTA-001).

The eventual-visibility and quota cases matter most: both are conditions the engine's correctness arguments explicitly depend on handling, and neither reproduces reliably against a real provider on demand.

Every case is answered for both network providers, by a test or as not applicable ([ADR-0012](../adr/0012-storage-provider-contract.md) Amendment 5 has the table). The in-process stores the cases run against can hold a fault from a chosen request on, and can let their listings lag their writes under a prefix. Each fault case runs once per API.

---

**Previous:** [04 — Concurrency and publication](04-concurrency-and-publication.md) · **Next:** [06 — Filesystem capture](06-filesystem-capture.md)
