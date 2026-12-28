using System.Collections.Concurrent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Recovery;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The recovery tool opens several blobs through their footers at once and
/// reads several snapshots at once, as a full load does (ADR-0242 Amendment 1;
/// NFR-PERF-001), and admits each blob in the order the store lists it, so a
/// restore reads every record from the blob a load one at a time reads it
/// from and names the same blobs skipped in the same order (NFR-REL-004).
/// </summary>
/// <remarks>
/// The tool is what a person runs on a clean machine, against an archive on
/// a disk or on a share the machine mounts, and it loads every blob before it
/// restores a byte. It kept a load of its own apart from the reader's, so it
/// opened one blob, and read one snapshot, at a time after the reader stopped.
/// The round trip these tests put in front of the archive is the share's.
/// </remarks>
[TestClass]
public sealed class RecoveryReadAheadTests : IDisposable
{
    private const string PassphraseText = "recovery-read-ahead-passphrase!!";
    private const int Snapshots = 10;

    private static readonly CapturePolicy SmallBlobs = CapturePolicy.Default with
    {
        DedupTrustDomain = DedupTrustDomain.Device,
        SegmentSize = SegmentSize.Create(64 * 1024),
        BlobWriteProfile = BlobWriteProfile.LocalDefault with
        {
            TargetSizeBytes = 256 * 1024,
            MaximumSizeBytes = 512 * 1024,
        },
    };

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-recovery-read-ahead", Guid.NewGuid().ToString("n"));

    private readonly byte[] _big = new byte[3 * 1024 * 1024];

    private string _storeRoot = "";

