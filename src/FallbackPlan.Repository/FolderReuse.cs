using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>
/// Which folders a run told what changed takes as its prior snapshot held
/// them, without walking them (ADR-0186), and what each brings.
/// </summary>
/// <remarks>
/// <para>
/// A folder is walked where it, or a folder below it, is named changed;
/// where the prior snapshot names a failure at or below it, so the file is
/// tried again; and where the prior snapshot holds no folder there. Every
/// other folder is reused, and it stands for everything below it, a folder
/// written as a chain too: the catalogue keeps its continuations under its
/// head (ADR-0204), and the run records them again (ADR-0186 Amendment 1). Nothing is reused where the prior snapshot was captured under other
/// rules or other folders, which no change source sees.
/// </para>
/// <para>
/// A run that walks everything takes no folder unwalked, but a folder its
/// cloud provider holds, whose listing did not come, keeps the tree the
/// prior snapshot held for it (ADR-0185 Amendment 6).
/// </para>
/// </remarks>
internal sealed class FolderReuse : IDisposable
{
    private readonly HashSet<string>? _walked;
    private readonly CatalogueGate _catalogue;
    private readonly ReadOnlyMemory<byte> _prior;
    private readonly string _spoolDirectory;

    // Each reused folder's head tree, where in the spool what is below it
    // waits for the walk (ADR-0201 Amendment 8), and the continuations of
    // the folders below it written as chains: one for each shard budget's
    // worth of a folder's entries, so few enough to hold.
    private readonly Dictionary<string, (ObjectId TreeId, long Offset, IReadOnlyList<(ObjectId Head, ObjectId Continuation)> Continuations)> _reused =
        new(StringComparer.Ordinal);
    private ReusedFolderSpool? _spool;

    private FolderReuse(HashSet<string>? walked, CatalogueGate catalogue, ReadOnlyMemory<byte> prior, string spoolDirectory)
    {
        _walked = walked;
        _catalogue = catalogue;
        _prior = prior;
        _spoolDirectory = spoolDirectory;
    }

