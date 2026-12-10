# ADR-0037 — Configuration over the command contract: sets, destinations, selection and the folder browser

**Status:** Accepted
**Date:** 2026-08
**Requirements:** FR-SVC-001, FR-SVC-020, FR-SVC-021, FR-DEST-001, FR-DEST-007, FR-GC-001, FR-GC-010, NFR-OPS-003
**Related:** [ADR-0028](0028-service-boundary-and-deployment-topologies.md), [ADR-0034](0034-hub-and-spoke-destinations.md), [ADR-0035](0035-destination-fitness.md), [ADR-0036](0036-local-web-console.md), [ADR-0030 Amendment 4](0030-peer-identity-and-pairing.md#amendment-4-2026-08--the-invite-authenticated-ceremony-pairing-without-two-humans-present-at-once), [ADR-0024](0024-include-exclude-rule-dialect.md), [spec 06 §7.1](../../specifications/repository-format/06-manifests.md#71-rule-dialect-rules-v1)

---

## Context

ADR-0028 §7 put "enumerate and modify backup sets" inside the command
contract's scope, and one verb existed: an upsert that could not carry
retention, appended edits to the end of the list, and accepted a schedule it
never parsed — which then failed permanently at the next pass, at two in the
morning, once per pass forever. There was no delete for anything.
FR-DEST-007's removal warnings were a named open item because no removal
surface existed to warn from. A client building a folder picker had nothing to
list directories with, and a client offering granular selection would have
written include rules that **the engine did not enforce**: `IsCaptured` was
validated, stored in the signed policy manifest, and called by nothing in
production — only the test fake honoured it.

The web console (ADR-0036) made all of this acute: a browser-shaped operator
expects to add a set, choose folders, exclude subtrees, set a schedule and a
retention policy, and map destinations — without editing JSON over SSH.

## Decision

1. **Contract 1.6 → 1.7, additive.** Set CRUD (`delete_backup_set`, a widened
   descriptor carrying retention and per-destination overrides), destination
   CRUD (`list/upsert/delete_destination`), `list_pairings`, `browse_folders`,
   `validate_set_draft`, and ADR-0030 Amendment 4's invite verbs
   (`create/list/revoke_pairing_invite`, `pair_with_invite`). Older clients
   ignore what they do not know; their upserts leave the new fields absent,
   which preserves — a policy spoken with every field empty is the explicit
   "none", so silence and "none" stay distinguishable.

   > **2026-09 ([FR-SVC-020](../requirements/functional.md)).** The rule
   > holds just as much for a field no client can see at all, one that lives
   > in the configuration file alone: an upsert that cannot speak for a
   > field must leave it as the file says. The destination upsert kept only
   > the verification policy of those, and dropped the drill cadence
   > ([ADR-0054](0054-scheduled-restore-drills.md) Amendment 3) and the
   > transfer limit ([ADR-0074](0074-background-byte-rate-limits.md)) that
   > later records added. It keeps all three now, and a test holds every
   > field a destination persists to being either carried by the descriptor
   > or kept by an edit.

2. **The schedule is validated at the command boundary**, refused with the
   parser's own defect — not at configuration load, where a throw would stop
   every set over one typo (ADR-0035 §1's blast-radius rule). The interval
   overflow the parser let escape is caught and named. `validate_set_draft`
   gives editors the same answer live, plus the schedule's next occurrences,
   because "what it means" beats "what it says".
3. **Include rules are enforced at capture.** The capture decision lives in
   the publication orchestrator — a source describes what exists and never
   decides what happens to it (architecture 11 §2) — so every source gains it
   at once: non-captured files are not published, and a directory that
   captured nothing and is not itself captured leaves no manifest. The tree
   records what the snapshot holds, not a skeleton of what the scanner walked
   past.
4. **Deletes are honest and never cascade.** Removing a set refuses while its
   job runs, then names what remains: the staging archive's path and every
   destination's copies. Removing a destination refuses while any set
   references it — naming the sets, because a cascade would quietly change
   what several sets protect — and, unreferenced, names what stays at the
   address (FR-DEST-007, met). A removal is a configuration edit; deleting
   data is retention's job, behind its own confirmations.
5. **Edits preserve position.** The first set is the default `run_backup`
   target and status renders declaration order; an upsert replaces in place.
   A destination rename follows through to every set that references it.
6. **`browse_folders` lists names, never content** — directories always,
   files on request for the selection tree, inaccessible entries flagged
   rather than thrown — and it is reachable by paired remote consoles, which
   is recorded as accepted: a paired console already commands restores to
   arbitrary service-machine paths and reads the configuration, which names
   paths. Q18/Q19 are untouched; no file content crosses any binding.

## Consequences

**Positive** — the whole configuration lifecycle works from any client of the
contract; the CLI, the web console and the future desktop shell share one
validated path; the include-rule gap is closed at the layer that owns it; and
the two config-file failure modes that hurt most — the 2 a.m. schedule and the
silent include — are now refusals at edit time.

**Negative** — the contract surface grew by eleven verbs in one minor, which
is a lot to hold stable; the descriptor's preserve-vs-clear convention (null
preserves, empty clears) is subtle enough to need its own tests; a destination
rename leaves the sync ledger's old-name rows behind until the next pass
rewrites them; and `browse_folders` widens what a compromised paired console
can enumerate from names alone.

**Neutral** — configuration remains a file a human may still edit by hand;
the command path validates through the same `Save` the file loader uses, so
neither route can write what the other refuses.

## Alternatives considered

- **A separate configuration service/endpoint.** A second surface with its own
  auth and versioning for what is, semantically, six more commands — rejected
  as ceremony; ADR-0028 §7 already scoped configuration into the contract.
- **Schedule validation inside `ClientConfiguration.Validate`.** One place for
  everything — but `Validate` runs on load, several times per scheduler pass,
  and a throw there stops every set backing up over one typo. The boundary
  validates; the load path stays tolerant (ADR-0035 §1).
- **UI-side rules compilation only, engine untouched.** Ship the selection
  tree compiling to excludes and leave includes unenforced. Rejected as
  dishonest: the rules ride the signed policy manifest, and a snapshot that
  claims "photos/** only" while holding everything is a wrong artefact, not a
  UI limitation.
- **Guessing kind-specific address fields into one string.** A single
  `address` field parsed per kind would have made the descriptor smaller and
  every defect message worse; the configuration's own field-per-kind shape is
  kept verbatim.

## Amendment 1 (2026-09) — the installation's own settings join the contract

Five settings could be seen through the service but edited only in the
configuration file:
- the background window ([ADR-0069](0069-the-background-window.md));
- the background read limit ([ADR-0074](0074-background-byte-rate-limits.md));
- the backup pool's width ([ADR-0047](0047-backup-pool-and-priorities.md));
- a destination's transfer limit ([ADR-0074](0074-background-byte-rate-limits.md));
- a destination's drill cadence ([ADR-0054](0054-scheduled-restore-drills.md) Amendment 3).

ADR-0069 §8 and ADR-0074 §7 named the console control as owed. Contract 1.44
builds it ([FR-SVC-021](../requirements/functional.md)).

1. **Two verbs for the installation's settings.**
   - `get_service_settings` answers each setting as the file states it, beside
     the width the running pool has.
   - `update_service_settings` changes them.
2. **§1's rule, with a way to clear.**
   - Null keeps a setting, as it keeps every field §1 covers.
   - An empty text or a zero width clears a setting back to its default. That
     is the explicit spelling §1 already gives an empty retention policy.
   - The destination descriptor gains the transfer limit and the drill
     cadence under the same rule: null keeps, and an empty limit or a zero
     cadence clears.
3. **One request, one decision.**
   - Every value is judged, before anything is written, by the parser the
     configuration load uses.
   - One refused value refuses the whole request.
   - The refusal names the setting and quotes the parser's defect. It never
     names the configuration file's path: the load-time messages embed it,
     and a paired console has no claim to it.
4. **Said when it applies.** The answer names each setting that changed and
   when the change takes effect.
   - The window and the limits apply from the next pass or job.
   - The pool's width applies when the service next starts, because the pool
     is sized then. Until that restart the service reports both the stored
     width and the running one, so the stored width is never mistaken for
     the running one.
5. **No one gains a new permission.** Like the verbs this record added in the
   first place, the two are open to any signed-in user of any console paired
   with the service. Neither is local-only or owner-only. These settings are
   configuration, and configuration was already that open.

The CLI's `settings` and `destination-settings` commands, the console's
Service settings card and the destination form are all clients of the two
verbs and the widened descriptor.

## Amendment 2 (2026-10) — a new set is made in steps, and its draft is judged for placement

Two things went wrong for someone making a backup set in the console.

- **The editor gave no order.** A new set opened the way an existing one is
  edited: a summary of seven sections, each behind its own dialog, and one
  confirm at the end. Nothing in it said where to start, what a set needs
  before it can be saved, or which settings can be left alone.
- **The draft was silent about placement.** §2's `validate_set_draft` said
  live what the save would refuse for a rule, a schedule or a circular
  capture, but not for the condition [ADR-0051](0051-local-destination-placement.md)
  puts on choosing a local destination. A destination on a root's drive was
  refused only at the confirm.

1. **A new set is made in six steps** ([FR-SVC-022](../requirements/functional.md)):
   1. its name;
   2. what it backs up, with the selection filters (include rules) that
      narrow it;
   3. its destinations;
   4. its exclusions (optional);
   5. its retention (optional);
   6. its other settings: schedule, priority and storage shape (optional).

   The first three are each answered before the next. Create is offered from
   the third on and sends the one upsert, and nothing reaches the service
   before it. The step Create is pressed on says what the optional steps not
   reached will leave. Editing an existing set keeps the summary, because a
   change is one setting at a time.
2. **A step holds on a defect.** Leaving a step forward asks
   `validate_set_draft` about the draft as it then stands, and a defect holds
   the walk on the step that shows it, which is the step that can resolve
   it. A service that cannot be asked holds nobody, because the save still
   judges.
3. **A draft names its set (contract 1.49).** `validate_set_draft` takes
   `set_id`: the set the draft edits, or the id a new one will be created
   under. With it, the answer names each placement refusal the save would
   give, in the save's words, judged as the save judges it:
   - for a set the configuration does not hold, every local destination;
   - for one it does, the destinations the draft newly references, or all of
     them when its roots change.

   A draft that names no set, as every pre-1.49 client's does, is not judged
   for placement. Without the set, a standing binding the save leaves alone
   (ADR-0035) cannot be told from a new one, and a refusal the save would
   never give is worse than none. The save and the draft share one judgement
   in `Agent/ServiceCommandHandler`, so they cannot drift apart.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Written with the web console shipped read-only and the include-rule gap freshly verified against the scanner |
| 2026-08 | Accepted | Built: contract 1.7, handlers, include enforcement in the orchestrator, and the web console's Configuration surface over it |
| 2026-09 | Accepted (amended) | §1's preservation rule stated for fields with no wire field at all (FR-SVC-020): the destination upsert kept the verification policy but dropped the drill cadence and the transfer limit; all three are kept now, and every field a destination persists must be carried by the descriptor or kept by an edit |
| 2026-09 | Accepted (amended) | Amendment 1: the installation's settings join the contract. The window, the read limit and the pool width go through two verbs; a destination's limit and cadence ride its descriptor. Null keeps a setting and empty or zero clears it; a request is one decision; the pool width applies at the next start (FR-SVC-021, contract 1.44) |
| 2026-10 | Accepted (amended) | Amendment 2: the console makes a new set in six steps, the first three required, and holds a step on a defect the draft's validation names (FR-SVC-022). The draft validation takes the set's id and names the placement refusal its save would give, judged as the save judges it (ADR-0051, FR-DEST-017, contract 1.49) |
| 2026-11 | Accepted (related) | [ADR-0200 Amendment 1](0200-the-background-cpu-limit.md#amendment-1-2026-11--the-limit-is-set-through-the-service): contract 1.98 adds the background CPU limit to the installation settings Amendment 1 sets through the service, on the same terms — null keeps, empty clears, judged whole and refused naming the setting |
| 2026-12 | Accepted (related) | [ADR-0196 Amendment 10](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-10-2026-12--the-room-is-set-through-the-service): contract 1.101 adds the write-behind room to the installation settings Amendment 1 sets through the service, on the same terms — null keeps, empty clears back to 1 GiB, judged whole and refused naming the setting |
| 2026-12 | Accepted (related) | [ADR-0233 Amendment 7](0233-every-set-ships-straight-to-its-destinations.md#amendment-7-2026-12--the-time-is-set-through-the-service): contract 1.110 adds the time a destination may be away before it is warned of to the settings Amendment 1 put on its descriptor, on the same terms — null keeps, zero clears back to seven days, below zero refused naming the field |
| 2026-12 | Accepted (related) | [ADR-0072 Amendment 7](0072-snapshot-based-capture.md#amendment-7-2026-12--the-setting-through-the-contract): contract 1.113 adds a set's setting to capture through a volume snapshot to the set descriptor, on the terms of its other settings: null keeps what the set has, true or false sets it, a new set that sends none does not ask, and the console's editor always sends what it shows |
| 2026-12 | Accepted (related) | [ADR-0072 Amendment 8](0072-snapshot-based-capture.md#amendment-8-2026-12--the-report-at-configuration-time): contract 1.114 makes the draft answer report, for each root a draft names, its volume, what that offers, and what the setting to capture through a volume snapshot would give it; the draft says whether it asks, and only a draft that asks has the snapshot helper asked |
