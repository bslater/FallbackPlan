using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic rebuild reports missing each object its walk needed and its
/// scan did not find, each once (FR-MAN-009; specification 01 §5): an
/// alternate stream as a segment is, and every one of them however many
/// there are.
/// </summary>
/// <remarks>
/// What a rebuild still needs is kept beside the catalogue and read back a
/// page at a time once the last footer is read, so a repository that has
/// lost more objects than a page holds is the case that reads past one.
/// </remarks>
[TestClass]
public sealed class ForensicMissingTests : ArchiveTestHarness
{
    [TestMethod]
    public async Task AFilesAlternateStream_IsNeeded_AsItsContentIs()
    {
        var source = new FakeFileSystemSource();
        var tagged = source.AddFile("tagged.txt", [1, 2, 3]);
        tagged.AlternateStreams["Zone.Identifier"] = "[ZoneTransfer]\nZoneId=3"u8.ToArray();
        var (store, credential) = await PublishWithoutTheDataAsync("stream", source);
        using var _credential = credential;

        var report = await RebuildAsync("stream", store, credential);

        // The file's one segment and its stream.
        Assert.AreEqual(2, report.Findings.Count(finding => finding.Kind == DamageKind.MissingBlob));
    }

    [TestMethod]
    public async Task MoreMissingThanAPageHolds_AreEachReported()
    {
        var source = new FakeFileSystemSource();
        for (var file = 0; file < 4_200; file++)
        {
            source.AddFile(string.Create(CultureInfo.InvariantCulture, $"d{file / 100:D2}/f{file:D4}.bin"), BitConverter.GetBytes(file));
        }

        var (store, credential) = await PublishWithoutTheDataAsync("many", source);
        using var _credential = credential;

        var report = await RebuildAsync("many", store, credential);

        Assert.AreEqual(4_200, report.Findings.Count(finding => finding.Kind == DamageKind.MissingBlob));
    }

    private async Task<ForensicReport> RebuildAsync(string name, LocalFileSystemObjectStore store, RepositoryWriteCredential credential)
    {
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
        Assert.IsFalse(report.TargetSatisfied);
        return report;
    }

    /// <summary>Publishes <paramref name="source"/>, then deletes every index object and every data blob.</summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheDataAsync(
        string name, FakeFileSystemSource source)
    {
        var root = Path.Combine(SpoolDirectory, name + "-store");
        var store = new LocalFileSystemObjectStore(root);
        using var keys = CreateKeys();
        var credential = CreateCredential();

        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, name + "-sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);
        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0x66, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-missing-tests/1.0",
            },
            CancellationToken.None);

        foreach (var plane in new[] { "index", Path.Combine("blobs", "data") })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, plane), "*", SearchOption.AllDirectories).ToList())
            {
                File.Delete(file);
            }
        }

        return (store, credential);
    }
}
