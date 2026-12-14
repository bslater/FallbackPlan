using Bodu;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local.Resources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Storage.Local;

/// <summary>
/// The local filesystem provider (docs/architecture/05-storage-providers.md
/// §4.1; FR-REP-002): durable file creation with an explicit flush to disk,
/// atomic temp-to-final rename where the filesystem supports it, and
/// protection against path traversal and symlink redirection when the
/// repository path is attacker-influenced.
/// </summary>
/// <remarks>
/// <para>
/// Writes spool into a <c>.fbp-tmp</c> directory at the store root. No valid
/// <see cref="ObjectKey"/> component may start with a dot, so the spool is
/// unreachable through the interface and invisible to listings.
/// </para>
/// <para>
/// After the final rename, the file's <em>contents</em> are durable (explicit
/// flush-to-disk) but the directory <em>entry</em> is best-effort: .NET
/// exposes no directory fsync. A power loss in that window can lose the
/// entry while the format's own guarantees (write intents, publication
/// ordering — Waves C and D) make the loss detectable and safe.
/// </para>
/// </remarks>
public sealed class LocalFileSystemObjectStore : IObjectStore
{
    private const string SpoolDirectoryName = ".fbp-tmp";

    private const int NoSpaceErrno = 28;
    private const int DiskFullHResult = unchecked((int)0x80070070);
    private const int HandleDiskFullHResult = unchecked((int)0x80070027);

    private readonly string _root;
    private readonly string _spool;
    private readonly ILogger _log;

    /// <summary>
    /// Told each folder a listing reads, as the key prefix the folder holds,
    /// the store root's being empty.
    /// </summary>
    internal Action<string>? FolderRead { get; init; }

    /// <summary>
    /// Creates a store rooted at <paramref name="rootPath"/>, creating the
    /// directory if it does not exist.
    /// </summary>
    /// <param name="rootPath">Where the objects live.</param>
    /// <param name="logger">Where per-object traffic is recorded (ADR-0043).</param>
    public LocalFileSystemObjectStore(string rootPath, ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(rootPath);

        // The trailing separator is trimmed because every containment check
        // below compares against `_root + separator`, and GetFullPath keeps
        // one if the caller supplied it — so a root spelled with a trailing
        // slash compared against two of them and no key could ever resolve.
        // Callers supply it more often than it looks: completing a directory
        // in any shell appends one, which is how `--repo <archive>/` reaches
        // the recovery tool. TrimEndingDirectorySeparator leaves a genuine
        // root ("/" or "C:\") alone.
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        _spool = Path.Combine(_root, SpoolDirectoryName);
        _log = logger ?? NullLogger.Instance;
        Directory.CreateDirectory(_root);
    }

    /// <inheritdoc />
    public StoreCapabilities Capabilities { get; } = new()
    {
        ConditionalCreate = true,
        ConditionalReplace = false,
        RangedReads = true,
        MultipartUpload = false,
        BatchDelete = false,
        ObjectVersioning = false,
        ObjectLock = false,
        ServerSideChecksums = false,
        ListingConsistency = ListingConsistency.Strong,
        MinimumStorageDuration = null,
        ArchivalTiers = false,
        MaximumObjectSize = long.MaxValue,
        MaximumMetadataBytes = 0,
    };

    /// <inheritdoc />
    public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var file = new FileInfo(ResolvePath(key));

