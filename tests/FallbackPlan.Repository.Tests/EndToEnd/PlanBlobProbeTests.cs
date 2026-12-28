using System.Collections.Concurrent;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore plan asks for each blob it probes once, under the key of the
/// class its record is kept in, so it names what is missing (FR-RST-003)
/// without asking any copy for a key the blob is not under, and asks another
/// copy only for what its own store does not hold (FR-RST-007).
/// </summary>
/// <remarks>
/// <para>
/// A blob's class follows from the record the plan wants of it: a manifest,
/// a folder's tree and a large file's reference run are kept in metadata
/// blobs, a segment in a data blob (specification 05 §2). The plan asked for
/// every blob under its metadata key first. A segment's blob cost a round
/// trip that could not find it, and through a plan reading around its store,
/// one at every other copy, each dialled for it, before the data key was
/// asked.
/// </para>
/// <para>
/// The class is a first guess, never a rule: a blob that is not under the
/// key its class names is still asked for under the other, as before.
/// </para>
/// </remarks>
[TestClass]
public sealed class PlanBlobProbeTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xB2, 16).ToArray();

    [TestMethod]
    public async Task APlan_AsksForEachBlobOnce_UnderTheKeyOfTheClassItsRecordIsKeptIn()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            var asking = new AskingStore(store);
            var resolved = await RestoreBlobSet.ResolveAsync(catalogue, plan, asking, Repo, keys, CancellationToken.None);

            var asked = asking.Asked.ToList();
            Assert.IsTrue(asked.Any(ask => ask.Key.StartsWith("blobs/data/", StringComparison.Ordinal)), "premise: a data blob is probed");
            Assert.IsTrue(asked.Any(ask => ask.Key.StartsWith("blobs/meta/", StringComparison.Ordinal)), "premise: a metadata blob is probed");
            Assert.IsEmpty(resolved.Missing);
            CollectionAssert.AreEqual(
                Array.Empty<string>(),
                asked.Where(ask => !ask.Found).Select(ask => ask.Key).ToArray(),
                "no blob is asked for under a key it is not kept under");
            CollectionAssert.AreEqual(
                Array.Empty<string>(),
                asked.GroupBy(ask => ask.Key).Where(group => group.Count() > 1).Select(group => group.Key).ToArray(),
                "no blob is asked for twice");
        }
    }

    [TestMethod]
    public async Task APlan_ReadingAroundAStoreThatHoldsEveryBlob_OpensNoOtherCopy()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            var spare = CreateStore();
            var opened = 0;
            var resolved = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, store,
                [new CopySource("destination 'spare'", _ =>
                {
                    Interlocked.Increment(ref opened);
                    return ValueTask.FromResult<IObjectStore?>(spare);
                })],
                Repo, keys, CancellationToken.None);

            Assert.IsEmpty(resolved.Missing);
            Assert.IsEmpty(resolved.ReadFrom, "the store served everything");
            Assert.AreEqual(0, opened, "a copy is opened only for a blob the store does not hold");
        }
    }

    [TestMethod]
    public async Task ASegmentsBlobKeptUnderTheMetadataKey_IsStillFound()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            var moved = 0;
            var dataBlobs = new List<ObjectKey>();
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/data/"), ListOptions.Default, CancellationToken.None))
            {
                dataBlobs.Add(entry.Key);
            }

            foreach (var key in dataBlobs)
            {
                byte[] bytes;
                using (var read = await store.OpenReadAsync(key, range: null, CancellationToken.None))
                {
                    Assert.AreEqual(OpenReadOutcome.Found, read.Outcome);
                    using var buffer = new MemoryStream();
                    await read.Content!.CopyToAsync(buffer, CancellationToken.None);
                    bytes = buffer.ToArray();
                }

                var metadataKey = ObjectKey.Parse("blobs/meta/" + key.Value["blobs/data/".Length..]);
                await store.PutAsync(
                    metadataKey, _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)), PutConditions.IfNotExists,
                    CancellationToken.None);
                await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
                moved++;
            }

            var resolved = await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None);

            Assert.IsGreaterThan(0, moved, "premise: the files' segments are in data blobs");
            Assert.IsEmpty(resolved.Missing, "a blob not under the key its class names is asked for under the other");
            Assert.IsEmpty(resolved.Archived);
        }
    }

    private static FakeFileSystemSource Files(int count)
    {
        var source = new FakeFileSystemSource();
        for (var i = 0; i < count; i++)
        {
            source.AddFile($"docs/f{i:D3}.txt", System.Text.Encoding.UTF8.GetBytes($"file {i} " + new string('y', 300 + i)));
        }

        return source;
    }

    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, IObjectStore Store, RepositoryKeySet Keys)> PublishAsync(
        FakeFileSystemSource source)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "probe.db"), Repo);
        using var credential = CreateCredential();
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue)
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
                    ClientVersion = "plan-blob-probe-tests/1.0",
                },
                CancellationToken.None);
        var plan = RestorePlanner.Plan(catalogue, SnapshotId, string.Empty, RestoreTargetProfile.ForLocalPlatform());
        return (plan, catalogue, store, keys);
    }

    /// <summary>Writes down every key a plan asks the length of, and whether the store held it.</summary>
    private sealed class AskingStore(IObjectStore inner) : IObjectStore
    {
        public ConcurrentQueue<(string Key, bool Found)> Asked { get; } = new();

        public StoreCapabilities Capabilities => inner.Capabilities;

        public async ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
        {
            var answer = await inner.GetMetadataAsync(key, cancellationToken);
            Asked.Enqueue((key.Value, answer.Found));
            return answer;
        }

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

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
