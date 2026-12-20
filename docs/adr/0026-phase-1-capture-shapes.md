# ADR-0026 — Phase-1 capture shapes: hardlinks, diagnostics, special files, capabilities

**Status:** Accepted
**Date:** 2026-08
**Requirements:** FR-MAN-003, FR-RST-004, FR-DED-003, NFR-COMP-004
**Related:** [ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md), [ADR-0024](0024-include-exclude-rule-dialect.md), [specification 06](../../specifications/repository-format/06-manifests.md), [architecture 06](../architecture/06-filesystem-capture.md), [phase-1 plan wave G](../phase-1-execution-plan.md#wave-g--decisions-before-bytes)

---

## Context

Phase 1's scanner is the first production writer of most of the manifest
surface, and the planning survey found the format's *capacity* complete but
several shapes it must write **unspecified**: no derivation rule for
`hardlink_group`, no vocabulary for `capture_diagnostics`, no trigger
definition for `capture_status`, no representation for special files, an
ambiguous `object_id` in alternate-stream entries, an unstated relationship
between directory tree entries and child trees, a filesystem capability
record (architecture 06 §2) with nowhere to live, an unpinned casefold for
the catalogue's path index, and an unresolved durability posture for
verification outcomes (FR-DED-003 / PT-259). Under the standing rule —
every gap is a flagged decision, never a silent choice — each is pinned
here before the first scanner-written byte exists. Errata in specification
06 point back at the decisions below until the normative text is folded in.

## Decisions

### 1 `hardlink_group` derivation

File-version key 12 is **16 bytes = HMAC-SHA-256(content_id_key,
`"fbp/hardlink/v1"` ‖ device_id ‖ u64(file_identity))[0..16]**, where
`file_identity` is the source filesystem's stable file identifier (inode on
POSIX, FileId on Windows) and `device_id` is the snapshot's key 2. Keyed
with the content-id key so the group leaks nothing about the inode space;
deterministic so the *same* inode captured twice in one snapshot — and in
later snapshots of the same device — yields the same group. Restore
reconstructs hardlinks by equal `hardlink_group` **within one snapshot**;
equality across snapshots is informational. The field remains present only
when link count > 1, per specification 06 §4.

> **2026-10 ([ADR-0102](0102-a-restore-gives-a-hard-link-group-back-as-one-file.md)).** Built, with a guard this decision did not foresee.
> `device_id` is the machine's, not a filesystem's, so a device with several
> filesystems can give two different files one group. A restore links a later
> name only where it agrees with the group's first in content, length and
> every attribute but the access time, and restores any other as a file of its
> own.

### 2 `capture_diagnostics` vocabulary

Key 13 strings are machine-parseable `key: value` pairs, one fact per
string — the convention import provenance already established
(`imported-from:`, `legacy-id:`). Phase 1 pins:

