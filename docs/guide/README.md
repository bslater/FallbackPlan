# How FallbackPlan works

A walkthrough for the person who uses FallbackPlan. It covers what happens when FallbackPlan backs up, what a backup is made of, where it goes, how each copy is kept honest, and how you get your files back. Each chapter has drawings. Words in **bold** are the ones the console and the command line use.

![FallbackPlan at a glance: your folders, the service, the console and the command line on your computer; encrypted backups going straight to another disk, an object store and a peer](figures/big-picture.svg)

## In one paragraph

FallbackPlan runs as a service on your computer. On a schedule, or when you ask, it reads the folders a **backup set** names. It cuts each new or changed file into pieces, encrypts every piece, and sends them straight to the set's **destinations**. A destination can be a folder on another physical disk, an object store, or another computer running FallbackPlan. Nothing readable leaves your computer, and no second copy of your files is kept on it. Each backup is a complete **snapshot** of your folders at that moment, yet it stores only what changed since the last one. Your **passphrase** is the one thing that turns any destination's copy back into your files.

## Chapters

| | Chapter | What it explains |
|---|---------|------------------|
| 1 | [The pieces](01-the-pieces.md) | The service, the console, the command line, backup sets, destinations and the passphrase |
| 2 | [A backup run, step by step](02-a-backup-run.md) | The pipeline, from the schedule to a published snapshot, and what an interruption leaves |
| 3 | [What a backup is made of](03-what-a-backup-is-made-of.md) | Snapshots, trees, manifests, segments and blobs; what two backups share; who can read what |
| 4 | [Destinations](04-destinations.md) | The kinds, where a local one may be, how one run reaches several, what happens while one is away, and how each copy is checked |
| 5 | [History and deletion](05-history-and-deletion.md) | Retention rules, which backups they keep, and deleting a snapshot yourself |
| 6 | [Getting files back](06-getting-files-back.md) | Restoring, reading around damage, drills, and recovering after losing the computer |
| 7 | [Day to day](07-day-to-day.md) | Setting up, schedules and limits, reading status, warnings, email and diagnostics |

Read them in order the first time; each one builds on the words of the one before.

## Where this guide stops

This guide describes the product as built in December 2026, in the words a user meets. Where it and the engineering documents differ, the engineering documents are right:

- the [architecture documents](../architecture/00-overview.md), and the [domain model](../architecture/01-domain-model.md), which defines every word used here;
- the [decision records](../README.md#decisions);
- [implementation status](../implementation-status.md), which says, decision by decision, what the code does.
