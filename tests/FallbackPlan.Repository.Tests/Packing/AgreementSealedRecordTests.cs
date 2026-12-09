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
/// A format-12 data blob
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md);
/// specification 05 §2.2, §6.2): its container is stamped 12, and its writer
/// makes one key agreement for the records it seals and derives each
/// record's wrapping key from it with the record's object. A reader holding
/// the grant opens a stamp-12 record by that derivation and every other
/// stamp's as before, from the envelope or, read before it, from the share
/// itself. A resumed writer makes a fresh agreement, a writer refuses a
/// second record of one object under one agreement, and a record moves only
/// between containers of its stamp. Establishes FR-WOR-003 and FR-ARCH-012
/// for format 12, and NFR-SEC-003 for the share's zero nonce.
/// </summary>
/// <remarks>
/// Does not establish FR-ARCH-011: a stamp-12 spool's resume is exercised
/// here, but the interruption matrix that requirement rests on is
/// <c>InterruptionTests</c>'.
/// </remarks>
[TestClass]
public sealed class AgreementSealedRecordTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("4142434445464748494a4b4c4d4e4f50"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("e0e1e2e3e4e5e6e7e8e9eaebecedeeef"));

    private static readonly byte[] ContentIdKey = new byte[32];

    private static readonly Argon2Parameters TinyParameters =
        new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private static readonly SpoolPinnedConfiguration Pinned =
        new(1, 65_536, 0, 0, CompressionProfile.None.Value, "none", EncryptionProfile.Aes256GcmV1.Value);

    private const ushort StampTwelve = 12;

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-agreement-tests", Guid.NewGuid().ToString("n"));

    private string SpoolDirectory => Path.Combine(_root, "spool");

    [TestMethod]
    public async Task AStampTwelveDataBlob_SealsEveryRecordUnderOneEphemeralKey_AndEachReadsUnderTheGrant()
    {
        var store = CreateStore();
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var payloads = Payloads(0x40, 3);

        await using var writer = CreateDataWriter(authority, counter: 1, StampTwelve);
        foreach (var payload in payloads)
        {
            await AppendAsync(writer, payload, deriver);
        }

        await using var blob = await writer.SealAsync(CancellationToken.None);
        var bytes = await BytesOfAsync(blob);
        var (key, length) = await UploadAsync(store, blob);

        // The container says which derivation its shares take, and it keeps
        // format 9's 88-byte envelope and format 3's 92-byte data prefix.
        var envelope = BlobEnvelope.Parse(bytes);
        Assert.AreEqual(StampTwelve, envelope.FormatVersion);
        Assert.AreEqual(BlobEnvelope.Length, envelope.EnvelopeLength);
        Assert.AreEqual(92, RecordFraming.PrefixLength(StampTwelve, BlobClass.Data));

        var shares = blob.RecordTable.Select(entry => ShareOf(bytes, entry)).ToList();
        Assert.HasCount(1, shares.Select(share => Convert.ToHexString(share[..32])).Distinct());
        Assert.HasCount(3, shares.Select(share => Convert.ToHexString(share[32..])).Distinct());

        using var readDeriver = new ObjectIdDeriver(ContentIdKey);
        using var grant = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var granted = await BlobReader.OpenAsync(
            store, key, length, Repo, StructureKeys(authority.Credential), readDeriver, CancellationToken.None, grant);
        await AssertReadsAsync(granted, payloads);

        // FR-WOR-003's split, unchanged: the write-only holder opens the
        // record table and every content read says why it cannot happen.
        using var structural = await BlobReader.OpenAsync(
            store, key, length, Repo, StructureKeys(authority.Credential), readDeriver, CancellationToken.None);
        Assert.HasCount(3, structural.RecordTable);
        var refusal = await structural.ReadRecordAsync(structural.RecordTable[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.ContentSealed, refusal.Outcome);
    }

    [TestMethod]
    public async Task AStampNineDataBlob_StillSealsEachRecordUnderAnEphemeralKeyOfItsOwn()
    {
        // Formats 3 to 11 are unchanged: a fresh agreement to every record.
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);

        await using var writer = CreateDataWriter(authority, counter: 2, FormatVersions.UnstatedRecordLengths);
        foreach (var payload in Payloads(0x48, 3))
        {
            await AppendAsync(writer, payload, deriver);
        }

        await using var blob = await writer.SealAsync(CancellationToken.None);
        var bytes = await BytesOfAsync(blob);

        Assert.AreEqual(FormatVersions.UnstatedRecordLengths, BlobEnvelope.Parse(bytes).FormatVersion);
        Assert.HasCount(
            3, blob.RecordTable.Select(entry => Convert.ToHexString(ShareOf(bytes, entry)[..32])).Distinct());
    }

    [TestMethod]
    public async Task AStampTwelveWriter_RefusesASecondRecordOfOneObject_AndWritesNothingForIt()
    {
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var payload = Enumerable.Repeat((byte)0x51, 700).ToArray();

        await using var writer = CreateDataWriter(authority, counter: 3, StampTwelve);
        await AppendAsync(writer, payload, deriver);
        var lengthBefore = writer.CurrentLength;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await AppendAsync(writer, payload, deriver));

        Assert.AreEqual(1, writer.RecordCount);
        Assert.AreEqual(lengthBefore, writer.CurrentLength);

        // The blob is whole without it, and another object still seals.
        var other = Enumerable.Repeat((byte)0x52, 700).ToArray();
        await AppendAsync(writer, other, deriver);
        await using var blob = await writer.SealAsync(CancellationToken.None);
        var store = CreateStore();
        var (key, length) = await UploadAsync(store, blob);

        using var readDeriver = new ObjectIdDeriver(ContentIdKey);
        using var grant = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var reader = await BlobReader.OpenAsync(
            store, key, length, Repo, StructureKeys(authority.Credential), readDeriver, CancellationToken.None, grant);
        await AssertReadsAsync(reader, [payload, other]);
    }

    [TestMethod]
    public async Task AResumedStampTwelveSpool_SealsWhatFollowsUnderAFreshKey_AndEveryRecordOpens()
    {
        // The agreement's secret is never written down, so the records a
        // resumed writer seals take an agreement of their own; those already
        // spooled keep the shares they were sealed with (05 §6.2).
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var before = Payloads(0x60, 2);

        var writer = CreateDataWriter(authority, counter: 4, StampTwelve, Pinned);
        foreach (var payload in before)
        {
            await AppendAsync(writer, payload, deriver);
        }

        await writer.AbandonAsync();
        await writer.DisposeAsync();

        var spoolPath = Directory.GetFiles(SpoolDirectory, "blob-*.spool").Single();
        var spooled = await File.ReadAllBytesAsync(spoolPath, CancellationToken.None);

        Assert.IsInstanceOfType<ResumeResult.Resumed>(Resume(authority, StampTwelve), out var outcome);
        await using var resumed = outcome.Writer;
        Assert.AreEqual(2, resumed.RecordCount);

        var after = Payloads(0x70, 2);
        foreach (var payload in after)
        {
            await AppendAsync(resumed, payload, deriver);
        }

        await using var blob = await resumed.SealAsync(CancellationToken.None);
        var bytes = await BytesOfAsync(blob);
        SequenceAssert.AreEqual(spooled, bytes.AsSpan(0, spooled.Length).ToArray());

        var ephemerals = blob.RecordTable.Select(entry => Convert.ToHexString(ShareOf(bytes, entry)[..32])).ToList();
        Assert.AreEqual(ephemerals[0], ephemerals[1], "the records spooled before keep the agreement they were sealed under");
        Assert.AreEqual(ephemerals[2], ephemerals[3], "the records after share one agreement of their own");
        Assert.AreNotEqual(ephemerals[1], ephemerals[2], "and it is not the one before");

        var store = CreateStore();
        var (key, length) = await UploadAsync(store, blob);
        using var readDeriver = new ObjectIdDeriver(ContentIdKey);
        using var grant = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var reader = await BlobReader.OpenAsync(
            store, key, length, Repo, StructureKeys(authority.Credential), readDeriver, CancellationToken.None, grant);
        await AssertReadsAsync(reader, [.. before, .. after]);
    }

    [TestMethod]
    public async Task AStampTwelveWriter_TakesNothingFromAPoolOfShares()
    {
        // A prepared share is one record's agreement; a format-12 blob makes
        // one for its records, so a pool handed to its writer goes unused.
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        using var shares = new SealingSharePool(authority.Credential.SealingPublicKey, depth: 0);

        await using var writer = CreateDataWriter(authority, counter: 5, StampTwelve, sealingShares: shares);
        foreach (var payload in Payloads(0x78, 2))
        {
            await AppendAsync(writer, payload, deriver);
        }

        Assert.AreEqual(0, shares.Taken);
    }

    [TestMethod]
    public async Task AStampTwelveShare_MovedOntoAnotherRecord_FailsThatRecordAndNoOther()
    {
        var store = CreateStore();
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var payloads = Payloads(0x80, 2);

        ObjectKey key;
        long length;
        byte[] raw;
        await using (var writer = CreateDataWriter(authority, counter: 6, StampTwelve))
        {
            foreach (var payload in payloads)
            {
                await AppendAsync(writer, payload, deriver);
            }

            await using var blob = await writer.SealAsync(CancellationToken.None);
            raw = await BytesOfAsync(blob);
            (key, length) = await UploadAsync(store, blob);

            // The second record's share laid over the first's: the same
            // ephemeral key, sealed for another object.
            var first = (int)blob.RecordTable[0].PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset;
            var second = (int)blob.RecordTable[1].PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset;
            raw.AsSpan(second, SealedRecordKey.SealedLength).CopyTo(raw.AsSpan(first));
        }

        await OverwriteAsync(store, key, raw);

        using var readDeriver = new ObjectIdDeriver(ContentIdKey);
        using var grant = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var reader = await BlobReader.OpenAsync(
            store, key, length, Repo, StructureKeys(authority.Credential), readDeriver, CancellationToken.None, grant);

        var transplanted = await reader.ReadRecordAsync(reader.RecordTable[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.AuthenticationFailed, transplanted.Outcome);
        Assert.Contains("does not open", transplanted.Detail!, StringComparison.Ordinal);

        var untouched = await reader.ReadRecordAsync(reader.RecordTable[1], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, untouched.Outcome);
        SequenceAssert.AreEqual(payloads[1], untouched.Plaintext);
    }

    [TestMethod]
    public async Task AStampTwelveRecord_IsCopiedOnlyIntoAContainerOfItsStamp()
    {
        // The record's associated data names its container's stamp, and its
        // share's derivation follows the stamp too: copied into a stamp-9
        // blob it would open nowhere, and a stamp-9 record would open nowhere
        // in a stamp-12 one.
        var store = CreateStore();
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        var travelling = Enumerable.Repeat((byte)0x91, 820).ToArray();
        var older = Enumerable.Repeat((byte)0x92, 640).ToArray();

        var (twelveEntry, twelveSealed) = await SealOneAsync(authority, deriver, travelling, counter: 10, StampTwelve);
        var (nineEntry, nineSealed) = await SealOneAsync(
            authority, deriver, older, counter: 11, FormatVersions.UnstatedRecordLengths);

        await using (var nine = CreateDataWriter(authority, counter: 12, FormatVersions.UnstatedRecordLengths))
        {
            var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                await nine.AppendSealedRecordAsync(twelveEntry, StampTwelve, twelveSealed, CancellationToken.None));
            Assert.Contains("format 12", refused.Message, StringComparison.Ordinal);
        }

        await using var twelve = CreateDataWriter(authority, counter: 13, StampTwelve);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await twelve.AppendSealedRecordAsync(
                nineEntry, FormatVersions.UnstatedRecordLengths, nineSealed, CancellationToken.None));

        await AppendAsync(twelve, Enumerable.Repeat((byte)0x93, 500).ToArray(), deriver);
        await twelve.AppendSealedRecordAsync(twelveEntry, StampTwelve, twelveSealed, CancellationToken.None);
        await using var blob = await twelve.SealAsync(CancellationToken.None);
        var (key, length) = await UploadAsync(store, blob);

        using var readDeriver = new ObjectIdDeriver(ContentIdKey);
        using var grant = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var reader = await BlobReader.OpenAsync(
            store, key, length, Repo, StructureKeys(authority.Credential), readDeriver, CancellationToken.None, grant);
        var relocated = await reader.ReadRecordAsync(reader.RecordTable[1], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, relocated.Outcome, relocated.Detail);
        SequenceAssert.AreEqual(travelling, relocated.Plaintext);
    }

    [TestMethod]
    public async Task ARecordReadBeforeItsEnvelope_OpensAtStampTwelveAndAtStampNine()
    {
        // A read by span alone guesses the container from the header, and a
        // header that states no length is stamp 9's or stamp 12's. The share
        // says which: one agreement, and the derivation that opens it names
        // the construction, which the record's associated data then checks.
        var store = CreateStore();
        using var authority = DeriveAuthority();
        using var deriver = new ObjectIdDeriver(ContentIdKey);

        foreach (var (stamp, counter) in new[] { (StampTwelve, 20UL), (FormatVersions.UnstatedRecordLengths, 21UL) })
        {
            var payloads = Payloads((byte)(0xA0 + counter), 2);
            await using var writer = CreateDataWriter(authority, counter, stamp);
            foreach (var payload in payloads)
            {
                await AppendAsync(writer, payload, deriver);
            }

            await using var blob = await writer.SealAsync(CancellationToken.None);
            var (key, length) = await UploadAsync(store, blob);

            using var readDeriver = new ObjectIdDeriver(ContentIdKey);
            using var grant = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
            using var assumed = BlobReader.AssumingRelocatableData(
                store, key, length, Repo, readDeriver, blob.BlobId, grant);

            foreach (var (entry, expected) in blob.RecordTable.Zip(payloads))
            {
                var read = await assumed.ReadRecordAsync(
                    new RecordSpan(
                        entry.ObjectId, entry.PhysicalOffset, entry.StoredLength, entry.CompressionProfileValue,
                        entry.EncryptionProfileValue),
                    CancellationToken.None);
                Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, $"stamp {stamp}: {read.Detail}");
                SequenceAssert.AreEqual(expected, read.Plaintext);
            }
        }
    }

    [TestMethod]
    public void AStampTwelveDataBlob_IsNotOneTheSymmetricCreatorMakes()
    {
        // Format 12 changes only the sealed data plane; a container whose
        // records seal no key is never stamped 12.
        Assert.ThrowsExactly<ArgumentException>(() => BlobWriter.Create(
            Repo, Writer, KeyGeneration.Zero, BlobClass.Metadata, new byte[32], 30,
            EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, SpoolDirectory, StampTwelve));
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
        using var passphrase = Passphrase.Create("an agreement-sealed repository");
        var salt = Enumerable.Repeat((byte)0x4D, KekDerivation.SaltLength).ToArray();
        return WriteOnlyDerivation.Derive(passphrase, TinyParameters, salt, KdfValidationMode.OpenRepository);
    }

    private static List<byte[]> Payloads(byte first, int count) =>
        [.. Enumerable.Range(0, count).Select(index => Enumerable.Repeat((byte)(first + index), 600 + index).ToArray())];

    private BlobWriter CreateDataWriter(
        RepositoryReadAuthority authority,
        ulong counter,
        ushort containerVersion,
        SpoolPinnedConfiguration? pinned = null,
        SealingSharePool? sealingShares = null)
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
                pinned: pinned,
                formatVersion: containerVersion,
                sealingShares: sealingShares);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }

    private ResumeResult Resume(RepositoryReadAuthority authority, ushort containerVersion)
    {
        var structureKey = authority.Credential.DeriveMetadataKey(KeyGeneration.Zero);
        try
        {
            return BlobWriter.TryResume(
                SpoolDirectory, Repo, Writer, KeyGeneration.Zero, BlobClass.Data, structureKey,
                EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, Pinned,
                expectedFormatVersion: containerVersion,
                sealingPublicKey: authority.Credential.SealingPublicKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(structureKey);
        }
    }

    private async Task<(RecordTableEntry Entry, byte[] Sealed)> SealOneAsync(
        RepositoryReadAuthority authority, ObjectIdDeriver deriver, byte[] payload, ulong counter, ushort stamp)
    {
        await using var writer = CreateDataWriter(authority, counter, stamp);
        await AppendAsync(writer, payload, deriver);
        await using var blob = await writer.SealAsync(CancellationToken.None);
        var bytes = await BytesOfAsync(blob);
        var entry = blob.RecordTable[0];
        var sealedBytes = bytes.AsSpan(
            (int)entry.PhysicalOffset + RecordHeader.Length,
            RecordFraming.PrefixLength(stamp, BlobClass.Data) + (int)entry.StoredLength + RecordCipher.TagLength).ToArray();
        return (entry, sealedBytes);
    }

    private static Func<BlobClass, KeyGeneration, byte[]> StructureKeys(RepositoryWriteCredential credential) =>
        (blobClass, generation) => blobClass == BlobClass.Metadata
            ? credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException("a write-only holder was asked for a data key");

    private static byte[] ShareOf(byte[] blob, RecordTableEntry entry) =>
        blob.AsSpan(
            (int)entry.PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset,
            SealedRecordKey.SealedLength).ToArray();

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

    private static async ValueTask AppendAsync(BlobWriter writer, byte[] payload, ObjectIdDeriver deriver) =>
        await writer.AppendRecordAsync(
            ObjectType.SegmentRecord,
            deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(payload)),
            CompressionProfile.None,
            (ulong)payload.Length,
            payload,
            CancellationToken.None);
}
