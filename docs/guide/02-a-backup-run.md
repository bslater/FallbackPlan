# 2. A backup run, step by step

[Guide](README.md) · [1. The pieces](01-the-pieces.md) · **2. A backup run** · [3. What a backup is made of](03-what-a-backup-is-made-of.md) · [4. Destinations](04-destinations.md) · [5. History](05-history-and-deletion.md) · [6. Getting files back](06-getting-files-back.md) · [7. Day to day](07-day-to-day.md)

A backup run turns the folders of one set into one new **snapshot** at each of the set's destinations. It happens in ten steps. The first seven happen on your computer, inside the service. The next two happen at the destinations. The last keeps the destinations in step afterwards.

![The ten steps of one backup run: start, walk, read and split, name and deduplicate, compress, seal, pack, ship, publish, and check and catch up](figures/backup-run.svg)

## 1. Start

A run starts when:

- the set's **schedule** falls due;
- the set has a schedule and its **full walk** falls due, unless a backup of the set has started since;
- you press **Back up now**, or run `fallbackplan backup --set <name>`;
- you save a new set, which queues its first backup at once.

A run that comes due while the service is stopped is not repeated for every time it missed: the missed times collapse into one run.

Up to two sets back up at once by default, and one set never runs twice at the same time. Which work goes first, and when a backup steps aside for more important work, is in [chapter 7](07-day-to-day.md#which-work-goes-first).

**Before reading a single file,** the run checks that every folder exists and which destinations it can reach:

- **Some destinations are reachable.** The run goes ahead. Each one it cannot reach is named, and caught up after it comes back.
- **None is reachable, and the schedule started the run.** The run is **Skipped**. It reads nothing, records no failure, names each destination and why, and the next try is the next scheduled time.
- **None is reachable, and you started the run.** It is refused, and each destination is named with the reason.

A run writes to the destinations that already hold a full backup of the set. A destination that has not yet had its first full copy, or that has fallen behind, is brought up to date by the sync that follows ([chapter 4](04-destinations.md#keeping-each-copy-honest)).

Before anything is uploaded, the run writes a **write intent** at each destination. It names the blobs the run is about to make, so nothing that cleans up a destination can remove them while the run is still writing.

## 2. Walk

First a quick **counting pass** reads only names and sizes, so the progress bar has something to measure against. Then the run **walks** the folders:

- Exclusions are applied as it goes, so an excluded folder is never entered.
- A symbolic link is kept as a link; the walk never follows it.
- Where the operating system can say which folders changed, only those folders, and the folders above them, are visited. Every other folder's listing is taken from the last snapshot as it was. Windows reads the volume's change journal, macOS reads its file-system event history, and Linux has the service watch the folders while it runs.
- A **full walk** visits every folder. It happens on a set's first backup, when the full-walk interval falls due (once a week by default), when you ask for one, and whenever the change record cannot be trusted. On Linux the first backup after the service starts is always a full walk, because nothing watched the folders while it was stopped.
- When the full-walk interval falls due, a set with a schedule starts a backup for it, unless one has started since. If that backup fails, the set's next backup walks in full instead. A set backed up only when you ask walks in full at its next backup.
- To ask for a full walk, press **Walk every folder** on the set, or run `fallbackplan backup --set <name> --walk-all`. Unlike a full backup (**Full…**, or `--full`), it reads no file that has not changed.

What the operating system reports is only a hint. For each file the walk still decides for itself:

| The file is… | When | What happens |
|---|---|---|
| **Reused** | Same path, identity, size, modification time and metadata as last time | Nothing is read. The new snapshot points at the same file-version record. |
| **Inherited** | Renamed, or only its permissions changed | A new file-version record, but the content is not read again. |
| **Captured** | Anything else: new, or its content changed | Read, as below. |

## 3. Read and split

Each captured file is read as it is on disk at that moment. If a file changes while it is being read, it is read again. A file that cannot be read at all is listed in the snapshot's **error manifest**, and the backup carries on and reports it. A cloud-synced file that is only a placeholder on this computer is fetched, unless the set says to leave such files to their provider.

The content is cut into **segments** of 1 MiB; only a file's last segment is shorter. The holes in a sparse file are recorded as holes, not stored as zeroes. Small files are read several at a time.

![One file through the pipeline: a 3.4 MiB file cut into four segments, each fingerprinted; one already stored is only referenced; the rest are compressed, sealed and packed into a blob; the file-version manifest lists the four fingerprints in order](figures/one-file.svg)

## 4. Name and deduplicate

Each segment is fingerprinted. Its SHA-256 hash never leaves your computer; what is stored, and what the backup refers to, is a keyed fingerprint made from it, which says nothing about the content to anyone without your keys.

If an earlier snapshot of the same set already stored a segment with that fingerprint, the new snapshot simply refers to it, and it is not stored again. This is why a backup after the first is small: only segments that are new to the set are stored. Deduplication works within a set, not across sets.

## 5. Compress

Each new segment is compressed with Zstandard. A segment that compression would shrink by less than 5 % (a photo, a video, an archive) is kept as it is.

## 6. Seal

Each segment is encrypted with AES-256-GCM, under a key of its own. That key is sealed so that only your passphrase can open it: the service can write a segment but can never read it back. The result is a **segment record**.

Records are also **padded** to one of a fixed set of lengths, at most 12 % longer, so a record's exact size does not give away what it holds. A full 1 MiB segment that did not compress is left at its length.

The folder listings and file records the snapshot needs are sealed into records the same way, under a key the service does hold.

## 7. Pack

Records are gathered into **blobs** in the spool on your computer: about 64 MiB each, never more than 256 MiB, and never open longer than 15 minutes. A record is never split across two blobs. Each blob ends with a footer that describes what it holds, so a blob can be read even with nothing else to go on.

## 8. Ship

Each finished blob is sent to the destinations: first to the one with the highest priority, then to all the others at the same time. The spool lets go of a blob once every destination has confirmed it holds it, so your computer never accumulates a copy of the backup.

An object store that sits beside a disk or a peer takes each blob as the run goes. That is called **write-behind**, and it never slows the run down. The snapshot itself follows in the sync after the run.

A destination that fails part-way is dropped from the run and named, and caught up later. The run fails only when every destination has failed.

## 9. Publish

A snapshot comes into being in a fixed order at each destination:

![The order of publication: write intent, blobs, index deltas, signed snapshot, intent retired. A run cut short before the signed snapshot leaves no snapshot and earlier backups untouched](figures/publication.svg)

1. the **write intent** (step 1);
2. the **blobs**, each confirmed by the destination;
3. the **index deltas**, which record where each new record now lives;
4. the **signed snapshot**, which names everything the backup needs;
5. the intent is retired, and the catalogue on your computer is updated.

Nothing refers to a blob until the blob is safely at that destination. So there is no such thing as a half-written backup. If the run is cut short before step 4, by a crash, a power cut or a lost connection, there is no new snapshot and every earlier one is untouched. The blobs already sent stay protected by the intent. Once step 4 is done, the snapshot is complete at that destination and can be restored from it alone.

The job's progress bar holds at 99 % until this step is done, so 100 % always means a snapshot exists.

## 10. Check and catch up

After the run, and on every pass of the service's scheduler:

- a **sync** brings any destination that is behind up to the newest backup;
- **read-back proof** reads a sample of each destination's copy back and checks it;
- a **deep sweep** now and then re-reads all of a destination's copy;
- a **restore drill** now and then restores a few files from one destination as a stranger would;
- the **offline warning** is raised for a destination that has not answered for too long.

[Chapter 4](04-destinations.md#keeping-each-copy-honest) covers each of these.

Next: [3. What a backup is made of](03-what-a-backup-is-made-of.md)
