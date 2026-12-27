using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// A sweep judges and deletes eight condemned snapshots at a time, then eight
/// condemned blobs at a time (ADR-0247 and its Amendment 2), and what a pass
/// deletes and defers is as FR-GC-006 says it: what it finds and counts is
/// told in the order its tombstones are listed, as a sweep one object at a
/// time would tell it, and a sweep that stops leaves no delete running.
/// </summary>
/// <remarks>
/// <para>
/// A sweep asked for each condemned blob's length and then deleted it, one
/// blob after another. Through a set's ship sink the length is asked of the
/// destinations and the delete is sent to each of them in turn, so a pass
/// that let go a year of snapshots waited out several round trips for every
/// blob they alone reached. Its snapshots went the same way, one delete
/// sent to each destination after another.
/// </para>
/// <para>
/// The world is eleven daily backups, each with a file of its own content
/// large enough that the day's snapshot alone reaches a data blob. A pass
/// after the tenth tombstones the nine that expire and their blobs, and the
/// eleventh backup runs their grace out, so the measured pass has more
/// condemned snapshots, and more condemned blobs, than fit in its window.
/// The measured pass keeps the newest two snapshots rather than one, so it
/// condemns nothing the last backup pushed out: every tombstone it lists is
/// one it acts on, and none waits in its window, not yet eligible, in a
/// place a delete could have had.
/// </para>
/// </remarks>
[TestClass]
public sealed class SweepDeleteAheadTests : IDisposable
{
    private const int Days = 11;
    private const string PassphraseText = "sweep-delete-ahead-passphrase!!!";
    private static readonly string SetId = new('b', 32);
    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MeasuredPassAt = Day1.AddDays(Days - 1).AddHours(1);

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-sweep-delete-ahead-tests", Guid.NewGuid().ToString("n"));

    private SetStore? _setStore;

