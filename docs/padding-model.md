# Padding model — what each scheme costs, and what a stored length still says

**Status:** published · **Informs:** [Q10](open-questions.md#q10--padding-policy), decided as (b), built as format 10 and closed ([ADR-0224](adr/0224-format-10-a-records-stored-length-is-padded.md)) · **Decides nothing:** the choice was the maintainer's

---

## Question under test

From format 9 a record's header states no plaintext length ([ADR-0223](adr/0223-format-9-a-records-header-states-no-plaintext-length.md)). What a store still reads of a record's size is its stored length: the compressed size of a record that compressed, and the exact plaintext length of one stored uncompressed. So a file of one segment that does not compress shows a store its size ([T-11](threat-model.md#t-11-metadata-side-channels)). Padding the stored length is the mitigation T-11 names, and Q10 asks what granularity, at what storage cost, and whether per set or per repository. No scheme had a number behind it. This models five against none.

## Method

`PaddingModelBenchmark` (`tests/FallbackPlan.PerformanceTests`, run with `dotnet run -c Release -- padding-model`) is deterministic and takes about six seconds. It pads a record's payload of L bytes to:

| Scheme | Stored length |
|---|---|
| none | L |
| power of two | the next power of two at or above L |
| Padmé | L with all but its top ⌊log₂ ⌊log₂ L⌋⌋ + 1 bits rounded up, which leaks O(log log L) bits for at most 12 % more (Nikitin et al., *Reducing Metadata Leakage from Encrypted Files and Communication with PURBs*, PETS 2019) |
| 4 KiB granule | L rounded up to a multiple of 4 KiB |
| 64 KiB granule | L rounded up to a multiple of 64 KiB, the smallest segment size |
| segment size | the segment size, 1 MiB, for every record |

It has two halves.

- **By band, with no corpus.** For each band of lengths it gives how many stored lengths a scheme pads the band to, and the most and the mean it adds. The mean weights each length as if lengths were spread evenly over their logarithm within the band.
- **Scale M's million files.** Each file is cut into the default 1 MiB `fixed-v1` segments. For each file the model takes what a store sees: its record count and its last record's stored length. It then counts how many of the million files share that.

The assumptions are stated rather than hidden:

- **Every record is stored uncompressed,** which is the case in which the stored length is exact. A record that compressed is a shorter payload put through the same function, so the band tables hold for it. The corpus does not model compression.
- **File sizes are log-normal, with the mean scale M states:** 5 TB over a million files ([reference scales](requirements/non-functional.md#reference-scales)). The median is the assumption, because nothing in the requirements pins it, so it is run at 4, 16 and 64 KiB. [Q5](open-questions.md#q5--segmentation-default)'s corpus would replace this. The corpora were fitted only to that mean, yet they land on 5.28 to 5.49 records a file against the reference scales' five references a version.
- **A store knows which records are one file's.** Consecutive writing makes that likely, and it is the worst case for the set. Every record of a file but its last is a full segment, and a full segment stored uncompressed has the same length as every other, so it needs no padding.
- **Each file is stored once.** A set that keeps versions pays the padding again on each new version's last record.

## Results

### By band

Distinct stored lengths a band is padded to. The bits a stored length can carry are log₂ of this count.

| Length | none | power of two | Padmé | 4 KiB granule | 64 KiB granule | segment size |
|---|---:|---:|---:|---:|---:|---:|
| 1 B – 1 KiB | 1,023 | 11 | 76 | 1 | 1 | 1 |
| 1 – 4 KiB | 3,072 | 3 | 33 | 1 | 1 | 1 |
| 4 – 16 KiB | 12,288 | 3 | 33 | 4 | 1 | 1 |
| 16 – 64 KiB | 49,152 | 3 | 33 | 13 | 1 | 1 |
| 64 – 256 KiB | 196,608 | 3 | 65 | 49 | 4 | 1 |
| 256 KiB – 1 MiB | 786,432 | 3 | 65 | 193 | 13 | 1 |

Mean bytes added, as a share of the length:

| Length | none | power of two | Padmé | 4 KiB granule | 64 KiB granule | segment size |
|---|---:|---:|---:|---:|---:|---:|
| 1 B – 1 KiB | 0 % | 31.1 % | 2.1 % | 896× | 14,348× | 229,590× |
| 1 – 4 KiB | 0 % | 44.2 % | 2.3 % | 116.5 % | 34× | 553× |
| 4 – 16 KiB | 0 % | 44.3 % | 2.3 % | 32.2 % | 765.7 % | 138× |
| 16 – 64 KiB | 0 % | 44.3 % | 2.3 % | 7.1 % | 116.4 % | 34× |
| 64 – 256 KiB | 0 % | 44.3 % | 1.1 % | 1.7 % | 32.2 % | 765.6 % |
| 256 KiB – 1 MiB | 0 % | 44.3 % | 1.1 % | 0.4 % | 7.1 % | 116.4 % |

Most bytes added, as a share of the length:

| Length | none | power of two | Padmé | 4 KiB granule | 64 KiB granule | segment size |
|---|---:|---:|---:|---:|---:|---:|
| 1 B – 1 KiB | 0 % | 99.6 % | 11.6 % | 4,095× | 65,535× | 1,048,575× |
| 1 – 4 KiB | 0 % | 99.9 % | 6.2 % | 300.0 % | 63× | 1,023× |
| 4 – 16 KiB | 0 % | 100.0 % | 6.2 % | 100.0 % | 15× | 255× |
| 16 – 64 KiB | 0 % | 100.0 % | 6.2 % | 25.0 % | 300.0 % | 63× |
| 64 – 256 KiB | 0 % | 100.0 % | 3.1 % | 6.2 % | 100.0 % | 15× |
| 256 KiB – 1 MiB | 0 % | 100.0 % | 3.1 % | 1.6 % | 25.0 % | 300.0 % |

### A full segment

A full segment needs no padding. But any byte that a padding profile's framing added to it would carry it to the next stored length above 1 MiB:

| Scheme | Next stored length above 1 MiB | Added to every full segment |
|---|---:|---:|
| power of two | 2,097,152 B | 100.0 % |
| Padmé | 1,081,344 B | 3.1 % |
| 4 KiB granule | 1,052,672 B | 0.4 % |
| 64 KiB granule | 1,114,112 B | 6.2 % |
| segment size | 2,097,152 B | 100.0 % |

### Scale M's million files

The column headings below mean:

- **Added a file:** the mean bytes padding adds to each file.
- **Over scale M:** that mean times a million files, against 5 TB.
- **Files of one record:** the bytes added as a share of those files' own bytes.
- **Alone:** the files whose record count and last stored length no other file in the million shares.
- **Sharing it:** for the median file of one record, the number of files, itself included, with the same stored length.

**Median 4 KiB** (σ = 3.77, seed 20261204). The sampled mean is 4.80 MB a file, there are 5.49 records a file, and 93.0 % of files are one record.

| Scheme | Added a file | Over scale M | Files of one record | Alone | Alone, one record | Sharing it, one record |
|---|---:|---:|---:|---:|---:|---:|
| none | 0 | 0 % | 0 % | 19.3 % | 13.2 % | 36 |
| power of two | 32.6 KiB | 33 GB, 0.7 % | 40.1 % | 0.1 % | 0 % | 59,840 |
| Padmé | 1.0 KiB | 1 GB, 0.020 % | 1.2 % | 0.7 % | 0 % | 4,267 |
| 4 KiB granule | 2.6 KiB | 3 GB, 0.054 % | 4.7 % | 0.9 % | 0 % | 499,121 |
| 64 KiB granule | 51.1 KiB | 52 GB, 1.0 % | 92.5 % | 0.2 % | 0 % | 768,705 |
| segment size | 938.0 KiB | 961 GB, 19.2 % | 17× | 0.059 % | 0 % | 929,581 |

**Median 16 KiB** (σ = 3.38, seed 20261205). The sampled mean is 4.62 MB, there are 5.28 records a file, and 89.0 % of files are one record.

| Scheme | Added a file | Over scale M | Files of one record | Alone | Alone, one record | Sharing it, one record |
|---|---:|---:|---:|---:|---:|---:|
| none | 0 | 0 % | 0 % | 26.0 % | 17.1 % | 12 |
| power of two | 48.5 KiB | 50 GB, 1.0 % | 40.1 % | 0.2 % | 0 % | 71,647 |
| Padmé | 1.5 KiB | 1 GB, 0.030 % | 1.2 % | 0.8 % | 0 % | 3,746 |
| 4 KiB granule | 2.4 KiB | 2 GB, 0.048 % | 2.8 % | 1.0 % | 0 % | 47,448 |
| 64 KiB granule | 46.5 KiB | 48 GB, 1.0 % | 56.4 % | 0.3 % | 0 % | 659,095 |
| segment size | 896.2 KiB | 918 GB, 18.4 % | 11× | 0.065 % | 0 % | 890,301 |

**Median 64 KiB** (σ = 2.94, seed 20261206). The sampled mean is 4.83 MB, there are 5.42 records a file, and 82.8 % of files are one record.

| Scheme | Added a file | Over scale M | Files of one record | Alone | Alone, one record | Sharing it, one record |
|---|---:|---:|---:|---:|---:|---:|
| none | 0 | 0 % | 0 % | 35.7 % | 22.7 % | 5 |
| power of two | 72.1 KiB | 74 GB, 1.5 % | 39.8 % | 0.2 % | 0 % | 79,465 |
| Padmé | 2.2 KiB | 2 GB, 0.044 % | 1.2 % | 0.9 % | 0 % | 3,433 |
| 4 KiB granule | 2.1 KiB | 2 GB, 0.044 % | 1.6 % | 1.1 % | 0 % | 15,404 |
| 64 KiB granule | 40.8 KiB | 42 GB, 0.8 % | 32.0 % | 0.3 % | 0 % | 500,564 |
| segment size | 832.3 KiB | 852 GB, 17.0 % | 667.9 % | 0.058 % | 0 % | 827,599 |

## What it shows

**Unpadded, a store reads a great deal.** Depending on the median, 19 to 36 % of scale M's files show a store something no other file in the repository shares. Of the files of one record, 13 to 23 % are alone, and the median one's stored length is shared by only 5 to 36 files out of a million, itself included.

**Every scheme leaves no file of one record alone.** The schemes differ in how large the crowd is and in what they cost:

| Scheme | Cost | Crowd a file of one record shares | What it leaks |
|---|---|---|---|
| Padmé | 1.0 to 2.2 KiB a file, at most 0.044 % of scale M; about 1.2 % on files of one record, never more than 12 % on any record | 3.4 to 4.3 thousand files | 33 to 65 stored lengths in each band of two octaves above 1 KiB, about five or six bits |
| Power of two | 40 % on files of one record, and up to 1.5 % of scale M | 60 to 79 thousand files, 14 to 23 times Padmé's | One stored length an octave |
| 4 KiB granule | About as cheap as Padmé at scale M, 0.044 to 0.054 %; 1.6 to 4.7 % on files of one record | 15 to 499 thousand files: what it hides depends on the corpus, because every small file pads to 4 KiB | Most where files are largest: 193 stored lengths between 256 KiB and 1 MiB |
| 64 KiB granule | A third to nine-tenths more on files of one record, and up to 1.0 % of scale M | 501 to 769 thousand files | One stored length below 64 KiB; 13 between 256 KiB and 1 MiB |
| Segment size | 17 to 19 % of scale M, and 6.7 to 17 times the bytes of the files of one record | 828 to 930 thousand files: every file of one record among all the others | Nothing but a file's record count |

**What no scheme hides.**

- **The record count of a larger file.** A file of more than one record shows a store how many it has, which gives its size to within a segment. That alone leaves 0.06 to 1.1 % of files alone under every scheme.
- **The timing and volume channels** that T-11 already names.
- **A compressed full segment.** It is a payload shorter than a segment, so under a scheme it is padded too, at its band's cost: under Padmé, at most 3.1 % and 1.1 % on the mean between 256 KiB and 1 MiB.

## What building a scheme would need

These points are not modelled. They are what the format and the reuse rules say any scheme would meet.

1. **A compression profile of its own.** Profile `none` states a record's length as its stored length ([04 §2.1](../specifications/repository-format/04-record.md#21-field-constraints)). Profile `zstd-v1` forbids skippable frames, raw blocks and trailing input ([10 §4.1](../specifications/repository-format/10-compression.md#41-frame-requirements)). A padding profile would carry one zstd frame that states its content size, using raw blocks for content that does not compress. One skippable frame of padding would follow it (RFC 8878 §3.1.2). A reader by span would then take the length from the frame, as format 9's does. A reader that predates the profile refuses the record ([00 §3](../specifications/repository-format/00-conventions.md#3-profiles)). For that refusal to come by name before a restore starts, a repository that uses the profile would name it in its descriptor, as format 9 names `0x0009` ([ADR-0014](adr/0014-format-versioning-and-stability.md)).
2. **A full segment left as it is.** That profile's framing would add bytes to a full segment and carry it into the next stored length, which the table above prices at 3.1 % of every full segment under Padmé. Full segments carry most of scale M's bytes, so that alone would cost more than all the rest of the padding. A full segment stored uncompressed would therefore stay under `none`.
3. **The scope, which the reuse rule sets.** A segment is reused when its content identifier, logical length, segmentation profile and parameters match ([09 §5](../specifications/repository-format/09-segmentation.md#5-deduplication-domain)). Its compression profile is not part of that. A set that pads therefore reuses a record that another set stored unpadded, from any writer under the default `repository` trust domain, and the reverse also happens. Per set, padding holds only for content no unpadded set stored first, unless the padding joins the reuse key. That costs a second copy of whatever a padded set and an unpadded one share. Per repository, padding holds without that cost.
4. **What was written before.** The compactor never opens a record, so it cannot pad one. A repository that turns padding on keeps its earlier records' lengths, just as a repository upgraded to format 9 keeps its format-3 records' stated lengths.

## What it costs the writer, measured

The model above counts bytes. Once format 10 was built, `PaddingCostBenchmark` measured what padding costs the pipeline. It is in `tests/FallbackPlan.PerformanceTests`, run with `dotnet run -c Release -- padding-cost [mebibytes] [rounds]`.

It archives the same data at format 9 and at format 10, alternating the order every round. The store discards what it is given, and every record's stored length is summed from the archive's record tables. It uses three shapes, chosen for what padding does to each:

- **Mixed data at `fixed-v1`** compresses, so every segment is a frame copied into place behind its padding.
- **Random data at `fixed-v1`** is all full segments, which padding leaves as they are. This is the control: format 10 does no padding work on its data records.
- **Random data at `cdc-v1`** is segments of every length that do not compress, so each is framed raw and padded. This is the most padding can cost a byte.

Two runs in this four-core container, at the default concurrency of 2:

| Shape | Format | 64 MiB × 5: median MiB/s | 128 MiB × 9: median MiB/s | Stored ÷ logical |
|---|---:|---:|---:|---:|
| mixed, fixed-v1 1 MiB | 9 | 305.5 | 533.1 | 0.5019 |
| mixed, fixed-v1 1 MiB | 10 | 303.0 | 516.3 | 0.5156 |
| random, fixed-v1 1 MiB | 9 | 403.0 | 560.6 | 1.0000 |
| random, fixed-v1 1 MiB | 10 | 401.3 | 544.8 | 1.0000 |
| random, cdc-v1 | 9 | 322.2 | 425.7 | 1.0000 |
| random, cdc-v1 | 10 | 311.2 | 416.0 | 1.0121 to 1.0126 |

**The time padding costs is below what this container can measure.** In the second run, format 10 was 2.3 to 3.2 % slower on every shape. That includes the control, where it does no padding work on the data records, so that much difference is noise. Each format's spread was wider still: 359 to 634 MiB/s on one shape. The first run's differences, under 1 % on the two `fixed-v1` shapes and 3.4 % on `cdc-v1`, fall inside the same noise. Padding is one copy of a payload, which is small beside compressing, hashing and encrypting it.

**The bytes it costs are exact and repeat.**

- **Compressible data:** 2.7 %. Its frames are about 514 KiB, just past a power of two, where Padmé's 16 KiB step costs most.
- **Segments framed raw:** 1.2 to 1.3 %.
- **Full segments:** nothing.

All three are within the band figures the model gives for those lengths.

The memory gate agrees over a larger run. Since it archives at the format this build creates ([phase-2 benchmarks, twelfth run](phase-2-benchmarks.md#twelfth-run--the-gate-and-the-writer-benchmarks-at-the-format-this-build-creates)), its 64 GiB of unique content at `cdc-v1`'s defaults is stored at 1.0116 of its length at format 10, where format 2 stored it at 1.0001, in 1,020 blobs where format 2 needed 1,008.

## What this does not settle

Which scheme to use, if any, at what scope, and whether it is on by default are Q10's to decide. The model does not measure a real corpus. The CPU cost of padding, which it left open, is measured above.
