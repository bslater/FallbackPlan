# ADR-0246 — A journal read verifies each record at the generation it was sealed at first

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** keeps FR-GC-003 (a read accepts every record a descent from the current generation accepts, so every intent that covers a blob is still seen), FR-GC-008 (an audit record whose signature verifies at no generation at or below the current one is still a security finding)
**Related:** [ADR-0241](0241-a-read-of-the-journal-fetches-eight-records-at-a-time.md) (the read this changes, whose What remains this answers), [specification 08 §2](../../specifications/repository-format/08-journal.md#2-record-framing) (the descent), [ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md) (the framing that names a generation, and what the current generation is), [Q36](../open-questions.md#q36--what-lets-a-retired-journal-record-go) (what a pass reads)

**Built:**
- The check: `Repository.Index/Journal/JournalSignatureCheck`.
  - It tries a record's signature first at the generation the record's framing was sealed at, when that is at or below the current generation.
  - It then descends from the current generation, skipping the one already tried.
  - It derives each generation's signing key once for the whole read.
- The reader: the journal reader in `Repository.Index/Journal/JournalStore` verifies every record of a read through one check. `JournalRecordCodec.VerifyByDescent` is a one-record check with no sealing generation.
- The tests: `Repository.Tests/Index/JournalSignatureCheckTests`.
  - A record sealed three generations back verifies at its own generation at the first try.
  - A signature made at another generation than its sealing is still found by the descent.
  - A generation above the current one is never tried, even when the framing names it, and a journal read finds such records as security findings.
  - A forged signature is tried once at each generation.
  - Each generation's key is derived once a check.
  - A journal read three generations on tries each record once, and derives one key.

---

## Context

A journal record's signature names no generation ([specification 08 §2](../../specifications/repository-format/08-journal.md#2-record-framing) key 6). A reader tries the signing key of each generation, from the repository's current generation down, and accepts the first that verifies. Each try derived that generation's key again, for every record.

So after a key rotation, every record written before it was tried at each generation above its own first. Every retention pass, deletion, check and catalogue rebuild reads every record ([Q36](../open-questions.md#q36--what-lets-a-retired-journal-record-go)). On a local path, 2 002 records sealed at generation 0 read in 375 to 669 ms at generation 0. Three generations on, the same read took 1 487 to 2 079 ms, each measured three times.

The record's framing does name a generation ([ADR-0022](0022-standalone-metadata-records-and-index-identifiers.md) Decision 1). The reader derives the record's metadata key at that generation to open it, before it looks at the signature. A writer signs at the generation it seals at.

## Decision

1. **The sealing generation first.** A read tries each record's signature first at the generation its framing was sealed at.
2. **Never above the current generation.** A sealing generation above the repository's current one is not tried, as a descent does not try it.
3. **Then the descent.** If the sealing generation does not verify, the read descends from the current generation as before, skipping the generation already tried. A record signed at another generation than it was sealed at is still found.
4. **One key a generation.** A read derives each generation's signing key once and keeps it until the read ends.

What a read accepts is unchanged. Each generation's key is its own, so at most one generation verifies a signature, whichever order they are tried in.

## Consequences

- Three generations on, the 2 002 records read in 309 to 431 ms, measured three times. That is what a read at generation 0 costs: 286 to 431 ms on the same run.
- A record whose signature verifies is tried once. One that verifies nowhere is still tried at each generation at or below the current one, once each.
- A read holds one signing key for each generation it has tried until it ends, at most one more than the current generation's number.
- The order is the reader's. [Specification 08 §2](../../specifications/repository-format/08-journal.md#2-record-framing) carries an implementation note, and nothing a record holds or a writer writes changes.

## Alternatives considered

- **Keep the descent, and derive each key once.** It would save the derivations but not the tries. Three generations on, each record would still be tried four times.
- **Trust the sealing generation alone.** A record signed at another generation than it was sealed at would be refused, which the descent accepts. The format says the signature names no generation, so the framing's is only a guess about it.
- **Put a generation in the signature.** That would be a format change ([ADR-0014](0014-format-versioning-and-stability.md)), and the guess already costs one try a record.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | `Repository.Index/Journal/JournalSignatureCheck` tries each record's signature first at the generation its framing was sealed at, when at or below the current generation, then descends from the current generation skipping it, and derives each generation's key once a read; the journal reader in `Repository.Index/Journal/JournalStore` reads through one check. Three generations on, 2 002 records read in 309 to 431 ms rather than 1 487 to 2 079 ms |
