using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a restore plan refuses and what it declares the target cannot keep,
/// and why a folder's account names are not used, are one whole sentence or
/// clause for each case (NFR-UX-002, ADR-0031 Amendment 27).
/// </summary>
/// <remarks>
/// Each was a literal, some built from two; each is now a resource of the
/// restore project's own, with the paths, the limits and a name rule's own
/// reason in holes. Which names a target refuses, and which capabilities a
/// plan declares, are held by <see cref="RestorePlanTests"/>; this class does
/// not establish FR-RST-002.
/// </remarks>
[TestClass]
public sealed class RestorePlanSentencesTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xB7, 16).ToArray();

    private const string Long = "abcdefghijklmnopqrstuvwxyz.txt";

    private static RestoreTargetProfile Posix => new()
    {
        CaseSensitive = true,
        SupportsPosixMetadata = true,
        SupportsSymlinks = true,
    };

    [TestMethod]
    public async Task EachReasonAFoldersNamesAreNotUsed_IsOneClause()
    {
        var head = Id(1);
        var tail = Id(2);
        var looped = TreeManifestCodec.Encode(Head() with { Continuation = head });
        var named = TreeManifestCodec.Encode(Head([User(1000, "ben")]) with { Continuation = tail });
        var renamed = TreeManifestCodec.Encode(Tail([User(1000, "amy")]));

        Assert.AreEqual("its tree would not read", await WhyAsync((_, _) => ValueTask.FromResult<byte[]?>(null)));
        Assert.AreEqual("its tree would not read", await WhyAsync((_, _) => throw new IOException("gone")));
        Assert.AreEqual("its tree's chain runs back on itself", await WhyAsync((_, _) => ValueTask.FromResult<byte[]?>(looped)));
        Assert.AreEqual(
            "its tree gives one account two names",
            await WhyAsync((id, _) => ValueTask.FromResult<byte[]?>(id.Equals(head) ? named : renamed)));

        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        Assert.AreEqual(
            "the restore was stopped before its tree was read",
            await WhyAsync(
                (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return ValueTask.FromResult<byte[]?>(null);
                },
                stopped.Token));

        async Task<string?> WhyAsync(Func<ObjectId, CancellationToken, ValueTask<byte[]?>> read, CancellationToken token = default) =>
            (await new RestoreAccountNames(read).OfAsync(head, token)).Unreadable;
    }

    [TestMethod]
    public async Task EachConflictAPlanNames_IsOneSentence()
    {
        using var catalogue = await CapturedAsync();
        var spool = "spool/" + RestorePaths.SpoolName("f.txt", "restore");
        _ = RestorePaths.IsPlainComponent("back\\slash.txt", out var notPlain);
        _ = RestorePaths.IsWindowsName("what?.txt", out var notWindows);

        Assert.AreEqual(
            "The path does not exist in this snapshot.", ReasonFor(catalogue, "nowhere", Posix, "nowhere"));
        Assert.AreEqual(
            "Collides on this target with: docs/readme.TXT, which it takes for the same name.",
            ReasonFor(catalogue, "docs", Posix with { CaseSensitive = false }, "docs/Readme.txt"));
        Assert.AreEqual(
            $"No target can restore this name: {notPlain}.", ReasonFor(catalogue, "odd", Posix, "odd/back\\slash.txt"));
        Assert.AreEqual(
            $"The target names files by Windows' rules, which this name breaks: {notWindows}.",
            ReasonFor(catalogue, "win", Posix with { WindowsNamingRules = true }, "win/what?.txt"));
        Assert.AreEqual(
            "The target holds at most 24 bytes in one name, and this name is 30.",
            ReasonFor(catalogue, "names", Posix with { MaxNameBytes = 24 }, "names/" + Long));
        Assert.AreEqual(
            "The target holds at most 24 UTF-16 units in one name, and this name is 30.",
            ReasonFor(catalogue, "names", Posix with { MaxNameUnits = 24 }, "names/" + Long));
        Assert.AreEqual(
            "The restore writes spool/f.txt under this name first, so it cannot be restored here.",
            ReasonFor(catalogue, "spool", Posix, spool));
        Assert.AreEqual(
            "The path exceeds the target's 20-byte limit.",
            ReasonFor(catalogue, "names", Posix with { MaxPathBytes = 20 }, "names/" + Long));
    }

    [TestMethod]
    public async Task EachCapabilityAPlanDeclaresTheTargetLacks_IsOneSentence()
    {
        using var catalogue = await CapturedAsync();
        var bare = Posix with
        {
            SupportsPosixMetadata = false,
            SupportsSymlinks = false,
            SupportsAlternateStreams = false,
            SupportsExtendedAttributes = false,
        };

        CollectionAssert.AreEqual(
            new[]
            {
                "POSIX mode and ownership will not be applied on this target.",
                "Symlinks cannot be created on this target; they will be reported as skipped.",
                "Special files (FIFOs, sockets, devices) are recorded but not materialised.",
                "Files carrying alternate data streams will restore their main stream only on this target; the streams "
                + "are captured and recorded, not written back.",
            },
            RestorePlanner.Plan(catalogue, SnapshotId, string.Empty, bare).Degradations.Select(line => line.Detail).ToArray());
        Assert.AreEqual(
            "Sockets and devices are recorded but not materialised; a FIFO is made again.",
            RestorePlanner.Plan(catalogue, SnapshotId, "pipe", Posix with { MakesFifos = true })
                .Degradations.Single(line => line.Capability == "special-files").Detail);
    }

    [TestMethod]
    public void APlanWhoseSnapshotsFailuresWillNotRead_SaysSoInOneSentence()
    {
        var plan = new RestorePlan { SnapshotId = new byte[16], Items = [], Conflicts = [], Degradations = [] };

        Assert.AreEqual(
            "The snapshot's record of what its backup could not capture would not read, so this plan cannot say which "
            + "files it restores as an earlier version.",
            RestorePlanFigures.Degradations(
                plan, new RestoreBlobSetResult([], []) { FailuresUnread = true }, RestoreTargetProfile.ForLocalPlatform())
            .Single());
    }

    private static string ReasonFor(CatalogueDb catalogue, string prefix, RestoreTargetProfile target, string path) =>
        RestorePlanner.Plan(catalogue, SnapshotId, prefix, target).Conflicts.Single(conflict => conflict.Path == path).Reason;

    private async Task<CatalogueDb> CapturedAsync()
    {
        var source = new FakeFileSystemSource();
        source.AddFile("docs/Readme.txt", [1]);
        source.AddFile("docs/readme.TXT", [2], fileId: 9_002);
        source.AddFile("odd/back\\slash.txt", [3], fileId: 9_003);
        source.AddFile("win/what?.txt", [4], fileId: 9_004);
        source.AddFile("names/" + Long, [5], fileId: 9_005);
        source.AddFile("spool/f.txt", [6], fileId: 9_006);
        source.AddFile("spool/" + RestorePaths.SpoolName("f.txt", "restore"), [7], fileId: 9_007);
        source.AddFile("data/streams.bin", [8], fileId: 9_008).AlternateStreams["Zone.Identifier"] = [9];
        source.AddNode(new FakeFileSystemSource.Node
        {
            RelativePath = "link", Kind = ScanEntryKind.Symlink, LinkTarget = "docs"u8.ToArray(),
        });
        source.AddNode(new FakeFileSystemSource.Node
        {
            RelativePath = "pipe", Kind = ScanEntryKind.Special, Diagnostics = ["special-kind: fifo"],
        });

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "sentences.db"), Repo);
        await Orchestrator(store, keys, credential, catalogue).PublishAsync(new SnapshotJob
        {
            Source = source,
            Roots = [new ScanRoot("/")],
            DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
            BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
            SnapshotId = SnapshotId,
            NowUnixMilliseconds = 1_722_600_000_000,
            DeclaredMaxDurationMs = 3_600_000,
            ExpiryGeneration = 5,
            ClientVersion = "restore-sentences/1.0",
        }, CancellationToken.None);
        return catalogue;
    }

    private PublicationOrchestrator Orchestrator(
        IObjectStore store, RepositoryKeySet keys, RepositoryWriteCredential credential, CatalogueDb catalogue) =>
        new(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane, observer: null, catalogue);

    private static ObjectId Id(byte seed)
    {
        var bytes = new byte[32];
        Array.Fill(bytes, seed);
        return ObjectId.FromBytes(bytes);
    }

    private static AccountName User(uint uid, string name) => AccountName.Posix(AccountNameKind.LinuxAccount, uid, name);

    private static TreeManifest Head(IReadOnlyList<AccountName>? names = null) => new()
    {
        Entries = [new TreeEntry("a.txt"u8.ToArray(), Id(4), EntryKind.File)],
        Name = "docs"u8.ToArray(),
        NameNormalisation = NameNormalisation.Nfc,
        AccountNames = names,
    };

    private static TreeManifest Tail(IReadOnlyList<AccountName>? names = null) => new()
    {
        Entries = [new TreeEntry("z.txt"u8.ToArray(), Id(5), EntryKind.File)],
        AccountNames = names,
    };
}
