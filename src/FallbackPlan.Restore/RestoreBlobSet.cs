using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Restore.Resources;

namespace FallbackPlan.Restore;

/// <summary>
/// What a plan needs from the store: the blobs it must open, and the paths
/// it cannot reach.
/// </summary>
/// <param name="Blobs">
/// Exactly the blob set a run needs. A caller that means to open them hands
/// this to <c>RepositoryReader.LoadBlobsAsync(blobStoreKeys, …)</c>; a
/// restore does not, because it opens no blob at all (ADR-0068).
/// </param>
/// <param name="Missing">
/// Paths whose manifest or whose segments the store does not hold, reported
/// before any byte moves rather than discovered part-way through
/// (FR-RST-003). A folder's manifest is its own record, which the run reads
/// for the folder's metadata.
/// </param>
public sealed record RestoreBlobSetResult(
    IReadOnlyCollection<ObjectKey> Blobs,
    IReadOnlyList<string> Missing)
{
    /// <summary>
    /// What each item whose manifest read says of itself, by the manifest's
    /// object identifier: the bytes restoring it writes, the metadata
    /// captured with it, and the kinds of extended attribute among that a
    /// restore does not write back everywhere (FR-RST-003; ADR-0083,
    /// ADR-0087). The probe decodes every
    /// manifest to find the segments it names, so this costs it nothing
    /// more. A folder's manifest is its tree, whose head carries the folder's
    /// own metadata (ADR-0086). An item whose manifest is missing or will not
    /// read is absent. Where the plan's target translates a Linux ACL that
    /// names accounts by number (<see cref="RestorePlan.TranslatesAcls"/>),
    /// an item carrying one has its folder's names, read once a folder, which
    /// costs the probe one more chain for each such folder (ADR-0234 §4), and
    /// so does an item whose Windows security descriptor names an account a
    /// target that writes descriptors does not know
    /// (<see cref="RestorePlan.KnowsDescriptorAccount"/>).
    /// </summary>
    public IReadOnlyDictionary<ObjectId, RestoreItemFacts> Facts { get; init; } =
        new Dictionary<ObjectId, RestoreItemFacts>();

    /// <summary>
    /// What the run asks the store for (FR-RST-003; architecture 08 §2;
    /// ADR-0083 Amendment 2): each record it needs that a copy holds — every
    /// item's manifest, and a file's segments and streams — once, at the
    /// length the reader sizes a record's read by, and the envelope of each
    /// blob they sit in once. The store holds content compressed, once
    /// however many files repeat it, and not at all where a file keeps a
    /// hole, so this is seldom what the files write.
    /// </summary>
    /// <remarks>
    /// The reader's coalescing bridges a short gap between two records it
    /// wants, and reads a record again whose run it evicted before using it.
    /// The first is bounded by its bridge and the second by its budget, and
    /// a whole tree meets neither much: its records sit end to end, and the
    /// run reads them in the order they were written.
    /// </remarks>
    public ulong ReadBytes { get; init; }

    /// <summary>
    /// Paths whose manifest or content every copy that holds it holds only in
    /// an archival tier, which serves nothing until it is rehydrated
    /// (FR-RST-003; architecture 08 §2; ADR-0103). Apart from
    /// <see cref="Missing"/>: rehydrating these brings them back, and nothing
    /// brings back a path with something lost. What they need is not counted
    /// in <see cref="ReadBytes"/>, because the run cannot read it as it is.
    /// </summary>
    public IReadOnlyList<string> Archived { get; init; } = [];

    /// <summary>
    /// The plan's files whose version is one backed up before, standing in
    /// for one the backup could not fetch from its cloud provider, each with
    /// what the backup said of it (ADR-0185 Amendment 3, ADR-0194): the files
    /// the snapshot's failures name though its tree holds them.
    /// </summary>
    public IReadOnlyList<RestoreEarlierVersion> EarlierVersions { get; init; } = [];

    /// <summary>
    /// Whether the snapshot's manifest or its failures would not read, so
    /// <see cref="EarlierVersions"/> cannot say which files an earlier version
    /// stands in for (ADR-0194).
    /// </summary>
    public bool FailuresUnread { get; init; }

    /// <summary>
    /// The other copies the run reads <see cref="Blobs"/> from, in the order
    /// it asks them, each with how many of them it is the first to hold
    /// readable, which is the copy the run reads them from while nothing is
    /// damaged (FR-RST-003; ADR-0075 Amendment 1). The store the plan reads
    /// serves the rest. Empty where it serves them all, or no other copy was
    /// asked.
    /// </summary>
    public IReadOnlyList<RestoreCopyServing> ReadFrom { get; init; } = [];

    /// <summary>
    /// <see cref="ReadBytes"/> by the blob the bytes are read from: each
    /// blob's envelope and the records the run needs in it. It is what lets
    /// <see cref="ReadFrom"/> say how much of the read each copy serves.
    /// </summary>
    internal IReadOnlyDictionary<ObjectKey, ulong> ReadBytesByBlob { get; init; } = new Dictionary<ObjectKey, ulong>();
}

/// <summary>
/// Another copy a restore's run reads from, how many of the blobs it opens
/// that copy serves (ADR-0075 Amendment 1), and how many of the plan's read
/// bytes (Amendment 3).
/// </summary>
/// <param name="Copy">The copy's name, as the set names its destination.</param>
/// <param name="Blobs">How many of the run's blobs it is the first copy to hold readable.</param>
/// <param name="ReadBytes">How many of <see cref="RestoreBlobSetResult.ReadBytes"/> are read from those blobs.</param>
public sealed record RestoreCopyServing(string Copy, int Blobs, ulong ReadBytes);

/// <summary>
/// A file a restore gives back as a version backed up before, standing in
/// for one its backup could not fetch (ADR-0194).
/// </summary>
/// <param name="Path">The file, as the snapshot names it.</param>
/// <param name="Detail">What the backup said of it: why it was not fetched, and when the version restored was last modified.</param>
public sealed record RestoreEarlierVersion(string Path, string Detail)
{
    /// <summary>
    /// What the backup said, as its snapshot keeps it, in no language the
    /// snapshot names (ADR-0238 Amendment 5): the whole of
    /// <see cref="Detail"/> for the file itself, and the folder's own words,
    /// which <see cref="Detail"/> names in the restore's, for a file below a
    /// folder kept from before.
    /// </summary>
    public string Said { get; init; } = Detail;

