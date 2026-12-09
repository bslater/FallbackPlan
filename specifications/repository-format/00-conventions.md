# 00 — Conventions

**Normative.** Applies to every other document in this specification.

---

## 1 Notation

| Notation | Meaning |
|----------|---------|
| `‖` | Concatenation of byte strings, with no separator and no length prefix unless stated |
| `u8`, `u16`, `u32`, `u64` | Unsigned integers of that width, **big-endian** |
| `i64` | A signed 64-bit integer. It appears only inside CBOR objects, where CBOR's own rules encode it (§4): major type 0 when non-negative, major type 1 when negative |
| `bytes[n]` | Exactly *n* bytes |
| `0x…` | Hexadecimal literal |
| *italic* | A value defined elsewhere in this specification |

All multi-byte integers in framing structures are **big-endian**. This applies to blob envelopes, record headers, and footers. Integers *inside* CBOR objects follow CBOR's own rules (§4).

Byte offsets are zero-based and measured from the start of the enclosing object unless stated otherwise.

## 2 Sizes and units

`KiB` = 1024 bytes, `MiB` = 1024² bytes, `GiB` = 1024³ bytes. This specification never uses `KB`, `MB` or `GB`.

## 3 Profiles

Several behaviours are selected by a **profile** — a small integer naming a fixed, versioned set of parameters. Profiles exist so that a repository can contain objects written under different settings without ambiguity, and so that new options can be added without a format break.

