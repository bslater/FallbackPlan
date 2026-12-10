using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Manifests;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.Filesystem;

/// <summary>What a scanned entry is, from the scanner's viewpoint.</summary>
public enum ScanEntryKind
{
    /// <summary>A regular file.</summary>
    File = 1,

    /// <summary>A directory.</summary>
    Directory = 2,

    /// <summary>A symbolic link — never followed unless the backup set approves.</summary>
    Symlink = 3,

    /// <summary>A FIFO, socket, or device node (ADR-0026 §Decision 4).</summary>
    Special = 4,
}

/// <summary>
/// The source filesystem's stable identity for one entry (architecture
/// 06 §1): device + file id so a rename is a rename, plus the link count
/// that makes hardlink groups detectable.
/// </summary>
public readonly record struct ScanIdentity(ulong Device, ulong FileId, uint LinkCount);

/// <summary>
/// One entry the scanner produced. Paths appear twice, deliberately: the
/// rules-and-trees form (relative, <c>/</c>-separated) and the OS form used
/// to open the entry. Name bytes and normalisation are captured per
/// architecture 06 §2 — never normalised destructively.
/// </summary>
public sealed record ScanEntry
{
    /// <summary>The <c>/</c>-separated relative path within the scan root — the rules-v1 matching subject.</summary>
    public required string RelativePath { get; init; }

    /// <summary>The final component's raw bytes (UTF-8 of the reported name).</summary>
    public required ReadOnlyMemory<byte> NameBytes { get; init; }

    /// <summary>The observed normalisation form of the name.</summary>
    public required NameNormalisation NameNormalisation { get; init; }

    /// <summary>What the entry is.</summary>
    public required ScanEntryKind Kind { get; init; }

    /// <summary>The logical length in bytes; 0 for directories, symlinks, and specials.</summary>
    public required long Length { get; init; }

    /// <summary>The stable identity, when the platform provides one.</summary>
    /// <remarks>
    /// Read through a volume snapshot, its device is the declared root's, not
    /// the volume snapshot's (<see cref="ReadDevice"/>): a volume snapshot is
    /// a device of its own, another each run, and the identity is what the
    /// next run finds the entry by.
    /// </remarks>
    public ScanIdentity? Identity { get; init; }

    /// <summary>
    /// The device the entry was read on, where <see cref="Identity"/> names
    /// another in its place: a volume snapshot's, whose entries a walk names
    /// by the declared root's device (ADR-0072 Amendment 4). Null where the
    /// identity names the device read.
    /// </summary>
    public ulong? ReadDevice { get; init; }

    /// <summary>Everything the metadata matrix captured (specification 06 §4.1).</summary>
    public required EntryMetadata Metadata { get; init; }

    /// <summary>The symlink target's raw bytes; present only for symlinks.</summary>
    public ReadOnlyMemory<byte>? LinkTarget { get; init; }

    /// <summary>
    /// The entry's holes, ascending; none when it has none or the platform
    /// cannot say.
    /// </summary>
    /// <remarks>
    /// A source may find them in the file as they are enumerated rather than
    /// hold them, and find them again from the file's start each time, so an
    /// entry costs the same however many holes its file has (ADR-0201
    /// Amendment 6). What it finds is the file as it is then.
    /// </remarks>
    public IEnumerable<SparseExtent> SparseExtents { get; init; } = [];

    /// <summary>Named alternate streams (name, length) — content is opened separately.</summary>
    public IReadOnlyList<(string Name, long Length)> AlternateStreamNames { get; init; } = [];

    /// <summary>ADR-0026 §Decision 2 diagnostics collected during capture.</summary>
    public IReadOnlyList<string> Diagnostics { get; init; } = [];

    /// <summary>The OS path used to open the entry's content.</summary>
    public required string FullPath { get; init; }

