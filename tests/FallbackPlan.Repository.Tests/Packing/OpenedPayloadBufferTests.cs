using System.Buffers;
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

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// A record whose stored payload is not its plaintext, a padded or a
/// compressed one, is opened into a buffer the reader rents, and the buffer
/// is cleared and handed back once its content is out
/// ([ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)
/// Amendment 2). So a padded record of content that did not compress
/// allocates what an unpadded one does, the content once. Every buffer a
/// read rents goes back cleared, whatever the read says: read, refused by
/// its padding or the decoder, failing authentication, or not matching its
/// identifier. A record stored as it is opens into its plaintext and rents
/// nothing. NFR-PERF-001 (what a read holds is bounded by the record, and
/// what it lets go is not left for the collector) and FR-ARCH-009 for a
/// record read through a rented buffer.
/// </summary>
[TestClass]
public sealed class OpenedPayloadBufferTests : IDisposable
{
    private const int ContentBytes = 8_000;

    private const int Records = 32;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("707172737475767778797a7b7c7d7e7f"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("c0c1c2c3c4c5c6c7c8c9cacbcccdcecf"));

    private static readonly byte[] ContentIdKey = new byte[32];

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private static readonly byte[] Compressible =
        [.. Enumerable.Repeat("a record that compresses "u8.ToArray(), 200).SelectMany(text => text).Take(5_000)];

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-opened-payload-tests", Guid.NewGuid().ToString("n"));

    private readonly RepositoryReadAuthority _authority = DeriveAuthority();
    private readonly ObjectIdDeriver _deriver = new(ContentIdKey);
    private readonly SealedContentKeyOpener _opener;

    public OpenedPayloadBufferTests()
    {
        _opener = new SealedContentKeyOpener(_authority.SealingPrivateKey, Repo);
    }

    private string SpoolDirectory => Path.Combine(_root, "spool");

    [TestMethod]
    [DoNotParallelize] // Counts every allocation the process makes: a read may complete on another thread.
    public async Task APaddedRecordsRead_AllocatesWhatAnUnpaddedRecordsReadDoes()
    {
        // The same content, written padded and not. Neither compresses, so
        // the unpadded record's payload is its plaintext and the padded one's
        // is a raw frame behind its padding.
        byte[][] contents = [.. Enumerable.Range(0, Records).Select(_ => RandomNumberGenerator.GetBytes(ContentBytes))];
        var store = CreateStore();
        var padded = await WriteAsync(store, counter: 1, padRecords: true, Incompressible(contents));
        var unpadded = await WriteAsync(store, counter: 2, padRecords: false, Incompressible(contents));

        var paddedRead = await MedianAllocationAsync(store, padded, contents);
        var unpaddedRead = await MedianAllocationAsync(store, unpadded, contents);

        // A padded record's sealed bytes are longer by its padding, which its
        // fetch allocates; a second buffer of its content would be 8 000
        // bytes more.
        Assert.IsLessThan(
            unpaddedRead + 1_024,
            paddedRead,
            $"a padded read allocated {paddedRead} bytes against an unpadded read's {unpaddedRead}");
    }

