# ADR-0228 — A restore opens record keys ahead of their reads

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-WOR-003 (a restore grant opens the content plane, and nothing short of it does; unchanged), NFR-PERF-001 (what is held ahead is bounded by a stated number), NFR-PERF-009 (the located, coalesced read this rides)
**Related:** [ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md) (its counterpart on the write side), [ADR-0227](0227-a-restore-asks-the-catalogue-where-a-record-is-once.md) (the lookups this was hidden behind), [ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1 (a key sealed into every data record), [ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md) (a format-3 data record read before its envelope), [ADR-0042](0042-write-only-repositories.md) (the grant), [phase-0 benchmarks §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)

**Built:**
- The opener: `Repository.Packing/SealedContentKeyOpener` opens a batch of record shares together, across the processor, and holds each key, with the share it came from, for the read that asks with that share. It holds at most a stated number, the oldest let go and zeroed first, and zeroes what it holds when disposed.
- The reader: `Repository/RepositoryReader` hands the opener the shares of the format-3 data records its read ahead fetched, and says how many reads took a key opened ahead.
- The tests: `Repository.Tests/RecordKeysOpenedAheadTests` (keys opened ahead answer the reads that ask and are taken by them; another share for the object is opened at its read; a share that does not open ahead is not held and is refused at its read as before; the bound and its order; a key already held is not opened again) and `Repository.Tests/RestoreBreadthTests` (a restore of 24 small files at the format this build creates restores every file byte for byte, and every data record took a key opened ahead).

---

## Context

Every format-3 data record carries its own key, sealed to the repository's X25519 key ([ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1). A restore grant opens it with an agreement, about 95 µs. A format-2 blob had one key for all its records, opened once.

> **2026-12 ([ADR-0235 Amendment 4](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-4-2026-12--a-reader-keeps-a-blobs-agreement)).** From format 12 a data blob's records are sealed under one agreement and their shares carry one ephemeral key. The grant keeps the secret its first agreement with that key gives and opens the blob's other records under it, so the opens this record moves onto the cores are, at 12, one agreement a blob and, for every record, a key derivation and an AEAD. A batch opened ahead opens one share of each ephemeral key before the rest, so the rest find it kept. Below 12 each record still makes its own.

With the catalogue asked once a record ([ADR-0227](0227-a-restore-asks-the-catalogue-where-a-record-is-once.md)), `restore-rate`'s 80 000 small files restore in 21 s at format 10 and 12.6 s at format 2. The 8.4 s between them is the record-key opens. The restore reads one file's records at a time, opening each record's key at its read, so the opens run end to end on one core while the others wait.

The read ahead already fetches a batch of records before their reads: up to 1 024 files' manifests and then their segments, coalesced ([ADR-0068](0068-the-catalogue-directed-restore-read.md)). Each record's share is in those bytes.

## Decision

### 1. Keys are opened when their records arrive

When the reader's read ahead holds a batch of runs, it hands the opener the share of each format-3 data record those runs cover. The opener opens them together, across the processor's cores, and holds each key with the share it came from. A read takes the key for its record when it asks with that same share. Otherwise it opens its key as it always did.

A record is taken to carry a share where its blob's envelope says format 3 or later. With no envelope in hand, it is taken to carry one where every envelope the reader has framed did ([ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md)). A wrong guess costs an agreement that does not open, never a wrong key: the AEAD's tag and associated data decide whether a share opens, and a key is given only to a read of the very share it came from.

### 2. Nothing a read says changes

- A share that does not open ahead is not held. Its read opens it and refuses it with the reason it always gave.
- A key is taken by its read and not kept for another, so a second copy of a record, sealed separately, is opened at its own read.
- A key already held is not opened again when a later read ahead covers its record.

### 3. What is held is bounded, and is no more than the grant

The opener holds at most 8 192 keys ahead, the oldest let go first. That is a read ahead at its 64 MiB budget over records of 8 KiB, with room to spare, at about 112 bytes a key and its share. Every key it lets go, and every key it holds when it is disposed, is zeroed. A record whose key was let go is opened at its read.

A key held ahead is one the grant's scalar opens at any moment. The opener holds that scalar for the whole restore, so holding a key a little earlier lets nothing open that could not be opened.

### 4. The cores are a restore's to use

The opens run on the processor's cores while the read ahead waits for them. A restore a person starts is never paced. A drill or a verification paced by the CPU limit ([ADR-0200](0200-the-background-cpu-limit.md)) is charged for the processor time the opens spend, as for any other, and waits accordingly.

## Consequences

**Positive**
- `restore-rate`'s 80 000 files restore in 15.77 and 15.59 s at format 10, against 21.78 and 21.08 s before, run alternately on memory-backed storage, with every one of the 80 000 data records' keys opened ahead. The processor time is the same, about 26 s: the opens moved off the serial path onto the cores. Format 2, which has no record keys, did not move (12.98 and 12.63 s against 13.08 and 12.41). Format 10 now takes 1.24 times format 2's time, where it took 1.67.
- A drill and a verification read through the same reader, and their reads of format-3 data records take keys opened ahead too.

**Negative**
- A restore holds up to 8 192 opened keys, about a megabyte, until their reads.
- A read ahead now waits for its records' keys as well as its bytes. On a store across a network that wait is a small part of the fetch; on a local one it is spent once on all the cores instead of serially at each read.

## Alternatives considered

- **Open each record's key on its own thread at its read.** The restore reads one file's records at a time, so there is no other read to overlap with until the read ahead's batch, which is where this opens them.
- **Restore several files at once.** It would spread the opens and everything else across the cores. But it is a change to the executor's order, its receipt and its resumption, for a cost this removes without touching them.

  > **Revisited 2026-12 ([ADR-0230](0230-small-files-are-restored-several-at-a-time.md)).**
  > With the opens off the serial path, what is left is the executor's own
  > work on one task: 1.67 cores of 4 busy, 165 µs a small file at format 10,
  > 78 of it the file's content. ADR-0230 writes small files' content several
  > at a time and keeps the order, the receipt and the resumption this
  > alternative would have changed: every item is recorded in plan order, a
  > stop records a whole prefix, and anything resumed is restored alone.
- **Import the grant's scalar once instead of at each open.** It saves a fifth of an open, and leaves the rest on the serial path.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A restore grant opens the keys of the format-3 data records a read ahead fetched, together across the processor, and holds each, bounded, for the read that asks with the same share; a share that does not open, or another share for the object, is opened at its read as before. `Repository.Packing/SealedContentKeyOpener`; `Repository/RepositoryReader` |
| 2026-12 | Accepted (related) | [ADR-0230](0230-small-files-are-restored-several-at-a-time.md) revisits the alternative of restoring several files at once, for small files only. Their content is written several at a time, at most the processor count of them and no more than eight, and every item is recorded in plan order. Specified only |
| 2026-12 | Accepted (related) | [ADR-0235 Amendment 4](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-4-2026-12--a-reader-keeps-a-blobs-agreement): the grant keeps the agreement a format-12 share's ephemeral key gives, at most 64, and opens the blob's other records under it, so a format-12 blob's keys open with one agreement, ahead of their reads or at them; a batch opened ahead opens one share of each ephemeral key before the rest. `Repository.Crypto/KeptAgreements`; `Repository.Packing/SealedContentKeyOpener` |
