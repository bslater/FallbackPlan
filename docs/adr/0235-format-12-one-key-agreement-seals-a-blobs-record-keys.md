# ADR-0235 — Format 12: one key agreement seals a blob's record keys

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-SEC-003 (amended: from format 12 a sealed record key's zero nonce rests on no two records being sealed under one agreement and one object), FR-WOR-003 (the share opens for the grant and for nothing short of it), NFR-PERF-002 (the key agreement that seals a data record's key, one a blob from format 12), NFR-COMP-004 (a committed fixture for each format, step 2)
**Related:** [Q30](../open-questions.md#q30--may-one-key-agreement-seal-more-than-one-record), which this answers as its option (b); [ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md), the share prepared ahead, which format 12 does not use; [ADR-0229 Amendment 2](0229-small-files-are-archived-several-at-a-time.md#amendment-2-2026-12--what-holds-the-small-file-publish), what holds the small-file publish; [ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1, a key sealed into every data record; [ADR-0223](0223-format-9-a-records-header-states-no-plaintext-length.md) §2 and §5, the stamp and the rule that a record moves only between containers of its stamp; [ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md) and [ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md), the reads that come before an envelope; [ADR-0234](0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md) §5, how a format is defined before it is created; [ADR-0014](0014-format-versioning-and-stability.md) and [ADR-0066](0066-the-format-upgrade-record.md), how a format lands; [threat model T-11](../threat-model.md#t-11-metadata-side-channels)

**Built:**
- The wire, step 1 of [Building it](#building-it) ([Amendment 1](#amendment-1-2026-12--the-wire-is-built)): `Domain/FormatVersions` defines format 12 (`BlobSealingAgreements`), whose data blobs are stamped 12 and whose metadata blobs keep stamp 9, and `Domain/FormatLimits` reads and writes it while still creating format 11. `Repository.Crypto/BlobSealingAgreement` is one blob's agreement, and refuses a second record of one object; `Repository.Crypto/ContentSealing` seals a record's key under it and opens a share by format 12's derivation, or by either from one agreement. `Repository.Packing/SealedRecordKey` pins both to the record. `Repository.Packing/BlobWriter` seals a stamp-12 blob's records under one agreement made at its first, makes another when it resumes, and takes nothing from a pool of shares. `Repository.Packing/SealedContentKeyOpener` opens a share by the derivation its container's stamp names, and by either where no stamp is known, holding a key opened ahead for a read of that derivation alone. `Repository.Packing/BlobReader` passes the stamp, or learns it from the share on a read before the envelope. `Repository/ArchiveSession` opens no pool for stamp-12 blobs, and `Repository/RepositoryReader` names the stamp of the keys it opens ahead where it has the envelope. `Repository.Format/Descriptor/RepositoryDescriptorCodec` adds feature `0x000C`, `blob-sealing-agreements`, `Repository/RepositoryLifecycle` lists it at format 12, and `Cli/CliApplication`'s `--format-version` names 12.
- The tests: `Repository.Tests/Crypto/BlobSealingAgreementTests`, `Repository.Tests/Packing/AgreementSealedRecordTests`, `Repository.Tests/Packing/RecordKeysOpenedAheadTests`, `Repository.Tests/EndToEnd/AgreementSealedArchiveTests`, `Repository.Tests/Packing/BlobCompactionTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Domain.Tests/FormatVersionsTests`, `Cli.Tests/AgreementSealedCommandTests` and `Hosts.Tests/CreatedFormatTests`.

Steps 2 and 3 are not built. A repository is created at format 11 unless format 12 is asked for, and the service's upgrade verb moves a set to 11. The security review [Q30](../open-questions.md#q30--may-one-key-agreement-seal-more-than-one-record) names has not happened.

---

## Context

Since format 3 every sealed data record carries its own key, sealed to the repository's sealing public key ([ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1). The record's 80-byte share is `ephemeral_public[32] ‖ ciphertext[32] ‖ tag[16]` ([05 §2.2](../../specifications/repository-format/05-blob.md#22-format-v3-data-blobs-the-sealed-record-key)):

- X25519 with a fresh ephemeral keypair for every record;
- HKDF-SHA256 over the shared secret, both public keys as salt and the info `"fbp/seal-content/v2"`;
- AES-256-GCM with a zero nonce and associated data `repository_id ‖ object_id`, over the record's 32-byte content key.

The content key is `HKDF-Expand(seed, "fbp/record-seed/v3" ‖ object_id, 32)`, from the blob's record-key seed ([03 §5.4](../../specifications/repository-format/03-keys.md#54-format-v3-the-key-is-the-records)). The zero nonce is sound because the AEAD key is single-use: one agreement to one seal.

So every record costs one key generation and one agreement, about 78 µs of processor on the benchmark host. [ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md) moved that work off the ordered stage, but it is still paid once a record. Archiving 80 000 files of 8 000 bytes four at a time at format 10, it is about 30 % of the walk's processor ([ADR-0229 Amendment 2](0229-small-files-are-archived-several-at-a-time.md#amendment-2-2026-12--what-holds-the-small-file-publish)). A scratch build that sealed every record under one agreement, unsafely, published those files in 9.2 to 9.4 s against 11.9 to 12.2 ([Q30](../open-questions.md#q30--may-one-key-agreement-seal-more-than-one-record)).

The maintainer chose Q30's option (b): one key agreement for many records, with the object in the derivation, from a new format version. Q30 names a security review as its owner's companion. This record writes the construction down precisely enough for one. That review has not happened.

## Decision

### 1. One agreement seals a data blob's record keys

A writer for a data blob stamped 12 makes one fresh ephemeral X25519 keypair for the records it seals into the blob, agrees it once with the sealing public key, and discards the ephemeral private key. Each record's key is sealed under a wrapping key derived from that agreement with the record's object identifier:

```text
shared            = X25519(ephemeral_private, sealing_public)

wrapping_key      = HKDF-SHA256(
                        IKM  = shared,
                        salt = ephemeral_public ‖ sealing_public,
                        info = "fbp/seal-record/v12" ‖ object_id,
                        L    = 32)

sealed_record_key = ephemeral_public[32]
                  ‖ AES-256-GCM(key = wrapping_key, nonce = 0^96,
                                aad = repository_id ‖ object_id,
                                plaintext = content_key)            (ciphertext[32] ‖ tag[16])
```

What the share seals is unchanged: the record's content key, expanded from the blob's seed. The share keeps its 80 bytes and its place in the record's prefix, and still carries the ephemeral public key. So a reader holding the sealing private key opens any record from its own share alone, with the record's object in the derivation, wherever a compactor has moved it.

### 2. Why the zero nonce stays sound

The wrapping key is a function of the agreement and the object. HKDF with distinct info gives independent keys, so records of distinct objects under one agreement are sealed under distinct keys. A wrapping key therefore seals at most one plaintext, which is what a zero nonce needs, exactly when **no two records are sealed under one agreement and one object**. That holds:

- **Within a blob,** an object appears at most once: a writer appends a record for an object it has not stored there. The writer does not rely on that. The agreement keeps the objects it has sealed and refuses a second record of one of them before anything is written for it.
- **Across blobs,** every blob's writer makes its own agreement.
- **Across a crash,** the agreement is never written down, so a resumed writer makes a new one (§3).
- **A compactor** copies a share with its record and seals nothing, so it makes no new pair.

Were the rule broken for one object within one blob by this writer, it would seal the same content key twice, since that key derives from the seed and the object. Under one key and nonce that shows only that two plaintexts are equal, which the headers' object identifiers already show. The rule does not rest on that: how a writer draws a content key is the writer's own ([03 §5.4](../../specifications/repository-format/03-keys.md#54-format-v3-the-key-is-the-records)), and the guard is what is normative.

Freshness still rests on the CSPRNG that draws the ephemeral key, as at formats 3 to 11. What a repeated draw would cost narrows. Today two records sealed under a repeated ephemeral key share an AEAD key and a nonce whatever their objects. At format 12 they share a wrapping key only when they are records of the same object, sealed with two content keys.

### 3. A resumed blob makes a fresh agreement

The agreement's secret is never written down: not in the spool checkpoint ([05 §6.2](../../specifications/repository-format/05-blob.md#62-everything-that-could-vary-is-pinned)), not anywhere. A writer resumed from its checkpoint makes a fresh keypair for the records it seals after resuming. The records already spooled keep the shares they were sealed with. A blob may therefore carry shares under more than one ephemeral key, and a reader never cares, since each share carries its own.

The writer makes its agreement at the first record it seals, not when it opens the blob. A compactor's writer, which only copies records, makes none.

### 4. A format-12 repository stamps its data blobs 12

Which derivation a reader uses is the container's stamp: from 12, the blob's agreement with the object in the info; below it, formats 3 to 11's. A record's associated data names the stamp ([04 §4](../../specifications/repository-format/04-record.md#4-associated-data)), so a stamp-12 record presented as stamp 9's opens nowhere, and its bytes move only between containers stamped 12, as format 9 established for stamp 9 ([ADR-0223](0223-format-9-a-records-header-states-no-plaintext-length.md) §5).

**Its metadata blobs keep stamp 9.** A metadata record carries no share, and format 12 changes nothing about it, so its blob is format 9's byte for byte. Stamped 12 it would change only its associated data, and a reader framing a metadata blob before its envelope ([ADR-0167](0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md)) guesses the stamp from the header: it would guess 9 for every such blob, fail, and read the envelope. Format 2 stamps its two classes differently too.

**A read before the envelope** ([ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md)) meets a stamp-12 data record whose header states no length, as stamp 9's does. It opens the share with one agreement, trying format 12's derivation and then formats 3 to 11's. The one that opens names the stamp, and the record's associated data, which names the stamp, then checks it under the record's tag. **Keys opened ahead** of a blob whose envelope is not in hand ([ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md)) are opened the same way, and one is given only to a read whose stamp names the derivation that opened it. Wherever the envelope is in hand, its stamp alone decides.

**Records keep to their stamp under compaction already.** `Repository/BlobCompactor` keeps one open destination per stamp, the source's own where the repository writes containers of it, and `Repository.Packing/BlobWriter`'s `AppendSealedRecordAsync` refuses a record whose source stamp is not its own. Both were built for format 9 and needed nothing for 12: in a repository upgraded to 12, a stamp-9 record is carried into a stamp-9 blob and a stamp-12 one into a stamp-12 blob, keeping its share and its ephemeral key. Nothing else copies a record: replication and repair copy whole blobs, stamps and all.

### 5. Format 12 and its feature

A format-12 descriptor lists `0x000C`, `blob-sealing-agreements`, beside format 11's features. An earlier one never lists it, and either mismatch is a format violation ([01 §3.2](../../specifications/repository-format/01-object-layout.md#32-body)). So a reader that predates format 12 refuses a repository created at it by name, at open. One that meets a repository upgraded to 12 finds each stamp-12 record's share refusing to open, which is the price [ADR-0066](0066-the-format-upgrade-record.md) states for an upgrade.

Format 12 changes the data plane's seal and nothing else. Its manifests, trees, index and metadata blobs are format 11's. Formats 2 to 11 remain creatable on request and readable.

### 6. The shares prepared ahead are not used at 12

[ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)'s pool prepares one agreement for each record. A stamp-12 blob makes one agreement, at its first sealed record, about 78 µs a blob. An archive session whose data blobs are stamped 12 opens no pool, and a writer of such a blob handed one takes nothing from it. Below 12 the pool is used as before.

## Consequences

**Positive**
- **One agreement a blob, not one a record.** A small file's record costs the key derivation and two AEADs over 32 bytes, about what the scratch build in Q30 measured. What it bought is step 3's to measure.
- **The pool goes from the archive path at 12.** No producer runs beside the walk, and no share waits in memory for its record.
- **A repeated ephemeral key costs less** (§2).
- **Nothing about reading moves.** The share is where it was and the length it was, and the grant opens it from its own bytes.

**Negative**
- **A store sees which records share an ephemeral public key.** The records one writer sealed into one blob carry one. Within a blob they were grouped already, as a blob's records were before format 3. The grouping survives compaction: a compactor copies shares verbatim, so a store reading a compacted blob tells which of its records were written together, and how a resume split them ([T-11](../threat-model.md#t-11-metadata-side-channels)).
- **The agreement's secret lives as long as the blob it seals.** A writer's memory exposes no more than it does now: the writer holds the blob's record-key seed that long, and every record key in the blob derives from it.
- **A read that does not know its container's stamp opens a share by either derivation.** AES-GCM is not key-committing ([03 §6.2](../../specifications/repository-format/03-keys.md#62-a-note-for-the-security-review)), so whoever made a share's ephemeral key could make it open under both derivations to two keys. That gives them nothing: whoever holds the sealing public key, which is not a secret, can write a whole record already, the record's tag is checked under associated data naming the stamp its share opened as, and [04 §6](../../specifications/repository-format/04-record.md#6-reading-a-record) step 7 holds the plaintext to its object identifier, which nobody without the content-identifier key can compute. It is stated for the review.
- **It is a format change.** A fixture, conformance vectors and an upgrade come with it, as formats 9 and 10 did (step 2). Until then format 12 is written on request with no committed fixture, which NFR-COMP-004 asks of every format the product writes; formats 9, 10 and 11 stood the same way between their wire and their default.

## Alternatives considered

- **(a) Keep a fresh keypair for every record.** The share stays about a third of what a small file costs the writer. Rejected by the maintainer.
- **(c) Keep the format, and make the agreement cheaper.** A faster X25519 in the library [ADR-0021](0021-consume-bodu-via-committed-package-feed.md) admits would shrink every share without a format change. How much is not measured, and it would leave one agreement a record.
- **The object in the associated data alone.** Every record under one agreement would be sealed under one AEAD key and the zero nonce: two content keys under one keystream. The object has to be in the derivation.
- **A nonce in the share.** Twelve more bytes a record, to say what the object in the info already makes unique, and a share no longer 80 bytes.
- **A counter in the derivation.** It would tie a share to its position among the blob's records, which relocation does not keep, and a resumed writer would have to recover it.
- **The agreement in the spool checkpoint.** A resume could then keep one agreement a blob. The checkpoint holds the seed already, but the agreement's secret is not needed to resume, and nothing that is not needed is written down ([03 §8](../../specifications/repository-format/03-keys.md#8-what-is-never-written-down)).
- **Stamp the metadata blobs 12 too.** Rejected in §4: it changes nothing a metadata record holds and costs every read of one before its envelope an envelope read.
- **No new stamp, and a reader that tries both derivations everywhere.** Which construction a share took would be a guess at every read, and a stamp-9 container would hold records of both; the compaction rule that keeps them apart would have nothing to keep apart by.

## What this record does not do

- **Change what a share seals, or where.** The content key, the seed, the share's layout and its associated data are format 3's.
- **Touch the other seals.** A format-2 blob's one content key and the provisioning and restore-grant envelopes are sealed as before.
- **Rewrite records written before an upgrade.** They keep their shares and their stamp-9 containers.
- **Close the timing or volume channels** of T-11.
- **Stand in for the security review** Q30 names. The construction is stated for one; none has happened.

## Building it

1. **The wire.** Format 12 defined, read and written on request, not yet created by default: the agreement and its guard, the writer, the reader by stamp and before the envelope, resume, feature `0x000C`, and specification 01, 03, 04 and 05.
2. **Format 12 is what this build creates, and what an upgrade lands on.** A committed `fixture-repository-v12`, conformance vectors for a share sealed under an agreement from a pinned ephemeral scalar, made by the specification's generator as `records-v9.json` and `records-v10.json` were, and fuzz seeds.
3. **Measure what it bought.** The small-file publish [ADR-0229 Amendment 2](0229-small-files-are-archived-several-at-a-time.md#amendment-2-2026-12--what-holds-the-small-file-publish) used, 80 000 files of 8 000 bytes four at a time, at formats 11 and 12 interleaved.

## Amendment 1 (2026-12) — the wire is built

Step 1 of [Building it](#building-it) is built, tests first: they failed to compile against the missing format, feature and agreement, 24 errors in four projects.

- **Format 12** is defined and read and written, not yet created. `FormatVersions.BlobSealingAgreements` is 12. `FormatVersions.ContainerVersion` stamps a format-12 repository's data blobs 12 and its metadata blobs 9. `FormatLimits.LatestFormatVersion` is 12 and `FormatLimits.FormatVersion` stays 11, which `Hosts.Tests/CreatedFormatTests` pins, as format 11's first step did. A format-12 descriptor lists `0x000C` beside format 11's nine features, and either mismatch is a violation. `init --format-version 12` creates one; the service creates at 11 and upgrades a set to 11.
- **The seal.** `BlobSealingAgreement` is one blob's agreement. It keeps the objects it has sealed and refuses a second record of one before anything is written, and it refuses a recipient other than its own, a low-order point and a disposed secret. `ContentSealing` seals under it and opens by format 12's derivation; a reader written from 05 §2.2's text alone, in the tests, opens what it sealed, and nothing near the info string does.
- **The writer** seals a stamp-12 blob's records under one agreement made at its first, takes no share from a pool, and makes a fresh agreement when it resumes a spool. It refuses a second record of one object and writes nothing for it.
- **The reader** opens a share by the derivation its container's stamp names. Before an envelope, it opens one with one agreement by either, and takes the stamp from the one that opened it. A key opened ahead is held with the derivation that opened it, and given only to a read whose stamp names that one.
- **Compaction** keeps stamps 9 and 12 apart with no change, and a stamp-12 record keeps its ephemeral key where it lands.
- **What a person gets:** nothing yet, unless they create a repository at 12. A repository at 11 is unchanged, each record's share carrying a key of its own, as `Repository.Tests/AgreementSealedArchiveTests` holds.

Pre-existing tests changed: `Repository.Tests/RecordKeysOpenedAheadTests`, whose calls to the opener now say which container each share was read in, stamp 9, since the opener asks; and those that pinned the newest format this build reads, or the creation default as that newest: `Domain.Tests/FormatVersionsTests`, `Hosts.Tests/CreatedFormatTests` and the newer-than-this-build case of `Repository.Tests/RepositoryDescriptorCodecTests`, now 13. Every other suite passed unchanged, including those that create a repository at `FormatLimits.LatestFormatVersion`, which now write format 12.

Mutants were tried, each against the suites above. Killed: the object identifier dropped from the HKDF info; a fresh keypair for every record at 12; the guard removed; the opener using formats 3 to 11's derivation at stamp 12; the reader naming stamp 9 for every share; a format-12 data blob stamped 9; an ephemeral key derived from the checkpointed seed, so that a resumed writer remakes the keypair it had; the feature left unlisted at 12; the feature listed at 11, by the lifecycle and by the codec; a key held ahead answering a read of the other construction; a read before the envelope taking stamp 9 from the header alone; and the either-derivation open trying format 12's only. One survived, and costs only: an archive session opening a pool of shares for stamp-12 blobs, which no writer takes from.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | The maintainer chose Q30 (b). [Amendment 1](#amendment-1-2026-12--the-wire-is-built): the wire is built, tests first. Format 12 is read and written and created only on request; a data blob stamped 12 seals its records' keys under one agreement with the object in the derivation, the agreement refuses a second record of one object, a resumed writer makes a fresh one, the reader opens a share by its container's stamp or, before an envelope, by the derivation that opens it; metadata blobs keep stamp 9; feature 0x000C. `Domain/FormatVersions`; `Domain/FormatLimits`; `Repository.Crypto/BlobSealingAgreement`; `Repository.Crypto/ContentSealing`; `Repository.Packing/SealedRecordKey`; `Repository.Packing/BlobWriter`; `Repository.Packing/SealedContentKeyOpener`; `Repository.Packing/BlobReader`; `Repository/ArchiveSession`; `Repository/RepositoryReader`; `Repository.Format/Descriptor/RepositoryDescriptorCodec`; `Repository/RepositoryLifecycle`; `Repository.Tests/BlobSealingAgreementTests`; `Repository.Tests/AgreementSealedRecordTests`; `Repository.Tests/AgreementSealedArchiveTests`; `Domain.Tests/FormatVersionsTests`; `Cli.Tests/AgreementSealedCommandTests`; `Hosts.Tests/CreatedFormatTests` |
