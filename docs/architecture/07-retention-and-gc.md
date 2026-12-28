# 07 — Retention and garbage collection

**Status:** draft · **Supersedes:** [original proposal](../review/2026-08-original-proposal.md) §11 · **Resolves:** [C4](../review/2026-08-architecture-review.md#c4--garbage-collection-can-delete-blobs-belonging-to-an-in-flight-snapshot), [C1](../review/2026-08-architecture-review.md#c1--immutable-manifests-embed-physical-locations-that-compaction-changes)

**Built:** The deletion-only collector (`FallbackPlan.Retention`), first built for staging archives and run for every set through its ship sink since no set stages ([ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)): the policy planner with stated reasons (§2), the replication gate (§2.1), the mark over the protected closure, the intent-covered sweep plan with its mandatory dry-run report, and the signed-tombstone → grace-by-publication → revalidate → delete cycle (§3, steps 1–5 and 10–13). Destination convergence (§3.0.1) is built for local-path destinations: fan-out and retention are one filtered convergence, so a destination under an override holds exactly its keep-set's closure. Peer replicas converge the same way on the hub's instruction, floor-bounded at the spoke's edge ([peer-protocol 06](../../specifications/peer-protocol/06-retention.md)). The staging trim (§2.1) is removed ([ADR-0233 Amendment 13](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed)): no set stages, and a converted set's archive is kept whole as its seed until it is retired. For direct-ship sets ([ADR-0046](../adr/0046-direct-to-destination-publication.md)) the retention traversal is proven through the ship sink — the report walks closures out of destination-held metadata — with convergence as the deleting half. Compaction (steps 6, 7 and 9) is built for format-3 repositories at local paths, as a keyless rewrite rather than the re-sealing the original design assumed (`Retention/CompactionPolicy`, `Repository/BlobCompactor`, `Repository/CompactionPublication`, `Repository/CompactionPass`, run as the third phase of `retention --apply`; [ADR-0067](../adr/0067-the-keyless-compactor.md)) — with the one ordering difference §3.3 records. It rewrites data blobs only, and a metadata blob waits for the collector ([ADR-0067](../adr/0067-the-keyless-compactor.md#amendment-2026-10-compaction-takes-data-blobs-only)). It leaves whole a blob whose relocation would not stand, where another writer's entries hold its live records under an id that sorts above the compacting writer's ([ADR-0017 Amendment 2](../adr/0017-index-entry-supersession.md#amendment-2-2026-10--the-compactor-declines-a-relocation-that-would-not-stand)); from format 4 none is left, because a pass publishes above every entry it relocates ([ADR-0096](../adr/0096-format-4-an-index-generation-per-delta.md)). No compaction pass publishes step 8's index checkpoint; a format-5 set's backup publishes one after it commits, carrying the deltas verbatim, and a reader loads them from it ([ADR-0097](../adr/0097-format-5-a-checkpoint-carries-its-deltas.md)). A format-2 set is refused by name, and a peer's replica is never compacted. Deletion receipts on the peer plane ([ADR-0063](../adr/0063-deletion-receipts.md)) are built: the destination signs and files, the commander verifies and files, and the `receipts` verb reads. A snapshot whose capture time does not fit its writer's publication order is flagged and kept by every selection (§2, [ADR-0078](../adr/0078-implausible-capture-times.md)). Deleted-file history is built (§2.3, [ADR-0094](../adr/0094-a-deleted-file-stays-restorable.md)): a declared `keep_deleted_days` keeps the snapshots either side of a lost path, read from the sealed trees, in every keep-set the hub computes. A person's deletion of named snapshots is built ([ADR-0080](../adr/0080-a-person-deletes-a-snapshot.md), §2.2): `delete_snapshots`, the CLI's `delete-snapshots` and the console's Delete…, with the request a tombstone every later plan reads and this machine letting go only once every declared destination has converged since it. A pass beside a live backup of its set collects no blob, a backup never builds on a tombstoned blob, and a snapshot whose delete was refused keeps the blobs it reaches (§3.4, [ADR-0009 Amendment 8](../adr/0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names)). Interruption is proven at every write the collector, a destination's convergence and a peer's retention instruction make, and after every step of a compaction (§3). A pass that deletes collects each placement hint part none of whose blobs is stored (§3.5, [ADR-0240 Amendment 2](../adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone)). A pass that deletes beside no backup collects each source-identity pack whose snapshot is gone and none of whose versions is held (§3.6, [ADR-0090 Amendment 1](../adr/0090-a-backups-hints-are-one-pack.md#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held)). It also collects each per-file identity hint whose snapshot is gone and that no snapshot still listed is answered by, judged from its key (§3.7, [ADR-0090 Amendment 2](../adr/0090-a-backups-hints-are-one-pack.md#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it)). Nothing collects the journal, and every pass reads all of it, eight records at a time (§3.8, [ADR-0241](../adr/0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md), [Q36](../open-questions.md#q36--what-lets-a-retired-journal-record-go)). Its survey of the snapshots, and of the requests to delete them, fetches eight objects at a time through the same window (§3.3, [ADR-0241 Amendment 1](../adr/0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md#amendment-1-2026-12--the-survey-fetches-eight-at-a-time-through-the-same-window)). Its mark fetches each folder's records before reading them, through the catalogue's locations (§3.3, [ADR-0253](../adr/0253-a-retention-mark-fetches-each-folders-records-before-reading-them.md)).

---

## 1. Retention selects; collection deletes

These are separate operations with separate authority, and keeping them separate is what makes the whole model safe.

**Retention** evaluates policy and marks which snapshots remain protected. It deletes nothing.

**Garbage collection** finds objects unreachable from any protected snapshot and — after safety checks and grace periods — removes them.

A snapshot a pass deletes, expired or requested, is forgotten by the set's catalogue in the same command, so the listing names only the snapshots the archive holds and no restore begins from one that went ([ADR-0080 Amendment 1](../adr/0080-a-person-deletes-a-snapshot.md#amendment-1-2026-12--a-snapshot-retention-deletes-is-forgotten-too)). One tombstoned and still in its grace is still there, and stays listed. A blob a pass deletes is marked deleted there too, so the catalogue no longer counts it among the blobs it locates anything in, which is what a sync asks a store beside a peer to hold ([ADR-0232 Amendment 1](../adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-1-2026-12--5-is-built-by-the-blobs-state)).

A retention policy change therefore has no immediate physical effect. It becomes visible as reclaimed space only after a subsequent collection, which is separately authorised, separately reported, and separately reversible during the grace window.

## 2. Retention policy

Policy is declared **per backup set**, with optional **per-destination
overrides** ([ADR-0034](../adr/0034-hub-and-spoke-destinations.md), FR-GC-010):
the set's policy is what its destinations follow unless a destination's entry
narrows or widens it — a small always-on disk keeping four monthly snapshots
while the offsite peer keeps twelve is a configuration, not a fork. The hub
computes every keep-set, because only the hub can read manifests; a destination
never decides what to keep, only what it refuses to drop (its floor, §5).

Composable rules, evaluated against snapshot capture times:

- keep every snapshot for 24 hours;
- keep hourly snapshots for 7 days;
- keep daily snapshots for 30 days;
- keep weekly snapshots for 12 months;
- keep monthly snapshots indefinitely;
- keep tagged snapshots indefinitely;
- keep deleted-file history for a separate, independently configured duration (§2.3);
- keep at least *N* snapshots regardless of age.

The last rule is a floor that the others cannot override. It exists so that a misconfigured schedule, a clock problem, or a long offline period cannot leave a backup set with nothing.

**A day, a week and a month are the Gregorian calendar's**, whatever calendar the host's locale defaults to (NFR-PORT-001). A daily rule's bucket is a UTC day, a weekly rule's an ISO 8601 week and a monthly rule's a Gregorian month, and the dry-run report names them `daily 2026-11-30`, `weekly 2026-W49` and `monthly 2026-11` in every locale. A bucket named in the locale's own calendar would group by that calendar: under the Umm al-Qura calendar a monthly rule would keep each lunar month's newest capture, and could let a calendar month's last one go. How far back a window reaches is the collector's clock less that many Gregorian days or months (NFR-TIME-001).

**The floor counts complete captures**, and every bucket rule keeps its newest complete capture alongside its representative when that representative is partial. Complete means `capture_status` 1 — not "not partial": the format also assigns 3 (aborted), this implementation never writes it but the codec admits it from any writer, and an unknown status fails closed for the same reason. A snapshot committed by a run that could not read everything it was asked for (manifest `capture_status` 2) is a real backup and is never deleted by these rules — but it cannot *stand in* for one. A floor filled by partial captures is the appearance of the guarantee rather than the guarantee, and the failure it produces is the worst one available: the set holds exactly *N* snapshots, every one of them with a hole, and the complete backups that would have covered those holes expired for being older. Both rules are strictly additive; a history containing no partial capture selects exactly as it did before they existed, and a history containing nothing else falls back to the plain newest-*N*, because there is nothing to reach for and refusing would strand the set.

**The rules read only capture times that can be relied on** ([ADR-0078](../adr/0078-implausible-capture-times.md), FR-GC-012). A capture time is a writer's clock's claim, and a clock can be wrong. The planner checks each claim against the writer's publication order, which no clock moves. A snapshot whose time is out of step with that order, by more than the configured skew margin, is flagged and kept. It is never expired on that time, it fills no floor place and it represents no bucket, because its time is exactly what cannot be relied on. Every destination's keep-set asks the same question with the same margin, so a capture a reset clock dated to 2001 is kept at the destinations too, not only at the hub. Like the partial rule, this only ever keeps more.

### 2.1 Retention must not outrun replication

Retention operates per-replica, and so does commit. Left uncoordinated, the two combine to erase history that no replica ever held.

Consider a set keeping hourly snapshots for 7 days locally, replicating to a peer that is offline for a fortnight. On day 8 local retention expires the day-1 snapshots. The peer returns on day 14 and receives whatever remains. Days 1–7 now exist nowhere and never will — and nothing reported a loss, because from each side's local view the configured policy was applied exactly as written ([PT-9](../review/2026-08-fix-pressure-test.md#pt-9--local-retention-can-silently-erase-history-a-destination-never-received)).

The rule is therefore: **retention shall not expire a snapshot that has not reached the destinations its own policy requires**, unless a configured bound on that deferral is exceeded — at which point the resulting history gap is raised as a warning requiring action, never applied silently.

While a destination is behind, the set's other destinations keep the history it lacks past their retention window ([ADR-0233 Amendment 18](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-18-2026-12--what-a-person-reads-names-no-staging-archive)); for a staging set, it was the staging archive that grew. Holding extra snapshots costs disk; expiring them costs history that cannot be recovered. The cheaper failure is the right default. The same gate, run to completion, is what once made staging *trimmable*: [ADR-0034 §6](../adr/0034-hub-and-spoke-destinations.md#6-the-costs-accepted)'s trim dropped historic data blobs every entitled destination verifiably held. [ADR-0233 Amendment 13](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed) removed it. No set stages now, and a converted set's archive is kept whole as the seed its catch-up reads until it is retired.

A **direct-ship set** has no staging copy and therefore nothing to trim: per-destination convergence is the deleting half, under exactly this section's gate — the deferral rule holds unchanged, and reclaiming any last copy still rests on proof of possession (FR-GC-009). A migrated set's leftover archive is retired whole, never trimmed ([ADR-0046](../adr/0046-direct-to-destination-publication.md), [ADR-0233 §2](../adr/0233-every-set-ships-straight-to-its-destinations.md#2-a-staging-set-is-converted-at-upgrade-and-its-staging-archive-drained-and-removed)).

### 2.2 A person's deletion

A person may delete named snapshots of a set, from this machine and from every copy ([ADR-0080](../adr/0080-a-person-deletes-a-snapshot.md), FR-GC-013). A deletion is not a retention rule, and the rules above do not hold it: it overrides the windows, the floor and the implausible-time flag. The one thing it may not do is leave the set nothing to restore from. A set that has a complete snapshot keeps one, and a set none of whose snapshots is complete keeps its last.

The request is a tombstone of the snapshot's manifest with reason *requested* ([specification 11 §3.3](../../specifications/repository-format/11-lifecycle-objects.md#33-a-persons-request)). It is not a decision one pass takes, because §3's revalidation would undo that on the next pass. Every survey reads it, verified against the reclaim public key the write credential carries, and every plan built from a survey expires the snapshot: the hub's, each destination's keep-set and the gate's.

§2.1's gate is turned around for it. Ordinary expiry waits until every destination **holds** a snapshot. A requested snapshot waits until every declared destination has **let it go**, which the sync ledger records as `converged_sequence`: where the last converge began. While a request stands, a destination with no rules converges too, under a keep-set of everything but what was requested, instead of receiving the whole copy. A destination with no ledger row has not converged, because a renamed destination starts a new row and a ledger that could not be read starts empty, while the copies keep what they were given. There is no deferral bound. Letting go early would leave a copy holding keys this machine no longer lists, and a converge never condemns such a key, because it may be the only copy left ([ADR-0034 §6](../adr/0034-hub-and-spoke-destinations.md#6-the-costs-accepted)).

The command carries it through where every copy can be reached. It writes the request and its audit record, converges every destination under the set's grant, and then runs two passes that carry out requests and nothing else. The second pass follows a pass-closing audit record, so the content only the deleted snapshots held goes in the same command. A copy that cannot be reached holds the deletion, the outcome and the listing name it, and asking again finishes it. The console, the CLI and the agent's own `delete-snapshots` verb each ask it ([ADR-0080 Amendment 2](../adr/0080-a-person-deletes-a-snapshot.md#amendment-2-2026-12--the-agent-deletes-named-snapshots)).

### 2.3 Deleted-file history

Deleted-file history is separately configured because it answers a different question. "How far back can I go?" is about snapshot age; "can I still get the file I deleted last spring?" is about how long tombstoned content survives, and users reason about the two independently.

It is built as `keep_deleted_days` on a set's policy and on a destination's override ([ADR-0094](../adr/0094-a-deleted-file-stays-restorable.md), FR-GC-014). The planner reads the snapshots the other rules read, newest first, and compares each with the one before it, from the archive's sealed trees rather than the catalogue. When the later of two lost a path the earlier holds — nothing there, or something of another kind — both are kept until the duration has run since the later one's capture. The earlier holds the last version of what went. The later dates the deletion, and is kept so that the date cannot move: were it let go, the earlier one's next neighbour would be later still, and the deletion would never age out. Like the partial and implausible rules, it only keeps more. Beside no rule that expires anything it adds nothing, and a person's deletion still wins. The rule keeps whole snapshots, never file versions on their own, because every restore starts from a snapshot.

A set whose sources delete files all the time keeps nearly every snapshot inside the duration under this rule, since every pair that lost a path is kept. A temporary or cache folder belongs in an exclude rule for that reason.

## 3. Garbage collection

Generation-based mark and sweep:

1. Establish a repository **generation cut-off**. Everything published after it is out of scope for this pass.
2. Enumerate all snapshots protected as of that generation.
3. Mark reachable metadata and data objects by walking snapshot → tree → file-version → segment object identifiers, resolving through the index.
4. **Add every blob covered by an unretired [write intent](04-concurrency-and-publication.md#4-write-intent) to the reachable set.**
5. Produce a deletion and compaction plan.
6. **Publish a write intent naming the replacement blobs this pass will create.**
7. Write those replacement blobs, and publish index entries mapping the moved object identifiers to their new locations as **supersessions** ([`02-repository-format.md` §7.2](02-repository-format.md#72-deltas-and-checkpoints-without-a-global-listing)). **No manifest is touched.**
8. Publish a new index checkpoint.
9. **Retire the write intent from step 6.**
10. Tombstone superseded blobs.
11. Wait out the configured grace period.
12. Revalidate: confirm no protected snapshot references tombstoned content, against a snapshot set read after the grace clock.
13. Delete eligible objects in bounded batches.

A **dry-run report is mandatory** before any destructive pass, and it states what would be deleted, what would be compacted, how much space would be reclaimed, and which snapshots were treated as protected.

Interruption at any step leaves every published snapshot recoverable. Steps 6–13 are individually resumable and idempotent; re-running a partially completed pass converges rather than compounding.

Both halves are tested by killing the pass, not by asking it to stop. A collection pass, a destination's convergence and a peer applying a retention instruction are each killed in front of every write they make, and a compaction after each of its steps, at the staging archive and through a direct-ship set's sink. At every cut, every snapshot still listed restores byte for byte, and the next pass finishes the work. The one way a resumed pass differs from an uncut one is a tombstone cleared a pass sooner, because a tombstone's tail is counted from its eligibility rather than from the delete ([specification 11 §3.2](../../specifications/repository-format/11-lifecycle-objects.md#32-what-a-collector-must-do-before-deleting)).

> **2026-12 ([ADR-0233](../adr/0233-every-set-ships-straight-to-its-destinations.md#building-it) step 7).** No set stages, so no cut is made at a staging archive any more: the retention suites ship straight, and pass through the set's store.

Step 13 is bounded in a second sense: **one object's refusal never stops the walk.** The sweep walks tombstones in key order, so a store that throws — a sharing violation on Windows, a permission changed under a running collector — must not be allowed to escape the loop, because doing so abandons every object sorting after it and discards the pass's counters and findings along with the frame. A refused delete leaves its tombstone standing, its grace clock running, and a named finding in the report; the next pass re-plans and tries again. For the same reason the counters count only what the store confirmed: a delete reporting nothing to delete, or refusing a precondition, has reclaimed no space, and a report that says otherwise is worse than no report.

A refused **snapshot** defers one thing more: the condemned blobs it reaches. The snapshot is still listed, so it must still restore, and a blob it needs going first would leave a listed snapshot that nothing can bring back. The sweep therefore tries every snapshot before any blob, walks the ones that stand, and keeps what they reach until they go; a walk that fails keeps every blob. Step 10 writes in the same order, snapshots first, so a pass cut between the two never leaves blobs a grace ahead of the snapshot that reaches them.

The tombstones are opened and judged eight at a time, each deleting the snapshot it names, and every one has answered before the first blob is judged ([ADR-0247 Amendment 2](../adr/0247-a-sweep-deletes-eight-condemned-blobs-at-a-time.md#amendment-2-2026-12--a-sweep-deletes-eight-condemned-snapshots-at-a-time)). The blobs are judged eight at a time, each probed through the set's store and then deleted, and what each finds is told in the order its tombstone was listed ([ADR-0247](../adr/0247-a-sweep-deletes-eight-condemned-blobs-at-a-time.md)). The standing snapshots are walked once, before any condemned blob that is still there goes.

### 3.0 The collector is a writer

Steps 6 and 9 exist because the collector creates blobs, and **any component that creates a blob publishes an intent first — with no exception for maintenance.**

Without them, a replacement blob is unreferenced between its creation and the publication of its index entries, which is precisely the window step 4 protects writers from. A second collector — permitted, since [`04-concurrency-and-publication.md` §8](04-concurrency-and-publication.md#8-concurrent-maintenance) requires no global exclusive lock — would not mark it and could delete it. The first collector then publishes index entries pointing into a deleted blob and tombstones the originals, destroying both copies of every record in the batch.

That is permanent loss of live data reachable from protected snapshots: the exact failure the write-intent mechanism was introduced to prevent, in the one code path that had not absorbed the lesson ([PT-3](../review/2026-08-fix-pressure-test.md#pt-3--compaction-output-blobs-are-unprotected-between-creation-and-index-publication)).

### 3.0.1 Where the collector runs under hub-and-spoke

Every step above executes **on the hub, where the keys and the writer role
live** ([ADR-0009 Amendment 4](../adr/0009-garbage-collection-safety.md#amendment-4-2026-08--where-the-collector-runs-under-hub-and-spoke)):
against a set's staging archive for unflagged sets, and for a direct-ship set
against the metadata store **through the ship sink** — the keep-set and its
closure walked out of destination-held metadata blobs, a traversal proven in
that shape ([ADR-0009 Amendment 6](../adr/0009-garbage-collection-safety.md#amendment-6-2026-08--marking-without-a-staging-archive),
[ADR-0046](../adr/0046-direct-to-destination-publication.md)).

> **2026-12 ([ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).** No set
> stages, so every set's collector runs against its metadata store through
> the ship sink: a retention pass always reads through it.
> `Retention/StagingMark` and `Retention/StagingSweep` keep the names they
> were given when only a staging archive was collected; they serve every
> set's retention.

> **2026-12 ([ADR-0232](../adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md), answering [Q31](../open-questions.md#q31--how-does-retention-walk-a-direct-ship-set-beside-a-peer)).** A direct-ship
> set that names a peer and no local path keeps its folder trees on the
> machine, since outside a run the sink reads neither the peer nor a store
> beside it. A pass reads each record where the catalogue says it is, through
> a view of the archive that finds a kept metadata blob, and lets an expired
> backup go here. A backup whose trees are at the peer alone stops the pass,
> and its report says why. A peer's keep-set reads by location too, so the
> peer lets go of the snapshots its policy drops; it keeps every blob it was
> sent until [Q32](../open-questions.md#q32--may-the-catalogue-vouch-for-a-blob-at-a-peer) is answered. The catalogue no longer counts a blob
> retention deleted among those it locates.
>
> **2026-12 ([ADR-0232 Amendment 6](../adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-6-2026-12--the-catalogue-vouches-for-a-blob-at-a-peer)).** Q32 is answered: the catalogue vouches
> for each blob it places something in, so the peer of such a set lets go of
> the data only an expired backup held. A blob the catalogue knows nothing of
> stays at the peer.

Destinations are never collected; they are **converged**: the hub computes
what a destination should hold — that destination's keep-set closure, under its
policy override if it has one — and executes the difference as plain store
operations against a local-path destination, or as deletion instructions to a
peer, who deletes exactly what it is told and nothing else, bounded below by
its own granted floor. A destination's local reachability is never an input,
because a replica's view is exactly the partial view this algorithm exists to
distrust. For a direct-ship set, convergence is also the only deletion there
is — §2.1's note. Compaction runs on the hub like everything else above, and the
question ADR-0009 Amendment 6 deferred is answered: a staging set compacts
its own archive and its output reaches destinations as ordinary replication
([ADR-0025 Amendment 1](../adr/0025-compaction-reseals-records.md#amendment-1-2026-08--compaction-runs-in-staging-and-propagates)),
while a **direct-ship** set reads its candidates back through the ship sink —
which outside a run resolves local paths only — and writes its replacement
blobs through the same sink. A peer is therefore never compacted, without a
guard written for the purpose: compacting one would mean pulling a whole blob
over a domestic uplink and pushing a new one back to reclaim space on someone
else's disk ([ADR-0067](../adr/0067-the-keyless-compactor.md)).

> **2026-12 ([ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).** No set
> stages, so no set compacts a staging archive. Every set compacts as a
> direct-ship set does, reading its candidates back through the ship sink
> and writing its replacements through it.

> **Built 2026-10 ([ADR-0171](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md)).**
> A destination may refuse a delete its convergence asks for: a store under a
> write-once or object-lock policy, or a credential without the right to
> delete. A delete the store refuses, or answers "not found" for an object
> the pass just listed, is counted and logged, and it does not fail the sync.
> The rest of that phase runs, and no deeper phase is dropped that pass,
> because what the refused object kept may reach anything beneath it and the
> convergence carries no keys to say what. So the replica restores every
> snapshot it lists, and the hub's notice names the destination, the set and
> the count until a pass refuses nothing. A store that is busy or unreachable
> has not answered, and that pass still fails.
>
> **Built 2026-10 ([ADR-0171 Amendment 1](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-1-2026-10--said-in-bytes)).**
> Both reclaim paths say how much space a refusal holds. The notice states
> the bytes the refused objects hold, and the staging sweep's report line
> counts what it deferred in objects and bytes.
>
> **Built 2026-12 ([ADR-0171 Amendment 5](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-5-2026-12--what-a-refusal-holds-back-beneath-it-is-sized)).**
> A pass that meets a refusal still drops nothing beneath it, but it now
> walks the phases it holds back and counts what it would have deleted
> there, sized by the destination's own listing. The notice states that
> figure beside the refused objects' own.
>
> **Built 2026-10 ([ADR-0171 Amendment 2](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-2-2026-10--a-delete-a-bucket-keeps-is-said)).**
> A bucket under object lock, or with versioning on, does not refuse a
> delete: it answers with a delete marker and keeps the bytes as an earlier
> version. The S3 provider reports what the marker hid, the convergence
> counts it as a delete that was retained and holds nothing back for it, and
> the hub's notice says how much the store kept until a pass's deletes keep
> none.
>
> **Held 2026-10 ([ADR-0171 Amendment 3](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-3-2026-10--the-sinks-delete-is-not-done-where-a-destination-refused-it)).**
> A direct-ship set's sweep deletes through the ship sink, at every local
> path it reaches and at the metadata store last. A destination that refuses
> fails that delete rather than letting it read as done, and what it refused
> stays listed, so the next pass condemns it again. Since
> [ADR-0171 Amendment 7](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-7-2026-12--a-sinks-delete-is-sent-to-every-destination-at-once)
> the sink asks every destination at once, and the metadata store only once
> each has answered.
>
> **Built 2026-10 ([ADR-0171 Amendment 4](../adr/0171-a-destination-that-refuses-a-delete-keeps-what-it-reaches-and-the-sync-goes-on.md#amendment-4-2026-10--a-delete-an-account-keeps-under-soft-delete-is-counted-and-noticed-nowhere)).**
> An Azure Blob account under soft delete, as a new one is by default,
> answers a delete and keeps the bytes until its retention period ends. The
> convergence counts that apart from what a store retains, sizes it from its
> own listing and logs it, and raises no notice, because the space comes back
> without anyone acting.

### 3.1 Step 4 is the one that matters

Step 4 is the [C4](../review/2026-08-architecture-review.md#c4--garbage-collection-can-delete-blobs-belonging-to-an-in-flight-snapshot) fix. Without it, a writer's blobs are durable but referenced by nothing during the window between upload and index publication — potentially hours on an initial backup — and a collector cannot distinguish them from garbage. The result is data loss inside a snapshot that the user is told completed successfully.

Intent coverage is a *durable, self-describing* statement of what is in flight. It is not a heartbeat, it does not expire because a laptop was closed, and it names the specific blobs it protects.

It names the blobs a writer **creates**. A backup also builds on blobs it reuses, and §3.4 is what protects those.

### 3.2 Step 7 is only possible because of C1

Compaction moves records between blobs, which changes their physical location. It is safe to do that without rewriting history *only* because manifests reference segments by object identifier and never by blob and offset ([`02-repository-format.md` §6.2](02-repository-format.md#62-manifests-hold-logical-facts-only)).

Had physical location stayed in the manifest as originally specified, step 7 would have required rewriting immutable objects — which is to say, it would not have been possible at all.

### 3.3 What the built pass does differently, and why

The thirteen steps above describe one pass that compacts in the middle of its
own deletion cycle. The built pass runs steps 6–9 **after** step 13, as a
phase of its own, and lets the *next* pass condemn what it drained
([ADR-0067](../adr/0067-the-keyless-compactor.md)). Nothing in the safety
argument moves: the intent of step 6 is still published before a replacement
blob exists and retired last, so §3.0's window stays closed; and step 10's
tombstone is still the collector's, reached by steps 3 and 5 on the following
pass because every record the drained blob holds now resolves elsewhere.

The cost is one pass of latency — the space comes back two passes after the
rewrite rather than one. What it buys is that step 12 never revalidates
against a world the same pass has just written into, and that step 11's grace
clock is not recomputed past the compaction's own journal records. On a
maintenance operation that runs on a schedule, a day is worth less than
either.

Step 2's survey lists `snapshots/` and a person's requests under
`tombstones/` (§2.2), and fetches up to eight objects at a time. It decodes
and verifies each in the order the store listed it, as the journal read does
(§3.8), so a slow store costs a pass a round trip for every eight snapshots
rather than for each one ([ADR-0241 Amendment 1](../adr/0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md#amendment-1-2026-12--the-survey-fetches-eight-at-a-time-through-the-same-window)).

Step 3's mark walks each snapshot's tree a page at a time. Where its reader
is given the catalogue's locations, as the service's pass and a whole-copy
peer's keep-set are, it fetches the records a page names that the walk has
not reached, and the page after it, in a few coalesced reads before it reads
the first ([ADR-0253](../adr/0253-a-retention-mark-fetches-each-folders-records-before-reading-them.md)).
It had read each file's manifest, one round trip apiece, before asking for
the next.

Step 7's rewrite reads each candidate's live records in runs: a live record
is read with the live records named after it in the same blob, within 8 MiB
and across gaps of no more than a mebibyte, and each is checked as one read
alone ([ADR-0256](../adr/0256-a-compaction-reads-each-candidates-live-records-in-runs.md)).
It had read each live record alone, a round trip apiece.
It opens up to eight candidates at once, while it carries the first of them,
and carries each in the order named
([ADR-0242 Amendment 9](../adr/0242-a-full-load-opens-eight-blobs-at-a-time.md#amendment-9-2026-12--a-compaction-opens-eight-candidates-at-a-time)).
It had opened each candidate in its turn.

### 3.4 Beside a backup of the same set

A pass and a backup of one set can run at once: the writer lane is a pool, and a pass queues under an identity of its own. Step 4 keeps the backup's new blobs from the pass. It does not cover what the backup reuses. Deduplication builds on segments and manifests the archive already stores, the backup's snapshot is in no set step 12 can read until it is published, and the backup's own intent advances step 11's clock. A blob the pass condemned from the snapshots published so far could therefore be deleted under a snapshot about to reference it ([ADR-0009 Amendment 8](../adr/0009-garbage-collection-safety.md#amendment-8-2026-10--a-backup-builds-on-more-than-its-intent-names)).

Three rules close it, one on each side and one in the order of reads:

- **The backup never builds on a condemned blob.** The reuse gate refuses a blob that carries a tombstone, as it refuses one that is absent, and the bytes are stored again. It costs one metadata call per distinct reused blob, memoized.
- **The pass reads the journal first.** Step 11's clock and step 4's intents are read before the snapshot set step 12 revalidates against.
- **The pass collects no blob beside a backup in flight.** It writes no blob tombstone, and the sweep deletes no blob; snapshots still expire, and the report says what waited and why. In flight means a live intent of any purpose but compaction, inside its declared duration and the skew margin. It also means the service's word that the set's backup is queued, running or parked. The intent's bound keeps a dead backup from holding collection for good. The service's word has no bound, because a backup parked across a shut window can outlive one.

The cost is a pass's worth of latency on blob space, and on a dead backup the declared hour plus the margin. A set has one writer, so the wait is for the set's own backup and no one else's.

> **2026-10 ([ADR-0172 Amendment 3](../adr/0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-3-2026-10--a-retention-pass-holds-its-blobs-beside-a-restore-of-the-set)).** The third rule holds beside a restore of the set too. A restore reads the blobs of the snapshot it restores as it goes, which no survey shows, so a pass collects no blob while the service has one under way, and says so on a line of its own. A sync's convergence at the destinations is not yet held for one.

> **2026-10 ([ADR-0172 Amendment 4](../adr/0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-4-2026-10--a-sync-keeps-a-destinations-blobs-beside-a-restore-of-the-set)).** It is now: a sync drops no blob at a destination while the service has a restore of the set under way, and the hold moves the keep fingerprint, so the first sync after it converges.

> **2026-10 ([ADR-0172 Amendment 5](../adr/0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-5-2026-10--a-granted-run-instructs-no-peer-beside-a-restore-of-the-set)).** A granted run instructs no peer while one is either, and says so; the next granted run converges it.

> **2026-10 ([ADR-0172 Amendment 6](../adr/0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-6-2026-10--a-restore-in-direct-mode-says-it-is-under-way-where-the-service-looks)).** A restore in direct mode is held for too. The command line holds a marker of the repository it restores in its state directory while it runs, and in the installation's where it named none. The service holds on a marker of the set's repository in its own state directory as on a run of its own. A marker no process holds says nothing.

> **2026-11 ([ADR-0172 Amendment 7](../adr/0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-7-2026-11--a-service-on-a-state-directory-of-its-own-looks-in-the-installations-too)).** A service on a state directory of its own looks in the installation's too, where a restore that named none holds its marker. Looking makes nothing, and one it may not read is passed over.

### 3.5 Placement hints

A placement hint part ([specification 06 §10](../../specifications/repository-format/06-manifests.md#10-placement-hint)) names where a publication put each data object it made. Nothing reaches one, so the steps above never mark, tombstone or sweep it. It is worth keeping while a blob it names is stored, and worth nothing once none is: a rebuild passes over a blob that is gone.

A pass that deletes collects each part none of whose blobs is stored:

1. Before it lists the blobs it plans from, it lists `hints/placement/`. A publication writes its part after the blobs it names are durable, and a store-to-store copy carries blobs before hints. So every blob a listed part names is in the blob listing unless something deleted it in between. A part written after the blob listing is not among those listed, and waits for the next pass.
2. After the sweep (step 13), a blob is stored if the listing held it and the sweep did not delete it. A blob the listing could not open counts by its store key.
3. Each listed part that names no stored blob is deleted straight away, with no tombstone and no grace. A rebuild that listed it finds it absent and passes over it. A part that will not read as itself is left alone.

The part's own date is not the test. Later backups reuse what an earlier one made without placing it again, so the oldest part may be the only placement of objects every snapshot holds. A pass with a catalogue keeps what each part names, so a part is read from the store once ([ADR-0240 Amendment 2](../adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone), FR-GC-015).

### 3.6 Source-identity packs

A source-identity pack ([specification 06 §11.5](../../specifications/repository-format/06-manifests.md#115-the-pack)) names, for each version a publication created, the file it was captured from. A file left unchanged keeps that version in every later snapshot, and no later pack names it again. So a pack is worth keeping while any version it names is held, whatever became of the snapshot that wrote it.

A pass that deletes, and is beside no backup, collects each pack whose snapshot is gone and none of whose versions is held:

1. Before it reads the journal (§3.4), it lists `hints/identity-pack/`. A pack is written before its snapshot, under an intent retired after it. So a listed pack's snapshot is in the survey, unless its intent was live, which holds the pass, or its publication died.
2. After the sweep, a pack whose key names a snapshot still listed, and not swept by this pass, is kept unread.
3. Any other pack is read. If a version it names is in the mark over the protected snapshots, it is kept. Otherwise it is deleted straight away, with no tombstone and no grace.

A reader asks for the version a listed snapshot held, which is held, so no pack it needs is one this deletes. A pass with a catalogue keeps one held version of each kept pack as its witness, and reads the pack again only once the witness goes ([ADR-0090 Amendment 1](../adr/0090-a-backups-hints-are-one-pack.md#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held), FR-GC-016).

### 3.7 Per-file source-identity hints

An installation from before the packs published a per-file hint ([specification 06 §11.4](../../specifications/repository-format/06-manifests.md#114-what-it-costs)) for each version it created, and no publication writes one now. A reader asks the hints under a file's source key for the newest one at or before the capture time of the snapshot its rebuild opened from. So a hint captured at *t* is the answer for a snapshot captured from *t* up to, and not including, the next later hint for the same file.

A pass that deletes, and is beside no backup, lists `hints/identity/` before it reads the journal, as it lists the packs (§3.6). After the sweep it deletes each hint whose snapshot is gone and whose span holds no snapshot still listed. All of that is in the key, so no hint is read ([ADR-0090 Amendment 2](../adr/0090-a-backups-hints-are-one-pack.md#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it), FR-GC-017).

The three collectors of §3.5 to §3.7 read eight parts or packs at a time, then delete eight of what they judged at a time, the catalogue asked and told as each answer is taken in the order listed ([ADR-0247 Amendment 1](../adr/0247-a-sweep-deletes-eight-condemned-blobs-at-a-time.md#amendment-1-2026-12--a-pass-collects-eight-hints-packs-and-parts-at-a-time)).

### 3.8 The journal

Nothing collects the journal. Every intent, extension, retirement and audit record a writer publishes stays, and a pass reads all of them before it plans (§3.4). It lists `journal/` and fetches eight records at a time, then opens and verifies each in the order the store listed it, so what it learns is what a read one at a time would learn ([ADR-0241](../adr/0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md)). Each record's signature is tried first at the generation its framing was sealed at, so a read after a key rotation costs what one before it does ([ADR-0246](../adr/0246-a-journal-read-verifies-each-record-at-the-generation-it-was-sealed-at-first.md)). A backup adds two, an intent and its retirement, and one more for each further 64 blobs it names.

None can simply go. A retired record still accounts for its own number and for the blob numbers it named ([specification 08 §2](../../specifications/repository-format/08-journal.md#2-record-framing)), so the index loader would report a gap where it was. Each writer's newest journal key is also a witness of how far that writer had got. What could take that on instead is [Q36](../open-questions.md#q36--what-lets-a-retired-journal-record-go).

## 4. Why leases are not load-bearing

Leases exist. They are advisory, and their only job is stopping two collectors from doing the same work at the same time. Losing one costs efficiency and nothing else.

Correctness rests on four things, none of which is a clock or a heartbeat:

| Mechanism | Protects against |
|-----------|------------------|
| Generation cut-off | Racing with concurrent publication |
| Unretired write intents | Sweeping in-flight work |
| Tombstone grace period | Acting on a stale or incomplete view |
| Pre-delete revalidation | Anything the first three missed |

The reasoning for demoting leases — clock skew, eventual consistency, suspension, and the absence of any binding between a lease and the blobs it supposedly protects — is in [`04-concurrency-and-publication.md` §4.3](04-concurrency-and-publication.md#43-why-leases-are-not-enough).

## 5. Destructive-change safeguards

Ransomware and accidental mass deletion look identical to a backup system: a large number of files change or disappear at once. The safeguards are therefore about **not propagating** that quickly, rather than about detecting malice.

- **Flag** unusual deletion or rewrite rates and surface them as a warning requiring action.
- **Never** expire previous snapshots on the basis of source change volume alone. High churn is a reason to keep more history, not less.
- **Destination-side retention floors** that a source device cannot reduce. A compromised source cannot instruct a destination to drop history below its floor.
- **Repository-server policy locks** where a server mediates access.
- **Provider object lock** in a later phase, for destinations that support WORM retention.
- **Stronger authorisation** for retention reduction and bulk snapshot deletion than for ordinary backup — built as the **reclaim key** ([ADR-0055](../adr/0055-reclaim-authority.md)): a derivation domain of its own, withheld from a write-only service's write credential, granted to a collection run and zeroed with it, and carried to a peer as a signature its keyless destination can check — over the session it is sent in, and required by any destination holding the repository's reclaim public key rather than by a feature the sender may decline to offer ([ADR-0059](../adr/0059-session-bound-deletion-authority.md)).
- **Signed audit records** for every destructive action — the tombstone is one, and since ADR-0055 it is signed by an authority narrower than the publisher's, so a deletion is attributable to whoever held the reclaim key rather than to anyone who could write. **And on the peer plane** since [ADR-0063](../adr/0063-deletion-receipts.md): a destination that deletes on a retention instruction answers with a **deletion receipt** signed under its own device key — the session, the commander, each page as accepted, the keys removed and the count never held — which the commander verifies against what it sent and both parties file under their state directories; `receipts` reads them back without the service, every fact from the signed bytes. The record is kept under a stated rule rather than for ever (NFR-OPS-008): the newest few survive whatever their age, so the bound never empties the trail, and a deletion receipt is kept longer than a replication one because it attests a distinct irreversible act.

The retention floor is the most valuable of these, and ADR-0055 does not displace it. The reclaim split defends every repository now that format 1 is withdrawn ([ADR-0014 Amendment 1](../adr/0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)): every service holds a write credential and no reclaim key. What the split does not defend against is a compromised *grant* — a collection run's authority is still a run's — and there the floor is still the only measure that holds, which is the case that matters. Under hub-planned retention it is enforced at the destination's own edge: a deletion instruction that would take a peer below its granted floor is refused with a stated reason, and the hub records the refusal rather than retrying it (FR-GC-010). The floor is expressed in generations and the policy in wall-clock rules; where they disagree, the destination keeps the union — everything its floor requires *and* everything the policy selects.

None of this substitutes for endpoint security ([`00-overview.md` §4.3](00-overview.md#43-explicit-non-goals-for-the-first-release)), and historical snapshots may contain the malware itself. Restore defaults to a quarantine path for exactly that reason ([`08-restore-and-recovery.md` §3](08-restore-and-recovery.md#3-restore-verification)).

## 6. Healing from replicas

When verification finds a damaged or missing object and another replica holds a good copy, healing fetches it and republishes locally.

Healing is:

- **explicitly invoked** — never a silent side effect of a read or a verification pass;

  > **As built (2026-10).** Replica repair runs inside the deep sweep, a verification pass, rather than on a separate invocation ([ADR-0035 Amendment 1](../adr/0035-destination-fitness.md#amendment-1-2026-09--a-circuit-is-carried-to-its-end-and-damage-is-repaired), FR-VER-007). It is not silent: a notice that stands until a person acknowledges it says what was found, what was repaired and where the copy came from. It reaches a destination this side can write, a local path or an object store, and the staging archive itself, whose own sweep repairs it from the set's destinations ([ADR-0095](../adr/0095-the-staging-archive-heals.md), FR-VER-009). A peer's is held against the pair until its owner removes it ([ADR-0035 Amendment 2](../adr/0035-destination-fitness.md#amendment-2-2026-09--a-peer-is-swept-on-a-stated-cadence-and-what-is-found-there-is-held), FR-VER-008).

  > **Withdrawn 2026-12 ([ADR-0233 Amendment 14](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed)).** No set stages, so no staging archive is swept or repaired. The one an older build left is read as a seed until it is retired.
- **verified** — the fetched object is authenticated and its content identifier confirmed before it is trusted;
- **reported** — what was healed, from where, and what remains damaged;
- **bounded** — damage that cannot be healed from any replica is reported with the affected snapshots and file versions named, rather than retried indefinitely.

Rebuild never repairs ([`02-repository-format.md` §8.3](02-repository-format.md#83-rebuild-never-repairs)). Diagnosis and repair stay separate so that a damage report is always a statement about the repository as it is, not as some automatic process has already altered it.

The rollback heal of [ADR-0062](../adr/0062-the-destination-is-the-rollback-witness.md) is a different thing and is not an exception to the rule above. It repairs no damage: when a destination turns out to be *ahead* of a state directory restored from an older copy, the fan-out pass makes its own source of truth current again from that destination — a direct-ship set's metadata, a staging set's metadata and the content its missing snapshots need — invoked by the detection, reported by a notice that is never withdrawn, bounded by the closure of the history restored (never what staging retirement shed), and with every copied blob's footer and every manifest's signature authenticated by the rebuild that follows. What it copies is what this machine published; what it finds damaged, it reports.

> **2026-12 ([ADR-0233 Amendment 17](../adr/0233-every-set-ships-straight-to-its-destinations.md#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).** No set stages, so every set is healed as a direct-ship set is: the destination's metadata into the set's metadata store, and the catalogue rebuilt from the destination. The staging heal, which copied content bounded by the closure of the history restored, is gone.

## 7. Storage-class awareness

Retention and collection consult the store's capability record ([`05-storage-providers.md` §3](05-storage-providers.md#3-capabilities)):

- **`MinimumStorageDuration`** — deleting an object before its minimum duration incurs an early-deletion charge. The plan reports the cost rather than silently paying it.
- **`ArchivalTiers`** — objects in an archival tier need rehydration before they can be read, which affects both verification scheduling and restore time estimates.
- **`ObjectLock`** — a locked object cannot be deleted until its retention expires. The plan reports these as deferred rather than failing.

None of this changes what is *correct* to delete. It changes what is *advisable*, and when — and the user sees the difference in the dry-run report.

---

**Previous:** [06 — Filesystem capture](06-filesystem-capture.md) · **Next:** [08 — Restore and recovery](08-restore-and-recovery.md)
