# ADR-0090 — A backup's hints are one pack

**Status:** Accepted
**Date:** 2026-10
**Requirements:** NFR-PERF-008 (measured, and met for everything but the blob covers); keeps NFR-PERF-005 and FR-MAN-003
**Related:** [ADR-0007](0007-logical-object-identifiers-in-manifests.md) Amendment 2 (the per-file hint this replaces for writing), [ADR-0088](0088-a-backups-percentage-is-what-it-has-backed-up.md) decision 4 (the sixteen-at-once writes this replaces, and the alternative it rejected), [ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md) §Decision 7 (why a hint takes the intent's sequence), [ADR-0009](0009-garbage-collection-safety.md) (the blob covers that remain), [Q21](../open-questions.md#closed), [specification 06 §11](../../specifications/repository-format/06-manifests.md#11-source-identity)

**Built:**
- The pack: `Repository.Format/Manifests/SourceIdentityPack` — the body and its codec, object type `0x11` in `Domain/ObjectType`, its key in `Repository.Packing/MetadataStoreKeys`.
- The writer: `Repository/ManifestBuilder` seals and puts a publication's packs, and `Repository/SnapshotPublication` writes one in place of a hint per created version, before the snapshot record as before.
- The readers: `Repository/SourceIdentityPackIndex` reads one device's packs up to a bound; `Repository/SourceIdentityLookup` keeps the per-file reader and asks it only for a source key no pack names, and only where per-file hints exist.
- The tests:
  - `Repository.Tests/UploadBudgetTests` — NFR-PERF-008 measured by the kind of object each request was for, first backup and incremental: the requests beside the blobs are the same for the same bytes in 64 files as in 1 024, and for 16 changed files as for 256; each blob is covered by one intent extension of its own; per GiB at the object-store blob profile, data blobs are within 10 and everything but the blob covers within 20
  - `Repository.Tests/HintPackTests` — a backup writes one pack and no per-file hint; a backup that creates nothing writes none; more hints than a pack holds become numbered parts in source-key order; the index answers the newest version at or before its bound, reads only its device's packs, and refuses a pack filed under another key; after a rebuild, renamed files find their ancestors through the pack with one read however many ask; per-file hints an older installation left still answer, alone and beside packs
  - `Repository.Tests/SourceIdentityPackCodecTests` — the body pinned to a vector built by hand from the text; canonical whatever order its entries arrive in; one entry per source key; refused when empty, too full, out of order, repeated, of an unknown schema or followed by trailing bytes
  - `Domain.Tests/ObjectTypeTests` — `0x11` assigned, `0x12` the first value above the range
  - `Repository.Tests/BackedUpProgressTests`, `InterruptionTests/TreeSnapshotInterruptionTests`, `Repository.Tests/IncrementalBackupTests` — the pack goes out before the snapshot record; the put sweep covers the eleven puts a tree publication now makes; deleting every hint, of either shape, costs only a rename's ancestry

---

## Context

A backup records, for each file version it creates, which file on disk the version came from: its **source-identity hint** (06 §11). After a catalogue rebuild the catalogue has paths but no identities, and the hints are what let a renamed file keep its history rather than start a new one.

[Q21](../open-questions.md#closed) decided how they are stored, and [ADR-0007](0007-logical-object-identifiers-in-manifests.md) Amendment 2 recorded it: **one object per created version**, at a key derived from the file's identity, so a reader lists one prefix to find one file's history. Q21 weighed that against one object per snapshot naming every file, which cost about 52 bytes per file every run, and chose the per-file object. It named the price plainly: "one store object, and on a metered store one request, per changed file". [ADR-0088](0088-a-backups-percentage-is-what-it-has-backed-up.md) then wrote them sixteen at a time, because one after another they had taken four minutes at the end of a 9 190-file first backup. It rejected packing them on the same ground Q21 gave.

The owner's first backup was 4.48 GB in 9 190 files. Its hints were 9 190 store objects: about 2 000 requests per GB, from hints alone. NFR-PERF-008 allows a backup 20 requests per GB in all. Nothing measured that half of the budget ([architecture 05 §5](../architecture/05-storage-providers.md#5-request-economics) said so), so the gap had never been seen. Concurrency hid it on a local disk; a store that charges by the request would not.

Q21 compared two shapes and there is a third. A **pack of what the backup created** costs bytes in proportion to what changed, as the per-file hint does, and one request a backup, as the whole-tree map did. What it gives up is the per-file reader's one-listing lookup.

## Decision

1. **One pack per publication.** A publication writes the source-identity hints of the versions it created as one standalone metadata record of type `0x11` at `hints/identity-pack/<device>/<captured-at>/<snapshot>/<part>` (06 §11.5). The body names the device, the snapshot, its capture time and the part, then pairs of a source key and the version captured from it, ascending by source key, each key once. Past 131 072 versions a publication writes further parts, numbered from 0. A full pack is under 7 MB, well inside the 16 MiB a standalone metadata object may be.

2. **Written where the hints were.** Before the snapshot record, under the intent's sequence number (ADR-0022 §Decision 7), and advisory. A store that refuses or faults the put costs a later reader the renames that pack would have answered, never the publication. The rule that a hardlink group's source key publishes nothing is unchanged.

3. **Read once, in the window a rebuild opens.** A publication whose catalogue has no identities for the prior snapshot reads its device's packs up to that snapshot's capture time, in key order, and a later entry for a source key replaces an earlier one. That is one listing and one read a pack, however many files ask. A pack that will not read, authenticate or parse, or whose body disagrees with its key, is passed over. The key is not covered by the AEAD, so a pack moved to an earlier time must not answer a bound its own body postdates.

4. **Per-file hints are read, never written.** Repositories hold them from every backup before this one, and the owner chose to keep reading them rather than migrate. A source key no pack names is asked of them, but only if the repository holds any, which one listing of `hints/identity/` settles. A pack's answer is taken without asking: a device's per-file hints all predate its first pack.

5. **Measured, with the remaining term named.** `Repository.Tests/UploadBudgetTests` counts every request by kind and builds the per-GiB figure from the terms, at the object-store blob profile (128 MiB):

   | Backup | Requests per GiB | Blob covers | Everything else |
   |---|---|---|---|
   | First backup, ~490 KB a file | 23 | 9 | 14 |
   | First backup, 16 KiB a file | 25 | 10 | 15 |
   | Incremental, ~490 KB a file | 25 | 9 | 16 |
   | Incremental, 16 KiB a file | 27 | 10 | 17 |

   The first row was about 2 200 before this record. The **blob covers** are what remains over 20. Every blob is preceded by the journal's intent extension that covers it (08 §4), so a blob costs two requests. Covering several blobs with one extension is GC-safety machinery ([ADR-0009](0009-garbage-collection-safety.md)) and is owed separately. The suite pins the term at one cover per blob, so that change will show, and holds everything beside it to the 20.

   > **Amended 2026-10 ([ADR-0092](0092-a-backup-names-its-blobs-a-batch-at-a-time.md)).** The blob covers are paid. A publication names its blob numbers a batch at a time, the first eight in its write intent and each later batch in one extension, so a GiB's 9 or 10 blobs cost one extension rather than 9 or 10. The totals are 15–18 per GiB, the suite holds the whole of each to 20, and NFR-PERF-008 is met.

## Consequences

- **A first backup ends sooner.** On the owner's backup, 9 190 small writes at each location become one. On a metered store, a request per created file becomes a request per backup.
- **The cold window reads more and lists less.** A reader after a rebuild reads every pack its device wrote up to the bound, which is one read per backup, and holds an entry per source key it found, about 80 bytes each. That is paid once per rebuild, by the one publication that runs while the catalogue has no identities. Against that, it no longer pays a listing and a read for each renamed or new file.
- **No format version.** The pack is a new object type under a new prefix, and hints were always advisory. A reader from before this record never lists `hints/identity-pack/`, finds no hint and matches by path, which is correct and only misses renames. The type is assigned in 02 §3.1 as the earlier hint types were.
- **Carried like any hint.** The pack lives under `hints/`, so the replicator, the copy-back and peer convergence carry it without a change.
- **The finishing count lands at once.** Contract 1.54's `hints_total` and `hints_written` count the pack's entries, and they land together when the pack does.
- **Not collected, as hints never were.** A pack names versions that later snapshots go on holding unchanged, so the pack, not the snapshot that wrote it, is what answers for them. 06 §11.4 permits collecting a hint once its snapshot is gone; nothing does.

  > **Packs collected (2026-12, [Amendment 1](#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held)).** A retention pass that deletes collects a pack once its snapshot is gone and no version it names is held, which is this bullet's reason made a rule. Per-file hints are still not collected.

  > **Per-file hints collected (2026-12, [Amendment 2](#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it)).** A per-file hint goes once its snapshot is gone and no snapshot still listed is answered by it.

## Alternatives considered

- **Keep the per-file hint and exempt hints from the budget.** On a store that charges by the request, a request per file is most of what a first backup costs. An exemption would make the budget describe something other than the bill.
- **One object per snapshot naming every file.** Q21's rejected shape: bytes in proportion to the repository every run, which NFR-PERF-005 forbids.
- **Shard the pack by source key.** A reader could then list one shard rather than read every pack. But a backup would write up to one object per shard, 32 for one base32 character, more than the budget's whole allowance beside the blobs. And the reader it speeds runs once per rebuild.
- **Load the packs into the catalogue when it is rebuilt.** The cold window would close: the rebuilt catalogue would have identities again. It needs a catalogue schema change and a projection step, for a window one publication long. Deferred.
- **Migrate per-file hints into packs.** The owner chose to keep reading them. A migration would rewrite advisory objects to save a listing in a window that rarely opens.

## Amendment 1 (2026-12) — a pack goes once its snapshot is gone and no version it names is held

A pack was never deleted. One accrued for every publication that created a version, about 52 bytes an entry, and the reader after a catalogue rebuild reads every pack its device wrote up to its bound. A repository's packs therefore grew with every file version it had ever made, long after retention had let those versions go.

**The rule.** A retention pass that deletes collects a pack when both hold:
- **Its snapshot is gone.** The snapshot its key names is not listed, or was swept by this pass.
- **No version it names is held.** None of the versions it names is reachable from a snapshot the pass protects, by the mark the pass already makes.

The snapshot alone is not enough, for the reason the Consequences gave: a file left unchanged keeps the version the first backup made, and the first backup's pack is the only one naming it.

**Why that changes no answer a reader gets.** A reader asks for the version a listed snapshot held. That version is held. It is also the newest entry for its source key at that snapshot's capture time, since a later version of the same file would be what the snapshot held. So a pack none of whose versions is held answers no such question. What its deletion can change is the answer for a source key the bounding snapshot no longer holds at all. That is a version no snapshot holds, which a reader could only match by size and modification time anyway.

**The order of reads.**
- A pack is written before its snapshot, under a write intent retired after it.
- The pass lists `hints/identity-pack/` **before** it reads the journal.
- So a listed pack's publication either retired its intent before the journal was read, and its snapshot is in the survey read after it, or held an intent the journal shows live.
- The pass collects no pack beside a backup in flight, as it collects no blob ([ADR-0009 Amendment 8](0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names)).
- A pack written after the listing is not judged.

A backup that outruns its intent's declared duration, outside the service, is the one case the hold misses. Its pack can then go before its snapshot is published. That costs a later rebuild the renames that pack would have answered, never a backup. The same case already leaves its blobs to the hold's other half.

**Which passes.** Only a pass that applies, carries out more than deletion requests, has a plan that may delete, and is not beside a backup. A plan that may delete has walked every protected snapshot whole, so the mark is the whole held set.

**No tombstone, grace or reclaim grant**, for the reason ADR-0240 Amendment 2 gives for a placement part: nothing reaches a pack, and a reader that finds one absent matches by path.

**Read rarely.** A pack under a listed snapshot is never read: the key says whose it is. Of the rest, a pack that names a held version is kept. The service's catalogue keeps that version as its **witness** (`identity_pack_witnesses`, catalogue schema 24), so the pack is kept unread while the witness is held, and read again only once it goes. One version a pack, not the pack's whole list, because the first backup's packs can name millions. A pack that will not read, authenticate or parse, or disagrees with its key, is left alone.

**What it costs.** One listing of `hints/identity-pack/` a deleting pass, a read for each pack of a gone snapshot whose witness is not held, and a delete for each pack collected. A dry run makes none of them. The pass reports the count (`RetentionReport.IdentityPacksCollected`) and logs it as event 2906.

**The tests.**
- `Retention.Tests/IdentityPackCollectionTests` has three:
  - The pass that sweeps the first two days' snapshots collects the second day's pack, which named the churned file alone. It keeps the first day's, which names the unchanged file every later snapshot holds, and the third day's, whose snapshot is listed.
  - A pack of no listed snapshot, naming no held version, survives a dry run and a pass beside a backup, and goes at the next applying pass. A pack under a listed snapshot stays, whatever it names. So does a pack written the moment the pass reads the journal.
  - With a catalogue, the first pass reads only the swept snapshots' packs, and the second reads none.
- `Repository.Tests/IdentityPackWitnessTests` holds the catalogue's side: a witness kept is read back across a reopen, a later one replaces it, and one forgotten is gone.
- `Retention.Tests/CollectionInterruptionTests` counts a pack's delete among the writes a pass is cut in front of. Its measured pass collects the swept snapshot's pack, and after every cut the next pass leaves the store the uncut pass leaves.

Five changes to the pass each failed a test:
- Listing the packs after the journal, and judging them beside a backup, each failed the second test.
- Ignoring whether a version is held failed the first.
- Ignoring the witness failed the third.
- Not counting the pass's own swept snapshots as gone failed the first and the third.

**What remains.** Per-file hints (06 §11) are still not collected. Their keys name their snapshot as a pack's do, but there is one for every version an older backup created, and listing them each pass is what ADR-0090 was written to stop paying for.

> **Done (2026-12, [Amendment 2](#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it)).** A per-file hint goes once its snapshot is gone and no snapshot still listed is answered by it. That is judged from its key, so a pass reads none, and the listing this paragraph feared costs a thousandth of what writing them did.

## Amendment 2 (2026-12) — a per-file hint goes once no snapshot still listed is answered by it

Amendment 1 left the per-file hints of 06 §11.4 uncollected. An installation from before the packs published one for every version it created. No publication writes one now, so a repository that has them keeps every one it ever had.

**The rule.** A retention pass that deletes collects a per-file hint when both hold:
- **Its snapshot is gone.** The snapshot its key names is not listed, or was swept by this pass.
- **No snapshot still listed is answered by it.** A reader asks the hints under a file's source key for the newest one at or before the capture time of the snapshot its catalogue rebuild opened from. So a hint captured at *t* is the answer for a snapshot captured from *t* up to, and not including, the next later hint for the same file. It is needed while a listed snapshot falls in that span.

**Why this rule and not a pack's.** A pack's rule asks whether a version it names is held, which needs the pack read. A per-file hint's key names its source key, its capture time and its snapshot, and that is all the reader's question takes. So a hint is judged from the listing alone, and every listed snapshot gets the same answer before the pass and after it. Hints captured at the same moment for the same file share their span, so which of them a reader takes does not matter.

**The order of reads** is a pack's. The hints are listed before the journal, and none is judged beside a backup. No publication of this installation writes one, but an older installation still publishing to the same repository writes its hints before its snapshot.

**Which passes.** The same as for a pack: one that applies, carries out more than deletion requests, has a plan that may delete, and is not beside a backup.

**What it costs.**
- One listing of `hints/identity/` each deleting pass. That is one request for a repository that never held a hint, and one for each thousand hints otherwise.
- No read. A delete for each hint collected.
- A pass holds the hints it listed until it has judged them, at 40 bytes each, which is less than the mark's set of held versions it already holds.

Amendment 1 judged that listing too dear to pay each pass, against the request per version ADR-0090 removed. A listing request names a thousand keys, so it costs a thousandth of that, and it shrinks as the hints go. A key under `hints/identity/` not shaped exactly as a hint's is left alone. The pass reports the count (`RetentionReport.IdentityHintsCollected`) and logs it as event 2907.

**The tests.**
- `Retention.Tests/IdentityHintCollectionTests` has two:
  - The pass that sweeps the first two days' snapshots collects the churned file's first two hints, and a hint a millisecond older than the third day's for its file. It keeps the hint of the file left unchanged since the first day, the third day's, and one captured at the third snapshot's moment by a snapshot no survey lists. It lists the hints once and reads none.
  - A hint of no listed snapshot, captured after every listed one, survives a dry run and a pass beside a backup, and goes at the next applying pass. A hint whose key names a listed snapshot stays, though its time answers none. So do a key not shaped as a hint's, and a hint written the moment the pass reads the journal.
- `Retention.Tests/CollectionInterruptionTests` plants the two hints an older installation would have left for a file it changed between the third and fourth days' snapshots. Its measured pass collects the first, and after every cut the next pass leaves the store the uncut pass leaves.

Seven changes to the pass each failed a test:
- Listing the hints after the journal, judging them beside a backup, and ignoring whether a hint's snapshot is listed each failed the second.
- Ignoring the span failed the first. So did counting the pass's own swept snapshots as listed, counting a snapshot captured at the next hint's moment as answered, and not counting one captured at the hint's own.

**What remains.** Nothing of 06 §11: packs and per-file hints are both collected.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-10 | Accepted | The owner's choice of a pack per backup over per-file hints, and of reading old hints over migrating them; built with it: the pack and its codec (`Repository.Format/Manifests/SourceIdentityPack`), its key and type (`Repository.Packing/MetadataStoreKeys`, `Domain/ObjectType`), the writer (`Repository/ManifestBuilder`, `Repository/SnapshotPublication`) and the readers (`Repository/SourceIdentityPackIndex`, `Repository/SourceIdentityLookup`), measured by `Repository.Tests/UploadBudgetTests` |
| 2026-10 | Amended | The blob covers decision 5 left owed are paid by [ADR-0092](0092-a-backup-names-its-blobs-a-batch-at-a-time.md): a backup names its blobs a batch at a time, and NFR-PERF-008 is met in total |
| 2026-12 | Amendment 1 | A retention pass that deletes, beside no backup, collects each source-identity pack whose snapshot is gone and none of whose versions the mark holds, listing the packs before the journal; the service keeps one held version of each kept pack in its catalogue (schema 24), so a pack is read again only once that version goes; per-file hints stay uncollected (FR-GC-016) |
| 2026-12 | Amendment 2 | A retention pass that deletes, beside no backup, collects each per-file source-identity hint whose snapshot is gone and that no snapshot still listed is answered by, judged from its key alone and listed before the journal; nothing of 06 §11 is left uncollected (FR-GC-017) |
| 2026-12 | Related | [ADR-0247 Amendment 1](0247-a-sweep-deletes-eight-condemned-blobs-at-a-time.md#amendment-1-2026-12--a-pass-collects-eight-hints-packs-and-parts-at-a-time): the packs and per-file hints a pass collects are read and deleted eight at a time, judged as before. `Retention/IdentityPackCollector`, `Retention/IdentityHintCollector` |