    /// <summary>
    /// An open, no-follow handle on the entry's content, where the source
    /// could take one; otherwise <see langword="null"/> and the entry is
    /// opened by <see cref="FullPath"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A handle is what makes "the object I stat'd is the object I read" a
    /// fact rather than an assumption. It names an inode for as long as it
    /// is open, so nothing can substitute another object between
    /// classification and read — the time-of-check-to-time-of-use gap
    /// architecture 06 §4.1 records.
    /// </para>
    /// <para>
    /// It belongs to the scanner and is valid only while the consumer is
    /// handling this entry's event: the scan stream is pulled one event at a
    /// time, and the handle closes when the walk moves on. A consumer that
    /// reads the entry later reads it through
    /// <see cref="IFileSystemSource.Detach"/>.
    /// </para>
    /// </remarks>
    public SafeFileHandle? ContentHandle { get; init; }

    /// <summary>
    /// Whether the entry's content is not on this device: a cloud provider
    /// keeps it, and reading it asks the provider to fetch it (an online-only
    /// file, ADR-0185).
    /// </summary>
    public bool OnlineOnly { get; init; }
}

/// <summary>A per-path capture failure — an error-manifest entry, never an aborted snapshot.</summary>
public sealed record ScanFailure(string RelativePath, CaptureFailureReason Reason, string Detail);

/// <summary>
/// One event in the scan stream. Directories bracket their children —
/// <see cref="EnterDirectory"/> … children … <see cref="LeaveDirectory"/> —
/// so a consumer can build trees bottom-up with children durable before
/// parents (architecture 04 §3 invariant I1).
/// </summary>
public abstract record ScanEvent
{
    private ScanEvent()
    {
    }

    /// <summary>A directory was entered; its children follow in byte-sorted order.</summary>
    public sealed record EnterDirectory(ScanEntry Entry) : ScanEvent;

    /// <summary>All of the directory's surviving children have been emitted.</summary>
    public sealed record LeaveDirectory(ScanEntry Entry) : ScanEvent;

    /// <summary>A non-directory entry.</summary>
    public sealed record Leaf(ScanEntry Entry) : ScanEvent;

    /// <summary>A path that could not be captured (error-manifest material).</summary>
    public sealed record Failure(ScanFailure Detail) : ScanEvent;

    /// <summary>
    /// A directory the walk did not enter, because the run was told nothing
    /// in it changed since the prior snapshot (ADR-0186). Nothing below it
    /// follows.
    /// </summary>
    public sealed record UnchangedDirectory(ScanEntry Entry) : ScanEvent;

    /// <summary>
    /// A directory its cloud provider holds, whose listing did not come
    /// (ADR-0185 Amendment 6). The walk did not enter it, and nothing below
    /// it follows; <paramref name="Detail"/> says why, in the platform's
    /// words.
    /// </summary>
    public sealed record UnlistedDirectory(ScanEntry Entry, ScanFailure Detail) : ScanEvent;

    /// <summary>
    /// A directory its cloud provider holds, whose listing the walk did not
    /// ask for, because a provider failed earlier in the run (ADR-0185
    /// Amendment 7). The walk did not enter it, and nothing below it
    /// follows.
    /// </summary>
    public sealed record UnaskedDirectory(ScanEntry Entry) : ScanEvent;
}

/// <summary>Scanner behaviour switches. Defaults are the architecture's rules.</summary>
public sealed record ScanOptions
{
    /// <summary>The compiled include/exclude rules; null captures everything.</summary>
    public PathRuleSet? Rules { get; init; }

    /// <summary>
    /// Prepended (with a joining <c>/</c>) to the NFC relative path when
    /// consulting <see cref="Rules"/> — and to nothing else: emitted
    /// <see cref="ScanEntry.RelativePath"/>s are unchanged. A multi-root
    /// publication compiles its rules against label-prefixed subjects
    /// (ADR-0040), and this is how the walk's own pruning judges the same
    /// spelling the publisher will.
    /// </summary>
    public string? SubjectPrefix { get; init; }

    /// <summary>
    /// Where the root is declared, where the walk reads it from elsewhere: the
    /// folder as a volume snapshot of its volume holds it (ADR-0072
    /// Amendment 4). Null where the walk reads the root where it is declared.
    /// </summary>
    /// <remarks>
    /// Set, every entry the walk reads on the root's own device is named by
    /// the declared root's device, so that a run through a volume snapshot
    /// finds what the run before it captured; and where the volume snapshot
    /// holds another volume nested in its own as a placeholder, the walk
    /// records the folder as it is here. <see cref="MultiRootScan"/> sets it
    /// for each root.
    /// </remarks>
    public string? DeclaredRoot { get; init; }

