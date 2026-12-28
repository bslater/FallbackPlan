# ADR-0250 — The every-record level reads each blob once and checks its digest

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-VER-004 (full verification on demand reports per-object results), FR-WOR-003 (structural verification works without the passphrase)
**Related:** [specification 05 §8](../../specifications/repository-format/05-blob.md#8-verification) (the three levels), [ADR-0042](0042-write-only-repositories.md) §7 (what a holder without the private key can verify), [ADR-0249](0249-a-verify-sweep-checks-eight-blobs-at-a-time.md) (the sweep, whose What remains named this), [ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md) (records read from a run of their blob that a caller already holds)

**Built:**
- The levels: `Repository/VerifyEngine`. At the digest level and the every-record level it reads each blob once, front to back, and checks the blob against the digest its locator carries. At the every-record level it verifies each record from its bytes as they pass.
- The framing check for a record the engine cannot open: `Repository.Packing/BlobReader`.
- The tests:
  - `Repository.Tests/VerifyEveryRecordTests`. At the every-record level, a byte changed inside a sealed record fails its blob, as it does at the digest level. A sealed record whose header disagrees with the footer is named by its offset. A changed digest fails a data blob and a metadata blob alike. A damaged record that would open is named before the digest is judged. Both levels read each blob once after opening it, and count every record verified or sealed. A blob gone once it was opened fails at both levels, naming what the store answered.
  - `Cli.Tests/WriteOnlyCommandTests`: direct mode's `verify` and `check` at the records level name a data blob one byte of whose sealed records changed.

---

## Context

Specification 05 §8 states three levels of verifying a blob. The second reads the whole blob and establishes that nothing has been altered since sealing. The third costs the whole blob and decryption, and establishes that every record is authentic and its content identifier truthful. [ADR-0042](0042-write-only-repositories.md) §7 says what is left to a holder without the private key: structural verification (locator, footer, ciphertext digest) remains, and content checks answer that they need a restore grant rather than failing or silently passing.

The engine's third level read each record on its own and none of the blob around them. A reader that holds no key for a record's content answers that it is sealed before reading anything. The sweep opens records with the repository's own keys, which open every metadata record and no data record. So each data record was counted sealed with none of its bytes read, and the level never read the blob's digest. At the third level a data blob had only the checks the first level makes: its locator, footer and envelope. So `verify --level records` passed a byte changed inside a sealed record, which `--level digest` found. It also passed a byte changed in the digest a locator carries, for every blob.

The second level read the blob, then its locator again: one request more a blob than the digest needs.

## Decision

1. **The every-record level establishes what the digest level does.** Both read each blob once, from its first byte to its last. They hash the digest's preimage as it passes and take the locator from the last 16 bytes, and a blob whose bytes do not hash to the digest its locator carries fails.
2. **Records are verified from the bytes as they pass.** At the every-record level each record's bytes are handed to the reader as a run of the blob it already holds ([ADR-0210](0210-a-forensic-walk-reads-a-folders-file-manifests-in-runs.md)). The reader checks them exactly as it checks a read of their own. One array, as long as the longest record, holds each in turn. The pass cannot hold a record that starts before the bytes still to come, ends past the preimage, or is stored longer than any record may be. Such a record is read on its own, with that read's guards.
3. **A sealed record's framing is checked.** A record the engine cannot open gets the checks every record read begins with that need no key: its profiles, its length, and its header against the footer's entry (`BlobReader.CheckFramingAsync`). If that fails, the record is named by its offset, as a damaged record that would open is. If it passes, its content is still answered as needing a restore grant.
4. **Records first, then the digest.** A record's finding says where the damage is. So the level answers with the first record that fails, and with the digest only when every record passed.
5. **A blob gone once it was opened is answered, not thrown.** A sweep beside a collection can find a blob gone between opening it and reading it whole. That blob fails, naming what the store answered, as a blob that does not open fails at the first level. The digest level dereferenced the read it was refused, and threw.
6. **A sound blob's answer is unchanged.** Each level counts the same records as verified and as sealed, and says what it said.

## Consequences

- The measurement swept 21 blobs, eight at a time, through a 30 ms round trip: 20 data blobs whose records are sealed, and one metadata blob of 14 records. Each sweep ran three times, and the whole measurement twice:

  | Level | Requests before → after | Time before | Time after |
  |---|---|---|---|
  | locator and footer | 63 → 63 | 318–323 ms | 319–323 ms |
  | digest | 105 → 84 | 509–515 ms | 415–417 ms |
  | every record | 77 → 84 | 764–772 ms | 415–423 ms |

  The every-record level now reads the 20 data blobs, where it read none of their records. It reads the metadata blob's 14 records in one request rather than 14.
- The every-record level reads every byte of every blob, as specification 05 §8 states it does. For a blob whose records open it also decrypts each one.
- What a verification holds at once is unchanged at the digest level: one 64 KiB buffer. At the every-record level it holds that buffer and one record's bytes, as before. Eight at once ([ADR-0249](0249-a-verify-sweep-checks-eight-blobs-at-a-time.md)) hold at most eight records.
- The read-back and repair paths verify at the digest level, so each makes one request fewer a blob and checks the same bytes.

## Alternatives considered

- **Reading the digest in a second read after the records.** It would find the same damage, but read every record twice.
- **Checking the digest only for a blob with a sealed record.** A blob whose records all open would have its locator's digest unchecked, and the third level would not establish what the second does.
- **Checking a sealed record's framing with a read of its own.** That is one request for each record, which is what made the third level slow for a metadata blob.

## What remains

- Direct mode derives a restore grant from the passphrase, but its sweep opens records with the repository's own keys. So a data record's content is answered there too as needing a grant ([ADR-0042](0042-write-only-repositories.md) §7). Whether the command line's records-level sweep should open sealed content with the grant it already holds is a decision of its own.
- A blob's records are still decrypted one after another.

| Mutant | Tests red |
|---|---|
| the every-record level skips the digest | 5 |
| a sealed record's framing unchecked | 1 |
| the framing check always answers sound | 1 |
| records read on their own, not from the pass | 1 |
| the digest judged before the records | 2 |
| the locator read on its own | 1 |
| the whole read's answer unchecked | 2 |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | The digest and every-record levels read each blob once and check its digest; the every-record level verifies each record from the bytes as they pass and checks a sealed record's framing against the footer. Through a 30 ms round trip, 21 blobs took 415 to 423 ms rather than 764 to 772 ms at the every-record level, and 415 to 417 ms rather than 509 to 515 ms at the digest level. `Repository/VerifyEngine`; `Repository.Packing/BlobReader`; `Repository.Tests/VerifyEveryRecordTests`; `Cli.Tests/WriteOnlyCommandTests` |
