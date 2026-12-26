# 01 — Object layout

**Normative.** Derived from [`02-repository-format.md` §2](../../docs/architecture/02-repository-format.md#2-object-classes).

---

## 1 Store model

A repository lives in a **store**: a flat key–value namespace of immutable objects. The format assumes only that a store can put an object under a key, get it (whole or by byte range), list keys under a prefix, and delete a key.

It does **not** assume: atomic rename, strong listing consistency, provider-computed checksums, mutable objects, or that listing reflects a write that has just completed. Each of those is absent from at least one store the project intends to support, and correctness here never depends on any of them.

## 2 Namespace

```text
/repository-format
/blobs/data/<shard>/<store-blob-key>
/blobs/meta/<shard>/<store-blob-key>
/index/delta/<generation>/<delta-id>
/index/checkpoint/<generation>/<checkpoint-id>
/snapshots/<device-id>/<backup-set-id>/<snapshot-id>
/journal/<writer-id>/<sequence>
/leases/<scope>/<lease-id>
/tombstones/<object-type>/<object-id>
/audit/<period>/<record-id>
/format-upgrade/<to-version>
/hints/placement/<publication-id>/<part>
/hints/identity/<shard>/<source-key>/<captured-at>/<snapshot-id>
/hints/identity-pack/<device-id>/<captured-at>/<snapshot-id>/<part>
```

> **Withdrawn (2026-10).** A `/config/<backup-set-id>/<recorded-at>/<config-id>`
> namespace was listed here for a set-configuration object
> ([ADR-0071](../../docs/adr/0071-recovering-operation-after-total-loss.md)),
> superseded before any build wrote one: a set's shape travels in its policy
> manifest instead ([ADR-0061](../../docs/adr/0061-adopt-a-destinations-archives.md)).
> No section ever defined the object, and its `<recorded-at>` would have put a
> timestamp in a store key, which §2.1 forbids. A writer MUST NOT write under
> `/config/`.

`<store-blob-key>` is the HMAC-rendered store blob key of [02 §4.3](02-identifiers.md#43-not-leaking-writer-identity) — **never** the raw `blob_id`, whose structured formation embeds writer identity. `<shard>` is the **first four characters** of the base32-rendered store blob key. Sharding keeps any single listing prefix bounded, which matters on stores that paginate listings and on filesystems that degrade with very large directories; deriving the shard from the keyed rendering means it, too, reveals nothing (§2.1).

`<to-version>` under `/format-upgrade/` is a format version as four lowercase hexadecimal digits ([11 §5](11-lifecycle-objects.md#5-format-upgrade-record)).

`<generation>` is rendered as a zero-padded 16-digit decimal `u64`, so lexicographic key order matches numeric order. `<sequence>` and a source-identity hint's `<captured-at>` ([06 §11](06-manifests.md#11-source-identity)) follow the same rule; that hint's `<shard>` is the first four base32 characters of its `<source-key>`, sharded for the reason blobs are — one child per file in the repository is exactly the listing prefix this rule exists to bound. A source-identity pack's `<captured-at>` and `<part>` ([06 §11.5](06-manifests.md#115-the-pack)) follow the same rule. Its prefix is not sharded: it holds one child per publication, as `/snapshots/` does. A placement hint's `<part>` ([06 §10](06-manifests.md#10-placement-hint)) follows it too, and its prefix is not sharded for the same reason. Its key carries no capture time, since a reader reads every part in whatever order they list ([ADR-0240](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md)). Its `<publication-id>` is the snapshot identifier of the backup that wrote it, or 16 bytes a compaction pass draws for itself, rendered as a snapshot identifier is ([ADR-0240 Amendment 1](../../docs/adr/0240-a-backup-publishes-where-it-put-what-it-made.md#amendment-1-2026-12--a-compaction-pass-places-what-it-moved)); it was written `<snapshot-id>` until compaction wrote parts.

> **Erratum (phase 0).** This specification never defines how `<delta-id>` or `<checkpoint-id>` are allocated or rendered. Pending a normative edit, [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) resolves them: delta and checkpoint identifiers are 16 CSPRNG bytes allocated at publication and rendered as 26 lowercase base32 characters (§00 §6). The `/keys/<key-id>` entry that used to sit beside them belonged to format 1 and went with it ([03 §3](03-keys.md#3-the-key-object)).

### 2.1 What keys must not reveal

Every identifier appearing in a key MUST be keyed or opaque. Store keys MUST NOT contain, or allow derivation of: file paths or names, user or device names, plaintext content hashes, backup-set names, or timestamps.

A store operator who can see the whole namespace learns the approximate size of the repository, its rate of growth, and when it is active. That residual is recorded in the [threat model](../../docs/threat-model.md#t-11-metadata-side-channels). They MUST NOT be able to learn anything else, and in particular MUST NOT be able to test whether the repository contains a file they already possess.

## 3 The repository descriptor

`/repository-format` is the only object a reader can locate without prior knowledge, and the only object with a fixed key. Everything else is reached from it.

It is **not encrypted** — a reader must be able to determine whether it can read a repository, and derive keys from a passphrase, before it holds any key. It therefore contains no user data and no secret.

### 3.1 Framing

```text
offset  size   field
------  -----  -------------------------------------------------------------
     0      8  magic          = 0x46 42 50 4B 52 45 50 4F   ("FBPKREPO")
     8      2  format_version u16
    10      2  reserved       u16, MUST be zero
    12      4  cbor_length    u32, length of the CBOR body, max 65 536
    16      N  cbor_body      deterministic CBOR map (§3.2)
  16+N     32  digest         SHA-256 over bytes [0, 16+N)
```

The magic string is checked first. An object that does not begin with it is not a FallbackPlan repository descriptor, and a reader MUST say so rather than reporting a parse error.

`digest` covers the header and body but not itself. A reader MUST verify it before interpreting the body. It provides integrity against accidental corruption only — it is unkeyed, so it provides **no** protection against deliberate modification. Authenticity of repository *state* comes from signed snapshots and authenticated index objects, not from this field.

### 3.2 Body

| Key | Type | Value |
|-----|------|-------|
| 1 | bytes[16] | `repository_id` — random at creation, never reused |
| 2 | u16 | `format_version`, repeated inside the digest-covered body — a corruption check against the framing copy, **not** a defence against deliberate downgrade, because the digest is unkeyed (§3.1) |
| 3 | array | `required_features` — array of u16 feature identifiers |
| 4 | array | `optional_features` — array of u16 feature identifiers |
| 5 | map | `kdf_parameters` (§3.3) |
| 6 | u64 | `created_at` — informational only |
| 7 | text | `created_by` — implementation name and version, informational |
| 8 | bool | `unstable_format` — `true` while the format is unfrozen |
| 9 | bytes[32] | `sealing_public_key` ([03 §2](03-keys.md#2-the-root)): the X25519 public key data-blob content keys seal to, and the derive-and-compare wrong-passphrase verifier. Not a secret, exactly like the salt. Mandatory: a descriptor without it has lost its verifier and is refused |

A descriptor MUST list feature `0x0001` (`sealed-data-plane`) in `required_features`, so a reader that predates the sealed data plane refuses through the rule below with the identifier named rather than half-reading sealed blobs.

The feature identifiers this specification defines:

| Identifier | Name | Listed by | Means |
|---|---|---|---|
| `0x0001` | `sealed-data-plane` | every descriptor | Data-blob content is sealed to the sealing public key ([03 §9](03-keys.md#9-write-only-repositories-format-v2)) |
| `0x0002` | `reclaim-authority` | every descriptor | Tombstones and retention instructions are signed under the reclaim key ([11 §3](11-lifecycle-objects.md); [ADR-0055](../../docs/adr/0055-reclaim-authority.md)) |
| `0x0003` | `relocatable-records` | a format-3, format-4, format-5, format-6 or format-7 descriptor, and never a format-2 one | Records are keyed to the object, carry their nonce and omit the ordinal from their associated data ([04 §3–§4](04-record.md#3-nonce)); a reader that does not implement format 3 refuses by this name ([ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md)) |
| `0x0004` | `index-generations` | a format-4, format-5, format-6 or format-7 descriptor, and never a format-2 or format-3 one | Every index delta carries an index generation and entries rank by it ([07 §2.4](07-index.md#24-index-generation), [07 §3](07-index.md#3-precedence)); a reader that does not implement format 4 refuses by this name rather than at each delta's unknown key ([ADR-0096](../../docs/adr/0096-format-4-an-index-generation-per-delta.md)) |
| `0x0005` | `delta-checkpoints` | a format-5, format-6 or format-7 descriptor, and never an earlier one | A checkpoint may carry the deltas it subsumes, and a reader reads a carried delta from it ([07 §5.1](07-index.md#51-carried-deltas)); a reader that does not implement format 5 refuses by this name rather than at each checkpoint's unknown key ([ADR-0097](../../docs/adr/0097-format-5-a-checkpoint-carries-its-deltas.md)) |
| `0x0006` | `file-flags-and-link-forms` | a format-6 or format-7 descriptor, and never an earlier one | A manifest may keep a file's or a folder's flags ([06 §4.1](06-manifests.md#41-metadata-map) key 11) and say that a link is a mount point ([06 §4](06-manifests.md#4-file-version-manifest) key 14); a reader that does not implement format 6 refuses by this name rather than at each manifest's unknown key ([ADR-0184](../../docs/adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)) |
| `0x0007` | `stand-in-failures` | a format-7 descriptor, and never an earlier one | A capture failure may say that what the snapshot's tree holds at its path is what the snapshot before held there ([06 §8.1](06-manifests.md#81-failure-entry) key 4); a reader that does not implement format 7 refuses by this name rather than at each error manifest's unknown key ([ADR-0197](../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md)) |
| `0x0008` | `reference-runs` | a format-8 descriptor, and never an earlier one | A large file's segment references and holes may be held in reference runs its manifest lists ([06 §4.4](06-manifests.md#44-reference-runs), key 15); a reader that does not implement format 8 refuses by this name rather than at each manifest's unknown key ([ADR-0202](../../docs/adr/0202-format-8-a-large-files-references-are-written-in-runs.md)) |
| `0x0009` | `unstated-record-lengths` | a format-9, format-10, format-11 or format-12 descriptor, and never an earlier one | A record's cleartext header states no plaintext length, and its blobs are stamped 9 ([04 §2.1](04-record.md#21-field-constraints)); a reader that does not implement format 9 refuses by this name rather than reporting every header as damage ([ADR-0223](../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md)) |
| `0x000A` | `padded-records` | a format-10, format-11 or format-12 descriptor, and never an earlier one | A writer stores every record it frames under compression profile `zstd-padme-v1`, padded to a Padmé length ([10 §4.2](10-compression.md#42-padded-records-zstd-padme-v1)); a reader that does not implement format 10 refuses by this name rather than at each record's unknown profile ([ADR-0224](../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)) |
| `0x000B` | `account-names` | a format-11 or format-12 descriptor, and never an earlier one | A tree manifest may name the accounts and groups its entries' access lists name by number ([06 §5](06-manifests.md#5-tree-manifest) key 6); a reader that does not implement format 11 refuses by this name rather than at each tree's unknown key ([ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)) |
| `0x000C` | `blob-sealing-agreements` | a format-12 descriptor, and never an earlier one | A data blob's records seal their keys under one X25519 key agreement, each record's wrapping key derived with its object identifier, and its data blobs are stamped 12 ([05 §2.2](05-blob.md#22-format-v3-data-blobs-the-sealed-record-key)); a reader that does not implement format 12 refuses by this name rather than finding every data record's share refusing to open ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)) |

A format-3, format-4, format-5, format-6 or format-7 descriptor MUST list `0x0003` and a format-2 descriptor MUST NOT. A format-4, format-5, format-6 or format-7 descriptor MUST list `0x0004` and a format-2 or format-3 descriptor MUST NOT. A format-5, format-6 or format-7 descriptor MUST list `0x0005` and an earlier descriptor MUST NOT. A format-6 or format-7 descriptor MUST list `0x0006` and an earlier descriptor MUST NOT. A format-7 descriptor MUST list `0x0007` and an earlier descriptor MUST NOT. A format-8 descriptor MUST list `0x0003` to `0x0008`, and an earlier descriptor MUST NOT list `0x0008`. A format-9 descriptor MUST list `0x0003` to `0x0009`, and an earlier descriptor MUST NOT list `0x0009`. A format-10 descriptor MUST list `0x0003` to `0x000A`, and an earlier descriptor MUST NOT list `0x000A`. A format-11 descriptor MUST list `0x0003` to `0x000B`, and an earlier descriptor MUST NOT list `0x000B`. A format-12 descriptor MUST list `0x0003` to `0x000C`, and an earlier descriptor MUST NOT list `0x000C`. A reader MUST treat any mismatch as a format violation, because the version and its features name one fact and a descriptor in which they disagree was not written by a conforming writer.

A reader MUST refuse the repository if `required_features` contains any identifier it does not implement, naming the unimplemented identifier. It MUST NOT proceed on the assumption that an unknown feature is unimportant.

A reader MUST surface a prominent warning when `unstable_format` is `true`. Pre-1.0 repositories carry no forward-compatibility guarantee, and a user pointing their only copy of something at one deserves to know. → [ADR-0014](../../docs/adr/0014-format-versioning-and-stability.md)

### 3.3 KDF parameters

| Key | Type | Value |
|-----|------|-------|
| 1 | u16 | `kdf_profile` — `0x0001` = Argon2id |
| 2 | bytes[16] | `salt` |
| 3 | u32 | `memory_kib` |
| 4 | u32 | `iterations` |
| 5 | u8 | `parallelism` |

These are public. The salt is not a secret; publishing the parameters is what allows a recovery tool, years later, to reproduce the key-encryption key from the user's passphrase. Withholding them would make the repository unrecoverable without also making it more secure.

## 4 Object immutability

Every object in the namespace except `/leases/…` ([11 §2](11-lifecycle-objects.md#2-lease)) is **immutable once written**. A writer MUST NOT overwrite an existing key with different content.

Where a store offers conditional create, a writer SHOULD use it. Where it does not, uniqueness of the final identifier is what prevents collision — which is why the format is designed not to require conditional create for correctness.

Re-writing an object with byte-identical content is permitted, and is the expected outcome of an idempotent retry.

For blobs the rule is stated as a named invariant, [INV-BLOB-001](05-blob.md#51-blob-immutability--inv-blob-001), because the operations that would break it — compaction, key rotation, upload retry — are the ones written last and the ones whose violation nothing detects.

## 5 Deletion

Only two processes delete objects: garbage collection ([`07-retention-and-gc.md`](../../docs/architecture/07-retention-and-gc.md)) and index-delta retirement ([07](07-index.md)).

Both proceed by tombstone, grace period, and revalidation before the delete — the tombstone object and the rules a collector must satisfy before deleting are [11 §3](11-lifecycle-objects.md#3-tombstone). A reader that encounters a missing object referenced by a live object MUST report it as a damage finding, and MUST NOT infer that the reference was invalid.

> **Amended (delta retirement, [ADR-0098](../../docs/adr/0098-a-store-retires-what-its-own-checkpoints-carry.md)).** Index-delta
> retirement takes no tombstone. It deletes a delta only when a checkpoint at
> the same store carries an identical copy that opens and that checkpoint's
> writer has published there since ([07 §7](07-index.md#7-delta-retirement)),
> and a reader looks for a listed delta it finds gone among the checkpoints
> before reporting it ([07 §5.2](07-index.md#52-reading-a-checkpoint)).

## 6 Discovery order

A reader bootstraps in this order:

1. Fetch `/repository-format`. Verify magic and digest. Check `format_version` — it MUST be 2, 3, 4 or 5 ([00 §5](00-conventions.md#5-versioning-and-feature-negotiation)); a reader that meets 1 refuses by name, naming re-seeding as the remedy — and `required_features`.
2. Derive the root from the passphrase using `kdf_parameters`, expand the sealing scalar, and compare its public key with key 9 ([03 §2](03-keys.md#2-the-root)). A holder of the write credential instead compares the credential's public key with key 9; either way nothing is fetched and nothing is unwrapped.
3. There is no third fetch: the derivation is the whole of the key material ([03 §3](03-keys.md#3-the-key-object)).
4. Enumerate `/snapshots/…` to establish a stable snapshot set.
5. Load the index generation needed to resolve that set ([07](07-index.md)).

Step 4 precedes step 5 deliberately. A snapshot is published only after every object it references is durable, so a reader that fixes the snapshot set first and then loads the index can never observe a snapshot whose objects are unresolvable. Doing it the other way round exposes the reader to a partially published view. → [`04-concurrency-and-publication.md` §5](../../docs/architecture/04-concurrency-and-publication.md#5-publication-order)


---

**Previous:** [00 — Conventions](00-conventions.md) · **Next:** [02 — Identifiers](02-identifiers.md)