        return ValueTask.FromResult(file.Exists
            ? new GetMetadataResult(new ObjectMetadata(file.Length, file.LastWriteTimeUtc))
            : GetMetadataResult.NotFound);
    }

    /// <inheritdoc />
    public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
    {
        FallbackPlan.Domain.Diagnostics.EngineDiagnostics.StoreRequests.Add(1, new KeyValuePair<string, object?>("operation", "get"));
        cancellationToken.ThrowIfCancellationRequested();

        var path = ResolvePath(key);

        if (!File.Exists(path))
        {
            return ValueTask.FromResult(OpenReadResult.NotFound);
        }

        var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            useAsync: true);

        if (range is not { } requested)
        {
            Log.ObjectRead(_log, key, new LogLabel("whole"));
            return ValueTask.FromResult(new OpenReadResult(stream));
        }

        if (requested.Offset + requested.Length > stream.Length)
        {
            stream.Dispose();
            Log.OperationFailed(_log, new LogLabel("get"), key, "the requested range runs past the end of the object");
            return ValueTask.FromResult(OpenReadResult.RangeNotSatisfiable);
        }

        stream.Seek(requested.Offset, SeekOrigin.Begin);
        Log.ObjectRead(_log, key, new LogLabel("ranged"));

        return ValueTask.FromResult(new OpenReadResult(new BoundedReadStream(stream, requested.Length)));
    }

    /// <inheritdoc />
    public async ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(openContent);
        ThrowHelper.ThrowIfNull(conditions);
        FallbackPlan.Domain.Diagnostics.EngineDiagnostics.StoreRequests.Add(1, new KeyValuePair<string, object?>("operation", "put"));

        var finalPath = ResolvePath(key);

        // Store objects are immutable (specification 01 §4): an existing key
        // reports AlreadyExists — the idempotent-retry outcome — regardless of
        // conditions. Nothing here ever overwrites.
        if (File.Exists(finalPath))
        {
            return new PutResult(PutOutcome.AlreadyExists);
        }

        var tempPath = Path.Combine(_spool, Guid.NewGuid().ToString("n"));

        try
        {
            Directory.CreateDirectory(_spool);
            var content = await openContent(cancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                var file = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    useAsync: true);
                await using (file.ConfigureAwait(false))
                {
                    await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);

                    // Durable create: contents reach the platter (or its
                    // battery-backed equivalent) before the rename publishes
                    // the object.
                    file.Flush(flushToDisk: true);
                }
            }

            var bytes = new FileInfo(tempPath).Length;
            Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);

            try
            {
                File.Move(tempPath, finalPath);
            }
            catch (IOException) when (File.Exists(finalPath))
            {
                // A concurrent writer won the race; ours spooled but theirs
                // published. The idempotent outcome is the same.
                File.Delete(tempPath);
                return new PutResult(PutOutcome.AlreadyExists);
            }

            Log.ObjectPut(_log, key, bytes);
            return new PutResult(PutOutcome.Created);
        }
        catch (Exception exception)
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            // A volume with no room, or a quota on it with none, is the
            // store's answer, not a fault: each is told apart as an object
            // store's is, and what was spooled is gone, so the room it took
            // is there again (FR-QUOTA-001, FR-QUOTA-002; ADR-0012
            // Amendments 7 and 9).
            if (exception is IOException io && RefusalOf(io, key, _root) is { } refusal)
            {
                throw refusal;
            }

            throw;
        }
    }

    /// <summary>
    /// The platform's code for a write a quota refused: EDQUOT, which Linux
    /// numbers 122 and macOS 69, or Windows' storage-quota error.
    /// </summary>
    internal static int QuotaErrorCode { get; } = OperatingSystem.IsWindows() ? 1295 : OperatingSystem.IsMacOS() ? 69 : 122;

    /// <summary>
    /// What a put's failure tells a caller: a volume with no room left, a
    /// quota on it with no room for this account, or, where it is neither,
    /// nothing.
    /// </summary>
    /// <param name="error">What the platform raised.</param>
    /// <param name="key">The object the put was for.</param>
    /// <param name="root">The store's root, which names the volume.</param>
    /// <returns>The store's refusal in the platform's words, or null for any other fault.</returns>
    internal static IOException? RefusalOf(IOException error, ObjectKey key, string root)
    {
        if (IsNoRoom(error))
        {
            return new StoreFullException(Strings.FormatLocalFileSystemObjectStore_NoRoomFor(key, root, error.Message), error);
        }

        return IsOverQuota(error)
            ? new StoreQuotaExceededException(Strings.FormatLocalFileSystemObjectStore_OverQuotaFor(key, root, error.Message), error)
            : null;
    }

    /// <summary>
    /// Whether the platform said the volume has no room: ENOSPC, which Linux
    /// and macOS both number 28, or Windows' disk-full and handle-disk-full
    /// errors, as the exception carries each.
    /// </summary>
    private static bool IsNoRoom(IOException exception) =>
        exception.HResult is NoSpaceErrno or DiskFullHResult or HandleDiskFullHResult;

    /// <summary>
    /// Whether the platform said a quota refused the write: the exception
    /// carries the errno itself on Linux and macOS, and on Windows the
    /// HRESULT made of the error.
    /// </summary>
    private static bool IsOverQuota(IOException exception) =>
        exception.HResult == (OperatingSystem.IsWindows() ? unchecked((int)0x80070000) | QuotaErrorCode : QuotaErrorCode);

    /// <inheritdoc />
    public async IAsyncEnumerable<ObjectEntry> ListAsync(
        ObjectPrefix prefix,
        ListOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(options);
        FallbackPlan.Domain.Diagnostics.EngineDiagnostics.StoreRequests.Add(1, new KeyValuePair<string, object?>("operation", "list"));

        await Task.Yield();

        if (!Directory.Exists(_root))
        {
            yield break;
        }

        // Only the subtree the prefix names is walked. A prefix is a string
        // over the whole flat namespace and may end mid-component, so the
        // walk starts at the deepest directory the prefix fully names and the
        // ordinary string match still decides every candidate — narrowing
        // changes what is *visited*, never what matches. Walking the whole
        // store and filtering afterwards made one prefix listing cost the
        // entire repository, which is the difference between a per-file hint
        // lookup being cheap and being unusable.
        var searchRoot = ResolvePrefixRoot(prefix);

        if (!Directory.Exists(searchRoot))
        {
            yield break;
        }

        // A folder is read once the listing reaches the keys under it, and its
        // names are held, in key order, only while the walk is inside it: a
        // listing holds one folder's names at each depth, never the keys it
        // has given or has still to give. A reader that reads it in step with
        // another store's listing holds no key set (NFR-PERF-016), and one
        // that stops early has read no folder past where it stopped.
        var resumeAfter = options.ResumeAfter;
        var folders = new Stack<Folder>();
        if (ReadFolder(searchRoot, KeyPrefixOf(searchRoot)) is { } first)
        {
            folders.Push(first);
        }

        while (folders.TryPeek(out var folder))
        {
            if (folder.Next == folder.Entries.Length)
            {
                folders.Pop();
                continue;
            }

            var entry = folder.Entries[folder.Next++];
            cancellationToken.ThrowIfCancellationRequested();
            var key = folder.KeyPrefix + entry.Name;

            if (entry.IsFolder)
            {
                var under = key + "/";
                if (Enters(prefix.Value, under, resumeAfter)
                    && !(entry.IsReparsePoint && IsLink(Path.Combine(folder.Path, entry.Name)))
                    && ReadFolder(Path.Combine(folder.Path, entry.Name), under) is { } inner)
                {
                    folders.Push(inner);
                }

                continue;
            }

            // Spool files and anything else unreachable through the key
            // grammar are not objects.
            if (!ObjectKey.TryParse(key, out var parsed) || !prefix.Matches(parsed))
            {
                continue;
            }

            if (resumeAfter is not null && string.CompareOrdinal(key, resumeAfter) <= 0)
            {
                continue;
            }

            yield return new ObjectEntry(parsed, entry.Length, key);
        }
    }

    /// <summary>
    /// Whether the walk enters a folder whose keys begin <paramref name="under"/>:
    /// only where one of them could match the prefix and sort after the key
    /// the listing resumes after.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The walk starts at the deepest folder the prefix names whole, so the
    /// prefix ends inside the name of any folder below it that it reaches
    /// into, and every key under such a folder begins with the prefix.
    /// </para>
    /// <para>
    /// Every key under the folder sorts after <paramref name="under"/> and
    /// begins with it. So when <paramref name="under"/> sorts before the
    /// resume key and does not begin it, the two part at a character where
    /// <paramref name="under"/>'s is the lower, and every key under the folder
    /// sorts before the resume key too.
    /// </para>
    /// </remarks>
    /// <param name="prefix">The listing's prefix, empty for all.</param>
    /// <param name="under">The folder's keys' common beginning, ending in <c>/</c>.</param>
    /// <param name="resumeAfter">The key the listing resumes after, if any.</param>
    private static bool Enters(string prefix, string under, string? resumeAfter) =>
        under.StartsWith(prefix, StringComparison.Ordinal)
        && !(resumeAfter is not null
            && string.CompareOrdinal(under, resumeAfter) < 0
            && !resumeAfter.StartsWith(under, StringComparison.Ordinal));

    /// <summary>
    /// Whether a folder is a link, by the test <see cref="ResolvePath"/>
    /// refuses one by: no key under a link can be read or written, so none is
    /// listed.
    /// </summary>
    private static bool IsLink(string path) => Directory.ResolveLinkTarget(path, returnFinalTarget: false) is not null;

    /// <summary>The key prefix a folder under the root holds, empty for the root.</summary>
    private string KeyPrefixOf(string folder) =>
        folder.Length == _root.Length
            ? string.Empty
            : Path.GetRelativePath(_root, folder).Replace(Path.DirectorySeparatorChar, '/') + "/";

    /// <summary>
    /// A folder's entries whose names the key grammar admits for a folder,
    /// every file's, in the order of the keys they hold, or null for a folder
    /// gone by the time the walk reaches it, which holds nothing, as a search
    /// root missing when the listing starts lists nothing.
    /// </summary>
    /// <param name="path">The folder.</param>
    /// <param name="keyPrefix">The key prefix the folder holds.</param>
    private Folder? ReadFolder(string path, string keyPrefix)
    {
        FolderRead?.Invoke(keyPrefix);
        FolderEntry[] entries;
        try
        {
            entries = new FileSystemEnumerable<FolderEntry>(path, ToFolderEntry, AsTheWalkWasRead)
                .Where(static entry => !entry.IsFolder || ObjectKey.TryParse(entry.Name, out _))
                .ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        Array.Sort(entries, InKeyOrder);
        return new Folder(path, keyPrefix, entries);
    }

    /// <summary>
    /// As the walk this replaced enumerated a folder: nothing skipped by its
    /// attributes, and a folder it may not read a fault.
    /// </summary>
    private static readonly EnumerationOptions AsTheWalkWasRead = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private static FolderEntry ToFolderEntry(ref FileSystemEntry found) => new(
        found.FileName.ToString(),
        found.IsDirectory,
        (found.Attributes & FileAttributes.ReparsePoint) != 0,
        found.IsDirectory ? 0 : found.Length);

    /// <summary>
    /// Orders a folder's entries as the keys they hold are ordered: a folder's
    /// keys go on past its name with a <c>/</c>, which sorts after <c>.</c>
    /// and <c>-</c> and before every digit and letter, so a folder sorts as
    /// its name and a <c>/</c> would.
    /// </summary>
    private static int InKeyOrder(FolderEntry left, FolderEntry right)
    {
        var common = Math.Min(left.Name.Length, right.Name.Length);
        var order = left.Name.AsSpan(0, common).SequenceCompareTo(right.Name.AsSpan(0, common));
        if (order != 0)
        {
            return order;
        }

        var leftNext = left.Name.Length > common ? left.Name[common] : left.IsFolder ? '/' : '\0';
        var rightNext = right.Name.Length > common ? right.Name[common] : right.IsFolder ? '/' : '\0';
        return leftNext.CompareTo(rightNext);
    }

    /// <summary>One entry of a folder the walk has read.</summary>
    /// <param name="Name">The entry's name.</param>
    /// <param name="IsFolder">Whether the entry is a folder, a link to one included.</param>
    /// <param name="IsReparsePoint">Whether the entry carries the reparse-point attribute, as a link does.</param>
    /// <param name="Length">The file's length, zero for a folder.</param>
    private readonly record struct FolderEntry(string Name, bool IsFolder, bool IsReparsePoint, long Length);

    /// <summary>A folder the walk is inside: its entries in key order, and the next to take.</summary>
    private sealed class Folder(string path, string keyPrefix, FolderEntry[] entries)
    {
        public string Path { get; } = path;

        public string KeyPrefix { get; } = keyPrefix;

        public FolderEntry[] Entries { get; } = entries;

        public int Next { get; set; }
    }

    /// <inheritdoc />
    public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(conditions);
        FallbackPlan.Domain.Diagnostics.EngineDiagnostics.StoreRequests.Add(1, new KeyValuePair<string, object?>("operation", "delete"));
        cancellationToken.ThrowIfCancellationRequested();

        var path = ResolvePath(key);

        if (!File.Exists(path))
        {
            return ValueTask.FromResult(new DeleteResult(DeleteOutcome.NotFound));
        }

        File.Delete(path);
        Log.ObjectDeleted(_log, key);

        return ValueTask.FromResult(new DeleteResult(DeleteOutcome.Deleted));
    }

    /// <summary>
    /// The deepest directory a prefix fully names, as a filesystem path under
    /// the root; the store root when the prefix names none.
    /// </summary>
    /// <remarks>
    /// Only components the prefix <em>completes</em> — those followed by a
    /// <c>/</c> — can narrow the walk: a prefix ending mid-component names a
    /// filename fragment, not a directory, and its parent is as deep as the
    /// walk may start. Anything the prefix cannot be proven to sit under
    /// falls back to the store root, so narrowing can only ever visit fewer
    /// files, never fewer matches.
    /// </remarks>
    private string ResolvePrefixRoot(ObjectPrefix prefix)
    {
        var value = prefix.Value;
        var lastSeparator = value.LastIndexOf('/');

        if (lastSeparator <= 0)
        {
            return _root;
        }

        var directoryPart = value[..lastSeparator];

        // The grammar admits '.' and '-', so ".." is spellable and traversal
        // has to be refused rather than assumed away — the same rule
        // ResolvePath applies to keys.
        var candidate = Path.GetFullPath(Path.Combine(
            _root, directoryPart.Replace('/', Path.DirectorySeparatorChar)));

        return candidate.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? candidate
            : _root;
    }

    /// <summary>
    /// Maps a key to a filesystem path with defence in depth: the grammar
    /// makes traversal unconstructible, the resolved path is verified to stay
    /// under the root, and any symlinked directory component inside the root
    /// refuses the operation — a symlink planted in an attacker-influenced
    /// repository path must not redirect writes elsewhere.
    /// </summary>
    private string ResolvePath(ObjectKey key)
    {
        if (key.Value.Length == 0)
        {
            throw new ArgumentException(Strings.LocalFileSystemObjectStore_ObjectKeyEmpty, nameof(key));
        }

        var path = Path.GetFullPath(Path.Combine(
            _root,
            key.Value.Replace('/', Path.DirectorySeparatorChar)));

        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new IOException(Strings.FormatLocalFileSystemObjectStore_KeyResolvesOutsideStoreRoot(key));
        }

        // Walk every ancestor up to the root, not stopping at levels that do
        // not exist yet: the symlinked component may sit above a directory the
        // put would otherwise create through it.
        //
        // Only a folder carrying the reparse-point attribute is asked for its
        // link. A link always carries it (a Unix symlink is reported with it
        // too), and a FAT or exFAT folder never can: that volume refuses the
        // call that asks for the link as a function it lacks, and
        // ResolveLinkTarget throws on the refusal where NTFS answers "none".
        var directory = Path.GetDirectoryName(path);
        while (directory is not null && directory.Length > _root.Length)
        {
            if (Directory.Exists(directory) &&
                File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint) &&
                Directory.ResolveLinkTarget(directory, returnFinalTarget: false) is not null)
            {
                throw new IOException(Strings.FormatLocalFileSystemObjectStore_RefusingTraverseSymlinkedDirectoryInside(directory));
            }

            directory = Path.GetDirectoryName(directory);
        }

        return path;
    }

    /// <summary>
    /// A read-only view over an underlying stream, bounded to a byte budget —
    /// the shape of a ranged read.
    /// </summary>
    private sealed class BoundedReadStream : Stream
    {
        private readonly Stream _inner;
        private long _remaining;

        internal BoundedReadStream(Stream inner, long length)
        {
            _inner = inner;
            _remaining = length;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining == 0)
            {
                return 0;
            }

            var read = _inner.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
            _remaining -= read;

            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining == 0)
            {
                return 0;
            }

            var read = await _inner.ReadAsync(
                buffer[..(int)Math.Min(buffer.Length, _remaining)],
                cancellationToken).ConfigureAwait(false);
            _remaining -= read;

            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