    /// <summary>
    /// The reuse a job's changed folders allow, or null where the run walks
    /// everything: it was told nothing, has no prior snapshot or catalogue,
    /// the prior snapshot was captured under other rules or other folders,
    /// or what it was captured under, or failed to capture, cannot be read.
    /// </summary>
    public static async ValueTask<FolderReuse?> ForAsync(
        SnapshotJob job, CatalogueGate? catalogue, TargetedRecordReader? reader, string spoolDirectory, CancellationToken cancellationToken)
    {
        if (job.ChangedFolders is not { } changed || catalogue is null || reader is null
            || await PriorAsync(job, catalogue, reader, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        var (prior, manifest) = found;
        IReadOnlyList<string> failed = [];
        if (manifest.ErrorManifest is { } errors)
        {
            if (await reader.TryReadFailedPathsAsync(errors, cancellationToken).ConfigureAwait(false) is not { } read)
            {
                return null;
            }

            failed = read;
        }

        // A folder named, and every folder above it. One already named has
        // its folders above it named too.
        var walked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in changed.Concat(failed))
        {
            var at = path;
            while (walked.Add(at) && at.Length > 0)
            {
                var slash = at.LastIndexOf('/');
                at = slash < 0 ? string.Empty : at[..slash];
            }
        }

        return new FolderReuse(walked, catalogue, prior, spoolDirectory);
    }

    /// <summary>
    /// The prior snapshot's folders for a run that walks everything, which
    /// takes none unwalked, or null where it has none to give: no prior
    /// snapshot or catalogue, or one captured under other rules or other
    /// folders, or one that cannot be read (ADR-0185 Amendment 6).
    /// </summary>
    public static async ValueTask<FolderReuse?> ForWalkOfEverythingAsync(
        SnapshotJob job, CatalogueGate? catalogue, TargetedRecordReader? reader, string spoolDirectory, CancellationToken cancellationToken) =>
        catalogue is not null && reader is not null
        && await PriorAsync(job, catalogue, reader, cancellationToken).ConfigureAwait(false) is { } found
            ? new FolderReuse(walked: null, catalogue, found.Prior, spoolDirectory)
            : null;

    private static async ValueTask<(ReadOnlyMemory<byte> Prior, SnapshotManifest Manifest)?> PriorAsync(
        SnapshotJob job, CatalogueGate catalogue, TargetedRecordReader reader, CancellationToken cancellationToken)
    {
        if (job.PriorSnapshotId is not { } prior
            || catalogue.Read(c => c.EnumerateSnapshots()).FirstOrDefault(row => row.SnapshotId.Span.SequenceEqual(prior.Span)) is not { } row
            || await reader.TryReadSnapshotAsync(row.ObjectId, cancellationToken).ConfigureAwait(false) is not { } manifest
            || await reader.TryReadPolicyAsync(manifest.PolicyManifest, cancellationToken).ConfigureAwait(false) is not { } policy
            || !CapturedAlike(policy, job))
        {
            return null;
        }

        return (prior, manifest);
    }

    /// <summary>How many folders the run reused without walking them.</summary>
    public int Reused { get; private set; }

    /// <summary>Whether the folder at <paramref name="path"/> is taken as the prior snapshot held it.</summary>
    public bool IsUnchanged(string path)
    {
        if (_walked is null)
        {
            return false;
        }

        if (_reused.ContainsKey(path))
        {
            return true;
        }

        if (_walked.Contains(path))
        {
            return false;
        }

        if (!Keep(path))
        {
            _walked.Add(path);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the prior snapshot holds a folder at <paramref name="path"/>,
    /// walked or not: a folder whose listing did not come keeps that tree,
    /// which <see cref="Take"/> then gives (ADR-0185 Amendment 6).
    /// </summary>
    public bool HeldBefore(string path)
    {
        if (_reused.ContainsKey(path))
        {
            return true;
        }

        return Keep(path);
    }

    /// <summary>The folder a walk did not enter, as the prior snapshot held it, with its chains' continuations.</summary>
    public (ObjectId TreeId,
        IReadOnlyList<(ObjectId Head, ObjectId Continuation)> Continuations,
        IEnumerable<(ObjectId TreeId, ulong? AccessedAt, IReadOnlyList<CatalogueFolderEntry> Entries)> Folders) Take(string path)
    {
        var (treeId, offset, continuations) = _reused.TryGetValue(path, out var found)
            ? found
            : throw new InvalidOperationException(Strings.FormatFolderReuse_WalkPassedOverRun(path));
        Reused++;
        return (treeId, continuations, _spool!.Read(offset));
    }

    /// <inheritdoc />
    public void Dispose() => _spool?.Dispose();

    /// <summary>
    /// Reads the folder the prior snapshot holds at <paramref name="path"/>
    /// into the spool, in the one read the catalogue makes of it, and keeps
    /// where it starts: whether it is there whole, and what it holds, are
    /// settled by that read (ADR-0151 §4), and the walk takes it from there.
    /// </summary>
    private bool Keep(string path)
    {
        var spool = _spool ??= ReusedFolderSpool.Create(_spoolDirectory);
        var offset = spool.Begin();
        var reading = new Reading(spool);
        ObjectId? head;
        try
        {
            head = _catalogue.Read(c => c.ReadSubtreeInto(_prior.Span, path, reading));
        }
        catch
        {
            spool.Abandon();
            throw;
        }

        if (head is not { } treeId)
        {
            spool.Abandon();
            return false;
        }

        spool.End();
        _reused[path] = (treeId, offset, reading.Continuations);
        return true;
    }

    /// <summary>A folder's trees and entries, to the spool; its chains' continuations, kept beside it.</summary>
    private sealed class Reading(ReusedFolderSpool spool) : ICatalogueSubtreeSink
    {
        public List<(ObjectId Head, ObjectId Continuation)> Continuations { get; } = [];

        public void Folder(ObjectId treeId, ulong? accessedAt) => spool.Folder(treeId, accessedAt);

        public void Entry(CatalogueFolderEntry entry) => spool.Entry(entry);

        public void Continuation(ObjectId head, ObjectId continuation) => Continuations.Add((head, continuation));
    }

    /// <summary>
    /// Whether the prior snapshot was captured under this job's rules and
    /// folders: a folder the rules cut into, or a label that now names
    /// another folder, is one the prior snapshot holds otherwise.
    /// </summary>
    private static bool CapturedAlike(PolicyManifest policy, SnapshotJob job) =>
        policy.IncludeRules.SequenceEqual(job.IncludeRules, StringComparer.Ordinal)
        && policy.ExcludeRules.SequenceEqual(job.ExcludeRules, StringComparer.Ordinal)
        && policy.Roots.SequenceEqual(job.Roots.Select(static root => new RecordedRoot(root.Path, root.Label)));
}
