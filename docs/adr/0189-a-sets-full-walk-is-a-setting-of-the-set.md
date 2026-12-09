# ADR-0189 — A set's full walk is a setting of the set

**Status:** Accepted
**Date:** 2026-11
**Requirements:** FR-SNP-012 (amended: a set is walked in full when its full walk falls due, on the schedule the set names for it or a day after the last where it names none, and its status says when it last was; Amendment 1: the console sets it and shows the last; [Amendment 5](#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly): a set naming none is walked in full a week after the last, not a day; [Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for): a scheduled set's full walk starts a backup of its own when it falls due, once each time, and a person can ask for a full walk without a full backup)
**Related:** [ADR-0188](0188-the-service-tells-a-backup-what-changed-since-the-sets-last.md) (the service tells a backup what changed since the set's last, and walks in full at least once a day), [ADR-0027 §1](0027-services-scheduling-status-telemetry.md#1-schedule-semantics-and-missed-runs) (a set's schedule and its grammar), [ADR-0035 §1](0035-destination-fitness.md#1-fitness-is-reported-not-enforced-at-load) (a defect in the file is not refused at load), [architecture 06 §4](../architecture/06-filesystem-capture.md#4-change-detection) (a reconciliation walk is mandatory, on a schedule)

**Built:**
- The setting: `Application/ClientConfiguration` carries a set's full walk, written only where it is set.
- The walk: `Agent/ChangeHints` asks the set's full walk whether it is due, from the last full walk.
- The surface: `Api/Results` carries the full walk on the set's descriptor and the last full walk on its status, at contract 1.82 (`Api/ContractVersion`); `Agent/ServiceCommandHandler` keeps the full walk where an edit is silent, clears it where it speaks empty, refuses one that does not read, and reports the last full walk.
- The command line: `Cli/CliApplication` prints the last full walk on the set's line of `status`.
- The tests: `Hosts.Tests/ChangeJournalRunTests` — a set walked in full every two hours walks in full two hours on; one walked in full daily at an hour walks in full at its first backup after the hour, whatever started it (until [Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for) the full walk started none); one that does not read walks every backup in full; the due check is a week by default (a day before [Amendment 5](#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly)), the schedule's answer otherwise, and due where it cannot be told; the status names the last full walk, and none for a set whose backups ask no journal. `Hosts.Tests/ConfigurationCommandTests` — an edit keeps, clears and refuses the full walk. `Application.Tests/ClientConfigurationTests` — the file keeps it under its name. `Api.Tests/ContractAdditiveFieldsTests`, `Api.Tests/ConfigurationContractTests` — the wire names, an older service's silence, and the version. `Cli.Tests/StatusFullWalkTokenTests` — the token.
- The full walk's own backup ([Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)): `Agent/Scheduler` starts one for a scheduled set when its full walk falls due, once each time, on `Agent/ChangeHints`' answer. `Api/Commands` carries `walk_in_full` at contract 1.112, `Cli/CliApplication` takes `backup --walk-all`, and the console's set card offers Walk every folder. `Hosts.Tests/ScheduledFullWalkTests`, `Cli.Tests/BackupWalkAllVerbTests`, `Web.DomTests/FullWalkDomTests`.

---

## Context

ADR-0188 walks a set in full at least once a day, whatever the change journal says, and leaves the day fixed. The owner asked for the full walk to be a schedule the set's configuration defines, so a backup can always be relied on to be complete. A day suits a set backed up hourly. It is wasteful for a large set that changes little, and too long for a set whose owner wants the walk to be the night's work.

A set already has a schedule, in a grammar the scheduler, the console and the command line all speak: `every <n><unit>`, anchored to the last run, or `daily at HH:mm` on the wall clock (ADR-0027 §1).

## Decision

### 1. A set names its full walk in its schedule's grammar

A set's configuration may carry `full_walk`: `every 7d`, `every 6h`, `daily at 02:00`. A set that names none is walked in full a day after the last, as before (`every 1d`).

> **Amended 2026-12 ([Amendment 5](#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly)).** A set that names none is walked in full a week after the last (`every 7d`). The full walk is due when the schedule would say a run is due, from the last full walk in the frame the set's schedule is judged in. So `daily at 02:00` keeps the schedule's answer of one walk per night across an offset change.

### 2. It says which backup walks in full, and starts none

The first backup after the full walk falls due walks in full, told nothing of what changed. The set's schedule still says when backups run. A set backed up less often than its full walk walks in full every backup. A manual set walks in full at the first backup asked for after it falls due.

> **Amended 2026-12 ([Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)).** A set with a schedule starts a backup of its own when its full walk falls due, where no backup of the set has begun since. That backup walks in full and reads no unchanged file again. It is started once each time the walk falls due: if it fails, the set's next backup walks in full, as this section says. A manual set still starts none.

### 3. Where it cannot be told, it is due

A full walk that does not read is due, as is an interval too large to mean anything, and a clock behind the last full walk. It is not refused when the file loads, for the reason a schedule is not (ADR-0035 §1): a typo in one set's file should cost a full walk, not the set's backups.

### 4. The contract carries it, at 1.82

The set's descriptor gains `full_walk`, as the file spells it, and null where the set names none. On an upsert:

- null keeps what the set has, which is what every client before 1.82 sends;
- empty clears it back to a day; and
- one that does not read is refused with the defect named, and the file is left as it was.

A set's status gains `last_full_walk_at`, from what the set's last backup kept (ADR-0188 §2). It is null for a set never backed up. It is also null for a set whose backups ask no journal: every one of them walks in full, and the set's last completed backup already says when.

### 5. The command line shows it

The set's line of `status` ends `full-walk@<UTC minute>` where the service reports one.

## Consequences

- **A set can trade a longer wait for a missed change against a shorter backup.** A change the journal did not record waits at most until the full walk falls due and the set's next backup runs.
- **A full walk at night is a setting.** It does not start a backup, so a set backed up hourly walks in full in the hour after it.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)).** A scheduled set's full walk starts that backup itself, at the time it names, within the background window.
- **Nothing changes for a set that names none,** nor on Linux and macOS, where every backup walks in full.

## What this does not do

- **Let the console set it or show it.** The set editor and the console's status are the next record.

  > **2026-11 ([Amendment 1](#amendment-1-2026-11--the-console-sets-the-full-walk-and-shows-the-last)).** The console's set editor sets it beside the schedule, and a set's card says when it was last walked in full.
- **Give the command line a way to set it.** The command line edits no set today. The configuration file and the console do.
- **Check it in a draft.** `validate_set_draft` does not take the full walk. The save refuses one that does not read.

  > **Built 2026-12 ([Amendment 4](#amendment-4-2026-12--a-drafts-full-walk-is-checked-before-the-save)).** `validate_set_draft` takes the full walk at contract 1.100, and names one that does not read in the words the save refuses it with.
- **Walk every backup in full by a word of its own.** `every 1m` comes close for a set backed up less often than a minute apart. A full backup asked for walks in full and reads every file again.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)).** A backup asked for can walk in full without reading every file again: `run_backup`'s `walk_in_full`, at contract 1.112.

## Alternatives considered

- **A number of hours.** It cannot say "at night", which is when an owner wants the long walk. The schedule's grammar can, and a person already knows it from the set's schedule.
- **A full walk that starts a backup of its own.** The set's schedule owns when backups run, and two schedules starting backups would contend for one set. Marking which backup walks in full keeps one source of when.

  > **Taken 2026-12 ([Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)).** The owner asked for it. The rules every backup of a set keeps answer the contention: one run of a set at a time, and the full walk starts a backup only at a pass where the set's own schedule starts none.
- **Refuse a full walk that does not read when the file loads.** Every set would stop backing up over one set's typo. Walking in full costs only time.

## Amendment 1 (2026-11) — the console sets the full walk and shows the last

### Context

Contract 1.82 carried a set's full walk and its last full walk, and the command line printed the last. The console did neither. A person managing sets there could not see or change when a set is walked in full.

### Decision

- **The set editor sets it beside the schedule.** The schedule section offers the full walk in the schedule's own choices: daily (the default), every so many minutes, hours or days, or daily at a time. A form those choices cannot show checks none of them, and is kept as the set has it, as the schedule's own custom form is. The new-set wizard's last step takes it with the schedule.
- **The summary says it.** The schedule row reads "… · walked in full every 7 days", or "daily (the default)".

  > **2026-12 ([Amendment 5](#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly)).** The default is offered and shown as "weekly (the default)".
- **The editor says what it shows.** Its upsert always carries the full walk: the set's own, or empty for the default. It never sends null, which would keep whatever stands.
- **A set's card says when.** On the overview, the line with the set's next run gains "walked in full 3 h ago", with the time on hover. A set whose backups ask no journal shows nothing there.

### Consequences

- A set's full walk is set and read where its schedule is.
- An edit in the console cannot leave a full walk the person did not see in place.

### What this does not do

- **Check it before the save.** A full walk the person types that does not read is refused by the save, in the service's words, as an unreadable schedule would be at the next pass.

  > **Built 2026-12 ([Amendment 4](#amendment-4-2026-12--a-drafts-full-walk-is-checked-before-the-save)).** The schedule section asks the service as the full walk is typed or chosen, and shows the save's words under it before the save.
- **Show when the next full walk falls due.** The status carries the last one only.

  > **Built 2026-12 ([Amendment 2](#amendment-2-2026-12--the-status-says-when-the-next-full-walk-falls-due)), for the command line.** The status says when, at contract 1.99, and `status` prints it. The console does not show it yet.
  >
  > **Built 2026-12 ([Amendment 3](#amendment-3-2026-12--a-sets-card-says-when-its-next-full-walk-falls-due)).** A set's card in the console says it too.

**Built:** `Web.DomTests/FullWalkDomTests` — an existing set's summary says its full walk, and the schedule section changes it; putting it back sends the empty that clears it; an edit that leaves it alone sends what the set has; the wizard's last step takes it; a set's card says when it was last walked in full, and nothing where no journal is asked. `Web.Tests/StatusRelayNamesTests`, `Web.Tests/CommandRelayTests` — the names the console reads cross the relay.

## Amendment 2 (2026-12) — the status says when the next full walk falls due

**Requirements:** FR-SNP-012 (amended: a set's status says when its next full walk falls due)

### Context

A set's status says when it was last walked in full. Amendment 1 recorded, as not done, saying when the next one falls due. A person who sets `every 7d` saw the last full walk and had to add seven days in their head. They could not tell from the status whether the next backup would be the long one.

### Decision

**1. The next full walk is the first time it is due.** `ChangeHints.NextFullWalk` asks the same schedule `FullWalkDue` does (§1): the set's own full walk, or a day where it names none, from the last full walk in the frame the set's schedule is judged in. Once that time has passed, or where it cannot be told (§3), it is the time asked, since such a walk is already due. The two share one helper, which says when the schedule cannot be told, so they cannot disagree on that.

**2. The contract carries it, at 1.99.** A set's status gains `next_full_walk_at`, Unix milliseconds. It is counted at the status's own observed time, so a full walk that is due reads as exactly `observed_at`. It is null where `last_full_walk_at` is: for a set never backed up, and for one whose backups ask no journal, every one of which walks in full.

**3. The command line prints it.** After `full-walk@`, the set's line of `status` prints `next-full-walk@<UTC minute>` while it is ahead, and `full-walk-due` once the service's time has reached it.

### Consequences

- A person can see when a set's next long backup comes, and whether the next backup is it.

### What this does not do

- **Show it in the console.** A set's card says when it was last walked in full. Saying when it next falls due there is the next record.

  > **Built 2026-12 ([Amendment 3](#amendment-3-2026-12--a-sets-card-says-when-its-next-full-walk-falls-due)).** The card says it now.
- **Say when the backup that walks in full will run.** That backup is the set's first at or after this time, which the set's own schedule decides (§2).

**Built:** `Agent/ChangeHints` (`NextFullWalk`), `Agent/ServiceCommandHandler` (the status), `Api/Results` (`BackupSetStatusDescriptor.NextFullWalkAt`), `Api/ContractVersion` (1.99) and `Cli/CliApplication` (`DescribeNextFullWalk`):
- `Hosts.Tests/ChangeJournalRunTests`:
  - the next full walk is a day after the last by default, and when the set's own full walk says;
  - once due, or where it cannot be told, it is the time asked;
  - the service's status carries it a day after the first backup's full walk;
  - it is null for a set never backed up and for one whose backups ask no journal.
- `Api.Tests/ContractAdditiveFieldsTests` and `Api.Tests/ConfigurationContractTests`: it crosses as `next_full_walk_at`, a pre-1.99 frame reads as none, and the contract is pinned at 1.99.
- `Cli.Tests/StatusFullWalkTokenTests`: the token prints the time while ahead, `full-walk-due` at it, and nothing where none is reported.

Four mutants were killed:
- the set's own full walk ignored;
- the last full walk given where it cannot be told;
- the service reporting none;
- "due" only once strictly past.

That `status` prints the token on its line is not held. As for `full-walk@`, only the token's text is tested.

> **2026-12: held now.** `Hosts.Tests/ChangeJournalRunTests` runs the command line's `status` against the service and reads the set's own line twice. The first time the line gives when the set was last walked in full and when its next full walk falls due. The second time that day has passed, and the line says the full walk is due, judged by the status's own clock. Three mutants were killed: either token left off the line, and the line judging what is due by no clock.

## Amendment 3 (2026-12) — a set's card says when its next full walk falls due

**Requirements:** FR-SNP-012 (amended: the console says when a set's next full walk falls due)

### Context

[Amendment 2](#amendment-2-2026-12--the-status-says-when-the-next-full-walk-falls-due) gave the status `next_full_walk_at`, and the command line prints it. It recorded showing it in the console as not done. A set's card on the overview said "walked in full 3 h ago" and nothing of the next.

### Decision

**The card says what comes next, beside the last.** It reads:
- "walked in full 3 h ago, next in 21 h" while the next full walk is ahead, with the time on hover;
- "walked in full 25 h ago; the next backup walks in full" once that time has come.

Both are by the browser's clock, as the card's other relative times are. The hover says the full walk is the first backup from that time, since the full walk starts no backup of its own (§2). A service older than 1.99 sends no time, and the card says only what it said before. A set whose backups ask no journal still gets no clause.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)).** A scheduled set's full walk starts that backup itself. The hover still holds: the first backup from that time walks in full, whatever started it.

### What this does not do

- **Tell equal times apart.** The service gives a walk that is due the status's own time, which is always behind the browser's by the time the page draws.

**Built:** `Web/wwwroot/app.js` (`fullWalkClause`, `nextFullWalkClause`):
- `Web.DomTests/FullWalkDomTests`: a set's card says when its next full walk falls due while it is ahead, and that the next backup walks in full once it has come.

Three mutants were killed: the next clause dropped, the due wording never given, and the next counted backwards.

## Amendment 4 (2026-12) — a draft's full walk is checked before the save

**Requirements:** FR-SNP-012 (amended: a set draft's full walk is checked before the save)

### Context

The decision above left `validate_set_draft` without the full walk, and [Amendment 1](#amendment-1-2026-11--the-console-sets-the-full-walk-and-shows-the-last) left the console's editor to learn of a full walk that does not read only from the save. The schedule beside it was checked as it was typed, and its next runs shown. The full walk was the one field there that the service did not judge in a draft.

### Decision

- **A draft carries its full walk, at contract 1.100.** `validate_set_draft` gains `full_walk`. Named, one that does not read is a defect, in the words the save refuses it with: "The full walk …". Both are made in one place, so they cannot drift apart. The schedule's preview of its next runs is unaffected.
- **Older peers are answered as before.** A draft that names no full walk, or an empty one, asks nothing of it, so a client before 1.100 gets the answer it got. A service before 1.100 ignores the field, and its save still refuses.
- **The console asks as it is typed.** The schedule section sends what its save would send of the full walk. It asks on each key in the full walk's count or time, and on each change of its choices.
- **The schedule section shows the defects.** It gains the defect list the wizard's last step had below it, so a schedule that does not read is named there too. The wizard's last step shows the list where it did.

### What this does not do

- **Hold the section's Save.** The section stages what it shows, as it did. The summary's save sends it, and the service refuses it there. The defect says beforehand what that refusal will say.

**Built:** `Api/Commands` (`ValidateSetDraftCommand`), `Agent/ServiceCommandHandler` (`FullWalkDefect`), `Api/ContractVersion` and `Web/wwwroot/app.js`:
- `Hosts.Tests/ConfigurationCommandTests`: a full walk that does not read is a draft's one defect, in the save's own words, while the schedule still previews its next runs. One that reads is no defect, and neither is none named.
- `Api.Tests/ContractAdditiveFieldsTests`: `full_walk` is the draft's wire name, and a pre-1.100 draft reads as naming none.
- `Web.DomTests/FullWalkDomTests`: a key in the full walk's count asks the service with what the save would send, and the section shows its defect. Leaving the field asks again. Choosing another of its choices asks again, and the defect goes.

Eight mutants were killed. Three were in the service:
- the check dropped;
- the draft's words not the save's;
- the save's words not the draft's.

Five were in the console:
- the field not sent;
- the defect list left out of the section;
- a key in the count not asking;
- leaving the count not asking;
- a change of choice not asking.

## Amendment 5 (2026-12) — a set naming no full walk is walked in full weekly

**Requirements:** FR-SNP-012 (amended: a set that names no full walk is walked in full a week after the last, not a day)

### Context

The owner saw every scheduled backup look in every folder, and asked that the service keep track of changes through the system's own events and that a full walk happen on a schedule of its own. Both were built ([ADR-0186](0186-a-run-reuses-a-folder-it-was-told-did-not-change.md) to [ADR-0191](0191-on-macos-the-service-asks-the-volumes-event-history.md), and this record's §1). The default defeated them. §1 kept ADR-0188's day for a set that names none, and §2 walks every backup in full where the set is backed up less often than its full walk. A set backed up daily, the commonest schedule, was walked in full at every backup, and never used its journal.

### Decision

- **The default is a week.** `BackupSetConfiguration.DefaultFullWalk` is `every 7d`. A set backed up daily asks its journal on six backups of seven and walks in full on the seventh. One backed up hourly is walked in full once a week rather than once a day.
- **Nothing a set names changes.** A set that names its full walk keeps it, `every 1d` and `daily at 02:00` included. A set that names none, which the file and the wire both carry as its absence, takes the new default at its next backup. Its next full walk falls a week after its last, which the status says ([Amendment 2](#amendment-2-2026-12--the-status-says-when-the-next-full-walk-falls-due)).
- **The console names it.** The default is offered as "weekly (the default)", and the summary reads "walked in full weekly (the default)".
- **The wire is unchanged.** `full_walk` is still null where a set names none and empty to clear it, so no contract version moves. A client before this build that shows "daily" for the default describes this service wrongly, and only in words.

### Consequences

- **A change no journal recorded waits longer.** It waits at most a week where it waited a day, as a file changed through a name outside the set does ([ADR-0187](0187-a-volumes-change-journal-names-the-folders-that-changed.md)). Every doubt the journal or watch reports still walks in full at once (ADR-0188 §3). A set that wants the day names `every 1d`.
- **The cost of a full walk is unchanged.** It reads each entry's metadata, never an unchanged file's content. What changes is how often it is paid.

### What this does not do

- **Walk a changed folder's files one by one.** A folder the journal names is still walked whole. A journal that named files would spare the walk of a large folder with one change. Nothing measured asks for it yet.
- **Start a full walk of its own.** §2 stands: the full walk is the first backup after it falls due.

  > **Built 2026-12 ([Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for)).** A scheduled set's full walk starts a backup of its own.

**Built:** `Application/ClientConfiguration` (`DefaultFullWalk`), `Agent/ChangeHints` and `Web/wwwroot/app.js`:
- `Hosts.Tests/ChangeJournalRunTests`: a set backed up daily asks the journal on each of the six days after a full walk and walks in full on the seventh. The due check, the next full walk and the status count a week by default, and a set naming `every 1d` still a day. A week after the last full walk a backup walks in full, and the next asks from where it stood. `status` says the full walk is due eight days on.
- `Hosts.Tests/ConfigurationCommandTests`: empty still clears a set's full walk to the default.
- `Web.DomTests/FullWalkDomTests`: the wizard's default choice reads "weekly (the default)", and a set naming none is summarised so.
- `Repository.Tests/EndToEnd/AgentPassTests`: a scheduled backup three days after the first is incremental, every file it looks at unchanged. It had asserted that both files were looked at, which held only while the day made that backup a full walk; CI found it on Linux and Windows, where the backup now asks the journal, is told nothing changed and leaves the subfolder unwalked.

Red first: four host tests and three console tests failed against the day.

## Amendment 6 (2026-12) — a full walk starts a backup of its own, and can be asked for

**Requirements:** FR-SNP-012 (amended: a scheduled set's full walk starts a backup of its own when it falls due, once each time it does; a person can ask for a full walk without a full backup)

### Context

The owner asked for a full walk of a set's files and folders when its source is defined or changed, when one is asked for, and when a scheduled full walk falls due: "a scheduled task which happens by config when the full set of files and folders is scanned". The first was already so. A set's first backup walks in full, and a set whose folders or rules changed reuses nothing ([ADR-0186](0186-a-run-reuses-a-folder-it-was-told-did-not-change.md), ADR-0188 §3). The other two were not. §2 made the full walk mark which backup walks in full and start none, so a full walk set for two in the morning waited for whenever the set's schedule next ran it. The one way to ask for a full walk was a full backup, which reads every file again.

### Decision

**1. A scheduled set's full walk starts a backup of its own.** At each pass, a set with a schedule whose backup is not due, but whose full walk is, gets a backup that walks every folder, told nothing of what changed. It is not a full backup. It keeps the set's last snapshot, so a file unchanged by its metadata is reused and not read again. Where both are due at one pass, the set's own backup is the one, and it walks in full as §2 says. The pass's row for the set says why it ran: `ran`, its detail beginning "its full walk fell due". The service logs it too (event 3807).

**2. Once each time it falls due.** The pass runs every minute. A full walk stays due until one is recorded, and a backup that fails or is cancelled records none. So a full walk starts a backup only where no backup of the set has begun since it fell due. Being due only grows with time, so this is asked of the set's latest backup: was the full walk already due when it began? If it was, that backup walked in full or ended without publishing. Either way the full walk starts no other, and the set's next backup walks in full, as before this amendment. A backup begun before the full walk fell due was told what changed, so the full walk still starts its own after it.

**3. It starts none where there is nothing to count from, or nothing it would add.**
- A set with no schedule, backed up only by hand. Its next backup walks in full, as §2 says. The weekly default starts no backup the owner did not ask for.
- A full walk that cannot be told when it falls due (§3). It is due at every pass, so it would start a run at each. Every backup of such a set walks in full already.
- A set with no last full walk: one never backed up, or one whose backups keep no place in a journal. Its next backup walks in full anyway.

**4. In every other way it is a scheduled backup.** The rules that hold the set's scheduled backup hold it, at the same point in the pass:
- one run of a set at a time (ADR-0027 §1);
- the background window ([ADR-0069](0069-the-background-window.md)); and
- the skip of a scheduled run that can reach no destination ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md) §3), which anchors the set's schedule as it does for the set's own backup.

A backup it starts that commits is the set's last run, which `every <n><unit>` counts from.

**5. A person can ask for a full walk.**
- **The contract.** `run_backup` gains `walk_in_full`, at contract 1.112. The backup walks every folder, told nothing, and reuses every unchanged file. `full` still reads every file again, and walks every folder too. A client before 1.112 sends nothing, which reads as false.
- **The command line.** `backup --walk-all` sends it. With `--full` it adds nothing, since a full backup walks every folder, so the two are taken together rather than refused.
- **The console.** A set's card offers "Walk every folder" beside "Full…". It queues the backup at once and says so, as "Back up now" does: it reads no file a backup would not, so it needs no warning, where a full backup asks first.

**6. It moves the last full walk.** A full walk started or asked for is a backup told nothing, so its publication records the full walk (ADR-0188 §2).

### What stays

The full walks the service is forced to stay as they are:
- the journal cannot say;
- the first backup after a Linux service starts ([ADR-0190](0190-on-linux-the-service-watches-a-sets-folders-itself.md));
- the kept places are missing, damaged or another backup's;
- the clock is behind the last full walk;
- the set no longer leaves online-only files ([ADR-0195](0195-a-set-may-leave-its-online-only-files-to-their-cloud-provider.md)).

Each comes from the absence of an answer, not from a schedule. Dropping one would miss changes. A set whose folders or rules changed still reuses nothing.

### Consequences

- **`daily at 02:00` walks at two.** A set backed up less often than its full walk is walked in full when its full walk says, not only at its next backup.
- **A full walk's backup that fails is not retried by itself.** The set's next backup walks in full, as before. A retry each minute would repeat a run that failed for a reason a minute does not change, such as a folder on a drive that is not plugged in.
- **A person who suspects a missed change has a cheap way to look.** A full walk reads each entry's metadata. A full backup reads every byte.

### What this does not do

- **Start a full walk for a set backed up only by hand.** Its owner asks for its backups. The card's "Walk every folder" asks for this one.
- **Hide the console's action from a service before 1.112.** Such a service ignores the word and runs an ordinary backup.
- **Change direct mode.** `backup --walk-all` with a repository named runs in this process, which asks no journal, so every backup there walks every folder already (ADR-0188).

**Built:** `Agent/ChangeHints` (`FullWalkStartsBackup`), `Agent/Scheduler` (the pass, and `Enqueue`'s `walkInFull`), `Agent/BackupRunner`, `Agent/ServiceCommandHandler`, `Api/Commands` (`RunBackupCommand.WalkInFull`), `Api/ContractVersion` (1.112), `Cli/CliApplication`, `Cli/OperationGateway` and `Web/wwwroot/app.js`:
- `Hosts.Tests/ScheduledFullWalkTests`, a set backed up `daily at 02:00` and walked in full `every 7d`, through a scripted journal and an injected clock:
  - a week after its first backup's full walk, an hour after the day's backup, a pass starts a backup that walks in full, asks the journal nothing, reuses both files, and moves the last full walk; the next pass starts nothing;
  - a day short of it, nothing starts;
  - a full walk's backup that fails, or is skipped for want of a destination, is the only one: the passes after it start none, and the next day's backup walks in full;
  - a manual set's due full walk starts nothing, and its next backup walks in full;
  - a full walk that does not read starts none, and every backup walks in full;
  - a set never backed up, and one whose backups keep no place, start none;
  - the background window holds it, and it starts once the window opens;
  - a backup under way when it falls due is not doubled, and one begun before it fell due leaves the full walk to start after it;
  - `run_backup` with `walk_in_full` walks in full, reusing both files, and moves the last full walk, while `full` with it still reads both again.
- `Api.Tests/ContractAdditiveFieldsTests`: `walk_in_full` is the wire name, and a pre-1.112 frame reads as false. `Api.Tests/ConfigurationContractTests` pins 1.112.
- `Cli.Tests/BackupWalkAllVerbTests`: `--walk-all` sends `walk_in_full` and not `full`, `--full` sends `full` with or without it, neither sends neither, and the help says what it does.
- `Web.DomTests/FullWalkDomTests`: the card's Walk every folder sends `walkInFull` and not `full`, and says it is queued; the schedule section says a scheduled set's full walk starts a backup of its own. `Web.Tests/CommandRelayTests`: the word crosses the relay.
- `Hosts.Tests/ChangeJournalRunTests`: two comments that said the full walk starts no backup say which backup walks in full, whatever started it. No assertion changed.

Red first. Six of the eleven host tests failed against the pass and the command as they were; the five that passed were the guards that already held, since the full walk started nothing. The command line's flag and help, the pinned version and the console's action and words failed too. The rest did not compile against the missing word.

Fifteen mutants were killed. Ten were in the service:
- the pass never starting the full walk's backup;
- one started at every pass after a run that failed, the start of the set's latest backup unasked;
- one started for a manual set;
- one started for a full walk that does not read;
- one started for a set with no last full walk;
- one started past a shut window, which held the pass waiting on a run that could not start until the test's own limit failed it;
- `walk_in_full` not passed from the command;
- the word not given to the plan, so the backup walked only what changed;
- the word taken as a full backup, every file read again;
- the pass's row not saying why it ran.

Two were in the command line: the flag not read, and the word not sent. Three were in the console: the action sending `full`, the action not sending the word, and the schedule section still saying the full walk starts no backup.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-11 | Accepted | Built in one slice, tests first: the setting, the due check, contract 1.82 and the command line's status. |
| 2026-11 | Accepted | [Amendment 1](#amendment-1-2026-11--the-console-sets-the-full-walk-and-shows-the-last): the console sets the full walk beside the schedule and shows the last on a set's card. |
| 2026-12 | Amended | [Amendment 2](#amendment-2-2026-12--the-status-says-when-the-next-full-walk-falls-due): a set's status says when its next full walk falls due, at contract 1.99, and `status` prints it. `Agent/ChangeHints`, `Agent/ServiceCommandHandler`, `Api/Results`, `Cli/CliApplication`; `Hosts.Tests/ChangeJournalRunTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Cli.Tests/StatusFullWalkTokenTests` |
| 2026-12 | Amended | [Amendment 3](#amendment-3-2026-12--a-sets-card-says-when-its-next-full-walk-falls-due): a set's card in the console says when its next full walk falls due, or that the next backup walks in full. `Web.DomTests/FullWalkDomTests` |
| 2026-12 | Amended | [Amendment 4](#amendment-4-2026-12--a-drafts-full-walk-is-checked-before-the-save): a set draft's full walk is checked before the save, at contract 1.100, and the console's schedule section asks as it is typed. `Api/Commands`, `Agent/ServiceCommandHandler`; `Hosts.Tests/ConfigurationCommandTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.DomTests/FullWalkDomTests` |
| 2026-12 | Accepted | Noted: that `status` prints both full-walk tokens on the set's line, and says when the walk is due by its own clock, is held. `Hosts.Tests/ChangeJournalRunTests`. |
| 2026-12 | Amended | [Amendment 5](#amendment-5-2026-12--a-set-naming-no-full-walk-is-walked-in-full-weekly): a set naming no full walk is walked in full a week after the last, not a day, and the console names the default weekly. `Application/ClientConfiguration`, `Agent/ChangeHints`; `Hosts.Tests/ChangeJournalRunTests`, `Web.DomTests/FullWalkDomTests` |
| 2026-12 | Amended | [Amendment 6](#amendment-6-2026-12--a-full-walk-starts-a-backup-of-its-own-and-can-be-asked-for): a scheduled set's full walk starts a backup of its own when it falls due, once each time, held by the background window, one run of a set at a time and the skip of a run with nowhere to write; a full walk can be asked for at contract 1.112, by `backup --walk-all` and by the console's Walk every folder. `Agent/Scheduler`, `Agent/ChangeHints`, `Api/Commands`, `Cli/CliApplication`; `Hosts.Tests/ScheduledFullWalkTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Cli.Tests/BackupWalkAllVerbTests`, `Web.DomTests/FullWalkDomTests` |
