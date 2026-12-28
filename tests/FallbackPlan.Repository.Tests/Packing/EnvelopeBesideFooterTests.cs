using System.Buffers.Binary;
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
/// An open asks for a blob's envelope while its footer is held, so it waits
/// out two round trips rather than three, and asks for the locator alone
/// first, so a blob that is gone is still asked for once
/// ([ADR-0257](../../../docs/adr/0257-an-open-reads-a-blobs-envelope-beside-its-footer.md)).
/// A forensic scan opens each footer it reads in two round trips rather than
/// three (NFR-PERF-015). The open still authenticates its footer from the
/// blob and keys alone (FR-ARCH-012), and judges the footer's refusal before
/// the envelope's, whichever answers first.
/// </summary>
/// <remarks>
/// <para>
/// Every reader that opens a blob opens it through <see cref="BlobReader.OpenAsync"/>:
/// the full and targeted loads, the recovery tool, the forensic rebuild, a
/// compaction, a verify sweep, a restore plan and the command line. Each open
/// was three reads, each waiting for the one before, though the envelope's
/// place at the head of the blob is decided by nothing the others read.
/// </para>
/// <para>
/// The locator is still read alone. Asked beside it, the envelope would be a
/// second request for a blob that is not there, which a reader that remembers
/// a miss (ADR-0252) asks for once.
/// </para>
/// </remarks>
[TestClass]
public sealed class EnvelopeBesideFooterTests : IDisposable
{
    private static readonly RepositoryId Repo = RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));
    private static readonly WriterId Writer = WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));
    private static readonly byte[] ClassKey = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
    private static readonly byte[] ContentIdKey = new byte[32];
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "fbp-envelope-tests", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public async Task AnOpen_AsksForTheEnvelopeWhileTheFooterIsHeld_AndForTheLocatorAlone()
    {
        var (store, key, length) = await WrittenAsync();
        var watched = new WatchedStore(store);

        using (var reader = await OpenAsync(watched, key, length))
        {
            Assert.HasCount(3, reader.RecordTable);
        }

        var asked = watched.Asked;
        Assert.HasCount(3, asked, "an open still asks for the locator, the footer and the envelope, and nothing else");
        Assert.AreEqual(new ObjectRange(length - FooterLocator.Length, FooterLocator.Length), asked[0].Range);
        Assert.AreEqual(1, asked[0].HeldWhenAsked, "the locator is asked for alone");
        Assert.AreEqual(1, asked[1].HeldWhenAsked, "the footer is asked for once the locator has answered");
        Assert.AreEqual(new ObjectRange(0, BlobReader.EnvelopeReadLength(length)), asked[2].Range);
        Assert.AreEqual(2, asked[2].HeldWhenAsked, "the envelope is asked for while the footer is held");
        Assert.AreEqual(2, watched.PeakHeld);
    }

    [TestMethod]
    public async Task ABlobThatIsGone_IsAskedForOnce()
    {
        var (store, key, length) = await WrittenAsync();
        _ = await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
        var watched = new WatchedStore(store);

        _ = await Assert.ThrowsExactlyAsync<BlobFormatException>(async () => await OpenAsync(watched, key, length));

        Assert.ContainsSingle(watched.Asked, "a blob that is gone is asked for at its locator alone");
    }

    [TestMethod]
    public async Task ABlobGoneAfterItsLocator_IsRefusedAtItsFooter_AndTheEnvelopeReadIsCancelledAndAnswered()
    {
        var (store, key, length) = await WrittenAsync();
        var expected = await RefusalAsync(new WatchedStore(store) { Refuses = IsFooter(length) }, key, length);

        var held = new WatchedStore(store)
        {
            Refuses = IsFooter(length),
            HoldOf = range => range?.Offset == 0 ? Long : WatchedStore.RoundTrip,
            CancelLag = WatchedStore.RoundTrip,
        };
        var refusal = await RefusalAsync(held, key, length);

        Assert.AreEqual(expected, refusal, "the footer's refusal is the open's");
        Assert.AreEqual(1, held.Cancelled, "the envelope read still in flight was not cancelled");
        Assert.AreEqual(0, held.Running, "a read was left running after the open answered");
    }

    [TestMethod]
    public async Task AnEnvelopeReadThatFailsFirst_DoesNotPreemptTheFootersRefusal()
    {
        var (store, key, length) = await WrittenAsync();
        var expected = await RefusalAsync(new WatchedStore(store) { Refuses = IsFooter(length) }, key, length);

        var failing = new WatchedStore(store)
        {
            Refuses = IsFooter(length),
            Fails = range => range?.Offset == 0,
        };
        var refusal = await RefusalAsync(failing, key, length);

        Assert.AreEqual(expected, refusal);
        Assert.AreEqual(0, failing.Running);
    }

    [TestMethod]
    public async Task AFooterThatDeclaresTheWrongTableLength_IsRefusedForIt_ThoughTheEnvelopeReadFailedFirst()
    {
        var (store, key, length) = await WrittenAsync();
        await DeclareALongerTableAsync();
        var expected = await RefusalAsync(store, key, length);

        var failing = new WatchedStore(store) { Fails = range => range?.Offset == 0 };
        var refusal = await RefusalAsync(failing, key, length);

        Assert.AreEqual(expected, refusal, "the footer's own length is judged before its envelope");
        Assert.AreEqual(0, failing.Running);
    }

    [TestMethod]
    public async Task AnEnvelopeThatWillNotRead_RefusesTheOpen_OnceTheFooterHasAnswered()
    {
        var (store, key, length) = await WrittenAsync();
        var watched = new WatchedStore(store) { Refuses = range => range?.Offset == 0 };

        _ = await RefusalAsync(watched, key, length);

        Assert.HasCount(3, watched.Asked);
        Assert.AreEqual(0, watched.Running);
    }

    [TestMethod]
    public async Task AnOpenCancelledWhileItsFooterAndEnvelopeAreHeld_CancelsBoth_AndLeavesNoneRunning()
    {
        var (store, key, length) = await WrittenAsync();
        var held = new WatchedStore(store)
        {
            HoldOf = range => range?.Offset == length - FooterLocator.Length ? WatchedStore.RoundTrip : Long,
            CancelLag = WatchedStore.RoundTrip,
        };
        using var cancellation = new CancellationTokenSource();

        var open = OpenAsync(held, key, length, cancellation.Token);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (held.Asked.Count < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await cancellation.CancelAsync();
        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await open);

        Assert.AreEqual(2, held.Cancelled, "the footer and envelope reads were not both in flight and cancelled");
        Assert.AreEqual(0, held.Running);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static Func<ObjectRange?, bool> IsFooter(long length) =>
        range => range is { } asked && asked.Offset != 0 && asked.Offset != length - FooterLocator.Length;

    private static async Task<BlobReader> OpenAsync(
        IObjectStore store, ObjectKey key, long length, CancellationToken cancellationToken = default)
    {
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        return await BlobReader.OpenAsync(store, key, length, Repo, (_, _) => ClassKey, deriver, cancellationToken);
    }

    private static async Task<string> RefusalAsync(IObjectStore store, ObjectKey key, long length)
    {
        var refusal = await Assert.ThrowsExactlyAsync<BlobFormatException>(async () => await OpenAsync(store, key, length));
        return refusal.Message;
    }

    /// <summary>
    /// Raises by one the record-table length the blob's footer header
    /// declares, which the open checks against the footer it read before it
    /// authenticates anything.
    /// </summary>
    private async Task DeclareALongerTableAsync()
    {
        var path = Directory.EnumerateFiles(Path.Combine(_root, "store"), "*", SearchOption.AllDirectories)
            .Single(file => !file.Contains(".fbp-tmp", StringComparison.Ordinal));
        var bytes = await File.ReadAllBytesAsync(path, CancellationToken.None);
        var footerOffset = checked((int)BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(bytes.Length - FooterLocator.Length)));
        var declared = bytes.AsSpan(footerOffset + 12, 4);
        BinaryPrimitives.WriteUInt32BigEndian(declared, BinaryPrimitives.ReadUInt32BigEndian(declared) + 1);
        await File.WriteAllBytesAsync(path, bytes, CancellationToken.None);
    }

    private async Task<(LocalFileSystemObjectStore Store, ObjectKey Key, long Length)> WrittenAsync()
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        using var deriver = new ObjectIdDeriver(ContentIdKey);
        await using var writer = BlobWriter.Create(
            Repo,
            Writer,
            KeyGeneration.Zero,
            BlobClass.Data,
            ClassKey,
            blobCounter: 42,
            EncryptionProfile.Aes256GcmV1,
            BlobWriteProfile.LocalDefault,
            Path.Combine(_root, "spool"),
            FormatVersions.Symmetric);

        for (var i = 0; i < 3; i++)
        {
            var payload = Enumerable.Repeat((byte)(i + 1), 500 + i).ToArray();
            await writer.AppendRecordAsync(
                ObjectType.SegmentRecord,
                deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(payload)),
                CompressionProfile.None,
                (ulong)payload.Length,
                payload,
                CancellationToken.None);
        }

        await using var sealedBlob = await writer.SealAsync(CancellationToken.None);
        using var keyDeriver = new StoreBlobKeyDeriver(new byte[32]);
        var key = BlobStoreKeys.ForBlob(sealedBlob.BlobClass, keyDeriver.Derive(sealedBlob.BlobId));
        var put = await store.PutAsync(key, sealedBlob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        return (store, key, sealedBlob.Length);
    }

    /// <summary>
    /// Holds each read a round trip before passing it on, and notes what was
    /// asked, how many reads were held when each was, and which were
    /// cancelled. A store can take a while to answer a cancelled read, as one
    /// tearing down a request does, so a read can be made to answer its
    /// cancellation only after a lag.
    /// </summary>
    private sealed class WatchedStore(IObjectStore inner) : IObjectStore
    {
        public static readonly TimeSpan RoundTrip = TimeSpan.FromMilliseconds(100);

        private readonly List<(ObjectRange? Range, int HeldWhenAsked)> _asked = [];
        private int _running;
        private int _peak;
        private int _cancelled;

        public Func<ObjectRange?, TimeSpan> HoldOf { get; init; } = _ => RoundTrip;

        public Func<ObjectRange?, bool> Refuses { get; init; } = _ => false;

        public Func<ObjectRange?, bool> Fails { get; init; } = _ => false;

        public TimeSpan CancelLag { get; init; } = TimeSpan.Zero;

        public IReadOnlyList<(ObjectRange? Range, int HeldWhenAsked)> Asked
        {
            get
            {
                lock (_asked)
                {
                    return [.. _asked];
                }
            }
        }

        public int PeakHeld => Volatile.Read(ref _peak);

        public int Running => Volatile.Read(ref _running);

        public int Cancelled => Volatile.Read(ref _cancelled);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var held = Interlocked.Increment(ref _running);
            lock (_asked)
            {
                _asked.Add((range, held));
                _peak = Math.Max(_peak, held);
            }

            try
            {
                if (Fails(range))
                {
                    throw new IOException("the read failed");
                }

                try
                {
                    await Task.Delay(HoldOf(range), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Increment(ref _cancelled);
                    await Task.Delay(CancelLag, CancellationToken.None);
                    throw;
                }

                return Refuses(range)
                    ? OpenReadResult.NotFound
                    : await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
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
