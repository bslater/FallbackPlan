# ADR-0080 — A person deletes a snapshot, from staging and every copy

**Status:** Accepted
**Date:** 2026-10
**Requirements:** FR-GC-013, FR-GC-008; FR-GC-006 (amended by [Amendment 1](#amendment-1-2026-12--a-snapshot-retention-deletes-is-forgotten-too): a snapshot a retention pass deletes is forgotten by the set's catalogue as a requested one is, so the listing names only what the archive holds and a restore of one that went is refused before it begins); FR-GC-013 (amended by [Amendment 2](#amendment-2-2026-12--the-agent-deletes-named-snapshots): the agent's own `delete-snapshots` verb deletes named snapshots on an installation with no console or CLI to hand, deriving the set's grant from the passphrase it names as `retention --apply` does; and by [Amendment 3](#amendment-3-2026-12--a-set-with-no-archive-yet-holds-nothing-to-delete): a set with no archive here yet is told it holds nothing to delete, by its name; and by [Amendment 4](#amendment-4-2026-12--a-set-that-ships-straight-spares-no-destination-a-requested-snapshot): a set that ships straight converges each destination past the request as a staging set does, holding the requested snapshot back for no sibling)
**Related:** [ADR-0055](0055-reclaim-authority.md) (the reclaim grant, one per set since Amendment 3), [ADR-0009](0009-garbage-collection-safety.md) (the grace a tombstone waits out), [ADR-0011 Amendment 2](0011-commit-versus-replication-semantics.md#amendment-2--retention-must-not-outrun-replication) (the replication gate), [ADR-0034 §6](0034-hub-and-spoke-destinations.md#6-the-costs-accepted) (a copy drops only what staging still lists), [ADR-0059](0059-session-bound-deletion-authority.md) and [ADR-0063](0063-deletion-receipts.md) (the peer instruction and its receipt), [ADR-0078](0078-implausible-capture-times.md) (which kept a misdated snapshot until a person could delete one), [ADR-0022 Decision 6](0022-standalone-metadata-records-and-index-identifiers.md#decision-6--inner-shapes-left-unspecified) (the audit record's parameters), [specification 11 §3.3](../../specifications/repository-format/11-lifecycle-objects.md#33-a-persons-request), [specification 08 §6](../../specifications/repository-format/08-journal.md#6-audit-record), [architecture 07 §2.2](../architecture/07-retention-and-gc.md#22-a-persons-deletion)

**Built:**
- The request and the one rule it does not override: `Retention/SnapshotDeletion`. The reason it writes: `Repository.Format/Manifests/Tombstone`, with a conformance vector for every reason in `specifications/repository-format/conformance/vectors/tombstones.json`.
- Every plan reading it. `Retention/StagingMark` marks the survey, `Retention/RetentionPlanner` expires what was requested, and `Retention/ReplicationGate` holds it for the copies. `Retention/RetentionRunner` and `Retention/StagingSweep` carry out requests alone in the command's passes.
- Every copy converging: `Agent/FanOut` and `Agent/ReplicationInitiator`, with `converged_sequence` in `Application/DestinationSyncStore` (ledger schema 9).
- The command:
  - `delete_snapshots` in `Agent/ServiceCommandHandler`, contract 1.51 (`Api/Commands`, `Api/Results`, `Api/ContractVersion`);
  - who asked, stamped by `Agent/AuthenticatingService`;
  - the audit record, in `Repository.Index/Journal/JournalRecordCodec`;
  - the catalogue forgetting what went, in `Repository.Catalogue/Catalogue`, and since Amendment 1 what retention deleted too, in `Agent/ServiceCommandHandler`.
- The surfaces: `Cli/CliApplication` and `Cli/OperationGateway`. The console's dialog is in `wwwroot/app.js` and its endpoint in `Web/WebConsoleHost`. Since Amendment 2 the agent's verb, in `Agent/AgentHost`, with each snapshot's line said once for both in `Api/Results`. Since Amendment 3 a set with no archive yet is answered by name, in `Agent/ServiceCommandHandler`, and the agent leaves that answer to the service.
- The tests:
  - `Retention.Tests/SnapshotDeletionPlanTests`
  - `Retention.Tests/SnapshotDeletionCycleTests`
  - `Retention.Tests/SnapshotDeletionFanOutTests`
  - `Retention.Tests/SnapshotDeletionPeerTests`
  - `Retention.Tests/SnapshotDeletionServiceTests`
  - `Repository.Tests/TombstoneCodecTests`, `Repository.ConformanceTests/TombstoneConformanceTests` and `Repository.Tests/JournalTests`
  - `Application.Tests/DestinationSyncStoreTests` and `Repository.Tests/CatalogueReachTests`
  - `Api.Tests/ConfigurationContractTests`, `Hosts.Tests/AuthenticationGateTests`, `Hosts.Tests/ClientModeTests` and `Cli.Tests/CommandTests`
  - `Web.Tests/SnapshotDeletionCeremonyTests` and `Web.DomTests/SnapshotDeletionDomTests`
  - Amendment 1: `Hosts.Tests/RetentionForgetsWhatItSweepsTests` and `Retention.Tests/SweepFailureTests`
  - Amendments 2 and 3: `Hosts.Tests/AgentDeleteSnapshotsVerbTests`
  - Amendment 4: `Retention.Tests/SnapshotDeletionFanOutTests`, over a set that ships straight, with the spare in `Retention/DestinationConvergence`

---

## Context

Retention was the only way anything left an archive. A person who found a snapshot holding what it never should, such as a key file, or a folder of someone else's photographs, could not remove it. Retention keeps what its rules keep. Since ADR-0078 it also keeps a misdated snapshot whatever the rules say, and that record named a deletion verb as the way out and said there was none.

Three facts of the built collector decide the shape of one:

- **A decision taken once is undone by the next plan.** A tombstone is revalidated against a fresh plan before anything is deleted ([specification 11 §3.2](../../specifications/repository-format/11-lifecycle-objects.md#32-what-a-collector-must-do-before-deleting) step 3). A snapshot the policy keeps comes back "protected again" and stays. A person's deletion of such a snapshot has to be a fact every later plan reads, not one pass's decision.
- **A copy keeps what staging no longer lists.** A converge drops at a destination only a key staging still lists, because a key staging no longer lists may be the only copy left of something the trim removed (ADR-0034 §6). Once staging has deleted a snapshot, nothing will ever remove it from a copy that still holds it.

  > **Amended 2026-10.** A retired delta is the one exception, named to a peer under the grant once the peer's own checkpoint is judged to carry it ([ADR-0098 Amendment 1](0098-a-store-retires-what-its-own-checkpoints-carry.md#amendment-1-2026-10--a-peer-retires-under-a-persons-grant)).
- **Some copies never drop anything.** A destination or peer with no retention rules gets the whole copy and is never converged. A deletion at staging alone would leave every such copy holding the snapshot for ever.

The owner settled four questions before any test was written:

- the deletion reaches staging and every copy, local and peer;
- it overrides the windows, the min-generations floor and the implausible-time flag, and refuses only to leave a set without a complete snapshot;
- the record is a new tombstone reason in the format's closed vocabulary;
- the journal's audit record names the person who asked.

## Decision

### 1. The verb, and what it refuses

`delete_snapshots` (contract 1.51) names one set and the snapshots to delete, by the ids `list_snapshots` gives.

- **Without `apply`** it is a dry run, and needs no grant. It answers with each snapshot named and the destinations a deletion of it waits on.
- **With `apply`** it takes the set's reclaim grant. The grant is derived where the passphrase was typed, and proved against the archive's reclaim public key as an applied retention pass's grants are (ADR-0055 Amendment 3).

Each of these is refused by name before anything is written:

- a set with no archive here, and a snapshot id its archive does not hold;
- a request that would leave the set nothing to restore from:
  - a set that has a complete snapshot keeps one, and a partial capture cannot stand in for it, as the floor's rule says;
  - a set none of whose snapshots is complete keeps its last snapshot of any kind, because a source that always holds a file it cannot read makes every capture partial;
  - a snapshot already requested counts as gone;
- a set whose gate a sync holds. The deletion and the sync must not interleave, and the writer lane must not wait behind a sync that may run for hours;
- an apply without the set's grant, or with one that does not prove out;
- a repository whose credential carries no reclaim public key. Every later pass must verify the request without a grant (§3), and such a credential gives it nothing to verify against.

### 2. The request is a tombstone

The request is a tombstone of the snapshot's manifest with reason 5, *requested* (specification 11 §3.3), signed under the reclaim key like every tombstone. It is the request itself, not a note of one, and it is the only durable record that the snapshot is to go.

- **It names a snapshot manifest and nothing else.** What only the snapshot held is condemned afterwards, as *unreferenced*, by the ordinary analysis. A request that named content directly would let whoever wrote one remove a file from a snapshot that is still kept.
- **It replaces any tombstone already at the manifest's key.** An expiry's *unreferenced* tombstone is a weaker claim about the same object.
- **Its grace is the next publication past it** (ADR-0009, [specification 11 §3.1](../../specifications/repository-format/11-lifecycle-objects.md#31-the-grace-period-is-counted-in-generations-not-in-time)), and the audit record (§6) is that publication.
- **A build older than this one refuses a tombstone of reason 5** and deletes nothing for it. A request made here waits, untouched, through a downgrade.

### 3. Every plan reads it

The survey every plan starts from reads the standing requests and marks each requested snapshot's fact. It needs no grant to do so. It verifies each request against the reclaim public key the write credential carries, so a scheduled sync honours a request without the passphrase. A request that does not verify changes nothing anyone keeps, and the sweep reports it as a security finding, as it reports any tombstone that will not verify.

The planner expires a requested snapshot whatever the windows, the min-generations floor and the implausible-time flag would keep. It takes no floor place and represents no bucket, because it is going, and the yardstick ADR-0078 judges capture times by is drawn only from the snapshots that stand.

Every selection built from the survey reads the same mark:

- each destination's keep-set;
- the replication gate;
- the staging trim;
- the listing.

### 4. Staging lets go only after every copy has

**A destination with no rules converges too.** While a request stands, a local destination or peer with no retention rules converges under a keep-set of everything but the requested snapshots, instead of receiving the whole copy. A destination added after the request is never sent the snapshot.

**The ledger records the converge.** The sync ledger (schema 9) gains `converged_sequence`: the staging journal's head when the last sync that converged the pair began, read before the keep-set is computed. It is monotonic, and zero until a converge has run with a request pending.

**The gate holds the snapshot until every declared destination of the set has converged since the request**, which means its `converged_sequence` has reached the request's generation.

- **A destination with no ledger row counts as never converged.** A missing row is not a missing copy. A renamed destination starts a new row under its new name, and a ledger that could not be read is set aside and starts empty, while the drives themselves keep what they were given.
- **A destination's own policy does not excuse it.**
- **The hold has no deferral bound.** Letting go early leaves a copy holding objects staging no longer lists, which nothing will ever remove (ADR-0034 §6). A destination that never returns holds the deletion until it is removed from the set.

**A peer drops only under the grant.** A scheduled sync to a peer holds no authority to delete (ADR-0055 Amendment 2). While a request stands, it sends everything but the requested snapshots and instructs no drop. The snapshot reaches no peer that lacked it, and the pair is not recorded as converged. The command's own converge (§5) instructs the drop under the grant and files the peer's deletion receipt (ADR-0063).

### 5. One command carries it through

An apply runs on the writer lane, under the set gate, in this order. Each step needs the one before.

1. **The request.** The tombstones are written, and then the audit record (§6), which is the publication their grace waits for.
2. **Every copy converges.** Each declared destination of the set is converged under the grant: a local path by the fan-out's own copy, a peer by its instruction and receipt. The ledger records where each began.
3. **A pass that carries out requests and nothing else.** The set's policy is set aside for this pass, so nothing it would expire is touched: that is a retention run's to do, when someone asks for one. The pass deletes each requested snapshot every copy has let go, and condemns what only those snapshots held.
4. **A second pass, after a pass-closing audit record** (action 3, gc-pass). That record is the publication the condemned content's grace waits for. The second pass therefore removes it in the same command, rather than at a retention run nobody may ever start.

The catalogue forgets a snapshot the command deleted, so nothing lists it, offers to restore it or traces damage to it. A retention run that sweeps a requested snapshot forgets it too.

Each snapshot is answered *deleted*, or *pending* with the destinations it waits on. Asking again finishes a pending one. The request stands, so a second request for the same snapshot is a resume and writes no new tombstone.

### 6. The journal says who asked

The command writes the journal's audit record (specification 08 §6) with action 2, bulk-snapshot-deletion:

- its parameter 1 lists the snapshot ids;
- `objects_affected` is their count;
- `actor` is the account signed in when the request was made, or `cli` where none was.

Who asked is not on the wire. The connection's authentication gate stamps it from the session, so a client cannot claim to be someone else. Journal records are sealed. Specification 11 §4's audit periods, which carry no names, are unchanged.

### 7. The surfaces

- **`list_snapshots`** carries `deletion_pending` on a requested snapshot. It names the destinations the deletion still waits on, and is empty once every copy has let the snapshot go and staging awaits the next pass.
- **`fallbackplan delete-snapshots --set <name or id> <snapshot>... [--apply --passphrase-env VAR]`** runs against a running service, deriving the grant as an applied retention pass does. In direct mode it refuses with directions, because only the hub knows the copies.
- **The console's snapshot rows** gain **Delete…**. The dialog opens on the dry run, then asks for the typed word and the passphrase. It posts to the console's own endpoint, `/api/delete-snapshots`, which derives the one set's grant and sends the service only the sealed envelope.

## Consequences

**Positive**

- A snapshot that should never have been taken can be removed from every copy by the person who has the passphrase, and the journal says who did it.
- A misdated snapshot ADR-0078 keeps indefinitely now has a way out.
- No copy is left holding a deleted snapshot without someone being told which copy it is.

**Negative**

- **An unreachable destination holds the deletion indefinitely**, named in the outcome and the listing, until it is reached or removed from the set. That includes a destination no copy has ever reached, because the ledger cannot vouch that it holds nothing. When it is reached, the converge that clears it is trivial.
- **A deletion that waits is finished by asking again.** The scheduled sync converges a returning destination, but only the command, or a retention run, takes the snapshot out of staging.
- **Older builds refuse the new tombstone reason.** Once a request exists, a build that predates it refuses that tombstone and deletes nothing for it.

**Neutral**

- The ledger's schema moves to 9. A file of schema 8 reads with `converged_sequence` at zero, which holds a request until a converge: the reading that cannot leave a copy behind.

## What this does not do

- **Content another snapshot shares stays.** Deduplication means a file in the deleted snapshot that a kept snapshot also holds is not removed. Only what the deleted snapshots alone held goes.
- **A request cannot be withdrawn.** Once made, it stands until the snapshot is gone.
- **The agent has no verb for it.** `fallbackplan` reaches the service, and the agent's own verbs do not include it.

  > **Amended 2026-12 ([Amendment 2](#amendment-2-2026-12--the-agent-deletes-named-snapshots)).** It has one now: `fallbackplan-agent delete-snapshots`.
- **It does not survive key rotation as built.** A request is verified against the credential's reclaim public key, which is generation zero's. Nothing rotates reclaim keys today. A build that does will need the public key per generation.
- **A credential that predates the reclaim key's public half is refused**, rather than given a request no scheduled pass could verify. Re-provisioning gives it one.
- **A retention-expired snapshot keeps its catalogue row**, as it did before. Only a requested snapshot is forgotten when it goes.

  > **Amended 2026-12 ([Amendment 1](#amendment-1-2026-12--a-snapshot-retention-deletes-is-forgotten-too)).** No longer so. A snapshot a retention pass deletes is forgotten as a requested one is; one tombstoned and still in its grace keeps its row until a pass deletes it.

## Amendment 1 (2026-12) — a snapshot retention deletes is forgotten too

**Context.** "What this does not do" kept a retention-expired snapshot's catalogue row, as it had been kept before this record. The row outlived the snapshot. After two passes over three backups of one day, `list_snapshots` named all four snapshots the set had taken, the two the archive no longer held among them, with no destinations, because no record carries their sequence any more. A restore of one was accepted and ran. It found none of the records only that snapshot had needed, quarantined what it could not write, and filed a receipt for a restore that could never have worked. The catalogue is a cache of the store, and the reason a person's deletion is forgotten holds for an expiry alike.

**Decision.** A retention pass forgets from the set's catalogue every snapshot its sweep deleted, whether a person asked for it or its policy expired it. What it forgets is what the store confirmed deleted, the sweep's own count, so a snapshot whose delete did not happen keeps its row and stays listed, as FR-GC-006 requires of a snapshot still there. A snapshot tombstoned and still in its grace is still there: it stays listed, and restores, until a pass deletes it. The forgetting is the one a request's has always been: the snapshot's row and its structure, and every folder no remaining snapshot reaches, in one transaction.

**Consequences.**

- The listing names only the snapshots the archive holds, and a restore of one that went is refused as not found before it makes its output directory.
- A destination proven through a backup retention deleted meets the case [ADR-0199 Amendment 5](0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-5-2026-11--the-blobs-a-backup-was-proven-through-outlive-its-deletion) built for a person's deletion. The catalogue no longer holds that backup, and the names kept when its proof ended spare the blobs it was proven through. [Amendment 12](0199-a-backup-is-proven-at-each-destination-it-lands-at.md#amendment-12-2026-11--a-rebuilt-catalogue-re-asks-nothing-proven-there-already) of that record already subtracts the kept names whatever the catalogue lists, so the proof is unchanged; that record's words that retention keeps the row are noted where they stand.
- A destination's status names a proven backup retention deleted by the identity its record key carries, undated, as it names one a person deleted.

**What it does not do.**

- **A pass cut between its sweep and the forgetting leaves the row**, as a request's would be left. No later pass deletes that snapshot again, so nothing forgets it; the row goes when the catalogue is rebuilt.
- **It forgets nothing at a destination.** A local path, an object store and a peer keep no catalogue of the set's; the rows are the staging archive's, read by the service that lists and restores from it.

## Amendment 2 (2026-12) — the agent deletes named snapshots

**Context.** "What this does not do" left the agent without a verb for a deletion. An installation set up headless with `fallbackplan-agent setup` has no console and need not have the CLI, so the one way it had to delete a snapshot its policy keeps was to start the service and connect another client to it. The agent already runs `retention --apply` itself, deriving each set's reclaim grant from a passphrase it names by environment variable (ADR-0055 Amendment 3), and a deletion needs only the same grant for one set.

**Decision.** `fallbackplan-agent delete-snapshots --set <name> --snapshot <id> [--snapshot <id> ...] [--passphrase-env <VAR>] [--apply]` sends the `delete_snapshots` command the console and the CLI send, through the agent's own runtime as its other one-shot verbs do. The set is named as the CLI names it, by name or by id. Without `--apply` it is the dry run: what would go and where each snapshot is held, needing no passphrase. With it, the set's grant is derived from the passphrase as `retention --apply` derives its grants and proved against the credential the archive records before anything is sent. An apply with no passphrase, or under one that does not reproduce the installation's credential, is refused before anything is written, and so is a set this installation does not have and a request naming no set or no snapshot.

> **Amended 2026-12 ([Amendment 3](#amendment-3-2026-12--a-set-with-no-archive-yet-holds-nothing-to-delete)).** A set the passphrase does not open is refused by name only where the set has an archive here to open. A set configured but never backed up is passed to the service, which says it holds nothing to delete. Each snapshot's outcome is one line, worded once for the CLI and the agent alike. The audit record names `agent` as who asked.

**Consequences.**

- A headless installation deletes named snapshots without a second client, under the same rules: a set keeps a complete snapshot, a copy that cannot be reached holds the deletion until it can, and asking again finishes it.
- `--passphrase-env` belongs now to `setup`, `retention --apply` and `delete-snapshots --apply`, and the refusal on the verbs that hold no passphrase says so.

**What it does not do.**

- **It does not record who asked as an account.** The agent's verbs run with no session. The audit record names the agent as who asked, where a sessionless CLI request is named `cli`, so the journal tells the two apart but names no person.
- **It does not reach a running service.** Like `retention`, the verb takes the writer role for its run, and a running service holding it is refused by name; that service's own clients are the way in while it runs.

## Amendment 3 (2026-12) — a set with no archive yet holds nothing to delete

**Context.** Amendment 2's verb derives a grant for each set whose archive the installation's passphrase reproduces. It refused a named set that got none as made "under another one", the passphrase that does not open it. That is the right answer for a set provisioned under another passphrase, a branch no test reached. A set configured here but never backed up gets no grant either, though, because there is no archive to derive one under. The verb gave that set the same answer, which was false: nothing was made under any passphrase there, and there is nothing to delete. The service's own refusal for that set was right in substance but named it by the 32-character id the command carried, where every other sentence in a deletion names the set as it is configured.

**Decision.**

- **The verb refuses a set as made under another passphrase only when the set has an archive here.** That covers a staging archive or a direct-ship set's metadata store, which is where the grant was sought. A set with neither is sent to the service with no grant. The service finds no archive for it and answers before it asks for a grant, so an apply and a dry run of such a set say the same thing.
- **The service names a set with no archive by its configured name,** and by the id it was given only when no set here has that id.

**Consequences.** A person running `delete-snapshots` against a set that has not had its first backup learns that, and is not sent looking for another passphrase. The CLI and the console get the set's name in the same sentence.

**What it does not do.** It does not change which sets the passphrase opens, nor what a set made under another passphrase is told. That refusal is now held by a test.

**Built:** `Agent/AgentHost` (the refusal asks for an archive first) and `Agent/ServiceCommandHandler` (the set's name in the no-archive answer). The tests are in `Hosts.Tests/AgentDeleteSnapshotsVerbTests`:

- An apply to a set made under another passphrase is refused by name and writes no request at either set. This was the guard, holding before the change.
- An apply to a set not yet backed up gets the service's answer by name. This was red: it got the other-passphrase sentence.
- A dry run of the same set names it as configured. This was red: it named the id.

Five mutants were killed:

1. The archive check dropped.
2. The archive check inverted.
3. The refusal never given.
4. The service naming the id alone.
5. The service matching the set by name instead of id.

## Amendment 4 (2026-12) — a set that ships straight spares no destination a requested snapshot

**Context.** The decision's converge was built and tested for a staging set. A set that ships straight ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md)) converges each destination from its own store, and each converge first sets aside what a sibling is still owed, the direct-ship spare of FR-GC-009 ([ADR-0056](0056-incremental-reconciliation.md)). The spare asked the replication gate what was owed. The gate holds a requested snapshot on its own question, whether every destination has converged since the request, so the spare held the snapshot back at the very destination whose converge the gate was waiting on. That converge was recorded all the same. With `Retention.Tests/SnapshotDeletionFanOutTests` moved to a set that ships straight, the vault held four snapshots where three should have been, and the ledger said it had converged past the request. The gate then let the snapshot go on the strength of a converge that had left it in place, which is the copy its hold exists to prevent.

**Decision.** The spare asks the gate only about snapshots no one has asked to delete. A requested snapshot is owed to no destination. What it shares with a standing snapshot is still spared through that snapshot's closure, and nothing else of it is.

**Consequences.**

- A set that ships straight converges a destination with no rules, while a request stands, under a keep-set of everything but what was requested, as a staging set's did. The ledger's `converged_sequence` again means the destination no longer holds the snapshot.
- A sibling that has never synced still has every standing snapshot spared for it, whatever the request.

**What it does not do.** It does not change the gate. A requested snapshot is still held until every declared destination has converged since the request, and a destination that cannot be reached still holds the deletion.

**Built:** `Retention/DestinationConvergence` (the spare's question to the gate). The tests are in `Retention.Tests/SnapshotDeletionFanOutTests`, which now backs up a set that ships straight:

- A destination with no rules, synced while a request stands, drops the requested snapshot and records the converge. This was red: it held four snapshots.
- The spare beside a sibling that has never synced holds back the two standing snapshots and not the requested one. This was red: it held all three.

Two mutants were killed: the filter dropped, and the filter inverted.

## Amendment 5 (2026-12) — a deletion says it goes from this machine, not from staging

**Context.** No set stages ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md)), but a deletion still told a person the snapshot went "from staging". The service's dry run and the agent's verb said "would delete … from staging and from vault". The console's dialog said it deleted "from staging and from every copy that holds it", "Gone from staging and from every copy" once done, and that a pending deletion "stays in staging" until each copy lets it go. For a set that ships straight there is no staging archive. What a deletion takes, it takes from this machine's copy of the set's metadata and from each copy that holds the snapshot.

**Decision.** Every surface says "this machine" where it said "staging":
- the dry run's outcome and report lines (`Api/Results`, `Agent/ServiceCommandHandler`);
- the console's dialog and its two reports (`Web/wwwroot/app.js`);
- the help of `fallbackplan delete-snapshots` (`Cli/CliApplication`) and of the agent's verb (`Agent/AgentHost`).

The agent's help also stops saying `retention --apply` runs a staging trim, which [ADR-0233 Amendment 13](0233-every-set-ships-straight-to-its-destinations.md#amendment-13-2026-12--the-staging-trim-is-removed) removed. Nothing a deletion does changes.

**Built.** The tests:
- `Hosts.Tests/AgentDeleteSnapshotsVerbTests` expects the verb's dry run to say "from this machine" and nothing of staging.
- `Retention.Tests/SnapshotDeletionServiceTests` expects the outcome and the report line to name this machine and the vault.
- `Web.DomTests/SnapshotDeletionDomTests` expects the dialog and the deleted report to say "from this machine".
- `Api.Tests/SnapshotDeletionOutcomeTests` holds each line an outcome can read.

The first three were red against the old wording. Five mutants were killed, one for each changed line a test reaches. The pending report's wording is reached by no test, since the console's fake service answers a deletion as done.

## Alternatives considered

**A separate signed request object, apart from the tombstone.** Rejected by the owner. It would be a second durable record of one decision, and every reader of tombstones would still need to know to look for it.

**Deleting the manifest at once, without grace.** Rejected. Specification 11 §3.2 makes the grace a collector's obligation, and a concurrent reader may be walking the snapshot.

**A deferral bound, after which staging lets go of a requested snapshot whatever the copies have done.** Rejected. A copy that returned after the bound would keep the snapshot for ever, because staging would no longer list its keys.

**Letting staging go first, and having each copy drop on the tombstone's word.** Rejected for the same reason. By then the snapshot's own content would be unknown to the copier, and kept as an orphan.

**A ledger fact that no copy was ever written to a destination, so that a destination never reached would not hold a deletion.** Rejected. It would rest on the same row history a rename or a set-aside ledger loses, and a deletion must not let go of a copy on the strength of a record that may have been lost.

**Applying the set's policy in the same command.** Rejected. A person asking to delete one snapshot should not find that the command expired others too.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-10 | Accepted | Built in one slice, tests first: the reason and its vectors, the survey's mark and the planner's override, the gate's hold and the ledger's `converged_sequence`, the converge of every copy, the command with its two passes and its audit record, contract 1.51, the CLI verb and the console's dialog. |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--a-snapshot-retention-deletes-is-forgotten-too): a snapshot a retention pass deletes is forgotten by the set's catalogue as a requested one is, so the listing names only what the archive holds and a restore of one that went is refused as not found; a snapshot whose delete did not happen, or still in its grace, keeps its row. `Agent/ServiceCommandHandler`; `Hosts.Tests/RetentionForgetsWhatItSweepsTests`; `Retention.Tests/SweepFailureTests` |
| 2026-12 | Amended | [Amendment 2](#amendment-2-2026-12--the-agent-deletes-named-snapshots): the agent's `delete-snapshots` verb deletes named snapshots on an installation with no other client, under a grant derived from the passphrase it names; refused without one, under another, for a set it does not have, and for a request naming no set or no snapshot. `Agent/AgentHost`; `Api/Results`; `Cli/OperationGateway`; `Hosts.Tests/AgentDeleteSnapshotsVerbTests` |
| 2026-12 | Amended | [Amendment 3](#amendment-3-2026-12--a-set-with-no-archive-yet-holds-nothing-to-delete): a set configured here but never backed up is told it holds no snapshot to delete, by its name, on a dry run and an apply alike; a set made under another passphrase is still refused by name, now under a test. `Agent/AgentHost`, `Agent/ServiceCommandHandler`; `Hosts.Tests/AgentDeleteSnapshotsVerbTests` |
| 2026-12 | Amended | [Amendment 4](#amendment-4-2026-12--a-set-that-ships-straight-spares-no-destination-a-requested-snapshot): a set that ships straight spares no destination a requested snapshot, so its converge drops it and the ledger's `converged_sequence` again means the copy is gone; the gate is unchanged. `Retention/DestinationConvergence`; `Retention.Tests/SnapshotDeletionFanOutTests` |
| 2026-12 | Amended | [Amendment 5](#amendment-5-2026-12--a-deletion-says-it-goes-from-this-machine-not-from-staging): a deletion's dry run, dialog, reports and help say a snapshot goes from this machine and from every copy, where they said staging, since no set stages (ADR-0233); the agent's help stops naming the removed staging trim. `Api/Results`, `Agent/ServiceCommandHandler`, `Agent/AgentHost`, `Cli/CliApplication`; `Api.Tests/SnapshotDeletionOutcomeTests` |
