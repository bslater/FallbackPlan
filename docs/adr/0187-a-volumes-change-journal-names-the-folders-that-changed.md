# ADR-0187 — A volume's change journal names the folders that changed

**Status:** Accepted
**Date:** 2026-11
**Requirements:** FR-SNP-011 (new: on Windows, the folders of a set that changed on an NTFS volume since a place in its change journal are named from the journal, every name of a changed file counted, and a place the journal cannot answer for certain is no answer); FR-SNP-011 (amended by [Amendment 1](#amendment-1-2026-11--only-a-file-in-the-sets-folders-is-opened): only a file changed in the set's folders is opened to find its other names); FR-SNP-011 (amended by [Amendment 2](#amendment-2-2026-11--a-folder-gone-as-it-is-followed-is-read-again): a folder gone as the records are followed is read again rather than doubted); FR-SNP-011 (amended by [Amendment 3](#amendment-3-2026-12--a-refs-volumes-journal-is-read): version 3 records are read with their 128-bit identities, and every journal test holds on a ReFS volume)
**Related:** [architecture 06 §4](../architecture/06-filesystem-capture.md#4-change-detection) (journals are hints only, and a full walk follows any break in one), [ADR-0186](0186-a-run-reuses-a-folder-it-was-told-did-not-change.md) (a run told which folders changed walks only those)

**Built:**
- The answer: `Filesystem/ChangeJournal` says what a place in a journal is and what a journal answers, or that it cannot.
- The records: `Filesystem.Local/UsnRecords` takes apart a read of the journal and says which folders and files its records name.
- The journal: `Filesystem.Local/WindowsChangeJournal` reads an NTFS volume's journal and finds each folder named, and since Amendment 3 a ReFS volume's.
- The tests:
  - `Filesystem.Tests/UsnRecordsTests` — on every platform: a read's next number and records are taken apart; a record of another version, one running past the buffer, or a name running past its record makes the read unreadable; a file's record names its folder and the file, a folder's names itself and its folder, and an entry deleted is known gone; the layout `OpenFileById` reads is the native one. Since Amendment 3: a version 3 record is read with both its 128-bit identities, a file's names are listed by full identity, and an identity is opened by 64 bits where it fits and by 128 where it does not.
  - `Filesystem.Tests/WindowsChangeJournalTests` — on Windows, against the volume's own journal: nothing done names nothing; a file written names its folder and no other; a folder made, moved or deleted names the folders around it; a folder's permissions changed names it; a file changed through one name names every folder holding one; a folder outside the roots is never named; a root spelled in another case is still the root; a place in another journal cannot be answered, and neither can a path that is no folder. On every platform: a place the journal no longer holds, has not reached, or is another journal's is not answered.
  - `Filesystem.Tests/ReFSChangeJournalTests` — since Amendment 3, every one of those asked again of a ReFS volume's journal, which CI builds from a virtual disk, and the folder checked to be on ReFS.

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

### Consequences

- **A folder deleted as a backup asks costs a few readings, not a full walk.**
- **A folder deleted inside the set as the journal is read is named by the folder that held it.** The backup does not keep it as the last backup held it.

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

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first, with a CI step that gives the Windows runner's test volume a journal. |
| 2026-11 | Accepted | [Amendment 1](#amendment-1-2026-11--only-a-file-in-the-sets-folders-is-opened): only a file changed in the set's folders is opened. |
| 2026-11 | Accepted | [Amendment 2](#amendment-2-2026-11--a-folder-gone-as-it-is-followed-is-read-again): a folder gone as the records are followed is read again rather than doubted. |
| 2026-12 | Accepted | Records only: the gap for macOS and Linux says it was closed in 2026-11, by [ADR-0190](0190-on-linux-the-service-watches-a-sets-folders-itself.md) on Linux and [ADR-0191](0191-on-macos-the-service-asks-the-volumes-event-history.md) on macOS. |
| 2026-12 | Accepted | [Amendment 3](#amendment-3-2026-12--a-refs-volumes-journal-is-read): version 3 records are read with their 128-bit identities, and CI builds a ReFS volume that every journal test is asked of; that volume's journal was read before this too. `Filesystem.Local/UsnRecords`, `Filesystem.Local/WindowsChangeJournal`; `Filesystem.Tests/UsnRecordsTests`, `Filesystem.Tests/ReFSChangeJournalTests` |
| 2026-12 | Accepted | Noted by [ADR-0189 Amendment 5](0189-a-sets-full-walk-is-a-setting-of-the-set.md#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly): the full walk that finds a change made through a name outside the set is weekly by default. |
