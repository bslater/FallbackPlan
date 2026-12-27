# ADR-0243 — A targeted forensic rebuild reads the snapshot its target names

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** amends NFR-PERF-015 (time to the first restored file: a file target now reads the one snapshot it names, where it read every snapshot); keeps FR-MAN-010 (a target not there is reported not found) and FR-ARCH-006 (the rebuild still trusts only what authenticates)
**Related:** [ADR-0240](0240-a-backup-publishes-where-it-put-what-it-made.md) (the placement hint, which made the snapshots the larger cost), [ADR-0242](0242-a-full-load-opens-eight-blobs-at-a-time.md) (the window a whole rebuild now reads its snapshots through), [specification 01 §2](../../specifications/repository-format/01-object-layout.md) (where a snapshot is filed), [architecture 02 §8.2](../architecture/02-repository-format.md#82-forensic-rebuild)

> **Amendment 1 (2026-12):** the command line's `restore-file --snapshot` finds the snapshot it names the same way. See [Amendment 1](#amendment-1-2026-12--restore-file-reads-the-snapshot-it-names).

**Built:**
- The key: `Repository.Packing/MetadataStoreKeys` says whether a key is where a snapshot with a given identifier is filed.
- The window: `Storage.Abstractions/ListingReadAhead` reads a listing the reader has already narrowed.
- The rebuild: `Repository.Catalogue/Forensic/ForensicRebuilder`.
  - A snapshot or file target reads the snapshot keys that name it, and the rest only when none of them holds it.
  - A whole rebuild reads every snapshot, eight at a time, in listing order.
- The tests: `Repository.Tests/EndToEnd/ForensicSnapshotReadTests`.
  - A snapshot target and a file target each read one snapshot, the one they name.
  - A target filed under a key that does not name it, with its own key holding another snapshot, is found among the rest.
  - A target no snapshot holds reads every snapshot and is not found.
  - A whole rebuild reads eight snapshots at once and projects every one.
- Since Amendment 1, the command line: `Cli/CliApplication` finds the snapshot `restore-file --snapshot` names among the keys that name it first, and the rest only when none holds it. Held by `Cli.Tests/RestoreFileSnapshotLookupTests`.

---

## Context

A targeted forensic rebuild asks for one snapshot, or one path in a snapshot, once the index is gone. After it scans the metadata footers, it resolves what its target needs by walking from the snapshot's root. To find that snapshot it listed `snapshots/` and read every object there, one after another. It decoded each and kept the one whose identifier matched.

NFR-PERF-015 says a file target reads "the snapshot", and the benchmark measuring it targets a record, which reads no snapshot at all. So neither counted the rest. With the placement hint ([ADR-0240](0240-a-backup-publishes-where-it-put-what-it-made.md)), a target's footers are reached in about a third of a second through a 30 ms round trip. A repository that has kept a thousand snapshots then spent about half a minute more reading the snapshots it did not want, one round trip each. That made the snapshots the larger part of the time to the first file.

A snapshot is filed at `snapshots/<device-id>/<backup-set-id>/<snapshot-id>` ([specification 01 §2](../../specifications/repository-format/01-object-layout.md)). A target names the snapshot's identifier, not its device or set, but the key's last segment is enough to find it in the listing.

## Decision

1. **A target reads the keys that name it first.** A snapshot or file target lists `snapshots/` and reads only the keys whose last segment is its identifier.
2. **The key is never evidence.** What is read is the snapshot its own authenticated manifest says it is, as before. If none of the keys that name the target holds it, the rebuild reads every other snapshot. That covers a key holding another snapshot, a manifest that will not open, and no key naming the target. So a target filed where it should not be is found as a rebuild that read everything found it, and a target no snapshot holds is reported not found as before.
3. **A whole rebuild reads eight at a time.** With no target, every snapshot is read through `ListingReadAhead`, eight at once, and each is projected and walked in listing order, as it was.
4. **What a target does not read, it does not report.** A targeted rebuild that read only its own snapshot says nothing of another that is damaged. A whole rebuild, or a target not found where its key says, still reads and reports every snapshot.

## Consequences

- Through a 30 ms round trip, a file target in a repository of 10 snapshots rebuilds in 585 to 697 ms, where it took 868 to 976 ms, measured twice. It reads 1 snapshot rather than 10. The saving is a round trip for every other snapshot the repository keeps.
- A whole rebuild of the same repository takes 1 486 to 1 487 ms, where it took 1 764 to 1 767 ms.
- A target filed under a key that does not name it costs a second listing and every snapshot read, as one read and a listing cost before.
- Nothing about what a rebuild trusts changes. The key decides only which snapshots are read first.

## Alternatives considered

- **Read only the keys that name the target, with no fall-back.** It saves the second listing when the target is absent, but a snapshot filed under the wrong key would then be not found, where before it was found. The fall-back costs nothing when the key is right.
- **Read every snapshot eight at a time for a target too.** It would wait out an eighth of the round trips rather than none of them, and still decode every snapshot to keep one.
- **Ask the target for its device and set as well, and read the one key.** A person asking for a snapshot names it by its identifier, and the listing gives the rest.

## What remains

- The catalogue projector, the command line's snapshot lookup and the service's snapshot surveys still read every snapshot one at a time. Each reads every snapshot for its own reason, and most read the local staging archive.

  > **2026-12, later.** The catalogue projector and the publication survey read eight snapshots at a time since [ADR-0242 Amendment 2](0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-2-2026-12--a-catalogue-projection-and-a-publication-survey-read-eight-snapshots-at-a-time). The command line's snapshot lookup, and the survey of sequences the service reads from its own metadata store, still read one at a time.

  > **2026-12, latest.** The command line's lookup reads the snapshot it names since [Amendment 1](#amendment-1-2026-12--restore-file-reads-the-snapshot-it-names). The survey of sequences still reads one at a time; it reads only the set's own metadata store on the machine.

---

## Amendment 1 (2026-12) — restore-file reads the snapshot it names

**Context.** `restore-file --snapshot <id>` restores the one file of the snapshot it names. To find that snapshot, it listed `snapshots/` and read and opened each object in turn until it met the one whose identifier matched. That cost a read, and a decryption, for every snapshot listed before it: half the repository on average. For each one that would not authenticate, it warned that the object had failed authentication, though the person had asked for another snapshot. The repository it reads is the path `--repo` names: a disk, or a share mounted from elsewhere, where each read is a round trip.

**Decision.**

1. **It reads the keys that name the snapshot first**, as a targeted rebuild does (decision 1 above). If none of them holds it, it reads the rest, eight at a time through `ListingReadAhead`, in listing order, and stops at the first that holds it.
2. **The key is never evidence**, as decision 2 holds. A snapshot filed under a key that does not name it is found among the rest, and a snapshot nothing holds is still not found.
3. **It warns only of what it reads.** A snapshot that will not open is still warned of when the lookup reads it. A snapshot filed where its key says is the first read, so nothing listed before it is read or warned of.
4. **The rest wait.** No other snapshot is read while one its key names might still be the answer.

**Consequences.**

- A restore of a snapshot filed under its own key reads that one snapshot, wherever the repository lists it.
- A snapshot that will not open is no longer warned of when the restore is for another one.
- When the rest are read, up to seven past the snapshot found may be read and discarded. Their warnings are not given, because the lookup stops reading at the match.

**Tests.** `Cli.Tests/RestoreFileSnapshotLookupTests`:

- With the snapshot listed first tampered so it will not open, a restore of the second gives the second's file and says nothing of the first.
- A snapshot moved under a key that names no snapshot is found and restored.
- A snapshot no key holds is not found, and nothing is written.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A snapshot or file target reads the snapshot keys that name it, and the rest only when none holds it; a whole rebuild reads its snapshots eight at a time through `Storage.Abstractions/ListingReadAhead`. Through a 30 ms round trip, a file target in 10 snapshots rebuilds in 585 to 697 ms rather than 868 to 976 ms |
| 2026-12 | Note | What remains notes that the catalogue projector and the publication survey read eight snapshots at a time since ADR-0242 Amendment 2 |
| 2026-12 | Amendment 1 | `restore-file --snapshot` reads the snapshot keys that name its snapshot, and the rest only when none holds it, through `Storage.Abstractions/ListingReadAhead`; it no longer warns of a snapshot it was not asked for. What remains gains a scoped note |
