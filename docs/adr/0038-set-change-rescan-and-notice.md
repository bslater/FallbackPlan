# ADR-0038 — Set changes rescanned: the preview verb, the after-edit rescan, and the notice a backup resolves

**Status:** Accepted
**Date:** 2026-08
**Requirements:** FR-SVC-009, FR-SNP-002, FR-SVC-001, FR-SVC-006
**Related:** [ADR-0037](0037-configuration-over-the-command-contract.md), [ADR-0028](0028-service-boundary-and-deployment-topologies.md), [ADR-0029](0029-pipeline-and-service-concurrency.md), [ADR-0024](0024-include-exclude-rule-dialect.md), [ADR-0027](0027-services-scheduling-status-telemetry.md), [architecture 06 §4](../architecture/06-filesystem-capture.md#4-change-detection)

---

## Context

ADR-0037 gave the contract a configuration lifecycle, and left an honest gap
behind it: editing a set's root or rules was a validated atomic file write and
nothing more. The change *did* take effect — configuration is re-read every
pass, and every backup fully re-walks the source, so a rule change cannot be
missed — but silently. No rescan ran, nothing anywhere compared two snapshots
or a snapshot against the disk (deletion is implicit by absence, FR-SNP-002,
and nothing computed the absence), and the operator who just excluded a
subtree, or moved a root, learned what that meant only by reading the next
snapshot's listing by hand.

Two smaller facts sharpened the decision. The capture pipeline already
classifies every file each backup — reused, renamed, restated, captured,
failed — and throws the classification away (only a telemetry counter sees
it). And `run_backup`'s `full` flag was **silently dropped by the service**:
the handler never read it, so `--full` over the service or the web console
behaved as an ordinary incremental, while direct CLI mode honoured it — two
answers to one flag.

## Decision

1. **Contract 1.7 → 1.8, additive.** One new verb, `preview_set_changes`:
   walk the set's source now — under its saved root and rules or a draft's —
   and diff it against the set's latest snapshot. Counts are always exact;
   each bucket carries at most a capped sample of paths (default 20, cap
   200), because the result crosses the contract. Paths on the contract have
   precedent (`list_directory`, `browse_folders`); FR-SVC-005 bars content,
   not names.
2. **The classification is the publication's own.** The comparer
   (`Repository/SourceComparer.cs`) reuses the tree publisher's unchanged
   predicates verbatim (extracted, not copied), walks with the same scanner
   under the same compiled rules, and applies includes at the same NFC
   spelling — so what the preview reports and what the next backup decides
   are one judgement, not two implementations drifting apart.
3. **Deletion keeps its two honest faces apart.** A baseline file absent from
   the walk is `deleted` only while the rules would still capture it; a file
   the new rules stopped capturing is `no_longer_included`, even when it also
   left the disk — under the new configuration its absence is not a loss the
   next backup would see. A filter edit flagged as deletion would be a false
   alarm; a deletion flagged as a filter edit would be a missed one.
4. **A material edit rescans on its own.** When `upsert_backup_set` changes
   an existing set's root or rules, the answer is a `configuration_change`
   naming what changed, and — when the set has a last backup to compare
   with — a fire-and-forget rescan is queued on the reader lane. Its finding
   lands as **one durable notice per set** (`set-changed:{id}`, counts only),
   refreshed by later edits rather than piled, and **resolved by the next
   backup that completes for the set** — the moment the new settings are
   actually captured. Schedule and retention edits change when and how long,
   not what, and stay a plain acknowledgement.

   > **Amended 2026-10 ([Amendment 2](#amendment-2-2026-10-a-material-edit-backs-up-at-once)).**
   > The edit also queues a backup under the new settings at once, after any
   > run still capturing under the earlier ones, and only a run that captured
   > the current settings resolves the notice.
5. **`full` means full everywhere.** The flag is plumbed through the
   scheduler to the runner, which empties the parent list and the incremental
   baseline exactly as direct mode always did.
6. **Progress stays counts-only.** The per-job progress channel's privacy
   posture (no path ever rides it) is untouched: paths cross only as a
   command result the caller asked for; the automatic notice carries counts.
7. **The console never applies a material edit on one click.** Saving a
   root or rules change is two steps: the editor first runs the comparison
   and shows what the edit means — with an explicit warning, and a
   danger-styled Apply, when files the last backup holds would stop being
   included — and only the Apply in that step performs the upsert; Back
   returns to the editor with the draft intact. A comparison that fails
   (an unmounted new root, say) says so and still allows Apply, because
   refusing would make the honest case impossible. The gate is the
   client's: the contract stays one verb, so a script that knows what it
   is doing is not made to say so twice.

## Consequences

**Positive** — a configuration edit now answers with its meaning; the
flagged consequences of a filter change are computed by the engine that will
enforce it; the web editor previews a draft's rules against the real disk
before saving; `fallbackplan changes` answers "what changed since the last
backup" even when nothing was reconfigured; and the `full` discrepancy is
gone.

**Negative** — the preview is a full source walk on the single-worker reader
lane, so it queues behind a long restore and is priced like one; the baseline
loads one snapshot's leaf rows into memory (the same order the catalogue
itself holds); and three costs are recorded rather than fixed: a file
excluded in one snapshot and re-included later has no prior row to inherit
from and is captured as new with severed ancestry (manifests are immutable);
a root change reads as everything-deleted plus everything-new, which is the
honest answer by path; and a hand-edit of `config.json` bypasses the upsert
hook entirely — the accepted hand-edit posture, since the next backup applies
it regardless.

**Neutral** — the notice raised is prose in the existing store, surfaced by
`status`, the `notices` verb and the web console with no changes to any of
them; and a 1.7 client that upserts a material edit receives a
`configuration_change` it already knows how to decode.

## Alternatives considered

- **Diff inside the backup itself and report afterwards.** No new walk — but
  the answer arrives only after the next backup has already committed under
  the new rules, which is exactly too late for "is this edit right?".
- **Debounced live preview in the editor.** The 350 ms `validate_set_draft`
  pattern extended to the rescan. Rejected: a full tree walk per keystroke;
  the preview is a deliberate button instead.
- **Structured notices (typed payloads with per-file lists).** The notice
  record deliberately has no type or payload; growing one for this would
  re-litigate the store's shape for a finding the preview verb already
  answers better on demand.
- **Comparing policy-manifest hashes at pass time to catch hand-edits.** The
  snapshot already records its policy manifest, so drift detection is
  possible — but the pass applying the current configuration is the
  behaviour hand-editors rely on, and a notice about every hand-edit is
  noise nobody asked for. Recorded as the accepted gap.

## Amendment (2026-08): step two opens before the comparison answers

Decision 7 said the editor "first runs the comparison and shows what the edit
means", and the build read that as a gate: Save awaited the full source walk
before step two appeared. For exactly the edit the rescan exists for — a newly
added folder holding thousands of files — that walk is minutes long, so the
two-step ceremony degenerated into a spinner on Save (the 583,916 ms and
725,578 ms `preview_set_changes` calls in the 2026-08-25 service log are that
await), and an operator who gave up and closed the dialog left the walk
running for no audience.

Three changes, none to the contract:

- **The confirm panel opens at once**, stating the edit from the draft itself —
  folders added and removed, rule counts — because everything except the
  comparison is known locally. The comparison fills the open panel in when it
  arrives; until then the panel says the walk is running and that applying
  does not need it: the after-edit rescan (decision 4) is queued by the
  service on a material save regardless, and its findings land under Notices.
- **Apply never waits.** The ceremony's gate is the explicit second click, not
  the walk. A consequences report that has arrived is shown; one that has not
  is not a reason to hold the save hostage — the same posture decision 7
  already took for a comparison that fails outright.
- **Every preview the console starts is abortable, and superseded previews are
  aborted.** One walk in flight at a time; a newer edit, Back, Apply, or
  closing the dialog aborts it. The abort is real, not cosmetic: the console
  relays each request over its own service connection, and a connection's
  death now cancels its in-flight command (ADR-0028 amendment), so an
  abandoned preview releases the reader lane instead of leaving minutes of
  walking queued ahead of the save's own rescan.

## Amendment 2 (2026-10): a material edit backs up at once

The owner asked that a saved change to a set's sources, filters or exclusions
start a new scan that settles what needs to be backed up, or purged. Decision 4
queued a dry rescan and left the work to the next scheduled backup. Until that
ran, the set stood under settings no backup had captured, for as long as its
schedule said.

1. **The save queues a backup under the new settings at once.** A material
   edit, of the roots or the rules, queues a backup of the set as a person's
   request: ahead of scheduled work, not held by the background window, and
   followed by the set's fan-out like any backup a person asks for. A set that
   has never backed up gets its first backup the same way. The owner chose
   this over waiting for the window. Schedule and retention edits still queue
   nothing.
2. **A run under the earlier settings cannot stand in for it.** One run of a
   set at a time (ADR-0027 §1), and a run captures the settings it was queued
   with. When a run is queued or under way at the save, the backup the edit
   asks for follows it as soon as it settles, under the settings current
   then. Several edits during one run owe one run after it, not one each. The
   request is made under the scheduler's enqueue gate and taken under it when
   the run settles, so it cannot fall between the two.

   > **Amended 2026-12-14 ([Amendment 3](#amendment-3-2026-12--the-follow-up-is-owed-by-the-run-it-follows)).**
   > The request names the run under way, and only that run's settle takes
   > it. While any run of the set that settled could take it, an earlier run
   > still closing beside the one under way took it and let it go.
3. **The notice is about the settings, not the clock.** Each set's settings
   have a generation, which a material edit moves on, and a run captures the
   generation current when it was queued. Only a run that captured the
   current generation resolves the set-changed notice, so the run under way at
   an edit no longer clears the notice about that edit. The rescan raises or
   refreshes the notice only while its own generation is current and no run
   has captured it. A rescan that finishes after the backup, which a busy
   reader lane makes possible, therefore leaves nothing behind, and a rescan
   of settings already superseded stays silent. The generations live in
   memory: after a restart every run captures the configuration as it stands,
   which is what a standing notice is about.
4. **Purging stays with retention.** The owner chose that deleted files, and
   files the new rules stop capturing, leave the backup from the new snapshot
   on. Earlier snapshots keep them until retention prunes those snapshots, as
   before. Retention's deletions need the passphrase
   ([ADR-0055](0055-reclaim-authority.md)), so the service could not purge on
   its own in any case.

**Consequences.** A material edit costs a backup at once, which is what the
person asked for. The rescan and the backup both walk the source, the rescan
on the reader lane and the backup on the writer lane; the rescan keeps the
counts that tell deleted files from files the rules stopped capturing, which
the backup's own record does not. The contract is unchanged: the save's
answer was already prose, and now names the queued job or the run it follows.

## Amendment 3 (2026-12) — the follow-up is owed by the run it follows

Amendment 2 §2 kept the follow-up as a flag on the set, and whichever run of
the set settled next took it. Two runs of one set can be in the queue at
once. A run's journal row settles before the run has finished closing, while
its ship sink still records what it delivered, and a settled row lets the
set's next run begin (ADR-0027 §1). With the default pool of two, an edit
made while the next run was under way could find the run before it still
closing. That earlier run settled first and took the request. It then found
the run under way, which captures the settings from before the edit, and
let the request go. When the run under way settled, nothing was left to
take, and no backup under the new settings followed. Continuous integration
found it: both of `SetChangeTests`' tests of an edit during a run waited out
their two minutes for a following run that never began. That happened on
main's push runs at 2f346a1a and a5750638, on macOS, and on a pull request's
Windows run. Each test's first run reports itself complete before the queue
lets it go, so on a loaded machine the run the test holds could begin beside
it.

1. **The request names the run it follows.** It is made for the run under
   way when the edit is saved, and only that run's settle takes it, under the
   enqueue gate as before. Another run's settle leaves it standing. Several
   edits during one run still owe one run after it.
2. **What answers it is unchanged.** When the named run settles, a backup
   under the settings current then is queued. A run another trigger queued
   since that settle was queued after the edit, so it captures the edit and
   answers the request.

**Tests.** A new test holds the run before the edit in its closing, after its
journal row has settled. It lets the set's next run begin beside it and holds
that run at the start of scanning, then makes the edit and lets the run
before settle first. Before the fix it waited its two minutes for a following
run that never began. A second test guards the other way a run ends: a run
still waiting its turn when the edit is saved, then cancelled before it
starts, is followed by a run under the new settings. A third holds the store
to the rule: a request is taken by the settle of the run it names, by no
other, and once.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Written with the include-rule enforcement fresh (ADR-0037) and the full-flag discrepancy verified against both gateways |
| 2026-08 | Accepted | Built: contract 1.8, the comparer beside the publisher's own predicates, the after-edit rescan and its notice, the CLI `changes` verb and the web editor's preview |
| 2026-08 | Amended | The console's step two opens before the comparison answers: the walk fills in from the background, Apply never waits on it, and superseded previews are aborted. The service-side rescan-and-notice (decision 4) is unchanged and remains the authoritative record |
| 2026-08 | Amended by later records | The same upsert now also *acts*: a new set's save queues its first backup and a gained destination queues its seed ([ADR-0047](0047-backup-pool-and-priorities.md) §5), alongside decision 4's rescan for material edits to an existing set. Decision 4's "resolved by the next backup that completes" tolerates that completion being deferred by a preemption pause, which is bounded by the max-pause age ([ADR-0047](0047-backup-pool-and-priorities.md) Amendment 1). The notice store this record introduced also carries [ADR-0046](0046-direct-to-destination-publication.md)'s standing staging-retirable notice, resolved by retirement rather than by a backup |
| 2026-10 | Amended | Amendment 2: a material edit queues a backup under the new settings at once, after any run still capturing under the earlier ones; only a run of the current settings resolves the notice, and a rescan finishing after it raises nothing. `Agent/SetSettingsGenerations`, `Agent/Scheduler`, `Agent/SetChangeScan`, `Agent/BackupRunner`; `Hosts.Tests/SetChangeTests` |
| 2026-12-14 | Amended | Amendment 3: a follow-up request names the run under way, and only that run's settle takes it; an earlier run still closing beside it, whose settle took the request and let it go, no longer can. `Agent/SetSettingsGenerations`, `Agent/Scheduler`; `Hosts.Tests/SetChangeTests` |
