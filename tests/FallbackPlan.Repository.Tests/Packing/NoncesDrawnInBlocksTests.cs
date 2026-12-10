using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// A format-3 record's carried nonce (specification 04 §3;
/// [ADR-0052](../../../docs/adr/0052-relocatable-records-format-v3.md)
/// Amendment 1) is drawn from the CSPRNG in blocks, not one a record
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
/// Amendment 6): a writer draws 64 at once, gives each to one record in
/// turn, and draws again when none is left. Establishes NFR-SEC-003 for the
/// block: many records of one writer, across its draws, take pairwise
/// distinct nonces, at stamp 9 and in a stamp-12 data blob; two writers of
/// the same objects, whose records share their keys, share no nonce; every
/// record still opens; and what a writer holds of a block is zeroed when it
/// is disposed, as its keys are.
/// </summary>
[TestClass]
public sealed class NoncesDrawnInBlocksTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("5152535455565758595a5b5c5d5e5f60"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff"));

    private static readonly byte[] ClassKey = Enumerable.Range(0, 32).Select(value => (byte)(value ^ 0x3A)).ToArray();

    private static readonly byte[] ContentIdKey = new byte[32];

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private const ushort StampTwelve = 12;

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-nonce-block-tests", Guid.NewGuid().ToString("n"));

    private string SpoolDirectory => Path.Combine(_root, "spool");

    [TestMethod]
    public async Task AWritersRecords_TakeTheirNoncesFromBlocks_EachADifferentOne()
    {
        // 200 records span four draws of 64, so a block's last nonce and the
        // next block's first are among them.
        var store = CreateStore();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var payloads = Payloads(200, 0x10);

        await using var writer = CreateMetadataWriter(counter: 1);
        foreach (var payload in payloads)
        {
            await AppendAsync(writer, payload, deriver);
        }

        Assert.AreEqual(4L, writer.NonceDraws, "a draw for every 64 records, not one for each");

        await using var blob = await writer.SealAsync(CancellationToken.None);
        var bytes = await BytesOfAsync(blob);
        var nonces = blob.RecordTable.Select(entry => NonceOf(bytes, entry)).ToList();
        Assert.HasCount(200, nonces.Distinct(StringComparer.Ordinal), "no two records took one nonce");

        var (key, length) = await UploadAsync(store, blob);
        using var readDeriver = new ObjectIdDeriver(ContentIdKey);
        using var reader = await BlobReader.OpenAsync(
            store, key, length, Repo, (_, _) => ClassKey, readDeriver, CancellationToken.None);
        await AssertReadsAsync(reader, payloads);
    }

    [TestMethod]
    public async Task AStampTwelveDataWriter_TakesItsNoncesFromBlocks_EachADifferentOne()
    {
        var store = CreateStore();
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var payloads = Payloads(100, 0x60);

        await using var writer = CreateDataWriter(authority, counter: 2);
        foreach (var payload in payloads)
        {
            await AppendAsync(writer, payload, deriver);
        }

        Assert.AreEqual(2L, writer.NonceDraws);

        await using var blob = await writer.SealAsync(CancellationToken.None);
        var bytes = await BytesOfAsync(blob);
        Assert.HasCount(
            100, blob.RecordTable.Select(entry => NonceOf(bytes, entry)).Distinct(StringComparer.Ordinal));

        var (key, length) = await UploadAsync(store, blob);
        using var readDeriver = new ObjectIdDeriver(ContentIdKey);
        using var grant = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var reader = await BlobReader.OpenAsync(
            store, key, length, Repo, StructureKeys(authority.Credential), readDeriver, CancellationToken.None, grant);
        await AssertReadsAsync(reader, payloads);
    }

    [TestMethod]
    public async Task TwoWritersOfTheSameObjects_TakeNoNonceInCommon()
    {
        // A structure record's key is its object's under the class key, so
        // the same object sealed by two writers is sealed under one key: what
        // keeps those two seals apart is the nonce each writer drew. A block
        // is a writer's own, never one another writer takes from.
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var payloads = Payloads(130, 0x30);

        await using var one = CreateMetadataWriter(counter: 3);
        await using var other = CreateMetadataWriter(counter: 4);
        foreach (var payload in payloads)
        {
            await AppendAsync(one, payload, deriver);
            await AppendAsync(other, payload, deriver);
        }

        await using var oneBlob = await one.SealAsync(CancellationToken.None);
        await using var otherBlob = await other.SealAsync(CancellationToken.None);
        var oneBytes = await BytesOfAsync(oneBlob);
        var otherBytes = await BytesOfAsync(otherBlob);

        var nonces = oneBlob.RecordTable.Select(entry => NonceOf(oneBytes, entry))
            .Concat(otherBlob.RecordTable.Select(entry => NonceOf(otherBytes, entry)))
            .ToList();
        Assert.HasCount(260, nonces.Distinct(StringComparer.Ordinal), "one object's two seals under one key took two nonces");
        Assert.AreEqual(3L, one.NonceDraws);
        Assert.AreEqual(3L, other.NonceDraws);
    }

    [TestMethod]
    public async Task TheNoncesAWriterHolds_AreZeroedWhenItIsDisposed()
    {
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var writer = CreateMetadataWriter(counter: 5);
        foreach (var payload in Payloads(3, 0x50))
        {
            await AppendAsync(writer, payload, deriver);
        }

        var held = writer.NoncesHeld();
        Assert.IsNotNull(held);
        Assert.IsTrue(held.Any(value => value != 0), "61 nonces are left in the block");

        var blob = await writer.SealAsync(CancellationToken.None);
        await blob.DisposeAsync();
        await writer.DisposeAsync();

        Assert.IsTrue(held.All(value => value == 0), "what is left of the block is zeroed with the writer's keys");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private LocalFileSystemObjectStore CreateStore() => new(Path.Combine(_root, "store"));

    private static RepositoryReadAuthority DeriveAuthority()
    {
        using var passphrase = Passphrase.Create("a repository of many nonces");
        var salt = Enumerable.Repeat((byte)0x5E, KekDerivation.SaltLength).ToArray();
        return WriteOnlyDerivation.Derive(passphrase, TinyParameters, salt, KdfValidationMode.OpenRepository);
    }

    private static List<byte[]> Payloads(int count, byte first) =>
        [.. Enumerable.Range(0, count).Select(index => SHA256.HashData([first, .. BitConverter.GetBytes(index)]))];

    private BlobWriter CreateMetadataWriter(ulong counter) => BlobWriter.Create(
        Repo,
        Writer,
        KeyGeneration.Zero,
        BlobClass.Metadata,
        ClassKey,
        counter,
        EncryptionProfile.Aes256GcmV1,
        BlobWriteProfile.LocalDefault,
        SpoolDirectory,
        formatVersion: FormatVersions.UnstatedRecordLengths);

    private BlobWriter CreateDataWriter(RepositoryReadAuthority authority, ulong counter)
    {
        var structureKey = authority.Credential.DeriveMetadataKey(KeyGeneration.Zero);
        try
        {
            return BlobWriter.CreateSealed(
                Repo,
                Writer,
                KeyGeneration.Zero,
                structureKey,
                authority.Credential.SealingPublicKey,
                counter,
                EncryptionProfile.Aes256GcmV1,
                BlobWriteProfile.LocalDefault,
                SpoolDirectory,
                formatVersion: StampTwelve);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }

    private static Func<BlobClass, KeyGeneration, byte[]> StructureKeys(RepositoryWriteCredential credential) =>
        (blobClass, generation) => blobClass == BlobClass.Metadata
            ? credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException("a write-only holder was asked for a data key");

    private static async ValueTask AppendAsync(BlobWriter writer, byte[] payload, ObjectIdDeriver deriver) =>
        await writer.AppendRecordAsync(
            ObjectType.SegmentRecord,
            deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(payload)),
            CompressionProfile.None,
            (ulong)payload.Length,
            payload,
            CancellationToken.None);

    private static string NonceOf(byte[] blob, RecordTableEntry entry) =>
        Convert.ToHexStringLower(blob.AsSpan(
            (int)entry.PhysicalOffset + RecordHeader.Length + RecordFraming.NonceOffset, RecordNonce.AesGcmLength));

    private static async Task AssertReadsAsync(BlobReader reader, List<byte[]> payloads)
    {
        Assert.HasCount(payloads.Count, reader.RecordTable);
        foreach (var (entry, expected) in reader.RecordTable.Zip(payloads))
        {
            var read = await reader.ReadRecordAsync(entry, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
            SequenceAssert.AreEqual(expected, read.Plaintext);
        }
    }

    private static async Task<byte[]> BytesOfAsync(SealedBlob blob)
    {
        await using var content = await blob.OpenContentAsync(CancellationToken.None);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, CancellationToken.None);
        return buffer.ToArray();
    }

    private static async Task<(ObjectKey Key, long Length)> UploadAsync(LocalFileSystemObjectStore store, SealedBlob blob)
    {
        using var keyDeriver = new StoreBlobKeyDeriver(new byte[32]);
        var key = BlobStoreKeys.ForBlob(blob.BlobClass, keyDeriver.Derive(blob.BlobId));
        var put = await store.PutAsync(key, blob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        return (key, blob.Length);
    }
}
