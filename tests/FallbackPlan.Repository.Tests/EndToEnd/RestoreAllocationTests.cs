using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a restore allocates for each small file it assembles where the file
/// lands (NFR-PERF-001: memory bounded by configuration, not by input; ADR-0230
/// Amendment 2's last trim). A file of one segment is written once, and a
/// write buffer made for it and let go is garbage the collector must reach for
/// every file a restore of many small ones writes. This holds what assembling
/// the median such file allocates, past a warm first file, to less than the
/// 64 KiB one such buffer would be on its own.
/// </summary>
/// <remarks>
/// Allocation is counted process-wide, since a read may complete on another
/// thread, so the class runs alone. The median is held rather than the mean,
/// for the reason <see cref="ArchiveAllocationTests"/> gives: a reader grows
/// what it keeps for a run on the file that first needs it, whichever that is.
/// </remarks>
[DoNotParallelize] // Counts every allocation the process makes.
[TestClass]
public sealed class RestoreAllocationTests : ArchiveTestHarness
{
    private const int Files = 48;

    private const int FileBytes = 8_000;

    /// <summary>
    /// What assembling the median small file may allocate: half of a 64 KiB
    /// write buffer. Its segment's plaintext, the record's decryption and the
    /// spool's own handle and stream are a few kilobytes beside it.
    /// </summary>
    private const double BytesPerFile = 32 * 1024;

    [TestMethod]
    public async Task AssemblingManySmallFiles_WhereTheyLand_AllocatesNoWriteBufferForEachFile()
    {
        var (manifests, store, keys, catalogue) = await PublishAsync();
        using var held = keys;
        using var heldCatalogue = catalogue;
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);

        var landing = Path.Combine(SpoolDirectory, "landed");
        Directory.CreateDirectory(landing);
        var engine = new RestoreEngine(reader, landing);

        // Once, so that what the reader sets up for its first file is not counted.
        await AssembleAsync(engine, manifests[0], Path.Combine(landing, "warm.bin"));

        // Every segment held ahead, as a restore's read ahead holds a batch's,
        // so what is counted is the file's assembly and not its blob's fetch.
        _ = await reader.PrefetchAsync(
            [.. manifests.Skip(1).Select(manifest => manifest.SegmentReferences[0].ObjectId)], CancellationToken.None);

        var perFile = new long[Files - 1];
        for (var file = 1; file < Files; file++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            await AssembleAsync(engine, manifests[file], Path.Combine(landing, $"file-{file:D3}.bin"));
            perFile[file - 1] = GC.GetTotalAllocatedBytes(precise: true) - before;
        }

        Array.Sort(perFile);
        var median = perFile[perFile.Length / 2];
        Assert.IsLessThan(
            BytesPerFile,
            (double)median,
            string.Create(CultureInfo.InvariantCulture,
                $"assembling {Files - 1} files of {FileBytes} bytes allocated {median} bytes for the median file, {perFile.Sum()} in all"));
    }

    private static async Task AssembleAsync(RestoreEngine engine, FileVersionManifest manifest, string path)
    {
        var result = await engine.AssembleFileAsync(manifest, path, CancellationToken.None);
        Assert.IsTrue(result.Success, result.FailureDetail);
        Assert.AreEqual(FileBytes, new FileInfo(path).Length);
    }

    /// <summary>
    /// <see cref="Files"/> small incompressible files of one segment each, at
    /// the format this build creates, with their catalogue and manifests.
    /// </summary>
    private async Task<(List<FileVersionManifest> Manifests, LocalFileSystemObjectStore Store, RepositoryKeySet Keys, CatalogueDb Catalogue)>
        PublishAsync()
    {
        var source = new FakeFileSystemSource();
        for (var index = 0; index < Files; index++)
        {
            var content = new byte[FileBytes];
            new Random(20_261_207 + index).NextBytes(content);
            source.AddFile($"data/file-{index:D3}.bin", content, fileId: (ulong)(30_000 + index));
        }

        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "catalogue.db"), Repo);
        var spool = Path.Combine(SpoolDirectory, "publish");
        Directory.CreateDirectory(spool);
        var snapshot = Enumerable.Repeat((byte)0x7a, 16).ToArray();
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool, FormatLimits.FormatVersion, observer: null, catalogue)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = snapshot,
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "restore-allocation-tests/1.0",
                },
                CancellationToken.None);

        var plan = RestorePlanner.Plan(catalogue, snapshot, string.Empty, RestoreTargetProfile.ForLocalPlatform());
        var files = plan.Items.Where(item => item.Kind == EntryKind.File).ToList();
        Assert.HasCount(Files, files);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        var manifests = new List<FileVersionManifest>(Files);
        foreach (var item in files)
        {
            var read = await reader.ReadSegmentAsync(item.ObjectId, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, $"{item.Path}'s manifest: {read.Detail}");
            var manifest = FileVersionManifestCodec.Decode(read.Plaintext!);
            Assert.HasCount(1, manifest.SegmentReferences, $"{item.Path} is one segment");
            manifests.Add(manifest);
        }

        return (manifests, store, keys, catalogue);
    }
}