| Profile family | Values | Defined in |
|----------------|--------|------------|
| Segmentation | `fixed-v1`, `cdc-v1` | [09](09-segmentation.md) |
| Compression | `none`, `zstd-v1`, `zstd-padme-v1` | [10](10-compression.md) |
| Encryption | `aes-256-gcm-v1` (`0x0002` reserved, withdrawn — [03 §6.1](03-keys.md#61-where-each-primitive-comes-from)) | [04](04-record.md) |
| Content hash | `sha-256-v1` | [02](02-identifiers.md) |

> **Erratum (freeze gate).** The content-hash row is a profile in name
> only. No object records it, so it cannot vary between objects in a
> repository, and another value cannot be added without a format change
> ([02 §2.1](02-identifiers.md#21-profile-choice)). What this section
> says of profiles holds for the other three families, which are recorded
> where they apply.

A profile identifier is a `u16`. Values `0x0000`–`0x7FFF` are reserved for this specification; `0x8000`–`0xFFFF` are available for private use and MUST NOT appear in a repository intended to be portable.

A reader encountering an unknown profile in an object it must interpret **MUST refuse the object** and report the unknown profile value. It MUST NOT guess.

## 4 CBOR encoding

All metadata objects — manifests, index deltas, checkpoints, journal records, and the repository descriptor — are encoded as **CBOR** ([RFC 8949](https://www.rfc-editor.org/rfc/rfc8949)) in **deterministic encoding** form, per RFC 8949 §4.2.1.

Deterministic encoding is required because object identifiers are derived from encoded bytes (§[02](02-identifiers.md)). Two implementations that encode the same logical object differently would produce different identifiers for the same object, and deduplication, verification, and this entire conformance suite would break.

### 4.1 Deterministic encoding rules

A conforming writer MUST:

1. encode integers, lengths, and tags in the **shortest form** that represents the value;
2. use **definite-length** encoding for all arrays, maps, byte strings, and text strings — indefinite-length encoding MUST NOT appear anywhere;
3. sort map keys by their **encoded bytes**, lexicographically, treating the bytes as unsigned;
4. never emit duplicate map keys;
5. never emit floating-point values — this format has no use for them, and their canonical form is a recurring source of cross-language disagreement;
6. never emit CBOR tags except those explicitly defined in this specification.

A conforming reader MUST **reject** any CBOR object that violates rules 1–6, rather than accepting it leniently. A lenient decoder silently permits two encodings of the same object, which reintroduces exactly the ambiguity deterministic encoding exists to remove.

### 4.2 Map keys

Map keys in this specification are **unsigned integers**, not strings. Integer keys are smaller, sort unambiguously, and avoid text-encoding questions entirely.

Each object's document assigns its key numbers. Key numbers are stable: once assigned in a released format version, a key number MUST NOT be reused for a different meaning.

### 4.3 Unknown fields

A reader encountering an unknown map key:

- in an object whose **feature set** it fully supports, MUST ignore the key and MUST preserve it byte-for-byte if it re-emits the object;
- in an object requiring a feature it does not support, MUST refuse the object per §5.

Writers MUST NOT rely on readers preserving unknown fields for correctness.

## 5 Versioning and feature negotiation

A repository advertises a **format version** and a **feature set**, both recorded in the repository descriptor ([01](01-object-layout.md)).

The format version is a `u16`. It changes only when the framing structures in §[04](04-record.md) or §[05](05-blob.md) change incompatibly.

This specification defines versions **2**, **3**, **4**, **5**, **6**, **7**, **8**, **9**, **10**, **11** and **12**; format 1 is withdrawn ([ADR-0014 Amendment 1](../../docs/adr/0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)). Version 3 changes one thing: a sealed record stops encoding where it lives — its key is scoped to the object rather than the blob, its nonce is carried rather than positional, and its associated data no longer binds the ordinal ([04 §3–§4](04-record.md#3-nonce), [03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records), [05 §2.2](05-blob.md#22-format-v3-data-blobs-the-sealed-record-key); [ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md)). A version-3 repository lists feature `0x0003` ([01 §3.2](01-object-layout.md#32-body)). Version 4 changes one thing more: every index delta carries an index generation, and an entry ranks by it rather than by the key generation ([07 §2.4](07-index.md#24-index-generation), [07 §3](07-index.md#3-precedence); [ADR-0096](../../docs/adr/0096-format-4-an-index-generation-per-delta.md)). Its blobs and records are version 3's and are stamped 3. A version-4 repository lists features `0x0003` and `0x0004`. Version 5 changes the checkpoint: it may carry the deltas it subsumes as their stored objects, and a reader reads a carried delta from it ([07 §5.1](07-index.md#51-carried-deltas), [07 §5.2](07-index.md#52-reading-a-checkpoint); [ADR-0097](../../docs/adr/0097-format-5-a-checkpoint-carries-its-deltas.md)). Its deltas are version 4's and its blobs and records version 3's, stamped 3. A version-5 repository lists features `0x0003`, `0x0004` and `0x0005`. Version 6 changes what a manifest may say: it may keep a file's or a folder's flags, and say that a link is a mount point ([06 §4](06-manifests.md#4-file-version-manifest) key 14, [06 §4.1](06-manifests.md#41-metadata-map) key 11; [ADR-0184](../../docs/adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)). Its index is version 5's and its blobs and records version 3's, stamped 3. A version-6 repository lists features `0x0003` to `0x0006`. Version 7 changes what a capture failure may say: it may say that what the snapshot's tree holds at its path is what the snapshot before held there ([06 §8.1](06-manifests.md#81-failure-entry) key 4; [ADR-0197](../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md)). Its manifests are version 6's, its index version 5's and its blobs and records version 3's, stamped 3. A version-7 repository lists features `0x0003` to `0x0007`, and a reader reads every version it implements. Version 8 changes how a large file is described: past 262 144 references and holes, its manifest lists reference runs that hold them, objects of type `0x12` ([06 §4.4](06-manifests.md#44-reference-runs); [ADR-0202](../../docs/adr/0202-format-8-a-large-files-references-are-written-in-runs.md)). Its other objects are version 7's. A version-8 repository lists features `0x0003` to `0x0008`. Version 9 changes a record's header: it states no plaintext length, and a read takes the length from the footer's record table or from the record's opened payload ([04 §2.1](04-record.md#21-field-constraints), [10 §4.1](10-compression.md#41-frame-requirements); [ADR-0223](../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md)). Because a reader parses a header before it holds a key, its blobs are stamped 9, of both classes; its records are otherwise version 3's, and its other objects version 8's. A version-9 repository lists features `0x0003` to `0x0009`. Version 10 changes what a writer stores: every record it frames in a blob is stored under compression profile `zstd-padme-v1`, its stored length padded to a Padmé length, except a record stored as it is whose length is a power of two of at least 64 KiB ([10 §4.2](10-compression.md#42-padded-records-zstd-padme-v1); [ADR-0224](../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)). A padded record says so by its profile, so its blobs are version 9's and are stamped 9, and every other object is version 9's. A version-10 repository lists features `0x0003` to `0x000A`. Version 11 changes what a tree manifest may say: it may name the accounts and groups its entries' access lists name by number, as the capturing machine named them ([06 §5](06-manifests.md#5-tree-manifest) key 6; [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)). Its other objects are version 10's, and its blobs are stamped 9. A version-11 repository lists features `0x0003` to `0x000B`. Version 12 changes how a data record's key is sealed: a writer makes one X25519 key agreement for the records of a data blob it seals, and derives each record's wrapping key from it with the record's object identifier in the derivation ([05 §2.2](05-blob.md#22-format-v3-data-blobs-the-sealed-record-key), [03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records); [ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)). Which derivation a share takes is its container's to say, so its data blobs are stamped 12; its metadata blobs, whose records seal no key, are version 9's and stamped 9, and its other objects are version 11's. A version-12 repository lists features `0x0003` to `0x000C`.

The descriptor is **not** the only statement of a repository's version. It records the version the repository was **created** at and never changes; a signed format-upgrade record ([11 §5](11-lifecycle-objects.md#5-format-upgrade-record)) records that the repository writes a newer one from its next sealed object onward, and the higher of the two is the **effective** version. So one repository may hold objects of two versions, each declaring its own in its envelope, and a reader must implement every version it meets rather than only the descriptor's. Note the consequence for the required-feature refusal above: an upgraded repository's descriptor carries the feature list it was created with, so a reader that does not implement the newer version is not refused at the descriptor — it refuses the first object written at that version instead ([05 §2](05-blob.md#2-cleartext-envelope)).

The feature set is a list of feature identifiers, each marked **required** or **optional**:

- A reader MUST refuse the repository if any **required** feature is one it does not implement.
- A reader MAY proceed if it does not implement an **optional** feature, provided it does not attempt to interpret objects that depend on it.

Advertising a feature set rather than a single version number is deliberate: a reader that supports most of a version has a way to say so, instead of having to refuse everything or claim everything.

## 6 Object identifiers in paths

Identifiers appearing in store paths are rendered as **lowercase base32 without padding** ([RFC 4648](https://www.rfc-editor.org/rfc/rfc4648) §6, alphabet `abcdefghijklmnopqrstuvwxyz234567`).

Base32 rather than base64 because store key namespaces are frequently case-insensitive — object stores, some filesystems, and several S3-compatible implementations — and a case-insensitive collision between two distinct identifiers would be a silent data-loss bug. Base32 lowercase is unambiguous under case folding.

Identifiers are **not** hexadecimal, which would cost 25% more key length for no benefit.

## 7 Time

Timestamps are **`u64` milliseconds since the Unix epoch (1970-01-01T00:00:00Z)**, UTC, with no leap-second adjustment.

No correctness property in this format depends on timestamps being accurate or on two machines agreeing about them. Timestamps are recorded for retention policy, diagnostics, and display. Ordering that matters for correctness uses generation numbers and per-writer journal sequences instead. → [`04-concurrency-and-publication.md` §7](../../docs/architecture/04-concurrency-and-publication.md#7-time-and-clock-skew)

## 8 Lengths and limits

Every length field has a stated maximum. A reader MUST enforce these limits **before** allocating memory based on a length read from an object, and MUST refuse an object exceeding them.

This is not a performance concern. A parser that allocates from an unvalidated length read from an untrusted store is the standard shape of a denial-of-service or heap-corruption bug, and repository objects are supplied by parties this format explicitly does not trust. → [`threat-model.md` T-7](../../docs/threat-model.md#t-7-malicious-or-malformed-protocol-input)

| Limit | Value |
|-------|-------|
| Maximum record stored length | 64 MiB |
| Maximum records per blob | 65 536 |
| Maximum blob size | 512 MiB |
| Maximum metadata object size | 16 MiB |
| Maximum repository descriptor CBOR body | 65 536 bytes ([01 §3.1](01-object-layout.md#31-framing)) |
| Maximum segment references per file-version manifest | 1 048 576 |
| Maximum references and holes per reference run ([06 §4.4](06-manifests.md#44-reference-runs); format 8) | 262 144 |
| Maximum path component length | 1 024 bytes |
| Maximum path depth | 512 components |

An object exceeding a limit is not merely rejected — it is reported as a **damage finding**, because a conforming writer cannot produce one.

## 9 Reserved and zero values

Fields marked *reserved* MUST be written as zero and MUST be ignored on read. A reader MUST NOT refuse an object because a reserved field is non-zero, and MUST NOT assign meaning to it.

## 10 Error handling posture

Throughout this specification, the required behaviour on encountering something unexpected is to **refuse and report**, never to guess, repair, or continue with partial data.

Repair is a separate, explicitly invoked operation. A reader's job is to determine what is true about the repository, not to change it. → [`02-repository-format.md` §8.3](../../docs/architecture/02-repository-format.md#83-rebuild-never-repairs)

---

**Next:** [01 — Object layout](01-object-layout.md)
