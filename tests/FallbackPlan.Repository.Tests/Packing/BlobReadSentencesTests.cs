using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// Why a blob's reader refuses a record is one whole sentence for each
/// reason (NFR-UX-002, ADR-0031 Amendment 51).
/// </summary>
/// <remarks>
/// Each was a literal of the packing project's, the detail of a refused read
/// that a check or a restore reports with the record's identifier. Each is
/// now a resource of that project's own, with its numbers written
/// invariantly. A record whose length its header and frame leave unstated,
/// or state past what a record may hold, is read whole by
/// <see cref="UnstatedRecordLengthTests"/>, and one whose padding is not a
/// conforming writer's by <see cref="PaddedRecordTests"/>; what a read
/// refuses, and that the rest of the blob still reads, is held by
/// <see cref="BlobWriterAndReaderTests"/>.
/// </remarks>
[TestClass]
public sealed class BlobReadSentencesTests : IDisposable
{
    private static readonly RepositoryId Repo = RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));
    private static readonly WriterId Writer = WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));
    private static readonly byte[] ClassKey = [.. Enumerable.Range(0, 32).Select(value => (byte)value)];
    private static readonly byte[] ContentIdKey = new byte[32];
    private static readonly byte[] Payload = [.. Enumerable.Repeat((byte)7, 500)];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "fbp-blob-read-sentences", Guid.NewGuid().ToString("n"));
    private readonly ObjectIdDeriver _deriver = new(ContentIdKey);

    private ObjectId PayloadId => _deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(Payload));

    [TestMethod]
    public async Task ARecordWhoseBytesChanged_FailsAuthentication_NamingItsBlob()
    {
        var (store, key, length) = await WriteAsync(PayloadId, (ulong)Payload.Length);
        var path = Directory.EnumerateFiles(Path.Combine(_root, "store"), "*", SearchOption.AllDirectories)
            .Single(file => !file.Contains(".fbp-tmp", StringComparison.Ordinal));
        using (var probe = await OpenAsync(store, key, length))
        {
            var bytes = await File.ReadAllBytesAsync(path);
            bytes[(long)probe.RecordTable[0].PhysicalOffset + 54] ^= 0x01;
            await File.WriteAllBytesAsync(path, bytes);
        }

        using var reader = await OpenAsync(store, key, length);
        var read = await reader.ReadRecordAsync(reader.RecordTable[0], CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.AuthenticationFailed, read.Outcome);
        Assert.AreEqual($"Record {PayloadId} in blob {reader.Envelope.BlobId} failed authentication (specification 04 §7).", read.Detail);
    }

    [TestMethod]
    public async Task ARecordWrittenUnderAnotherIdentifier_DoesNotMatchIt()
    {
        var another = _deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash([.. Payload, 0x00]));
        var (store, key, length) = await WriteAsync(another, (ulong)Payload.Length);

        using var reader = await OpenAsync(store, key, length);
        var read = await reader.ReadRecordAsync(reader.RecordTable[0], CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.ContentMismatch, read.Outcome);
        Assert.AreEqual($"Record {another} decrypted but its plaintext does not match its identifier (specification 04 §6 step 7).", read.Detail);
    }

    [TestMethod]
    public async Task AnUncompressedRecordStatedLongerThanItIs_NamesBothLengths()
    {
        // A header of format 9 states no length, so an entry's is the only one
        // there is, and nothing before the opened record can check it. A data
        // blob of that format seals a key per record; a metadata blob does not.
        var (store, key, length) = await WriteAsync(PayloadId, (ulong)Payload.Length, FormatVersions.UnstatedRecordLengths);

        using var reader = await OpenAsync(store, key, length);
        var read = await reader.ReadRecordAsync(
            reader.RecordTable[0] with { LogicalLength = (ulong)Payload.Length + 1 }, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.FormatViolation, read.Outcome);
        Assert.AreEqual(
            $"Record {PayloadId} is stored uncompressed in 500 bytes and its plaintext length is stated as 501 (specification 04 §2.1).",
            read.Detail);
    }

    [TestMethod]
    public async Task AnEntryNamingAProfileThisReaderDoesNotKnow_IsRefusedNotGuessed()
    {
        var (store, key, length) = await WriteAsync(PayloadId, (ulong)Payload.Length);

        using var reader = await OpenAsync(store, key, length);
        var read = await reader.ReadRecordAsync(reader.RecordTable[0] with { EncryptionProfileValue = 0x00EE }, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.UnsupportedProfile, read.Outcome);
        Assert.AreEqual("Encryption profile 0x00ee is not supported by this reader; refused, not guessed (specification 00 §3).", read.Detail);
    }

    [TestMethod]
    public async Task AnEntryStatingALengthPastTheSegmentBound_IsRefusedBeforeAllocation()
    {
        var (store, key, length) = await WriteAsync(PayloadId, (ulong)Payload.Length);

        using var reader = await OpenAsync(store, key, length);
        var read = await reader.ReadRecordAsync(
            reader.RecordTable[0] with { LogicalLength = (ulong)FormatLimits.MaxRecordStoredLength + 1 }, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.FormatViolation, read.Outcome);
        Assert.AreEqual(
            "logical_length 67108865 exceeds the 64 MiB segment bound (specification 00 §8) — refused before allocation.", read.Detail);
    }

    [TestMethod]
    public async Task AHeaderThatDisagreesWithTheEntryOrTheFooter_SaysWhichAndWhere()
    {
        var (store, key, length) = await WriteAsync(PayloadId, (ulong)Payload.Length);

        using var reader = await OpenAsync(store, key, length);
        var entry = reader.RecordTable[0];
        var another = _deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash([0x00]));
        var byEntry = await reader.ReadRecordAsync(entry with { ObjectId = another }, CancellationToken.None);
        var byFooter = await reader.ReadRecordAsync(entry with { Ordinal = entry.Ordinal + 1 }, CancellationToken.None);

        Assert.AreEqual(
            $"The record header at offset {entry.PhysicalOffset} disagrees with the table entry that named it — a damage finding "
            + "(specification 05 §3.1).",
            byEntry.Detail);
        Assert.AreEqual(
            $"The record header at offset {entry.PhysicalOffset} disagrees with the footer's table entry — a damage finding "
            + "(specification 05 §3.1).",
            byFooter.Detail);
    }

    public void Dispose()
    {
        _deriver.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    /// <summary>Writes one uncompressed record under <paramref name="id"/>, stated as <paramref name="logicalLength"/> long.</summary>
    private async Task<(LocalFileSystemObjectStore Store, ObjectKey Key, long Length)> WriteAsync(
        ObjectId id, ulong logicalLength, ushort formatVersion = FormatVersions.Symmetric)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        await using var writer = BlobWriter.Create(
            Repo,
            Writer,
            KeyGeneration.Zero,
            formatVersion >= FormatVersions.UnstatedRecordLengths ? BlobClass.Metadata : BlobClass.Data,
            ClassKey,
            42,
            EncryptionProfile.Aes256GcmV1,
            BlobWriteProfile.LocalDefault,
            Path.Combine(_root, "spool"),
            formatVersion);
        await writer.AppendRecordAsync(ObjectType.SegmentRecord, id, CompressionProfile.None, logicalLength, Payload, CancellationToken.None);

        await using var sealedBlob = await writer.SealAsync(CancellationToken.None);
        using var keyDeriver = new StoreBlobKeyDeriver(new byte[32]);
        var key = BlobStoreKeys.ForBlob(sealedBlob.BlobClass, keyDeriver.Derive(sealedBlob.BlobId));
        var put = await store.PutAsync(key, sealedBlob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        return (store, key, sealedBlob.Length);
    }

    private ValueTask<BlobReader> OpenAsync(LocalFileSystemObjectStore store, ObjectKey key, long length) =>
        BlobReader.OpenAsync(store, key, length, Repo, (_, _) => ClassKey, _deriver, CancellationToken.None);
}