    /// <summary>Whether to descend across mount points (default: stop and record, architecture 06 §1).</summary>
    public bool CrossMountBoundaries { get; init; }

    /// <summary>Total read attempts for a file that changes mid-read (ADR-0026 §Decision 2).</summary>
    public int ReadAttempts { get; init; } = 2;

    /// <summary>Whether to capture extended attributes.</summary>
    public bool CaptureExtendedAttributes { get; init; } = true;

    /// <summary>Whether to enumerate alternate data streams (Windows).</summary>
    public bool CaptureAlternateStreams { get; init; } = true;

    /// <summary>Whether to capture the Windows security descriptor.</summary>
    public bool CaptureSecurityDescriptors { get; init; } = true;

    /// <summary>
    /// Whether a directory, by its path as the snapshot spells it (the label
    /// first, in a set of several folders), is one the run takes as the prior
    /// snapshot held it. The walk does not enter it and names it with
    /// <see cref="ScanEvent.UnchangedDirectory"/> (ADR-0186). Null enters
    /// every directory.
    /// </summary>
    public Func<string, bool>? Unchanged { get; init; }

    /// <summary>
    /// Whether a cloud provider failed earlier in the run, to fetch a file or
    /// to list a folder. Asked as the walk meets each folder a provider
    /// holds: where it answers true, the walk does not ask for the folder's
    /// listing and names it with <see cref="ScanEvent.UnaskedDirectory"/>
    /// (ADR-0185 Amendment 7). Null asks for every one.
    /// </summary>
    public Func<bool>? ProviderFailedEarlier { get; init; }
}

/// <summary>
/// The probed source filesystem: what the snapshot records (ADR-0022
/// §Decision 6 keys 1–3; ADR-0026 §Decision 7 keys 4–6) and what the
/// scanner itself needs to know.
/// </summary>
public sealed record SourceFilesystemInfo(
    bool CaseSensitive,
    bool SupportsSparse,
    string Name,
    uint? MaxPathBytes,
    uint? MaxComponentBytes,
    bool? ReservedNames);

/// <summary>
/// What a post-read revalidation observed (architecture 06 §1: stat before
/// and after reading; a difference means the content may be inconsistent
/// and the read is retried, then diagnosed — ADR-0026 §Decision 2).
/// </summary>
/// <param name="Length">The object's length after the read.</param>
/// <param name="ModifiedAtMs">Its modification time after the read.</param>
/// <param name="Identity">
/// The identity of the object that was actually read, where the source took
/// a handle. Size and modification time detect an ordinary edit; they do
/// not detect a substitution, which is what this catches — a mismatch means
/// the bytes just read did not come from the object the scanner classified.
/// </param>
public sealed record RevalidationProbe(long Length, ulong? ModifiedAtMs, ScanIdentity? Identity = null);

/// <summary>
/// A filesystem the engine can capture from (architecture 11 §6). One
/// implementation per platform family; the contracts know no platform.
/// </summary>
public interface IFileSystemSource
{
    /// <summary>Probes the filesystem holding <paramref name="rootPath"/>.</summary>
    SourceFilesystemInfo Probe(string rootPath);

    /// <summary>
    /// Re-stats an entry after its content was read; null when the entry no
    /// longer exists. The publisher compares against the scan-time values to
    /// detect a file that changed mid-read.
    /// </summary>
    RevalidationProbe? Revalidate(ScanEntry entry);

    /// <summary>
    /// Streams the tree under <paramref name="rootPath"/> depth-first,
    /// children in ascending raw-name-byte order, rules applied, memory
    /// bounded by tree depth and directory width — never by file count.
    /// </summary>
    IAsyncEnumerable<ScanEvent> ScanAsync(string rootPath, ScanOptions options, CancellationToken cancellationToken);

    /// <summary>Opens an entry's content for reading.</summary>
    Stream OpenRead(ScanEntry entry);

    /// <summary>Opens a named alternate stream's content (Windows; throws elsewhere).</summary>
    Stream OpenAlternateStream(ScanEntry entry, string streamName);

