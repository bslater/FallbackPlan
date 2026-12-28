using System.Text.RegularExpressions;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The service's <c>verify</c> and <c>check</c> sweep a set's blobs eight at
/// once at the destination it ships to, and count and name what fails as a
/// sweep of one blob at a time did: a check names the blobs that fail in
/// listing order (FR-VER-004; ADR-0249).
/// </summary>
/// <remarks>
/// A direct-ship set's blobs are read where they were shipped, a round trip
/// away. A sweep one blob at a time waited out every round trip of every
/// blob.
/// </remarks>
[TestClass]
public sealed class ServiceVerifySweepAheadTests : IDisposable
{
    private static readonly Regex Named = new(@"blob (blobs/\S+):", RegexOptions.CultureInvariant);

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task AVerify_VerifiesEightBlobsAtOnce_AndNoMore_AndCountsEveryBlob()
    {
        var gauge = new BlobReadGauge(TimeSpan.FromMilliseconds(20)) { Holding = false };
        await using var runtime = await StartAsync(gauge);
        await BackUpAsync(runtime, runs: 10);
        var shipped = await ShippedAsync();
        Assert.IsGreaterThan(8, shipped.Length, "premise: the destination holds more blobs than a window does");

        gauge.Holding = true;
        Assert.IsInstanceOfType<VerificationResult>(
            await new ServiceCommandHandler(runtime, RemoteBindingState.Off).ExecuteAsync(new VerifyCommand("digest"), Timeout),
            out var verified);

        Assert.AreEqual(8, gauge.PeakHeld, "the sweep verifies eight blobs at once, and no more");
        Assert.AreEqual(0, gauge.Held);
        Assert.IsGreaterThanOrEqualTo(shipped.Length, verified.ObjectsChecked, "every shipped blob is examined");
        Assert.AreEqual(0, verified.Failures);
    }

    [TestMethod]
    public async Task ACheck_NamesTheBlobsThatFailInListingOrder_ThoughTheirAnswersComeBackLastFirst()
    {
        var gauge = new BlobReadGauge(TimeSpan.FromMilliseconds(10)) { LastFirst = true, Holding = false };
        await using var runtime = await StartAsync(gauge);
        await BackUpAsync(runtime, runs: 10);
        var shipped = await ShippedAsync();
        var damaged = shipped.Where((_, index) => index % 4 == 1).ToArray();
        foreach (var key in damaged)
        {
            var path = Path.Combine(ReplicaOf(Vault), key.Replace('/', Path.DirectorySeparatorChar));
            var bytes = await File.ReadAllBytesAsync(path, Timeout);
            bytes[200] ^= 0x5A;
            await File.WriteAllBytesAsync(path, bytes, Timeout);
        }

        gauge.Holding = true;
        Assert.IsInstanceOfType<CheckResult>(
            await new ServiceCommandHandler(runtime, RemoteBindingState.Off).ExecuteAsync(new CheckCommand("digest"), Timeout),
            out var check);

        Assert.IsGreaterThan(1, gauge.PeakHeld, "premise: the blobs were verified together");
        CollectionAssert.AreEqual(
            damaged,
            check.Findings.Select(finding => Named.Match(finding)).Where(match => match.Success)
                .Select(match => match.Groups[1].Value).ToArray(),
            string.Join(Environment.NewLine, check.Findings));
    }

    /// <summary>Backs the set up once a run, a new file each run, so each run ships blobs of its own.</summary>
    private async Task BackUpAsync(ServiceRuntime runtime, int runs)
    {
        var set = runtime.Configuration.BackupSets.Single();
        for (var run = 0; run < runs; run++)
        {
            _harness.WriteSourceFile($"docs/run{run}.txt", new string((char)('a' + run), 3_000 + run));
            var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
            Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        }
    }

    private async Task<ServiceRuntime> StartAsync(BlobReadGauge gauge)
    {
        Directory.CreateDirectory(Vault);
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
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
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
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
                ReplicaStoreDecorator = (_, inner) => gauge.Wrap(inner),
            },
            Timeout);
    }

    private static string ReplicaOf(string vault) => Assert.ContainsSingle(Directory.GetDirectories(vault));

    /// <summary>The blobs shipped to the destination, in its listing order.</summary>
    private async Task<string[]> ShippedAsync()
    {
        var keys = new List<string>();
        await foreach (var entry in new LocalFileSystemObjectStore(ReplicaOf(Vault))
            .ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, Timeout))
        {
            keys.Add(entry.Key.Value);
        }

        return [.. keys];
    }
}
