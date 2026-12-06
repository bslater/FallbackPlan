# ADR-0170 — A restore plan judges names by the target's naming rules

**Status:** Accepted
**Date:** 2026-10
**Requirements:** FR-RST-003 (amended: the plan names every name the target cannot make, before any byte moves; by Amendment 1, a name longer in bytes than a Linux target holds; by Amendment 2, two paths are a collision only where the target takes them for one; by Amendment 5, judged as the volume of each folder a restore writes to takes names, where it says; by Amendment 6, by Windows' rules where a volume written to names files by them, as a FAT or exFAT drive does wherever it is mounted; by Amendment 9, a name's length as the volume counts it, in bytes or in UTF-16 units), FR-RST-005 (amended: a restore on Windows refuses a name Windows would not keep, rather than reporting it restored under another; by Amendment 3, where the volume takes two of a snapshot's names for one, the second fails naming the first rather than moving it aside; by Amendment 4, the recovery tool refuses the second alike rather than replacing the first; by Amendment 7, a name and the name with a trailing period are two such names where the volume takes them for one; by Amendment 8, so is a file in a folder the volume takes for one the run landed into; by Amendment 10, each item whose whole path where the run lands would pass the longest path the platform opens; by Amendment 11, so would the path what stands in its way is moved aside to, or its copy kept beside it is written under)
**Related:** [ADR-0152](0152-the-recovery-tool-keeps-every-path-inside-its-output-by-the-executors-rule.md) (the executor's rule for where a repository's path is written, which the recovery tool shares), the [prior-art review](../review/2026-08-prior-art-learnings.md)'s T-7

**Built:**
- The rule: `Domain/RestorePaths` states which names Windows keeps as they are written. It refuses a device's name with or without an extension, any of `< > : " / \ | ? *` or a control character, a trailing space or period, and a component of more than 255 UTF-16 units.
- The plan: `Restore/RestorePlan` gives the target profile a flag for Windows' naming rules, set by the local profile where it runs on Windows. The planner names, as a conflict, each item whose own name the executor would refuse on any target, and under Windows' rules each item whose name Windows would not keep.
- The executor: on Windows, `RestorePaths.TryResolve` refuses a component Windows would not keep, for the executor and the recovery tool alike.
- The tests:
  - `Domain.Tests/WindowsNamesTests` — which names Windows keeps; on Windows such a name is refused with a reason naming Windows, and on POSIX it is taken
  - `Repository.Tests/RestorePlanTests` — a snapshot of names a POSIX source wrote plans with each one Windows would refuse or alter named, and the one no target restores, while a POSIX target names only the latter; Windows' own names plan clean on a stated POSIX target

---

## Context

Names are captured as their source wrote them, and paths in the format are plain components with no separator. A snapshot is portable; a filesystem is not. A POSIX source can hold names that Windows refuses or alters:

- **A device's name.** `CON`, `aux.txt` or `LPT9.doc` is reserved for a device on Windows. Windows' own guidance is never to name a file so, and a write to such a path may reach the device.
- **A refused character.** Windows refuses `?`, `*`, `<`, `>`, `|`, `"` and control characters in a name.
- **A trailing space or period.** Windows strips it, so `notes.` lands on `notes`. Where both exist, one overwrites the other.
- **A long component.** Windows allows 255 UTF-16 units in one component; a POSIX volume counts bytes.

Only the executor judged names, and only by the rule every target shares: no separator, drive marker, NUL, `.` or `..` (ADR-0152). It judged them at execution, after the plan was approved, as an item refused partway through the run. Nothing judged a name by Windows' rules. On Windows, the path the executor built for `notes.` is normalised to `notes`, inside the root, so it passed the fence and was written there.

The [prior-art review](../review/2026-08-prior-art-learnings.md)'s T-7 noted that every restore test plans on the platform that captured. The degradations that matter appear only when the two platforms differ, and they must be surfaced in the plan **before any byte moves**, which the plan already promises for case collisions.

## Decision

### 1. One rule for the names Windows keeps

`RestorePaths.IsWindowsName` states the rule, beside the rule every target shares, in Domain. The recovery tool may not reference the restore project, and two copies of a naming rule drift apart (ADR-0152). It is judged on any platform.

### 2. The target says whether it names by Windows' rules

The target profile gains `WindowsNamingRules`. Like `CaseSensitive`, it is stated rather than read from the running platform. A plan for a Windows target can therefore be made, and tested, on any host. The local profile sets it where it runs on Windows.

### 3. The plan names what the target cannot make

The planner judges each item by its own last component; a folder's name is judged as the folder's item, so a bad folder is one conflict rather than one per file under it.

- **A name the executor refuses on every target** is a conflict on every target. Before, it surfaced only as a refused item at execution.
- **Under Windows' rules**, a name Windows would not keep is a conflict, with the reason.

Conflicts are the operator's call, as case collisions already are. The plan reports them; it does not rename or drop anything.

### 4. A restore on Windows refuses what Windows would not keep

On Windows, `TryResolve` refuses such a component with a reason that names Windows, so the item fails and is named in the receipt. The fence that keeps a path inside the root cannot catch this. Windows does not refuse these names: it writes them somewhere else, under a path the fence finds inside the root. On POSIX nothing changes; the names are legal there and restore as written.

## Consequences

- A restore of a POSIX snapshot onto Windows says, at plan time, every name that will not land as written, and why.
- No name is written on Windows under another name, so no file lands on another's path and a restore never reports a file restored that is not where it says.
- A restore planned and run on POSIX is unchanged, except that a name no target restores is now named in the plan as well as refused at execution.

## What this does not do

- **Restore the refused names under others.** A mapped name, such as an escaped character or a suffix, would restore the bytes under a name the source never had, and needs an operator's choice and a receipt that says so. Not built.
- **Judge a POSIX target by its own limits.** A POSIX volume's 255-byte component limit, and macOS's composed-name rules, are not judged. The plan's whole-path byte limit (`MaxPathBytes`) is unchanged.

  > **Built 2026-12 for a path's length ([Amendment 10](#amendment-10-2026-12--a-path-is-judged-where-it-lands)).** The local profile states the longest path Linux and macOS open, and a plan holds each item to it by the whole path it is written under where the run lands.

  > **Built 2026-10 for Linux ([Amendment 1](#amendment-1-2026-10--a-name-longer-than-a-linux-target-holds)).** A target that counts a name in bytes states how many it holds, and the local profile states 255 on Linux. A name longer than that is a conflict. macOS's limit and its composed-name rules are still not judged.

  > **2026-10 ([Amendment 2](#amendment-2-2026-10--a-collision-is-named-only-where-the-target-takes-the-two-names-for-one)).** That macOS takes a name's composed and decomposed forms for one name is now stated, and two such names are a collision there. A volume that stores a name in another form than it was given, as HFS+ stores one decomposed, is still not judged, nor is macOS's limit.

  > **Built 2026-12 for macOS's limit ([Amendment 13](#amendment-13-2026-12--macoss-volumes-hold-a-name-to-255-utf-16-units)).** macOS's volumes hold a name to 255 UTF-16 units as it is given, held to the platform by a test, and a plan there judges each name so. A volume that stores a name decomposed is still not judged.
- **Judge a destination by its volume rather than its platform.** A FAT or SMB volume mounted on POSIX may name by stricter rules than its host. The flag says what the platform does, and a caller that knows better can set it.

  > **2026-10 ([Amendment 3](#amendment-3-2026-10--a-run-never-moves-aside-what-it-restored-itself)).** A run no longer moves aside, replaces or fails unnamed over a file it restored itself where its volume takes two of the snapshot's names for one: the second fails, naming the first. The plan still judges by the platform.

  > **Built 2026-11 for case and normalisation ([Amendment 5](#amendment-5-2026-11--the-plan-reads-how-the-volume-it-writes-to-takes-names)).** The plan reads how the volume of each folder a restore writes to takes names, where the volume says, and judges collisions so. The other naming rules, Windows' and a name's byte limit, still follow the platform.

  > **Built 2026-11 for Windows' rules ([Amendment 6](#amendment-6-2026-11--a-fat-or-exfat-drive-names-by-windows-rules-wherever-it-is-mounted)).** A FAT or exFAT drive names files by Windows' rules wherever it is mounted, and the plan judges the names written to one by them. A share does not, and a name's byte limit still follows the platform.

  > **Built 2026-11 for a name's length ([Amendment 9](#amendment-9-2026-11--a-names-length-is-judged-as-the-volume-counts-it)).** A name is held to the target's byte limit only where a volume written to counts in bytes, and to 255 UTF-16 units where an exFAT or NTFS volume on Linux counts in units.

## Alternatives considered

- **Refuse such names on every platform.** Rejected. They are legal on POSIX, and a Linux snapshot restored to Linux must get its own names back.
- **Judge in the planner only, and leave the executor as it was.** Rejected. A plan is the operator's to approve, and a restore run without one, or past one, would still write `notes.` over `notes` on Windows.
- **Read the rules from the running platform.** Rejected, as for case sensitivity. A plan for another target could not be made, and the tests could judge only the host they ran on.

## Amendment 1 (2026-10) — a name longer than a Linux target holds

Windows counts a name in UTF-16 units, and Linux in bytes. A name in UTF-8 is never fewer bytes than units, and a character outside ASCII is two to four bytes, so a name Windows holds can be one Linux does not. Eighty-six three-byte characters are 86 units and 258 bytes. A snapshot of Windows names restored to Linux met that at execution: the platform refused the name, and the executor failed the file, named, with the platform's "too long". The plan, which promises to name before any byte moves each name the target cannot make, said nothing.

**Decision.**

- **The target profile gains `MaxNameBytes`:** the most bytes the target holds in one name, counted in UTF-8, or null where that is not known. Like the profile's other facts it is stated, so a plan for such a target can be made, and tested, anywhere.
- **The local profile states 255 on Linux,** the limit of the filesystems Linux commonly creates. On macOS it states nothing. A macOS volume's limit is not one this code can state for every volume, so a name there is not judged by one, rather than by a guess. On Windows the limit stays as §1 judges it, in UTF-16 units.

  > **2026-12 ([Amendment 13](#amendment-13-2026-12--macoss-volumes-hold-a-name-to-255-utf-16-units)).** The guess has been replaced by a measurement: on macOS the profile states 255 UTF-16 units, the limit the platform's own volume was found to hold.
- **The plan judges each item's own name by it,** after the rule every target shares and Windows' rules. A name over it is a conflict whose reason gives the limit and the name's length. As §3 has it, the conflict is the operator's call, and the plan drops and renames nothing.
- **Execution is unchanged.** Linux refuses such a name itself, and the executor fails that file alone, named, while the rest restores.

**Built:** `Restore/RestorePlan`; `Repository.Tests/RestorePlanTests`:

- against a target that holds 255 bytes, a name of 86 three-byte characters is a conflict, and its reason gives 255 bytes and 258;
- one of 85 such characters, and one of 255 ASCII characters, is not;
- a target with no stated limit, or one that names by Windows' rules, judges none of them by bytes;
- the local profile states 255 on Linux and nothing elsewhere.

`Repository.Tests/RestoreLongNameTests`, on Linux: such a file is named in the plan. The run then fails it alone, restores the file beside it and leaves no spool.

**Not done.** A name on a volume mounted on Linux that holds fewer bytes, or more, is judged by Linux's common limit, since the profile states the platform's and not the volume's (the third bullet of "What this does not do"). The whole path is still not judged against the platform's path limit.

> **Built 2026-12 ([Amendment 10](#amendment-10-2026-12--a-path-is-judged-where-it-lands)).** It is now, on Linux and macOS, where the run lands is known.

## Amendment 2 (2026-10) — a collision is named only where the target takes the two names for one

The plan named two paths as colliding on any case-insensitive target where they matched once each was turned to its composed Unicode form and lower-cased. That is the catalogue's fold ([ADR-0026](0026-phase-1-capture-shapes.md) §8). It is right for macOS, whose volumes take a name's composed and decomposed forms for one name. It is wrong for Windows:

- **NTFS compares names by case alone.** It keeps `café` with its accent composed into the letter apart from `café` with the accent a mark of its own after the `e`. A snapshot holding both, restored to Windows, planned with both named as a collision, a decision put to the operator that did not exist. The run then restored both, as they were.
- **A case-sensitive volume on macOS still takes the two forms for one.** No target could say so: a target stated case-sensitive was not judged at all.

**Decision.**

- **The target profile gains `NormalisationInsensitive`:** whether the target takes two names that differ only in their Unicode normalisation for one. Like `CaseSensitive` it is stated, so a plan for any target can be made, and tested, anywhere. The local profile states it on macOS.
- **The plan folds a path only as the target does.** Case is folded where the target is case-insensitive, compared as the executor compares paths there, by ordinal comparison ignoring case. Normalisation is folded, to the composed form, only where the target ignores it. A case-sensitive target that ignores normalisation is judged by normalisation alone.
- **The reason no longer says case alone.** Each item names the others it would land on, "which it takes for the same name".
- **Execution is unchanged.** On Windows and Linux both forms of a name land, each with its own content.

  > **2026-10 ([Amendment 3](#amendment-3-2026-10--a-run-never-moves-aside-what-it-restored-itself)).** Execution changes where a volume takes two of the snapshot's names for one: the second fails naming the first, which keeps what it landed.

**Built:** `Restore/RestorePlan`; `Repository.Tests/RestorePlanTests`:

- of a composed and a decomposed `café.txt` and of `Notes.txt` and `notes.txt`, a target that folds case alone, as Windows does, names only the case pair; one that folds both, as macOS does, names all four; a case-sensitive one that folds normalisation names only the two forms; Linux's names none;
- the local profile states it on macOS alone, and the volume the tests write on agrees: a name written composed is found decomposed on macOS and on no other platform;
- on Windows and Linux a run restores both forms of the name, each with its own content, and displaces nothing.

**Not done.** The flag follows the platform, as the others do, so a folder Linux makes case-insensitive, or a volume of another platform's kind mounted there, is judged as Linux (the third bullet of "What this does not do"). A volume that stores a name in another form than it was given, as HFS+ stores one decomposed, is not judged.

> **2026-10 ([Amendment 3](#amendment-3-2026-10--a-run-never-moves-aside-what-it-restored-itself)).** A run on such a volume no longer moves aside a file it restored itself: the second of the two names fails, naming the first. The plan still judges by the platform.

> **2026-11: the flag is now read from the volume, where it says ([Amendment 5](#amendment-5-2026-11--the-plan-reads-how-the-volume-it-writes-to-takes-names)).**

## Amendment 3 (2026-10) — a run never moves aside what it restored itself

Amendment 2 judges a collision by how the target folds names, and the target says what its platform does. A volume can fold where its platform does not: a FAT or exFAT drive or a share mounted on Linux, or a folder Linux makes case-insensitive. Where the plan does name a collision, the run still goes ahead, since conflicts are the operator's call ([architecture 08 §2](../architecture/08-restore-and-recovery.md#2-restore-planning)). Either way, two of the snapshot's names land on one file. The second found the first standing there, and met it with the policy for somebody else's file:

- **Under preserve, the default,** it moved the first into the run's displaced store and landed in its place. The receipt said both were restored, and one was not where it said.
- **Under overwrite,** it replaced the first, whose content was then nowhere.
- **Under fail,** it failed, saying a file was already there, without saying the file was the run's own.

**Decision.**

- **The run keeps each name it lands.** It keeps it by what a volume that folds names would take it for: its composed form, compared without case. `Domain/NamesLanded` holds them.

  > **2026-11 ([Amendment 7](#amendment-7-2026-11--a-name-and-the-name-with-a-trailing-period-are-taken-for-one-where-the-volume-takes-them-so)).** And with each component's trailing periods taken off, as a FAT or exFAT drive takes them off.
- **The second of two names the volume takes for one fails, naming the first.** This applies to a file, or a link, whose destination is occupied, where a name the run landed folds onto it and its folder lists no entry under its own name. The volume took the two names for one, and what stands there is the run's own. The item fails with "the target takes this name and X for one, and this run restored X there". No policy moves the first aside, replaces it or fails over it unnamed, and the first keeps what it landed. The run is not reported complete.

  > **2026-12 ([ADR-0026 §4](0026-phase-1-capture-shapes.md#amendment-2026-12-the-recovery-tool-makes-a-fifo-again), amended).** And to a FIFO the target makes. Under replace, one had removed the file the run had restored at the name it took for its own.
- **The listing decides, not the fold.** On a volume that keeps the two names apart, a file of somebody else's under the second name is listed under it, and the policy meets it as before.

  > **2026-11 ([Amendment 8](#amendment-8-2026-11--a-file-in-a-folder-the-volume-takes-for-one-is-judged-as-two-names-are)).** The listing is asked of every name the path gives on the way to the destination, each folder's as well as the file's own.
- **Under rename the second lands beside the first,** as beside anyone's file, and both are kept.
- **The plan is unchanged.** It still judges by what the platform does.

**Built:** `Domain/NamesLanded`, `Restore/RestoreExecutor`:

> **2026-10 ([Amendment 4](#amendment-4-2026-10--the-recovery-tool-never-replaces-what-it-restored-itself)).** `NamesLanded` moved, unchanged, from the restore project into Domain, and its tests with it, so the recovery tool holds names by the same rule. It gained `TakenForOneAt`, which asks the disk the two questions the executor had asked itself.

- `Domain.Tests/NamesLandedTests`:
  - an occupied destination that a landed name folds onto, by case or by normalisation, and whose name its folder does not list, is taken for that name;
  - one listed under its own name, one unoccupied, and one no landed name folds onto are taken for nothing, and the last two ask for no listing;
  - a name is not taken for itself, the first name landed for a fold is the one named, and a name that is not well-formed Unicode is folded by case alone.
- `Repository.Tests/RestorePlanTests`: a snapshot holding `Notes.txt` and `notes.txt`, and a composed and a decomposed `café.txt`, is restored under preserve, overwrite and fail, and judged by the volume the test writes to.
  - Where the volume takes a pair for one, one lands with its own content, the other fails naming it, nothing is displaced, and the run fails. Windows' and macOS's volumes take the case pair for one; macOS's takes the other pair too.
  - Where the volume keeps them apart, as Linux's does, both land.
  - Under rename each lands with its own content.

**Not done.**

- **The plan does not judge the volume.** A collision a volume makes where its platform does not is still not named before the run; the run names it, item by item. Reading a volume's naming rules without writing to it, which a plan must not do, is the next record's.

  > **2026-11: taken up by [Amendment 5](#amendment-5-2026-11--the-plan-reads-how-the-volume-it-writes-to-takes-names).**
- **The recovery tool** replaces whatever stands at a name. On such a volume, the second of two names it takes for one replaces the first.

  > **2026-10: taken up by [Amendment 4](#amendment-4-2026-10--the-recovery-tool-never-replaces-what-it-restored-itself).**
- **A volume that stores a name in another form than it was given,** as HFS+ stores one decomposed, lists the landed name in the form the second asks for, and is not judged.

## Amendment 4 (2026-10) — the recovery tool never replaces what it restored itself

Amendment 3 left the recovery tool as it was. It clears whatever stands at a file's or a link's name before it writes there, as a rename replaces what it lands on. On an output whose volume takes two of a snapshot's names for one, the second of the two replaced the first. The report then counted both restored, though one name held the other's content.

**Decision.**

- **One rule for both writers.** `NamesLanded` moves, unchanged, from the restore project into Domain. The recovery tool may not reference the restore project, and a naming rule kept in two places drifts ([ADR-0152](0152-the-recovery-tool-keeps-every-path-inside-its-output-by-the-executors-rule.md)). It gains `TakenForOneAt`, which asks the disk the two questions the executor had asked itself: whether anything stands at the destination, and whether its folder lists an entry under its own name.
- **The tool keeps each name it writes** a file, a link or a hard link's later name under.
- **The second of two names the output takes for one is refused, naming the first.** Before writing a file or a link, the tool asks whether the destination is taken for a name it wrote. Where it is, the entry is refused with a note, "the output takes this name and X for one, and the tool restored X there", and counted failed. The first keeps what the tool wrote.

  > **2026-12 ([ADR-0026 §4](0026-phase-1-capture-shapes.md#amendment-2026-12-the-recovery-tool-makes-a-fifo-again), amended).** And before making a FIFO, which the tool now makes again; it keeps the FIFO's name as it keeps a file's.
- **The executor asks through the same call,** and behaves as Amendment 3 has it.

**Built:** `Domain/NamesLanded`, `Recovery/RecoverySession`, `Restore/RestoreExecutor`:

- `Domain.Tests/NamesLandedTests` — the decision's cases, moved from the restore project's tests. On disk: where the volume finds the landed file under the other name, the destination is taken for it. Where it does not, nothing standing there, and somebody else's file listed under its own name, are each taken for nothing.
- `Repository.Tests/RecoveryNamesTests` — the recovery tool restores `Notes.txt` and `notes.txt`, and a composed and a decomposed `café.txt`, judged by the volume the test writes to. Where the volume takes a pair for one, one keeps its content and the other is refused naming it. Where it keeps them apart, as Linux's does, both are restored.

**Not done.** The plan still judges by the platform, and a volume that stores a name in another form than it was given is still not judged (Amendment 3's "Not done").

> **2026-11: the plan is taken up by [Amendment 5](#amendment-5-2026-11--the-plan-reads-how-the-volume-it-writes-to-takes-names).**

## Amendment 5 (2026-11) — the plan reads how the volume it writes to takes names

Amendments 2 to 4 judged a collision in the plan by what the target's platform does, and left the volume to the run. A volume can take names otherwise than its platform's commonly do:

- **On Linux,** a FAT or exFAT drive, or a share served over SMB or CIFS, folds case. A folder Linux casefolds folds case and the two forms of a name both.
- **On Windows,** a folder made case-sensitive keeps apart what Windows' volumes fold.
- **On macOS,** a volume made case-sensitive keeps case apart, though it still folds the two forms.

On such a volume the plan named a collision that would not happen, or missed one that would. The run met the volume truthfully, item by item, but only after the plan was approved.

**Decision.**

- **`Domain/VolumeNaming` reads how the volume a folder lies on takes names, without writing to it,** since a plan writes nothing:
  - macOS answers whether the volume distinguishes case (`pathconf`), and its volumes take the two forms of a name for one.
  - Windows answers whether the folder distinguishes case, a flag a folder made inside one inherits, and its volumes keep the two forms apart.
  - Linux answers what kind of filesystem the folder is on (`statfs`), and whether the folder is casefolded (`FS_IOC_GETFLAGS`).

  A folder not yet made is judged by the nearest one that is, which is where it would be made. A file in the way, or a platform that does not say, gives no answer.
- **The target is taken as the volumes of every folder a restore writes to take names.** It is case-sensitive only where every one is, and takes the two forms for one where any does. A volume that gives no answer is taken to name as the platform does.
- **Each plan made for a run reads them:** the command line's and the service's, for a run into a folder or to the original location. The plan is made again only where the volumes take names otherwise than the platform.
- **The run is unchanged.** It never reports the plan's conflicts, and it meets what the volume does item by item (Amendments 3 and 4).

**Built:** `Domain/VolumeNaming`, `Restore/RestorePlan`, `Cli/OperationGateway`, `Agent/ServiceCommandHandler`:

- `Domain.Tests/VolumeNamingTests`:
  - the volume the tests write on is judged as it behaves, on every platform CI runs;
  - a folder not yet made is judged by its nearest, and nothing is made;
  - a folder below a file is not judged;
  - Linux's kinds of filesystem, and the casefold flag, take names as stated;
  - a flow's own word answers in place of the platform.
- `Repository.Tests/RestorePlanTests` — plans for stated targets, written to folders whose volumes the flow states: a FAT drive on Linux folds case; a case-sensitive folder on Windows keeps it; a casefolded folder folds both; two volumes fold what either folds; and a volume that says nothing, or no folder at all, leaves the target as stated.
- `Cli.Tests/RestorePlanCommandTests`, `Hosts.Tests/RestoreHonestyServiceTests` — on Linux, whose own volume holds both names to back up, a plan to a folder whose volume folds case names the collision through the command line and through the service, and without that, names none.

**Not done.**

- **A share is judged by its protocol,** not by the server's own rule. A share whose server keeps case apart is judged as folding it.
- **NTFS mounted on Linux** is judged as keeping case apart, as Linux's drivers mount it by default.
- **A volume that is neither APFS nor HFS+ on macOS** is judged as taking the two forms for one, as macOS's own volumes do.
- **A volume that stores a name in another form than it was given,** as HFS+ stores one decomposed, is still not judged.
- **Windows' naming rules and a name's byte limit** still follow the platform.

  > **2026-11: Windows' rules are taken up by [Amendment 6](#amendment-6-2026-11--a-fat-or-exfat-drive-names-by-windows-rules-wherever-it-is-mounted)** for a FAT or exFAT drive. A name's byte limit still follows the platform.

  > **2026-11: a name's byte limit is taken up by [Amendment 9](#amendment-9-2026-11--a-names-length-is-judged-as-the-volume-counts-it).**

## Amendment 6 (2026-11) — a FAT or exFAT drive names by Windows' rules wherever it is mounted

Amendment 5 left Windows' naming rules with the platform. A FAT or exFAT drive is made by those rules, and Linux's drivers for the two hold to most of them:

- they refuse the characters Windows refuses, `< > " | ? *` and the control characters;
- they strip a trailing period, so `notes.` lands on `notes`;
- they hold no name longer than 255 UTF-16 units.

Some of the rest they write, such as a device's name, and the drive then holds a file Windows will not open by its name. A plan for a restore to such a drive on Linux judged by Linux's rules and named none of these. The run met each only after the plan was approved.

**Decision.**

- **`Domain/VolumeNaming` also says whether a volume names files by Windows' rules.**
  - Windows' volumes do.
  - On Linux, a FAT or exFAT drive does.
  - A share served over SMB or CIFS does not. By default Linux's client maps the characters Windows refuses to ones the server takes, so a name lands there as written and reads back so.
  - macOS's volumes are taken not to.
- **The target names files by Windows' rules where any volume a restore writes to does,** or where its platform does, since Windows holds a name to them on every volume. The plan judges each name written there by `RestorePaths.IsWindowsName`, the rule a restore on Windows holds to. It names what that rule refuses or alters as a conflict, saying that the target names files by Windows' rules.
- **The plan is made again where this differs from the platform,** as for case and normalisation, by the command line and by the service.
- **The run is unchanged.** On Linux, the drive refuses at the write what its driver refuses, and the item fails, named.

**Built:** `Domain/VolumeNaming`, `Restore/RestorePlan`:

- `Domain.Tests/VolumeNamingTests`:
  - the volume the tests write on names files by Windows' rules exactly where it strips a trailing period, which only Windows' own does;
  - on Linux, FAT and exFAT name by them, and a share does not.
- `Repository.Tests/RestorePlanTests` — plans for a stated POSIX target, written to folders whose volumes the flow states:
  - a FAT drive names a device's name, a trailing period and a refused character, and an ext4 volume names none;
  - written to both, the plan names them;
  - a target that already names by Windows' rules keeps them on any volume;
  - a volume that says nothing leaves the target as stated.
- `Cli.Tests/RestorePlanCommandTests`, `Hosts.Tests/RestoreHonestyServiceTests` — on Linux and macOS, whose own volumes hold such a name to back up. A plan to a folder on a volume that names by Windows' rules names it, through the command line and through the service. Without that volume, the plan names none.

**Not done.**

- **A name the drive strips onto another the snapshot holds.** Where a snapshot holds `notes.` and `notes`, a run to a FAT drive on Linux still takes the second to land for a file that stood there. The run's rule for two names taken for one (Amendment 3) folds case and the two forms, not a trailing period.

  > **2026-11: taken up by [Amendment 7](#amendment-7-2026-11--a-name-and-the-name-with-a-trailing-period-are-taken-for-one-where-the-volume-takes-them-so).**
- **A name's byte limit** still follows the platform. exFAT on Linux holds a name of 255 UTF-16 units whatever its bytes, and the plan still names one longer than 255 bytes.

  > **2026-11: taken up by [Amendment 9](#amendment-9-2026-11--a-names-length-is-judged-as-the-volume-counts-it).**
- **macOS's FAT, exFAT and SMB volumes** are taken not to name by Windows' rules.
- **NTFS mounted on Linux** is taken not to, as Linux's drivers write there names Windows refuses.

## Amendment 7 (2026-11) — a name and the name with a trailing period are taken for one where the volume takes them so

A FAT or exFAT drive strips a trailing period from a name, so `notes.` lands on `notes` ([Amendment 6](#amendment-6-2026-11--a-fat-or-exfat-drive-names-by-windows-rules-wherever-it-is-mounted)). A run keeps each name it lands by what a volume that folds names would take it for, and that was the name's composed form compared without case (Amendment 3). `notes.` and `notes` did not fold together.

So where a snapshot holds both, a run to such a drive landed `notes` first, since it sorts first. `notes.` then found `notes` standing where it lands, and the folder listed no entry under `notes.`, but no landed name folded onto it. The run met the run's own file as somebody else's:

- **Under preserve, the default,** it moved `notes` into the displaced store and wrote `notes.` there. The receipt said both were restored.
- **Under overwrite,** it replaced `notes`, whose content was then nowhere.
- **Under fail,** it failed without saying the file was the run's own.

**Decision.**

- **A name is also kept with each component's trailing periods taken off,** as such a drive takes them off: `notes.` and `notes..` fold onto `notes`, and `names./notes` onto `names/notes`. A period within a name or before it stays, and so does a trailing space, which such a drive refuses or keeps.
- **The listing still decides.** On a volume that keeps the two names apart, as Linux's own volumes do, nothing stands at the second, or what stands there is listed under its own name. The policy meets it as before.
- **The rule is one,** in `Domain/NamesLanded`, so the recovery tool refuses the second alike (Amendment 4).

**Built:** `Domain/NamesLanded`:

- `Domain.Tests/NamesLandedTests`:
  - an occupied destination that a landed name differs from only by a component's trailing periods, a file's or a folder's, either way round, and whose name its folder does not list, is taken for that name;
  - one listed under its own name is an entry of its own;
  - a period within a name or before it, or a trailing space, is not folded away, and no listing is asked.

No FAT drive is mounted where CI runs, and Windows refuses such a name before it is written. So no test lands the two names on a volume that takes them for one. The fold is tested, and the executor and the recovery tool ask it as before (Amendments 3 and 4).

**Not done.**

- **Two folders the volume takes for one.** A file landing in the second is listed under its own name inside the first, so it is met as somebody else's. This is so whether the volume takes the two folders for one by case, by normalisation or by a trailing period.

  > **2026-11: taken up by [Amendment 8](#amendment-8-2026-11--a-file-in-a-folder-the-volume-takes-for-one-is-judged-as-two-names-are).**

## Amendment 8 (2026-11) — a file in a folder the volume takes for one is judged as two names are

Amendments 3, 4 and 7 asked one listing: whether the destination's folder lists an entry under the destination's own name. A volume can also take two of a snapshot's folders for one, as `Docs` and `docs` on a volume that folds case, which Windows' and macOS's do. The run makes `Docs` and lands `Docs/a.txt`. `docs/a.txt` then finds that file standing where it lands, in the folder the volume took `docs` for. That folder lists `a.txt` under its own name, so the run met its own file as somebody else's:

- **Under preserve, the default,** it moved `Docs/a.txt` into the displaced store, and the receipt said both were restored.
- **Under overwrite,** it replaced it.
- **Under fail,** it failed without saying the file was the run's own.

The recovery tool replaced it. The same held for two folders that differ only in normalisation, or by a trailing period.

**Decision.**

- **The listing is asked of every name the path gives on the way to the destination,** each folder's as well as the file's own. Where any is not listed in its folder as written, the volume took that name for another, and what stands there is the run's own. The second fails naming the first, and the recovery tool refuses it alike.
- **No folder above those the path names is asked.** Where a restore writes is the operator's to name, and a volume that folds case may list it otherwise than the operator spelled it.
- **A folder that cannot be listed is taken to list the name,** as before, so what stands there is met as it was.
- **The rule is one,** `NamesLanded.ListedAsWritten`, which the executor and the recovery tool ask through `TakenForOneAt`.

**Built:** `Domain/NamesLanded`:

- `Domain.Tests/NamesLandedTests`:
  - every name the path gives is asked, and no folder above them;
  - a folder listed under another name is not listed as written, and neither is a file's own name that its folder does not list;
  - each name listed is, and a folder that cannot be listed is taken to list it;
  - on disk, where the volume folds case, a file landing in a folder it takes for one that a landed name lies in is taken for that name. Elsewhere nothing stands there, or a file in a folder of its own is somebody else's.
- `Repository.Tests/RestorePlanTests` — the snapshot restored under preserve, overwrite and fail also holds `Docs/a.txt` and `docs/a.txt`.
  - Where the volume folds case, one lands with its own content, the other fails naming it, and nothing is displaced.
  - Where it keeps case apart, both land.
  - Under rename each lands with its own content.
- `Repository.Tests/RecoveryNamesTests` — the recovery tool refuses the second alike, naming the first, which keeps its content.

The folder pair is taken for one only where CI's Windows and macOS legs run; Linux's volume keeps the two folders apart.

**Not done.** Amendment 3's last item stands: a volume that stores a name in another form than it was given, as HFS+ stores one decomposed, is not judged.

## Amendment 9 (2026-11) — a name's length is judged as the volume counts it

Amendment 1 holds a name to the bytes a target holds, 255 for the local profile on Linux, and Amendments 5 and 6 left that limit with the platform. Not every volume on Linux counts a name in bytes:

- an exFAT volume holds a name of 255 UTF-16 units whatever its bytes;
- so does an NTFS volume, under Linux's in-kernel drivers;
- FAT's driver holds a name to 255 bytes as well as to 255 units, and Linux's other filesystems hold one to 255 bytes alone.

So a plan for a restore to an exFAT or NTFS volume on Linux named as too long a name of 200 three-byte characters, 600 bytes and 200 units, which the volume holds. And on NTFS, which Linux's drivers name by Linux's rules rather than Windows', nothing held a name to 255 units.

**Decision.**

- **`Domain/VolumeNaming` also says whether a volume counts a name in UTF-16 units.**
  - Windows' volumes do.
  - On Linux, exFAT and NTFS do.
  - An NTFS volume on Linux is said to keep case apart, as its drivers mount it by default. It is also said not to name by Windows' rules, since they write names Windows refuses.
- **The target holds a name to its byte limit only where some volume written to counts in bytes,** and to 255 units where some volume counts in units, so a name must fit every volume it may be written to. A volume that says nothing counts as the target states.
- **Where Windows' rules are in force, they hold a name to 255 units already,** and no unit limit is added. A plan to Windows' own volume is made once, as before.
- **The plan names a name longer in units than the target holds,** saying so in units, as it says a byte limit in bytes.
- **The run is unchanged.**

**Built:** `Domain/VolumeNaming`, `Restore/RestorePlan`:

- `Domain.Tests/VolumeNamingTests`:
  - the volume the tests write on counts in units exactly where it holds a name of 200 three-byte characters: Windows' does, and Linux's own does not. macOS's limit is not judged;
  - on Linux, exFAT and NTFS count in units, and FAT does not;
  - NTFS keeps case apart and does not name by Windows' rules.
- `Repository.Tests/RestorePlanTests` — a stated Linux target written to folders whose volumes the flow states:
  - on ext4, a name of 600 bytes and one of 256 ASCII characters are both too long, in bytes;
  - on NTFS only the latter is, in units;
  - written to both volumes, both names are too long;
  - a volume that says nothing leaves the target's own limits;
  - a target that names by Windows' rules, written to Windows' own volume, is unchanged, and its plan is made once;
  - `NamesAs` tells either limit apart.

No test goes through the command line or the service. A name longer than 255 bytes cannot be captured from Linux's own volume, and Windows holds no name to a byte limit. The plan sites plan again on `NamesAs`, as for Amendments 5 and 6.

**Not done.**

- **A share** still counts as the platform states, since its client's limit depends on the server.
- **An NTFS volume under a userspace driver** says nothing, since such a driver hides the filesystem beneath it, so it is judged as the platform.
- **macOS's limit** is still not stated.

> **Built 2026-12 for macOS's limit ([Amendment 13](#amendment-13-2026-12--macoss-volumes-hold-a-name-to-255-utf-16-units)).** It is stated now: 255 UTF-16 units, as the name is given. A share and an NTFS volume under a userspace driver are still judged as the platform.

## Amendment 10 (2026-12) — a path is judged where it lands

**Requirements:** FR-RST-003 (amended: the plan names each item whose whole path where the run lands would pass the longest path the platform opens)

### Context

The plan held an item's own path, as the snapshot names it, to the target's `MaxPathBytes`, and the local profile stated no such limit. So nothing was judged, and the path that matters was never the snapshot's own. A run writes each item under the output it was given, under its own quarantine folder there unless it lands in place, and a file first under a spool name beside it ([ADR-0173](0173-a-files-spool-is-named-within-any-limit-its-own-name-meets.md)).

Linux opens a path of at most 4 095 bytes and macOS one of at most 1 023, each counting a terminating zero within 4 096 and 1 024. Past that, the system refuses the open as too long. A deep tree restored under a deep folder, which on macOS need not be very deep, failed file by file as the run reached each one, after a plan that had said nothing.

### Decision

**1. The local profile states the platform's limit.** It states 4 095 bytes on Linux and 1 023 on macOS, counted in UTF-8 (`Restore/RestorePathLengths`). The figure is held to the platform itself: a test writes a file at a path of exactly that many bytes, through no link, and one a byte longer is refused as too long.

The two count a path through a link differently, and the plan counts as each does (`RestorePathLengths.CountsThroughLinks`):
- **macOS** joins a link's target to the rest of the path within the one limit, so it counts the path with each link followed. Its temporary folder lies under `/var`, a link to `/private/var`, eight bytes longer. The first CI run of this amendment found a path of exactly 1 023 bytes as written refused there for that reason.
- **Linux** counts the path as it is written, and follows a link without adding it to that count.

A test holds each: a path fifty bytes short of the limit as written, through a link to a folder a hundred bytes longer, is refused on macOS and opens on Linux.

Windows states none. It opens a path of up to 32 767 UTF-16 units through the long-path form .NET uses, past anything a restore there is likely to meet.

**2. Once the plan knows where the run lands, each item is held by its whole path there.** That is the folder the run writes to, then the item's path below it:
- in place, the output;
- quarantined, the output, the quarantine folder and the run's id, whose length is fixed at sixteen characters (`RestoreExecutionOptions.RunIdLength`), so the plan counts it before the run has one;
- on a resume, the folder of the run it continues.

A file is held to the longer of its own path and its spool's, since the run writes it first under the spool. A folder and a link are held to their own.

**3. Each item past the limit is a conflict.** The conflict names the item as the plan does and says the bytes it would be written under and the limit, before any byte moves. An item whose own path in the snapshot is already past the limit is the plan's existing conflict and is not named twice.

The service's plan and the command line's own plan both report it, through the conflict list a client already reads.

**4. The run is unchanged.** It still writes each item, and the system still refuses one past its limit as it reaches it. The plan says so first.

### Consequences

- A restore planned into a deep folder says, before anything moves, which files would not fit there, and how many bytes past the limit they would be.
- The run's id has one length, made in one place, and the plan relies on it.

### What this does not do

- **Judge the paths a run makes beside the output.** A file moved aside lands under the output's `.fbp-displaced` folder and the run's id, and a copy kept beside one already there takes a longer name. Neither is judged.

  > **Built 2026-12 ([Amendment 11](#amendment-11-2026-12--the-paths-a-run-makes-beside-the-output-are-judged)).** Both are judged now, for each item that has something in its way where the run lands.

- **Judge a path on Windows.**
- **Judge a volume mounted on Linux or macOS that opens less.** The limit is the platform's, as a name's is.
- **Settle the last byte through a link on macOS.** The plan counts a path there with its links followed against 1 023 bytes; whether the system gives one byte less once a link is followed is not held, and a path that close is judged as fitting.

**Built:** `Restore/RestorePathLengths`, `Restore/RestorePlan` (the local profile's limit), `Restore/RestoreExecutor` (`RestoreExecutionOptions.NewRunId` and `RunIdLength`), `Agent/ServiceCommandHandler` and `Cli/OperationGateway`:
- `Repository.Tests/RestorePathLengthTests`:
  - on Linux and macOS, the limit stated is the longest path the platform opens: a file is written at exactly that many bytes through no link, and one a byte longer is refused as too long;
  - a path short of the limit as written but past it with a link followed is refused on macOS and opens on Linux, and an output reached through a link is counted so;
  - on Windows none is stated;
  - a file past the limit where it lands, in place, is a conflict naming its bytes and the limit;
  - a file is judged by its spool where that is the longer, and a folder or a link by its own path;
  - a quarantined run counts its own folder, and a resume the folder of the run it continues;
  - an item already past the limit by its own path is not named twice, and a slice's label is part of the path named;
  - no limit judges nothing;
  - a run's id is as long as the judgement counts it.
- `Hosts.Tests/RestoreHonestyServiceTests` and `Cli.Tests/RestorePlanCommandTests`: on Linux and macOS, a plan through the service and one made by the command line into a folder twenty bytes short of the limit name the files beneath it, and a shallow folder names nothing for its length.

## Amendment 11 (2026-12) — the paths a run makes beside the output are judged

**Requirements:** FR-RST-003 (amended: the plan names an item whose file in the way would be moved aside, or whose copy kept beside it would be written, past the longest path the platform opens)

### Context

[Amendment 10](#amendment-10-2026-12--a-path-is-judged-where-it-lands) judges the path each item is written under where it lands, and its spool's. It left out two paths a run writes when something already stands where an item lands:
- **Preserve, the default,** moves what stands there aside to `<output>/.fbp-displaced/<run id>/<item path>`. That is thirty-two bytes deeper than the item.
- **Rename** keeps it, and writes the restored copy beside it as `<stem> (restored yyyy-mm-dd)<ext>`. That name is twenty-two bytes longer.

A plan into a deep folder said nothing of either. The run then failed the item when it reached the move or the write.

### Decision

**1. The plan looks where the run would land each item.** It looks the way the space measure does ([ADR-0120](0120-a-resume-is-planned.md)):
- in place, under the output;
- on a resume, where the earlier run landed;
- in a fresh quarantined run, nowhere, since nothing stands in the run's own new folder.

A file meets only a file in its way, as the executor treats it. A link meets a folder too.

**2. What the policy then writes is judged.**
- **Preserve:** the path what stands there is moved aside to.
- **Rename:** the path the copy is written under, by the name the executor would give it. Its stem is cut to the target's longest name as the executor cuts it ([ADR-0173 Amendment 2](0173-a-files-spool-is-named-within-any-limit-its-own-name-meets.md)).
- **Replace and fail:** nothing else is written, so nothing more is judged.

**3. One conflict per item.** An item past the limit where it lands is named for that alone, as before. Otherwise an item whose aside or beside path is past the limit is named for it. The conflict says which path and how many bytes:
- "The file already where it lands would be moved aside under a path of N bytes …"
- "Kept beside what already stands where it lands, it would be written under a path of N bytes …"

The judgement takes the run's policy and the target profile in place of the bare limit, so the service's plan and the command line's pass both. The displaced store's name is one constant, `RestoreExecutionOptions.DefaultDisplacedDirectory`, so the plan counts the folder the run uses.

### Consequences

A plan in place, or on a resume, under preserve or rename, looks once at each file's and link's destination. The space measure already does.

### What this does not do

- **A copy's later names.** Where its dated name is already taken, the run gives it `-2` and on to `-100`, two to four bytes longer. Only the first name is judged.

  > **Built 2026-12 ([Amendment 12](#amendment-12-2026-12--a-copy-kept-beside-is-judged-by-the-name-the-run-takes)).** The plan judges the name the run would take: the dated one, or the first free one after it.
- **A folder's second path.** The run moves nothing aside for a folder it makes, so a folder has none to judge.

**Built:** `Restore/RestorePathLengths`, `Restore/RestoreExecutor` (`DefaultDisplacedDirectory`; `BesideName` internal), `Agent/ServiceCommandHandler` and `Cli/OperationGateway`:
- `Repository.Tests/RestorePathLengthTests`:
  - in place, a file already where one lands is judged aside under preserve and beside under rename, fitting at the limit and named a byte under it;
  - under replace or fail nothing more is judged;
  - an item past the limit where it lands is named for that once;
  - a copy kept beside is judged by its name with the stem cut to the target's longest name;
  - a link where a folder stands is judged where the folder goes, and a file there is not;
  - on a resume, what stands where the earlier run landed is judged, not what stands in the output.
- `Hosts.Tests/RestoreHonestyServiceTests` and `Cli.Tests/RestorePlanCommandTests`, on Linux and macOS: a plan in place into a folder forty-five bytes short of the limit names the file in the way that would be moved aside past it, and with rename names nothing for its length.

Six mutants were killed: the run's id left out of the aside path, the copy's stem not cut, an item judged with nothing in its way, a folder in a file's way taken as moved aside, the output looked in on a resume, and replace judged as preserve.

## Amendment 12 (2026-12) — a copy kept beside is judged by the name the run takes

**Requirements:** FR-RST-003 (amended: a copy kept beside a file is judged under the name the run would give it, the first free of its dated name and those after it)

### Context

[Amendment 11](#amendment-11-2026-12--the-paths-a-run-makes-beside-the-output-are-judged) judged the path of a copy kept beside a file under its dated name. Where that name is already taken, by a copy an earlier run kept the same day, the run gives the copy `-2`, and on to `-100`, two to four bytes longer. The amendment recorded those later names as not judged. A copy whose dated name fit by a byte could therefore be refused by the system mid-run, under a name the plan never looked at.

### Decision

**The plan judges the name the run would take.** One helper, `FreeBesideName`, finds the first of the dated name and `-2` to `-100` that nothing stands at, and both the run and the plan take its answer. They cannot disagree about which name a copy gets. Where every name is taken, the run refuses the copy for that, as before, and the plan names nothing for its length.

### What this does not do

- **Hold the name between the plan and the run.** A copy written beside the file in between takes the name the plan judged, and the run takes the next, as it would have.

**Built:** `Restore/RestoreExecutor` (`FreeBesideName`) and `Restore/RestorePathLengths`:
- `Repository.Tests/RestorePathLengthTests`: a copy whose dated name is taken is judged under `-2`. It is named a byte short of that path's length, and fits at it.

Two mutants were killed: the plan judging the dated name, and the helper taking a name already taken.

## Amendment 13 (2026-12) — macOS's volumes hold a name to 255 UTF-16 units

**Requirements:** FR-RST-003 (amended: on macOS a name is held to 255 UTF-16 units, as it is given, and a copy kept beside a file has its stem cut to a unit limit as to a byte limit)

### Context

[Amendment 1](#amendment-1-2026-10--a-name-longer-than-a-linux-target-holds) stated Linux's limit and left macOS's unstated rather than guess it, and [Amendment 9](#amendment-9-2026-11--a-names-length-is-judged-as-the-volume-counts-it) recorded it still so. A plan there passed every name. One the volume refused failed at run time, item by item, the way a name too long for Linux did before Amendment 1.

The limit was read from the platform, not from its documentation. A test wrote names of every shape into the volume the tests write on, and asked that the plan pass each name the volume held and name each it refused. It was pushed red, and CI's macOS runner answered:

| Name | Bytes | UTF-16 units | Held |
|---|---|---|---|
| 256 one-byte characters | 256 | 256 | no |
| 86 three-byte characters | 258 | 86 | yes |
| 255 three-byte characters | 765 | 255 | yes |
| 256 three-byte characters | 768 | 256 | no |
| 127 four-byte characters | 508 | 254 | yes |
| 128 four-byte characters | 512 | 256 | no |
| 255 composed accents | 510 | 255 | yes |
| 128 decomposed accents | 384 | 256 | no |

So the volume counts UTF-16 units, 255 of them: not bytes, not characters, and not the name decomposed, since 255 composed accents would be 510 units decomposed.

Writing the tests for it found that the executor, cutting the stem of a copy kept beside a file to the limit the target states, read only a byte limit and Windows' rules. A target that stated units alone, as an exFAT or NTFS volume on Linux has since Amendment 9, kept the whole stem, and the volume refused the copy.

### Decision

- **`Domain/VolumeNaming` says a macOS volume counts a name in units,** so a plan written to a folder there holds each name to 255 of them, as it does on Windows' volumes and on an exFAT or NTFS volume on Linux.
- **The local profile states 255 units on macOS,** as it states 255 bytes on Linux, for a target judged where no volume says.
- **The executor cuts a copy's stem to a unit limit too.** A copy kept beside a file keeps as much of its stem as fits within every limit the target states.

### What this does not do

- **Judge a name HFS+ stores decomposed.** HFS+ counts the name it stores, which is the decomposed form, so a composed name that fits as given may not fit there. The runner's volume is APFS; HFS+ is judged as APFS is.
- **Judge a share or a volume of another kind on macOS by its own limit.** Every volume macOS mounts is taken to count units, as its own do.

**Built:** `Domain/VolumeNaming`, `Restore/RestorePlan`, `Restore/RestoreExecutor`:
- `Repository.Tests/RestoreNameLimitTests`, on every platform: the local target, as written to the folder the tests write in, passes each name the volume holds and names each it refuses, for names on both sides of 255 bytes and of 255 units, in one-byte, three-byte and four-byte characters, composed and decomposed. It was red on macOS alone before the change.
- `Repository.Tests/RestoreLongNameTests`: a target that states 255 units and no byte limit cuts a copy's stem by units, which was red on Linux before; the two copy-kept-beside tests that ran only on Linux and Windows run on macOS too.
- `Repository.Tests/RestorePlanTests`: the local profile states 255 units on macOS.
- `Domain.Tests/VolumeNamingTests`: a name of 200 units and 600 bytes is held where a volume says it counts units, macOS's included.

Two mutants of the executor's unit check were killed: dropping it, and passing a name one unit over.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-10 | Accepted | Built in one slice, tests first. A restore plan names every name the target cannot make, by a stated Windows naming rule, and a restore on Windows refuses one rather than writing it under another. No contract or format change. |
| 2026-10 | Amended | Amendment 1: a target that counts a name in bytes states how many it holds, 255 for the local profile on Linux, and the plan names a name longer than that before any byte moves. `Restore/RestorePlan`; `Repository.Tests/RestorePlanTests`; `Repository.Tests/RestoreLongNameTests` |
| 2026-10 | Amended | Amendment 2: the target states whether it takes a name's composed and decomposed forms for one, the local profile on macOS, and the plan names two paths as colliding only where the target folds them together, by case as the executor compares them and by normalisation only where the target ignores it. `Restore/RestorePlan`; `Repository.Tests/RestorePlanTests` |
| 2026-10 | Amended | Amendment 3: a run keeps each name it lands, and where its volume takes two of a snapshot's names for one, the second fails naming the first rather than moving it aside, replacing it or failing over it unnamed; under rename it lands beside. The plan is unchanged. `Domain/NamesLanded`, `Restore/RestoreExecutor`; `Domain.Tests/NamesLandedTests`, `Repository.Tests/RestorePlanTests` |
| 2026-10 | Amended | Amendment 4: `NamesLanded` moved, unchanged, into Domain with a call that asks the disk, and the recovery tool refuses the second of two names its output takes for one, naming the first, rather than replacing it. `Domain/NamesLanded`, `Recovery/RecoverySession`, `Restore/RestoreExecutor`; `Domain.Tests/NamesLandedTests`, `Repository.Tests/RecoveryNamesTests` |
| 2026-11 | Amended | Amendment 5: the plan reads how the volume of each folder a restore writes to takes names, without writing to it, and judges collisions so, case-sensitive only where every volume is and folding the two forms where any does; the run is unchanged. `Domain/VolumeNaming`, `Restore/RestorePlan`, `Cli/OperationGateway`, `Agent/ServiceCommandHandler`; `Domain.Tests/VolumeNamingTests`, `Repository.Tests/RestorePlanTests`, `Cli.Tests/RestorePlanCommandTests`, `Hosts.Tests/RestoreHonestyServiceTests` |
| 2026-11 | Amended | Amendment 6: a volume says whether it names files by Windows' rules, as Windows' volumes do and a FAT or exFAT drive does wherever it is mounted, and the plan judges the names written there by them; a share does not; the run is unchanged. `Domain/VolumeNaming`, `Restore/RestorePlan`; `Domain.Tests/VolumeNamingTests`, `Repository.Tests/RestorePlanTests`, `Cli.Tests/RestorePlanCommandTests`, `Hosts.Tests/RestoreHonestyServiceTests` |
| 2026-11 | Amended | Amendment 7: a run keeps each name it lands with each component's trailing periods taken off too, so on a FAT or exFAT drive the second of a name and the name with a trailing period fails naming the first, and the recovery tool refuses it alike, rather than either taking the run's own file for somebody else's. `Domain/NamesLanded`; `Domain.Tests/NamesLandedTests` |
| 2026-11 | Amended | Amendment 8: the listing is asked of every name the path gives on the way to the destination, each folder's as well as the file's own, so a file landing in a folder the volume takes for one the run landed into fails naming the first, and the recovery tool refuses it alike. `Domain/NamesLanded`; `Domain.Tests/NamesLandedTests`, `Repository.Tests/RestorePlanTests`, `Repository.Tests/RecoveryNamesTests` |
| 2026-11 | Amended | Amendment 9: a volume says whether it counts a name in UTF-16 units, as Windows' volumes and an exFAT or NTFS volume on Linux do, and the plan holds a name to the byte limit only where a volume counts bytes and to 255 units where one counts units outside Windows' rules; the run is unchanged. `Domain/VolumeNaming`, `Restore/RestorePlan`; `Domain.Tests/VolumeNamingTests`, `Repository.Tests/RestorePlanTests` |
| 2026-12 | Amended (as built) | `Domain/NamesLanded` asks whether anything stands at a destination only where the run landed a name the path folds onto, where it asked for every file; what it decides is unchanged. Held by `Domain.Tests/NamesLandedTests`, two of whose three new tests failed before. |
| 2026-12 | Amended | [Amendment 10](#amendment-10-2026-12--a-path-is-judged-where-it-lands): the local profile states the longest path Linux and macOS open, 4 095 and 1 023 bytes, held to each platform by a test; a plan, through the service and from the command line, names each item whose whole path where the run lands, its quarantine folder and a file's spool counted, would pass it; the run is unchanged. `Restore/RestorePathLengths`, `Restore/RestorePlan`, `Agent/ServiceCommandHandler`, `Cli/OperationGateway`; `Repository.Tests/RestorePathLengthTests`, `Hosts.Tests/RestoreHonestyServiceTests`, `Cli.Tests/RestorePlanCommandTests` |
| 2026-12 | Amended | [Amendment 11](#amendment-11-2026-12--the-paths-a-run-makes-beside-the-output-are-judged): the plan looks where the run would land each file and link, and judges the path what stands there is moved aside to under preserve, or its copy written under beside it under rename. `Restore/RestorePathLengths`, `Restore/RestoreExecutor`, `Agent/ServiceCommandHandler`, `Cli/OperationGateway`; `Repository.Tests/RestorePathLengthTests`, `Hosts.Tests/RestoreHonestyServiceTests`, `Cli.Tests/RestorePlanCommandTests` |
| 2026-12 | Amended | [Amendment 12](#amendment-12-2026-12--a-copy-kept-beside-is-judged-by-the-name-the-run-takes): a copy kept beside a file is judged under the name the run would take, the first free of its dated name and those after it. `Restore/RestoreExecutor`, `Restore/RestorePathLengths`; `Repository.Tests/RestorePathLengthTests` |
| 2026-12 | Amended | [Amendment 13](#amendment-13-2026-12--macoss-volumes-hold-a-name-to-255-utf-16-units): macOS's volumes hold a name to 255 UTF-16 units as it is given, read from the platform by a test pushed red first; a macOS volume says it counts units, the local profile states 255 units there, and a copy kept beside a file has its stem cut to a unit limit. `Domain/VolumeNaming`, `Restore/RestorePlan`, `Restore/RestoreExecutor`; `Repository.Tests/RestoreNameLimitTests`, `Repository.Tests/RestoreLongNameTests`, `Repository.Tests/RestorePlanTests`, `Domain.Tests/VolumeNamingTests` |
| 2026-12 | Amended | Amendments 3 and 4 reach a FIFO, which both restores now make again ([ADR-0026 §4](0026-phase-1-capture-shapes.md#amendment-2026-12-the-recovery-tool-makes-a-fifo-again), amended): neither makes one over a name the volume takes for a file the run restored, and the tool keeps a FIFO's name as a file's (`Restore/RestoreExecutor`, `Recovery/RecoverySession`, `Repository.Tests/RecoveryFifoTests`, `Repository.Tests/RestoreFifoTests`). |
