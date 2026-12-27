using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Repository;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A direct-ship run seeds the repository's descriptor at every destination
/// it writes at once, and admits them in priority order whichever answered
/// first, so the first copy of each blob still lands at the highest-priority
/// destination (ADR-0046 Amendment 4). A destination whose seed fails is
/// dropped and named, and the run goes on to the others: the seeding shape of
/// FR-DEST-013 and FR-DEST-015.
/// </summary>
/// <remarks>
/// Every run asks each destination it writes whether it holds the
/// descriptor before it writes anything there. It asked the first, then the
/// next, so a run's start waited out a round trip at every destination in
/// turn.
/// </remarks>
[TestClass]
public sealed class RunSeedAheadTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string VaultA => Path.Combine(_harness.WorkPath, "vault-a");

    private string VaultB => Path.Combine(_harness.WorkPath, "vault-b");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ARun_SeedsEveryDestinationAtOnce()
    {
        var gauge = new SeedGauge(_ => TimeSpan.FromMilliseconds(200));
        await using var runtime = await StartAsync(gauge);

        await RunAsync(runtime);

        Assert.AreEqual(2, gauge.PeakDestinations, "the run seeded one destination, then the next");
        foreach (var vault in new[] { VaultA, VaultB })
        {
            Assert.IsTrue(await HoldsAsync(vault, RepositoryLifecycle.DescriptorKey), $"{vault} holds the descriptor");
            Assert.IsNotEmpty(await KeysAsync(vault, "snapshots/"), $"{vault} holds the run's snapshot");
        }
    }

    [TestMethod]
    public async Task TheFirstCopyOfEachBlob_StillLandsAtTheHighestPriorityDestination_ThoughItsSeedAnsweredLast()
    {
        // vault-a is first by priority and answers its seed long after
        // vault-b, so a run that admitted its destinations in the order they
        // answered would send each blob's first copy to vault-b.
        var gauge = new SeedGauge(destination => destination == "vault-a" ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero);
        await using var runtime = await StartAsync(gauge);

        await RunAsync(runtime);

        var blobs = await KeysAsync(VaultA, "blobs/");
        Assert.IsNotEmpty(blobs, "the premise: the run shipped blobs");
        foreach (var blob in blobs)
        {
            Assert.IsTrue(
                gauge.LandedBeforeStarted(blob, first: "vault-a", then: "vault-b"),
                $"{blob}'s first copy must land at vault-a before vault-b is sent it");
        }
    }

    [TestMethod]
    public async Task ADestinationWhoseSeedFails_IsDroppedAndNamed_AndTheOtherStillReceivesTheRun()
    {
        // vault-a, first by priority, refuses its seed from the call itself;
        // vault-b answers long after, and still receives the run.
        var gauge = new SeedGauge(destination => destination == "vault-b" ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero)
        {
            Failing = "vault-a",
        };
        await using var runtime = await StartAsync(gauge);

        await RunAsync(runtime);

        Assert.IsNotEmpty(await KeysAsync(VaultB, "snapshots/"), "vault-b received the run");
        Assert.IsEmpty(await KeysAsync(VaultA, "snapshots/"), "vault-a was dropped before the run wrote there");
        var row = runtime.DestinationSync.Find(_harness.DocsSetId, "vault-a");
        Assert.IsNotNull(row, "the drop is recorded");
        Assert.AreEqual(DestinationSyncState.Failed, row.State);
        Assert.Contains("Injected fault", row.LastError ?? string.Empty, StringComparison.Ordinal);
    }

    private async Task RunAsync(ServiceRuntime runtime)
    {
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    private async Task<ServiceRuntime> StartAsync(SeedGauge gauge)
    {
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32), Name = "vault-a", Kind = DestinationKind.LocalPath, Path = VaultA, Priority = 5,
                },
                new DestinationConfiguration
                {
                    Id = new string('2', 32), Name = "vault-b", Kind = DestinationKind.LocalPath, Path = VaultB,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    // Named after the destination it ranks below, so that a
                    // run's order by priority is not the set's order too.
                    Destinations = [new SetDestinationReference { Ref = "vault-b" }, new SetDestinationReference { Ref = "vault-a" }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        _harness.WriteSourceFile("docs/notes.txt", "and some more of them");
        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
                ReplicaStoreDecorator = gauge.Wrap,
            },
            Timeout);
    }

    private static string ReplicaOf(string vault) => Assert.ContainsSingle(Directory.GetDirectories(vault));

    private async Task<bool> HoldsAsync(string vault, ObjectKey key) =>
        (await new LocalFileSystemObjectStore(ReplicaOf(vault)).GetMetadataAsync(key, Timeout)).Found;

    private async Task<List<ObjectKey>> KeysAsync(string vault, string prefix)
    {
        var keys = new List<ObjectKey>();
        if (Directory.GetDirectories(vault).Length == 0)
        {
            return keys;
        }

        await foreach (var entry in new LocalFileSystemObjectStore(ReplicaOf(vault))
            .ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, Timeout))
        {
            keys.Add(entry.Key);
        }

        return keys;
    }

    /// <summary>
    /// Holds each look for the descriptor a destination is asked for as long
    /// as that destination's hold, refuses it at the destination named
    /// <see cref="Failing"/> by throwing from the call itself, and counts the
    /// destinations with one held at once. Notes, in one order for all
    /// destinations, when each blob put starts and when it lands.
    /// </summary>
    private sealed class SeedGauge(Func<string, TimeSpan> holdAt)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, int> _held = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Destination, string Key), (long Started, long Landed)> _puts = [];
        private long _clock;
        private int _peakDestinations;

        public string? Failing { get; init; }

        public int PeakDestinations
        {
            get
            {
                lock (_gate)
                {
                    return _peakDestinations;
                }
            }
        }

        public IObjectStore Wrap(string destination, IObjectStore inner) => new Held(this, destination, inner);

        /// <summary>Whether the blob's put at one destination landed before its put at the other started.</summary>
        public bool LandedBeforeStarted(ObjectKey key, string first, string then)
        {
            lock (_gate)
            {
                return _puts.TryGetValue((first, key.Value), out var earlier)
                    && _puts.TryGetValue((then, key.Value), out var later)
                    && earlier.Landed < later.Started;
            }
        }

        private ValueTask<GetMetadataResult> GetMetadataAsync(
            string destination, IObjectStore inner, ObjectKey key, CancellationToken cancellationToken)
        {
            if (key != RepositoryLifecycle.DescriptorKey)
            {
                return inner.GetMetadataAsync(key, cancellationToken);
            }

            return string.Equals(destination, Failing, StringComparison.Ordinal)
                ? throw new IOException($"Injected fault: the look for '{key}' at '{destination}' failed.")
                : HeldLookAsync(destination, inner, key, cancellationToken);
        }

        private async ValueTask<GetMetadataResult> HeldLookAsync(
            string destination, IObjectStore inner, ObjectKey key, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _held[destination] = _held.GetValueOrDefault(destination) + 1;
                _peakDestinations = Math.Max(_peakDestinations, _held.Count(pair => pair.Value > 0));
            }

            try
            {
                await Task.Delay(holdAt(destination), cancellationToken);
                return await inner.GetMetadataAsync(key, cancellationToken);
            }
            finally
            {
                lock (_gate)
                {
                    _held[destination]--;
                }
            }
        }

        private async ValueTask<PutResult> PutAsync(
            string destination,
            IObjectStore inner,
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken)
        {
            if (!key.Value.StartsWith("blobs/", StringComparison.Ordinal))
            {
                return await inner.PutAsync(key, openContent, conditions, cancellationToken);
            }

            long started;
            lock (_gate)
            {
                started = ++_clock;
            }

            var result = await inner.PutAsync(key, openContent, conditions, cancellationToken);
            lock (_gate)
            {
                _puts.TryAdd((destination, key.Value), (started, ++_clock));
            }

            return result;
        }

        private sealed class Held(SeedGauge gauge, string destination, IObjectStore inner) : IObjectStore
        {
            public StoreCapabilities Capabilities => inner.Capabilities;

            public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
                gauge.GetMetadataAsync(destination, inner, key, cancellationToken);

            public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
                inner.OpenReadAsync(key, range, cancellationToken);

            public ValueTask<PutResult> PutAsync(
                ObjectKey key,
                Func<CancellationToken, ValueTask<Stream>> openContent,
                PutConditions conditions,
                CancellationToken cancellationToken) =>
                gauge.PutAsync(destination, inner, key, openContent, conditions, cancellationToken);

            public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
                inner.ListAsync(prefix, options, cancellationToken);

            public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
                inner.DeleteAsync(key, conditions, cancellationToken);
        }
    }
}
