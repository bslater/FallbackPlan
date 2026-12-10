# 10 — Compression

**Normative.** Derived from [`02-repository-format.md` §4](../../docs/architecture/02-repository-format.md#4-compression).

---

## 1 Profiles

| Profile | Value | Codec |
|---------|-------|-------|
| `none` | `0x0000` | Stored uncompressed |
| `zstd-v1` | `0x0001` | Zstandard, [RFC 8878](https://www.rfc-editor.org/rfc/rfc8878) frame format |
| `zstd-padme-v1` | `0x0002` | One Zstandard frame after a skippable frame of zero padding, its stored length padded to a Padmé length (§4.2) |

The profile is recorded **per record** ([04 §2](04-record.md#2-framing)), not per repository or per file. A single blob may hold records under both, and a reader never has to guess.

## 2 Ordering

**Compression happens before encryption.** Always, and there is no configuration that reverses it.

Encrypted output is indistinguishable from random, so compressing after encrypting saves nothing while costing CPU. The ordering is therefore forced, not chosen.

It has a consequence worth stating plainly rather than burying: because stored lengths reflect compressed sizes, they leak information about content. Compressed size fingerprints file types and, for some inputs, individual files. A store operator sees this legitimately — it is not a leak through a mistake, it is the price of compressing at all. → [T-11](../../docs/threat-model.md#t-11-metadata-side-channels)

An optional record-padding policy for high-sensitivity backup sets is under consideration ([Q10](../../docs/open-questions.md#q10--padding-policy)); it is not part of the format.

> **Corrected 2026-12.** This paragraph said that disabling compression for a backup set removes the length channel entirely. It does not. A record's cleartext header states the plaintext length of what it holds ([04 §2](04-record.md#2-framing)), and with compression off the stored length equals it, so a store reads each segment's exact plaintext length either way. Disabling compression removes only what compressed sizes add to that: which segments compressed, and by how much. Whether the header should stop stating the length is [Q29](../../docs/open-questions.md#q29--should-a-records-header-state-its-plaintext-length).
>
> **Format 9 (2026-12).** From format 9 a record's header states no plaintext length ([ADR-0223](../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md)), so a store reads only stored lengths: a compressed record's compressed size, and an uncompressed record's plaintext length, which its stored length is. Disabling compression at format 9 therefore states every segment's plaintext length again, through the stored length; it does not hide it.

## 3 The storage threshold

A segment is stored **uncompressed** when compression saves less than the configured fraction of its plaintext length.

```text
store compressed   iff   compressed_length <= logical_length × (1000 − threshold_permille) / 1000
```

| Parameter | Default |
|-----------|---------|
| `compression_threshold_permille` | 50 (5%) |

The threshold is recorded in the policy manifest ([06 §7](06-manifests.md#7-policy-manifest)) so a snapshot can always report the setting it was captured under.

The reason for a threshold rather than "compress if smaller": a segment that compresses by 0.3% costs decompression CPU on every read, forever, to save almost nothing. Incompressible data — already-compressed media, encrypted files, random blobs — is a large fraction of most real backup sets, and paying for it twice is a real cost.

Recording the choice per record means a benchmark can measure how often the threshold fires, rather than the setting being an untested guess.

## 4 Zstandard parameters

| Parameter | Default | Range |
|-----------|---------|-------|
| Compression level | 3 | 1 – 19 |
| Window log | Bounded to the segment size | — |
| Dictionary | None in v1 | — |

Level 3 is the default because this runs continuously in the background on consumer hardware, where a level that halves throughput to gain a few percent is the wrong trade. Levels above 19 (`--ultra`) are not permitted: their memory requirements are unbounded relative to segment size, which conflicts with the bounded-memory guarantee.

Dictionaries are excluded from v1. They would improve the ratio on many small similar files, and they introduce a shared object that every record referencing it depends on — a new failure mode and a new lifecycle. If added, it will be as a new profile.

### 4.1 Frame requirements

A writer MUST emit a single standard Zstandard frame per record. It MUST NOT use skippable frames, multi-frame concatenation, or the raw block format.

A reader MUST enforce a decompressed-size limit equal to the record's `logical_length` and MUST refuse a frame that attempts to exceed it. A decompressor that trusts the frame's declared content size is a decompression-bomb vulnerability, and repository objects come from parties this format does not trust. → [00 §8](00-conventions.md#8-lengths-and-limits), [T-7](../../docs/threat-model.md#t-7-malicious-or-malformed-protocol-input)

A writer MUST state the frame's content size (the frame header's `Frame_Content_Size`, RFC 8878 §3.1.1.1). A format-9 record's header states no plaintext length ([04 §2.1](04-record.md#21-field-constraints)), and a reader holding only the record's span takes the limit from the frame instead, once the AEAD has opened it — so the frame's declared size is then the writer's word, authenticated, rather than an attacker's. Such a reader MUST refuse a frame that states no content size, MUST check the stated size against the 64 MiB limit before allocating, and MUST still refuse a frame that produces any other number of bytes. A reader holding the footer uses the record table's `logical_length` ([05 §3.1](05-blob.md#31-record-table)) as before.

### 4.2 Padded records (`zstd-padme-v1`)

A format-10 writer ([00 §5](00-conventions.md#5-versioning-and-feature-negotiation)) stores every record it frames in a blob — of either class — under `zstd-padme-v1`, so that a store reading a record's stored length learns its length only to within a Padmé length ([ADR-0224](../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md); [T-11](../../docs/threat-model.md#t-11-metadata-side-channels)). Its payload is:

```
[ skippable frame: magic 0x184D2A50 (u32 LE) | size (u32 LE) | size zero bytes ]   — absent when no padding is needed
[ one Zstandard frame, stating its content size ]
```

**The frame.** A record whose content the storage threshold (§3) stores compressed keeps the frame §4.1 describes. One whose content is stored as it is is framed **raw**: one single-segment frame (`Single_Segment_flag` set, no checksum, no dictionary), whose `Frame_Content_Size` field is the smallest that states the length — one byte to 255, two to 65 791, four beyond — followed by `Raw_Block`s of at most 128 KiB, the last flagged. Either way the frame states its content size, which is where a read by span takes the record's length (§4.1).

**Padmé.** The Padmé length of `L` keeps its top ⌊log₂ ⌊log₂ L⌋⌋ + 1 bits and rounds the rest up (`L` ≤ 2 is its own):

```
E = ⌊log₂ L⌋;  S = ⌊log₂ E⌋ + 1;  mask = 2^(E − S) − 1;  Padmé(L) = (L + mask) AND NOT mask
```

**The stored length** of a frame of `f` bytes is `f` when `Padmé(f) = f`, and otherwise `Padmé(f + 8)`, which leaves room for a skippable frame's eight-byte header. The padding is one skippable frame filling the difference, with magic `0x184D2A50` and every byte after its header zero. A record whose stored length would pass 64 MiB ([00 §8](00-conventions.md#8-lengths-and-limits)) is not padded and is stored as §4.1 or `none` would store it.

**What stays as it is.** A record whose content is stored as it is and whose length is a power of two of at least 64 KiB — every full `fixed-v1` segment ([09 §2.2](09-segmentation.md#22-parameters)) — is stored under `none`: every such record already has that length, and framing would carry it to the next Padmé length. Standalone records ([04](04-record.md)) are not padded.

A reader of a `zstd-padme-v1` record:

1. MUST refuse a payload that begins with a skippable frame whose magic is not `0x184D2A50`, whose size runs past the payload, or whose padding is not all zero;
2. MUST refuse a payload whose length is not the stored length the rule above gives for the frame that follows its padding — padding where the rule gives none, none where it gives some, or any other amount;
3. decompresses the frame as §4.1 requires, taking the record's length from the footer or, by span, from the frame's content size.

> **2026-12 ([ADR-0224](../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md) Amendment 1).** A raw frame of exactly the shape above, stating the record's length and ending where the payload does, decompresses to its blocks' content laid end to end. A reader may copy that content out instead of running a decoder over it, and decode every other frame. Nothing a writer emits changes.

A conforming writer has one answer for each frame, so a payload that differs from it was not written by one. Padding is inside the ciphertext, so a store sees only the padded length; the compression profile in the cleartext header says that a record is padded, not how long it is.

## 5 Codec version pinning

**A blob's spool checkpoint MUST record the exact Zstandard library version used to produce its records** ([05 §6.2](05-blob.md#62-everything-that-could-vary-is-pinned)).

Zstandard is deterministic for a given library version and parameter set. It offers **no guarantee across versions** — compressors change output when internal heuristics are tuned, and that is normal, permitted behaviour on their part.

The consequence for this format is severe and non-obvious. If a resumed blob recompressed its records, an agent that crashed, was upgraded, and resumed would produce different compressed bytes and encrypt them under an already-used `(blob_key, ordinal)` pair. That is nonce reuse: XOR leakage plus recovery of the GHASH authentication subkey, after which arbitrary records in that blob can be forged.

Two rules prevent it, and an implementation needs both:

1. The spool checkpoint stores **sealed record bytes**, so resume re-emits rather than recomputes.
2. A codec version mismatch on resume **forces a restart**, which draws a fresh salt and is therefore safe.

→ [PT-1](../../docs/review/2026-08-fix-pressure-test.md#pt-1--c2s-resume-guarantee-silently-assumes-bit-reproducible-compression), [ADR-0005](../../docs/adr/0005-aead-suite-and-nonce-construction.md)

This is the only place in the format where a third-party library's version affects correctness rather than merely performance, which is why it is called out twice.

## 6 Metadata records

Metadata records — manifests, index deltas, checkpoints, journal records — follow the same rules and the same threshold.

CBOR metadata compresses well, so the threshold rarely fires for it. The behaviour is deliberately identical rather than special-cased: one compression path is one path to test, and metadata is not important enough to justify a second.

## 7 Test vectors

Threshold decisions for compressible, marginally compressible, and incompressible inputs are in [`conformance/vectors/compression.json`](conformance/vectors/compression.json), expressed as plaintext lengths, compressed lengths, and the expected profile.

The vectors deliberately test the **decision**, not the compressed bytes. Compressed output is not reproducible across Zstandard versions — that is the whole point of §5 — so a vector asserting exact compressed bytes would fail on a different library version and would be asserting the wrong thing.

---

**Previous:** [09 — Segmentation](09-segmentation.md) · **Next:** [11 — Lifecycle objects](11-lifecycle-objects.md)
