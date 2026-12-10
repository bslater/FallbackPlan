using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Repository.FuzzTests;

/// <summary>One mutation-fuzz target: a valid encoding and the parser that owns it.</summary>
public sealed record CorpusSeed(string Name, byte[] Bytes, Action<byte[]> Parse);

/// <summary>
/// The seed corpus for structure-mutating fuzzing (F3): one known-valid
/// encoding per parser, built from the same construction paths the round-trip
/// tests prove, so a mutation lands inside real structure instead of dying at
/// the first magic check.
/// </summary>
internal static class FuzzCorpus
{
    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    public static IReadOnlyList<CorpusSeed> Seeds { get; } = BuildSeeds();

    private static ObjectId Object32(byte seed)
    {
        var bytes = new byte[32];
        Array.Fill(bytes, seed);
        return ObjectId.FromBytes(bytes);
    }

    private static BlobId Blob16(byte seed)
    {
        var bytes = new byte[16];
        Array.Fill(bytes, seed);
        return BlobId.FromBytes(bytes);
    }

    private static byte[] Fill16(byte value) => [.. Enumerable.Repeat(value, 16)];

    private static IndexEntry Entry(byte objectSeed, byte blobSeed) => new(
        Object32(objectSeed),
        Blob16(blobSeed),
        PhysicalOffset: 88,
        StoredLength: 4096,
        CompressionProfileValue: 0x0001,
        EncryptionProfileValue: 0x0001,
        IndexEntryType.Insertion);

