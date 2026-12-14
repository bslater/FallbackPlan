using Bodu;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Manifests;
using Microsoft.Win32.SafeHandles;
using FallbackPlan.Filesystem.Local.Resources;
using FallbackPlan.Domain.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// The cross-platform local filesystem source (architecture 06 §1–§3;
/// phase-1 wave S): streaming depth-first traversal in ascending raw-name
/// byte order, stable identity where the platform provides one, the
/// metadata matrix captured with degrade-and-report semantics, rules-v1
/// pruning, mount-boundary detection, and per-path failures collected as
/// error-manifest material — an unreadable file is an entry in the error
/// manifest, never a failed backup.
/// </summary>
/// <remarks>
/// Memory is bounded by tree depth and the widest single directory (its
/// sorted child list), never by file count. Symlinks are never followed.
/// Windows-specific capture (alternate streams, security descriptors) is
/// implemented here and exercised by the CI matrix.
/// </remarks>
public sealed class LocalFileSystemSource(ILogger? logger = null) : IFileSystemSource
{
    /// <summary>
    /// The inode number of the folder a Btrfs volume snapshot holds where a
    /// subvolume was nested in the one it copies: an empty placeholder, which
    /// no inode of a subvolume's own ever numbers.
    /// </summary>
    private const ulong NestedSubvolumePlaceholder = 2;

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>
    /// Marks the stat of each entry it names, by its path relative to the
    /// scanned root, as macOS marks a file a provider keeps dataless. No
    /// runner has such a provider. Set it in the flow whose scan it is for;
    /// null, the production value, marks nothing.
    /// </summary>
    internal static Func<string, bool>? MarkedDataless
    {
        get => MarkedDatalessInFlow.Value;
        set => MarkedDatalessInFlow.Value = value;
    }

    private static readonly AsyncLocal<Func<string, bool>?> MarkedDatalessInFlow = new();

    /// <summary>
    /// What listing each folder it names raises instead, by the folder's path
    /// relative to the scanned root, as a provider that does not answer, or
    /// an account that may not list it, refuses it. No runner has such a
    /// provider. Set it in the flow whose scan it is for; null, the
    /// production value, refuses nothing.
    /// </summary>
    internal static Func<string, Exception?>? ListingRefused
    {
        get => ListingRefusedInFlow.Value;
        set => ListingRefusedInFlow.Value = value;
    }

    private static readonly AsyncLocal<Func<string, Exception?>?> ListingRefusedInFlow = new();

    /// <inheritdoc />
    /// <remarks>
    /// The filesystem's name is that of the volume <see cref="DescribeVolume"/>
    /// finds: on Linux the mount holding the root by whole path components,
    /// its links resolved; on Windows the volume mounted at the root's volume
    /// mount point; on macOS the volume <c>statfs</c> names.
    /// </remarks>
    public SourceFilesystemInfo Probe(string rootPath)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(rootPath);
        var full = Path.GetFullPath(rootPath);

        if (OperatingSystem.IsWindows())
        {
            var name = WindowsVolumes.FileSystemOf(full);
            return new SourceFilesystemInfo(
                CaseSensitive: false, SupportsSparse: name == "ntfs", Name: name,
                MaxPathBytes: 32_767 * 2, MaxComponentBytes: 255 * 2, ReservedNames: true);
        }

        var fsName = OperatingSystem.IsMacOS() ? MacVolumes.FileSystemOf(full) : LinuxVolumes.FileSystemOf(full);
        var sparse = fsName is "ext4" or "xfs" or "btrfs" or "zfs" or "apfs" or "tmpfs" or "overlay";

