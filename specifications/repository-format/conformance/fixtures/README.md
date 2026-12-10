# Conformance fixtures

Committed, frozen repositories for cross-implementation and cross-version
verification (wave F7; NFR-COMP-004). Everything here is **synthetic**: fixed
test keys, fixed salts, generated content. Nothing originates from a real
machine, and nothing here is secret.

## fixture-repository-v2

A complete, tiny **write-only** repository (ADR-0042; format 2,
specification 03 §9): a deterministic 200 000-byte `fixture.bin`
(concatenated `SHA-256(BE64(i))`) as four `fixed-v1` 64 KiB segments,
compression `none`, and the six-step sequence layout a real publication
produces (specification 08 §2: 1 intent · 2 data blob · 3 metadata blob ·
4 standalone snapshot · 5 delta · 6 retirement) — with **no key object
anywhere**: the descriptor records the sealing public key, the KDF salt and
the parameters, and every key derives from the fixture passphrase
`fallbackplan-fixture-v2-passphrase` (deliberately small Argon2id parameters
— 8 MiB, 1 iteration, 1 lane — below the creation minimums, accepted on open
with a warning per specification 03 §2, so the suite stays fast; a
fixture-speed decision, not an endorsement). The data blob's records are
sealed under a per-blob content key wrapped to the repository public key;
its footer — the structure plane — opens under the metadata class key.

| Object | What it is |
|---|---|
| `repository-format` | Descriptor: repository id, format 2, the sealing public key, the KDF salt and parameters, `unstable_format = true` |
| `blobs/data/…` | One sealed data blob: `fixture.bin` as four segments |
| `blobs/meta/…` | One metadata blob: file-version, tree, policy, and signed snapshot manifests |
| `snapshots/…` | The standalone `FBPKSREC` copy of the signed snapshot |
| `index/delta/…` | One signed index delta covering both blobs |
| `journal/…` | The write intent (sequence 1) and its retirement (sequence 6) |

**Provenance and the read contract.** The generator is
`tests/FallbackPlan.Repository.ConformanceTests/FixtureRepositoryBuilder.cs`,
which every fixture drives with its own identity. There is **no
byte-identical regeneration**: sealing takes a fresh random content key and a
fresh ephemeral X25519 share per blob, by design, so no two generations share
bytes. What this committed copy freezes is the **read contract**, enforced by
`FixtureRepositoryV2Tests` on every run: the descriptor verifies by
derive-and-compare (and refuses the wrong passphrase), the derived write
bundle alone opens the structure plane — record tables, manifests, catalogue
rebuild, journal — and answers `ContentSealed` for content, and the
passphrase-derived authority restores `fixture.bin` byte-identically.

## fixture-repository-v3

The same six objects and the same deterministic `fixture.bin`, written at
**format 3** ([ADR-0052](../../../../docs/adr/0052-relocatable-records-format-v3.md)
Amendment 1) under the passphrase `fallbackplan-fixture-v3-passphrase`. What
differs on disk is the whole point of the revision: the descriptor declares
format 3 and `relocatable-records` as a **required** feature, so a reader
that does not implement it refuses the repository by name instead of
misreading it; the data blob's envelope carries **no** sealed share, because
each of its records carries one in its own prefix; and every record — in both
the data and metadata blobs — carries a random 12-byte nonce and is keyed to
its object rather than to its container. Metadata blobs are stamped 3 here,
where a format-2 repository stamps its metadata blobs 1. The standalone
snapshot and the journal records stay format-1 containers, as they do in
every repository: they are never inside a blob and never relocated.

Byte-identical regeneration is further out of reach than for format 2, not
closer — a format-3 record draws a fresh nonce and a fresh share each.
`FixtureRepositoryV3Tests` holds the same read contract on these bytes, and
one more that only frozen bytes can establish: a data record lifted verbatim
out of this blob, and appended into a blob written later by a different
writer under a different salt at a different ordinal, still opens.

## fixture-repository-v4

