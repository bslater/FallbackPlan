# ADR-0234 — Format 11: a folder names the accounts its access lists name

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-MAN-003 (what a manifest holds, which a tree's key 6 joins from format 11), FR-RST-003 (the plan names what a restore will not write back), FR-RST-004 (each item names the attributes the target did not get back), NFR-COMP-004 (a committed fixture for each format)
**Related:** [Q35](../open-questions.md#q35--how-does-an-acl-come-back-on-a-machine-that-did-not-capture-it), which this answers as its option (b); [ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md) §3 and [ADR-0176](0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md) §2, the rules this extends; [ADR-0085](0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md), an owner given back by name; [ADR-0178](0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md), the wider-access check; [ADR-0014](0014-format-versioning-and-stability.md) and [ADR-0066](0066-the-format-upgrade-record.md), how a format lands; [ADR-0184](0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md), the last format to add a manifest key; [ADR-0189](0189-a-sets-full-walk-is-a-setting-of-the-set.md), a folder taken unwalked; [threat model T-18](../threat-model.md#t-18-writer-identity-cloning)

**Built:**
- The wire, step 1 of [Building it](#building-it) ([Amendment 1](#amendment-1-2026-12--the-wire-is-built)): `Domain/FormatVersions` defines format 11 (`AccountNames`), whose containers are format 10's, and `Domain/FormatLimits` reads and writes it, creating format 10 until step 4. `Domain/AccountName` names one account, a Linux one by number and a Windows one by SID, and orders them as key 6 lists them. `Repository.Format/Manifests/TreeManifest` reads and writes key 6 and holds it to §1's rules at read and at write, and its `TreeChain` merges a chain's names and refuses one that gives an account two. `Repository.Format/Descriptor/RepositoryDescriptorCodec` adds feature `0x000B`, `account-names`, and `Repository/RepositoryLifecycle` lists it at format 11.
- The tests: `Repository.Tests/Format/TreeAccountNamesTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Domain.Tests/FormatVersionsTests` and `Hosts.Tests/CreatedFormatTests`. `Repository.FuzzTests/FuzzCorpus` seeds the decoder with a tree naming a uid, a gid and a domain SID.

- A Linux walk names its ACLs' accounts, step 2 ([Amendment 2](#amendment-2-2026-12--a-linux-walk-names-its-acls-accounts)): `Domain/MetadataRules` lists the numbers an entry's ACLs name, `Filesystem.Local/LocalFileSystemSource` names each as the machine names it now, and `Repository/SnapshotPublication` writes, at format 11, each folder's names into the manifest of its chain that holds the entries naming them, the folder's own into the head. The tests: `Repository.Tests/TreeAccountNamesCaptureTests`, `Repository.Tests/LocalTreeAccountNamesCaptureTests`, `Domain.Tests/AclNumberedAccountsTests` and `Filesystem.Tests/LocalAccountNamingTests`.

- The service's restore translates a Linux ACL, step 3 ([Amendment 3](#amendment-3-2026-12--the-services-restore-translates-a-linux-acl)): `Domain/PosixAclTranslation` translates an ACL by a folder's names (`Domain/FolderAccountNames`), `Domain/MetadataWriter` writes what it gives, `Restore/RestoreAccountNames` reads a folder's chain once for the plan and once for the run, and `Restore/RestoreMetadata` says in the plan what will be held back and why. The tests: `Domain.Tests/AclTranslationTests` and `Repository.Tests/RestoreAclTranslationTests`.

- Format 11 is what this build creates, step 4 ([Amendment 4](#amendment-4-2026-12--format-11-is-what-this-build-creates)): `Domain/FormatLimits` creates at 11, equal again to the newest format this build reads, and the service's upgrade verb moves a set to it. The committed fixture-repository-v11 holds a folder whose tree names the account and the group its file's ACL grants. The tests: `Repository.ConformanceTests/FixtureRepositoryV11Tests`, `Hosts.Tests/CreatedFormatTests`, `Hosts.Tests/FormatUpgradeTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests` and `Domain.Tests/FormatVersionsTests`.

- The recovery tool and the command line's restore-file translate a Linux ACL, step 5 ([Amendment 5](#amendment-5-2026-12--the-recovery-tool-and-restore-file-translate-a-linux-acl)): `Recovery/RecoverySession` gives the writer each manifest's names for the entries it holds and the head's for the folder's own, and `Cli/CliApplication`'s restore-file the names of the tree it finds its file in, so `Domain/MetadataWriter` translates by the service's rule. The tests: `Repository.Tests/RecoveryAclTranslationTests` and `Cli.Tests/RestoreFileAclTranslationTests`.

- A Windows walk names its descriptors' accounts, step 6 ([Amendment 6](#amendment-6-2026-12--a-windows-walk-names-its-descriptors-accounts)): `Domain/WindowsSecurityDescriptor` lists the SIDs of the form S-1-5-21 a descriptor names, which `Domain/MetadataRules` gives for an entry, `Filesystem.Local/WindowsAccountNames` names each as the machine names it now, the machine's own by its account domain, and `Repository/SnapshotPublication` writes them, at format 11, into each folder's tree by step 2's path. The tests: `Domain.Tests/DescriptorNameableSidsTests`, `Repository.Tests/TreeAccountNamesCaptureTests`, `Filesystem.Tests/WindowsAccountNamingTests` and `Repository.Tests/LocalTreeAccountNamesCaptureTests`, whose Windows tests run on Windows alone and have not run yet.

Step 7 is not built. No restore translates a Windows descriptor, so a descriptor naming an account the target does not know is held back as before, its folder's names unread.

---

## Context

A file's owner and group are captured by name ([06 §4.1](../../specifications/repository-format/06-manifests.md#41-metadata-map) keys 5 and 6), and a restore gives the file to whatever the name resolves to on the target ([ADR-0085](0085-a-restore-gives-a-file-back-to-its-owner-where-it-may.md)). A file's access list is captured as the platform stores it, and that names accounts by number:

- **A Linux POSIX ACL** (key 8, `system.posix_acl_access`, and a folder's `system.posix_acl_default`) names each account and group it grants by uid or gid. It is written back only where this installation captured the snapshot ([ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md) §3).
- **A Windows security descriptor** (key 7) names its owner, its group and each account its lists name by SID. It is written back only where the machine knows every SID ([ADR-0176](0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md) §2). A local account's SID is the machine's own, so a person who rebuilds Windows and makes their account again gets a new one.

So a restore onto a machine rebuilt after a loss brings no access list back that names an account. [Q35](../open-questions.md#q35--how-does-an-acl-come-back-on-a-machine-that-did-not-capture-it) set out four answers. The maintainer chose (b): each folder names its entries' accounts.

Two facts shape the decision:

- **A tree's keys are closed.** A reader refuses a key it does not know ([06 §3.1](../../specifications/repository-format/06-manifests.md#31-no-physical-location--and-why)), so a new key comes as a format, as [ADR-0184](0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)'s did.
- **The service's restore does not find a file through its folder.** Q35 said every restore already reads a file's folder to find it. The recovery tool and the command line's `restore-file` do, walking the trees. The service's restore finds a file through the catalogue, and its plan reads a folder's tree only to give the folder its own metadata. So it must read the tree of each folder holding a file it translates (§4).

## Decision

### 1. A tree manifest's key 6 names the accounts its access lists name

The tree manifest ([06 §5](../../specifications/repository-format/06-manifests.md#5-tree-manifest)) gains key 6, `account_names`: an array of `[kind, id, name]`, one for each account or group that an access list it covers names by number and that the capturing machine could name.

| Kind | Names | `id` | `name` |
|------|-------|------|--------|
| 1 | A Linux account | its uid, an unsigned integer | the account's name |
| 2 | A Linux group | its gid | the group's name |
| 3 | A Windows account of the capturing machine | its SID, in binary form | the account's name alone |
| 4 | A Windows group of the capturing machine | its SID | the group's name alone |
| 5 | A Windows account of a domain | its SID | `DOMAIN\name` |
| 6 | A Windows group of a domain | its SID | `DOMAIN\name` |

- **Sorted, each once.** Entries sort by kind, then by `id`: a number by its value, a SID by its raw bytes. A `(kind, id)` appears at most once.
- **Absent where it names nothing.** A reader refuses an empty array, an unassigned kind, an `id` of the wrong type, a SID that does not read or is not `S-1-5-21-…`, and a name that is empty or longer than 512 bytes.
- **What a manifest covers.** The POSIX ACLs (key 8) and the security descriptor (key 7) of each of its entries that is not a folder: a file, a link or a special file, whose own manifest carries them. The head of a chain covers the folder's own metadata (key 2) too. A sub-folder names its own in its own tree.
- **A chain.** Each manifest of a sharded chain names those of its own entries, and the head the folder's too. So a manifest's names grow with its own entries, never with the chain, and a chain still keeps each manifest under the metadata limit ([06 §9](../../specifications/repository-format/06-manifests.md#9-sharding)). Every manifest of a chain that names one number gives it one name.

A file's own manifest is unchanged. No file version is rewritten for this, and the metadata digest an incremental compares does not move.

### 2. What a writer names

- **On Linux,** each uid an ACL's named-user entries give and each gid its named-group entries give, in an access or a default ACL, that the capturing machine resolves to a name. A number with no name there is left out. The owner, owning-group, mask and other entries name nobody.
- **On Windows,** each SID of the form `S-1-5-21-…` that the descriptor names, as its owner, its group, or in an access or audit entry, and that the machine resolves to an account. It is the machine's own where its domain part is the machine's account domain, and a domain's otherwise. Every other SID means the same on every machine: a built-in account or group, a service, a capability. It is not named. Its name is localised and adds nothing a restore uses.
- **A name as the platform gives it.** One that is not UTF-8 is left out.
- **Only from format 11.** A writer writes key 6 only where the repository's effective version is 11 or later, as [ADR-0184](0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md) §4 has it for its keys.

### 3. A restore translates an access list it would hold back

The names change nothing that comes back today. They are read only for an access list the restore would otherwise hold back.

- **On Linux.** Where [ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md) §3 writes an ACL as captured, at the installation that captured the snapshot, nothing changes. Elsewhere, an ACL that names accounts by number is translated. Each named uid and gid becomes the number its name has on the target, the entries are put back in the order Linux requires, and the ACL is written. It is held back, as now, where the folder gives one of its numbers no name, a name does not resolve on the target, or two names resolve to one number. The plan says which, and the receipt names the ACL not applied.
- **On Windows.** Where [ADR-0176](0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md) §2 writes a descriptor, because the machine knows every SID, nothing changes. Otherwise each SID the machine does not know is translated. An account of the capturing machine becomes this machine's account of that name, and a domain's becomes the account of that `DOMAIN\name`. A name must resolve to one of its own sort, a user to a user and a group to a group. Where every SID is then known, the descriptor is written with the target's SIDs. Otherwise it is held back as now, and named. An audited account that does not translate holds back the audit list alone (ADR-0176 Amendment 3). The wider-access check judges the translated descriptor ([ADR-0178](0178-the-plan-names-a-file-its-new-folder-would-open-wider-than-it-was.md)).
- **Where the names come from.** An entry's names come from the manifest of its folder's chain that holds it, a folder's own from the head. A reader may take a number's name from any manifest of the chain. A chain that gives one number two names is a damage finding.
- **A tree that names nothing.** A tree written before format 11 names nothing, and so does one a folder taken unwalked keeps from then ([ADR-0189](0189-a-sets-full-walk-is-a-setting-of-the-set.md)). Its entries' access lists come back as they do today.

The capturing installation keeps the numbers because a uid there still names the account it named, and an account renamed since keeps its number. Translating there would hold back a renamed account's ACL, which comes back today.

### 4. Every restore reads the names

- **The recovery tool and `restore-file`** walk the trees to find a file. Each reads key 6 in the folder it walks through.
- **The service's restore** finds a file through the catalogue. Its plan reads, for each folder holding an item whose access list it would translate, that folder's chain once, and keeps its names for the plan and the run. So whether a list is translated or held back is decided in the plan, where every other attribute's fate is, and a run restores what its plan said.
- **A drill** restores as the service does.

### 5. Format 11

A format-11 descriptor lists `0x000B`, `account-names`, beside format 10's features. An earlier one never lists it, and either mismatch is a format violation ([01 §3.2](../../specifications/repository-format/01-object-layout.md#32-body)). So a reader that predates format 11 refuses a repository created at it by name, at open.

Format 11 adds key 6 and nothing else. Its records and containers are format 10's, padded. Formats 2 to 10 remain creatable on request and readable. A set below 11 is upgraded on request by [ADR-0066](0066-the-format-upgrade-record.md)'s record.

### 6. A name is a claim

Key 6 gives an access list the trust ownership already takes: a name that resolves to an account on the target is taken to be the same person. It is attribution by claim, as the device a snapshot names is ([threat model T-18](../threat-model.md#t-18-writer-identity-cloning)). A member of the repository who lies can already name any owner in key 5. Key 6 lets them name an access list's accounts as well, and no more.

## Consequences

**Positive**
- **An access list comes back on a rebuilt machine** where the accounts it names exist there by name. That is the restore this product exists for.
- **No file version is rewritten.** At the upgrade only folder trees change, and a tree is rewritten whenever anything in its folder changes anyway.
- **Small.** A folder names each account once, however many of its files name it. A home folder's tree names a handful.

**Negative**
- **An older build cannot read an upgraded repository's folders that name accounts.** It refuses key 6 as an unknown key, and the key sits on the tree, so it cannot read the folder at all, not one file of it. A repository created at 11 is refused at the door. That is [ADR-0066](0066-the-format-upgrade-record.md)'s stated price, larger here than at [ADR-0184](0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md), where it cost one file.
- **A snapshot written before format 11 gains nothing.** Q35's option (c), a person mapping accounts at restore, would remain the only way for it, and is not built.
- **A folder taken unwalked keeps its tree's names** until a full walk reads it again. So a renamed account is caught up on the full walk's cadence.
- **A file is named through its folder alone.** A restore that read a file's manifest without its folder would not translate. None does.
- **The service's restore reads one more tree** for each folder holding a file it translates, once per folder.

## Alternatives considered

- **(a) Each file names its ACL's accounts.** A key in the metadata map would move the metadata digest, so the first backup after the upgrade would write a new version of every such file, nearly every file on Windows, and a renamed account would make new versions. Not chosen.
- **(c) The person maps accounts at restore.** No format change, and it would work for every snapshot already written. But the person has to know who each number was, which on a rebuilt machine nothing here can tell them. Not chosen.
- **(d) As built.** Not chosen.
- **The whole chain's names in its head.** One manifest to read. But the head's size would grow with the whole folder's accounts rather than its own entries, and a chain exists to keep each manifest under the limit. Not chosen.
- **Translate at the capturing installation too.** It would hold back a renamed account's ACL, which comes back today. Not chosen.
- **Name every SID.** A built-in SID means the same on every machine, and its name is in the capturing machine's language. Naming it adds bytes no restore reads. Not chosen.

## What this record does not do

- **Capture macOS's own access lists.** They are not captured.
- **Map an account a person names.** That is Q35's option (c), not taken.
- **Give back an access list from a snapshot written before format 11** on another machine.

## Building it

1. **The wire.** Key 6 read and written, its rules held at read and at write, and a chain's names merged and held to one name a number. Format 11 defined, read and written, not yet created, and feature `0x000B`. Specification 06 §5 and §9 gain the key.
2. **A Linux walk names its ACLs' accounts.** At format 11, each tree names the uids and gids its entries' ACLs grant.
3. **The service's restore translates a Linux ACL.** The plan reads the names and says which it cannot translate. The receipt says what came back.
4. **Format 11 is what this build creates, and what an upgrade lands on.** A committed `fixture-repository-v11` holds a folder whose tree names an account a file's ACL grants.
5. **The recovery tool and `restore-file` translate.**
6. **A Windows walk names its descriptors' accounts.**
7. **A restore on Windows translates a descriptor.**

## Amendment 1 (2026-12) — the wire is built

Step 1 of [Building it](#building-it) is built, tests first: they failed to compile against the missing format, key and feature, 31 errors in four projects.

- **Format 11** is defined and read and written, not yet created. `FormatVersions.AccountNames` is 11, and its containers are format 10's, stamped 9. `FormatLimits.LatestFormatVersion` is 11 and `FormatLimits.FormatVersion` stays 10, which `Hosts.Tests/CreatedFormatTests` pins, as format 10's first step did. A format-11 descriptor lists `0x000B` beside format 10's eight features, and either mismatch is a violation.
- **Key 6** is read and written as §1 and [06 §5.1](../../specifications/repository-format/06-manifests.md#51-account-names) state it, and held to its rules at read and at write. Three of the refusals at read come as the CBOR reader's, a manifest that is not canonical, rather than key 6's own: an id of the wrong type, a name past 512 bytes, and an entry of more than three elements. Each is still a damage finding.
- **A chain** gives an account one name. `TreeChain.AccountNamesOf` merges a chain's names, and every whole-chain validation refuses a chain that gives one account two.
- **A tree that names nothing is unchanged,** byte for byte, so nothing a reader of format 10 reads changes until a writer names someone.

Fourteen mutants were each killed by these tests: every refusal of §1 relaxed in turn, a chain's names left unchecked or allowed two names, and the feature left unlisted or its mismatch admitted.

## Amendment 2 (2026-12) — a Linux walk names its ACLs' accounts

Step 2 of [Building it](#building-it) is built, tests first: 23 compile errors in four projects, then eleven of fourteen new tests failing, the three that passed being the guards that nothing changes below format 11 or where nobody is named.

- **Which numbers.** `MetadataRules.NumberedAccountsOf` lists the uids an entry's access or default ACL gives by named-user entries and the gids it gives by named-group entries, sorted and each once. An ACL that does not parse names nobody.
- **Named as the machine names them now.** A source names a number (`IFileSystemSource.NameAccount`, which every source answers, so a wrapper cannot drop it by forgetting): `LocalFileSystemSource` by `getpwuid` and `getgrgid`, asked afresh each time rather than kept for the life of the process, as an owner's name is. A walk asks once for each number it meets and keeps the answer to its end, so a snapshot gives a number one name, and an account renamed since the last walk is named as it is now wherever a walk reads its folder. A name that is empty, not UTF-8 or longer than 512 bytes is left out, and so is a number the machine does not name.
- **Each manifest its own.** At format 11 a folder's tree names its non-folder entries' accounts, and the head the folder's own; a chain's manifests each name those of the entries they hold, counted toward their budget, the head's toward its own. Below format 11 nothing is asked and nothing changes, byte for byte.
- **A tree's reuse sees the names.** A folder whose tree differs from the one before only by its access time keeps that time ([ADR-0099](0099-a-folder-that-was-only-read-keeps-its-tree.md)); one that differs by its names is a new tree. So the first format-11 backup after an upgrade writes a new tree for each folder that names someone, and restates no file. The check had judged a chain at the default budget rather than the one the walk uses; it judges at the walk's now.
- **A file's version is untouched.** Its names are not in its metadata, so an unchanged file's version is reused.
- **A file kept from before.** Where a walk keeps a file's earlier version without reading it, as it does an online-only file it could not fetch ([ADR-0185](0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md) Amendment 3), its folder names the accounts of the access list the file has now. No Linux file is kept so.

Ten mutants were tried against these tests. Nine were killed: names asked below format 11, the folder's own not named, a continuation or the head naming nothing, the folder's own names not counted toward the head's budget, a tree's reuse judged without names, an unchanged or a captured file not named, and groups not named. The tenth, an ACL naming no account read for its entries anyway, is equivalent: such an ACL has no named entry to read. The head's budget was caught only once `AFoldersOwnNames_CountTowardItsHeadsBudget` was added.

## Amendment 3 (2026-12) — the service's restore translates a Linux ACL

Step 3 of [Building it](#building-it) is built, tests first: the new suites failed to compile against the missing names and facts.

- **The rule.** On Linux, an ACL that names accounts by number is written as captured where this installation captured the snapshot, as before. Elsewhere it is translated by its folder's names and written, or held back, and the plan and the receipt say why:
  - its folder names nobody, a tree written before format 11 among them, or it does not parse: "names accounts by number, and this installation did not capture the snapshot", as before;
  - a number its folder does not name: "names account 54321 and group 54322 by number, which its folder does not name";
  - a name this machine does not have: "names account alice, which this machine does not have";
  - two names, or two numbers, landing on one account here: "names account alice and account bob, which are one account on this machine";
  - a folder whose names will not read, or give one account two names: "names accounts by number, and its folder's names for them could not be used", and why.

  The group then keeps no more than the list gave it, as [ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md) §6 has it, only where the list is held back.
- **The translation.** Each named entry's number becomes the number its name has here, by `getpwnam_r` and `getgrnam_r`, and the entries are put back in the order Linux's tools keep: by kind, as the kernel requires, and within a kind by number. §3 said "the order Linux requires"; the kernel enforces only the kinds' order.
- **Where the names come from.** Each item of a plan records the folder that holds it, found in the catalogue, or its own tree for a folder. A folder's names are read from its whole chain, its continuations too, once.
- **The plan and the run each read them.** §4 said the plan keeps a folder's names for the run. It cannot: the service plans and runs a restore as two requests, and the run plans again without reading what the plan read. So the run reads each folder's chain once as well, the first time one of its entries needs translating, and judges it by the same rule. The two decisions can differ only if the machine's accounts change between them, as an owner's can.
- **What the plan says.** Today's line for an ACL held back with no names stands. Four lines are new, one for each other reason, each counting the lists by kind of entry and naming the accounts: `acl-unnamed-accounts`, `acl-unknown-accounts`, `acl-shared-accounts` and `acl-names-unread`. A translated list says nothing. A special file's list is translated by the run as a file's is, and the plan, which judges no special file's metadata, says nothing of it.
- **What the receipt says.** A list held back is named not applied, with its reason, as before. A translated one is applied and names nothing.
- **What reads no names yet.** The recovery tool and `restore-file` hold a numbered ACL back on a machine that did not capture it, as before. That is step 5.

  > **Built 2026-12 ([Amendment 5](#amendment-5-2026-12--the-recovery-tool-and-restore-file-translate-a-linux-acl)).** Both now translate by this rule, and `restore-file` says why in these words.

Nine mutants were tried. Each was killed: entries not put back in order, two names on one account admitted, a name the machine lacks kept as captured, a number its folder does not name dropped, permissions not kept, a list translated on the capturing installation, names read there, the plan's line for an unknown account dropped, and a list given no names written as captured, which only `Cli.Tests`' restore of one file catches. The agent's own four, a chain read from its head alone, the per-folder reading not kept, the run given no names, and a folder's own list named by its parent, were killed too.

## Amendment 4 (2026-12) — format 11 is what this build creates

Step 4 of [Building it](#building-it) is built, tests first: seven tests failed against a build that still created format 10. Five pinned the default, in `Domain.Tests`, `Repository.Tests` and `Hosts.Tests`, and one that an upgrade lands on 11; the seventh, the fixture's, found it absent, generated it and failed, as every committed fixture's first run has.

- **The default.** `FormatLimits.FormatVersion` is 11, equal again to `FormatLimits.LatestFormatVersion`. A repository the command line or the service creates is format 11, and its descriptor lists `account-names` after format 10's features. Format 10 stays creatable on request, and its descriptor lists no `account-names`. The command line's `--format-version` help names 11 as the default and 10 as the format that names nobody.
- **The upgrade.** The service's upgrade verb moves a set to 11. A set at 10 is now offered it by the notice a set below the default raises, and the record it writes is format 11's. `FormatUpgradeTests.AnUpgrade_MovesAFormatTenSetToFormatEleven` pins that by the literal version, since every other upgrade test follows the constant.
- **What a person gets.** A set created now, or upgraded, names in each folder's tree the Linux accounts and groups its files' ACLs grant by number, where the machine names them, and the service's restore on another installation translates such an ACL by those names ([Amendment 3](#amendment-3-2026-12--the-services-restore-translates-a-linux-acl)) rather than holding it back. A folder whose ACLs name nobody, or only numbers the machine does not name, writes the tree it wrote at 10.
- **The fixture.** `fixture-repository-v11` is format 10's repository written at 11, its records padded and its blobs stamped 9. Its file carries an access ACL granting uid 1001 and gid 1002, and the root tree's key 6 names them `fixture-user` and `fixture-group`. Its descriptor is one byte longer than format 10's, for the feature, and its metadata blob 97 bytes longer, for the ACL and the names; nothing else changes size. `FixtureRepositoryV11Tests` reads it: the descriptor's features in order; every blob stamped 9 and every record padded but a full segment; the root tree naming exactly the two, in key 6's order, read through the real reader; the file's ACL granting exactly those numbers, and no entry granting one the tree does not name; the names, read through `TreeChain.AccountNamesOf` into the `FolderAccountNames` the service's restore uses, translating the ACL into one granting 2001 and 2002 where those are the names' numbers on the target; and every file restoring byte for byte. The shared builder writes the ACL and the names only at 11, so the fixtures of formats 2 to 10 are generated as they were.
- **Nothing else moved.** Every suite passed at the new default with no expectation changed but those that pinned it. The tests that hold an ACL back on an installation that did not capture it grant uid 54321, which no machine the suites run on names, so at 11 their folders name nobody and the ACL is held back by the no-names path they were written for. The tests that capture names or translate them set their format. A tree, a tree's reuse and a catalogue's size are what they were wherever no ACL names an account the machine names. Checked once by hand, not kept as a test: a backup through the command line at the default, of a file whose ACL grants uid 1 and gid 2, wrote a tree naming `daemon` and `bin`, and `restore-file` on another installation still held the ACL back, since it reads no names until step 5.

  > **2026-12 ([Amendment 5](#amendment-5-2026-12--the-recovery-tool-and-restore-file-translate-a-linux-acl)).** It now gives such an ACL back, translated by its folder's names, as `Cli.Tests/RestoreFileAclTranslationTests` holds it to.

- **Format 10's fixture test** gained two assertions: no entry of `fixture-repository-v10` carries an access list, and its tree names nobody. The builder now writes both at 11 only, and without them a builder that wrote them at 10 too would have regenerated a format-10 fixture its test still passed.

Five mutants were tried, and each was killed. The default left at 10 failed `FormatVersionsTests`, `RepositoryLifecycleTests` twice, `CreatedFormatTests` twice and the upgrade's test. The upgrade verb moving a set to 10 failed the upgrade's test, whose set at 10 got an error rather than an upgrade, and the two upgrade tests that look for the record of the format this build creates. The builder's feature dropped never generated a fixture: the descriptor's codec refuses to write a format-11 descriptor without it. The builder's names dropped at 11 failed both fixture tests against the bytes it generated. The builder's ACL and names written at 10 too failed format 10's fixture test against the bytes it generated, and survived it before the two assertions above were added.

## Amendment 5 (2026-12) — the recovery tool and `restore-file` translate a Linux ACL

Step 5 of [Building it](#building-it) is built, tests first: six of the eleven new tests failed against a build whose recovery tool and `restore-file` read no names, three of each. The five that passed are those that hold an ACL back or write it as captured, as both did before.

- **The rule is Amendment 3's.** Each gives the names it has read to the writer the service's restore uses, which translates by `PosixAclTranslation`. So the translation, the order the entries are put back in, and each reason one is held back are the service's, in its words. Where an ACL is held back, the group keeps no more than the list gave it ([ADR-0087](0087-a-restore-writes-back-the-extended-attributes-it-may.md) §6), as there.
- **Who captured it is judged as before.** `restore-file`, given a snapshot, compares the device the snapshot names with this installation's own ([ADR-0154](0154-the-single-file-restore-knows-who-captured-the-snapshot-it-names.md)). Where they agree it writes an ACL as captured, whatever the folder names. The recovery tool has no installation and claims to have captured nothing ([ADR-0150](0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md) §1). So it translates every such ACL, on the machine that captured it too. There each name resolves to the number it named, so an ACL the tool held back before now comes back. An account renamed since the walk is still held back there.
- **Where the names come from.** Neither reads a tree it would not read anyway.
  - The recovery tool walks a folder's chain a manifest at a time. It takes an entry's names from the manifest it found the entry in, and a folder's own from the chain's head, as [06 §5.1](../../specifications/repository-format/06-manifests.md#51-account-names) has a reader do. It holds a chain to none of §9's whole-chain rules, so it does not find a chain that gives an account two names. Each entry is still translated by its own manifest's names.
  - `restore-file` restores the first file of a snapshot's root tree, which is the head's, and takes the head's names. Given a manifest alone it names no folder and has no names, so it holds the ACL back as before.
- **What each says.** `restore-file`'s line naming what did not land carries the writer's words, the receipt's. A tree that names nobody, a format-10 one among them, and a manifest named alone keep today's words: "names accounts by number, and this installation did not capture the snapshot". A translated ACL is applied and named nowhere. The recovery tool counts and names, for each attribute, the items that did not get it back ([ADR-0150](0150-the-recovery-tool-writes-back-metadata-by-the-executors-rule.md) §3 and Amendment 1). An ACL it holds back is counted and named under extended_attributes, and the group bits it took under posix_mode, as before.
- **The tests.** One machine both backs up and restores, so each test's tree names the ACL's numbers, 54321 to 54324, which no machine names, as two accounts and two groups this machine has, read from its account and group files when the test runs (`PosixAccount.NamedUsers` and `NamedGroups`). The higher-numbered account is the one granted writing and the lower the one granted reading, and the groups likewise, so a translation changes every number and reverses each pair's order. `restore-file`'s backups run through the command line, its source naming those numbers as the other machine would have.
- **What this does not do.** The recovery tool says why for no attribute, and this record does not start it. ADR-0150 rejected a line per item for metadata, and a reason per attribute would be a decision of its own. No Windows walk names a SID, and no restore translates a descriptor. Those are steps 6 and 7.

  > **2026-12 ([Amendment 6](#amendment-6-2026-12--a-windows-walk-names-its-descriptors-accounts)).** A Windows walk names its descriptors' SIDs now. No restore translates a descriptor yet; that is step 7.

Ten mutants were tried: seven of the tools, and three of the shared translation run against each tool's tests. Of the tools' seven, each was killed: `restore-file` given no names, given none from its tree, or translating on the capturing installation; the recovery tool giving a file no names, giving a folder's own none, naming a chain by its head alone, or claiming to have captured the snapshot. Of the shared three, a name the machine lacks kept as captured and the entries not put back in order were killed by both tools' tests. The reason replaced by today's words was killed by `restore-file`'s and survived the recovery tool's, which print no reason.

## Amendment 6 (2026-12) — a Windows walk names its descriptors' accounts

Step 6 of [Building it](#building-it) is built, tests first: 27 compile errors in five projects against the missing parser, the source's second naming call and the Windows naming. Against a walk that then asked for no SID, five of the seven new walk tests failed. The two that passed are the guards that nothing is named at format 10, nor where a descriptor names only built-in SIDs or does not read.

- **Which SIDs.** `WindowsSecurityDescriptor.NameableSidsOf`, which `MetadataRules.NameableSidsOf` asks for an entry, lists the SIDs a descriptor names as its owner, its group, or in an entry of its DACL or its audit list, where the SID is of the form S-1-5-21 (`AccountName.IsNameableSid`, the rule key 6 holds a SID to at read and at write), in binary form, each once, sorted by their raw bytes. It reads a descriptor as ADR-0176's restore does, through every kind of entry that reader finds an account in, its object and callback forms among them. A descriptor that does not read, one holding an entry of a kind whose account the reader cannot find among them, names nobody, as a Linux ACL that does not parse names nobody: a restore writes no part of it back, whatever its accounts are called.
- **Named as the machine names them now.** A source names a SID by a second `IFileSystemSource.NameAccount`, which every source answers as it answers the first, so a wrapper cannot drop it by forgetting. On Windows `LocalFileSystemSource` asks `LookupAccountSidW` afresh each time. A user or a computer is an account, and a group, an alias or a well-known group a group. A deleted account, a domain, a label, a logon session and a SID the machine does not resolve are not named, and neither is a SID not of the form S-1-5-21, whatever the machine calls it. Elsewhere no source names a SID.
- **The machine's own.** A SID is the machine's own where its domain part, the SID less its last sub-authority, is the account domain the machine's local security authority reports (`PolicyAccountDomainInformation`). It is named by its name alone, and any other as `DOMAIN\name`, from the domain the lookup names; one of a domain the lookup gives no name is not named. That is §2's rule as it reads. It compares SIDs, not names, and needs no account the walk runs as: the service runs as LocalSystem, whose SID has no domain part. On a domain controller the account domain is the domain's, so a domain account is named there as the machine's own, by its name alone. Where the account domain cannot be read, no SID is named, since the two sorts cannot be told apart.
- **The walk.** Step 2's path. At format 11 an entry's descriptor adds its SIDs' names to those of the manifest of its folder's chain that holds it, and a folder's own to the head, each counted toward its manifest's budget. A walk asks once for each SID it meets and keeps the answer to its end, so a snapshot gives a SID one name. A name that is empty, longer than 512 bytes in UTF-8, or with no UTF-8 form, as one holding half a surrogate pair has none, is left out. That last check holds for a number's name too, which a Linux source already gives as UTF-8. Below format 11 nothing is asked and nothing changes.
- **What it changes.** A file's version is untouched, since its folder's names are not in its metadata. On Windows nearly every folder names someone, because a file's descriptor names its owner, so the first walk by this build of a set at format 11 writes a new tree for nearly every folder, as an upgrade does at step 2, and restates no file.
- **What this does not do.** No restore reads the names. A descriptor naming an account the target does not know is held back as [ADR-0176](0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md) §2 has it. That is step 7.
- **Where it was verified.** The parser, the walk through a scripted source, and how what the machine says becomes key 6's kind and name are tested on every platform. The lookups run only on Windows, and were written where none could run: `Filesystem.Tests/WindowsAccountNamingTests`' two Windows tests, which name the account running them, as Windows names it, and name no built-in SID, and `Repository.Tests/LocalTreeAccountNamesCaptureTests`' two, a real file's descriptor named in its folder's tree at format 11 and not at 10. Until Windows CI runs them they are unverified.

Twenty mutants were tried, and each was killed. Of the parser, by its own tests: the owner, the group, the DACL or the audit list not read, each in turn; built-in SIDs kept; one SID kept twice; the SIDs reversed; a descriptor that does not read naming what was read before it failed; and any authority with a first sub-authority of 21 taken for S-1-5-21. Of the walk, by the tests through the scripted source: no SID asked at format 11, SIDs asked below it, a folder's own descriptor not named in its head, a name key 6 cannot hold kept, and a SID asked afresh for each entry. Of the naming, by its tests on every platform: every SID the machine's own where the machine has an account domain, the domain part's sub-authorities left uncompared, a computer not an account, an alias not a group, and a domain's account named with no domain. The paced source naming no SID was killed by its forwarding test. Five more could be caught only on Windows, and were not tried: a built-in SID looked up and named, which only `WindowsAccountNamingTests`' built-in test catches; the local source naming nothing on Windows; the account domain's SID read from the wrong place; the lookup's lengths misread; and the account domain unread, which names nothing.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (specified only) | Q35 answered as (b). Nothing built yet. |
| 2026-12 | Accepted | [Amendment 1](#amendment-1-2026-12--the-wire-is-built): the wire is built. Format 11 is read and written and not yet created; tree key 6 is read and written and held to its rules; a chain gives an account one name; feature 0x000B. `Domain/FormatVersions`; `Domain/FormatLimits`; `Domain/AccountName`; `Repository.Format/Manifests/TreeManifest`; `Repository.Format/Descriptor/RepositoryDescriptorCodec`; `Repository/RepositoryLifecycle`; `Repository.Tests/TreeAccountNamesTests`; `Repository.Tests/RepositoryDescriptorCodecTests`; `Repository.Tests/RepositoryLifecycleTests`; `Domain.Tests/FormatVersionsTests`; `Hosts.Tests/CreatedFormatTests` |
| 2026-12 | Accepted | [Amendment 2](#amendment-2-2026-12--a-linux-walk-names-its-acls-accounts): a Linux walk names its ACLs' accounts at format 11, each manifest of a chain its own entries', the head the folder's own, as the machine names them at the walk; a tree's reuse sees the names. `Domain/MetadataRules`; `Filesystem/ScanModel`; `Filesystem.Local/LocalFileSystemSource`; `Agent/PacedFileSystemSource`; `Repository/SnapshotPublication`; `Repository.Tests/TreeAccountNamesCaptureTests`; `Repository.Tests/LocalTreeAccountNamesCaptureTests`; `Domain.Tests/AclNumberedAccountsTests`; `Filesystem.Tests/LocalAccountNamingTests` |
| 2026-12 | Accepted | [Amendment 3](#amendment-3-2026-12--the-services-restore-translates-a-linux-acl): the service's restore translates a Linux ACL by its folder's names where it would hold it back, and says in the plan and the receipt why it holds one back; the plan and the run each read a folder's chain once. `Domain/PosixAclTranslation`; `Domain/FolderAccountNames`; `Domain/MetadataRules`; `Domain/MetadataWriter`; `Restore/RestoreAccountNames`; `Restore/RestorePlan`; `Restore/RestoreBlobSet`; `Restore/RestoreMetadata`; `Restore/RestoreExecutor`; `Domain.Tests/AclTranslationTests`; `Repository.Tests/RestoreAclTranslationTests` |
| 2026-12 | Accepted | [Amendment 4](#amendment-4-2026-12--format-11-is-what-this-build-creates): format 11 is what this build creates and what the service's upgrade verb moves a set to; the committed fixture-repository-v11 holds a folder whose tree names the account and the group its file's ACL grants. `Domain/FormatLimits`; `Cli/CliApplication`; `Repository.ConformanceTests/FixtureRepositoryV11Tests`; `Repository.ConformanceTests/FixtureRepositoryBuilder`; `Hosts.Tests/CreatedFormatTests`; `Hosts.Tests/FormatUpgradeTests`; `Repository.Tests/RepositoryLifecycleTests`; `Domain.Tests/FormatVersionsTests` |
| 2026-12 | Accepted | [Amendment 5](#amendment-5-2026-12--the-recovery-tool-and-restore-file-translate-a-linux-acl): the recovery tool and restore-file translate a Linux ACL that names accounts by number by the names of the tree they find its entry in, through the service's writer and in its words; restore-file writes one as captured where this installation captured the snapshot, and the recovery tool, which claims no capture, translates on every machine. `Recovery/RecoverySession`; `Cli/CliApplication`; `Repository.Tests/RecoveryAclTranslationTests`; `Cli.Tests/RestoreFileAclTranslationTests`; `TestSupport/PosixAccount` |
| 2026-12 | Accepted | [Amendment 6](#amendment-6-2026-12--a-windows-walk-names-its-descriptors-accounts): a Windows walk at format 11 names, in each folder's tree, the S-1-5-21 SIDs its entries' descriptors name as owner, group, or in an access or audit entry, as the machine names them at the walk, the machine's own by its account domain and by name alone, a domain's as DOMAIN\name; each manifest of a chain its own entries', the head the folder's own. `Domain/WindowsSecurityDescriptor`; `Domain/MetadataRules`; `Domain/AccountName`; `Filesystem/ScanModel`; `Filesystem.Local/LocalFileSystemSource`; `Filesystem.Local/WindowsAccountNames`; `Agent/PacedFileSystemSource`; `Repository/SnapshotPublication`; `Domain.Tests/DescriptorNameableSidsTests`; `Repository.Tests/TreeAccountNamesCaptureTests`; `Repository.Tests/LocalTreeAccountNamesCaptureTests`; `Filesystem.Tests/WindowsAccountNamingTests`; `TestSupport/WindowsAccount` |
