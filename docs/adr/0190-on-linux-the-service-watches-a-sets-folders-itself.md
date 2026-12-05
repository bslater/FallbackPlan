# ADR-0190 — On Linux the service watches a set's folders itself

**Status:** Accepted
**Date:** 2026-11
**Requirements:** FR-SNP-011 (amended: on Linux, the folders of a set that changed since a place in the service's own watch of them are named from that watch, and a place the watch cannot answer for certain is no answer); FR-SNP-012 (amended: the service asks that watch on Linux as it asks the volume's journal on Windows)
**Related:** [ADR-0187](0187-a-volumes-change-journal-names-the-folders-that-changed.md) (a volume's change journal names the folders that changed, on Windows), [ADR-0188](0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md) (the service tells a backup what changed since the set's last), [ADR-0189](0189-a-sets-full-walk-is-a-setting-of-the-set.md) (a set's full walk is a setting of the set), [architecture 06 §4](../architecture/06-filesystem-capture.md#4-change-detection) (journals are hints only, and a full walk follows any break in one)

**Built:**
- The watch: `Filesystem.Local/LinuxChangeJournal` keeps an inotify watch of every folder a set asks about, and answers what the change journal answers.
- The service: `Agent/ServiceRuntime` gives every backup the process's one watch on Linux, and `Agent/ServiceCommandHandler` tells it which folders a set deleted or edited no longer asks about (Amendment 1).
- The tests:
  - `Filesystem.Tests/LinuxChangeJournalTests` — on Linux, against real folders:
    - nothing done names nothing;
    - a file written names its folder and no other, and nothing outside the root; a file in the root names the root;
    - a folder made names it with everything below it, and is watched from then;
    - a folder moved names where it was and where it is and goes on being named there, and one moved out is watched no longer;
    - a folder deleted names the folder that held it, and a folder's permissions changed names it.
    - Each of these cannot be answered: a file changed that has another name; a place from another watch, another session, or ahead of the watch; a queue that overflowed, though a place after it can be; a place older than the watch keeps, though a later one can be; a root deleted.
    - A folder not there has no place, and says why. Asking twice gives one watch.
  - `Hosts.Tests/LinuxChangeWatchRunTests` — on Linux, the runtime gives backups the process's watch, and a backup after another walks only the folder that changed.

---

## Context

On Windows a backup is told what changed since the set's last one, from the volume's change journal (ADR-0187, ADR-0188). The owner asked for the same on every other platform once Windows worked. Linux keeps no journal a program can read after the fact. What it has is inotify: a process asks to watch a folder, and the kernel queues an event for each change in it while the watch is held.

So the journal on Linux has to be the service's own, and it lasts only as long as the process holds it. The questions the service asks stay the same:

- Where does the journal stand now for this folder?
- What changed under these folders since that place?

## Decision

### 1. The first place asked for a folder starts watching it

A folder is watched once something asks where the journal stands for it. Watching means a watch on the folder and on every folder below it on the same filesystem. Capture does not walk into another filesystem below a root, so the watch does not either.

The watching is done before the place is given. The backup that takes the place walks in full, since it has nothing earlier to ask from, so every change after the place is heard.

One tree of watches serves every set. inotify gives one watch per folder, so a set whose folders lie inside another set's joins that set's tree rather than watching them twice.

### 2. A place is good only to the watch that gave it

Each root has a session, a random number given when it is first watched. A place carries it.

- A service started again has new sessions, so its first backup of each set walks in full.
- Anything that loses track gives the roots it touches a new session. A place from before is then answered with doubt.

The watch keeps up to 100,000 changed folders. Past that it lets go of the older half, and a place from before them is doubt rather than silence.

### 3. What a change names

- **A change names the folder it happened in:** a file made, written, closed after writing, moved, deleted, or its metadata changed.
- **A folder made or moved in is named whole,** every folder below it too, since nothing watched it as it was filled. It is watched from then.
- **A folder moved within the watch goes on being named where it is.** A folder moved out is watched no longer.
- **A folder gone is named by the folder that held it,** not where it was.
- **A set's root moved or deleted is forgotten.** Its next place watches it afresh, or has none.

### 4. What is doubt

- **A changed file with another name.** Linux keeps no list of a file's names, so its other folders cannot be found, and a backup would take them as they were.
- **A queue that overflowed.** Changes were lost.
- **A name that is not UTF-8.** Its folder could not be named as a walk names it.
- **A watch that cannot be read.**

### 5. What has no place

- **A root over the system's limit on watches** (`fs.inotify.max_user_watches`) has no place until the service starts again. Its backups walk in full, and the reason is kept.
- **A root on a filesystem changed from elsewhere** has no place: NFS, SMB, FUSE and the like, where no watch here hears the other machine's changes.
- **A folder that is not there** has no place.

## Consequences

- **On Linux, a backup after the set's last one lists only the folders the watch named,** and the folders above them, as on Windows.
- **A backup after the service starts walks in full,** unlike Windows, whose journal outlasts the service. So does a backup after the watch lost track.
- **Some changes go unheard until the full walk:**
  - a file written through a memory mapping, which inotify does not report;
  - a change to a hard-linked file through a name outside the set, which no watch of the set's folders hears, as on Windows (ADR-0187 Amendment 1);
  - a change through a name inside the set to a file whose other name was made and removed before the watch could look;
  - a change made on a lower layer of an overlay filesystem.
- **The process holds one inotify instance and a watch per folder of every set,** read by one background thread.

## What this does not do

- **Watch on macOS.** FSEvents keeps a journal of its own, as Windows does, and is the next record.

  > **2026-11 ([ADR-0191](0191-on-macos-the-service-asks-the-volumes-event-history.md)).** On macOS the service asks that history and watches nothing.
- **Watch beyond the process.** A change made while the service is stopped is found by the first backup after it starts, which walks in full.
- **Let go of a set's watches when the set is deleted.** They go when the service stops, or when the folders do.

  > **2026-12 ([Amendment 1](#amendment-1-2026-12-a-folder-no-set-names-is-watched-no-more)).** They go when the set does now, as do a set's former folders when it is edited to name others, wherever no set still names them.
- **Watch with fanotify.** It needs privileges the service may not hold, and its whole-filesystem marks hear every other program too.

## Alternatives considered

- **fanotify with filesystem marks.** No limit on watches and no tree to keep, but it needs CAP_SYS_ADMIN, and every event on the filesystem must be resolved to a path to know whether a set cares.
- **Keep the watch across restarts.** Nothing records what happened while no process watched. A place kept on disk could not be answered for certain, and a guess would be silence.
- **Watch lazily, after the place is given.** The backup that took the place would walk while the watch was still being set up, and a change in a folder not yet watched would be lost with nothing to say so.

## Amendment 1 (2026-12): a folder no set names is watched no more

A set deleted, or edited to name other folders, left its folders watched until the service stopped. Each folder below a root holds one of the system's inotify watches, which `fs.inotify.max_user_watches` bounds for every program the account runs, and a folder no set names is watched to no purpose.

**Decision.** The watch lets go of a folder the service no longer asks about.

- **What is let go of.** The service names the folders it no longer asks about and the folders every set still names, and the watch lets go of each of the first that is none of the second, spelled as the watch spells a folder. A place in a folder let go is answered with doubt. Asked about again, the folder is watched afresh, from a place of a new watch.
- **What stays.** A watch that a folder still asked needs stays. A folder let go inside one still asked keeps every watch the outer needs. A folder let go around one still asked keeps only the inner's watches, and the inner is held on its own from then on, so letting it go later lets go of its watches too. What the watch noted of changes under a folder no longer asked goes with it.
- **When.** When a set is deleted through the service, and when a set is edited through it to name other folders ([ADR-0188 Amendment 1](0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md#amendment-1-2026-12-a-deleted-set-lets-go-of-its-kept-places)).

**Not done.** A set removed from the configuration file by hand keeps its folders watched until the service stops: the service never sees that set go. The watch serves one service: two services in one process asking about the same folder would share it, and either letting it go would let it go for both.

> **Built 2026-12 for a set removed by hand ([Amendment 2](#amendment-2-2026-12-a-set-removed-or-edited-in-the-file-by-hand-is-let-go-of-at-the-next-pass)).** The service sees it go at the next pass that reads the file, and lets go of its folders then. The watch still serves one service.

**Built:** `Filesystem.Local/LinuxChangeJournal`; `Filesystem/ChangeJournal` (a journal that keeps nothing of its own for a folder lets go of nothing). Held by `Filesystem.Tests/LinuxChangeJournalTests`, on Linux, against real folders, counting the watches the kernel itself lists for the inotify instance:
- a folder let go is watched no more and a place in it cannot be answered, and asked again is watched afresh from a new watch's place;
- a folder still asked under another spelling is kept;
- a folder let go inside one still asked keeps every watch the outer needs, while its own place goes;
- a folder let go around one still asked keeps only the inner's watches, whether the inner was asked first and taken into the outer's tree or asked after it, and the inner let go later takes its watches with it.

Before the change, these did not compile. A mutant that left the inner in the outer's tree passed every check but the last.

## Amendment 2 (2026-12): a set removed or edited in the file by hand is let go of at the next pass

A set removed from the configuration file by hand kept its folders watched until the service stopped, and the places its last backup kept until the service next started. The service never saw the set go, but it reads the file on every pass, so that an edit takes effect without a restart.

**Decision.** The pass that reads a changed file lets go of what the file no longer names.

- **What is let go of.** The folders the file named when last read and names no more, with every folder it still names given as still asked, as Amendment 1 lets go of a deleted set's; and the places kept for each set it no longer names ([ADR-0188 Amendment 1](0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md#amendment-1-2026-12-a-deleted-set-lets-go-of-its-kept-places)).
- **When.** At a pass whose reading differs from the last in what the file says, not only in how it is written. The first pass's reading is judged against the one made at the start, so a set backed up on command and removed before that pass is let go of by it. Places for a set removed while the service was stopped are let go of at the start, as before.
- **The service's own commands.** A set deleted or edited through the service is let go of at once, as before, and the next pass lets go of it again, which lets go of nothing.
- **An edit that names the same folders** lets none go.

**Built:** `Agent/ServiceRuntime` (a reading that differs from the last lets go of the folders and places the last named and this does not, the first judged against the start's). Held by `Hosts.Tests/DeletedSetChangeTrackingTests`, through a journal that remembers what it is told, on every platform:
- a set removed from the file by hand is let go of by the next pass: its folders, saying what the other set still names, and the places its last backup kept, while the other set's stay; a pass that reads the file again as it was lets nothing go;
- a set backed up on command before the first pass and removed by hand is let go of by that pass;
- a set edited in the file to name another folder lets go of the one it named before at the next pass, and an edit to its schedule alone lets none go.

Before the change, all three failed: the passes ran and backed the sets up, and nothing was let go of. Six mutants were killed: not letting go at all, letting go with no folder gone, letting go of folders still named, keeping a removed set's places, saying no folder is still asked, and judging the first pass against nothing.

The folders are told apart by their spelling in the file, and the watch by its own (Amendment 1), so a folder the file spells another way and still names stays watched.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first. The whole Hosts suite passes on Linux with the watch on by default. |
| 2026-11 | Accepted | Noted by [ADR-0191](0191-on-macos-the-service-asks-the-volumes-event-history.md): macOS is asked from the volume's event history, not watched. |
| 2026-12 | Accepted | Amendment 1: the watch lets go of a folder the service no longer asks about, a set's when it is deleted or edited to name others, keeping every watch a folder still asked needs. `Filesystem.Local/LinuxChangeJournal`, `Filesystem/ChangeJournal`; held by `Filesystem.Tests/LinuxChangeJournalTests` against the kernel's own list of watches. |
| 2026-12 | Accepted | [Amendment 2](#amendment-2-2026-12-a-set-removed-or-edited-in-the-file-by-hand-is-let-go-of-at-the-next-pass): a set removed from the configuration file by hand, or edited there to name other folders, is let go of by the next pass that reads the file, its folders and its kept places. `Agent/ServiceRuntime`; held by `Hosts.Tests/DeletedSetChangeTrackingTests`. |
