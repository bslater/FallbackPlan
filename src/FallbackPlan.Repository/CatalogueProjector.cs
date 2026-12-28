using Bodu;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>
/// Rebuilds the catalogue's manifest plane — snapshots, tree paths, file
/// versions, and what each version and snapshot is made of — from the
/// repository itself, so <c>ls</c> works after any rebuild (E1; FR-MAN-006)
/// and damage can still be traced to what needs it (FR-VER-005). Identity
/// columns stay null: they are scan-time local facts the repository never
/// stores (02 §2), which disables the NFR-PERF-003 short-circuit until the
/// next backup relearns them — conservative, never wrong.
/// </summary>
public sealed class CatalogueProjector
{
    /// <summary>What one projection pass recorded.</summary>
    /// <param name="Snapshots">Snapshots projected.</param>
    /// <param name="TreeEntries">Paths projected.</param>
    /// <param name="FileVersions">File versions projected.</param>
    /// <param name="Missing">
    /// Records the walk needed that no blob the reader could open carries — a
    /// direct-ship set's destination away, not damage. A projection with any
    /// left out what it could not see, and one run once they can be read
    /// fills them in; damage, which another run would only meet again, is a
    /// finding instead.
    /// </param>
    /// <param name="FoldersHeld">
    /// Folders a snapshot holds that this pass had already projected whole
    /// for an earlier snapshot, and took as it recorded them rather than read
    /// again (ADR-0151 Amendment 1). Paths and file versions below them are
    /// not counted again.
    /// </param>
    public sealed record ProjectionReport(int Snapshots, int TreeEntries, int FileVersions, int Missing = 0, int FoldersHeld = 0);

    /// <summary>
    /// Walks every discoverable snapshot through <paramref name="reader"/>
    /// (already loaded) into <paramref name="target"/>.
    /// </summary>
    public static async ValueTask<ProjectionReport> ProjectAsync(
        Catalogue.Catalogue target,
        RepositoryReader reader,
        IObjectStore store,
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        RepositoryWriteCredential credential,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(target);
        ThrowHelper.ThrowIfNull(reader);
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(keys);
        ThrowHelper.ThrowIfNull(credential);

        using var objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);
        var snapshots = 0;
        var treeEntries = 0;
        var fileVersions = 0;
        var missing = 0;
        var foldersHeld = 0;

        // The trees this pass projected whole, nothing below them missing. A
        // later snapshot holding one holds the same entries, versions and
        // continuations, already recorded, so it is not read again. Kept for
        // this pass alone, not asked of the catalogue: a tree an earlier pass
        // left with records missing below it is read again, so a pass that
        // can see them now fills them in (ADR-0151 Amendment 1).
        var whole = new HashSet<ObjectId>();

