# ADR-0085 — A restore gives a file back to its owner where it may

**Status:** Accepted
**Date:** 2026-10
**Requirements:** FR-RST-004, FR-RST-003
**Related:** [ADR-0084](0084-a-restore-writes-back-the-times-it-can-set.md) (the times, and the rule this extends), [ADR-0083](0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md) (what a restore says it does not write back), [architecture 06 §3](../architecture/06-filesystem-capture.md#3-metadata-matrix) (owner and group: preserve where the principal resolves), [architecture 08 §3](../architecture/08-restore-and-recovery.md#3-restore-verification) (metadata after content), [ADR-0079](0079-sparse-restore.md) (why a restored file's helpers live in Domain)

**Built:**
- The ownership: `Domain/FileOwnership` resolves a captured name on the target, gives a file to what it names, and knows the account this process runs as. `Domain/RestoreAccount` is that account on the target profile. `Restore/RestoreMetadata` decides each file's ownership, and keeps a set-id bit only with the owner or group it runs as. `Restore/RestoreExecutor` writes ownership first, through `Domain/MetadataWriter`, which since Amendment 2 gives owner and group in one call where the account may give both. `Restore/RestoreBlobSet` gives the plan each file's captured names and mode.
- The tests:
  - `Domain.Tests/FileOwnershipTests` — names resolve to the ids the system gives them, or to nothing; owner and group land apart, and together in one call that a refusal of either leaves as it found them (Amendment 2); another account is refused without privilege and given with it; the process's account matches an independent read
  - `Domain.Tests/OwnershipWriteTests` — the writer gives owner and group together where the account may give both, and a group it may give lands beside a refused owner whether or not its rule expected the owner to (Amendment 2)
  - `Repository.Tests/RestoreMetadataHonestyTests` — an owner and group the account may give are written back and not listed, one it may not give is listed while the file stays its own, a privileged restore gives a file away, a set-id bit survives the ownership write and is dropped where its owner or group did not land, and the plan says all of it per file
  - `Hosts.Tests/RestoreHonestyServiceTests`, `Cli.Tests/RestoreHonestyCommandTests` — the account's own files come back as its own through the service and the CLI, and the plan declares no ownership for them
  - `TestSupport/FileOwner`, `TestSupport/PosixAccount` — an owner read and an account read kept apart from the product's interop; `TestSupport/PlatformFacts` gains the privileged counterpart of the unprivileged condition

---

## Context

[ADR-0084](0084-a-restore-writes-back-the-times-it-can-set.md) wrote a file's times back and left ownership as the other half of the slice. A POSIX file's owner and group are captured by name (specification 06 §4.1 keys 5 and 6), because an id means nothing on another machine. Until now a restore listed both as not applied every time, even when the account running it was the owner.

Three facts shape the rest.

- **Only root gives files away.** Root, or a Linux process holding CAP_CHOWN, may give a file to any account and group. Any other process may keep a file as its own and give it a group it belongs to, and nothing more.
- **Changing ownership clears the set-id bits.** Giving a file to another owner or group clears its set-user-id bit, and its set-group-id bit where its group may execute it. Linux does so whoever makes the change, and macOS whenever the caller is not root. Permissions written before the ownership would be undone by it.
- **A set-id bit runs a file as its owner.** The executor wrote a captured mode whole. Restoring as root, it therefore landed every captured set-user-id file as a root-owned set-user-id file, whoever had owned it. Nothing about such a file looks wrong, and it is exactly the kind of file [architecture 06 §3](../architecture/06-filesystem-capture.md#3-metadata-matrix) reserves for refusal: wrong in a way the user could not detect, and granting more than the original did.

## Decision

### 1. A name is resolved on the target

`Domain/FileOwnership` looks a captured owner up with `getpwnam_r` and a group with `getgrnam_r`. A name no account or group has on the target resolves to nothing, and is not applied. The lookups are re-entrant, so a restore and a capture in one process share no static buffer. The id is read two pointers into the caller's entry, where it sits in `struct passwd` and `struct group` on Linux and macOS at either pointer width. Names are cached for a run, so a tree of one owner asks the system once.

Ownership by name means a name that belongs to a different person on the restoring machine gets the file. That is the choice specification 06 made, and it is the one a person restoring onto a rebuilt machine wants.

### 2. Who may give what

`Domain/RestoreAccount` is the account the restore runs as, on the target profile, read from the process: its user id, every group it is in, and whether it may give files away (root, or CAP_CHOWN read from `/proc/self/status`). An owner is given back where its name resolves and it is this account, or this account may give files away. A group is given back where its name resolves and this account is in it, or may give files away. Windows has no account here, because its owner lives in the security descriptor.

> **2026-10 ([ADR-0149](0149-the-single-file-restore-writes-back-a-files-metadata-by-the-executors-rule.md)).** The account now lives in Domain, beside the writer that resolves names through it, so a tool that may not reference the restore project can reach it.

### 3. Owner and group are written apart, and first

Each is written with its own `lchown`, which never follows a link, so a refusal of the owner leaves the group the account could give. Ownership goes before the permissions, which go before the times ([ADR-0084](0084-a-restore-writes-back-the-times-it-can-set.md) §1), because changing it clears the set-id bits. The executor attempts each wherever its name resolves, whatever the plan predicted, and the platform decides. A refusal is that attribute not applied, never the item failed.

> **2026-12 ([Amendment 2](#amendment-2-2026-12-owner-and-group-in-one-call-where-the-account-may-give-both)).** Where the account may give both, by §2's rule, owner and group now go in one `lchown`. Wherever it may not give one of them, or that call is refused, they go apart as this section has it.

> **2026-10 ([ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md)).** Extended attributes now go between ownership and the permissions. Changing the owner strips a file capability as it clears a set-id bit, so they follow it.

### 4. A set-id bit only with its owner

A set-user-id bit is kept only where the owner it was captured under was given back, and a set-group-id bit only with its group. Otherwise the bit is dropped, the rest of the mode is written, and the receipt lists `posix_mode` beside the owner or group that did not land. Dropping the bit is the closest approximation that is not wrong, which is what architecture 06 §3 means by degrade and report.

### 5. The plan predicts per file, and says why

The plan's probe already decodes every manifest. Each file's facts now carry its captured owner, group and mode, and the plan resolves the names as the run will. Ownership is declared for two reasons, apart, because their remedies differ:

- a name that resolves to an account or group the restoring account may not give, which needs root or CAP_CHOWN, as the plan already said;
- a name that resolves to nothing on the target, which no privilege mends.

A set-id bit the run will drop is declared on a line of its own. The receipt summary's "needs root or CAP_CHOWN" goes only to an account without it, since one that has it was refused for another reason.

## Consequences

- A person restoring their own files gets them back as theirs, owner and group. A service running as root gives every file back to the owner its name resolves to.
- A plan over files restored by the account that owns them no longer lists ownership. The service and CLI tests had anchored on the owner as the attribute no target applied. They now anchor on a symlink, whose own metadata is still never written back.
- A set-user-id program captured from another account no longer lands as a set-user-id root program.
- The proof is split by privilege. The privileged half runs where the suite runs as root, a container; the unprivileged half runs on CI's runners. Neither place runs both.

## What this does not do

- **A directory's own ownership.** A directory's metadata is still neither written back nor named ([ADR-0084](0084-a-restore-writes-back-the-times-it-can-set.md)), and its owner with it.

  > **2026-10 ([ADR-0086](0086-a-restore-gives-a-folder-its-own-metadata-back-last.md)).** A folder the restore makes now gets its owner and group back by §2's rule, and keeps a set-group-id bit only with its group, as §4 holds a file's.
- **A symlink's own owner.** `lchown` could set it. It is owed with the rest of a symlink's own metadata.

  > **2026-10 ([ADR-0101](0101-a-restore-gives-a-symlink-its-own-metadata-back.md)).** Built: a link's owner and group are given back by this record's rule, through `lchown`, with the rest of its own metadata.
- **A Windows file's owner.** It lives in the security descriptor, which is captured and not applied.

  > **2026-10 ([ADR-0176](0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md)).** Built: the owner comes back with the descriptor, where the machine knows every account it names and Windows lets the restoring account give it. Where it does not, the DACL lands alone and the owner is listed.

- **Extended attributes**, POSIX ACLs among them, Windows attribute bits and alternate streams, which are still listed.

  > **2026-10 ([ADR-0174](0174-a-restore-writes-a-files-alternate-streams-back-where-the-target-keeps-them.md)).** A file's alternate streams are now written back on Windows, where the volume keeps them, each read and proved like a segment and written before the file's times. One that does not land is named, and the file is degraded.

  > **2026-10 ([ADR-0175](0175-a-restore-writes-back-the-windows-attribute-bits-it-may.md)).** A file's and a folder's Windows attribute bits are now written back on Windows: read-only, hidden, system, archive and not-content-indexed, as the last write. A bit no restore sets, as compressed or encrypted, is named.

  > **2026-10 ([ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md)).** Extended attributes, POSIX ACLs among them, are now written back on Linux and macOS where the account and the volume allow them. An ACL naming accounts by number comes back only where this installation captured the snapshot, for the reason §1 resolves a name: a number names an account only on the machine that captured it.
- **Whether a quarantine restore should keep set-id bits at all.** A restore running as root into the default quarantine folder recreates a root-owned set-user-id program faithfully, such as an old one from a historical snapshot, in a folder other accounts may reach. That predates this record, which neither makes it worse nor decides it.

  > **2026-10 ([Amendment 1](#amendment-1-2026-10--a-quarantine-restore-keeps-set-id-bits)).** Decided: a quarantine restore keeps them, as any restore does, and the docs say what that means for the folder.
- **The recovery tool and the CLI's `restore-file`**, which write no metadata.

  > **2026-10 ([ADR-0149](0149-the-single-file-restore-writes-back-a-files-metadata-by-the-executors-rule.md)).** The CLI's `restore-file` now writes a file's owner and group back by this record's rule, through the writer the executor uses. The recovery tool still writes none.

  > **2026-10 ([ADR-0150](0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md)).** The recovery tool now writes a file's and a folder's owner and group back by this record's rule, through the same writer.

## Alternatives considered

- **Predict by privilege alone.** Rejected. A person restoring their own files without privilege would be told their ownership will not be applied, when it will.
- **One `lchown` for owner and group together.** Rejected. A refused owner would take with it a group the account could have given.

  > **2026-12 ([Amendment 2](#amendment-2-2026-12-owner-and-group-in-one-call-where-the-account-may-give-both)).** Taken where the account may give both, with §3's two calls behind it wherever it is refused, so a refused owner still takes nothing with it.
- **Keep the set-id bit and report it.** Rejected. Reporting does not stop the file running as the restorer.
- **Refuse a set-id file whose ownership will not land.** Rejected. Its content is right, and dropping the bit leaves a file that is less than the original, not wrong. The plan says so before the run.

## Amendment 1 (2026-10) — a quarantine restore keeps set-id bits

This record left one question open, and it is now decided. A restore into the quarantine folder follows §4 exactly as any other restore does. It keeps a set-id bit wherever the owner or group the bit runs as was given back. So a restore running as root into the quarantine folder recreates a root-owned set-user-id program as it was captured, including an old one from a historical snapshot. The behaviour stays as it is, and it is documented where a person restoring will look.

- **Why it stays.** A quarantine restore is still a restore. Quarantine exists so that unscanned historical content does not land in a live tree ([architecture 08 §3.1](../architecture/08-restore-and-recovery.md#31-quarantine-by-default), FR-RST-006). It decides where content lands, not what comes back. A person restoring a system tree into quarantine, to inspect it and then move it into place, needs the bits as they were captured. Stripped, every set-id program would need its bits put back by hand, and nothing would say which.
- **What it costs.** The quarantine folder is `.fbp-quarantine/<run>`, under the folder the restore was pointed at. It is created like any directory a restore makes, with the restoring process's defaults, and its own metadata is not applied ([ADR-0084](0084-a-restore-writes-back-the-times-it-can-set.md)). So whether other accounts can reach what lands there depends on the folder the restore was pointed at and the restoring process's umask. Under the usual umask, a folder others can already reach puts a restored set-user-id root program within their reach too, along with any flaw it was later patched for.

  > **2026-10 ([ADR-0086](0086-a-restore-gives-a-folder-its-own-metadata-back-last.md)).** A folder restored from the snapshot now gets its captured permissions and owner back once its contents have landed. The quarantine folder is not one of them: it is made for the run, takes the restoring process's defaults, and is given no snapshot's metadata.

  > **2026-10 ([ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md)).** A restore as root now writes back file capabilities too. A capability lets a program do some of what only root may, whoever runs it, so a historical one restored into a folder others can reach is within their reach as a set-user-id program is, and the same advice holds.
- **What a person does about it.** Point a restore of a historical system tree, run as root, at a folder only the restoring account can reach, or restrict the folder before anyone else uses the machine. Then move or remove what was inspected. Architecture 08 §3.1 says so where quarantine is described, the threat model lists it beside the malware a snapshot can hold, and `SECURITY.md` names it among what the product does not protect against.

Two alternatives were weighed and not taken. Stripping set-id bits from a quarantine restore would make it give back something other than what was captured. Creating the quarantine folder private to its owner would change who may reach a folder the person chose, which the person can decide for themselves.

## Amendment 2 (2026-12): owner and group in one call where the account may give both

Where §2's rule lets the restoring account give both a file's owner and its group, they now go in one `lchown`. Wherever it may not give one of them, or that one call is refused, they go apart as §3 has it.

- **Why.** Two calls became one for every file whose owner and group the account may give: every file a restore as root gives back, and every file of the account's own that an unprivileged restore gives back. Under `strace`, `restore-rate`'s 8 000 files at format 10, restored as root: `lchown` fell from 2.03 calls a file to 1.02. With [ADR-0084 Amendment 1](0084-a-restore-writes-back-the-times-it-can-set.md#amendment-1-2026-12-both-times-in-one-call-on-linux-and-macos), all calls fell from 39.59 a file to 35.53, below what a whole restore's time tells apart on memory-backed storage.
- **The rejected alternative, answered.** One `lchown` was rejected because a refusal of either half refuses the whole call. This call is made only where the rule expects both halves to land, and a refusal of it is followed by §3's two calls, so what lands is what §3 lands. The rule chooses only between one call and two. Each name that resolves is still attempted, whatever the plan predicted, and the platform still decides.
- **Where the rule and the system disagree.** A volume that refuses what the rule allows, such as a share that maps root to an account with no privilege, costs a file three calls instead of two, and lands what §3 would have.
- **A link and a folder** take the same writes by the same rule. `lchown` never follows a link, together or apart.
- **The tests.** `Domain.Tests/FileOwnershipTests` holds the one call: owner and group landing together where the account may give both, with privilege where it gives a file away, and, without privilege, a refused owner leaving the group as it was too. `Domain.Tests/OwnershipWriteTests` holds the writer: both landing where the account may give both, and, without privilege, a group the account may give still landing beside a refused owner, both where the rule says the owner will not land and where it wrongly says it will, file after file. The unprivileged half is proved by CI's runners, as §3's was.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-10 | Accepted | Built in one slice, tests first. Owner and group are written back on a POSIX target where their names resolve and the restoring account may give them, apart and before the permissions. A set-id bit is kept only with the owner or group it runs as. The plan predicts each file and says why ownership will not land. |
| 2026-10 | Accepted | Amendment 1: a quarantine restore keeps set-id bits, as any restore does. The open question is decided and documented in architecture 08 §3.1, the threat model and SECURITY.md. No behaviour changes. |
| 2026-10 | Accepted | [ADR-0086](0086-a-restore-gives-a-folder-its-own-metadata-back-last.md) gives a folder the restore makes its owner and group by §2's rule, and its permissions by §4's. |
| 2026-10 | Accepted | [ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md) writes extended attributes back between §3's ownership and the permissions. A restore as root recreates file capabilities, which Amendment 1's advice covers. |
| 2026-10 | Accepted | [ADR-0149](0149-the-single-file-restore-writes-back-a-files-metadata-by-the-executors-rule.md): the command line's restore-file writes a file's owner and group back by this record's rule, through the writer the executor uses; the recovery tool still writes none. The restore's account moves with the writer to Domain/RestoreAccount, and this record's citation follows it. |
| 2026-10 | Accepted | [ADR-0150](0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md): the recovery tool writes a file's and a folder's owner and group back by this record's rule, through the writer the executor uses. |
| 2026-10 | Accepted | [ADR-0174](0174-a-restore-writes-a-files-alternate-streams-back-where-the-target-keeps-them.md): a file's alternate streams are written back on Windows. |
| 2026-10 | Accepted | [ADR-0175](0175-a-restore-writes-back-the-windows-attribute-bits-it-may.md): a file's and a folder's Windows attribute bits are written back on Windows. |
| 2026-10 | Accepted | [ADR-0176](0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md): a file's and a folder's Windows security descriptor is written back on Windows where the machine knows every account it names. |
| 2026-12 | Accepted | Amendment 2: owner and group go in one `lchown` where the restoring account may give both, and apart as §3 has it wherever it may not or that call is refused, so the alternative this record rejected is taken without its objection. Built in `Domain/MetadataWriter` and `Domain/FileOwnership`; held by `Domain.Tests/FileOwnershipTests` and `Domain.Tests/OwnershipWriteTests`. |
