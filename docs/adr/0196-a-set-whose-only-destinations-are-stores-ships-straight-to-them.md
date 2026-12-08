# ADR-0196 — A set whose only destinations are stores ships straight to them

**Status:** Accepted
**Date:** 2026-11
**Requirements:** FR-DEST-021 (new: a direct-ship set whose destinations include no local path and no peer writes its backup through its object stores as the run goes, keeps no data on the machine, restores from them, and a run that cannot reach them fails naming them); FR-DEST-015 (amended: the refusal of a capture with nowhere to write names each destination it tried and why); FR-DEST-021 (amended by [Amendment 1](#amendment-1-2026-11--a-new-sets-shape-follows-its-destinations): a new set that names no shape is born direct-ship where every destination it names is a store, and the console's new set follows its destinations as the service does); FR-DR-009 (amended by [Amendment 2](#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it): a set adopted from a store is adopted direct-ship, with only the archive's metadata copied to the machine); FR-DEST-021 (amended by [Amendment 3](#amendment-3-2026-11--a-store-only-set-keeps-its-folder-trees-on-the-machine): a set whose stores are all it has keeps a copy of each metadata blob it ships on the machine, so a backup reads no folder tree from the store); FR-DEST-021 (amended by [Amendment 4](#amendment-4-2026-11--a-staging-set-of-stores-alone-is-told-it-could-ship-straight): a staging set whose destinations are all stores is named in a notice saying it could ship straight to them, and once it does it keeps the staging archive's folder trees); FR-DEST-021 (amended by [Amendment 5](#amendment-5-2026-11--a-tree-read-from-the-store-is-kept-once-it-verifies): a tree such a set has no copy of is kept the first time it is read from a store, once it verifies); FR-DEST-021 (amended by [Amendment 6](#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path): beside a local path, a direct-ship run sends each blob it lands there on to the set's stores as it goes, never waiting on them, and leaves the snapshot and the index to the sync after the run); FR-DEST-021 (amended by [Amendment 7](#amendment-7-2026-11--the-console-says-a-store-beside-a-local-path-is-sent-data-as-each-backup-runs): the console's storage shape note says a store beside a local path is sent each backup's data as it runs, and one beside a peer alone is filled by the sync after each run); FR-DEST-021 (amended by [Amendment 8](#amendment-8-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-peer-from-a-copy-kept-here): beside a peer alone, a direct-ship run keeps a copy of each blob it ships in a bounded room on the machine and sends it on to the set's stores from there as it goes, deleting each copy once the stores have it; a blob that finds the room full is left to the sync, and the console's note says so); FR-DEST-021 (amended by [Amendment 9](#amendment-9-2026-12--the-write-behind-rooms-size-is-a-setting): the room's size is the installation's `write_behind_room`, 1 GiB where it names none, and a room of nothing keeps no copy); FR-SVC-021 and FR-DEST-021 (amended by [Amendment 10](#amendment-10-2026-12--the-room-is-set-through-the-service): the room is read and set through the service's settings with the installation's other settings, on the same terms, and the diagnostic bundle carries it)
**Related:** [ADR-0046](0046-direct-to-destination-publication.md) (direct-to-destination publication: the ship sink, the metadata store, and the capture with nowhere to ship), [ADR-0058](0058-peer-write-adapter.md) §8 (why a peer-only set still stages by default), [ADR-0091](0091-an-s3-compatible-destination.md) decision 5 and [ADR-0093](0093-an-azure-blob-destination.md) (a run never writes through a store), [ADR-0012](0012-storage-provider-contract.md) Amendment 5 (a put lands whole or not at all), [ADR-0061](0061-adopt-a-destinations-archives.md) §3 (adoption, which makes the set direct-ship)

**Built:**
- The sink: `Agent/DestinationShipSink` writes through a set's object stores when nothing the set names is a local path or a peer (`WritesThroughStores`), opening each through `Agent/StoreComposition`, and reads from them outside a run. A run with nowhere to write names each destination it tried.
- The kept trees: `Agent/DestinationShipSink` keeps a copy of each metadata blob a set that writes through its stores ships, answers a read of one from that copy first, deletes the copy before the stores' object, and never lists it (Amendment 3).
- The verified copy: `Agent/DestinationShipSink` keeps a tree it has no copy of the first time it reads it from a store, once the sweep's own check in `Repository/VerifyEngine`, which `Agent/ServiceRuntime` hands it, finds it sound (Amendment 5).
- The notice: `Agent/StagingCouldShipWatch`, observed on every pass by `Agent/Scheduler`, names each staging set whose destinations are all stores; the first open after such a set is made direct-ship copies its staging archive's folder trees with its metadata, in `Agent/ServiceRuntime` (Amendment 4).
- The write-behind: for each store beside a local path, `Agent/DestinationShipSink` starts an `Agent/StoreWriteBehind` that sends each blob the run lands on a local path on to the store, read back from there, and ends it with the run (Amendment 6). Beside a peer alone it reads each blob back from the copy the run keeps in `Agent/WriteBehindRoom`, which deletes a copy once every store has it and is emptied at the run's end (Amendment 8).
- The room's size: `Application/ByteSize` reads the installation's `write_behind_room`, which `Agent/DestinationShipSink` opens the room at (Amendment 9); `Agent/ServiceCommandHandler.Configuration.cs` reads and sets it through the service, and `Cli/CliApplication`, the console's settings card and `Agent/DiagnosticBundle` carry it (Amendment 10).
- The set check: `Agent/ServiceCommandHandler` accepts a direct-ship set that names only stores, and gives a new set that names no shape the one its destinations call for (Amendment 1).
- Adoption: `Agent/ServiceCommandHandler.Adoption.cs` adopts a set from a store as direct-ship, copying only the archive's metadata to the machine (Amendment 2).
- The console: `Web/wwwroot/app.js` gives a new set the shape its destinations call for until the person sets it, and its note says a set of stores alone is written through as it runs (Amendment 1), and that a store beside a local path is sent each backup's data as it runs while one beside a peer alone is filled by the sync after it (Amendment 7), and since Amendment 8 that one beside a peer alone is sent it too, from a copy kept here.
- The tests:
  - `Hosts.Tests/ObjectStoreDestinationTests`, run for S3 and for Azure alike, with the store the set's only destination:
    - a backup ships the data to the store and keeps no data blob on the machine;
    - a backup after another puts the new blob and nothing the store held;
    - the set's own archive restores from the store, every record from its own archive;
    - a retention report walks whole, reading the folder trees from the store, and since Amendment 3 from the trees kept here;
    - a backup after another reads no folder tree from the store, and the metadata blobs here are those at the store (Amendment 3);
    - a retention trim deletes the trees it drops here as at the store (Amendment 3);
    - a metadata blob put through the set's archive outside a run, as compaction puts what it packs, is kept here too (Amendment 3);
    - a store that does not answer fails the run, naming it.
    - A set with a local path beside the store: the run sends its blobs on to the store as it goes, and nothing else, and leaves it behind for the sync that follows; a store that holds every upload never holds the run; a store that refuses an upload is sent nothing more, and the run goes on; a store whose stored credential no longer reads is sent nothing and does not fail the run; a scheduled run's uploads go through the store's transfer limit, and a person's do not (Amendment 6, held since Amendment 7).
    - A tree with no copy here is read from the store once and kept, and the backup after reads none; a damaged tree read from the store is not kept, nor a sound tree at the store under another tree's key (Amendment 5).
    - A staging set with the store its only destination is named in a notice, and one beside a local path is not; once such a set is made direct-ship, the backup after reads no tree from the store, and the notice goes (Amendment 4).
  - `Hosts.Tests/DirectShipTests` — a direct-ship set naming only a bucket, or only a container, is accepted; one naming only a reserved kind is still refused. A new set naming only stores is born direct-ship, and one naming a store and a peer is still born staging (Amendment 1).
  - `Hosts.Tests/ObjectStoreAdoptionTests`, run for S3 and for Azure alike — a set adopted from a store is direct-ship, and the preview and the answer say it ships straight to the store; only the archive's metadata is copied here, with no staging archive and no data blob; the next backup writes through the store and keeps no data here; an older snapshot restores from the store (Amendment 2). The archive's folder trees are copied here too, and a backup of the adopted set reads none from the store (Amendment 3).
  - `Web.DomTests/NewSetWizardDomTests` — a new set naming only a local path or only a store is sent direct-ship, and one naming only a peer staging; the Other settings step shows the shape the destinations give and says a set of stores alone is written through (Amendment 1), and says a store beside a local path is sent each backup's data as it runs and one beside a peer alone is filled by the sync after it (Amendment 7), and since Amendment 8 that one beside a peer alone is sent it as it runs too, from a copy kept here.
  - `Hosts.Tests/StoreBesideAPeerTests` — beside a peer alone, every blob the peer takes reaches the store while the run goes on, each copy going once the store has it, the store holds nothing but blobs and is behind saying so, and no copy is left after the run; a store that takes no upload never holds the run, and no copy outlives it; with room for one byte the first blob goes up and the rest are left to the sync, which fills the store from the peer; with no room nothing goes up and the run goes on (Amendment 8).
  - `Hosts.Tests/WriteBehindRoomTests` — a blob is kept while the room holds less than its capacity; its copy goes once every store it was kept for has it, freeing its room; a volume at its floor keeps nothing; a room a run left behind is emptied when the next opens it (Amendment 8).

---

## Context

The owner asked for the local and remote split another well-known backup tool uses. That tool sends a backup's data straight to the remote store, packed into volumes, and keeps on the machine only a database that indexes it, which can be rebuilt from the remote.

This product already has that split, under other names. Data is packed into blobs. The index is deltas and checkpoints, and the snapshots list the files. The catalogue is a local database, disposable and rebuilt from the repository. A direct-ship set (ADR-0046) writes its blobs straight to its destinations through the ship sink and keeps only metadata on the machine. That is the default for a set with a local-path destination, and a choice for a set whose only destinations are peers.

One case differed: a set whose only destinations are S3 or Azure stores. A run never wrote through a store (ADR-0091 decision 5, ADR-0093). It left the store behind for the sync after the run to fill. So a store-only set had to stage, keeping a local archive. Once trimmed that archive still holds the metadata and the newest backup's data, which on a large set is most of a copy. The set check refused direct-ship for such a set, as having nowhere to ship.

ADR-0058 §9 gave three reasons a remote-only set keeps a local copy:

- a capture that does not wait on the link;
- a transfer that resumes after the link dies inside an object;
- an independent copy to check the replica against.

For a store, the second does not arise: a put lands whole or not at all (ADR-0012 Amendment 5), and an object cut off is put again. The third is answered for every direct-ship set: a sampled blob is proved by opening it at the replica, which needs a key the store never held (ADR-0046's verification). The first is the trade itself, and the owner chose it.

## Decision

1. **A set's stores are written through when they are all it has.** Where nothing a set names is a local path or a peer, a run writes its blobs through its object stores as it goes, as it does through a local path. The snapshot and the index go to the metadata store on the machine and to the stores, as for any direct-ship set.
2. **Beside a local path or a peer, a store is filled after the run, as before.** Those keep up with a capture as it goes, so a run that can land on one never waits on a network store. The store stays behind for the sync after the run.

   > **Amended 2026-11 ([Amendment 6](#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path)).** Beside a local path the run also sends each blob it lands there on to the store as it goes, still never waiting on it. The store stays behind until the sync after the run, which sends the snapshot.

   > **2026-11 ([ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)).** Beside a peer alone, that sync read only what the machine held, the snapshots and no blobs, and recorded the store in sync. It now reads the run's blobs back from the peer, and leaves the store behind while the peer does not answer.

   > **Amended 2026-11 ([Amendment 8](#amendment-8-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-peer-from-a-copy-kept-here)).** Beside a peer alone the run also sends each blob on to the store as it goes, from a copy it keeps here in a bounded room. The sync reads back from the peer only what found the room full.
3. **A store is held to every check the other destinations meet.** A store with a defective address, one with no full backup yet, and one that missed a run are left out of the run as a local path would be. A store that cannot be opened before any request, with no credential stored or a lapsed signature, is dropped and named.
4. **A read outside a run asks the stores** of a set that writes through them, since they hold its data. Each read is a request the provider may charge for.
5. **A run with nowhere to write names where it tried.** The refusal ADR-0046 §4 accepted now names each destination and why it could not be written, so it says which to reconnect.
6. **The set check accepts a direct-ship set naming only stores.** A set naming only a reserved kind, which nothing serves, is still refused.

## Consequences

- **A store-only set can keep no data on the machine.** Its metadata store holds the snapshots and the index. Every blob is at the store.
- **A capture waits on the network.** A store that does not answer fails the run, as ADR-0046 §4 accepted for every direct-ship set, and the next pass tries again.
- **Each backup reads the folder trees it builds on from the store.** The metadata store keeps snapshots and the index, not the metadata blobs, so a run reads the trees of the snapshot before it back from the store. At the test store a second backup made sixteen requests: one data put, one metadata put, the snapshot and index objects, and five reads of trees.

  > **2026-11: no longer ([Amendment 3](#amendment-3-2026-11--a-store-only-set-keeps-its-folder-trees-on-the-machine)).** The set keeps a copy of each tree it ships, and a backup reads its trees there.
- **A restore, a retention pass, a preview and a catch-up copy read from the store,** each read a request.

## What this does not do

- **Make a store-only set direct-ship by default.** A new set naming only stores still stages unless it is made direct-ship. That default, and saying it in the console, is the next step.

  > **2026-11: done ([Amendment 1](#amendment-1-2026-11--a-new-sets-shape-follows-its-destinations)).** A new set that names no shape and names only stores is born direct-ship, and the console's new set follows its destinations as the service does.
- **Adopt a set from a store as direct-ship.** A set adopted from a store is still staged (ADR-0091 Amendment 1).

  > **2026-11: done ([Amendment 2](#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it)).** A set adopted from a store is adopted direct-ship, and only the archive's metadata is copied to the machine.
- **Move existing store-only sets.** A set that stages can be made direct-ship by changing its shape, and its staging archive retired, through the machinery ADR-0046 built; nothing does it for a person.

  > **2026-11: said, not done ([Amendment 4](#amendment-4-2026-11--a-staging-set-of-stores-alone-is-told-it-could-ship-straight)).** A notice names each such set and says where to change it. Changing it is still a person's.
- **Keep the metadata blobs on the machine.** Doing so would spare each backup its reads of the trees, at the cost of the metadata's size on disk.

  > **2026-11: done ([Amendment 3](#amendment-3-2026-11--a-store-only-set-keeps-its-folder-trees-on-the-machine)).** A set whose stores are all it has keeps a copy of each metadata blob it ships.
- **Write through a store beside a local path or a peer.** The store is filled after the run, as before.

  > **2026-11: in part ([Amendment 6](#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path)).** Beside a local path the run sends its blobs on to the store as it goes, without waiting on it; the snapshot is still the sync's. Beside a peer alone, nothing is sent during the run.

## Alternatives considered

- **Adopt the other tool's on-disk format.** Rejected. Its volumes are another repository format. Adopting it would replace formats 2 to 6 and restart the freeze gate (roadmap), for a split this product already has.
- **Write through every store in every direct-ship set.** Rejected. A set with a local path would wait on the network for nothing: the store is filled from what the run shipped, a moment after it.

  > **2026-11: still rejected ([Amendment 6](#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path)).** The run now sends its blobs on to the store behind the local path instead, which spares the sync most of its upload without the run ever waiting on the store.
- **Keep staging, and only trim harder.** Rejected. A trimmed staging archive still holds the newest backup's data, which is the copy the owner asked to be rid of.

## Amendment 1 (2026-11) — a new set's shape follows its destinations

**Requirements:** FR-DEST-021 (amended: a new set that names no shape is born direct-ship where every destination it names is a store, and the console's new set follows its destinations as the service does)

### Context

A new set that names no shape is born direct-ship where it names a local path (ADR-0046), and staging otherwise, so a new set naming only stores still staged. ADR-0058 §8 gives three reasons a remote-only set keeps a local copy, and Context above answers each for a set of stores alone. That default was left as the next step.

The console did not follow the service's default at all. Its new-set wizard sent direct-ship for every new set, so a set naming only a peer was made direct-ship on the person's behalf, which ADR-0058 §8 declines to do. And its Storage shape note still said a store is filled by the sync after each run, which since this record holds only beside a local path or a peer.

### Decision

**A new set's shape follows its destinations.** Where a set names no shape, it is born direct-ship where one of its destinations is a local path, or where every one is a store. It is born staging where a peer is all a run could ship to. Beside a peer, a store is filled after the run and the run ships to the peer alone, so the peer's reasons hold.

> **2026-12 ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md), specified only).** Superseded: every new set is born direct-ship, a peer-only one too, and the console offers no choice of shape.
>
> **2026-12 ([ADR-0233 Amendment 1](0233-every-set-ships-straight-to-its-destinations.md#amendment-1-2026-12--1-is-built)).** Built.

**The console gives a new set the same shape** until the person sets it in the set's Other settings. The summary, the wizard's account of what Create leaves, the checkbox and the upsert all read that one shape.

**The note says what the shapes do:** a local path or a peer is written as the backup runs; a store beside one is filled by the sync after each run; a set whose only destinations are stores writes through them as each backup runs, each write a request.

> **Amended 2026-11 ([Amendment 7](#amendment-7-2026-11--the-console-says-a-store-beside-a-local-path-is-sent-data-as-each-backup-runs)).** Beside a local path, the note says, a store is sent each backup's data as it runs, without the backup waiting on it, and the sync after each run sends the rest; beside a peer alone it is filled by the sync after each run.

### Consequences

- A new set naming only stores keeps no copy of its data on the machine unless the person asks for one.
- A new set naming only a peer, made in the console, now stages as the service's default does. Made before, it stays as it was made.

### What this does not do

- **Change an existing set's shape.** An edit that names no shape keeps the set's own, as before.
- **Move existing store-only sets.** A person changes the shape and retires the staging archive, as before.

## Amendment 2 (2026-11) — a set adopted from a store ships straight to it

**Requirements:** FR-DR-009 (amended: a set adopted from a store is adopted direct-ship, with only the archive's metadata copied to the machine, and the preview and the answer say it ships straight to the store)

### Context

ADR-0061 adopts every set as direct-ship, since the destination holds the whole repository. ADR-0091 Amendment 1 made a set adopted from a store the exception, because a run never wrote through a store, and ADR-0093 followed it for a container. Such a set was staged: its staging archive was seeded with the archive's metadata and the newest backup's data, and each backup was synced back to the store after it ran.

The reason no longer holds. A set adopted from a store names that store alone, and this record has a run write through the stores of a set that has nothing else. A staged adoption also kept on the machine the copy of the data the owner asked to be rid of.

### Decision

**A set adopted from a store is adopted direct-ship,** as from a local path or a peer. Only the archive's metadata is copied, into the set's metadata store. No staging archive is made, and no data is copied to the machine.

> **Amended 2026-11 ([Amendment 3](#amendment-3-2026-11--a-store-only-set-keeps-its-folder-trees-on-the-machine)).** The archive's metadata blobs, its folder trees, are copied too, since the set keeps the trees it ships.

**The preview and the answer say so.** Each says the store is all the adopted set has, that the set ships straight to it, that only the archive's metadata is copied to the machine, and that each backup writes through the store as it runs.

### Consequences

- **A rebuilt machine keeps no data for a set adopted from a store.** The next backup is incremental against the store and writes through it, and every snapshot, the newest included, restores from the store.
- **Adoption reads less from the store:** the metadata, not the newest backup's data too.
- **The next backup reads the folder trees it builds on from the store,** as any backup of a store-only set does (Consequences above).

  > **2026-11: no longer ([Amendment 3](#amendment-3-2026-11--a-store-only-set-keeps-its-folder-trees-on-the-machine)).** The trees are copied at adoption and read here.

### What this does not do

- **Move a set adopted from a store before this.** It stays a staging set, and a person changes its shape and retires its staging archive, as for any existing store-only set.
- **Let adoption choose the shape.** Adoption names no shape, and every set it adopts is direct-ship.

## Amendment 3 (2026-11) — a store-only set keeps its folder trees on the machine

**Requirements:** FR-DEST-021 (amended: a set whose stores are all it has keeps a copy of each metadata blob it ships on the machine, reads its folder trees there, and trims the copies with the store)

### Context

A set whose stores are all it has kept only its snapshots and its index on the machine. Its folder trees are metadata blobs, and every blob was at the store alone. So each backup read the trees of the snapshot before it back from the store, and so did a retention walk outside a run. At the test store a second backup read its root tree five times, each read a request the provider may charge for.

The owner asked for the split another backup tool uses: the data at the remote store, and on the machine the database that indexes it. The folder trees are part of that index. The record left keeping them as not done, at the cost of their size on disk.

### Decision

**A set that writes through its stores keeps a copy of each metadata blob it ships,** in its metadata store, once the blob has landed at a store. A data blob is never kept.

**A read of a metadata blob is answered from the copy first.** Only a blob with no copy here is asked of the stores.

**Whether a blob is held is still the stores' to say.** A probe of whether a blob is held asks the stores, never the copy, so a copy here never stands for one at a store.

**The copies are trimmed with the store.** A delete of a metadata blob removes the copy first, then the stores' object. The sweep asks the stores whether a condemned blob is still there, so a delete cut short after the copy leaves the stores' object for the next pass, and no copy outlives the object it copies.

**A copy is never listed.** A listing says what the destinations hold, and a catch-up that copied from it would put back at a store what the store had dropped.

**A set adopted from a store copies the archive's metadata blobs** with its metadata (Amendment 2).

### Consequences

- **A backup reads no folder tree from the store.** At the test store the second backup's five reads of its root tree are gone. Its three probes of whether the store holds that tree remain, since that is the store's to answer.
- **A retention walk reads the trees here.** A restore still reads the data from the store.
- **The machine holds the trees' size on disk.** The data stays at the store alone.
- **A damaged copy here is read as a damaged copy at a local path would be.** The reader checks every blob it opens, and a restore reads around what fails.

### What this does not do

- **Keep the trees of a set made direct-ship before this, or from staging, or healed from a replica.** Each keeps the trees it ships from now on. A tree it built on before, unchanged since, is still read from the store.

  > **2026-11: from staging, done ([Amendment 4](#amendment-4-2026-11--a-staging-set-of-stores-alone-is-told-it-could-ship-straight)).** A set made direct-ship from staging copies its staging archive's trees with its metadata. A set made direct-ship before this amendment, and one healed from a replica, are as said.

  > **2026-11: the rest, done ([Amendment 5](#amendment-5-2026-11--a-tree-read-from-the-store-is-kept-once-it-verifies)).** Each such set keeps a tree it built on the first time it reads it from the store, once it verifies.
- **Keep the trees beside a local path or a peer.** There a backup reads them from the destination.

  > **2026-12: beside a peer, specified ([ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)).** Every direct-ship set that names no local path will keep its trees here, a peer among its destinations or not, so that its retention can walk them outside a run. Beside a local path nothing changes.

  > **2026-12: beside a peer, built ([ADR-0232 Amendment 2](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-2-2026-12--1-and-2-are-built)).** The rule this amendment and Amendments 4 and 5 apply is now that a set names no local path. A set beside a peer keeps the trees it ships, those its staging archive held when it is made direct-ship, and each one a run reads from the peer once it verifies.

## Amendment 4 (2026-11) — a staging set of stores alone is told it could ship straight

**Requirements:** FR-DEST-021 (amended: a staging set whose destinations are all stores is named in a notice saying it could ship straight to them and where to change it; once it does, its staging archive's folder trees are copied here with its metadata)

### Context

Since Amendment 1 a new set naming only stores is born direct-ship. A set made before it still stages: it keeps a staging archive of its data on this machine, the copy the owner asked to be rid of. This record left moving such a set to a person, and nothing told the person a set could move.

A set made direct-ship from staging migrates its metadata at its first open (ADR-0046). That copy left the folder trees behind, so the set's backups read them from the store, as Amendment 3 left for any set made direct-ship from staging. Its staging archive holds every tree it wrote.

### Decision

> **2026-12 ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md), specified only).** No set stages: a staging set is converted at upgrade, its staging archive retired by the service once that costs nothing. This notice goes once none remains.

**A notice names each staging set whose destinations are all stores.** It says the set keeps a staging archive of its data here though a backup writes through its stores, and where to change that: "ship straight to destinations" in the set's Other settings. It says the staging archive then stays as a read-only seed until it is retired from the notice that follows. It changes nothing: a person decides the shape. It reads the same on every pass, so an acknowledgement holds, and it is resolved once the set ships straight or names a local path or a peer.

**A set made direct-ship from staging copies its staging archive's folder trees** with its metadata, where it writes through its stores. Its backups read their trees here from the first.

### Consequences

- **A person learns which sets could keep no data here,** and where to change each.
- **A moved set reads no tree from the store.** Once its staging archive is retired, it keeps no data here.
- **The sync after each run still reads the store back** while the staging archive remains, as for any set mid-migration (ADR-0046). That is the store's to answer.

### What this does not do

- **Move a set for the person.** The shape is theirs to choose.
- **Keep the trees of a set made direct-ship before Amendment 3, or healed from a replica.** Each keeps the trees it ships from now on.

  > **2026-11: done ([Amendment 5](#amendment-5-2026-11--a-tree-read-from-the-store-is-kept-once-it-verifies)).** Each keeps a tree it built on the first time it reads it from the store, once it verifies.

## Amendment 5 (2026-11) — a tree read from the store is kept once it verifies

**Requirements:** FR-DEST-021 (amended: a tree a set that keeps its trees has no copy of is kept the first time it is read from a store, once it verifies, and one that does not verify is not kept)

### Context

Amendments 3 and 4 have a set whose stores are all it has keep the trees it ships, and the trees its staging archive held. A set made direct-ship before Amendment 3, or healed from a replica, still has none of the trees it built on here. A tree it never ships again, a folder unchanged since, is read from the store by every backup.

Keeping each tree as it is read would end that, but Amendment 3 answers a read from the copy before any store. A damaged copy kept here would be read for ever, even once the store's object was repaired. That is why keeping trees read from a store was left undone.

### Decision

**A tree a set has no copy of is kept the first time it is read from a store,** where the set keeps its trees. The sink reads the whole blob once from the first store that holds it, into a scratch store under the state directory, and verifies it there.

**Only a tree that verifies is kept.** The check is the sweep's own: the blob is whole and authentic, and it is the blob its key names. A tree that verifies is copied into the metadata store, and the read is answered from the copy. One that does not verify is not kept, and the read is answered from the store as before. An unverified copy is never where a read would find it.

> **2026-12 ([ADR-0232 Amendment 2](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-2-2026-12--1-and-2-are-built)).** In a run, the first destination that holds the tree may be a peer, read over the run's session. The tree is kept on the same check.

### Consequences

- **A set made direct-ship before Amendment 3, or healed from a replica, reads each tree from the store once.** The backup after reads none.
- **The first read of a tree is the whole blob,** where a reader may have asked for a range. It is one request where the reader might have made several.
- **A damaged tree at the store is read from the store until it is repaired there,** as before, and never kept.

### What this does not do

- **Check a copy after it is kept.** A copy damaged on this machine is read as a damaged copy at a local path would be: the reader checks every blob it opens, and a restore reads around what fails.
- **Keep data.** A data blob is still read from the store each time.

## Amendment 6 (2026-11) — a run sends its blobs on to a store beside a local path

**Requirements:** FR-DEST-021 (amended: beside a local path, a direct-ship run sends each blob it lands there on to the set's stores as it goes, never waiting on them; a store that does not take an upload does not hold the run, one that refuses an upload is sent nothing more, and the snapshot and the index are left to the sync after the run)

### Context

Decision 2 leaves a store beside a local path to the sync after the run, so the run never waits on the network. That sync then uploads the whole run's new data in one go, after the run, and the store is behind for as long as that takes. On a large first backup or a slow link that is hours in which the off-site copy lags behind a run that has already ended.

The owner asked for the store to be fed while the run goes on, with the rule that the run never waits on it.

### Decision

1. **Each blob the run lands on a local path is sent on to the store.** One upload at a time per store, in the order the blobs landed, read back from the local path. This is the run's **write-behind** to that store. A blob the local path already held, and so the run did not write, is left to the sync.
2. **Blobs only.** The snapshot, the index and the descriptor are not sent during the run. The sync after the run sends a snapshot only once its blobs are at the store, so a store fed by both still never holds a backup whose blobs it lacks.
3. **The run never waits on it.** When the run ends, the write-behind ends with it, an upload in flight included; a put that is cut off lands whole or not at all (ADR-0012 Amendment 5). What has not reached the store is the sync's to send, as before.
4. **The first failure ends it, and never the run.** The store is sent nothing more for the rest of the run. The failure is kept as the reason in the store's behind detail; the sync after the run meets the store as it would have, and records what it finds.
5. **The store stays behind until the sync,** with a detail saying how many of the run's blobs went up as it went, or why the run stopped sending them. A background run's uploads are paced at the store's transfer limit, as the sync's are.
6. **Only beside a local path.** A blob is read back from the local path the run wrote it to. Beside a peer alone there is nothing to read it back from without a retrieval session beside the run's own, so nothing is sent during the run, and a blob that lands only at a peer, its local path having left the run, ends the write-behind there. A store that cannot be opened before any request, for a defective address, no credential stored, a lapsed signature or a stored credential that no longer reads, is also left to the sync, which says why; none of these fails the run, as none could before the run sent a store anything.

   > **Amended 2026-11 ([Amendment 8](#amendment-8-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-peer-from-a-copy-kept-here)).** Beside a peer alone the run now keeps a copy of each blob it ships, in a bounded room on the machine, and sends it on from there. A run with a local path still reads back from the local path, and keeps no copy.

### Consequences

- **The sync after a run sends what is left:** the blobs the write-behind did not reach, the snapshot and the index. On a link that keeps up, that is a few objects.
- **A store can hold blobs no snapshot names yet,** between the run and its sync, or for good where the run's snapshot never commits. That is the state an interrupted sync leaves, and it is met as one.
- **The requests are counted as the store's,** in the store's request count (ADR-0111), whether the run or the sync made them. An upload cut off at the run's end is a request the store may have received and the count does not hold.

### What this does not do

- **Send the snapshot or the index during the run.** They stay the sync's, for the reason in decision 2.
- **Make the store current at the run's end.** It is behind until the sync, as before. The console's note that a store beside a local path is filled by the sync after each run still holds.

  > **2026-11: the note now says more ([Amendment 7](#amendment-7-2026-11--the-console-says-a-store-beside-a-local-path-is-sent-data-as-each-backup-runs)).** It says a store beside a local path is sent each backup's data as it runs, and the sync after each run sends the rest.
- **Send blobs to a store beside a peer alone.**

  > **2026-11: it does now ([Amendment 8](#amendment-8-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-peer-from-a-copy-kept-here)),** from a copy of each blob kept in a bounded room on the machine.

## Amendment 7 (2026-11) — the console says a store beside a local path is sent data as each backup runs

**Requirements:** FR-DEST-021 (amended: the console's storage shape note says a store beside a local path is sent each backup's data as it runs, without the backup waiting on it, and one beside a peer alone is filled by the sync after each run)

### Context

Amendment 1 gave the console a note saying what each shape does, and it said a store beside a local path or a peer is filled by the sync after each run. Since [Amendment 6](#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path) that holds only beside a peer alone. Amendment 6 left the note as it was, since a store is still behind until that sync, but a person choosing a shape is not told that the run sends the store anything.

### Decision

**The note says each case.** Beside a local path, a store is sent each backup's data as it runs, without the backup waiting on it, and the sync after each run sends the rest. Beside a peer alone, a store is filled by the sync after each run, from what the run shipped. The sentence on a set whose only destinations are stores is unchanged.

> **Amended 2026-11 ([Amendment 8](#amendment-8-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-peer-from-a-copy-kept-here)).** Beside a peer alone, the note now says a store is sent each backup's data as it runs too, from a copy this machine keeps until the store has it, in a bounded room, and that the sync after each run reads back from the peer what finds no room.

**The store's row needs nothing new.** The destination card already shows a behind row's detail, and since Amendment 6 that detail says how many of the run's blobs went up as it went, or why the sending stopped.

**Amendment 6's pacing is held by a test.** Its decision 5 paces a background run's uploads at the store's transfer limit, and nothing tested it. Now a test does: with a limit on the store, a scheduled run's uploads go through the store's limiter, and a person's run adds nothing to it (NFR-PERF-013).

### Consequences

- **A person choosing a shape reads what a store is sent during a backup,** and when it is current.

### What this does not do

- **Say in the note how far behind a store is.** That is the destination card's, from the row's detail.

## Amendment 8 (2026-11) — a run sends its blobs on to a store beside a peer, from a copy kept here

**Requirements:** FR-DEST-021 (amended: beside a peer alone, a direct-ship run keeps a copy of each blob it ships in a bounded room on the machine and sends it on to the set's stores from there as it goes, never waiting on them, and deletes each copy once the stores have it; a blob that finds the room full, or a volume at its floor, is left to the sync after the run, which reads it from the peer; the console's note says so)

### Context

[Amendment 6](#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path) sends a store beside a local path each blob as the run lands it, read back from the local path. Beside a peer alone there was nothing on this machine to read a blob back from, so the store was sent nothing during the run. Since [ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md) the sync after the run reads each blob back down from the peer and sends it on. Each blob then crosses the peer's link twice, and the store lags the whole run.

The owner chose a bounded room on the machine: the run keeps a copy of each blob until the store has it.

### Decision

1. **Beside a peer alone, the run keeps a copy of each blob it ships.** Where the run writes to no local path and to at least one peer, and the set has a store beside them, each blob that lands at the peer is also written to a room under the state directory (`write-behind/<set id>`). The store's write-behind reads it back from there, as it reads from a local path under Amendment 6, and is otherwise unchanged: one upload at a time, blobs only, paced at the store's limit for a background run, its first failure ending it and never the run.
2. **The room is bounded.** A blob is kept while the room holds less than its capacity, 1 GiB, so the room holds at most that and the blobs being kept at that moment. Room is taken before a copy is written, so blobs kept at once cannot each find it empty. A blob is not kept where the volume under the state directory is at the floor a destination keeps (FR-DEST-010), or where writing the copy fails.

   > **2026-12 ([Amendment 9](#amendment-9-2026-12--the-write-behind-rooms-size-is-a-setting)).** The capacity is the installation's `write_behind_room`, and 1 GiB where it names none.
3. **A copy goes once every store has it,** and its room is freed for the blobs after it. Every copy still in the room at the run's end goes with the room, and a room a crashed run left is emptied before the next run keeps anything.
4. **A blob that finds no room is the sync's.** It is counted, the blobs after it are still kept and sent where room has freed, and the store's behind detail says how many found no room. The sync after the run reads them from the peer (ADR-0198).
5. **The run waits on the copy, never on the store.** Writing the copy is a local write, beside the run's own write to the peer. The store's upload is behind it, as under Amendment 6.
6. **The console's note says so.** Beside a peer alone, a store is sent each backup's data as it runs too, from a copy this machine keeps until the store has it, in a bounded room; the sync after each run reads back from the peer what finds no room.

### Consequences

- **A blob crosses the peer's link once,** where the room holds it until the store has it. On a store that keeps up, the room holds a few blobs at a time.
- **The machine holds up to 1 GiB more during a run** beside a peer alone, under the state directory, and nothing after it.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--the-write-behind-rooms-size-is-a-setting)).** Up to the room the installation sets, 1 GiB where it sets none.
- **The store is still behind until the sync,** which sends the snapshot and the index, and whatever found no room or went unsent when the run ended.
- **The sync still reads from the peer** when the peer is the only whole copy by the ledger. A store the run sent every blob is still behind until the peer answers, though it holds all the blobs, because the ledger does not count what the write-behind sent.

  > **2026-11 ([ADR-0198 Amendment 1](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-1-2026-11--a-destination-that-holds-every-blob-is-brought-current-without-the-peer)).** It no longer waits for the peer. With the peer away, the sync asks the store's own listing whether it holds every blob the set's index locates, and if it does, brings it current from the metadata here.

### What this does not do

- **Let a person set the room's size.** It is a fixed 1 GiB. A test sets it through the service's options.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--the-write-behind-rooms-size-is-a-setting)).** Done in the configuration file. The service's settings and the console do not set it yet.

  > **2026-12 ([Amendment 10](#amendment-10-2026-12--the-room-is-set-through-the-service)).** Done through the service's settings too, which the CLI's `settings` verb and the console's settings card use.
- **Keep a copy where the run writes to a local path.** The write-behind reads from the local path, as under Amendment 6.
- **Count the store whole on the write-behind's word.** A store sent every blob of a run that was whole before it holds the new snapshot's closure, and the sync could then copy the snapshot without reading the peer; the ledger does not record what the write-behind sent, so it does not.

  > **2026-11 ([ADR-0198 Amendment 1](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-1-2026-11--a-destination-that-holds-every-blob-is-brought-current-without-the-peer)).** Still not on its word: on the store's own listing, which covers a blob the run reused and so never sent.

## Amendment 9 (2026-12) — the write-behind room's size is a setting

**Requirements:** FR-DEST-021 (amended: the room's size is the installation's `write_behind_room`, 1 GiB where it names none, and a room of nothing keeps no copy)

### Context

Amendment 8 fixed the write-behind room at 1 GiB and recorded as not done that a person could set it; only a test could, through the service's options. A machine with little room under its state directory has no way to keep the run from taking a gigabyte there. A machine with a slow store and space to spare has no way to keep more of the run's blobs for the store, rather than leave them to a sync that reads them back from the peer.

### Decision

1. **The room's size is the installation's `write_behind_room`.** It is a size in the configuration file, such as `256 MiB` or `4 GiB`, beside the background limits. Installation-wide, because the room's volume is the state directory's, whatever set the run is for. A run opens its room at that size. A test's override still wins over it.
2. **Absent means 1 GiB**, the size Amendment 8 fixed. That is what every file written before schema 13 says by not mentioning it. The configuration moves from schema 12 to 13 with nothing to migrate, because unknown fields are refused, and a schema-13 file handed to an older build must be refused by name.
3. **A room of nothing keeps no copy.** `0 B` is a size. Every blob then finds the room full, nothing goes up with the run, and the sync after it fills the store from the peer, as before Amendment 8.
4. **The grammar is a whole number and a binary unit,** B, KiB, MiB, GiB or TiB, strict with the defect named, as the byte rates are (`Application/ByteSize`). A decimal unit is refused with the binary one named rather than guessed: the two readings differ by up to ten percent at TiB. A file that names a room this build cannot read is refused at load and at save, naming `write_behind_room`.

### What this does not do

- **Set it through the service or the console.** The service's settings command keeps whatever the file says, and does not change it. The console does not show it.

  > **2026-12 ([Amendment 10](#amendment-10-2026-12--the-room-is-set-through-the-service)).** Done: `update_service_settings` sets it and `service_settings` answers it, on the terms of the installation's other settings, and the CLI and the console's settings card carry it.
- **Carry it in the diagnostic bundle.** The bundle states the background limits and not the room.

  > **2026-12 ([Amendment 10](#amendment-10-2026-12--the-room-is-set-through-the-service)).** Done: the bundle's copy of the configuration names the room beside the background limits.
- **Size the room per set.** One room size serves every set's run.

**Built:** `Application/ByteSize`, `Application/ClientConfiguration` (schema 13) and `Agent/DestinationShipSink`. The tests:

- `Application.Tests/WriteBehindRoomSettingTests`: the grammar reads a whole number of binary units, zero included, keeps its text, refuses what does not read and a decimal unit with the binary one named, and refuses a size too large to represent; the setting round-trips, is written only when set, is refused by name at load and at save, and a schema-12 file loads with none; the schema rises to 13.
- `Hosts.Tests/StoreBesideAPeerTests`: the room the configuration names, with no test override, is the room the run keeps; with `0 B` nothing goes up with the run and the store is behind until the sync.
- `Application.Tests/CpuShareTests`: its pin on schema 12 now holds "at least 12".

Eight mutants were killed: the sink ignoring the setting, the validation dropped, schema 12 not migrated, TiB read as GiB, a decimal unit not named, the overflow unchecked, the text kept untrimmed, and the parsed room ignored.

## Amendment 10 (2026-12) — the room is set through the service

**Requirements:** FR-SVC-021 and FR-DEST-021 (amended: the room is read and set through the command contract with the installation's other settings, on the same terms, and the diagnostic bundle carries it)

### Context

Amendment 9 made the room's size a setting in the configuration file, and recorded as not done that the service, the console or the diagnostic bundle carried it. The installation's other settings have been read and set through the service since contract 1.44 ([ADR-0037](0037-configuration-over-the-command-contract.md) Amendment 1, FR-SVC-021): the background window, the background read limit, the pool's width and, since contract 1.98, the background CPU limit ([ADR-0200 Amendment 1](0200-the-background-cpu-limit.md#amendment-1-2026-11--the-limit-is-set-through-the-service)). A person who works from the console had no way to shrink the room on a machine short of space under its state directory. A bundle sent about a store left behind by a run did not say how much room that run had.

### Decision

1. **`update_service_settings` gains `write_behind_room`, and `service_settings` answers it** (contract 1.101), on the terms the CPU limit set:
   - **Null keeps** what the file says. That is what a pre-1.101 client's request says by never naming it, so an older console's save does not remove a room it cannot see.
   - **An empty text clears** it, back to 1 GiB, the default.
   - **A value is judged with the others** before anything is written, by `Application/ByteSize`, the parser the configuration load uses. A refusal names `write_behind_room`, never the file's path, and lands nothing else in the request. A decimal unit is refused with the binary one named, as at load.
   - **A set room is stored as the parser read it**, trimmed, and said back. `0 B` is a room, and keeps no copy.
   - **The answer is the room as the file states it**, and null where it names none, which is 1 GiB.
2. **It takes effect from the next run that keeps one.** A run opens its room as it starts sending to its stores, so a run under way keeps the room it opened. The change's line says so.
3. **The surfaces carry it.**
   - The CLI's `settings` verb shows the room, `1 GiB (the default)` where none is set, and `--write-behind-room` sets it.
   - The console's settings card has a field for it, labelled as kept for stores beside a peer, its placeholder naming the default and `0 B` for none, and sends it with the others. An emptied field is sent empty, so it clears.
   - The diagnostic bundle's copy of the configuration names the room beside the background limits, null where none is stated.

### What this does not do

- **Size the room per set.** As under Amendment 9, one size serves every set's run.
- **Resize a room a run has open.** A run under way keeps the room it opened until it ends.

**Built:** `Api/Commands.cs` and `Api/Results.cs` (contract 1.101), `Agent/ServiceCommandHandler.Configuration.cs`, `Agent/DiagnosticBundle`, `Cli/CliApplication` (the `settings` verb's `--write-behind-room`) and `Web/wwwroot/app.js` (the settings card). The tests:

- `Api.Tests/ConfigurationContractTests`: the contract is 1.101, and `write_behind_room` crosses under its wire name on the update and the answer; a pre-1.101 request reads as null, which keeps, and a pre-1.101 answer as none stated.
- `Hosts.Tests/ServiceSettingsCommandTests`: a room is saved as the parser read it and said back; a request that leaves it out keeps it, and an empty one clears it back to 1 GiB; an unreadable room, a decimal unit among them, is refused naming the field and not the file, with nothing else in the request landing.
- `Hosts.Tests/ClientModeTests`: the `settings` verb shows the room, the default where none is set, sets it with `--write-behind-room`, and refuses a decimal unit.
- `Hosts.Tests/DiagnosticBundleTests`: the bundle's configuration names the room, null where none is stated.
- `Web.Tests/SettingsRelayNamesTests` and `Web.DomTests/ConfigEditingDomTests`: the console relays the room and its card sends it.

Nine mutants were killed: the update ignoring the room, its validation dropped, the answer dropping it, the room stored untrimmed, the CLI not showing it, the CLI not sending it, the bundle dropping it, the clearing line wrong, and the console not sending it.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first, against the in-process S3 and Azure stores. |
| 2026-11 | Amended | [Amendment 1](#amendment-1-2026-11--a-new-sets-shape-follows-its-destinations): a new set that names no shape is born direct-ship where it names a local path or every destination it names is a store, and staging where a peer is all a run could ship to; the console's new set follows the same rule until the person sets it (before, it was always direct-ship), and its Storage shape note says a set of stores alone is written through as it runs. `Agent/ServiceCommandHandler`; `Hosts.Tests/DirectShipTests`; `Web.DomTests/NewSetWizardDomTests` |
| 2026-11 | Amended | [Amendment 2](#amendment-2-2026-11--a-set-adopted-from-a-store-ships-straight-to-it): a set adopted from a store is adopted direct-ship, as from a local path or a peer; only the archive's metadata is copied to the machine, with no staging archive and no data, and the preview and the answer say the set ships straight to the store. ADR-0091 Amendment 1 decision 6, ADR-0093 decision 5 and ADR-0061 §3 amended (related). `Agent/ServiceCommandHandler.Adoption.cs`; `Hosts.Tests/ObjectStoreAdoptionTests` |
| 2026-11 | Amended | [Amendment 3](#amendment-3-2026-11--a-store-only-set-keeps-its-folder-trees-on-the-machine): a set whose stores are all it has keeps a copy of each metadata blob it ships in its metadata store, reads its folder trees there, deletes a copy before the stores' object and never lists it; whether a blob is held is still asked of the stores; a set adopted from a store copies the archive's metadata blobs too. `Agent/DestinationShipSink`; `Agent/ServiceCommandHandler.Adoption.cs`; `Hosts.Tests/ObjectStoreDestinationTests`; `Hosts.Tests/ObjectStoreAdoptionTests` |
| 2026-11 | Amended | [Amendment 4](#amendment-4-2026-11--a-staging-set-of-stores-alone-is-told-it-could-ship-straight): a notice names each staging set whose destinations are all stores, says it could ship straight to them and where to change that, and is resolved once the set ships straight or names a local path or a peer; a set made direct-ship from staging copies its staging archive's folder trees with its metadata. ADR-0046 amended (related). `Agent/StagingCouldShipWatch`; `Agent/Scheduler`; `Agent/ServiceRuntime`; `Hosts.Tests/ObjectStoreDestinationTests` |
| 2026-11 | Amended | [Amendment 5](#amendment-5-2026-11--a-tree-read-from-the-store-is-kept-once-it-verifies): a tree a set that keeps its trees has no copy of is read whole from the store once, verified by the sweep's own check in a scratch store, and kept only if it verifies; one that does not is not kept, and the read is answered from the store. `Agent/DestinationShipSink`; `Agent/ServiceRuntime`; `Repository/VerifyEngine`; `Hosts.Tests/ObjectStoreDestinationTests` |
| 2026-11 | Amended | [Amendment 6](#amendment-6-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-local-path): beside a local path, a direct-ship run sends each blob it lands there on to the set's stores as it goes, one at a time and in order, read back from the local path, never waiting on them; the snapshot and the index are left to the sync after the run; the first failure ends it and never the run; the store is behind until that sync, saying what went up or why it stopped. ADR-0091 decision 5 and ADR-0093 decision 5 amended (related). `Agent/StoreWriteBehind`; `Agent/DestinationShipSink`; `Hosts.Tests/ObjectStoreDestinationTests` |
| 2026-11 | Amended | [Amendment 7](#amendment-7-2026-11--the-console-says-a-store-beside-a-local-path-is-sent-data-as-each-backup-runs): the console's storage shape note says a store beside a local path is sent each backup's data as it runs, without the backup waiting on it, and the sync after each run sends the rest; beside a peer alone, it is filled by the sync after each run. A test holds Amendment 6's pacing: a scheduled run's uploads go through the store's transfer limit and a person's do not. ADR-0074 §5 amended (related). `Web/wwwroot/app.js`; `Web.DomTests/NewSetWizardDomTests`; `Hosts.Tests/ObjectStoreDestinationTests` |
| 2026-11 | Amended (related) | [ADR-0198](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md): beside a peer alone, the sync after each run fills the store from the peer, over the retrieval session, and leaves it behind while the peer does not answer; before, it sent the snapshots without their blobs. |
| 2026-11 | Amended | [Amendment 8](#amendment-8-2026-11--a-run-sends-its-blobs-on-to-a-store-beside-a-peer-from-a-copy-kept-here): beside a peer alone, a direct-ship run keeps a copy of each blob it ships in a bounded room under the state directory, 1 GiB, and sends it on to the set's stores from there as it goes; each copy is deleted once every store has it and the room at the run's end; a blob that finds the room full, or the volume at its floor, is left to the sync, which reads it from the peer, and the store's behind detail counts it; the console's note says so. Amendments 6 and 7 and decision 2 noted. `Agent/WriteBehindRoom`; `Agent/StoreWriteBehind`; `Agent/DestinationShipSink`; `Web/wwwroot/app.js`; `Hosts.Tests/StoreBesideAPeerTests`; `Hosts.Tests/WriteBehindRoomTests`; `Web.DomTests/NewSetWizardDomTests` |
| 2026-11 | Amended (related) | [ADR-0198 Amendment 1](0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-1-2026-11--a-destination-that-holds-every-blob-is-brought-current-without-the-peer): a store the run sent every blob no longer waits behind for the peer; the sync asks the store's own listing whether it holds every blob the index locates, and brings it current from the metadata here. Amendment 8's consequence and "does not do" noted. |
| 2026-11 | Noted (erratum) | The three reasons a remote-only set keeps a local copy were cited as ADR-0058 §8, which is that record's rule that a peer holding the only copy is not claimed verified; they are its §9, and the context now says so. Nothing decided here changes |
| 2026-12 | Amended | [Amendment 9](#amendment-9-2026-12--the-write-behind-rooms-size-is-a-setting): the write-behind room's size is the installation's `write_behind_room`, a size in binary units, 1 GiB where it names none and none at `0 B`; the configuration moves to schema 13 with nothing to migrate. Amendment 8's decision 2, consequence and gap noted. `Application/ByteSize`; `Application/ClientConfiguration`; `Agent/DestinationShipSink`; `Application.Tests/WriteBehindRoomSettingTests`; `Hosts.Tests/StoreBesideAPeerTests` |
| 2026-12 | Amended | [Amendment 10](#amendment-10-2026-12--the-room-is-set-through-the-service): contract 1.101 sets the room through the service with the installation's other settings — null keeps, empty clears back to 1 GiB, judged whole and refused naming the setting — and the CLI's `settings` verb, the console's settings card and the diagnostic bundle carry it. Amendment 8's gap and Amendment 9's two gaps noted. `Agent/ServiceCommandHandler.Configuration.cs`; `Agent/DiagnosticBundle`; `Cli/CliApplication`; `Web/wwwroot/app.js`; `Hosts.Tests/ServiceSettingsCommandTests`; `Api.Tests/ConfigurationContractTests`; `Hosts.Tests/ClientModeTests`; `Hosts.Tests/DiagnosticBundleTests` |
| 2026-12 | Noted | Amendment 3's rule widened by [ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md), specified only: every direct-ship set that names no local path will keep a copy of each metadata blob it ships, a peer among its destinations or not. |
| 2026-12 | Amended (related) | [ADR-0232 Amendment 2](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-2-2026-12--1-and-2-are-built) built that widening. Amendments 3 to 5 now apply where a set names no local path (`Agent/DestinationShipSink`, `Agent/ServiceRuntime`), and a run keeps a tree it reads from a peer once it verifies. Scoped notes at Amendments 3 and 5. |
| 2026-12 | Superseded in part | Amendments 1 and 4 superseded by [ADR-0233](0233-every-set-ships-straight-to-its-destinations.md), specified only: every new set is born direct-ship, and a staging set is converted at upgrade rather than named in a notice. |
| 2026-12 | Amended (related) | Amendment 4's notice is no longer raised: every set is converted before it could be, by [ADR-0233 Amendment 12](0233-every-set-ships-straight-to-its-destinations.md#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent), and one still standing is resolved by a pass. `Agent/StagingCouldShipWatch`; `Hosts.Tests/StagingConversionTests` |
