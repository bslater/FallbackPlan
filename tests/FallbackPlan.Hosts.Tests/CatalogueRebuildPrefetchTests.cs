using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A catalogue rebuilt over a destination's copy reads its folders' records
/// where the index plane it rebuilt first says they are, a folder's records
/// fetched together rather than one read each (FR-MAN-002; ADR-0251).
/// </summary>
/// <remarks>
/// A restore source, an adoption and a heal each rebuild a catalogue over a
/// copy a round trip away, a peer's over the retrieval session. Each file's
/// manifest was one read of that copy before the next.
/// </remarks>
[TestClass]
public sealed class CatalogueRebuildPrefetchTests : IDisposable
{
    private const int Folders = 4;
    private const int FilesInAFolder = 10;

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
    public async Task ARebuildOverADestination_ReadsAFoldersManifestsInAFewReads_NotOneEach()
    {
        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        var archive = await runtime.ArchiveForAsync(set, Timeout);

        var replica = new LocalFileSystemObjectStore(Assert.ContainsSingle(Directory.GetDirectories(Vault)));
        var counted = new MetadataReads(replica);
        var blobs = 0;
        await foreach (var _ in replica.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, Timeout))
        {
            blobs++;
        }

        var warnings = new List<string>();
        using var reader = await CatalogueRebuild.OpenMetadataReaderAsync(counted, archive.Repository, Timeout);
        using var catalogue = CatalogueDb.Open(Path.Combine(_harness.WorkPath, "rebuilt.db"), archive.Repository.RepositoryId);
        counted.Count();
        var projected = await CatalogueRebuild.RebuildIntoAsync(
            runtime, catalogue, counted, archive.Repository, reader, warnings, Timeout);

        Assert.AreEqual(Folders * FilesInAFolder, projected.FileVersions, string.Join(Environment.NewLine, warnings));
        Assert.AreEqual(0, projected.Missing);
        Assert.IsLessThanOrEqualTo(
            2 * blobs + Folders, counted.Reads,
            $"{counted.Reads} reads of {blobs} metadata blobs, for {Folders * FilesInAFolder} files in {Folders} folders");
    }

    private async Task<ServiceRuntime> StartAsync()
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
        for (var folder = 0; folder < Folders; folder++)
        {
            for (var file = 0; file < FilesInAFolder; file++)
            {
                _harness.WriteSourceFile($"docs/folder-{folder}/file-{file:D2}.txt", $"file {file} of folder {folder}");
            }
        }

        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }

    /// <summary>Counts the reads of metadata blobs once told to.</summary>
    private sealed class MetadataReads(IObjectStore inner) : IObjectStore
    {
        private int _reads;
        private bool _counting;

        public int Reads => Volatile.Read(ref _reads);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Count() => Volatile.Write(ref _counting, true);

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _counting) && key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _reads);
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