    private static List<CorpusSeed> BuildSeeds()
    {
        var seeds = new List<CorpusSeed>
        {
            new("file-version",
                FileVersionManifestCodec.Encode(new FileVersionManifest
                {
                    EntryKind = EntryKind.File,
                    Name = "report.docx"u8.ToArray(),
                    NameNormalisation = NameNormalisation.Nfc,
                    LogicalLength = 300_000,
                    SegmentReferences =
                    [
                        new SegmentReference(0, 131_072, Object32(1)),
                        new SegmentReference(131_072, 131_072, Object32(2)),
                        new SegmentReference(262_144, 37_856, Object32(3)),
                    ],
                    WholeFileHash = SHA256.HashData("whole file"u8),
                    SegmentationProfile = 0x0001,
                    Metadata = new EntryMetadata
                    {
                        ModifiedAt = 1_722_600_000_000,
                        PosixMode = 0x1A4,
                        OwnerName = "ben",
                    },
                }),
                bytes => FileVersionManifestCodec.Decode(bytes)),

            new("file-version-format-6",
                FileVersionManifestCodec.Encode(new FileVersionManifest
                {
                    EntryKind = EntryKind.Symlink,
                    Name = "junction"u8.ToArray(),
                    NameNormalisation = NameNormalisation.Nfc,
                    LogicalLength = 0,
                    SegmentReferences = [],
                    LinkTarget = "C:\\Folder"u8.ToArray(),
                    LinkForm = LinkForm.MountPoint,
                    WholeFileHash = SHA256.HashData([]),
                    SegmentationProfile = 0x0001,
                    Metadata = new EntryMetadata
                    {
                        ModifiedAt = 1_722_600_000_000,
                        FileFlags = FileFlagBits.Immutable | FileFlagBits.NoDump,
                    },
                }),
                bytes => FileVersionManifestCodec.Decode(bytes)),

            // Format 8 (ADR-0202): a large file's manifest lists its runs in
            // key 15 and holds no reference of its own, and a run holds one
            // stretch of the file's references and holes.
            new("file-version-format-8",
                FileVersionManifestCodec.Encode(new FileVersionManifest
                {
                    EntryKind = EntryKind.File,
                    Name = "huge.bin"u8.ToArray(),
                    NameNormalisation = NameNormalisation.Nfc,
                    LogicalLength = 1L << 40,
                    SegmentReferences = [],
                    ReferenceRuns =
                    [
                        ObjectId.FromBytes(SHA256.HashData("first run"u8)),
                        ObjectId.FromBytes(SHA256.HashData("second run"u8)),
                    ],
                    WholeFileHash = SHA256.HashData("huge"u8),
                    SegmentationProfile = 0x0001,
                    Metadata = new EntryMetadata { ModifiedAt = 1_722_600_000_000 },
                }),
                bytes => FileVersionManifestCodec.Decode(bytes)),

            new("reference-run",
                ReferenceRunCodec.Encode(new ReferenceRun
                {
                    Start = 1L << 20,
                    Length = 3 * 64 * 1024,
                    SegmentReferences =
                    [
                        new SegmentReference(1L << 20, 64 * 1024, ObjectId.FromBytes(SHA256.HashData("a"u8))),
                        new SegmentReference((1L << 20) + (2 * 64 * 1024), 64 * 1024, ObjectId.FromBytes(SHA256.HashData("b"u8))),
                    ],
                    SparseExtents = [new SparseExtent((1UL << 20) + (64 * 1024), 64 * 1024)],
                }),
                bytes => ReferenceRunCodec.Decode(bytes)),

            new("tree",
                TreeManifestCodec.Encode(new TreeManifest
                {
                    Entries =
                    [
                        new TreeEntry("a.txt"u8.ToArray(), Object32(1), EntryKind.File),
                        new TreeEntry("b.txt"u8.ToArray(), Object32(2), EntryKind.File),
                    ],
                    Name = "docs"u8.ToArray(),
                    NameNormalisation = NameNormalisation.Nfc,
                }),
                bytes => TreeManifestCodec.Decode(bytes)),

            // Format 11 (06 §5 key 6, ADR-0234): a tree names the accounts its
            // entries' access lists name, a uid or gid by its number and a
            // Windows account by its binary SID.
            new("tree-format-11",
                TreeManifestCodec.Encode(new TreeManifest
                {
                    Entries =
                    [
                        new TreeEntry("a.txt"u8.ToArray(), Object32(1), EntryKind.File),
                        new TreeEntry("b.txt"u8.ToArray(), Object32(2), EntryKind.File),
                    ],
                    Name = "home"u8.ToArray(),
                    NameNormalisation = NameNormalisation.Nfc,
                    AccountNames =
                    [
                        AccountName.Posix(AccountNameKind.LinuxAccount, 1000, "ben"),
                        AccountName.Posix(AccountNameKind.LinuxGroup, 100, "users"),
                        AccountName.Windows(
                            AccountNameKind.WindowsDomainAccount,
                            // S-1-5-21-3623811015-3361044348-30300820-1013
                            Convert.FromHexString("010500000000000515000000c7f7fed77c7755c8945ace01f5030000"),
                            "CORP\\ben"),
                    ],
                }),
                bytes => TreeManifestCodec.Decode(bytes)),

            new("snapshot",
                SnapshotManifestCodec.Encode(new SnapshotManifest
                {
                    SnapshotId = Fill16(0x11),
                    DeviceId = Fill16(0x22),
                    BackupSetId = Fill16(0x33),
                    CaptureStartedAt = 1,
                    CaptureCompletedAt = 2,
                    RootTree = Object32(3),
                    PolicyManifest = Object32(9),
                    ConsistencyMethod = 1,
                    CaptureStatus = 1,
                    SourceFilesystem = new SourceFilesystem(true, true, "ext4"),
                    PublicationGeneration = 0,
                    ClientVersion = "fuzz/1.0",
                }, new byte[64]),
                bytes => SnapshotManifestCodec.Decode(bytes)),

            new("policy",
                PolicyManifestCodec.Encode(new PolicyManifest
                {
                    SegmentationProfile = 0x0002,
                    SegmentSizeOrTarget = 65_536,
                    CdcMinSize = 8_192,
                    CdcMaxSize = 524_288,
                    CdcWindowSize = 64,
                    CompressionProfile = 0x0001,
                    CompressionThresholdPermille = 50,
                    EncryptionProfile = 0x0001,
                    BlobTargetSize = 64 * 1024 * 1024,
                    BlobMaxSize = 256 * 1024 * 1024,
                    BlobMaxRecordCount = 65_536,
                    DedupTrustDomain = 2,
                    ExcludeRules = ["**/.cache/**"],
                }),
                bytes => PolicyManifestCodec.Decode(bytes)),

            new("error-manifest",
                ErrorManifestCodec.Encode(new ErrorManifest(
                [
                    new CaptureFailure(
                        ["home"u8.ToArray(), "locked.db"u8.ToArray()],
                        CaptureFailureReason.ChangedDuringRead,
                        "file changed twice during read"),
                ])),
                bytes => ErrorManifestCodec.Decode(bytes)),

            new("error-manifest-format-7",
                ErrorManifestCodec.Encode(new ErrorManifest(
                [
                    new CaptureFailure(
                        ["cloud"u8.ToArray(), "doc.bin"u8.ToArray()],
                        CaptureFailureReason.IoError,
                        "online-only, and fetching it failed",
                        StandsIn: true),
                ])),
                bytes => ErrorManifestCodec.Decode(bytes)),

            new("index-delta",
                IndexDeltaCodec.Encode(new IndexDelta
                {
                    WriterId = Writer,
                    Sequence = 7,
                    PredecessorDeltaId = DeltaId.FromBytes(Fill16(5)),
                    Generation = 0,
                    CoveredBlobIds = [Blob16(6)],
                    Entries = [Entry(1, 6), Entry(2, 6)],
                }, new byte[64]),
                bytes => IndexDeltaCodec.Decode(bytes)),

            new("checkpoint", BuildCheckpoint(), bytes => CheckpointCodec.Decode(bytes)),

            // Format 5's form (07 §5 key 10): the deltas it subsumes, carried
            // as their stored bytes.
            new("checkpoint-bundled", BuildBundledCheckpoint(), bytes => CheckpointCodec.Decode(bytes)),

            new("journal-record",
                JournalRecordCodec.Encode(
                    new JournalRecord(JournalRecordKind.WriteIntent, Writer, 1, 1000,
                        new JournalPayload.WriteIntent(
                            Fill16(0x33), [Blob16(1), Blob16(2)], 60_000, 5, IntentPurpose.Backup)),
                    new byte[64]),
                bytes => JournalRecordCodec.Decode(bytes)),

            new("standalone-record", BuildStandaloneRecord(),
                bytes => StandaloneRecordFraming.Parse(bytes)),

            // The sealed-content parser (ADR-0042): the 168-byte sealed
            // envelope.
            new("sealed-blob-envelope", BuildSealedEnvelope(), bytes => BlobEnvelope.Parse(bytes)),

            // Format 9's header (04 §2.1, ADR-0223): logical_length zero,
            // parsed under the container rule that requires it.
            new("record-header-v9", BuildUnstatedHeader(),
                bytes => RecordHeader.Parse(bytes, FormatVersions.UnstatedRecordLengths)),

            // Where a format-9 record read by its span alone finds its
            // length: the frame header of a real zstd frame. It returns no
            // size rather than throw, whatever the bytes are.
            new("zstd-frame-content-size", BuildZstdFrame(),
                bytes => _ = ZstdSegmentDecompressor.FrameContentSize(bytes)),

            // Format 10's padded payload (10 §4.2, ADR-0224): a skippable
            // frame of zeroes and a raw frame, at the frame's Padmé length.
            // Whatever the bytes, the padding is found or refused by name,
            // never thrown on.
            new("zstd-padme-payload", BuildPaddedPayload(),
                bytes => _ = RecordPadding.TryFindFrame(bytes, out _, out _)),

            // A padded record's raw frame, copied out without the decoder
            // (ADR-0224 Amendment 1): the writer's frame of one block, and a
            // frame of three raw blocks split otherwise. Whatever the bytes,
            // the copy takes the frame or declines it and never throws, and
            // what it takes the decoder reads to the same bytes.
            new("zstd-padme-raw-frame", BuildPaddedPayload(), CopiesWhatTheDecoderReads),
            new("zstd-padme-raw-blocks", BuildPaddedRawBlocks(), CopiesWhatTheDecoderReads),

            // A padded record's header, parsed under the format-9 container
            // rule that allows its profile.
            new("record-header-padded", BuildPaddedHeader(),
                bytes => RecordHeader.Parse(bytes, FormatVersions.UnstatedRecordLengths)),

            // Format 12's data container (ADR-0235): its records' headers are
            // format 9's, parsed under the stamp 12, which a reader takes from
            // the envelope before it frames a record.
            new("record-header-v12", BuildPaddedHeader(),
                bytes => RecordHeader.Parse(bytes, FormatVersions.BlobSealingAgreements)),
        };

        return seeds;
    }

