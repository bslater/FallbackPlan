# 1. The pieces

[Guide](README.md) · **1. The pieces** · [2. A backup run](02-a-backup-run.md) · [3. What a backup is made of](03-what-a-backup-is-made-of.md) · [4. Destinations](04-destinations.md) · [5. History](05-history-and-deletion.md) · [6. Getting files back](06-getting-files-back.md) · [7. Day to day](07-day-to-day.md)

## What runs on your computer

| Piece | Program | What it does |
|-------|---------|--------------|
| **The service** | `fallbackplan-agent` | Does all the work: backs up, syncs destinations, checks copies, applies retention and restores. It runs in the background with no window, and keeps working with nothing else open. |
| **The console** | `fallbackplan-web` | A web page on your own computer for everything you do by hand. It asks the service; it does no backing up itself. |
| **The command line** | `fallbackplan` | The same requests as the console, for scripts and terminals. |
| **The recovery tool** | `fallbackplan-recover` | Stands alone. With your passphrase it reads a destination's copy directly, with no service, no catalogue and no state ([chapter 6](06-getting-files-back.md#if-the-computer-is-lost)). |

The service keeps its own records in a **state directory**: the configuration file, a **metadata store** for each set, the **catalogue**, the **spool** where blobs are built, notices, and the credentials for object stores. It keeps no copy of your files there. [Chapter 3](03-what-a-backup-is-made-of.md#what-stays-on-this-machine) says what each of those holds.

Only people logged in to this computer can reach the service, through a local socket or, on Windows, a named pipe. On Windows that means the service's own account and the computer's administrators.

## A backup set

A **backup set** is what you configure: one named collection of folders, with the rules for backing it up.

![A backup set named Documents, with its folders, exclusions, destinations, schedule, full walk, retention and priority; each of its three destinations holds a whole repository for it](figures/backup-set.svg)

| Field | What it says |
|-------|--------------|
| **Folders** | The folders to back up, on any drive. A selection filter can narrow them, and an exclusion always wins over both. |
| **Destinations** | Where its backups go: one or more. [Chapter 4](04-destinations.md) covers them. |
| **Schedule** | When it backs up on its own: `every 6h`, `every 1d`, `daily at 02:00`. Empty means only when you ask. |
| **Full walk** | How often a backup looks in every folder rather than only the ones known to have changed. The default is once a week. A set with a schedule starts a backup for it when it falls due. |
| **Retention** | Which backups to keep as they age ([chapter 5](05-history-and-deletion.md)). With no rules, every backup is kept. |
| **Priority** | A number that decides which work goes first when several sets want to run. The default is 0. |
| **Volume snapshot** | Whether its backups read the folders through a volume snapshot, one moment of their disk, so a file written during a backup is captured as it was. It needs the snapshot helper ([chapter 7](07-day-to-day.md#setting-up)). Off unless you tick it among the set's other settings, where a line for each folder says what its disk offers and, ticked, whether backups will read it through a volume snapshot or as it is, and why. Where none can be taken, a backup reads the folders as they are and says why. |

Each set is its own **repository**, and each of its destinations holds a whole one. Two sets never share storage, even on the same destination. Saving a new set queues its first backup at once.

A save is refused, with the reason, when the set:

- names no folder;
- names no destination a backup can be written to;
- has a destination inside one of its own folders;
- has a local destination on the same physical disk as one of its folders, or on a disk that cannot be identified ([chapter 4](04-destinations.md#where-a-local-destination-may-be));
- has a schedule, a full-walk interval, or an include or exclude rule that cannot be read;
- has a retention count of zero or less.

## Destinations

A **destination** is a place backups go. It holds the backup encrypted, and a whole copy of it, so any one destination can restore everything on its own.

| Kind | What it is | What you give |
|------|-----------|---------------|
| `local-path` | A folder on an internal or removable disk that is not the disk your folders are on | Its path |
| `s3` | A bucket in an S3-compatible object store | Endpoint, bucket, region, an optional prefix, and an access key |
| `azure-blob` | A container in an Azure storage account | Account, container, an optional prefix, and an account key or a shared access signature |
| `peer` | Another computer running FallbackPlan, paired with this one | Its fingerprint, which pairing gives you, and its address |

[Chapter 4](04-destinations.md) explains each kind, and what happens while one is away.

## Your passphrase

You choose one **passphrase** when you set FallbackPlan up. It is at least 16 characters, with an uppercase letter, two digits and a symbol.

- **It is never stored,** by FallbackPlan or anywhere else, and it cannot be changed or reset.
- **It is the only recovery credential.** With it and any one destination you can get everything back. Without it, no one can read the backups: not you, and not anyone holding a destination.
- **The service does not hold it.** It keeps a **write credential** instead, which lets it add backups and check them but not read your files back.
- **You type it when it matters:** to restore, to see file names in the console, to apply retention, and to delete a snapshot. Unlocking a set for browsing lasts for that session and closes after 30 minutes idle.

Setup also asks for an **owner password**: at least 10 characters, by the same rules. It signs you in to the console. It is not the passphrase and unlocks no backup.

Next: [2. A backup run, step by step](02-a-backup-run.md)
