using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Packing;

/// <summary>
/// A sealed, immutable blob awaiting upload (specification 05 §5, §7):
/// its identity, digest, record table, and a re-openable content factory —
/// the shape <c>IObjectStore.PutAsync</c> requires, because a retry must be
/// able to produce the bytes again. Uploading is not publication.
/// </summary>
public sealed class SealedBlob : IAsyncDisposable
{
    private readonly string _spoolPath;
    private readonly Lock _durability = new();

    // The spool as its writer left it, its bytes not yet forced to disk, and
    // the checkpoint that goes once they are. Both null once the blob is
    // durable.
    private FileStream? _unflushed;
    private string? _checkpointPath;

    internal SealedBlob(
        string spoolPath,
        BlobId blobId,
        BlobClass blobClass,
        ulong blobCounter,
        long length,
        byte[] digest,
        byte[] merkleRoot,
        IReadOnlyList<RecordTableEntry> recordTable,
        FileStream unflushed,
        string? checkpointPath)
    {
        _spoolPath = spoolPath;
        _unflushed = unflushed;
        _checkpointPath = checkpointPath;
        BlobId = blobId;
        BlobClass = blobClass;
        BlobCounter = blobCounter;
        Length = length;
        Digest = digest;
        MerkleRoot = merkleRoot;
        RecordTable = recordTable;
    }

    /// <summary>The writer-allocated blob identifier.</summary>
    public BlobId BlobId { get; }

    /// <summary>
    /// The sequence-space counter the identifier embeds (specification
    /// 02 §4) — what the uploader marks accounted once the blob is durable
    /// and named by a durable intent (ADR-0022 §Decision 7).
    /// </summary>
    public ulong BlobCounter { get; }

    /// <summary>The blob's class.</summary>
    public BlobClass BlobClass { get; }

    /// <summary>The sealed blob's total length in bytes.</summary>
    public long Length { get; }

    /// <summary>
    /// The SHA-256 digest over every sealed byte before the locator
    /// (specification 05 §5; see <see cref="FooterLocator"/> for the
    /// preimage note).
    /// </summary>
    public IReadOnlyList<byte> Digest { get; }

    /// <summary>
    /// The Merkle commitment over the same preimage the digest names
    /// (specification 05 §5): an RFC 6962 tree over one-mebibyte leaves,
    /// bound to the preimage's length. It is what lets a party holding only
    /// the published root check one leaf of this blob without the rest of
    /// it, and it is published — beside the digest, never instead of it —
    /// only by a writer at repository format 3 or above (07 §2.3).
    /// </summary>
    public IReadOnlyList<byte> MerkleRoot { get; }

    /// <summary>The record table the footer carries.</summary>
    public IReadOnlyList<RecordTableEntry> RecordTable { get; }

    /// <summary>
    /// Forces the sealed bytes to disk, closes the spool and lets its
    /// checkpoint go (specification 05 §6), the first time it is called;
    /// after that it does nothing.
    /// </summary>
    /// <remarks>
    /// In that order: a checkpoint gone over bytes not yet on disk could be
    /// brought back by a crash after the blob was uploaded, and a resume would
    /// then seal different records under ordinals the uploaded blob already
    /// used. It takes a lock because the fan-out opens one blob from several
    /// uploads at once.
    /// </remarks>
    public void EnsureDurable()
    {
        lock (_durability)
        {
            if (_unflushed is null)
            {
                return;
            }

            _unflushed.Flush(flushToDisk: true);
            _unflushed.Dispose();
            _unflushed = null;

            if (_checkpointPath is not null)
            {
                File.Delete(_checkpointPath);
                _checkpointPath = null;
            }
        }
    }

    /// <summary>
    /// Opens the sealed bytes for upload, making them durable first. May be
    /// invoked as many times as a provider's retry policy requires — each call
    /// re-opens the spool file.
    /// </summary>
    public ValueTask<Stream> OpenContentAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureDurable();

        // FileShare.Delete matters on Windows: the multi-destination fan-out
        // opens several of these concurrently, and when one upload's failure
        // unwinds into this blob's dispose, the delete must not turn the
        // surviving readers' handles into sharing violations — a deleted
        // file's open handles keep reading to their end.
        return ValueTask.FromResult<Stream>(new FileStream(
            _spoolPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            bufferSize: 64 * 1024,
            useAsync: true));
    }

    /// <summary>
    /// Deletes the spool file, and its checkpoint if the blob was never made
    /// durable: nothing has uploaded such a blob, so there is nothing to keep.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_durability)
        {
            if (_unflushed is not null)
            {
                try
                {
                    _unflushed.Dispose();
                }
                catch (IOException)
                {
                    // Bytes the blob will never be uploaded with.
                }

                _unflushed = null;
            }

            if (_checkpointPath is not null)
            {
                File.Delete(_checkpointPath);
                _checkpointPath = null;
            }
        }

        if (File.Exists(_spoolPath))
        {
            File.Delete(_spoolPath);
        }

        return ValueTask.CompletedTask;
    }
}