    private static byte[] BuildUnstatedHeader()
    {
        var bytes = new byte[RecordHeader.Length];
        new RecordHeader(
            ObjectType.SegmentRecord, CompressionProfile.ZstdV1, EncryptionProfile.Aes256GcmV1, 47, 65_536, 31_000,
            Object32(0x47)).WithoutLogicalLength().WriteTo(bytes);
        return bytes;
    }

    private static byte[] BuildPaddedPayload()
    {
        var content = Enumerable.Range(0, 3_000).Select(value => (byte)value).ToArray();
        var frame = new byte[RecordPadding.RawFrameLength(content.Length)];
        RecordPadding.WriteRawFrame(content, frame);
        if (!RecordPadding.TryPaddedLength(frame.Length, out var stored))
        {
            throw new InvalidOperationException("the seed frame cannot be padded");
        }

        var payload = new byte[stored];
        RecordPadding.WritePadding(payload.AsSpan(0, payload.Length - frame.Length));
        frame.CopyTo(payload.AsSpan(payload.Length - frame.Length));
        return payload;
    }

    private static byte[] BuildPaddedRawBlocks()
    {
        var content = Enumerable.Range(0, 300).Select(value => (byte)(value * 7)).ToArray();
        byte[] frame =
        [
            0x28, 0xB5, 0x2F, 0xFD, 0x60, 300 - 256, 0x00,
            .. RawBlockHeader(100, last: false), .. content[..100],
            .. RawBlockHeader(0, last: false),
            .. RawBlockHeader(200, last: true), .. content[100..],
        ];

        return Padded(frame);

        static byte[] RawBlockHeader(int size, bool last)
        {
            var header = (size << 3) | (last ? 1 : 0);
            return [(byte)header, (byte)(header >> 8), (byte)(header >> 16)];
        }
    }

