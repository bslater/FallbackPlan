# ADR-0240 — A backup publishes where it put what it made, and a targeted rebuild reads there first

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** NFR-PERF-015 (amended: the footer scanning is prioritised by the target); FR-MAN-010 (a targeted rebuild, unchanged in what it locates); keeps NFR-PERF-005 (a hint's bytes follow what a backup created) and NFR-PERF-008 (one request more a backup, within the budget)
**Related:** [specification 06 §10](../../specifications/repository-format/06-manifests.md#10-placement-hint) (the hint, sketched and now written), [ADR-0007](0007-logical-object-identifiers-in-manifests.md) (why a manifest names no location, and why a stale hint is expected), [ADR-0090](0090-a-backups-hints-are-one-pack.md) (the identity pack, whose shape this follows), [ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md) §Decision 7 (why a hint takes the intent's sequence), [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) (a footer strikes only its own records), [ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md) (the scan's stages, and resuming one), [PT-10](../review/2026-08-fix-pressure-test.md#pt-10--emergency-single-file-restore-regressed-from-one-fetch-to-a-full-scan)

**Built:**
- The hint: `Repository.Format/Manifests/PlacementHint` — the body and its codec, object type `0x0B` as `Domain/ObjectType` already assigned it, its key in `Repository.Packing/MetadataStoreKeys`.
- The writer: `Repository/PlacementHintWriter` cuts a publication's placements into parts and puts them. `Repository/ManifestBuilder` seals a backup's, which `Repository/SnapshotPublication` and `Repository/PublicationOrchestrator` write after the index deltas and before the identity pack and the snapshot record. `Repository/CompactionPass` seals and writes a pass's after its supersessions and before its intent is retired (Amendment 1).
- The reader: `Repository.Catalogue/Forensic/ForensicRebuilder` reads the parts and then the footers they name, as two stages of `Repository.Catalogue/Forensic/ForensicScan`, whose layout is 7.
- The tests:
  - `Repository.Tests/PlacementHintCodecTests` — the body pinned to a vector built by hand from the text; canonical whatever order its placements arrive in; one placement an object and one length a blob; refused when empty, too full, out of order, repeated, naming no blob or a blob no placement names, of an unknown schema or followed by trailing bytes; a full part of the worst shape fits a standalone object
  - `Repository.Tests/PlacementHintTests` — a backup places every data object it created in the blob that holds it, before its snapshot record; an incremental places only what it created; a backup that creates none writes none; a single-file backup writes one; more placements than a part holds become numbered parts; a store that refuses the put costs the backup nothing
  - `Repository.Tests/ForensicPlacementTests` — with the index gone, a file target reads the footers of the blobs that hold it and no other, and an object in the last blob listed costs one footer where the listing cost every one; a hint naming the wrong blob, a blob that is gone, a part that will not read and a part filed under another snapshot's key are each passed over and are no finding, and no footer is read twice; a whole rebuild reads no hint; a cut in either stage resumes and rebuilds what one never cut short does
  - `Repository.Tests/ForensicScanWaitTests`, `Repository.Tests/ForensicRebuildCostTests`, `InterruptionTests/StoreFaultTests`, `Repository.Tests/BackedUpProgressTests` — with the hint, the scan reads the hint's part once and opens the one footer that holds its target; without it, the listing's reads and width are as they were; a targeted rebuild lists the hints in place of the data blobs; a torn blob is a finding of the rebuild that reads it
  - `Retention.Tests/CompactionCollectionTests` — a compaction pass places each record it moved in the blob it moved it to, under an identifier no snapshot has and its own intent's sequence; once the drained blob is swept, a rebuild with no index targeted at what moved opens that one footer without listing the data blobs (Amendment 1)

---

## Context

[NFR-PERF-015](../requirements/non-functional.md) asks for the first restored file within ten minutes at scale **M** once every index object is lost, "with prioritised footer scanning". A targeted forensic rebuild reads every metadata footer, walks what its target names, and then opens data footers in the order the store lists them until the target's content is located. The store lists them by key, and a blob's key is a keyed rendering of its identifier ([01 §2](../../specifications/repository-format/01-object-layout.md#2-namespace)), so the order says nothing of what a blob holds. A file's last segment turns up after about half the data footers on average, and after all of them at worst.

Read eight at a time, that met the target through a 60 ms round trip, and just: 9.2 minutes at worst when scaled to scale M ([phase-0 §7](../phase-0-benchmarks.md#7-time-to-the-first-restored-file-nfr-perf-015)). The scaling left out a footer's bytes, which are larger at scale M than in the benchmark, and a round trip past 60 ms or a store that throttles eight requests at once misses it. The row said so: the target is met, and the scan is still not prioritised.

[Specification 06 §10](../../specifications/repository-format/06-manifests.md#10-placement-hint) had a design for the ordering since phase 0: a **placement hint**, advisory, naming the blob each object a snapshot created went into. No writer wrote one, and the sketch would not have served as written:

- **One object per snapshot is unbounded.** A first backup at scale M creates about three million data objects. At 48 bytes a placement that is 144 MB, and a standalone metadata object is at most 16 MiB.
- **A blob identifier alone is a request short.** A reader reads a footer from the end of its blob, so it needs the blob's length, which it would otherwise ask the store for, blob by blob.
- **A snapshot's own hint does not name what it holds.** A placement names only what its publication created. An incremental creates what changed, and the rest of what it holds was created by the backups before it.

## Decision

1. **A publication's placements, in parts.** A publication writes, for each data object it created, the blob it first put it in, as a standalone metadata record of type `0x0B` at `hints/placement/<snapshot>/<part>` (06 §10). The body names the snapshot and the part, then the blobs, each once with its length, ascending by blob identifier, then pairs of an object identifier and its blob's position, ascending by object identifier, each object once. A part holds at most 131 072 placements, and a publication that created more writes further parts, numbered from 0. A part of the worst shape, each placement in a blob of its own, is under 9 MB.

2. **No capture time in the key.** [01 §2.1](../../specifications/repository-format/01-object-layout.md#21-what-keys-must-not-reveal) forbids a timestamp in a store key, and a reader reads every part, so it needs no order to read them in. The body repeats the snapshot and the part, and a reader passes over a part whose body disagrees with its key. The key is not covered by the AEAD.

3. **Data objects only.** Every targeted scan reads every metadata footer before it walks, so there is nothing to order among them.

4. **Written where the identity pack is, and advisory.** After the index deltas and before the identity pack and the snapshot record, under the intent's sequence number (ADR-0022 §Decision 7), in both the tree and the single-file publication. A store that refuses or faults the put costs a later targeted rebuild its order, never the publication. Compaction moves records and writes no hint, as 06 §10.1 expected.

   > **Amended (2026-12, [Amendment 1](#amendment-1-2026-12--a-compaction-pass-places-what-it-moved)).** A compaction pass now writes a part of its own for the records it moves. The key's first segment and the body's key 2 name the publication, a backup's snapshot or an identifier the pass draws.

5. **Read first by a targeted rebuild.** A rebuild with a snapshot, path or object target that still needs data objects once it has walked lists `hints/placement/`, reads every part, at most `FootersInFlight` of them at once, and notes each blob a placement names for an object it still needs. It then opens those blobs' footers in store-key order. Each is applied as the listing would apply it, and strikes from what is needed only what its own authenticated record table holds ([ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md)). The scan stops when nothing is needed. What is still needed is the listing's to find, and the listing skips every footer the hints led to. A rebuild of everything reads every footer, and reads no hint.

6. **Never evidence.** A part larger than a standalone object may be, of another type, that fails to authenticate or parse, or that disagrees with its key is passed over, and so is a blob a part names that is gone or will not read. None is a damage finding. The listing meets that blob again, if it is there, and reports it as it always did.

7. **Two stages of the scan, each resumable.** Reading the parts is a stage of the scan's own, done again whole if it is cut short. Opening the footers they named is another, which resumes after the last footer it applied ([ADR-0209](0209-a-forensic-rebuild-cut-short-resumes-from-its-last-checkpoint.md)). A scan file laid out by an earlier build has neither stage, so its layout is 7 and such a file starts over.

## Consequences

- **The first file no longer waits on the listing.** A target in the last blob listed costs the footer that holds it, where it cost every data footer. `PerformanceTests/ForensicFirstFileBenchmark` times it with the hint and then without, eight footers at a time ([phase-0 §7](../phase-0-benchmarks.md#7-time-to-the-first-restored-file-nfr-perf-015)):

  | Round trip | Target | Hinted | Listed |
  |---|---|---:|---:|
  | 30 ms | middle of 1 600 data blobs | 0.32 s | 9.92 s |
  | 30 ms | last | 0.32 s | 19.46 s |
  | 60 ms | middle | 0.59 s | 18.80 s |
  | 60 ms | last | 0.58 s | 36.85 s |

  Scaled to scale M, the listed worst case is 9.2 minutes. The hinted scan's time does not grow with the data blobs. Its terms at scale M, the metadata footers, the hint's parts and the target's footers, come to well under a minute, estimated and not measured there.
- **One request more a backup, and about 38 bytes a data object created.** A second part costs a second request past 131 072 data objects. At scale M's three million data objects that is about 115 MB over the life of a 3 TB repository. `Repository.Tests/UploadBudgetTests` counts the hint among a backup's puts. At the object-store blob profile a first backup is 16 and 17 requests per GiB, and an incremental 19 and 20, where they were 15 and 16, and 18 and 19. **An incremental of 16 KiB files is at NFR-PERF-008's budget itself**, and the suite still holds it there.
- **A targeted rebuild reads every part.** That is one read a publication, against three a footer. A repository of a thousand daily incrementals holds about a thousand small parts and a few large ones.
- **Memory stays bounded.** At most `FootersInFlight` parts are held at once, a full one about 5 MB read and about 10 MB decoded at scale M's shape. What the parts lead to is noted in the scan's file, one row a blob, not held.
- **No format version.** The object type was assigned in 02 §3.1 at phase 0, the prefix is new, and the hint is advisory. A reader from before this record never lists `hints/placement/`, and a repository written before it has no hints and is scanned in listing order as before.
- **Carried like any hint.** The parts live under `hints/`, so the replicator and the copy-back carry them without a change.
- **A store learns nothing new.** A part is sealed like any standalone record, and its key names a snapshot and a number. Its length tells roughly how many data objects a backup created, which the blobs it put and their records' cleartext headers already tell ([T-11](../threat-model.md#t-11-metadata-side-channels)).

## Alternatives considered

- **The sketch as written.** One object per snapshot, a blob identifier in each placement. Unbounded at scale M, a request short of each footer, and about 51 bytes a placement where this costs about 38.
- **Read only the target snapshot's hint.** An incremental's hint names what it created, which is what changed, and the rest of what it holds is named by the hints of the backups before it. A rebuild with no index cannot tell which, so it reads them all.
- **A hint naming everything a snapshot holds.** It would answer a target from one object, and cost every backup the whole repository's placements whether or not anything changed: the shape [Q21](../open-questions.md#closed) rejected for the identity hints.
- **A capture time in the key, to read the newest first.** 01 §2.1 forbids it, and nothing is gained: every part is read whatever its order.
- **Hint the metadata blobs too.** Every targeted scan reads all of their footers before it walks.

## What remains

- **Nothing collects a hint**, of either kind. 06 §11.4 says a collector treats a hint as collectable once the snapshot that wrote it is gone, and no collector does. A pruned snapshot's parts stay, and name blobs retention may have deleted, which a reader passes over.

  > **Placement parts done (2026-12, [Amendment 2](#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone)).** A pass that deletes collects a part once no blob it names is stored, and not when its snapshot goes. Identity hints are still not collected.

  > **Identity hints done (2026-12, [ADR-0090 Amendment 1](0090-a-backups-hints-are-one-pack.md#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held) and [Amendment 2](0090-a-backups-hints-are-one-pack.md#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it)).** A pack goes once its snapshot is gone and no version it names is held, and a per-file hint once its snapshot is gone and no snapshot still listed is answered by it.
- **Compaction writes no hint** for the records it moves, so after it a hint names blobs that are gone, and the listing finds what they held.

  > **Done (2026-12, [Amendment 1](#amendment-1-2026-12--a-compaction-pass-places-what-it-moved)).** A pass places what it moved.
- **A target that needs no data object**, such as a folder's listing, gains nothing: it is satisfied by the walk.
- **No headroom in the request budget.** An incremental of small files is at 20 requests per GiB. The next request a backup adds must take one away, and the identity pack and the placement hint are the two a backup could share.

## Amendment 1 (2026-12) — a compaction pass places what it moved

A compaction pass moves a part-dead blob's live records into a new one, and a sweep later takes the drained blob. The part the backup wrote still names the drained blob. After the sweep it names a blob no store holds, and a rebuild targeted at a record that moved passed it over and listed the data blobs until it met the record. On a repository that compacts, that put the oldest content, which is the content most likely to have moved, back on the listing's slow path.

**The decision.** A compaction pass is a publication for this purpose, and writes a part like a backup's.
- It names each record the pass moved, in the produced blob that holds it and that blob's length. Every blob a pass produces is a data blob, since the compactor refuses a metadata source.
- A pass writes no snapshot, so it draws a 16-byte identifier for itself, and its parts are filed under that. The key's first segment and the body's key 2 therefore name the **publication**: a backup's snapshot identifier, or a pass's own. `Repository.Format/Manifests/PlacementHint` calls the field `PublicationId`. The bytes on the wire are unchanged.
- It is sealed as the pass's index deltas are, under the pass's credential, and carries its write intent's sequence number.
- It is written after the supersessions are published and before the intent is retired, since it carries the intent's sequence. It is as advisory as a backup's part: a store that refuses it costs a later rebuild a listing, never the pass.

The backup's part is not touched. A reader that meets both before the sweep opens both footers, which hold the same record in two places, as the listing did before. After the sweep, the backup's part names a blob that is gone and is passed over, which decision 6 already allowed.

**What it costs.** One put a pass, and one more for each 131 072 records past the first. Beside its blobs, a pass already makes at least four: its intent, the extension naming its blobs, its delta and its retirement. A backup's requests, which `Repository.Tests/UploadBudgetTests` holds to NFR-PERF-008, are unchanged. A store learns that a pass ran, which the produced blob and the deltas beside it already tell it.

**A pass cut short.** A pass cut before its part is written leaves the records where the backup's part says they are. The drained blob is not condemned until the pass's supersessions are published, so up to that point the backup's part is still right. A pass cut after its supersessions and before its part loses only the order: once the drained blob is swept, the listing finds the moved records.

**The tests.** `Retention.Tests/CompactionCollectionTests` gains two.
- A pass writes one part naming every record it moved, and nothing else, in the one blob it produced, at that blob's stored length. The part is filed under an identifier no snapshot has and is sealed under the pass's intent's sequence.
- After the pass, retention's tombstone and sweep take the drained blob, and the index is deleted. A rebuild targeted at the moved records is satisfied with no finding, opens one data footer, and never lists `blobs/data/`.

Before the pass wrote its part, the first test found no part. The second found the records only by listing the data blobs.

**What remains.** Collection, as before: the parts a pass writes are not collected either, and one more accrues for each pass.

> **Done (2026-12, [Amendment 2](#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone)).** A pass's part goes as a backup's does, once every blob it names is gone.

## Amendment 2 (2026-12) — a part goes once every blob it names is gone

Nothing deleted a part, so one accrued for each backup that created a data object and for each compaction pass, and a targeted rebuild read every one of them. A part whose blobs are all gone leads a rebuild nowhere: it passes over each blob the part names. Such a part costs a rebuild a read, and leads it nowhere.

**Not when its snapshot goes.** 06 §11.4 had a hint collectable once the snapshot that wrote it is gone. For a placement part that is the wrong test.
- Later backups reuse what an earlier one created and place none of it again, so the first backup's part is the only one naming most of a repository. Pruning that snapshot would take the only placement of objects every later snapshot holds.
- A compaction pass writes no snapshot.

A part is worth keeping while any blob it names is stored, and worth nothing once none is.

**The decision.** A retention pass that deletes collects each part none of whose blobs is stored.
- **The order of listings.** It lists `hints/placement/` before it lists the blobs.
  - A publication writes its part after the blobs it names are durable: a backup after its index deltas, a pass after its supersessions.
  - A store-to-store copy carries `blobs/` before `hints/` (`Replication/StoreToStoreCopier`).
  - So every blob a listed part names is in the later blob listing, unless something deleted it in between. A part a backup in flight writes after the blob listing is not among the parts the pass listed, and is not judged.
- **What counts as stored.** A blob is stored if it is in the blob listing and the pass's own sweep did not delete it. A blob the listing could not open, such as one held only in an archival tier, counts by the store key the blob would be stored under.
- **Which passes.** Only a pass that applies, carries out more than a person's deletion requests, and has a plan that may delete. That last condition already requires a store whose listing is strongly consistent, because every condemnation rests on absence ([ADR-0012](0012-storage-provider-contract.md)). A listing that missed a stored blob would collect a part that still leads somewhere.
- **No tombstone, no grace, no reclaim grant.** FR-GC-006's cycle protects what something may still reach, and nothing reaches a part. A rebuild that listed a part just deleted finds it absent and passes over it, as 06 §10.1 already requires of a reader. Losing a part costs a later rebuild some footer reads and never a backup.
- **A part left alone.** A part that will not read, authenticate or parse, is not of type `0x0B`, is larger than a standalone object may be, or disagrees with its key is left where it is: what it names is not known. A delete the store refuses leaves the part for the next pass.
- **Kept whole.** A part naming one stored blob and many gone ones is kept as it is. A part is never rewritten.

**Read once.** A part is never rewritten, so what it names is read from the store once. The service's pass keeps the blobs each part names in its catalogue, in a table `placement_parts` (catalogue schema 23), and forgets a part once it collects it. A rebuild of the catalogue does not restore the table, so after one each part is read once more. A pass with no catalogue reads every part it judges.

**What it costs.** One listing of `hints/placement/` a deleting pass, one read for each part the catalogue has not yet seen, and one delete for each part collected. A dry run makes none of them, and its report says nothing of parts: FR-GC-005 states what a pass would take from what a backup holds, and a part holds nothing a backup needs. The pass reports the count (`RetentionReport.PlacementPartsCollected`) and logs it as event 2905.

**The tests.**
- `Retention.Tests/PlacementHintCollectionTests` has three:
  - After the pass whose sweep takes the second day's one data blob, a part is present exactly when a blob it names is stored. The second day's part is collected and the others are kept.
  - A part naming only a blob no store holds survives a dry run and is collected by the next applying pass. A part written at the moment the pass lists the blobs names a blob in no listing either, and is kept.
  - With a catalogue, the first pass reads every part and the second reads none.
- `Repository.Tests/PlacementPartCacheTests` holds the catalogue's side: a part kept is read back across a reopen, the first answer for a key stands, and a part forgotten is unknown.
- `Retention.Tests/CollectionInterruptionTests` counts a part's delete among the writes a pass is cut in front of. Its measured pass collects the third day's part, and the next pass after any cut leaves the store an uncut pass leaves.

The tests failed against three changes to the pass: listing the parts after the blobs failed the second, ignoring the catalogue failed the third, and keeping every part that names a blob failed the first two.

**What remains.** Identity hints and packs (06 §11) are still not collected.

> **Packs done (2026-12, [ADR-0090 Amendment 1](0090-a-backups-hints-are-one-pack.md#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held)).** A pack goes once its snapshot is gone and no version it names is held. Per-file identity hints remain.

> **Per-file hints done (2026-12, [ADR-0090 Amendment 2](0090-a-backups-hints-are-one-pack.md#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it)).** Nothing of 06 §11 is left uncollected.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A publication writes, for each data object it created, the blob it put it in and that blob's length, as parts of at most 131 072 under `hints/placement/`, before its snapshot record; a targeted forensic rebuild reads every part once it has walked and opens the footers they name for its target before listing any other, checking each as any footer is checked and passing over a part or blob it cannot believe; NFR-PERF-015's scanning is prioritised |
| 2026-12 | Amendment 1 | A compaction pass writes a part for the records it moved, in the blob it moved each to, under an identifier of its own and its intent's sequence, after its supersessions and before its intent is retired; the key and the body name the publication, and a rebuild after the drained blob is swept still finds what moved without the listing |
| 2026-12 | Amendment 2 | A retention pass that deletes collects each placement hint part none of whose blobs is stored, judged against a blob listing taken after the part listing and less what its own sweep took, with no tombstone or grace; the service keeps what each part names in its catalogue (schema 23), so a part is read once; identity hints stay uncollected (FR-GC-015) |
| 2026-12 | Related | [ADR-0247 Amendment 1](0247-a-sweep-deletes-eight-condemned-blobs-at-a-time.md#amendment-1-2026-12--a-pass-collects-eight-hints-packs-and-parts-at-a-time): the parts a pass collects are read and deleted eight at a time, judged as before. `Retention/PlacementHintCollector` |
