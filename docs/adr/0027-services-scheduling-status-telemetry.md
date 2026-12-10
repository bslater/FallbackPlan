# ADR-0027 — Push-2 service shapes: scheduling, job-state store, status model, instrumentation

**Status:** Accepted
**Date:** 2026-08
**Requirements:** NFR-OPS-001, NFR-OPS-002, NFR-PRIV-001, NFR-PRIV-002, NFR-TIME-001
**Related:** [architecture 10](../architecture/10-observability.md), [architecture 11 §3](../architecture/11-solution-structure.md#3-local-state-separation), [phase-1 plan](../phase-1-execution-plan.md)

---

## Context

Phase-1 push 1 delivered the capture and restore core. Push 2 adds the
service layer — an Agent that runs backups on a schedule, the user-level
status model of architecture 10 §1, and production instrumentation — and
the planning survey flagged three shapes as unspecified: schedule
semantics with missed-run behaviour, where the job-state store lives in
the three-way local state split, and the OpenTelemetry instrument surface
with its privacy bounds. Under the standing rule — every gap is a flagged
decision, never a silent choice — each is pinned here before the first
service byte exists.

A structural decision rides along: the service logic lands in
**`FallbackPlan.Application`** (the use-case layer architecture 11 §1 has
reserved from the start), with **`FallbackPlan.Agent`** as a thin host
process. The client configuration and durable-state types move from the
CLI into Application so the CLI and the Agent share one implementation;
the CLI keeps its behaviour unchanged.

## Decisions

### 1 Schedule semantics and missed runs

A backup set's `schedule` is one of two forms, parsed strictly:

| Form | Example | Meaning |
|------|---------|---------|
| `every <n><unit>` | `every 4h`, `every 30m` | Interval, anchored to the last **completed** run of that set |
| `daily at <HH:mm>` | `daily at 02:30` | Once per local calendar day at that local time |

Rules:

- **Next-run derivation is pure**: `Schedule.NextRun(lastCompleted, now)`
  is a function of its arguments, unit-testable without a clock
  (NFR-TIME-001: no correctness property depends on wall time — a wrong
  clock mis-times a backup; it never corrupts one).
- **Missed runs coalesce to exactly one catch-up run.** If the Agent was
  off through five scheduled times, it owes one run at start-up, not
  five. A backup is idempotent state capture, not an event log; a
  backlog storm after two offline weeks would be all cost and no
  information.
- **One run per set at a time.** A run that overlaps its own next
  scheduled time simply defines the new anchor when it completes;
  nothing queues.
- An empty or absent `schedule` means manual-only — the Agent skips the
  set and says so.

#### Amendment (2026-08): the rules under a pass that ticks, a pool, and a save that backs up

[ADR-0047](0047-backup-pool-and-priorities.md) leaves the schedule grammar
and coalescing untouched and changes what enforces the third rule and what
"nothing queues" covers. **One run per set at a time** was structural while
the pass was serial; a pass now ticks during long captures and during
transfers (the pass no longer awaits its fan-out inline), so the rule is
enforced explicitly — a set whose most recent journal row is unsettled and
still active in the queue is reported `already-running`, never double-queued.
The enforcement sits inside the enqueue itself, so a manual trigger and the
save-time first backup obey the same rule as the pass (ADR-0047
Amendment 3).
"Nothing queues" still holds for *schedule-owed* runs, but no longer
describes every capture: **saving a new set queues its first backup at
once**, and a set gaining a destination queues that destination's seed
(ADR-0047 §5) — a person clicking Save is asking for a backup, not a
schedule entry. The §4 status model also gained a live state this record
predates: a run suspended for a higher-priority one reports `Paused` and
resumes unattended (ADR-0047 Amendment 1); it is in-flight, not settled, and
anchors nothing.

#### Amendment (2026-12): a set's next run reads the ledger its last run left

One run per set at a time held for the run's job, and its job settles before
the run has closed its books: a run that ships straight marks its job
complete, and only then does its ship sink record in the ledger which
destinations took the run. A settled job lets the set's next run begin. A
next run that opened its books in between read each destination's last
success as older than the last completed run, skipped it as having missed a
run ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md) §3),
and, with no other destination, failed with nowhere to write. Windows CI
caught it once, three backups of one set asked for back to back.

