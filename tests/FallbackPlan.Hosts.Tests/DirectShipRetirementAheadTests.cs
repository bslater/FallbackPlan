using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A direct-ship run retires at every destination it wrote at once, each
/// judging from what it holds itself (ADR-0242 Amendment 8; FR-MAN-017). A
/// destination whose retirement fails keeps its deltas, and the others still
/// retire theirs.
/// </summary>
/// <remarks>
/// A run that wrote two destinations retired at the first, then at the
/// second. Each retirement lists that destination's checkpoints and journal,
/// opens what it has not read, and deletes, every one a round trip through
/// that destination alone, so the run waited out each destination's in turn.
/// </remarks>
[TestClass]
public sealed class DirectShipRetirementAheadTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(4));
    private ServiceRuntime? _runtime;

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string SecondVault => Path.Combine(_harness.WorkPath, "vault-two");

    private string MetadataRoot => Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId);

    // A local destination holds each repository it receives under its own directory.
    private string Replica => Assert.ContainsSingle(Directory.GetDirectories(Vault));

    private string SecondReplica => Assert.ContainsSingle(Directory.GetDirectories(SecondVault));

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ADirectShipRun_RetiresAtEveryDestinationItWrote_AtOnce()
    {
        var gauge = new RetirementGauge(TimeSpan.FromMilliseconds(200));
        var carried = await CheckpointedAtBothAsync(gauge.Wrap);

        gauge.Arm();
        await BackUpAsync("third");

        Assert.AreEqual(2, gauge.PeakDestinations, "the run retired at one destination, then at the next");
        Assert.IsFalse((await DeltasAtTheirKeysAsync(MetadataRoot)).Overlaps(carried));
        Assert.IsFalse((await DeltasAtTheirKeysAsync(Replica)).Overlaps(carried));
        Assert.IsFalse((await DeltasAtTheirKeysAsync(SecondReplica)).Overlaps(carried));
    }

    [TestMethod]
    public async Task ADestinationWhoseRetirementFails_KeepsItsDeltas_AndTheOtherStillRetiresAll()
    {
        // The failing destination answers at once and the other long after,
        // so a run that stopped at the first answer would leave the other's.
        var gauge = new RetirementGauge(TimeSpan.FromMilliseconds(500)) { Failing = "vault" };
        var carried = await CheckpointedAtBothAsync(gauge.Wrap);

        gauge.Arm();
        await BackUpAsync("third");

        Assert.IsGreaterThan(0, gauge.Refused, "the premise: a delete at the first destination failed");
        Assert.IsTrue(carried.IsSubsetOf(await DeltasAtTheirKeysAsync(Replica)), "a delete that failed took a delta");
        Assert.IsFalse((await DeltasAtTheirKeysAsync(SecondReplica)).Overlaps(carried), "one destination's failure held back another's");
    }

    /// <summary>
    /// Two backups to both destinations, the second of which checkpoints the
    /// first's deltas: the next run settles that checkpoint everywhere.
    /// </summary>
    private async Task<HashSet<DeltaId>> CheckpointedAtBothAsync(
        Func<string, IObjectStore, IObjectStore> decorate)
    {
        Directory.CreateDirectory(Vault);
        Directory.CreateDirectory(SecondVault);
        WriteConfiguration();
        await _harness.SetupAsync();
        _runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
                CheckpointThresholdOverride = 2,
                ReplicaStoreDecorator = decorate,
            },
            Timeout);

        await BackUpAsync("first");
        await BackUpAsync("second");
        var carried = CarriedBy(await LoadAsync(Replica));
        Assert.IsNotEmpty(carried);
        Assert.IsTrue(carried.IsSubsetOf(await DeltasAtTheirKeysAsync(SecondReplica)), "the premise: both destinations hold the carried deltas");
        return carried;
    }

    private async Task BackUpAsync(string name)
    {
        _harness.WriteSourceFile($"docs/{name}.txt", $"{name}: the run's own file");
        var set = _runtime!.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(_runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    [TestCleanup]
    public async Task StopAsync()
    {
        if (_runtime is not null)
        {
            await _runtime.DisposeAsync();
        }
    }

    private static HashSet<DeltaId> CarriedBy(IndexState state) =>
        state.Checkpoints.SelectMany(checkpoint => checkpoint.Checkpoint.SubsumedDeltaIds).ToHashSet();

    private static async Task<HashSet<DeltaId>> DeltasAtTheirKeysAsync(string plane)
    {
        var present = new HashSet<DeltaId>();
        await foreach (var entry in new LocalFileSystemObjectStore(plane)
            .ListAsync(ObjectPrefix.Parse("index/delta/"), ListOptions.Default, CancellationToken.None))
        {
            Assert.IsTrue(MetadataStoreKeys.TryParseIndexDelta(entry.Key, out var deltaId));
            present.Add(deltaId);
        }

        return present;
    }

    private async Task<IndexState> LoadAsync(string plane)
    {
        var store = new LocalFileSystemObjectStore(plane);
        using var passphrase = Passphrase.Create(Environment.GetEnvironmentVariable(_harness.PassphraseVariable)!);
        var (repository, authority) = await RepositoryLifecycle.OpenForReadAsync(store, passphrase, Timeout);
        using (repository)
        using (authority)
        using (var loader = new IndexLoader(store, repository.RepositoryId, repository.Credential))
        {
            var state = await loader.LoadAsync(
                currentGeneration: 0, IndexLoader.GapPatienceGenerations, isSequenceAccountedAsync: null,
                blobState: null, Timeout);
            Assert.IsEmpty(state.Findings, string.Join(" | ", state.Findings.Select(finding => finding.Detail)));
            return state;
        }
    }

    private void WriteConfiguration() => new ClientConfiguration
    {
        SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
        Destinations =
        [
            new DestinationConfiguration
            {
                Id = new string('d', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
            },
            new DestinationConfiguration
            {
                Id = new string('e', 32), Name = "vault-two", Kind = DestinationKind.LocalPath, Path = SecondVault,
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
                Destinations = [new SetDestinationReference { Ref = "vault" }, new SetDestinationReference { Ref = "vault-two" }],
                DirectShip = true,
            },
        ],
    }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

    /// <summary>
    /// Once armed, fails at once each delta delete the destination named
    /// <see cref="Failing"/> is asked, holds each one any other is asked, and
    /// counts the destinations with one held at once.
    /// </summary>
    private sealed class RetirementGauge(TimeSpan hold)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, int> _inFlight = new(StringComparer.Ordinal);
        private volatile bool _armed;
        private int _peakDestinations;
        private int _refused;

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

        public int Refused
        {
            get
            {
                lock (_gate)
                {
                    return _refused;
                }
            }
        }

        public void Arm() => _armed = true;

        public IObjectStore Wrap(string destination, IObjectStore inner) => new Held(this, destination, inner);

        private async ValueTask<DeleteResult> DeleteAsync(
            string destination, IObjectStore inner, ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            if (!_armed || !key.Value.StartsWith("index/delta/", StringComparison.Ordinal))
            {
                return await inner.DeleteAsync(key, conditions, cancellationToken);
            }

            if (string.Equals(destination, Failing, StringComparison.Ordinal))
            {
                lock (_gate)
                {
                    _refused++;
                }

                throw new IOException($"Injected fault: the delete of '{key}' at '{destination}' failed.");
            }

            lock (_gate)
            {
                _inFlight[destination] = _inFlight.GetValueOrDefault(destination) + 1;
                _peakDestinations = Math.Max(_peakDestinations, _inFlight.Count(pair => pair.Value > 0));
            }

            try
            {
                await Task.Delay(hold, cancellationToken);
                return await inner.DeleteAsync(key, conditions, cancellationToken);
            }
            finally
            {
                lock (_gate)
                {
                    _inFlight[destination]--;
                }
            }
        }

        private sealed class Held(RetirementGauge gauge, string destination, IObjectStore inner) : IObjectStore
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
