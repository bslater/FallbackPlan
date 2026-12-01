# ADR-0208 — A catalogue holds each damage finding once

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-MAN-012 (amended: a finding met again is the same damage and is held once); FR-MAN-011 (each fault class is still detected and named)
**Related:** [ADR-0010 Amendment 7](0010-local-store-separation.md#amendment-7-2026-10--a-rebuild-at-open-that-falls-short-says-so) (a rebuild's findings are the catalogue's damage, which a set's status counts and a check names), [ADR-0076](0076-damage-is-traced-to-what-needs-it.md) (damage is traced to what needs it), [ADR-0207](0207-a-forensic-rebuild-keeps-what-it-found-and-needs-beside-the-catalogue.md) (a forensic rebuild runs into the catalogue it finds), [specification 07 §3](../../specifications/repository-format/07-index.md#3-precedence) (rule 3)

**Built:**
- The table: `Repository.Catalogue/CatalogueSchema` (schema 22) keys each finding by a fingerprint of its kind, object, blob and detail.
- The record: `Repository.Catalogue/Catalogue` records a finding only if it does not hold it already, logs only one it records, and says which it did.
- The tests:
  - `Repository.Tests/CatalogueFindingTests` — a finding recorded again, after others or once the catalogue reopens, is held once in its first place; findings that differ in any part are each held; resolving an object whose winner names a deleted blob records that once however often it is resolved
  - `Repository.Tests/ForensicMissingTests` — a forensic rebuild run again into the same catalogue counts what it met and adds nothing the catalogue holds

---

## Context

A catalogue records the damage its readers meet as findings: what a projection or a rebuild could not read, a record that did not verify when offered for reuse, a winning location that names a deleted blob. A set's status counts them (`DamageFindings`), and a check lists each one ([ADR-0010 Amendment 7](0010-local-store-separation.md#amendment-7-2026-10--a-rebuild-at-open-that-falls-short-says-so)).

Recording appended a row each time, whether or not the catalogue already held that finding. Two paths meet the same finding again:

- **A lookup.** `ResolveLocation` records a finding when the winning entry for an object names a deleted blob, and the location before it serves (specification 07 §3 rule 3). Every resolution of that object meets the same winner. Each restore, verification or read that resolved it added a row, so the count grew with reading and not with damage.
- **A rebuild run again.** The command line rebuilds into the catalogue it already has. A forensic rebuild run twice over a damaged repository recorded every finding twice; a checkpoint rebuild's index findings did the same.

The resumable scan that 02 §8.2 asks for would add a third: a scan that resumes repeats at least the footer it was applying when it stopped, and that footer may itself be a finding.

## Decision

A catalogue holds each finding once. Two findings are the same when they agree in all four of their parts: kind, object, blob and detail. Each row carries a fingerprint of those parts, a 16-byte prefix of a SHA-256 digest of them, framed so that a finding naming no object cannot encode as one naming some. The fingerprint is unique, and a finding whose fingerprint is held is not recorded again.

A unique key over the four columns themselves would not do. SQLite takes two absent identifiers as different, so a finding naming neither an object nor a blob would never collide with itself.

`RecordFinding` answers whether it recorded the finding. Only a finding it records is logged, so a lookup that meets the same superseded winner each time it resolves logs it once.

Findings are listed in the order first met. A finding met again keeps its place.

A rebuild's own count is unchanged. A forensic rebuild still counts every finding it meets, so a rebuild run again reports the damage it found, and the catalogue holds that damage once.

## Consequences

- A set's damage count is the number of distinct findings its catalogue holds. It no longer grows with reads of a damaged object or with rebuilds run again.
- Schema 22 discards and rebuilds every catalogue at its first open, as any schema change does ([ADR-0010](0010-local-store-separation.md) Amendment 4). Findings recorded only by a lookup, and not by a rebuild, are met again the next time a lookup resolves that object.
- A finding fixed and later met again is not a new row. Nothing removes a finding today, so that is the same as before for every finding but a duplicate.
- Each row costs 16 bytes more, and its index about as much again.

## Alternatives considered

- **A unique key over the four columns.** Rejected, as above: absent identifiers never collide.
- **Count distinct findings where they are read.** The status and the check would each have to agree on what makes two findings the same, and the table would still grow with every lookup.
- **Stop the lookup recording a finding it has recorded.** That fixes the lookup and not a rebuild run again, and needs the catalogue to know what it holds anyway.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | Built in one slice, tests first. Schema 22 keys each finding by a fingerprint of its kind, object, blob and detail, and a finding held already is not recorded or logged again. Held by `Repository.Tests/CatalogueFindingTests` and `Repository.Tests/ForensicMissingTests`. |
