# 06 — Manifests

**Normative.** Derived from [`02-repository-format.md` §6](../../docs/architecture/02-repository-format.md#6-manifests) and [ADR-0007](../../docs/adr/0007-logical-object-identifiers-in-manifests.md).

---

## 1 What manifests are

Manifests are the metadata graph: what files exist, what versions they have, what segments they are made of, and what a snapshot contained.

They are CBOR objects ([00 §4](00-conventions.md#4-cbor-encoding)), stored as records in **metadata blobs** (`blob_class = 0x0002`), and addressed by object identifier like any other record. Being packed into blobs does not make them less individually addressable — each is a separate record with its own encryption, its own tag, and its own entry in the footer and index.

Every manifest is immutable. Correction happens by publishing new objects, never by modifying old ones.

## 2 The graph

```text
snapshot manifest
  ├── policy manifest        (effective configuration used for this capture)
  ├── error manifest         (paths that could not be captured)
  └── root tree manifest
        ├── tree manifest    (subdirectory) ─── recursively
        └── file-version manifest
              └── segment references ──▶ object identifiers ──▶ [ index ] ──▶ blob
```

The bracketed step is the important one. A manifest states *what* a file is made of; the index states *where* those parts currently live.

## 3 Segment references

```text
segment_reference = [ logical_offset, logical_length, object_id ]
```

Encoded as a CBOR array of exactly three elements — an array rather than a map, because there are millions of these and the key overhead of a map is not worth paying for three well-known positions.

| Position | Type | Value |
|----------|------|-------|
| 0 | u64 | Byte offset of this segment within the file |
| 1 | u64 | Plaintext length of this segment |
| 2 | bytes[32] | Object identifier of the segment record |

### 3.1 No physical location — and why

A segment reference contains **no blob identifier, no physical offset, and no stored length**. A writer MUST NOT emit them; a reader MUST reject a manifest that contains them.

Blob compaction reclaims space by reading still-live records out of mostly-dead blobs and writing them into new ones, which changes both the blob and the offset of every record it moves. If those values lived in the manifest, the first compaction pass would have to either rewrite objects the format declares immutable, or leave every affected manifest pointing at a blob that no longer exists. The symptom would be unreadable historical snapshots on the first run of routine maintenance.

Keeping manifests purely logical means compaction republishes index entries and touches no manifest, no tree, and no snapshot. → [ADR-0007](../../docs/adr/0007-logical-object-identifiers-in-manifests.md), [C1](../../docs/review/2026-08-architecture-review.md#c1--immutable-manifests-embed-physical-locations-that-compaction-changes)

The cost is one index lookup per segment on the restore path, and a slower path to the first byte when the index has been lost entirely. Both are recorded in [PT-10](../../docs/review/2026-08-fix-pressure-test.md#pt-10--emergency-single-file-restore-regressed-from-one-fetch-to-a-full-scan).

**[Q11](../../docs/open-questions.md#closed) is closed, and not by adding a field here.** A hint inside a manifest would have made the same file version encode differently on two devices, because the manifest's own object identifier is derived from its bytes ([02 §3](02-identifiers.md#3-object-identifier)) — and that identity across devices is what makes cross-device deduplication work. Neither the question nor ADR-0007 recorded that cost. The hint lives in a separate object instead — §10.

### 3.2 Ordering and coverage

Segment references MUST be ordered by ascending `logical_offset`, MUST NOT overlap, and together with sparse extents MUST cover `[0, logical_length)` exactly. A reader MUST verify this and reject a manifest that fails.

Maximum references per manifest: 1 048 576. A file needing more requires a larger segment size.

> **2026-11 ([ADR-0202](../../docs/adr/0202-format-8-a-large-files-references-are-written-in-runs.md)).** From format 8 a file with more than 262 144 references and holes together is described in reference runs (§4.4), each holding at most that many, and its manifest lists them rather than holding its references. The limit above is then one a manifest without runs holds, and the 16 MiB a manifest may be (00 §8) reaches it first.

## 4 File-version manifest

Object type `0x02`.

| Key | Type | Value |
|-----|------|-------|
| 1 | u16 | `entry_kind` — 1 file, 2 symlink, 3 directory-placeholder, 4 special |
| 2 | bytes | `name` — the entry name as the source filesystem reported it, raw bytes |
| 3 | u8 | `name_normalisation` — 0 unknown, 1 NFC, 2 NFD |
| 4 | u64 | `logical_length` |
| 5 | array | `segment_references` (§3) |
| 6 | array | `sparse_extents` — array of `[offset, length]` pairs |
| 7 | bytes[32] | `whole_file_hash` |
| 8 | u16 | `segmentation_profile` |
| 9 | bytes[32] | `parent_version` — object id of the previous version, absent if none |
| 10 | map | `metadata` (§4.1) |
| 11 | bytes | `link_target` — for symlinks, raw bytes |
| 12 | bytes[16] | `hardlink_group` — present when the file is one of several links to one inode |
| 13 | array | `capture_diagnostics` — array of text, present only when non-empty |
| 14 | u8 | `link_form` — 1 the link is a mount point, as a Windows junction is; absent for a symbolic link. Format 6 and later |
| 15 | array | `reference_runs` — the object identifiers of the file's reference runs (§4.4), in file order, each `bytes[32]`; absent unless the file needs them. Format 8 and later |

### 4.1 Metadata map

| Key | Type | Value |
|-----|------|-------|
| 1 | u64 | `modified_at` |
| 2 | u64 | `created_at` |
| 3 | u64 | `accessed_at` |
| 4 | u32 | `posix_mode` |
| 5 | text | `owner_name` |
| 6 | text | `group_name` |
| 7 | bytes | `windows_security_descriptor` — self-relative binary form |
| 8 | array | `extended_attributes` — array of `[name, value]` byte-string pairs |
| 9 | array | `alternate_streams` — array of `[name, object_id, length]` |
| 10 | u32 | `file_attributes` — platform attribute bits |
| 11 | u32 | `file_flags` — the flags a Linux or macOS file or folder carries beyond its mode: `0x01` immutable, `0x02` append-only, `0x04` no-dump, `0x08` compressed, `0x10` encrypted, `0x20` hidden; absent where none is set. Format 6 and later |

Names rather than numeric IDs for owner and group: a UID means nothing on the machine a file is restored to, whereas a name has a chance of resolving. Where it does not, restore degrades and reports rather than silently assigning ownership to whoever happens to hold that number.

Absent keys mean the source did not provide the value. They do not mean zero.

A reader that makes the names of a `hardlink_group` one file again MUST NOT rely on the group alone. The group keys on the device's identity and the file's, not on a filesystem's (ADR-0026 §1), and a device with several filesystems repeats file identities, so two different files can share one. A name is the same file as another of its group only where the two agree in `whole_file_hash`, `logical_length` and every metadata key but `accessed_at`, which reading one name moves before the other is captured ([ADR-0102](../../docs/adr/0102-a-restore-gives-a-hard-link-group-back-as-one-file.md)).

An empty `windows_security_descriptor` is no descriptor, since a self-relative descriptor is at least twenty bytes. A writer omits key 7 where it read none, and a reader MUST treat an empty value as absent. Repositories written before this rule hold an empty key 7 on every entry captured where no descriptor was read ([ADR-0083 Amendment 1](../../docs/adr/0083-a-restore-says-whether-it-fits-and-what-it-will-not-write-back.md#amendment-1-2026-10--an-empty-security-descriptor-is-no-descriptor)).

Key 7 holds the owner, the group and the DACL, and the audit list (SACL) as well where the capturing account held SeSecurityPrivilege ([ADR-0176 Amendment 3](../../docs/adr/0176-a-restore-writes-back-a-windows-security-descriptor-whose-accounts-the-machine-knows.md#amendment-3-2026-10--an-audit-list-comes-back-where-the-account-holds-the-security-privilege)). A reader MUST NOT take a descriptor without one to mean the entry was audited for no one. An audit list with no entries is none.

> **2026-10 ([ADR-0182](../../docs/adr/0182-capture-reads-a-links-own-security-descriptor-on-windows.md)).** A link's key 7 is the link's own descriptor, read without following it. A writer before this record could have written a link's target's.

> **Erratum (phase 1).** Several shapes in §4 and §4.1 were unassigned
> until the first production writer needed them. Pending a normative edit,
> [ADR-0026](../../docs/adr/0026-phase-1-capture-shapes.md) pins them:
> `hardlink_group` (key 12) = the first 16 bytes of
> HMAC-SHA-256(content_id_key, `"fbp/hardlink/v1"` ‖ device_id ‖
> u64(file_identity)) — deterministic, keyed, equal within one snapshot for
> links to one inode (§Decision 1); `capture_diagnostics` (key 13) uses the
> documented `key: value` vocabulary incl. `captured-inconsistent:`
> (§Decision 2); an alternate stream's `object_id` (§4.1 key 9) names a
> segment record (`0x01`) holding the whole stream, one segment maximum in
> v1 (§Decision 5); special files (`entry_kind` 4) are zero-content file
> versions with `special-kind:`/`device:` diagnostics (§Decision 4).

> **2026-10 ([ADR-0180](../../docs/adr/0180-capture-names-the-file-flags-it-does-not-keep.md)).** Key 13's vocabulary gains `file-flags:`, naming the flags a Linux or macOS file carries that no key keeps (immutable, append-only, no-dump, compressed, encrypted, hidden). It is informational text like the rest, and changes nothing a reader accepts.

> **2026-11 ([ADR-0184](../../docs/adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)).** Format 6 assigns key 14 and §4.1 key 11.
>
> - **`link_form`** is present only on a symlink (`entry_kind` 2) that carries a `link_target`, and only with the value 1. A symbolic link omits it. A reader MUST reject any other value, and the key on any other entry.
> - **`file_flags`** is present only when some flag is set. A reader MUST reject 0, and any bit above `0x20`, which are reserved. The tree manifest's metadata is this map (§5), so key 11 may keep a folder's flags too.
> - **A writer MUST NOT write either key below format 6.** A reader that predates format 6 rejects a manifest carrying either as an unknown key, so a repository such a reader is entitled to read never holds one.
> - The metadata digest an incremental compares covers key 11 as it covers every key, so a file whose flags alone change gets a new version.

> **2026-11 ([ADR-0202](../../docs/adr/0202-format-8-a-large-files-references-are-written-in-runs.md)).** Format 8 assigns key 15.
>
> - **`reference_runs`** is present only on a file (`entry_kind` 1) whose references and holes together number more than 262 144, and then lists at least two runs. Such a manifest's `segment_references` is the empty array and it carries no `sparse_extents`: its runs hold them. A reader MUST reject key 15 on any other entry, with fewer than two runs, or beside references or holes of its own.
> - **A writer MUST NOT write it below format 8.** A reader that predates format 8 rejects a manifest carrying it as an unknown key, so a repository such a reader is entitled to read never holds one.

> **2026-11 ([ADR-0180 Amendment 3](../../docs/adr/0180-capture-names-the-file-flags-it-does-not-keep.md#amendment-3-2026-11--format-6-keeps-the-flags-a-folders-too)).** The product writes key 11 from format 6, for a file and a folder alike. Its metadata digest, which is the product's and no part of the format, counts the flags key 11 keeps as it counts those key 13's `file-flags:` names, so either form digests alike.

### 4.2 The whole-file hash

`whole_file_hash` is computed over the **reconstructed plaintext file**, including materialised sparse extents as zeroes, using the repository's content-hash profile.

It is verified after reassembly during restore. Per-segment verification already proves each part is authentic and truthfully identified; the whole-file hash proves they were *assembled correctly* — right order, no gaps, no duplication. The two check different things and both are required. → FR-RST-002

### 4.3 What `name` must contain

`name` is the entry name **as the source filesystem reported it**, and this section says what that means on each host so that "raw bytes" is a rule an implementer can follow rather than an aspiration.

**POSIX.** A filename is a byte sequence containing neither NUL nor `/`. It carries no encoding guarantee. A conforming implementation MUST obtain it from the directory-reading syscall (`readdir` and its relatives) and store those bytes unchanged. It MUST NOT obtain the name through a host string type that decodes it, because that decoding is lossy for any name that is not valid UTF-8, and re-encoding the decoded string produces different bytes from the ones on disk.

**Windows.** A filename is a UTF-16 code-unit sequence. The repository encoding is **UTF-8 of that sequence**. A name containing an unpaired surrogate has no UTF-8 encoding; a conforming implementation MUST refuse such an entry with error-manifest reason 8 rather than substituting a replacement character. Substitution would store a name that is not the file's name, under a format field that promises it is.

**Both.** Where the host cannot hand the implementation the true bytes, the entry MUST be recorded in the error manifest with reason 8. It MUST NOT be captured under a substituted name.

That last rule exists because the failure it prevents is silent. An entry stored under a replacement-character name looks captured, appears in listings, and restores as a file the user did not have — and where the substitution also breaks the implementation's ability to open the source, the content behind that plausible-looking entry was never read at all.

> **Implementation status (2026-08).** Both rules are enforced. Names come from `readdir` on POSIX, and a name that does not survive conversion in **either** direction is refused with reason 8 — which is what catches the Windows case, since an unpaired surrogate is already substituted by the time bytes exist and a bytes-only check cannot see it. Two different lone surrogates encode to the same replacement bytes, so the substitution also collapsed distinct filenames into one.
>
> What is **not** yet built is capturing a POSIX name that is not valid UTF-8 rather than refusing it. The byte-native open path this used to wait on now exists — the walk opens children by name bytes relative to a directory descriptor, so such a file *can* be opened and read. What still blocks it is above the scanner: the pipeline carries a relative path as a host string, through rule matching, the catalogue's path tables, and restore. Storing a lossy string for a name that has none would produce a file the user cannot find and cannot restore under its own name, which is the failure this section exists to prevent, moved one layer up. Closing it means a byte-native relative path end to end, and that is not a scanner change.
>
> **The rendering convention is settled in advance, so nothing gets built against a guess.** Where a host string is genuinely unavoidable — terminal output, the restore receipt's JSON, the catalogue's path key — a byte that is not part of a valid UTF-8 sequence is rendered **percent-encoded**: `%` followed by two uppercase hexadecimal digits, with a literal `%` in an otherwise-decodable name rendered `%25`. It was chosen over the two alternatives on one property each. Surrogate-escaping (lone `U+DC80`–`U+DCFF`, the PEP 383 convention) round-trips inside a host string and then fails at every boundary that writes UTF-8, which moves the loss to the edge instead of removing it. Rendering `U+FFFD` for display only keeps the bytes authoritative but produces a name the user cannot paste back as an argument. Percent-encoding is the only one of the three that is lossless, valid UTF-8, and typeable.
>
> This is a **rendering** rule and nothing more. `name` in this format stays raw bytes; no percent-encoded form is ever stored in a manifest, and an implementation that encodes into the field rather than out of it has stored a name the file does not have.

### 4.4 Reference runs

Object type `0x12`. Format 8 and later ([ADR-0202](../../docs/adr/0202-format-8-a-large-files-references-are-written-in-runs.md)).

A reference run holds one contiguous stretch of one file's segment references and holes, for a file whose manifest lists it in key 15.

| Key | Type | Value |
|-----|------|-------|
| 1 | u64 | `start` — the offset in the file where the stretch begins |
| 2 | u64 | `length` — how much of the file the stretch covers |
| 3 | array | `segment_references` (§3), offsets in the file |
| 4 | array | `sparse_extents` — array of `[offset, length]` pairs, offsets in the file; absent when there are none |

- A run's references and holes, in ascending order, MUST cover `[start, start + length)` exactly, as a manifest's cover its file (§3.2). A run MUST hold at least one piece and at most **262 144**, references and holes together. A reader MUST reject a run that fails either, and one carrying an unknown key.
- A file's runs, in the order its manifest lists them, MUST start at 0, each where the one before it ends, and the last MUST end at the file's `logical_length`. Each run but the last MUST hold exactly 262 144 pieces, so that the same file is described by the same objects on every device. A reader MUST read every run before it treats the version as read, and MUST treat a missing run, or runs that fail any of this, as a damage finding.
- A run is not a file version, and nothing but a file version manifest names one. What a version's content is includes its runs: what a restore reads, what the collector keeps reachable, and what damage is traced back to the version through.

## 5 Tree manifest

Object type `0x03`.

| Key | Type | Value |
|-----|------|-------|
| 1 | array | `entries` — array of `[name, object_id, entry_kind]` |
| 2 | map | `metadata` — as §4.1, for the directory itself |
| 3 | bytes | `name` |
| 4 | u8 | `name_normalisation` |
| 5 | bytes[32] | `continuation` — object identifier of the next tree manifest in a sharded chain (§9). Absent on the last manifest of a chain and on any unsharded tree. |
| 6 | array | `account_names` — the accounts and groups that the access lists this manifest covers name by number, each as `[kind, id, name]` (§5.1). Format 11 and later. Absent where it would name none. |

Entries MUST be sorted by the **raw bytes** of `name`, ascending. Byte order rather than a collation order, because collation is locale-dependent and would make the encoding non-deterministic across machines — which would break object identifiers ([00 §4](00-conventions.md#4-cbor-encoding)).

A tree MUST NOT contain two entries with the same `name` bytes. It MAY contain entries differing only by case or Unicode normalisation — that is a legitimate state on a case-sensitive source, and it becomes a restore-plan conflict rather than a capture error. → [`06-filesystem-capture.md` §2](../../docs/architecture/06-filesystem-capture.md#2-path-handling)

> **Erratum (phase 1).** The relationship between a tree entry and a child
> directory was unstated. Pending a normative edit,
> [ADR-0026](../../docs/adr/0026-phase-1-capture-shapes.md) §Decision 6
> pins it: a subdirectory entry carries `entry_kind` 3 and its `object_id`
> names the child directory's **tree manifest** (`0x03`) — the first
> manifest of the chain when sharded; resolution to any other object type
> is a damage finding. An empty directory is a tree manifest with zero
> entries.

A writer capturing **several source folders into one snapshot** MAY publish
a root tree whose `metadata` is empty and whose `name_normalisation` is
*unknown*, with one subdirectory entry per source folder named by a plain
label component and carrying that folder's real metadata — nothing in this
shape is new normative surface; every constraint above (raw-byte entry
order, unique names, `entry_kind` 3 resolution) applies unchanged, and a
reader needs no knowledge of how the walk was rooted. When it does, the
snapshot's single `source_filesystem` map (§6 key 12) records the
**conservative intersection** of the folders' filesystems: case-insensitive
if any is, capabilities only all can honour, the minimum of each limit.
→ [ADR-0040](../../docs/adr/0040-multi-root-backup-sets.md)

A writer MAY state, for a directory whose tree would be identical to one an
earlier snapshot published but for `accessed_at`, the earlier `accessed_at`,
so that the tree is the earlier object — a directory's access time moves
when the writer itself reads it, and it is not evidence that the directory
changed. A directory's `accessed_at` is therefore its access time when a tree
with these contents was first captured, as a reused file version's is, and
not necessarily its access time when the referencing snapshot was taken.
→ [ADR-0099](../../docs/adr/0099-a-folder-that-was-only-read-keeps-its-tree.md)

### 5.1 Account names

A file's owner and group are kept by name (§4.1 keys 5 and 6). Its access list is kept as the platform stores it, and that names accounts by number: a Linux POSIX ACL (§4.1 key 8) by uid and gid, a Windows security descriptor (§4.1 key 7) by SID. From format 11 a tree manifest's key 6 says what those numbers named on the machine that captured them, so that a reader on another machine can find the same accounts there ([ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)).

| Kind | Names | `id` | `name` |
|------|-------|------|--------|
| 1 | A Linux account | uid, `u32` | the account's name |
| 2 | A Linux group | gid, `u32` | the group's name |
| 3 | A Windows account of the capturing machine | SID, in binary form | the account's name alone |
| 4 | A Windows group of the capturing machine | SID | the group's name alone |
| 5 | A Windows account of a domain | SID | `DOMAIN\name` |
| 6 | A Windows group of a domain | SID | `DOMAIN\name` |

`id` is an unsigned integer for kinds 1 and 2 and a byte string for kinds 3 to 6. `name` is a text string of 1 to 512 bytes.

**What a manifest covers.** The access lists of each of its entries that is not a folder (`entry_kind` 1, 2 or 4), which that entry's own manifest carries, and, on the first manifest of a chain, the folder's own `metadata` (key 2). A sub-folder's are its own tree's. Each manifest of a sharded chain covers its own entries (§9).

A writer:

- MUST NOT write key 6 below format 11. A reader that predates format 11 refuses a tree carrying it as an unknown key.
- names a uid that a covered ACL's named-user entries give, and a gid that its named-group entries give, in an entry's access ACL or a folder's default ACL, the folder's own access ACL among them, where the capturing machine resolves it to a name. It leaves out a number it cannot name, and a name that is not UTF-8.
- names a SID that a covered descriptor names as its owner, its group, or in an access or audit entry, where the SID's identifier authority is 5 and its first sub-authority 21 (`S-1-5-21-…`) and the capturing machine resolves it to an account or a group. Kinds 3 and 4 are SIDs of the capturing machine's own account domain, whose domain part, the SID less its last sub-authority, is that domain's SID, and 5 and 6 a domain's. Every other SID means the same on every machine, and is not named. It leaves out a SID it cannot name, and a name that has no UTF-8 form.
- omits key 6 where it would name nothing.

A reader:

- MUST refuse an empty array, an entry of other than three elements, an unassigned kind, an `id` of the wrong type, a `u32` `id` out of range, and a name that is empty or longer than 512 bytes.
- MUST refuse entries that are not strictly ascending by kind, then by `id`: a number by its value, a SID by its raw bytes. So each `(kind, id)` appears at most once.
- MUST refuse a SID that does not read as one (revision 1, from 1 to 15 sub-authorities, and a length of 8 bytes plus 4 for each), or whose identifier authority is not 5 or whose first sub-authority is not 21.
- MUST NOT take a name as evidence of anything but what the capturing machine called a number. A name is attribution by claim, as `owner_name` is.

A reader translating an access list on another machine uses the names of the manifest of the chain that holds the entry, or the first manifest's for the folder itself. It MAY take a number's name from any manifest of the chain (§9).

## 6 Snapshot manifest

Object type `0x04`. Unlike other manifests, a snapshot is stored **both** as a metadata record and as a standalone object at `/snapshots/<device-id>/<backup-set-id>/<snapshot-id>`, so a reader can enumerate snapshots from a bounded prefix without an index.

> **Erratum (phase 0).** The standalone copy has no blob envelope, so this specification gives it no encryption inputs. Pending a normative edit, it is sealed under the `FBPKSREC` standalone record framing of [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 1, keeping object type `0x04` and the same manifest bytes — so its object identifier is identical to the in-blob record's.

| Key | Type | Value |
|-----|------|-------|
| 1 | bytes[16] | `snapshot_id` |
| 2 | bytes[16] | `device_id` |
| 3 | bytes[16] | `backup_set_id` |
| 4 | u64 | `capture_started_at` |
| 5 | u64 | `capture_completed_at` |
| 6 | bytes[32] | `root_tree` |
| 7 | array | `parent_snapshots` — array of bytes[16] |
| 8 | bytes[32] | `policy_manifest` |
| 9 | bytes[32] | `error_manifest` — absent when nothing failed |
| 10 | u8 | `consistency_method` — 1 live, 2 VSS, 3 filesystem snapshot, 4 application-quiesced |
| 11 | u8 | `capture_status` — 1 complete, 2 partial, 3 aborted |
| 12 | map | `source_filesystem` — capabilities and case sensitivity observed |
| 13 | u64 | `publication_generation` |
| 14 | i64 | `observed_clock_skew_ms` — absent if no reference was available |
| 15 | text | `client_version` |
| 16 | array | `tags` |
| 17 | bytes[64] | `signature` — over the canonical encoding of keys 1–16 |

`consistency_method` is recorded and surfaced because "best-effort live capture" and "application-consistent" are materially different promises, and a user restoring a database needs to know which one they have.

> **2026-12 ([ADR-0072 Amendment 1](../../docs/adr/0072-snapshot-based-capture.md#amendment-1-2026-12--accepted-and-the-engine-reads-a-root-through-a-volume-snapshot)).** A writer that reads a snapshot's source folders by different methods — some through a volume snapshot, some live — records one value in key 10, as it records one `source_filesystem` (§5). It MUST NOT record a method stronger than any folder was read by: one folder read live makes the snapshot 1. Values 2 and 3 are not ranked against each other. This implementation records the least value its folders got, which is that floor because 2 and 3 never meet on one machine: a shadow copy is Windows's only mechanism, and a filesystem snapshot every other platform's. The policy manifest's roots (§7 key 10) name each folder where it is declared, never the path a volume snapshot made it readable at. Nothing in the format changes.

> **Erratum (phase 4).** Key 14's sign and its reference were unstated.
> Pending a normative edit, [ADR-0077](../../docs/adr/0077-observed-clock-skew.md)
> pins them. `observed_clock_skew_ms` is the reference clock minus the
> writer's, in milliseconds, so a positive value means the writer's clock
> was behind. The reference is a paired peer's clock, read from the
> `issued_at` of a replication receipt the writer verified
> ([peer-protocol 03 §3.5](../peer-protocol/03-replication.md#35-the-replication-receipt)),
> against the writer's own clock either side of that exchange. A reading
> predates the capture it is recorded in, by up to a day in this
> implementation, because a manifest is signed before its own run meets a
> peer. Like every timestamp in this format it is a diagnostic (00 §7):
> nothing in the format depends on it, and a reader MUST NOT correct another
> timestamp by it. Absent means the writer had no reading. It never means
> zero, which is a clock in step.

### 6.1 Signature

Ed25519 over the deterministic CBOR encoding of the map containing keys 1–16, using the signing key for the generation recorded in `publication_generation` ([03 §4](03-keys.md#4-derived-keys)). A reader MUST verify it against the **repository signing public key for that generation** — derived from the signing root, so any holder of the write credential computes it itself and no key distribution is required — and MUST report a failure as a **security finding** rather than a corruption finding: a bad signature means substitution or forgery, not a bad disk.

A signature is **repository-scoped**: it proves the snapshot was produced by a holder of the repository's signing key at that generation, and no more. It does not attribute the snapshot to a particular device — `device_id` and `writer_id` fields are attribution **by claim**. Per-device signing keys are a considered and deferred extension. → [ADR-0020](../../docs/adr/0020-ed25519-signing-key-semantics.md), [Q13](../../docs/open-questions.md#q13--device-level-signature-attribution)

## 7 Policy manifest

Object type `0x05`. Records the effective configuration a snapshot was captured under.

| Key | Type | Value |
|-----|------|-------|
| 1 | u16 | `segmentation_profile` |
| 2 | map | `segmentation_parameters` |
| 3 | u16 | `compression_profile` |
| 4 | u16 | `compression_threshold_permille` |
| 5 | u16 | `encryption_profile` |
| 6 | map | `blob_write_profile` |
| 7 | u8 | `dedup_trust_domain` — 1 device, 2 repository, 3 repository-unverified |
| 8 | array | `include_rules` — array of text strings, `rules-v1` (§7.1) |
| 9 | array | `exclude_rules` — array of text strings, `rules-v1` (§7.1) |
| 10 | array | `roots` — OPTIONAL; the capture roots as configured, one map each: `1` `label` (text, OPTIONAL — absent for a single root, whose tree is the folder itself; present for every root of a multi-root snapshot, and equal to the tree entry it names) and `2` `path` (text, REQUIRED — the path on the machine that captured it). At most 4 096 roots; a root carrying any other key is invalid |
| 11 | text | `set_name` — OPTIONAL; the backup set's configured name |
| 12 | text | `schedule` — OPTIONAL; the set's schedule text, absent when the set runs by hand only |
| 13 | map | `retention` — OPTIONAL; the set's own retention policy, one u32 per rule that is declared: `1` `keep_daily`, `2` `keep_weekly`, `3` `keep_monthly`, `4` `min_generations`, `5` `deferral_days`, `6` `keep_deleted_days`. Absent when the set defers retention. A rule that is not declared is absent, never zero, and a retention map carrying any other key is invalid |

This exists so that a snapshot can always answer "what settings produced this?" years later, without those settings having to still exist in anyone's configuration file. It is also what makes a benchmark comparing two profiles interpretable.

Keys 10–13 record the **set's shape** — what a configuration file says about a set that the tree does not: where its roots sit on the source machine, what the set is called, when it runs, and what it is allowed to delete. They exist so that a destination's archive is enough to re-declare the set that wrote it after the machine and its configuration are gone ([ADR-0061](../../docs/adr/0061-adopt-a-destinations-archives.md)). All four are OPTIONAL: a writer that has no set (a single-file archive, a direct `backup --repo` invocation) omits them, and a manifest that omits all four is byte-identical to one written before they were assigned. Key 13 is the set's **own** policy only. Its rule 6, `keep_deleted_days`, is how many days a file deleted from the sources stays restorable ([ADR-0094](../../docs/adr/0094-a-deleted-file-stays-restorable.md)); a reader that predates it refuses a retention map carrying it, as it refuses any key it does not know. A retention override a set declares for one destination is never recorded, because it names the destination and the repository carries no destination identity ([FR-DEST-006](../../docs/requirements/functional.md), [ADR-0061 Amendment 1](../../docs/adr/0061-adopt-a-destinations-archives.md#amendment-1-2026-09--the-sets-own-retention-is-recorded)). Text values are bounded at 4 096 UTF-8 bytes each. A reader MUST NOT fail to decode a manifest because a recorded path does not exist where it runs; the shape is informational at read time, as the rules are.

> **Erratum (phase 0).** The inner shapes of key 2 `segmentation_parameters`, key 6 `blob_write_profile`, and the snapshot manifest's key 12 `source_filesystem` are not assigned here. Pending a normative edit, [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 6 pins them. Phase 1 extends `source_filesystem` with optional keys 4 `max_path_bytes` (u32), 5 `max_component_bytes` (u32), and 6 `reserved_names` (bool) — the filesystem capability record of [ADR-0026](../../docs/adr/0026-phase-1-capture-shapes.md) §Decision 7; absence means "limits unknown". The snapshot manifest's `capture_status` triggers are pinned by the same ADR §Decision 3: 2 (partial) iff key 9 references a non-empty error manifest; 3 (aborted) is never published by this implementation.

### 7.1 Rule dialect (rules-v1)

Every string in `include_rules` and `exclude_rules` is a
**rules-v1** rule ([ADR-0024](../../docs/adr/0024-include-exclude-rule-dialect.md)).
No dialect field exists; a future dialect requires a new policy-manifest key
assigned by a future format revision. Rules are evaluated **at capture** —
a reader treats stored rules as informational and MUST NOT fail to decode a
manifest because of their content.

**Matching subject.** A rule is matched against the entry's relative path
within the backup-set root: components joined by `/`, NFC-normalised, no
leading `/`, and no trailing `/` for directories. The empty path (the root
itself) matches no rule.

**A name is arbitrary text.** Every character other than `/` may appear in a
component, including a newline, and matching MUST treat such a name like any
other. Two consequences are normative because host regex engines default
against both:

- *Any character* means any character. Where this section says `.` matches
  any character, and where a trailing `/**` matches every strict descendant,
  a newline in a name MUST NOT stop the match. An implementation compiling to
  a regex engine whose `.` excludes newlines by default MUST enable the
  option that includes them (`DOTALL`, `RegexOptions.Singleline`, `(?s)`).
- *The whole path* means the whole path. Implicit anchoring MUST be an
  absolute end-of-input match (`\A`…`\z`, or a full-match API), never `^`…`$`
  — in most engines `$` also matches immediately before a final newline,
  which makes the two distinct names `keep.txt` and `keep.txt⏎` one name to
  every rule.

Both are exclusion bypasses, which is why they are stated rather than left to
the engine: an exclude rule that fails to reach a file is a file copied off
the machine after the operator said not to, and a filename is
attacker-influenced input in any directory more than one person can write to.

**Rule forms.** A rule whose first three characters are `re:` is a *regex
rule*; every other rule is a *glob rule*. There is no glob escape
mechanism: a pattern that must match a literal `*` or `?`, or a literal
path beginning `re:`, is written as a regex rule.

**Glob rules.**

| Token | Meaning |
|-------|---------|
| `*` | zero or more characters within one component — never matches `/` |
| `?` | exactly one character, never `/` |
| `**` | zero or more whole components; valid **only** as a complete component |
| any other character | itself |

A `**` adjacent to anything else within a component (`a**b`, `**.log`)
makes the rule **invalid**. A glob rule containing `/` is anchored at the
backup-set root; a rule containing no `/` is shorthand for `**/<rule>` and
therefore matches its pattern against the final component of any path. A
trailing `/**` matches every strict descendant of the prefix and not the
prefix itself.

**Regex rules.** The characters after `re:` are a pattern in the following
subset, implicitly anchored at both ends — the whole relative path must
match, and explicit `^` or `$` make the rule invalid:

- literals; `.` (any character, including `/`)
- character classes `[...]` and `[^...]`, with ranges
- alternation `|`; grouping `(...)`
- quantifiers `*`, `+`, `?`, `{m}`, `{m,n}`
- `\` escaping a metacharacter (`\.`, `\*`, `\[`, `\\`, `\:`, …)

Backreferences, lookaround, shorthand classes (`\d`, `\w`, `\s`), inline
flags, and named groups are **not** in the subset; a rule using them is
invalid. Implementations MUST validate rules against this subset rather
than passing them to a host regex engine unchecked, and SHOULD match with a
linear-time engine. Rule strings are bounded at 4 096 UTF-8 bytes.

**Evaluation.** Exclude wins; rules are an unordered set and there is no
negation.

1. A path is **excluded** iff the path itself or any of its ancestors
   matches any exclude rule. Excluding a directory prunes its whole
   subtree.
2. A path is **captured** iff it is not excluded, and either
   `include_rules` is empty, or the path or any of its ancestors matches an
   include rule.
3. A scanner MAY descend a non-captured, non-excluded directory when some
   include rule could match beneath it; descending never captures the
   directory itself.

**Case sensitivity.** Matching follows the source filesystem as the
snapshot records it (§6 key 12 `case_sensitive`). Case-insensitive
matching applies Unicode simple case folding to both pattern literals and
path before comparison; `*`, `?`, `**`, and regex metacharacters are
unaffected.

**Invalid rules.** The empty rule, and any rule with an empty component
(leading `/`, trailing `/`, or `//`), is invalid, in both forms. A writer
MUST NOT publish a policy manifest containing an invalid rule — validation
happens before capture starts, and each defect is reported by rule and
reason. Conformance vectors for the whole
dialect, including invalid-rule cases, live in
[`conformance/vectors/path-rules.json`](conformance/vectors/path-rules.json).

## 8 Error manifest

Object type `0x06`. Present only when something could not be captured.

| Key | Type | Value |
|-----|------|-------|
| 1 | array | `failures` — array of maps (§8.1) |

### 8.1 Failure entry

| Key | Type | Value |
|-----|------|-------|
| 1 | array | `path_components` — array of raw byte strings |
| 2 | u16 | `reason` — 1 permission, 2 not found, 3 I/O error, 4 changed during read, 5 unsupported type, 6 too large, 7 excluded by limit, 8 name not representable (§4.2) |
| 3 | text | `detail` |
| 4 | u8 | `stands_in` — 1 what the snapshot's tree holds at the path is what the snapshot before held there: a file's version, or a folder's tree; absent otherwise. Format 7 and later |

> **2026-11 ([ADR-0197](../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md)).** Format 7 assigns key 4.
>
> - **`stands_in`** is present only with the value 1. It is absent where it would say nothing, so a failure that says nothing is byte for byte the one format 6 writes. A reader MUST reject any other value.
> - **A writer MUST NOT write it below format 7.** A reader that predates format 7 rejects an error manifest carrying it as an unknown key, so a repository such a reader is entitled to read never holds one.

A failure may name a path the snapshot's tree also holds. The tree then holds an earlier version, carried from the snapshot before because the content the path held at capture could not be read, and the failure's detail says so. A reader MUST NOT take a failure entry to mean its path is absent from the tree.

> **2026-11 ([ADR-0194 Amendment 3](../../docs/adr/0194-a-restores-plan-names-the-files-an-earlier-version-stands-in-for.md#amendment-3-2026-11--an-earlier-version-is-one-an-earlier-snapshot-holds)).** Not only then: a failure for a file's alternate stream names the file, which the tree holds as captured. The product tells the two apart by whether an earlier snapshot holds the same version at the path. A reader MUST NOT take a failure entry at a path the tree holds to mean the version there is an earlier one.

> **2026-11 ([ADR-0197](../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md)).** From format 7, key 4 (§8.1) says which such failures put an earlier version in place: where a failure carries it, what the tree holds at its path is what the snapshot before held there. A failure without it says nothing either way. No failure carries it below format 7, and the product writes it nowhere yet.

> **2026-11 ([ADR-0197 Amendment 1](../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md#amendment-1-2026-11--the-backup-writes-the-key-and-a-restore-reads-it)).** The product writes it from format 7, on the failure of a file that kept its version or a folder that kept its tree, and on no other. A format-7 snapshot written before then carries it nowhere. Nothing a reader accepts changes.

> **2026-11 ([ADR-0185 Amendment 3](../../docs/adr/0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md#amendment-3-2026-11--a-file-not-fetched-keeps-its-version-before)).** The product writes such a failure for a changed online-only file its provider did not deliver. Nothing a reader accepts changes.

> **2026-11 ([ADR-0185 Amendment 6](../../docs/adr/0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md#amendment-6-2026-11--a-folder-its-provider-holds-keeps-its-tree-when-its-listing-does-not-come)).** It writes one too for a folder whose listing its provider did not deliver. The path is the folder's, and the tree holds the folder's earlier tree. Nothing a reader accepts changes.

> **2026-11 ([ADR-0185 Amendment 7](../../docs/adr/0185-a-run-stops-fetching-online-only-files-after-the-first-that-does-not-come.md#amendment-7-2026-11--the-first-provider-failure-stops-the-run-listing-and-fetching)).** And for a folder it did not ask its provider to list, once a provider had failed earlier in the run. Nothing a reader accepts changes.

A path **excluded by policy** is not a failure and MUST NOT appear here — it belongs in the policy manifest's exclude rules (§7.1). Conflating the two is how a user comes to believe they have a backup of something they excluded two years ago. → [`06-filesystem-capture.md` §6](../../docs/architecture/06-filesystem-capture.md#6-backup-set-selection)

## 9 Sharding

No manifest's size grows with the repository or with total snapshot history. Trees shard the graph naturally: a directory with a million entries produces a large tree manifest, but a repository with a million directories produces a million small ones.

Where a single directory's tree manifest would exceed the 16 MiB metadata limit, a writer MUST split it into an ordered chain of tree manifests, each referencing the next via `continuation` (key 5 in §5). This is the only case in the format where a logical object spans multiple physical objects.

Chain rules:

- Each manifest in the chain except the last carries `continuation`; the last omits it.
- The `entries` of the whole chain, concatenated in chain order, form one logical entry list; §5's sorting and duplicate rules apply to that **logical** list, not to each shard independently — every entry in a manifest MUST sort strictly after every entry in its predecessor.
- `metadata`, `name`, and `name_normalisation` are carried by the **first** manifest of the chain and MUST be absent from continuations.
- `account_names` (key 6) may be carried by any manifest of the chain, each naming the accounts of its own entries' access lists, and the first the folder's own too (§5.1). Every manifest of a chain that names one `(kind, id)` MUST give it one name; a reader MUST treat a chain that gives it two as a damage finding.
- A reader MUST follow the chain to its end before treating the directory as read, and MUST treat a cycle or a missing continuation target as a damage finding, not an empty remainder — a truncated directory that reads as complete is silent data loss.

## 10 Placement hint

**Optional, advisory, and authoritative for nothing.** A writer MAY publish, for each publication, a placement hint recording which data blob each data object it newly created was written into, and how long that blob is ([ADR-0240](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md)):

```text
/hints/placement/<publication-id>/<part>
```

It exists for one scenario: single-file recovery when the index is gone. Without it, finding one segment means fetching blob footers until the object identifier turns up — hours at scale **M** for one document, and that is the emergency path, so it is the worst place to be slow ([PT-10](../../docs/review/2026-08-fix-pressure-test.md#pt-10--emergency-single-file-restore-regressed-from-one-fetch-to-a-full-scan)).

```text
placement_hint = {
    1: u16       schema version, 1
    2: bytes[16] publication_id
    3: u32       part          from 0
    4: [+ [bytes[16] blob_id, u64 length]]          the blobs, each once
    5: [+ [bytes[32] object_id, u32 blob]]          each object, and its blob's position in key 4
}
```

The object is a standalone metadata record of type `0x0B` ([02 §3.1](02-identifiers.md#31-object-types)) like any other, sealed and encrypted the same way, and it carries the sequence number of the write intent it was published under ([08 §2](08-journal.md#2-record-framing)). It names object and blob identifiers, which [01 §2.1](01-object-layout.md#21-what-keys-must-not-reveal) keeps out of store keys and this keeps out of plaintext. `<publication-id>` renders as 26 lowercase base32 characters and `<part>` as a zero-padded 16-digit decimal ([01 §2](01-object-layout.md#2-namespace)). Keys 2 and 3 repeat the store key, and a reader MUST pass over a part whose body disagrees with the key it was fetched under: the key is not covered by the AEAD.

- **Order.** The blobs ascend strictly by `blob_id` compared as bytes, each once, and each is named by at least one placement. The placements ascend strictly by `object_id` compared as bytes, each object at most once.
- **What it names.** Every data object the publication created, each in the first blob the publication put it in. `length` is that blob's length in bytes, so a reader can read its footer from the end without asking the store how long it is. Metadata objects are not named: every targeted scan reads every metadata footer.
- **Size.** A part holds at most **131 072** placements, and a publication that created more writes further parts, numbered from 0. A full part is at most about 9 MB, inside the 16 MiB a standalone metadata object may be.
- **When.** A publication that created no data object writes none. Parts are written after the publication's index deltas and before the snapshot object, and a part that cannot be written costs the publication nothing.

> **Amended (2026-12, [ADR-0240 Amendment 1](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-1-2026-12--a-compaction-pass-places-what-it-moved)).** A compaction pass publishes a hint too. It names each record the pass moved, in the blob the pass moved it to. A pass writes no snapshot, so it draws 16 bytes for itself, and key 2 and the store key's first segment name the **publication**: a backup's snapshot identifier, or the pass's own. They were called `snapshot_id` and `<snapshot-id>` until then, and the bytes are the same. A pass writes its parts after its supersessions and before its intent is retired, under that intent's sequence number.

> **Amended (2026-12, [ADR-0240 Amendment 2](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone)).** A part is collectable once no blob it names is stored. A collector lists `/hints/placement/` before it lists the blobs it judges a part against, and judges no part written after that listing, since a publication writes its part after the blobs it names are durable. It deletes the part with no tombstone or grace period, because nothing reaches it. A part that cannot be read as the part its key promises is left alone.

> **Amended (2026-12, [ADR-0240](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md)).** Until it was built, the hint was sketched as one object per snapshot at `/hints/placement/<snapshot-id>`, whose placements each named a blob identifier. No writer wrote that shape. One object per snapshot is unbounded where a standalone object is not: a first backup at scale **M** creates about three million data objects. A blob identifier alone leaves a reader one request short of a footer, since it reads a footer from the end of the blob. And a blob named once beside the placements that point at it costs about 38 bytes a placement, where a blob named in each costs about 51.

### 10.1 What a reader may do with it

A reader MAY consult the hint to choose which blob to fetch first. It MUST then verify that the record it finds carries the object identifier it wanted, exactly as it would have without the hint, and MUST fall back to the index or to a footer scan when the hint is absent, unreadable, or wrong.

> **Built (2026-12, [ADR-0240](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md)).** A forensic rebuild with a target that still needs data objects once it has walked lists `/hints/placement/` and reads every part. A part names only what its own publication created, so what one snapshot holds can be named by any part, and a rebuild with no index knows no order to read them in. For each placement whose object the target still needs, it notes the blob. It then opens those blobs' footers in store-key order and applies each as its footer scan would, striking from what it needs only what that footer's authenticated record table holds, and stops when nothing is needed. What remains is the footer scan's to find, which skips every footer the hints led to. A part that is larger than a standalone object may be, is not of type `0x0B`, fails to authenticate or parse, or disagrees with its key is passed over, as is a blob a part names that is gone or will not read. None of these is a damage finding. A rebuild of everything reads every footer, and reads no hint.

**A hint is never evidence.** It is not consulted to decide whether an object exists, is not repaired when it goes stale, and is not part of any reachability or liveness calculation. Compaction moves records and does not update it — that is expected, and is why "detectably stale" is the design rather than a defect. → [ADR-0007](../../docs/adr/0007-logical-object-identifiers-in-manifests.md)

> **Amended (2026-12, [ADR-0240 Amendment 1](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-1-2026-12--a-compaction-pass-places-what-it-moved)).** Compaction still updates no part. It writes its own, naming where the records it moved now are. The part the backup wrote still names the drained blob, and once a sweep takes that blob a reader passes over it as above.

### 10.2 Why it is a separate object

The obvious design puts a `last_known_blob` beside each segment reference. It was rejected: a manifest's object identifier is derived from its bytes ([02 §3](02-identifiers.md#3-object-identifier)), so a physical hint inside one makes the same file version encode differently on two devices — and identical encoding across devices is precisely what makes cross-device deduplication work. The hint would have bought faster emergency recovery by quietly disabling a core property.

A separate object has neither problem, and gains one: absence is the normal case a reader must already handle, so there is no path on which an implementation can come to depend on the hint being there.

## 11 Source identity

> **Amended (2026-10, [ADR-0090](../../docs/adr/0090-a-backups-hints-are-one-pack.md)).** This section's per-file object is the form a writer published before ADR-0090. [§11.5](#115-the-pack)'s pack is the form it publishes now: the same facts, in one object per publication rather than one per version. A writer MUST NOT publish both forms for one snapshot. A reader MUST accept both, and §11.5 says how they combine.

**Optional, and load-bearing for one thing.** A writer MAY publish one source-identity hint per file version it creates, recording the stable filesystem identity that version was captured from:

```text
/hints/identity/<shard>/<source-key>/<captured-at>/<snapshot-id>
```

```text
source_identity = {
    1: u16       schema version, 1
    2: bytes[16] source_key
    3: bytes[16] snapshot_id
    4: bytes[32] object_id     the file version captured from this source
    5: u64       captured_at   the snapshot's capture time
}
```

`source_key` is derived exactly as `hardlink_group` is ([06 §4](#4-file-version-manifest) key 12, [ADR-0026](../../docs/adr/0026-phase-1-capture-shapes.md) §Decision 1) but under the label `"fbp/identity/v1"`:

```text
source_key = HMAC-SHA-256(content_id_key, "fbp/identity/v1" ‖ device_id ‖ u64(file_identity))[0..16]
```

Keyed, so the store learns nothing about the source's inode space. It renders as 26 lowercase base32 characters ([00 §6](00-conventions.md#6-object-identifiers-in-paths)), and `<shard>` is its **first four characters** — the same rule blobs follow, for the reason [01 §2](01-object-layout.md#2-namespace) gives: without it, `/hints/identity/` would hold one child per file in the repository. `<captured-at>` is a zero-padded 16-digit decimal, so lexicographic order within one source key is chronological. Like the placement hint, this is a standalone metadata record — type `0x0C` ([02 §3.1](02-identifiers.md#31-object-types)) — sealed and encrypted the same way.

Keys 2, 3 and 5 repeat what the store key already says, and that is deliberate: a store key is not covered by the AEAD, so a reader MUST verify that the body agrees with the key it was fetched under and MUST refuse the object otherwise.

A hint carries the **sequence number of the write intent it was published under** rather than one of its own, and does not consume the writer's sequence space ([08 §2](08-journal.md#2-record-framing); [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 7). One number per hint would be a durable state write and an accounting obligation per changed file, for objects whose absence is never damage. Key uniqueness does not rest on the counter: each record seals under its own CSPRNG salt.

A writer MUST NOT publish two hints for one `source_key` within one snapshot. Two file versions sharing a source identity is a hardlink group's several names, and neither is the other's ancestor; a writer that observes it MUST publish no hint for that source key rather than choose.

### 11.1 What it is for

Finding the prior version of a file **by identity rather than by path**, which is what makes a rename or a move recognisable as the same file rather than a delete plus a create ([architecture 06 §4.2](../../docs/architecture/06-filesystem-capture.md)).

That matters beyond speed. A file version whose `parent_version` is absent claims to be the first version of that file. Writing that about a file the user merely renamed severs its history — permanently, because the manifest is immutable — and the cause would be that a device-local cache happened to be cold at the wrong moment.

### 11.2 Why it is not in the manifest

The same reason as §10.2, and it is worth stating twice because the pull towards putting it in the manifest is strong: a source identity is device-specific, and a manifest is identified by its own bytes ([02 §3](02-identifiers.md#3-object-identifier)). A `source_key` field on a file version would make the same file version encode differently on every device that captured it, and identical encoding across devices is what makes cross-device deduplication work.

`hardlink_group` already carries a device-specific value in the manifest, which is a real and accepted exception: it is present only when a file has multiple links, it is what makes hardlink reconstruction possible at all, and there is nowhere else it can live. Generalising it to every file — the obvious way to get identity durably — would extend that exception from a small minority of files to all of them.

### 11.3 What a reader may do with it

A reader looking for the version a given snapshot held lists `/hints/identity/<shard>/<source-key>/` and takes the **last entry whose `<captured-at>` is at or before that snapshot's capture time**. Later entries describe versions that snapshot did not contain. Because the listing is chronological, the scan stops at the first entry past the bound.

Every hint under one source key was written by one device — `device_id` is inside the derivation — so no cross-device ordering question arises.

A reader MAY use a hint to locate a prior version whose path has changed. It MUST still check size and modification time before reusing content, exactly as it would for a path match: an inode is reused after its file is deleted, so identity alone never establishes that two versions are the same file.

Absence is ordinary. A writer that publishes no hints, or a reader that finds none, falls back to matching by path — which is correct and merely misses renames. So is a hint that fails to authenticate, fails to parse, or disagrees with its key: none of those is a damage finding, because a hint is never evidence.

### 11.4 What it costs

One store object per file version created — so a first capture writes one per file, and every capture after it writes one per **changed** file. Per-snapshot cost therefore follows what changed, which is what [NFR-PERF-005](../../docs/requirements/non-functional.md) requires.

The price is object count rather than bytes: a sealed standalone record is around 230 bytes whatever it holds, against roughly 50 bytes for an entry in a packed table, and on a store that charges per request each one is a request. That is the per-object overhead blobs exist to amortise, spent deliberately. It is cheaper than the alternative from the second capture onwards, because the alternative — one object per snapshot naming every file — pays for the whole repository every run whether or not anything changed. → [Q21](../../docs/open-questions.md#closed)

> **Amended (2026-10, [ADR-0090](../../docs/adr/0090-a-backups-hints-are-one-pack.md)).** The request each version cost was the price this section accepted. On a store that charges by the request it was most of a first backup's bill: about 2 000 requests per GB against [NFR-PERF-008](../../docs/requirements/non-functional.md)'s 20. §11.5's pack keeps the bytes in proportion to what changed and makes the requests one per publication.

A collector treats a hint as it treats the placement hint: unreferenced by anything, advisory, and collectable once the snapshot that wrote it is gone.

> **Amended (2026-12, [ADR-0240 Amendment 2](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-2-2026-12--a-part-goes-once-every-blob-it-names-is-gone)).** The placement hint is no longer collected that way. It goes once no blob it names is stored (§10), because later snapshots reuse what an earlier one created and do not place it again. No collector yet collects the hints this section describes.

> **Amended (2026-12, [ADR-0090 Amendment 1](../../docs/adr/0090-a-backups-hints-are-one-pack.md#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held)).** §11.5's pack is collected, and not on its snapshot alone. A pack is collectable once its snapshot is gone and none of the versions it names is reachable from a protected snapshot. A collector lists `/hints/identity-pack/` before it reads the journal, and judges no pack beside a publication in flight. The per-file hint is still not collected.

> **Amended (2026-12, [ADR-0090 Amendment 2](../../docs/adr/0090-a-backups-hints-are-one-pack.md#amendment-2-2026-12--a-per-file-hint-goes-once-no-snapshot-still-listed-is-answered-by-it)).** The per-file hint is collected too, and not on its snapshot alone. A hint is collectable once its snapshot is gone and no listed snapshot was captured at or after it and before the next later hint for the same source key, which is when no reader is answered by it. A collector judges it from its key, lists `/hints/identity/` before it reads the journal, and judges no hint beside a publication in flight.

### 11.5 The pack

**One publication's hints in one object** ([ADR-0090](../../docs/adr/0090-a-backups-hints-are-one-pack.md)):

```text
/hints/identity-pack/<device-id>/<captured-at>/<snapshot-id>/<part>
```

```text
source_identity_pack = {
    1: u16       schema version, 1
    2: bytes[16] device_id     the device whose source keys these are
    3: bytes[16] snapshot_id
    4: u64       captured_at   the snapshot's capture time
    5: u32       part          from 0
    6: [+ [bytes[16] source_key, bytes[32] object_id]]
}
```

It is a standalone metadata record of type `0x11` ([02 §3.1](02-identifiers.md#31-object-types)), sealed and keyed as the per-file hint is, and it carries the sequence number of the write intent it was published under ([08 §2](08-journal.md#2-record-framing)). `<device-id>` and `<snapshot-id>` render as 26 lowercase base32 characters; `<captured-at>` and `<part>` render as zero-padded 16-digit decimals ([01 §2](01-object-layout.md#2-namespace)). Keys 2–5 repeat the store key, and a reader MUST refuse a pack whose body disagrees with the key it was fetched under, for the reason §11 gives.

A writer publishes one pack per publication. It names every version that publication created, which are the versions §11 would have given a hint each, and nothing else.

- **Order.** The entries ascend strictly by `source_key` compared as bytes, each key at most once. §11's rule for a key claimed twice in one snapshot is unchanged: such a key is not named.
- **Size.** A pack holds at most **131 072** entries. A publication that created more writes further parts, numbered from 0, with the entries split in order so that the parts together ascend as each one does.
- **When.** A publication that created no version writes no pack. A pack is written before the snapshot object, as the per-file hint was.

**Reading.** A reader looking for the version a given snapshot held lists `/hints/identity-pack/<device-id>/`. It reads every pack whose `<captured-at>` is at or before that snapshot's capture time, in key order. Key order is capture order, so the listing stops at the first pack past the bound. A later entry for a source key replaces an earlier one.

For a source key no pack names, the reader looks for a per-file hint as §11.3 describes. A device's per-file hints all predate its first pack, so a pack's answer is not checked against them. The rest of §11.3 holds:

- size and modification time are checked before content is reused;
- a pack that fails to authenticate, fails to parse or disagrees with its key is passed over, and is never a damage finding.

**Cost.** One object per publication for each 131 072 versions created, at about 52 bytes an entry. The bytes still follow what changed, and the requests no longer do. A collector treats a pack as it treats a per-file hint (§11.4).

> **Amended (2026-12, [ADR-0090 Amendment 1](../../docs/adr/0090-a-backups-hints-are-one-pack.md#amendment-1-2026-12--a-pack-goes-once-its-snapshot-is-gone-and-no-version-it-names-is-held)).** It no longer does: a pack goes once its snapshot is gone and no version it names is held (§11.4).

---

**Previous:** [05 — Blobs](05-blob.md) · **Next:** [07 — Index](07-index.md)
