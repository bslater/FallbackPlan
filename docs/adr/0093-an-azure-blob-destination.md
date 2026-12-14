# ADR-0093 — An Azure Blob destination

**Status:** Accepted (amended 2026-10, [Amendment 1](#amendment-1-2026-10--a-signature-is-named-before-it-lapses))
**Date:** 2026-10
**Requirements:** FR-DEST-005 (amended: `azure-blob` is served; amended by [Amendment 1](#amendment-1-2026-10--a-signature-is-named-before-it-lapses): a signature is named in a notice from two weeks before it lapses), FR-REP-002 (amended: its Azure half, so met), NFR-PRIV-001 (amended: a second HTTP client, named and confined as the first), NFR-SEC-009 (amended: the credential verb's envelope carries an account key or a shared access signature too); keeps NFR-SEC-006, NFR-SEC-012 and NFR-OPS-003
**Related:** [ADR-0091](0091-an-s3-compatible-destination.md) (the S3-compatible destination, whose every decision this one follows where the two APIs allow it), [ADR-0012](0012-storage-provider-contract.md) (the store contract as the provider seam), [ADR-0034](0034-hub-and-spoke-destinations.md) §5 (the cloud kinds reserved until a provider exists), [ADR-0042](0042-write-only-repositories.md) decision 6 (the sealed envelope), [ADR-0027](0027-services-scheduling-status-telemetry.md) §3 and [ADR-0043](0043-structured-logging-and-diagnostics.md) (the HTTP clients in the build), [ADR-0035](0035-destination-fitness.md) Amendment 2 and [ADR-0054](0054-scheduled-restore-drills.md) Amendment 3 (cadences on a link somebody else pays for), [ADR-0061](0061-adopt-a-destinations-archives.md) (adoption), [architecture 05](../architecture/05-storage-providers.md), [threat model T-6 and T-19](../threat-model.md#t-6-deletion-by-compromised-store-credentials)

**Built:**
- The provider: `Storage.AzureBlob/AzureBlobObjectStore` over the platform's HTTP client, `Storage.AzureBlob/AzureBlobRequestSigner`, `Storage.AzureBlob/AzureBlobLocation`, `Storage.AzureBlob/AzureBlobCredentials`, `Storage.AzureBlob/AzureBlobStoreUnreachableException`.
- What the two object stores share, in the contract's assembly: `Storage.Abstractions/IPrefixedObjectStore` and `Storage.Abstractions/StoreUnreachableException`, which `Storage.S3/S3ObjectStore` now implements too.
- The credential: `Repository.Crypto/WriteOnlyProvisioning` seals and opens an account key and a shared access signature, `Agent/DestinationCredentialStore` holds either beside an access key, and `Agent/ServiceCommandHandler` stores it on `set_destination_credentials` (contract 1.61).
- The service: `Agent/StoreComposition` opens either object store through one method, and every site that served a bucket serves a container through it: `Agent/FanOut`, `Agent/DestinationShipSink`, `Agent/DestinationProbe`, `Agent/RecoveryDrillJob`, `Agent/Scheduler`, `Agent/ReplicaSweepJob`, `Agent/SetCopies`, and adoption and restore sources in `Agent/ServiceCommandHandler`. `Agent/SignatureLapseWatch` names a signature in a notice from two weeks before it lapses, on every pass `Agent/Scheduler` runs and whenever one is stored ([Amendment 1](#amendment-1-2026-10--a-signature-is-named-before-it-lapses)).
- The configuration: `Application/DestinationConfiguration`, `Application/ClientConfiguration` (schema 10).
- The surfaces: `Cli/CliApplication` (`destination-credentials` with `--account-key-env` or `--sas-env`), `Web/WebConsoleHost` and `Web/ConsoleRestoreGate` (`/api/destination-credentials` takes a kind), and the console's destination editor and table.
- The tests:
  - `Storage.ContractTests/AzureBlobRequestSigningTests` — the Shared Key signature pinned to six vectors computed by the API's reference client library, from its own signing policy and given exactly the headers the provider sends; a shared access signature carried in the query as issued, with no `Authorization` header
  - `Storage.ContractTests/AzureBlobObjectStoreContractTests` — the shared contract suite against a store that speaks the API in process, once under the account key and once under a signature, and against a container named in the environment when one is
  - `Storage.ContractTests/AzureBlobObjectStoreTests` — a create of a held blob is a 409 read as `AlreadyExists`; every put carries its body's `Content-MD5`; a delete of nothing is answered in one request; a range past the end is refused as the contract says; a missing container is a fault, not an empty store; a lapsed signature is refused before it is sent; listings page from markers only the store can read
  - `Application.Tests/AzureBlobDestinationConfigurationTests` — the address round-trips at schema 10 with no secret in the file; what an `azure-blob` destination needs and what no other kind may carry; a schema-9 file loads unchanged
  - `Repository.Tests/Crypto/AzureCredentialEnvelopeTests` — each envelope opens only for the destination it was sealed for, and neither opens as the other, as an access key or as any other envelope
  - `Hosts.Tests/ObjectStoreDestinationTests`, run by `Hosts.Tests/AzureBlobDestinationTests` and `Hosts.Tests/S3DestinationTests` — every host case of ADR-0091 against a container as against a bucket; and for a container alone, a signature carried end to end and reported with its expiry, refused when it has already lapsed, and failed with nothing sent once it lapses after storing; named in a notice from two weeks before it lapses, by the pass even with the window shut, and as lapsed once it has, the notice not asked again once acknowledged until the lapse, and resolved by a new signature, the account key or the destination's removal but not by a credential that will not read, and never for a destination whose kind no longer uses it
  - `Hosts.Tests/ObjectStoreAdoptionTests`, run by `Hosts.Tests/AzureBlobAdoptionTests` and `Hosts.Tests/S3AdoptionTests` — discovery and adoption from a container, read under a signature
  - `Hosts.Tests/ClientModeTests` — the CLI seals an account key or a signature from a named variable, exactly one per call, and says a store with no cadence is never drilled
  - `Hosts.Tests/DirectShipTests`, `Hosts.Tests/DeepSweepCadenceTests` — a direct-ship set cannot ship to a container alone; a container is swept only on a stated cadence

    > **Amended 2026-11 ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md)).** A direct-ship set naming only a container is accepted now, and ships to it.
  - `Web.Tests/DestinationCredentialsCeremonyTests`, `Web.DomTests/ConfigEditingDomTests` — the console seals either credential in its own process, and its editor and table handle a container
  - `Api.Tests/ConfigurationContractTests`, `Api.Tests/KeyMaterialConfinementTests` — the wire names at 1.61, and no new member named for key material
  - `ArchitectureTests/TelemetrySilenceTests`, `ArchitectureTests/DependencyRuleTests`, `ArchitectureTests/LoggingShapeTests` — the second HTTP client, its closure, its one composer and its event ids

---

## Context

FR-DEST-005 reserved `s3`, `azure-blob` and `dropbox` as kinds the configuration accepts and the runtime refuses, a stated incapacity rather than a failure ([ADR-0034](0034-hub-and-spoke-destinations.md) §5). FR-REP-002 asks for both S3-compatible stores and Azure Blob containers through the common abstraction, proven by the shared contract suite. [ADR-0091](0091-an-s3-compatible-destination.md) served the S3 half and named the Azure half as owed.

The Blob API is the S3 API's problem again, with different answers in places that matter.

- **The address is not a bucket.** A container lives in a storage account, and the account's name is part of the host at the public service. A store on this machine names the account as the first segment of the path instead.
- **There are two credentials worth accepting.** The account key signs every request and is never sent; it opens every container in the account. A shared access signature is issued for a container, with the permissions and lifetime the person who issued it chose, and is sent with every request as it was issued.
- **The semantics differ again.** A create of a held blob is a 409, not a 412. A range is asked in an `x-ms-range` header. A delete of nothing is a 404 in one request. A listing pages by an opaque marker, so it cannot resume after a key the caller names. A missing container is a 404 that is not about the blob.
- **The service had grown S3-only branches.** Every site ADR-0091 taught to serve a bucket asked for the `s3` kind by name.

## Decision

1. **A second provider assembly, built as the first.** `Storage.AzureBlob` speaks the Blob REST API, pinned at version 2024-11-04, over the platform's `HttpClient`, and signs each request with the API's Shared Key scheme, which is about a hundred lines checked against vectors from the API's reference client library. No package is added. It joins `Storage.S3` on the HTTP-client allowlist in `TelemetrySilenceTests`, which is now two entries long and still fails when an entry stops needing its client. It depends on the store contract and Domain alone, opens no socket of its own, and only the service composes it (`DependencyRuleTests`). It logs in 2750–2799, the half of the S3 provider's block it never used. Redirects, cookies and decompression are off, and an endpoint must be `https`, except on this machine.

2. **The contract's semantics, bridged in the provider.**
   - Every put is a create: `If-None-Match: *` and a block blob. A 409 `BlobAlreadyExists` or a 412 is `AlreadyExists`, so nothing the service writes overwrites anything.
   - Every put carries its body's `Content-MD5`, which the store checks. Content that can seek is hashed and rewound; content that cannot is spooled while it is hashed. Either way the factory is read once (05 §2.1).
   - A range is asked in `x-ms-range`. A 206 is checked against its `Content-Range`, and a range the store answers short is `RangeNotSatisfiable`, as a 416 is, which is what the contract and the other providers say.
   - A delete is one request: 202 is `Deleted`, and a 404 `BlobNotFound` is `NotFound`.
   - A 404 whose error code is `ContainerNotFound` is a fault, not an absence, so a container deleted or misspelt is never read as an empty replica.
   - Listing pages by the store's marker and is declared strongly consistent. A resume after a named key is applied as the pages arrive, because a marker cannot be made from a key.

     > **Amended 2026-10 ([ADR-0012](0012-storage-provider-contract.md#amendment-5-2026-10--the-revisit-three-providers-and-the-faults-this-record-named) Amendment 5).** The API can start a listing at a name (`startFrom`, version 2023-05-03 and later, which the pinned version is). A resume after a key now asks the store to start there and passes over the key itself, which the API includes, rather than reading the pages before it. A throttle that outlasts the attempts is a busy store, unavailable rather than failed.

     > **Amended 2026-12 ([Amendment 2](#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name)).** An account with a hierarchical namespace lists in another order and lists its folders as blobs, so the provider asks the account before its first listing and refuses one with that namespace by name.

     > **Amended 2026-12 ([ADR-0012 Amendment 13](0012-storage-provider-contract.md#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read)).** Each listing is held to the contract as it is read, through the check the S3 provider shares: the key the listing starts at is passed over there, with anything a store that ignored `startFrom` repeats, and a key at or before the one listed ahead of it ends the listing, naming the container, the account and both keys.
   - A refusal that may not last is retried from the content already read, and a store that never answers is an `AzureBlobStoreUnreachableException`, which is a `StoreUnreachableException` and an `IOException`.
   - One request a blob, up to 5000 MiB, so block lists are not used.

   The shared contract suite passes against `TestSupport/AzureBlobTestServer`, an in-process store that checks every Shared Key signature with a verifier of its own and holds a signature to the container, permissions and expiry it issued, under each credential. It also passes against a container named in the environment (`ConfiguredAzureBlobStore`), and passed against a Blob API emulator run locally while this was built, under an account key and under a signature that emulator issued.

3. **The address in the configuration.** Schema 10 gives an `azure-blob` destination `account` and `container`, the `prefix` an `s3` one has, and an optional `endpoint`. With no endpoint it is the account's host at the public service. An endpoint's path is empty or the account's name, which is how a store on this machine is addressed. It must name an account and a container, may not decline verification, and no other kind may carry its fields. The configuration judges an address without the provider, and a parity test holds that judgement to `AzureBlobLocation.DefectOf` over every combination of good and bad parts.

4. **Either credential, sealed, and the kind said (contract 1.61).** A person stores the account key or a shared access signature for the container. Each crosses as an envelope sealed to the service's recipient key under a purpose of its own, bound to the destination's name, so neither opens as the other, as an access key, or for another destination (NFR-SEC-009). `set_destination_credentials` gains `kind`: `access-key`, which is what a request naming none means, `shared-key` or `sas`. An access key id goes with an access key only. The descriptor gains `account`, `container`, `authorised_by`, which says which credential is held, and `signature_expires`; `access_key_stored` now answers for either object store.

   A signature's expiry is read from the token itself and kept to. One that has already lapsed is refused when it is stored. One that lapses later is failed at the next sync, saying when it lapsed and how to store a new one, and no request is sent under it. The listing reports when it lapses, and the console marks it once it has.

   > **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--a-signature-is-named-before-it-lapses)).** A notice names the signature from two weeks before it lapses, and again once it has, until a new one is stored.

   The held file says which credential it holds, and each destination kind reads only the credentials it can use. A destination whose kind is changed after a credential was stored is told it holds none rather than being handed another API's secret.

   The new members are named for what they say, not for the secret. `KeyMaterialConfinementTests` refuses any contract member whose name contains "credential" unless it is argued for by name. These carry no key material, and a name that keeps the guard as narrow as it was is better than an exception to it.

5. **Served as a bucket is, through one check.** `DestinationKinds.IsObjectStore` is true of `s3` and `azure-blob`, and every place ADR-0091 taught to serve a bucket now asks it instead of naming a kind. A container is synced through the local path's copy and read back with the peer's random share. A direct-ship run leaves it behind for the sync after the run. It is restored from by listing its prefix when staging is lost, drilled and swept only on a cadence its operator states, repaired by delete and put, probed with one listing, trusted for the staging trim through its ledger, and adopted from into a staging set. Its failures are the bucket's three rows: no credential, a refusal and no answer. A lapsed signature is a fourth, and is failed like a refusal. The notice for an object the sweep found altered names who else could have altered it: whoever holds the account key or a signature for the container.

   > **Amended 2026-11 ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md)).** A direct-ship run writes through a container that is all its set has. Beside a local path or a peer, it is still left behind for the sync after the run.

   > **Amended 2026-11 ([ADR-0196 Amendment 6](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path)).** Beside a local path the run also sends each blob it lands there on to the container as it goes, never waiting on it. The container is still behind until the sync after the run.

   > **Amended 2026-11 ([ADR-0196 Amendment 2](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it)).** A set adopted from a container is adopted direct-ship, not into a staging set. Only the archive's metadata is copied to the machine.

   The host tests became one suite for both stores. Every case `Hosts.Tests/S3DestinationTests` and `Hosts.Tests/S3AdoptionTests` held is now in `Hosts.Tests/ObjectStoreDestinationTests` and `Hosts.Tests/ObjectStoreAdoptionTests`, run once against a bucket and once against a container. The two stores are therefore held to one behaviour, not two that could drift.

6. **Failure domain.** Independent unless declared otherwise, as [ADR-0018](0018-replica-failure-domains.md) Amendment 2 says of a cloud kind.

## Consequences

- **`azure-blob` is a served kind.** `dropbox` alone stays reserved, refused as before.
- **The build has two HTTP clients.** Each is in one assembly, named, closed off from the engine, composed only by the service, and sent only to the endpoint a person declared. A default run still makes no HTTP request (`DefaultBuildSilenceTests`, unchanged).
- **What a store learns.** Object keys, which are keyed identifiers and never file names; their sizes and timing; the account's name; and under a signature, the signature, which the account issued. Every object is sealed before it leaves the machine (T-9 unchanged).
- **The account key is the widest credential this product holds for anyone.** It opens every container in the account, not one bucket, and does not lapse. The service never overwrites, but whoever holds the service account can use the key directly (T-6, T-19). A signature issued for the one container, with only the permissions the sync needs and an expiry, is the narrower thing to give the service. The console and the CLI accept both, because a person may have only the key.
- **A signature lapses, and the service only says so after it has.** Until then the listing and the console report when it will. A notice ahead of the lapse is not built.

  > **Amended 2026-10 ([Amendment 1](#amendment-1-2026-10--a-signature-is-named-before-it-lapses)).** Built: a notice from two weeks before the lapse.
- **The recovery tool does not dial a container.** A container's replica has a local path's layout under its prefix, so a copy of that folder brought to local disk opens as any replica does ([architecture 08 §5](../architecture/08-restore-and-recovery.md)).
- **FR-REP-002 is met.** Both halves pass the shared contract suite, in process and against a real store when one is named.

## Alternatives considered

- **The vendor's SDK.** Rejected, for ADR-0091's reasons: the largest dependency closure in the product, with the retry, credential-discovery and telemetry machinery the pinned set exists to keep out, for a protocol this product uses five verbs of.
- **The account key alone.** Rejected. It is the account's master credential, and the narrower thing an operator should be able to hand the service is a signature for the one container that lapses when they choose.
- **A signature alone.** Rejected. A signature lapses, and an installation meant to run for years would need a person to issue and store a new one on a schedule. Some operators have only the key to give.
- **Tokens from the account's directory service.** Rejected for now. The service would need a second endpoint to dial, a refresh flow to run unattended, and a client registration, for a credential that, once issued, authorises the same requests.
- **One `object-store` kind with a field naming the API.** Rejected. The two addresses share only an endpoint and a prefix, and one kind would make every validation rule a branch. The configuration keeps a kind per API; the runtime treats them alike through `IsObjectStore`.
- **The credential members named for what they protect.** Rejected, see decision 4: the guard against key material on the wire is worth more than the more obvious name.

## Amendment 1 (2026-10) — a signature is named before it lapses

Decision 4 read a signature's expiry, reported it in the listing, and failed the sync once it passed. Ahead of the lapse, only the person who stored the signature was told, once, in the answer to the store. A signature issued for months lapses on a day nobody remembers. The first sign was a failed sync. For a destination nothing is synced to for weeks, or one kept only to restore from, there was no sign until the restore was refused.

### 1 From fourteen days ahead, a notice

Every scheduler pass asks, of each declared `azure-blob` destination holding a signature, when the signature lapses. So does every store of a credential. From fourteen days before the lapse, a notice keyed `signature-lapsing:` and the destination's id names three things: the destination, when the signature lapses in UTC, and both ways to store a new one. Fourteen days spans two weekends. A signature is issued by whoever administers the account, who may not be the person who reads the notices.

The expiry is in the token the service holds, so the question sends nothing and loads nothing. A shut background window ([ADR-0069](0069-the-background-window.md)) does not hold it back.

### 2 Again once it has lapsed

Once the expiry passes, the same notice says the signature expired and that nothing is sent under it. It is raised for a destination no set references as well, since a restore from that destination would be refused.

### 3 An acknowledgement holds until there is news

A person who acknowledged that the signature lapses on a date is not asked again on every pass. The lapse is news, and so is a signature with another expiry. Each has a text of its own, the same on every pass, so the notice is raised again only when one of them is new.

### 4 Resolved when it is no longer true

The notice is resolved, and kept on record as resolved, by any of three things:
- storing a signature that lapses more than fourteen days out;
- storing the account key instead;
- removing the destination.

A store resolves it at once rather than at the next pass. A credential file that will not read leaves the notice as it stands. That damage is said where the credential is used, as a failed sync, and is not a renewal.

### What this amendment does not do

- **Make the lead time a setting.** It is one constant, `Agent/SignatureLapseWatch`'s.
- **Renew the signature.** Only the account key or the account's directory can issue one, and the service is given a signature so that it holds neither.
- **Change the wire.** Notices already cross. The contract stays at the version it was.

### Alternatives considered

- **A lead time in proportion to the signature's lifetime.** Rejected. A token need not state when it started, and a one-day signature warned a fraction of a day ahead has had no warning.
- **A warning in the status derivation instead of a notice.** Rejected. Status recomputes from current facts, so it is for conditions that clear themselves. A lapsing signature clears only when a person stores a new one, and must reach that person even if nobody opens the status on the day it lapses.
- **Only for destinations a set references.** Rejected. A destination kept only to restore from is the one whose lapse nothing else reveals.

## Amendment 2 (2026-12) — an account with a hierarchical namespace is refused by name

A storage account may have a hierarchical namespace, which the service turns
on for its data-lake features. Its folders are then real objects, not
prefixes, and List Blobs answers differently in two ways that matter here
([List Blobs](https://learn.microsoft.com/en-us/rest/api/storageservices/list-blobs),
[Upgrading to Data Lake Storage](https://learn.microsoft.com/en-us/azure/storage/blobs/upgrade-to-data-lake-storage-gen2)):

- **The order.** `/` sorts lower than every other character. A listing is not
  in ordinal key order, which every store promises
  ([ADR-0012](0012-storage-provider-contract.md), Amendment 1). The in-step
  reading of a sync pass and the catch-all sweep both rest on that order
  ([ADR-0056](0056-incremental-reconciliation.md) Amendments 3 and 4).
- **The folders.** Each folder a blob's name makes, `blobs`, `blobs/data`,
  `blobs/data/ab`, is listed as a zero-length blob of its own. Their names are
  keys the grammar admits, so the provider would list them as objects. A copy
  would carry them, a sweep would try to read them as blobs, and a local
  destination given one would hold a file where a folder must be.

ADR-0012 Amendment 5 stated the order as a limit and argued it harmless. The
folders it did not know of.

**Decision.** The provider refuses to list from an account with a
hierarchical namespace, and says so by name (`Storage.AzureBlob/AzureBlobObjectStore`).

- **It asks the account before its first listing.** Get Account Information,
  addressed through the container so that a signature for the container may
  ask it, answers `x-ms-is-hns-enabled`. The answer is kept for the store's
  life, so a store asks once, and a listing after the first costs nothing
  more. The service opens a store for each pass, sweep and probe, so each of
  those asks once. It is counted as a metadata request, which is what the
  account bills it as.
- **A hierarchical namespace is an `IOException`.** It names the account,
  says what such an account does to a listing, and says to use an account
  without one. It is a failure, not an outage, since waiting does not change
  an account's namespace. A probe reads the destination failed with those
  words, and so does a sync, before anything is listed.
- **Only a listing is refused.** A put, a read or a delete of one key is the
  same on either namespace, so none of them asks.
- **An account that will not answer is listed as before.** A signature may
  not be allowed to ask, or an emulator may not know the question. The
  provider logs that it had no answer (event 2755) and does not ask again. The
  question guards against a known misfit, and a store that cannot be asked is
  no worse off than before.

**What it leaves.** Supporting such an account would mean listing it through
its own folder operations and merging, a request for each folder, about
77 000 of them under the data blobs at scale M. That is not built. An
account's namespace can be turned on after the destination was added, and
only the next listing finds out, which a sync, a sweep or a probe makes soon
after.

**Built:** `Storage.AzureBlob/AzureBlobObjectStore`; `TestSupport/AzureBlobTestServer`
answers Get Account Information and is told which namespace it has;
`Storage.ContractTests/AzureBlobObjectStoreTests`:

- a listing of an account with a hierarchical namespace is refused, naming
  the account and why, before anything is listed, under the account key and
  under a signature;
- an account with a flat namespace is asked once for the store's life and
  lists as before;
- an account that will not say lists as before and is not asked again;
- a put, a read and a delete ask nothing of the account.

`Hosts.Tests/AzureBlobDestinationTests`: a probe of such an account and a sync
to it are failed, naming it, with nothing listed. Against the provider
before, the four listing tests failed; the guard passed both ways.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-10 | Accepted | Built end to end: the provider over the platform's HTTP client with a Shared Key signer of its own, the shared contract suite against an in-process store under both credentials, the account key or shared access signature sealed into the state directory (contract 1.61, schema 10), every site that served a bucket serving a container through one check, the CLI's options and the console's editor; [ADR-0091](0091-an-s3-compatible-destination.md), [ADR-0012](0012-storage-provider-contract.md), [ADR-0027](0027-services-scheduling-status-telemetry.md) §3, [ADR-0034](0034-hub-and-spoke-destinations.md) §5, [ADR-0035](0035-destination-fitness.md), [ADR-0042](0042-write-only-repositories.md) decision 6, [ADR-0043](0043-structured-logging-and-diagnostics.md) and [ADR-0061](0061-adopt-a-destinations-archives.md) amended |
| 2026-10 | Amended (related) | [ADR-0012](0012-storage-provider-contract.md#amendment-5-2026-10--the-revisit-three-providers-and-the-faults-this-record-named) Amendment 5: a resumed listing starts at the store (`startFrom`) rather than reading the pages before the key, and a throttle that outlasts the attempts is a busy store, unavailable rather than failed |
| 2026-10 | Accepted; built (amended) | [Amendment 1](#amendment-1-2026-10--a-signature-is-named-before-it-lapses): a signature is named in a notice from two weeks before it lapses, and again once it has, until a new one, the account key or the destination's removal resolves it (`Agent/SignatureLapseWatch`, `Agent/Scheduler`; `Hosts.Tests/AzureBlobDestinationTests`) |
| 2026-10 | Amended (related) | [ADR-0103](0103-a-restore-plan-names-what-is-held-only-in-an-archival-tier.md): the provider says which object its store holds only in an archival tier, from the access tier a HEAD answers with, and refuses a read of an archived blob as archived, and declares `ArchivalTiers`. A restore's plan names those objects. |
| 2026-10 | Amended (related) | [ADR-0111](0111-a-cloud-destination-says-what-its-store-was-asked.md): the provider tells an observer in its options of every request it sends, once an attempt, with its body's length and the length its answer said its body was, and the service counts them by destination and by day for the destination's status row (contract 1.69). |
| 2026-10 | Amended (related) | [ADR-0171 Amendment 4](0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-4-2026-10--a-delete-an-account-keeps-under-soft-delete-is-counted-and-noticed-nowhere): the provider reads from a delete's own answer whether it was permanent, and reports one the account kept under soft delete as such, still in one request. |
| 2026-11 | Amended (related) | [ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md): a direct-ship run writes through a container that is all its set has. |
| 2026-11 | Amended (related) | [ADR-0196 Amendment 2](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it): a set adopted from a container is adopted direct-ship, with only the archive's metadata copied to the machine. |
| 2026-11 | Amended (related) | [ADR-0196 Amendment 6](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path): beside a local path a direct-ship run sends each blob it lands there on to the container as it goes, never waiting on it; the container is still left behind for the sync after the run. |
| 2026-12 | Accepted; built (amended) | [Amendment 2](#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name): the provider asks the account before its first listing whether it has a hierarchical namespace, which lists `/` first and lists each folder as a blob, and refuses one that has by name, as a failure; a probe and a sync say so before anything is listed, and an account that will not answer is listed as before (`Storage.AzureBlob/AzureBlobObjectStore`; `Storage.ContractTests/AzureBlobObjectStoreTests`, `Hosts.Tests/AzureBlobDestinationTests`) |
| 2026-12 | Amended (related) | [ADR-0012 Amendment 13](0012-storage-provider-contract.md#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read): each listing is held to the contract as it is read through the check the S3 provider shares, which passes over the key a listing starts at in place of the provider's own test, and refuses a listing out of key order naming the container and the keys (`Storage.AzureBlob/AzureBlobObjectStore`; `Storage.ContractTests/AzureBlobObjectStoreTests`; `Hosts.Tests/AzureBlobDestinationTests`) |
