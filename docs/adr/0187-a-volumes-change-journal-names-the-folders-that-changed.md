# ADR-0187 — A volume's change journal names the folders that changed

**Status:** Accepted
**Date:** 2026-11
**Requirements:** FR-SNP-011 (new: on Windows, the folders of a set that changed on an NTFS volume since a place in its change journal are named from the journal, every name of a changed file counted, and a place the journal cannot answer for certain is no answer); FR-SNP-011 (amended by [Amendment 1](#amendment-1-2026-11--only-a-file-in-the-sets-folders-is-opened): only a file changed in the set's folders is opened to find its other names); FR-SNP-011 (amended by [Amendment 2](#amendment-2-2026-11--a-folder-gone-as-it-is-followed-is-read-again): a folder gone as the records are followed is read again rather than doubted); FR-SNP-011 (amended by [Amendment 3](#amendment-3-2026-12--a-refs-volumes-journal-is-read): version 3 records are read with their 128-bit identities, and every journal test holds on a ReFS volume); FR-SNP-011 (amended by [Amendment 4](#amendment-4-2026-12--a-later-reading-only-says-which-folders-were-deleted): an answer is its first reading's, and a later reading only says which of the folders it could not find were deleted); FR-SNP-011 (amended by [Amendment 5](#amendment-5-2026-12--a-folder-refused-as-it-is-found-is-waited-for): a folder refused as it is found is waited for as one going); FR-SNP-011 (amended by [Amendment 6](#amendment-6-2026-12--nine-readings-under-two-seconds): nine readings, under two seconds)
**Related:** [architecture 06 §4](../architecture/06-filesystem-capture.md#4-change-detection) (journals are hints only, and a full walk follows any break in one), [ADR-0186](0186-a-run-reuses-a-folder-it-was-told-did-not-change.md) (a run told which folders changed walks only those)

**Built:**
- The answer: `Filesystem/ChangeJournal` says what a place in a journal is and what a journal answers, or that it cannot.
- The records: `Filesystem.Local/UsnRecords` takes apart a read of the journal and says which folders and files its records name.
- The journal: `Filesystem.Local/WindowsChangeJournal` reads an NTFS volume's journal and finds each folder named, and since Amendment 3 a ReFS volume's.
- The answer: since Amendment 4, `Filesystem.Local/JournalAnswer` decides from the readings and from what each identity opened to, apart from the platform; the journal reads and opens for it.
- The tests:
  - `Filesystem.Tests/UsnRecordsTests` — on every platform: a read's next number and records are taken apart; a record of another version, one running past the buffer, or a name running past its record makes the read unreadable; a file's record names its folder and the file, a folder's names itself and its folder, and an entry deleted is known gone; the layout `OpenFileById` reads is the native one. Since Amendment 3: a version 3 record is read with both its 128-bit identities, a file's names are listed by full identity, and an identity is opened by 64 bits where it fits and by 128 where it does not.
  - `Filesystem.Tests/WindowsChangeJournalTests` — on Windows, against the volume's own journal: nothing done names nothing; a file written names its folder and no other; a folder made, moved or deleted names the folders around it; a folder's permissions changed names it; a file changed through one name names every folder holding one; a folder outside the roots is never named; a root spelled in another case is still the root; a place in another journal cannot be answered, and neither can a path that is no folder. On every platform: a place the journal no longer holds, has not reached, or is another journal's is not answered.
  - `Filesystem.Tests/ReFSChangeJournalTests` — since Amendment 3, every one of those asked again of a ReFS volume's journal, which CI builds from a virtual disk, and the folder checked to be on ReFS.
  - `Filesystem.Tests/JournalAnswerTests` — since Amendment 4, on every platform with the volume scripted: how an answer is made from its readings.

---

## Context

A run told which folders changed walks only those (ADR-0186). Nothing could tell it yet.

Windows keeps a change journal on each NTFS volume. It records every change to every entry, with the entry's identity and its folder's, whether or not anything is listening. So it holds what changed while the service was not running, across restarts. It is still a hint (architecture 06 §4). It can be deleted and made anew, and its oldest records are let go of as it grows. A place in it that the journal no longer holds tells nothing.

## Decision

### 1. A place in a journal

A place is the volume, by its volume name, which stays the same whatever drive letter the volume has. It also holds the journal's identity, which is new whenever the journal is made anew, and the number of the next record it will write. A folder that is not there, or a volume whose journal cannot be read, has no place.

### 2. What the journal answers

Asked what changed since a place, under a set's roots on that volume, the journal names each folder in which anything changed:

- the folder holding each entry made, removed, renamed or changed, on both sides of a move;
- a folder whose own metadata changed, its permissions among them, and a folder made or moved there; and
- every folder holding a name of a changed file, since a file with several names changes every folder that holds one.

Each folder is named by the root it is under and its path below it, spelled as the volume holds it. A root spelled in another case, or by its short name, is still the root. A folder outside every root is never named.

### 3. What it cannot answer is no answer

The journal answers nothing where:

- it is another journal than the place's;
- it no longer holds every record since the place, or has not come that far;
- a record is of a version this reader does not read, as ReFS's identities are;

  > **Amended 2026-12 ([Amendment 3](#amendment-3-2026-12--a-refs-volumes-journal-is-read)).** ReFS's version 3 records are read now. A version other than 2 or 3 is still no answer.

- a root is on another volume;
- a folder its records name cannot be found and was not deleted; or
- it names more than 200,000 entries, past which a walk is the cheaper way to find them.

A place older than what the journal holds is not moved up to what it holds, because the records in between are gone. An entry deleted is known gone, so not finding it is no doubt.

### 4. Only an account that may read the volume

Reading a journal takes a handle to the volume, which the system account and an administrator may open. For anyone else there is no journal, and the caller walks in full.

## Consequences

- **A run can learn what changed without walking,** in what the journal says rather than what a walk finds. Nothing asks it yet: the service's use of it, with a full walk on a schedule, is the next record.
- **Every doubt costs a full walk, never a missed change.** A journal made anew, records let go of, a volume of another kind, or a folder that cannot be found each fall back to the walk a run makes today.
- **A changed file's every name is counted,** at the cost of finding each changed file's names.

## What this does not do

- **Tell a run what changed.** The service's use of the journal is the next record. It keeps a place before each walk and walks in full on a schedule, daily by default.

  > **2026-11: done ([ADR-0188](0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md)).** A backup keeps the journal's places before it walks, and the next asks from there; a set is walked in full at least once a day.
- **Read ReFS's journal,** whose records carry longer identities. A set there walks in full.

  > **2026-12 ([Amendment 3](#amendment-3-2026-12--a-refs-volumes-journal-is-read)).** Too broad as written: a ReFS journal that supports version 2 was read already, as a ReFS volume on CI showed. Version 3 records are read now too, and their folders opened and their files' names listed by 128-bit identity.
- **Name changes on macOS or Linux.** The owner has asked for them once Windows works, each from its own platform's source.

  > **2026-11: done ([ADR-0190](0190-on-linux-the-service-watches-a-sets-folders-itself.md), [ADR-0191](0191-on-macos-the-service-asks-the-volumes-event-history.md)).** Linux names them from the service's own watch of a set's folders, and macOS from the volume's event history. Each answers as this journal does, and walks in full where it cannot.

## Alternatives considered

- **Watch for changes while the service runs.** A watcher misses everything while the service is not running, and overflows under load. The journal is the volume's own, and keeps what a watcher would miss.
- **Move a place up to the oldest record the journal holds.** The records between are gone, so what changed then is unknown. A full walk is the only honest answer.
- **Name only the folder a record names.** A file changed through one of its names would keep its old version under the others, until a full walk.

## Amendment 1 (2026-11) — only a file in the set's folders is opened

### Context

Once the service asked the journal on Windows (ADR-0188), backups in the suites failed with "access to the path is denied" while other backups on the same volume asked it too. Each answer opened every file the journal named anywhere on the volume, to count its names. A program replacing or deleting a file while another holds it open is refused, so the answer for one set could fail another program's write.

### Decision

The folders the records name are found first. Only a file changed through a name in one of the set's folders is opened to find its other names. A file elsewhere on the volume is never opened.

### Consequences

- **A backup's answer opens only the set's own files**, which the backup reads anyway, and folders, briefly, to find where they are.
- **A file with one name inside the set and another outside it, changed through the outside one, is not named.** The next full walk, at least daily, finds it.

  > **2026-12 ([ADR-0189 Amendment 5](0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly)).** At least weekly where the set names no full walk of its own.
- **A folder elsewhere is still opened for a moment** to find its path. A program deleting that folder at that moment sees it gone once the handle closes.

  > **2026-11 ([Amendment 2](#amendment-2-2026-11--a-folder-gone-as-it-is-followed-is-read-again)).** The other way about, a folder deleted after its records are read and before it is opened, is read again rather than doubted.

## Amendment 2 (2026-11) — a folder gone as it is followed is read again

### Context

A Windows job failed with the journal unable to answer, in a test that had passed before. The suites run their classes at once, so other tests make and delete folders on the same volume while one reads the journal. An answer reads a batch of records and then opens each folder they name by its id. A folder deleted between the two cannot be opened, and its deletion is not in the batch. The answer was doubt. On a real machine that is a full walk whenever any program deletes a folder anywhere on the volume at that moment.

### Decision

Some failures to open a folder mean it is gone or going:

- it is not found;
- there is no such path;
- the volume no longer holds the id; or
- a delete is pending.

Where a folder fails that way, the journal is read again from the same place. It is read at most four times, with a short pause between. By then its deletion is among the records, so the folder is passed over as any deleted folder is, and the record of its deletion names the folder that held it. Any other failure is doubt at once, as before. A folder still gone after the fourth reading is doubt.

> **Amended 2026-12 ([Amendment 4](#amendment-4-2026-12--a-later-reading-only-says-which-folders-were-deleted)).** Read again from the same place, each reading named folders the one before had not, and every folder was found again; on a busy volume four readings need not settle. The journal is now read on from where the last reading ended, and a later reading only says which of the first reading's folders were deleted. It names no folder, so the record of a deletion names the folder that held it to the next backup rather than to this answer.

### Consequences

- **A folder deleted as a backup asks costs a few readings, not a full walk.**
- **A folder deleted inside the set as the journal is read is named by the folder that held it.** The backup does not keep it as the last backup held it.

  > **2026-12 ([Amendment 4](#amendment-4-2026-12--a-later-reading-only-says-which-folders-were-deleted)).** Only where the first reading named the folder that held it, or the deletion was among its records. Otherwise this backup may keep the folder as the last backup held it, and the next backup, which reads the deletion, names the folder that held it.

**Built:** `Filesystem.Local/WindowsChangeJournal`; `Filesystem.Tests/WindowsChangeJournalTests` — a folder elsewhere deleted after the records are read and before they are followed is no doubt, the root that changed named still.

## Amendment 3 (2026-12) — a ReFS volume's journal is read

### Context

"What this does not do" said a set on ReFS walks in full, because ReFS's records carry longer identities. ReFS writes them as version 3, `USN_RECORD_V3`. That is version 2 with each of the two identities widened from 64 bits to 128 and everything after them moved on by sixteen bytes. The reader asked for no version, and took any record but version 2 for a read it could not vouch for (§3). No test had read a ReFS journal. The journal tests read the volume the temporary folder is on, and the Windows runners' disks are NTFS.

A ReFS volume built on the Windows runner showed the claim was too broad. Its journal supports record versions 2 to 3. Asked for no version, it gave version 2, and the reader passed every journal test against it. What the reader could not do was read version 3. A journal that gives version 3 got no answer, and nor did any record whose identity is wider than 64 bits, since version 2 cannot carry one.

### Decision

- **The journal is asked for records of version 2 to 3.** NTFS gives version 2, and a ReFS journal gives version 3 where asked. Each is read; any other version is still no answer.
- **Every identity is held at 128 bits.** An NTFS identity is a 64-bit one widened, and a ReFS one is all 128.
- **An identity is opened by 64 bits where it fits and by 128 where it does not.** The first is how every NTFS identity was opened before; the second is `ExtendedFileIdType`.
- **A file whose identity is wider than 64 bits has its names listed by full identity,** `FileHardLinkFullIdInformation`, so the folders holding them are found by their own 128-bit identities. A file with a 64-bit identity is listed as before.

### Consequences

- **A journal that gives version 3 is read, not doubted,** with each entry's full identity, so a set on such a volume walks only the folders that changed between its full walks, as one on NTFS does.
- **CI builds a ReFS volume.** A Windows step makes one from an expandable 4 GiB virtual disk with diskpart, keeps a journal on it, and names a folder there for the tests. Every journal test asked of NTFS is asked of it, and one test checks the folder is on ReFS. A runner that cannot make one fails that step by name. The reader before this amendment passed them all there, so on CI they guard ReFS rather than show the change.
- **NTFS is read as it was.** Its records, its opens and its names are the same calls as before.

### What this does not do

- **Read a journal at version 4.** Version 4 records the ranges of a file that changed, which a run does not use, and the reader does not ask for it.

### Built

`Filesystem.Local/UsnRecords` (version 3 records, identities at 128 bits, full-identity link lists) and `Filesystem.Local/WindowsChangeJournal` (the versions asked for, the open by either width, the names by full identity).

The tests:

- `Filesystem.Tests/UsnRecordsTests` — a version 3 record read with its identities beside a version 2 one, full-identity link entries read and an entry cut short refused, and the descriptor choosing its width.
- `Filesystem.Tests/ReFSChangeJournalTests` — every Windows journal test again on a ReFS volume.

The version 3 record test was red first on every platform, Windows CI among them. The ReFS class was not: it passed on the reader before this amendment as on this one, because the runner's ReFS journal answered a request naming no version with version 2. Seven mutants of the layouts and the descriptor were killed locally:

1. Version 3 not read.
2. Its fields shifted by eight, not sixteen.
3. The folder's identity read from the file's.
4. A full-identity entry read eight bytes in.
5. Every identity opened by 64 bits.
6. The high half dropped.
7. A full-identity entry's length not checked.

Which versions are asked for, and which list a file's names come from, are held by no test: a journal on CI's ReFS volume answers a request for version 2 as well as one for 2 to 3, and whether it hands this reader 128-bit identities is not observed.

## Amendment 4 (2026-12) — a later reading only says which folders were deleted

### Context

The Windows job of PR #577 failed once in `ChangedSince_AFolderElsewhereDeletedAsTheJournalIsRead_IsNoDoubt`, the test Amendment 2 added: "the journal could not say: finding folder 273000000003BDF: error 87". The same commit passed on its other run, as had the commits before it. The identity is 64 bits wide, so this was the NTFS volume the runner's temporary folder is on.

Amendment 2 read the journal again, whole, from the place asked, wherever a folder was gone as it was found, and then found every folder the new reading named, all over again. Each reading takes in every record to the journal's end as it is read. On CI the test assemblies run at the same time, all writing under the one temporary folder, and they make and delete folders throughout. So each reading named folders the reading before had not, and every folder named since the place was found again. Any one of them deleted between the moment its reading ended and the moment it was found made another reading, and four readings, each racing the whole volume, need not settle. The doubt named only the last folder that could not be found.

Error 87 is what an identity gives once the volume no longer holds it: that folder's deletion was complete, and its record written, by the time it could not be found. A folder kept from deletion by a handle another program holds, the other explanation, is not gone from the volume in that way until the handle closes. So, as far as the code and the error show, the answer ended on a folder deleted after the fourth reading ended, which the traffic elsewhere on the volume explains and a held folder does not. The doubt now says which folders each reading left unfound, so a failure says which it was.

The first runs of this amendment's answer met a second case, on the ReFS volume only: a folder the first reading named, gone as it was found (error 87), whose deletion no reading held. It came once in four runs while the churn test asked ten times, and in both runs once it asked forty. When an answer doubts, the test now lists every record naming each folder left unfound since the place, waits ten seconds more for a record of its deletion, and opens it again. Both runs said the same of a folder called `inner`: its making; its file made, written and deleted; and last a record of the folder itself with the reasons `CLOSE` and `HARD_LINK_CHANGE` (`0x80010000`), naming the folder that held it and its own name. No deletion of it was recorded in the ten seconds after, and it still would not open. A folder has only the one name, so a change to its links is that name's removal. ReFS records a folder deleted while another handle holds it open as the removal of its name, and the deletion that follows when the handle closes is never recorded. The answer's own handle, opening a folder by its identity just as another program deletes it, is one such handle. Every answer after, from the same place, met that folder again, which is why the later asks failed once one had.

The run after that fix met a third case, on NTFS: at the thirteenth ask, "finding folder C0000000003BF7: error 5", doubt at once. Error 5 is access denied, and the answer took it at its word, as a folder it may not open. But opening an entry whose deletion is pending is refused with the same error, and the churn deletes hundreds of folders in forty asks. Each spends a moment marked for deletion before its last handle closes, and an answer opening one in that moment is refused. Only the status beneath the error, `STATUS_DELETE_PENDING` rather than `STATUS_ACCESS_DENIED`, tells the two apart. `WindowsChangeJournalTests` now holds a folder of its own marked for deletion and asks what opening it gives; pushed alone, it failed with 5 on both volumes in both Windows runs.

The same runs met a fourth case, on ReFS: "finding folder 84B0000000000000000: error 0", doubt at once. Error 0 is a folder that opened by its identity but whose path could not be read, and the reader threw away why. An answer opens a folder and then reads its path. A folder whose name is removed between the two stays open by the answer's handle and has no path. A test now opens a folder as the answer does, deletes it, and reads its path as the answer does; against the reader that answered 0 it failed, and the handle said why: "no path (error 3, status C000003A); names 0, deletion pending True".

### Decision

- **The answer is the first reading's.** The folders it names are found once each, by identity, and named under the roots they are in; a file changed in one of the set's folders names every folder holding one of its names, as before.
- **A folder gone or going as it is found is set aside,** for the four failures Amendment 2 names. Any other failure is still doubt at once.
- **A later reading reads on from where the last ended, and takes in only the entries deleted.** A folder set aside whose deletion it holds is passed over, as any deleted folder is. It names no folder: one made, changed or deleted that only a later reading holds is not looked for, and nor is the folder that held one deleted.
- **A deletion pending is told apart from a refusal.** Where opening an identity is refused as access denied, the status beneath is read, and a pending deletion is taken as one: going, set aside as Amendment 2's four failures are. A refusal is still doubt at once.
- **A folder that opens and has no path says why.** Where its path cannot be read, the error reading it is the answer's, and a folder whose deletion is pending or that has no names left is going, set aside as the rest are.
- **A folder whose name the records say was removed is deleted, where it will not open.** A folder's record carrying the link-change reason, in the first reading or a later one, counts as that folder's deletion for a folder set aside. A folder it names that still opens is found as any other. A file whose links change may keep another name, so a file's record says nothing of the kind.
- **The bound is Amendment 2's:** four readings in all, with pauses of 50, 100 and 150 milliseconds between them, a third of a second at most. A folder still set aside after the fourth reading is doubt, which names the folders each reading left unfound.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--nine-readings-under-two-seconds)).** Nine readings, the pauses growing by 50 milliseconds to 400, 1.8 seconds at most. A deletion held pending past a third of a second met the old bound on CI.
- **The answer is decided apart from the platform.** `Filesystem.Local/JournalAnswer` takes the readings and what each identity opened to, and decides; `Filesystem.Local/WindowsChangeJournal` only reads the journal and opens identities for it.

### Why the next backup hears what this answer leaves

A backup takes the journal's place for each of its set's folders before it asks what changed since its set's last backup (`ChangeHints.Plan`, [ADR-0188](0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md)), and keeps those places for the next backup. The first reading starts at the last backup's place and reads to the journal's end as it is read, which is at or past the place this backup keeps. Every record a later reading holds comes after the first reading's end, and so after the place the next backup asks from, and that backup reads it: a folder made or changed then, and the deletion of a folder this answer passed over, which names the folder that held it. Nothing is lost. What changed after the first reading is heard one backup later, as what changes while a backup walks always is.

### Consequences

- **An answer settles however busy the volume is elsewhere.** What it waits for is fixed by its first reading, and each later reading can only shrink it.
- **A later reading costs only the records written since the last,** not every record since the place, and no folder is found twice. The worst case, a folder whose deletion never comes, still costs three readings and a third of a second, then a full walk.
- **A folder deleted on ReFS while a handle holds it is passed over** by the removal of its name, which ReFS records as the deletion happens, so the answer need not wait for a deletion it never records.
- **A folder whose deletion is pending is waited for, not doubted at once.** Where its deletion is recorded within the readings, it is passed over. Where another program holds it from deletion past the fourth reading, it is doubt, which names it.
- **A folder in the set deleted after the first reading may be kept one backup longer,** as the last backup held it, where the first reading did not name the folder that held it. The next backup names that folder. This narrows Amendment 2's second consequence.

### Built

`Filesystem.Local/JournalAnswer` (the answer from its readings, and which failures to find a folder mean it is gone or going), `Filesystem.Local/UsnRecords` (a folder's record of a link change taken for the removal of its name) and `Filesystem.Local/WindowsChangeJournal` (each reading from where the last ended, the volume the answer asks, a pending deletion told apart from a refusal, and a folder left without a path taken for going).

The tests:

- `Filesystem.Tests/JournalAnswerTests` — on every platform, with the volume scripted: the first reading's folders named under their roots, in any case, and none outside or merely beginning like a root; a folder gone as it is found passed over once a later reading holds its deletion, that reading taken from where the first ended, or once the first reading or a later one says its name was removed, and one whose name was removed that still opens found as any other; a later reading naming nothing, its folders never looked for; a folder still unfound after the fourth reading doubt, naming what each reading left, after pauses of 50, 100 and 150 milliseconds; any other failure doubt at once; which failures mean gone or going; an entry the first reading deleted never looked for; a file changed in the set naming every folder holding one of its names, one elsewhere never opened, and a folder holding another name waited for as any other; a reading that cannot be read, or names more entries than a walk would cost, doubt.
- `Filesystem.Tests/UsnRecordsTests` — a folder's record of a link change says its name was removed, and a file's does not.
- `Filesystem.Tests/WindowsChangeJournalTests` — on Windows, a folder and one inside it made and deleted elsewhere on the volume, again and again, throughout forty answers, each of which names the root alone; on ReFS too, through `Filesystem.Tests/ReFSChangeJournalTests`. Where one doubts, the failure lists the records naming each folder left unfound and says whether its deletion was recorded in the ten seconds after. A folder marked for deletion and still held is going (303), not refused, and gone once it is deleted. A folder deleted elsewhere while another program holds it throughout the answer is no doubt. A folder opened as an answer opens it and then deleted is found elsewhere or going, never doubt for want of a path.
- `Hosts.Tests/ChangeJournalRunTests` — a backup takes the place it keeps before it asks the journal what changed, and the next backup asks from that place.

`JournalAnswerTests` was red first, as a compile error against the answer not yet written. The Windows test cannot run off Windows; it asks only what the reader before this amendment answered, so it was pushed alone first and CI ran it against that reader: red on both volumes, NTFS at the second of its ten asks ("finding folder 334000000003BB5: error 87") and ReFS at the seventh, the failure the pull request before met by chance. The order the place-taking test pins held already. The folder whose name was removed was red as a compile error in `UsnRecordsTests`, then, with the records read and the answer not yet using them, in the two `JournalAnswerTests` that pass it over. Twenty-five mutants were killed locally, sixteen of the answer and one of the plan first, then eight of the removal of a name:

1. A later reading read from the place asked, not where the last ended.
2. A later reading's folders found and named.
3. A later reading's deletions not taken in.
4. Five readings, not four.
5. A pause that does not grow.
6. A folder refused for want of access waited for as one gone.
7. An identity the volume no longer holds not taken for gone.
8. A delete pending not taken for going.
9. A folder the first reading deleted looked for.
10. A file the first reading deleted opened.
11. A file changed elsewhere opened.
12. A reading naming exactly the bound refused.
13. A folder whose name only begins like a root's named.
14. A root spelled in another case not taken for the root.
15. A folder holding a file's other name not named.
16. The doubt not naming what each reading left unfound.
17. The journal asked what changed before the place a backup keeps is taken.
18. The first reading's removed names not taken in.
19. A later reading's removed names not taken in.
20. A later reading's deletions not taken in, with removed names still taken in.
21. A file's link change taken for the removal of its name.
22. Another reason taken for a link change.
23. A removed name never kept.
24. A folder whose name was removed not looked for.
25. Passing a folder over doing nothing.

Where a reading on Windows ends, and so where the next starts, is exercised only by the Windows tests, as is which status beneath access denied is a pending deletion; the pending-deletion test was pushed alone first and failed with 5 on both volumes, in both runs, against the reader that took the error at its word. The test that deletes a folder elsewhere while another program holds it throughout the answer passed against that reader too, on both volumes: a folder held from before its deletion, then opened by the answer, is no doubt. The test that deletes a folder once it is opened and reads its path was pushed before its fix and failed on ReFS with 0, the held handle reporting error 3, no names and its deletion pending; it passed on NTFS.

## Amendment 5 (2026-12) — a folder refused as it is found is waited for

### Context

The Windows job of PR #580, which does not touch the journal, failed in the churn test Amendment 4 added: "asked 1 time(s), the journal could not say: finding folder 5000000003C21: error 5", doubt at once on NTFS. Amendment 4 took access denied for a pending deletion only where the status beneath it was `STATUS_DELETE_PENDING`. Here it was not, and the folder was one the churn had made and was deleting, which the test's own account may open.

Access denied stands for more than a refusal. A folder whose deletion is pending gives it, as Amendment 4 found, and so, on the same mapping of statuses to errors, does a folder already deleted that another handle still holds, `STATUS_FILE_DELETED`. The status is read from the thread after the call returns, and is the last one any call on that thread set. Telling every such case apart by its status leans on a value the answer does not control.

### Decision

- **A folder refused as it is found is set aside, as one gone or going is.** The readings after read on for its deletion as for theirs, and pass it over once one holds it. Where none to the fourth does, it is doubt, naming the refusal, as before, three readings and a third of a second later.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--nine-readings-under-two-seconds)).** To the ninth, and 1.8 seconds later.
- **The status still tells a pending deletion apart where it can,** so such a folder is set aside as going, not refused. That changes nothing in the answer now, which sets both aside, but it is what the doubt names.
- **Any other failure to find a folder is still doubt at once.**

### Consequences

- **An answer that meets a folder being deleted settles whatever the status beneath its refusal says.**
- **A folder the service truly may not open costs a third of a second more** before its doubt, and the walk that follows, than it did. A service that opens identities with no access asked for is rarely refused one, so that is rare.

### Built

`Filesystem.Local/JournalAnswer` sets a refused folder aside.

- `Filesystem.Tests/JournalAnswerTests` — a folder refused as it is found is passed over once a later reading holds its deletion, and is doubt naming the refusal, after the fourth reading, where none does; a failure that is neither gone, going nor refused is doubt at once, as before.

Red first: the two new tests failed against the answer that doubted a refusal at once, one with "finding folder 21: error 5" where it should have passed over. Four mutants were killed: the refusal not set aside; another error set aside in its place; every failure set aside; and another code taken for a refusal.

## Amendment 6 (2026-12) — nine readings, under two seconds

### Context

The Windows job of PR #588, on a commit that did not touch the journal, failed in the churn test: "asked 38 time(s), the journal could not say: finding folder 18D80000000000000000: error 303, and no reading held its deletion; unfound after each of 4 readings". The folder was one the churn had made and was deleting. The test's own account of it shows its deletion recorded 13 milliseconds after the answer gave up.

A folder's deletion is recorded only when the last handle on it closes. Until then opening it gives error 303, a pending deletion, which Amendment 4 sets aside as going. The bound was Amendment 2's: four readings, a third of a second at most. On a loaded machine, a program holding a folder just made, as a scanner may, holds its deletion pending longer than that. Doubt then costs a full walk, where waiting a little longer costs nothing more.

### Decision

- **Nine readings in all.** The pauses still grow by 50 milliseconds, from 50 to 400, so an answer waits 1.8 seconds at most for a deletion to be recorded. A folder still set aside after the ninth reading is doubt, naming what each reading left unfound, as before.
- **Nothing else changes.** What is set aside, what passes a folder over and what is doubt at once are Amendments 4 and 5's.

### Consequences

- **A deletion held pending for up to 1.8 seconds is waited for,** not doubted. The churn test's was held about a third of a second.
- **A folder whose deletion never comes costs eight readings and 1.8 seconds,** then the full walk it cost before. A folder the service truly may not open costs as much, which Amendment 5 already called rare.

### What this does not do

- **A deletion held past 1.8 seconds is still doubt,** and a full walk follows. Waiting longer, or for as long as the program holds the folder, was weighed: an answer that waits on another program's handle has no bound.

### Built

`Filesystem.Local/JournalAnswer` reads the journal up to nine times.

- `Filesystem.Tests/JournalAnswerTests` — a folder whose deletion is recorded only at the sixth reading, its deletion pending until then, is passed over; a folder still unfound after the ninth reading is doubt, naming what each reading left, after pauses growing by 50 milliseconds to 400, under two seconds all told; a refused folder no reading says was deleted is doubt after the ninth.

Red first: the new test failed against the old bound in CI's words, "error 303, and no reading held its deletion; unfound after each of 4 readings", and the bound's two tests failed on their counts. Three mutants were killed: five readings, by the folder recorded at the sixth; eight, by the counts the doubt names; and pauses growing by 100 milliseconds, by the pauses.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first, with a CI step that gives the Windows runner's test volume a journal. |
| 2026-11 | Accepted | [Amendment 1](#amendment-1-2026-11--only-a-file-in-the-sets-folders-is-opened): only a file changed in the set's folders is opened. |
| 2026-11 | Accepted | [Amendment 2](#amendment-2-2026-11--a-folder-gone-as-it-is-followed-is-read-again): a folder gone as the records are followed is read again rather than doubted. |
| 2026-12 | Accepted | Records only: the gap for macOS and Linux says it was closed in 2026-11, by [ADR-0190](0190-on-linux-the-service-watches-a-sets-folders-itself.md) on Linux and [ADR-0191](0191-on-macos-the-service-asks-the-volumes-event-history.md) on macOS. |
| 2026-12 | Accepted | [Amendment 3](#amendment-3-2026-12--a-refs-volumes-journal-is-read): version 3 records are read with their 128-bit identities, and CI builds a ReFS volume that every journal test is asked of; that volume's journal was read before this too. `Filesystem.Local/UsnRecords`, `Filesystem.Local/WindowsChangeJournal`; `Filesystem.Tests/UsnRecordsTests`, `Filesystem.Tests/ReFSChangeJournalTests` |
| 2026-12 | Accepted | Noted by [ADR-0189 Amendment 5](0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly): the full walk that finds a change made through a name outside the set is weekly by default. |
| 2026-12 | Accepted | [Amendment 4](#amendment-4-2026-12--a-later-reading-only-says-which-folders-were-deleted): an answer is its first reading's; a later reading reads on from where the last ended and only says which folders were deleted, so an answer settles however busy the volume is elsewhere. `Filesystem.Local/JournalAnswer`, `Filesystem.Local/WindowsChangeJournal`; `Filesystem.Tests/JournalAnswerTests`, `Filesystem.Tests/WindowsChangeJournalTests`, `Hosts.Tests/ChangeJournalRunTests` |
| 2026-12 | Accepted | [Amendment 5](#amendment-5-2026-12--a-folder-refused-as-it-is-found-is-waited-for): a folder refused as it is found is set aside and waited for as one gone or going, since Windows refuses opening a folder being deleted with the same error as one the account may not open, and the status beneath does not always tell them apart; it is doubt only where no reading to the fourth holds its deletion. `Filesystem.Local/JournalAnswer`; `Filesystem.Tests/JournalAnswerTests` |
| 2026-12 | Accepted | [Amendment 6](#amendment-6-2026-12--nine-readings-under-two-seconds): an answer reads the journal up to nine times, the pauses growing by 50 milliseconds to 400, 1.8 seconds at most, where it read four times and a third of a second; CI met a folder's deletion held pending past the old bound and recorded 13 ms after the answer gave up. `Filesystem.Local/JournalAnswer`; `Filesystem.Tests/JournalAnswerTests` |
