# ADR-0223 — Format 9: a record's header states no plaintext length

**Status:** Accepted
**Date:** 2026-12
**Requirements:** NFR-SEC-001 (amended: no record's cleartext header states the plaintext length of what it holds, from format 9), FR-ARCH-009 (every record independently authenticated), FR-ARCH-012 (a blob's footer suffices to locate and read every record), NFR-COMP-004
**Related:** [Q29](../open-questions.md#q29--should-a-records-header-state-its-plaintext-length), [Q10](../open-questions.md#q10--padding-policy), [T-11](../threat-model.md#t-11-metadata-side-channels), [ADR-0052](0052-relocatable-records-format-v3.md) (format 3, whose records these are), [ADR-0067](0067-the-keyless-compactor.md) (the compactor), [ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md) and [ADR-0167](0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md) (a read before the envelope), [ADR-0202](0202-format-8-a-large-files-references-are-written-in-runs.md) (format 8, whose objects this keeps), [ADR-0014](0014-format-versioning-and-stability.md) (refuse by name), [ADR-0066](0066-the-format-upgrade-record.md) (the upgrade record)

**Built:**
- The wire (decisions 1 to 6): `Domain/FormatVersions` defines format 9 (`UnstatedRecordLengths`), whose containers are stamped 9, and `Domain/FormatLimits` reads and writes it while still creating format 8. `Repository.Format/Records/RecordHeader` parses a header by its container's stamp, refusing a format-9 header that states a length and an earlier one that states none, and frames a header that states none. `Repository.Format/Compression/ZstdSegmentDecompressor` reads the content size a zstd frame states. `Repository.Packing/RecordFraming` says what length an opened payload states. `Repository.Packing/BlobWriter` writes format-9 headers stating no length, recovers each record's length as it resumes a spool, and copies a record only into a container of its own stamp. `Repository.Packing/BlobReader` takes the length from the footer, or from the opened payload on a read by span alone, bounded before allocating, and takes a record's stamp from its header on a read before the envelope. `Repository/BlobCompactor` keeps one destination per stamp. `Repository.Format/Descriptor/RepositoryDescriptorCodec` adds feature `0x0009`, `unstated-record-lengths`, and `Repository/RepositoryLifecycle` lists it at format 9.
- The tests: `Repository.Tests/Packing/UnstatedRecordLengthTests` (a format-9 blob's headers state nothing and its footer each length; a record reads by footer and by span; a header made to state a length is damage both ways; a frame stating no size reads by footer and is refused by span; a frame claiming a terabyte is refused before allocation; an interrupted spool resumes with each length; a format-3 record is refused a format-9 blob and a format-9 one moves; a read before the envelope opens both stamps and fails closed on a header made to imply the other), `Repository.Tests/Format/RecordHeaderTests`, `Repository.Tests/Format/ZstdSegmentCodecTests`, `Repository.Tests/Format/RepositoryDescriptorCodecTests`, `Repository.Tests/Packing/BlobCompactionTests` (a repository upgraded to 9 compacts each record into a container of its own stamp), `Repository.Tests/EndToEnd/RecordHeaderLengthTests` (at format 9 a file that compresses states no size in cleartext, and one that does not shows its size as its stored length) and `Domain.Tests/FormatVersionsTests`.

- Format 9 as the default (decision 7): `Domain/FormatLimits` creates at 9, and the service's upgrade verb moves a set to it. The committed `fixture-repository-v9` is format 8's repository written at 9, its metadata records compressed where it saves, so it holds records whose length only the footer and their frames state beside incompressible ones stored as they are. `specifications/repository-format/conformance/vectors/records-v9.json` frames one record both ways. Their tests: `Repository.ConformanceTests/FixtureRepositoryV9Tests` (the descriptor names format 9 and its seven features; every blob is stamped 9; no header states a length; at least one record is compressed; every record reads by its span alone, its length taken from what it holds and equal to the footer's; both files restore byte for byte), `Repository.ConformanceTests/RecordFramingV9ConformanceTests`, `Hosts.Tests/CreatedFormatTests` (a set the service creates is format 9 listing `0x0009`) and `Domain.Tests/FormatVersionsTests`. `Repository.FuzzTests/ParserFuzzTests` fuzzes a format-9 header and the frame-size reader from seeds of each.

Every decision is built.

---

## Context

A record's 54-byte header is cleartext, because a reader scanning a blob for recovery must walk its records before it knows which key opens them ([04 §2](../../specifications/repository-format/04-record.md#2-framing)). Among its fields is `logical_length`, the plaintext length of what the record holds. A file no larger than one segment is one record, so a store reads the exact size of every such file without any key, whether it compressed or not ([T-11](../threat-model.md#t-11-metadata-side-channels), `Repository.Tests/EndToEnd/RecordHeaderLengthTests`).

The header does not need the length to walk a blob: `stored_length` frames the next record. Nothing else in the cleartext needs it either. A blob's encrypted footer states each record's logical length ([05 §3.1](../../specifications/repository-format/05-blob.md#31-record-table)), and a reader holding the footer already checks the header's against it. A read that holds no footer, only an index entry's span ([ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md)), sized its decompression from the header. But a record stored uncompressed is its stored length, and every frame the codec writes states its content size, inside the ciphertext.

The maintainer chose [Q29](../open-questions.md#q29--should-a-records-header-state-its-plaintext-length) (b): from a new format version the header states no plaintext length.

## Decision

### 1. A format-9 header states no plaintext length

From format 9 a record's header holds zero in `logical_length`. Every other field is where format 3 put it, and every other rule of 04 §2.1 holds. A format-9 header that states a length was not written by a conforming writer and is a damage finding; a header of an earlier container that states zero is a damage finding, as it always was. A format-9 record stored uncompressed is not held to a length its header does not state.

### 2. A format-9 container is stamped 9

A format-9 repository stamps its metadata and data blobs 9, where formats 3 to 8 stamped them 3. Its records are otherwise format 3's byte for byte: the carried nonce, the object's key, the sealed share in the data plane, and the 51-byte associated data, which names the stamp. The stamp has to move because a reader parses a header before it holds any key, and which rule the header answers to must be known from the container. An upgraded repository holds both, and the forensic scan and the recovery tool read a blob without knowing the repository's version. Because the stamp is associated data, a format-9 record presented as format 3's opens nowhere.

### 3. A read takes the length from what an authenticated source states

A read through the footer takes the record's length from the footer's sealed record table, and holds a format-9 record to it. A read by its span alone takes it from the record's opened payload once the tag has opened it: the stored length of a record stored uncompressed, and the content size its zstd frame states of one compressed. A frame that states none is refused, since nothing a reader can trust then says how long the record is. Whichever source said it, the length is held to 1 byte to 64 MiB before anything is allocated for it, the decompressor still refuses a frame that produces any other number of bytes, and 04 §6 step 7 still re-hashes the plaintext.

That bound now holds for every container. A read by span used to size its buffer from the header's `logical_length` unchecked, and the field is not in the associated data, so an altered header could ask for any allocation.

### 4. A writer resuming a spool recovers each length

The resume walk opens each spooled record to prove its tag (05 §6.2). A format-9 header states no length, and the footer the walk rebuilds must, so it takes each from the payload it just opened, as a reader by span does. A payload that states none, or a length out of bounds, is not one this writer sealed, and the walk restarts.

### 5. A record moves only between containers of its stamp

A record's associated data names the stamp of the container it was sealed in, so its bytes open only in a container of that stamp. Copied into another they would never open again, with an index entry pointing at them. `AppendSealedRecordAsync` takes the source's stamp and refuses a copy into a container of another. The compactor keeps one open destination per stamp: in a repository upgraded to 9, a format-3 record is carried into a format-3 blob and a format-9 record into a format-9 one.

So the channel closes for what is written at format 9. Records written before an upgrade keep stating their lengths, and compaction, which never opens a record, keeps them in containers that do.

### 6. A read before the envelope takes the stamp its header implies

A reader framing a blob before reading its envelope ([ADR-0166](0166-a-format-3-data-record-is-read-without-its-blobs-envelope.md), [ADR-0167](0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md)) guesses the container. It takes each record's stamp from its header: a stated length means format 3 and none means format 9. The guess is checked by the tag, as the rest of an assumed framing is. A header altered to imply the other fails closed, its caller frames the blob from its envelope, and the envelope's stamp finds the header damaged. An upgraded repository's older blobs therefore cost no extra read.

### 7. Format 9 lands in two steps

The first step reads and writes format 9 and still creates format 8 (`Domain/FormatLimits`); the service's upgrade verb moves a set to the format the build creates, so that build makes no format-9 repository, and its successor writes what it reads. The second step makes 9 the format a new repository is created at and a set is upgraded to ([ADR-0066](0066-the-format-upgrade-record.md)), and commits `fixture-repository-v9`, a records-v9 conformance vector and a fuzz seed (NFR-COMP-004). A format-9 descriptor lists feature `0x0009`, `unstated-record-lengths`, beside format 8's, and no earlier one may, so a reader that predates format 9 refuses the repository by that name rather than reporting every header as damage.

## Consequences

- A store no longer reads a compressed record's plaintext length from its header: for a file of one segment, its size.
- **It still reads every record's stored length,** which is the compressed size, the channel Q10's padding addresses. A record stored uncompressed — anything the threshold judged incompressible — has a stored length equal to its plaintext length. So a file of one segment that does not compress still shows its exact size. Format 9 closes the header's channel; it does not close that one, and padding is what would.
- A read by span of a compressed record cannot know its length before opening it. That costs nothing: its stored length is known, and the decompression buffer is sized after the tag, as before.
- Records keep their size. No byte is added: the length a read needs was already inside every ciphertext or equal to the stored length.

## Alternatives considered

- **(a) Keep the length, and record it.** The channel stays. Rejected by the maintainer.
- **(c) State the length rounded to a bucket.** Narrows rather than closes, and costs the same format change.
- **An encrypted length in the record's prefix.** Twelve or more bytes a record, to say what the frame and the stored length already say.
- **Keep the stamp at 3 and decide the header rule by the descriptor's version.** A reader of one blob does not always hold the descriptor, and an upgraded repository holds containers written under both rules.

## What this record does not do

It changes no standalone record. An index delta, checkpoint, journal record or snapshot object is stamped 1 by [ADR-0014](0014-format-versioning-and-stability.md) Amendment 1, holds no file's content, and its header still states its length; its stored size is visible as the object's size in any case. It does not pad. It does not rewrite records written before an upgrade.

## Status history

| Date | Status | Note |
|---|---|---|
| 2026-12 | Accepted | The maintainer chose Q29 (b). The wire is built, tests first: `Domain/FormatVersions`, `Domain/FormatLimits`, `Repository.Format/Records/RecordHeader`, `Repository.Format/Compression/ZstdSegmentDecompressor`, `Repository.Packing/RecordFraming`, `Repository.Packing/BlobWriter`, `Repository.Packing/BlobReader`, `Repository/BlobCompactor`, `Repository.Format/Descriptor/RepositoryDescriptorCodec` and `Repository/RepositoryLifecycle`, held by `Repository.Tests/Packing/UnstatedRecordLengthTests` and the tests the Built list names. Format 9 is read and written; this build creates at 8 and upgrades to 8 until the second step. The service's messages that named the creation default as the newest format it writes name format 9. |
| 2026-12 | Accepted | Format 9 is the format this build creates and upgrades a set to, tests first: `Domain/FormatLimits`, with the committed `fixture-repository-v9`, `records-v9.json` from the specification's generator and fuzz seeds for a format-9 header and a frame. Held by `Repository.ConformanceTests/FixtureRepositoryV9Tests`, `Repository.ConformanceTests/RecordFramingV9ConformanceTests`, `Hosts.Tests/CreatedFormatTests`, `Domain.Tests/FormatVersionsTests` and `Repository.FuzzTests/ParserFuzzTests`. Every decision is built, and Q29 is closed. |
