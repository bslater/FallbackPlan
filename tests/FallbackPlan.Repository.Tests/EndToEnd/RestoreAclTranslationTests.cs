using System.Runtime.Versioning;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore on an installation that did not capture the snapshot gives back
/// a Linux ACL that names accounts by number, translated by the names its
/// folder's tree gives those numbers, where each name is an account or group
/// of its own on the target (FR-RST-003, FR-RST-004;
/// [ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3 and §4). The plan reads the chain of each folder holding an entry whose
/// ACL it would translate, once however many of its entries it translates,
/// and a folder's own ACL by its own tree's names; an entry of a folder
/// written as a chain is named by the manifest that holds it. Where a name
/// does not resolve here, or the folder gives a number none, the plan says so
/// and names it, and the run holds the ACL back, its receipt naming it with
/// why, and gives the group no more than the ACL gave it (ADR-0087 §6). A
/// tree written before format 11 names nobody, and its entries' ACLs are
/// held back as they always were. Where this installation captured the
/// snapshot, an ACL is written as captured and no tree is read for names.
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class RestoreAclTranslationTests : ArchiveTestHarness
{
    private const ulong Modified = 1_722_000_000_000;

    /// <summary>A uid no account is given on any machine the suite runs on.</summary>
    private const uint Unclaimed = 54_321;

    /// <summary>A gid no group is given on any machine the suite runs on.</summary>
    private const uint UnclaimedGroup = 54_322;

    /// <summary>What a restore says of an ACL naming accounts by number where it has no names for them, as before format 11.</summary>
    private const string Today = "names accounts by number, and this installation did not capture the snapshot";

    /// <summary><c>rw-rw----</c>: what a file whose ACL masks its group to reading and writing shows.</summary>
    private const int RwRwNone = 0x1B0;

    /// <summary><c>rw-r-----</c>: what that file shows once its group is given only what the ACL gave it.</summary>
    private const int RwRNone = 0x1A0;

    private static readonly RestoreTargetProfile Elsewhere = RestoreTargetProfile.ForLocalPlatform() with { CapturedHere = false };

    /// <summary>
    /// user::rw-, user:54321:rw-, group::r--, group:54322:r--, mask::rw-,
    /// other::---: account 54321 may write, the group and group 54322 only read.
    /// </summary>
    private static byte[] Shared(uint uid = Unclaimed, uint gid = UnclaimedGroup) => Xattr.Acl(
        (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
        (Xattr.AclUser, 6, uid),
        (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
        (Xattr.AclGroup, 4, gid),
        (Xattr.AclMask, 6, Xattr.AclUndefinedId),
        (Xattr.AclOther, 0, Xattr.AclUndefinedId));

    /// <summary>A folder's default ACL granting account 54321 everything and group 54322 reading and entering.</summary>
    private static byte[] Inherited(uint uid = Unclaimed, uint gid = UnclaimedGroup) => Xattr.Acl(
        (Xattr.AclUserObject, 7, Xattr.AclUndefinedId),
        (Xattr.AclUser, 7, uid),
        (Xattr.AclGroupObject, 5, Xattr.AclUndefinedId),
        (Xattr.AclGroup, 5, gid),
        (Xattr.AclMask, 7, Xattr.AclUndefinedId),
        (Xattr.AclOther, 0, Xattr.AclUndefinedId));

    /// <summary>The account running the tests, by name, as this machine names it.</summary>
    private static string ThisAccount()
    {
        var name = PosixAccount.UserName(PosixAccount.UserId);
        if (name is null)
        {
            Assert.Inconclusive("The account running the tests has no name here to translate by.");
        }

        return name;
    }

    /// <summary>The group running the tests, by name, as this machine names it.</summary>
    private static string ThisGroup()
    {
        var name = PosixAccount.GroupName(PosixAccount.GroupId);
        if (name is null)
        {
            Assert.Inconclusive("The group running the tests has no name here to translate by.");
        }

        return name;
    }

    private static ExtendedAttributeEntry AccessAcl(byte[] acl) => new("system.posix_acl_access"u8.ToArray(), acl);

    private static ExtendedAttributeEntry DefaultAcl(byte[] acl) => new("system.posix_acl_default"u8.ToArray(), acl);

    /// <summary>A source whose machine named uid 54321 and gid 54322 as those given.</summary>
    private static FakeFileSystemSource Naming(string user, string group)
    {
        var source = new FakeFileSystemSource();
        source.AccountNames[(AccountNameKind.LinuxAccount, Unclaimed)] = user;
        source.AccountNames[(AccountNameKind.LinuxGroup, UnclaimedGroup)] = group;
        return source;
    }

    private static void GiveAcl(FakeFileSystemSource source, string path, byte[] acl) =>
        source.AddFile(path, Encoding.UTF8.GetBytes(path)).Metadata = new EntryMetadata
        {
            ModifiedAt = Modified, PosixMode = RwRwNone, ExtendedAttributes = [AccessAcl(acl)],
        };

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task Run_AFilesAcl_ComesBackTranslatedByItsFoldersNames_WhereThisInstallationDidNotCaptureIt()
    {
        var source = Naming(ThisAccount(), ThisGroup());
        GiveAcl(source, "docs/shared.bin", Shared());
        GiveAcl(source, "top.bin", Shared());
        var (store, keys, catalogue) = await PublishAsync(source, 0xC1, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            var (plan, declared) = await PlanAsync(store, keys, catalogue, 0xC1, string.Empty, Elsewhere);
            Assert.DoesNotContain(line => line.Detail.Contains("Access control lists", StringComparison.Ordinal), declared);

            var output = OutputUsableForAcls("translated");
            var receipt = await RestoreAsync(store, keys, plan, Elsewhere, output);

            var translated = Shared(PosixAccount.UserId, PosixAccount.GroupId);
            foreach (var path in new[] { "docs/shared.bin", "top.bin" })
            {
                var landed = Path.Combine(output, path);
                CollectionAssert.AreEqual(translated, Xattr.Get(landed, "system.posix_acl_access"), path);
                Assert.AreEqual((UnixFileMode)RwRwNone, File.GetUnixFileMode(landed), path);
                var item = receipt.Items.Single(candidate => candidate.Path == path);
                Assert.IsNull(item.NotApplied, path);
                Assert.IsNull(item.Detail, path);
            }

            // A file restored alone is named by its folder all the same.
            var alone = RestorePlanner.Plan(catalogue, SnapshotOf(0xC1), "docs/shared.bin", Elsewhere);
            var single = Path.Combine(OutputUsableForAcls("alone"), "single");
            Assert.IsNull(Assert.ContainsSingle((await RestoreAsync(store, keys, alone, Elsewhere, single)).Items).NotApplied);
            CollectionAssert.AreEqual(translated, Xattr.Get(Path.Combine(single, "docs", "shared.bin"), "system.posix_acl_access"));
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task PlanAndRun_AnAclNamingAnAccountThisMachineDoesNotHave_OrANumberItsFolderDoesNotName_IsHeldBack_AndEachSaysWhich()
    {
        var stranger = "no-such-account-" + Guid.NewGuid().ToString("n")[..12];
        var source = Naming(stranger, ThisGroup());
        GiveAcl(source, "docs/shared.bin", Shared());

        // 54323 is a number the capturing machine did not name.
        GiveAcl(source, "docs/unnamed.bin", Shared(uid: 54_323));
        var (store, keys, catalogue) = await PublishAsync(source, 0xC2, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            var (plan, declared) = await PlanAsync(store, keys, catalogue, 0xC2, string.Empty, Elsewhere);
            var unknown = Assert.ContainsSingle(declared.Where(line => line.Capability == "acl-unknown-accounts"));
            Assert.Contains("1 file(s)", unknown.Detail, StringComparison.Ordinal);
            Assert.Contains($"account {stranger}", unknown.Detail, StringComparison.Ordinal);
            var unnamed = Assert.ContainsSingle(declared.Where(line => line.Capability == "acl-unnamed-accounts"));
            Assert.Contains("1 file(s)", unnamed.Detail, StringComparison.Ordinal);
            Assert.Contains("account 54323", unnamed.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(line => line.Capability == "numbered-acls", declared);

            var output = OutputUsableForAcls("held");
            var receipt = await RestoreAsync(store, keys, plan, Elsewhere, output);

            foreach (var (path, why) in new[]
            {
                ("docs/shared.bin", $"names account {stranger}, which this machine does not have"),
                ("docs/unnamed.bin", "names account 54323 by number, which its folder does not name"),
            })
            {
                var landed = Path.Combine(output, path);
                Assert.IsNull(Xattr.Get(landed, "system.posix_acl_access"), path);
                Assert.AreEqual((UnixFileMode)RwRNone, File.GetUnixFileMode(landed), "the group keeps no more than the ACL gave it");
                var item = receipt.Items.Single(candidate => candidate.Path == path);
                CollectionAssert.AreEqual(new[] { "posix_mode", "extended_attributes" }, item.NotApplied?.ToArray(), path);
                Assert.AreEqual($"extended attribute(s) not applied: system.posix_acl_access ({why})", item.Detail, path);
            }
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task AFolderWhoseTreeNamesNobody_HoldsItsFilesAclsBack_AsBefore()
    {
        // Format 10 names nobody, however the capturing machine named them.
        var source = Naming(ThisAccount(), ThisGroup());
        GiveAcl(source, "docs/shared.bin", Shared());
        var (store, keys, catalogue) = await PublishAsync(source, 0xC3, FormatVersions.PaddedRecords);
        using (keys)
        using (catalogue)
        {
            var (plan, declared) = await PlanAsync(store, keys, catalogue, 0xC3, string.Empty, Elsewhere);
            var numbered = Assert.ContainsSingle(declared.Where(line => line.Capability == "numbered-acls"));
            Assert.Contains("1 file(s)", numbered.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(line => line.Capability.StartsWith("acl-", StringComparison.Ordinal), declared);

            var output = OutputUsableForAcls("before");
            var item = (await RestoreAsync(store, keys, plan, Elsewhere, output)).Items.Single(candidate => candidate.Path == "docs/shared.bin");

            Assert.IsNull(Xattr.Get(Path.Combine(output, "docs", "shared.bin"), "system.posix_acl_access"));
            Assert.AreEqual($"extended attribute(s) not applied: system.posix_acl_access ({Today})", item.Detail);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task WhereThisInstallationCapturedIt_AnAclIsWrittenAsCaptured_AndNoNameIsRead()
    {
        var source = Naming(ThisAccount(), ThisGroup());
        GiveAcl(source, "docs/shared.bin", Shared());
        var (store, keys, catalogue) = await PublishAsync(source, 0xC4, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            var here = Elsewhere with { CapturedHere = true };
            var plan = RestorePlanner.Plan(catalogue, SnapshotOf(0xC4), string.Empty, here);
            var probed = await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None);
            Assert.IsTrue(probed.Facts.Values.All(facts => facts.AccountNames is null), "no folder's names are read for a capture of this installation");

            var output = OutputUsableForAcls("here");
            var item = (await RestoreAsync(store, keys, plan, here, output)).Items.Single(candidate => candidate.Path == "docs/shared.bin");

            CollectionAssert.AreEqual(Shared(), Xattr.Get(Path.Combine(output, "docs", "shared.bin"), "system.posix_acl_access"));
            Assert.IsNull(item.NotApplied);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task AFoldersOwnAcls_AreTranslatedByItsOwnTreesNames()
    {
        // Nothing in docs names anyone: its own default and access ACLs are
        // named in its own head alone.
        var source = Naming(ThisAccount(), ThisGroup());
        source.AddFile("docs/plain.bin", [1]).Metadata = new EntryMetadata { ModifiedAt = Modified };
        source.Folders["docs"] = new EntryMetadata
        {
            ModifiedAt = Modified,
            PosixMode = 0x1F8,
            ExtendedAttributes = [AccessAcl(Inherited()), DefaultAcl(Inherited())],
        };
        var (store, keys, catalogue) = await PublishAsync(source, 0xC5, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            var (plan, declared) = await PlanAsync(store, keys, catalogue, 0xC5, string.Empty, Elsewhere);
            Assert.DoesNotContain(line => line.Detail.Contains("Access control lists", StringComparison.Ordinal), declared);

            var output = OutputUsableForAcls("folder");
            var item = (await RestoreAsync(store, keys, plan, Elsewhere, output)).Items.Single(candidate => candidate.Path == "docs");

            var translated = Inherited(PosixAccount.UserId, PosixAccount.GroupId);
            CollectionAssert.AreEqual(translated, Xattr.Get(Path.Combine(output, "docs"), "system.posix_acl_default"));
            CollectionAssert.AreEqual(translated, Xattr.Get(Path.Combine(output, "docs"), "system.posix_acl_access"));
            Assert.IsNull(item.NotApplied);
            Assert.IsNull(item.Detail);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task AnEntryOfAFolderWrittenAsAChain_IsTranslatedByTheNamesOfTheManifestThatHoldsIt()
    {
        // Thirty files, each naming a number of its own, which the capturing
        // machine called the account running the tests: a file in a
        // continuation is named only there.
        PublicationOrchestrator.TreeShardBudget = 200;
        var source = Naming(ThisAccount(), ThisGroup());
        for (var i = 0u; i < 30; i++)
        {
            source.AccountNames[(AccountNameKind.LinuxAccount, 3000 + i)] = ThisAccount();
            GiveAcl(source, $"wide/f-{i:D2}.bin", Shared(uid: 3000 + i));
        }

        var (store, keys, catalogue) = await PublishAsync(source, 0xC6, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            var (plan, declared) = await PlanAsync(store, keys, catalogue, 0xC6, string.Empty, Elsewhere);
            Assert.IsNotNull(
                (await TreeAsync(store, keys, plan.Items.Single(item => item.Path == "wide").ObjectId)).Continuation,
                "a budget this small writes thirty entries as a chain");
            Assert.DoesNotContain(line => line.Detail.Contains("Access control lists", StringComparison.Ordinal), declared);

            var output = OutputUsableForAcls("chain");
            var receipt = await RestoreAsync(store, keys, plan, Elsewhere, output);

            var translated = Shared(PosixAccount.UserId, PosixAccount.GroupId);
            for (var i = 0; i < 30; i++)
            {
                var path = $"wide/f-{i:D2}.bin";
                CollectionAssert.AreEqual(translated, Xattr.Get(Path.Combine(output, path), "system.posix_acl_access"), path);
                Assert.IsNull(receipt.Items.Single(item => item.Path == path).NotApplied, path);
            }
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task Plan_ReadsAFoldersChainOnce_HoweverManyOfItsFilesItTranslates()
    {
        var source = Naming(ThisAccount(), ThisGroup());
        for (var i = 0; i < 5; i++)
        {
            GiveAcl(source, $"docs/f-{i}.bin", Shared());
        }

        var (store, keys, catalogue) = await PublishAsync(source, 0xC7, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            // The same probe, once where nothing is translated and once where
            // all five files are: the second reads docs's tree once more.
            var untranslated = new CountingObjectStore(store);
            var here = Elsewhere with { CapturedHere = true };
            await RestoreBlobSet.ResolveAsync(
                catalogue, RestorePlanner.Plan(catalogue, SnapshotOf(0xC7), string.Empty, here), untranslated, Repo, keys, CancellationToken.None);

            var translated = new CountingObjectStore(store);
            var probed = await RestoreBlobSet.ResolveAsync(
                catalogue, RestorePlanner.Plan(catalogue, SnapshotOf(0xC7), string.Empty, Elsewhere), translated, Repo, keys, CancellationToken.None);

            Assert.AreEqual(untranslated.Reads + 1, translated.Reads);
            var named = probed.Facts.Values.Where(facts => facts.AccountNames is not null).ToList();
            Assert.HasCount(5, named);
            Assert.IsTrue(named.All(facts => ReferenceEquals(facts.AccountNames, named[0].AccountNames)), "the five files share their folder's names");
        }
    }

    private static byte[] SnapshotOf(byte seed) => Enumerable.Repeat(seed, 16).ToArray();

    private static SnapshotJob Job(FakeFileSystemSource source, byte seed) => new()
    {
        Source = source,
        Roots = [new ScanRoot("/")],
        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
        SnapshotId = SnapshotOf(seed),
        NowUnixMilliseconds = 1_722_600_000_000,
        DeclaredMaxDurationMs = 3_600_000,
        ExpiryGeneration = 5,
        ClientVersion = "restore-acl-translation-tests/1.0",
    };

    private async Task<(IObjectStore Store, RepositoryKeySet Keys, CatalogueDb Catalogue)> PublishAsync(
        FakeFileSystemSource source, byte seed, ushort formatVersion)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"acl-translation-{seed:x2}.db"), Repo);

        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, $"sequence-{seed:x2}.txt"))),
                SpoolDirectory, formatVersion, observer: null, catalogue)
            .PublishAsync(Job(source, seed), CancellationToken.None);

        return (store, keys, catalogue);
    }

    /// <summary>The plan for <paramref name="target"/>, probed, and what it declares of metadata.</summary>
    private static async Task<(RestorePlan Plan, IReadOnlyList<MetadataDegradation> Declared)> PlanAsync(
        IObjectStore store, RepositoryKeySet keys, CatalogueDb catalogue, byte seed, string prefix, RestoreTargetProfile target)
    {
        var plan = RestorePlanner.Plan(catalogue, SnapshotOf(seed), prefix, target);
        var probed = await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None);
        return (plan, RestoreMetadata.Declare(plan, probed.Facts, target));
    }

    private static async Task<RestoreReceipt> RestoreAsync(
        IObjectStore store, RepositoryKeySet keys, RestorePlan plan, RestoreTargetProfile target, string output)
    {
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        return await new RestoreExecutor(reader, target).ExecuteAsync(
            plan, output,
            new RestoreExecutionOptions
            {
                DestinationMode = RestoreDestinationMode.InPlace,
                RunId = "acl-translation",
                NowUnixMilliseconds = 1_722_700_000_000,
            },
            CancellationToken.None);
    }

    private static async Task<TreeManifest> TreeAsync(IObjectStore store, RepositoryKeySet keys, ObjectId tree)
    {
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var read = await reader.ReadSegmentAsync(tree, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        return TreeManifestCodec.Decode(read.Plaintext!);
    }

    /// <summary>A folder to restore into, on a volume that keeps a POSIX ACL naming the account running the tests.</summary>
    private string OutputUsableForAcls(string name)
    {
        var output = Path.Combine(SpoolDirectory, $"restored-{name}");
        var probe = Path.Combine(SpoolDirectory, $"probe-{name}");
        Directory.CreateDirectory(output);
        File.WriteAllBytes(probe, []);
        if (!ExtendedAttributes.TrySet(probe, "system.posix_acl_access", Shared(PosixAccount.UserId, PosixAccount.GroupId)))
        {
            Assert.Inconclusive("This volume keeps no POSIX ACL naming an account.");
        }

        return output;
    }
}
