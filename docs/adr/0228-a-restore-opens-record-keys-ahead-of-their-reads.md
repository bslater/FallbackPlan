# ADR-0228 — A restore opens record keys ahead of their reads

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-WOR-003 (a restore grant opens the content plane, and nothing short of it does; unchanged), NFR-PERF-001 (what is held ahead is bounded by a stated number), NFR-PERF-009 (the located, coalesced read this rides)
**Related:** [ADR-0226](0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md) (its counterpart on the write side), [ADR-0227](0227-a-restore-asks-the-catalogue-where-a-record-is-once.md) (the lookups this was hidden behind), [ADR-0052](0052-relocatable-records-format-v3.md) Amendment 1 (a key sealed into every data record), [ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md) (a format-3 data record read before its envelope), [ADR-0042](0042-write-only-repositories.md) (the grant), [phase-0 benchmarks §8](../phase-0-benchmarks.md#8-a-whole-snapshot-restore-of-many-small-files)

**Built:**
- The opener: `Repository.Packing/SealedContentKeyOpener` opens a batch of record shares together, across the processor, and holds each key, with the share it came from, for the read that asks with that share. It holds at most a stated number, the oldest let go and zeroed first, and zeroes what it holds when disposed.
- The reader: `Repository/RepositoryReader` hands the opener the shares of the format-3 data records its read ahead fetched, and says how many reads took a key opened ahead.
- The tests: `Repository.Tests/RecordKeysOpenedAheadTests` (keys opened ahead answer the reads that ask and are taken by them; another share for the object is opened at its read; a share that does not open ahead is not held and is refused at its read as before; the bound and its order; a key already held is not opened again) and `Repository.Tests/RestoreBreadthTests` (a restore of 24 small files at the format this build creates restores every file byte for byte, and every data record took a key opened ahead).
- A read ahead asks for a held key by object before finding its share ([Amendment 1](#amendment-1-2026-12--a-read-ahead-asks-for-a-held-key-by-object-before-finding-its-share)): `Repository.Packing/SealedContentKeyOpener` says by object whether it holds a key, taking none, and `Repository/RepositoryReader` asks it before locating a record and counts the shares it found and the keys it found held, which `PerformanceTests/RestoreRateBenchmark` prints. The tests: `Repository.Tests/RecordKeysOpenedAheadTests` and `Repository.Tests/RestoreBreadthTests`.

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

  > **2026-12 ([Amendment 1](#amendment-1-2026-12--a-read-ahead-asks-for-a-held-key-by-object-before-finding-its-share)).** The read ahead asks by object whether a key is held before it locates the record or finds its share, so a record whose key is held is not looked for at all. Which keys are opened ahead, and which read is given one, is unchanged.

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

## Amendment 1 (2026-12) — a read ahead asks for a held key by object before finding its share

[ADR-0235 Amendment 5](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-5-2026-12--what-still-separates-format-12-from-format-2-attributed) found a restore's loop finding again, for each small file, a key its read ahead had already opened. Before reading a file's records the engine prefetches them, and the reader went on to locate each record, slice its share out of the bytes held and hand it to the opener, which found the key held and opened nothing. Amendment 5 named asking first, by object, as its second follow-up and expected most of 1.8 µs a file, about 0.13 s of a restore of 80 000 small files. [ADR-0224 Amendment 1](0224-format-10-a-records-stored-length-is-padded.md#amendment-1-2026-12--a-reader-takes-a-raw-frame-without-the-decoder) had just found that the first follow-up's estimate did not hold, so this one was measured in place before anything was built.

**Measured first.** Two scratch builds, not committed, ran `restore-rate` as ADR-0235 Amendment 5 ran it: 80 000 files of 8 000 bytes published as one snapshot through a catalogue four at a time and restored through the restore executor, the files on memory-backed storage, one process a run, on the cloud container it names, four cores of an Intel Xeon at 2.30 GHz with .NET SDK 10.0.405. The first timed a file's own prefetch and its step that finds keys to open, at formats 12 and 2, each as built and asking by object first, the four arms rotated for eight rounds. The second took three treatments by turns, file by file inside each process: as built, asking by object first, and as built with its pieces timed apart. It ran at formats 12 and 2 for eight rounds, so that the first two treatments met the same machine in every run. In every run at format 12 every key a file's own prefetch asked about was held, and it opened none: the read ahead beside the loop had opened each before the loop reached its file.

| A file's own prefetch at format 12, in place | As built | Asked by object first |
|---|---:|---:|
| Its step that finds keys to open | 2.06–2.09 µs | 1.21–1.29 µs |
| — the record located: its blob, class and stamp | 0.38 µs | |
| — its share sliced out of the bytes held | 0.31 µs | |
| — the opener asked with the share, the key held | 1.08 µs | |
| The prefetch, whole | 3.43–3.56 µs | 2.60–2.64 µs |

The ranges are the two builds' medians, and the pieces the second build's. Within each run of the second build, asking first took 0.79 µs a file off the step (−1.20 to +1.23, less in six runs of eight) and 0.92 µs off the whole prefetch (−2.09 to +1.23, less in seven). Across the runs of the first, round by round, it took 0.82 µs (−1.10 to +0.25, less in seven) and 1.01 µs (−1.41 to +0.25, less in seven). That is 0.06 to 0.07 s of the restore, and it is on the restore's critical path: the executor assembles one file after another, each file's prefetch inside its assembly, while the read ahead fills the next batch beside it. At format 2, whose records carry no share, asking first moved the step by +0.06 µs (−1.48 to +0.18). Round by round, format 12's step cost 1.04 to 1.35 µs more than format 2's.

Alone, on one thread with its data in cache, asking the opener with a sliced share about a key it holds took 0.53 to 0.56 µs and asking by object 0.09, medians of seven rounds, run twice. In place, asking first kept 1.2 to 1.3 µs of the step's 2.1, where the locating and the slicing it skips were 0.7: in place the lookup cost most of what asking with the share had. Both take the opener's lock, which the read ahead also takes beside the loop to hold the keys it opened; what the lookup costs in place beyond its cost alone is not attributed further here. So asking first takes out the locating and the slicing, about 0.8 µs a file, not the 1.8 Amendment 5 expected. It was built because that is on the restore's serial loop and over 0.05 s of the restore; under that, this would have been a note and not a change.

**The decision.** A read ahead asks the opener, record by record, whether it holds a key for the record's object before it locates the record or slices its share. Where one is held it goes on to the next record. Where none is, it locates and slices as before, and the opener opens what it is handed.

**What a key is given to does not change.** A read ahead never gives a key: it decides only whether to open one. The opener already declined to open a share whose object had a key held, by object and whatever share that key came from (§2). Asking first decides the same thing before the work rather than after it, so what is opened ahead is unchanged. What a key is given to is decided at its read, and that check is untouched: a key held ahead is given only to a read of the very share it came from, in a container whose stamp names the derivation that opened it, and is taken by that read. A read of another share for the object, another copy of the record sealed apart, opens its own key at its read and lets the held one go, zeroed. Asking takes nothing and gives nothing.

One order of events differs. A read that takes a key between a read ahead's question and the opener's own check used to be followed by the read ahead opening that key again, held for a read that might come. Now the record's next read opens it. Either way the key is one the grant opens, for a read of its own share.

**What was built.**

- `Repository.Packing/SealedContentKeyOpener` answers whether a key opened ahead is held for an object, under the lock that guards what is held, and takes nothing.
- `Repository/RepositoryReader` asks it before locating each record whose key it would open ahead, and makes its list of shares only once it finds one. It counts the shares it found and the records whose keys it found held, and `restore-rate` prints both.

**Tests first.** The new tests failed to compile against the missing lookup and counts: 15 errors in two files of `Repository.Tests`. With the lookup and the counts in place and the reader not asking, which is how it found shares before, three of the six new cases failed: the restore of 24 small files at formats 12 and 11 found 48 shares where 24 were wanted, and a read ahead asked again about a held key found its share again, 7 where 6. The two tests of the lookup itself passed once it existed, and so did the restore at format 2, whose records carry no share.

- `Repository.Tests/Packing/RecordKeysOpenedAheadTests`: a key opened ahead is found by its object, asked twice, and an object with none is not; asking takes nothing, the keys held and answered staying as they were, and once a read takes a key its object has none. A key found by its object is still given to no read of another share of it: that read opens its own, and the held key is let go.
- `Repository.Tests/EndToEnd/RestoreBreadthTests`: a restore of 24 small files through the catalogue and the restore executor at formats 12 and 11 finds each data record's share once, each file's own prefetch finding its key held by object, and restores every file byte for byte; at format 2 it finds no share and no key held. A read ahead as a restore's goes, the manifests and then their six segments at format 12, finds six shares; a file's own prefetch then finds its key held and slices nothing; once the file's read has taken the key, its next prefetch finds the share again and opens it ahead for the next read.

No pre-existing test changed but those two classes, which each gained tests and a clause of their class's comment. Everything else passed unchanged, among it §2's own tests of a key already held and of another share for the object, and ADR-0235 Amendment 4's counts of the agreements a restore makes.

**Mutants.** Seven were tried, each against `RecordKeysOpenedAheadTests`, `RestoreBreadthTests`, `OneAgreementABlobTests`, `AgreementSealedRecordTests`, `AgreementSealedArchiveTests`, `SeveralReadsAtOnceTests`, `ReadAheadBesideTheRestoreTests` and `RawFrameReadTests`, 72 cases, and each was killed; none survived.

- *The lookup never asked,* every share found again as before: three, the restores at formats 12 and 11 and the read ahead asked again about a held key.
- *The share check at the read removed,* a held key given to a read of any share of its object: two, the new test of a key found by its object and §2's own test of another share for the object, which predates this amendment.
- *Either count not kept,* one mutant each: the same three each.
- *A key found held still having its share found,* the read ahead asking and going on regardless: the same three.
- *The lookup taking the key it finds:* six, among them two that predate this amendment, the restore whose every data record took a key opened ahead and the restore at format 11's count of agreements, each now opening at its read a key the question took.
- *The lookup answering held for every object,* so that nothing is opened ahead: eight, the restore at format 2 among them, which then found keys held where none are, and two that predate this amendment, the restore whose every data record took a key opened ahead and several files restored at once, each record's key to its own read.

**Measured end to end.** `restore-rate` as above, three arms, the order rotated each round, for ten rounds: format 12 with the change, format 12 on the build before it, built from an export of the commit before, and format 2 with the change. Nothing else ran on the machine: over each run it was busy within 0.5 s of the run's own processor time, and the one-minute load at each run's start, the run before still in it, was 1.3 to 3.0, and 3.8 at the first. Every restore was complete. With the change, at format 12 the reader found 80 000 shares, one a data record, and 80 000 keys held by object, one a file; at format 2, none of either.

Medians of the ten runs, with their range:

| | Format 12, asking first | Format 12, before it | Format 2 |
|---|---:|---:|---:|
| The restore | 6.63 s (6.18–8.22) | 6.46 s (5.94–7.98) | 5.95 s (5.49–6.70) |
| Its processor | 11.14 s (10.21–13.72) | 11.05 s (9.69–12.84) | 9.12 s (8.41–10.07) |
| Allocated a file | 44.85 KiB (44.80–44.90) | 45.30 KiB (45.20–45.30) | 35.6 KiB |
| The collector's pauses | 0.64 s (0.56–0.80) | 0.65 s (0.59–0.85) | 0.57 s (0.49–0.75) |

Round by round, asking first moved the restore by −0.08 s (−1.80 to +1.46), sooner in six rounds of ten, and its processor by −0.22 s (−2.63 to +2.22). That is within noise: each arm's restore spread about two seconds across its rounds, and the 0.06 to 0.07 s timed in place is far inside that. What every run does show is the allocation, 0.45 KiB a file less: the lists a file's own prefetch no longer makes to hand the opener a share it would not open. Format 12 restored 0.48 s after format 2 with the change and 0.71 s after it without.

**What is left.** Of the 2.1 µs the step took a file at format 12, 1.2 to 1.3 µs stay: the lookup under the opener's lock, which in place cost most of what asking with the share had, and `Distinct` over the file's one object, which the prefetch runs once to fetch and once to find keys, 0.36 to 0.42 µs alone each time. Neither is taken here.

**What a person gets.** Nothing a read says changes, and nothing written. A restore's loop no longer finds again the share of a key its read ahead opened, about 0.06 to 0.07 s of a restore of 80 000 small files at format 12 in place; within noise end to end over ten rounds.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | A restore grant opens the keys of the format-3 data records a read ahead fetched, together across the processor, and holds each, bounded, for the read that asks with the same share; a share that does not open, or another share for the object, is opened at its read as before. `Repository.Packing/SealedContentKeyOpener`; `Repository/RepositoryReader` |
| 2026-12 | Accepted (related) | [ADR-0230](0230-small-files-are-restored-several-at-a-time.md) revisits the alternative of restoring several files at once, for small files only. Their content is written several at a time, at most the processor count of them and no more than eight, and every item is recorded in plan order. Specified only |
| 2026-12 | Accepted (related) | [ADR-0235 Amendment 4](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-4-2026-12--a-reader-keeps-a-blobs-agreement): the grant keeps the agreement a format-12 share's ephemeral key gives, at most 64, and opens the blob's other records under it, so a format-12 blob's keys open with one agreement, ahead of their reads or at them; a batch opened ahead opens one share of each ephemeral key before the rest. `Repository.Crypto/KeptAgreements`; `Repository.Packing/SealedContentKeyOpener` |
| 2026-12 | Accepted | [Amendment 1](#amendment-1-2026-12--a-read-ahead-asks-for-a-held-key-by-object-before-finding-its-share): a read ahead asks the opener by object whether a key is held before it locates a record or finds its share, the second change ADR-0235 Amendment 5 named, measured in place before it was built. Every key a file's own prefetch asked about at format 12 was held, and asking first took 0.79 to 0.82 µs a file off the 2.1 its step took, 0.06 to 0.07 s of the restore on its serial loop, where 1.8 µs were expected: the locating and the slicing go, and the lookup under the opener's lock costs in place most of what asking with the share did. What a key is given to is decided at its read and is unchanged. Tests first; seven mutants, all killed. Ten rounds of the restore of 80 000 small files, alternated with the build before it and with format 2, moved format 12's restore by −0.08 s (−1.80 to +1.46), within noise, and it allocates 0.45 KiB a file less. `Repository.Packing/SealedContentKeyOpener`; `Repository/RepositoryReader`; `PerformanceTests/RestoreRateBenchmark`; `Repository.Tests/RecordKeysOpenedAheadTests`; `Repository.Tests/RestoreBreadthTests` |
