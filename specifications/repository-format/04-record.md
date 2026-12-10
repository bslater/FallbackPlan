# 04 — Records

**Normative.** Derived from [`03-crypto.md` §3](../../docs/architecture/03-crypto.md#3-nonce-and-key-construction) and [`02-repository-format.md` §5.2](../../docs/architecture/02-repository-format.md#52-layout).

---

## 1 What a record is

A **record** is one independently encrypted, independently authenticated unit of stored data: a file segment, or a metadata object. Records are the granularity at which the repository deduplicates, verifies, and localises corruption.

A record lives inside a blob ([05](05-blob.md)) but does not depend on it. Given a blob's cleartext envelope and the repository keys, any single record can be located, decrypted, and verified without reading or trusting the rest of the blob.

## 2 Framing

Each record occupies a contiguous byte range within its blob:

```text
offset  size   field
------  -----  -------------------------------------------------------------
     0      1  record_marker      = 0x52  ("R")
     1      1  object_type        u8   (see 02 §3.1)
     2      2  compression_profile u16
     4      2  encryption_profile u16
     6      4  ordinal            u32  — position of this record in the blob
    10      8  logical_length     u64  — plaintext length before compression
    18      4  stored_length      u32  — ciphertext length, max 64 MiB
    22     32  object_id          bytes[32]
    54      N  ciphertext         bytes[stored_length]
  54+N     16  tag                AEAD authentication tag
```

Fixed header size: **54 bytes**. Total record size: `54 + stored_length + 16` in a format-2 container.

**Format 3** ([ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md)) inserts a **prefix** between the header and the ciphertext, so that everything a record needs to be opened travels with its bytes:

```text
offset  size   field                      present when
------  -----  -------------------------- ---------------------------------------
    54     12  nonce                      every format-3 record (§3)
    66     80  sealed_record_key          a data-class record in the sealed data
                                          plane (05 §2.2): ephemeral_public[32]
                                          ‖ ciphertext[32] ‖ tag[16]
```

A format-3 metadata record is therefore `54 + 12 + stored_length + 16` bytes and a format-3 sealed data record `54 + 12 + 80 + stored_length + 16`. The prefix length is a function of the container's format version and class alone, never of the record, so a reader sizes one range read from the envelope and the header. The prefix is cleartext framing: the nonce is authenticated by the AEAD it selects (a wrong nonce opens nothing), and the sealed share is authenticated by its own tag under associated data that names the object (05 §2.2).

The header is cleartext. It has to be: a reader scanning a blob for recovery must be able to walk records without first knowing which key to use, and must be able to find a specific `object_id` without decrypting everything before it. The header contains no plaintext content, no path, and no unkeyed content hash — `object_id` is already keyed ([02 §3](02-identifiers.md#3-object-identifier)). Up to format 8 it does state the plaintext length of what the record holds, its type and its compression profile, and a store reads them without any key: for a file no larger than one segment, the file's exact size ([T-11](../../docs/threat-model.md#t-11-metadata-side-channels)). From **format 9** the header states no plaintext length ([Q29](../../docs/open-questions.md#q29--should-a-records-header-state-its-plaintext-length), [ADR-0223](../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md)): `logical_length` holds zero, and a reader takes the length from what an authenticated source states (§6). The stored length stays in the clear, because it frames the next record; for a record stored uncompressed it is the plaintext length.

The header is **not** unauthenticated, however. It is bound into the AEAD associated data (§4), so any modification to it causes decryption of that record to fail.

### 2.1 Field constraints

| Field | Constraint |
|-------|-----------|
| `record_marker` | MUST be `0x52`. A reader scanning for records uses it as a cheap first filter, never as proof. |
| `ordinal` | MUST equal the record's zero-based position in the blob. MUST be strictly increasing. MUST NOT exceed 65 535. In format 3 it is framing only — a relocated record is re-framed with its destination ordinal — and the reader checks it against the footer's record table (05 §3.1), never against the AEAD. |
| `logical_length` | For a segment, the plaintext byte count. MUST be ≥ 1 — a zero-length file produces no segments and no records at all ([09 §2](09-segmentation.md#2-fixed-v1)), so a record with `logical_length` 0 cannot exist and a reader MUST treat one as a damage finding. **In a container stamped 9 or later** — format 9's, and format 12's data blobs — it MUST be 0, and a reader MUST treat any other value as a damage finding; the record's length is the footer's (05 §3.1) or its opened payload's (§6). A reader selects the rule by the container's stamp. |
| `stored_length` | MUST be ≤ 64 MiB ([00 §8](00-conventions.md#8-lengths-and-limits)). |
| `compression_profile` | `0x0000` = none. When none, `stored_length` equals `logical_length` — in a container stamped 9 or later, the length the header does not state, and `stored_length` MUST then be ≥ 1. `0x0002` = `zstd-padme-v1` ([10 §4.2](10-compression.md#42-padded-records-zstd-padme-v1)) MUST appear only in a container stamped 9 or later, whose header states no length; in an earlier container it is a damage finding. |

A reader MUST validate `stored_length` against the limit **before allocating**, and MUST verify that `54 + stored_length + 16` does not extend past the end of the blob.

## 3 Nonce

```text
nonce = 12-byte big-endian encoding of `ordinal`
```

The format has one record AEAD and one nonce width ([03 §6](03-keys.md#6-aead-suites)). A draft of this document also described a 24-byte form for the withdrawn extended-nonce profile — ordinal in the last 12 bytes, first 12 zero — which is recorded here only so that a reader of that draft can tell the two apart. It is not part of this format.

Because every blob has its own key ([03 §5](03-keys.md#5-per-blob-keys)), and exactly one writer owns a blob's ordinal sequence, `(blob_key, nonce)` is unique by construction with no coordination between writers and no probabilistic budget to track. In a data blob the record key is the blob's random sealed content key rather than a derived one ([05 §2.1](05-blob.md#21-format-v2-data-blobs-the-sealed-content-key)); everything else in this document — nonce, AAD, framing, the read sequence — applies to it unchanged.

**Format 3: the nonce is carried.** A format-3 record's nonce is the 12 random bytes in its prefix (§2), drawn from a CSPRNG when the record is sealed, under a key that is the record's own ([03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records)). It is **not** zero, and an implementer MUST NOT make it so: the object identifier is computed over the plaintext (§5 steps 1–2) while the sealed bytes are the stored form after compression (step 3), so two writers — or one writer whose compression decision differs between runs — can seal different bytes under one object identifier and therefore one derived key. A fixed nonce would then reuse a `(key, nonce)` pair, which for AES-GCM is keystream reuse and tag forgery, with no hash collision involved. A random nonce makes that pair unique with overwhelming probability under a key that sees at most a handful of messages in its life. A writer may draw several records' nonces from the CSPRNG at once, ahead of their seals, and give them out in turn, provided each is given to one record and never to another, and no two writers draw from one block ([ADR-0235 Amendment 6](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-6-2026-12--a-writer-and-a-reader-keep-the-agreements-extract-nonces-are-drawn-in-blocks)). The footer's all-ones nonce (05 §3) is reserved under the **blob** key, which no format-3 record uses, so the reservation and the random draw cannot collide.

## 4 Associated data

```text
AAD = repository_id ‖ u16(format_version) ‖ u8(object_type) ‖ object_id ‖ u32(ordinal)
```

Total: 16 + 2 + 1 + 32 + 4 = **55 bytes**.

**Format 3** drops the trailing ordinal:

```text
AAD = repository_id ‖ u16(3) ‖ u8(object_type) ‖ object_id
```

Total: 16 + 2 + 1 + 32 = **51 bytes**. The record's position is framing (§2.1), and in-blob reordering is caught by the footer's record table, which is sealed as a unit under the blob key and names each record's object identifier at each offset (05 §3.1): a record presented at another entry's offset opens under neither that entry's object key nor its own AAD. Records in a format-3 container ARE relocatable byte for byte — a compactor copies `prefix ‖ ciphertext ‖ tag` into a blob of the same key generation, re-frames the header with the new ordinal, and republishes the index entry as a supersession ([07 §3](07-index.md#3-precedence)) without holding any content key ([ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md) §6). The paragraph that follows describes formats 1 and 2, whose records are not.

`format_version` here is the **container's** stamp, not the descriptor's: a format-12 data blob carries `12`, a format-9 container — every blob of formats 9 to 11, and a format-12 metadata blob — carries `9`, formats 3 to 8 carry `3`, a format-2 sealed data blob carries `2`, and a symmetric container — a metadata blob, or a standalone record ([ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) Decision 1) — carries `1`, because the symmetric construction is the one format 1 defined and format 2 kept byte for byte. The stamp is authenticated data, so this is a fact about bytes already on disk rather than a choice: a reader deriving the other value opens nothing.

This binds each record to its exact context. A record cannot be moved to a different ordinal, a different object type, a different repository, or replayed under a different format version without authentication failing. It is what defends against the substitution and splicing attacks in [T-3](../../docs/threat-model.md#t-3-object-substitution-and-splicing).

Note that AAD does **not** include the blob identifier — not to enable
relocation, but because binding it is **redundant**: the record key already
derives from the blob's salt, writer, and counter ([03 §5](03-keys.md#5-per-blob-keys)),
so a record cannot be opened under any other blob's context regardless.
Records are **not** relocatable byte-for-byte: compaction moves a live
record by decrypting it and re-sealing it into the destination blob — its
own key, its new ordinal, a fresh AAD — with the object identifier
unchanged so every manifest reference still resolves, and republishes the
index entry as a supersession ([07 §3](07-index.md#3-precedence);
[ADR-0025](../../docs/adr/0025-compaction-reseals-records.md)). A compacted
blob is an ordinary blob; no reader treats it specially.

> **Resolved (was the phase-0 ordinal erratum).** An earlier revision
> claimed records were relocatable between blobs *without* re-encryption,
> which contradicted §2.1's position rule and the ordinal in the AAD —
> recorded as open question Q15.
> [ADR-0025](../../docs/adr/0025-compaction-reseals-records.md) resolved it
> the other way, as the paragraph above now states: the AAD is unchanged,
> §2.1 holds unconditionally, and compaction re-seals.
>
> Records also exist **outside** blobs — index deltas, checkpoints, journal records, and the standalone snapshot object are metadata records stored as standalone store objects. This document defines their encryption inputs (`blob_salt`, `writer_id`, counter, `ordinal`) only via the blob envelope, which a standalone object does not have. Pending a normative edit, [ADR-0022](../../docs/adr/0022-standalone-metadata-records-and-index-identifiers.md) §Decision 1 defines the `FBPKSREC` standalone framing: a 72-byte cleartext prefix carries the same selectors, the record header carries `ordinal = 0`, and this document's key derivation, nonce, and AAD apply byte-for-byte.

## 5 Producing a record

1. Compute `content_id = H(plaintext)` ([02 §2](02-identifiers.md#2-content-identifier)).
2. Compute `object_id = HMAC-SHA256(content_id_key, object_type ‖ content_id)`.
3. Compress the plaintext per the compression profile ([10](10-compression.md)). If the saving is below the threshold, use profile `none` and the plaintext unchanged.
4. Assign `ordinal` = the next position in the open blob.
5. Encrypt the compressed bytes under `blob_key` with the nonce from §3 and the AAD from §4.
6. Write header, ciphertext, tag.

Steps 3 → 5 are ordered: **compression happens before encryption**. Reversing them would produce incompressible input and defeat the purpose. It also creates a length side channel — stored lengths reveal compressed sizes, which fingerprint file types — a trade recorded rather than hidden. From format 10 a writer pads every record's stored length to a Padmé length, which narrows that channel to the length's top few bits ([10 §4.2](10-compression.md#42-padded-records-zstd-padme-v1)). → [T-11](../../docs/threat-model.md#t-11-metadata-side-channels)

## 6 Reading a record

1. Read and validate the 54-byte header.
2. Check `stored_length` against limits and blob bounds.
3. Derive `blob_key` from the blob envelope ([03 §5](03-keys.md#5-per-blob-keys)).
4. Reconstruct nonce and AAD.
5. Decrypt and verify the tag. **If verification fails, stop.** Do not use the plaintext.
6. Decompress per `compression_profile`.
7. Verify `H(plaintext)` matches the `content_id` implied by `object_id`.

In a **format-9** container step 1 parses `logical_length` as zero, and step 6 needs the length from elsewhere: a reader holding the footer takes it from the record table (05 §3.1); a reader holding only the record's span takes it, after step 5, from the opened payload — `stored_length` when the profile is none, and otherwise the content size its Zstandard frame states, which MUST be present ([10 §4.1](10-compression.md#41-frame-requirements)). Either way the length MUST be checked against the 64 MiB limit before allocating for it, and the record MUST decompress to exactly that length. A reader that frames a blob before reading its envelope takes the stamp a header implies — `logical_length` zero meaning 9, any other value 3 — and the AAD, which names the stamp, checks it.

In a **format-3** container steps 3 and 4 read instead: derive the record key from the header's object type and identifier under the blob's generation, or open the prefix's sealed share with the sealing scalar ([03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records)); take the nonce from the prefix and build the 51-byte AAD. A reader holding the write credential but no sealing scalar reports a sealed data record as refused for want of a grant, never as damage, exactly as for a format-2 data blob ([05 §2.1](05-blob.md#21-format-v2-data-blobs-the-sealed-content-key)); a sealed share that does not open fails **that record** and no other.

Step 7 is not redundant with step 5. The AEAD tag proves the record was written by someone holding the blob key and has not been altered since. It does **not** prove that the writer's claimed `object_id` matches what the plaintext actually hashes to — a writer with a bug, or a malicious member, can produce a perfectly authentic record whose content identifier is a lie. Step 7 is what catches that, and it is the reason verify-on-reuse exists at all. → [T-10](../../docs/threat-model.md#t-10-malicious-repository-member-poisons-deduplication)

A reader that skips step 7 will restore corrupt data and report success.

## 7 Corruption is local

A record whose tag fails verification affects **only that record**. Every other record in the same blob remains independently readable, because each has its own nonce, its own AAD, and its own tag.

A reader encountering a failed record MUST:

- report which `object_id` failed and in which blob;
- continue processing the remaining records if it is scanning;
- refuse to emit a file version that depends on the failed record;
- report the affected file versions by name, so the damage has a scope a user can act on.

It MUST NOT substitute zeroes, skip the segment silently, or emit a partial file. → NFR-REL-004, FR-RST-005

## 8 Records are never split

A record MUST be wholly contained in one blob. When the open blob cannot accommodate a complete record within its maximum size, the writer seals it and starts the record in a new blob ([05 §5](05-blob.md#5-sealing)).

This costs some blob-size variance and buys a great deal: recovery scanning never has to reassemble a record across objects, and a single fetched blob is always self-sufficient for the records it contains.

## 9 Test vectors

Record framing vectors, including header layouts and AAD construction, are in [`conformance/vectors/records.json`](conformance/vectors/records.json) for format 2 and [`conformance/vectors/records-v3.json`](conformance/vectors/records-v3.json) for format 3 — the same record under both formats: the object-scoped key and its separation checks, the carried nonce, the 51-byte AAD and the writer's seed derivation ([03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records)). Format 9's records are format 3's with headers that state no plaintext length, under a stamp of 9: [`conformance/vectors/records-v9.json`](conformance/vectors/records-v9.json) frames the same record both ways, gives each container's refusal of the other's header, the 51-byte AAD under the stamp 9, and the content size each of a set of Zstandard frame headers states, including those that state none ([ADR-0223](../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md)).

**There are no AEAD ciphertext vectors.** Producing them independently requires an AES-GCM implementation the vector generator deliberately does not depend on, and generating them from the reference implementation would prove only that a future build matches today's build. The gap is stated rather than filled with self-certifying values — see [`conformance/README.md`](conformance/README.md).

AES-256-GCM known-answer tests in [`conformance/vectors/aes-gcm.json`](conformance/vectors/aes-gcm.json) demonstrate the primitive is used correctly, including AAD absorption over this section's real 55-byte AAD. Their correctness is verified against the platform implementation; their provenance is declared per case — one believed-CAVP case recorded as **unverified** because the archive was unreachable, one platform-derived regression case labelled as such. What ultimately validates the framing is the freeze-gate independent reader, not this file.

---

**Previous:** [03 — Keys](03-keys.md) · **Next:** [05 — Blobs](05-blob.md)
