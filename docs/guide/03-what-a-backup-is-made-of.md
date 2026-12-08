# 3. What a backup is made of

[Guide](README.md) · [1. The pieces](01-the-pieces.md) · [2. A backup run](02-a-backup-run.md) · **3. What a backup is made of** · [4. Destinations](04-destinations.md) · [5. History](05-history-and-deletion.md) · [6. Getting files back](06-getting-files-back.md) · [7. Day to day](07-day-to-day.md)

## The repository

Each backup set has one **repository**: everything its backups are made of, encrypted. Every destination the set names holds a whole repository, in a folder named by the repository's id, and can restore any of its snapshots on its own.

![What a backup is made of: a signed snapshot manifest points to the root tree; trees point to child trees and file-version manifests; a file-version manifest lists segment fingerprints; the index maps each fingerprint to a blob, offset and length; content records live in data blobs, metadata records in metadata blobs](figures/structure.svg)

From the top down:

| Part | What it is |
|------|-----------|
| **Descriptor** | The one readable object. It names the repository's format and holds the salt and public key the keys are built from ([below](#who-can-read-what)). |
| **Snapshot manifest** | The signed root of one backup: when it was taken, the snapshot before it, its root tree, the settings it was taken with, and its error manifest of anything it could not capture. |
| **Tree** | One folder: its entries, and for each one either a child tree or a file-version manifest. A tree is named by what it holds, so an unchanged folder is the same tree in every snapshot. |
| **File-version manifest** | One version of one file: its metadata (size, times, owner, permissions and the rest), its whole-file hash, and the fingerprints of its segments in order. It says what the content is, never where it is stored. |
| **Segment record** | One segment of a file, compressed, encrypted and padded. Trees, manifests and snapshots are stored as records too. |
| **Blob** | Many records packed together, about 64 MiB, ending in a footer that describes them. Content and metadata go into separate blobs. A blob is never changed once written. |
| **Index** | Where each record is: blob, offset and length, for every fingerprint. It is written as small **deltas**, one per backup, gathered now and then into a **checkpoint**. The blobs' footers alone can rebuild it. |

A restore follows the arrows down: snapshot, trees, the file's manifest, then each segment through the index to the record that holds it.

## A backup is complete, and stores only what changed

Each snapshot is a full picture of the set's folders at the moment it was taken, and it restores on its own: no snapshot depends on replaying another. Yet a backup stores only what is new:

![Monday's and Tuesday's snapshots: only notes.txt changed, in its second segment. Tuesday's run stores a new root tree, a new manifest for notes.txt and one new segment, and refers to the Photos and Taxes trees and the first segment that Monday stored](figures/two-snapshots.svg)

- An unchanged folder is the same tree, so the new snapshot points at the tree the last one stored.
- An unchanged file is the same file-version manifest.
- A changed file gets a new manifest, but only its changed segments are stored; the rest are referred to.
- Every folder above a change gets a new tree, because its entry changed. That is a few small records, not a copy of the folder.

Because snapshots share so much, deleting one frees only what no other snapshot uses ([chapter 5](05-history-and-deletion.md)).

## What stays on this machine

No copy of your files stays on your computer. What the service does keep there, in its state directory, is:

| What | Why |
|------|-----|
| **The metadata store**, one per set | Everything in the repository except file content: the descriptor, the snapshot records, the index and the set's journal. Where the set has no local destination, it also keeps the set's folder trees. It lets the service plan the next backup, and answer questions about the last one, without reaching a destination. |
| **The catalogue**, one per set | A fast local database of which files are in which snapshot and where each record is. It is a convenience: it can be thrown away and rebuilt from the repository, and it is never trusted over the repository. |
| **The spool** | Blobs being built. Each one is deleted as soon as every destination has it. |

## Who can read what

Your passphrase is the root of every key. Nothing that is stored, here or at a destination, lets anyone read your files without it.

![One passphrase, several keys: the passphrase, through Argon2id and the salt, gives a root key that is never stored; from it come the sealing, metadata, signing, reclaim and claim keys. The service keeps only a write credential. A destination sees sealed objects and their sizes, never contents or names](figures/keys.svg)

- **The passphrase becomes the root key** through Argon2id, a function that is slow on purpose, so guessing passphrases is expensive. The root key is worked out each time it is needed and never stored.
- **The keys come from the root key.** The sealing key opens the key inside each content record. The metadata key protects trees, manifests and the index. The signing key signs each snapshot, so a forged one is refused. The reclaim key authorises a deletion. The claim key proves a peer's copy is yours.
- **The service keeps only a write credential.** It can back up, deduplicate and check the backups, but it cannot read file contents back or authorise a deletion. Those need you and your passphrase.
- **A destination sees** the readable descriptor, how many objects there are and how large, and when, and roughly how much, is written. Record sizes are padded, so it does not see exact ones. **It never sees** what a file contains, a file or folder name, a path, the set's name or its settings.

Because the service can read the folder structure it backs up, the console asks for your passphrase before it shows you file names. That is a rule the service enforces, not something the encryption does.

Next: [4. Destinations](04-destinations.md)
