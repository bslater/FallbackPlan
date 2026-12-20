using System.Runtime.Versioning;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore makes a FIFO again where the target makes one (FR-RST-004,
/// FR-RST-003; ADR-0026 §4 and its 2026-12 amendment): it is made under the
/// existing-destination policy as a link is, given its captured mode and
/// times by path, and counted restored. A target that makes none declares it
/// in the plan and skips it, as before. The restored entry is read back by
/// the product's own scanner, which is what says a FIFO is a FIFO.
/// </summary>
/// <remarks>
/// <para>
/// Where the target takes a FIFO's name and a file's this run restored for
/// one, the FIFO fails naming the file, which keeps its content, as a second
/// file does (FR-RST-005; ADR-0170 Amendment 3); only a volume that folds
/// names, as macOS's does by default, can show that.
/// </para>
/// <para>
/// A resumed run leaves a FIFO standing where it would make one, or beside a
/// file in the way under rename, as it leaves a file already holding its
/// content: not moved aside, not made again, and given its captured metadata
/// again (FR-RST-008; ADR-0109). A run not asked to resume meets that FIFO
/// with its policy, and a resume meets a file at a FIFO's name likewise.
/// </para>
/// </remarks>
[TestClass]
public sealed class RestoreFifoTests : ArchiveTestHarness
{
    private const uint CapturedMode = 0x1A0; // 0640
    private const ulong CapturedModifiedAt = 1_722_000_000_000;

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    public async Task AFifo_IsMadeAgain_WithItsModeAndTimes()
    {
        var (store, keys, catalogue, target) = await PublishAsync(0xE1, "made");
        using var _keys = keys;
        using var _catalogue = catalogue;
        Assert.IsTrue(target.MakesFifos);

        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat((byte)0xE1, 16).ToArray(), string.Empty, target);
        var declared = Assert.ContainsSingle(plan.Degradations.Where(degradation => degradation.Capability == "special-files"));
        Assert.DoesNotContain("FIFOs", declared.Detail, StringComparison.Ordinal);

        var output = Path.Combine(SpoolDirectory, "made-out");
        var receipt = await ExecuteAsync(store, keys, target, plan, output, "made-run");

        Assert.AreEqual(
            RestoreOutcome.Complete, receipt.Outcome,
            string.Join("; ", receipt.Items.Where(item => item.Outcome != "restored").Select(item => $"{item.Path}: {item.Detail}")));
        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        Assert.AreEqual(0UL, item.Bytes);

        var made = await ScanOneAsync(Path.Combine(output, "data"), "pipe");
        Assert.AreEqual(ScanEntryKind.Special, made.Kind);
        Assert.Contains("special-kind: fifo", made.Diagnostics);
        Assert.AreEqual(CapturedMode, made.Metadata.PosixMode!.Value & 0xFFF);
        Assert.AreEqual(CapturedModifiedAt, made.Metadata.ModifiedAt);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [DataRow(ExistingDestinationPolicy.Fail, DisplayName = "fail")]
    [DataRow(ExistingDestinationPolicy.Preserve, DisplayName = "preserve")]
    [DataRow(ExistingDestinationPolicy.Replace, DisplayName = "replace")]
    [DataRow(ExistingDestinationPolicy.WriteBeside, DisplayName = "write beside")]
    public async Task AFifo_WhereAFileStands_IsMadeAsThePolicySays(ExistingDestinationPolicy policy)
    {
        var seed = (byte)(0xE2 + (int)policy);
        var (store, keys, catalogue, target) = await PublishAsync(seed, $"standing-{policy}");
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat(seed, 16).ToArray(), string.Empty, target);

        var output = Path.Combine(SpoolDirectory, $"standing-{policy}-out");
        var standing = Path.Combine(output, "data", "pipe");
        Directory.CreateDirectory(Path.GetDirectoryName(standing)!);
        File.WriteAllText(standing, "someone's file");

        var receipt = await ExecuteAsync(store, keys, target, plan, output, $"standing-{policy}-run", policy);
        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));

        if (policy == ExistingDestinationPolicy.Fail)
        {
            Assert.AreEqual("failed", item.Outcome);
            Assert.Contains("the policy is to fail", item.Detail!, StringComparison.Ordinal);
            Assert.AreEqual("someone's file", File.ReadAllText(standing));
            return;
        }

        Assert.AreEqual("restored", item.Outcome, item.Detail);
        if (policy == ExistingDestinationPolicy.WriteBeside)
        {
            Assert.AreEqual("someone's file", File.ReadAllText(standing), "the file in the way is kept where it stands");
            var beside = item.WrittenAs ?? throw new AssertFailedException("a FIFO made beside names where it was made");
            var besideMade = await ScanOneAsync(Path.Combine(output, "data"), Path.GetFileName(beside));
            Assert.Contains("special-kind: fifo", besideMade.Diagnostics);
            return;
        }

        if (policy == ExistingDestinationPolicy.Preserve)
        {
            Assert.Contains("data/pipe", receipt.Displaced, "the file in the way is moved aside, not lost");
        }

        var made = await ScanOneAsync(Path.Combine(output, "data"), "pipe");
        Assert.Contains("special-kind: fifo", made.Diagnostics);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    public async Task AFifo_WhereAFolderStands_FailsAlone_AndSaysWhy()
    {
        var (store, keys, catalogue, target) = await PublishAsync(0xE8, "folder");
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat((byte)0xE8, 16).ToArray(), string.Empty, target);

        var output = Path.Combine(SpoolDirectory, "folder-out");
        Directory.CreateDirectory(Path.Combine(output, "data", "pipe"));

        var receipt = await ExecuteAsync(store, keys, target, plan, output, "folder-run", ExistingDestinationPolicy.Replace);

        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        Assert.AreEqual("failed", item.Outcome);
        Assert.Contains("a directory occupies this destination", item.Detail!, StringComparison.Ordinal);
        Assert.AreEqual("restored", Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/plain.bin")).Outcome);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    public async Task AFifo_WhoseCaptureNamesFlags_IsMade_AndSaysTheyAreNotGiven()
    {
        var (store, keys, catalogue, target) = await PublishAsync(0xE9, "flagged", ["special-kind: fifo", "file-flags: no-dump"]);
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat((byte)0xE9, 16).ToArray(), string.Empty, target);

        var output = Path.Combine(SpoolDirectory, "flagged-out");
        var receipt = await ExecuteAsync(store, keys, target, plan, output, "flagged-run");

        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        Assert.AreEqual("restored", item.Outcome, item.Detail);
        Assert.Contains("its file flags are not given", item.Detail!, StringComparison.Ordinal);
        Assert.Contains("special-kind: fifo", (await ScanOneAsync(Path.Combine(output, "data"), "pipe")).Diagnostics);
    }

    [TestMethod]
    public async Task AFifo_OnATargetThatMakesNone_IsDeclaredAndSkipped()
    {
        var (store, keys, catalogue, local) = await PublishAsync(0xE7, "none");
        using var _keys = keys;
        using var _catalogue = catalogue;
        var target = local with { MakesFifos = false };

        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat((byte)0xE7, 16).ToArray(), string.Empty, target);
        var declared = Assert.ContainsSingle(plan.Degradations.Where(degradation => degradation.Capability == "special-files"));
        Assert.Contains("FIFOs", declared.Detail, StringComparison.Ordinal);

        var output = Path.Combine(SpoolDirectory, "none-out");
        var receipt = await ExecuteAsync(store, keys, target, plan, output, "none-run");

        Assert.AreEqual(RestoreOutcome.Partial, receipt.Outcome);
        Assert.AreEqual("skipped", Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe")).Outcome);
        Assert.IsFalse(File.Exists(Path.Combine(output, "data", "pipe")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [DataRow(ExistingDestinationPolicy.Fail, DisplayName = "fail")]
    [DataRow(ExistingDestinationPolicy.Preserve, DisplayName = "preserve")]
    [DataRow(ExistingDestinationPolicy.Replace, DisplayName = "replace")]
    public async Task AFifo_TheTargetTakesForAFileThisRunRestored_FailsNamingIt_AndTheFileKeepsItsContent(ExistingDestinationPolicy policy)
    {
        // The file's name sorts first, so it lands first.
        var source = Source();
        source.AddFile("data/Pipe", [5, 5, 5], fileId: 9_302);
        var seed = (byte)(0xEA + (int)policy);
        var (store, keys, catalogue, target) = await PublishAsync(seed, $"folded-{policy}", source: source);
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat(seed, 16).ToArray(), string.Empty, target);

        var output = Path.Combine(SpoolDirectory, $"folded-{policy}-out");
        var receipt = await ExecuteAsync(store, keys, target, plan, output, $"folded-{policy}-run", policy);

        // Judged by the volume the run wrote to, which is the test's own.
        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        if (!VolumeFoldsCase())
        {
            Assert.AreEqual("restored", item.Outcome, item.Detail);
            Assert.AreEqual(ScanEntryKind.Special, (await ScanOneAsync(Path.Combine(output, "data"), "pipe")).Kind);
        }
        else
        {
            Assert.AreEqual("failed", item.Outcome);
            Assert.Contains("this run restored data/Pipe there", item.Detail!, StringComparison.Ordinal);
        }

        Assert.IsEmpty(receipt.Displaced, "nothing the run restored is moved aside by it");
        CollectionAssert.AreEqual(new byte[] { 5, 5, 5 }, File.ReadAllBytes(Path.Combine(output, "data", "Pipe")));
    }

    /// <summary>Whether this test's volume finds a file written in one case when asked for in another.</summary>
    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [DataRow(ExistingDestinationPolicy.Fail, DisplayName = "fail")]
    [DataRow(ExistingDestinationPolicy.Preserve, DisplayName = "preserve")]
    [DataRow(ExistingDestinationPolicy.Replace, DisplayName = "replace")]
    [DataRow(ExistingDestinationPolicy.WriteBeside, DisplayName = "write beside")]
    [UnsupportedOSPlatform("windows")]
    public async Task AResumedRun_LeavesAFifoItMadeEarlier_AndGivesItItsMetadataAgain(ExistingDestinationPolicy policy)
    {
        var seed = (byte)(0xF0 + (int)policy);
        var (store, keys, catalogue, target) = await PublishAsync(seed, $"resumed-{policy}");
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat(seed, 16).ToArray(), string.Empty, target);
        var output = Path.Combine(SpoolDirectory, $"resumed-{policy}-out");
        Assert.AreEqual(RestoreOutcome.Complete, (await ExecuteAsync(store, keys, target, plan, output, $"resumed-{policy}-first", policy)).Outcome);

        // A run cut short may stop after making the FIFO and before giving it its mode.
        var pipe = Path.Combine(output, "data", "pipe");
        File.SetUnixFileMode(pipe, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var before = FileIdOf(pipe);

        var receipt = await ExecuteAsync(store, keys, target, plan, output, $"resumed-{policy}-again", policy, resume: true);

        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        Assert.AreEqual("restored", item.Outcome, item.Detail);
        Assert.IsTrue(item.FoundInPlace);
        Assert.IsNull(item.WrittenAs);
        Assert.IsEmpty(receipt.Displaced, "what the run made is not moved aside");
        Assert.AreEqual(before, FileIdOf(pipe), "the FIFO found in place is the same FIFO, not one made over it");
        Assert.AreEqual(CapturedMode, (await ScanOneAsync(Path.Combine(output, "data"), "pipe")).Metadata.PosixMode!.Value & 0xFFF);
        Assert.HasCount(2, Directory.EnumerateFileSystemEntries(Path.Combine(output, "data")), "no other FIFO is made beside it");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    public async Task AResumedRun_UnderRename_FindsTheFifoItMadeBeside_AndMakesNoOther()
    {
        var (store, keys, catalogue, target) = await PublishAsync(0xF8, "resumed-beside");
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat((byte)0xF8, 16).ToArray(), string.Empty, target);
        var output = Path.Combine(SpoolDirectory, "resumed-beside-out");
        var standing = Path.Combine(output, "data", "pipe");
        Directory.CreateDirectory(Path.GetDirectoryName(standing)!);
        File.WriteAllText(standing, "someone's file");

        var first = await ExecuteAsync(store, keys, target, plan, output, "resumed-beside-first", ExistingDestinationPolicy.WriteBeside);
        var madeAs = Assert.ContainsSingle(first.Items.Where(item => item.Path == "data/pipe")).WrittenAs
            ?? throw new AssertFailedException("the first run made the FIFO beside the file in the way");
        var beside = Path.Combine(output, madeAs.Replace('/', Path.DirectorySeparatorChar));
        var before = FileIdOf(beside);

        var receipt = await ExecuteAsync(
            store, keys, target, plan, output, "resumed-beside-again", ExistingDestinationPolicy.WriteBeside, resume: true);

        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        Assert.AreEqual("restored", item.Outcome, item.Detail);
        Assert.IsTrue(item.FoundInPlace);
        Assert.AreEqual(madeAs, item.WrittenAs);
        Assert.AreEqual(before, FileIdOf(beside), "the FIFO found beside is the same FIFO");
        Assert.AreEqual("someone's file", File.ReadAllText(standing));
        Assert.HasCount(3, Directory.EnumerateFileSystemEntries(Path.Combine(output, "data")), "no other FIFO is made beside it");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    public async Task AFifoAtItsName_OnARunNotAskedToResume_IsInTheWayAsAnythingIs()
    {
        var (store, keys, catalogue, target) = await PublishAsync(0xF9, "fresh-over-fifo");
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat((byte)0xF9, 16).ToArray(), string.Empty, target);
        var output = Path.Combine(SpoolDirectory, "fresh-over-fifo-out");
        var standing = Path.Combine(output, "data", "pipe");
        Directory.CreateDirectory(Path.GetDirectoryName(standing)!);
        Assert.IsNull(SpecialFiles.TryMakeFifo(standing));

        var receipt = await ExecuteAsync(store, keys, target, plan, output, "fresh-over-fifo-run", ExistingDestinationPolicy.Fail);

        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        Assert.AreEqual("failed", item.Outcome);
        Assert.IsFalse(item.FoundInPlace);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    public async Task AFileAtAFifosName_OnAResumedRun_IsInTheWayAsAnythingIs()
    {
        var (store, keys, catalogue, target) = await PublishAsync(0xFA, "resumed-over-file");
        using var _keys = keys;
        using var _catalogue = catalogue;
        var plan = RestorePlanner.Plan(catalogue, Enumerable.Repeat((byte)0xFA, 16).ToArray(), string.Empty, target);
        var output = Path.Combine(SpoolDirectory, "resumed-over-file-out");
        var standing = Path.Combine(output, "data", "pipe");
        Directory.CreateDirectory(Path.GetDirectoryName(standing)!);
        File.WriteAllText(standing, "someone's file");

        var receipt = await ExecuteAsync(
            store, keys, target, plan, output, "resumed-over-file-run", ExistingDestinationPolicy.Fail, resume: true);

        var item = Assert.ContainsSingle(receipt.Items.Where(item => item.Path == "data/pipe"));
        Assert.AreEqual("failed", item.Outcome);
        Assert.IsFalse(item.FoundInPlace);
        Assert.AreEqual("someone's file", File.ReadAllText(standing));
    }

    private bool VolumeFoldsCase()
    {
        var folder = Directory.CreateDirectory(Path.Combine(SpoolDirectory, $"folds-{Guid.NewGuid():N}")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "Probe.txt"), []);
        return File.Exists(Path.Combine(folder, "probe.txt"));
    }

    private static FakeFileSystemSource Source(IReadOnlyList<string>? diagnostics = null)
    {
        var source = new FakeFileSystemSource();
        source.AddNode(new FakeFileSystemSource.Node
        {
            RelativePath = "data/pipe",
            Kind = ScanEntryKind.Special,
            Diagnostics = diagnostics ?? ["special-kind: fifo"],
            Metadata = new EntryMetadata { ModifiedAt = CapturedModifiedAt, PosixMode = CapturedMode },
        });
        source.AddFile("data/plain.bin", [1, 2, 3, 4], fileId: 9_301);
        return source;
    }

    private static ulong FileIdOf(string path)
    {
        Assert.IsTrue(LocalFileSystemSource.TryStat(path, out var stat), path);
        return stat.FileId;
    }

    /// <summary>What the product's scanner reads of one entry in a folder, without opening it.</summary>
    private static async Task<ScanEntry> ScanOneAsync(string folder, string name)
    {
        await foreach (var scanned in new LocalFileSystemSource().ScanAsync(folder, new ScanOptions(), CancellationToken.None))
        {
            if (scanned is ScanEvent.Leaf leaf && leaf.Entry.RelativePath == name)
            {
                return leaf.Entry;
            }
        }

        throw new AssertFailedException($"{name} was not found in {folder}");
    }

    private async Task<(LocalFileSystemObjectStore Store, RepositoryKeySet Keys, CatalogueDb Catalogue, RestoreTargetProfile Target)>
        PublishAsync(byte seed, string name, IReadOnlyList<string>? diagnostics = null, FakeFileSystemSource? source = null)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"catalogue-{name}.db"), Repo);
        var spool = Directory.CreateDirectory(Path.Combine(SpoolDirectory, name)).FullName;
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool,
                FormatVersions.SealedDataPlane, observer: null, catalogue)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = source ?? Source(diagnostics),
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat(seed, 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "restore-fifo-tests/1.0",
                },
                CancellationToken.None);
        return (store, keys, catalogue, RestoreTargetProfile.ForLocalPlatform());
    }

    private static async Task<RestoreReceipt> ExecuteAsync(
        LocalFileSystemObjectStore store,
        RepositoryKeySet keys,
        RestoreTargetProfile target,
        RestorePlan plan,
        string output,
        string runId,
        ExistingDestinationPolicy existing = ExistingDestinationPolicy.Preserve,
        bool resume = false)
    {
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        return await new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output,
            new RestoreExecutionOptions
            {
                DestinationMode = RestoreDestinationMode.InPlace,
                ExistingDestination = existing,
                Resume = resume,
                RunId = runId,
                NowUnixMilliseconds = 1_722_700_000_000,
            },
            CancellationToken.None);
    }
}
