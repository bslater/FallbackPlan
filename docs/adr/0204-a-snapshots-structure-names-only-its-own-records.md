# ADR-0204 — A snapshot's structure names only its own records

**Status:** Accepted
**Date:** 2026-11
**Requirements:** NFR-PERF-011 (a kept snapshot costs a structure row for each folder it holds); FR-VER-005 (a damaged tree is traced to every snapshot holding it)
**Related:** [ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md) (a folder's entries are kept once, under its tree, and a snapshot is walked from its root), [ADR-0203](0203-the-catalogue-keeps-no-index-of-locations-by-blob.md) (a damage trace reads what it needs in one pass), [ADR-0186](0186-a-run-reuses-a-folder-it-was-told-did-not-change.md) (a run reuses a folder it was told did not change), [ADR-0010](0010-local-store-separation.md) (the catalogue is a cache, rebuilt on a schema change)

**Built:**
- The catalogue's half: `Repository.Catalogue/CatalogueSchema` at version 19, with `tree_continuations`; `Repository.Catalogue/Catalogue` reaches a damaged tree from every snapshot's root and a continuation through its head, names a chained folder's continuations in a snapshot's closure, and lets go of continuations no kept folder reaches.
- The writers' half: `Repository/SnapshotPublication`, `Repository/CatalogueProjector` and `Repository.Catalogue/Forensic/ForensicRebuilder` name a snapshot's own records alone in its structure, and record each chained folder's continuations under its head. The walk keeps no list of its trees ([ADR-0201](0201-a-snapshots-bookkeeping-waits-in-its-spool.md) Amendment 7, as amended).
- The tests: `Repository.Tests/Catalogue/CatalogueReachTests`, `Repository.Tests/Catalogue/CatalogueTests`, `Repository.Tests/EndToEnd/DamageReachTests` (each route, with its folders written as chains and without), `Repository.Tests/EndToEnd/SpooledWalkTests` and `Repository.Tests/Catalogue/CatalogueSizeTests`.

---

## Context

A published snapshot records its structure: the records it is made of besides its files, so that damage to one of them can be traced to the snapshots it reaches (FR-VER-005). Its manifest, its policy and its error manifest are its own. Every tree it holds is in the structure too, a head and its continuations for each folder, changed or not, and the trees below a folder taken as the snapshot before held it.

So a set that keeps many snapshots writes a row for every folder for every snapshot kept. Measured, a snapshot that changes nothing costs 81.9 B for each folder it holds, and a set where a hundredth of the files change per snapshot costs 791 B/version where it would cost 727 without them. The seeding puts a hundred files in a folder, and a set of smaller folders pays proportionately more. That is the growth [ADR-0151](0151-the-catalogue-keeps-a-folders-entries-once-under-its-tree.md) removed from folder entries, left in the structure.

The catalogue already reaches a snapshot's folders from its root, keyed by each folder's head tree, and a damage trace already walks every snapshot's folders to name the paths it reaches. What the walk does not reach is a continuation. A folder's tree manifest past the shard budget is written as a chain, and each continuation is named only by the shard before it.

## Decision

### 1. A snapshot's structure names its own records

Its manifest, its policy and its error manifest, and no tree.

### 2. A snapshot's trees are reached from its root

A damage trace looks for what no file version, version's content or own record traces in one walk of every snapshot's folders, and reaches each snapshot holding it as one built of it. A trace of content alone makes no walk, since a tree is no file version and no version's content.

### 3. A chain's continuations are kept once, under its head

`tree_continuations` keeps each chained folder's continuations under its head tree, as the folder's entries are kept. A trace reaches a continuation through its head, a snapshot's closure names the continuations of each chained folder it holds, and forgetting snapshots lets go of the continuations of every chained folder none of the rest reaches. Chains arise only past the 15 MiB shard budget, so the table is nearly always empty.

## Consequences

- A kept snapshot costs its structure three rows or fewer, however many folders it holds.
- A damage trace that reaches a tree walks every snapshot's folders once more, as its walk for paths already does. It runs only while damage is outstanding.
- A catalogue of schema 18 is rebuilt.

## What this does not do

- **Change what a trace reaches.** A damaged tree reaches the snapshots that hold it, as before.
- **Let a chained folder be taken as the snapshot before held it.** Folder reuse still walks a folder whose tree was written as a chain.

  > **Built 2026-12 ([ADR-0186 Amendment 1](0186-a-run-reuses-a-folder-it-was-told-did-not-change.md#amendment-1-2026-12--a-folder-written-as-a-chain-is-reused)).** The reuse reads a chained folder's continuations from under its head, and the run records them again.
- **Change the format or the wire.** The structure was local.

## Alternatives considered

- **Keep the trees in the structure.** Rejected. It is a row for each folder for each snapshot kept, for a question asked only while damage is outstanding, and the walk answers it from rows kept once.
- **Keep the continuations in the structure, and only them.** Rejected. A continuation belongs to its folder's tree, which many snapshots share, so it would still be restated by each.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | The catalogue's half built, tests first: schema 19 keeps a chain's continuations under its head, a damage trace reaches a snapshot's trees from its root, a closure names a chained folder's continuations, and forgetting lets go of those no kept folder reaches. The writers still name every tree in a snapshot's structure. |
| 2026-11-29 | Accepted | The writers' half built, tests first: publication, the projection and the forensic rebuild name a snapshot's own records alone in its structure and record a chained folder's continuations, so every decision is built. A damaged tree and a damaged continuation reach the same snapshots by each route, with the folders written as chains and without. At 100 000 versions a tenth of the files changing per snapshot costs 644 B/version against 649, and a hundredth 729 against 791; a snapshot that changes nothing costs its folders nothing. |
