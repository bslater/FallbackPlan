# 5. History and deletion

[Guide](README.md) · [1. The pieces](01-the-pieces.md) · [2. A backup run](02-a-backup-run.md) · [3. What a backup is made of](03-what-a-backup-is-made-of.md) · [4. Destinations](04-destinations.md) · **5. History** · [6. Getting files back](06-getting-files-back.md) · [7. Day to day](07-day-to-day.md)

Every backup adds a snapshot. **Retention** decides which ones to keep as they age. Until you write a rule, nothing is ever deleted.

## The rules

| Rule | Keeps |
|------|-------|
| **Daily** *N* | The newest snapshot of each day, for the last *N* days |
| **Weekly** *N* | The newest snapshot of each ISO week, for the last *N* weeks |
| **Monthly** *N* | The newest snapshot of each month, for the last *N* months |
| **At least** *N* | The newest *N* complete snapshots, however old. A long stretch with no backups can never leave a set with nothing. |
| **Deleted files** *N* days | A file you deleted stays restorable for *N* days after it disappeared ([below](#a-deleted-file-stays-restorable)) |

A snapshot is kept if any rule keeps it. Each destination can have its own policy instead of the set's; it replaces the set's policy whole rather than mixing with it.

![Ninety-two nightly backups from 8 September to 8 December under a policy of 7 daily, 4 weekly, 3 monthly and at least 3: thirteen are kept, the rest expire](figures/retention.svg)

Each window counts back from now, so a window can reach into one more week or month than its number. In the drawing, the four-week window starting on 10 November takes the newest of five ISO weeks, and the three-month window starting on 8 September takes the newest of September too.

Two kinds of snapshot are kept whatever the rules say:

- **A snapshot whose capture time looks wrong:** one dated more than a day out of line with the order it was published in, which is what a computer clock set wrong produces. Deleting by date would delete the wrong thing.
- **A snapshot a destination is still owed:** one that a destination that is behind has not received yet. After 30 days a warning is raised, and the snapshot is still kept.

## When retention runs

- **A dry run, any time,** deletes nothing and says what a pass would keep and remove, with the reason for each. In the console it is under Maintenance › Retention; on the command line it is `fallbackplan retention`.
- **At every sync,** a destination that has rules is brought to what its rules keep, sparing anything another destination is still owed.
- **A peer, and this computer's metadata store,** let go of expired snapshots only when you apply retention with your passphrase: **Apply…** in the console, or `fallbackplan retention --apply --passphrase-env <variable>`. Nothing schedules that for you.

What goes is the expired snapshots and whatever only they used. Content a kept snapshot also uses stays ([chapter 3](03-what-a-backup-is-made-of.md#a-backup-is-complete-and-stores-only-what-changed)), and the catalogue forgets the snapshots that went.

## How deletion is kept safe

Deleting from a backup is the one thing that can lose data, so it is done slowly and checked twice:

- A dry run can always show what a pass would remove, and why each snapshot stays or goes.
- A destination is only ever brought to what its rules keep: the snapshots its policy keeps and everything they need. Nothing a kept snapshot uses is removed, and nothing another destination is still owed.
- When you apply retention, each deletion is first recorded as a signed **tombstone**, under a deletion key made from your passphrase for that one pass. The object is deleted only by a later pass, after a backup has been published since, and only after everything is checked again.
- Nothing is collected while a backup or a restore of the same set is under way.
- A delete that a destination refuses is reported and tried again on the next pass.

**Compaction** runs as the last phase of applying retention, at local disks. A data blob that is mostly dead, at least half of it, and would free at least 4 MiB, has its live records written into a new blob, and the old one is collected two passes later. A pass reads at most 256 MiB. A peer's copy is never compacted.

## A deleted file stays restorable

The **deleted files** rule keeps a file you deleted restorable for the number of days you choose. It keeps two whole snapshots until that many days after the file disappeared: the last one that held the file, and the first one without it.

It only matters when another rule would expire those snapshots. A folder whose files change all the time can make it keep nearly every snapshot; exclude such a folder, or keep the number of days small.

## Deleting a snapshot yourself

Sometimes a snapshot holds something that should not be kept at all. You can delete named snapshots from this computer and from every copy:

- **In the console:** **Delete…** on a snapshot's row. It shows what would go first, then asks you to type a word to confirm, and for your passphrase.
- **On the command line:** `fallbackplan delete-snapshots --set <name> <snapshot>…` shows what would go; add `--apply --passphrase-env <variable>` to do it.

A deletion you ask for:

- **overrides retention:** its windows, its *at least* count and its wrong-clock rule;
- **never leaves a set with nothing:** if it would, a complete snapshot stays (or the last one, if none is complete);
- **is refused while a sync is running;**
- **is recorded as a lasting request,** naming who asked, and cannot be withdrawn;
- **reaches every copy in one go.** Each destination is brought in line, and a peer signs a receipt. A destination that cannot be reached leaves the deletion **pending**, naming it; ask again when it is back, and the deletion finishes. The snapshot stays on this computer until every copy has let it go.

Next: [6. Getting files back](06-getting-files-back.md)