| String | Meaning |
|---|---|
| `captured-inconsistent: <attempts>` | The file changed during read; content is the **last complete read** after `<attempts>` total attempts (architecture 06 §1's captured-inconsistent state). A file with **no** complete read is instead an error-manifest entry, reason 4 |
| `captured-identity-changed` | The name no longer refers to the object that was classified: revalidation observed a different device and file identifier. This is a substitution, not an edit, so the read is **not** retried — re-reading the name would read the substitute again. It appears only where the source could not take a handle on the content; where it could, the read came from the handle and the object cannot have changed |
| `special-kind: fifo\|socket\|chardev\|blockdev` | See decision 4 |
| `device: <major>,<minor>` | Device numbers for `chardev`/`blockdev` |
| `mount-boundary: <fstype>` | Recorded on a directory entry where traversal stopped at a mount point |

Unknown diagnostic keys are permitted (readers treat diagnostics as
informational text); *writers* in this repository emit only documented keys.

> **2026-10 ([ADR-0180](0180-capture-names-the-file-flags-it-does-not-keep.md)).** `file-flags: <name>, …` names the flags a file carries that no format key keeps, each once and in one order: `immutable`, `append-only`, `no-dump`, `compressed`, `encrypted`, `hidden`.

#### Amendment (2026-08): what "no complete read" means

The row above ends "A file with **no** complete read is instead an
error-manifest entry, reason 4", and that clause was ambiguous enough to be
implemented as nothing at all: reason 4 was never produced by any code path
until this amendment. It has two readings, and the wrong one is dangerous
enough to be worth writing down.

**A complete read is one that ran from the start of the file to the source's
end without an I/O fault.** A revalidation that disagrees afterwards does not
make the read incomplete — it makes the *content* stale, which is precisely
what `captured-inconsistent: <attempts>` is for.

The rejected reading is "a read revalidation accepted". Under it, exhausting
the attempt bound would itself be reason 4 — and a log being appended to never
revalidates, so every backup of every machine with an active log would
reference an error manifest. `capture_status` would be 2 for ever, retention
would find no complete snapshot to fill a daily bucket or the min-generations
floor (07 §2), and NFR-OPS-002's `degraded` state would mean nothing because it
would always be on. That reading also makes `captured-inconsistent:
<attempts>` unreachable, which is the internal evidence against it: the
diagnostic names an attempt count, so it exists for the exhausted case.

Three consequences follow.

**Reason 4 requires evidence of change as well as an incomplete read.** A read
that faulted against an object revalidation says is unchanged is a medium
fault — reason 3 — because a failing disk and a file being rewritten under the
reader raise the same exception, and only the probe separates them. A file
that vanished before the open keeps reason 2 whether the deletion lands just
before or just after it; a race window that changes the reported *reason* is
nondeterministic reporting an operator cannot act on.

**A revalidation that cannot observe the object at all is the
`<attempts>` case, not a clean capture.** The bytes are complete; what nobody
can state any more is what they are the content of.

**An attempt that faulted is not retried.** The read budget is for a file that
*changed*, not for one that will not read: a failed attempt has already claimed
segment object identifiers that its records may never have reached, and a
second attempt would emit references to records that do not exist.

### 3 `capture_status` triggers

`capture_status = 2` (partial) **iff the snapshot references a non-empty
error manifest** (key 9 present). `1` (complete) otherwise. `3` (aborted)
is **never published by this implementation**: an aborted job publishes no
snapshot at all (the write intent expires or is retired unused, 08 §5–§7);
the value exists for readers because the format cannot forbid other
writers from using it.

### 4 Special files (`entry_kind = 4`)

FIFOs, sockets, and device nodes are captured as **zero-content file
versions**: `logical_length = 0`, no segment references, no whole-file
read, metadata captured normally, `special-kind:` (and for devices
`device:`) diagnostics carrying the identity. Capturing them is never an
error — reason 5 (`unsupported type`) is reserved for kinds the scanner
cannot even classify. Restore recreates them only where the target
platform can, else records a degradation in the receipt.

#### Amendment (2026-12): a restore makes a FIFO again

The executor never did the first half of the last sentence. Every special
file fell to its default case, "recorded but not materialised", and the
plan declared FIFOs, sockets and devices alike as not made. A FIFO needs no
privilege on Linux or macOS.

- **A FIFO is made again where the target makes one.** A target profile
  says whether it does (`MakesFifos`): Linux and macOS do, and Windows has
  none. The kind is the one capture named in the entry's `special-kind:`
  diagnostic.
- **What stands at its name is dealt with as a link's is.** The
  existing-destination policy applies: fail leaves it, preserve moves it
  aside, replace removes it, and write-beside makes the FIFO beside it. A
  folder at the name fails the entry alone.
- **It is given its captured metadata by path, never by opening it.** An
  open of a FIFO waits for its other end. Its owner, mode, attributes and
  times are each set by a call that names it, and it is counted restored
  with no bytes.
- **Its flags are not given.** Linux sets a file's flags through an open
  descriptor. A FIFO whose capture names flags is made, and its item says
  they were not given.
- **A socket and a device stay recorded.** A socket is a node with no
  listener behind it, and a device needs a privilege a restore does not
  ask for. Each is skipped and named, as before.
- **The plan says what the target does with each.** The plan reads the
  catalogue, which keeps an entry's kind and not which special file it is.
  On a target that makes FIFOs its line reads "Sockets and devices are
  recorded but not materialised; a FIFO is made again". Elsewhere it is as
  before.

**Not done.** The recovery tool still skips every special file
([ADR-0156](0156-the-recovery-tool-gives-a-hard-link-group-back-as-one-file-by-the-executors-rule.md)).
A resume finds a FIFO the run made earlier standing at its name, and the
policy applies to it as to anything else there.

> **2026-12 (the amendment below).** The recovery tool now makes a FIFO
> again too. Neither restore makes one over a name the volume takes for a
> file it restored in the same run, which this amendment's executor did
> under any policy but rename.

> **2026-12 ([a later amendment](#amendment-2026-12-a-resume-leaves-a-fifo-it-made-earlier)).**
> A resume leaves a FIFO it made earlier as it stands, at its name or
> beside a file in the way, and gives it its metadata again.

**Built:** `Domain/SpecialFiles`, `Restore/RestoreExecutor`,
`Restore/RestorePlan`; `Repository.Tests/RestoreFifoTests` and
`Repository.Tests/RestoreOverwriteMatrixTests`, which still skips
a socket.

#### Amendment (2026-12): the recovery tool makes a FIFO again

The tool restores from the passphrase alone and gives a tree back by the
executor's rules ([ADR-0150](0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md)).
It still skipped every special file with a note. Making a FIFO needs
nothing it lacks: the call is in Domain, which it may reach.

- **A FIFO is made again where the platform makes one.** Linux and macOS
  do; Windows has none, and there the FIFO is skipped with its note as
  before. The kind is the one capture named, as for the executor.
- **What stands at its name is dealt with as at a link's.** The tool has
  no existing-destination policy. A file or a link at the name is replaced,
  as for a link ([ADR-0155](0155-the-recovery-tool-makes-a-link-a-link-and-fails-only-the-entry-the-output-refuses.md)).
  A folder there, or a refusal by the output, fails that entry alone with a
  note.
- **It is given its metadata by path and counted restored.** It is never
  opened. What did not land is counted and named as for any entry
  ([ADR-0150 Amendment 1](0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md#amendment-1-2026-12--the-tool-names-the-entries-that-did-not-get-an-attribute-back)),
  and flags its capture names are noted as not given.
- **Neither restore makes a FIFO over its own file.** A volume that takes
  two of a snapshot's names for one finds the file the run restored
  standing where the FIFO lands. The FIFO is refused naming that file, as a
  second file is ([ADR-0170](0170-a-restore-plan-judges-names-by-the-targets-naming-rules.md)
  Amendments 3 and 4). The executor's own guard had covered files and
  links only, so under replace a FIFO removed the file the run had just
  restored.
- **A socket and a device stay skipped with a note.** For the same reasons
  as the executor's.

**Built:** `Recovery/RecoverySession`, `Restore/RestoreExecutor`;
`Repository.Tests/RecoveryFifoTests` and
`Repository.Tests/RestoreFifoTests`. Only a volume that folds names, as
macOS's does by default, exercises the guard for a run's own file.

#### Amendment (2026-12): a resume leaves a FIFO it made earlier

The first restore amendment left one thing not done. A resume found a FIFO
the run had made standing at its name, and met it with the
existing-destination policy:

- under fail the item failed;
- under preserve the FIFO was moved aside, and under replace made again;
- under rename a second FIFO was made beside the first.

A file the run already landed is left as it stands
([ADR-0109](0109-a-restore-cut-short-is-resumed.md)).

- **A resume leaves a FIFO standing where it would make one.** That is at
  its name. Under rename with something else in the way, it is beside it
  under a name the restore writes there
  ([ADR-0109 Amendment 1](0109-a-restore-cut-short-is-resumed.md#amendment-1-2026-10--a-resume-under-rename-looks-beside)). A FIFO holds nothing to compare, so
  one standing there is what the run would make.
- **Its captured metadata is given again, by path.** A run cut short may
  have stopped between making it and giving it its mode. The item is
  counted restored and found in place. Under rename it names where it
  stands.
- **Only a FIFO, and only on a resume.** A run not asked to resume meets a
  FIFO at the name with its policy. A resume meets a file at a FIFO's name
  with its policy too.
- **A FIFO is told without opening it.** The type is read from the path
  without following a link at its last name: by `statx` on Linux, whose
  layout the kernel fixes on every architecture, and by `lstat` on macOS.
  Windows makes no FIFO, so there nothing is one.

**Built:** `Domain/SpecialFiles`, `Restore/RestoreExecutor`;
`Repository.Tests/RestoreFifoTests` and `Domain.Tests/FifoProbeTests`.

### 5 Alternate streams reference segment records

Metadata key 9's `[name, object_id, length]`: the `object_id` names a
**segment record (object type `0x01`)** holding the stream's entire
content, deduplicated and verified like any segment. In format v1 a
stream longer than the policy's maximum segment size is **refused**:
error-manifest reason 6 naming `<path>:<stream>`. (Multi-segment streams
would need a manifest-per-stream indirection — deferred until a real
archive demands it, recorded here rather than half-built.)

### 6 Directory entries name child tree manifests

In a tree manifest's `entries`, a subdirectory is `entry_kind = 3`
(directory-placeholder) and its `object_id` names the child directory's
**tree manifest** (object type `0x03`) — the first manifest of the chain
when the child is sharded. `entry_kind = 3` with an object id resolving to
any other object type is a damage finding. (An *empty* directory is still
a tree manifest with zero entries — the placeholder kind refers to the
entry's role in the parent, not to emptiness.)

### 7 Filesystem capability record: `source_filesystem` keys 4–6

Architecture 06 §2 requires recording the source's path limits; ADR-0022
§Decision 6 pinned `source_filesystem` to three keys and the codec rejects
unknowns. The record gains three **optional** keys, emitted when the
scanner can determine them:

| Key | Type | Value |
|-----|------|-------|
| 4 | u32 | `max_path_bytes` |
| 5 | u32 | `max_component_bytes` |
| 6 | bool | `reserved_names` — the source enforces Windows-style reserved names |

Pre-freeze this is an ordinary format addition (ADR-0014 applies; readers
built before it reject snapshots that carry the new keys — acceptable
while `unstable_format = true`). The codec change lands **with the first
writer that emits the keys** (wave T1), never before, so the frozen
`fixture-repository-v1` bytes are untouched. Restore-plan conflict
detection (08 §2) consumes these values; their absence means "limits
unknown", never "no limits".

### 8 The catalogue casefold key

The catalogue's path index key is the **Unicode simple case folding of the
NFC form** of each path component — exactly the fold rules-v1 pinned for
rule matching (ADR-0024), so a path that a rule matches case-insensitively
and a path the catalogue folds are never in different case regimes. The
fold is applied for indexing only; stored names remain the original bytes
(architecture 06 §2's never-normalise-destructively rule).

> **Amended 2026-10 ([ADR-0146](0146-the-catalogue-folds-a-paths-case-when-asked-not-when-stored.md)).** The fold is no longer stored or
> indexed. A lookup that folds case takes it a folder at a time, through the
> index of each folder's children, when it is asked. What folds alike is
> unchanged.

### 9 Verification outcomes are not durable in v1

FR-DED-003 wants verification outcomes to survive a catalogue rebuild;
PT-259 demanded the cost be either paid (a repository object) or accepted
explicitly. **v1 accepts the re-verification cost explicitly**: outcomes
live in the catalogue, a rebuild discards them, and `check` after a
rebuild starts from unverified. A durable receipt object is a format
addition deferred to the replication phase, where remote receipts make it
pay for its complexity. The requirement's traceability row records this
disposition.

### 10 Restore receipt and exportable plan are versioned JSON

Client-domain documents, **not** repository format surface: JSON with a
`schema_version` field, UTF-8, stable lower-snake-case keys.
The **receipt** accounts for every planned file — path, per-item outcome,
bytes, whole-file hash verified — and reports what the restore **as a
whole** achieved. The **plan** carries the selection, resolved file set,
conflict list with per-file resolutions, size estimates, and a resume
cursor. Full field lists live with the wave-R implementation and its
tests; this decision pins the medium, the versioning, and the
receipt-accounts-for-everything obligation (FR-RST-004).

#### Amendment (2026-08): what the receipt actually says

Two details drifted from what shipped, and one was a defect rather than a
naming slip.

The version field is `schema_version`, not `schema`. The per-item
vocabulary is `restored | skipped | failed` — there is no `degraded`
outcome, because a degradation is a property of an *attribute* on a file
that was restored, not a third fate for the file. The 06 §3 matrix
detail the original wording asked for is carried by the plan's
degradation list, which is declared before any byte moves.

The defect: the receipt carried a `complete` boolean computed as "nothing
failed", so a restore that skipped every symlink and special file
reported itself complete — against architecture 08 §3's absolute rule
that a restore of 9 999 of 10 000 files is a failed restore. Schema 2
replaces it with an `outcome` of `complete | partial | failed |
cancelled`; a skipped required item makes the restore partial. The
boolean is not carried alongside, because a reader that understood it
would still read `true` for a partial restore.

The quarantine ledger is now `displaced`, and names what it holds: files
that were already at a destination and were moved aside. It is not
architecture 08 §3.1's quarantine control, which is about where restored
content lands — see that section for why the two are kept apart.

## Consequences

**Positive** — the scanner can be written without inventing a single byte;
restore-plan conflict detection gets real capability data; hardlink groups
are stable and privacy-preserving; nothing here changes any committed
vector or fixture byte today.

**Negative** — decision 5 caps alternate streams at one segment (real NTFS
streams are near-universally tiny, but the cap is a v1 limitation);
decision 9 makes re-verification after rebuild a real, accepted cost;
decision 7 commits to a reader-visible format addition mid-phase, which is
only cheap because the format is pre-freeze.

## Alternatives considered

**Let the scanner invent each shape as it meets it.** The default, and the reason this record exists. Rejected: ten shapes decided under implementation pressure, one at a time, is ten chances to write a byte into a pre-freeze format because it was convenient that afternoon. Deciding them together made the interactions visible — decision 5's alternate-stream cap and decision 9's re-verification cost were only obviously acceptable once both were on the same page.

**Derive `hardlink_group` from the source inode number.** The obvious construction, and it leaks: an inode number is a stable identifier for a file on a specific filesystem, visible to a destination that holds only ciphertext everywhere else. Rejected for the keyed derivation of decision 1, which groups the same links without naming them.

**Capture special files (`entry_kind = 4`) by content.** A FIFO or a socket has no content to capture, a device node's "content" is the device, and a backup tool that opens one can block forever or read something it must not. Rejected in favour of recording the kind and metadata and restoring the node, which is what a restore actually needs.

**Store alternate streams as a manifest of their own.** More general than decision 5's one-segment cap, and unnecessary: real NTFS streams are near-universally tiny, and a second manifest type is format surface that must then be specified, versioned and read by every implementation. Rejected as a v1 limitation worth taking, revisitable as a format addition rather than a format correction.

**A free-text note instead of decision 2's `key: value` diagnostics.** Easier to write and impossible to consume: a restore planner deciding whether a file was captured inconsistently, or a UI explaining a degradation, would be pattern-matching English. Rejected in favour of one machine-parseable fact per string, following the convention import provenance had already set.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Accepted | Ten shapes pinned ahead of the first scanner-written manifest (phase-1 wave G1) |
| 2026-08 | Accepted | Decision 2 amended after a coverage pass found reason 4 specified and unreachable, and a file deleted mid-read recorded as clean. "No complete read" now says which reading it means and why the other one ends with a machine that backs up nightly and keeps nothing. Both are fixed and tested; `capture_status` still means exactly what decision 3 says, so no consumer of it moves |
| 2026-10 | Accepted | Restore reconstructs links as decision 1 said, by [ADR-0102](0102-a-restore-gives-a-hard-link-group-back-as-one-file.md), which guards it: equal groups are linked only where their content, length and every attribute but the access time agree, because the group keys on the device and not the filesystem |
| 2026-10 | Accepted | Decision 10's receipt is at schema 9, by [ADR-0126](0126-a-restore-receipt-names-the-set-it-restored.md): it names the set whose snapshot its run restored, where the run knew it. |
| 2026-10 | Accepted | Decision 10's receipt is at schema 10, by [ADR-0127](0127-what-a-restore-did-not-restore-is-shown-through-the-passphrase.md): it records the identity of the set it names. |
| 2026-10 | Accepted | Decision 10's receipt is at schema 11, by [ADR-0130](0130-a-restore-says-which-files-it-resumed-within.md): each file a resume wrote from the part its run had assembled says where it was resumed. |
| 2026-10 | Accepted (amended) | [ADR-0146](0146-the-catalogue-folds-a-paths-case-when-asked-not-when-stored.md): Decision 8's fold is taken when a lookup asks for it, a folder at a time through the parent index, and no longer stored or indexed. |
| 2026-10 | Accepted (related) | [ADR-0180](0180-capture-names-the-file-flags-it-does-not-keep.md): decision 2's vocabulary gains `file-flags:`, naming the flags a file carries that no format key keeps. |
| 2026-12 | Accepted (amended) | Decision 4's restore half is built for a FIFO: the executor makes one again where the target does, under the existing-destination policy, and gives it its metadata by path; a socket and a device stay recorded, and the plan says which (`Restore/RestoreExecutor`, `Domain/SpecialFiles`, `Repository.Tests/RestoreFifoTests`). The recovery tool still skips them all |
| 2026-12 | Accepted (amended) | The recovery tool makes a FIFO again where the platform does, replacing a file or a link at its name and giving it its metadata by path; a socket and a device stay skipped. Neither restore makes a FIFO over a name the volume takes for a file the run restored (`Recovery/RecoverySession`, `Restore/RestoreExecutor`, `Repository.Tests/RecoveryFifoTests`) |
| 2026-12 | Accepted (amended) | A resume leaves a FIFO it made earlier as it stands, at its name or beside a file in the way under rename, and gives it its metadata again; a run not asked to resume, and a file at a FIFO's name, still meet the policy (`Domain/SpecialFiles`, `Restore/RestoreExecutor`, `Repository.Tests/RestoreFifoTests`, `Domain.Tests/FifoProbeTests`) |
