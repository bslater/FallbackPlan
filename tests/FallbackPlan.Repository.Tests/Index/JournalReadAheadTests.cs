using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// A read of the journal asks for several records at once and reads them as
/// one at a time does (ADR-0241; NFR-PERF-001, FR-GC-003). Every retention
/// pass, deletion, check and catalogue rebuild reads every record, and
/// through an object store each is a round trip of its own.
/// </summary>
/// <remarks>
/// How many are read at once is counted by the most reads a store with a
/// round trip holds together, which is the same on a loaded machine. What a
/// collector learns from the journal is the records in listing order, the
/// count of those that would not open and the findings about them, so each
/// is compared whole with a read one wide, on a journal holding a record
/// that is not one and a record that fails authentication.
/// </remarks>
[TestClass]
public sealed class JournalReadAheadTests : IDisposable
{
    private const int Records = 20;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-journal-read-ahead", Guid.NewGuid().ToString("n"));

    private readonly RepositoryWriteCredential _credential = TestAuthority.Shared.Credential.Clone();

    [TestMethod]
    public async Task AJournalRead_HoldsEightReadsAtOnce_ThroughAStoreWithARoundTrip_AndOneWideOne()
    {
        var store = await PublishAsync();

        // The read starts a record's fetch as it lists the key, so the eight
        // it starts are all held long before the first is let go.
        var one = new LatentObjectStore(store, TimeSpan.FromMilliseconds(5));
        using (var reader = new JournalReader(one, Repo, _credential) { RecordsInFlight = 1 })
        {
            Assert.HasCount(Records, (await reader.LoadAsync(0, CancellationToken.None)).Records);
        }

        var eight = new LatentObjectStore(store, TimeSpan.FromMilliseconds(200));
        using (var reader = new JournalReader(eight, Repo, _credential))
        {
            Assert.HasCount(Records, (await reader.LoadAsync(0, CancellationToken.None)).Records);
        }

        Assert.AreEqual(1, one.PeakReadsHeld, "a read one wide fetches one record at a time");
        Assert.AreEqual(8, eight.PeakReadsHeld, "a read fetches eight records at once unless told otherwise");
    }

    [TestMethod]
    public async Task ARecordFetchedLast_IsStillReadInItsPlace_AndTheReadIsWhatOneWideReads()
    {
        var store = await PublishAsync();
        var keys = await KeysAsync(store);
        await File.WriteAllBytesAsync(PathOf(keys[2]), [.. "not a record"u8]);
        var tampered = await File.ReadAllBytesAsync(PathOf(keys[9]));
        tampered[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(PathOf(keys[9]), tampered);

        (IReadOnlyList<JournalRecord> Records, int Unparseable, IReadOnlyList<DamageFinding> Findings) expected;
        using (var reader = new JournalReader(store, Repo, _credential) { RecordsInFlight = 1 })
        {
            expected = await reader.LoadAsync(0, CancellationToken.None);
        }

        var holding = new FirstReadHeldStore(store, keys[0], keys[7]);
        (IReadOnlyList<JournalRecord> Records, int Unparseable, IReadOnlyList<DamageFinding> Findings) read;
        using (var reader = new JournalReader(holding, Repo, _credential))
        {
            read = await reader.LoadAsync(0, CancellationToken.None);
        }

        Assert.IsTrue(holding.LaterAskedWhileHeld, "the eighth record was asked for while the first was held");
        Assert.HasCount(Records - 2, expected.Records);
        CollectionAssert.AreEqual(
            expected.Records.Select(record => record.Sequence).ToArray(),
            read.Records.Select(record => record.Sequence).ToArray(),
            "the records in listing order, the first one fetched last among them");
        Assert.AreEqual(2, read.Unparseable);
        CollectionAssert.AreEqual(
            expected.Findings.Select(finding => finding.Detail).ToArray(),
            read.Findings.Select(finding => finding.Detail).ToArray());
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

    private async Task<LocalFileSystemObjectStore> PublishAsync()
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        var sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));
        using var journal = new JournalPublisher(store, Repo, Writer, _credential, sequence);
        for (var record = 0; record < Records; record++)
        {
            await journal.PublishAsync(
                JournalRecordKind.Audit,
                new JournalPayload.Audit(AuditAction.GcPass, "test", (ulong)record),
                1000,
                0,
                CancellationToken.None);
        }

        return store;
    }

    private static async Task<IReadOnlyList<string>> KeysAsync(LocalFileSystemObjectStore store)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("journal/"), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        Assert.HasCount(Records, keys);
        return keys;
    }

    private string PathOf(string key) => Path.Combine(_root, "store", key);

    /// <summary>
    /// Holds the read of one key until a later key's read is asked for, or
    /// two seconds have passed, so a later record's fetch comes back first
    /// wherever several are in flight.
    /// </summary>
    private sealed class FirstReadHeldStore(IObjectStore inner, string held, string later) : IObjectStore
    {
        private readonly TaskCompletionSource _laterAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _holding;

        public bool LaterAskedWhileHeld { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (key.Value == later)
            {
                LaterAskedWhileHeld = _holding;
                _laterAsked.TrySetResult();
            }

            if (key.Value == held)
            {
                _holding = true;
                await Task.WhenAny(_laterAsked.Task, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
                _holding = false;
            }

            return await inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