    [TestMethod]
    public async Task EveryBufferARecordIsOpenedInto_IsHandedBackCleared_WhateverTheReadSays()
    {
        var raw = RandomNumberGenerator.GetBytes(3_000);
        var refusedByTheDecoder = RandomNumberGenerator.GetBytes(3_000);
        var unfinished = RawFrameOf(refusedByTheDecoder);
        unfinished[7] &= 0xFE;
        var refusedByItsPadding = RandomNumberGenerator.GetBytes(3_000);
        var badPadding = Padded(RawFrameOf(refusedByItsPadding));
        Assert.AreNotEqual(0, PaddingLength(badPadding), "the record has padding to damage");
        badPadding[0] ^= 0x01;
        var mismatched = RandomNumberGenerator.GetBytes(3_000);
        var failsAuthentication = RandomNumberGenerator.GetBytes(3_000);

        var store = CreateStore();
        await using var writer = CreateDataWriter(counter: 3, padRecords: false);
        await AppendAsync(writer, raw, CompressionProfile.ZstdPadmeV1, Padded(RawFrameOf(raw)));
        await AppendAsync(writer, Compressible, CompressionProfile.ZstdPadmeV1, Padded(Compress(Compressible)));
        await AppendAsync(writer, Compressible, CompressionProfile.ZstdV1, Compress(Compressible), objectOf: Reversed(Compressible));
        await AppendAsync(writer, refusedByTheDecoder, CompressionProfile.ZstdPadmeV1, Padded(unfinished));
        await AppendAsync(writer, refusedByItsPadding, CompressionProfile.ZstdPadmeV1, badPadding);
        await AppendAsync(writer, mismatched, CompressionProfile.ZstdPadmeV1, Padded(RawFrameOf(mismatched)), objectOf: Reversed(mismatched));
        await AppendAsync(writer, failsAuthentication, CompressionProfile.ZstdPadmeV1, Padded(RawFrameOf(failsAuthentication)));
        await using var blob = await writer.SealAsync(CancellationToken.None);
        var written = await UploadAsync(store, blob);
        DamageStoredPayload(written, written.Table[6]);

        using var reader = await OpenAsync(store, written);
        var pool = new RecordingPool();
        reader.OpenedPayloads = pool;

        RecordReadOutcome[] expected =
        [
            RecordReadOutcome.Ok,
            RecordReadOutcome.Ok,
            RecordReadOutcome.ContentMismatch,
            RecordReadOutcome.FormatViolation,
            RecordReadOutcome.FormatViolation,
            RecordReadOutcome.ContentMismatch,
            RecordReadOutcome.AuthenticationFailed,
        ];
        for (var index = 0; index < expected.Length; index++)
        {
            var read = await reader.ReadRecordAsync(written.Table[index], CancellationToken.None);
            Assert.AreEqual(expected[index], read.Outcome, $"record {index}: {read.Detail}");
            Assert.AreEqual(index + 1, pool.Rented, $"record {index} was opened into a rented buffer");
            Assert.AreEqual(pool.Rented, pool.Returned, $"record {index}'s buffer was handed back");
        }

        var again = await reader.ReadRecordAsync(written.Table[0], CancellationToken.None);
        SequenceAssert.AreEqual(raw, again.Plaintext!);
        var compressed = await reader.ReadRecordAsync(written.Table[1], CancellationToken.None);
        SequenceAssert.AreEqual(Compressible, compressed.Plaintext!);

        Assert.AreEqual(0, pool.HandedBackUncleared, "every buffer was cleared before it went back");
        Assert.AreEqual(pool.Rented, pool.Returned);
    }