    /// <summary>
    /// The volume identity <paramref name="path"/> sits on, or null when the
    /// platform will not say. The failure-domain comparison (FR-SNP-007)
    /// wants exactly this and nothing more — the hosts used to get it by
    /// calling a static on the concrete source, which no test double could
    /// intercept, so device probing sat outside the seam everything else in
    /// this interface exists to provide.
    /// </summary>
    ulong? DeviceOf(string path);

    /// <summary>
    /// The volume <paramref name="rootPath"/> is on, and the volume snapshot
    /// that volume offers, or why it offers none (ADR-0072 Amendment 2).
    /// </summary>
    /// <remarks>
    /// A wrapper asks the source it wraps. The default says the volume could
    /// not be identified: a source that does not say is read live, as every
    /// root is that no volume snapshot holds, and so it can never claim a
    /// mechanism its volume does not have.
    /// </remarks>
    /// <param name="rootPath">The root, where it is declared.</param>
    /// <returns>The volume, or <see cref="VolumeDescription.NotIdentified"/>.</returns>
    VolumeDescription DescribeVolume(string rootPath) => VolumeDescription.NotIdentified;

    /// <summary>
    /// Asks whatever keeps an online-only entry's content to free it from
    /// this device again, after the run fetched it (ADR-0185 Amendment 2).
    /// </summary>
    /// <param name="entry">The entry the run fetched and read whole.</param>
    /// <returns>
    /// Null where it was asked, or where there was nothing to ask, as for an
    /// entry the person pinned; otherwise the platform's words for the refusal.
    /// </returns>
    string? FreeAgain(ScanEntry entry);

    /// <summary>
    /// The name this machine gives the account or group an access list names
    /// by <paramref name="number"/>, which a format-11 tree keeps beside the
    /// number so that a restore elsewhere can find the same account by name
    /// (ADR-0234 §2): a uid's account for
    /// <see cref="AccountNameKind.LinuxAccount"/>, a gid's group for
    /// <see cref="AccountNameKind.LinuxGroup"/>.
    /// </summary>
    /// <remarks>
    /// Every source says, a wrapper by asking the source it wraps: an
    /// answer of null where one was owed is a tree that names nobody, and no
    /// reader can tell that from a machine that knew no one.
    /// </remarks>
    /// <param name="kind">Which of the two numbered kinds <paramref name="number"/> is.</param>
    /// <param name="number">The uid or gid.</param>
    /// <returns>
    /// The name, or null where this machine gives the number none, gives it
    /// one that is not UTF-8, or names no account of <paramref name="kind"/>
    /// by a number.
    /// </returns>
    string? NameAccount(AccountNameKind kind, uint number);

    /// <summary>
    /// The account or group this machine names <paramref name="sid"/>, which a
    /// security descriptor names and a format-11 tree keeps beside the SID so
    /// that a restore elsewhere can find the same account by name (ADR-0234
    /// §1 and §2): one of the machine's own account domain by its name alone,
    /// and a domain's as <c>DOMAIN\name</c>; a user or a computer as an
    /// account, and a group or an alias as a group.
    /// </summary>
    /// <remarks>
    /// Every source says, a wrapper by asking the source it wraps, as for a
    /// number (<see cref="NameAccount(AccountNameKind, uint)"/>).
    /// </remarks>
    /// <param name="sid">A SID in binary form.</param>
    /// <returns>
    /// The account as a tree's key 6 names it, or null where this machine
    /// resolves <paramref name="sid"/> to no account or group, where it is
    /// not of the form <c>S-1-5-21-…</c> and so means the same on every
    /// machine, or where this machine names no account by a SID.
    /// </returns>
    AccountName? NameAccount(ReadOnlySpan<byte> sid);

    /// <summary>
    /// The entry, to read after the walk has moved past it (ADR-0229 §1):
    /// with a content handle of its own, which the caller disposes, or with
    /// none, in which case it is opened by <see cref="ScanEntry.FullPath"/>.
    /// Called while the entry's event is being handled, when the walk's own
    /// handle is still open.
    /// </summary>
    /// <remarks>
    /// The default takes the walk's handle away rather than share it: the
    /// walk closes its own as it moves on, and a descriptor number closed
    /// under a reader names whatever is opened next under that number.
    /// </remarks>
    ScanEntry Detach(ScanEntry entry) => entry with { ContentHandle = null };
}