    /// <summary>The folder kept from before whose words <see cref="Said"/> are, or null where they are the file's own.</summary>
    public string? Folder { get; init; }
}

/// <summary>
/// The files a run restores as a version backed up before, read for its
/// receipt (ADR-0194 Amendment 1), as its plan read them.
/// </summary>
/// <param name="Files">Each file the run's plan restores that the snapshot's failures name, with what the backup said of it.</param>
/// <param name="Unread">Whether the snapshot's manifest or its failures would not read, so none could be named.</param>
public sealed record RestoreEarlierVersions(IReadOnlyList<RestoreEarlierVersion> Files, bool Unread)
{
    /// <summary>
    /// The items of a receipt restored as a version backed up before: those
    /// it names so whose content was written, restored or degraded (ADR-0194
    /// Amendments 1 and 2). One that failed or was skipped was not restored as
    /// anything, though its version is the one backed up before.
    /// </summary>
    /// <param name="items">A receipt's items.</param>
    /// <returns>Those restored as a version backed up before, in order.</returns>
    public static IReadOnlyList<ReceiptItem> RestoredIn(IEnumerable<ReceiptItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return [.. items.Where(static item => item.EarlierVersion is not null && item.Outcome is "restored" or "degraded")];
    }

    /// <summary>The file these name at a path, as the snapshot names it, or null where they name none there.</summary>
    /// <param name="path">The file's path within the snapshot.</param>
    public RestoreEarlierVersion? At(string path) =>
        Files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal));

    /// <summary>
    /// The receipt with each item these name carrying what the backup said
    /// of it, and saying whether they could be read at all.
    /// </summary>
    /// <param name="receipt">The run's receipt, its items named by the paths the snapshot holds them at.</param>
    /// <returns>The receipt, stamped.</returns>
    public RestoreReceipt Stamp(RestoreReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var said = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Files)
        {
            said.TryAdd(file.Path, file.Detail);
        }

        return receipt with
        {
            Items = [.. receipt.Items.Select(item => said.TryGetValue(item.Path, out var detail) ? item with { EarlierVersion = detail } : item)],
            EarlierVersionsUnread = Unread,
        };
    }
}

/// <summary>
/// What a resume already holds of the files its plan names (FR-RST-003,
/// FR-RST-008; ADR-0132), so the plan counts among what its run reads only
/// what the run will read: the files its run landed at their length, of
/// which it reads only the manifest, and where its run kept the parts of the
/// files it was cut short in, of which it reads only past what each part
/// proves.
/// </summary>
public sealed record RestoreHeld
{
    /// <summary>The files the run landed at their length, by the paths the plan names them by.</summary>
    public IReadOnlySet<string> Landed { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Where the run kept its parts, or null where it kept none.</summary>
    public string? PartsDirectory { get; init; }
}

/// <summary>
/// Resolves what a <see cref="RestorePlan"/> needs from the store
/// (NFR-PERF-009; architecture 05 §5): the blob set the run will open, and
/// the paths it cannot reach.
/// </summary>
/// <remarks>
/// <para>
/// The catalogue alone cannot answer this — it is a cache, and a cache ahead
/// of the store says "nothing missing" about the very objects the store has
/// lost — so each located blob is probed against the store, one memoized
/// metadata call per distinct blob. The manifest blob alone is not enough:
/// an item's <b>segments</b> live in other blobs
/// — so each manifest is read (metadata never trims) and its referenced
/// blobs are probed too.
/// </para>
/// <para>
/// This lives beside the planner rather than in the service because it is
/// the <b>plan's</b> question and not a run's. It was briefly both: when the
/// restore still opened the blobs it needed, the blob set was what a load
/// took, and lifting the probe out of the service is what let every restore
/// path stop opening every footer in the store. Since ADR-0068 a restore
/// opens no blob on the happy path, so nothing in a run asks this, and the
/// one production caller is the plan verb — which wants the other half of
/// the answer, the paths the store cannot serve, reported before any byte
/// moves (FR-RST-003).
/// </para>
/// </remarks>
public static class RestoreBlobSet
{
    /// <summary>
    /// Resolves the blob set and the unreachable paths for a plan whose run
    /// reads around what <paramref name="store"/> will not serve
    /// (FR-RST-007): a blob the store does not hold is looked for at each of
    /// <paramref name="otherCopies"/> in turn, so a path is missing only when
    /// no copy holds what it needs — the run would read it from one that does.
    /// </summary>
    public static ValueTask<RestoreBlobSetResult> ResolveAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        IReadOnlyList<CopySource> otherCopies,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        CancellationToken cancellationToken) =>
        ResolveAsync(catalogue, plan, store, otherCopies, repositoryId, keys, held: null, cancellationToken);

    /// <summary>
    /// Resolves the blob set and the unreachable paths for a plan of a
    /// resume whose run reads around what <paramref name="store"/> will not
    /// serve, counting among what it reads nothing <paramref name="held"/>
    /// says the run already holds.
    /// </summary>
    public static async ValueTask<RestoreBlobSetResult> ResolveAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        IReadOnlyList<CopySource> otherCopies,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        RestoreHeld? held,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(otherCopies);
        if (otherCopies.Count == 0)
        {
            return await ResolveAsync(catalogue, plan, store, repositoryId, keys, held, cancellationToken).ConfigureAwait(false);
        }

