using FallbackPlan.Agent;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// A direct-ship set's archive as the service opens it, for a test that
/// changes the archive rather than only reading it. Its store is the set's
/// ship sink, which writes and deletes at every destination and at the set's
/// local metadata copy (ADR-0046), as every service path that changes an
/// archive does. A change made at one destination's copy alone is one the
/// set's next backup undoes: the sink ships back from the metadata copy
/// whatever that change removed, and reads the tombstones it never saw.
/// </summary>
/// <remarks>
/// The runtime under it holds the state directory's writer role, so one is
/// open at a time and none may outlive the scope it was opened for: a backup
/// started while one is open is refused the role.
/// </remarks>
internal sealed class SetArchive : IAsyncDisposable
{
    private readonly ServiceRuntime _runtime;

    private SetArchive(ServiceRuntime runtime, IObjectStore store)
    {
        _runtime = runtime;
        Store = store;
    }

    /// <summary>The set's store, as the service's retention, deletion and backups write it.</summary>
    public IObjectStore Store { get; }

    /// <summary>Opens the archive of a set that has been backed up at least once.</summary>
    public static async Task<SetArchive> OpenAsync(string archivesRoot, string stateDirectory, string setId)
    {
        var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = archivesRoot, StateDirectory = stateDirectory },
            CancellationToken.None);
        try
        {
            var archive = await runtime.ExistingArchiveAsync(setId, CancellationToken.None)
                ?? throw new InvalidOperationException($"set {setId} has no archive yet");
            return new SetArchive(runtime, archive.Store);
        }
        catch
        {
            await runtime.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs <paramref name="body"/> over the set's store, opened for the call alone.</summary>
    public static async Task<T> WithStoreAsync<T>(
        string archivesRoot, string stateDirectory, string setId, Func<IObjectStore, ValueTask<T>> body)
    {
        await using var set = await OpenAsync(archivesRoot, stateDirectory, setId);
        return await body(set.Store);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _runtime.DisposeAsync();
}

/// <summary>
/// The set's store before any archive is open, so a test can wrap it once in
/// a fault, a lag or a count whose state outlives one pass, and open the
/// archive under it only for the call that uses it.
/// </summary>
internal sealed class SetStore(string archivesRoot, string stateDirectory, string setId) : IObjectStore
{
    private IObjectStore? _open;

    private IObjectStore Open =>
        _open ?? throw new InvalidOperationException("the set's archive is not open: call through OpenForAsync");

    /// <summary>Runs <paramref name="body"/> with the set's archive open under this store.</summary>
    public async Task<T> OpenForAsync<T>(Func<ValueTask<T>> body)
    {
        await using var set = await SetArchive.OpenAsync(archivesRoot, stateDirectory, setId);
        _open = set.Store;
        try
        {
            return await body();
        }
        finally
        {
            _open = null;
        }
    }

    /// <inheritdoc />
    public StoreCapabilities Capabilities => Open.Capabilities;

    /// <inheritdoc />
    public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
        Open.GetMetadataAsync(key, cancellationToken);

    /// <inheritdoc />
    public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
        Open.OpenReadAsync(key, range, cancellationToken);

    /// <inheritdoc />
    public ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken) =>
        Open.PutAsync(key, openContent, conditions, cancellationToken);

    /// <inheritdoc />
    public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
        Open.ListAsync(prefix, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
        Open.DeleteAsync(key, conditions, cancellationToken);
}
