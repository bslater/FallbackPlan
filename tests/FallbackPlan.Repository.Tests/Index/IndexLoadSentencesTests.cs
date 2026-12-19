using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// Why a load of the index passes over an object, or reports a gap, is one
/// whole sentence for each reason (NFR-UX-002, ADR-0031 Amendment 49).
/// </summary>
/// <remarks>
/// Each was a literal of the index project's: a damage finding a check
/// reports, naming the object's key. Each is now a resource of that project's
/// own, with its numbers written invariantly. What a load excludes, and why
/// that is safe, is held by <see cref="IndexPlaneTests"/>; an object gone
/// between its listing and its read is read whole by
/// <see cref="RetiredDeltaLoadTests"/>.
/// </remarks>
[TestClass]
public sealed class IndexLoadSentencesTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-index-load-sentences", Guid.NewGuid().ToString("n"));

    private readonly RepositoryWriteCredential _credential = TestAuthority.Shared.Credential.Clone();

    [TestMethod]
    public async Task AnObjectThatIsNoRecord_SaysWhyItWouldNotParse()
    {
        var (key, path) = await PublishOneAsync();
        byte[] garbage = [.. "not a record"u8];
        await File.WriteAllBytesAsync(path, garbage);
        var why = Assert.ThrowsExactly<RecordFormatException>(() => StandaloneRecordFraming.Parse(garbage)).Message;

        Assert.AreEqual($"Index object '{key}': {why}", await OnlyFindingAsync());
    }

    [TestMethod]
    public async Task ADeltaThatWillNotDecode_SaysWhy()
    {
        var (key, path) = await PublishOneAsync();
        var (record, _) = await OpenAsync(path);
        byte[] garbage = [.. "not a delta"u8];
        using var deriver = new ObjectIdDeriver(_credential.ContentIdKey.ToArray());
        var id = deriver.Derive(ObjectType.IndexDelta, ContentHasher.Hash(garbage));
        await File.WriteAllBytesAsync(path, Reseal(record, ObjectType.IndexDelta, id, garbage));
        var why = Assert.ThrowsExactly<IndexFormatException>(() => IndexDeltaCodec.Decode(garbage)).Message;

        Assert.AreEqual($"Delta '{key}': {why}", await OnlyFindingAsync());
    }

    [TestMethod]
    public async Task AnObjectOfAnotherType_NamesBothTypes()
    {
        var (key, path) = await PublishOneAsync();
        var (record, plaintext) = await OpenAsync(path);
        using var deriver = new ObjectIdDeriver(_credential.ContentIdKey.ToArray());
        var id = deriver.Derive(ObjectType.IndexCheckpoint, ContentHasher.Hash(plaintext));
        await File.WriteAllBytesAsync(path, Reseal(record, ObjectType.IndexCheckpoint, id, plaintext));

        Assert.AreEqual($"Index object '{key}' carries object type IndexCheckpoint, not IndexDelta.", await OnlyFindingAsync());
    }

    [TestMethod]
    public async Task AnObjectThatFailsAuthentication_SaysSo()
    {
        var (key, path) = await PublishOneAsync();
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes);

        Assert.AreEqual($"Index object '{key}' failed authentication (specification 04 §7).", await OnlyFindingAsync());
    }

    [TestMethod]
    public async Task AnObjectWhoseContentIsNotItsIdentifier_SaysSo()
    {
        var (key, path) = await PublishOneAsync();
        var (record, plaintext) = await OpenAsync(path);
        using var deriver = new ObjectIdDeriver(_credential.ContentIdKey.ToArray());
        var another = deriver.Derive(ObjectType.IndexDelta, ContentHasher.Hash([.. plaintext, 0x00]));
        await File.WriteAllBytesAsync(path, Reseal(record, ObjectType.IndexDelta, another, plaintext));

        Assert.AreEqual(
            $"Index object '{key}' decrypted but its content does not match its identifier (04 §6 step 7).",
            await OnlyFindingAsync());
    }

    [TestMethod]
    public async Task AnObjectSignedAtAGenerationPastTheKeySpace_NamesTheGeneration()
    {
        var (key, path) = await PublishOneAsync();
        await ForgeAsync(path, delta => delta with { Generation = (ulong)uint.MaxValue + 1 });

        Assert.AreEqual(
            $"Index object '{key}' declares generation 4294967296, beyond the u32 key space.",
            await OnlyFindingAsync());
    }

    [TestMethod]
    public async Task AnObjectWhoseSignatureFails_NamesTheGeneration()
    {
        var (key, path) = await PublishOneAsync();
        await ForgeAsync(path, delta => delta with { Entries = [Entry(9)] });

        Assert.AreEqual($"Index object '{key}' failed signature verification for generation 0.", await OnlyFindingAsync());
    }

    [TestMethod]
    public async Task AGapPastItsPatience_NamesTheWriterTheSequenceAndTheAge()
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        var sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));
        using (var publisher = new IndexPublisher(store, Repo, Writer, _credential, sequence))
        {
            await publisher.PublishDeltaAsync(0, [], [Entry(1)], CancellationToken.None);
            sequence.AllocateNext();
            await publisher.PublishDeltaAsync(0, [], [Entry(2)], CancellationToken.None);
        }

        using var loader = new IndexLoader(store, Repo, _credential);
        var state = await loader.LoadAsync(currentGeneration: 5, gapPatienceGenerations: 2, null, null, CancellationToken.None);

        Assert.AreEqual(
            $"Writer {Writer} sequence 2 is unaccounted for after 5 generations — neither delta, void, nor accounting "
            + "object (specification 07 §4).",
            Assert.ContainsSingle(state.Findings).Detail);
    }

    public void Dispose()
    {
        _credential.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    private static IndexEntry Entry(byte seed) => new(
        ObjectId.FromBytes([.. Enumerable.Repeat(seed, 32)]),
        BlobId.FromBytes([.. Enumerable.Repeat((byte)1, 16)]),
        PhysicalOffset: 88,
        StoredLength: 4096,
        CompressionProfileValue: 0x0001,
        EncryptionProfileValue: 0x0001,
        IndexEntryType.Insertion);

    /// <summary>Publishes one delta, and says its key and the file that holds it.</summary>
    private async Task<(string Key, string Path)> PublishOneAsync()
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        var sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));
        using var publisher = new IndexPublisher(store, Repo, Writer, _credential, sequence);
        var deltaId = await publisher.PublishDeltaAsync(0, [], [Entry(1)], CancellationToken.None);

        var path = Directory.EnumerateFiles(Path.Combine(_root, "store", "index"), "*", SearchOption.AllDirectories).Single();
        return (MetadataStoreKeys.IndexDelta(0, deltaId).Value, path);
    }

    private async Task<(StandaloneRecord Record, byte[] Plaintext)> OpenAsync(string path)
    {
        var record = StandaloneRecordFraming.Parse(await File.ReadAllBytesAsync(path));
        Assert.IsTrue(StandaloneRecordCipher.TryOpen(record, Repo, _credential.DeriveMetadataKey(KeyGeneration.Zero), out var plaintext));
        return (record, plaintext);
    }

    private byte[] Reseal(StandaloneRecord record, ObjectType type, ObjectId id, byte[] plaintext) =>
        StandaloneRecordCipher.Seal(
            Repo, _credential.DeriveMetadataKey(KeyGeneration.Zero), KeyGeneration.Zero, Writer, record.Counter, type, id, plaintext);

    /// <summary>Re-seals the delta at <paramref name="path"/> changed, under the signature it had.</summary>
    private async Task ForgeAsync(string path, Func<IndexDelta, IndexDelta> change)
    {
        var (record, plaintext) = await OpenAsync(path);
        var decoded = IndexDeltaCodec.Decode(plaintext);
        var forged = IndexDeltaCodec.Encode(change(decoded.Delta), decoded.Signature.Span);
        using var deriver = new ObjectIdDeriver(_credential.ContentIdKey.ToArray());
        var id = deriver.Derive(ObjectType.IndexDelta, ContentHasher.Hash(forged));
        await File.WriteAllBytesAsync(path, Reseal(record, ObjectType.IndexDelta, id, forged));
    }

    private async Task<string> OnlyFindingAsync()
    {
        using var loader = new IndexLoader(new LocalFileSystemObjectStore(Path.Combine(_root, "store")), Repo, _credential);
        var state = await loader.LoadAsync(0, 2, (_, _) => ValueTask.FromResult(true), null, CancellationToken.None);
        return Assert.ContainsSingle(state.Findings).Detail;
    }
}
