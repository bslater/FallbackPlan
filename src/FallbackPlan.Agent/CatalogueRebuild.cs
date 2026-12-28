using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Storage.Abstractions;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Agent;

/// <summary>
/// Rebuilding a catalogue from a repository's objects: index-plane rebuild
/// for locations, manifest projection for snapshots and paths (FR-MAN-002).
/// Three callers, one rebuild: the restore source builds its throwaway copy
/// (ADR-0041), archive adoption builds the set's real one (ADR-0061), and
/// the heal after a whole-directory rollback re-projects the live one in
/// place over a destination's newer history (ADR-0062).
/// </summary>
internal static class CatalogueRebuild
{
    /// <summary>
    /// A reader over a repository's metadata blobs, loaded and ready to
    /// answer manifest reads (the metadata-class footers only). The caller
    /// disposes.
    /// </summary>
    /// <param name="store">The repository, or a replica of it.</param>
    /// <param name="repository">The opened repository.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    internal static async ValueTask<RepositoryReader> OpenMetadataReaderAsync(
        IObjectStore store, OpenedRepository repository, CancellationToken cancellationToken)
    {
        var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store);
        try
        {
            var metadataBlobs = new List<ObjectKey>();
            await foreach (var blob in store.ListAsync(
                ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, cancellationToken).ConfigureAwait(false))
            {
                metadataBlobs.Add(blob.Key);
            }

            await reader.LoadBlobsAsync(metadataBlobs, cancellationToken).ConfigureAwait(false);
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens a catalogue at <paramref name="cataloguePath"/> and rebuilds it
    /// from the repository in <paramref name="store"/>. Rebuild findings land
    /// in <paramref name="warnings"/>; the caller disposes the open catalogue.
    /// </summary>
    /// <param name="runtime">For the loggers.</param>
    /// <param name="store">The repository, or a replica of it.</param>
    /// <param name="repository">The opened repository.</param>
    /// <param name="cataloguePath">Where the catalogue file lives.</param>
    /// <param name="reader">
    /// A reader already loaded with the metadata blobs; it reads through the
    /// returned catalogue's locations afterwards, so it must not outlive it.
    /// </param>
    /// <param name="warnings">Where rebuild findings are appended.</param>
    /// <param name="cancellationToken">Cancels the rebuild.</param>
    internal static async ValueTask<CatalogueDb> OpenRebuiltAsync(
        ServiceRuntime runtime,
        IObjectStore store,
        OpenedRepository repository,
        string cataloguePath,
        RepositoryReader reader,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var catalogue = CatalogueDb.Open(cataloguePath, repository.RepositoryId, runtime.LoggerFor<CatalogueDb>());
        try
        {
            await RebuildIntoAsync(runtime, catalogue, store, repository, reader, warnings, cancellationToken)
                .ConfigureAwait(false);
            return catalogue;
        }
        catch
        {
            catalogue.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Rebuilds <paramref name="catalogue"/> in place from the repository in
    /// <paramref name="store"/>. Every write the rebuild makes is an upsert
    /// or an insert-or-ignore, so re-projecting over a catalogue that
    /// already holds part of the history adds what is missing and disturbs
    /// nothing that is there — which is what lets the heal rebuild a set's
    /// catalogue in place rather than evicting the archive.
    /// </summary>
    /// <remarks>
    /// A rebuild that read every record it needed marks the catalogue
    /// rebuilt (FR-MAN-002). One that could not see some — their blobs were
    /// nowhere it could read — leaves the mark, so the next open tries again.
    /// </remarks>
    /// <param name="runtime">For the loggers.</param>
    /// <param name="catalogue">The open catalogue to rebuild into.</param>
    /// <param name="store">The repository, or a replica of it.</param>
    /// <param name="repository">The opened repository.</param>
    /// <param name="reader">
    /// A reader already loaded with the metadata blobs; it reads through
    /// <paramref name="catalogue"/>'s locations afterwards, so it must not
    /// outlive it.
    /// </param>
    /// <param name="warnings">Where rebuild findings are appended.</param>
    /// <param name="cancellationToken">Cancels the rebuild.</param>
    /// <returns>What the manifest projection recorded, and what it could not see.</returns>
    internal static async ValueTask<CatalogueProjector.ProjectionReport> RebuildIntoAsync(
        ServiceRuntime runtime,
        CatalogueDb catalogue,
        IObjectStore store,
        OpenedRepository repository,
        RepositoryReader reader,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var generation = Math.Max(
            repository.CurrentDataGeneration.Value, repository.CurrentMetadataGeneration.Value);

        var accounting = await SequenceAccounting.LoadAsync(
            store, repository.RepositoryId, repository.Credential, generation, cancellationToken)
            .ConfigureAwait(false);

        // The index plane rebuilds the locations; no blob inventory is
        // taken, because an entry naming a trimmed blob is re-answered
        // honestly by the plan probe, which asks the store per blob
        // (FR-RST-003).
        var report = await new CatalogueRebuilder(
            new IndexLoader(store, repository.RepositoryId, repository.Credential, runtime.LoggerFor<IndexLoader>()),
            runtime.LoggerFor<CatalogueRebuilder>())
            .RebuildAsync(
                catalogue, generation, IndexLoader.GapPatienceGenerations,
                isSequenceAccountedAsync: accounting.IsAccountedAsync, cancellationToken)
            .ConfigureAwait(false);

        // The locations just rebuilt are what let the projection fetch a
        // folder's records together (ADR-0251); a record they misplace
        // is still read through its blob's footer. The reader asks the
        // catalogue from here on, so it must not outlive it.
        reader.UseLocationSource(LocationsOfLoadedRecords(catalogue, reader));
        var projected = await CatalogueProjector.ProjectAsync(
            catalogue, reader, store, repository.RepositoryId, repository.Keys,
            repository.Credential, cancellationToken).ConfigureAwait(false);

        warnings.AddRange(report.Findings.Select(finding => $"{finding.Kind}: {finding.Detail}"));
        if (projected.Missing == 0)
        {
            catalogue.MarkRebuilt();
        }

        return projected;
    }

    /// <summary>
    /// Where <paramref name="catalogue"/> places each record, for a record it
    /// places in a blob <paramref name="reader"/> loaded, and nowhere for any
    /// other.
    /// </summary>
    /// <remarks>
    /// A blob the load did not open is one the copy does not hold, or will
    /// not read. The index can place a record in such a blob while a loaded
    /// footer lists it in another: a record a later publication wrote again,
    /// into a blob the copy lost. Such a record reads through the footers as
    /// it would with no locations, the same read and the same finding, rather
    /// than asking the store for the missing blob at each record placed
    /// there. The loaded set is taken when this is called, so the reader must
    /// be loaded first.
    /// </remarks>
    internal static Func<ObjectId, ResolvedLocation?> LocationsOfLoadedRecords(CatalogueDb catalogue, RepositoryReader reader)
    {
        var loaded = reader.Blobs.Select(blob => blob.BlobId).ToHashSet();
        return objectId => catalogue.ResolveLocation(objectId) is { } location && loaded.Contains(location.BlobId)
            ? location
            : null;
    }
}
