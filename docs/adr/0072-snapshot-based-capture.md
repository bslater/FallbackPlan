# ADR-0072 — Snapshot-based capture: a privileged helper, and what each platform is actually promised

**Status:** Accepted (amended 2026-12, [Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot), [Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism), [Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary), [Amendment 4](#amendment-4-2026-12--btrfs), [Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log), [Amendment 6](#amendment-6-2026-12--a-sets-setting), [Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract), [Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time), [Amendment 9](#amendment-9-2026-12--vss), [Amendment 10](#amendment-10-2026-12--recording-shadow-copies-and-reaping-them), [Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does), [Amendment 12](#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy), [Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared), [Amendment 14](#amendment-14-2026-12--apfs), [Amendment 15](#amendment-15-2026-12--zfs), [Amendment 16](#amendment-16-2026-12--a-volume-mounted-beneath-a-root), [Amendment 17](#amendment-17-2026-12--lvm), [Amendment 18](#amendment-18-2026-12--the-helpers-programs-where-the-system-keeps-them))
**Date:** 2026-08
**Requirements:** NFR-OPS-002, NFR-REL-001, FR-SNP-016 (Amendments 1 to 4, 9 and 11 to 17), FR-SNP-008 (Amendment 2), FR-SNP-017 (Amendments 3 to 5, 8 to 10, 14, 15, 17 and 18), FR-SNP-018 (Amendments 6 to 8), NFR-SEC-009 (Amendments 3 and 4), NFR-PRIV-001 (Amendment 3), NFR-PERF-003 (Amendments 4 and 11)
**Related:** [ADR-0026](0026-phase-1-capture-shapes.md), [ADR-0028](0028-service-boundary-and-deployment-topologies.md), [ADR-0033](0033-hosting-under-an-os-service-manager.md), [architecture 06 §5](../architecture/06-filesystem-capture.md#5-consistency), [format 06 §6](../../specifications/repository-format/06-manifests.md)

---

## Context

Capture today is live, best-effort, and honest about it: the scanner stats a file
before and after reading it, re-reads when the two disagree, and records
`captured-inconsistent: <attempts>` when they never settle ([ADR-0026
§Decision 2](0026-phase-1-capture-shapes.md)). That machinery **detects** a torn
read. It cannot **prevent** one.

Three things follow, and the third is the one that forced this decision.

**A file that keeps changing is captured torn and reported clean.** The read
budget is two attempts. A file being written continuously — a database, a VM
disk, a busy log — exhausts it, and the last read is published with a diagnostic
string on the file version and `capture_status = 1` on the snapshot. That is
correct per ADR-0026 and it is also the sharpest limit of live capture.

**On Windows a locked file is not captured at all.** The POSIX walk opens content
with `openat` during traversal and hands the read a duplicate of that descriptor,
so a lock taken through the *name* never reaches it. Windows takes no content
handle — every read goes through the path — so a file held with
`FILE_SHARE_NONE` fails the open, lands in the error manifest, and makes the
backup partial. `LocalTreeAdverseCaptureTests` asserts exactly this asymmetry on
both platforms. Outlook PSTs, live database files and anything with an exclusive
lock are, today, simply absent from Windows backups.

**The format has been waiting.** `consistency_method` (key 10) has carried
`1 live, 2 VSS, 3 filesystem snapshot, 4 application-quiesced` since the format
was written, is validated on read and write, and rides inside the snapshot
signature. Nothing needs to move in the format to record a snapshot-based
capture; only a producer has to exist. As of contract 1.18 the value is also
carried by the catalogue, the contract and both clients, so whatever a producer
records is visible the day it lands.

A snapshot is the only mechanism that turns all three from *detected* into
*impossible*. The obstacle is not the API. It is that every snapshot mechanism
requires privilege the agent deliberately does not have.

**The agent runs as a named ordinary account, and that is load-bearing.** The
generated service artifacts name an account ([ADR-0033](0033-hosting-under-an-os-service-manager.md));
the keystore is scoped to that account, so the operator who seeds the passphrase
and the service that reads it must be the same identity, or the boot-started
process exits 1 with no passphrase ([ADR-0028 §9](0028-service-boundary-and-deployment-topologies.md)).
Running the agent as `LocalSystem` or `root` to obtain snapshot privilege breaks
unattended unlock, because the passphrase lives in the operator's keystore and
not in `SYSTEM`'s.

And ADR-0033 already rejected this shape of thing once, in its own words:

> The alternative, shelling out to `systemctl`/`launchctl`/`sc.exe` to register
> the service directly, was rejected: it would run privileged, mutate the system
> in ways an operator cannot inspect first, and — because it is an OS mutation —
> could not be tested on CI at all.

`tmutil localsnapshot`, `lvcreate`, `btrfs subvolume snapshot` and
`IVssBackupComponents` are all privileged, all mutate the system, and none is
testable on this project's CI. That objection has to be answered, not stepped
around.

---

## Decision

**Take the snapshot in a separate privileged helper; keep the agent
unprivileged.** The helper's entire surface is: given a volume or mount point,
create a snapshot and report a path; and given that path, release it. It opens
no repository, reads no keystore, holds no key material, and never touches the
store. The agent runs as it does today, calls the helper across a local
boundary, scans the returned path, and calls back to release.

> **2026-12 ([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)).** Built, with no mechanism behind it
> yet. The surface is given a path rather than a volume: the helper probes the
> path itself and chooses the mechanism, and answers the volume snapshot's
> name, its root and what it copies. It releases by name, and reaps by name
> every volume snapshot of its own prefix that outlives the longest it holds
> one.

This is the only option that keeps the keystore rule intact. The passphrase
stays in the service account's keystore because the service account is
unchanged; the privilege lives in a process that has no passphrase to want.

**Answer to ADR-0033 §Decision 3: the objection holds for durable mutations and
does not reach ephemeral ones.** Registering a service changes the machine until
somebody changes it back, which is why an operator must see the artifact first.
A shadow copy or an LVM snapshot is created and released inside one backup run
and reverts itself if the process dies — Windows releases a non-persistent
shadow copy when its `IVssBackupComponents` goes away, and a helper that crashes
leaves a snapshot the next run reaps by name. The inspect-before-apply argument
does not apply to a mutation with no lasting effect to inspect.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** On Windows a helper that dies leaves its shadow
> copy: CI killed one holding a shadow copy and VSS still had it eight
> minutes later. The next run reaping it by name is not yet built there.

The CI half of the objection stands unchanged and is accepted rather than
argued with. See *Consequences*.

**Every platform is offered; none is promised.** The provider probes, and a
volume that cannot snapshot falls back to live capture and records `1`. This
follows the doctrine `SparseProbe` already states for a comparable optional
capability — *"degrades to 'no holes' on any failure: sparse detection is an
optimisation, never a correctness input"*. A snapshot is the same shape of thing:
when it is available the capture is stronger, and when it is not the capture is
exactly what it is today.

| Platform | Mechanism | When it works |
|---|---|---|
| Windows | VSS, non-persistent, no writers by default | Any NTFS volume with the VSS service running and the helper elevated |
| macOS | APFS local snapshot | APFS with root and Full Disk Access |
| Linux | LVM thin, Btrfs subvolume, ZFS dataset | Only where the root sits on one of those; **ext4 on a plain partition cannot, and that is the commonest layout** |

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** Windows is built as its row says: the helper
> takes a shadow copy in `VSS_CTX_FILE_SHARE_BACKUP`, non-persistent and with
> no writers, as LocalSystem.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** macOS is built: the helper takes a
> local snapshot through `tmutil` and mounts it read-only, as root. Whether
> it needs Full Disk Access is not shown, since CI's runner grants it to the
> shell every step runs in.

> **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** On Linux ZFS is built beside Btrfs: the helper takes a
> snapshot of the dataset through `zfs`, marks it as its own, and mounts it
> read-only, as root. LVM thin is step 7b's.

> **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** And LVM thin, step 7b: the helper takes a thin
> snapshot of the logical volume through `lvm`, read-only and tagged as its
> own, and mounts it read-only, as root. A logical volume that is not thin
> offers none, and is read live, saying why.

**The Linux caveat is stated in the product, not just here.** A user who enables
snapshot capture on an ordinary ext4 partition gets live capture, and the failure
mode this whole area already suffers from is silence. The probe's finding is
reported at configuration time — "this root is on ext4 with no volume manager;
captures will be live" — rather than discovered later by reading
`consistency_method` on a snapshot they have already taken.

> **2026-12 ([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)).** The probe names the reason, in these words for
> ext4 on a plain partition. Step 4 reports it, with the setting it describes.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract)).** Not yet. A person sets the
> setting in the console now, and a backup that read live says why on the set's
> status, but the reason before a backup is step 4c's.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)).** Built. As a person sets the setting, the
> console says of each root the volume it is on, what that volume offers or the
> probe's reason in these words, and whether captures will be through a volume
> snapshot or live and why, having asked the helper whether it takes what the
> volume offers.

**Application-quiesced capture (method 4) is out of scope here.** It needs a hook
contract, a trust decision about running user-supplied commands as part of a
backup, and a failure policy when a hook hangs. That is a separate ADR.

---

## What is not yet decided

**The VSS interop path.** There is no COM anywhere in this solution, all 47
P/Invokes are source-generated `[LibraryImport]`, and no project targets
`net10.0-windows`. `IVssBackupComponents` is not obtained through
`CoCreateInstance`; it comes from `CreateVssBackupComponents` in `vssapi.dll`
and is, on x64, a C++ vtable rather than a marshallable COM interface — which is
why AlphaVSS exists as a C++/CLI shim at all. AlphaVSS last shipped in July 2023
targeting `net45` and `netcoreapp3.1`; that restores into `net10.0`, but on an
end-of-life target framework, unmaintained, and it must clear a dependency audit
set to severity `low` with warnings as errors, plus a licence check against the
AGPL/commercial dual arrangement ([ADR-0019](0019-third-party-dependency-policy.md)).

**This is a spike, and it gates the Windows half of this ADR.** The candidates
are CsWin32 source generation, hand-rolled `ComWrappers` interop, and AlphaVSS.
If none survives, the honest outcome is that macOS and Linux ship and Windows
does not — which would be an unwelcome inversion, since Windows is the platform
with the most to gain.

> **2026-12 ([Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)).** Still open, and step 5 of
> the amendment's build plan. Hand-rolled function-pointer calls through
> `IVssBackupComponents`'s vtable will be tried first: they add no dependency,
> so they raise no licence question under ADR-0019.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** Decided, as planned: hand-rolled function-pointer
> calls through the vtables of `IVssBackupComponents` and `IVssAsync`, after
> `CreateVssBackupComponentsInternal` from `vssapi.dll`. Nothing was added,
> so ADR-0019 is untouched.

---

## Structural work this implies

Three seams do not exist yet, and naming them is half the point of writing this
down now.

**`IFileSystemSource` has no lifecycle.** No `IDisposable`, no begin/end-capture
pair. A snapshot must be created before the walk and released after it, and there
is currently nowhere to hang that.

**`ScanRoot` is one plain path**, with no distinction between the path a user
declared and the path capture actually reads. Under a snapshot those differ —
`\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\...` against `C:\Users\...` —
and on Windows every read goes through `ScanEntry.FullPath` because the walk
takes no content handle there. The multi-root label machinery
(`MultiRootScan.Prefix`/`Relabel`) is precedent for rewriting an emitted path,
not a reusable mechanism for it.

**`consistency_method` is singular and signed**, so a multi-root job where only
some roots snapshotted needs a conservative floor: the method recorded is the
weakest any root got. `SourceFilesystemIntersection.Intersect` already does
exactly this for the filesystem capability record and is the precedent to copy.

Two pieces of groundwork already exist and should be reused rather than rebuilt:
`LocalFileSystemSource.Probe` resolves the Windows volume root that
`AddToSnapshotSet` needs, and its Linux path already parses `/proc/mounts` for
the longest mount-point prefix — then discards the mount point and returns only
the filesystem type.

> **Built 2026-12 ([Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)).** All three seams
> exist, with no mechanism behind them yet. A `VolumeSnapshotSet` is taken before
> the walk and released when it is disposed; `ScanRoot` carries `ReadPath`, the
> path a walk reads, beside `Path`, the path a person declared; and
> `ConsistencyFloor` records the weakest method any root got, beside
> `SourceFilesystemIntersection`. The groundwork in the paragraph above is still
> unused: step 2 of the amendment's plan reuses it.

> **Built 2026-12 ([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)).** Reused, and corrected: the
> Windows probe resolved the drive's root, not the volume mount point, and now
> finds the volume mounted where a root is; the Linux probe keeps the mount point
> it finds, from the process's own table.

---

## Consequences

**Positive** — a locked Windows file becomes backupable at all, which is a
category of data currently missing rather than merely degraded. A torn read
becomes impossible instead of detected, closing the one gap live capture cannot.
Application-consistent capture becomes reachable where VSS writers cooperate.
The agent stays unprivileged and the keystore rule is untouched. The format,
catalogue, contract and both clients already carry the answer, so a provider
lands visible.

**Negative** — a second process to install, supervise and version, and a local
boundary between it and the agent that has to be authenticated or it becomes a
way to ask a privileged process to snapshot arbitrary volumes. Installation gains
a privileged component, which ADR-0033 worked to avoid.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** Installed as ADR-0033 installs the agent: the agent's
> `install --snapshot-helper` prints its definition for each manager, and a
> person applies it.

**None of it is testable on this project's CI, and that is stated rather than
hidden.** No CI job runs elevated; making one would silently disable the ten-odd
tests that depend on an unprivileged process to observe permission denial at all.
GitHub's Windows runners lack `SeCreateSymbolicLinkPrivilege` — `LocalScanTests`
already records that — and `SeBackupPrivilege` is the same family. macOS runners
cannot grant Full Disk Access; Linux runners are ext4 on a single non-LVM volume.
Following ADR-0033's own precedent: the pure parts — probing, choosing, the
conservative floor, path translation, the fallback to live — are unit-tested on
every platform, and the privileged call itself is a thin shim verified manually.
**A green CI run will not claim to have taken a shadow copy.**

> **Corrected 2026-12 ([Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)).** No longer
> true. Since [ADR-0033 Amendments 4 and 5](0033-hosting-under-an-os-service-manager.md#amendment-4-2026-12--systemds-lifecycle-is-tested-and-a-paths--and--survive-the-unit),
> CI runs a step as root on its Linux and macOS runners, and its Windows runner
> is elevated already, so the helper's privileged calls can be tested on CI. The
> amendment sets out that plan and what stays out of reach.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** A green CI run has
> now taken a shadow copy, on its Windows runner, and released it.

**A new assembly needs a coverage floor** before it can land, and largely
unreachable platform code drags one down. Splitting the untestable shim thinly
from the testable decision-making is what keeps that honest rather than merely
passing.

> **2026-12 ([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)).** `FallbackPlan.SnapshotHelper` has one,
> from its Linux figure. The boundary the paragraph before this names is
> built: the operating system names each caller, and the helper admits only
> the account it was started naming, root and the administrators.

---

## Alternatives considered

**Run the agent elevated.** Simplest by far, and it breaks unattended unlock: the
keystore is per-account, so a service running as `LocalSystem` cannot read a
passphrase seeded by the operator. Solving that means either a second credential
store for the elevated identity — more key material in more places, against
NFR-SEC-009's direction — or prompting at boot, which defeats the point of a
service.

**Do nothing and rely on retry.** Defensible for most files and already
implemented. It leaves the continuously-written file torn-but-reported-clean, and
leaves Windows unable to back up locked files at all. The second of those is not
a degradation; it is absence.

**Increase `ReadAttempts`.** Cheap, and it helps a file that settles. It does
nothing for a file that never settles, and nothing at all for a locked one. It
also cannot be raised far: a failed attempt has already claimed segment object
identifiers, so retries are bounded by more than patience.

> **Related 2026-12 ([ADR-0229](0229-small-files-are-archived-several-at-a-time.md) §5).**
> A failed attempt no longer keeps what it claimed and never appended: the
> session releases those claims, so the next segment with that content writes
> it. Retries are now bounded by patience alone. The walk still does not retry
> a read that raised.

---

## Amendment 1 (2026-12) — accepted, and the engine reads a root through a volume snapshot

**Requirements:** FR-SNP-016 (new)

### Context

The maintainer chose to build this record. Building it is several pieces of
work across three platforms, and the engine had nowhere to put any of them: the
three seams *Structural work this implies* names did not exist. This amendment
accepts the decision, builds those seams with no privileged code behind them,
corrects what *Consequences* said about CI, and sets out the order the rest is
planned in.

One name first. The product already calls a published backup a snapshot:
`SnapshotManifest`, `SnapshotJob`, `snapshot_id`. The operating system's
point-in-time image of a volume is a **volume snapshot** from here on, in code
and in documents ([glossary](../architecture/01-domain-model.md#1-glossary)).
This record's earlier sections say "snapshot" for both, and are read with that in
mind.

### Decision

**The engine reads a root through a volume snapshot when a provider takes one,
and through nothing when none does.**

- A publication asks a provider for the volume snapshots of its roots before
  either walk, and releases them after. The seam is `Filesystem/VolumeSnapshots`:
  - `IVolumeSnapshotProvider` is given the publication's roots as declared. It
    answers with a `VolumeSnapshotSet` that says, for each root, where a walk
    reads it and the consistency method that gives: 1 live, 2 VSS, 3 a
    filesystem's own snapshot, never 4. For a root read live it says why, where
    the provider knows.
  - Disposing the set releases what was taken, once, however often it is
    disposed.
  - `LiveCapture` takes nothing and reads every root where it is declared. It is
    the provider wherever none is given. No host gives one yet, so no backup
    changes.

    > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-sets-setting)).** The service gives a backup the snapshot
    > helper's provider where its set asks to capture through a volume
    > snapshot, and `LiveCapture` wherever it does not.
- `ScanRoot` names a root twice: `Path`, where it is declared, and `ReadPath`,
  where a walk reads it. `ReadPath` is `Path` unless a volume snapshot was taken.
  `MultiRootScan` walks each root from its read path and names what it emits by
  the root's label, as before.
- **The set is taken after the probe and the rules, and before the counting
  walk,** so the count and the capture read the same volume snapshot. It is
  released as soon as the capture walk has drained, because nothing after the
  walk reads a root, and a volume snapshot kept through the upload and the index
  holds its volume's changed blocks for no reader. At the latest it is released
  as the publication ends, whether it published, threw or was cancelled. A
  release that fails is logged (event 2038) and fails nothing.
- **A provider that throws while taking takes the backup live.** Every root is
  read where it is declared, the snapshot records 1, and the reason is logged
  (event 2036), as `SparseProbe` degrades. A cancelled run is cancelled, not
  taken live. A set that answers for other roots than the backup's is released
  and treated the same way, since it would read one folder under another's name.
  A set refuses, as it is made, a root that claims a volume snapshot and is read
  where it is declared, and a method no volume snapshot gives: either would
  record a stronger method than the read.
- **The snapshot records the floor.** `consistency_method` is one signed value,
  as `source_filesystem` is, so `ConsistencyFloor`, beside
  `SourceFilesystemIntersection`, records the weakest method any root got: 1 if
  any root was read live, and the least value otherwise. The least is safe
  because 2 and 3 never meet on one machine: a shadow copy is Windows's only
  mechanism, and a filesystem snapshot every other platform's. A root read live
  with a reason logs the reason (event 2037), naming the root where it is
  declared.

**Every use of a root's path on the publication's path is declared or read, and
each was decided:**

| Use | Path | Why |
|---|---|---|
| The probe: `source_filesystem` and the rules' case sensitivity | Declared | It runs before the set is taken. A volume snapshot is its volume's filesystem — a Btrfs snapshot is Btrfs, a shadow copy the NTFS volume it copies — so the statement is the same, and the Windows probe's volume-root lookup would not resolve a shadow copy's device path. Step 2 extends this probe. |
| The counting walk and the capture walk | Read | What the seam is for. |
| Labels, relative paths, rule subjects | Declared | A path relative to the root is the same wherever the root is read, and the label is the declared root's. |
| The policy manifest's roots (key 10) | Declared | They let an archive re-declare its set ([ADR-0061](0061-adopt-a-destinations-archives.md)), and a volume snapshot's path does not outlive its run. |
| Folder reuse's comparison with the prior snapshot | Declared | It compares the recorded roots. A read path differs every run, so comparing those would reuse nothing. |
| Change hints (`ChangedFolders`) | Declared | They come from the declared volume's journal or watch, as paths in the snapshot. The journal's place is read before the set is taken, so a change made between the two is in the volume snapshot and is also named to the next run, which takes it again. |
| `ScanEntry.FullPath`: opening content and alternate streams, revalidating, detaching | Read | Each names the object the walk read. Revalidation re-stats the volume snapshot, which does not change, so a torn read cannot happen there. |
| `FreeAgain` | Read | An online-only file is freed where it was fetched. Whether one is read through a volume snapshot at all is for the mechanism that meets one first (step 5). |
| `DeviceOf` | Declared | Not on the publication's path. Hosts ask it of declared roots, for the failure-domain comparison (FR-SNP-007). |
| The error manifest | Declared paths, the read's words | Its paths are relative. A failure's detail is the platform's words for the read and may name the volume snapshot's path; it is kept as said. |
| Logs | Declared | Every path the publication logs is relative, and the one new path, a root read live, is the declared one. |

> **2026-12 ([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)).** Step 3b's, with Btrfs, where a real
> volume snapshot exists to test it.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** `FreeAgain` through a shadow copy, an
> online-only file met through one, is step 5b's.

> **2026-12 ([Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)).** An online-only file is the exception to
> the `ScanEntry.FullPath` and `FreeAgain` rows: its content is on no volume
> here, so a volume snapshot holds none of it, and a shadow copy's read of it is
> refused. The walk gives it the path the declared root gives it, so it is
> opened, revalidated and freed where it is declared, and revalidation compares
> what is read there with what the volume snapshot says of the file.

**A finding the mechanism steps inherit.** The walk's identities are read from
the volume snapshot. A Btrfs, ZFS or LVM volume snapshot, and an APFS one once
mounted, reports a device number of its own, different each run. The
unchanged-file short-circuit (NFR-PERF-003) and rename detection compare device
and file id, so they would match no file, and every run through a volume
snapshot would read every file again. A shadow copy is to be checked the same
way. The step that lands the first mechanism makes the walk report the declared
volume's device, and tests that a second run through a volume snapshot reuses
what the first captured.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** Done for Btrfs: a walk told where its root is
> declared names every entry it reads on the volume snapshot's device by the
> declared root's device, and a second backup through a fresh volume snapshot
> reads no file left alone and finds one renamed. "Different each run" holds
> only mostly: the kernel can give a volume snapshot a number the last one
> freed, which the naming makes irrelevant.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** A shadow copy is step 5b's to check.

> **2026-12 ([Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does)).** Checked: a shadow copy
> keeps its volume's serial number and each file's index, so a walk through one
> names its entries as the live walk does with nothing to rename, and a second
> backup through a fresh shadow copy reads no file left alone and finds one
> renamed.

### A correction to *Consequences*

*Consequences* said none of the privileged work is testable on this project's
CI, because no CI job runs elevated. That stopped being true with
[ADR-0033 Amendments 4](0033-hosting-under-an-os-service-manager.md#amendment-4-2026-12--systemds-lifecycle-is-tested-and-a-paths--and--survive-the-unit)
and [5](0033-hosting-under-an-os-service-manager.md#amendment-5-2026-12--the-launchd-lifecycle-is-tested-and-the-definition-names-the-runtime).
On the Linux and macOS runners, CI runs the `ServiceManager` category again as
root, in a step of its own ("Test under the service manager",
`.github/workflows/ci.yml`, filtered by `TestCategory=ServiceManager`), so the
rest of the suite still runs unprivileged and still sees permission denied. The
Windows runner is elevated already: the same step's comment says so, and
[ADR-0033 Amendment 1](0033-hosting-under-an-os-service-manager.md#amendment-1-2026-12--the-scm-lifecycle-is-tested-and-a-failure-says-so)
tests a live SCM there.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** The step is now "Test as root". It runs the
> solution filtered by `TestCategory=ServiceManager|TestCategory=VolumeSnapshot`,
> after a step that makes a Btrfs file system on a loop device for the second.

So the helper's privileged calls can be tested on CI, in a step of that shape.
This is the plan, not something done:

- On the Linux runner, a Btrfs file system or a ZFS pool on a loop device, a
  volume snapshot of it taken and released through the helper.

  > **2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** Btrfs, done; a ZFS pool is step 7's.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** The ZFS pool, done: on a file, with a dataset of its
  > own for each test.

  > **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** And an LVM thin pool on a loop device, with a
  > thin volume of its own for each test.

- On the macOS runner, an APFS local snapshot of the runner's own volume, mounted
  and released.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** Done, of the Data volume, as root,
  > once a step loads the daemon `tmutil` asks.
- On the Windows runner, a shadow copy of its system volume.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** Done, of the volume the runner keeps its
  > temporary folder on, as an administrator, in the suite's own step.

What stays out of reach is narrower than *Consequences* said. A macOS runner
still cannot be granted Full Disk Access, which matters only for the folders the
system protects; a volume snapshot of an ordinary folder needs none. A test whose
platform cannot take one is skipped and says why, and a skipped test proves
nothing about its platform.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** A correction: the macOS runner grants
> Full Disk Access to `/bin/bash`, which starts every step. So CI cannot show
> a process without it, rather than one with it.

### The build plan

The steps below are the planned order. The order may change, and each step will
be its own amendment.

1. **This seam,** built here.
2. **The probe names the mechanism.** The probe keeps the mount point it already
   finds and names the mechanism a root's volume offers, or why none. The reason
   is reported when a set is configured — "this root is on ext4 with no volume
   manager; captures will be live" — not found later in a snapshot's method.
3. **The helper:** its own process and service definition, in ADR-0033's shape;
   a local boundary the operating system authenticates; a surface of take,
   release, and reap by name. Its first mechanism is Btrfs, tested in CI's root
   step. This step also makes the walk's identities the declared volume's.
4. **A set's setting** to capture through a volume snapshot: the configuration
   schema, a contract minor, and both clients.
5. **Windows VSS,** whose interop is this record's open spike. Hand-rolled
   function-pointer calls through `IVssBackupComponents`'s vtable will be tried
   first: they add no dependency, so they raise no licence question under
   [ADR-0019](0019-third-party-dependency-policy.md).
6. **APFS.**
7. **ZFS and LVM.**

> **2026-12 ([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)).** Step 3 is three. 3a, the helper, its
> boundary and the agent's side of it, is built. 3b is Btrfs, tested in CI's
> root step, and it takes the two findings left to step 3. 3c is the helper's
> service definitions, in ADR-0033's shape.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** 3b is built.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** 3c is built.

> **2026-12 ([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)).** Step 2 is built. The reason it names
> is reported by step 4, where a set's setting lands, since until then there is
> no setting to configure.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--a-sets-setting)).** Step 4 is two, as a setting is
> landed here: first the configuration file and the engine, then the contract
> and both clients. 4a, the setting in the configuration file and the service's
> backups honouring it, is built. 4b remains: the contract minor, both clients,
> and the probe's reason reported where a person sets the setting.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract)).** 4b is built: the contract
> minor, both clients and the diagnostic bundle. The probe's reason reported
> where a person sets the setting is a step of its own, 4c.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)).** 4c is built, and with it step 4.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** Step 5 is two. 5a, the binding and the
> mechanism, given to the helper by its host on Windows and proved by a take
> and a release on CI's Windows runner, is built. 5b is what the agent reads
> through: its own account reading through the shadow copy's device, a walk
> through one naming its entries as a live walk does, and an online-only file
> met through one.

> **2026-12 ([Amendment 10](#amendment-10-2026-12--recording-shadow-copies-and-reaping-them)).** The reaping 5a left on Windows,
> a step of its own before 5b, is built: the helper records each shadow copy
> it holds, and the next start deletes by id what one that died left.

> **2026-12 ([Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does) and [Amendment 12](#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy)).** Of 5b, the walk's
> naming is checked and the agent's own account is shown reading through a
> shadow copy; an online-only file met through one remains.

> **2026-12 ([Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)).** 5b is built, and with it step 5: an
> online-only file met through a shadow copy is read where it is declared.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** Step 6 is built: APFS local snapshots,
> taken through `tmutil` and mounted read-only beneath the helper's folder.
> Step 7 remains.

> **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** Step 7 is two. 7a, ZFS, is built: snapshots taken
> through `zfs`, marked as the helper's, and mounted read-only beneath a
> folder of ZFS's own in the helper's folder. 7b, LVM, remains.

> **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** 7b is built: thin snapshots taken through `lvm`,
> read-only and tagged as the helper's, and mounted read-only beneath a folder
> of LVM's own in the helper's folder. Every step of this plan is built.

### Consequences

- A backup is what it was: every host uses `LiveCapture`, and every snapshot
  still records 1.
- A mechanism lands into a publication that reads its volume snapshot, records
  the declared shape and the method every root earned, survives the provider
  failing, and gives back what was taken. The format, the catalogue, the contract
  and both clients already carry the method.
- NFR-OPS-007 holds. A backup taken live after a failed take says so in the
  method its snapshot records, which every client shows; the log says why.

**Built:** `Filesystem/VolumeSnapshots`, `Filesystem/ScanRoot`,
`Filesystem/MultiRootScan` and `Repository/SnapshotPublication`:

- `Filesystem.Tests/VolumeSnapshotSetTests`:
  - The floor of roots one of which was read live is live, and of roots all read
    through volume snapshots alike is their method.
  - A live set reads every root where it is declared; the live provider takes
    nothing.
  - A set releases what it took once, however often it is disposed.
  - A set refuses a root that claims a volume snapshot and is read where it is
    declared, and a method no volume snapshot gives.
  - A single-root and a multi-root walk read each root from its read path, under
    its own label.
- `Repository.Tests/VolumeSnapshotCaptureTests`:
  - A root read through a volume snapshot captures what it holds — a file as it
    was, one since deleted, none made since — at the root's own paths. Both walks
    read the volume snapshot, and neither reads the declared folder.
  - The policy manifest records the declared path.
  - The manifest, the catalogue, and a catalogue rebuilt from the store alone
    record 2 or 3.
  - Of several roots, one read live records 1 and logs why; all read through
    volume snapshots record their method.
  - A provider that throws, or answers for other roots, takes the backup live and
    records 1. A cancelled take cancels the backup.
  - The set is released once: as the capture walk ends, when the publication
    throws before or after that, and when it is cancelled. A release that throws
    leaves the backup published.

---

## Amendment 2 (2026-12) — the probe names the mechanism

**Requirements:** FR-SNP-016 (amended), FR-SNP-008 (amended)

### Context

Step 2 of [Amendment 1's plan](#the-build-plan). Each mechanism the later steps
build has to know, before a backup walks, which volume snapshot a root's volume
offers and what it takes to name that volume to the mechanism; and a person has
to be told when the answer is none, and why. The probe is where that belongs: it
already found each root's volume to name its filesystem in `source_filesystem`,
and on Linux it found the volume's mount point too, then discarded it.

Reading the probe to extend it found it wrong in five ways. Each put a wrong
name in `source_filesystem`, which the snapshot signs, and in the sparse
capability the probe derives from the name:

- **On Linux a mount held a path by string prefix.** A root under `/homes` was
  named by a volume mounted at `/home`.
- **On Linux the mount table's escapes were never decoded.** The table writes a
  space, a tab, a newline and a backslash in a path as `\040`, `\011`, `\012`
  and `\134`, so a root under a mount point with a space in its name matched no
  mount there, and was named by the volume above it.
- **On macOS the name was a constant**, `apfs`, so a root on an HFS+, FAT, exFAT
  or SMB volume was recorded as APFS, and as able to keep holes.
- On Linux a root declared through a link was named by the link's volume, not
  its target's.
- On Windows a root under a volume mounted at a folder was named by its drive
  letter's volume.

The same name is the one a walk records in its `mount-boundary` diagnostic
where it stops at another volume, so that was wrong in the same cases.

### Decision

**The probe describes the volume a root is on, and the volume snapshot that
volume offers.** `IFileSystemSource.DescribeVolume` answers with a
`VolumeDescription`, in `Filesystem/VolumeSnapshots` beside step 1's types:
where the volume is mounted, its filesystem's type, its source — a device, a
ZFS dataset, a network export, a Windows volume GUID path — and a
`VolumeSnapshotOffer`. An offer names one mechanism and carries what that
mechanism will need, or is none and carries why:

| Offer | Offered for | Carries |
|---|---|---|
| VSS | NTFS or ReFS on a Windows volume that is not remote | The volume GUID path |
| APFS | APFS | The volume's device |
| Btrfs | Btrfs | The root directory of the subvolume holding the root |
| ZFS | ZFS | The dataset and its mount point |
| LVM | Any other filesystem on an LVM logical volume | The volume group and the logical volume |
| None | Everything else, and a volume that could not be identified | Why, in words a person can act on |

> **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** LVM is offered for a thin logical volume only. One
> that is not offers none, its reason naming it: "this root is on ext4 on LVM
> logical volume vg/home, which is not thin-provisioned; captures will be
> live".

A reason reads as this record's own example: "this root is on ext4 with no
volume manager; captures will be live". The others name a network file system,
one held in memory, an overlay, a file system in user space, a filesystem with
no mechanism (FAT, exFAT, HFS+), a Windows network drive, a device-mapper volume
that is not LVM, a Btrfs mount of a folder inside a subvolume, and a volume that
could not be identified. A person reads them, so they are resources
([ADR-0031](0031-exception-messages-are-resources.md)).

**Naming an offer takes nothing.** The probe asks the platform what is there,
needs no privilege, and changes nothing.

**Each platform:**

- **Linux** reads `/proc/self/mountinfo`, the process's own table, rather than
  `/proc/mounts`: a mount namespace, and a service's private temporary
  directory with it, is the process's. It resolves the root's links first
  (`realpath`), and a root that does not exist yet is on its nearest existing
  ancestor's volume. A mount holds a path by whole components — `/` holds every
  path, `/home` holds `/home` and `/home/x` and never `/homes` — the longest such
  mount point wins, and of two at one point the later, which hides the earlier.
  Every path field is decoded. Then:
  - **Btrfs** offers the subvolume holding the root, which is not always the one
    mounted: a subvolume inside another has no line in the table. Each subvolume
    has a device number of its own, so the probe climbs from the root while the
    parent is on the same device, no higher than the mount point; the highest
    such directory is the subvolume's root, and its inode number, 256, confirms
    it. A mount of a folder inside a subvolume, as a bind mount makes, reaches
    no subvolume's root, and offers none, saying so.
  - **ZFS** offers the dataset the table names as the mount's source. A nested
    dataset has its own line, so the longest match finds it.
  - A filesystem on a **device-mapper** device whose `dm/uuid` in sysfs starts
    `LVM-` offers **LVM**, its names read from `dm/name` (`vg-lv`, a dash within
    either name doubled). Btrfs and ZFS are judged first, so Btrfs or ZFS on LVM
    offers its own mechanism. Any other device-mapper device, an encrypted one
    for instance, offers none and is named.

    > **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** And only a thin logical volume offers LVM:
    > one whose device sysfs names as kept on its pool's, whose uuid LVM ends
    > `-tpool`. Any other offers none, and its reason says it is not
    > thin-provisioned.
  - A network, memory, overlay or user-space filesystem, or one on an anonymous
    device, offers none, and so does a filesystem on a plain block device: "with
    no volume manager".
- **Windows** finds the volume mount point with `GetVolumePathNameW` — a drive's
  root, or the folder a volume is mounted at — its GUID path with
  `GetVolumeNameForVolumeMountPointW`, its filesystem with
  `GetVolumeInformationW`, and whether it is remote with `GetDriveTypeW`. NTFS
  and ReFS on a volume that is not remote offer VSS; FAT, exFAT and a network
  drive offer none.
- **macOS** asks `statfs`, by its 64-bit-inode layout, for the volume's type,
  mount point and device. APFS offers an APFS volume snapshot; anything else
  offers none.

**The probe's filesystem name is the description's.** `Probe` names the
filesystem of the volume `DescribeVolume` finds, the same way, so the five faults
are fixed in `source_filesystem`, in the sparse capability, and in the
`mount-boundary` diagnostic.

**A source that does not describe a volume says it could not be identified.**
`DescribeVolume` has a default, so the fourteen sources in the solution and its
tests did not all change: it answers `VolumeDescription.NotIdentified`, whose
offer is none. That default can only err towards reading a root live, which is
what every backup does today; it can never claim a mechanism a volume does not
have. The service's paced source, which wraps the local one, asks the source it
wraps.

**The report moves to step 4.** Amendment 1's plan said this step reports the
reason when a set is configured. There is nothing to configure yet: step 4
brings a set's setting to capture through a volume snapshot, with the
configuration schema, a contract minor and both clients. A reason reported
before a person can ask for a volume snapshot would answer a question nobody can
ask yet, through a contract change step 4 makes anyway. So the probe names the
reason here, and step 4 reports it, where the setting it describes lands. No
host asks the probe for a description yet.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)).** Step 4c reports it: the answer to a draft
> gives each root's volume and, where it offers none, this reason in its words,
> as the setting is set.

### A finding step 3 inherits: a nested subvolume in a Btrfs volume snapshot

> **2026-12 ([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)).** Step 3b's, with Btrfs, where a real
> nested subvolume exists to test it.

> **Corrected 2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** The placeholder is not on the volume
> snapshot's device on the 6.18 kernel step 3b was built on, but on the file
> system's own, so today's walk stops at it as at a boundary, with the
> placeholder's made-up metadata; its record still differs from the live one
> and changes with each volume snapshot. A walk through a Btrfs volume
> snapshot now recognises it by its inode number alone and records the folder
> as the declared tree holds it, with the boundary.

A Btrfs volume snapshot holds a subvolume nested in the one it copies as an
empty directory. The kernel makes that directory up as it is looked up: inode
number 2, mode 0755, the snapshot's own device number, and the time it was
first looked up as its modification time.

Today's walk stops at a directory whose device differs from its root's, since
nothing sets `ScanOptions.CrossMountBoundaries`: it records the directory with
its own metadata and a `mount-boundary: btrfs` diagnostic, and nothing beneath
it. Read live, then, a nested subvolume is a directory with nothing in it and a
diagnostic saying why.

Read through a Btrfs volume snapshot, the same folder is the made-up empty
directory, on the snapshot's device, so the walk sees no boundary. It enters
it, finds nothing, and records an empty directory with the made-up metadata and
no diagnostic. Neither walk records anything beneath it, so no file is lost.
But the directory's record differs from the live one, and its modification time
differs every run, so its tree and every tree above it would be written again on
every run; and a walk told to cross boundaries would capture the nested
subvolume's files live and an empty directory through a volume snapshot. Step 3
has to tell the made-up directory from a real one — inode 2 on Btrfs — and
record it as the live walk records the boundary, or take a volume snapshot of
the nested subvolume too.

### Consequences

- `source_filesystem` names the volume each root is on, on every platform. A
  snapshot taken before keeps the name it recorded.
- Each later step has its mechanism's input from the probe: step 3 the
  subvolume's root, step 5 the volume GUID path, step 6 the device, step 7 the
  dataset or the volume group and logical volume.
- A backup is otherwise what it was: every host uses `LiveCapture`.

**Built:** `Filesystem/VolumeSnapshots`, `Filesystem.Local/LocalVolumes`,
`Filesystem.Local/LocalFileSystemSource` and `Agent/PacedFileSystemSource`:

- `Filesystem.Tests/VolumeProbeTests`:
  - A mount holds a path by whole components; the longest holding it wins in
    whatever order the table lists them, and the later of two at one point;
    each of the four escapes is decoded in the root, the mount point and the
    source; a bind mount is a volume of its own; a line the table cannot have
    written is passed over.
  - Ext4 on a plain partition offers none, in this record's words. A Btrfs root
    offers the subvolume mounted there, or the nested one holding it, and a
    mount of a folder inside a subvolume offers none and says so. ZFS offers the
    nearest dataset; LVM its volume group and logical volume, a dash doubled in
    either; another device-mapper volume none, naming it; Btrfs or ZFS on LVM its
    own. Network, memory, layered and user-space filesystems offer none and say
    which. An unreadable table, or one holding no mount for the path, is not
    identified.
  - On Windows, NTFS and ReFS on a volume that is not remote offer VSS, and a
    network drive, FAT and exFAT none. On macOS, APFS offers an APFS volume
    snapshot and anything else none.
  - On the running machine: on Linux a root declared through a link is on its
    target's volume, and the temporary directory is ext4 with no volume manager;
    on Windows the temporary directory's volume offers VSS, and a root under a
    volume mounted at a folder is on that volume; on macOS the temporary
    directory offers an APFS volume snapshot, and a root on an HFS+ volume is
    named hfs and offers none.
  - A source that does not describe a volume says it could not be identified.
- `Hosts.Tests/PacedFileSystemSourceTests`: the paced source asks the source it
  paces.

---

## Amendment 3 (2026-12) — the helper and its boundary

**Requirements:** FR-SNP-017 (new), FR-SNP-016 (amended), NFR-SEC-009 (amended), NFR-PRIV-001 (amended)

### Context

Step 3 of [Amendment 1's plan](#the-build-plan) was the helper and its first
mechanism, Btrfs. Those are two pieces of work, tested in two different
places. The helper, its boundary and the agent's side of it can be tested on
every platform by an ordinary account, with a mechanism that only pretends.
Btrfs needs a real Btrfs file system, which only CI's root step can make. So
step 3 is three steps:

- **3a, this amendment:** the helper and its boundary, and the agent's side
  of it, with no real mechanism behind it.
- **3b:** its first mechanism, Btrfs, tested in CI's root step on a Btrfs file
  system on a loop device. The two findings left to step 3 go with it,
  because only a real Btrfs can test either: the walk's identities reported
  by the declared volume's device ([Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)),
  and a nested subvolume, which a Btrfs volume snapshot holds as a made-up
  empty directory ([Amendment 2](#a-finding-step-3-inherits-a-nested-subvolume-in-a-btrfs-volume-snapshot)).
- **3c:** the helper's service definitions, in ADR-0033's shape: generated
  and printed, never applied, naming the agent's service account as the one
  the helper admits, and tested live in CI's root step as the agent's are
  ([ADR-0033 Amendments 4 and 5](0033-hosting-under-an-os-service-manager.md#amendment-4-2026-12--systemds-lifecycle-is-tested-and-a-paths--and--survive-the-unit)).

### Decision

**The helper is a process of its own, `FallbackPlan.SnapshotHelper`, and its
whole surface is three things:**

- **Take.** Given a path, it takes a volume snapshot of the volume holding
  it. It answers the volume snapshot's name, the root it can be read from,
  and the mount point or subvolume root a read path is relative to.
- **Release.** Given a name it answered, it releases that volume snapshot. A
  name it did not take is refused, so no caller can release a volume
  snapshot an administrator made.
- **Reap by name.** As it starts, it releases every volume snapshot whose name
  begins `fallbackplan-`, since none can be anyone's then. Every minute after,
  it releases each of that prefix that has outlived 24 hours, by the time its
  name carries. It never touches a volume snapshot of another prefix.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)).** And a fourth, which takes nothing: **describe**.
> Given a kind of volume snapshot, it says whether a mechanism of the helper
> takes that kind.

It opens no repository, reads no keystore and holds no key material. That is
now held by a test rather than by this record. `ArchitectureTests/DependencyRuleTests`
keeps the helper's own code clear of every repository, store, use-case, host,
contract, console and diagnostics assembly. It also keeps its project to one
reference, `Filesystem.Local`, and every FallbackPlan assembly the helper loads
to that one, `Filesystem` and `Domain`.

**The helper probes the path itself.** A caller names a path and nothing
else. The helper describes the path's volume with the probe step 2 built, and
chooses the mechanism from the offer that probe finds. A caller that could name
a device, a dataset, a subvolume or a mechanism could point a privileged
process at any volume on the machine, by a name the helper has no way to
check. A path is checked by the same probe that names its volume. A volume that
offers none is refused with the offer's reason. An offer no mechanism takes is
refused, saying so.

The per-mechanism work sits behind an interface the helper owns:
`IVolumeSnapshotMechanism`, which says whether it takes an offer, takes and
releases a volume snapshot by name, and lists the names it finds. This step
ships none: only the tests' mechanism, which makes a folder and pretends. So
every take is refused, with the offer's reason or saying no mechanism takes its
volume snapshots yet, until step 3b brings Btrfs.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** Btrfs is built, and the host gives it to the helper
> on Linux.

**The limits:**

| Limit | Value | Why |
|---|---|---|
| Volume snapshots held at once | 8 | A backup takes one for each volume among its roots, and a machine runs few backups at once. A ninth is refused until one is released. |
| Longest held | 24 hours | A publication releases its own as its capture walk drains. One held a day belongs to a caller that is gone. |
| Time to send a request | 10 seconds | A connection that sends nothing is closed. |
| Connections served at once | 4 | Others wait to be accepted. |
| A message | 128 KiB | Room for the longest path Windows names, at three bytes a character. A longer frame is refused before any of it is read. |

**The boundary is authenticated by the operating system.**

| Platform | Address | Who may connect | Who is admitted |
|---|---|---|---|
| Linux | `/run/fallbackplan-snapshot-helper/helper.sock` | The socket's owner alone: the admitted account where the helper runs as root | The account the helper was started naming, and root, by `SO_PEERCRED` |
| macOS | `/var/run/fallbackplan-snapshot-helper/helper.sock` | The same | The same, by `getpeereid` |
| Windows | the pipe `fallbackplan-snapshot-helper` | The pipe's access list: the helper's own account, the admitted account and the administrators, and a denial to the network, in [ADR-0222](0222-on-windows-the-local-binding-admits-the-services-account-and-the-administrators.md)'s manner | The account the helper was started naming, the system and the administrators, by the caller's own token |

- **The helper is started naming the account it admits:** `--admit`, with a
  user id or a user's name, or a security identifier or an account's name on
  Windows. Step 3c's definitions name the agent's service account. Until then
  the command line does. `--address` names another address, which the tests
  use.

  > **2026-12 ([Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** They do: the account the agent's own definition runs
  > as, by its name, or on Windows its virtual account by its security
  > identifier.
- **The folder is the helper's own.** It makes it, with mode 0755, under the
  run-time directory only root may write. A folder that is a link, or that an
  account other than its owner may write, is refused at start, never repaired.
  A helper started where another is listening refuses to start, before it
  reaps anything. On Windows the pipe is made first or not at all, so another
  account cannot have made it first.
- **A caller not admitted is refused by the name the system gives it.** It is
  answered refused, naming that account, and nothing it sends is read. A
  pipe names its client only once something has been read from it, so on
  Windows the helper reads the request's bytes first, and decodes none of
  them before the caller is admitted. The
  system's answer is `Domain/SocketPeer`, which the service's own local binding
  now reads through too (`Api/Transport/PeerCredentials`). It takes the
  socket's handle, so Domain names no network type, and the helper does not
  reference `Api`. On Windows the helper reads the caller's token as the
  pipe's client, at identification level, which is all the agent's client
  grants.
- **The agent asks only a helper that may be one.** It takes for the helper a
  listener running as root, the system or the administrators, or as the
  agent's own account, which can do nothing to it the agent could not. A
  pipe's name is first come on Windows, and a listener that answered with a
  root of its own choosing would have the agent read another folder under a
  root's name. This is [ADR-0222](0222-on-windows-the-local-binding-admits-the-services-account-and-the-administrators.md)
  §2's rule, narrowed to privilege.

**The protocol is the helper's own: small, versioned, and nothing of the
client-service contract.** A message is a frame: four bytes giving the length
of what follows, most significant first, then one JSON object.

| Message | Members |
|---|---|
| take | `{"version":1,"take":"<path>"}` |
| release | `{"version":1,"release":"<name>"}` |
| taken | `{"version":1,"taken":"<name>","root":"<root>","base":"<base>"}` |
| released | `{"version":1,"released":"<name>"}` |
| refused | `{"version":1,"refused":"<why>"}` |

> **2026-12 ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)).** A fourth request, `describe`, names a kind
> of volume snapshot, and is answered `takes`, naming it, or refused. The
> helper answers from its mechanisms, probing nothing and taking nothing. The
> version stays 1: an older helper refuses it as outside its protocol.

One request is sent on a connection, and one answer is given. A reader takes
only these shapes. It takes one object, no member twice, no member the message
does not have, no empty value, and nothing after the object. A message of
another version is refused, naming version 1. Whatever else arrives is refused,
and the connection is closed. Nothing a caller sends ends the helper. The
contract's version is unchanged, since nothing of it changed.

**The agent's side.** `Filesystem.Local/SnapshotHelperCapture` is an
`IVolumeSnapshotProvider`. It probes each root's volume itself, unprivileged,
groups the roots by the volume their offer names, and asks the helper once for
each volume, not once for each root. Two roots on one volume are read beneath
one volume snapshot. Two roots in two subvolumes of one Btrfs mount are two
volumes. For each root:

- **The read path** is the answered root joined with the part of the root's
  path beyond the answered base, matched by whole components. A root declared
  through a link is joined from where the link leads, as the probe resolves
  it on Linux. A root the volume snapshot does not hold is read live, saying
  so.
- **The method** is 2 for a shadow copy and 3 for anything else.
- **It is read live, saying why,** where its volume offers none, with the
  offer's reason. The same holds where no helper is installed ("no snapshot
  helper is installed; captures will be live"), where the helper refuses,
  with its reason, and where it does not answer within a minute. It holds
  where what listens is not the helper, too. None of these fails a backup.
  Each is the capture there would be without a helper.

The set releases every name it was given, each whatever became of the others.
A release refused fails the set's release, which the publication logs (event
2038) and which fails nothing. A take already asked is not cut off, since the
name it answers is the only way to give back what it took. So a cancelled run
is seen between volumes, and releases what it took before it ends. A take the
helper answers after the agent stopped waiting is released by the helper,
since its name reached nobody.

The client that opens the socket, `Agent/SnapshotHelperClient`, is the
agent's. The agent is already allowed sockets. The provider beside the probe
opens nothing, so the scanner stays off NFR-PRIV-001's list of assemblies that
may reach a network. The helper joins that list, for a socket or pipe of this
machine and never an address on a network.

**No host passes the provider yet.** Step 4's setting is what turns it on.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--a-sets-setting)).** It does: the service passes it to a
> backup of a set that asks.

### Consequences

- A backup is what it was: every host uses `LiveCapture`, and every snapshot
  still records 1.
- The helper builds, runs and refuses every take. Step 3b's mechanism lands
  behind an interface, a boundary and an agent that are already tested.

  > **2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** On Linux it now takes a Btrfs volume snapshot.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** On Windows, a shadow copy.
- The helper logs nothing yet. What it refuses, it says to its caller, which
  logs it as the reason a root was read live (event 2037). Its log, like its
  service definition, is step 3c's.

  > **2026-12 ([Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** It logs, events 4200 to 4299, to its output, which
  > each service manager keeps.
- `FallbackPlan.SnapshotHelper` has a coverage floor of 71%, set
  from its Linux figure of 73.89%, since only a Linux run has measured
  it. Its pipe code runs only on Windows, so the merged figure will be higher.

  > **2026-12 ([Amendment 4](#amendment-4-2026-12--btrfs)).** 78%, from the union of the suite's run and the root
  > step's on Linux, 80.09%.
- The Windows half is compiled everywhere and runs only on CI's Windows
  runner. That runner is elevated, so it admits the test as an administrator.
  The live refusal of an account not admitted is seen there only as the
  access list's and the admission rule's tests. The Linux and macOS runners
  run the suite unprivileged, and see the refusal live.

**Built:** `SnapshotHelper/SnapshotKeeper`, `SnapshotHelper/SnapshotHelperServer`,
`SnapshotHelper/SnapshotHelperHost`, `Filesystem.Local/SnapshotHelperProtocol`,
`Filesystem.Local/SnapshotHelperAddress`, `Filesystem.Local/SnapshotHelperCapture`,
`Agent/SnapshotHelperClient` and `Domain/SocketPeer`:

- `SnapshotHelper.Tests/SnapshotHelperSurfaceTests`:
  - A take answers the name, a root and the base, the subvolume's root for
    Btrfs. A volume that offers none is refused with its reason and reaches no
    mechanism; an offer no mechanism takes is refused saying so; a path that
    is not full is refused unprobed.
  - A mechanism that fails a take is answered refused with what it said, and
    holds nothing against the limit. A release of a name taken releases it,
    and a second is refused; one a mechanism fails is refused and stays the
    helper's to release. A name the helper did not take is refused and
    releases nothing.
  - Starting reaps every volume snapshot of its prefix and none of another.
  - Eight are held at once; a ninth is refused, reaching no mechanism, until
    one is released.
  - One older than 24 hours is reaped by name, and a younger one and another
    prefix are kept.
- `SnapshotHelper.Tests/SnapshotHelperBoundaryTests`:
  - An account not admitted is refused by the name the system gives it,
    unprobed; the admission rule admits the named account and a privileged
    one and no other; the agent takes for the helper only a privileged
    listener or itself.
  - A request that is malformed, too long, cut short, of another version,
    naming a device beside its path, holding a NUL or half a surrogate pair,
    or never sent is refused or cut off, the connection closed, and the
    helper serves the next.
  - A second helper where one listens refuses to start, and what a killed one
    left at its socket is replaced. The socket is its
    owner's alone, in a folder only its owner writes, and a folder others may
    write, or a link, is refused at start and not repaired. On Windows the
    pipe admits the helper's account, the named one and the administrators,
    refuses the network, and names nobody else.
  - Every message the protocol writes reads back as itself.
- `SnapshotHelper.Tests/SnapshotHelperCaptureTests`:
  - Roots on one volume share one volume snapshot; roots on two volumes take
    one each, and the set releases every name. A root at its mount point is
    read at the volume snapshot's root.
  - A root on a volume offering none is read live with its reason and the
    helper is not asked for it. With no helper installed, the helper refusing,
    or not answering in time, the roots are read live saying why, and what it
    took too late is released.
  - A root the volume snapshot does not hold is read live saying so, and the
    volume snapshot is released. A release the helper refuses fails the set's
    release, naming it, after the others are released. A root declared through a link is read where
    the link leads. A cancelled take is cancelled, and what was taken is
    released.
- `SnapshotHelper.Tests/SnapshotReadPathTests`: the read path of roots at,
  below, above and beside a mount point, on POSIX and on Windows, under a
  drive, a folder a volume is mounted at, and a volume GUID path.
- `SnapshotHelper.Tests/SnapshotHelperHostTests`: the helper refuses to start
  without an account to admit, with one the machine does not know, or with an
  argument it does not take, and ends saying why where it may not listen;
  named one by its name, it listens until stopped and exits 0.
- `ArchitectureTests/DependencyRuleTests`: the helper's closure.
  `ArchitectureTests/TelemetrySilenceTests`: the helper is the sixth assembly
  allowed a socket, and Domain and the scanner are not.

---

## Amendment 4 (2026-12) — Btrfs

**Requirements:** FR-SNP-016 (amended), FR-SNP-017 (amended), NFR-PERF-003, NFR-SEC-009

### Context

Step 3b of [Amendment 3's split](#amendment-3-2026-12--the-helper-and-its-boundary):
the helper's first mechanism, and the two findings left to it, the walk's
identities ([Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot))
and a nested subvolume ([Amendment 2](#a-finding-step-3-inherits-a-nested-subvolume-in-a-btrfs-volume-snapshot)).
Building it raised one question none of the earlier amendments answered:
where a volume snapshot lives, which decides who can reach it and whether
the agent, a service of its own, can see it at all.

Reading a real Btrfs volume snapshot also corrected Amendment 2. On the
6.18 kernel this step was built on, the placeholder a volume snapshot holds
for a nested subvolume is not on the volume snapshot's device. It is on the file system's own, the device the mount table names
for every mount of it. Today's walk therefore stops at it as at a
boundary, and records it with the boundary's diagnostic and the
placeholder's made-up metadata. Its record still differs from the live one,
and still changes with every volume snapshot, so the conclusion stands; only
the way to recognise the placeholder changes, since its device cannot be
relied on.

### Decision

**A volume snapshot is kept at its file system's top level.** The helper
keeps each in `.fallbackplan-snapshots`, a folder of the top level that only
root may enter. It reaches the top level through a mount of it
(`subvolid=5`) that it makes for the moment it takes, releases or lists,
in a folder of its own that only root may enter, `volumes`, beneath its
address. Two places were weighed:

| | The file system's top level | A hidden folder beside the subvolume |
|---|---|---|
| Inside the subvolume it copies | Never; the top level itself is refused, since it would hold its own volume snapshots | Never |
| In a tree a backup walks, or a folder a person sees | Not in the usual layouts, which mount subvolumes at `/` and `/home`, or a data disk's subvolume at `/data`, and the top level nowhere | Always: the folder holding a subvolume is the subvolume above it, so `/.fallbackplan-snapshots` sits in `/` beside `/home` |
| Where the folder above the subvolume's mount point is another file system, as `/data` on an ext4 root is | Works | Impossible: a volume snapshot is made in its own file system |
| Needs a mount the agent must see | Yes | No |
| Reached only through the folders the live subvolume is | No: the rule below supplies this | Yes |

Beside the subvolume needed no mount and was as reachable as the live tree
by construction. It is rejected because it puts the folder in a tree the
subvolume above walks and a person sees, in the commonest layout, and has
nowhere to go in a layout as common. The top level costs a mount the agent
must see and a rule about reach; both follow.

**A volume snapshot is shown at `snapshots/<name>` beneath the helper's
folder**, by a read-only bind mount that runs nothing, takes no device and
honours no set-user bit. That is the root the helper answers. The mount of
the top level is gone again by then; the bind outlives it.

**The mount-namespace question.** The agent reads where the helper shows, so
a mount the helper makes must be in the agent's mount namespace. Both run in
the machine's own. The agent's service definition
([ADR-0033](0033-hosting-under-an-os-service-manager.md)) takes no namespace
of its own, and step 3c's definition for the helper must not either: no
`PrivateMounts`, `PrivateTmp`, `ProtectSystem`, `ProtectHome` or any other
setting that gives a unit one. A helper in a namespace of its own would show
its volume snapshots to nobody. A mount made in the machine's namespace
beneath `/run`, which systemd mounts shared, still reaches a unit that does
take a namespace of its own, since that namespace follows the machine's. The
helper's tests in CI's root step run the helper and the walk in one process,
so the namespace question is step 3c's to test live, where both run as units.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** The helper's unit sets none, says why in a comment, and
> is tested live: a volume snapshot it shows is read by a process outside the
> unit, in the machine's namespace, which the unit's own process is in too.
> Only the helper runs as a unit there; the test reads as the agent reads.

**No wider than live.** A volume snapshot keeps every mode, owner and access
list beneath the subvolume root, the root's own included, so beneath the root
every account reads what it reads live. It does not keep the folders above
the root, which may stop an account the root admits: a subvolume inside a
home folder only its owner may enter. Shown beneath the helper's folder,
which every account may pass, its volume snapshot would be past that folder.
So the helper takes one only of a subvolume whose root every account may
reach live: each folder above it must let its owner, its group and everyone
else search it, and carry no access list, which could refuse an account its
mode admits. The rule is judged from modes rather than from one account's
rights. It refuses some subvolumes an account could reach, which are read
live, saying which folder stopped them; it never admits one an account could
not. Showing a volume snapshot to the admitted account alone, in a folder of
that account's, was considered and rejected: a folder the agent may change is
one it could turn into a link to wherever root then mounts.

**Root mounts only beneath folders no other account can change.** The
helper's folder and `snapshots` must be root's and written by no other
account, and `volumes` and the top level's folder root's alone; one that is a
link, or not so, is refused, never repaired, and a volume snapshot taken for a
show that is refused is deleted again.

**Before it takes, the helper checks what it was given.** It opens the
subvolume root by the path its own probe found, not following a link at the
end, and takes it only if the open folder's path is that path and its inode
number is 256, a subvolume root's. A folder or a link put in its place since
the probe is refused. It names the subvolume with `BTRFS_IOC_INO_LOOKUP` and
refuses the top level, subvolume 5.

**Ioctls, not the command-line tool.** The helper takes with
`BTRFS_IOC_SNAP_CREATE_V2` and `BTRFS_SUBVOL_RDONLY`, deletes by name with
`BTRFS_IOC_SNAP_DESTROY`, and mounts with `mount(2)` and `umount2(2)`, each a
source-generated `[LibraryImport]`, so no machine needs `btrfs-progs`.
`BTRFS_IOC_SNAP_DESTROY_V2` deletes by id, but needs kernel 5.7, and a name
in the helper's own folder is all the helper deletes. The ioctl numbers are
the asm-generic encoding's, which x86-64 and AArch64 share.

**Release and reap.** A release stops showing the volume snapshot, at once
where nothing reads it and as soon as nothing does where something does,
deletes it from the top level by name, and removes the folder it was shown
at. Listing finds, on every Btrfs file system the helper's mount table names,
each once, what the top level keeps; and what is shown but kept nowhere,
which a helper that stopped left mounted. The keeper reaps only its own
prefix among those, as before. A file system whose top level the helper
cannot mount is passed over, and what it keeps waits for the next sweep.

**The walk names the declared volume's device** (Amendment 1's finding). A
Btrfs volume snapshot is a device of its own, while inode numbers carry
over. Where a root is read elsewhere, `MultiRootScan` tells the walk where it
is declared (`ScanOptions.DeclaredRoot`). The walk states the declared root,
through a link to where it leads, and names every entry it reads on the
volume snapshot's device by the declared root's device: in its identity, so
the unchanged-file short-circuit and rename detection (NFR-PERF-003) and the
catalogue's identity columns find what the run before captured; and in
revalidation, whether through the walk's descriptor or by path. It keeps the
device it read beside the identity (`ScanEntry.ReadDevice`). The walk's
mount-boundary check compares devices as read, the root's and each folder's,
both the volume snapshot's. Hardlink grouping keys on the inode number and
the product's own device id, neither of which a volume snapshot changes, so
it needed nothing. A declared root that cannot be stated leaves every device
named as read: such a run reads every file again rather than name an
identity it cannot vouch for. A volume snapshot's device can also be the
same on two runs, where the kernel gives the next one a number the last one
freed; the naming makes that irrelevant.

**A nested subvolume is recorded as a live walk records it** (Amendment 2's
finding). Reading through a Btrfs volume snapshot, the walk recognises the
placeholder by its inode number, 2, which no inode of a subvolume's own
carries, whatever device it reports. It records the folder as the declared
tree holds it, from its own stat there, its attributes read by its path, and
the boundary's diagnostic, `mount-boundary: btrfs`, with nothing beneath:
what a live walk records. Two other ways were weighed. Recording the
placeholder with fixed metadata would be stable, but unlike the live record.
Taking a volume snapshot of the nested subvolume too would spend the
helper's eight on a folder whose contents neither walk records. The cost of
the live stat is one stat and one read of attributes for each nested
subvolume, from the live tree, so the folder's own metadata is as it is
during the walk rather than as it was when the volume snapshot was taken, as
the live walk's is. Where the live folder is gone, the placeholder is
recorded at the boundary with its own metadata: the volume snapshot held a
nested subvolume there, and nothing of it. A walk told to cross boundaries,
which no host asks for, records the boundary too, since the volume snapshot
holds nothing of the nested subvolume to cross into.

**CI.** A step before the root step, "Keep a Btrfs file system on a loop
device (Linux)", installs `btrfs-progs` where the image lacks it, makes a
Btrfs file system on a loop device, mounts a subvolume of it at
`/mnt/fallbackplan-btrfs` with the top level mounted nowhere, and names that
folder in `FALLBACKPLAN_BTRFS_FOLDER`. A runner that cannot make one fails
there, by name. The root step Amendment 1 names "Test under the service
manager" is now "Test as root": it passes the folder through `sudo`, runs
the solution filtered by `TestCategory=ServiceManager|TestCategory=VolumeSnapshot`,
and collects coverage, which the merged report unions, since the mechanism
runs nowhere else. The `VolumeSnapshot` tests are skipped elsewhere, saying
what they lack, and run alone: every helper reaps the shared top level as it
starts.

**The host gives the helper Btrfs's mechanism on Linux.** No host passes
the agent's provider yet; step 4's setting does.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--a-sets-setting)).** The service passes it to a backup of a
> set that asks.

### What remains

- **3c**: the helper's service definitions, in ADR-0033's shape and in the
  machine's mount namespace, tested live in CI's root step; its log.

  > **2026-12 ([Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** Built.
- **4**: a set's setting to capture through a volume snapshot, the probe's
  reason reported, a contract minor, and both clients.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-sets-setting)).** 4a, the setting and the service's
  > backups honouring it, is built; 4b, the rest, remains.
- **5**, VSS; **6**, APFS; **7**, ZFS and LVM. Each decides where it shows
  what it takes and answers the reach rule's question, and each is checked
  against the device naming: a shadow copy's identities are Amendment 1's
  open question.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** VSS shows what it takes at the shadow copy's
  > own device, and the reach rule has no folders above a root to judge,
  > Windows letting every account bypass traverse checking. The device
  > naming, and whether the agent's account reads the device, are 5b's.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** APFS shows what it takes at a
  > read-only mount beneath the helper's folder, and judges the reach rule
  > of the volume's mount point, reading macOS's access lists. The device
  > naming holds: a second backup through a fresh local snapshot read no
  > file left alone.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** ZFS shows what it takes at a read-only mount beneath
  > a folder of its own in the helper's folder, and judges the reach rule of
  > the dataset's mount point. The device naming holds: a second backup
  > through a fresh snapshot read no file left alone. LVM remains.

  > **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** LVM: built, of a thin logical volume.

### Consequences

- A backup is what it was: no host passes the provider, and every snapshot
  still records 1. The helper as its host starts it on Linux takes, shows,
  releases and reaps Btrfs volume snapshots.
- Threat model T-16 gains what the helper now mounts and shows, and the
  reach rule that keeps a volume snapshot from showing anyone more than the
  live tree.
- `FallbackPlan.SnapshotHelper`'s floor is 78%, from the union of the
  suite's run and the root step's on Linux, 80.09%, as CI now merges them.
  The suite's run alone measures 50.82%, so the floor fails a run whose root
  step took no coverage.

**Built:** `SnapshotHelper/BtrfsMechanism`, `SnapshotHelper/LiveReach`,
`SnapshotHelper/SnapshotHelperHost`, `Filesystem/ScanModel`,
`Filesystem/MultiRootScan` and `Filesystem.Local/LocalFileSystemSource`:

- `SnapshotHelper.Tests/BtrfsVolumeSnapshotTests`, as root on a Btrfs file
  system:
  - A take keeps a read-only volume snapshot of the subvolume at the top
    level, in a folder only root may enter, and nothing appears in the
    subvolume or the folder above it; it is shown read-only, running
    nothing, taking no device and honouring no set-user bit, holding the
    files as they were; a release stops showing it and deletes it, and the
    subvolume is as it was left.
  - A release deletes the volume snapshot it names and no other.
  - Starting deletes what a helper before it left, shown or not, and keeps
    another prefix.
  - A subvolume beneath a folder not every account may pass is refused,
    naming the folder; the top level is refused; an offer whose path is a
    folder, a link, or a path through a link is refused; none takes anything.
  - A folder it shows volume snapshots in that is a link, or another
    account's, is refused: nothing is mounted through it, and what was taken
    is deleted again.
  - The helper as its host runs it takes and releases one.
- `SnapshotHelper.Tests/BtrfsBackupTests`, as root, the agent's provider and
  client asking the real helper:
  - A backup captures a file as it was when the volume snapshot was taken,
    though it changed before the walk, leaves out one made since, records
    3, and releases what it took.
  - A second backup through a fresh volume snapshot, held on another device
    than the first, takes every file left alone without reading it, and
    finds a renamed one by its identity: it archives nothing.
  - A walk through a volume snapshot names every entry as the live walk
    does, a nested subvolume included, and keeps the device it read.
  - A nested subvolume is recorded as a live backup records it, the same on
    the next run, so no tree above it is written again.
- `SnapshotHelper.Tests/BtrfsMechanismTests`: the mechanism takes a Btrfs
  offer and no other, finds each Btrfs file system in the mount table once,
  by the device it is mounted from, its escapes decoded, and refuses to
  release a name that is not one path component before asking anything.
- `SnapshotHelper.Tests/LiveReachTests`: a folder passes everyone only where
  each class may search it and it carries no access list; every folder
  above a root is judged from the top down, the first that stops one named,
  the root's own mode not judged; one that cannot be stated stops the take.
- `Filesystem.Tests/VolumeSnapshotWalkTests`, with a copy on another device
  standing in for a volume snapshot: a walk told its declared root names
  every entry by that root's device and keeps the device read; revalidation
  answers in the identity's terms through the descriptor and by path; a walk
  of a root where it is declared, or whose declared root is gone, names the
  device read.
- `Filesystem.Tests/VolumeSnapshotSetTests`: a single-root and a multi-root
  walk are told where each root is declared only where it is read elsewhere.

---

## Amendment 5 (2026-12) — the helper's service definitions and its log

**Requirements:** FR-SNP-017 (amended)

### Context

Step 3c of [Amendment 3's split](#amendment-3-2026-12--the-helper-and-its-boundary):
the helper's service definitions, in ADR-0033's shape, and its log. Until now
a person started the helper by hand, naming on its command line the account it
admits, and it logged nothing: what it refused it said only to its caller.
[Amendment 4](#amendment-4-2026-12--btrfs) left these definitions one question
to answer live: whether what the helper, as a service, mounts is in the
machine's mount namespace, where the agent reads it.

Writing them, and their tests, found three things a service needs that the
helper did not do:

- **Stopping it left every volume snapshot it held** shown and kept until its
  next start reaped them, so a helper stopped for good left them for good.
- **It had no handshake with the Windows Service Control Manager.** Started as
  a service, it would never have reported itself running, and the SCM ends a
  service that does not.
- **A stop that came while it was starting** — after it took its address,
  before it had reaped — ended it with an unhandled cancellation, exit code
  134, where a manager's stop should be a clean exit whenever it comes.

### Decision

**The agent prints the helper's definitions, with `install
--snapshot-helper`.** The helper's own `install` was the other choice. The
agent's verb was taken for three reasons:

- **The definition names the account the helper admits, which is the
  agent's.** The agent's `install` already decides that account, from
  `--user`, `--name` and `--target`. Printed by the same verb from the same
  flags, the two definitions name one account, and a person names it once.
- **A definition's machinery is the agent's.** `Agent/ServiceUnit` quotes for
  each manager, names the runtime ([ADR-0033 Amendment 5](0033-hosting-under-an-os-service-manager.md#amendment-5-2026-12--the-launchd-lifecycle-is-tested-and-the-definition-names-the-runtime))
  and runs the binary, not the host that loaded it ([Amendment 6](0033-hosting-under-an-os-service-manager.md#amendment-6-2026-12--a-definition-runs-the-agent-not-the-host-that-loaded-it)).
  The helper may not reference the agent ([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)),
  so its own verb would have meant moving that machinery or copying it. The
  helper's definitions are made by the same builders instead.
- **The helper runs as root.** A verb that prints text is code it does not
  need to carry.

The person who runs it is the one who runs the agent's `install`: an
administrator, once, who reads what it prints and applies it. Nothing is
applied by the verb. The helper is built beside the agent, whose project
references the helper's for that alone. The definition runs the helper's
apphost there, or, where the agent was itself loaded by the dotnet host, that
host running the helper's assembly. With neither, the verb refuses, saying
where it looked.

| Manager | The helper runs as | It admits, besides root or the administrators | Its log is kept |
|---|---|---|---|
| systemd | root, as the unit `fallbackplan-snapshot-helper` | The account the agent's unit runs as: `--user`, or root | In the journal |
| launchd | root, as the LaunchDaemon `com.fallbackplan.snapshot-helper` | The same | In `/var/log/fallbackplan-snapshot-helper.log`, root's alone |
| Windows | LocalSystem, as the service `FallbackPlanSnapshotHelper` | `--user`, or the agent's virtual account, `NT SERVICE\<name>` ([ADR-0033 Amendment 3](0033-hosting-under-an-os-service-manager.md#amendment-3-2026-12--a-windows-service-runs-as-its-own-virtual-account)), by its security identifier | In the Application event log |

**An account is named as the agent's definition names it.** On systemd and
launchd that is by name, as `User=` and `UserName` name the agent's account,
and the helper resolves it as it starts, as the manager resolves the agent's.
A number printed instead would stop matching the day the account was made
again. On Windows the virtual account is named by its identifier,
`S-1-5-80-` followed by the SHA-1 of the service's name in upper case, read
as five numbers. Windows derives it whether or not the agent's service exists
yet, so the two may be registered in either order.

**The systemd unit takes no mount namespace of its own, and says so** in a
comment, for whoever hardens it further. It is hardened only by settings that
leave the namespace alone:

| Setting | Why |
|---|---|
| `NoNewPrivileges=yes` | It runs no other program. |
| `CapabilityBoundingSet=CAP_SYS_ADMIN CAP_DAC_READ_SEARCH CAP_FOWNER CAP_CHOWN` | Each is one the helper fails without, found by taking each away from a helper running under the rest: mounting a file system's top level and deleting a volume snapshot; opening the root of a subvolume another account owns; taking a volume snapshot of one; and giving its socket to the account it admits, without which it does not start. |
| `RestrictAddressFamilies=AF_UNIX` | Its socket is all it opens. |
| `RestrictNamespaces=yes` | It makes no namespace, so it may be refused one. |
| `LockPersonality=yes`, `RestrictRealtime=yes`, `RestrictSUIDSGID=yes`, `SystemCallArchitectures=native` | It uses nothing these refuse. |

Left out, every setting that runs a unit in a mount namespace of its own:
`PrivateMounts`, `PrivateTmp`, `PrivateDevices`, `ProtectSystem`,
`ProtectHome`, `ProtectKernelTunables`, `ProtectKernelModules`,
`ProtectKernelLogs`, `ProtectControlGroups`, `ProtectHostname`,
`ProtectClock`, `ProtectProc`, `ProcSubset`, the path settings from
`ReadWritePaths` to `BindPaths`, `TemporaryFileSystem`, `MountAPIVFS`,
`RootDirectory`, `RootImage` and `DynamicUser`. `PrivateNetwork` too, which
the address families already cover. `DevicePolicy`, since the helper mounts a
file system by its block device. And `MemoryDenyWriteExecute`, which refuses
the runtime's compiler the memory it writes code to.

The LaunchDaemon sets the umask of what launchd makes for it, its log among
them, to 077. The Windows commands grant nothing: LocalSystem needs no grant.

**The helper's process host works under each manager.**
`SnapshotHelper/SnapshotHelperProcess` is in the shape of the agent's
`Agent/ServiceProcessHost`. Ctrl+C and the `SIGTERM` that systemd and launchd
send become one cancellation, and under the SCM
`SnapshotHelper/SnapshotHelperService` bridges `ServiceBase` by [ADR-0033
Amendment 1](0033-hosting-under-an-os-service-manager.md#amendment-1-2026-12--the-scm-lifecycle-is-tested-and-a-failure-says-so)'s
rules: a helper that ends on its own sets the exit code the SCM records, and
one refused before its start is reported fails the start. The agent's host is
not shared. The helper may not reference the agent, and the SCM handshake's
package may not reach `Domain`, which the standalone recovery tool loads. The
rule that tells the SCM apart ([ADR-0033 Amendment 2](0033-hosting-under-an-os-service-manager.md#amendment-2-2026-12--the-scm-is-told-apart-by-being-the-parent))
is shared: it moved from the agent's host to `Domain/ServiceControlManager`,
where both reach it.

- **Stopping releases what it holds, and removes its socket,** once the
  connections it is serving have their answers. A caller still reading one
  loses it either way; left held, it would stay shown and kept until the next
  start. One that cannot be released is logged, and the next start reaps it by
  name.
- **A start that fails says why on standard error, logs why, and exits
  non-zero:** 2 for an argument it does not take or an account the machine
  does not know, and 1 for an address it may not listen at. Under the SCM the
  code is the service's, which `sc query` shows.
- **A stop that comes while it is starting is a clean exit too,** 0, its
  address given back.

**The helper logs, and the log is its output.** Its events are 4200 to 4299,
after the hosts', held unique across the solution and within that range by
`ArchitectureTests/LoggingShapeTests`, as every project's are ([ADR-0043](0043-structured-logging-and-diagnostics.md)
§3):

| Id | Level | Event |
|---|---|---|
| 4200 | Information | Listening, naming its address and the account it admits |
| 4201 | Information | Stopped, with how many volume snapshots it released as it stopped |
| 4202 | Warning | A caller it does not admit, named as the system names it |
| 4203 | Information | A volume snapshot taken: its name, the path asked for, and where it is shown |
| 4204 | Information | One released, by name |
| 4205 | Information | One reaped as it started, which a helper before it left |
| 4206 | Information | One reaped by the sweep, held longer than a day |
| 4207 | Warning | A take refused: the path asked for, and the reason answered |
| 4208 | Warning | A release refused: the name, and the reason answered |
| 4209 | Warning | A request outside its protocol, and the reason answered |
| 4210 | Warning | One it could not reap; the next sweep asks again |
| 4211 | Warning | One it could not release as it stopped; the next start reaps it |
| 4212 | Error | It did not start, and why |

Every record is an event. The sweep logs only what it reaps, so a quiet helper
writes nothing. It reads no file's content and holds no secret, so neither
can reach its log. What the log holds is the paths the agent asks about and
the names of volume snapshots.

**The sink is the helper's own, `SnapshotHelper/HelperLog`.** The agent, as a
service, writes its records to a rolling file in its state directory and
echoes them to its output, which systemd keeps in the journal. The helper
writes the same line, less the sequence the agent's ring numbers records by,
to its output, and keeps no file of its own. It has no state directory; a
file a privileged process writes in a folder the agent's account can change
is one that account could point elsewhere; and the rolling file is
`FallbackPlan.Diagnostics`', which the helper may not reference. Each manager
keeps the output where only root or the administrators can change it: the
journal, the file the LaunchDaemon names, and, on Windows, where a service's
output goes nowhere, the Application event log, each record under the
service's name with its event id.

**Tested live, in ADR-0033 Amendments 4 and 5's shape.** Each class is in
the `ServiceManager` category, so CI's root step runs it on a live systemd
and a live launchd, and its elevated Windows runner on the SCM:

- **systemd**, on the root step's Btrfs file system: the unit `install`
  prints, applied as its guidance says, starts the helper under every setting
  it carries. Its socket is the admitted account's, and its process is in the
  test's own mount namespace. A volume snapshot it takes through the agent's
  client is read by the test, outside the unit, and released. One still held
  as systemd stops it is released by the stop. The stop is clean, the socket
  goes, the helper starts again, and its log is the journal's. A helper
  refused as it starts is a failure systemd records with its exit status, 2,
  and the journal says why.
- **launchd:** the job `install` prints listens, its socket the admitted
  account's. A take and a release round-trip through the agent's client as
  refusals that say why, since no mechanism takes an APFS volume snapshot yet.
  launchd's stop signal is a clean exit, after which the keep-alive starts it
  again; booting the job out removes the socket. Its log is in the file the
  job names, root's alone.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** The take now succeeds. The job takes a
  > local snapshot, which a read outside the job sees as it was, and releases
  > it. launchd's stop releases one still held.
- **Windows:** the commands `install` prints, run verbatim, register a
  service that runs as LocalSystem. Its pipe admits the agent's virtual
  account by the identifier the commands name, its own account and the
  administrators, and refuses the network. A take and a release round-trip as
  refusals, since no mechanism takes a shadow copy yet. The SCM's stop is
  clean, exit code 0, the pipe goes, a second start listens again, and its
  start and stop reach the event log. A helper refused as it starts is a
  stopped service with exit code 2.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** The take is a shadow copy now, which the test
  > reads through as it was, and the release releases it.

The step was built in a container, which runs no service manager. There
these tests were skipped, saying why; they have run only in CI.

### Consequences

- The helper can be installed beside the agent on each platform, and nothing
  installs it. As with the agent, a person applies what is printed. No backup
  asks it yet: step 4's setting does.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-sets-setting)).** A backup of a set that asks does.
- [Amendment 4](#amendment-4-2026-12--btrfs)'s namespace question is answered
  by test, live, where systemd runs.
- The helper's closure of this product's assemblies is unchanged. It gains
  two packages the agent already ships, the SCM's handshake and the logging
  abstraction, so the product's set of packages is unchanged too.
- The agent's project no longer allows unsafe code; `Domain`'s holds the one
  call that asks Windows for a process's parent.
- `FallbackPlan.SnapshotHelper` measures 78.32% on Linux, the union of the
  suite's run, unprivileged, and the root step's, where it measured 80.09%.
  What it gained most is `SnapshotHelperService`, which runs only in a
  process the SCM starts, and no collector instruments one. The floor, 78%,
  stands; CI's merged figure adds the Windows runner's.
- [Threat model T-16](../threat-model.md#t-16-local-privilege-boundaries)
  gains the unit's hardening and what the log holds.

**Built:** `Agent/ServiceUnit`, `Agent/AgentHost`, `SnapshotHelper/SnapshotHelperProcess`,
`SnapshotHelper/SnapshotHelperService`, `SnapshotHelper/HelperLog`,
`SnapshotHelper/SnapshotHelperServer`, `SnapshotHelper/SnapshotKeeper` and
`Domain/ServiceControlManager`:

- `SnapshotHelper.Tests/SnapshotHelperDefinitionTests`:
  - The systemd unit runs the helper as root, admitting the account named,
    and restarts it on failure. It sets nothing that gives it a mount
    namespace of its own, and says why; it is hardened by each setting the
    table names, and not by `MemoryDenyWriteExecute`. A path's `$` and `%`
    are written as their literals, and the runtime is named.
  - The LaunchDaemon runs it as root, admitting the account named, its
    streams kept in its log, root's alone.
  - The Windows commands run it as LocalSystem, admitting the account named,
    grant nothing, and start it. A virtual account's identifier is the one
    Windows gives the service.
  - The account admitted is the one the agent's definition runs as. The
    helper's command is its apphost beside the agent, else the agent's host
    running its assembly, else none.
  - `install --snapshot-helper` prints the helper's definition alone, with
    how to apply it, for each manager.
- `SnapshotHelper.Tests/SnapshotHelperSystemdServiceTests`,
  `SnapshotHelper.Tests/SnapshotHelperLaunchdServiceTests` and
  `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`: the live tests
  above.
- `SnapshotHelper.Tests/SnapshotHelperProcessTests`: the helper's
  executable, sent `SIGTERM`, exits 0, logs its stop and removes its socket;
  started without an account to admit, it says why on standard error and
  exits 2. On Windows, a process the SCM did not start is not taken for one.
- `SnapshotHelper.Tests/SnapshotHelperHostTests`: stopped before it listens,
  it exits 0 and leaves no socket.
- `SnapshotHelper.Tests/SnapshotHelperSurfaceTests`: stopping releases every
  volume snapshot it holds and stops listening.
- `SnapshotHelper.Tests/SnapshotHelperLogTests`: its start, a take, a release
  and its stop are logged by event id; a caller not admitted is logged by the
  name the system gave it; a refused take, release or request is logged with
  the reason answered; reaping is logged by name, as it starts and as a name
  outlives a day; one it cannot release as it stops is logged and left; its
  host writes each record as the agent's line less the sequence, and logs a
  start that fails.
- `SnapshotHelper.Tests/BtrfsVolumeSnapshotTests`, as root on Btrfs: stopping
  leaves nothing shown and nothing kept. What a helper before it left is
  reaped as it starts, the leftover now made by the mechanism alone, as a
  helper that crashed leaves it.
- `ArchitectureTests/LoggingShapeTests`: the helper's range.

---

## Amendment 6 (2026-12) — a set's setting

**Requirements:** FR-SNP-018 (new), FR-SNP-016

### Context

Step 4 of [Amendment 1's plan](#the-build-plan) is a set's setting to capture
through a volume snapshot, with the configuration schema, a contract minor and
both clients; [Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)
added the probe's reason, reported where the setting is configured. Everything a
backup needs to read through a volume snapshot was built by steps 1 to 3, and no
host passed the provider, so every backup was still live.

This repository lands a setting in two steps, as [ADR-0196 Amendments 9](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-9-2026-12--the-write-behind-rooms-size-is-a-setting)
and [10](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-10-2026-12--the-room-is-set-through-the-service)
landed the write-behind room: first in the configuration file and the engine,
then through the service's contract and both clients. Step 4 is split the same
way:

- **4a, this amendment:** the setting in the configuration file, the service's
  backups honouring it, and what a backup says where it reads live.
- **4b:** the contract minor, both clients, and the probe's reason reported where
  a person sets it.

### Decision

**A set's `capture_through_volume_snapshot`, true or false, off unless set.** It
is written only where it is true, as `leave_online_only` is, so a file that says
nothing reads every root live, as every set before it did.

- **A choice of the set, not of the installation.** The helper serves the
  machine, but whether a set's folders need one moment rather than a live read
  is the set's: a folder a database writes, a mail store, a disk image. And a
  set's roots may be on volumes that offer nothing, where the setting would only
  say why at every backup.
- **Off unless set.** A set that asks, on a machine that runs no helper, reads
  every root live and says why at every backup. Asked of every set, that is a
  line in every job and every log for a helper most machines do not run.
- **True or false, not one of several.** A third value was looked for. One that
  fails a backup where no volume snapshot is taken is refused by this record's
  own rule: every platform is offered and none is promised, and reading live is
  never a failure. One that asks only where a volume offers one is what true
  already does, since a root whose volume offers none is read live without
  asking the helper. Nobody needs a third value now, and a later one can read a
  file's true as one of its values.
- **Its name is the glossary's.** It captures through a **volume snapshot**,
  never a bare "snapshot", which is what a backup publishes.

**The configuration moves from schema 15 to 16, with nothing to migrate.** A file
written before names no setting, and every set reads live. Unknown fields are
refused, so a schema-16 file handed to an older build is refused by name. A value
that is not `true` or `false` is refused at load, naming the setting.

**The service's backups honour it.** Where `Agent/BackupRunner` builds a
backup's job, a set that asks gets `Filesystem.Local/SnapshotHelperCapture`,
over the probe of the run's own local source and the agent's
`Agent/SnapshotHelperClient` at the helper's own address on the platform. A set
that does not ask gets `LiveCapture`, as every backup did. The probe is the
local source's own rather than the source a run reads through: that one may be
wrapped, by the background read limit or by a test, and a wrapper that does not
ask the source it wraps describes no volume. A test names another address
through `ServiceOptions.SnapshotHelperAddressOverride`; nothing else does.

**A backup that reads a root live says why in three places, and completes.**
Where no volume snapshot is taken of a root's volume — it offers none, no helper
is installed or listening, the helper refuses or does not answer, what listens is
not the helper — the root is read live, as [Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)
decided. Nothing of that is a failure. It is said:

- in the snapshot, which records 1, and which every client has shown since
  contract 1.18;
- in the log, where each root read live is named with its reason (event 2037),
  or every root with the provider's failure (event 2036), as before;
- and, new, in the job's detail, which ends `read live: <reason>` once for each
  reason, whether the backup completed, is behind or is partial. The
  publication's result carries the reasons, each once, in the order of the first
  root read live for it (`PublishedTreeSnapshot.ReadLiveBecause`). A set that
  does not ask is given no reason by `LiveCapture`, so its detail is as it was.

Three other places were weighed and left:

- **The log alone**, as Amendments 1 and 3 left it. A person who asked for a
  volume snapshot and is not getting one would learn it from a method on a
  snapshot they had already taken, or from a log they had no reason to read:
  the silence this record's Decision names as the failure mode to avoid.
- **A notice.** A notice names a condition a person acts on, and is resolved
  when it clears. A helper not installed is the machine's condition, not a
  set's, so it would raise one notice for each set that asks, for one cause; a
  volume that offers none is acted on only by moving the folder. Where a person
  learns either before a backup is 4b's report, where the setting is set.
- **A field of the set's status**, saying how its last backup read each root.
  That is a change of the contract, which is 4b's. The job's detail is already
  on the wire as text, so 4a changes no contract. 4b should carry the reasons
  on the set's status beside the report.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract)).** The set's status carries
> the reasons at contract 1.113, kept for each set as the files its last backup
> did not fetch are, and both clients show them. The report before a backup is
> 4c's.

**An edit through the service keeps the setting.** The contract carries no field
for it until 4b, so a set saved through the service keeps what the file says, as
a client older than a field keeps that field.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract)).** The contract carries it at
> 1.113. An edit that sends none still keeps what the set has, and true or
> false sets it.

**Direct mode does not ask the helper, and says so.** Asking anyway was the
simpler choice on its face, and correct: a refusal is a reason to read live like
any other. It was not taken:

- **The client is the agent's.** It sits in `Agent` because it opens a socket,
  which the scanner may not (NFR-PRIV-001). The command line references neither
  the agent nor the helper. An assembly both could reach that may open a socket
  is the client-service contract, the peer protocol or the helper itself, and
  the agent's end of the helper's boundary belongs in none of them. Asking would
  mean moving the client there, or copying it, to make every person's command
  line a caller of a privileged process.
- **The helper would refuse it.** It admits the service's account, root and the
  administrators. A person's command line is almost always none of those, so
  asking would read live, saying the helper does not admit this account, on
  nearly every run. Only a direct-mode backup run as root, or as the service's
  own account, loses a volume snapshot it could have had, and the service's
  backup of the same set has one.

A direct-mode backup of a set that asks reads every root live, records 1, and
its report says so, on a line of its own:

```text
consistency    live — direct mode does not ask the snapshot helper; the service's backups of this set do
```

A set that does not ask is told nothing of it.

**The end-to-end tests run in the helper's own test project.** They take a set
declared with the setting, its root a Btrfs subvolume, and back it up with the
service's own runner, as the scheduler starts one, while a helper listens in the
same process. They sit in `SnapshotHelper.Tests`, beside the Btrfs tests before
them, and not in `Hosts.Tests`, where the service's other tests are: every helper
reaps the file system's shared top level as it starts, CI's root step runs the
solution's test projects side by side, and a helper starting in one project would
reap a volume snapshot a test in the other holds. `DoNotParallelize` keeps tests
apart only within their own project.

### What remains

**4b**, as a list for the step that takes it:

- The contract minor: the set's `capture_through_volume_snapshot` on the set's
  descriptor, saved by an upsert where it is given and kept where it is null, and
  answered by the listing; the set's status carrying the reasons its last backup
  read live.
- The probe's reason for each root, reported where a person sets the setting,
  saying whether a helper answers.
- Both clients: the command line's set verbs and its status line, and the
  console's other settings and the set's card.
- The diagnostic bundle's copy of the set.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract)).** Done but the second: the
> contract minor, with the status's reasons; the console's other settings and
> the set's card; the command line's status line, since it has no set verbs; and
> the bundle's copy of the set. The probe's reason where a person sets the
> setting is 4c's.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)).** The second is done too, in the console,
> asking the helper whether it takes what each root's volume offers.

### Consequences

- A set that asks, on Linux, with its roots on Btrfs and the helper running, is
  read through Btrfs volume snapshots and records 3. Anywhere else it reads live,
  records 1, and says why. Every other set is as it was.
- For the first time a host passes the provider, so the helper's privileged work
  is reached from a line of the configuration file, which an administrator
  writes. The boundary [T-16](../threat-model.md#t-16-local-privilege-boundaries)
  describes is unchanged: the service asks only for its sets' roots, which the
  helper probes itself, and only of a helper running as root, the system, the
  administrators or the service's own account.
- A set whose roots offer no volume snapshot and that asks says so at every
  backup, in the job's detail and the log. That is what asking costs where
  nothing can be taken, and why a set does not ask unless it is told to.

**Built:** `Application/ClientConfiguration` (schema 16), `Agent/BackupRunner`,
`Agent/ServiceRuntime` (`ServiceOptions.SnapshotHelperAddressOverride`),
`Agent/ServiceCommandHandler`, `Repository/SnapshotPublication` and
`Cli/OperationGateway`:

- `Application.Tests/VolumeSnapshotSettingTests`: a set that says nothing does
  not ask; the setting round-trips under its name, written only where it is
  made; a schema-15 file loads with every set reading live; a value that is not
  true or false is refused at load, naming it; the schema is 16.
  `Application.Tests/EmailSettingTests`: its pin on schema 15 now holds "at least
  15".
- `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, with no helper listening: a
  set that asks is read live, records 1, completes, and its job's detail and the
  log say why, naming the root; a partial backup of it says why too; a set that
  does not ask records 1 and says nothing of it; an edit through the service
  keeps the setting.
- `Repository.Tests/VolumeSnapshotCaptureTests`: a publication says why its
  roots were read live, each reason once, in the order of the first root read
  live for it; nothing where every root was read through a volume snapshot or
  live with no reason given; and the provider's failure where it threw.
- `Cli.Tests/BackupVolumeSnapshotDirectTests`: in direct mode a set that asks
  records 1, and the backup says the helper was not asked; a set that does not
  ask is told nothing of it.
- `SnapshotHelper.Tests/BtrfsSetBackupTests`, as root on a Btrfs file system,
  the service's runner backing up a set whose root is a subvolume:
  - asking, with the helper listening, it records 3, captures a file changed
    after the volume snapshot was taken as it was, leaves out one made since,
    says nothing of reading live, and releases what it took;
  - the same set not asking reads the change live and records 1, with the helper
    listening;
  - asking, with no helper listening, it records 1, completes, and its job's
    detail and the log say no snapshot helper is installed.

Twenty mutants were killed: a schema-15 file not migrated, a set that says
nothing asking, the schema left at 15, the setting written under another
name, written where it is not chosen, neither written nor read, an edit
through the service dropping it; every set asking and no set asking, each
caught both unprivileged and as root; the job given no provider, and the
helper asked at its own address rather than the one the runtime names; the
job's detail saying nothing of reading live, complete or partial; each
reason given as often as a root gives it, and none carried; and direct mode
saying it of every set, of none, and reading no setting.

---

## Amendment 7 (2026-12) — the setting through the contract

**Requirements:** FR-SNP-018 (amended)

### Context

Step 4b of the [build plan](#the-build-plan). [Amendment 6](#amendment-6-2026-12--a-sets-setting)
put a set's `capture_through_volume_snapshot` in the configuration file and
made the service's backups honour it, and listed what 4b takes: the contract
minor, with the reasons a set's last backup read live on its status; the
probe's reason for each root, reported where a person sets the setting; both
clients; and the diagnostic bundle's copy of the set. Until now a person could
set it only by editing the file, and could learn why a backup read live only
from its job's detail or the log.

The report is a different piece of work from the rest. It asks the probe and the
helper about a draft's roots before anything is saved, so it needs a question of
its own on the wire and an answer the console and the command line can show
beside the setting. Carrying a boolean and a list of reasons needs neither. So
the report is a step of its own, **4c**, and this amendment is 4b without it.

### Decision

**Contract 1.113, additive.**

- `backup_set` gains `capture_through_volume_snapshot`, true or false:
  - a listing says true or false;
  - an upsert that sends none keeps what the set has, and a new set that sends
    none does not ask;
  - true or false sets it.
- The keeping is the one Amendment 6 gave the service, `existing ?? false`, now
  behind the field: `command ?? existing ?? false`. A client before 1.113 sends
  nothing, so its save keeps the setting as it did. A service before 1.113
  ignores the field and keeps what its file says, as it does for every client.
- A set's status gains two fields:
  - `captures_through_volume_snapshot`, true where the set asks, and null
    otherwise, as `leaves_online_only` is;
  - `read_live_because`, below.

**The set's status says why its last backup read live.** Amendment 6 put
`; read live: <reason>` in the job's detail and recommended the status carry the
reasons too. Two shapes were weighed:

- **The job's detail alone.** A client that wants to show a set's reasons would
  find the set's last backup among the jobs and take the reasons out of its
  detail, which the contract describes as what the service wants a person to
  know, not as fields a client reads. And a client asks for the newest jobs
  only, since the journal grows for the life of the installation and a reply
  is capped (contract 1.22), so a set backed up rarely beside one backed up
  often would find its last backup outside what it asked for.
- **A list on the set's status.** This is the one taken.

`read_live_because` holds the reasons the set's last backup gave, in the
service's words, each once, in the order of the first root read live for it: the
same words its job's detail gives after `read live:`. It is null where that
backup gave none, before the set's first backup, and from an older service. A
backup gives none where every root was read through a volume snapshot, and where
the set does not ask, since `LiveCapture` gives no reason.

The reasons are kept for each set as the files its last backup did not fetch
are ([ADR-0193](0193-a-sets-status-says-which-online-only-files-its-last-backup-could-not-fetch.md)):

- one file per set, under `read-live/` in the state directory, by the set's id;
- replaced atomically by each backup the service publishes, and removed by one
  that gives none;
- one that does not read says nothing.

A backup whose reasons are not kept logs it (event 3808), and the status may
give the reasons of the backup before until the next. A backup in direct mode
keeps nothing there. It says on its own report that it did not ask the helper,
and the service's status describes the service's backups.

A count of the roots read live was not carried. A reason names what a person can
act on — a helper to install, a volume that offers none — and two roots read
live for one reason are one thing to do. The method the snapshot recorded is on
the snapshot listing already, since contract 1.18.

**The console.** A set's other settings offer a tick, unticked for a new set,
labelled *capture through a volume snapshot*, with one line above it:

> Ticked, backups read this set's folders through a volume snapshot, so a file
> written during a backup is captured as one moment; this needs the snapshot
> helper running, and where none can be taken a backup reads the folders live
> and says why.

- The set's summary says *captured through a volume snapshot* among its other
  settings, and nothing for a set that does not ask.
- An edit sends what the tick shows, true or false, as it does for
  `leave_online_only` ([ADR-0195 Amendment 1](0195-a-set-may-leave-its-online-only-files-to-their-cloud-provider.md#amendment-1-2026-11--the-console-offers-the-choice-and-says-it)).
  The silence that keeps whatever stands is for a client that cannot see the
  setting.
- The new-set wizard's last step shows the other settings, so it takes the
  setting too.
- A set's card gives each reason its last backup read live on a line of its
  own: *The last backup read live rather than through a volume snapshot:
  &lt;reason&gt;.* It says nothing where that backup gave none.
- The card does not say that a set asks. Leaving online-only files to their
  provider is said there because it costs protection. Asking for a volume
  snapshot costs nothing a person needs told on the overview, and where it is
  not granted, the reasons say so.

The console's relay is generic, so the wire's names reach it as
`captureThroughVolumeSnapshot`, `capturesThroughVolumeSnapshot` and
`readLiveBecause` with no change there.

**The command line edits no set, and this does not give it a way to.** It has no
verb that changes a set's settings: a set is changed in the configuration file
or the console, as [ADR-0189](0189-a-sets-full-walk-is-a-setting-of-the-set.md)
found for the full walk. A verb for a set's settings would be a family of its
own, with every other setting a set has, and is not this step's. Where the
command line describes a set, it says the setting:

- The set's line of `status` prints `capture:volume-snapshot` where the set
  asks, and `read-live` where its last backup gave a reason.
- Beneath the line, each reason is printed in the service's words, indented as
  the set's warnings are:

  ```text
                       read live: no snapshot helper is installed; captures will be live
  ```

- `config-export` prints the file, which says
  `"capture_through_volume_snapshot": true` of a set that asks. That needed no
  change.

**The diagnostic bundle's copy of a set** carries
`capture_through_volume_snapshot`, true or false, in every mode: it is a setting,
not a path or a name. The bundle's status entry does not carry the reasons. The
jobs the bundle carries give them in each backup's detail, rendered as every
job's detail is.

### What this does not do

- **Report the probe's reason before a backup.** That is 4c: where a person sets
  the setting, each root's volume, what it offers or why not, and whether a
  helper answers.
- **Change the helper's protocol.** Nothing here asks the helper anything.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)).** 4c does both: the answer to a draft reports
> each root before a backup, and the helper's protocol gains `describe`, which
> the report asks it.

### Consequences

- A person sets a set's volume snapshot in the console, and sees there why its
  last backup read live. The command line shows both on the set's status line.
- A client before 1.113 changes nothing of the setting, whatever it saves.
- A set that asks and is always read live, on a machine with no helper or a
  volume that offers none, says why on its card and its status line after every
  backup. That is the silence Amendment 6 set out to end, now ended where a
  person looks first.

**Built:** `Api/Results`, `Api/ContractVersion` (1.113),
`Agent/ServiceCommandHandler`, `Agent/BackupRunner`, `Agent/ReadLiveStore`,
`Agent/DiagnosticBundle`, `Cli/CliApplication` and `Web/wwwroot/app.js`:

- `Api.Tests/ContractAdditiveFieldsTests`: the wire names on the set and in its
  status, and an older service's silence on both. `Api.Tests/ConfigurationContractTests`
  pins 1.113.
- `Hosts.Tests/ConfigurationCommandTests`: an edit that says nothing keeps the
  setting, true and false set it, and the listing says true and false; a new set
  that says nothing does not ask.
- `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, with no helper listening: a
  set that asks says so on its status, and after a backup gives the reason it
  read live; a set that does not ask says nothing of either; a set that stops
  asking lets go of the last backup's reasons at its next; the command line's
  status prints both tokens and the reason beneath the set's line; a kept file
  that does not read says nothing. Amendment 6's test of an edit through the
  service moved to `ConfigurationCommandTests`, beside the others.
- `Hosts.Tests/DiagnosticBundleTests`: the bundle's copy of a set says true or
  false.
- `Cli.Tests/StatusVolumeSnapshotTokenTests`: the two tokens, the reasons'
  lines, and nothing where the status says nothing.
- `Web.Tests/CommandRelayTests`, `Web.Tests/StatusRelayNamesTests`: the
  console's names, both ways on the set and in its status.
- `Web.DomTests/VolumeSnapshotDomTests`: the other settings tick and untick it,
  and say what it does and that it needs the snapshot helper; the summary says
  it; an edit sends what it shows; the wizard's last step offers it unticked and
  sends what it shows; a set's card gives each reason its last backup read live,
  and nothing where it gave none.

Red first: the new tests did not compile against the descriptors without the
fields. With the fields in place and nothing else, the pinned version, two of
the command line's four, six of the eleven host tests and all seven of the
console's failed; the relay tests passed, the relay being generic.

Twenty-five mutants were killed. In the service: an edit that says nothing
dropping the setting, an edit ignoring the field as 4a did, a new set that says
nothing asking, and the listing leaving it out; the status saying every set
asks and saying none does, carrying no reasons, the runner keeping none, and a
backup that gave none keeping the last one's. On the wire: the set's name and
the reasons' name renamed, the first caught by the relay as well. In the
bundle: every set said not to ask. In the command line: either token never
printed, the first printed for a set that does not ask, and the status line
leaving off the token or the reasons. In the console: a new set ticked, a set
that asks shown unticked, the tick not read, null sent, the summary silent, the
help not naming the helper, and the card silent.

## Amendment 8 (2026-12) — the report at configuration time

**Requirements:** FR-SNP-018 (amended), FR-SNP-017 (amended)

### Context

Step 4c of the [build plan](#the-build-plan), and the last of step 4. This
record's Decision says the Linux caveat is stated in the product: the probe's
finding is reported at configuration time, "this root is on ext4 with no volume
manager; captures will be live", rather than found later in a snapshot's method.
[Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism) made the
probe say it, in those words. [Amendments 6](#amendment-6-2026-12--a-sets-setting)
and [7](#amendment-7-2026-12--the-setting-through-the-contract) put the setting
in the configuration file, the contract and the console, and made a set's status
say why its last backup read live. That is after a backup. Before one, a person
who ticks the setting is told nothing.

What a root will get depends on two things. One is what its volume offers, which
the probe says. The other is whether a helper is there **and whether it takes
that kind**. Today's helper has one mechanism, Btrfs's; on Windows and macOS it
refuses every take. A report built from the probe and the helper's presence
alone would say "VSS offered, the helper running, captures through a volume
snapshot" on every Windows machine with a helper today, and be wrong on each.
So the service has to learn what the helper takes, and that is a question the
helper's protocol could not answer.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** On Windows the helper now has VSS's
> mechanism, so `describe` answers that it takes `vss`, and the report says
> through a volume snapshot, rightly.

### Decision

**For each root of a draft, the report says three things:**

- the volume it is on: its mount point and filesystem, as the probe finds them;
- what that volume offers, VSS, APFS, Btrfs, ZFS or LVM, or, where it offers
  none, the probe's reason in the probe's words;
- what the setting would give it: through a volume snapshot, or live and why.

**The service learns what the helper takes by asking it: a fourth request of
the helper's protocol, `describe`.** Three ways were weighed:

- **Connect only,** and judge by whether a listener the client trusts answers.
  It is cheap, and it cannot say which mechanisms the helper has, so it would
  make exactly the Windows report above. Nor does the helper see it: a
  connection that sends nothing is answered nothing and logged nothing, read
  until it ends or its ten seconds pass, so a helper that is too old, or wrong,
  looks the same as one that is right.
- **A test take and release.** Its answer would be the most exact, the
  volume's own. It costs the volume a volume snapshot for each question, and
  the console asks as a person types: on Windows a shadow copy takes seconds to
  make and holds the volume's changed blocks while it lives, each counts against
  the eight the helper holds, and each is logged as a take and a release. The
  backup's own take is exact too, and its status says why where it is refused.
  Rejected.
- **`describe`,** naming a kind of volume snapshot. Taken.

| Message | Members |
|---|---|
| describe | `{"version":1,"describe":"<kind>"}` |
| takes | `{"version":1,"takes":"<kind>"}` |

- **A kind is one an offer names:** `vss`, `apfs`, `btrfs`, `zfs` or `lvm`, the
  offer's `Kind` (`Filesystem/VolumeSnapshots`). A reader takes no other, in a
  request or an answer.
- **The helper answers from its mechanisms alone.** Each mechanism names the
  kind it takes. Where one is of the kind asked, the helper answers `takes`,
  naming it; where none is, it refuses: "this snapshot helper has no mechanism
  that takes VSS volume snapshots yet; captures will be live", the words its
  take gives where no mechanism takes an offer. It probes nothing, since the
  request names no path; it takes nothing; it waits for no take being made; and
  it logs nothing, since it changes nothing and is asked as a person types. A
  caller it does not admit is refused before anything it sends is decoded, as
  for every request.
- **A kind, not a path.** Asked of a path, the helper would probe a draft's
  folders as root, at every keystroke, for what the service's own probe already
  says as the account that backs up; what the service needs from the helper is
  what the helper is. A kind is also what differs between platforms today.
- **What a kind cannot say** is whether a take of this volume would be refused
  for the volume itself: a Btrfs subvolume beneath a folder not every account
  may pass ([Amendment 4](#amendment-4-2026-12--btrfs)'s reach rule), a helper
  already holding eight, or a later mechanism that takes only some volumes of
  its kind. There the report says through a volume snapshot, the backup's take
  is refused, and the set's status says why. Judging those before a take would
  put the helper's probe on a draft's paths, which asking by kind avoids.
- **The protocol's version stays 1.** The request is additive, and each side's
  reader takes the new shapes. An agent never sends `describe` to a helper
  before it. **An agent asking an older helper** is refused as asking outside
  its protocol: the older helper logs it (event 4209) and answers "the message
  is not a request the snapshot helper takes: take, naming a path, or release,
  naming a volume snapshot", and the report reads that root live with those
  words, though the older helper would take a Btrfs volume snapshot. That errs
  towards live, as a volume that could not be identified does
  ([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)), never
  towards a volume snapshot that will not be taken. The two are built and
  installed together, so an older helper is one left running across an upgrade,
  and restarting it ends this.
- **Bounded, more tightly than a take.** The service asks through the agent's
  client, whose every request is bounded, and bounds a description at five
  seconds rather than the minute a take is given. A take may wait for a shadow
  copy; a description waits for nothing, so one unanswered in five seconds is a
  helper every one of whose four connections is held, or one not answering. The
  root reads live, saying so. On Windows a helper with no connection free offers
  no pipe, which the client reads after its two seconds as no helper installed.

> **2026-12 ([Amendment 10](#amendment-10-2026-12--recording-shadow-copies-and-reaping-them)).** No longer so on Windows: the helper
> offers its next pipe instance before it serves the one connected, so a
> caller beyond the four takes that instance and waits to be served, and the
> report reads such a helper as not answering within its five seconds, as on
> Linux.

**It is asked in `validate_set_draft`'s answer, at contract 1.114, additive.** A
verb of its own was weighed. The console already asks `validate_set_draft` as a
draft is typed, with the draft's roots, and paints its answer into whatever
dialog is open, with a rule that only the newest answer paints. A second verb
would carry the same roots on the same pause with a staleness rule of its own.
The cost is a probe of each root at each validation: reading the process's own
mount table and stating the root, as the durability warnings' volume lookups
already do for a draft with destinations.

- The command gains `capture_through_volume_snapshot`, what the draft's tick
  shows. True asks the helper, false or none asks it nothing.
- The answer gains `root_volumes`, one for each root the draft names, in its
  order, whether or not the draft asks: the `root` as declared, its volume's
  `mount_point` and `file_system`, the kind it `offers` or null,
  `through_volume_snapshot`, and `live_because`.
  - `through_volume_snapshot` is true where a backup would read the root through
    a volume snapshot, false where it would read it live, and null where the
    draft does not ask.
  - `live_because` is why it would be read live, in the words a backup gives:
    the probe's reason where its volume offers none, whether or not the draft
    asks; and, where the draft asks, the helper's refusal, or why it could not be
    asked.
  - It is null where the draft names no root, and from a service before 1.114.
- **The helper is asked only where the draft asks,** once for each kind its
  roots' volumes offer. Asked always, every keystroke in any set's editor would
  reach a privileged process for an answer nobody asked for. Unticked, a draft is
  told what each volume offers, which is what a person decides the tick by, and
  ticking asks again. A client before 1.114 sends nothing, so it asks nothing.
- **The probe is the service's, as its account,** the local source's own as a
  backup's provider uses, since the account that backs up is the one whose view
  counts. A root that is not a full path is on a volume that could not be
  identified, and is not probed.

**The console.** Beside the tick, in a set's other settings and the new-set
wizard's last step, one line for each root:

```text
/srv/db — btrfs at /srv, which offers a Btrfs volume snapshot: captures will be through a volume snapshot.
/home/me — ext4 at /, which offers no volume snapshot: this root is on ext4 with no volume manager; captures will be live.
C:\Users\me — ntfs at C:\, which offers a VSS volume snapshot: this snapshot helper has no mechanism that takes VSS volume snapshots yet; captures will be live.
```

> **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** The third line now ends "captures will be
> through a volume snapshot." where the helper runs, its VSS mechanism taking
> the kind.

- Unticked, a line says what the volume offers and no more, "/srv/db — btrfs at
  /srv, which offers a Btrfs volume snapshot."; one that offers none gives the
  probe's reason, ticked or not. A volume that could not be identified is said
  in its reason alone: "/mnt/lost — the volume this root is on could not be
  identified; captures will be live."
- A root a ticked draft would read live is said so in this record's own words,
  "captures will be live", and its line is marked.
- The draft asks with what the tick shows, and ticking or unticking asks again.
  The other settings dialog now asks about the draft as it opens, as the
  schedule's and the destinations' do.
- A service before 1.114 reports nothing, and nothing is shown.

**The command line shows no report.** It has no verb that edits a set
([Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract)), and
the report answers a person setting the setting, before saving. The nearest
surfaces were weighed. `status` already says how a set's last backup read and
why, after it. `changes` says what a backup would capture, but runs in direct
mode too, where nothing may ask the helper ([Amendment 6](#amendment-6-2026-12--a-sets-setting)),
so it would give a second and different answer there. A verb asking the report
of a saved set would open the family of set verbs Amendment 7 declined.

**The status's reasons still say "this root".** [Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract)
noted that a reason reads "this root is on…", so a multi-root set's card cannot
tell its roots apart. The report does not make naming them cheap. It is built
before a backup from the probe and the helper, and shares nothing with the
reasons a publication gives, which are kept each once by design
([Amendment 6](#amendment-6-2026-12--a-sets-setting)): two roots read live for
one reason are one thing to do. Naming each root would change the publication's
result, the file each set's reasons are kept in, and `read_live_because`, a
change of its own. Before a backup the report does say which root each reason
belongs to.

### What this does not do

- **Judge a volume before a take.** The reach rule, the eight held, and any
  later mechanism's own refusal are found by the backup, and said on the set's
  status.
- **Name a root in the status's reasons,** above.
- **Give the command line a report,** above.
- **Tell a busy helper from an absent one.** A helper whose every connection
  is held cannot take another caller. On Windows no instance of its pipe is
  free, and the client's connect gives up; on macOS a caller beyond its full
  queue is refused at once. Either reads as no snapshot helper installed, for
  a take as for the report. On Linux the caller waits in the queue and is
  answered as not answering within the bound. Saying the helper is busy is
  left to follow.

> **2026-12 ([Amendment 10](#amendment-10-2026-12--recording-shadow-copies-and-reaping-them)).** On Windows a caller beyond the helper's
> connections now waits, as on Linux, and is answered as not answering within
> the bound; only macOS still reads a busy helper as none installed.

### Consequences

- The Linux caveat is stated in the product: a root on ext4 with no volume
  manager says so, in this record's words, as a person sets the setting. On
  Windows and macOS a root says its volume offers a VSS or an APFS volume
  snapshot and that captures will be live because the helper has no mechanism
  for it yet, which is true today and changes as steps 5 and 6 land, with no
  change here.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--vss)).** On Windows it changed with step 5a: a root on
  > NTFS or ReFS says captures will be through a volume snapshot where the
  > helper runs.
- The helper's surface is four things: take, release, reap by name, and
  describe. Describe takes no path and changes nothing, and it tells an
  admitted caller only which kinds the helper takes.
  [Threat model T-16](../threat-model.md#t-16-local-privilege-boundaries) says
  so.
- No backup changes.

**Built:** `Filesystem/VolumeSnapshots`, `Filesystem.Local/SnapshotHelperProtocol`,
`SnapshotHelper/SnapshotKeeper`, `SnapshotHelper/SnapshotHelperServer`,
`SnapshotHelper/BtrfsMechanism`, `Agent/VolumeSnapshotReport`,
`Agent/ServiceCommandHandler`, `Api/Results`, `Api/ContractVersion` (1.114)
and `Web/wwwroot/app.js`:

- `SnapshotHelper.Tests/SnapshotHelperSurfaceTests`: a description of a kind
  a mechanism takes answers that it does, probing and taking nothing; of any
  other kind, and of every kind where the helper has no mechanism, it is
  refused, naming the kind, in the words of a reason to read live; and it is
  answered while a take is still being made.
- `SnapshotHelper.Tests/SnapshotHelperBoundaryTests`: an account not admitted
  is not told what the helper takes; a description of a kind no offer names,
  one beside a take, and its answer sent as a request are refused; both new
  messages read back as themselves.
- `SnapshotHelper.Tests/SnapshotHelperLogTests`: a description is not logged,
  whatever it answers.
- `SnapshotHelper.Tests/VolumeSnapshotReportTests`: a root whose volume offers
  none is live for the probe's reason, asked or not, and the helper is not
  asked for it; a draft that does not ask is told each offer and asks no
  helper; a draft that asks is told through a volume snapshot where the helper
  takes the kind, and nothing is taken, and live in the helper's words where it
  does not, where none is installed, and where it does not answer within five
  seconds; roots of one kind ask once; an answer of another kind is not
  believed; a root that is not a full path is not identified, and not probed.
- `SnapshotHelper.Tests/BtrfsSetReportTests`, as root on CI's Btrfs file
  system, the service asked to validate a draft rooted on a subvolume: with a
  helper listening, through a volume snapshot, and nothing taken; with none,
  live, saying no helper is installed; not asking, the volume and its offer,
  and nothing of the helper.
- `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, unprivileged on every
  runner: a draft rooted in the temporary folder is told what that folder's
  volume offers, VSS on Windows and APFS on macOS, and that it would be read
  live and why where it asks, and nothing of a helper where it does not; a
  draft naming no root reports nothing.
- `Api.Tests/ContractAdditiveFieldsTests`: the wire names, and an older
  client's and service's silence. `Api.Tests/ConfigurationContractTests` pins
  1.114. `Web.Tests/CommandRelayTests`: the console's names.
- `Web.DomTests/VolumeSnapshotReportDomTests`: the other settings give one line
  for each root, through a volume snapshot or live and why where ticked, the
  offer alone or the probe's reason where unticked, and a volume not identified
  in its reason; ticking asks again; the wizard's last step shows it; an older
  service's answer shows nothing.

Red first: the new tests did not compile without the fields, the messages and
the report. With those in place and nothing behind them, the pinned version, two
of the three host tests, twenty-one of the helper project's fifty-three it
filtered to, and all four of the console's failed; the wire names and the relay
passed, the relay being generic.

Forty mutants were killed. In the report: a root offering none ignoring
whether the draft asks, or losing the probe's reason; a helper's refusal
believed as taking, and an answer of another kind believed; the helper asked
once per root rather than once per kind, and of the wrong kind; a root that is
not a full path probed; and the minute a take waits in place of five seconds.
In the service: the helper asked whatever the draft says, and never asked, each
caught both unprivileged and as root on Btrfs; and no report at all. In the
protocol: `describe` and `takes` each written under another name and each not
read, and any kind read. In the helper: a description not answered, every kind
taken, no kind taken, a description that waits for a take and logs, and
Btrfs's mechanism naming another kind, caught as root. On the wire:
`root_volumes`, `live_because`, `through_volume_snapshot`, `offers` and the
draft's `capture_through_volume_snapshot` renamed, the first and the last
caught by the relay as well. In the console: through a volume snapshot said
otherwise, why live left out, no offer said otherwise, a line read live not
marked, the tick not read for the draft, ticking not asking again, the other
settings not asking as they open, the report not painted, the draft never
asking, and a volume not identified said as one at a mount point.

---

## Amendment 9 (2026-12) — VSS

**Requirements:** FR-SNP-017 (amended), FR-SNP-016 (amended)

### Context

Step 5 of the [build plan](#the-build-plan), and this record's open spike:
*What is not yet decided* left the VSS interop path open, and Amendment 1 said
hand-rolled function-pointer calls through `IVssBackupComponents`'s vtable
would be tried first, since they add no dependency.

Step 5 is two, as step 3 was, because its two halves are tested in two
different ways:

- **5a, this amendment:** the binding, the mechanism behind the helper, and
  the helper's host giving it that mechanism on Windows, proved by taking and
  releasing a real shadow copy on CI's Windows runner as an administrator.
- **5b:** what the agent reads through. Whether the agent's own account, a
  service's virtual account and no administrator, reads through the root 5a
  answers; whether a walk through a shadow copy names each entry as the live
  walk does ([Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)'s
  finding, NFR-PERF-003); and `FreeAgain`'s question of an online-only file
  read through a volume snapshot.

This step was built in a Linux container, which runs no Windows code. Its
Windows half compiled there and runs for the first time on CI's Windows
runner, so each call is a small step whose failure names the call and the
HRESULT it answered, and each test says which call failed and with what code.

### Decision

**The binding is hand-rolled and adds no dependency.** Nothing here touches
[ADR-0019](0019-third-party-dependency-policy.md): no package, and no native
library but Windows' own.

- `CreateVssBackupComponentsInternal`, which `vssapi.dll` exports and the
  SDK's `CreateVssBackupComponents` wraps inline, is a source-generated
  `[LibraryImport]`, as is `CoIncrementMTAUsage` in `ole32.dll`. Both load
  from the system folder alone, so a file of that name beside the helper is
  never loaded as LocalSystem.
- Every other call goes through a vtable: `IVssBackupComponents`' and
  `IVssAsync`'s, each a `delegate* unmanaged[Stdcall]` function pointer read
  from the slot the header declares.
- **Every HRESULT is checked**, and a failure names the call and the HRESULT,
  by the name the headers give it and its code:
  `IVssBackupComponents::DoSnapshotSet failed with VSS_E_MAXIMUM_NUMBER_OF_SNAPSHOTS_REACHED (0x80042317)`.
  A Win32 error no table names is `HRESULT_FROM_WIN32(n)`. A failed take that
  then fails to give back what it began names both.
- **A `VSS_ID` passed by value is a `Guid` passed by value**, so the runtime
  lays its sixteen bytes out as each platform's convention does: a pointer to
  a copy on x64, two registers on ARM64. Declaring it as a pointer would be
  right on x64 only.
- A `bool` of `SetBackupState` is a 32-bit 0 or 1. The header declares a byte,
  and an argument has a register or stack slot of its own on x64 and ARM64,
  so the callee reads the same truth whichever width it reads.
- **`VSS_SNAPSHOT_PROP` is laid out as `vss.h` lays it out**: 128 bytes in a
  64-bit process, its device's string at offset 40, its attributes at 104.
  Its six strings are freed with `CoTaskMemFree` once read, as the SDK's
  `VssFreeSnapshotProperties` frees them, each once, and each pointer cleared.
- **A process that is not 64-bit is refused** before VSS is asked: VSS takes
  no shadow copy for a requester under WOW64.

**The slots, and where they were checked.** Nothing checks a vtable slot at
compile time: a wrong index calls another method with these arguments. Each
was read from the public headers, for order and layout only, and nothing was
copied:

| Interface | Method | Slot | Checked against |
|---|---|---|---|
| `IUnknown` | `Release` | 2 | Every COM vtable |
| `IVssBackupComponents` | `InitializeForBackup` | 5 | mingw-w64 `vsbackup.h`; Wine `vsbackup.idl` |
| | `SetBackupState` | 6 | The same |
| | `AbortBackup` | 15 | The same |
| | `SetContext` | 35 | The same |
| | `StartSnapshotSet` | 36 | The same |
| | `AddToSnapshotSet` | 37 | The same |
| | `DoSnapshotSet` | 38 | The same |
| | `DeleteSnapshots` | 39 | The same |
| | `GetSnapshotProperties` | 42 | The same |
| `IVssAsync` | `Cancel`, `Wait`, `QueryStatus` | 3, 4, 5 | mingw-w64 `vss.h`; the Windows SDK's own metadata, as Microsoft's generated Rust bindings carry it |

The two sources for `IVssBackupComponents` are less than two: mingw-w64's
header is generated by Wine's IDL compiler from an IDL of the shape Wine
publishes, and the order this step was planned with agreed with both.
Microsoft's metadata leaves `IVssBackupComponents` out, the SDK declaring it
in C++ rather than IDL, as *What is not yet decided* found, so no source
derived from Microsoft's own header was found for it. CI's take is the last check: every slot used is
called by it, and a wrong one fails the take, naming the call. The
argument types were read from the same headers. A slot changed by accident
fails a test on every platform, since `VssBindingTests` pins each.

**The context is `VSS_CTX_FILE_SHARE_BACKUP`.** It is
`VSS_VOLSNAP_ATTR_NO_WRITERS` alone: no writer is involved, and the shadow
copy is neither persistent nor kept from release, so it goes when the
components that took it are released or their process ends. That is this
record's Decision for Windows, "VSS, non-persistent, no writers by default".
Three were weighed:

- **`VSS_CTX_BACKUP`**, the default, is non-persistent too, but involves every
  writer: each is asked to freeze and thaw, the backup must gather their
  metadata and status and tell them it completed, and a writer that fails or
  hangs fails the shadow copy. Application-consistent where writers
  cooperate, which this record leaves for later, and not "no writers".
- **The persistent contexts**, `VSS_CTX_CLIENT_ACCESSIBLE`,
  `VSS_CTX_APP_ROLLBACK` and `VSS_CTX_NAS_ROLLBACK`, outlive their requester,
  so a helper that died would leave one for the next to find, by an id the
  helper could keep only on disk; and some are offered on Windows Server alone.
- **`VSS_CTX_FILE_SHARE_BACKUP`.** Taken.

`SetBackupState` is called, with no components selected, no bootable system
state, no partial files, and `VSS_BT_COPY`. Microsoft's sample requester,
vshadow, sets the backup state after `InitializeForBackup` and `SetContext`
whatever the context; with no writer involved it tells nobody anything, and a
copy backup is the type that changes no application's backup history were a
writer ever involved. Whether this context needs it at all is not known;
calling it where it is not needed costs nothing, and leaving it out where it
is needed would fail every take. CI
checks the context took: VSS describes the shadow copy with the no-writers
attribute, and with neither the persistent nor the no-auto-release one.

**COM is in the multithreaded apartment, and `CoInitializeSecurity` is not
called.** The components hold proxies to the VSS service, which belong to the
apartment they were made in, and a release comes on another thread, perhaps a
day after the take. The process keeps the multithreaded apartment for its life
with `CoIncrementMTAUsage`, and every call runs on a thread-pool thread, which
nothing here puts in a single-threaded one. As for `CoInitializeSecurity`:
VSS's guidance for requesters asks for it so that writers can call back into
the requester, and a context with no writers makes no such call. As a client,
COM's defaults, which identify the caller to the VSS service, let VSS find it
an administrator or LocalSystem. That was found by reading the guidance and
the context's definition, not by running it. The tests are the proof:
they make every call without it, in the test runner's own process and in the
helper's, as an administrator, and under the SCM as LocalSystem. A requester
that did call it would decide it for the whole process, once.

**The sequence.** For the volume GUID path the probe's VSS offer carries
([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)), with the
separator `AddToSnapshotSet` requires:

1. `CreateVssBackupComponentsInternal`;
2. `InitializeForBackup`, with no document of an earlier backup;
3. `SetContext(VSS_CTX_FILE_SHARE_BACKUP)`;
4. `SetBackupState`, as above;
5. `StartSnapshotSet`;
6. `AddToSnapshotSet`, for the system's default provider;
7. `DoSnapshotSet`, waited for;
8. `GetSnapshotProperties`, for the shadow copy's device,
   `\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN`.

There is no `PrepareForBackup`, nor the `GatherWriterMetadata` the documented
order puts before it. Both are the writers' part of a backup, and a set taken
with no writers has none to prepare; vshadow calls neither, nor selects
components, when its context carries the no-writers attribute, and goes from
`AddToSnapshotSet` straight to `DoSnapshotSet`. The first take on CI's
Windows runner called `PrepareForBackup` between the two, and VSS refused it
as out of sequence (`VSS_E_BAD_STATE`, 0x80042301), after every call before
it had succeeded.

Each asynchronous call is waited for at most two minutes. It succeeded only
where the wait and the status query did and the status says it finished; one
still running is cancelled, saying so. A take that fails after the set was
begun aborts the backup, as VSS asks of one that ends before `DoSnapshotSet`
returns, or deletes the shadow copy where one was made, then releases the
components.

**Held by holding the components, under the keeper's name.** VSS names no
shadow copy, so the keeper's name, `fallbackplan-` and the time
([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)), maps to
the shadow copy's id and the `IVssBackupComponents` that took it, held for as
long as the helper holds the shadow copy. **A release** deletes that shadow
copy by its id (`DeleteSnapshots`, one object, forced), then releases the
components, which would release it anyway. One that deletes none fails the
release, naming it. The calls block for as long as VSS takes, so each take and
release runs on a thread-pool thread, and a take already begun runs to its
end, bounded by its waits.

**Non-persistence, and reaping.** A shadow copy taken in this context goes
with the components holding it when they are released. It was expected to go
with the process holding them too, once COM ran down what a dead client held,
three missed two-minute pings at most. CI showed otherwise:

- A helper's own process, killed holding a shadow copy, takes the shadow
  copy's name with it at once, but `vssadmin` still listed the shadow copy
  eight minutes later, when the test stopped waiting. How long VSS keeps a
  dead requester's shadow copy is not known; it may be until the service
  stops or the machine restarts.
- Another process's components delete it by its id. The test now shows that
  rather than waiting, so the operation a reaper needs is proven.
- The mechanism still names only what it holds, so a helper starting reaps
  nothing on Windows, and the sweep releases only what this helper holds
  longer than a day. Reaping what a dead helper left, as ADR-0033's answer in
  this record's Decision said the next run would, needs the helper to record
  each shadow copy it holds, by the keeper's name and the shadow copy's id,
  where only the system's account and the administrators can write: a
  record another account could write would have the helper delete any shadow
  copy it named. That is a step of its own, before 5b. Until it is built, a
  helper that crashes holding a shadow copy leaves it, using the volume's
  shadow storage, until VSS lets it go.

> **2026-12 ([Amendment 10](#amendment-10-2026-12--recording-shadow-copies-and-reaping-them)).** That step is built. The
> helper records each shadow copy it holds, by the keeper's name and its id,
> in a registry key beneath `HKEY_LOCAL_MACHINE\SOFTWARE` that it uses only
> where the system's account or the administrators own it and no other
> account but the installer may change it. The record is written after
> `AddToSnapshotSet` and before `DoSnapshotSet`, and removed once the shadow
> copy is deleted or VSS no longer has it. The mechanism names what is
> recorded as well as what it holds, so a helper starting reaps what one that
> died left, deleting it by its id from components of its own.

**What a take answers: a name of the shadow copy's own.** The helper links
`\??\FallbackPlan-ShadowCopy-{id}` to the shadow copy's device in the object
manager, `{id}` the shadow copy's id, and answers
`\\?\FallbackPlan-ShadowCopy-{id}\` as the root; the base is the volume's
mount point, as the probe found it. The agent's provider joins a root beneath
it as it already did, a shape its tests have held since
[Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary). Four were
weighed:

| | The device | A name in the object manager, held open | A link beneath the helper's folder | `ExposeSnapshot` |
|---|---|---|---|---|
| What the helper makes | Nothing | A link object, made temporary, whose handle it holds | A directory link, as Btrfs's bind mount shows its volume snapshot | A drive letter or a folder the volume is mounted at |
| What a helper that dies leaves | Nothing: the device goes with the shadow copy | Nothing: the name goes with its last handle, so with the process | A link to a device that is gone, for the next start to remove by name | Believed to need a persistent shadow copy, which outlives its requester; not tried |
| The path a walk reads | `\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\`, which a file API does not keep as a root | `\\?\FallbackPlan-ShadowCopy-{id}\`, a root as a volume GUID path is | A short one | A short one |
| Whether the agent's account reads through it | 5b's question | 5b's, and whether it finds the name besides | 5b's, and the link's evaluation besides | 5b's |

The device was taken first, and CI's first take showed it cannot serve. A
file API takes `\\?\GLOBALROOT\` for the root of the device's path, so it
trims the separator that ends the device as a folder, and the device with no
separator after it opens the volume rather than its root folder: the root
itself was not found and would not list ("The parameter is incorrect"),
though every path beneath it read. A set whose root is the volume's mount
point would not have been read at all. The name is taken: it leaves nothing
behind, as the device did, and it is a root. Made by the system's account, as
the helper runs, it is in the global namespace, which every account looks in;
made by an administrator's process, as the tests run the helper, it is in that
logon session's, which every process of the session sees.

**5b's question, with what is known.** Whether `NT SERVICE\<agent>`, the
agent's virtual account, reads through the name and the device it links to:

- A shadow copy keeps every file's and folder's access list as the volume had
  it when taken, so beneath the volume's root an account may read what it
  could read then.
- Windows grants every account "Bypass traverse checking" by default, so the
  folders above a root do not stop a read by full path, live or through a
  shadow copy. Btrfs's reach rule ([Amendment 4](#amendment-4-2026-12--btrfs))
  had to judge those folders; this has none to judge.
- An ordinary account has been seen to read through a shadow copy's
  `GLOBALROOT` device where a file's own access list let it: CVE-2021-36934,
  in which the registry hives' lists were too wide, was exploited that way.
- Not known: whether a service's virtual account may open the device, which is
  the device's own security descriptor's question, or whether a shadow copy
  taken with no writers and not persistent differs. Testing it needs a process
  running as a virtual account, which is a service of its own and its own
  step. 5a's proof is the take and release as an administrator.
- The agent's provider reads live where its account cannot read what the
  helper answered (below). That makes a wrong answer here safe; it does not
  make it right, and the question stays 5b's.

**The helper's host gives it the mechanism on Windows.** On Linux Btrfs's, on
Windows VSS's, on macOS none yet. `describe` names `vss` as a kind it takes,
so [Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)'s
report says, of a root on an NTFS or ReFS volume with the helper running,
"captures will be through a volume snapshot", with no change there. And the
service's backup of a set that asks, on Windows, with the helper running, now
reads through the shadow copy and records 2. CI runs one such backup as an
administrator. As the agent's own account it is 5b's question.

> **2026-12 ([Amendment 12](#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy)).** Answered: the agent as its own
> service's virtual account, no administrator, reads through the name the
> helper answers as LocalSystem, and its backup records 2, on two runners.

**2026-12. A volume snapshot the agent cannot read is read live.** Giving the
helper VSS before 5b must not let a set that asks fail a backup it would have
finished live: every platform is offered and none promised, and reading live
is never a failure. So the agent's provider, `Filesystem.Local/SnapshotHelperCapture`,
reads the root the helper answers before it uses it, by opening it and
reading one entry, the cheapest real read on every platform. Where that fails,
the provider releases the volume snapshot at once and reads that volume's
roots live, saying "this account cannot read the volume snapshot the helper
took (&lt;the platform's words&gt;); captures will be live". A release the helper
refuses there stays the set's to release, so the set's release says so, as
for any other. The read errs one way only: a root the agent may pass but not
list, a Btrfs subvolume's of mode 711 for instance, is read live though a root
beneath it could have been read through, which costs the volume snapshot and
never the backup. Reading each root where the walk would read it instead was
weighed and left: a root missing from the volume snapshot is the run's own
refusal to make, not this check's. On Windows the read is what stands between
5b's open question and a failed backup.

**CI.** The Windows runner runs every test elevated, as `runneradmin` with
User Account Control off, in the suite's own step, which takes no filter. So
the `VolumeSnapshot` category runs there already, and these tests join it: a
green run of main shows `SnapshotHelperWindowsServiceTests`
passing, as only an elevated process could, and the category listed in its
Windows results. No step changed; the root step's comment now says so.

**The records that said Windows refuses VSS** carry dated notes: Amendment 5's
Windows bullet, Amendment 8's context, example and consequences, and the
comments of the tests that stood for a Windows helper with no mechanism.
`SnapshotHelperWindowsServiceTests` held that the SCM's helper refused a take;
it now holds that it takes a shadow copy, which the test reads through as it
was, and releases it.

### What remains

- **Reaping**: recording each shadow copy the helper holds where only the
  system's account and the administrators can write, and deleting by id, as
  a helper starts, what one before it left.

  > **2026-12 ([Amendment 10](#amendment-10-2026-12--recording-shadow-copies-and-reaping-them)).** Built.
- **5b**: the agent's own account reading through the name, a walk through a
  shadow copy naming its entries as a live walk does, and an online-only file
  met through one.

  > **2026-12 ([Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does)).** The walk's naming:
  > checked, with nothing to build. The agent's own account and an online-only
  > file remain.

  > **2026-12 ([Amendment 12](#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy)).** The agent's own account:
  > shown reading through, with nothing to build. An online-only file remains.

  > **2026-12 ([Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)).** An online-only file: read where it
  > is declared. Built.
- **6**, APFS; **7**, ZFS and LVM.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** APFS: built.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** ZFS: built. LVM remains.

  > **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** LVM: built, of a thin logical volume.

### Consequences

- On Windows a set that asks, with the helper running, is read through a
  shadow copy and records 2, a crash-consistent image of each volume, so a
  file held open with no sharing, which live capture cannot open at all, is
  reachable through the shadow copy's name where its access list lets the
  reader. Whether the agent's account is such a reader is 5b's to show; where
  it is not, the set reads live, says why, and completes.
- The console's report tells a person setting the setting on Windows that
  captures will be through a volume snapshot where the helper runs.
- [Threat model T-16](../threat-model.md#t-16-local-privilege-boundaries)
  gains the second mechanism: the helper runs as before, as LocalSystem, and
  VSS takes a shadow copy only for LocalSystem, an administrator or a backup
  operator; it mounts nothing and writes nothing to a disk, and the one thing
  it makes, a name for the shadow copy's device in the object manager, goes
  with its handle; and what it takes goes with it when it releases it, though
  not, CI showed, when it dies (above).
- The helper's surface, protocol, limits and log are unchanged. No contract
  changes.
- `FallbackPlan.SnapshotHelper`'s VSS code runs only on CI's Windows runner,
  whose coverage the merged figure already unions; the floor, 78%, stands.

**Built:** `SnapshotHelper/Vss`, `SnapshotHelper/VssBackupComponents`,
`SnapshotHelper/VssMechanism`, `SnapshotHelper/ShadowCopyName`,
`SnapshotHelper/SnapshotHelperHost` and
`Filesystem.Local/SnapshotHelperCapture`:

- `SnapshotHelper.Tests/VssBindingTests`, on every platform: each slot called
  is the header's; the context has no writers and is neither persistent nor
  kept from release, the backup a copy, and a deletion of one shadow copy;
  each HRESULT a requester meets is named with its code, any other Win32 error
  by its number, and anything else by its code; a failed call names the call
  and carries its HRESULT; the shadow copy's properties are laid out as the
  header lays them, read, and each string freed once and cleared, none freed
  that is null; the root answered is a name of the shadow copy's own as a
  root, which on Windows every file API keeps where it trims the device as a
  folder; the name links to the device as the object manager names it, and a
  device it does not name is refused; a root at the mount point reads at the
  root answered; a volume is named with its separator; a process that is not
  64-bit is refused.
- `SnapshotHelper.Tests/ShadowCopyNameTests`, on Windows, unelevated, with the
  temporary folder's own volume for the device: a name's root lists, reads
  and names that device while it is held, and is gone once disposed; a second
  name for the same shadow copy is refused, naming it.
- `SnapshotHelper.Tests/VssMechanismTests`, on Windows: it takes a VSS offer
  and no other, as the kind `vss`; holding nothing it names nothing; a release
  of a name it does not hold has nothing to release.
- `SnapshotHelper.Tests/VssVolumeSnapshotTests`, on Windows, elevated: a take
  answers its name as the root, linked to its device, and the mount point; the
  root lists, and a file written before it reads through the root as it was;
  VSS describes it as a copy of the volume offered with no writers, not
  persistent, not kept from release; it is held by the keeper's name; a
  release leaves neither the name nor a shadow copy `vssadmin` lists. The same
  through the helper's surface, and as its host runs it; stopping the helper
  releases every one it holds; a helper process killed holding one takes its
  name with it at once, and another process's components delete the shadow
  copy it left by its id.
- `SnapshotHelper.Tests/VssBackupTests`, on Windows, elevated: a backup
  through the agent's provider and the helper reads beneath the name,
  captures a file as it was when the shadow copy was taken, leaves out one
  made since, says nothing of reading live, records 2, and releases it.
- `SnapshotHelper.Tests/SnapshotHelperHostTests`, on every platform: as its
  host runs it, the helper takes Btrfs on Linux, VSS on Windows and nothing on
  macOS, by description.
- `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, under the SCM: the
  helper as LocalSystem takes a shadow copy the test reads through, and
  releases it.
- `SnapshotHelper.Tests/SnapshotHelperCaptureTests`, on every platform, with a
  helper that answers a root this account cannot read, one that does not
  exist, and on POSIX, unprivileged, a folder whose mode admits nobody: that
  volume's roots are read live, saying why in the platform's words, and
  another volume's through its own; the volume snapshot is released at once
  and not again by the set; and a backup through it completes live, capturing
  the file and recording 1.

Red first: the new tests did not compile without the binding's constants, the
property structure and the mechanism. With those in place and nothing behind
them, 37 of the binding's 38 failed on Linux; the layout pin passed against
the structure as first declared. The host test passed on Linux, where Btrfs
was already given, and is red on Windows only, where CI runs it. The eight
Windows tests were skipped there, saying why. The provider's three tests
failed against the provider before the read: unprivileged all three, as root
the two that do not need a folder only an unprivileged account is stopped by.

Twenty-seven mutants were killed on Linux. In the provider: no read of the
answered root, the read but no release, and the release but a read through
it all the same, each caught by both of its every-platform tests. In the
binding: each of the six
slots `SetContext`, `AddToSnapshotSet`, `GetSnapshotProperties`,
`DeleteSnapshots`, `Wait` and `Release` moved by one; the context made
`VSS_CTX_BACKUP`, the backup a full one, and the deletion a set's; no HRESULT
named, no Win32 error named, a code not padded, a failure carrying no
HRESULT, and one naming no call; the root and the volume each without their
separator; a 32-bit process taken; a string left unfreed, a freed pointer kept,
a null one freed, and the device read from another string; and the structure
laid out with its count after the device and its time stamp four bytes wide.
In the host: Linux given no mechanism. The Windows half can be mutated only
on CI, and these are listed for it: the mechanism taking any offer, naming
another kind, naming nothing while it holds one, releasing nothing, answering
the device rather than its name or the volume GUID path as the base, keeping
the name past its release, making the name permanent, which would outlive a
killed helper, and taking in `VSS_CTX_BACKUP`, each of which a test above
should kill; and the
host giving Windows no mechanism, which the host's test, the host's own take
and the SCM's test should. Three are expected to survive, and what they would
show is worth the run: a release that only releases the components, which
would prove a non-persistent shadow copy goes with them; one that deletes
the shadow copy and keeps the components, which no test outside the process
can see; and a take that never calls `SetBackupState`, which would show the
context does not need it.

---

## Amendment 10 (2026-12) — recording shadow copies, and reaping them

**Requirements:** FR-SNP-017 (amended)

### Context

[Amendment 9](#amendment-9-2026-12--vss) found on CI that a helper killed
holding a shadow copy takes the shadow copy's name with it at once, and that
VSS keeps the shadow copy: `vssadmin` still listed it eight minutes later.
Another process's components deleted it by its id, so the operation a reaper
needs was proven; nothing could find the id. The keeper reaps by name: as it
starts, every name of its prefix a mechanism names, and in its sweep each
older than a day ([Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary)).
Btrfs's mechanism names what is on disk, so a helper that dies there leaves
nothing the next start misses. VSS's named only what it held in memory, so a
helper that died on Windows left a shadow copy using the volume's shadow
storage until VSS let it go, and FR-SNP-017's reaping clause was not met there.

Amendment 9 made this a step of its own, before 5b, and said where its record
must live: where only the system's account and the administrators can write,
since a record names a shadow copy the helper, as LocalSystem, will delete.

### Decision

**Each shadow copy the helper holds is recorded, by the keeper's name, with
its id**, and the record goes only once the shadow copy has. The store is an
interface of the mechanism's constructor, `IShadowCopyRecords`: every record
read, one written under a name, one removed. The helper's is the registry's.

**The order.** In the sequence Amendment 9 lists, the record is written after
step 6, `AddToSnapshotSet`, which gives the shadow copy its id, and before
step 7, `DoSnapshotSet`, which makes it. So a helper that dies while VSS makes
the shadow copy leaves the record, whether the shadow copy was made or not;
reaping one never made finds VSS answering `VSS_E_OBJECT_NOT_FOUND`, which
counts as gone. A record that cannot be written fails the take, saying why,
and the take gives back what it began, as any failed take does: the set is
aborted before anything is made, since an untracked shadow copy is what the
record exists to prevent. A take that fails after the record was written
leaves it, whatever it gave back, and whoever reaps it next deletes what was
left or finds it gone. A value set in the registry is the kernel's once the
call returns, so a process's death cannot lose it; a machine's crash may,
and a restart keeps no shadow copy that is not persistent.

**Where it lives: the registry.** `HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies`
by default, one value per shadow copy held, named by the keeper's name and
holding the id. Three were weighed:

- **A file beneath the machine's program data.** That folder's default access
  list lets Users create files and folders in it, so a folder of the helper's
  would need its own list set and checked, as the key does, and a record
  rewritten whole and in place besides.
- **No record: asking VSS for every shadow copy in the context.** VSS says
  nothing of which requester took a shadow copy, so the helper would delete
  another's: a second product's, or a person's.
- **The registry.** Taken. Beneath `HKEY_LOCAL_MACHINE\SOFTWARE` only the
  system's account and the administrators may make keys or set values by
  default, a value is written or removed alone, and a key carries an owner
  and an access list the helper can read through the handle it writes
  through.

**The key's security is judged, not assumed.** Before each read, write or
removal the helper opens the key, reads its owner and access list through
that handle, and refuses the key where any account but the system's
(`S-1-5-18`), the administrators (`S-1-5-32-544`) and the installer
(`NT SERVICE\TrustedInstaller`) is granted a right that changes it or what it
holds, or where its owner is neither the system's account nor the
administrators. The rights are `KEY_SET_VALUE`, `KEY_CREATE_SUB_KEY`,
`DELETE`, `WRITE_DAC` and `WRITE_OWNER`, and `GENERIC_WRITE` and `GENERIC_ALL`,
which carry them in a rule not yet mapped to a key's own rights.
`CREATOR OWNER` is trusted, since its rule applies only to what is made
beneath a key, and on a key that exists grants nothing. A rule that denies
grants nothing and is passed over, and the rules are judged before the owner.
The decision is a function of the owner's identifier and the rules,
`ShadowCopyRecordKey.Judge` in `SnapshotHelper/ShadowCopyRecords`, tested on
every platform; the registry's calls are Windows's alone. Nothing changes the
key between the judging and the use but an account the judging trusts, since
both are made through one handle.

A key not there reads as no record. The first record written makes it, owned
by the administrators, its access list protected from what the key above
would give it and granting the system's account and the administrators
alone. That is the shape the judging trusts whatever the machine's policy for
a new key's owner, which on a client edition of Windows makes an elevated
person's process, not the administrators, the owner of what it makes. The
registry's 64-bit view is used, the only one a helper runs in.

A refused key fails every take, saying which account may change it, and the
take's refusal carries that to the agent, which reads live and says why, and
to the helper's log. Starting and the sweep pass over records they cannot
read, as Btrfs's mechanism passes over a file system it cannot reach, and
nothing those records name is deleted until a start or a sweep can read
them. That is quiet, as the sweep is; the take, which every backup that asks
makes, is not.

**The mechanism names and reaps what is recorded.** It names what it holds
and what is recorded, each once, so the keeper's reap as it starts, and its
sweep of one older than a day, reach a shadow copy a helper that died left.
A release of a name it holds releases it as before and then removes its
record. A release of a name only recorded deletes the shadow copy by its id
from components of its own, `CreateVssBackupComponentsInternal`,
`InitializeForBackup`, `SetContext(VSS_CTX_FILE_SHARE_BACKUP)` and
`DeleteSnapshots`, the calls CI's test made, on a thread-pool thread as every
other call is, and then removes the record. Either way a shadow copy VSS
answers `VSS_E_OBJECT_NOT_FOUND` for counts as gone: deleted by VSS, by a
take's give-back, or never made. Any other failure fails the release and
leaves the record, for a later release, the next start or the sweep. The
record goes last because a record removed before its shadow copy went would
leave that shadow copy for nobody to find. So a held shadow copy whose
deletion failed is no longer only its components' to release: its record
names it until a delete succeeds or finds it gone.

**Tests record in keys of their own.** The helper's host gives the mechanism
the registry's records at the default key, or at the key `--records <key>`
names, which must be beneath `HKEY_LOCAL_MACHINE` or `HKEY_CURRENT_USER` and
is refused otherwise, wherever the helper runs. The service definitions name
none, so a helper a service manager runs records at the default. Two helpers
given one key would reap each other's shadow copies, and tests run several
helpers at once, so each Windows test that takes one records in a key of its
own beneath `HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\Tests`,
deleted after. The SCM's test, which runs the printed definition verbatim
and alone, records at the default. The mechanism's own tests stand in for
VSS and keep the records in memory, on every platform.

**CI.** No step changes: the Windows runner runs every test elevated in the
suite's own step. A green run shows a take recorded before VSS made it and
the record gone with the release; a take refused, naming Users, where they
may change the key, with no shadow copy left; a helper killed holding one,
its record kept, and the next helper over that record deleting the shadow
copy as it starts, removing the record and logging the reap; the helper as
LocalSystem recording at the default key and removing the record; a key the
helper makes owned by the administrators and changeable by them and the
system alone; and a key Users may change refused, beneath the machine's
software elevated and beneath the user's own hive.

**The helper's pipe is never without an instance while it listens.** A
push run on Windows found an agent that asked again as soon as it was
answered told that no snapshot helper was installed. The helper offered its
next pipe instance only once its accept loop had handed the last one on and
come back. A pipe exists only while one of its instances does, and the
agent's client lists the pipe before it opens it, reading one it cannot find
as no helper installed ([Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time)). A machine busy enough to delay
the loop left a moment with no instance at all. The service's own listener
had met the same gap and closed it ([ADR-0028](0028-service-boundary-and-deployment-topologies.md)'s
local binding), and the helper now takes its shape:

- The next instance is made before the one connected is served, so the pipe
  is never without one while the helper listens.
- An instance whose caller took it and left before the loop came back for
  it, which the loop's wait reports as `ERROR_NO_DATA`, is replaced, and the
  loop goes on. Before, the helper made an instance only just before waiting
  on it, so no caller could reach one the loop was not waiting on.

A caller beyond the four connections served at once now takes the instance
made ahead and waits to be served, where before it found none. So on Windows
a helper whose every connection is held is answered as not answering within
the caller's bound, as on Linux: five seconds for the report, a minute for a
take. Amendment 8 said such a helper read as none installed on Windows; it
now does only on macOS.

### What remains

- **5b**, as [Amendment 9](#amendment-9-2026-12--vss) left it: the agent's own
  account reading through the name, a walk through a shadow copy naming its
  entries as a live walk does, and an online-only file met through one.

  > **2026-12 ([Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does)).** The walk's naming:
  > checked, with nothing to build. The agent's own account and an online-only
  > file remain.

  > **2026-12 ([Amendment 12](#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy)).** The agent's own account:
  > shown reading through, with nothing to build. An online-only file remains.

  > **2026-12 ([Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)).** An online-only file: read where it
  > is declared. Built.
- **6**, APFS; **7**, ZFS and LVM.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** APFS: built.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** ZFS: built. LVM remains.

  > **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** LVM: built, of a thin logical volume.

### Consequences

- On Windows a helper that dies holding shadow copies leaves their records,
  and the next start deletes each by its id, logging it as a reap of what a
  helper before it left, event 4205. Until that start, such a shadow copy
  uses the volume's shadow storage as before; nothing reads through it, since
  its name went with the helper. A helper that dies and is never started
  again leaves it until VSS lets it go.
- [Threat model T-16](../threat-model.md#t-16-local-privilege-boundaries)
  gains the record: who may write it, why that matters, and what the helper
  does with a key another account may change.
- The helper's command line gains `--records`; its surface, protocol, limits
  and log are unchanged. No contract changes.
- On Windows an agent asking the helper again at once, or beyond its four
  connections, finds the pipe, and waits where the helper is busy rather than
  reading it as absent.
- The registry's calls run only on CI's Windows runner, whose coverage the
  merged figure already unions; the judging, the key's form and the
  mechanism's names and releases run everywhere.

**Built:** `SnapshotHelper/ShadowCopyRecords`, `SnapshotHelper/VssMechanism`,
`SnapshotHelper/Vss`, `SnapshotHelper/SnapshotHelperHost` and
`SnapshotHelper/SnapshotHelperServer`:

- `SnapshotHelper.Tests/ShadowCopyRecordKeyTests`, on every platform: the
  default key is beneath the machine's software; a key beneath the machine's
  root or the user's is split into its root and path, case aside, and any
  other refused; the shape a key beneath `HKEY_LOCAL_MACHINE\SOFTWARE` is
  given by default, the one the helper gives a key it makes, and the
  installer's full control are trusted; a key that Users may change by any of
  the seven rights, or that Everyone, Authenticated Users, a person or an
  account whose identifier only begins as the administrators' does may set
  values in, is not, naming it; a rule that only reads, and one that denies,
  leave a key trusted; a key another account owns, or none, is not, naming
  its owner; the rules are judged before the owner.
- `SnapshotHelper.Tests/MemoryShadowCopyRecordsTests`, on every platform,
  and `SnapshotHelper.Tests/RegistryShadowCopyRecordsTests`'s contract class,
  on Windows, elevated, in a key of the test's own: nothing recorded reads as
  none; a record reads back by its name; writing a name again replaces it;
  removing a name removes its record and no other, and one not recorded,
  nothing.
- `SnapshotHelper.Tests/RegistryShadowCopyRecordsTests`, on Windows: elevated,
  a key the helper makes is the administrators', protected, and granted to
  the system's account and the administrators alone; a store over the same
  key reads what another wrote; a key beneath the machine's software that
  Users may set values in is refused for a read, a write and a removal,
  naming the key and Users, and nothing in it is used. Wherever the test
  runs, elevated or not, the same holds of such a key beneath the user's own
  hive.
- `SnapshotHelper.Tests/VssMechanismTests`, on every platform, VSS stood in
  for: a take records its shadow copy by the keeper's name before it is made,
  and one whose record cannot be written fails saying why and makes and holds
  nothing; it names what it holds and what is recorded, each once, passing
  over records it cannot read; a release of a held name releases it and then
  removes its record; of a name only recorded, deletes the shadow copy by id
  and then removes the record; one VSS no longer has counts as gone, held or
  recorded; a delete that fails fails the release, saying why, and leaves the
  record, which a later release deletes; a name neither held nor recorded
  deletes nothing; and a keeper starting over the records reaps its own
  prefix's by id, logs it, and leaves another prefix's.
- `SnapshotHelper.Tests/VssBindingTests`, on every platform: a failure whose
  HRESULT is `VSS_E_OBJECT_NOT_FOUND` is a shadow copy already gone, and no
  other failure is.
- `SnapshotHelper.Tests/SnapshotHelperHostTests`, on every platform: a
  records key beneath any other root, or none, refuses the start, naming it
  and the default; the usage names `--records`.
- `SnapshotHelper.Tests/VssVolumeSnapshotTests`, on Windows, elevated: a take
  records its shadow copy, whose id `vssadmin` did not list when the record
  was written, and a release removes the record; a take whose key Users may
  change fails naming them and leaves no shadow copy; a helper process killed
  holding one leaves its record, and the next helper started over that record
  deletes the shadow copy as it starts, removes the record, and logs the reap
  by name.
- `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, under the SCM: the
  helper as LocalSystem records each take at the default key and removes the
  record on release.
- `SnapshotHelper.Tests/HelperPipeInstanceTests`, on Windows: with the
  accept loop held after it hands a connection on, as a busy machine would
  hold it, an agent asking again as soon as it is answered is answered; and a
  caller that takes the instance made ahead and leaves it while the loop is
  held leaves the helper answering the next.
- `SnapshotHelper.Tests/VolumeSnapshotReportTests`'s test of a helper every
  one of whose connections is held, which ran on Linux and macOS, runs on
  Windows too: the report reads the root live as not answering within five
  seconds.

Red first: the new tests did not compile without the records' store, the
key's judging, the mechanism's seams and the not-found rule. The ten new
Windows tests, and the four changed, were skipped on Linux, saying why.

Forty-two mutants were killed on Linux. In the key: the default renamed;
the user's root refused, and the machine's taken only in its own case; a key with
nothing beneath its root taken, its separators kept, and a path with none
not refused. In the judging: a rule that denies taken for one that allows,
any right taken for a changing one, each of the seven changing rights
dropped in turn, each of the four trusted accounts distrusted, the installer
allowed to own the key, the system's account or the administrators not, any
owner trusted, and the owner judged before the rules. In the not-found rule:
every failure taken for not found, none, and the wrong HRESULT. In the
mechanism: a take recording nothing, or under another name; a release
keeping the record, or removing it before the held shadow copy was released
or before the one only recorded was deleted; a name only recorded not
deleted; not found not counted as gone, held or recorded, and every failure
counted as gone; names only held, only recorded, or held ones twice; and
records it cannot read not passed over. In the host: any key taken, and
`--records` not taken.

The registry's half and VSS's can be mutated only on CI, and these are
listed for it: a take that records nothing, which the first VSS test, the
killed helper's and the SCM's should kill; one that records after
`DoSnapshotSet`, which the first VSS test's watching store should, since
`vssadmin` would then list the shadow copy as its record is written; the
judging skipped, which the registry's refusals and the refused take should;
a key made without the helper's access list, or with another account in it,
or in the user's hive for the machine's, which the test of a key the helper
makes should; a store reading no value, setting none or removing none, which
the contract should; the host giving VSS the default key in place of the one
`--records` names, which the killed helper's test should; and a delete by
id that deletes nothing, which the killed helper's test should where VSS
kept the shadow copy, as CI saw it do. Two are expected to survive there. A
key made without its owner set is owned by the administrators anyway where
the elevated runner's policy says so, as Windows Server's does by default;
it would be killed on a client edition. And the order is shown only as far
as a watching store sees it: no test kills a helper between the record and
`DoSnapshotSet`, which would show the record left and the shadow copy
perhaps never made.

The pipe's tests went to Windows CI first with only the hook the accept loop
runs after each hand-on, and the loop as it was. All three failed there as
the gap predicts. The agent asking again was told no snapshot helper was
installed, 131 ms in, by the listing it makes before it connects. The caller
that was to take an instance made ahead found none and timed out connecting.
The report, with every connection held, read the root live as no helper
installed rather than as not answering. Every other test of the suite
passed on that run, the Windows half of this amendment's among them on its
first run. Of the change's two halves, the instance made after the hand-on
is that red run itself. The replacement of an instance its caller left
cannot be mutated off Windows, and is listed for CI: dropping it ends the
loop at the first such caller, which the second test should kill.

## Amendment 11 (2026-12) — a walk through a shadow copy names its entries as the live walk does

**Requirements:** FR-SNP-016 (amended), NFR-PERF-003

### Context

[Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)
found that a volume snapshot on a device of its own would defeat the
unchanged-file short-circuit (NFR-PERF-003) and rename detection, which compare
device and file id: every run through one would read every file again. It said
a shadow copy was to be checked the same way.
[Amendment 4](#amendment-4-2026-12--btrfs) built the naming for Btrfs: a walk
told where its root is declared names every entry it reads on another device
by the declared root's device. [Amendment 9](#amendment-9-2026-12--vss) left
the check for VSS to step 5b, which has three parts: this one, the agent's own
account reading through a shadow copy's name, and an online-only file met
through one.

On Windows a walk names a file's device by its volume's serial number and its
id by the file index, both as `GetFileInformationByHandle` gives them. A
shadow copy holds the volume's blocks as they were, so it could be expected to
keep both. Nothing had shown it.

### Decision

**Nothing changes: a walk through a shadow copy already names every entry as
the live walk does.** CI's elevated Windows runner had the helper take a
shadow copy of a folder on the runner's NTFS volume, and walked the folder
three ways: live, through the shadow copy told where its root is declared, and
through the shadow copy told nothing. The second gave every entry the live
walk's key, device, file id, modification time and diagnostics. The third,
which no naming touches, printed the same identity for a file of the folder
as the live walk: volume serial `3CD5FFEB`, file index `18D000000003BF7`. The
naming Amendment 4 built runs on Windows as it does on Linux; it finds the
device it read and the declared root's the same, and renames nothing.

A second backup through a fresh shadow copy, read beneath another name than
the first, takes the two files left alone without reading them and finds the
renamed one by its identity: three files, two reused, no bytes archived, and
the renamed file whole at its new name.

Naming a shadow copy's entries by the declared volume whatever the copy
reports, as Btrfs's are, needs nothing further: the walk already does it
wherever the two differ. The file index cannot be named that way, since the
walk has no other index for a file, so a shadow copy that kept the serial and
not the index would read every file again; CI shows it keeps both.

### What this does not do

- The volume was NTFS. A shadow copy of a ReFS volume is not shown keeping its
  identities, though the probe offers VSS there.
- The walks read as the test's own elevated account. The service's virtual
  account reading through a shadow copy is 5b's next part.

### What remains

- **5b**: the agent's own account reading through the name, and an online-only
  file met through a shadow copy.

  > **2026-12 ([Amendment 12](#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy)).** The agent's own account:
  > shown reading through. An online-only file remains.

  > **2026-12 ([Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)).** An online-only file: read where it
  > is declared. Built.
- **6**, APFS; **7**, ZFS and LVM.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** APFS: built.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** ZFS: built. LVM remains.

  > **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** LVM: built, of a thin logical volume.

### Consequences

- A set that asks on Windows, where its account reads through the shadow
  copy, reads through a fresh one each run without reading again what it did
  not change, and finds a file renamed, as a live backup does.
- Nothing in the product changed. The tests are a guard: they passed the first
  time they ran, on CI's Windows runner, the only place they can, and no mutant
  was run, since the code they hold is Amendment 4's naming, whose mutants that
  amendment killed, and the short-circuit, held on every platform.

**Built:** nothing new; the tests are in
`SnapshotHelper.Tests/VssBackupTests`, on Windows, elevated:

- A walk through a shadow copy, told where its root is declared, names every
  entry with the live walk's key, device, file id, modification time and
  diagnostics; the walk told nothing prints the identity the shadow copy
  itself reports.
- A second backup through a fresh shadow copy, the first still held so the two
  are read beneath different names, records 2, takes the two files left alone
  as they were and finds the renamed one by its identity: it archives no byte.

## Amendment 12 (2026-12) — the agent's own account reads through a shadow copy

**Requirements:** FR-SNP-016 (amended)

### Context

The agent runs as its service's virtual account, `NT SERVICE\<name>`
([ADR-0033 Amendment 3](0033-hosting-under-an-os-service-manager.md#amendment-3-2026-12--a-windows-service-runs-as-its-own-virtual-account)),
which is no administrator. [Amendment 9](#amendment-9-2026-12--vss) left
whether that account reads through the name the helper answers for a shadow
copy, and the device the name links to, to step 5b. That is the device's own
security descriptor's question, and every VSS test so far had read as the
test's own elevated account. Amendment 9 made a wrong answer safe, not right:
the agent's provider reads one entry of each root the helper answers before
it uses it, and where its account cannot, releases the shadow copy and reads
that volume's roots live, saying why. A set that asks would have completed
every backup live and said so, and never read through a shadow copy at all.

The name is made by the helper as LocalSystem, so it is in the global
namespace, which every logon session looks in. Whether the virtual account's
session finds it, and may open what it names, could be shown only by a
process running as that account, which is a service of its own.

### Decision

**Nothing changes: the agent's own account reads through a shadow copy.**
`SnapshotHelperWindowsServiceTests` sets an installation up as a person
would, and asks. The agent's own setup verb sets the installation up with one
set that asks to capture through a volume snapshot. The agent is registered
by the `sc.exe` commands `install` prints, running as its own virtual account
and granted the state directory and the archives root by them, and the
account is granted read on the set's folder, as a person backing a folder up
grants it. The helper is registered by the commands `install --snapshot-helper
--name` prints for that agent, as LocalSystem, admitting the agent's account
by its identifier. An administrator signs in through the agent's pipe and
asks for a backup. The snapshot records 2, VSS, with its one file, and the
helper's record of the shadow copy is gone once the backup ends. It did so on
CI's elevated Windows runner in both the pull request's run and the push's,
on two machines.

So the provider's check passed as the agent's account: the account found the
name, opened the shadow copy's root through it, and read the folder, which the
shadow copy holds with the access list it had when taken.

### What this does not do

- The volume was NTFS, as in [Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does).
- The test grants the folder before the shadow copy is taken, so it reads
  through what the live access list allowed. A file the account may not read
  live is not shown refused through the shadow copy, though the copy keeps
  the access list ([Amendment 9](#amendment-9-2026-12--vss)).

### A correction

`install --snapshot-helper`'s help and its last line still said no backup asks
the helper, which stopped being true with
[Amendment 6](#amendment-6-2026-12--a-sets-setting). Both now say that a set
that asks reads through a volume snapshot the helper takes, and reads live
where it cannot.

### What remains

- **5b**: an online-only file met through a shadow copy.

  > **2026-12 ([Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared)).** Read where it is declared. Built.
- **6**, APFS; **7**, ZFS and LVM.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** APFS: built.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** ZFS: built. LVM remains.

  > **2026-12 ([Amendment 17](#amendment-17-2026-12--lvm)).** LVM: built, of a thin logical volume.

### Consequences

- A set that asks, on Windows, with the agent and the helper installed as
  `install` prints them, reads through a shadow copy as the agent's own
  account. The read-live answer of Amendment 9 is still there for an account
  that cannot.
- Nothing in the product changed beyond the help text. The test is a guard.
  Its first run stopped before it asked: the rig typed the archives root, and
  setup makes only a default location, so the printed grant found no folder.
  The rig now makes both folders a person would make before granting them to
  a service. No mutant was run: the code the test holds is the provider's
  check and the backup's, held on every platform by Amendment 9's tests.

**Built:** nothing new in the product; the test is in
`SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, under the SCM,
elevated:

- The agent as its own virtual account, and the helper as LocalSystem
  admitting it, each registered as `install` prints them, back a set that asks
  up through a shadow copy: the snapshot records 2 with its one file, and the
  helper's record of the shadow copy is gone once the backup ends.

`SnapshotHelper.Tests/ServiceRig` sets an installation up without starting a
runtime over it, for the service the test registers.

## Amendment 13 (2026-12) — an online-only file met through a shadow copy is read where it is declared

**Requirements:** FR-SNP-016 (amended), FR-SNP-009

### Context

This is step 5b's last part. An online-only file is a placeholder that its
cloud provider keeps
([ADR-0185](0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md)).
The volume holds the file's name, size and times, but none of its content.
Reading the file asks the provider, through the cloud files filter, to fetch
that content onto the volume. A shadow copy holds the placeholder as the
volume had it. Amendment 1's table gave `ScanEntry.FullPath` and `FreeAgain`
to the path the walk reads. It left open whether an online-only file is read
through a volume snapshot at all, for the first mechanism that met one to
answer.

`SnapshotHelper.Tests/CloudSyncRoot` builds a real one on CI's elevated
Windows runner, through the cloud files API:
- it registers a folder as a sync root;
- it connects to the root with a callback that serves the test's bytes and
  counts what it served;
- it creates a file as a placeholder, in sync and online-only.

The stand-in that Hosts.Tests uses marks a file online-only by its attributes
alone. A shadow copy holds such a file as an ordinary one, so the stand-in
cannot show what happens here.

Read through a shadow copy, the real placeholder is refused. The read fails
with `ERROR_CLOUD_FILE_READ_ONLY_VOLUME`, 0x8007017D, "The cloud operation is
not supported on a read-only volume", and the provider is asked for nothing.
So a backup through the helper recorded the file as not fetched, in those
words, while its provider stood ready, and never reached the step that frees
it. Every backup of a set that asks would have fetched none of the
online-only files under its roots. Each such file would have kept the
version backed up before it, and a file new to the set would have been
missing.

### Decision

**An online-only file met through a volume snapshot is opened, revalidated
and freed where it is declared.** A walk that reads its root elsewhere gives
such a file the declared root's path joined to its relative path. It also
records that the file is read on the device its identity names. Nothing else
about the entry changes: its name, size, times, attributes and identity are
still the volume snapshot's.

This keeps what a volume snapshot is for. The content was never on the
volume, so the shadow copy held none of it to keep still. The provider holds
it, and reading it where it is declared asks the provider, exactly as a live
read does.

What the volume snapshot does fix is what the file was at that instant: its
size and modification time. Revalidation compares what the file says where
it is declared, after the read, with those two:
- A file left alone since reads clean and is freed again.
- A file changed since is read again. If it still differs, it is kept as its
  last complete read with `captured-inconsistent: <attempts>`, as a file that
  changed during a live read is, and is not freed.
- A file replaced since is recorded with `captured-identity-changed`.
- A file gone since fails as not found.

The run's other rules for online-only files are unchanged. Once a provider
fails, the run asks it for nothing more
([ADR-0185 Amendment 7](0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md#amendment-7-2026-11--the-first-provider-failure-stops-the-run-listing-and-fetching)).
A file the run does not fetch keeps the version backed up before it
([ADR-0185 Amendment 3](0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md#amendment-3-2026-11--a-file-not-fetched-keeps-its-version-before)).

The walk makes the decision, not the mechanism. No kind of volume snapshot
holds an online-only file's content. A dataless file met through an APFS
volume snapshot will therefore also be read where it is declared, once step
6 takes one.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** Step 6 takes one. No test meets a
> dataless file through it.

Two alternatives were rejected:
- **Recording such a file as not fetched**, which is what happened before
  this amendment. A set that asks could then never back up a folder that a
  provider keeps.
- **Hydrating every online-only file before the shadow copy is taken.** That
  fetches every file under the root, changed or not, against ADR-0185's rule
  that one is read only when it is new or changed.

### What this does not do

- The test's provider serves a whole file in one transfer. A provider that
  serves ranges, or that is slow, is not shown.
- Only VSS on NTFS is shown.

### Consequences

- A set that asks reads its online-only files from their provider, as a live
  backup does, and frees each one again. Its snapshot still records 2, and no
  root reads live.
- Step 5 is complete. Steps 6 (APFS) and 7 (ZFS and LVM) remain.

  > **2026-12 ([Amendment 14](#amendment-14-2026-12--apfs))).** Step 6 is built.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** Step 7a, ZFS, is built; 7b, LVM, remains.
- Three mutants were weighed, each against Windows CI, because no
  cross-platform test reaches this code:
  - **Removing the change** gives the failure CI showed first.
  - **Dropping its online-only test** would read every file met through a
    volume snapshot where it is declared. `VssBackupTests`' file "as it was
    when the shadow copy was taken" would then fail.
  - **Leaving `ReadDevice` as the volume snapshot's** makes no difference
    today. Revalidation names a device by that field only where it is the
    device read, and the declared device never is. The field is cleared so
    that what it says stays true.

**Built:** `Filesystem.Local/LocalFileSystemSource`. The test runs under CI's
elevated Windows runner:

- `SnapshotHelper.Tests/VssOnlineOnlyTests`, with
  `SnapshotHelper.Tests/CloudSyncRoot` as its provider. The live walk names
  the placeholder online-only. A direct read through a shadow copy is refused
  as on a read-only volume. A backup through the helper of a folder holding
  the placeholder and an ordinary file then:
  - records 2 and reads no root live;
  - fails nothing and records the file's full length;
  - has its provider serve all of it;
  - leaves the file unpinned, freed where it was fetched.

---

## Amendment 14 (2026-12) — APFS

**Requirements:** FR-SNP-016 (amended), FR-SNP-017 (amended)

### Context

This is step 6. The probe already names an APFS volume's offer by its
device (Amendment 2). A root beneath `/Users` or `/private` is on the Data
volume, which is mounted at `/System/Volumes/Data` from a device such as
`/dev/disk2s5`. Three things had to be found out on a real Mac before
anything was built. CI's hosted macOS runner answered each of them: it is a
macOS 26.7.2 virtual machine, and its root step runs as root.

**Who may take one.** The kernel's own call, `fs_snapshot_create`, is
refused to any process that Apple's entitlement does not name, root or not.
`tmutil` carries that entitlement, and three of its commands are enough:
- `tmutil localsnapshot` takes a local snapshot of each APFS volume that
  macOS backs up. It names each one by the second it took it, as
  `com.apple.TimeMachine.<date>.local`.
- `tmutil listlocalsnapshots <mount point>` lists a volume's local
  snapshots.
- `tmutil deletelocalsnapshots <date>` deletes the local snapshots of that
  date.

The system may remove a local snapshot whenever it needs the space.

**What `tmutil` needs.** On the first CI run every take failed. `tmutil`
answered "Failed to create local snapshot" with POSIX error 73, "RPC
version wrong". The test then printed:
- the OS version;
- System Integrity Protection's status;
- whether the process could read the system's TCC database, and the Full
  Disk Access grants that database holds;
- what `tmutil` answered when asked of the volume and of the root;
- the log's lines for `tmutil`, its daemon and `tccd`.

Permission was not the cause. The process was root, System Integrity
Protection was disabled, and the database grants Full Disk Access to
`/bin/bash`, the shell the runner starts every step in. The log named the
cause: `tmutil`'s bootstrap look-up of `com.apple.backupd.xpc` failed with
"No such process". On that runner's image, launchd had no job serving the
daemon `tmutil` asks. On the next runner the job was loaded, though listed
as disabled, and every take succeeded. Whether a Mac has the job loaded is
the machine's own business. Where it does not, a take fails with
`tmutil`'s words, and the backup reads live, saying them.

**Where to read one.** A local snapshot can be mounted read-only by
`mount_apfs -s`, and it holds the Data volume's tree. The paths a person
declares belong to the sealed system volume, though:
- `/Users`, `/Applications`, `/private` and the rest reach the Data volume
  by firmlinks, at the same path beneath `/System/Volumes/Data`.
- `/tmp`, `/var` and `/etc` are symbolic links on the system volume, to
  `private/tmp`, `private/var` and `private/etc`. No snapshot of the Data
  volume holds the links themselves.

### Decision

**The helper's third mechanism takes an APFS local snapshot through
`tmutil` and mounts it read-only beneath the helper's folder.**
`SnapshotHelper/ApfsMechanism` does the following.

1. **It judges the reach rule first.** It asks Amendment 4's rule of the
   volume's mount point, before it runs anything. A local snapshot keeps
   every mode and access list beneath the volume's root, but nothing of the
   folders above the mount point. So a volume that not every account may
   reach live is refused, in the rule's words. The Data volume, beneath
   `/`, `/System` and `/System/Volumes`, passes. `SnapshotHelper/LiveReach`
   reads a folder's access list as macOS keeps it, an extended one asked of
   `acl_get_link_np`. No entry means no access list, and any other answer
   stops the take, as a folder that cannot be stated does.
2. **It takes the local snapshot.** It runs `tmutil localsnapshot`, reads
   the date from the answer, and looks for the snapshot by its exact name
   in `tmutil listlocalsnapshots` of the volume's mount point. Two cases are
   refused:
   - **A date that another name the helper holds already has.** This
     happens when `tmutil` is asked twice within one second. The mechanism
     asks once more, a second later, and refuses if the date is still
     held. It never deletes that date.
   - **A date the volume does not list.** That local snapshot is not of the
     volume asked for, so it is deleted before the take is refused.
3. **It records the take before mounting.** The record holds the date, the
   device and the mount point, kept under the keeper's name in a folder of
   the helper's that only root may enter.
4. **It mounts the snapshot** at `snapshots/<name>` beneath the helper's
   folder, asking for `rdonly,nobrowse,nosuid,nodev`. macOS lists the mount
   as read-only and hidden from the Finder. It lists neither `nosuid` nor
   `nodev`, though they were asked for, so the mount honours a set-user bit
   as the volume did when the local snapshot was taken. Every account may
   pass the folders above it. Beneath the mount,
   the snapshot keeps every mode, owner and access list, so it shows nobody
   more than the live tree does.
5. **It answers** the mount as the root and the volume's mount point as the
   base.
6. **It releases** in this order:
   1. unmounts the snapshot and removes the folder;
   2. deletes the local snapshot of the recorded date, if the volume still
      lists it;
   3. deletes the record.

   If the unmount fails, the record is kept, so a later release or reap
   tries again.
7. **It names what is recorded,** so when a helper starts, the keeper's
   reap unmounts and deletes what a helper that died left behind.

Root mounts beneath the mechanism's own folders. So a folder of its own that
is a link, belongs to another account, or can be changed by another account
is refused, never repaired.

If a take fails after the local snapshot is made, the mechanism releases
it. Each program is run by its full path, with no shell in between, through
`SnapshotHelper/HelperCommands`, which a test replaces. The mechanism never
names a local snapshot that macOS took for its own backups: it deletes only
a date that its own record holds.

**A root is read where the Data volume holds it.** On macOS, as on Linux,
the agent's provider first resolves a root's symbolic links, through the
root's nearest existing ancestor. `MacVolumes.Resolved` does this the way
`realpath` does, handling:
- a link's target, relative to the link or absolute;
- `.` and `..` within a target;
- a link to a link;
- links that never end within macOS's `MAXSYMLINKS` of 32, in which case it
  returns the path as given.

Where the volume snapshot is of the Data volume, the provider then puts the
resolved path beneath `/System/Volumes/Data`, matching whole components,
before it takes the part beyond the mount point
(`SnapshotHelperCapture.OnDataVolume`). So a root declared as
`/Users/me/docs` is read at `Users/me/docs` beneath the mount, and one
declared as `/tmp/x` at `private/tmp/x`.

Without the resolution, a root beneath a link was read where the local
snapshot holds nothing. The provider's first read then released the local
snapshot and read the volume's roots live. That happened to every root
beneath `/tmp`, `/var` or `/etc`, and beneath any link a person had made.

**The host gives the helper the mechanism on macOS.** So `describe` answers
`apfs`, and a set that asks is read through a local snapshot there.

**CI loads the daemon before the root step.** The step "Load the daemon
tmutil takes local snapshots through (macOS)":
- finds the LaunchDaemon that names `com.apple.backupd.xpc`;
- enables its label and bootstraps it, wherever launchd does not have it;
- prints the job as launchd then holds it.

If no LaunchDaemon names the service, the step fails by name.

Three alternatives were rejected:
- **`fs_snapshot_create` itself.** It is refused without the entitlement.
- **Mounting beside the volume or under `/Volumes`.** Any account browses
  there, and the Finder shows what is mounted. The helper's folder is
  root's.
- **Checking for Full Disk Access before a take.** CI cannot show a helper
  that lacks it, as below, so such a check would be untested. A take that
  is refused says so in `tmutil`'s or `mount_apfs`'s words.

### What CI showed

CI's hosted macOS runner ran these as root, once a step had loaded the
daemon `tmutil` asks:
- **A take** made one local snapshot of the Data volume and mounted it. A
  file written before the take read through the mount as it was, though it
  had changed since. A release left neither the mount nor the local
  snapshot. `mount` listed the mount as
  `(apfs, local, read-only, journaled, nobrowse)`.
- **A mechanism started over what another left** named it, and its release
  unmounted and deleted it.
- **A backup through the helper** recorded 3 and captured a file as it was
  when the local snapshot was taken.
- **A second backup through a fresh local snapshot** reused the two files
  left alone, archived nothing, and found the renamed one by its identity.
- **A root declared beneath `/tmp`** was read beneath `private/tmp` and
  recorded 3.
- **The helper as launchd runs it** answered a take in 0.3 seconds with a
  local snapshot that a read outside the job saw as it was. It released it,
  and launchd's stop released one still held, unmounted and deleted.

Two faults were found on the way:
- The tests looked for the mount at `/tmp/...`, which `mount` names
  `/private/tmp/...`.
- The agent read a root beneath a link where the local snapshot holds
  nothing. That is the resolution above.

The tests that use made-up volumes now make their folders beneath
`/private/tmp` on macOS, so that the paths they describe name no link.

### What this does not do

- **The mount is not `nosuid` and not `nodev`.** macOS did not apply either
  to a snapshot's mount, though both were asked for. So a set-user-id
  program on the Data volume can be run through the mount as it could be run
  live when the local snapshot was taken. That includes one removed or
  replaced since, until the local snapshot is released, a day at most. The
  modes and the reach rule show nobody a file they could not reach live at
  that moment.
- **Full Disk Access is not shown either way.** The runner grants it to the
  shell its steps run in, so every test process has it. As launchd ran the
  helper, the job took and mounted local snapshots without a grant of its
  own. A folder the system protects, such as a person's Mail, Messages,
  Desktop or Documents, is read through the mount only by an agent that may
  read it live.
- **Only the Data volume is shown.** `tmutil` takes local snapshots only of
  the volumes macOS backs up. A take on a volume it leaves out is refused as
  not of that volume, and the volume is read live, saying so.
- **A dataless file, whose content a file provider keeps, is not shown
  through a local snapshot.** Amendment 13's rule is the walk's, and applies
  to it unchanged.
- **A local snapshot that macOS removes while the helper holds it is not
  shown.** A read through it would then fail.

### Consequences

- On macOS, a set that asks, with the helper running, is read through an
  APFS local snapshot and records 3. A file that changes after the take is
  captured as it was when the local snapshot was taken.
- A walk through a local snapshot names each entry as the live walk does.
  Amendment 4's naming by the declared root's device holds for an APFS
  mount, which is a device of its own on every take.
- Step 6 is complete. Step 7, ZFS and LVM, remains.

  > **2026-12 ([Amendment 15](#amendment-15-2026-12--zfs)).** 7a, ZFS, is built; 7b, LVM, remains.
- Sixteen mutants against the mechanism and the firmlink rule were killed
  by tests that run on every POSIX host. The mechanism's tests replace the
  programs and the mount check.
- Six mutants against the link resolution were killed the same way: the
  handling of `.`, `..`, a relative target, an absolute target, a link
  followed at all, and links that never end.
- Two mutants against the reach rule were killed on Linux: the rule ignored,
  and the rule asked of the device rather than the mount point. A test on
  macOS shows the rule reading macOS's access lists:
  - an access list that `chmod +a` gives a folder stops the take;
  - a mode of 0700 with no access list stops it too;
  - a folder of 0755 passes.
- Whether the provider resolves links on macOS is shown only on macOS, by a
  read path beneath `/tmp` and by a backup of a root declared there.

**Built:** `SnapshotHelper/ApfsMechanism`, `SnapshotHelper/HelperCommands`,
`SnapshotHelper/SnapshotHelperHost`, `SnapshotHelper/LiveReach`,
`Filesystem.Local/SnapshotHelperCapture` and `Filesystem.Local/LocalVolumes`.
The tests:

- `SnapshotHelper.Tests/ApfsMechanismTests`: the mechanism against scripted
  programs.
- `SnapshotHelper.Tests/LiveReachTests`: the rule against macOS's access
  lists.
- `SnapshotHelper.Tests/ApfsVolumeSnapshotTests`, with
  `SnapshotHelper.Tests/ApfsVolume` as its volume, as root on macOS:
  - a take reads a file as it was, through the mount it answers;
  - a release leaves neither the mount nor the local snapshot;
  - a mechanism started over what another left names it, and its release
    unmounts and deletes it.
- `SnapshotHelper.Tests/ApfsBackupTests`, as root on macOS, through the
  agent's real provider and the real helper:
  - a backup records 3 and captures the file as it was;
  - a second backup, through a fresh local snapshot, reads no file left
    alone and finds a renamed one by its identity;
  - a root declared beneath `/tmp` is read beneath `private/tmp`.
- `SnapshotHelper.Tests/SnapshotReadPathTests` and
  `SnapshotHelper.Tests/SnapshotHelperCaptureTests`: the firmlink rule and
  the link resolution.
- `SnapshotHelper.Tests/SnapshotHelperHostTests`: the host gives the helper
  `apfs` on macOS.
- `SnapshotHelper.Tests/SnapshotHelperLaunchdServiceTests`, as launchd runs
  the helper:
  - the job takes a local snapshot, which a read outside the job sees as it
    was;
  - a release unmounts it;
  - launchd's stop releases one still held, unmounted and deleted.

---

## Amendment 15 (2026-12) — ZFS

**Requirements:** FR-SNP-016 (amended), FR-SNP-017 (amended)

### Context

Step 7 of [the build plan](#the-build-plan) is ZFS and LVM. They share
nothing but the platform, so the step is split: 7a, here, is ZFS; 7b is
LVM. The probe already names a ZFS offer ([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)):
the dataset the mount table names as the mount's source, and its mount
point.

Three facts about ZFS shaped the decision.

**A snapshot needs ZFS's own tool.** ZFS's kernel interface is ioctls on
`/dev/zfs` whose arguments are packed name–value lists, a format of ZFS's
own with no stable public layout. Btrfs's mechanism could call its ioctls
by hand ([Amendment 4](#amendment-4-2026-12--btrfs)); ZFS's cannot be called
that way without carrying ZFS's library inside the helper. A machine with
a ZFS dataset mounted has `zfs`, which ships with the module.

**A snapshot is kept in the pool, beside every other.** ZFS keeps a
snapshot under the dataset it copies, named `dataset@name`, and lists it
with every snapshot a person or another tool took. It shows every snapshot
beneath the dataset's `.zfs/snapshot` folder, mounted there on first use,
which a listing of the dataset does not show unless a person asked for it.
A name of the helper's prefix tells the helper's from most others, but not
from one a person took by that name.

**A snapshot mounts by name.** `mount -t zfs dataset@name folder` mounts one
anywhere, read-only, and ZFS's mount helper treats every snapshot as having
no mount point of its own, so it needs no option ZFS's own tools pass. A
snapshot mounted this way holds no `.zfs` folder of its own.

### Decision

**The helper's fourth mechanism takes a ZFS snapshot through `zfs`, marks
it as the helper's, and mounts it read-only beneath the helper's folder.**
In order:

1. **It refuses what it could misread.** A name a keeper gives is letters,
   digits and `-_.:`, never starting with a dash, so ZFS cannot read it as
   an option, a range (`%`), a list (`,`) or a second snapshot (`@`). The
   offer's dataset must be one dataset: not empty, not an option, and
   holding no `@`, `#`, `%` or `,`. A root on a snapshot mounted elsewhere,
   whose mount table names `dataset@name`, is refused here.
2. **It judges the reach rule** of the dataset's mount point, as Btrfs's
   mechanism judges a subvolume's root ([Amendment 4](#amendment-4-2026-12--btrfs)):
   beneath the mount point the snapshot keeps every mode, owner and access
   list, and the folders above it, which it does not keep, must let every
   account pass and carry no access list.
3. **It takes the snapshot**, `zfs snapshot -o fallbackplan:helper=taken
   dataset@name`. The user property is set in the same transaction that
   takes the snapshot, so no snapshot of the helper's is ever unmarked.
4. **It mounts it** at `zfs/<name>` beneath the helper's folder with
   `ro,nosuid,nodev,noexec`, in a folder made for it that only root may
   enter once nothing is mounted there. The helper's folder and `zfs` must
   be root's, written by no other account, and not links; one that is not
   is refused, and the snapshot taken for it destroyed. A mount that fails
   destroys it too.
5. **It answers** the mount as the root and the dataset's mount point as
   the base, so a root's read path is its path beyond the mount point,
   beneath the mount.

The programs are `/usr/sbin/zfs`, `/usr/bin/mount` and `/usr/bin/umount`,
run by their full paths with no shell between, through the runner APFS's
mechanism uses ([Amendment 14](#amendment-14-2026-12--apfs)). A program that
cannot be started is now an I/O failure naming it, as a program's own
failure is, where before the runner let the platform's own exception out.

> **2026-12 ([Amendment 18](#amendment-18-2026-12--the-helpers-programs-where-the-system-keeps-them)).** The programs are named by their
> names and found where the system keeps them, each a file root owns and only
> root may write, through folders and links held to the same rule.

**Which snapshots are the helper's: a mark, not a record.** Three ways were
weighed:

| | A user property set as it is taken | A record in a folder of the helper's, as APFS keeps | The name's prefix alone |
|---|---|---|---|
| Survives the helper's folder being lost | Yes | No: a snapshot taken without a record surviving is never released | Yes |
| A person's snapshot of the prefix | Never destroyed: it carries no mark | Never destroyed | Destroyed |
| A snapshot left between taking it and noting it | Impossible: one transaction | Possible: the record is written after the take | Impossible |
| Found on a machine where the pool moved | Yes: the mark travels with the pool | No | Yes |

The property is ZFS's own way to tag what a tool made, travels with the
pool, and cannot be missing from a snapshot the helper took. A release and a
reap destroy only a snapshot that carries it.

**Where it is shown: a folder of ZFS's own.** Btrfs shows at
`snapshots/<name>` and lists what is shown there but kept nowhere as its
own, which a helper that stopped leaves. ZFS showing there too would give
Btrfs's mechanism ZFS's mounts to release. So ZFS shows at `zfs/<name>`,
lists what is shown there, and no mechanism lists another's. Its `.zfs`
folder was weighed and rejected: the snapshot is mounted there beneath the
dataset, inside the tree a live backup of the dataset walks, by whichever
process first looks.

**Release and reap.** A release unmounts the snapshot, at once where nothing
reads it and, by a lazy unmount, as soon as nothing does where something
does; removes its folder; and destroys it by `dataset@name`, the dataset as
the take or a listing found it. A name no marked snapshot carries destroys
nothing. A destroy that fails counts as done only where ZFS, asked again,
lists no marked snapshot of that name; where it still lists one, or cannot
list, the release fails in ZFS's words and the keeper holds the name. The
list is `zfs list -H -t snapshot -o name,fallbackplan:helper`, every
dataset's: a reap as a helper starts destroys every marked snapshot of the
keeper's prefix, shown or not, and unmounts what is shown but no longer
listed. A machine without ZFS's tools, or whose kernel has no ZFS, lists
none, so the sweep passes over it.

**The host gives the helper the mechanism on Linux,** beside Btrfs's. So
`describe` answers zfs, and a set that asks reads a root on a ZFS dataset
through a snapshot.

**CI makes a pool on a file before the root step.** The step "Keep a ZFS
pool on a file (Linux)" installs `zfsutils-linux` where the image lacks it,
loads the module the runner's kernel carries, makes a pool on a one-gigabyte
file, and mounts a dataset of it at `/mnt/fallbackplan-zfs`, which it names
in `FALLBACKPLAN_ZFS_FOLDER`. The root step passes it through `sudo`. Each
test makes a dataset of its own beneath it.

### What CI showed

- **The pool.** The hosted Linux runner is Ubuntu 26.04 on a 7.0 kernel,
  whose module package carries ZFS 2.4.1. Installing `zfsutils-linux`
  loads the module, and the step makes the pool and mounts the dataset in
  about seven seconds.

> **2026-12 ([Amendment 16](#amendment-16-2026-12--a-volume-mounted-beneath-a-root)).** The rest, from the run that merged this step: in the root step every
> real-pool test passed on its first run, each in under a fifth of a second
> but the take under the helper's own systemd unit, at 3.2 seconds, and the
> owner check on a folder of another account passed on Linux and macOS.

### What this does not do

- **A dataset mounted beneath the root.** A snapshot of a dataset holds,
  where another dataset is mounted beneath it, the folder the mount covers:
  usually empty, with that folder's own mode and owner. The live walk stops
  at the mount and records the mounted dataset's root with the boundary's
  diagnostic; the walk through the snapshot records the covered folder
  without one, and, where the folder held files beneath the mount, those
  too. Neither records the mounted dataset's files. The same holds for any
  file system mounted beneath a root read through a Btrfs, ZFS or APFS
  volume snapshot. Recording it as the live walk does needs the walk to know
  where the live tree is mounted over, and is a step of its own.

  > **2026-12 ([Amendment 16](#amendment-16-2026-12--a-volume-mounted-beneath-a-root)).** Done: a walk through a volume snapshot states each folder where it is
  > declared, and records one on another device than the declared root's
  > as the live walk does, with the boundary and nothing beneath.
- **Only `zfs` at `/usr/sbin`.** A distribution that installs it elsewhere
  without that path takes none, failing in the runner's words.

  > **2026-12 ([Amendment 18](#amendment-18-2026-12--the-helpers-programs-where-the-system-keeps-them)).** Done: `zfs` is found in
  > `/usr/sbin`, `/sbin`, `/usr/bin` or `/bin`, where root alone may write it
  > and every folder on the way to it.
- **No hold.** A snapshot the helper took can be destroyed by root while it
  is held, as a Btrfs one can; ZFS's `hold` would refuse that, and was left
  out as protecting only against root.
- **An encrypted dataset** is snapshotted as any other, and mounts only while
  its key is loaded, as the dataset itself does.

### Consequences

- A set that asks, on a ZFS dataset on Linux, reads it through a snapshot,
  records 3, and releases it however the backup ends.
- Threat model T-16 gains the programs the helper now runs as root, the mark
  it trusts, and the folder it mounts in.
- `FallbackPlan.SnapshotHelper` keeps its floor; the ZFS mechanism runs in
  the scripted suite on every POSIX runner and against a real pool in the
  root step, which the merged report unions.

**Built:** `SnapshotHelper/ZfsMechanism`, `SnapshotHelper/HelperCommands`,
`SnapshotHelper/SnapshotHelperHost`:

- `SnapshotHelper.Tests/ZfsMechanismTests`, against scripted programs: the
  mechanism takes a ZFS offer and no other; a take judges the reach rule of
  the dataset's mount point, and refuses an offer naming a snapshot, a
  bookmark, a range, a list, an option or nothing, before it runs anything;
  it snapshots the dataset marked and mounts it read-only, running nothing,
  taking no device and honouring no set-user bit, at the keeper's name
  beneath `zfs`, a folder every account passes, in one only root may enter;
  a take ZFS refuses fails in its words, leaving nothing; one whose mount
  fails, or whose folder to show in is a link or one others may write,
  destroys the snapshot; a release unmounts, detaching where the mount is
  busy, removes the folder and destroys, and one whose unmount fails
  altogether destroys nothing; a destroy that fails stands where ZFS still
  lists the snapshot or cannot list, and is done where it lists none; a
  snapshot of the name a person took is never destroyed; another mechanism
  finds what the first held by its mark, and names a folder shown but held
  nowhere; a machine where ZFS is missing or cannot list names none; a name
  ZFS could read as more than one snapshot is refused before anything runs.
- `SnapshotHelper.Tests/ProcessCommandsTests`: a program that cannot be
  started is an I/O failure naming it.
- `SnapshotHelper.Tests/ZfsVolumeSnapshotTests`, as root on a ZFS pool: a
  take snapshots the dataset marked and shows it read-only, running
  nothing, taking no device and honouring no set-user bit, as a device of
  its own, holding the files as they were, with nothing appearing in the
  dataset; a release destroys the snapshot it names and no other, a
  person's own kept; starting destroys what a helper before it left, shown
  or not, and keeps another prefix and its own prefix unmarked; stopping
  releases what it holds; the helper as its host runs it takes one.
- `SnapshotHelper.Tests/ZfsBackupTests`, as root, the agent's provider and
  client asking the real helper: a backup captures a file as it was when
  the snapshot was taken, leaves out one made since, records 3 and releases
  what it took; a second backup through a fresh snapshot, held on another
  device than the first, reads no file left alone and finds a renamed one by
  its identity.

## Amendment 16 (2026-12) — a volume mounted beneath a root

### Context

[Amendment 15](#amendment-15-2026-12--zfs) recorded a finding every
mechanism on Linux and macOS shares. Where another volume is mounted beneath
a root, a volume snapshot of the root's volume holds, there, the folder the
mount covers: usually empty, with that folder's own mode, owner and times,
and whatever was put in it before the mount. The live walk stops at the
mount and records the mounted volume's root with the boundary's diagnostic.
The walk through the volume snapshot recorded the covered folder without
one, and anything beneath it. So a backup through a volume snapshot recorded
that folder unlike a live backup, and backed up files no live backup can
see. LVM, step 7b, would inherit it, so it is settled before LVM is built.

Amendment 4 had settled one case of it: a Btrfs nested subvolume, which a
Btrfs volume snapshot holds as a placeholder with inode number 2.

### Decision

**A folder the declared tree holds on another volume is recorded as the
live walk records it.** A walk reading its root through a volume snapshot,
and naming the device it reads by the declared root's (Amendment 4), states
each folder it meets where it is declared, by its path, following no link
at its end. Where that is a folder on another device than the declared
root's, the walk records it as Amendment 4 records a nested subvolume: from
its own stat there, its attributes read by its path, with the boundary's
diagnostic naming the mounted volume's file system, and nothing beneath.
Amendment 4's placeholder rule stays for a placeholder whose live folder is
gone. A walk told to cross boundaries, which no host asks for, stops there
too, as at a nested subvolume, since the volume snapshot holds nothing of
the mounted volume to cross into.

Only a folder both hold is a boundary. Where the volume snapshot holds a
file, or the declared tree holds anything but a folder there, the volume
snapshot's entry is read as before: a mount made after the volume snapshot
was taken does not hide what it holds.

A walk that names no device it reads states nothing more: one through a
shadow copy, which keeps its volume's serial number
([Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does)),
and one whose declared root cannot be stated.

The cost is one stat by path for each folder of a walk through a volume
snapshot, of the live tree. Two other ways were weighed. Reading the mount
table as the volume snapshot is taken, and handing the walk the mount points
beneath each root, costs one read rather than a stat for each folder, but is
a second answer that can disagree with the device comparison the live walk
itself makes, and misses a mount made or gone during the walk. Taking a
volume snapshot of each volume mounted beneath a root as well would record
files the live walk does not, since it stops at the mount, and spend the
helper's eight.

### What this does not do

- **A folder above is stated by its path.** The declared path is stated as
  Amendment 4's rule states it, following a link above its last part. A
  folder above it replaced by a link since the volume snapshot was taken
  leads the stat wherever the link does, and a folder there on another
  device is then recorded at the boundary with that folder's metadata.
- **No test on macOS.** No test mounts a volume beneath a root on macOS;
  the rule is the same code there, held by Linux's tests.
- **What a shadow copy holds** where a volume is mounted in a folder is not
  examined here.

### Consequences

- A backup through a volume snapshot records a folder with a volume mounted
  over it as a live backup does, the same object run after run, and no
  longer backs up the files the mount covers.
- FR-SNP-016 is amended.

**Built:** `Filesystem.Local/LocalFileSystemSource`:

- `Filesystem.Tests/VolumeSnapshotWalkTests`, as root, a copy of the
  declared folder on memory standing in for a volume snapshot: a folder
  over which another volume is mounted where it is declared, which the copy
  holds with a file in it, is recorded with the live walk's identity, mode,
  modification time and diagnostics, the boundary naming the mounted
  volume's file system rather than the copy's, and nothing beneath, covered
  or mounted; a folder the copy holds where the declared tree has a file of
  another volume mounted, and a file the copy holds where it has a folder of
  another volume mounted, are read through the copy; a copy on the declared
  root's own device, as a shadow copy is, is read through every folder.
- `SnapshotHelper.Tests/ZfsBackupTests`, as root on a ZFS pool, the agent's
  provider and client asking the real helper: a dataset mounted beneath the
  root, over a folder holding a file, is recorded through a snapshot as a
  live backup records it, the same on the next run, with no tree above it
  written again, and neither the covered file nor the mounted dataset's is
  recorded.

## Amendment 17 (2026-12) — LVM

### Context

Step 7b, and with it the last of this record's steps. The platform table
promises LVM thin snapshots on Linux. [Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)'s probe
offered LVM for any filesystem on an LVM logical volume, thin or not. A
snapshot of a logical volume that is not thin needs space set aside for it in
the volume group, and one that fills while it is held is dropped by the
kernel, its reads failing mid-backup. A thin snapshot shares its pool and
needs none. The helper is the fifth mechanism's home, as it was the fourth's:
LVM's metadata is its own format, and LVM's own tool is how it is changed.

### Decision

**The probe offers LVM only for a thin logical volume.** A thin volume's
device is kept on its pool's, whose uuid LVM ends `-tpool`; sysfs names the
devices beneath a device in its `slaves` folder, which any account may read.
A logical volume on anything else, a disk or the origin of a snapshot that is
not thin, offers none: "this root is on ext4 on LVM logical volume vg/home,
which is not thin-provisioned; captures will be live". Taking a snapshot with
space set aside was weighed: how much of the volume group's free space a
backup may take is the person's choice, not the helper's, and a snapshot that
fills fails the backup reading through it.

**The helper runs LVM's own `lvm`, at `/usr/sbin/lvm`, by its full path, the
command its first argument.** Before it takes anything it asks LVM what the
logical volume is and which pool it is in, and refuses, in LVM's terms, one
that is not thin in a pool: a cached volume, whose pool is a cache, among
them. Then it asks how full the pool is, of data and of metadata, and refuses
at four fifths of either, the share at which LVM's own monitoring first warns:
a snapshot holds the blocks the volume rewrites while it is held, and a thin
pool that fills fails the volume's own writes. A share LVM gives with a
locale's decimal comma is read as one with a point.

**A take is one `lvcreate`.** `lvcreate --snapshot --name <name> --addtag
fallbackplan-helper --setactivationskip n --permission r vg/lv`: a thin
snapshot under the keeper's name, in the volume's own pool, read-only, active
at once, and tagged as the helper's in the same command. LVM suspends the
volume as it takes it, which freezes its file system, so the snapshot holds a
clean one. It is mounted read-only, running nothing, taking no device and
honouring no set-user bit, at `lvm/<name>` beneath the helper's folder, in a
folder of LVM's own, as ZFS's are, and only where every account may reach the
volume's mount point live (Amendment 4's rule). XFS refuses a second mount of
a file system with one's uuid, which the snapshot carries, so XFS's is
mounted with `nouuid`. It is mounted with `norecovery` too: the freeze LVM
takes the snapshot under leaves XFS's log covered but not marked clean, and
XFS will not replay a log on a read-only device, refusing the mount. The
freeze has already written in place everything the log holds, so the
snapshot read without replaying it is whole.

**A release and a reap remove only what carries the tag.** A release
unmounts, detaching where something still reads it, and runs `lvremove --yes`
on the snapshot only where LVM lists it with the tag; a remove that fails
counts as done only where LVM lists no such tagged volume. The mechanism
names every logical volume LVM lists with the tag, by names LVM reads as one
volume group's and one logical volume's, the first group's kept where a name
is listed in two, and every folder shown but held nowhere. So a logical
volume a person made under a name of the helper's prefix is never removed.

**The host gives the helper LVM on Linux, beside Btrfs and ZFS.** A set that
asks, on a thin logical volume, reads through an LVM snapshot.

**CI.** A step before the root step, "Keep an LVM thin pool on a loop device
(Linux)", installs LVM's tools, its thin-provisioning tools and XFS's where
the image lacks them, makes a volume group on a one-gigabyte file, a thin pool
of three quarters of it, and a thin volume mounted at
`/mnt/fallbackplan-lvm`, which it names in `FALLBACKPLAN_LVM_FOLDER`. The root
step passes it through `sudo`. Each test makes a thin volume of its own, and
one a volume that is not thin, in the room left beside the pool.

CI's first run showed the XFS mount refused: `mount` could not mount the
snapshot read-only, the kernel saying recovery was required on a read-only
device. The same refusal, and the same file system read whole with
`norecovery`, came of a frozen XFS image copied to a loop device attached
read-only. Every other test against the real pool, and the take under the
helper's systemd unit, passed on that run.

### What this does not do

- **A logical volume that is not thin** is read live, saying why.
- **A pool four fifths full** is read live, saying why. The helper changes
  nothing of LVM's own settings, its pool's growth among them.
- **Only `lvm` at `/usr/sbin`.** A distribution that installs it elsewhere
  without that path takes none, failing in the runner's words.

  > **2026-12 ([Amendment 18](#amendment-18-2026-12--the-helpers-programs-where-the-system-keeps-them)).** Done: `lvm` is found as `zfs` is.
- **LVM's own records.** Each `lvcreate` and `lvremove` writes LVM's archive
  and backup of the volume group's metadata, as any does.
- **Btrfs or ZFS on LVM** still offers its own mechanism, and an encrypted
  volume on LVM still offers none, as Amendment 2 decided.

### Consequences

- A set that asks, on a thin logical volume on Linux, reads it through an LVM
  snapshot, records 3, and releases it however the backup ends; on a logical
  volume that is not thin, or one whose pool is four fifths full, it reads
  live and says why.
- Every step of this record is built: each platform's promised volume
  snapshot is taken by the helper, and a set that asks reads through it.
- Threat model T-16 gains the program the helper now runs as root, the tag it
  trusts, and the pool it fills.
- `FallbackPlan.SnapshotHelper` keeps its floor; the LVM mechanism runs in the
  scripted suite on every POSIX runner and against a real thin pool in the
  root step, which the merged report unions.

**Built:** `SnapshotHelper/LvmMechanism`, `SnapshotHelper/SnapshotHelperHost`,
`Filesystem.Local/LocalVolumes`:

- `Filesystem.Tests/VolumeProbeTests`, from a sysfs tree: a thin logical
  volume, kept on its pool's device, offers LVM; one kept on a disk, on the
  origin of a snapshot that is not thin, on a device whose uuid ends `-pool`,
  on another manager's device whose uuid ends `-tpool`, or on nothing sysfs
  names, offers none, saying it is not thin-provisioned.
- `SnapshotHelper.Tests/LvmMechanismTests`, against scripted programs: the
  mechanism takes an LVM offer and no other; a take judges the reach rule of
  the volume's mount point, and refuses an offer naming no logical volume LVM
  reads as one, or no mount point, before it runs anything; it refuses, in
  LVM's terms, a volume that is not thin in a pool, a cached one among them,
  and one whose pool is four fifths full of data or of metadata, a locale's
  decimal comma read as a point, and takes one just short of it; a take
  snapshots the volume read-only, active and tagged, and mounts it with
  `ro,nosuid,nodev,noexec`, `nouuid` and `norecovery` too for XFS, beneath
  `lvm`, answering the mount and the volume's mount point; a take LVM refuses
  fails in its words, leaving nothing; one whose mount fails, or whose folder
  to show in is a link, another account's or one others may write, removes
  the snapshot; a release unmounts, detaching where the mount is busy, and
  removes, and one whose unmount fails altogether removes nothing; a folder with nothing
  mounted is removed without an unmount; a remove that fails stands where LVM
  still lists the snapshot or cannot list, and is done where it lists none; a
  logical volume of the name carrying no tag is never removed; another
  mechanism finds what the first held by its tag, each name once, by names LVM
  reads as one group's and one volume's; a machine where LVM is missing or
  cannot list names none.
- `SnapshotHelper.Tests/LvmVolumeSnapshotTests`, as root on a thin pool: a
  take snapshots the volume read-only and tagged and shows it read-only,
  running nothing, taking no device and honouring no set-user bit, as a device
  of its own, holding the files as they were, with nothing appearing in the
  volume; an XFS volume's snapshot is shown as it was when taken, though it
  carries the volume's uuid and a log a read-only device cannot replay; a
  volume that is not thin is refused in the probe's words; a release removes
  the snapshot it names and no other, a person's own kept; starting removes
  what a helper before it left, shown or not, and keeps another prefix and its
  own prefix untagged; stopping releases what it holds; the helper as
  its host runs it takes one.
- `SnapshotHelper.Tests/LvmBackupTests`, as root, the agent's provider and
  client asking the real helper: a backup captures a file as it was when the
  snapshot was taken, leaves out one made since, records 3 and releases what
  it took; a second backup through a fresh snapshot, held on another device
  than the first, reads no file left alone and finds a renamed one by its
  identity.
- `SnapshotHelper.Tests/SnapshotHelperSystemdServiceTests`: under every
  hardening setting the helper's unit carries, it takes and releases an LVM
  snapshot, read outside the unit.

## Amendment 18 (2026-12) — the helper's programs, where the system keeps them

### Context

Amendments 15 and 17 ran `zfs`, `lvm`, `mount` and `umount` by fixed paths:
`/usr/sbin/zfs`, `/usr/sbin/lvm`, `/usr/bin/mount` and `/usr/bin/umount`.
Each recorded what that cost: a system that installs one elsewhere takes no
snapshot of that kind. A system that has not merged `/sbin` and `/bin` into
`/usr` keeps its volume tools in `/sbin` and its `mount` in `/bin`. A fixed
path was chosen so that nothing in the environment chooses the program. The
search path is the environment's, and was never the answer for a process
that runs as root.

### Decision

**The helper names each program it runs on Linux by its name, and finds it
in the system's own folders: `/usr/sbin`, `/sbin`, `/usr/bin` and `/bin`,
in that order.** It runs the first one it may run. It may run one only
where:

- it is a regular file that root owns and only root may write;
- every folder on the way to it, from `/`, is one root owns and only root may
  write;
- every link on the way is followed, and the folder each link sits in is held
  to the same rule, since whoever may write that folder may point the link at
  another of root's programs. A path that passes through more than 40 links
  is passed over.

The program is run by the path it was found at, a place and its name, with
no shell between, not by where its links end. A program that serves several
names reads which it is from the name it is run by: `mkfs.ext4` is
`mke2fs`, which run as itself makes ext2, and on a system built on busybox
`mount` is busybox. Every link on the way has been judged, and no account
but root may change one, so none can be pointed elsewhere before the run. A
name found nowhere the helper may run it fails as a program
that cannot be started already did: an I/O failure, which now names each
place and why it was passed over. A mechanism answers that as before, with no
snapshot of its kind on this machine. The search path is never read.

The mode bits are the whole test. Where a POSIX access list grants another
account write, the group bits carry its mask, so such a program or folder
reads as one its group may write, and is passed over.

APFS's programs on macOS keep their full paths: the system volume that holds
them is sealed, and they are where the platform puts them.

### Consequences

- A system that keeps `zfs` or `lvm` in `/sbin`, or `mount` in `/bin`, takes
  snapshots of those kinds.
- A program put in one of those folders by an account other than root, or
  reached through a folder or a link another account may change, is never
  run.
- Threat model T-16 says the same of what the helper runs as root.

**Built:** `SnapshotHelper/SystemPrograms`, `SnapshotHelper/HelperCommands`,
`SnapshotHelper/ZfsMechanism`, `SnapshotHelper/LvmMechanism`:

- `SnapshotHelper.Tests/SystemProgramsTests`, from a file tree held in
  memory: the folders looked in are the system's own, in order; a program at
  `/usr/sbin` is found there, and one only at `/sbin` or `/bin` is found
  there; a program reached through links, a merged system's and an
  alternatives system's, or found through a linked folder, is run by the
  path it was found at, and one that is a link to another name keeps its
  own; each of these is passed over for the next:
  - a program root does not own;
  - one others may write, whether its group may or not;
  - one in a folder others may write, or beneath one root does not own;
  - one reached through a link that ends in, or passes through, a folder
    others may write;
  - a folder or a pipe of the program's name;
  - links that do not end.

  Under a root folder others may write, nothing is run. A program found
  nowhere is an I/O failure naming each place and why, and a name with a
  path in it is refused. On the machine running the tests, `mount` is found,
  root's and written by root alone, `sh`, a link to the system's shell, is
  found by its own name, and a program in a folder others may write is not
  run.
- `SnapshotHelper.Tests/ProcessCommandsTests`: a bare name is run where the
  system keeps it, and one found nowhere the helper may run it is an I/O
  failure, never a search of the path.
- The real-pool suites, `SnapshotHelper.Tests/ZfsVolumeSnapshotTests` and
  `SnapshotHelper.Tests/LvmVolumeSnapshotTests` with their backups, run the
  programs as found in CI's root step.

---

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Written after adverse-I/O coverage showed live capture's two hard limits — a continuously-written file captured torn and reported clean, and a Windows locked file not captured at all. Decision fixed on a privileged helper rather than an elevated agent, because the per-account keystore makes elevation cost unattended unlock. All three platforms offered, none promised, degrading to live capture exactly as sparse detection degrades. The VSS interop path is explicitly unresolved and gates the Windows half |
| 2026-09 | Proposed | Renumbered from ADR-0048 in the merge that brought this line together with the branch, which had already assigned 0048 to a different decision. The decision itself is unchanged and arrives whole: nothing on the branch overlaps it. |
| 2026-12 | Proposed (related) | [ADR-0229](0229-small-files-are-archived-several-at-a-time.md) §5: a claim its attempt never appends is released, so the bound on retries this record's alternatives note is gone; held by `Repository.Tests/EndToEnd/UnwrittenClaimTests` |
| 2026-12 | Accepted | The maintainer chose to build it. [Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot) is step 1 of a seven-step plan: a publication reads each root through the volume snapshot a provider takes, records the declared path and the weakest method any root got, reads every root live when the provider fails, and releases what was taken however it ends. No provider takes one yet, so every backup is still live. The amendment also corrects *Consequences*: CI's root step and its elevated Windows runner can test the helper's privileged calls. `Filesystem/VolumeSnapshots`, `Repository/SnapshotPublication`; `Filesystem.Tests/VolumeSnapshotSetTests`, `Repository.Tests/VolumeSnapshotCaptureTests` |
| 2026-12 | Accepted (amended) | [Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism) is step 2: the probe describes the volume each root is on and names the volume snapshot it offers (VSS, APFS, Btrfs, ZFS or LVM, with what each will need) or none and why. It fixes the probe's filesystem name, which the snapshot signs, where a mount was matched by string prefix, the mount table's escapes went undecoded, macOS named every volume APFS, a root was declared through a link, and a Windows volume was mounted at a folder. It finds that a Btrfs volume snapshot holds a nested subvolume as an empty directory the walk would record unlike the live one, and moves the reason's report to step 4, where a set's setting lands. `Filesystem/VolumeSnapshots`, `Filesystem.Local/LocalVolumes`; `Filesystem.Tests/VolumeProbeTests` |
| 2026-12 | Accepted (amended) | [Amendment 3](#amendment-3-2026-12--the-helper-and-its-boundary) is step 3a of three: the helper as a process of its own, whose surface is take for a path, release by name and reap by name; it probes the path itself, holds at most eight volume snapshots for at most a day, admits only the account it was started naming and root or the administrators by the name the operating system gives the caller, and speaks a small protocol of its own. The agent's provider asks it once per volume, reads each root beneath the answer, and reads live, saying why, wherever it cannot. No mechanism is built and no host passes the provider. Step 3b is Btrfs and 3c the helper's service definitions. `SnapshotHelper/SnapshotKeeper`, `SnapshotHelper/SnapshotHelperServer`, `Filesystem.Local/SnapshotHelperCapture`, `Agent/SnapshotHelperClient`, `Domain/SocketPeer`; `SnapshotHelper.Tests/SnapshotHelperSurfaceTests`, `SnapshotHelper.Tests/SnapshotHelperBoundaryTests`, `SnapshotHelper.Tests/SnapshotHelperCaptureTests`, `ArchitectureTests/DependencyRuleTests` |
| 2026-12 | Accepted (amended) | [Amendment 4](#amendment-4-2026-12--btrfs) is step 3b: Btrfs, the helper's first mechanism. A volume snapshot is kept read-only in a folder of its file system's top level only root may enter, reached through a mount of the top level the helper makes for the moment, never beside the subvolume; it is shown read-only beneath the helper's folder, so the helper and the agent share the machine's mount namespace, and it is taken only of a subvolume whose root every account may reach live. The kernel's ioctls take, delete and name it. A walk through a volume snapshot names every entry by the declared root's device, so a second backup reads nothing left alone, and records a nested subvolume's placeholder as the live folder with its boundary. CI makes a Btrfs file system on a loop device for its root step. `SnapshotHelper/BtrfsMechanism`, `SnapshotHelper/LiveReach`, `Filesystem.Local/LocalFileSystemSource`, `Filesystem/MultiRootScan`; `SnapshotHelper.Tests/BtrfsVolumeSnapshotTests`, `SnapshotHelper.Tests/BtrfsBackupTests`, `SnapshotHelper.Tests/LiveReachTests`, `Filesystem.Tests/VolumeSnapshotWalkTests` |
| 2026-12 | Accepted (amended) | [Amendment 5](#amendment-5-2026-12--the-helpers-service-definitions-and-its-log) is step 3c: the helper's service definitions and its log. The agent's install --snapshot-helper prints a systemd unit, a LaunchDaemon or the `sc.exe` commands that run the helper as root or LocalSystem, admitting the account the agent's own definition runs as, on Windows by its virtual account's identifier; nothing is applied. The systemd unit takes no mount namespace, says so, and is hardened by settings that leave it alone, a capability bounding set of the four the helper fails without among them. Stopping releases what the helper holds and removes its socket; a start that fails says why and exits non-zero; under the SCM it reports as a service does, by the agent's rule for telling the SCM apart, now in Domain. It logs events 4200 to 4299 to its output, which each manager keeps. Live tests run the definitions under systemd, launchd and the SCM in CI. `Agent/ServiceUnit`, `SnapshotHelper/SnapshotHelperProcess`, `SnapshotHelper/SnapshotHelperService`, `SnapshotHelper/HelperLog`, `Domain/ServiceControlManager`; `SnapshotHelper.Tests/SnapshotHelperDefinitionTests`, `SnapshotHelper.Tests/SnapshotHelperSystemdServiceTests`, `SnapshotHelper.Tests/SnapshotHelperLaunchdServiceTests`, `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, `SnapshotHelper.Tests/SnapshotHelperLogTests` |
| 2026-12 | Accepted (amended) | [Amendment 6](#amendment-6-2026-12--a-sets-setting) is step 4a of two: a set's `capture_through_volume_snapshot`, true or false and off unless set, in configuration schema 16 with nothing to migrate. The service's backups of a set that asks take their volume snapshots through the helper, over the local probe and the agent's client at the helper's own address; every other set reads live. A root read live says why in the job's detail as well as the log, and the snapshot records 1; reading live never fails a backup. An edit through the service keeps the setting, which the contract does not carry yet. Direct mode does not ask the helper, whose client is the agent's and which admits only the service's account, root and the administrators, and its report says so. The end-to-end tests run beside the helper's other Btrfs tests, since a helper reaps the shared top level as it starts. Step 4b, the contract minor, both clients and the probe's reason reported where a person sets it, remains. `Application/ClientConfiguration`, `Agent/BackupRunner`, `Agent/ServiceCommandHandler`, `Repository/SnapshotPublication`, `Cli/OperationGateway`; `Application.Tests/VolumeSnapshotSettingTests`, `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, `Repository.Tests/VolumeSnapshotCaptureTests`, `Cli.Tests/BackupVolumeSnapshotDirectTests`, `SnapshotHelper.Tests/BtrfsSetBackupTests` |
| 2026-12 | Accepted (amended) | [Amendment 7](#amendment-7-2026-12--the-setting-through-the-contract) is step 4b: the setting through the contract and both clients, at contract 1.113. A set's descriptor carries `capture_through_volume_snapshot`, true or false in a listing; an upsert that sends none keeps what the set has, so a client before 1.113 changes nothing of it, and a new set that sends none does not ask. A set's status says that it asks and gives the reasons its last backup read live, each once, kept for each set as the files its last backup did not fetch are, and let go of by a backup that gives none. The console's other settings offer it as a tick, off for a new set, with a line saying it needs the snapshot helper; an edit sends what the tick shows, and a set's card gives each reason. The command line edits no set and gains no verb for it: its status line prints `capture:volume-snapshot` and `read-live`, with each reason beneath. The diagnostic bundle's copy of a set carries the setting. The probe's reason reported where a person sets it is step 4c. `Api/Results`, `Api/ContractVersion`, `Agent/ServiceCommandHandler`, `Agent/BackupRunner`, `Agent/ReadLiveStore`, `Agent/DiagnosticBundle`, `Cli/CliApplication`, `Web/wwwroot/app.js`; `Api.Tests/ContractAdditiveFieldsTests`, `Api.Tests/ConfigurationContractTests`, `Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, `Hosts.Tests/DiagnosticBundleTests`, `Cli.Tests/StatusVolumeSnapshotTokenTests`, `Web.Tests/CommandRelayTests`, `Web.Tests/StatusRelayNamesTests`, `Web.DomTests/VolumeSnapshotDomTests` |
| 2026-12 | Accepted (amended) | [Amendment 8](#amendment-8-2026-12--the-report-at-configuration-time) is step 4c, the last of step 4: the report at configuration time, at contract 1.114. Answering a draft, the service probes each root as its own account and says the volume it is on, what that volume offers or the probe's reason, and, where the draft asks, whether captures will be through a volume snapshot or live and why. It learns what the helper takes by a fourth request of the helper's protocol, `describe`, naming a kind of volume snapshot and answered from the helper's mechanisms, probing and taking nothing and logging nothing; connecting only, which cannot tell a helper's mechanisms, and a test take, which costs a volume snapshot a keystroke, were rejected. The helper is asked only where the draft asks, bounded at five seconds, and an older helper's refusal reads live. The console gives one line per root beside the tick, in the other settings and the wizard's last step; the command line gains no report, and the status's reasons still say this root. `Filesystem/VolumeSnapshots`, `Filesystem.Local/SnapshotHelperProtocol`, `SnapshotHelper/SnapshotKeeper`, `SnapshotHelper/SnapshotHelperServer`, `Agent/VolumeSnapshotReport`, `Agent/ServiceCommandHandler`, `Api/Results`, `Api/ContractVersion`, `Web/wwwroot/app.js`; `SnapshotHelper.Tests/SnapshotHelperSurfaceTests`, `SnapshotHelper.Tests/SnapshotHelperBoundaryTests`, `SnapshotHelper.Tests/SnapshotHelperLogTests`, `SnapshotHelper.Tests/VolumeSnapshotReportTests`, `SnapshotHelper.Tests/BtrfsSetReportTests`, `Hosts.Tests/CaptureThroughVolumeSnapshotTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Api.Tests/ConfigurationContractTests`, `Web.Tests/CommandRelayTests`, `Web.DomTests/VolumeSnapshotReportDomTests` |
| 2026-12 | Accepted (amended) | [Amendment 9](#amendment-9-2026-12--vss) is step 5a of two: VSS, the helper's second mechanism, closing this record's open spike with no dependency. The helper creates its backup components through vssapi.dll's exported CreateVssBackupComponentsInternal and calls every method by hand-rolled function pointers through the vtables of IVssBackupComponents and IVssAsync, each slot checked against mingw-w64's headers and Wine's IDL, IVssAsync's also against the Windows SDK's metadata, and every HRESULT named in the failure it raises. A shadow copy is taken in the file-share backup context, non-persistent and with no writers, as a copy backup, in the multithreaded apartment the process keeps, without CoInitializeSecurity, and only by a 64-bit process. It is held by holding the components under the keeper's name and released by deleting it and releasing them; a helper that dies leaves it, which CI showed, and reaping it is a step of its own. A take answers the shadow copy's device as the root and the volume's mount point as the base; a link beneath the helper's folder and ExposeSnapshot were weighed, and whether the agent's own account reads through the device is step 5b's. The host gives the helper the mechanism on Windows, so describe takes vss and a set that asks there reads through a shadow copy; the agent's provider reads one entry of each root the helper answers first, and where its account cannot, releases the volume snapshot at once and reads that volume's roots live, saying why, so the open question cannot fail a backup. CI's Windows runner, elevated in the suite's own step, takes one, reads through it, releases it, backs up through it, and kills a helper holding one. `SnapshotHelper/Vss`, `SnapshotHelper/VssBackupComponents`, `SnapshotHelper/VssMechanism`, `SnapshotHelper/SnapshotHelperHost`, `Filesystem.Local/SnapshotHelperCapture`; `SnapshotHelper.Tests/VssBindingTests`, `SnapshotHelper.Tests/VssMechanismTests`, `SnapshotHelper.Tests/VssVolumeSnapshotTests`, `SnapshotHelper.Tests/VssBackupTests`, `SnapshotHelper.Tests/SnapshotHelperHostTests`, `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, `SnapshotHelper.Tests/SnapshotHelperCaptureTests` |
| 2026-12 | Accepted (amended) | [Amendment 10](#amendment-10-2026-12--recording-shadow-copies-and-reaping-them) is the reaping step 5a left, before 5b. The helper records each shadow copy it holds, by the keeper's name and the shadow copy's id, as a value of a registry key beneath HKEY_LOCAL_MACHINE\SOFTWARE by default, written after AddToSnapshotSet gives the id and before DoSnapshotSet makes it, and removed only once the shadow copy is deleted or VSS no longer has it. Before every use the key's owner and access list are read through the handle used, and the key is refused, failing every take and naming the account, unless the system's account or the administrators own it and no account but theirs and the installer's is granted a right that changes it; a key the helper makes is given exactly that. The mechanism names what is recorded as well as what it holds, and releases a name only recorded by deleting its shadow copy by id from components of its own, so the keeper's reap as a helper starts deletes what one that died left; not found counts as gone, and a failed delete keeps the record. A file beneath the machine's program data and asking VSS for every shadow copy of the context were weighed. The host takes the key as --records, and tests record in keys of their own. CI's Windows runner kills a helper holding a shadow copy and sees the next helper reap it as it starts. The helper's pipe also gains the service listener's shape: the next instance is made before the one connected is served, and one its caller left is replaced, so an agent asking again at once, or beyond the four connections, finds the pipe. `SnapshotHelper/ShadowCopyRecords`, `SnapshotHelper/VssMechanism`, `SnapshotHelper/Vss`, `SnapshotHelper/SnapshotHelperHost`, `SnapshotHelper/SnapshotHelperServer`; `SnapshotHelper.Tests/ShadowCopyRecordKeyTests`, `SnapshotHelper.Tests/MemoryShadowCopyRecordsTests`, `SnapshotHelper.Tests/RegistryShadowCopyRecordsTests`, `SnapshotHelper.Tests/VssMechanismTests`, `SnapshotHelper.Tests/VssBindingTests`, `SnapshotHelper.Tests/SnapshotHelperHostTests`, `SnapshotHelper.Tests/VssVolumeSnapshotTests`, `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, `SnapshotHelper.Tests/HelperPipeInstanceTests` |
| 2026-12 | Accepted (amended) | [Amendment 11](#amendment-11-2026-12--a-walk-through-a-shadow-copy-names-its-entries-as-the-live-walk-does) is the first part of step 5b: a walk through a shadow copy names its entries as the live walk does, with nothing built. CI's elevated Windows runner showed that a shadow copy keeps its NTFS volume's serial number and each file's index, so a walk through one, told where its root is declared or not, gives every entry the live walk's key, device, file id, modification time and diagnostics, and a second backup through a fresh shadow copy takes every file left alone without reading it and finds a renamed one by its identity, archiving nothing. The tests passed the first time they ran and guard the naming Amendment 4 built, which renames nothing on Windows. A ReFS volume is not shown. The agent's own account and an online-only file remain of 5b. `SnapshotHelper.Tests/VssBackupTests` |
| 2026-12 | Accepted (amended) | [Amendment 12](#amendment-12-2026-12--the-agents-own-account-reads-through-a-shadow-copy) is the second part of step 5b: the agent's own account reads through a shadow copy, with nothing built. Under the SCM on CI's Windows runner, the agent as its own virtual account, no administrator, and the helper as LocalSystem admitting it, each registered as install prints them, backed a set that asks up through a shadow copy: the snapshot recorded 2, on two runners, and the shadow copy and its record were gone once the backup ended. The read-live answer of Amendment 9 stays for an account that cannot. `install --snapshot-helper`'s help no longer says no backup asks the helper. An online-only file met through a shadow copy remains of 5b. `Agent/AgentHost`; `SnapshotHelper.Tests/SnapshotHelperWindowsServiceTests`, `SnapshotHelper.Tests/ServiceRig` |
| 2026-12 | Accepted (amended) | [Amendment 13](#amendment-13-2026-12--an-online-only-file-met-through-a-shadow-copy-is-read-where-it-is-declared) is step 5b's last part, and with it step 5: an online-only file met through a shadow copy is read where it is declared. A real cloud files sync root on CI's Windows runner showed a shadow copy's read of its placeholder refused as on a read-only volume, 0x8007017D, with the provider asked for nothing, so a backup through the helper recorded the file not fetched. A walk reading its root elsewhere now gives an online-only file the declared root's path: it is opened, revalidated and freed there, and revalidation holds what is read to the volume snapshot's size and time for it. Hydrating every online-only file before taking the shadow copy was rejected. `Filesystem.Local/LocalFileSystemSource`; `SnapshotHelper.Tests/VssOnlineOnlyTests`, `SnapshotHelper.Tests/CloudSyncRoot` |
| 2026-12 | Accepted (amended) | [Amendment 14](#amendment-14-2026-12--apfs) is step 6: APFS, the helper's third mechanism. It takes a local snapshot through macOS's own `tmutil`, which carries the entitlement the kernel's call needs, finds it among the volume's by the date `tmutil` answers, records it before mounting it in a folder only root may enter, and mounts it read-only beneath the helper's folder. It takes none of a volume whose mount point not every account may reach live, Amendment 4's rule reading macOS's extended access lists. A release unmounts it and deletes only a date the helper recorded, and the reap unmounts and deletes what a helper that died left. A root is read where the Data volume holds it: its links resolved, as realpath resolves them, and its path taken beneath the Data volume's mount point, so a root beneath a firmlink or beneath `/tmp`, `/var` or `/etc` is read through the local snapshot. CI's hosted runner showed `tmutil` refused, error 73, where launchd had no job serving the daemon it asks, so a step loads it; that it runs as root with Full Disk Access granted to its shell; and backups through the helper recording 3, a second reading nothing left alone. `SnapshotHelper/ApfsMechanism`, `SnapshotHelper/HelperCommands`, `SnapshotHelper/LiveReach`, `SnapshotHelper/SnapshotHelperHost`, `Filesystem.Local/SnapshotHelperCapture`, `Filesystem.Local/LocalVolumes`; `SnapshotHelper.Tests/ApfsMechanismTests`, `SnapshotHelper.Tests/ApfsVolumeSnapshotTests`, `SnapshotHelper.Tests/ApfsBackupTests`, `SnapshotHelper.Tests/ApfsVolume`, `SnapshotHelper.Tests/LiveReachTests`, `SnapshotHelper.Tests/SnapshotReadPathTests`, `SnapshotHelper.Tests/SnapshotHelperCaptureTests`, `SnapshotHelper.Tests/SnapshotHelperHostTests`, `SnapshotHelper.Tests/SnapshotHelperLaunchdServiceTests` |
| 2026-12 | Accepted (amended) | [Amendment 15](#amendment-15-2026-12--zfs) is step 7a, ZFS, the helper's fourth mechanism; step 7 is split, 7b being LVM. ZFS's kernel interface takes argument lists in a format of its own, so the helper runs ZFS's own zfs by its full path, as it runs tmutil on macOS. It refuses a dataset or a name zfs could read as more than one snapshot or as an option, judges the reach rule of the dataset's mount point, takes the snapshot with a user property of its own set in the same transaction, and mounts it read-only, running nothing, taking no device and honouring no set-user bit, beneath a folder of ZFS's own in the helper's folder, so Btrfs's mechanism never lists a ZFS mount as its own. A release and a reap destroy only a snapshot that carries the mark, so a snapshot a person took is never destroyed whatever its name; a record in the helper's folder and the name's prefix alone were weighed. A destroy that fails counts as done only where ZFS lists no such snapshot, and a machine without ZFS lists none. A program the helper cannot start is now an I/O failure naming it. The host gives the helper the mechanism on Linux beside Btrfs's, and CI makes a pool on a file for the root step. A dataset mounted beneath a root is still read as the folder the snapshot holds there, not the boundary the live walk records, as for every mechanism. `SnapshotHelper/ZfsMechanism`, `SnapshotHelper/HelperCommands`, `SnapshotHelper/SnapshotHelperHost`; `SnapshotHelper.Tests/ZfsMechanismTests`, `SnapshotHelper.Tests/ProcessCommandsTests`, `SnapshotHelper.Tests/ZfsVolumeSnapshotTests`, `SnapshotHelper.Tests/ZfsBackupTests`, `SnapshotHelper.Tests/ZfsVolume` |
| 2026-12 | Accepted (amended) | [Amendment 16](#amendment-16-2026-12--a-volume-mounted-beneath-a-root) settles the finding Amendment 15 recorded for every mechanism on Linux and macOS: a volume snapshot holds, where another volume is mounted beneath a root, the folder the mount covers. A walk through a volume snapshot that names the device it reads now states each folder where it is declared, by its path, and records one on another device than the declared root's as the live walk does, from its own stat there, with the boundary naming the mounted volume's file system and nothing beneath, even where told to cross boundaries; only a folder both hold is a boundary, and Amendment 4's placeholder rule stays for a nested subvolume whose live folder is gone. A walk through a shadow copy states nothing more. Reading the mount table at the take and taking a volume snapshot of each mounted volume were weighed. `Filesystem.Local/LocalFileSystemSource`; `Filesystem.Tests/VolumeSnapshotWalkTests`, `SnapshotHelper.Tests/ZfsBackupTests` |
| 2026-12 | Accepted (amended) | [Amendment 17](#amendment-17-2026-12--lvm) is step 7b, LVM, the helper's fifth mechanism, and the last of the record's steps. The probe offers LVM only for a thin logical volume, kept on its pool's device as sysfs names it; one that is not offers none, saying so, since a snapshot of it would need space set aside that is the person's to give. The helper runs LVM's own lvm by its full path, refuses in LVM's terms a volume that is not thin in a pool and one whose pool is four fifths full of data or metadata, the share at which LVM's monitoring first warns, and takes a thin snapshot read-only, active at once and tagged as its own in one command. It mounts it read-only, running nothing, taking no device and honouring no set-user bit, beneath a folder of LVM's own, XFS's without its uuid checked or its log replayed, which the freeze has already written in place, of a volume whose mount point every account may reach live. A release and a reap remove only a volume that carries the tag; a remove that fails counts as done only where LVM lists no such volume. The host gives the helper the mechanism on Linux beside Btrfs's and ZFS's, and CI makes a thin pool on a loop device for the root step. `SnapshotHelper/LvmMechanism`, `SnapshotHelper/SnapshotHelperHost`, `Filesystem.Local/LocalVolumes`; `SnapshotHelper.Tests/LvmMechanismTests`, `SnapshotHelper.Tests/LvmVolumeSnapshotTests`, `SnapshotHelper.Tests/LvmBackupTests`, `SnapshotHelper.Tests/LvmVolume`, `Filesystem.Tests/VolumeProbeTests` |
| 2026-12 | Accepted (amended) | [Amendment 18](#amendment-18-2026-12--the-helpers-programs-where-the-system-keeps-them): the helper's programs on Linux, zfs, lvm, mount and umount, are named by their names and found in the system's own folders, /usr/sbin, /sbin, /usr/bin and /bin, in that order: the first that is a regular file root owns and only root may write, reached from the root through folders and links each of which root owns and only root may write, and run by the path it was found at, its name kept. One found nowhere is an I/O failure naming each place and why; the search path is never read. `SnapshotHelper/SystemPrograms`, `SnapshotHelper/HelperCommands`, `SnapshotHelper/ZfsMechanism`, `SnapshotHelper/LvmMechanism`; `SnapshotHelper.Tests/SystemProgramsTests`, `SnapshotHelper.Tests/ProcessCommandsTests` |
