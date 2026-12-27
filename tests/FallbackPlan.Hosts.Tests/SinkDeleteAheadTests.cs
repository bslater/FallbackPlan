using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A delete through a set's ship sink is sent to every destination it
/// reaches at once, and answered only once each has answered (ADR-0171
/// Amendment 7). A destination that refuses still fails the delete, and the
/// metadata store, deleted only after every destination, keeps what was
/// refused listed for the next pass: the sink's half of FR-GC-010.
/// </summary>
/// <remarks>
/// Every delete a pass makes through a set's store, a sweep's, a collector's
/// or a convergence's, reaches each destination that holds the set. The sink
/// asked the first, then the next, so each delete waited out a round trip for
/// every destination in turn.
/// </remarks>
[TestClass]
public sealed class SinkDeleteAheadTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string VaultA => Path.Combine(_harness.WorkPath, "vault-a");

    private string VaultB => Path.Combine(_harness.WorkPath, "vault-b");

    private string MetadataRoot => Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId);

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ASinkDelete_IsSentToEveryDestinationAtOnce()
    {
        var gauge = new DeleteGauge(_ => TimeSpan.FromMilliseconds(200));
        await using var runtime = await StartAsync(gauge);
        var (sink, snapshot, blob) = await BackedUpAsync(runtime);

        gauge.Arm();
        foreach (var key in new[] { snapshot, blob })
        {
            Assert.AreEqual(DeleteOutcome.Deleted, (await sink.DeleteAsync(key, DeleteConditions.None, Timeout)).Outcome);
            Assert.IsFalse(await HoldsAsync(VaultA, key) || await HoldsAsync(VaultB, key), key.Value);
        }

        Assert.AreEqual(2, gauge.PeakDestinations, "the sink asked one destination, then the next");
        Assert.IsFalse(await HoldsAsync(MetadataRoot, snapshot));
    }

    [TestMethod]
    public async Task ASinkDelete_IsAnsweredOnlyOnceTheSlowestDestinationHasAnswered()
    {
        // vault-a answers at once and vault-b long after, so a sink that
        // answered at the first destination's answer would leave vault-b's.
        var gauge = new DeleteGauge(destination => destination == "vault-b" ? TimeSpan.FromMilliseconds(500) : TimeSpan.Zero);
        await using var runtime = await StartAsync(gauge);
        var (sink, snapshot, blob) = await BackedUpAsync(runtime);

        gauge.Arm();
        foreach (var key in new[] { snapshot, blob })
        {
            Assert.AreEqual(DeleteOutcome.Deleted, (await sink.DeleteAsync(key, DeleteConditions.None, Timeout)).Outcome);
            Assert.IsFalse(await HoldsAsync(VaultB, key), $"the delete answered before vault-b did for {key}");
        }

        Assert.IsFalse(await HoldsAsync(MetadataRoot, snapshot), "the metadata store goes once every destination has");
    }

    [TestMethod]
    public async Task ARefusalAtTheFirstDestination_FailsTheDeleteOnlyOnceTheOtherHasAnswered_AndLeavesItListed()
    {
        // vault-a, first by priority, refuses from the call itself, as a local
        // store's delete does; vault-b is still asked, and answers long after.
        var gauge = new DeleteGauge(destination => destination == "vault-b" ? TimeSpan.FromMilliseconds(500) : TimeSpan.Zero)
        {
            Failing = "vault-a",
        };
        await using var runtime = await StartAsync(gauge);
        var (sink, snapshot, blob) = await BackedUpAsync(runtime);

        gauge.Arm();
        foreach (var key in new[] { snapshot, blob })
        {
            await Assert.ThrowsExactlyAsync<IOException>(
                async () => await sink.DeleteAsync(key, DeleteConditions.None, Timeout));

            Assert.IsTrue(await HoldsAsync(VaultA, key), $"vault-a refused {key}, and keeps it");
            Assert.IsFalse(await HoldsAsync(VaultB, key), $"the delete failed before vault-b answered for {key}");
            Assert.Contains(
                key.Value, (await KeysAsync(sink, key.Value[..key.Value.IndexOf('/', StringComparison.Ordinal)] + "/"))
                    .Select(listed => listed.Value).ToList(),
                $"{key} must stay listed, or no later pass condemns it again");
        }

        Assert.IsTrue(await HoldsAsync(MetadataRoot, snapshot), "the metadata store goes last, so a refusal leaves it");
    }

    /// <summary>A run of the set to both destinations, and a snapshot and a blob each holds.</summary>
    private async Task<(IObjectStore Sink, ObjectKey Snapshot, ObjectKey Blob)> BackedUpAsync(ServiceRuntime runtime)
    {
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);

        var sink = (await runtime.ArchiveForAsync(set, Timeout)).Store;
        var snapshot = (await KeysAsync(sink, "snapshots/")).First();
        var blob = (await KeysAsync(sink, "blobs/")).First();
        foreach (var key in new[] { snapshot, blob })
        {
            Assert.IsTrue(await HoldsAsync(VaultA, key) && await HoldsAsync(VaultB, key), $"the premise: both destinations hold {key}");
        }

        Assert.IsTrue(await HoldsAsync(MetadataRoot, snapshot), "the premise: the metadata store holds the snapshot");
        return (sink, snapshot, blob);
    }

    private async Task<ServiceRuntime> StartAsync(DeleteGauge gauge)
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
                    Destinations = [new SetDestinationReference { Ref = "vault-a" }, new SetDestinationReference { Ref = "vault-b" }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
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

    private async Task<bool> HoldsAsync(string root, ObjectKey key)
    {
        // A local destination holds each repository it receives under its own directory.
        var replica = root == MetadataRoot ? root : Assert.ContainsSingle(Directory.GetDirectories(root));
        return (await new LocalFileSystemObjectStore(replica).GetMetadataAsync(key, Timeout)).Found;
    }

    private async Task<List<ObjectKey>> KeysAsync(IObjectStore store, string prefix)
    {
        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, Timeout))
        {
            keys.Add(entry.Key);
        }

        return keys;
    }

    /// <summary>
    /// Once armed, refuses each delete the destination named
    /// <see cref="Failing"/> is asked by throwing from the call itself, as a
    /// local store's delete does. Holds each one any other is asked for as
    /// long as that destination's hold, and counts the destinations with one
    /// held at once.
    /// </summary>
    private sealed class DeleteGauge(Func<string, TimeSpan> holdAt)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, int> _held = new(StringComparer.Ordinal);
        private volatile bool _armed;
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

        public void Arm() => _armed = true;

        public IObjectStore Wrap(string destination, IObjectStore inner) => new Held(this, destination, inner);

        private ValueTask<DeleteResult> DeleteAsync(
            string destination, IObjectStore inner, ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            if (!_armed)
            {
                return inner.DeleteAsync(key, conditions, cancellationToken);
            }

            return string.Equals(destination, Failing, StringComparison.Ordinal)
                ? throw new IOException($"Injected fault: the delete of '{key}' at '{destination}' failed.")
                : HeldDeleteAsync(destination, inner, key, conditions, cancellationToken);
        }

        private async ValueTask<DeleteResult> HeldDeleteAsync(
            string destination, IObjectStore inner, ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _held[destination] = _held.GetValueOrDefault(destination) + 1;
                _peakDestinations = Math.Max(_peakDestinations, _held.Count(pair => pair.Value > 0));
            }

            try
            {
                await Task.Delay(holdAt(destination), cancellationToken);
                return await inner.DeleteAsync(key, conditions, cancellationToken);
            }
            finally
            {
                lock (_gate)
                {
                    _held[destination]--;
                }
            }
        }

        private sealed class Held(DeleteGauge gauge, string destination, IObjectStore inner) : IObjectStore
        {
            public StoreCapabilities Capabilities => inner.Capabilities;

            public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
                inner.GetMetadataAsync(key, cancellationToken);

            public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
                inner.OpenReadAsync(key, range, cancellationToken);

            public ValueTask<PutResult> PutAsync(
                ObjectKey key,
                Func<CancellationToken, ValueTask<Stream>> openContent,
                PutConditions conditions,
                CancellationToken cancellationToken) =>
                inner.PutAsync(key, openContent, conditions, cancellationToken);

            public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
                inner.ListAsync(prefix, options, cancellationToken);

            public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
                gauge.DeleteAsync(destination, inner, key, conditions, cancellationToken);
        }
    }
}
