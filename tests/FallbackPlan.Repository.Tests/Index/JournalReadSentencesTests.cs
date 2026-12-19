using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// Why a read of the journal counts a record as live without reading it is
/// one whole sentence for each reason (NFR-UX-002, ADR-0031 Amendment 50).
/// </summary>
/// <remarks>
/// Each was a literal of the index project's: a damage finding a check
/// reports, naming the record's key. Each is now a resource of that project's
/// own, with the generation written invariantly. That a collector treats such
/// a record as live is held by <see cref="JournalTests"/>.
/// </remarks>
[TestClass]
public sealed class JournalReadSentencesTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-journal-read-sentences", Guid.NewGuid().ToString("n"));

    private readonly RepositoryWriteCredential _credential = TestAuthority.Shared.Credential.Clone();

    [TestMethod]
    public async Task ARecordThatIsNoRecord_SaysWhyItWouldNotParse()
    {
        var (key, path) = await PublishOneAsync(signingGeneration: 0);
        byte[] garbage = [.. "not a record"u8];
        await File.WriteAllBytesAsync(path, garbage);
        var why = Assert.ThrowsExactly<RecordFormatException>(() => StandaloneRecordFraming.Parse(garbage)).Message;

        Assert.AreEqual($"Journal record '{key}' could not be parsed and is treated as live: {why}", await OnlyFindingAsync(0));
    }

    [TestMethod]
    public async Task ARecordThatFailsAuthentication_SaysCollectorsTreatItAsLive()
    {
        var (key, path) = await PublishOneAsync(signingGeneration: 0);
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes);

        Assert.AreEqual(
            $"Journal record '{key}' failed authentication — treated as a live intent by collectors (08 §8).",
            await OnlyFindingAsync(0));
    }

    [TestMethod]
    public async Task ARecordWhoseContentIsNotItsIdentifier_SaysSo()
    {
        var (key, path) = await PublishOneAsync(signingGeneration: 0);
        var record = StandaloneRecordFraming.Parse(await File.ReadAllBytesAsync(path));
        var metadataKey = _credential.DeriveMetadataKey(KeyGeneration.Zero);
        Assert.IsTrue(StandaloneRecordCipher.TryOpen(record, Repo, metadataKey, out var plaintext));
        using var deriver = new ObjectIdDeriver(_credential.ContentIdKey.ToArray());
        var another = deriver.Derive(ObjectType.JournalRecord, ContentHasher.Hash([.. plaintext, 0x00]));
        await File.WriteAllBytesAsync(
            path,
            StandaloneRecordCipher.Seal(Repo, metadataKey, KeyGeneration.Zero, Writer, record.Counter, ObjectType.JournalRecord, another, plaintext));

        Assert.AreEqual($"Journal record '{key}' fails content verification (04 §6 step 7).", await OnlyFindingAsync(0));
    }

    [TestMethod]
    public async Task ARecordSignedPastTheGenerationsRead_NamesTheLastOneTried()
    {
        var (key, _) = await PublishOneAsync(signingGeneration: 2);

        Assert.AreEqual(
            $"Journal record '{key}' failed signature verification at every generation ≤ 1.",
            await OnlyFindingAsync(maxGeneration: 1));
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

    /// <summary>Publishes one audit record, and says its key and the file that holds it.</summary>
    private async Task<(string Key, string Path)> PublishOneAsync(uint signingGeneration)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        var sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));
        using var journal = new JournalPublisher(store, Repo, Writer, _credential, sequence);
        var published = await journal.PublishAsync(
            JournalRecordKind.Audit, new JournalPayload.Audit(AuditAction.GcPass, "test", 1), 1000, signingGeneration, CancellationToken.None);

        var path = Directory.EnumerateFiles(Path.Combine(_root, "store", "journal"), "*", SearchOption.AllDirectories).Single();
        return (MetadataStoreKeys.Journal(Writer, published).Value, path);
    }

    private async Task<string> OnlyFindingAsync(uint maxGeneration)
    {
        using var reader = new JournalReader(new LocalFileSystemObjectStore(Path.Combine(_root, "store")), Repo, _credential);
        var loaded = await reader.LoadAsync(maxGeneration, CancellationToken.None);
        Assert.AreEqual(1, loaded.Unparseable);
        return Assert.ContainsSingle(loaded.Findings).Detail;
    }
}
