# 02 — Repository format

**Status:** draft · **Supersedes:** [original proposal](../review/2026-08-original-proposal.md) §7.1–7.5, §7.7–7.9 · **Resolves:** [C1](../review/2026-08-architecture-review.md#c1--immutable-manifests-embed-physical-locations-that-compaction-changes), [C6](../review/2026-08-architecture-review.md#c6--checkpoint-compaction-requires-a-complete-listing-the-design-forbids-relying-on), [H1](../review/2026-08-architecture-review.md#h1--fixed-size-segmentation-is-under-argued-and-its-review-is-scheduled-after-the-point-of-no-return)

**Built:** Yes, except checkpoint compaction in §7. From format 5 a checkpoint carries the deltas it subsumes and a normal rebuild (§8.1) reads them from it; below format 5 none is published ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md), [ADR-0008 Amendment 2](../adr/0008-index-generations-and-checkpoints.md#amendment-2-2026-10--format-5-meets-five-of-the-six)). Each store but a peer retires the deltas its own settled checkpoints carry (§7.2 rule 4, [ADR-0098](../adr/0098-a-store-retires-what-its-own-checkpoints-carry.md)). From format 6 a manifest keeps a file's or a folder's flags and says that a link is a mount point ([ADR-0184](../adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)): capture writes both ([ADR-0180 Amendment 3](../adr/0180-capture-names-the-file-flags-it-does-not-keep.md#amendment-3-2026-11--format-6-keeps-the-flags-a-folders-too), [ADR-0183 Amendment 1](../adr/0183-capture-reads-a-reparse-point-as-a-link-only-where-its-tag-names-one.md#amendment-1-2026-11--capture-keeps-a-junctions-form)), and the engine's restore and the recovery tool read both ([ADR-0180 Amendments 4 and 5](../adr/0180-capture-names-the-file-flags-it-does-not-keep.md#amendment-4-2026-11--a-restore-gives-the-flags-back-where-it-may), [ADR-0183 Amendments 2 and 3](../adr/0183-capture-reads-a-reparse-point-as-a-link-only-where-its-tag-names-one.md#amendment-2-2026-11--a-restore-on-windows-makes-a-junction-again)). From format 7 a capture failure may say that what the tree holds at its path is what the snapshot before held there: the backup says so where it keeps a file's version or a folder's tree, and a restore's plan names a file from it ([ADR-0197](../adr/0197-format-7-a-failure-says-what-stands-in-its-place.md) and its [Amendment 1](../adr/0197-format-7-a-failure-says-what-stands-in-its-place.md#amendment-1-2026-11--the-backup-writes-the-key-and-a-restore-reads-it)). From format 8 a file too large for one manifest lists its references in reference runs (§6.1), which the backup writes and every reader follows ([ADR-0202](../adr/0202-format-8-a-large-files-references-are-written-in-runs.md)). From format 9 a record's header states no plaintext length (§5.2), and from format 10 every record a writer frames is padded to a Padmé length (§4) ([ADR-0223](../adr/0223-format-9-a-records-header-states-no-plaintext-length.md)). From format 11 a folder's tree names the accounts and groups its entries' access lists name by number ([ADR-0234](../adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)). From format 12, the format a repository is created at, a data blob's records seal their keys under one key agreement, each record's wrapping key derived with its object, and its data blobs are stamped 12 ([ADR-0235](../adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)). Between two writers, the writer id decides a relocation (§7.2, [ADR-0017 Amendment 1](../adr/0017-index-entry-supersession.md#amendment-1-2026-10--precedence-as-built-and-the-writer-it-favours)). A forensic scan accepts each of §8.2's targets and reads first the blobs the placement hints name for one ([ADR-0240](../adr/0240-a-backup-publishes-where-it-put-what-it-made.md)); it reads footers several at a time, resumes a scan cut short ([ADR-0209](../adr/0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md)), and walks a folder's file manifests in runs ([ADR-0210](../adr/0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)), reading each record from where its scan found it rather than from its blob's footer ([ADR-0214](../adr/0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md)) and each file version once however many folders name it ([ADR-0215](../adr/0215-a-forensic-walk-reads-each-file-version-once.md)). Everything else is implemented and covered by conformance vectors — see [implementation status](../implementation-status.md).

---

## 1. Format goals

The repository format must be documented · append-oriented · content-addressed · encrypted with no plaintext mode · resilient to partial writes · efficient on local disks and object storage · safe for concurrent readers and multiple snapshot writers · reconstructable without a local database · self-describing by version · independently implementable · testable against public conformance vectors · migratable without rewriting all content for every minor change.

## 2. Object classes

```text
/repository-format                                  format profile, repository ID, feature set, KDF salt and parameters, sealing public key
/blobs/data/<shard>/<store-blob-key>                segment records (content sealed to the public key)
/blobs/meta/<shard>/<store-blob-key>                manifest and tree records
/index/delta/<generation>/<delta-id>                immutable writer index deltas
/index/checkpoint/<generation>/<checkpoint-id>      compacted index generations
/snapshots/<device-id>/<backup-set-id>/<snapshot-id>
/journal/<writer-id>/<sequence>                     write intents, publications, audit
/leases/<scope>/<lease-id>                          advisory only
/tombstones/<object-type>/<object-id>
/audit/<period>/<record-id>
```

Physical naming must not leak source names, user names, paths, timestamps, or raw content hashes. Every identifier exposed to a store is a **keyed** identifier — see [`03-crypto.md` §4](03-crypto.md#4-object-identifiers). (An earlier revision of this diagram spelled the delta path segment `<index-id>`; the specification's name is `<delta-id>`, and its allocation is pinned by [ADR-0022](../adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 2.)

`/repository-format` is the only object a reader can locate without prior knowledge. It is small, unencrypted in its structural fields, and states the repository ID, format version, required feature set, and the key-derivation parameters needed to get everything else. A reader that does not understand a **required** feature refuses the repository rather than guessing (NFR-COMP-003).

## 3. Segmentation

### 3.1 Profiles

Segmentation is described by a **profile** recorded per file version, so a repository may contain more than one and readers never have to infer which was used.

| Profile | Description | Status |
|---------|-------------|--------|
| `fixed-v1` | Equal-length segments at fixed offsets from byte 0. Only the final segment may be shorter. | v1 default |
| `cdc-v1` | Content-defined boundaries from a rolling hash, with min/target/max sizes. | **Specified in v1**, not the default |

`cdc-v1` is specified now rather than deferred. The original proposal left it to "a later comparative design spike" scheduled *after* the format would be frozen ([H1](../review/2026-08-architecture-review.md#h1--fixed-size-segmentation-is-under-argued-and-its-review-is-scheduled-after-the-point-of-no-return)). Writing it into the specification today costs little — the profile field already exists — and it forces us to prove the field is actually expressive enough to describe a content-defined scheme, which is the expensive thing to discover late.

The profile is selected **per backup set**, not per repository. A set holding VM images and a set holding a documents folder want different answers and there is no reason to force one choice on a repository containing both.

### 3.2 Why fixed-size is the v1 default

Fixed-size segmentation is genuinely the better choice for a large share of the bytes that actually churn:

- **In-place rewrites** — VM disk images, database files, mailbox stores, disk images. Modified regions map to a bounded set of fixed segments, and positional comparison against the prior version is exact and cheap.
- **Deterministic fixtures.** Every conformance vector is reproducible from a byte string and a segment size, with no rolling-hash parameters to agree on.
- **Random-access restore.** Byte offset *N* is in segment `N / segment_size`, with no index walk.
- **Simple version comparison.** Segment *i* of version *n* compares directly against segment *i* of version *n−1*.

Its weakness is equally specific: **inserting or removing bytes shifts every subsequent boundary**, so a one-byte insertion at the front of a file rewrites the whole file. That is the common case for prepended logs, some container formats, and files rewritten wholesale on save (`.docx`, `.xlsx`, `.zip` — recompressed containers where a one-character edit changes nearly every byte), and for SQLite files after a `VACUUM`.

### 3.3 The freeze gate

Because the product promise is efficient long version history, this trade-off is not something to discover after users have committed data. Therefore:

> **Gate.** Format v1 shall not be frozen until `fixed-v1` and `cdc-v1` have been benchmarked against a representative corpus, and the measured deduplication ratio, storage growth, and CPU cost of each are published.

If `cdc-v1` wins decisively on that corpus, the default changes while changing it is still free. See [`../roadmap.md`](../roadmap.md#format-v1-freeze-gate).

### 3.4 Capture algorithm

For each file version:

1. read the file as a bounded stream;
2. divide it into segments per the backup set's segmentation profile;
3. compute the plaintext content identifier of each segment;
4. compare against the corresponding segment of the prior version, then against the reusable-segment index within the applicable [dedup trust domain](03-crypto.md#5-deduplication-trust-domains);
5. reuse the existing segment's **object identifier** where the content identifier, logical length, and segmentation profile all match;
6. otherwise compress if beneficial, encrypt and authenticate independently, and append the record to the open blob;
7. record `(logical offset, logical length, object identifier)` in the file-version manifest.

A file version therefore writes only new or changed segments. A file may span any number of blobs; a blob may hold segments from many files and versions.

Several small file versions may be captured at once, up to the concurrency setting. Each is recorded in the order the walk met it, so a snapshot's trees and error manifest are those that capturing one file at a time gives ([ADR-0229](../adr/0229-small-files-are-archived-several-at-a-time.md)).

### 3.5 Configuration envelope

| Setting | Default | Range |
|---------|---------|-------|
| `fixed-v1` segment size | 1 MiB | 64 KiB – 64 MiB |
| `cdc-v1` target / min / max | 1 MiB / 256 KiB / 8 MiB | target 64 KiB – 16 MiB |

Segment size is a validated profile value, never an arbitrary per-file value. Sparse extents are represented as logical zero extents, not materialised payload. The pipeline never loads a whole file into memory (NFR-PERF-001). Hashing is pipelined with reading and uses hardware acceleration where available.

## 4. Compression

Compression happens **before** encryption, using a bounded-memory codec (Zstandard is the v1 codec). The codec and level are recorded per record.

A segment is stored uncompressed when compression saves less than a configured fraction of its length (default: 5%), so incompressible data is not paid for twice. The choice is recorded per record so a reader never has to guess and a benchmark can measure how often it fires.

Compressing before encrypting is correct for efficiency and it is also what creates a length side channel: stored record lengths reveal compressed sizes, which fingerprint file types and sometimes individual files. That trade is stated deliberately, and the optional mitigation is in [`../threat-model.md`](../threat-model.md#t-11-metadata-side-channels).

From format 10 the mitigation is the format's: a writer stores every record it frames under compression profile `zstd-padme-v1`, its stored length padded to a Padmé length, so a stored length says a record's length only to within that ([ADR-0224](../adr/0224-format-10-a-records-stored-length-is-padded.md), [spec 10 §4.2](../../specifications/repository-format/10-compression.md#42-padded-records-zstd-padme-v1)). A full segment is left as it is. Format 11, the format a repository is created at, keeps format 10's padding.

## 5. Blobs

### 5.1 Purpose and sizing

Blobs amortise per-request cost and latency on object stores while keeping every segment record independently encrypted, authenticated, and retrievable by range.

Sizing comes from a versioned write profile:

| Setting | Local / peer default | Object-store default |
|---------|---------------------|----------------------|
| Target blob size | 64 MiB | 128 MiB |
| Hard maximum | 256 MiB | 512 MiB |
| Maximum open-blob age | 15 min | 15 min |
| Maximum records per blob | 65 536 | 65 536 |

Supported range is 8 MiB to the provider-safe limit reported by the store's capability record. Metadata blobs use smaller independent targets. Maximum open-blob age exists so a low-churn backup set still commits within a bounded time rather than waiting indefinitely to fill a blob.

A segment record is **never split across blobs**. When the open blob cannot hold the next complete record within its maximum, it is sealed and the record starts a new blob.

### 5.2 Layout

```text
+-------------------------------------------------------------+
| Cleartext envelope  (88 bytes, fixed)                        |
|   magic, format version, blob class, key generation,         |
|   blob identifier, blob salt, blob counter, writer identity  |
+-------------------------------------------------------------+
| Record 0   authenticated header + AEAD ciphertext            |
| Record 1   authenticated header + AEAD ciphertext            |
| …                                                            |
+-------------------------------------------------------------+
| Recovery footer  (authenticated)                             |
|   per record: object identifier, ordinal, physical offset,   |
|               stored length, logical length, object type,    |
|               compression profile, encryption profile        |
+-------------------------------------------------------------+
| Footer locator  (16 bytes: footer offset, digest prefix)     |
+-------------------------------------------------------------+
```

The cleartext envelope carries only non-sensitive selectors — everything needed to derive the blob key and pick a parser, nothing about content. In a **format-3** repository the same 88 bytes carry the same selectors and one of them means less: the blob key they derive still seals the footer, but a record's key is the object's rather than the blob's, so a data blob's envelope carries no sealed share at all — each record carries its own ([ADR-0052](../adr/0052-relocatable-records-format-v3.md)). In a **format-9** repository the envelope is stamped 9 and each record's authenticated header states no plaintext length: the footer's record table is then the only place a record's length is stated outside its ciphertext, and a reader holding only an index entry's span takes it from the opened record, whose zstd frame states its content size ([ADR-0223](../adr/0223-format-9-a-records-header-states-no-plaintext-length.md)). The blob salt, writer identity and blob counter are the inputs to per-blob key derivation, which is why all three are carried explicitly. The blob digest is computed at sealing and recorded in the **index**, not appended to the blob; the trailing element on disk is the 16-byte footer locator. The normative byte layout is [specification 05](../../specifications/repository-format/05-blob.md); the derivation itself is [`03-crypto.md` §3](03-crypto.md#3-nonce-and-key-construction).

The **recovery footer is the point of the whole structure**. It makes a blob self-describing: given the repository key material and the blob alone, every record in it can be located, decrypted, and verified with no index and no catalogue. That is what makes forensic rebuild (§8.2) possible and what bounds the blast radius of losing every index object.

For providers where reading the tail is expensive or unreliable, the profile may enable redundant footer copies or a small authenticated sidecar object.

### 5.3 Spooling and sealing

Blobs are assembled in a durable local spool. A blob becomes visible only after it is sealed, validated, uploaded under its final immutable identifier, and acknowledged.

**Blob identifiers are writer-allocated and opaque** — random, or derived from `(writer_id, sequence)`. They are **not** content-derived. This is a deliberate asymmetry with record identifiers, which *are* content-derived and then keyed ([`03-crypto.md` §4](03-crypto.md#4-object-identifiers)), and independent implementers should note it: a blob is a container, not a content-addressed object, and it is the records inside it that deduplication and verification address.

The asymmetry is required rather than incidental. A writer must name the blobs it is about to create in its write-intent record *before* creating them ([`04-concurrency-and-publication.md` §4](04-concurrency-and-publication.md#4-write-intent)), which is impossible for an identifier derived from content that does not yet exist. Writers therefore pre-allocate identifiers, declare them, and then fill them. See [ADR-0016](../adr/0016-blob-identifier-formation.md).

Interrupted construction either **resumes** from a verified spool checkpoint or is **abandoned**, in which case the partial spool is discarded and never uploaded.

A sealed blob keeps its checkpoint until its bytes are forced to disk, and only then is it uploaded. The archive session leaves that flush to the upload that will put the blob, so the loop that seals goes on to the next blob ([ADR-0029 Amendment 9](../adr/0029-pipeline-and-service-concurrency.md#amendment-9-2026-11-a-sealed-blob-is-forced-to-disk-by-its-upload-not-by-the-archive-loop)). Opening a blob forces nothing to disk: a checkpoint a power loss leaves over an envelope that never reached the disk restarts the blob under a fresh salt ([Amendment 10](../adr/0029-pipeline-and-service-concurrency.md#amendment-10-2026-11-a-data-blobs-writer-forces-nothing-to-disk-as-it-opens)).

Resume re-emits the **sealed record bytes held in the checkpoint**. It does not recompute them from plaintext: recompression is not guaranteed reproducible across codec versions, and recomputing would risk encrypting different bytes under an already-used `(key, ordinal)` pair. The checkpoint therefore stores the sealed bytes plus every parameter that could vary — blob salt, writer ID and blob counter, segmentation profile, compression codec **and version**, encryption profile — and any mismatch on resume forces a restart instead. Full reasoning in [`03-crypto.md` §3.3](03-crypto.md#33-why-resumption-is-safe).

On providers without atomic rename, publication relies on creating a unique final object, followed by index-delta and snapshot publication in the order given in [`04-concurrency-and-publication.md` §5](04-concurrency-and-publication.md#5-publication-order).

## 6. Manifests

### 6.1 Immutable metadata objects

| Object | Contents |
|--------|----------|
| **Segment reference** | Logical file offset, logical length, **object identifier**. Nothing physical. |
| **File-version manifest** | Path identity, logical length, ordered segment references, sparse extents, whole-file verification hash, timestamps, permissions, attributes, alternate-stream/resource-fork references, hard-link identity, parent file-version reference, capture diagnostics |
| **Tree manifest** | Sorted directory entries referencing child trees and file-version manifests |
| **Snapshot manifest** | Source, backup set, capture details, root tree, parent snapshot, policy version, errors, publication generation, signature |
| **Policy manifest** | The exact effective configuration used for capture: segmentation, compression, encryption, and blob profiles |
| **Error manifest** | Paths and metadata that could not be captured, with reasons |

> **2026-11 ([ADR-0202](../adr/0202-format-8-a-large-files-references-are-written-in-runs.md)).** One manifest holds at most about 343 000 segment references ([Q25](../open-questions.md#q25--the-largest-file-one-manifest-can-describe)). From format 8 a file with more than 262 144 references and holes lists **reference runs** in their place: objects of their own, each covering one stretch of the file, written before the manifest that lists them. The manifest holds no references of its own then, and every reader that keeps, traces or restores a version's content reads its runs one at a time.

### 6.2 Manifests hold logical facts only

This is the correction from [C1](../review/2026-08-architecture-review.md#c1--immutable-manifests-embed-physical-locations-that-compaction-changes) and it is worth stating as a rule rather than a detail:

> A segment reference inside a manifest contains **no blob identifier and no physical offset**. It names the segment by object identifier. Resolving that to a physical location is the index's job, and the blob recovery footer's job when the index is gone.

The original design put `blob ID` and `record offset` in the manifest. Blob compaction — which exists precisely to move live records out of mostly-dead blobs — changes both. Manifests are declared immutable in five places, so compaction would have had to either rewrite immutable objects or strand every manifest that referenced a moved record.

With the physical layer behind an indirection, compaction republishes index entries and touches no manifest, no tree, and no snapshot. Immutability survives, and so does maintenance.

The cost is one index lookup per segment on the restore path. That is bounded, local, indexed, and measured against NFR-PERF-004 — a good trade for making the maintenance story correct.

That accounting holds while the index is healthy. When it is not, the cost is larger and should be stated plainly: before this change, a manifest plus a blob was enough to recover a file, because the manifest said where the bytes were. Now recovering a single file with no index means scanning blob recovery footers until its segments are located. A user who has lost their machine, holds the passphrase, and wants one 4 MiB document could wait through a scale-**M** footer scan — hours — before that document can be produced, which is not what FR-MAN-010 promises ([PT-10](../review/2026-08-fix-pressure-test.md#pt-10--emergency-single-file-restore-regressed-from-one-fetch-to-a-full-scan)).

Two mitigations, neither of which reverses the decision:

- **Prioritised footer scanning.** Forensic rebuild accepts a target snapshot or path and orders its scan by the target's segment identifiers, so single-file recovery does not wait for a whole-repository rebuild (§8.2).
- **An optional physical hint** on the segment reference — a non-authoritative `last_known_blob` that a reader may try first and must validate against the record's authenticated object identifier, falling back to the index on mismatch. This restores O(1) first-byte latency in the index-lost case. It is **not** currently part of the format: it partially re-couples manifests to physical layout, and the decision is the maintainer's ([Q11](../open-questions.md#q11--physical-hints-in-segment-references), [ADR-0007](../adr/0007-logical-object-identifiers-in-manifests.md)).

### 6.3 Sharding and encoding

Manifests shard naturally through the tree and file-version graph. **No manifest's size grows with the repository or with total snapshot history** — the failure mode the consumer prior art documents for its own large manifests, and principle 6 in [`00-overview.md`](00-overview.md#3-core-principles). Small metadata objects are packed into metadata blobs but remain independently addressed and authenticated.

The encoding is deterministic, canonical, versioned, and independently implementable. Canonical CBOR is the candidate, pending the benchmark and cross-language determinism tests in [ADR-0003](../adr/0003-canonical-metadata-encoding.md). Wire protocols may use a different encoding; the two are versioned independently.

## 7. Index architecture

### 7.1 Structure

The index maps object identifiers to physical locations. It is never a single growing object:

- **Deltas** are immutable and writer-authored, published only after the blobs they cover are durable. Each is a metadata object within 00 §8's bound, so a publication with more entries than one delta holds publishes several, each covering whole blobs.
- **Sharding** is by keyed object-ID prefix and object class.
- **Checkpoints** are periodic authenticated generations that subsume prior deltas.
- **Filters** (Bloom or XOR) are optional lookup accelerators and are *never* authoritative evidence of absence.
- **Blob recovery footers** are the final physical recovery source.

Read path: catalogue → checkpoint + deltas → blob recovery footer. Fast in the common case, and each fallback is independently sufficient.

> **As built (2026-10).** No checkpoint is published, so the middle step reads
> the deltas alone, every one of them ([ADR-0008 Amendment 1](../adr/0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).

> **Amended 2026-10 ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md)).** A format-5 set's middle step reads
> its checkpoints, each carrying deltas verbatim, and the deltas none carries.
> A set below format 5 still reads every delta.

### 7.2 Deltas and checkpoints without a global listing

The original design required checkpoint compaction to know the complete set of prior deltas, whose only discovery mechanism was listing — while simultaneously forbidding correctness dependence on listing freshness ([C6](../review/2026-08-architecture-review.md#c6--checkpoint-compaction-requires-a-complete-listing-the-design-forbids-relying-on)). On an eventually consistent store, a compactor could silently omit a recent delta and every reader trusting the resulting checkpoint would lose the index entries for a set of blobs.

Five rules close it:

**1 — Deltas form per-writer chains.** Each delta carries `(writer_id, sequence, predecessor_delta_id)`, with `sequence` strictly increasing per writer and no gaps. A reader holding any delta from a writer can walk backwards, and — critically — can *detect* that it is missing a sequence number rather than silently assuming it has seen everything.

**2 — Gaps are closed explicitly, never by silence.** A writer that skips a sequence — it prepared delta *N*, crashed, and resumed at *N+1* — publishes a signed **void delta** at *N* declaring it intentionally empty. A reader treats a gap as unresolved until either the delta or its void record appears; after a bounded number of generations with neither, it surfaces the gap as a damage finding rather than blocking on it indefinitely. Silence is never read as "empty", so a crashed writer cannot render its own index contributions permanently unusable.

> **As built (2026-10).** Rules 1 and 2 are built. The gap patience is
> counted in generations, which never advance, so a gap found at rebuild
> stays unresolved rather than becoming damage. A number spent on a journal
> record, or on a blob an intent named, is not a gap at all: the product's
> rebuilds pass the journal's accounting
> ([ADR-0022](../adr/0022-standalone-metadata-records-and-index-identifiers.md)
> §Decision 7, amended). Rules 3 to 5 are specified only: nothing publishes
> a checkpoint or retires a delta.
> [ADR-0008 Amendment 1](../adr/0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first) states six constraints a checkpoint must meet
> before one is published.

> **Amended 2026-10 ([ADR-0096](../adr/0096-format-4-an-index-generation-per-delta.md)).**
> From format 4 the patience runs out. Every delta carries an index
> generation, and a gap ages from the first later delta of its writer until
> a rebuild judges it at eight. A gap in format-3 history is not aged by them.

**3 — Checkpoints enumerate what they subsume.** A checkpoint lists the exact delta IDs it covers and the per-writer high-water sequence. A reader keeps applying any delta whose sequence exceeds the checkpoint's watermark for that writer, whether or not a listing revealed it.

> **Amended 2026-10 ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md), [ADR-0008 Amendment 2](../adr/0008-index-generations-and-checkpoints.md#amendment-2-2026-10--format-5-meets-five-of-the-six)).**
> From format 5 a checkpoint lists the delta IDs it covers and carries each
> delta's stored object beside its ID, and nothing else. A reader reads a
> carried delta from the checkpoint, exactly as from its key, and applies a
> delta no checkpoint carries whenever a listing returns it. No watermark is
> acted on, so a delta a builder's listing missed cannot be hidden; the
> enumeration is what the reader skips by.

**4 — Retirement requires uncontested coverage.** A delta may be retired only when it is named by a checkpoint that no live checkpoint at or above its generation contradicts — in practice, when every retained checkpoint at that generation names it, or a later checkpoint supersedes them all. Retirement is a deletion and takes the same tombstone-and-grace treatment as any other. Retiring a delta on one checkpoint's authority while another live checkpoint omits it would strand its entries for any reader holding only the second.

> **Amended 2026-10 ([ADR-0098](../adr/0098-a-store-retires-what-its-own-checkpoints-carry.md), [ADR-0008 Amendment 3](../adr/0008-index-generations-and-checkpoints.md#amendment-3-2026-10--a-store-retires-what-its-own-checkpoints-carry)).**
> From format 5 a checkpoint restates nothing, so omitting a delta
> contradicts nothing. A store deletes a delta when a checkpoint *at that
> store* carries an identical copy that opens and that checkpoint's writer has
> published there since; checkpoints are never retired, so a reader of the
> store applies the delta from whichever carried it. No tombstone is written:
> a reader lists the deltas before the checkpoints and looks for one it finds
> gone in a second listing of them. Each replica decides from what it holds,
> and lets go only what the store it is copied from already has. Staging, a
> metadata store, a local path and an object store retire; a peer retires
> under a person's grant, judged from its own copies over retrieval and told in
> the drop list the grant signs ([ADR-0098](../adr/0098-a-store-retires-what-its-own-checkpoints-carry.md) Amendment 1).
>
> **2026-12 ([ADR-0233 Amendment 16](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says)).**
> No set stages, so nothing is published into a staging archive any more.
> The one an older build left is read as a seed until it is retired whole.

**5 — Conflicting checkpoints are merged under an explicit precedence rule.** Two writers may publish a checkpoint at the same generation. Both are retained and both applied.

Merging is **not** justified by commutativity. Index entries are not commutative: blob compaction republishes an object identifier at a new physical location ([§6.2](#62-manifests-hold-logical-facts-only), [`07-retention-and-gc.md` §3](07-retention-and-gc.md#3-garbage-collection)), so the same identifier legitimately appears in two deltas with different locations — and applying them in the wrong order resolves to a blob that has since been tombstoned and deleted. An earlier draft of this section claimed commutativity; it was false as soon as compaction existed ([PT-2](../review/2026-08-fix-pressure-test.md#pt-2--c6s-commutativity-claim-is-false-once-c1-is-in-place)).

Precedence is therefore explicit rather than emergent:

- every index entry carries the **generation** at which it was published;
- for a given object identifier, the entry with the **highest generation wins**, with a documented deterministic tie-break below that;
- relocation entries are **typed as supersessions**, so a reader can distinguish "two writers independently recorded the same new object" — genuinely order-independent — from "this object moved", which is not.

> **As built (2026-10, [ADR-0017 Amendment 1](../adr/0017-index-entry-supersession.md#amendment-1-2026-10--precedence-as-built-and-the-writer-it-favours)).** No entry carries a
> generation. Each ranks at its delta's generation, writer and sequence, and
> the generation never advances, so the tie-break decides every relocation.
> With one writer that is publication order, and a compaction stands. Between
> two writers it is the writer id's bytes, and a compaction under the lower
> id is undone by the next retention pass: churn, not loss. No reader orders
> by the entry type.

> **Amended 2026-10 ([ADR-0017 Amendment 2](../adr/0017-index-entry-supersession.md#amendment-2-2026-10--the-compactor-declines-a-relocation-that-would-not-stand)).**
> The compactor declines a compaction whose supersessions would lose, before
> it writes anything. A relocation it publishes stands whichever writer
> published it.

> **Amended 2026-10 ([ADR-0017 Amendment 3](../adr/0017-index-entry-supersession.md#amendment-3-2026-10--format-4-ranks-an-entry-by-its-index-generation), [ADR-0096](../adr/0096-format-4-an-index-generation-per-delta.md)).**
> From format 4 every delta carries an index generation, one above the
> highest its writer had seen, and an entry ranks by it. A compaction is
> published above every entry it relocates, so it stands under either writer
> id and is not declined. Format-3 history ranks at 0, as above.

> **Amended 2026-10 ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md)).** A format-5 checkpoint has no
> entries of its own to rank: every entry it carries is inside a delta and
> ranks as that delta's. Two checkpoints carrying one delta apply it once.

With precedence stated, merging is safe for the reason that actually holds: entries applied in any order converge on the same state, because the winner is a property of the entries themselves rather than of arrival sequence. See [ADR-0017](../adr/0017-index-entry-supersession.md).

Listing remains a useful accelerator for finding a recent checkpoint quickly. It is no longer load-bearing for correctness.

> **2026-12 ([ADR-0242 Amendment 3](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-3-2026-12--an-index-load-reads-eight-deltas-and-eight-checkpoints-at-a-time)).** A load reads eight deltas, and eight checkpoints, at a time, and opens each in the order the store listed it. Of two checkpoints carrying one delta, the first listed still gives the copy applied.

> **2026-12 ([ADR-0242 Amendment 4](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-4-2026-12--a-delta-retirer-reads-eight-checkpoints-and-eight-deltas-at-a-time)).** A retirer reads eight checkpoints, and eight settled deltas at their keys, at a time, and judges each in listing order.
>
> **2026-12 ([ADR-0242 Amendment 6](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-6-2026-12--a-delta-retirer-deletes-eight-deltas-at-a-time)).** It deletes eight at a time too, and reports what it retired in the order it judged it.

### 7.3 Compaction

Checkpoint compaction is bounded, resumable, and cancellable. Prior checkpoints are retained for a configurable safety window. Compaction never invalidates a prior generation — a reader mid-operation against generation *n* continues to work while *n+1* is published.

> **As built (2026-10).** Checkpoint compaction is not built, and no safety
> window is configured, because nothing publishes a checkpoint
> ([ADR-0008 Amendment 1](../adr/0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).

> **Amended 2026-10 ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md), [ADR-0098](../adr/0098-a-store-retires-what-its-own-checkpoints-carry.md)).**
> A format-5 set publishes checkpoints, and checkpoint compaction is still
> not built, because nothing needs it. A checkpoint carries its deltas
> whole, so two that carry one delta are both kept and both applied, the
> delta once ([ADR-0008 Amendment 2](../adr/0008-index-generations-and-checkpoints.md#amendment-2-2026-10--format-5-meets-five-of-the-six)). No checkpoint is ever
> deleted, so every prior generation is kept and there is no window to
> configure.

**Blob compaction is a different mechanism from the checkpoint compaction above**, and exists in one format only. In format 2 a record's key is its blob's and its nonce is its position, so moving one means opening and re-sealing it ([ADR-0025](../adr/0025-compaction-reseals-records.md)) — which a service cannot do at all, holding the structure key and not the content key, so a format-2 set is refused by name and pointed at the upgrade. In format 3 no key is needed: `Repository.Packing/BlobWriter`'s `AppendSealedRecordAsync` copies a sealed record into another blob verbatim, re-framing only its header, and the record opens there. `Repository/BlobCompactor` is written over that primitive and runs where the structure key and a writer identity are, which is the source service, and never at a destination ([ADR-0067](../adr/0067-the-keyless-compactor.md)).

## 8. Catalogue rebuild

The catalogue is a cache. Two rebuild paths exist, and both must work.

### 8.1 Normal rebuild

Load the latest authenticated checkpoint, apply subsequent deltas per §7.2, validate referenced snapshot and blob objects. This is the fast path.

> **As built (2026-10).** There is no checkpoint to load, so the normal
> rebuild applies every delta (`Repository.Catalogue/CatalogueRebuilder`,
> [ADR-0008 Amendment 1](../adr/0008-index-generations-and-checkpoints.md#amendment-1-2026-10--what-is-built-and-what-a-checkpoint-must-satisfy-first)).

> **Amended 2026-10 ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md)).** For a format-5 set it loads every
> checkpoint, applies the deltas they carry, and fetches only the deltas
> none carries. The catalogue it builds is the one a rebuild from the deltas
> alone builds. Below format 5 it still applies every delta.

### 8.2 Forensic rebuild

Used when index objects are lost, damaged, or distrusted. Enumerate sealed blobs, read and authenticate each recovery footer, reconstruct object-to-blob mappings, enumerate snapshot roots and metadata manifests, rebuild all lookup tables — **without relying on any global index**.

> **2026-12.** A tree is named by its content, so a rebuild walks each
> folder's tree once however many snapshots name it. Each snapshot is
> still recorded with its root; the trees beneath a root already walked
> are not read again. What it skips is what this rebuild walked, not what
> the catalogue holds, which a path target leaves partly read.

For this to be practical:

- each blob recovery footer must be self-contained for physical record discovery;
- snapshot manifests must be discoverable from bounded prefixes;
- every delta must identify its writer, sequence, generation, shard, predecessor, and covered blobs;
- checkpoints must list their complete shard set and hashes;
- scanning must be parallel, bounded, resumable, and locally checkpointed;

  > **2026-12.** Parallel and bounded are built: a scan reads up to eight
  > footers at once and applies them one at a time, in the order the store
  > lists them, so what it records does not depend on how many it reads at
  > once (`ForensicRebuilder.FootersInFlight`). Resumable and locally
  > checkpointed are not: a scan cut short starts again from the first
  > blob.
  >
  > **2026-12.** Resumable and locally checkpointed are built too. The
  > scan keeps its state in a file beside the catalogue, bound to it and to
  > its target, and checkpoints every 64 footers once the catalogue has
  > flushed what they wrote. A rebuild cut short in its footers lists them
  > again after the last checkpointed; one cut short in its walk walks
  > again without reading the metadata footers again
  > ([ADR-0209](../adr/0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md)),
  > and since its Amendment 1 resumes at the folders it had not committed:
  > a tree is noted as walked once everything beneath it is recorded, and
  > the note is committed only after the catalogue commits what it covers.
  >
  > **2026-12.** Bounded now holds of what the scan remembers too. What
  > it has found and what its walk still needs are kept in temporary
  > tables beside the catalogue, the scan's own and not the catalogue's,
  > and each data footer strikes only its own records from what is needed
  > ([ADR-0207](../adr/0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md)).
  > Its walk records each folder as it reaches it, before anything beneath
  > it, so it holds the folders on its way down and not a snapshot's, and
  > of each folder one piece of its chain at a time
  > ([ADR-0207](../adr/0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md)
  > Amendment 4).
  >
  > **2026-12.** The walk reads a folder's file manifests together: a
  > manifest is read in a run with those of the folder's next files that
  > lie within a mebibyte of it in the same blob, and the walk holds one
  > such run. A record from a run is checked as one read alone
  > ([ADR-0210](../adr/0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)).
  >
  > **2026-12.** What the footers locate is kept in the scan's file as
  > each is read, and written into the catalogue once every footer the
  > scan will read is read: the ledger's rows, then the locations in the
  > order of their table's key, so each of its pages is filled once
  > rather than read and written again for every insert that lands on it
  > ([ADR-0216](../adr/0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)).
  >
  > **2026-12.** What the walk needs is noted in the order it meets it,
  > each time it is needed, and put in identifier order, each once, as the
  > walk ends. A whole rebuild reads every data footer whatever it still
  > needs, so it strikes what they located once, after the last, in
  > identifier order; a targeted rebuild strikes each footer's records as
  > it reads it, which is what stops it at the footer that satisfies it
  > ([ADR-0217](../adr/0217-a-forensic-walk-notes-what-it-needs-unsorted.md)).
  >
  > **2026-12.** Nor does the walk record a file version in the catalogue
  > as it reads it. Each version's row and what it needs are kept in the
  > scan's file in the order the walk reads them, and written into the
  > catalogue in the order of their tables after the locations, so each
  > page of those tables is filled once
  > ([ADR-0218](../adr/0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md)).
  >
  > **2026-12.** Where the scan found each record a metadata footer names
  > is noted in the order the footers are read, and put in identifier
  > order, each object once as first noted, as the walk begins
  > ([ADR-0219](../adr/0219-a-forensic-scan-notes-what-it-found-unsorted.md)).
  >
  > **2026-12.** The catalogue copies those locations from the scan's file
  > itself: the scan numbers them in the locations table's order, and the
  > catalogue attaches its file and copies a range at a time, one statement
  > a range, rather than having each read out and written back
  > ([ADR-0220](../adr/0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md)).
  > The versions' rows the walk kept are copied the same way
  > ([ADR-0221](../adr/0221-the-catalogue-copies-the-versions-a-forensic-walk-kept-from-its-scan.md)).
- restore of a selected snapshot must become possible as soon as *its* dependency graph is known, without waiting for the full repository (FR-MAN-010);
- scanning must accept a **target** — a snapshot, a path, or a set of object identifiers — and order blobs so the target's segments are located first. Without this, recovering one document from a damaged repository costs a whole-repository scan, which is the regression PT-10 identifies;

  > **2026-11.** All three targets are built: a path of a snapshot reads the
  > folders leading to it and the manifests at or beneath it, and a target
  > not there is reported not found (FR-MAN-010). The ordering is not. Data
  > blobs are scanned in listing order until the target's content is
  > located, so a path target reads fewer manifests but not, on average,
  > fewer data footers. The placement hint
  > ([06 §10](../../specifications/repository-format/06-manifests.md#10-placement-hint))
  > that would order them is not built (NFR-PERF-015).
  >
  > **2026-12.** It is built, and the ordering with it
  > ([ADR-0240](../adr/0240-a-backup-publishes-where-it-put-what-it-made.md)).
  > A publication names, for each data object it created, the blob it put
  > it in. A targeted rebuild reads every part of every publication's hint
  > once it has walked, opens the footers of the blobs they name for its
  > target first, and lists the data blobs only for what those footers did
  > not hold, reading none of them again. Each footer is checked as any is,
  > so a hint that is stale, wrong or gone costs a footer read and leaves
  > the rest to the listing. A whole rebuild reads no hint.
  >
  > **2026-12, later.** A compaction pass writes a part too, naming where
  > it moved each record
  > ([ADR-0240 Amendment 1](../adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-1-2026-12--a-compaction-pass-places-what-it-moved)),
  > so content that moved is still found first once the blob it left is
  > swept.
  >
  > **2026-12, latest.** A retention pass that deletes collects a part once
  > no blob it names is stored
  > ([ADR-0240 Amendment 2](../adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone),
  > [07 §3.5](07-retention-and-gc.md#35-placement-hints)), so a rebuild
  > reads only parts that can still lead it somewhere.
  >
  > **2026-12, the snapshots.** A snapshot or path target reads the
  > snapshot it names and no other
  > ([ADR-0243](../adr/0243-a-targeted-forensic-rebuild-reads-the-snapshot-its-target-names.md)).
  > A snapshot is filed under a key ending in its identifier, so the
  > rebuild reads the keys that name its target, and every other snapshot
  > only when none of them holds it. Until then it read every snapshot in
  > the repository, one round trip each, to keep one. A whole rebuild reads
  > its snapshots eight at a time.
- conflicts and duplicate mappings are retained as forensic findings, never silently resolved.

### 8.3 Rebuild never repairs

Rebuild produces a verified catalogue and a damage report. It does not rewrite or repair repository objects. Repair and replica healing are separate, explicitly invoked operations — see [`07-retention-and-gc.md` §6](07-retention-and-gc.md#6-healing-from-replicas).

Damage is reported by kind, because the kinds have different consequences and different remedies: catalogue corruption, missing index objects, missing blobs, corrupt records, and unreachable orphan data. Each report names the affected snapshots and file versions (FR-MAN-012).

### 8.4 When a rebuild runs

The catalogue discards itself rather than migrate: a file another schema version or another repository wrote, or one SQLite cannot read as a database at all, is deleted and created again, empty ([ADR-0010](../adr/0010-local-store-separation.md) Amendment 6). A file that is busy, locked or cannot be written is not the catalogue's to delete, and still fails the open. An empty catalogue answers as though its repository had no history, so the service rebuilds it by the normal path when it opens the set, before anything reads it, and a rebuild that could not see every record it needed — a direct-ship set's metadata blobs are read back from its destinations, and they may be away — leaves the catalogue marked so the next open tries again ([ADR-0010](../adr/0010-local-store-separation.md) Amendment 4, FR-MAN-002). Reading those blobs creates nothing at a destination that holds no replica of the set.

> **2026-10.** A rebuild at open that could not see every record, or could not read the repository, raises a notice naming the set, and the rebuild that reads everything resolves it ([ADR-0010 Amendment 7](../adr/0010-local-store-separation.md#amendment-7-2026-10--a-rebuild-at-open-that-falls-short-says-so)). One whose index load reported findings is complete as a listing and is not tried again: its findings are the catalogue's damage, which a set's status counts and a check names.

---

**Previous:** [01 — Domain model](01-domain-model.md) · **Next:** [03 — Cryptography](03-crypto.md)