    [TestMethod]
    public async Task ARecordStoredAsItIs_IsOpenedIntoItsPlaintext_AndRentsNothing()
    {
        var content = RandomNumberGenerator.GetBytes(ContentBytes);
        var store = CreateStore();
        var written = await WriteAsync(store, counter: 4, padRecords: false, Incompressible([content]));
        Assert.AreEqual(CompressionProfile.None.Value, written.Table[0].CompressionProfileValue);

        using var reader = await OpenAsync(store, written);
        var pool = new RecordingPool();
        reader.OpenedPayloads = pool;

        var read = await reader.ReadRecordAsync(written.Table[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        SequenceAssert.AreEqual(content, read.Plaintext!);
        Assert.AreEqual(0, pool.Rented);
    }

    [TestMethod]
    public async Task ReadsAtOnce_EachOpenIntoABufferOfTheirOwn()
    {
        byte[][] contents = [.. Enumerable.Range(0, 8).Select(index => RandomNumberGenerator.GetBytes(2_000 + (index * 977)))];
        var store = CreateStore();
        var written = await WriteAsync(store, counter: 5, padRecords: true, Incompressible(contents));

        using var reader = await OpenAsync(store, written);
        var pool = new RecordingPool();
        reader.OpenedPayloads = pool;
        await Task.WhenAll(Enumerable.Range(0, 64).Select(read => Task.Run(async () =>
        {
            var index = read % contents.Length;
            var result = await reader.ReadRecordAsync(written.Table[index], CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, result.Outcome, result.Detail);
            SequenceAssert.AreEqual(contents[index], result.Plaintext!);
        })));

        Assert.AreEqual(64, pool.Rented);
        Assert.AreEqual(64, pool.Returned);
        Assert.AreEqual(0, pool.HandedBackUncleared);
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

    /// <summary>
    /// Hands out arrays full of what an earlier renter might have left, and
    /// notes whether each comes back with the part it was asked for cleared.
    /// </summary>
    private sealed class RecordingPool : ArrayPool<byte>
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<byte[], int> _out = new(ReferenceEqualityComparer.Instance);

        public int Rented { get; private set; }

        public int Returned { get; private set; }

        public int HandedBackUncleared { get; private set; }

        public override byte[] Rent(int minimumLength)
        {
            var array = new byte[minimumLength + 13];
            array.AsSpan().Fill(0xCC);
            lock (_lock)
            {
                _out.Add(array, minimumLength);
                Rented++;
            }

            return array;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            lock (_lock)
            {
                Assert.IsTrue(_out.Remove(array, out var asked), "an array this pool handed out, handed back once");
                Returned++;
                if (!clearArray && array.AsSpan(0, asked).ContainsAnyExcept((byte)0))
                {
                    HandedBackUncleared++;
                }
            }
        }
    }

    private LocalFileSystemObjectStore CreateStore() => new(Path.Combine(_root, "store"));

    private static RepositoryReadAuthority DeriveAuthority()
    {
        using var passphrase = Passphrase.Create("a repository of opened payloads");
        var salt = Enumerable.Repeat((byte)0x4F, KekDerivation.SaltLength).ToArray();
        return WriteOnlyDerivation.Derive(passphrase, TinyParameters, salt, KdfValidationMode.OpenRepository);
    }

    private static Func<BlobClass, KeyGeneration, byte[]> StructureKeys(RepositoryWriteCredential credential) =>
        (blobClass, generation) => blobClass == BlobClass.Metadata
            ? credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException("a write-only holder was asked for a data key");

    private static (byte[] Plaintext, CompressionProfile Profile, byte[] Stored)[] Incompressible(byte[][] contents) =>
        [.. contents.Select(content => (content, CompressionProfile.None, content))];

    private static byte[] Reversed(byte[] content) => [.. content.Reverse()];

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

    private static int PaddingLength(byte[] payload)
    {
        Assert.IsTrue(RecordPadding.TryFindFrame(payload, out var frameOffset, out var refusal), refusal);
        return frameOffset;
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

    private async Task AppendAsync(
        BlobWriter writer, byte[] plaintext, CompressionProfile profile, byte[] stored, byte[]? objectOf = null) =>
        await writer.AppendRecordAsync(
            ObjectType.SegmentRecord,
            _deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(objectOf ?? plaintext)),
            profile,
            (ulong)plaintext.Length,
            stored,
            CancellationToken.None);

    private async Task<Written> WriteAsync(
        LocalFileSystemObjectStore store,
        ulong counter,
        bool padRecords,
        IReadOnlyList<(byte[] Plaintext, CompressionProfile Profile, byte[] Stored)> records)
    {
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
        using var keyDeriver = new StoreBlobKeyDeriver(new byte[32]);
        var key = BlobStoreKeys.ForBlob(blob.BlobClass, keyDeriver.Derive(blob.BlobId));
        var put = await store.PutAsync(key, blob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        return new Written(key, blob.Length, blob.BlobId, [.. blob.RecordTable]);
    }

    /// <summary>Flips a byte of a record's sealed payload where the store keeps the blob.</summary>
    private void DamageStoredPayload(Written written, RecordTableEntry entry)
    {
        var file = Directory.EnumerateFiles(Path.Combine(_root, "store"), "*", SearchOption.AllDirectories)
            .Single(path => new FileInfo(path).Length == written.Length);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite);
        var length = RecordFraming.RecordLength(FormatVersions.UnstatedRecordLengths, BlobClass.Data, entry.StoredLength);
        stream.Position = (long)entry.PhysicalOffset + length - RecordCipher.TagLength - 1;
        var original = stream.ReadByte();
        stream.Position--;
        stream.WriteByte((byte)(original ^ 0x01));
    }

    private async Task<BlobReader> OpenAsync(LocalFileSystemObjectStore store, Written written) =>
        await BlobReader.OpenAsync(
            store, written.Key, written.Length, Repo, StructureKeys(_authority.Credential), _deriver,
            CancellationToken.None, _opener);

    private async Task<long> MedianAllocationAsync(LocalFileSystemObjectStore store, Written written, byte[][] contents)
    {
        using var reader = await OpenAsync(store, written);

        // Once, so that what the reader sets up for its first read is not counted.
        var warm = await reader.ReadRecordAsync(written.Table[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, warm.Outcome, warm.Detail);

        var allocated = new long[contents.Length];
        for (var index = 0; index < contents.Length; index++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var read = await reader.ReadRecordAsync(written.Table[index], CancellationToken.None);
            allocated[index] = GC.GetTotalAllocatedBytes(precise: true) - before;
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
            SequenceAssert.AreEqual(contents[index], read.Plaintext!);
        }

        Array.Sort(allocated);
        return allocated[allocated.Length / 2];
    }
}
