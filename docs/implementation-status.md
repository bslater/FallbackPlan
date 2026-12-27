# Implementation status

**Status:** maintained · **Checked by:** [`eng/check-adr-status.py`](../eng/check-adr-status.py)

---

One hundred and two decision records say what this system should do. This says which of them the code actually does, and — where the answer is "some of it" — which part.

It exists because the two drift apart silently and in one direction. An ADR is written before the work and is never wrong afterwards; nothing in it goes red when the thing it decided turns out to be half-built. The [traceability matrix](requirements/traceability.md) had exactly this failure and had to be rebuilt from fiction: 73 of its 86 test citations named classes nobody had written. That repair is the reason this page cites files rather than intentions, and the reason a checker resolves it on every run.

**A row claims only what a named file establishes.** Where a decision is partly built, the row says so and the section below it names the missing half. "Specified only" is not a criticism — most of those are phase 3 and 4 work that is correctly not started — but it is never left to be inferred from silence.

**Legend**

| State | Means |
|-------|-------|
| **Built** | The decision is in the code and tests hold it to it |
| **Partly built** | A named part shipped and a named part did not — see the notes below |
| **Specified only** | Decided and written down; nothing implements it yet |
| **Applied** | Not code: a licence, a policy, or a build arrangement that is in force |

---

## By decision

| ADR | Decision | State | Where it is |
|-----|----------|-------|-------------|
| [0001](adr/0001-licence-and-contribution-model.md) | Licence and contribution model | **Applied** | [`LICENSE`](../LICENSE), [`LICENSING.md`](../LICENSING.md), [`CONTRIBUTING.md`](../CONTRIBUTING.md) |
| [0002](adr/0002-segmentation-strategy.md) | Segmentation strategy | **Built** | `Repository.Segmentation/FixedSegmentReader`, `Repository.Segmentation/CdcSegmentReader` · `Repository.ConformanceTests/SegmentationConformanceTests` |
| [0003](adr/0003-canonical-metadata-encoding.md) | Canonical metadata encoding | **Built** | `Repository.Format/Cbor/CanonicalCbor*` · `Repository.FuzzTests/ParserFuzzTests`; an encode reuses the encoder its thread kept from the last ([Amendment 1](adr/0003-canonical-metadata-encoding.md#amendment-1-2026-12--an-encode-reuses-the-encoder-its-thread-kept-from-the-last)), held by `Repository.Tests/Cbor/KeptCborWriterTests` |
| [0004](adr/0004-segment-hash-function.md) | Segment hash function; SHA-256 kept, and no field records it (Amendment 1) | **Built** | `Repository.Crypto/ContentHasher`, `Domain/Profiles/ContentHashProfile` · `Repository.ConformanceTests/IdentifierConformanceTests` · measured by `PerformanceTests/HashThroughputBenchmark` |
| [0005](adr/0005-aead-suite-and-nonce-construction.md) | AEAD suite and nonce construction | **Built** | `Repository.Crypto/RecordCipher`, `Repository.Crypto/BlobKeyDeriver` · six requirements, all traced |
| [0006](adr/0006-object-identifiers-and-dedup-trust-domains.md) | Object identifiers and dedup trust domains | **Built** | `Repository/DedupTrustGate` · under the device domain a writer's own copy is any live entry it published, not only the winning one (`Repository.Tests/DedupTrustDomainTests`, [amended 2026-10](adr/0006-object-identifiers-and-dedup-trust-domains.md#amendment-2026-10--a-devices-own-copy-is-one-it-holds-not-only-one-that-wins)) · [notes](#0006--the-integrity-guard-is-built-and-one-thing-is-deliberately-not) |
| [0007](adr/0007-logical-object-identifiers-in-manifests.md) | Manifests carry logical identifiers only | **Built** | `Repository.Format/Manifests/*`, `Repository.Format/Manifests/SourceIdentityHint`, `Repository/SourceIdentityLookup` · `Repository.Tests/Index/IndexPrecedenceTests`, `Repository.Tests/Format/SourceIdentityHintCodecTests` · [notes](#0007--device-specific-facts-live-outside-the-manifest-and-one-of-the-two-is-built) |
| [0008](adr/0008-index-generations-and-checkpoints.md) | Index generations, deltas, checkpoints | **Partly built** | `Repository.Index/IndexDeltaCodec`, `Repository.Index/WriterSequence`, `Repository.Index/IndexLoader` — the deltas, their chains and void deltas, and from format 4 each delta's index generation, by which a gap ages and is judged at 8 ([ADR-0096](adr/0096-format-4-an-index-generation-per-delta.md), `Repository.Tests/Index/IndexGenerationTests`); `Repository/IndexDeltaBudget` cuts a publication's entries into deltas at blob boundaries under the 16 MiB metadata bound, and `Repository.Index/IndexPublisher` refuses an index object over it (`Repository.Tests/DeltaSplitPublicationTests`, `Repository.Tests/Index/OversizedIndexObjectTests`); from format 5 a checkpoint carries the deltas it subsumes, verbatim, `Repository.Index/IndexCheckpointer` publishes one after a backup once 64 are uncovered, and `Repository.Index/IndexLoader` reads each carried delta from it and fetches only the rest, acting on no watermark and no checkpoint entry ([ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md), `Repository.Tests/Index/CheckpointBundleTests`, `Repository.Tests/Index/IndexCheckpointerTests`, `Hosts.Tests/IndexCheckpointServiceTests`); a store retires the deltas its own settled checkpoints carry, at staging, a metadata store, a local path and an object store, and at a peer under a person's grant ([ADR-0098](adr/0098-a-store-retires-what-its-own-checkpoints-carry.md), `Repository.Index/DeltaRetirer`, `Repository.Tests/Index/DeltaRetirerTests`, `Hosts.Tests/DeltaRetirementServiceTests`) ([Amendment 1](adr/0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first), [Amendment 2](adr/0008-index-generations-and-checkpoints.md#amendment-2-2026-10--format-5-meets-five-of-the-six), [Amendment 3](adr/0008-index-generations-and-checkpoints.md#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry), [notes](#0008-0017--the-deltas-are-built-format-5-checkpoints-them-and-two-writers-are-ranked-by-id)) · the product's two rebuilds pass `Repository.Index/SequenceAccounting`, so a journal record or a named blob is not a gap (`ArchitectureTests/IndexLoadAccountingTests`, `Repository.Tests/SequenceAccountingTests`) · `Repository.Index/ObservedHead` reads the deltas' sequences, the number each checkpoint drew ([Amendment 4](adr/0008-index-generations-and-checkpoints.md#amendment-4-2026-11--the-witness-counts-the-number-a-checkpoint-drew)) and the journal keys back as a rollback witness, so a writer whose allocation state fell behind its own published history adopts the repository's head at archive open (`Hosts.Tests/ObservedHeadAdoptionTests`); and where the whole state directory rolled back, the destination's journal keys are the witness ([ADR-0062](adr/0062-the-destination-is-the-rollback-witness.md), `Hosts.Tests/DirectoryRollbackTests`), with, at a local path or an object store, the number each checkpoint the archive lacks drew, read from its prefix ([Amendment 5](adr/0008-index-generations-and-checkpoints.md#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks)), and at a peer the same, over its retrieval session, for the checkpoints its inventory names ([Amendment 6](adr/0008-index-generations-and-checkpoints.md#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks), `Hosts.Tests/PeerRollbackTests`), each prefix read once at each destination while the service holds the archive open ([Amendment 7](adr/0008-index-generations-and-checkpoints.md#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination), `Repository.Index/CheckpointPrefixes`) |
| [0009](adr/0009-garbage-collection-safety.md) | Garbage collection safety | **Built** | `Repository.Index/Journal/IntentLifecycle`, `Retention/StagingSweep`, `Retention/CollectionPlanner`, `Retention/RetentionRunner`, `Repository/DedupTrustGate`, `Repository/TombstoneKeys` · `Retention.Tests/RetentionCycleTests`, `Retention.Tests/ClockSkewTests`, `Retention.Tests/CollectionBesideABackupTests`, `Retention.Tests/SweepFailureTests`, `Application.Tests/ClockSkewMarginTests`, `Hosts.Tests/ClockSkewMarginServiceTests`, `Hosts.Tests/RetentionBesideABackupTests`, `InterruptionTests/CompactionInterruptionTests`, `Retention.Tests/CollectionInterruptionTests`, `Hosts.Tests/PeerRetentionInterruptionTests` · [notes](#0009--the-collector-is-built-and-now-so-is-compaction) |
| [0010](adr/0010-local-store-separation.md) | Local store separation | **Built** | `Application/LocalState` · `Repository.Tests/EndToEnd/LocalStateSeparationTests` · `Repository.Tests/CatalogueTests` · `Repository.Tests/Catalogue/CataloguePoolingTests` (catalogue connections are unpooled, [ADR §Amendment 3](adr/0010-local-store-separation.md#amendment-3-2026-09--the-catalogues-connections-are-not-pooled)) · `Agent/ServiceRuntime` · `Agent/CatalogueRebuild` · `Hosts.Tests/CatalogueRebuildAtOpenTests` (a discarded or lost catalogue is rebuilt at open, [ADR §Amendment 4](adr/0010-local-store-separation.md#amendment-4-2026-09--a-catalogue-discarded-is-rebuilt-before-it-is-read); a file SQLite cannot read is discarded and rebuilt rather than failing every open of its set, [ADR §Amendment 6](adr/0010-local-store-separation.md#amendment-6-2026-10--a-catalogue-file-sqlite-cannot-read-is-discarded); a rebuild that falls short says so in a notice until one reads everything, [ADR §Amendment 7](adr/0010-local-store-separation.md#amendment-7-2026-10--a-rebuild-at-open-that-falls-short-says-so)) · `ArchitectureTests/StateFileReadTests` (a store that saves through the atomic replace reads through it too, so a read on Windows that meets a save reads one whole version, [ADR §Amendment 8](adr/0010-local-store-separation.md#amendment-8-2026-10--durable-local-state-is-read-whole-while-it-is-saved); a store that renames a temporary of its own into place reads the same way, [ADR §Amendment 9](adr/0010-local-store-separation.md#amendment-9-2026-10--a-file-a-store-renames-into-place-is-read-sharing-deletion-too)) · `Application.Tests/AtomicFileTests` (a replace refused on Windows for contention waits at random, at least 383 ms and at most 766 ms in all, [ADR §Amendment 10](adr/0010-local-store-separation.md#amendment-10-2026-10--a-contended-replace-waits-long-enough-and-not-in-step)) · `Agent/ArchiveHandle` · `ArchitectureTests/CatalogueConnectionTests` · `Repository.Tests/Catalogue/CatalogueConnectionsTests` (a set's backup has the archive's catalogue connection to itself, and a sync, retention, a deletion and a heal each open their own, [ADR §Amendment 5](adr/0010-local-store-separation.md#amendment-5-2026-10--a-sets-backup-has-the-catalogues-connection-to-itself)) |
| [0011](adr/0011-commit-versus-replication-semantics.md) | Commit versus replication semantics | **Built** | `Application/DestinationSyncStore` (the per-replica half), `Repository/SnapshotPublication` (the commit half) · [notes](#0011-0018--commit-is-per-replica-and-there-are-now-many-replicas) |
| [0012](adr/0012-storage-provider-contract.md) | Storage provider contract | **Partly built** | `Storage.Abstractions`, `Storage.Local`, `Storage.S3`, `Storage.AzureBlob`, `Storage.Abstractions/IPrefixedObjectStore`, `Storage.Abstractions/StoreUnreachableException`, `Storage.Abstractions/StoreUnavailableException`, `Storage.Abstractions/StoreBusyException`, `Storage.Abstractions/StoreFullException`, `Storage.Abstractions/StoreQuotaExceededException`, `Repository/StoreAdmission`, `Repository/RepositoryLifecycle`, `Repository/ReplicaSweep`, `Agent/DestinationShipSink`, `Storage.Abstractions/ListingMerge`, `Agent/PeerFilledObjectStore` · `Storage.ContractTests`, `Storage.ContractTests/S3ObjectStoreContractTests`, `Storage.ContractTests/AzureBlobObjectStoreContractTests`, `Storage.ContractTests/Fat32LocalFileSystemObjectStoreContractTests`, `Storage.ContractTests/ExFatLocalFileSystemObjectStoreContractTests`, `Storage.ContractTests/LocalStoreFullTests`, `Hosts.Tests/LocalDestinationFullTests`, `Storage.ContractTests/LocalStoreQuotaTests`, `Hosts.Tests/LocalDestinationQuotaTests`, `Storage.ContractTests/S3ObjectStoreTests`, `Storage.ContractTests/AzureBlobObjectStoreTests`, `Hosts.Tests/AzureBlobDestinationTests`, `Repository.Tests/StoreAdmissionTests`, `Retention.Tests/EventualListingTests`, `Storage.ContractTests/CapabilityIntersectionTests`, `Hosts.Tests/ShipSinkCapabilityTests`, `Hosts.Tests/ObjectStoreDestinationTests`, `Hosts.Tests/S3DestinationTests`, `Storage.ContractTests/ListingMergeTests`, `Hosts.Tests/UnionListingOrderTests`, `Storage.ContractTests/LocalStoreListingWalkTests`, `Storage.ContractTests/ObjectStoreContractTests`, `Storage.Abstractions/ListingContract`, `Storage.ContractTests/ListingContractTests`, `Agent/PeerRetrievalObjectStore`, `Hosts.Tests/PeerListingOrderTests` · [notes](#0012--the-contract-is-real-it-has-three-providers) |
| [0013](adr/0013-recovery-kit.md) | Recovery kit contents and format | **Applied** | Superseded by [ADR-0060](adr/0060-the-passphrase-is-the-recovery-credential.md): no kit exists to be built. What the record set in motion and still stands is the standalone tool, `Recovery/RecoverySession`, which now opens from the passphrase and the descriptor; [notes](#0060--the-passphrase-is-the-recovery-credential) |
| [0014](adr/0014-format-versioning-and-stability.md) | Format versioning and pre-1.0 posture; format 1 withdrawn before freeze (Amendment 1) | **Built** | `Domain/FormatLimits`, `Domain/FormatVersions` · `Repository.Format/Descriptor/RepositoryDescriptorCodec` · `Repository/RepositoryLifecycle` · `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Domain.Tests/FormatVersionsTests` · formats 2 to 7 are each read and creatable, each by its required features · [notes](#0014--one-format-and-a-refusal-by-name) |
| [0015](adr/0015-legacy-importer-isolation.md) | Legacy importer isolation | **Partly built** | `FallbackPlan.Import.Abstractions` · [notes](#0015--the-seam-is-the-decision-and-the-seam-is-built) |
| [0016](adr/0016-blob-identifier-formation.md) | Blob identifiers are writer-allocated | **Built** | `Domain/Identifiers/BlobId`, `Domain/IBlobCounterAllocator` · `InterruptionTests/SequenceRollbackTests` holds the refusal when an identifier is ever reused |
| [0017](adr/0017-index-entry-supersession.md) | Index entry supersession and precedence | **Partly built** | `Repository.Index/IndexEntry`, `Repository.Index/IndexLoader` · `Repository.Tests/Index/IndexPrecedenceTests` — the rules as written; no entry carries a generation and the generation never advances, so between two writers the writer id decides a relocation (`Retention.Tests/CompactionCollectionTests`, [Amendment 1](adr/0017-index-entry-supersession.md#amendment-1-2026-10--precedence-as-built-and-the-writer-it-favours), [notes](#0008-0017--the-deltas-are-built-format-5-checkpoints-them-and-two-writers-are-ranked-by-id)) · `Repository/CompactionPass` declines a relocation that would not stand, so a published compaction stands whichever writer published it (`Hosts.Tests/CompactionRetentionTests`, [Amendment 2](adr/0017-index-entry-supersession.md#amendment-2-2026-10--the-compactor-declines-a-relocation-that-would-not-stand)) · from format 4 an entry ranks by its delta's index generation, so a relocation outranks what it relocates and the pass declines none (`Repository.Catalogue/Catalogue`, `Repository.Tests/Index/IndexGenerationTests`, [Amendment 3](adr/0017-index-entry-supersession.md#amendment-3-2026-10--format-4-ranks-an-entry-by-its-index-generation)); a checkpoint's own entries are ranked nowhere, and from format 5 a checkpoint carries deltas, each ranked as itself ([ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md)); superseded entries are never retired |
| [0018](adr/0018-replica-failure-domains.md) | Replica failure domains | **Built** | `Application/StatusModel` · `Repository.Tests/EndToEnd/ApplicationServiceTests` · [notes](#0011-0018--commit-is-per-replica-and-there-are-now-many-replicas) |
| [0019](adr/0019-third-party-dependency-policy.md) | Third-party dependency policy | **Applied** | `ArchitectureTests/DependencyRuleTests` — the policy is a test, not a promise |
| [0020](adr/0020-ed25519-signing-key-semantics.md) | Ed25519 signing key semantics | **Built** | `Repository.Crypto/RepositorySigner` · `Repository.ConformanceTests/Ed25519ConformanceTests` |
| [0021](adr/0021-consume-bodu-via-committed-package-feed.md) | Bodu as prebuilt packages — from nuget.org since Amendment 2, a package released alone is taken alone since Amendment 3, and all six are at upstream's lock-step 1.3.0 since Amendment 4 | **Applied** | [`nuget.config`](../nuget.config), [`Directory.Packages.props`](../Directory.Packages.props), [`external/packages/`](../external/packages/README.md) |
| [0022](adr/0022-standalone-metadata-records-and-index-identifiers.md) | Standalone records and index identifiers | **Built** | `Repository.Format/Records/*`, `Repository.Index/IndexDeltaCodec` · `Repository.FuzzTests/ParserFuzzTests`, `Repository.Tests/Index/IndexPlaneTests` · Decision 7's fifth case, a Completed retirement accounting for every number its intent named ([ADR-0092](adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md)): `Repository/ReservingIntentScope`, `Repository.Index/WriterSequence` · `Repository.Tests/IntentReservationTests` · Decision 7's case 4, amended to account for a number any intent or extension names whether or not the blob exists, which subsumes the fifth: `Repository.Index/SequenceAccounting`, passed by the service's catalogue rebuild and the CLI's rebuild-index (`Repository.Tests/SequenceAccountingTests`, `ArchitectureTests/IndexLoadAccountingTests`) |
| [0023](adr/0023-cdc-v1-rabin-parameters.md) | cdc-v1 Rabin fingerprint parameters | **Built** | `Repository.Segmentation/RabinFingerprint` · `Repository.FuzzTests/CdcPropertyTests` |
| [0024](adr/0024-include-exclude-rule-dialect.md) | Include/exclude rule dialect | **Built** | `Domain/PathRules` · `Repository.ConformanceTests/PathRulesConformanceTests` |
| [0025](adr/0025-compaction-reseals-records.md) | Compaction re-seals records | **Built** | `Repository/BlobCompactor`, `Repository/CompactionPublication`, `Repository/CompactionPass`, `Retention/CompactionPolicy` — but as [0067](#0067--the-rewrite-that-holds-no-key)'s keyless rewrite, not as this record's re-sealing, which format 3 superseded and format 2 never reached · `Repository.Tests/Index/CompactionIndexTests`, `InterruptionTests/CompactionInterruptionTests`, `Hosts.Tests/CompactionRetentionTests` · [notes](#0025--decrypt-and-reseal-superseded-for-format-3) |
| [0026](adr/0026-phase-1-capture-shapes.md) | Phase-1 capture shapes | **Partly built** | `Filesystem.Local/LocalFileSystemSource`, `Filesystem.Local/PosixInterop`, `Filesystem.Local/PosixHandleInterop`, `Filesystem.Local/PosixDirectoryScope` · `Filesystem.Tests/LocalScanTests` · a restore makes a FIFO again where the target does, and keeps a socket and a device recorded (2026-12 amendment; `Domain/SpecialFiles`, `Restore/RestoreExecutor`, `Repository.Tests/RestoreFifoTests`) · so does the recovery tool, and neither makes a FIFO over a file the run restored (2026-12 amendment; `Recovery/RecoverySession`, `Repository.Tests/RecoveryFifoTests`) · a resume leaves a FIFO it made earlier as it stands and gives it its metadata again (2026-12 amendment; `Domain/SpecialFiles`, `Domain.Tests/FifoProbeTests`) · [notes](#0026--the-shapes-are-captured-the-posix-traversal-is-handle-relative-and-one-gap-is-left) |
| [0027](adr/0027-services-scheduling-status-telemetry.md) | Scheduling, job state, status, telemetry | **Built** | `FallbackPlan.Agent`, `Application/JobStateStore`, `Domain/Diagnostics/EngineDiagnostics` · `Hosts.Tests/*`, `ArchitectureTests/TelemetrySilenceTests`, `Hosts.Tests/DefaultBuildSilenceTests`, `Repository.Tests/EndToEnd/TelemetryPrivacyTests` (the instruments fire, every attribute on the allowlist, and the live catalogue's projection timed apart from the publication) |
| [0028](adr/0028-service-boundary-and-deployment-topologies.md) | The service boundary | **Partly built** | `FallbackPlan.Api`, `Cli/OperationGateway` · [ADR §Implementation status](adr/0028-service-boundary-and-deployment-topologies.md#implementation-status-2026-08) · `Hosts.Tests/ClientModeTests` — §3's rule holds for writes as well as reads: a backup naming a set and no repository is run by the local service, and a missing one is refused naming both ways forward |
| [0029](adr/0029-pipeline-and-service-concurrency.md) | Pipeline and service concurrency | **Built** | `Repository/ArchiveSession` · `Domain/Configuration/CapturePolicy` (its concurrency bound — the only configured limit the product has) · `Agent/JobScheduler` (a backup cancelled before it starts leaves the queue at the command; a sync or sweep answers only once the queue has released its pair; a stopping queue answers what it never started, a person's sync among it) · [ADR §Implementation status](adr/0029-pipeline-and-service-concurrency.md#implementation-status-2026-08) · [ADR §Amendment (2026-09)](adr/0029-pipeline-and-service-concurrency.md#amendment-2026-09-the-cpu-cap-this-record-anticipated-was-never-built) · [ADR §Amendment 5](adr/0029-pipeline-and-service-concurrency.md#amendment-5-2026-09-a-queued-cancel-is-immediate) · [ADR §Amendment 6](adr/0029-pipeline-and-service-concurrency.md#amendment-6-2026-09-a-job-answers-once-it-has-left-the-queue) · [ADR §Amendment 7](adr/0029-pipeline-and-service-concurrency.md#amendment-7-2026-11-a-stopping-queue-answers-what-it-never-started) · [ADR §Amendment 8](adr/0029-pipeline-and-service-concurrency.md#amendment-8-2026-11-the-stop-answers-a-queued-sync-through-a-callback-of-its-own) · `Repository.Packing/SealedBlob` (a sealed data blob forced to disk by its upload, not by the archive loop) · [ADR §Amendment 9](adr/0029-pipeline-and-service-concurrency.md#amendment-9-2026-11-a-sealed-blob-is-forced-to-disk-by-its-upload-not-by-the-archive-loop) · `Repository.Packing/BlobWriter` (a data blob's writer forcing nothing to disk as it opens, and hashing a large record beside its spool write) · [ADR §Amendment 10](adr/0029-pipeline-and-service-concurrency.md#amendment-10-2026-11-a-data-blobs-writer-forces-nothing-to-disk-as-it-opens) · [ADR §Amendment 11](adr/0029-pipeline-and-service-concurrency.md#amendment-11-2026-11-the-barriers-three-hashes-run-beside-each-other) · `Repository.Tests/OneSegmentFileTests` (a file of at most one segment archived without staging) · [ADR §Amendment 12](adr/0029-pipeline-and-service-concurrency.md#amendment-12-2026-12-a-file-of-at-most-one-segment-is-not-staged) |
| [0030](adr/0030-peer-identity-and-pairing.md) | Peer identity and pairing | **Partly built** | `FallbackPlan.Protocol`, `Protocol/PairingInvite.cs` · [notes](#0030--the-socket-exists) |
| [0031](adr/0031-exception-messages-are-resources.md) | Exception messages are resources | **Built** | `Domain/Resources/Strings.g.cs`, `Repository.Format/Resources/Strings.g.cs`, [`eng/generate-resources.py`](../eng/generate-resources.py) · CI: accessors match their resx · `ArchitectureTests/ExceptionMessageTests`, `ArchitectureTests/ServiceAnswerTests`, `ArchitectureTests/HandlerWordsTests` and `ArchitectureTests/AgentWordsTests`: no exception's message, no service answer, no word of the command handler's own, none of the agent's notices, warnings or mail, none of its verbs' output, and none of a drill's, a sweep's or the diagnostic bundle's words, none of the peer exchange's reasons or lines, none of the account refusals or a job's reasons, none of what a probe found, why a store cannot be opened or how far a run's write-behind got, none of a run's result, why a set's next backup walks in full or why a circular capture is refused, none of a store's refusal of a listing out of order, a refused sender, a backup's name or where a set's newest backup is held, none of what damage reaches or what a destination lacks after a sync, none of why a restore would not fit, none of a schedule's defect, none of what stands in a restore's way or a path past its limit, none of a byte rate's, a byte size's or a processor share's defects, none of a peer's address's or a background window's defects or a hub's space floor, none of who holds the writer role, a root label's defect or the damage still standing, none of mail settings' or destination addresses' defects, none of a set's status warnings or a row's reasons, none of what a restore plan refuses and declares or why a folder's names go unused, none of what a receipt says of an item or why a run wrote nothing, none of what a plan says a target cannot keep of captured metadata, none of what a run behind kept, none of why a record will not read, a file will not assemble or a copy will not repair, none of why a restored path is refused, none of why a capture rule is refused, none of why an alternate stream was not written back or kept, none of a new repository's settings' defects, none of a capture policy's defects, none of what a target refuses for a FIFO, a junction or compression, none of why a POSIX ACL or a Windows descriptor is held back, none of why one piece of an item's metadata is not kept, none of what a restore says of metadata it did not apply, none of the recovery tool's notes, none of its reasons or what it says a restore did not apply, and none of its own lines or its warning on paths, and none of why a scan could not capture an entry, and none of a format refusal's default message or of a winning entry in a deleted blob, and none of why a load of the index passes over an object or reports a gap, why a read of the journal counts a record as live, why a blob's reader refuses a record, why a padded record's padding is refused, why a repository's descriptor is refused, why a forensic rebuild reports damage, why a dry run keeps a backup, what a retention pass says of collection, compaction and its sweep, why a sweep defers a delete or what damage it found, what a receipt report says, why a pairing is refused, why a filed receipt cannot be read, why a contract, a remote binding or a key is refused, a deletion's outcome line or a helper's silent exit, a listing's refusal or a pipe that names no owner, what changed since a restore plan was kept, why diagnostics are not written or a log level is refused, why the console's passphrase gate mints nothing, why its host refuses a ceremony, what it says of a credential, a password or a passphrase typed, or a job's state, a notice that names nothing, a kept plan's refusal, a request the service refused, a verb asked without a passphrase, a restore's report line, a verb's mode line, what a verification, a check, a backup's report, a change preview or a letting-go says, a verb's note of where it ran, a session's line or an empty list, what a pairing, a claim, a discovery or an adoption says, what the settings show, what a diagnostics export says, the status matrix's background lines or a dropped log page's warning, what a job's report, its changes or its failures say, what the verbs that work in this process say of what they did, a destination row's verification, drill or files line, what a store was asked, what it holds only in an archival tier or why a set read live, where a destination's proof of new backups stands and what a plan says of a backup not proven, the run a kept plan names and why a destination credential is refused, a restore run left unfinished and what a restore read, the listing and letting go of a direct restore's parts, how a kept restore receipt is headed, what a restore's plan says of what it writes, reads and needs, what it holds back, keeps and is held to, the word a restore's outcome or an item's is said in, the status matrix's words and the labels a line is written after, the snapshot listing's words, the kinds ls lists and a verification's level, a catalogue rebuild's report, the words for a job's state, a snapshot's state at a destination and a destination row's state and proof, the status matrix's tokens, the snapshot listing's tokens, a peer's role in both directions, or the agent's labels, written in the code, and no pairing's role in the code's spelling (Amendments 1–109); `Hosts.Tests/DrillSentencesTests`, `Hosts.Tests/SweepSentencesTests`, `Hosts.Tests/BundleReadmeTests`, `Hosts.Tests/ExchangeReasonsTests`, `Hosts.Tests/PairingSentencesTests`, `Hosts.Tests/AccountRefusalsTests`, `Hosts.Tests/JobReasonsTests`, `Hosts.Tests/DestinationProbeSentencesTests`, `Hosts.Tests/RunResultSentencesTests`, `Hosts.Tests/CircularCaptureSentencesTests`, `Hosts.Tests/HeldElsewhereSentencesTests`, `Hosts.Tests/DamageReachSentencesTests`, `Hosts.Tests/ShortfallSentencesTests`, `Repository.Tests/EndToEnd/RestoreSpaceSentencesTests`, `Application.Tests/ScheduleDefectTests`, `Repository.Tests/EndToEnd/RestoreWaySentencesTests`, `Application.Tests/MeasureDefectTests`, `Application.Tests/SettingDefectTests`, `Application.Tests/LockLabelDamageSentencesTests`, `Application.Tests/EmailAndAddressDefectTests`, `Application.Tests/StatusSentencesTests`, `Repository.Tests/EndToEnd/RestorePlanSentencesTests`, `Repository.Tests/EndToEnd/RestoreItemSentencesTests`, `Repository.Tests/EndToEnd/RestoreMetadataSentencesTests`, `Repository.Tests/EndToEnd/RunBehindSentencesTests`, `Repository.Tests/EndToEnd/RepositoryReadSentencesTests`, `Repository.Tests/EndToEnd/ReplicaRepairTests`, `Domain.Tests/RestorePathsSentencesTests`, `Domain.Tests/PathRuleSentencesTests`, `Domain.Tests/AlternateStreamsSentencesTests`, `Domain.Tests/Configuration/SettingsDefectSentencesTests`, `Domain.Tests/Configuration/CapturePolicyDefectSentencesTests`, `Domain.Tests/TargetRefusalSentencesTests`, `Domain.Tests/AclTranslationTests`, `Domain.Tests/DescriptorTranslationTests`, `Domain.Tests/MetadataRulesSentencesTests`, `Domain.Tests/MetadataWriterSentencesTests`, `Hosts.Tests/RecoveryNoteSentencesTests`, `Filesystem.Tests/ScanFailureSentencesTests`, `Repository.Tests/Format/FormatRefusalSentencesTests`, `Repository.Tests/Index/IndexLoadSentencesTests`, `Repository.Tests/Index/JournalReadSentencesTests`, `Repository.Tests/Packing/BlobReadSentencesTests`, `Repository.Tests/Format/PaddingRefusalSentencesTests`, `Repository.Tests/Format/DescriptorRefusalSentencesTests` and `Repository.Tests/EndToEnd/ForensicRebuildTests` hold each case a drill, a sweep, a bundle's README, an exchange's reason, a pairing's or a replica's line, an account refusal, a job's reason, a probe's finding, a store's refusal, a write-behind's end, a run's result, a full walk's reason, a circular capture, a sync held elsewhere, what damage reaches, what a sync lacks, why a restore would not fit, a schedule's defect, what stands in a restore's way, a measure's defect, a setting's defect, the writer role's holder, a label's defect, damage still standing, a mail setting's defect, an address's defect, a set's status warnings, a row's reasons, a restore plan's conflicts and notes, a folder's unused names, a receipt's items, what a target cannot keep of captured metadata, what a run behind kept, why a read, an assembly or a repair failed, why a restored path is refused, why a capture rule is refused, why an alternate stream was not written back or kept, what a new repository's settings are refused for, what a capture policy is refused for, why a target did not make a FIFO, a junction or compression, why a POSIX ACL or a Windows descriptor is held back, why one piece of an item's metadata is not kept, what a restore did not apply of it, what the recovery tool notes of an item say, why a scan could not capture an entry, a format refusal's default message, why a load of the index passes over an object or reports a gap, why a read of the journal counts a record as live, why a blob's reader refuses a record, why a padded record's padding is refused, why a repository's descriptor is refused and why a forensic rebuild reports damage; `ArchitectureTests/RestoreWordsTests`, `ArchitectureTests/ApplicationWordsTests`, `ArchitectureTests/RepositoryWordsTests`, `ArchitectureTests/DomainWordsTests`, `ArchitectureTests/RecoveryWordsTests`, `ArchitectureTests/FilesystemLocalWordsTests`, `ArchitectureTests/RepositoryPartsWordsTests`, `ArchitectureTests/RetentionWordsTests` and `ArchitectureTests/ProtocolWordsTests` hold the restore, application, repository, domain and recovery projects, the local file system, the repository's format, index, packing and catalogue projects, the retention project and the peer protocol to owing none, `ArchitectureTests/SmallProjectsWordsTests` holds the smaller projects to owing none, `ArchitectureTests/WebWordsTests` holds the web console to owing none, and `ArchitectureTests/CliWordsTests` holds the command line to owing none, its help set aside by the reading `ArchitectureTests/WordsReadingTests` holds and an engineering verb's dump of a record set aside by count, its shape held by `Cli.Tests/RecordDumpLinesTests`, and `Cli.Tests/PseudoLocalisedRunTests` runs the command line's verbs in the pseudo-localisation build `eng/generate-resources.py` writes, cutting no message short and owing the words the code still writes itself, `Hosts.Tests/ServicePseudoLocalisedRunTests` runs them against a service, owing the words its answers still carry, and `Hosts.Tests/AgentPseudoLocalisedRunTests` runs the agent's own verbs and a notice the service raises, and `Hosts.Tests/MailPseudoLocalisedRunTests` the mail it sends and the notice of a send refused or unable to connect; the web console's page says its words from a resx of its own in the language the browser asks for, its shell read by `Web.DomTests/ShellPseudoLocalisedDomTests` ([ADR-0237](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md)) · the pseudo-localised run reaches the web console, and nothing is owed ([Amendment 111](adr/0031-exception-messages-are-resources.md#amendment-111-2026-12--the-pseudo-localised-run-reaches-the-web-console-and-nothing-is-owed)): every part of the page read through `TestSupport/PseudoLocalisedReading` in a browser asking for the pseudo culture, the last by `Web.DomTests/SetRemovalPseudoLocalisedDomTests`, and the host's own words in the page's language, held by `Web.Tests/ConsoleLanguageTests` |
| [0032](adr/0032-mstest-as-the-test-framework.md) | MSTest is the test framework | **Built** | `TestSupport/PlatformFacts.cs`, `TestSupport/PropertyCheck.cs`, `TestSupport/SequenceAssert.cs` · 966 tests, count verified identical across the move · `Hosts.Tests/Parallelism.cs`, `Repository.Tests/Parallelism.cs` and their like in every test project but PerformanceTests (classes run concurrently since the 2026-09 amendments, the browser suite's since 2026-12) · `Web.DomTests/CdpReading.cs` (the browser suite's protocol readings taken again when a redraw removes a node they name) · `Hosts.Tests/TestHookScopeTests` (the product's two test hooks belong to the flow that sets them) |
| [0033](adr/0033-hosting-under-an-os-service-manager.md) | Hosting under an OS service manager | **Built** | `Agent/ServiceProcessHost.cs`, `Agent/WindowsServiceHost.cs`, `Agent/ServiceUnit.cs`, `Hosts.Tests/AgentWindowsServiceTests`, `Hosts.Tests/AgentSystemdServiceTests`, `Hosts.Tests/AgentLaunchdServiceTests` · [notes](#0033--the-os-can-own-the-process) |
| [0034](adr/0034-hub-and-spoke-destinations.md) | Hub-and-spoke destinations | **Built** | `FallbackPlan.Replication`, `Agent/FanOut`, `Application/DestinationSyncStore` · `Repository.Tests/EndToEnd/AgentPassTests`, `InterruptionTests/StoreCopyOrderTests` · [notes](#0034--the-hub-fans-out-ages-and-trims) |
| [0035](adr/0035-destination-fitness.md) | Destination fitness — and, since Amendments 1 to 3, a sweep that reads a whole replica each circuit, a peer's on a stated cadence, repairs what it finds at a local path, and at a peer whose build takes a repair ([0100](adr/0100-a-peer-replaces-what-its-own-check-finds-damaged.md)), and is reported on each destination's status row; an S3-compatible store's on a stated cadence too, repaired as a local path's is ([0091](adr/0091-an-s3-compatible-destination.md) Amendment 1); each blob bound to its key, and a length that differs the staging archive's to prove ([0095](adr/0095-the-staging-archive-heals.md)); a destination may state its own rotating sample a pass (Amendment 4); a run that ships straight names a local destination that lost the set's archive (Amendment 5) | **Built** | `Agent/DestinationProbe.cs`, `Agent/PeerAddress.cs`, `Agent/ReplicaSweepJob.cs`, `Repository/ReplicaSweep.cs`, `Repository/ReplicaRepair.cs`, `Agent/ReplicaRepairer.cs`, `Replication/VerificationSampler.cs`, `Application/DestinationCapacity.cs` · `Retention.Tests/DestinationConvergenceTests`, `Replication.Tests/VerificationSamplerTests`, `Hosts.Tests/PeerQuotaTests`, `Hosts.Tests/DeepSweepTests`, `Hosts.Tests/PeerDeepSweepTests`, `Hosts.Tests/DeepSweepCadenceTests`, `Hosts.Tests/S3DestinationTests`, `Cli.Tests/StatusSweepTokenTests`, `Repository.Tests/ReplicaRepairTests`, `Hosts.Tests/RotationSampleTests`, `Agent/DestinationShipSink` · [notes](#0035--a-destination-has-to-earn-being-relied-on) |
| [0036](adr/0036-local-web-console.md) | The local web console | **Built** | `FallbackPlan.Web`, `Web/WebConsoleHost.cs`, `Web/ConsoleAuth.cs` · `Web.Tests/ConsoleAuthTests`, `Web.Tests/CommandRelayTests`, `Web.Tests/EventStreamTests`, `ArchitectureTests/DependencyRuleTests` · every control and dialog the console shows is named ([Amendment 1](adr/0036-local-web-console.md#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named), `Web.DomTests/AccessibleNameDomTests`) · its text meets WCAG's contrast in both themes ([Amendment 2](adr/0036-local-web-console.md#amendment-2-2026-12--the-consoles-text-stands-out-from-what-is-behind-it), `Web.DomTests/TextContrastDomTests`) · its fields and focus can be told from what is around them ([Amendment 3](adr/0036-local-web-console.md#amendment-3-2026-12--a-field-and-whatever-has-focus-can-be-told-from-what-is-around-it), `Web.DomTests/NonTextContrastDomTests`) · a keyboard can do whatever a click does ([Amendment 4](adr/0036-local-web-console.md#amendment-4-2026-12--whatever-a-click-does-in-the-console-a-keyboard-can-do), `Web.DomTests/KeyboardReachDomTests`) · a pointer can hit whatever it acts on ([Amendment 5](adr/0036-local-web-console.md#amendment-5-2026-12--whatever-a-pointer-acts-on-in-the-console-is-large-enough-to-hit), `Web.DomTests/TargetSizeDomTests`) · what the keyboard moves to is never hidden ([Amendment 6](adr/0036-local-web-console.md#amendment-6-2026-12--what-the-keyboard-moves-to-is-never-hidden-behind-what-stays-over-the-page), `Web.DomTests/FocusObscuredDomTests`) · it fits a window 320 pixels wide ([Amendment 7](adr/0036-local-web-console.md#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide), `Web.DomTests/ReflowDomTests`) · focus an action takes away is given back ([Amendment 8](adr/0036-local-web-console.md#amendment-8-2026-12--focus-an-action-takes-away-is-given-back), `Web.DomTests/FocusAfterActionDomTests`) · nothing is lost when text is given more room ([Amendment 9](adr/0036-local-web-console.md#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room), `Web.DomTests/TextSpacingDomTests`) · focus inside a dialog stays inside it ([Amendment 10](adr/0036-local-web-console.md#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change), `Web.DomTests/FocusInDialogDomTests`) · Tab moves in the order the console reads ([Amendment 11](adr/0036-local-web-console.md#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads), `Web.DomTests/TabOrderDomTests`) · a screen that gives way gives focus back to its opener ([Amendment 12](adr/0036-local-web-console.md#amendment-12-2026-12--a-screen-that-gives-way-gives-focus-back-to-the-control-that-opened-it), `Web.DomTests/FocusInDialogDomTests`) · nothing lost in any dialog or wizard step with the text spaced out ([Amendment 13](adr/0036-local-web-console.md#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room), `Web.DomTests/TextSpacingDomTests`) · a long name or path shown whole ([Amendment 14](adr/0036-local-web-console.md#amendment-14-2026-12--a-long-name-or-path-is-shown-whole), `Web.DomTests/LongNamesDomTests`) · a box that scrolls shows three of its lines ([Amendment 15](adr/0036-local-web-console.md#amendment-15-2026-12--a-box-that-scrolls-shows-enough-of-itself-to-read), `Web.DomTests/TextSpacingDomTests`) · what it says in answer to an action is heard ([Amendment 16](adr/0036-local-web-console.md#amendment-16-2026-12--what-the-console-says-in-answer-to-an-action-is-heard), `Web.DomTests/StatusMessagesDomTests`) · and as a person types or ticks, once as it changes ([Amendment 17](adr/0036-local-web-console.md#amendment-17-2026-12--what-the-console-says-as-a-person-types-or-ticks-is-heard-once-as-it-changes), `Web.DomTests/StatusMessagesDomTests`) · and at sign-in, the screen keeping what is typed ([Amendment 18](adr/0036-local-web-console.md#amendment-18-2026-12--a-refusal-at-sign-in-is-heard-and-the-screen-keeps-what-a-person-types), `Web.DomTests/StatusMessagesDomTests`) · a group of choices is named, and a label labels a control ([Amendment 19](adr/0036-local-web-console.md#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over), `Web.DomTests/StructureDomTests`) · where a person is, said as well as shown ([Amendment 20](adr/0036-local-web-console.md#amendment-20-2026-12--where-a-person-is-in-the-console-is-said-as-well-as-shown), `Web.DomTests/CurrentPlaceDomTests`) · a field refused says so, and says why ([Amendment 21](adr/0036-local-web-console.md#amendment-21-2026-12--a-field-the-console-refuses-says-so-and-says-why), `Web.DomTests/RefusedFieldsDomTests`) · a table says what each column and row holds ([Amendment 22](adr/0036-local-web-console.md#amendment-22-2026-12--a-table-says-what-each-column-and-row-holds), `Web.DomTests/TablesDomTests`) · a symbol that only decorates is hidden, and one that carries meaning says it in words ([Amendment 23](adr/0036-local-web-console.md#amendment-23-2026-12--a-symbol-that-only-decorates-is-hidden-and-one-that-carries-meaning-says-it-in-words), `Web.DomTests/GlyphsDomTests`) · a field that asks for an account name, a password or a passphrase says which ([Amendment 24](adr/0036-local-web-console.md#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which), `Web.DomTests/InputPurposeDomTests`) · a control's name holds the words it shows ([Amendment 25](adr/0036-local-web-console.md#amendment-25-2026-12--a-controls-name-holds-the-words-it-shows), `Web.DomTests/LabelInNameDomTests`) · the page's title says which screen is on show ([Amendment 26](adr/0036-local-web-console.md#amendment-26-2026-12--the-pages-title-says-which-screen-is-on-show), `Web.DomTests/PageTitleDomTests`) · a control with focus is moved clear of a toast that arrives over it ([Amendment 27](adr/0036-local-web-console.md#amendment-27-2026-12--a-control-with-focus-is-moved-clear-of-a-toast-that-arrives-over-it), `Web.DomTests/FocusObscuredDomTests`) · focusing or changing a control changes nothing else ([Amendment 28](adr/0036-local-web-console.md#amendment-28-2026-12--focusing-or-changing-a-control-changes-nothing-else), `Web.DomTests/ContextChangeDomTests`) · what cannot be had back is asked first ([Amendment 29](adr/0036-local-web-console.md#amendment-29-2026-12--what-cannot-be-had-back-is-asked-first), `Web.DomTests/ErrorPreventionDomTests`) · a restore source stays open while a person is still choosing ([Amendment 30](adr/0036-local-web-console.md#amendment-30-2026-12--a-restore-source-stays-open-while-a-person-is-still-choosing), `Web.DomTests/TimeLimitDomTests`) · a toast stays until the person lets it go ([Amendment 31](adr/0036-local-web-console.md#amendment-31-2026-12--a-toast-stays-until-the-person-lets-it-go), `Web.DomTests/ToastDomTests`) · a link among words is marked by more than its colour ([Amendment 32](adr/0036-local-web-console.md#amendment-32-2026-12--a-link-among-words-is-marked-by-more-than-its-colour), `Web.DomTests/LinksInTextDomTests`) · what a person entered is there again when they go back ([Amendment 33](adr/0036-local-web-console.md#amendment-33-2026-12--what-a-person-entered-is-there-again-when-they-go-back), `Web.DomTests/RedundantEntryDomTests`) · the folder picker keeps the keyboard's place and says when it is open ([Amendment 34](adr/0036-local-web-console.md#amendment-34-2026-12--the-folder-picker-keeps-the-keyboards-place-and-says-when-it-is-open), `Web.DomTests/FolderPickerDomTests`) · a console left open keeps its session while its person may come back ([Amendment 35](adr/0036-local-web-console.md#amendment-35-2026-12--a-console-left-open-keeps-its-session-while-its-person-may-come-back), `Web.DomTests/SessionTimeLimitDomTests`) · what a pointer or focus shows covers nothing and stays until both leave ([Amendment 36](adr/0036-local-web-console.md#amendment-36-2026-12--what-a-pointer-or-focus-shows-covers-nothing-and-stays-until-both-leave), `Web.DomTests/ContentOnHoverDomTests`) · nothing moves of itself for more than five seconds ([Amendment 37](adr/0036-local-web-console.md#amendment-37-2026-12--nothing-in-the-console-moves-of-itself-for-more-than-five-seconds), `Web.DomTests/MotionDomTests`) · every dialog can be left from the keyboard ([Amendment 38](adr/0036-local-web-console.md#amendment-38-2026-12--every-dialog-can-be-left-from-the-keyboard), `Web.DomTests/NoKeyboardTrapDomTests`) · what the console does not do is held ([Amendment 39](adr/0036-local-web-console.md#amendment-39-2026-12--what-the-console-was-found-not-to-do-is-held), `Web.DomTests/ByConstructionDomTests`) · a link past the bar and one first-level heading ([Amendment 40](adr/0036-local-web-console.md#amendment-40-2026-12--a-link-past-the-bar-and-one-first-level-heading), `Web.DomTests/BypassBlocksDomTests`) · nothing lost with only the text enlarged ([Amendment 41](adr/0036-local-web-console.md#amendment-41-2026-12--nothing-is-lost-with-only-the-text-enlarged), `Web.DomTests/TextResizeDomTests`) · a person can hold the figures still ([Amendment 42](adr/0036-local-web-console.md#amendment-42-2026-12--a-person-can-hold-the-consoles-figures-still), `Web.DomTests/HoldUpdatesDomTests`) · headings outline every dialog and filled view ([Amendment 43](adr/0036-local-web-console.md#amendment-43-2026-12--the-headings-outline-every-dialog-and-every-view-filled), `Web.DomTests/HeadingOutlineDomTests`) · the audit walks what the owner sees ([Amendment 44](adr/0036-local-web-console.md#amendment-44-2026-12--the-audit-walks-what-the-installations-owner-sees), `Web.DomTests/InstallationOwner`) · words read in the order they are drawn ([Amendment 45](adr/0036-local-web-console.md#amendment-45-2026-12--the-consoles-words-are-read-in-the-order-they-are-drawn), `Web.DomTests/ReadingOrderDomTests`) · the restore wizard walked to its result ([Amendment 46](adr/0036-local-web-console.md#amendment-46-2026-12--the-restore-wizard-is-walked-to-its-result), `Web.DomTests/RestoreWizardWalk`) · and read to its result ([Amendment 47](adr/0036-local-web-console.md#amendment-47-2026-12--the-restore-wizard-is-read-to-its-result), `Web.DomTests/FocusRing`) · each action named one way wherever it is offered ([Amendment 48](adr/0036-local-web-console.md#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it), `Web.DomTests/ConsistentIdentification`) · each action asked about first named by one word ([Amendment 49](adr/0036-local-web-console.md#amendment-49-2026-12--an-action-asked-about-first-is-named-by-one-word-from-what-opens-the-asking-to-what-does-it), `Web.DomTests/AskedActions`) · no word leans on a sense alone ([Amendment 50](adr/0036-local-web-console.md#amendment-50-2026-12--what-the-console-says-leans-on-no-sense-alone), `Web.DomTests/SensoryWords`) · every view reached two ways ([Amendment 51](adr/0036-local-web-console.md#amendment-51-2026-12--every-view-is-reached-two-ways), `Web.DomTests/MultipleWaysDomTests`) · a refused field says what to enter instead ([Amendment 52](adr/0036-local-web-console.md#amendment-52-2026-12--a-refused-field-says-what-to-enter-instead), `Web.DomTests/ErrorSuggestionDomTests`) · a field says what it takes in words on show ([Amendment 53](adr/0036-local-web-console.md#amendment-53-2026-12--a-field-says-what-it-takes-in-words-on-show), `Web.DomTests/FieldInstructionsDomTests`) · a state told by colour is also told in words ([Amendment 54](adr/0036-local-web-console.md#amendment-54-2026-12--a-state-told-by-colour-is-also-told-in-words), `Web.DomTests/ColourStateDomTests`) · a link says where it goes ([Amendment 55](adr/0036-local-web-console.md#amendment-55-2026-12--a-link-says-where-it-goes), `Web.DomTests/LinkPurposeDomTests`) · a heading says what it heads and a label tells its field apart ([Amendment 56](adr/0036-local-web-console.md#amendment-56-2026-12--a-heading-says-what-it-heads-and-a-label-tells-its-field-apart), `Web.DomTests/HeadingsAndLabelsDomTests`) · a part said in another language says so ([Amendment 57](adr/0036-local-web-console.md#amendment-57-2026-12--a-part-said-in-another-language-says-so), `Web.DomTests/ShellPseudoLocalisedDomTests`) · [notes](#0036--the-first-front-end-beyond-the-cli) |
| [0037](adr/0037-configuration-over-the-command-contract.md) | Configuration over the command contract | **Built** | `Agent/ServiceCommandHandler.Configuration.cs`, `Agent/ServiceCommandHandler.Pairing.cs`, `Protocol/PairingInvite.cs` · `Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/ServiceSettingsCommandTests`, `Hosts.Tests/InvitePairingCommandTests`, `Protocol.Tests/InvitePairingTests`, `Api.Tests/ConfigurationContractTests`, `Hosts.Tests/LocalPlacementTests`, `Web.DomTests/NewSetWizardDomTests` · [notes](#0037--the-configuration-lifecycle-joins-the-contract) |
| [0038](adr/0038-set-change-rescan-and-notice.md) | Set changes rescanned, and since Amendment 2 backed up at once under the new settings, after any run still capturing under the earlier ones; since Amendment 3 that follow-up is owed by the run it follows | **Built** | `Repository/SourceComparer.cs`, `Repository/ChangeDetection.cs`, `Agent/SetChangeScan.cs`, `Agent/SetSettingsGenerations`, `Agent/Scheduler` · `Repository.Tests/SourceComparerTests`, `Hosts.Tests/SetChangeTests` · [notes](#0038--a-set-edit-answers-with-its-meaning) |
| [0039](adr/0039-console-operator-loop.md) | The console's operator loop | **Built** | `Agent/PeerUnpairing.cs`, `Agent/ServiceCommandHandler.cs`, `Agent/ServiceCommandHandler.Pairing.cs`, `FallbackPlan.Web` · `Hosts.Tests/NoticeCommandTests`, `Hosts.Tests/UnpairCommandTests`, `Hosts.Tests/DirectoryChangeTests` · [notes](#0039--the-loops-close-where-the-operator-lives) |
| [0040](adr/0040-multi-root-backup-sets.md) | Multi-root backup sets | **Built** | `Filesystem/MultiRootScan.cs`, `Filesystem/ScanRoot.cs`, `Application/ClientConfiguration.cs`, `Agent/ServiceCommandHandler.cs`, `FallbackPlan.Web` · `Repository.Tests/MultiRootPublicationTests`, `Hosts.Tests/MultiRootSetTests` · [notes](#0040--several-folders-one-snapshot) |
| [0041](adr/0041-guided-restore-and-peer-retrieval.md) | The guided restore and peer retrieval — its targeted blob load is no longer what a restore uses ([0068](adr/0068-the-catalogue-directed-restore-read.md)), and its passphrase gate is the service's, checked in the console against what the service publishes (Amendment 1, [0089](adr/0089-a-backups-file-names-need-the-passphrase.md)) | **Built** | `Restore/RestoreExecutor.cs`, `Agent/RestoreSourceRegistry.cs`, `Agent/RetrievalResponder.cs`, `Protocol/PeerRetrievalMessages.cs`, `Web/ConsoleRestoreGate.cs` · `Repository.Tests/RestoreBreadthTests`, `Hosts.Tests/RestoreSourceTests`, `Hosts.Tests/PeerRetrievalTests`, `Web.Tests/RestoreGateTests` · [notes](#0041--restore-walks-in-through-the-front-door) |
| [0042](adr/0042-write-only-repositories.md) | Write-only repositories (format v2) — since 2026-09 the only format | Built | `Repository.Crypto/WriteOnlyDerivation` · `Repository.Crypto/RepositoryWriteCredential` · `Repository.Packing/SealedContentKey` · `Repository/RepositoryLifecycle` · `Agent/WriteOnlyServiceState` · [notes](#0042--the-hub-that-cannot-read-what-it-keeps) |
| [0043](adr/0043-structured-logging-and-diagnostics.md) | Structured logging and client diagnostics; amended by [0081](adr/0081-diagnostic-bundle.md), the redacted rendering is fail-closed, and by [0082](adr/0082-the-recovery-tools-diagnostic-bundle.md), its rule lives in Domain and the recovery tool's bundle renders through it | Built | `Diagnostics/LogRing`, `Diagnostics/RollingFileSink`, `Diagnostics/LoggingComposition`, `Diagnostics/LogRecordRenderer`, `Domain/Diagnostics/LogLevels`, `Domain/Diagnostics/LogLabel`, `Agent/Log.cs` (and one per project), `SnapshotHelper/HelperLog` (the snapshot helper's own sink, [ADR-0072 Amendment 5](adr/0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)), `Application/ClientConfiguration` (schema 4) · `Diagnostics.Tests`, `Application.Tests/LoggingConfigurationTests`, `ArchitectureTests/LoggingShapeTests`, `Repository.Tests/LogPrivacyTests`, `Repository.Tests/EnginePlaneLoggingTests`, `Replication.Tests/CopierLoggingTests`, `ArchitectureTests/TelemetrySilenceTests`, `Hosts.Tests/CommandTraceLoggingTests`, `Web.Tests/SetupCeremonyLoggingTests` · [notes](#0043--the-engine-logs-a-client-reads-it-and-every-declared-message-is-emitted) |
| [0044](adr/0044-first-run-setup.md) | First-run setup and the installation passphrase | Built | `Domain/Configuration/PassphraseStrength` · `Agent/WriteOnlyServiceState` · `Agent/ServiceCommandHandler.Setup.cs` · `Web/ConsoleRestoreGate` · [notes](#0044--the-ceremony-that-two-requirements-have-been-waiting-for). The ceremony ends at the passphrase and the first account: the recovery-kit step, its confirmation and the public-parameters record that let a kit be rebuilt are withdrawn with the kit (ADR-0060), and the installation's public derivation parameters ride the describe verb (contract 1.30) from `Agent/ServiceCommandHandler` instead |
| [0045](adr/0045-client-authentication.md) | Client authentication: username, password, session; the console reads a contract version as two numbers ([2026-12 amendment](adr/0045-client-authentication.md#amendment-2026-12-the-console-reads-a-contract-version-as-two-numbers)); a refusal for want of a session says so on the wire ([2026-12 amendment](adr/0045-client-authentication.md#amendment-2026-12-a-refusal-for-want-of-a-session-says-so-on-the-wire)) | Built | `Repository.Crypto/PasswordHash` · `Agent/UserStore` · `Agent/SessionRegistry` · `Agent/AuthenticatingService` · `Cli/SessionCache` · `Repository.Tests/PasswordHashTests`, `Hosts.Tests/UserStoreTests`, `Hosts.Tests/AuthenticationGateTests`, `Hosts.Tests/SignInRefusalTests`, `Web.DomTests/SignInDomTests`, `Hosts.Tests/UnattendedWorkTests`, `Cli.Tests/SessionVerbTests`, `Web.Tests/SessionRelayTests` · [notes](#0045--the-product-can-say-who-is-acting) |
| [0046](adr/0046-direct-to-destination-publication.md) | Direct-to-destination publication: the ship sink, no staging archive | **Built** | `Agent/DestinationShipSink` · `Agent/ArchiveHandle` · `Agent/ServiceRuntime` · `Agent/BackupRunner` · `Hosts.Tests/DirectShipTests`, `Hosts.Tests/DirectShipMigrationTests` — the write path, run scoping, sibling catch-up, the no-destination refusal, the destination-backed read paths, and the migration (flip, seed, retire_staging); the direct-ship is the default for new local-path sets (contract 1.23, retention drill run through `Hosts.Tests/DirectShipRetentionTests`); Amendment 1's converge spare keeps a narrow sibling from trimming the last copy of history a wide destination is still owed (`Retention.Tests/DestinationConvergenceTests`, `Hosts.Tests/DirectShipConvergeSpareTests`); the peer write adapter it once named as the remaining tail has landed as [0058](adr/0058-peer-write-adapter.md), and since [0233](adr/0233-every-set-ships-straight-to-its-destinations.md) no set stages: every set ships straight whatever it names, a staging set an older build left is converted as the service starts and its archive drained once a destination holds its history (`Agent/StagingConversion`, `Agent/StagingRetirement`), and the staging path no set reaches is removed. The hardened round (`Hosts.Tests/DirectShipFaultSweepTests`) runs the 04 §5.1 kill matrix through a two-destination sink and pins behind-exclusion, per-destination seeding drops, the capacity floor, and seed-recorded-as-behind. `Web/ConsoleRestoreGate` resolves repositories through one root list for each of its ceremonies, so write-only adoption sees a direct-ship set's metadata store as the restore gate already did (a recovery-kit rebuild did too, until the kit was withdrawn) (`Web.Tests/FirstRunSetupTests`, `Web.Tests/WriteOnlyCeremonyTests`), and a direct-ship restore source is named rather than called staging · `Repository/ArchiveSession` · `Repository.Tests/UploadFailureTests` |
| [0047](adr/0047-backup-pool-and-priorities.md) | The backup pool: concurrency, priorities, a pass that never waits for transfers — preemption (Amendments 1–2): a higher-priority arrival suspends the lowest-ranked running backup at a file boundary and resumes it when a slot frees, escalating past an unresponsive victim, with generation-stamped expiry and pause/resume on the progress stream — and one run per set enforced atomically at the enqueue for every trigger door (Amendment 3) — and a parked run taken back for a freed slot woken in the same step, so an incomer or the background hold arriving in that instant still finds it to ask (Amendment 4) | Built | `Agent/JobScheduler` · `Agent/Scheduler` · `Agent/PauseGate` · `Domain/Jobs/IPauseGate` · `Application/ClientConfiguration` (schema 5) · `Application/DestinationSyncStore` (schema 2) · `Hosts.Tests/JobSchedulerPoolTests`, `Hosts.Tests/SchedulerStarvationTests`, `Hosts.Tests/PreemptionTests`, `Hosts.Tests/JobSchedulerPreemptionTests`, `Hosts.Tests/StatusBaselineTests` (contract 1.19's full-backup facts on the status matrix), `Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/BackupConcurrencyTests`, `Application.Tests/DestinationSyncStoreTests`  The ledger also carries how much of what each destination is owed it holds (`Application/DestinationSyncStore`, contract 1.24): counted by the sync pass, which lists both sides anyway, rather than by the status read, and reported as uncounted rather than zero where no pass has reached a destination (`Hosts.Tests/DestinationCompletenessTests`); for a peer, which the pass cannot list, counted only under the peer's signed replication receipt ([ADR-0064](adr/0064-replication-receipts.md), `Hosts.Tests/PeerReplicationTests`) |
| [0048](adr/0048-determinate-backup-progress.md) | Determinate backup progress: a backup counts its work before archiving, the plan rides every report (contract 1.20), the hub replays each live job's latest snapshot to a new subscriber, a hung-up watcher is reaped at once, and the console divides by the plan with a time estimate on the jobs page and overview. Amendment 1: the meter divides what is backed up rather than files handled ([0088](adr/0088-a-backups-percentage-is-what-it-has-backed-up.md)) | Built | `Repository/PublicationOrchestrator` (the counting pass and coalesced incremental reporting) · `Domain/Jobs/JobProgress` · `Agent/ProgressHub` · `Api/Transport/ServiceConnectionPump` · `Repository.Tests/SnapshotPublicationTests`, `Hosts.Tests/ProgressHubTests`, `Api.Tests/AbandonedCommandTests`, `Web.Tests/ConsoleProgressScriptTests`, `Web.Tests/EventStreamTests` |
| [0049](adr/0049-service-lifecycle-hygiene.md) | Service lifecycle hygiene: the journal reconciled at start with a notice, cancel settling a run the queue no longer knows, deletion deferring only to queue-active runs, the Owner-only in-process `restart_service` (contract 1.21) on the console and CLI, and the startup configuration record with provenance; a stop that waits for everything started beside the queue (Amendment 2) | Built | `Application/JobStateStore` · `Agent/ServiceRuntime` · `Agent/AgentHost` (the recycle loop, events 3760–3763, and the lost-pass notice with events 3786–3787, FR-SVC-019) · `Agent/AuthenticatingService` · `Hosts.Tests/JournalReconciliationTests`, `Hosts.Tests/RestartServiceTests`, `Hosts.Tests/AgentServiceLifetimeTests`, `Hosts.Tests/AgentHostTests`, `Web.Tests/ConsoleAdminScriptTests`, `Hosts.Tests/BackgroundWorkAtStopTests` |
| [0050](adr/0050-completed-run-record-and-drill-down.md) | The completed-run record and drill-down: terminal numbers persisted on every journal row, the run diff (`job_changes`) and failure listing (`job_failures`) read from the repository on demand (contract 1.22), the bounded `list_jobs`, every behind demotion carrying its cause with the compared operand on the wire, (Amendment 2) a pair of a set with no snapshot yet reading as awaiting its first backup rather than in sync (contract 1.57), the live feed naming the file being processed, and the error-manifest decoder brought to specification 06 §8.1 | Built | `Application/JobStateStore` · `Agent/BackupRunner` · `Agent/ServiceCommandHandler` · `Application/StatusModel` · `Cli/CliApplication` · `Repository/SnapshotPublication` · `Repository.Format/Manifests/PolicyManifest.cs` · `Hosts.Tests/JobDrilldownTests`, `Hosts.Tests/RecoveryDrillTests`, `Application.Tests/JobRunRecordTests`, `Application.Tests/DestinationStatusTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.Tests/ConsoleJobsScriptTests`, `Web.Tests/ConsoleProgressScriptTests`, `Cli.Tests/JobsVerbTests` |
| [0051](adr/0051-local-destination-placement.md) | A local destination lives on its own drive: drive separation as the condition of choosing (volume and physical drive, a drive no probe can name refused since ADR-0233 §5), and the protection boundary moved from machine to volume — a second drive earns `protected` with its residue named | Built | `Application/LocalDestinationPlacement` · `Filesystem.Local/PhysicalDisk` · `Filesystem.Local/WindowsInterop` · `Agent/ServiceCommandHandler` · `Application/StatusModel` · `Application.Tests/LocalDestinationPlacementTests`, `Hosts.Tests/LocalPlacementTests`, `Hosts.Tests/LocalPlacementRealVolumeTests`, `Filesystem.Tests/WindowsFileIdentityTests`. Amendment 1 (2026-10) gave the Windows volume probe its native struct layout: it had called every path volume 0, refusing every local destination there. Since ADR-0037 Amendment 2 a draft that names its set is told the same refusal before it is saved. Amendment 2 (2026-10) lets a Debug build allow the binding instead, saying what a Release build refuses, at the save, the draft, a path edit and an adoption: `Agent/BuildConfiguration` answers per build, and `Hosts.Tests/DestinationAdoptionTests` and `Web.DomTests/ConfigEditingDomTests` join the suites above. ADR-0233 Amendments 10 and 11 (2026-12) name the disks behind a volume on every platform and refuse a destination whose drive cannot be established, and `Filesystem.Tests/PhysicalDiskTests` joins them |
| [0052](adr/0052-relocatable-records-format-v3.md) | Format v3: a sealed record stops encoding where it lives — and, with [ADR-0065](adr/0065-merkle-commitment-and-chunk-possession.md), the index commits to a blob in a form a party with neither the blob nor a key can check | **Partly built** | `Domain/FormatVersions` · `Repository.Crypto/RecordKeyDeriver` · `Repository.Packing/SealedRecordKey`, `Repository.Packing/RecordFraming`, `Repository.Packing/SealedContentKeyOpener` · `Repository.Packing/BlobWriter`, `Repository.Packing/BlobReader` · `Repository.Tests/Packing/RelocatableBlobTests`, `Repository.ConformanceTests/FixtureRepositoryV3Tests` · a record's carried nonce drawn from the CSPRNG 64 at a time, each given to one record ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) Amendment 6): `Repository.Packing/RecordNonceBlock`, `Repository.Tests/Packing/NoncesDrawnInBlocksTests` · formats 4 and 5 keep these records and blobs, stamped 3 ([ADR-0096](adr/0096-format-4-an-index-generation-per-delta.md), [ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md)) · [notes](#0052--the-record-blob-and-index-planes-are-built-and-the-compactor-they-were-for) |
| [0053](adr/0053-peer-claim-and-configuration-recovery.md) | Peer replica claim, and the set's shape surviving with it | **Built** | `Protocol/PeerReplicationMessages`, `Agent/ClaimResponder`, `Cli/CliApplication`, `Application/ReplicaOwnerStore`, `Repository.Crypto/WriteOnlyDerivation` — the two-phase ceremony and the key; `Agent/ReplicaReattribution` and `Agent/AgentHost` — §3's operator re-attribution on the contract, at the shell and on the console; `Agent/ReplicationResponder` and `Agent/RemoteServiceListener` — Amendment 4's claim held for the destination operator's acknowledgement, FR-DR-005; §4 closed as will-not-do, its intent met by ADR-0061; Amendment 5's write-only installation armed at setup, so a destination paired after the passphrase left the service is claimed back (`Hosts.Tests/PeerClaimTests`), Q23 closed; [notes](#0053--the-claim-is-built-the-shape-is-not) |
| [0054](adr/0054-scheduled-restore-drills.md) | Recovery drilled on a cadence: a sampled file restored out of each local destination's own replica, recorded per pair with its age and its reason, three states kept apart on the wire (contract 1.25) and in the console, a failure raising a notice rather than blaming the copy, (Amendment 1) a drill interrupted by the service stopping recording nothing at all, (Amendment 4) any other ending recorded as a drill that did not complete and retried on a back-off, (Amendment 5) a set with no snapshot yet never copied, swept or drilled, and a failed drill checked again on the back-off once its replica has synced with no damage standing, and (Amendment 3) a peer drilled on a cadence its source's operator states, never by default, under a byte cap, and (Amendment 6) a drill a person runs now, from the console, the CLI or the service's own command line, recorded and announced as the schedule's, one drill of a pair at a time | Built | `Agent/RecoveryDrillJob` · `Agent/DrillFlights` · `Agent/Scheduler` · `Agent/ServiceRuntime` · `Agent/ServiceCommandHandler` · `Application/DestinationSyncStore` · `Application/DestinationConfiguration` · `Api/Results.cs` · `Hosts.Tests/RecoveryDrillTests`, `Hosts.Tests/DrillNowTests`, `Application.Tests/DestinationSyncStoreTests`, `Hosts.Tests/PeerRecoveryDrillTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.Tests/ConsoleDestinationCardTests`; a drill says what its restores read ([Amendment 7](adr/0054-scheduled-restore-drills.md#amendment-7--a-drill-says-what-its-restores-read-2026-12)) · the pair's row keeps it, contract 1.108 ([Amendment 8](adr/0054-scheduled-restore-drills.md#amendment-8--the-pairs-row-keeps-what-its-last-drill-read-2026-12); `Application/DestinationSyncStore`) · the command line's status says it ([Amendment 9](adr/0054-scheduled-restore-drills.md#amendment-9--the-command-lines-status-says-what-the-last-drill-read-2026-12); `Cli/CliApplication`, `Cli.Tests/StatusDrillTokenTests`) · and says a pass with a stated limit as one ([Amendment 10](adr/0054-scheduled-restore-drills.md#amendment-10--the-command-lines-status-says-a-pass-with-a-limit-as-one-2026-12); `Api/DrillLimits`, `Cli.Tests/StatusDrillLimitTests`) · and why a drill failed ([Amendment 11](adr/0054-scheduled-restore-drills.md#amendment-11--the-command-lines-status-says-why-the-last-drill-failed-2026-12); `Cli.Tests/StatusDrillFailureTests`) · the diagnostic bundle carries the read ([Amendment 12](adr/0054-scheduled-restore-drills.md#amendment-12--the-diagnostic-bundle-carries-what-the-last-drill-read-2026-12); `Agent/DiagnosticBundle`) · [notes](#0054--what-the-scheduled-drill-does-not-prove) |
| [0055](adr/0055-reclaim-authority.md) | Reclaim authority: tombstones signed under their own derivation domain, withheld from a write-only service's write credential, announced by a required repository feature, granted for one collection run at a time, and carried to a keyless peer as a published public key its retention instructions are signed against | Built | `Repository.Crypto/RepositoryWriteCredential` · `Repository.Crypto/WriteOnlyDerivation` · `Repository.Crypto/ReclaimAuthority` · `Repository.Crypto/RepositoryWriteCredential` · `Repository.Format/Descriptor/RepositoryDescriptorCodec.cs` · `Retention/StagingSweep` · `Agent/ServiceCommandHandler.WriteOnly.cs` · `Agent/AgentHost` · `Web/ConsoleRestoreGate` · `Cli/OperationGateway` · `Protocol/PeerReplicationMessages.cs` · `Application/ReplicaOwnerStore` · `Repository.Tests/ReclaimAuthorityTests`, `Retention.Tests/ReclaimAuthoritySweepTests`, `Retention.Tests/PeerRetentionTests`, `Hosts.Tests/WriteOnlySetTests`, `Hosts.Tests/ClientModeTests`, `Web.Tests/RetentionApplyCeremonyTests`, `Web.DomTests/RetentionApplyDomTests`, `Protocol.Tests/ReplicationMessageTests`, `Application.Tests/ReplicaOwnerStoreTests`; [notes](#0055--what-the-split-defends-and-what-it-does-not) |
| [0056](adr/0056-incremental-reconciliation.md) | A replication pass costs what changed: each dependency phase listed under its own prefix, a gate that skips a pair the last pass left level, a reading-through that comes due on its own cadence, and the publication sequence recorded by the run that shipped it | Built | `Replication/StoreToStoreCopier` · `Application/ReconciliationGate` · `Application/DestinationSyncStore` · `Agent/DestinationShipSink` · `Agent/FanOut` · `Retention/DestinationConvergence` · `Replication.Tests/CopierListingCostTests`, `Application.Tests/ReconciliationGateTests`, `Hosts.Tests/IncrementalSyncTests` · every prefix this build writes is a named phase, and a pass's verification asks only about what the pass carries ([Amendment 1](adr/0056-incremental-reconciliation.md#amendment-1-2026-10--every-prefix-this-build-writes-is-named-and-a-pass-is-asked-only-about-what-it-carries), `Replication/VerificationSampler`, `Replication.Tests/CopierScopeTests`); a pass measured at scale M's object count, nothing changed: it moves the delta, a copy with work lists the archive once a side and a convergence twice, and a reconciling pass lists the source once more for each half ([Amendment 2](adr/0056-incremental-reconciliation.md#amendment-2-2026-12--what-a-pass-with-work-costs-at-scale-m), `PerformanceTests/SyncPassBenchmark`); a pass reads both stores' listings in step and holds no key set, and a convergence reads the source only to confirm a key it would drop ([Amendment 3](adr/0056-incremental-reconciliation.md#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set), `Replication.Tests/CopierInStepListingTests`), a local store holding only the names of the folders its listing is in ([ADR-0012 Amendment 10](adr/0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time), `Storage.ContractTests/LocalStoreListingWalkTests`); a reconciling pass's catch-all sweep resumes past each named range and reads one key of each, so it lists each store as an incremental pass does ([Amendment 4](adr/0056-incremental-reconciliation.md#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds), `Replication.Tests/CopierCatchAllSweepTests`); a convergence lists the destination again only for the phases in which its push half met a key to drop, so one with nothing to drop lists each store once, as a copy does ([Amendment 5](adr/0056-incremental-reconciliation.md#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop), `Replication.Tests/CopierDropListingTests`); [notes](#0056--what-a-skip-claims-and-what-checks-it) |
| [0057](adr/0057-resumable-object-transfer.md) | A peer transfer cut inside an object resumes: the destination declares what it part holds with a digest of exactly those bytes, the source verifies that claim against its own copy before skipping anything, and the staged prefix is keyed, quota-counted and swept | Built | `Protocol/PeerReplicationMessages.cs` · `Protocol/PeerSessionNegotiation` · `Agent/PartialSpool` · `Agent/ReplicationResponder` · `Agent/ReplicationInitiator` · `Hosts.Tests/PeerResumeTests`, `Protocol.Tests/ReplicationMessageTests`; [notes](#0057--what-resuming-trusts) |
| [0058](adr/0058-peer-write-adapter.md) | A direct-ship set ships to a peer over one replication session held open for the run: the inventory answers what is already there, the acknowledged count must equal what was sent, reads travel a lazily dialled retrieval session, a set with no independent copy of its content is proved by reading the replica back instead — its sealed data plane by the digest tier, which a rebuilt catalogue feeds — and a peer-only set defaulted to staging, by §9, until [0233](adr/0233-every-set-ships-straight-to-its-destinations.md) made every set ship straight | Built | `Agent/PeerShipStore` · `Agent/DestinationShipSink` · `Agent/BackupRunner` · `Agent/FanOut` · `Agent/ServiceCommandHandler` · `Replication/ReplicaVerifier` · `Repository.Catalogue/Catalogue` · `Hosts.Tests/DirectShipPeerTests`, `Hosts.Tests/DirectShipTests`, `Hosts.Tests/PeerReadBackVerificationTests`, `Hosts.Tests/DirectShipVerificationTests`, `Hosts.Tests/RetentionWalkShapeTests`, `Hosts.Tests/PeerQuotaTests`, `Hosts.Tests/DestinationVerificationTests`, `Replication.Tests/ReplicaVerifierTests`; since Amendment 1 a run hears the peer's refusals as a push does, and stops at the headroom the peer stated; since Amendment 2 the read-back holds the newest backup's record to the copy kept here; [notes](#0058--what-the-adapter-does-not-carry) |
| [0059](adr/0059-session-bound-deletion-authority.md) | A retention instruction is signed over the session it is sent in, and the requirement to sign is gated on the reclaim key the spoke recorded rather than on a feature the sender chooses to offer | Built | `Protocol/SessionBinding` · `Protocol/PeerAuthenticator` · `Protocol/PeerSessionDriver` · `Protocol/PeerReplicationMessages.cs` · `Protocol/PeerSessionNegotiation` · `Agent/ReplicationResponder` · `Agent/RemoteServiceListener` · `Agent/FanOut` · `Hosts.Tests/PeerRetentionReplayTests`, `Protocol.Tests/PeerWireTests`, `Protocol.Tests/ReplicationMessageTests`; [notes](#0059--the-hole-under-the-hole) |
| [0061](adr/0061-adopt-a-destinations-archives.md) | Adopt a destination's archives: the policy manifest records the set's shape, its own retention included since Amendment 1, `discover_archives` / `adopt_archive` take an archive back under its original repository and set ids with the passphrase, the writer identity is resumed, the next backup is incremental; since Amendment 2 the recovered configuration is previewed and takes effect only as confirmed (FR-DR-009); console, CLI and peers, and an S3-compatible store into a staging set ([0091](adr/0091-an-s3-compatible-destination.md) Amendment 1), direct-ship since [0196](adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it) Amendment 2; contract 1.30, retention on the answer at 1.40, the preview and its confirmation at 1.42 | Built | `Repository.Format/Manifests/PolicyManifest` · `Agent/ServiceCommandHandler.Adoption.cs` · `Application/LocalState` · `Web/ConsoleRestoreGate` · `Web/WebConsoleHost` · `Cli/CliApplication` · `Cli/OperationGateway` · `Hosts.Tests/DestinationAdoptionTests`, `Hosts.Tests/PeerAdoptionTests`, `Hosts.Tests/S3AdoptionTests`, `Web.Tests/AdoptionCeremonyTests`, `Web.DomTests/ConfigEditingDomTests`, `Cli.Tests/AdoptVerbValidationTests`, `Repository.Tests/ManifestCodecTests` · `Agent/RecordedRetentionMapping` · [notes](#0061--the-rebuilt-machine-resumes) |
| [0062](adr/0062-the-destination-is-the-rollback-witness.md) | The destination is the rollback witness: a fan-out pass reads the destination's journal head for this writer — a local path's or an object store's by listing, with the number each checkpoint the archive lacks drew ([ADR-0008 Amendment 5](adr/0008-index-generations-and-checkpoints.md#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks)), a peer's from the inventory every push already declares (Amendment 1), with its checkpoints the archive lacks read over the retrieval session ([ADR-0008 Amendment 6](adr/0008-index-generations-and-checkpoints.md#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks)), each once at each destination ([ADR-0008 Amendment 7](adr/0008-index-generations-and-checkpoints.md#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination)) — moves the sequence past it, deletes nothing there on the sync pass or the granted collection run, and heals the set in place from the destination — the set's metadata store and catalogue (Amendment 2's staging heal withdrawn by ADR-0233 Amendment 17) — over the retrieval session for a peer, one chunk at a time | Built | `Agent/FanOut` · `Agent/ReplicationInitiator` · `Agent/ServiceRuntime` · `Agent/PeerRetrievalObjectStore` · `Repository.Index/ObservedHead` · `Agent/CatalogueRebuild` · `Hosts.Tests/DirectoryRollbackTests`, `Hosts.Tests/PeerRollbackTests`, `Repository.Tests/ObservedHeadTests` · [notes](#0062--the-destination-is-the-witness) |
| [0063](adr/0063-deletion-receipts.md) | Deletion receipts: a destination that deletes on a retention instruction answers with a statement signed under its own device key — the session, the commander, each page as accepted, the keys removed and the count never held — carried in the acknowledgement, verified by the commander against what it sent, filed by both parties and read back by a file-direct verb | Built | `Protocol/DeletionReceipt` · `Protocol/DeletionReceiptStore` · `Protocol/DeletionReceiptReport` · `Protocol/PeerReplicationMessages.cs` · `Agent/ReplicationResponder` · `Agent/RemoteServiceListener` · `Agent/ReplicationInitiator` · `Agent/FanOut` · `Agent/AgentHost` · `Cli/CliApplication` · `Protocol.Tests/DeletionReceiptStoreTests`, `Hosts.Tests/DeletionReceiptVerificationTests`, `Hosts.Tests/PeerRetentionReplayTests`, `Retention.Tests/PeerRetentionTests`, `Cli.Tests/ReceiptsVerbValidationTests`; [notes](#0063--the-peer-planes-audit-record) Since the amendment the pile is bounded by a stated rule swept from file names alone, at filing and at service start (`Protocol/ReceiptRetentionPolicy`, `Protocol/PeerReceiptFiles`, `Agent/ServiceRuntime`, `Protocol.Tests/ReceiptSweepTests`), and a listing is priced by what was asked for rather than by what has accumulated |
| [0064](adr/0064-replication-receipts.md) | Replication receipts: a destination that takes a push answers with a statement signed under its own device key — the session, the commander, the keys it committed and the count, and what it holds for the repository afterwards — carried in the acknowledgement, verified by the commander against what it sent and what the inventory declared, filed by both parties, and the one thing the ledger ever counts a peer complete on; both kinds of receipt read by `receipts --kind`, `list_receipts` (contract 1.33) and the console's Receipts card | Built | `Protocol/ReplicationReceipt` · `Protocol/PeerReceiptFiles` · `Protocol/ReplicationReceiptStore` · `Protocol/ReceiptReport` · `Protocol/PeerReplicationMessages.cs` · `Agent/ReplicationResponder` · `Agent/ReplicationInitiator` · `Agent/FanOut` · `Agent/ServiceCommandHandler.Receipts.cs` · `Agent/AgentHost` · `Cli/CliApplication` · the console's Receipts card · `Protocol.Tests/ReplicationReceiptStoreTests`, `Hosts.Tests/ReplicationReceiptVerificationTests`, `Hosts.Tests/PeerReplicationTests`, `Hosts.Tests/ReceiptsCommandTests`, `Web.Tests/ConsoleReceiptsScriptTests`; [notes](#0064--the-peer-counted-on-its-own-word) Since the amendment the direct-ship run verifies, files and counts the receipt its own acknowledgement carries rather than waiting for a sync pass (`Agent/PeerShipStore`, `Agent/DestinationShipSink`, `Hosts.Tests/DirectShipPeerTests`) |
| [0065](adr/0065-merkle-commitment-and-chunk-possession.md) | The Merkle commitment and the chunk possession challenge: a sealed blob gains an RFC 6962 root over one-mebibyte leaves beside its flat digest, bound to the preimage's length and published as index-delta key 11 by a format-3 writer only; a peer is then asked for one leaf and its authentication path instead of the blob, and the leaf's **bytes** are what the source checks against the root the writer signed | Built | `Repository.Crypto/BlobMerkle` · `Repository.Packing/BlobWriter` · `Repository.Index/IndexDeltaCodec` · `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Protocol/PeerRetrievalMessages.cs` · `Protocol/PeerSessionNegotiation` · `Agent/RetrievalResponder` · `Agent/PeerRetrievalClient` · `Replication/ReplicaVerifier` · `Agent/FanOut` · `Application/DestinationSyncStore` (schema 4) · `Api/ContractVersion` (1.34) · `Repository.Tests/Packing/BlobMerkleTests`, `Repository.Tests/Crypto/BlobMerkleBoundaryTests`, `Repository.ConformanceTests/MerkleConformanceTests`, `Protocol.Tests/RetrievalMessageTests`, `Hosts.Tests/PeerReadBackVerificationTests`; [notes](#0065--one-leaf-instead-of-the-blob) |
| [0066](adr/0066-the-format-upgrade-record.md) | The format-upgrade record: a repository moves to a newer format by an appended signed object rather than by a rewritten descriptor — which no copy would accept — so the move rides every ordinary replication path, takes effect at the next sealed object, and leaves everything already sealed exactly as it is; format 7 is what the product creates ([ADR-0197](adr/0197-format-7-a-failure-says-what-stands-in-its-place.md)), and an existing set below it is upgraded on request and never pushed | Built | `Repository.Format/Lifecycle/FormatUpgradeRecord` · `Repository/RepositoryLifecycle` · `Domain/FormatLimits` · `Agent/ServiceRuntime` · `Agent/ServiceCommandHandler.Configuration.cs` · `Agent/ReplicationResponder` · `Agent/AgentHost` · `Recovery/RecoverySession`, `Recovery/RecoveryHost` · `Api/ContractVersion` (1.36) · the console's notice control · `Repository.Tests/Format/FormatUpgradeRecordTests`, `Repository.Tests/EndToEnd/EffectiveFormatTests`, `Hosts.Tests/FormatUpgradeTests`, `Web.Tests/ConsoleFormatUpgradeScriptTests` · a repository upgraded past this build is read and never written, by `Repository/NewerFormatException` at each writing act, `Retention/DestinationConvergence`'s whole copy and `Agent/FanOut`'s retirement, which declines (Amendment 1; `Repository.Tests/EndToEnd/NewerFormatTests`, `Retention.Tests/NewerFormatRetentionTests`, `Hosts.Tests/NewerFormatServiceTests`, `Cli.Tests/NewerFormatCommandTests`, `Hosts.Tests/DeltaRetirementServiceTests`); [notes](#0066--two-objects-carry-one-version) |
| [0067](adr/0067-the-keyless-compactor.md) | The keyless compactor: a blob holding a live minority is rewritten by copying its live records' sealed bytes verbatim into a fresh blob — no content key is held, because at format 3 a record's key is its object's and its nonce rides its own prefix — and the pass publishes supersessions and deletes nothing, leaving the collector to condemn the drained blob on its own terms once every record it held resolves elsewhere | Built | `Retention/CompactionPolicy` · `Retention/CollectionPlanner` · `Retention/RetentionRunner` · `Repository.Packing/BlobReader` · `Repository.Packing/BlobWriter` · `Repository/BlobCompactor` · `Repository/CompactionPublication` · `Repository/CompactionPass` · `Repository.Packing/BlobStoreKeys` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Agent/ServiceCommandHandler` · `Retention.Tests/CompactionPolicyTests`, `Repository.Tests/Packing/BlobCompactionTests`, `Repository.Tests/Index/CompactionIndexTests`, `Repository.Tests/EndToEnd/CompactedRestoreTests`, `InterruptionTests/CompactionInterruptionTests`, `Retention.Tests/CompactionCollectionTests`, `Hosts.Tests/CompactionRetentionTests`; a blob whose relocation would not stand is left whole and said to be ([ADR-0017 Amendment 2](adr/0017-index-entry-supersession.md#amendment-2-2026-10--the-compactor-declines-a-relocation-that-would-not-stand)); [notes](#0067--the-rewrite-that-holds-no-key) |
| [0068](adr/0068-the-catalogue-directed-restore-read.md) | The catalogue-directed restore read: a restore loads nothing, reads each record straight from the location the catalogue holds, opens a blob through its footer only when a fast read fails, and coalesces neighbouring records into one ranged read whose first run reaches down to the envelope — 11 GETs over 11 blobs where the same restore cost 93 | Built | `Repository/PrefetchPolicy` · `Repository/RepositoryReader` · `Repository/RestoreEngine` · `Repository.Packing/BlobReader` · `Repository.Packing/RecordFraming` · `Restore/RestoreExecutor` · `Restore/RestoreBlobSet` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `Repository.Tests/RestoreBreadthTests`; [notes](#0068--a-restore-fetches-what-it-needs) |
| [0069](adr/0069-the-background-window.md) | The background window: the first of NFR-PERF-013's four named limits to exist. `HH:mm-HH:mm` in local time, installation-wide in the configuration file, absent meaning always open; it gates exactly what the scheduler starts with nobody waiting and never gates a person. A capture running when the window shuts parks through ADR-0047's own pause gate and the pool holds every background run down until it opens — the suspension reused whole, not rebuilt | Built | `Application/BackgroundWindow` · `Application/ClientConfiguration` · `Agent/Scheduler` · `Agent/JobScheduler` · `Agent/PauseGate` · `Agent/Log` · `Agent/ServiceCommandHandler` · `Api/Results.cs` · `Api/ContractVersion.cs` · `Cli/CliApplication` · `Application.Tests/BackgroundWindowTests`, `Hosts.Tests/BackgroundWindowTests`, `Hosts.Tests/BackgroundHoldTests`, `Web.Tests/ConsoleBackgroundWindowScriptTests`, `Api.Tests/ConfigurationContractTests`, `Api.Tests/ContractAdditiveFieldsTests`; [notes](#0069--one-of-four) |
| [0060](adr/0060-the-passphrase-is-the-recovery-credential.md) | The passphrase is the recovery credential: the recovery kit withdrawn, the recovery tool opening from the passphrase and the archive's own descriptor, first-run setup ending at the passphrase and the first account, contract 1.31 | Built | `Recovery/RecoverySession` · `Recovery/RecoveryHost` · `Repository.Crypto/WriteOnlyDerivation` · `Agent/AgentHost` · `Agent/ServiceRuntime` · `Web/ConsoleRestoreGate` · `Api/ContractVersion` · `Hosts.Tests/RecoveryHostTests`, `Repository.Tests/PassphraseDrillTests`, `Hosts.Tests/FirstRunSetupTests`, `Web.Tests/SetupWizardScriptTests` · [notes](#0060--the-passphrase-is-the-recovery-credential) |
| [0070](adr/0070-replica-claim-after-total-loss.md) | Disaster recovery: the passphrase claims a peer's replica | **Applied** | Superseded by [ADR-0053](adr/0053-peer-claim-and-configuration-recovery.md) Amendment 2: the same property was reached independently on this branch and built there, with `Hosts.Tests/PeerClaimTests` and the claim cases in `Protocol.Tests/ReplicationMessageTests` establishing it. The implementation this record describes was removed in the merge rather than carried across; [notes](#0070--the-disaster-recovery-path-is-written-down-and-not-yet-built) |
| [0071](adr/0071-recovering-operation-after-total-loss.md) | Disaster recovery: the repository carries the set's shape, sealed | **Applied** | Superseded by [ADR-0061](adr/0061-adopt-a-destinations-archives.md), which carries the set's shape in the policy manifest and is established by `Hosts.Tests/DestinationAdoptionTests`. The implementation this record describes was not carried across the merge, and what of it had survived anyway — its codec, its recipient and object type 0x10 — was removed in 2026-10; [notes](#0071--recovering-the-data-was-only-half-of-it) |
| [0072](adr/0072-snapshot-based-capture.md) | Snapshot-based capture: a privileged helper, and what each platform is promised | **Built** | All seven steps; 3 as 3a to 3c, 4 as 4a to 4c, 5 as 5a with the reaping it left and 5b in three parts, and 7 as 7a, ZFS, and 7b, LVM. Step 1 ([Amendment 1](adr/0072-snapshot-based-capture.md#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)): a publication reads each root through the volume snapshot a provider takes, records the declared path and the weakest method any root got, reads live when the provider fails, and releases what was taken however it ends — `Filesystem/VolumeSnapshots`, `Filesystem/ScanRoot`, `Filesystem/MultiRootScan`, `Repository/SnapshotPublication` · `Filesystem.Tests/VolumeSnapshotSetTests`, `Repository.Tests/VolumeSnapshotCaptureTests`. Step 2 ([Amendment 2](adr/0072-snapshot-based-capture.md#amendment-2-2026-12--the-probe-names-the-mechanism)): the probe describes the volume each root is on and names the volume snapshot it offers, or why none, and the filesystem a snapshot records is that volume's — `Filesystem.Local/LocalVolumes`, `Filesystem.Local/LocalFileSystemSource` · `Filesystem.Tests/VolumeProbeTests`. Step 3a ([Amendment 3](adr/0072-snapshot-based-capture.md#amendment-3-2026-12--the-helper-and-its-boundary)): the snapshot helper, a process of its own that takes a volume snapshot for a path it probes itself, releases and reaps by name, holds at most eight for at most a day, admits only the account it was started naming and root or the administrators by the operating system's name for the caller, and speaks a small protocol of its own; and the agent's provider, which asks it once per volume, reads each root beneath the answer, and reads live, saying why, wherever it cannot — `SnapshotHelper/SnapshotKeeper`, `SnapshotHelper/SnapshotHelperServer`, `SnapshotHelper/SnapshotHelperHost`, `Filesystem.Local/SnapshotHelperProtocol`, `Filesystem.Local/SnapshotHelperCapture`, `Agent/SnapshotHelperClient`, `Domain/SocketPeer` · `SnapshotHelper.Tests/SnapshotHelperSurfaceTests`, `SnapshotHelper.Tests/SnapshotHelperBoundaryTests`, `SnapshotHelper.Tests/SnapshotHelperCaptureTests`, `SnapshotHelper.Tests/SnapshotReadPathTests`, `ArchitectureTests/DependencyRuleTests`. Step 3b ([Amendment 4](adr/0072-snapshot-based-capture.md#amendment-4-2026-12--btrfs)): Btrfs, the helper's first mechanism, which keeps a read-only volume snapshot at its file system's top level, shows it read-only beneath the helper's folder, and takes one only of a subvolume whose root every account may reach live; a walk through a volume snapshot names every entry by the declared root's device and records a nested subvolume as the live walk does; CI makes a Btrfs file system for its root step — `SnapshotHelper/BtrfsMechanism`, `SnapshotHelper/LiveReach`, `Filesystem.Local/LocalFileSystemSource`, `Filesystem/MultiRootScan` · `SnapshotHelper.Tests/BtrfsVolumeSnapshotTests`, `SnapshotHelper.Tests/BtrfsBackupTests`, `SnapshotHelper.Tests/LiveReachTests`, `Filesystem.Tests/VolumeSnapshotWalkTests`. Step 3c ([Amendment 5](adr/0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)): the helper's service definitions, printed by the agent's install --snapshot-helper and never applied, which run it as root or LocalSystem admitting the account the agent's definition runs as, the systemd unit in the machine's mount namespace and hardened by settings that leave it alone; a process host that stops cleanly under each manager, releasing what it holds; and its log, events 4200 to 4299 to its output — `Agent/ServiceUnit`, `SnapshotHelper/SnapshotHelperProcess`, `SnapshotHelper/SnapshotHelperService`, `SnapshotHelper/HelperLog`, `Domain/ServiceControlManager` · `SnapshotHelper.Tests/SnapshotHelperDefinitionTests`, `SnapshotHelper.Tests/SnapshotHelperSystemdServiceTests`, `SnapshotHelper.Tests/SnapshotHelperLaunchdServiceTests`, `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, `SnapshotHelper.Tests/SnapshotHelperProcessTests`, `SnapshotHelper.Tests/SnapshotHelperLogTests`. Step 4a ([Amendment 6](adr/0072-snapshot-based-capture.md#amendment-6-2026-12--a-sets-setting)): a set's setting to capture through a volume snapshot, off unless set, in configuration schema 16; the service's backups of a set that asks take their volume snapshots through the helper, and a root read live says why in the job's detail as well as the log, never failing the backup; an edit through the service keeps the setting; direct mode does not ask the helper and says so — `Application/ClientConfiguration`, `Agent/BackupRunner`, `Agent/ServiceCommandHandler`, `Repository/SnapshotPublication`, `Cli/OperationGateway` · `Application.Tests/VolumeSnapshotSettingTests`, `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, `Repository.Tests/VolumeSnapshotCaptureTests`, `Cli.Tests/BackupVolumeSnapshotDirectTests`, `SnapshotHelper.Tests/BtrfsSetBackupTests`. Step 4b ([Amendment 7](adr/0072-snapshot-based-capture.md#amendment-7-2026-12--the-setting-through-the-contract)): the setting through contract 1.113, kept where an edit says nothing of it and off for a new set that says nothing; a set's status says that it asks and gives the reasons its last backup read live, kept for each set; the console's other settings offer it as a tick, off for a new set, and a set's card gives each reason; the command line, which edits no set, prints both on the set's status line; the diagnostic bundle's copy of a set carries it — `Api/Results`, `Api/ContractVersion`, `Agent/ServiceCommandHandler`, `Agent/BackupRunner`, `Agent/ReadLiveStore`, `Agent/DiagnosticBundle`, `Cli/CliApplication`, the console's script in `FallbackPlan.Web` · `Api.Tests/ContractAdditiveFieldsTests`, `Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, `Hosts.Tests/DiagnosticBundleTests`, `Cli.Tests/StatusVolumeSnapshotTokenTests`, `Web.Tests/CommandRelayTests`, `Web.Tests/StatusRelayNamesTests`, `Web.DomTests/VolumeSnapshotDomTests`. Step 4c ([Amendment 8](adr/0072-snapshot-based-capture.md#amendment-8-2026-12--the-report-at-configuration-time)): the report at configuration time, contract 1.114; answering a draft, the service says of each root its volume, what that offers or the probe's reason, and, where the draft asks, whether captures will be through a volume snapshot or live and why, having asked the helper by a new request of its protocol whether it takes that kind; the console shows it beside the tick, one line per root — `Filesystem/VolumeSnapshots`, `Filesystem.Local/SnapshotHelperProtocol`, `SnapshotHelper/SnapshotKeeper`, `SnapshotHelper/SnapshotHelperServer`, `Agent/VolumeSnapshotReport`, `Agent/ServiceCommandHandler`, `Api/Results`, `Api/ContractVersion`, the console's script in `FallbackPlan.Web` · `SnapshotHelper.Tests/SnapshotHelperSurfaceTests`, `SnapshotHelper.Tests/VolumeSnapshotReportTests`, `SnapshotHelper.Tests/BtrfsSetReportTests`, `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.Tests/CommandRelayTests`, `Web.DomTests/VolumeSnapshotReportDomTests`. Step 5a ([Amendment 9](adr/0072-snapshot-based-capture.md#amendment-9-2026-12--vss)): VSS, the helper's second mechanism, by hand-rolled function-pointer calls through the vtables of the VSS requester's components with no dependency added; a shadow copy taken with no writers and not persistent, answered through a name of its own in the object manager and the volume's mount point, held for as long as the helper holds it; its name goes with the helper's process, and CI showed the shadow copy need not; the host gives it to the helper on Windows; the agent's provider reads the root a take answers and, where its account cannot, releases it at once and reads that volume's roots live, saying why; taken, read through, backed up through and released on CI's elevated Windows runner — `SnapshotHelper/Vss`, `SnapshotHelper/VssBackupComponents`, `SnapshotHelper/VssMechanism`, `SnapshotHelper/ShadowCopyName`, `SnapshotHelper/SnapshotHelperHost`, `Filesystem.Local/SnapshotHelperCapture` · `SnapshotHelper.Tests/VssBindingTests`, `SnapshotHelper.Tests/VssMechanismTests`, `SnapshotHelper.Tests/VssVolumeSnapshotTests`, `SnapshotHelper.Tests/VssBackupTests`, `SnapshotHelper.Tests/ShadowCopyNameTests`, `SnapshotHelper.Tests/SnapshotHelperHostTests`, `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, `SnapshotHelper.Tests/SnapshotHelperCaptureTests`. The reaping 5a left ([Amendment 10](adr/0072-snapshot-based-capture.md#amendment-10-2026-12--recording-shadow-copies-and-reaping-them)): each shadow copy the helper holds is recorded by its name and id in a registry key beneath the machine's software, before VSS makes it, and removed once it is gone; the key is used only where the system's account or the administrators own it and no other account but the installer may change it, and a take over any other fails saying why; the mechanism names what is recorded as well as what it holds, so the next start deletes by id what a helper that died left; and the helper's pipe has an instance whenever it listens, so an agent asking again at once, or beyond the four connections, finds it — `SnapshotHelper/ShadowCopyRecords`, `SnapshotHelper/VssMechanism`, `SnapshotHelper/Vss`, `SnapshotHelper/SnapshotHelperHost`, `SnapshotHelper/SnapshotHelperServer` · `SnapshotHelper.Tests/ShadowCopyRecordKeyTests`, `SnapshotHelper.Tests/MemoryShadowCopyRecordsTests`, `SnapshotHelper.Tests/RegistryShadowCopyRecordsTests`, `SnapshotHelper.Tests/VssMechanismTests`, `SnapshotHelper.Tests/VssBindingTests`, `SnapshotHelper.Tests/SnapshotHelperHostTests`, `SnapshotHelper.Tests/VssVolumeSnapshotTests`, `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, `SnapshotHelper.Tests/HelperPipeInstanceTests`. 5b's first part ([Amendment 11](adr/0072-snapshot-based-capture.md#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does)): a walk through a shadow copy names its entries as the live walk does, a shadow copy keeping its volume's serial number and each file's index, so a second backup through one reads no file left alone and finds one renamed; nothing was built · `SnapshotHelper.Tests/VssBackupTests`. 5b's second part ([Amendment 12](adr/0072-snapshot-based-capture.md#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy)): the agent's own account, its service's virtual account and no administrator, reads through a shadow copy the helper takes as LocalSystem, as each is installed, and its backup records 2; nothing was built but the help text · `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`. 5b's last part ([Amendment 13](adr/0072-snapshot-based-capture.md#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)): an online-only file met through a volume snapshot, whose content no volume snapshot holds and whose read through a shadow copy is refused as on a read-only volume, is opened, revalidated and freed where it is declared — `Filesystem.Local/LocalFileSystemSource` · `SnapshotHelper.Tests/VssOnlineOnlyTests`, `SnapshotHelper.Tests/CloudSyncRoot`. Step 6 ([Amendment 14](adr/0072-snapshot-based-capture.md#amendment-14-2026-12--apfs)): APFS, a local snapshot taken through macOS's own tmutil, recorded in a folder only root may enter and mounted read-only beneath the helper's folder, of a volume whose mount point every account may reach live, the reach rule reading macOS's access lists; a root is read where the Data volume holds it, its links resolved; CI loads the daemon tmutil asks — `SnapshotHelper/ApfsMechanism`, `SnapshotHelper/HelperCommands`, `SnapshotHelper/LiveReach`, `Filesystem.Local/SnapshotHelperCapture`, `Filesystem.Local/LocalVolumes` · `SnapshotHelper.Tests/ApfsMechanismTests`, `SnapshotHelper.Tests/ApfsVolumeSnapshotTests`, `SnapshotHelper.Tests/ApfsBackupTests`, `SnapshotHelper.Tests/LiveReachTests`, `SnapshotHelper.Tests/SnapshotHelperLaunchdServiceTests`. Step 7a ([Amendment 15](adr/0072-snapshot-based-capture.md#amendment-15-2026-12--zfs)): ZFS, a snapshot taken through ZFS's own zfs, marked as the helper's by a user property set as it is taken, mounted read-only beneath a folder of ZFS's own in the helper's folder, of a dataset whose mount point every account may reach live; a release and a reap destroy only a marked snapshot; CI makes a pool on a file — `SnapshotHelper/ZfsMechanism`, `SnapshotHelper/HelperCommands`, `SnapshotHelper/SnapshotHelperHost` · `SnapshotHelper.Tests/ZfsMechanismTests`, `SnapshotHelper.Tests/ProcessCommandsTests`, `SnapshotHelper.Tests/ZfsVolumeSnapshotTests`, `SnapshotHelper.Tests/ZfsBackupTests`. The finding 7a recorded ([Amendment 16](adr/0072-snapshot-based-capture.md#amendment-16-2026-12--a-volume-mounted-beneath-a-root)): a folder over which another volume is mounted where it is declared is recorded through a volume snapshot as the live walk records it, at its boundary with nothing beneath, for every mechanism that names the device it reads — `Filesystem.Local/LocalFileSystemSource` · `Filesystem.Tests/VolumeSnapshotWalkTests`, `SnapshotHelper.Tests/ZfsBackupTests`. Step 7b ([Amendment 17](adr/0072-snapshot-based-capture.md#amendment-17-2026-12--lvm)): LVM thin, a snapshot taken through LVM's own lvm of a thin logical volume, the only kind the probe now offers it for, read-only and tagged as the helper's, mounted read-only beneath a folder of LVM's own in the helper's folder, refused where the volume is not thin or its pool is four fifths full; a release and a reap remove only a tagged volume; CI makes a thin pool on a loop device — `SnapshotHelper/LvmMechanism`, `SnapshotHelper/SnapshotHelperHost`, `Filesystem.Local/LocalVolumes` · `SnapshotHelper.Tests/LvmMechanismTests`, `SnapshotHelper.Tests/LvmVolumeSnapshotTests`, `SnapshotHelper.Tests/LvmBackupTests`, `Filesystem.Tests/VolumeProbeTests`. The helper's programs on Linux ([Amendment 18](adr/0072-snapshot-based-capture.md#amendment-18-2026-12--the-helpers-programs-where-the-system-keeps-them)): found by name in the system's own folders, the first a file root owns and only root may write, through folders and links held to the same rule, never on the search path — `SnapshotHelper/SystemPrograms`, `SnapshotHelper/HelperCommands` · `SnapshotHelper.Tests/SystemProgramsTests`, `SnapshotHelper.Tests/ProcessCommandsTests`. Only a set that asks is read through a volume snapshot: Btrfs, ZFS and thin LVM on Linux, VSS on Windows and APFS on macOS · [notes](#0072--the-two-things-live-capture-cannot-do) |
| [0073](adr/0073-a-browser-suite-for-the-console.md) | A browser suite for the console | **Built** | `Web.DomTests/SetupCeremonyDomTests` walks the ceremony in real Chromium; `Web.DomTests/RestoreWizardDomTests` walks the wizard against a real archive's gate; views, sign-in, configuration editing and the chrome live beside them; `TestSupport/BrowserFacts` is the skip gate; the dedicated CI job installs the browser and opts in |
| [0074](adr/0074-background-byte-rate-limits.md) | Background byte-rate limits: a destination's `transfer_limit` and the installation's `background_read_limit` pace what the scheduler starts with nobody waiting — never a person; schema 7, contract 1.43 | **Built** | `Application/ByteRate` · `Application/ByteRateLimiter` · `Application/PacedStream` · `Application/PacingClock` · `Agent/BackgroundPacing` · `Agent/PacedObjectStore` · `Agent/PacedFileSystemSource` · `Agent/FanOut` · `Agent/DestinationShipSink` · `Agent/ReplicaSweepJob` · `Agent/RecoveryDrillJob` · `Application.Tests/ByteRateTests`, `Application.Tests/ByteRateLimiterTests`, `Hosts.Tests/BackgroundRateLimitTests`, `Hosts.Tests/PeerRateLimitTests`, `Web.Tests/ConsoleBackgroundLimitsScriptTests` · [notes](#0074--two-more-of-four) |
| [0075](adr/0075-a-restore-reads-around-damage.md) | A restore reads around damage: a restore of a set's own archive reads a record its own store will not serve from the set's other copies, nearest first and verified as any other; receipt schema 5, contract 1.45 | **Built** | `Repository/RepositoryReader` · `Repository/CopySource` · `Restore/RestoreExecutor` · `Restore/RestoreBlobSet` · `Restore/FirstHolderStore` · `Agent/SetCopies` · `Agent/ReplicaRepairer` · `Agent/ServiceCommandHandler` · `Agent/RestoreSourceRegistry` · `Cli/OperationGateway` · `Repository.Tests/ReadAroundTests`, `Hosts.Tests/RestoreReadAroundTests`, `Cli.Tests/GatewayRestoreReportTests`, `Web.Tests/ConsoleRestoreResultScriptTests` · a plan names the copies that serve it, contract 1.102 ([Amendment 1](adr/0075-a-restore-reads-around-damage.md#amendment-1-2026-12--a-plan-names-the-copies-that-serve-it); `Cli/RestorePlanReport`, `Repository.Tests/RestoreArchiveTests`) · the console's wizard names them too ([Amendment 2](adr/0075-a-restore-reads-around-damage.md#amendment-2-2026-12--the-consoles-wizard-names-the-copies-too); the console's script, `Web.DomTests/RestoreWizardDomTests`) · each copy says how much of the plan's read it serves, contract 1.103 ([Amendment 3](adr/0075-a-restore-reads-around-damage.md#amendment-3-2026-12--a-plan-says-how-much-of-its-read-each-copy-serves); `Restore/RestoreBlobSet`, `Restore/FirstHolderStore`, `Cli/RestorePlanReport`, the console's script) · a run says what it read from each copy, contract 1.104 ([Amendment 4](adr/0075-a-restore-reads-around-damage.md#amendment-4-2026-12--a-run-says-what-it-read-from-each-copy); `Repository/RepositoryReader`, `Repository/ReadMeteredStore`, `Cli/OperationGateway`, the console's script) · a run says every byte it read in all, contract 1.105 ([Amendment 5](adr/0075-a-restore-reads-around-damage.md#amendment-5-2026-12--a-run-says-how-many-bytes-it-read-in-all); `Repository/ReadMeter`, `Agent/ServiceCommandHandler`, `Cli/OperationGateway`, the console's script) · a kept receipt says what its run read, receipt schema 13 ([Amendment 6](adr/0075-a-restore-reads-around-damage.md#amendment-6-2026-12--a-kept-receipt-says-what-its-run-read); `Restore/RestoreExecutor`, `Agent/ServiceCommandHandler`) · the kept-receipts listing says what each run read, contract 1.106 ([Amendment 7](adr/0075-a-restore-reads-around-damage.md#amendment-7-2026-12--the-kept-receipts-listing-says-what-each-run-read); `Agent/ServiceCommandHandler`, `Cli/RestoreReceiptReport`, the console's script) · a direct-mode restore says what it read ([Amendment 8](adr/0075-a-restore-reads-around-damage.md#amendment-8-2026-12--a-direct-mode-restore-says-what-it-read); `Cli/OperationGateway`) · the listing names the copies each run read from, contract 1.107 ([Amendment 9](adr/0075-a-restore-reads-around-damage.md#amendment-9-2026-12--the-kept-receipts-listing-names-the-copies-each-run-read-from); `Agent/ServiceCommandHandler`, `Cli/RestoreReceiptReport`, the console's script) · [notes](#0075--one-copy-was-never-the-only-one) |
| [0076](adr/0076-damage-is-traced-to-what-needs-it.md) | Damage is traced to what needs it: catalogue schema 8 indexes what each file version and snapshot is made of, the per-snapshot status degrades only what the damage reaches, and the words count the files and snapshots, the files' names kept for whoever unlocks the set (ADR-0089 Amendment 1); ledger schema 7 | **Built** | `Repository.Catalogue/Catalogue` · `Repository.Catalogue/CatalogueSchema` · `Repository/DamageScope` · `Repository/SnapshotPublication` · `Repository/CatalogueProjector` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Application/SnapshotReplication` · `Application/DestinationSyncStore` · `Agent/DamageReachText` · `Agent/ReplicaSweepJob` · `Agent/FanOut` · `Agent/ServiceCommandHandler` · `Repository.Tests/CatalogueReachTests`, `Repository.Tests/DamageReachTests`, `Application.Tests/SnapshotReplicationTests`, `Hosts.Tests/DamageScopeTests` · [notes](#0076--a-scope-a-person-can-act-on) |
| [0077](adr/0077-observed-clock-skew.md) | Observed clock skew: a peer's verified replication receipt, bracketed by this machine's clock, is a reading of how far the two clocks stood apart. It waits on the ledger (schema 8), and the set's next capture signs it into its manifest as key 14, read back per snapshot through catalogue schema v9 and contract 1.47 | **Built** | `Application/ClockObservation` · `Application/DestinationSyncStore` · `Agent/ReplicationInitiator` · `Agent/PeerShipStore` · `Agent/ReplicationResponder` · `Agent/FanOut` · `Agent/DestinationShipSink` · `Agent/BackupRunner` · `Repository/SnapshotPublication` · `Repository/CatalogueProjector` · `Repository.Catalogue/Catalogue` · `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Agent/ServiceCommandHandler` · `Cli/CliApplication` · `Domain/Status/ObservedClockSkewText` · `Recovery/RecoveryHost` · `Application.Tests/ObservedClockSkewTests`, `Repository.Tests/ObservedClockSkewTests`, `Hosts.Tests/ObservedClockSkewServiceTests`, `Cli.Tests/SnapshotClockTokenTests`, `Web.Tests/ConsoleSnapshotClockScriptTests` · [notes](#0077--a-clock-can-only-be-compared) |
| [0078](adr/0078-implausible-capture-times.md) | Implausible capture times: a snapshot whose recorded time does not fit the order its writer published it in, by more than the configured skew margin, is flagged and kept. It is never expired on that time, fills no min-generations place and represents no bucket, at the hub and in every destination's keep-set. The report, contract 1.48's listing and a notice say so | **Built** | `Retention/RetentionPlanner` · `Retention/StagingMark` · `Retention/RetentionRunner` · `Retention/DestinationConvergence` · `Application/NoticeStore` · `Agent/ImplausibleCaptureNotice` · `Agent/ServiceCommandHandler` · `Agent/FanOut` · `Agent/BackupRunner` · `Api/Results` · `Api/ContractVersion` · `Cli/CliApplication` · `Retention.Tests/ImplausibleCaptureTimeTests`, `Retention.Tests/ImplausibleCaptureRetentionTests`, `Hosts.Tests/ImplausibleCaptureServiceTests`, `Application.Tests/NoticeStoreTests`, `Cli.Tests/SnapshotImplausibleTimeTokenTests`, `Web.Tests/ConsoleSnapshotImplausibleTimeScriptTests` · [notes](#0078--the-order-a-writer-published-in-is-the-one-a-clock-cannot-move) |
| [0079](adr/0079-sparse-restore.md) | Sparse restore: a hole is hashed as the zeroes it reads as and skipped rather than written, in the engine's spool, in what the engine emits and in the recovery tool, with the length set once the last piece is placed. On Windows a file that will have a hole is marked sparse first. A destination that cannot seek, or already holds bytes where the file goes, is given the zeroes written out. Capture now describes a file that is one hole. Since [Amendment 1](adr/0079-sparse-restore.md#amendment-1-2026-12--a-sparse-files-holes-are-captured-on-windows) capture on Windows finds a sparse file's holes too | **Built** | `Domain/SparseFile` · `Repository/RestoreEngine` · `Repository/SnapshotPublication` · `Recovery/RecoverySession` · `Restore/RestoreExecutor` · `Cli/CliApplication` · `Repository.Tests/SparseRestoreTests`, `Domain.Tests/SparseFileTests`, `TestSupport/AllocatedSize`, `Filesystem.Local/SparseProbe`, `Filesystem.Tests/ScannedSparseFileTests` · [notes](#0079--a-hole-and-a-written-zero-read-the-same) |
| [0080](adr/0080-a-person-deletes-a-snapshot.md) | A person deletes a snapshot, from staging and every copy: `delete_snapshots` (contract 1.51) under the set's reclaim grant. The request is a tombstone of reason *requested* that every survey reads and every plan expires. Staging keeps the snapshot until every declared destination has converged since the request, one with no rules included, and one command converges every copy, carries the deletion through in two passes and records who asked. A set keeps something to restore from. Since [Amendment 1](adr/0080-a-person-deletes-a-snapshot.md#amendment-1-2026-12--a-snapshot-retention-deletes-is-forgotten-too) a retention pass forgets from the catalogue every snapshot it deleted, expired or requested, and since [Amendment 2](adr/0080-a-person-deletes-a-snapshot.md#amendment-2-2026-12--the-agent-deletes-named-snapshots) the agent has a verb for it. Since [Amendment 4](adr/0080-a-person-deletes-a-snapshot.md#amendment-4-2026-12--a-set-that-ships-straight-spares-no-destination-a-requested-snapshot) a set that ships straight spares no destination a requested snapshot | **Built** | `Retention/SnapshotDeletion` · `Retention/StagingMark` · `Retention/RetentionPlanner` · `Retention/ReplicationGate` · `Retention/StagingSweep` · `Retention/RetentionRunner` · `Repository.Format/Manifests/Tombstone` · `Repository.Index/Journal/JournalRecordCodec` · `Repository.Catalogue/Catalogue` · `Application/DestinationSyncStore` · `Agent/FanOut` · `Agent/ReplicationInitiator` · `Agent/ServiceCommandHandler.Deletion` · `Agent/AuthenticatingService` · `Api/Commands` · `Api/Results` · `Api/ContractVersion` · `Cli/OperationGateway` · `Cli/CliApplication` · `Web/WebConsoleHost` · `Retention.Tests/SnapshotDeletionPlanTests`, `Retention.Tests/SnapshotDeletionCycleTests`, `Retention.Tests/SnapshotDeletionFanOutTests`, `Retention.Tests/SnapshotDeletionPeerTests`, `Retention.Tests/SnapshotDeletionServiceTests`, `Repository.ConformanceTests/TombstoneConformanceTests`, `Web.Tests/SnapshotDeletionCeremonyTests`, `Web.DomTests/SnapshotDeletionDomTests`, `Hosts.Tests/RetentionForgetsWhatItSweepsTests`, `Agent/AgentHost`, `Hosts.Tests/AgentDeleteSnapshotsVerbTests`, `Retention/DestinationConvergence` · [notes](#0080--the-request-is-a-tombstone-and-a-missing-row-is-not-a-missing-copy) |
| [0081](adr/0081-diagnostic-bundle.md) | A diagnostic bundle, and a redacted rendering that withholds what no type declares: `export_diagnostics` (contract 1.52) builds one zip whose every field is classified by the types the log uses, paths only by a per-bundle opt-in a paired console may not make; the redacted rendering is fail-closed, `LogLabel` vouches for safe words, identifiers held as text are `LogId`s, and every product log hole is classified; since Amendment 2 an object store's address travels by the class of each part, its names only as digests | **Built** | `Diagnostics/LogRecordRenderer` · `Domain/Diagnostics/LogLabel` · `Domain/Diagnostics/LogId` · `Storage.Abstractions/ObjectKey` · `Agent/DiagnosticBundle` · `Agent/ServiceCommandHandler.Diagnostics` · `Api/Commands` · `Api/Results` · `Api/ContractVersion` · `Cli/CliApplication` · `Hosts.Tests/DiagnosticBundleTests`, `Diagnostics.Tests/RedactedRenderingTests`, `Hosts.Tests/DiagnosticsCommandTests`, `ArchitectureTests/LoggingShapeTests`, `Cli.Tests/DiagnosticsExportVerbTests`, `Web.Tests/DiagnosticsRelayTests`, `Web.DomTests/ConsoleViewsDomTests` · [notes](#0081--a-bundle-needed-the-redaction-to-be-true-first) |
| [0082](adr/0082-the-recovery-tools-diagnostic-bundle.md) | The recovery tool's diagnostic bundle: every verb takes a bundle file and writes a report of that run however it ended, through the rule the service's log uses, which moved to Domain so the tool could reach it; no passphrase, key, salt, sealing key, creator or machine name, identifiers shortened, paths only by an opt-in for that run | **Built** | `Domain/Diagnostics/RedactedRendering` · `Recovery/RecoveryBundle` · `Recovery/RecoveryRun` · `Recovery/RecoveryNote` · `Recovery/RecoverySession` · `Recovery/RecoveryHost` · `Hosts.Tests/RecoveryBundleTests`, `Domain.Tests/RedactedRenderingRuleTests`, `ArchitectureTests/DependencyRuleTests`, `Repository.Tests/RecoveryContainmentTests` · [notes](#0082--the-tool-that-runs-on-the-worst-day-says-what-happened) |
| [0083](adr/0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md) | A restore says whether it fits, and what it will not write back. The plan measures the room each volume the run writes to needs, against what is free there: files in whole clusters with their holes skipped, a cluster a directory, room for the largest file in the engine's working copy, and credit only for what the existing-file policy frees. The run refuses before writing anything unless told to ignore free space (contract 1.53). The plan counts each captured attribute the target will not get back and names the privilege ownership needs, and receipt schema 6 names it per item; since [0084](adr/0084-a-restore-writes-back-the-times-it-can-set.md) the times are written back and the list records what each write did. Since [Amendment 1](adr/0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md#amendment-1-2026-10--an-empty-security-descriptor-is-no-descriptor) an empty security descriptor, which capture had recorded on every entry it read none for, is no descriptor: capture records none, a restore declares and lists none, and the metadata digest does not tell them apart. Since [Amendment 2](adr/0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md#amendment-2-2026-10--a-plan-says-what-its-run-reads) the plan says what its run will read, each record a copy holds once and each blob's envelope once, beside what the files write (contract 1.64) | **Built** | `Restore/RestoreSpace` · `Restore/RestoreMetadata` · `Restore/RestoreBlobSet` · `Restore/RestoreExecutor` · `Agent/ServiceCommandHandler` · `Agent/ServiceRuntime` · `Api/Commands` · `Api/Results` · `Api/ContractVersion` · `Cli/OperationGateway` · `Cli/CliApplication` · `Filesystem.Local/LocalFileSystemSource` · `Repository.Format/Manifests/FileVersionManifestCodec` · `Repository.Tests/RestoreSpaceTests`, `Repository.Tests/RestoreMetadataHonestyTests`, `Filesystem.Tests/LocalScanTests`, `Repository.Tests/Format/ManifestCodecTests`, `Repository.Tests/RestoreBreadthTests`, `Hosts.Tests/RestoreHonestyServiceTests`, `Api.Tests/ConfigurationContractTests`, `Cli.Tests/RestoreHonestyCommandTests`, `Web.DomTests/RestoreWizardDomTests`, `Repository.Tests/RestoreReadTests`, `Api.Tests/ContractAdditiveFieldsTests` · [notes](#0083--a-plan-that-knew-the-disk) |
| [0084](adr/0084-a-restore-writes-back-the-times-it-can-set.md) | A restore writes back the times it can set, and records what each write did: access times everywhere, and creation times on Windows and macOS through a call that refuses where it cannot set one rather than writing the modification time in its place. Each attribute is written on its own after the content, so a write the platform refuses, or a time no file can carry, is listed as not applied and neither fails the item nor ends the run. Receipt schema 6 keeps its shape, and its list now says what landed. Amendment 1: on Linux and macOS the modification and access times go in one call, never through a final link | **Built** | `Domain/FileTimes` · `Restore/RestoreExecutor` · `Restore/RestoreMetadata` · `Restore/RestorePlan` · `Domain.Tests/FileTimesTests`, `Repository.Tests/RestoreMetadataHonestyTests`, `Hosts.Tests/RestoreHonestyServiceTests`, `Cli.Tests/RestoreHonestyCommandTests` · [notes](#0084--the-receipt-says-what-landed) |
| [0085](adr/0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md) | A restore gives a file back to its owner where it may: owner and group, captured by name, are resolved on the target and given where the restoring account may give them, which is to anyone for root or CAP_CHOWN and otherwise only to the account itself and its groups. Each is written apart, before the permissions. A set-id bit is kept only with the owner or group it runs as, and dropped and reported otherwise. The plan predicts each file, and declares privilege and a name that resolves to nothing apart. Amendment 1: a quarantine restore keeps set-id bits as any restore does, a decision documented rather than a change. Amendment 2: owner and group go in one call where the account may give both, and apart wherever it may not or that call is refused | **Built** | `Domain/FileOwnership` · `Domain/RestoreAccount` · `Domain/MetadataWriter` · `Restore/RestoreMetadata` · `Restore/RestoreExecutor` · `Restore/RestoreBlobSet` · `Domain.Tests/FileOwnershipTests`, `Domain.Tests/OwnershipWriteTests`, `Repository.Tests/RestoreMetadataHonestyTests`, `Hosts.Tests/RestoreHonestyServiceTests`, `Cli.Tests/RestoreHonestyCommandTests`, `TestSupport/FileOwner`, `TestSupport/PosixAccount` · [notes](#0085--whose-file-it-is) |
| [0086](adr/0086-a-restore-gives-a-folder-its-own-metadata-back-last.md) | A restore gives a folder its own metadata back, once nothing more lands in it: each folder's tree is read for what was captured with the folder, and a folder the run made gets its times, permissions and ownership back by the file's rule once the run has written everything else, deepest folder first. A folder already at the destination keeps its own, nothing is applied through a link, and a folder whose tree will not read is still made. The plan reads each folder's tree, names one the store does not hold, and counts folders apart from files | **Built** | `Restore/RestoreExecutor` · `Restore/RestoreBlobSet` · `Restore/RestoreMetadata` · `Domain/FileTimes` · `Repository.Tests/RestoreFolderMetadataTests`, `Domain.Tests/FileTimesTests`, `Hosts.Tests/RestoreHonestyServiceTests` · [notes](#0086--a-folders-own) |
| [0087](adr/0087-a-restore-writes-back-the-extended-attributes-it-may.md) | A restore writes back the extended attributes it may: each captured attribute of a file or a folder is written alone by its captured name, never through a link, after its owner and group and before its permissions, and one left is named in the item's detail. An ACL that names accounts by number comes back only where this installation captured the snapshot, macOS gets no POSIX ACL, and a restore that is not root leaves the security and trusted namespaces. Where an ACL does not come back the group gets no more than it gave. The plan declares each with counts | **Built** | `Domain/ExtendedAttributes` · `Restore/RestoreExecutor` · `Restore/RestoreMetadata` · `Restore/RestoreBlobSet` · `Restore/RestorePlan` · `Domain/RestoreAccount` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `Repository.Tests/RestoreExtendedAttributesTests`, `Domain.Tests/ExtendedAttributesTests`, `Hosts.Tests/RestoreHonestyServiceTests`, `Cli.Tests/RestoreHonestyCommandTests` · [notes](#0087--extended-attributes) |
| [0088](adr/0088-a-backups-percentage-is-what-it-has-backed-up.md) | A backup's percentage is what it has backed up: the plan's bytes whose content the store has acknowledged at every destination the run writes to, or already held, counted in archive order once a blob and every earlier one have landed, with an unchanged or renamed file counted the moment it is reused and each planned file contributing exactly its planned length. Contract 1.54 carries the figure and the finishing work's count, and the source-identity hints went out up to sixteen at once, all before the snapshot record, until [0090](adr/0090-a-backups-hints-are-one-pack.md) made them one pack. Amendment 1 makes two figures of it: a job's bar is its three stages over the plan's files (scanned, processed, backed up, contract 1.55), and each destination's circle is how many of the newest backup's files it holds, worked out from its ledger watermark at rest, counted live during a sync, with a live run folded in by the console; the set's circle is its least complete destination's. Amendment 2, the maintainer's answer to Q34: how far behind a destination is, is the newest backup's files it does not hold whole, which the command line's status prints under each destination and the console says as not backed up; the bytes held of owed are a detail | **Built** | `Repository/BackedUpTally` · `Repository/ArchiveSession` · `Repository/SnapshotPublication` · `Repository/ManifestBuilder` · `Domain/JobProgress` · `Api/ContractVersion` · `Application/JobStateStore` · `Agent/BackupRunner` · `Repository.Catalogue/Catalogue` · `Agent/DeliveredFiles` · `Agent/FileHoldingCounter` · `Agent/LiveHoldings` · `Agent/DestinationShipSink` · `Cli/CliApplication` · `Repository.Tests/BackedUpProgressTests`, `Hosts.Tests/DestinationFilesHeldTests`, `Web.DomTests/BackupProgressDomTests`, `Web.Tests/ConsoleProgressScriptTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Hosts.Tests/JobsVerbServiceTests`, `Cli.Tests/StatusFilesNotBackedUpLineTests`, `Hosts.Tests/PeerReplicationTests` · [notes](#0088--what-is-backed-up) |
| [0089](adr/0089-a-backups-file-names-need-the-passphrase.md) | A backup's file names need the passphrase: the service names a file a backup holds only through a restore source opened under a verified grant, held by the session that opened it and of the set asked about, refusing a snapshot's listing, a restore's plan and run, and a run's changes and failures without one; a change preview without one counts what only the backup names and leaves the names out (contract 1.56). The console derives a grant per set under the published facts and asks at every look, slowing a run of wrong passphrases per account; the CLI derives under `--passphrase-env`. Amendment 1: the notices the service raises, a drill's failure on the status matrix and verify-destination's line count the files they concern, and a notice's files are answered only through a source the set's passphrase unlocked (contract 1.59) | **Built** | `Agent/ServiceCommandHandler` · `Agent/AuthenticatingService` · `Agent/RestoreSourceRegistry` · `Agent/RecoveryDrillJob` · `Agent/DamageReachText` · `Application/NoticeStore` · `Api/ContractVersion` · `Web/ConsoleRestoreGate` · `Web/RestoreGateThrottle` · `Web/WebConsoleHost` · `Cli/GrantedSources` · `Cli/OperationGateway` · `Hosts.Tests/PassphraseGateTests`, `Hosts.Tests/NoticeNamesTests`, `Application.Tests/NoticeStoreTests`, `Cli.Tests/NoticeNamesVerbTests`, `Web.Tests/RestoreGateTests`, `Web.DomTests/PassphraseGateDomTests`, `Web.DomTests/RestoreWizardDomTests`, `Web.Tests/ConsolePassphraseGateScriptTests`, `Api.Tests/ContractAdditiveFieldsTests` · [notes](#0089--the-names-behind-the-passphrase) |
| [0090](adr/0090-a-backups-hints-are-one-pack.md) | A backup's hints are one pack: a publication writes the source-identity hints of the versions it created as one object, type `0x11`, before its snapshot record, rather than one object a version, so they cost a request a backup rather than a request a file. After a catalogue rebuild a reader takes its device's packs once and asks the per-file hints older backups left only for a source key no pack names. NFR-PERF-008 is measured for the first time: no request grows with the number of files, and everything but the blob covers is within the budget. The covers are paid by [0092](adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md). A retention pass collects a pack once its snapshot is gone and no version it names is held (Amendment 1), and a per-file hint once its snapshot is gone and no snapshot still listed is answered by it (Amendment 2) | **Built** | `Repository.Format/Manifests/SourceIdentityPack` · `Domain/ObjectType` · `Repository.Packing/MetadataStoreKeys` · `Repository/ManifestBuilder` · `Repository/SnapshotPublication` · `Repository/SourceIdentityPackIndex` · `Repository/SourceIdentityLookup` · `Retention/IdentityPackCollector` (Amendment 1) · `Retention/IdentityHintCollector` (Amendment 2) · `Repository.Tests/UploadBudgetTests`, `Repository.Tests/HintPackTests`, `Repository.Tests/SourceIdentityPackCodecTests`, `Domain.Tests/ObjectTypeTests`, `Repository.Tests/BackedUpProgressTests`, `InterruptionTests/TreeSnapshotInterruptionTests`, `Retention.Tests/IdentityPackCollectionTests`, `Repository.Tests/IdentityPackWitnessTests`, `Retention.Tests/IdentityHintCollectionTests` · [notes](#0090--one-pack-a-backup) |
| [0091](adr/0091-an-s3-compatible-destination.md) | An S3-compatible destination: the `s3` kind is served by a provider over the platform's HTTP client with a request signer of its own, the one assembly allowed an HTTP client, every put a create and the shared contract suite passed against a store that speaks the API in process. The address is in the configuration (schema 9) and the access key in the service's state directory, owner-only, arriving only as an envelope sealed to the service for that destination and key id (contract 1.60) from the CLI's `destination-credentials` or the console's editor. A store is synced through the local path's copy and read back with the peer's random share, restored from by listing its prefix when staging is lost, drilled on a stated cadence, probed with one listing and trusted for the staging trim through its ledger; a direct-ship run leaves it behind for the sync after the run. Since Amendment 1 a store is swept on a cadence its operator states, as a peer is, what the sweep finds there is repaired by delete and put, and an archive is adopted from one into a staging set, direct-ship since [0196](adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it) Amendment 2. A directory bucket, which lists out of key order and cannot resume a listing after a key, is a defect of the address by its name ([Amendment 2](adr/0091-an-s3-compatible-destination.md#amendment-2-2026-12--a-directory-bucket-is-refused-by-name)) | **Built** | `Storage.S3/S3ObjectStore` · `Storage.S3/S3RequestSigner` · `Storage.S3/S3Location` · `Repository.Crypto/WriteOnlyProvisioning` · `Agent/DestinationCredentialStore` · `Agent/StoreComposition` · `Agent/FanOut` · `Agent/DestinationShipSink` · `Agent/DestinationProbe` · `Agent/RecoveryDrillJob` · `Agent/SetCopies` · `Agent/ReplicaSweepJob` · `Agent/ReplicaRepairer` · `Agent/Scheduler` · `Agent/ServiceCommandHandler.Adoption.cs` · `Application/DestinationConfiguration` · `Application/ClientConfiguration` · `Api/ContractVersion` · `Cli/CliApplication` · `Web/ConsoleRestoreGate` · `Web/WebConsoleHost` · `Storage.ContractTests/S3ObjectStoreContractTests`, `Storage.ContractTests/S3RequestSigningTests`, `Storage.ContractTests/S3ObjectStoreTests`, `Application.Tests/S3DestinationConfigurationTests`, `Repository.Tests/Crypto/AccessKeyEnvelopeTests`, `Hosts.Tests/S3DestinationTests`, `Hosts.Tests/S3AdoptionTests`, `Hosts.Tests/ObjectStoreDestinationTests`, `Hosts.Tests/ObjectStoreAdoptionTests`, `Hosts.Tests/DeepSweepCadenceTests`, `Hosts.Tests/ClientModeTests`, `Web.Tests/DestinationCredentialsCeremonyTests`, `Web.Tests/AdoptionCeremonyTests`, `Web.Tests/ConsoleServiceSettingsScriptTests`, `Web.DomTests/ConfigEditingDomTests`, `Api.Tests/KeyMaterialConfinementTests`, `ArchitectureTests/TelemetrySilenceTests` · [notes](#0091--a-bucket-as-a-destination) |
| [0092](adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md) | A backup names its blobs a batch at a time: a publication reserves blob numbers before it uses them, its write intent naming the first eight and one extension each later batch, doubling up to 64, durable before the first blob numbered from it is put; a blob it did not number, a resumed spool, is named alone. A Completed retirement accounts for every number the intent named, used or not (ADR-0022 §Decision 7, fifth case, since subsumed by its amended case 4), so a completed backup owes nothing and one that dies owes only what it reserved and did not upload. A compaction pass names its whole output in one extension. NFR-PERF-008 is met: 15–18 requests per GiB | **Built** | `Repository/BlobCounterReservation` · `Repository/ReservingIntentScope` · `Repository.Index/WriterSequence` · `Repository/SnapshotPublication` · `Repository/PublicationOrchestrator` · `Repository/CompactionPass` · `Repository.Tests/IntentReservationTests`, `Repository.Tests/UploadBudgetTests`, `InterruptionTests/CompactionInterruptionTests`, `InterruptionTests/StorePutSweepTests`, `InterruptionTests/TreeSnapshotInterruptionTests`, `InterruptionTests/ConcurrentUploadTests` · [notes](#0092--a-batch-at-a-time) |
| [0093](adr/0093-an-azure-blob-destination.md) | An Azure Blob destination: the `azure-blob` kind is served by a second provider over the platform's HTTP client with a Shared Key signer of its own, pinned to six vectors from the API's reference client library, and joins the first on the HTTP-client allowlist. Every put is a create carrying its body's MD5; a missing container is a fault, never an empty replica; and the shared contract suite passes under the account key and under a shared access signature. The address is in the configuration (schema 10): an account, a container, a prefix, and an endpoint only for an account the public service does not host. The credential is either of the two, sealed to the service for that destination under a purpose of its own and held where an access key is (contract 1.61), from the CLI's `destination-credentials` or the console's editor; a signature's expiry is read from the token, reported in the listing, refused when already past, and kept to with no request sent once it passes; from two weeks before it lapses a notice names it, and again once it has ([Amendment 1](adr/0093-an-azure-blob-destination.md#amendment-1-2026-10--a-signature-is-named-before-it-lapses)). An account with a hierarchical namespace, which lists out of key order and lists its folders as blobs, is refused by name before its first listing ([Amendment 2](adr/0093-an-azure-blob-destination.md#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name)). A container is served by every routine that serves a bucket, through one object-store check, and the host suites hold the two stores to one behaviour | **Built** | `Storage.AzureBlob/AzureBlobObjectStore` · `Storage.AzureBlob/AzureBlobRequestSigner` · `Storage.AzureBlob/AzureBlobLocation` · `Storage.AzureBlob/AzureBlobCredentials` · `Storage.Abstractions/IPrefixedObjectStore` · `Storage.Abstractions/StoreUnreachableException` · `Repository.Crypto/WriteOnlyProvisioning` · `Agent/DestinationCredentialStore` · `Agent/StoreComposition` · `Agent/SignatureLapseWatch` · `Agent/FanOut` · `Agent/DestinationShipSink` · `Agent/DestinationProbe` · `Agent/RecoveryDrillJob` · `Agent/SetCopies` · `Agent/ReplicaSweepJob` · `Agent/Scheduler` · `Agent/ServiceCommandHandler.DestinationCredentials.cs` · `Agent/ServiceCommandHandler.Adoption.cs` · `Application/DestinationConfiguration` · `Application/ClientConfiguration` · `Api/ContractVersion` · `Cli/CliApplication` · `Web/ConsoleRestoreGate` · `Web/WebConsoleHost` · `Storage.ContractTests/AzureBlobRequestSigningTests`, `Storage.ContractTests/AzureBlobObjectStoreContractTests`, `Storage.ContractTests/AzureBlobObjectStoreTests`, `Application.Tests/AzureBlobDestinationConfigurationTests`, `Repository.Tests/Crypto/AzureCredentialEnvelopeTests`, `Hosts.Tests/ObjectStoreDestinationTests`, `Hosts.Tests/AzureBlobDestinationTests`, `Hosts.Tests/ObjectStoreAdoptionTests`, `Hosts.Tests/AzureBlobAdoptionTests`, `Hosts.Tests/ClientModeTests`, `Hosts.Tests/DirectShipTests`, `Hosts.Tests/ConfigurationCommandTests`, `Web.Tests/DestinationCredentialsCeremonyTests`, `Web.Tests/AdoptionCeremonyTests`, `Web.DomTests/ConfigEditingDomTests`, `Api.Tests/ConfigurationContractTests`, `Api.Tests/KeyMaterialConfinementTests`, `ArchitectureTests/TelemetrySilenceTests`, `ArchitectureTests/DependencyRuleTests`, `ArchitectureTests/LoggingShapeTests` · [notes](#0093--a-container-as-a-destination) |
| [0094](adr/0094-a-deleted-file-stays-restorable.md) | A deleted file stays restorable for a declared time: a set's retention, and a destination's override, may declare `keep_deleted_days`, and the snapshot holding a deleted file's last version is kept, with the first snapshot without it, until that many days after the latter was captured. Whether a pair of neighbours lost a path is read from the sealed trees, a tree that will not read counting as lost; the answer is computed once a pass and handed to every plan that reads a policy. It only keeps more: beside no rule that expires anything it adds nothing, and a person's deletion wins. The duration is in the configuration (schema 11), recorded with the set's own policy as retention key 6, carried by contract 1.62 with null keeping what stands and zero clearing it, and taken by the console's set editor | **Built** | `Retention/RetentionPlanner` · `Retention/DeletedFileSurvey` · `Retention/RetentionRunner` · `Retention/DestinationConvergence` · `Retention/StagingMark` · `Application/DestinationConfiguration` · `Application/ClientConfiguration` · `Repository.Format/Manifests/PolicyManifest` · `Agent/RecordedRetentionMapping` · `Agent/ServiceCommandHandler.Adoption.cs` · `Agent/ServiceCommandHandler.Configuration.cs` · `Agent/DiagnosticBundle` · `Api/Results` · `Api/ContractVersion` · `Retention.Tests/DeletedFileHistoryTests`, `Retention.Tests/DeletedFileSurveyTests`, `Application.Tests/DeletedFileRetentionConfigurationTests`, `Repository.Tests/Format/ManifestCodecTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Api.Tests/ConfigurationContractTests`, `Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/DestinationAdoptionTests`, `Hosts.Tests/DiagnosticBundleTests`, `Web.DomTests/NewSetWizardDomTests` · [notes](#0094--a-deleted-file-kept-for-a-declared-time) |
| [0095](adr/0095-the-staging-archive-heals.md) | The staging archive is swept, and heals from its destinations — every blob a sweep reads is bound to its key, and a length that differs is the source copy's to prove. The staging archive's own sweep, its repairs, its report and contract 1.63's field are withdrawn by [ADR-0233 Amendment 14](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed) (contract 1.111): no set stages | **Built** | `Repository/VerifyEngine` · `Repository/ReplicaSweep` · `Repository/ReplicaRepair` · `Agent/ReplicaSweepJob` · `Repository.Tests/ReplicaSweepTests`, `Hosts.Tests/StagingArchiveUnsweptTests` · [notes](#0095--the-staging-archive-heals) |
| [0096](adr/0096-format-4-an-index-generation-per-delta.md) | Format 4: every index delta a format-4 writer publishes carries an index generation, one above the highest its writer had seen, and an entry ranks by it, so a relocation outranks what it relocates whichever writer published either; a gap ages per gap in index generations and is judged at 8; a repository is born at 4 and lists `index-generations` | **Built** | `Domain/FormatVersions`, `Domain/FormatLimits` · `Repository.Index/IndexDeltaCodec` (key 12) · `Repository.Index/WriterSequence`, `Repository.Index/IndexPublisher` · `Repository.Index/IndexLoader` · `Repository.Catalogue/Catalogue`, `Repository.Catalogue/CatalogueSchema` (schema 10) · `Repository/SnapshotPublication`, `Repository/PublicationOrchestrator`, `Repository/CompactionPass` · `Repository.Format/Descriptor/RepositoryDescriptorCodec` (feature 0x0004) · `Repository.Tests/Index/IndexGenerationTests`, `Repository.Tests/EndToEnd/IndexGenerationPublicationTests`, `Repository.Tests/CatalogueTests`, `Retention.Tests/CompactionCollectionTests`, `Hosts.Tests/CompactionRetentionTests`, `Hosts.Tests/FormatUpgradeTests`, `Hosts.Tests/CreatedFormatTests`, `Repository.ConformanceTests/FixtureRepositoryV4Tests` · [notes](#0096--format-4-ranks-an-entry-by-its-index-generation) |
| [0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md) | Format 5: a checkpoint carries the deltas it subsumes as their stored objects, verbatim, and nothing of its own, so a load reads each carried delta from the checkpoint and fetches only the rest; no watermark and no checkpoint entry is acted on; the service checkpoints a format-5 set after a committed backup once 64 deltas are uncovered; a repository is born at 5 and lists `delta-checkpoints` | **Built** | `Domain/FormatVersions`, `Domain/FormatLimits` · `Repository.Index/CheckpointCodec` (key 10) · `Repository.Index/IndexPublisher`, `Repository.Index/IndexCheckpointer` · `Repository.Index/IndexLoader` · `Repository.Packing/MetadataStoreKeys` · `Repository.Catalogue/Catalogue` · `Agent/BackupRunner`, `Agent/ArchiveHandle` · `Repository.Format/Descriptor/RepositoryDescriptorCodec` (feature 0x0005) · `Repository.Tests/Index/CheckpointBundleTests`, `Repository.Tests/Index/IndexCheckpointerTests`, `Repository.FuzzTests/RoundTripPropertyTests`, `Hosts.Tests/IndexCheckpointServiceTests`, `Hosts.Tests/CreatedFormatTests`, `Hosts.Tests/FormatUpgradeTests`, `Repository.ConformanceTests/FixtureRepositoryV5Tests` · what it carries is retired by [ADR-0098](adr/0098-a-store-retires-what-its-own-checkpoints-carry.md) · [notes](#0097--a-checkpoint-carries-its-deltas-and-a-load-reads-them-from-it) |
| [0098](adr/0098-a-store-retires-what-its-own-checkpoints-carry.md) | A store retires what its own checkpoints carry: a delta is deleted from a store only when a checkpoint there carries a copy that opens and is the object at its key, that checkpoint's writer has published there since, and the store lists strongly; checkpoints are never retired and no tombstone is written. A reader lists the deltas before the checkpoints and looks for one gone in a second listing of them. Staging or a metadata store retires after a backup's checkpoint while nothing else holds the set; a local path or object store retires in its sync, or in the direct-ship run that wrote it, only what the plane no longer lists; a copy survives a retirement it races; a peer retires under a person's grant, judged from its own copies (Amendment 1) | **Built** | `Repository.Index/DeltaRetirer` · `Repository.Index/IndexLoader` · `Repository.Index/IndexCheckpointer` · `Agent/BackupRunner` · `Agent/ArchiveHandle` · `Agent/FanOut` · `Agent/DestinationShipSink` · `Agent/ServiceRuntime` · `Agent/ServiceCommandHandler.Configuration.cs` · `Replication/StoreToStoreCopier` · `Repository.Tests/Index/DeltaRetirerTests`, `Repository.Tests/Index/RetiredDeltaLoadTests`, `Hosts.Tests/DeltaRetirementServiceTests`, `Hosts.Tests/ObjectStoreDestinationTests`, `Replication.Tests/CopierRetiredDeltaTests` · at a peer under a person's grant, judged from the peer's own copies and named in the signed drop list (`Agent/ReplicationInitiator`, `Hosts.Tests/PeerDeltaRetirementTests`, Amendment 1) · [notes](#0098--a-store-retires-what-its-own-checkpoints-carry) |
| [0099](adr/0099-a-folder-that-was-only-read-keeps-its-tree.md) | A folder that was only read keeps its tree: a folder whose tree would be the prior snapshot's but for its access time states the prior time and is the prior object, and one with anything else changed states the time it has now; the catalogue keeps each tree's access time at schema 11, written by every route that fills it | **Built** | `Repository/SnapshotPublication` · `Repository/ManifestBuilder` · `Repository.Catalogue/Catalogue`, `Repository.Catalogue/CatalogueSchema` · `Repository/CatalogueProjector` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/EndToEnd/FolderAccessTimeTests`, `Retention.Tests/CompactionCollectionTests` |
| [0100](adr/0100-a-peer-replaces-what-its-own-check-finds-damaged.md) | A peer replaces what its own check finds damaged: it takes a replacement for a blob only where its own copy fails the keyless locator check, with bytes of the copy's length that pass it and state the locator the copy states, over a repair session of its own served only for the owner; the source proves its copy first, from copies it reads without dialling a peer, and proves it again over retrieval where it landed, at once in the sweep and at each sync while damage is held | **Built** | `Repository.Packing/BlobLocatorCheck` · `Agent/RepairResponder`, `Agent/RemoteServiceListener` · `Protocol/PeerRepairMessages`, `Protocol/PeerSessionNegotiation`, `Protocol/PeerAuthenticator` · `Agent/PeerRepairClient`, `Agent/PeerRepairTarget`, `Repository/ReplicaRepair`, `Agent/ReplicaRepairer` · `Agent/ReplicaSweepJob`, `Agent/FanOut` · `Hosts.Tests/PeerRepairTests`, `Hosts.Tests/PeerDeepSweepTests`, `Repository.Tests/EndToEnd/BlobLocatorCheckTests`, `Repository.Tests/EndToEnd/ReplicaRepairTests`, `Protocol.Tests/RepairMessageTests` |
| [0101](adr/0101-a-restore-gives-a-symlink-its-own-metadata-back.md) | A restore gives a symlink its own metadata back, onto the link itself: its owner and group, its extended attributes, its times on Linux and macOS, and on macOS its permissions and creation time, each by a call that changes the link and never what it points at. On Linux a link's permissions land only where they are those every link there has, and a user-namespace attribute or ACL on a link is withheld and named. The plan counts links on the lines files and folders use | **Built** | `Domain/SymlinkMetadata` · `Restore/RestoreExecutor` · `Restore/RestoreMetadata` · `Repository.Tests/RestoreSymlinkMetadataTests`, `Domain.Tests/SymlinkMetadataTests`, `Repository.Tests/RestoreMetadataHonestyTests`, `Hosts.Tests/RestoreHonestyServiceTests`, `Cli.Tests/RestoreHonestyCommandTests` · [notes](#0101--a-links-own) |
| [0102](adr/0102-a-restore-gives-a-hard-link-group-back-as-one-file.md) | A restore gives a hard-link group back as one file: the first name of a group the run reaches lands as any file does, and each later name that agrees with it in content, length and every attribute but the access time is a link to that file, through the existing-file policy at its own destination. A name that does not agree, or that the target will not link, is restored as a file of its own and says why. Receipt schema 7 names the file a name shares, and the plan measures a group once | **Built** | `Domain/HardLinks` · `Repository.Format/Manifests/HardLinkGroups` · `Restore/RestoreExecutor` · `Restore/RestoreSpace` · `Restore/RestoreBlobSet` · `Repository.Tests/RestoreHardLinkTests`, `Domain.Tests/HardLinksTests`, `Repository.Tests/RestoreBreadthTests`, `Repository.Tests/RestoreMetadataHonestyTests` · [notes](#0102--one-file-every-name) |
| [0103](adr/0103-a-restore-plan-names-what-is-held-only-in-an-archival-tier.md) | A restore plan names what is held only in an archival tier: the store contract's metadata says when a store holds an object only in a tier that serves nothing until it is rehydrated, and a read of one is refused as archived; the S3-compatible provider reads it from the storage class, the Intelligent-Tiering archive status and the restore status, the Azure Blob provider from the access tier, and both declare the hazard. The plan passes over an archived copy for one that holds it readable and names what every copy holds archived, apart from the missing (contract 1.65), and the console's wizard lists them before a restore is armed | **Built** | `Storage.Abstractions/StoreResults.cs` · `Storage.Abstractions/StoreObjectArchivedException` · `Storage.S3/S3ObjectStore` · `Storage.AzureBlob/AzureBlobObjectStore` · `Restore/FirstHolderStore` · `Restore/RestoreBlobSet` · `Agent/ServiceCommandHandler` · `Api/Results` · `Api/ContractVersion` · `Repository.Tests/RestoreArchiveTests`, `Storage.ContractTests/S3ObjectStoreTests`, `Storage.ContractTests/AzureBlobObjectStoreTests`, `Hosts.Tests/ObjectStoreDestinationTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.DomTests/RestoreWizardDomTests` · [notes](#0103--held-but-cold) |
| [0104](adr/0104-a-replicas-readers-take-an-archived-object-as-archived.md) | A replica's readers take an archived object as archived: a sync's read-back counts a sample its store holds only in an archival tier neither proven nor failed, through the comparison and the sealed proof, and the deep sweep passes over such a blob, repairs nothing and closes its circuit past it. One notice for the pair, dated from when the readers first met one (ledger schema 11), says so until a circuit meets none, and a person's full read says how many it could not read | **Built** | `Replication/ReplicaVerifier` · `Repository/RepositoryReader` · `Repository/ReplicaSweep` · `Application/DestinationSyncStore` · `Agent/ArchivedReplicaNotice` · `Agent/FanOut` · `Agent/ReplicaSweepJob` · `Agent/ServiceCommandHandler` · `Replication.Tests/ReplicaVerifierTests`, `Repository.Tests/ArchivedBlobLoadTests`, `Repository.Tests/ReplicaSweepTests`, `Application.Tests/DestinationSyncStoreTests`, `Hosts.Tests/ObjectStoreDestinationTests` · [notes](#0104--cold-is-not-broken) |
| [0105](adr/0105-a-drill-takes-archived-content-as-a-stated-limit.md) | A drill takes archived content as a stated limit: at a store with an archival tier the drill plans each sampled file first, and one whose content the store holds only there is proved as far as that content, not read and not failed, under a limit saying how many; the drill says it in the pair's notice for archived objects, and a missing object still fails it, naming no file | **Built** | `Agent/RecoveryDrillJob` · `Agent/ArchivedReplicaNotice` · `Hosts.Tests/ObjectStoreDestinationTests`, `Hosts.Tests/RecoveryDrillTests` · [notes](#0105--a-limit-not-a-failure) |
| [0106](adr/0106-a-closed-circuit-says-what-it-did-not-read.md) | A closed circuit says what it did not read: the ledger (schema 12) keeps how many blobs the circuit that last closed passed over held only in an archival tier, contract 1.66 carries it as `circuit_archived`, the CLI prints `sweep:partial@` for such a circuit, and the console says how many it did not read rather than every stored object | **Built** | `Application/DestinationSyncStore` · `Agent/ServiceCommandHandler` · `Cli/CliApplication` · `Application.Tests/DestinationSyncStoreTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Cli.Tests/StatusSweepTokenTests`, `Web.Tests/ConsoleDestinationCardTests`, `Web.DomTests/ConsoleViewsDomTests`, `Hosts.Tests/ObjectStoreDestinationTests` · [notes](#0106--closed-is-not-whole) |
| [0107](adr/0107-the-command-line-plans-a-restore-on-its-own.md) | The command line plans a restore on its own: `restore --plan` prints the plan for the run `restore` would make, through the service or in direct mode alike, restores nothing, and exits non-zero unless that run would restore every file and fit; a plan is still not exported to a file, and a restore is not resumed | **Built** | `Cli/CliApplication` · `Cli/OperationGateway` · `Cli/RestorePlanReport` · `Restore/RestorePlanFigures` · `Cli.Tests/RestorePlanCommandTests`, `Cli.Tests/GatewayRestoreReportTests`, `Hosts.Tests/ClientModeTests`, `Repository.Tests/RestorePlanTests`, `Repository.Tests/RestoreMetadataHonestyTests` · [notes](#0107--a-plan-from-the-shell) |
| [0108](adr/0108-a-restores-plan-can-be-kept-in-a-file.md) | A restore's plan can be kept in a file: `restore --export <file>` keeps the plan as JSON, in the contract's own words beside the run it was made for, implies `--plan` so nothing is restored, and refuses a file already there; a kept plan is not run | **Built** | `Cli/CliApplication` · `Cli/RestorePlanExport` · `Cli/RestorePlanReport` · `Cli.Tests/RestorePlanCommandTests`, `Cli.Tests/GatewayRestoreReportTests` · [notes](#0108--a-plan-kept) |
| [0109](adr/0109-a-restore-cut-short-is-resumed.md) | A restore cut short is resumed: `restore --resume` leaves each file already holding the snapshot's content, by length and whole-file hash, as it stands, reads none of its content, applies its metadata again and lands the rest, measured for what is left; through the service it continues the run it names in that run's folder (contract 1.67), and the receipt (schema 8) says what was found in place | **Built** | `Restore/RestoreExecutor` · `Restore/RestoreSpace` · `Agent/ServiceCommandHandler` · `Cli/CliApplication` · `Repository.Tests/RestoreResumeTests`, `Repository.Tests/RestoreSpaceTests`, `Cli.Tests/RestoreResumeCommandTests`, `Cli.Tests/GatewayRestoreReportTests`, `Hosts.Tests/RestoreResumeServiceTests`, `Hosts.Tests/ClientModeTests`, `Api.Tests/ConfigurationContractTests` · [notes](#0109--a-restore-resumed) |
| [0110](adr/0110-the-console-resumes-a-restore-cut-short.md) | The console resumes a restore cut short: a restore's result names the run a resume of it gives (contract 1.68), the wizard offers to restore what is left of a run that failed or was stopped, as it was confirmed and naming that run, and says what was found in place; the command line says how to resume such a run | **Built** | `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `Web.DomTests/RestoreWizardDomTests`, `Web.Tests/ConsoleRestoreResultScriptTests`, `Hosts.Tests/RestoreResumeServiceTests`, `Cli.Tests/GatewayRestoreReportTests`, `Api.Tests/ConfigurationContractTests` · [notes](#0110--a-restore-resumed-from-the-console) |
| [0111](adr/0111-a-cloud-destination-says-what-its-store-was-asked.md) | A cloud destination says what its store was asked: each network store tells an observer of every request it sends, once an attempt, with its bytes; the service counts them by destination and by UTC day; and the destination's status row says what its store was asked over the thirty days ending today, and when counting began where that falls inside them (contract 1.69), on the command line and the console | **Built** | `Storage.Abstractions/IStoreRequestObserver` · `Storage.S3/S3ObjectStore`, `Storage.AzureBlob/AzureBlobObjectStore` · `Application/StoreRequestLedger` · `Agent/StoreComposition`, `Agent/ServiceCommandHandler` · `Cli/CliApplication` · `Storage.ContractTests/StoreRequestObserverTests`, `Application.Tests/StoreRequestLedgerTests`, `Hosts.Tests/ObjectStoreDestinationTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Cli.Tests/StatusRequestsLineTests`, `Web.DomTests/DestinationRequestsDomTests` · [notes](#0111--what-a-cloud-destinations-store-was-asked) |
| [0112](adr/0112-a-store-that-archives-a-replicas-metadata-restores-nothing.md) | A store that archives a replica's metadata restores nothing: each sync to an object store asks after the replica's format with a head, the sync's read-back and the deep sweep tell an archived metadata blob from a data blob, the ledger keeps the first object met until it is served again (schema 13), and a notice and the status row say nothing restores from the destination until it is rehydrated and that only data blobs may be held archived (contract 1.70), on the command line and the console | **Built** | `Agent/FanOut`, `Agent/ReplicaSweepJob`, `Agent/ArchivedMetadataNotice`, `Agent/ServiceCommandHandler` · `Application/DestinationSyncStore` · `Cli/CliApplication` · `Hosts.Tests/ObjectStoreDestinationTests`, `Application.Tests/DestinationSyncStoreTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Cli.Tests/StatusArchivedMetadataLineTests`, `Web.DomTests/ArchivedMetadataDomTests` · [notes](#0112--a-replicas-metadata-held-archived) |
| [0113](adr/0113-the-console-keeps-a-restores-plan.md) | The console keeps a restore's plan: the file's shape moves into the contract's assembly at version 2, which keeps version 1's fields and adds the run as asked, and both clients write it; the console's endpoint asks the service for the plan the wizard sends and gives back the file, and the wizard offers to keep a plan while one is on screen | **Built** | `Api/RestorePlanFile` · `Cli/RestorePlanExport` · `Web/WebConsoleHost` · `Api.Tests/RestorePlanFileTests`, `Web.Tests/ConsoleRestorePlanFileTests`, `Web.DomTests/RestoreWizardDomTests`, `Cli.Tests/RestorePlanCommandTests` · [notes](#0113--a-restores-plan-kept-from-the-console) |
| [0114](adr/0114-a-kept-plan-is-run-as-it-was-approved.md) | A kept plan is run as it was approved: `restore --as-planned <file>` reads the kept plan back, holds it to the run asked before anything is asked, plans again through either gateway, and runs only where the files, what is missing, what is held archived and the conflicts are what it said; otherwise it names each change and writes nothing | **Built** | `Api/RestorePlanFile` · `Cli/CliApplication`, `Cli/RestorePlanReport` · `Cli.Tests/RestoreAsPlannedCommandTests`, `Cli.Tests/GatewayRestoreReportTests`, `Api.Tests/RestorePlanFileTests` · the copies its run reads from are held too ([Amendment 1](adr/0114-a-kept-plan-is-run-as-it-was-approved.md#amendment-1-2026-12--a-kept-plan-is-held-to-the-copies-its-run-reads-from); `Web.Tests/ConsoleKeptPlanTests`) · [notes](#0114--a-kept-plan-run-as-approved) |
| [0115](adr/0115-a-restore-cut-short-is-named-and-resumed-by-its-name-alone.md) | A restore cut short is named, and resumed by its name alone: the service names each restore run in `restore-runs.json` before it writes and keeps it until a run of it finishes, says each one left unfinished, at start too, lists them without the backup's file names, resumes one as it was asked by its name alone, and lets one go (contract 1.71, `restore-resume`); a drill's sampled restores are under way while they run but never on record, noticed, kept as receipts or left with parts (Amendment 1) | **Built** | `Application/RestoreRunJournal` · `Agent/ServiceCommandHandler`, `Agent/UnfinishedRestoreNotice`, `Agent/ServiceRuntime`, `Agent/RecoveryDrillJob` · `Cli/CliApplication`, `Cli/OperationGateway` · `Application.Tests/RestoreRunJournalTests`, `Hosts.Tests/RestoreUnfinishedServiceTests`, `Hosts.Tests/DrillRestoresOffTheRecordTests`, `Hosts.Tests/ClientModeTests`, `Cli.Tests/RestoreResumeVerbTests`, `Api.Tests/ConfigurationContractTests` · [notes](#0115--a-restore-cut-short-named-and-resumed-by-name) |
| [0116](adr/0116-the-console-resumes-a-restore-it-did-not-see-end.md) | The console resumes a restore it did not see end: the snapshots page lists the restores left unfinished without their files, the list and each run's notice offer to restore what is left, the wizard's resume mode unlocks the passphrase and opens a source of the run's own set before the service resumes the run by its name, and a run can be let go | **Built** | the console script of `FallbackPlan.Web` · `Web.DomTests/RestoreUnfinishedDomTests` · [notes](#0116--the-console-resumes-a-restore-it-did-not-see-end) |
| [0117](adr/0117-the-command-line-asks-a-restore-as-the-console-does.md) | The command line asks a restore as the console does: `restore` takes several paths, `--target`, `--existing` and `--in-place`, asks the service the run and its plan in that shape, restores and plans several paths under the policy in direct mode while refusing the original location there, keeps the plan of the run as asked, and holds `--as-planned` to every field, so a plan the console kept runs from the command line | **Built** | `Cli/CliApplication`, `Cli/OperationGateway`, `Cli/RestorePlanExport` · `Cli.Tests/RestoreShapeCommandTests`, `Cli.Tests/RestoreAsPlannedCommandTests`, `Cli.Tests/GatewayRestoreReportTests`, `Hosts.Tests/ClientModeTests` · [notes](#0117--the-command-line-asks-a-restore-as-the-console-does) |
| [0118](adr/0118-the-console-runs-a-kept-plan-as-it-was-approved.md) | The console runs a kept plan as it was approved: the console process reads the file with the command line's reader, plans the kept run again through a source of the plan's own set, holds it to the kept plan with the comparison both clients now share, and runs it as kept only where nothing changed; otherwise it names each change and runs nothing | **Built** | `Api/RestorePlanFile` · `Web/WebConsoleHost` · `Cli/RestorePlanReport` · `Api.Tests/RestorePlanFileTests`, `Web.Tests/ConsoleKeptPlanTests`, `Web.DomTests/RestoreKeptPlanDomTests` · [notes](#0118--the-console-runs-a-kept-plan-as-it-was-approved) |
| [0119](adr/0119-direct-mode-restores-to-the-original-location.md) | Direct mode restores to the original location: the mapping of a plan onto a set's roots, and the merge of their receipts, move into the restore library for the service and direct mode alike, and direct mode plans, measures and restores each root's slice in place from the set the state directory configures, refusing a snapshot of no configured set and a label no root carries | **Built** | `Restore/RestoreOriginalLocation` · `Cli/OperationGateway`, `Cli/RestorePlanReport` · `Agent/ServiceCommandHandler` · `Repository.Tests/RestoreOriginalLocationTests`, `Cli.Tests/RestoreOriginalDirectTests`, `Cli.Tests/GatewayRestoreReportTests` · [notes](#0119--direct-mode-restores-to-the-original-location) |
| [0120](adr/0120-a-resume-is-planned.md) | A resume is planned: measured where its run landed, by length as the resume is, and saying how many files the run already landed; `restore --resume --plan` plans the run asked, through the service or in direct mode, and `restore-resume <run> --plan` plans a run left unfinished by its name alone, restoring nothing; a plan of a resume is not kept (contract 1.72) | **Built** | `Restore/RestoreSpace` · `Agent/ServiceCommandHandler` · `Cli/CliApplication`, `Cli/OperationGateway`, `Cli/RestorePlanReport` · `FallbackPlan.Api` · `Repository.Tests/RestoreSpaceTests`, `Hosts.Tests/RestoreUnfinishedServiceTests`, `Cli.Tests/RestoreResumeCommandTests`, `Cli.Tests/GatewayRestoreReportTests`, `Cli.Tests/RestoreResumeVerbTests`, `Api.Tests/ConfigurationContractTests` · [notes](#0120--a-resume-is-planned) |
| [0121](adr/0121-the-console-plans-a-resume.md) | The console plans a resume: the wizard's resume mode plans the run by its name alone once its source is open, shows the plan as a restore's plan is shown with how many files the run already landed, arms a resume that will not fit only when the person says to go on, and offers it as before where the service cannot plan it | **Built** | the console script of `FallbackPlan.Web` · `Web.DomTests/RestoreUnfinishedDomTests` · [notes](#0121--the-console-plans-a-resume) |
| [0122](adr/0122-direct-mode-keeps-a-restores-receipt.md) | Direct mode keeps a restore's receipt: the receipt keeps itself as its run's own file under a state directory's receipts, written whole; the service keeps its receipts through it, and direct mode keeps each run's receipt there too and says where, while a run refused before it begins and a plan keep none | **Built** | `Restore/RestoreExecutor` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway`, `Cli/CliSession` · `Repository.Tests/RestoreReceiptKeptTests`, `Cli.Tests/RestoreReceiptDirectTests`, `Cli.Tests/RestoreOriginalDirectTests` · [notes](#0122--direct-mode-keeps-a-restores-receipt) |
| [0123](adr/0123-the-console-plans-the-resume-a-result-offers.md) | The console plans the resume a result offers: restoring what is left of a failed or stopped run is planned by the run's name first, shown as a resume's plan is shown, and asked only from beneath the plan, armed only on the person's say where it will not fit, and offered as before where the service cannot plan it | **Built** | the console script of `FallbackPlan.Web` · `Web.DomTests/RestoreWizardDomTests`, `Web.DomTests/RestoreUnfinishedDomTests` · [notes](#0123--the-console-plans-the-resume-a-result-offers) |
| [0124](adr/0124-a-kept-restore-receipt-is-read-back.md) | A kept restore receipt is read back: the receipts a state directory keeps, the service's or direct mode's, are read newest first, each under its run, a file that does not read said to and what is not a run's passed over; `restore-receipts` lists each run with what became of its files and where it wrote them, or prints one run's receipt whole | **Built** | `Restore/RestoreExecutor` · `Agent/ServiceCommandHandler` · `Cli/CliApplication`, `Cli/RestoreReceiptReport` · `Repository.Tests/RestoreReceiptReadBackTests`, `Cli.Tests/RestoreReceiptsVerbTests`, `Hosts.Tests/RestoreReceiptsServiceTests` · [notes](#0124--a-kept-restore-receipt-is-read-back) |
| [0125](adr/0125-the-service-lists-the-restore-receipts-it-keeps.md) | The service lists the restore receipts it keeps: `list_restore_receipts` answers each, newest first under a limit with how many are kept, as its outcome, when it ended, what became of its files and where it wrote them, never the paths, which are the backup's file names; the console shows them in the Maintenance view, and a service before the listing is an empty card (contract 1.73) | **Built** | `Agent/ServiceCommandHandler` · `FallbackPlan.Api` · the console script of `FallbackPlan.Web` · `Api.Tests/ConfigurationContractTests`, `Hosts.Tests/RestoreReceiptsServiceTests`, `Web.Tests/ConsoleRestoreReceiptsScriptTests`, `Web.DomTests/RestoreReceiptsDomTests` · [notes](#0125--the-service-lists-the-restore-receipts-it-keeps) |
| [0126](adr/0126-a-restore-receipt-names-the-set-it-restored.md) | A restore receipt names the set it restored: at schema 9 the receipt names the set whose snapshot its run restored, where the run knew it, through the service and in direct mode, and names none where it knew none; `restore-receipts`, the service's listing and the console say it (contract 1.74) | **Built** | `Restore/RestoreExecutor` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway`, `Cli/RestoreReceiptReport` · `FallbackPlan.Api` · the console script of `FallbackPlan.Web` · `Repository.Tests/RestoreReceiptKeptTests`, `Cli.Tests/RestoreOriginalDirectTests`, `Cli.Tests/RestoreReceiptDirectTests`, `Hosts.Tests/RestoreReceiptsServiceTests` · [notes](#0126--a-restore-receipt-names-the-set-it-restored) |
| [0127](adr/0127-what-a-restore-did-not-restore-is-shown-through-the-passphrase.md) | What a restore did not restore is shown through the passphrase: at schema 10 a receipt records its set's identity, and `get_restore_receipt` answers the files its run failed, skipped or degraded, under a limit with a count of the rest, only through a source of that set unlocked by the session that asks; the console shows them behind the passphrase and closes the source after (contract 1.75) | **Built** | `Restore/RestoreExecutor` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `FallbackPlan.Api` · the console script of `FallbackPlan.Web` · `Repository.Tests/RestoreReceiptKeptTests`, `Hosts.Tests/RestoreReceiptFilesServiceTests`, `Cli.Tests/RestoreOriginalDirectTests`, `Api.Tests/ConfigurationContractTests`, `Web.Tests/ConsoleRestoreReceiptsScriptTests`, `Web.DomTests/RestoreReceiptsDomTests` · [notes](#0127--what-a-restore-did-not-restore-is-shown-through-the-passphrase) |
| [0128](adr/0128-the-command-line-asks-a-paired-service-for-its-restore-receipts.md) | The command line asks a paired service for its restore receipts: `restore-receipts --connect` lists the receipts the service keeps as a state directory's are listed, naming no file, and with `--run` the files that run did not restore, through a source of the set its receipt records that `--passphrase-env` unlocks, closed after; `--state` then names the console's own state | **Built** | `Cli/CliApplication` · `Cli/RestoreReceiptReport` · `Hosts.Tests/RestoreReceiptsRemoteTests`, `Cli.Tests/RestoreReceiptsVerbTests` · [notes](#0128--the-command-line-asks-a-paired-service-for-its-restore-receipts) |
| [0129](adr/0129-a-restore-cut-short-resumes-within-a-file.md) | A restore cut short resumes within a file: a file is assembled in a part named by its whole-file hash and kept unless it lands or its assembly is refused; a resume takes the part up as far as each segment proves against its object identifier and each hole reads as zeroes, and reads only the rest; through the service each run keeps its parts under its name, carried to a resume's, and let go when the run finishes or is let go, or at start for a run no longer on record; a file of one segment has no part and is assembled where it lands (Amendment 1) | **Built** | `Repository/RestoreEngine` · `Repository/RepositoryReader` · `Restore/RestoreExecutor` · `Agent/RestoreParts` · `Agent/ServiceCommandHandler` · `Agent/ServiceRuntime` · `Repository.Tests/RestoreWithinAFileTests`, `Hosts.Tests/RestoreUnfinishedServiceTests` · [notes](#0129--a-restore-cut-short-resumes-within-a-file) |
| [0130](adr/0130-a-restore-says-which-files-it-resumed-within.md) | A restore says which files it resumed within: the receipt, at schema 11, gives each file a resume wrote from its part `resumed_at`, how many of its bytes were taken up, and the result counts those files as `resumed_within` (contract 1.76), which `restore`, `restore-resume` and the console's result say | **Built** | `Repository/RestoreEngine` · `Restore/RestoreExecutor` · `Api/Results` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `Repository.Tests/RestoreWithinAFileTests`, `Hosts.Tests/RestoreUnfinishedServiceTests`, `Api.Tests/ConfigurationContractTests`, `Web.Tests/ConsoleRestoreResultScriptTests`, `Web.DomTests/RestoreWizardDomTests` · [notes](#0130--a-restore-says-which-files-it-resumed-within) |
| [0131](adr/0131-the-service-measures-a-restores-working-space-where-its-parts-are-kept.md) | The service measures a restore's working space where its parts are kept: its probe of room names the folder its runs keep their parts in as the working directory, so a plan and a run measure the room for the largest file on the state directory's volume; direct mode measures the temporary folder its engine spools in | **Built** | `Agent/ServiceRuntime` · `Hosts.Tests/RestoreHonestyServiceTests` · [notes](#0131--the-service-measures-a-restores-working-space-where-its-parts-are-kept) |
| [0132](adr/0132-a-resumes-plan-counts-only-what-it-still-reads.md) | A resume's plan counts only what it still reads: nothing of a file its run landed at its length but the manifest, and through the service nothing a part its run kept proves, proved by the rule a resume takes a part up by, now shared by the engine and the plan; what is held is still probed for what is missing or archived | **Built** | `Restore/RestoreBlobSet` · `Repository/RestorePart` · `Repository/RestoreEngine` · `Restore/RestoreSpace` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `Repository.Tests/RestoreWithinAFileTests`, `Hosts.Tests/RestoreUnfinishedServiceTests`, `Cli.Tests/RestoreResumeCommandTests`, `Cli.Tests/RestoreOriginalDirectTests` · [notes](#0132--a-resumes-plan-counts-only-what-it-still-reads) |
| [0133](adr/0133-a-run-left-unfinished-says-what-its-parts-hold.md) | A run left unfinished says what its parts hold: each run the service lists gains `held`, the bytes the parts it kept hold under the state directory, summed from its folder as the list is asked for (contract 1.77); `restore-resume` and the console's list say it | **Built** | `Agent/RestoreParts` · `Agent/ServiceCommandHandler` · `Api/Results` · `Cli/OperationGateway` · `Hosts.Tests/RestoreUnfinishedServiceTests`, `Api.Tests/ConfigurationContractTests`, `Cli.Tests/RestoreResumeVerbTests`, `Web.DomTests/RestoreUnfinishedDomTests` · [notes](#0133--a-run-left-unfinished-says-what-its-parts-hold) |
| [0134](adr/0134-the-kept-receipts-say-which-files-were-resumed-within.md) | The kept receipts say which files were resumed within: each receipt the listing names counts its run's files resumed within among those restored, beside those found in place, from a state directory, through the service as `resumed_within` (contract 1.78), and in the console | **Built** | `Agent/ServiceCommandHandler` · `Api/Results` · `Cli/RestoreReceiptReport` · `Cli.Tests/RestoreReceiptsVerbTests`, `Hosts.Tests/RestoreUnfinishedServiceTests`, `Api.Tests/ConfigurationContractTests`, `Web.DomTests/RestoreReceiptsDomTests` · [notes](#0134--the-kept-receipts-say-which-files-were-resumed-within) |
| [0135](adr/0135-direct-mode-resumes-within-a-file.md) | Direct mode resumes within a file: a run keeps its parts under the state directory by where it lands, apart from the service's, a resume there takes them up and says how many files it resumed within, and a run there that finishes lets them go; its plan of a resume reads nothing they prove, and its working space is measured where they are kept | **Built** | `Cli/DirectRestoreParts` · `Cli/OperationGateway` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0135--direct-mode-resumes-within-a-file) |
| [0136](adr/0136-a-resumes-working-space-credits-what-its-parts-hold.md) | A resume's working space credits what its parts hold: it needs only what they do not yet hold of each file, proved as the resume takes them up, through the service and in direct mode, for a plan and a run; the folder a file lands in still needs all of it | **Built** | `Restore/RestoreSpace` · `Restore/RestoreBlobSet` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `Repository.Tests/RestoreWithinAFileTests` · `Hosts.Tests/RestoreUnfinishedServiceTests` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0136--a-resumes-working-space-credits-what-its-parts-hold) |
| [0137](adr/0137-a-run-in-direct-mode-left-unfinished-says-how-to-resume-it.md) | A run in direct mode left unfinished says how to resume it: to run it again with --resume, and how many bytes of the backup its destination's parts keep under the state directory, and where | **Built** | `Cli/DirectRestoreParts` · `Cli/OperationGateway` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0137--a-run-in-direct-mode-left-unfinished-says-how-to-resume-it) |
| [0138](adr/0138-the-working-space-is-said-as-room-to-assemble-files-one-at-a-time.md) | The working space is said as room to assemble files one at a time: the refusal, the command line's plan and the console say so, since a resume's need is the most that remains of any one file | **Built** | `Restore/RestoreSpace` · `Cli/RestorePlanReport` · `Repository.Tests/RestoreSpaceTests` · `Cli.Tests/RestoreWithinAFileDirectTests` · `Web.DomTests/RestoreWizardDomTests` · [notes](#0138--the-working-space-is-said-as-room-to-assemble-files-one-at-a-time) |
| [0139](adr/0139-a-kept-restore-receipt-is-let-go.md) | A kept restore receipt is let go: restore-receipts with --run and --forget removes that run's receipt from the state directory and every other run's stays; what is refused removes nothing | **Built** | `Restore/RestoreExecutor` · `Cli/RestoreReceiptReport` · `Repository.Tests/RestoreReceiptReadBackTests` · `Cli.Tests/RestoreReceiptsVerbTests` · [notes](#0139--a-kept-restore-receipt-is-let-go) |
| [0140](adr/0140-the-service-lets-a-kept-restore-receipt-go.md) | The service lets a kept restore receipt go: forget_restore_receipt at contract 1.79 lets one run's receipt go by its name, asked by restore-receipts with --connect and offered by the console once a person confirms | **Built** | `Agent/ServiceCommandHandler` · `Cli/RestoreReceiptReport` · `Api.Tests/ConfigurationContractTests` · `Hosts.Tests/RestoreReceiptsServiceTests` · `Cli.Tests/RestoreReceiptsVerbTests` · `Web.DomTests/RestoreReceiptsDomTests` · [notes](#0140--the-service-lets-a-kept-restore-receipt-go) |
| [0141](adr/0141-the-kept-restore-receipts-are-listed-as-json.md) | The kept restore receipts are listed as JSON: restore-receipts with --json writes each receipt as the service describes it, and how many are kept, from a state directory or a paired service alike | **Built** | `Cli/RestoreReceiptReport` · `Cli.Tests/RestoreReceiptsVerbTests` · `Hosts.Tests/RestoreReceiptsServiceTests` · [notes](#0141--the-kept-restore-receipts-are-listed-as-json) |
| [0142](adr/0142-the-parts-a-restore-in-direct-mode-keeps-are-listed-and-let-go.md) | The parts a restore in direct mode keeps are listed and let go: each run says beside its parts what it restores and where, restore-parts lists every destination left unfinished with what its parts hold, and --forget lets one go by its folder's name | **Built** | `Cli/DirectRestoreParts` · `Cli/DirectRestorePartsReport` · `Cli/OperationGateway` · `Cli.Tests/RestoreWithinAFileDirectTests` · `Cli.Tests/RestoreOriginalDirectTests` · [notes](#0142--the-parts-a-restore-in-direct-mode-keeps-are-listed-and-let-go) |
| [0143](adr/0143-a-destination-takes-one-restore-in-direct-mode-at-a-time.md) | A destination takes one restore in direct mode at a time: a run holds its folder of parts while it runs, a second run there is refused, and restore-parts says a run is under way there and lets none of its parts go | **Built** | `Cli/DirectRestoreParts` · `Cli/DirectRestorePartsReport` · `Cli/OperationGateway` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0143--a-destination-takes-one-restore-in-direct-mode-at-a-time) |
| [0144](adr/0144-the-catalogue-names-a-locations-blob-and-writer-by-number.md) | The catalogue names a location's blob and writer by number: schema 12 states each sixteen-byte id once, in a table of its own, and reads it back through a view, so the locations plane falls from 1 137 B/version to 662 | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/Catalogue/CatalogueSizeTests` · `Repository.Tests/CatalogueTests` · [notes](#0144--the-catalogue-names-a-locations-blob-and-writer-by-number) |
| [0145](adr/0145-the-catalogue-keeps-no-map-from-content-to-object.md) | The catalogue keeps no map from content to object: schema 13 drops segment_dedup, which publication wrote and nothing read, so the catalogue falls from 2 001 B/version to 1 607 | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository/SnapshotPublication` · `Repository.Tests/EndToEnd/StaleCatalogueTests` · `Repository.Tests/Catalogue/CatalogueSizeTests` · [notes](#0145--the-catalogue-keeps-no-map-from-content-to-object) |
| [0146](adr/0146-the-catalogue-folds-a-paths-case-when-asked-not-when-stored.md) | The catalogue folds a path's case when asked, not when stored: schema 14 keeps no fold of a tree entry's path and no index on one, and a lookup that folds walks the path through the parent index, so tree_entries falls from 613 B/version to 379 | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/CatalogueTests` · `Repository.Tests/Catalogue/CatalogueSizeTests` · [notes](#0146--the-catalogue-folds-a-paths-case-when-asked-not-when-stored) |
| [0147](adr/0147-a-file-versions-catalogue-row-keeps-only-what-is-asked-of-it.md) | A file version's catalogue row keeps only what is asked of it: schema 15 keeps no name, kind, whole-file hash, parent version or segment count, and no index on the hash, so file_versions falls from 345 B/version to 155 | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/Catalogue/CatalogueSizeTests` · [notes](#0147--a-file-versions-catalogue-row-keeps-only-what-is-asked-of-it) |
| [0148](adr/0148-a-tree-entry-is-keyed-by-its-folder-and-name.md) | A tree entry is keyed by its folder and name: schema 16 keeps no path and no covering parent index, and a snapshot's leaves are sorted into path order, so tree_entries falls from 378 B/version to 138 and the floor, at 395, is inside the budget | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/CatalogueTests` · `Repository.Tests/Catalogue/CatalogueSizeTests` · [notes](#0148--a-tree-entry-is-keyed-by-its-folder-and-name) |
| [0149](adr/0149-the-single-file-restore-writes-back-a-files-metadata-by-the-executors-rule.md) | The single-file restore writes back a file's metadata by the executor's rule: the writer, its rules, the account a restore runs as and the captured map move into Domain, the executor writes through it, and `restore-file` writes a file's metadata back once its content has verified and names what did not land | **Built** | `Domain/MetadataWriter` · `Domain/MetadataRules` · `Domain/MetadataTarget` · `Restore/RestoreExecutor` · `Cli/CliApplication` · `Cli.Tests/InspectionCommandTests` · `ArchitectureTests/DependencyRuleTests` · [notes](#0149--the-single-file-restore-writes-back-a-files-metadata) |
| [0150](adr/0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md) | The recovery tool gives what it restores its metadata back by the executor's rule: each file once it has landed and each folder it made last, deepest first and never through a link, through the shared writer; a folder already in the output and the output itself keep their own, and what did not land is counted by attribute on the terminal and in the bundle; it names the entries that did not get an attribute back ([Amendment 1](adr/0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md#amendment-1-2026-12--the-tool-names-the-entries-that-did-not-get-an-attribute-back)) | **Built** | `Recovery/RecoverySession` · `Recovery/RecoveryHost` · `Recovery/RecoveryBundle` · `Domain/MetadataWriter` · `Repository.Tests/RecoveryMetadataTests` · `Hosts.Tests/RecoveryHostTests` · `Hosts.Tests/RecoveryBundleTests` · `ArchitectureTests/DependencyRuleTests` · [notes](#0150--the-recovery-tool-writes-back-metadata) |
| [0151](adr/0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md) | The catalogue keeps a folder's entries once, under its tree: schema 17 keys an entry by the folder's head tree and its name, a path is followed from the snapshot's root, a snapshot's folders are recorded together after its row, and forgetting snapshots lets go of what none of the rest reaches, so a set where a tenth of the files change per snapshot costs 930 B/version, not 2 005; since [Amendment 1](adr/0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md#amendment-1-2026-12--a-projection-reads-a-folder-several-snapshots-hold-once) a rebuild's projection reads a folder several snapshots hold once a pass | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository/SnapshotPublication` · `Repository/CatalogueProjector` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/CatalogueTests` · `Repository.Tests/Catalogue/CatalogueSizeTests` · `TestSupport/CatalogueTrees` · [notes](#0151--the-catalogue-keeps-a-folders-entries-once) |
| [0152](adr/0152-the-recovery-tool-keeps-every-path-inside-its-output-by-the-executors-rule.md) | The recovery tool keeps every path inside its output by the executor's rule: the rule moves into Domain unchanged, the executor and the tool resolve every path through it, so a link the output holds is written through by nothing, and a file's spool is made new rather than opened, by the executor too since Amendment 1; a displaced file is placed under the output's root (Amendment 2), and so is a quarantined run's folder, a link there leading out refusing the run (Amendment 3); an entry a snapshot names at a file's spool is the plan's conflict, and neither writer restores it (Amendment 4) | **Built** | `Domain/RestorePaths` · `Restore/RestoreExecutor` · `Restore/RestorePlan` · `Recovery/RecoverySession` · `Domain.Tests/RestoreSpoolTests` · `Repository.Tests/EndToEnd/RecoveryContainmentTests` · `Repository.Tests/EndToEnd/RestoreSpoolContainmentTests` · `Repository.Tests/EndToEnd/RestoreDisplacedContainmentTests` · `Repository.Tests/EndToEnd/RestoreQuarantineContainmentTests` · `ArchitectureTests/DependencyRuleTests` · [notes](#0152--the-recovery-tool-keeps-every-path-inside-its-output) |
| [0153](adr/0153-a-folders-access-time-goes-with-the-last-snapshot-that-reaches-its-tree.md) | A folder's access time goes with the last snapshot that reaches its tree: forgetting snapshots lets go of every access time none of the rest reaches, in the transaction that lets go of their folders, and every writer records a snapshot's times after its folders | **Built** | `Repository.Catalogue/Catalogue` · `Repository/SnapshotPublication` · `Repository/CatalogueProjector` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/CatalogueTests` · `Repository.Tests/EndToEnd/FolderAccessTimeTests` · [notes](#0153--a-folders-access-time-goes-with-the-last-snapshot-reaching-it) |
| [0154](adr/0154-the-single-file-restore-knows-who-captured-the-snapshot-it-names.md) | The single-file restore knows who captured the snapshot it names: `restore-file` given a snapshot compares the device it names with this installation's own, and gives back an ACL that names accounts by number where they agree | **Built** | `Cli/CliApplication` · `Cli.Tests/InspectionCommandTests` · `Cli.Tests/CliHarness` · [notes](#0154--the-single-file-restore-knows-who-captured-the-snapshot) |
| [0155](adr/0155-the-recovery-tool-makes-a-link-a-link-and-fails-only-the-entry-the-output-refuses.md) | The recovery tool makes a link a link, and fails only the entry the output refuses: a symlink is made pointing where it pointed, with its own metadata onto the link, and a write the output refuses at an entry's name fails that entry alone | **Built** | `Recovery/RecoverySession` · `Recovery/RecoveryNote` · `Repository.Tests/EndToEnd/RecoveryLinkTests` · [notes](#0155--the-recovery-tool-makes-a-link-a-link) |
| [0156](adr/0156-the-recovery-tool-gives-a-hard-link-group-back-as-one-file-by-the-executors-rule.md) | The recovery tool gives a hard-link group back as one file, by the executor's rule: the rule moves into the format library unchanged, and the tool makes each agreeing later name a link to the file its first name landed as | **Built** | `Repository.Format/Manifests/HardLinkGroups` · `Recovery/RecoverySession` · `Repository.Tests/EndToEnd/RecoveryHardLinkTests` · `ArchitectureTests/DependencyRuleTests` · [notes](#0156--the-recovery-tool-gives-a-hard-link-group-back-as-one-file) |
| [0157](adr/0157-a-restore-in-direct-mode-is-refused-a-destination-that-nests-with-one-under-way.md) | A restore in direct mode is refused a destination that nests with one under way: under one claim of every destination's folder, a run whose destination holds or lies inside one a run under way lands in is refused, and its record names every folder it lands in | **Built** | `Cli/DirectRestoreParts` · `Cli/OperationGateway` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0157--a-restore-in-direct-mode-is-refused-a-destination-that-nests-with-one-under-way) |
| [0158](adr/0158-every-destination-a-restore-in-direct-mode-left-unfinished-is-let-go-at-once.md) | Every destination a restore in direct mode left unfinished is let go at once: `restore-parts --forget-all` lets every destination's folder go under the claim a run takes its folder under, passing over one a run holds, and `--forget` judges under the same claim | **Built** | `Cli/DirectRestoreParts` · `Cli/DirectRestorePartsReport` · `Cli/CliApplication` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0158--every-destination-a-restore-in-direct-mode-left-unfinished-is-let-go-at-once) |
| [0159](adr/0159-a-restore-into-a-folder-that-is-itself-a-link-restores-what-lies-below-it.md) | A restore into a folder that is itself a link restores what lies below it: the rule every way of restoring holds a path to follows the root and each folder below it through their links, refusing a path at the first folder that leads out | **Built** | `Domain/RestorePaths` · `Domain.Tests/RestorePathsTests` · `Cli.Tests/RestoreShapeCommandTests` · `Repository.Tests/EndToEnd/RecoveryContainmentTests` · [notes](#0159--a-restore-into-a-folder-that-is-itself-a-link-restores-what-lies-below-it) |
| [0160](adr/0160-a-restore-in-direct-mode-judges-where-it-lands-through-links.md) | A restore in direct mode judges where it lands through links: a run whose destination holds or lies inside one under way, as written or once each is followed through its links, is refused | **Built** | `Cli/DirectRestoreParts` · `Domain/RestorePaths` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0160--a-restore-in-direct-mode-judges-where-it-lands-through-links) |
| [0161](adr/0161-every-kept-restore-receipt-is-let-go-at-once.md) | Every kept restore receipt is let go at once: `restore-receipts --forget-all` lets every run's receipt go from the state directory, and nothing else kept there, or asks a paired service to let each it lists go by its run's name | **Built** | `Restore/RestoreExecutor` · `Cli/RestoreReceiptReport` · `Cli/CliApplication` · `Cli.Tests/RestoreReceiptsVerbTests` · [notes](#0161--every-kept-restore-receipt-is-let-go-at-once) |
| [0162](adr/0162-every-restore-run-the-service-left-unfinished-is-let-go-at-once.md) | Every restore run the service left unfinished is let go at once: `restore-resume --forget-all` lists them and lets each go by its name, naming one the service will not let go while the rest go | **Built** | `Cli/OperationGateway` · `Cli/CliApplication` · `Cli.Tests/RestoreResumeVerbTests` · `Hosts.Tests/RestoreUnfinishedServiceTests` · [notes](#0162--every-restore-run-the-service-left-unfinished-is-let-go-at-once) |
| [0163](adr/0163-the-console-lets-every-restore-left-unfinished-and-every-kept-receipt-go-at-once.md) | The console lets every restore left unfinished, and every kept receipt, go at once: once a person confirms, it asks the service for them afresh and lets each go by its name, naming one the service will not let go while the rest go | **Built** | the console script of `FallbackPlan.Web` · `Web.DomTests/RestoreUnfinishedDomTests` · `Web.DomTests/RestoreReceiptsDomTests` · [notes](#0163--the-console-lets-every-restore-left-unfinished-and-every-kept-receipt-go-at-once) |
| [0164](adr/0164-kept-restore-receipts-are-let-go-by-age.md) | Kept restore receipts are let go by age: `restore-receipts --forget-all --older-than-days` lets go only the receipts of runs that ended longer ago, from a state directory or through a paired service, and keeps and names one that does not say when its run ended | **Built** | `Cli/RestoreReceiptReport` · `Cli/CliApplication` · `Cli.Tests/RestoreReceiptsVerbTests` · `Hosts.Tests/RestoreReceiptsRemoteTests` · [notes](#0164--kept-restore-receipts-are-let-go-by-age) |
| [0165](adr/0165-restores-left-unfinished-are-let-go-by-age.md) | Restores left unfinished are let go by age: `restore-resume` and `restore-parts` with `--forget-all --older-than-days` let go only the runs, and the destinations, that began longer ago, and keep and name a destination whose run said nothing of when it began | **Built** | `Cli/OlderThanDays` · `Cli/OperationGateway` · `Cli/DirectRestoreParts` · `Cli/DirectRestorePartsReport` · `Cli.Tests/RestoreResumeVerbTests` · `Hosts.Tests/RestoreUnfinishedServiceTests` · `Cli.Tests/RestoreWithinAFileDirectTests` · [notes](#0165--restores-left-unfinished-are-let-go-by-age) |
| [0166](adr/0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md) | A format-3 data record is read without its blob's envelope: a record read by its location is framed as format 3 frames it, and the envelope is read, and the record re-framed from the bytes already fetched, only when it does not read so | **Built** | `Repository.Packing/BlobReader` · `Repository/RepositoryReader` · `Repository.Tests/SparseRecordReadTests` · [notes](#0166--a-format-3-data-record-is-read-without-its-blobs-envelope) |
| [0167](adr/0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md) | A format-3 metadata record is read without its blob's envelope: the catalogue answers each location with the key generation it recorded for the blob, and a metadata record is read at it as format 3 frames it, the envelope read only when the record does not read so | **Built** | `Repository.Catalogue/Catalogue` · `Repository.Packing/BlobReader` · `Repository/RepositoryReader` · `Repository.Tests/SparseRecordReadTests` · `Repository.Tests/CatalogueTests` · [notes](#0167--a-format-3-metadata-record-is-read-without-its-blobs-envelope) |
| [0168](adr/0168-a-prefetch-takes-a-blobs-envelope-only-where-the-read-may-want-it.md) | A prefetch takes a blob's envelope only where the read may want it: once an envelope the reader framed shows format 3, and none shows an older one, a run over records it can read before their envelope starts at the first of them | **Built** | `Repository/RepositoryReader` · `Repository.Tests/SparseRecordReadTests` · `Repository.Tests/RestoreBreadthTests` · [notes](#0168--a-prefetch-takes-a-blobs-envelope-only-where-the-read-may-want-it) |
| [0169](adr/0169-the-console-lets-go-by-age-what-began-or-ended-longer-ago.md) | The console lets go by age: the dialogs that let every run left unfinished and every kept receipt go take optional days, let go only what began or ended longer ago, say how many stay, and name a receipt that does not say when its run ended; since [Amendment 1](adr/0169-the-console-lets-go-by-age-what-began-or-ended-longer-ago.md#amendment-1-2026-12--a-person-chooses-which-to-keep) each lists what it would let go, ticked, and one a person unticks stays and is counted | **Built** | the console script of `FallbackPlan.Web` · `Web.DomTests/RestoreUnfinishedDomTests` · `Web.DomTests/RestoreReceiptsDomTests` · [notes](#0169--the-console-lets-go-by-age-what-began-or-ended-longer-ago) |
| [0170](adr/0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md) | A restore plan judges names by the target's naming rules: a name no target restores, and for a Windows target a name Windows would refuse or alter, is a conflict before any byte moves; a restore that runs on Windows refuses such a name rather than letting Windows write it under another; a name longer in bytes than a Linux target holds is a conflict too (Amendment 1); two paths are a collision only where the target takes them for one, by case or, as on macOS, by normalisation (Amendment 2); where the volume a run writes to takes two names for one, the second fails naming the first, which the run neither moves aside nor replaces (Amendment 3), and the recovery tool refuses alike rather than replacing it (Amendment 4); the plan reads how the volume of each folder written to takes names, without writing to it (Amendment 5), and judges names by Windows' rules where a volume names files by them, as a FAT or exFAT drive does wherever it is mounted (Amendment 6); a run takes a name and the name with a trailing period for one where the volume does, rather than taking its own file for somebody else's (Amendment 7), and judges a file in a folder the volume takes for one alike (Amendment 8); a name's length is judged as the volume counts it, in bytes or in UTF-16 units (Amendment 9); on Linux and macOS each item whose whole path where the run lands would pass the longest path the platform opens is a conflict too ([Amendment 10](adr/0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md#amendment-10-2026-12--a-path-is-judged-where-it-lands)); and the path what stands in an item's way is moved aside to, or its copy kept beside it is written under ([Amendment 11](adr/0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md#amendment-11-2026-12--the-paths-a-run-makes-beside-the-output-are-judged)), under the name the run would take ([Amendment 12](adr/0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md#amendment-12-2026-12--a-copy-kept-beside-is-judged-by-the-name-the-run-takes)), and on macOS a name held to 255 UTF-16 units as given, read from the platform, with a copy's stem cut to a unit limit ([Amendment 13](adr/0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md#amendment-13-2026-12--macoss-volumes-hold-a-name-to-255-utf-16-units)) | **Built** | `Domain/RestorePaths` · `Restore/RestorePlan` · `Domain/NamesLanded` · `Domain/VolumeNaming` · `Recovery/RecoverySession` · `Restore/RestorePathLengths` · `Domain.Tests/WindowsNamesTests` · `Repository.Tests/EndToEnd/RestorePlanTests` · `Repository.Tests/EndToEnd/RestoreLongNameTests` · `Domain.Tests/NamesLandedTests` · `Domain.Tests/VolumeNamingTests` · `Repository.Tests/RecoveryNamesTests` · `Repository.Tests/EndToEnd/RestorePathLengthTests` · [notes](#0170--a-restore-plan-judges-names-by-the-targets-naming-rules) |
| [0171](adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md) | A destination that refuses a delete keeps what it reaches, and the sync goes on: a delete the store refuses, or answers "not found" for an object still listed, is counted, logged and noticed, holds back every deeper phase that pass, and does not fail the sync; what it holds back beneath a refusal is counted and sized ([Amendment 5](adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-5-2026-12--what-a-refusal-holds-back-beneath-it-is-sized)), and so is what the staging sweep holds behind a snapshot whose delete did not happen ([Amendment 6](adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-6-2026-12--the-staging-sweep-sizes-what-it-holds-behind-a-standing-snapshot)) | **Built** | `Replication/StoreToStoreCopier` · `Agent/FanOut` · `Retention/StagingSweep` · `Retention.Tests/SweepFailureTests` · `Storage.Abstractions/StoreResults` · `Storage.S3/S3ObjectStore` · `Storage.AzureBlob/AzureBlobObjectStore` · `Replication.Tests/ConvergeRefusalTests` · `Hosts.Tests/ObjectStoreDestinationTests` · `Hosts.Tests/S3DestinationTests` · `Hosts.Tests/AzureBlobDestinationTests` · [notes](#0171--a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on) |
| [0172](adr/0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md) | A blob that goes while a restore reads it is one the store no longer holds: a read that fails as damage fails asks the store, and a blob it no longer holds is forgotten, read around as not held or failed, and never ends the run; a copy that stops holding a blob while the run reads around to it is passed over as not held (Amendment 1); with no copy, a record whose blob the store does not hold fails as not held, not as a format violation (Amendment 2); a retention pass and a person's deletion hold their blobs while the service has a restore of the set under way (Amendment 3), and a sync drops none at a destination (Amendment 4), and a granted run instructs no peer (Amendment 5); a restore in direct mode is held for too, by a marker of its repository where the service looks (Amendment 6), and a service on a state directory of its own looks in the installation's too (Amendment 7) | **Built** | `Repository/RepositoryReader` · `Repository.Packing/RecordReadResult` · `Application/RestoreRunJournal` · `Retention/RetentionRunner` · `Agent/FanOut` · `Application/RestoresUnderWay` · `Cli/OperationGateway` · `Repository.Tests/RestoreBesideCollectionTests` · `Hosts.Tests/RetentionBesideARestoreTests` · `Hosts.Tests/ConvergenceBesideARestoreTests` · `Hosts.Tests/PeerConvergenceBesideARestoreTests` · `Application.Tests/RestoresUnderWayTests` · `Cli.Tests/DirectRestoreUnderWayTests` · [notes](#0172--a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds) |
| [0173](adr/0173-a-files-spool-is-named-within-any-limit-its-own-name-meets.md) | A file's spool is named within any limit its own name meets: both writers spool beside a file under 33 characters made from its name, so a file whose name is as long as its target holds restores; `restore-file` lands its file the same way, so one that fails leaves its output as it was (Amendment 1); under rename, a copy written beside keeps as much of its stem as fits (Amendment 2); `restore-file` assembles its file where it lands, needing no room in the temporary folder (Amendment 3) | **Built** | `Domain/RestorePaths` · `Restore/RestoreExecutor` · `Recovery/RecoverySession` · `Cli/CliApplication` · `Repository/RestoreEngine` · `Domain.Tests/RestoreSpoolTests` · `Repository.Tests/RestoreLongNameTests` · `Repository.Tests/RecoveryContainmentTests` · `Repository.Tests/SparseRestoreTests` · `Cli.Tests/InspectionCommandTests` · [notes](#0173--a-files-spool-is-named-within-any-limit-its-own-name-meets) |
| [0174](adr/0174-a-restore-writes-a-files-alternate-streams-back-where-the-target-keeps-them.md) | A restore writes a file's alternate streams back where the target keeps them: on Windows, each read and proved like a segment, written after the content and before the times, and judged by name before it is joined to the path; a stream standing as captured is left, and one that does not land degrades the file, named; the recovery tool writes them by the same rule, noting one that does not land (Amendment 1), and so does `restore-file`, through one helper the two share (Amendment 2); since [Amendment 3](adr/0174-a-restore-writes-a-files-alternate-streams-back-where-the-target-keeps-them.md#amendment-3-2026-10--the-plan-names-a-file-whose-stream-has-a-name-no-stream-may-be-written-under) the plan names a file whose stream has a name no stream may be written under | **Built** | `Domain/AlternateStreams` · `Restore/RestoreExecutor` · `Restore/RestoreMetadata` · `Restore/RestorePlan` · `Recovery/RecoverySession` · `Cli/CliApplication` · `Domain.Tests/AlternateStreamsTests` · `Repository.Tests/RestoreAlternateStreamsTests` · `Repository.Tests/RecoveryAlternateStreamsTests` · [notes](#0174--a-files-alternate-streams) |
| [0175](adr/0175-a-restore-writes-back-the-windows-attribute-bits-it-may.md) | A restore writes back the Windows attribute bits it may: a file's and a folder's read-only, hidden, system, archive and not-content-indexed bits, as captured and as the last write, by the writer every way of restoring shares; a bit no restore sets, as compressed or encrypted, is named; a read-only file a restore replaces is replaced; since [Amendment 1](adr/0175-a-restore-writes-back-the-windows-attribute-bits-it-may.md#amendment-1-2026-10--the-plan-names-a-bit-no-restore-sets) the plan names a bit no restore sets, on a line of its own; since [Amendment 2](adr/0175-a-restore-writes-back-the-windows-attribute-bits-it-may.md#amendment-2-2026-10--a-restore-gives-a-file-and-a-folder-their-compression-back) a file and a folder get their NTFS compression back as captured, before the times, through its own call, and only encryption is named of the two | **Built** | `Domain/MetadataWriter` · `Domain/MetadataRules` · `Domain/MetadataTarget` · `Domain/RestorePaths` · `Restore/RestoreMetadata` · `Domain.Tests/FileAttributesWriteBackTests` · `Repository.Tests/RestoreFileAttributesTests` · `Restore/RestoreBlobSet` · `Domain/FileCompression` · `Domain.Tests/FileCompressionTests` · [notes](#0175--windows-attribute-bits) |
| [0176](adr/0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md) | A restore writes back a Windows security descriptor whose accounts the machine knows: a file's and a folder's owner, group and DACL, as captured, protected as they were, after the times and before the attribute bits, by the writer every way of restoring shares; one that names an account the machine does not know, or does not read, is not written and is named, and the plan predicts it per item; where the owner is refused the DACL lands alone; since [Amendment 1](adr/0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md#amendment-1-2026-10--an-account-that-holds-the-restore-privilege-gives-an-owner-it-is-not) an account that holds SeRestorePrivilege gives an owner it is not, with the privilege enabled on its own thread for that write alone; since [Amendment 2](adr/0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md#amendment-2-2026-10--the-plan-names-an-owner-the-restoring-account-may-not-give) the plan names a descriptor whose owner the account may not give where it does not hold the privilege; since [Amendment 3](adr/0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md#amendment-3-2026-10--an-audit-list-comes-back-where-the-account-holds-the-security-privilege) a descriptor's audit list is captured and written back where the account holds SeSecurityPrivilege and the machine knows every account it audits, and is named elsewhere, in the plan and the receipt, while the rest lands | **Built** | `Domain/WindowsSecurityDescriptor` · `Domain/WindowsSecurity` · `Domain/MetadataWriter` · `Domain/MetadataTarget` · `Restore/RestoreMetadata` · `Restore/RestoreBlobSet` · `Domain/WindowsPrivileges` · `Filesystem.Local/WindowsInterop` · `Domain.Tests/WindowsSecurityDescriptorTests` · `Domain.Tests/SecurityDescriptorWriteBackTests` · `Repository.Tests/RestoreSecurityDescriptorTests` · `Domain.Tests/WindowsPrivilegesTests` · `Filesystem.Tests/LocalScanTests` · [notes](#0176--windows-security-descriptors) |
| [0177](adr/0177-a-restore-on-windows-keeps-a-files-extended-attributes-as-alternate-streams.md) | A restore on Windows keeps a file's extended attributes as alternate streams: where the target keeps streams and writes no attributes of its own, each of a file's attributes is written as the stream of its name, before the times, by the writer every way of restoring shares; one in Linux's security or trusted namespace, or a POSIX ACL, is not kept and is named, as is a name no stream may have, one the file's own captured stream has, one an attribute before it has but for case and a stream the target refuses; a folder's are not kept; and the plan declares on a line of its own the files whose attributes only Linux's kernel reads; since [Amendment 1](adr/0177-a-restore-on-windows-keeps-a-files-extended-attributes-as-alternate-streams.md#amendment-1-2026-10--the-plan-names-a-file-whose-attribute-no-stream-is-kept-under) the plan names a file whose attribute no stream is kept under, by the writer's own judgement of each name; since [Amendment 2](adr/0177-a-restore-on-windows-keeps-a-files-extended-attributes-as-alternate-streams.md#amendment-2-2026-10--a-folders-attributes-are-kept-as-its-streams) a folder's attributes are kept as its streams by the same rule | **Built** | `Domain/MetadataWriter` · `Domain/MetadataRules` · `Domain/MetadataTarget` · `Restore/RestoreMetadata` · `Restore/RestorePlan` · `Restore/RestoreExecutor` · `Restore/RestoreBlobSet` · `Domain.Tests/ExtendedAttributeStreamsTests` · `Repository.Tests/RestoreAlternateStreamsTests` · `Repository.Tests/RestoreMetadataHonestyTests` · [notes](#0177--extended-attributes-as-streams) |
| [0178](adr/0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md) | The plan names a file its new folder would open wider than it was: for a file whose security descriptor names an account the machine does not know, so is not written, the access the folder it lands in would give is held against what its own DACL gave, and the files opened wider, the folders and the accounts that gain are named on a line of their own, through the service and direct mode alike; since [Amendment 1](adr/0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md#amendment-1-2026-10--a-run-that-would-open-a-file-wider-is-refused-unless-acknowledged) a run with such files is refused before anything is written unless it acknowledges wider access, through the service, direct mode and a resume, the run reading each file's manifest for it a blob at a time where a folder says what a file takes, and the plan counts them (contract 1.80); since [Amendment 2](adr/0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md#amendment-2-2026-10--the-console-asks-for-the-acknowledgement) the console's restore wizard asks for that acknowledgement, for a run, a kept plan's run and either resume; since [Amendment 3](adr/0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md#amendment-3-2026-10--a-file-is-judged-by-the-folder-it-lands-in) each file is judged by the folder it lands in, through the folders the restore makes, and the folders named are those its access comes from; since [Amendment 4](adr/0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md#amendment-4-2026-10--a-folder-the-restore-makes-is-judged-too) a folder the restore makes is judged too, counted apart (contract 1.81), and its run refused alike; since [Amendment 5](adr/0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md#amendment-5-2026-10--the-console-asks-for-folders-too) the console asks where folders are counted too | **Built** | `Domain/WindowsAccess` · `Domain/WindowsSecurityDescriptor` · `Domain/MetadataRules` · `Restore/RestoreMetadata` · `Restore/RestorePlan` · `Restore/RestoreBlobSet` · `Agent/ServiceCommandHandler` · `Cli/OperationGateway` · `Cli/CliApplication` · `Cli/RestorePlanReport` · `Domain.Tests/WindowsAccessTests` · `Repository.Tests/RestoreMetadataHonestyTests` · `Hosts.Tests/RestoreHonestyServiceTests` · `Hosts.Tests/RestoreUnfinishedServiceTests` · `Cli.Tests/RestoreHonestyCommandTests` · `Cli.Tests/GatewayRestoreReportTests` · `Web.DomTests/RestoreWizardDomTests` · `Web.DomTests/RestoreKeptPlanDomTests` · [notes](#0178--opened-wider) |
| [0179](adr/0179-a-restore-on-linux-and-macos-keeps-a-files-alternate-streams-as-extended-attributes.md) | A restore on Linux and macOS keeps a file's alternate streams as extended attributes: on a target that writes attributes and keeps no streams, the executor writes each of a file's streams as the attribute of its name, read ahead with its segments, before the file's own attributes and permissions; on Linux one outside the user namespace is named and not written, and one whose name the file's own attribute has is left to it; the plan counts them applied, and declares on a line of its own the files with a stream Linux keeps no attribute of; the recovery tool and `restore-file` keep them so too, through one Domain helper that picks the platform's form (Amendment 1); a stream past the platform's attribute ceilings is named before it is read, and the plan names its file (Amendment 2) | **Built** | `Domain/MetadataRules` · `Domain/AlternateStreams` · `Domain/ExtendedAttributes` · `Domain/AttributeLimits` · `Restore/RestoreExecutor` · `Restore/RestoreMetadata` · `Restore/RestorePlan` · `Restore/RestoreBlobSet` · `Recovery/RecoverySession` · `Cli/CliApplication` · `Domain.Tests/StreamsAsAttributesTests` · `Domain.Tests/AlternateStreamsTests` · `Repository.Tests/RestoreAlternateStreamsTests` · `Repository.Tests/RestoreMetadataHonestyTests` · `Repository.Tests/RecoveryAlternateStreamsTests` · [notes](#0179--streams-as-attributes) |
| [0180](adr/0180-capture-names-the-file-flags-it-does-not-keep.md) | Capture names the file flags it does not keep: Linux's flags as `statx` reports them, only where the volume reports each, and macOS's from its stat, named among a file's capture diagnostics in one order and read back by the rule, and counted in the digest an incremental compares, so a change of flags alone is a change; no format key keeps them, so a restore gives none back. Amendment 1: the restore's plan names the files and links captured with flags on every target, and its receipt names them beside each such item, which is still restored. Amendment 2: the recovery tool notes them for each file, link and later hard-link name, and `restore-file` says so. Amendment 3: from format 6 publication keeps a file's and a folder's flags in metadata key 11, the digest counts them alike wherever kept, and every reader takes either form. Amendment 4: the engine's restore gives a file's, a folder's and a link's flags back where the platform and the account let it, once every item has landed and a folder's last, and its plan and receipt name only the rest. Amendment 5: the recovery tool and `restore-file` give them back by the same rule, and name only what did not land. Amendment 6: a plan names a file in its way that an immutable or append-only flag keeps where it stands, where the run would move it aside or replace it, and no flag is cleared. Amendment 7: what the platform refuses where something already stands fails the item it meets, and the run goes on to its receipt, naming a spool its folder keeps. Amendment 8: a plan names a folder in its way that an immutable or append-only flag keeps, once, with how many items it fails. Amendment 9: every verb ends an access refusal with the platform's words, and `restore-file` says what was refused and names a spool its folder keeps. Amendment 10: a move aside the platform refuses leaves nothing of its own under the displaced folder | **Built** | `Domain/FileFlagBits` · `Domain/MetadataRules` · `Filesystem.Local/LocalFileSystemSource` · `Repository.Format/FileVersionManifestCodec` · `Restore/RestoreMetadata` · `Restore/RestoreBlobSet` · `Restore/RestoreExecutor` · `Recovery/RecoverySession` · `Cli/CliApplication` · `Repository/SnapshotPublication` · `Domain/FileFlags` · `Domain/LinuxCapabilities` · `Domain/MetadataWriter` · `Restore/RestorePlan` · `Domain.Tests/FileFlagsTests` · `Domain.Tests/FileFlagWriteTests` · `Repository.Tests/RestoreFileFlagsTests` · `Filesystem.Tests/LocalScanTests` · `Repository.Tests/FileFlagsCaptureTests` · `Repository.Tests/MetadataOnlyChangeTests` · `Repository.Tests/RestoreMetadataHonestyTests` · `Repository.Tests/RestoreHardLinkTests` · `Repository.Tests/RecoveryMetadataTests` · `Cli.Tests/InspectionCommandTests` · `Restore/RestoreInTheWay` · `Domain.Tests/FileFlagReadTests` · `Repository.Tests/RestoreHeldInPlaceTests` · `Hosts.Tests/RestoreHonestyServiceTests` · `Cli.Tests/RestoreHonestyCommandTests` · `Repository.Tests/RestoreRefusedWhereItStandsTests` · `Repository.Tests/RecoveryFileFlagsTests` · `Repository.Tests/RestoreFolderHeldTests` · `Cli.Tests/InspectionCommandTests` · `Cli.Tests/CommandTests` · [notes](#0180--file-flags) |
| [0181](adr/0181-a-restore-on-windows-makes-a-symlink-where-the-account-may.md) | A restore on Windows makes a symlink where the account may: whether it may is asked once by making one, each link is a folder's or a file's as its captured attribute bits say, or as what it names says where none were captured, and its target is written with Windows' separators; the plan declares links skipped only where they will be. Amendment 1: the recovery tool makes links there too, judging a folder's link by its tree or what stands. Amendment 2: a link made there gets its own times back through a handle opened on the link itself. Amendment 3: and its attribute bits, through the same handle | **Built** | `Domain/SymbolicLinks` · `Domain/SymlinkMetadata` · `Domain/MetadataWriter` · `Domain/MetadataRules` · `Restore/RestorePlan` · `Restore/RestoreMetadata` · `Restore/RestoreExecutor` · `Recovery/RecoverySession` · `Domain.Tests/SymbolicLinksTests` · `Domain.Tests/SymlinkMetadataOnWindowsTests` · `Repository.Tests/RestoreWindowsLinkTests` · `Repository.Tests/RecoveryLinkTests` · [notes](#0181--windows-links) |
| [0182](adr/0182-capture-reads-a-links-own-security-descriptor-on-windows.md) | Capture reads a link's own security descriptor on Windows: through a handle opened on the reparse point, with the audit list's right asked only where SeSecurityPrivilege is enabled for the read; files and folders are read by their path as before. Amendment 1: a restore writes it back onto the link through a handle of the same kind, by ADR-0176's rule | **Built** | `Filesystem.Local/WindowsInterop` · `Filesystem.Local/LocalFileSystemSource` · `Domain/WindowsSecurity` · `Domain/MetadataWriter` · `Restore/RestoreMetadata` · `Filesystem.Tests/LocalScanTests` · `Domain.Tests/SecurityDescriptorWriteBackTests` · `Repository.Tests/RestoreWindowsLinkTests` · `TestSupport/LinkSecurity` · [notes](#0182--a-links-descriptor) |
| [0183](adr/0183-capture-reads-a-reparse-point-as-a-link-only-where-its-tag-names-one.md) | Capture reads a reparse point as a link only where its tag names one: the tag is read through a handle on the reparse point where the bit is set; a symbolic link or a mount point is a link, any other the file or folder a filter keeps, read through the filter, and one whose tag cannot be read a link, never followed. Amendment 1: capture names a junction, a mount point naming a folder by its drive's path, a mount point, kept in manifest key 14 from format 6 and named below it; a symbolic link and a volume mounted on a folder keep no form. Amendment 2: the engine's restore makes a junction a junction on Windows, through a mount-point reparse point; elsewhere a symbolic link to the same path, which the plan and the receipt say. Amendment 3: so does the recovery tool, which notes a junction made a symbolic link. Amendment 4: the engine's restore makes a junction even for an account that may make no symbolic link, and its plan counts only the links it will skip. Amendment 5: so does the recovery tool | **Built** | `Filesystem.Local/ReparsePoints` · `Filesystem.Local/WindowsInterop` · `Filesystem.Local/LocalFileSystemSource` · `Filesystem.Local/PosixInterop` · `Domain/MetadataRules` · `Repository/SnapshotPublication` · `Cli/CliApplication` · `Filesystem.Tests/ReparsePointTests` · `Filesystem.Tests/LocalScanTests` · `Domain.Tests/LinkFormTests` · `Repository.Tests/EndToEnd/LinkFormCaptureTests` · `Cli.Tests/InspectionCommandTests` · `TestSupport/Junctions` · `Domain/MountPoints` · `Restore/RestoreExecutor` · `Restore/RestoreMetadata` · `Restore/RestorePlan` · `Domain.Tests/MountPointsTests` · `Repository.Tests/EndToEnd/RestoreJunctionTests` · `Recovery/RecoverySession` · `Recovery/RecoveryNote` · `Repository.Tests/EndToEnd/RecoveryJunctionTests` · [notes](#0183--reparse-points) |
| [0184](adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md) | Format 6: a manifest's metadata key 11 keeps a file's or a folder's flags and its key 14 says that a link is a mount point, each absent where it would say nothing and refused with a reserved bit, an unassigned form, or a form on anything but a link with a target; a repository is born at 6 and lists feature 0x0006; capture writes key 11 from ADR-0180 Amendment 3, and key 14 from ADR-0183 Amendment 1, which Amendment 2's restore reads | **Built** | `Domain/FormatVersions`, `Domain/FormatLimits` · `Domain/LinkForm`, `Domain/EntryMetadata` · `Repository.Format/Manifests/FileVersionManifestCodec` (keys 11 and 14) · `Repository.Format/Descriptor/RepositoryDescriptorCodec` (feature 0x0006) · `Repository/RepositoryLifecycle` · `Repository.Tests/Format/ManifestCodecTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Domain.Tests/FormatVersionsTests`, `Hosts.Tests/CreatedFormatTests`, `Repository.FuzzTests/FuzzCorpus`, `Repository.ConformanceTests/FixtureRepositoryV6Tests` · the writers are ADR-0180 Amendment 3's and ADR-0183 Amendment 1's · [notes](#0184--format-6) |
| [0185](adr/0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md) | A run stops fetching online-only files after the first that does not come: on Windows offline, recall on open or recall on data access make a file online-only; the first whose fetch fails stops the run opening any other, each named with the file that failed and why, and the next backup fetches it again; a file gone, refused, or on the device stops nothing. Amendment 1: a backup keeps none of the five bits a provider keeps on an entry, so going between online-only and on the device is no change, and a restore names none. Amendment 2: a file the run fetched and read whole is freed again, unless pinned; a refusal fails nothing. Amendment 3: a changed online-only file the run did not fetch keeps the version backed up before it, at its name, and its failure says so; the next backup asks again. Amendment 4: on Windows a scan first sets the process to see a cloud provider's placeholders as they are. Amendment 5: on macOS a dataless file is online-only, named from its flags without opening it. Amendment 6: a folder its provider holds, whose listing does not come, keeps the tree backed up before it. Amendment 7: the first failure of either kind stops the run fetching files and listing folders | **Built** | `Domain/MetadataRules` · `Filesystem.Local/LocalFileSystemSource` · `Filesystem.Local/PosixInterop` · `Repository/SnapshotPublication` · `Repository/FolderReuse` · `Repository/SourceComparer` · `Repository/ProviderFailures` · `Repository.Tests/OnlineOnlyCaptureTests`, `Domain.Tests/OnlineOnlyAttributesTests`, `Domain.Tests/FileAttributesWriteBackTests`, `Filesystem.Tests/LocalScanTests`, `Hosts.Tests/PacedFileSystemSourceTests` · `Filesystem.Local/WindowsInterop` · `Agent/PacedFileSystemSource` · [notes](#0185--online-only-files) |
| [0186](adr/0186-a-run-reuses-a-folder-it-was-told-did-not-change.md) | A run reuses a folder it was told did not change: told which folders changed since its prior snapshot, it walks only those and the folders above them, and takes every other folder's tree as that snapshot held it; a folder holding a path the prior snapshot failed and one it does not hold are walked, and nothing is reused under other rules or other folders; a reused folder's rows are recorded again after the run's row; since [Amendment 1](adr/0186-a-run-reuses-a-folder-it-was-told-did-not-change.md#amendment-1-2026-12--a-folder-written-as-a-chain-is-reused) a folder whose tree is a chain is reused too, its continuations recorded again. No change source tells a run yet | **Built** | `Repository/FolderReuse` · `Repository/SnapshotPublication` · `Repository/TargetedRecordReader` · `Repository.Catalogue/Catalogue` · `Filesystem/ScanModel` · `Filesystem/MultiRootScan` · `Filesystem.Local/LocalFileSystemSource` · `Repository.Tests/FolderReuseTests`, `Filesystem.Tests/LocalScanTests`, `Filesystem.Tests/MultiRootStitchTests` · [notes](#0186--folder-reuse) |
| [0187](adr/0187-a-volumes-change-journal-names-the-folders-that-changed.md) | A volume's change journal names the folders that changed: on Windows, since a place in an NTFS volume's journal, the folder holding each entry changed, a folder whose own metadata changed, and every folder holding a name of a changed file, under the roots asked of; another journal, records let go of, a record of another version, a root on another volume, or a folder it cannot find is no answer. Amendment 1: only a file changed in the set's folders is opened to find its other names. Amendment 2: a folder gone as the records are followed is read again rather than doubted. Amendment 3: version 3 records are read with their 128-bit identities, and every journal test holds on a ReFS volume. Amendment 4: an answer is its first reading's, and a later reading reads on from where the last ended and only says which folders were deleted; Amendment 5: a folder refused as it is found is waited for as one going. Amendment 6: nine readings, under two seconds | **Built** | `Filesystem/ChangeJournal` · `Filesystem.Local/UsnRecords` · `Filesystem.Local/JournalAnswer` · `Filesystem.Local/WindowsChangeJournal` · `Filesystem.Tests/UsnRecordsTests`, `Filesystem.Tests/JournalAnswerTests`, `Filesystem.Tests/WindowsChangeJournalTests`, `Filesystem.Tests/ReFSChangeJournalTests` · [notes](#0187--change-journal) |
| [0188](adr/0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md) | The service tells a backup what changed since the set's last: a backup takes the journal's places before it walks and keeps them once it has published; the next asks from there and walks only what is named; it walks in full where nothing was kept for the last backup, the folders changed, the journal cannot say, a full backup is asked for, and at least once a day; a backup that reused folders says how many it did not walk. Windows, and Linux since ADR-0190; since ADR-0189 the full walk is a setting of the set. Amendment 1: a deleted set lets go of its kept places, and at start the service lets go of places kept for a set no longer configured | **Built** | `Agent/ChangeHints` · `Agent/BackupRunner` · `Agent/ServiceRuntime` · `Agent/ServiceCommandHandler` · `Hosts.Tests/ChangeJournalRunTests`, `Hosts.Tests/DeletedSetChangeTrackingTests` · [notes](#0188--backups-told-what-changed) |
| [0189](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md) | A set's full walk is a setting of the set: named in its schedule's grammar, the first backup after it falls due walks in full; none named is a week (a day until [Amendment 5](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly)), one that does not read walks every backup in full, and a scheduled set's starts a backup of its own when it falls due, once each time, while a manual set's starts none ([Amendment 6](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)); contract 1.82 carries it, an edit keeping it where silent, clearing it where empty and refusing one that does not read, and the last full walk on the set's status, which the command line prints; since [Amendment 1](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-1-2026-11--the-console-sets-the-full-walk-and-shows-the-last) the console sets it beside the schedule, always sending what it shows, and a set's card says when it was last walked in full; the status says when the next full walk falls due, at contract 1.99 ([Amendment 2](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-2-2026-12--the-status-says-when-the-next-full-walk-falls-due)), and a set's card in the console says it ([Amendment 3](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-3-2026-12--a-sets-card-says-when-its-next-full-walk-falls-due)); a draft's full walk is checked before the save, at contract 1.100, and the console's schedule section asks as it is typed ([Amendment 4](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-4-2026-12--a-drafts-full-walk-is-checked-before-the-save)); a full walk can be asked for without a full backup, at contract 1.112, by `backup --walk-all` and the console's Walk every folder ([Amendment 6](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)) | **Built** | `Application/ClientConfiguration` · `Agent/ChangeHints` · `Agent/Scheduler` · `Agent/ServiceCommandHandler` · `Api/Commands` · `Api/Results` · `Api/ContractVersion` · `Cli/CliApplication` · `Hosts.Tests/ChangeJournalRunTests` · `Hosts.Tests/ScheduledFullWalkTests` · `Hosts.Tests/ConfigurationCommandTests` · `Application.Tests/ClientConfigurationTests` · `Api.Tests/ContractAdditiveFieldsTests` · `Cli.Tests/StatusFullWalkTokenTests` · `Cli.Tests/BackupWalkAllVerbTests` · `Web.DomTests/FullWalkDomTests` · `Web.Tests/StatusRelayNamesTests` · `Web.Tests/CommandRelayTests` · [notes](#0189--full-walk-a-setting) |
| [0190](adr/0190-on-linux-the-service-watches-a-sets-folders-itself.md) | On Linux the service watches a set's folders itself: the first place asked starts an inotify watch of the root and every folder below it on its filesystem, one tree for every set; a change names its folder, a folder made or moved in is named whole and watched, a folder moved within goes on being named where it is; a place is good only to the session that gave it, and a changed file with another name, an overflowed queue, a place older than the 100,000 changed folders kept, or a root moved or deleted is doubt; a root over the watch limit or on a remote filesystem has no place; the runtime gives every backup the process's one watch. Amendment 1: a folder no set names any more, a deleted set's or an edited set's former folder, is watched no more, keeping every watch a folder still asked needs. Amendment 2: a set removed or edited in the configuration file by hand is let go of by the next pass that reads it, its folders and its kept places | **Built** | `Filesystem.Local/LinuxChangeJournal` · `Filesystem/ChangeJournal` · `Agent/ServiceRuntime` · `Agent/ServiceCommandHandler` · `Filesystem.Tests/LinuxChangeJournalTests` · `Hosts.Tests/LinuxChangeWatchRunTests` · [notes](#0190--linux-change-watch) |
| [0191](adr/0191-on-macos-the-service-asks-the-volumes-event-history.md) | On macOS the service asks the volume's event history: a place is the history's identity and the latest event's number; what changed since is replayed over the set's roots, and no answer is given until a mark the service writes after the replay comes back (since Amendment 1 the mark is heard first, and the history is taken only where it holds it); a file or a link names its folder, anything else itself, each as it is spelled on disk; a history that lost track, a root moved, a changed file with another name, a place in another history or ahead of it is doubt; a folder not there or on a volume keeping no history has no place; the runtime gives every backup the history | **Built** | `Filesystem.Local/MacChangeJournal` · `Filesystem.Local/FsEventsRecords` · `Agent/ServiceRuntime` · `Filesystem.Tests/MacChangeJournalTests` · `Filesystem.Tests/FsEventsRecordsTests` · `Hosts.Tests/MacChangeHistoryRunTests` · [notes](#0191--macos-change-history) |
| [0192](adr/0192-a-sets-status-says-how-many-changed-files-its-next-backup-will-take.md) | A set's status says how many changed files its next backup will take: a dry walk of the folders the change journal named since its last backup, entering what folder reuse will enter and judging each file as the backup will, opening nothing; where the next backup walks in full it says why (no backup, no place kept, its full walk due, its folders changed, a journal that cannot say); the count is kept and renewed a minute on, on the reader lane, never two at once; contract 1.83, the command line's `waiting:` token, the console's card; since Amendment 1 it enters the folders the last snapshot's failures name too, read once for a snapshot, and walks in full where they will not read; since Amendment 2 it counts apart the online-only files the backup must fetch, with their bytes, at contract 1.86 | **Built** | `Repository/SourceComparer` · `Repository/SnapshotFailures` · `Agent/ChangeHints` · `Agent/PendingChangesBoard` · `Api/Results` · `Cli/CliApplication` · `Repository.Tests/ChangedFilesCountTests` · `Hosts.Tests/PendingChangesTests` · `Cli.Tests/StatusPendingTokenTests` · `Web.DomTests/PendingChangesDomTests` · [notes](#0192--changes-waiting) |
| [0193](adr/0193-a-sets-status-says-which-online-only-files-its-last-backup-could-not-fetch.md) | A set's status says which online-only files its last backup could not fetch: the run counts each it did not fetch and how many kept the version backed up before, with the file whose fetch failed and the provider's words; the service keeps that per set once the backup has published, since the first of the backups that each missed some, and lets it go when one fetches them all; contract 1.84, the command line's not-fetched token, the console's card; since Amendment 1 a backup whose every failure kept the version before completes, behind, the set raises no PARTIAL warning for it, and direct mode says so and exits zero; since Amendment 2 the console's hover says the set's Other settings can leave online-only files to their provider instead; since Amendment 3 it counts the folders the backup could not list, and a backup whose every failure kept what it had, file or folder, is behind | **Built** | `Application/StatusModel` · `Cli/OperationGateway` · `Repository.Tests/ApplicationServiceTests` · `Cli.Tests/BackupNotFetchedDirectTests` · `Repository/SnapshotPublication` · `Agent/NotFetchedStore` · `Agent/BackupRunner` · `Agent/ServiceRuntime` · `Api/Results` · `Cli/CliApplication` · `Repository.Tests/OnlineOnlyCaptureTests` · `Hosts.Tests/NotFetchedStatusTests` · `Cli.Tests/StatusNotFetchedTokenTests` · `Web.DomTests/NotFetchedDomTests` · `Api.Tests/ContractAdditiveFieldsTests` · `Web.Tests/StatusRelayNamesTests` · [notes](#0193--files-not-fetched) |
| [0194](adr/0194-a-restores-plan-names-the-files-an-earlier-version-stands-in-for.md) | A restore's plan names the files an earlier version stands in for: the probe reads the snapshot's manifest and its failures, and names each file the plan restores that the failures also name, with what the backup said of it; failures that will not read are said among the degradations; nothing is refused for them; contract 1.85, the service's and direct mode's plans, the command line's plan, the console's plan step; since Amendment 1 the run reads them too, before it writes, and its receipt (schema 12) names each and why, or says the failures would not read, and its result counts them at contract 1.87, which the command line and the console's result step say; since Amendment 2 the listing of kept receipts counts them, those written alone, at contract 1.88. Amendment 3: a file is named so only where an earlier snapshot of the set holds that very version, and each file below a folder kept from before is named | **Built** | `Restore/RestoreBlobSet` · `Restore/RestorePlanFigures` · `Restore/RestoreExecutor` · `Api/Results` · `Cli/RestorePlanReport` · `Cli/OperationGateway` · `Repository.Tests/OnlineOnlyCaptureTests` · `Repository.Tests/RestorePlanTests` · `Hosts.Tests/EarlierVersionPlanTests` · `Cli.Tests/GatewayRestoreReportTests` · `Cli.Tests/RestorePlanCommandTests` · `Cli.Tests/RestoreReceiptDirectTests` · `Cli.Tests/RestoreReceiptsVerbTests` · `Api.Tests/ConfigurationContractTests` · `Web.DomTests/RestoreWizardDomTests` · `Web.DomTests/RestoreReceiptsDomTests` · [notes](#0194--earlier-versions-in-a-plan) |
| [0195](adr/0195-a-set-may-leave-its-online-only-files-to-their-cloud-provider.md) | A set may leave its online-only files to their cloud provider: the run asks no provider for a file new or changed in content, leaves it out of the snapshot without a failure, and counts it; one unchanged, only moved, or changed only in its metadata is taken as ever; the changes waiting count none the next backup will leave; the journal places kept say whether the set's last snapshot may lack a file left, and a set that no longer leaves them walks in full; contract 1.89 carries the choice on a set and in its status, the command line's status prints a token, and direct mode says how many it left; since Amendment 1 the console offers the choice among a set's other settings, and a set's card says it | **Built** | `Application/ClientConfiguration` · `Repository/SnapshotPublication` · `Repository/SourceComparer` · `Agent/ChangeHints` · `Agent/BackupRunner` · `Agent/PendingChangesBoard` · `Agent/ServiceCommandHandler` · `Api/Results` · `Cli/CliApplication` · `Cli/OperationGateway` · `Repository.Tests/OnlineOnlyCaptureTests` · `Repository.Tests/ChangedFilesCountTests` · `Application.Tests/ClientConfigurationTests` · `Hosts.Tests/LeaveOnlineOnlyTests` · `Hosts.Tests/ConfigurationCommandTests` · `Cli.Tests/BackupNotFetchedDirectTests` · `Cli.Tests/StatusLeavesOnlineOnlyTokenTests` · `Api.Tests/ContractAdditiveFieldsTests` · `Web.Tests/CommandRelayTests` · `Web.Tests/StatusRelayNamesTests` · `Web.DomTests/LeaveOnlineOnlyDomTests` · [notes](#0195--online-only-files-left-to-their-provider) |
| [0196](adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) | A set whose only destinations are object stores ships straight to them: where a set names no local path and no peer, a run writes its blobs through its stores and keeps only metadata on the machine, a read outside a run asks the stores, a store beside a local path or a peer is still filled after the run, the set check accepts a direct-ship set naming only stores, and a run with nowhere to write names each destination it tried; since Amendment 1 a new set naming only stores is born direct-ship, and the console's new set follows its destinations as the service does; since Amendment 2 a set adopted from a store is adopted direct-ship, with only its metadata copied to the machine; since Amendment 3 a set whose stores are all it has keeps its folder trees on the machine, so a backup reads none from the store; since Amendment 4 a staging set of stores alone is named in a notice saying it could ship straight, and keeps its staging archive's trees when it does; since Amendment 5 a tree such a set has no copy of is kept the first time it is read from the store, once it verifies; since Amendment 6 a run beside a local path sends its blobs on to the set's stores as it goes, never waiting on them, and leaves the snapshot to the sync after it; since Amendment 7 the console's storage shape note says so, and a test holds that those uploads are paced at the store's limit; since Amendment 8 a run beside a peer alone sends them too, from a copy of each it keeps in a bounded room on the machine until the stores have it, leaving to the sync what finds the room full; since Amendment 9 the room's size is the installation's `write_behind_room`, 1 GiB where it names none; since Amendment 10 it is read and set through the service's settings, the CLI's and the console's, and the diagnostic bundle carries it | **Built** | `Agent/DestinationShipSink` · `Application/ByteSize` · `Agent/StoreWriteBehind` · `Agent/WriteBehindRoom` · `Agent/StoreComposition` · `Agent/StagingCouldShipWatch` · `Agent/ServiceCommandHandler` · `Agent/ServiceCommandHandler.Adoption.cs` · `Agent/ServiceCommandHandler.Configuration.cs` · `Hosts.Tests/ObjectStoreDestinationTests` · `Hosts.Tests/DirectShipTests` · `Hosts.Tests/ObjectStoreAdoptionTests` · `Hosts.Tests/StoreBesideAPeerTests` · `Hosts.Tests/WriteBehindRoomTests` · `Web.DomTests/NewSetWizardDomTests` · [notes](#0196--a-store-only-set-ships-straight-to-its-stores) |
| [0197](adr/0197-format-7-a-failure-says-what-stands-in-its-place.md) | Format 7: a capture failure's key 4 says that what the snapshot's tree holds at the failure's path is what the snapshot before held there, a file's version or a folder's tree; it is absent where it would say nothing and refused with any value but 1; a repository is born at 7 and lists feature 0x0007; at first nothing wrote or read the key; since Amendment 1 the backup writes it from format 7 where a file kept its version or a folder its tree, and on no other failure, and a restore's plan and a run's read name such a file, and each file below such a folder, from it, with no earlier snapshot asked | **Built** | `Domain/FormatVersions`, `Domain/FormatLimits` · `Repository.Format/Manifests/PolicyManifest` (the error manifest's failure key 4) · `Repository.Format/Descriptor/RepositoryDescriptorCodec` (feature 0x0007) · `Repository/RepositoryLifecycle` · `Repository/SnapshotPublication` · `Restore/RestoreBlobSet` · `Repository.Tests/Format/ManifestCodecTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Domain.Tests/FormatVersionsTests`, `Hosts.Tests/CreatedFormatTests`, `Repository.FuzzTests/FuzzCorpus`, `Repository.ConformanceTests/FixtureRepositoryV7Tests`, `Repository.Tests/EndToEnd/OnlineOnlyCaptureTests` · [notes](#0197--format-7) |
| [0198](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) | A sync of a direct-ship set copies only from a source that holds the newest backup whole, by the ledger: the archive where the destination or one it can read now holds it, or where none is named; the archive with a whole peer's blobs behind it, read over the retrieval session and paced at that peer's limit for background work, where only a peer holds it; and nothing where no whole destination can be read, the destination left behind naming them. The same for the copy to a local path or a store and for the push to a peer; since Amendment 1, where nothing whole answers, a destination whose own listing shows every blob the set's index locates is brought current from the metadata here, the pass claiming no verification; and since Amendment 2, any destination is recorded in sync only once it holds every blob a restore of the newest backup the pass carried reads, one left short failed naming the first blob with its watermark unmoved; and since Amendment 3, sent no record of that backup, the push to a peer sending records after everything else; and since Amendment 4, every backup a pass carries is checked and no record of one the destination is short of sent | **Built** | `Agent/SyncSource` · `Agent/PeerFilledObjectStore` · `Agent/DestinationShipSink` (the holders a read can reach now) · `Agent/FanOut` · `Agent/SnapshotClosure` · `Agent/FileHoldingCounter` (every carried backup judged) · `Repository.Catalogue/Catalogue` (the closure) · `Replication/StoreToStoreCopier` and `Agent/ReplicationInitiator` (a record held back) · `Hosts.Tests/SyncSourceTests` · `Hosts.Tests/InSyncClosureTests` · `Replication.Tests/CopierWithheldRecordTests` · [notes](#0198--a-sync-reads-a-whole-source) |
| [0199](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md) | A backup is proven at each destination it lands at: the pass that finds a local path, a store or a peer holding the newest backup whole proves there the blobs it needs that the backup last proven did not, beside the rotation, a share a pass, the pair due while a proof is under way; at a peer by the challenge its push makes, or by the read-back where the content is only there (Amendment 1); each destination's status says the backup it was last proven through and how far a proof under way has got (Amendment 2); a pass that brings a destination current from the metadata here leaves the backup's proof owed, and the next pass proves it (Amendment 3); a failed proof names the backup and the newest proven (Amendment 4); a proof that ends keeps the names of its backup's blobs, which the next proof subtracts once a person deletes that backup, and decision 4's cause is corrected from retention (Amendment 5); a restore's plan read through a destination says when the backup it restores is not proven there (Amendment 6), and the wizard offers the newest backup proven there in its place (Amendment 7); a passing drill of a backup not yet proven where it read it states so as a limit (Amendment 8); the command line reads a destination's copy with `--from` and its plan says the same (Amendment 9), and resumes a run by its name from one too, a resume's plan offering no other backup (Amendment 10); a drill restores the newest backup proven at the destination and says the newest was not yet proven there (Amendment 11); a new backup's proof subtracts the names kept for the backup proven there beside the catalogue's list, so a rebuilt catalogue re-asks nothing proven (Amendment 12); a destination may state its own share of a new backup's blobs a pass, set through the service, the command line and the console (Amendment 13); a counted proof under way says at least how many more passes it needs at that share (Amendment 14); the diagnostic bundle carries a destination's share (Amendment 15); a drill's word on an unproven backup says its passes to go (Amendment 16) | **Built** | `Agent/NewBackupProof`, `Agent/ProvenBlobsStore`, `Replication/VerificationSampler`, `Replication/ReplicaVerifier`, `Agent/ReplicationInitiator`, `Agent/FanOut`, `Agent/Scheduler`, `Application/DestinationSyncStore`, `Agent/ServiceCommandHandler`, `Cli/CliApplication`, `Cli/GrantedSources`, `Cli/RestorePlanReport`, `Application/DestinationConfiguration` · `Hosts.Tests/NewBackupProofTests`, `Hosts.Tests/PeerNewBackupProofTests`, `Hosts.Tests/NewBackupProofStepTests`, `Hosts.Tests/NewBackupProofStatusTests`, `Hosts.Tests/StoreBesideAPeerTests`, `Hosts.Tests/FailedNewBackupProofTests`, `Hosts.Tests/ProvenBlobsAfterDeletionTests`, `Hosts.Tests/RestorePlanProofTests`, `Hosts.Tests/DrillProofTests`, `Replication.Tests/VerificationSamplerTests`, `Application.Tests/DestinationSyncStoreTests`, `Cli.Tests/StatusNewBackupProofLineTests`, `Cli.Tests/GatewayRestoreReportTests`, `Cli.Tests/RestoreFromCommandTests`, `Cli.Tests/RestoreResumeVerbTests`, `Hosts.Tests/RestoreUnfinishedServiceTests`, `Web.DomTests/NewBackupProofDomTests`, `Hosts.Tests/NewBackupProofShareTests`, `Cli.Tests/StatusNewBackupProofLineTests`, `Hosts.Tests/DiagnosticBundleTests` · [notes](#0199--a-backup-is-proven-where-it-lands) |
| [0200](adr/0200-the-background-cpu-limit.md) | The background CPU limit: `background_cpu_limit`, a whole percentage of the machine's processors together, holds what the scheduler starts with nobody waiting to that share of the service's own processor time, looked at with every chunk a paced seam moves and never a person's work, and every sixty-four events of a background walk; schema 12, contract 1.97, and set through the service since 1.98 | **Built** | `Application/CpuShare` · `Application/CpuMeter` · `Application/CpuLimiter` · `Application/BackgroundPace` · `Application/PacedStream` · `Application/ClientConfiguration` · `Agent/BackgroundPacing` · `Agent/ServiceCommandHandler` · `Cli/CliApplication` · `Application.Tests/CpuShareTests`, `Application.Tests/CpuLimiterTests`, `Hosts.Tests/BackgroundCpuLimitTests`, `Hosts.Tests/ClientModeTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.Tests/ConsoleBackgroundLimitsScriptTests`, `Hosts.Tests/ServiceSettingsCommandTests`, `Hosts.Tests/DiagnosticBundleTests`, `Hosts.Tests/PacedFileSystemSourceTests` · [notes](#0200--the-last-of-four) |
| [0201](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md) | A snapshot's bookkeeping waits in its spool: each uploaded blob's record table goes to the session's spill and is read back as publication cuts its deltas, which it does as it reads, and its records' claims leave the written set for an SQLite table beside the spill (Amendment 1); a tree snapshot's captured files keep their references and content ids in the same spill once their manifests are written (Amendment 2); a file's references and content ids wait there as it is archived, a chunk at a time (Amendment 3); each captured file's catalogue facts wait in a log beside it, and the published tree snapshot counts its files rather than listing them (Amendment 4; the log gone since [ADR-0236](adr/0236-a-publish-records-its-file-versions-beside-the-walk.md), which records each version beside the walk); the walk's hints and folders' entries wait beside it too (Amendment 5); a file's holes are found as the archive reaches them and kept as its references are (Amendment 6); the walk's trees and their access times wait in the spill too (Amendment 7); a folder taken as the snapshot before held it waits in a spool of the run's between the decision and the walk (Amendment 8) | **Built** | `Repository/RecordTableSpill` · `Repository/SpooledList` · `Repository/ArchiveSession` · `Repository/FileArchiver` · `Repository/ManifestBuilder` · `Repository/IndexDeltaBudget` · `Repository/PublicationOrchestrator` · `Repository/SnapshotPublication` · `Repository/WrittenSet` · `Repository.Catalogue/SpooledObjectSet` · `Repository.Tests/SessionRetentionTests` · `Repository.Tests/SpilledRecordTableTests` · `Repository.Tests/IndexDeltaBudgetTests` · `Repository.Tests/WrittenSetTests` · `Repository.Tests/SpilledReferenceTests` · `Repository.Tests/SpooledReferencesTests` · `Repository.Catalogue/SpooledHintSet` · `Repository/CapturedFolderLog` · `Repository.Tests/SpooledHintSetTests` · `Repository.Tests/CapturedFolderLogTests` · `Filesystem/ScanModel` · `Filesystem.Local/SparseProbe` · `Repository/ArchiveResult` · `Filesystem.Tests/ScannedHolesTests` · `Repository.Tests/SpooledHolesTests` · `Repository.Tests/LocalTreeBackupTests` · `Repository.Tests/SpooledWalkTests` · `Repository/ReusedFolderSpool` · `Repository/FolderReuse` · `Repository.Tests/ReusedFolderSpoolTests` · `Repository.Tests/FolderReuseTests` |
| [0202](adr/0202-format-8-a-large-files-references-are-written-in-runs.md) | Format 8: a large file's references are written in reference runs (type `0x12`) its manifest lists in key 15; the wire is built, and every reader of a file's content follows its runs: the collector's mark, the catalogue, restore, verify, a restore's plan, the recovery tool and inspect-manifest; format 8 is what this build creates and reads, with feature `0x0008` and a committed fixture; the writer writes a file past 262,144 pieces in runs at format 8, from references that wait in the spool as the file is archived; and a restore's receipt names the copies a large file's segments came from | **Built** | `Domain/ObjectType` · `Domain/FormatVersions` · `Repository.Format/Manifests/ReferenceRun` · `Repository.Format/Manifests/ReferenceRunCodec` · `Repository.Format/Manifests/FileVersionManifestCodec` · `Repository.Format/Manifests/ReferenceRunReader` · `Retention/StagingMark` · `Repository/CatalogueProjector` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository/RestoreEngine` · `Repository/VerifyEngine` · `Repository/RestorePart` · `Restore/RestoreSpace` · `Restore/RestoreBlobSet` · `Recovery/RecoverySession` · `Domain/FormatLimits` · `Repository.Format/Descriptor/RepositoryDescriptorCodec` · `Repository/RepositoryLifecycle` · `Repository/SnapshotPublication` · `Repository.Catalogue/Catalogue` · `Restore/RestoreExecutor` · `Repository.Tests/Format/ReferenceRunCodecTests` · `Repository.Tests/Format/ReferenceRunReaderTests` · `Repository.Tests/EndToEnd/ReferenceRunReachTests` · `Repository.Tests/EndToEnd/ReferenceRunRestoreTests` · `Repository.Tests/EndToEnd/ReferenceRunPlanTests` · `Repository.Tests/EndToEnd/ReferenceRunRecoveryTests` · `Repository.Tests/EndToEnd/ReferenceRunWriterTests` · `Repository.ConformanceTests/FixtureRepositoryV8Tests` · [notes](#0202--the-wire-of-format-8) |
| [0203](adr/0203-the-catalogue-keeps-no-index-of-locations-by-blob.md) | The catalogue keeps no index of locations by blob: schema 18 has no index but a location's own key, which blobs hold anything is read from the blob numbers, and a damage trace reads every location once for all its blobs, so at 100 000 versions the catalogue costs 638 B/version, not 928 | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/Catalogue/CatalogueSizeTests` · `Repository.Tests/Catalogue/CatalogueReachTests` |
| [0204](adr/0204-a-snapshots-structure-names-only-its-own-records.md) | A snapshot's structure names only its own records: schema 19 keeps a chained folder's continuations under its head, a damage trace reaches a snapshot's trees from its root, a closure names a chained folder's continuations, and forgetting lets go of those no kept folder reaches; publication, the projection and the forensic rebuild name only a snapshot's own records and record a chained folder's continuations | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository/SnapshotPublication` · `Repository/CatalogueProjector` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/Catalogue/CatalogueReachTests` · `Repository.Tests/Catalogue/CatalogueTests` · `Repository.Tests/EndToEnd/DamageReachTests` · `Repository.Tests/Catalogue/CatalogueSizeTests` |
| [0205](adr/0205-a-versions-contents-are-kept-under-the-version.md) | A version's contents are kept under the version: schema 20 keys version_contents by the version, the copy for a rewritten version and the joins by version take its rows by key, and a damage trace reads every version's contents once for all the objects it traces | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/Catalogue/CatalogueTests` · `Repository.Tests/Catalogue/CatalogueReachTests` |
| [0206](adr/0206-a-versions-contents-are-kept-in-blocks.md) | A version's contents are kept in blocks: schema 21 keys version_contents by the version and a block's number, each content is stated once, and every read unpacks the blocks, the joins by version in SQL and a damage trace as it reads | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/Catalogue/CatalogueTests` · `Repository.Tests/Catalogue/CatalogueSizeTests` |
| [0207](adr/0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) | A forensic rebuild keeps what its scan found and what its walk still needs beside the catalogue, cleared as each rebuild that resumes none starts; since Amendment 3 in a file of the scan's own rather than temporary tables on the catalogue's connection. Found means found by this rebuild's own scan, and each data footer strikes only its own records from what is needed. Since Amendment 1 the walk records each folder as it reaches it, before anything beneath it, so it holds the folders on its way down and not a snapshot's. Since Amendment 2 the report holds the first thousand findings and counts the rest. Since Amendment 4 the walk holds one piece of a folder's chain at a time, recording and walking each before reading the next | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/ForensicRebuildMemoryTests` · `Repository.Tests/ForensicHeldCatalogueTests` · `Repository.Tests/ForensicMissingTests` · `Repository.Tests/ForensicWalkOrderTests` · `Repository.Tests/ForensicBrokenChainTests` · `Repository.Tests/ForensicWideFolderTests` |
| [0208](adr/0208-a-catalogue-holds-each-finding-once.md) | A catalogue holds each damage finding once: schema 22 keys a finding by a fingerprint of its kind, object, blob and detail, and one held already is neither recorded nor logged again | **Built** | `Repository.Catalogue/CatalogueSchema` · `Repository.Catalogue/Catalogue` · `Repository.Tests/CatalogueFindingTests` · `Repository.Tests/ForensicMissingTests` |
| [0209](adr/0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) | A forensic rebuild cut short resumes from its last checkpoint: the scan's state is kept in a file beside the catalogue, bound to it by a token and to the target; a checkpoint every 64 footers follows a flush of the catalogue; footers are listed again after the last key checkpointed. Since Amendment 1 a walk cut short resumes at the folders it had not committed: a tree is noted as walked once everything beneath it is recorded, and the note is committed after the catalogue's batch commits what it covers | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Catalogue/Catalogue` · `Cli/CliApplication` · `Repository.Tests/ForensicResumeTests` · `Repository.Tests/CatalogueBatchTests` · `Cli.Tests/CommandTests` |
| [0210](adr/0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) | A forensic walk reads a folder's file manifests in runs: a manifest the held run does not cover is read with those of the folder's next files that end within a mebibyte of it in the same blob; one run is held, released before the next and when the walk moves blob; a record from a run is checked as one read alone | **Built** | `Repository.Packing/BlobReader` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/ForensicManifestRunTests` |
| [0211](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md) | A catalogue holds the commands it runs for each version: a version's row and contents, an object's location, a folder piece's entries, its access time and a chain's continuation; a forensic scan holds what it found, what the walk needs and the trees walked; each counts every command it makes. [Amendment 1](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-1-2026-12--the-lookups-a-publish-makes-for-each-segment-are-held): the catalogue holds the three lookups the dedup gate makes for each segment and manifest a publish writes, joined to the batch open at the call. [Amendment 2](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-2-2026-12--a-deltas-locations-are-bound-by-position): a delta's locations are recorded through a statement prepared once and bound by position, in the transaction the delta holds; the projection after a publish's walk from a median of 1.09 to 0.68 s at 80 000 small files. [Amendment 3](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md#amendment-3-2026-12--the-lookups-a-restore-and-a-publish-make-for-each-record-are-bound-by-position): where a record is, the reuse candidate, whether a writer holds its own copy and the note that an object was verified are bound by position too, their rows read where SQLite holds them; a restore's lookups of 80 000 small files from a median of 1.29 to 0.91 s | **Built** | `Repository.Catalogue/Catalogue` · `Repository.Catalogue/PositionalStatement` · `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Tests/CataloguePreparedCommandTests` · `Repository.Tests/ForensicRebuildCostTests` · `Repository.Tests/LocationBindingTests` · `Repository.Tests/LookupBindingTests` |
| [0212](adr/0212-a-deltas-locations-name-their-blob-and-writer-once.md) | A delta's locations name their blob and writer once: a delta numbers its writer as its first location needs it and each blob as the first location in it does, and records each location in one statement | **Built** | `Repository.Catalogue/Catalogue` · `Repository.Tests/CatalogueDeltaStatementTests` |
| [0213](adr/0213-a-forensic-rebuild-gives-its-connections-a-page-cache.md) | A forensic rebuild gives its connections a page cache: the catalogue's and the scan's each cache up to a configured size while it runs, 32 MiB unless told otherwise, and the catalogue caches what it did before once the rebuild ends | **Built** | `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Catalogue/Catalogue` · `Repository.Catalogue/SqlitePageCache` · `Repository.Tests/ForensicPageCacheTests` |
| [0214](adr/0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md) | A forensic walk reads each record from where its scan found it: the scan keeps each metadata record's entry and each metadata blob's length and envelope, the walk frames a blob from them and holds sixteen, reads a piece's file manifests a blob at a time, and a scan file of another layout starts over | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Catalogue/Forensic/HeldFramings` · `Repository.Tests/ForensicFoundRecordTests` · `Repository.Tests/HeldFramingsTests` · `Repository.Tests/ForensicResumeTests` |
| [0215](adr/0215-a-forensic-walk-reads-each-file-version-once.md) | A forensic walk reads each file version once: the scan marks a version the walk recorded whole without a finding, committed with the catalogue's batch, and the walk reads no version so marked; the scan's file is at layout 2 | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/ForensicFoundRecordTests` · `Repository.Tests/ForensicResumeTests` |
| [0216](adr/0216-a-forensic-rebuild-writes-its-locations-in-key-order.md) | A forensic rebuild writes its locations in key order: each footer's ledger row and locations wait in the scan's file, at layout 3, and once every footer the scan will read is read they are written into the catalogue, the locations in the order of the locations table; a rebuild cut short while writing them resumes there | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Catalogue/Catalogue` · `Repository.Tests/ForensicResumeTests` · `Repository.Tests/ForensicHeldCatalogueTests` |
| [0217](adr/0217-a-forensic-walk-notes-what-it-needs-unsorted.md) | A forensic walk notes what it needs unsorted: each object a version needs is noted at the end of what is noted and put in identifier order, each once, as the walk ends; a whole rebuild strikes what its data footers located once, after the last, through their identifiers in order, and a targeted one strikes as it reads; the scan's file is at layout 4 | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/ForensicNeededTests` · `Repository.Tests/ForensicResumeTests` |
| [0218](adr/0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md) | A forensic walk keeps each version's catalogue rows until the end: each file version's row and what it needs wait in the scan's file, at layout 5, and are written into the catalogue in the order of their tables after the locations, 65 536 to a transaction; the walk's batch still commits every 4 096 versions, and a rebuild cut short while it writes them resumes there | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Catalogue/Catalogue` · `Repository.Tests/ForensicVersionRowsTests` · `Repository.Tests/ForensicResumeTests` |
| [0219](adr/0219-a-forensic-scan-notes-what-it-found-unsorted.md) | A forensic scan notes what it found unsorted: each record a metadata footer names is noted at the end of what is noted, and put in identifier order, each object once as first noted, in the transaction that begins the walk; the scan's file is at layout 6 | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Tests/ForensicFoundTests` · `Repository.Tests/ForensicResumeTests` |
| [0220](adr/0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md) | The catalogue copies what a forensic scan located from its file: the scan numbers the locations in the locations table's order in a table of its own and commits it, and the catalogue attaches the scan's file and copies them a range of 65 536 at a time, one statement and one deferred transaction a range | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Catalogue` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/ForensicLocationsCopyTests` · `Repository.Tests/ForensicResumeTests` |
| [0221](adr/0221-the-catalogue-copies-the-versions-a-forensic-walk-kept-from-its-scan.md) | The catalogue copies the versions a forensic walk kept from its scan: the scan numbers the versions' rows in the versions table's order in a table of its own and commits it, and the catalogue copies them from the scan's file a range of 65 536 at a time, as it copies the locations; what each version needs is written as before | **Built** | `Repository.Catalogue/Forensic/ForensicScan` · `Repository.Catalogue/Catalogue` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Tests/ForensicVersionRowsTests` · `Repository.Tests/ForensicResumeTests` |
| [0222](adr/0222-on-windows-the-local-binding-admits-the-services-account-and-the-administrators.md) | On Windows the local binding admits the service's account and the administrators: the pipe names those two and refuses a logon over the network, and a client takes for the service only a pipe a privileged account or itself owns | **Built** | `Api/Transport/LocalEndpoint` · `Api/Transport/LocalServiceListener` · `Api/Transport/LocalServiceClient` · `Api.Tests/LocalPipeAccessTests` · `Hosts.Tests/AgentWindowsServiceTests` |
| [0223](adr/0223-format-9-a-records-header-states-no-plaintext-length.md) | Format 9: a record's header states no plaintext length, and a read takes it from the footer or the opened payload, bounded before allocating; its containers are stamped 9 and a record moves only between containers of its own stamp; the wire is built, and format 9 is the format this build creates and upgrades a set to, with the committed `fixture-repository-v9`, a records-v9 vector and fuzz seeds | **Built** | `Domain/FormatVersions` · `Domain/FormatLimits` · `Repository.Format/Records/RecordHeader` · `Repository.Format/Compression/ZstdSegmentDecompressor` · `Repository.Packing/RecordFraming` · `Repository.Packing/BlobWriter` · `Repository.Packing/BlobReader` · `Repository/BlobCompactor` · `Repository.Format/Descriptor/RepositoryDescriptorCodec` · `Repository/RepositoryLifecycle` · `Repository.Tests/Packing/UnstatedRecordLengthTests` · `Repository.Tests/EndToEnd/RecordHeaderLengthTests` · `Repository.ConformanceTests/FixtureRepositoryV9Tests` · `Repository.ConformanceTests/RecordFramingV9ConformanceTests` · [notes](#0223--the-wire-of-format-9) |
| [0224](adr/0224-format-10-a-records-stored-length-is-padded.md) | Format 10: a writer pads every record it frames to a Padmé length under compression profile zstd-padme-v1, padding then one frame stating its size, a full segment left as it is; its containers are format 9's; the wire is built, and format 10 is the format this build creates and upgrades a set to, with the committed `fixture-repository-v10`, a records-v10 vector and fuzz seeds; a reader copies a padded record's raw frame out without the decoder (Amendment 1), and opens a padded or compressed record into a buffer it rents and clears (Amendment 2) | **Built** | `Domain/FormatVersions` · `Domain/FormatLimits` · `Domain/Profiles/CompressionProfile` · `Repository.Format/Compression/RecordPadding` · `Repository.Format/Records/RecordHeader` · `Repository.Packing/BlobWriter` · `Repository.Packing/BlobReader` · `Repository.Packing/RecordFraming` · `Repository/ArchiveSession` · `Repository/ManifestBuilder` · `Repository.Format/Descriptor/RepositoryDescriptorCodec` · `Repository/RepositoryLifecycle` · a raw frame read without the decoder: `Repository.Format/Compression/RecordPadding` (the copy, declining every frame of another shape) · `Repository.Packing/BlobReader` (the copy outside the decoder's lock, counted) · `Repository/RepositoryReader` · `PerformanceTests/RestoreRateBenchmark` · `Repository.Tests/RawFrameCopyTests` · `Repository.Tests/RawFrameReadTests` · `Repository.Tests/RestoreBreadthTests` · `Repository.FuzzTests/RawFrameCopyFuzzTests` · a record opened into a rented buffer: `Repository.Packing/BlobReader` (rented, cleared and returned on every outcome) · `Repository.Tests/OpenedPayloadBufferTests` · [notes](#0224--the-wire-of-format-10) |
| [0225](adr/0225-a-peer-connection-not-established-within-thirty-seconds-is-not-reachable.md) | A peer connection not established within thirty seconds is not reachable: each step of establishment, the dial with its TLS, the TLS accept, the authenticated hello and a listener's wait for the opening frame, is given up after thirty seconds as an I/O failure naming the deadline; a listener holds at most sixty-four connections not yet established, eight from one source, and closes one past either as it arrives ([Amendment 1](adr/0225-a-peer-connection-not-established-within-thirty-seconds-is-not-reachable.md#amendment-1-2026-12--a-listener-holds-at-most-sixty-four-connections-not-yet-established-eight-from-one-source)) | **Built** | `Protocol/PeerTlsConnection` · `Protocol/PeerSessionDriver` · `Agent/RemoteServiceListener` · `Agent/EstablishmentLimit` · `Protocol.Tests/PeerEstablishmentDeadlineTests` · `Hosts.Tests/PeerEstablishmentDeadlineTests` · `Hosts.Tests/PeerEstablishmentLimitTests` |
| [0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md) | A record's key is sealed with a share prepared ahead: each format-3 data record's ephemeral key and its agreement are made off the ordered stage, by the session's pool, and the stage derives the AEAD key and seals; a share seals once and only to its own recipient | **Built** | `Repository.Crypto/PreparedSealingShare` · `Repository.Crypto/SealingSharePool` · `Repository.Crypto/ContentSealing` · `Repository.Packing/SealedRecordKey` · `Repository.Packing/BlobWriter` · `Repository/ArchiveSession` · `Repository.Tests/PreparedSealingShareTests` · `Repository.Tests/RelocatableBlobTests` |
| [0227](adr/0227-a-restore-asks-the-catalogue-where-a-record-is-once.md) | A restore asks the catalogue where a record is once: one held query a lookup, and a reader's bounded memory of what its source answered | **Built** | `Repository.Catalogue/Catalogue` · `Repository/RememberedLocations` · `Repository/RepositoryReader` · `Repository.Tests/RememberedLocationsTests` · `Repository.Tests/CataloguePreparedCommandTests` · `Repository.Tests/RestoreBreadthTests` |
| [0228](adr/0228-a-restore-opens-record-keys-ahead-of-their-reads.md) | A restore opens record keys ahead of their reads: a read ahead's format-3 data record shares opened together across the processor and held, bounded, for the read of the same share; a read ahead asks by object whether a key is held before it finds a record's share (Amendment 1) | **Built** | `Repository.Packing/SealedContentKeyOpener` · `Repository/RepositoryReader` · `Repository.Tests/RecordKeysOpenedAheadTests` · `Repository.Tests/RestoreBreadthTests` · a held key asked for by object: `Repository.Packing/SealedContentKeyOpener` (the lookup, taking no key) · `Repository/RepositoryReader` (asked before a record is located, the shares found and keys found held counted) · `PerformanceTests/RestoreRateBenchmark` · [notes](#0228--a-restore-opens-record-keys-ahead-of-their-reads) |
| [0229](adr/0229-small-files-are-archived-several-at-a-time.md) | Small files are archived several at a time: up to the concurrency setting of them in flight, recorded in walk order, each blob writer appended to by one file at a time, a reuse waiting for its claimant, progress kept per file, and buffers at the small-file bound | **Built** | `Repository/ArchiveSession` · `Repository/ManifestBuilder` (each blob writer takes one append at a time across files) · `Repository/WrittenSet` (a claim its file never appends is released, and a reuse waits for its claimant) · `Repository/ClaimantFailedException` · `Repository/FileTally` (each file in flight counts against its own planned length) · `Repository/SnapshotPublication` (the walk starts small files up to the concurrency setting and records them in walk order) · `Filesystem.Local/LocalFileSystemSource` (a file in flight reads through a descriptor of its own) · `Repository/InFlightSegmentReader` · `Repository/SmallFileGrewException` (a file in flight holds buffers of the small-file bound, and one that grew is captured again alone); measured: the publish of 80 000 small files a fifth faster at the default, more than a quarter to two fifths at 4; attributed: at 4 the walk is processor-bound, and the live catalogue's projection after it, timed by `Domain/Diagnostics/EngineDiagnostics`, is 18–19 % of the publish; a file the walk reads keeps no buffer of the stream's own, held by `Filesystem.Tests/OpenedFileBufferTests`, which takes 4.25 KiB a file off the publish's allocation; attributed again at format 12: the walk keeps 2.6 cores of 4 busy and is held neither by its work nor by the writers' locks; a pool kept awake shortens it, and neither the reads' hand-offs nor the walk's own, taken away, does · [notes](#0229--small-files-are-archived-several-at-a-time) |
| [0230](adr/0230-small-files-are-restored-several-at-a-time.md) | Small files are restored several at a time: their content written at most the processor count of them at once and no more than eight, every item recorded in plan order, and everything else restored alone | **Built** | `Repository/RepositoryReader` (one reader serves several files' reads at once) · `Restore/RestoreExecutor` (a file's content is written apart from what is recorded of it, and small files several at a time, recorded in plan order; `Repository.Tests/SmallFilesAtOnceTests`, Amendment 5); the window measured and held back (Amendment 1), and again after ADR-0231 (Amendment 2); the four trims built, the last the spool's buffer (`Domain/SparseFile`, `Repository.Tests/RestoreAllocationTests`, Amendment 3); measured at format 12, where files in flight overlap, and taken up again (Amendment 4); built, 5.93 to 4.64 s at format 12 (Amendment 5) · [notes](#0230--small-files-are-restored-several-at-a-time) |
| [0231](adr/0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) | A restore's read ahead fills its next batch beside it, at most two batches held, and a run returns only once its batch ahead has stopped; the location source is asked under a lock of its own | **Built** | `Repository/RepositoryReader` (the location source asked under a lock of its own) · `Restore/RestoreExecutor` (the next batch filled on the thread pool, stopped and waited for when the run ends) · [notes](#0231--a-restores-read-ahead-fills-its-next-batch-beside-it) |
| [0232](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md) | A direct-ship set beside a peer keeps its folder trees here, and retention reads them by location (Q31, option (a)) | **Built** | §5 is built: a blob a retention pass deletes is marked deleted in the set's catalogue, which no longer counts it among the blobs it locates anything in (`Agent/ServiceCommandHandler`, `Repository.Catalogue/Catalogue`). §1 and §2 are built: every direct-ship set that names no local path keeps a copy of each metadata blob it ships, its staging archive's trees, and each tree a run reads from a peer (`Agent/DestinationShipSink`). §3 and §4 are built for the pass here: it reads by the catalogue's locations through a view of the archive that finds a kept metadata blob (`Retention/RetentionRunner`, `Agent/KeptMetadataFirstStore`), and a backup whose trees are at the peer alone gets §4's line. A peer's keep-set reads by location too (`Retention/DestinationConvergence`, `Agent/FanOut`): the peer lets go of the snapshots its policy drops, and of each blob the catalogue places something in and the keep-set does not keep, Q32 answered as (a) (`Agent/ReplicationInitiator`); a blob the catalogue knows nothing of stays · [notes](#0232--a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here) |
| [0233](adr/0233-every-set-ships-straight-to-its-destinations.md) | Every set ships straight to its destinations, a destination offline at a scheduled backup is skipped, one offline too long is warned of on the console and by email, and a local destination's physical disk must differ from the roots' | **Built** | §1 is built: `Agent/ServiceCommandHandler` gives every new set the direct-ship shape and refuses a save that would make a set stage, and the console offers no shape (Amendment 1). §3 is built: `Agent/BackupRunner` skips a scheduled run that can reach no destination, in a job state of its own, which `Application/JobStateStore` takes as the set's schedule anchor (Amendment 2). §2's conversion is built: `Agent/StagingConversion` makes every staging set it can direct-ship as the service starts and at each pass (Amendment 3), and its drain: `Agent/StagingRetirement` retires a staging archive at a pass once the catch-up has seeded every destination (Amendment 4), counting what a store lists and what a peer declared at the end of the pass's push to it, which `Agent/PeerDeclarations` keeps (Amendment 5). §4's warning on the console is built: `Agent/OfflineWatch` raises a notice for a destination away longer than its configured time, measured from what `Application/DestinationContactStore` and the ledger record (Amendment 6), and the time is set through the service: `Api/Results` carries it on the destination's descriptor (contract 1.110), and the CLI and the console's destination form show and change it (Amendment 7). §4's email setting and client are built: `Application/EmailConfiguration` names the SMTP server, its security, the sender, the recipients and the account (configuration schema 15), and `Agent/SmtpMailer` sends over STARTTLS or TLS from the first byte, never in clear (Amendment 8), and `Agent/WarningMail` sends each warning once, saying and retrying a send that fails (Amendment 9). §5's probes are built: `Filesystem.Local/PhysicalDisk` names the disks behind a volume on Linux, Windows and macOS, all of them for a volume over several (Amendment 10). §5 is built: `Application/LocalDestinationPlacement` refuses a destination whose disks cannot be established and judges a root whose disks cannot be by its volume, and `Agent/ServiceCommandHandler` says both at every door that chooses a local destination (Amendment 11). Step 7 is done: `Agent/StagingConversion` converts every staging set, one naming nowhere a run can write included, in every runtime `Agent/AgentHost` starts over a set (Amendment 12), and `Retention/RetentionRunner` takes no blob from a staging archive, the trim removed (Amendment 13), and `Agent/Scheduler` sweeps no staging archive, the sweep and its report removed with contract 1.111's withdrawal of their field (Amendment 14), and every runtime converts, `Agent/ServiceRuntime` taking no option to leave a staging set as it stands (Amendment 15), and a set ships straight whatever the file says of it, `Agent/ServiceRuntime` opening no staging archive (Amendment 16), and every archive handle carries its ship sink, `Agent/ArchiveHandle` requiring one and the branches that served a handle without one gone (Amendment 17), and what a person reads names no staging archive, `Agent/ServiceCommandHandler`'s deferral warning and `Application/ClientConfiguration`'s refusal naming what they cost now (Amendment 18), and `Agent/FanOut`'s notice of a whole copy and `Agent/DestinationShipSink`'s refusal to capture with nowhere to ship naming none either (Amendment 19) · [notes](#0233--every-set-ships-straight-to-its-destinations) |
| [0234](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md) | Format 11: a folder names the accounts its access lists name, and a restore elsewhere translates by those names (Q35, option (b)) | **Built** | The wire: `Domain/FormatVersions` (format 11 read and written) · `Domain/AccountName` · `Repository.Format/Manifests/TreeManifest` (tree key 6, a chain's names) · `Repository.Format/Descriptor/RepositoryDescriptorCodec` (feature 0x000B) · `Repository.Tests/TreeAccountNamesTests`; a Linux walk names its ACLs' accounts: `Repository/SnapshotPublication` · `Filesystem.Local/LocalFileSystemSource` · `Repository.Tests/TreeAccountNamesCaptureTests`; the service's restore translates a Linux ACL: `Domain/PosixAclTranslation` · `Restore/RestoreAccountNames` · `Repository.Tests/RestoreAclTranslationTests`; format 11 created and upgraded to: `Domain/FormatLimits` · `Repository.ConformanceTests/FixtureRepositoryV11Tests` (the committed fixture) · `Hosts.Tests/CreatedFormatTests` · `Hosts.Tests/FormatUpgradeTests`; the recovery tool and restore-file translate: `Recovery/RecoverySession` · `Cli/CliApplication` · `Repository.Tests/RecoveryAclTranslationTests` · `Cli.Tests/RestoreFileAclTranslationTests`; a Windows walk names its descriptors' accounts: `Domain/WindowsSecurityDescriptor` · `Filesystem.Local/WindowsAccountNames` · `Domain.Tests/DescriptorNameableSidsTests` · `Filesystem.Tests/WindowsAccountNamingTests`; a restore on Windows translates a descriptor: `Domain/WindowsDescriptorTranslation` · `Domain/WindowsSecurityDescriptor` (the rewrite) · `Domain/WindowsAccountKinds` · `Domain/WindowsSecurity` (the lookup) · `Domain/MetadataWriter` · `Restore/RestoreMetadata` · `Domain.Tests/DescriptorRewriteTests` · `Domain.Tests/DescriptorTranslationTests` · `Domain.Tests/DescriptorTranslationWriteBackTests` · `Repository.Tests/RestoreDescriptorTranslationTests` (its Windows tests not yet run) · [notes](#0234--format-11-a-folder-names-the-accounts-its-access-lists-name) |
| [0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) | Format 12: one key agreement seals a data blob's record keys, each record's wrapping key derived with its object (Q30, option (b)) | **Built** | The wire: `Domain/FormatVersions` (format 12 read and written, its data blobs stamped 12) · `Repository.Crypto/BlobSealingAgreement` (one blob's agreement, a second record of one object refused) · `Repository.Crypto/ContentSealing` · `Repository.Packing/SealedRecordKey` · `Repository.Packing/BlobWriter` (one agreement a blob, a fresh one on resume) · `Repository.Packing/SealedContentKeyOpener` · `Repository.Packing/BlobReader` (the derivation by stamp, or by the share before the envelope) · `Repository/ArchiveSession` (no pool of shares at 12) · `Repository.Format/Descriptor/RepositoryDescriptorCodec` (feature 0x000C) · `Repository/RepositoryLifecycle` · `Repository.Tests/BlobSealingAgreementTests` · `Repository.Tests/AgreementSealedRecordTests` · `Repository.Tests/AgreementSealedArchiveTests` · `Cli.Tests/AgreementSealedCommandTests` · the measurement, made before the default at the maintainer's request: `PerformanceTests/RestoreRateBenchmark` (the walk's time and processor, and the ephemeral keys the stored shares carry); format 12 created and upgraded to, without the security review: `Domain/FormatLimits` · `Cli/CliApplication` · `Repository.ConformanceTests/FixtureRepositoryV12Tests` (the committed fixture) · `Repository.ConformanceTests/SealedRecordKeyV12ConformanceTests` (the vectors) · `Hosts.Tests/CreatedFormatTests` · `Hosts.Tests/FormatUpgradeTests` · `Hosts.Tests/CompactionRetentionTests` (compaction of an upgraded set) · a reader keeps a blob's agreement: `Repository.Crypto/KeptAgreements` (the secret of a format-12 share's ephemeral key kept, at most 64, zeroed when let go) · `Repository.Packing/SealedContentKeyOpener` (its agreements counted, one share of each ephemeral key opened ahead of the rest) · `Repository.Tests/KeptAgreementsTests` · `Repository.Tests/OneAgreementABlobTests` · `Repository.Tests/RestoreBreadthTests` (a restore at 12 makes one agreement a data blob) · what still separates format 12 from format 2, attributed: `PerformanceTests/RestoreRateBenchmark` (what the collector did during the publish and the restore) · its first follow-up, a padded raw frame read without the decoder, built by ADR-0224 Amendment 1 and measured within noise: `Repository.Format/Compression/RecordPadding` · `Repository.Packing/BlobReader` · its second, a held key asked for by object before its share is found, built by ADR-0228 Amendment 1, about 0.8 µs a file of the 1.8 expected: `Repository.Packing/SealedContentKeyOpener` · `Repository/RepositoryReader` · its third and fourth, built by Amendment 6, the agreement's extract kept in place of its secret by a writer and a reader, and a writer's record nonces drawn 64 at a time: `Repository.Crypto/ContentSealing` · `Repository.Crypto/BlobSealingAgreement` · `Repository.Crypto/KeptAgreements` · `Repository.Packing/RecordNonceBlock` · `Repository.Packing/BlobWriter` · `Repository.Tests/BlobSealingAgreementTests` · `Repository.Tests/KeptAgreementsTests` · `Repository.Tests/NoncesDrawnInBlocksTests` · [notes](#0235--format-12-one-key-agreement-seals-a-blobs-record-keys) |
| [0236](adr/0236-a-publish-records-its-file-versions-beside-the-walk.md) | A publish records its file versions beside the walk, through a connection of its own, gathering what it is handed before each transaction (Amendment 1); the projection after the walk records the rest once that writer has finished. At format 12 the publish of 80 000 small files from a median of 10.83 to 9.55 s; at format 2 within the runs' spread ([notes](#0236--a-publish-records-its-file-versions-beside-the-walk)) | **Built** | `Repository/VersionWriter` · `Repository/SnapshotPublication` · `Repository/PublicationOrchestrator` · `Repository.Catalogue/Catalogue` · `Repository/RecordTableSpill` · `Repository.Tests/VersionWriterTests` · `Repository.Tests/VersionsBesideTheWalkTests` · `Repository.Tests/SpilledRecordTableTests` |
| [0237](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md) | The console's words reach the browser in its language: the page's words kept apart from the host's messages, given to the page in the first language the browser names that has words, English otherwise, and named on the page by key. Every part is said from the words, the shell first and removing a set last; the service's words in the reader's language are decided by ADR-0238; and the page is declared in its words' language, no part said from them marking its own ([notes](#0237--the-consoles-words-reach-the-browser-in-its-language)) | **Built** | `Web/ConsoleWords` · `Web/WebConsoleHost` · [`eng/generate-resources.py`](../eng/generate-resources.py) · `Web.Tests/ConsoleWordsTests` · `Web.Tests/ConsolePageWordsTests` · `Web.DomTests/ShellPseudoLocalisedDomTests` · the Notices view, with a word's holes and how long ago ([Amendment 1](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-1-2026-12--the-notices-view-with-holes-and-times)): `Web.DomTests/NoticesPseudoLocalisedDomTests` · the Jobs view, with counts and the helpers said where they stand ([Amendment 2](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)): `Web.DomTests/JobsPseudoLocalisedDomTests` · the Snapshots view, with lists and spans ([Amendment 3](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-3-2026-12--the-snapshots-view-lists-and-spans)): `Web.DomTests/SnapshotsPseudoLocalisedDomTests` · the Diagnostics view, with the configuration's spellings ([Amendment 4](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)): `Web.DomTests/DiagnosticsPseudoLocalisedDomTests` · the Maintenance view, with the receipts' words ([Amendment 5](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-5-2026-12--the-maintenance-view-and-the-receipts-words)): `Web.DomTests/MaintenancePseudoLocalisedDomTests` · the Overview's frame, a part smaller than a view ([Amendment 6](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)): `Web.DomTests/OverviewPseudoLocalisedDomTests` · a set's card's frame ([Amendment 7](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-7-2026-12--a-sets-card-its-frame)): `Web.DomTests/SetCardPseudoLocalisedDomTests` · a set's destinations, the Overview wholly moved ([Amendment 8](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-8-2026-12--a-sets-destinations-and-the-overview-wholly-moved)): `Web.DomTests/DestinationRowPseudoLocalisedDomTests` · the Configuration view, every view moved ([Amendment 9](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-9-2026-12--the-configuration-view-and-every-view-moved)): `Web.DomTests/ConfigurationPseudoLocalisedDomTests` · what the set editor says a set is ([Amendment 10](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-10-2026-12--what-the-set-editor-says-a-set-is)): `Web.DomTests/SetSummaryPseudoLocalisedDomTests` · `Web.DomTests/AdoptionPreviewPseudoLocalisedDomTests` · the set editor whole ([Amendment 11](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-11-2026-12--the-set-editor-said-whole)): `Web.DomTests/SetEditorPseudoLocalisedDomTests` · a set's save ([Amendment 12](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)): `Web.DomTests/SetSavePseudoLocalisedDomTests` · a destination's dialog ([Amendment 13](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-13-2026-12--a-destinations-dialog-and-the-folder-picker)): `Web.DomTests/DestinationDialogPseudoLocalisedDomTests` · the peers' dialogs ([Amendment 14](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm)): `Web.DomTests/PeerDialogsPseudoLocalisedDomTests` · the Maintenance view's confirmations ([Amendment 15](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-15-2026-12--the-maintenance-views-confirmations-and-what-its-actions-answer)): `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests` · a job's dialog and the passphrase gate ([Amendment 16](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-16-2026-12--a-jobs-dialog-its-reports-and-the-passphrase-gate)): `Web.DomTests/JobDialogPseudoLocalisedDomTests` · the views' other actions ([Amendment 17](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-17-2026-12--what-the-views-other-actions-answer)): `Web.DomTests/ViewActionsPseudoLocalisedDomTests` · letting a restore or a receipt go ([Amendment 18](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-18-2026-12--letting-a-restore-or-a-receipt-go-and-what-a-kept-restore-did-not-restore)): `Web.DomTests/LettingGoPseudoLocalisedDomTests` · the write-only, discovery and adoption ceremonies ([Amendment 19](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-19-2026-12--making-a-set-write-only-finding-a-destinations-backups-and-adopting-one)): `Web.DomTests/CeremoniesPseudoLocalisedDomTests` · what the page says when nothing answers, and its title ([Amendment 20](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-20-2026-12--what-the-page-says-when-nothing-answers-its-title-and-the-service-settings-save)): `Web.DomTests/ConnectionPseudoLocalisedDomTests` · the page that asks for its key, the sign-in screen and the setup ceremony ([Amendment 21](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-21-2026-12--the-page-that-asks-for-its-key-the-sign-in-screen-and-the-setup-ceremony)): `Web.DomTests/GatesPseudoLocalisedDomTests` · the restore wizard's first five steps ([Amendment 22](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-22-2026-12--the-restore-wizards-first-five-steps)): `Web.DomTests/RestoreStepsPseudoLocalisedDomTests` · the restore wizard's review ([Amendment 23](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-23-2026-12--the-restore-wizards-review-its-plan-its-run-and-its-result)): `Web.DomTests/RestoreReviewPseudoLocalisedDomTests` · the snapshot browser ([Amendment 24](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-24-2026-12--the-snapshot-browser-and-what-a-kept-plan-and-a-resume-say-before-the-wizard-opens)): `Web.DomTests/SnapshotBrowserPseudoLocalisedDomTests` · removing a set ([Amendment 25](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-25-2026-12--what-removing-a-set-says-and-the-pages-ways-of-writing-english-gone)): `Web.DomTests/SetRemovalPseudoLocalisedDomTests` · the page declared in its words' language ([Amendment 26](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)): `Web.DomTests/PageLanguage` |
| [0238](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md) | A request is answered in the language its caller reads: a request names its caller's UI culture (contract 1.117), the service answers in it where it is a culture the machine knows or the pseudo-localised culture, and the console's host answers a browser in the language its page is given; the page marks a toast wholly made of such an answer as its words' language, from a service at 1.117; a notice keeps the language its message was said in (contract 1.118), and a job its detail's (contract 1.119), and a kept restore receipt its run's (receipt schema 14, contract 1.120), and the page marks each with it; what a snapshot keeps names none, and the page marks it as of a language not known, the backup's words of an earlier version told apart from the restore's (contract 1.121); a log record says its template's words apart from what fills them (contract 1.122), and the page marks the words as said in English, and what fills them and an exception's message as of a language not known; a destination's ledger keeps the language its last sync's and its last drill's words were said in (ledger schema 18), a row names its detail's and its drill's (contract 1.123), and the page marks them with it; the service's sentences quoting those words say them apart from their own, a set's warnings (contract 1.124) and an answer's lines (contract 1.125), and the page marks each part ([notes](#0238--a-request-is-answered-in-the-language-its-caller-reads)) | **Built** | `Api/Transport/RequestLanguage`, `Api/Transport/ServiceConnectionPump`, `Web/ConsoleWords`, `Domain/SaidLanguage`, `Application/NoticeStore`, `Application/JobStateStore` · `Api.Tests/RequestLanguageTests`, `Hosts.Tests/RequestLanguageServiceTests`, `Hosts.Tests/RemoteBindingTests`, `Web.Tests/ConsoleLanguageTests`, `Web.DomTests/ViewActionsPseudoLocalisedDomTests`, `Domain.Tests/SaidLanguageTests`, `Application.Tests/NoticeStoreTests`, `Hosts.Tests/NoticeCommandTests`, `Web.DomTests/NoticesPseudoLocalisedDomTests`, `Application.Tests/JobDetailLanguageTests`, `Hosts.Tests/JobsVerbServiceTests`, `Web.DomTests/JobsPseudoLocalisedDomTests`, `Repository.Tests/EndToEnd/RestoreReceiptLanguageTests`, `Hosts.Tests/RestoreReceiptFilesServiceTests`, `Web.DomTests/LettingGoPseudoLocalisedDomTests`, `Hosts.Tests/EarlierVersionPlanTests`, `Web.DomTests/RestoreReviewPseudoLocalisedDomTests`, `Diagnostics/LogRecordRenderer`, `Diagnostics.Tests/LogRecordPartsTests`, `Hosts.Tests/DiagnosticsCommandTests`, `Web.Tests/DiagnosticsRelayTests`, `Web.DomTests/DiagnosticsPseudoLocalisedDomTests`, `Application/DestinationSyncStore`, `Application/StatusModel`, `Application.Tests/DestinationWordsLanguageTests`, `Hosts.Tests/RecoveryDrillTests`, `Web.DomTests/DestinationRowPseudoLocalisedDomTests`, `Domain/SaidPart`, `Domain.Tests/SaidPartTests`, `Application.Tests/SetWarningsLanguageTests`, `Domain/SaidLines`, `Domain.Tests/SaidLinesTests`, `Agent/FanOut`, `Agent/ServiceCommandHandler`, `Hosts.Tests/LedgerQuotesLanguageTests`, `Retention.Tests/PeerRetentionTests`, `Web.Tests/RetentionApplyCeremonyTests`, `Web.Tests/SnapshotDeletionCeremonyTests`, `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests` |
| [0239](adr/0239-a-rebuild-of-published-source-is-the-same-bytes-wherever-it-is-unpacked.md) | A rebuild of published source is the same bytes wherever it is unpacked: a build that maps its paths maps them from the tree's root even where source control does not name it, so two archives unpacked at two paths build the recovery tool alike | **Built** | `ArchitectureTests/ReproducibleBuildTests` copies the tree as its archive to two paths, builds the recovery tool from each, and holds every output file to the same bytes; in the source-archive job it also rebuilds every project under src and holds all their files alike (Amendment 1); downloadable and signed release artifacts are the release pipeline's, which does not exist |
| [0240](adr/0240-a-backup-publishes-where-it-put-what-it-made.md) | A backup publishes where it put what it made, and a targeted rebuild reads there first: a placement hint in parts of at most 131 072 placements under hints/placement/, read by a targeted forensic rebuild once it has walked, each footer it leads to checked as any is; a compaction pass places what it moved (Amendment 1); a retention pass that deletes collects a part once no blob it names is stored (Amendment 2) | **Built** | `Repository.Format/Manifests/PlacementHint` · `Repository/PlacementHintWriter` · `Repository/ManifestBuilder` · `Repository/CompactionPass` · `Repository.Catalogue/Forensic/ForensicRebuilder` · `Repository.Catalogue/Forensic/ForensicScan` · `Retention/PlacementHintCollector` · `Retention/RetentionRunner` · `Repository.Catalogue/Catalogue` · tests: `Repository.Tests/PlacementHintCodecTests`, `Repository.Tests/PlacementHintTests`, `Repository.Tests/ForensicPlacementTests`, `Repository.Tests/ForensicScanWaitTests`, `Retention.Tests/CompactionCollectionTests`, `Retention.Tests/PlacementHintCollectionTests`, `Repository.Tests/PlacementPartCacheTests` |
| [0241](adr/0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) | A read of the journal fetches up to eight records at once and opens each in listing order; through a 30 ms round trip, 400 records read in 1.66 s rather than 13.0 s. Amendment 1: the window is shared, and the snapshot survey and its read of deletion requests fetch through it; 12 snapshots and 10 requests surveyed in 192 to 196 ms rather than 766 to 769 | **Built** | `Storage.Abstractions/ListingReadAhead`, `Repository.Index/Journal/JournalStore`, `Retention/StagingMark`, `Retention/SnapshotDeletion` · tests: `Storage.ContractTests/ListingReadAheadTests`, `Repository.Tests/Index/JournalReadAheadTests`, `Retention.Tests/SurveyReadAheadTests` |
| [0242](adr/0242-a-full-load-opens-eight-blobs-at-a-time.md) | A full load opens up to eight blobs at once and admits or skips each in listing order; through a 30 ms round trip, 14 blobs load in 221 to 227 ms rather than 1 376 to 1 407 ms. Since Amendment 1 the recovery tool opens eight blobs and reads eight snapshots at a time; 32 blobs load in 425 to 448 ms rather than 3 104 to 3 121 ms. Since Amendment 2 a catalogue projection and a publication survey read eight snapshots at a time; 10 snapshots project in 102 to 169 ms rather than 372 to 433 ms. Since Amendment 3 an index load reads eight deltas and eight checkpoints at a time; 40 deltas load in 237 to 317 ms rather than 1 345 to 1 441 ms. Since Amendment 4 a delta retirer reads eight checkpoints and eight settled deltas at a time; 64 settled deltas are judged in 402 to 432 ms rather than 2 236 to 2 257 ms. Since Amendment 5 a whole read holds no more than 16 MiB of listed bytes at once, and one larger is read alone. Since Amendment 6 a retirer deletes eight at a time, and a retirement of 64 settled deltas takes 653 to 679 ms rather than 2 479 to 2 494 ms | **Built** | `Storage.Abstractions/ListingReadAhead`, `Repository/RepositoryReader`, `Recovery/RecoverySession`, `Repository/CatalogueProjector`, `Agent/FanOut`, `Repository.Index/IndexLoader`, `Repository.Index/DeltaRetirer` · tests: `Repository.Tests/EndToEnd/BlobLoadReadAheadTests`, `Repository.Tests/EndToEnd/RecoveryReadAheadTests`, `Repository.Tests/EndToEnd/SnapshotReadAheadTests`, `Repository.Tests/Index/IndexLoadReadAheadTests`, `Repository.Tests/Index/RetirementReadAheadTests`, `Storage.ContractTests/ListingReadAheadTests` |
| [0243](adr/0243-a-targeted-forensic-rebuild-reads-the-snapshot-its-target-names.md) | A snapshot or file target reads the snapshot keys that name it, and the rest only when none holds it; a whole rebuild reads its snapshots eight at a time. Through a 30 ms round trip, a file target in 10 snapshots rebuilds in 585 to 697 ms rather than 868 to 976 ms. Since Amendment 1 the command line's restore of a snapshot's file reads the snapshot it names, and warns of no other | **Built** | `Repository.Packing/MetadataStoreKeys`, `Storage.Abstractions/ListingReadAhead`, `Repository.Catalogue/Forensic/ForensicRebuilder`, `Cli/CliApplication` · tests: `Repository.Tests/EndToEnd/ForensicSnapshotReadTests`, `Cli.Tests/RestoreFileSnapshotLookupTests` |
| [0244](adr/0244-a-sync-sends-eight-puts-of-a-phase-at-a-time.md) | A copy's and a convergence's push halves send up to eight puts of a phase at once, within 512 MiB of listed bytes, count and tell each answer in listing order, and finish a phase's puts before the next phase is listed. Through a 30 ms round trip, a first copy of 64 objects takes 380 to 413 ms rather than 2 189 to 2 224 ms. Since Amendment 1 a convergence's drop half deletes eight of a phase at a time, finishing a phase's deletes before the next phase down, and lets go 64 objects in 449 to 498 ms rather than 2 253 to 2 286 ms | **Built** | `Storage.Abstractions/ListingReadAhead`, `Replication/StoreToStoreCopier` · tests: `Replication.Tests/CopierPutAheadTests`, `Replication.Tests/CopierDeleteAheadTests`, `Storage.ContractTests/ListingReadAheadTests` |

---

## Where "partly" is doing work

### 0006 — the integrity guard is built, and one thing is deliberately not

Object identifiers, the keyed derivation behind them, the domain enumeration — and now the guard the enumeration was for.

`DedupTrustGate` decides every reuse, segments and metadata objects alike, and it reads **writer attribution first, domain second**. A segment this writer wrote is reused in every domain with no read at all, which is the literal text of FR-DED-002's acceptance: a second backup of an unchanged single-writer tree issues **zero** store reads, measured rather than asserted. Under `device`, the default, the writer's own copy is any live entry it published, whether or not it is the one the index's tie-break picks, which between two writers is the higher id's ([0008, 0017](#0008-0017--the-deltas-are-built-format-5-checkpoints-them-and-two-writers-are-ranked-by-id), [ADR-0006](adr/0006-object-identifiers-and-dedup-trust-domains.md#amendment-2026-10--a-devices-own-copy-is-one-it-holds-not-only-one-that-wins)). Another writer's object is refused under `device` unless the writer holds a live copy of its own, and referenced unread under an acknowledged `repository-unverified`. `repository`, which would fetch, decrypt and confirm it before referencing it, is refused by name, because no writer holds the content key. The confirmation it describes is the record read's own 04 §6 step 7, which every read performs.

**This is [C3](review/2026-08-architecture-review.md#c3--cross-device-deduplication-has-no-integrity-guard)'s remedy, present.** A record that reads and does not verify is written again from the bytes this device holds and reported as a damage finding against the object — detection at write time, while the source data is still there. [T-10](threat-model.md) is narrowed under `device`, not closed. A writer references only what it holds, but a restore reads the copy that wins the index's order, so between two writers it can read the other writer's copy of an object both hold, and a mismatched record there fails the read rather than restoring. The end-to-end tests in `Repository.Tests/DedupTrustDomainTests` hold the domains, and they are the only suite in the repository with two writers, because with one writer all three domains are indistinguishable by design.

**What is deliberately not built** is a durable home for verification outcomes. They live in the catalogue, so deleting it re-imposes the read once. The alternative was a repository object recording them — format surface frozen into v1 before anything consumes it, to avoid a cost that only exists in a multi-writer repository. [PT-12](review/2026-08-fix-pressure-test.md#pt-12--device-attribution-and-verify-on-reuse-state-live-only-in-a-disposable-cache) offered both and this takes the second; FR-DED-003's acceptance criterion was amended to say so rather than left claiming otherwise.

`FR-DED-004` is met: the publication pipeline refuses `repository-unverified` without the acknowledgement that turning it on means accepting another member can corrupt your backup, and the policy's own validation names the defect (`Repository.Tests/DedupTrustDomainTests`, `Domain.Tests/CapturePolicyValidationTests`).

### 0007 — device-specific facts live outside the manifest, and one of the two is built

ADR-0007's rule is that a manifest carries logical identifiers only, and its [amendment](adr/0007-logical-object-identifiers-in-manifests.md) settled what happens to the device-specific facts that rule excludes: they become separate optional objects per snapshot, so a manifest's bytes stay identical across devices and cross-device deduplication keeps working.

Two such objects are specified. The **source-identity hint** ([06 §11](../specifications/repository-format/06-manifests.md#11-source-identity)) is built — written by `PublicationOrchestrator`, read by `SourceIdentityLookup`, and consulted when the catalogue cannot say which prior version an inode belongs to. That is the case a catalogue rebuild produces, and without it a file renamed in that window would record no `parent_version` at all, losing its history permanently because a disposable cache was cold. Three end-to-end tests hold it: the rename keeps its ancestry across a rebuild, a file untouched for several snapshots still finds its ancestor when it moves, and deleting every hint costs exactly that ancestry and nothing else.

It is keyed by **source key** rather than by snapshot, and the difference is the whole of [Q21](open-questions.md#closed): one object per file version created, so per-snapshot cost follows what changed. The first shape named every file the snapshot contained and cost ~52 bytes per file every run — the growth NFR-PERF-005 forbids, and the reason that requirement could not be asserted on total store bytes until this changed.

A renamed file no longer pays for its move in reads either. `PriorManifestSource` resolves the prior version's location through the catalogue and opens that one blob through its recovery footer, so the publisher can fetch the prior manifest and rewrite it under the new name instead of re-reading the file — a handful of range reads in place of the whole file. It is best-effort: a manifest that cannot be fetched or decoded sends the file down the ordinary capture path and raises no finding. It also needs the catalogue, so after a rebuild the hints recover the ancestry and the content is read again, because a hint names an object and not its location.

The **placement hint** ([06 §10](../specifications/repository-format/06-manifests.md#10-placement-hint)) is specified and not built. It is a `MAY`, and the thing it accelerates — single-file emergency recovery without an index — has no implementation to accelerate yet; it is worth writing alongside that path rather than before it.

*2026-11:* that path now exists. A forensic rebuild can be targeted at one path of a snapshot (`rebuild-index --forensic --target-snapshot <id> --target-path <path>`, FR-MAN-010). It reads only the folders leading to the path, and then data blobs' footers in listing order until the path's content is located. The hint is what would order that scan, and it remains unbuilt (NFR-PERF-015).

*2026-12:* the scan reads footers eight at a time, and measured through a store with a round trip and scaled to scale M, it meets NFR-PERF-015 without the hint: 9.2 minutes at worst through 60 ms ([phase-0 §7](phase-0-benchmarks.md#7-time-to-the-first-restored-file-nfr-perf-015)). The hint would bring the worst case down to the average, and nothing waits on it.

*2026-12, later:* the hint is built ([ADR-0240](adr/0240-a-backup-publishes-where-it-put-what-it-made.md)). Each publication names, for each data object it created, the blob it put it in and that blob's length, in parts under `hints/placement/`, before its snapshot record. A targeted forensic rebuild reads every part once it has walked and opens the footers they name for its target before it lists any other, so a file's content is found where its backups put it rather than where the store's listing happens to reach it. Each footer is checked as any is, so a part that is stale, wrong or gone costs at most the footers it led to and leaves the rest to the listing. Nothing collects a hint yet, and compaction writes none.

*2026-12, later still:* compaction writes one ([ADR-0240 Amendment 1](adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-1-2026-12--a-compaction-pass-places-what-it-moved)). A pass names each record it moved in the blob it moved it to, under an identifier of its own, so once a sweep takes the drained blob a target that moved is still found through the hints rather than the listing. Nothing collects a hint yet.

*2026-12, latest:* parts are collected ([ADR-0240 Amendment 2](adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone)). A retention pass that deletes lists the parts before the blobs and, after its sweep, deletes each part that names no stored blob. The service keeps what each part names in its catalogue, so a part is read once. Identity hints are still not collected.

### 0008, 0017 — the deltas are built, format 5 checkpoints them, and two writers are ranked by id

The index the product writes is deltas and, at format 5, checkpoints that
carry them. Each delta carries its writer, sequence and predecessor, a skipped
number is closed by a void delta, and `IndexLoader` detects a missing number
rather than reading silence as empty. All of that is built and tested
(`Repository.Tests/Index/IndexPlaneTests`).

**Every delta is one a reader can open.** A backup used to put every record
it wrote into one delta. Past about 245 000 records that delta was over the
16 MiB a metadata object may be. It was written without complaint and refused
by every reader, so a rebuild, a drill, a restore source or an adoption lost
the backup's locations. A publication now cuts its entries into deltas at blob
boundaries, the cut compaction already made, and the publisher refuses any
index object over the bound. A delta written over it before the fix stays
unreadable; `rebuild-index --forensic` recovers its locations from the blobs'
recovery footers.

**A format-5 checkpoint carries its deltas, and a load reads them from it.**
The specified checkpoint, entries and watermarks of its own, was never
published. Format 5 replaces it
([0097](#0097--a-checkpoint-carries-its-deltas-and-a-load-reads-them-from-it)):
a checkpoint carries each delta it subsumes as its stored object, beside its
identifier, and nothing else. The loader opens each copy as it would the
delta at its key and fetches only the listed deltas no verified copy carries.
The service checkpoints a format-5 set after a committed backup once 64 deltas
sit outside every checkpoint. So:
- a full load of a format-5 set fetches its checkpoints and the deltas since,
  rather than every delta;
- a set below format 5 still reads every delta, and publishes no checkpoint;
- a carried delta is stored twice only until its checkpoint's writer
  publishes again; then staging, a metadata store and every local-path and
  object-store destination retire it
  ([0098](#0098--a-store-retires-what-its-own-checkpoints-carry)), and a peer
  does under a person's grant.

[ADR-0008 Amendment 1](adr/0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)
names six constraints a checkpoint must meet before the product publishes one:
- how its entries rank;
- whose writer they credit;
- what a watermark may stand on;
- a readable size;
- the blob digests and roots only deltas carry;
- a retirement that survives the copies.

Format 5 meets the first five, because a carried delta is the delta, and no
watermark or checkpoint entry is acted on. ADR-0098 meets the sixth everywhere
the hub reads and deletes itself, and at a peer under a person's grant
([Amendment 1](adr/0098-a-store-retires-what-its-own-checkpoints-carry.md#amendment-1-2026-10--a-peer-retires-under-a-persons-grant)).

**The gap patience runs out from format 4.** It is counted in generations.
Below format 4 the generation never advances, so a gap a service rebuild finds
stays unresolved and is never reported as damage. From format 4 every delta
carries an index generation, and a gap ages from the first later delta of its
writer until a rebuild judges it at 8
([0096](#0096--format-4-ranks-an-entry-by-its-index-generation)). The product's two rebuilds pass the
journal's accounting, so a number spent on a journal record, or on a blob an
intent named, is not a gap at all, even after a collector has removed the
blob ([ADR-0022](adr/0022-standalone-metadata-records-and-index-identifiers.md)
§Decision 7, amended). No rebuild's output can show that while the patience
never runs out, so `ArchitectureTests/IndexLoadAccountingTests` holds it in
the compiled code. Once generations move, it is what keeps a stopped
writer's journal records and blobs from reading as missing deltas.

**Precedence is decided by the writer id.** No entry carries a generation.
Every entry ranks at the generation, writer and sequence of its delta, and
that generation never moves, so the tie-break decides every relocation.
- **One writer:** sequence decides, and a compaction stands. A staging
  archive is single-writer by construction.
- **Two writers:** the writer id's bytes decide. An archive adopted by a
  machine that kept its own identity has two. A compaction published under
  the lower id would be undone by the next retention pass, so the compactor
  declines it. The blob is left whole, the dry run says why, and nothing is
  written (`Retention.Tests/CompactionCollectionTests`,
  `Hosts.Tests/CompactionRetentionTests`). A compaction under the higher id
  stands.
- **The reuse shortcut no longer follows the winner.** Under the device
  domain a writer's own copy is any live entry it published, so under the
  lower id it stores a changed file's unchanged segments once, as under the
  higher (`Repository.Tests/DedupTrustDomainTests`,
  [ADR-0006](adr/0006-object-identifiers-and-dedup-trust-domains.md#amendment-2026-10--a-devices-own-copy-is-one-it-holds-not-only-one-that-wins)).

[ADR-0017 Amendment 1](adr/0017-index-entry-supersession.md#amendment-1-2026-10--precedence-as-built-and-the-writer-it-favours)
records it. [Amendment 2](adr/0017-index-entry-supersession.md#amendment-2-2026-10--the-compactor-declines-a-relocation-that-would-not-stand)
records the stopgap: a writer publishes no relocation that would lose.
[Amendment 3](adr/0017-index-entry-supersession.md#amendment-3-2026-10--format-4-ranks-an-entry-by-its-index-generation)
records the fix, which is format 4's: an index generation on every delta, by
which an entry ranks first, so a relocation outranks what it relocates
whichever writer published either. Everything above about the writer id
deciding describes format-3 history, which ranks at 0
([0096](#0096--format-4-ranks-an-entry-by-its-index-generation)).

[Amendment 4](adr/0008-index-generations-and-checkpoints.md#amendment-4-2026-11--the-witness-counts-the-number-a-checkpoint-drew)
closes a gap the rollback witness had since checkpoints began to be
written. A checkpoint draws its number after the deltas it carries, and
until its writer's next run nothing else attests that number. So a writer
whose sequence file was lost just after a backup that checkpointed adopted
a head one short and handed the number out again. Nothing collided, since
every record's key is salted, but the proof obligation says no number is
reissued. The loader already read each checkpoint's writer and number for
gap accounting. It now keeps them, and the head counts them
(`InterruptionTests/SequenceRollbackTests`,
`Hosts.Tests/ObservedHeadAdoptionTests`). A state directory restored from an
image taken between a run's delta and its checkpoint was not covered until
[Amendment 5](adr/0008-index-generations-and-checkpoints.md#amendment-5-2026-12--a-destination-counts-the-checkpoints-the-archive-lacks): the fan-out pass now reads the cleartext prefix of each
checkpoint a local path or an object store holds and the archive lacks, and
counts the number this writer's drew (`Repository.Index/ObservedHead`,
`Hosts.Tests/DirectoryRollbackTests`). The ordinary pass reads no checkpoint,
since nothing deletes one and an archive that is not behind holds them all.
A peer was still witnessed from its inventory's journal keys alone until
[Amendment 6](adr/0008-index-generations-and-checkpoints.md#amendment-6-2026-12--a-peer-counts-the-checkpoints-the-archive-lacks):
the checkpoints its inventory names that the archive lacks are read for
their prefixes over the retrieval session, after the push, and no session is
dialled where the archive lacks none (`Agent/FanOut`,
`Hosts.Tests/PeerRollbackTests`). Another writer's checkpoint the archive
never holds was read on every pass until
[Amendment 7](adr/0008-index-generations-and-checkpoints.md#amendment-7-2026-12--a-checkpoints-prefix-is-read-once-at-each-destination):
what each prefix said is kept for each destination while the service holds
the archive open (`Repository.Index/CheckpointPrefixes`,
`Agent/ArchiveHandle`), so it is read once there, and a peer's pass dials no
session for it again.

### 0009 — the collector is built, and now so is compaction

The half that protects data came first: write-intent journal records, the intent lifecycle, and the rule that any component creating a blob publishes an intent first — including the collector, per [PT-3](review/2026-08-fix-pressure-test.md). Leases are advisory, as decided.

The collector now exists and reclaims space (`FallbackPlan.Retention`): `StagingMark` walks the protected closure, `StagingSweep` runs the signed-tombstone → grace-by-publication → revalidate → delete cycle, and the staging trim dropped historic data blobs every entitled destination verifiably held until [ADR-0233 Amendment 13](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed) removed it — see [0034](#0034--the-hub-fans-out-ages-and-trims) for the whole engine. Every deletion honours the intent survey, so the safety machinery finally protects against a process that runs. **Compaction** (architecture 07 steps 6–9) is built too, as [0067](#0067--the-rewrite-that-holds-no-key): the partially-live blobs the planner used to report as a stated backlog are now named rather than counted, and a `retention --apply` pass rewrites the ones worth rewriting. The intent discipline above is what makes that safe — a half-written compaction blob is covered by the collector's own step 4, so the thing that would delete it is the thing that protects it. For direct-ship sets ([ADR-0046](adr/0046-direct-to-destination-publication.md)) the retention traversal reads through the ship sink and per-destination convergence is the deleting half; the staging trim applies only while a staging archive exists.

**A backup's reuse is covered too** ([Amendment 8](adr/0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names)). An intent names the blobs a backup creates, not the ones it reuses, and a pass beside a backup of the same set could delete a reused blob. It condemned the blob from the snapshots already published, the backup's own intent ran out the grace, and the pass revalidated against snapshots it had read before the journal. Proving Phase 4 found it, and four rules now close it:
- `DedupTrustGate` refuses a blob that carries a tombstone, so the backup stores those bytes again.
- `RetentionRunner` reads the journal before the snapshots.
- A pass collects no blob while a backup of the set is in flight. That means a live intent inside its declared duration and the margin, or the service's word that the set's backup is queued, running or parked (`Scheduler.LiveBackupOf`).
- A refused snapshot delete holds back the blobs that snapshot reaches.

**Interruption at every write is proven.** A collection pass is killed in front of each write it makes, and so are a destination's convergence and a peer applying a retention instruction (and the staging trim was, until ADR-0233 Amendment 13 removed it); a compaction is killed after each of its steps. At every cut each snapshot still listed restores byte for byte, and the next pass finishes the work (`Retention.Tests/CollectionInterruptionTests`, `Retention.Tests/DestinationConvergenceTests`, `Hosts.Tests/PeerRetentionInterruptionTests`, `Hosts.Tests/CompactionRetentionTests`). The kill is a cancellation in front of the write, because the sweep reads every other fault as a refusal to report and carry on from. A resumed pass may clear a tombstone a pass sooner than an uncut one: the tail is counted from the tombstone's eligibility, which specification [11 §3.2](../specifications/repository-format/11-lifecycle-objects.md#32-what-a-collector-must-do-before-deleting) now says. The spoke's deletes are cut through `Agent/ReplicationResponder`'s `RetentionStoreDecorator`, and the service's compactions through `Agent/ServiceCommandHandler`'s `CompactionObserver`, both test hooks scoped to the flow that sets them.

**The intent margin is configured** ([Amendment 7](adr/0009-garbage-collection-safety.md#amendment-7-2026-09--the-skew-margin-configured)). Both surveys of the journal, the collector's pass and the check, added a fixed five minutes to an intent's declared duration. They now read `clock_skew_margin_hours`, a day when the configuration file states none, so a collector a day ahead holds an intent for its writer's whole declared hour once its generation has passed. Nothing a pass deletes can show the margin yet, because the key generation never advances and so no intent expires; a pass logs the margin beside that generation instead, and the check names it.

### 0011, 0018 — commit is per-replica, and there are now many replicas

The decision that a snapshot commits per destination rather than globally is in the publication model, and everything that makes it *matter* has since arrived with the hub-and-spoke arc: a set declares several destinations, the sync ledger (`Application/DestinationSyncStore`) carries per-`(set, destination)` state, and failure domains are compared by device identity (`Application/StatusModel`) rather than assumed — the PT-8 placeholder replaced. `Protected` is earned only by an in-sync destination outside the source's failure domain, which is ADR-0018's rule in force. Direct-ship sets ([ADR-0046](adr/0046-direct-to-destination-publication.md)) sharpen the same rule: each destination is a whole repository from its first byte, and the run-scope rules refuse to hand a destination a snapshot without its closure. What has no dedicated test yet is `FR-SNP-007`'s full five-state per-destination snapshot lifecycle; the ledger's coarser states stand in for it and the traceability matrix says so.

### 0012 — the contract is real; it has three providers

`Storage.Abstractions` defines the contract, `Storage.ContractTests` is a reusable suite any provider must pass, and `Storage.Local` passes it. This is the shape the decision asked for, and the shape is what protects the design.

It was one provider for most of its life, and a contract with a single implementation has not been tested by the thing it exists for: the second implementation that disagrees with it. Since 2026-10 there is one ([ADR-0091](adr/0091-an-s3-compatible-destination.md)). `Storage.S3` is a store on the far side of a network whose API differs from the contract in four places — a put overwrites, a range runs short, a delete of nothing succeeds, a body must be hashed before it is sent — and each is bridged in the provider rather than the contract, which did not change. It passes the same suite (`Storage.ContractTests/S3ObjectStoreContractTests`).

A third followed ([ADR-0093](adr/0093-an-azure-blob-destination.md)). `Storage.AzureBlob` speaks the Azure Blob API, which disagrees with the contract in places of its own: a create of a held blob is a 409, a range is asked in a header, and a listing resumes only from a marker the store made. Again each is bridged in the provider, and again the contract did not change. What the two network providers share went into the contract's assembly rather than being written twice: a store under a prefix that can name the folders beneath it (`Storage.Abstractions/IPrefixedObjectStore`), and a store that never answered told apart from one that refused (`Storage.Abstractions/StoreUnreachableException`). It passes the same suite under each of its credentials (`Storage.ContractTests/AzureBlobObjectStoreContractTests`). The record is still *Proposed*, and the revisit it set for itself once a second provider existed is now due.

**The capabilities are read now**, which they were not. Every reader of `StoreCapabilities` in the product asked for the maximum object size, and `ListingConsistency` was read by nothing at all — so two behaviours this record promised for a degraded provider (`Repository/StoreAdmission` Amendment 3 withdraws them) had never been built, and a store declaring no conditional create would have been admitted and would have answered `Created` to a put that overwrote. `Repository/StoreAdmission` now refuses by name at `Repository/RepositoryLifecycle`, split by whether the caller writes or only reads, and `Retention/CollectionPlanner` and `Retention/DestinationConvergence` refuse to reason from absence against a listing that may lag.

**And a store standing in front of others now answers for them.** `Agent/DestinationShipSink` forwarded the local metadata store's capabilities for a store whose blob reads and writes the destinations answer; `Storage.Abstractions/StoreCapabilities.Intersect` is the rule it uses instead — the weakest answer its targets give, with the archival-tier hazard the one member **or**ed rather than **and**ed. That change immediately found `Agent/PeerShipStore` and `Agent/PeerRetrievalObjectStore` declaring a zero maximum object size, by leaving the member at its struct default, which had every direct-ship run to a peer validating its capture policy against a ceiling of nought the moment anything read it. It is the second declaration of that shape this contract has caught in two slices, and both say the same thing: a capability nobody reads is a capability nobody has to get right.

**What that is worth, stated precisely, because a gate no provider can trip is easy to overrate.** The only provider promises everything the engine asks, so both refusals are reachable today only through `TestSupport/LaggingObjectStore` and `TestSupport/DegradedObjectStore`. What has changed is not that a bad provider is stopped — there is none — but that the contract's claims are now falsifiable, and one of them turned out to be false: a collection pass against a lagging snapshot listing condemned the newest backup's blobs and wrote the tombstones. Two obligations are recorded rather than closed: `Agent/DestinationShipSink` forwards the local metadata store's capabilities instead of intersecting them with its destinations', and collection on an eventually-consistent store needs a completeness witness the repository does not have.


**The revisit it asked for is made** ([Amendment 5](adr/0012-storage-provider-contract.md#amendment-5-2026-10--the-revisit-three-providers-and-the-faults-this-record-named)), and the decision is accepted. Three providers pass one suite, and the two network ones are held to every fault case the record named, each answered by a test or as not applicable. Two things the contract left unsaid are now said:
- **A resume token is its entry's key**, and `ListOptions.ResumeAfter` takes any key. Every store already worked this way, and the peer retrieval wire relies on it.
- **A refusal is told apart where a person's action differs.** A store that is busy or full is unavailable, as one that does not answer is (`Storage.Abstractions/StoreUnavailableException`). A quota is a failure with a notice (`Storage.Abstractions/StoreQuotaExceededException`).

Before this, a throttle that outlasted a request's attempts was recorded as failed. The revisit also found the deep sweep listing every blob for each segment it read: a circuit's requests grew with the square of the archive (`Repository/ReplicaSweep`).

**What remains** is the obligation Amendment 3 left, an attested witness that a snapshot listing is complete. Without one, a store whose listings may lag cannot be collected at. No served store is such a store: all three promise strong listings, and the two network ones are held to it through their APIs. The row stays partly built for that alone; nothing a served destination meets is missing.

**A local destination on a FAT32 or exFAT drive** ([Amendment 6](adr/0012-storage-provider-contract.md#amendment-6-2026-11--a-local-destination-on-a-drive-that-holds-no-links)) failed every backup at its second blob. The guard against a linked folder asked each folder on a key's path for its link; such a drive holds none and refuses the request, and .NET throws on the refusal. `Storage.Local/LocalFileSystemObjectStore` now asks only a folder carrying the reparse-point attribute, which every link carries. The whole provider contract runs on a FAT32 volume and on an exFAT one on CI's Windows runner (`Storage.ContractTests/Fat32LocalFileSystemObjectStoreContractTests`, `Storage.ContractTests/ExFatLocalFileSystemObjectStoreContractTests`).

**A local destination whose drive fills part way through** ([Amendment 7](adr/0012-storage-provider-contract.md#amendment-7-2026-11--a-local-destination-with-no-room-left-says-so)) answered as any fault: a staging sync read failed, and a direct-ship run dropped it as failed. `Storage.Local/LocalFileSystemObjectStore` now refuses a put the volume has no room for with `Storage.Abstractions/StoreFullException`, naming the object and leaving nothing spooled. `Agent/FanOut` and `Agent/DestinationShipSink` read such a destination unavailable, as the free-space floor already did before a run. A volume's user quota was not told apart then.

**A local destination over its quota** ([Amendment 9](adr/0012-storage-provider-contract.md#amendment-9-2026-12--a-local-destination-over-its-quota-says-so)) now is. A put the quota refuses, the platform's EDQUOT or Windows' storage-quota error, is `Storage.Abstractions/StoreQuotaExceededException`, naming the object and the volume and saying to raise the quota or keep less there, with nothing spooled left. A staging sync reads failed with the notice an object store's quota raises, and the next sync the destination takes whole resolves it; `Agent/FanOut` raises and resolves it through one helper for both paths. No test crosses a real quota, since root and an elevated account are not held to one, so `Storage.ContractTests/LocalStoreQuotaTests` holds each code the store reads to the platform's own message for it, on every platform the suite runs on. A quota a volume answers as a full disk is read as one.

**A store in front of others lists in key order** ([Amendment 8](adr/0012-storage-provider-contract.md#amendment-8-2026-11--a-store-in-front-of-others-lists-in-key-order)), as each of them does. `Agent/DestinationShipSink` listed its metadata and then each destination's blobs, and `Agent/PeerFilledObjectStore` its archive and then the peer's, so a listing of either resumed after a key could miss one sorting before it. Nothing resumed either, and the readers that list the whole of one bucket what they list. Both now merge their parts through `Storage.Abstractions/ListingMerge`, a key more than one holds listed once as the first lists it, and keep no set of every key listed so far.

**A local store lists as it walks** ([Amendment 10](adr/0012-storage-provider-contract.md#amendment-10-2026-12--a-local-store-lists-as-it-walks-one-folder-at-a-time)). `Storage.Local/LocalFileSystemObjectStore` walked every folder under a prefix and sorted every key before it gave the first, so a pass that read its listing in step with another's held the key set all the same: 33.3 MiB for a convergence between two local stores at scale M's object count. It now reads a folder when the listing reaches the keys under it and holds the names of the folder it is in at each depth, 8.2 MiB for that convergence, the most being the 77 000 shard folders under the data blobs. A folder no wanted key can be under is not read, and a folder that is a link, through which no read or put is allowed, is not entered. A pass between two local stores takes a quarter to two fifths less time; a listing read alone ends a tenth to a third later. `Storage.ContractTests/LocalStoreListingWalkTests` holds the walk; seven of its ten failed against the walk it replaced.

**A listing resumes after any string** ([Amendment 11](adr/0012-storage-provider-contract.md#amendment-11-2026-12--a-listing-resumes-after-any-string-not-only-a-key)), not only a key. Each provider already listed exactly the keys sorting strictly after whatever it was given, and the shared suite now holds it to that, resuming after a prefix and `~` (`Storage.ContractTests/ObjectStoreContractTests`). The copier's catch-all sweep resumes that way past each named range (`Replication/StoreToStoreCopier`). Amendment 5 had argued an Azure account with a hierarchical namespace harmless because the one listing resumed then held keys of one shape. The sweep resumes across every shape, so on such an account it can pass over a key under an unnamed prefix. That limit stood, with this reach, until Amendment 12.

**A store that cannot list in key order is refused** ([Amendment 12](adr/0012-storage-provider-contract.md#amendment-12-2026-12--an-account-that-cannot-list-in-key-order-is-refused)). The Azure provider refuses to list from an account with a hierarchical namespace, by name, and the contract stays as it was: every listing is in ordinal key order and holds only the provider's keys. So the limit Amendment 5 stated is closed by refusal, and supporting such an account is not built (`Storage.AzureBlob/AzureBlobObjectStore`). The S3 provider keeps the rule from a bucket's name: a directory bucket, whose listings keep neither the order nor the resume, is a defect of the address ([ADR-0091 Amendment 2](adr/0091-an-s3-compatible-destination.md#amendment-2-2026-12--a-directory-bucket-is-refused-by-name), `Storage.S3/S3Location`).

**A listing is held to its promises as it is read** ([Amendment 13](adr/0012-storage-provider-contract.md#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read)). The S3 provider speaks to any endpoint that speaks its API, and an endpoint the person names is under no suite. One that ignored `start-after` would have held the deep sweep at its first keys every circuit, and one that listed out of key order was read in step all the same: a sync to it reported the destination in step. Both object-store providers now read each listing through `Storage.Abstractions/ListingContract`. What a store sends at or before the point a listing resumes after is passed over, and a key at or before the one listed ahead of it ends the listing with an `IOException` naming the store and both keys, so a sync to such a store is failed with that sentence and deletes nothing (`Storage.ContractTests/ListingContractTests`, `Hosts.Tests/ObjectStoreDestinationTests`). The local provider makes its listing by walking in key order, and the stores in front of others merge listings already held, so neither reads one it did not make.

**So is a peer's** ([Amendment 14](adr/0012-storage-provider-contract.md#amendment-14-2026-12--a-peers-listing-is-held-to-its-promises-as-it-is-read)). The owner reads a peer's replica a page at a time and resumes after each page's last key, and it read each page as the peer sent it. A peer that sent a page again, ignoring where to resume, was asked for the next page without end. The adapter now lists through the same check, naming the peer by its destination and the address dialled, so such a page is refused at its first key (`Agent/PeerRetrievalObjectStore`, `Hosts.Tests/PeerListingOrderTests`). The name a refusal gives is held by a test of its form, since no peer of this build breaks the contract.

### 0014 — one format, and a refusal by name

Format 1 was withdrawn before any freeze ([ADR-0014 Amendment 1](adr/0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)), with no installed base
to migrate: the one live installation went through setup and only ever wrote
format 2. `Domain/FormatLimits` named one format version when this was written and now
names three — **4 at creation**, and 2 and 3 still accepted, all readable
([0052](#0052--the-record-blob-and-index-planes-are-built-and-the-compactor-they-were-for),
[0096](#0096--format-4-ranks-an-entry-by-its-index-generation)) —
and `Repository.Format/Descriptor/RepositoryDescriptorCodec` refuses a
descriptor stamped `1` as its own finding — *refuse, never misread* — naming
re-seeding as the remedy; `Repository.Tests/EndToEnd/RepositoryLifecycleTests` and
`Repository.Tests/Format/RepositoryDescriptorCodecTests` hold both halves.
Since [Amendment 2](adr/0014-format-versioning-and-stability.md#amendment-2-2026-09--a-repositorys-version-is-carried-by-two-objects)
a repository's version is carried by **two** objects rather than one — the
descriptor says what it was created at and a signed format-upgrade record says
what it writes ([0066](#0066--two-objects-carry-one-version)) — and the freeze
gate reads against every version a repository may hold, which after an upgrade
is both of them in one repository.

One fact is recorded because it looks like an error until it is explained:
format 2's symmetric containers — metadata blobs and standalone records —
still stamp `1` in their envelopes and associated data. (A format-3
repository stamps its metadata blobs `3`; its standalone records stay `1`,
because a standalone record is never inside a blob and so is never relocated.
`Domain/FormatVersions.ContainerVersion` is the one place that arithmetic
lives.) The symmetric
construction is the one format 1 defined and format 2 kept byte for byte, and
the stamp is authenticated data over bytes already on disk, so
`Domain/FormatLimits` carries it as `SymmetricFormatVersion` beside the format
version proper. The committed `fixture-repository-v2` is the guard: change
either and it stops opening.

### 0015 — the seam is the decision, and the seam is built

ADR-0015's decision was to isolate a legacy importer behind a boundary, not to write one. `FallbackPlan.Import.Abstractions` is that boundary, and phase 0's exit criteria proved it with a synthetic adapter feeding an arbitrary byte stream through the same pipeline ([roadmap](roadmap.md#phase-0--archive-engine-vertical-slice)).

No legacy reader exists and none should yet: it is phase 5 and gated on a legal review that has not happened. The row reads "partly built" rather than "built" so that nobody reads the seam's existence as the feature's.

### 0025 — decrypt-and-reseal, superseded for format 3

**The constraint this record protects is built and the mechanism it decided is not, which is why the row says Built and this section says which.** For format 2 the record ordinal stays in the AAD; `Repository.Tests/Index/IndexPrecedenceTests` holds the supersession rules, and `Repository.Tests/Index/CompactionIndexTests` is now the first thing in the product ever to *write* one.

What compacts is [0067](#0067--the-rewrite-that-holds-no-key)'s keyless rewrite over `Repository.Packing/BlobWriter`'s `AppendSealedRecordAsync`, not this record's decrypt-and-reseal. Format 3 superseded that decision ([0052](#0052--the-record-blob-and-index-planes-are-built-and-the-compactor-they-were-for)), and at format 2 it was never reachable in the first place: a service holds the structure key and not the content key, so re-sealing there needs a passphrase nobody is present to type. A format-2 set is therefore refused by name and pointed at `upgrade_set_format`.

**Amendment 2's twelve exit criteria are answered**, each by a named case: 1, 2, 3, 5, 6, 8, 9, 10 and 11 in `Repository.Tests/Index/CompactionIndexTests`; 4 and 12 in `InterruptionTests/CompactionInterruptionTests`; 7 in `Repository.Tests/EndToEnd/CompactedRestoreTests` and `Retention.Tests/CompactionCollectionTests`. Criterion 9 was not a formality — it caught `ForensicRebuilder` filing one delta per record against a ledger unique on `(writer, sequence)`, which dropped every record after a blob's first.

Four of those cases asked less than their criterion, and [Amendment 5](adr/0025-compaction-reseals-records.md#amendment-5-2026-10--the-criteria-held-as-written) holds each as written:

- 3 and 9 restore through an index rebuilt from the index plane, with no location fallback (`Repository.Tests/EndToEnd/CompactedRestoreTests`);
- 4 verifies every blob at every cut (`InterruptionTests/CompactionInterruptionTests`);
- 8 and 9 rebuild the index plane before and after the sweep (`Repository.Tests/Index/CompactionIndexTests`);
- 10 holds each delta to the budget it was given.

All passed as the code stood. [Amendment 6](adr/0025-compaction-reseals-records.md#amendment-6-2026-10--criterion-11-beside-a-backup) holds 11 against the service: a compaction beside its set's parked backup, the two one writer, leaves the backup committing and the newest snapshot restoring whole (`Hosts.Tests/CompactionRetentionTests`). It passed as the code stood too.

### 0026 — the shapes are captured, the POSIX traversal is handle-relative, and one gap is left

All ten shapes are built and tested: hardlink groups, the diagnostics vocabulary, capture-status triggers, special files, alternate streams, directory entries, the filesystem capability record, and the catalogue casefold key.

Special files were captured and never made again: every one fell to the executor's default case, though decision 4 said a restore recreates them where the platform can. The [2026-12 amendment](adr/0026-phase-1-capture-shapes.md) builds that for a FIFO, which needs no privilege on Linux or macOS (`Domain/SpecialFiles`, `Restore/RestoreExecutor`). It is made under the existing-destination policy as a link is, given its metadata by calls that name it and never open it, since an open waits for the other end, and counted restored. Its flags are not given, since Linux sets them through a descriptor, and its item says so. A socket and a device stay recorded. The plan cannot tell one special file from another, so on a target that makes FIFOs its line says which kinds are made (`Repository.Tests/RestoreFifoTests`). The recovery tool still skipped them all.

A [second 2026-12 amendment](adr/0026-phase-1-capture-shapes.md#amendment-2026-12-the-recovery-tool-makes-a-fifo-again) has the recovery tool make a FIFO again where the platform does (`Recovery/RecoverySession`). It has no policy, so a file or a link at the name is replaced as at a link's, and a folder there fails the entry alone. The FIFO is given its metadata by path, counted restored, and what did not land is named as for any entry; flags are noted as not given. A socket, a device, and a FIFO on Windows are skipped with a note. Building it found a gap the first amendment left: the executor's guard for a file the run restored itself, where the volume takes two names for one, covered files and links, so under replace a FIFO removed that file. Both restores now refuse the FIFO naming the file (`Repository.Tests/RecoveryFifoTests`, `Repository.Tests/RestoreFifoTests`); only a volume that folds names, as macOS's does, exercises that.

Two of them were only partly true until a coverage pass went looking. Failure reason 4, *changed during read*, was assigned and never produced by any code path; and a file deleted while it was being read was recorded as a clean capture, because revalidation returning "I cannot see it" short-circuited to "nothing changed". Both are fixed, and decision 2 carries an [amendment](adr/0026-phase-1-capture-shapes.md) saying which reading of "no complete read" it meant — the other reading would have made every backup of every machine with an active log file partial, and retention keeps no partial capture as a set's only survivor. `capture_status` still means exactly what decision 3 says, so nothing that consumes it moved. `Repository.Tests/AdverseCaptureTests` covers the mechanism and `Repository.Tests/LocalTreeAdverseCaptureTests` the outcome against real files, including the pair that records where POSIX and Windows genuinely differ: a file held without sharing, or deleted under the reader, is captured cleanly where the walk holds its own content descriptor and is not where capture goes by name.

The traversal underneath them is now handle-relative on POSIX (`Filesystem.Local/PosixDirectoryScope`, `Filesystem.Local/PosixHandleInterop`). Each directory is held open and its children are listed, stat'd, descended into, opened, and readlink'd by raw name bytes against that descriptor, with `O_NOFOLLOW` throughout — so the object that was classified is the object that is read, and revalidation stats the same handle rather than resolving the name again. An object carrying both a directory marker and a link marker is still classified as a link first, which is what keeps a junction from walking the scanner out of the approved root. Windows keeps the path-based walk and gains the identity check instead: a name that has come to mean a different object is recorded as `captured-identity-changed` and not re-read.

What is left is **capturing a POSIX name that is not valid UTF-8**, which the scanner can now open but the pipeline above it cannot carry: the relative path is a host string all the way through rules, the catalogue's path tables, and restore. [Specification 06 §4.3](../specifications/repository-format/06-manifests.md#43-what-name-must-contain) records why storing a lossy one would be worse than refusing it.

The **decision** that half of it depended on is now made rather than pending: where a host string is unavoidable, such a name renders **percent-encoded**, which is the only convention of the three considered that is lossless, valid UTF-8, and typeable back in. The remaining half is cost, and it is real — a byte-native relative path end to end means a catalogue schema bump, a receipt schema bump, byte-native rule matching, and native `openat`/`mkdirat` writes in a restore path that does not reference `Filesystem.Local` at all today. **Deferred past the format freeze deliberately**: the format needs nothing here, today's behaviour is a clean refusal rather than silent loss, and the freeze gate has no claim on it. Nothing will be built against a guess in the meantime, because the guess has been replaced by a rule.

### 0028 — the local binding, not the remote one

Recorded in the ADR's own [implementation status](adr/0028-service-boundary-and-deployment-topologies.md#implementation-status-2026-08) and not duplicated here. In short: writer-role exclusion, the versioned command contract, status aggregation, per-job progress, and a CLI that asks a running service and falls back to direct mode. The keystore unlock of §9 is retired ([ADR-0014 Amendment 1](adr/0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)): the service holds the write credential setup stores and nothing else. The remote binding — once a terminal refusal that bound nothing — now binds a real socket once an administrator names an interface; see [0030](#0030--the-socket-exists) for the transport it waited on.

The [restore pipeline review](review/2026-08-restore-pipeline-review.md) closed the gap that "falls back to direct mode" had hidden: the direct-mode restore was a second, uncontained implementation of the read path, and it now routes through the same `RestorePlanner`/`RestoreExecutor` the service uses — so ADR-0028 §3's "the same operation performs identically through either path" is enforced rather than asserted. The service also now carries the restore outcome across the contract and namespaces each run's displaced store.

### 0030 — the socket exists

Built, in `FallbackPlan.Protocol`: peer identity and fingerprints; the pairing ceremony's key agreement, transcript, short authentication string and confirmation signatures, **and the four messages that carry them**; the grant store, its pinning and revocation, and the destination's terms; frame encoding and refusal; session hello, accept and refuse; version selection and feature negotiation; and — after [Amendment 1](adr/0030-peer-identity-and-pairing.md#amendment-1-2026-08--authentication-moves-out-of-tls) — the channel-bound authentication that replaced RFC 7250, with a test that runs the man-in-the-middle it defeats.

And now **the transport that carries it.** `PeerTlsConnection` opens TLS 1.3 over TCP with the ephemeral certificate — a container for a per-connection key that authenticates nobody — and `PeerSessionDriver` drives the four-state machine over that real duplex stream: both authentication messages sent without waiting, each decoded frame admitted only in a state that permits it, every body length bounded before allocation, and every protocol violation answered with a stated refusal before the socket closes. A device's key persists in `<state>/peer.key` (`PeerKeypairStore`), so its identity survives a restart. `PairingCeremony` runs the ceremony over that stream, holds a confirmation that arrives before the local human has approved, and pins the grant only on mutual approval. The whole session and pairing layer is exercised over loopback TCP in `FallbackPlan.Protocol.Tests` — including the man-in-the-middle relay reproduced through two real TLS connections — and the ceremony is performed by two real operating-system processes in `FallbackPlan.Hosts.Tests`.

The service side binds it. `RemoteServiceListener` (in `FallbackPlan.Agent`) accepts on an interface named by an explicit administrative act — `fallbackplan-agent run --remote-interface <addr> --remote-port <n>`, off by every default — admits only a peer it has a grant for, and then runs the ADR-0028 command contract over the opened session through the same dispatch the local binding uses (`ServiceConnectionPump`). `RemoteServiceClient` (in `FallbackPlan.Cli`) is the paired console's other end, and the shipped CLI now drives it: `fallbackplan <verb> --connect <host:port> --fingerprint <fp> --state <dir>` routes `backup`, `verify`, `check`, `restore`, `snapshots`, `ls`, `status`, `sync` and `retention` to a remote paired service, naming the pinned service by fingerprint because a grant records a key, never an address. The two exit criteria this was blocked on now hold end to end in `FallbackPlan.Hosts.Tests`, through both the client directly and the CLI surface: an unpaired console is refused as `not_paired` while the local binding still answers, and a restore commanded from a paired console **writes on the service's machine** — the console is told the counts and the path, never sent the files.

And now the cargo the wire was built for: **peer replication** ([specification 03](../specifications/peer-protocol/README.md#documents)). Over an Open session, `ReplicationInitiator` (source) and `ReplicationResponder` (destination) move a repository's immutable objects — the source offers the repository, the destination declares what it already holds, and the source streams the rest in chunked frames, each object committed whole so an interrupted run resumes with no checkpoint. `RemoteServiceListener` routes on the peer's grant role: a peer entitled to store objects here speaks replication, a console speaks the command contract. The hub's fan-out drives it on every backup, and `fallbackplan-agent sync` drives it on demand — either way forwarding ciphertext the destination cannot read. `FallbackPlan.Hosts.Tests` proves it end to end over loopback: a source's objects mirror to a destination byte for byte, and the standalone recovery tool restores the original files from the replica — a source destroyed and recovered from its destination, the Phase-2 peer criterion in its first concrete form. `Hosts.Tests/AlternateSiteTests` now holds that criterion as an operator lives it — two live services paired by spoken invite, configured over the contract, the backup fanning out unattended, possession proven by the wire challenge, and both points in time restored after the source's archive is deleted, including a destination that was offline when the backup ran.

And after [Amendment 2](adr/0030-peer-identity-and-pairing.md#amendment-2-2026-08--the-pairing-lifecycle-completes-roles-on-the-wire-endings-announced-terms-enforced), **the storage roles are negotiated in the ceremony**: each side declares, on the wire, the role it will record for the other (spec 01 §2.2 key 7), both declarations ride the transcript — so an intermediary that altered who-stores-for-whom would alter the string the humans compare, pinned by a test — and both pair verbs take `--role stores-here|stores-for-us|both`, showing the peer's declaration at the approval prompt. A build predating the negotiated role is refused as malformed, with pairing again as the stated fix.

And the peering **ends as deliberately as it began**. `fallbackplan-agent unpair --to <host:port>` announces the ending over an authenticated session with the feature-gated `PeeringTermination` (spec 01 §3.1, type 10) before revoking locally — `--no-notify` skips the dial — and every revocation leaves a fingerprint tombstone (`revoked-peers.json`), so a hub that was away when its spoke ended the peering is refused `revoked`, not `not_paired`, at its next dial. Both deliveries — the announcement received, the refusal inferred — land as durable notices (`Application/NoticeStore`, `notices.json`) surfaced in `status` and the `notices` verb until a human acknowledges them (FR-DEST-008). The refusing side now lingers after writing any refusal, draining until the peer closes, so the refusal is read rather than purged by a transport reset — the difference between learning `revoked` and learning "broken pipe". Both directions are proven end to end over real sockets in `PeerReplicationTests`.

And the terms are now **enforced, not merely stored** ([specification 05](../specifications/peer-protocol/README.md#documents), completing Amendment 2): a destination attributes each replica to the peer that offered it (`Application/ReplicaOwnerStore`, `replica-owners.json`), refuses `terms_refused` at the object boundary when the peer's quota — its total across every repository it owns here, quota 0 declaring no ceiling — would be crossed, and refuses the new `storage_exhausted` (code 12) when its own storage fails, because quota is policy the lender chose and disk trouble is a fault the lender fixes. The source records the three stops distinctly: quota ⇒ failed with a durable notice, disk ⇒ unavailable and retried under back-off, wire ⇒ unavailable. Every hello from a destination carries its current terms for the authenticated peer, the source adopts them into its grant, and a narrowing raises a durable notice before the first refusal would (`Narrows()`, finally called). `pair --quota <bytes>` sets the ceiling at pairing. `PeerQuotaTests` proves all three stops end to end: refusal at the boundary with nothing partial, resumption when the ceiling lifts, and disk trouble told apart from policy.

What is left is the console features gated on the two open questions of ADR-0028 — streaming restored content to the operator (Q18) and per-operator identity on a shared console (Q19). Hub-planned retention against a spoke landed with the hub-and-spoke arc ([spec 06](../specifications/peer-protocol/README.md#documents), [0034](#0034--the-hub-fans-out-ages-and-trims)), and destination verification ([spec 04](../specifications/peer-protocol/04-verification.md)) landed with the Phase-2 close-out: every sync challenges a bounded random sample — the newest snapshot always included — a peer answers keyed range proofs over the wire, a local-path replica answers to direct read-back, and the sync ledger carries `verified_at`/`verified_sequence`/`verified_objects`/`verified_population` so `verified` in a status line is coverage and age from bytes actually read at the destination, never the destination's word. A failed proof marks the pair `Failed`, raises a durable notice, and withholds the success that would have advanced the trim gate.

### 0033 — the OS can own the process

Built, in `FallbackPlan.Agent`: the agent now behaves as a service the operating system starts and stops. `ServiceProcessHost` routes Ctrl+C and the `SIGTERM` that systemd and launchd send onto the one cancellation token the run loop and listeners already unwind cleanly — so a manager's stop is a clean shutdown (exit 0, writer lock freed) rather than the default terminate, proven by a test that spawns the shipped apphost and signals it. `WindowsServiceHost` bridges the Windows Service Control Manager through `ServiceBase` without adopting the Generic Host (ADR-0033). `ServiceUnit` and the `install` verb generate the registration an operator applies — a systemd unit, a launchd plist, or the Windows `sc.exe` commands, printed and never performed — from the same `--repo`/`--state` surface the agent runs with, so the unit cannot drift from the CLI.

Not built, and honestly so: the Windows SCM and launchd *lifecycles* cannot run on this Linux CI, so their live Start/Stop is verified manually while their testable parts — the generation, and the Windows adapter's cancel path — are unit-tested. Self-contained publishing and signed installers remain a Phase 4 concern; the generated artifacts reference whatever executable path is deployed.

> **2026-12 ([ADR-0033 Amendment 1](adr/0033-hosting-under-an-os-service-manager.md#amendment-1-2026-12--the-scm-lifecycle-is-tested-and-a-failure-says-so)).** The Windows lifecycle is no longer verified by hand. CI's Windows runner has a live SCM and runs elevated, and `Hosts.Tests/AgentWindowsServiceTests` drives the agent through it, registered by the commands `install` prints. Writing those tests found the SCM recording every stop as clean, exit code 0, however the agent ended. An agent that ends on its own now sets the exit code the SCM records: one refused at start, or refused the writer role, is a stopped service with exit code 1. The launchd lifecycle is still verified by hand.

> **2026-12 ([ADR-0033 Amendment 2](adr/0033-hosting-under-an-os-service-manager.md#amendment-2-2026-12--the-scm-is-told-apart-by-being-the-parent)).** The agent no longer takes a window station that is not interactive for the SCM. It asks which process started it, and hands itself to ServiceBase only when that is the SCM's own, in session 0. An agent a scheduled task or a remote shell starts used to print that a service cannot start from the command line and exit 0 having done nothing. It now runs its verb.

> **2026-12 ([ADR-0033 Amendment 3](adr/0033-hosting-under-an-os-service-manager.md#amendment-3-2026-12--a-windows-service-runs-as-its-own-virtual-account)).** `install` registers a Windows service named no account as its own virtual account, `NT SERVICE\<name>`, which needs no password, where the SCM ran it as LocalSystem. The printed commands grant it the state directory and the archives root before it starts, and an administrator reaches it ([ADR-0222](adr/0222-on-windows-the-local-binding-admits-the-services-account-and-the-administrators.md)).

> **2026-12 ([ADR-0033 Amendment 4](adr/0033-hosting-under-an-os-service-manager.md#amendment-4-2026-12--systemds-lifecycle-is-tested-and-a-paths--and--survive-the-unit)).** systemd's lifecycle is no longer taken as proven by the SIGTERM test, which signals the apphost directly. `Hosts.Tests/AgentSystemdServiceTests` runs the agent under CI's live systemd, from the unit `install` prints, in a step that runs the service-manager classes as root. Writing it found that the unit passed a path's `$` and `%` to systemd, which expanded them and ran the agent on another directory; `Agent/ServiceUnit.cs` now writes their literals. What keeps the row at **Partly built** is the launchd lifecycle, still verified by hand, and Phase 4's installers.

> **2026-12 ([ADR-0033 Amendment 5](adr/0033-hosting-under-an-os-service-manager.md#amendment-5-2026-12--the-launchd-lifecycle-is-tested-and-the-definition-names-the-runtime)).** **Built.** The launchd lifecycle is no longer verified by hand: `Hosts.Tests/AgentLaunchdServiceTests` runs the agent under CI's live launchd, from the LaunchDaemon `install` prints, in the root step. Its first run found that a LaunchDaemon never started the agent: the runner's runtime is one only `DOTNET_ROOT` points to, and a daemon starts without it. A definition for this platform now names the shared runtime the agent runs on (`Agent/ServiceUnit.cs`). With all three managers' lifecycles tested in CI, nothing this record decided is unbuilt; Phase 4's self-contained publishing and signed installers were a consequence it noted, not a decision it made.

> **2026-12 ([ADR-0033 Amendment 6](adr/0033-hosting-under-an-os-service-manager.md#amendment-6-2026-12--a-definition-runs-the-agent-not-the-host-that-loaded-it)).** A definition runs the agent, not whatever process ran `install`: run as `dotnet FallbackPlan.Agent.dll install`, it had printed a unit that started the dotnet host's own `run`. `Agent/ServiceUnit.cs` resolves the agent's apphost beside its assembly, or else the host and the assembly, and `Hosts.Tests/AgentInstallVerbTests` holds it in process, where the host is the test runner's.

> **2026-12 ([ADR-0072 Amendment 5](adr/0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** `install --snapshot-helper` prints a second service's definition, the snapshot helper's, from the same builders in `Agent/ServiceUnit.cs`, and its lifecycle is tested live under the same three managers. The rule that tells the SCM apart moved to `Domain/ServiceControlManager.cs`, which the helper's host asks too.

### 0034 — the hub fans out, ages and trims

> **Scope note:** this section describes the staging architecture — capture locally, fan out, age, trim. A set flagged `direct_ship` ([ADR-0046](adr/0046-direct-to-destination-publication.md), [see 0046 below](#0046--the-set-that-never-stages)) replaces the WRITE path: publication ships straight to the destinations and the agent keeps a metadata store, while the fan-out below remains its catch-up pump and the retention machinery reads through the sink.

The arc is built end to end; the sections below walk it in the order it landed. **Configuration schema v2** (`Application/ClientConfiguration.cs`, `Application/DestinationConfiguration.cs`): named destinations (the cloud kinds schema-reserved), per-set destination references with optional retention overrides; refuses a destination-less set, a dangling reference, and the v1 schema — the last with the migration in the message. Pinned by `ClientConfigurationTests`.

**Per-set staging archives** (`Agent/ServiceRuntime.cs`, `Agent/ArchiveHandle.cs`): the service takes an `--archives` root and holds one archive handle per backup set — opened lazily, created on the set's first backup, each with its own writer sequence, catalogue and spool, keyed on disk by repository id so the CLI's direct mode (`Cli/CliSession.cs`) names the same files for the same archive. Snapshots, restore, verify, check and status answer across every set's archive. `AgentPassTests` proves two sets get two independent archives with distinct identities.

**Fan-out to local-path destinations** (`FallbackPlan.Replication/StoreToStoreCopier.cs`, `Agent/FanOut.cs`, `Application/DestinationSyncStore.cs`): after each pass's backups, every `(set, destination)` pair converges on the transfer lane — the third `JobScheduler` lane (ADR-0029 amendment) — coalesced by job identity, retried under exponential back-off, every outcome durable in `destinations.json` (FR-DEST-003/004). The copier moves immutable objects in dependency phases — identity, blobs, metadata, snapshots last — so `StoreCopyOrderTests` can kill it after every possible put count and find a lagging-but-valid replica each time, and a re-run converges from the destination's own inventory. `AgentPassTests` proves a destination receives a byte-identical, independently openable archive; an offline destination is recorded `Unavailable` and catches up on a later pass with no command issued; two destinations both converge. **Peer destinations fan out the same way**: the pass pushes the set's archive over the replication exchange (peer-protocol 03) to the endpoint the configuration names under the grant the pairing pinned, recording unreachable and refused distinctly — `PeerReplicationTests` proves a peer converges with no command issued, byte for byte.

**The status matrix** (`Application/StatusModel.cs`, the ADR-0027 amendment made real): the derivation's input is per set, per destination — sync state and verification stamps from the ledger, kind from the configuration, and the four-value failure domain of FR-SNP-007 (declared `failure_domain`, or derived by kind: device-identity comparison for a local path, `same-site` for a peer, `independent` for cloud kinds — [ADR-0018 Amendment 2](adr/0018-replica-failure-domains.md)). `Protected` is earned only by an in-sync destination whose domain survives losing the machine; `Verified` additionally requires a proof covering what the sync delivered, and carries coverage and age. One laggard becomes a warning naming it, every supported destination behind or unreachable is `Degraded`, a reserved kind is a stated incapacity that never manufactures one. The command surface carries the matrix rows under each set's roll-up and the CLI renders them; `ApplicationServiceTests` pins the rollup table, `ServiceTests` pins the rows.

**The retention engine is built and proven against real archives** (`FallbackPlan.Retention`, the architecture 11 placeholder activated). `RetentionPlanner` selects with stated reasons — an absent rule keeps everything, `min_generations` is the floor the other rules cannot override (FR-GC-001). `ReplicationGate` holds any policy-expired snapshot a configured destination has not received, comparing publication sequences to the sequence each sync recorded at its start (`destinations.json` carries it) — never a clock — and a laggard beyond `deferral_days` turns the quiet hold into a warning (FR-GC-009). `StagingMark` surveys the store's own snapshot objects and walks the protected closure; `CollectionPlanner` produces the mandatory dry-run report, treats every intent-covered blob as reachable (FR-GC-003), keeps partially-live blobs whole as the stated compaction backlog, and lets any damage veto the entire pass. `StagingSweep` writes the signed tombstones of [specification 11 §3](../specifications/repository-format/11-lifecycle-objects.md#3-tombstone), waits out a grace counted in the writer's publication sequence ([ADR-0009 Amendment 5](adr/0009-garbage-collection-safety.md#amendment-5-2026-08--the-grace-generation-realised)), revalidates against a world read after the grace check, and only then makes the first production calls to `DeleteAsync`. `RetentionCycleTests` proves the cycle end to end: dry run deletes nothing, apply tombstones and still deletes nothing, the sweep after the next publication removes exactly the condemned snapshots, and the archive keeps walking clean and publishing. The surface is `fallbackplan-agent retention [--apply]` and the `RetentionCommand` on the service contract — dispatched on the writer lane, where it may run beside a backup of the same set, which is why a pass beside a live backup collects no blob ([ADR-0009 Amendment 8](adr/0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names)), with a hold past its deferral bound raised as a durable notice — and a paired console commands the same pass remotely through the CLI `retention` verb.

**Local-path destinations converge under their own policies** (FR-GC-010): fan-out and retention are one operation — `StoreToStoreCopier.ConvergeAsync` pushes a destination's keep-closure and deletes what its policy dropped, in reverse dependency order so an interrupted pass leaves a lagging-but-valid replica; the keep decision is the hub's plan (`Retention/DestinationConvergence`), never the replica's own reachability; staging-only lifecycle objects never replicate; and the gate holds staging expiry only for destinations whose own policy still keeps the snapshot — pushing one a destination would immediately converge away is futile, so it never gates. `DestinationConvergenceTests` proves two destinations of one set holding different ranges, both walking clean, with nothing re-pushed after a drop.

**Peer replicas age under the same plan** ([specification 06](../specifications/peer-protocol/README.md#documents), FR-GC-010): after the object exchange — whose inventory is the ground truth the drop-list is computed from — the hub sends the feature-gated `RetentionOffer` naming exactly the store keys the destination's policy dropped, snapshots first, and the spoke deletes exactly those and answers with the count. The floor is enforced at the spoke's own edge on ciphertext — it counts snapshot objects by prefix, subtracts the named deletions, and refuses the whole instruction below its granted floor — which is the one safeguard that holds when the hub is compromised. `PeerRetentionTests` proves both halves over real sockets: a peer converging to its keep-set with no command issued, and a floor-breaching instruction refused whole with the reason durable at the hub.

> **2026-12: the trim is removed ([ADR-0233 Amendment 13](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed)).** No set stages, and a converted set's archive is kept whole as its seed until it is retired. The paragraph below records the trim as it ran.

**Staging trims to the current generation** ([ADR-0034 §6](adr/0034-hub-and-spoke-destinations.md#6-the-costs-accepted)): every retention pass plans the trim and `--apply` deletes the HISTORIC data blobs every entitled destination verifiably holds — a reachable local-path replica probed key by key (`GetMetadataAsync` per blob), a peer trusted through its sync-ledger claim, anything unverifiable blocking everything it is entitled to. The newest snapshot's closure never trims (it is the dedup cache the next backup reuses against), all metadata stays, and both convergence drop paths condemn only keys staging still lists — a key only the destination holds may be a trimmed blob's last copy. The restore plan is honest about the other half: it follows each manifest's segment references and names the files whose data now lives only at destinations. `StagingTrimTests` proves the flagship (historic blobs trim, the set publishes on, convergence deletes nothing at the replica, the next pass trims what the next publication superseded) and every blocking rule.

**The operator surface caught up**: `sync [--set] [--destination]` converges declared destinations on demand — `SyncCommand`/`SyncResult` at contract 1.2, one transfer-lane pass per pair, answered from the refreshed ledger — as an agent verb and a remote console verb alike; `retention [--apply]` is likewise commandable from a paired console. `replicate` is gone (its pointer error names `sync`), and `ReplicationStateStore` went with it, superseded by the sync ledger.

Three postures are accepted and worth finding here rather than re-deriving: a peer's trim-time ledger claim rests on `SyncedSequence` alone, not the pair's current state — the same trust the replication gate holds, since a later failure does not unmake a completed sync (and a pass whose clock sits behind the last sync refuses the claim outright); the restore PLAN reports absence, never damage — a manifest that is present but will not read is verify's finding, and the plan passes over it; and minor-version feature probing does not exist yet, so a newer console's `sync` against an older service dies as a disconnect rather than a clean "this service is too old" — a known pre-1.0 limitation.

Nothing is still ahead in this arc: FR-DEST-007's destination-removal warnings, the last named remainder, landed with [ADR-0037](adr/0037-configuration-over-the-command-contract.md) — `delete_destination` refuses while referenced and otherwise names what remains at the address. Quotas are enforced with the peer slices — see [0030](#0030--the-socket-exists). The negotiated pairing role and the termination notices landed with the peer slices — either side's ending now surfaces durably on both ends, and a fan-out refused `revoked` raises the notice itself — see [0030](#0030--the-socket-exists).

**2026-12: the trim reached a direct-ship set's destinations.** The trim was planned and run for every set, and a direct-ship set's store is the sink, whose delete has reached every destination since the trimming drill. So a direct-ship set's applied retention, with its destinations' proofs current, took the historic data blobs every destination proved it held from those destinations, and a snapshot retention kept lost its data. `Retention/RetentionRunner` now plans no trim for a set whose store is not a staging archive, which `Agent/ServiceCommandHandler` tells it. `Hosts.Tests/DirectShipTests` holds it; it failed with "trimmed: 1 historic data blob(s)" before. Both mutants were killed: the runner planning a trim anyway, and the handler telling it every store is staging.

---

### 0043 — the engine logs, a client reads it, and every declared message is emitted

Built: the abstraction in all twenty-four projects, a `Log.cs` of `[LoggerMessage]` partials per project with allocated event-id ranges, and `FallbackPlan.Diagnostics` holding the ring (Bodu's `ConcurrentCircularBuffer`), the async rolling file and the redacting renderer. Every host now composes a real `ILoggerFactory`: the agent and the console through `FallbackPlan.Diagnostics`, the web console and the recovery tool through a forty-line console sink each, because `DependencyRuleTests` pins their closures and a project reference would break both. The two untyped `Action` delegates are **deleted**, not deprecated, and their fifteen call sites are typed and levelled.

The level is settable from three of its four sources: `--log-level` on every host, `FALLBACKPLAN_LOG_LEVEL`, and the `logging` object in `config.json` (schema 4 — level, per-category overrides, retention, file size, ring capacity). Precedence is decided in one place, `LoggingOptions.TryResolveLevel`, and a name nobody recognises is refused by name rather than ignored. The vocabulary itself sits in `Domain.Diagnostics.LogLevels` so a file and a flag cannot drift into accepting different spellings.

The client half landed too. Contract **1.15** — not the 1.13 the ADR named, since 1.13 went to first-run setup and 1.14 to the recovery kit — carries `get_diagnostics`, a paginated `read_log` and `set_log_level`, reaching a `fallbackplan logs` verb (`--level`, `--since`, `--tail`, `--follow`) and the console's seventh view. A paired console reads redacted and may not set a level at all. FR-SVC-010's row is filled in.

**Every declaration is called, and that is now a build rule.** Phase 2 declared 107 `[LoggerMessage]` messages and wired 46 of them; the other 61 read exactly like messages the engine emits while emitting nothing. They were frozen in `ArchitectureTests/LoggingShapeTests` as a register that could only shrink, and it has since been emptied — twelve declarations deleted with their reasons recorded in ADR-0043, several more reshaped where the declared message promised a count nothing computes or named something the code does not do, and the rest wired with a logger threaded from the host to the call site. The register and the "or is a known debt" half of the test are gone with it: the rule is simply that every declaration is called. Because a declaration having a call site does not prove a logger reaches it, `Repository.Tests/EnginePlaneLoggingTests`, `Replication.Tests/CopierLoggingTests` and the retention drill assert by event id that records arrive through real publications, copies and passes. `Hosts.Tests/CommandTraceLoggingTests` and `Web.Tests/SetupCeremonyLoggingTests` hold the two trace tiers to the same rule, through a real dispatch and real requests.

**And a sink that reaches the network was never covered.** `ArchitectureTests/LoggingShapeTests` proves only `FallbackPlan.Diagnostics` takes the concrete logging package, which stops a sink arriving as a dependency; it says nothing about a sink that posts records somewhere, because `System.Net.Http` needs no package reference. `ArchitectureTests/TelemetrySilenceTests` closes it, and in doing so closed a gap in the guard beside it: `DependencyRuleTests.AllSourceAssemblies` named twenty-one of the twenty-four `src` projects, omitting `Diagnostics`, `Replication` and `Retention` — the three with no `AssemblyMarker` — under a comment warning that a hand-picked subset is how an unguarded reference got in last time. The logging sinks were the assembly a telemetry rule most needed to cover and the one the list could not see.

### 0046 — the set that never stages

Everything the row names is held by tests, including the 04 §5.1 kill matrix through a two-destination sink (`Hosts.Tests/DirectShipFaultSweepTests`). The gate has since been discharged for local-path sets (ADR-0046 Decision 7's amendment): `direct_ship` rides the contract (1.23) and the console's set editor, a shape flip migrates in-process with its seed queued at once, the retention-with-trimming drill ran (`Hosts.Tests/DirectShipRetentionTests` — and caught the sink stopping sweep deletes at the metadata store, now fanned to the destinations under the replication gate's licence), and a **new set referencing a local-path destination is born direct-ship**. Verification was corrected in 2026-09 on two counts, both of which bit the default shape of a new local-path set. It never ran: challenges live in the sync path and `Agent/Scheduler` queues a pair only when there is something to copy, and a direct-ship set has nothing to copy the moment it converges — so a destination was challenged once and then never again. And what would have run proved nothing: the verifier compared the replica against `Agent/DestinationShipSink`, whose blob reads the destinations themselves answer, so with one destination it was a replica against itself. Challenges are now due on the age of the last proof, and a sampled blob is proved by being *opened* at the replica — its footer and a record's AEAD tag, evidence the destination never held the key to forge (`Hosts.Tests/DirectShipVerificationTests`). Retirement's gate was regated in 2026-09 (Amendment 2) after a live install could not use it: it demanded every non-lifecycle object staging held be present at a destination, and nothing carries an object no live snapshot reaches, so the archive was refused for ever and its disk space held. It now refuses only over a blob the live history reaches that no destination has, or a non-blob object the flip's migration never carried across, and names example keys instead of a bare count. What keeps the row at **Partly built** is one tail: the peer write adapter (a declared peer is a stated `NotSupported` ledger row for direct-ship; peer-only sets default to staging until it lands).

> **2026-09 ([0058](#0058--what-the-adapter-does-not-carry)).** That tail has landed: a peer is a ship target like any other destination. What keeps the row at **Partly built** now is that a peer-only set still defaults to staging, by ADR-0058 §9's decision, so the staging machinery has not retired. The row above says so; this note said otherwise until 2026-12.

> **2026-12 ([0233](#0233--every-set-ships-straight-to-its-destinations)).** That is no longer so, and the row is **Built**. No set stages: every set ships straight whatever it names, a staging set an older build left is converted as the service starts and drained once a destination holds its history, and the staging path no set can reach is removed. The row said partly built until this note.

**A run whose last destination drops now fails at once** ([Amendment 3](adr/0046-direct-to-destination-publication.md#amendment-3-2026-11--a-blob-the-store-will-not-take-fails-the-run-at-once-never-a-file)). It used to read the whole source first. A blob is sealed inside whichever file's capture fills it, so the refusal surfaced there, was taken for that file's failure, and named one file per blob as not captured. `Repository/ArchiveSession` and `Repository/ManifestBuilder` now keep each failure a blob's seal or upload raised, and `Repository/SnapshotPublication` lets those through. The run fails in the store's words, and the failure keeps its type.

### 0052 — the record, blob and index planes are built, and the compactor they were for

Under [ADR-0025](adr/0025-compaction-reseals-records.md) a record's key comes
from its blob, its nonce is its position in that blob, and its AAD binds that
position again — so a record cannot be moved without being opened, and
compaction is decrypt-and-reseal. Format 3 reverses all three: the key is
`HKDF-Expand(class_key, "fbp/record/v3" ‖ u8(object_type) ‖ object_id)`, the
nonce is drawn per record and carried in the record's prefix, and the AAD is
51 bytes without the ordinal. `Repository.Tests/Packing/RelocatableBlobTests`
copies a sealed record into another blob under a different salt, writer and
derived blob key, at a different ordinal, and reads it back;
`Repository.ConformanceTests/FixtureRepositoryV3Tests` does the same against
bytes frozen in the repository, which is the only version of that claim a
future reader can check.

**What is built.** `Domain/FormatVersions` holds the questions the code asks
of a version — including `ContainerVersion`, since a repository's version and
a blob's stamp are different numbers — and `Domain/FormatLimits` carries
`LatestFormatVersion` beside the creation default.
`Repository.Format/Descriptor/RepositoryDescriptorCodec` implements feature
`0x0003` and the rule that a format-3 descriptor must list it and a format-2
one must not. `Repository.Crypto/RecordKeyDeriver`,
`Repository.Packing/SealedRecordKey` and `Repository.Packing/RecordFraming`
are the record primitives; `Repository.Packing/BlobWriter` and `BlobReader`
are the blob plane, `AppendSealedRecordAsync` included. `Repository/ArchiveSession`
and `Repository/ManifestBuilder` stamp what the repository's effective version
says. **Format 3 is what the product creates** (it was then; format 5 was from [0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md), format 6 from [0184](#0184--format-6), and format 7 is since [0197](#0197--format-7)): `Domain/FormatLimits`'s
creation default moved to it and `Agent/ServiceRuntime.ArchiveFormatVersion`
stopped being a test-only seam ([0066](#0066--two-objects-carry-one-version)),
so `Cli/CliApplication`'s `init --format-version 2` is now the way to ask for
the older one rather than the newer. The one live installation is still format
2 and stays there until someone upgrades it — both formats are supported and
nothing pushes.

The index plane followed as
[ADR-0065](#0065--one-leaf-instead-of-the-blob): a format-3 delta publishes a
Merkle root per covered blob, which is what lets a peer be challenged for one
leaf rather than read back whole.

**And the compactor the whole design was for** is built over
`AppendSealedRecordAsync` as [ADR-0067](#0067--the-rewrite-that-holds-no-key),
with [ADR-0025](#0025--decrypt-and-reseal-superseded-for-format-3)'s twelve
exit criteria answered one by one. **What is not.** Nothing compacts a
format-2 repository, and nothing will: a service holds no content key, so
re-sealing there is not expensive but impossible. Format-2 repositories are
read in place forever, so there is no migration waiting to be run — the
remedy for a set that wants the compactor is the append-only upgrade
([ADR-0066](#0066--two-objects-carry-one-version)).

### 0053 — the claim is built, the shape is not

**Decisions 1–3 are built**, and building them changed two of them; ADR-0053's
[Amendment 1](adr/0053-peer-claim-and-configuration-recovery.md) is the record.
`Hosts.Tests/PeerClaimTests` is the drill: archive, configuration, state
directory, installation credential and device keypair all destroyed, a fresh
install paired afresh, and the replica claimed back and read from the
passphrase alone.

Two things the attempt found, worth keeping because they are the kind of thing
that gets re-derived:

**The claim key could not be what §1 said it was.** It derived from the
repository's master key, and a claimant that has lost the repository holds an
installation kit — no repository id, no key object, every key re-derived from
the passphrase and the kit's public salt. So the key is the *installation's*,
`fbp/claim/v2`. (`fbp/claim/v1`, off a format-1 repository's master key, went
with format 1 — [ADR-0014 Amendment 1](adr/0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze).)

**And then the kit went too** ([Amendment 2](adr/0053-peer-claim-and-configuration-recovery.md#amendment-2-2026-09--the-claim-takes-the-passphrase-and-nothing-else)),
which took the salt with it. The ceremony is two phases in one session: the
claimant opens with an empty `ReplicationClaimOpen`, the destination answers
`ReplicationClaimParameters` — the distinct KDF salts and costs behind every
replica here whose attribution carries a claim key, read from each replica's
descriptor and never the repository id or the sealing public key — and the
claimant sends one `ReplicationClaim` entry per pair. Argon2id runs in the
`claim` verb after the dial. A wrong passphrase at a peer reads as "nothing
claimable", by design.

**The claim can name no repository either**, for the same reason, and the owner
inventory cannot tell it one because that path is itself gated on attribution.
The claim public key is the selector: `Agent/ClaimResponder` re-attributes
every repository recorded against it and names them in its answer.

**§3's operator re-attribution is built** ([Amendment 3](adr/0053-peer-claim-and-configuration-recovery.md#amendment-3-2026-09--the-operators-re-attribution-is-a-stated-verb)),
for a replica attributed before the claim key existed by a machine that then
died — it self-heals on one more offer from an updated source, and otherwise
needs the destination's operator. `list_replica_attributions` and
`reattribute_replica` (contract 1.31), `fallbackplan-agent reattribute`, and
the console's Re-point control share `Agent/ReplicaReattribution`; the ledger
is the runtime's and the listener borrows it, so the re-point is served
without a restart. Refused by name for a replica that carries a claim key,
Owner-only, local callers only. §4, the set's shape in the kit, **will not
be**: there is no kit, and the shape travels in the archive itself
([ADR-0061](adr/0061-adopt-a-destinations-archives.md)), which is how a
claimed replica is adopted back under its original ids.

**A claim is now held** ([Amendment 4](adr/0053-peer-claim-and-configuration-recovery.md#amendment-4-2026-09--a-claim-is-held-until-the-destinations-operator-acknowledges-it)),
which is FR-DR-005 and the one decision of the superseded ADR-0070 this
record's ceremony did not have. A claim that moves an attribution records it
as awaiting acknowledgement and raises a notice before the claimant is told it
succeeded. Until the destination's Owner acknowledges it — contract 1.41's
`acknowledge_replica_claim`, `fallbackplan-agent acknowledge-claim`, or the
console's Acknowledge claim control beside the row and the notice — the
claimant's retention instructions are refused whole and nothing is deleted.
Reading, adopting and pushing are untouched. `Hosts.Tests/ClaimedReplicaRetentionTests`
runs it end to end: a rebuilt machine claims with the verb, adopts and
restores while nobody at the friend's end does anything, and its deletion is
refused until the operator acknowledges. The notice forced a fix on the way:
the listener had been raising notices into a second copy of the ledger beside
the runtime's, invisible to the running service and overwritten by its next
write. It now raises into the runtime's, which fixed the same loss for the
invite-redeemed and peering-ended notices (`Hosts.Tests/UnpairCommandTests`).

An earlier latent trap this record closed went with the kit: the kit codec
decided "is this an installation kit" by `version >= 2`, so the version number
meant both how new a kit is and which of the two shapes it has. The test was
made an equality, and the codec and its tests were removed with the kit
(ADR-0060).

**A defect the seventh member found in the sixth.** Adding the claim public key
to `Repository.Crypto/RepositoryWriteCredential` turned up two live faults the
reclaim key had left behind. The credential's two containers —
`Agent/WriteOnlyServiceState`'s stored provisioning and
`Repository.Crypto/WriteOnlyProvisioning`'s sealed envelope — each pinned one
exact total length, so widening the credential had made every bundle an older
build wrote unreadable; an installation would have reported its own credential
as damage, with no way back, because saving deliberately never overwrites. And
`ToBytes` always wrote the current shape with an absent member left zero, so a
round trip — which `RepositoryWriteCredential.Clone` performs on every open — turned
"no reclaim key" into 32 bytes of zeros, which a peer would have recorded
permanently and then demanded signatures under. Both are fixed: the containers
ask the credential how long it is, and a credential writes the shape it holds.

**A write-only installation is armed at setup** ([Amendment 5](adr/0053-peer-claim-and-configuration-recovery.md#amendment-5-2026-10--a-write-only-installation-is-armed-at-setup)).
Q23 asked how a service that never holds the passphrase arms disaster
recovery. It was written against the superseded token design, under which it
could not. The installation's claim key needed nothing new: setup puts its
public half in the write credential, and every offer publishes it.
`Hosts.Tests/PeerClaimTests` now takes the hard order:
- setup;
- the passphrase gone from the service;
- a peer paired, backed up to, and claimed back with the passphrase alone.

The token design's specification text had survived the merge that superseded
it (peer-protocol 03 §3.2.1, 07 §5.1–5.8, whose message numbers collided with
chunk possession and repair), and so had three code members nothing used. All
are removed, and inventory key 4 is reserved.

### 0054 — what the scheduled drill does not prove

Built, and deliberately narrower than the operator drill it sits beside. The
scheduled one restores a sampled file from a destination's own replica through
the same guided-restore verbs a person would use — its own store, its own
repository open, a catalogue rebuilt from its own index plane — so it proves
the read path is open for that destination, repeatedly, without anybody
remembering to ask.

It does **not** exercise the standalone recovery tool's dependency closure,
and cannot delete the state directory it is running out of. Both remain
[the committed recovery drill](../eng/recovery-drill.sh)'s, which is not
superseded ([ADR-0054](adr/0054-scheduled-restore-drills.md) §5) and which,
since [ADR-0060](adr/0060-the-passphrase-is-the-recovery-credential.md),
recovers from the destination and the passphrase alone.

Nor, on a write-only set, does it read content: the service holds no content
key, so the scheduled drill proves the road back as far as the sealed content
— the replica opens, its index and catalogue rebuild, every sampled file's
manifest and segment records are found — and records that as a pass with a
stated limit, on the ledger and the status matrix as `drill_limit` (contract
1.27), never as a failure ([Amendment 2](adr/0054-scheduled-restore-drills.md#amendment-2--a-drill-on-a-write-only-set-proves-the-road-as-far-as-the-sealed-content-2026-09)).
Damage before the content plane still fails and still raises the notice.
`Agent/RecoveryDrillJob`, `Hosts.Tests/RecoveryDrillTests`.
Since [Amendment 13](adr/0054-scheduled-restore-drills.md#amendment-13--a-drill-held-at-the-sealed-content-says-so-on-the-wire-2026-12)
the row and the matrix say whether a limit is the sealed content apart from
its words (ledger schema 17, contract 1.116), so the drill's words can be
translated. `Hosts.Tests/DrillContentSealedTests`.

A peer destination is drilled only on a cadence its source's operator writes
down for it, never by default, and under a byte cap ([Amendment 3](adr/0054-scheduled-restore-drills.md#amendment-3--a-peer-is-drilled-on-a-stated-cadence-and-under-a-byte-cap-2026-09)):
the read path across the protocol already existed — the drill opens its
source by destination name, which dispatches to the peer over the retrieval
session — and only the scheduler's kind filter kept peers out. The consent
question is answered on the source side, since a cadence is a standing cost
on somebody else's link; a file over the cap is left unsampled and said, not
blamed. `Agent/Scheduler`, `Agent/RecoveryDrillJob`,
`Hosts.Tests/PeerRecoveryDrillTests`.

A fourth answer was added by [Amendment 1](adr/0054-scheduled-restore-drills.md#amendment-1--an-interrupted-drill-is-not-a-failed-drill-2026-09),
and it is silence: a drill interrupted because the service is stopping records
nothing. It was written the other way first, and the cost of that was a false
"a restore drill could not bring back a file" notice every time a drill was in
flight at shutdown — the loudest thing the product says, about the most
ordinary thing it does. `Agent/RecoveryDrillJob` now translates a cancelled
command answer back into the cancellation it was, `Agent/AgentPass` waits for
the drill phase before tearing the runtime down, and `Agent/JobScheduler`
refuses work once it has stopped rather than posting to disposed semaphores.

[Amendment 4](adr/0054-scheduled-restore-drills.md#amendment-4--a-drill-that-did-not-complete-says-so-2026-09)
narrowed that silence to the case it was written for. The drill had kept it
for any cancellation or disposed object, and a fault inside a running
service ends a drill the same way: the SQLite pool race could dispose a
connection under a running drill, and it is the likeliest reading of one in
CI that left no trace. Now a drill says nothing
only when the service is stopping or its pass was cancelled. Anything else
is a drill that did not complete: it is recorded as a failure naming what it
was doing, it raises the notice, and the pair is drilled again an hour
later, the wait doubling while it keeps failing and never passing the
interval. `Agent/RecoveryDrillJob`, `Agent/Scheduler`,
`Application/DestinationSyncStore`, `Hosts.Tests/RecoveryDrillTests`.

[Amendment 5](adr/0054-scheduled-restore-drills.md#amendment-5--a-set-with-no-snapshot-is-not-drilled-and-a-failed-drill-is-checked-again-once-its-replica-has-synced-2026-10)
closed the other way a drill spoke falsely. The pass copied any set whose
archive existed, and a first backup creates its archive when it starts, so a
pass during that backup copied an empty archive, called the destination in
sync, and drilled it into a "drill-failed" notice that stood for thirty days.
The pass now carries only a set whose archive's catalogue lists a snapshot,
and the status reads such a set's destinations as awaiting its first backup
([ADR-0050](adr/0050-completed-run-record-and-drill-down.md) Amendment 2).
A failed drill no longer waits out its interval regardless: once a sync has
succeeded since it with no damage standing there, it is checked again on
the same back-off, so a notice raised in error, or about a fault since put
right, clears within the hour. `Agent/ServiceRuntime`, `Agent/Scheduler`,
`Agent/RecoveryDrillJob`, `Application/DestinationSyncStore`,
`Hosts.Tests/RecoveryDrillTests`.

[Amendment 6](adr/0054-scheduled-restore-drills.md#amendment-6--a-person-can-drill-now-2026-10)
lets a person drill a pair now: `run_drill` (contract 1.58), a button on
each destination row in the console, and a `drill` verb on both command
lines. It is the schedule's drill, recorded and announced as one, so a
passing drill clears the notice a failed one raised without waiting for the
schedule; the back-offs stay for the installation nobody is watching. A
peer with no stated cadence may be drilled by asking, and a pair with
nothing there to restore is said and not drilled. Every drill now goes
through one gate per pair, so an ask while the pair is being drilled joins
that drill and is told its answer, and a person's drill runs on the
service's lifetime, so giving up the wait does not cut it short.
`Agent/DrillFlights`, `Agent/RecoveryDrillJob`,
`Agent/ServiceCommandHandler`, `Hosts.Tests/DrillNowTests`.

> **2026-12 ([Amendment 7](adr/0054-scheduled-restore-drills.md#amendment-7--a-drill-says-what-its-restores-read-2026-12)).**
> A drill adds up what its sampled restores read from the replica, as each
> restore's answer has said since ADR-0075 Amendment 5, and a passing drill's
> words say it: "passed, 1 file(s) proved, reading 1863 byte(s)". The pair's
> row does not record it, so a scheduled drill's read is in no answer yet.
> Seven mutants were killed, one only once the test sampled more than one file.

> **2026-12 ([Amendment 8](adr/0054-scheduled-restore-drills.md#amendment-8--the-pairs-row-keeps-what-its-last-drill-read-2026-12)).**
> The pair's row now keeps what its last drill read, `drill_read_bytes`, for
> a drill that passed and counted something. The status matrix carries it at
> contract 1.108, and the console's destination row says it: "3 file(s)
> proved to the sealed content, read 1.8 KiB". A scheduled drill's read is
> seen at last. The command line's compact `drill:ok@date` does not show it.
> Ten mutants were killed.

> **2026-12 ([Amendment 9](adr/0054-scheduled-restore-drills.md#amendment-9--the-command-lines-status-says-what-the-last-drill-read-2026-12)).**
> The command line's `status` now says it beside a passed drill's date:
> `drill:ok@2026-12-06 (read 1863 bytes)`. A failed drill, a row that kept
> none and a destination never drilled give the token as before. Three of
> four mutants were killed. The survivor says a read beside `drill:never`,
> which no row can hold.

> **2026-12 ([Amendment 10](adr/0054-scheduled-restore-drills.md#amendment-10--the-command-lines-status-says-a-pass-with-a-limit-as-one-2026-12)).**
> The command line's `status` had said a pass with a stated limit as a plain
> `drill:ok`, against Amendment 2. Its token now says how far a write-only
> set's drill proved, `drill:ok@2026-12-06 (as far as the sealed content, read
> 1863 bytes)`, or `with a limit` for any other, and the limit's words go on a
> line under the row. Seven mutants were killed.

> **2026-12 ([Amendment 11](adr/0054-scheduled-restore-drills.md#amendment-11--the-command-lines-status-says-why-the-last-drill-failed-2026-12)).**
> A failed drill's words now go on a line under the row, `drill failed: …`.
> The token is unchanged. The words name no file, so they go where the
> status matrix goes. Three mutants were killed.

> **2026-12 ([Amendment 12](adr/0054-scheduled-restore-drills.md#amendment-12--the-diagnostic-bundle-carries-what-the-last-drill-read-2026-12)).**
> The diagnostic bundle's `status.json` now carries what each destination's
> last drill read, `drill_read_bytes`, null where the row kept none. Two
> mutants were killed.

### 0055 — what the split defends, and what it does not

Built on both planes. A tombstone signs under a reclaim key on its own
derivation domain; a write-only service's write credential is deliberately not
given that domain, so a service that can publish for ever cannot author a
deletion. Such a set still collects, under a grant sealed to the service and
zeroed with the run — a service compromised between runs holds nothing that
deletes. On the wire, the repository's reclaim **public** key is published on
the `ReplicationOffer` and recorded beside the attribution (recorded once,
never replaceable by a later offer), and each `RetentionOffer` page carries a
signature the destination checks against it.

Three limits, stated because the alternative is a reader inferring more:

- **The limit ADR-0055 §3 stated — an ordinary format-1 service gains
  nothing, because it holds the master key — has closed** with format 1
  ([ADR-0014 Amendment 1](adr/0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)): no service derives the reclaim key now, and the split defends
  every repository. The destination retention floor stays the safeguard that
  holds against a compromised *grant*.
- **A page signature does not bind the session.** Forgery and editing are
  closed; replay of a page captured inside an authenticated session is not, and
  [06 §4.1](../specifications/peer-protocol/06-retention.md#41-retentionoffer)
  says so rather than leaving it to be assumed.
- ~~**A destination keeps no signed record of what it deleted**, only the count
  it acknowledges.~~ Closed by [ADR-0063](adr/0063-deletion-receipts.md): the
  destination answers every instruction with a deletion receipt under its own
  device key, and both parties file it beside the tombstone's repository-plane
  record.

Every client that applies retention derives the grants where the passphrase
was typed, one per set ([Amendment 3](adr/0055-reclaim-authority.md#amendment-3-2026-10--a-grant-per-set-from-every-client-proved-against-the-archives-key)):
the console's Apply dialog through its own endpoint (`Web/ConsoleRestoreGate`),
the CLI's `retention --apply --passphrase-env <VAR>` against a running service
(`Cli/OperationGateway`), and the agent's own verb (`Agent/AgentHost`). Each
derives under the facts published for each set, once per distinct salt, proves
the derivation against the sealing key published beside them, and sends only
sealed envelopes. A passphrase that opens no set is refused by the client, and
without one `--apply` is refused naming what it needs; a dry run needs nothing.
The service proves every grant against the reclaim public key its archive's
credential carries before any set runs, so a wrong grant is refused even on an
archive with no tombstone yet, and a set the grants leave out is reported as
not applied (`Hosts.Tests/WriteOnlySetTests`, `Hosts.Tests/ClientModeTests`,
`Web.Tests/RetentionApplyCeremonyTests`). Until this, neither the console nor
the CLI sent a grant, so applying was refused from both.

The same run is where a write-only set's **peers** converge ([Amendment 2](adr/0055-reclaim-authority.md#amendment-2-2026-09--a-write-only-sets-peers-converge-under-the-grant)): the scheduled sync holds no authority to delete, so it pushes whole copies and raises a notice naming the grant, and the granted retention run pushes and instructs each peer under rules with pages signed by the grant — `Agent/FanOut` (`ConvergePeersAsync`), inside the run, before the grant is zeroed. Found when the peer retention fixtures moved onto a set-up installation: the scheduled sync had been sending the instruction unsigned, and the spoke refused it whole on every pass.

Two compatibility rules carry the migration, and both are the load-bearing
part rather than politeness. A repository written before the decision has
tombstones signed under the publication key and keeps verifying them that way;
the descriptor decides, so the choice cannot be downgraded per object. And a
spoke whose attribution carries no reclaim key cannot manufacture a verdict
from an absence, so it proceeds as it always did — which is why the
requirement is a negotiated feature rather than an assumption.

### 0056 — what a skip claims, and what checks it

Built. A pass over a pair the last one left level costs the publication
sequence read that establishes it: no listing of either side, where before it
listed the whole source namespace once per dependency phase and the whole
destination once more. A pass with work lists each phase under that phase's own
prefix, and releases the phase's key set when the phase ends.

A skip is a claim about a destination made without looking at it, so what
bounds it matters more than what it saves:

- **It expires.** Only a pass that read both inventories through stamps
  `last_reconciled_at`, and the stamp is good for a day. A destination that
  loses an object can therefore be wrong for up to that long, where every pass
  used to find it.
- **It is not the only thing watching.** Verification reads bytes at the
  destination on its own cadence and the drill restores a file from it. A pair
  that fails either stops claiming to be level, and a pair that is not level is
  never skipped — which is what actually caught the deleted blob in the test
  written to prove the expiry.
- **It cannot hide a migration.** A direct-ship set still carrying the staging
  archive it migrated from reads through on every pass, because its runs speak
  only for the objects they shipped.

Two inputs move without anything being published, and both are fingerprinted
rather than assumed: a retention window expiring with the clock, and a spare
released when the sibling it was held for catches up.

A pass between readings-through carries everything this build writes, and its
verification asks only about what it carried
([Amendment 1](adr/0056-incremental-reconciliation.md#amendment-1-2026-10--every-prefix-this-build-writes-is-named-and-a-pass-is-asked-only-about-what-it-carries)).
Until then the format-upgrade record was neither, and the sync after an
upgraded set's next backup marked its destination Failed for lacking it.

The reconciliation age is recorded and is **not** on the status contract, so no
surface yet says when a destination was last read through. That is an additive
contract change nobody has made.

What a pass with work costs was measured at scale M's object count in 2026-12
([Amendment 2](adr/0056-incremental-reconciliation.md#amendment-2-2026-12--what-a-pass-with-work-costs-at-scale-m),
[phase-0 §9](phase-0-benchmarks.md#9-a-sync-pass-at-scale-ms-object-count-nfr-perf-016)).
Over 87 063 objects, a pass carrying a newest run's 15 reads and puts those
15. A copy lists every object once a side to find them, 96 pages each, as a
copy with nothing to carry does. The convergence a destination with
retention rules is given lists each side twice, because its drop half lists
both again after the push, 192 and 187 pages, which misses NFR-PERF-016's
"once per side". A reconciling pass lists the source once more for each half
for its catch-all sweep, 88 pages each time. The phase whose keys are held,
`blobs/`, is 94 % of the archive: 15.5 MiB in a copy, 40.3 in a convergence.
Neither second listing has a cheap way out: a sweep of the gaps between the
named prefixes costs the local store a walk of its tree for each gap, and a
fingerprint cannot say whether the keep-set lost a key, which is what a drop
half would have to know to be left out. Neither is built.

Since [Amendment 3](adr/0056-incremental-reconciliation.md#amendment-3-2026-12--a-pass-reads-both-listings-in-step-and-holds-no-key-set)
a phase is answered by reading the two stores' listings in step, so no pass
holds a key set: 0.0 MiB at scale M where a copy held 15.5 and a convergence
40.3. A convergence's drop half reads the source only to confirm a key it
would drop, so one with nothing to drop lists the source once. Its listing of
the destination for the drop half remains, as does the catch-all sweep.

Since [Amendment 4](adr/0056-incremental-reconciliation.md#amendment-4-2026-12--a-reconciling-passs-catch-all-sweep-lists-only-what-no-phase-holds) the catch-all
sweep lists only what no named range holds. It stops at the first key a named
phase or a staging prefix holds and resumes after the prefix and `~`, so a
range costs it one entry and one listing request. A reconciling pass at scale
M's object count lists the source in 105 pages where it took 184, and a
reconciling convergence lists the destination in 200 where it took 279.
Between local stores a reconciling convergence takes 3.1 to 3.5 s where it
took 4.7 to 5.1. On an Azure account with a hierarchical namespace, which
lists in another order, the sweep could pass over a key under an unnamed prefix
that continues a named one's with `-` or `.`
([ADR-0012 Amendment 11](adr/0012-storage-provider-contract.md#amendment-11-2026-12--a-listing-resumes-after-any-string-not-only-a-key)).
Such an account is now refused before its first listing
([ADR-0012 Amendment 12](adr/0012-storage-provider-contract.md#amendment-12-2026-12--an-account-that-cannot-list-in-key-order-is-refused)).

Since [Amendment 5](adr/0056-incremental-reconciliation.md#amendment-5-2026-12--a-convergence-lists-again-only-the-phases-where-it-found-something-to-drop) a
convergence lists the destination again only for the phases in which its push
half met a key the policy drops. The push half asks the destination's listing
about each such key as it reads that listing in step, and the drop half lists
only the phases it noted. A convergence with nothing to drop lists each store
once, as a copy does. At scale M's object count it lists the destination in 90
pages with the delta where it took 186, and a reconciling one in 95 where it
took 200 and no longer sweeps the destination's namespace. A key that becomes
one to drop while a pass runs is dropped by the next pass. The drop half still
lists the source after the push in each phase it lists.

### 0057 — what resuming trusts

Built. A transfer cut inside an object now costs its tail rather than the whole
object, which on a domestic uplink is the difference between a large blob
eventually arriving and never arriving at all.

The trust question is the only interesting one, and the answer is that the
destination's claim binds nothing. It declares what it part holds and a digest
of exactly those bytes; the source hashes its own prefix of the same object and
compares; a mismatch sends the object whole. The destination cannot perform
that check itself — it holds no repository keys, and a store key is a keyed
rendering of an identifier rather than of the bytes — so the side that has the
object is the side that decides. A peer therefore cannot talk a source into
skipping bytes it has not proved it holds, and every disagreement lands on the
behaviour that existed before.

Three limits worth stating:

- **It is the peer wire only.** A local-path destination re-copies from local
  disk, where a restart costs seconds. Within the peer wire it is the fan-out's
  push that resumes. A direct-ship set has shipped to its peers since the peer
  write adapter ([ADR-0058](adr/0058-peer-write-adapter.md)), whose ship session
  withholds the feature by design: a run holds no object it could finish (see
  [0058](#0058--what-the-adapter-does-not-carry) below).
- **Staged bytes are charged to the peer's quota**, so a peer near its ceiling
  can be refused for an object it would previously have been admitted for.
  Uncounted bytes would be a ceiling that does not hold.
- **A resumed commit is assembled from two sessions' bytes.** The prefix is
  checked by digest and the tail by the session, so no part is unchecked — but
  the object is no longer the product of one uninterrupted read.

## By phase

| Phase | State |
|-------|-------|
| [0 — Archive engine](roadmap.md#phase-0--archive-engine-vertical-slice) | Complete; every exit criterion traced to a named test — the compaction criterion discharged by the compactor itself since [0067](#0067--the-rewrite-that-holds-no-key), rather than by its preconditions alone. One criterion is narrower than it reads: the catalogue is deleted and rebuilt from the deltas, because the test behind criterion 7 publishes no checkpoint; a rebuild through a format-5 checkpoint is shown by `Repository.Tests/Index/CheckpointBundleTests` ([0008, 0017](#0008-0017--the-deltas-are-built-format-5-checkpoints-them-and-two-writers-are-ranked-by-id)) |
| [1 — Snapshot and local repository](roadmap.md#phase-1--snapshot-and-local-repository-mvp) | Complete, both pushes |
| [2 — Peer-to-peer and the service boundary](roadmap.md#phase-2--peer-to-peer-backup-and-the-service-boundary) | Complete except deferred-not-planned items (LAN discovery, relay, bandwidth schedules, multi-instance console, Q18/Q19): service boundary on both bindings, peer protocol over a real socket, replication with recovery drill, roles/termination/quotas/retention via the hub-and-spoke arc, and destination verification (spec 04) with `verified` earned from read-back and the four-value failure domains (FR-SNP-007). The web UI, deferred at the phase close, has since landed as the local web console ([ADR-0036](adr/0036-local-web-console.md)) |
| [Hub-and-spoke arc](roadmap.md#the-hub-and-spoke-arc--multi-destination-backup-sets-built) | Built ([ADR-0034](adr/0034-hub-and-spoke-destinations.md)): configuration schema v2, per-set staging archives, local-path and peer fan-out, the status matrix, termination notices, quota enforcement, retention against staging, local-path and peer destinations, the staging trim, and the `sync`/`retention` operator verbs — see [0034](#0034--the-hub-fans-out-ages-and-trims). For a `direct_ship` set the staging half of this arc is replaced by the direct-to-destination row below |
| Direct-to-destination arc | Built ([ADR-0046](adr/0046-direct-to-destination-publication.md), [ADR-0047](adr/0047-backup-pool-and-priorities.md)): the ship sink and metadata store, destination-backed restore/verify/retention reads, migration and staging retirement, the pool with priorities and true suspend/resume, and the kill sweep — the trimming drill run, the flag on the contract and console, and new local-path sets born direct-ship — the peer write adapter landed as [ADR-0058](adr/0058-peer-write-adapter.md), and a rebuilt machine adopts a destination's archives back under their original ids ([ADR-0061](adr/0061-adopt-a-destinations-archives.md)), and a whole state directory rolled back is witnessed, protected and healed from the destination ([ADR-0062](adr/0062-the-destination-is-the-rollback-witness.md)); since [ADR-0233](adr/0233-every-set-ships-straight-to-its-destinations.md) every set ships straight and none stages; see [0046](#0046--the-set-that-never-stages) |
| [3 — Cloud object stores](roadmap.md#phase-3--cloud-object-stores) | Built as destination kinds behind the arc's fan-out and the ship sink: an S3-compatible store ([0091](adr/0091-an-s3-compatible-destination.md)) and an Azure Blob container ([0093](adr/0093-an-azure-blob-destination.md)), each synced, read back, repaired, drilled, adopted on a clean machine and restored from; their credentials sealed to the service; the requests each store was sent ([0111](adr/0111-a-cloud-destination-says-what-its-store-was-asked.md)); which objects a lifecycle rule may move ([0103](adr/0103-a-restore-plan-names-what-is-held-only-in-an-archival-tier.md)). Multipart uploads are not needed while a blob fits one put, and cost is not reckoned, since a price is the provider's |
| 4 — Retention, GC, compaction | Retention pulled forward into the hub-and-spoke arc; compaction ([0067](#0067--the-rewrite-that-holds-no-key)), deleted-file history ([0094](#0094--a-deleted-file-kept-for-a-declared-time)) and healing the staging archive from its destinations ([0095](#0095--the-staging-archive-heals)) are built since, and so is healing a peer's replica from a copy here ([0100](adr/0100-a-peer-replaces-what-its-own-check-finds-damaged.md)) — see [0025](#0025--decrypt-and-reseal-superseded-for-format-3) |
| 5 — Legacy archive import | Not started, gated on legal review |

---

## What keeps this true

[`eng/check-adr-status.py`](../eng/check-adr-status.py) refuses a build where an ADR is missing from the table above, where a row names an ADR that does not exist, where a state is not one of the four in the legend, or — the one that matters — **where a cited project, directory or type is not on disk.** It is the same discipline `eng/check-requirements.py` applies to the traceability matrix, adopted for the same reason: a status page nobody verifies becomes a status page nobody can trust, and the failure is invisible until someone acts on it.


### 0058 — what the adapter does not carry

Built. A direct-ship set ships to a paired peer over one replication session
held open for the run, which discharges [ADR-0046](adr/0046-direct-to-destination-publication.md)'s
last stated tail. A set whose backups live at a friend's house and nowhere
else no longer has to keep a staging copy of them on the machine they exist to
survive.

Three things it deliberately does not do, so nobody reads the row as more than
it is.

> **2026-12 ([Amendment 1](adr/0058-peer-write-adapter.md#amendment-1-2026-12--a-run-that-ships-straight-to-a-peer-hears-its-refusals)).**
> A run that ships straight to a peer now hears the peer's refusals as a
> sync's push does. They are recorded by their reason code and raise the
> push's notices, and a narrowing of the peer's terms is noticed at the run.
> The run also stops itself at the headroom the peer stated, at the object
> the peer would refuse. Before this, a quota-full peer that was a set's only
> destination left a run reported as having run with nothing holding it. A
> refusal the headroom cannot foresee is still read only at the close:
> [Q33](open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close).
>
> **2026-12.** Q33 is closed as option (c), as built: the maintainer kept
> ADR-0058 §7's behaviour. Such a run stands and the peer is recorded failed.

**It does not challenge.** A challenge is answered by the peer and judged
against bytes this side reads for itself, and a set shipping only to a peer
has none — the sink can offer the metadata plane it keeps locally and no
content at all. Sampling that population would prove nine small objects and
stamp the pair verified, which is the emptiness the verification-independence
work already found once. So the pass challenges nothing and **reads the
replica back** instead (§8 as amended): a sample of the blobs the spoke
declared, opened over the retrieval session, each proved by a record's AEAD
tag where the service can open one and by the **digest tier** where it cannot
— a write-only set's sealed data plane, hashed whole against the digest the
writer signed into the index. The ledger says which tier proved what
(contract 1.32). The read-back rotates through the peer's declared inventory
on the same cursor the local path walks, under a peer byte budget of its own.
A digest challenge on the wire, in which the peer hashes its own copy, was
considered and refused as a self-report the source cannot verify — the
answer is one the peer could have cached at receipt — so the bytes crossing
the wire stay the proof. The commitment that makes a cheaper challenge sound
was then built as [ADR-0065](#0065--one-leaf-instead-of-the-blob): at format 3
the index carries a Merkle root, the peer is asked for one **leaf** and its
authentication path, and the leaf's bytes — which a cached path cannot
supply — are what the source checks. A format-2 blob at a peer is still read
back whole.

**It does not read a peer outside a run.** A peer shipment is a live session,
not a directory, so `ReadOrder` still resolves local paths only. A catch-up
copy that would source bytes from a peer therefore has nothing to read; for a
mixed set the local sibling answers, and for a peer-only set there is nothing
to catch up to. Restores go the restore-source path, which is where a peer's
replica has always been read.

**It does not become the default for a peer-only set.** The boundary stops
refusing such a set for having a peer where a local path was demanded, and the
default stays staging, because for a set with one peer destination the staging
archive buys a capture that does not wait on the link, a resumable transfer,
and the second copy the paragraph above is about. Direct-ship is now a choice
that set can make, with three stated costs.

**It does not resume.** The ship session withholds `partial-object-resume`
([ADR-0057](adr/0057-resumable-object-transfer.md)) on purpose: a run holds no
object it could resume, because a run cut mid-blob seals a differently
identified blob the next time. Offering it would park prefixes against the
peer's quota for a week awaiting a second half that never comes. The fan-out's
own push still resumes, because it reads from a store that keeps its objects.

**It does not let a direct-ship set's retention walk** (2026-12,
[Q31](open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer)).
A set that names a peer and no local path has its folder trees at the peer
alone, and outside a run the sink reads no peer. Every retention pass reports
that the protected closure would not walk, with no rule configured too, and
lets nothing go. Keeping the trees on the machine, as a set of stores alone
does, was tried in a scratch build and is not enough: the retention reader
loads blobs from a listing, and a kept copy is never listed. Q31 lays out
the options.

> **2026-12.** Until Q31 is answered, the report says why beside what the
> walk failed on: `Agent/ServiceCommandHandler` adds a line naming the set's
> shape and Q31 where `Retention/RetentionRunner`'s report says the closure
> would not walk, held by `Hosts.Tests/DirectShipPeerTests` and
> `Hosts.Tests/RetentionWalkShapeTests`. The set's card says nothing yet.

> **2026-12 ([0232](#0232--a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here)).** The pass
> here walks: such a set keeps its trees on the machine, and the pass reads
> them by location and lets an expired backup go. The peer keeps a whole copy
> until its keep-set reads by location too.

> **2026-12 ([0232](#0232--a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here)).** The peer's
> keep-set reads by location, and the peer lets go of the snapshots its policy
> drops. It keeps every blob it was sent ([Q32](open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer)).

> **2026-12 ([0232](#0232--a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here)).** Q32 is
> answered as (a): the peer also lets go of a blob the catalogue places
> something in and the keep-set does not keep. A blob the catalogue knows
> nothing of stays.

### 0059 — the hole under the hole

Built, and it closed two things rather than one.

The expected half was replay: a signed retention page covered its own bytes,
which say who authorised an instruction and never when, so a page recorded from
one session verified in the next. It now covers the session identifier as well,
and that identifier cost nothing to obtain — every session already built the
material to authenticate with and threw it away.

The unexpected half was found writing the test for the first. The requirement
to sign was gated on a **negotiated feature**, and negotiation is an
intersection of what two sides offer, and a listener cannot require a feature.
So the party the check defends against decided whether it applied: a source
that omitted `signed-retention` from its hello had an unsigned, freshly
composed drop-list obeyed. That is forgery rather than replay, needing no
captured page and no reclaim key — only the device key a compromised
write-only service holds.

The fix is the durable fact the spoke wrote down for itself at first
attribution. If it holds a reclaim public key for a repository, it requires a
signature, whatever the hello said. [ADR-0055](adr/0055-reclaim-authority.md)
§4 had already made this argument on the repository plane and had not carried
it to the wire; [02 §6](../specifications/peer-protocol/02-session.md#6-feature-negotiation)
now states it as a rule of the protocol, because it is not about retention.

**What this costs.** An older commander signs the unbound encoding and a
current spoke will not accept it — accepting both encodings is accepting the
replayable one — so its retention is refused by name until it is upgraded. That
is a deletion not made, never a backup not taken, and it is the right way round
for a backup product.

**What was still not met, and now is.** `FR-GC-008` also promises signed audit
records, and this note used to say a destination kept no signed record of what
it deleted — that a receipt would be a different artefact under the
destination's own device key, with its own lifetime and reader. It is, and it
exists ([ADR-0063](adr/0063-deletion-receipts.md)): filed under
`<state>/receipts/deletions` at both ends, read by `receipts`.

### 0045 — the product can say who is acting

Built. The console's authority used to be a bearer token minted per run, so everyone holding the URL was indistinguishably "the operator" — no action attributable, no single person revocable — and the local socket authenticates a *uid*, which is a fact about a process rather than about a person. Contract **1.16** adds login, resume_session, logout and the four account verbs behind a decorator built per accepted connection.

The ADR settles what the build has to honour: person-identity sits **inside** an already-authenticated channel, so [ADR-0028](adr/0028-service-boundary-and-deployment-topologies.md) §5's "no password, no token file, no port" is amended rather than reversed — no new listener, no credential needed to reach the socket, and a session that lives only in memory precisely because a token file is the failure mode §5 named. `PasswordHash` goes in `Repository.Crypto`, where Argon2id already lives and is cross-verified each CI run, rather than widening the two-assembly third-party-cryptography allowlist. Repeated failures throttle and never lock, because for a backup product being denied your own backups by someone else's deliberate failures is the worse outcome.

Three things the build corrected in the decision, each recorded as an ADR amendment. A session cannot ride a connection — the web console opens a fresh one per relayed request — so it is minted once and *presented* by a connection through `resume_session`. Enforcement engages only once an installation has accounts, because refusing everything without a session bricks an existing installation on upgrade and leaves no door for the first account; `describe_service` reports `users_required` instead. And the browser holds a viewer's session rather than the console process, or one console would make every action attributable to whoever signed in first.

The key-material canary caught six new contract members and was right to; they are carved out by exact name in the shape ADR-0042 established, with a second test that each carved-out name still exists and is still a string.

The 2026-12 amendment reads a contract version as two numbers. The
console's sign-in decision compared it as text, so a service at 1.100
would have read as older than 1.16, and a refused browser's sign-in
screen would have gone away every thirty seconds.
`Web.DomTests/SignInDomTests` holds a service at 1.100.

The second 2026-12 amendment marks a refusal for want of a session on the
wire, at contract 1.115. The console and two agent verbs knew that refusal
by its English words, which a translated message would no longer hold.
They read the mark now, and the console reads the words only from an older
service.

### 0060 — the passphrase is the recovery credential

Built, as the last slice of the format-1 withdrawal, and the register's
shortest way to say what changed is what a person must now keep: **the
passphrase, and knowing where the backups are.** Nothing else.

The recovery tool opens an archive from the passphrase and the archive's own
descriptor — `Recovery/RecoverySession` through
`Repository.Crypto/WriteOnlyDerivation`'s `TryDeriveVerified`, the one
derive-and-compare gate the engine, the console and the tool now share, placed
in Crypto because the tool deliberately links no engine. Its usage is
`open | snapshots | restore --repo --passphrase-env`; `--kit` is refused by
name. Event 3100 records the descriptor read.

Everything the kit touched is gone rather than dormant: the kit format, codec
and text form in `Repository.Format`, the factory, the conformance vectors and
fuzz seeds, `specifications/recovery-kit`, the CLI's `key-export`, the setup
verb's `--kit-output`, the console's kit step, rebuild endpoint and
Maintenance card, `confirm_recovery_kit`, `kit_status`, `kit_confirmed_at`,
the `kit_required` state, `recovery-kit.confirmed` and
`installation-public.json`. Contract 1.31 admits the removals under the
pre-release rule.

`eng/recovery-drill.sh` is rewritten to the sequence the record describes —
setup, two direct-ship sets, the machine destroyed, each archive opened,
enumerated and restored byte-identically from the destination and the
passphrase, a wrong passphrase and a foreign passphrase refused, a `--kit`
refused by name — and is green on the Release binaries.
`Hosts.Tests/RecoveryHostTests` and `Repository.Tests/PassphraseDrillTests`
are the in-process halves; `Hosts.Tests/PeerClaimTests` is the peer half,
through [ADR-0053 Amendment 2](adr/0053-peer-claim-and-configuration-recovery.md).

**The follow-up the record named is built as [ADR-0061](adr/0061-adopt-a-destinations-archives.md):**
a rebuilt machine pointed at an existing destination discovers what it holds
and adopts each archive under its original ids, resuming rather than
re-seeding — see [0061](#0061--the-rebuilt-machine-resumes). What a person
must still know is *where* the backups are: a forgotten destination is a
passphrase that opens nothing they can find.

### 0061 — the rebuilt machine resumes

Built, over six commits, and the drill is the shortest way to say what it
does: `eng/recovery-drill.sh` step 8 destroys the machine, sets it up again
under the same passphrase and a new salt, points it at the vault with no sets
declared, and the service discovers both archives by descriptor, adopts each
under its original ids from the shape the archive records, and backs both
sets up again — fourteen kilobytes into the same two archives, not the
history.

The archive carries the set's shape since this record: policy-manifest keys
10 `roots`, 11 `set_name` and 12 `schedule`
(`Repository.Format/Manifests/PolicyManifest`), optional, with the nine-key
form byte-identical for every archive written before. Adoption
(`Agent/ServiceCommandHandler.Adoption.cs`) proves the envelope's derivation
against the descriptor before it writes anything, rebuilds the catalogue at
the runtime's real path over the replica, copies the metadata, resumes the
archive's writer identity when nothing here has published
(`Application/LocalState`), stores the credential, appends the set as
direct-ship and seeds the ledger at the replica's own head. The console
derives in its own process against the discovered row
(`Web/ConsoleRestoreGate`); the CLI's `discover` and `adopt` speak to the
service, and its routed restore derives the grant per set
(`Cli/OperationGateway`), because an adopted set keeps the salt its archive
was born under. At a peer the owner inventory is the enumerator and the
retrieval session the store; nothing below the resolve step changed for it.

Not recorded, on purpose: priority, destinations, and a destination's
retention override (FR-DEST-006); the set's own retention is, since
Amendment 1 (FR-DR-006). Not guessed at: a recorded root missing on this
machine is flagged and left for the person to re-point or restore into.

**Amendment 2: shown, then confirmed (FR-DR-009).**
- `preview_adoption` runs adoption's steps up to the key proof, reads the
  recorded shape through a catalogue in a scratch directory, and writes
  nothing to the state directory.
- It answers with each root's recorded path, flagged where it does not
  resolve here, the retention the set would delete by, and what adoption
  would say about this installation.
- It also answers a confirmation: a digest of what it showed and of the
  archive's newest snapshot.
- `adopt_archive` refuses without one (contract 1.42, deliberately not
  additive), and refuses one the archive has since moved on from. A root
  re-pointed at confirmation is the path captured from.
- The CLI's `adopt` previews, and adopts only with `--confirm`.
- The console's one secret-bearing endpoint answers in two phases
  (`Web/WebConsoleHost`).
- The drill runs the preview before it adopts.


### 0062 — the destination is the witness

Built over four commits. The row this closes had been Unproved since the
proof-obligation table was written: for a direct-ship set the catalogue, the
sequence file, the sync ledger and the metadata store all live in the state
directory, so a rollback of the whole directory rolled the witness slice 3.2
built back with it. The destination did not roll back, and its journal keys
carry this writer's sequence in the clear.

The allocator is the detector (`Agent/FanOut`): once the replica store
exists, the pass reads the destination's journal head for this writer
(`Repository.Index/ObservedHead`'s `JournalHeadAsync` — one listing, no
reads, no key; since ADR-0008 Amendment 5, `WitnessHeadAsync`, which adds
the number each checkpoint the archive lacks drew, read from its 72-byte
prefix) and offers it to the writer sequence, which only ever rises
and answers `Adopted` only for a number the writer has not yet allocated.
Per writer, so a second device's progress never reads as this one's
rollback; before the reconciliation gate, whose ledger rolled back too. A
detecting pass computes no keep-set — so nothing is converged or spared —
reads through, and raises `destination-ahead:<set>:<destination>`, never
auto-resolved.

A direct-ship set is then healed in place (`Agent/ServiceRuntime`'s
`HealFromDestinationAsync`): the destination's metadata copied back with the
if-absent copy adoption uses, the catalogue rebuilt over the live handle
(`Agent/CatalogueRebuild`, whose every write is an upsert), and the writer
moved past what the healed archive attests. The trigger is the metadata
plane — the destination's journal head above the local store's — so a heal
that failed is retried on every pass, which a trigger keyed on the
already-moved sequence never would be. A staging set was protected and told,
not healed, until [Amendment 2](adr/0062-the-destination-is-the-rollback-witness.md#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09):
what it lacks is content, and the next converging pass would have trimmed
the destination to a keep-set the rolled-back archive could see. It is now
healed too — `ServiceRuntime.CopyBackAsync` copies the destination's newer
history in publication order, blobs before the manifests that reference
them, every put if-absent, and the staging arm admits exactly the data
blobs the closure of the snapshots the archive lacks lives in (walked at
the destination with the same `StagingMark` convergence uses) plus every
metadata blob, so what staging retirement shed never comes back. A
destination snapshot that will not decode fails the heal rather than
narrowing it, which keeps the pass from converging. Over a peer the same
copy rides the retrieval session, and `Agent/PeerRetrievalObjectStore` now
serves any read one chunk at a time, which restore inherits.
`Hosts.Tests/DirectoryRollbackTests` holds the heal, the bound and the
ordering; `Hosts.Tests/PeerRollbackTests` the same over the wire with a
blob longer than one chunk, byte for byte.

`Hosts.Tests/DirectoryRollbackTests` is the drill, with the state directory
copied aside between two backups and put back; one fixture fact is worth
keeping — a backup run stamps the ledger with its scheduled time, so a sync
stamped with the real clock records an earlier success and the sink refuses
the destination as one that missed a run.

A peer is witnessed too, and more cheaply than the record expected
([Amendment 1](adr/0062-the-destination-is-the-rollback-witness.md#amendment-1--the-peer-is-a-witness-too-from-the-inventory-it-already-declares-2026-09)):
every push already reads the peer's complete inventory, journal keys
included, so the head is a fold over keys in hand. What mattered was the
order inside a push — the retention instruction is decided before the
inventory arrives — so `Agent/ReplicationInitiator` takes a hook invoked
between the inventory and the first filtered object, and a pass that adopts
the head withholds convergence for the session on the scheduled sync and on
the granted collection run alike. The harm on this path is a shared blob
dropped by a granted run under a rolled-back keep-set on a mixed set, and a
journal that silently diverges; `Hosts.Tests/PeerRollbackTests` holds both.
The heal dials the retrieval session and hands `HealFromDestinationAsync` a
`PeerRetrievalObjectStore`; a dial failure is a failed pass, retried, never a
finding. Since ADR-0008 Amendment 6 the same session reads the prefix of
each checkpoint the inventory names and the archive lacks, after the push,
and since Amendment 7 only one not already read at that peer;
the keep filter judges only blobs and snapshots, so the push that rode
before it put nothing at the peer at risk.

### 0063 — the peer plane's audit record

Built over four commits, one seam at a time. The statement first
(`Protocol/DeletionReceipt`): a fixed encoding under its own label, parsed
as its exact inverse so that trailing bytes are refused, capped at 4096
listed keys and 4096 page digests with the count and the digests standing
for the rest; two additive keys on the `RetentionAck` (present together or
not at all; no feature, because an absence can only mean less); and a
store (`Protocol/DeletionReceiptStore`) in the protocol library, since the
CLI must reach it and does not reference the agent, whose every read
re-checks the signature so that a file edited after filing reads as
unverified rather than as something the peer attested.

Then the destination (`Agent/ReplicationResponder`): it hashes each page's
signed bytes as it validates them, deletes as before, keeps the keys it
actually removed and counts the ones it never held, signs under the device
key the listener already holds, files first and acks second. The session
it names is the real identifier whatever the pages' signatures were bound
to. A copy it cannot write is a warning (event 3725), never a refusal — the
deletion has happened, and the commander's copy is the commander's.

Then the commander (`Agent/ReplicationInitiator`, `Agent/FanOut`): the
push digests each page as it goes out, and `VerifyReceipt` holds the
answer against the pinned identity, the session, the repository, its own
key, the digests in order, the acknowledged count and the drop list — in
that order, stopping at the first failure and naming it. A verified receipt
is filed with the set and destination names; a rejected one raises
`deletion-receipt-invalid:<set>:<destination>`, never auto-resolved, and is
logged (3726); a verified one that could not be written is logged (3727)
and said in the report. The granted run's line per peer now reads
"converged under the grant: N object(s) deleted, receipt <file>", or says
that nothing was to delete, that the receipt was rejected and why, or that
the peer predates receipts.

Then the reader: `receipts` on both hosts, file-direct, rendered by one
routine (`Protocol/DeletionReceiptReport`) so they print the same thing from
the same bytes, and refusing a mistyped state directory by path rather than
answering "no deletion receipts" — the one answer the verb must never give
by accident.

The commander's checks are held at their pure seam
(`Hosts.Tests/DeletionReceiptVerificationTests`) rather than over a live
listener, because a dishonest destination cannot be built from this
repository's own responder without teaching it to lie; the honest path is
held end to end by `Hosts.Tests/PeerRetentionReplayTests` off a real
listener and by `Retention.Tests/PeerRetentionTests` off a granted run.
One test found the row's v1 exception stale rather than unproved: format 1
being withdrawn, no service derives the reclaim key, so proof row 69 goes
to Proved with nothing left in it that is "not true".

Since the 2026-09 amendment the pile has an end. One receipt is filed per
instruction at both ends and nothing removed one, so a pair exchanging on a
schedule filed for ever. The rule is three numbers and not one — the newest 8
whatever their age, at most 4096 per repository, 365 days between the two —
because a count alone discards a year of history from a busy pair and an age
alone leaves a quiet one with nothing recent, which is when its last receipts
matter most. The sweep reads file names only, so a pile that has gone
unreadable is still bounded and a copied state directory still ages by the
issue time the names carry rather than by stamps the copy rewrote; it runs at
filing, which keeps a live pair bounded between restarts, and at service start,
which is what reaches a pair that has stopped filing
(`Protocol/ReceiptRetentionPolicy`, `Protocol/PeerReceiptFiles`,
`Agent/ServiceRuntime`; `Protocol.Tests/ReceiptSweepTests`). The reader is
bounded by the same names, which turned out to be a property rather than an
economy: a receipt tampered with cannot drop out of a bounded window by
becoming unreadable, as it could when the newest rows were taken after reading
(`Protocol.Tests/DeletionReceiptStoreTests`).

### 0064 — the peer counted on its own word

The deletion receipt's three choices carried to the push, and one
question the deletion receipt never had: what the ledger may do with a
peer's signed count. Built over four commits. The statement
(`Protocol/ReplicationReceipt`): the session, the repository, the
commander, what the push created (the count, and up to 4096 keys in
commit order) and what the replica holds afterwards (objects and bytes),
under its own label, parsed as its exact inverse; two additive keys on
the `ReplicationAck`; and the filing both receipt stores share
(`Protocol/PeerReceiptFiles`), each envelope naming its kind so a file
of one kind found among the other is reported rather than misread, and a
kind-less envelope from before this record still reading as a deletion.

Then the destination (`Agent/ReplicationResponder`): the inventory walk
it already makes counts objects and bytes as it lists, the receive loop
keeps the keys it commits, and "held after" is the walk plus this
session's creates with no third pass over the replica. A receipt is
issued on every push, an empty one included; a copy this side cannot
keep is carried on the outcome apart from the deletion receipt's, and is
a warning of its own (3728), never a refusal.

Then the commander (`Agent/ReplicationInitiator`, `Agent/FanOut`): the
push loop keeps the keys it sent and sums what the peer is owed, and
`VerifyReplicationReceipt` holds the answer — before the exchange goes on
to anything else, because most pushes end there — against the pinned
identity, the session, the repository, its own key, the acknowledged
count, the sent keys, and a held figure no smaller than declared plus
committed. A verified receipt is filed with the set and destination
names and the ledger's completeness figures are written for the peer —
held equals owed — which is the **first time they are written for a peer
at all**; the record calls the figure attested and never possession. A
rejected receipt raises `replication-receipt-invalid:<set>:<destination>`
(3778), never auto-resolved, and counts nothing; a peer that sends none
stays uncounted, which `Hosts.Tests/PeerReplicationTests` pins with a
destination served as every build before receipts served it — the real
accept, session and responder, handed no issuer.

Then the readers: `receipts --kind` on both hosts over one report;
`list_receipts` at contract 1.33 (`Agent/ServiceCommandHandler.Receipts.cs`)
answering facts and the service's own verdict on each signature, no path
and no signed or key bytes crossing, to any signed-in role and any caller
scope; and the console's Receipts card on the Maintenance view, fetched
on entering the view and never by the pollers, three states rendered
distinctly and never derived from the absence of a problem string.

Done since the 2026-09 amendment, and left undone by the four commits above:
a direct-ship set shipping to a peer through the write adapter
([ADR-0058](adr/0058-peer-write-adapter.md)) used to receive the receipt with
the run's acknowledgement and read only its count, leaving the pair uncounted
until a sync pass over the same peer fell due. The run now verifies through
`Agent/ReplicationInitiator`'s own seam, files its copy and counts the pair
(`Agent/PeerShipStore`, `Agent/DestinationShipSink`;
`Hosts.Tests/DirectShipPeerTests`) — which matters for when the statement is
made rather than for tidiness, a source being unable to list a peer's replica
cheaply enough to learn the same thing later. A replication receipt is kept
under the same shape of rule as a deletion receipt and for less time — 8 /
1024 / 90 days — because one is issued on every push, including one that
committed nothing, and each is superseded by the next.

### 0044 — the ceremony that two requirements have been waiting for

Built. The passphrase half: a service with no passphrase says so on
`describe_service`, and the first client to connect walks the operator through
choosing one. What made a passphrase-only ceremony possible is that the
passphrase was never per-set — `WriteOnlyDerivation` takes no repository
identifier, so one `(passphrase, salt, params)` triple stamps every archive an
installation will ever create. Setup provisions the installation; each set's
archive is created from that credential on its first backup.

**FR-SNP-007** lands on `validate_set_draft`, which the console already calls
live while editing, so a set whose every destination sits inside its source's
failure domain is warned at the moment it is chosen. It warns on every edit
rather than only at first run, since the belief the requirement guards against
can form at any point.

**The ceremony ends at the passphrase and the first account.** For a year it
ended at a saved recovery kit: a `kit_required` state, a `confirm_recovery_kit`
verb recording the kit's checksum, a kit status on every describe, a console
step handing the kit over in two forms, a rebuild endpoint for a ceremony
closed before saving, and a public-parameters file so the rebuild could
happen before the first backup. All of it went with the kit
([ADR-0060](adr/0060-the-passphrase-is-the-recovery-credential.md), contract
1.31): the passphrase is the whole recovery credential, so there is nothing
to save and nothing for the ceremony to wait for. `setup_state` is
`setup_required` or `ready`, the wizard is three steps, and `--kit-output` is
refused by name. FR-KIT-004 and FR-KIT-005, which the kit step existed to
meet, are withdrawn rather than left unmet.

Contract 1.13 carries `provision_installation`, the setup state and device
identity on `describe_service`, and the draft's roots and destinations.
`CallerScope` is new and is the fact the code was missing — one handler
served both listeners and `RemoteBindingState` said only whether the remote
binding was on. Q14 is answered: a floor plus a modest estimate — twelve at
decision, sixteen with composition rules since ADR-0044's second amendment —
enforced where a passphrase is chosen and never in `Passphrase.Create`, which
is on the restore path.

Proven by drill rather than by test alone: setup runs, two sets back up, the
**entire state directory is deleted**, and the recovery tool opens each
archive from the passphrase alone — restoring byte-identical files from two
archives the passphrase was never told about.

### 0035 — a destination has to earn being relied on

The whole arc is built. Amendment 1 closed three gaps in what was, and Amendment 2 built the one piece it had named as missing, for a peer on a stated cadence. Before it, the sixteen-range challenge was very nearly the hub's only assurance about a destination, and everything else it knew it learned by trying to use the thing.

**Admission** (`Application/DestinationConfiguration.cs`, `Agent/DestinationProbe.cs`, `Agent/PeerAddress.cs`): a declared address is checked for the defects findable without touching the world — a relative local path, a fingerprint no encoder could produce, an endpoint that is not host:port — and each is reported on the destination's status row. It is emphatically not a validation rule: the load path re-reads and re-validates `config.json` on every property access, several times per scheduler pass, so a throw there would stop every set backing up over one typo. `verify-destination --probe` then answers the question no depth of byte-reading can answer before the first sync: a local path must exist, be a directory and accept a write; a peer must resolve to a grant and a dialable address and complete the handshake including the verification feature. A probe records its failures and never a success, because reaching a destination is not syncing to it.

**Shortfall** (`Agent/FanOut.cs`, `Agent/ReplicationInitiator.cs`): a destination that has been emptied since its last recorded success is caught by collapse in what it declares already holding — the one signal that does not false-positive on a widened keep-set, a resumed partial sync, or a peer that has just gained the retention feature. For a local path the same question is asked of the replica root, checked before the fan-out creates it. Separately, a destination acknowledging fewer objects than it was sent now refuses the session: an under-count without a refusal means a responder bug or a desynchronised stream, and a soft warning there would be learned and ignored.

> **2026-12 ([Amendment 5](adr/0035-destination-fitness.md#amendment-5-2026-12--a-run-that-ships-straight-names-a-local-destination-that-lost-the-sets-archive)).**
> A set that ships straight writes into a local destination during its run,
> before the fan-out asks about the replica root, so a destination wiped
> between passes was re-seeded without the notice. The run now asks first,
> names a destination with a recorded success whose root is gone, and writes
> there as before (`Retention.Tests/DestinationConvergenceTests`). An object
> store or a peer emptied between passes is still re-seeded without it.

**No silent fallback** (`Retention/DestinationConvergence.cs`): the keep filter answers with a reason rather than a bare null, so "no policy", "the spoke lacks the feature" and "the graph would not walk" stop being spelled identically. Only the third is a fault; it now raises a self-resolving notice instead of quietly taking a whole copy.

**Confirmation on a schedule** (`Repository/ReplicaSweep.cs`, `Agent/ReplicaSweepJob.cs`, `Agent/Scheduler.cs`): a third scheduler phase re-reads a local-path replica's stored objects against their seals, bounded per segment and resuming from a cursor in `destinations.json`, a circuit weekly by default and overridable per destination. It runs on the transfer lane, not the reader lane, because a reader-lane sweep would race a concurrent convergence and manufacture failures. It also compares each swept key's length against the source's, which is not redundancy: the blob reader does not bind the store key to the envelope's blob id, so a valid sealed blob stored under another's key passes the digest check entirely. `verify-destination [--full]` drives the same engine on demand.

**Accumulating coverage** (`Replication/VerificationSampler.cs`): the sync-time challenge rotates from a persisted cursor instead of re-drawing a uniform sample every pass — FR-VER-002's "weighted towards those longest unverified", specified since it was written and until now unimplemented. It sorts its candidates rather than trusting listing order, wraps within the same pass so a completed lap still writes a stamp, and keeps part of a peer's budget unpredictable because a peer answers its own challenge.

**Age and capacity** (`Application/StatusModel.cs`, `Application/DestinationCapacity.cs`, `Protocol/PeerReplicationMessages.cs`): a proof past its bound — seven days local, thirty peer — is named in the warnings without moving `ProtectionState`. A quota-bound peer reports its remaining headroom on the replication inventory frame, and the source warns below a tenth of the loan rather than refusing, because the existing boundary stop already refuses the exact object at the exact moment and keeps the partial progress. A local copy does not start below a 64 MiB free-space floor, recorded `Unavailable` so freeing space heals it unbidden.

**A circuit carried to its end, and damage repaired** ([Amendment 1](adr/0035-destination-fitness.md#amendment-1-2026-09--a-circuit-is-carried-to-its-end-and-damage-is-repaired)). As first built, the scheduler read one segment of sixty-four blobs per interval, so a replica of ten thousand blobs was read once in about three years; a finding asked for the damaged objects to be re-copied, and the sync promised as the repair copied nothing, because the copier counts a present key as held and a local store never overwrites; and that sync then called the pair in sync over the finding. Now an open circuit is due on every pass and the interval rests between circuits, and a segment is bounded in bytes as well — about a minute's worth at a destination's transfer limit. A damaged blob is replaced from a copy proven sound where it sits — its digest intact and its envelope naming the key's blob — drawn from the staging archive, the set's other local paths, or its peers over the retrieval session (`Repository/ReplicaRepair.cs`, `Agent/ReplicaRepairer.cs`), staged and proven before anything at the replica is deleted. With no sound copy the damaged blob stays, the ledger lists it (`damaged_keys`, schema 6), and the pair stays failed through any writer's success until the sync that re-checks it finds the damage gone (`Hosts.Tests/DeepSweepTests`, `Repository.Tests/ReplicaRepairTests`). A blob that will not read is not taken for damage: the segment stops at it, keeping what it read, the stall is counted on the ledger, and the next attempt waits the sync's back-off instead of meeting the blob again on every pass, which the every-pass circuit would otherwise have done for as long as it would not read. Three stalls in a row raise a notice, withdrawn once a segment reads past it.

**A peer swept on a stated cadence** ([Amendment 2](adr/0035-destination-fitness.md#amendment-2-2026-09--a-peer-is-swept-on-a-stated-cadence-and-what-is-found-there-is-held)). A peer's replica is re-read in full over the retrieval session only when its declaration states `deep_verify_interval_days` — the drill's rule, because the link is somebody else's — paced by its transfer limit and bounded to about a minute's worth at it a segment, or 256 MiB without one. What it finds is held against the pair and named with the remedy the peer's owner can carry out: remove the objects, and the next push sends them again, which is what clears them (`Agent/FanOut.cs`). A peer that will not serve the session is told of in a notice and waits its interval, never failed. One that has gone between syncs is recorded unreachable by the segment that meets it, as a sync would record it, so the scheduler does not dial it again until a sync finds it back; a blob it will not give up stalls the circuit as a local one does. `verify-destination` reads any peer on demand, and says what continues a read of a peer that no cadence sweeps (`Hosts.Tests/PeerDeepSweepTests`).

**A circuit reported where the status is** ([Amendment 3](adr/0035-destination-fitness.md#amendment-3-2026-09--a-circuit-is-reported-where-the-status-is)). When a circuit last closed was on the ledger and in `verify-destination`'s line, and nowhere a person looks routinely. Contract 1.46 puts it on each destination's status row, with the circuit under way, a stall, and the cadence, and the CLI and the console say it.

Two distinctions carry the design. No sweep at all — a reserved kind, an undeclared destination, an older service — is not a sweep that has not run, so the first draws nothing and the second says never. And a peer read only on request is not never either, because never would look overdue. The cadence rule is now stated once, for the scheduler that keeps it and the row that reports it.

**Repairing a peer, not built with Amendment 2, is built since** ([ADR-0100](adr/0100-a-peer-replaces-what-its-own-check-finds-damaged.md)). Replacing an object at a peer needed protocol work: the retrieval session reads, a push only creates, and a deletion there needs reclaim authority a write-only service holds only under a grant. The repair session of peer-protocol 08 needs none, because the peer takes a replacement only where its own keyless check finds its copy damaged and the bytes state the locator that copy still states. The cheaper chunk-challenge circuit the scoping offered is named in Amendment 2 and not built.

**A destination's rotating sample is a setting** ([Amendment 4](adr/0035-destination-fitness.md#amendment-4-2026-11--a-destinations-rotating-sample-is-a-setting)). The rotation's sixteen keys a pass were a constant. A destination now states its own, `rotation_sample` (`Application/DestinationConfiguration`, where the default now lives too), and each of the three places a pass draws the rotation asks for it (`Agent/FanOut`). It travels as contract 1.96 with the proof share's spellings, is set by `destination-settings --rotation-sample` and the console's form, and rides the diagnostic bundle (`Hosts.Tests/RotationSampleTests`, `Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/ClientModeTests`).

### 0036 — the first front end beyond the CLI

The local web console is built, and it is a client the way FR-SVC-001 always
meant: `FallbackPlan.Web` references the command contract and nothing below it
— a whitelist `ArchitectureTests/DependencyRuleTests` pins to exactly one
project reference — connects over the same local binding the CLI uses, and has
**no direct mode**, because a web server holding the writer role would be a
second writer with a network face. `WebConsoleHost` binds `127.0.0.1` only,
with no flag to widen it; `ConsoleAuth` is the per-run 256-bit token printed in
the start-up URL plus the loopback `Host` check, which together close the
cross-site-request and DNS-rebinding classes a local HTTP console invites. One
endpoint relays any `ServiceCommand` and returns the service's result verbatim;
one bridges `WatchAsync` onto server-sent events; the page itself — status
matrix, snapshot browser, live jobs, notices, and the action surface with
restore and retention-apply behind typed confirmations — is three embedded
static files behind a `default-src 'self'` policy, no framework, nothing
fetched at runtime. An unreachable service renders as **stale with the age of
last contact**, never healthy and never failed (NFR-OPS-006). `Web.Tests`
drives it over real loopback HTTP against a fake client; the refusals are
asserted on status codes and closed-set error codes, not prose.

**What is deliberately not built:** notice acknowledgement (the contract has no
verb for it — the page says so and names the agent verb that does it) and
anything Q18/Q19 gate — restored content never streams to the page, and the
console serves the one operator who launched it. The set-editing UI, a stated
non-goal at first shipping, has since landed with [ADR-0037](adr/0037-configuration-over-the-command-contract.md)
— see the note below.

**Every control and dialog it shows is named** ([Amendment 1](adr/0036-local-web-console.md#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named)).
The first rule of NFR-UX-001's automated audit reads each name from the
browser's own accessibility tree, at each view, every step of the new-set
wizard and a set's schedule (`Web.DomTests/AccessibleNameDomTests`). It found
the console's one dialog unnamed in all 36 of its uses, and six schedule
controls named only through the radio button beside them; both are fixed.

**And its text stands out from what is behind it** ([Amendment 2](adr/0036-local-web-console.md#amendment-2-2026-12--the-consoles-text-stands-out-from-what-is-behind-it)).
The second rule works each text's contrast out from the colours the browser
computed, opacity included. It runs in four themes: light and dark as the
system prefers them, and each again by the console's toggle
(`Web.DomTests/TextContrastDomTests`). It found column headings, a folder
separator and a hidden folder set in a colour meant for marks, at as little
as 2.67:1. It also found white on the dark theme's red danger button, at
3.42:1; a dark red badge at 4.45:1; and a deleted file's row and an
acknowledged notice dimmed by opacity below 4.5:1. All are fixed.

**And its fields and focus can be told from what is around them** ([Amendment 3](adr/0036-local-web-console.md#amendment-3-2026-12--a-field-and-whatever-has-focus-can-be-told-from-what-is-around-it)).
The third rule asks every field for an edge or a fill 3:1 from what is around
it, and follows focus one Tab at a time until it comes round, asking that
what it lands on is shown and shows focus, by the browser's own ring or by an
outline 3:1 from what is around it (`Web.DomTests/NonTextContrastDomTests`).
Every field was edged in the colour of the lines between things, 1.30:1 in
light and 1.25:1 in dark; fields take an edge of their own now, 3.14:1 or
more on every surface in light and 3.71:1 in dark. Focus was already shown
everywhere the tests reach.

**And a keyboard can do whatever a click does** ([Amendment 4](adr/0036-local-web-console.md#amendment-4-2026-12--whatever-a-click-does-in-the-console-a-keyboard-can-do)).
The fourth rule asks that every element the console acts on when clicked is
a control a keyboard reaches, and that a row acting on a click holds one
that does the same (`Web.DomTests/KeyboardReachDomTests`). A run's details,
a snapshot's folders, the path back up a listing and the folder picker could
be used only with a pointer: rows that acted only on a click, links with
nowhere to go, and a "choose" shown only while hovered. All four are
reachable now and are walked from the keyboard alone. The overview and the
jobs view drew again every three seconds and threw focus back to the page;
every view now keeps the keyboard's place as it draws.

**And a pointer can hit whatever it acts on** ([Amendment 5](adr/0036-local-web-console.md#amendment-5-2026-12--whatever-a-pointer-acts-on-in-the-console-is-large-enough-to-hit)).
The fifth rule asks that every target is at least 24 by 24 CSS pixels, or has
room: a circle 24 pixels across, centred on it, crosses into no other
target and no other small target's circle (`Web.DomTests/TargetSizeDomTests`).
It found one crowded place. The path above a snapshot's listing was 19.5
pixels tall and sat just below the buttons that step between snapshots,
which were 23 pixels tall. Small buttons and the controls that read as links
are 24 pixels tall now.

**And what the keyboard moves to is never hidden** ([Amendment 6](adr/0036-local-web-console.md#amendment-6-2026-12--what-the-keyboard-moves-to-is-never-hidden-behind-what-stays-over-the-page)).
The sixth rule walks focus by Tab and back by Shift and Tab, and asks the
browser what it would hit over each control focus lands on
(`Web.DomTests/FocusObscuredDomTests`). A control was scrolled only just into
view, so going back up a view left it under the top bar: 40 times across six
views in a short window. With the banner shown there were 73, some under the
banner and 23 under warnings that stacked a copy for every failed action. The
folder picker's heading covered five folders. The page now leaves room for
the top bar, the banner and the warnings as it scrolls focus into view. Each
picker leaves room for its heading, and a warning already showing is shown
once, counting the times it came.

**And it fits a narrow window** ([Amendment 7](adr/0036-local-web-console.md#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide)).
The seventh rule lays the console out in a window 320 pixels wide, what 1 280
shows at four times the size, and reports the page scrolling across, a box
other than a table's scrolling across, and anything cut off at an edge
(`Web.DomTests/ReflowDomTests`). It found 84 things from three causes. The
top bar's tabs scrolled across a row of their own on every view. Cards two to
a row kept 380 pixels each and were cut off, 32 things in maintenance alone.
Labels kept to one line pushed the service settings' fields past the edge,
under every dialog opened from the configuration view. In a narrow window
the tabs now wrap, the cards take a row each, the labels wrap, and the banner
sits just below the bar as drawn.

**And focus an action takes away is given back** ([Amendment 8](adr/0036-local-web-console.md#amendment-8-2026-12--focus-an-action-takes-away-is-given-back)).
The eighth rule presses every control a view offers from the keyboard, closes
any dialog it opens the same way, and looks for focus
(`Web.DomTests/FocusAfterActionDomTests`). Thirteen actions left it on the
page itself, so the next Tab started again at the top bar. Twelve disable
their control while their work runs, and the browser takes focus off a
control it disables. The thirteenth, a run's details, closed after the jobs
view had drawn its button again. Acknowledging a notice did the same,
removing the control that had focus. The place focus last had in a view is
now kept, and focus lost to the page when an action ends or a dialog closes
goes back to it: the same control, or the one now at its position. A press
on what takes no focus forgets the place.

**And nothing is lost when text is given more room** ([Amendment 9](adr/0036-local-web-console.md#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room)).
The ninth rule lays WCAG's text spacing over the console's style: lines 1.5
times the font size apart, paragraphs followed by twice it, letters 0.12
times it apart and words 0.16 times it (`Web.DomTests/TextSpacingDomTests`).
It then reports what the reflow check reports at the window's own width, and
words that spill out of their box or are cut short, read from where the
browser lays the words out. Every view at 1 280 and 320 pixels, and the
dialogs with the most words, were judged. One thing was lost: in a wide
window the top bar's tabs needed 851 pixels and had 718, so the last of
them scrolled out of view. The tabs now wrap at every width. Building the
check also showed the reflow check missed a box scrolling its own words
across; it finds one now, and the console had none.

**And focus inside a dialog stays inside it** ([Amendment 10](adr/0036-local-web-console.md#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change)).
The tenth rule opens each dialog the views offer and presses each of its
controls from the keyboard (`Web.DomTests/FocusInDialogDomTests`). Of 23
actions, 10 left focus on the page itself while the dialog stayed open: the
restore wizard's Continue, the new-set wizard's Next, the six sections of a
set's settings, and confirming a destination's deletion. A dialog drawn
again replaced the control that had focus. An open dialog now keeps the
place focus last had inside it, and focus lost to the page goes back to the
same control, or to the first control of the screen that replaced it.

**And Tab moves in the order the console reads** ([Amendment 11](adr/0036-local-web-console.md#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads)).
The eleventh rule presses Tab through every view, the dialogs and each step
of the new-set wizard, at 1 280 and 320 pixels wide
(`Web.DomTests/TabOrderDomTests`). It judges each press where the two
controls part, at the nearest element holding both: the move must go down
the page, or right into a part beside the last, never up or back to the left.
It found one cause, in every view at 320 pixels. The narrow top bar had
moved its tabs below the sign-out and theme buttons while the markup had
them first, so Tab went through the tabs and back up. The bar now wraps in
the markup's order, the buttons on their own line after the tabs: the
same height at 320 and 400 pixels, one line taller from 480 to 720, where
the name and the buttons had shared a line.

**And a screen that gives way gives focus back to its opener** ([Amendment 12](adr/0036-local-web-console.md#amendment-12-2026-12--a-screen-that-gives-way-gives-focus-back-to-the-control-that-opened-it)).
The twelfth rule opens each section of a set's settings from the keyboard
and leaves it by Cancel and by Save, then makes a material edit and goes to
the step that confirms it and back (`Web.DomTests/FocusInDialogDomTests`).
Every section but Rename gave focus to the settings' first control rather
than the button that opened it, 12 of the 14 ways out. The confirm step,
which hides the settings rather than replacing them, left focus on the page
itself as it opened, and Back to editing did the same. Each section and the
confirm step now keep the place of the control that opened them and give
focus back to it; the confirm step gives focus to its first control as it
opens; and focus is never given back to a hidden control.

**And nothing is lost in any dialog or wizard step** ([Amendment 13](adr/0036-local-web-console.md#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).
The text spacing rule now opens every dialog the views offer, 20 of them,
and walks every step of the new-set wizard, at 1 280 and 320 pixels wide
(`Web.DomTests/TextSpacingDomTests`). Building it showed the check missed
content a box around it cut off above or below: making a dialog, or the
wizard's body, hide what does not fit instead of scrolling to it passed
unseen. The check now counts as lost anything that reaches past the top or
foot of the nearest box around it that hides its overflow, and finds both.
Drawn with DejaVu Sans, as CI's browser draws it, the dialog that makes a
set write-only lost its warning's bold sentence past its edge at 320
pixels: a warning's item was a row, and each piece of markup in it took a
column of its own. A warning's sign now hangs in the item's padding and the
rest runs as one block of text. The manual audit is not yet done, so
NFR-UX-001 is not yet met.

**And a long name or path is shown whole** ([Amendment 14](adr/0036-local-web-console.md#amendment-14-2026-12--a-long-name-or-path-is-shown-whole)).
The console is laid out again with a set and a destination named with 64
letters, folders and files with 255 and a path two such folders deep, in a
window 320 pixels wide and with the text spaced out at 320 and 1 280
(`Web.DomTests/LongNamesDomTests`). Such a name reached past the window
wherever it was shown, and the selection tree and the file a run is reading
cut it short. What carries a name or a path now breaks it where it must, and
the tree, chips and the file a run is reading wrap. The break is kept to
them: laid on everything, it broke ordinary words where a narrow grid
squeezed them. The caption under the overview's meter, which reached past a
window 320 pixels wide while a run was under way whatever the names, takes a
line of its own (`Web.DomTests/ReflowDomTests`). The manual audit is not yet
done, so NFR-UX-001 is not yet met.

**And a box that scrolls shows enough of itself to read** ([Amendment 15](adr/0036-local-web-console.md#amendment-15-2026-12--a-box-that-scrolls-shows-enough-of-itself-to-read)).
The text-spacing check let a box that scrolls keep what it did not show,
however little it showed. In a window 320 by 640 with the text spaced out,
the new-set wizard's row of steps and its note on what Create leaves left
the step 4, 23 and 61 pixels from the destinations step on, in either face.
The long names found it, when a destination's checkbox could not be clicked
on CI. The check now reports a box that scrolls up and down and shows fewer
than three of its lines (`Web.DomTests/TextSpacingDomTests`). The note
scrolls with the step, which shows 202 pixels now. The manual audit is not
yet done, so NFR-UX-001 is not yet met.

**And what it says in answer to an action is heard** ([Amendment 16](adr/0036-local-web-console.md#amendment-16-2026-12--what-the-console-says-in-answer-to-an-action-is-heard)).
A refusal the console writes beside the passphrase, where focus does not go,
was in no live region: retention's and a snapshot deletion's in a box no
region carried, and the passphrase gate's in a gate drawn afresh with it, so
a screen reader heard neither. Each is now written into an alert region that
stands from the dialog's opening, and written afresh when said again
(`Web.DomTests/StatusMessagesDomTests`). The manual audit is not yet done,
so NFR-UX-001 is not yet met.

**And what it says as a person types or ticks is heard, once as it changes** ([Amendment 17](adr/0036-local-web-console.md#amendment-17-2026-12--what-the-console-says-as-a-person-types-or-ticks-is-heard-once-as-it-changes)).
A set's defects and warnings, the next runs, the summary of what is ticked,
the capture preview, the volume snapshot report, the set-up findings, the
mismatch line and the first account's rules were in no live region, and the
set-up steps and a set's draft wrote several of them again at every
keystroke or answer whether or not they had changed. Each is now a status
region, written through one function that leaves a region alone when its
words have not changed (`Web.DomTests/StatusMessagesDomTests`). The manual
audit is not yet done, so NFR-UX-001 is not yet met.

**And at sign-in, the screen keeping what is typed** ([Amendment 18](adr/0036-local-web-console.md#amendment-18-2026-12--a-refusal-at-sign-in-is-heard-and-the-screen-keeps-what-a-person-types)).
The sign-in screen drew itself again after each attempt and every thirty
seconds while nobody was signed in, so its refusal was in no live region a
screen reader knew, and a password being typed was wiped. It is now drawn
once for what it asks and patched after: the refusal is said in an alert
region at each attempt and not again as the service is asked again
(`Web.DomTests/StatusMessagesDomTests`). Beside it, the set-up meter's bar,
which filled the meter at any score once typing began, is drawn at its score
(`Web.DomTests/SetupCeremonyDomTests`). The manual audit is not yet done, so
NFR-UX-001 is not yet met.

**And a group of choices is named, and a label labels a control** ([Amendment 19](adr/0036-local-web-console.md#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over)).
None of the console's seven sets of radio buttons was a group a screen
reader could name, and ten labels labelled nothing: five named a set of
choices and five titled a part of a dialog. Each set of choices is now a
group named by the words over it, or for what it chooses, and each title is
a heading drawn as the label was (`Web.DomTests/StructureDomTests`). Tables
are not judged yet. The manual audit is not yet done, so NFR-UX-001 is not
yet met.

**And where a person is, said as well as shown** ([Amendment 20](adr/0036-local-web-console.md#amendment-20-2026-12--where-a-person-is-in-the-console-is-said-as-well-as-shown)).
Only the new-set wizard said its step. The nav drew the section on show,
and the set-up ceremony and the restore wizard drew their step, without
saying it. Each now carries `aria-current`, the section as the page and
the step as the step (`Web.DomTests/CurrentPlaceDomTests`). The manual
audit is not yet done, so NFR-UX-001 is not yet met.

**And a field refused says so, and says why** ([Amendment 21](adr/0036-local-web-console.md#amendment-21-2026-12--a-field-the-console-refuses-says-so-and-says-why)).
No field the console refuses was marked so or described by what the
console says of it: the passphrase at the gate, at retention and at a
deletion, the name and password at sign-in, and set-up's passphrase, its
confirmation and the first account's password and confirmation. Each is
now described by the slot beside it, and marked `aria-invalid` while what
was typed stands refused (`Web.DomTests/RefusedFieldsDomTests`). The manual
audit is not yet done, so NFR-UX-001 is not yet met.

**And a table says what each column and row holds** ([Amendment 22](adr/0036-local-web-console.md#amendment-22-2026-12--a-table-says-what-each-column-and-row-holds)).
Every column of buttons was headed by an empty cell, the two tables of
labels and values labelled their rows with plain cells, and the snapshot
browser's listing had no header row. Each column of buttons is now headed
"Actions", each label heads its row, and the browser heads its columns
(`Web.DomTests/TablesDomTests`). The manual audit is not yet done, so
NFR-UX-001 is not yet met.

**And a symbol says what it means, or nothing** ([Amendment 23](adr/0036-local-web-console.md#amendment-23-2026-12--a-symbol-that-only-decorates-is-hidden-and-one-that-carries-meaning-says-it-in-words)).
A screen reader spoke every pictograph and symbol the console drew by its
Unicode name: before eleven card headings and five buttons, in each state's
badge, over each empty state, in what a style drew on warnings, disclosures
and notices, on a set's destinations and for each entry's kind. A symbol
that only decorates is now hidden from assistive technology, one a style
draws is silent, and one that carries meaning is an image named by the
words it means (`Web.DomTests/GlyphsDomTests`). The manual audit is not
yet done, so NFR-UX-001 is not yet met.

**And a field says what it asks for** ([Amendment 24](adr/0036-local-web-console.md#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which)).
The backup's passphrase said it was nothing a password manager should fill
at the gate to a snapshot's file names and at the restore wizard's first
step, though the three other places that ask for it said it was one already
held. Both now say so too. Every password field says whether it asks for
one held or one being chosen, each account name says it is one, every word
a field gives for filling it is one a browser reads, and no field refuses a
paste (`Web.DomTests/InputPurposeDomTests`). The manual audit is not yet
done, so NFR-UX-001 is not yet met.

**And a control's name says what it shows** ([Amendment 25](adr/0036-local-web-console.md#amendment-25-2026-12--a-controls-name-holds-the-words-it-shows)).
The new-set wizard's pattern field is shown under "Selection filters
(optional)" but was named "New selection filter", so a person who said what
they saw reached nothing. It now takes its name from that label. Every
control shown across the views, their dialogs, a set's settings, both
wizards, the folder picker, sign-in and set-up is named by words that hold
what it shows (`Web.DomTests/LabelInNameDomTests`). The manual audit is not
yet done, so NFR-UX-001 is not yet met.

**And the page says which screen it is** ([Amendment 26](adr/0036-local-web-console.md#amendment-26-2026-12--the-pages-title-says-which-screen-is-on-show)).
The page was titled "FallbackPlan" on every screen. Its title now names the
view on show and the machine whose service answers ("Snapshots —
FallbackPlan on vault-host"), or the gate on show by its heading, and
follows the screen as it changes (`Web.DomTests/PageTitleDomTests`).

**And a toast that arrives over focus moves it clear** ([Amendment 27](adr/0036-local-web-console.md#amendment-27-2026-12--a-control-with-focus-is-moved-clear-of-a-toast-that-arrives-over-it)).
A toast or the banner that arrived while a control had focus landed over it,
and the room the page leaves for them was taken only as focus moved. CI met
it once, with a warning over the configuration view's "Delete…" button (now
Remove…, [Amendment 49](adr/0036-local-web-console.md#amendment-49-2026-12--an-action-asked-about-first-is-named-by-one-word-from-what-opens-the-asking-to-what-does-it)). The
page now scrolls a control with focus just clear whenever they change size,
and leaves one scrolled out of view where it is
(`Web.DomTests/FocusObscuredDomTests`). The manual audit is not yet done, so
NFR-UX-001 is not yet met.

**And focusing or changing a control changes nothing else** ([Amendment 28](adr/0036-local-web-console.md#amendment-28-2026-12--focusing-or-changing-a-control-changes-nothing-else)).
Ticking a folder in a set's selection tree, a destination in its settings or
set-up's acknowledgement drew again what the box sat in, and left focus on
the page itself. Each now keeps the place focus had. No control across the
console changes the address, a dialog, a section or the gate as it takes
focus or is changed from the keyboard, and each keeps focus
(`Web.DomTests/ContextChangeDomTests`). The manual audit is not yet done, so
NFR-UX-001 is not yet met.

**And what cannot be had back is asked first** ([Amendment 29](adr/0036-local-web-console.md#amendment-29-2026-12--what-cannot-be-had-back-is-asked-first)).
The configuration view's "Revoke" revoked a pairing invite the moment it was
pressed. It now asks first, in a dialog naming the invite. No control in any
view deletes, or changes what is kept beyond having it back, as it is pressed
(`Web.DomTests/ErrorPreventionDomTests`). The manual audit is not yet done,
so NFR-UX-001 is not yet met.

**And a restore source stays open while a person is still choosing** ([Amendment 30](adr/0036-local-web-console.md#amendment-30-2026-12--a-restore-source-stays-open-while-a-person-is-still-choosing)).
The restore wizard and a look at a backup's files left their restore source
untouched, so the service closed it after thirty minutes on a person who had
stepped away. Each now touches it every ten minutes while open, on show or
hidden, and stops twenty hours after the person's last key or click
(`Web.DomTests/TimeLimitDomTests`). The manual audit is not yet done, so
NFR-UX-001 is not yet met.

**And a toast stays until the person lets it go** ([Amendment 31](adr/0036-local-web-console.md#amendment-31-2026-12--a-toast-stays-until-the-person-lets-it-go)).
What the console said in answer to an action, a refusal among it, was taken
away seven seconds after it came, read or not. Each toast now stays until its
own Dismiss control lets it go, and focus goes back where it was. While a
dialog is open the toasts sit in it, where the keyboard can reach them, and
the dialog leaves room for them (`Web.DomTests/ToastDomTests`). The manual
audit is not yet done, so NFR-UX-001 is not yet met.

**And a link among words is marked by more than its colour** ([Amendment 32](adr/0036-local-web-console.md#amendment-32-2026-12--a-link-among-words-is-marked-by-more-than-its-colour)).
Nothing needed fixing. The console's one link inside a sentence keeps its
underline, and its other links stand apart from words. The rule is held as
a guard across every view, every dialog the views open, the empty console
and both wizards (`Web.DomTests/LinksInTextDomTests`). The manual audit is
not yet done, so NFR-UX-001 is not yet met.

**And what a person entered is there again when they go back** ([Amendment 33](adr/0036-local-web-console.md#amendment-33-2026-12--what-a-person-entered-is-there-again-when-they-go-back)).
The restore wizard's Back dropped what the step held: the set and copy
chosen, the day, the folder typed and where the files land. And the backup
the wizard was opened on put its set and day back each time the person
passed the source step. A step now keeps what it holds whichever way it is
left, and the opening backup names the set and day once
(`Web.DomTests/RedundantEntryDomTests`). The manual audit is not yet done,
so NFR-UX-001 is not yet met.

**And the folder picker keeps the keyboard's place and says when it is open** ([Amendment 34](adr/0036-local-web-console.md#amendment-34-2026-12--the-folder-picker-keeps-the-keyboards-place-and-says-when-it-is-open)).
Opening a folder in the picker, or choosing one, took the control that had
focus with it and left focus on the page, and Browse never said whether the
picker was open. Browse now says so. Focus goes to the first folder opened
into, the way back up, the folder come out of, the field a choice filled,
or Browse when a listing is refused, and focus a person put elsewhere is
left there (`Web.DomTests/FolderPickerDomTests`). The manual audit is not
yet done, so NFR-UX-001 is not yet met.

**And a console left open keeps its session while its person may come back** ([Amendment 35](adr/0036-local-web-console.md#amendment-35-2026-12--a-console-left-open-keeps-its-session-while-its-person-may-come-back)).
The service lets a session go that nothing has used for eight hours. A page
on show renews it with every poll, but one hidden behind another tab sent
nothing, so a person who stepped away for eight hours came back to the
sign-in. A hidden page now renews its session in any hour it has sent
nothing else, and stops twenty hours after the person's last key or click
(`Web.DomTests/SessionTimeLimitDomTests`). The manual audit is not yet
done, so NFR-UX-001 is not yet met.

**And what a pointer or focus shows covers nothing and stays until both leave** ([Amendment 36](adr/0036-local-web-console.md#amendment-36-2026-12--what-a-pointer-or-focus-shows-covers-nothing-and-stays-until-both-leave)).
The folder picker's choose button, drawn for the row under the pointer or
holding focus, is the only thing the console's styles show that way. It
takes room its row keeps for it, stays as the pointer moves onto it and
stays until the pointer and focus have both left, as it already did. A
dead rule for the selection tree's row actions is removed, and the style
sheets are surveyed so that another such rule is held before it ships
(`Web.DomTests/ContentOnHoverDomTests`). The manual audit is not yet done,
so NFR-UX-001 is not yet met.

**And nothing in the console moves of itself for more than five seconds** ([Amendment 37](adr/0036-local-web-console.md#amendment-37-2026-12--nothing-in-the-console-moves-of-itself-for-more-than-five-seconds)).
A meter for a run not yet counted slid a bar back and forth for as long
as the counting took, on the overview and the jobs view, with nothing to
stop it. It is drawn still now, across its whole track in stripes, so it
moves nothing and claims no share of the work done. No view drawn without
a press carries a keyframe animation, since each is drawn again on every
poll (`Web.DomTests/MotionDomTests`). The manual audit is not yet done, so
NFR-UX-001 is not yet met.

**And every dialog can be left from the keyboard** ([Amendment 38](adr/0036-local-web-console.md#amendment-38-2026-12--every-dialog-can-be-left-from-the-keyboard)).
Escape does not close the console's dialog, so each screen it shows has to
offer its own way out. Every one does: 67 screens, from every dialog the
views open and every screen one action in it moves to, to each step of
both wizards and the step that confirms a set's edit, are left by a close
or cancel control, or by a way back and then one, pressed with Enter.
Nothing was changed (`Web.DomTests/NoKeyboardTrapDomTests`). The manual
audit is not yet done, so NFR-UX-001 is not yet met.

**Where the audit stands** ([WCAG coverage review](review/2026-12-wcag-coverage-review.md)).
Of WCAG 2.2's 55 A and AA criteria, the automated audit holds 25 and part
of 9 more. Nine are met by construction with no test to hold them, 8 do
not apply, and 4 are not yet judged. What is left is mostly judgement about
words, for the manual audit, and two structural gaps a rule could hold: a
way past the bar, and text enlarged on its own.

**And what the console does not do is held** ([Amendment 39](adr/0036-local-web-console.md#amendment-39-2026-12--what-the-console-was-found-not-to-do-is-held)).
Seven of the nine criteria the review found met by construction now have a
test: no key pressed on its own does anything, a press acts on nothing
until it is released, the page listens for no gesture, drag or motion,
nothing locks or is laid out by orientation, nothing is drawn as an image,
and the bar is the same on every view. Nothing was changed
(`Web.DomTests/ByConstructionDomTests`). The manual audit is not yet done,
so NFR-UX-001 is not yet met.

**And a way past the bar** ([Amendment 40](adr/0036-local-web-console.md#amendment-40-2026-12--a-link-past-the-bar-and-one-first-level-heading)).
The first Tab on every view reaches a link past the bar. It is drawn only
while it has focus, moving the bar down for it rather than covering it, and
it puts focus on the view's heading. The brand's name is the page's one
first-level heading. Signing in and creating the first account were headed
at the second level, and now head at the first, like the other screens
shown before the console (`Web.DomTests/BypassBlocksDomTests`).

**And nothing lost with only the text enlarged** ([Amendment 41](adr/0036-local-web-console.md#amendment-41-2026-12--nothing-is-lost-with-only-the-text-enlarged)).
With its text at twice its size and every box at its own, the console loses
nothing at 1 280 pixels wide, in every view, every dialog the views open and
every step of the new-set wizard. The bar's round buttons and the selection
tree's marks were sized in pixels around a glyph that spilled out of them;
they now grow with it (`Web.DomTests/TextResizeDomTests`).

**And a person can hold the figures still** ([Amendment 42](adr/0036-local-web-console.md#amendment-42-2026-12--a-person-can-hold-the-consoles-figures-still)).
A button in the bar, Hold updates, stops every poll and every progress event
from redrawing the page, and the bar says the updates are held. Letting go
asks for everything again at once. What a person does while the figures are
held still shows its result (`Web.DomTests/HoldUpdatesDomTests`).

**And the headings outline every dialog and every view filled** ([Amendment 43](adr/0036-local-web-console.md#amendment-43-2026-12--the-headings-outline-every-dialog-and-every-view-filled)).
Every dialog the views open leads with its title at the third level, and no
dialog, step of the new-set wizard or view filled with sets, snapshots and
jobs passes over a heading level. They already did; the rule now holds it
(`Web.DomTests/HeadingOutlineDomTests`).

**And the audit walks what the installation's owner sees** ([Amendment 44](adr/0036-local-web-console.md#amendment-44-2026-12--the-audit-walks-what-the-installations-owner-sees)).
Eighteen rules' walks sign in as the owner, with a replica only a re-point
moves, a claim waiting on the owner and the notice it raised
(`Web.DomTests/InstallationOwner`), so the restart, the re-point and the
acknowledgement of a claim are judged by them. Seven view walks now wait for
the configuration view's second drawing, which brings the table of replicas.
A notice carrying more than one control did not fit 320 pixels; its controls
now go beneath its words where the row has no room.

**And the console's words are read in the order they are drawn** ([Amendment 45](adr/0036-local-web-console.md#amendment-45-2026-12--the-consoles-words-are-read-in-the-order-they-are-drawn)).
The audit's thirty-ninth rule judges every run of words on show against the
one before it, where each is drawn, in the views, the dialogs and the
new-set wizard at 1 280 and 320 pixels wide (`Web.DomTests/ReadingOrder`).
The tab-order rule held this only for what the keyboard reaches. Nothing
was found: the rule is a guard, and nine mutants that move words out of
their order were killed by it.

**And the restore wizard is walked to its result** ([Amendment 46](adr/0036-local-web-console.md#amendment-46-2026-12--the-restore-wizard-is-walked-to-its-result)).
The rules that judge what is drawn walk all seven of the wizard's screens
(`Web.DomTests/RestoreWizardWalk`), with a plan and a result that fill every
part their screens draw. At 320 pixels the plan's and the result's figures
ran past the dialog's edge; they now wrap. A name or path with nowhere to
break ran past it in four screens; the wizard now breaks such a word.

**And read to its result** ([Amendment 47](adr/0036-local-web-console.md#amendment-47-2026-12--the-restore-wizard-is-read-to-its-result)).
The rules that judge what is read walk the same seven screens: headings,
reading order and tab order at two widths, names, groups of choices, and
the focus ring in two window heights. The focus-ring check is now
`Web.DomTests/FocusRing`, which both wizards share. Nothing was found: each
rule is a guard there.

**Named one way** ([Amendment 48](adr/0036-local-web-console.md#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it)). The
fortieth rule reads the action each control carries and the name it is
heard by, across every place the walks reach, and holds each action to one
name or to the names it lists with their reasons. The invite's and the
pairing's reports were left by Done and Later, and are now left by Close.
The restore wizard moved on by Continue, and now moves on by Next › as the
new-set wizard does.

**Asked in one word** ([Amendment 49](adr/0036-local-web-console.md#amendment-49-2026-12--an-action-asked-about-first-is-named-by-one-word-from-what-opens-the-asking-to-what-does-it)).
The forty-first rule reads, for each of twenty actions the console asks
about first, the control that opens the asking, its title and the control
that does it, and holds all three to one word. A destination's and a set's
removal were opened and titled Delete, and are now Remove; the end of a
pairing was opened by Unpair…, and is now End the pairing…. Their refusals
now say the same word.

**Leans on no sense alone** ([Amendment 50](adr/0036-local-web-console.md#amendment-50-2026-12--what-the-console-says-leans-on-no-sense-alone)).
The forty-second rule reads every word of place, colour, shape, size or
sound in every place the audit walks, and holds each to a sense listed
with what it means, or to a pointer that leads where it says, as read and
as drawn. A backup, a restore source and a kept plan that failed said
"see the message above" of a toast drawn at the window's foot and read
last; each now says the service's reason itself. A comparison that could
not be made no longer points at consequences below, and the report of a
set's save is now said to be below, where it is drawn.

**Reached two ways** ([Amendment 51](adr/0036-local-web-console.md#amendment-51-2026-12--every-view-is-reached-two-ways)).
Every view is reached from the bar and from its own address. The
forty-third rule opens each view from its address, from its address
before signing in, by reloading it, and by stepping back and forward
through the views visited, and finds the view named on show each time.
Nothing needed building: the console already did all four.

**What to enter instead** ([Amendment 52](adr/0036-local-web-console.md#amendment-52-2026-12--a-refused-field-says-what-to-enter-instead)).
A refused field says what to enter instead where the console knows it.
The three passphrase refusals now say which passphrase they take, set-up's
confirmations say to type the same in both fields, a password that is the
passphrase says to choose another, and three of set-up's findings against
a passphrase say what to change. A refused sign-in suggests nothing.

**What a field takes** ([Amendment 53](adr/0036-local-web-console.md#amendment-53-2026-12--a-field-says-what-it-takes-in-words-on-show)).
Every field is named by words on show, and a field that takes a form a
person could not guess says it, and what blank means, in its label or the
line that describes it. Six fields named by no words on show are
labelled, and eighteen labels now say the form, the meaning of blank, or
which way a priority goes.

**What colour tells** ([Amendment 54](adr/0036-local-web-console.md#amendment-54-2026-12--a-state-told-by-colour-is-also-told-in-words)).
Whatever is drawn in a state colour tells its state in words besides. A
step done in each wizard carries a check mark heard as "done"; the
passphrase's strength is said beneath its meter; a draft's defect begins
"To fix" and its warning "Worth knowing"; an exclusion is heard as one;
and while updates are held the connection's dot shows no state.

**Where a link goes** ([Amendment 55](adr/0036-local-web-console.md#amendment-55-2026-12--a-link-says-where-it-goes)).
Every link, and every button drawn as one, is named by words that say
where it goes, and no two named alike beside the same words go to
different places. The rule is a guard: the seven view tabs, the link
past the bar, the configuration link of a console with no set, a job's
details, the picker's folders and a backup's folders all said so already.

**Headings and labels** ([Amendment 56](adr/0036-local-web-console.md#amendment-56-2026-12--a-heading-says-what-it-heads-and-a-label-tells-its-field-apart)).
Every heading is named by words that say what it heads and heads
something, and no two fields named alike are left without a named group,
dialog, region or row to tell them apart. The Maintenance view's two
cards that each ask for a set and a destination did not: each action
card is now a group named by its heading. The restore wizard's folder
field, named like the choice beside it, has a label of its own.

### 0037 — the configuration lifecycle joins the contract

Contract 1.7: set CRUD with retention and per-destination overrides riding the
descriptor (null preserves, an empty policy clears — a 1.6 client's upsert
changes nothing it cannot say), destination CRUD, `list_pairings`,
`browse_folders` (names only, files on request for the selection tree),
`validate_set_draft` (rule defects verbatim, schedules answered with their next
occurrences), and ADR-0030 Amendment 4's invite verbs. The schedule is parsed
at the boundary and refused with the parser's own defect — before this, a typo
saved cleanly and failed permanently at the next pass. Deletes never cascade
and never erase: a set removal names the staging archive and the copies each
destination keeps (FR-DEST-007, met); a referenced destination refuses,
naming its sets. Edits preserve list position; a destination rename follows
through to referencing sets.

Two things landed under this decision that are bigger than verbs. **Include
rules are now enforced at capture** — `IsCaptured` had no production caller,
so a set could say "photos/** only" in its signed policy manifest and capture
everything; the filter now lives in `Repository/SnapshotPublication.cs`'s tree
publisher, files skipped and empty non-captured directories folded away,
proven by `Repository.Tests/SnapshotPublicationTests` failing first. And the
**invite-authenticated pairing** of ADR-0030 Amendment 4: `PairingInviteStore`
beside the grants, the ceremony's MAC-for-string substitution over transcript
and channel bindings, the listener routing a first-frame `PairOffer` to it,
and the whole path proven over real sockets — the Mallory relay defeated in
invite mode, a spent code refused, nothing pinned on any failure
(`Protocol.Tests/InvitePairingTests`, two real services in
`Hosts.Tests/InvitePairingCommandTests`) — and the arc the invite exists for,
invite to destination to unattended fan-out to restore after the source's
loss, held together end to end in `Hosts.Tests/AlternateSiteTests`.

The web console grew its Configuration surface over all of it: sets with the
folder picker, the selection tree compiling to rules-v1, the schedule builder
previewing real next runs, retention with full-replacement overrides,
destination management, and the invite/pair-with-invite flows.

**Edits keep what no client can see (2026-09, FR-SVC-020).** The destination
upsert rebuilt the declaration from the descriptor and kept only the
verification policy from the stored one. So the two fields later records
added without a wire field were dropped by the first edit through the
service: a peer's drill cadence ([ADR-0054](adr/0054-scheduled-restore-drills.md)
Amendment 3) and a destination's transfer limit
([ADR-0074](adr/0074-background-byte-rate-limits.md)). A console save of a
deep-verify interval was enough to stop a peer's drills or lift its limit.
Both are kept now, and `Hosts.Tests/ConfigurationCommandTests` holds every
field a destination persists to being either carried by the descriptor or
kept by an edit, so the next such field cannot be forgotten the same way.

**The installation's own settings (2026-09, Amendment 1, FR-SVC-021).**
Contract 1.44 lets five settings be changed through the service, which until
now could be set only in the configuration file:
- the background window, the background read limit and the backup pool's
  width, through `get_service_settings` and `update_service_settings`;
- a destination's transfer limit and drill cadence, on its descriptor.

How a request behaves:
- Null keeps a setting, and an empty text or a zero clears it.
- A request applies whole or not at all.
- A refusal quotes the parser's own defect, never the configuration file's
  path.
- The pool's width applies at the next start. Until then `ServiceRuntime`'s
  `BackupPoolWidth` is reported beside the stored value.

The CLI's settings and destination-settings commands, and the console's
Service settings card and destination form, are clients of the two verbs. The
drill cadence gained a load-time refusal of its own; it had been reported
through the deep-verify interval's message.

**A new set in six steps, and placement in the draft (2026-10, Amendment 2,
FR-SVC-022).** The console makes a new set in steps: its name, what it backs up
with its selection filters, and its destinations, each answered before the
next; then its exclusions, retention and other settings, each optional.
Create is offered from the destinations step and sends the one upsert. A step
asks `validate_set_draft` about the draft before the walk goes on, and holds on
a defect. Editing a set keeps the summary. Contract 1.49 lets the draft name
its set, so it is judged for ADR-0051's placement as the save judges it, by the
same code in `Agent/ServiceCommandHandler`. A draft that names no set is not
judged for placement.

### 0038 — a set edit answers with its meaning

Contract 1.8. `preview_set_changes` walks a set's source — under its saved
root and rules or a draft's — and diffs it against the last snapshot using
the tree publisher's **own** unchanged predicates (`Repository/ChangeDetection.cs`,
extracted, not copied), so the preview and the next backup are one judgement:
new, updated, metadata-only, moved, deleted, and — kept deliberately apart —
`no_longer_included`, the file a rule edit stopped capturing, which is not a
loss the next backup would even see. Counts are exact; paths sample up to a
cap because the result crosses the contract. A material `upsert_backup_set`
(root or rules changed) answers `configuration_change` naming the edit and
queues a fire-and-forget reader-lane rescan whose counts land as one durable
per-set notice (`set-changed:{id}`), refreshed by later edits and resolved by
the next backup that completes for the set. The CLI grew `changes`, the web
set editor a preview button and a saved-with-meaning dialog — and a material
edit saves only through a two-step confirmation: the comparison shown first,
files that would stop being included called out with a danger-styled Apply,
Back returning to the editor with the draft intact. And `run_backup`'s
`full` flag — accepted and **silently dropped by the service** while direct
mode honoured it — is plumbed through scheduler and runner, proven by a test
that reads `FilesReused == 0` off the progress channel. Recorded costs, not
fixed: a re-included file re-captures with severed ancestry (manifests are
immutable), a root change reads as delete-all-plus-new-all, and a hand-edit
of `config.json` bypasses the rescan hook — the next backup still applies it.

Amendment 2 (2026-10) made the save act. The owner asked that a saved change
to a set's sources, filters or exclusions start a scan that settles what needs
backing up, so a material edit now queues a backup under the new settings at
once, as a person's request, with the set's fan-out after it. A run already
queued or under way captures the settings it was queued with, so it cannot
stand in: the edit's backup follows it as soon as it settles, and several
edits during one run owe one run after it. The notice now follows the
settings rather than the clock. Each set's settings have a generation that a
material edit moves on (`Agent/SetSettingsGenerations`), and only a run that
captured the current generation resolves the notice. A rescan raises it only
while its generation is current and uncaptured, so a rescan held behind a busy
reader lane cannot raise a notice the backup has already answered. The tests
hold runs at the start of scanning and occupy the reader lane, so each
ordering is one the test arranges rather than one it hopes for. Purging stays
with retention, as the owner chose: deleted and excluded files leave the
backup from the new snapshot on.

Amendment 3 (2026-12) fixed a follow-up that could be lost. The request was a
flag on the set that whichever of its runs settled next took. A run's journal
row settles before the queue lets the run go, and a settled row lets the
set's next run begin, so with the default pool of two an earlier run still
closing could settle after an edit made during the run beside it. It took
the request, found that run under way and let the request go, and no backup
under the new settings followed. The request now names the run under way
(`Agent/SetSettingsGenerations`, `Agent/Scheduler`), and only that run's
settle takes it. The test holds the earlier run in its closing, after its
journal row has settled, so the order is one the test arranges.

### 0039 — the loops close where the operator lives

Contract 1.9. Notices are a contract surface at last: `list_notices` answers
the ledger structured — id, key, message, raised-at, acknowledged-at, oldest
first, history behind a flag — and `acknowledge_notice` stamps rather than
erases; the console's Notices view acknowledges per row, and the agent's
`notices --ack` now routes through a listening service's live store
(falling back to the file only when nothing holds the state directory),
ending the second-writer race on `notices.json`. A pairing can be **ended**
from a console: `unpair` shares the agent verb's mechanics verbatim
(`Agent/PeerUnpairing.cs` — resolve-or-refuse-ambiguity, best-effort
15-second-bounded termination announcement, revoke, tombstone), is refused
while a configured destination references the fingerprint, and carries an
optional endpoint because the honest order deletes the address book first.
And `list_directory` became a small time machine: per-entry modification
times, new/changed/same markers by recorded object identity against the
set's previous snapshot, the names deleted since it as their own list, and
the predecessor's id — folders deliberately claim nothing, because access
times ride the tree head and the scan itself moves them. The wire `kind`
finally says `directory` (the enum's `directoryplaceholder` had leaked, and
no client's check matched it). The console grew the Pairings table, the
explorer's badges, times, deleted rows and older/newer rail, folder pickers
for restore output and destination paths, a confirmed full re-capture, and
"what changed?" on the overview card.

### 0040 — several folders, one snapshot

Contract 1.10, configuration schema 3. A backup set now captures **several
folders into one snapshot**: one root keeps the pre-multi-root byte shape
exactly, and past one, `Filesystem/MultiRootScan.cs` stitches per-root scans
under a synthetic `/` whose children are label-named directories in raw
UTF-8 byte order, with rule subjects `<label>/<relative>` fed through
`ScanOptions.SubjectPrefix` so walk pruning still works. The snapshot's one
`source_filesystem` map is the conservative intersection of the per-root
probes. Labels are materialised **once, at upsert** (leaf name, `root`
fallback, numeric dedupe) and persisted — never derived on read — and the
1↔N transitions re-anchor the saved rules (label prefix gained or lost; a
stripped single component becomes an exact-path regex rather than widening
to the any-depth shorthand), narrated in the material-change answer. The
runner refuses recoverably naming every missing root; the preview verb
gained draft `roots` and answers a brand-new set against an empty baseline;
the failure domain answers for the weakest root. Restore needed no change:
`<output>/<label>/…` through the existing planner. The console's editor
became a machine-wide checkbox tree — marks inherit from the nearest marked
ancestor, tri-state where a subtree disagrees — compiling to roots plus
excludes only (the deepest fully-ticked folder *is* the root); re-ticking
under an unticked parent triggers the exclude-wins wall (sibling
enumeration plus the new-arrivals warning), and feedback is an instant
summary plus a debounced draft-roots preview walk. Proven live end to end:
reopen, second root, wall, save, backup, labelled browse.

### 0041 — restore walks in through the front door

Contract 1.11, receipt schema 4. Restore became a guided wizard — passphrase,
source, effective date, files, target, run — and every step landed as engine
or contract surface rather than page logic. The passphrase gate runs **in the
console process** against the archive's own descriptor
(`Web/ConsoleRestoreGate.cs`, a real Argon2id derivation compared against the
sealing public key), so NFR-SEC-009's wall stands untouched; the console dependency rule gained exactly one named
exception for that class. Restore **sources** are server-side handles
(`open_restore_source`): the staging archive, a local-path destination's
replica, or a **paired peer's replica over the wire** — the latter via the
new peer-protocol retrieval feature ([spec 07](../specifications/peer-protocol/07-retrieval.md),
messages 272–277, owner inventory, identical refusals), with
`Agent/PeerRetrievalObjectStore.cs` adapting the session so the repository
open, catalogue rebuild-plus-projection and restore run over the wire
unchanged — proven by a service-level drill that deletes the staging archive
outright and restores byte-identical files from the peer. The planner takes a
prefix **list** (one run, one receipt, ancestor subsumption); the run options
finally reach the wire: `target: original` maps label slices back onto the
set's configured roots, `existing: rename` is the new `WriteBeside` policy
(`name (restored 2026-08-18).ext`, existing file untouched), `overwrite` is
`Replace`, and absent options reproduce the old behaviour byte for byte. The
receipt persists to `<state>/receipts/<run>.json` on every run. Proven live: a
Playwright walk of all six steps, wrong-passphrase refusal included, ending on
restored bytes and the receipt path.

The targeted blob load this record added — open the plan's own blobs rather
than every footer in the store — was the right half of the answer and was
reached by one of the three restore paths. It is no longer what a restore
uses at all: [ADR-0068](adr/0068-the-catalogue-directed-restore-read.md) opens
no blob on the happy path, because opening one costs three ranged reads before
a byte of payload. `LoadBlobsAsync(blobStoreKeys, …)` stays, and its callers
are now the two that genuinely want a footer in hand —
`Replication/ReplicaVerifier` and `Agent/CatalogueRebuild`.

The gate this record put in the console process checked the passphrase against
the archive on the console's own disk, so it worked only beside the service,
and anywhere else it offered to continue unchecked; the service itself
answered any signed-in caller. Amendment 1 moves the gate to the service
([ADR-0089](adr/0089-a-backups-file-names-need-the-passphrase.md)). The
wizard's check now reads the facts the service publishes and proves a grant
per set against each set's sealing key, wherever the console runs, and there
is no way past a passphrase it could not check.

### 0042 — the hub that cannot read what it keeps

Built end to end. Repository format v2 severs writing from reading: one
passphrase — entered at setup, at adoption onto a new service instance,
and at restore, and persisted nowhere — derives via Argon2id an X25519
public key that seals file contents, plus the symmetric write bundle
(metadata, content-id, key-id, signing) the service keeps so browsing,
planning, dedup bookkeeping, trim, replication and structural
verification work without it. The private key is never stored in any
form; restore re-derives it, and the grant lives only inside a
restore-source handle. Data-blob footers sit on the structure plane so a
write-only holder still reads its own blobs' record tables; the sealed
spool resumes via the checkpointed content key; verify-on-reuse answers
`Unavailable` rather than pretending. Contract 1.12 carries the two
ceremonies as sealed envelopes to the service's published recipient key
— the one permitted transit shape (NFR-SEC-009 as amended, fenced both
ways by `KeyMaterialConfinementTests`) — and the service starts without
a passphrase when its sets are provisioned. The CLI creates with
`init --acknowledge-loss` and derives its direct-mode authority from
`--passphrase-env`; the console runs both ceremonies in its own process. Proven by the end-to-end drills in
`WriteOnlyRepositoryTests` (repository), `WriteOnlySetTests` (service —
including the machine-migration adoption: metadata unreadable on the new
machine until the passphrase re-enters, wrong passphrase refused by
public-key mismatch), `WriteOnlyCommandTests` (CLI),
`WriteOnlyCeremonyTests` (console), the committed
`fixture-repository-v2` read contract, and a live Playwright walk from
the provisioning dialog to byte-identical restored files. Losing the
passphrase loses the backup, acknowledged at setup; there is no
passphrase change (03 §7).

**Since 2026-09 this is the only format.** Format 1 was withdrawn before any
freeze ([ADR-0014 Amendment 1](adr/0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)): the opt-in at creation is gone, `Domain/FormatLimits`
names one format version, `Repository/RepositoryLifecycle` has one create
from a credential, one create from a passphrase, one open with the credential
and one open for reading, and `Repository.Crypto/RepositoryWriteCredential` is
the hierarchy — `KeyHierarchy` and the master-key half of `Repository.Crypto`
are deleted. The service's passphrase mode, its keystore and the
`unlock`/`lock` verbs went with the only archive they could open;
`Repository.Tests/EndToEnd/RepositoryLifecycleTests` holds the refusal of a
format-1 descriptor by name.

A restore routed through a set-up service — the CLI's `restore` in
client mode and over `--connect` — runs the same ceremony the console
does, from the shell: `describe_service` publishes the installation's
public derivation parameters and sealing public key (contract 1.30), the
CLI derives the authority from `--passphrase-env`, proves it against the
published key before sending anything, opens a restore source under the
sealed grant and restores through it (`Cli/OperationGateway`,
`Hosts.Tests/ClientModeTests`, `Hosts.Tests/RemoteConsoleTests`). Without
the passphrase the verb is refused naming the flag rather than restoring
nothing.
### 0070 — the disaster-recovery path is written down and not yet built

Specified only, and deliberately filed as such rather than folded into
0041's "built": the decision, the peer-protocol exchange and the
architecture section exist; no code implements the claim, and no test
exercises it.

The gap it answers was found by a coverage review, and is worth recording
because it read as covered. Two drills come close and neither reaches it.
`Hosts.Tests/PeerRetrievalTests` and `Hosts.Tests/AlternateSiteTests`
destroy the source's **archives** and recover from a peer — but both keep
the state directory, so the device keypair and the pairing survive with
them. 0044's installation-kit drill deletes the **entire state
directory** — but recovers with the standalone tool against an archive
still present on local disk. Total loss is the intersection neither
covers: the state directory *and* the archives gone, the only copy at a
peer, and therefore a device identity the peer has never seen.

Under today's rules that recovery cannot succeed, and every rule
involved is individually correct — attribution is keyed to the lost
fingerprint ([peer-protocol 05
§2](../specifications/peer-protocol/05-quotas.md)), the owner inventory
answers for the dialling identity ([07
§3.5](../specifications/peer-protocol/07-retrieval.md)), and the restore
path matches candidates on a `backup_set_id` the lost configuration
held. `Agent/RetrievalResponder.cs` and
`Application/ReplicaOwnerStore.cs` are where the first two live today.

What remains to build: the claim key derivation, the claim frames and
their negotiated feature, the ledger's token and public-key fields, the
`claim_replicas` verb, and the drill that destroys both stores and
recovers over the wire. The one requirement it still owes — FR-DR-005 —
carries an honest unbuilt marker in the
[traceability matrix](requirements/traceability.md) until then.

**FR-DR-005 is built (2026-09)**, on ADR-0053's ceremony rather than this
record's, which the merge removed: this record's decision 7, reading
unattended and deleting only once the destination's operator acknowledges
the claim, is [ADR-0053 Amendment 4](adr/0053-peer-claim-and-configuration-recovery.md#amendment-4-2026-09--a-claim-is-held-until-the-destinations-operator-acknowledges-it).
See [0053's notes](#0053--the-claim-is-built-the-shape-is-not).

### 0072 — the two things live capture cannot do

Partly built: steps 1, 2, 3a and 3b of the seven its first amendment plans. Written after the adverse-I/O coverage pass put numbers on
live capture's limits, and it has two of them. A file that is written
continuously exhausts the read budget, so the last read is published torn with
a diagnostic and a clean `capture_status`. And on Windows a file held with
`FILE_SHARE_NONE` is not captured at all — the POSIX walk reads a descriptor it
already holds, so a lock on the name cannot reach it, but Windows takes no such
handle and the open simply fails. That is Outlook PSTs and live database files
absent from Windows backups, which is not a degradation but a hole.

A snapshot fixes both, and the obstacle is privilege rather than API. The agent
runs as a named ordinary account because the keystore is scoped to that account
([0033](#0033--the-os-can-own-the-process)); elevating it to reach VSS or
`lvcreate` costs unattended unlock. The decision is a separate privileged
helper that creates and releases a snapshot and knows nothing else — no
repository, no keystore, no key material.

The VSS interop path is deliberately left open and gates the Windows half:
there is no COM anywhere in this solution, every P/Invoke is source-generated,
and the usual managed wrapper is unmaintained on an end-of-life target
framework.

[Amendment 1](adr/0072-snapshot-based-capture.md#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot) accepted the record and
built the engine's half with nothing privileged behind it. A publication asks a
provider for a **volume snapshot** of each root's volume before it counts, reads
each root from where the provider says, and records the root where it is
declared and the weakest consistency method any root got. A provider that fails
leaves every root read live, recorded as 1, and what was taken is released
once, however the publication ends. No provider takes a volume snapshot yet,
so every backup is still live and records 1.

[Amendment 2](adr/0072-snapshot-based-capture.md#amendment-2-2026-12--the-probe-names-the-mechanism) is step 2. The probe now
describes the volume each root is on — its mount point, filesystem and source —
and names the volume snapshot it offers, with what that mechanism will need: a
shadow copy's volume GUID path, an APFS volume's device, the root of the Btrfs
subvolume holding the root (which a nested subvolume makes other than the one
mounted), a ZFS dataset, an LVM volume group and logical volume. Or it says
none, and why: "this root is on ext4 with no volume manager; captures will be
live". Extending it found the probe's filesystem name, which every snapshot
signs, wrong five ways: a Linux mount matched by string prefix, so `/homes`
fell under `/home`; the Linux mount table's escapes never decoded; a root
through a link named by the link's volume; every macOS volume called APFS; and
a Windows volume mounted at a folder named by its drive letter's. All five are
fixed. The reason is reported in step 4, where the setting it describes lands.
It also found that a Btrfs volume snapshot holds a nested subvolume as an empty
directory, which the walk would enter and record unlike the live boundary;
step 3 inherits that.

[Amendment 3](adr/0072-snapshot-based-capture.md#amendment-3-2026-12--the-helper-and-its-boundary)
splits step 3 in three and builds the first: the **snapshot helper** and its
boundary, with no mechanism behind it. The helper is a process of its own. A
caller names a path and nothing else; the helper probes it, chooses the
mechanism, and answers the volume snapshot's name, its root and what it
copies. It releases only a name it took, reaps its own prefix by name as it
starts and once a volume snapshot is a day old, and holds at most eight. It
admits the account it was started naming and root or the administrators, by
the name the operating system gives the caller, and refuses anything outside
its own small protocol without ending. Its closure is held to the probe and
its boundary by test. The agent's provider asks it once per volume, reads
each root at its own path beneath the answer, and reads live, saying why,
where the volume offers none, no helper is installed, the helper refuses or
does not answer in time. No mechanism is built, so the helper refuses every
take, and no host passes the provider.

[Amendment 4](adr/0072-snapshot-based-capture.md#amendment-4-2026-12--btrfs) is step 3b: **Btrfs**, the helper's first
mechanism, by the kernel's own ioctls. A volume snapshot is kept read-only at
its file system's top level, in a folder only root may enter, reached through
a mount of the top level the helper makes for the moment; never beside the
subvolume, where it would sit in the tree of the subvolume above. It is shown
read-only, running nothing, beneath the helper's folder, so the helper and the
agent must share the machine's mount namespace, which step 3c's service
definition keeps. And it is taken only of a subvolume whose root every account
may reach live, since the folders above a subvolume are what a volume snapshot
does not keep. The walk now names every entry it reads through a volume
snapshot by the declared root's device, so a second backup through a fresh one
reads no file left alone and finds a rename; and it records a nested
subvolume, which a Btrfs volume snapshot holds as a placeholder, as the live
folder with its boundary. CI makes a Btrfs file system on a loop device for
its root step, which proves all of it as root.

[Amendment 5](adr/0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log) is step 3c: the helper as a **service**. The agent's `install
--snapshot-helper` prints its definition for systemd, launchd or the Windows
SCM, made by the same builders as the agent's and never applied, naming the
account the agent's own definition runs as as the one the helper admits. The
systemd unit takes no mount namespace, says why, and is hardened by settings
that leave the namespace alone, among them a capability bounding set of the
four the helper fails without. Stopping the helper now releases what it holds
and removes its socket; a start it refuses says why and exits non-zero; and
under the SCM it reports as a service does. It logs, events 4200 to 4299, to
its output, which each manager keeps. Its live tests run under systemd and
launchd in CI's root step and under the SCM on the elevated Windows runner;
they were skipped where the step was built, a container with no service
manager.

[Amendment 6](adr/0072-snapshot-based-capture.md#amendment-6-2026-12--a-sets-setting) is step 4a: a set's **setting**,
`capture_through_volume_snapshot`, true or false and off unless set, in
configuration schema 16 with nothing to migrate. The service's backups of a set
that asks take their volume snapshots through the helper, over the local probe
and the agent's client; every other set reads live, as before. Where no volume
snapshot is taken of a root's volume, the root is read live, the snapshot
records 1, the backup completes, and it says why in its job's detail as well as
the log, from the reasons the publication now returns. An edit through the
service keeps the setting, which the contract does not carry yet. Direct mode
does not ask the helper, whose client is the agent's and which admits only the
service's account, root and the administrators, and its report says so. The
end-to-end tests back a set up with the service's own runner through a helper on
CI's Btrfs file system. They sit in the helper's test project, because every
helper reaps the file system's shared top level as it starts and the root step
runs the test projects side by side.

[Amendment 7](adr/0072-snapshot-based-capture.md#amendment-7-2026-12--the-setting-through-the-contract) is step 4b: the setting **through the contract**
and both clients, at contract 1.113. A set's descriptor carries
`capture_through_volume_snapshot`; an edit that says nothing of it keeps what
the set has, so a client before 1.113 changes nothing of it, and a new set that
says nothing does not ask. A set's status says that it asks and gives the
reasons its last backup read live, each once, kept under the state directory for
each set as the files its last backup did not fetch are, and let go of by a
backup that gives none. The console's other settings offer it as a tick, off for
a new set, with a line saying it needs the snapshot helper; an edit sends what
the tick shows, and a set's card gives each reason. The command line edits no
set and gains no verb for it: the set's status line prints
`capture:volume-snapshot` and `read-live`, with each reason beneath. The
diagnostic bundle's copy of a set carries the setting.

[Amendment 8](adr/0072-snapshot-based-capture.md#amendment-8-2026-12--the-report-at-configuration-time) is step 4c: the **report at configuration time**, at
contract 1.114, which this record's Decision promised for the Linux caveat.
Answering a draft, the service probes each root as its own account and says the
volume it is on, what that volume offers or, where it offers none, the probe's
reason in the probe's words, and, where the draft asks, whether captures will
be through a volume snapshot or live and why. To know what the helper takes, it
asks: the helper's protocol gains `describe`, naming a kind of volume snapshot,
which the helper answers from its mechanisms, probing and taking nothing and
logging nothing, so a Windows or macOS root reads live today because the helper
has no mechanism for it, rather than through a volume snapshot it would not get.
The helper is asked only where the draft asks, within five seconds. The console
shows the report beside the tick, one line per root, in a set's other settings
and the new-set wizard's last step. The command line gains no report, and the
reasons on a set's status still say "this root".

[Amendment 9](adr/0072-snapshot-based-capture.md#amendment-9-2026-12--vss) is step 5a: **VSS**, and the interop path this
record left open. No dependency was taken: the helper calls `vssapi.dll`'s
exported constructor of the requester's components, then every method through
the object's vtable by function pointer, each slot checked against the public
headers and pinned by a test, every HRESULT named in the failure it raises. It
takes a shadow copy with no writers and not persistent, in the multithreaded
apartment, and answers a name of its own as the root and the volume's mount
point as the base, making nothing on disk. The name is a link to the shadow
copy's device in the object manager, `\\?\FallbackPlan-ShadowCopy-{id}\`,
because a file API will not open the device's own path as a folder: CI's first
take showed it. The shadow copy is held for as long as the helper holds the
components that took it and deleted on release. Its name goes with the
helper's process if it dies, but CI showed the shadow copy does not: VSS still
had one eight minutes after its helper was killed. Another process deletes it
by its id, which the test showed; recording what the helper holds so that the
next start reaps it was left to a step of its own, below. The
helper's host gives it the mechanism on Windows, so the report at configuration
time says a root on NTFS or ReFS will be read through a volume snapshot where
the helper runs, and a set that asks is. The step was built in a Linux
container; its Windows half runs first on CI's elevated Windows runner, which
takes, reads through, backs up through and releases a shadow copy, and kills a
helper holding one. Whether the service's own account, a virtual account and
no administrator, reads through the device is step 5b's. Until then a wrong
answer is safe: the agent's provider reads the root each take answers, and
where its account cannot, releases the volume snapshot at once and reads that
volume's roots live, saying why, so the backup completes as a live one would.

[Amendment 10](adr/0072-snapshot-based-capture.md#amendment-10-2026-12--recording-shadow-copies-and-reaping-them)
is the **reaping** 5a left. Each shadow copy the helper holds is recorded in
the registry, by the helper's name for it and its id, in
`HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies` unless its
command line names another key. The record is written once VSS has given the
shadow copy its id and before it makes it, so a helper that dies mid-take
leaves it, and it is removed only once the shadow copy is deleted or VSS no
longer has it. The mechanism names what is recorded as well as what it holds,
so the keeper's reap as a helper starts deletes by id, from components of its
own, each shadow copy a helper that died left, as CI's test of a killed helper
and the next one started after it shows. A record names a shadow copy the
helper will delete, so the key is judged before every use: its owner must be
the system's account or the administrators, and no account but theirs and the
installer's may be granted a right that changes it. A key it makes is given
exactly that, whatever the machine's own policy for a new key's owner; a key
that fails the judging fails every take, naming the account. Tests record in
keys of their own, so that helpers run at once never reap each other's.

The same amendment closes a gap in the helper's pipe that a push run on
Windows found. The helper made its next pipe instance only once its accept
loop had handed the last one on, and a pipe with no instance reads to the
agent as no helper installed. An agent asking again as soon as it was
answered, on a busy machine, was told so. The next instance is now made
before the one connected is served, as the service's own listener does, and
one whose caller left before the loop came back for it is replaced. A caller
beyond the four connections served at once now waits on Windows, as on
Linux, rather than reading the helper as absent.

[Amendment 11](adr/0072-snapshot-based-capture.md#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does)
is 5b's first part, and built nothing. CI's Windows runner showed a shadow copy
keeping its volume's serial number and each file's index, so a walk through
one gives every entry the live walk's identity, and a second backup through a
fresh shadow copy reads no file it did not change and finds one renamed, as a
live backup does. The naming Amendment 4 built for Btrfs runs on Windows too,
and renames nothing there. The volume was NTFS; ReFS is not shown.

[Amendment 12](adr/0072-snapshot-based-capture.md#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy)
is 5b's second part, and built nothing either. Under the SCM on CI's Windows
runner, the agent as its own virtual account and the helper as LocalSystem,
each registered as `install` prints them, backed a set that asks up through a
shadow copy: the account found the name the helper made, read through it, and
the backup recorded 2. The read-live answer stays for an account that cannot.

[Amendment 13](adr/0072-snapshot-based-capture.md#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)
is 5b's last part, and with it step 5. A real cloud files sync root on CI's
Windows runner showed that a shadow copy's read of an online-only placeholder
is refused, as on a read-only volume, and the provider is asked for nothing,
so a backup through the helper recorded such a file as not fetched. A walk
reading its root elsewhere now gives an online-only file the path its
declared root gives it. The file is opened, revalidated and freed there, and
revalidation holds what is read to the size and time the volume snapshot
gives it.

[Amendment 14](adr/0072-snapshot-based-capture.md#amendment-14-2026-12--apfs)
is step 6, APFS. The helper takes a local snapshot through macOS's own
`tmutil`, which carries the entitlement the kernel's call needs, records it
in a folder only root may enter, and mounts it read-only beneath its folder.
It takes none of a volume whose mount point not every account may reach
live, the reach rule now reading macOS's extended access lists. On CI's
hosted runner `tmutil` first refused every take with error 73: its look-up
of the daemon it asks found no such process, launchd having no job for it on
that image, so a step before the root step loads it. Two faults were found
on the way and fixed. The test helpers looked for a mount at `/tmp`, which
`mount` names `/private/tmp`. And the agent read a root beneath a link where
the local snapshot holds nothing: `/tmp`, `/var` and `/etc` are links on the
system volume, which no snapshot of the Data volume holds. A root's links are
now resolved on macOS as on Linux, before its path is taken beneath the Data
volume's mount point.

[Amendment 15](adr/0072-snapshot-based-capture.md#amendment-15-2026-12--zfs)
is step 7a, ZFS. ZFS's kernel interface takes argument lists in a format of
its own, so the helper runs ZFS's own `zfs` by its full path, as it runs
`tmutil` on macOS. A snapshot is kept in the pool beside every other, so the
helper marks each it takes with a user property, set in the transaction that
takes it, and a release or a reap destroys only a snapshot that carries the
mark: a snapshot a person took under a name of the helper's prefix is never
destroyed. It mounts each read-only beneath a folder of ZFS's own in the
helper's folder, so Btrfs's mechanism, which lists what is shown in its own
folder, never takes a ZFS mount for one of its own. CI makes a pool on a file
for the root step.

[Amendment 16](adr/0072-snapshot-based-capture.md#amendment-16-2026-12--a-volume-mounted-beneath-a-root)
settles what Amendment 15 found of every mechanism on Linux and macOS: a
volume snapshot holds, where another volume is mounted beneath a root, the
folder the mount covers, which the walk through it recorded with whatever was
in it, where the live walk records the mounted volume's root at its boundary.
A walk through a volume snapshot now states each folder where it is
declared, and records one on another device than the declared root's as the
live walk does. A ZFS dataset mounted beneath a root is recorded through a
snapshot as a live backup records it, run after run.

[Amendment 17](adr/0072-snapshot-based-capture.md#amendment-17-2026-12--lvm)
is step 7b, LVM, and with it every step of the record. The probe offers LVM
only for a thin logical volume, which sysfs names as kept on its pool's
device; one that is not would need space set aside for a snapshot, and is
read live, saying so. The helper runs LVM's own `lvm`, refuses a volume whose
pool is four fifths full of data or metadata, the share at which LVM's own
monitoring first warns, and takes a thin snapshot read-only and tagged as its
own in one command; a release and a reap remove only a volume that carries
the tag. CI makes a thin pool on a loop device for the root step.

[Amendment 18](adr/0072-snapshot-based-capture.md#amendment-18-2026-12--the-helpers-programs-where-the-system-keeps-them)
lets the helper find its programs on Linux where the system keeps them.
`zfs`, `lvm`, `mount` and `umount` were run from fixed paths, so a system
that keeps them in `/sbin` or `/bin` took no snapshot of those kinds. Each is
now looked for by name in `/usr/sbin`, `/sbin`, `/usr/bin` and `/bin`, and
the first that is a file root owns and only root may write is run, reached
through folders and links held to the same rule. The search path, which is
the environment's, is never read.

Only a set whose configuration asks is read through a volume snapshot.

### 0071 — recovering the data was only half of it

Specified only, alongside [0070](#0070--the-disaster-recovery-path-is-written-down-and-not-yet-built),
and filed separately because the two are separable: a claim is useful on its
own, for a restore. Neither finishes the disaster alone.

0046 got a rebuilt machine to its data. This one answers what that machine
knows afterwards, which today is nothing: capture rules and root labels are
readable from the replica's own manifests, but the set's name, the **paths**
its labels pointed at, its schedule and its retention policy lived only in
`config.json` and died with the machine. A user looking at restored files has
no way to tell whether anything is protecting them again.

The answer is a **set-configuration object** — type `0x10` at
`/config/<backup-set-id>/…`, [specification 11
§5](adr/0071-recovering-operation-after-total-loss.md)
— written on every publication and on every configuration change, with its
payload **sealed to an asymmetric recipient** so only the passphrase opens it.
That second seal is the load-bearing part: a v2 service is granted the whole
structure plane by design (ADR-0042), so an unsealed record would hand a
compromised write-only hub the user's folder layout, schedule and rules.
`Repository.Crypto/ContentSealing` already provides the envelope, and both
formats already have a recipient key, so no new construction is introduced.

Two findings from writing it are worth keeping, because both were nearly
implemented the other way:

**A configuration change must not publish a snapshot.**
`Retention/RetentionPlanner` buckets snapshots by time and keeps the newest per
bucket, and `SnapshotFact` carries no kind — so a configuration snapshot
published later the same day would be the newest in that day's bucket and would
**expire the day's real backup**. A separate namespace avoids the interaction
rather than teaching the component that decides deletions a new exception.

**The object needs a stated collection root.** Nothing references it, so a
reachability walk alone would collect every one of them and silently disarm
recovery of operation — invisibly, since nothing else reads them while running.
Recorded as [ADR-0009 Amendment
6](adr/0009-garbage-collection-safety.md).

What remains to build: the `fbp/recovery/v1` derivation, the object codec, the
publication and configuration-change write paths, the reconstruction verb, and
the console step that confirms recovered paths rather than capturing from them.
FR-DR-009 carries an honest unbuilt marker in the
[traceability matrix](requirements/traceability.md) until then.

> **2026-09:** FR-DR-009 is built by [ADR-0061 Amendment 2](adr/0061-adopt-a-destinations-archives.md#amendment-2-2026-09--a-recovered-configuration-is-confirmed-before-it-takes-effect),
> not by the reconstruction verb this record specified. The step that
> confirms recovered paths is adoption's own preview. See
> [0061](#0061--the-rebuilt-machine-resumes).
>
> **2026-10:** what this note says remains to build will not be built, and
> what the merge had left of it is gone. The object codec, the recovery
> recipient and object type `0x10` had been carried across despite the row
> above saying otherwise. They are removed, `0x10` is reserved, and the
> `/config/` namespace and §1's listing are withdrawn from the specification
> ([02 §3.1](../specifications/repository-format/02-identifiers.md#31-object-types),
> [01 §2](../specifications/repository-format/01-object-layout.md#2-namespace),
> [11 §1](../specifications/repository-format/11-lifecycle-objects.md#1-what-these-are)).
> T-22 now describes the policy manifest's posture, which does not seal the
> set's shape from the hub.

What the checker cannot do is judge whether "built" is generous. That is a reading, and it is repeated whenever a phase closes. It also deliberately does not compare these states against each ADR's `Status:` line: that line records whether a *decision* was accepted, which is a different question from whether the code does it, and collapsing the two would lose both.

---

**See also:** [Abandoned choices](decisions-abandoned.md) — what was considered and rejected, and why · [Traceability](requirements/traceability.md) — requirements to tests · [Roadmap](roadmap.md)

### 0065 — one leaf instead of the blob

A source with no second copy proved a peer held a sealed blob by pulling the
whole blob back and hashing it. The cheaper message —  the peer hashes its own
copy and answers — was refused by
[ADR-0058](#0058--what-the-adapter-does-not-carry) as a self-report, because a
bare digest is an answer the peer may have cached at receipt and kept after
discarding the bytes.

**What is built.** `Repository.Crypto/BlobMerkle` is the commitment: an RFC
6962 tree over one-mebibyte leaves of the flat digest's own preimage, with the
preimage's length hashed into the published root under a prefix of its own.
Since [ADR-0065](adr/0065-merkle-commitment-and-chunk-possession.md) Amendment 1
the tree, the bound root, the path and the verifier are
`Bodu.Security.Cryptography`'s `MerkleTree`, and `BlobMerkle` is the format's
binding of it ([ADR-0019](adr/0019-third-party-dependency-policy.md)
Amendment 4). `BlobMerkleAccumulator` rides the calls that already feed the
blob's digest, streaming each leaf into its hash so the tree costs no second
pass and holds no leaf, and the spool resume hands it over as it hands over the
hash. `Repository.Index/IndexDeltaCodec` carries it as delta key 11,
parallel to `covered_blob_ids` and never alone; `Repository/SnapshotPublication`
publishes it only at repository format 3 or above, because an unknown key in a
delta is refused rather than skipped and a format-2 repository must stay
readable to builds that predate the key. `Repository.Catalogue/Catalogue` keeps
it at schema 7 beside the digest, upserted by its own statement so a later
digest-only delta cannot erase it.

On the wire, `Protocol/PeerRetrievalMessages.cs` types 278–279 under the
`chunk-possession` feature: `Agent/RetrievalResponder` streams its own copy,
hashes every leaf and answers with the challenged leaf's bytes and its path;
`Replication/ReplicaVerifier` checks the bytes against the signed root and
counts the proof as its own tier, ahead of the whole-blob digest tier and
falling through to it. `Application/DestinationSyncStore` schema 4 and contract
1.34 carry the count apart from the digest tier's, because a chunk proof
samples the blob where a digest proof reads all of it.

**The binding is the part worth remembering.** Plain RFC 6962 takes the tree
size from its caller, and a four-leaf tree's first path verifies under a
claimed size of three. At a peer the size comes from the length the destination
declares for its own copy, so without the length in the root a destination
could understate its copy by a leaf and exempt that leaf from ever being drawn.

**What is not.** The service still creates format 2, so no live installation
publishes a root. Since [0066](#0066--two-objects-carry-one-version) that is
every set the product creates, so this tier is reachable by an ordinary
installation rather than only through a test-only seam on
`Agent/ServiceRuntime`; a set still at format 2 publishes no root and is
proved by reading the whole blob back. A local-path destination is not challenged this way
— there is no link to spare — and a chunk proof establishes one leaf, never the
blob.

### 0066 — two objects carry one version

Two slices built format 3 and nothing live wrote it: the only creation surface
was `init --format-version 3`, which the service never calls, so no repository
published a Merkle root and no peer could be challenged for one leaf. The
creation default moved — `Domain/FormatLimits` and
`Agent/ServiceRuntime.ArchiveFormatVersion`, which stopped being a test-only
seam — and the other half of the question is what happens to a repository that
already exists.

**Not a rewritten descriptor, and this was established by reading rather than
argued.** `Agent/DestinationShipSink` seeds a destination with the descriptor
if absent and never again, a peer commits an object it lacks and keeps the one
it has, and `repository-format` may not be named by a retention instruction —
so a rewrite moves the source alone and leaves every copy claiming the older
format over newer blobs. An append-only signed record under `format-upgrade/`
needs none of that, and propagation turned out to cost nothing: there are no
accept lists to widen. `Replication/StoreToStoreCopier` keeps a deny list with
a catch-all phase, `Agent/ReplicationResponder` validates that a committed key
parses and nothing else, and `Agent/DestinationShipSink` branches on `blobs/`
and forwards the rest.

**What is built.** `Repository.Format/Lifecycle/FormatUpgradeRecord` is the
record, its encoding and `EffectiveVersion` — the pure decision the engine and
the recovery tool share, each doing its own listing, so
`FallbackPlan.Recovery`'s dependency closure does not widen.
`Repository/RepositoryLifecycle` reads it on every open and writes it under
the repository's **signing** key, not the reclaim key: an upgrade changes what
the writer emits and destroys nothing, so a set-up installation upgrades
without the passphrase. `Agent/ServiceRuntime.UpgradeSetFormatAsync` writes
the record to the set's own store and evicts the cached archive handle in one
method, because the effective version is fixed at open and a write without the
eviction would leave the service sealing the older format until it restarted.
`Agent/ReplicationResponder` refuses an instruction that names the record —
the one real work item, and the one that stops a commander reverting a
replica's format claim. The way in is contract 1.36 `upgrade_set_format`, the
`upgrade-format` agent verb and a console control on the notice the service
raises at archive open.

**What is not, and what it costs.** There is no downgrade.
An older build meets an upgraded repository at its **first newer blob** rather
than at the door, because the descriptor's feature list is unchanged — it
refuses, so *refuse, never misread* holds, but it reports damage rather than a
format it does not know
([0014](#0014--one-format-and-a-refusal-by-name)). And a destination holds
newer blobs before it holds the record that explains them, until the sync
after the set's next backup: a capture ships what it wrote, and the record is an
ordinary immutable object no capture produces. That costs nothing, because every blob
declares its own container, and `Hosts.Tests/FormatUpgradeTests` pins both
sides of the window rather than hiding it behind a sync.

**Above the newest it implements, a build reads and writes nothing**
([Amendment 1](adr/0066-the-format-upgrade-record.md#amendment-1-2026-10--a-build-writes-only-a-format-it-implements)).
The effective version is whatever the newest verified record names, and until
this amendment a format-5 build wrote into a repository at 6 as though 6 were
5. Now `Repository/PublicationOrchestrator`, `Repository/CompactionPass`,
`Retention/RetentionRunner` (on an apply) and `Retention/SnapshotDeletion`
each throw `Repository/NewerFormatException`, naming both versions, before
they write a key. `RepositoryLifecycle.WriteFormatUpgradeAsync` refuses a
record above this build's version, and `Domain/FormatVersions` names no
container for a version it does not write. `Retention/DestinationConvergence`
refuses the keep-set, so each destination gets a whole copy and nothing is
deleted on this build's reading of a newer index. The archive still opens on
every path, so listing, restore, verify and copy go on. The service raises
`format-newer` at open, fails the backup permanently and answers a writing
command `refused`; the CLI prints the refusal and exits 1. A build older than
this one is not reached, which is why the refusal ships before format 6.

### 0067 — the rewrite that holds no key

**Built end to end**, in five commits, and the backlog it acts on had been
printed by the planner since the planner was written. `Retention/CollectionPlanner`
now names the partly-live blobs rather than counting them;
`Retention/CompactionPolicy` prices them by what a rewrite *reads* — live
bytes plus dead — and picks the ones past a dead fraction and a reclaim floor,
under a per-pass byte budget; `Repository/BlobCompactor` copies each live
record's sealed bytes through `Repository.Packing/BlobWriter`'s
`AppendSealedRecordAsync`, re-framing only the header;
`Repository/CompactionPublication` publishes the supersessions with the
covered digests and Merkle roots, split at blob boundaries because
`Repository.Index/IndexDeltaCodec` is the one metadata codec with no size
guard; `Repository/CompactionPass` orders the whole thing — intent, seal,
upload under extensions, publish, retire last — and
`Agent/ServiceCommandHandler` runs it as the third phase of `retention --apply`,
beside the peer convergence and inside the set gate.

**The compactor holds no content key**, which is the claim the record is named
for and is asserted rather than argued: `Repository.Tests/Packing/BlobCompactionTests`
constructs it with nothing that could decrypt and watches it complete, and the
relocated ciphertext is byte-identical to the source's.
`Repository.Packing/BlobReader`'s `ReadSealedRecordAsync` is the one read in
the product with no key path at all — it shares the header/table cross-check,
so a compactor cannot faithfully relocate corruption.

**The pass deletes nothing.** `Retention/CollectionPlanner` learned the one
thing that makes the space come back: a record whose location the index has
moved is dead where its bytes still are — guarded so that a supersession into
a blob nobody holds condemns nothing, which is the inverse of
[0025](#0025--decrypt-and-reseal-superseded-for-format-3)'s exit criterion 12
and the half that loses data if it is got wrong. The tombstone, the grace and
the sweep are the collector's, unchanged, so the reclaim lands two passes
after the rewrite rather than one.

**What is not.** A format-2 set is refused by name and told the remedy, and
quietly when there was nothing worth rewriting anyway. A peer's replica is
never compacted: outside a run `Agent/DestinationShipSink`'s read order takes
local paths only, so the limit is stated rather than coded, and a set whose
destinations are all peers — or all away — plans nothing rather than failing.

**Nor one whose relocation would not stand.** Between two writers the
writer id decides a relocation
([0008, 0017](#0008-0017--the-deltas-are-built-format-5-checkpoints-them-and-two-writers-are-ranked-by-id)),
so a writer whose id sorts lower leaves whole a blob whose live records the
other writer's entries hold. `Retention/CompactionPolicy` says why, and
`Repository/CompactionPass` declines such a blob before its intent if one
reaches it.

**And the tombstone now says which of the two it was.** This record's first
named follow-up was withdrawn rather than deferred: it claimed the collector
"does not know provenance", and `Retention/CollectionPlanner` was already
computing the distinction, because separating an object nothing reaches from
one the index has moved is what decides condemnation at all. Deriving the
reason needed no coupling, no durable state and no message from the compactor.
Looking for it found that the reason had never carried information at all —
both of `Retention/StagingSweep`'s call sites hard-coded *unreferenced*, so
three of specification 11 §3's four values were declared, encoded, decoded and
round-tripped by tests while nothing wrote them. The reason is inside the
signed bytes, which makes it the repository plane's half of FR-GC-008's audit
record rather than an annotation.

**And it takes data blobs only**
([amendment](adr/0067-the-keyless-compactor.md#amendment-2026-10-compaction-takes-data-blobs-only)).
Proving Phase 4 found the policy choosing a metadata blob. A metadata
record carries no sealed record key, so copied into the data blob the
compactor writes it was framed eighty bytes wrong, and
`Repository.Packing/BlobWriter`'s mismatch error ended the retention command
with no report, on every pass after. `Retention/CompactionPolicy` now takes data
blobs only, reading the class with `Repository.Packing/BlobStoreKeys`'s
`ClassOf`; `Repository/BlobCompactor` refuses any other source by name before it
writes; and the dry run counts metadata blobs on a line of their own. A
metadata blob's dead bytes come back when the whole blob dies. The test that
found it is the first to compare bytes after compaction: compacting every data
blob in an archive changes no byte of any snapshot or manifest
(`InterruptionTests/CompactionInterruptionTests`).

**Its order is proved against the service** (decision 2). A direct-ship set's
compaction, cut after each of its five steps through the sink, still restores
and is finished by the next pass (`Hosts.Tests/CompactionRetentionTests`). A
cut before the index moves leaves the blob that pass uploaded to its unretired
intent, which covers it until the intent expires.

### 0068 — a restore fetches what it needs

NFR-PERF-009 budgets a restore at 1.2× the distinct blobs holding the segments
it needs, and had never been met. Three terms, and the arithmetic says all
three were needed: the load was proportional to the **repository** rather than
to the restore; each blob it read from was opened through its locator and
footer, which is three GETs before a byte of payload; and every manifest and
every segment was a ranged read of its own, although a file's records sit next
to each other in the blob they were written into. Coalescing alone reaches
`2(B + M)`, which does not fit `1.2B` either, so the first run of a blob
reaches down to offset 0 and takes the envelope with it — the fold is required
rather than an optimisation.

`Repository.Catalogue/Catalogue.ResolveLocation` answers every field a ranged
record read wants, so `Repository/RepositoryReader` reads from there and opens
a blob's footer only when that fails. It is safe because it fails **closed**:
a record is sealed with its identity in the AAD, so a wrong offset produces a
tag failure and never silent corruption, and the catalogue was already a
disposable cache ([ADR-0010](adr/0010-local-store-separation.md)) rather than
an authority. What it gives up is the footer as a *second* statement of where
a record is, and with it the sharper diagnosis — which the lazy fallback hands
back on the one path that wants it, which is damage.

Two findings the design turned on. A read takes its key and its AAD from the
record's **own** header, so a location pointing at a different but perfectly
valid record in the same blob decrypts, authenticates and content-verifies —
the object-id comparison is the whole of what stops a neighbour's bytes being
served under the requested object's name, and it is held on the coalesced path
as well as the dedicated one. And prefetching only the file being restored
costs one read per *(file, blob)* pair, because consecutive files share the
blob they were written into — so runs outlive the call that fetched them and
`Restore/RestoreExecutor` reads ahead in bounded waves.

Measured: **11 GETs over 11 blobs holding 60 records, against a budget of 14**,
where the same restore cost 93. What is **not** covered is stated rather than
absorbed: a sparse restore of one small record out of large blobs cannot fold
the envelope, so it costs two reads a blob — since closed for format-3 data
blobs ([0166](#0166--a-format-3-data-record-is-read-without-its-blobs-envelope)), and for format-3 metadata blobs the catalogue recorded
([0167](#0167--a-format-3-metadata-record-is-read-without-its-blobs-envelope)); and the plan verb's reachability
probe (`Restore/RestoreBlobSet`, FR-RST-003) still opens each metadata blob
through its footer, which is a different question asked before anything moves.

### 0069 — one of four

NFR-PERF-013 promises that background activity observes configured CPU, disk,
network and **time-window** limits, and until this record none of the four
existed. The round that filled the last unmeasured performance rows went
looking for the CPU cap to measure and found nothing to measure, so the row
was corrected from *unmeasured* to **unbuilt**; it was the only **Unproved**
row on the [proof page](proof-obligations.md). This is the first of the four,
and it is the one a person actually asks for — *don't back up while I'm
working* — and the one a container can settle deterministically, CPU being
exactly the figure NFR-PERF-007 already discounts as container measurement.

**The keystone is that the suspension already existed and already did the
right thing.** [ADR-0047](adr/0047-backup-pool-and-priorities.md) Amendment 1's
preemption pauses a running job through `Agent/PauseGate`, waits for it to
park at a file boundary, and bounds the park with a max-pause cap whose own
doc comment describes self-cancelling "to the interruption-safe re-run path".
That is precisely what a window closing over a running capture needs, and it
was already built and already tested. The window needed somewhere to ask —
and one rule that is the least obvious part of the design.

**The hold is a standing state of the pool, not a per-job ask.**
`Agent/JobScheduler`'s writer pump resumes the best-ranked parked run *the
moment a worker frees*, which is exactly what a park does — so a one-shot
`Pause()` from the pass would be undone within milliseconds by the worker the
park itself released. `HoldBackgroundAsync`/`ReleaseBackground` stand instead,
and while the hold stands the pump neither resumes a parked background run nor
starts a queued one. The queued half costs one peek: the lane's key sorts
user-initiated first, so a background head means every entry behind it is
background too.

Two live defects surfaced while building it and were fixed here. A person's
pass **deadlocked against the hold it had just placed** — `RunPassAsync`
hard-coded `userInitiated: false` at every enqueue site, so `agent run --once`
inside a shut window was rightly let through the gate and then refused by the
pool it had itself held; the pass's initiation now travels to the work it
queues. And the journal's park reason was **about to become a lie**:
`PauseGate` hard-coded *"suspended for a higher-priority run"* into the row a
park writes, which is the sentence a person reads the next morning to answer
why their backup stopped at ten. The reason is carried per ask now, first ask
winning it.

What is **not** built, and stays named: the other three limits — of which the
disk and network ones have since been built, as
[0074](#0074--two-more-of-four), leaving CPU. And two limits
of the window itself — only a capture parks, because only writer-lane jobs
carry a pause gate, so a fan-out or a drill already in flight runs to
completion; and the window is enforced to the granularity of a pass tick. The
window is **reported** on `get_status` (contract 1.39), the CLI and the
console, and **edited in the configuration file only**, as
`max_concurrent_backups` is; the console control is owed rather than smuggled
in behind a status field. That control has since been built as
[0037](#0037--the-configuration-lifecycle-joins-the-contract)'s Amendment 1, so
the window is set through the service, the CLI and the console too.

### 0074 — two more of four

The disk and network limits, built together, because they are one mechanism
at two seams: a rate, a limiter every job it governs shares, and a stream that
charges what passes. A destination's `transfer_limit` paces what background
work moves to or from it, and `background_read_limit` paces what background
captures read from the source. A person is never paced; that is the window's
predicate, `userInitiated: false`, now carried into the capture, the fan-out,
the sweep and the drill.

The limiter is a token bucket with a one-second burst (`Application/ByteRateLimiter`),
on a clock the runtime takes through its options, so the host suites prove a
rate by the waits it asked for. The seams are the replica store for a local
path, **the session's own stream** for a peer's push — the wire, which counts
exactly what crosses the link — the ship sink's write targets for a
direct-ship run, and the restore source a drill reads through, on the handler
the drill builds for itself.

Two paths are unpaced on purpose, and the record says why: the ship sink's
reads, because a direct-ship set's archive store is also what a person's
restore reads through, and the push a retention apply makes, because a person
starts it. The first cut's tests for the local-path copy and the direct-ship
capture passed with their seam removed — the pass's drill read the replica
back through the same limiter and paid for the bytes — and now run their own
job alone. CPU remains unbuilt and named.

> **2026-11 ([0200](#0200--the-last-of-four)).** CPU is built, on these same
> seams: every one of them now takes a pace, which carries its byte rate and
> the installation's CPU limit, either or both.

### 0075 — one copy was never the only one

A restore read exactly one store, and every other copy of the same bytes sat
unused while it failed a file. Blobs are immutable and a replica holds them key
for key, so a record sits at the same offset of the same blob at every copy.
The reader now reads a record its own store will not serve at that one location
from the set's other copies, and through the same checks
(`Repository/RepositoryReader`). The copies are the repair's own list, nearest
and cheapest first (`Agent/SetCopies`), so the repair and the restore cannot
disagree about where a sound copy may be. A copy is opened only once every
earlier one has failed, and a peer is dialled only then.

It is the set's own archive that reads around. A destination named as the
source is read alone, because the drill restores through it to prove that copy.
A restore that let a named source read around its damage turns exactly the
named-restore and drill tests red.

Three things came out of reading the code rather than out of the plan. First,
a copy's failed location read is not damage until that copy's own footer
agrees: a footer that does not list the record means the location was wrong.
The rule already held at the own store (ADR-0068 §2), and now holds at every
copy. Second, a direct-ship set's own store is a read path over its
destinations rather than a copy, so it is never named, and each destination is
named when it is tried in its own right. Third, ADR-0034 §6 had accepted that
a trimmed snapshot could not be restored from staging. The same change retires
that cost, and the plan now counts a file missing only when no copy holds it,
so the plan and the run agree.

What a restore finds damaged at a destination goes on its ledger row, as the
sweep's findings do: the next sync repairs a local path's objects, and holds a
peer's with its owner's remedy. Damage in the staging archive is a notice,
and since [0095](#0095--the-staging-archive-heals) it is kept for the staging
sweep too, which replaces it from the set's destinations on the next pass.

> **2026-12 ([Amendment 1](adr/0075-a-restore-reads-around-damage.md#amendment-1-2026-12--a-plan-names-the-copies-that-serve-it)).**
> The plan said nothing was missing and not where each piece would come from,
> which FR-RST-003's "replicas" asked for. The probe already found each blob at
> the first copy holding it. `Restore/FirstHolderStore` now also remembers
> which copy holds each blob readable, and the plan counts the blobs each copy
> serves. A copy holding a blob only archived serves none of it. Contract 1.102
> carries the plan's blob count and the copies, each by its destination's
> declared name, and `restore --plan` prints them on one line. The console does
> not show them yet. Ten mutants were killed.

> **2026-12 ([Amendment 2](adr/0075-a-restore-reads-around-damage.md#amendment-2-2026-12--the-consoles-wizard-names-the-copies-too)).**
> The console shows them now. The restore wizard's plan step says, under the
> plan's figures, how many blobs come from the copy the restore reads and names
> each other copy with how many it serves, the reading `restore --plan` gives.
> A plan whose own copy serves everything, or a service older than 1.102, shows
> no such line, and the line holds nothing back. Five mutants were killed.

> **2026-12 ([Amendment 3](adr/0075-a-restore-reads-around-damage.md#amendment-3-2026-12--a-plan-says-how-much-of-its-read-each-copy-serves)).**
> A copy was counted in blobs, and the plan's read figure stayed one sum, so a
> plan whose copies served three small blobs of fifteen could still fetch most
> of its bytes from a drive or a peer. The read figure is now kept by the blob
> it is read from, the envelope and the records the run needs in it, and each
> copy is given the bytes of the blobs it serves; the store the plan reads has
> the rest. Contract 1.103 carries a copy's bytes, and `restore --plan` and the
> console's wizard print them beside its blobs. A service older than 1.103
> sizes no copy, and then no share is printed. Ten
> mutants were killed.

> **2026-12 ([Amendment 4](adr/0075-a-restore-reads-around-damage.md#amendment-4-2026-12--a-run-says-what-it-read-from-each-copy)).**
> The plan said what the set's other copies would serve, and the run that
> followed said nothing of where its bytes came from unless a copy was
> damaged. The reader now meters each other copy's store as it opens it, and
> notes each blob a copy served a record from. A copy asked and passed over
> served nothing and is not named. Contract 1.104 carries each copy, by the
> set's name for it, with its blobs and every byte its store gave the run,
> and `restore` and the console's wizard print them after the run. Twelve of
> thirteen mutants were killed; the one left is unreachable from a service.

> **2026-12 ([Amendment 5](adr/0075-a-restore-reads-around-damage.md#amendment-5-2026-12--a-run-says-how-many-bytes-it-read-in-all)).**
> The run said what the other copies gave it, and nothing of the store it
> restores from, which serves most of a restore and is what a cloud provider
> bills to read. The service now puts one meter on that store and on each
> other copy as it opens it, before the reader or any probe reads them.
> Contract 1.105 carries every byte they gave the run, manifests and footers
> among them. `restore` prints it before the copies' line, and the console
> shows it among the result's figures. In the service's tests a run whose
> plan read 183 930 bytes read 184 434. Ten of eleven mutants were killed;
> the one left, the earlier-version probe reading unmetered, costs 912 bytes,
> within the hundredth the test allows between a run and its plan.

> **2026-12 ([Amendment 6](adr/0075-a-restore-reads-around-damage.md#amendment-6-2026-12--a-kept-receipt-says-what-its-run-read)).**
> Both figures were in the result alone, said once to whoever asked. The
> service's receipt now keeps them at schema 13: `read_bytes`, and
> `copies_read` for each other copy the run read from, stamped where the
> service stamps the set, from the same count as the result. A direct-mode
> receipt, and one kept before schema 13, holds neither. The kept-receipts
> listing does not show them yet.
> Eight mutants were killed.

> **2026-12 ([Amendment 7](adr/0075-a-restore-reads-around-damage.md#amendment-7-2026-12--the-kept-receipts-listing-says-what-each-run-read)).**
> The listing now shows the total. `RestoreReceiptDescriptor` carries
> `read_bytes` at contract 1.106, as the receipt keeps it, and null where it
> kept none. `restore receipts` adds "read N byte(s)" after a run's counts,
> from a folder or a paired service, and the console's Maintenance card adds
> the figure in its own units. Each copy's share stays in the receipt.
> Nine mutants were killed, among them a nought printed for no figure.

> **2026-12 ([Amendment 8](adr/0075-a-restore-reads-around-damage.md#amendment-8-2026-12--a-direct-mode-restore-says-what-it-read)).**
> A restore the command line runs without a service now meters its store as
> the service meters its own, prints `read: N byte(s)` and keeps the figure
> in its receipt, with no `copies_read`, since it opens no other copy. In the
> command line's tests its plan read 202 330 bytes and its run 202 834.
> Five of six mutants were killed. The one left, the earlier-version probe
> reading unmetered, falls within the hundredth, as it does for the service.

> **2026-12 ([Amendment 9](adr/0075-a-restore-reads-around-damage.md#amendment-9-2026-12--the-kept-receipts-listing-names-the-copies-each-run-read-from)).**
> The listing now names each other copy a run read from, with the bytes it
> gave, from the receipt's `copies_read`, at contract 1.107: "read 9216
> byte(s), 8192 of them from vault". The store the run restored from is the
> rest, and is not named.
> Nine mutants were killed.

### 0076 — a scope a person can act on

A destination holding damage nothing could replace degraded every snapshot
held there, and its notice named blob keys. The first overstated the harm and
the second understated what a person needed to know. The catalogue could go
from a blob to its objects, but not from a segment back to the versions using
it, because that list lives in sealed manifests.

Catalogue schema 8 now keeps that list the other way round: which content
objects each version needs, and which records each snapshot is made of,
continuations included. The capture writes it, and so do the projection and
the forensic rebuild. A test over each of the three holds that every blob a
capture wrote traces to what needs it, so no route can leave the index out
without being noticed.

The trace runs whenever a status is read, and is never stored with the
finding. A capture that finds content already held reuses those objects,
damaged ones included, so a snapshot taken after the finding can need the
damage too. A stored scope would miss it.

The trace takes no write lock on the catalogue, so a status read never waits
behind a capture. Review found the first version taking one for its scratch
table, and a test that traces while another connection holds the lock came
before the fix.

What could not be traced counts against every snapshot, rather than none.
That includes a store key the catalogue locates nothing in.

The ledger records whether a pair's failure is its damage alone (schema 7).
Only then is the degradation scoped to the snapshots the damage reaches.
Three rules keep that honest:

- A damage finding recorded over another kind of failure does not narrow it.
- A sync that copies everything and still finds the damage standing does
  narrow it. That write appeared during implementation, because without it a
  failure unrelated to the damage would have kept the whole copy suspect for
  as long as the damage stood.
- A finding whose every object was replaced degrades nothing.

A peer's finding also says whether the staging archive or a local path holds
the objects sound. It proves them there and never dials another peer to find
out.

The ADR states three limits. A pruned snapshot's rows linger in the catalogue,
so a count can run high. The sample is ordinal, not ranked. A directory is
counted, not named.

The catalogue schema change needed the rebuild at open to land first
([ADR-0010 Amendment 4](adr/0010-local-store-separation.md#amendment-4-2026-09--a-catalogue-discarded-is-rebuilt-before-it-is-read)).

### 0077 — a clock can only be compared

The format has had a place for observed clock skew since phase 0, and nothing
filled it, because nothing here had another clock to compare with. One
exchange does. A peer signs its replication receipt with `issued_at` by its
own clock, between the hub's `ReplicationComplete` and the peer's
acknowledgement. The hub now reads its own clock either side of that
exchange. A verified receipt's stamp against the midpoint is a reading, good
to half the round trip.

On both hub paths, a run's manifest is signed before the run meets its peer.
So the reading waits on the pair's ledger row (schema 8), and the set's next
capture records it. A reading more than a day old, or dated in this clock's
future, is not recorded. A capture with no reading leaves key 14 absent. It
never records 0, which every surface would read as a clock in step.

The end-to-end tests run a real peer whose receipt clock is three hours
ahead, once on each hub path. The first capture records nothing. The second
records three hours behind, within five seconds, and `list_snapshots` reads
it back for that snapshot. Removing the recording on either path, or the
capture's, turns them red.

Two things surfaced on the way:

- **The capture's own catalogue row had its own capture time.** It wrote the
  capture's start as `captured_at`, while both rebuilds wrote the manifest's
  completion stamp, so a snapshot's time moved the first time its catalogue
  was rebuilt. Both now write the completion stamp, and a test holds the
  capture's row and a projected one to the same value.
- **Filed receipts age by the peer's clock.** Receipt retention compares
  `issued_at` with this clock, so a peer whose clock is wrong has its
  receipts aged early or late here. The floor of newest receipts holds
  whatever the clocks say. The ADR records this and changes nothing.

The standalone recovery tool's snapshot listing prints the reading too, read
from the manifest alone. It shipped a little after the rest, because the
token was the CLI's and the recovery tool may not reference the CLI. The
token now lives in Domain, which both reach, so the two listings say the same
thing by construction.

### 0078 — the order a writer published in is the one a clock cannot move

Architecture 04 §7 promised that a snapshot whose recorded time is
implausible beside its neighbours is flagged rather than silently expired.
The planner judged every snapshot by the time its writer's clock stamped, so
a capture taken while the clock read 2001 expired at the first pass after the
clock was put right. It also expired at every destination on the next sync,
because convergence runs the same planner. A capture taken while the clock
ran ahead took a min-generations place from the real newest.

A writer's publication sequence reads no clock, so the yardstick is the
longest run of a writer's snapshots whose times never fall as that sequence
rises.

- **Off the run by more than the margin:** implausible, behind or ahead.
- **Two runs as long:** the later times win, because the other choice is
  the one that could let a run expire.
- **Across writers, or without a sequence:** nothing is judged.

This machine's clock decides only which captures may anchor the run. A rule
that flagged anything dated a day ahead of the collector was measured first,
and it changed 25 of the retention suite's 108 tests. Those suites capture
at the live clock and collect at a fixed August date.

Two things surfaced on the way:

- **The survey never carried the writer.** Sequences are one writer's own,
  and an archive adopted under a new identity starts a second sequence near
  1. Read as one order, every one of the new writer's snapshots would have
  been out of step. The survey now reads the writer from the standalone
  record's cleartext, as it already read the sequence, and the order is
  judged writer by writer.
- **A stamp past the calendar threw.** `DateTimeOffset` cannot hold a time
  past the year 9999. The window rules handed one straight to it, and the
  largest stamp a manifest can carry read as 1969 and expired as ancient.
  Both are now the calendar's last instant, as a stamp from the future
  always was.

A misdated snapshot stays misdated once the clock is put right, so its
notice is not raised again after a person acknowledges it unchanged
(`RaiseUnlessAcknowledged`). Retention keeps a flagged snapshot
indefinitely. Since [ADR-0080](adr/0080-a-person-deletes-a-snapshot.md) a
person can delete one.

### 0079 — a hole and a written zero read the same

FR-ARCH-013 said sparse extents restore "without materialising zero
payload", and specification 09 §4 said holes restore as holes. The engine
wrote every hole into its spool as zeroes and copied the spool out, and the
recovery tool did the same. So a restored sparse file was fully allocated,
and a 100 GiB image holding 10 GiB of data needed 100 GiB of temporary space
besides. Every restore test compared bytes, which cannot tell a hole from
written zeroes, and that is how the gap went unseen. The oracle now
is allocation: `TestSupport/AllocatedSize`, which asks each platform how much
of a file it holds and shares no code with the product's own stat interop.

Skipping a range is correct everywhere, because every platform reads zeroes
from what an extending write skipped. Only allocation differs.

- **Linux** leaves the skipped range unallocated wherever the filesystem
  holds holes, with nothing asked.
- **APFS** leaves it unallocated if it is 16 MiB or longer. A shorter one it
  fills with zeroes and allocates once it writes the file back, however the
  file was written. The first macOS CI run found it: the tests' holes were
  4, 15 and 11 MiB, every one was filled, and the tests that passed had
  measured before write-back. So the oracle now writes a file back before
  it measures, the suites' holes are 32 MiB, and a macOS-only test pins the
  16 MiB.
- **NTFS** allocates and zero-fills it unless the file was marked sparse
  first. So `Domain/SparseFile` marks a file that will have a hole, and only
  such a file, because a dense file carrying the sparse attribute is not the
  file that was captured.

The engine leaves holes in its spool and in what it emits. It emits that way
only into a destination that can seek and holds nothing past its position,
because a skipped range keeps what it held. Anything else gets the zeroes
written out, as before.

The suite found a capture bug on the way. A file that is one hole from end
to end was described by no segment and no extent, which the codec refuses.
Capture had recorded extents only for a file that also had data.

Each piece was removed in turn and its test went red: the spool's skip, the
emission's skip, its guard against existing bytes, each of the three length
changes, the recovery tool's skip and the capture fix. What remains is recorded rather
than done. Windows capture still reads holes as data, so only a manifest
from POSIX restores sparse there. On APFS a hole shorter than 16 MiB is
still allocated, by the filesystem's own choice. The engine's spool still defaults to the
system temporary directory, which caps the largest dense file a restore can
produce where that directory is small or RAM-backed. No product path has
assembled there since [0173](#0173--a-files-spool-is-named-within-any-limit-its-own-name-meets)'s
Amendment 3.

> **2026-12 ([Amendment 1](adr/0079-sparse-restore.md#amendment-1-2026-12--a-sparse-files-holes-are-captured-on-windows)).** Windows
> capture no longer reads holes as data. The scanner asks NTFS for a file's
> allocated ranges, 64 to an answer, and the gaps are its holes, so a file
> captured there restores sparse. Only a sparse file that is no reparse
> point and whose content is on this device is asked: a deduplicated,
> overlay-compressed or placeholder file keeps its data elsewhere, and its
> unallocated ranges are not zeroes. The hole tests had been POSIX-only and
> wrote their files with `File.Create`, which NTFS fills; each now makes its
> file sparse first and runs on every platform, and on Windows they failed
> before the probe asked (`Filesystem.Tests/ScannedSparseFileTests`,
> `Repository.Tests/LocalTreeBackupTests`).

### 0080 — the request is a tombstone, and a missing row is not a missing copy

A person could not delete a snapshot. Retention keeps what its rules keep,
and since ADR-0078 it keeps a misdated snapshot whatever they say. The verb
had three facts of the collector to work around:

- a tombstone is revalidated against a fresh plan, so one pass's decision is
  undone by the next;
- a copy drops only the keys staging still lists;
- a copy with no rules never drops anything.

So the request is a tombstone of the snapshot's manifest, reason 5
*requested*, and every survey reads it. It is verified against the reclaim
public key the write credential carries, so a scheduled sync honours it
without the passphrase. While a request stands every destination converges,
one with no rules included, and records `converged_sequence` in the ledger
(schema 9). Staging holds the snapshot until every declared destination has
converged since the request.

Three things were found on the way, and each has its own commit.

- **A missing ledger row had been read as a destination never written to.**
  Rows are keyed by the destination's name. A rename carries the sets'
  references to the new name but not the row, so a renamed drive holding
  everything had no row, and a ledger that cannot be read is set aside and
  starts empty. Either way, a retention pass could have let staging go of a
  requested snapshot that a copy still held. Every declared destination now
  holds it until it has converged, and a missing row counts as never
  converged. The routed CLI test, which declared a vault it never created,
  now plugs its vault in, and a service test pins that a drive no copy has
  reached holds the deletion and is named.
- **The last-snapshot guard counted only complete snapshots.** A set whose
  every capture is partial had none for it to keep. Such a set now keeps its
  last snapshot of any kind.
- **The console's ceremony test spoke snake_case**, where every ceremony
  endpoint speaks camelCase. It now posts what the page posts.

The command runs two passes, with a gc-pass audit record between them. The
first pass condemns what only the deleted snapshots held, and that content's
grace waits for a publication. Without the second pass it would wait for a
retention run nobody may ever start. Both passes carry out requests alone:
the set's policy is set aside, so asking to delete one snapshot never
expires another.

A scheduled push to a peer holds no grant. While a request stands it now
sends everything but the requested snapshots and instructs no drop. Before,
a peer with no rules would have been sent a requested snapshot it lacked,
and kept it.

What remains is recorded rather than done. A request cannot be withdrawn,
and the agent has no verb. Requests are verified against generation zero's
reclaim public key, which holds while nothing rotates reclaim keys. A
destination that never returns holds the deletion until it is removed from
the set.

> **2026-12 ([ADR-0080 Amendment 2](adr/0080-a-person-deletes-a-snapshot.md#amendment-2-2026-12--the-agent-deletes-named-snapshots)).**
> The agent has a verb for it now, `fallbackplan-agent delete-snapshots`. A
> request still cannot be withdrawn. This note said the agent had none until
> 2026-12.

> **2026-12 ([Amendment 1](adr/0080-a-person-deletes-a-snapshot.md#amendment-1-2026-12--a-snapshot-retention-deletes-is-forgotten-too)).**
> A retention-expired snapshot kept its catalogue row after a pass deleted
> it. Two passes over three backups of one day left the listing naming all
> four, the two the archive no longer held among them, and a restore of one
> ran, quarantined what it could not write and filed a receipt. A pass now
> forgets every snapshot its sweep confirmed deleted, expired or requested;
> one whose delete was refused, or still in its grace, keeps its row
> (`Hosts.Tests/RetentionForgetsWhatItSweepsTests`,
> `Retention.Tests/SweepFailureTests`). A pass cut between its sweep and the
> forgetting still leaves the row until the catalogue is rebuilt.

> **2026-12 ([Amendment 2](adr/0080-a-person-deletes-a-snapshot.md#amendment-2-2026-12--the-agent-deletes-named-snapshots)).**
> The agent has a verb for it now: `fallbackplan-agent delete-snapshots
> --set <name> --snapshot <id>`, a dry run without `--apply` and, with it,
> a deletion under the grant derived from `--passphrase-env` as `retention
> --apply` derives its own (`Hosts.Tests/AgentDeleteSnapshotsVerbTests`).
> Each snapshot's line is worded once, for the CLI and the agent alike.

> **2026-12 ([Amendment 3](adr/0080-a-person-deletes-a-snapshot.md#amendment-3-2026-12--a-set-with-no-archive-yet-holds-nothing-to-delete)).**
> The verb's refusal of a set the passphrase does not open, as made under
> another passphrase, had no test, and it caught a set never backed up too.
> That set has no archive to open, so the refusal sent a person looking for
> a passphrase that does not exist. Such a set now goes to the service, which
> says it holds no snapshot to delete and names it as configured rather than
> by its id. The refusal is held by a test for a set provisioned under
> another passphrase. Five mutants were killed.

> **2026-12 ([Amendment 4](adr/0080-a-person-deletes-a-snapshot.md#amendment-4-2026-12--a-set-that-ships-straight-spares-no-destination-a-requested-snapshot)).**
> The converge this note describes was tested only for a staging set. Moved
> to a set that ships straight, the vault kept a requested snapshot while the
> ledger recorded its converge: the direct-ship spare asked the replication
> gate what each destination was owed, and the gate holds a requested
> snapshot until every destination has converged, so the spare held it back
> at the destination the gate was waiting on. The spare now asks only about
> snapshots no one has asked to delete
> (`Retention.Tests/SnapshotDeletionFanOutTests`). Two mutants were killed.

### 0081 — a bundle needed the redaction to be true first

The diagnostic bundle architecture 10 §4 promised is mostly the log, and the
log's redacted rendering was meant to be safe already. Reading it before
building on it showed it was fail-open: a value no type classified crossed as
written, and an exception's message was appended in every mode. On a real
filesystem that message is "Access to the path '…' is denied.", so the path a
`LogPath` hole had just hashed came back whole beside it, in the record's text
and in the filesystem's own `{Reason}`. Of about a hundred and fifty string
holes, the service's carried peer fingerprints, set, repository and writer
identities, and its state and archives directories at startup. A paired
console was reading all of it.

So the slice turned the rendering default-deny before it built anything on
it. A value crosses only when its declared type says how; `LogLabel` is a call
site vouching for words safe everywhere, and has no implicit conversion;
`LogId` wraps an identifier already held as text; `ObjectKey` became
redactable; every product hole was classified; and a paired caller's
`read_log` withholds an exception's message. `LoggingShapeTests` refuses a
hole named for an identifier or a path declared as a bare string. That lint
guards against an identifier being withheld rather than shortened; the
renderer is what stops a leak.

Tests that asserted a reclassified hole's raw value now expect the label:
the same words, a different declared type. `LogPrivacyTests` allows a label
as it allows a string, only when it is not path-shaped.

The bundle itself is `export_diagnostics` (contract 1.52): a zip of the log,
environment, configuration, status, open notices and recent jobs, built from
typed projections rendered by the same rule, so a configuration field added
later is absent until somebody classifies it. The bytes cross as base64,
because no contract member carries raw bytes, and the service writes no file.
Paths come only by a per-bundle opt-in, refused to a paired console.

What remains is recorded rather than done. The opt-in releases text no type
classifies, which can quote an identifier in full, and its consent says so.
The bundle carries the ring, not the rolled files: those were rendered in full
when written, and redacting them now would mean matching strings. The
standalone recovery tool, which architecture 08 §5 also asks for a bundle,
has one now ([0082](#0082--the-tool-that-runs-on-the-worst-day-says-what-happened)).

**A store's address travels by class** ([Amendment 2](adr/0081-diagnostic-bundle.md#amendment-2-2026-11--an-object-stores-address-travels-by-the-class-of-each-part)).
The configuration entry said nothing of an object store's address. It
now carries the region and addressing as written, the prefix as a path,
the bucket, account and container as SHA-256 digests shortened as
identifiers, so two bundles match a store without naming it, and which
credential is held and when a signature lapses, never the credential
(`Agent/DiagnosticBundle`, `Hosts.Tests/DiagnosticBundleTests`).

### 0082 — the tool that runs on the worst day says what happened

Architecture 08 §5 asks the standalone recovery tool for a diagnostic bundle
containing no secrets, and 0081 left it owed: the tool has no service, no ring
and no state, and its project references are an exact whitelist that the
redaction rule's project was not on. The rule moved instead of being copied. It
now lives in Domain beside the types it reads, the service's renderer applies
it to records, and an architecture canary fails if the tool ever renders
through a copy.

Every verb takes `--diagnostic-bundle <file>`. The tool writes the bundle after
the run however it ended, because the run that failed is the one worth
sending. It is a report, not a log. It covers what was asked; what the
descriptor said; whether the passphrase reproduced the keys; which blobs did not
open; the snapshots; what a restore did with every file it could not restore;
and the stage and reason the run stopped at, recorded where the tool refuses
rather than read back from a message. The record the tool keeps of a run holds
only what the bundle classifies, and from the descriptor it takes what
describes the archive and leaves what identifies the installation. That means
the salt and the sealing public key, the same in every archive an installation
writes, and the creator, which the full client fills with the machine's name.
The inspection test caught that last one by planting the machine's name exactly
there.

A recovery note became fields, not a sentence: the terminal still prints the
sentence, and the bundle renders the path, the record and the reader's words
each by its type. The inspection test damages every data blob of a real
archive whose backup holds a telling folder, so the restore fails by name, and
reads every entry back as text and as decoded JSON. Paths come only with
`--include-paths`, which the tool states before it starts, and identifiers
still shorten.

What remains is recorded rather than done. A default bundle withholds the
format codec's own explanations along with the platform's, because both are
text no type classifies. The stage and the reason say which kind of failure it
was, and the opt-in says the rest.

### 0083 — a plan that knew the disk

FR-RST-003 has always asked a restore plan to report free space and the
privileges a restore needs, and to report a space shortfall before any byte is
written. FR-RST-004 asks the receipt for every degraded attribute.
Architecture 08's Built line claimed its §2 whole. None of it existed. The plan
summed logical lengths and never looked at a disk, so a restore that could not
fit started anyway and failed file by file as the disk filled. The executor
wrote back a modification time and, on a POSIX target, a mode, and dropped the
rest without a word.

A plan told where the run would write now measures what the run writes there,
volume by volume. That is each file's segments in whole clusters, its holes
skipped, and a cluster for each directory it creates. It adds room for the
largest file where the engine holds it until its hash verifies, which is the
volume's own figure when the two share it. In place, only what the
existing-file policy frees is credited. The plan already decodes every
manifest, so its figure is exact. The run measures from logical lengths and
reads manifests only when those say it is short, so a restore that fits pays
nothing for the check. One that will not fit is refused before it writes
anything, its folder included, naming the space needed, the space free and
the folder.

A person may go on regardless: through the service with ignore_free_space,
through the CLI with --ignore-free-space, and in the console's wizard by
ticking "restore anyway". The estimate errs high, and a volume that compresses
what it stores holds more than it is asked to.

One rule says what a target gets back, and the plan and the receipt both read
it. The plan declares each captured attribute the tree carries and the target
will not get back, with how many files carry it, and names root or CAP_CHOWN
for ownership. Receipt schema 6 names it per landed item, and the answer
summarises it, a line an attribute. Outcomes do not move for metadata alone.

Every plan over real files now lists access times, and most list creation
times and ownership. That is the truth, and it is the next slice's work.
Still owed: writing those back, which the times have since been
([0084](#0084--the-receipt-says-what-landed)); architecture 06 §3's refusal
for a security descriptor, which has since landed
([0178](#0178--opened-wider)); hard links, which restored as separate files
without saying so until [0102](#0102--one-file-every-name); the physical
transfer size, until [Amendment 2](adr/0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md#amendment-2-2026-10--a-plan-says-what-its-run-reads); plan export and resume;
archival-tier reporting, until [0103](#0103--held-but-cold); and the recovery
tool's own restore.

**What a run reads** ([Amendment 2](adr/0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md#amendment-2-2026-10--a-plan-says-what-its-run-reads)). Architecture 08 §2 asks a plan for
a physical transfer size beside the logical one, and said they differ when a
store lacks range reads. No admitted store lacks them, yet the two still
differ: a store holds content compressed, once however many files repeat it,
nothing of a hole, and every record sealed. The plan probe already resolved
every record a run needs, so it now adds up what the run will ask for: each
record a copy holds once, as the reader sizes it, and each blob's envelope
once. It crosses as `read_bytes` (contract 1.64), and the console's wizard
shows it beside what the run writes. A whole tree read as a run reads it, from
the catalogue's locations through the reader's coalescing, took 0.2% less
than the figure (`Repository.Tests/RestoreReadTests`); a restore of part of a
tree can read a little more, where the reader bridges a gap between two
records it wants.

### 0084 — the receipt says what landed

0083 named, per item, what a restore did not write back, and left writing it
back as the next slice. This is the first half of that slice: the times. A
restored file reads back its captured access time on every platform, and its
creation time on Windows and macOS. Linux has no call that sets a creation
time, so there it is still listed, and the plan still declares it.

.NET has a creation-time setter on every platform, and on two of them it does
something else. On Linux, and on a macOS volume that keeps no creation times,
it writes the modification time instead. A restore that used it would replace
the time it had just put back and say nothing. `FileTimes` calls
`setattrlist` itself on macOS and answers a refusal as not set, and on Linux
it attempts nothing.

Writing the times back turned up three defects in the path that already
existed. Metadata was applied inside the catch that lands a file, so a
refused write failed an item whose content had landed and verified, and a
drill counts that as a failed drill. A captured time past the year 9999
threw outside every per-item catch and ended the run with no receipt, from a
manifest a restore treats as untrusted. And the receipt's list came from the
rule, so a write that failed would still have read as applied. Each
attribute is now written on its own, after the content and outside the
landing's catch. An impossible time is nothing to apply. The executor
returns what landed, and the list is what was captured minus that.

The plan still predicts by the rule, because it cannot know what a write will
do. The target profile gains `SupportsCreationTimes`, and the executor tries
a creation time only where the profile allows one, so the two agree. Access
times are no longer declared anywhere. The service and CLI tests had anchored
on access times as the attribute every file carries and no target applied.
They now anchor on the owner on a POSIX host and the attribute bits on
Windows, and assert that access times are gone.

The creation-time call is exercised only where it exists, so its proof is
the macOS and Windows legs of the CI matrix.

What remains is recorded rather than done. Ownership was the other half of
the slice, and has since landed
([0085](#0085--whose-file-it-is)). A directory's own
metadata was neither written back nor named in its receipt item, which is a
silent drop architecture 06 §3 rules out; writing it had to wait until the
directory's children had landed, and has since landed too
([0086](#0086--a-folders-own)). Windows attribute bits, security
descriptors and alternate streams are still listed; extended attributes have
since landed ([0087](#0087--extended-attributes)), on Windows as a file's
streams ([0177](#0177--extended-attributes-as-streams)), and so has a symlink's own
metadata ([0101](#0101--a-links-own)), the attribute bits ([0175](#0175--windows-attribute-bits)) and the
security descriptors ([0176](#0176--windows-security-descriptors)). The recovery tool and the CLI's
`restore-file` write no metadata at all; the CLI's `restore-file` has since
([0149](#0149--the-single-file-restore-writes-back-a-files-metadata)), and
so has the recovery tool ([0150](#0150--the-recovery-tool-writes-back-metadata)).

The times later went into fewer calls
([ADR-0084 Amendment 1](adr/0084-a-restore-writes-back-the-times-it-can-set.md#amendment-1-2026-12-both-times-in-one-call-on-linux-and-macos)).
.NET's setters write one time each, and on Linux and macOS each reads the
entry first, so a restored file's two times cost four calls. One
`utimensat`, the call a link's own times already took, now sets both there,
and never through a final link. Under `strace`, with owner and group in one call too, a restored file's calls fell from 39.59 to 35.53. What lands, and what the
receipt says, is unchanged. Windows still sets them through .NET.

### 0085 — whose file it is

0084 wrote back a file's times and left its owner and group as the other half
of the slice. They are captured by name, and until now every restore listed
both as not applied, even for the account that owned the files. A file now
gets its owner and group back on a POSIX target where the names resolve there
and the account running the restore may give them. Root, or a Linux process
holding CAP_CHOWN, may give a file to anyone. Any other account keeps a file
as its own and gives it a group it is in. Owner and group are written apart,
so a refusal of one leaves the other.

Ownership goes first, before the permissions, because changing it clears the
set-id bits. Writing that order down turned up a hazard older than the slice.
A restore wrote a captured mode whole, so one running as root landed every
set-user-id file it restored as a root-owned set-user-id file, whoever had
owned it. A set-id bit is now kept only where the owner or group it runs as
was given back. Otherwise it is dropped, and the permissions are reported as
not applied. GNU tar keeps the same rule.

The plan predicts each file the way the run will, from the names and mode its
probe already decodes. It declares ownership for one of two reasons, because
their remedies differ. A name the account may not give needs root or
CAP_CHOWN. A name that resolves to nothing needs an account, which no
privilege creates. The plan also counts the set-id bits the run will drop,
and the receipt summary's privilege hint now goes only to an account
without the privilege.

The service and CLI tests had anchored on the owner as the attribute no
target applied, and the account running them now gets its files back. On
POSIX they anchored on a symlink, whose own metadata was never written back,
until it was ([0101](#0101--a-links-own)).

The proof is split by privilege. A suite running as root, as it does in a
container, proves the privileged half. CI's runners, which are unprivileged,
prove the other. Neither runs both.

What remains is recorded rather than done. A directory's ownership was owed
with the rest of a directory's metadata, which has since landed
([0086](#0086--a-folders-own)), and a symlink's is owed with the rest of a
symlink's. A Windows file's owner lives in the security descriptor, which is
captured, and has since been given back with it where the account may ([0176](#0176--windows-security-descriptors)). A restore running as root into the default
quarantine folder still recreates a root-owned set-user-id program
faithfully, in a folder other accounts may reach. Whether a quarantine restore
should keep set-id bits at all was left for a later decision. It is now
decided: it keeps them, as any restore does, because quarantine decides where
content lands and not what comes back. Architecture 08 §3.1, the threat model
and SECURITY.md say what that means for the folder, and that a historical
system tree restored as root belongs in one only the restoring account can
reach ([ADR-0085 Amendment 1](adr/0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md#amendment-1-2026-10--a-quarantine-restore-keeps-set-id-bits)).

> **2026-10 ([0101](#0101--a-links-own)).** A symlink's owner and group are
> given back too, through `lchown`, with the rest of its own metadata. This
> note said they were owed until 2026-12.

Writing owner and group apart cost every file two calls, the price of a
refused owner not taking a group with it. Where the account's rule lets it
give both, they now go in one `lchown`, and wherever it may not, or that call
is refused, they go apart as before
([ADR-0085 Amendment 2](adr/0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md#amendment-2-2026-12-owner-and-group-in-one-call-where-the-account-may-give-both)).
A restore as root, or of the account's own files, now asks once. The writer's
tests hold the case the rule gets wrong as well as the one it gets right, and,
as before, CI's unprivileged runners prove that half.

### 0086 — a folder's own

A tree manifest's first record has always carried what was captured with its
folder. No restore read it. Each folder came back with the time the restore
made it, the restoring process's default permissions and the restoring account
as its owner, and its receipt item said nothing of it. 0084 recorded that as
owed.

The run now reads each folder's tree as it reads a file's manifest, and the
read-ahead fetches it with the files' manifests from the same metadata blobs,
so the read budget is unchanged. A folder the run makes is held to the file's
rule: owner and group where the account may give them, then permissions that
keep a set-id bit only with its owner or group, then the times. It gets them
only once the run has written everything else, deepest folder first, because
every item landing in a folder moves its modification time, and a folder
captured read-only would refuse what was still to come.

Three cases keep a folder from being given anything, and its item lists
everything captured with the reason. A folder already at the destination keeps
its own, because no existing-file policy reaches a folder and a live folder's
permissions are its owner's current choice. Anything that has taken the place
of a folder the run made is given nothing, because the permissions and times
are written by path and would land on whatever a link points at; the check is
made just before the write. A folder whose tree will not read is still made,
since it holds what restored under it, and its item says why. Metadata alone
still changes no outcome.

The plan reads each folder's tree for the same reason, names a folder whose
tree the store does not hold, and counts folders apart from files. On Windows
each folder's attribute bits are now listed with the files', so the service and
CLI tests count three items where they counted two.

The swap check is proven by a store that moves the folder aside and plants a
link in its place while the run reads its first file. Without the check, the
folder's permissions land on the link's target.

What remains is recorded rather than done. The snapshot's root is restored as
its contents, into the folder the restore writes into, and that folder keeps
its own metadata; the plan does not declare the root's. The run writes by
path, so an account that can change the tree while it runs can still redirect
a write in the moment between a check and the write it guards. The threat
model now says so. Windows attribute bits, security descriptors and alternate
streams are still listed, for folders as for files; extended attributes have
since landed ([0087](#0087--extended-attributes)), and so has a symlink's own
metadata ([0101](#0101--a-links-own)), the attribute bits ([0175](#0175--windows-attribute-bits)) and the
security descriptors ([0176](#0176--windows-security-descriptors)).

### 0087 — extended attributes

Capture has always recorded every extended attribute a file or folder carries
on Linux and macOS: a Linux file's ACL and a folder's default ACL, SELinux
labels and file capabilities, and macOS's quarantine flag, Finder information
and resource forks. No restore wrote one back. Each was listed as not applied.

Each is now written back alone, by its captured name and never through a link,
after the owner and group and before the permissions. After the owner, because
giving a file away strips its capabilities. Before the permissions, because a
mode that takes away the owner's write bit would refuse the owner's own
attributes, and because an ACL sets the mode's group bits that the permissions
then set as captured. One the account may not write or the volume refuses is
listed, and the item's detail names it and why. The rest still land.

Three rules keep some back, and the plan declares each with counts. An ACL
names accounts by number, and a number names the account it meant only on the
machine that captured it, so an ACL that names one comes back only where this
installation captured the snapshot. The service and the CLI compare the device
a snapshot names with their own; that device is attribution by claim, which
the threat model notes under T-18. macOS keeps no POSIX ACLs, so none is
written there as an attribute that would grant nothing. And on Linux a restore
that is not root leaves the security and trusted namespaces, as its plan says,
even where a security policy would let a label through.

Writing that rule down turned up a widening older than the slice. While a file
has an ACL its mode's group bits are the mask, which bounds every account the
ACL names. Every earlier restore wrote that mode back without the ACL, so a
file shared with one account for writing came back writable by its whole
group. Wherever an ACL does not come back now, the group gets only what the ACL
gave it, and the permissions are listed.

The proof is split by privilege, as ownership's is. A container running as
root proves the capability surviving the ownership write, the trusted
namespace written, and the rule that withholds what root could write. CI's
unprivileged runners prove the refusal and the read-only mode. macOS's leg
proves the macOS rules. Each ordering and rule was broken in turn to see its
test fail.

What remains is recorded rather than done. An ACL's entries are captured as
numbers; capturing their names would let one come back on any machine where
the names resolve, and is owed. macOS's own access lists are not captured,
Windows security descriptors were not applied until [0176](#0176--windows-security-descriptors), and Windows kept no extended
attributes a restore writes until a file's were kept there as its streams
([0177](#0177--extended-attributes-as-streams)). A symlink's own metadata has since landed
([0101](#0101--a-links-own)), and the recovery tool and the CLI's
`restore-file` still write no metadata; the CLI's `restore-file` has since
([0149](#0149--the-single-file-restore-writes-back-a-files-metadata)), and
so has the recovery tool ([0150](#0150--the-recovery-tool-writes-back-metadata)).

### 0088 — what is backed up

A first backup of 9,190 files, 4.48 GB, to a local folder showed 100% for the
last four and a half minutes of a nine-and-a-half-minute run. The meter
divided files handled by the plan, and a file is handled once the walk has
packed it. Two kinds of work were still to come. Up to the upload queue's
worth of sealed blobs was waiting to reach the destination, about 384 MiB at
the defaults. Then the publication wrote one source-identity hint per new
file, one after another, each a round trip to the metadata store and the
destination: 9,190 of them in three minutes and forty seconds.

What a backup reports now is what it has backed up. Its archive session keeps
a tally of the plan's bytes in the order they were archived, and releases them
only once the blob holding them, and every blob opened before that one, has
been acknowledged. In a direct-ship run, acknowledged means held at every
destination the run writes to. An unchanged or renamed file counts the moment
the run reuses it. Each planned file contributes exactly its planned length,
so a re-read or an alternate stream never counts twice, and a sparse file's
holes, or a file that failed or shrank, still count where the file ended.

The console shows one figure for the bar and the percentage, held at 99 until
the job settles. While the run is publishing, the words beside it say
"Finishing" and count the hints. The hints were written sixteen at a time, all
before the snapshot record; since [0090](#0090--one-pack-a-backup) they are one
pack, still written before it. The figure rides every report, and is reported
again each time an acknowledged blob moves it, so the meter moves while one
large file is still being read. The CLI's `jobs <id>` prints how much of its
plan a run backed up, which for a failed or cancelled run is how far it got.

The proof holds uploads still. A store holds each data blob's put until the
test releases it, so "read but not stored" is a state the test stands in
rather than a race it hopes to catch. The same tests show that releasing one
blob counts what it carried and nothing past it, and that an unchanged file
counts before any upload.

What remained was the owner's "every destination", and the owner then
separated two questions the one figure had blurred. Amendment 1 answers each
on its own.

**How far the job has got** is its bar: three equal stages over the plan's
files, scanned, processed and backed up. The tally now counts files beside
bytes, each once everything archived up to its end has been acknowledged.
An unchanged file counts at once, and a file that failed never counts.

**How much of the backup each destination holds** is its circle: how many of
the newest backup's files have all their content there. At rest it is worked
out from the ledger's watermark and the catalogue, with nothing listed.
Getting that right turned on one fact. A snapshot record's counter is its
run's write intent, and the run's content is published later, in its index
delta, so the watermark is first moved to the delta of the next snapshot
after it. Measured against the raw watermark, every destination would seem to
lack the run it had just received. While a sync runs, its own count takes
over, from the destination's listing or a peer's declared inventory, and then
from each key as it lands. While a backup runs, the console folds the run in:
what it stored, where it writes, and elsewhere what it found unchanged, at
the share held before. So a run that changes nothing leaves the circle at
100%, and a first backup's circle stops at 99%. A destination's line says the
circle in words, then what is moving files there, and no longer repeats the
job. The set's summary carries its least complete destination's circle.

Writing the status side turned up an older fault. The status took a set's
latest snapshot as the last row of a newest-first listing, so its
partial-capture warning described the first backup ever taken. It now takes
the first row.

The proof again holds things still. A held run names the destination it
writes to. A missed backup leaves exactly its unchanged files counted. A sync
is watched counting up from nothing.

What remains is recorded rather than done. The set's circle is the least
complete destination's, which overstates the share every destination holds
only when two destinations lack different files. A destination whose last
sync failed part-way is counted at what its watermark supports until a sync
counts it again. The last percent of a job's bar still covers the finishing
work whatever its length, with the count beside it.

> **2026-12 ([Amendment 2](adr/0088-a-backups-percentage-is-what-it-has-backed-up.md#amendment-2-2026-12--how-far-behind-a-destination-is-is-the-files-not-backed-up-there)).** How far behind a destination is, is
> now the number of the newest backup's files it does not hold whole. The
> maintainer answered [Q34](open-questions.md#q34--how-does-this-machine-count-what-a-peer-holding-a-sets-only-copy-is-owed) with it: "It's number of incomplete files
> not backed up." FR-DEST-004 had named bytes, and for a peer holding a
> set's only copy those count no blob, since this machine lists none. The
> files count needed nothing new: it is worked out from what the ledger
> says was delivered, and a peer holding a set's only copy holds the newest
> backup whole by it, which `Hosts.Tests/PeerReplicationTests` now holds.
> The command line's `status` printed no figure; it now prints one line
> under each destination's row, such as "3 of 1,204 files not backed up",
> "all 1,204 files backed up" only where the destination holds the backup
> whole, "not counted yet" or "nothing backed up yet"
> (`Cli.Tests/StatusFilesNotBackedUpLineTests`). The console's line says
> "not backed up" where it said "missing", and its line at rest says the
> count too (`Web.DomTests/BackupProgressDomTests`). The bytes held of owed
> stay a detail. No wire change.

### 0089 — the names behind the passphrase

The owner found that anyone signed in could read the name of every file a
backup holds without knowing the passphrase: by browsing a snapshot, by
opening a run's "what changed" or "failures", or by planning a restore. The
restore wizard did ask for the passphrase, but it checked it against archive
files on the console's own disk, and a console anywhere else offered to go on
without the check. The service answered every signed-in caller.

The service cannot be kept from the names. It reads the structure plane on
the write bundle so that it can back up and apply retention with no one
present, and its catalogue keeps paths in the clear. So the gate is a rule the
service keeps: it names a file a backup holds only to a caller holding a
restore source opened under a verified restore grant. That grant is the proof
a restore already used, the set's sealing scalar derived where the passphrase
was typed and checked by the service against the set's sealing key. Listing a
snapshot, planning or running a restore, and a run's changes and failures are
refused without such a source. Opening one without a grant is refused before a
replica is opened or a peer dialled.

A source serves only the session that opened it. The service's connection
gate stamps every command with a digest of the session's token, which never
crosses the wire, and the source records it. Another session naming the
source is refused, even the same account signed in elsewhere, and closing
another session's source closes nothing. One set's source proves nothing about
another set, which matters for a set adopted from a destination under a
different passphrase.

The set editor's comparison was the one place a refusal would have broken
something, because it asks at every tick of a rule. It now answers without a
source, counting everything and naming what is on disk now, and leaves out
only the names of deleted files and of files the rules stop capturing, saying
that it did. The set's own "What changed?" asks for the passphrase and names
everything.

The console asks at every look, as the owner chose. A browse, a run's report,
a comparison and a restore each open a source and close it when the look
ends. The gate derives a grant per set under the facts the service publishes
and proves each against that set's sealing key, so it works wherever the
console runs, and nothing goes past a passphrase it could not check. A run of
wrong passphrases from one account is slowed, three free and then one, two,
four seconds and so on up to thirty, and never locked out. The count is the
account's, so signing in again does not start it over, and the account's tries
take turns, so a burst of them cannot all spend one free count. The CLI
derives the same way under `--passphrase-env` for `ls --connect`,
`jobs <id> --changes` and `--failures`, `changes` and `restore`.

The recovery drill restores samples with no person present, so it runs in the
service's own caller scope, which no listener builds, as backup and retention
do.

What remains is recorded rather than done, as
[T-23](threat-model.md#t-23-a-signed-in-account-reads-a-backups-file-names).
The gate is policy, so whoever controls the service account reads the
catalogue directly. Any signed-in account can read a set's salt, cost and
sealing key, and so can test guesses offline at Argon2id's cost per guess; the
throttle slows only guesses made at the console. A grant taken from the page
while a look is open is a bearer proof until the service's recipient key
changes.

Amendment 1 closed the residual this record first left standing: the names
the service raised on its own. A drill that could not bring a file back wrote
its path into the notice, the pair's row and the status matrix, and a damage
notice and verify-destination's line named a sample of the files the damage
reached, all to anyone signed in. Those words now count. A drill's failure
says "a sampled file" and keeps the engine's diagnosis with the path taken
out, as the snapshot names it and as the platform writes it. A damage notice
says how many snapshots and files the damage reaches. The names are kept
beside the notice in the notice ledger, with the set they belong to, and
`notice_names` (contract 1.59) answers them only through a source of that set
the caller's session opened under a verified grant, refusing in the same
words as the other looks. A listed notice says how many names it withheld and
for which set, so the console's notice list offers **Show files…** there and
unlocks the set first, and the CLI's `notice-names` derives under
`--passphrase-env`. A notice an older service raised keeps its words until it
is resolved or acknowledged, because nothing can tell which of its words are a
name.

### 0090 — one pack a backup

Built. The first measurement of NFR-PERF-008's upload half found one term
that grew with the number of files: the source-identity hints, one store
object per new file version. On the 4.48 GB, 9 190-file first backup that
showed the cost, that was about 2 000 requests per GB against a budget of 20.
A publication now writes them as one pack. The bytes still follow what
changed, and a request per file became a request per backup.

`Repository.Tests/UploadBudgetTests` counts every request a first backup and
an incremental make, by the kind of object each was for. A test cannot write
a GiB, so it measures the terms apart and adds them up at the object-store
blob profile:

| Backup | Requests per GiB | Blob covers | Everything else |
|---|---|---|---|
| First backup, ~490 KB a file | 23 | 9 | 14 |
| First backup, 16 KiB a file | 25 | 10 | 15 |
| Incremental, ~490 KB a file | 25 | 9 | 16 |
| Incremental, 16 KiB a file | 27 | 10 | 17 |

So NFR-PERF-008 was met for data blobs (8 per GiB against 10) and for
everything beside the blob covers, but not in total. Every blob was
preceded by the journal's intent extension that covers it, each its own
request. Covering several blobs with one was a change to the machinery
garbage collection depends on, and was owed separately; it is
[0092](#0092--a-batch-at-a-time), and the total is now 15–18 per GiB.

Repositories keep the per-file hints every earlier backup wrote, and they
are still read. The reader that runs after a catalogue rebuild takes its
device's packs once, then asks the per-file form only for a source key no
pack names, and only if the repository holds any per-file hints at all.
Neither shape is collected, as hints never were.

*2026-12:* packs are collected
([Amendment 1](adr/0090-a-backups-hints-are-one-pack.md#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held)). A
retention pass that deletes, beside no backup, lists the packs before it
reads the journal and deletes each whose snapshot is gone and none of whose
versions the mark holds. A pack under a listed snapshot is never read, and
the service's catalogue keeps one held version of each kept pack, so a pack
is read again only once that version goes. Per-file hints are still not
collected.

*2026-12, later:* per-file hints are collected too
([Amendment 2](adr/0090-a-backups-hints-are-one-pack.md#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it)).
A hint's key names its source key, its capture time and its snapshot, which
is all a reader's question takes. So a pass deletes each hint whose snapshot
is gone and that no snapshot still listed is answered by, and reads none.
Listing them costs a request for each thousand hints, each deleting pass,
and one request where there are none.

### 0091 — a bucket as a destination

Built. The `s3` kind was the first the configuration accepted and the runtime
refused (FR-DEST-005), and it is now served end to end: synced, read back,
restored from, drilled and probed, through the same routines a local path
uses wherever a store allows it.

**No package was added.** The provider speaks the S3 API over the platform's
HTTP client and signs requests itself, checked against an independent
implementation's vectors. That makes `Storage.S3` the one assembly in the
product with an HTTP client. `ArchitectureTests/TelemetrySilenceTests` names it
in an allowlist of one, and the rest of the file is what keeps the allowance
narrow: it opens no socket, depends on the store contract alone, and only the
service composes it (`ArchitectureTests/DependencyRuleTests`). The captured
default run (`Hosts.Tests/DefaultBuildSilenceTests`) backs up to a local path
and still makes no HTTP request.

**The access key is the slice's one secret, and it travels like the
others.** It is typed into the console or named by an environment variable
for the CLI, sealed there to the service's recipient key for one destination
and key id, and opened into the service's state directory, owner-only. It is
in no configuration file, export, listing, bundle or log;
`Hosts.Tests/S3DestinationTests` looks for it in each.

**Three failures are three rows.** No key stored, a store that refuses the
signature, and a store that does not answer were one "failed" before a store
could be reached at all. A missing key and a refusal are failed, because
waiting changes neither. An unreachable store is unavailable, which closes
itself when the store answers again.

What is not built, by decision: a direct-ship run does not write through a
store (the sync after the run fills it). Since ADR-0196 it does, where the
stores are all its set has, and since its Amendment 6 a run beside a local
path sends its blobs on to the store as it goes. A real store can be put through the
contract suite by naming it in `FALLBACKPLAN_S3_TEST_*`
(`TestSupport/ConfiguredS3Store`); without that, the suite runs against the
in-process store, which checks every signature itself.

**Amendment 1: swept, and adopted from.** The record first left two more
things unbuilt: the deep sweep did not read a store, and an archive could not
be adopted from one. Both are built now.

- **The sweep.** A store is swept on a peer's rule: only on a cadence its
  operator states, because every read is a request its provider may charge
  for. A segment reads the peer's 256 MiB share. A store that does not answer
  is recorded unavailable, as a sync records it. One that refuses is a stall
  with no blob named, waited out under the back-off rather than asked every
  minute. What the sweep finds is repaired as at a local path, except that the
  damaged object is deleted and put again, since a put to a store never
  overwrites.
- **Adoption.** Discovery, preview and adoption read a bucket through the same
  steps as a directory. The adopted set is a staging set, not direct-ship,
  because a run never writes through a store. Its staging archive is seeded
  with what a trimmed one keeps: the metadata, and the data the newest backup's
  files are read from. So the next backup sends only what changed, and an older
  snapshot's data is read from the bucket when it is restored
  (`Hosts.Tests/S3AdoptionTests`). Since ADR-0196 Amendment 2 the adopted set
  is direct-ship instead: only the metadata is copied here, and each backup
  writes through the bucket.

**A directory bucket is refused by name**
([Amendment 2](adr/0091-an-s3-compatible-destination.md#amendment-2-2026-12--a-directory-bucket-is-refused-by-name)).
A directory bucket lists out of key order and refuses `StartAfter`, so no
listing of it keeps the promises a pass reads by. Its name always ends with
`--x-s3`, a suffix the API forbids a general purpose bucket. So the
configuration and the provider both judge such a name a defect of the address
(`Application/DestinationConfiguration`, `Storage.S3/S3Location`), and the
parity grid holds them to one answer. The defect is listed with the
destination, and a probe of it is failed with nothing sent to the store
(`Hosts.Tests/S3DestinationTests`).

Each listing is held to the contract as it is read ([ADR-0012 Amendment 13](adr/0012-storage-provider-contract.md#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read)): what an endpoint sends at or before the key given as `start-after` is passed over, and one that lists out of key order is refused, naming the bucket and both keys (`Storage.S3/S3ObjectStore`, `Storage.ContractTests/S3ObjectStoreTests`).

### 0092 — a batch at a time

Built. ADR-0090's measurement left one term over NFR-PERF-008's 20 requests
per GiB: the blob covers. A blob must be named by a durable intent before it
is put (08 §3.1), and each blob had been named by a journal extension of its
own, so every blob cost two requests.

A blob's identity is the writer's number, so it can be named before the blob
exists. A publication now reserves numbers in batches and names each batch
once: its write intent names the first eight, and when they run out one
extension names the next batch, twice the last up to 64. The extension is
durable before the first blob numbered from it is put, and uploads running
together wait for it. A compaction pass seals everything before it puts
anything, so it names its whole output in one extension.

The cost was accounting. A number named and never used is in no blob, and
ADR-0022 §Decision 7's four cases could not account for it, so every next run
would have voided it. A fifth case closes that: a Completed retirement
accounts for every number its intent and the intent's extensions named, used
or not. A completed backup therefore owes nothing. One that dies owes what it
reserved and did not upload, at most the rest of one batch beyond the blobs it
had in flight, and the next run voids those as it voids any leftover.

The fifth case was later subsumed. Case 4 now accounts for a number any
intent or extension names, whether or not the blob exists, and the product's
rebuilds pass that accounting
([ADR-0022](adr/0022-standalone-metadata-records-and-index-identifiers.md)
§Decision 7, amended again). The writer's side is unchanged.

| Backup | Requests per GiB | Blob covers | Everything else |
|---|---|---|---|
| First backup, ~490 KB a file | 15 | 1 | 14 |
| First backup, 16 KiB a file | 16 | 1 | 15 |
| Incremental, ~490 KB a file | 17 | 1 | 16 |
| Incremental, 16 KiB a file | 18 | 1 | 17 |

`Repository.Tests/UploadBudgetTests` now holds each whole total to 20, so
NFR-PERF-008 is met. `Repository.Tests/IntentReservationTests` holds the
order blob by blob, the doubling, what a completed backup owes and what a
killed one owes. No format changed: an intent always named blobs that did not
exist yet.

### 0093 — a container as a destination

Built. `azure-blob` was the second kind the configuration accepted and the
runtime refused (FR-DEST-005), and it is now served by every routine that
serves a bucket. With it, both halves of FR-REP-002 are built.

**Still no package.** The provider speaks the Blob API over the platform's
HTTP client and signs requests with the API's Shared Key scheme itself. The
signer is pinned to six vectors the API's reference client library computed,
given exactly the headers the provider sends. `Storage.AzureBlob` is the
second entry on the HTTP-client allowlist in
`ArchitectureTests/TelemetrySilenceTests`, held to the first entry's closure
and single composer. A default run still makes no HTTP request.

**Two credentials, because they are not the same thing.** The account key
opens every container in the account and never lapses. A shared access
signature is issued for one container, with the permissions and the lifetime
the person who issued it chose. Either is sealed to the service where it was
typed and held where an access key is. A signature's expiry is read from the
token itself: one already past is refused when it is stored, the listing says
when one lapses, and once it has, the next sync fails saying so and sends
nothing under it.

**A warning before the lapse** ([Amendment 1](adr/0093-an-azure-blob-destination.md#amendment-1-2026-10--a-signature-is-named-before-it-lapses)). From two weeks before
a signature lapses, a notice names the destination, when it lapses and how to
store a new one. Every pass asks, with the background window shut as well,
because the expiry is read from the token the service holds and nothing is
sent. Once the signature has lapsed the notice says so, for a destination no
set references too, since a restore from it would be refused. An
acknowledgement holds until the lapse. A new signature, the account key or
the destination's removal resolves the notice, and a store resolves it at
once (`Agent/SignatureLapseWatch`).

**One check, not two copies.** Every place ADR-0091 taught to serve a bucket
asked for the `s3` kind by name. They now ask whether a destination is an
object store, so a container is synced, read back, restored from, drilled,
swept, repaired, probed, trimmed against and adopted from by the same code.
The host suites were made one as well:
`Hosts.Tests/ObjectStoreDestinationTests` and
`Hosts.Tests/ObjectStoreAdoptionTests` run every case once against a bucket
and once against a container, so the two cannot drift apart unnoticed.

**Proven against a real store, not only the one written here.** The in-process
`TestSupport/AzureBlobTestServer` checks every signature with a verifier of
its own. The contract suite also passed, under both credentials, against a
Blob API emulator run locally while this was built, and passes against any
container named in `FALLBACKPLAN_AZURE_TEST_*`
(`TestSupport/ConfiguredAzureBlobStore`).

**An account with a hierarchical namespace is refused**
([Amendment 2](adr/0093-an-azure-blob-destination.md#amendment-2-2026-12--an-account-with-a-hierarchical-namespace-is-refused-by-name)).
Such an account sorts `/` before every other character and lists each folder
its blobs' names make as a zero-length blob, so no listing of it is in key
order or holds only the product's objects. The provider asks the account
which namespace it has before its first listing, once for the store's life,
and refuses a hierarchical one with an `IOException` naming the account and
saying to use one without. A probe and a sync read that as a failure, before
anything is listed (`Hosts.Tests/AzureBlobDestinationTests`). An account that
will not answer is listed as before, and a put, a read or a delete asks
nothing (`Storage.ContractTests/AzureBlobObjectStoreTests`). Against the
provider before, the four listing tests failed.

Each listing is held to the contract as it is read ([ADR-0012 Amendment 13](adr/0012-storage-provider-contract.md#amendment-13-2026-12--a-listing-is-held-to-its-promises-as-it-is-read)), through the check the S3 provider shares, which passes over the key a listing starts at in place of the provider's own test and refuses a listing out of key order, naming the container and both keys (`Storage.AzureBlob/AzureBlobObjectStore`, `Storage.ContractTests/AzureBlobObjectStoreTests`).

### 0094 — a deleted file kept for a declared time

Built. Architecture 07 §2 named a rule for deleted-file history and nothing
implemented it, so a deleted file was kept only for as long as some kept
snapshot still held it. A set's retention, and a destination's override of it,
may now declare `keep_deleted_days` (FR-GC-014).

**Whole snapshots, from the sealed trees.** The planner pairs each snapshot the
rules read with the one before it. When the later one lost a path, both are
kept until the duration has run since the later one's capture, and both go at
that instant. `Retention/DeletedFileSurvey` answers which pairs lost a path
from the trees themselves, with what the service holds: identical subtrees are
not read, and a tree that will not read counts as lost. Keeping the later
snapshot is what stops the date drifting as its neighbours expire, which
`Retention.Tests/DeletedFileHistoryTests` proves pass by pass.

**One answer for every plan.** A pass compares the pairs the longest duration
in force reads, across the set's own policy and each destination's effective
one, and hands the answer to the staging selection, every destination's
keep-set, each destination's convergence, the direct-ship spare and the trim.
With no duration in force nothing is read.

**Kept by an older client's edit.** Contract 1.62 adds the field, and null
keeps what stands, because a client before 1.62 cannot see it to send it
back. Zero clears it, and the console sends zero for a field a person emptied.
The configuration is schema 11, and the set's own duration is recorded with its
policy, so adoption brings it back.

**What it costs.** A set that deletes files all the time keeps nearly every
snapshot inside the duration, since every pair that lost a path is kept; a
temporary or cache folder belongs in an exclude rule. An archive recording a
duration is refused by a build that predates the key, which is allowed before
the format freeze.

### 0095 — the staging archive heals

Built. A staging set's staging archive is the copy every destination is filled
from, and nothing read it back. Damage there was printed by `check`, told of
by a restore that read around it, and blamed by a destination's sweep on the
destination, whichever copy was wrong (FR-VER-009).

**Swept as a destination is.** `Agent/StagingSweepJob` reads the archive a
segment at a time on the transfer lane under the set's gate, ahead of the
set's destination sweeps, a circuit carried on every pass and a week resting
between circuits. Its record, `Application/StagingSweepStore`, sits beside the
destination ledger rather than on it, because every reader of the ledger takes
a row for a place the set is copied to.

**Bound to its key.** With no source to compare a length against, the
envelope naming the blob its key derives from is the only witness to a sound
blob under another's key, so `Repository/ReplicaSweep` binds every blob it
reads, at a destination too. A length that differs is then the source's copy
to prove, and a staging copy that proves unsound is repaired from the
destination there and then, rather than failing the destination.

**Repaired in reverse.** Damage is recorded before anything is done about it
and replaced from the set's destinations nearest first, each copy proven
before anything in staging is touched. With none sound, the blob stays, the
set reads degraded with the count, and the damage is tried again under the
sync's back-off. Each key a repair is replacing is recorded first and kept
until its repair returns, because a backup takes no gate and may reference
it: found empty after a stop or a refused put between the delete and the put,
it is refilled, and a key the trim let go is not.

**Reported.** Contract 1.63 adds `staging_sweep` to a set's status, in a
destination's sweep's words, and the CLI's set line and the console's set card
carry it.

**Withdrawn in 2026-12** ([ADR-0233 Amendment 14](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed)).
No set stages, so the staging archive's sweep, its record, the repairs the
destination sweep and a restore handed it, the staging damage on a set's
status, and contract 1.63's field with the CLI's token and the console's line
are gone (contract 1.111). What stands is the proof every sweep makes: each
blob bound to its key, and a length that differs the source copy's to prove.

### 0096 — format 4 ranks an entry by its index generation

Built. Up to format 3 an entry ranks at its delta's key generation, which
nothing advances, so between two writers the writer id decides a relocation
and the compactor declines one it would lose. Format 4 gives every delta a
rank of its own (FR-MAN-015).

**Stamped by every writer.** `Repository.Index/IndexPublisher` stamps every
delta a format-4 writer publishes, voids included, with key 12: one above the
higher of the catalogue's highest and the writer's own last, which
`Repository.Index/WriterSequence` keeps beside the sequence state. A writer
below format 4 stamps none, because an older reader refuses the key.

**Read by every reader.** `Repository.Index/IndexLoader` and
`Repository.Catalogue/Catalogue` rank an entry by its delta's index generation
and then, as before, by writer and sequence. A delta without one ranks at 0,
so format-3 history ranks as it did. The catalogue is schema 10 and is
rebuilt at open from schema 9.

**The stopgap declines nothing at 4.** `Repository/CompactionPass` asks
whether a relocation stands at the index generation it will publish at, one
above its catalogue's highest, so every relocation does. Below 4 it asks at 0
and declines what it did.

**Gaps are judged.** A gap ages from the first later delta of its writer, in
index generations, and the product's rebuilds judge it at
`IndexLoader.GapPatienceGenerations`, 8 (FR-MAN-016).

**Born at 4.** A repository is created at format 4 and lists
`index-generations` beside `relocatable-records`, so an older reader refuses
it by name. A set at 2 or 3 is upgraded on request by ADR-0066's record, and
an older build reads an upgraded repository's newer deltas as damage. The
committed `fixture-repository-v4` holds the read contract (NFR-COMP-004).

A repository whose effective version is above the newest this build knows is
read and never written ([0066](#0066--two-objects-carry-one-version)). A
checkpoint's own entries, which ranked at the checkpoint's generation, are
ranked nowhere from
[0097](#0097--a-checkpoint-carries-its-deltas-and-a-load-reads-them-from-it).

### 0097 — a checkpoint carries its deltas, and a load reads them from it

Built. Every full load used to fetch every delta a repository had published,
because the checkpoint meant to bound it was never safe to publish. Format 5
publishes one that is (FR-MAN-008, FR-MAN-009).

**It carries the deltas, verbatim.** `Repository.Index/CheckpointCodec` key 10
holds each subsumed delta's stored object beside its identifier in key 2,
signed with the rest. A checkpoint that carries deltas carries nothing of its
own, and the codec refuses the two forms mixed.

**A load reads them from it.** `Repository.Index/IndexLoader` opens each copy
as it would the delta at its key and fetches only the listed deltas no
verified copy carries. A copy that does not open is reported as the object at
the key would be, and the delta is fetched instead. A carried delta is
applied whether or not the listing shows it, and once however many
checkpoints carry it. Every entry ranks, and every covered blob keeps its
digest and root, exactly as from the delta.

**Nothing of the earlier form acts.** No watermark hides a delta, and gap
accounting starts from 1. A checkpoint's own entries are ranked nowhere, by
the loader or by `Repository.Catalogue/Catalogue`.

**Published after a backup.** `Repository.Index/IndexCheckpointer` carries
every uncovered delta that opens once 64 have gathered, under the metadata
limit less a 64 KiB margin, in as many checkpoints as that needs.
`Agent/BackupRunner` runs it after a format-5 set's committed backup, inside
the run, so a direct-ship set's checkpoint reaches its destinations with its
deltas. It is best effort, and a set below format 5 publishes none.

**Born at 5.** A repository is created at format 5 and lists
`delta-checkpoints`, so an older reader refuses it by name. A set below 5 is
upgraded on request by ADR-0066's record; an older build reads an upgraded
repository's checkpoints as damage and still reads every delta at its key.
The committed `fixture-repository-v5` holds the read contract (NFR-COMP-004).
Since [0184](#0184--format-6) a repository is born at format 6, whose index is
format 5's, and format 5 remains creatable on request. Since
[0197](#0197--format-7) it is born at format 7, whose index is format 5's
too.

Not built here: retiring what a checkpoint carries, which is
[0098](#0098--a-store-retires-what-its-own-checkpoints-carry)'s; a load still
lists every delta no checkpoint has let go.

### 0098 — a store retires what its own checkpoints carry

Built, at every store (FR-MAN-017): everywhere the hub reads and deletes
itself, and at a peer under a person's grant (Amendment 1).

**Each store decides from what it holds.** `Repository.Index/DeltaRetirer`
deletes a delta's key from a store only on facts read from that store:
- a checkpoint there carries a copy that opens;
- the copy is byte for byte the object at the key;
- the checkpoint's writer has a journal key there above the checkpoint's own
  number, so the writer has published since;
- the store's listing is strong.

Checkpoints are never deleted, so concurrent checkpoints carrying different
sets each stay, and a delta retired on either's authority is still applied
(`Repository.Tests/Index/DeltaRetirerTests`). No tombstone is written.

**A reader cannot miss one.** `Repository.Index/IndexLoader` lists the deltas
before the checkpoints, and looks for a listed delta found gone in a second
listing of them (`Repository.Tests/Index/RetiredDeltaLoadTests`).

**The set's plane after the run.** `Agent/BackupRunner` retires at the staging
archive or metadata store (`Agent/ArchiveHandle`'s plane) after the run's
checkpoint, only if the set gate is free; a busy run leaves it to the next.

**Each destination in its turn.** `Agent/FanOut` retires at a local path or
object store after a sync's copy and proof, only what the plane no longer
lists, and never on a pass that found the state directory rolled back or
skipped. A direct-ship run retires at the destinations it wrote
(`Agent/DestinationShipSink`), because the sync after it skips
(`Hosts.Tests/DeltaRetirementServiceTests`, `Hosts.Tests/ObjectStoreDestinationTests`).

**Copies and staging retirement.** `Replication/StoreToStoreCopier` and
`Agent/ServiceRuntime`'s copy-back skip a delta retired under them and carry its
checkpoint (`Replication.Tests/CopierRetiredDeltaTests`); retire_staging takes a
delta the metadata store retired for migrated.

**A peer, under a person's grant** ([Amendment 1](adr/0098-a-store-retires-what-its-own-checkpoints-carry.md#amendment-1-2026-10--a-peer-retires-under-a-persons-grant)).
The hub cannot delete at a peer, and a keyless peer cannot open a checkpoint,
so `Agent/FanOut` reads the peer's replica over retrieval and judges it with
`Repository.Index/DeltaRetirer`'s judgement, which deletes nothing. The plane
admits only what it no longer lists. `Agent/ReplicationInitiator` names what
passes in the drop list signed under the grant, never in a session whose
inventory shows the peer ahead of this side's state, filter or none. A grant
visits a peer with no retention rules when it has something to retire.
`Agent/PeerRetrievalObjectStore` now declares the strong listing a peer serves
(07 §3.3) (`Hosts.Tests/PeerDeltaRetirementTests`,
`Hosts.Tests/PeerRollbackTests`, `Repository.Tests/Index/DeltaRetirerTests`). The limit: a peer lets go only
when a person is present, which is already when it trims its snapshots.

### 0101 — a link's own

A restore made each link and wrote nothing onto it, so every receipt listed
every link's metadata and every plan carried one line for all of them.
Capture had always read a link's own metadata without following it. The
restore now writes it back by the rule a file gets, in the file's order:
owner and group, extended attributes, permissions, then the times, the
creation time last.

Every write is by a call that changes the link itself. `lchown`,
`lsetxattr` and macOS's no-follow flag for attributes, and macOS's
`setattrlist` for a creation time, were already link-safe.
`Domain/SymlinkMetadata` adds the two that were not: a link's times through
`utimensat` told not to follow it, and on macOS its permissions through
`lchmod`. .NET's permission setter follows a link, and was measured doing
so. Its time setters act on the link itself on this runtime, measured too,
but promise nothing a restore could rest on.

Linux keeps less on a link. Every link there is `rwxrwxrwx` and no call
changes it, so a link captured with those permissions lands as captured and
lists nothing, and one captured elsewhere with others is listed. Linux
refuses a user-namespace attribute and an ACL on a link, so neither is
attempted, and each is named. The plan counts links beside files and folders
and adds those two lines. Windows makes no links.

Writing the service test turned up a capture defect older than this slice:
every entry captured off Windows recorded an empty security descriptor,
which every restore then listed as not applied. That is
[0083 Amendment 1](adr/0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md#amendment-1-2026-10--an-empty-security-descriptor-is-no-descriptor),
built with this slice. Capture records none, a restore reads an empty one as
none, and the metadata digest does not tell them apart, so no manifest is
rewritten for it.

The proof is split by privilege and platform. A root container proves a link
given away and its trusted attribute written. CI's unprivileged runners
prove the account's own groups. macOS's leg proves a link's permissions and
creation time.

What remains is recorded rather than done. A link's metadata is written by
path, so the window between making it and writing onto it is the one
[0086](#0086--a-folders-own) records. Windows attribute bits, security
descriptors and alternate streams are not applied, and the recovery tool and
the CLI's `restore-file` still write no metadata. Both have since written a
file's metadata ([0149](#0149--the-single-file-restore-writes-back-a-files-metadata),
[0150](#0150--the-recovery-tool-writes-back-metadata)), and neither makes a link.
A file's alternate streams have since been written back on Windows ([0174](#0174--a-files-alternate-streams)),
its attribute bits ([0175](#0175--windows-attribute-bits)) and its security descriptor ([0176](#0176--windows-security-descriptors)).

### 0102 — one file, every name

Capture has always recorded a hard-link group, in manifest key 12, and
0026 said a restore would rebuild it. None did: each name came back as a
copy with its own bytes, the plan measured room for every copy, and the
receipt said nothing. Now the first name of a group a run reaches lands as
any file does, and each later name is a link to it through
`Domain/HardLinks`, POSIX `link` or Windows `CreateHardLinkW`. Nothing is
read or verified for a later name, because it is the file that was, and
its receipt item names the name it shares, in schema 7's `linked_to`.

The group is not proof on its own. It keys on the device's identity and
the file's, not on a filesystem's, so two different files on two
filesystems can share one. `Repository.Format/Manifests/HardLinkGroups`,
moved from the restore project by ADR-0156, links a later name only where it agrees with the first in content, length and every attribute
but the access time, which reading the first name moves. A name that does
not agree is a file of its own and says why, and so is one the target will
not link, on another volume or one that keeps no links. Specification 06
§4 now tells an independent reader the same.

Each name meets the existing-file policy at its own destination, as a file
does. The plan's space measure counts a group once, so a tree of links (a
package store, a series of snapshot folders) is no longer refused for room
it does not need.

What remains is recorded rather than done. A group is one file within one
run only, never a name and a file already at the destination. The
derivation still keys on the device and not the filesystem, so a collision
restores as two files. The recovery tool and the CLI's `restore-file` make
no links.

> **2026-10 ([0156](#0156--the-recovery-tool-gives-a-hard-link-group-back-as-one-file)).**
> The recovery tool gives a group back as one file now, by the executor's
> rule. The CLI's `restore-file` restores one name, so it has no group to
> make. This note said neither made links until 2026-12.

### 0103 — held, but cold

Both cloud stores the product writes to have a tier that costs a fraction
of their standard one and serves nothing until an object is rehydrated, and
a lifecycle rule moves a backup's old blobs there first. Nothing in the
product knew. The store contract carried an `ArchivalTiers` hazard no
provider declared, no metadata said which object was archived, and a
restore that met one failed that file part-way through, S3's refusal
reading as a fault of the credential.

The HEAD a plan already makes for every blob a run needs now answers it.
`Storage.S3/S3ObjectStore` calls an object archived in Glacier Flexible
Retrieval, Deep Archive or an Intelligent-Tiering archive tier, unless a
restore of it has finished; `Storage.AzureBlob/AzureBlobObjectStore` calls
a blob archived while its tier is the archive's, which it stays until a
rehydration finishes. A read of an archived object is refused as archived
(`Storage.Abstractions/StoreObjectArchivedException`), naming both
remedies.

The plan names those paths apart from the missing, because rehydrating
them brings them back and nothing brings back a missing one. A copy that
holds a blob archived is passed over for one that holds it readable
(`Restore/FirstHolderStore`), as the run reads around it, so only what every
copy holds archived is named. A file with content lost is missing however
much else of it is archived. The names cross as `archived_objects`
(contract 1.65), and the console's wizard lists them before a restore is
armed.

What remains is recorded rather than done. Nothing rehydrates an object,
which is billed to the store's owner and chosen per object and speed. A
sync's read-back and the deep sweep met the same refusal and took it as a
failure and a stall, until [0104](#0104--cold-is-not-broken); a drill still
does.

> **2026-10 ([0105](#0105--a-limit-not-a-failure)).** A drill takes a file
> whose content is archived as a stated limit, not a failure, too. This note
> said a drill still failed on one until 2026-12.

### 0104 — cold is not broken

0103 taught the store contract to say an object is archived and left the
replica's other readers as they were. Two of them went wrong on it. A sync's
read-back counted a sample its store would not serve as a failed proof, so
one archived blob in the newest snapshot's sample failed the pair on every
sync. The deep sweep stopped at a blob that would not read, and the next
attempt began with it again; an archived blob reads no differently, so the
circuit stopped there for good and a notice blamed the blob after three
tries.

Now `Replication/ReplicaVerifier` counts an archived sample apart, neither
proven nor failed, whether the range comparison or the sealed proof met it,
and `Repository/RepositoryReader`'s loads skip an archived blob as archived
rather than as damage. A full load no longer fails over one: collection vetoes
at it, as at any blob that would not open, and convergence keeps it.
`Repository/ReplicaSweep` passes over an archived blob, names it, moves its
cursor past it, spends none of the segment's bytes on it and closes its
circuit, and since it is no finding nothing deletes and re-puts it out of the
tier at the owner's cost.

One notice for the pair says it (`Agent/ArchivedReplicaNotice`), raised by
either reader and dated from when the run of such meetings began, which
`Application/DestinationSyncStore` keeps at schema 11 with what the circuit
under way has passed over. Only a circuit that closes having met nothing
archived ends the run and resolves the notice, because only a circuit reads
every blob. A person's `verify-destination --full` names how many it could
not read and does not claim every stored object was checked.

What remains is recorded rather than done. The status row's sweep says when
a circuit closed, and a circuit that passed over archived blobs closes too,
so that no longer meant every object was read, until
[0106](#0106--closed-is-not-whole). A drill whose sample is archived failed in
the provider's words, until [0105](#0105--a-limit-not-a-failure).

### 0105 — a limit, not a failure

0104 left the drill as it was. A drill restores a few sampled files from the
destination's own replica, and at a store whose lifecycle rule had archived
the data blobs every restore was refused. The drill recorded a failure and
raised the loudest notice the product has, saying it could not bring a file
back, for a replica that held everything it was sent.

Now `Agent/RecoveryDrillJob` plans each sampled file first at a store with an
archival tier. A file the plan names archived is not read: the replica
opened, its catalogue rebuilt and the store holds every object the file
needs, which is the road back proved as far as the content. The drill passes
with a limit saying how many such files it met, beside the write-only set's
sealed-content limit where both apply, and says it in the pair's notice for
archived objects through `Agent/ArchivedReplicaNotice`. Planning first rather
than reading the restore's failure afterwards keeps damage the drill finds
from being passed off as archived.

A file missing an object still fails the drill. Its words had named the first
missing path on a write-only set; they now say only that objects are missing,
and the path is kept beside the notice for whoever unlocks the set.

What remains is recorded rather than done. The sample is drawn as before, so a
drill that met only archived files proves no content and says so; and a
replica whose index a rule archived is met as it was.

### 0106 — closed is not whole

0104 left the status row as it was, and every surface read a closed circuit
as every stored object read back. The console's card said so, and the CLI
printed `sweep:ok@` the day it closed, for a circuit that had passed over
every archived data blob without reading one.

Now `Application/DestinationSyncStore` keeps, at schema 12, how many blobs
the circuit that last closed passed over, and `Agent/ServiceCommandHandler`
sends it as contract 1.66's `circuit_archived`. `Cli/CliApplication` prints
`sweep:partial@` for such a circuit, so a script reading `ok` stays right,
and the console says "every stored object but N held only in an archival
tier read back". A circuit that passes over none goes back to every stored
object read back.

What remains is recorded rather than done. A circuit that closed before
schema 12 reads as passing over none until the next one closes.

### 0107 — a plan from the shell

The console's wizard showed a plan before a restore could be armed, and the
command line had no way to ask for one. `restore` measured the room, refused
a run that would not fit, and otherwise wrote first and reported after, so a
missing or archived file was met in the run's failures.

Now `restore --plan` prints the plan for the run `restore` would make and
restores nothing. Through the service, `Cli/OperationGateway` asks for that
run's own shape from a source the passphrase unlocked; in direct mode it makes
the plan itself, as it runs the restore itself. `Restore/RestorePlanFigures`
reckons what a plan's files write, its conflicts and what the target will not
get back for the service's plan and this one, and `Cli/RestorePlanReport`
renders either. The verb exits non-zero unless the run would restore every
file and fit, so a script can plan before it restores.

What remains is recorded rather than done. A plan printed but was not kept
in a file, until [0108](#0108--a-plan-kept); a restore cut short is run again
from the start, its existing-file policy settling what the first run wrote.

### 0108 — a plan kept

`restore --plan` printed a plan that lasted as long as the shell's scrollback.
Now `restore --export <file>` keeps it as JSON as well: `Cli/RestorePlanExport`
writes what the file is and its version, the contract the plan was answered
under, the snapshot, path and destination it was made for, when, and the plan
in the contract's own words, so a reader of the file reads what a client of the
wire does. It implies `--plan`, so nothing is restored, and a file already
there is refused before anything is asked and left alone, the file created new
or not at all.

What remains is recorded rather than done. A kept plan is not run, since
running one means planning again, and the console's wizard keeps none.

> **2026-10 ([0113](#0113--a-restores-plan-kept-from-the-console),
> [0114](#0114--a-kept-plan-run-as-approved),
> [0118](#0118--the-console-runs-a-kept-plan-as-it-was-approved)).** The
> console keeps a plan in the same file, and a kept plan runs as it was
> approved from either client. This note said otherwise until 2026-12.

### 0109 — a restore resumed

A restore cut short was run again from the start. In place, its existing-file
policy met every file the first run had landed, moved each aside and wrote it
again; quarantined, it wrote everything again into a folder of its own; and the
free-space check counted the whole run against a disk the first run had
filled. Now `restore --resume` runs it again and `Restore/RestoreExecutor`
leaves each file already holding the snapshot's content, by its length and its
whole-file hash, as it stands. Nothing of that file's content is read, ahead of
the loop or in it, and its metadata is applied again. Everything else lands as
any run lands it, and `Restore/RestoreSpace` measures the run for what is left.
In direct mode the run lands in place and names no run. Through the service
each run lands in a quarantine folder of its own, so a resume names the run it
continues (contract 1.67's `resume`). The service refuses a name that is not a
run's and a run whose folder is not there. The receipt (schema 8) says
`found_in_place` for each file it left, and the answer counts them.

Amendment 1 lets a resume run under rename, the console wizard's default, which
the slice had refused. With a file in the way, the executor looks beside it as
well, at the names the restore writes there, and leaves a copy that holds the
snapshot's content, naming it in the receipt as `written_as`. Each folder is
listed once a run for this.

What remains is recorded rather than done. A file cut short mid-write is
restored whole, the console's wizard resumes nothing, and through the service
the run is named rather than found. ADR-0129 has since resumed such a file
from the part its run had assembled, through the service.

> **2026-10 ([0110](#0110--a-restore-resumed-from-the-console),
> [0115](#0115--a-restore-cut-short-named-and-resumed-by-name)).** The
> console's wizard resumes a run, and the service names each run before it
> writes and lists those it has not seen finish, so a run is found rather
> than named. This note said otherwise until 2026-12.

### 0110 — a restore resumed from the console

The console could not resume a restore: its result step offered only Close,
and a run's name could be read only out of a path. A restore's result now
names the run a resume of it gives (contract 1.68's `run`), its own or, for a
resumed quarantined run, the run it continued, so a run cut short twice is
resumed by one name. The wizard offers to restore what is left of a run that
failed or was stopped, asking for it exactly as it was confirmed with that run
named, and the result that comes back says how many files were found in
place. Through the service the command line prints the same name with how to
use it.

What remains is recorded rather than done. A run cut short before it answers
is resumed by its folder's name, from the command line, and a kept plan is not
run.

> **2026-10 ([0115](#0115--a-restore-cut-short-named-and-resumed-by-name),
> [0116](#0116--the-console-resumes-a-restore-it-did-not-see-end),
> [0114](#0114--a-kept-plan-run-as-approved),
> [0118](#0118--the-console-runs-a-kept-plan-as-it-was-approved)).** A run
> cut short before it answers is named by the service and resumed by that
> name, from the command line and from the console, and a kept plan runs as
> it was approved from either. This note said otherwise until 2026-12.

### 0111 — what a cloud destination's store was asked

A bucket or a container bills its owner by the request, and nothing said how
many the service sent one. The in-box meter counted provider requests for the
process, and nothing may listen to it. Each network store now tells an
observer in its options of every request it sends, once an attempt, with its
body's length and the length its answer said its body was. The service keeps
the count by destination and by UTC day in `store-requests.json`, written at
most every thirty seconds and on stopping. A cloud destination's status row
says what its store was asked over the thirty days ending today (contract
1.69's `requests`), on a line under its row of `status` and in a row of the
console's destination card.

What remains is recorded rather than done. The requests are not priced, a
request another client sent the same account is not seen, and a service that
dies unstopped loses at most the last thirty seconds' count. A put cut short
once its body was read whole is counted, though its last bytes may never have
left the machine. So beside a local path, where a run's end cuts the
write-behind's upload short, the row may count one put more than the store
received for each run (ADR-0111 Amendment 2).

### 0112 — a replica's metadata held archived

A lifecycle rule that moves objects past an age moves a replica's format
first, and a rule on its blobs moves its metadata blobs: either way no restore
can open the replica, while every sync called the destination in sync and the
archived notice said a restore would name the files it needed. Each sync to
an object store now asks after the replica's format with a head, and the
sync's read-back and the deep sweep tell a metadata blob from a data blob. The
first such object met is kept on the ledger's row until that object is found
served again (schema 13), named on the status row (contract 1.70's
`archived_metadata`) and in a notice of its own that says nothing restores
from the destination and that only `blobs/data/` may be held archived. The
command line prints it under the row, and the console's card carries a badge
on its summary.

What remains is recorded rather than done. An index object archived while
the format stays served is met by a drill or a restore, as before, and the
store's lifecycle rule itself is not read.

### 0113 — a restore's plan kept from the console

The wizard showed its plan and let it go when the dialog closed, and the file
the command line keeps held one path where the wizard asks several, a target,
a policy and a landing in place. The file's shape now lives in the contract's
assembly at version 2 (ADR-0108 Amendment 1): every field of version 1 with
its meaning, the run as asked beside them, and never the restore source. The
command line writes it, and the console's endpoint asks the service for the
plan the wizard sends and gives the file back for the browser to save; the
wizard offers it while a plan is on screen.

What remains is recorded rather than done. A kept plan is still not run, from
either client.

> **2026-10 ([0114](#0114--a-kept-plan-run-as-approved),
> [0118](#0118--the-console-runs-a-kept-plan-as-it-was-approved)).** A kept
> plan runs as it was approved, from the command line and from the console.
> This note said otherwise until 2026-12.

### 0114 — a kept plan run as approved

A plan was kept so someone could decide whether to run it, and nothing tied
the run to what they read: `restore` planned afresh and ran whatever it found.
`restore --as-planned <file>` reads the kept plan back, of either version,
holds it to the run asked before anything is asked, plans again through either
gateway, and runs only where the files, what is missing, what is held archived
and the conflicts are what the kept plan said. Otherwise each change is named,
a name at a time, and nothing is written.

What remains is recorded rather than done. The command line asks one path, so
a console's plan of several paths, a target or a policy is refused there by
name, and the console runs no kept plan. ADR-0117 has since taken up the
first: the command line asks those runs, and runs such a plan where it asks
it as kept.

> **2026-12 ([Amendment 1](adr/0114-a-kept-plan-is-run-as-it-was-approved.md#amendment-1-2026-12--a-kept-plan-is-held-to-the-copies-its-run-reads-from)).** A plan
> kept while staging held everything ran "as kept" after a staging trim,
> fetching its content from a destination nobody had approved, because the
> comparison did not look at the copies a plan names. It holds them now, by
> name and each way, where both plans say them, and not by how much each
> serves. Six mutants were killed.

### 0115 — a restore cut short, named and resumed by name

The runs most in need of a resume were the ones whose result nobody read: a
caller that hung up, a service that stopped, a machine that stopped. Each was
resumed only by someone who found its folder and asked the restore again
whole. The service now names each run in `restore-runs.json` before it
writes, under the name its result gives, and keeps it until a run of it
completes or skips only what the target cannot hold. A run that ends
otherwise is said in a notice, and one the service did not see end is said
when it next starts. Contract 1.71 lists such runs without the paths they
were asked for, resumes one by its name alone, asked again as it was asked,
and lets one go; `restore-resume` does each from the command line.

What remains is recorded rather than done. The console's wizard still offers
a resume only for the result in front of it, so a run it did not see end is
resumed from the command line, and a quarantined run whose folder is gone is
refused, and can be let go.

> **2026-10 ([0116](#0116--the-console-resumes-a-restore-it-did-not-see-end)).**
> The console resumes a run it did not see end too, from its snapshots page
> and the run's notice. This note said otherwise until 2026-12.

**A drill's restores are never on record** ([Amendment 1](adr/0115-a-restore-cut-short-is-named-and-resumed-by-its-name-alone.md#amendment-1-2026-11--a-drills-restores-are-never-on-record)).
A drill restores its samples through the service's own restore, and a drill
of a write-only set restores each only as far as its sealed content, which
the restore counted as failed. So every such drill left each sample named as
a run unfinished, with a notice to resume a folder in the drill's scratch
space, and its receipt kept among a person's. A drill's restore is now under
way while it runs, so retention still holds its set's blobs, but it is never
written, listed, noticed or kept, and its parts go with it
(`Application.Tests/RestoreRunJournalTests`,
`Hosts.Tests/DrillRestoresOffTheRecordTests`).

### 0116 — the console resumes a restore it did not see end

The service named each restore left unfinished and the command line resumed
one by its name, but the console's wizard offered a resume only for the
result in front of it, so a run cut off when a tab closed sent its person to
a command line. The snapshots page now lists the runs left unfinished, without
their files, and that list and each run's notice offer to restore what is
left. The wizard's resume mode unlocks the passphrase, opens a source of the
run's own set, refuses one that does not hold the run's backup, and asks the
service to resume the run by its name, with no date, file or target to choose.
A run can be let go from the list.

What remains is recorded rather than done. A resume is still not planned, and
what a run left unfinished was asked for is not shown file by file, which
would need the passphrase. ADR-0120 has since planned a resume from the
command line.

> **2026-10 ([0121](#0121--the-console-plans-a-resume)).** The console plans
> a resume too. This note named only the command line until 2026-12.

### 0117 — the command line asks a restore as the console does

The console asked runs of several paths, to the original location, under a
policy for a file in the way, in place; the command line asked one path to a
folder, so a plan kept from the console could not run from it. `restore` now
takes several paths, `--target`, `--existing` and `--in-place`, and needs
`--output` only for a folder. Through the service the run, its plan and a kept
plan are asked in that shape. In direct mode several paths and the policy are
restored and planned, and the original location, which only the service
knows, is refused. `--as-planned` holds the run asked to the kept one field by
field, so a console's plan runs where it is asked as kept.

What remains is recorded rather than done. The console runs no kept plan, and
direct mode does not restore to the original location. ADR-0118 has since
taken up the first and ADR-0119 the second.

### 0118 — the console runs a kept plan as it was approved

The console kept plans and could not run one, so a plan approved from it was
run from a terminal. The snapshots page now takes a kept plan's file, which
the console process reads with the command line's reader. The wizard unlocks
the passphrase, opens a source of the plan's own set, and the console process
plans the kept run again through it and holds the plan to the kept one, with
the comparison that moved from the command line into the shared reader. The
run is offered under the typed word only where nothing changed, and asked
exactly as kept; otherwise each change is named and nothing can be run. The
file input stands outside every view, so a redraw while the picker is open
does not lose the file chosen.

What remains is recorded rather than done. A kept plan is run as kept and
never changed; one wanted otherwise is planned again.

### 0119 — direct mode restores to the original location

Direct mode refused the original location as the service's to know, though a
set's roots are in the state directory's configuration, which the service
reads them from and direct mode reads to back a set up. The mapping of a plan
onto a set's roots, and the merge of each root's receipt into the run's, move
from the service into the restore library, unchanged. Direct mode reads the
snapshot's set from the configuration and plans, measures and restores each
root's slice in place under the policy asked, refusing a snapshot of no set
configured there, and a label the set no longer carries, before anything is
written. A plan of the original location now says its files go back where
they were captured, where its first line named an empty folder.

What remains is recorded rather than done. A snapshot captured from a folder
named on the command line has no recorded root to go back to, and direct mode
still keeps no receipt. ADR-0122 has since taken up the receipt.

### 0120 — a resume is planned

A resume could not be planned: ADR-0109 refused it, because saying which files
a resume would find means hashing them. The resume's own measure never hashed
them; it goes by length. A plan of a resume now goes the same way: it is
measured where its run landed, as the resume will meet it, and says how many
files lie there at their length, which the resume checks by hash when it
reaches them. `restore --resume --plan` plans the run asked, through the
service or in direct mode, and `restore-resume <run> --plan` asks the service
to plan a run left unfinished as it was asked, by its name alone. A plan of a
resume restores nothing and is not kept. Contract 1.72 carries it: `resume` on
`plan_restore`, `plan_resume_restore`, and `landed` on `restore_plan`.

What remains is recorded rather than done. The console plans no resume.
ADR-0121 has since taken it up, and ADR-0132 has a plan of a resume count
nothing of what its run landed but each file's manifest.

### 0121 — the console plans a resume

The console's resume mode said a resume that will not fit is refused, and
offered to go on regardless, without saying whether this one would fit. It
now asks the service for the run's plan by its name alone once its source is
open, and shows it as a restore's plan is shown, from the same function: the
files and how many the run already landed, what is left to write and read,
the room each volume needs, and what will not come back. A resume that will
not fit is armed only once the person ticks to go on. A service before
contract 1.72, which cannot plan one, still resumes it, as before.

What remains is recorded rather than done. A run the wizard has just seen
fail or stop is resumed from its result without a plan. ADR-0123 has since
planned it.

### 0122 — direct mode keeps a restore's receipt

A restore through the service kept its receipt under the state directory, and
one in direct mode built the same receipt, printed what it said, and kept
nothing. The receipt now keeps itself, as its run's own file under a state
directory's receipts, written beside its place and moved there. The service
keeps its receipts through it, and direct mode keeps each run's there too,
under the run's identifier, and says where; a run of several roots keeps its
one merged receipt. A run refused before it begins, and a plan, keep none.

What remains is recorded rather than done. No verb lists the receipts kept.
ADR-0124 has since read them back.

### 0123 — the console plans the resume a result offers

A result that failed or was stopped offered to restore what is left, and its
button resumed at once, while the resume mode planned first. Choosing it now
asks the service for the run's plan by its name, through the source the run
read from, and shows it beneath the result as a resume's plan is shown. The
resume is asked only from the button beneath the plan, as it was asked
before, armed only once the person ticks to go on where it will not fit,
which that choice then carries. A service that cannot plan it still resumes
it.

What remains is recorded rather than done. Nothing; every resume the console
offers is planned before it runs.

### 0124 — a kept restore receipt is read back

A restore kept its receipt under the state directory, through the service and
in direct mode alike, and nothing read the receipts back. The receipt now reads
back those a state directory keeps, newest first by when each run ended, each
under its run. A run's file that does not read as a receipt is listed as
unreadable with why, beside the rest, and what is not a run's receipt is
passed over, the peers' receipts beside included. `restore-receipts` lists each
run with its outcome, when it ended, the snapshot, what became of its files and
where it wrote them, or prints one run's receipt whole as it was kept. A name
that is not a run's is refused before it reaches a path, by the rule the
service now shares.

What remains is recorded rather than done. The receipts are read from the state
directory itself, not through the service, so a console on another machine
still sees a run's receipt only in its result. ADR-0125 has since answered them
through the service. They are not listed as JSON, and none is let go.

### 0125 — the service lists the restore receipts it keeps

The receipts were read back from the state directory, which a console on
another machine cannot reach. The service now answers `list_restore_receipts`:
each receipt it keeps, newest first under a limit, with how many are kept. Each
is answered as its run, its outcome, when it ended, the snapshot, the counts of
its files restored, found in place, skipped, failed and degraded, and where it
wrote them. The paths it restored, which are the backup's file names, are never
answered, so the listing needs no source; a receipt that does not read is
answered with why. The console shows them in the Maintenance view beside the
peers' receipts, read on entering the view, and a service before contract 1.73
is an empty card.

What remains is recorded rather than done. A receipt's files are not shown in
the console, the command line does not ask the service for the receipts, and
none is let go. ADR-0127 has since shown the files a run did not restore, and
ADR-0128 has the command line ask a paired service for the receipts.

### 0126 — a restore receipt names the set it restored

A receipt said which snapshot its run restored, by its identifier, and nothing
said whose. At schema 9 it names the set: through the service, the set the run
was asked through; in direct mode, the set this state's configuration has the
snapshot as a snapshot of. Where the run knew none it names none, and a
configuration that does not read names none and stops no restore.
`restore-receipts` says the set after the snapshot, the service's listing
answers it (contract 1.74), and the console shows it.

What remains is recorded rather than done. A receipt kept before schema 9
names no set, and nothing rewrites it.

### 0127 — what a restore did not restore is shown through the passphrase

The console listed each restore without the backup's file names, so a person
who saw that one failed files could not see which. At schema 10 a receipt
records the identity of the set it names, which a rename does not change, and
`get_restore_receipt` answers the files its run failed, skipped or degraded,
with the receipt's words for why, under a limit with a count of the rest. It
answers only through a source of that set, unlocked under a grant by the
session that asks, and refuses a receipt that records no set, a run that kept
none and a name that is not a run's, naming no file. The console offers it on
each restore that left files behind, asks for the set's passphrase, and closes
the source after.

What remains is recorded rather than done. The files a run restored, and where
each landed, are not shown in the console, and a receipt kept before schema 10
is not shown there at all.

### 0128 — the command line asks a paired service for its restore receipts

`restore-receipts` read the folder its `--state` named, which is on the
service's machine. With `--connect` it now asks the paired service, and
`--state` names the console's own state, as it does for every verb that dials
one. It lists the receipts the service keeps as a state directory's are
listed, newest first under `--limit`, naming no file and asking no passphrase.
With `--run` it writes what the receipt says and the files its run failed,
skipped or degraded, under `--limit` with a count of the rest, through a source
of the set the receipt records that `--passphrase-env` unlocks, and closes the
source after. A receipt that records no set is refused before any passphrase is
asked, saying where it is read; a run the service keeps no receipt of is refused
naming it; a name that is not a run's and a limit below one are refused before
the service is dialled. No contract change.

What remains is recorded rather than done. Without `--connect` the verb reads
the folder as before, so a service on this machine is read through its state
directory, and a receipt is printed whole only from the folder.

### 0129 — a restore cut short resumes within a file

A file cut short mid-write was restored whole: the engine assembled each file
in a spool of its own and deleted it however the file ended. It now
assembles a file in a part its caller names, by the file's whole-file hash,
and keeps the part unless the file lands or its assembly does not hash to the
file. A resume takes the part up in the file's order, each segment as far as
its bytes prove against its object identifier and each hole as far as it
reads as zeroes, cuts it back at the first piece that does not, and reads
only the rest, ahead of the loop or in it. A run that is not a resume takes
up no part. Through the service each run keeps its parts in
`restore-parts/{run}` under the state directory; a resume under a new name
carries them, and they go when the run finishes or is let go, or at start
for a run no longer on record. No contract or receipt change.

What remains is recorded rather than done. Direct mode keeps no parts, a
resume's plan counts each file it writes whole, and the receipt does not say
a file was resumed within. ADR-0130 has since had the receipt say where each
such file was resumed, and the result count them, ADR-0131 measures the
working space where the parts are kept, and ADR-0132 has a resume's plan
count nothing its parts prove, and ADR-0133 has each run left unfinished say
what its parts hold. ADR-0135 has direct mode resume within a file too.

Amendment 1 (2026-12) stops making a part of a file of one segment.
Nothing within such a file can be resumed from, yet every file was
assembled in its part, copied into the spool beside where it lands, and
the part deleted: written twice. `Restore/RestoreExecutor` now assembles
one straight into its spool through the engine's `AssembleFileAsync`, so
it is written once, and removed there if it does not verify. A resume
still takes up a part an earlier run kept of one.
`Repository.Tests/RestoreWithinAFileTests` holds it. `restore-rate` now
restores with a folder of parts, as the service and direct mode do. Its
80 000-file restore went from 13.4–13.7 s to 10.2–11.1 s at format 10,
and from 11.5–12.3 s to 8.0–8.4 s at format 2.

### 0130 — a restore says which files it resumed within

A resume took up the part of each file its run was cut short in, and the
receipt counted the file restored, as it counts any file the run wrote. The
engine now says how many of a file's bytes it took up from its part, and the
receipt, at schema 11, gives each such file `resumed_at`, written only where
some were. A restore's result through the service counts those files as
`resumed_within` (contract 1.76), among the files restored, as the files
found in place are, and `restore`, `restore-resume` and the console's result
say how many.

What remains is recorded rather than done. Direct mode resumes no file
within, and the listing of kept receipts counts a file resumed within as a
file restored. ADR-0134 has since had the listing count those files apart.

### 0131 — the service measures a restore's working space where its parts are kept

ADR-0129 had the service assemble every file a run restores in a part under
`restore-parts/{run}` in the state directory, while the room a restore needs
for its largest file was still measured in the system's temporary folder,
where the engine had spooled. The service's probe of room now names the
parts folder as the working directory, so a plan and a run measure the
working space on the state directory's volume, joined to a folder the run
writes to where they share one. Direct mode keeps no parts and measures the
temporary folder, as before. No contract change.

What remains is recorded rather than done. A resume's working space counts
its largest file whole, though its part may hold some of it already, and the
parts of runs left unfinished are counted only as room no longer free.
ADR-0136 credits what a part proves.

### 0132 — a resume's plan counts only what it still reads

A plan says what its run reads, and a plan of a resume was measured where
its run landed for room but counted what it read as for a run afresh. The
plan's probe is now told what a resume holds: the files its run landed at
their length, by the rule the measure counts them by, of which it counts
only the manifest; and, through the service, where the run kept its parts.
Each part is proved as the resume would take it up, by a walk the engine
now shares, writing nothing, and what it proves is not counted. What is
held is still probed, so a path is missing or archived by everything it
names, as before. No contract change.

What remains is recorded rather than done. The plan reads nothing of the
destination but each landed file's length, and the room a resume needs
still counts its largest file whole. ADR-0136 credits what a part proves
there too.

### 0133 — a run left unfinished says what its parts hold

A run left unfinished keeps the parts of the files it was cut short in
under the state directory until it is resumed or let go, and nothing said
how much they hold. The service's list of runs left unfinished now gives
each its `held` bytes, summed from the run's own folder as the list is
asked for, so it is what lies there now (contract 1.77). `restore-resume`
and the console's list on its snapshots page say what each run holds, and
a run holding nothing says nothing of it.

What remains is recorded rather than done. A run's notice does not say
it, and which files the parts are of is not said.

### 0134 — the kept receipts say which files were resumed within

The listing of kept receipts counted each run's files restored, with those
found in place among them, and said nothing of files resumed within. Each
receipt listed now counts them too, from its items as found in place is,
whether read from a state directory, through the service as
`resumed_within` (contract 1.78), or in the console, and says them among
the files restored: "3 restored (1 found in place, 1 resumed within)".

What remains is recorded rather than done. A receipt kept before schema 11
counts none, as it says nothing of where a file was resumed.

### 0135 — direct mode resumes within a file

A run in direct mode kept no parts, so `restore --resume` read again all of
the file its run was cut short in. Each run in direct mode now assembles
every file in a part under `direct-restore-parts/{destination}` in the
state directory, named by where it lands, since direct mode names no run.
The folder is apart from the service's `restore-parts`, whose start sweeps
every run it has no record of. A resume there takes the parts up as the
service's does and says how many files it resumed within; a run there that
completes, or skips only what the target cannot hold, lets them go. Its
plan of a resume reads nothing they prove, and its probe of room measures
the working space where they are kept, with a flow-scoped volume hook for
tests beside the free-space one. No contract change.

What remains is recorded rather than done. Nothing sweeps the parts of a
destination no run there finishes, two runs at once to one destination
share its parts, and direct mode lists nothing to say what one holds.
ADR-0137 has a run that does not finish say it as it ends.

### 0136 — a resume's working space credits what its parts hold

The measure of room gave the working space room for the largest file
whole, though a resume's part may already hold most of it there. Each file
is now measured by what it writes and what its run holds of that, and the
working space needs the most that remains of any one file. A plan of a
resume takes what is held from the proof its probe already makes; a run,
once a measure by logical length finds it short, reads its manifests and
proves each part as the resume would, writing nothing. The service
measures with the parts of the run a resume continues, and direct mode
with those its destination keeps. The folder a file lands in still needs
all of it. No contract change.

What remains is recorded rather than done. A measure by logical length
credits nothing, the parts of runs left unfinished are still counted only
as room no longer free, and the need still says it is for the largest file.
ADR-0138 says it as room to assemble files one at a time.

### 0137 — a run in direct mode left unfinished says how to resume it

Through the service, a run that did not finish says to run it again with
`--resume` and its name, and the list of runs left unfinished says what
each one's parts hold. A run in direct mode said neither, though since
ADR-0135 it keeps the backup's plaintext under the state directory until a
run to the same place finishes. A run in direct mode that does not finish
now says to run it again with `--resume`, and, where its destination's
folder keeps any parts, how many bytes they hold and where. One that
finishes says nothing of a resume. No contract change.

What remains is recorded rather than done. Nothing lists what each
destination keeps, and a run the process does not see end says nothing.
ADR-0142 took the listing up.

### 0138 — the working space is said as room to assemble files one at a time

The working-space need said it was for the run's largest file, which since
ADR-0136 a resume's need is not: it is the most that remains of any one
file. The refusal, the command line's plan and the console now say it as
room to assemble the run's files one at a time, true of either. The figure
and the contract are as they were.

What remains is recorded rather than done. The need names no file, and
says nothing of how much a resume's parts saved.

### 0139 — a kept restore receipt is let go

Every receipt a restore kept stayed until a person found its file under the
state directory and removed it, which three records left undone.
`restore-receipts --run <run> --forget` now lets that run's receipt go and
says so, and every other run's stays. The name is checked to be a run's
before it reaches a path. A run that kept none, `--forget` without a run,
and `--forget` with `--connect` are refused, and nothing is removed. No
contract change.

What remains is recorded rather than done. Neither the contract nor the
console lets a receipt go, and none goes by age or all at once. ADR-0140
lets the service and the console. Every one has since gone at
once from the command line ([0161](#0161--every-kept-restore-receipt-is-let-go-at-once)).

### 0140 — the service lets a kept restore receipt go

ADR-0139 let a receipt go from its state directory and refused it through a
paired service. `forget_restore_receipt`, at contract 1.79, now has the
service let one run's receipt go by its name, by the same rule, and answer
`acknowledged`; a run it keeps none of is not found, and what is not a run's
name is refused. `restore-receipts --connect --run <run> --forget` asks it,
and the console's Maintenance view offers each receipt it lists, letting
it go once a person confirms and asking the list again.

What remains is recorded rather than done. Receipts still go one run at a
time, never by age. Every one has since gone at
once from the command line ([0161](#0161--every-kept-restore-receipt-is-let-go-at-once)).

### 0141 — the kept restore receipts are listed as JSON

`restore-receipts` listed the receipts in words and printed one whole as
JSON, so a script that wanted them all read the folder file by file. With
`--json` it now writes one document: each receipt as the service describes
it (contract 1.73) and how many are kept, from the state directory or a
paired service alike, under `--limit`. The command line describes a
folder's receipt as the service does, and a test holds the two to the
same answer for the service's own state directory. No contract change.

What remains is recorded rather than done. The listing gives each
receipt's account, never the receipt whole.

### 0142 — the parts a restore in direct mode keeps are listed and let go

A run in direct mode that did not finish said, as it ended, how many
bytes of the backup its destination's parts keep and where, and nothing
said it after. Each run now writes beside its parts what it restores
and where, naming none of the backup's files. `restore-parts --state`
lists every folder of parts, newest first, by its name, with that
account and what the parts hold, and `--forget <name>` lets one go and
every other stay, the name checked before it reaches a path. The line a
run that does not finish prints ends with that command. No contract
change.

What remains is recorded rather than done. Parts go one destination at
a time, never by age, and a run under way in another process is listed
as one left unfinished. ADR-0143 tells the two apart. Every destination's
parts have since gone at once ([0158](#0158--every-destination-a-restore-in-direct-mode-left-unfinished-is-let-go-at-once)).

### 0143 — a destination takes one restore in direct mode at a time

Two runs in direct mode to one destination shared its folder of parts,
and one could let go of what the other was assembling; `restore-parts`
could not tell a run under way from one left unfinished. A run now holds
its folder, by an operating-system lock on a file in it, from before it
writes its record until it ends, however it ends. A second run there is
refused before it writes anything. The listing says a run is under way
where one holds the folder, and `--forget` refuses it. The lock goes with
the process, so a run the machine cut short leaves its folder free. No
contract change.

What remains is recorded rather than done. A run to a path inside
another run's destination is a destination of its own, as it was. Such a
run has since been refused
([0157](#0157--a-restore-in-direct-mode-is-refused-a-destination-that-nests-with-one-under-way)).

### 0144 — the catalogue names a location's blob and writer by number

NFR-PERF-011 asks at most 400 B of catalogue per file version, and the
catalogue cost 2 477 at scale M's shape. Its largest plane was the
locations, which stated each location's sixteen-byte blob and writer ids
twice, once in the row and once in the blob index. At schema 12 each
blob and writer is given a number the first time a location names it,
the location holds the numbers, and every query reads the ids back
through the `located` view, ranking by the writer's id as before. The
locations plane falls to 662 B/version and the catalogue to 2 001. A
catalogue of an older schema is rebuilt on its first open.

What remains is recorded rather than done. The catalogue is still five
times its budget; `tree_entries` is now its largest plane.

> **2026-12 ([Q26](open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference)).**
> The target was revised to what the schema costs, option (a): NFR-PERF-011
> asks at most 900 B a file version at scale M's own shape, and the
> catalogue costs 873, so it is within its budget. This note measured
> against the 400 B the target asked before until 2026-12.

### 0145 — the catalogue keeps no map from content to object

Publication wrote each archived segment's content identifier beside its
object in `segment_dedup`, and nothing read it: reuse looks a segment up
by the object identifier its content identifier is keyed into, through
`object_locations`. At schema 13 the table is gone, with the call that
wrote it and the lookup only tests called. A case holds that no table
the catalogue keeps has a content identifier column, and the dedup
lookup benchmark measures the reuse candidate's lookup. The catalogue
falls from 2 001 B/version to 1 607.

What remains is recorded rather than done. The catalogue is still four
times its budget.

> **2026-12 ([Q26](open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference)).**
> The target was revised to what the schema costs, option (a): NFR-PERF-011
> asks at most 900 B a file version at scale M's own shape, and the
> catalogue costs 873, so it is within its budget. This note measured
> against the 400 B the target asked before until 2026-12.

### 0146 — the catalogue folds a path's case when asked, not when stored

Each tree entry stored its path's fold, ADR-0026 §8's case-insensitive
key, in its row and in an index of its own, for a lookup no product path
makes. At schema 14 neither is kept. A lookup asked to fold walks the
path a folder at a time through the parent index, folding each child's
name as it compares, following every folder that folds alike, and takes
the exact path where the snapshot holds it, else the first in ordinal
order. `tree_entries` falls from 613 B/version to 379, and the catalogue
from 1 607 to 1 373.

What remains is recorded rather than done. The catalogue is still more
than three times its budget.

> **2026-12 ([Q26](open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference)).**
> The target was revised to what the schema costs, option (a): NFR-PERF-011
> asks at most 900 B a file version at scale M's own shape, and the
> catalogue costs 873, so it is within its budget. This note measured
> against the 400 B the target asked before until 2026-12.

### 0147 — a file version's catalogue row keeps only what is asked of it

Each route that fills a catalogue wrote twelve of a file version's
manifest fields into its row, and indexed its whole-file hash. Five
were read by nothing: the name, the kind, the hash, the parent version
and the segment count, and no lookup used the hash's index. Publication
even wrote the parent as absent while the rebuilds wrote the manifest's.
At schema 15 the row keeps the length, modification time, identity,
alternate-streams flag and metadata digest, and the identity index.
`file_versions` falls from 345 B/version to 155, and the catalogue from
1 373 to 1 183.

What remains is recorded rather than done. The catalogue is still nearly
three times its budget.

> **2026-12 ([Q26](open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference)).**
> The target was revised to what the schema costs, option (a): NFR-PERF-011
> asks at most 900 B a file version at scale M's own shape, and the
> catalogue costs 873, so it is within its budget. This note measured
> against the 400 B the target asked before until 2026-12.

### 0148 — a tree entry is keyed by its folder and name

`tree_entries` kept each entry by snapshot and path, and again in
`ix_tree_entries_parent`, a covering index that restated the whole row so
that a folder's listing need not read the table. The path restated the
folder beside it. At schema 16 an entry is keyed by its snapshot, its
folder and its name. A listing reads the key in name order, and a path is
rebuilt from its folder and name wherever a query returns one. A
snapshot's leaves are sorted into path order, which the key no longer
gives. `tree_entries` falls from 378 B/version to 138, the catalogue
from 1 183 to 942, and the floor from 636 to 395, inside the budget.

What remains is recorded rather than done. The catalogue is still more
than twice its budget, and what is over it is the segment references.
An entry has since been keyed by its folder's tree, not its snapshot
([0151](#0151--the-catalogue-keeps-a-folders-entries-once)).

> **2026-12 ([Q26](open-questions.md#q26--what-the-catalogue-keeps-for-each-segment-reference)).**
> The target was revised to what the schema costs, option (a): NFR-PERF-011
> asks at most 900 B a file version at scale M's own shape, and the
> catalogue costs 873, so it is within its budget. This note measured
> against the 400 B the target asked before until 2026-12.

### 0149 — the single-file restore writes back a file's metadata

The executor wrote a file's captured metadata back through a private
method, in the restore project, which the recovery tool may not
reference. The command line's `restore-file` wrote content only. The
writer, the rules it writes by, the names a receipt gives each
attribute, the account a restore runs as and the captured map itself
now live in Domain, beside the platform calls the writer orders. The
executor writes every item through it, unchanged, and `restore-file`
writes a file's metadata back once its whole-file hash has verified,
then names what did not land. A canary fails if the executor or the
command line ever writes metadata through a copy of the writer.

What remains is recorded rather than done. The recovery tool still
writes no metadata, and `restore-file` withholds a Linux ACL that names
accounts by number even on the machine that captured it. The recovery
tool has since written metadata through the same writer
([0150](#0150--the-recovery-tool-writes-back-metadata)), and
`restore-file` given a snapshot has since given such an ACL back where
this installation captured it
([0154](#0154--the-single-file-restore-knows-who-captured-the-snapshot)).
It has since written a file's alternate streams back on Windows
([0174](#0174--a-files-alternate-streams)'s Amendment 2).

### 0150 — the recovery tool writes back metadata

The recovery tool restored content and nothing else, so a tree it brought
back carried the times it was written, the tool's default permissions and
the account it ran as. It now gives what it restores the metadata
captured with it, through the writer the executor uses. A file's goes on
once it has landed. A folder it made gets its own once nothing more will
land in it, deepest folder first, and only while it and every folder above
it are still folders and not links. A run stopped part way settles the
folders it made. A folder already in the output keeps its own, and so does
the output itself. Having no receipt, the tool counts by attribute what
did not land, in the receipt's words. The terminal says it in one line
after the notes, and the bundle's restore entry carries the counts. A
canary holds the tool to the shared writer.

What remains is recorded rather than done. The tool counts and does not
say which entries missed an attribute, and it still makes no link. It
checks that each tree name is a plain component, but not, as the executor
does, that a path stays inside the output through links, so a file lands
through a link planted in the output, and its metadata goes with it.
It has since placed every path by the executor's rule
([0152](#0152--the-recovery-tool-keeps-every-path-inside-its-output)),
and made links ([0155](#0155--the-recovery-tool-makes-a-link-a-link)).
It has since written a file's alternate streams back on Windows
([0174](#0174--a-files-alternate-streams)'s Amendment 1).

Amendment 1 (2026-12): the tool counted what did not land and named
nothing. The report now names, per attribute, each item that did not get
it back, as the snapshot names it and in the order the tool settled
them, at most 10 000 of each (`RecoveryRestoreReport.NotAppliedTo`). The
terminal names the first twenty and how many more under the counts
line. The bundle carries the names it kept, each rendered as it renders
a path. Held by `Repository.Tests/RecoveryMetadataTests`,
`Hosts.Tests/RecoveryHostTests` and `Hosts.Tests/RecoveryBundleTests`,
with three mutants killed; the 10 000 bound is not held by a test.

> **2026-12.** It is now. `Repository.Tests/RecoveryMetadataTests` restores
> 10 001 files that do not get their owner back and finds every one
> counted and the first 10 000 named. `Hosts.Tests/RecoveryBundleTests`
> finds the bundle's count of names left out past the bound. Four mutants
> were killed.

### 0151 — the catalogue keeps a folder's entries once

Every snapshot holds every file of its set, and the catalogue kept an
entry for each file of each snapshot, so it grew with the snapshots a set
kept as well as with its versions. A folder's tree is an object whose
identity derives from what it holds, so a folder a snapshot left alone is
the tree an earlier one recorded. Schema 17 keeps a folder's entries once,
keyed by its head tree and the name, and a snapshot reaches its own from
its root tree. A path is followed a name at a time, and the folder the
last lookup resolved is remembered for the files asked in it next. The
capture, the projection and the forensic rebuild record a snapshot's
folders together after its row. Forgetting snapshots lets go of every
folder none of the rest reaches, in one transaction, and a retention pass
forgets its deleted snapshots together. At 20 000 versions a set where a
tenth of the files change per snapshot costs 930 B/version, against
2 005, and one where a hundredth do costs 1 428, against 12 590.

What remains is recorded rather than done. A changed folder restates
every entry, and so does each folder above it. What a snapshot is made of
still names every tree of every snapshot, folder access times are never
let go of, and a projection still reads every tree. Folder access times
have since been let go of with the folders
([0153](#0153--a-folders-access-time-goes-with-the-last-snapshot-reaching-it)).

Amendment 1 (2026-12) reads a folder several snapshots hold once in a
rebuild. `Repository/CatalogueProjector` keeps, for the pass, each tree
it projected whole with nothing missing below it, and passes over it in
every later snapshot, counting it held. It trusts only what it
projected itself, so a rebuild run again to fill in records it could
not see still reads them. Held by `Repository.Tests/IncrementalBackupTests`,
with one mutant killed and one that only changes a count surviving.

> **2026-12.** That one is killed now. In
> `Repository.Tests/ProjectedFolderMissingBelowTests`, three snapshots
> hold one folder with a record missing below it. Each reads the folder
> again and counts the record, and none holds it.

### 0152 — the recovery tool keeps every path inside its output

The executor refused a path that was not plain names, that resolved
outside its root, or that passed through a folder that is a link leading
out of it. The recovery tool held each tree name to a copy of the first
check alone, so a link already in the output carried every file under it
to wherever it pointed. The rule now lives in Domain, unchanged, and the
executor and the tool resolve every path through it; the tool holds a name
to the plain-name rule on its own first, since one holding a separator
reads as two once joined. A refused path is noted and failed with what it
would have carried. The tool also spooled each file under a name beside
its destination and opened that name for writing, which followed a link
standing there. It now removes whatever stands at the spool's name and
makes the spool new. A canary holds both to the shared rule.

What remains is recorded rather than done. The path is checked before it
is written and not in one step with it, so an account that can write in
the output while the tool runs can still swap a folder for a link between
the two. A root that is itself a link
has since had what lies below it restored ([0159](#0159--a-restore-into-a-folder-that-is-itself-a-link-restores-what-lies-below-it)).

Amendment 1 closes the same hole in the executor. It opened its spool
by name too, so a link a repository restored at the name a later file
spools under carried that file's content wherever the link led, out of
the restore. A folder there ended the run with no receipt. The executor
now removes whatever stands at the spool's name and makes the spool
new, and a folder there fails that file alone.

Amendment 2 closes a second fixed name. A file moved aside in place was
placed with the run's displaced folder taken as its own root, which the
rule follows through a link. A link a repository restored at
`.fbp-displaced`, leading out, carried the person's own files out of
the output. The displaced path is now resolved under the output's root.
The quarantine folder is still the run's root and is not resolved so;
a repository cannot reach it in the run that quarantines.

Amendment 3 closes the third. A run in place restores whatever a
repository names, a link at `.fbp-quarantine` included, and a later
quarantined run into that output followed the link with its whole
restore. The run's folder is now resolved under the output's root
before anything is written. A link there leading out refuses the run,
and its receipt fails every item it planned, naming the link.

Amendment 4 takes up what Amendment 1 left. An entry a snapshot names
at a file's spool name was restored, then removed when the file
spooled, and still counted restored. `Domain/RestorePaths` now gives a
spool's name from the file's alone, the plan names such an entry as a
conflict, the executor fails it and the recovery tool refuses it.

### 0153 — a folder's access time goes with the last snapshot reaching it

The catalogue keeps the access time each folder's tree states, so a
capture can give a folder that was only read its prior tree. Forgetting
snapshots let go of every folder none of the rest reached, but never of
those access times, so a set that keeps a bounded number of snapshots
kept a time for every folder tree any of them ever had. Forgetting now
lets go of every time whose folder none of the rest reaches, in the same
transaction. Once the unreached folders are gone, the entries left say
which folders are reached, so no second walk is needed. An empty folder's
time stays while its parent is held. Every writer records a snapshot's
times together after its row and its folders, so forgetting another
snapshot in between cannot let one go.

What remains is recorded rather than done. The size measurement seeds no
access times, and what a snapshot is made of still names every tree of
every snapshot.

### 0154 — the single-file restore knows who captured the snapshot

A Linux ACL that names an account by number is written back only where
this installation captured the snapshot, since anywhere else the number
may be someone else. The executor judges that by the device the snapshot
names. `restore-file` wrote through the same writer but claimed nothing,
so it withheld such an ACL even on the machine that captured it. Given a
snapshot, it already reads the snapshot's manifest, and a command-line
session knows this installation's device, so it now compares the two
and gives the ACL back where they agree. From another installation of
the repository the ACL is withheld, and the line naming what did not
land says why.

What remains is recorded rather than done. Given a manifest alone,
`restore-file` still claims nothing, since a file version names no
device, and the recovery tool, which runs where there is no
installation, withholds such an ACL wherever it runs.

### 0155 — the recovery tool makes a link a link

The recovery tool skipped every symlink with a note, so a tree recovered
from the passphrase alone came back without its links. Since it places
every path by the executor's rule, a link it makes cannot carry a later
write out of the output, so it now makes each link where links can be
made without a privilege, pointing where it pointed. A file or a link
at its name is replaced, and the link gets its own metadata onto it,
never through it. Windows still skips links, as the executor does. The
tool also let any write the output refused end the whole recovery: a
folder at a file's name failed the rename into place, and nothing after
it was restored. The output's own calls are now contained to their
entry, which fails with a note in the platform's words while the rest
continues. A store's fault, an I/O error too, still ends the run.

What remains is recorded rather than done. A fault while a file's
content is written still ends the run, and a hard-link group and a
special file are as before. A hard-link group has since come back as one
file ([0156](#0156--the-recovery-tool-gives-a-hard-link-group-back-as-one-file)),
and a FIFO is made again ([0026](#0026--the-shapes-are-captured-the-posix-traversal-is-handle-relative-and-one-gap-is-left)).

### 0156 — the recovery tool gives a hard-link group back as one file

The executor gives a hard-link group back as one file under each name,
linking a later name to its group's first only where the two agree in
content, length and every attribute but the access time. The recovery
tool restored each name as a file of its own, right in every byte but
no longer one file. The rule lived in the restore project, which the
tool may not reference, and it hashes a manifest's metadata, so it moves
unchanged into the format library, beside the codec. The tool keeps each
group's first name once it lands and links each agreeing later name to
it, replacing a file that stands at that name. A name that does not
agree, or that the output will not link, is restored as a file of its
own with a note, and a linked name is counted as its first name was in
what did not land. A canary holds the executor and the tool to the one
rule.

What remains is recorded rather than done. A special file is still
skipped, and a group is formed within one run only. A FIFO has since
been made again ([0026](#0026--the-shapes-are-captured-the-posix-traversal-is-handle-relative-and-one-gap-is-left)).

### 0157 — a restore in direct mode is refused a destination that nests with one under way

A restore in direct mode holds a folder of parts named by where it lands,
so a second run to the same place is refused. A run to a folder inside
another's destination, or one holding it, held a folder of its own, and
the two wrote the same files. A run now takes its folder under one claim
of every destination's folder, reads where each run under way lands, and
is refused, writing nothing, where one of those folders holds or lies
inside one it lands in. It lets go the folder it made to be judged, and
holds none a run before it left. The judgement is lexical and folds case, as the
circular-capture guard's is. Its record now names every folder it lands
in, each set's root where it restores to where the files were captured,
and it is written before the claim goes, so two runs starting at once see
each other. A run beside another's destination, or into one left
unfinished, goes ahead.

What remains is recorded rather than done. A run in direct mode is still
not judged against the service's runs, and two destinations that only a
link makes nest are judged apart. Two such destinations have
since been judged together ([0160](#0160--a-restore-in-direct-mode-judges-where-it-lands-through-links)).

### 0158 — every destination a restore in direct mode left unfinished is let go at once

`restore-parts --forget <name>` let one destination's parts go, and a
person who would resume none named each. `--forget-all` now lets every
destination's folder go at once, saying what each held and what they
held in all. A folder a run holds is passed over and said, nothing kept
beside the folders is touched, and a folder not all removed is named
while the rest go. `--forget` asked whether a run held its folder and
then removed it, so a run could take the folder between the two. Both
now judge and remove under the claim a run takes its folder under
(ADR-0157), so a run starting meanwhile waits and takes its folder
afresh. No contract change.

What remains is recorded rather than done. Folders are not let go by
age, and the service's parts go one run at a time, by its name. The service's
runs have since gone at once ([0162](#0162--every-restore-run-the-service-left-unfinished-is-let-go-at-once)).
Folders have since gone by age on request ([0165](#0165--restores-left-unfinished-are-let-go-by-age)).

### 0159 — a restore into a folder that is itself a link restores what lies below it

The rule a restore holds each path to followed the root through its link
to fence it, but followed a folder below it only where that folder was
itself a link, and read it otherwise by its spelling through the root's
link. That spelling never lies inside where the link leads, so a restore
into a folder that is a link refused every file below its top level, for
the executor and the recovery tool alike. The rule now follows the root,
and then each folder below it in turn from where the one above really is,
a link's target in the same way, and refuses a path at the first folder
that leads out. The same following is offered for any path.

What remains is recorded rather than done. A folder is held to the root
by its spelling, so a link whose target spells the root in another case
is refused, as before.

As built (2026-12): the fence asks each folder for its own attributes and
reads a link's target only where they say it is a link, where it asked
every folder whether it was a folder, following links, and then read its
target. What it refuses is unchanged, and a dangling link that leads out
is held explicitly in `Domain.Tests/RestorePathsTests`. Under `strace` a
restored file's path lookups fell from 22.4 to 13.3 ([phase-0 §8](phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)).

### 0160 — a restore in direct mode judges where it lands through links

A restore in direct mode was refused where its destination nested with
one under way as written, and two destinations that only a link made nest
were judged apart. One destination spelt through a link and not held two
folders of parts, since each spelling names its own, so two runs into it
ran at once. Two folders nest now as written, as before, or once each is
followed through its links (ADR-0159), each followed as the run is
judged. A folder inside a destination as written is still refused where
a link leads it elsewhere. The refusal names both folders as typed.

What remains is recorded rather than done. A run in direct mode is still
not judged against the service's runs, and two spellings of a destination
still keep two folders of parts.

### 0161 — every kept restore receipt is let go at once

A kept restore receipt was let go one run at a time, by its name, from a
state directory or through a paired service. `restore-receipts
--forget-all` now lets every run's receipt go at once, reading only a file
a run's receipt is kept in, so a half-written receipt, the peers' and
anything else beside them stay. Through a paired service it asks for every
receipt the service keeps and lets each go by its run's name, so the
contract is unchanged. Each is said, a receipt not let go is named while
the rest go, and a run named beside it is refused before anything is
asked.

What remains is recorded rather than done. Receipts are not let go by age,
and the console still lets one go at a time. The console has since let every
one go at once ([0163](#0163--the-console-lets-every-restore-left-unfinished-and-every-kept-receipt-go-at-once)). Receipts have since gone by age on
request ([0164](#0164--kept-restore-receipts-are-let-go-by-age)).

### 0162 — every restore run the service left unfinished is let go at once

A run the service left unfinished, and the parts of the files it was cut
short in, were let go one at a time with `restore-resume <run> --forget`.
`restore-resume --forget-all` now asks the service for every run it left
unfinished and lets each go by its name, so the contract is unchanged and
no passphrase is asked. Each is said in the single let-go's words and how
many in all; one the service will not let go, say one under way again, is
named with its words while the rest go, and the command fails after.
Beside a run, `--forget` or `--plan` it is refused, and in direct mode it
is refused as every verb naming a run is.

What remains is recorded rather than done. Runs are not let go by age,
and the console still lets one go at a time. The console has since let every
one go at once ([0163](#0163--the-console-lets-every-restore-left-unfinished-and-every-kept-receipt-go-at-once)).
Runs have since gone by age on request ([0165](#0165--restores-left-unfinished-are-let-go-by-age)).

### 0163 — the console lets every restore left unfinished, and every kept receipt, go at once

The console let each run left unfinished go beside it on the snapshots page,
and each receipt kept beside it in the Maintenance view, one confirmation at a
time; the view shows only the newest fifty receipts, so the rest waited for
those to go. Where more than one is left or kept, each card now offers to let
them all go. Once a person confirms, the console asks the service for every
one afresh, receipts with no limit, and lets each go by its name, as one at a
time is, so the contract is unchanged and no passphrase is asked. Where every
one went the dialog says how many; one the service will not let go is named
in the dialog with its words, with how many of how many went, while the rest
go; and where none was left by then it says so.

What remains is recorded rather than done. Nothing is let go by age, and the
console lets one go or every one, not a selection. It has since let go by age
([0169](#0169--the-console-lets-go-by-age-what-began-or-ended-longer-ago)).

### 0164 — kept restore receipts are let go by age

A state directory's receipts, and those a paired service keeps, were let go
one run at a time or every one at once. `restore-receipts --forget-all
--older-than-days <days>` now lets go only the receipts of runs that ended
more than that many days ago, says each and how many, and how many stay.
From the folder each is removed by its run's name; through the service every
receipt is listed with no limit and each older one let go by its run's name,
so the contract is unchanged. A receipt that does not read says nothing of
when its run ended, and its file's age is not taken for it: it stays, and is
named. Without `--forget-all`, or below one day, the days are refused before
anything is removed or the service dialled.

What remains is recorded rather than done. Nothing expires on its own, as
ADR-0139 decided; the console does not go by age, though it has since
([0169](#0169--the-console-lets-go-by-age-what-began-or-ended-longer-ago)); and runs left unfinished
and direct mode's parts still go one by one or every one at once. They have
since gone by age too ([0165](#0165--restores-left-unfinished-are-let-go-by-age)).

### 0165 — restores left unfinished are let go by age

The runs the service left unfinished, and the destinations direct mode left
unfinished, went one by one or every one at once. `restore-resume` and
`restore-parts` with `--forget-all --older-than-days <days>` now let go only
those that began more than that many days ago, each by its name, and say how
many stay. The service lists when each run began, so the contract is
unchanged, and the parts of a run that stays stay with it. Direct mode's
destinations are judged under the one claim every destination is let go
under, a destination with a run under way is passed over as before, and one
whose record says nothing of when its run began stays and is named: when its
folder was last written is not that. All three verbs judge by one cutoff,
`OlderThanDays`, so the same days mean the same age to each.

What remains is recorded rather than done. Nothing expires on its own, and
the console does not go by age. It has since, for the service's runs
([0169](#0169--the-console-lets-go-by-age-what-began-or-ended-longer-ago)).

### 0166 — a format-3 data record is read without its blob's envelope

A record read by the location the catalogue holds paid one envelope read per
blob for its framing, folded into a coalesced run only where the first record
sat within the bridge — so a sparse restore, one small record out of a large
blob, cost two reads a blob. A format-3 data record carries its own nonce and
its own sealed key, so it is now read as format 3 frames it, one read, and
the envelope is never fetched. A format-2 record read so fails closed at its
share, and the blob is then framed from its envelope and the record re-read
from the bytes already in hand, at the two reads it cost before and with no
fall back to the footer. Nothing an envelope proved is given up: the open
authenticated nothing of it, and a record's additional data binds the
repository, version, type and id however its blob was framed.

What remains is recorded rather than done. A metadata blob is still framed
from its envelope, since its records' keys need its key generation — since
read without it where the catalogue recorded that generation
([0167](#0167--a-format-3-metadata-record-is-read-without-its-blobs-envelope));
another copy's blob still is too; and the plan's read figure still counts each
blob's envelope, so a sparse read now reads less than its plan says.

### 0167 — a format-3 metadata record is read without its blob's envelope

A format-3 metadata record carries its own nonce and is keyed by its type and
id under the metadata class key, so the one thing its blob's envelope adds is
the key generation that class key is derived at. The catalogue records it for
every blob a backup sealed and every blob a forensic rebuild read, so a
location now carries it, and none for a placeholder row, whose zero nobody
recorded. A metadata record is read at that generation as format 3 frames it,
one read, by a write-only holder as well as a reader with a grant. A record of
format 2, or one the recorded generation does not open, fails closed at its
tag, and is framed from its envelope from the bytes already in hand, at the
two reads it cost before and with no fall back to the footer.

What remains is recorded rather than done. A catalogue rebuilt from the index
plane knows each metadata blob by a placeholder row, so its reads still frame
each from its envelope; another copy's blob still is; and format-2 blobs cost
what they did. Compaction is not among them: it writes only data blobs.

### 0168 — a prefetch takes a blob's envelope only where the read may want it

A prefetch's first run reached down to offset 0 for every unframed blob whose
first wanted record lay within the bridge, so a format-3 blob, whose records
need no envelope since 0166 and 0167, still fetched everything below the
first record wanted — up to 1 MiB a blob. The run now reaches down only where
the read may want the envelope. Nothing before an envelope tells a format-2
blob from a format-3 one, so the reader goes by what the envelopes it has
framed show: it folds as before until one shows format 3, and again for good
once one shows something older. A format-2 repository reads exactly what it
did, which `Repository.Tests/RestoreBreadthTests` still measures; one holding
both formats pays one read more, once, for its first format-2 blob met
unfolded.

What remains is recorded rather than done. The repository's descriptor would
settle the question before any envelope is framed, but a restoring reader is
not handed it, so the first prefetch of a format-3 repository still folds.

### 0169 — the console lets go by age what began or ended longer ago

The command line let the service's runs and receipts go by age, and the
console let them go one at a time or every one at once. The two dialogs that
let every one go now take optional days. Left empty, every one goes as before.
Given, only the runs begun, or the receipts of runs that ended, longer ago
than that go, judged by the rule `--older-than-days` applies against the
listing the service already gives. How many stay is said in the command
line's words, a receipt that does not say when its run ended stays and is
named, and days below one or not whole are refused before anything is asked
to go, leaving the dialog open.

What remains is recorded rather than done. Direct mode's parts are the
command line's, nothing expires on its own, and the console lets one go,
every one, or every one older than the days, not a selection (Amendment
1's, below).

Amendment 1 (2026-12) lets a person choose. Each dialog lists what it
would let go, ticked: every run left unfinished, and every receipt the
card shows. One unticked is not asked to go, and is counted after those
the days keep; one the dialog did not list goes as before. Held by
`Web.DomTests/RestoreUnfinishedDomTests` and
`Web.DomTests/RestoreReceiptsDomTests`, with six mutants killed.


### 0170 — a restore plan judges names by the target's naming rules

A snapshot keeps its names as the source wrote them, and every restore
test planned on the platform that captured. Only the executor judged a
name, by the rule every target shares, and only at execution. On Windows,
a name such as `notes.` was normalised to `notes` inside the restore root
and written there.

`RestorePaths.IsWindowsName` now states which names Windows keeps:

- none that is a device's name, with or without an extension;
- none holding a refused character or a control character;
- none ending in a space or a period;
- none longer than 255 UTF-16 units.

The target profile says whether it names by those rules, as it says
whether it is case-sensitive, and the local profile sets it on Windows.
The plan then names, as a conflict, each item whose own name the executor
would refuse on any target. Under Windows' rules it also names each one
Windows would not keep. A restore that runs on Windows refuses such a name
rather than writing it under another, for the executor and the recovery
tool alike.

What remains is recorded rather than done:

- a refused name is not restored under a mapped one;
- a POSIX volume's own component limit is not judged, until Amendment
  1 for Linux (and since Amendment 9 a volume that counts a name in UTF-16
  units is held to 255 of them, and since Amendment 13 macOS's volumes
  are);
- the flag follows the platform, not the volume a destination lies on
  (since Amendment 5 it is read from the volume, where the volume says).

Amendment 1 judges a Linux target's limit. Windows counts a name in
UTF-16 units and Linux in bytes, so a Windows name can be one Linux
does not hold. The target profile states the bytes it holds in a name,
255 for the local profile on Linux and nothing on macOS, and the plan
names a name longer than that. At execution such a file still fails
alone, named, as Linux refuses it.

Amendment 2 judges a collision by how the target folds names. The plan
had folded every path to its composed form and lower case on any
case-insensitive target, the catalogue's fold. Windows keeps a name's
composed and decomposed forms apart, so a snapshot holding both planned
on Windows with a collision that did not exist. The target profile now
states whether it ignores normalisation, as the local profile does on
macOS, and the plan folds case as the executor compares it and
normalisation only where the target ignores it.

Amendment 3 keeps a run from moving aside what it restored itself. A
volume can take two names for one where its platform does not, and a
plan's collision does not stop a run, so the second of two such names
found the first standing where it lands. Under the default it moved the
first into the displaced store, and the receipt said both were restored.
The run now keeps each name it lands, by its composed form compared
without case. A file or link landing on an occupied name that a landed
name folds onto, which its folder does not list under its own name,
fails, naming the first. Under rename it lands beside the first. The
plan still judges by the platform, and the recovery tool still replaces
what stands at a name.

Amendment 4 holds the recovery tool to the same rule. `NamesLanded`
moved, unchanged, into Domain, with a call that asks the disk whether
anything stands at a destination and whether its folder lists it, and
the executor asks through it. The tool keeps each name it writes, and
refuses the second of two names its output takes for one, naming the
first, rather than replacing it.

Amendment 5 has the plan read the volume. VolumeNaming answers, without
writing, whether a folder's volume distinguishes case and whether it
takes a name's two forms for one: pathconf on macOS, the folder's case
flag on Windows, and on Linux the filesystem's kind and the casefold
flag. The target is taken as the volumes of every folder a restore
writes to take names, and the command line's and the service's plans
for a run plan again where those differ from the platform. The run is
unchanged.

Amendment 6 has the volume say whether it names files by Windows'
rules. Windows' volumes do, and on Linux a FAT or exFAT drive does: its
driver refuses the characters Windows refuses and strips a trailing
period. A share does not, since Linux's client maps those characters by
default. The target names by Windows' rules where any volume written to
does, or where the platform does, and the plans for a run plan again
where that differs. The run is unchanged, so where a snapshot holds a
name with a trailing period and the same name without one, a run to a
FAT drive on Linux still takes the second for a file that stood there.

Amendment 7 closes that. A run keeps each name it lands with each
component's trailing periods taken off too, as such a drive takes them
off, and the folder's listing still decides whether the two are one. On
a FAT drive the second of the two names fails naming the first, and the
recovery tool refuses it alike. Two folders a volume takes for one are
still not judged: a file landing in the second is listed under its own
name inside the first.

Amendment 8 judges them. The listing is asked of every name the path
gives on the way to the destination, each folder's as well as the
file's own, and no folder above those. A file landing in a folder the
volume took for another the run landed into fails naming the first, and
the recovery tool refuses it alike.

Amendment 9 judges a name's length as the volume counts it. An exFAT or
NTFS volume on Linux holds 255 UTF-16 units whatever the bytes, as
Windows' volumes do, so the plan holds a name to the byte limit only
where some volume written to counts bytes, and to 255 units where some
counts units and Windows' rules, which hold a name to as many, are not
in force.

As built (2026-12): `NamesLanded` asks whether anything stands at a
destination only where the run landed a name the path folds onto, the
only case its answer decides; it asked for every file, three questions
each. It takes the question as a function, the platform's by default, so
`Domain.Tests/NamesLandedTests` counts it: a destination no landed name
folds onto, and a landed name's own, are not asked, and one a name folds
onto is asked once.

Amendment 10 (2026-12): nothing judged a path's length. The plan held an
item's own path to a limit the local profile never stated, and the path a
run writes under is the output's, the run's quarantine folder's and a
file's spool's as well. `Restore/RestorePathLengths` states the longest
path Linux and macOS open, 4 095 and 1 023 bytes, and the local profile
takes it. A test writes a file at exactly that many bytes and is refused
one a byte longer, on each. macOS counts a path with its links followed,
which the first CI run found when its temporary folder, under the `/var`
link, refused a path of 1 023 bytes as written; Linux counts one as
written, and the plan counts as each does. Once the plan knows where the run lands, each
item is held by its whole path there, a file by the longer of its own and
its spool's, and the quarantine folder counted by the run id's fixed
sixteen characters (`RestoreExecutionOptions.RunIdLength`, now made in
one place). The service and the command line each add what it names to the
plan's conflicts. Held by `Repository.Tests/EndToEnd/RestorePathLengthTests`,
`Hosts.Tests/RestoreHonestyServiceTests` and
`Cli.Tests/RestorePlanCommandTests`, with seven mutants killed. The paths a
run makes beside the output, for a file moved aside or a copy kept beside,
are not judged, nor is a path on Windows.

Amendment 11 (2026-12) judges the paths a run makes beside the output.
Where something already stands where an item lands, in place or on a
resume, the plan judges the path it is moved aside to under preserve,
`<output>/.fbp-displaced/<run id>/<item path>`, or the dated name a copy
kept beside it takes under rename, its stem cut as the executor cuts it.
Held by `Repository.Tests/RestorePathLengthTests`,
`Hosts.Tests/RestoreHonestyServiceTests` and
`Cli.Tests/RestorePlanCommandTests`, with six mutants killed. A copy's
later names, `-2` to `-100`, are not judged (Amendment 12's, below).

Amendment 12 (2026-12) judges a copy kept beside under the name the run
would take. `RestoreExecutor.FreeBesideName` finds the first of the dated
name and `-2` to `-100` that nothing stands at, for the run and the plan
alike. Held by `Repository.Tests/RestorePathLengthTests`, with two
mutants killed.

Amendment 13 (2026-12) states macOS's name limit, read from the platform.
A test writes names of every shape into the volume it runs on and asks
that the local target pass each the volume holds and name each it
refuses (`Repository.Tests/EndToEnd/RestoreNameLimitTests`). Pushed red,
CI's macOS runner found its volume holds 255 UTF-16 units as the name is
given. `Domain/VolumeNaming` now says a macOS volume counts units, the
local profile states 255 units there, and `Restore/RestoreExecutor` cuts
a copy's stem to a unit limit as to a byte limit, which a target stating
units alone had not done. Two mutants killed. A name HFS+ stores
decomposed is still judged as given.

### 0171 — a destination that refuses a delete keeps what it reaches, and the sync goes on

Retention at a destination is the convergence's drop half, phase by
phase, snapshots first and blobs last. A store that refused a delete
threw, so a bucket under object lock, an immutability policy or a
credential without the right to delete failed the sync on every pass
once retention asked for anything. A delete answered "not found" was
believed, and the blobs a still-listed snapshot reaches were deleted
under it.

The convergence now counts a delete the destination did not carry out
as refused:

- an `IOException` that is not a store-unavailable one, which is how the
  S3 and Azure Blob providers answer a 403 or a 409;
- an `UnauthorizedAccessException`, from a local path that may not be
  written;
- a "not found" for an object the pass just listed.

The rest of that phase runs, and no deeper phase is dropped that pass,
since the convergence carries no keys to say what the refused object
reaches. Fan-out raises one notice per destination and set with the
count, and the first pass that refuses nothing resolves it. A store that
is busy or unreachable still fails the pass.

What remains is recorded rather than done:

- an Azure Blob account that keeps versions or soft-deletes keeps what its
  deletes hid, and nothing says so (since Amendment 4 an account under soft
  delete is told apart, counted and logged, with no notice; one that keeps
  versions still gives no sign);
- a direct-ship sink reports a delete done when any one destination did.
  [Amendment 3](adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-3-2026-10--the-sinks-delete-is-not-done-where-a-destination-refused-it)
  holds that as it stands: a destination that refuses fails the delete, and
  what it refused stays listed for the next pass (`Hosts.Tests/DirectShipTests`).

Amendment 1 says it in bytes. A refused object is asked for its
length, which a store that refuses a delete still gives, and the notice
states what the refusals hold. The staging sweep counts what it
deferred, in objects and bytes, on its report's "swept:" line. What a
refused object reaches, held back with it, is not sized.

Amendment 2 says what a bucket that keeps versions kept. Such a bucket,
as one under object lock is, answers a delete with a delete marker and
keeps the bytes. The delete's result now carries the bytes a store kept,
the S3 provider reads them from the marker's answer, and the convergence
counts the delete as retained, holding nothing back for it. Fan-out
raises a notice with the figure, which a pass whose deletes keep none
resolves.

[Amendment 4](adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-4-2026-10--a-delete-an-account-keeps-under-soft-delete-is-counted-and-noticed-nowhere)
tells an Azure Blob account's soft delete apart. The provider reads it
from the delete's own answer. The convergence counts it as soft-deleted,
sized from its own listing, and logs the figure. No notice is raised,
because the account releases the space by itself. An account with
versioning on gives no sign on the delete and is not told apart.

Amendment 5 (2026-12) sizes what a refusal holds back. The pass used
to stop listing at the first phase it held back. It now walks those
phases with the same listings and filters a pass that refused nothing
uses, and counts what it would have deleted, at the destination's
listed length (`ConvergeOutcome.HeldBack`, `HeldBackBytes`). Event 3007
carries the figures, and the notice states them in place of "on top
of that figure". The figure is everything the policy released beneath
the refusal, since the convergence carries no keys to tell what the
refused objects reach. Held by `Replication.Tests/ConvergeRefusalTests`
and `Hosts.Tests/ObjectStoreDestinationTests`, with four mutants
killed.

[Amendment 6](adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-6-2026-12--the-staging-sweep-sizes-what-it-holds-behind-a-standing-snapshot)
(2026-12) does the same at the staging sweep. The blobs it holds behind a
snapshot whose delete did not happen are sized from the look the sweep
already takes before each delete, so they cost no request
(`SweepOutcome.HeldForStanding`, `HeldForStandingBytes`). The "swept:" line
and the finding state them. The sweep reads the standing snapshots'
closure, so the figure is what they reach. Held by
`Retention.Tests/SweepFailureTests`, with eight mutants killed.

### 0172 — a blob that goes while a restore reads it is one the store no longer holds

The prior-art review's T-4 asked for compaction run while a restore
reads. That held already: a restore resolves each record through the
live catalogue when it reads it, and a compaction publishes the move
before the drained blob can go.

What a reader keeps for the run is about blobs: where each is, how it
is framed, and its footer. The collector's sweep and the staging trim
do not wait for a restore, so a blob could go after the reader learned
those things. The next read of it failed as damage fails:

- at format 2, and under a reader that loaded every footer, as a
  `BlobFormatException` that nothing caught, so the run ended with no
  receipt, even where another copy held the blob;
- at later formats, as a blob the reader then filed as damaged.

A read that fails that way now asks the store. A blob it no longer
holds is forgotten, and its records are read from another copy, with
the own store passed over as not holding it, or they fail and the run
goes on. A blob it still holds is damage, as before.

What remains is recorded rather than done:

- the collector is not held off a restore, so a snapshot swept while it
  is restored loses the files whose blobs went (taken up for the set's
  own pass by Amendment 3);
- such a failure read as a format violation, not "not held", until
  Amendment 2.

Amendment 1 asks a copy the same question. A destination's own
retention can drop a blob while the run reads around to it, and that
copy was passed over as damaged, a finding on its ledger, or, through a
footer the reader already held, the read threw and ended the run. Now
the copy's store is asked, and a blob it no longer holds is not held
there.

Amendment 2 names the failure. With no copy to read it from, a record
whose blob the store does not hold fails as not held, and the receipt
says "NotHeld" where it said "FormatViolation", the words a blob that
will not frame earns. That covers a blob gone before the run began as
well. A record nothing places is still a format violation, and a blob
the store still holds that will not frame is still damage. A reader
that loaded every footer, reading around, had filed the own store as
damaged for such a blob. No caller in the product builds that reader
with copies, and it now passes the own store over as not held.

Amendment 3 holds the collector off a restore. The service already kept
which restore runs are under way; it now says whether one of a given set
is, and a retention apply or a person's deletion of that set holds every
blob while one is, as it does beside a backup, and says so on a line of
its own. Snapshots still expire. A sync's convergence at the
destinations, and a restore run in direct mode, are not held for yet.

Amendment 4 holds the sync too. While a restore of the set is under
way, a sync drops no blob at a destination; snapshots still go. The
hold is folded into the keep fingerprint the reconciliation gate
compares, so the first sync after the restore, with nothing published
since, does not find the pair level and skip, and drops what was held.
A restore run in direct mode is still not held for.

Amendment 5 holds a peer. A granted run, a retention apply or a person's
deletion, instructs no peer while a restore of the set is under way, and
says so; the next granted run converges it. The peer is held whole,
since its instruction is a keep-set it converges to.

Amendment 6 holds for a restore in direct mode. While it runs, the
command line holds a marker of the repository it restores, an open
handle with no sharing, in its state directory. Where it named none, it
holds one in the installation's too, if that exists. The service asks
for a marker of the set's repository in its own state directory wherever
it asks for a run of its own. A marker no process holds says nothing and
is cleared. A restore that cannot hold one goes ahead and warns. A
service on a state directory of its own naming is held only by a command
line that names it too.

Amendment 7 has such a service look in the installation's state
directory too, found as every path-less process finds it and never made,
where a restore that named none holds its marker. One it may not read,
as an unprivileged service beside a machine-wide installation may not,
is passed over rather than failing the pass.

### 0173 — a file's spool is named within any limit its own name meets

Both writers write a file whole beside its destination and rename it
into place. The executor named that spool by adding `.fbp-restore-tmp`
to the file's name, and the recovery tool `.fbp-recover-tmp`, sixteen
characters more. A volume holds 255 bytes in one name on the common
Linux filesystems, and 255 UTF-16 units on NTFS, so a file whose name
was within sixteen of that failed though its target held its name.
From Linux to Linux, a file named with 250 bytes could not be restored.

Each spool is now named by one rule in `Domain/RestorePaths`: the
writer's prefix, sixteen hex digits of a hash of the file's name, and
`.tmp`, 33 characters in all. A file has the same spool on every run,
so one a killed run left is written over by the next.

What remains is recorded rather than done:

- a copy written beside under rename adds 22 characters, so a name
  that close to its limit still fails there, named (taken up by
  Amendment 2);
- a POSIX target's byte limit is still not judged in the plan (taken up
  for Linux by [ADR-0170 Amendment 1](adr/0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md#amendment-1-2026-10--a-name-longer-than-a-linux-target-holds)).

Amendment 1 brings the command line's `restore-file` to the same rule.
It had opened its output with a create that truncates before a byte
was verified, and deleted it when the restore failed, so a restore that
failed on damage destroyed whatever stood at the output. It now writes
into a spool beside the output and moves it there once verified, and a
link at the output is replaced rather than written through.

Amendment 3 takes up what Amendment 1 left. The engine assembled
`restore-file`'s file in a spool of its own in the temporary folder
and copied it across, so the file was written twice and the folder
needed room for a dense file's whole length. The engine now assembles
a file where it is to stay, and `restore-file` has it assemble into
the spool beside its output. No product path assembles in the
temporary folder now.

Amendment 2 names a copy written beside under rename within the
target's limit. Where the target states one, on Linux in bytes and on
Windows by its rules, the copy keeps as much of the file's stem as
fits, cut where a whole character ends, and a resume finds it by the
same cut. A macOS target states none, so its copies are named in full.

### 0174 — a file's alternate streams

Capture has kept each named stream of a file on Windows since phase 1,
and the restore review's RR-6 found that no restore wrote one back. The
review's honesty half made the plan say so and the receipt report such
a file degraded, with `SupportsAlternateStreams` false everywhere. So a
file downloaded on Windows came back without the stream naming where it
came from, and a restore of a tree of them was Partial.

The executor now writes each stream back onto the file where the target
keeps them, which a local target does on Windows. Each is read and
proved like a segment, read ahead with the segments, and read around a
damaged copy. Streams go on after the content and before the times,
since writing one moves the file's modification time. A stream already
standing as captured is left and read from nowhere, so a resume writes
only what a run cut short did not.

A stream's name is read from the manifest and becomes part of a path,
`file:name`, which Windows resolves before it opens it. A name holding
a separator, a colon or a NUL, or ending in a space or a period, could
name another file or the file itself, and is never written. A stream
that does not land is named in the item's detail, and the file is
degraded.

What remains is recorded rather than done:

- the recovery tool and the CLI's `restore-file` write no streams, and
  list them as not applied (the recovery tool taken up by Amendment 1,
  `restore-file` by Amendment 2);
- a stream's name is judged at execution, not in the plan, whose items
  carry no stream names (taken up by Amendment 3);
- extended attributes on Windows are still not kept as streams (taken up
  by [0177](#0177--extended-attributes-as-streams)).

Amendment 1 brings the recovery tool to the same rule. Once a file's
content has landed and verified, it writes each stream onto the file
before the times, judging the name first. One that does not land gets a
note naming it and why, and is counted not applied, and the file still
restores. Off Windows the tool asks for no stream, as before (since
[0179](#0179--streams-as-attributes)'s Amendment 1, on Linux and macOS it
keeps them as attributes instead).

Amendment 2 brings `restore-file` to the same rule. The recovery tool's
stream writes become one helper in `Domain/AlternateStreams`, which
judges each name, writes what the caller reads and says why each stream
that did not land did not; `restore-file` calls it once the file has
landed and before the times, and says each in its output. The executor
keeps its own write, which also leaves a stream already standing for a
resume.

Amendment 3 has the plan name a file whose stream has a name no stream
may be written under. Each item's facts count such streams by the
executor's own rule, and on a target that writes streams the plan
declares those files on a line of their own: the stream will not be
written, and the file will be restored degraded.

### 0175 — Windows attribute bits

Capture records each entry's Windows attribute bits, and no restore wrote
any back, so a read-only or hidden file came back writable and visible and
every restore on Windows listed the bits. The writer every way of
restoring shares now writes read-only, hidden, system, archive and
not-content-indexed back as captured, on Windows alone and as the last
write, since a read-only file refuses its own streams. A bit no restore
sets, as compressed or encrypted, is named, and leaves the attributes not
applied. A read-only file an earlier restore wrote would refuse to be
replaced, so the three writers move a verified file over one through a
call that clears its read-only bit first.

What remains is recorded rather than done:

- compression and encryption are named, not set (compression taken up by
  Amendment 2);
- the plan cannot say beforehand which files carry a bit no restore sets
  (taken up by Amendment 1).

Amendment 1 has the plan name such a bit. Each item's facts now carry its
captured bits, and on a target that writes bits the plan declares, on a
line of its own, the items captured with a bit no restore sets, naming
each such bit, while the rest of their bits still land.

Amendment 2 gives a file and a folder their compression back. NTFS sets
it through a call of its own, which `Domain/FileCompression` makes only
where an entry stands otherwise than captured. The writer makes it
before the times, since it rewrites a file's clusters, compressing where
the entry was compressed and expanding where it was not, as a file made
in a compressed folder starts compressed. A volume that refuses it is
named in the receipt. On a target that keeps compression the plan no
longer names the compressed bit. Encryption is still named and not set.

### 0176 — Windows security descriptors

Capture records each entry's Windows security descriptor, owner, group and
DACL, and no restore wrote any back, so a file kept private came back as
open as its new folder and every restore on Windows listed the descriptor.
The writer every way of restoring shares now writes it back as captured,
in one call with the DACL's protection said outright, on Windows alone,
after the streams and times, since its DACL may take from the restoring
account the access they need, and before the attribute bits, since writing
a descriptor sets the archive bit. It does so only where the machine knows every
account the descriptor names: a local account's SID names nobody on
another machine, or on the same one rebuilt, so a descriptor naming one is
not written, the file keeps its folder's access, and the SID is named.
Where the account may not give the owner, the DACL lands alone. The plan
predicts by the same rule, from the SIDs each item's facts carry, and
declares on a line of its own the items whose descriptor names an account
the machine does not know.

What remains is recorded rather than done:

- SeRestorePrivilege is not enabled, so an owner the account is not lands
  only where its token already has it enabled (taken up by Amendment 1);
- the SACL is not captured (taken up by Amendment 3);
- a SID the machine does not know is not mapped to one it does;
- architecture 06 §3's refusal, where a descriptor not written leaves a
  file more open than it was, is still not made (taken up by
  [0178](#0178--opened-wider) and its Amendment 1);
- the plan does not predict a refused owner (taken up by Amendment 2);
- the DACL's mark that its inherited entries came by automatic
  inheritance is not kept, as the call it is written with does not keep it.

Amendment 1 has an account that holds SeRestorePrivilege give a file an
owner it is not. The target says whether the account holds it, and a
descriptor write refused without it is made again with it enabled, in a
copy of the process's token that the calling thread alone runs under and
that is dropped once the call returns. The process's own token is left as
it was, since a privilege enabled there would let every open made with
backup intent write past what it opens. An account that does not hold
the privilege still lands the DACL alone.

Amendment 2 has the plan predict that refusal. Each item's facts carry
the owner its descriptor names, and the target says which owners its
account may give without the privilege: its own SID, and each group its
token marks as one it may own by. Where the account does not hold the
privilege, the plan declares on a line of its own the items whose owner
it may not give; their access control lists still land.

Amendment 3 captures and writes back a descriptor's audit list, its SACL,
which reading and writing need SeSecurityPrivilege for. Where the
capturing account holds it, the local source asks for the audit list with
the rest, with the privilege enabled for that read alone; an empty one is
none. Where the restoring account holds it, the writer puts the audit list
in the same call, with the privilege enabled for that call alone, both
privileges in one copy of the token where the owner needs the restore
privilege too. Where it does not, the owner, group and DACL land and the
audit list is named. The accounts an audit list audits are held apart
from the rest: an audit grants nothing, so one the machine does not know
holds back the audit list alone. The plan declares each case on a line
of its own, from the audited accounts each item's facts now carry.

### 0177 — extended attributes as streams

Capture records a file's extended attributes on Linux and macOS, and a
restore writes them back where the target writes attributes of its own,
which Windows does not. So every file captured with one came back on
Windows listing its attributes as not applied, and the plan declared each:
a macOS file's Finder information and where it came from, and a Linux
file's user tags, were lost there. Architecture 06 §3 has them kept as
streams on Windows, and since [0174](#0174--a-files-alternate-streams) a
restore writes a file's own streams.

The writer every way of restoring shares now writes each of a file's
attributes as the stream of its name, holding its value, where the target
keeps streams and writes no attributes of its own. They go on before the
times, since a stream write moves a file's modification time. Each name
is judged by the rule a captured stream's is before it is joined to the
path, so one holding a colon is named, not written. One the file was also
captured with a stream of is not written over that stream, and is named,
as is the second of two whose names differ only in case, since Windows
matches a stream's name without regard to case. So is a stream the target
refuses.

Linux's security and trusted namespaces and its POSIX ACLs are read by
its kernel alone, and as bytes beside a file on Windows they would do
nothing and read as the file's data. They are not kept and are named,
while the file's other attributes land. The plan counts a file's
attributes applied on such a target, and declares the files that carry
one of these on a line of their own, `kernel-attributes`, judged by what
the target states so a plan for Windows can be made on any host.

What remains is recorded rather than done:

- a name no stream may have is found at the write, not in the plan,
  whose facts carry each item's attribute kinds and not their names
  (taken up by Amendment 1);
- a stream captured from Windows is not turned back into an attribute on
  Linux or macOS (taken up by [0179](#0179--streams-as-attributes));
- a folder's attributes are not kept, as a restore writes no folder's
  streams (taken up by Amendment 2).

Amendment 1 has the plan name such a file. The writer's judgement of
each name, the stream an attribute is kept as or why it is not, moved to
`Domain/MetadataRules`, and the writer writes what it says. Each item's
facts count the attributes it refuses for their names, the kernel's
apart, and on a target that keeps attributes as streams the plan
declares those files on a line of their own, `attribute-stream-names`,
while their other attributes still count applied.

Amendment 2 keeps a folder's attributes as its streams. NTFS keeps named
streams on a folder as on a file, so the rule that keeps a file's now
keeps a folder's, written onto the folder the restore makes when its own
metadata goes on, before its times. The plan counts them applied, and
declares a folder's kernel attributes and refused names on the lines a
file's are; its facts now count a folder's refused names too.

### 0178 — opened wider

A restore on Windows writes a file's captured security descriptor back
only where the machine knows every account it names, so on another
machine, or the same one rebuilt, a file usually takes the access of the
folder it lands in. The plan said the descriptor would not be applied,
and nothing about what the file would be open to instead. Architecture
06 §3 reserves the restore's refusal for a file that lands where the
default would give more than its own did, which needs the plan to know
which files those are.

The descriptor reader now reads each DACL entry that allows or denies one
account, with its mask and flags. `Domain/WindowsAccess` reads from those
entries:
- the access a DACL gives each account, generic rights read as a file's;
- what a file made in a folder takes from it, the creator's entries apart;
- which accounts gain.
On Windows it reads that from the nearest folder at or above the
destination that stands. For a file whose descriptor names an account
the machine does not know, the plan holds the folder's access against
its own and names, on a line of its own, the files opened wider, the
folders and the accounts that gain. The service and direct mode pass the
folders their slices already measure for room.

What remains is recorded rather than done:

- the refusal itself, and the acknowledgement that goes past it (taken
  up by Amendment 1);
- a folder's own access, which takes container-inheriting entries
  (taken up by Amendment 4);
- an account that gains through a group it is in, which counts only
  where the group gains;
- a descriptor that does not read, which has no DACL to compare.

Amendment 1 makes the refusal. A run is asked without its plan's facts,
so before it writes anything it reads each file's manifest and holds the
file against its folder as the plan does. It reads them a wave at a
time, so a blob holding many is read once, and reads only files whose
folder says what a file takes, which off Windows none does. A run with
any such file is refused before anything is written, naming the files,
the folders and the accounts that gain, and leaves no run to resume. It
goes on where it acknowledges wider access: `acknowledge_wider_access`
through the service (contract 1.80), `--acknowledge-wider-access` on the
command line, and in direct mode the same. A resume asks again. The plan
counts the files, and the command line's plan fails where it counts any.
The console sent no acknowledgement, so a run it asked with such files
was refused, naming them (taken up by Amendment 2).

Amendment 2 has the console ask. Where a plan counts such files, the
restore wizard says how many, and arms the run only once the person
ticks the acknowledgement, beside the typed word, and alongside the
choice to go on for room where the plan is short of that too. A run, a
kept plan's run, a resume of a run left unfinished and the resume a
result offers each send it, and a resume whose plan could not be made
offers it unasked.

Amendment 3 has a file judged where it lands. What was built read the
folder a slice writes into for every file in it, so a file restored in
place into a folder that stands below that one, with access of its own,
was judged by the root's: one a shared folder would open wider went
unnamed, and one a private folder would not could be refused. Each
item's folder is now its own, resolved under its slice's as the
executor resolves it. What it takes is read from the nearest folder
that stands, through each folder the restore makes, as Windows passes
it down: an entry marked not to propagate stops at the first. The line
and the refusal name the folders the access comes from, each once.

Amendment 4 judges a folder the restore makes. It takes, as its own,
what passes to folders from the folder above, through the folders made
between, and is held against its captured access as a file is. A folder
that stands keeps its own descriptor, so it is not judged. The line
counts such folders apart, a run reads each one's own record and is
refused for it unless acknowledged, and the plan says how many in
`opened_wider_folders` (contract 1.81). The console did not read it,
so a run with only such folders was refused through it (taken up by
Amendment 5).

Amendment 5 has the console read it. The wizard asks for the
acknowledgement where a plan counts such files, such folders or both,
saying how many of each, for every path Amendment 2 covers.

### 0179 — streams as attributes

Capture records a file's alternate streams on Windows, and only Windows
kept them, so a file restored to Linux or macOS came back degraded,
naming its streams. And since [0177](#0177--extended-attributes-as-streams)
keeps a file's attributes as streams on Windows, a macOS file that went
through Windows lost its Finder information on its way back.

On a target that writes extended attributes and keeps no streams, the
executor now writes each of a file's streams as the attribute of its
name, holding its content, read ahead with the file's segments and
before the file's own attributes and permissions. Linux takes a file's
own attributes only in its user namespace, so a stream outside it, such
as Windows' `Zone.Identifier`, is named and not written, and the file is
restored degraded; macOS takes any name. A stream whose name the file's
own captured attribute has is left to that attribute. The plan counts a
file's streams applied on such a target, and declares on a line of its
own the files with a stream Linux keeps no attribute of.

What remains is recorded rather than done:

- the recovery tool and `restore-file` still keep streams only where the
  target keeps streams (taken up by Amendment 1);
- a stream named outside the user namespace is not renamed into it;
- an attribute value too large for the volume is named at the write, not
  predicted (the platform's own ceilings taken up by Amendment 2).

Amendment 1 brings the recovery tool and `restore-file` to the same rule.
The attribute write moves into `Domain/AlternateStreams`, beside the
stream write the two already share, with a call that picks the form the
platform keeps streams in: streams on Windows, attributes on Linux and
macOS, and none where it keeps neither. Both call it once the file has
landed and before its times, and say each stream that did not land as
before. The executor writes its attributes through the same helper; its
stream write stays its own, for the resume. `restore-file`'s own path
meets an attribute only through a snapshot captured on Windows, which
its suite cannot make elsewhere, so the Domain cases hold the form it
calls.

Amendment 2 judges the platform's own ceilings. Linux refuses an
attribute name over 255 bytes and a value over 64 KiB in the system call,
whatever the volume, and macOS a name over 127 bytes; a stream is
captured whole in a segment of 1 MiB by default, so one past Linux's
ceiling is ordinary. The rule now names such a stream, the writers do so
before reading it, and each item's facts carry its longest stream name
and largest stream, so the plan declares such files on a line of their
own. A volume that holds less still refuses at the write.

### 0180 — file flags

Architecture 06's matrix had a file's immutable and system flags, and its
compression and encryption attributes, degraded and reported on Linux and
macOS, and nothing read them, so nothing reported them. Capture now reads
them from the stat it already takes: Linux's `statx` gives the immutable,
append-only, no-dump, compressed and encrypted flags, each read only where
the volume says it reports it, and macOS's stat gives the same and hidden.
No format key keeps them, so the scanner names them among the file's
capture diagnostics, `file-flags: immutable, no-dump`, in one order, and
publication writes those into the manifest as it does the rest. The rule
reads them back.

Setting a flag moves a file's change time and not its modification time,
so an incremental would have passed over it and re-emitted a manifest
naming the old flags, and never named those of a file backed up before
this build. The digest an incremental compares now counts the flags, and
is the metadata's alone where there are none, so no file without flags is
restated; a file whose flags changed gets a new manifest without its
content being read again. The projected and the forensically rebuilt
catalogue record the same digest, and the source comparer judges by it.

What remains is recorded rather than done:

- a restore gives no flag back, as no format key keeps them (since
  Amendment 3 format 6 keeps them, since Amendment 4 a restore gives them
  back where it may, and since Amendment 5 the recovery tool and the
  single-file restore do too);
- the plan and the receipt do not yet name a file whose flags were not
  given back (taken up for the engine's restore by Amendment 1, below);
- a folder's flags are not named, as a tree carries no diagnostics (since
  Amendment 3 format 6 keeps a folder's flags, and since Amendment 4 a plan
  and its receipt name those that do not land).

Amendment 1 has the engine's restore say what it did not give back. Each
item's facts carry the flags its manifest names, and the plan declares the
files and links that carried any on a `file-flags` line of its own on
every target, naming each flag, since no target sets one. The receipt
names them beside each such item, a later hard-link name as its first, and
the item is still restored; the not-applied list, which holds the metadata
map's keys, does not name them. The recovery tool and `restore-file` do
not yet say so.

Amendment 2 has them say so. The recovery tool notes each file, link and
later hard-link name it restores that carried flags, in a note of its own
kind whose reason is the receipt's words, and still counts the item
restored; `restore-file` prints the same words on a line of their own.

Format 6 ([0184](#0184--format-6)) gives the flags a key, metadata key 11, which a
tree's metadata carries too, so a folder's can be kept. Nothing writes it
yet: capture still names a file's flags among its diagnostics, and no
restore gives one back.

Amendment 3 writes it. From format 6 publication moves the flags a scan
names into the entry's metadata, a folder's as well as a file's, and
names them no more; below format 6 they stay named. The digest counts
the flags alike whether key 11 keeps them or a diagnostic names them, so
an upgrade restates no flagged file and the comparer needs no word of the
format. Every reader takes either form, and `inspect-manifest` shows the
key's. A restore still gives no flag back, and the plan and the receipt
say nothing of a folder's.

Amendment 4 gives them back in the engine's restore. Linux sets no-dump,
and immutable and append-only for a process holding
CAP_LINUX_IMMUTABLE, which is read from its effective set, and nothing
on a link; macOS sets its owner's immutable, append-only, no-dump and
hidden flags, a link's through lchflags. A file's and a link's go on in
a pass once every item has landed, so a hard-link group's later names are
made before its file can refuse them, and a folder's last in its own
settle, after its times. A stopped run sets none, so a resume can still
write. Each flag is tried so that one refused leaves the rest, and what
the entry carries afterwards is read back. The plan names only the flags
the target will not set, counting a folder's, whose facts now carry its
tree's, and says where the capability is why; the receipt names only
those that did not land. A file given back immutable cannot be replaced
by a later restore, and the recovery tool and `restore-file` give none
back yet.

Amendment 5 has them give the flags back too, by the same rule. The
recovery tool notes each file and link it lands with flags and sets them
in one pass once the tree has landed, a hard-link group's file once, a
folder's last in its settle, none through a link put in a file's place
and none in a run that stops; each note names only what did not land.
`restore-file` sets the file's flags last and prints a line only for
those that did not land. The words that no restore sets a flag are gone.

Amendment 6 has a plan name a file already in its way that an immutable or
append-only flag keeps where it stands. The platform refuses to move such a
file aside or replace it, so the run fails it. The plan says so first, as a
conflict, in the service's plan and the command line's alike, where the
run's policy would do either, for a file or a link in its place. A run that keeps both is not held, and no
flag is cleared: the owner chose a plan that says so over a restore that
clears a flag a person may have set. `IFileFlags` gains `Read`, and the
check finds what the run meets by the space check's rule. The run still
fails such a file, and an immutable folder in its way is not named.

Amendment 7 makes that so. Moving a file aside was the one step of its
landing outside the run's containment, so a flag that refused it threw
out of the run, which ended with no receipt, under the default policy. A
folder a flag keeps did the same when the run made a name in it. So did an
append-only folder: it took a file's spool, refused the rename into place,
then refused the spool's removal. Each now fails the item it meets, with
the platform's words, and the run goes on to its receipt. A spool its
folder keeps is named on its item, by the executor and the recovery tool
alike, and a run whose own folder cannot be made writes nothing and says
why. The plan still names no folder a flag keeps.

Amendment 8 has the plan name one. Each item makes its first new name in
the nearest folder that stands where it lands, and the plan reads that
folder's flags. An immutable folder takes no new name, so every item whose
first new name it would take fails. An append-only folder takes a new name
but lets none be renamed or removed, so a file landing in it fails, as a
file lands by renaming its spool, and so does whatever the run would move
aside or replace there. Each such folder is named once among the plan's
conflicts, in the service's plan and the command line's alike, with how
many items it fails, whatever the policy, since a copy kept beside lands
by a rename too. A quarantined run afresh is held only by an output that
is immutable.

Amendment 9 brings `restore-file` to the same rule. The command line ended
a verb with an I/O fault's words and nothing else the platform said, and
Linux reports a flag's refusal as an access refusal. So `restore-file`
over a file or into a folder a flag keeps ended with the exception and its
stack, and in an append-only folder the spool's removal threw over the
rename's refusal. Every verb now ends an access refusal as it ends an I/O
fault, and `restore-file` says what the platform refused and names a spool
its folder keeps.

Amendment 10 tidies a refused move aside. The move was one that may not
replace its refuge, which links what stands there and copies it where a
flag refuses the link, then removes it where it stood. The flag refuses
the removal too, so a copy of the person's file stayed under the
displaced folder, with the folders made for it, though the receipt named
nothing displaced; on macOS the copy kept the flag. The move is now a
rename onto a refuge nothing stands at, which a flag refuses whole, and it
takes away the folders it made, deepest first, and a copy it made across
volumes where it can. A file's, a link's and a hard link's later name each
move aside the same way, and each, refused, says it was not moved aside.

### 0181 — Windows links

Architecture 06's matrix has symbolic links preserved on Windows,
privilege permitting, and the local profile there said no link could be
made, so every link was declared skipped and skipped. The restore now
asks once, by making one in the temporary folder, whether this account
may, and makes links where it may: a folder's link where Windows
captured it as one, or, for a link captured elsewhere, where what it
names is a folder the plan makes or one that stands; a file's link
otherwise. A target's forward slashes become Windows' separators. A
link's own metadata is still declared and listed as not applied there.

What remains is recorded rather than done:

- the recovery tool still makes no link on Windows (taken up by Amendment 1, below);
- a link's own times on Windows are not set (taken up by Amendment 2, below);
- a junction comes back as a folder's symbolic link (since ADR-0183
  Amendments 2 and 3 a restore on Windows, and the recovery tool, make it a
  junction again).

Amendment 1 has the recovery tool make links on Windows where the account
may, by the same rule. It walks one tree at a time, so a link captured
elsewhere is a folder's link where it names a folder of its own tree or
one that stands; a folder elsewhere in the snapshot not yet made is not
known to it, and a link naming one is a file's.

Amendment 2 gives a link made on Windows its own modification, access
and creation times back. Each is written through a handle opened on the
link itself, with Windows' flag not to follow it, so a link to a file,
to a folder or to nothing takes its own and what it points at keeps its
own. The executor and the recovery tool write through the same writer.
A link's attribute bits and descriptor are still not written there, and
are declared and listed as before (the bits taken up by Amendment 3).

Amendment 3 gives a link made on Windows its attribute bits back by
ADR-0175's rule, through the same handle, which now reads the link's
own bits too. The bits that make it a link, and a folder's, stay as
making it left them. A bit no restore sets is named, a link's
compressed bit among them, since nothing compresses a link. Its
security descriptor is still written only onto files and folders (taken
up by [ADR-0182](#0182--a-links-descriptor) Amendment 1).

### 0182 — a link's descriptor

Capture read every entry's security descriptor on Windows with
`GetFileSecurityW`, which opens what a link points at. A link's manifest
could carry its target's descriptor, from inside the tree or out of it,
and a link to nothing carried none. Everything else capture reads of a
link there was already the link's own.

A link's descriptor is now read through a handle opened on the reparse
point itself, with `GetKernelObjectSecurity`, which gives the same
self-relative form. The handle asks only the right to read it, and the
audit list's right where SeSecurityPrivilege is enabled for that read
alone. A file's and a folder's descriptor is read as before. The
metadata digest counts the descriptor, so a link whose descriptor now
reads differently gets a new manifest at its next backup.

What remains is recorded rather than done:

- a restore still writes a descriptor only onto files and folders, and a
  link's is declared and listed as not applied (taken up by Amendment 1,
  below).

Amendment 1 writes a link's descriptor back on Windows, with
`SetKernelObjectSecurity` through a handle opened on the link itself.
The handle asks only the rights the write needs, and the privileges a
write runs with are enabled around the open, where those rights are
asked for, as well as around the write. A link is held to a file's rule
and order, refused and named in the same words, and the plan counts it
on the same lines. The line for a file its new folder would open wider
still judges files and folders alone.

### 0183 — reparse points

Windows capture took every entry carrying the reparse-point bit for a
link. The bit marks a symbolic link and a junction, but also a file a
filter keeps, as one deduplicated on a Windows Server volume is. Such
a file was captured as a link with no target and none of its content,
and a restore skipped it. A folder a filter keeps was not descended
into. A file compressed with `compact /exe` was never among them: the
filter it compresses through hides its reparse point.

The tag now decides, read through a handle on the reparse point where
the bit is set. A symbolic link or a mount point is a link, never
followed. Any other is the file or folder its directory bit says, read
through the filter, which gives its content whole. One whose tag cannot
be read is a link, so a folder's link is never walked through.

What remains is recorded rather than done:

- a mount point is still captured as a link, and a junction comes back
  as a folder's symbolic link (since Amendment 1 a junction's form is kept
  from format 6, and since Amendments 2 and 3 a restore on Windows, and the
  recovery tool, make it a junction again);
- a file a cloud provider keeps only as a placeholder is fetched when
  it is read (since ADR-0195 a set may leave such a file to its provider,
  which keeps a new or changed one out of the backup rather than fetch it).

Format 6 ([0184](#0184--format-6)) gives a mount point a key, manifest key
14. Nothing writes it yet, so a junction is still captured as a link.

Amendment 1 writes it. `Filesystem.Local/ReparsePoints` says a link is a
mount point where its tag is a mount point's and its target names a folder
by its drive's path, as a junction's does. The stat carries the tag it
already read to where the target is read, so nothing is opened twice.
Capture names the form in a diagnostic, `link-form: mount-point`, as it
names a file's flags. From format 6 publication keeps it in key 14 and
names it no more; below 6 it stays named. A volume mounted on a folder
names a volume of the machine it was mounted on, so it keeps no form.
`inspect-manifest` shows the form. No restore reads it yet, so a junction
still comes back as a folder's symbolic link.

Amendment 2 reads it. `Domain/MountPoints` calls a link a junction where
key 14 or its diagnostics name it a mount point and it names a drive's
folder, and on Windows makes one: a folder carrying a mount-point reparse
point, set through `FSCTL_SET_REPARSE_POINT` on a handle on the folder.
Where Windows refuses, nothing is left, and the item fails alone in its
words. The executor gives a junction its own metadata as a link's, and
`RestoreTargetProfile` carries whether the target makes junctions and the
calls it makes them through. A target that makes none makes a symbolic
link to the same path, and the plan's `junctions` line and the receipt say
so. The recovery tool still makes a folder's symbolic link, and an account
that may make no link still skips a junction as it skips every link.

Amendment 3 has the recovery tool make one too, by the same rule and
through the same calls, which its caller may stand its own in for. One
refused fails that entry alone with a note in the refusal's words, and
leaves nothing. Off Windows the tool makes a symbolic link to the same
path and notes it, `RecoveryNoteKind.JunctionMadeAsALink`, in the
receipt's words. An account that may make no link still skips a junction
there too.

Amendment 4 lifts that limit for the engine's restore. A junction needs no
privilege, so the executor makes one wherever the target makes junctions.
The planner, which judges links from the catalogue and cannot tell a
junction apart, no longer says every link will be skipped on such a
target; `RestoreMetadata` counts the links it will skip from their facts on
the same `symlinks` line, a link whose facts were not read among them, and
holds a junction made without the permission to the rule a link is. The
recovery tool still skips one, its link permission being the platform's
answer, which no case can stand in for yet.

Amendment 5 takes that up. `Recovery/RecoverySession` makes a junction
wherever a junction maker is to hand, whatever the account may, and skips a
symbolic link where the account may make none, as it skips a junction no
maker can make. Whether the account may can now be given to the tool, so
`Repository.Tests/RecoveryJunctionTests` stands in for an account that may
not on every platform.

### 0184 — format 6

Built as a format, with nothing writing it yet. ADR-0180 read a file's
flags and could only name them, and ADR-0183 read a junction's mount-point
tag and could only capture a link. Each needed a manifest key, and a key a
reader of today has never seen is a format change (FR-MAN-003).

**Two keys.** `Repository.Format/Manifests/FileVersionManifestCodec` reads
and writes metadata key 11, `file_flags`, whose bits are ADR-0180's six
flags, and manifest key 14, `link_form`, whose one value says a link is a
mount point. Each is absent where it would say nothing, so a manifest with
no flags and no mount point is byte for byte format 5's. A reader refuses
a key 11 of 0 or with a reserved bit, and a key 14 that is not 1 or sits
on anything but a link with a target. A tree's metadata is the same map,
so key 11 can keep a folder's flags, which no diagnostic could name. The
digest an incremental compares covers key 11 with the rest of the map.

**Born at 6.** `Domain/FormatLimits` creates and upgrades at 6, and a
format-6 descriptor lists feature 0x0006, so an older reader refuses a
repository created at 6 by name. Format 6's index is format 5's and its
blobs format 3's, stamped 3. The committed `fixture-repository-v6` holds
the read contract, with one file whose manifest keeps the no-dump flag and
one junction whose manifest names it a mount point (NFR-COMP-004).

What remains is recorded rather than done:

- capture writes neither key, so the flags are still named only among a
  file's diagnostics, and a junction is still captured as a link with no
  form; the writers are ADR-0180's and ADR-0183's next records, each
  held to format 6 where publication builds a manifest, which already
  knows the repository's effective version (key 11's is built: ADR-0180
  Amendment 3; key 14's is built: ADR-0183 Amendment 1);
- no restore reads either key (key 11 is read: ADR-0180 Amendments 4
  and 5; key 14 is read by the engine's restore and the recovery tool:
  ADR-0183 Amendments 2 and 3);
- an older build that opens an upgraded repository will report a manifest
  carrying either key as an object it cannot read, ADR-0066's price, once
  a writer keeps one there.

Since [0197](#0197--format-7) a repository is born at format 7, whose
manifests are format 6's, and format 6 remains creatable on request.

### 0185 — online-only files

Built in one slice. A cloud provider can keep a file's content off the
device and fetch it when the file is read. Capture already read such a
file only when it was new or changed, but each one whose fetch did not
come waited out the platform's time-out, about two minutes in a report
from the field, before failing alone.

**Named at the scan.** `Domain/MetadataRules` holds the three Windows
bits that say the content is not on the device: offline, recall on open
and recall on data access. `Filesystem.Local/LocalFileSystemSource` sets
the entry's online-only mark from them. Pinned, unpinned and a reparse
point do not make a file online-only.

**Stopped at the first that does not come.**
`Repository/SnapshotPublication` keeps the first online-only file whose
open or read raised an I/O fault, and why. From then on it opens no
online-only file: each is an error-manifest entry, reason I/O error,
naming that file and the platform's words. A file gone or refused, or a
file on the device, fails alone as before. The next backup finds no prior
version for a file not fetched, so it reads it.

What remains is recorded rather than done:

- a file the run fetched stayed on the device (done: Amendment 2);
- the provider's bits were part of a file's attributes, so a file going
  between online-only and on the device was a metadata change (done:
  Amendment 1);
- the run does not say before it starts how much it must fetch (done: a
  set's status says it, ADR-0192 Amendment 2);
- macOS names no online-only file, and its walk opens each file it
  classifies, which may itself fetch one (done: Amendment 5).

**Amendment 1: the provider's bits are not kept.** `Domain/MetadataRules`
names the five bits a cloud provider keeps on an entry: offline, recall on
open, recall on data access, pinned and unpinned.
`Repository/SnapshotPublication` drops them from a file's and a folder's
metadata before any manifest, tree or digest is made, so a file the
provider fetches or frees, or the person pins, keeps its version, and a
folder keeps its tree. A restore leaves them out of the bits it names as
not given back, which a backup taken before the amendment still carries.
The first backup after it writes a new version, with no fetch, of each
file and folder whose metadata kept one of the bits.

**Amendment 2: a file the run fetched is freed again.** Every source now
answers `FreeAgain`: `Filesystem.Local/LocalFileSystemSource` asks
`Filesystem.Local/WindowsInterop`, which unpins the file through the cloud
files platform unless the person pinned it, and gives the platform's words
for a refusal; Linux and macOS have nothing to free.
`Agent/PacedFileSystemSource` asks the source it paces.
`Repository/SnapshotPublication` asks for a file the scan named online-only,
once its read finished as the scan found it, and logs a refusal without
failing anything. A file changed or replaced while read, one not fetched,
and one not online-only are never asked. The test of a real unpin needs a
provider's folder, which no CI runner has; on Windows, a file no provider
keeps is refused and left as it was.

**Amendment 3: a file not fetched keeps its version before.** A changed
online-only file the run did not fetch was left out of its snapshot, so a
provider away for longer than retention keeps snapshots would have let the
last copy go. `Repository/SnapshotPublication` now puts the prior
snapshot's version in its place, where it is at the file's name, and
records the failure all the same, saying what stands in its place and when
it was last modified. The failure makes the next backup walk the file's
folder, and the version keeps its own modification time, so each backup
asks again and the first the provider answers fetches the file. A file new
to the set, one found only under another name, and a file on the device
that will not read keep nothing. Specification 06 §8 says a failure may
name a path its tree holds.

What remains is recorded rather than done:

- a restore does not say a file is older than its source was; the run's
  failures do;
- a file that moved and changed while not fetched keeps nothing.

**Amendment 4: a scan sees placeholders as they are.** Since Windows 10
1803 the system can show a process a cloud provider's placeholders
disguised, as ordinary files without the attributes the scan reads, and a
scan shown that would name no file online-only and download each new or
changed one. `Filesystem.Local/LocalFileSystemSource` now has
`Filesystem.Local/WindowsInterop` set the process's placeholder mode to
expose them before a scan reads any attribute. The mode is the process's,
so later scans change nothing; before 1803 the call is skipped. The test
sets the disguised view itself and sees a scan undo it; no runner has a
real provider.

**Amendment 5: macOS names an online-only file by its flags.** macOS
keeps a provider's file on the volume dataless, and says so in its flags
alone. `Domain/MetadataRules` makes the dataless flag online-only, and
not a flag a file keeps; `Filesystem.Local/PosixInterop` carries it on the
stat; `Filesystem.Local/LocalFileSystemSource` names such a file without
opening it, and skips the hole probe for any online-only file. The run
then treats it as it treats a Windows one. Nothing is freed on macOS, a
dataless folder is still listed, and the test marks the stat dataless
itself, since no runner has a provider.

**Amendment 6: a folder its provider holds keeps its tree when its listing
does not come.** `Filesystem.Local/LocalFileSystemSource` lists a folder
whose stat says it is dataless, or whose attributes carry the bits an
online-only file carries, before it enters it, and names one whose listing
raises an I/O fault unlisted, as `Filesystem/ScanModel` has it; a refusal
is the account's and fails as before. `Repository/SnapshotPublication`
keeps that folder's tree from the prior snapshot through
`Repository/FolderReuse`, which a full walk now asks for the prior
snapshot's folders only when it meets such a folder, and records the
failure with what stands in its place; a folder the prior snapshot does not
hold is empty as before. `Repository/SourceComparer` counts it a failure
and names none of its files deleted. The tests mark a folder dataless, or
set the offline bit on Windows, and refuse its listing.

**Amendment 7: the first provider failure stops the run listing and
fetching.** `Repository/ProviderFailures` holds what a provider failed
first in a run, a file's fetch or a folder's listing; the walk that counts
and the walk that captures share it, so a folder that failed while the run
counted is not asked again. `Filesystem/ScanModel` lets the run tell the
walk, which asks as it meets each folder a provider holds;
`Filesystem.Local/LocalFileSystemSource` then lists none and names each
unasked, and `Filesystem/MultiRootScan` puts it under its label.
`Repository/SnapshotPublication` keeps each such folder's tree, fetches no
file after a failure of either kind, and names the first in each failure.
A comparison still lists every folder. The tests play the run's part
between events, since no runner has a provider.

### 0186 — folder reuse

Built in one slice, the engine half of architecture 06 §4. Every backup
walked every folder, listing each and reading each entry's metadata, so
that walk was the floor of every run however little changed. A change
journal can say which folders changed, but nothing could take a folder
without walking it.

**Told, the run walks less.** A job may name the folders that changed
since its prior snapshot. `Repository/FolderReuse` walks each named
folder and every folder above it, each folder holding a path the prior
snapshot failed, read through `Repository/TargetedRecordReader`, each
folder the prior snapshot does not hold, and, until Amendment 1 below,
each whose tree, or a tree below it, was written as a chain. It reuses
every other folder. The
walk asks it of each folder through `Filesystem/ScanModel`;
`Filesystem.Local/LocalFileSystemSource` does not enter a folder it
reuses, and `Filesystem/MultiRootScan` names it under its label.

**A reused folder is the prior snapshot's.** `Repository/SnapshotPublication`
names the prior tree in the parent's tree, counts every tree below it in
the new snapshot's make-up, and records its rows again after its own row.
`Repository.Catalogue/Catalogue` reads those rows in one read, so a
forget on another connection lands wholly before it or after.

**Nothing is reused where the set changed.** The run reads the prior
snapshot's recorded configuration, and reuses nothing where its include
or exclude rules, or its folders or labels, differ from the job's.

What remains is recorded rather than done:

- no change source tells a run yet, so every production run walks in
  full; the Windows change journal and a per-set full walk, daily by
  default, are next (done: ADR-0187 and ADR-0188 on Windows, ADR-0190 on
  Linux, ADR-0191 on macOS);
- a folder whose tree was written as a chain is always walked (done:
  Amendment 1, below);
- a snapshot does not say whether it was walked in full.

Amendment 1 (2026-12) reuses a folder written as a chain. Since
ADR-0204 the catalogue keeps a chain's continuations under its head, so
`Repository.Catalogue/Catalogue` reads such a folder whole, with no
shard budget, and gives the continuations of every chained folder at
and below it in the same read. `Repository/FolderReuse` keeps them
beside the folder's spool, and `Repository/SnapshotPublication` records
them with the chains the run wrote, after its own row. Held by
`Repository.Tests/FolderReuseTests`, with four mutants killed.

### 0187 — change journal

Built in one slice, the first change source for folder reuse (ADR-0186).
Windows keeps a change journal on each NTFS volume, recording every change
with the entry's identity and its folder's, whether or not anything is
listening.

**A place, and what changed since.** `Filesystem/ChangeJournal` names a
place in a journal: the volume by its volume name, the journal's identity,
and the next record's number. `Filesystem.Local/WindowsChangeJournal`
reads the records since a place through a handle to the volume, and
`Filesystem.Local/UsnRecords` takes each read apart and says which folders
and files its records name. Each folder is found by its identity and named
under the root it is in, as the volume spells it; each changed file's every
name is found, so a file with several names names every folder holding one.

**No answer where in doubt.** Another journal, a place older than the
journal holds or one it has not reached, a record of another version, a
root on another volume, a folder that cannot be found and was not
deleted, or more than 200,000 entries named: each is no answer, and the
caller walks in full.

**Amendment 1: only a file in the set's folders is opened.** Once the
service asked the journal (ADR-0188), backups in the suites failed with
access denied while others on the volume asked it: each answer opened
every changed file on the volume to count its names, and a program
replacing a file another holds open is refused.
`Filesystem.Local/WindowsChangeJournal` now finds the folders first and
opens only a file changed in one of the set's folders. A file with a name
outside the set, changed there, waits for the daily full walk.

**Amendment 2: a folder gone as it is followed is read again.** A Windows
job failed with the journal unable to answer: another test deleted a
folder after its records were read and before it was opened, and its
deletion was not in the batch. `Filesystem.Local/WindowsChangeJournal`
now reads the journal again, up to four times, where a folder is gone or
going as it is followed, so the deletion is among the records; any other
failure is doubt at once.

**Amendment 3: version 3 records, and a ReFS volume tested.** ReFS writes
version 3 records, whose identities are 128 bits, and the reader read only
version 2. A ReFS volume built on CI showed the record had overstated the
gap: its journal gave version 2 to a request naming no version, and the
reader passed every journal test there. Version 3, and any identity wider
than 64 bits, was still no answer.
`Filesystem.Local/UsnRecords` now reads version 3 and holds every identity
at 128 bits, and `Filesystem.Local/WindowsChangeJournal` asks for versions 2
to 3. It opens an identity by 64 bits where it fits and by all 128 where it
does not, and lists a wide file's names by full identity.

**Amendment 4: a later reading only says which folders were deleted.** A
Windows job failed once more with the journal unable to answer, error 87
on a folder that could not be found. Each reading after the first read the
journal whole from the place again, and found every folder it named again,
so on a volume where the other suites make and delete folders throughout,
each reading raced new ones and four need not settle. The answer is now
the first reading's. `Filesystem.Local/JournalAnswer` finds its folders
once, sets aside one gone or going, and reads on from where the last
reading ended only to learn which of those were deleted; a later reading
names nothing, since the next backup asks from a place taken before the
first reading (`Agent/ChangeHints`) and reads it all. The bound stays four
readings and a third of a second (nine and 1.8 seconds since Amendment 6,
below), and the doubt names what each reading
left unfound. A folder that will not open, whose name a reading says was
removed, is passed over as one deleted: ReFS records a folder deleted
while a handle holds it as the removal of its one name
(`Filesystem.Local/UsnRecords`), and never its deletion. A folder whose
deletion is pending, which Windows refuses to open as access denied, is
told apart from a refusal by the status beneath and taken as going, as
is a folder that opens with no path, its deletion pending or no names left.
`Filesystem.Local/WindowsChangeJournal` only reads the journal and opens
identities for it, so every decision is tested on every platform, by
`Filesystem.Tests/JournalAnswerTests`;
`Filesystem.Tests/WindowsChangeJournalTests` makes and deletes folders
elsewhere throughout forty answers, and lists what the journal holds of a
folder one leaves unfound, and `Hosts.Tests/ChangeJournalRunTests` holds
that a backup takes its place before it asks.

**Amendment 5: a folder refused as it is found is waited for.** The churn
test met a folder being deleted whose refusal carried no pending deletion
beneath it. Windows refuses opening such a folder as it refuses one the
account may not open, and the status that tells them apart is not always
there, so `Filesystem.Local/JournalAnswer` sets a refused folder aside as
it does one gone or going, and doubts it only where no reading to the
fourth holds its deletion.

**Amendment 6: nine readings, under two seconds.** The churn test met a
folder whose deletion was held pending past the third of a second the
answer waited, and recorded 13 milliseconds after it gave up: a deletion is
recorded only once the last handle closes, and on a loaded machine another
program's handle outlasts that. `Filesystem.Local/JournalAnswer` now reads
the journal up to nine times, the pauses growing by fifty milliseconds to
400, 1.8 seconds at most, before a folder still unfound is doubt.

**Tested on a real journal.** The Windows CI job makes a change journal on
the volume its temporary folder is on, the runner's local disk, which
keeps none by default. Since Amendment 3 it also builds a ReFS volume from
a virtual disk and keeps a journal there, and
`Filesystem.Tests/ReFSChangeJournalTests` asks every Windows journal test
of it. A Windows test that finds no place for any reason
but a volume keeping no journal fails, naming the step and the error.

What remains is recorded rather than done:

- nothing asks the journal yet; the service's use of it, keeping a place
  before each walk and walking in full daily, is next (done: ADR-0188);
- ReFS's journal, whose records carry longer identities, is not read
  (done: Amendment 3);
- macOS and Linux have no change source yet (Linux has had one since ADR-0190, macOS since ADR-0191).

### 0188 — backups told what changed

Built in one slice, joining folder reuse (ADR-0186) to the change journal
(ADR-0187). Every backup the service ran still walked in full.

**Places taken before the walk, kept after it.** `Agent/BackupRunner`
asks `Agent/ChangeHints` for the backup's plan before it walks: where the
journal stands now for each of the set's folders, and what changed since
the places kept for the set's last backup. Once the snapshot has
published, it keeps the new places, that snapshot, and when the set was
last walked in full, one file per set under the service's state. A
backup that failed keeps nothing; a file that does not read is no place.

**Every doubt walks in full.** No backup yet, a full backup asked for,
nothing kept for the set's last backup, folders not those kept, a journal
that cannot say, a clock gone back, or a full walk due a day after the
last: each walks in full. `Agent/ServiceRuntime` gives each backup the
volume's change journal on Windows and none elsewhere.

**The outcome says what was not walked.** A backup that reused folders
ends `… folder(s) not walked`, so a smaller file count is not read as
files gone.

What remains is recorded rather than done:

- the full walk's day is fixed; a setting per set, in the console and on
  the command line, and the last full walk in status, are next (the
  setting, the contract and the command line's status are ADR-0189's,
  and the console's editor and status its Amendment 1's);
- direct mode's backup walks in full;
- macOS and Linux have no change source yet (Linux has had one since ADR-0190, macOS since ADR-0191);
- a deleted set's kept places stay until its id is used again. Since
  [ADR-0188 Amendment 1](adr/0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md#amendment-1-2026-12-a-deleted-set-lets-go-of-its-kept-places)
  they go with the set, and at start the service lets go of any kept for a
  set the configuration no longer names (`Hosts.Tests/DeletedSetChangeTrackingTests`).
  Since [ADR-0190 Amendment 2](adr/0190-on-linux-the-service-watches-a-sets-folders-itself.md#amendment-2-2026-12-a-set-removed-or-edited-in-the-file-by-hand-is-let-go-of-at-the-next-pass)
  a running service lets go of them at the next pass that reads the file.

### 0189 — full walk a setting

Built in one slice, tests first. ADR-0188 walked every set in full a day
after its last full walk.

**The set's schedule grammar.** `Application/ClientConfiguration` carries
`full_walk` on a set, written only where it is set. `Agent/ChangeHints`
asks the schedule whether it is due from the last full walk, in the
wall-clock frame a set's schedule is judged in; none named is
`every 1d`, `every 7d` since Amendment 5. Where it cannot be told it is due: a schedule that does not
read, an interval too large, a clock behind the last full walk. It is
not refused at load, as a schedule is not.

**It starts no backup.** The first backup after it falls due walks in
full; the set's schedule still says when backups run. Since
[Amendment 6](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for) a scheduled set's full walk starts that backup
itself; a manual set's still starts none.

**Contract 1.82.** The set's descriptor carries `full_walk` and the set's
status `last_full_walk_at`, read from what the set's last backup kept.
`Agent/ServiceCommandHandler` keeps the full walk where an upsert is
silent, clears it where it is empty, and refuses one that does not read
with the file left as it was. The status names none for a set whose
backups ask no journal, every one of which walks in full.
`Cli/CliApplication` prints `full-walk@<UTC minute>` on the set's line.

What remains is recorded rather than done:

- the console's set editor and its status (Amendment 1's, below);
- `validate_set_draft` does not check the full walk; the save does
  (Amendment 4's, below);
- the command line edits no set, so it sets no full walk.

**Amendment 1: the console.** The set editor's schedule section offers the
full walk in the schedule's own choices, a form they cannot show kept as
the set has it, and the wizard's last step takes it with the schedule.
The summary's schedule row says it. The upsert always carries the full
walk, the set's own or empty for the default, never the null that keeps
whatever stands. A set's card on the overview says when it was last
walked in full, beside its next run, and nothing for a set whose backups
ask no journal. `Web.DomTests/FullWalkDomTests` walks each of these.

Amendment 2 (2026-12) says when the next full walk falls due. At
contract 1.99 a set's status carries `next_full_walk_at`, from
`ChangeHints.NextFullWalk`. That asks the schedule `FullWalkDue` asks,
and gives the time the status was taken once the walk is due or where
it cannot be told. `status` prints `next-full-walk@` while it is ahead,
and `full-walk-due` once it is reached. Held by
`Hosts.Tests/ChangeJournalRunTests`,
`Api.Tests/ContractAdditiveFieldsTests` and
`Cli.Tests/StatusFullWalkTokenTests`, with four mutants killed.

Amendment 3 (2026-12) shows it in the console. A set's card reads
"walked in full 3 h ago, next in 21 h", or "; the next backup walks in
full" once that time has come. Held by `Web.DomTests/FullWalkDomTests`,
with three mutants killed.

Amendment 4 (2026-12) checks a draft's full walk before the save. At
contract 1.100 `validate_set_draft` carries `full_walk`, and
`Agent/ServiceCommandHandler` names one that does not read through
`FullWalkDefect`, the words the save refuses it with. A draft naming
none asks nothing of it, as a client before 1.100 sends. The console's
schedule section sends what its save would send, on each key and change
of choice, and gains the defect list the wizard's last step had. Held by
`Hosts.Tests/ConfigurationCommandTests`,
`Api.Tests/ContractAdditiveFieldsTests` and
`Web.DomTests/FullWalkDomTests`, with eight mutants killed.

**Amendment 5: a week by default.** `Application/ClientConfiguration`'s
`DefaultFullWalk` is `every 7d`. A day made every backup of a set backed
up daily, or less often, a full walk, so the journal was never asked.
`Hosts.Tests/ChangeJournalRunTests` backs a set up daily: it asks the
journal on the six days after a full walk and walks in full on the
seventh. The console names the default "weekly (the default)"
(`Web.DomTests/FullWalkDomTests`). The wire is unchanged.

**Amendment 6: the full walk starts a backup, and can be asked for.** A
pass at which a scheduled set's backup is not due but its full walk is
starts a backup told nothing of what changed, which keeps the last
snapshot and so reads no unchanged file again; its row says "its full
walk fell due" (event 3807). `Agent/ChangeHints`' `FullWalkStartsBackup`
starts one only where no backup of the set has begun since the walk fell
due, asked of the set's latest backup's start, so a run that fails or is
skipped is the only one and the next backup walks in full. A manual set,
a full walk that does not read and a set with no last full walk start
none; the window, one run at a time and the skip of a run with nowhere
to write hold it where they hold the set's own. At contract 1.112
`run_backup` carries `walk_in_full`; `backup --walk-all` sends it, taken
with `--full` rather than refused, and the console's set card offers
Walk every folder. The forced full walks are unchanged. Held by
`Hosts.Tests/ScheduledFullWalkTests`, `Api.Tests/ContractAdditiveFieldsTests`,
`Cli.Tests/BackupWalkAllVerbTests`, `Web.DomTests/FullWalkDomTests` and
`Web.Tests/CommandRelayTests`.

### 0190 — Linux change watch

Built in one slice, tests first. Linux keeps no change journal a program
can read after the fact, so every backup there still walked in full.

**The service's own watch.** `Filesystem.Local/LinuxChangeJournal`
answers the change journal's two questions from an inotify watch the
process holds. The first place asked for a folder watches it and every
folder below it on its filesystem, before the place is given, so the
backup that takes the place walks in full and every change after is
heard. One tree of watches serves every set.

**What it names.** A change names its folder; a folder made or moved in
is named whole and watched from then; a folder moved within goes on being
named where it is, and one moved out is unwatched; a set's root moved or
deleted is forgotten.

**What is doubt.** Each root carries a session, renewed whenever the
watch loses track, so a place from before is answered with doubt: a
changed file with another name, an overflowed queue, a name that is not
UTF-8, a watch that cannot be read. Past 100,000 changed folders the
watch lets go of the older half, and a place from before them is doubt.
A root over `fs.inotify.max_user_watches`, or on a filesystem changed
from elsewhere, has no place and says why.

`Agent/ServiceRuntime` gives every backup the process's one watch on
Linux. The whole Hosts suite passes with it on.

What remains is recorded rather than done:

- a backup after the service starts walks in full, since the watch lasts
  only as long as the process;
- writes through a memory mapping, a hard-linked file changed through a
  name outside the set, and an overlay's lower layer go unheard until the
  full walk;
- a deleted set's watches go when the service stops or the folders do.
  Since [ADR-0190 Amendment 1](adr/0190-on-linux-the-service-watches-a-sets-folders-itself.md#amendment-1-2026-12-a-folder-no-set-names-is-watched-no-more)
  they go with the set, and a set edited to name other folders lets go of
  its former ones, keeping every watch a folder still asked needs; only a
  set removed from the file by hand keeps them until the service stops.
  Since [ADR-0190 Amendment 2](adr/0190-on-linux-the-service-watches-a-sets-folders-itself.md#amendment-2-2026-12-a-set-removed-or-edited-in-the-file-by-hand-is-let-go-of-at-the-next-pass)
  the next pass that reads the file lets go of those too, and of the
  places such a set kept (`Hosts.Tests/DeletedSetChangeTrackingTests`);
- macOS has no change source yet (it has had one since ADR-0191).

### 0191 — macOS change history

Built in one slice, tests first. macOS had no change source, so every
backup there still walked in full.

**The volume's history.** `Filesystem.Local/MacChangeJournal` answers the
change journal's two questions from the FSEvents history the system keeps
for each volume, whether or not anything listens. A place is the
history's identity, which the system renews whenever it starts the
history afresh, and the latest event's number. Asked what changed since
one, it replays the history from there over the set's roots, as the
system spells them with no link above.

**The mark.** The system numbers a change a moment after it is made, so
after the replay the journal writes a mark of its own in a folder the
stream also watches, and answers only once the mark comes back. A change
made a moment before the question is then in the answer. A replay or a
mark not in time is doubt.

**What it names.** A file or a link names the folder holding it; a
folder names itself, and a run walks every folder above a path it is
told of. The run compares those paths exactly, and nothing promises the
history heard a folder in its own case, so each is resolved as it is
spelled on disk; one that cannot be, or lies outside every root, is
doubt. The rule is `Filesystem.Local/FsEventsRecords`, with no platform
call in it, so it is tested on every platform. A
history the system reset, dropped events from or told to be scanned
again, a root moved, a volume mounted or unmounted under a root, a
changed file with another name, and a place in another history or ahead
of this one are doubt. A folder not there, or on a volume keeping no
history, has no place.

`Agent/ServiceRuntime` gives every backup the history on macOS. The
history outlasts the service, as the journal does on Windows, so a
backup after a restart asks from the place its last backup kept.

What remains is recorded rather than done:

- a hard-linked file changed through a name outside the set goes unheard
  until the full walk, as on Windows;
- a history the system pruned without starting afresh or saying it lost
  track would be believed until the set's next full walk;
- a set of several roots writes a mark for each.

**Amendment 1 — the mark heard first.** `PeerDeepSweepTests` failed once
on the macOS job as a missed change would, though no test on that job
reproduced a miss. The mark proved only that every change numbered after
the stream opened had been heard. A change numbered before it opened, and
not yet in the history the system replays, fell between the two. So
`Filesystem.Local/MacChangeJournal` now hears its mark first, on a short
stream over the folder of marks, and then replays the history from the
place until the system says it is done. It takes that history only where
it holds the mark, which `Filesystem.Local/FsEventsRecords` decides: a
change made before the question was numbered before the mark. A history
that does not hold it is read again, a fifth of a second apart, for up to
five seconds, and then the answer is doubt. A test can take a read as a
system that has not yet put the mark in its history would give it.

### 0192 — changes waiting

Built in one slice, tests first, at the owner's ask that the console show
how many files have been found changed that the next backup will take.

**The count.** `Repository/SourceComparer` gains a count over only the
folders a change journal named: it enters each, the folders above it, and
any folder the last snapshot does not hold, through the scan's own hook,
and passes over every other folder as folder reuse does. Each file is
judged by the backup's change detection against the last snapshot's
version at its path or its identity, under the set's rules; a file new,
changed, changed only in its metadata, or moved is counted. Nothing is
opened, so no online-only file is fetched.

**One judgement.** `Agent/ChangeHints` says what the next backup will be
told, or why it will walk in full, and the backup's own plan now asks it
too. It moves no place.

**Kept, not counted per status.** `Agent/PendingChangesBoard` keeps each
set's last count; a status reading one a minute old, missing, or from a
clock ahead asks for another on the reader lane, one at a time for a set.
`Api/Results` carries it at contract 1.83;
`Cli/CliApplication` prints `waiting:12`, `waiting:0` or
`waiting:full-walk`; the console's card says `12 changed` at a glance and
in words beside the next run.

What remains is recorded rather than done:

- files the last backup could not read are tried again but not counted
  (since Amendment 1 they are counted: the count reads the last
  snapshot's failures with `Repository/SnapshotFailures`, once for a
  snapshot, and enters their folders as the backup does);
- the online-only files the backup must fetch were not said (since
  Amendment 2 they are: `Repository/SourceComparer` counts apart each
  online-only file new or changed in content, with its bytes, carried at
  contract 1.86 to the command line's to-fetch token and the console);
- files deleted are not counted;
- the count names no files; the preview does.

### 0193 — files not fetched

Built in one slice, tests first, after the owner's question of how a
backup treats files a cloud provider keeps off the device. A backup that
cannot fetch one keeps the version backed up before (ADR-0185
Amendment 3); this says so where a person looks.

**The count.** `Repository/SnapshotPublication` counts, as it passes
them, each online-only file it did not fetch: the one whose fetch failed
and each it then did not ask for. It counts how many kept the version
backed up before, and keeps the failed file's path and the provider's
words. A run that fetched every one says nothing.

**Kept for the set.** `Agent/NotFetchedStore` keeps one record per set
in the state directory, written by `Agent/BackupRunner` once the backup
has published. The time is the first backup that missed some, kept while
each after it misses some; a backup that fetches every one lets the
record go. `Api/Results` carries it at contract 1.84;
`Cli/CliApplication` prints the not-fetched token; the console's card
says `3 not downloaded` at a glance, and in words how many keep an
earlier version, how many are not in that backup, and since when.

**A seam for the tests.** No runner has a cloud provider, so
`Agent/ServiceRuntime` gives a test harness the source every backup
reads through, and `Hosts.Tests/NotFetchedStatusTests` wraps the real
one with a stand-in that marks some files online-only and fails their
fetch.

**Amendment 1: behind, not partial.** `Repository/SnapshotPublication`
says whether every failure a run recorded kept the version backed up
before. `Agent/BackupRunner` completes such a backup rather than
completing it with failures, its detail saying on how many it is behind,
and `Agent/NotFetchedStore` keeps the backup's snapshot and whether it was
behind. `Application/StatusModel` raises no PARTIAL warning for the latest
snapshot where the record says it was behind. `Cli/OperationGateway` says a
direct backup behind is behind, and it exits zero.

What remains is recorded rather than done:

- the set's protection state is unchanged by it (since Amendment 1 a
  backup whose every failure kept the version before is behind: it
  completes and raises no PARTIAL warning, though the protection state
  still derives as it did);
- the files are counted, not named; the snapshot's failures name them;
- a full backup keeps nothing earlier, so its files not fetched are not
  in it, though older backups may hold them.

**Amendment 2: the hover says what else a set may do.** The console's
hover of the line, after the file and the provider's words, says that the
set's Other settings can leave online-only files to their cloud provider
instead, and that then none is downloaded and one new or changed there is
kept only by its provider (ADR-0195).

**Amendment 3: a folder not listed is counted, and a backup that kept it is
behind.** `Repository/SnapshotPublication` counts the folders whose listing
did not come (ADR-0185 Amendment 6) with the files it did not fetch, and
how many kept their tree, and names whichever of a file or a folder the
provider failed first. A run is behind where every failure kept what was
backed up before, file or folder, and `Agent/BackupRunner` and
`Cli/OperationGateway` say on what. `Agent/NotFetchedStore` keeps the
folders only where there are any, and contract 1.90 carries them in
`Api/Results`. `Cli/CliApplication` prints `not-listed:`, and the console
counts the folders and names the one whose listing failed.

### 0194 — earlier versions in a plan

Built in one slice, tests first. A backup that could not fetch a changed
online-only file keeps the version backed up before at its name
(ADR-0185 Amendment 3), and a restore gave it back without a word.

**The probe.** `Restore/RestoreBlobSet` already reads every manifest a
run needs; it now also reads the snapshot's manifest and its failures,
from the metadata blobs it opens, and names each file the plan restores
that the failures also name, with what the backup said of it. A failed
file is in no tree but for one whose version before was put in its
place, so nothing else is named. Where the snapshot's manifest or its
failures will not read, `Restore/RestorePlanFigures` says so among the
plan's degradations.

**The wire and the clients.** `Api/Results` carries them at contract
1.85, from the service's plan and direct mode's alike.
`Cli/RestorePlanReport` prints an earlier line and each file under it,
and the plan may still run; the console's plan step says how many will
be restored as the version backed up before, each file and why, and
arms the restore on the typed word alone.

**Amendment 1: the run and its receipt.** A run does not probe, so
`Restore/RestoreBlobSet` reads the snapshot's manifest and its failures
for it alone, through the store and other copies the run reads, before
it writes anything. `Restore/RestoreExecutor`'s receipt, at schema 12,
carries what the backup said of each such file on its item as
`earlier_version`, and `earlier_versions_unread` where the failures
would not read; neither is written unset. The service and direct mode
stamp the receipt alike, `Api/Results` counts them on a restore's result
with at most twenty lines at contract 1.87, `Cli/OperationGateway`
prints the count and each file through the service and in direct mode,
and the console's result step says the same.

What remains is recorded rather than done:

- the restore's receipt does not say it (since Amendment 1 it does, and
  the run says how many and which);
- the listing of kept receipts does not count them (since Amendment 2 it
  does: `Restore/RestoreBlobSet` says which of a receipt's items were
  restored so, those written alone, and `Api/Results` carries the count at
  contract 1.88 to `Cli/RestoreReceiptReport` and the console, which say it
  after a run's counts; the run's result counts by the same rule);
- a file restored from an older snapshot than the one that put it in
  place is said only as that snapshot's own failures say.

**Amendment 3: an earlier version is one an earlier snapshot holds.** A
failure also named a file whose stream alone failed, captured afresh, and
the plan named it as an earlier version; and a folder kept from before
named only itself, so none of its files was named. `Restore/RestoreBlobSet`
now names a file only where a snapshot of the same set, captured before,
holds that very version at its path, asking the catalogue's snapshots
newest first, and names each file the plan restores below a folder carried
so, with the folder's words. A version every earlier holder of which is
forgotten is not named. Nothing a backup writes changes.

Format 7 ([0197](#0197--format-7)) gives a failure a key, failure key 4,
that says what the tree holds at its path is what the snapshot before held
there. Nothing writes or reads it yet, so a version every earlier holder of
which is forgotten is still not named.

### 0195 — online-only files left to their provider

Built in one slice, tests first, after the owner asked whether an
online-only file the backup cannot fetch should simply be skipped. Not
by default, since the cloud copy is not a backup; but a set may now say
so itself.

**The run.** `Repository/SnapshotPublication` checks the set's choice
after the two paths that never fetch: an unchanged file keeps its
version, and one only moved or changed only in its metadata is rewritten
from the version before. What is left to check is what would be
fetched, a file new or changed in content; it is left out, counted, and
logged, and the error manifest does not name it. `Repository/SourceComparer`
counts the changes waiting the same way, so none the next backup will
leave is counted or to fetch.

**Stopping.** A file left earlier, and unchanged since, is in no folder
the change journal names. `Agent/ChangeHints` keeps, with the journal
places, whether the set's last snapshot may lack one: set by a backup
that left any, carried by one told what changed, cleared by a full walk
that left none. A set that no longer leaves them, where the places say
so, walks in full. Kept with the places rather than on the edit, a hand
edit of the configuration file is seen too.

**The wire and the clients.** `Application/ClientConfiguration` writes
`leave_online_only` only where it is chosen. `Agent/ServiceCommandHandler`
keeps it where an edit says nothing of it, lists it, and says it in a
set's status; `Api/Results` carries both at contract 1.89.
`Agent/BackupRunner`'s detail says how many a backup left;
`Cli/CliApplication` prints `online-only:left-to-provider`, and
`Cli/OperationGateway` says how many direct mode's backup left.

What remains is recorded rather than done:

- the console's set editor does not offer the choice, nor its card say it
  (since Amendment 1 it does: a set's other settings offer it, unticked by
  default, and the wizard's last step with them; the summary says it, an edit
  sends what it shows, and a set's card says the set leaves them);
- the status gives no count of the files left, since a backup told which
  folders changed sees only those;
- a changed file left is not kept at the version before in the snapshot,
  since that needs a failure for a restore to name it.

### 0196 — a store-only set ships straight to its stores

Built in one slice, tests first, at the owner's ask for the local and remote
split another backup tool uses: the data at the remote store, and only the
database that indexes it on the machine. This product had that split for a
direct-ship set writing to a local path or a peer. A set whose only
destinations were S3 or Azure stores had to stage, since a run never wrote
through a store, and its trimmed staging archive still held the newest
backup's data.

**The run.** `Agent/DestinationShipSink` writes through a set's object
stores where nothing the set names is a local path or a peer
(`WritesThroughStores`). It opens each through `Agent/StoreComposition`, and
holds it to every check a local path meets: the address, the destination
with no full backup, the one that missed a run. A store that cannot be
opened before any request is dropped and named. Beside a local path or a
peer, a store is still left for the sync after the run.

**Reads.** Outside a run, a restore, a retention pass, a preview and a
catch-up copy read from the set's stores when it writes through them. Each read is a request.

**The edges.** A run with nowhere to write names each destination it tried
and why. `Agent/ServiceCommandHandler` accepts a direct-ship set naming only
stores; one naming only a reserved kind is still refused.
`Hosts.Tests/ObjectStoreDestinationTests` holds the run, the second backup,
the restore and the store that does not answer, against an S3 store and an
Azure container alike.

A second backup at the test store made sixteen requests: one data put, one
metadata put, the snapshot and index objects, and five reads of the folder
trees it builds on, since the metadata store keeps snapshots and the index
but not the metadata blobs.

What remains is recorded rather than done:

- a new set naming only stores still stages unless made direct-ship, and the
  console does not say which it does (done: Amendment 1);
- a set adopted from a store is still staged (done: Amendment 2);
- existing store-only sets are not moved; a person changes the shape and
  retires the staging archive (since Amendment 4 such a set is named in a
  notice saying it could ship straight to its stores, and where to change
  it; since ADR-0233 Amendment 12 every set is converted at upgrade and the
  notice is no longer raised);
- the metadata blobs are not kept on the machine, so each backup reads the
  trees it builds on from the store (done: Amendment 3).

**Amendment 1: a new set's shape follows its destinations.**
`Agent/ServiceCommandHandler` gives a new set that names no shape the one
its destinations call for: direct-ship where one is a local path or every
one is a store, staging where a peer is all a run could ship to. The
console's new-set wizard sent direct-ship for every new set, a peer-only
one included; it now leaves the shape unset and follows the same rule until
the person sets it. Its Storage shape note says a set whose only
destinations are stores writes through them as each backup runs.

**Amendment 2: a set adopted from a store ships straight to it.**
`Agent/ServiceCommandHandler.Adoption.cs` adopted a set from a store as a
staging set, seeding its staging archive with the archive's metadata and
the newest backup's data. It now adopts it direct-ship, as from a local
path or a peer, and copies only the metadata into the set's metadata
store. The preview and the answer say the set ships straight to the store.
`Hosts.Tests/ObjectStoreAdoptionTests` holds it for S3 and for Azure: no
staging archive, no data blob here before or after the next backup, and an
older snapshot restored from the store. A set adopted before this stays a
staging set until a person changes its shape.

**Amendment 3: a store-only set keeps its folder trees on the machine.**
`Agent/DestinationShipSink` keeps a copy of each metadata blob a set that
writes through its stores ships, once it has landed at a store, and
answers a read of one from that copy first. Whether a blob is held is
still asked of the stores, so a copy here never stands for one there. A
copy is deleted before the stores' object, so a delete cut short leaves the
stores' object for the next sweep, and it is never listed.
Adoption from a store copies the archive's metadata blobs too. At the test
store a second backup no longer reads its root tree five times.
`Hosts.Tests/ObjectStoreDestinationTests` holds the backup, the retention
report, the trim, and a metadata blob put outside a run, as compaction puts
what it packs; `Hosts.Tests/ObjectStoreAdoptionTests` holds the adopted
set; both for S3 and for Azure. A set made direct-ship before this, or
from staging, or healed from a replica keeps the trees it ships from now
on; one it built on before is still read from the store.

**Amendment 4: a staging set of stores alone is told it could ship
straight.** `Agent/StagingCouldShipWatch`, observed on every pass, names
each staging set whose destinations are all stores in a notice that says
where to change its shape and that its staging archive is retired after.
It changes nothing. The migration at such a set's first open as
direct-ship, in `Agent/ServiceRuntime`, now copies the staging archive's
folder trees with its metadata, so the backup after the switch reads no
tree from the store. `Hosts.Tests/ObjectStoreDestinationTests` holds the
notice, its absence beside a local path, and the switch, for S3 and for
Azure.

**Amendment 5: a tree read from the store is kept once it verifies.**
`Agent/DestinationShipSink`, on a read of a tree it has no copy of for a
set that keeps its trees, reads the whole blob once from the store into a
scratch store and verifies it there with the sweep's own check,
`Repository/VerifyEngine` bound to the key, which `Agent/ServiceRuntime`
hands it. Only a tree that verifies is kept. A set made direct-ship before
Amendment 3, or healed from a replica, so reads each tree it built on from
the store once. `Hosts.Tests/ObjectStoreDestinationTests` holds the fill
the damaged tree that is not kept, and the sound tree under another
tree's key that is not kept either, for S3 and for Azure.

**Amendment 6: a run sends its blobs on to a store beside a local path.**
`Agent/DestinationShipSink` starts an `Agent/StoreWriteBehind` for each
store beside a local path that can be opened before any request. Each blob
the run lands on a local path is queued to it and sent on, one at a time
and in order, read back from the local path and put only where absent,
paced at the store's limit for a background run. Blobs only: the snapshot,
the index and the descriptor stay the sync's, so the store never holds a
backup whose blobs it lacks. The run's end cancels it, an upload in flight
with it, and its first failure stops it; neither touches the run. The store
is recorded behind, saying how many of the run's blobs went up or why the
sending stopped. `Hosts.Tests/ObjectStoreDestinationTests` holds the blob
at the store before the local path's snapshot, a store holding every upload
that does not hold the run, a store refusing uploads that is sent one key
and no more, each brought current by the sync after, and a store whose
stored credential no longer reads, which is sent nothing and does not fail
the run, for S3 and for Azure. A store beside a peer alone is still sent
nothing during the run.

**Amendment 7: the console says a store beside a local path is sent data
as each backup runs.** The storage shape note in `Web/wwwroot/app.js` said a
store beside a local path or a peer is filled by the sync after each run.
It now says a store beside a local path is sent each backup's data as it
runs, without the backup waiting on it, and the sync after each run sends
the rest; beside a peer alone, it is filled by that sync.
`Web.DomTests/NewSetWizardDomTests` holds the sentence and the old one's
absence. The destination card needed nothing: it already shows a behind
row's detail. `Hosts.Tests/ObjectStoreDestinationTests` now also holds
Amendment 6's pacing, for S3 and for Azure: with a transfer limit on the
store, a scheduled run's uploads go through the store's limiter and a
person's add nothing to it.

**Amendment 8: a run sends its blobs on to a store beside a peer, from a
copy kept here.** Beside a peer alone there was nothing on the machine to
read a blob back from, so the store was sent nothing during the run, and
since ADR-0198 the sync read every blob back down from the peer, each
crossing the peer's link twice. `Agent/DestinationShipSink` now opens an
`Agent/WriteBehindRoom` under the state directory where a run writes to a
peer and no local path beside a store, keeps a copy there of each blob
that lands at the peer, and has the store's `Agent/StoreWriteBehind` read
it back from the room. The room is bounded at 1 GiB: room is taken before
a copy is written, so blobs kept at once cannot each find it empty, and a
blob that finds it full, or the volume at the floor a destination keeps,
is counted as left to the sync and said in the store's behind detail. A
copy goes once every store has it, and the room with the run's end; a
room a crashed run left is emptied before the next keeps anything. The
console's storage shape note says so. `Hosts.Tests/StoreBesideAPeerTests`
holds a run whose every blob reaches the store as it goes and leaves no
copy, a room of one byte that sends one blob and leaves the rest to a sync
that fills the store from the peer, and no room, which sends nothing and
does not hold the run; `Hosts.Tests/WriteBehindRoomTests` holds the room's
bound, its copies going once every store has them, the volume's floor and
a room a crashed run left; `Web.DomTests/NewSetWizardDomTests` holds the
note.

**Amendment 9: the room's size is a setting.** The configuration file
names it as `write_behind_room`, a whole number and a binary unit, read by
`Application/ByteSize` as strictly as the byte rates are; absent means
1 GiB, and `0 B` keeps no copy. The configuration moves to schema 13 with
nothing to migrate. `Agent/DestinationShipSink` opens the room at that
size, a test's override still winning. Held by
`Application.Tests/WriteBehindRoomSettingTests` and
`Hosts.Tests/StoreBesideAPeerTests`, with eight mutants killed.

**Amendment 10: the room is set through the service.** Contract 1.101's
`update_service_settings` takes `write_behind_room` and `service_settings`
answers it, on the terms of the installation's other settings: null keeps,
an empty text clears it back to 1 GiB, and a size `Application/ByteSize`
does not read is refused naming the field, never the file, landing nothing
else in the request. It applies from the next run that keeps a room. The
CLI's `settings` verb shows and sets it with `--write-behind-room`, the
console's settings card has a field for it, and `Agent/DiagnosticBundle`
names it in the configuration it carries. Held by
`Hosts.Tests/ServiceSettingsCommandTests`,
`Api.Tests/ConfigurationContractTests`, `Hosts.Tests/ClientModeTests`,
`Hosts.Tests/DiagnosticBundleTests`, `Web.Tests/SettingsRelayNamesTests`
and `Web.DomTests/ConfigEditingDomTests`, with nine mutants killed.

What remains is recorded rather than done:

- the room is one size for every set's run, and a run under way keeps the
  room it opened;
- ~~a store sent every blob of a run is still behind until the peer
  answers, since the ledger does not count what the write-behind sent~~ —
  no longer: the sync asks the store's own listing whether it holds every
  blob the index locates, and brings it current from the metadata here
  ([ADR-0198](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) Amendment 1).

### 0197 — format 7

Built as a format, with nothing writing it yet. A restore's plan names a
file as the version backed up before only where an earlier snapshot of the
set holds that very version (ADR-0194 Amendment 3), so once retention has
forgotten every such snapshot it names nothing. The backup knows what it
put in a failure's place, and a failure's keys are closed, so saying it is
a key, and a key is a format change.

**One key.** `Repository.Format/Manifests/PolicyManifest`'s error manifest
codec reads and writes failure key 4, `stands_in`, whose one value says
that what the snapshot's tree holds at the failure's path is what the
snapshot before held there: a file's version, or a folder's tree. It is
absent where it would say nothing, so a failure that says nothing is byte
for byte format 6's. A reader refuses a key 4 of any other value, and key 5
is unknown.

**Born at 7.** `Domain/FormatLimits` creates and upgrades at 7, and a
format-7 descriptor lists feature 0x0007, so an older reader refuses a
repository created at 7 by name. Format 7's manifests are format 6's, its
index format 5's and its blobs format 3's, stamped 3. The committed
`fixture-repository-v7` holds the read contract, with a partial snapshot
whose one failure names the file its tree holds and carries key 4, and the
file restores byte for byte (NFR-COMP-004).

What remains is recorded rather than done:

- nothing writes the key: publication is to set it where it keeps a file's
  version or a folder's tree, from format 7, asking
  `FormatVersions.HasStandInFailures` (since Amendment 1 it does);
- no restore reads it: a restore's plan is to name a file from it where
  the snapshot carries it, and by ADR-0194 Amendment 3's rule where it
  does not (since Amendment 1 it does);
- an older build that opens an upgraded repository will report an error
  manifest carrying the key as an object it cannot read, ADR-0066's price,
  once a writer sets it there.

**Amendment 1: the backup writes the key, and a restore reads it.**
`Repository/SnapshotPublication` sets key 4 from format 7 on the failure
of a file that kept its version and of a folder that kept its tree, and
on no other: not on a file or folder new to the set, nor on a file whose
stream alone failed. `Restore/RestoreBlobSet` names a file whose failure
carries it, and each file the plan restores below a folder whose failure
carries it, with no earlier snapshot asked, and judges a failure without
it by the snapshots before, as ADR-0194 Amendment 3 does.

### 0198 — a sync reads a whole source

Built in one slice, tests first. Before it, a direct-ship set's sync read
the ship sink, whose union outside a run reads the local paths plugged in
and the stores where they are all the set has, and never a peer. Every
sync of a store beside a peer copied the snapshots and the index from the
machine's copy and none of the blobs, and recorded the store in sync. A
local path that missed a backup beside a peer was seeded the same way,
and a local path whose whole sibling was unplugged was handed a snapshot
it lacked the blobs of.

**The evidence is the ledger.** A run records each destination it shipped
to as holding everything up to the backup it published, so
`Agent/SyncSource` asks the ledger which destinations hold the newest
backup whole. The archive serves where the destination being synced does,
where a destination `Agent/DestinationShipSink` can read now does, where
the ledger names none (a set adopted from a store), and while a migrating
set's staging archive remains.

**A whole peer is read for blobs.** Where only peers are whole, the sync
dials them in priority order over the retrieval session and reads from the
first that answers. `Agent/PeerFilledObjectStore` asks the archive first
and the peer for a blob the archive lacks, lists the archive with the
peer's blobs added, carries no snapshot or index from the peer, paces a
background read at the peer's limit, and says a peer's failure part-way as
the peer's, naming it. The peer read is never the destination being
synced, so a verification that reads the source compares two copies.

**Where none can be read, nothing is copied.** The destination is recorded
behind, naming each whole destination and why it could not be read, and
the next pass tries again at once.

What remains is recorded rather than done:

- each blob of a store beside a peer crosses the peer's link twice, once in
  the run and once back in the sync; a run that sent its blobs on to the
  store as it went, as it does beside a local path, would save the second
  (done: ADR-0196 Amendment 8 sends each blob on from a copy kept in a
  bounded room here);
- the ledger's word is trusted: the sync does not walk the newest
  snapshot's closure at the source before copying.

  > **Amendment 2.** The newest backup's closure is now checked at the
  > destination after the copy, before it is recorded in sync. The source
  > is still chosen on the ledger's word.

**Amendment 1: a destination that holds every blob is brought current
without the peer.** Beside a peer alone a run now sends its store every
blob as it goes (ADR-0196 Amendment 8), yet with the peer away the sync
still left the store behind, the ledger naming only the peer whole. Where
`Agent/SyncSource` would refuse, it now lists the destination's blobs and
asks whether it holds every blob the catalogue locates, under the store key
the repository's keys give each. If it does, the archive serves, the copy
carries the snapshots and the index from the metadata here, and
`Agent/FanOut` draws no verification samples for the pass, so none is
claimed from the metadata plane. A whole destination that answers is still
the source, and the listing is paid only where the sync would refuse.
`Hosts.Tests/StoreBesideAPeerTests` holds a store brought current with the
peer away after a first backup and after a second, claiming no
verification, and a store missing a blob, or the run before's, left behind
naming the peer. A ledger claim on the run's word was set aside: a backup
resumed after a crash reuses blobs the crashed part shipped and never
writes them again, so the run need not have sent them.

**Amendment 2: a destination is in sync only once it holds the newest
backup whole.** Nothing checked what a copy left: a staging archive short of
a blob, or a destination the ledger names whole that had since lost one,
was copied from, and the destination recorded in sync, its watermark past a
backup it cannot restore. `Repository.Catalogue/Catalogue` now names every
blob a restore of a snapshot reads, the blobs its record, structure,
folders, file versions and content are located in, each object at its
winning location. `Agent/SnapshotClosure` crosses them off, by store name,
from the keys the sync's file count in `Agent/FileHoldingCounter` already
sees: a path's or a store's listing before the copy, a peer's declared
inventory, and each key the copy finds held or delivers. `Agent/FanOut`
records a destination still lacking any as failed, naming the first, with
its watermark and last success unmoved. No second listing is made. The
class segment is left out of the match because a catalogue rebuilt after a
heal or an adoption does not always know a blob's class.
`Hosts.Tests/InSyncClosureTests` holds a staging set's path short of a data
and of a metadata blob, the same path in sync once the blob is back, a
direct-ship set's path copied from a whole sibling short of a blob, a
staging set's peer pushed from an archive short of one, and a path that
missed the newest backup a person then deleted, in sync holding none of it.
`Repository.Tests/CatalogueTests` holds the closure's parts each
filed in a blob of its own, and an object taken from its live winning
location only.

What remains is recorded rather than done:

- a destination left short still holds the snapshot record the copy sends
  last; holding it back needs the copier to check between its phases;

  > **Amendment 3.** The record is now held back.
- ~~only the newest backup is checked; a pass carrying several new backups
  does not check the older of them~~ — every backup a pass carries is
  checked now ([ADR-0198](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) Amendment 4).

**Amendment 3: a copy that leaves a destination short sends it no record of
that backup.** `Replication/StoreToStoreCopier` asks, before each snapshot
record the destination lacks and once every other phase is done, whether to
hold it back; only a record is ever held back, and one already held stays.
`Agent/FileHoldingCounter` answers for the carried snapshot's record while
its closure is lacking, and the ledger's words say the record was not sent.
The push in `Agent/ReplicationInitiator` now holds every record until
everything else is offered, then asks the same: its union sources, the ship
sink and the archive with a peer's blobs behind it, list a record before
the blobs they add from elsewhere, so a push could send a record ahead of
its blobs. `Replication.Tests/CopierWithheldRecordTests` holds the copier's
half; `Hosts.Tests/InSyncClosureTests` holds a path copied to, a path under
a retention policy and a peer, each left short with no record of that
backup, and the record arriving once the blob is back. A verified receipt
counted a peer as holding everything the push owed it, the record held back
included; the push now reports the bytes it held back and the receipt counts
the peer as holding the rest, while the record stays owed. The tests also hold that a path missing two
backups, the newest short, is sent the older one's record, and that a peer
already holding the record keeps it and is not told it was held back.

What remains is recorded rather than done:

- ~~the union listings still list one plane after another rather than in the
  ordinal order the store contract states~~ — they list in key order now,
  and no reader depended on the old order
  ([ADR-0012](adr/0012-storage-provider-contract.md) Amendment 8);
- ~~only the newest backup's record is held back~~ — an older backup's is
  too (Amendment 4, below).

**Amendment 4: a pass checks every backup it carries.** A destination that
missed several backups, or was added after them, is carried them all by one
pass, and that pass checked only the newest. `Agent/FileHoldingCounter` now
keeps every blob name the destination is found holding, and asked about an
older backup's record, holds it back where a restore of that backup reads a
blob the destination lacks; the pass is then failed, its watermark unmoved,
and the ledger says how many older backups were short. It asks the catalogue
for an older backup's closure only where the destination lacks some blob the
catalogue locates, so a destination that holds everything costs one listing
of the located blobs and nothing more; a destination that took the backup
before is asked about the newest alone. A backup it cannot judge is logged
as event 3707 and its record sent. `Hosts.Tests/InSyncClosureTests` holds a
path, a path under a retention policy and a peer that missed two backups,
the older short, each sent the newest record and not the older; the older
record following once the blob is back; both records held back when both
are short; and both sent when both are whole.

### 0199 — a backup is proven where it lands

Built in one slice, tests first. Before it, a sync's sample proved the
newest backup's record and then rotated through the rest of the key space,
sixteen keys a pass, so the blobs a new backup sent were proven only when
the rotation reached them. The full re-read reaches every blob, but a store
or a peer is swept only on a cadence its operator states, and on none by
default; there a blob a backup sent damaged could go unfound for weeks while
the backup read as verified.

**Every blob a backup adds is asked about.** The pass that finds a local
path or a store holding the newest backup whole names the blobs it needs
that the backup last proven there did not (`Agent/NewBackupProof`, from
the catalogue's closure of each), and `Replication/VerificationSampler`
finds them by name in the listing it already reads. They are proven as the
sample's are, beside the rotation and never in its place, and a blob that
does not prove fails the pass, naming it.

**A share a pass, carried to its end.** A pass proves at most 256 of them,
in key order. A backup with more is proven over the passes after it, each
resuming after the last blob proven with none unproven before it, and
`Agent/Scheduler` finds the pair due while a proof is under way. The
ledger keeps the backup last proven and the proof under way
(`Application/DestinationSyncStore`, schema 14).

`Hosts.Tests/NewBackupProofTests` holds it against a local path: a first
backup leaves it proven, staging and direct-ship alike; a damaged blob of a
second backup is found though the sample asks only about the record; a
backup larger than a pass's share is proven over the passes after it, the
pair due meanwhile; and a second backup proves only the blobs it added.

What remains is recorded rather than done:

- ~~a peer's read-back does not yet prove a new backup's blobs~~ — a peer
  is proven too ([Amendment 1](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-1-2026-11--a-backup-is-proven-at-each-peer-it-lands-at)):
  a staging set's peer by the challenge its push already makes, the new
  backup's blobs asked beside the rotation's keys, and a set whose content
  is only at the peer by the read-back over the retrieval session, the
  blobs found among the keys the peer declared
  (`Hosts.Tests/PeerNewBackupProofTests`);
- ~~a pass brought current from the metadata here proves nothing~~ — it
  leaves the backup's proof owed
  ([Amendment 3](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-3-2026-11--a-backup-brought-current-from-the-metadata-here-is-proven-by-the-next-pass)),
  so the pair is due at once and the next pass, reading the destination
  whole by the ledger, proves the backup there
  (`Hosts.Tests/StoreBesideAPeerTests`);
- ~~the status does not say how far a proof under way has got~~ — it does
  ([Amendment 2](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-2-2026-11--the-status-says-how-far-a-backups-proof-has-got)):
  each destination's status row names the backup it was last proven
  through, and a proof under way with how many of the backup's blobs are
  proven and how many are left, counted by each pass that asks
  (contract 1.91, ledger schema 15). The CLI prints it under the row and
  the console draws it on the card, a proof under way as progress
  (`Hosts.Tests/NewBackupProofStatusTests`,
  `Cli.Tests/StatusNewBackupProofLineTests`,
  `Web.DomTests/NewBackupProofDomTests`).

**A failed proof names the backup** ([Amendment 4](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-4-2026-11--a-failed-proof-names-the-backup)). A blob of the backup under
proof that does not prove fails the pass naming that backup, by when it
was taken, as not proven there, and the newest backup proven there; the
ledger keeps the blob (schema 16) and the status carries it (contract
1.92) until a pass proves it (`Hosts.Tests/FailedNewBackupProofTests`).

**The proven blobs outlive a deletion** ([Amendment 5](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-5-2026-11--the-blobs-a-backup-was-proven-through-outlive-its-deletion)).
The record said a proven backup the catalogue no longer holds subtracts
nothing from the next backup's proof, its retention having let it go. But
retention's expiry keeps the backup's row; the catalogue lets a backup go
when a person deletes it. A deletion converges a local path or a peer
first, so the newest backup is proven against the one being deleted, but a
proof larger than a pass's share, or a store converged by its next sync,
outlived the backup, and the next pass asked again about every blob the
two shared. A proof that ends now keeps the names of the blobs its backup
needed there (`Agent/ProvenBlobsStore`, one file per set and destination),
and the next proof subtracts them where the catalogue cannot
(`Hosts.Tests/ProvenBlobsAfterDeletionTests`).

**A rebuilt catalogue re-asks nothing proven** ([Amendment 12](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-12-2026-11--a-rebuilt-catalogue-re-asks-nothing-proven-there-already)).
The kept names were taken away only where the catalogue listed nothing of
the backup proven there, and only a deletion was tested. A catalogue rebuilt
short of that backup's records keeps its row with part of what it needed,
and the next proof asked again about the rest. The proof now takes away the
kept names beside whatever the catalogue lists, and a catalogue rebuilt
without the proven backup is tested end to end
(`Hosts.Tests/ProvenBlobsAfterDeletionTests`,
`Hosts.Tests/NewBackupProofStepTests`).

**A restore's plan says when its backup is not proven where it is read**
([Amendment 6](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-6-2026-11--a-restores-plan-says-when-its-backup-is-not-proven-where-it-is-read)). A plan read through a
destination names it, with where its proof stands, when the backup it
restores is under proof there, no backup is proven there, or it was taken
after the newest proven there (contract 1.93); the wizard says so on the
plan and holds nothing back. A backup proven there, one taken before it, a
plan read from staging, and a destination with no proof recorded are said
nothing of (`Hosts.Tests/RestorePlanProofTests`,
`Web.DomTests/RestoreWizardDomTests`).

**The wizard offers the backup proven there**
([Amendment 7](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-7-2026-11--the-wizard-offers-the-newest-backup-proven-where-the-plan-reads)). Where the warning
names a proven backup the source holds, one action chooses it and returns
to its files with what was ticked still ticked where it holds them, the
output and its policy kept; the next plan is of the proven backup. A
backup the source does not hold is not offered, and a resume offers no
other backup (`Web.DomTests/RestoreWizardDomTests`).

**A drill says when its backup was not yet proven**
([Amendment 8](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-8-2026-11--a-drill-says-when-the-backup-it-drilled-was-not-yet-proven)). A passing drill
proves the files it sampled come back, not that every blob the backup needs
is whole there. A drill of a backup whose proof at the destination had not
ended states that as a limit, beside its other stated limits, with how far
the proof had got and the newest backup proven there; the console draws a
limit as sealed content only where it is (`Hosts.Tests/DrillProofTests`,
`Web.DomTests/NewBackupProofDomTests`).

**The command line reads a destination's copy** ([Amendment 9](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-9-2026-11--the-command-line-reads-a-destinations-copy-and-says-its-proof)).
`restore --from <destination>` reads the run and its plan through that
destination's copy, through the service, as the console's source step
does; the plan prints when its backup is not proven there and names the
restore of the newest backup proven there, holding nothing back. Direct
mode refuses `--from` (`Cli.Tests/GatewayRestoreReportTests`,
`Cli.Tests/RestoreFromCommandTests`).

**A resume reads a destination's copy too** ([Amendment 10](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-10-2026-11--a-resume-reads-a-destinations-copy-too)).
`restore-resume <run> --from <destination>` resumes a run left unfinished,
and plans its resume, from that destination's copy, as the console's
resume reads through the source it chooses; where a resume reads is not
kept with the run. The plan says when the run's backup is not proven
there and offers no other backup, as `restore --resume`'s plan no longer
does either. A destination the service does not declare is refused in its
words, leaving the run as it was, and `--from` beside no run or a letting
go is refused (`Cli.Tests/RestoreResumeVerbTests`,
`Cli.Tests/GatewayRestoreReportTests`,
`Hosts.Tests/RestoreUnfinishedServiceTests`).

**A drill restores the backup proven there** ([Amendment 11](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-11-2026-11--a-drill-restores-the-newest-backup-proven-where-it-reads)).
While the newest backup's proof at a destination is under way, a drill
restores the newest backup proven there, which the destination still
holds, rather than one whose blobs are not yet known whole there. Its limit
says the newest was not yet proven, how far its check had got, and which
backup it restored. Where the newest is proven, nothing is proven yet, or
the backup proven there is gone, it restores the newest as before
(`Hosts.Tests/DrillProofTests`).

**A destination's share is a setting** ([Amendment 13](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-13-2026-11--a-destinations-share-of-a-new-backups-proof-is-a-setting)).
The share of 256 blobs a pass was a constant, the same at a fast local disk
as at a store billed by the request. A destination now states its own,
`new_backup_proof_share` (`Application/DestinationConfiguration`, where
the default now lives too), and each of the three places a pass proves a
new backup asks for it (`Agent/FanOut`). It travels on the destination
descriptor as contract 1.94, the drill cadence's spellings with it: null
keeps it, zero removes it, a negative share is refused. The command line
sets it with `destination-settings --proof-share`, and the console's
destination form carries it (`Hosts.Tests/NewBackupProofShareTests`,
`Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/ClientModeTests`).

**A proof under way says the passes it still needs** ([Amendment 14](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-14-2026-11--a-proof-under-way-says-how-many-passes-it-still-needs)).
With a share each destination states, the blobs left stopped saying how
long a proof would take. A counted proof under way now carries at least
how many more passes it needs, the blobs left over the destination's share
rounded up (contract 1.95), counted by `Agent/ServiceCommandHandler` at
`Agent/FanOut`'s share for the destination. The CLI's line and the
console's card say it; a failed proof, one nothing counted and one that
has ended say none (`Hosts.Tests/NewBackupProofStatusTests`,
`Cli.Tests/StatusNewBackupProofLineTests`,
`Web.DomTests/NewBackupProofDomTests`).

**The bundle carries the share** ([Amendment 15](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-15-2026-11--the-diagnostic-bundle-carries-a-destinations-proof-share)).
A slow proof is what a person sends a diagnostic bundle to have
explained, and the bundle's configuration entry now carries each
destination's share beside its drill cadence and transfer limit, null
where none is stated (`Agent/DiagnosticBundle`,
`Hosts.Tests/DiagnosticBundleTests`).

**A drill says the passes to go** ([Amendment 16](adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-16-2026-11--a-drills-word-on-an-unproven-backup-says-the-passes-to-go)).
A drill's word on a backup not yet proven where it read it said how far
that backup's check had got; a counted check now also says at least how
many more passes it had to go at the destination's share, counted by
`Agent/NewBackupProof` as the status row counts them
(`Agent/RecoveryDrillJob`, `Hosts.Tests/DrillProofTests`).

### 0200 — the last of four

Built in one slice, tests first. NFR-PERF-013's CPU limit was left unbuilt
twice, by 0069 and 0074, because its acceptance is a percentage of a real
machine's processors and a container cannot settle one. That reason was about
the measurement rather than the limit, so the two were separated. The
processor time is read through `Application/CpuMeter`, which the runtime takes
through its options as it takes the pacing clock. The arithmetic over it,
`Application/CpuLimiter`, is then proved by the waits a virtual clock was
asked for, over processor time each test states.

`background_cpu_limit` is a whole percentage of every processor together,
1% to 99%, so on a four-core laptop 25% is a core's worth. What it measures is
the service's own processor time, all its threads together. A thread's time
does not follow an asynchronous job, so nothing finer is portable. Background
work therefore gives way to a person's work as well as to its own; a person's
work is never paced.

The limiter is one for the installation, and every chunk a paced seam moves is
a look at it. The seams are 0074's own: `Application/BackgroundPace` carries a
seam's byte rate and the CPU limiter, either or both, and
`Agent/BackgroundPacing` hands each seam its pace. Processor time is measured
after it is spent, which gives the limiter two rules a byte limiter does not
need:
- What was spent since the last look is owed from that look, so housekeeping
  on an idle service holds nothing back.
- What the limiter owes is remembered for ten seconds, so a person's long
  restore costs the next background chunk at most nine seconds' wait.

Contract 1.97 reports the limit on status beside the byte rates, and the CLI
and the console say it is a share "of this machine's processors". A scan that
reads no content is not looked at.

What is not proved is the real-machine figure: measured agent CPU at or under
30% over sixty seconds under a 25% limit. It is named in the proof page's row
as NFR-PERF-007's throughput is named. Setting the limit through the service,
and the diagnostic bundle's copy of it, are owed to the next slice.

> **2026-11 ([Amendment 1](adr/0200-the-background-cpu-limit.md#amendment-1-2026-11--the-limit-is-set-through-the-service)).**
> Both are built. Contract 1.98 sets the limit with the other installation
> settings: null keeps it, empty clears it, and a refused value lands nothing.
> The CLI's `settings --cpu-limit` and the console's settings card use it, and
> `Agent/DiagnosticBundle` names the limit in the configuration it carries.

> **2026-11 ([Amendment 2](adr/0200-the-background-cpu-limit.md#amendment-2-2026-11--a-walk-is-looked-at-too)).**
> A walk is looked at now: `Agent/PacedFileSystemSource` consults the limiter
> every sixty-four scan events of a background capture, so a run of an
> unchanged tree, which reads no content, is held to the share as well.

### 0201 — the tables wait in the spool

Partly built, tests first. [Q24](open-questions.md#q24--what-a-snapshot-holds-per-object-it-stores)
found a snapshot's memory growing with what it stores, about half a mebibyte
per gibibyte, and the maintainer chose to spill it to the spool. A heap dump
split it three ways: the session's written set, about 92 bytes a stored
record; the uploaded blobs' record tables, about 89; and each file's
references and content ids, about 125 bytes a segment, which the catalogue
reads at the end. This slice takes the record tables out of memory.

`Repository/RecordTableSpill` is a file in the session's spool, opened
exclusively and deleted on close. `Repository/ArchiveSession` writes each
uploaded blob's table there, 61 bytes an entry, and its `ArchivedBlob` keeps a
position and a count. Publication cuts its deltas as it reads blobs
(`Repository/IndexDeltaBudget`), so it holds one delta's entries at a time
rather than the snapshot's. The single-file archive reads its tables back
before its session ends (`Repository/FileArchiver`), because its result
outlives the session. A tree's published blobs, asked for a table afterwards,
say to read the footer. The first spill each session makes removes any spill
no live session holds, which is what a crashed session leaves.

`Repository.Tests/SessionRetentionTests` measures what a session keeps per
stored record over a hundred thousand one-record files: 160.6 bytes before,
78.0 to 78.5 after, against a bound of 128.
`Repository.Tests/SpilledRecordTableTests` holds the tables against their
blobs' footers, the spool empty after a session, the crashed spill removed and
a live one left alone. `Repository.Tests/IndexDeltaBudgetTests` holds the cut
to one blob past the delta it has just made.

The missing half is decisions 3 and 4: the written set, which is what the 78
bytes are, and the files' references.

> **2026-11 ([Amendment 1](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-1-2026-11--the-written-set-waits-in-the-spool)).**
> The written set is built. `Repository/WrittenSet` keeps the claims in flight
> and the records of blobs not yet uploaded in memory, and moves an uploaded
> blob's records into `Repository.Catalogue/SpooledObjectSet`, an SQLite table
> beside the spill. A claim looks there again after taking its place, so a
> record moving between its two looks is not written twice
> (`Repository.Tests/WrittenSetTests` holds the reuse). There is no filter in
> front of it, because a point lookup costs microseconds. A session now keeps
> 1.7 bytes per stored record, against a bound of 16. The files' references
> are what remains.

> **2026-11 ([Amendment 2](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool)).**
> The files' references are built, and with them every decision. Once a tree
> snapshot has written a captured file's manifest, `Repository/ArchiveSession`
> writes the file's references to the same spill and lets its content ids go,
> since nothing reads them again, and
> `Repository/SnapshotPublication` keeps the file's result with them there.
> The catalogue reads them back as it records each file, and
> `Repository.Tests/SpilledReferenceTests` holds that damage to the content
> still reaches every file. Afterwards a file's references say to read its
> manifest. A tree snapshot now keeps 1.0 byte per referenced segment where
> it kept 81.0, against a bound of 16 (re-measured 2026-11-28 once the
> publication's frames had unwound; first read as 3.8 and 84.0). What still grows is outside the
> decisions and stays with Q24: a file's own references while it is archived,
> about 80 bytes a segment of that file, and each captured file's result, about
> 652 bytes a file until the snapshot publishes (first read as 1.2 KB).

> **Amendment 3 (2026-11-28).** A file's own references and content ids now
> wait in the spill as it is archived. `Repository/ArchiveSession` archives
> every file into `Repository/SpooledList`, which holds 65,536 of each in
> memory and appends each full chunk to the spill, which holds content ids
> now too, and reads back a chunk at a time in order. The manifest is encoded,
> and a large file's runs are cut, from the lists read that way, so a file of
> any size costs a session one chunk. `Repository/FileArchiver`, whose result
> outlives its session, copies the lists out first. A file's archive keeps
> 0.04 bytes per segment where it kept 159.9; `Repository.Tests/SpooledReferencesTests`
> reads the lists back in order and by index across every chunk's edge. A
> file's holes, given by the scanner as one list, and each captured file's
> result stay with Q24.

> **[Amendment 4](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool) (2026-11-28).**
> Each captured file's catalogue facts now wait in the spool. The published
> tree snapshot counts its files, those taken unchanged and the bytes
> archived, and the service, the command line and the log read the counts;
> the tests read what a snapshot captured from its trees and manifests
> (`Repository.Tests/ArchiveTestHarness`). As the walk in
> `Repository/SnapshotPublication` publishes each version it creates, it
> writes to `Repository/CapturedFileLog`, beside the spill, what the
> catalogue records of the version and the objects it needs, in blocks, and
> keeps nothing of the file; the projection reads the log back once.
> `Repository/ManifestBuilder` spills its metadata blobs' record tables
> through `Repository/ArchiveSession`. The spill after a manifest is written
> is gone, since nothing keeps a file's result to need it. A tree snapshot
> keeps 0.6 bytes per captured file where it kept 995.6;
> `Repository.Tests/CapturedFileLogTests` reads the log back across blocks,
> past what is left unread, and holds it to the session's life. Still with
> Q24: what the walk itself holds for each file until the snapshot publishes,
> about 320 bytes a file in a probe, each folder's entries for the catalogue
> among it and most of it not yet traced; and a file's holes.
>
> *2026-12-11:* the log is gone ([ADR-0236](adr/0236-a-publish-records-its-file-versions-beside-the-walk.md)). The walk
> hands each version it creates to `Repository/VersionWriter`, which records
> it in the live catalogue beside the walk, with at most 4 096 versions and
> 65 536 objects of their contents waiting; `Repository.Tests/VersionWriterTests`
> holds the bounds.

> **[Amendment 5](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-5-2026-11-28--a-tree-snapshots-walk-keeps-its-hints-and-folders-in-the-spool) (2026-11-28).**
> What the walk holds per file is built. `Repository.Tests/SessionRetentionTests`
> reads the heap through the job's pause gate a quarter of the way through a
> walk of 20,000 files and three quarters of the way, so what the walk takes
> once is not counted: 214.9 bytes a file, each created version's hint and
> each folder's entries. The hints wait in `Repository.Catalogue/SpooledHintSet`,
> an SQLite table beside the spill, a key claimed for two versions naming none,
> and `Repository/ManifestBuilder` packs them as they are read back in order.
> The folders wait in `Repository/CapturedFolderLog`, which the catalogue reads
> back once. The walk now holds nothing that grows with its files;
> `Repository.Tests/SpooledHintSetTests` and
> `Repository.Tests/CapturedFolderLogTests` hold both read back. Tens of bytes
> a folder stay, its trees' identifiers and access time, and a file's holes
> stay with Q24.

> **[Amendment 6](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-6-2026-11-28--a-files-holes-are-found-as-the-archive-reaches-them) (2026-11-28).**
> A file's holes are built. A scan entry's holes are an enumeration
> (`Filesystem/ScanModel`), which the local source's
> `Filesystem.Local/SparseProbe` finds in the file as the archive asks, so
> neither the counting pass nor a file the walk does not archive is probed.
> `Repository/ArchiveSession` takes them one at a time, holds each to the
> scanner's contract as it comes, archives a file with none dense through the
> staged pipeline, and keeps them as it keeps a file's references, a chunk in
> memory and the rest in `Repository/RecordTableSpill`; the manifest takes
> them from `Repository/ArchiveResult`. `Filesystem.Tests/ScannedHolesTests`
> measures a scanned entry of a real sparse file at 0.1 bytes a hole, where
> it was 16.1, where the file's allocated size says the filesystem kept its
> holes; `Repository.Tests/SpooledHolesTests` reads them back across each
> chunk's edge and finds a malformed one as it comes; and
> `Repository.Tests/LocalTreeBackupTests` restores a real sparse file byte for
> byte. Tens of bytes a folder stay with Q24.

> **[Amendment 7](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-7-2026-11-28--a-tree-snapshots-walk-keeps-its-trees-and-their-access-times-in-the-spool) (2026-11-28).**
> What the walk keeps per folder is built. The identifier of every tree it
> writes and the access time each head states wait in two lists
> `Repository/ArchiveSession` makes, a chunk of 1,024 in memory and the rest
> in `Repository/RecordTableSpill`, and the catalogue reads them back as it
> records them. `Repository.Tests/SessionRetentionTests` read 36.5 bytes a
> folder over 20,000 folders and now reads nothing growing with them, to
> within the twenty or so bytes a folder the suite's open blobs move it by;
> `Repository.Tests/SpooledWalkTests` holds the chunk, reads both lists back
> across each chunk's edge, and backs up more folders than two chunks with
> every tree, the error manifest and every access time in the catalogue.
> Still with Q24: a folder taken as the snapshot before held it is read from
> the catalogue whole, with everything below it, and kept until the walk ends.

> **[Amendment 8](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-8-2026-11-28--a-folder-taken-as-the-snapshot-before-held-it-waits-in-a-spool) (2026-11-28).**
> A folder taken unwalked is built. `Repository.Catalogue/Catalogue` reads it
> into a sink in the one read the decision makes, and `Repository/FolderReuse`
> writes it to a `Repository/ReusedFolderSpool`, a file of the run's that goes
> when the run does, keeping only where it starts; the walk reads it back a
> folder at a time. `Repository.Tests/SessionRetentionTests` read 104.6 bytes
> for each entry a run told what changed took unwalked, and now reads 2.6;
> `Repository.Tests/ReusedFolderSpoolTests` holds the spool, and
> `Repository.Tests/FolderReuseTests` that none outlives a run. Every cost
> Q24 named is built, and it is closed: the 1.1 MiB the 32 GiB memory gate's
> live set grew by between its halves is the chunk of its one file's
> references Amendment 3 holds, which stops at 65,536 segments.

### 0202 — the wire of format 8

Built, tests first. [Q25](open-questions.md#q25--the-largest-file-one-manifest-can-describe) found that one manifest describes at most about 343,000 segment references, and the maintainer chose to chain file manifests. A tree's chain names each link's successor, so it is written from the tail; a file's references are not known until the file is read, so the manifest lists its runs instead, and is written after them.

`Repository.Format/Manifests/ReferenceRunCodec` encodes and decodes a run, which covers its stretch of the file exactly and holds at most 262,144 references and holes, and checks a file's runs against the manifest that lists them: from 0, each where the one before ended, to the file's length, each but the last full. `Repository.Format/Manifests/FileVersionManifestCodec` reads and writes key 15, and refuses it on anything but a file, with fewer than two runs, or beside references of the manifest's own. `Domain/FormatVersions` defines format 8, and `FormatLimits` still says this build reads and writes up to 7: a reader that did not follow a file's runs would restore a short file, so format 8 becomes readable only once every reader does.

The readers that keep and trace a version's content follow its runs. `Repository.Format/Manifests/ReferenceRunReader` reads a version's runs one at a time in its order, holding each to the manifest as it arrives, so a reader holds one run's references however many the file has, and a run that does not read is damage that names it. The collector's mark (`Retention/StagingMark`) keeps every run and every segment the runs name, and a run that will not read makes the walk unwalkable, so the pass deletes nothing. The catalogue's projection (`Repository/CatalogueProjector`) and forensic rebuild (`Repository.Catalogue/Forensic/ForensicRebuilder`) record what a run names as content its version needs, so damage there is traced to the file. The tests build their snapshot by hand, since nothing writes runs yet: one file of two runs, the first full with its first segment and 262,143 one-byte holes.

The restore and verify engines read a version's content through its runs. `Repository/RestorePart` gives a file's pieces a stretch at a time, its own or each run in turn, so `Repository/RestoreEngine` and `Repository/VerifyEngine` hold one run's pieces however many the file has. A run that will not read or does not follow refuses the restore, which puts nothing down, so a large file is never restored short. A kept part is taken up across runs, cut back only where taking up stops; and a file emitted with its holes is copied from where its data is, adjacent segments as one range, rather than from its pieces walked again, which would read every run twice. The hand-built snapshot is `ReferenceRunHarness`'s, shared by both slices' tests.

What a restore plans reads a file through its runs too. `Repository/RestorePart` measures a file once, a run at a time, for the bytes it writes and what a kept part holds of it, so a large file's runs are read once a plan rather than once a question; `Restore/RestoreSpace` and `Restore/RestoreBlobSet` ask it, and the plan probe reads a file's runs as it reads its manifest, needs their blobs and those of the segments they name, and cannot reach a file a run or one of its segments has gone from. The probe's cache of metadata records holds runs among what it reads as manifests: without that, every run read as absent and a healthy run file was a path no plan reached. The recovery tool (`Recovery/RecoverySession`), which keeps a reader of its own, reads a file's runs through the same check every product reader uses, and inspect-manifest names a manifest's runs and decodes a run.

Format 8 is what this build creates and reads. `Domain/FormatLimits` creates and reads up to 8; `Repository.Format/Descriptor/RepositoryDescriptorCodec` adds feature `0x0008`, `reference-runs`, which a format-8 descriptor must list and no earlier one may, so a reader that predates it refuses a format-8 repository by name rather than reading a large file's manifest as a file of nothing; `Repository/RepositoryLifecycle` lists it. The committed `fixture-repository-v8` is format 7's fixture at format 8 with one file more, `fixture-runs.bin`, whose manifest lists two runs: the first holds a segment and 262,143 one-byte holes, which is full, and the second a segment. It is 2.1 MB, most of it that run, uncompressed as every manifest is.

The writer writes runs. `Repository.Format/Manifests/ReferenceRunCodec` holds the rule alone: a file of 262,144 pieces or fewer is cut into no runs and stays one manifest, and a larger one into runs of its references and holes in file order, each but the last full, made one at a time. A manifest that lists runs holds no pieces for its encoding to hold to its length, so the cut does: pieces that end short of it, or past it, are refused before the last run is given. `Repository/SnapshotPublication` passes every captured file's manifest through it at format 8, appending each run as a metadata record before the next is cut and the manifest listing them after; below format 8 nothing changes, so a file too large for one manifest is still recorded as too large there. The catalogue the publication writes records a file written in runs as needing its runs as well as its segments. A rename rewrites the prior manifest without reading the file, and a manifest that lists runs names none of its segments, so `Repository.Catalogue/Catalogue` records the renamed version as needing what the version it was rewritten from is recorded as needing, in one statement that holds nothing in memory. The tests build their files of one-byte stretches of data with a one-byte hole after each, which reach 280,000 pieces from as many bytes.

The runs are cut from references that wait in the session's spool as the file is archived (ADR-0201 Amendment 3), read back a chunk at a time, so a large file costs one chunk of its references and one run while its runs are written. A restore's receipt names the copies a large file's segments were read from too. `Restore/RestoreExecutor` gathered a file's read-around from the objects its manifest names, which for a manifest that lists runs are its runs and none of its segments. When the restore read anything around, it now walks the file's runs again for the segments it read from another copy, so `Repository.Tests/EndToEnd/ReadAroundTests` finds the spare named on a run file whose segment was rotted in its own store. Every decision of ADR-0202 is built.

### 0223 — the wire of format 9

Q29 was decided as (b). A record's cleartext header stated `logical_length`, so a store read the exact size of every file of one segment. From format 9 the field holds zero. `Repository.Format/Records/RecordHeader` parses a header by its container's stamp: a format-9 header that states a length is damage, and an earlier header that states none is damage as before. The containers are stamped 9, because the header is parsed before any key is held, and the stamp is associated data, so a format-9 record cannot be presented as format 3's.

A read needs the length from an authenticated source. `Repository.Packing/BlobReader` takes it from the footer's record table when it holds the footer. Reading by an index entry's span alone, it takes it from the opened payload, as `Repository.Packing/RecordFraming` says: the stored length for a record stored as it is, and the content size its frame states for a compressed one, which `Repository.Format/Compression/ZstdSegmentDecompressor` reads from the frame header (RFC 8878 §3.1.1.1). A frame that states none is refused there. Either way the length is held to 1 byte to 64 MiB before anything is allocated. That bound is new for every container: a span read used to size its buffer from the header's length, which is not associated data, unchecked.

`Repository.Packing/BlobWriter` writes format-9 headers stating nothing, and its resume walk recovers each length from the payload it opens to prove the tag. It copies a sealed record only into a container of the record's own stamp: the stamp is in the record's associated data, so a format-3 record copied into a format-9 blob would never open again. `Repository/BlobCompactor` therefore keeps one destination per stamp. A read before the envelope takes the stamp a header implies, a stated length meaning 3 and none meaning 9, which the tag checks, so an upgraded repository's older blobs cost no extra read.

Held by `Repository.Tests/Packing/UnstatedRecordLengthTests`, `Repository.Tests/Packing/BlobCompactionTests`, `Repository.Tests/EndToEnd/RecordHeaderLengthTests`, `Repository.Tests/Format/RecordHeaderTests`, `Repository.Tests/Format/ZstdSegmentCodecTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests` and `Domain.Tests/FormatVersionsTests`. The service's notices named the creation default as the newest format this build writes; with the two apart they name format 9, and the upgrade verb, which moves a set to the creation default, says so. Format 9 as the format this build creates and upgrades a set to, its committed fixture, a records-v9 conformance vector and a fuzz seed are the next step. What format 9 does not hide: a record stored uncompressed shows its plaintext length as its stored length, so a file of one segment that does not compress still shows its size (Q10), and standalone records keep stating theirs.

Format 9 is the default now. `Domain/FormatLimits` creates at 9, equal again to the newest format this build reads, and the service's upgrade verb moves a set to it. The committed `fixture-repository-v9` is format 8's repository written at 9, generated once: its metadata records are compressed where the threshold says it saves, as the product's are, so it holds what format 9 changes — records whose length only the footer and their own frames state — beside `fixture.bin`'s incompressible segments, whose stored length is their size. `Repository.ConformanceTests/FixtureRepositoryV9Tests` reads every record of it by its span alone and holds each length to the footer's. `records-v9.json`, from the specification's own generator and its own reading of RFC 8878, frames one record both ways and pins the content size a set of frame headers state. The fuzzer starts from a format-9 header and from a frame. Q29 is closed.

### 0224 — the wire of format 10

Q10 was decided as (b): Padmé padding for every set in a repository. From format 10 a writer stores every record it frames in a blob under compression profile `zstd-padme-v1`. `Repository.Format/Compression/RecordPadding` holds the rule. A frame of `f` bytes is stored at `f` when `f` is a Padmé length, and otherwise at the Padmé length of `f` and a skippable frame's eight-byte header, with one skippable frame of zeroes before the frame filling the difference. A record that compressed keeps its frame; one stored as it is is framed raw, single-segment, with blocks of at most 128 KiB, so the length a read by span needs is still inside the ciphertext.

`Repository.Packing/BlobWriter` pads when the factory that opened it was told the repository is at format 10, which `Repository/ArchiveSession` and `Repository/ManifestBuilder` tell it, so data and metadata records are padded alike. It assembles a padded payload where the ciphertext goes and seals it there in place. It leaves a record stored as it is whose length is a power of two of at least 64 KiB, every full segment, under `none`, because framing would carry it to the next length. A record whose padded length would pass 64 MiB is stored unpadded. It counts the most a payload could be stored as when asked whether a record fits, and a resumed spool goes on padding.

`Repository.Packing/BlobReader` reads a padded record by its footer, by its span and before its envelope. It holds the padding to the rule before decompressing: one skippable frame of zeroes under magic `0x184D2A50`, or none, at exactly the frame's padded length. `Repository.Packing/RecordFraming` finds the frame's content size the same way for a read by span and for the resume walk. `Repository.Format/Records/RecordHeader` refuses the profile in a container whose headers state their lengths.

The containers are format 9's: a padded record says so by its profile, so a read before the envelope is unchanged, and a record moves between format-9 containers as before. `Repository.Format/Descriptor/RepositoryDescriptorCodec` adds feature `0x000A`, `padded-records`, which a format-10 descriptor must list and no earlier one may, and `Repository/RepositoryLifecycle` lists it.

Held by `Repository.Tests/Format/RecordPaddingTests`, `Repository.Tests/Packing/PaddedRecordTests`, `Repository.Tests/EndToEnd/RecordHeaderLengthTests`, `Repository.Tests/Format/RecordHeaderTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Domain.Tests/FormatVersionsTests` and `Domain.Tests/ProfileTests`. What format 10 does not hide: a larger file's record count, the timing and volume of a backup, records written before an upgrade, and standalone records.

Format 10 is the default now. `Domain/FormatLimits` creates at 10, equal again to the newest format this build reads, and the service's upgrade verb moves a set to it. The committed `fixture-repository-v10` is format 9's repository written at 10: its metadata records are compressed as format 9's are and then padded, `fixture.bin`'s last segment of 3 392 bytes is framed raw and padded to 3 456, and its three full 64 KiB segments are left as they are. `Repository.ConformanceTests/FixtureRepositoryV10Tests` reads it: the descriptor names format 10 and its eight features, every blob is stamped 9, every record is at a Padmé length but exactly the full segments, and every record reads by its span alone through its padding and restores. `specifications/repository-format/conformance/vectors/records-v10.json` derives Padmé, the padded-length rule, raw frames, padded payloads, five refused mutations and a padded header from the specification alone, and `Repository.ConformanceTests/RecordFramingV10ConformanceTests` drives the code through it. `Repository.FuzzTests/ParserFuzzTests` fuzzes a padded payload and a padded header. Q10 is closed.

A reader takes a raw frame without the decoder ([Amendment 1](adr/0224-format-10-a-records-stored-length-is-padded.md#amendment-1-2026-12--a-reader-takes-a-raw-frame-without-the-decoder)), the first change [ADR-0235 Amendment 5](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-5-2026-12--what-still-separates-format-12-from-format-2-attributed) named. A padded record whose content did not compress is one raw frame of the shape a writer gives it, which decodes to its blocks' content laid end to end. `Repository.Format/Compression/RecordPadding` copies that content out where the frame is exactly that shape and states the record's length, checking every header against what the frame and the plaintext hold before it reads or writes by it, and declines every other frame. `Repository.Packing/BlobReader` takes a padded record's frame through it outside the decoder's lock, which guards the one zstd context the copy does not use, hands the decoder what it declines as before, and counts what it took. `Repository/RepositoryReader` sums the count and `restore-rate` prints it. Held by `Repository.Tests/RawFrameCopyTests`, `Repository.Tests/RawFrameReadTests`, `Repository.Tests/RestoreBreadthTests` and `Repository.FuzzTests/RawFrameCopyFuzzTests`; nothing on the wire changes. Measured over ten rounds of `restore-rate`'s restore of 80 000 small files, alternated with the build before it and with format 2, it does not move format 12's restore beyond its noise, +0.05 s (−0.99 to +1.05). Alone, the decoder read a raw frame of 8 000 bytes about as fast as a copy, 92 ns against 53; what a padded record costs a reader is the plaintext it allocates beside the opened payload, 0.9 to 1.0 µs, which the copy keeps, so the restore still allocates 45.3 KiB a file against format 2's 35.7.

A reader opens a record into a buffer it rents ([Amendment 2](adr/0224-format-10-a-records-stored-length-is-padded.md#amendment-2-2026-12--a-reader-opens-a-record-into-a-buffer-it-rents-and-clears-it)), the first of the two ways Amendment 1 left. `Repository.Packing/BlobReader` opens a padded or compressed record's payload into a buffer rented from a pool, copies or decodes its content out, and clears the buffer over what it asked for before handing it back, on every outcome, since the buffer held what was decrypted and the pool is shared. A record stored as it is opens into its plaintext and rents nothing. Held by `Repository.Tests/OpenedPayloadBufferTests`: a padded read of 8 000 bytes allocates what an unpadded one does, 86 928 bytes against 86 736, where it allocated 95 144; a recording pool sees every rented buffer back, cleared, for a read, a decoder refusal, a padding refusal, a mismatch and a failed authentication. Over ten alternated rounds of `restore-rate`'s restore of 80 000 small files at format 12, the restore allocates 36.5 KiB a file against 44.7, as format 2 does, with its time within noise, a median of −0.02 s a round (−0.91 to +1.19). The collector ran fewer times and paused a median of 0.13 s longer; that is not attributed.

### 0225 — a peer connection not established within thirty seconds is not reachable

Nothing bounded how long establishing a peer connection could take, so an address that accepted a connection and never answered held the dial until the service stopped. The pair's later syncs were folded into the one that never ended, and its row kept whatever it last said, in sync included. The alternate-site test met it on a Windows runner when site B's released port went to a process that did not speak TLS.

`Protocol/PeerTlsConnection` holds the establishment deadline, thirty seconds, and puts it on the dial, its connect and TLS handshake together, and on the TLS accept. `Protocol/PeerSessionDriver` puts it on authentication and the hello, dialled or accepted, and on the opening frame a listener waits for, which `Agent/RemoteServiceListener` now reads through it. A step past the deadline is an I/O failure that says which step did not complete and names the deadline; a dialler already reads one as a peer not reachable, so the fan-out records the pair unavailable and lets the pair go. Nothing is sent to the other end, and a caller's own cancellation is still a cancellation. A test shortens the deadline for its own flow; nothing in production does.

Held by `Protocol.Tests/PeerEstablishmentDeadlineTests` and `Hosts.Tests/PeerEstablishmentDeadlineTests`. A session once open is not bounded by the deadline, and nothing limits how many connections a listener accepts.

**Amendment 1 (2026-12).** Nothing limited how many connections a listener accepted, so a stranger could hold as many as the process had descriptors for, thirty seconds each. `Agent/EstablishmentLimit` now gives a listener sixty-four places for connections not yet established, eight of them for one source. A source is an IPv4 address, mapped into IPv6 or not, or an IPv6 address's sixty-four-bit prefix. `Agent/RemoteServiceListener` takes a place for each arrival before reading from it, and lets it go once the session is open or the connection ends. An arrival with no place is closed at once, before TLS, which its dialler reads as a peer not reachable. The listener logs the first arrival it closes and, once it holds one again, how many it closed meanwhile. Held by `Hosts.Tests/PeerEstablishmentLimitTests`, six mutants of the listener and the limit each killed. Open sessions are not limited ([Amendment 1](adr/0225-a-peer-connection-not-established-within-thirty-seconds-is-not-reachable.md#amendment-1-2026-12--a-listener-holds-at-most-sixty-four-connections-not-yet-established-eight-from-one-source)).

### 0226 — a record's key is sealed with a share prepared ahead

Since format 3 every data record seals its own key, and each seal made a fresh X25519 keypair and agreed it with the repository's sealing key on the archive session's ordered stage, where nothing runs beside it. For small files that was most of the stage: `rebuild-rate`'s 8 000 files ten times over published in 42 to 45.5 s at formats 3 to 10 against 30.0 to 31.5 at format 2, and a scratch build that skipped the seal took 34.1 to 35.4.

`Repository.Crypto/PreparedSealingShare` makes the ephemeral key and its agreement before the seal, keeps the public share and the agreed secret, and seals once; `Repository.Crypto/ContentSealing` seals a content key with one into a destination and spends it, and refuses a spent share or one made for another key. `Repository.Crypto/SealingSharePool` keeps up to its depth ready on a producer of its own and makes one at the take when none is ready, so the taker never waits. `Repository.Packing/BlobWriter` takes each data record's share from the pool it is given, created or resumed, through `Repository.Packing/SealedRecordKey`, and refuses a pool made for another key before its spool exists. `Repository/ArchiveSession` opens one pool of 64 with its first writer that seals per record and disposes it after its last. The bytes, the format and the reader are unchanged.

The same publish took 32.1 and 33.4 s, against 45.0 and 44.3 before, run alternately, and 294.5 s against 412.2 at 80 000 files, where format 2 took 286.1; 1 383 of the smaller run's 80 000 shares were made at the take. Held by `Repository.Tests/PreparedSealingShareTests`, `Repository.Tests/SealedRecordKeyTests` and `Repository.Tests/RelocatableBlobTests`.

### 0227 — a restore asks the catalogue where a record is once

A restore reads each record from where the catalogue says it is ([0068](adr/0068-the-catalogue-directed-restore-read.md)), and `restore-rate` found it asking five times a file. The read ahead asked for a file's manifest and the read asked again; the read ahead asked for its segment, the file's own prefetch asked again, and the read a third time. Each lookup ran two queries, one over every location for rule 3 and one over the live ones, each compiled anew. At 80 000 small files that was 402 500 lookups and 24 to 25 s of a 38 to 44 s restore.

`Repository.Catalogue/Catalogue` now resolves a location with one query held for its life, ranking the winner among all of an object's locations and among the live ones from the same rows, and decides rule 3 as before. `Repository/RememberedLocations` holds up to 8 192 answers, the oldest let go first, and nothing the source could not answer; `Repository/RepositoryReader` asks its location source through it, and forgets it when given a new source. A remembered location is a hint as the catalogue's was: a stale one fails its fast read and the footer answers.

The same restore asks 161 250 times, in about a second, and takes 21.0 to 21.1 s at format 10 and 12.6 to 12.7 s at format 2, against 43.9 to 44.5 and 38.0 to 38.6. Held by `Repository.Tests/CataloguePreparedCommandTests`, `Repository.Tests/RestoreBreadthTests` and `Repository.Tests/RememberedLocationsTests`. Format 10's remaining 8.4 s over format 2 is the record-key opens on the serial path.

### 0228 — a restore opens record keys ahead of their reads

With the catalogue asked once a record ([0227](#0227--a-restore-asks-the-catalogue-where-a-record-is-once)), a restore of 80 000 small files took 21 s at format 10 and 12.6 s at format 2. The difference was each format-3 data record's key, an X25519 agreement opened at its read, one at a time, on the restore's serial path.

`Repository/RepositoryReader` now hands `Repository.Packing/SealedContentKeyOpener` the shares of the format-3 data records its read ahead fetched. A record is taken to carry one where its blob's envelope, or with none in hand every envelope the reader framed, says format 3 or later. The opener opens them together across the processor and holds each key, at most 8 192 and the oldest let go and zeroed first, for the read that asks with the same share. A share that does not open, or another share for the object, is opened at its read as before, so nothing a read says changes. A key already held is not opened again, and the opener zeroes what it holds when disposed.

The same restore takes 15.6 to 15.8 s at format 10, every record's key opened ahead, against 21.1 to 21.8 s; format 2 did not move. Held by `Repository.Tests/RecordKeysOpenedAheadTests` and `Repository.Tests/RestoreBreadthTests`.

A read ahead asks for a held key by object before finding its share ([Amendment 1](adr/0228-a-restore-opens-record-keys-ahead-of-their-reads.md#amendment-1-2026-12--a-read-ahead-asks-for-a-held-key-by-object-before-finding-its-share)), the second change [ADR-0235 Amendment 5](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-5-2026-12--what-still-separates-format-12-from-format-2-attributed) named. Each file's own prefetch comes after the read ahead that opened its keys, and it used to locate each record, slice its share and hand it to the opener only for the opener to find the key held. `Repository.Packing/SealedContentKeyOpener` now says by object whether it holds a key, taking none, and `Repository/RepositoryReader` asks it before locating a record; what a key is given to is decided at its read, unchanged. The reader counts the shares it found and the keys it found held, and `restore-rate` prints them: at format 12 a restore of 80 000 small files finds each of its 80 000 shares once, where it found each twice. Measured in place first, in two scratch builds: every key a file's own prefetch asked about was held, and asking first took 0.79 to 0.82 µs a file off the 2.1 its step took, about 0.8 of the 1.8 expected, because in place the lookup under the opener's lock cost most of what asking with the share had. Ten rounds of `restore-rate` alternated with the build before it and with format 2 moved format 12's restore by −0.08 s (−1.80 to +1.46), within noise; the restore allocates 44.85 KiB a file where it allocated 45.30. Held by `Repository.Tests/RecordKeysOpenedAheadTests` and `Repository.Tests/RestoreBreadthTests`.

### 0229 — small files are archived several at a time

The maintainer chose this direction once the small-file costs left on the serial path were each a tenth of a file or less. A tree snapshot still publishes one file after another. On four cores, `restore-rate`'s publish of 80 000 files of 8 000 bytes keeps 2.05 cores busy at format 10 and 1.38 at format 2, which is the headroom concurrency has.

The record states what must hold before files overlap:
- the two blob writers each take one append at a time across files (**built**);
- the walk records each file in walk order, and closes a folder only after its files (**built**);
- a claim its file never appends is released, and a file that reuses another in-flight file's claim waits for that claimant's append (both **built**);
- progress keeps a budget per file in flight (**built**);
- a small file in flight rents buffers at the small-file bound (**built**);
- a pause waits for the files in flight (**built**).

Its [Building it](adr/0229-small-files-are-archived-several-at-a-time.md#building-it) section orders the slices: the shared state first, with files still one at a time; then the walk's window; then the measurement.

The writers' locks came first. The session's data writer and the manifest builder's metadata writer each hold a lock across a blob's open, a record's append and a blob's seal, and nothing longer. Before it, 64 files archived at once through one session failed on every run tried. The record cipher refused concurrent use, and one append's seal disposed a writer another append was using. Two hundred manifests appended at once through one builder failed the same ways. Both now read back as their bytes from blobs that load, held by `Repository.Tests/EndToEnd/FilesAtOnceTests`. The walk still archives one file at a time, so nothing yet takes the lock against anyone.

Releasing claims came next. It fixed a fault that needed no concurrency. A session claims a segment before compressing it, so that a second copy in flight is reused rather than written twice, and nothing released a claim. A staged file that failed partway kept every later segment it had claimed, because its producer goes on preparing after the barrier has seen the failure. A later file holding one of those segments took it as written. One way in is the dedup gate's read-back of another writer's copy failing on the store. Now a claim is released when its preparation fails after the claim, when the barrier drains it after the file's failure, or when its append fails. A record already appended stays. Held by `Repository.Tests/EndToEnd/UnwrittenClaimTests`.

Then a reuse that waits for its claimant. A claim refused because another file holds it and has not appended it marks the reuse as waiting. The file waits for those segments once its own appends are done, never inside one. It finishes after the claimant appends, and is told its claimant failed if the claim is let go. Before it, a file reusing another in-flight file's claim finished at once. Held by `Repository.Tests/EndToEnd/ClaimantWaitTests`.

Then progress per file. `BeginFile` hands each file its own share of the count, which its archive charges and its end closes, where the tally had kept one current file's budget. A segment waiting on a claimant counts where the claim is appended or let go. Held by `Repository.Tests/EndToEnd/FilesInFlightProgressTests`: sixteen files archived at once count every byte they hold. With one share handed to every file, the same test counted 198 605 of 894 168 bytes.

Build 1 ended with the walk's own split. A leaf's capture returns its outcome, its own archive included, and the walk records it, so a capture touches nothing of the walk's; the walk's last-archive slot is gone. Nothing a walk records changed. The walk still archives one file at a time: build 2 is its window.

Build 2 is the walk's window. A small file whose content changed is started in flight, up to the concurrency setting of them. Its prior version and ancestor are found on the walk first. When the window is full, the oldest file in flight is recorded first. Any other event records every file in flight before it is handled, so a folder closes after its files. A file told its claimant failed is captured again, alone, once the files before it have finished. Held by `Repository.Tests/EndToEnd/WalkWindowTests`. Small files are read several at a time. A snapshot at concurrency 4 holds the root tree, error manifest, failures in walk order, file counts and next snapshot that concurrency 1 gives. A pause asked while files are in flight records them before the run parks. A small file with alternate streams is captured alone, since a stream that cannot be archived is recorded on the walk as it is met.

The full suite found three faults the window exposed, each now fixed under a test of its own:
- **The walk's descriptor.** On Linux and macOS the walk holds a descriptor for the file it names and closes it as it moves on, so a file read after that fell back to its name. A file held without sharing, and one unlinked under the reader, failed. Now `Filesystem/ScanModel` has a source detach the entry while the walk is on it: the local source duplicates the descriptor, and a source that cannot detach gives the name rather than share a descriptor it will close. Held by `Filesystem.Tests/LocalScanTests`.
- **A file's end in the progress tally.** A file's end was every record appended when it was recorded, later files' included, and ends counted in walk order. At a blob's edge a file counted a blob late, and the files counted and the bytes counted named different files. Now a file in flight ends after its own last record and counts once that is acknowledged. Held by `Repository.Tests/EndToEnd/FilesInFlightProgressTests` and `Repository.Tests/EndToEnd/BackedUpProgressTests`.
- **A failed metadata put.** The manifest builder kept the writer it had sealed when the put failed, and the next file in flight appended to it and failed as a disposed object, not in the store's words. Now the builder throws the failure to every append and flush after it. Held by `Repository.Tests/EndToEnd/SharedWriterFailureTests`.

§7's buffers came last. A file in flight was read through the policy's segment reader into buffers of the largest segment, which under cdc-v1 is the maximum. Now it is read as the one segment it can be, by a reader holding at most the bound, into a pool of the session's of that size. A file that reads longer grew after it was scanned. It is refused before anything of it is claimed, and the walk captures it again alone. Held by `Repository.Tests/EndToEnd/SmallFileBufferTests`: sixteen files in flight under cdc-v1 hold no more than two buffers of the 8 KiB minimum each, where renting at the 512 KiB maximum failed it. `Repository.Tests/EndToEnd/WalkWindowTests` holds that a file that grew is captured as one at a time captures it, and that cdc-v1 snapshots are the same at concurrency 1 and 4.

Then the measurement ([Amendment 1](adr/0229-small-files-are-archived-several-at-a-time.md#amendment-1-2026-12--what-the-window-bought)). `restore-rate` takes the publish's concurrency. Its publish of 80 000 files of 8 000 bytes is unchanged at concurrency 1. At the default of 2 it is about a fifth faster at both formats. At 4 it is more than a quarter faster at format 10 (medians 16.3 to 11.6 s) and two fifths at format 2 (13.9 to 8.6 s). It keeps 2.4 and 2.2 cores of 4 busy. What bounds it next is the work done once a file on one thread, the walk's and the writers' appends, which is not yet attributed.

Then the attribution ([Amendment 2](adr/0229-small-files-are-archived-several-at-a-time.md#amendment-2-2026-12--what-holds-the-small-file-publish)), and it is neither. The engine times the publication's last step, projecting what was published into the live catalogue, as its own instrument, and `restore-rate` prints it. Held by `Repository.Tests/EndToEnd/TelemetryPrivacyTests`. At concurrency 4 and format 10 the walk runs at 3.0 to 3.1 cores of 4: it is processor-bound. Its own work is about 20 µs a file. A scratch build that sealed each data record before the data writer's lock cut the lock's wait from 79–90 to 14 µs and the publish did not move. Neither did windows of 8 and 16. About 30 % of the walk's processor is the X25519 share each data record is sealed with. After the walk, the projection takes about 2 s at every setting, on one thread: 18 to 19 % of the publish at concurrency 4.

Then the stream a file is read through ([Amendment 3](adr/0229-small-files-are-archived-several-at-a-time.md#amendment-3-2026-12--a-file-the-walk-reads-keeps-no-buffer-of-the-streams-own)). `Filesystem.Local/LocalFileSystemSource` opened every file the walk reads with the platform's default stream buffer of 4 KiB, though every reader reads into a buffer of its own. A buffered stream makes its buffer at the first read shorter than itself, and a small file always has one: the read past its end that tells a file in flight it did not grow. It now opens a file, by descriptor or by name, and an alternate stream with no buffer of the stream's own. Held by `Filesystem.Tests/OpenedFileBufferTests`: reading a small file and one byte past it allocated 4 120 bytes before and none now. `restore-rate`'s publish at format 12 allocates 34.9 → 30.65 KiB a file, and over ten alternated rounds was faster in eight (medians 10.22 → 9.80 s), its processor lower in nine.

### 0230 — small files are restored several at a time

A restore takes one item of its plan after another. With the record-key opens across the cores ([ADR-0228](adr/0228-a-restore-opens-record-keys-ahead-of-their-reads.md)), `restore-rate`'s restore of 80 000 files of 8 000 bytes takes 13.2 s at format 10 with 1.67 cores of 4 busy, 165 µs a file. Of that, 78 µs is writing the file's content into its spool, the one stage that depends on no other file ([phase-0 §8](phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)).

The record states what must hold before files overlap:
- small files only: one segment of at most 1 MiB, in no hard-link group, with nothing found in place or left in a part by an earlier run, and no destination or spool shared with a file in flight;
- at most the processor count of them in flight, and no more than eight;
- every item recorded in plan order, everything else restored alone once those before it are recorded;
- the reader serving several reads at once;
- a stop recording a whole prefix.

Its [Building it](adr/0230-small-files-are-restored-several-at-a-time.md#building-it) section orders the slices: the reader first, with files still restored one at a time; then the executor's window; then the measurement.

**Build 1, the reader, is built.** `Repository/RepositoryReader` serves several files' reads at once. One lock covers what it holds for the run: its framings, the blobs it has located, its runs held ahead and the locations it remembers. The location source was asked under that lock, one question at a time; [ADR-0231](adr/0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) asks it under a lock of its own. Reading around to another copy is done one record at a time. `Repository.Tests/EndToEnd/SeveralReadsAtOnceTests` restores 160 small files eight at a time through one reader and holds:
- each file to its own bytes;
- each key to its own read;
- the same under a budget that evicts;
- every segment read around, and recorded once.

Before the lock, all four failed on every run. Files are still restored one at a time, until the executor's window is built.

**Build 2's first step, §3's split, is built.** `Restore/RestoreExecutor` writes a file's content in a step of its own, which returns the engine's result or the fault that stopped it, and records the file in another. Nothing a restore records changes, and the suites that hold the executor are the guard.

**The window was built, tested and measured, and is held back (Amendment 1).** With a file of one segment written once ([ADR-0129](adr/0129-a-restore-cut-short-resumes-within-a-file.md) Amendment 1), up to eight small files in flight took `restore-rate`'s restore of 80 000 files:
- at format 10, from 10.83 and 10.94 s to 9.55 and 10.15 s, and its processor time from 17.0 to 22.3–23.7 s;
- at format 2, from 8.71 and 8.47 s to 7.34 and 7.29 s, and its processor time from 9.2–9.5 to 14.5–15.0 s.

Its tests held a receipt and a restored tree to what one file at a time gives under every existing-destination policy, and a stopped run to a whole prefix. It is not merged: the executor's own work for each file is what holds the restore now. That work, attributed, is the next target.

**Measured again after [ADR-0231](adr/0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md), and still held back (Amendment 2).** With the read ahead's next batch filled beside the restore, a file's content is about half of its 96 µs at format 10, the condition Amendment 1 set. The window was rebuilt on that restore and alternated three times with a window of one. A window of four was slower at both formats: 7.52–9.07 s against 7.21–7.75 s at format 10, and 7.57–8.35 s against 6.64–7.45 s at format 2, for 23 to 92 % more processor time.

The same amendment attributes a file's work after ADR-0231:
- no single step is more than a fifth of it;
- it makes 43.6 calls into the operating system, half of them checking paths;
- it allocates 110 KB, 64 KiB of it the spool's buffer.

The trims left are a few microseconds each.

> **2026-12 ([Amendment 3](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-3-2026-12-the-last-two-trims)).** All four trims are built. The first two came with the fence asking one question of a folder. The metadata's calls came with ADR-0084 Amendment 1 and ADR-0085 Amendment 2. The spool's buffer is gone: the stream holds no buffer and each segment is written in the call (`Domain/SparseFile`, `Repository/RestoreEngine`, `Recovery/RecoverySession`). A small file assembled where it lands allocates 21 040 bytes for the median against 86 760 (`Repository.Tests/RestoreAllocationTests`), in the same time.

> **2026-12 ([Amendment 4](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-4-2026-12-the-window-measured-at-format-12-where-files-in-flight-overlap)).** Measured at format 12 from a scratch window, files in flight overlap. A window of four took 80 000 small files from a median of 6.54 to 5.53 s, for about a third more processor time, the cost of handing each file to the thread pool. Amendment 2's condition is met, and the window is the next build.

> **2026-12 ([Amendment 5](adr/0230-small-files-are-restored-several-at-a-time.md#amendment-5-2026-12-the-window-built)).** The window is built. `Restore/RestoreExecutor` writes up to the processor count of small files' content at once, never more than eight, and records every item in plan order; a refusal, a file a resumed run finds in place and a stop are recorded in their turn. `Repository.Tests/SmallFilesAtOnceTests` holds a receipt and a tree item for item to what one file at a time gives under every existing-destination policy and on a resume, the window's bound, a stop that waits for every file in flight, and an uncontained fault. Two tests whose order only one file at a time makes now ask for it, and the threat model notes the wider gap between a check and its write. Alternated five times after a warm-up, `restore-rate`'s 80 000 small files took a median of 5.93 s at a window of one and 4.64 s at four at format 12, and 5.50 and 4.12 s at format 2, each for about 30 % more processor time.

### 0231 — a restore's read ahead fills its next batch beside it

Scratch probes of `restore-rate`'s 80 000 files of 8 000 bytes split a file's 131 µs at format 10, and the largest piece was the wait for the read ahead's next batch: 52–54 µs, against 26–27 at format 2 ([ADR-0231](adr/0231-a-restores-read-ahead-fills-its-next-batch-beside-it.md) Context). The restore filled a batch of up to 1 024 items and only then took the first of them.

**Built.** `Restore/RestoreExecutor` fills the next batch on the thread pool as the restore takes one, from where that batch ends, exactly as it filled one before, and takes it only once it is filled. At most two batches are held. A batch the run never reaches is stopped and waited for before the run returns, however it ends. What a resumed run finds in place, and the folders listed for copies beside a file, are kept where the batch ahead and the restore can both reach them. `Repository/RepositoryReader` asks its location source one question at a time under a lock of its own, the read-around path included, so a read it can serve from what it holds does not wait on another's question.

`Repository.Tests/EndToEnd/ReadAheadBesideTheRestoreTests` holds, over plans of 1 100 files, more than one batch and fewer than two:
- the second batch's last manifest asked for while the restore is held at a file early in the first (red before: never, until patience ran out);
- a stopped run returning only once its batch ahead has stopped (red before: it returned at once);
- a read from what the reader holds served while the location source answers another (red before: it waited);
- under a budget that evicts, every file its bytes and the receipt in plan order;
- a resumed run over both batches leaving every other file where it found it and restoring the rest.

`Repository.Tests/EndToEnd/SeveralReadsAtOnceTests` caught the read-around path still asking under the reader's lock while the batch ahead asked under the new one: its source fails a question asked while it is answering.

Each of four changes was caught: asking the location source under the reader's lock (three tests), asking it there on the read-around path alone, never starting the next batch (two), and not waiting for the batch ahead at the stop.

**Measured.** `restore-rate`'s 80 000 files of 8 000 bytes, alternated three times with the build before on memory-backed storage: at format 10 from 10.56, 10.48 and 10.78 s to 7.00, 7.19 and 7.08 s, at format 2 from 8.20, 8.08 and 9.35 s to 6.49, 6.45 and 6.72 s, with the processor time about the same and the same 249 or 250 coalesced reads ([phase-0 §8](phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)).

### 0232 — a direct-ship set beside a peer keeps its folder trees here

Partly built. [Q31](open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer) asked how retention should walk a direct-ship set that names a peer and no local path, which today lets nothing go. The maintainer chose option (a), and [ADR-0232](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md) records it:
- every direct-ship set that names no local path keeps a copy of each metadata blob it ships, and a tree it reads from a peer once it verifies;
- a retention pass reads a record where the catalogue says it is, which for a metadata blob is the copy here;
- a backup whose trees are nowhere here still stops the pass, and the report says why;
- the catalogue forgets the locations in a blob retention deletes, so ADR-0198 Amendment 1's check stays true.

Until it is built, such a set keeps everything, and its retention report says why ([0058](#0058--what-the-adapter-does-not-carry)).

§5 is built, by the blob's state ([Amendment 1](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-1-2026-12--5-is-built-by-the-blobs-state)). The catalogue keeps no index of locations by blob, so a blob a pass deletes is marked deleted rather than having its locations removed. A read already passes over a location in a deleted blob, and the list of located blobs, which a sync's check reads, now leaves one out. Held by `Hosts.Tests/RetentionForgetsWhatItSweepsTests`, where the set's catalogue locates objects in as many blobs as staging holds after a pass that deleted some, and by `Repository.Tests/CatalogueReachTests` and `Retention.Tests/RetentionCycleTests`.

§1 and §2 are built ([Amendment 2](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-2-2026-12--1-and-2-are-built)). Whether a set keeps its metadata blobs here is now one rule, that it names no local path, read at a run's start, outside a run and when the set is made direct-ship from staging. A run reads a tree it has no copy of from the first destination in it that holds it, a peer included, and keeps it once it verifies. Held by `Hosts.Tests/DirectShipPeerTests` and `Hosts.Tests/StoreBesideAPeerTests`.

§3 and §4 are built for the pass here ([Amendment 3](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-3-2026-12--3-and-4-are-built-for-the-pass-here)). The retention reader asks the catalogue where a record is. It reads through a view of the archive that finds a metadata blob kept here, because a reader asks whether a blob is there before it reads, and the archive answers that from the destinations alone. A set whose only destination is a peer now lets expired backups go here. Where a backup's trees are at the peer alone, the line says so. A destination's keep-set still reads the listing alone. For such a set that names no blob outside a run, so given locations alone it would keep none at the peer. The peer is sent a whole copy until the next slice maps its closure by location, refusing where an object has none.

A peer's keep-set reads by location too ([Amendment 4](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-4-2026-12--a-peers-keep-set-reads-by-location)). For a direct-ship set, the fan-out's peer pass hands the keep-set the catalogue's location source, every live location of an object, and Amendment 3's view to read through. The keep-set keeps each blob a reached object is placed in, beside every blob listed, and takes the whole copy, with a notice of its own, where a reached object is placed nowhere. The peer lets go of the snapshots its policy drops. It keeps every blob it was sent, because a peer drops only what this machine lists, and outside a run this set lists no blob ([ADR-0034](adr/0034-hub-and-spoke-destinations.md) §6). Whether the catalogue may vouch for a blob instead is [Q32](open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer).

The refusal for a reached object placed nowhere is held end to end ([Amendment 5](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-5-2026-12--a-reached-object-placed-nowhere-is-held-end-to-end)). With the catalogue's data locations forgotten, a granted apply sends the peer a whole copy, and the notice says why. The mutant Amendment 4 recorded as equivalent, the fan-out passing no locations, is caught by it.

Amendment 6 answers Q32 as its option (a). For a direct-ship set that names
a peer and no local path, the fan-out reads every blob the catalogue places
something in (`Repository.Catalogue/Catalogue`), before the keep-set, and
`Agent/ReplicationInitiator` names one of them in the drop half as though
this machine listed it, where the peer declared it and the keep-set does not
keep it. The data only an expired backup held goes at the peer, and so do its
trees, in the pass that drops its snapshot. A blob the catalogue knows
nothing of stays. Held by `Repository.Tests/CatalogueReachTests` and
`Hosts.Tests/DirectShipPeerTests`. Every section of the record is built.

### 0233 — every set ships straight to its destinations

Built, every section, by the slices below; this note opened "Specified only" when it was first written. Asked whether a new peer-only set should still stage by default ([ADR-0058](adr/0058-peer-write-adapter.md) §9), the owner decided more widely, and [ADR-0233](adr/0233-every-set-ships-straight-to-its-destinations.md) records it:

1. **No set stages.** A new set is born direct-ship whatever it names, and a save asking for staging is refused.
2. **A staging set is converted at upgrade.** Its staging archive is retired by the service once retiring it costs nothing, the check the retirement command makes today.
3. **A destination offline at a scheduled backup is skipped over.** A scheduled run that can reach none is skipped, not failed. A person's run is still refused.
4. **A destination offline longer than its stated time is warned of.** The time defaults to seven days. The warning is a notice on the console and an email sent once, through an SMTP server the configuration names.
5. **A local destination's physical disk must be established and differ from every root's.** Windows and macOS gain probes, and a disk no probe can establish is refused.

The record orders seven slices, ending with the removal of the staging code no set can reach.

§1 is built ([Amendment 1](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-1-2026-12--1-is-built)). A set that names no shape is born direct-ship, a peer-only one too. A save that would make a set stage is refused, for a new set and for a direct-ship one, and saves nothing. A staging set made before may still be saved as it stands until it is converted. The console's set editor offers no shape: a new set is sent direct-ship, and an edit names none. The peer-site tests, whose sets the service now makes direct-ship, hold a replica to the set's metadata store, and found that a peer's read-back sampled the blobs a person's deletion had just let go there; it now samples only what the peer still holds. Seven mutants of the rule and the console's save were killed.

§3 is built ([Amendment 2](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-2-2026-12--3-is-built)). A scheduled run that can reach none of its set's destinations ends as `Skipped`, a job state of its own (contract 1.109). Its detail names each destination and why, it reads nothing from the source, and the pass counts no failure. It anchors the set's schedule, so the next attempt is the set's next scheduled time, not the next pass. A person's run, a pass `agent run --once` starts among them, is still refused. The scheduler, the progress feed, a set's deletion and the CLI's wait now read the journal's settled states rather than lists of their own, and the console lists a skipped run in its history. Twelve mutants were killed.

§2's conversion is built ([Amendment 3](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-3-2026-12--2s-conversion-is-built)). As the service starts, before it opens any set's archive, it makes every staging set direct-ship and saves the configuration; each pass does the same for a set written into the file by hand. The converted set migrates at its next open, its staging archive stays as a seed source, and its destinations are seeded from it. A set with a live run waits for it to settle. A set naming nowhere a run can write keeps its shape, as a person's flip of it is refused. The service and `agent run` convert; a one-shot verb and a runtime a test starts without asking do not. Seven suites that drive the agent over the staging path keep their sets staging until the staging code goes, and three agent tests whose set's vault was absent now give the converted set its vault. Ten mutants were killed.

§2's drain is built for local paths ([Amendment 4](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-4-2026-12--2s-drain-is-built)). Once a pass's catch-up has brought every destination of a converted set in sync, the pass makes the retirement command's check and, where it passes, deletes the staging archive. It resolves the notice that announced the archive and raises one saying it was retired and what went with it. A set with a live run keeps its archive until the run settles, and a runtime not asked to convert retires nothing. The command now makes its check through the same code. Only a local path's holdings count towards that check, as they always did for the command, so a set whose destinations are peers or stores alone keeps its archive until theirs count. Seven mutants were killed, the in-sync gate's once a test read that no check is made while a destination is away.

Theirs count now ([Amendment 5](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-5-2026-12--a-peers-and-a-stores-holdings-count-towards-the-drain)), and §2 is built. The check lists an object store's replica, as it does a local path's, and a store that cannot be listed refuses it. A peer is asked what it holds only by a push, so a push that ends with a receipt that verified keeps the blobs the peer then holds, for a set whose staging archive a pass is still to retire, and the pass's retirement step takes every one. The command makes no push, so it refuses a set naming a peer and says the pass retires it. Nine of eleven mutants were killed. The two that survived, the receipt's requirement and the forgetting as a push begins, need a peer whose receipt does not verify, which no suite's peer is.

§4's warning on the console is built ([Amendment 6](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-6-2026-12--4s-warning-on-the-console-is-built)). Each destination states how long it may be away, `offline_warning_days`, seven days where it names none; the configuration moves to schema 14 with nothing to migrate. The service keeps when it first saw each destination and when a probe last reached it. Each pass, after its catch-up, measures each destination a set backs up to from the latest of those and its sets' last successful sync. Past its time, the pass raises a notice naming it, how long it has been away, its time and its sets, and resolves the notice once it answers or no set backs up to it. The time is not yet set through the service or the console, and an edit through the service keeps it; nothing is sent by email. Ten mutants were killed, ten of ten.

The time is set through the service ([Amendment 7](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-7-2026-12--the-time-is-set-through-the-service)). The destination's descriptor carries it (contract 1.110), on the terms of its other settings: null keeps, zero takes seven days again, and below zero is refused naming the field. The CLI's `destination-settings` says it in whole days and sets it with `--offline-warning-days`; the console's destination form shows it, sends it, sends zero for an emptied field and refuses a value that is no whole number of days; the diagnostic bundle carries it. Nothing is sent by email yet. Thirteen mutants were killed, thirteen of thirteen.

The email setting and the client that sends are built ([Amendment 8](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-8-2026-12--4s-email-setting-and-the-client-that-sends-it)). An installation's `email` names the SMTP server, its security, the sender, the recipients and the account; the configuration moves to schema 15 with nothing to migrate. The security is STARTTLS on 587 or TLS from the first byte on 465, and anything else is refused at load by name. The password is read from the environment variable `password_env` names. The service's own client sends nothing but the greeting, EHLO and STARTTLS in clear, refuses a server offering no STARTTLS and a certificate this machine does not trust for the server's name, and signs in only over TLS; every failure says why, in the server's words where it refused. Nothing sends the warning yet; that is the next step. Seventeen mutants were killed, seventeen of seventeen; the subject's test was held to seven-bit ASCII before the last of them was caught.

§4 is built ([Amendment 9](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-9-2026-12--4s-warning-is-sent-by-email)). Each pass, after raising and resolving the warnings, sends the ones still owed a message, every one in one message, and the notice keeps when it was sent, so neither a later pass nor a restart sends it again. A warning acknowledged and raised again is sent again. A send that fails is logged and said in a notice beside each warning it carried, in the client's words, and tried again at each pass until it goes, the warning resolves, or the installation names no email. Twelve mutants were killed, twelve of twelve.

§5's probes are built ([Amendment 10](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-10-2026-12--5s-probes-the-disks-behind-a-volume-on-every-platform)). The probe answers the set of disks behind a path's volume. On Linux it follows device-mapper and md volumes through every layer to the disks beneath. On Windows it reads the volume's disk extents, and leaves a mounted virtual hard disk and a storage pool unknown. On macOS it asks `diskutil` about the path's mount point, an APFS volume answering its container's physical stores. The placement rule refuses a destination sharing any disk with a root. The Linux probe had named no disk for any path before: it decoded the device number as glibc packs it, and the stat it reads is statx's. A disk that cannot be established is still accepted; refusing it is the next step. Ten mutants were killed, ten of ten.

§5 is built ([Amendment 11](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-11-2026-12--5-is-built-a-drive-no-probe-can-name-is-refused)). A local destination whose disks no probe can establish is refused at a set's save, a draft naming its set, a move and an adoption, saying its drive could not be established; a Debug build lets it stand and says what a Release build refuses. On a root's volume it is refused as sharing the volume, the sharper finding. A root whose disks cannot be established is judged by its volume, and the answer and the draft's warnings say it was not compared. A standing binding's status still reads volumes alone, so one that fails only on its drive is not warned of there. Ten mutants were killed, ten of ten, the last after a test held which of several roots on one disk is named.

Step 7 is begun ([Amendment 12](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent)). No set stays staging in production: a set naming nowhere a run can write is converted too, backing up nothing until it names somewhere, its scheduled runs skipped; and every runtime the agent starts over a set converts, each one-shot verb among them, so a verb run before the service's first start after an upgrade acts on the set as the service would. The notice that a staging set could ship straight is no longer raised, and one still standing is resolved. The staging capture path, its sweep, its trim, the flip and the staging branch of write-only provisioning remain, reached only by tests that ask a runtime not to convert. Three mutants were run and all three caught, one per decision: the conversion holding a set that names nowhere a run can write, a one-shot verb not converting, and a standing notice left unresolved.

The staging trim is removed ([Amendment 13](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed)). `Retention/RetentionRunner` takes no blob from a staging archive: it no longer plans, executes or reports a trim, and `Agent/ServiceCommandHandler` no longer maps a destination to a basis for one. A converted set's archive stays whole as its seed until it is retired. `Hosts.Tests/RetentionApplyVerbTests` holds it: retention applied over a staging archive, every destination proving it holds every historic blob, takes none. That test failed against the code with the trim, which took two blobs; nothing is left to mutate, because what is held is an absence.

The host suites test the shape every set now has. `Hosts.Tests/HostHarness` writes sets that ship straight to its vault, and makes the vault, where it wrote staging sets before; of the tests that broke, five read the set's archive where it now is. Fifteen tests still write a staging set, each naming the staging path it holds (write-only provisioning of a staging archive, the fan-out from one, reading around a staging archive's damage, the CLI's direct-mode backup into one), and move or go with that code.

The staging archive's sweep is removed ([Amendment 14](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed)). Nothing sweeps, repairs or reports a staging archive: the job and its record are gone, a destination's sweep repairs no staging copy, a restore keeps nothing of the damage it read around there, and a set's status reads none, contract 1.111 withdrawing `staging_sweep` with the CLI's token and the console's line. `Hosts.Tests/StagingArchiveUnsweptTests` holds a pass that leaves a rotted staging blob as it found it. FR-VER-009 is withdrawn.

Thirteen retention suites test the shape every set now has. Each backs up a set that ships straight to its vault, where it backed up a staging set and read the staging archive before, and runs each pass, request, compaction and publication of its own through the set's own store, as the service does: `Retention.Tests/SetArchive` opens it, the sink that writes and deletes at every destination and at the set's local metadata copy. Run against the vault alone, a pass left that copy holding what it removed, and the next backup shipped it back. A test that wrote to the vault alone (a forged request, a misdated or a partial snapshot) wrote where no pass looks; each now writes through the set's store, and the partial-capture test checks that its snapshot reached the pass. Six suites still keep their sets staging, each a set over several destinations or beside a peer, and move in the next slice.

Two more ship straight, and one of them found a fault the staging shape hid ([ADR-0080 Amendment 4](adr/0080-a-person-deletes-a-snapshot.md#amendment-4-2026-12--a-set-that-ships-straight-spares-no-destination-a-requested-snapshot)). `Retention.Tests/DeletedFileSurveyTests` reads what it read before, its vault keeping every snapshot and its narrowing the policy the survey is asked about. `Retention.Tests/SnapshotDeletionFanOutTests` found a vault left holding a requested snapshot by the direct-ship spare while the ledger recorded its converge; the spare now holds back no requested snapshot. Four suites still keep their sets staging, each over several destinations or beside a peer.

The last four retention suites ship straight, and no set in `Retention.Tests` stages. The convergence suite reads the wide copy where it read the staging archive, and damages the set's local metadata copy where it damaged the staging archive's graph; the deletion suites read the set's own store. Moved, the convergence suite found a local destination wiped between passes re-seeded without being named, because the run's own writes recreated its replica root first; the run now asks first ([ADR-0035 Amendment 5](adr/0035-destination-fitness.md#amendment-5-2026-12--a-run-that-ships-straight-names-a-local-destination-that-lost-the-sets-archive)). Seven `Hosts.Tests` suites and two in `Repository.Tests` still keep their sets staging.

The agent's own pass is tested on the shape every set now has. `Repository.Tests/EndToEnd/AgentPassTests` and `Repository.Tests/EndToEnd/PartialBackupHonestyTests` back up sets that ship straight, create no archive by hand (a pass creates its set's own), and read what a staging archive held from the set's metadata copy here, a replica's blobs from the replica. Where a test's vault did not exist, a staging set backed up all the same; a set that ships straight has nowhere to write, so those tests make the vault, and the offline-destination test now says what happens: the pass fails naming the destination it could not reach, and the one after the drive returns runs the backup. A set whose only destination is refused as a relative path fails the same way, naming why.

The agent's `retention --apply` and `delete-snapshots` verbs are tested on sets that ship straight: `Hosts.Tests/RetentionApplyVerbTests` and `Hosts.Tests/AgentDeleteSnapshotsVerbTests` read tombstones from the set's metadata copy, and the test that held a staging archive's historic blob now holds a converted set's seed instead: `retention --apply` takes no blob from the seed that every destination holds.

The peer quota suite ships straight too (`Hosts.Tests/PeerQuotaTests`). Moved, it found that a run shipping straight to a peer did not hear the peer's refusals the way the staging push had. Their reason code was lost from the ledger, no notice was raised, and a peer that could not store was recorded failed. A quota the run would cross was refused when the object's header arrived, but the run read that refusal only when it closed the exchange. A set whose only destination was that peer reported a backup that ran with nothing holding it.

The run now stops at the headroom the peer stated and judges a dropped peer's refusal as the push does ([ADR-0058 Amendment 1](adr/0058-peer-write-adapter.md#amendment-1-2026-12--a-run-that-ships-straight-to-a-peer-hears-its-refusals)). A refusal the headroom cannot foresee is [Q33](open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close).

> **2026-12.** Q33 is closed as option (c), as built: the maintainer kept ADR-0058 §7's behaviour, so such a run stands and the ledger records the peer failed.

The destination verification suite ships straight too (`Hosts.Tests/DestinationVerificationTests`). Its sets back up through the agent's own pass, where they were backed up by the command line into a staging archive. Moved, it found that a peer holding a set's only copy was proved by reading its blobs back, and the newest backup's own record, which every sample is meant to carry, was never checked there. A record rotted at the peer was in sync. The read-back now holds the record to the copy kept here ([ADR-0058 Amendment 2](adr/0058-peer-write-adapter.md#amendment-2-2026-12--a-peer-holding-a-sets-only-copy-has-the-newest-backups-record-read-back)). A peer that will not prove itself, as the set's only destination, now fails the run rather than the sync alone. A peer acknowledged as unprovable that cannot serve a read-back leaves the set's content unchecked, and the person is told.

The peer replication suite ships straight too (`Hosts.Tests/PeerReplicationTests`). It reads the peer's replica against the set's metadata copy here, and its content from the replica, where it compared the replica with a staging archive. A peer that refuses, as a console or as a hub it revoked, fails the run that ships to it, since the run is where the set's content goes; before, the run staged and only the sync that followed failed. Moved, it found how far behind such a peer is counted: a sync's push sums what this machine lists, and a set that ships straight lists no blob that a peer alone holds. The peer is in sync and holds everything it is owed, but the figure counts the set's records, index and journal, 2 206 bytes where the peer holds 3 979. How its content should be counted is [Q34](open-questions.md#q34--how-does-this-machine-count-what-a-peer-holding-a-sets-only-copy-is-owed).

> **2026-12 ([ADR-0088 Amendment 2](adr/0088-a-backups-percentage-is-what-it-has-backed-up.md#amendment-2-2026-12--how-far-behind-a-destination-is-is-the-files-not-backed-up-there)).** Q34 is closed. How far behind such a peer is, is the newest backup's files it does not hold whole, which the ledger already counts for it as for any destination; the suite now holds that the peer holds them all. The bytes held of owed stay a detail and still count no blob.

The two peer retention suites ship straight too, and no suite drives the agent over the staging path. `Hosts.Tests/PeerRetentionInterruptionTests` reads each day's snapshot from the set's metadata copy here, and kills the spoke in front of each delete of a granted instruction as before: every snapshot the cut replica lists still restores, and the next run finishes the instruction. `Hosts.Tests/PeerRetentionReplayTests` signs its pages with the repository opened from the metadata copy. Its receipt test counts what the seeding run filed, now one receipt for the run's exchange and one for the sync's push after it, where a staging run filed only the push's. With no suite left to ask for it, the agent's hook that kept a set staging is removed: `Agent/AgentHost` and `Agent/AgentPass` convert as the service does. A runtime a test starts still converts only when asked, so the conversion suites can stand up the staging sets they convert.

A deletion no longer tells a person a snapshot goes from staging ([ADR-0080 Amendment 5](adr/0080-a-person-deletes-a-snapshot.md#amendment-5-2026-12--a-deletion-says-it-goes-from-this-machine-not-from-staging)). The dry run's lines, the console's dialog and reports, and the help of `fallbackplan delete-snapshots` and the agent's verb say it goes from this machine and from every copy that holds it, and the agent's help no longer offers the staging trim `Retention/RetentionRunner` stopped running. `Api.Tests/SnapshotDeletionOutcomeTests` holds each line an outcome reads.

Every runtime converts ([Amendment 15](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-15-2026-12--every-runtime-converts)). The option that let a runtime a test started leave its staging sets as they stood is removed, and with it the cases of the staging path itself, each beside a direct-ship case of the same behaviour, and those of a saved flip of a set's shape. The retirement command's refusals beside a store and a peer, and its orphan case, seed their destination while a run is held live, so the pass's drain keeps the archive for the command to judge; the migration cases are retired by the pass. Four mutants, each putting a removed gate back, were killed. The staging capture path, the flip on save and the staging branch of write-only provisioning remain, reached by no runtime.

A set ships straight whatever the file says of it ([Amendment 16](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says)). The last paragraph was wrong. The service reads its configuration file afresh at every use, so a set written back to staging by hand, or one whose conversion would not save, took a person's run into a new staging archive before the next pass converted it, was provisioned write-only into one, kept its shape through a save and was listed as staging. `Agent/ServiceRuntime` now opens every set's metadata store and writes through the ship sink, and the staging capture path is gone. `Agent/ServiceCommandHandler` refuses a save asking for a staging archive whatever the file said before, writes and lists every set as shipping straight, and provisions a write-only set in its metadata store. The flip on save went with it, and `Agent/StagingConversion` no longer waits for a live run, since nothing holds a set open as staging. The branches that served an archive handle with no ship sink are reached by nothing now, and go next.

Every archive ships straight, and the staging branches go ([Amendment 17](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)). `Agent/ArchiveHandle` requires its ship sink. With it went the staging heal ADR-0062 Amendment 2 added (the bounded content copy, its closure walk and its log event 3777), the staging wording of the notice that a destination is ahead, the staging keep-set and the spare's staging exception in `Agent/FanOut`, the staging archive among a set's other copies in `Agent/SetCopies` (repairs, peer sweeps and a restore's read-around), the unused staging repairer, the restore's own-copy name, and the conditional run hooks in `Agent/BackupRunner`. Nothing the service does changes: no set reached these since Amendment 16.

What a person reads names no staging archive ([Amendment 18](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-18-2026-12--what-a-person-reads-names-no-staging-archive)). Four wordings still named a staging archive or a staging trim a set no longer has. Each now names what is true:

- the warning past a destination's deferral bound names the history the set's other destinations keep;
- the refusal of an unverifiable local path, bucket or container names a copy that could never be reported verified, not the trim it once forfeited;
- the console's verify card names every set's backups;
- the console's set-removal dialog names the set's records here.

Each was red on the old words. The console keeps its words for a set an older service still reports as staging.

The notice of a whole copy and the refusal to capture with nowhere to ship name none either ([Amendment 19](adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-19-2026-12--the-notice-of-a-whole-copy-and-the-refusal-to-capture-name-no-staging-archive)). A destination that received a whole copy because the set's snapshots would not decode, or its keep-set's closure would not walk, was told the fault lay in a staging archive and would last until staging was repaired. It lies in the set's archive, and the notice now says so. A run with nowhere to ship was refused "with no staging archive"; it now says that a set keeps no copy of its backups on this machine. Each was red on the old words.

### 0234 — format 11: a folder names the accounts its access lists name

Built: all seven steps its record orders. [Q35](open-questions.md#q35--how-does-an-acl-come-back-on-a-machine-that-did-not-capture-it) asked how a file's access list comes back on a machine that did not capture it, a machine rebuilt after a loss above all, since a Linux ACL names accounts by number and a Windows descriptor a local account by the machine's own SID. The maintainer chose option (b), and [ADR-0234](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md) records it:
- from format 11 a folder's tree names, in key 6, each account and group its entries' ACLs and descriptors name by number, as the capturing machine named it, each once, and each manifest of a sharded chain those of its own entries;
- a Windows SID is named only where it is of the form S-1-5-21, since every other one means the same on every machine;
- a restore that would hold an access list back translates it by those names, and holds it back as now where a name does not resolve; the capturing installation keeps the numbers, and a machine that knows every SID writes the descriptor as captured;
- the service's restore finds a file through the catalogue, so its plan reads the tree of each folder holding a file it translates, once per folder.

The wire is built ([Amendment 1](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-1-2026-12--the-wire-is-built)). Format 11 is read and written and not yet created. A tree's key 6 is read and written and held to its rules at both ends, and a chain that gives an account two names is a damage finding. A format-11 descriptor lists `0x000B`. No writer names an account yet, no restore reads the names, and a repository is still created at format 10.

A Linux walk names its ACLs' accounts ([Amendment 2](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-2-2026-12--a-linux-walk-names-its-acls-accounts)). At format 11 each folder's tree names the uids and gids its entries' ACLs give, as the machine names them at the walk, asked afresh rather than kept for the life of the service; each manifest of a chain names its own entries', the head the folder's own. A tree that differs only by its names is a new tree, and no file's version changes. Only a repository created or upgraded at 11 on request carries the names, and no restore reads them yet.

The service's restore translates a Linux ACL ([Amendment 3](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-3-2026-12--the-services-restore-translates-a-linux-acl)). On a machine that did not capture the snapshot, an ACL naming accounts by number is written with the numbers its folder's names have here, or held back with why: a number the folder does not name, a name the machine lacks, two names that are one account here, or names that will not read. The plan says how many of each, and the receipt names each held back. The plan and the run each read a folder's chain once. At this step the recovery tool and `restore-file` still held such an ACL back.

Format 11 is what this build creates ([Amendment 4](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-4-2026-12--format-11-is-what-this-build-creates)). `Domain/FormatLimits` creates at 11, equal again to the newest format this build reads, and the service's upgrade verb moves a set to it, offering it to a set at 10 as to any set below the default. So a set created or upgraded now names its folders' Linux accounts and groups, where the machine names them, and the service's restore on another installation translates by those names. A folder whose ACLs name no account the machine names writes the tree it wrote at 10. The committed `fixture-repository-v11` is format 10's repository written at 11: its file carries an access ACL granting uid 1001 and gid 1002, and its root tree names them `fixture-user` and `fixture-group`. `Repository.ConformanceTests/FixtureRepositoryV11Tests` reads it: the descriptor names format 11 and its features, every blob is stamped 9 and every record padded but a full segment, the tree names exactly the numbers the file's ACL grants, its names read as the service's restore reads them translate that ACL, and every file restores byte for byte.

The recovery tool and `restore-file` translate a Linux ACL ([Amendment 5](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-5-2026-12--the-recovery-tool-and-restore-file-translate-a-linux-acl)). Each gives the writer the service's restore uses the names of the tree it finds an entry in, so it translates by Amendment 3's rule and holds one back for its reasons, in its words. The recovery tool takes an entry's names from the manifest of the chain it found it in, a folder's own from the head, and reads no tree it would not read anyway. It claims no capture, so it translates on every machine, the one that captured the snapshot too, and counts and names one it holds back by attribute, as before, without saying why. `restore-file` takes the names of the snapshot's root tree, whose first file it restores, writes an ACL as captured where this installation captured the snapshot, and names one it holds back with why. Given a manifest alone it names no folder, and holds one back as before. `Repository.Tests/RecoveryAclTranslationTests` and `Cli.Tests/RestoreFileAclTranslationTests` hold both, with accounts and groups this machine names standing in for another machine's numbers.

A Windows walk names its descriptors' accounts ([Amendment 6](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-6-2026-12--a-windows-walk-names-its-descriptors-accounts)). At format 11 each folder's tree names the SIDs of the form S-1-5-21 its entries' security descriptors name, as owner, group, or in an access or audit entry, by step 2's path: each manifest of a chain its own entries', the head the folder's own, asked once a walk. `Domain/WindowsSecurityDescriptor` lists them as ADR-0176's restore reads a descriptor, and one that does not read names nobody. `Filesystem.Local/WindowsAccountNames` names each by `LookupAccountSidW`, asked afresh: a user or a computer as an account and a group or an alias as a group, of the machine's own where the SID's domain part is the account domain its local security authority reports, by name alone, and a domain's as DOMAIN\name. A deleted or unknown account is not named, and nor is a built-in or well-known SID. No file's version changes, and nearly every folder of a Windows set at 11 gets a new tree at the first walk by this build. The lookups' tests run only on Windows and have not run where this was written.

A restore on Windows translates a descriptor ([Amendment 7](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-7-2026-12--a-restore-on-windows-translates-a-descriptor)). Where the machine knows every SID a descriptor names, nothing changes and no tree is read. Otherwise each SID it does not know is translated by the name its folder gives it, a SID it knows kept as captured: an account or group of the capturing machine to the one of that name in this machine's account domain, a domain's to the one of that DOMAIN\name, each of its own sort here, a user or a computer for an account and a group, an alias or a well-known group for a group. `Domain/WindowsDescriptorTranslation` judges it and `Domain/WindowsSecurityDescriptor` lays it out again with this machine's SIDs, each entry and list counted again and everything else kept byte for byte. The owner, group and DACL are held back together, and the audit list apart, where a SID is one the folder does not name, a name is no account of its sort here, two land on one account here, or the folder's names will not read; a folder that names nobody keeps the words and the plan line used before. The writer judges the owner by the account it becomes. The plan reads a folder's names for an item whose descriptor names a SID the target does not know, says on four new lines which it will hold back and why, and holds no translated descriptor's folder against it, nor does the run's check before it writes. The executor reads the names as the plan does, and the recovery tool and `restore-file` translate by the same writer with the names they already read. Step 6's naming takes its classification and account domain from Domain now. The lookup by `LookupAccountNameW`, the writer's real writes and the executor's are tested on Windows alone, and have not run where this was written; everything else runs on every platform.

### 0235 — format 12: one key agreement seals a blob's record keys

Built: all three steps its record orders. [Q30](open-questions.md#q30--may-one-key-agreement-seal-more-than-one-record) asked whether one key agreement may seal more than one record's key, since an agreement a record was about 30 % of the walk's processor for small files. The maintainer chose option (b), and [ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) records it:
- from format 12 a writer makes one X25519 agreement for the records it seals into a data blob, and derives each record's wrapping key from it with the record's object identifier in the HKDF info, `"fbp/seal-record/v12" ‖ object_id`; the share keeps its 80 bytes and its ephemeral public key;
- the zero nonce stays sound because no two records are sealed under one agreement and one object: the agreement refuses a second record of an object, every blob makes its own, and a resumed writer makes a fresh one, since the agreement is never written down;
- its data blobs are stamped 12, which says which derivation a share takes; its metadata blobs keep stamp 9;
- a store sees which records share an ephemeral key, and the grouping survives compaction ([T-11](threat-model.md#t-11-metadata-side-channels)).

The wire is built ([Amendment 1](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-1-2026-12--the-wire-is-built)). At this step format 12 was read and written and created only on request, by `init --format-version 12`, and the service created at 11 and upgraded a set to 11. A reader opens a share by its container's stamp, and before an envelope by the derivation that opens it, from one agreement. A key opened ahead answers only a read of its own derivation. Compaction keeps stamps 9 and 12 apart as it kept 3 and 9 apart. A format-12 descriptor lists `0x000C`.

What it buys was measured first, at the maintainer's request ([Amendment 2](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-2-2026-12--what-one-agreement-a-blob-buys-measured)). `restore-rate` now times the walk inside the publish and counts the ephemeral keys the stored shares carry. Its publish of 80 000 files of 8 000 bytes, four at a time on four cores, ran at formats 11, 12 and 2 in turn for twelve rounds. Format 12 seals the records under 10 agreements, one a data blob, where format 11 makes 80 000. It takes 6.95 s of 26.07 off the walk's processor, 87 µs a record, which is what a key and its agreement cost alone. The walk falls from 8.82 to 7.46 s and the publish from 11.79 to 10.38, where format 2 takes 9.26. That is nearly the processor Q30's scratch build freed and about half the time: at 12 the walk keeps 2.6 cores busy, as format 2's does, not 3.0, and a window of 8 does not change it. The restore did not move: a reader still makes an agreement for every share it opens.

Format 12 is what this build creates ([Amendment 3](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-3-2026-12--format-12-is-what-this-build-creates)). The maintainer made it the default without waiting for the security review Q30 names, which has not happened; the construction stays written down for one. `Domain/FormatLimits` creates at 12, equal again to the newest format this build reads, and the service's upgrade verb moves a set to it, offering it to a set at 11 as to any set below the default. A set upgraded from 11 holds data blobs stamped 9 and 12; the next backup seals stamp-12 blobs, every file restores, and its compaction carries each record into a blob of its own stamp, as an end-to-end test through the service holds. The committed `fixture-repository-v12` is format 11's repository written at 12: its data blob is stamped 12 and its four records' shares carry one ephemeral key, its metadata blob stamp 9. `Repository.ConformanceTests/FixtureRepositoryV12Tests` reads it. `records-v12.json`, from the specification's generator, derives an agreement from a pinned ephemeral scalar and two records' wrapping keys from it, and `aes-gcm.json` pins the two shares that completes; `Repository.ConformanceTests/SealedRecordKeyV12ConformanceTests` drives the real writer and opener through both. CI's 64 GiB memory gate archives at the default, so it now runs at 12.

A reader keeps a blob's agreement ([Amendment 4](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-4-2026-12--a-reader-keeps-a-blobs-agreement)), which answers what Amendment 2 left open. A format-12 blob's shares carry one ephemeral key, and `Repository.Crypto/KeptAgreements` keeps the X25519 secret a restore grant's first agreement with it gives, so `Repository.Packing/SealedContentKeyOpener` opens the blob's other records under it. Only the agreement is reused: each record's wrapping key is still derived with its object, and a share for another object or repository, or a tampered one, is refused under a kept secret as without one. It keeps at most 64, the least recently used let go first, zeroes each when it lets it go and when the opener is disposed, keeps one only once a share has opened under it, and keeps none for formats 2 to 11. A batch of keys opened ahead opens one share of each ephemeral key before the rest. `restore-rate` now prints the agreements a restore's grant made, and over twelve rounds alternated with formats 11 and 2 the restore of 80 000 small files made 10 at format 12 where 11 made 80 000. It took 6.60 s of 16.93 off the restore's processor, 83 µs a record, which is what an agreement costs, and 0.29 s of 6.58 off its time: the opens already ran across the cores beside the restore, which now keeps 1.65 cores of 4 busy, as format 2's keeps 1.51. Format 12 restores in 6.28 s and format 2 in 5.75.

What still separates format 12 from format 2 is attributed ([Amendment 5](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-5-2026-12--what-still-separates-format-12-from-format-2-attributed)), a measurement that changes no product code. `restore-rate` ran at formats 2, 3, 8, 9, 10, 11 and 12, rotated, for eight rounds: format 12 walks 0.95 s longer than format 2 on 2.73 s more processor and restores 0.51 s later on 1.74 s more, and no step from 3 to 11 moves either by more than its rounds spread. Probes in a scratch build put the walk's difference under the archive session's lock, which every file passes one at a time: each data record's share sealed under the blob's agreement, and the data record's and its manifest's own nonce, key and cipher, the work format 3 gave a record and format 12 kept. They put the restore's in its loop: format 10's padding read through the decoder into a second buffer, about half the gap, and the loop finding again keys its read ahead opened. Four changes that keep the format are named for a later slice: a padded raw frame read without the decoder, a held key asked for before its share is found, HKDF's extract kept for an agreement, and nonces drawn in blocks. `PerformanceTests/RestoreRateBenchmark` now prints what the collector did during the publish and the restore.

The first of the four is built ([ADR-0224 Amendment 1](adr/0224-format-10-a-records-stored-length-is-padded.md#amendment-1-2026-12--a-reader-takes-a-raw-frame-without-the-decoder)) and does not take the 0.2 s expected of it: the decoder read a raw frame about as fast as a copy, and the unpadding Amendment 5 timed in place is the plaintext a reader allocates beside the opened payload, which the copy keeps.

The second is built ([ADR-0228 Amendment 1](adr/0228-a-restore-opens-record-keys-ahead-of-their-reads.md#amendment-1-2026-12--a-read-ahead-asks-for-a-held-key-by-object-before-finding-its-share)), measured in place before it was: a read ahead asks the opener by object whether a key is held before it finds the record's share. It takes about 0.8 µs a file of the 1.8 expected, 0.06 to 0.07 s of the restore, because the lookup under the opener's lock costs in place most of what asking with the share did. End to end it is within noise, −0.08 s (−1.80 to +1.46) over ten rounds.

The third and fourth are built ([Amendment 6](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-6-2026-12--a-writer-and-a-reader-keep-the-agreements-extract-nonces-are-drawn-in-blocks)), measured in place first in a scratch build whose files took the treatments by turns inside each run. A writer's agreement and a reader's kept one hold HKDF's extract over the agreement in place of its secret, and expand it once a record: `Repository.Crypto/ContentSealing` splits format 12's derivation into the extract and the expansion, `Repository.Crypto/BlobSealingAgreement` zeroes the secret as soon as its extract is made, and `Repository.Crypto/KeptAgreements` keeps extracts, at most 64, zeroed as the secrets were. A writer draws its format-3 records' nonces 64 at a time and gives each to one record: `Repository.Packing/RecordNonceBlock`, taken from by `Repository.Packing/BlobWriter` and zeroed with its keys. The bytes written are the same. In place both took more than Amendment 5 expected: keeping the extract took 3.96 µs a file off the session's lock, 0.32 s of the walk, and 2.92 µs a share off the restore's opens; drawing in blocks took 3.93 µs off the session's lock and 2.45 off the builder's, 0.31 and 0.20 s, a nonce drawn alone costing 2.5 to 3.2 µs on the walk against 0.69 alone. Ten rounds of `restore-rate`, alternated with the build before and with format 2, moved format 12's walk by −0.35 s (−1.53 to +1.37), less in eight, and the restore's processor by −0.36 s, less in eight; consistent with the 0.5 s of the session's lock given up in place, within a second of spread. Held by `Repository.Tests/BlobSealingAgreementTests`, `Repository.Tests/KeptAgreementsTests` and `Repository.Tests/NoncesDrawnInBlocksTests`.

### 0236 — a publish records its file versions beside the walk

Once a publish's walk is done, the live catalogue's projection records what it published on one thread. For `restore-rate`'s 80 000 small files at format 12 it takes 2.10 to 2.72 s, 18 to 23 % of the publish ([phase-0 §8](phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)). Cheaper rows did not move it. A scratch build that recorded each new version's row and contents through a second connection while the walk ran took the median projection from 2.29 to 1.08 s, and the publish from 11.92 to 11.01 s.

The record states what must hold:
- each new version handed to a writer with a connection of its own, at most 4 096 versions and 65 536 objects of their contents waiting;
- the writer holding no transaction while it waits, so a set's sync, retention or deletion beside the backup waits for one of its transactions at most;
- the locations, the snapshot's own rows and its folders still recorded after the walk, once the writer has finished;
- a run that does not publish leaving versions reached by nothing, as a forgotten snapshot's are.

> **2026-12-11: built ([Amendment 1](adr/0236-a-publish-records-its-file-versions-beside-the-walk.md#amendment-1-2026-12-11-the-writer-built-and-it-gathers-before-it-writes)).**
> `Repository/VersionWriter` records each new version beside the walk, and
> `Repository/SnapshotPublication` waits for it before the projection. As
> first built, the writer committed whenever nothing more waited, and so
> opened 28 557 transactions for 80 000 versions: the projection halved and
> the walk took most of it back. It now gathers until 1 024 versions wait or
> 50 ms pass, still holding no transaction, and opened 124. Alternated with
> the build before, `restore-rate`'s publish of 80 000 small files fell from a
> median of 10.83 to 9.55 s at format 12, the projection from 2.21 to 1.06 s,
> with the processor time unchanged. At format 2, over ten runs each, it moved
> within its spread, 9.97 to 9.65 s, the walk taking back most of what the
> projection gave up; that is not attributed. `Repository.Tests/VersionWriterTests`
> and `Repository.Tests/VersionsBesideTheWalkTests` hold it; 16 of 17 mutants
> fail them, the survivor (§6's read-back) changing only the time.

### 0237 — the console's words reach the browser in its language

The web console's page was the one part of the product no pseudo-localised run read ([ADR-0031 Amendment 110](adr/0031-exception-messages-are-resources.md#amendment-110-2026-12--the-pseudo-localised-run-reaches-the-agents-mail)): `index.html` and `app.js` wrote every word themselves, in English. The page's words are now [`Page.resx`](../src/FallbackPlan.Web/Resources/Page.resx), beside the host's own messages, and `eng/generate-resources.py` writes its pseudo-localised form. The host answers the page's import of words.js with every word in the first language the browser names that the build has words for, English otherwise, and says the answer varies with the language asked for. The markup names each word by key and the script fills it at boot. Each part said from the words carries their language while the page is declared English ([ADR-0036 Amendment 57](adr/0036-local-web-console.md#amendment-57-2026-12--a-part-said-in-another-language-says-so)).

The shell moved first: the link past the bar, the sections' names, the connection's words and each control's name, 16 words. `Web.Tests/ConsoleWordsTests` holds the choice of language, `Web.Tests/ConsolePageWordsTests` holds every key the page names to be a word and every word to be named, and `Web.DomTests/ShellPseudoLocalisedDomTests` reads the shell in a browser asking for `qps-ploc`, with no word cut short and none in English. Thirteen of fourteen mutants fail them. The survivor drops the guard that keeps a culture the resource lookup fell back through from counting as translated; no build yet carries a translation in part, which is where it would matter.

The Notices view moved second ([Amendment 1](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-1-2026-12--the-notices-view-with-holes-and-times)), 19 words, the first with holes. A word's holes are filled by position, and how long ago is said in the words by a twin of the English helper, which stays for the parts not yet moved. Dates and numbers are the browser's. `Web.DomTests/NoticesPseudoLocalisedDomTests` reads every kind of notice, the history and both empty states; eleven mutants fail it or `Web.Tests/ConsolePageWordsTests`.

The Jobs view moved third ([Amendment 2](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)), 67 words. A helper is now said in the words where it stands, its English unchanged, so the twin of the time helper is gone; no translation of the page's words is added until every part has moved. A word that says a count has a form for each plural category, chosen in the words' language. `Web.DomTests/JobsPseudoLocalisedDomTests` reads a live card in every state, the estimate and the rate in each form, a cancel, the history and the empty view.

The Snapshots view moved fourth ([Amendment 3](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-3-2026-12--the-snapshots-view-lists-and-spans)), 49 words. A list is parted as the words' language parts one, a span of time is said a unit at a time, and a choice the service makes is said whole for each answer it gives. `Web.DomTests/SnapshotsPseudoLocalisedDomTests` reads every way of capture, a clock in step, behind and ahead, each capture time out of step, both deletions pending, the restores left unfinished and the empty view.

The Diagnostics view moved fifth ([Amendment 4](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)), 36 words. The configuration's spellings are said as written, each in a word's hole, and a record is the log's; the ring's size is a count, so the view says "1 record". `Web.DomTests/DiagnosticsPseudoLocalisedDomTests` reads the level card, where the records go with a durable file and with the ring alone, the bundle with its warning, the records with one dropped, the view cleared and the view before the service answers.

The Maintenance view moved sixth ([Amendment 5](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-5-2026-12--the-maintenance-view-and-the-receipts-words)), 107 words. A receipt's kind, role and state and a restore's outcome are words, one the page does not know shown as it came; a depth's name is the command line's spelling; what became of a restore's files is said a count at a time. `Web.DomTests/MaintenancePseudoLocalisedDomTests` reads every card, the receipts in each kind, role and state, the restores in each outcome, both cards empty and both while they are read.

The Overview's frame moved seventh ([Amendment 6](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)), 12 words: its heading, lead, waiting and empty states and the notes on the background window and limits. A part smaller than a view is marked with the words' language where it is drawn, and the view's region only once all of it has moved. `Web.DomTests/OverviewPseudoLocalisedDomTests` reads each part said in the words in three states.

A set's card's frame moved eighth ([Amendment 7](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-7-2026-12--a-sets-card-its-frame)), 70 words in 88 forms: its collapsed row, derived state, run line, online-only and read-live lines, a live run's row and its actions. A sentence a count changes is a word for each form it takes. `Web.DomTests/SetCardPseudoLocalisedDomTests` reads each part of eleven cards said in the words.

A set's destinations moved ninth ([Amendment 8](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-8-2026-12--a-sets-destinations-and-the-overview-wholly-moved)), 91 words in 115 forms, and with them the whole Overview: its region is marked and named by a word, and its parts no longer mark themselves. `Web.DomTests/DestinationRowPseudoLocalisedDomTests` reads ten destinations' rows said in the words.

The Configuration view moved tenth and last of the views ([Amendment 9](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-9-2026-12--the-configuration-view-and-every-view-moved)), 82 words in 84 forms: its sets, destinations, service settings, pairings, replicas and invites. A field's examples stay the configuration's spellings. `Web.DomTests/ConfigurationPseudoLocalisedDomTests` reads the view whole, empty and configured.

The first of the dialogs moved eleventh ([Amendment 10](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-10-2026-12--what-the-set-editor-says-a-set-is)), 70 words in 78 forms: what the set editor says a set is, in an existing set's summary, the new-set wizard's note of what Create leaves, and an adoption's preview. `Web.DomTests/SetSummaryPseudoLocalisedDomTests` reads seven sets' summaries and the wizard's note; `Web.DomTests/AdoptionPreviewPseudoLocalisedDomTests` reads two archives' previews.

The set editor moved twelfth ([Amendment 11](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-11-2026-12--the-set-editor-said-whole)), 129 words in 140 forms: each part's dialog, the new-set wizard, the folder tree, the rules, the destinations' choices, the volumes and the comparison of what a backup would capture. `Web.DomTests/SetEditorPseudoLocalisedDomTests` reads every part and every step, and the comparison where it is drawn beside words not yet moved.

A set's save moved thirteenth ([Amendment 12](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)), 40 words in 42 forms: the confirm step, a saved set's report, What changed and every toast the set editor raises, with what every toast and report says of itself. `Web.DomTests/SetSavePseudoLocalisedDomTests` reads each, and a toast and a report not yet moved.

A destination's dialog moved fourteenth ([Amendment 13](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-13-2026-12--a-destinations-dialog-and-the-folder-picker)), 86 words: the dialog for each kind, its checks, refusals, toasts and reports, the removal, a credential not stored and the folder picker, which carries its own mark where it is drawn in a part not yet moved. `Web.DomTests/DestinationDialogPseudoLocalisedDomTests` reads each, and the picker in the restore wizard.

The peers' dialogs moved fifteenth ([Amendment 14](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm)), 72 words: an invite issued, shown, copied and revoked, a pairing made and ended, a replica re-pointed and a claim acknowledged. A word typed to confirm stays the token the page checks. `Web.DomTests/PeerDialogsPseudoLocalisedDomTests` reads every dialog, checked, refused and done.

The Maintenance view's confirmations moved sixteenth ([Amendment 15](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-15-2026-12--the-maintenance-views-confirmations-and-what-its-actions-answer)), 55 words in 59 forms: retention applied, a snapshot deleted and the service restarted, and what verifying, checking, syncing, a dry run and the configuration answer. A verification's counts now say each form. `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests` reads every confirmation, report and toast, refused and done.

A job's dialog, its reports and the passphrase gate moved seventeenth ([Amendment 16](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-16-2026-12--a-jobs-dialog-its-reports-and-the-passphrase-gate)), 57 words in 69 forms: a run's report, what it changed and could not capture, and the gate before each look at a backup's files. A run's counts and the time it took now say each form. `Web.DomTests/JobDialogPseudoLocalisedDomTests` reads every run, report and answer the gate gives.

What the views' other actions answer moved eighteenth ([Amendment 17](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-17-2026-12--what-the-views-other-actions-answer)), 36 words in 38 forms: a set's backups and the full backup's confirmation, a job's cancellation, a drill's report, a log level and a diagnostic bundle, a notice's files and acknowledgements, and retiring staging and upgrading a format with their confirmations. A bundle's counts now say each form. `Web.DomTests/ViewActionsPseudoLocalisedDomTests` reads every action, confirmation, report and toast.

Letting a restore or a receipt go moved nineteenth ([Amendment 18](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-18-2026-12--letting-a-restore-or-a-receipt-go-and-what-a-kept-restore-did-not-restore)), 56 words in 65 forms: the dialogs that let one or every restore left unfinished or receipt go, what letting go says, and the report of what a kept restore did not restore. `Web.DomTests/LettingGoPseudoLocalisedDomTests` reads every dialog, answer and report.

Making a set write-only, finding a destination's backups and adopting one moved twentieth ([Amendment 19](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-19-2026-12--making-a-set-write-only-finding-a-destinations-backups-and-adopting-one)), 33 words: the write-only ceremony, the dialog that lists a destination's backups, and the passphrase before an adoption with what it answers and its report. `Web.DomTests/CeremoniesPseudoLocalisedDomTests` reads every dialog and every answer the console process can give.

What the page says when nothing answers, its title, and the service settings' save moved twenty-first ([Amendment 20](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-20-2026-12--what-the-page-says-when-nothing-answers-its-title-and-the-service-settings-save)), 11 words: the stale banner, the title's frame, the page's sentences when a command gets no answer, and the settings' save. `Web.DomTests/ConnectionPseudoLocalisedDomTests` reads each, with every answer the console process can give.

The page that asks for its key, the sign-in screen and the setup ceremony moved twenty-second ([Amendment 21](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-21-2026-12--the-page-that-asks-for-its-key-the-sign-in-screen-and-the-setup-ceremony)), 55 words: the key's gate, the sign-in screen for the first account and after, and setup's three steps with their toasts and the report they end with. `Web.DomTests/GatesPseudoLocalisedDomTests` reads each, with every answer the service and the console process can give.

The restore wizard's first five steps moved twenty-third ([Amendment 22](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-22-2026-12--the-restore-wizards-first-five-steps)), 80 words in 84 forms: its frame, the passphrase's check, the source, the date, the files and the target, with the toasts they raise. `Web.DomTests/RestoreStepsPseudoLocalisedDomTests` reads each, with every answer the service and the console process can give.

The restore wizard's review moved twenty-fourth ([Amendment 23](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-23-2026-12--the-restore-wizards-review-its-plan-its-run-and-its-result)), 97 words in 114 forms: the review of a fresh plan, a kept plan and a resume, what a plan says, a run's result and the resume it offers, with the toasts they raise. `Web.DomTests/RestoreReviewPseudoLocalisedDomTests` reads each, with every answer the service and the console process can give.

The snapshot browser moved twenty-fifth ([Amendment 24](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-24-2026-12--the-snapshot-browser-and-what-a-kept-plan-and-a-resume-say-before-the-wizard-opens)), 33 words, with what a kept plan and a resume say before the restore wizard opens. `Web.DomTests/SnapshotBrowserPseudoLocalisedDomTests` reads each, with a backup that holds every kind of entry and each refusal the service can give.

Removing a set moved twenty-sixth and last ([Amendment 25](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-25-2026-12--what-removing-a-set-says-and-the-pages-ways-of-writing-english-gone)), 7 words, and with it went the page's ways of writing English: every refusal a request raises and every report is said from the words. `Web.DomTests/SetRemovalPseudoLocalisedDomTests` reads it.

No part of the page writes its own English. The service's words in the reader's language are decided and built by [ADR-0238](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md).

Last, the page takes its words' language ([Amendment 26](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)). It is declared in that language as its script starts, and no part said from the words marks its own. A part in another language says which, as ADR-0238 has the page mark it. A toast wholly an older service's answer, or the host's beside one, is marked as of a language not known, and its count with the words' language. `Web.DomTests/ShellPseudoLocalisedDomTests` reads the page's language, and `Web.Tests/ConsolePageWordsTests` holds the markup to mark none. Every walk of the console in another language reads a part's language through `Web.DomTests/PageLanguage`, which names an element nearer than the page that marks it, so a part marked again with the page's language fails. Each of 18 mutants fails one of them.

### 0238 — a request is answered in the language its caller reads

ADR-0237 gave the console's page its words in the browser's language, and left what the service says undecided. [ADR-0238](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md) decides it:
- a request frame names its caller's UI culture (contract 1.117);
- the service answers each request in that culture where it is one the machine knows or the pseudo-localised culture, and in its own otherwise, never making a culture from the name on the wire;
- the console's host answers each browser request in the language it gives the page, so its own words and what it asks of the service for that browser are in the page's language.

`Api.Tests/RequestLanguageTests` holds the frame, the cultures the service takes, and an answer made under its caller's culture. `Hosts.Tests/RequestLanguageServiceTests` and `Hosts.Tests/RemoteBindingTests` hold a real service's refusal in the pseudo-localised culture to a caller who reads it, over the local binding and a paired console's. `Web.Tests/ConsoleLanguageTests` holds the host's asking and its own words.

The page marks a toast wholly made of the service's or the host's answer as its words' language where the service is at 1.117, and one from an older service marks only its count and its Dismiss ([Amendment 1](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-1-2026-12--an-answer-marked-as-the-words-language)). The host passes the service's refusal on as its own message, so its own words take the same rule. `Web.DomTests/ViewActionsPseudoLocalisedDomTests` holds both, and four more walks in the pseudo-localised culture read the answers they raise marked.

Each word the service keeps keeps the language it was said in, and the service names none of its own, because since §2 a notice raised while answering a request is in that request's language ([Amendment 2](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in)). A notice keeps the language of its message's words when it is raised or refreshed (contract 1.118): its UI culture where the build carries its words, English otherwise, as `Domain/SaidLanguage` answers. The page marks the message with it, and one that says none as of a language not known. `Domain.Tests/SaidLanguageTests`, `Application.Tests/NoticeStoreTests`, `Hosts.Tests/NoticeCommandTests` and `Web.DomTests/NoticesPseudoLocalisedDomTests` hold it.

A job keeps the language its detail was said in, each time it says one, and a transition that says nothing keeps both ([Amendment 3](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in), contract 1.119). The page marks the detail with it in the history, on a paused card and in a run's report, and one that says none as of a language not known. A resumed run's row says so in a word, where it said “resumed” in English. `Application.Tests/JobDetailLanguageTests`, `Hosts.Tests/JobsVerbServiceTests`, `Hosts.Tests/PreemptionTests`, `Web.DomTests/JobsPseudoLocalisedDomTests` and `Web.DomTests/JobDialogPseudoLocalisedDomTests` hold it.

A kept restore receipt names the language its run said its files in ([Amendment 4](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in), receipt schema 14, contract 1.120), and the page marks why each file was not restored with it, and one that names none as of a language not known. An answer the service works out on one of its lanes, a restore's among them, is now said in its caller's language, where it was said in the service's. `Repository.Tests/EndToEnd/RestoreReceiptLanguageTests`, `Repository.Tests/EndToEnd/RestoreOriginalLocationTests`, `Hosts.Tests/RestoreReceiptFilesServiceTests`, `Hosts.Tests/RequestLanguageServiceTests` and `Web.DomTests/LettingGoPseudoLocalisedDomTests` hold it.

What a backup kept in its snapshot names no language, and none is added, because a failure's keys are closed ([Amendment 5](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-5-2026-12--what-a-snapshot-keeps-is-marked-as-of-a-language-not-known), contract 1.121). The page marks those words as of a language not known: why a file was not captured, in a job's report of its failures, and what the backup said of a file restored as an earlier version, in a restore's plan and result. An earlier version's description says the backup's words apart from the restore's, with the folder they were said of, and the page says the folder's words itself; a run's result lists those files so. `Repository.Tests/EndToEnd/OnlineOnlyCaptureTests`, `Hosts.Tests/EarlierVersionPlanTests`, `Cli.Tests/RestorePlanCommandTests`, `Web.DomTests/RestoreReviewPseudoLocalisedDomTests` and `Web.DomTests/JobDialogPseudoLocalisedDomTests` hold it.

A log record's template is the log's own words, set aside from the resources and written in English, and only the product's code logs through the service's factory ([Amendment 6](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known), contract 1.122). A record now says its template's words apart from what fills its holes, each rendered under the rule its message is, and names the template's language. The page draws a record's message from them: the template's words marked as said in English, what fills them as of a language not known, and the exception's message, in whatever language raised it, so too. A record from a service before 1.122 is marked whole as of a language not known. `Diagnostics.Tests/LogRecordPartsTests`, `Hosts.Tests/DiagnosticsCommandTests`, `Web.Tests/DiagnosticsRelayTests` and `Web.DomTests/DiagnosticsPseudoLocalisedDomTests` hold it.

A destination's ledger keeps the language why a pair's last sync did not succeed and what its last drill could not do were said in, the language of the culture that pass ran under ([Amendment 7](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in), ledger schema 18). A row's detail names its language (contract 1.123): the ledger's where its words stand, the reader's where the service says why as the status is read. It names its drill's too. The page marks the detail, and the drill's failure or limit inside its sentence, with them, and a row from a service before 1.123 as of a language not known. `Application.Tests/DestinationWordsLanguageTests`, `Hosts.Tests/RecoveryDrillTests` and `Web.DomTests/DestinationRowPseudoLocalisedDomTests` hold it.

A set's warnings are said in their parts ([Amendment 8](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own), contract 1.124): the service's words in the request's language, and a destination's detail a warning quotes in the language the detail was kept with. A sentence that cannot be parted from its quote is one part of no language. The page marks each part with its language, and a warning from a service before 1.124 whole as of a language not known. The command line and the diagnostic bundle print the joined warning. `Domain.Tests/SaidPartTests`, `Application.Tests/SetWarningsLanguageTests`, `Hosts.Tests/RecoveryDrillTests` and `Web.DomTests/DestinationRowPseudoLocalisedDomTests` hold it.

The lines of a sync's, a retention pass's and a deletion's answer are said in their parts ([Amendment 9](adr/0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-9-2026-12--a-syncs-answer-and-a-reports-lines-say-the-ledgers-words-apart-from-their-own), contract 1.125), as a set's warnings are: why a pair did not sync, or a destination did not converge, in the language its ledger kept it with, and the service's words in the request's. A destination whose ledger kept no words is said by its row's state, a name of the code's and of no language. A granted run's line names its set as a part of its own, the destination's parts kept. The page draws each report's lines from their parts, and a line from a service before 1.125 whole as of a language not known; the console's host relays the parts beside the lines. `Domain.Tests/SaidPartTests`, `Domain.Tests/SaidLinesTests`, `Hosts.Tests/LedgerQuotesLanguageTests`, `Retention.Tests/PeerRetentionTests`, `Web.Tests/RetentionApplyCeremonyTests`, `Web.Tests/SnapshotDeletionCeremonyTests` and `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests` hold it.

Every part of the record is built. ADR-0237 §4's last step, the page taking its words' language, waits on nothing here.

> **Taken 2026-12** ([ADR-0237 Amendment 26](adr/0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)). With the page declared in its words' language, a toast from an older service is marked as of a language not known, its count with the words' language.
