# ADR-0226 — A record's key is sealed with a share prepared ahead

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-PERF-002 (amended: the key agreement that seals a data record's key is made beside the ordered stage, not on it), FR-WOR-003 (a share prepared ahead seals what only the grant opens), NFR-SEC-010 (nothing prepared ahead outlives the session, and none of it is key material the bundle did not already yield)
**Related:** [specification 05 §2.2](../../specifications/repository-format/05-blob.md#22-format-v3-data-blobs-the-sealed-record-key) (the sealed record key), [ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1 (a key sealed into every data record), [ADR-0042](0042-write-only-repositories.md) §2 (the seal), [ADR-0029](0029-pipeline-and-service-concurrency.md) §1 (the ordered stage) and §6 (remove serial cost), [ADR-0019](0019-third-party-dependency-policy.md) Amendment 3 (X25519 stays in `Repository.Crypto`), [ADR-0200](0200-the-background-cpu-limit.md) (the CPU limit), [phase-0 benchmarks §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

**Built:**
- The share: `Repository.Crypto/PreparedSealingShare` makes a fresh ephemeral key and its agreement with the recipient, keeps the public share and the agreed secret, and seals once. `Repository.Crypto/ContentSealing` seals a content key with one, into a destination, and spends it.
- The pool: `Repository.Crypto/SealingSharePool` keeps up to its depth of shares ready for one recipient on a producer of its own, and makes one at the take when none is ready.
- The writer: `Repository.Packing/SealedRecordKey` seals a record's key with a prepared share. `Repository.Packing/BlobWriter` takes each data record's share from the pool it is given, at creation or on resume, and refuses a pool prepared for another key. `Repository/ArchiveSession` opens one pool, of 64, with its first writer that seals per record, and disposes it after its last.
- The tests: `Repository.Tests/Crypto/PreparedSealingShareTests` (a prepared share seals what the private key opens, under the same associated data; it seals once, and not once disposed; only to its own recipient; never to a low-order point or into a destination of the wrong length; each has its own ephemeral key; a pool has its depth ready before it is asked, hands each share out once, makes one at the take when it has none, says which recipient it is for, and once disposed hands out nothing), `Repository.Tests/Packing/SealedRecordKeyTests` (a record's key sealed with a prepared share opens for that record and no other) and `Repository.Tests/Packing/RelocatableBlobTests` (a blob sealed from a pool reads under the grant and refuses the write-only reader; a writer given another key's pool is refused before its spool exists; a resumed spool seals from the pool it is given).

---

## Context

Since format 3 every data record carries its own sealed key ([ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1). Sealing it makes a fresh X25519 keypair, agrees it with the repository's sealing public key, derives an AEAD key from the agreement with HKDF, and encrypts the record's 32-byte key under it ([05 §2.2](../../specifications/repository-format/05-blob.md#22-format-v3-data-blobs-the-sealed-record-key)). The keypair and the agreement are two scalar multiplications, about 85 to 100 µs between them on the benchmark host. The HKDF and the AEAD over 32 bytes are a few microseconds.

The seal runs where the record is encrypted: on the archive session's ordered stage, one record at a time ([ADR-0029](0029-pipeline-and-service-concurrency.md) §1). The record's key is expanded from the blob's seed and the object, so the seal cannot leave that stage whole. Nothing else runs beside it there.

For large records this is noise. For small files it is most of the stage. `rebuild-rate` publishes 8 000 files ten times over, one record a file a snapshot. At format 2, with one key sealed per blob, that took 30.0 to 31.5 s; at formats 3 to 10 it took 42 to 45.5 s ([phase-0 §6](../phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). With the per-record seal skipped in a scratch build, formats 3 and 10 took 34.1 to 35.4 s. So the seal was about four fifths of what format 3 added.

The keypair and the agreement do not depend on the record. Only the AEAD's input does.

## Decision

### 1. A seal's key agreement may be made before the seal

A **prepared sealing share** is a fresh ephemeral X25519 keypair's public share and the secret it agrees with a recipient's public key, made before anything is sealed with it. The ephemeral private key is discarded as soon as the agreement is made.

Sealing with one derives the AEAD key from the held secret and both public shares, exactly as a seal made at once does, writes the public share and the sealed key, and zeroes the secret. The bytes are the construction [05 §2.2](../../specifications/repository-format/05-blob.md#22-format-v3-data-blobs-the-sealed-record-key) states. A reader cannot tell which way a share was made, and nothing about reading changes.

### 2. A share seals once, and only to the key it was made for

A share is spent by its seal. A second seal under it is refused: the AEAD key is single-use by construction, under a zero nonce, and two keys sealed under one keystream would be two plaintexts under one pad. A disposed share is refused the same way.

A share seals only to the public key it was made for. Sealed to another, the record's key would open for nobody holding that key's grant. The check is made before the share is spent, and a writer given shares made for another key refuses them when it is created, before its spool exists.

### 3. A session keeps a pool of shares ready

An archive session opens a pool with its first writer that seals per record, for the repository's sealing public key. A session that writes no data, or writes only format-2 blobs, opens none.

One producer keeps up to 64 shares ready. The ordered stage takes a ready share when there is one, and makes one where it is when there is none, so it never waits on the producer: at worst it does what it did before. The producer makes a share only when there is room for one, so it never runs more than 64 shares ahead of what the session uses. It is a single task, so a session never has more than one core's worth of it.

The pool is disposed with the session, after its writer: the producer stops and every share still ready is zeroed. A producer that fails stops making shares, and every take after makes its own, so whatever failed meets the thread sealing a record, not the disposal of the session.

### 4. What is held ahead, and for how long

A ready share holds the secret that keys one future record's seal. Whoever reads it before the seal can open that one record's sealed key. That is less than the session already holds: the writer keeps each blob's seed in memory, and the seed derives every one of those keys directly. So holding shares ahead lets nothing read what it could not already. Nothing prepared is written anywhere, and nothing outlives the session.

The producer's processor time is the service's, which the CPU limit meters ([ADR-0200](0200-the-background-cpu-limit.md)). A paced session takes shares more slowly, so the producer makes them more slowly.

## Consequences

**Positive**
- The ordered stage loses its two scalar multiplications per record. `rebuild-rate`'s 8 000 files ten times over published in 32.1 and 33.4 s, against 45.0 and 44.3 s before, run alternately on one build host; format 2 took 30.0 to 31.5 s. At 80 000 files it took 294.5 s against 412.2, where format 2 took 286.1. Of that run's 80 000 shares, 1 383 (1.7 %) were made at the take, so the producer kept ahead of the ordered stage for nearly all of them.
- The format, the bytes and the reader are unchanged, and so is every existing repository.

**Negative**
- A session that writes data runs one more task, and makes up to 64 shares it may not use: about 6 ms of processor time.
- A share's secret sits in memory until its record is sealed, not just for the length of one call.

## Alternatives considered

- **Seal the whole key off the ordered stage.** The record's key is expanded from the seed of the blob the record lands in, which only the ordered stage knows. Reserving a blob for each record before the stage would move the record-to-blob decision out of the one place §1 of [ADR-0029](0029-pipeline-and-service-concurrency.md) keeps it.
- **One ephemeral key for many records.** One scalar multiplication would cover a blob instead of a record. But the sealed record key is meant to be copied out of its blob into another ([ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1). Sharing an ephemeral would make the records' shares depend on each other, and changing the construction would need a new format for an optimisation the old one admits.

  > **2026-12 ([ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)).** Taken up from format 12, as [Q30](../open-questions.md#q30--may-one-key-agreement-seal-more-than-one-record)'s option (b). The shares do not come to depend on each other: each still carries the ephemeral public key, and the record's object in the derivation keeps every record's wrapping key its own, so a share copied into another blob opens there alone. A format-12 blob takes no share from this record's pool; below 12 the pool is used as before.
- **Several producers.** One producer prepares about ten thousand shares a second, which keeps ahead of every small-file shape measured here. The take's fallback covers a burst.
- **A depth set by the session's concurrency.** The shares are cheap to hold, and the producer, not the depth, bounds how fast they come.

## What this record does not do

- **Change the format.** A share prepared ahead is what [05 §2.2](../../specifications/repository-format/05-blob.md#22-format-v3-data-blobs-the-sealed-record-key) already describes; that section now says the keypair may be made before the seal.
- **Touch the other seals.** A format-2 blob's one content key, and the provisioning and restore-grant envelopes, are sealed at once, as before; each is one seal, not one a record.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A data record's key is sealed with a share whose ephemeral key and agreement were made ahead, on a producer of the session's pool, so the ordered stage does the key derivation and the AEAD alone; a share seals once and only to its own recipient; the format and reader are unchanged. `Repository.Crypto/PreparedSealingShare`; `Repository.Crypto/SealingSharePool`; `Repository.Packing/BlobWriter`; `Repository/ArchiveSession` |
| 2026-12 | Accepted (related) | The read side measured ([phase-0 §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)): a restore of 80 000 small files at format 10 opens 80 000 record keys in 7.45 s and takes 1.14 times format 2's time; this record left the reader as it was, and the opens are not yet taken off its path. The larger cost there is the catalogue's, at both formats |
| 2026-12 | Accepted (related) | [ADR-0228](0228-a-restore-opens-record-keys-ahead-of-their-reads.md): the read side's counterpart. A restore grant opens the record keys of what a read ahead fetched together across the processor; at 80 000 small files a format-10 restore takes 15.6 to 15.8 s where it took 21.1 to 21.8, and the reader this record left unchanged no longer opens them one at a time |
| 2026-12 | Accepted (related) | [Q30](../open-questions.md#q30--may-one-key-agreement-seal-more-than-one-record) asks whether one key agreement may seal more than one record. Prepared ahead, the share is still about 30 % of the walk's processor for small files archived several at a time ([ADR-0229](0229-small-files-are-archived-several-at-a-time.md) Amendment 2); a scratch build that made it free published 80 000 small files in 9.2–9.4 s against 11.9–12.2. Nothing here changes until it is answered |
| 2026-12 | Accepted (related) | [ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) answers Q30 as its option (b): from format 12 one key agreement seals a data blob's record keys, each record's wrapping key derived with its object, and the writer makes it at the blob's first sealed record. An archive session whose data blobs are stamped 12 opens no pool of prepared shares, and a writer of such a blob takes nothing from one; below 12 this record holds unchanged. The alternative above that set one ephemeral key for many records aside gains a note |
| 2026-12 | Accepted (related) | What leaving this record's pool for one agreement a blob buys, measured ([ADR-0235 Amendment 2](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-2-2026-12--what-one-agreement-a-blob-buys-measured)): on the publish of 80 000 small files four at a time, format 12 takes 6.95 s of 26.07 off the walk's processor, 87 µs a record, which is what a key and its agreement cost alone, and 1.36 s off a publish of 11.79 s. At format 11, which a repository is still created at, the pool and its cost stand as this record built them |
| 2026-12 | Accepted (related) | Format 12 is what this build creates and what the service's upgrade verb moves a set to ([ADR-0235 Amendment 3](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-3-2026-12--format-12-is-what-this-build-creates)), so a set created or upgraded now seals a data blob's record keys under one agreement and its archive session opens no pool of prepared shares. The pool serves the data blobs of sets at formats 3 to 11, as before |
