# ADR-0224 — Format 10: a record's stored length is padded

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-SEC-001 (amended: from format 10 a record's stored length is padded to a Padmé length), FR-ARCH-009 (every record independently authenticated), FR-ARCH-005 (compression per record), NFR-COMP-004
**Related:** [Q10](../open-questions.md#q10--padding-policy), [T-11](../threat-model.md#t-11-metadata-side-channels), [padding model](../padding-model.md), [ADR-0223](0223-format-9-a-records-header-states-no-plaintext-length.md) (format 9, whose containers these are), [ADR-0006](0006-object-identifiers-and-dedup-trust-domains.md) (the reuse key), [ADR-0067](0067-the-keyless-compactor.md) (the compactor), [ADR-0014](0014-format-versioning-and-stability.md) (refuse by name), [ADR-0066](0066-the-format-upgrade-record.md) (the upgrade record)

**Built:**
- The wire (decisions 1 to 5 and the first step of 6): `Domain/FormatVersions` defines format 10 (`PaddedRecords`), whose containers are format 9's, and `Domain/FormatLimits` reads and writes it while still creating format 9. `Domain/Profiles/CompressionProfile` adds `zstd-padme-v1`. `Repository.Format/Compression/RecordPadding` computes a Padmé length and a frame's padded length, frames content raw, writes padding, and finds a padded payload's frame or says why it refuses one. `Repository.Format/Records/RecordHeader` refuses the profile in a container whose headers state their lengths. `Repository.Packing/BlobWriter` pads every record when its repository is at format 10, leaving a full segment as it is, and goes on padding after resuming a spool. `Repository.Packing/RecordFraming` and `Repository.Packing/BlobReader` read a padded record by its footer, by its span and before its envelope. `Repository/ArchiveSession` and `Repository/ManifestBuilder` pad at format 10. `Repository.Format/Descriptor/RepositoryDescriptorCodec` adds feature `0x000A`, `padded-records`, and `Repository/RepositoryLifecycle` lists it at format 10.
- The tests: `Repository.Tests/Format/RecordPaddingTests` (Padmé's values, and that it is monotonic, idempotent and adds at most 12 %; the padded-length rule, its room for a skippable header and its 64 MiB bound; raw frames that state their size and decompress; padding refused when it is not zero, under another magic, longer than the payload, or not the frame's padded length) and `Repository.Tests/Packing/PaddedRecordTests` (a padding writer stores each record at its frame's padded length under the profile; reads by footer, by span and before the envelope; records of nearby lengths share a stored length; a full segment is left as it is and a shorter power of two is padded; a writer that does not pad writes as format 9 did; a metadata record is padded; an interrupted spool resumes and goes on padding; damaged padding is refused by footer and by span; a padded record moves between format-9 containers; a padding writer is refused an earlier container). Also `Repository.Tests/EndToEnd/RecordHeaderLengthTests` (at format 10, a file of one segment shows only a padded length, the same as a file of a nearby size, whether it compressed or not), `Repository.Tests/Format/RecordHeaderTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Domain.Tests/FormatVersionsTests` and `Domain.Tests/ProfileTests`.

- Format 10 as the default (the second step of decision 6): `Domain/FormatLimits` creates at 10, and the service's upgrade verb moves a set to it. The committed `fixture-repository-v10` is format 9's repository written at 10: its metadata records compressed and padded, `fixture.bin`'s last segment framed raw and padded, its three full segments left as they are. `specifications/repository-format/conformance/vectors/records-v10.json` derives Padmé, the padded-length rule, raw frames and padded payloads from the specification alone. Their tests: `Repository.ConformanceTests/FixtureRepositoryV10Tests` (the descriptor names format 10 and its eight features; every blob is stamped 9; every record is padded to a Padmé length but exactly the three full segments; every record reads by its span alone through its padding; every file restores byte for byte), `Repository.ConformanceTests/RecordFramingV10ConformanceTests`, `Hosts.Tests/CreatedFormatTests` (a set the service creates is format 10 listing `0x000A`) and `Domain.Tests/FormatVersionsTests`. `Repository.FuzzTests/ParserFuzzTests` fuzzes a padded payload and a padded header from seeds of each.

Every decision is built.

---

## Context

From format 9 a record's header states no plaintext length ([ADR-0223](0223-format-9-a-records-header-states-no-plaintext-length.md)). What a store still reads of a record's size is its stored length: the compressed size of a record that compressed, and the exact plaintext length of one stored as it is. A file of one segment that does not compress therefore shows a store its size ([T-11](../threat-model.md#t-11-metadata-side-channels)).

The [padding model](../padding-model.md) puts numbers on that channel. At scale M, unpadded, 13 to 23 % of the files of one record show a store a stored length that no other file in the repository has. Padmé padding (Nikitin et al., PETS 2019) leaves none of them alone. The median one then shares its stored length with 3 433 to 4 267 files, for at most 0.044 % of the repository's bytes and never more than 12 % of a record. The model also found what any scheme meets:

- Profile `none` states a record's length as its stored length, and `zstd-v1` forbids a skippable frame.
- Framing a full segment carries it to the next padded length.
- The reuse key holds no compression profile, so padding per set holds only if the padding joins that key.
- The compactor cannot pad what it never opens.

The maintainer chose [Q10](../open-questions.md#q10--padding-policy) (b): Padmé for every set in a repository, on by default for a new repository, and taken up by an existing one when it is upgraded.

## Decision

### 1. A format-10 writer pads every record it frames

A writer for a repository at format 10 stores every record it frames in a blob, data and metadata alike, under compression profile `zstd-padme-v1` (`0x0002`). A metadata record is padded too: a manifest's size says how many segments a file has and how long its name is. The decision belongs to the repository's version, so the factory that opens a writer is told it.

### 2. A padded payload is padding, then one frame stating its size

The payload is an optional skippable frame (magic `0x184D2A50`, its size, then zeroes), followed by one Zstandard frame that states its content size ([10 §4.2](../../specifications/repository-format/10-compression.md#42-padded-records-zstd-padme-v1)):

- **A record that compressed** keeps its frame.
- **A record stored as it is** is framed raw: one single-segment frame of `Raw_Block`s of at most 128 KiB. That costs a few header bytes and a copy, and it puts the length a read by span needs inside the ciphertext, as format 9 requires.
- **The padding goes first.** A reader skips one header to reach the frame, and a stock decoder, which skips a skippable frame, reads the payload as it stands.

### 3. The stored length is a function of the frame's length

A frame of `f` bytes is stored at `f` when `f` is a Padmé length, and otherwise at `Padmé(f + 8)`, which leaves room for the skippable frame's header. Padmé keeps a length's top ⌊log₂ ⌊log₂ L⌋⌋ + 1 bits and rounds the rest up.

A reader holds a padded payload to this rule. It refuses padding that is not all zero, any other skippable magic, padding that runs past the payload, and a stored length the rule does not give. A conforming writer has one answer for each frame, so a payload with another was not written by one.

### 4. What is left as it is

Some records are not padded:

- **A full segment.** A record stored as it is whose length is a power of two of at least 64 KiB stays under `none`. That is every full `fixed-v1` segment, which already has the one length every other full segment has. Framing it would carry it to the next Padmé length: 3.1 % on every full segment at 1 MiB, which carry most of a repository's bytes.
- **A record too long to pad.** A record whose padded length would pass 64 MiB is stored unpadded. Under a 64 MiB segment size, that is a last segment within about 1.5 KiB of the limit.
- **A standalone record** — an index delta, a checkpoint or a journal record — is not framed in a blob and is not padded. It holds no file's content.
- **What was written before.** The compactor never opens a record, so a repository upgraded to 10 keeps every record it wrote before unpadded. A record moves between containers byte for byte, padded or not.

### 5. Format 10 keeps format 9's containers

A padded record says so by its compression profile, and its header follows format 9's rule. So its container is stamped 9. A read before the envelope frames it as it frames any format-9 record, and a record moves between format-9 containers as it did.

A padded record in a container whose headers state their lengths is a damage finding, because its length is inside its ciphertext only ([04 §2.1](../../specifications/repository-format/04-record.md#21-field-constraints)). A writer that pads is refused such a container when it is opened.

### 6. Format 10 lands in two steps

The first step reads and writes format 10 and still creates format 9 (`Domain/FormatLimits`). The second step makes 10 the format a new repository is created at and a set is upgraded to ([ADR-0066](0066-the-format-upgrade-record.md)). It also commits a format-10 fixture, a conformance vector and a fuzz seed (NFR-COMP-004).

A format-10 descriptor lists feature `0x000A`, `padded-records`, beside format 9's, and no earlier one may. A reader that predates format 10 therefore refuses the repository by that name, rather than meeting an unknown compression profile in every record.

### 7. Padding is the repository's, not a set's

The reuse key is a segment's content identifier, logical length and segmentation profile and parameters ([09 §5](../../specifications/repository-format/09-segmentation.md#5-deduplication-domain)). It holds no compression profile, so under a per-set policy a padded set would reuse a record an unpadded set stored first. Padding every record a repository writes holds without changing reuse. Every set writing into a repository at format 10 pads, because the version is the repository's.

## Consequences

- **What a store sees.** A file of one segment shows a store a stored length it shares with every file near its size, compressed or not, and a manifest shows a padded size. The model puts the median crowd of a file of one record at 3 433 to 4 267 of scale M's million files, against 5 to 36 unpadded.
- **What it costs.**
  - About 1 to 2 KiB a file: at most 0.044 % of scale M, about 1.2 % on files of one record, and never more than 12 % of a record.
  - A padded record costs one copy of its payload, where its ciphertext goes, sealed there in place.
  - A record that does not compress, other than a full segment, is framed raw: a few bytes and that copy.
  - The CPU cost has not been measured at scale. The memory gate runs at the creation default, format 9, until the second step. **(2026-12)** From the second step it runs at format 10, so the padded writer is what CI's gate now holds to its bound. **(2026-12)** Measured since by `PerformanceTests/PaddingCostBenchmark`, which archives the same data at formats 9 and 10, interleaved ([padding model](../padding-model.md#what-it-costs-the-writer-measured)). The time padding costs is below this container's noise: format 10 was 2.3 to 3.2 % slower on every shape, including the one where it pads no data record. The bytes it costs are exact: 2.7 % on compressible data whose frames sit just past a power of two, 1.2 to 1.3 % on segments framed raw, and nothing on full segments.
- **What it does not hide:**
  - a larger file's record count, which gives its size to within a segment;
  - the timing and volume channels T-11 names;
  - records written before the upgrade;
  - standalone records.
- **The profile is visible.** A store reads from the cleartext header that a record is padded. Every record a format-10 writer frames is, apart from the full segments, which already share one length.

## Alternatives considered

- **(a) Pad nothing, and record the residual.** Rejected by the maintainer.
- **(c) Padmé for the sets that ask, with the padding in the reuse key.** Content shared between padded and unpadded sets is stored twice, and the scope is a set's rather than the repository's.
- **(d) Every record padded to the segment size for the sets that ask.** Every file of one record is hidden among all of them, at 17 to 19 % of scale M.
- **Power of two, or a fixed granule.** Power of two costs about 40 % on files of one record. A 4 KiB granule hides little where files are large, with 193 stored lengths between 256 KiB and 1 MiB ([padding model](../padding-model.md)).
- **Padding after the frame.** A reader would have to find the frame's end before reaching the padding. Putting the padding first costs one header read.
- **An encrypted length beside the payload, without framing.** It still adds bytes to a full segment, and it is a second way to state what a frame already states.
- **A new container stamp for padded records.** A read before the envelope guesses the stamp from the header, and a format-10 container also holds full segments under `none`, which would be guessed wrong and cost an extra read each. The profile already says the record is padded.

## What this record does not do

It changes no standalone record. It does not pad records written before an upgrade.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | The maintainer chose Q10 (b). The wire is built, tests first: `Domain/FormatVersions`, `Domain/FormatLimits`, `Domain/Profiles/CompressionProfile`, `Repository.Format/Compression/RecordPadding`, `Repository.Format/Records/RecordHeader`, `Repository.Packing/BlobWriter`, `Repository.Packing/BlobReader`, `Repository.Packing/RecordFraming`, `Repository/ArchiveSession`, `Repository/ManifestBuilder`, `Repository.Format/Descriptor/RepositoryDescriptorCodec` and `Repository/RepositoryLifecycle`, held by `Repository.Tests/Format/RecordPaddingTests`, `Repository.Tests/Packing/PaddedRecordTests` and the tests the Built list names. Format 10 is read and written; this build still creates at 9 until the second step. |
| 2026-12 | Accepted | Format 10 is the format this build creates and upgrades a set to, tests first: `Domain/FormatLimits`, with the committed `fixture-repository-v10`, `records-v10.json` from the specification's generator and fuzz seeds for a padded payload and header. Held by `Repository.ConformanceTests/FixtureRepositoryV10Tests`, `Repository.ConformanceTests/RecordFramingV10ConformanceTests`, `Hosts.Tests/CreatedFormatTests`, `Domain.Tests/FormatVersionsTests` and `Repository.FuzzTests/ParserFuzzTests`. Every decision is built, and Q10 is closed. |
