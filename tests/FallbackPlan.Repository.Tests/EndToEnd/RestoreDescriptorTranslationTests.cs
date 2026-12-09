using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using static FallbackPlan.TestSupport.SecurityDescriptors;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore onto a Windows machine that does not know the accounts a
/// file's security descriptor names translates it by the names its folder's
/// tree gives them, and the plan says beforehand which it will and why it
/// holds back the rest (FR-RST-003, FR-RST-004;
/// [ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3 and §4, Amendment 7). The plan reads the chain of each folder holding
/// an item whose descriptor names an account the target does not know, once
/// a folder, and no folder where the target knows every account or writes
/// no descriptor. A descriptor that translates declares nothing on the
/// accounts lines; its owner is judged by the account it becomes, and its
/// audit list by the accounts the list's become, apart from the rest. One
/// that does not translate is declared on a line for its reason, naming the
/// accounts: one its folder does not name, a name this machine does not
/// have, two that are one account here, and a folder whose names could not
/// be used. A folder whose tree names nobody, as one before format 11 does,
/// is declared as before. A descriptor that translates is written, so its
/// new folder's access is not held against it (ADR-0178), in the plan or in
/// the run's check before it writes, and one held back still is.
/// </summary>
/// <remarks>
/// The plans run on every platform against a target whose accounts and
/// names are stated, as <see cref="RestoreTargetProfile.KnowsAccount"/> and
/// <see cref="RestoreTargetProfile.ResolveAccount"/> let a plan for a
/// Windows target be made anywhere. The run through the executor writes a
/// real descriptor, and runs on Windows alone.
/// </remarks>
[TestClass]
public sealed class RestoreDescriptorTranslationTests : ArchiveTestHarness
{
    private const ulong Modified = 1_722_000_000_000;
    private const string OldMachine = "S-1-5-21-1-2-3";
    private const string NewMachine = "S-1-5-21-7-8-9";

    private const string Ana = OldMachine + "-1001";
    private const string Ben = OldMachine + "-1002";
    private const string Gone = OldMachine + "-1003";
    private const string Carl = OldMachine + "-1004";
    private const string Unnamed = OldMachine + "-1099";
    private const string Auditors = OldMachine + "-1010";

    private const string AnaHere = NewMachine + "-1004";
    private const string BenHere = NewMachine + "-1005";
    private const string AuditorsHere = NewMachine + "-1011";

    private const string LocalSystem = "S-1-5-18";
    private const string Users = "S-1-5-32-545";
    private const uint FullControl = 0x1F01FF;
    private const uint ReadAndExecute = 0x1200A9;

    /// <summary>
    /// A rebuilt Windows machine, stated: it knows no account of the machine
    /// that captured the files, has its own accounts of the names ana, ben
    /// and carl (carl being another name of ana's account) and its own group
    /// Auditors, may own by ana's account alone, and holds the security
    /// privilege and not the restore privilege.
    /// </summary>
    private static readonly RestoreTargetProfile Rebuilt = new()
    {
        CaseSensitive = true,
        SupportsPosixMetadata = false,
        SupportsSymlinks = true,
        SupportsSecurityDescriptors = true,
        KnowsAccount = sid => !sid.StartsWith(OldMachine + "-", StringComparison.Ordinal),
        ResolveAccount = (kind, name) => (kind, name) switch
        {
            (AccountNameKind.WindowsMachineAccount, "ana" or "carl") => AnaHere,
            (AccountNameKind.WindowsMachineAccount, "ben") => BenHere,
            (AccountNameKind.WindowsMachineGroup, "Auditors") => AuditorsHere,
            _ => null,
        },
        MayOwnBy = sid => sid == AnaHere,
        HoldsSecurityPrivilege = true,
    };

    /// <summary>A source whose machine named its accounts ana, ben, gone and carl, and its group Auditors.</summary>
    private static FakeFileSystemSource Naming()
    {
        var source = new FakeFileSystemSource();
        source.SidNames[Hex(Ana)] = (AccountNameKind.WindowsMachineAccount, "ana");
        source.SidNames[Hex(Ben)] = (AccountNameKind.WindowsMachineAccount, "ben");
        source.SidNames[Hex(Gone)] = (AccountNameKind.WindowsMachineAccount, "gone");
        source.SidNames[Hex(Carl)] = (AccountNameKind.WindowsMachineAccount, "carl");
        source.SidNames[Hex(Auditors)] = (AccountNameKind.WindowsMachineGroup, "Auditors");
        return source;
    }