        return new SourceFilesystemInfo(
            CaseSensitive: !OperatingSystem.IsMacOS(),
            SupportsSparse: sparse,
            Name: fsName,
            MaxPathBytes: 4096,
            MaxComponentBytes: 255,
            ReservedNames: false);
    }

    /// <inheritdoc />
    public VolumeDescription DescribeVolume(string rootPath)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(rootPath);
        var full = Path.GetFullPath(rootPath);

        if (OperatingSystem.IsWindows())
        {
            return WindowsVolumes.Describe(full);
        }

        return OperatingSystem.IsMacOS() ? MacVolumes.Describe(full) : LinuxVolumes.Describe(full);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ScanEvent> ScanAsync(
        string rootPath, ScanOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(rootPath);
        ThrowHelper.ThrowIfNull(options);

        var full = Path.GetFullPath(rootPath);

        // Before a single attribute is read: a disguised placeholder would
        // look local, and be read, and so downloaded (ADR-0185 Amendment 4).
        if (OperatingSystem.IsWindows())
        {
            WindowsInterop.ExposePlaceholders();
        }

        // The root's own descriptor, from which every descent below is taken.
        // Null on Windows, and on a POSIX root that cannot be opened as a
        // directory without following a link — both fall back to the
        // path-based walk, which is what this platform has always done.
        using var root = PosixDirectoryScope.TryOpenRoot(full);

        if (!(root is not null && root.TryStatSelf(out var rootStat)) &&
            (!TryStat(full, out rootStat) || !rootStat.IsDirectory))
        {
            throw new DirectoryNotFoundException(Strings.FormatLocalFileSystemSource_NotScannableDirectory(rootPath));
        }

        var elsewhere = ReadElsewhere.Of(options.DeclaredRoot, full, rootStat.Device, this);
        var rootEntry = BuildEntry(full, relativePath: "", "/"u8.ToArray(), rootStat, options, root, naming: elsewhere?.Naming);

        Log.ScanningRoot(_logger, new LogPath(full));
        var files = 0;
        var directories = 0;
        var failures = 0;

        yield return new ScanEvent.EnterDirectory(rootEntry);
        await foreach (var scanEvent in WalkAsync(full, root, "", rootStat.Device, elsewhere, options, listedAlready: null, cancellationToken)
            .ConfigureAwait(false))
        {
            switch (scanEvent)
            {
                case ScanEvent.Leaf: files++; break;
                case ScanEvent.EnterDirectory: directories++; break;
                case ScanEvent.Failure: failures++; break;
                default: break;
            }

            yield return scanEvent;
        }

        yield return new ScanEvent.LeaveDirectory(rootEntry);
        Log.ScanComplete(_logger, new LogPath(full), files, directories, failures);
    }

    private async IAsyncEnumerable<ScanEvent> WalkAsync(
        string directory,
        PosixDirectoryScope? scope,
        string relativePrefix,
        ulong rootDevice,
        ReadElsewhere? elsewhere,
        ScanOptions options,
        List<(string Name, byte[] NameBytes, string FullPath)>? listedAlready,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<(string Name, byte[] NameBytes, string FullPath)> children = [];
        ScanFailure? listingFailure = null;
        try
        {
            children = listedAlready ?? ListChildren(directory, scope, relativePrefix);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            listingFailure = new ScanFailure(
                relativePrefix,
                exception is UnauthorizedAccessException ? CaptureFailureReason.Permission : CaptureFailureReason.IoError,
                exception.Message);
        }

        if (listingFailure is not null)
        {
            Log.ListingFailed(_logger, new LogPath(directory), listingFailure.Detail);
            yield return new ScanEvent.Failure(listingFailure);
            yield break;
        }

        // Ascending raw-name-byte order (06 §5): the tree writer needs it,
        // and doing it here makes the whole scan deterministic.
        children.Sort((left, right) => left.NameBytes.AsSpan().SequenceCompareTo(right.NameBytes));

        foreach (var (name, nameBytes, fullPath) in children)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativePath = relativePrefix.Length == 0 ? name : relativePrefix + "/" + name;

            // The name the host gave us back is not the name on disk. Storing
            // it would put a file in the repository under a name it does not
            // have — and on POSIX the substituted path does not open the file
            // either, so the entry would look captured while its content was
            // never read. Reported, not guessed at (06 §4.3).
            if (!RoundTrips(name, nameBytes))
            {
                Log.EntryFailed(
                    _logger, new LogPath(relativePath), new LogLabel("the name has no faithful UTF-8 representation"));
                yield return new ScanEvent.Failure(new ScanFailure(
                    relativePath,
                    CaptureFailureReason.NameNotRepresentable,
                    "The entry's name has no faithful representation in both the host's string form "
                    + "and UTF-8, so capturing it would store a name the file does not have."));
                continue;
            }

            var rulesSubject = options.SubjectPrefix is null
                ? relativePath.Normalize(NormalizationForm.FormC)
                : options.SubjectPrefix + "/" + relativePath.Normalize(NormalizationForm.FormC);

            if (options.Rules?.IsExcluded(rulesSubject) == true)
            {
                continue; // pruned by policy — not a failure, not an error-manifest entry (06 §8)
            }

            // Handle-relative where the platform allows it: the name never
            // becomes a path, so nothing can be substituted underneath it.
            var stated = scope is not null
                ? scope.TryStat(nameBytes, out var stat)
                : TryStat(fullPath, out stat);

            if (!stated)
            {
                Log.EntryFailed(_logger, new LogPath(relativePath), new LogLabel("vanished between listing and stat"));
                yield return new ScanEvent.Failure(new ScanFailure(
                    relativePath, CaptureFailureReason.NotFound, "The entry vanished between listing and stat."));
                continue;
            }

            if (MarkedDataless?.Invoke(relativePath) == true)
            {
                stat = stat with { Dataless = true };
            }

            if (stat.IsDirectory && elsewhere is not null && DeclaredBeyond(elsewhere, relativePath, stat, out var declaredStat))
            {
                ScanEntry? nested = null;
                ScanFailure? nestedFailure = null;
                try
                {
                    nested = BeyondTheRoot(elsewhere, fullPath, relativePath, nameBytes, stat, declaredStat, options);
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
                {
                    nestedFailure = ToFailure(relativePath, exception);
                }

                if (nested is null)
                {
                    yield return new ScanEvent.Failure(nestedFailure!);
                    continue;
                }

                yield return new ScanEvent.EnterDirectory(nested);
                yield return new ScanEvent.LeaveDirectory(nested);
                continue;
            }

            if (stat.IsDirectory)
            {
                using var childScope = scope?.TryOpenChild(nameBytes);

                // The stat is re-taken from the descriptor once it is open.
                // Between the listing stat and the open, the name could have
                // been repointed; the descriptor is what the walk descends
                // into, so the descriptor is what must be described.
                if (childScope is not null && childScope.TryStatSelf(out var opened))
                {
                    stat = MarkedDataless?.Invoke(relativePath) == true ? opened with { Dataless = true } : opened;
                }
                else if (scope is not null)
                {
                    yield return new ScanEvent.Failure(new ScanFailure(
                        relativePath,
                        CaptureFailureReason.Permission,
                        "The directory could not be opened without following a link."));
                    continue;
                }

                ScanEntry? directoryEntry = null;
                ScanFailure? directoryFailure = null;
                try
                {
                    directoryEntry = BuildEntry(
                        fullPath, relativePath, nameBytes, stat, options, childScope, naming: elsewhere?.Naming);
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
                {
                    directoryFailure = ToFailure(relativePath, exception);
                }

                if (directoryEntry is null)
                {
                    yield return new ScanEvent.Failure(directoryFailure ?? new ScanFailure(
                        relativePath, CaptureFailureReason.IoError, "The entry could not be captured."));
                    continue;
                }

                if (!options.CrossMountBoundaries && stat.Device != rootDevice)
                {
                    // Stop at the boundary and say so (architecture 06 §1) —
                    // the directory appears, its contents do not.
                    var boundary = directoryEntry with
                    {
                        Diagnostics = [.. directoryEntry.Diagnostics, "mount-boundary: " + Probe(fullPath).Name],
                    };
                    yield return new ScanEvent.EnterDirectory(boundary);
                    yield return new ScanEvent.LeaveDirectory(boundary);
                    continue;
                }

                if (options.Rules?.MayDescend(rulesSubject) == false)
                {
                    Log.Excluded(_logger, new LogPath(relativePath));
                    continue;
                }

                // As the snapshot spells the folder, which the rules' subject
                // does not: that is normalised, and a tree keeps the name as found.
                if (options.Unchanged?.Invoke(
                        options.SubjectPrefix is null ? relativePath : options.SubjectPrefix + "/" + relativePath) == true)
                {
                    yield return new ScanEvent.UnchangedDirectory(directoryEntry);
                    continue;
                }

                // A folder its provider holds is listed before it is entered:
                // listing it asks the provider for its names, and where they
                // do not come the run keeps the tree it held before rather
                // than an empty folder (ADR-0185 Amendment 6). A folder the
                // account may not list is the account's, and is entered and
                // fails as any other. Once a provider has failed in the run,
                // none is asked: it would wait out the same time-out again
                // (ADR-0185 Amendment 7).
                List<(string Name, byte[] NameBytes, string FullPath)>? listed = null;
                if (stat.Dataless || MetadataRules.IsOnlineOnly(directoryEntry.Metadata.FileAttributes))
                {
                    if (options.ProviderFailedEarlier?.Invoke() == true)
                    {
                        yield return new ScanEvent.UnaskedDirectory(directoryEntry);
                        continue;
                    }

                    ScanFailure? unlisted = null;
                    try
                    {
                        listed = ListChildren(fullPath, childScope, relativePath);
                    }
                    catch (IOException exception)
                    {
                        unlisted = new ScanFailure(relativePath, CaptureFailureReason.IoError, exception.Message);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Listed again as it is entered, and failed there.
                    }

                    if (unlisted is not null)
                    {
                        Log.ListingFailed(_logger, new LogPath(fullPath), unlisted.Detail);
                        yield return new ScanEvent.UnlistedDirectory(directoryEntry, unlisted);
                        continue;
                    }
                }

                Log.EnteringDirectory(_logger, new LogPath(relativePath));
                yield return new ScanEvent.EnterDirectory(directoryEntry);
                await foreach (var scanEvent in WalkAsync(
                    fullPath, childScope, relativePath, rootDevice, elsewhere, options, listed, cancellationToken).ConfigureAwait(false))
                {
                    yield return scanEvent;
                }

                yield return new ScanEvent.LeaveDirectory(directoryEntry);
                continue;
            }

            // A regular file is opened here and read from the handle. Anything
            // else — a link, a FIFO, a device — is described from its stat and
            // never opened: opening it would follow, block, or touch hardware,
            // and none of them carries content this format stores. Nor is a
            // dataless file: opening it can ask its provider for the content,
            // which is fetched only where the run reads it (ADR-0185
            // Amendment 5).
            var opens = scope is not null && stat.IsRegularFile && !stat.Dataless;
            using var content = opens ? scope!.TryOpenContent(nameBytes) : null;

            if (opens)
            {
                if (content is null || content.IsInvalid)
                {
                    yield return new ScanEvent.Failure(new ScanFailure(
                        relativePath,
                        CaptureFailureReason.Permission,
                        "The file could not be opened without following a link."));
                    continue;
                }

                // Same reasoning as the directory case, and it matters more:
                // this stat describes the bytes that will actually be read.
                if (PosixDirectoryScope.StatHandle((int)content.DangerousGetHandle(), out var openedFile))
                {
                    stat = openedFile;
                }
            }

            ScanEntry? entry = null;
            ScanFailure? entryFailure = null;
            try
            {
                entry = BuildEntry(fullPath, relativePath, nameBytes, stat, options, scope, nameBytes, content, elsewhere?.Naming);

                // An online-only file's content is on no volume here, so no
                // volume snapshot holds it, and a shadow copy's read of one is
                // refused as a read-only volume's. It is opened, revalidated
                // and freed where it is declared; revalidation holds what is
                // read there to what the volume snapshot says of the file
                // (ADR-0072 Amendment 13).
                if (elsewhere is { } readElsewhere && entry.OnlineOnly)
                {
                    entry = entry with
                    {
                        FullPath = Path.GetFullPath(Path.Join(readElsewhere.Declared, relativePath)),
                        ReadDevice = null,
                    };
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                entryFailure = ToFailure(relativePath, exception);
            }

            yield return entry is null
                ? new ScanEvent.Failure(entryFailure ?? new ScanFailure(
                    relativePath, CaptureFailureReason.IoError, "The entry could not be captured."))
                : new ScanEvent.Leaf(entry);
        }
    }

    /// <summary>
    /// Whether a folder a walk reads through a volume snapshot is one the
    /// declared tree holds beyond the root's volume, which a live walk stops at:
    /// another volume mounted over it where it is declared (ADR-0072
    /// Amendment 16), or the placeholder a Btrfs volume snapshot holds where a
    /// subvolume was nested in the one it copies (Amendment 4). Its stat where
    /// it is declared comes out as <c>declared</c>, a folder's, or default
    /// where the declared tree holds no folder there.
    /// </summary>
    /// <remarks>
    /// A volume snapshot copies one volume, so what it holds there is the
    /// folder the mount covers, which no live walk sees. Only a walk that
    /// names the device it reads can tell; its names are what the declared
    /// root's device is compared with. It stops there even where
    /// <see cref="ScanOptions.CrossMountBoundaries"/> would carry a live walk
    /// on, since the volume snapshot holds nothing of the volume mounted there.
    /// </remarks>
    private static bool DeclaredBeyond(ReadElsewhere elsewhere, string relativePath, in StatResult stat, out StatResult declared)
    {
        declared = default;
        var placeholder = elsewhere.Placeholders && stat.FileId == NestedSubvolumePlaceholder;
        if (!placeholder && elsewhere.Naming is null)
        {
            return false;
        }

        var lives = TryStat(Path.Join(elsewhere.Declared, relativePath), out var live) && live.IsDirectory;
        if (lives)
        {
            declared = live;
        }

        return placeholder || lives && live.Device != elsewhere.Naming!.Value.Declared;
    }

    /// <summary>
    /// What a walk through a volume snapshot records of a folder the declared
    /// tree holds beyond the root's volume: the folder as the declared tree
    /// holds it, from its own stat there, with the boundary and nothing
    /// beneath, which is what a live walk records (ADR-0072 Amendments 4
    /// and 16). A Btrfs placeholder's own metadata is made up as it is looked
    /// up, another time for each volume snapshot.
    /// </summary>
    /// <remarks>
    /// Where the declared tree no longer holds a folder there, the placeholder
    /// itself is recorded at the boundary: the volume snapshot held a nested
    /// subvolume there, and nothing of it.
    /// </remarks>
    private ScanEntry BeyondTheRoot(
        ReadElsewhere elsewhere,
        string fullPath,
        string relativePath,
        byte[] nameBytes,
        StatResult placeholder,
        StatResult declared,
        ScanOptions options)
    {
        var entry = declared.IsDirectory
            ? BuildEntry(Path.Join(elsewhere.Declared, relativePath), relativePath, nameBytes, declared, options)
            : BuildEntry(fullPath, relativePath, nameBytes, placeholder, options, naming: elsewhere.Naming);
        return entry with { Diagnostics = [.. entry.Diagnostics, "mount-boundary: " + Probe(entry.FullPath).Name] };
    }

    private static ScanFailure ToFailure(string relativePath, Exception exception) => new(
        relativePath,
        exception is UnauthorizedAccessException ? CaptureFailureReason.Permission : CaptureFailureReason.IoError,
        exception.Message);

    /// <summary>
    /// Lists one directory's children, taking each name's bytes from the
    /// filesystem rather than from a decoded string (06 §4.3).
    /// </summary>
    /// <remarks>
    /// On POSIX this is <c>readdir</c>. The managed enumeration hands back
    /// <see cref="string"/>, and a name that is not valid UTF-8 has already
    /// been destroyed by the time it arrives — decoded to U+FFFD, and
    /// re-encoding gives bytes that are not the ones on disk and do not open
    /// the file.
    /// </remarks>
    /// <remarks>
    /// On Windows a name is UTF-16, so the managed enumeration is the source
    /// there. Its UTF-8 encoding is exact for every name **except** one
    /// containing an unpaired surrogate, which has no UTF-8 encoding at all —
    /// <see cref="RoundTrips"/> is what catches those, and it has to look at
    /// the string rather than the bytes, because the substitution happens
    /// during the encode.
    /// </remarks>
    private static List<(string Name, byte[] NameBytes, string FullPath)> ListChildren(
        string directory, PosixDirectoryScope? scope, string relativePath)
    {
        if (ListingRefused?.Invoke(relativePath) is { } refused)
        {
            throw refused;
        }

        // From the descriptor when the walk holds one: the directory being
        // listed is then the directory that was descended into, not whatever
        // the path names now.
        if (scope is not null && scope.TryListNames(out var fromHandle))
        {
            return [.. fromHandle.Select(bytes => (
                Name: Encoding.UTF8.GetString(bytes),
                NameBytes: bytes,
                FullPath: Path.Combine(directory, Encoding.UTF8.GetString(bytes))))];
        }

        if (PosixDirectory.IsSupported && PosixDirectory.TryReadNames(directory, out var rawNames))
        {
            return rawNames
                .Select(bytes => (
                    Name: Encoding.UTF8.GetString(bytes),
                    NameBytes: bytes,
                    FullPath: Path.Combine(directory, Encoding.UTF8.GetString(bytes))))
                .ToList();
        }

        return Directory.EnumerateFileSystemEntries(directory)
            .Select(path => (Name: Path.GetFileName(path), Path: path))
            .Select(child => (child.Name, Encoding.UTF8.GetBytes(child.Name), child.Path))
            .ToList();
    }

    /// <summary>Whether a name survives conversion between the two forms unchanged.</summary>
    /// <param name="name">The name as a host string.</param>
    /// <param name="nameBytes">The name as bytes.</param>
    /// <returns><see langword="true"/> when neither conversion loses anything.</returns>
    /// <remarks>
    /// <b>Both directions are checked, and each catches a different platform.</b>
    /// On POSIX the bytes are authoritative and the string is derived, so the
    /// bytes-first check is the one that bites: an invalid UTF-8 sequence
    /// decodes to U+FFFD and re-encodes to something else. On Windows the
    /// string is authoritative and the bytes are derived, so that check is
    /// trivially true and would have passed an unpaired surrogate straight
    /// through — the substitution has already happened by the time the bytes
    /// exist. The string-first check is what refuses it (06 §4.3).
    /// </remarks>
    private static bool RoundTrips(string name, ReadOnlySpan<byte> nameBytes) =>
        Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(nameBytes)).AsSpan().SequenceEqual(nameBytes)
        && string.Equals(
            Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)), name, StringComparison.Ordinal);

    /// <summary>
    /// Builds one entry from what is already open.
    /// </summary>
    /// <param name="fullPath">The reconstructed path, for the calls that still need one.</param>
    /// <param name="relativePath">The rules-and-trees path.</param>
    /// <param name="nameBytes">The final component's raw bytes.</param>
    /// <param name="stat">The stat taken from the handle where there is one.</param>
    /// <param name="options">Scanner switches.</param>
    /// <param name="scope">
    /// For a directory, its own open scope; for a leaf, its parent's — which
    /// is what <c>readlinkat</c> resolves the link name against.
    /// </param>
    /// <param name="nameInScope">The leaf's name within <paramref name="scope"/>; null for a directory.</param>
    /// <param name="content">An open handle on a regular file's content.</param>
    /// <param name="naming">How a walk through a volume snapshot names the device it reads; null names it as read.</param>
    private static ScanEntry BuildEntry(
        string fullPath,
        string relativePath,
        byte[] nameBytes,
        StatResult stat,
        ScanOptions options,
        PosixDirectoryScope? scope = null,
        byte[]? nameInScope = null,
        SafeFileHandle? content = null,
        DeviceNaming? naming = null)
    {
        var kind = stat switch
        {
            { IsDirectory: true } => ScanEntryKind.Directory,
            { IsRegularFile: true } => ScanEntryKind.File,
            { IsSymlink: true } => ScanEntryKind.Symlink,
            _ => ScanEntryKind.Special,
        };

        var diagnostics = new List<string>();
        if (kind == ScanEntryKind.Special)
        {
            diagnostics.Add("special-kind: " + stat switch
            {
                { IsFifo: true } => "fifo",
                { IsSocket: true } => "socket",
                { IsCharDevice: true } => "chardev",
                { IsBlockDevice: true } => "blockdev",
                _ => "unknown",
            });

            if (stat.IsCharDevice || stat.IsBlockDevice)
            {
                diagnostics.Add(string.Create(
                    CultureInfo.InvariantCulture, $"device: {stat.RdevMajor},{stat.RdevMinor}"));
            }
        }

        // A folder's are named too, though a tree carries no diagnostics:
        // publication keeps them in the tree's metadata from format 6, and
        // below it they are written nowhere (ADR-0180 Amendment 3).
        if (MetadataRules.FileFlagsDiagnostic(stat.Flags) is { } flags)
        {
            diagnostics.Add(flags);
        }

        // Extended attributes come off the descriptor when there is one — the
        // same object the content came from, rather than whatever the path
        // resolves to by the time they are read.
        var metadataDescriptor = content is { IsInvalid: false }
            ? (int)content.DangerousGetHandle()
            : nameInScope is null && scope is not null ? scope.Descriptor : -1;

        var metadata = CaptureMetadata(fullPath, stat, options, metadataDescriptor);
        var onlineOnly = kind == ScanEntryKind.File && (MetadataRules.IsOnlineOnly(metadata.FileAttributes) || stat.Dataless);

        ReadOnlyMemory<byte>? linkTarget = null;
        if (kind == ScanEntryKind.Symlink)
        {
            // A link target is a byte string under the same rules as a name,
            // so it is read as bytes where the platform allows: one that is
            // not valid UTF-8 would otherwise be recorded as a target that
            // does not point where the link points.
            if (scope is not null && nameInScope is not null && scope.ReadLink(nameInScope) is { } target)
            {
                linkTarget = target;
            }
            else
            {
                // A directory junction is a link too, and its target lives on
                // DirectoryInfo rather than FileInfo. Reading it through the
                // wrong one returns null, which would record a link with no
                // target.
                FileSystemInfo info = Directory.Exists(fullPath)
                    ? new DirectoryInfo(fullPath)
                    : new FileInfo(fullPath);

                if (info.LinkTarget is { } managed)
                {
                    linkTarget = Encoding.UTF8.GetBytes(managed);
                }

                if (MetadataRules.LinkFormDiagnostic(ReparsePoints.FormOf(stat.ReparseTag, info.LinkTarget)) is { } form)
                {
                    diagnostics.Add(form);
                }
            }
        }

        var name = Encoding.UTF8.GetString(nameBytes);
        var normalisation = name.IsNormalized(NormalizationForm.FormC)
            ? NameNormalisation.Nfc
            : name.IsNormalized(NormalizationForm.FormD) ? NameNormalisation.Nfd : NameNormalisation.Unknown;

        return new ScanEntry
        {
            RelativePath = relativePath,
            NameBytes = nameBytes,
            NameNormalisation = normalisation,
            Kind = kind,
            Length = kind == ScanEntryKind.File ? stat.Size : 0,
            Identity = new ScanIdentity(naming?.Name(stat.Device) ?? stat.Device, stat.FileId, stat.LinkCount),
            ReadDevice = naming is { } renamed && stat.Device == renamed.Read ? stat.Device : null,
            Metadata = metadata,
            LinkTarget = linkTarget,
            // The probe opens the file when its holes are asked for, and an
            // online-only one has no holes on this device to find.
            SparseExtents = kind == ScanEntryKind.File && !onlineOnly
                ? SparseProbe.FindHoles(fullPath, stat.Size)
                : [],
            AlternateStreamNames = kind == ScanEntryKind.File && options.CaptureAlternateStreams && OperatingSystem.IsWindows()
                ? WindowsInterop.ListAlternateStreams(fullPath)
                : [],
            Diagnostics = diagnostics,
            FullPath = fullPath,
            ContentHandle = content,
            OnlineOnly = onlineOnly,
        };
    }

    private static EntryMetadata CaptureMetadata(
        string fullPath, StatResult stat, ScanOptions options, int descriptor)
    {
        var xattrs = new List<ExtendedAttributeEntry>();
        if (options.CaptureExtendedAttributes && !OperatingSystem.IsWindows())
        {
            var names = descriptor >= 0
                ? OperatingSystem.IsMacOS()
                    ? DarwinInterop.ListXattrNamesAt(descriptor)
                    : LinuxInterop.ListXattrNamesAt(descriptor)
                : OperatingSystem.IsMacOS()
                    ? DarwinInterop.ListXattrNames(fullPath)
                    : LinuxInterop.ListXattrNames(fullPath);

            foreach (var name in names)
            {
                var value = descriptor >= 0
                    ? OperatingSystem.IsMacOS()
                        ? DarwinInterop.GetXattrAt(descriptor, name)
                        : LinuxInterop.GetXattrAt(descriptor, name)
                    : OperatingSystem.IsMacOS()
                        ? DarwinInterop.GetXattr(fullPath, name)
                        : LinuxInterop.GetXattr(fullPath, name);

                if (value is not null)
                {
                    xattrs.Add(new ExtendedAttributeEntry(Encoding.UTF8.GetBytes(name), value));
                }
            }
        }

        return new EntryMetadata
        {
            ModifiedAt = stat.ModifiedAtMs,
            CreatedAt = stat.CreatedAtMs,
            AccessedAt = stat.AccessedAtMs,
            PosixMode = OperatingSystem.IsWindows() ? null : stat.PermissionBits,
            OwnerName = OperatingSystem.IsWindows() ? null : PosixNames.UserName(stat.Uid),
            GroupName = OperatingSystem.IsWindows() ? null : PosixNames.GroupName(stat.Gid),
            // Typed as the field is: an array-typed conditional turns a null
            // array into an empty descriptor, which 06 §4.1 key 7 does not
            // allow, and every entry captured where none was read carried one.
            WindowsSecurityDescriptor =
                OperatingSystem.IsWindows() && options.CaptureSecurityDescriptors
                    && WindowsInterop.GetSecurityDescriptor(fullPath, link: stat.IsSymlink) is { Length: > 0 } securityDescriptor
                    ? securityDescriptor
                    : (ReadOnlyMemory<byte>?)null,
            ExtendedAttributes = xattrs,
            FileAttributes = OperatingSystem.IsWindows()
                ? (uint)File.GetAttributes(fullPath)
                : null,
        };
    }

    /// <inheritdoc />
    public ulong? DeviceOf(string path) => TryStat(path, out var stat) ? stat.Device : null;

    /// <inheritdoc />
    /// <remarks>
    /// By <c>getpwuid</c> and <c>getgrgid</c>, asked afresh each time, so an
    /// account renamed since the last walk is named as it is now. Windows
    /// names no account by a number.
    /// </remarks>
    public string? NameAccount(AccountNameKind kind, uint number) =>
        OperatingSystem.IsWindows()
            ? null
            : kind switch
            {
                AccountNameKind.LinuxAccount => PosixNames.UserNameIfUtf8(number),
                AccountNameKind.LinuxGroup => PosixNames.GroupNameIfUtf8(number),
                _ => null,
            };

    /// <inheritdoc />
    /// <remarks>
    /// On Windows by <c>LookupAccountSidW</c>, asked afresh each time, and
    /// the machine's own told from a domain's by the account domain the
    /// machine's local security authority reports. Elsewhere no account is
    /// named by a SID.
    /// </remarks>
    public AccountName? NameAccount(ReadOnlySpan<byte> sid) =>
        OperatingSystem.IsWindows() ? WindowsAccountNames.Name(sid) : null;

    /// <inheritdoc />
    /// <remarks>
    /// Only Windows frees one. macOS names a dataless file online-only too,
    /// but evicts it again only through its provider's own interface, which
    /// nothing here calls (ADR-0185 Amendment 5).
    /// </remarks>
    public string? FreeAgain(ScanEntry entry)
    {
        ThrowHelper.ThrowIfNull(entry);
        return OperatingSystem.IsWindows() ? WindowsInterop.FreeAgain(entry.FullPath) : null;
    }

    /// <summary>
    /// The revalidation stat (architecture 06 §1): size, mtime, identity —
    /// compared before and after a read to detect mid-read change.
    /// </summary>
    public static bool TryStat(string path, out StatResult result)
    {
        if (OperatingSystem.IsWindows())
        {
            return TryStatWindows(path, out result);
        }

        return OperatingSystem.IsMacOS()
            ? DarwinInterop.TryStat(path, out result)
            : LinuxInterop.TryStat(path, out result);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool TryStatWindows(string path, out StatResult result)
    {
        result = default;
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists)
        {
            return false;
        }

        if (!WindowsInterop.TryGetIdentity(path, out var device, out var fileId, out var links))
        {
            device = 0;
            fileId = 0;
            links = 1;
        }

        var attributes = info.Attributes;

        // Only a reparse point's tag says whether it is a link or a file a
        // filter keeps, as deduplication does; read as a link,
        // such a file's content was never captured.
        var tag = (attributes & FileAttributes.ReparsePoint) != 0 ? WindowsInterop.ReparseTagOf(path) : null;
        var mode = ReparsePoints.ModeOf(attributes, tag);

        result = new StatResult(
            Device: device,
            FileId: fileId,
            LinkCount: links,
            Mode: mode,
            Uid: 0,
            Gid: 0,
            Size: info is FileInfo file && (attributes & FileAttributes.Directory) == 0 ? file.Length : 0,
            ModifiedAtMs: ToMilliseconds(info.LastWriteTimeUtc),
            CreatedAtMs: ToMilliseconds(info.CreationTimeUtc),
            AccessedAtMs: ToMilliseconds(info.LastAccessTimeUtc),
            RdevMajor: 0,
            RdevMinor: 0,
            ReparseTag: tag);
        return true;
    }

    /// <summary>
    /// A UTC instant as Unix milliseconds, or <see langword="null"/> when the
    /// epoch cannot express it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The guard is the whole method. <see cref="StatResult.ModifiedAtMs"/> is
    /// unsigned, so a pre-1970 timestamp has no representation — and an
    /// unchecked cast of the negative <see cref="long"/> does not fail, it
    /// wraps to roughly 1.8 × 10¹⁹ and sorts after every real file. That is
    /// reachable rather than theoretical: a Windows <c>FILETIME</c> of zero
    /// reads as 1601, and files off old media or out of old archives carry
    /// pre-epoch dates routinely.
    /// </para>
    /// <para>
    /// Both POSIX paths have always guarded this
    /// (<c>seconds &lt; 0 ? null : …</c>); this one did not, so the same file
    /// described itself differently on two platforms. One helper for all three
    /// call sites, so they cannot drift apart again.
    /// </para>
    /// </remarks>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static ulong? ToMilliseconds(DateTime utc)
    {
        var milliseconds = new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeMilliseconds();
        return milliseconds < 0 ? null : (ulong)milliseconds;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Against the handle when the scanner took one, and that is what makes
    /// this a revalidation rather than a second lookup: a descriptor names
    /// one inode for as long as it is open, so this stat describes exactly
    /// the object whose bytes were just read. Stat'ing the path again
    /// describes whatever is at the path now, which is not the same claim.
    /// </remarks>
    public RevalidationProbe? Revalidate(ScanEntry entry)
    {
        ThrowHelper.ThrowIfNull(entry);

        if (entry.ContentHandle is { IsInvalid: false, IsClosed: false } handle &&
            PosixDirectoryScope.StatHandle((int)handle.DangerousGetHandle(), out var fromHandle))
        {
            return new RevalidationProbe(
                fromHandle.Size,
                fromHandle.ModifiedAtMs,
                new ScanIdentity(Named(entry, fromHandle.Device), fromHandle.FileId, fromHandle.LinkCount));
        }

        // No handle — Windows, or a fallback walk. The identity still travels,
        // and it is worth more here than it is above: this stat describes
        // whatever the path names now, so a change means the name was
        // repointed while the file was being read.
        return TryStat(entry.FullPath, out var stat)
            ? new RevalidationProbe(
                stat.Size, stat.ModifiedAtMs, new ScanIdentity(Named(entry, stat.Device), stat.FileId, stat.LinkCount))
            : null;

        // In the identity's terms: the device the entry was read on is named
        // as its identity names it, and any other device is not.
        static ulong Named(ScanEntry entry, ulong device) =>
            entry.ReadDevice == device && entry.Identity is { } identity ? identity.Device : device;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The handle is duplicated rather than handed over, because a file that
    /// changes mid-read is read again (ADR-0026 §Decision 2) and the stream
    /// from the first attempt has been disposed by then. Both attempts read
    /// the same inode; neither goes back through the name.
    /// <para>
    /// The stream keeps no buffer of its own. Every reader reads into a buffer
    /// of the reader's, and a buffered stream would make one for the first
    /// read shorter than itself, which a small file's read past its end is
    /// (ADR-0229 Amendment 3).
    /// </para>
    /// </remarks>
    public Stream OpenRead(ScanEntry entry)
    {
        ThrowHelper.ThrowIfNull(entry);

        if (entry.ContentHandle is { IsInvalid: false, IsClosed: false } handle)
        {
            var duplicate = PosixHandleInterop.Duplicate((int)handle.DangerousGetHandle());
            if (duplicate >= 0)
            {
                return new FileStream(PosixHandleInterop.ToHandle(duplicate), FileAccess.Read, bufferSize: 0);
            }
        }

        return File.Open(entry.FullPath, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            Options = FileOptions.SequentialScan,
            BufferSize = 0,
        });
    }

    /// <inheritdoc />
    /// <remarks>
    /// The walk's descriptor is duplicated, so the detached entry names the
    /// inode the walk classified for as long as the caller holds it: a read,
    /// and the revalidation after it, never go back through the name.
    /// </remarks>
    public ScanEntry Detach(ScanEntry entry)
    {
        ThrowHelper.ThrowIfNull(entry);

        if (entry.ContentHandle is { IsInvalid: false, IsClosed: false } handle)
        {
            var duplicate = PosixHandleInterop.Duplicate((int)handle.DangerousGetHandle());
            if (duplicate >= 0)
            {
                return entry with { ContentHandle = PosixHandleInterop.ToHandle(duplicate) };
            }
        }

        return entry with { ContentHandle = null };
    }

    /// <inheritdoc />
    public Stream OpenAlternateStream(ScanEntry entry, string streamName)
    {
        ThrowHelper.ThrowIfNull(entry);
        ThrowHelper.ThrowIfNullOrEmpty(streamName);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(Strings.LocalFileSystemSource_AlternateDataStreamsExistWindows);
        }

        // Read as a file is, into the reader's buffer; see OpenRead.
        return File.Open(entry.FullPath + ":" + streamName, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 0,
        });
    }

    /// <summary>
    /// How a walk names a device it reads through a volume snapshot: the
    /// device it reads the root on by the declared root's, and any other as
    /// it is (ADR-0072 Amendment 4).
    /// </summary>
    /// <param name="Read">The device the walk reads the root on: the volume snapshot's.</param>
    /// <param name="Declared">The device the root is on where it is declared.</param>
    private readonly record struct DeviceNaming(ulong Read, ulong Declared)
    {
        public ulong Name(ulong device) => device == Read ? Declared : device;
    }

    /// <summary>
    /// A walk reading its root somewhere other than where it is declared
    /// (<see cref="ScanOptions.DeclaredRoot"/>).
    /// </summary>
    /// <param name="Declared">Where the root is declared, made full.</param>
    /// <param name="Naming">How the walk names the device it reads; null where the declared root is on that device, or cannot be stated.</param>
    /// <param name="Placeholders">
    /// Whether it reads a Btrfs volume snapshot, which holds a subvolume nested
    /// in the one it copies as a placeholder.
    /// </param>
    private sealed record ReadElsewhere(string Declared, DeviceNaming? Naming, bool Placeholders)
    {
        /// <summary>How a walk of <paramref name="read"/> reads its root, or null where it reads it where it is declared.</summary>
        public static ReadElsewhere? Of(string? declaredRoot, string read, ulong readDevice, LocalFileSystemSource source)
        {
            if (declaredRoot is null)
            {
                return null;
            }

            var declared = Path.GetFullPath(declaredRoot);

            DeviceNaming? naming = TryStat(Followed(declared), out var stat) && stat.IsDirectory && stat.Device != readDevice
                ? new DeviceNaming(readDevice, stat.Device)
                : null;
            return new ReadElsewhere(
                declared, naming, OperatingSystem.IsLinux() && source.Probe(read).Name == "btrfs");
        }

        /// <summary>A root declared through a link is the folder it leads to, as the probe resolves it.</summary>
        private static string Followed(string declared)
        {
            try
            {
                return new DirectoryInfo(declared).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? declared;
            }
            catch (Exception unresolved) when (unresolved is IOException or UnauthorizedAccessException)
            {
                return declared;
            }
        }
    }
}