The same six objects and the same deterministic `fixture.bin`, written at
**format 4** ([ADR-0096](../../../../docs/adr/0096-format-4-an-index-generation-per-delta.md))
under the passphrase `fallbackplan-fixture-v4-passphrase`. Format 4 changes
the index delta and nothing else, so everything sealed here is format 3's and
stamped 3. What differs on disk is the descriptor, which declares format 4
and lists `index-generations` beside `relocatable-records` as **required**
features, so a reader that does not rank by index generation refuses the
repository by name; and the one delta, which carries key 12,
`index_generation`, at 1, the first any repository holds.

`FixtureRepositoryV4Tests` holds the read contract on these bytes: the
descriptor names format 4 and both features, every blob is stamped 3, the
index loads with no finding and every entry ranks at index generation 1, a
catalogue rebuilt from it holds that as its highest, and the passphrase
restores `fixture.bin` byte for byte. Regeneration is no more byte-identical
than format 3's.

## fixture-repository-v5

The same six objects and the same deterministic `fixture.bin`, written at
**format 5** ([ADR-0097](../../../../docs/adr/0097-format-5-a-checkpoint-carries-its-deltas.md))
under the passphrase `fallbackplan-fixture-v5-passphrase`, plus a seventh: a
checkpoint at sequence 7 (`index/checkpoint/…`) carrying the one delta's
stored bytes at key 10, beside its identifier. Format 5 changes the
checkpoint and nothing else, so the delta is format 4's, carrying index
generation 1, and everything sealed is format 3's and stamped 3. The
descriptor declares format 5 and lists `delta-checkpoints` beside
`index-generations` and `relocatable-records` as **required** features.

`FixtureRepositoryV5Tests` holds the read contract on these bytes: the
descriptor names format 5 and its three features, every blob is stamped 3,
the index loads with no finding from the checkpoint without fetching the
delta at its key, the checkpoint carries nothing of its own, the same index
loads from a copy with the delta gone from its key, and the passphrase
restores `fixture.bin` byte for byte. Regeneration is no more
byte-identical than format 3's.

## fixture-repository-v6

The same seven objects, written at **format 6**
([ADR-0184](../../../../docs/adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md))
under the passphrase `fallbackplan-fixture-v6-passphrase`. Format 6 changes
what a manifest may say and nothing else, so the checkpoint carries the one
delta as at format 5, and everything sealed is format 3's and stamped 3. The
descriptor declares format 6 and lists `file-flags-and-link-forms` beside
`delta-checkpoints`, `index-generations` and `relocatable-records` as
**required** features.

The snapshot's tree holds two entries. `fixture.bin` is the same file, whose
manifest keeps the no-dump flag in metadata key 11. `fixture-junction` is a
link to `C:\FixtureFolder` whose manifest carries key 14 at 1, naming it a
mount point, as a Windows junction is.

`FixtureRepositoryV6Tests` holds the read contract on these bytes: the
descriptor names format 6 and its four features, every blob is stamped 3,
the index loads with no finding and its delta is carried in the checkpoint,
a catalogue rebuilds with no finding, the file's manifest keeps the no-dump
flag and the passphrase restores `fixture.bin` byte for byte, and the
junction's manifest names it a mount point with its target. Regeneration is
no more byte-identical than format 3's.

## fixture-repository-v7

The same seven objects, written at **format 7**
([ADR-0197](../../../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md))
under the passphrase `fallbackplan-fixture-v7-passphrase`. Format 7 changes
what a capture failure may say and nothing else, so the checkpoint carries
the one delta as at format 5, the manifests are format 6's, and everything
sealed is format 3's and stamped 3. The descriptor declares format 7 and
lists `stand-in-failures` beside `file-flags-and-link-forms`,
`delta-checkpoints`, `index-generations` and `relocatable-records` as
**required** features.

The tree holds format 6's two entries: `fixture.bin`, whose manifest keeps
the no-dump flag, and `fixture-junction`, whose manifest names it a mount
point. The snapshot is partial (`capture_status` 2), and the metadata blob
holds one manifest more, an error manifest. Its one failure names
`fixture.bin`, which the tree still holds, with reason 3, I/O error, and
key 4, `stands_in`, at 1, saying that what stands there is what the
snapshot before held.

