# ADR-0224 — Format 10: a record's stored length is padded

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-SEC-001 (amended: from format 10 a record's stored length is padded to a Padmé length), FR-ARCH-009 (every record independently authenticated), FR-ARCH-005 (compression per record), NFR-COMP-004
**Related:** [Q10](../open-questions.md#q10--padding-policy), [T-11](../threat-model.md#t-11-metadata-side-channels), [padding model](../padding-model.md), [ADR-0223](0223-format-9-a-records-header-states-no-plaintext-length.md) (format 9, whose containers these are), [ADR-0006](0006-object-identifiers-and-dedup-trust-domains.md) (the reuse key), [ADR-0067](0067-the-keyless-compactor.md) (the compactor), [ADR-0014](0014-format-versioning-and-stability.md) (refuse by name), [ADR-0066](0066-the-format-upgrade-record.md) (the upgrade record)

**Built:**
- The wire (decisions 1 to 5 and the first step of 6): `Domain/FormatVersions` defines format 10 (`PaddedRecords`), whose containers are format 9's, and `Domain/FormatLimits` reads and writes it while still creating format 9. `Domain/Profiles/CompressionProfile` adds `zstd-padme-v1`. `Repository.Format/Compression/RecordPadding` computes a Padmé length and a frame's padded length, frames content raw, writes padding, and finds a padded payload's frame or says why it refuses one. `Repository.Format/Records/RecordHeader` refuses the profile in a container whose headers state their lengths. `Repository.Packing/BlobWriter` pads every record when its repository is at format 10, leaving a full segment as it is, and goes on padding after resuming a spool. `Repository.Packing/RecordFraming` and `Repository.Packing/BlobReader` read a padded record by its footer, by its span and before its envelope. `Repository/ArchiveSession` and `Repository/ManifestBuilder` pad at format 10. `Repository.Format/Descriptor/RepositoryDescriptorCodec` adds feature `0x000A`, `padded-records`, and `Repository/RepositoryLifecycle` lists it at format 10.
- The tests: `Repository.Tests/Format/RecordPaddingTests` (Padmé's values, and that it is monotonic, idempotent and adds at most 12 %; the padded-length rule, its room for a skippable header and its 64 MiB bound; raw frames that state their size and decompress; padding refused when it is not zero, under another magic, longer than the payload, or not the frame's padded length) and `Repository.Tests/Packing/PaddedRecordTests` (a padding writer stores each record at its frame's padded length under the profile; reads by footer, by span and before the envelope; records of nearby lengths share a stored length; a full segment is left as it is and a shorter power of two is padded; a writer that does not pad writes as format 9 did; a metadata record is padded; an interrupted spool resumes and goes on padding; damaged padding is refused by footer and by span; a padded record moves between format-9 containers; a padding writer is refused an earlier container). Also `Repository.Tests/EndToEnd/RecordHeaderLengthTests` (at format 10, a file of one segment shows only a padded length, the same as a file of a nearby size, whether it compressed or not), `Repository.Tests/Format/RecordHeaderTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/EndToEnd/RepositoryLifecycleTests`, `Domain.Tests/FormatVersionsTests` and `Domain.Tests/ProfileTests`.

- Format 10 as the default (the second step of decision 6): `Domain/FormatLimits` creates at 10, and the service's upgrade verb moves a set to it. The committed `fixture-repository-v10` is format 9's repository written at 10: its metadata records compressed and padded, `fixture.bin`'s last segment framed raw and padded, its three full segments left as they are. `specifications/repository-format/conformance/vectors/records-v10.json` derives Padmé, the padded-length rule, raw frames and padded payloads from the specification alone. Their tests: `Repository.ConformanceTests/FixtureRepositoryV10Tests` (the descriptor names format 10 and its eight features; every blob is stamped 9; every record is padded to a Padmé length but exactly the three full segments; every record reads by its span alone through its padding; every file restores byte for byte), `Repository.ConformanceTests/RecordFramingV10ConformanceTests`, `Hosts.Tests/CreatedFormatTests` (a set the service creates is format 10 listing `0x000A`) and `Domain.Tests/FormatVersionsTests`. `Repository.FuzzTests/ParserFuzzTests` fuzzes a padded payload and a padded header from seeds of each.

- A reader takes a raw frame without the decoder ([Amendment 1](#amendment-1-2026-12--a-reader-takes-a-raw-frame-without-the-decoder)): `Repository.Format/Compression/RecordPadding` copies the content of a frame of exactly the raw shape §2 gives a record stored as it is, and declines every other frame. `Repository.Packing/BlobReader` takes a padded record's frame through it, outside the decoder's lock, hands what it declines to the decoder as before, and counts what it took; `Repository/RepositoryReader` sums the count and `PerformanceTests/RestoreRateBenchmark` prints it. The tests: `Repository.Tests/Format/RawFrameCopyTests`, `Repository.Tests/Packing/RawFrameReadTests`, `Repository.Tests/EndToEnd/RestoreBreadthTests` and `Repository.FuzzTests/RawFrameCopyFuzzTests`; `Repository.FuzzTests/FuzzCorpus` seeds the copy.

- A reader opens a record into a buffer it rents ([Amendment 2](#amendment-2-2026-12--a-reader-opens-a-record-into-a-buffer-it-rents-and-clears-it)): `Repository.Packing/BlobReader` opens a padded or compressed record's payload into a buffer rented from a pool, copies or decodes its content out, and clears the buffer before it goes back, whatever the read says. A record stored as it is opens into its plaintext as before. The tests: `Repository.Tests/Packing/OpenedPayloadBufferTests`.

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

> **2026-12 ([Amendment 1](#amendment-1-2026-12--a-reader-takes-a-raw-frame-without-the-decoder)).** A reader copies the content of a frame of exactly the raw shape above out of it without a decoder, and decodes every other frame as before.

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

## Amendment 1 (2026-12) — a reader takes a raw frame without the decoder

[ADR-0235 Amendment 5](0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md#amendment-5-2026-12--what-still-separates-format-12-from-format-2-attributed) found that a restore of small files at format 12 spent 3.2 to 3.9 µs a file more than at format 2 on records whose content did not compress. For each, the reader checked the padding, allocated the plaintext and ran the decoder, under the lock that guards it, only to copy a raw frame's content out of the opened payload. This amendment has the reader copy that content itself. Nothing on the wire changes, and nothing a writer emits.

**The decision.** A reader that has found a padded record's frame (§3) copies its content out directly where the frame is exactly the raw shape §2 gives a record stored as it is:

- the zstd frame magic;
- the descriptor a writer emits: single-segment, no checksum, no dictionary, and a content-size field of one byte up to 255, two up to 65 791 and four beyond;
- that field stating the record's length, the footer's where the read holds one and otherwise the frame's own;
- then `Raw_Block`s of at most 128 KiB whose lengths make that length, the last flagged, and nothing after it.

Such a frame decodes to its blocks' content laid end to end, so the copy is what any conforming decoder gives. Every other frame goes to the decoder as before, and its answer is the read's, a refusal included: a compressed frame, an RLE or reserved block, a checksum, a dictionary, a longer size field than the length needs, a window descriptor, a size the blocks do not make, a block that runs past the frame, a last block not flagged or one flagged early, and bytes after the frame. The padding is held to §3's rule first, and the length to 64 MiB before the plaintext is allocated, both as before.

Where a block ends is not part of the shape. The writer fills every block but the last, and [10 §4.2](../../specifications/repository-format/10-compression.md#42-padded-records-zstd-padme-v1) asks only that none passes 128 KiB. A frame split otherwise decodes to the same bytes, so it is copied too. A block longer than 128 KiB is not copied, although the decoder this build uses reads one: the copy takes nothing 10 §4.2 does not describe, so a decoder that holds RFC 8878's limit would lose nothing to it.

**Outside the decoder's lock.** A blob reader's lock guards its one zstd context, a stateful decoder that concurrent calls corrupt without failing. The copy uses no context. It reads the opened payload and writes the plaintext, both the read's own, so it runs outside the lock, and a record framed raw no longer waits for another record's decode. A frame the copy declines is decoded under the lock as before. The copy may have written part of the plaintext by then; the decoder writes all of it or the read is refused.

**What was built.**

- `Repository.Format/Compression/RecordPadding` copies a raw frame. It compares the frame's header with the one the writer gives the record's length, then checks each block's header against what is left of the frame and of the plaintext before it reads or writes by it, and declines at the first difference. The writer takes its descriptor from the same place, and writes the bytes it wrote before.
- `Repository.Packing/BlobReader` takes a padded record's frame through it, outside the decoder's lock, and counts the records it took. `Repository/RepositoryReader` sums the counts of the blobs it holds of its own store; a record read around to another copy is not counted. `restore-rate` prints the sum.

**Tests first.** The new tests failed to compile against the missing copy and counts: 17 errors in three files of `Repository.Tests` and one in `Repository.FuzzTests`. With the copy and the counts in place and the copy declining every frame, which is how the reader read before, 18 of the 41 new tests in `Repository.Tests` failed: every row of the writer's frames, the largest frame, a frame split otherwise, the reader's counts by footer, by span, before the envelope and under 64 reads at once, and the restores at formats 12 and 10. The 23 that passed are every frame left to the decoder and the restore at format 9, which hold before and after.

- `Repository.Tests/Format/RawFrameCopyTests`: the writer's frame is copied out byte for byte as the decoder gives it at 0, 1, 255, 256, 8 000, 65 791 and 65 792 bytes, one block less a byte, one block, one block and a byte, two blocks and 300 000 bytes, and at the largest a record holds, 67 107 319 bytes framed in exactly 64 MiB; and so is a frame of three raw blocks split otherwise, one of them empty. Each frame of another shape named above is declined, and the decoder's answer for it is pinned: it reads a compressed frame, an RLE block, a frame with a checksum from a stock encoder, the unused descriptor bit, a four-byte size field for 200 bytes, a window descriptor, a raw block of 128 KiB and a byte, and a skippable frame after the frame; it refuses the rest.
- `Repository.Tests/Packing/RawFrameReadTests`: a padding writer's records of 1, 3 000 and 131 073 bytes that did not compress are copied, and a record that compressed beside them is not, read by footer, by span and before the envelope, each reader counting three; a padded record that compressed and an unpadded writer's records are not copied; padded frames no writer of the profile makes, one with a checksum, one of an RLE block and one whose last block is not flagged, are read by the decoder, the third refused with the decoder's own words, by footer and by span; a raw frame stating one byte fewer than its footer is refused as the decoder refuses it; and 64 reads at once from one reader each copy their own record.
- `Repository.Tests/EndToEnd/RestoreBreadthTests` gains a restore of 24 small files that do not compress, through the catalogue and the restore executor: at formats 12 and 10 the reader copies at least every file's data record and at most every record it read, at 9 none, and every file restores byte for byte.
- `Repository.FuzzTests/FuzzCorpus` seeds the copy with a padded writer's frame and a padded frame of three raw blocks split otherwise. Whatever the mutated bytes, the copy takes the frame or declines it without throwing, and what it takes the decoder reads to the same bytes.
- `Repository.FuzzTests/RawFrameCopyFuzzTests`, written once the mutants below had shown that the corpus's two seeds, damaged at random among twenty-one others, reach the copy's checks too seldom to catch one: raw frames of 0, 1, 200, 3 000 and 131 073 bytes and one split otherwise, damaged a bit or two at a time, mostly in the frame's header and its blocks' headers, and a quarter of them cut short or run on, 5 000 cases. The copy never throws, and every frame it takes, at the footer's length or at the frame's own, the decoder reads to the same bytes.

No pre-existing test changed but `RestoreBreadthTests`, which gained a test and a clause of its class's comment, and the fuzz corpus, which gained two seeds. The committed fixtures of formats 10, 11 and 12, their conformance vectors and every other test passed unchanged, and the fixtures' records that did not compress now read through the copy: a scratch build whose copy throws once it has copied fails five of their tests, among them every fixture's committed bytes restoring at 10, 11 and 12.

**Mutants.** Eleven were tried, each against `RecordPaddingTests`, `PaddedRecordTests`, `RawFrameCopyTests`, `RawFrameReadTests` and `RestoreBreadthTests`, and each was killed; none survived.

- *The copy never taken,* every padded frame decoded as before: four, the reader's counts by footer, by span and before the envelope and under 64 reads at once, and the restores at formats 12 and 10.
- *The copy taken for every padded frame,* the decoder never run: seven, three of them predating this amendment, `PaddedRecordTests`' reads of a padded record that compressed, by footer, by span and after a resumed spool.
- *No check of the frame's header,* its magic, descriptor and size: four, a frame under another magic, a checksum flagged and absent, a descriptor bit the writer leaves clear, and a size in a longer field than it needs.
- *No check of a block's type:* a reserved block type, taken as raw. An RLE block of 200 bytes is declined all the same, its one byte too few for a raw block of that size.
- *The last-block flag not read,* the copy ending when the content is whole: three, a last block not flagged, a block flagged last too early, and a padded frame whose last block is not flagged, read through the reader.
- *The blocks not summed against the stated size,* two ways, no check at the end and no bound on a block by the content left: each failed the stated size the blocks do not make, the second by throwing where it would have written past the plaintext.
- *A block not bounded,* three ways. By the frame: a frame ending inside its last block, the copy throwing where it would have read past the frame. A block's header by the frame: three, a frame ending inside a block header among them, the same way. By 128 KiB: a raw block of 128 KiB and a byte, which this decoder reads too, so that only the test holding the copy to declining it sees the difference.
- *The copy off by a byte,* each block taken from a byte early: twenty-seven, every test that reads a raw frame's content, ten of them predating this amendment, seven of `PaddedRecordTests` and three of `RestoreBreadthTests`.

Against `Repository.FuzzTests` alone, the nine mutants of the copy itself all survived the corpus's two seeds under the shared mutation property, which is why `RawFrameCopyFuzzTests` was written. In its final form it kills eight. The ninth, the 128 KiB bound, it cannot see: the decoder reads such a block to the same bytes, and the property holds the copy only to the decoder.

**Measured.** `restore-rate` as ADR-0235 Amendment 5 ran it: 80 000 files of 8 000 bytes published as one snapshot through a catalogue four at a time and restored through the restore executor, the files on memory-backed storage, one process a run. Three arms, the order rotated each round, for ten rounds: format 12 with the copy, format 12 on the build before it, and format 2. The machine was the cloud container Amendment 5 names, four cores of an Intel Xeon at 2.30 GHz and 15 GB, with .NET SDK 10.0.405 and runtime 10.0.16. Nothing else ran on it: over each run it was busy within 0.4 s of the run's own processor time, and the one-minute load at each run's start, the run before still in it, was 1.5 to 2.3. Every restore was complete. At format 12 the reader copied 161 250 records a run, every data record and every metadata record it read, none of which had compressed; at format 2, none.

Medians of the ten runs, with their range:

| | Format 12, the copy | Format 12, before it | Format 2 |
|---|---:|---:|---:|
| The restore | 6.95 s (6.09–7.81) | 6.58 s (5.95–7.93) | 6.14 s (5.81–7.14) |
| Its processor | 11.59 s (9.97–12.96) | 10.96 s (9.72–13.10) | 9.55 s (8.98–10.77) |
| Allocated a file | 45.3 KiB (45.2–45.4) | 45.3 KiB (45.3–45.4) | 35.7 KiB |
| The collector's pauses | 0.71 s (0.56–0.81) | 0.70 s (0.51–0.89) | 0.64 s (0.55–0.71) |

Round by round, the copy moved the restore by +0.05 s (−0.99 to +1.05), sooner in three rounds of ten, and its processor by +0.08 s (−1.36 to +1.79). That is within noise, on runs that spread two to five times as wide as Amendment 5's on the same machine. Format 12 restored 0.62 s after format 2 with the copy and 0.59 s after it without.

**Why so little.** A scratch program, not committed, timed the pieces of reading a padded record of 8 000 bytes, alone on one thread with its data in cache, 20 000 records a round, medians of seven rounds, run twice:

| A padded record of 8 000 bytes, alone | |
|---|---:|
| Its frame found behind its padding | 7 ns |
| Its plaintext allocated | 0.90–1.04 µs |
| The raw frame decoded into it, under a lock | 92–94 ns |
| The raw frame copied into it | 51–53 ns |
| 8 000 bytes copied, for comparison | 56–57 ns |

The decoder reads a raw block about as fast as a copy: the copy saves some 40 ns a record. What a padded record costs a reader beyond format 2 is the plaintext it allocates beside the opened payload, which format 2 does not need because its opened payload is the plaintext, and the copy keeps that allocation. The restore allocates 45.3 KiB a file either way. So the 3.2 to 3.9 µs a file Amendment 5 timed in place were that second buffer and the collector's work after it, not the decoder, and the 0.2 s it expected of this change was not there to take. What the copy does take is the lock: four threads reading one reader's padded records at once took 0.69 to 1.03 µs a record through the decoder and 0.45 to 0.65 through the copy. The restore shows no gain from that, so its reads seldom wait there.

**What is left.** The second buffer. A reader that opened a padded record's payload into a buffer it reuses and copied the content out of it, or that handed back the content where it lies in the opened payload, would allocate a file's 8 000 bytes once, as format 2 does. The first keeps opened plaintext in a reused buffer, and the second changes what a read returns to every caller, so either is a decision of its own and neither is made here.

> **2026-12 ([Amendment 2](#amendment-2-2026-12--a-reader-opens-a-record-into-a-buffer-it-rents-and-clears-it)).** The first is taken: a reader opens the payload into a buffer it rents and clears. The restore allocates 36.5 KiB a file at format 12, against format 2's 35.7.

**What a person gets.** A restore, a drill or a verification of a set at format 10 or later, and the recovery tool's reads of it, copy the content of a record that did not compress out of its frame, without the decoder or its lock. A restore of small files is not measurably faster for it. Nothing written changes, and nothing a read says changes: a frame the copy declines is read or refused by the decoder as it was.

## Amendment 2 (2026-12) — a reader opens a record into a buffer it rents, and clears it

[Amendment 1](#amendment-1-2026-12--a-reader-takes-a-raw-frame-without-the-decoder) left a padded record's second buffer: the reader opened the payload into a buffer of its own, then copied or decoded the content into the plaintext it returns. It named two ways to drop one, and took neither. This amendment takes the first. Nothing on the wire changes, nothing a writer emits, and nothing a read returns.

**The decision.** A record whose payload is not its plaintext, one padded under `zstd-padme-v1` or compressed under `zstd-v1`, is opened into a buffer the reader rents from a pool. Its content is copied or decoded out into the plaintext the read returns, as before. Then the buffer is cleared over the length it was asked for, and handed back, on every outcome: read, refused by its padding or the decoder, failing authentication, or not matching its identifier. A record stored as it is opens into its plaintext, which the read returns, and rents nothing.

- **Cleared, because of what it held.** The buffer held what was decrypted, and the pool is shared: whoever rents the array next would otherwise find another read's plaintext in it. Clearing the length the read used is enough, since every reader clears what it used. It costs a fill of the payload's length, about the time of the copy.
- **Not the second way.** Handing back the content where it lies in the opened payload would drop the copy as well. But it changes what a read returns, an array of the plaintext, for each of its callers, and they keep it past the read. A buffer the reader rents is the reader's alone, and no caller sees it.

**What is built.** `Repository.Packing/BlobReader` rents the buffer, opens the record into it, and clears and returns it in a `finally`. The pool is the shared one, and a test may give a reader its own before the reads it watches.

**What holds it.** Red first: the pool tests did not compile against a reader with no pool, and with one it never rented. A padded read allocated 95 144 bytes against an unpadded read's 86 736.
- `Repository.Tests/Packing/OpenedPayloadBufferTests`: a padded record of 8 000 bytes that did not compress is read for what an unpadded one costs, give or take its padding: 86 928 bytes against 86 736, a median of 32 reads. A recording pool holds that every buffer a read rents goes back, cleared over what was asked, for a raw frame, a compressed frame, a decoder refusal, a padding refusal, a content mismatch, padded and not, and a record failing authentication. A record stored as it is rents nothing, and 64 reads at once each rent and return their own.
- `Repository.Tests/Packing/RawFrameReadTests` and the restore's end-to-end tests read as before.

**Mutants.** Six were tried against `OpenedPayloadBufferTests` and `RawFrameReadTests`, and all fail them: the buffer not cleared, not handed back, cleared over half its length, never rented, rented for a record stored as it is, and rented for a compressed record but not a padded one.

**Measured.** `restore-rate`'s restore of 80 000 files of 8 000 bytes at format 12, concurrency 4, on memory-backed storage, alternated with the build before over ten rounds, in both orders:

| Medians of ten | Before | Opened into a rented buffer |
|---|---:|---:|
| Allocated a file | 44.7 KiB (44.7–44.8) | 36.5 KiB (36.4–36.5) |
| The restore | 6.51 s (5.78–7.69) | 6.72 s (5.68–7.85) |
| Its processor | 16.23 s (15.13–20.17) | 17.00 s (15.03–20.68) |
| Collections | 32.5 | 28 |
| The collector's pauses | 0.68 s (0.60–0.85) | 0.81 s (0.69–0.88) |

Round by round, the restore moved by a median of −0.02 s (−0.91 to +1.19) and its processor by −0.26 s (−2.07 to +2.95), both within the runs' noise. The restore allocates a file's content once now, as format 2 does: 36.5 KiB a file against format 2's 35.7 in Amendment 1. The collector ran fewer times but paused a median of 0.13 s longer, in seven rounds of ten; that is not attributed.

**What a person gets.** A restore, a drill, a verification and the recovery tool read a padded or compressed record with one buffer of its content fewer, and hold no copy of its plaintext beyond what the read returns. A restore of small files is not measurably faster for it.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | The maintainer chose Q10 (b). The wire is built, tests first: `Domain/FormatVersions`, `Domain/FormatLimits`, `Domain/Profiles/CompressionProfile`, `Repository.Format/Compression/RecordPadding`, `Repository.Format/Records/RecordHeader`, `Repository.Packing/BlobWriter`, `Repository.Packing/BlobReader`, `Repository.Packing/RecordFraming`, `Repository/ArchiveSession`, `Repository/ManifestBuilder`, `Repository.Format/Descriptor/RepositoryDescriptorCodec` and `Repository/RepositoryLifecycle`, held by `Repository.Tests/Format/RecordPaddingTests`, `Repository.Tests/Packing/PaddedRecordTests` and the tests the Built list names. Format 10 is read and written; this build still creates at 9 until the second step. |
| 2026-12 | Accepted | Format 10 is the format this build creates and upgrades a set to, tests first: `Domain/FormatLimits`, with the committed `fixture-repository-v10`, `records-v10.json` from the specification's generator and fuzz seeds for a padded payload and header. Held by `Repository.ConformanceTests/FixtureRepositoryV10Tests`, `Repository.ConformanceTests/RecordFramingV10ConformanceTests`, `Hosts.Tests/CreatedFormatTests`, `Domain.Tests/FormatVersionsTests` and `Repository.FuzzTests/ParserFuzzTests`. Every decision is built, and Q10 is closed. |
| 2026-12 | Accepted | [Amendment 1](#amendment-1-2026-12--a-reader-takes-a-raw-frame-without-the-decoder): a reader takes a raw frame without the decoder, the first change ADR-0235 Amendment 5 named, tests first. A frame of exactly the raw shape §2 gives a record stored as it is, stating the record's length, is copied out outside the decoder's lock; every other frame goes to the decoder as before and its answer is the read's. Eleven mutants, all killed. Measured over ten rounds of the restore of 80 000 small files, alternated with the build before it and with format 2, it does not move format 12's restore beyond its noise, +0.05 s (−0.99 to +1.05): the decoder reads a raw frame about as fast as a copy, and the 3.2 to 3.9 µs a file Amendment 5 attributed to unpadding are the plaintext a reader allocates beside the opened payload, which the copy keeps. `Repository.Format/Compression/RecordPadding`, `Repository.Packing/BlobReader`, `Repository/RepositoryReader` and `PerformanceTests/RestoreRateBenchmark`, held by `Repository.Tests/Format/RawFrameCopyTests`, `Repository.Tests/Packing/RawFrameReadTests`, `Repository.Tests/EndToEnd/RestoreBreadthTests`, `Repository.FuzzTests/RawFrameCopyFuzzTests` and `Repository.FuzzTests/FuzzCorpus`. |
| 2026-12 | Accepted | [Amendment 2](#amendment-2-2026-12--a-reader-opens-a-record-into-a-buffer-it-rents-and-clears-it): a reader opens a padded or compressed record into a buffer it rents, the first way Amendment 1 named, tests first. The buffer is cleared over what it was asked for and handed back on every outcome, since it held what was decrypted; a record stored as it is opens into its plaintext and rents nothing. Six mutants, all killed. Over ten alternated rounds of the restore of 80 000 small files at format 12, it allocates 36.5 KiB a file against 44.7, as format 2 does, with time within noise: −0.02 s (−0.91 to +1.19). `Repository.Packing/BlobReader`, held by `Repository.Tests/Packing/OpenedPayloadBufferTests`. |
