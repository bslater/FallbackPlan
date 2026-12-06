using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Repository.Tests.EndToEnd;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// The journal half of the observed head on its own (NFR-SEC-005): how far a
/// writer had got according to a store's journal keys alone — which is the
/// question a fan-out pass can put to a destination that holds no index to
/// load and for which the caller holds no credential. And what a destination
/// attests beyond its journal keys: the number each of this writer's
/// checkpoints drew, read from the checkpoint's cleartext prefix where the
/// archive lacks it (ADR-0008 Amendment 5), whether the destination is
/// listed or a peer names its checkpoints in the inventory it declares, and
/// read once where the caller keeps what was read (ADR-0008 Amendment 7).
/// </summary>
[TestClass]
public sealed class ObservedHeadTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-observed-head", Guid.NewGuid().ToString("n"));

    private static readonly WriterId Writer = WriterId.FromBytes(Enumerable.Repeat((byte)0x11, 16).ToArray());
    private static readonly WriterId Other = WriterId.FromBytes(Enumerable.Repeat((byte)0x22, 16).ToArray());

    [TestMethod]
    public async Task JournalHead_IsTheHighestSequenceInTheKeysAlone()
    {
        // Three journal objects whose payloads are noise: the sequence is
        // read from the key, never the record, so the answer costs a listing
        // and no key material.
        var store = new LocalFileSystemObjectStore(_root);
        await PutAsync(store, MetadataStoreKeys.Journal(Writer, 5));
        await PutAsync(store, MetadataStoreKeys.Journal(Writer, 12));
        await PutAsync(store, MetadataStoreKeys.Journal(Writer, 7));

        Assert.AreEqual(12UL, await ObservedHead.JournalHeadAsync(store, Writer, CancellationToken.None));
    }

    [TestMethod]
    public async Task JournalHead_AnotherWritersKeys_AreNotThisWriters()
    {
        // Two writers into one repository is a supported shape (ADR-0008);
        // a second device's history must never read as this device's
        // allocation state having rolled back.
        var store = new LocalFileSystemObjectStore(_root);
        await PutAsync(store, MetadataStoreKeys.Journal(Other, 40));
        await PutAsync(store, MetadataStoreKeys.Journal(Writer, 3));

        Assert.AreEqual(3UL, await ObservedHead.JournalHeadAsync(store, Writer, CancellationToken.None));
        Assert.AreEqual(40UL, await ObservedHead.JournalHeadAsync(store, Other, CancellationToken.None));
    }

    [TestMethod]
    public async Task JournalHead_AKeyThatDoesNotParse_IsSkippedNotGuessed()
    {
        var store = new LocalFileSystemObjectStore(_root);
        await PutAsync(store, MetadataStoreKeys.Journal(Writer, 9));
        var prefix = MetadataStoreKeys.Journal(Writer, 0).Value[..^MetadataStoreKeys.Decimal16Length];
        await PutAsync(store, ObjectKey.Parse(prefix + "not-a-sequence"));

        Assert.AreEqual(9UL, await ObservedHead.JournalHeadAsync(store, Writer, CancellationToken.None));
    }

    [TestMethod]
    public async Task JournalHead_NothingForTheWriter_IsZero()
    {
        var store = new LocalFileSystemObjectStore(_root);

        Assert.AreEqual(0UL, await ObservedHead.JournalHeadAsync(store, Writer, CancellationToken.None));
    }

    [TestMethod]
    public void JournalHeadOf_ReadsTheHeadFromKeysAlreadyInHand()
    {
        // The inventory a peer declares at the start of a push already names
        // every journal key it holds: the head is a fold over those strings,
        // no listing and no session.
        var keys = new[]
        {
            MetadataStoreKeys.Journal(Writer, 5).Value,
            "snapshots/aaaa/bbbb/cccc",
            MetadataStoreKeys.Journal(Writer, 12).Value,
            "blobs/data/abcd/abcdefgh",
            MetadataStoreKeys.Journal(Writer, 7).Value,
        };

        Assert.AreEqual(12UL, ObservedHead.JournalHeadOf(keys, Writer));
    }

    [TestMethod]
    public void JournalHeadOf_AnotherWritersKeys_AreNotThisWriters()
    {
        var keys = new[] { MetadataStoreKeys.Journal(Other, 40).Value, MetadataStoreKeys.Journal(Writer, 3).Value };

        Assert.AreEqual(3UL, ObservedHead.JournalHeadOf(keys, Writer));
        Assert.AreEqual(40UL, ObservedHead.JournalHeadOf(keys, Other));
    }

    [TestMethod]
    public void JournalHeadOf_AKeyThatDoesNotParse_IsSkippedNotGuessed()
    {
        var prefix = MetadataStoreKeys.Journal(Writer, 0).Value[..^MetadataStoreKeys.Decimal16Length];
        var keys = new[] { MetadataStoreKeys.Journal(Writer, 9).Value, prefix + "not-a-sequence" };

        Assert.AreEqual(9UL, ObservedHead.JournalHeadOf(keys, Writer));
        Assert.AreEqual(0UL, ObservedHead.JournalHeadOf([], Writer));
    }

    [TestMethod]
    public async Task WitnessHead_ACheckpointTheArchiveLacks_CountsTheNumberItDrew()
    {
        // A state directory imaged between a run's delta and its checkpoint
        // holds no checkpoint, and the destination's journal keys stop below
        // its number. The checkpoint at the destination is what says it.
        var replica = new LocalFileSystemObjectStore(Path.Combine(_root, "replica"));
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        await PutAsync(replica, MetadataStoreKeys.Journal(Writer, 5));
        await PutAsync(replica, NewCheckpointKey(), CheckpointBytes(Writer, 9));

        Assert.AreEqual(9UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, CancellationToken.None));
    }

    [TestMethod]
    public async Task WitnessHead_ACheckpointTheArchiveHolds_IsNotRead()
    {
        // Nothing deletes a checkpoint, so an archive that is not behind
        // holds every one its destination does, and the question costs the
        // two listings and no read.
        var replica = new CountingObjectStore(new LocalFileSystemObjectStore(Path.Combine(_root, "replica")));
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        var key = NewCheckpointKey();
        await PutAsync(replica, key, CheckpointBytes(Writer, 9));
        await PutAsync(archive, key, CheckpointBytes(Writer, 9));
        await PutAsync(replica, MetadataStoreKeys.Journal(Writer, 5));

        Assert.AreEqual(5UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, CancellationToken.None));
        Assert.AreEqual(0, replica.Reads, "a checkpoint the archive holds must not be read");
    }

    [TestMethod]
    public async Task WitnessHead_AnotherWritersCheckpoint_IsNotThisWriters()
    {
        var replica = new LocalFileSystemObjectStore(Path.Combine(_root, "replica"));
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        await PutAsync(replica, NewCheckpointKey(), CheckpointBytes(Other, 40));
        await PutAsync(replica, MetadataStoreKeys.Journal(Writer, 3));

        Assert.AreEqual(3UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, CancellationToken.None));
        Assert.AreEqual(40UL, await ObservedHead.WitnessHeadAsync(replica, archive, Other, CancellationToken.None));
    }

    [TestMethod]
    public async Task WitnessHead_ACheckpointBelowTheJournalHead_DoesNotLowerIt()
    {
        var replica = new LocalFileSystemObjectStore(Path.Combine(_root, "replica"));
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        await PutAsync(replica, MetadataStoreKeys.Journal(Writer, 20));
        await PutAsync(replica, NewCheckpointKey(), CheckpointBytes(Writer, 9));

        Assert.AreEqual(20UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, CancellationToken.None));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "a store that serves ranges")]
    [DataRow(false, DisplayName = "a store that serves whole objects")]
    public async Task WitnessHead_ACheckpointWhosePrefixDoesNotRead_IsSkippedNotGuessed(bool rangedReads)
    {
        // A store that serves no ranges, or one that clips a range at the
        // object's end, hands back fewer bytes than the prefix; the length
        // read is what refuses them.
        IObjectStore local = new LocalFileSystemObjectStore(Path.Combine(_root, "replica"));
        var replica = rangedReads ? local : new WithoutRangedReads(local);
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        await PutAsync(replica, MetadataStoreKeys.Journal(Writer, 4));
        await PutAsync(replica, NewCheckpointKey(), [1, 2, 3]);
        var noMagic = CheckpointBytes(Writer, 50);
        noMagic[0] ^= 0xFF;
        await PutAsync(replica, NewCheckpointKey(), noMagic);

        // Cut inside the counter: the magic and the writer read, the number does not.
        var cut = CheckpointBytes(Writer, 0x0102030405060708)[..(StandaloneRecordFraming.PrefixLength - 2)];
        await PutAsync(replica, NewCheckpointKey(), cut);

        Assert.AreEqual(4UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, CancellationToken.None));
    }

    [TestMethod]
    public async Task WitnessHead_ReadsACheckpointsPrefixAlone()
    {
        // A checkpoint carries its deltas and may be megabytes; the writer
        // and the number are in its first 72 bytes, in the clear.
        var replica = new CountingObjectStore(new LocalFileSystemObjectStore(Path.Combine(_root, "replica")));
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        await PutAsync(replica, NewCheckpointKey(), CheckpointBytes(Writer, 9, length: 64 * 1024));

        Assert.AreEqual(9UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, CancellationToken.None));
        Assert.AreEqual(1, replica.Reads);
        Assert.AreEqual(StandaloneRecordFraming.PrefixLength, replica.BytesRead);
    }

    [TestMethod]
    public async Task CheckpointsLacked_NamesTheCheckpointsAmongTheKeysThatTheArchiveDoesNotHold()
    {
        // A peer's inventory names every key it holds; only its checkpoints
        // can attest a number its journal keys do not, and only one the
        // archive lacks can be one the state directory never heard of.
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        var held = NewCheckpointKey();
        var lacked = NewCheckpointKey();
        await PutAsync(archive, held, CheckpointBytes(Writer, 9));
        var inventory = new[]
        {
            MetadataStoreKeys.Journal(Writer, 5).Value,
            held.Value,
            "snapshots/aaaa/bbbb/cccc",
            lacked.Value,
        };

        var checkpoints = ObservedHead.CheckpointsAmong(inventory);
        CollectionAssert.AreEquivalent(new[] { held.Value, lacked.Value }, checkpoints.ToArray());
        Assert.AreEqual(
            lacked, Assert.ContainsSingle(await ObservedHead.CheckpointsLackedAsync(checkpoints, archive, CancellationToken.None)));
    }

    [TestMethod]
    public async Task CheckpointHead_ReadsTheCheckpointsNamedAlone_AndCountsThisWritersNumbers()
    {
        // The checkpoints are named by the caller, from an inventory already
        // in hand, so a peer is asked for no listing: only the prefixes of
        // the ones named are read.
        var replica = new CountingObjectStore(new LocalFileSystemObjectStore(Path.Combine(_root, "replica")));
        var mine = NewCheckpointKey();
        var theirs = NewCheckpointKey();
        var unnamed = NewCheckpointKey();
        await PutAsync(replica, mine, CheckpointBytes(Writer, 9));
        await PutAsync(replica, theirs, CheckpointBytes(Other, 40));
        await PutAsync(replica, unnamed, CheckpointBytes(Writer, 30));

        Assert.AreEqual(9UL, await ObservedHead.CheckpointHeadAsync(replica, [mine, theirs], Writer, CancellationToken.None));
        Assert.AreEqual(2, replica.Reads);
        Assert.AreEqual(0UL, await ObservedHead.CheckpointHeadAsync(replica, [], Writer, CancellationToken.None));
    }

    [TestMethod]
    public async Task WitnessHead_WithWhatItRead_ReadsEachCheckpointOnce()
    {
        // Another writer's checkpoint is one this archive never holds, so
        // every pass lacks it. A checkpoint's key names one immutable object,
        // so what its prefix said once it says on every later pass
        // (ADR-0008 Amendment 7).
        var replica = new CountingObjectStore(new LocalFileSystemObjectStore(Path.Combine(_root, "replica")));
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        await PutAsync(replica, NewCheckpointKey(), CheckpointBytes(Other, 40));
        await PutAsync(replica, NewCheckpointKey(), CheckpointBytes(Writer, 9));
        var read = new CheckpointPrefixes();

        Assert.AreEqual(9UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, read, CancellationToken.None));
        Assert.AreEqual(2, replica.Reads);
        Assert.AreEqual(9UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, read, CancellationToken.None));
        Assert.AreEqual(2, replica.Reads, "a checkpoint whose prefix was read must not be read again");
    }

    [TestMethod]
    public async Task WitnessHead_WithWhatItRead_AsksAgainOfAPrefixThatDidNotRead()
    {
        // Nothing was learned of it, so nothing stands in for the next read.
        var replica = new CountingObjectStore(new LocalFileSystemObjectStore(Path.Combine(_root, "replica")));
        var archive = new LocalFileSystemObjectStore(Path.Combine(_root, "archive"));
        var key = NewCheckpointKey();
        await PutAsync(replica, key, [1, 2, 3]);
        var read = new CheckpointPrefixes();

        Assert.AreEqual(0UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, read, CancellationToken.None));
        Assert.AreEqual(0UL, await ObservedHead.WitnessHeadAsync(replica, archive, Writer, read, CancellationToken.None));
        Assert.AreEqual(2, replica.Reads);
        Assert.AreEqual(key, Assert.ContainsSingle(read.Unread([key])));
    }

    [TestMethod]
    public async Task CheckpointHead_WithWhatItRead_ReadsOnlyTheCheckpointsNotYetRead()
    {
        // A peer is dialled for the unread alone, and where none is unread,
        // the head is what was read before.
        var replica = new CountingObjectStore(new LocalFileSystemObjectStore(Path.Combine(_root, "replica")));
        var mine = NewCheckpointKey();
        var theirs = NewCheckpointKey();
        var later = NewCheckpointKey();
        await PutAsync(replica, mine, CheckpointBytes(Writer, 9));
        await PutAsync(replica, theirs, CheckpointBytes(Other, 40));
        await PutAsync(replica, later, CheckpointBytes(Writer, 12));
        var read = new CheckpointPrefixes();

        Assert.AreEqual(9UL, await ObservedHead.CheckpointHeadAsync(replica, [mine, theirs], Writer, read, CancellationToken.None));
        Assert.AreEqual(2, replica.Reads);
        Assert.AreEqual(later, Assert.ContainsSingle(read.Unread([mine, theirs, later])));

        Assert.AreEqual(12UL, await ObservedHead.CheckpointHeadAsync(replica, [mine, theirs, later], Writer, read, CancellationToken.None));
        Assert.AreEqual(3, replica.Reads, "only the checkpoint not yet read is read");
        Assert.IsEmpty(read.Unread([mine, theirs, later]));

        // The head is of the checkpoints named, not of every one read.
        Assert.AreEqual(9UL, read.HeadOf([mine, theirs], Writer));
        Assert.AreEqual(40UL, read.HeadOf([mine, theirs, later], Other));
        Assert.AreEqual(0UL, read.HeadOf([NewCheckpointKey()], Writer));
    }

    /// <summary>A store whose capabilities say it serves no ranges, so it is read from each object's start.</summary>
    private sealed class WithoutRangedReads(IObjectStore inner) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities with { RangedReads = false };

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            range is null
                ? inner.OpenReadAsync(key, null, cancellationToken)
                : throw new InvalidOperationException("a range was asked of a store that serves none");

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    private static ObjectKey NewCheckpointKey() => MetadataStoreKeys.IndexCheckpoint(1, CheckpointId.NewRandom());

    /// <summary>A checkpoint as a listing and a prefix see it: the framing's cleartext selectors, then bytes nothing here opens.</summary>
    private static byte[] CheckpointBytes(WriterId writer, ulong counter, int length = 256)
    {
        var bytes = new byte[length];
        StandaloneRecordFraming.WritePrefix(
            10, new KeyGeneration(1), new byte[StandaloneRecordFraming.BlobSaltLength], writer, counter, bytes);
        return bytes;
    }

    private static Task PutAsync(IObjectStore store, ObjectKey key) => PutAsync(store, key, [1, 2, 3]);

    private static async Task PutAsync(IObjectStore store, ObjectKey key, byte[] content)
    {
        var result = await store.PutAsync(
            key, _ => ValueTask.FromResult<Stream>(new MemoryStream(content)),
            PutConditions.IfNotExists, CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, result.Outcome);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
