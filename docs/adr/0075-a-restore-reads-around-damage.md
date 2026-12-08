# ADR-0075 — A restore reads around damage from the set's other copies

**Status:** Accepted
**Date:** 2026-09
**Requirements:** FR-RST-007, FR-RST-002, FR-RST-003, FR-RST-004, FR-RST-005, FR-VER-005, FR-VER-007
**Related:** [ADR-0034](0034-hub-and-spoke-destinations.md) §6 (amended here), [ADR-0035](0035-destination-fitness.md) Amendments 1 and 2, [ADR-0041](0041-guided-restore-and-peer-retrieval.md), [ADR-0046](0046-direct-to-destination-publication.md), [ADR-0054](0054-scheduled-restore-drills.md), [ADR-0068](0068-the-catalogue-directed-restore-read.md), [architecture 08 §3.2](../architecture/08-restore-and-recovery.md#32-reading-around-damage), [command-contract](../../specifications/command-contract/README.md)

**Built:**
- The reader: `Repository/RepositoryReader` (`UseOtherCopies`, `ReadAround`,
  `Refusals`) and `Repository/CopySource` (a copy, why a copy did not serve,
  and a record read around).
- The copies, in `Agent`: `SetCopies`, from which `ReplicaRepairer` now takes
  its sources too.
- The restore: `Restore/RestoreExecutor` (receipt schema 5's `read_from` and
  `read_around`), `Restore/RestoreBlobSet` and `Restore/FirstHolderStore`
  (the plan).
- The service: `Agent/ServiceCommandHandler` (the plan probe, the run, and
  what a run found), and `Agent/RestoreSourceRegistry` (which handle is the
  set's own archive).
- The surfaces: contract 1.45 (`Api/Results.cs`, `Api/ContractVersion.cs`),
  `Cli/OperationGateway` and `Web/wwwroot/app.js`.
- Amendment 1, a plan names the copies that serve it: contract 1.102, and
  `Cli/RestorePlanReport`.
- Amendment 2, the console's wizard names them: `Web/wwwroot/app.js`.
- Amendment 3, each copy's share of the read: contract 1.103.
- Amendment 4, what a run read from each copy: contract 1.104, and
  `Repository/ReadMeteredStore`.
- Amendment 5, every byte a run read: contract 1.105, and
  `Repository/ReadMeter`.
- Amendment 6, a kept receipt says what its run read: receipt schema 13, in
  `Restore/RestoreExecutor`.
- Amendment 7, the kept-receipts listing says what each run read: contract
  1.106, and `Cli/RestoreReceiptReport`.
- Amendment 8, a direct-mode restore says what it read: `Cli/OperationGateway`.
- Amendment 9, the kept-receipts listing names the copies each run read from:
  contract 1.107.
- The tests: `Repository.Tests/ReadAroundTests`,
  `Repository.Tests/RestoreArchiveTests`,
  `Repository.Tests/RestoreBreadthTests`, `Hosts.Tests/RestoreReadAroundTests`,
  `Api.Tests/ConfigurationContractTests`, `Cli.Tests/GatewayRestoreReportTests`,
  `Cli.Tests/RestoreReceiptsVerbTests`, `Cli.Tests/RestoreReceiptDirectTests`,
  `Web.Tests/ConsoleRestoreResultScriptTests`,
  `Web.DomTests/RestoreWizardDomTests` and `Web.DomTests/RestoreReceiptsDomTests`.

---

## Context

The deep sweep finds damage at a destination and, for a local path, repairs it
([ADR-0035](0035-destination-fitness.md) Amendments 1 and 2). Followed to the
moment damage matters, a restore, the reading showed a gap: **a restore read
exactly one store.**

- With no destination named, it read the set's own archive: the staging
  archive, or, for a direct-ship set, the ship sink, which answers each blob
  from the first local destination holding the key
  ([ADR-0046](0046-direct-to-destination-publication.md)) and never looks at
  the bytes.
- A record that failed its checks there failed its file, as FR-RST-002 and
  FR-RST-005 require. Nothing tried another copy, although every copy of a
  blob is the same bytes: blobs are immutable, and a replica holds them key
  for key.

So:

| Set | What happened | What the restore did |
|---|---|---|
| Direct-ship, two local paths (the shape a new local-path set is born with) | The first destination's copy rotted | Failed those files, with the second destination holding them sound |
| Staging | The staging copy rotted | Failed those files, with every destination holding them sound |
| Staging | Staging trimmed the history's data blobs, by design ([ADR-0034](0034-hub-and-spoke-destinations.md) §6) | Planned those files as missing and failed them, "the destination replica is the restore path" — which a person had to know |
| One local copy and a peer | The local copy rotted, or its drive was away | Failed those files, with the peer holding them sound |

The sweep does not close this. It reaches damage only when its circuit does —
up to its interval, a week by default, plus the circuit's length — and it never
repairs a peer. Nor did the other half of the answer exist: nothing a restore
met was ever recorded, so a restore that failed a file over a rotted blob told
the person that one file failed, and nobody that a device had altered a backup.

## Decisions

### 1. Only the set's own archive reads around damage

A restore of the set's own archive — no source named, or the source opened for
the set with no destination — reads around a record it will not serve. **A
destination opened by name is read alone**, as a stranger would read it
([ADR-0041](0041-guided-restore-and-peer-retrieval.md) §2).

The reason is the drill. [ADR-0054](0054-scheduled-restore-drills.md)'s drill
restores through the ordinary guided-restore verbs, from the destination it is
drilling, to prove that copy restores. A named source that read around damage
would pass the drill of a rotted destination. A person who names a destination
asks about that copy too, and is told what it holds.

### 2. The copies, in the repair's order

`Agent/SetCopies` lists a set's copies once, nearest and cheapest first:

1. the staging archive, when it is not itself the store being read or
   repaired;
2. the set's local-path destinations, by priority;
3. its paired peers, over the retrieval session.

The repair has always taken its sources in this order (ADR-0035 Amendment 1),
and now takes them from here: the repair and the restore cannot disagree about
where a sound copy may be. For a restore the staging archive is never among
them, since a staging set's restore reads it first and a direct-ship set has
none.

Each copy is opened on first use and at most once: a peer is dialled only once
every nearer copy has failed to serve, and a local path whose replica directory
is missing is a copy that could not be reached. A person is waiting, so no copy
is paced (ADR-0074).

### 3. Record by record, through the same checks

A record the restore's own store will not serve is read from the next copy:

- a record that fails authentication, framing or its content identifier (04 §6);
- a blob that will not read — an I/O error;
- a blob the store does not hold.

The same record sits at the same offset of the same blob wherever the blob is
held, so the next copy is read at the record's one location, and through the
whole 04 §6 sequence. Once every segment has verified, the whole-file hash still
covers the reassembly, whichever copies served which segments. **Nothing is
trusted more for being second.**

Content sealed to a key the reader does not hold, and a profile it does not
implement, are not read around: every copy would give the same answer.

### 4. A location that fails is asked of the blob's footer, at every copy

The catalogue is a cache and never authoritative
([ADR-0068](0068-the-catalogue-directed-restore-read.md) §2). At the own store,
a read at a location that fails already falls back to the blob's footer, which
is the path built to say what is wrong with a blob. At another copy the same
rule applies: the location read, then the footer. A sound footer that does not
list the record says the location was wrong, and that is no fault of the copy.
Without this, a stale location would have been taken for damage at every copy
of the set in turn.

### 5. What a copy passed over is called

| Fault | Meaning | A finding? |
|---|---|---|
| Damaged | The copy holds the blob, and the record or the blob's framing is not what was sealed | Yes |
| Unreadable | An I/O error | No: one read cannot tell a bad sector from a device going away (ADR-0035 Amendment 1) |
| Not held | The blob is not there, or its footer does not list the record | No: staging's trimmed history, or a destination not yet caught up |
| Unreachable | The copy could not be opened or dialled | No |

A direct-ship set's own store is a way of reading its destinations, not a copy
of its own, so it is never named: each destination it reads is tried, and
named, in its own turn.

With every copy failed, the record fails as it did (FR-RST-005), and the failure
names each copy tried.

> **Gone-during-the-run note (2026-10).** "Not held" now covers a blob that
> goes from the own store while the run reads it: the collector's sweep or
> the staging trim landing after the reader had located and framed it. The
> reader asks the store when such a read fails as damage fails, and passes
> the own store over as not holding the blob, never as damaged — see
> [ADR-0172](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md).
> A copy whose blob goes while the run reads around to it is passed over
> there as not held as well, by its
> [Amendment 1](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-1-2026-10--at-another-copy-too).
> With no copy to read it from, such a record now fails as not held too,
> not as a format violation, by
> [Amendment 2](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-2-2026-10--a-record-no-store-holds-fails-as-not-held).

### 6. What is said

- **The receipt (schema 5).** Each item says which copies its content came from
  when some came from another than the restore's own store (`read_from`), and
  what was wrong with those it was read around (`read_around`) when any was
  damaged or would not read. The golden run of `Repository.Tests/RestoreBreadthTests`
  writes neither and is otherwise byte-identical.
- **The answer (contract 1.45).** `read_around` counts the files read around
  damage or an unreadable copy, and `read_around_sample` gives up to twenty
  lines naming the copy each came from and what the copies passed over held.
  The CLI prints them and the console's result step shows them.

A file read from a destination only because staging no longer holds it is in
the receipt's `read_from` and is not counted: its bytes came from where they
were meant to.

### 7. What is recorded

Damage a restore finds is held where the rest of the service acts on it.

- **At a destination:** the objects go on its ledger row as the sweep's
  findings do, the pair is failed (FR-VER-005), and a notice
  (`restore-found-damage`) names the destination and the objects. The next
  sync re-checks the row: a local path's objects are replaced from a copy
  proven sound (FR-VER-007), and a peer's are held until its owner removes
  them, with the notice naming exactly what to remove (ADR-0035 Amendment 2).
- **In the staging archive:** a notice alone. The staging archive has no
  ledger row, and nothing repairs it in place.

  > **Amended 2026-10 ([ADR-0095](0095-the-staging-archive-heals.md)):** the
  > objects go on the set's staging sweep record, and the next pass replaces
  > them from a destination's copy proven sound, without a second notice. The
  > restore's notice says so.

A copy that was unreadable, or that did not hold a blob, records nothing.

### 8. The plan answers for the run it plans

The plan probe counts a file as missing only when no copy of the set holds what
it needs (FR-RST-003). It probes through `Restore/FirstHolderStore`, which asks
the own store first and opens a copy only for a blob the store does not hold.
The healthy case costs what it did.

> **This amends [ADR-0034](0034-hub-and-spoke-destinations.md) §6**, whose
> first stated residual cost was that "restoring a trimmed snapshot from
> staging is impossible and the restore plan says so". It is no longer
> impossible: the restore reads the trimmed history from the destinations,
> which were always the restore path for it, without a person having to
> choose them.

## Consequences

**Positive**

- A direct-ship set's default restore survives a rotted first destination. A
  staging set's survives both a rotted staging archive and a trimmed history.
- A restore finds damage too. What it meets goes on the same ledger the sweep
  writes, so the next sync repairs it.
- Nothing is paid when nothing is damaged. The copies are opened only for a
  record the own store would not serve, and the plan asks them only about a
  blob it lacks.

**Negative**

- **Reading around a damaged blob costs its footer, record by record.** The own
  store's footer fallback (ADR-0068 §2) is attempted for each record of a
  damaged blob before a copy is asked, a few reads each. Remembering a refused
  blob across records was considered and not taken, because a peer's transient
  short read would then fail every later record of that blob for the rest of
  the run.
- **A restore of the set's own archive can now dial a peer.** It does so only
  for records no nearer copy served.
- **A damaged staging archive is only said, not repaired.**
- **A restore that found damage fails the pair until the next sync.** This is
  FR-VER-005's rule, applied to a finding that did not come from verification.

**Neutral**

- The receipt schema moves to 5, and the contract to 1.45. Both are additive.
- A direct-ship set's first destination is read twice for a damaged record:
  once through the set's read path, and once in its own right, which is how it
  comes to be named.

## Alternatives considered

**Read around at the store.** A store that tried the next copy on an I/O error
or a missing key would have been one decorator. It could not see damage: a
record is verified above the store, and a flipped byte reads perfectly well.

**Read around whole blobs.** Proving the own store's blob sound, and switching
copies per blob, would cost a whole-blob hash for every blob a restore touches.
A record that fails its checks is already a precise verdict about the bytes it
was read from.

**Read around a named source too.** This would break the drill's proof and the
stranger's view it rests on.

**Repair during the restore.** A restore runs on the reader lane, and the
destination may be syncing on the transfer lane at the same time. The next
sync's re-check does the repair under the lane that owns the pair.

**Record an unreadable copy as damage.** Refused for ADR-0035 Amendment 1's
reason: it would condemn a drive for being unplugged.

## What this record does not do

- **Repair the staging archive.** Damage found there is said, and stays.

  > **Amended 2026-10 ([ADR-0095](0095-the-staging-archive-heals.md)):** it
  > is repaired now, by the staging archive's own sweep.
- **Name in the plan which copies will serve.** FR-RST-003's "replicas" is
  still only implicit: a plan says nothing is missing, not where each piece will
  come from.

  > **Amended 2026-12 ([Amendment 1](#amendment-1-2026-12--a-plan-names-the-copies-that-serve-it)).**
  > It does now: a plan says how many blobs its run opens, and names each other
  > copy the run reads from, with how many of them that copy serves.
- **Read around for the CLI's own restore without a service.** That path reads
  the one store it opened.

## Amendment 1 (2026-12) — a plan names the copies that serve it

**Context.** FR-RST-003 asks a restore's plan to report the replicas it reads,
and "What this record does not do" left that implicit. A plan that reads around
what its own store does not hold counted a file missing only when no copy held
it. It did not say which copy would serve a file instead. After a staging trim,
every data blob a restore of history needs comes from a destination. The plan
said nothing was missing and nothing more, so a person could not tell a plan
read from the machine from one that would fetch every byte from a drive or a
peer. The plan's probe already found each blob at the first copy holding it,
through the same order the run asks the copies in.

**Decision.**

- **A plan says how many blobs its run opens.** That is every blob holding a
  record the plan needs, readable or held only in an archival tier.
- **It names each other copy the run reads from, with how many of those blobs
  that copy serves.** The copies are listed in the order the run asks them. A
  blob is counted at the first copy that holds it readable, which is where the
  run reads it while nothing is damaged. A copy that holds a blob only in an
  archival tier serves none of it, and a copy that serves none is not named.
  The store the plan reads serves the rest.
- **A plan whose own store serves everything names no copy,** and nor does a
  plan read from one copy alone. A destination named as the source is read
  alone, as before.
- **A copy is named as the set declares its destination,** as the plan already
  names one where its backup is not proven. The run's receipt keeps its own
  wording, naming the copies it read around to.
- **The contract carries it at 1.102:** `restore_plan` gains `blobs` and
  `read_from`, additively. `restore --plan` prints one line where a copy serves
  anything: how many of the blobs come from the store the plan reads, and how
  many from each other copy.

**Consequences.**

- A person sees before a restore runs that it will fetch from a destination,
  and from which, and how much of it.
- The count is of blobs, not bytes. The plan's read figure is still one sum
  across every copy.
- Damage is not foreseen. A copy whose blob is damaged is found only by the
  run, which then reads around it as §5 says, so the run may read from a copy
  the plan did not name. The receipt names what it actually read from.

  > **Amended 2026-12 ([Amendment 4](#amendment-4-2026-12--a-run-says-what-it-read-from-each-copy)).** The
  > run's result names them too, with the blobs and bytes each served.

**What this does not do.**

- **Show it in the console.** The console's restore wizard shows the plan's
  figures and none of the copies yet.

  > **Amended 2026-12 ([Amendment 2](#amendment-2-2026-12--the-consoles-wizard-names-the-copies-too)).** The wizard
  > names them now, beside the plan's figures.
- **Split the read figure by copy.** Each copy's share of the bytes read is not
  given.

  > **Amended 2026-12 ([Amendment 3](#amendment-3-2026-12--a-plan-says-how-much-of-its-read-each-copy-serves)).** Each
  > copy is given with its share of the read figure now.

**Built:** `Restore/FirstHolderStore` (the first copy holding each key
readable), `Restore/RestoreBlobSet` (`ReadFrom`), `Agent/ServiceCommandHandler`
(the plan's blob count and copies, by destination name), contract 1.102
(`Api/Results.cs`, `Api/ContractVersion.cs`), and `Cli/RestorePlanReport`. The
tests are `Repository.Tests/ReadAroundTests`, `Repository.Tests/RestoreArchiveTests`,
`Hosts.Tests/RestoreReadAroundTests`, `Api.Tests/ConfigurationContractTests` and
`Cli.Tests/GatewayRestoreReportTests`. They were red first, as compile errors
against the fields that did not exist. Ten mutants were killed:

1. A copy never recorded as the readable holder.
2. A copy that serves none still named.
3. The counts never reaching the result.
4. A copy holding a blob only archived counted as serving it.
5. The service naming a copy by its sentence label.
6. The service sending no copies.
7. The service sending an empty list for none.
8. The service sending no blob count.
9. The command line counting every blob as its own store's.
10. The command line printing the line with no copy.

The fourth survived the first tests: an archived copy before a readable one is
overwritten by the readable one. It was killed once the plan of content
archived at every copy was asked to name no copy.

## Amendment 2 (2026-12) — the console's wizard names the copies too

**Context.** Amendment 1 put a plan's copies on the wire and on the command
line, and left the console out. A person who plans a restore in the browser
saw the plan's figures, and no word that the run would fetch from a drive or a
peer rather than the store it reads.

**Decision.** The restore wizard's plan step says, under the plan's figures,
how many of the blobs come from the copy the restore reads, and names each
other copy with how many it serves, in the order the plan gives them. It is
the same reading as `restore --plan`'s line: the plan names only a copy that
serves at least one blob, so what is left of the blob count is the read
copy's. The line is shown only when the plan names a copy. A plan whose own
copy serves everything, and a service older than 1.102 that sends neither
field, show nothing. It is said, and holds nothing back: the typed word alone
arms the restore, as before.

**Consequences.** The browser and the command line now say the same thing
about where a planned restore reads. The read figure is still one sum across
every copy.

**What this does not do.** It does not split the read figure by copy, as
Amendment 1 left it.

> **Amended 2026-12 ([Amendment 3](#amendment-3-2026-12--a-plan-says-how-much-of-its-read-each-copy-serves)).** The wizard
> gives each copy's share of the read figure now, beside its blobs.

**Built:** `Web/wwwroot/app.js` (`rstReadFrom`, called from the plan step). The
tests are in `Web.DomTests/RestoreWizardDomTests`. The plan whose copies serve
part of it failed first, for want of the line; the plan whose own copy serves
everything holds that no line is shown. Five mutants were killed:

1. The line shown when the plan names no copy.
2. The read copy credited with every blob.
3. Only the first other copy named.
4. The line never placed on the plan step.
5. Each copy counted as serving one blob.

A plan that names copies always carries its blob count, so the guard on a
missing count is not reached from a service at 1.102 or later and has no
mutant.

## Amendment 3 (2026-12) — a plan says how much of its read each copy serves

**Context.** Amendments 1 and 2 named the copies a plan reads from by their
blobs, and left the read figure one sum across every copy. Blobs differ widely
in size. A metadata blob can hold a few kilobytes and a data blob tens of
megabytes. After a staging trim the store still serves every metadata blob and
a destination every data blob, so "11 of 15 blobs from the store" could hide a
run that fetches nearly every byte from a drive or a peer. The read figure was
already formed blob by blob ([ADR-0083 Amendment 2](0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md#amendment-2-2026-10--a-plan-says-what-its-run-reads)):
each blob's envelope once, and each record the run needs once.

**Decision.**

- **The read figure is kept by the blob it is read from.** The plan adds each
  blob's envelope, and each record the run needs, to the blob that holds it as
  it adds them to the whole. Nothing in the sum changes.
- **Each copy is given the bytes of the blobs it serves.** These are the blobs
  Amendment 1 counts at that copy, the ones it is the first to hold readable.
  Their bytes are their envelopes and the records the run needs in them. The
  store the plan reads serves the rest, so the copies' shares and the store's
  add up to the read figure, to the byte.
- **The contract carries it at 1.103.** Each `read_from` entry gains
  `read_bytes`, additively. `restore --plan` gives each copy's bytes beside its
  blobs, and the store's share beside the whole:
  `read from: 11 of 15 blob(s) (7000 of 10000 byte(s)) from the store this plan
  reads, 3 (2000 byte(s)) from vault, 1 (1000 byte(s)) from site-b`. The
  console's wizard says the same in binary units.
- **A service before 1.103 sizes no copy.** Its plan states the read figure
  but no copy's share, and then each copy is given by its blobs alone, as
  before. A share is never worked out from a figure the service did not give.

**Consequences.**

- A person sees how much of a restore's read will cross to a drive or a peer,
  not only how many blobs.
- A share is an estimate as the read figure is: each record at the length the
  reader sizes it. Damage is still not foreseen, so a run that reads around a
  damaged blob moves its bytes to another copy, as Amendment 1 says of blobs.

**What this does not do.** It does not say how long a copy takes to read, or
weigh a copy by how fast it is reached.

**Built:** `Restore/RestoreBlobSet` (the read figure by blob),
`Restore/FirstHolderStore` (`Serving`, each copy's bytes beside its blobs),
`Agent/ServiceCommandHandler`, contract 1.103 (`Api/Results.cs`,
`Api/ContractVersion.cs`), `Cli/RestorePlanReport` and the console's
`rstReadFrom`. Five tests failed first, as compile errors against the fields
that did not exist:

- `Repository.Tests/ReadAroundTests`: the copy serves the whole figure less
  what staging alone still serves, to the byte, and the figure does not move
  with the copy that serves it.
- `Hosts.Tests/RestoreReadAroundTests`: through the service, a vault serving
  the content is given part of the figure, and staging the metadata's share.
- `Api.Tests/ConfigurationContractTests`: the wire name, and a 1.102 copy read
  as unsized.
- `Cli.Tests/GatewayRestoreReportTests` and `Web.DomTests/RestoreWizardDomTests`:
  the line on the command line and in the console.

Two guards were added after them, because no test told the check on the
copies' sizes apart from the check on the plan's figure. They hold that a 1.102
service's plan prints no share on the command line or in the console. The 1.102
contract test now pins the fields it introduced and not the whole entry: a copy
built without bytes carries `read_bytes` as null, as every unset optional field
on the wire does. Ten mutants were
killed:

1. A copy's bytes set to its last blob's, not summed.
2. A copy's bytes never added.
3. A blob's envelope left out of its copy's share.
4. A record left out of its blob's share.
5. A blob's share set to its last record's, not summed.
6. The service sending no copy's bytes.
7. The command line sizing copies a 1.102 service did not size.
8. The command line giving the store the whole figure as its share.
9. The console sizing copies a 1.102 service did not size.
10. The console giving the read copy the whole figure as its share.

## Amendment 4 (2026-12) — a run says what it read from each copy

**Context.** Amendments 1 to 3 have a plan say which of the set's other copies
its run will read from, and how much of the read each serves. The run that
follows said nothing of it. Its result counted files read around damage, and
named no copy that served a blob staging no longer held: that is where those
bytes were meant to come from, so it was nothing to warn about. A person who
planned a restore from a drive or a peer heard what the plan expected, and
never what happened. Damage the plan cannot foresee moves blobs to a copy the
plan did not name, so the two can differ.

**Decision.**

- **The reader meters each other copy it opens.** A copy's store is opened
  once, when the run first reads around to it, and every byte its store gives
  the run is counted there. That includes footers read to find a record, and
  a record whose checks then failed at that copy: the copy gave those bytes
  all the same.
- **A copy is named only if it served the run.** A copy is counted with the
  blobs it served a record from. A copy asked and passed over, for damage or
  because it did not hold the blob, served nothing and is not named, even
  though its store was read.
- **The contract carries it at 1.104.** `restore` gains `read_from`,
  additively. Each entry is a copy named as the set declares its destination,
  as the plan names it, with `blobs` and `read_bytes`. It is null where the run
  read from no other copy.
- **Both surfaces say it after the run.** `restore` prints
  `read from: 3 blob(s) (2000 byte(s)) from vault, 1 blob(s) (1000 byte(s))
  from site-b`. The console's wizard gives the same line in binary units under
  the result.

**Consequences.**

- A person sets what the run read from each copy beside what its plan said it
  would. After a staging trim the blobs match, since the plan counts each at
  the first copy holding it readable, which is where the run reads it.
- The bytes are measured, not estimated. They are what the copy's store gave,
  and can differ from the plan's share of the read figure. The plan sizes each
  record as the reader frames it at most, and the run also reads footers it
  needs to locate a record.

**What this does not do.**

- **Say what the store the run read gave.** Only the other copies are metered.
  The store the run read serves the rest.

  > **2026-12 ([Amendment 5](#amendment-5-2026-12--a-run-says-how-many-bytes-it-read-in-all)).**
  > The run says every byte its stores gave it, that store's among them. The
  > store's own share is that figure less the other copies'.
- **Record it in the receipt.** The receipt already names the copy each file
  came from. The per-copy figures are in the result alone.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-kept-receipt-says-what-its-run-read)).** The service's receipt keeps them, at schema 13.

**Built:** `Repository/ReadMeteredStore` (the meter), `Repository/RepositoryReader`
(`CopiesRead`), `Agent/ServiceCommandHandler` (the result, by destination
name), contract 1.104 (`Api/Results.cs`, `Api/ContractVersion.cs`),
`Cli/OperationGateway` and the console's `rstRunReadFrom`. Eight tests failed
first, as compile errors against the fields that did not exist:

- `Repository.Tests/ReadAroundTests`: after a staging trim the sibling is
  named with every data blob, and its bytes equal what a counting store at
  the sibling saw. A copy passed over for damage is not named, only the one
  that served. A run its own store serves whole names no other copy.
- `Hosts.Tests/RestoreReadAroundTests`: through the service, the run names the
  vault by the set's name for it, with the blobs its plan said the vault would
  serve. With staging whole, it names none.
- `Api.Tests/ConfigurationContractTests`: the wire name, and a pre-1.104 run
  read as saying nothing.
- `Cli.Tests/GatewayRestoreReportTests` and `Web.DomTests/RestoreWizardDomTests`:
  the line after a run, and none without copies.

A guard was added after them in `Repository.Tests/ReadAroundTests`: a copy
that serves a record through its own footer, where the location names the
right blob at the wrong offset, is counted with that blob. Thirteen mutants
were run against the code as it stands, and twelve were killed:

1. A copy's blob never noted.
2. A copy's meter never kept.
3. A copy's bytes given as none.
4. A record a copy served at its location not counted.
5. A record a copy served through its footer not counted.
6. The service sending no copies.
7. The service naming a copy by its sentence label.
8. The service sending an empty list for none.
9. The command line dropping a copy's bytes.
10. The console showing the line with no copy.
11. The console dropping a copy's bytes.
12. The console never placing the line.

The fifth survived the first tests, and the guard killed it. The thirteenth,
the command line printing its line for an empty list, is equivalent from a
service at 1.104, which sends null for none, as the eighth shows. A first
version counted a copy's blob only for a record that read whole. Its mutant,
counting every answer, survived, since no test can make a copy answer any
other way. Every answer a copy gives now counts, because the copy gave the
bytes behind it all the same.

## Amendment 5 (2026-12) — a run says how many bytes it read in all

**Context.** Amendment 4 has a run say what it read from each of the set's
other copies. It records as not done that the run says what the store it
restores from gave. That store serves every blob the other copies do not, so
it is most of what a restore reads. Where it is a cloud store, it is also what
the provider bills to read. The plan says how many bytes its run will read,
and the run said only what came from the other copies.

**Decision.**

- **The run meters every store it reads, at its edge.** The service puts one
  meter on the store the run restores from, and on each other copy as it is
  opened, before anything reads them. The reader reads through it, and so do
  the probes the run makes before it writes, such as the earlier-version
  probe. Every byte a store gives the run is counted, manifests, footers and
  records alike, as Amendment 4 counts a copy's.
- **The contract carries it at 1.105.** `restore` gains `read_bytes`,
  additively: every byte the run's stores gave it. It is null from a service
  before 1.105, which is not nothing read.
- **Both surfaces say it after the run.** `restore` prints
  `read: 184434 byte(s)` before the copies' line. The console's result gains a
  "read" figure beside the files it wrote.

**Consequences.**

- A person sets the run's read beside its plan's. The two differ a little
  either way. The plan counts each blob's envelope, which a run that reads
  records where the catalogue locates them need not read. The run reads the
  manifests and footers the plan does not count. In the service's tests, a
  restore of two files whose plan read 183 930 bytes read 184 434, 912 of them
  in the earlier-version probe.
- The own store's share is the total less the other copies' line. After a
  staging trim in the same tests, staging gave 1 838 bytes of 184 602 and the
  vault 182 764.
- A copy passed over for damage is counted in the total, though Amendment 4
  names it nowhere. Its store gave the bytes all the same.

**What this does not do.**

- **Name the own store's share.** The result does not name the store the run
  restored from, so its share is found by subtracting.
- **Record it in the receipt.** As under Amendment 4, the figure is in the
  result alone.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-kept-receipt-says-what-its-run-read)).** The service's receipt keeps it beside the copies' figures.
- **Meter the plan.** The plan's read is worked out from the catalogue, and
  what the plan's own probe reads is counted nowhere.

**Built:** `Repository/ReadMeter`, which `Repository/ReadMeteredStore` now
counts into and `Repository/RepositoryReader` keeps one of for each copy;
`Agent/ServiceCommandHandler` (the run's meter); contract 1.105
(`Api/Results.cs`, `Api/ContractVersion.cs`); `Cli/OperationGateway`; and the
console's result figures. Six tests failed first, with the contract's pin, as
compile errors against the field that did not exist:

- `Hosts.Tests/RestoreReadAroundTests`: after a staging trim, the run's read
  less the vault's is more than nothing and less than the vault's. With staging
  whole, the run reads within a hundredth of what its plan said.
- `Api.Tests/ConfigurationContractTests`: the wire name, and a pre-1.105 run
  read as saying nothing.
- `Cli.Tests/GatewayRestoreReportTests`: the line, before the copies' line,
  and none from an older service.
- `Web.DomTests/RestoreWizardDomTests`: the figure, and none from an older
  service.

Eleven mutants were run against the code as it stands, and ten were killed:

1. The run's own store not metered.
2. The other copies it opens not metered.
3. The figure not given.
4. The meter adding nothing.
5. The meter handing back a copy's store unmetered.
6. The other copies counted twice.
7. The command line dropping the line.
8. The command line printing it for an older service.
9. The console dropping the figure.
10. The console showing it for an older service.

Two of them were first written in forms the analyzers refused, and were run
again in forms that build. The eleventh, the earlier-version probe reading its
stores unmetered, survives. A first version of the whole-staging test held the
run to at least its plan's read, and killed it, but only because the probe's
912 bytes happened to cover the envelopes the reader does not read. The test
now holds the run within a hundredth of its plan, which the probe's share does
not reach.

## Amendment 6 (2026-12) — a kept receipt says what its run read

**Context.** Amendments 4 and 5 have a run's result say what it read, from each
of the set's other copies and in all. Both record as not done that the receipt
keeps it. A result is said once, to whoever asked. A receipt is kept under the
run's name and read back long after: by `restore-receipts`, by the console's
Maintenance view, or by a person checking a bill against the restores that ran
that month. Without the figures it named the copy each file came from and
nothing of what the run took.

**Decision.**

- **The receipt keeps both figures, at schema 13.** `read_bytes` is every byte
  the run's stores gave it. `copies_read` is each other copy the run read
  from, as `copy`, `blobs` and `read_bytes`, the copy named as the set declares
  its destination. Both are optional.
- **The service stamps them where it stamps the set.** The figures are counted
  once, after the run's last read and before its receipt is kept, so the
  receipt and the result say the same.
- **A run that counted nothing writes neither.** Direct mode's run does not
  meter its store, and a receipt kept before schema 13 has neither field.
  Neither says nothing was read. `copies_read` is absent, not empty, where the
  run read from no other copy.

**Consequences.**

- A receipt read back says what its run took from each store, as its result
  did. In the service's tests the kept figures equal the result's, after a
  staging trim and with staging whole.
- An older build reads a schema-13 receipt as it read schema 12, since both
  fields are optional and unknown ones are passed over.

**What this does not do.**

- **List it.** The kept-receipts listing, through the service and the console,
  counts what each run did with its files and says nothing yet of what it
  read.

  > **2026-12 ([Amendment 7](#amendment-7-2026-12--the-kept-receipts-listing-says-what-each-run-read)).** The listing says each run's read, at contract 1.106. Each copy's share stays in the receipt.
- **Meter direct mode.** A restore the command line runs without a service
  keeps a receipt with neither figure.

  > **2026-12 ([Amendment 8](#amendment-8-2026-12--a-direct-mode-restore-says-what-it-read)).** Direct mode meters its store and its receipt keeps `read_bytes`. It reads from no other copy, so it keeps no `copies_read`.

**Built:** `Restore/RestoreExecutor` (`RestoreReceipt`'s two fields and
`ReceiptCopyRead`, schema 13) and `Agent/ServiceCommandHandler` (the stamp).
Four tests failed first, as compile errors against the fields that did not
exist, with the receipt's schema pins moved to 13:

- `Repository.Tests/RestoreReceiptReadBackTests`: the figures are kept under
  their wire names and read back; a receipt that counted nothing writes
  neither and reads back saying nothing of them; the schema is 13.
- `Hosts.Tests/RestoreReadAroundTests`: after a staging trim the kept receipt's
  read and its vault entry equal the result's; with staging whole it keeps the
  read and names no other copy.
- `Repository.Tests/RestoreBreadthTests`, `Repository.Tests/OnlineOnlyCaptureTests`,
  `Repository.Tests/RestoreResumeTests`, `Repository.Tests/RestoreMetadataHonestyTests`
  and `Repository.Tests/RestoreWithinAFileTests`: the schema pins. The last three
  were missed at first and failed in CI at 12, which is what a pin is for.

Eight mutants were run against the code as it stands, and all were killed:

1. The receipt kept without the run's read.
2. The receipt kept without the copies.
3. A copy kept without its bytes.
4. A copy kept without its blobs.
5. An empty list kept for no copy.
6. The schema left at 12.
7. A run that counted nothing writing null.
8. A copy kept under another wire name.

## Amendment 7 (2026-12) — the kept-receipts listing says what each run read

**Context.** Amendment 6 has the service's receipt keep what its run read. It
records as not done that the listing of kept receipts says so. That listing,
`restore receipts` on the command line and the console's Maintenance card, is
where a person looks back over the runs that went before. It counted what each
run did with its files and said nothing of what it read. A person checking a
month's restores against a bill had to open each receipt's file.

**Decision.**

- **The listing carries it at contract 1.106.** `RestoreReceiptDescriptor`
  gains `read_bytes`, additively, as the run's receipt keeps it. It is null
  where the receipt kept none, as a direct-mode run's and one kept before
  receipt schema 13 do not, and from a service before 1.106. Null is not
  nothing read.
- **Both surfaces say it after the counts.** `restore receipts` adds
  `; read 9216 byte(s)` after a run's counts, and after the files it restored
  as the version backed up before. It does so for a folder of receipts and for
  a paired service's listing alike, and `--json` carries `read_bytes`. The
  console's Maintenance card adds `; read 3.0 MiB`, in its own byte units.
- **A receipt that kept no figure adds nothing.** Neither surface prints a
  nought for it.

**Consequences.**

- Each past run's read is on its line beside its counts. In the service's
  tests the listed figure equals the run's own result.
- A 1.106 client reading an older service's listing says nothing of the
  figure, as it says nothing for a receipt that kept none.

**What this does not do.**

- **List each copy's share.** The listing gives the total. Each other copy's
  blobs and bytes are read from the receipt itself, as `copies_read`.

  > **2026-12 ([Amendment 9](#amendment-9-2026-12--the-kept-receipts-listing-names-the-copies-each-run-read-from)).** The listing names each copy with what it gave, at contract 1.107.
- **Meter direct mode.** As under Amendment 6, a restore the command line runs
  without a service keeps no figure, and its line says nothing of it.

  > **2026-12 ([Amendment 8](#amendment-8-2026-12--a-direct-mode-restore-says-what-it-read)).** It keeps one now, and its line says it.

**Built:** contract 1.106 (`Api/Results.cs`, `Api/ContractVersion.cs`),
`Agent/ServiceCommandHandler` (the service's listing),
`Cli/RestoreReceiptReport` (a folder's listing, a service's listing and
`--json`), and the console's Maintenance card. Five tests failed first, with
the contract's pin, as compile errors against the field that did not exist:

- `Api.Tests/ConfigurationContractTests`: the wire name, and a pre-1.106
  answer read as saying nothing.
- `Cli.Tests/RestoreReceiptsVerbTests`: a folder's receipt with the figure
  says it, in text and in `--json`, and one without says nothing; through a
  paired service the figure follows the files restored as an earlier version.
- `Web.DomTests/RestoreReceiptsDomTests`: the row says it in the console's
  units, and the row whose receipt kept none says nothing.
- `Hosts.Tests/RestoreReadAroundTests`: a restore through the service is
  listed with the figure its result gave.

Nine mutants were run against the code as it stands, and all were killed:

1. The service's listing dropping the figure.
2. The command line's reading of a folder dropping it from `--json`.
3. A folder's line passing no figure.
4. A service's line passing no figure.
5. The command line printing a nought where the receipt kept none.
6. The console printing a nought where the receipt kept none.
7. The console printing the raw byte count, not its units.
8. The console never printing it.
9. The contract left at 1.105.

## Amendment 8 (2026-12) — a direct-mode restore says what it read

**Context.** Amendments 5 to 7 have a restore through the service say what it
read, keep it in its receipt and list it. Amendments 6 and 7 record as not
done that a restore the command line runs without a service does the same.
Direct mode reads the same repository through the same reader and keeps a
receipt in the same folder. Its line in the listing said nothing of what it
read, which is not nothing read.

**Decision.**

- **The run meters its store at its edge, as the service does.** One meter
  goes on the store the run restores from, before anything reads it. The
  reader reads through it, and so do the checks made before a byte is
  written: whether a folder would open a file wider, whether the run fits,
  and the earlier-version probe.
- **The run says it, and its receipt keeps it.** `restore` prints
  `read: N byte(s)`, counted once the run has read its last, and stamps the
  same figure into the receipt as `read_bytes`. Direct mode opens no other
  copy, so it prints no copies' line and the receipt holds no `copies_read`.
- **No contract change.** Direct mode answers in the command line's own
  process, and the receipt's fields have been there since schema 13.

**Consequences.**

- A direct-mode run's read sits beside its plan's as a service run's does.
  In the command line's tests a restore of two files whose plan read
  202 330 bytes read 202 834. The two differ for the reasons Amendment 5
  gives, within the hundredth the test allows.
- `restore-receipts` lists a direct-mode run's read as it lists a service
  run's, after its counts.

**What this does not do.**

- **Meter the plan.** As under Amendment 5, a plan's read is worked out from
  the catalogue, and what its own probe reads is counted nowhere.

**Built:** `Cli/OperationGateway` (direct mode's restore: the meter, the line
and the receipt's stamp). One test failed first, saying no read at all:

- `Cli.Tests/RestoreReceiptDirectTests`: a run says what it read, within a
  hundredth of its plan's figure and with no copies' line; its receipt keeps
  the same figure and names no other copy; and `restore-receipts` lists it.

Six mutants were run against the code as it stands, and five were killed:

1. The reader reading the store unmetered.
2. The receipt kept without the figure.
3. The receipt kept with a nought.
4. The line not printed.
5. The store metered twice.

The sixth, the earlier-version probe reading its store unmetered, survives,
as it does for the service under Amendment 5: what the probe reads falls
within the hundredth the test allows between a run and its plan.

## Amendment 9 (2026-12) — the kept-receipts listing names the copies each run read from

**Context.** Amendment 7 has the kept-receipts listing say what each run read
in all. It records as not done that the listing says which of the set's other
copies gave part of it. A run that read around damage, or around a staging
archive trimmed since the backup, read most of its bytes from a destination.
Where that destination is a cloud store, that share is what the provider bills.
The receipt has kept it since schema 13, but a person could see it only by
opening the receipt's file.

**Decision.**

- **The listing carries it at contract 1.107.** `RestoreReceiptDescriptor`
  gains `read_from`, additively, from the receipt's `copies_read`: each copy's
  `name`, `blobs` and `read_bytes`, the shape a run's own `read_from` has had
  since 1.104. It is null where the run read from no other copy, where the
  receipt kept none, and from a service before 1.107.
- **Both surfaces say it after the read.** `restore receipts` adds each copy's
  bytes to the read: `; read 9216 byte(s), 8192 of them from vault, 512 from
  offsite`. This holds for a folder of receipts and a paired service alike,
  and `--json` carries `read_from`. The console's Maintenance card does the
  same in its own byte units: `; read 3.0 MiB, 2.0 MiB of it from vault`.
- **The store the run restored from is the rest.** Neither surface names it.
  Its share is the read less the copies'.

**Consequences.**

- Each past run's line says how much of its read came from each destination.
  In the service's tests a restore after a staging trim is listed naming the
  vault, with the blobs and bytes its own result gave.
- A run that read from no other copy is listed as before, and so is every run
  from an older service.

**What this does not do.**

- **Name the store the run restored from.** As under Amendment 5, the
  listing names no own store, so its share is still found by subtracting.

**Built:** contract 1.107 (`Api/Results.cs`, `Api/ContractVersion.cs`),
`Agent/ServiceCommandHandler` (the listing), `Cli/RestoreReceiptReport` (a
folder's listing, a service's listing and `--json`), and the console's
Maintenance card. Five tests failed first, with the contract's pin, as compile
errors against the field that did not exist:

- `Api.Tests/ConfigurationContractTests`: the wire names, and a pre-1.107
  answer read as naming no copy.
- `Cli.Tests/RestoreReceiptsVerbTests`: a folder's receipt names two copies
  with their bytes, in text and in `--json`; through a paired service one copy
  is named, and a run that read from none says only its total.
- `Web.DomTests/RestoreReceiptsDomTests`: the row names two copies in the
  console's units.
- `Hosts.Tests/RestoreReadAroundTests`: after a staging trim the listing
  names the vault as the run's result did; with staging whole it names no
  copy.

Nine mutants were run against the code as it stands, and all were killed:

1. The service's listing naming no copy.
2. The command line's reading of a folder naming no copy.
3. The command line's line dropping every copy but the first.
4. The command line's line saying "of them" for every copy.
5. A service's line passing no copy.
6. The console dropping the copies.
7. The console saying "of it" for every copy.
8. The console printing a copy's raw byte count, not its units.
9. The contract left at 1.106.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-09 | Accepted | Built tests first (the reader, the receipt, the service, the contract, the CLI and the console), with each rule's removal confirmed to turn exactly its tests red: a named source read around, the findings dropped, the plan blind to the copies, and a failed location taken for damage at a copy or at the own store. Amends ADR-0034 §6 |
| 2026-09 | Accepted (related) | [ADR-0076](0076-damage-is-traced-to-what-needs-it.md): the notice a restore raises for damage it found names the files and snapshots the damage reaches, and the pair it fails is failed for that damage alone. `Agent/ServiceCommandHandler` |
| 2026-10 | Amended | [ADR-0095](0095-the-staging-archive-heals.md) amends §7: damage a restore reads around in the staging archive is recorded for the staging archive's sweep, which repairs it from the set's destinations on the next pass. `Agent/ServiceCommandHandler`, `Application/StagingSweepStore`; `Hosts.Tests/RestoreReadAroundTests` |
| 2026-10 | Amended (§5) | A blob that goes from the own store while the run reads it is passed over as not held, not damaged, and no longer ends the run ([ADR-0172](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md)). `Repository/RepositoryReader`; `Repository.Tests/RestoreBesideCollectionTests` |
| 2026-10 | Amended (§5) | "Not held" covers a blob that goes from another copy while the run reads around to it, too ([ADR-0172 Amendment 1](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-1-2026-10--at-another-copy-too)). `Repository/RepositoryReader` |
| 2026-10 | Amended (§5) | With no copy to read it from, a record whose blob the own store does not hold fails as not held, not as a format violation ([ADR-0172 Amendment 2](0172-a-blob-that-goes-while-a-restore-reads-it-is-one-the-store-no-longer-holds.md#amendment-2-2026-10--a-record-no-store-holds-fails-as-not-held)). `Repository.Packing/RecordReadResult`, `Repository/RepositoryReader` |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--a-plan-names-the-copies-that-serve-it): a plan says how many blobs its run opens and names each other copy it reads from, with how many of them each serves, at contract 1.102. `Restore/FirstHolderStore`, `Restore/RestoreBlobSet`, `Agent/ServiceCommandHandler`, `Cli/RestorePlanReport`; `Repository.Tests/ReadAroundTests`, `Hosts.Tests/RestoreReadAroundTests` |
| 2026-12 | Amended | [Amendment 2](#amendment-2-2026-12--the-consoles-wizard-names-the-copies-too): the console's restore wizard names the copies a plan reads from, with how many blobs each serves. `Web/wwwroot/app.js`; `Web.DomTests/RestoreWizardDomTests` |
| 2026-12 | Amended | [Amendment 3](#amendment-3-2026-12--a-plan-says-how-much-of-its-read-each-copy-serves): each copy a plan reads from is given with how many of the plan's read bytes it serves, at contract 1.103, on the command line and in the console. `Restore/RestoreBlobSet`, `Restore/FirstHolderStore`, `Agent/ServiceCommandHandler`, `Cli/RestorePlanReport`; `Repository.Tests/ReadAroundTests`, `Hosts.Tests/RestoreReadAroundTests`, `Cli.Tests/GatewayRestoreReportTests`, `Web.DomTests/RestoreWizardDomTests` |
| 2026-12 | Amended | [Amendment 4](#amendment-4-2026-12--a-run-says-what-it-read-from-each-copy): a restore's run says what it read from each of the set's other copies, the blobs it served and every byte its store gave the run, at contract 1.104, on the command line and in the console. `Repository/ReadMeteredStore`, `Repository/RepositoryReader`, `Agent/ServiceCommandHandler`, `Cli/OperationGateway`; `Repository.Tests/ReadAroundTests`, `Hosts.Tests/RestoreReadAroundTests`, `Cli.Tests/GatewayRestoreReportTests`, `Web.DomTests/RestoreWizardDomTests` |
| 2026-12 | Amended | [Amendment 5](#amendment-5-2026-12--a-run-says-how-many-bytes-it-read-in-all): a restore's run says every byte its stores gave it, the store it restores from and each other copy alike (contract 1.105). |
| 2026-12 | Amended | [Amendment 6](#amendment-6-2026-12--a-kept-receipt-says-what-its-run-read): the service's receipt keeps what its run read, in all and from each other copy (receipt schema 13). |
| 2026-12 | Amended | [Amendment 7](#amendment-7-2026-12--the-kept-receipts-listing-says-what-each-run-read): the kept-receipts listing says what each run read, as its receipt keeps it, on the command line and in the console (contract 1.106). |
| 2026-12 | Amended | [Amendment 8](#amendment-8-2026-12--a-direct-mode-restore-says-what-it-read): a restore the command line runs without a service meters its store, says what it read and keeps it in its receipt. |
| 2026-12 | Amended | [Amendment 9](#amendment-9-2026-12--the-kept-receipts-listing-names-the-copies-each-run-read-from): the kept-receipts listing names each other copy a run read from, with the bytes it gave, on the command line and in the console (contract 1.107). |
| 2026-12 | Amended (related) | [ADR-0233 Amendment 14](0233-every-set-ships-straight-to-its-destinations.md#amendment-14-2026-12--the-staging-archives-sweep-is-removed) withdraws [ADR-0095](0095-the-staging-archive-heals.md)'s amendment of §7: damage a restore reads around in a staging archive is said in the run's answer and receipt, and kept for no repair, since nothing sweeps a staging archive |