    private static byte[] Padded(byte[] frame)
    {
        if (!RecordPadding.TryPaddedLength(frame.Length, out var stored))
        {
            throw new InvalidOperationException("the seed frame cannot be padded");
        }

        var payload = new byte[stored];
        if (payload.Length > frame.Length)
        {
            RecordPadding.WritePadding(payload.AsSpan(0, payload.Length - frame.Length));
        }

        frame.CopyTo(payload.AsSpan(payload.Length - frame.Length));
        return payload;
    }

    /// <summary>
    /// Copies a padded payload's frame as a reader does, and holds what it
    /// copies to what the decoder reads. A decoder refusal is a
    /// <see cref="FormatException"/>, which the fuzz properties accept, so a
    /// refusal of a frame the copy took is raised as something they do not.
    /// </summary>
    private static void CopiesWhatTheDecoderReads(byte[] payload)
    {
        if (!RecordPadding.TryFindFrame(payload, out var frameOffset, out _))
        {
            return;
        }

        var frame = payload.AsSpan(frameOffset);
        if (ZstdSegmentDecompressor.FrameContentSize(frame) is not { } stated || stated > (ulong)frame.Length)
        {
            return;
        }

        var copied = new byte[stated];
        if (!RecordPadding.TryCopyRawFrame(frame, copied))
        {
            return;
        }

        var decoded = new byte[stated];
        using var decompressor = new ZstdSegmentDecompressor();
        try
        {
            decompressor.Decompress(frame, decoded);
        }
        catch (CompressionFormatException refusal)
        {
            throw new InvalidOperationException("the copy took a frame the decoder refuses", refusal);
        }

        if (!copied.AsSpan().SequenceEqual(decoded))
        {
            throw new InvalidOperationException("the copy and the decoder read the frame to different bytes");
        }
    }

    private static byte[] BuildPaddedHeader()
    {
        var bytes = new byte[RecordHeader.Length];
        new RecordHeader(
            ObjectType.SegmentRecord, CompressionProfile.ZstdPadmeV1, EncryptionProfile.Aes256GcmV1, 7, 3_000, 3_072,
            Object32(0x48)).WithoutLogicalLength().WriteTo(bytes);
        return bytes;
    }

    private static byte[] BuildZstdFrame()
    {
        using var codec = new ZstdSegmentCodec(level: 3, maximumSegmentBytes: 65_536);
        var plaintext = Enumerable.Repeat("a frame that states its size "u8.ToArray(), 100).SelectMany(text => text).ToArray();
        var frame = new byte[plaintext.Length];
        if (!codec.TryCompressForStorage(plaintext, 50, frame, out var written))
        {
            throw new InvalidOperationException("the seed text did not compress");
        }

        return frame[..written];
    }

    private static byte[] BuildSealedEnvelope()
    {
        var envelope = new BlobEnvelope(
            FormatVersions.SealedDataPlane,
            BlobClass.Data,
            new KeyGeneration(0),
            Blob16(0x2C),
            [.. Enumerable.Repeat((byte)0x5A, 32)],
            42,
            Writer,
            [.. Enumerable.Range(0x10, 80).Select(value => (byte)value)]);
        var bytes = new byte[BlobEnvelope.MaxLength];
        envelope.WriteTo(bytes);
        return bytes;
    }

