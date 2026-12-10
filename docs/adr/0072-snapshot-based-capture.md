# ADR-0072 — Snapshot-based capture: a privileged helper, and what each platform is actually promised

**Status:** Accepted (amended 2026-12, [Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot), [Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism))
**Date:** 2026-08
**Requirements:** NFR-OPS-002, NFR-REL-001, FR-SNP-016 (Amendments 1 and 2), FR-SNP-008 (Amendment 2)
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

**The Linux caveat is stated in the product, not just here.** A user who enables
snapshot capture on an ordinary ext4 partition gets live capture, and the failure
mode this whole area already suffers from is silence. The probe's finding is
reported at configuration time — "this root is on ext4 with no volume manager;
captures will be live" — rather than discovered later by reading
`consistency_method` on a snapshot they have already taken.

> **2026-12 ([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)).** The probe names the reason, in these words for
> ext4 on a plain partition. Step 4 reports it, with the setting it describes.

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

**A new assembly needs a coverage floor** before it can land, and largely
unreachable platform code drags one down. Splitting the untestable shim thinly
from the testable decision-making is what keeps that honest rather than merely
passing.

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

**A finding the mechanism steps inherit.** The walk's identities are read from
the volume snapshot. A Btrfs, ZFS or LVM volume snapshot, and an APFS one once
mounted, reports a device number of its own, different each run. The
unchanged-file short-circuit (NFR-PERF-003) and rename detection compare device
and file id, so they would match no file, and every run through a volume
snapshot would read every file again. A shadow copy is to be checked the same
way. The step that lands the first mechanism makes the walk report the declared
volume's device, and tests that a second run through a volume snapshot reuses
what the first captured.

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

So the helper's privileged calls can be tested on CI, in a step of that shape.
This is the plan, not something done:

- On the Linux runner, a Btrfs file system or a ZFS pool on a loop device, a
  volume snapshot of it taken and released through the helper.
- On the macOS runner, an APFS local snapshot of the runner's own volume, mounted
  and released.
- On the Windows runner, a shadow copy of its system volume.

What stays out of reach is narrower than *Consequences* said. A macOS runner
still cannot be granted Full Disk Access, which matters only for the folders the
system protects; a volume snapshot of an ordinary folder needs none. A test whose
platform cannot take one is skipped and says why, and a skipped test proves
nothing about its platform.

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

> **2026-12 ([Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism)).** Step 2 is built. The reason it names
> is reported by step 4, where a set's setting lands, since until then there is
> no setting to configure.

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

### A finding step 3 inherits: a nested subvolume in a Btrfs volume snapshot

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

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Written after adverse-I/O coverage showed live capture's two hard limits — a continuously-written file captured torn and reported clean, and a Windows locked file not captured at all. Decision fixed on a privileged helper rather than an elevated agent, because the per-account keystore makes elevation cost unattended unlock. All three platforms offered, none promised, degrading to live capture exactly as sparse detection degrades. The VSS interop path is explicitly unresolved and gates the Windows half |
| 2026-09 | Proposed | Renumbered from ADR-0048 in the merge that brought this line together with the branch, which had already assigned 0048 to a different decision. The decision itself is unchanged and arrives whole: nothing on the branch overlaps it. |
| 2026-12 | Proposed (related) | [ADR-0229](0229-small-files-are-archived-several-at-a-time.md) §5: a claim its attempt never appends is released, so the bound on retries this record's alternatives note is gone; held by `Repository.Tests/EndToEnd/UnwrittenClaimTests` |
| 2026-12 | Accepted | The maintainer chose to build it. [Amendment 1](#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot) is step 1 of a seven-step plan: a publication reads each root through the volume snapshot a provider takes, records the declared path and the weakest method any root got, reads every root live when the provider fails, and releases what was taken however it ends. No provider takes one yet, so every backup is still live. The amendment also corrects *Consequences*: CI's root step and its elevated Windows runner can test the helper's privileged calls. `Filesystem/VolumeSnapshots`, `Repository/SnapshotPublication`; `Filesystem.Tests/VolumeSnapshotSetTests`, `Repository.Tests/VolumeSnapshotCaptureTests` |
| 2026-12 | Accepted (amended) | [Amendment 2](#amendment-2-2026-12--the-probe-names-the-mechanism) is step 2: the probe describes the volume each root is on and names the volume snapshot it offers (VSS, APFS, Btrfs, ZFS or LVM, with what each will need) or none and why. It fixes the probe's filesystem name, which the snapshot signs, where a mount was matched by string prefix, the mount table's escapes went undecoded, macOS named every volume APFS, a root was declared through a link, and a Windows volume was mounted at a folder. It finds that a Btrfs volume snapshot holds a nested subvolume as an empty directory the walk would record unlike the live one, and moves the reason's report to step 4, where a set's setting lands. `Filesystem/VolumeSnapshots`, `Filesystem.Local/LocalVolumes`; `Filesystem.Tests/VolumeProbeTests` |
