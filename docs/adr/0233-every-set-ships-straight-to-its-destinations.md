# ADR-0233 — Every set ships straight to its destinations

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** FR-DEST-015 (a new set's shape, and a capture with no reachable destination), FR-DEST-016 (a migrated set's staging archive, retired today only by a person), FR-DEST-017 (a local destination's drive), FR-DEST-003 (an unavailable destination does not fail a capture that has somewhere to land), FR-DEST-013 (what a direct-ship set keeps on the machine), FR-DEST-022 (a destination away too long is warned of), FR-DEST-023 (where the warning is emailed)
**Related:** [ADR-0046](0046-direct-to-destination-publication.md), the ship sink and the staging opt-out this removes; [ADR-0058](0058-peer-write-adapter.md) §9, the peer-only default to staging this ends; [ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendments 1 and 4, a new set's shape and the notice naming a staging set that could ship straight; [ADR-0051](0051-local-destination-placement.md), a local destination's drive; [ADR-0034](0034-hub-and-spoke-destinations.md) §1, the staging archive every set was first given

**Built:** §1 ([Amendment 1](#amendment-1-2026-12--1-is-built)): every new set is born direct-ship, a save that would make a set stage is refused, and the console offers no choice of shape. §3 ([Amendment 2](#amendment-2-2026-12--3-is-built)): a scheduled run that can reach no destination is skipped, not failed, and anchors the set's schedule. §2's conversion ([Amendment 3](#amendment-3-2026-12--2s-conversion-is-built)): the service makes every staging set it can direct-ship as it starts and at each pass, and the staging archive stays as a seed source. §2's drain ([Amendments 4](#amendment-4-2026-12--2s-drain-is-built) and [5](#amendment-5-2026-12--a-peers-and-a-stores-holdings-count-towards-the-drain)): a pass retires the staging archive once its catch-up has seeded every destination, a local path, an object store or a peer. §4's warning on the console ([Amendment 6](#amendment-6-2026-12--4s-warning-on-the-console-is-built)): a destination away longer than its stated time raises a notice naming it, how long, and its sets. §4's time through the service ([Amendment 7](#amendment-7-2026-12--the-time-is-set-through-the-service)): a client sees and sets it on the destination's descriptor (contract 1.110), the CLI and the console's destination form among them. §4's email setting and client ([Amendment 8](#amendment-8-2026-12--4s-email-setting-and-the-client-that-sends-it)): an installation names an SMTP server, its security, sender, recipients and account, and the service's own client sends over STARTTLS or TLS, never in clear. §4's email ([Amendment 9](#amendment-9-2026-12--4s-warning-is-sent-by-email)): each pass sends the warnings it raised, once, and a send that fails is logged, said beside the warning and tried again. §5's probes ([Amendment 10](#amendment-10-2026-12--5s-probes-the-disks-behind-a-volume-on-every-platform)): the disks behind a volume are named on Linux, Windows and macOS, all of them for a volume over several. §5's refusal ([Amendment 11](#amendment-11-2026-12--5-is-built-a-drive-no-probe-can-name-is-refused)): a local destination on a drive no probe can name is refused, saying so, and a root on one is judged by its volume, the answer saying so. Step 7 begun ([Amendment 12](#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent)): every set is converted, one naming nowhere a run can write included, by every runtime the agent starts over a set, and the staging trim is removed ([Amendment 13](#amendment-13-2026-12--the-staging-trim-is-removed)), and so is the staging archive's sweep ([Amendment 14](#amendment-14-2026-12--the-staging-archives-sweep-is-removed)). Every runtime converts, whoever starts it ([Amendment 15](#amendment-15-2026-12--every-runtime-converts)), and a set ships straight whatever the file says of it ([Amendment 16](#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says)), every archive carrying its ship sink ([Amendment 17](#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)), and nothing a person reads names a staging archive ([Amendment 18](#amendment-18-2026-12--what-a-person-reads-names-no-staging-archive)), the notice of a whole copy and the refusal to capture with nowhere to ship among them ([Amendment 19](#amendment-19-2026-12--the-notice-of-a-whole-copy-and-the-refusal-to-capture-name-no-staging-archive)). Step 7 is done, and with it every step of [Building it](#building-it): what still carries the staging name is the upgrade of an installation an older build left, or words for an older service.

---

## Context

[ADR-0034](0034-hub-and-spoke-destinations.md) §1 gave every set a staging archive. A backup landed on this machine first, and was copied to the destinations afterwards. [ADR-0046](0046-direct-to-destination-publication.md) added the other shape: a backup written straight to its destinations, with nothing of its content kept here. It left staging as the default and then as an opt-out, set by set. [ADR-0058](0058-peer-write-adapter.md) §9 kept a set whose only destination is a peer staged by default, for three things staging bought it: a capture that does not wait on the link, a transfer that resumes inside an object, and a copy here to verify the peer against. [ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 1 made a new set's shape follow its destinations. Since then a set is born direct-ship where one destination is a local path or every one is a store. It is born staged where a peer is all a run could ship to.

Asked whether a new peer-only set should still stage by default, the owner answered more widely:
- **No set stages.** A backup goes to a local destination or a remote one, never through a staging copy.
- **A local destination must be on a different physical disk.**
- **A destination offline at a scheduled backup is skipped over.**
- **A destination offline for longer than a configured time is warned of,** by email and on the console.

Two further answers settle what that leaves open:
- **A staging set that already exists is converted at upgrade.** Its staging archive is drained to the destinations and then removed, without a person.
- **A local destination whose physical disk cannot be established is refused.** The owner chose this knowing it refuses a network share or a virtual disk used as a local destination.

Of staging's reasons, two are already gone. Verification of a peer holding the only copy is the copy-free proof ([ADR-0058](0058-peer-write-adapter.md) §8's 2026-09 amendment). Retention of a set beside a peer reads the trees it keeps here ([ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)).

## Decision

### 1. No set stages

Every set ships straight to its destinations, a local path, a peer or a store. A new set is born direct-ship, whatever it names. A save that asks for a staged set is refused, and says that no set stages and why. The console offers no choice of shape.

What a direct-ship set keeps on the machine is unchanged ([ADR-0046](0046-direct-to-destination-publication.md) §1 and §5, FR-DEST-013): its metadata store, the spool's in-flight blobs, the folder trees kept where it names no local path ([ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)), and the bounded write-behind room for a store beside a peer ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 8). None of these is a copy of the backup.

### 2. A staging set is converted at upgrade, and its staging archive drained and removed

At the first load of a configuration naming a staging set, the set is made direct-ship and the configuration saved, as a person's flip does today ([ADR-0046](0046-direct-to-destination-publication.md) §7's 2026-08 amendment). The flip's own rules stand:
- the set's next open migrates its metadata;
- its staging archive stays as a read-only fallback;
- the catch-up seeds each destination from it.

A set with a live run is converted once the run settles.

> **Built ([Amendment 3](#amendment-3-2026-12--2s-conversion-is-built), 2026-12).** The conversion, as the service starts and at each pass. A set naming nowhere a run can write keeps its shape, as a person's flip of it is refused. The drain is not built yet.

> **Built ([Amendment 4](#amendment-4-2026-12--2s-drain-is-built), 2026-12).** The drain, for a set whose destinations are local paths: a pass retires the archive once its catch-up has seeded every one, and says so. A peer's or a store's holdings do not yet count towards the check, so a set naming only those keeps its archive.

> **Built ([Amendment 5](#amendment-5-2026-12--a-peers-and-a-stores-holdings-count-towards-the-drain), 2026-12).** A store's and a peer's holdings count towards the check: a store as its listing says, a peer as it declared at the end of the pass's own push to it. §2 is built.

> **2026-12 ([Amendment 12](#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent)).** A set naming nowhere a run can write is converted too: no set stages. Every runtime the agent starts over a set converts, each one-shot verb among them.

The staging archive is retired by the service once retiring it costs nothing. That is the check the retirement command makes today (FR-DEST-016): no blob a listed snapshot reaches is held by the archive alone, and nothing the migration needed is left in it. Each pass asks again, and a pass that finds the archive drained retires it. The notice that announced it is resolved, saying it was retired and what it held. The command stays, for a person who wants it gone sooner and is told what that would cost.

### 3. A destination offline at a scheduled backup is skipped over

A scheduled run ships to the set's destinations it can reach, as today (FR-DEST-003). A destination it cannot reach is skipped over, and the catch-up brings it current when it answers.

A scheduled run that can reach none of the set's destinations is skipped, not failed. It is recorded as skipped, with each destination and why it could not be reached. It raises no failure, and the next scheduled time tries again. The capture never starts, so nothing is read from the source.

A run a person asks for is answered as today: refused, naming each destination and why. A person who pressed the button is told.

> **Built ([Amendment 2](#amendment-2-2026-12--3-is-built), 2026-12).** A skipped run is a job state of its own, `Skipped` (contract 1.109). It anchors the set's schedule, so the next attempt is the set's next scheduled time.

### 4. A destination offline longer than its stated time is warned of, on the console and by email

Each destination has a time it may stay offline before a warning, a setting with a default of seven days. The service records when each destination last answered: a run, a sync, a drill or a probe that reached it. A destination that has not answered for longer than its time raises a warning naming it, how long it has been offline, and the sets that back up to it. The warning shows on the console as a notice. A destination never reached is measured from when it was added. The warning resolves once the destination answers.

The warning is also sent by email, once, when it is raised. The configuration names an SMTP server, the sender, the recipients and the account. The password is read from an environment variable the configuration names, never from the file, as every secret here is. The mail goes over TLS and is never sent in clear. A send that fails is tried again on later passes until it goes or the warning resolves. The failure is logged and said on the console, beside the warning it was for.

> **Built in part ([Amendment 6](#amendment-6-2026-12--4s-warning-on-the-console-is-built), 2026-12).** The time, `offline_warning_days`, in the configuration (schema 14), and the warning on the console. A drill counts as an answer only through the sync it follows; the time is not yet set through the service or the console, and nothing is sent by email.

> **Built ([Amendment 7](#amendment-7-2026-12--the-time-is-set-through-the-service), 2026-12).** The time is set through the service: the destination's descriptor carries it (contract 1.110), and the CLI's `destination-settings` and the console's destination form show and change it. Nothing is sent by email yet.

> **Built in part ([Amendment 8](#amendment-8-2026-12--4s-email-setting-and-the-client-that-sends-it), 2026-12).** The setting, `email` (configuration schema 15), and the client that sends: STARTTLS on 587 by default or TLS from the first byte on 465, a certificate this machine trusts, a sign-in only over TLS, and the password read from the variable `password_env` names. The warning is not sent yet.

> **Built ([Amendment 9](#amendment-9-2026-12--4s-warning-is-sent-by-email), 2026-12).** Each pass sends the warnings still owed a message, once, every one in one message; the notice keeps when it was sent. A send that fails is logged and said in a notice beside each warning it carried, and tried again at each pass until it goes, the warning resolves, or no email is named.

### 5. A local destination is on a different physical disk, or is refused

[ADR-0051](0051-local-destination-placement.md) §1's rule loses "where the platform can name physical drives". Choosing a local destination is refused unless its physical disk is established and is not the disk of any of the set's roots. A volume over several disks counts as all of them, and is refused where any is a root's.
- **Linux** answers today (`Filesystem.Local/PhysicalDisk`).
- **Windows and macOS** gain a probe each.
- **A destination whose disk no probe can establish is refused,** and the refusal says so. This includes a network share mounted as a folder, and a virtual disk.

A root whose disk cannot be established, such as a network share, is judged by its volume as today. The answer says the disk could not be compared.

> **Built in part ([Amendment 10](#amendment-10-2026-12--5s-probes-the-disks-behind-a-volume-on-every-platform), 2026-12).** The probes: `Filesystem.Local/PhysicalDisk` names the disks behind a volume on Linux, Windows and macOS, every disk of a volume over several, and the placement rule refuses a destination sharing any with a root. The Linux probe had named no disk before; "Linux answers today" above was not so. A disk that cannot be established is not yet refused.

> **Built ([Amendment 11](#amendment-11-2026-12--5-is-built-a-drive-no-probe-can-name-is-refused), 2026-12).** A local destination whose disks cannot be established is refused at every door that chooses one, saying so, and a Debug build lets it stand, saying what a Release build refuses. A root whose disks cannot be established is judged by its volume, and the answer names it. A standing binding's status still reads volumes alone.

[ADR-0051](0051-local-destination-placement.md) §3 stands: only the choosing is gated. A standing binding that fails the rule keeps loading and keeps backing up, and its status warns. Stopping a backup would cost more than the warning does. A Debug build lets a failing binding stand and says so ([ADR-0051](0051-local-destination-placement.md) Amendment 2).

## Consequences

**Positive**
- **No set keeps a second copy of its backup on the machine.** The disk staging held is freed once each converted set's archive drains.
- **One shape.** The staging paths go once no set can reach them: the staging sweep, its trim, the read-only fallback once every archive is retired, and the notice naming a staging set that could ship straight.
- **An offline destination is a warning, not a stream of failures.** A laptop away from its disk records skipped runs, and its owner hears about it once it has been away too long.

**Negative**
- **A set whose destinations are all away backs up nothing.** This was [ADR-0046](0046-direct-to-destination-publication.md) §4's trade for direct-ship sets, and it is now every set's. §4's warning is what stands in for the capture staging would have taken.
- **A peer-only set's capture waits on the link, and a blob cut short by a dropped link is sent again from its start** ([ADR-0058](0058-peer-write-adapter.md) §9's first two costs, decision 4).
- **A network share or a virtual disk cannot be chosen as a local destination.** It is the owner's stated choice.
- **The service sends email,** so it holds an SMTP account's name, and reads its password from the environment.

**Neutral**
- FR-DEST-016's "never automatically" becomes "once it costs nothing". The command stays, for a person.
- A set converted at upgrade refuses a capture until a destination holds its history, as a flipped set does today ([ADR-0046](0046-direct-to-destination-publication.md) §7). Under §3 a scheduled run there is skipped, and says so.

## Alternatives considered

- **Keep staging as a choice, defaulting to direct-ship.** Rejected by the owner's "NEVER".
- **Leave existing staging sets staged until a person converts each.** Offered, and not chosen. A notice would have named each set until it was converted.
- **Accept a local destination whose disk cannot be established, with a warning.** Offered, and not chosen.
- **Capture into a bounded room here while the destinations are away.** Not offered. It is staging under another name, and a room that fills fails the same way.

## Building it

1. **§1, the new set's shape.** Held by a save naming only a peer giving a direct-ship set, a save asking for a staged set refused, and the console offering no choice.

   > **2026-12: done ([Amendment 1](#amendment-1-2026-12--1-is-built)).**
2. **§3, a scheduled run with nowhere to write is skipped.** Held by a scheduled pass with every destination detached recording a skip, not a failure, and a person's run still refused.
3. **§2, conversion at upgrade and the drain.** Held by a configuration naming a staging set loading as direct-ship, and the staging archive retired by a pass once seeded, with no command issued.

   > **2026-12: done. The conversion ([Amendment 3](#amendment-3-2026-12--2s-conversion-is-built)), the drain for local paths ([Amendment 4](#amendment-4-2026-12--2s-drain-is-built)), and a store's and a peer's holdings counted towards it ([Amendment 5](#amendment-5-2026-12--a-peers-and-a-stores-holdings-count-towards-the-drain)).**
4. **§4, the offline warning on the console.** The setting through the configuration and the contract, and the notice raised and resolved.

   > **2026-12: the setting in the configuration and the notice are done ([Amendment 6](#amendment-6-2026-12--4s-warning-on-the-console-is-built)); setting it through the contract and the console is not.**

   > **2026-12: done. Setting it through the contract, the CLI and the console ([Amendment 7](#amendment-7-2026-12--the-time-is-set-through-the-service)).**
5. **§4, the email.** The SMTP settings, and the warning sent once.

   > **2026-12: the SMTP setting and the client are done ([Amendment 8](#amendment-8-2026-12--4s-email-setting-and-the-client-that-sends-it)); sending the warning is not.**

   > **2026-12: done. The warning is sent once, and a failed send is said and tried again ([Amendment 9](#amendment-9-2026-12--4s-warning-is-sent-by-email)).**
6. **§5, the Windows and macOS probes and the refusal of an unknown disk.**

   > **2026-12: the probes are done, and a volume over several disks is all of them ([Amendment 10](#amendment-10-2026-12--5s-probes-the-disks-behind-a-volume-on-every-platform)); refusing a disk that cannot be established is not.**

   > **2026-12: done. A disk that cannot be established is refused ([Amendment 11](#amendment-11-2026-12--5-is-built-a-drive-no-probe-can-name-is-refused)).**
7. **The staging code no set reaches is removed.**

   > **2026-12: begun. No set stays staging in production ([Amendment 12](#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent)); the staging capture path, its sweep, its trim, the flip, the staging branch of write-only provisioning and the test hooks remain, reached only by tests.**

   > **2026-12: the trim is removed ([Amendment 13](#amendment-13-2026-12--the-staging-trim-is-removed)).**

   > **2026-12: the staging archive's sweep is removed ([Amendment 14](#amendment-14-2026-12--the-staging-archives-sweep-is-removed)).**

   > **2026-12: no suite drives the agent over the staging path, and the agent's hook that kept a set staging for one is removed. A runtime a test starts still converts only when asked, so the conversion suites can stand up the staging sets they convert.**

   > **2026-12: a deletion says a snapshot goes from this machine, not from staging ([ADR-0080 Amendment 5](0080-a-person-deletes-a-snapshot.md#amendment-5-2026-12--a-deletion-says-it-goes-from-this-machine-not-from-staging)).**

   > **2026-12: the object-store suites ship straight, the store beside a local path or alone. Only the case that converts a staging set whose one destination is a store keeps a staging premise, as the conversion suites do.**

   > **2026-12: the deep-sweep, peer deep-sweep, read-around and in-sync suites ship straight wherever a case is not about a staging archive. The 45 cases that sync, repair or restore from a staging archive keep that premise, and go with the code they test.**

   > **2026-12: the background-limit, background-window, stop, drill-proof and newer-format suites ship straight, as does the delta-retirement case of a busy set. The six delta-retirement cases about the staging plane, its sync and its retirement keep that premise.**

   > **2026-12: the new-backup proof suites (the proof, its share, its status, its failure, the blobs proven after a deletion, a restore plan's word on it), the rotation sample, the drill kept off the record, retention forgetting what it sweeps and the catalogue rebuilt at open ship straight. Damage a case needs is made at the vault, or in every copy that holds the record. The cases about a staging set's peer keep that premise.**

   > **2026-12: the full-disk, quota, completeness, files-held, incremental-sync, convergence-beside-a-restore, implausible-capture, status-baseline, observed-head, peer-rate and object-store adoption suites ship straight, as does the harness's second set. A sync a case needs runs from a second destination, or seeds one plugged in after the run; a stray a case plants goes in the set's own store. The peer-retrieval drills lose the set's metadata store, which is what this machine keeps of it, where they had deleted a staging folder that held nothing.**

   > **2026-12: the conversion, drain and migration suites, the delta-retirement cases about retiring a staging archive, and the cases converting a set whose one destination is a store or a peer stand up the staging archive an older build left. The command-line tool backs the configured set up into it, and where that build had synced to a local path, the archive is copied there and the ledger says so. A store or a peer is seeded by the converted set's first pass instead. The cases about a runtime not asked to convert, and about a set written back to staging by hand, keep the staging capture as their premise and go with it.**

   > **2026-12: the peer-repair, deep-sweep and peer deep-sweep cases find their damage at the vault or the friend's house, and repair from a sound copy there. The read-around cases whose staging archive had lost the content now have the vault lose it, and the plan and the run name the friend's house that serves it. The in-sync cases leave a second path or a peer away for the backups it misses, and take a blob from the vault that the sync which brings it current reads. The delta-retirement cases of a destination's sync leave a second path away for the run that retired. A run resumed from a named destination reads the spare when the vault's copy is spoiled, and one whose first copy lost the second backup's records names them from the spare. The cases about a staging archive's own rot, heal, compaction, retirement, drill and proofs keep that premise, each beside a direct-ship case of the same behaviour, and go with the code they test.**

   > **2026-12: the write-only, client-mode, configuration, notice and service suites ship straight. A write-only set is provisioned in its metadata store, and moving one to a fresh state directory carries that store with it. The command-line tool's direct run of a set backs up into a repository of its own, beside the service's run of the same set, and each records the set's capture. The case that a sync proving what it copied never writes a path in sync ahead of its proof is the catch-up of a path that missed a run. The case that no pass sweeps a staging archive stands on the archive an older build left, with a second path away so the drain keeps it across the pass. Beyond the conversion, drain and retirement suites, which stand up the archive an older build left, every case that names a staging set is about the staging capture, its flip by hand, or a runtime not asked to convert, and goes with that code.**

   > **2026-12: every runtime converts, and the staging path's own cases are gone ([Amendment 15](#amendment-15-2026-12--every-runtime-converts)). The staging capture path, the flip on save and the staging branch of write-only provisioning remain, reached by nothing.**

   > **2026-12: a set ships straight whatever the file says of it ([Amendment 16](#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says)). The staging capture path, the flip on save and the staging branch of write-only provisioning are gone; they were reached by a set written back to staging by hand before the next pass. The branches that served an archive handle with no ship sink remain, reached by nothing.**

   > **2026-12: every archive carries its ship sink, and the branches that served one without go ([Amendment 17](#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).**

   > **2026-12: what a person reads names no staging archive: the deferral warning, the refusal of an unverifiable destination, and the console's verify card and set-removal dialog ([Amendment 18](#amendment-18-2026-12--what-a-person-reads-names-no-staging-archive)).**

   > **2026-12: done. No staging code is left that a set can reach.** What still carries the name serves an installation an older build left, and goes only when no such installation can remain:
   >
   > - **The upgrade:** `Agent/StagingConversion` rewrites a staging set's entry in the file, the metadata store is seeded from the staging archive at its first open, the sink reads history there until `Agent/StagingRetirement` drains and retires it or the `retire_staging` command does, and `Agent/StagingCouldShipWatch` resolves a notice an older build raised.
   > - **The wire:** a set's `direct_ship` field stays in the contract and the configuration, which every set of this build carries as true and a set from an older file is converted from.
   > - **The console** keeps its words for a set an older service still reports as staging, because the console can meet such a service.
   > - **The retention mark and sweep** (`Retention/StagingMark`, `Retention/StagingSweep`) keep the names they were given when only a staging archive was collected. They serve every set's retention now; the names are historical, not a staging path.

## Amendment 1 (2026-12) — §1 is built

**Requirements:** FR-DEST-015 (amended: every new set is born direct-ship, a save that would make a set stage is refused, and the console offers no choice of shape)

### Decision

**A new set is born direct-ship whatever it names.** The service gives a set that names no shape the direct-ship one. A set naming only a peer is no longer born staging, nor is one naming a store and a peer.

**A save that would make a set stage is refused.** It is refused for a new set that asks to stage, and for a direct-ship set asked to. The refusal says that no set stages, and why, and the set is not saved. A staging set made before this record may still be saved as it stands, its shape unnamed or named as staging, until §2 converts it. Refusing that save would leave the set uneditable until then.

**The console offers no choice of shape.** The set's Other settings say that every set ships straight to its destinations. The new-set wizard sends a new set as direct-ship. An edit names no shape, so the service keeps what stands.

### Consequences

- A new set keeps no staging copy of its backups here.
- A set made before this record keeps its shape until §2 converts it, and the console's summary still says it stages.
- **The peer-site tests ship straight to their peers.** They made their sets through the service, which now makes them direct-ship. Their sites are set up without a staging archive, as a new set is. A replica is held to the set's metadata store, which holds every object the peer does but the data blobs. The outage test now asks for a backup while the only peer is away, sees it refused by the peer's name, and sees the next one reach the peer when it returns.
- **A peer's read-back no longer asks about what it was just told to drop.** Shipping straight to the peer, a person's deletion failed its proof and did not converge: the read-back sampled the keys the peer declared before the push, the vouched-for blobs it then dropped among them ([ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md) Amendment 6). It now samples only what the peer still holds.
- Held by `Hosts.Tests/DirectShipTests`, `Web.DomTests/NewSetWizardDomTests` and `Web.DomTests/LeaveOnlineOnlyDomTests`. Seven mutants of the service's rule and the console's save were killed. The one that made the console's own default staging survived until the wizard test read the shape that Create leaves as it stands.

## Amendment 2 (2026-12) — §3 is built

**Requirements:** FR-DEST-015 (amended: a scheduled run that can reach no destination is skipped, not failed)

### Decision

**A scheduled run that can reach none of its set's destinations is skipped.** The run resolves its destinations before it reads the source, as it did. With none reachable, a run the scheduler started ends in a job state of its own, `Skipped`, carried on the wire as 15 (contract 1.109). Its detail names each destination and why it could not be reached, and says the set's next scheduled time tries again. The pass's row for the set reads `skipped` and is not counted among its failures.

**A skipped run anchors the set's schedule.** A recoverable failure is retried on the next pass, which for an absent drive means every pass. A skipped run stands where the set's last backup did: the schedule's anchor is the later of the two, so the next attempt is the set's next scheduled time. It commits nothing, so it is never read as the set's last backup.

**A run a person asks for is still refused.** That covers a person's backup and a pass `agent run --once` starts, which is a person at a terminal ([ADR-0029](0029-pipeline-and-service-concurrency.md) §4). It fails recoverably and names each destination, as before.

**Every reader of a settled job counts it as settled.** The scheduler, the progress feed, a set's deletion and the CLI's wait each kept their own list of settled states. Each now asks the job journal's. The console lists a skipped run in its history, saying it was skipped.

### Consequences

- A destination that returns between scheduled times waits for the next one. A daily set whose drive is plugged in at nine waits until its next morning's run. A person who wants it sooner asks for a backup.
- Each destination's row still reads unavailable, with why, and the catch-up brings a returned destination current as it did. §4's warning will read how long a destination has been away from those rows.
- A client older than 1.109 never awaits a skipped job, since only a scheduled run is skipped. An older console listing jobs shows the state as a number.
- Held by `Hosts.Tests/ScheduledSkipTests`, `Application.Tests/SkippedRunJournalTests`, `Hosts.Tests/ProgressHubTests`, `Web.DomTests/ConsoleViewsDomTests` and `Api.Tests/ContractAdditiveFieldsTests`. Twelve mutants were killed. The one that left the progress feed reporting a skipped run as scanning survived until a test watched the feed after a skip.

## Amendment 3 (2026-12) — §2's conversion is built

**Requirements:** FR-DEST-015 (amended: a staging set is converted at upgrade)

### Decision

**The service converts a staging set as it starts, and at each pass.** Before the service opens any set's archive, it makes every staging set direct-ship and saves the configuration. Each pass reads the configuration again and does the same, which catches a staging set written into the file by hand while the service runs. The flip's own rules stand, as §2 says:
- the converted set's next open migrates its metadata into its metadata store;
- its staging archive stays, read-only, as a seed source;
- each pass's catch-up seeds its destinations from it, as a pass does for any direct-ship set whose staging archive remains.

A pass that converts a set lets go of the set's archive if the runtime holds it open, as a person's flip does. Otherwise an archive a person's run had opened as staging would go on serving the set unmigrated.

Each conversion is logged by the set's name.

**A set with a live run waits for it to settle.** A pass leaves such a set as it stands, and the first pass after the run has settled converts it.

**A set naming nowhere a run can write keeps its shape.** A person's flip is refused for a set with no local-path, peer or store destination (FR-DEST-015), and the conversion keeps the same rule. Converted, such a set would back up nothing. Left staging, its staging archive still takes each backup. Only a set whose every destination is of the reserved kinds is held this way. The first pass after it names somewhere a run can write converts it.

**A configuration that cannot be saved converts nothing.** The service logs why, works on from the configuration as it read it, and the next pass tries again.

**The service and `agent run` convert; a one-shot verb does not.** A verb such as `agent delete-snapshots` starts a runtime of its own for one command. It leaves the configuration as it finds it, for the service's next start or pass. A runtime a test starts converts only when asked to, so the suites that hold the staging code still reach it until step 7 removes it. A suite that drives the agent over the staging path asks the agent to keep its sets staging, and says why where it asks.

> **2026-12:** no suite does any longer, and the hook is gone (step 7). Every suite that drove the agent over the staging path ships straight.

### Consequences

- An upgraded installation keeps no staging set it can convert. Each staging archive stays until §2's drain retires it, or a person does (FR-DEST-016).
- A staging set whose only destination was away still backed up, into its staging archive. Converted, it does not back up while its destination is away: its scheduled runs are skipped (§3). Three of the agent's own tests ran such a set with its vault absent. The vault is now there for the converted set to write to.
- Seven suites drive the agent over the staging path: peer replication, quotas, proofs and retention through a staging hub, and the trim and delete-snapshot verbs. They keep their sets staging until step 7 migrates or removes them.

  > **2026-12:** none does now. Step 7 moved each to ship straight or removed it with the code it tested.

- Held by `Hosts.Tests/StagingConversionTests`. It converts a set at the start and at a pass, carries the set's staged history to its destination and keeps the archive, waits for a live run, holds a set naming only a reserved kind, converts through `agent run`'s own composition, and migrates a set whose staging archive the runtime held open. Ten mutants were killed: the conversion at the start and at a pass, the live-run wait, the option, each of the agent's two compositions, the letting go, the reserved-kind hold, the save, and the suites' hook. A save that fails is held by no test, since nothing short of a failing disk refuses one where the suite runs.

## Amendment 4 (2026-12) — §2's drain is built

**Requirements:** FR-DEST-016 (amended: a pass retires a converted set's staging archive once retiring it costs nothing)

### Decision

**A pass retires a converted set's staging archive once its catch-up has seeded every destination.** After the pass's catch-up, and before its sweeps, the service looks at each direct-ship set that still has a staging archive. It goes on only when every destination of the set is in sync after that catch-up. Then it makes the retirement command's own check (FR-DEST-016):
- no blob a listed snapshot reaches is held by the staging archive alone;
- nothing the migration needed is left only there.

Where the check passes, the archive is deleted.

**A person is told.** The notice that announced the archive is resolved, and a notice is raised in its place for a person to acknowledge. It says the archive was retired, and how many blobs no remaining backup used went with it. The service logs the retirement (event 3803), and logs at debug level why it kept an archive (event 3804).

**A set with a live run keeps its archive until the run settles.** The run may still read staging for content it reuses.

**Only a service that converts drains.** A runtime a test starts without asking retires nothing, so the retirement command's own tests still reach the command. The command stays, for a person who wants the archive gone sooner, and it makes its check through the same code.

### Consequences

- An upgraded installation's staging archives go by themselves once their history is at the destinations. A staging set whose destination was away keeps its archive until the destination is back and a pass has seeded it.
- The check reads the whole staging archive. The in-sync gate keeps it to the passes that could pass it, so while a destination is away no pass pays for it.
- **Only a local path's holdings count towards the check, as they did for the command.** A set whose destinations are peers or stores alone is refused every time: the blobs its history needs count as held nowhere. Step 3 is not done until a peer's and a store's holdings count.

  > **2026-12 ([Amendment 5](#amendment-5-2026-12--a-peers-and-a-stores-holdings-count-towards-the-drain)).** A store's and a peer's holdings now count, and step 3 is done.

- Held by `Hosts.Tests/StagingDrainTests`, and the command's refactor by `Hosts.Tests/DirectShipMigrationTests` and `Hosts.Tests/DeltaRetirementServiceTests`, unchanged. Seven mutants were killed: the pass's call, the option, the live-run wait, the in-sync gate, the notice, the resolution and the deletion. The gate's survived until a test read the log and saw no check made while a destination was away.

## Amendment 5 (2026-12) — a peer's and a store's holdings count towards the drain

**Requirements:** FR-DEST-016 (amended: an object store's and a peer's holdings count towards retirement)

### Decision

**An object store is listed, as a local path is.** The check lists the set's replica at each object store the set names, with the store's own credential. A store that cannot be opened, or does not answer, refuses the check. As with an absent drive, it might be the only holder of something staging is about to stop holding.

**A peer holds what it declared at the end of the pass's own push to it.** Nothing but a push asks a peer what it holds:
- at the start of each push the peer declares every key it holds, and the push sends what it lacks;
- when the push ends with a replication receipt that verified ([ADR-0064](0064-replication-receipts.md)), the service keeps the blobs the peer then holds: those it declared and was not told to drop, and those the push sent;
- it keeps them only for a converted set whose staging archive a pass is still to retire;
- the pass's retirement step takes every one once its catch-up is done, so no later pass reads a declaration;
- a push that begins forgets the peer's last declaration, so a push that ends without a receipt that verified leaves none.

**Only a peer's blobs are kept.** Every other object of the set is in its metadata store ([ADR-0046](0046-direct-to-destination-publication.md)), and the check reads that store for itself.

**The retirement command makes no push, so it refuses a set that names a peer.** It says the service's next pass retires the archive once its push has brought every destination in sync.

### Consequences

- A converted set whose destinations are peers or stores has its staging archive retired, as a set beside a local path has. Step 3 of [Building it](#building-it) is done, and so is §2.
- **A peer's declaration is the peer's word.** It is signed for by the peer's receipt and read seconds before the check, and it is the same word a pass relies on when it counts the peer in sync. A peer that loses a blob between the push and the check is believed. Possession is what the read-back proves over later passes ([ADR-0199](0199-a-backup-is-proven-at-each-destination-it-lands-at.md)).
- A person cannot retire a peer set's archive sooner than a pass does.
- The blob keys a set's peers declared are held in memory from each push to the end of that pass's retirement step, one key a blob for each peer, and only while the set has a staging archive.
- Held by `Hosts.Tests/StagingDrainBeyondALocalPathTests`:
  - a peer that held the first staged backup before the upgrade and is sent the second has the archive retired;
  - so does a store;
  - a store missing a blob the history needs is refused by name;
  - a declaration short of a needed blob is refused by name, and the whole declaration retires;
  - the command refuses a peer set, naming the peer and the pass.

  Eleven mutants were run, and nine were caught:
  - the peer's declaration not counted;
  - the store's listing not counted, or the store passed over;
  - the sent keys, or the declared keys, not kept;
  - the command counting a peer with no declaration as holding nothing;
  - the pass handing the check no declarations;
  - the non-blob keys kept in place of the blobs;
  - a declaration kept only for a set without a staging archive.

  Two survived, for one reason: every peer the suites start answers with a receipt that verifies. So no test tells apart the receipt's requirement, or the forgetting as a push begins, from their absence. A peer that predates receipts is started only inside `Hosts.Tests/PeerReplicationTests`.

## Amendment 6 (2026-12) — §4's warning on the console is built

**Requirements:** FR-DEST-022 (new: a destination away longer than its stated time is warned of)

### Decision

**Each destination states how long it may be away.** The setting is `offline_warning_days`: seven where it names none, and a whole number of days above zero, with zero or fewer refused at load by name. The configuration moves from schema 13 to 14 with nothing to migrate. Unknown fields are refused, so a schema-14 file handed to an older build is refused by name.

**The service keeps when it first saw each destination and when a probe last reached it.** They are kept in `destination-contacts.json` beside the destination ledger (`Application/DestinationContactStore`). A sync that reached a destination is on the ledger already, as a pair's last success, and is not written again.

**Each pass measures each destination after its catch-up.** Only a destination a set backs up to is measured. It is measured from the latest of three times:
- when the service first saw it;
- when a probe last reached it;
- the last success of any set's sync to it.

Past its time, the pass raises a notice (`Agent/OfflineWatch`). The notice names the destination, how long it has been away in whole days, the time it is held to, and the sets that back up to it. Within its time, the notice is resolved. A destination no set backs up to is not warned of, nor is one taken out of the configuration, and a warning standing for either is resolved.

### Consequences

- The console shows the warning as it shows every notice.
- **A run counts through the sync after it; a drill does not count on its own.** A destination a drill reads is one a sync has reached.
- **A lost contact store restarts each destination's clock at the next pass.** That delays a warning; it never raises a false one.
- **Setting the time through the service and the console is not built.** A person edits the configuration file; that is the next step. The email is §4's other half, after it.
- **An edit through the service keeps the time.** The destination form does not carry it yet, so an upsert keeps what the file says, as it keeps `verification` ([ADR-0037](0037-configuration-over-the-command-contract.md) §1). `Hosts.Tests/ConfigurationCommandTests`, which makes every persisted field choose between the wire and being kept, found it dropped before this was written.
- Held by:
  - `Hosts.Tests/DestinationOfflineWarningTests`:
    - away eight days at the default, the notice names the destination, 8 days, 7 days and the set;
    - away six days, there is no notice;
    - once the destination answers, it is resolved;
    - a destination never reached is measured from when the service first saw it;
    - a destination's own day is held to;
    - a probe that reached it a day before counts;
    - one no set backs up to, or one taken out of the configuration, is no longer warned of;
  - `Application.Tests/OfflineWarningSettingTests`: the time absent reads as seven; it is kept when written; zero or fewer is refused by name and not saved; a schema-13 file loads; the schema is 14;
  - `Application.Tests/DestinationContactStoreTests`: first seen is kept; an answer only moves forward; an answer from a destination not yet seen sees it; both survive the service.

  The two tests of a destination no longer backed up to were added once the first six passed, to hold the branches that resolve a warning without an answer.

  Ten mutants were run, and all ten were caught:
  - the warning never raised;
  - the destination's own time ignored;
  - a sync's success not counted;
  - a probe's answer not counted;
  - when the destination was first seen not counted;
  - a destination no set backs up to warned of;
  - a removed destination's warning not resolved;
  - a warning not resolved once the destination answered;
  - the sets not named;
  - the default not seven days.

## Amendment 7 (2026-12) — the time is set through the service

**Requirements:** FR-DEST-022 (amended: the time is set through the service, the CLI and the console)

### Decision

**The destination's descriptor carries `offline_warning_days` (contract 1.110).** It works as the descriptor's other settings do ([ADR-0037](0037-configuration-over-the-command-contract.md) Amendment 1):
- a listing reads the stated time, or null where the declaration states none and seven days applies;
- on an upsert, null keeps what the declaration has, so a client older than 1.110 keeps the time the file states;
- zero removes it, which takes the default again;
- below zero is refused, naming the destination, the field and the way back to the default.

**The CLI's `destination-settings` shows and sets it.** It says "offline warning: after 3 days away", or the default's seven where none is stated. `--offline-warning-days` sets it, and zero takes the default again. Like the command's other options, it carries the destination's other settings back unchanged.

**The console's destination form carries it.** A field, "warn after days away", shows the stated time and sends what it holds; an emptied field sends zero, which takes the default again. Anything but a whole number of days is refused before anything is sent.

**The diagnostic bundle's configuration carries it**, null where none is stated, beside the destination's other settings ([ADR-0081](0081-diagnostic-bundle.md)).

### Consequences

- Amendment 6's edit-keeps-the-time rule is now the wire's null-keeps rule. `Hosts.Tests/ConfigurationCommandTests`, which makes every persisted field choose between the wire and being kept, moves the field to the wire.
- Nothing is sent by email yet. That is §4's other half, and the next step.
- Held by:
  - `Hosts.Tests/ConfigurationCommandTests`:
    - an upsert carrying three days writes it and the listing reads it; zero removes it and the listing reads null;
    - minus one is refused, naming the field, the destination and the way back, and the file is untouched;
    - an upsert without it keeps what the file says;
  - `Hosts.Tests/ClientModeTests`: `destination-settings` says the default's seven days, sets three and says so, says "1 day" for one, clears it with zero, and keeps the destination's rotating sample;
  - `Hosts.Tests/DiagnosticBundleTests`: the bundle carries three, or null where none is stated;
  - `Api.Tests/ContractAdditiveFieldsTests`: the wire name, and null from a frame without it; `Api.Tests/ConfigurationContractTests`: the contract is 1.110;
  - `Web.Tests/SettingsRelayNamesTests` and `Web.Tests/ConsoleServiceSettingsScriptTests`: the relay carries it, and the form has the field and sends it;
  - `Web.DomTests/ConfigEditingDomTests`: the form sends three, shows the stored time, sends zero once emptied, and refuses minus one, 2.5 and "a week" before sending.
- Thirteen mutants were run, and all thirteen were caught:
  - the listing dropping the time;
  - an upsert ignoring the wire's time;
  - zero not clearing it;
  - a value below zero accepted;
  - null not keeping it;
  - the bundle dropping it;
  - the CLI not sending its option;
  - the CLI's "1 day" wrong;
  - the CLI saying nothing of the default;
  - the CLI's option alone only showing, not setting;
  - the console not sending the field;
  - the console accepting a value below zero;
  - the console not showing the stored time.

## Amendment 8 (2026-12) — §4's email setting and the client that sends it

**Requirements:** FR-DEST-023 (new: where a warning is emailed, and how it is sent)

### Decision

**The installation names where its warnings go, in `email` (configuration schema 15).** The block names `server`, `port`, `security`, `from`, `to`, `user` and `password_env`:
- `security` is `starttls`, the default, on port 587, or `tls` from the first byte, on 465. A stated `port` is the one used. Any other security is refused at load, naming the field, because mail is never sent in clear.
- The password is read from the environment variable `password_env` names, when a message is sent, never from the file. `user` and `password_env` are named together or not at all. An account with no variable is refused, saying where the password is read; with neither, the mail is sent without signing in.
- `to` names at least one recipient. Each recipient and the sender is a local part, one `@` and a domain, with nothing a mail command would take as its own syntax. Whether an address is deliverable is the server's to judge.
- A port outside TCP's range, a server that is not named, and a variable name that is not one are refused by name.
- A file written before schema 15 names no `email`, and sends none. There is nothing to migrate.

**The service sends with its own SMTP client (`Agent/SmtpMailer`).** The platform's `SmtpClient` does not speak TLS from the first byte, which port 465 needs, and a library is a dependency to argue for ([ADR-0019](0019-third-party-dependency-policy.md)). The client sends one message:
- **Nothing crosses in clear but the greeting, EHLO and STARTTLS.** A server that offers no STARTTLS is not sent to, since the alternative is the password and the message in clear.
- **The certificate must be one this machine trusts, naming the server,** as any TLS client's must.
- **It signs in only over TLS and only where an account is named,** with PLAIN, or LOGIN where PLAIN is not offered.
- **Every recipient must be accepted.** A refused one is named, in the server's words.
- **The body goes as base64 UTF-8,** so no line of it can be read as the end of the message or as a header. A subject beyond ASCII goes as RFC 2047 encoded words.
- **It introduces itself by its address literal,** not the machine's name.
- **A message not accepted within sixty seconds is not sent.**

Every failure is an `EmailNotSentException` saying why: the server unreachable, no STARTTLS, a certificate not trusted, a sign-in, a recipient or the message refused in the server's words, or the password's variable not set, which is found before anything is connected.

### Consequences

- **Nothing is sent yet.** The pass that raises an offline warning sending it once, and trying again until it goes, is the next step.
- The diagnostic bundle does not carry the setting yet.
- Held by:
  - `Application.Tests/EmailSettingTests`:
    - a file naming no `email` sends none;
    - the block is read and kept, STARTTLS on 587 where it names neither security nor port;
    - TLS from the first byte is on 465 where it names no port, and a stated port is the one used;
    - an account with no variable sends without signing in;
    - a security that is not TLS, no server, a port outside TCP, a sender or a recipient that is no address, no recipient, an account with no variable, a variable with no account, and a variable name that is not one are each refused, naming the field, and not saved;
    - a schema-14 file loads, sending no email; the schema is 15;
  - `Hosts.Tests/SmtpMailerTests`, against a loopback server with a certificate made for the test (`Hosts.Tests/FakeSmtpServer`):
    - over STARTTLS it signs in and sends only once the connection is secured;
    - over TLS from the first byte nothing crosses in clear;
    - a server offering no STARTTLS, and one whose certificate is not trusted, are refused, and neither the password nor the message crosses;
    - a refused sign-in is said in the server's words, and no message is sent;
    - a refused recipient is named in the server's words;
    - a password variable that is not set is named, and nothing is connected;
    - with no account it sends without signing in;
    - a subject beyond ASCII arrives as written.
- Seventeen mutants were run, and all seventeen were caught:
  - on the setting: no defect checked; any security accepted; a port of zero accepted; a sender with a space accepted; no recipient accepted; an account with no variable accepted; the variable's name unchecked; TLS from the first byte on 587;
  - on the client: a server offering no STARTTLS sent to all the same; the certificate not judged; a refused recipient passed over; a refused sign-in passed over; an unset password variable not caught; a sign-in with no account; the subject never encoded; only the first recipient sent to; TLS from the first byte skipped.

  The analyzer refused the first form of "the certificate not judged", a callback returning true (CA5359), so it was run as a callback the analyzer cannot see through. The subject's test held only that the subject arrived as written, and the fake server, which reads UTF-8, gave that for a raw subject too. The test now holds the message to seven-bit ASCII, since the client never asks for SMTPUTF8, and caught the mutant once it did.

## Amendment 9 (2026-12) — §4's warning is sent by email

**Requirements:** FR-DEST-023 (amended: the warning is sent once when it is raised, and a failed send is tried again and said beside it)

### Decision

**Each pass sends the offline warnings still owed a message (`Agent/WarningMail`).** It runs after the pass has raised and resolved the warnings.
- **A warning is owed a message from the pass that raises it until the mail server takes one.** The notice keeps when it was sent (`mailed_at` in `notices.json`), so no later pass sends it again, after a restart neither.
- **A warning acknowledged and raised again is a new warning,** owed a message of its own, as a new notice is.
- **Every warning a pass owes goes in one message.** A mail server that cannot be reached holds the pass for one send's sixty seconds, not one for each destination. The subject names the destination, or how many destinations are away; the body carries each warning's text.
- **An installation naming no `email` sends nothing,** and says no failure.

**A send that fails is said, and tried again.** The failure is logged (event 3805, with the client's reason). It is also said in a notice beside each warning the message carried, keyed `destination-offline-email:` and the destination's identifier. The notice names the destination and says that the warning is tried again at each pass, in the client's words, the server's own where it refused. The next pass tries again. The notice goes:
- once the warning is sent;
- once the warning resolves, and a warning that resolved is not sent;
- once the installation names no email.

A message sent is logged too (event 3806).

**The password is read from the service's environment when a message is sent,** through the variable `password_env` names. The mail server's certificate is judged by this machine's trust. `ServiceOptions.EmailCertificateValidation` lets a test trust its loopback server instead, and is null in the service.

### Consequences

- §4 is built.
- **A pass waits on the mail server.** At most sixty seconds, once a pass, and only while a warning is owed a message.
- **A lost notice ledger sends a standing warning again,** as it raises it again; it never loses one.
- Held by `Hosts.Tests/OfflineWarningEmailTests`, against `Hosts.Tests/FakeSmtpServer`:
  - the pass that raises the warning sends one message, naming the destination in its subject and the destination, eight days and the set in its body, to the recipient; a pass a day later, the warning's text now saying nine days, sends nothing more;
  - with no email named, nothing is sent and no failure is said;
  - a send the server refuses is logged and said beside the warning, naming the destination and the server's words; the next pass, the server taking mail again, sends it and the notice goes;
  - a failed send whose warning resolves is not tried again, and its notice goes;
  - a failed send is no longer said once the installation names no email, and nothing more is sent;
  - a warning sent is not sent again by the pass after a restart;
  - a warning acknowledged and raised again is sent again;
  - the warnings one pass raises go in one message, its subject saying two destinations, its body naming both.
- Twelve mutants were run, and all twelve were caught:
  - a warning already sent owed a message again;
  - a warning never recorded as sent;
  - the time it was sent not kept on disk;
  - a warning whose text changed forgetting it was sent;
  - a failure not said;
  - a failure not logged;
  - a failure's notice kept once the warning was sent;
  - a failure's notice kept once the warning resolved;
  - a warning sent with no email named;
  - the body without the warnings;
  - the subject never counting the destinations;
  - the pass never sending.

  Two of the tests were written to catch a mutant planned before it ran. The first test's second pass falls a day on, where the warning's text changes, because a pass on the same day would not notice a refreshed warning forgetting it was sent. The test of a failure no longer said once no email is named was added because nothing else would notice a send attempted with no email named.

## Amendment 10 (2026-12) — §5's probes: the disks behind a volume, on every platform

**Requirements:** FR-DEST-017 (amended: the disks are named on Windows and macOS as on Linux, and a volume over several disks is all of them)

### Decision

**The probe answers the set of physical disks a path's volume lives on (`Filesystem.Local/PhysicalDisk`), or null where they cannot be established.**
- **Linux** reads sysfs:
  - a partition is its disk;
  - a device-mapper or md volume is the disks beneath it, through every layer, so dm-crypt on LVM on a mirror of two partitions is both disks;
  - a virtual device with nothing beneath it, such as a loop device or a RAM disk, is not established;
  - nor is a file system on no device, such as tmpfs, an overlay or a network mount.
- **Windows** reads the volume's disk extents (IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS), each naming a disk, `PhysicalDriveN`. Not established:
  - a network share, a RAM disk and a disc;
  - a disk on a file-backed virtual bus, which is a mounted virtual hard disk;
  - a storage pool's virtual disk, a layout over disks the volume does not name.

  A hypervisor's disk is the machine's own, and is named.
- **macOS** asks `diskutil` about the mount point the path is under, with the path's links resolved:
  - an APFS volume is its container's physical stores' whole disks;
  - another volume is its whole disk;
  - a disk image is not established;
  - a network or memory file system, which `diskutil` does not know, is not established.

**The placement rule compares sets.** A destination is refused where any of its disks is any of a root's (`Application/LocalDestinationPlacement`).

**The Linux probe named no disk before this.** It decoded the device number as glibc packs a `dev_t`. The stat it reads is statx's, which keeps the major number in the upper half, so every path read as an anonymous device and the answer was null. §5's "Linux answers today" was not true. The drive refinement of [ADR-0051](0051-local-destination-placement.md) §2 has been applied on Linux only from this change. The temporary-directory test found it, on a machine whose temporary directory is on a disk.

**A disk that cannot be established is still accepted.** Now that every platform answers, the refusal is the next step.

### Consequences

- A Release build on Linux now refuses what it always should have:
  - a destination on another partition of a root's disk;
  - a destination on an encrypted or LVM volume over a root's disk.
- **`diskutil` runs once for each path judged on macOS,** when a destination is chosen. Nothing else asks.
- **A harness that overrides the volume probe and not the disk probe has each volume it names taken as a disk of its own (`Agent/ServiceRuntime`).** Once the Linux probe answered, every fixture path on a runner was on one real disk. The 24 service tests that pretend two volumes were refused as sharing a drive. Production sets neither override.
- Held by:
  - `Filesystem.Tests/PhysicalDiskTests`:
    - on Linux, against a sysfs tree of links, a partition is its disk, a whole disk is itself, a device-mapper volume is the disk beneath it, an LVM volume on an md mirror is both disks, and a loop device or a missing node is not established;
    - a volume's disk extents name each disk once, and none is not established;
    - `diskutil`'s answer for an APFS volume is its physical stores' disks, for a partition its whole disk, and a disk image or what is no property list is not established;
    - on every platform the temporary directory's disk is established;
    - on Windows CI the virtual hard disk the ReFS tests mount is not established;
    - on macOS CI a disk image mounted with `hdiutil` is not established;
  - `Application.Tests/LocalDestinationPlacementTests`: a destination over several disks is refused where any is a root's, a root over several refuses a destination on any, and volumes sharing none are accepted.
- Ten mutants were run, and all ten were caught:
  - a volume's layers not followed;
  - a partition not taken as its disk;
  - an unknown layer beneath a volume ignored;
  - a virtual device counted as a disk;
  - the device number decoded as glibc packs it;
  - only a volume's first extent read;
  - an APFS volume's stores ignored;
  - a disk image taken as a disk;
  - a set of disks judged by its first alone;
  - a volume override implying no disks.

  The Windows and macOS probes themselves (opening the volume, the bus type, asking `diskutil`) run only on those platforms' CI legs. Their parsers are held everywhere.

## Amendment 11 (2026-12) — §5 is built: a drive no probe can name is refused

**Requirements:** FR-DEST-017 (amended: a destination whose drive cannot be established is refused, and a root whose drive cannot be is judged by its volume, the answer saying so)

### Decision

**The judgement answers how a destination fails, and which roots it could not compare (`Application/LocalDestinationPlacement`).** It finds one of three things:
- **The same volume as a root.** This is judged first, even where the destination's drive cannot be named, because it is the sharper finding and the one a person can act on.
- **Disks not established.** No probe can name a drive the destination is on, so its volume, known or not, proves nothing about the drive under it. A network share mounted as a folder and a virtual disk are refused here. The finding is the destination's own, against no root.
- **A physical disk shared with a root**, against the first root that shares one.

**A root whose disks cannot be established is judged by its volume alone**, a network share among them. The judgement goes on to the roots after it, and names it.

**Every door that chooses a local destination says the same (`Agent/ServiceCommandHandler`).** A set's save, a draft naming its set, a referenced destination's move and an adoption each refuse such a destination, saying its drive could not be established. The save, the draft and the adoption ask for a drive this machine can name. A root not compared is said in the save's, the move's and the adoption's answer, and in the draft's warnings, in one set of words: "The drive under root '…' could not be established, so destination '…' was compared with it by volume only." A move is judged once for each set that references the destination; what is said of the destination's own drive is said once.

**A Debug build lets the binding stand and says so** ([ADR-0051](0051-local-destination-placement.md) Amendment 2), with the reason a Release build refuses: a drive that cannot be named cannot be shown to be apart from the one the files live on.

### Consequences

- **A Release build now refuses a local destination on:**
  - a network share mounted as a folder;
  - a mounted virtual hard disk or disk image;
  - a loop device;
  - a storage pool's virtual disk;
  - a memory file system;
  - a path whose volume and disks the platform will not name.

  Each was accepted until now. [ADR-0051](0051-local-destination-placement.md) §2's "an unknowable answer never refuses on a guess" now holds for a root only.
- **Only the choosing is gated, as before.** A standing binding on such a drive keeps loading and backing up.
- **What a standing binding's status says is unchanged.** The status derivation reads volumes (`Application/StatusModel`), as it has since [ADR-0051](0051-local-destination-placement.md). A standing binding on a root's volume is warned of in its status. One that fails only on its drive, shared with a root or not named, is not. §5's "its status warns" holds for the first kind alone.
- Held by:
  - `Application.Tests/LocalDestinationPlacementTests`:
    - a destination whose disks cannot be established is refused, against no root;
    - on a root's volume it is refused as same volume, even where its disks cannot be established;
    - one the volume probe cannot name is judged by its disks;
    - a root whose disks cannot be established is judged by its volume and named as not compared, and still refuses a destination on its volume;
    - a root not compared does not end the judgement of the roots after it;
    - of several roots on the destination's disk, the first is named.
  - `Hosts.Tests/LocalPlacementTests`:
    - a save and its draft refuse such a destination in the same words, and a move refuses it too;
    - a Debug build accepts it and says what a Release build refuses;
    - a root whose drive cannot be compared is said in the save's and the move's answers and in the draft's warnings, in the same words.
  - `Hosts.Tests/DestinationAdoptionTests`: an adoption onto such a destination is refused and stores nothing, and one beside a root whose drive cannot be compared adopts and says so.
- Ten mutants were run, and all ten were caught:
  - a destination whose disks cannot be established accepted;
  - its disks judged before its volume;
  - a root not compared left unnamed;
  - a root not compared ending the judgement;
  - the last root sharing a disk named, not the first;
  - the save, the draft, the move and the adoption each saying no root not compared;
  - a drive not established said as a shared volume.

  The first-root mutant survived until a test held which root is named.

## Amendment 12 (2026-12) — no set stays staging, whatever it names and whoever starts the agent

**Requirements:** FR-DEST-015 (amended: a staging set naming only a reserved kind is converted, and every runtime the agent starts over a set converts)

### Decision

**Every staging set is converted, a set naming nowhere a run can write included (`Agent/StagingConversion`).** [Amendment 3](#amendment-3-2026-12--2s-conversion-is-built) held such a set staging, because converted it backs up nothing where its staging archive still took each backup. The owner's direction is that no set stages. Converted, the set takes no copy here: a scheduled run is skipped, naming each destination and why (§3), and §4's warning says once it has had nowhere to write for too long. A person's run is refused, saying why. A save is refused until the set names somewhere a run can write, as for any direct-ship set.

**Every runtime the agent starts over a set converts (`Agent/AgentHost`).** That is the service, `agent run`, and each one-shot verb: `sync`, `retention`, `delete-snapshots`, `verify-destination` and `drill`. A verb run before the service's first start after an upgrade acts on the set as the service would, not on a staging archive no pass will keep. `agent setup` does not convert: it runs on a fresh installation, before any set exists.

**The notice saying a staging set could ship straight to its stores ([ADR-0196](0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md) Amendment 4) is no longer raised (`Agent/StagingCouldShipWatch`).** Conversion runs before it at every pass, so it could only ever resolve. One raised before the upgrade is resolved by the next pass.

### Consequences

- **No production path keeps a set staging past the first start or pass after an upgrade.** The staging capture path, its sweep, its trim, the flip and the staging branch of write-only provisioning are reached only by a test that asks a runtime not to convert. Step 7 removes them in the slices that follow, each with the suites that still drive them.

  > **2026-12:** all of it is gone: the trim ([Amendment 13](#amendment-13-2026-12--the-staging-trim-is-removed)), the sweep ([Amendment 14](#amendment-14-2026-12--the-staging-archives-sweep-is-removed)), the capture path, the flip and the staging branch of write-only provisioning ([Amendment 16](#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says)), and the branches that served an archive without its ship sink ([Amendment 17](#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go)).

- **A set naming only a reserved kind backs up nothing until it names somewhere a run can write.** Its staging archive stays as a read-only seed, and is drained and retired as any converted set's is (§2) once a destination holds its history.
- Held by `Hosts.Tests/StagingConversionTests`:
  - a set naming only a reserved kind is converted, and its scheduled run makes no staging archive;
  - a one-shot verb converts;
  - a standing could-ship notice is resolved by a pass.

## Amendment 13 (2026-12) — the staging trim is removed

**Requirements:** FR-GC-009 (amended: retention takes no blob from a staging archive)

### Decision

**Retention takes no blob from a staging archive (`Retention/RetentionRunner`).** [ADR-0034 §6](0034-hub-and-spoke-destinations.md#6-the-costs-accepted)'s trim deleted, from a staging archive, the historic data blobs every destination proved it held, so that staging paid for the current generation alone. No set stages now ([Amendment 12](#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent)). A converted set's archive is the seed its catch-up reads history from, and is retired whole once a destination holds that history (§2). A trim could only take from the seed before it had done its work. A direct-ship set's pass already planned none, because its store is its destinations (ADR-0034 §6's 2026-12 note).

**What went:**
- `Retention/StagingTrim`: the trim's plan, its execution, and the basis on which each destination vouched for a blob.
- The runner's two trim parameters.
- `Agent/ServiceCommandHandler`'s mapping of each destination kind to that basis.
- The trimmed counts in the collection's log event (2903), which now states what the sweep counted alone.

### Consequences

- A retention report has no "trimmed:" line, and no line naming a destination that stalled the trim.
- The sweep, the replication gate and per-destination convergence are unchanged: a snapshot still expires only once the destinations owed it hold it (FR-GC-009).
- Held by `Hosts.Tests/RetentionApplyVerbTests`: retention applied over a staging archive, every destination proving it holds every historic blob, takes none and says nothing of a trim. The trim's own suite and the verb tests of its verification mapping go with it.

## Amendment 14 (2026-12) — the staging archive's sweep is removed

**Requirements:** FR-VER-009 (withdrawn); FR-VER-003 (amended: a set's status reports no staging sweep); FR-RST-007 (amended: staging damage a restore reads around is kept for no repair)

### Decision

**No pass sweeps a staging archive.** [ADR-0095](0095-the-staging-archive-heals.md) re-read a staging set's staging archive in full, a circuit a week, and replaced what it found damaged there from a destination. Its job was due only for a set that stages, and no set stages past its first pass after an upgrade ([Amendment 12](#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent)). A converted set's staging archive is a seed, not a copy any destination is filled from as it is written: its catch-up copies history out of it, each destination proves what landed there (FR-VER-002), and it is retired whole once a destination holds that history (§2).

**What went:**
- The sweep and its record: `Agent/StagingSweepJob`, and `Application/StagingSweepStore` with its file, `staging-sweeps.json`.
- Its scheduling in `Agent/Scheduler`.
- Its repairs from elsewhere: `Agent/ReplicaSweepJob` repairs no staging copy a destination's length comparison proves unsound, and a restore's read-around in `Agent/ServiceCommandHandler` records nothing of what it found in a staging archive.
- Its report:
  - the staging damage that held a set degraded, in `Application/StatusModel`;
  - contract 1.63's `staging_sweep` on a set's status, withdrawn by contract 1.111 under the pre-release rule, as 1.31 withdrew the recovery kit's fields;
  - the CLI's `staging-sweep:` token on a set's line;
  - the console's staging archive line on a set's card.

**What stands.** The key binding and the source proof ADR-0095 added to every sweep: `Repository/VerifyEngine` binds a blob to the blob its key derives from, and `Repository/ReplicaSweep` binds every blob a destination's sweep reads and names a source copy a length comparison proves unsound, so the destination is not failed for it.

### Consequences

- **A converted set's seed is read, not swept.** Rot in it while it waits is met by the catch-up that copies from it. The destination's proof of what landed fails, and the set's other copies or its next backup supply the blob, as for any destination's damage. A seed is retired once drained, so it waits days, not years.
- **A file an earlier version wrote, `staging-sweeps.json`, is left in the state directory and read by nothing.** It holds keys and times, no content.
- **A client reading a service from 1.63 to 1.110 skips `staging_sweep`** as it skips any member it does not know, and neither the CLI nor the console draws it.
- Held by:
  - `Hosts.Tests/StagingArchiveUnsweptTests`: a set held staging, with a staging blob rotted after its sync, is left as it is by a pass, which keeps no sweep record and raises no staging notice.
  - `Api.Tests/ContractAdditiveFieldsTests`: a set's status carries no `staging_sweep`, and a client reads past one from an older service.
  - `Web.Tests/ConsoleDestinationCardTests`: the set card reads no staging sweep.
  - The sweep's own suites go with it.

## Amendment 15 (2026-12) — every runtime converts

**Requirements:** FR-DEST-016 (amended: no runtime leaves a staging set as it stands)

### Decision

**The option that let a runtime leave its staging sets as they stood is removed.** [Amendment 12](#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent) made every runtime the agent starts over a set convert. A runtime a test started converted only when asked, so the suites of the staging path could keep the staging sets they exercised. Those suites now stand on the archive an older build left, or are gone, and the option with them. Whoever starts the runtime:

- `Agent/ServiceRuntime` converts every staging set as it starts;
- `Agent/StagingConversion` converts one written into the file by hand at the next pass;
- `Agent/StagingRetirement` drains a converted set's archive at each pass;
- `Agent/FanOut` counts a peer's declared blobs towards that drain.

**What went with it.** The cases of the staging path itself, each beside a direct-ship case of the same behaviour:

- a staging set rolled back with its archive and healed, from a local path and over a peer's retrieval session;
- the deltas a staging archive retires;
- a staging set's peer proved by the challenge its push makes, and that peer's share and rotating sample;
- a staging set's sync after a format upgrade;
- a drill passing from the replica with the staging archive ruined;
- a restore reading around a rotted staging copy;
- a staging archive opened as a restore source;
- a staging set's compaction and the clock skew its sync read.

The saves that flipped a set's shape, kept a staging set as it stood, or were refused while a run was live go too, and so do retirement refused for a set still staging and the cases of a runtime not asked to convert.

**What stays stands on a converted set.** The retirement command's refusals beside a store and a peer, and its orphan case, seed the destination while a run is held live: the pass's drain then keeps the archive for the command to judge. The migration cases and a delta the metadata store retired are refused by the command while history is missing, and retired by the pass once it is not. No-pass-sweeps-a-staging-archive ([Amendment 14](#amendment-14-2026-12--the-staging-archives-sweep-is-removed)) holds on a converted set's archive, with a second path away so the drain keeps it across the pass.

### Consequences

- **The staging capture path, the flip on save and the staging branch of write-only provisioning remain, reached by no runtime.** The next step removes them.

  > **2026-12: not so ([Amendment 16](#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says)).** The service reads its configuration file afresh at every use, so a set written back to staging by hand reached all three before the next pass converted it. They are gone.

- **An object in a converted set's archive that is no sealed blob keeps the archive until a person looks.** The catch-up copies it with the rest, the destination's proof of what landed fails on it, and the drain waits for every destination in sync. This was found when the orphan case planted its stand-in, sixty-four bytes that are no blob, before the seeding pass; the case plants it after, as it did before.
- Held by:
  - `Hosts.Tests/StagingConversionTests`, `Hosts.Tests/StagingDrainTests`, `Hosts.Tests/StagingDrainBeyondALocalPathTests`, `Hosts.Tests/DirectShipMigrationTests` and `Hosts.Tests/DeltaRetirementServiceTests`, on runtimes started with no option.
  - Four mutants, each putting one of the four gates back, were killed: start-time conversion by 9 cases, conversion at the pass by 3, the drain by 7, and the declared blobs by the peer drain's case.

## Amendment 16 (2026-12) — a set ships straight whatever the file says

**Requirements:** FR-DEST-015 (amended: nothing the service does with a set reads its shape from the file)

### Decision

**Nothing the service does with a set reads its shape from the configuration file.** [Amendment 15](#amendment-15-2026-12--every-runtime-converts) said the staging capture path, the flip on save and the staging branch of write-only provisioning were reached by no runtime. That was not so. The service reads its configuration file afresh at every use, and the conversion writes a staging set back as shipping straight only as the service starts and at each pass. Between two passes, a set written back to staging by hand, or one whose conversion would not save:

- took a person's run into a new staging archive;
- was provisioned write-only into one;
- was kept staging by a save;
- and was listed as staging.

Now:

- `Agent/ServiceRuntime` opens every set's metadata store and writes through the ship sink. The staging capture path is gone, and the archive an older build left is migrated at the set's first open whatever the file says.
- `Agent/ServiceCommandHandler` refuses a save asking for a staging archive, whatever the file said of the set before. It writes every set it saves as shipping straight, and lists every set so.
- The flip went with the save. No save changes a set's shape, so none is refused under a live run, lets go of the set's open archive or queues a seed.
- Write-only provisioning makes the set's metadata store, a removal names it, and a restore source opened on the set is it.
- `Agent/Scheduler`, `Agent/FanOut` and `Agent/StagingRetirement` no longer ask whether a set with an older build's archive ships straight. The retirement command no longer refuses a set the file says stages.
- Retention's word on a set it cannot walk (FR-GC-005, [ADR-0232](0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)) no longer passes over a set the file says stages. Such a set, naming a peer and no local path, is the shape retention cannot walk outside a run, like any other.
- `Agent/StagingConversion` still writes a staging set back as shipping straight, so that the file says what the service does. It no longer waits for the set's run to settle, since nothing holds the set open as staging to be swapped out.

The configuration itself, `Agent/DiagnosticBundle`'s rendering of it and the start-up log still say what the file says.

### Consequences

- **A save of a set written back to staging by hand writes it back as shipping straight.** One naming no shape is accepted; one asking to keep the set staging is refused, saying that no set stages. A staging set is no longer saved as it stands.
- **The conversion's warning that the configuration would not save** (event 3802) says the sets ship straight all the same.
- **The archive handle's ship sink is never absent now.** The branches that served a handle without one, and the staging copies they named to repairs, sweeps and restores, are reached by nothing. The next step removes them.
- Held by:
  - `Hosts.Tests/HandWrittenStagingFlagTests`: a person's run, the listing, both saves, the removal, a restore source and the retirement command, of a set written back to staging by hand;
  - `Hosts.Tests/WriteOnlySetTests`: provisioning one;
  - `Hosts.Tests/StagingConversionTests`: a pass converts a set whose run is live, and the run lands at its destination;
  - `Hosts.Tests/RetentionWalkShapeTests`: a set the file says stages, beside a peer alone, is the shape retention cannot walk.

  The first seven were red before the change, and the retention case's row was turned round by it. Ten mutants, each putting one of the flag's readings back, were killed, each by its own case: the open, the listing, the save keeping a staging set as it stands, the save keeping the file's shape, the removal, write-only provisioning, the conversion waiting for a live run, the restore source, the retirement command's refusal of a set the file says stages, and retention's word on a set it cannot walk.

## Amendment 17 (2026-12) — every archive ships straight, and the staging branches go

**Requirements:** FR-DEST-018 (amended: the heal copies metadata alone)

### Decision

**An archive handle always carries its ship sink.** Since [Amendment 16](#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says) every set opens through the sink, so a handle without one is never made. `Agent/ArchiveHandle` now requires it, and every branch that served a handle without one goes:

- **The staging heal.** [ADR-0062 Amendment 2](0062-the-destination-is-the-rollback-witness.md#amendment-2--a-staging-set-is-healed-too-bounded-by-the-history-it-lacks-2026-09) copied a staging set's content back, bounded by the closure of the snapshots it lacked. `Agent/ServiceRuntime` now heals every set as §4 of that record heals a direct-ship one: the destination's metadata into the metadata store, the catalogue rebuilt from the destination. The closure walk and log event 3777 go with it, and the ledger's failure wording names the metadata alone.
- **The notice that a destination is ahead** loses its staging wording.
- **In `Agent/FanOut`:** a peer's keep-set always walks the catalogue's placements, and the converge spare is computed for every set.
- **In `Agent/SetCopies`:** the staging archive is never among a set's other copies, for a repair, a peer's sweep or a restore's read-around. The unused staging repairer goes, and a restore names no own copy.
- **In `Agent/BackupRunner`:** the run's hooks are always called.
- **In `Agent/ServiceCommandHandler`:** a retention pass and a deletion pass always read through the sink, and a set's status always takes the destinations a run is writing from it.

The sink's fallback to the staging archive an older build left stays. A migrating set still reads its history there until the drain or the retirement command retires it, and that is what `Agent/StagingRetirement` and the scheduler's read-through hold.

### Consequences

- **Nothing the service does changes.** No set reached these branches since Amendment 16. The red was the copy list's staging option, gone from the test that names it; the suites that cover each path pass unchanged.
- **The help text** of `agent run` and of a refused `--repo` say that `--archives` names where an older build kept a set's staging archive, which the service migrates.
- Held by every suite over the fan-out, the heal, repairs, sweeps and restores, unchanged.

## Amendment 18 (2026-12) — what a person reads names no staging archive

**Requirements:** FR-GC-009 (amended: the deferral warning names what the hold keeps), FR-VER-006 (amended: the refusal names what declining costs)

### Decision

**Nothing a person reads names a staging archive or a staging trim a set no longer has.** Four wordings still did:

- **The deferral warning.** A retention pass that holds expired history for a destination past its deferral bound warned that "the staging archive keeps growing". No set has one: what the hold keeps is the history at the set's other destinations. `Agent/ServiceCommandHandler` now says so, in one named helper the test reads.
- **The refusal of `acknowledged-none`.** A local path, bucket or container that declined verification was refused because declining "costs the staging trim its licence", a trim [Amendment 13](#amendment-13-2026-12--the-staging-trim-is-removed) removed. The cost now named is the real one: a copy that could never be reported verified. `Application/ClientConfiguration` and `Application/DestinationConfiguration` say the same in their comments.
- **The console's verify card** was titled "Verify the staging archives". The service verifies each set's stored blobs where its destinations keep them, and the card now says that.
- **The console's set-removal dialog** said the set's staging archive stays on disk. What stays is the set's records here and its destinations' copies.

The console keeps the words it shows for a set an older service still reports as staging, in the restore wizard's source list and the set editor, because the console can meet such a service.

### Consequences

- **Each wording is held by a test.** Each test was red on the old words and is green on the new: `Hosts.Tests/RetentionDeferredNoticeTests`, `Application.Tests/ClientConfigurationTests` and two in `Web.DomTests`.
- **The deferral warning is held as words alone.** The bound is a day at least, the service keeps no clock a test can move, and the gate that decides to raise it is held by `Retention.Tests/ReplicationGateTests`.

## Amendment 19 (2026-12) — the notice of a whole copy and the refusal to capture name no staging archive

**Requirements:** FR-GC-010 (amended: the notice of a whole copy names the set's archive), FR-DEST-015 (amended: the refusal to capture with nowhere to ship names no staging archive)

### Decision

**Two more wordings named a staging archive no set has.** [Amendment 18](#amendment-18-2026-12--what-a-person-reads-names-no-staging-archive) changed four, and these two were missed:

- **The notice of a whole copy.** A destination under a retention policy that receives a whole copy instead of its keep-set raises a notice saying why. Where the set's snapshots would not decode, or the keep-set's closure would not walk, the notice blamed "the staging archive", and every reason but a newer format ended "until staging is repaired". The fault is in the set's archive, which a converge reads the set's snapshots from, and the notice now says so. `Agent/FanOut` builds the words in one named helper, so a test reads each reason's words without the fault that raises it.
- **The refusal to capture with nowhere to ship.** A run that could reach no destination was refused "with no staging archive", as if a set might have one. It now says that a set keeps no copy of its backups on this machine, which is why a capture with nowhere to ship has nothing to promise. `Agent/DestinationShipSink` raises it.

### Consequences

- **Each wording is held by a test that was red on the old words.** `Hosts.Tests/ConvergenceNoticeTests` reads every reason's notice, `Retention.Tests/DestinationConvergenceTests` raises the notice for a snapshot that will not decode and reads it there, and `Repository.Tests/EndToEnd/AgentPassTests` reads the refusal of a run whose only destination is away.
- **The remedy the notice names is unchanged.** It still asks for the set's archive to be repaired, and names `check`, for every reason but a newer format. A store whose listing lags, or a keep-set reaching an object the catalogue places nowhere, is not damage `check` will find. This amendment changes where the notice places the fault, not the remedy it gives for those two.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (specified only) | The owner's direction: no set stages, a destination offline at a scheduled backup is skipped, one offline too long is warned of on the console and by email, and a local destination's physical disk must be established and differ from the roots'. Existing staging sets are converted at upgrade; an unknown disk is refused. Nothing built yet. |
| 2026-12 | Amended (partly built) | [Amendment 1](#amendment-1-2026-12--1-is-built): §1 built. `Agent/ServiceCommandHandler` gives a set that names no shape the direct-ship one and refuses a save that would make a set stage; the console's set editor offers no shape and sends a new set as direct-ship. Held by `Hosts.Tests/DirectShipTests`, `Web.DomTests/NewSetWizardDomTests`, `Web.DomTests/LeaveOnlineOnlyDomTests` and `Web.Tests/ConsoleAdminScriptTests` |
| 2026-12 | Amended (partly built) | [Amendment 2](#amendment-2-2026-12--3-is-built): §3 built. `Agent/BackupRunner` skips a scheduled run whose set can reach no destination, in a new `Domain/Jobs/JobState`, Skipped (contract 1.109), and `Application/JobStateStore` anchors the set's schedule on it. Held by `Hosts.Tests/ScheduledSkipTests` and `Application.Tests/SkippedRunJournalTests`. |
| 2026-12 | Amended (partly built) | [Amendment 3](#amendment-3-2026-12--2s-conversion-is-built): §2's conversion built. `Agent/StagingConversion` makes every staging set naming somewhere a run can write direct-ship, as `Agent/ServiceRuntime` starts and at each pass of `Agent/Scheduler`, and saves the configuration; a set with a live run waits for it to settle. Held by `Hosts.Tests/StagingConversionTests`. |
| 2026-12 | Amended (partly built) | [Amendment 4](#amendment-4-2026-12--2s-drain-is-built): §2's drain built for local paths. `Agent/StagingRetirement` makes the retirement command's check at each pass of a converting service, once the catch-up has brought every destination in sync, and retires the archive, resolving its notice and raising one that says what went. Held by `Hosts.Tests/StagingDrainTests`. |
| 2026-12 | Amended (partly built) | [Amendment 5](#amendment-5-2026-12--a-peers-and-a-stores-holdings-count-towards-the-drain): §2 built. `Agent/StagingRetirement` counts what an object store lists and what a peer declared at the end of the pass's own push to it, which `Agent/FanOut` keeps in `Agent/PeerDeclarations` when the push's receipt verified; the retirement command refuses a set naming a peer, which the pass retires. Held by `Hosts.Tests/StagingDrainBeyondALocalPathTests`. |
| 2026-12 | Amended (partly built) | [Amendment 6](#amendment-6-2026-12--4s-warning-on-the-console-is-built): §4's warning on the console built. `Application/DestinationConfiguration` states how long a destination may be away (`offline_warning_days`, seven where absent; configuration schema 14); `Application/DestinationContactStore` keeps when each was first seen and last reached by a probe; `Agent/OfflineWatch` raises and resolves the notice at each pass. Held by `Hosts.Tests/DestinationOfflineWarningTests`, `Application.Tests/OfflineWarningSettingTests` and `Application.Tests/DestinationContactStoreTests`. |
| 2026-12 | Amended (partly built) | [Amendment 7](#amendment-7-2026-12--the-time-is-set-through-the-service): §4's time set through the service. `Api/Results` gives the destination's descriptor `offline_warning_days` (contract 1.110), which `Agent/ServiceCommandHandler` lists and sets, null keeping, zero clearing and below zero refused; the CLI's `destination-settings` and the console's destination form show and change it, and `Agent/DiagnosticBundle` carries it. Held by `Hosts.Tests/ConfigurationCommandTests`, `Hosts.Tests/ClientModeTests`, `Hosts.Tests/DiagnosticBundleTests` and `Web.DomTests/ConfigEditingDomTests`. |
| 2026-12 | Amended (partly built) | [Amendment 8](#amendment-8-2026-12--4s-email-setting-and-the-client-that-sends-it): §4's email setting and client built. `Application/EmailConfiguration` names the SMTP server, security, sender, recipients and account (configuration schema 15), refusing by name any security that is not TLS; `Agent/SmtpMailer` sends one message over STARTTLS or TLS from the first byte, to a certificate this machine trusts, signing in only over TLS. Nothing sends the warning yet. Held by `Application.Tests/EmailSettingTests` and `Hosts.Tests/SmtpMailerTests`. |
| 2026-12 | Amended (partly built) | [Amendment 9](#amendment-9-2026-12--4s-warning-is-sent-by-email): §4 built. `Agent/WarningMail` sends each pass's warnings still owed a message through `Agent/SmtpMailer`, once, in one message, and `Application/NoticeStore` keeps when each was sent; a send that fails is logged and said in a notice beside each warning, and tried again until it goes, the warning resolves or no email is named. Held by `Hosts.Tests/OfflineWarningEmailTests`. |
| 2026-12 | Amended (partly built) | [Amendment 10](#amendment-10-2026-12--5s-probes-the-disks-behind-a-volume-on-every-platform): §5's probes built. `Filesystem.Local/PhysicalDisk` answers the disks behind a volume on Linux (through device-mapper and md layers, its device number read as statx gives it), Windows (the volume's disk extents) and macOS (`diskutil`, an APFS volume's physical stores), and `Application/LocalDestinationPlacement` refuses a destination sharing any disk with a root. A disk that cannot be established is still accepted. Held by `Filesystem.Tests/PhysicalDiskTests` and `Application.Tests/LocalDestinationPlacementTests`. |
| 2026-12 | Amended (partly built) | [Amendment 11](#amendment-11-2026-12--5-is-built-a-drive-no-probe-can-name-is-refused): §5 built. `Application/LocalDestinationPlacement` answers a finding, refusing a destination whose disks cannot be established, and the roots it judged by volume alone; `Agent/ServiceCommandHandler` refuses such a destination at a set's save, a draft, a move and an adoption, saying so, and names a root not compared. Held by `Application.Tests/LocalDestinationPlacementTests`, `Hosts.Tests/LocalPlacementTests` and `Hosts.Tests/DestinationAdoptionTests`. |
| 2026-12 | Amended (partly built) | [Amendment 12](#amendment-12-2026-12--no-set-stays-staging-whatever-it-names-and-whoever-starts-the-agent): step 7 begun. `Agent/StagingConversion` converts every staging set, one naming nowhere a run can write included; every runtime `Agent/AgentHost` starts over a set converts, each one-shot verb among them; `Agent/StagingCouldShipWatch` raises no notice and resolves one still standing. Held by `Hosts.Tests/StagingConversionTests`. |
| 2026-12 | Amended (partly built) | [Amendment 13](#amendment-13-2026-12--the-staging-trim-is-removed): the staging trim removed. `Retention/RetentionRunner` takes no blob from a staging archive, and `Agent/ServiceCommandHandler` maps no destination to a basis for one. Held by `Hosts.Tests/RetentionApplyVerbTests`. |
| 2026-12 | Amended (partly built) | [Amendment 14](#amendment-14-2026-12--the-staging-archives-sweep-is-removed): the staging archive's sweep removed. Nothing sweeps, repairs or reports a staging archive; `Agent/Scheduler` queues no such sweep, `Agent/ReplicaSweepJob` repairs no staging copy, and contract 1.111 withdraws `staging_sweep`. Held by `Hosts.Tests/StagingArchiveUnsweptTests` |
| 2026-12 | Amended (partly built) | [Amendment 15](#amendment-15-2026-12--every-runtime-converts): every runtime converts. The option that let one leave its staging sets as they stood is removed: `Agent/ServiceRuntime`, `Agent/StagingConversion`, `Agent/StagingRetirement` and `Agent/FanOut` convert, drain and count a peer's declared blobs whoever started the runtime. The staging path's own cases go. Held by `Hosts.Tests/StagingConversionTests`, `Hosts.Tests/StagingDrainTests`, `Hosts.Tests/StagingDrainBeyondALocalPathTests` and `Hosts.Tests/DirectShipMigrationTests`. |
| 2026-12 | Noted | Step 7: every suite that drove the agent over the staging path ships straight, the last two a peer's retention under instruction (`Hosts.Tests/PeerRetentionInterruptionTests`, `Hosts.Tests/PeerRetentionReplayTests`). `Agent/AgentHost`'s hook that kept a set staging is removed, and `Agent/AgentPass` converts as the agent does. `Agent/ServiceRuntime` still converts only when asked, for the conversion suites |
| 2026-12 | Amended (partly built) | [Amendment 16](#amendment-16-2026-12--a-set-ships-straight-whatever-the-file-says): a set ships straight whatever the file says of it. `Agent/ServiceRuntime` opens no staging archive, and `Agent/ServiceCommandHandler` refuses a save asking for one whatever the file said before, writes and lists every set as shipping straight, and provisions a write-only set in its metadata store. The flip on save is gone, and `Agent/StagingConversion` no longer waits for a live run. Held by `Hosts.Tests/HandWrittenStagingFlagTests`, `Hosts.Tests/WriteOnlySetTests` and `Hosts.Tests/StagingConversionTests`. |
| 2026-12 | Amended (partly built) | [Amendment 17](#amendment-17-2026-12--every-archive-ships-straight-and-the-staging-branches-go): every archive handle carries its ship sink. `Agent/ArchiveHandle` requires one, and the branches that served a handle without one go from `Agent/ServiceRuntime`, `Agent/FanOut`, `Agent/SetCopies`, `Agent/ReplicaRepairer`, `Agent/BackupRunner` and `Agent/SyncSource`, among them ADR-0062 Amendment 2's staging heal. |
| 2026-12 | Amended (partly built) | [Amendment 18](#amendment-18-2026-12--what-a-person-reads-names-no-staging-archive): what a person reads names no staging archive. `Agent/ServiceCommandHandler`'s deferral warning names the history the set's other destinations keep; `Application/ClientConfiguration` refuses an unverifiable local path, bucket or container as a copy never reported verified; the console's verify card and set-removal dialog name every set's backups and its records here. Held by `Hosts.Tests/RetentionDeferredNoticeTests`, `Application.Tests/ClientConfigurationTests`, `Web.DomTests/ConsoleViewsDomTests` and `Web.DomTests/ConfigEditingDomTests`. |
| 2026-12 | Built | Step 7 done, and every step with it. What still carries the staging name is the upgrade of an older build's installation (`Agent/StagingConversion`, `Agent/StagingRetirement`, `Agent/StagingCouldShipWatch`), a field of the contract and the configuration a set from an older file is converted from, the console's words for an older service, and the historical names of `Retention/StagingMark` and `Retention/StagingSweep`, which serve every set's retention. |
| 2026-12 | Built (amended) | [Amendment 19](#amendment-19-2026-12--the-notice-of-a-whole-copy-and-the-refusal-to-capture-name-no-staging-archive): the notice of a whole copy names the set's archive, and the refusal to capture with nowhere to ship names no staging archive. `Agent/FanOut` builds the notice's words, and `Agent/DestinationShipSink` raises the refusal. Held by `Hosts.Tests/ConvergenceNoticeTests`, `Retention.Tests/DestinationConvergenceTests` and `Repository.Tests/EndToEnd/AgentPassTests`. |
