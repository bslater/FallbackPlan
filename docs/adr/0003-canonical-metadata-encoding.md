# ADR-0003 — Canonical metadata encoding

**Status:** Accepted · Implemented — see [implementation status](../implementation-status.md#by-decision)
**Date:** 2026-08
**Requirements:** NFR-COMP-004, NFR-PORT-003, FR-MAN-004

---

## Context

Every repository metadata object — segment references, file-version manifests, trees, snapshots, policies, index deltas — needs a **canonical** encoding: the same logical input must produce byte-identical output in every implementation, on every platform, forever.

Canonicality is not a nicety here. Object identifiers are derived from encoded bytes, so two implementations that encode the same manifest differently produce different identifiers for the same object, and deduplication, verification, and conformance testing all break. This is the property NFR-COMP-004 depends on: an independent reader in another language must agree with us byte for byte.

The proposal named canonical CBOR as the leading candidate, subject to benchmarks and conformance review.

## Decision

**Canonical CBOR** (deterministic encoding per RFC 8949 §4.2), pending confirmation by:

1. **Cross-language determinism tests** — at minimum a second implementation in a different language producing byte-identical output for the fixture corpus.
2. **Size benchmark** on realistic manifests at reference scale **M**, since metadata size directly drives NFR-PERF-011 (catalogue bytes per file version).

Wire protocols are versioned independently and may use a different encoding — Protocol Buffers for gRPC control operations is expected. The repository format does not inherit that choice.

## Rationale

CBOR gives us a self-describing binary encoding with a *specified* deterministic profile, mature independent implementations across languages, compact integers and byte strings, and no schema-compiler dependency in the recovery tool — which matters, because the recovery tool must build and run with the fewest possible moving parts.

`System.Formats.Cbor` is available for .NET and provides explicit conformance-mode control, which is what makes the deterministic profile enforceable rather than aspirational.

> **Amended 2026-12-14 ([Amendment 1](#amendment-1-2026-12--an-encode-reuses-the-encoder-its-thread-kept-from-the-last)).** An encode reuses the encoder its thread kept from the last, cleared, rather than making one; what it writes is unchanged.

## Consequences

**Positive**

- Deterministic encoding is specified rather than invented, so an independent implementer has a normative reference and not just our code.
- No IDL or code generation in the recovery path.
- Fixtures are byte-comparable, which makes conformance testing meaningful.

**Negative**

- CBOR's flexibility means the deterministic profile must be *enforced* — a decoder that silently accepts non-canonical input undermines the whole property. Encoder and decoder both need conformance-mode assertions, and the fuzz suite must include non-canonical inputs that must be rejected.
- Slightly larger than a schema-driven format like Protocol Buffers for the same data, since keys are encoded.

## Alternatives considered

**Protocol Buffers.** Rejected for repository objects: proto3 serialisation is explicitly *not* canonical — field ordering and default handling vary across implementations and versions — so identical logical input can produce different bytes. Fine for wire protocols where identifiers are not derived from bytes; unusable where they are.

**A bespoke binary format.** Rejected. Full control over canonicality, but every independent implementer must reimplement it from our prose with no existing library, which works directly against NFR-COMP-004. **Measured since:** canonical CBOR costs **8.6 %** over a floor computed to flatter a bespoke encoding — 3.2 % on a tree manifest, 14.9 % on the worst case, a single-segment file version ([benchmark](../metadata-encoding-benchmark.md)). Eight per cent does not buy a parser written from prose.

**JSON / JCS.** Rejected, and this record ranked its own reasons wrongly. It gave two: cross-language disagreement over number handling, and "the size cost at scale **L** is unacceptable for metadata". **The size claim is overstated.** Measured, JSON costs 1.50× canonical CBOR — 26 GiB more at scale L, against a 50 TB logical repository, which is 0.05 % of the data it describes. Formats ship with worse ratios.

**The determinism argument is the one that decides it, and it decides it alone.** This format derives object identifiers from encoded bytes, so an encoder two implementations disagree about is an encoder that silently breaks deduplication and verification — a correctness failure, not a cost. The size argument was never needed and should not have been leaned on. → [benchmark](../metadata-encoding-benchmark.md)

## Amendment 1 (2026-12) — an encode reuses the encoder its thread kept from the last

`Repository.Format/Cbor/CanonicalCborWriter` wrapped a `System.Formats.Cbor` encoder made for it, so every metadata object the product encoded began a fresh one: a file version's manifest, a source-identity hint, a tree, an index delta, a blob footer. A fresh encoder in the canonical conformance mode allocates its buffer at the first write, a stack for its nesting, and for each map the sets it orders and checks keys with. For a small manifest that came to about 2.6 KiB, several times the document. An allocation trace of `restore-rate`'s publish of 20 000 small files put the encoder first among the publish's costs: about 72 MiB of the 584 MiB it allocated.

A writer is now spent once it has encoded; the encoder under it is cleared and kept on its thread for the next writer made there.
- **One that encoded more than 16 KiB is let go.** An encoder's buffer grows to the largest document it has written and never shrinks, so what a thread keeps stays within twice that, however large a tree or a delta it once wrote.
- **A writer takes the kept encoder and empties the slot**, so two writers open at once on one thread never share one. An encode that throws leaves its encoder to the collector, and the next writer makes another.
- **A writer used after its encode throws** `ObjectDisposedException`. Every caller encodes once, last.

What any writer writes is unchanged: the canonical profile is the encoder's, and a cleared encoder writes as a new one does.

Held by `Repository.Tests/Cbor/KeptCborWriterTests`: an encode after another on its thread allocates less than 512 bytes, against 2 064 before; a writer is spent once it has encoded; a kept encoder writes the bytes a fresh one does after a document of another shape; two writers open at once each write their own; and one that wrote a mebibyte is let go. The first two were red; the other three are guards. Six mutants, all killed: never keeping, not emptying the slot on take, keeping without clearing, keeping whatever was written, a cap of 2 MiB, and a writer that is not spent.

Measured with `restore-rate`'s publish of 80 000 files of 8 000 bytes at format 12 and concurrency 4, against the build before, alternated for ten rounds, medians:

| | Allocated a file | Collections | Pauses | Publish | Processor |
|---|---:|---:|---:|---:|---:|
| Before | 30.6 KiB | 22 | 0.21 s | 9.80 s | 22.43 s |
| Kept encoder | 25.2 KiB | 20.5 | 0.25 s | 9.71 s | 22.64 s |

The publish allocates a sixth less. Its time is within noise: round by round it moved by a median of +0.01 s (−2.30 to +0.58), faster in five rounds of ten, and its processor by +0.32 s. The pauses, a little longer over fewer collections, are not attributed. The restore encodes no metadata and is unchanged at 36.5 KiB a file.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Confirm via cross-language determinism tests and size benchmark before format v1 freeze |
| 2026-08 | Accepted | The decision stands: canonical CBOR is the encoding. The cross-language half of the confirmation is met — `conformance/generate.py` builds the same objects with its own CBOR encoder, in another language, and the committed vectors are byte-identical on every run. The encoding-size benchmark on realistic manifests and the fully independent reader remained open at the time; neither could change the choice, only its measured cost. |
| 2026-08 | Accepted (unchanged) | The encoding-size half of the confirmation is [published](../metadata-encoding-benchmark.md): 8.6 % over a bespoke floor, 1.50× cheaper than JSON. It changes nothing about the choice and corrects one of the reasons above — JSON loses on determinism, not on size. |
| 2026-12-14 | Accepted (amended) | Amendment 1: an encode reuses the encoder its thread kept from the last, cleared, in `Repository.Format/Cbor/CanonicalCborWriter`; one that wrote more than 16 KiB is let go, and a writer is spent once it has encoded. Held by `Repository.Tests/Cbor/KeptCborWriterTests`. `restore-rate`'s publish allocates 30.6 → 25.2 KiB a file, its time within noise. The encoding is unchanged. |
