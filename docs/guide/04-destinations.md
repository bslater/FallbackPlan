# 4. Destinations

[Guide](README.md) · [1. The pieces](01-the-pieces.md) · [2. A backup run](02-a-backup-run.md) · [3. What a backup is made of](03-what-a-backup-is-made-of.md) · **4. Destinations** · [5. History](05-history-and-deletion.md) · [6. Getting files back](06-getting-files-back.md) · [7. Day to day](07-day-to-day.md)

A **destination** is a place a set's backups go. Each one holds a whole, encrypted repository for every set that names it, and can restore everything on its own. A set can name several, and should: each kind protects against something different.

## The kinds

| Kind | Protects against | Notes |
|------|------------------|-------|
| `local-path`: a folder on another disk | The disk your files are on failing, or a file deleted by mistake | Fast. Unplugging a removable disk is expected; see [while one is away](#while-a-destination-is-away). A destination with less than 64 MiB free reads **unavailable**. |
| `s3` or `azure-blob`: an object store | Losing the whole computer, or the building it is in | Every write creates a new object, and nothing is ever overwritten. Status shows what the store was asked over the last 30 days, request by request, as the store bills them. |
| `peer`: another computer running FallbackPlan | Losing the computer or the building, without paying a provider | A friend's computer, an office, a second home. The peer holds sealed objects and nothing that opens them. |

## Where a local destination may be

A local destination must be on a **different physical disk** from every folder the set backs up. A copy on the same disk does not survive that disk failing, so choosing one is refused, and the refusal says why.

![Four candidate disks: disk 1 holds your folders and is refused; disk 2, an external drive, is accepted; a volume spread over disks 1 and 2 is refused; a network share mounted as a folder is refused because its disk cannot be named](figures/local-placement.svg)

- **A volume spread over several disks** counts as all of them, and is refused if any of them holds one of the set's folders.
- **A disk that cannot be identified is refused:** a network share mounted as a folder, a virtual disk, a disk image or a memory file system. Use a peer or an object store for a copy somewhere else.
- **Only the choosing is checked.** A destination already in use keeps backing up, and its status warns if it shares a volume with one of the set's folders. FallbackPlan never stops a backup to make a point.

## One run, several destinations

Content goes only to the destinations. The backup's metadata goes to them and also to this computer's metadata store.

![The spool on this machine sends each blob first to the highest-priority destination, a backup disk, then to an office peer and a bucket together; the bucket takes blobs by write-behind; an unplugged travel disk is skipped and caught up later](figures/fan-out.svg)

- **Priority decides the order.** Each blob goes first to the destination with the highest priority, then to all the others at the same time.
- **An object store beside a disk or a peer takes blobs as the run goes** (**write-behind**), without slowing the run, and gets the snapshot itself in the sync after the run. Where the set has only object stores, the run writes to them directly. Where the set has a peer and no disk, blobs for the object store wait in a bounded **write-behind room** on this computer, 1 GiB by default.
- **A destination that cannot be reached is skipped,** marked **behind** with a reason, and caught up by the sync after it comes back.
- **A destination added to an existing set** reads **awaiting seed**. Runs pass it by, and it is filled at once from the set's other destinations.

## While a destination is away

A laptop and its backup disk are often apart, and a peer can be switched off for days. FallbackPlan treats that as normal, not as a stream of failures.

![Nine days in the life of a laptop whose only destination is away: day 0 backs up; days 1 to 8 are skipped, not failed; after seven days a warning shows on the console and one email is sent; on day 9 the disk answers, the sync catches it up and the warning clears](figures/offline.svg)

- **Some destinations reachable:** the run goes ahead to those, and the others read **unavailable** until they come back.
- **None reachable, scheduled run:** the run is **Skipped**. It reads nothing, records no failure, and names each destination and why.
- **None reachable, you pressed Back up now:** the run is refused, and each destination is named with the reason.
- **Away too long:** each destination has an **offline warning** time, 7 days by default. Once a destination has not answered for longer than that, the console shows a warning naming it, how long it has been away, and the sets that use it. If email is set up, one message is sent ([chapter 7](07-day-to-day.md#email)).
- **Back again:** the next sync catches it up, and the warning clears by itself.

Time away counts from the latest of three moments: when the destination was first seen, when a probe last reached it, and when a sync last succeeded. You can change the warning time in the console's destination form, with `fallbackplan destination-settings`, or in the configuration file as `offline_warning_days`.

## Peers

A **peer** is another computer running FallbackPlan that holds your backups, and perhaps you hold some of its.

- **Pairing:** both screens show the same six-character code and both people approve it, or one side issues a one-time invitation that the other enters. Which way the storage goes is approved too.
- **The storing side sets the terms:** how much it will hold (0 means no limit), when it will accept work, and the least it will keep. Its storage path is never sent over the network.
- **What a peer can see:** sealed objects, their sizes and counts, and when they arrive. No key, no file name, no path.
- **A peer deletes only on a signed instruction,** and never below the floor it set. It signs a **deletion receipt** for what it deleted.
- **Each push ends with a signed replication receipt** saying what the peer committed and holds, filed by both sides. It is the only evidence on which a peer is counted complete.
- **The link** is TLS 1.3, each side proving its identity with its own signing key. Each step of opening a connection has 30 seconds; a peer that cannot be reached within that reads **not reachable**.
- **Space:** a run that ships to a peer stops before it would pass the room the peer said it has, and a warning appears when less than a tenth of the peer's quota is left. If the link drops mid-blob, that blob is sent again from its start.

## Object stores

- **Credentials** (an access key, an account key or a shared access signature) are entered in the console or with `fallbackplan destination-credentials`. They travel encrypted to the service and are kept where only the service can read them, never in the configuration file. A shared access signature gets a notice 14 days before it expires.
- **Archival tiers:** FallbackPlan never moves objects into an archival tier, but a provider's lifecycle rule may. A restore plan names anything held only in an archival tier. If a lifecycle rule archives the repository's metadata, nothing can be restored from that store until it is brought back, and status says so.
- **A store that cannot be reached, is too busy or is full** reads **unavailable**. A store's quota stops writes with a notice.

## Keeping each copy honest

A backup nobody checks is a hope. Every destination is checked, all the time, at a pace that costs little.

![A month at a local-disk destination of a set that backs up nightly: a sync with proof every night, a deep sweep every 7 days, a restore drill on day 30, and a repair on the day damage was found](figures/checks.svg)

| Check | What it does | How often, by default |
|-------|--------------|-----------------------|
| **Sync** | Brings a destination that is behind up to the newest backup. It copies only from a source that holds the newest backup whole. A destination reads **in-sync** only once it holds everything that backup needs. | Every pass of the scheduler, and right after a run you started |
| **Read-back proof** | Reads back a rotating sample of 16 objects, and up to 256 blobs of the newest backup, and checks each against its seal. Once every blob of the newest backup has been read back, that backup is the destination's **proven backup**. | With every sync |
| **Deep sweep** | Re-reads every blob the destination holds and checks each against its seal. | Every 7 days at a local disk; at a peer or object store only if you set an interval |
| **Repair** | Replaces a damaged object with a copy proven sound from another destination: other local disks first, then object stores, then peers. With no sound copy anywhere, the damage is kept, the destination reads **failed**, and the snapshots affected are named. | When damage is found |
| **Restore drill** | Restores a few files from one destination's copy, opened as a stranger would open it ([chapter 6](06-getting-files-back.md#restore-drills)). | Every 30 days at a local disk; at a peer or object store only if you set an interval |

At a peer, proof reads the blobs and the newest snapshot record back over the link, because this computer holds no copy of the content to compare against. A proof older than 7 days (30 for a peer) raises a warning rather than a failure.

Next: [5. History and deletion](05-history-and-deletion.md)