`FixtureRepositoryV7Tests` holds the read contract on these bytes: the
descriptor names format 7 and its five features, every blob is stamped 3,
the index loads with no finding and its delta is carried in the checkpoint,
a catalogue rebuilds with no finding, both manifests keep what format 6's
do, the passphrase restores `fixture.bin` byte for byte, and the snapshot
is partial and its one failure names the file and carries key 4.
Regeneration is no more byte-identical than format 3's.

## fixture-repository-v8

The same objects, written at **format 8**
([ADR-0202](../../../../docs/adr/0202-format-8-a-large-files-references-are-written-in-runs.md))
under the passphrase `fallbackplan-fixture-v8-passphrase`, and one file more.
Format 8 changes how a large file is described and nothing else, so the
failure is format 7's, the other manifests format 6's, the checkpoint
carries the one delta as at format 5, and everything sealed is format 3's
and stamped 3. The descriptor declares format 8 and lists `reference-runs`
beside `stand-in-failures`, `file-flags-and-link-forms`, `delta-checkpoints`,
`index-generations` and `relocatable-records` as **required** features.

The tree holds format 7's two entries and `fixture-runs.bin`, whose manifest
lists two reference runs in key 15 and holds no segment reference or hole of
its own. The first run holds `fixture.bin`'s first 64 KiB segment and 262 143
one-byte holes, 262 144 pieces, which is full; the second holds its second
segment, ending at the file's length. The file reuses those segments, so the
runs are all it adds, and the first run is most of the fixture's size: its
holes encode to about 1.8 MB, uncompressed as every manifest is.

`FixtureRepositoryV8Tests` holds the read contract on these bytes: what
`FixtureRepositoryV7Tests` holds, the descriptor naming format 8 and its six
features, and the runs file: its manifest lists two runs, the first full,
the second ending at its length, and it restores byte for byte through them.
Regeneration is no more byte-identical than format 3's.

## fixture-repository-v9

The same objects, written at **format 9**
([ADR-0223](../../../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md))
under the passphrase `fallbackplan-fixture-v9-passphrase`. Format 9 stops a
record's header stating its plaintext length, so every blob is stamped **9**
and every record header holds zero in `logical_length`; the tree, its runs
file, the failure, the manifests and the index are format 8's. The
descriptor declares format 9 and lists `unstated-record-lengths` beside the
six features before it as **required**.

Unlike every fixture before it, its metadata records are compressed where
the storage threshold says it saves, as the product's are (10 §6), and its
policy manifest says `zstd-v1` at 50 permille. That is what gives a format-9
reader something to do: a compressed record's plaintext length is stated
only by the footer's record table and by its own frame, and the fixture's
first run, about 1.8 MB of holes, compresses to a few kilobytes, which is
why this fixture is a fifth the size of format 8's. `fixture.bin`'s segments
are SHA-256 output, do not compress, and are stored as they are, so their
stored length is their size — the channel format 9 leaves to padding.

`FixtureRepositoryV9Tests` holds the read contract on these bytes: what
`FixtureRepositoryV8Tests` holds, the descriptor naming format 9 and its
seven features, every blob stamped 9, no header stating a length, at least
one compressed record, and every record read by its span alone — no footer —
with its length taken from what it holds and equal to the footer's.
Regeneration is no more byte-identical than format 3's.

## fixture-repository-v10

The same objects, written at **format 10**
([ADR-0224](../../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md))
under the passphrase `fallbackplan-fixture-v10-passphrase`. Format 10 pads
every record a writer frames: each is stored under `zstd-padme-v1`, a
skippable frame of zeroes and then one Zstandard frame stating its content
size, at the frame's Padmé length ([10 §4.2](../../10-compression.md#42-padded-records-zstd-padme-v1)).
The metadata records are compressed as format 9's are and then padded;
`fixture.bin`'s last segment, 3 392 bytes that do not compress, is framed
raw and padded to 3 456; its three full 64 KiB segments are left as they
are, under `none`, since every full segment is that length already. The
blobs are stamped **9**, as format 9's are, and the descriptor declares
format 10 and lists `padded-records` beside the seven features before it as
**required**.

