using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// The format-9 blob plane
/// ([ADR-0223](../../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md);
/// specification 04 §2.1, 05 §3.1, 10 §4.1): a record's cleartext header
/// states no plaintext length, and the length a read needs comes from what an
/// authenticated source states — the footer's sealed record table, or, for a
/// read by the record's span alone, the content size its zstd frame states
/// once the tag has opened it, held to the 64 MiB a record may hold before
/// anything is allocated for it. A record stored uncompressed is its stored
/// length. Establishes NFR-SEC-001's amended clause, and FR-ARCH-009 for
/// format 9's framing.
/// </summary>
/// <remarks>
/// The container stamp is associated data, so a format-3 record cannot sit in
/// a format-9 blob: relocation keeps a record among containers of its own
/// stamp. A read that frames a blob before its envelope takes the stamp the
/// header implies, a stated length meaning 3 and none meaning 9, and the tag
/// checks it as it checks the rest of an assumed framing.
/// </remarks>
[TestClass]
public sealed class UnstatedRecordLengthTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("4142434445464748494a4b4c4d4e4f50"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("e0e1e2e3e4e5e6e7e8e9eaebecedeeef"));

    private static readonly byte[] ContentIdKey = new byte[32];

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private static readonly SpoolPinnedConfiguration Pinned =
        new(1, 65_536, 0, 0, CompressionProfile.ZstdV1.Value, ZstdSegmentCodec.CodecVersion, EncryptionProfile.Aes256GcmV1.Value);

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-unstated-length-tests", Guid.NewGuid().ToString("n"));

    private readonly RepositoryReadAuthority _authority = DeriveAuthority();
    private readonly ObjectIdDeriver _deriver = new(ContentIdKey);
    private readonly SealedContentKeyOpener _opener;

    public UnstatedRecordLengthTests()
    {
        _opener = new SealedContentKeyOpener(_authority.SealingPrivateKey, Repo);
    }

    private string SpoolDirectory => Path.Combine(_root, "spool");

    /// <summary>Compresses well, so its record is stored as a zstd frame.</summary>
    private static readonly byte[] Compressible =
        [.. Enumerable.Repeat("a segment that compresses "u8.ToArray(), 200).SelectMany(text => text).Take(5_000)];

    /// <summary>Does not compress, so its record is stored as it is.</summary>
    private static readonly byte[] Incompressible = RandomNumberGenerator.GetBytes(3_000);

    [TestMethod]
    public async Task AFormatNineBlob_StatesNoRecordsLengthInCleartext_AndItsFooterKeepsEach()
    {
        var store = CreateStore();

        var written = await WriteAsync(store, FormatVersions.UnstatedRecordLengths, counter: 1);

        Assert.AreEqual(FormatVersions.UnstatedRecordLengths, BlobEnvelope.Parse(written.Bytes).FormatVersion);
        foreach (var entry in written.Table)
        {
            // The header's logical_length states nothing.
            SequenceAssert.AreEqual(new byte[8], written.Bytes.AsSpan((int)entry.PhysicalOffset + 10, 8).ToArray());
        }

        CollectionAssert.AreEqual(
            new ulong[] { (ulong)Compressible.Length, (ulong)Incompressible.Length },
            written.Table.Select(entry => entry.LogicalLength).ToArray(),
            "the sealed record table keeps each length");
        Assert.AreEqual(CompressionProfile.ZstdV1.Value, written.Table[0].CompressionProfileValue);
        Assert.AreEqual(CompressionProfile.None.Value, written.Table[1].CompressionProfileValue);

        using var reader = await OpenAsync(store, written);
        await AssertReadsAsync(reader, written.Table[0], Compressible);
        await AssertReadsAsync(reader, written.Table[1], Incompressible);
    }

    [TestMethod]
    public async Task AFormatNineRecord_ReadByItsSpanAlone_TakesItsLengthFromWhatItHolds()
    {
        var store = CreateStore();
        var written = await WriteAsync(store, FormatVersions.UnstatedRecordLengths, counter: 2);

        using var framing = await OpenFramingAsync(store, written);

        await AssertReadsAsync(framing, RecordSpan.From(written.Table[0]), Compressible);
        await AssertReadsAsync(framing, RecordSpan.From(written.Table[1]), Incompressible);
    }

    [TestMethod]
    public async Task AFormatNineHeaderMadeToStateALength_IsDamage_ReadByItsFooterOrByItsSpan()
    {
        var store = CreateStore();
        var written = await WriteAsync(store, FormatVersions.UnstatedRecordLengths, counter: 3);

        var tampered = written.Bytes.ToArray();
        BinaryPrimitives.WriteUInt64BigEndian(
            tampered.AsSpan((int)written.Table[0].PhysicalOffset + 10), (ulong)Compressible.Length);
        await OverwriteAsync(store, written.Key, tampered);

        using var reader = await OpenAsync(store, written);
        var byFooter = await reader.ReadRecordAsync(written.Table[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, byFooter.Outcome, byFooter.Detail);

        using var framing = await OpenFramingAsync(store, written);
        var bySpan = await framing.ReadRecordAsync(RecordSpan.From(written.Table[0]), CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, bySpan.Outcome, bySpan.Detail);

        await AssertReadsAsync(reader, written.Table[1], Incompressible);
    }

    [TestMethod]
    public async Task AFrameThatStatesNoLength_IsReadByItsFooter_AndRefusedByItsSpanAlone()
    {
        // A frame without its content size is a standard frame, and the
        // footer's length is all a read needs. Read by its span there is no
        // length a key-holder can trust but the frame's, so a frame without
        // one is refused rather than decompressed into a guess (10 §4.1).
        using var compressor = new ZstdSharp.Compressor(3);
        compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_contentSizeFlag, 0);
        var frame = compressor.Wrap(Compressible).ToArray();
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize(frame));

        var store = CreateStore();
        var written = await WriteAsync(
            store, FormatVersions.UnstatedRecordLengths, counter: 4,
            [(Compressible, CompressionProfile.ZstdV1, frame)]);

        using var reader = await OpenAsync(store, written);
        await AssertReadsAsync(reader, written.Table[0], Compressible);

        using var framing = await OpenFramingAsync(store, written);
        var bySpan = await framing.ReadRecordAsync(RecordSpan.From(written.Table[0]), CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, bySpan.Outcome, bySpan.Detail);
        Assert.AreEqual(
            $"Record {written.Table[0].ObjectId}'s header states no plaintext length and its zstd frame states no content size, "
            + "so nothing a reader can trust says how long it is (specification 10 §4.1).",
            bySpan.Detail);
    }

    [TestMethod]
    public async Task AFrameThatStatesMoreThanARecordMayHold_IsRefusedByItsSpan_BeforeAnythingIsAllocated()
    {
        // A frame header claiming a terabyte, then nothing a decoder would
        // accept: the claim alone is refused, at the bound every record is
        // held to, before a buffer of that size could be asked for.
        byte[] bomb = [0x28, 0xB5, 0x2F, 0xFD, 0xE0, 0, 0, 0, 0, 0, 1, 0, 0, 0x01, 0x00, 0x00];

        var store = CreateStore();
        var written = await WriteAsync(
            store, FormatVersions.UnstatedRecordLengths, counter: 5,
            [(Compressible, CompressionProfile.ZstdV1, bomb)]);

        using var framing = await OpenFramingAsync(store, written);
        var bySpan = await framing.ReadRecordAsync(RecordSpan.From(written.Table[0]), CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, bySpan.Outcome, bySpan.Detail);
        Assert.AreEqual(
            $"Record {written.Table[0].ObjectId} states a plaintext length of 1099511627776, outside the 1 byte to 64 MiB a record "
            + "may hold (specification 00 §8) — refused before allocation.",
            bySpan.Detail);
    }

    [TestMethod]
    public async Task AnInterruptedFormatNineSpool_ResumesWithEachRecordsLength()
    {
        // The walk reads its own records back to prove their tags, and the
        // headers it reads state no length: it takes each from the frame it
        // just opened, or the stored length, so the footer it seals still
        // states every one.
        var writer = CreateDataWriter(FormatVersions.UnstatedRecordLengths, counter: 6, Pinned);
        await AppendAsync(writer, Compressible, CompressionProfile.ZstdV1, Compress(Compressible));
        await AppendAsync(writer, Incompressible, CompressionProfile.None, Incompressible);
        await writer.AbandonAsync();
        await writer.DisposeAsync();

        Assert.IsInstanceOfType<ResumeResult.Resumed>(Resume(), out var outcome);
        await using var resumed = outcome.Writer;
        CollectionAssert.AreEqual(
            new ulong[] { (ulong)Compressible.Length, (ulong)Incompressible.Length },
            resumed.Entries.Select(entry => entry.LogicalLength).ToArray());

        var store = CreateStore();
        await using var blob = await resumed.SealAsync(CancellationToken.None);
        var uploaded = await UploadAsync(store, blob);
        using var reader = await OpenAsync(store, uploaded);
        await AssertReadsAsync(reader, reader.RecordTable[0], Compressible);
        await AssertReadsAsync(reader, reader.RecordTable[1], Incompressible);
    }

    [TestMethod]
    public async Task AFormatThreeRecord_IsRefusedAFormatNineBlob_AndAFormatNineOneMovesStatingNoLength()
    {
        // The stamp is in the record's associated data, so a format-3 record
        // copied into a format-9 container would never open again: the move
        // is refused by name rather than made.
        var store = CreateStore();
        var formatThree = await WriteAsync(store, FormatVersions.RelocatableRecords, counter: 7);
        var formatNine = await WriteAsync(store, FormatVersions.UnstatedRecordLengths, counter: 8);

        await using var destination = CreateDataWriter(FormatVersions.UnstatedRecordLengths, counter: 9);
        var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await destination.AppendSealedRecordAsync(
                formatThree.Table[0], FormatVersions.RelocatableRecords, SealedBytesOf(formatThree, 0),
                CancellationToken.None));
        Assert.Contains("format 3", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("format 9", refusal.Message, StringComparison.Ordinal);

        await destination.AppendSealedRecordAsync(
            formatNine.Table[0], FormatVersions.UnstatedRecordLengths, SealedBytesOf(formatNine, 0),
            CancellationToken.None);
        await using var moved = await destination.SealAsync(CancellationToken.None);
        var uploaded = await UploadAsync(store, moved);

        Assert.AreEqual((ulong)Compressible.Length, Assert.ContainsSingle(uploaded.Table).LogicalLength);
        SequenceAssert.AreEqual(new byte[8], uploaded.Bytes.AsSpan((int)uploaded.Table[0].PhysicalOffset + 10, 8).ToArray());
        using var reader = await OpenAsync(store, uploaded);
        await AssertReadsAsync(reader, uploaded.Table[0], Compressible);
    }

    [TestMethod]
    public async Task ARecordReadBeforeItsEnvelope_OpensUnderTheContainerItsHeaderImplies()
    {
        var store = CreateStore();
        var formatThree = await WriteAsync(store, FormatVersions.RelocatableRecords, counter: 10);
        var formatNine = await WriteAsync(store, FormatVersions.UnstatedRecordLengths, counter: 11);

        foreach (var written in new[] { formatThree, formatNine })
        {
            using var assumed = Assumed(store, written);
            await AssertReadsAsync(assumed, RecordSpan.From(written.Table[0]), Compressible);
            await AssertReadsAsync(assumed, RecordSpan.From(written.Table[1]), Incompressible);
        }
    }

    [TestMethod]
    public async Task AHeaderMadeToImplyTheOtherContainer_FailsClosedReadBeforeItsEnvelope()
    {
        // Zeroing a format-3 header's length makes it imply format 9, and
        // stating one in a format-9 header makes it imply 3; either way the
        // associated data names the wrong container and the tag refuses it,
        // so the caller frames the blob from its envelope, which finds the
        // header damaged.
        var store = CreateStore();
        var formatThree = await WriteAsync(store, FormatVersions.RelocatableRecords, counter: 12);
        var formatNine = await WriteAsync(store, FormatVersions.UnstatedRecordLengths, counter: 13);

        var unstated = formatThree.Bytes.ToArray();
        unstated.AsSpan((int)formatThree.Table[0].PhysicalOffset + 10, 8).Clear();
        await OverwriteAsync(store, formatThree.Key, unstated);

        var stated = formatNine.Bytes.ToArray();
        BinaryPrimitives.WriteUInt64BigEndian(
            stated.AsSpan((int)formatNine.Table[0].PhysicalOffset + 10), (ulong)Compressible.Length);
        await OverwriteAsync(store, formatNine.Key, stated);

        foreach (var written in new[] { formatThree, formatNine })
        {
            using var assumed = Assumed(store, written);
            var read = await assumed.ReadRecordAsync(RecordSpan.From(written.Table[0]), CancellationToken.None);
            Assert.AreNotEqual(RecordReadOutcome.Ok, read.Outcome);

            using var framing = await OpenFramingAsync(store, written);
            var framed = await framing.ReadRecordAsync(RecordSpan.From(written.Table[0]), CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.FormatViolation, framed.Outcome, framed.Detail);
        }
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

    private sealed record Written(ObjectKey Key, long Length, byte[] Bytes, IReadOnlyList<RecordTableEntry> Table);

    private LocalFileSystemObjectStore CreateStore() => new(Path.Combine(_root, "store"));

    private static RepositoryReadAuthority DeriveAuthority()
    {
        using var passphrase = Passphrase.Create("a repository of unstated lengths");
        var salt = Enumerable.Repeat((byte)0x4D, KekDerivation.SaltLength).ToArray();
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

    private BlobWriter CreateDataWriter(ushort formatVersion, ulong counter, SpoolPinnedConfiguration? pinned = null)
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
                pinned: pinned,
                formatVersion: formatVersion);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }

    private async ValueTask AppendAsync(
        BlobWriter writer, byte[] plaintext, CompressionProfile profile, byte[] stored) =>
        await writer.AppendRecordAsync(
            ObjectType.SegmentRecord,
            _deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(plaintext)),
            profile,
            (ulong)plaintext.Length,
            stored,
            CancellationToken.None);

    /// <summary>
    /// A data blob at <paramref name="formatVersion"/> holding the records
    /// given, or by default one that compresses and one that does not.
    /// </summary>
    private async Task<Written> WriteAsync(
        LocalFileSystemObjectStore store,
        ushort formatVersion,
        ulong counter,
        IReadOnlyList<(byte[] Plaintext, CompressionProfile Profile, byte[] Stored)>? records = null)
    {
        records ??=
        [
            (Compressible, CompressionProfile.ZstdV1, Compress(Compressible)),
            (Incompressible, CompressionProfile.None, Incompressible),
        ];

        await using var writer = CreateDataWriter(formatVersion, counter);
        foreach (var (plaintext, profile, stored) in records)
        {
            await AppendAsync(writer, plaintext, profile, stored);
        }

        await using var blob = await writer.SealAsync(CancellationToken.None);
        return await UploadAsync(store, blob);
    }

    private static async Task<Written> UploadAsync(LocalFileSystemObjectStore store, SealedBlob blob)
    {
        await using var content = await blob.OpenContentAsync(CancellationToken.None);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, CancellationToken.None);

        using var keyDeriver = new StoreBlobKeyDeriver(new byte[32]);
        var key = BlobStoreKeys.ForBlob(blob.BlobClass, keyDeriver.Derive(blob.BlobId));
        var put = await store.PutAsync(key, blob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        return new Written(key, blob.Length, buffer.ToArray(), [.. blob.RecordTable]);
    }

    private static async Task OverwriteAsync(LocalFileSystemObjectStore store, ObjectKey key, byte[] bytes)
    {
        await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
        var put = await store.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false)),
            PutConditions.IfNotExists,
            CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
    }

    private static byte[] SealedBytesOf(Written written, int index)
    {
        var entry = written.Table[index];
        var prefix = RecordFraming.PrefixLength(BlobEnvelope.Parse(written.Bytes).FormatVersion, BlobClass.Data);
        return written.Bytes.AsSpan(
            (int)entry.PhysicalOffset + RecordHeader.Length,
            prefix + (int)entry.StoredLength + RecordCipher.TagLength).ToArray();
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
            store, written.Key, written.Length, Repo, _deriver, BlobEnvelope.Parse(written.Bytes).BlobId, _opener);

    private static async Task AssertReadsAsync(BlobReader reader, RecordTableEntry entry, byte[] expected)
    {
        var read = await reader.ReadRecordAsync(entry, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        SequenceAssert.AreEqual(expected, read.Plaintext);
    }

    private static async Task AssertReadsAsync(BlobReader reader, RecordSpan span, byte[] expected)
    {
        var read = await reader.ReadRecordAsync(span, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        SequenceAssert.AreEqual(expected, read.Plaintext);
    }

    private ResumeResult Resume()
    {
        var structureKey = _authority.Credential.DeriveMetadataKey(KeyGeneration.Zero);
        try
        {
            return BlobWriter.TryResume(
                SpoolDirectory, Repo, Writer, KeyGeneration.Zero, BlobClass.Data, structureKey,
                EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, Pinned,
                expectedFormatVersion: FormatVersions.UnstatedRecordLengths,
                sealingPublicKey: _authority.Credential.SealingPublicKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }
}