        var copies = new FirstHolderStore(store, otherCopies);
        var resolved = await ResolveAsync(catalogue, plan, copies, repositoryId, keys, held, cancellationToken)
            .ConfigureAwait(false);
        return resolved with { ReadFrom = copies.Serving(resolved.ReadBytesByBlob) };
    }

    /// <summary>Resolves the blob set and the unreachable paths for <paramref name="plan"/>.</summary>
    public static ValueTask<RestoreBlobSetResult> ResolveAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        CancellationToken cancellationToken) =>
        ResolveAsync(catalogue, plan, store, repositoryId, keys, held: null, cancellationToken);

    /// <summary>
    /// Resolves the blob set and the unreachable paths for a plan of a
    /// resume, counting among what it reads nothing <paramref name="held"/>
    /// says the run already holds (ADR-0132). What is held is still probed:
    /// a path stays missing or archived by everything it names, because a
    /// file found landed at its length may still differ, and is then
    /// restored.
    /// </summary>
    public static ValueTask<RestoreBlobSetResult> ResolveAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        RestoreHeld? held,
        CancellationToken cancellationToken) =>
        ResolveAsync(
            catalogue, plan, store, repositoryId, keys, held, ListingReadAhead.DefaultInFlight,
            ListingReadAhead.DefaultBytesInFlight, PrefetchPolicy.Default.CoalesceWindowBytes,
            PrefetchPolicy.Default.MaximumBridgeBytes, ListingReadAhead.DefaultInFlight, cancellationToken);

    /// <summary>
    /// Resolves the blob set and the unreachable paths for a plan of a
    /// resume, reading at most <paramref name="manifestsInFlight"/> manifests
    /// and <paramref name="manifestBytesInFlight"/> of their bytes at once,
    /// within the bounds the run coalesces under, and asking for at most
    /// <paramref name="blobsInFlight"/> of the blobs their files' segments
    /// are kept in at once.
    /// </summary>
    internal static ValueTask<RestoreBlobSetResult> ResolveAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        RestoreHeld? held,
        int manifestsInFlight,
        long manifestBytesInFlight,
        int blobsInFlight,
        CancellationToken cancellationToken) =>
        ResolveAsync(
            catalogue, plan, store, repositoryId, keys, held, manifestsInFlight, manifestBytesInFlight,
            PrefetchPolicy.Default.CoalesceWindowBytes, PrefetchPolicy.Default.MaximumBridgeBytes, blobsInFlight,
            cancellationToken);

    /// <summary>
    /// Resolves the blob set and the unreachable paths for a plan of a
    /// resume, holding at most <paramref name="manifestsInFlight"/> reads of
    /// its manifests and <paramref name="manifestBytesInFlight"/> of their
    /// bytes at once. A read is one manifest, or a run of those of a batch
    /// that lie in one blob within <paramref name="manifestRunBytes"/> of
    /// each other and no more than <paramref name="manifestBridgeBytes"/>
    /// apart (ADR-0248 Amendment 3). It asks for at most
    /// <paramref name="blobsInFlight"/> of the blobs their files' segments
    /// are kept in at once.
    /// </summary>
    internal static async ValueTask<RestoreBlobSetResult> ResolveAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        RestoreHeld? held,
        int manifestsInFlight,
        long manifestBytesInFlight,
        long manifestRunBytes,
        long manifestBridgeBytes,
        int blobsInFlight,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentOutOfRangeException.ThrowIfLessThan(manifestsInFlight, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(manifestBytesInFlight, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(manifestRunBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(manifestBridgeBytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(blobsInFlight, 1);

        using var keyDeriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
        using var objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);
        using var metaReaders = new MetaReaderCache();
        var blobKeys = new Dictionary<BlobId, HeldBlob?>();
        var missing = new List<string>();
        var archived = new List<string>();
        var needed = new HashSet<ObjectKey>();
        var facts = new Dictionary<ObjectId, RestoreItemFacts>();
        var reads = new HashSet<ObjectId>();
        var readBytes = 0UL;
        var readBytesByBlob = new Dictionary<ObjectKey, ulong>();

        void Read(ObjectKey blob, ulong bytes)
        {
            readBytes += bytes;
            readBytesByBlob[blob] = readBytesByBlob.GetValueOrDefault(blob) + bytes;
        }

        // A folder's chain is read as the run reads it, once, and counted
        // among what the run reads. One no copy holds readable gives no names
        // to use, as the run finds it.
        var accountNames = new RestoreAccountNames(async (tree, token) =>
            catalogue.ResolveLocation(tree) is { } at
                && await HoldingAsync(tree, at).ConfigureAwait(false) == Holding.Readable
                ? await ReadManifestAsync(
                    store, repositoryId, keys, tree, at, blobKeys[at.BlobId], keyDeriver, objectIdDeriver, metaReaders, token)
                    .ConfigureAwait(false)
                : null);

        // Asked once a SID, as the writer asks.
        var knownAccounts = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Knows(string account)
        {
            if (!knownAccounts.TryGetValue(account, out var known))
            {
                knownAccounts[account] = known = plan.KnowsDescriptorAccount!(account);
            }

            return known;
        }

        // Linux keeps no ACL on a link, and Windows keeps a link's own
        // descriptor, which is translated as a file's is.
        async ValueTask<RestoreItemFacts> NamedAsync(RestorePlanItem item, RestoreItemFacts known, EntryMetadata metadata)
        {
            if (item.NamedBy is not { } head)
            {
                return known;
            }

            var acls = plan.TranslatesAcls && known.Kind != EntryKind.Symlink && MetadataRules.HasTranslatableAcl(metadata);
            var descriptor = plan.KnowsDescriptorAccount is not null && MetadataRules.NamesUnknownAccount(metadata, Knows);
            return acls || descriptor
                ? known with
                {
                    NumberedAcls = acls ? [.. metadata.ExtendedAttributes.Where(MetadataRules.NamesAccountsByNumber)] : null,
                    Descriptor = descriptor ? metadata.WindowsSecurityDescriptor : null,
                    AccountNames = await accountNames.OfAsync(head, cancellationToken).ConfigureAwait(false),
                }
                : known;
        }

        // Every record a plan probes is kept in a metadata blob but a
        // segment, which is kept in a data blob (specification 05 §2).
        async ValueTask<Holding> HoldingAsync(
            ObjectId objectId, ResolvedLocation location, bool counted = true, BlobClass kept = BlobClass.Metadata)
        {
            if (!blobKeys.TryGetValue(location.BlobId, out var blob))
            {
                blob = await FindBlobKeyAsync(
                    store, location.StoreBlobKey ?? keyDeriver.Derive(location.BlobId), kept, cancellationToken)
                    .ConfigureAwait(false);
                blobKeys[location.BlobId] = blob;
            }

            if (blob is not { } found)
            {
                return Holding.Absent;
            }

            if (counted && needed.Add(found.Key) && !found.Archived)
            {
                Read(found.Key, (ulong)BlobReader.EnvelopeReadLength(found.Length));
            }

            if (found.Archived)
            {
                return Holding.Archived;
            }

            if (counted && reads.Add(objectId))
            {
                Read(found.Key, (ulong)RecordFraming.MaxRecordLength(location.StoredLength));
            }

            return Holding.Readable;
        }

        // Manifests are read a batch at a time, the batch found in plan order
        // before any of it is read and judged in plan order once all of it
        // is. Finding a blob writes down which copy holds it, which a read
        // consults, so nothing is found while a read is out; and a reader the
        // cache pushes out while its batch reads is closed only afterwards.
        // A batch's manifests that lie together in one blob are one read.
        var items = plan.Items;
        for (var next = 0; next < items.Count;)
        {
            var batch = new List<BatchItem>();
            var runs = new List<ManifestRun>();
            byte[]?[] records;
            metaReaders.Deferring = true;
            try
            {
                var bytes = 0L;
                for (; next < items.Count; next++)
                {
                    var item = items[next];
                    if (catalogue.ResolveLocation(item.ObjectId) is not { } location)
                    {
                        batch.Add(new BatchItem(item, Holding.Absent, null, Run: -1));
                        continue;
                    }

                    var start = (long)location.PhysicalOffset;
                    var end = start + RecordFraming.MaxRecordLength(location.StoredLength);
                    var run = ManifestRun.Joined(runs, location.BlobId, start, end, manifestRunBytes, manifestBridgeBytes);
                    var growth = run < 0 ? end - start : runs[run].GrowthTo(start, end);
                    if ((run < 0 && runs.Count == manifestsInFlight) || (runs.Count > 0 && bytes + growth > manifestBytesInFlight))
                    {
                        break;
                    }

                    if (run < 0)
                    {
                        run = runs.Count;
                        runs.Add(new ManifestRun(location.BlobId, start, end));
                    }
                    else
                    {
                        runs[run] = runs[run].Spanning(start, end);
                    }

                    bytes += growth;
                    var holding = await HoldingAsync(item.ObjectId, location).ConfigureAwait(false);
                    batch.Add(new BatchItem(item, holding, holding == Holding.Readable
                        ? await LocateManifestAsync(
                            store, repositoryId, keys, item.ObjectId, location, blobKeys[location.BlobId], keyDeriver,
                            objectIdDeriver, metaReaders, cancellationToken)
                            .ConfigureAwait(false)
                        : null, run));
                }

                records = await ReadBatchAsync(store, batch, runs, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                metaReaders.ReleaseDeferred();
            }

            // The blobs the batch's files keep their segments in that no file
            // before them named are asked for at once, before any file is
            // judged. Only what each holds is written down: a file is still
            // judged, and its reads counted, in plan order, from what was found.
            var manifests = new FileVersionManifest?[batch.Count];
            var asking = new List<(BlobId Blob, StoreBlobKey Key)>();
            for (var at = 0; at < batch.Count; at++)
            {
                if (batch[at].Holding != Holding.Readable
                    || batch[at].Item.Kind == EntryKind.DirectoryPlaceholder
                    || records[at] is not { } record
                    || Decode(record, FileVersionManifestCodec.Decode) is not { } manifest)
                {
                    continue;
                }

                manifests[at] = manifest;
                foreach (var segment in manifest.SegmentReferences)
                {
                    if (catalogue.ResolveLocation(segment.ObjectId) is { } location
                        && blobKeys.TryAdd(location.BlobId, null))
                    {
                        asking.Add((location.BlobId, location.StoreBlobKey ?? keyDeriver.Derive(location.BlobId)));
                    }
                }
            }

            var answers = new HeldBlob?[asking.Count];
            await Parallel.ForEachAsync(
                    Enumerable.Range(0, asking.Count),
                    new ParallelOptions { MaxDegreeOfParallelism = blobsInFlight, CancellationToken = cancellationToken },
                    async (at, token) => answers[at] = await FindBlobKeyAsync(store, asking[at].Key, BlobClass.Data, token)
                        .ConfigureAwait(false))
                .ConfigureAwait(false);
            for (var at = 0; at < asking.Count; at++)
            {
                blobKeys[asking[at].Blob] = answers[at];
            }

            for (var at = 0; at < batch.Count; at++)
            {
                var item = batch[at].Item;
                switch (batch[at].Holding)
                {
                    case Holding.Absent:
                        missing.Add(item.Path);
                        continue;

                    case Holding.Archived:
                        archived.Add(item.Path);
                        continue;
                }

                // A manifest that is present but will not read is damage, not
                // absence — verify's business, and nothing this plan can name
                // segments from.
                if (records[at] is not { } record)
                {
                    continue;
                }

                // A folder's manifest is its tree, whose head carries what was
                // captured with the folder itself. It names no segments.
                if (item.Kind == EntryKind.DirectoryPlaceholder)
                {
                    if (Decode(record, TreeManifestCodec.Decode)?.Metadata is { } own)
                    {
                        facts[item.ObjectId] = await NamedAsync(
                            item,
                            new RestoreItemFacts(
                                EntryKind.DirectoryPlaceholder, 0, MetadataRules.Captured(own),
                                own.OwnerName, own.GroupName, own.PosixMode, MetadataRules.KindsOf(own),
                                Accounts: MetadataRules.AccountsOf(own), FileAttributes: own.FileAttributes,
                                DescriptorOwner: MetadataRules.DescriptorOwnerOf(own),
                                RefusedAttributeNames: MetadataRules.RefusedAttributeNames(own), Access: MetadataRules.AccessOf(own),
                                AuditedAccounts: MetadataRules.AuditedAccountsOf(own), Flags: own.FileFlags),
                            own).ConfigureAwait(false);
                    }

                    continue;
                }

                if (manifests[at] is not { } manifest)
                {
                    continue;
                }

                // What the run already holds of the file is not read again: a
                // file it landed at its length but for its manifest, and a file
                // it was cut short in as far as its part proves, in the file's
                // order (ADR-0132). Nor does what a part holds need room in the
                // working space again (ADR-0136).
                var landed = held is not null && held.Landed.Contains(item.Path);

                // A lost segment makes the path missing whatever else of it is
                // archived, because no rehydration brings that segment back. Each
                // is judged as the file is measured, in its order.
                var archivedSegment = false;
                var lost = false;
                async ValueTask ProbeAsync(ObjectId referenced, bool counted)
                {
                    if (lost)
                    {
                        return;
                    }

                    var holding = catalogue.ResolveLocation(referenced) is { } segmentLocation
                        ? await HoldingAsync(referenced, segmentLocation, counted, BlobClass.Data).ConfigureAwait(false)
                        : Holding.Absent;
                    if (holding == Holding.Absent)
                    {
                        lost = true;
                        return;
                    }

                    archivedSegment |= holding == Holding.Archived;
                }

                // A large file's segments are named by its reference runs
                // (ADR-0202), metadata read from its blobs as the manifest is, and
                // needed as the manifest is: a run that is not there leaves the
                // file's segments unnamed, so no plan reaches the file.
                var runArchived = false;
                async ValueTask<ReadOnlyMemory<byte>?> ReadRunAsync(ObjectId runId, CancellationToken token)
                {
                    if (catalogue.ResolveLocation(runId) is not { } runLocation)
                    {
                        return null;
                    }

                    switch (await HoldingAsync(runId, runLocation).ConfigureAwait(false))
                    {
                        case Holding.Absent:
                            return null;

                        case Holding.Archived:
                            runArchived = true;
                            return null;
                    }

                    return await ReadManifestAsync(
                        store, repositoryId, keys, runId, runLocation, blobKeys[runLocation.BlobId], keyDeriver,
                        objectIdDeriver, metaReaders, token)
                        .ConfigureAwait(false) is { } run
                        ? new ReadOnlyMemory<byte>(run)
                        : default(ReadOnlyMemory<byte>?);
                }

                RestoreMeasure measure;
                try
                {
                    measure = await RestorePart.MeasureAsync(
                        manifest,
                        !landed && held?.PartsDirectory is { } parts ? Path.Combine(parts, RestorePart.NameOf(manifest)) : null,
                        ReadRunAsync,
                        (reference, plaintext) => RestorePart.Proves(objectIdDeriver, reference, plaintext),
                        (segment, segmentHeld) => ProbeAsync(segment.ObjectId, !landed && !segmentHeld),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (ManifestValidationException)
                {
                    (runArchived ? archived : missing).Add(item.Path);
                    continue;
                }

                facts[item.ObjectId] = await NamedAsync(item, new RestoreItemFacts(
                    manifest.EntryKind, measure.WrittenBytes, MetadataRules.Captured(manifest.Metadata),
                    manifest.Metadata.OwnerName, manifest.Metadata.GroupName, manifest.Metadata.PosixMode,
                    MetadataRules.KindsOf(manifest.Metadata), HardLinkGroups.KeyOf(manifest),
                    landed ? measure.WrittenBytes : measure.HeldBytes, MetadataRules.AccountsOf(manifest.Metadata),
                    manifest.Metadata.FileAttributes,
                    manifest.Metadata.AlternateStreams.Count(stream => !AlternateStreams.TryName(stream.Name.Span, out _, out _)),
                    MetadataRules.DescriptorOwnerOf(manifest.Metadata),
                    MetadataRules.RefusedAttributeNames(manifest.Metadata),
                    MetadataRules.AccessOf(manifest.Metadata),
                    MetadataRules.AuditedAccountsOf(manifest.Metadata),
                    MetadataRules.StreamsOutsideUserNamespace(manifest.Metadata),
                    MetadataRules.LongestStreamName(manifest.Metadata),
                    MetadataRules.LargestStream(manifest.Metadata),
                    MetadataRules.FileFlagsOf(manifest.Metadata, manifest.CaptureDiagnostics),
                    MountPoints.IsJunction(
                        manifest.LinkForm, manifest.CaptureDiagnostics,
                        manifest.LinkTarget is { } named ? System.Text.Encoding.UTF8.GetString(named.Span) : null)),
                    manifest.Metadata).ConfigureAwait(false);

                foreach (var stream in manifest.Metadata.AlternateStreams)
                {
                    await ProbeAsync(stream.ObjectId, counted: !landed).ConfigureAwait(false);
                }

                if (lost)
                {
                    missing.Add(item.Path);
                }
                else if (archivedSegment)
                {
                    archived.Add(item.Path);
                }
            }
        }

        var (earlier, unread) = await EarlierVersionsAsync(
            catalogue, plan, store, repositoryId, keys, keyDeriver, objectIdDeriver, metaReaders, cancellationToken)
            .ConfigureAwait(false);
        return new RestoreBlobSetResult(needed, missing)
        {
            Facts = facts,
            ReadBytes = readBytes,
            ReadBytesByBlob = readBytesByBlob,
            Archived = archived,
            EarlierVersions = earlier,
            FailuresUnread = unread,
        };
    }

    /// <summary>
    /// The plan's files whose version is one backed up before, read alone for
    /// a run, which does not probe (ADR-0194 Amendment 1): the snapshot's
    /// manifest and its failures, from the first of the store and
    /// <paramref name="otherCopies"/> that holds each, as the plan read them.
    /// </summary>
    /// <remarks>
    /// A store that will not answer is the run's to meet, file by file, and
    /// here only means none can be named. So does a run stopped before they
    /// are read: it goes on to its receipt, as any stopped run does.
    /// </remarks>
    public static async ValueTask<RestoreEarlierVersions> EarlierVersionsAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        IReadOnlyList<CopySource> otherCopies,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(otherCopies);
        ArgumentNullException.ThrowIfNull(keys);

        using var keyDeriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
        using var objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);
        using var metaReaders = new MetaReaderCache();
        try
        {
            var (earlier, unread) = await EarlierVersionsAsync(
                catalogue, plan, otherCopies.Count == 0 ? store : new FirstHolderStore(store, otherCopies),
                repositoryId, keys, keyDeriver, objectIdDeriver, metaReaders, cancellationToken)
                .ConfigureAwait(false);
            return new RestoreEarlierVersions(earlier, unread);
        }
        catch (Exception exception) when (exception is IOException
            || (exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            return new RestoreEarlierVersions([], Unread: true);
        }
    }

    /// <summary>
    /// The plan's files whose version is one backed up before, standing in
    /// for one the backup could not read (ADR-0194). Unread where the
    /// snapshot's manifest or its failures will not read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A failure names a path the tree also holds where the backup carried
    /// the version before into its place: a file it could not fetch
    /// (ADR-0185 Amendment 3), or a folder it could not list, with every file
    /// below it (ADR-0185 Amendment 6). It names one too where only a file's
    /// stream failed, and the file itself was captured afresh. The version
    /// tells them apart: one carried from before is one an earlier snapshot
    /// of the set holds at the same path (ADR-0194 Amendment 3).
    /// </para>
    /// <para>
    /// From format 7 the backup says so itself: a failure that says what
    /// stands in its place is taken at its word, and no earlier snapshot is
    /// asked (ADR-0197 Amendment 1). Below it, or where a failure does not
    /// say, the snapshots before are asked; where every one that held the
    /// version has been forgotten, nothing shows it is an earlier one, and it
    /// is not named.
    /// </para>
    /// </remarks>
    private static async ValueTask<(IReadOnlyList<RestoreEarlierVersion> Earlier, bool Unread)> EarlierVersionsAsync(
        Catalogue catalogue,
        RestorePlan plan,
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        StoreBlobKeyDeriver keyDeriver,
        ObjectIdDeriver objectIdDeriver,
        MetaReaderCache metaReaders,
        CancellationToken cancellationToken)
    {
        var files = plan.Items.Where(static item => item.Kind == EntryKind.File).Select(static item => item.Path).ToHashSet(StringComparer.Ordinal);
        if (files.Count == 0)
        {
            return ([], false);
        }

        async ValueTask<byte[]?> ReadAsync(ObjectId objectId) =>
            catalogue.ResolveLocation(objectId) is { } location
                ? await ReadManifestAsync(
                    store, repositoryId, keys, objectId, location, probed: null, keyDeriver, objectIdDeriver, metaReaders,
                    cancellationToken)
                    .ConfigureAwait(false)
                : null;

        var snapshotId = plan.SnapshotId;
        if (catalogue.EnumerateSnapshots().FirstOrDefault(row => row.SnapshotId.Span.SequenceEqual(snapshotId.Span)) is not { } row
            || await ReadAsync(row.ObjectId).ConfigureAwait(false) is not { } snapshotRecord
            || Decode(snapshotRecord, static plaintext => SnapshotManifestCodec.Decode(plaintext).Manifest) is not { } snapshot)
        {
            return ([], true);
        }

        if (snapshot.ErrorManifest is not { } errors)
        {
            return ([], false);
        }

        if (await ReadAsync(errors).ConfigureAwait(false) is not { } errorRecord
            || Decode(errorRecord, ErrorManifestCodec.Decode) is not { } failures)
        {
            return ([], true);
        }

        // Newest first, as the catalogue lists them, so a version carried
        // from the snapshot just before is found at the first look.
        var before = catalogue.EnumerateSnapshots()
            .Where(other => other.BackupSetId.Span.SequenceEqual(row.BackupSetId.Span) && other.CapturedAt < row.CapturedAt)
            .ToList();

        var earlier = new Dictionary<string, RestoreEarlierVersion>(StringComparer.Ordinal);
        foreach (var failure in failures.Failures)
        {
            var path = string.Join('/', failure.PathComponents.Select(static component => System.Text.Encoding.UTF8.GetString(component.Span)));
            if (path.Length == 0
                || (!failure.StandsIn
                    && (catalogue.LookupPath(snapshotId.Span, path) is not { } held
                        || !before.Any(other => catalogue.LookupPath(other.SnapshotId.Span, path) is { } then && then.ObjectId.Equals(held.ObjectId)))))
            {
                continue;
            }

            if (files.Contains(path))
            {
                earlier.TryAdd(path, new RestoreEarlierVersion(path, failure.Detail));
                continue;
            }

            // A folder carried from before: each file below it.
            var below = path + "/";
            var said = Strings.FormatRestoreBlobSet_EarlierFolder(path, failure.Detail);
            foreach (var file in files.Where(file => file.StartsWith(below, StringComparison.Ordinal)))
            {
                earlier.TryAdd(file, new RestoreEarlierVersion(file, said) { Said = failure.Detail, Folder = path });
            }
        }

        return ([.. earlier.Values.OrderBy(static version => version.Path, StringComparer.Ordinal)], false);
    }

    /// <summary>
    /// Reads one manifest's record — a file version's, or a folder's tree —
    /// through its meta blob's authenticated footer: the plan-side targeted
    /// read, cached per blob because a snapshot's manifests cluster in a few
    /// metadata blobs.
    /// </summary>
    private static async ValueTask<byte[]?> ReadManifestAsync(
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        ObjectId objectId,
        ResolvedLocation location,
        HeldBlob? probed,
        StoreBlobKeyDeriver keyDeriver,
        ObjectIdDeriver objectIdDeriver,
        MetaReaderCache metaReaders,
        CancellationToken cancellationToken) =>
        await LocateManifestAsync(
            store, repositoryId, keys, objectId, location, probed, keyDeriver, objectIdDeriver, metaReaders,
            cancellationToken)
            .ConfigureAwait(false) is { } manifest
            ? await ReadLocatedAsync(manifest, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Where one manifest's record sits in its meta blob, the blob opened
    /// through its footer once and cached; null where the blob will not open
    /// or names no such record. A blob <paramref name="probed"/> found under
    /// its metadata key is opened at the length the probe was given.
    /// </summary>
    private static async ValueTask<LocatedManifest?> LocateManifestAsync(
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        ObjectId objectId,
        ResolvedLocation location,
        HeldBlob? probed,
        StoreBlobKeyDeriver keyDeriver,
        ObjectIdDeriver objectIdDeriver,
        MetaReaderCache metaReaders,
        CancellationToken cancellationToken)
    {
        var storeKey = BlobStoreKeys.ForBlob(
            BlobClass.Metadata, location.StoreBlobKey ?? keyDeriver.Derive(location.BlobId));

        if (!metaReaders.TryGet(storeKey, out var cached))
        {
            BlobReader? reader;
            try
            {
                var length = probed is { } held && held.Key == storeKey
                    ? held.Length
                    : (await store.GetMetadataAsync(storeKey, cancellationToken).ConfigureAwait(false)).Metadata?.Length;
                reader = length is not > 0
                    ? null
                    : await BlobReader.OpenAsync(
                        store, storeKey, length.Value, repositoryId,
                        keys.DeriveClassKey, objectIdDeriver, cancellationToken)
                        .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is BlobFormatException or IOException)
            {
                reader = null;
            }

            cached = metaReaders.Add(storeKey, reader);
        }

        return cached is not null && cached.Manifests.TryGetValue(objectId, out var located)
            ? new LocatedManifest(cached.Reader, located, storeKey)
            : null;
    }

    /// <summary>A located manifest's record, or null where it will not read.</summary>
    private static ValueTask<byte[]?> ReadLocatedAsync(LocatedManifest manifest, CancellationToken cancellationToken) =>
        ReadLocatedAsync(manifest, held: null, cancellationToken);

    /// <summary>
    /// A located manifest's record, from <paramref name="held"/> where that
    /// covers it, or null where it will not read. A record from a run is
    /// checked as one read alone is.
    /// </summary>
    private static async ValueTask<byte[]?> ReadLocatedAsync(
        LocatedManifest manifest, BlobRun? held, CancellationToken cancellationToken)
    {
        var read = await manifest.Reader.ReadRecordAsync(manifest.Entry, held, cancellationToken).ConfigureAwait(false);
        return read.Outcome == RecordReadOutcome.Ok ? read.Plaintext : null;
    }

    /// <summary>
    /// A batch's records, by its place in the batch: each run's manifests
    /// from one read of the run, and a manifest alone in its run read alone.
    /// Every read of the batch has answered before this returns, a failed
    /// one included.
    /// </summary>
    private static async ValueTask<byte[]?[]> ReadBatchAsync(
        IObjectStore store, IReadOnlyList<BatchItem> batch, IReadOnlyList<ManifestRun> runs, CancellationToken cancellationToken)
    {
        var records = new byte[]?[batch.Count];
        await Task.WhenAll(Enumerable.Range(0, batch.Count)
                .Where(at => batch[at].Manifest is not null)
                .GroupBy(at => (batch[at].Run, batch[at].Manifest!.Value.Key))
                .Select(async members =>
                {
                    var placed = members.ToList();
                    var held = placed.Count > 1
                        ? await FetchRunAsync(
                                store, [.. placed.Select(at => batch[at].Manifest!.Value)], runs[members.Key.Run],
                                cancellationToken)
                            .ConfigureAwait(false)
                        : null;
                    await Task.WhenAll(placed.Select(async at => records[at] = await ReadLocatedAsync(
                            batch[at].Manifest!.Value, held, cancellationToken)
                            .ConfigureAwait(false)))
                        .ConfigureAwait(false);
                }))
            .ConfigureAwait(false);
        return records;
    }

    /// <summary>
    /// One read of the stretch of a blob from the first of a run's manifests
    /// to the end of the last, as its footer places them; null where it will
    /// not read, which leaves each to be read alone.
    /// </summary>
    /// <remarks>
    /// The run was planned from where the catalogue places each manifest,
    /// and is read from where the footer does. A footer that places one
    /// outside what was planned reads each alone, so a run never fetches
    /// more than the batch counted for it.
    /// </remarks>
    private static async ValueTask<BlobRun?> FetchRunAsync(
        IObjectStore store, IReadOnlyList<LocatedManifest> members, ManifestRun planned, CancellationToken cancellationToken)
    {
        var start = members.Min(member => (long)member.Entry.PhysicalOffset);
        var end = members.Max(member => (long)member.Entry.PhysicalOffset + member.Reader.RecordLength(member.Entry));
        if (start < planned.Start || end > planned.End)
        {
            return null;
        }

        try
        {
            return new BlobRun(
                start,
                await BlobReader.ReadRangeAsync(store, members[0].Key, start, end - start, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            return null;
        }
    }

    /// <summary>A manifest record decoded, or null where it will not decode.</summary>
    private static T? Decode<T>(byte[] record, Func<ReadOnlyMemory<byte>, T> decode)
        where T : class
    {
        try
        {
            return decode(record);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The store key a blob actually exists under, trying both classes, its
    /// length, and whether it is held only in an archival tier — or null. A
    /// store that cannot answer reads as missing: the plan's job is to warn
    /// before bytes move, and "unreachable" warrants the warning as much as
    /// "absent". The found key is what the run's targeted load opens.
    /// </summary>
    /// <remarks>
    /// The class its record is kept in, <paramref name="kept"/>, is asked
    /// first (specification 05 §2), so a blob costs one round trip at each
    /// copy asked rather than a miss under the other class's key first. It
    /// is a first guess: a blob not under that key is asked for under the
    /// other.
    /// </remarks>
    private static async ValueTask<HeldBlob?> FindBlobKeyAsync(
        IObjectStore store,
        StoreBlobKey blobKey,
        BlobClass kept,
        CancellationToken cancellationToken)
    {
        foreach (var blobClass in kept == BlobClass.Data
            ? new[] { BlobClass.Data, BlobClass.Metadata }
            : [BlobClass.Metadata, BlobClass.Data])
        {
            var key = BlobStoreKeys.ForBlob(blobClass, blobKey);
            try
            {
                var metadata = await store.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
                if (metadata.Found && metadata.Metadata!.Length > 0)
                {
                    return new HeldBlob(key, metadata.Metadata.Length, metadata.Metadata.Archived);
                }
            }
            catch (IOException)
            {
            }
        }

        return null;
    }

    /// <summary>Where a record the plan needs stands at the copies.</summary>
    private enum Holding
    {
        /// <summary>No copy holds its blob.</summary>
        Absent,

        /// <summary>Every copy that holds its blob holds it only in an archival tier.</summary>
        Archived,

        /// <summary>A copy holds its blob where it can be read.</summary>
        Readable,
    }

    /// <summary>A blob a copy holds: the key it is under, its length, and whether that copy holds it archived.</summary>
    private sealed record HeldBlob(ObjectKey Key, long Length, bool Archived);

    /// <summary>A manifest's record, the open meta blob it is read from, and the key that blob is read under.</summary>
    private readonly record struct LocatedManifest(BlobReader Reader, RecordTableEntry Entry, ObjectKey Key);

    /// <summary>
    /// An item of a batch, where its record stands, where it was found, and
    /// the run of the batch it is read in, or -1 for an item with no
    /// location.
    /// </summary>
    private readonly record struct BatchItem(RestorePlanItem Item, Holding Holding, LocatedManifest? Manifest, int Run);

    /// <summary>
    /// A stretch of one blob a batch reads at once: from the start of the
    /// first manifest it holds to the end of the last, each at the length a
    /// read of it fetches at most.
    /// </summary>
    private readonly record struct ManifestRun(BlobId Blob, long Start, long End)
    {
        /// <summary>
        /// The run of <paramref name="runs"/> a manifest in
        /// <paramref name="blob"/> at <paramref name="start"/> to
        /// <paramref name="end"/> joins: one in the same blob that, with it,
        /// spans no more than <paramref name="window"/> and lies no more than
        /// <paramref name="bridge"/> from it. -1 where none does.
        /// </summary>
        public static int Joined(IReadOnlyList<ManifestRun> runs, BlobId blob, long start, long end, long window, long bridge)
        {
            for (var at = 0; at < runs.Count; at++)
            {
                var run = runs[at];
                if (run.Blob.Equals(blob)
                    && Math.Max(run.End, end) - Math.Min(run.Start, start) <= window
                    && Math.Max(start - run.End, run.Start - end) <= bridge)
                {
                    return at;
                }
            }

            return -1;
        }

        /// <summary>How much longer this run grows to hold <paramref name="start"/> to <paramref name="end"/>.</summary>
        public long GrowthTo(long start, long end) => Math.Max(End, end) - Math.Min(Start, start) - (End - Start);

        /// <summary>This run grown to hold <paramref name="start"/> to <paramref name="end"/>.</summary>
        public ManifestRun Spanning(long start, long end) =>
            this with { Start = Math.Min(Start, start), End = Math.Max(End, end) };
    }

    /// <summary>
    /// The plan probe's open meta-blob readers: memoized, because a
    /// snapshot's manifests cluster in a few metadata blobs — and BOUNDED,
    /// because a whole-snapshot plan can touch as many metadata blobs as the
    /// repository holds, and plan memory must not scale with repository size
    /// (NFR-PERF-001). Each reader carries an object-id index over its
    /// manifest records, so the per-item lookup is a dictionary hit rather
    /// than a scan of the blob's whole record table.
    /// </summary>
    private sealed class MetaReaderCache : IDisposable
    {
        private const int Capacity = 32;

        private readonly Dictionary<ObjectKey, Cached?> _entries = [];
        private readonly Queue<ObjectKey> _openOrder = new();
        private readonly List<BlobReader> _deferred = [];

        /// <summary>
        /// Whether a reader pushed out is kept open until
        /// <see cref="ReleaseDeferred"/>, as it must be while reads from it
        /// may still be out.
        /// </summary>
        public bool Deferring { get; set; }

        /// <summary>One open reader and its manifest index.</summary>
        public sealed record Cached(
            BlobReader Reader,
            IReadOnlyDictionary<ObjectId, RecordTableEntry> Manifests);

        /// <summary>Looks a blob up; a null <paramref name="cached"/> with a true return is a remembered unreadable blob.</summary>
        public bool TryGet(ObjectKey key, out Cached? cached) => _entries.TryGetValue(key, out cached);

        /// <summary>Caches a freshly opened reader (or the fact that the blob would not open).</summary>
        public Cached? Add(ObjectKey key, BlobReader? reader)
        {
            if (reader is null)
            {
                // Negative entries are a key and a null — never worth evicting.
                _entries[key] = null;
                return null;
            }

            if (_openOrder.Count >= Capacity)
            {
                var evicted = _openOrder.Dequeue();
                if (_entries.Remove(evicted, out var old) && old is not null)
                {
                    if (Deferring)
                    {
                        _deferred.Add(old.Reader);
                    }
                    else
                    {
                        old.Reader.Dispose();
                    }
                }
            }

            var manifests = new Dictionary<ObjectId, RecordTableEntry>();
            foreach (var entry in reader.RecordTable)
            {
                // A reference run is read as a manifest is: it names a large
                // file's segments (ADR-0202).
                if (entry.ObjectType is ObjectType.FileVersionManifest or ObjectType.TreeManifest
                    or ObjectType.SnapshotManifest or ObjectType.ErrorManifest or ObjectType.ReferenceRun)
                {
                    manifests.TryAdd(entry.ObjectId, entry);
                }
            }

            var cached = new Cached(reader, manifests);
            _entries[key] = cached;
            _openOrder.Enqueue(key);
            return cached;
        }

        /// <summary>Closes every reader pushed out while deferring, and stops deferring.</summary>
        public void ReleaseDeferred()
        {
            Deferring = false;
            foreach (var reader in _deferred)
            {
                reader.Dispose();
            }

            _deferred.Clear();
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            ReleaseDeferred();
            foreach (var cached in _entries.Values)
            {
                cached?.Reader.Dispose();
            }

            _entries.Clear();
        }
    }
}