        // Eight snapshots are read at once and each is projected in the
        // order the store lists it: which of two snapshots reads a folder
        // they share, and which takes it as held, follows that order
        // (ADR-0242 Amendment 2).
        await foreach (var (entry, content) in ListingReadAhead.ReadAsync(
            store, ObjectPrefix.Parse("snapshots/"), ListingReadAhead.DefaultInFlight, cancellationToken).ConfigureAwait(false))
        {
            if (content is not { } bytes)
            {
                continue;
            }

            var record = StandaloneRecordFraming.Parse(bytes);
            var metadataKey = keys.DeriveClassKey(BlobClass.Metadata, record.KeyGeneration);
            DecodedSnapshot decoded;
            try
            {
                if (!StandaloneRecordCipher.TryOpen(record, repositoryId, metadataKey, out var plaintext))
                {
                    target.RecordFinding(new DamageFinding(
                        DamageKind.CorruptRecord, Strings.FormatCatalogueProjector_SnapshotUnauthenticated(entry.Key)));
                    continue;
                }

                decoded = SnapshotManifestCodec.Decode(plaintext);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
            }

            int signatureState;
            using (var signer = RepositorySigner.Create(
                credential, new KeyGeneration((uint)decoded.Manifest.PublicationGeneration)))
            {
                signatureState = signer.Verify(decoded.SignedBytes.Span, decoded.Signature.Span) ? 1 : 2;
            }

            var manifest = decoded.Manifest;
            target.RecordSnapshot(
                manifest.SnapshotId.Span,
                manifest.DeviceId.Span,
                manifest.BackupSetId.Span,
                record.Header.ObjectId,
                manifest.RootTree,
                manifest.PublicationGeneration,
                manifest.CaptureStatus,
                signatureState,
                manifest.CaptureCompletedAt,
                manifest.ConsistencyMethod,
                manifest.ObservedClockSkewMs);
            snapshots++;

            // What the snapshot is made of besides its files, for damage to be
            // traced back through (FR-VER-005): its manifest, its policy and
            // error manifests. Its trees are reached from its root, and each
            // chain's continuations, which the walk meets read or not, from its
            // head (ADR-0204).
            List<ObjectId> structure = [record.Header.ObjectId, manifest.PolicyManifest];
            if (manifest.ErrorManifest is { } errors)
            {
                structure.Add(errors);
            }

            // Every folder the walk reads, and the access time each states,
            // recorded together once it is done and after the row that
            // reaches them (ADR-0151, ADR-0153).
            List<(ObjectId TreeId, IEnumerable<Catalogue.CatalogueFolderEntry> Entries)> folders = [];
            List<(ObjectId TreeId, ulong AccessedAt)> times = [];
            List<(ObjectId Head, ObjectId Continuation)> continuations = [];
            var (entries, versions, unseen, held) = await ProjectTreeAsync(
                target, reader, folders, times, manifest.RootTree, prefix: string.Empty, continuations, whole, cancellationToken)
                .ConfigureAwait(false);
            target.RecordFolders(folders);
            target.RecordDirectoryAccessTimes(times);
            target.RecordSnapshotStructure(manifest.SnapshotId.Span, structure);
            target.RecordTreeContinuations(continuations);
            treeEntries += entries;
            fileVersions += versions;
            missing += unseen;
            foldersHeld += held;
        }