    /// <summary>
    /// A committed v2 spool sidecar, content key included — written through
    /// the public sealed writer into a throwaway spool so the internal
    /// serialiser stays internal.
    /// </summary>
    public static byte[] SealedSpoolCheckpointSeed { get; } = BuildSealedSpoolCheckpoint();

    private static byte[] BuildSealedSpoolCheckpoint()
    {
        var spool = Path.Combine(Path.GetTempPath(), "fbp-fuzz-corpus", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(spool);
        try
        {
            var sealingPublic = ContentSealing.PublicKeyOf([.. Enumerable.Repeat((byte)0x61, 32)]);
            var writer = BlobWriter.CreateSealed(
                Repo, Writer, new KeyGeneration(0), new byte[32], sealingPublic, blobCounter: 3,
                EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, spool,
                FormatVersions.SealedDataPlane,
                pinned: new SpoolPinnedConfiguration(
                    1, 65_536, 0, 0, CompressionProfile.None.Value, "none",
                    EncryptionProfile.Aes256GcmV1.Value));
            var payload = Enumerable.Repeat((byte)0x41, 256).ToArray();
            writer.AppendRecordAsync(
                    ObjectType.SegmentRecord, Object32(0x2D), CompressionProfile.None,
                    (ulong)payload.Length, payload, CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();
            writer.AbandonAsync().AsTask().GetAwaiter().GetResult();
            writer.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return File.ReadAllBytes(Directory.GetFiles(spool, "*.checkpoint").Single());
        }
        finally
        {
            Directory.Delete(spool, recursive: true);
        }
    }

    private static byte[] BuildCheckpoint()
    {
        var entries = new List<IndexEntry> { Entry(0x11, 1), Entry(0x22, 1) };
        var (shardSet, hashes) = ShardHashes.Compute(entries);

        return CheckpointCodec.Encode(new Checkpoint
        {
            Generation = 0,
            WriterId = Writer,
            SubsumedDeltaIds = [DeltaId.FromBytes(Fill16(5))],
            WriterWatermarks = [new WriterWatermark(Writer, 9)],
            ShardSet = shardSet,
            ShardHashesList = [.. hashes.Select(hash => (ReadOnlyMemory<byte>)hash)],
            Entries = entries,
        }, new byte[64]);
    }

    private static byte[] BuildBundledCheckpoint() =>
        CheckpointCodec.Encode(new Checkpoint
        {
            Generation = 0,
            WriterId = Writer,
            SubsumedDeltaIds = [DeltaId.FromBytes(Fill16(5)), DeltaId.FromBytes(Fill16(6))],
            SubsumedDeltas = [BuildStandaloneRecord(), BuildStandaloneRecord()],
        }, new byte[64]);

    private static byte[] BuildStandaloneRecord()
    {
        using var keys = RepositoryKeySet.FromWriteCredential(TestSupport.TestAuthority.Shared.Credential);
        var metadataKey = keys.DeriveClassKey(BlobClass.Metadata, KeyGeneration.Zero);
        var salt = new byte[32];
        Array.Fill(salt, (byte)0x5A);

        return StandaloneRecordCipher.Seal(
            Repo, metadataKey, KeyGeneration.Zero, Writer, counter: 42,
            ObjectType.IndexDelta, Object32(7), "fuzz-corpus payload"u8, salt);
    }

    /// <summary>A valid serialized repository descriptor — the never-throws target: key 9 and the required sealed-data-plane feature (ADR-0042).</summary>
    public static byte[] DescriptorSeed { get; } = RepositoryDescriptorCodec.Serialize(new RepositoryDescriptor(
        Repo,
        FormatVersions.SealedDataPlane,
        RequiredFeatures: [RepositoryDescriptorCodec.FeatureSealedDataPlane],
        OptionalFeatures: [],
        new Argon2Parameters { MemoryKiB = 65536, Iterations = 3, Parallelism = 4 },
        KdfSalt: Fill16(0x0F),
        CreatedAt: 1_722_600_000_000,
        CreatedBy: "fallbackplan-fuzz/1.0",
        UnstableFormat: true,
        Enumerable.Repeat((byte)0x9C, 32).ToArray()));
}
