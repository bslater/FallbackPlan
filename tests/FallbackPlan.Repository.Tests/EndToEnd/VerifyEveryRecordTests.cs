using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using EngineStrings = FallbackPlan.Repository.Resources.Strings;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The every-record level establishes what the digest level does and more
/// (specification 05 §8): it reads each blob once, front to back, checks the
/// whole blob against the digest its locator carries, and verifies each
/// record from the bytes as they pass (FR-VER-004). A record sealed to a key
/// the sweep does not hold still has its framing checked against the footer
/// and its bytes counted in the digest, so the write bundle's structural
/// verification covers it (FR-WOR-003).
/// </summary>
/// <remarks>
/// The level read each record on its own and none of the blob around them,
/// and a record it could not open it did not read at all. So a byte changed
/// inside a sealed record, or in the digest its locator carries, passed the
/// level that claims the most, while the digest level found it.
/// </remarks>
[TestClass]
public sealed class VerifyEveryRecordTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xE5, 16).ToArray();

    [TestMethod]
    public async Task AByteChangedInsideASealedRecord_FailsTheBlobAtEveryRecord_AsItDoesAtTheDigest()
    {
        var (store, keys) = await PublishAsync();
        var (key, length) = await FirstAsync(store, "blobs/data/");
        var entry = (await RecordsAsync(store, keys, key, length)).First();

        // The last byte of the record's tag: past its header, inside what
        // only its key could authenticate.
        await FlipAsync(store, key, (long)entry.Entry.PhysicalOffset + entry.Length - 1);

        using var engine = new VerifyEngine(Repo, keys, store);
        Assert.IsTrue((await engine.VerifyBlobAsync(key, length, VerifyLevel.LocatorAndFooter, CancellationToken.None)).Ok,
            "premise: the footer does not see a record's bytes");
        Assert.IsFalse((await engine.VerifyBlobAsync(key, length, VerifyLevel.FooterAndDigest, CancellationToken.None)).Ok,
            "premise: the digest does");

        var records = await engine.VerifyBlobAsync(key, length, VerifyLevel.EveryRecord, CancellationToken.None);

        Assert.IsFalse(records.Ok, "the level that claims the most finds what the digest finds");
        Assert.AreEqual(VerifyLevel.EveryRecord, records.Level);
        Assert.AreEqual(EngineStrings.VerifyEngine_BlobAltered, records.Detail);
        Assert.AreEqual(0, records.RecordsVerified, "premise: a data record is sealed to a key the sweep does not hold");
    }

    [TestMethod]
    public async Task ASealedRecordWhoseHeaderDisagreesWithTheFooter_IsNamedByItsOffset_NotOnlyByTheDigest()
    {
        var (store, keys) = await PublishAsync();
        var (key, length) = await FirstAsync(store, "blobs/data/");
        var all = await RecordsAsync(store, keys, key, length);
        Assert.IsGreaterThan(1, all.Count, "premise: the damaged record has one before it");
        var damaged = all[1].Entry;

        // A byte of the object id the header states, which the footer's
        // entry states too: framing a key-free read can check.
        await FlipAsync(store, key, (long)damaged.PhysicalOffset + 30);

        using var engine = new VerifyEngine(Repo, keys, store);
        var records = await engine.VerifyBlobAsync(key, length, VerifyLevel.EveryRecord, CancellationToken.None);

        Assert.IsFalse(records.Ok);
        Assert.IsNotNull(records.Detail);
        Assert.Contains(
            damaged.PhysicalOffset.ToString(CultureInfo.InvariantCulture), records.Detail, StringComparison.Ordinal);
        Assert.Contains(nameof(RecordReadOutcome.FormatViolation), records.Detail, StringComparison.Ordinal);
        Assert.AreEqual(1, records.RecordsSealed, "the record before it was counted sealed, and the sweep stopped at this one");
    }

    [TestMethod]
    [DataRow("blobs/data/", DisplayName = "a data blob, whose records are sealed")]
    [DataRow("blobs/meta/", DisplayName = "a metadata blob, whose records open")]
    public async Task ALocatorWhoseDigestChanged_FailsTheBlobAtEveryRecord(string prefix)
    {
        var (store, keys) = await PublishAsync();
        var (key, length) = await FirstAsync(store, prefix);

        // The locator's last byte is the digest prefix's; its footer offset
        // is the eight before it.
        await FlipAsync(store, key, length - 1);

        using var engine = new VerifyEngine(Repo, keys, store);
        Assert.IsTrue((await engine.VerifyBlobAsync(key, length, VerifyLevel.LocatorAndFooter, CancellationToken.None)).Ok,
            "premise: opening the blob does not read the digest");

        var records = await engine.VerifyBlobAsync(key, length, VerifyLevel.EveryRecord, CancellationToken.None);

        Assert.IsFalse(records.Ok);
        Assert.AreEqual(EngineStrings.VerifyEngine_BlobAltered, records.Detail);
    }

    [TestMethod]
    public async Task ADamagedRecordThatWouldOpen_IsNamedByItsOffset_BeforeTheDigestIsJudged()
    {
        var (store, keys) = await PublishAsync();
        var (key, length) = await FirstAsync(store, "blobs/meta/");
        var entry = (await RecordsAsync(store, keys, key, length))[0];
        await FlipAsync(store, key, (long)entry.Entry.PhysicalOffset + entry.Length - 1);

        using var engine = new VerifyEngine(Repo, keys, store);
        var records = await engine.VerifyBlobAsync(key, length, VerifyLevel.EveryRecord, CancellationToken.None);

        Assert.IsFalse(records.Ok);
        Assert.IsNotNull(records.Detail);
        Assert.Contains(nameof(RecordReadOutcome.AuthenticationFailed), records.Detail, StringComparison.Ordinal);
        Assert.Contains(
            entry.Entry.PhysicalOffset.ToString(CultureInfo.InvariantCulture), records.Detail, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task TheDigestAndEveryRecordLevels_ReadEachBlobOnce_AfterOpeningIt_AndSayWhatTheySaid()
    {
        var (store, keys) = await PublishAsync();
        var blobs = new List<(ObjectKey Key, long Length, int Records)>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
        {
            blobs.Add((entry.Key, entry.Length, (await RecordsAsync(store, keys, entry.Key, entry.Length)).Count));
        }

        Assert.IsTrue(blobs.Any(blob => blob.Key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal) && blob.Records > 1),
            "premise: a blob whose records open, more than one of them");
        Assert.IsTrue(blobs.Any(blob => blob.Key.Value.StartsWith("blobs/data/", StringComparison.Ordinal)),
            "premise: a blob whose records are sealed");

        foreach (var (key, length, count) in blobs)
        {
            var opened = await ReadsAsync(store, keys, key, length, VerifyLevel.LocatorAndFooter);
            var digest = await ReadsAsync(store, keys, key, length, VerifyLevel.FooterAndDigest);
            var records = await ReadsAsync(store, keys, key, length, VerifyLevel.EveryRecord);

            Assert.IsTrue(opened.Result.Ok && digest.Result.Ok && records.Result.Ok, key.Value);
            Assert.AreEqual(opened.Reads + 1, digest.Reads, $"{key.Value}: the digest level reads the blob once after opening it");
            Assert.AreEqual(opened.Reads + 1, records.Reads, $"{key.Value}: so does the every-record level, whatever its records");
            Assert.AreEqual(count, records.Result.RecordsVerified + records.Result.RecordsSealed,
                $"{key.Value}: every record is answered, verified or sealed");
        }
    }

    [TestMethod]
    [DataRow(VerifyLevel.FooterAndDigest)]
    [DataRow(VerifyLevel.EveryRecord)]
    public async Task ABlobGoneOnceItWasOpened_FailsNamingWhatTheStoreAnswered(VerifyLevel level)
    {
        var (store, keys) = await PublishAsync();
        var (key, length) = await FirstAsync(store, "blobs/data/");

        using var engine = new VerifyEngine(Repo, keys, new GoneOnceOpened(store, key, length));
        var result = await engine.VerifyBlobAsync(key, length, level, CancellationToken.None);

        Assert.IsFalse(result.Ok, "a blob the sweep could not read whole is not verified");
        Assert.AreEqual(level, result.Level);
        Assert.AreEqual(EngineStrings.FormatVerifyEngine_BlobNotReadWhole(OpenReadOutcome.NotFound), result.Detail);
    }

    private static async Task<(BlobVerifyResult Result, int Reads)> ReadsAsync(
        IObjectStore store, RepositoryKeySet keys, ObjectKey key, long length, VerifyLevel level)
    {
        var counting = new FallbackPlan.TestSupport.CountingObjectStore(store);
        using var engine = new VerifyEngine(Repo, keys, counting);
        var result = await engine.VerifyBlobAsync(key, length, level, CancellationToken.None);
        return (result, counting.ReadKeys.Count(read => read == key.Value));
    }

    private static async Task<List<(RecordTableEntry Entry, long Length)>> RecordsAsync(
        IObjectStore store, RepositoryKeySet keys, ObjectKey key, long length)
    {
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        using var reader = await BlobReader.OpenAsync(
            store, key, length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
        return [.. reader.RecordTable.OrderBy(entry => entry.PhysicalOffset).Select(entry => (entry, reader.RecordLength(entry)))];
    }

    private static async Task<(ObjectKey Key, long Length)> FirstAsync(IObjectStore store, string prefix)
    {
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            return (entry.Key, entry.Length);
        }

        throw new AssertFailedException($"premise: the publish wrote a blob under {prefix}");
    }

    private static async Task FlipAsync(IObjectStore store, ObjectKey key, long offset)
    {
        byte[] bytes;
        using (var read = await store.OpenReadAsync(key, range: null, CancellationToken.None))
        {
            Assert.AreEqual(OpenReadOutcome.Found, read.Outcome);
            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer, CancellationToken.None);
            bytes = buffer.ToArray();
        }

        bytes[offset] ^= 0x5A;
        await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
        await store.PutAsync(key, _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)), PutConditions.IfNotExists, CancellationToken.None);
    }

    /// <summary>
    /// Serves a blob's range reads, so it opens, and answers that it holds
    /// nothing to a read of the whole of it, as a store does once the blob
    /// is collected between the two.
    /// </summary>
    private sealed class GoneOnceOpened(IObjectStore inner, ObjectKey gone, long length) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            key == gone && range is { Offset: 0 } whole && whole.Length == length
                ? ValueTask.FromResult(OpenReadResult.NotFound)
                : inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    private async Task<(IObjectStore Store, RepositoryKeySet Keys)> PublishAsync()
    {
        var store = CreateStore();
        var keys = CreateKeys();
        var source = new FakeFileSystemSource();
        var random = new Random(23);
        for (var i = 0; i < 3; i++)
        {
            var content = new byte[512 * 1024];
            random.NextBytes(content);
            source.AddFile($"data/f{i:D2}.bin", content);
        }

        using var credential = CreateCredential();
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = SnapshotId,
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "verify-every-record-tests/1.0",
                },
                CancellationToken.None);
        return (store, keys);
    }
}
