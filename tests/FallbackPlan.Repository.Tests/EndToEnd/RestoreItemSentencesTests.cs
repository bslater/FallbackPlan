using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a restore run's receipt says of an item it could not restore as
/// captured, and why a whole run wrote nothing, are one whole sentence or
/// clause for each case (NFR-UX-002, ADR-0031 Amendment 28).
/// </summary>
/// <remarks>
/// Each was a literal, one built from two; each is now a resource of the
/// restore project's own, with the paths, the counts and the platform's own
/// refusal in holes. Which items fail, are skipped or degrade, and what lands,
/// are held by the restore execution tests; this class does not establish
/// FR-RST-004.
/// </remarks>
[TestClass]
public sealed class RestoreItemSentencesTests : ArchiveTestHarness
{
    private const string Run = "0123456789abcdef";

    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xC5, 16).ToArray();

    private readonly string _output =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-item-sentences", Guid.NewGuid().ToString("n"))).FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_output, recursive: true);

    private static RestoreTargetProfile Bare => RestoreTargetProfile.ForLocalPlatform() with
    {
        SupportsSymlinks = false,
        MakesJunctions = false,
        MakesFifos = false,
        SupportsAlternateStreams = false,
        SupportsExtendedAttributes = false,
    };

    [TestMethod]
    public async Task EachItemThePlanDeclaredTheTargetCannotKeep_IsOneSentence()
    {
        var receipt = await RestoreAsync(["link", "sock", "data/streams.bin", "spool"], Bare);

        Assert.AreEqual("symlinks are not supported on this target (declared in the plan)", DetailOf(receipt, "link"));
        Assert.AreEqual("Special is recorded but not materialised (declared in the plan)", DetailOf(receipt, "sock"));
        Assert.AreEqual(
            "1 alternate data stream(s) were captured and not written back on this target (declared in the plan)",
            DetailOf(receipt, "data/streams.bin"));
        Assert.AreEqual(
            "refused: the restore writes spool/f.txt under this name first",
            DetailOf(receipt, "spool/" + RestorePaths.SpoolName("f.txt", "restore")));
    }

    [TestMethod]
    public async Task WhatStandsInAnItemsWay_UnderThePolicyToFail_IsOneSentence()
    {
        Directory.CreateDirectory(Path.Combine(_output, "docs", "a.txt"));
        File.WriteAllText(Path.Combine(_output, "docs", "b.txt"), "theirs");
        File.WriteAllText(Path.Combine(_output, "link"), "theirs");

        var receipt = await RestoreAsync(
            ["docs", "link"], RestoreTargetProfile.ForLocalPlatform(), ExistingDestinationPolicy.Fail);

        Assert.AreEqual(
            "a directory occupies this destination; no existing-file policy applies to a directory",
            DetailOf(receipt, "docs/a.txt"));
        Assert.AreEqual("a file is already at this destination and the policy is to fail", DetailOf(receipt, "docs/b.txt"));
        Assert.AreEqual("something is already at this destination and the policy is to fail", DetailOf(receipt, "link"));
        Assert.AreEqual("a folder was already here, and keeps its own metadata", DetailOf(receipt, "docs"));
    }

    [TestMethod]
    public async Task AHundredCopiesBeside_RefusesTheNextInOneSentence()
    {
        var target = RestoreTargetProfile.ForLocalPlatform();
        var destination = Path.Combine(_output, "docs", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllText(destination, "theirs");
        var date = DateTimeOffset.FromUnixTimeMilliseconds(1_722_700_000_000).UtcDateTime.ToString(
            "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        for (var attempt = 1; attempt <= 100; attempt++)
        {
            var mark = attempt == 1 ? date : $"{date}-{attempt}";
            File.WriteAllText(Path.Combine(_output, "docs", RestoreExecutor.BesideName(destination, mark, target)), "kept");
        }

        var receipt = await RestoreAsync(["docs/a.txt"], target, ExistingDestinationPolicy.WriteBeside);

        Assert.AreEqual(
            "refused: a hundred beside-named copies already sit at this destination", DetailOf(receipt, "docs/a.txt"));
    }

    [TestMethod]
    public async Task AnItemWhoseManifestWillNotRead_SaysHowItRead()
    {
        var (catalogue, reader, keys) = await CapturedAsync();
        using (catalogue)
        using (keys)
        using (reader)
        {
            var plan = RestorePlanner.Plan(catalogue, SnapshotId, "docs/a.txt", RestoreTargetProfile.ForLocalPlatform());
            var ghost = plan with
            {
                Items = [new RestorePlanItem("ghost.bin", EntryKind.File, ObjectId.FromBytes(Enumerable.Repeat((byte)0xEE, 32).ToArray()), 10)],
            };

            var receipt = await new RestoreExecutor(reader, RestoreTargetProfile.ForLocalPlatform()).ExecuteAsync(
                ghost, _output, Options(ExistingDestinationPolicy.Preserve), CancellationToken.None);

            Assert.AreEqual("manifest read FormatViolation", DetailOf(receipt, "ghost.bin"));
        }
    }

    [TestMethod]
    public async Task ARunThatCannotMakeItsFolder_SaysNothingWasWritten_BeforeThePlatformsRefusal()
    {
        var blocker = Path.Combine(_output, "a-file");
        File.WriteAllText(blocker, "in the way");

        var receipt = await RestoreAsync(["docs/a.txt"], RestoreTargetProfile.ForLocalPlatform(), into: Path.Combine(blocker, "under"));

        Assert.StartsWith(
            "nothing was written, since the run's folder could not be made: ", DetailOf(receipt, "docs/a.txt"), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AQuarantineFolderThatLeadsOut_IsRefused_NamingTheRunsFolder()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_output, "outside")).FullName;
        var chosen = Directory.CreateDirectory(Path.Combine(_output, "chosen")).FullName;
        File.CreateSymbolicLink(Path.Combine(chosen, RestoreExecutionOptions.DefaultQuarantineDirectory), outside);

        var receipt = await RestoreAsync(
            ["docs/a.txt"], RestoreTargetProfile.ForLocalPlatform(), into: chosen, mode: RestoreDestinationMode.Quarantine);

        Assert.EndsWith(
            $", at the run's quarantine folder {RestoreExecutionOptions.DefaultQuarantineDirectory}/{Run}",
            DetailOf(receipt, "docs/a.txt"),
            StringComparison.Ordinal);
    }

    [TestMethod]
    public void SomethingAtTheRefuge_IsSaidWithTheRefuge()
    {
        var destination = Path.Combine(_output, "a.txt");
        var refuge = Path.Combine(_output, "refuge.txt");
        File.WriteAllText(destination, "theirs");
        File.WriteAllText(refuge, "already");

        Assert.AreEqual($"something already stands at its refuge, {refuge}", RestoreExecutor.MoveAside(destination, refuge));
    }

    [TestMethod]
    public void AKeptReceiptFileThatHoldsNone_SaysSo()
    {
        File.WriteAllText(Path.Combine(_output, $"{Run}.json"), "null");

        Assert.AreEqual("the file holds no receipt", RestoreReceipt.ReadKept(_output, Run)?.Problem);
    }

    private static string? DetailOf(RestoreReceipt receipt, string path) =>
        receipt.Items.Single(item => item.Path == path).Detail;

    private static RestoreExecutionOptions Options(
        ExistingDestinationPolicy policy, RestoreDestinationMode mode = RestoreDestinationMode.InPlace) => new()
        {
            RunId = Run,
            NowUnixMilliseconds = 1_722_700_000_000,
            DestinationMode = mode,
            ExistingDestination = policy,
        };

    private async Task<RestoreReceipt> RestoreAsync(
        IReadOnlyList<string> prefixes,
        RestoreTargetProfile target,
        ExistingDestinationPolicy policy = ExistingDestinationPolicy.Preserve,
        string? into = null,
        RestoreDestinationMode mode = RestoreDestinationMode.InPlace)
    {
        var (catalogue, reader, keys) = await CapturedAsync();
        using (catalogue)
        using (keys)
        using (reader)
        {
            var plan = RestorePlanner.Plan(catalogue, SnapshotId, prefixes, target);
            return await new RestoreExecutor(reader, target).ExecuteAsync(
                plan, into ?? _output, Options(policy, mode), CancellationToken.None);
        }
    }

    private async Task<(CatalogueDb Catalogue, RepositoryReader Reader, RepositoryKeySet Keys)> CapturedAsync()
    {
        var source = new FakeFileSystemSource();
        source.AddFile("docs/a.txt", [1]);
        source.AddFile("docs/b.txt", [2], fileId: 9_002);
        source.AddFile("spool/f.txt", [3], fileId: 9_003);
        source.AddFile("spool/" + RestorePaths.SpoolName("f.txt", "restore"), [4], fileId: 9_004);
        source.AddFile("data/streams.bin", [5], fileId: 9_005).AlternateStreams["Zone.Identifier"] = [6];
        source.AddNode(new FakeFileSystemSource.Node
        {
            RelativePath = "link", Kind = ScanEntryKind.Symlink, LinkTarget = "docs"u8.ToArray(),
        });
        source.AddNode(new FakeFileSystemSource.Node
        {
            RelativePath = "sock", Kind = ScanEntryKind.Special, Diagnostics = ["special-kind: socket"],
        });

        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"items-{Guid.NewGuid():n}.db"), Repo);
        await new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane, observer: null, catalogue).PublishAsync(new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = SnapshotId,
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "item-sentences/1.0",
            }, CancellationToken.None);

        var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        return (catalogue, reader, keys);
    }
}