    public SweepDeleteAheadTests()
    {
        Directory.CreateDirectory(StateDirectory);
        WriteOnlyInstallation.Provision(StateDirectory, PassphraseText);
        Directory.CreateDirectory(SourceRoot);

        CaptureDay.HoldToOneDay();
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('e', 32),
                    Name = "vault",
                    Kind = DestinationKind.LocalPath,
                    Path = Directory.CreateDirectory(Path.Combine(_root, "vault")).FullName,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = SetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = SourceRoot }],
                    Schedule = "every 4h",
                    Retention = Policy,
                    Destinations = [new SetDestinationReference { Ref = "vault", Retention = new RetentionConfiguration() }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(StateDirectory, "config.json"));
    }

    private static RetentionConfiguration Policy => new() { KeepDaily = 1, MinGenerations = 1 };

    private static RetentionConfiguration MeasuredPolicy => Policy with { MinGenerations = 2 };

    private string ArchivesRoot => Path.Combine(_root, "archives");

    private string RepoPath => Directory.GetDirectories(Path.Combine(_root, "vault")).Single();

    private string StateDirectory => Path.Combine(_root, "state");

    private string SourceRoot => Path.Combine(_root, "source");

    private SetStore SetStore => _setStore ??= new SetStore(ArchivesRoot, StateDirectory, SetId);

    private WriterId Writer => WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId);

    [TestMethod]
    public async Task ASweep_DeletesEightCondemnedBlobsAtOnce_ThroughAStoreWithARoundTrip()
    {
        await ArmedAtSweepAsync();
        var gauge = new DeleteGauge(SetStore, "blobs/", _ => TimeSpan.FromMilliseconds(100));

        var report = await RunAsync(gauge, CancellationToken.None);

        Assert.IsGreaterThan(8, gauge.Asked, "the premise: more condemned blobs than the window holds");
        Assert.AreEqual(8, gauge.Peak);
        Assert.AreEqual(gauge.Asked, report.Swept!.DeletedBlobs.Count, "every blob the sweep sent a delete for went");
    }

    [TestMethod]
    public async Task WhatASweepFinds_IsToldInTheOrderItsTombstonesAreListed_HoweverItsDeletesAreAnswered()
    {
        await ArmedAtSweepAsync();
        var refusing = new DeleteFaultingObjectStore(SetStore);
        refusing.ArmRefuse(key => key.StartsWith("blobs/", StringComparison.Ordinal));

        // Each delete is answered sooner than the one asked before it, so a
        // sweep that told each answer as it came would tell them backwards.
        var gauge = new DeleteGauge(refusing, "blobs/", asked => TimeSpan.FromMilliseconds(40 * (8 - (asked % 8))));

        var report = await RunAsync(gauge, CancellationToken.None);

        var refused = report.Swept!.Findings
            .Where(finding => finding.StartsWith("deferred: blob ", StringComparison.Ordinal))
            .Select(finding => TombstoneKeys.ForBlob(
                BlobId.FromBytes(Convert.FromHexString(finding["deferred: blob ".Length..].Split(' ')[0]))).Value)
            .ToList();
        Assert.IsGreaterThan(8, refused.Count, "the premise: more refusals than the window holds");
        CollectionAssert.AreEqual(refused.Order(StringComparer.Ordinal).ToList(), refused);
        Assert.AreEqual(refused.Count, report.Swept.Deferred);
    }

    [TestMethod]
    public async Task ACancelledSweep_LeavesNoDeleteRunning()
    {
        await ArmedAtSweepAsync();
        using var cancellation = new CancellationTokenSource();
        var gauge = new DeleteGauge(SetStore, "blobs/", _ => TimeSpan.FromMilliseconds(200), onFirst: cancellation.Cancel);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await RunAsync(gauge, cancellation.Token));

        Assert.AreEqual(0, gauge.Held, "every delete sent is answered before the sweep returns");
    }

    [TestMethod]
    public async Task ASweep_DeletesEightCondemnedSnapshotsAtOnce_ThroughAStoreWithARoundTrip()
    {
        await ArmedAtSweepAsync();
        var gauge = new DeleteGauge(SetStore, "snapshots/", _ => TimeSpan.FromMilliseconds(100));

        var report = await RunAsync(gauge, CancellationToken.None);

        Assert.IsGreaterThan(8, gauge.Asked, "the premise: more condemned snapshots than the window holds");
        Assert.AreEqual(8, gauge.Peak);
        Assert.AreEqual(gauge.Asked, report.Swept!.DeletedSnapshots.Count, "every snapshot the sweep sent a delete for went");
    }

    [TestMethod]
    public async Task WhatASweepFindsOfItsSnapshots_IsToldInTheOrderTheirTombstonesAreListed_HoweverTheirDeletesAreAnswered()
    {
        await ArmedAtSweepAsync();
        var listed = await SnapshotsInTombstoneOrderAsync();
        var refusing = new DeleteFaultingObjectStore(SetStore);
        refusing.ArmRefuse(key => key.StartsWith("snapshots/", StringComparison.Ordinal));
        var gauge = new DeleteGauge(refusing, "snapshots/", asked => TimeSpan.FromMilliseconds(40 * (8 - (asked % 8))));

        var report = await RunAsync(gauge, CancellationToken.None);

        var refused = report.Swept!.Findings
            .Where(finding => finding.StartsWith("deferred: snapshot ", StringComparison.Ordinal))
            .Select(finding => finding["deferred: snapshot ".Length..][..12])
            .ToList();
        Assert.IsGreaterThan(8, refused.Count, "the premise: more refusals than the window holds");
        CollectionAssert.AreEqual(listed.Where(refused.Contains).ToList(), refused);
        Assert.AreEqual(refused.Count, report.Swept.Deferred, "each refusal is counted once, and nothing else is deferred");
        Assert.IsEmpty(report.Swept.DeletedBlobs, "a refused snapshot holds back every blob it reaches");
    }

    [TestMethod]
    public async Task ACancelledSweep_LeavesNoSnapshotDeleteRunning()
    {
        await ArmedAtSweepAsync();
        using var cancellation = new CancellationTokenSource();
        var gauge = new DeleteGauge(SetStore, "snapshots/", _ => TimeSpan.FromMilliseconds(200), onFirst: cancellation.Cancel);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await RunAsync(gauge, cancellation.Token));

        Assert.AreEqual(0, gauge.Held, "every delete sent is answered before the sweep returns");
    }

    [TestMethod]
    public async Task TheTombstonesOfSnapshotsThatWent_AreClearedEightAtOnce_ThroughAStoreWithARoundTrip()
    {
        await ArmedAtSweepAsync();
        var measured = await RunAsync(SetStore, CancellationToken.None);
        Assert.AreEqual(Days - 2, measured.Swept!.DeletedSnapshots.Count, "the premise: every tombstoned snapshot goes");

        // The backup before the measured pass took the grace clock a
        // generation past the tombstones' grace, so the next pass clears them.
        var gauge = new DeleteGauge(SetStore, "tombstones/04/", _ => TimeSpan.FromMilliseconds(100));
        await RunAsync(gauge, CancellationToken.None);

        Assert.AreEqual(Days - 2, gauge.Asked, "every gone snapshot's tombstone is cleared");
        Assert.AreEqual(8, gauge.Peak);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    private static byte[] Bulk(int day)
    {
        var bytes = new byte[200 * 1024];
        new Random(day + 11).NextBytes(bytes);
        return bytes;
    }

    /// <summary>
    /// The backups of every day but the last, a pass that tombstones what
    /// expires, and the last day's backup, which runs their grace out.
    /// </summary>
    private async Task ArmedAtSweepAsync()
    {
        for (var day = 0; day < Days - 1; day++)
        {
            await BackUpAsync(day);
        }

        var tombstoned = await RunAsync(SetStore, CancellationToken.None, Day1.AddDays(Days - 2).AddHours(1), Policy);
        Assert.AreEqual(0, tombstoned.Swept!.Deleted, "the grace cannot have run yet");

        await BackUpAsync(Days - 1);
    }

    private async Task BackUpAsync(int day)
    {
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), $"day {day} content");
        File.WriteAllBytes(Path.Combine(SourceRoot, "bulk.bin"), Bulk(day));
        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, Day1.AddDays(day), CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));
    }

    /// <summary>
    /// The first twelve hex digits of each listed snapshot's identity, in the
    /// order its tombstone's key sorts: the order a sweep lists them in.
    /// </summary>
    private async Task<List<string>> SnapshotsInTombstoneOrderAsync()
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(
            new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);
        var survey = await SetStore.OpenForAsync(
            () => StagingMark.SurveyAsync(SetStore, opened.Repository, CancellationToken.None));
        return survey.Snapshots
            .OrderBy(
                snapshot => TombstoneKeys.For((byte)ObjectType.SnapshotManifest, snapshot.ManifestObjectId.ToArray()).Value,
                StringComparer.Ordinal)
            .Select(snapshot => snapshot.Fact.SnapshotId[..12])
            .ToList();
    }

    private async Task<RetentionReport> RunAsync(
        IObjectStore store, CancellationToken cancellationToken, DateTimeOffset? now = null, RetentionConfiguration? policy = null)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(
            new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);
        var sync = DestinationSyncStore.Open(StateDirectory);
        return await SetStore.OpenForAsync(() => RetentionRunner.RunAsync(
            store, opened.Repository, policy ?? MeasuredPolicy, [new SetDestinationReference { Ref = "vault" }],
            name => sync.Find(SetId, name), Writer, apply: true,
            (ulong)(now ?? MeasuredPassAt).ToUnixTimeMilliseconds(), cancellationToken, reclaim: opened.Reclaim));
    }

    /// <summary>
    /// Holds each delete of a key under <paramref name="prefix"/> a time
    /// chosen by how many were asked before it, and counts how many are held
    /// at once.
    /// </summary>
    private sealed class DeleteGauge(IObjectStore inner, string prefix, Func<int, TimeSpan> hold, Action? onFirst = null)
        : IObjectStore
    {
        private readonly Lock _gate = new();
        private int _asked;
        private int _held;
        private int _peak;

        public int Asked
        {
            get
            {
                lock (_gate)
                {
                    return _asked;
                }
            }
        }

        public int Held
        {
            get
            {
                lock (_gate)
                {
                    return _held;
                }
            }
        }

        public int Peak
        {
            get
            {
                lock (_gate)
                {
                    return _peak;
                }
            }
        }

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

        public async ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            if (!key.Value.StartsWith(prefix, StringComparison.Ordinal))
            {
                return await inner.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
            }

            int asked;
            lock (_gate)
            {
                asked = _asked++;
                _peak = Math.Max(_peak, ++_held);
            }

            try
            {
                if (asked == 0)
                {
                    onFirst?.Invoke();
                }

                await Task.Delay(hold(asked), cancellationToken).ConfigureAwait(false);
                return await inner.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _held--;
                }
            }
        }
    }
}
