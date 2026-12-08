using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A local destination whose volume holds the service's account to a quota,
/// and refuses a put over it, reads as an object store over its quota does:
/// failed, in the store's words, with a notice for the person who can raise
/// the quota or keep less there, and the notice resolved once the store takes
/// the set's objects again (FR-QUOTA-001, FR-QUOTA-002; ADR-0012 Amendment 9).
/// A full volume reads unavailable instead, a gap that closes itself
/// (<see cref="LocalDestinationFullTests"/>).
/// </summary>
/// <remarks>
/// The store's reading of the platform's quota answer is held in
/// <c>Storage.ContractTests/LocalStoreQuotaTests</c>. Here a store that
/// answers as one over its quota does stands in through
/// <see cref="ServiceOptions.ReplicaStoreDecorator"/>, past the free-space
/// floor, which the probe says the volume clears.
/// </remarks>
[TestClass]
public sealed class LocalDestinationQuotaTests : IDisposable
{
    private const string OverQuota = "The quota on the destination would not take the object.";

    private const string QuotaNotice = "quota-exceeded:vault-b";

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly QuotaSwitch _quota = new();

    private CancellationToken Timeout => _timeout.Token;

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ASync_ToALocalDestinationOverItsQuota_ReadsFailed_InTheStoresWords_WithANoticeForAPerson()
    {
        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        await CaptureAsync(runtime, set);

        // The run left vault-b behind; the sync that catches it up from
        // vault-a meets the quota in turn.
        await SyncAsync(runtime, set);

        var row = runtime.DestinationSync.Find(set.Id, "vault-b");
        Assert.IsNotNull(row);
        Assert.AreEqual(DestinationSyncState.Failed, row.State, row.LastError);
        Assert.Contains(OverQuota, row.LastError!, StringComparison.Ordinal);
        var notice = Assert.ContainsSingle(runtime.Notices.Unacknowledged.Where(notice => notice.Key == QuotaNotice));
        Assert.Contains("vault-b", notice.Message, StringComparison.Ordinal);
        Assert.Contains("docs", notice.Message, StringComparison.Ordinal);
        Assert.Contains(OverQuota, notice.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ASync_TheStoreTakesOnceTheQuotaIsRaised_IsInSync_AndResolvesTheNotice()
    {
        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        await CaptureAsync(runtime, set);
        await SyncAsync(runtime, set);
        Assert.ContainsSingle(runtime.Notices.Unacknowledged.Where(notice => notice.Key == QuotaNotice));

        _quota.Raised = true;
        await SyncAsync(runtime, set);

        var row = runtime.DestinationSync.Find(set.Id, "vault-b");
        Assert.IsNotNull(row);
        Assert.AreEqual(DestinationSyncState.InSync, row.State, row.LastError);
        Assert.IsEmpty(runtime.Notices.Unacknowledged.Where(notice => notice.Key == QuotaNotice));
    }

    [TestMethod]
    public async Task ADirectShipRun_WhoseLocalDestinationIsOverItsQuota_DropsIt_AsFailed_InTheStoresWords()
    {
        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();

        // vault-a carries the run; vault-b is dropped from it.
        await CaptureAsync(runtime, set);

        var row = runtime.DestinationSync.Find(set.Id, "vault-b");
        Assert.IsNotNull(row);
        Assert.AreEqual(DestinationSyncState.Failed, row.State, row.LastError);
        Assert.Contains(OverQuota, row.LastError!, StringComparison.Ordinal);
    }

    private async Task CaptureAsync(ServiceRuntime runtime, BackupSetConfiguration set)
    {
        var captured = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", captured.Outcome, captured.Detail);
    }

    private async Task SyncAsync(ServiceRuntime runtime, BackupSetConfiguration set)
    {
        var sync = FanOut.Enqueue(runtime, set, "vault-b", DateTimeOffset.Now, userInitiated: true);
        Assert.IsNotNull(sync);
        await sync.WaitAsync(Timeout);
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        var vaultA = Directory.CreateDirectory(Path.Combine(_harness.WorkPath, "vault-a")).FullName;
        var vaultB = Directory.CreateDirectory(Path.Combine(_harness.WorkPath, "vault-b")).FullName;
        _harness.WriteSourceFile("docs/report.txt", new string('r', 200_000) + "more than the quota allows");
        WriteConfiguration(vaultA, vaultB);
        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
                AvailableBytesProbe = _ => long.MaxValue,
                ReplicaStoreDecorator = (name, store) =>
                    string.Equals(name, "vault-b", StringComparison.Ordinal) ? new QuotaStore(store, _quota) : store,
            },
            Timeout);
    }

    private void WriteConfiguration(string vaultA, string vaultB) =>
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new() { Id = new string('1', 32), Name = "vault-a", Kind = DestinationKind.LocalPath, Path = vaultA },
                new() { Id = new string('2', 32), Name = "vault-b", Kind = DestinationKind.LocalPath, Path = vaultB },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations =
                    [
                        new SetDestinationReference { Ref = "vault-a" },
                        new SetDestinationReference { Ref = "vault-b" },
                    ],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

    /// <summary>Whether a person has raised the quota, read by the store at each put.</summary>
    private sealed class QuotaSwitch
    {
        public volatile bool Raised;
    }

    /// <summary>
    /// A local store whose volume's quota has no room for any blob until a
    /// person raises it: it answers as one over its quota does.
    /// </summary>
    private sealed class QuotaStore(IObjectStore inner, QuotaSwitch quota) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            !quota.Raised && key.Value.StartsWith("blobs/", StringComparison.Ordinal)
                ? throw new StoreQuotaExceededException(OverQuota, new IOException("Disk quota exceeded"))
                : inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
