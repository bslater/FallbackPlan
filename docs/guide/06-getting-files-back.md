# 6. Getting files back

[Guide](README.md) · [1. The pieces](01-the-pieces.md) · [2. A backup run](02-a-backup-run.md) · [3. What a backup is made of](03-what-a-backup-is-made-of.md) · [4. Destinations](04-destinations.md) · [5. History](05-history-and-deletion.md) · **6. Getting files back** · [7. Day to day](07-day-to-day.md)

## A restore, step by step

![A restore in six steps: choose, plan, read, check, land and receipt; below, reading around damage: a record damaged on the backup disk is read and checked from the bucket instead](figures/restore.svg)

Every restore asks for your passphrase: only it opens the content, and only it lets you see the backup's file names.

**1. Choose.** Pick what to restore from: the set, which reads from any of its copies, or one named destination's copy. Then pick the snapshot, the files or folders, and where they should go.

| Ways in | |
|---|---|
| The console | The restore wizard: source, snapshot, files, target. |
| The command line | `fallbackplan restore <snapshot> [paths] --output <folder>`, or `--target original` to put files back where they were. `--from <destination>` reads one destination alone. |
| Without the service | `fallbackplan restore --direct …` reads a destination itself when no service is running. |
| With nothing installed | The recovery tool, [below](#if-the-computer-is-lost). |

**2. Plan.** Nothing is written until you have seen the plan. It says:

- whether the restore fits on each disk it writes to. One that will not fit is refused, unless you say **Restore anyway**;
- how much will be read and written, and which copies will serve how much of it;
- anything missing, damaged, or held only in an archival tier, and any earlier version that would stand in for a file that could not be fetched;
- which captured metadata will not come back on this computer, with the number of files and the permission that would be needed;
- names that would clash, and files that would end up readable by more people than before, which you must acknowledge;
- whether the backup being read has been proven at the destination it reads from.

`--plan` prints the plan and restores nothing; `--export` keeps it in a file. A kept plan runs later only as it was approved: if anything has changed since, it plans again and writes nothing.

**3. Read.** When you restore from the set, each record is read from the set's copies in order: local disks by priority, then object stores, then peers. A record one copy cannot give back, because it is missing or damaged there, is read from the next copy and checked the same way. Name a destination, and it is read alone.

**4. Check.** Every segment is checked against its seal, and every file against its whole-file hash.

**5. Land.** Through the service, files land in a quarantine folder, `.fbp-quarantine/<run>`, unless you choose their original place. A file already in the way is moved aside into the run's `.fbp-displaced` folder by default; you can choose to keep both instead, or to overwrite. A folder gets its own metadata last, after everything in it has landed.

**6. Receipt.** The service keeps a receipt for each run, item by item, including what each copy served. A restore ends **complete**, **partial**, **failed** or **cancelled**, and never reports success while a file it needed failed. `fallbackplan restore-receipts` lists the receipts, and so does the console's Maintenance view.

### A restore cut short

A restore that was interrupted can be resumed: `fallbackplan restore --resume`, `fallbackplan restore-resume` to list unfinished runs and resume one by name, or the console's offer to resume. Files already landed and correct are left alone. A large file that was part-way through continues from the part already assembled.

### What comes back

As far as the account doing the restore and the disk it writes to allow:

- modification and access times everywhere, and creation times on Windows and macOS;
- owner, group and permissions;
- extended attributes and alternate data streams; access-control lists and Windows security descriptors where the accounts they name are known here; Windows attribute bits and compression;
- symbolic links, hard links and junctions, as links;
- sparse files, with their holes as holes.

Anything that could not be applied is named in the receipt as **not applied**, rather than failing the file.

## If the computer is lost

![Recovery after losing the computer: with your passphrase and any one destination, either carry on on a new computer by running setup with the same passphrase and adopting the set, or use the recovery tool to get the files directly](figures/recovery.svg)

Two things are enough: **your passphrase**, and **any one destination** that holds the set. There is no recovery kit and no other secret. Remember where your backups are, too: nothing else will tell you.

**To carry on with a new computer,** install FallbackPlan, run setup with the same passphrase, then use **Find backups…** in the console (or `fallbackplan discover`) and point it at a destination. It shows what it found: the set's name, its folders (marking any missing on this computer, which you can point elsewhere), its schedule, its rules and its retention, and how many snapshots it holds. Adopting it brings the set back under its original ids, so its next backup is incremental rather than starting again. Its destinations, their own settings and its priority are not recovered; add them again. A copy at a peer is claimed with your passphrase and the peer's address: you can read it at once, and its retention resumes once the peer's owner acknowledges the claim.

**To just get the files,** use the recovery tool:

```
fallbackplan-recover snapshots --repo <destination>/<repository id> --passphrase-env <variable>
fallbackplan-recover restore   --repo <destination>/<repository id> --passphrase-env <variable> --snapshot <id> --output <folder>
```

It needs no service, no catalogue and no state from the lost computer, because every blob's footer describes what it holds.

If the catalogue is lost but the computer is not, the service rebuilds it from the repository the next time it opens the set.

## Restore drills

A backup that has never been restored is a hope. A **restore drill** takes three sampled files from the newest backup proven at one destination, and restores them from that destination's copy alone, reading it as a stranger with nothing else would. The service holds no key that opens your files, so a drill checks each file as far as its sealed content; the final check of the content itself is the recovery tool's, with your passphrase.

- **When:** after each pass's transfers, every 30 days for a local disk by default. A peer or an object store is drilled only on an interval you set, and reads at most 64 MiB a file and 128 MiB a drill. **Run restore drill** in the console, or `fallbackplan drill`, runs one now. After a failure, a drill is tried again an hour after the next successful sync, the wait doubling each time up to the interval.
- **What it reports:** never drilled, passed or failed, with how much it read and any limit it hit. A failed drill raises a notice. It does not mark the sync failed.
- **What it does not prove:** that the standalone recovery tool works on your next computer, or that you remember your passphrase. Try both now and then.

Next: [7. Day to day](07-day-to-day.md)