    public RecoveryReadAheadTests()
    {
        Directory.CreateDirectory(_root);
        new Random(20261227).NextBytes(_big);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A scratch directory that will not delete is not a test failure.
        }
    }

    [TestMethod]
    public async Task LoadingBlobs_HoldsEightFootersInFlight_ThroughAStoreWithARoundTrip()
    {
        var store = await PublishAsync();
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));

        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(open, latent, CancellationToken.None);
        var (blobs, notes) = await session.LoadBlobsAsync(CancellationToken.None);

        Assert.IsGreaterThan(8, blobs, "the scenario needs more blobs than a batch");
        Assert.IsEmpty(notes);
        Assert.AreEqual(16, latent.PeakReadsHeld, "eight opens at once, each holding its footer and envelope");
    }

    [TestMethod]
    public async Task ListingSnapshots_ReadsEightInFlight_AndListsEveryOne()
    {
        var store = await PublishAsync();
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));

        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(open, latent, CancellationToken.None);
        var snapshots = await session.ListSnapshotsAsync(CancellationToken.None);

        Assert.HasCount(Snapshots, snapshots);
        Assert.IsTrue(snapshots.All(snapshot => snapshot.SignatureVerified));
        Assert.AreEqual(8, latent.PeakReadsHeld);
    }

    [TestMethod]
    public async Task ARestore_ReadsARecordTwoBlobsHold_FromTheOneListedFirst_ThoughItsOpenCameBackLast()
    {
        var store = await PublishAsync();
        var dataKeys = await KeysAsync(store, "blobs/data/");

        // A blob the restore reads, listed close enough to the first that
        // both are in flight at once.
        var unchanged = await RestoreFirstAsync(store, "unchanged");
        var original = dataKeys.Take(7).First(key => unchanged.Read.Contains(key));
        var copy = EarlierKey(dataKeys[0]);
        File.Copy(Path.Combine(_storeRoot, original.Value), Path.Combine(_storeRoot, copy.Value));

        var held = new HeldUntilAskedStore(store, held: copy, later: original);
        var restored = await RestoreFirstAsync(held, "restored");

        Assert.IsTrue(held.LaterAskedWhileHeld, "the original was opened while the copy's reads were held");
        Assert.Contains(copy, restored.Read);
        Assert.DoesNotContain(original, restored.Read);
    }

    [TestMethod]
    public async Task BlobsThatWillNotOpen_AreNotedInListingOrder_AndTheRestLoad()
    {
        var store = await PublishAsync();
        var all = await KeysAsync(store, "blobs/");
        var dataKeys = await KeysAsync(store, "blobs/data/");
        File.WriteAllBytes(Path.Combine(_storeRoot, dataKeys[2].Value), [1, 2, 3]);
        var truncated = Path.Combine(_storeRoot, dataKeys[6].Value);
        var bytes = File.ReadAllBytes(truncated);
        File.WriteAllBytes(truncated, bytes[..^7]);

        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(
            open, new HeldUntilAskedStore(store, held: dataKeys[0], later: dataKeys[7]), CancellationToken.None);
        var (blobs, notes) = await session.LoadBlobsAsync(CancellationToken.None);

        Assert.AreEqual(all.Count - 2, blobs);
        Assert.IsTrue(notes.All(note => note.Kind == RecoveryNoteKind.BlobSkipped));
        CollectionAssert.AreEqual(new ObjectKey?[] { dataKeys[2], dataKeys[6] }, notes.Select(note => note.Blob).ToArray());
    }

    private static byte SnapshotByte(int index) => (byte)(0x70 + index);

    /// <summary>
    /// Loads <paramref name="store"/> with the recovery session alone and
    /// restores the first snapshot, the one holding the large file, under
    /// <paramref name="name"/>; what the restore read, the load's reads not
    /// counted.
    /// </summary>
    private async Task<ReadRecordingStore> RestoreFirstAsync(IObjectStore store, string name)
    {
        var recording = new ReadRecordingStore(store);
        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(open, recording, CancellationToken.None);
        await session.LoadBlobsAsync(CancellationToken.None);
        var first = (await session.ListSnapshotsAsync(CancellationToken.None))
            .Single(snapshot => snapshot.Manifest.SnapshotId.Span[0] == SnapshotByte(0));

        recording.Recording = true;
        var output = Path.Combine(_root, name);
        var report = await session.RestoreTreeAsync(first.Manifest.RootTree, output, CancellationToken.None);

        Assert.AreEqual(0, report.Failed);
        SequenceAssert.AreEqual(_big, File.ReadAllBytes(Path.Combine(output, "big.bin")));
        return recording;
    }

    /// <summary>
    /// Makes a repository from the passphrase and publishes
    /// <see cref="Snapshots"/> snapshots into it: the first holds 3 MiB of
    /// incompressible bytes, which small blobs cut into a dozen data blobs, and
    /// each after it one small file of its own.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishAsync()
    {
        _storeRoot = Path.Combine(_root, "repo-" + Guid.NewGuid().ToString("n"));
        var store = new LocalFileSystemObjectStore(_storeRoot);
        using var passphrase = Passphrase.Create(PassphraseText);
        var (repository, authority) = await RepositoryLifecycle.CreateFromPassphraseAsync(
            store, passphrase, RepositoryCreationSettings.Default,
            createdAtUnixMilliseconds: 1_722_600_000_000, CancellationToken.None);
        using var _repository = repository;
        using var _authority = authority;

        var spool = Directory.CreateDirectory(Path.Combine(_root, "spool-" + Guid.NewGuid().ToString("n"))).FullName;
        var orchestrator = new PublicationOrchestrator(
            SmallBlobs,
            repository.RepositoryId,
            WriterId.FromBytes(Enumerable.Repeat((byte)0xA2, 16).ToArray()),
            repository.CurrentDataGeneration,
            repository.Keys,
            repository.Credential,
            store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
            spool,
            FormatVersions.SealedDataPlane);

        for (var index = 0; index < Snapshots; index++)
        {
            var source = new FakeFileSystemSource();
            if (index == 0)
            {
                source.AddFile("big.bin", _big);
            }

            source.AddFile($"small-{index}.bin", [(byte)index, 1, 2, 3]);
            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x24, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x35, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat(SnapshotByte(index), 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_001UL + ((ulong)index * 60_000UL),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "recovery-read-ahead/1.0",
                },
                CancellationToken.None);
        }

        return store;
    }

    private static async Task<List<ObjectKey>> KeysAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key);
        }

        return keys;
    }

    /// <summary>
    /// A key that sorts just before <paramref name="key"/>: its last hex digit
    /// that can be lowered, lowered by one.
    /// </summary>
    private static ObjectKey EarlierKey(ObjectKey key)
    {
        var characters = key.Value.ToCharArray();
        for (var index = characters.Length - 1; index >= 0; index--)
        {
            if (characters[index] is >= '1' and <= '9' or >= 'b' and <= 'f')
            {
                characters[index]--;
                return ObjectKey.Parse(new string(characters));
            }

            if (characters[index] == 'a')
            {
                characters[index] = '9';
                return ObjectKey.Parse(new string(characters));
            }
        }

        throw new InvalidOperationException($"no digit of {key} can be lowered");
    }

    /// <summary>The keys read once <see cref="Recording"/> is set.</summary>
    private sealed class ReadRecordingStore(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentQueue<ObjectKey> _read = new();

        public bool Recording { get; set; }

        public IReadOnlyCollection<ObjectKey> Read => _read.ToArray();

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Recording)
            {
                _read.Enqueue(key);
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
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

    /// <summary>
    /// Holds every read of one blob until a read of a later blob is asked
    /// for, or two seconds have passed, so the later blob's open comes back
    /// first wherever several are in flight.
    /// </summary>
    private sealed class HeldUntilAskedStore(IObjectStore inner, ObjectKey held, ObjectKey later) : IObjectStore
    {
        private readonly TaskCompletionSource _laterAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _holding;

        public bool LaterAskedWhileHeld { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (key == later && !_laterAsked.Task.IsCompleted)
            {
                LaterAskedWhileHeld = Volatile.Read(ref _holding) > 0;
                _laterAsked.TrySetResult();
            }

            if (key == held)
            {
                Interlocked.Increment(ref _holding);
                try
                {
                    await Task.WhenAny(_laterAsked.Task, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
                    await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _holding);
                }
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
