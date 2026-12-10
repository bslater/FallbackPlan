# 05 — Blobs

**Normative.** Derived from [`02-repository-format.md` §5](../../docs/architecture/02-repository-format.md#5-blobs).

---

## 1 Layout

```text
+---------------------------------------------------------------+
| Cleartext envelope            88 bytes, fixed                  |
+---------------------------------------------------------------+
| Record 0                      header + ciphertext + tag        |
| Record 1                                                       |
| …                                                              |
| Record n-1                                                     |
+---------------------------------------------------------------+
| Recovery footer               authenticated                    |
+---------------------------------------------------------------+
| Footer locator                16 bytes, fixed, at the very end |
+---------------------------------------------------------------+
```

A blob is immutable once sealed. Maximum size: 512 MiB ([00 §8](00-conventions.md#8-lengths-and-limits)).

## 2 Cleartext envelope

```text
offset  size   field
------  -----  -------------------------------------------------------------
     0      8  magic          = 0x46 42 50 4B 42 4C 4F 42   ("FBPKBLOB")
     8      2  format_version u16
    10      2  blob_class     u16   0x0001 = data, 0x0002 = metadata
    12      4  key_generation u32
    16     16  blob_id        bytes[16]
    32     32  blob_salt      bytes[32]
    64      8  blob_counter   u64
    72     16  writer_id      bytes[16]
```

Total: **88 bytes**.

`format_version` is the container's stamp: in a format-2 repository, `2` on a data-class blob, whose envelope continues in §2.1, and `1` on a metadata-class blob, whose symmetric construction format 2 kept from format 1 unchanged ([04 §4](04-record.md#4-associated-data)); in a format-3 to format-8 repository, `3` on blobs of both classes, whose records are format-3 records ([04 §2](04-record.md#2-framing)) and whose envelope is the 88 bytes above for both classes (§2.2); in a format-9 repository, `9` on blobs of both classes, whose records are format-3 records with headers that state no plaintext length ([04 §2.1](04-record.md#21-field-constraints)), and so in format-10 and format-11 repositories; in a format-12 repository, `12` on a data-class blob, whose records' keys are sealed under the blob's key agreement (§2.2), and `9` on a metadata-class blob, whose records seal no key and are format 9's byte for byte. A reader selects the envelope length by the stamp and the class together; a stamp-12 envelope is the 88 bytes above. A repository upgraded to format 9 holds containers of both stamps, and one upgraded to 12 data containers stamped 9 and 12, and a record is only ever copied between containers of its own stamp, because its AAD names the stamp ([04 §4](04-record.md#4-associated-data)).

`writer_id` is carried explicitly because it is an input to the blob-key derivation ([03 §5](03-keys.md#5-per-blob-keys)) and is **not** reliably recoverable from `blob_id`: the structured formation embeds only the first 8 of its 16 bytes, and [02 §4](02-identifiers.md#4-blob-identifier) equally permits a `blob_id` of 16 random bytes, which embeds none. A reader holding only the blob and the repository keys must be able to reproduce the derivation — that is the whole recovery property — so every derivation input lives in the envelope.

The envelope is cleartext because a reader must derive the blob key before it can read anything, and the derivation inputs cannot themselves be encrypted under the key they produce. It carries only key-derivation selectors: no content, no path, no count of records, no timestamp.

`blob_class` selects how the blob's records are keyed: a metadata-class blob derives its blob key from `metadata_key[generation]` ([03 §5](03-keys.md#5-per-blob-keys)); a data-class blob's records use the sealed content key of §2.1, and only its footer derives.

### 2.1 Format-v2 data blobs: the sealed content key

A **data-class** blob's envelope appends one further field ([03 §4](03-keys.md#4-derived-keys)):

```text
offset  size   field
------  -----  -------------------------------------------------------------
    88     80  sealed_content_key = ephemeral_public[32] ‖ ciphertext[32] ‖ tag[16]
```

Total: **168 bytes**. A metadata-class blob keeps the 88-byte envelope.

The blob's records encrypt under a fresh random 32-byte **content key** drawn at blob creation — the §3.1 ordinal-nonce construction unchanged, its uniqueness argument satisfied trivially by the random key. The content key is sealed to the repository's `sealing_public_key` ([01 §3.2](01-object-layout.md#32-body) key 9): X25519 with a fresh ephemeral keypair, HKDF-SHA256 over the shared secret with both public shares as salt and info `"fbp/seal-content/v2"`, AES-256-GCM with a zero nonce (the key is single-use by construction) and associated data `repository_id ‖ blob_id` — so a sealed share transplanted between blobs or repositories fails to open.

The **recovery footer of a data blob derives its blob key from `metadata_key[generation]`**: the record table is structure, and the write credential must open it (rebuild, verification, sweep) while the record payloads stay sealed. A data blob therefore has two keys — the content key for records, the metadata-derived blob key for the footer — and a reader without the sealing private key opens the structure whole and reports each record read as refused-for-want-of-a-grant, never as damage.

### 2.2 Format-v3 data blobs: the sealed record key

A **format-3** data-class blob keeps the 88-byte envelope: there is no per-blob content key to seal, because each record is sealed under its own ([03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records); [ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md) Amendment 1). The share moves into the record's prefix ([04 §2](04-record.md#2-framing)):

```text
sealed_record_key = ephemeral_public[32] ‖ ciphertext[32] ‖ tag[16]      (80 bytes)
```

sealed exactly as §2.1's content key is — X25519 with a fresh ephemeral keypair, HKDF-SHA256 over the shared secret with both public shares as salt and info `"fbp/seal-content/v2"`, AES-256-GCM with a zero nonce over the single-use key — with associated data **`repository_id ‖ object_id`** in place of `repository_id ‖ blob_id`. A share transplanted onto another object's record, or into another repository, fails to open; a share copied with its record into another blob opens there, which is the point. *Fresh* means one ephemeral keypair to one sealed key, never two; a writer may make the keypair and its shared secret before the record it seals exists, and a reader cannot tell when it was made ([ADR-0226](../../docs/adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)). The footer of a format-3 blob of either class derives its key as §2.1's footer does, from `metadata_key[generation]`, and only the footer does.

**Stamp 12: one agreement seals a blob's record keys.** In a data blob stamped 12 the share has the same 80 bytes, but its writer makes **one** ephemeral keypair for the records it seals into the blob, agrees it once with the sealing public key, and derives each record's wrapping key from that agreement with the record's object identifier in the info ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)):

```text
shared            = X25519(ephemeral_private, sealing_public_key)
wrapping_key      = HKDF-SHA256(IKM = shared,
                                salt = ephemeral_public ‖ sealing_public_key,
                                info = "fbp/seal-record/v12" ‖ object_id,
                                L = 32)
sealed_record_key = ephemeral_public[32]
                  ‖ AES-256-GCM(wrapping_key, nonce = 0^96,
                                aad = repository_id ‖ object_id,
                                plaintext = the record's content key)   (ciphertext[32] ‖ tag[16])
```

HKDF's extract takes nothing of a record, so a writer or a reader may make it once for an agreement and expand it once a record, holding the extract in place of `shared`: that is the function above, byte for byte ([ADR-0235 Amendment 6](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-6-2026-12--a-writer-and-a-reader-keep-the-agreements-extract-nonces-are-drawn-in-blocks)).

The content key, the associated data and the share's place in the record are the ones above. A reader holding the sealing private key opens a record from its own share alone, wherever it has been copied: it agrees the share's ephemeral public key with the sealing private key and derives with the record's object identifier. A reader selects the derivation by the container's stamp, `fbp/seal-record/v12` from 12 and `fbp/seal-content/v2` below it, and MUST NOT open a share by the other. A reader that holds no envelope ([04 §2](04-record.md#2-framing)) and meets a header stating no length MAY open the share by both from one agreement, taking the stamp from the one that opens; the record's associated data names the stamp, so its tag checks that.

**This rule is load-bearing.** The zero nonce is sound only because no wrapping key seals two plaintexts, and the wrapping key is a function of the agreement and the object. So **no two records may be sealed under one agreement and one object identifier.** An object appears in a blob at most once; a writer MUST NOT rely on that alone, and MUST refuse to seal a second record of one object under one agreement before it writes anything for it. Every blob takes its own agreement, and a writer resumed from its spool takes a fresh one (§6.2). A compactor copies a share with its record and seals nothing, so it makes no new pair. An agreement that sealed two records of one object would seal two content keys under one key and nonce, as a reused ephemeral key does at stamps 3 and 9 for any two records: keystream reuse, and forgery under that key.

A stamp-12 blob may hold shares under more than one ephemeral public key — its records sealed before and after a resume, or copied in by a compactor — and a reader does not care: each share carries its own. What a store reads is which records share one ([threat model T-11](../../docs/threat-model.md#t-11-metadata-side-channels)).

## 3 Recovery footer

The footer is what makes a blob self-describing. Given the blob and the repository keys and **nothing else** — no index, no catalogue, no other object — every record in it can be located, decrypted, and verified.

That property is the reason the footer exists. It bounds the blast radius of losing every index object in the repository, and it is what forensic rebuild is built on. → [`02-repository-format.md` §8.2](../../docs/architecture/02-repository-format.md#82-forensic-rebuild)

```text
offset  size   field
------  -----  -------------------------------------------------------------
     0      8  magic          = 0x46 42 50 4B 46 4F 4F 54   ("FBPKFOOT")
     8      4  record_count   u32, max 65 536
    12      4  cbor_length    u32, max 16 MiB
    16      N  ciphertext     AEAD-encrypted CBOR record table (§3.1)
  16+N     16  tag            AEAD authentication tag
```

The footer is encrypted under the blob key with:

```text
nonce = 12-byte big-endian 0xFFFFFFFF_FFFFFFFF_FFFFFFFF
AAD   = repository_id ‖ u16(format_version) ‖ blob_id ‖ u32(record_count)
```

The all-ones nonce is reserved for the footer and MUST NOT be used by any record. Since a blob may hold at most 65 536 records, no record ordinal can reach it. In a format-3 blob records never use the blob key at all ([03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records)), so their carried nonces ([04 §3](04-record.md#3-nonce)) cannot collide with this reservation whatever bytes they draw.

The footer's record table duplicates information also held in the index. That duplication is deliberate and is the only redundancy in this format: it is metadata, not payload, so it costs a fraction of a percent of repository size, and it is what allows complete recovery when every index object is gone. Payload is never duplicated for recovery. → NFR-REL-006

### 3.1 Record table

CBOR array of `record_count` maps, in ascending ordinal order:

| Key | Type | Value |
|-----|------|-------|
| 1 | bytes[32] | `object_id` |
| 2 | u32 | `ordinal` |
| 3 | u64 | `physical_offset` — from the start of the blob |
| 4 | u32 | `stored_length` |
| 5 | u64 | `logical_length` |
| 6 | u16 | `compression_profile` |
| 7 | u16 | `encryption_profile` |
| 8 | u8 | `object_type` |

A reader MUST verify that every `physical_offset` plus its record's total size falls within the blob, and that offsets are strictly increasing. A footer failing either check is a damage finding. A record's total size includes its prefix in a format-3 blob ([04 §2](04-record.md#2-framing)), and the prefix length is a function of the blob's version and class alone.

In a format-9 blob this table is the only place a record's plaintext length is stated outside its ciphertext: the header states none ([04 §2.1](04-record.md#21-field-constraints)). A reader holding the footer holds a format-9 record to its entry's `logical_length`, as it holds an earlier record's header to it.

## 4 Footer locator

The last 16 bytes of a blob:

```text
offset  size   field
------  -----  -------------------------------------------------------------
     0      8  footer_offset  u64 — byte offset of the footer's magic
     8      8  digest_prefix  bytes[8] — first 8 bytes of the blob digest
```

A reader fetches the final 16 bytes, seeks to `footer_offset`, and reads the footer. On a store supporting range reads this costs two requests and no wasted transfer.

`digest_prefix` is a cheap corruption check for a reader that has the whole blob. It is **not** an integrity guarantee: it is unkeyed and truncated. Authenticity comes from the footer's AEAD tag and each record's own tag.

A holder with no key at all can make that check, and a peer destination judges a repair on it alone: it replaces its copy of a blob only when the copy fails it, and only with bytes that pass it and carry the locator the copy still carries ([peer-protocol 08](../peer-protocol/08-repair.md)). Rot that lands anywhere before the locator leaves the locator naming the bytes that were sealed, which is what lets a check this weak bind a replacement to them.

### 4.1 Stores where reading the tail is expensive

Where a store makes tail reads costly or unreliable, a writer MAY additionally publish a **sidecar** object at `/blobs/<class>/<shard>/<store-blob-key>.footer` containing a byte-identical copy of the footer and locator. The sidecar's name uses the same HMAC-rendered store blob key as the blob itself ([02 §4.3](02-identifiers.md#43-not-leaking-writer-identity)) — a raw `blob_id` in a store key would leak the writer identity the rendering exists to hide.

A sidecar is an optimisation. A reader MUST be able to operate without one, and where both exist and disagree, the in-blob footer wins — the sidecar is a separate object and may be stale or absent.

## 5 Sealing

A blob is sealed when any of the following is first true:

| Condition | Local / peer default | Object-store default |
|-----------|---------------------|---------------------|
| Target size reached | 64 MiB | 128 MiB |
| Next record would exceed the maximum | 256 MiB | 512 MiB |
| Open-blob age | 15 min | 15 min |
| Record count | 65 536 | 65 536 |
| Job completes | — | — |

The age limit exists so that a low-churn backup set still commits within a bounded time rather than waiting indefinitely for a blob to fill.

Sealing computes the footer, appends it and the locator, and computes the blob digest — SHA-256 over the complete sealed representation, recorded in the index and used for end-to-end verification during replication.

### 5.1 Blob immutability — INV-BLOB-001

> **A sealed blob's bytes never change.** Once a blob has been sealed and published, no participant may append to it, rewrite any part of it, or replace it with different bytes under the same store key, for the entire life of the repository.

This is a **format invariant**: an identified rule that other documents cite and that no operation, present or future, may be designed around. It is stated separately from the sentence above because everything in this format that could plausibly break it is a *maintenance* operation, and maintenance operations are exactly the ones written years after the rule.

**What it forbids, specifically.**

- Appending records to a blob after sealing. A writer MUST NOT, and a reader that encounters data beyond the footer locator MUST report a damage finding rather than reading it.
- Rewriting a blob to reclaim the space of records that are no longer live. That is compaction, and it is the operation this invariant is really about: compaction reads the live records out of a mostly-dead blob and writes them into a **new** blob — re-sealing each one under a new key at format 2, or copying each one's sealed bytes verbatim at format 3, where the record's key is its object's and its nonce rides its own prefix — and republishes the index entries as supersessions. The source blob is then tombstoned and deleted whole ([11 §3](11-lifecycle-objects.md#3-tombstone)). It is never edited in place, under either construction. → [ADR-0025](../../docs/adr/0025-compaction-reseals-records.md), [ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md), [ADR-0067](../../docs/adr/0067-the-keyless-compactor.md)
- Re-encrypting a blob under a rotated key by rewriting it. Key rotation proceeds the same way: new blobs, new index entries, delete the old.
- Overwriting a blob after a failed or partial upload. A writer that cannot establish that its upload succeeded MUST allocate a new blob identifier rather than re-put under the old one, *unless* it can re-put byte-identical content — an idempotent retry of the same sealed buffer is permitted and expected ([01 §4](01-object-layout.md#4-object-immutability)).

**Why it has to be an invariant rather than a convention.** Three things depend on it and none of them can detect a violation on their own:

1. **Nonce uniqueness.** Every record in a format-2 blob draws its nonce from its ordinal under one blob key ([04 §3](04-record.md#3-nonce)). A rewritten blob that reuses the key and re-numbers records reuses a `(key, nonce)` pair, which is the failure AES-GCM does not survive — it is a plaintext-recovery bug, not a corruption bug, and nothing in the repository would report it. A format-3 blob's records carry random nonces under keys of their own, so this reason does not apply to them; the next two do, unchanged.
2. **The blob digest.** A digest published in an index delta ([07 §2.2](07-index.md#22-covered-blob-digests)) names bytes. If the bytes may change, a mismatch stops meaning "these are not the bytes that were sealed" and starts meaning nothing at all.
3. **Concurrent readers.** A reader resolving a record through the index holds an offset and a length into a blob. Rewriting under the same key gives that reader a different object at the same coordinates, and range reads make the result arbitrary rather than merely wrong.

**A store cannot enforce this and MUST NOT be relied on to.** Conditional create is unavailable on at least one intended provider, and a store that offers it can still be raced by a participant that is not following the rule. The invariant is a property of every writer, upheld by writers.

> **Erratum (phase 0), resolved in phase 1.** Two defects in the digest sentence above. First, "the complete sealed representation" was circular: the locator carries `digest_prefix`, so the locator cannot be inside its own digest's preimage. The digest is computed over bytes `[0, blob_length − 16)` — everything up to but excluding the 16-byte locator. Second, "recorded in the index" named a field that did not exist. It exists now: `covered_blob_digests`, optional and parallel to `covered_blob_ids` on the index delta ([07 §2.2](07-index.md#22-covered-blob-digests)), inside the signature. The device-local catalogue keeps its copy as a cache. → [Q16](../../docs/open-questions.md#closed)

### 5.2 The Merkle commitment

Beside the flat digest, and never instead of it, a blob's sealed bytes carry a **Merkle commitment** over the same preimage — bytes `[0, blob_length − 16)`.

```text
leaf_hash(chunk)       = SHA-256(0x00 ‖ chunk)
node_hash(left, right) = SHA-256(0x01 ‖ left ‖ right)
MTH(D[n])              = leaf_hash when n = 1
                       = node_hash(MTH(D[0:k]), MTH(D[k:n])) when n > 1,
                         k the largest power of two strictly below n
merkle_root            = SHA-256(0x02 ‖ u64_be(preimage_length) ‖ MTH(leaves))
```

The tree is [RFC 6962](https://www.rfc-editor.org/rfc/rfc6962)'s, and the leaf and node prefixes are its: without them a one-leaf tree's head would be the chunk's bare digest and an interior node's preimage could be presented as a leaf's.

**The leaf is one mebibyte, fixed by the format.** The chunk at index *i* is `[i × 1 MiB, min((i + 1) × 1 MiB, preimage_length))`, and the last is short whenever the preimage is not a whole number of leaves. The size is stated here rather than recorded per blob so that both parties to a challenge agree on it by construction; a size a reader could be *told* is a size the party being checked could choose.

**The published root binds the preimage's length**, under a third prefix of its own, and that is not ornament. RFC 6962's inclusion check takes the tree size from its caller, and for a four-leaf tree's first leaf the path a three-leaf tree wants has the same length and walks to the same head — so a party that understates its copy's length could exempt its last leaf from ever being asked for and still answer every question correctly. Hashing the length into the root makes the commitment name one tree and no other.

**What it is for.** The flat digest can be checked only by a party that holds the whole blob. The root can be checked against **one leaf**: given the root a writer signed, a leaf's bytes and its authentication path, a party that holds neither the blob nor any key can establish that those bytes sit at that offset of that blob. That is what makes a possession challenge over a peer's replica sound rather than a self-report ([peer-protocol 04 §5.1](../peer-protocol/04-verification.md)), and the bytes of the leaf are the proof: an authentication path is not secret, and a party that kept the paths and discarded the chunks can still produce a path and still cannot answer.

The root's durable home is the index delta, published only by a writer at repository format 3 or above ([07 §2.3](07-index.md#23-covered-blob-merkle-roots)).

## 6 The spool

Blobs are assembled in a durable local spool before upload. A blob becomes visible in the repository only after it is sealed, validated, uploaded under its final identifier, and acknowledged.

### 6.1 The checkpoint stores sealed bytes

**This rule is load-bearing. An implementation that gets it wrong will produce a catastrophic cryptographic failure under ordinary operating conditions.**

The spool checkpoint MUST store the **sealed record bytes** — header, ciphertext, and tag as they will appear in the blob. It MUST NOT store only a plaintext offset to be recomputed from.

The reason: the input to the AEAD is not the segment's plaintext, it is the plaintext **after compression** ([04 §5](04-record.md#5-producing-a-record)). Recompression is not guaranteed reproducible — Zstandard is deterministic for a given library version and parameter set, and offers no guarantee across versions.

So an agent that crashes, is upgraded, and resumes would recompress the same segment into different bytes and encrypt **those** under the same `(blob_key, ordinal)`. Two different plaintexts under one key and nonce leaks their XOR and permits recovery of the GHASH authentication subkey, after which an attacker can forge arbitrary authenticated records in that blob.

No attacker and no unusual configuration is required: a crash, an unattended update, and a resume. → [PT-1](../../docs/review/2026-08-fix-pressure-test.md#pt-1--c2s-resume-guarantee-silently-assumes-bit-reproducible-compression)

### 6.2 Everything that could vary is pinned

The checkpoint MUST record: `blob_salt`, `blob_id`, `blob_counter`, `key_generation`, segmentation profile and parameters, compression profile **and codec version**, and encryption profile. For a format-2 data blob it MUST additionally record the blob's **content key** (§2.1) — resume authenticates the spooled records, and for a sealed blob only that key can. For a **format-3** data blob it records the blob's **record-key seed** instead ([03 §5.4](03-keys.md#54-format-v3-the-key-is-the-records)): each record's content key is derived from the seed and the record's object identifier, so the resume walk re-derives every key it needs from the sidecar and the headers, and no key per record is ever written down. It MUST NOT record a stamp-12 blob's key agreement (§2.2): the walk needs none, since it opens the records with the keys the seed derives and never opens a share, and a writer resumed over a stamp-12 spool MUST make a fresh agreement for the records it seals after resuming. The records spooled before keep the shares they were sealed with. A format-9 header states no plaintext length, so the walk takes each record's from the payload it opens to prove the tag — the stored length, or the content size the record's frame states — and restarts on a payload that states none. The checkpoint lives in the writer's owner-only state directory, on the machine that holds the same bytes as plaintext files, and is destroyed at seal (ADR-0042 §3).

On resume, a writer MUST compare each against its current configuration. **Any mismatch forces a restart**, not a resume. A restarted blob draws a fresh `blob_salt` and is therefore a different key, so ordinals beginning again at zero reuse nothing.

Restart is always the safe failure. A writer in any doubt MUST restart.

### 6.3 Resume and restart

| Path | Behaviour | Safety |
|------|-----------|--------|
| **Resume** | Re-emit checkpointed sealed bytes, continue from the next ordinal | Byte-identical to the interrupted blob |
| **Restart** | Discard the spool, draw a new `blob_salt`, begin at ordinal 0 | Different key; no nonce reuse |

A partial spool MUST NOT be uploaded under any circumstances.

## 7 Publication

A sealed blob is uploaded under `/blobs/<class>/<shard>/<store-blob-key>`.

Uploading a blob is **not** publication. The blob is not referenced by anything until its index delta is published ([07](07-index.md)), and it is not reachable from a snapshot until the snapshot manifest is published. During that window it is protected from garbage collection by the write-intent journal record that named it before it was created ([08](08-journal.md)).

Where the store offers conditional create, a writer SHOULD use it. Where it does not, uniqueness of the writer-allocated blob identifier prevents collision — which is why the format does not require conditional create for correctness.

## 8 Verification

| Level | Cost | Establishes |
|-------|------|-------------|
| Locator + footer | 2 range reads | The blob is structurally intact and its record table authentic |
| Footer + digest | Whole blob | Nothing has been altered since sealing |
| Every record | Whole blob + decryption | Every record is authentic and its content identifier is truthful |

Routine verification uses the first. Replication receipts use the second. A full check uses the third.

---

**Previous:** [04 — Records](04-record.md) · **Next:** [06 — Manifests](06-manifests.md)
