using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using ZstdSharp;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// A padded record whose content did not compress is read without the
/// decoder
/// ([ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)
/// Amendment 1; specification 10 §4.2). Its frame is the raw shape a writer
/// frames such a record in, so a reader copies its blocks' content out of the
/// opened payload, outside the decoder's lock, and counts it. A record that
/// compressed, an unpadded one, and a padded frame of any other shape are
/// read by the decoder as before and give its answer, a refusal included.
/// Read by its footer, by its span and before its envelope alike, and by
/// several reads at once. Establishes NFR-SEC-001's clause on padded stored
/// lengths and FR-ARCH-009 for a padded record read without the decoder.
/// </summary>
[TestClass]
public sealed class RawFrameReadTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("6162636465666768696a6b6c6d6e6f70"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("e0e1e2e3e4e5e6e7e8e9eaebecedeeef"));

    private static readonly byte[] ContentIdKey = new byte[32];

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    /// <summary>Compresses well, so its record is a zstd frame.</summary>
    private static readonly byte[] Compressible =
        [.. Enumerable.Repeat("a record that compresses "u8.ToArray(), 200).SelectMany(text => text).Take(5_000)];

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-raw-frame-read-tests", Guid.NewGuid().ToString("n"));

    private readonly RepositoryReadAuthority _authority = DeriveAuthority();
    private readonly ObjectIdDeriver _deriver = new(ContentIdKey);
    private readonly SealedContentKeyOpener _opener;

    public RawFrameReadTests()
    {
        _opener = new SealedContentKeyOpener(_authority.SealingPrivateKey, Repo);
    }

    private string SpoolDirectory => Path.Combine(_root, "spool");

    [TestMethod]
    public async Task APaddedRecordThatDidNotCompress_IsCopiedFromItsRawFrame_ByFooterBySpanAndBeforeItsEnvelope()
    {
        // One byte, a record of one block, and one of two blocks, the second
        // a single byte; and one record that compressed.
        byte[][] raw = [RandomNumberGenerator.GetBytes(1), RandomNumberGenerator.GetBytes(3_000), RandomNumberGenerator.GetBytes(131_073)];
        var store = CreateStore();
        var written = await WriteAsync(
            store, counter: 1, padRecords: true,
            [
                .. raw.Select(content => (content, CompressionProfile.None, content)),
                (Compressible, CompressionProfile.ZstdV1, Compress(Compressible)),
            ]);
        Assert.IsTrue(written.Table.All(entry => entry.CompressionProfileValue == CompressionProfile.ZstdPadmeV1.Value));
        byte[][] expected = [.. raw, Compressible];

        using var reader = await OpenAsync(store, written);
        Assert.AreEqual(0L, reader.RawFramesCopied);
        for (var index = 0; index < expected.Length; index++)
        {
            await AssertReadsAsync(reader, written.Table[index], expected[index]);
        }

        Assert.AreEqual(3L, reader.RawFramesCopied, "the three that did not compress, by their footer");

        using var framing = await OpenFramingAsync(store, written);
        for (var index = 0; index < expected.Length; index++)
        {
            await AssertReadsAsync(framing, RecordSpan.From(written.Table[index]), expected[index]);
        }

        Assert.AreEqual(3L, framing.RawFramesCopied, "by their span");

        using var assumed = Assumed(store, written);
        for (var index = 0; index < expected.Length; index++)
        {
            await AssertReadsAsync(assumed, RecordSpan.From(written.Table[index]), expected[index]);
        }

        Assert.AreEqual(3L, assumed.RawFramesCopied, "before their envelope");
    }

    [TestMethod]
    public async Task ACompressedPaddedRecord_AndUnpaddedRecords_AreNotCopied()
    {
        var store = CreateStore();
        var padded = await WriteAsync(
            store, counter: 2, padRecords: true,
            [(Compressible, CompressionProfile.ZstdV1, Compress(Compressible))]);

        using (var reader = await OpenAsync(store, padded))
        {
            await AssertReadsAsync(reader, padded.Table[0], Compressible);
            Assert.AreEqual(0L, reader.RawFramesCopied);
        }

        var incompressible = RandomNumberGenerator.GetBytes(3_000);
        var unpadded = await WriteAsync(
            store, counter: 3, padRecords: false,
            [
                (Compressible, CompressionProfile.ZstdV1, Compress(Compressible)),
                (incompressible, CompressionProfile.None, incompressible),
            ]);

        using var unpaddedReader = await OpenAsync(store, unpadded);
        await AssertReadsAsync(unpaddedReader, unpadded.Table[0], Compressible);
        await AssertReadsAsync(unpaddedReader, unpadded.Table[1], incompressible);
        Assert.AreEqual(0L, unpaddedReader.RawFramesCopied);
    }

    [TestMethod]
    public async Task APaddedFrameOfAnotherShape_IsReadByTheDecoder_WhichGivesTheReadItsAnswer()
    {
        // Frames no writer of this profile makes, each padded as the rule
        // pads it and handed over as they are.
        var checksummed = RandomNumberGenerator.GetBytes(3_000);
        using var encoder = new Compressor(3);
        encoder.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
        var checksumFrame = encoder.Wrap(checksummed).ToArray();

        byte[] repeated = [.. Enumerable.Repeat((byte)0x5A, 3_000)];
        var rle = (3_000 << 3) | (1 << 1) | 1;
        byte[] rleFrame = [0x28, 0xB5, 0x2F, 0xFD, 0x60, .. TwoByteSize(3_000), (byte)rle, (byte)(rle >> 8), (byte)(rle >> 16), 0x5A];

        var unfinished = RandomNumberGenerator.GetBytes(3_000);
        var unfinishedFrame = RawFrameOf(unfinished);
        unfinishedFrame[7] &= 0xFE;

        var store = CreateStore();
        var written = await WriteAsync(
            store, counter: 4, padRecords: false,
            [
                (checksummed, CompressionProfile.ZstdPadmeV1, Padded(checksumFrame)),
                (repeated, CompressionProfile.ZstdPadmeV1, Padded(rleFrame)),
                (unfinished, CompressionProfile.ZstdPadmeV1, Padded(unfinishedFrame)),
            ]);

        using var reader = await OpenAsync(store, written);
        await AssertReadsAsync(reader, written.Table[0], checksummed);
        await AssertReadsAsync(reader, written.Table[1], repeated);

        var refused = await reader.ReadRecordAsync(written.Table[2], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, refused.Outcome, refused.Detail);
        Assert.AreEqual(DecoderRefusal(unfinishedFrame, unfinished.Length), refused.Detail, "the decoder's own refusal");

        using var framing = await OpenFramingAsync(store, written);
        var bySpan = await framing.ReadRecordAsync(RecordSpan.From(written.Table[2]), CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, bySpan.Outcome, bySpan.Detail);

        Assert.AreEqual(0L, reader.RawFramesCopied);
        Assert.AreEqual(0L, framing.RawFramesCopied);
    }

    [TestMethod]
    public async Task ARawFrameStatingALengthOtherThanItsFootersRecord_IsRefusedByTheDecoder()
    {
        // The footer's length is the one a read by footer holds the frame
        // to; the frame states one byte fewer.
        var content = RandomNumberGenerator.GetBytes(3_000);
        var frame = RawFrameOf(content);

        var store = CreateStore();
        await using var writer = CreateDataWriter(counter: 5, padRecords: false);
        await writer.AppendRecordAsync(
            ObjectType.SegmentRecord,
            _deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(content)),
            CompressionProfile.ZstdPadmeV1,
            (ulong)content.Length + 1,
            Padded(frame),
            CancellationToken.None);
        await using var blob = await writer.SealAsync(CancellationToken.None);
        var written = await UploadAsync(store, blob);

        using var reader = await OpenAsync(store, written);
        var read = await reader.ReadRecordAsync(written.Table[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, read.Outcome, read.Detail);
        Assert.AreEqual(DecoderRefusal(frame, content.Length + 1), read.Detail);
        Assert.AreEqual(0L, reader.RawFramesCopied);
    }

    [TestMethod]
    public async Task ReadsAtOnce_EachCopyTheirOwnRecord()
    {
        byte[][] contents = [.. Enumerable.Range(0, 8).Select(index => RandomNumberGenerator.GetBytes(2_000 + (index * 977)))];
        var store = CreateStore();
        var written = await WriteAsync(
            store, counter: 6, padRecords: true,
            [.. contents.Select(content => (content, CompressionProfile.None, content))]);

        using var reader = await OpenAsync(store, written);
        await Task.WhenAll(Enumerable.Range(0, 64).Select(read => Task.Run(async () =>
        {
            var index = read % contents.Length;
            await AssertReadsAsync(reader, written.Table[index], contents[index]);
        })));

        Assert.AreEqual(64L, reader.RawFramesCopied);
    }

    public void Dispose()
    {
        _opener.Dispose();
        _deriver.Dispose();
        _authority.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed record Written(ObjectKey Key, long Length, BlobId BlobId, IReadOnlyList<RecordTableEntry> Table);

    private LocalFileSystemObjectStore CreateStore() => new(Path.Combine(_root, "store"));

    private static RepositoryReadAuthority DeriveAuthority()
    {
        using var passphrase = Passphrase.Create("a repository of raw frames");
        var salt = Enumerable.Repeat((byte)0x6D, KekDerivation.SaltLength).ToArray();
        return WriteOnlyDerivation.Derive(passphrase, TinyParameters, salt, KdfValidationMode.OpenRepository);
    }

    private static Func<BlobClass, KeyGeneration, byte[]> StructureKeys(RepositoryWriteCredential credential) =>
        (blobClass, generation) => blobClass == BlobClass.Metadata
            ? credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException("a write-only holder was asked for a data key");

    private static byte[] Compress(byte[] plaintext)
    {
        using var codec = new ZstdSegmentCodec(level: 3, maximumSegmentBytes: 65_536);
        var frame = new byte[plaintext.Length];
        Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var written));
        return frame[..written];
    }

    private static byte[] RawFrameOf(byte[] plaintext)
    {
        var frame = new byte[RecordPadding.RawFrameLength(plaintext.Length)];
        RecordPadding.WriteRawFrame(plaintext, frame);
        return frame;
    }

    private static byte[] Padded(byte[] frame)
    {
        Assert.IsTrue(RecordPadding.TryPaddedLength(frame.Length, out var stored));
        var payload = new byte[stored];
        if (payload.Length > frame.Length)
        {
            RecordPadding.WritePadding(payload.AsSpan(0, payload.Length - frame.Length));
        }

        frame.CopyTo(payload.AsSpan(payload.Length - frame.Length));
        return payload;
    }

    private static byte[] TwoByteSize(int length)
    {
        var field = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(field, (ushort)(length - 256));
        return field;
    }

    private static string DecoderRefusal(byte[] frame, int length)
    {
        using var decompressor = new ZstdSegmentDecompressor();
        var refusal = Assert.ThrowsExactly<CompressionFormatException>(
            () => decompressor.Decompress(frame, new byte[length]));
        return refusal.Message;
    }

    private BlobWriter CreateDataWriter(ulong counter, bool padRecords)
    {
        var structureKey = _authority.Credential.DeriveMetadataKey(KeyGeneration.Zero);
        try
        {
            return BlobWriter.CreateSealed(
                Repo,
                Writer,
                KeyGeneration.Zero,
                structureKey,
                _authority.Credential.SealingPublicKey,
                counter,
                EncryptionProfile.Aes256GcmV1,
                BlobWriteProfile.LocalDefault,
                SpoolDirectory,
                formatVersion: FormatVersions.UnstatedRecordLengths,
                padRecords: padRecords);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }

    private async Task<Written> WriteAsync(
        LocalFileSystemObjectStore store,
        ulong counter,
        bool padRecords,
        IReadOnlyList<(byte[] Plaintext, CompressionProfile Profile, byte[] Stored)> records)
    {
        await using var writer = CreateDataWriter(counter, padRecords);
        foreach (var (plaintext, profile, stored) in records)
        {
            await writer.AppendRecordAsync(
                ObjectType.SegmentRecord,
                _deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(plaintext)),
                profile,
                (ulong)plaintext.Length,
                stored,
                CancellationToken.None);
        }

        await using var blob = await writer.SealAsync(CancellationToken.None);
        return await UploadAsync(store, blob);
    }

    private static async Task<Written> UploadAsync(LocalFileSystemObjectStore store, SealedBlob blob)
    {
        using var keyDeriver = new StoreBlobKeyDeriver(new byte[32]);
        var key = BlobStoreKeys.ForBlob(blob.BlobClass, keyDeriver.Derive(blob.BlobId));
        var put = await store.PutAsync(key, blob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        return new Written(key, blob.Length, blob.BlobId, [.. blob.RecordTable]);
    }

    private async Task<BlobReader> OpenAsync(LocalFileSystemObjectStore store, Written written) =>
        await BlobReader.OpenAsync(
            store, written.Key, written.Length, Repo, StructureKeys(_authority.Credential), _deriver,
            CancellationToken.None, _opener);

    private async Task<BlobReader> OpenFramingAsync(LocalFileSystemObjectStore store, Written written) =>
        await BlobReader.OpenFramingAsync(
            store, written.Key, written.Length, Repo, StructureKeys(_authority.Credential), _deriver,
            CancellationToken.None, _opener);

    private BlobReader Assumed(LocalFileSystemObjectStore store, Written written) =>
        BlobReader.AssumingRelocatableData(
            store, written.Key, written.Length, Repo, _deriver, written.BlobId, _opener);

    private static async Task AssertReadsAsync(BlobReader reader, RecordTableEntry entry, byte[] expected)
    {
        var read = await reader.ReadRecordAsync(entry, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        SequenceAssert.AreEqual(expected, read.Plaintext!);
    }

    private static async Task AssertReadsAsync(BlobReader reader, RecordSpan span, byte[] expected)
    {
        var read = await reader.ReadRecordAsync(span, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        SequenceAssert.AreEqual(expected, read.Plaintext!);
    }
}
