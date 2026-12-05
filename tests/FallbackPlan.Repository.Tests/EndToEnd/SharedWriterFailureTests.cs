using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A shared writer's failure is no one file's, however it surfaces (ADR-0229
/// §9; FR-DEST-015). A metadata blob is sealed and put by whichever file's
/// manifest filled it. When the put fails, every later file appending a
/// manifest through the same builder must fail with that same failure, which
/// the builder still names as its upload failure, so the run fails in the
/// store's words. Before, the builder kept the writer it had sealed, and the
/// next file in flight appended to it and failed as a disposed object,
/// which no one could tell from a fault of the walk's own.
/// </summary>
[TestClass]
public sealed class SharedWriterFailureTests : ArchiveTestHarness
{
    private const string Refusal = "The metadata folder would not take another blob.";

    [TestMethod]
    public async Task AfterAMetadataBlobsPutFails_EveryLaterAppendAndTheFlushFailWithThatFailure()
    {
        var store = new MetadataRefusingStore(CreateStore());
        using var keys = CreateKeys();

        await using var builder = new ManifestBuilder(
            Repo, Writer, KeyGeneration.Zero, keys, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory, SmallBlobPolicy.BlobWriteProfile, FormatVersions.SealedDataPlane);

        // Manifests until one fills a blob, whose put the store refuses.
        IOException? refused = null;
        for (var at = 0; refused is null; at++)
        {
            Assert.IsLessThan(1_000, at, "no blob ever filled, so nothing was proved");
            try
            {
                await builder.AppendManifestAsync(ObjectType.FileVersionManifest, RandomBytes(20_000, at), CancellationToken.None);
            }
            catch (IOException exception)
            {
                refused = exception;
            }
        }

        Assert.AreEqual(Refusal, refused.Message);
        Assert.IsTrue(builder.IsUploadFailure(refused), "the premise: the builder names the store's refusal");

        var next = await Assert.ThrowsAsync<IOException>(() =>
            builder.AppendManifestAsync(ObjectType.FileVersionManifest, RandomBytes(500, -1), CancellationToken.None).AsTask());
        Assert.IsTrue(builder.IsUploadFailure(next), "a later file's append fails as the store failed, not as its own");
        Assert.AreEqual(Refusal, next.Message);

        var flush = await Assert.ThrowsAsync<IOException>(() => builder.FlushAsync(CancellationToken.None).AsTask());
        Assert.IsTrue(builder.IsUploadFailure(flush));
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Refuses every metadata blob's put; everything else passes through.</summary>
    private sealed class MetadataRefusingStore(IObjectStore inner) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal)
                ? throw new IOException(Refusal)
                : inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