    private static string Hex(string sid) => Convert.ToHexString(Sid(sid));

    /// <summary>A protected descriptor owned by <paramref name="owner"/>, its DACL <paramref name="aces"/>, or the owner and the system alone.</summary>
    private static EntryMetadata KeptTo(string owner, byte[]? sacl = null, params byte[][] aces) => new()
    {
        ModifiedAt = Modified,
        WindowsSecurityDescriptor = Build(
            owner,
            null,
            Acl(aces.Length > 0 ? aces : [Ace(Allowed, 0, owner, FullControl), Ace(Allowed, 0, LocalSystem, FullControl)]),
            Protected,
            sacl: sacl),
    };

    private static void Give(FakeFileSystemSource source, string path, EntryMetadata metadata, byte seed) =>
        source.AddFile(path, [seed, 1, 2, 3]).Metadata = metadata;

    private static string[] Lines(IEnumerable<MetadataDegradation> declared) =>
        [.. declared.Where(line => line.Capability.StartsWith("security-descriptor", StringComparison.Ordinal) || line.Capability == "wider-access")
            .Select(line => line.Capability)];

    [TestMethod]
    public async Task Plan_ADescriptorWhoseUnknownAccountsTranslate_DeclaresNothing_AFoldersOwnByItsOwnTree()
    {
        var source = Naming();
        Give(source, "docs/anas.bin", KeptTo(Ana), 1);
        Give(source, "docs/shared.bin", KeptTo(Ana, null, Ace(Allowed, 0, Ana, FullControl), Ace(Denied, 0, Ben, 0x10000)), 2);
        source.Folders["docs"] = KeptTo(Ana);
        var (plan, facts) = await PlanAsync(source, 0xA1, FormatVersions.AccountNames, Rebuilt);

        Assert.IsEmpty(Lines(RestoreMetadata.Declare(plan, facts, Rebuilt)));
        foreach (var item in plan.Items.Where(item => item.Path.StartsWith("docs", StringComparison.Ordinal)))
        {
            Assert.IsNotNull(facts[item.ObjectId].AccountNames, item.Path);
            Assert.IsNotNull(facts[item.ObjectId].Descriptor, item.Path);
        }

        // Held back where nothing resolves, as before.
        var unresolved = Rebuilt with { ResolveAccount = (_, _) => null };
        var line = Assert.ContainsSingle(RestoreMetadata.Declare(plan, facts, unresolved).Where(line => line.Capability == "security-descriptor-unknown-accounts"));
        Assert.Contains("2 file(s) and 1 folder(s)", line.Detail, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Plan_ADescriptorThatDoesNotTranslate_IsDeclaredOnTheLineForItsReason_NamingTheAccounts()
    {
        var source = Naming();
        Give(source, "docs/unnamed.bin", KeptTo(Unnamed), 1);
        Give(source, "docs/gone.bin", KeptTo(Gone), 2);
        Give(source, "docs/also-gone.bin", KeptTo(Ana, null, Ace(Allowed, 0, Gone, FullControl)), 3);
        Give(source, "docs/shared.bin", KeptTo(Ana, null, Ace(Allowed, 0, Ana, FullControl), Ace(Allowed, 0, Carl, ReadAndExecute)), 4);
        Give(source, "docs/fine.bin", KeptTo(Ana), 5);
        var (plan, facts) = await PlanAsync(source, 0xA2, FormatVersions.AccountNames, Rebuilt);

        var declared = RestoreMetadata.Declare(plan, facts, Rebuilt);

        var unnamed = Assert.ContainsSingle(declared.Where(line => line.Capability == "security-descriptor-unnamed-accounts"));
        Assert.AreEqual(
            $"Security descriptors captured on 1 file(s) name accounts this machine does not know that their folders do not name ({Unnamed}), "
            + "so they will not be applied; they will take the permissions of the folder they land in.",
            unnamed.Detail);
        var unknown = Assert.ContainsSingle(declared.Where(line => line.Capability == "security-descriptor-unknown-accounts"));
        Assert.AreEqual(
            "Security descriptors captured on 2 file(s) name accounts this machine does not have (account gone), so they will not be "
            + "applied; they will take the permissions of the folder they land in.",
            unknown.Detail);
        var shared = Assert.ContainsSingle(declared.Where(line => line.Capability == "security-descriptor-shared-accounts"));
        Assert.AreEqual(
            "Security descriptors captured on 1 file(s) name accounts that are one account on this machine (account ana, account carl), "
            + "so they will not be applied; they will take the permissions of the folder they land in.",
            shared.Detail);
        Assert.DoesNotContain(line => line.Capability is "security-descriptor-accounts" or "security-descriptors" or "security-descriptor-names-unread", declared);

        // A folder whose names could not be used says so, and why.
        var fine = plan.Items.Single(item => item.Path == "docs/fine.bin").ObjectId;
        var unread = new Dictionary<ObjectId, RestoreItemFacts>(facts)
        {
            [fine] = facts[fine] with { AccountNames = FolderAccountNames.Unread("its tree gives one account two names") },
        };
        var line = Assert.ContainsSingle(
            RestoreMetadata.Declare(plan, unread, Rebuilt).Where(line => line.Capability == "security-descriptor-names-unread"));
        Assert.AreEqual(
            "Security descriptors captured on 1 file(s) name accounts this machine does not know, and their folders' names for them "
            + "could not be used (its tree gives one account two names), so they will not be applied; they will take the permissions "
            + "of the folder they land in.",
            line.Detail);
    }

    [TestMethod]
    public async Task Plan_AFolderWhoseTreeNamesNobody_DeclaresItsDescriptorsAsBefore()
    {
        // Format 10 names nobody, however the capturing machine named them.
        var source = Naming();
        Give(source, "docs/anas.bin", KeptTo(Ana), 1);
        var (plan, facts) = await PlanAsync(source, 0xA3, FormatVersions.PaddedRecords, Rebuilt);

        var declared = RestoreMetadata.Declare(plan, facts, Rebuilt);

        var line = Assert.ContainsSingle(declared.Where(line => line.Capability == "security-descriptor-accounts"));
        Assert.Contains("1 file(s)", line.Detail, StringComparison.Ordinal);
        CollectionAssert.AreEqual(new[] { "security-descriptor-accounts" }, Lines(declared));
    }

    [TestMethod]
    public async Task Plan_ATranslatedDescriptorsOwner_IsJudgedByTheAccountItBecomes()
    {
        var source = Naming();
        Give(source, "docs/anas.bin", KeptTo(Ana), 1);
        Give(source, "docs/bens.bin", KeptTo(Ben), 2);
        var (plan, facts) = await PlanAsync(source, 0xA4, FormatVersions.AccountNames, Rebuilt);

        // The account may own by ana's account here, which Ana becomes, and
        // not by Ben's.
        var owners = Assert.ContainsSingle(RestoreMetadata.Declare(plan, facts, Rebuilt).Where(line => line.Capability == "security-descriptor-owners"));
        Assert.Contains("1 file(s)", owners.Detail, StringComparison.Ordinal);

        // Owning by the captured account is no owning by the one it becomes.
        var byCaptured = Rebuilt with { MayOwnBy = sid => sid == Ana || sid == Ben };
        Assert.Contains("2 file(s)", Assert.ContainsSingle(
            RestoreMetadata.Declare(plan, facts, byCaptured).Where(line => line.Capability == "security-descriptor-owners")).Detail, StringComparison.Ordinal);
        Assert.IsEmpty(Lines(RestoreMetadata.Declare(plan, facts, Rebuilt with { MayOwnBy = sid => sid is AnaHere or BenHere })));
    }

    [TestMethod]
    public async Task Plan_AnAuditListIsJudgedApart_AnAccountItAuditsThatDoesNotTranslate_HoldingBackItAlone()
    {
        var source = Naming();
        Give(source, "docs/audits-gone.bin", KeptTo(Ana, Acl(Ace(Audit, AuditSuccess, Gone))), 1);
        Give(source, "docs/audits-auditors.bin", KeptTo(Ana, Acl(Ace(Audit, AuditSuccess, Auditors))), 2);
        var (plan, facts) = await PlanAsync(source, 0xA5, FormatVersions.AccountNames, Rebuilt);

        var declared = RestoreMetadata.Declare(plan, facts, Rebuilt);

        var audits = Assert.ContainsSingle(declared.Where(line => line.Capability == "security-descriptor-audit-accounts"));
        Assert.Contains("1 file(s)", audits.Detail, StringComparison.Ordinal);
        CollectionAssert.AreEqual(new[] { "security-descriptor-audit-accounts" }, Lines(declared));

        // Without the privilege both audit lists are held back, one for its
        // account and one for the privilege.
        var unprivileged = RestoreMetadata.Declare(plan, facts, Rebuilt with { HoldsSecurityPrivilege = false });
        Assert.Contains("1 file(s)", Assert.ContainsSingle(
            unprivileged.Where(line => line.Capability == "security-descriptor-audit-lists")).Detail, StringComparison.Ordinal);
        Assert.Contains("1 file(s)", Assert.ContainsSingle(
            unprivileged.Where(line => line.Capability == "security-descriptor-audit-accounts")).Detail, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task PlanAndRun_ATranslatedDescriptor_IsNotOpenedWider_AndOneHeldBackIs()
    {
        // Both files were kept to their owner and the system, and land in a
        // folder that shares with Users. Ana's translates and is written;
        // Gone's is held back, and Users would gain it.
        var source = Naming();
        Give(source, "docs/anas.bin", KeptTo(Ana), 1);
        Give(source, "docs/gones.bin", KeptTo(Gone), 2);
        var here = Path.Combine(SpoolDirectory, "restored-here");
        var sharing = Rebuilt with
        {
            InheritedAccessAt = folder => folder == here
                ? new InheritedAccess(here, new Dictionary<string, uint> { [LocalSystem] = FullControl, [Users] = ReadAndExecute })
                : null,
        };
        var (store, keys, catalogue) = await PublishAsync(source, 0xA6, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            var plan = RestorePlanner.Plan(catalogue, SnapshotOf(0xA6), string.Empty, sharing);
            var facts = (await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None)).Facts;

            var planned = RestoreMetadata.OpenedWider(plan, facts, sharing, _ => here);
            Assert.IsNotNull(planned);
            Assert.AreEqual(1, planned.Files);
            Assert.Contains(line => line.Capability == "wider-access", RestoreMetadata.Declare(plan, facts, sharing, _ => here));

            using var reader = new RepositoryReader(Repo, keys, store, Authority);
            reader.UseLocationSource(catalogue.ResolveLocation);
            var run = await RestoreMetadata.OpenedWiderAsync(plan, sharing, _ => here, reader, CancellationToken.None);
            Assert.IsNotNull(run);
            Assert.AreEqual(1, run.Files, "the run judges as its plan does");

            // Neither translates where nothing resolves, and both are judged.
            var unresolved = sharing with { ResolveAccount = (_, _) => null };
            Assert.AreEqual(2, RestoreMetadata.OpenedWider(plan, facts, unresolved, _ => here)?.Files);
            using var again = new RepositoryReader(Repo, keys, store, Authority);
            again.UseLocationSource(catalogue.ResolveLocation);
            Assert.AreEqual(2, (await RestoreMetadata.OpenedWiderAsync(plan, unresolved, _ => here, again, CancellationToken.None))?.Files);
        }
    }

    [TestMethod]
    public async Task Probe_ReadsAFoldersChainOnce_OnlyWhereADescriptorNamesAnAccountTheTargetDoesNotKnow()
    {
        var source = Naming();
        for (var i = 0; i < 4; i++)
        {
            Give(source, $"docs/f-{i}.bin", KeptTo(Ana), (byte)i);
        }

        var (store, keys, catalogue) = await PublishAsync(source, 0xA7, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            async Task<(int Reads, IReadOnlyDictionary<ObjectId, RestoreItemFacts> Facts)> ProbeAsync(RestoreTargetProfile target)
            {
                var counting = new CountingObjectStore(store);
                var probed = await RestoreBlobSet.ResolveAsync(
                    catalogue, RestorePlanner.Plan(catalogue, SnapshotOf(0xA7), string.Empty, target), counting, Repo, keys, CancellationToken.None);
                return (counting.Reads, probed.Facts);
            }

            var (knownReads, known) = await ProbeAsync(Rebuilt with { KnowsAccount = _ => true });
            var (unwrittenReads, unwritten) = await ProbeAsync(Rebuilt with { SupportsSecurityDescriptors = false });
            var (translatedReads, translated) = await ProbeAsync(Rebuilt);

            Assert.IsTrue(known.Values.All(facts => facts.AccountNames is null && facts.Descriptor is null), "the capturing machine knows every account");
            Assert.IsTrue(unwritten.Values.All(facts => facts.AccountNames is null && facts.Descriptor is null), "a target that writes no descriptor");
            Assert.AreEqual(knownReads, unwrittenReads);
            Assert.AreEqual(knownReads + 1, translatedReads, "docs's tree, read once");
            var named = translated.Values.Where(facts => facts.AccountNames is not null).ToList();
            Assert.HasCount(4, named);
            Assert.IsTrue(named.All(facts => ReferenceEquals(facts.AccountNames, named[0].AccountNames)), "the four files share their folder's names");
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows keeps a file's security descriptor")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public async Task Run_OnWindows_AFilesDescriptor_ComesBackTranslatedByItsFoldersNames_AndNothingIsSaid()
    {
        var current = WindowsAccount.Current();
        if (current is null)
        {
            Assert.Inconclusive("This test runs as an account of no machine or domain, as LocalSystem is.");
        }

        // The capturing machine called Gone by the name of the account
        // running this test, which this machine knows by another SID.
        var security = new FileSecurity();
        security.SetOwner(new SecurityIdentifier(Gone));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(Gone), FileSystemRights.FullControl, AccessControlType.Allow));
        var source = new FakeFileSystemSource();
        source.SidNames[Hex(Gone)] = (current.Kind, current.Name);
        Give(source, "docs/kept.bin", new EntryMetadata { ModifiedAt = Modified, WindowsSecurityDescriptor = security.GetSecurityDescriptorBinaryForm() }, 1);
        var target = RestoreTargetProfile.ForLocalPlatform();
        var (store, keys, catalogue) = await PublishAsync(source, 0xA8, FormatVersions.AccountNames);
        using (keys)
        using (catalogue)
        {
            var plan = RestorePlanner.Plan(catalogue, SnapshotOf(0xA8), string.Empty, target);
            var facts = (await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None)).Facts;
            Assert.IsEmpty(Lines(RestoreMetadata.Declare(plan, facts, target)));

            using var reader = new RepositoryReader(Repo, keys, store, Authority);
            await reader.LoadBlobsAsync(CancellationToken.None);
            var output = Path.Combine(SpoolDirectory, "restored-translated");
            var receipt = await new RestoreExecutor(reader, target).ExecuteAsync(
                plan, output,
                new RestoreExecutionOptions
                {
                    DestinationMode = RestoreDestinationMode.InPlace,
                    RunId = "descriptor-translation",
                    NowUnixMilliseconds = 1_722_700_000_000,
                },
                CancellationToken.None);

            var item = receipt.Items.Single(candidate => candidate.Path == "docs/kept.bin");
            Assert.IsNull(item.NotApplied, item.Detail);
            var me = new SecurityIdentifier(current.Sid.ToArray(), 0);
            var landed = new FileInfo(Path.Combine(output, "docs", "kept.bin")).GetAccessControl();
            Assert.AreEqual(me, landed.GetOwner(typeof(SecurityIdentifier)));
            Assert.AreEqual(me, Assert.ContainsSingle(landed.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()).IdentityReference);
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
        ClientVersion = "restore-descriptor-translation-tests/1.0",
    };

    private async Task<(IObjectStore Store, RepositoryKeySet Keys, CatalogueDb Catalogue)> PublishAsync(
        FakeFileSystemSource source, byte seed, ushort formatVersion)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"descriptor-translation-{seed:x2}.db"), Repo);

        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, $"sequence-{seed:x2}.txt"))),
                SpoolDirectory, formatVersion, observer: null, catalogue)
            .PublishAsync(Job(source, seed), CancellationToken.None);

        return (store, keys, catalogue);
    }

    /// <summary>The plan for <paramref name="target"/>, and what its probe says of each item.</summary>
    private async Task<(RestorePlan Plan, IReadOnlyDictionary<ObjectId, RestoreItemFacts> Facts)> PlanAsync(
        FakeFileSystemSource source, byte seed, ushort formatVersion, RestoreTargetProfile target)
    {
        var (store, keys, catalogue) = await PublishAsync(source, seed, formatVersion);
        using (keys)
        using (catalogue)
        {
            var plan = RestorePlanner.Plan(catalogue, SnapshotOf(seed), string.Empty, target);
            var probed = await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None);
            Assert.IsEmpty(probed.Missing);
            return (plan, probed.Facts);
        }
    }
}
