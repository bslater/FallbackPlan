# Open questions

**Status:** live document

Decisions that are deliberately unresolved, who owns them, and what they block. An ADR in `Proposed` state carries the analysis; this page tracks the ones still needing a human answer.

---

## Q2 — Third-party reader licence and reuse posture

**Owner:** project maintainer, with legal review · **Blocks:** Phase 5 · **ADR:** [0015](adr/0015-legacy-importer-isolation.md)

The original proposal cites a community reader project as evidence that a legacy service's archives can be read, and instructs that its licence be reviewed before any reuse. **That licence has not been verified** — it could not be checked from the environment this review was produced in, and it is not asserted anywhere in this document set.

Required before any parser work:

1. Verify that reader's licence and its compatibility with Q1's answer.
2. Decide reuse posture: direct reuse (if compatible), documentation-only reference, or full clean-room with an independent implementer who has not read the source.
3. Confirm the interoperability position for reverse engineering in the target jurisdictions.

**Constraint regardless of the answer:** no parser work begins before this gate passes. Reading source under an incompatible licence contaminates the clean-room option permanently, so the sequence matters more than the speed.

---

## Q3 — Product name and trademark

**Owner:** project maintainer, with legal review · **Blocks:** first public release · **Review finding:** [M7](review/2026-08-architecture-review.md#m7--naming-proximity-to-an-incumbent-carries-trademark-risk)

"FallbackPlan" shares a structure, a domain, and a rhyme with the name of a well-known incumbent product, and the project's most visible advertised capability is reading that product's archives. That combination is what makes a confusion argument easy to state.

This is a flag rather than a legal opinion. It should be assessed alongside Q2 — the same review, the same lawyer — while renaming is still cheap. It becomes expensive the moment a repository format, a wire protocol, and a package name carry it.

---

## Q5 — Segmentation default

**Owner:** engineering · **Blocks:** format v1 freeze · **ADR:** [0002](adr/0002-segmentation-strategy.md)

`fixed-v1` is the v1 default and `cdc-v1` is specified alongside it. The corpus benchmark decides whether the default changes. Deferring this past the freeze — as originally planned — would have meant discovering the answer after users had committed data ([H1](review/2026-08-architecture-review.md#h1--fixed-size-segmentation-is-under-argued-and-its-review-is-scheduled-after-the-point-of-no-return)).

Needed: a corpus that actually represents the target workloads — documents, photographs, VM images, source trees, mailboxes — rather than synthetic data, which flatters CDC and fixed-size in different and misleading ways.

---

## Q6 — Segment hash function

**Closed (2026-09): SHA-256 is kept.** See [ADR-0004 Amendment 1](adr/0004-segment-hash-function.md#amendment-1-2026-09--sha-256-is-kept-and-there-is-no-profile-field-to-change-it-through) and the [benchmark](segment-hash-benchmark.md).

The question was SHA-256 in-box against a BLAKE3 native binding, to be confirmed against a benchmark. Two things moved before it was answered:

- **A managed BLAKE3 now exists**, so the portability objection is gone.
- **Hashing binds only in one case.** The benchmark found it to be the binding constraint only on processors without the SHA extensions, and only on incompressible data. There SHA-256 runs at 359–435 MiB/s on one thread, about the 400 MB/s target.

The owner kept SHA-256, for three reasons:

- Changing it would be a format change, because no field records the content hash. The "profile field allowing another later" that the recommendation leaned on never existed.
- The faster candidate would be a third-party implementation of the function deduplication decides on.
- The case that pays is narrow, and shrinking.

---

## Q7 — Performance targets

**Owner:** engineering · **Blocks:** nothing; revised continuously

The targets in [`requirements/non-functional.md`](requirements/non-functional.md) are initial and some will be wrong. Revise after Phase 0 benchmarks, and **record each revision** rather than silently editing — a target that quietly moves to meet the measurement is not a target.

---

## Q8 — Reference-machine definition

**Owner:** engineering · **Blocks:** benchmark comparability

The reference machine in [`requirements/non-functional.md`](requirements/non-functional.md#reference-machine) is a starting point. It needs to be pinned to something reproducible — a specific CI runner class or documented hardware — before published numbers mean anything across time.

---

## Q9 — Repository-server scope

**Owner:** product · **Blocks:** Phase 2 design detail

Repository-server mode is described as an ownership model but its administrative surface is undefined: multi-user households, quota delegation, policy locks, and per-device grants. Enough is specified for the format to be correct; the product surface is not.

---

## Q10 — Padding policy

**Closed (2026-12): option (b), Padmé for every set in a repository, built.** The maintainer chose it. From format 10, the format a repository is now created at and a set is upgraded to, a writer stores every record it frames in a blob, data and metadata alike, under compression profile `zstd-padme-v1` at its frame's Padmé length, leaving a full segment as it is ([ADR-0224](adr/0224-format-10-a-records-stored-length-is-padded.md), [10 §4.2](../specifications/repository-format/10-compression.md#42-padded-records-zstd-padme-v1)). The committed `fixture-repository-v10` and `records-v10.json` hold its read contract. The question, its model and its options as they stood are kept below.

**Owner:** engineering, with security review · **Blocks:** nothing in v1

[`threat-model.md` T-11](threat-model.md#t-11-metadata-side-channels) proposes optional record padding for high-sensitivity backup sets. Bucket granularity, storage cost, and whether it is per-set or per-repository are undecided. It is optional in v1, so this can wait — but the format should be checked to confirm it can express padding without a version bump.

**Checked (2026-12): it can pad, and padding alone would not hide what it is for.** A compression profile can carry padding without a version bump: profiles exist so that options can be added without a format break, and a reader refuses a profile it does not know ([00 §3](../specifications/repository-format/00-conventions.md#3-profiles)). But every record's cleartext header states `logical_length`, the plaintext length of what it holds ([04 §2](../specifications/repository-format/04-record.md#2-framing)), and a padding profile would pad the stored bytes beside it, leaving the exact length stated. Padding is worth deciding only once [Q29](#q29--should-a-records-header-state-its-plaintext-length) is. **(2026-12)** Q29 is decided, (b): from format 9 the header states no length. What padding would now hide is the stored length, which for a compressed record is its compressed size, and for a record stored uncompressed — anything the threshold judged incompressible — is its exact plaintext length. A file of one segment that does not compress shows a store its size through that alone.

**Modelled (2026-12): what each scheme costs and what it leaves.** The [padding model](padding-model.md) puts five schemes against none: power of two, Padmé, a 4 KiB granule, a 64 KiB granule, and every record padded to the segment size. It runs them over each band of lengths and over scale M's million files, with every record taken as stored uncompressed. File sizes there are log-normal with scale M's mean and a median of 4, 16 or 64 KiB, which is an assumption. Unpadded, 13 to 23 % of the files of one record show a store a stored length no other file in the repository has. Every scheme leaves none of them alone, and the schemes differ in the crowd and the cost:

- **Padmé** adds 1.0 to 2.2 KiB a file, at most 0.044 % of scale M and about 1.2 % on files of one record. It never adds more than 12 % to any record, and the median file of one record shares its stored length with 3 433 to 4 267 files.
- **Power of two** costs about 40 % on files of one record, for a crowd of 59 840 to 79 465.
- **Padding to the segment size** hides every file of one record among all of them, at 17 to 19 % of scale M and 6.7 to 17 times those files' own bytes.

No scheme hides a larger file's record count, which leaves 0.06 to 1.1 % of files alone under every scheme.

Building any scheme meets four constraints:

1. It needs a compression profile of its own, a zstd frame stating its size followed by a skippable frame of padding, which `zstd-v1` forbids.
2. It has to leave a full segment under `none`. That profile's framing would carry every full segment into the next stored length: 3.1 % of most of the repository's bytes under Padmé.
3. It holds per set only if the padding joins the reuse key. The key holds no compression profile ([09 §5](../specifications/repository-format/09-segmentation.md#5-deduplication-domain)), so a padded set reuses what an unpadded one stored. Per repository it holds without that.
4. It pads nothing written before it was turned on, because the compactor never opens a record.

The options:

- **(a)** Pad nothing, and record the residual in T-11 as accepted.
- **(b)** Padmé for every set in a repository.
- **(c)** Padmé for the sets that ask, with the padding in the reuse key.
- **(d)** Every record padded to the segment size for the sets that ask, with the padding in the reuse key.

Whether (b) is the default for a new repository is part of choosing it.

**Decided (2026-12): (b), Padmé for every set in a repository** — on by default for a new repository, and taken up by an existing one when it is upgraded. It is a format version, 10, because it is the repository's and not a set's ([ADR-0224](adr/0224-format-10-a-records-stored-length-is-padded.md)). A format-10 writer stores every record it frames, data and metadata alike, under compression profile `zstd-padme-v1`: one zstd frame stating its size, framed raw where the content did not compress, after one skippable frame of zero padding, at the frame's Padmé length ([10 §4.2](../specifications/repository-format/10-compression.md#42-padded-records-zstd-padme-v1)). A full segment is left as it is. The wire is built, tests first. This build reads and writes format 10 and still creates format 9; making 10 the default, with its committed fixture, is the next step, and closes this question. **(2026-12)** Format 10 is the default now, with its committed fixture, and the question is closed.

---

## Q11 — Physical hints in segment references

**Closed (2026-08): a hint exists, and it is not in the manifest.** See [ADR-0007 Amendment](adr/0007-logical-object-identifiers-in-manifests.md) and [specification 06 §10](../specifications/repository-format/06-manifests.md).

The question assumed the only place to put a hint was beside the segment reference, and neither it nor ADR-0007 recorded what that would cost. A manifest is identified by its own bytes, and the specification states that identical bytes for identical content across devices is what makes cross-device deduplication possible — so a device-specific hint inside a manifest would have disabled that quietly, in a way no single-device test could catch.

The hint is a separate optional object per snapshot instead. Emergency recovery gets its fast path, manifests stay byte-identical across devices, and absence is the normal case a reader already handles.

---

## Q13 — Device-level signature attribution

**Owner:** engineering, with security review · **Blocks:** nothing in v1 · **ADR:** [0020](adr/0020-ed25519-signing-key-semantics.md) · **Finding:** the signing key derives from the shared master key, so signatures cannot attribute anything to a single device

[ADR-0020](adr/0020-ed25519-signing-key-semantics.md) settled format v1: signatures are **repository-scoped** — they prove "a holder of the master key at generation *g* produced this" and no more. `device_id` and `writer_id` are attribution by claim, tamper-evident once signed but chosen freely by the signer. One repository member impersonating another is undetectable cryptographically; the mitigation is the writer-identity conflict alert ([T-18](threat-model.md#t-18-writer-identity-cloning)).

What remains open is whether a later format version should add **per-device signing keys**: device keypairs, an enrolment flow, a public-key registry object with its own integrity rules, and revocation. That buys real attribution — a compromised member can no longer sign as its neighbours — at the cost of a new object type and a trust bootstrap the current format deliberately avoids.

| Option | Trade |
|--------|-------|
| **Stay repository-scoped** | No new surface; multi-user trust rests on the conflict alert and on not admitting untrusted members |
| **Per-device keys + registry** | True attribution and member revocation; new object type, enrolment, registry integrity, key-loss recovery per device |

**Recommendation:** revisit when repository-server mode (Q9) is designed — multi-user households are where attribution starts to matter, and the two designs share an administrative surface.

**Not decided.**

---

## Q14 — Minimum passphrase length, and the globalization dependency behind normalisation

**Owner:** engineering, with security review · **Blocks:** nothing in v1 · **Spec:** [03 §2.1](../specifications/repository-format/03-keys.md#21-the-passphrase-is-constrained-too-and-the-primitive-will-not-do-it-for-you)

Specification 03 §2.1 requires refusing an empty passphrase (implemented — `Passphrase.Create` refuses it at the engine level, because Argon2id itself accepts one) and says an implementation SHOULD enforce a minimum length, refusing rather than warning. No number is specified. The engine carries `Passphrase.RecommendedMinimumLength = 12` as a named constant but does not yet enforce it — picking the number is a policy decision that deserves one deliberate pass (length alone versus a strength estimate, and what the recovery story says to a user whose old passphrase no longer meets the bar).

A related build decision is recorded here so it is not silently re-made: `InvariantGlobalization` was removed from `Directory.Build.props` (it had been set for reproducibility hardening) because NFC normalisation of passphrases — mandatory per 03 §2 — throws `PlatformNotSupportedException` for non-ASCII input in invariant mode. Correctness beat the hardening; the runtime now carries ICU. If invariant mode is ever wanted back, passphrase normalisation needs a vendored NFC path first.

**Decided** (2026-08, [ADR-0044](adr/0044-first-run-setup.md) §6): **a floor of `Passphrase.RecommendedMinimumLength` together with a small documented strength estimate**, enforced **at the setup boundary only**. The number was twelve at decision; ADR-0044's second amendment later raised it to **sixteen with composition rules** (an uppercase letter, two digits, a special character), keeping the boundary-only scoping this answer rests on.

Both halves of the question are answered. On *length alone versus a strength estimate*: a floor catches a four-character master key, and nothing else about length distinguishes `aaaaaaaaaaaa` from a real passphrase — so the floor is paired with an estimate scoring character-class variety and penalising a single repeated character, an unbroken run of one class, and short repeated cycles. Four bands; `TooShort` and `Weak` are refused, `Fair` and `Strong` pass. It is deliberately not zxcvbn: no dictionary, no breach corpus, and the ADR states that limitation rather than importing a corpus to hide it.

On *what the recovery story says to a user whose old passphrase no longer meets the bar*: it says nothing, because the rule never reaches them. `Passphrase.Create` is on the restore path as well as the create path and keeps refusing exactly the empty string; the policy lives where passphrases are **chosen**, not where they are **used**. Tightening it later can therefore never refuse to open a repository that was made legitimately — which for a backup product would turn a hardening change into data loss.

The globalization removal is decided and recorded above.

---

## Q18 — Streaming restored content to a remote client

**Owner:** product · **Blocks:** Phase 2 console work

[ADR-0028](adr/0028-service-boundary-and-deployment-topologies.md) §6 withholds file content from remote clients by default: a restore commanded from a console is written on the machine running the service. Whether to offer the opt-in — and what approval it should demand — is undecided. It is the difference between "administer a fleet" and "read a fleet", and the answer probably differs between a household and a managed estate.

---

## Q19 — Console identity and multi-operator access

**Owner:** product · **Blocks:** Phase 2 console work

A console pairs with each service it manages, and pairing is revocable at the service. What is undecided is what happens above that: whether several operators may share one console, whether a service can distinguish them, and whether an action taken through a console is attributable to a person rather than to the console's device identity. Shares an administrative surface with [Q9](#q9--repository-server-scope) and [Q13](#q13--device-level-signature-attribution), and should be settled with them rather than separately.

---

## Q22 — Sparse restore materialises zeroes

**Closed (2026-10): holes restore as holes,** option (a). See [ADR-0079](adr/0079-sparse-restore.md). The question as it stood is kept below.

**Owner:** maintainer · **Blocks:** nothing — but FR-ARCH-013's acceptance is currently claimed and not met

FR-ARCH-013 requires a sparse file to restore "without materialising zero payload". The restore path does the opposite: `RestoreEngine` writes explicit zero buffers into its spool for every hole, and the executor copies them to the destination — correct bytes, correct whole-file hash, and a fully allocated file where the source had holes. No sparse-allocation API (`SEEK_HOLE`/`fallocate` punch, `FSCTL_SET_SPARSE`) is called anywhere. The format is not implicated: hole extents are captured faithfully (ADR-0026); only the write-out ignores them.

Two honest resolutions, one to pick: **(a)** implement sparse-aware write-out — platform-specific work on both POSIX and Windows, with a test that asserts allocated size < logical size where the platform can report it; or **(b)** amend FR-ARCH-013's acceptance to say v1 restores holes as written zeroes, and keep sparse write-out as a later enhancement. What is not acceptable is the current state, where the requirement says one thing, the code does another, and the previously cited test could not tell the difference — the August 2026 restore pipeline review records it so it cannot persist silently.

## Q23 — Arming disaster recovery on a write-only repository

**Closed (2026-10): it was already armed.** The question was written against a claim design that was superseded before it was built. The claim that is built derives its key once, from the installation's passphrase at setup, and keeps the public half in the write credential a write-only service runs on ([ADR-0053](adr/0053-peer-claim-and-configuration-recovery.md) Amendment 1). Every offer publishes it to every destination, so no passphrase-bearing moment has to coincide with a session, and none of the three resolutions below is needed. `Hosts.Tests/PeerClaimTests` takes the order the superseded design could not survive, for a staging set and a direct-ship set: setup, then the passphrase gone from the service, then a peer paired, backed up to, and claimed back with the passphrase alone ([ADR-0053 Amendment 5](adr/0053-peer-claim-and-configuration-recovery.md#amendment-5-2026-10--a-write-only-installation-is-armed-at-setup)). The specification text that described the superseded design is withdrawn. The question as it stood is kept below.

**Owner:** maintainer · **Blocks:** arming disaster recovery for format-v2 sets only; v1 is unaffected

[ADR-0070](adr/0070-replica-claim-after-total-loss.md) arms disaster recovery by having a source register a passphrase-derived public key with each destination, during replication (peer-protocol 03 §3.2.1, since withdrawn). That works for a v1 set, whose service holds the passphrase and can derive the credential whenever a backup runs.

**It does not work unattended for a write-only (v2) set, and the reason is ADR-0042 working correctly.** A provisioned v2 service holds only the write bundle — metadata, content-id, key-id and signing sub-roots — each an independently one-way HKDF domain of the Argon2id root. It cannot reach back to that root, so it cannot derive `claim_public`, so an ordinary v2 backup cannot arm the recovery it will one day need. The ordering is the difficulty: the token is minted by the destination and the credential is derived from the passphrase, and a v2 service never holds both at once.

Three resolutions, one to pick:

**(a) Arm it at a passphrase-bearing moment.** Registration becomes an explicit act during provisioning, adoption, or a deliberate "arm this destination" verb — the occasions ADR-0042 §2 already admits the passphrase. Honest and safe, but it is a step a user can skip, and a disaster-recovery path that depends on remembering to arm it is one that will be found unarmed.

**(b) Derive the claim key from the write bundle instead of the root.** The service holds it, and a claimant re-derives it from the passphrase, so both ends work with no new ceremony. The cost is domain separation: a stolen write credential would then also claim. That is a smaller escalation than it first appears — claiming grants no ability to read v2 file contents, which stay sealed — but it does hand a compromised v2 hub the power to re-point attribution, and it should be weighed rather than assumed acceptable.

**(c) Make the token the destination's own identity fingerprint** rather than a fresh random value. The source then knows it from the grant at pairing time and can derive the credential at any passphrase-bearing moment without a round trip, which collapses the ordering problem. It keeps per-destination uniqueness — the property that stops a proof captured at one destination working at another — but it makes the token predictable, so it must not be relied on for anything but separation.

Until this is settled, a v2 set's replica is registered only if the passphrase happens to be present when a session runs, and peer-protocol 07 §5.3 (since withdrawn) makes an unregistered replica say so plainly rather than fail as a wrong passphrase.

## Q24 — What a snapshot holds per object it stores

**Closed (2026-11-28): built,** direction (b), spill what must wait. Every cost a snapshot held for each object it stores waits in its spool now, or is bounded by its configuration. See [ADR-0201](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md) and its Amendments 1 to 8. The notes below record each as it was built, and the question as it stood is kept below them.

> **2026-11: direction chosen — (b), spill what must wait** ([ADR-0201](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md)).
> The record tables are built: each uploaded blob's table waits in the
> session's spool, and publication reads them back one blob at a time as it
> cuts its deltas. So is the written set ([Amendment 1](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-1-2026-11--the-written-set-waits-in-the-spool)):
> an uploaded blob's records leave memory for an SQLite table beside the
> spill. What a session keeps per stored record fell from 160.6 bytes to
> 1.7. The files' references are still in memory, and the question stays
> open until they are not.

> **2026-11: the files' references are built** ([Amendment 2](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-2-2026-11--a-tree-snapshots-files-references-wait-in-the-spool)).
> Once a tree snapshot has written a captured file's manifest, the file's
> references wait in the same spill and its content ids are let go, and the
> catalogue reads the references back at the end: 1.0 byte kept per
> referenced segment, where it was 81 (re-measured 2026-11-28, once the
> publication's own frames had unwound; the first reading said 3.8 and 84).
> Every decision of ADR-0201 is built, and the question stays open for two
> costs outside them. A file holds its own references and content ids while it
> is archived, about 80 bytes a segment, so a single 2 TiB file still holds
> about 160 MB of them at 1 MiB segments until its manifest is written. And
> each captured file's result stays in memory until the snapshot publishes,
> 652 bytes a file measured over 20,000 small ones (first read as about
> 1.2 KB), which grows with how many files a snapshot captures: around 650 MB
> at a million.

> **2026-11-28: a file's own references are built** ([Amendment 3](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-3-2026-11-28--a-files-references-wait-in-the-spool-as-it-is-archived)).
> A file's references and content ids wait in the same spill as it is
> archived, a chunk of 65,536 held in memory, so a 2 TiB file costs a chunk of
> them rather than about 160 MB: 0.04 bytes a segment kept where it was 159.9.
> The question stays open for each captured file's result until the snapshot
> publishes, and for a file's holes, which the scanner gives as one list.

> **2026-11-28: each captured file's result is built** ([Amendment 4](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-4-2026-11-28--each-captured-files-catalogue-facts-wait-in-the-spool)).
> A tree snapshot's walk writes each version it creates to a log in the
> session's spool, what the catalogue records of it and the objects it needs,
> and keeps nothing of the file. The catalogue reads the log back at the end.
> The metadata blobs' record tables wait in the spill as data blobs' do, and
> the published snapshot counts its files rather than listing them. It keeps
> 0.6 bytes a captured file, where it kept 995.6. The question stays open for
> what the walk still holds per file until the snapshot publishes. A probe
> read about 320 bytes a file of it past its test source's own record, each
> folder's entries for the catalogue among it and most of it not yet traced.
> It stays open too for a file's holes, which the scanner gives as one list.

> **2026-11-28: what the walk holds per file is built** ([Amendment 5](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-5-2026-11-28--a-tree-snapshots-walk-keeps-its-hints-and-folders-in-the-spool)).
> Measured from within the walk, a quarter of the way through its files to
> three quarters, it held 214.9 bytes a file: each created version's
> source-identity hint and each folder's entries. Both wait in the spool now,
> and the walk holds nothing that grows with its files. Tens of bytes a folder
> stay, its trees' identifiers and access time. The question stays open for a
> file's holes, which the scanner gives as one list.

> **2026-11-28: a file's holes are built** ([Amendment 6](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-6-2026-11-28--a-files-holes-are-found-as-the-archive-reaches-them)).
> The scanner finds a file's holes as the archive asks for them, rather than
> keeping them in the file's entry as one list, and the archive keeps them as
> it keeps the file's references, a chunk in memory and the rest in the
> spill. A scanned entry keeps 0.1 bytes a hole, where it kept 16.1. The
> question stays open only for what the walk keeps for each folder, its
> trees' identifiers and access time, tens of bytes a folder.

> **2026-11-28: what the walk keeps per folder is built** ([Amendment 7](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-7-2026-11-28--a-tree-snapshots-walk-keeps-its-trees-and-their-access-times-in-the-spool)).
> The identifier of every tree the walk writes, and the access time each
> folder's head states, wait in the spool a chunk of 1,024 at a time, and the
> catalogue reads them back as it records them. The walk held 36.5 bytes a
> folder and now holds nothing that grows with them. Tracing it found one cost
> not yet measured: a folder taken as the snapshot before held it (ADR-0186)
> is read from the catalogue whole, every folder below it with its entries,
> and kept until the walk ends. The question stays open for that.

> **2026-11-28: a folder taken unwalked is built** ([Amendment 8](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md#amendment-8-2026-11-28--a-folder-taken-as-the-snapshot-before-held-it-waits-in-a-spool)).
> The one read the decision makes of such a folder goes to a spool of the
> run's as it is read, and the walk takes it from there a folder at a time. A
> run held 104.6 bytes for each entry it took unwalked and now holds 2.6.
> Every cost named here is built and measured. The memory gate over 32 GiB
> read its live set at 62.5 MiB over its first judged half and 63.6 MiB over
> its second, where it once grew 0.4 to 0.6 MiB a GiB. That is the chunk of
> its one file's references Amendment 3 holds, which its 26,263 segments never
> fill, and which stops at 65,536 segments, about 5 MiB. The question is
> closed. What processing adds over idle, 340 MiB on that run, is the
> pipeline's working set, which the proof obligation for bounded memory holds.

**Owner:** maintainer · **Blocks:** FR-ARCH-002's 2 TiB acceptance, and NFR-PERF-001 for any snapshot that stores more than a few hundred gigabytes

A snapshot keeps a little memory for every record it stores and every segment it reads, for as long as it runs. Over 32 GiB of unique content (2026-11, `PerformanceTests/MemoryBoundProof`), the live set grows by about 0.4 to 0.6 MiB per GiB, some 500 to 700 bytes per stored segment. Three things hold it:

- **Each stored record's entry in its blob's record table.** `ArchivedBlob` keeps the table in memory, because index-delta publication projects the snapshot's entries from it once the snapshot ends.
- **Each stored record's claim in the session's written set.** The claim settles which of two concurrent duplicates is written, and the set lives as long as the snapshot's session.
- **Each segment's reference and content id on its file's result.** The references are the manifest's content.

None of it is a leak, since each is read when the snapshot publishes. But a 2 TiB file holds on the order of a gigabyte of it, and so does a first backup of a few terabytes. That is past NFR-PERF-001's 256 MB for the file and its 1 GB for the agent at scale L. A file's bytes, by contrast, never sit in memory beyond the pipeline's buffers.

Three directions, not exclusive:

**(a) Publish as the snapshot goes.** Index deltas could be published per run of blobs rather than once at the end, so a blob's record table is dropped once its entries are in a delta. What has to be settled is what protects the objects those deltas name before any published snapshot does.

**(b) Spill what must wait.** Record tables, and the written set beyond the claims still in flight, could go to the session's spool directory, which is on disk already, and be read back at publication. Memory stays bounded; the price is disk traffic at publication.

**(c) State the cost instead.** NFR-PERF-001 and FR-ARCH-002 could bound memory by configuration plus a fixed cost per object a snapshot stores, with scale L's agent memory sized against it. That is honest about what is built, but it leaves a 2 TiB file at a gigabyte.

Until this is settled, the memory gate's growth allowances absorb the growth at the size it runs: 4 to 6 MiB of live set from one half of a 32 GiB run to the next.

---

## Q25 — The largest file one manifest can describe

**Closed (2026-11-28): built,** direction (a), chain file manifests. See [ADR-0202](adr/0202-format-8-a-large-files-references-are-written-in-runs.md). The note below records how it was built, and the question as it stood is kept below it.

> **2026-11: direction chosen — (a), chain file manifests.** The maintainer
> chose a chain, as a tree has, written link by link as the file is archived.
> Until it is built, a file too large for one manifest is recorded as too large
> and the rest of its snapshot is backed up, where before it ended the run.
> [ADR-0202](adr/0202-format-8-a-large-files-references-are-written-in-runs.md) records the design: format 8's reference
> runs, which the manifest lists so that they can be written first. Its wire,
> its readers and its writer are built: at format 8 a file past 262,144 pieces
> is written in runs. Writing them as the file is read, which is what bounds a
> huge file's memory, is not yet.

> **2026-11-28: built.** The runs are written once the file has been read
> rather than as it is read, and that bounds its memory as well: the file's
> references and content ids wait in the session's spool a chunk of 65,536 at
> a time as it is archived ([ADR-0201](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md)
> Amendment 3), and its runs are cut from them read back in order, so a
> large file costs a chunk and a run while they are written. Format 8 is the
> format this build creates and reads, every reader of a file's content
> follows its runs, and a restore's receipt names the copies a run file's
> segments came from. The question is closed. What it blocked of
> FR-ARCH-002's 2 TiB acceptance is the format's limit; that nothing has yet
> processed a file near 2 TiB is the bounded-memory proof obligation's.

**Owner:** maintainer · **Blocks:** FR-ARCH-002's 2 TiB acceptance, and backing up any file of more than about 343,000 segments

A file version manifest holds all of a file's segment references in one object, and an object may be at most 16 MiB (00 §8). A reference costs about 49 bytes encoded: 300,000 encode to 14.7 MB and 400,000 are refused (2026-11, measured). So at the default 1 MiB segments the largest file one manifest describes is about 335 GiB, and a 2 TiB file, which FR-ARCH-002 names, would need about 2 million references. Only a tree manifest can be split (06 §9). 06 §3.2's own limit of 1,048,576 references, and its advice that a file needing more needs a larger segment size, are never reached, since the 16 MiB limit binds first.

Until 2026-11 such a file ended its snapshot's run: the manifest refused to encode, and nothing caught it. It is now recorded as error reason 6, too large, naming its references and holes and the bytes they need, and the rest of the snapshot publishes (`Repository.Tests/SnapshotPublicationTests`).

Three directions were put to the maintainer:

**(a) Chain file manifests.** A file whose references would exceed the limit is described by more than one manifest, as a tree that would is. Its references can then be written as the file is archived, which also bounds what one huge file holds in memory (Q24). A format change: a new format version, readers, the recovery tool and conformance vectors.

**(b) Scale the segment size.** A larger fixed segment size for a very large file keeps its references under the limit, with no format change. A file that crosses the size loses positional reuse against its previous version.

**(c) State the limit.** Document the largest file each segment size allows, refuse such a file before reading it, and amend FR-ARCH-002.

---

## Q26 — What the catalogue keeps for each segment reference

**Closed (2026-12): option (a), the target revised to what the schema costs.** The maintainer chose it. NFR-PERF-011 now asks for at most **900 B a file version at scale M's own shape**, so scale M stays under about 9 GB and scale L under about 90 GB. It is met: 873 B/version at 100 000 versions ([phase-0 §5](phase-0-benchmarks.md#5-catalogue-size-per-file-version-nfr-perf-011)). Nothing in the catalogue changes. The 400 B first written stays in the row's history, and the revision is in the Q7 ledger. The question as it stood is kept below.

**Owner:** maintainer · **Blocks:** NFR-PERF-011 · **Related:** [Q5](#q5--segmentation-default), [Q7](#q7--performance-targets)

NFR-PERF-011 asks the catalogue for 400 B a file version at scale M, whose shape is five segment references a version. Measured at 100 000 versions once a version's contents are kept in blocks ([ADR-0206](adr/0206-a-versions-contents-are-kept-in-blocks.md)), it costs 873 B a version, 2.2 times the budget ([phase-0 §5](phase-0-benchmarks.md#5-catalogue-size-per-file-version-nfr-perf-011)):

| Plane | B/version |
|---|---:|
| `file_versions` and its identity index | 151 |
| `folder_entries` | 112 |
| `object_locations`, six locations a version | 377 |
| `version_contents`, five contents a version in one block | 235 |

**The budget cannot be met while the catalogue keeps a location for each object, at scale M's shape.** A version's own row and the one folder entry that reaches it cost 263 B between them. That leaves 137 B for six locations, under 23 B each, and a location's key alone is its object's 32-byte identifier. Every reduction measured so far has removed something stated twice ([ADR-0203](adr/0203-the-catalogue-keeps-no-index-of-locations-by-blob.md), [ADR-0204](adr/0204-a-snapshots-structure-names-only-its-own-records.md), [ADR-0206](adr/0206-a-versions-contents-are-kept-in-blocks.md)). What is left states each segment's identifier twice: once in its location and once in its version's contents.

Modelled in SQLite with the catalogue's own definitions at 100 000 versions, where the model puts today's two planes at 605 B/version against the 612 measured, each option below costs the two planes:

| | Locations and contents | The catalogue, about |
|---|---:|---:|
| Today | 605 | 873 |
| (b) Contents state 8 bytes of each identifier | 461 | 730 |
| (c) Objects numbered, numbers everywhere | 518 | 785 |
| (d) Half the references, as 2 MiB segments would give | 404 | 670 |

None meets the budget alone, and only (a) is free of a cost elsewhere.

**(a) Revise the target**, under Q7's rule that a revision is recorded and not quietly made. About 900 B a version is what this schema costs, about 9 GB at scale M and 90 GB at scale L, against the 4 and 40 GB the requirement's sentence works out to. Nothing else changes.

**(b) Contents state a prefix of each identifier.** A version's contents keep 8 bytes of each content's identifier, and every read takes the whole one from its location. Two contents of the catalogue sharing a prefix is about one chance in 2^64 for each pair a read compares. Each read can be written to err the safe way when they do: a damage trace names a version that is not damaged, a closure copies a blob it did not need, and a destination is counted as lacking a file it holds unless every object of the prefix is held there. The catalogue is a cache, so it costs no format change, but it gives up an exact answer.

**(c) Number the objects.** One table names each object's identifier once and gives it a number, and the locations and the contents use the number. It is exact, but the table restates every identifier with a number, which costs most of what the numbers save.

**(d) Fewer references a version.** Larger segments halve the references and both planes with them, but it is Q5's corpus decision, it moves deduplication and the restore unit, and the figure above is scale M's shape with fewer references, not a measured corpus.

Without a choice, NFR-PERF-011 stays retained and not met, and the measurements keep recording what the catalogue costs.

---

## Q27 — What the index keeps of an object it no longer locates

**Closed (2026-12): option (a), the target revised to what is built.** The maintainer chose it. NFR-PERF-014 now asks for at most **80 B for each entry the index was given**. The index is a history: it grows with every entry a repository was ever given, and that growth is recorded rather than bounded. It is met: 69.8 B an entry as published, carried and retired, and the same once every object has been relocated, when an object has two entries at 139.7 B between them (`Repository.Tests/IndexStoredSizeTests`). The requirement's second clause, a reader fetching only the shards one file needs, is withdrawn with it: a full load reads every checkpoint ([ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md)). The question as it stood is kept below.

**Owner:** maintainer · **Blocks:** NFR-PERF-014 · **Related:** [Q26](#q26--what-the-catalogue-keeps-for-each-segment-reference)

NFR-PERF-014 asks a repository's index for 80 B per distinct segment object after checkpoint compaction. An index as the product first writes it meets that: **69.8 B an object**, measured through the product's own publisher, checkpointer and retirer, with scale M's defaults of one-mebibyte segments in 64 MiB blobs (`Repository.Tests/IndexStoredSizeTests`). An entry is about 68 B of it. The rest is each blob's identifier, digest and root, shared among the 64 objects it holds. A checkpoint carries its deltas whole ([ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md)), and once each carried delta is retired ([ADR-0098](adr/0098-a-store-retires-what-its-own-checkpoints-carry.md)) the index holds what its deltas did: 69.8 B again, from 139.6 while both copies are kept.

**What the index does not do is shrink.** Nothing removes an entry: a checkpoint restates nothing, so it keeps every entry of every delta it carries, and a checkpoint is never retired ([07 §7](../specifications/repository-format/07-index.md#7-delta-retirement)). So:
- an object relocated by compaction keeps the entry that located it before. Once every object has been relocated once, the index stores **139.7 B an object**;
- an object whose blob retention collected keeps its entry, though nothing holds the object any more.

The index grows with every entry a repository was ever given, not with what it holds, and every full load reads all of it. How far that is from the budget depends on how much a set churns, which nothing here measures.

The requirement's two clauses both name things the product does not have. No checkpoint compacts anything. And no reader resolves one file by shard: every full load reads every checkpoint ([ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md)).

**(a) Revise the target** to what is built: 80 B for each entry the index was given, which holds. The index stays a history, and its growth is recorded rather than bounded.

**(b) A checkpoint that restates only the entries that still win.** An entry cannot be dropped from a signed delta, so dropping one means restating the rest, each at its own rank, with the digests and roots of the blobs they name. ADR-0097 considered re-encoding entries this way and rejected it: every reader would rank a second schema, and every writer would have to reproduce it exactly. It is a format change. Dropping the entry of a collected blob also needs each store's writer to know the blob is gone there.

**(c) Read the index by shard**, the requirement's second clause. A load would fetch only what it needs, which bounds what it reads but not what is stored.

Without a choice, NFR-PERF-014 stays retained: met for an index as first written, and not for one that has been compacted or pruned. `IndexStoredSizeTests` keeps recording what it costs.

## Q28 — What a forensic rebuild's rate is stated in

**Closed (2026-12): option (a), the rate in records per second.** The maintainer chose it. NFR-PERF-012 now asks for at least **8 333 records/s, sustained to scale M's catalogue**: sixty million records in two hours, the two hours restated. The blob rate is withdrawn. On the measurements so far the row is met: at scale M's shape the 160 000-file costs put scale M at about 0.33 hours, about 50 000 records/s, six times the rate asked ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). The question as it stood is kept below.

**Owner:** maintainer · **Blocks:** NFR-PERF-012 · **Related:** [phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)

NFR-PERF-012 asks for a forensic rebuild of at least 500 blobs/s from local NVMe, and for scale M in two hours. The two clauses disagree by about two orders of magnitude. Scale M is about 24 000 blobs at the default 128 MiB blob, so 500 blobs/s is under a minute. And the blob is the wrong unit: a blob holds up to 65 536 records, so its rate depends on how full the blobs are, while a rebuild's work is per record.

Measured at scale M's shape, every file changed in each of ten snapshots, a rebuild in this container reads 0.50 ranged reads a record and runs at 8 345 records/s over 40 000 records, falling to 6 532 over 800 000 ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). Scale M is about sixty million records: ten million versions and fifty million segment references. Divided by phase, at 40 000 files a version costs the walk 242 µs, a metadata record 36 µs and a data record 58 µs. Scale M at those costs, ten million versions walked and metadata records applied and fifty million data records applied, is **1.6 hours**. Each cost rose with the repository, the data footers' most: 42, 45 and 58 µs a record at 10 000, 20 000 and 40 000 files. The two hours are met only if those costs stop rising near here. At 80 000 files the data record cost 57 µs, a version 254 µs and a metadata record 38 µs, and scale M at those costs is still 1.6 hours: the cost that had risen fastest held, and the walk's rose 5 %. That is one more point, at 8 % of scale M's versions. Since the walk reads a folder's manifests together ([ADR-0210](adr/0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)), a version costs it 164 µs at 80 000 files, a metadata record 40 µs and a data record 54 µs, and scale M at those costs is 1.3 hours, 7 773 records/s over the pass. Since the catalogue and the scan prepare what they run for each version and record once ([ADR-0211](adr/0211-a-catalogue-holds-the-commands-it-runs-for-each-version.md)), those costs are 134, 24 and 44 µs, and scale M at them is 1.05 hours. Since a delta numbers a footer's blob and writer once ([ADR-0212](adr/0212-a-deltas-locations-name-their-blob-and-writer-once.md)), a metadata record costs 18 µs and a data record 37, and scale M is 0.94 hours. With a page cache for the rebuild's connections ([ADR-0213](adr/0213-a-forensic-rebuild-gives-its-connections-a-page-cache.md)), a version costs 131 µs, a metadata record 13 and a data record 34, and scale M is **0.87 hours**. The pass ran at 11 291 records/s, above (a)'s 8 333, at 8 % of scale M's versions and with every cost still rising. A rate also depends on the repository's shape, not only its size: with a hundredth of the files rewritten before each snapshot and each published incrementally, a rebuild ran at 1 395 to 1 484 records/s at 4 000 files and 250 at 40 000, where every file rewritten ran at 23 000 and more ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). Since the walk reads each record from where its scan found it ([ADR-0214](adr/0214-a-forensic-walk-reads-each-record-from-where-its-scan-found-it.md)), that shape runs at 5 798 to 5 918 records/s at 4 000 files and 6 381 at 40 000. At scale M's shape, a version, a metadata record and a data record cost 115, 15 and 31 µs at 80 000 files, and scale M at those costs is **0.79 hours**. Since the walk reads each version once ([ADR-0215](adr/0215-a-forensic-walk-reads-each-file-version-once.md)), the hundredth-changed shape runs at 12 055 to 12 261 records/s at 4 000 files and 15 983 at 40 000. At scale M's shape the marks cost about 2 µs a version: back to back at 80 000 files, scale M is 0.82 hours, where the build before gives 0.81. At 160 000 files, 16 % of scale M's versions, run back to back with 80 000, a version cost 129 µs where it cost 115, a metadata record 17 where 14 and a data record 35 where 30: a rise of an eighth to a fifth. Scale M at those costs is **0.90 hours**, where the 80 000-file runs beside them give 0.77. If each doubling still raised them as much, scale M, six times that pass's versions, would take about 1.3 hours. Four times the page cache, 128 MiB a connection, took 3 to 10 % less, 0.83 hours at scale M. A first run at 160 000 files had taken 15 % longer than the slowest of four after it, so a single run at this scale misleads ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). What rises with the repository is what each unit reads and writes. From 10 000 files to 160 000, a version's walk reads 46 KiB where it read 5.5 and writes 32 where it wrote 7.3, and a data record reads 15 KiB where it read 1.6. That reads as inserts into tables keyed by a hash outgrowing the page cache. In this container every one of those reads is served from memory; where a catalogue outgrows memory they reach the disk, and no rate measured here speaks for that case ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)). Since what the footers locate waits in the scan's file and is written into the catalogue in key order at the end ([ADR-0216](adr/0216-a-forensic-rebuild-writes-its-locations-in-key-order.md)), the footers and that writing take 49.90 s at 160 000 files where they took 80.27, and read 7.9 GiB where they read 30.9; a location costs 6.3 µs to write and no more at twice the files. With the walk unchanged, scale M at the 160 000-file costs is about **0.58 hours**, where the build before's run beside it gives 0.86. What still grows with the repository is the walk, and the scan's own tables keyed by an identifier. Since the walk notes what it needs in the order it meets it, and a whole rebuild strikes what its footers located once, after the last ([ADR-0217](adr/0217-a-forensic-walk-notes-what-it-needs-unsorted.md)), the pass takes 248.44 s at 160 000 files where it took 274.42, and a version costs the walk 126 µs where it cost 140. Scale M at those costs is about **0.56 hours**, where the build before's run beside it gives 0.64. The walk still grows: it reads 30.4 KiB a version at 80 000 files and 40.4 at 160 000. Since the walk keeps each version's catalogue rows in the scan and the rebuild writes them in key order at the end ([ADR-0218](adr/0218-a-forensic-walk-keeps-each-versions-catalogue-rows-until-the-end.md)), a version costs the walk 37 µs at 80 000 files and at 160 000 alike, where it cost 116 and 126, and the pass takes 127.95 s at 160 000 files where it took 251.33. Scale M at those costs is about **0.37 hours**, where the build before's run beside it gives 0.58. Since the scan notes what the metadata footers found unsorted and puts it in order as the walk begins ([ADR-0219](adr/0219-a-forensic-scan-notes-what-it-found-unsorted.md)), a metadata record costs 7.1 µs at 160 000 files where it cost 11.2, and no longer rises with the repository; the pass takes 120.11 s where it took 127.09, and scale M at those costs is about **0.36 hours**. Since the catalogue copies what the footers located from the scan's file in SQL, a range at a time ([ADR-0220](adr/0220-the-catalogue-copies-what-a-forensic-scan-located-from-its-file.md)), a location costs about 4.0 µs to write where it cost 6.3, the pass takes 118.25 s at 160 000 files where it took 121.55, and scale M at those costs is about **0.33 hours**, where the build before's run beside it gives 0.37. The versions' rows are copied the same way ([ADR-0221](adr/0221-the-catalogue-copies-the-versions-a-forensic-walk-kept-from-its-scan.md)), about 1 µs a version less at 160 000 files, and scale M stays about 0.33 hours. This is not the reference machine, and nothing here measures one.

**(a) State the rate in records per second**, with the two hours as its consequence: sixty million records in two hours is 8 333 records/s, sustained to scale M's catalogue. The benchmark already reports it, and it carries across blob sizes. On these figures it is not met.

**(b) Keep the two hours alone**, as an end-to-end target at scale M on reference hardware, and drop the blob rate. It states what a user waits for, and needs a scale-M run to hold.

**(c) Keep a blob rate, at a stated blob size and fullness**: 24 000 full 128 MiB blobs in two hours is 3.3 blobs/s. It names the unit the specification scans in, and moves whenever the blob size or a set's shape does.

Without a choice, NFR-PERF-012 stays as it is, neither met nor missed, and `rebuild-rate` keeps reporting records/s and the ranged reads behind it.

---

## Q29 — Should a record's header state its plaintext length?

**Closed (2026-12): option (b), the header states no length, built.** The maintainer chose it. From format 9, the format a repository is now created at and a set is upgraded to, a record's header states no plaintext length ([ADR-0223](adr/0223-format-9-a-records-header-states-no-plaintext-length.md)): a reader takes it from the blob's footer, or, reading a record by its span alone, from inside its ciphertext — its stored length, or the content size its zstd frame states. Its containers are stamped 9. The committed `fixture-repository-v9` and `records-v9.json` hold the read contract. A compressed record now shows a store only its compressed size; a record stored uncompressed still shows its plaintext length as its stored length, which is [Q10](#q10--padding-policy)'s to pad, and records written before an upgrade keep their headers. The question as it stood is kept below.

**Owner:** maintainer, with security review · **Blocks:** the format freeze · **Related:** [Q10](#q10--padding-policy), [T-11](threat-model.md#t-11-metadata-side-channels)

A record's header is cleartext, because a recovery scan must walk a blob before it knows which key to use ([04 §2](../specifications/repository-format/04-record.md#2-framing)). Among its fields is `logical_length`, the plaintext length of what the record holds. A file no larger than one segment is one record, so a store reads the exact size of every such file without any key, whether it compressed or not, and the length of each segment of a larger file: under `fixed-v1` that is the file's size past its last whole segment, and under `cdc-v1` every boundary its content drew (`Repository.Tests/RecordHeaderLengthTests`). The threat model's length channel named compressed sizes and missed this. Specification 10 said disabling compression would close the channel, and it does not. NFR-SEC-001 asks that metadata be encrypted before it leaves the trust boundary. Its acceptance names paths and content hashes; a plaintext length is neither, but it is metadata about content, carried in the clear.

The header does not need the length to walk a blob: `stored_length` is what frames the next record. A blob's encrypted footer already states each record's logical length ([05 §3.1](../specifications/repository-format/05-blob.md#31-record-table)), and a reader already checks the header's against it. A standalone record, an index delta or a snapshot, has no footer.

**(a) Keep it, and record it.** The channel stays, stated in T-11 and in specification 04, with no format change.

**(b) A header states no plaintext length,** from a new format version. The field stays in place and holds zero. A reader takes a blob's lengths from its footer, and a standalone record's from inside its ciphertext. A reader keeps the present rule for every earlier version. What a store still reads is the stored length: the compressed size, the channel Q10's padding addresses.

**(c) A header states the length rounded up to a bucket,** from a new format version, with the exact length inside the ciphertext. It narrows the channel rather than closing it, and costs what (b) costs.

Both (b) and (c) are format changes, cheaper before the freeze than after it. Without a choice the channel stays as (a) describes it, recorded rather than hidden.

**Decided (2026-12): (b).** From format 9 a record's header states no plaintext length ([ADR-0223](adr/0223-format-9-a-records-header-states-no-plaintext-length.md)). A blob's lengths come from its footer, as this question proposed. A record read by its span alone takes its length from inside its ciphertext as proposed too, with no field added: a record stored uncompressed is its stored length, and every frame the codec writes states its content size, which a reader bounds at 64 MiB before allocating. Format 9's containers are stamped 9, because a reader parses a header before it holds a key and an upgraded repository holds both. Standalone records are unchanged: they hold no file's content, and their stored size is visible as their object's anyway. The wire came first, read and written while a repository was still created at 8; format 9 became the default in a second step.

---

## Q30 — May one key agreement seal more than one record?

**Closed (2026-12): option (b), the wire built.** The maintainer chose it ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)). From format 12 a writer makes one X25519 agreement for the records it seals into a data blob, and derives each record's wrapping key from it with the record's object identifier in the HKDF info. The share keeps its 80 bytes and its ephemeral public key. The zero nonce stays sound because no two records are sealed under one agreement and one object: the agreement refuses a second record of an object, and a writer resumed from its spool makes a fresh agreement, since its secret is never written down. Format 12's data blobs are stamped 12, which tells a reader which derivation a share takes, and its metadata blobs keep stamp 9. This build reads and writes format 12 and creates it on request; format 12 as the default, with its fixture, vectors and upgrade, and the measurement of what it bought are the record's next steps. The security review this question names has not happened; the record states the construction for one. The question as it stood is kept below.

> **2026-12: measured, before format 12 is the default** ([ADR-0235 Amendment 2](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-2-2026-12--what-one-agreement-a-blob-buys-measured)). The same publish of 80 000 small files, at formats 11, 12 and 2 alternated for twelve rounds: format 12 seals the records under 10 agreements where 11 makes 80 000, and takes 6.95 s of 26.07 off the walk's processor, 1.40 s off the walk and 1.36 s off the publish, which takes 10.38 s against 11.79; format 2 takes 9.26. That is nearly the processor the scratch build below freed, and about half the time it bought: the walk at 12 keeps 2.6 cores of 4 busy, as format 2's does, not 3.0. Format 12 as the default still waits on the maintainer's decision about the security review.

> **2026-12: built, and the default** ([ADR-0235 Amendment 3](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-3-2026-12--format-12-is-what-this-build-creates)). The maintainer decided to make format 12 the default without waiting for the security review this question names. The review has not happened; the construction stays written down for one ([05 §2.2](../specifications/repository-format/05-blob.md#22-format-v3-data-blobs-the-sealed-record-key), [03 §5.4](../specifications/repository-format/03-keys.md#54-format-v3-the-key-is-the-records), and what ADR-0235 states for the review). Format 12 is what this build creates and what the service's upgrade verb moves a set to, with its committed `fixture-repository-v12`, `records-v12.json` and fuzz seeds.

> **2026-12-10: a reader keeps a blob's agreement** ([ADR-0235 Amendment 4](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-4-2026-12--a-reader-keeps-a-blobs-agreement)). A format-12 blob's shares carry one ephemeral key, and a restore grant now keeps the X25519 secret the first of them gives and opens the blob's other records under it. Only the agreement is reused; each record's wrapping key is still derived with its object. It keeps at most 64, the least recently used let go first, zeroes each when it lets it go and when it is done, and keeps none for formats 2 to 11, whose shares each carry a key of their own. The same restore of 80 000 small files makes 10 agreements at format 12 where 11 makes 80 000, and takes 6.60 s of 16.93 off its processor and 0.29 s of 6.58 off its time, in each of twelve rounds; format 2 takes 5.75 s.

**Owner:** maintainer, with security review · **Blocks:** nothing; the cost stands until it is answered · **Related:** [ADR-0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md), [ADR-0229 Amendment 2](adr/0229-small-files-are-archived-several-at-a-time.md#amendment-2-2026-12--what-holds-the-small-file-publish), [T-11](threat-model.md#t-11-metadata-side-channels)

A data record in the sealed data plane carries its key sealed to the repository's sealing key. The seal is:

- X25519 with a fresh ephemeral keypair;
- HKDF-SHA256 over the shared secret, with both public shares as salt and a fixed info string;
- AES-256-GCM with a zero nonce, under the single-use key that gives ([05 §2.2](../specifications/repository-format/05-blob.md#22-format-v3-data-blobs-the-sealed-record-key)).

*Fresh* is normative: one ephemeral keypair to one sealed key, never two. The zero nonce depends on it. Two keys sealed under one keypair would be sealed under one AES key and one nonce.

So every record costs one key generation and one agreement: about 78 µs of processor on this machine, 21 µs to make the key and 52 µs to agree. [ADR-0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md) moved that work off the ordered stage, but it is still paid once a record. For small files it is now the largest cost left. Archiving 80 000 files of 8 000 bytes four at a time at format 10, it is about 30 % of the walk's processor ([ADR-0229 Amendment 2](adr/0229-small-files-are-archived-several-at-a-time.md#amendment-2-2026-12--what-holds-the-small-file-publish)).

A scratch build measured what the share costs by making it free. It sealed every record with one agreement made once, which is unsafe for anything but measuring:

| | Today | Share made free |
|---|---:|---:|
| The walk | 8.5–8.7 s | 6.2–6.6 s |
| Its processor | 25.3–26.4 s | 17.1–18.7 s |
| The publish | 11.9–12.2 s | 9.2–9.4 s |

Format 2, which seals one key a blob, publishes the same files in 9.1 s.

**(a) Keep a fresh keypair for every record.** Nothing changes, and the share stays about a third of what a small file costs the writer.

**(b) One keypair for many records, with the object in the derivation,** from a new format version. A writer makes one ephemeral keypair for a blob. It derives each record's wrapping key from that agreement with the record's object identifier in the HKDF info, so no two records share a key and the zero nonce stays sound. An object appears in a blob at most once. The share stays 80 bytes and still carries the ephemeral public key, and a reader holding the sealing key opens a record as now, with the object in the derivation. It buys about what the scratch build measured. What it costs:

- **A store sees which records share an ephemeral public key.** The records a writer sealed together stay grouped after a compactor moves them into other blobs. Within a blob they are grouped already, as a blob's records were before format 3.
- **The agreement's secret lives as long as the blob it seals.** The writer already holds the blob's record-key seed that long ([03 §5.4](../specifications/repository-format/03-keys.md#54-format-v3-the-key-is-the-records)), and every record key in the blob derives from it, so a writer's memory exposes no more than it does now.
- **It is a format change**, with its fixture repository, conformance vectors and an upgrade, as formats 9 and 10 were.

**(c) Keep the format, and make the agreement cheaper.** The key agreement comes from the library [ADR-0021](adr/0021-consume-bodu-via-committed-package-feed.md) admits. A faster X25519 there would shrink every share without a format change. How much it would buy is not measured.

Without an answer, the cost stays as (a) describes it.

**Decided (2026-12): (b).** From format 12 ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)), as this question proposed: one agreement a blob, the object in the HKDF info, the share unchanged in size and still carrying the ephemeral public key. Two things are added to what the question said. A writer refuses a second record of one object under one agreement rather than relying on the blob holding each object once, and a writer resumed from its spool makes a fresh agreement, so a blob may carry shares under more than one ephemeral key. Its costs are the three the question names; the grouping a store sees is noted in [T-11](threat-model.md#t-11-metadata-side-channels). [ADR-0226](adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)'s prepared shares are not used for a format-12 blob, and are used below 12 as before. The wire came first, read and written while a repository is still created at 11.

---

## Q31 — How does retention walk a direct-ship set beside a peer?

**Closed (2026-12): option (a), specified.** The maintainer chose it ([ADR-0232](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)). Every direct-ship set that names no local path keeps a copy of each metadata blob it ships, as a set of stores alone does, and keeps a tree it reads from a peer once it verifies. A retention pass reads a record where the catalogue says it is, which for a metadata blob is the copy here. A backup whose trees are nowhere here still stops the pass, and the report says why. And the catalogue forgets the locations in a blob retention deletes, so ADR-0198 Amendment 1's check stays true. Nothing is built yet; the record orders the slices. The question as it stood is kept below.

> **2026-12: built.** Every slice the record ordered landed ([ADR-0232](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md) Amendments 1 to 6).

**Owner:** maintainer · **Blocks:** retention, compaction and deletion for a direct-ship set that names a peer and no local path · **Related:** [ADR-0058](adr/0058-peer-write-adapter.md) §5, §9 and the alternative "let the sink dial peers outside a run", [ADR-0196 Amendment 3](adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-3-2026-11--a-store-only-set-keeps-its-folder-trees-on-the-machine), [ADR-0198 Amendment 1](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-1-2026-11--a-destination-that-holds-every-blob-is-brought-current-without-the-peer)

A retention pass marks what the backups it keeps still need. It reads their folder trees and file manifests through the set's archive, and for a direct-ship set the archive is the ship sink. Outside a run the sink reads a local path, and the stores of a set whose stores are all it has. It never reads a peer, and it never reads a store beside a peer.

So a direct-ship set that names a peer and no local path has nothing to walk. Every retention pass, and every dry-run report, says:

> NO DELETION — protected closure would not walk: … No loaded blob carries a record for object …

and retention lets nothing go. The set grows for as long as it backs up. A scratch test with a store beside the peer and a rule keeping one backup ran four backups, the last three each followed by a sync and a retention pass, and the store held all four at the end. No rule is needed to see the report: a set with no retention rule configured says the same.

Such a set is the person's choice. A peer-only set is born staging ([ADR-0058](adr/0058-peer-write-adapter.md) §9), and so is a set naming a store and a peer ([ADR-0196 Amendment 1](adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md#amendment-1-2026-11--a-new-sets-shape-follows-its-destinations)). §9 states the costs of the choice; this is one it does not state.

Keeping the trees on the machine is not enough on its own. A scratch build kept a copy of each metadata blob for every set that names no local path, as Amendment 3 does for a set of stores alone, and the walk still failed. The retention reader loads blobs from a listing, and a kept copy is never listed: a listing says what the destinations hold, and a catch-up copy taken from it would put back at a store what the store had dropped.

**(a) Keep the trees here, and read them by location.** Every set that names no local path keeps a copy of each metadata blob it ships, as a set of stores alone does. The retention reader is handed the catalogue's locations, as a restore's is ([NFR-PERF-009](requirements/non-functional.md)), and reads a record where the catalogue says it is, which for a metadata blob is the copy here. The machine holds the set's metadata blobs, which are small beside its data. A set made direct-ship before this keeps only the trees its runs write or read from then on, so its retention walks once every backup it keeps was written or read since.

**(b) Let retention read the peer.** A retention pass dials the peer's retrieval session, as the sync does where only a peer holds the newest backup ([ADR-0198](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)), and reads the trees there. Nothing more is kept on the machine. A pass with the peer away walks nothing, and every pass costs a session and the trees' bytes over the peer's link. ADR-0058 set aside the sink dialling peers outside a run, for the union everywhere; a read for retention alone is narrower.

**(c) Leave it, and say so.** A direct-ship set beside a peer keeps everything. The set's card and the retention report say why, and §9 names it as a fourth cost of the choice.

Whichever is chosen, [ADR-0198 Amendment 1](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md#amendment-1-2026-11--a-destination-that-holds-every-blob-is-brought-current-without-the-peer) follows. It brings a store beside a peer current without the peer where the store holds every blob the catalogue locates any object in. The catalogue keeps a blob's locations after retention lets the blob go, so once retention lets anything go, no store holds every located blob, and the store waits for the peer again. Today nothing is let go, so nothing shows it.

Without an answer, (c) holds, half said. Since 2026-12 the retention report says why beside what it failed on: the set ships straight to its destinations and names a peer and no local path, so outside a backup its archive reads neither the peer nor a store beside it, and it lets nothing go. The set's card says nothing, and §9 does not yet name the cost as its own; both wait on the answer.

---

## Q32 — May the catalogue vouch for a blob at a peer?

**Closed (2026-12): option (a), built.** The maintainer chose it ([ADR-0232 Amendment 6](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-6-2026-12--the-catalogue-vouches-for-a-blob-at-a-peer)). For a direct-ship set that names a peer and no local path, the peer also lets go of a blob the set's catalogue places something in and the keep-set does not keep. A blob the catalogue knows nothing of stays.

**Owner:** maintainer · **Blocks:** a direct-ship set beside a peer reclaiming space at the peer · **Related:** [ADR-0232](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md) Amendment 4, [ADR-0034](adr/0034-hub-and-spoke-destinations.md) §6

A peer drops a key only where this machine lists it ([ADR-0034](adr/0034-hub-and-spoke-destinations.md) §6). A key only the peer holds may be the one copy left of something trimmed here, and a keep-set computed here cannot vouch for it, so the peer keeps it.

A direct-ship set that names a peer and no local path lists no blob outside a run, because its data is at the peer alone. Since [ADR-0232](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md#amendment-4-2026-12--a-peers-keep-set-reads-by-location) Amendment 4 its peer's keep-set is drawn from the catalogue, and the peer lets go of the snapshots its policy drops. It keeps every blob it was sent. The data an expired backup alone held stays at the peer, and the peer grows for as long as the set backs up.

**(a) The catalogue vouches for the blobs it locates.** For such a set, the peer also drops a blob the catalogue locates something in and the keep-set does not keep. The keep-set keeps every blob a reached object is placed in, and takes the whole copy where one is placed nowhere. A blob the catalogue knows nothing of, written by another machine or not yet projected, is not vouched for and stays. The risk is a blob whose contents the catalogue knows only in part: an object held at the peer only in it, and placed by the catalogue only in another blob the peer lacks, would be lost there. The writer records a blob's entries in the delta that seals it, so the catalogue learns all of a blob or none of it.

**(b) The peer keeps its blobs.** As built. A blob only an expired backup held stays at the peer, and nothing reclaims it.

**(c) The peer asks before it drops.** The peer is sent the blobs the catalogue would drop, and drops one only once it has read the blob's footer and found every record in it unreached. The peer cannot read a footer's records without the set's keys, so the hub would read them over the retrieval session, at the cost of the blobs' footers over the peer's link.

Without an answer, (b) holds.

## Q33 — What does a run report when its only peer refuses at the close?

**Closed (2026-12): option (c), as built.** The maintainer kept [ADR-0058](adr/0058-peer-write-adapter.md) §7's behaviour. A run that ships straight to a set's only peer stands when the peer refuses part way through, and the ledger records the peer failed. Until the peer is healed it holds a backup the metadata copy names and the peer lacks, as (c) says. Nothing is built for it. The question as it stood is kept below.

**Owner:** maintainer · **Blocks:** a set whose only destination is a peer being told the truth when the peer fails part way through a run · **Related:** [ADR-0058](adr/0058-peer-write-adapter.md) §7 and Amendment 1, [ADR-0233](adr/0233-every-set-ships-straight-to-its-destinations.md)

A run that ships straight to a peer holds one replication exchange open, and it reads nothing from the exchange until it completes it ([ADR-0058](adr/0058-peer-write-adapter.md) §1). The peer may refuse part way through, and its refusal stops it taking anything more. The run hears that refusal only at the close, after the job has been recorded as run.

[Amendment 1](adr/0058-peer-write-adapter.md#amendment-1-2026-12--a-run-that-ships-straight-to-a-peer-hears-its-refusals) closed the window for the refusal most likely to come: the run now stops itself at the quota the peer stated. Two refusals remain that the run cannot foresee:

- a peer whose storage fails part way through;
- a quota that another session of the same source spends at the same time.

§7 records such a peer as failed and lets the run stand. That was right while a staging archive held every run. Under [ADR-0233](adr/0233-every-set-ships-straight-to-its-destinations.md) no set stages, so where the peer is the set's only destination, what it refused is held nowhere.

The run has already published two things to the set's metadata copy here: its snapshot record, and the index entries that say where its objects are. A later run reuses what those entries locate.

**(a) Settle before the run is reported, and withdraw what no destination holds.** Close each peer's exchange after the run's last object and before the job is recorded. If, once every exchange is closed, no destination holds the run, the run fails. It takes its own snapshot record and index deltas back out of the metadata copy, so that nothing here names objects held nowhere. This is the exact answer. It costs the withdrawal path, and a run waits for its slowest peer's acknowledgement before it is reported.

**(b) Read refusals as they arrive.** Keep a read pending on the exchange while the run writes. A put after a refusal fails at once, and the run drops the peer there, as a full disk is dropped. This narrows the window to a refusal of the run's last objects, which still comes at the close.

**(c) As built.** The ledger records the peer failed and the run stands. Until the peer is healed it holds a backup the metadata copy names but the peer lacks. Catch-up cannot heal it, because nothing whole holds what was refused.

Without an answer, (c) holds.

## Q34 — How does this machine count what a peer holding a set's only copy is owed?

**Closed (2026-12): an answer of the maintainer's own, built.** "It's number of incomplete files not backed up." How far behind a destination is, is the number of the newest backup's files it does not hold whole. Every status row already carries the count, as files held of files total (contract 1.55), worked out from what the ledger says the destination was delivered rather than from what this machine lists, so it is right for a peer holding a set's only copy. The command line's `status` prints it under each destination's row, and the console's line says "not backed up" where it said "missing". The bytes held of owed stay a detail, and for such a peer still count no blob ([ADR-0088 Amendment 2](adr/0088-a-backups-percentage-is-what-it-has-backed-up.md#amendment-2-2026-12--how-far-behind-a-destination-is-is-the-files-not-backed-up-there), FR-DEST-004 amended). The question as it stood is kept below.

**Owner:** maintainer · **Blocks:** FR-DEST-004's figure for a peer that holds a set's only copy of its content · **Related:** [ADR-0058](adr/0058-peer-write-adapter.md) §8, [ADR-0198](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md), [ADR-0233](adr/0233-every-set-ships-straight-to-its-destinations.md)

FR-DEST-004 states how far behind a destination is as a figure: the bytes it holds of what its own policy owes it. A peer's figure is counted when the sync's push carries a verified receipt. The push sums what its source lists, and a set that ships straight lists a blob only where a destination it can read outside a run holds one ([ADR-0198](adr/0198-a-sync-copies-only-from-a-source-that-holds-the-newest-backup-whole.md)). A peer is never one of those.

So where a peer holds a set's only copy, its figure counts the set's records, index and journal, and no blob at all, its metadata blobs included. `Hosts.Tests/PeerReplicationTests` pins it: 2 206 bytes, where the peer holds 3 979. The figure still says the peer holds everything it is owed, which is true; it understates how much that is. Under [ADR-0233](adr/0233-every-set-ships-straight-to-its-destinations.md) every peer-only set has this shape, where a staging archive used to list every blob.

The lengths are known only where the blobs are. The inventory a peer sends names its keys and states no lengths (peer-protocol 03 §3.2), and this machine keeps no blob's length. The peer's signed receipt does state a length: `held_bytes`, everything it holds for the repository after the push (03 §3.5).

**(a) Count the receipt's held bytes.** Where the source lists no blob, the figure takes the bytes the peer holds beyond what the source lists from the receipt, already verified and filed. No wire change, and no new state here. It overstates what the peer is owed by whatever it holds that its policy no longer keeps and that it has not yet dropped, since the receipt counts everything held for the repository.

**(b) The inventory states each key's length.** An additive key in the inventory page, a length beside each key, and the push sums what the peer holds of the keep-set as well as what it lists. Exact, at the cost of a wire change, and an older peer is counted as now.

**(c) As built.** The figure counts what this machine lists. It is complete when the peer holds everything, and understates the bytes.

Without an answer, (c) holds.

## Q35 — How does an ACL come back on a machine that did not capture it?

**Closed (2026-12): option (b), specified.** The maintainer chose it ([ADR-0234](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)). From format 11 a folder's tree names, in a new key 6, each account and group its entries' ACLs and descriptors name by number, each once, as the capturing machine named it; each manifest of a sharded chain names those of its own entries. A restore that would hold an access list back, on a machine that did not capture it, translates its numbers and SIDs by those names, and holds it back as now where a name does not resolve. The capturing installation keeps the numbers, so nothing that comes back today stops coming back. One claim of (b) below was wrong: the service's restore finds a file through the catalogue, not through its folder, so its plan reads each translating file's folder for the names. Nothing is built yet; the record orders the slices. The question as it stood is kept below.

> **2026-12: steps 1 to 6 built.** Format 11's key 6 is read and written, a Linux walk names its ACLs' accounts, the service's restore translates a Linux ACL by them, format 11 is what this build creates, the recovery tool and `restore-file` translate by the same rule, and a Windows walk names the accounts its descriptors name ([ADR-0234](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md) Amendments 1 to 6). A restore on Windows translating a descriptor by those names remains.

> **2026-12: steps 1 to 7 built.** A restore on Windows translates a security descriptor by those names too: each SID the machine does not know becomes the account of its name and sort there, and the descriptor is written with that machine's SIDs, or held back, its audit list apart, and named with why ([ADR-0234 Amendment 7](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md#amendment-7-2026-12--a-restore-on-windows-translates-a-descriptor)). Every step of option (b) is built; its Windows lookups have not run where this was written.

**Owner:** maintainer · **Blocks:** a file's access list coming back after a restore to a rebuilt or another machine · **Related:** [ADR-0087](adr/0087-a-restore-writes-back-the-extended-attributes-it-may.md) §3, [ADR-0176](adr/0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md) §2, [ADR-0085](adr/0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md), [specification 06 §4.1 and §5](../specifications/repository-format/06-manifests.md#41-metadata-map)

A file's owner and group are captured by name (§4.1 keys 5 and 6), because a number means nothing on another machine. A restore gives the file to whatever the name resolves to there ([ADR-0085](adr/0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md)). A file's access list is captured as the platform stores it, and that names accounts by number:

- **On Linux,** a POSIX ACL (§4.1 key 8, `system.posix_acl_access` and a folder's `system.posix_acl_default`) names each account and group it grants by its number. `user:54321:r--` means whoever holds 54321 on the machine reading it. A restore writes such an ACL back only where this installation captured the snapshot. Anywhere else the number may belong to someone else, and the ACL would give them the file ([ADR-0087](adr/0087-a-restore-writes-back-the-extended-attributes-it-may.md) §3).
- **On Windows,** a security descriptor (§4.1 key 7) names its owner, its group and every account its access list grants by SID. A restore writes a descriptor back only where the machine knows every SID it names ([ADR-0176](adr/0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md) §2). A built-in account's SID is the same on every machine, and a domain account's on every machine in the domain. A local account's SID is the machine's own, so a person who rebuilds Windows and makes their account again gets a new SID.

So the restore this product exists for, onto a machine rebuilt after a loss, brings no access list back. On Linux that is every ACL naming an account, because the rebuilt machine is another installation. On Windows it is every descriptor naming a local account, which on a home machine is nearly every file a person owns. The plan says so. On Linux the file's group then gets no more than the ACL gave it ([ADR-0087](adr/0087-a-restore-writes-back-the-extended-attributes-it-may.md) §6). On Windows the file keeps its new folder's access, and a run that would open a file wider than it was is refused unless that is acknowledged ([ADR-0178](adr/0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md)). Both records list naming an ACL's accounts as owed: a capture change and a format question.

Every answer that names accounts gives an ACL the trust ownership already takes: a name that resolves on the target is taken to be the same person. It is attribution by claim, as the device a snapshot names is ([threat model T-18](threat-model.md#t-18-writer-identity-cloning)). A member of the repository who lies can already name any owner.

**(a) Each file names its ACL's accounts.** A new key in a file's metadata map, from format 11, lists each account or group its ACL or descriptor names by number: the number or SID, and its name as the capturing machine resolved it, with a Windows account's domain. A built-in SID needs no name. A restore anywhere but the capturing installation resolves each name on the target and writes the ACL with the target's numbers. A name that does not resolve holds the ACL back as now, and the plan names it.

- The cost is about eleven bytes an entry for a Linux account, and about fifty for a Windows SID with its name, before compression.
- The key changes the metadata digest an incremental compares. So the first backup after the upgrade writes a new version of every file whose ACL names an account, its content not stored again. On Windows, where a file's descriptor names its owner's account, that is nearly every file.
- Renaming an account makes new versions of its files at the next backup.

**(b) Each folder names its entries' accounts.** A new key in the tree manifest, from format 11, gives the name of every number or SID its entries' ACLs and descriptors name, each once. For a sharded tree, each manifest of the chain names those of its own entries. A restore reads the names from the folder it restores into, and translates as (a) does.

- File versions are unchanged, so no file is rewritten at the upgrade. Only each folder's tree is, and a tree is rewritten whenever anything in the folder changes anyway.
- A folder taken unwalked keeps its tree, names included, until a full walk reads it again ([ADR-0189](adr/0189-a-sets-full-walk-is-a-setting-of-the-set.md)). So a renamed account is caught up on the full walk's cadence.
- A file is named through its folder alone. Every restore already reads a file's folder to find the file: the service's, the command line's `restore-file` and the recovery tool.

**(c) The person maps accounts at restore.** No format change. The plan lists every number or SID an access list names that the target does not know, and a restore takes a mapping from each to a local account, through the CLI and the console. It works for every snapshot already written. But the person has to know who 54321 was, which on a rebuilt machine nothing here can tell them.

**(d) As built.** An ACL naming accounts by number comes back only where this installation captured the snapshot. A descriptor comes back only where the machine knows every SID it names. Elsewhere each is held back and named.

(a) and (b) are format changes ([ADR-0014](adr/0014-format-versioning-and-stability.md)): a reader learns the new key first, and the writer writes it from format 11. Neither helps a snapshot written before then, for which (c) would remain the only way. Neither touches macOS's own access lists, which are not captured.

Without an answer, (d) holds.

---

## Q36 — What lets a retired journal record go?

**Owner:** maintainer · **Blocks:** nothing; every pass stays correct, and what grows is what each one reads · **Related:** [ADR-0009](adr/0009-garbage-collection-safety.md), [ADR-0022](adr/0022-standalone-metadata-records-and-index-identifiers.md) Decision 7, [ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md), [specification 08](../specifications/repository-format/08-journal.md)

Nothing deletes a journal record. A backup writes its write intent before its first blob and retires it once its snapshot is published. In between it writes an extension for each further 64 blobs it names ([ADR-0092](adr/0092-a-backup-names-its-blobs-a-batch-at-a-time.md)). A compaction does the same, and a deletion writes an audit record. A scratch test ran six backups, each followed by a retention pass, and the journal held 12 records at the end: two for each backup, and none for a pass that deleted nothing.

Every retention pass reads every one of them. So do a person's deletion of a snapshot, a check and a catalogue rebuild. The reader lists `journal/`, then fetches, opens and verifies each record in turn. A scratch measurement read 2 002 records from a local path in 280 to 350 ms. Through a store, each record is a request of its own, made after the one before. At 30 ms a request, the same journal costs a minute. A set backed up every hour writes 17 520 records a year, which is about nine minutes a pass at that latency. The pass holds all of them in memory while it plans. A small backup's record is 240 to 340 bytes, and an intent grows by 17 bytes for each blob it names. After a key rotation, each record is tried at every generation above its own before its own. Three generations on, the same read took 916 ms.

> **Since (2026-12):** a read fetches eight records at a time ([ADR-0241](adr/0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md)). Through a 30 ms round trip, 400 records read in 1.66 s rather than 13.0 s, so the year above costs about 73 s a pass. What a pass reads is unchanged, and so is the question.

> **Since (2026-12, later):** each record is tried first at the generation its framing was sealed at ([ADR-0246](adr/0246-a-journal-read-verifies-each-record-at-the-generation-it-was-sealed-at-first.md)), so a read after a key rotation costs what one before it does. What a pass reads is unchanged.

A record cannot simply be deleted once its intent is retired, for three reasons:

- **It accounts for its own number.** A writer's records and its index deltas share one gapless sequence. The index loader reports a number nothing accounts for as damage once it is eight generations old ([specification 07 §4](../specifications/repository-format/07-index.md#4-sequence-gaps-and-void-deltas)). A journal record accounts for its own number, and a checkpoint for its own and those of the deltas it carries, nothing else.
- **It accounts for the numbers it named.** A blob number an intent or extension named stays accounted for after a collector removes the blob, because the intent is the only record of it left (ADR-0022 Decision 7, amended again).
- **The newest one is a witness.** Each writer's highest journal key is half of the head the repository attests for that writer, read from keys alone. A writer whose own sequence file is behind its history is told so by it (NFR-SEC-005).

Audit records are another matter. They make destructive actions attributable (08 §6), and a deletion reads them to see which snapshots it has already audited. Each option below keeps them readable.

**(a) A checkpoint carries the records it covers, verbatim.** From a new format, a checkpoint carries each retired intent, with its extensions and its retirement, and each audit record, as it carries the deltas it subsumes ([ADR-0097](adr/0097-format-5-a-checkpoint-carries-its-deltas.md)). A pass that deletes may then delete a journal key that a durable checkpoint carries, except each writer's newest. A reader takes a carried record from the checkpoint, as it takes a carried delta. A pass reads one object for each checkpoint and one for each record since, and every record stays readable, so nothing a rebuild, a check or an audit reads is lost. The bytes stay; they move into the checkpoint.

**(b) A checkpoint states the numbers they accounted for.** From a new format, a checkpoint states, for each writer, the ranges of numbers that retired records and the blob numbers they named account for, and carries audit records verbatim. A pass that deletes may then delete every retired intent, extension and retirement a durable checkpoint covers, except each writer's newest. It keeps the least, and a pass reads almost nothing. What goes is which blobs a retired backup named, and when it ran. Nothing reads either once the intent is retired, but a person reading the journal to see what happened would no longer find it.

**(c) As built.** The journal is kept whole, and every pass reads all of it. The cost is stated in [architecture 07 §3.8](architecture/07-retention-and-gc.md#38-the-journal).

(a) and (b) are format changes ([ADR-0014](adr/0014-format-versioning-and-stability.md)). Either also fixes the order in which a reader lists the journal and reads the checkpoints, so a record that a pass deletes between the two is found in one of them.

Without an answer, (c) holds.

---

## Closed

| Question | Resolution |
|----------|-----------|
| Q34 — how this machine counts what a peer holding a set's only copy is owed | An answer of the maintainer's own: "It's number of incomplete files not backed up." How far behind a destination is, is the number of the newest backup's files it does not hold whole, worked out from what the ledger says it was delivered, so right for a peer holding a set's only copy; the bytes held of owed stay a detail. The command line's `status` prints it under each destination and the console says "not backed up". Built ([ADR-0088 Amendment 2](adr/0088-a-backups-percentage-is-what-it-has-backed-up.md#amendment-2-2026-12--how-far-behind-a-destination-is-is-the-files-not-backed-up-there)) |
| Q33 — what a run reports when its only peer refuses at the close | Option (c), as built. The run stands and the ledger records the peer failed; until the peer is healed it holds a backup the metadata copy names and the peer lacks ([ADR-0058](adr/0058-peer-write-adapter.md) §7, kept) |
| Q35 — how an ACL comes back on a machine that did not capture it | Option (b), each folder names its entries' accounts. From format 11 a tree's key 6 names each account and group its entries' ACLs and descriptors name by number, as the capturing machine named it, each manifest of a chain those of its own entries. A restore elsewhere translates an access list it would hold back by those names, and the capturing installation keeps the numbers. Built: steps 1 to 7, Linux and Windows, a walk naming and every restore translating ([ADR-0234](adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)) |
| Q30 — may one key agreement seal more than one record | Option (b), one agreement a blob with the object in the derivation, from format 12 ([ADR-0235](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)). A writer makes one X25519 agreement for the records it seals into a data blob and derives each record's wrapping key with the record's object identifier in the HKDF info; the agreement refuses a second record of one object, a resumed writer makes a fresh one, and the data blobs are stamped 12. Measured ([ADR-0235 Amendment 2](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-2-2026-12--what-one-agreement-a-blob-buys-measured)): it takes 27 % off the small-file walk's processor and 12 % off the publish. Built, and the default: format 12 is what this build creates and what an upgrade moves a set to ([ADR-0235 Amendment 3](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-3-2026-12--format-12-is-what-this-build-creates)), by the maintainer's decision without waiting for the security review, which has not happened. A reader keeps the agreement a blob's shares carry, so a restore makes one agreement a data blob and takes 39 % off its processor ([ADR-0235 Amendment 4](adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-4-2026-12--a-reader-keeps-a-blobs-agreement)) |
| Q31 — how retention walks a direct-ship set beside a peer | Option (a), keep the trees here and read them by location. Every direct-ship set that names no local path keeps a copy of each metadata blob it ships, and a retention pass reads a record where the catalogue says it is; a backup whose trees are nowhere here still stops the pass, and says why; the catalogue forgets the locations in a blob retention deletes. Built ([ADR-0232](adr/0232-a-direct-ship-set-beside-a-peer-keeps-its-folder-trees-here.md)) |
| Q10 — padding policy | Option (b), Padmé for every set in a repository. From format 10, what a repository is created at, a writer stores every record it frames under `zstd-padme-v1` at its frame's Padmé length, a full segment left as it is; at scale M that hides every file of one record among thousands for at most 0.044 % more bytes ([padding model](padding-model.md)). [ADR-0224](adr/0224-format-10-a-records-stored-length-is-padded.md) |
| Q29 — should a record's header state its plaintext length | No, option (b). From format 9, what a repository is created at, a record's header states no plaintext length; a reader takes it from the footer, or from the record's opened payload, its stored length or the content size its zstd frame states, bounded at 64 MiB before allocating. Containers are stamped 9, and a record moves only between containers of its own stamp. A record stored uncompressed still shows its size as its stored length, which is Q10's ([ADR-0223](adr/0223-format-9-a-records-header-states-no-plaintext-length.md)) |
| Q14 — minimum passphrase length, and the globalization dependency | Decided with [ADR-0044](adr/0044-first-run-setup.md) §6: a floor with a small documented strength estimate, enforced where a passphrase is chosen and never where one is used, now sixteen characters with composition rules; and invariant globalization stays off, because normalisation needs ICU. Its section above says how each half was answered |
| Q27 — what the index keeps of an object it no longer locates | The target revised to what is built, option (a). NFR-PERF-014 asks for at most 80 B for each entry the index was given, which holds: 69.8 B as published, carried and retired, and per entry the same once every object has been relocated. The index is a history whose growth is recorded rather than bounded, and the clause asking a reader to fetch only one file's shards is withdrawn |
| Q26 — what the catalogue keeps for each segment reference | The target revised to what the schema costs, option (a). NFR-PERF-011 asks for at most 900 B a file version at scale M's own shape, scale M under about 9 GB and scale L under about 90 GB. It is met at 873 B/version at 100 000 versions; the catalogue is unchanged ([phase-0 §5](phase-0-benchmarks.md#5-catalogue-size-per-file-version-nfr-perf-011)) |
| Q28 — what a forensic rebuild's rate is stated in | Records per second, option (a). NFR-PERF-012 asks for at least 8 333 sustained to scale M's catalogue, which is sixty million records in two hours, and the blob rate is withdrawn. It is met on this container's measurements to 160 000 files, scaled to scale M's shape: about 50 000 records/s, scale M in about 0.33 hours, and about 31 000 if every cost rose by a fifth at each doubling still to come ([phase-0 §6](phase-0-benchmarks.md#6-forensic-rebuild-rate-nfr-perf-012)) |
| Q25 — the largest file one manifest can describe | Chained, direction (a). At format 8 a file of more than 262,144 references and holes is described by reference runs, objects of type `0x12` its manifest lists in key 15, written before the manifest, so the 16 MiB a manifest may be no longer limits a file. The runs are cut once the file has been read, from references that waited in the spool a chunk at a time, so a large file costs a chunk and a run while they are written. Format 8 is what this build creates and reads; below it, a file too large for one manifest is recorded as too large and the rest of its snapshot is backed up ([ADR-0202](adr/0202-format-8-a-large-files-references-are-written-in-runs.md)) |
| Q24 — what a snapshot holds per object it stores | Spilled, direction (b): what a snapshot must keep until it publishes waits in its session's spool, and what a run decides before its session opens waits in a spool of the run's. That covers each uploaded blob's record table and its records' claims, each file's references, content ids and holes as it is archived, each captured file's catalogue facts, the walk's hints, folders' entries, trees and access times, and a folder taken as the snapshot before held it. Each is measured in `Repository.Tests/SessionRetentionTests` or beside it, from 160.6 bytes kept per stored record to 1.7, 995.6 per captured file to 0.6, and 104.6 per entry taken unwalked to 2.6. The 32 GiB memory gate's live set no longer grows with what it stores beyond a file's reference chunk, which stops at 65,536 segments ([ADR-0201](adr/0201-a-snapshots-bookkeeping-waits-in-its-spool.md) and its Amendments 1 to 8) |
| Do manifests carry physical locations? | No — logical object identifiers only ([ADR-0007](adr/0007-logical-object-identifiers-in-manifests.md)) |
| Q22 — sparse restore materialised zeroes | Holes now restore as holes, option (a). A restore hashes each hole as the zeroes it reads as and skips it rather than writing it, in the engine's spool, in what the engine emits, and in the recovery tool. On Windows, a file that will have a hole is marked sparse first, because NTFS otherwise allocates what a write skips. A destination that cannot seek, or already holds bytes where the file goes, is given the zeroes written out. Allocation is the oracle, on all three CI platforms. On the way, capture learned to describe a file that is one hole, which it had been refusing ([ADR-0079](adr/0079-sparse-restore.md)) |
| Q6 — which function computes the content id? | SHA-256, kept by the owner with the [benchmark](segment-hash-benchmark.md) in hand. It runs at about 1.5 GiB/s on one thread with the processor's SHA extensions, and at 359–435 MiB/s without them, where on incompressible data it sits at about NFR-PERF-007's target. A managed BLAKE3 removes the old portability objection. But no durable object records a content-hash profile, so switching would be a format change, not the profile switch the specification had claimed ([ADR-0004 Amendment 1](adr/0004-segment-hash-function.md#amendment-1-2026-09--sha-256-is-kept-and-there-is-no-profile-field-to-change-it-through), [02 §2.1](../specifications/repository-format/02-identifiers.md#21-profile-choice)) |
| Q21 — the source-identity hint grew with the repository, not with the change | Resolved by keying it on the **source key** rather than the snapshot: `/hints/identity/<shard>/<source-key>/<captured-at>/<snapshot-id>`, one small object per file version created, found by listing one prefix whose entries are chronological. The per-snapshot map it replaced described the whole tree every run, at a measured ~52 bytes per file; a one-file change to a 1 024-file tree now adds 7 386 bytes to the store against ~57 200 before. The accepted price is object count — one store object, and on a metered store one request, per changed file — which is the per-object overhead blobs exist to amortise, and it is the cheaper side from the second capture onward ([ADR-0007 Amendment 2](adr/0007-logical-object-identifiers-in-manifests.md), [06 §11](../specifications/repository-format/06-manifests.md#11-source-identity)) **Revisited 2026-10 ([ADR-0090](adr/0090-a-backups-hints-are-one-pack.md)):** the accepted price was most of a first backup's bill on a metered store, about 2 000 requests per GB against NFR-PERF-008's 20. A third shape, a pack per backup naming only the versions it created, costs what changed as this one does and one request a backup. Writers now publish that, and the per-file objects stay readable |
| Q12 — should `xchacha20-poly1305-v1` ship while unverified? | No — the profile is **withdrawn** and `0x0002` is reserved, never to be assigned to another suite. Cross-verification against a second independent implementation is the condition on which a third-party primitive is admitted here, and none existed for XChaCha20-Poly1305. An unverified AEAD is a different order of risk from an unverified KDF, and it would be discovered inside bytes the user had already stored; a format version can add a profile but cannot un-admit one that written repositories depend on. The cost — slower on hardware without AES acceleration — is accepted ([ADR-0005 Amendment 4](adr/0005-aead-suite-and-nonce-construction.md), [03 §6.1](../specifications/repository-format/03-keys.md#61-where-each-primitive-comes-from)) |
| Q16 — where does the blob digest live? | On the index delta, as `covered_blob_digests` — an optional array parallel to `covered_blob_ids`, inside the signature ([07 §2.2](../specifications/repository-format/07-index.md#22-covered-blob-digests)). A replication receipt has to be checkable by the participant receiving the blob, and the catalogue is device-local, so it stays as a cache and this is the durable copy. Optional because the format's integrity rests on per-record AEAD tags; a **present** digest that does not match is a damage finding, and absence is not |
| Q17 — what shape are leases, tombstones and audit-period records? | Specified as [11 — Lifecycle objects](../specifications/repository-format/11-lifecycle-objects.md), with types `0x0D`, `0x0E`, `0x0F`. Only the **tombstone** is signed, because only it authorises anything; its grace is counted in index generations rather than wall time, since the format has no trusted clock. A lease authorises nothing and may be ignored. An audit-period record carries counts and keyed identifiers and no path, name or content hash, because it is the object most likely to be exported in a diagnostic bundle |
| Q4 — is canonical CBOR the right metadata encoding, and what does it cost? | Yes, and the cost is measured: **8.6 %** over a floor computed to flatter a bespoke binary format, and **1.50× cheaper** than canonical JSON ([benchmark](metadata-encoding-benchmark.md)). [ADR-0003](adr/0003-canonical-metadata-encoding.md) is Accepted. The benchmark also corrected the ADR's own reasoning: JSON's size penalty is real but modest, and determinism — not size — is what disqualifies it, because object identifiers derive from encoded bytes. The remaining confirmation, an independent reader from the published specification, is [freeze-gate item 2](roadmap.md#format-v1-freeze-gate) rather than a separate question |
| Q11 — should a segment reference carry a `last_known_blob` hint? | No. A hint exists, as a separate optional object per snapshot; in the manifest it would have made the same content encode differently per device and broken cross-device dedup ([ADR-0007 Amendment](adr/0007-logical-object-identifiers-in-manifests.md), [06 §10](../specifications/repository-format/06-manifests.md)) |
| How is nonce uniqueness guaranteed? | Per-blob key derivation, record ordinal as nonce ([ADR-0005](adr/0005-aead-suite-and-nonce-construction.md)) |
| Is cross-device dedup safe by default? | Yes — `repository` is the default and verifies on reuse; `device` is the hardened opt-in ([ADR-0006](adr/0006-object-identifiers-and-dedup-trust-domains.md)) |
| How does GC avoid deleting in-flight blobs? | Write-intent journal records; leases are advisory ([ADR-0009](adr/0009-garbage-collection-safety.md)) |
| Does an offline destination block snapshots? | For a staging set, no — commit is per-replica ([ADR-0011](adr/0011-commit-versus-replication-semantics.md)). For a direct-ship set, one offline destination still does not block (the run writes to the reachable ones), but with **no** reachable destination the capture deliberately refuses — the owner's accepted trade for holding no local copy ([ADR-0046](adr/0046-direct-to-destination-publication.md) §4, [ADR-0011 Amendment 4](adr/0011-commit-versus-replication-semantics.md#amendment-4-2026-08--commit-re-unifies-with-the-destinations-for-direct-ship-sets)) |
| How is a checkpoint conflict resolved? | Both retained, both applied, under explicit generation precedence ([ADR-0008](adr/0008-index-generations-and-checkpoints.md), [ADR-0017](adr/0017-index-entry-supersession.md)) |
| What is in the recovery kit? | Withdrawn ([ADR-0060](adr/0060-the-passphrase-is-the-recovery-credential.md)) — there is no kit; the passphrase and reach to an archive are the whole recovery credential |
| How are blob identifiers formed? | Writer-allocated and opaque, not content-derived ([ADR-0016](adr/0016-blob-identifier-formation.md)) |
| What happens when two index entries map one object? | Highest generation wins; relocations typed as supersessions ([ADR-0017](adr/0017-index-entry-supersession.md)) |
| Does `protected` require an offsite copy? | Yes — a replica outside the source's failure domain ([ADR-0018](adr/0018-replica-failure-domains.md)) |
| Is the local database disposable? | The catalogue is; device identity and pairings are not ([ADR-0010](adr/0010-local-store-separation.md)) |
| Can compaction relocate records byte-identically? | In format 2, no — compaction decrypts and re-seals; the AAD and its ordinal are unchanged ([ADR-0025](adr/0025-compaction-reseals-records.md)). In format 3, yes, and it is built: the key is the object's, the nonce rides the record and the AAD names no position, so `Repository.Packing/BlobWriter`'s `AppendSealedRecordAsync` copies a sealed record into another blob verbatim ([ADR-0052](adr/0052-relocatable-records-format-v3.md)). The compactor written over it is built for format 3 and refuses format 2 by name — where the answer is not merely "decrypt and re-seal" but "a service cannot", holding the structure key and not the content key ([ADR-0067](adr/0067-the-keyless-compactor.md)) |
| What licence does the project carry? | Dual: code AGPL-3.0-only + commercial licences from the maintainer; `specifications/` Apache-2.0 so independent readers stay unencumbered ([ADR-0001](adr/0001-licence-and-contribution-model.md)) |
| Where does the concurrency default sit, and does per-record spool pinning survive measurement? | Both answered by measurement, not opinion. `Concurrency` stays at **2**: 360.8 MiB/s at 2 against 356.9 at 4, because a single-threaded reader and a single-threaded ordering barrier leave four logical cores little to spare. Pinning **survives**, moved from per record to per blob — one `fsync` and one sidecar write per blob, at which price the question of whether it earns its cost does not arise ([ADR-0029](adr/0029-pipeline-and-service-concurrency.md) §6, [phase-2 benchmarks](phase-2-benchmarks.md)) |