        return new ProjectionReport(snapshots, treeEntries, fileVersions, missing, foldersHeld);
    }

    private static async ValueTask<(int Entries, int Versions, int Missing, int Held)> ProjectTreeAsync(
        Catalogue.Catalogue target,
        RepositoryReader reader,
        List<(ObjectId TreeId, IEnumerable<Catalogue.CatalogueFolderEntry> Entries)> folders,
        List<(ObjectId TreeId, ulong AccessedAt)> times,
        ObjectId treeId,
        string prefix,
        List<(ObjectId Head, ObjectId Continuation)> continuations,
        HashSet<ObjectId> whole,
        CancellationToken cancellationToken)
    {
        if (whole.Contains(treeId))
        {
            return (0, 0, 0, 1);
        }

        var entries = 0;
        var versions = 0;
        var missing = 0;
        var held = 0;

        // A sharded folder's entries span its chain, and all are its head's.
        var own = new List<Catalogue.CatalogueFolderEntry>();
        folders.Add((treeId, own));

        ObjectId? next = treeId;
        while (next is { } id)
        {
            if (id != treeId)
            {
                continuations.Add((treeId, id));
            }

            var read = await reader.ReadSegmentAsync(id, cancellationToken).ConfigureAwait(false);
            if (read.Outcome != RecordReadOutcome.Ok)
            {
                target.RecordFinding(new DamageFinding(
                    DamageKind.MissingIndexObject, Strings.FormatCatalogueProjector_TreeUnread(id, read.Outcome)), id);
                return (entries, versions, missing + Unseen(reader, id), held);
            }

            var tree = TreeManifestCodec.Decode(read.Plaintext!);
            if (tree.Metadata?.AccessedAt is { } accessedAt)
            {
                times.Add((id, accessedAt));
            }

            // What this page names, and the page after it, fetched in as few
            // reads as the reader's bounds allow before the walk asks for the
            // first (ADR-0251). A reader that does not know where records
            // are fetches nothing.
            _ = await reader.PrefetchAsync(
                [
                    .. tree.Entries.Select(child => child.ObjectId),
                    .. tree.Continuation is { } continuation ? [continuation] : Array.Empty<ObjectId>(),
                ],
                cancellationToken).ConfigureAwait(false);

            foreach (var child in tree.Entries)
            {
                var name = Encoding.UTF8.GetString(child.Name.Span);
                var path = prefix.Length == 0 ? name : prefix + "/" + name;

                own.Add(new Catalogue.CatalogueFolderEntry(name, child.EntryKind, child.ObjectId));
                entries++;

                if (child.EntryKind == EntryKind.DirectoryPlaceholder)
                {
                    var (childEntries, childVersions, childMissing, childHeld) = await ProjectTreeAsync(
                        target, reader, folders, times, child.ObjectId, path, continuations, whole, cancellationToken).ConfigureAwait(false);
                    entries += childEntries;
                    versions += childVersions;
                    missing += childMissing;
                    held += childHeld;
                    continue;
                }

                var manifestRead = await reader.ReadSegmentAsync(child.ObjectId, cancellationToken).ConfigureAwait(false);
                if (manifestRead.Outcome != RecordReadOutcome.Ok)
                {
                    target.RecordFinding(new DamageFinding(
                        DamageKind.MissingIndexObject,
                        Strings.FormatCatalogueProjector_VersionUnread(child.ObjectId, manifestRead.Outcome)), child.ObjectId);
                    missing += Unseen(reader, child.ObjectId);
                    continue;
                }

                var version = FileVersionManifestCodec.Decode(manifestRead.Plaintext!);
                target.RecordFileVersion(
                    child.ObjectId,
                    version.LogicalLength,
                    version.Metadata.ModifiedAt,
                    hasAlternateStreams: version.Metadata.AlternateStreams.Count > 0,
                    metadataDigest: FileVersionManifestCodec.MetadataDigest(version.Metadata, MetadataRules.FileFlagsOf(version.CaptureDiagnostics)));
                target.RecordVersionContents(child.ObjectId, version.ContentObjects());
                missing += await ProjectRunsAsync(target, reader, child.ObjectId, version, cancellationToken).ConfigureAwait(false);
                versions++;
            }

            next = tree.Continuation;
        }

        if (missing == 0)
        {
            whole.Add(treeId);
        }

        return (entries, versions, missing, held);
    }

    /// <summary>
    /// Records what a large file's runs name as content its version needs
    /// (ADR-0202), one run at a time; a run that will not read, or does not
    /// follow the one before it, is a finding against it.
    /// </summary>
    /// <returns>One when no blob the reader opened carries a run that did not read, else zero.</returns>
    private static async ValueTask<int> ProjectRunsAsync(
        Catalogue.Catalogue target,
        RepositoryReader reader,
        ObjectId versionId,
        FileVersionManifest version,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var run in ReferenceRunReader.ReadAsync(
                version, reader.ReadReferenceRunAsync, cancellationToken).ConfigureAwait(false))
            {
                target.RecordVersionContents(versionId, run.SegmentReferences.Select(reference => reference.ObjectId));
            }
        }
        catch (ReferenceRunMissingException lost)
        {
            target.RecordFinding(new DamageFinding(
                DamageKind.MissingIndexObject, Strings.FormatCatalogueProjector_VersionFault(versionId, lost.Message)), lost.RunId);
            return Unseen(reader, lost.RunId);
        }
        catch (ManifestValidationException damaged)
        {
            target.RecordFinding(new DamageFinding(
                DamageKind.CorruptRecord, Strings.FormatCatalogueProjector_VersionFault(versionId, damaged.Message)), versionId);
        }

        return 0;
    }

    /// <summary>One when no blob the reader opened carries the record, zero when one does and it failed there.</summary>
    private static int Unseen(RepositoryReader reader, ObjectId objectId) =>
        reader.TryLocateRecord(objectId, out _, out _) ? 0 : 1;
}