So a run now holds the set's books, `ServiceRuntime.RunBooks`, from before
its ship sink opens until the sink has recorded where the run went, and the
next run of the set waits for them before it opens its own. Its job is
reported when it settles, as before: a run's report does not wait on the
close, which [Q33](../open-questions.md#q33--what-does-a-run-report-when-its-only-peer-refuses-at-the-close)
kept as built. The sink is the set's archive's, one for every run of the
set, so its books are one run's at a time as well.
`Hosts.Tests/RunBooksTests` holds a run's close open after its job settled,
starts the next run, and finds it waiting and then writing to the
destination the first reached; without the books it failed as CI did, and a
run that let them go as soon as it took them failed it too.

The full Hosts.Tests run then found the same refusal by a second road. A sync
carries the clock of the run that queued it, and a run a person asks for
queues one sync per destination once it commits. Such a sync can finish
after a later run of the set has recorded its own success, and the ledger
took its stamp as the destination's last success, moving it back to before
the later run; the run after that skipped the destination as having missed
one. A sync that finishes late takes nothing back from the destination, so
`DestinationSyncStore.RecordSuccess` now keeps the later of the two stamps,
as it already kept the higher synced sequence.
`Application.Tests/DestinationSyncStoreTests` records a success stamped
before the last and finds the last kept, and `Hosts.Tests/RunBooksTests`
runs an earlier run's sync after a later run and finds the next run writing
to the destination; both failed before.

#### Amendment (2026-08-05): the arithmetic moves to a shared library

The grammar above is unchanged and the rules still hold; what changed is
who computes the occurrences. `Schedule` originally derived them inline,
and that hand-rolled arithmetic shipped a defect: the daily branch mixed
the argument's own clock with a machine-timezone conversion, so it was
correct on a UTC machine and wrong by a day on any other — the exact
class of failure a purity rule exists to prevent, and one that a
UTC-only CI matrix could not see.

`Schedule` now delegates to
[`Bodu.Globalization.Recurrence`](../bodu-recurrence-requirements.md),
adopted against a written requirements statement:

| Form | Backed by | Why that type |
|------|-----------|---------------|
| `every <n><unit>` | `AnchoredInterval` | The series `anchor + k·interval`, which cron and RRULE cannot express — our anchor is the last completed run, not a calendar position |
| `daily at <HH:mm>` | `CronExpression` (`<m> <H> * * *`) | Calendar-aligned time of day, in the offset the caller supplies |

Due-ness becomes one comparison against the previous occurrence, which
is what keeps the coalescing rule structural rather than arithmetic: the
answer is a boolean about a single instant, so five slept-through times
cannot become five owed runs.

The grammar stays FallbackPlan's, deliberately. The library could accept
raw cron or RRULE text directly, but a schedule is a user-facing promise
about their backups; `daily at 02:30` is a promise a person can check,
and `30 2 * * *` is not. Richer forms (weekly, monthly, explicit cron)
are now cheap to add and are not added here — this amendment records an
implementation swap with no behaviour change, proven by the schedule
tests passing unchanged, in three timezones.

The dependency is admitted under [ADR-0019](0019-third-party-dependency-policy.md)
on the strength of its own purity guarantee — the library's test suite
scans its compiled assembly for wall-clock and timezone APIs and fails
if it finds any — and is pinned to the Application project by
`DependencyRuleTests.Only_Application_may_reference_the_recurrence_engine`,
with the canary that the reference exists.

### 2 The job-state store

Job state is a **client-domain JSON journal in the state directory**
(`jobs.json`, beside `state.json`), holding the architecture 10 §3 state
machine per run: identity, set, timestamps, state transitions, and the
terminal outcome with its failure class.

Placement rationale, against the 11 §3 three-way split: job state is not
rebuildable from the repository (the repository records snapshots, not
attempts), so it cannot live in the catalogue — but its **loss is
tolerable**: resumability belongs to the engine (spool checkpoints and
the intent journal), never to this file. Losing `jobs.json` loses
history and the schedule anchor — the next Agent pass runs one catch-up
backup and rebuilds the anchor. It is therefore durable-local-state
*adjacent* but its own file, so corruption or deletion of job history
can never touch device identity.

> **Amended 2026-08 ([ADR-0049](0049-service-lifecycle-hygiene.md)):** the
> journal is reconciled at every service start — a row left unsettled by a
> stop, a kill, or a faulted run is landed on `FailedRecoverable` with a
> notice raised, so no row ever claims to run in a process that is not
> running it.

`FailedRecoverable` and `FailedPermanent` stay separate states end to
end (10 §3): the first is retried by the Agent on the next pass, the
second is surfaced and never silently retried.

### 3 Instrumentation: in-box OpenTelemetry API, exporters deferred

Instrumentation uses **`System.Diagnostics.Metrics.Meter` and
`ActivitySource`** — the .NET OpenTelemetry instrumentation API that
ships in the BCL. Any OTLP/Prometheus exporter attaches from the host
process later; **no exporter packages enter the tree now**, keeping the
ADR-0021 committed-feed surface unchanged and the dependency review
honest (a collector stack is not something to vendor as a side effect
of a scheduling commit).

Meter name: `FallbackPlan.Engine`. Instruments (10 §2, NFR-OPS-001) —
snake-cased under a `fallbackplan.` prefix, units in UCUM:

| Instrument | Kind | Unit | What |
|------------|------|------|------|
| `fallbackplan.scan.files` | counter | `{file}` | Files scanned, attribute `outcome`: `captured` \| `reused` \| `failed` |
| `fallbackplan.scan.bytes` | counter | `By` | Logical bytes scanned |
| `fallbackplan.archive.bytes_logical` | counter | `By` | Bytes presented to segmentation |
| `fallbackplan.archive.bytes_stored` | counter | `By` | Bytes actually written after reuse + compression — dedup/compression ratios derive from the pair |
| `fallbackplan.archive.segments` | counter | `{segment}` | Segments produced, attribute `reused`: `true` \| `false` |
| `fallbackplan.blob.sealed` | counter | `{blob}` | Blobs sealed, attribute `class`: `data` \| `meta` |
| `fallbackplan.blob.fill_fraction` | histogram | `1` | Fill fraction at seal — the request-amplification canary (10 §2) |
| `fallbackplan.store.requests` | counter | `{request}` | Provider requests, attribute `operation`: `put` \| `get` \| `list` \| `delete` |
| `fallbackplan.catalogue.lookup_duration` | histogram | `us` | Path/dedup lookup latency (NFR-PERF-004/010) |
| `fallbackplan.publication.duration` | histogram | `s` | Steps 1–9 wall time per snapshot |
| `fallbackplan.catalogue.projection_duration` | histogram | `s` | Step 9's wall time per snapshot published with a live catalogue: what was published projected into it |

> **Amended 2026-12 ([ADR-0229](0229-small-files-are-archived-several-at-a-time.md) Amendment 2).**
> The table gains `fallbackplan.catalogue.projection_duration`, with no
> attributes, so nothing changes against the allowlist below. It was added
> for a publish of many small files: after the walk, 18 to 19 % of the
> publication went to updating the live catalogue on one thread. With only
> the publication's whole time, that share could be found only with a
> profiler. A publish without a catalogue records none.

**Privacy bound (NFR-PRIV-002), enforced by test:** the attribute
allowlist above is exhaustive — `outcome`, `reused`, `class`,
`operation`. No instrument ever attaches a path, filename, repository
identifier, snapshot identifier, destination endpoint, or anything
derived from file content. An automated assertion enumerates every
emitted measurement's attributes against the allowlist; a new attribute
fails the build until it is added here *and* judged against
NFR-PRIV-002.

Activities (tracing) use source `FallbackPlan.Engine` with spans
`backup`, `scan`, `publish`, `restore` — same attribute discipline.

### 4 The status model

`FallbackPlan.Application` implements the architecture 10 §1.1
vocabulary as a closed enum — `Captured`, `Protected`, `Replicated`,
`Verified`, `PolicyCompliant`, `Degraded`, `Unrecoverable` — with the
two never-merge rules (NFR-OPS-002) enforced by construction: derivation
returns the full per-destination detail, and any summary is computed
from it, never stored beside it.

> **Amended (2026-08):** `Replicated` and `PolicyCompliant` were retired
> from the enum — neither was ever emitted by the deriver, and a normative
> vocabulary with dead entries invites drift. Their wire numbers stay
> reserved. The vocabulary as it stands, and the console's five-word
> glance layer over it, are normative at
> [10 §1.1](../architecture/10-observability.md#11-states-must-be-distinguishable);
> NFR-OPS-002 was amended to match.

Phase-1 derivation, honest about its inputs: with a single local
destination, a backup set whose latest snapshot committed is `captured`
— and is reported `protected` **only** when the store demonstrably sits
in a different failure domain than the source (different volume/device
by identity comparison; same device is never `protected`, per PT-8).
`degraded` when the destination is unreachable or `check` reported
findings; `unrecoverable` only from a damage report naming required
objects with no readable copy. `verified` carries coverage and age from
the recorded verify runs, never a bare tick (10 §1.2). The fuller
states (`replicated`, `policy-compliant`) activate with multi-destination
replication in a later phase; the vocabulary and derivation seams exist
now so the UI never has to re-learn the words.

#### Amendment (2026-08): the derivation gains its destination axis

That later phase is [ADR-0034](0034-hub-and-spoke-destinations.md), and the
promise above is called in: the derivation's input becomes **per set, per
configured destination** — reachability, sync state, declared failure domain,
last success — and the single-destination booleans retire. The vocabulary does
not change; what changes is what earns each word. `Captured` is commit to the
set's staging archive. `Protected` requires at least one destination outside
the source's failure domain **in sync** — staging never counts
([ADR-0018 Amendment 1](0018-replica-failure-domains.md)). Every destination
behind, unreachable or refusing is `Degraded`, with the per-destination reason
carried, not summarised away.

> **Amended by [ADR-0050](0050-completed-run-record-and-drill-down.md)
> (2026-08).** The reason clause was unmet on the most common `behind` of
> all: the demotion the derivation itself decides — a destination whose last
> sync predates the set's last completed backup — carried no reason, because
> the ledger's error text is nulled by every success. Since ADR-0050 every
> such demotion states its cause in the row's detail (so the existing
> warning template carries it to every client), and contract 1.22 adds the
> machine cause code plus the compared `last_completed_at` operand to the
> wire. The catch-up window is named as the self-healing transient it is
> ([ADR-0035 §8](0035-destination-fitness.md)'s warning semantics), never a
> bare "behind".

> **Amended again by ADR-0050's 2026-08 amendment.** "Behind" for the
> catch-up window alone no longer degrades the set: the destination holds
> the previous backup, so the badge keeps the protection that copy earns
> while the warning and the wire reason still name the laggard. Degraded
> remains every reported fault, unreachable or failing destination,
> never-synced pair and owed seed.

A destination kind the schema accepts but the
runtime cannot serve yet reports as exactly that — a stated incapacity, not a
failure. The never-merge rules hold at the same single derivation site, which
is the point of having one: the matrix is the truth and every roll-up is
computed from it in front of the reader.

With destination verification built
([peer-protocol 04](../../specifications/peer-protocol/04-verification.md)),
`verified` is earned the same per-destination way: the repository-level
verification input this ADR sketched was never produced in practice and is
replaced by per-destination stamps from the sync ledger — when bytes were
last proven, how many ranges of how many eligible objects, and the highest
publication sequence the sample covered. The roll-up says `verified` only
for a destination that is in sync, outside the machine's failure domain
([ADR-0018 Amendment 2](0018-replica-failure-domains.md)), and whose proof
covers what its last sync delivered; the claim carries the real coverage
fraction and its date, never a bare tick, exactly as §4 required.

#### Amendment (2026-08): a warning class that does not move the state

§4 kept the derivation a pure function of observed facts, and deliberately gave
it no clock. That was right, and it had a consequence nobody had noticed: age
could not enter the derivation at all, so a destination proved on day 1 and one
proved on day 400 read identically.

The fix does not give `Derive` a clock. The age arrives as a number on the
destination row, alongside the per-kind bound it is compared against, computed
where the row is built ([ADR-0035 §7](0035-destination-fitness.md)) — so the
derivation stays a function of plain values and gains no new axis of test
surface on a signature this section makes normative.

What it adds is a **warning class that does not move `ProtectionState`**. An
overdue proof, an address that cannot work, a convergence filter that could not
be computed: each is named in the warnings and none of them changes the word. A
state that means two different things is worse than a warning that means one,
and an old proof is still a proof.

This also fixes the boundary between the two channels §4 left implicit. A
condition recomputed on every derivation is a **warning** and therefore
self-clearing; a finding that must survive being ignored is a **notice** and
persists until acknowledged. The notice store gained the ability to resolve an
entry for that rule to be usable — without it, every transient condition became
a permanent nag — and now refreshes a re-raised notice's message, which it had
documented and not done.

## Consequences

### Amendment (2026-08): the peer-host model is superseded

This ADR made the CLI and the Agent **peer hosts** over a shared `Application`
library, each opening the repository and the state directory. That was right
for a world where one process ran at a time and exited.

It does not survive a service that runs continuously. Two processes sharing a
state directory share a writer identity, and therefore the single monotonic
gapless sequence space architecture 04 §2 requires — with consequences up to
and including a write intent reported durable when it was never written, and
void deltas published for sequence numbers another process is still using.

[ADR-0028](0028-service-boundary-and-deployment-topologies.md) supersedes the
peer-host arrangement: the service holds the writer role exclusively and the
CLI becomes a client, keeping a direct mode for when no service is running.
**Everything else in this ADR stands** — the schedule semantics, the job-state
journal, the status model and the instrumentation are unchanged, and the
Application layer they live in is exactly what the service now hosts.

- The Agent stays a thin host; every service behaviour (schedule
  arithmetic, job-state transitions, status derivation) is a pure,
  tested function in Application.
- No new package identities for instrumentation — that remains in-box.
  Exporter wiring is a host concern for the phase that ships a UI or ops
  deployment. Scheduling since took one identity,
  `Bodu.Globalization.Recurrence`, per the amendment to §1: the original
  "no new package identities" claim covered this ADR as first written and
  no longer holds for the schedule arithmetic.
- Missed-run coalescing means the Agent's first act after downtime is
  one incremental backup — bounded work, and exactly what the user
  wants after reopening a laptop.
- Job history is deliberately sacrificial; anything that must survive
  belongs to the engine's journal or the repository itself.

### Amendment (2026-09): "exporters deferred" is now a property of the build, not of nobody having added one

§3 deferred the exporter and §3's privacy bound was enforced by test from the
start — but only for NFR-PRIV-**002**, the attribute allowlist, which is a
statement about what an *enabled* exporter would carry. The stronger claim
beside it, NFR-PRIV-001's "no telemetry shall leave the device without explicit
opt-in", had no falsifier at all. Its own acceptance criterion said "default
build transmits nothing; verified by network capture", and no suite performed
one. [architecture 10 §5](../architecture/10-observability.md#5-telemetry)
states the posture in as many words — *"a backup product is trusted with the
shape of a person's entire life; the default is that it tells nobody anything"*
— and that sentence rested on the absence of a commit.

It is now two tests, and they answer different questions.

**The build contains no means.** `ArchitectureTests/TelemetrySilenceTests`
holds four rules over every assembly under `src/`: no HTTP client anywhere —
globally, with no allowlist, because nothing in this product speaks HTTP
outbound and there is therefore nothing to exempt; outbound capability confined
to the five assemblies that are the peer protocol and the loopback IPC, each
named with what it is for; no `MeterListener` and no `ActivityListener`, which
is this section's own loophole made checkable — an instrument nobody subscribes
to tells nobody anything, and a listener is the line that changes that without
a package reference appearing anywhere; and the twelve packages the product
ships pinned as a **set**. The set is pinned rather than a pattern prohibited
because the thing being defended against has no pattern: an update check, a
crash reporter and a usage beacon share no name, only the fact that somebody
added a dependency.

> **Amended 2026-10 ([ADR-0091](0091-an-s3-compatible-destination.md)).**
> The first rule now has an allowlist of one: `Storage.S3`, which speaks the
> S3 API to the endpoint a person declares for a destination, over the
> platform's HTTP client. The rule changed visibly, as it said it would have
> to. What keeps the allowance narrow is in the same file: the assembly opens
> no socket of its own, depends on the store contract alone, is composed only
> by the service, and loses its place when it stops using HTTP. The default
> run below is unchanged; it backs up to a local path and makes no HTTP
> request.

> **Amended 2026-12 ([ADR-0072 Amendment 3](0072-snapshot-based-capture.md#amendment-3-2026-12--the-helper-and-its-boundary)).**
> The second rule names six owners. The sixth is `SnapshotHelper`, for its
> own boundary: a Unix domain socket at a path, or a named pipe, of this
> machine and never an address on a network. The agent's provider beside the
> probe opens nothing, and the agent dials for it, so the scanner gained no
> socket; `Domain` reads who holds a socket from the socket's handle, naming
> no network type.

> **Amended 2026-10 ([ADR-0093](0093-an-azure-blob-destination.md)).**
> The allowlist has two entries: `Storage.AzureBlob`, which speaks the Azure
> Blob API to the endpoint a person declares, joins on the same terms. The
> default run is still unchanged.

**And a default run transmits nothing.** `Hosts.Tests/DefaultBuildSilenceTests`
puts a default installation through setup, a backup to a local path, status,
snapshots, a restore and a retention pass — driven through the transport an
operator's terminal and the console actually use — inside a listener over the
runtime's own `System.Net.*` event sources, and asserts that nothing reached an
address on an IP network, resolved a host name or made an HTTP request.

Two things found by writing it, recorded so they are not re-derived. The
workload had to go through the real IPC: almost every suite in `Hosts.Tests`
drives the service by calling its command handler in process, which opens no
socket at all, so a capture around one of those would have recorded nothing and
proved nothing. Going through the loopback transport instead is both the
realistic shape and what lets the assertion be the sharper *no IP address*
rather than the weaker *no sockets*, with the run's own Unix-domain connects as
evidence that the instrument is recording. And the positive control earned its
place immediately: breaking the instrument by subscribing to a misspelled
source name left the silence assertion **passing** and only the liveness cases
red, which is exactly how a test of this shape lies.

**What this does not prove**, stated here rather than left to a reader: an
in-process listener sees what that process does. It is not a packet capture on
the host and it cannot see a child process. The structural half is the answer
to that — a build whose package list cannot grow in silence and whose libraries
cannot reach the network is what makes one observed run worth generalising from
— and it is why the proof row is **Partly proved** rather than Proved.

## Alternatives considered

**Cron expressions for `schedule`.** Familiar to the operators who already know
them, and wrong for this audience: the product's schedule is "every few hours"
or "overnight", and a five-field expression makes the common case expressible
in several ways and the uncommon case expressible at all. Rejected in favour of
the two strict forms of §1 — a grammar small enough that an error message can
state the whole of it.

**Replay every missed run after downtime.** The literal reading of a schedule,
and it produces a backlog storm after two offline weeks. Rejected because a
backup is idempotent state capture rather than an event log: five missed runs
and one missed run leave the repository in the same place, so four of them are
pure cost.

**Queue overlapping runs of the same set.** Rejected for the same reason. A run
that overruns its own next scheduled time has nothing to hand to a successor;
letting it define the new anchor when it completes is both simpler and what the
user meant.

**Keep the schedule arithmetic hand-rolled.** This was the original decision,
and the [amendment to §1](#amendment-2026-08-05-the-arithmetic-moves-to-a-shared-library)
records why it was abandoned: the daily branch mixed the argument's clock with
a machine-timezone conversion, so it was right on a UTC machine and a day wrong
everywhere else — invisible to a UTC-only CI matrix. Taking a dependency for
calendar arithmetic bought a library that is tested in timezones this project's
CI does not run in.

**A durable, transactional job history.** Rejected: it would make the Agent
own a second store with its own consistency obligations, to hold data that is
explicitly disposable. What must survive a crash belongs to the engine's
journal, and conflating the two would make the journal's guarantees harder to
reason about, not the history's stronger.

**Ship an OpenTelemetry exporter in the box.** Rejected for §3's reason: an
exporter is a deployment decision with a package identity and a network
destination, and the phase that ships a UI or an ops deployment is the phase
that can make it. The API is in-box so the instrumentation exists and costs
nothing until someone wires it up.

**Derive user-facing status directly from the job state machine.** Tempting,
because the states are right there. Rejected: `Running` is not `Protected`, and
a status model that says what the software is *doing* rather than whether the
user's data is *safe* answers a question nobody asked. §4 keeps them separate
for that reason.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Accepted | Schedule semantics with missed-run coalescing, the journal-backed job-state store, in-box OpenTelemetry API with exporters deferred, and the derived status model |
| 2026-08 | Amended (§1 ×2) | The due-ness rules restated for a pass that ticks during captures, a pool, and save-queues-first-backup (ADR-0047); the schedule arithmetic moved to the shared library both the service and the console read |
| 2026-08 | Amended (§4 ×2) | The status derivation gained its destination axis — one `DestinationStatus.Describe` both producers call — and a warning class that surfaces without moving the derived state |
| 2026-08 | Amended (Consequences) | The peer-host model superseded: peers are destinations under ADR-0030's pairing, not a second service shape |
| 2026-08 | Amended (§4) | The vocabulary standardised: never-emitted `Replicated` and `PolicyCompliant` retired with their wire numbers reserved, and the console gained the five-word glance layer over the derived states — both normative at 10 §1.1, NFR-OPS-002 amended to match, pinned by `Domain.Tests/ProtectionStateTests` and the console vocabulary pins |
| 2026-09 | Amended (§3) | "Exporters deferred" became a property of the build: no HTTP client in any `src` assembly, the network confined to five named owners, no `MeterListener` or `ActivityListener`, and the shipped package set pinned whole (`ArchitectureTests/TelemetrySilenceTests`); a default run is captured transmitting nothing (`Hosts.Tests/DefaultBuildSilenceTests`), which is NFR-PRIV-001's own acceptance criterion run rather than argued |
| 2026-10 | Amended (§3) | The HTTP rule gains an allowlist of one, `Storage.S3`, for the S3-compatible destination ([ADR-0091](0091-an-s3-compatible-destination.md)); the other three rules and the captured default run are unchanged |
| 2026-10 | Amended (§3) | The allowlist gains a second entry, `Storage.AzureBlob`, for the Azure Blob destination ([ADR-0093](0093-an-azure-blob-destination.md)), on the first entry's terms; the other three rules and the captured default run are unchanged |
| 2026-12 | Amended (§3) | The instrument table gains the live catalogue's projection time per snapshot, step 9 of the publication timed apart from the whole, for [ADR-0229](0229-small-files-are-archived-several-at-a-time.md) Amendment 2; it carries no attribute, so the allowlist is unchanged, and `Repository.Tests/EndToEnd/TelemetryPrivacyTests` holds that it fires once inside the publication's time and not without a catalogue |
| 2026-12 | Amended (§1) | A run holds its set's books from before its ship sink opens until the sink has recorded where the run went, so the set's next run, which may begin once this run's job settles, reads a ledger that holds this run's deliveries; the job is still reported when it settles. A destination's last success never moves back, so a sync an earlier run queued that finishes after a later run leaves the destination current. `Agent/BackupRunner`, `Agent/ServiceRuntime`, `Application/DestinationSyncStore`, `Hosts.Tests/RunBooksTests` |
| 2026-12 | Amended (§3, related) | The network rule gains a sixth owner, the snapshot helper, for its local socket or pipe ([ADR-0072 Amendment 3](0072-snapshot-based-capture.md#amendment-3-2026-12--the-helper-and-its-boundary)); the scanner and Domain stay off it, and the HTTP rule, the listener rule, the package pin and the captured default run are unchanged. `ArchitectureTests/TelemetrySilenceTests` |
