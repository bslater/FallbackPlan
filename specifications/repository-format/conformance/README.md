# Conformance suite

Test vectors for the [FallbackPlan repository format](../README.md).

---

## Running

```bash
# Regenerate the vectors
python3 generate.py

# Verify committed vectors match freshly computed ones (CI)
python3 generate.py --check
```

The generator depends on nothing but the Python standard library. That is deliberate: an implementer must be able to reproduce these values without installing anything and without trusting the reference implementation.

`generate.py` validates its own HKDF implementation against [RFC 5869](https://www.rfc-editor.org/rfc/rfc5869) test case 1 on every run. If that check fails the script exits non-zero and writes nothing, because every derived vector in the suite would be wrong.

## What this suite does and does not establish

**Read this before treating a passing run as evidence of anything.** A conformance suite that overstates its own authority is worse than a small one, because it stops people looking for the gaps.

| Vector group | Independently derived? | What a pass means |
|---|---|---|
| [`identifiers.json`](vectors/identifiers.json) | ✅ Yes | Your content and object identifiers match |
| [`records.json`](vectors/records.json) | ✅ Yes | Your nonce and AAD construction match — record **and** footer AAD, as bytes |
| [`records-v3.json`](vectors/records-v3.json) | ✅ Yes | Your **format-3** record key derivation ([03 §5.4](../03-keys.md#54-format-v3-the-key-is-the-records)), its separation by object and type, the 51-byte AAD ([04 §4](../04-record.md#4-associated-data)) and the writer's seed derivation match — the same record as `records.json`, under the other format |
| [`records-v9.json`](vectors/records-v9.json) | ✅ Yes | Your **format-9** header — the same record as `records-v3.json`, `logical_length` zero under a stamp of 9 — each container's refusal of the other's header, the 51-byte AAD under the stamp 9 ([04 §2.1](../04-record.md#21-field-constraints), [04 §4](../04-record.md#4-associated-data)), and the content size each committed Zstandard frame header states, or none ([10 §4.1](../10-compression.md#41-frame-requirements)) |
| [`records-v10.json`](vectors/records-v10.json) | ✅ Yes | Your **format-10** padding — Padmé and the padded-length rule, raw frames byte for byte, a padded payload and one already on its length, five mutations a reader refuses, and a padded record's header in the container that allows it and the one that refuses it ([10 §4.2](../10-compression.md#42-padded-records-zstd-padme-v1), [04 §2.1](../04-record.md#21-field-constraints)) |
| [`records-v12.json`](vectors/records-v12.json) | ✅ Yes | Your **format-12** share ([05 §2.2](../05-blob.md#22-format-v3-data-blobs-the-sealed-record-key)): one X25519 agreement from a pinned ephemeral scalar against the conformance root's sealing key, from both sides; two records' content keys from `records-v3.json`'s seed; each record's wrapping key with `"fbp/seal-record/v12" ‖ object_id` as the HKDF info, apart from the other's and from formats 3 to 11's key from the same agreement; each share's 48-byte associated data and each record's 51-byte associated data under the stamp 12; and the refusals a reader makes of a share for another object, another repository or the other derivation, and a writer of a second record of one object under one agreement. The AES-256-GCM seal that completes each share is `aes-gcm.json`'s, which pins both shares whole |
| [`merkle.json`](vectors/merkle.json) | ✅ Yes | Your Merkle commitment over a blob's sealed bytes ([05 §5.2](../05-blob.md#52-the-merkle-commitment)) matches: the RFC 6962 leaf and node prefixes, the split that is the largest power of two below the leaf count and never a halving, the length bound on the published root, every pinned tree shape, and every authentication path over a preimage the reader rebuilds for itself |
| [`segmentation.json`](vectors/segmentation.json) | ✅ Yes | Your `fixed-v1` **and** `cdc-v1` boundaries match — the Rabin polynomial, tables, and boundary cases are computed here from the ADR-0023 rule |
| [`compression.json`](vectors/compression.json) | ✅ Yes | Your threshold decisions match |
| [`aes-gcm.json`](vectors/aes-gcm.json) | ❌ **No** — pinned constants, provenance per case | You use AES-256-GCM correctly, including AAD absorption over the format's real 55-byte AAD and the format-3 51-byte AAD, and you seal format 12's two shares byte for byte, each 80-byte share pinned whole — see the note below |
| [`argon2id.json`](vectors/argon2id.json) | ❌ **No** — pinned from two agreeing implementations | Your Argon2id matches both reference implementations at the mandated minimum parameters |
| [`ed25519.json`](vectors/ed25519.json) | ✅ Yes | Your Ed25519 treats the derived 32 bytes as an RFC 8032 §5.1.5 **seed** ([ADR-0020](../../../docs/adr/0020-ed25519-signing-key-semantics.md)) and reproduces the RFC §7.1 vectors — computed by a pure-Python RFC 8032 implementation in the generator, gated by those published vectors on every run |
| [`write-only.json`](vectors/write-only.json) | ✅ Yes | Your derivation tree ([03 §9](../03-keys.md#9-write-only-repositories-format-v2)), per-blob key and domain separation ([03 §5](../03-keys.md)), and sealed-content-key key agreement match — X25519 computed by a pure-Python RFC 7748 implementation in the generator, gated by the RFC's §5.2 and §6.1 vectors on every run; the pinned root stands in for Argon2id exactly as `argon2id.json` does, and the final AES-256-GCM seal follows `aes-gcm.json`'s posture. Every other group that needs a key derives from this file's root, so the files cannot drift from each other |
| [`tombstones.json`](vectors/tombstones.json) | ✅ Yes | Your tombstone ([11 §3](../11-lifecycle-objects.md#3-tombstone)) encodes as the format's does: the canonical prefix a signature covers, the stored form with the signature at key 8, and a case for every reason in the closed vocabulary, `requested` among them, each signed under the conformance root's generation-0 reclaim key ([ADR-0055](../../../docs/adr/0055-reclaim-authority.md)). You refuse an unassigned reason, a request that names anything but a snapshot manifest, and an identifier whose width disagrees with its type |
| **AEAD record ciphertexts** | ❌ **Not present** | — |

"Independently derived" means computed here from published algorithms using standard-library primitives, with no input from the reference implementation. You can reproduce them in any language. Each file carries the flag as `independently_derived`, and `VectorFileTests` asserts the flag **per file against what the content actually is** — an earlier revision asserted `true` for every file, including one whose values the generator cannot compute, which was precisely the overstatement the flag exists to prevent.

The two ❌ groups exist because the generator's stdlib-only rule cuts both ways: AES-GCM and Argon2id cannot be computed from the Python standard library, so those values are pinned constants whose provenance is declared per case, and their correctness is re-verified against real implementations on every CI run (`CryptographicPrimitiveTests` against the platform `AesGcm`; `Argon2idCrossVerificationTests` against **both** Bodu and Konscious).

### The gap: AEAD record ciphertexts

There are no vectors asserting the exact ciphertext of an encrypted record. This is a real gap and it is stated rather than papered over.

Producing them requires an AES-GCM implementation, which the standard library does not provide. The options were:

1. **Generate them from the reference .NET implementation.** They would then be self-certifying — they would prove a future build matches today's build, and nothing about whether either matches the specification. A second implementer reproducing them would be reproducing our behaviour, not verifying our correctness.
2. **Add a third-party dependency to the generator.** That would make the vectors non-reproducible for anyone who cannot install it, undermining the reason the generator has no dependencies.
3. **Omit them and say so.**

Option 3 was chosen. What covers the gap instead:

- **`aes-gcm.json`** proves the primitive is used correctly, with the caveat in the next section.
- **`records.json`** pins the nonce and AAD construction exactly. Given a correct AES-GCM and the right nonce and AAD, the ciphertext follows.
- **The freeze-gate independent reader** is what actually validates the framing. A reader written from the specification alone, by an author who did not write the format, in a different language, is the only thing that proves the specification is unambiguous. Self-generated vectors catch regressions; they cannot catch a specification that is wrong in the same way the implementation is.

Option 1 remains available later as a *regression* suite, clearly labelled as such. It must never be presented as conformance evidence.

### A correction worth recording

An earlier revision of `nist-gcm.json` carried two cases and claimed both were NIST CAVP vectors. The second was written from memory rather than obtained, and it was wrong — `CryptographicPrimitiveTests` caught it the first time it ran against a real AES-GCM implementation.

It has been **removed rather than replaced with another remembered value**, and the file renamed to `aes-gcm.json` because the NIST claim could not be substantiated here.

The surviving case verifies against the platform implementation, so its correctness as an AES-256-GCM triple is established. Its provenance as a CAVP vector is asserted from memory and could not be re-fetched — `csrc.nist.gov` and `raw.githubusercontent.com` are both unreachable from the environment these vectors were generated in. The file marks this with `provenance_reverified: false`.

A second case was later added because the surviving CAVP case is empty-plaintext, empty-AAD — it proves nothing about AAD absorption, the one property the record format leans on (04 §4). The new case uses the format's **real construction** — the `write-only.json` blob key, ordinal 47's nonce and its 55-byte AAD from `records.json` — and was computed **once with the platform `AesGcm` and pinned** (and re-pinned the same way when format v1 was withdrawn and the suite re-rooted on the format-2 tree). Its provenance field says exactly that: it is a *regression* vector proving a future implementation matches the platform over the format's exact inputs, not conformance evidence that either matches the specification. It was not remembered; it was computed, which is the difference that matters here. A third case does the same for the **format-3** construction — `records-v3.json`'s object-scoped record key, its fixed vector nonce and its 51-byte AAD — computed once with an independent AES-256-GCM (Node's `crypto`, OpenSSL underneath) rather than the platform's, and pinned under the same regression-not-conformance posture.

**To expand this set properly:** fetch `gcmEncryptExtIV256` from the NIST CAVP archive and add cases from it. Do not add remembered values — that is what produced the defect.

This is recorded rather than quietly fixed because a conformance suite's value is entirely in whether its claims can be trusted, and a suite that has silently corrected a fabricated vector is indistinguishable from one that has not.

## What a conforming reader must demonstrate

Passing these vectors is necessary and not sufficient. A reader claiming conformance should also demonstrate:

1. **Refusal, not guessing.** Given a repository whose `required_features` contains an unknown identifier, it refuses and names the identifier. Given an unknown profile in an object it must interpret, it refuses.
2. **Deterministic CBOR enforcement.** It rejects non-canonical CBOR — indefinite lengths, non-shortest integers, unsorted or duplicate map keys — rather than accepting it leniently.
3. **Content verification after decryption.** It verifies that the decrypted plaintext hashes to the content identifier implied by the object identifier, not merely that the AEAD tag validates. A record can be perfectly authentic and still carry a false identifier ([04 §6](../04-record.md#6-reading-a-record)).
4. **Localised corruption.** A record with a bad tag affects only that record; every other record in the same blob remains readable.
5. **Bounds enforcement before allocation.** It validates lengths against [00 §8](../00-conventions.md#8-lengths-and-limits) before allocating.
6. **Footer-only recovery.** It can locate, decrypt and verify every record in a blob given the blob and the repository keys alone, with no index.
7. **Index precedence.** Given two entries for one object identifier, it honours the higher generation, and treats a supersession as ordered rather than commutative ([07 §3](../07-index.md#3-precedence)).
8. **Whole-file verification.** It verifies the reassembled file against `whole_file_hash`, and reports failure rather than emitting a partial file.

## Cross-implementation verification

One primitive this format needs has no platform implementation, so it comes from a third party and does not inherit the platform's audit posture ([03 §6.1](../03-keys.md#61-where-each-primitive-comes-from)). CI checks it against a second independent implementation:

| Primitive | Second implementation | Result |
|-----------|----------------------|--------|
| **Argon2id** | Konscious (test-only dependency, never shipped) | Bit-identical across the parameter range, including the mandated minimums — and both reproduce the committed [`argon2id.json`](vectors/argon2id.json) vector on every run. The two differ only in refusing versus accepting an empty password — an API-boundary policy difference, not an algorithmic one, and the reason [03 §2.1](../03-keys.md#21-the-passphrase-is-constrained-too-and-the-primitive-will-not-do-it-for-you) now exists. |

**XChaCha20-Poly1305 had no second implementation, and that is why it is no longer in the format.** The profile was withdrawn before the freeze rather than shipped unverified: an AEAD defect is discovered inside bytes the user already stored, and a format version can add a profile but cannot un-admit one that written repositories depend on ([Q12](../../../docs/open-questions.md#closed), [03 §6.1](../03-keys.md#61-where-each-primitive-comes-from)). The table above is the standard it failed to meet, not a list it is missing from.

Cross-verification is not an audit. It establishes that two people did not make the same mistake; it does not establish that either is correct. The external cryptographic review required before the first beta must cover Argon2id specifically.

## Fixtures

The vectors here cover algorithms and encodings. **Fixture repositories** — complete small repositories with known content — live in [`fixtures/`](fixtures/README.md). There is one per writable format version, each holding the same six objects over the same deterministic file.

`fixture-repository-v2` is a committed write-only repository (ADR-0042; descriptor, blobs, standalone snapshot, index delta, journal): sealing is randomised by design so it is not byte-regenerated — instead every run re-proves its read contract (structure with the write bundle, `ContentSealed` without a grant, byte-identical restore with the derived authority).

`fixture-repository-v3` is the same repository at **format 3** (ADR-0052 Amendment 1). Its descriptor declares `relocatable-records` as required, so a reader that does not implement the feature must refuse it by name rather than misread it; its data blob's envelope carries no sealed share, because each record carries one in its own prefix; and its metadata blobs are stamped 3 where format 2 stamps them 1. It holds the same read contract, plus one only frozen bytes can establish: a data record lifted verbatim out of that blob, appended into a blob written later by a different writer under a different salt at a different ordinal, still opens.

`fixture-repository-v4` is the same repository at **format 4** (ADR-0096). Everything sealed in it is format 3's and stamped 3. Its descriptor declares `index-generations` beside `relocatable-records` as required, and its one delta carries key 12, `index_generation`, at 1 ([07 §2.4](../07-index.md#24-index-generation)). It holds the same read contract, plus the rank: every entry it resolves ranks at index generation 1.

`fixture-repository-v5` is the same repository at **format 5** (ADR-0097), plus a seventh object: a checkpoint at sequence 7 carrying the one delta's stored bytes at key 10 ([07 §5.1](../07-index.md#51-carried-deltas)). Its descriptor declares `delta-checkpoints` beside `index-generations` and `relocatable-records`. It holds the same read contract, plus the checkpoint's: a load reads the delta from the checkpoint and fetches none, and reaches the same index with the delta gone from its key.

`fixture-repository-v6` is the same repository at **format 6** (ADR-0184). Its index is format 5's, its delta carried in a checkpoint, and everything sealed in it is format 3's, stamped 3. Its descriptor declares `file-flags-and-link-forms` beside the three features before it. Its tree holds a second entry, a junction: a link whose manifest carries key 14, `link_form`, naming it a mount point ([06 §4](../06-manifests.md#4-file-version-manifest)). The file's manifest keeps the no-dump flag in metadata key 11, `file_flags` ([06 §4.1](../06-manifests.md#41-metadata-map)). It holds the same read contract, plus the two keys: each manifest decodes with what it keeps, and the file restores byte for byte.

`fixture-repository-v7` is the same repository at **format 7** (ADR-0197). Its manifests are format 6's, its index format 5's, its delta carried in a checkpoint, and everything sealed in it is format 3's, stamped 3. Its descriptor declares `stand-in-failures` beside the four features before it. Its snapshot is partial, and its error manifest's one failure names `fixture.bin`, which the tree still holds, and carries key 4, `stands_in`, saying that what stands there is what the snapshot before held ([06 §8.1](../06-manifests.md#81-failure-entry)). It holds the same read contract, plus the key: the failure decodes with what it says, and the file restores byte for byte.

`fixture-repository-v8` is the same repository at **format 8** (ADR-0202). Its failure is format 7's, its other manifests format 6's, its index format 5's, its delta carried in a checkpoint, and everything sealed in it is format 3's, stamped 3. Its descriptor declares `reference-runs` beside the five features before it. Its tree holds a third entry, `fixture-runs.bin`, a file whose manifest lists two reference runs in key 15 and holds no reference of its own ([06 §4](../06-manifests.md#4-file-version-manifest), [06 §4.4](../06-manifests.md#44-reference-runs)): the first holds the file's first segment and 262 143 one-byte holes, which is full, and the second its second segment, ending at the file's length. Both segments are `fixture.bin`'s. It holds the same read contract, plus the runs: each decodes, they follow one another as 06 §4.4 requires, and the file they describe restores byte for byte.

`fixture-repository-v9` is the same repository at **format 9** (ADR-0223). Every blob is stamped 9 and no record's header states its plaintext length; its metadata records are compressed where it saves, so a compressed record's length is stated only by the footer and by its own Zstandard frame, and its file's segments, which do not compress, are stored as they are. Its descriptor declares `unstated-record-lengths` beside the six features before it. It holds format 8's read contract, plus every record read by its span alone with its length taken from what it holds.

`fixture-repository-v10` is the same repository at **format 10** (ADR-0224). Every record is stored under `zstd-padme-v1` at its frame's Padmé length — the metadata records compressed and padded, `fixture.bin`'s last segment framed raw and padded — except its three full 64 KiB segments, left as they are. Its blobs are stamped 9 and its descriptor declares `padded-records` beside the seven features before it. It holds format 9's read contract, plus every padded record at a Padmé length and read by its span alone through its padding.

`fixture-repository-v11` is the same repository at **format 11** (ADR-0234). Its records are padded and its blobs stamped 9, as format 10's are. Its file, `fixture.bin`, carries a Linux access ACL in `system.posix_acl_access` granting uid 1001 and gid 1002 read by named-user and named-group entries, and its root tree carries key 6, `account_names`, naming them `[1, 1001, "fixture-user"]` and `[2, 1002, "fixture-group"]` ([06 §5.1](../06-manifests.md#51-account-names)). Its descriptor declares `account-names` beside the eight features before it. It holds format 10's read contract, plus the names: the tree names exactly the numbers its entries' ACLs grant, in key 6's order, and a reader on another machine that finds `fixture-user` and `fixture-group` there under other numbers translates the ACL into one granting those.

`fixture-repository-v12` is the same repository at **format 12** (ADR-0235). Its data blob is stamped 12, and its writer sealed every record's key under one key agreement, each record's wrapping key derived with its object ([05 §2.2](../05-blob.md#22-format-v3-data-blobs-the-sealed-record-key)), so the shares of its four data records carry one ephemeral public key. Its metadata blob keeps stamp 9. Everything else is format 11's, and its descriptor declares `blob-sealing-agreements` beside the nine features before it. It holds format 11's read contract, plus the shares: each opens by format 12's derivation with its own object, and by no other derivation and for no other object.

A format-1 fixture with byte-identical regeneration existed while format v1 did; it was withdrawn with the format, before any freeze.

Fixtures containing user data are never committed. Everything in this suite is synthetic and constant.

## Known gaps

Recorded so they are visible rather than discovered:

| Gap | Blocked on |
|-----|-----------|
| AEAD record ciphertext vectors | See above — deliberate. One platform-derived *regression* case now exists in `aes-gcm.json`, labelled as such; it is not conformance evidence |
| Confirmed-provenance AES-GCM known-answer tests | NIST CAVP archive unreachable from this environment |
| **XChaCha20-Poly1305 cross-verification** | No second implementation available to check against — unlike Argon2id, which is cross-verified on every CI run |
| Negative vectors (rejection cases) | Fixture territory — e.g. a non-power-of-two `fixed-v1` segment size ([09 §2.2](../09-segmentation.md#22-parameters)) MUST be rejected, but every committed case happens to use a conforming size, so a non-enforcing implementation passes today |
| Corruption-injected fixtures | `fixture-repository-v2` is the intact baseline; committed pre-corrupted variants (each damage class as frozen bytes) remain future work — today corruption is injected at test time by the F2 harness |
| Byte-identical fixture regeneration | Every committed fixture freezes a read contract, not bytes: `fixture-repository-v2`'s sealing draws a fresh content key and ephemeral share per blob by design, and `fixture-repository-v3` is further from regeneration rather than closer, since a format-3 record draws a fresh nonce and a fresh share each; `fixture-repository-v4`'s and `fixture-repository-v5`'s records are format 3's and are no closer. The format-1 fixture that was regenerated byte-for-byte went with format v1 |

## Reporting a defect

If you cannot implement something from the specification, or these vectors disagree with a plain reading of it, that is a defect in the specification rather than in your reading. The specification is required to be implementable by someone who has never seen the reference implementation — please report it.
