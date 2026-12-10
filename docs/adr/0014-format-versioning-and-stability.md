# ADR-0014 — Format versioning and pre-1.0 stability posture

**Status:** Proposed (amended 2026-09) · Implemented — see [implementation status](../implementation-status.md#by-decision)
**Date:** 2026-08
**Requirements:** NFR-COMP-001..004, NFR-COMP-006, NFR-COMP-007, NFR-REL-008
**Review finding:** [M6](../review/2026-08-architecture-review.md#m6--no-stability-posture-for-pre-10-repositories)

---

## Context

The proposal set out good rules for format evolution — feature advertisement rather than a single integer version, safe refusal on unknown required features, append-only upgrades where possible, resumable migration that never destroys the last readable generation.

It never said **when v1 freezes**, or what guarantee applies before it.

That gap has a concrete consequence. Early adopters will point real backups at pre-1.0 builds, and for some of them it will be the only copy. Without a stated posture the project ends up either shipping a breaking change that destroys those repositories, or frozen on a format it wanted to revise — and the choice arrives as a crisis rather than a decision.

## Decision

### Independent version axes

Repository format · blob format · record format · manifest schema · index schema · encryption profile · peer protocol · recovery-kit format · configuration schema · importer compatibility.

Each versions independently. A reader advertises a **feature set**, not a single integer, so partial capability is expressible.

### Rules

- Unknown **required** features cause safe refusal with a named reason. A reader never guesses and never partially reads.
- Unknown **optional** fields follow documented preserve-or-ignore rules.
- Upgrades are append-only where possible.
- A repository may contain multiple object generations simultaneously.
- Format migration is resumable and never destroys the last readable generation.
- Recovery tooling for every supported major format remains downloadable and buildable from published source.
- Deprecation requires a published migration path and a support window.

### Pre-1.0 posture

> **Repositories created by pre-1.0 builds carry no forward-compatibility guarantee.**

- Builds **warn at repository creation** that the format is unstable and the repository may not be readable by a later build.
- The format version is always recorded, so a build **refuses** a repository it cannot read rather than misreading it. This is non-negotiable even pre-1.0: refusing is recoverable, misreading is not.
- Each pre-1.0 breaking change ships **either** a migration tool **or** an explicit statement that re-seeding is required.
- Pre-1.0 builds carry a prominent statement that they must not hold the only copy of anything.

### Freeze gate

> **Amended 2026-09.** Format 1 was withdrawn before this gate was reached ([Amendment 1](#amendment-1-2026-09--format-1-withdrawn-before-freeze)). The gate below reads against **format 2**, which is what the product creates by default and what the one live installation holds; its items are unchanged.
>
> **Amended again 2026-09.** Readers now accept format 2 **and format 3** ([ADR-0052](0052-relocatable-records-format-v3.md), built for the record and blob planes), and a repository's version is fixed at creation — `init --format-version 3` is the only way to ask for one, and the service still creates format 2. A pre-format-3 reader refuses such a repository by name on the required feature `0x0003`, which is this record's versioning rule working rather than an exception to it: *refuse, never misread*. The gate's items are still unchanged and still read against format 2, because that is the format an independent reader would be written for; nothing freezes while a second version is a week old.

Format v1 freezes only when all of the following pass ([`../roadmap.md`](../roadmap.md#format-v1-freeze-gate)):

1. Segmentation benchmark published — `fixed-v1` versus `cdc-v1` ([ADR-0002](0002-segmentation-strategy.md)).
2. **Independent reader** written from the published specification alone, by an author who did not write the format, in a different language, passing the conformance fixtures. This is the real test of NFR-COMP-004.
3. Specification and conformance fixtures public.
4. External format review complete.
5. Threat model reviewed against the frozen format.
6. Licence decided ([ADR-0001](0001-licence-and-contribution-model.md)).

## Consequences

**Positive**

- Early adopters can make an informed decision instead of an implicit bet.
- The project can revise the format pre-1.0 without betraying anyone.
- Refuse-rather-than-misread means a version mismatch is an inconvenience, never data loss.
- Criterion 2 makes the independence claim testable rather than rhetorical — and it is where the original proposal's Phase 0 criterion belonged ([H2](../review/2026-08-architecture-review.md#h2--two-phase-0-exit-criteria-cannot-be-met-at-phase-0)).

**Negative**

- Warning at repository creation will deter some early adopters. That is the correct trade for a backup product: a user who would have been deterred by the warning is a user who would have been harmed by its absence.
- The freeze gate is demanding and will delay v1, particularly criterion 2.

## Alternatives considered

**Guarantee forward compatibility from the first public build.** Rejected. It would freeze the format before the segmentation benchmark and before any independent implementation has stress-tested the specification — which is to say, before we know whether it is right.

**No posture; handle breakage case by case.** Rejected. This is the original position, and it converts a decision into a crisis.

**Version by a single integer.** Rejected. Cannot express partial capability, so a reader supporting most of a version has no way to say so and must refuse everything.

## Amendment 1 (2026-09) — format 1 withdrawn before freeze

**What changed.** Repository format 1 — a random master key wrapped under a passphrase-derived key-encryption key at `/keys/<key-id>`, with a symmetric data-key family beneath it — is withdrawn. Format 2 ([ADR-0042](0042-write-only-repositories.md)), which had been an opt-in beside it, is the only format the product writes or reads. Nothing that opened a format-1 repository remains in the code, and nothing that could hold a service passphrase for one remains either: the service opens every archive with the write credential first-run setup stores ([ADR-0044](0044-first-run-setup.md)), and the passphrase is present only where a person is.

**Why this is allowed.** The pre-1.0 posture above says a breaking change ships either a migration tool or an explicit statement that re-seeding is required. This is the second kind, and the honest reason it costs nothing is that there is no installed base: the product is pre-release, and the one live installation went through setup and has only ever written format 2. A migration would have moved nobody's data.

**What the number does.** Format 1's number is **not reused**. The descriptor's `format_version` and every sealed data blob's envelope and associated data carry `2`; a reader that meets `1` refuses it by name — *refuse, never misread*, exactly as this record requires — and names re-seeding from a live installation as the remedy. One consequence is recorded because it would otherwise look like an error: format 2's **symmetric** containers — metadata blobs and standalone records — still stamp `1` in their envelopes and associated data, because the symmetric construction is the one format 1 defined and format 2 kept byte for byte, and the stamp is authenticated data over bytes already on disk ([04 §4](../../specifications/repository-format/04-record.md#4-associated-data)).

> **Amended 2026-09 ([Amendment 2](#amendment-2-2026-09--a-repositorys-version-is-carried-by-two-objects)):**
> the gate no longer reads against format 2 alone. Format 3 is what the
> product creates, and a repository that has been upgraded holds objects
> of both, so the independent-reader criterion is a reader of every
> version a repository may hold.

> **Amended 2026-10.** The product now creates format 5
> ([ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md)), and reads 2
> to 5. The criterion above covers all four, and each has a committed fixture.

> **Amended 2026-11.** The product now creates format 6
> ([ADR-0184](0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)), and reads 2 to
> 6. The criterion above covers all five, and each has a committed fixture.

> **Amended 2026-11.** The product now creates format 7
> ([ADR-0197](0197-format-7-a-failure-says-what-stands-in-its-place.md)), and reads 2 to
> 7. The criterion above covers all six, and each has a committed fixture.

**What the gate means now.** The freeze gate's six items are unchanged and read against format 2 — see the second amendment note at the gate for what format 3's arrival does and does not change. The conformance vectors and the committed fixture are format 2's ([conformance](../../specifications/repository-format/conformance/README.md)); the independent-reader criterion is a reader of format 2.

**What was given up.** The choice at creation between two formats, and with it the service's passphrase mode, its platform keystore and the `unlock`/`lock` verbs ([ADR-0028 §9](0028-service-boundary-and-deployment-topologies.md), [ADR-0033](0033-hosting-under-an-os-service-manager.md), both amended). A format-1 recovery kit still parses — its wire shape is pinned until the kit itself goes — but cannot be opened.

## Amendment 2 (2026-09) — a repository's version is carried by two objects

**What changed.** A repository's format version is no longer stated by the
descriptor alone. The descriptor says what the repository was **created** at
and never changes; a signed, append-only **format-upgrade record**
([11 §5](../../specifications/repository-format/11-lifecycle-objects.md#5-format-upgrade-record),
[ADR-0066](0066-the-format-upgrade-record.md)) says what it writes from its
next sealed object onward. A reader's *effective* version is the higher of
the two, and the difference is reported rather than collapsed — the recovery
tool prints `format 3 (created at 2)`.

**Why the descriptor could not carry it.** Rewriting the descriptor is the
obvious mechanism and it cannot reach the copies: a destination is seeded
with it if absent and never again, a peer keeps the copy it has, and
`repository-format` may not be named by a retention instruction. A rewrite
would move the source alone and leave every replica claiming the older format
over newer objects. ADR-0066 records the three paths and the evidence.

**What this does to *refuse, never misread*.** The rule holds in substance
and loses its diagnosis. A build that predates a version refuses a repository
stamped at it by name, at the door, through the descriptor's required-feature
list — but an *upgraded* repository's descriptor is unchanged, so such a
build reaches the first newer object and refuses **that**, as damage. No byte
is read wrongly; the reader is simply told the wrong thing about why. This is
the stated price of append-only propagation, accepted here on the same ground
that let format 1 be withdrawn: the product is pre-release, and the recovery
tool ships from the same build as the service.

**What the gate reads against.** Every version a repository may hold. Format
3 is what the product creates; format 2 is what every repository created
before it is, and remains supported for creation and frozen as a fixture; and
after an upgrade one repository holds both, so a reader that implements only
one restores only part of it (NFR-COMP-004 as amended).

> **Amended 2026-10 ([ADR-0096](0096-format-4-an-index-generation-per-delta.md)).**
> Format 4 is what the product creates now, and formats 2 and 3 remain
> creatable and frozen as fixtures. A format-4 repository's newer objects
> are its index deltas rather than its blobs, so a build that predates it
> and opens an upgraded repository refuses its first delta carrying an
> index generation, as damage, on this amendment's terms.

> **Amended 2026-10 ([ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md)).**
> Format 5 is what the product creates now, and formats 2 to 4 remain
> creatable and frozen as fixtures. A format-5 repository's newer objects are
> its checkpoints, so a build that predates it and opens an upgraded
> repository refuses each checkpoint carrying deltas, as damage, and still
> reads every delta at its key.

> **Amended 2026-10 ([ADR-0066 Amendment 1](0066-the-format-upgrade-record.md#amendment-1-2026-10--a-build-writes-only-a-format-it-implements)).**
> *Refuse, never misread* binds a writer too. A build that opens a repository
> upgraded past it reads what it can and writes nothing into it. Before, it
> wrote its own newest format's objects there, under a version whose rules it
> had never seen.

> **Amended 2026-11 ([ADR-0184](0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)).**
> Format 6 is what the product creates now, and formats 2 to 5 remain
> creatable and frozen as fixtures. A format-6 repository's newer objects are
> manifests carrying a file's flags or a link's form, so a build that predates
> it and opens an upgraded repository will refuse each such manifest, as
> damage, and cannot restore that entry. Nothing writes either key yet.
>
> **2026-11.** Capture writes both from format 6: a file's and a folder's
> flags ([ADR-0180 Amendment 3](0180-capture-names-the-file-flags-it-does-not-keep.md#amendment-3-2026-11--format-6-keeps-the-flags-a-folders-too))
> and a junction's form ([ADR-0183 Amendment 1](0183-capture-reads-a-reparse-point-as-a-link-only-where-its-tag-names-one.md#amendment-1-2026-11--capture-keeps-a-junctions-form)).

> **Amended 2026-11 ([ADR-0197](0197-format-7-a-failure-says-what-stands-in-its-place.md)).**
> Format 7 is what the product creates now, and formats 2 to 6 remain
> creatable and frozen as fixtures. A format-7 repository's newer objects are
> error manifests whose failures say what stands in their place, so a build
> that predates it and opens an upgraded repository will refuse each such
> error manifest, as damage, and cannot say what that snapshot failed.
> Nothing writes the key yet.

> **2026-11.** Capture writes it from format 7, where a file kept its
> version or a folder its tree ([ADR-0197 Amendment 1](0197-format-7-a-failure-says-what-stands-in-its-place.md#amendment-1-2026-11--the-backup-writes-the-key-and-a-restore-reads-it)).

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | |
| 2026-09 | Amended | Format 1 withdrawn before freeze; the gate reads against format 2 ([Amendment 1](#amendment-1-2026-09--format-1-withdrawn-before-freeze)). |
| 2026-11 | Amended | Format 7 admitted beside formats 2 to 6, and created by default ([ADR-0197](0197-format-7-a-failure-says-what-stands-in-its-place.md)): a format-7 descriptor lists `0x0007` beside `0x0003`, `0x0004`, `0x0005` and `0x0006`, either mismatch is a violation, and a version above 7 is refused naming 2 to 7 (`Repository.Format/Descriptor/RepositoryDescriptorCodec`, `Domain/FormatVersions`). A capture failure may say in key 4 that what the tree holds at its path is what the snapshot before held there; nothing writes it yet. Blobs are still stamped 3, the index is format 5's and the manifests format 6's. The committed fixture-repository-v7 joins the fixtures (`Repository.ConformanceTests/FixtureRepositoryV7Tests`) |
| 2026-11 | Amended | Format 8 admitted beside formats 2 to 7, and created by default ([ADR-0202](0202-format-8-a-large-files-references-are-written-in-runs.md)): a format-8 descriptor lists `0x0008` beside `0x0003` to `0x0007`, either mismatch is a violation, and a version above 8 is refused naming 2 to 8 (`Repository.Format/Descriptor/RepositoryDescriptorCodec`, `Domain/FormatVersions`). A large file's references may be held in reference runs its manifest lists in key 15; nothing writes them yet. Blobs are still stamped 3, the index is format 5's, failures format 7's and the other manifests format 6's. The committed fixture-repository-v8 joins the fixtures (`Repository.ConformanceTests/FixtureRepositoryV8Tests`) |
| 2026-12 | Amended | Format 9 admitted beside formats 2 to 8, and created by default ([ADR-0223](0223-format-9-a-records-header-states-no-plaintext-length.md)): a record's header states no plaintext length, its containers are stamped 9, a format-9 descriptor lists `0x0009` beside `0x0003` to `0x0008`, either mismatch is a violation, and a version above 9 is refused naming 2 to 9 (`Domain/FormatVersions`, `Domain/FormatLimits`, `Repository.Format/Descriptor/RepositoryDescriptorCodec`). The committed `fixture-repository-v9` and `records-v9.json` freeze its read contract (`Repository.ConformanceTests/FixtureRepositoryV9Tests`, `Repository.ConformanceTests/RecordFramingV9ConformanceTests`). |
| 2026-12 | Amended | Format 10 admitted beside formats 2 to 9 ([ADR-0224](0224-format-10-a-records-stored-length-is-padded.md)): a writer pads every record it frames under compression profile `zstd-padme-v1`, its containers are format 9's, a format-10 descriptor lists `0x000A` beside `0x0003` to `0x0009`, either mismatch is a violation, and a version above 10 is refused naming 2 to 10 (`Domain/FormatVersions`, `Domain/FormatLimits`, `Repository.Format/Descriptor/RepositoryDescriptorCodec`). This build reads and writes it and still creates format 9. **(2026-12)** Format 10 is created by default; the committed `fixture-repository-v10` and `records-v10.json` freeze its read contract (`Repository.ConformanceTests/FixtureRepositoryV10Tests`, `Repository.ConformanceTests/RecordFramingV10ConformanceTests`). |
| 2026-11 | Amended | Format 6 admitted beside formats 2 to 5, and created by default ([ADR-0184](0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)): a format-6 descriptor lists `0x0006` beside `0x0003`, `0x0004` and `0x0005`, either mismatch is a violation, and a version above 6 is refused naming 2 to 6 (`Repository.Format/Descriptor/RepositoryDescriptorCodec`, `Domain/FormatVersions`). A manifest may keep a file's flags in metadata key 11 and name a link a mount point in key 14; nothing writes either yet. Blobs are still stamped 3 and the index is format 5's. `fixture-repository-v6` joins the fixtures |
| 2026-10 | Amended | Format 5 admitted beside formats 2 to 4, and created by default ([ADR-0097](0097-format-5-a-checkpoint-carries-its-deltas.md)): a format-5 descriptor lists `0x0005` beside `0x0003` and `0x0004`, either mismatch is a violation, and a version above 5 is refused naming 2 to 5 (`Repository.Format/Descriptor/RepositoryDescriptorCodec`, `Domain/FormatVersions`). Blobs are still stamped 3 and deltas are format 4's. `fixture-repository-v5` joins the fixtures |
| 2026-10 | Amended | Format 4 admitted beside formats 2 and 3, and created by default ([ADR-0096](0096-format-4-an-index-generation-per-delta.md)): a format-4 descriptor lists `0x0004` beside `0x0003`, either mismatch is a violation, and a version above 4 is refused naming 2 to 4 (`Repository.Format/Descriptor/RepositoryDescriptorCodec`, `Domain/FormatVersions`). Blobs are still stamped 3. `fixture-repository-v4` joins the fixtures |
| 2026-09 | Amended | Format 3 admitted beside format 2: readers accept both, a repository's version is fixed at creation and declared by a required descriptor feature, and a build without that feature refuses by name ([ADR-0052](0052-relocatable-records-format-v3.md)). `Domain/FormatVersions` and `Domain/FormatLimits` carry the two versions and the container stamp each implies; `Repository.Format/Descriptor/RepositoryDescriptorCodec` holds the feature and its consistency rule. The freeze gate is unchanged and still reads against format 2 |
| 2026-09 | Amended | A repository's version is carried by two objects rather than one ([Amendment 2](#amendment-2-2026-09--a-repositorys-version-is-carried-by-two-objects)): the descriptor states what it was created at, and a signed append-only format-upgrade record states what it writes ([ADR-0066](0066-the-format-upgrade-record.md)). Format 3 is now the creation default (`Domain/FormatLimits`, `Agent/ServiceRuntime`), the effective version is read on every open (`Repository/RepositoryLifecycle`, `Repository.Format/Lifecycle/FormatUpgradeRecord`), and the freeze gate reads against every version a repository may hold. *Refuse, never misread* holds and loses its diagnosis: an older build meets an upgraded repository at its first newer object rather than at the door |
| 2026-10 | Amended | A build writes only a repository whose effective version it implements, and reads one upgraded past it without writing ([ADR-0066 Amendment 1](0066-the-format-upgrade-record.md#amendment-1-2026-10--a-build-writes-only-a-format-it-implements); `Repository/NewerFormatException`) |
| 2026-12 | Amended | Format 11 admitted, read and written but not yet created: a tree manifest may name the accounts its entries' access lists name, and a format-11 descriptor lists account-names ([ADR-0234](0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md) Amendment 1; `Domain/FormatVersions`, `Repository.Format/Descriptor/RepositoryDescriptorCodec`). **(2026-12)** Format 11 is created by default and is what an upgrade moves a set to ([ADR-0234](0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md) Amendment 4; `Domain/FormatLimits`); the committed fixture-repository-v11 freezes its read contract (`Repository.ConformanceTests/FixtureRepositoryV11Tests`) |
| 2026-12 | Amended | Format 12 admitted, read and written but not yet created: a data blob's records seal their keys under one key agreement, its data blobs are stamped 12 and its metadata blobs 9, and a format-12 descriptor lists blob-sealing-agreements ([ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) Amendment 1; `Domain/FormatVersions`, `Repository.Format/Descriptor/RepositoryDescriptorCodec`). **(2026-12)** Format 12 is created by default and is what an upgrade moves a set to ([ADR-0235](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) Amendment 3; `Domain/FormatLimits`); the committed fixture-repository-v12 and `records-v12.json` freeze its read contract (`Repository.ConformanceTests/FixtureRepositoryV12Tests`, `Repository.ConformanceTests/SealedRecordKeyV12ConformanceTests`) |