`FixtureRepositoryV10Tests` holds the read contract on these bytes: what
`FixtureRepositoryV9Tests` holds, the descriptor naming format 10 and its
eight features, every padded record at a Padmé length, exactly the three
full segments left as they are, the last segment padded, and every record
read by its span alone with its length taken from its frame past its
padding. Regeneration is no more byte-identical than format 3's.

## fixture-repository-v11

The same objects, written at **format 11**
([ADR-0234](../../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md))
under the passphrase `fallbackplan-fixture-v11-passphrase`. Format 11 lets a
folder's tree name, in key 6, the accounts and groups its entries' access
lists name by number ([06 §5.1](../../06-manifests.md#51-account-names)), so
this fixture gives one something to name. `fixture.bin` carries a Linux
access ACL in `system.posix_acl_access`: the owner reads and writes, uid
1001 and gid 1002 read by a named-user and a named-group entry, the mask
lets them, and everyone else nothing. The root tree's key 6 names those two,
`[1, 1001, "fixture-user"]` then `[2, 1002, "fixture-group"]`, by kind and
then by number. Everything else is format 10's: the records are padded as
format 10's are, the blobs stamped **9**, and the descriptor declares
format 11 and lists `account-names` beside the eight features before it as
**required**. The ACL and the names make its metadata blob 97 bytes larger
than format 10's.

`FixtureRepositoryV11Tests` holds the read contract on these bytes: what
`FixtureRepositoryV10Tests` holds, the descriptor naming format 11 and its
features in order, the root tree naming exactly the uid and gid the file's
ACL grants and no number an entry grants going unnamed, and the names, read
as the service's restore reads a folder's, translating the ACL into one
granting 2001 and 2002 for a machine where `fixture-user` and
`fixture-group` have those numbers. Regeneration is no more byte-identical
than format 3's.

## fixture-repository-v12

The same objects, written at **format 12**
([ADR-0235](../../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md))
under the passphrase `fallbackplan-fixture-v12-passphrase`. Format 12 seals a
data blob's record keys under one key agreement: its writer makes one
ephemeral X25519 keypair for the blob, agrees it once with the sealing public
key, and derives each record's wrapping key from that agreement with the
record's object identifier in the HKDF info,
`"fbp/seal-record/v12" ‖ object_id` ([05 §2.2](../../05-blob.md#22-format-v3-data-blobs-the-sealed-record-key)).
So the data blob is stamped **12**, and the shares of `fixture.bin`'s four
segments carry one ephemeral public key, where format 11's carry four. Each
share is still 80 bytes, in the same place in its record. The metadata blob
keeps stamp **9**, since its records seal no key. Everything else is format
11's: the records are padded, the file carries its ACL and the tree names
its accounts, and the descriptor declares format 12 and lists
`blob-sealing-agreements` beside the nine features before it as
**required**, which makes it one byte longer than format 11's; nothing else
changes size.

`FixtureRepositoryV12Tests` holds the read contract on these bytes: what
`FixtureRepositoryV11Tests` holds of the records, the names and the files,
the descriptor naming format 12 and its features in order, the data blob
stamped 12 and the metadata blob 9, every data record's share carrying the
blob's one ephemeral key and opening by format 12's derivation with its own
object and by no other, nor for another record's object. Regeneration is no
more byte-identical than format 3's.

A format-1 fixture (`fixture-repository-v1`, with a key object and a
byte-identical regeneration) and its committed recovery kit lived here while
format v1 did. Both were withdrawn with the format, before any freeze; the
git history holds them.

These files are marked `binary` in `.gitattributes` — no text normalisation
may ever touch them — and they are deliberately not gitignored: CI's
source-archive build must see them.
