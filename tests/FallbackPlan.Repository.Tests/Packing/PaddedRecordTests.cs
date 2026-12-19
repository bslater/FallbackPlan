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
/// The format-10 blob plane
/// ([ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md);
/// specification 10 §4.2): a writer for a format-10 repository stores every
/// record it frames under <c>zstd-padme-v1</c>, its stored length padded to
/// a Padmé length. A record that compressed keeps its frame. One that did not
/// is framed raw, so that its length is stated inside the ciphertext. Records
/// whose lengths share a Padmé length then show a store one stored length. A
/// record stored as it is whose length is a power of two of at least 64 KiB
/// is left as it is: every full segment is that length already, and framing
/// would carry it to the next. Establishes NFR-SEC-001's clause on padded
/// stored lengths, and FR-ARCH-009 for the padded profile.
/// </summary>
/// <remarks>
/// The container is format 9's. A padded record says so by its compression
/// profile, so a reader needs nothing from the repository's version to read
/// one, and a record moves between format-9 containers as any other does.
/// </remarks>
[TestClass]
public sealed class PaddedRecordTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("5152535455565758595a5b5c5d5e5f60"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff"));

    private static readonly byte[] ContentIdKey = new byte[32];

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private static readonly SpoolPinnedConfiguration Pinned =
        new(1, 65_536, 0, 0, CompressionProfile.ZstdV1.Value, ZstdSegmentCodec.CodecVersion, EncryptionProfile.Aes256GcmV1.Value);

    /// <summary>Compresses well, so its record is a zstd frame.</summary>
    private static readonly byte[] Compressible =
        [.. Enumerable.Repeat("a segment that compresses "u8.ToArray(), 200).SelectMany(text => text).Take(5_000)];

    /// <summary>Does not compress, so its record is framed raw.</summary>
    private static readonly byte[] Incompressible = RandomNumberGenerator.GetBytes(3_000);

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-padded-record-tests", Guid.NewGuid().ToString("n"));

    private readonly RepositoryReadAuthority _authority = DeriveAuthority();
    private readonly ObjectIdDeriver _deriver = new(ContentIdKey);
    private readonly SealedContentKeyOpener _opener;

    public PaddedRecordTests()
    {
        _opener = new SealedContentKeyOpener(_authority.SealingPrivateKey, Repo);
    }

    private string SpoolDirectory => Path.Combine(_root, "spool");

    [TestMethod]
    public async Task APaddingWriter_StoresEachRecordAtItsFramesPaddedLength_UnderTheProfileThatSaysSo()
    {
        var store = CreateStore();
        var compressed = Compress(Compressible);

        var written = await WriteAsync(store, counter: 1, padRecords: true);

        Assert.AreEqual(FormatVersions.UnstatedRecordLengths, BlobEnvelope.Parse(written.Bytes).FormatVersion);
        Assert.IsTrue(RecordPadding.TryPaddedLength(compressed.Length, out var compressedPadded));
        Assert.IsTrue(RecordPadding.TryPaddedLength(RecordPadding.RawFrameLength(Incompressible.Length), out var rawPadded));
        CollectionAssert.AreEqual(
            new uint[] { (uint)compressedPadded, (uint)rawPadded },
            written.Table.Select(entry => entry.StoredLength).ToArray());
        Assert.IsTrue(written.Table.All(entry => entry.CompressionProfileValue == CompressionProfile.ZstdPadmeV1.Value));
        CollectionAssert.AreEqual(
            new ulong[] { (ulong)Compressible.Length, (ulong)Incompressible.Length },
            written.Table.Select(entry => entry.LogicalLength).ToArray(),
            "the footer keeps each plaintext length");

        foreach (var entry in written.Table)
        {
            var header = RecordHeader.Parse(
                written.Bytes.AsSpan((int)entry.PhysicalOffset, RecordHeader.Length), FormatVersions.UnstatedRecordLengths);
            Assert.AreEqual(CompressionProfile.ZstdPadmeV1, header.CompressionProfile);
            Assert.IsFalse(header.StatesLogicalLength);
        }

        using var reader = await OpenAsync(store, written);
        await AssertReadsAsync(reader, written.Table[0], Compressible);
        await AssertReadsAsync(reader, written.Table[1], Incompressible);
    }

    [TestMethod]
    public async Task APaddedRecord_ReadsByItsSpanAlone_AndBeforeItsEnvelope()
    {
        var store = CreateStore();
        var written = await WriteAsync(store, counter: 2, padRecords: true);

        using var framing = await OpenFramingAsync(store, written);
        await AssertReadsAsync(framing, RecordSpan.From(written.Table[0]), Compressible);
        await AssertReadsAsync(framing, RecordSpan.From(written.Table[1]), Incompressible);

        using var assumed = Assumed(store, written);
        await AssertReadsAsync(assumed, RecordSpan.From(written.Table[0]), Compressible);
        await AssertReadsAsync(assumed, RecordSpan.From(written.Table[1]), Incompressible);
    }

    [TestMethod]
    public async Task RecordsWhoseLengthsShareAPadmeLength_ShowAStoreOneStoredLength()
    {
        var store = CreateStore();
        var shorter = RandomNumberGenerator.GetBytes(3_000);
        var longer = RandomNumberGenerator.GetBytes(3_040);

        var written = await WriteAsync(
            store, counter: 3, padRecords: true,
            [(shorter, CompressionProfile.None, shorter), (longer, CompressionProfile.None, longer)]);

        Assert.AreEqual(written.Table[0].StoredLength, written.Table[1].StoredLength);
        Assert.AreEqual(3_072u, written.Table[0].StoredLength);

        using var reader = await OpenAsync(store, written);
        await AssertReadsAsync(reader, written.Table[0], shorter);
        await AssertReadsAsync(reader, written.Table[1], longer);
    }

    [TestMethod]
    public async Task AFullSegmentStoredAsItIs_IsLeftAsItIs_AndAShorterPowerOfTwoIsPadded()
    {
        // Every full segment is its segment size already, a power of two of
        // at least 64 KiB, and framing it would carry it to the next Padmé
        // length: 3.1 % on every full segment at 1 MiB.
        var store = CreateStore();
        var full = RandomNumberGenerator.GetBytes(SegmentSize.MinimumBytes);
        var half = RandomNumberGenerator.GetBytes(SegmentSize.MinimumBytes / 2);

        var written = await WriteAsync(
            store, counter: 4, padRecords: true,
            [(full, CompressionProfile.None, full), (half, CompressionProfile.None, half)]);

        Assert.AreEqual(CompressionProfile.None.Value, written.Table[0].CompressionProfileValue);
        Assert.AreEqual((uint)full.Length, written.Table[0].StoredLength);
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1.Value, written.Table[1].CompressionProfileValue);
        Assert.IsGreaterThan((uint)half.Length, written.Table[1].StoredLength);

        using var reader = await OpenAsync(store, written);
        await AssertReadsAsync(reader, written.Table[0], full);
        await AssertReadsAsync(reader, written.Table[1], half);
    }

    [TestMethod]
    public async Task AWriterThatDoesNotPad_WritesAsFormatNineDid()
    {
        var store = CreateStore();
        var written = await WriteAsync(store, counter: 5, padRecords: false);

        Assert.AreEqual(CompressionProfile.ZstdV1.Value, written.Table[0].CompressionProfileValue);
        Assert.AreEqual((uint)Compress(Compressible).Length, written.Table[0].StoredLength);
        Assert.AreEqual(CompressionProfile.None.Value, written.Table[1].CompressionProfileValue);
        Assert.AreEqual((uint)Incompressible.Length, written.Table[1].StoredLength);
    }

    [TestMethod]
    public async Task AMetadataRecord_IsPaddedToo()
    {
        // A manifest's size says how many segments a file has and how long
        // its name is, so a format-10 writer pads the metadata plane as it
        // pads the data plane.
        var store = CreateStore();
        var manifest = RandomNumberGenerator.GetBytes(500);

        await using var writer = CreateMetadataWriter(counter: 6, padRecords: true);
        await writer.AppendRecordAsync(
            ObjectType.FileVersionManifest,
            _deriver.Derive(ObjectType.FileVersionManifest, ContentHasher.Hash(manifest)),
            CompressionProfile.None,
            (ulong)manifest.Length,
            manifest,
            CancellationToken.None);
        await using var blob = await writer.SealAsync(CancellationToken.None);
        var written = await UploadAsync(store, blob);

        var entry = Assert.ContainsSingle(written.Table);
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1.Value, entry.CompressionProfileValue);
        Assert.AreEqual(entry.StoredLength, (uint)RecordPadding.Padme(entry.StoredLength));
        Assert.IsGreaterThan((uint)manifest.Length, entry.StoredLength);

        using var reader = await OpenAsync(store, written);
        await AssertReadsAsync(reader, entry, manifest);
    }

    [TestMethod]
    public async Task AnInterruptedPaddedSpool_ResumesWithEachRecordsLength_AndGoesOnPadding()
    {
        var writer = CreateDataWriter(counter: 7, padRecords: true, Pinned);
        await AppendAsync(writer, Compressible, CompressionProfile.ZstdV1, Compress(Compressible));
        await AppendAsync(writer, Incompressible, CompressionProfile.None, Incompressible);
        await writer.AbandonAsync();
        await writer.DisposeAsync();

        Assert.IsInstanceOfType<ResumeResult.Resumed>(Resume(padRecords: true), out var outcome);
        await using var resumed = outcome.Writer;
        CollectionAssert.AreEqual(
            new ulong[] { (ulong)Compressible.Length, (ulong)Incompressible.Length },
            resumed.Entries.Select(entry => entry.LogicalLength).ToArray());

        var third = RandomNumberGenerator.GetBytes(1_500);
        await AppendAsync(resumed, third, CompressionProfile.None, third);

        var store = CreateStore();
        await using var blob = await resumed.SealAsync(CancellationToken.None);
        var uploaded = await UploadAsync(store, blob);
        Assert.IsTrue(uploaded.Table.All(entry => entry.CompressionProfileValue == CompressionProfile.ZstdPadmeV1.Value));

        using var reader = await OpenAsync(store, uploaded);
        await AssertReadsAsync(reader, reader.RecordTable[0], Compressible);
        await AssertReadsAsync(reader, reader.RecordTable[1], Incompressible);
        await AssertReadsAsync(reader, reader.RecordTable[2], third);
    }

    [TestMethod]
    public async Task APaddedRecordWhosePaddingIsNotZero_IsDamage_ReadByItsFooterOrByItsSpan()
    {
        var frame = RawFrameOf(Incompressible);
        Assert.IsTrue(RecordPadding.TryPaddedLength(frame.Length, out var padded));
        var payload = new byte[padded];
        RecordPadding.WritePadding(payload.AsSpan(0, payload.Length - frame.Length));
        frame.CopyTo(payload.AsSpan(payload.Length - frame.Length));
        payload[9] = 0xAA;
        Assert.IsFalse(RecordPadding.TryFindFrame(payload, out _, out var refusal));

        var store = CreateStore();
        var written = await WriteAsync(
            store, counter: 8, padRecords: false, [(Incompressible, CompressionProfile.ZstdPadmeV1, payload)]);

        using var reader = await OpenAsync(store, written);
        var byFooter = await reader.ReadRecordAsync(written.Table[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, byFooter.Outcome, byFooter.Detail);
        Assert.AreEqual($"Record {written.Table[0].ObjectId}: {refusal}", byFooter.Detail);

        using var framing = await OpenFramingAsync(store, written);
        var bySpan = await framing.ReadRecordAsync(RecordSpan.From(written.Table[0]), CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, bySpan.Outcome, bySpan.Detail);
    }

    [TestMethod]
    public async Task APaddedRecordNotAtItsFramesPaddedLength_IsDamage()
    {
        // Unpadded where the rule pads: a writer that skipped the padding
        // is not a conforming one, and the length it leaves is exact.
        var frame = RawFrameOf(Incompressible);
        Assert.IsTrue(RecordPadding.TryPaddedLength(frame.Length, out var padded));
        Assert.AreNotEqual((long)frame.Length, padded);

        var store = CreateStore();
        var written = await WriteAsync(
            store, counter: 9, padRecords: false, [(Incompressible, CompressionProfile.ZstdPadmeV1, frame)]);

        using var reader = await OpenAsync(store, written);
        var read = await reader.ReadRecordAsync(written.Table[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.FormatViolation, read.Outcome, read.Detail);
    }

    [TestMethod]
    public async Task APaddedRecord_MovesBetweenFormatNineContainers_AndStillReads()
    {
        var store = CreateStore();
        var source = await WriteAsync(store, counter: 10, padRecords: true);

        await using var destination = CreateDataWriter(counter: 11, padRecords: false);
        await destination.AppendSealedRecordAsync(
            source.Table[1], FormatVersions.UnstatedRecordLengths, SealedBytesOf(source, 1), CancellationToken.None);
        await using var moved = await destination.SealAsync(CancellationToken.None);
        var uploaded = await UploadAsync(store, moved);

        var entry = Assert.ContainsSingle(uploaded.Table);
        Assert.AreEqual(source.Table[1].StoredLength, entry.StoredLength);
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1.Value, entry.CompressionProfileValue);
        using var reader = await OpenAsync(store, uploaded);
        await AssertReadsAsync(reader, entry, Incompressible);
    }

    [TestMethod]
    public void AWriterThatPads_IsRefusedAContainerThatStatesItsLengths()
    {
        // A padded record's header states no length, which only a format-9
        // container's rule allows (04 §2.1).
        Assert.ThrowsExactly<ArgumentException>(
            () => CreateDataWriter(counter: 12, padRecords: true, formatVersion: FormatVersions.RelocatableRecords));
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
        using var passphrase = Passphrase.Create("a repository of padded lengths");
        var salt = Enumerable.Repeat((byte)0x5D, KekDerivation.SaltLength).ToArray();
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

    private BlobWriter CreateDataWriter(
        ulong counter,
        bool padRecords,
        SpoolPinnedConfiguration? pinned = null,
        ushort formatVersion = FormatVersions.UnstatedRecordLengths)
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
                formatVersion: formatVersion,
                padRecords: padRecords);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }

    private BlobWriter CreateMetadataWriter(ulong counter, bool padRecords)
    {
        var metadataKey = _authority.Credential.DeriveMetadataKey(KeyGeneration.Zero);
        try
        {
            return BlobWriter.Create(
                Repo,
                Writer,
                KeyGeneration.Zero,
                BlobClass.Metadata,
                metadataKey,
                counter,
                EncryptionProfile.Aes256GcmV1,
                BlobWriteProfile.LocalDefault,
                SpoolDirectory,
                formatVersion: FormatVersions.UnstatedRecordLengths,
                padRecords: padRecords);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(metadataKey);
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
    /// A format-9 data blob holding the records given, or by default one
    /// that compresses and one that does not.
    /// </summary>
    private async Task<Written> WriteAsync(
        LocalFileSystemObjectStore store,
        ulong counter,
        bool padRecords,
        IReadOnlyList<(byte[] Plaintext, CompressionProfile Profile, byte[] Stored)>? records = null)
    {
        records ??=
        [
            (Compressible, CompressionProfile.ZstdV1, Compress(Compressible)),
            (Incompressible, CompressionProfile.None, Incompressible),
        ];

        await using var writer = CreateDataWriter(counter, padRecords);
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

    private ResumeResult Resume(bool padRecords)
    {
        var structureKey = _authority.Credential.DeriveMetadataKey(KeyGeneration.Zero);
        try
        {
            return BlobWriter.TryResume(
                SpoolDirectory, Repo, Writer, KeyGeneration.Zero, BlobClass.Data, structureKey,
                EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, Pinned,
                expectedFormatVersion: FormatVersions.UnstatedRecordLengths,
                sealingPublicKey: _authority.Credential.SealingPublicKey,
                padRecords: padRecords);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }
}
