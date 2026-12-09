using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// At format 11 a backup's walk names, in each folder's tree, the accounts
/// and groups its entries' POSIX ACLs name by number (FR-MAN-003;
/// [ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §1 and §2; specification 06 §5.1 and §9). A tree names those of its
/// files, links and special files, sorted by kind and then by number, each
/// once, and the head of a chain names the folder's own default and access
/// ACLs' too; a sub-folder names its own in its own tree. A number the
/// capturing machine does not name, and a name key 6 cannot hold, are left
/// out, and a tree that would name nobody carries no key 6. Each manifest of
/// a chain names only its own entries' accounts, and they count toward its
/// shard's budget. Below format 11 no tree names anyone and no name is asked
/// for. A file's version is unchanged by its folder's names, so an unchanged
/// file is still taken from the snapshot before; a folder whose tree differs
/// from that snapshot's only by access time keeps the tree, names and all
/// (ADR-0099), and one whose names differ, as at the first format-11 backup
/// or after an account is renamed, gets a new tree. A Windows security
/// descriptor's owner, group and the accounts its access and audit lists name
/// are named the same way, by SID, where the SID is of the form
/// <c>S-1-5-21-…</c>: the capturing machine's own accounts and groups by
/// their names alone, a domain's as <c>DOMAIN\name</c>, as the source names
/// them (ADR-0234 Amendment 6). A built-in or well-known SID is never asked
/// about, and a descriptor that does not read names nobody.
/// </summary>
/// <remarks>Does not establish FR-RST-003: nothing here restores an ACL.</remarks>
[TestClass]
public sealed class TreeAccountNamesCaptureTests : ArchiveTestHarness
{
    private const uint Alice = 1000;
    private const uint Bob = 1001;
    private const uint Carol = 1002;
    private const uint Nameless = 4242;
    private const uint Staff = 2000;
    private const uint Wheel = 2001;

    private const string Ana = "S-1-5-21-1-2-3-1001";
    private const string NoneGroup = "S-1-5-21-1-2-3-513";
    private const string Auditors = "S-1-5-21-1-2-3-1020";
    private const string Departed = "S-1-5-21-1-2-3-1404";
    private const string Dana = "S-1-5-21-10-20-30-1105";
    private const string Eve = "S-1-5-21-10-20-30-1106";
    private const string DomainUsers = "S-1-5-21-10-20-30-513";
    private const string LocalSystem = "S-1-5-18";
    private const string Administrators = "S-1-5-32-544";
    private const string Everyone = "S-1-1-0";

    private const ulong FirstRead = 1_722_000_000_000;
    private const ulong SecondRead = 1_722_600_000_000;

    private static readonly byte[] First = [.. Enumerable.Repeat((byte)0xA1, 16)];
    private static readonly byte[] Second = [.. Enumerable.Repeat((byte)0xB2, 16)];

    private static AccountName User(uint uid, string name) => AccountName.Posix(AccountNameKind.LinuxAccount, uid, name);

    private static AccountName Group(uint gid, string name) => AccountName.Posix(AccountNameKind.LinuxGroup, gid, name);

    /// <summary>An ACL as Linux keeps one: its owner, group, mask and other entries, and the named ones between.</summary>
    private static byte[] Acl(params (ushort Tag, uint Id)[] named) => Xattr.Acl(
        [
            (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
            .. named.Where(entry => entry.Tag == Xattr.AclUser).Select(entry => (entry.Tag, (ushort)4, entry.Id)),
            (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
            .. named.Where(entry => entry.Tag == Xattr.AclGroup).Select(entry => (entry.Tag, (ushort)4, entry.Id)),
            (Xattr.AclMask, 4, Xattr.AclUndefinedId),
            (Xattr.AclOther, 0, Xattr.AclUndefinedId),
        ]);

    private static (ushort Tag, uint Id) U(uint uid) => (Xattr.AclUser, uid);

    private static (ushort Tag, uint Id) G(uint gid) => (Xattr.AclGroup, gid);

    private static ExtendedAttributeEntry AccessAcl(byte[] acl) => new("system.posix_acl_access"u8.ToArray(), acl);

    private static ExtendedAttributeEntry DefaultAcl(byte[] acl) => new("system.posix_acl_default"u8.ToArray(), acl);

    private static AccountName Windows(AccountNameKind kind, string sid, string name) =>
        AccountName.Windows(kind, SecurityDescriptors.Sid(sid), name);

    private static string Hex(string sid) => Convert.ToHexString(SecurityDescriptors.Sid(sid));

    private static byte[] Allow(string sid) => SecurityDescriptors.Ace(SecurityDescriptors.Allowed, 0, sid);

    private static byte[] Deny(string sid) => SecurityDescriptors.Ace(SecurityDescriptors.Denied, 0, sid);

    /// <summary>A self-relative descriptor of an owner, a group and a DACL of <paramref name="aces"/>.</summary>
    private static byte[] Descriptor(string? owner, string? group, params byte[][] aces) =>
        SecurityDescriptors.Build(owner, group, SecurityDescriptors.Acl(aces));

    private static void NameSid(FakeFileSystemSource source, string sid, AccountNameKind kind, string name) =>
        source.SidNames[Hex(sid)] = (kind, name);

    /// <summary>
    /// A machine whose own account ana, groups None and Auditors, and whose
    /// domain CORP's accounts dana and eve and group Domain Users, it names.
    /// </summary>
    private static FakeFileSystemSource WindowsNamingSource()
    {
        var source = NamingSource();
        NameSid(source, Ana, AccountNameKind.WindowsMachineAccount, "ana");
        NameSid(source, NoneGroup, AccountNameKind.WindowsMachineGroup, "None");
        NameSid(source, Auditors, AccountNameKind.WindowsMachineGroup, "Auditors");
        NameSid(source, Dana, AccountNameKind.WindowsDomainAccount, @"CORP\dana");
        NameSid(source, Eve, AccountNameKind.WindowsDomainAccount, @"CORP\eve");
        NameSid(source, DomainUsers, AccountNameKind.WindowsDomainGroup, @"CORP\Domain Users");
        return source;
    }

    private static void GiveDescriptor(FakeFileSystemSource source, string path, byte[] descriptor)
    {
        var node = source.AddFile(path, Encoding.UTF8.GetBytes(path));
        node.Metadata = node.Metadata with { WindowsSecurityDescriptor = descriptor };
    }

    private static FakeFileSystemSource NamingSource()
    {
        var source = new FakeFileSystemSource();
        source.AccountNames[(AccountNameKind.LinuxAccount, Alice)] = "alice";
        source.AccountNames[(AccountNameKind.LinuxAccount, Bob)] = "bob";
        source.AccountNames[(AccountNameKind.LinuxAccount, Carol)] = "carol";
        source.AccountNames[(AccountNameKind.LinuxGroup, Staff)] = "staff";
        source.AccountNames[(AccountNameKind.LinuxGroup, Wheel)] = "wheel";
        source.Folders[string.Empty] = new EntryMetadata { ModifiedAt = 1_721_000_000_000, AccessedAt = FirstRead };
        return source;
    }

    private static void GiveAcl(FakeFileSystemSource source, string path, params ExtendedAttributeEntry[] attributes)
    {
        var node = source.AddFile(path, Encoding.UTF8.GetBytes(path));
        node.Metadata = node.Metadata with { ExtendedAttributes = attributes };
    }

    /// <summary>
    /// docs holds a file whose ACL grants bob, and docs's own ACLs grant carol
    /// and, by default, the group wheel.
    /// </summary>
    private static FakeFileSystemSource Docs()
    {
        var source = NamingSource();
        GiveAcl(source, "docs/report.txt", AccessAcl(Acl(U(Bob))));
        source.Folders["docs"] = new EntryMetadata
        {
            ModifiedAt = 1_721_000_000_000,
            PosixMode = 0x1ED,
            AccessedAt = FirstRead,
            ExtendedAttributes = [AccessAcl(Acl(U(Carol))), DefaultAcl(Acl(G(Wheel)))],
        };
        return source;
    }

    // What the first backup's own walk did to every folder it read.
    private static void ReadEveryFolder(FakeFileSystemSource source)
    {
        foreach (var path in source.Folders.Keys.ToList())
        {
            source.Folders[path] = source.Folders[path] with { AccessedAt = SecondRead };
        }
    }

    private CatalogueDb OpenCatalogue() => CatalogueDb.Open(Path.Combine(SpoolDirectory, "catalogue.db"), Repo);

    private async Task<PublishedTreeSnapshot> PublishAsync(
        FakeFileSystemSource source,
        ushort formatVersion,
        byte[]? snapshotId = null,
        CatalogueDb? catalogue = null,
        byte[]? prior = null)
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        var job = new SnapshotJob
        {
            Source = source,
            Roots = [new ScanRoot("/")],
            DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
            BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
            SnapshotId = snapshotId ?? First,
            NowUnixMilliseconds = prior is null ? 1_722_600_000_000UL : 1_722_700_000_001UL,
            DeclaredMaxDurationMs = 3_600_000,
            ExpiryGeneration = 5,
            ClientVersion = "tree-account-names-capture-tests/1.0",
        };

        return await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
                SpoolDirectory, formatVersion, observer: null, catalogue)
            .PublishAsync(
                prior is null ? job : job with { PriorSnapshotId = prior, ParentSnapshots = [prior] },
                CancellationToken.None);
    }

    /// <summary>The chain of the folder at <paramref name="path"/> under <paramref name="rootTree"/>, the root's for the empty path.</summary>
    private async Task<IReadOnlyList<TreeManifest>> ChainAtAsync(ObjectId rootTree, string path)
    {
        using var keys = CreateKeys();
        using var reader = new RepositoryReader(Repo, keys, CreateStore(), Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        var chain = await ChainAsync(reader, rootTree);
        foreach (var component in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = TreeChain.ValidateAndFlatten(chain)
                .Single(candidate => Encoding.UTF8.GetString(candidate.Name.Span) == component);
            Assert.AreEqual(EntryKind.DirectoryPlaceholder, entry.EntryKind);
            chain = await ChainAsync(reader, entry.ObjectId);
        }

        return chain;
    }

    /// <summary>Every manifest of every folder under <paramref name="rootTree"/>.</summary>
    private async Task<IReadOnlyList<TreeManifest>> EveryTreeAsync(ObjectId rootTree)
    {
        using var keys = CreateKeys();
        using var reader = new RepositoryReader(Repo, keys, CreateStore(), Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        var trees = new List<TreeManifest>();
        var folders = new Stack<ObjectId>([rootTree]);
        while (folders.TryPop(out var folder))
        {
            var chain = await ChainAsync(reader, folder);
            trees.AddRange(chain);
            foreach (var entry in TreeChain.ValidateAndFlatten(chain).Where(entry => entry.EntryKind == EntryKind.DirectoryPlaceholder))
            {
                folders.Push(entry.ObjectId);
            }
        }

        return trees;
    }

    private static async Task<IReadOnlyList<TreeManifest>> ChainAsync(RepositoryReader reader, ObjectId head)
    {
        List<TreeManifest> chain = [];
        for (ObjectId? next = head; next is { } id;)
        {
            var read = await reader.ReadSegmentAsync(id, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
            var tree = TreeManifestCodec.Decode(read.Plaintext!);
            chain.Add(tree);
            next = tree.Continuation;
        }

        // A chain that gave one account two names would be refused here.
        _ = TreeChain.ValidateAndFlatten(chain);
        return chain;
    }

    private async Task<TreeManifest> TreeAtAsync(ObjectId rootTree, string path) =>
        Assert.ContainsSingle(await ChainAtAsync(rootTree, path));

    [TestMethod]
    public async Task AtFormatEleven_AFoldersTree_NamesTheAccountsItsFilesAclsName_SortedByKindThenNumber_EachOnce()
    {
        var source = NamingSource();
        GiveAcl(source, "a.txt", AccessAcl(Acl(U(Bob), G(Staff))));
        GiveAcl(source, "b.txt", AccessAcl(Acl(U(Bob), U(Alice))));
        source.AddFile("c.txt", [3]);

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        var root = await TreeAtAsync(published.RootTreeObjectId, string.Empty);
        CollectionAssert.AreEqual(
            new[] { User(Alice, "alice"), User(Bob, "bob"), Group(Staff, "staff") },
            root.AccountNames?.ToArray());

        // Asked once a walk, however many files name it, so every manifest
        // of a chain gives one number the one name.
        Assert.AreEqual(1, source.AccountsAsked.Count(asked => asked == (AccountNameKind.LinuxAccount, Bob)));
    }

    [TestMethod]
    public async Task AFoldersOwnAcls_AreNamedInItsOwnTree_AndASubFoldersEntries_InTheSubFoldersTreeAlone()
    {
        var source = Docs();
        GiveAcl(source, "top.txt", AccessAcl(Acl(U(Alice))));
        source.Folders[string.Empty] = source.Folders[string.Empty] with
        {
            ExtendedAttributes = [DefaultAcl(Acl(G(Staff)))],
        };

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        var root = await TreeAtAsync(published.RootTreeObjectId, string.Empty);
        CollectionAssert.AreEqual(
            new[] { User(Alice, "alice"), Group(Staff, "staff") }, root.AccountNames?.ToArray(),
            "the root names its own file's account and its own default ACL's group, and nothing of docs");

        var docs = await TreeAtAsync(published.RootTreeObjectId, "docs");
        CollectionAssert.AreEqual(
            new[] { User(Bob, "bob"), User(Carol, "carol"), Group(Wheel, "wheel") }, docs.AccountNames?.ToArray(),
            "docs names its file's account and its own access and default ACLs'");
    }

    [TestMethod]
    public async Task ANumberThisMachineDoesNotName_IsLeftOut_AndSoIsANameKeySixCannotHold()
    {
        var source = NamingSource();
        source.AccountNames[(AccountNameKind.LinuxAccount, Bob)] = string.Empty;
        source.AccountNames[(AccountNameKind.LinuxAccount, Carol)] = new string('c', 513);
        GiveAcl(source, "shared.txt", AccessAcl(Acl(U(Alice), U(Bob), U(Carol), U(Nameless), G(Staff))));
        GiveAcl(source, "quiet/only-nameless.txt", AccessAcl(Acl(U(Nameless))));

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        CollectionAssert.AreEqual(
            new[] { User(Alice, "alice"), Group(Staff, "staff") },
            (await TreeAtAsync(published.RootTreeObjectId, string.Empty)).AccountNames?.ToArray());
        Assert.IsNull(
            (await TreeAtAsync(published.RootTreeObjectId, "quiet")).AccountNames,
            "a folder whose only number has no name names nobody");
    }

    [TestMethod]
    public async Task AFolderWhoseAclsNameNobody_HasNoKeySix()
    {
        var source = NamingSource();
        source.AddFile("plain.txt", [1]);
        GiveAcl(source, "anonymous.txt", AccessAcl(Acl()));

        // A named user, then a tag no ACL has: the value does not parse, and
        // the user it seems to grant is not named.
        GiveAcl(source, "unreadable.txt", AccessAcl(Xattr.Acl((Xattr.AclUser, 4, Alice), (0x40, 4, Bob))));
        GiveAcl(source, "not-an-acl.txt", new ExtendedAttributeEntry("user.posix_acl_access"u8.ToArray(), Acl(U(Alice))));
        source.Folders[string.Empty] = source.Folders[string.Empty] with { ExtendedAttributes = [DefaultAcl(Acl())] };

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        Assert.IsNull((await TreeAtAsync(published.RootTreeObjectId, string.Empty)).AccountNames);
        Assert.IsEmpty(source.AccountsAsked);
    }

    [TestMethod]
    public async Task AtFormatTen_NoTreeNamesAnyone_AndNoNameIsAskedFor()
    {
        var source = Docs();
        GiveAcl(source, "top.txt", AccessAcl(Acl(U(Alice), G(Staff))));

        var published = await PublishAsync(source, FormatVersions.PaddedRecords);

        var trees = await EveryTreeAsync(published.RootTreeObjectId);
        Assert.HasCount(2, trees);
        Assert.IsTrue(trees.All(tree => tree.AccountNames is null), "a reader of format 10 refuses key 6");
        Assert.IsEmpty(source.AccountsAsked);
    }

    [TestMethod]
    public async Task AChainsManifests_EachNameTheirOwnEntriesAccounts_AndTheHeadTheFoldersOwnToo()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var source = NamingSource();
        for (var i = 0u; i < 30; i++)
        {
            source.AccountNames[(AccountNameKind.LinuxAccount, 3000 + i)] = $"user-{i:D2}";
            GiveAcl(source, $"wide/f-{i:D2}.txt", AccessAcl(Acl(U(3000 + i), G(Staff))));
        }

        source.Folders["wide"] = new EntryMetadata { ModifiedAt = 1_721_000_000_000, ExtendedAttributes = [DefaultAcl(Acl(G(Wheel)))] };

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        var chain = await ChainAtAsync(published.RootTreeObjectId, "wide");
        Assert.IsGreaterThan(2, chain.Count, "a budget this small writes thirty entries as a chain");
        for (var at = 0; at < chain.Count; at++)
        {
            var own = chain[at].Entries
                .Select(entry => uint.Parse(Encoding.UTF8.GetString(entry.Name.Span)[2..4], System.Globalization.CultureInfo.InvariantCulture))
                .Select(i => User(3000 + i, $"user-{i:D2}"))
                .Append(Group(Staff, "staff"));
            var expected = (at == 0 ? own.Append(Group(Wheel, "wheel")) : own).Order(AccountName.IdOrder).ToArray();
            CollectionAssert.AreEqual(expected, chain[at].AccountNames?.ToArray(), $"manifest {at} of the chain");
        }

        Assert.HasCount(32, TreeChain.AccountNamesOf(chain));
    }

    [TestMethod]
    public async Task AnEntrysNames_CountTowardItsShardsBudget()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var source = NamingSource();
        for (var i = 0u; i < 12; i++)
        {
            source.AccountNames[(AccountNameKind.LinuxAccount, 3000 + i)] = $"an-account-whose-name-is-long-enough-to-matter-{i:D2}";
            GiveAcl(source, $"wide/f-{i:D2}.txt", AccessAcl(Acl(U(3000 + i))));
        }

        var unnamed = await PublishAsync(source, FormatVersions.PaddedRecords);
        var named = await PublishAsync(source, FormatVersions.AccountNames, snapshotId: Second);

        var withoutNames = (await ChainAtAsync(unnamed.RootTreeObjectId, "wide")).Count;
        var withNames = (await ChainAtAsync(named.RootTreeObjectId, "wide")).Count;
        Assert.IsGreaterThan(withoutNames, withNames, "a shard that holds names holds fewer entries");
    }

    [TestMethod]
    public async Task AFoldersOwnNames_CountTowardItsHeadsBudget()
    {
        // Six small files fit one manifest of 400 bytes. Twelve long group
        // names the folder's own default ACL gives fill the head before any
        // of them, so the head keeps one and the rest go to a continuation.
        PublicationOrchestrator.TreeShardBudget = 400;
        var source = NamingSource();
        var groups = new List<(ushort Tag, uint Id)>();
        for (var i = 0u; i < 12; i++)
        {
            source.AccountNames[(AccountNameKind.LinuxGroup, 4000 + i)] = $"a-group-whose-name-is-long-enough-to-matter-{i:D2}";
            groups.Add(G(4000 + i));
        }

        for (var i = 0; i < 6; i++)
        {
            source.AddFile($"wide/f-{i:D2}.txt", [1]);
        }

        source.Folders["wide"] = new EntryMetadata
        {
            ModifiedAt = 1_721_000_000_000,
            ExtendedAttributes = [DefaultAcl(Acl([.. groups]))],
        };

        var unnamed = await PublishAsync(source, FormatVersions.PaddedRecords);
        var named = await PublishAsync(source, FormatVersions.AccountNames, snapshotId: Second);

        Assert.HasCount(1, await ChainAtAsync(unnamed.RootTreeObjectId, "wide"), "six small files fit one manifest");
        var chain = await ChainAtAsync(named.RootTreeObjectId, "wide");
        Assert.HasCount(2, chain, "the folder's own names fill the head before its entries");
        Assert.HasCount(1, chain[0].Entries);
        Assert.HasCount(12, chain[0].AccountNames!);
        Assert.IsNull(chain[1].AccountNames, "its continuation's files name nobody");
    }

    [TestMethod]
    public async Task ASecondBackupOfUnchangedFiles_TakesEveryVersionFromTheFirst_AndItsTreesStillNameTheAccounts()
    {
        var source = Docs();
        GiveAcl(source, "top.txt", AccessAcl(Acl(U(Alice))));
        source.AddFile("plain.txt", [1]);
        using var catalogue = OpenCatalogue();

        var first = await PublishAsync(source, FormatVersions.AccountNames, First, catalogue);
        var opened = source.OpenCount;
        var second = await PublishAsync(source, FormatVersions.AccountNames, Second, catalogue, prior: First);

        Assert.AreEqual(3, second.FileCount);
        Assert.AreEqual(second.FileCount, second.FilesReused, "a folder's names are not in a file's metadata");
        Assert.AreEqual(opened, source.OpenCount, "no file was read again");
        Assert.AreEqual(first.RootTreeObjectId, second.RootTreeObjectId);
        CollectionAssert.AreEqual(
            new[] { User(Bob, "bob"), User(Carol, "carol"), Group(Wheel, "wheel") },
            (await TreeAtAsync(second.RootTreeObjectId, "docs")).AccountNames?.ToArray());
    }

    [TestMethod]
    public async Task TheFirstFormatElevenBackup_OverATreeThatDiffersOnlyByNames_WritesANewTree_StatingTheAccessTimeItHasNow()
    {
        var source = Docs();
        using var catalogue = OpenCatalogue();

        var before = await PublishAsync(source, FormatVersions.PaddedRecords, First, catalogue);
        ReadEveryFolder(source);
        var after = await PublishAsync(source, FormatVersions.AccountNames, Second, catalogue, prior: First);

        Assert.AreEqual(after.FileCount, after.FilesReused, "the upgrade restates no file");
        var docsBefore = catalogue.LookupPath(First, "docs")!.ObjectId;
        var docsAfter = catalogue.LookupPath(Second, "docs")!.ObjectId;
        Assert.AreNotEqual(docsBefore, docsAfter, "a tree that names accounts is a new tree");
        Assert.AreEqual(
            catalogue.LookupPath(First, "docs/report.txt")!.ObjectId, catalogue.LookupPath(Second, "docs/report.txt")!.ObjectId);

        var docs = await TreeAtAsync(after.RootTreeObjectId, "docs");
        CollectionAssert.AreEqual(
            new[] { User(Bob, "bob"), User(Carol, "carol"), Group(Wheel, "wheel") }, docs.AccountNames?.ToArray());
        Assert.AreEqual(SecondRead, docs.Metadata!.AccessedAt, "more than the access time differs, so it is the time it has now");
        Assert.IsNull((await TreeAtAsync(before.RootTreeObjectId, "docs")).AccountNames);
    }

    [TestMethod]
    public async Task OnlyTheAccessTimesMoved_AtFormatEleven_AFolderThatNamesAccounts_KeepsItsTree()
    {
        var source = Docs();
        using var catalogue = OpenCatalogue();

        var first = await PublishAsync(source, FormatVersions.AccountNames, First, catalogue);
        ReadEveryFolder(source);
        var second = await PublishAsync(source, FormatVersions.AccountNames, Second, catalogue, prior: First);

        Assert.AreEqual(first.RootTreeObjectId, second.RootTreeObjectId);
        var docs = await TreeAtAsync(second.RootTreeObjectId, "docs");
        Assert.AreEqual(FirstRead, docs.Metadata!.AccessedAt);
        Assert.IsNotNull(docs.AccountNames);
    }

    [TestMethod]
    public async Task OnlyTheAccessTimesMoved_AFolderWrittenAsAChainThatNamesAccounts_KeepsItsChain()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var source = NamingSource();
        for (var i = 0u; i < 12; i++)
        {
            GiveAcl(source, $"wide/f-{i:D2}.txt", AccessAcl(Acl(i % 2 == 0 ? U(Alice) : U(Bob))));
        }

        source.Folders["wide"] = new EntryMetadata { ModifiedAt = 1_721_000_000_000, AccessedAt = FirstRead };
        using var catalogue = OpenCatalogue();

        var first = await PublishAsync(source, FormatVersions.AccountNames, First, catalogue);
        ReadEveryFolder(source);
        var second = await PublishAsync(source, FormatVersions.AccountNames, Second, catalogue, prior: First);

        Assert.IsGreaterThan(1, (await ChainAtAsync(first.RootTreeObjectId, "wide")).Count, "the premise: wide is a chain");
        Assert.AreEqual(catalogue.LookupPath(First, "wide")!.ObjectId, catalogue.LookupPath(Second, "wide")!.ObjectId);
        Assert.AreEqual(first.RootTreeObjectId, second.RootTreeObjectId);
    }

    [TestMethod]
    public async Task AnAccountRenamedSinceTheBackupBefore_GivesItsFolderANewTree_AndRestatesNoFile()
    {
        var source = Docs();
        using var catalogue = OpenCatalogue();

        await PublishAsync(source, FormatVersions.AccountNames, First, catalogue);
        ReadEveryFolder(source);
        source.AccountNames[(AccountNameKind.LinuxAccount, Bob)] = "robert";
        var second = await PublishAsync(source, FormatVersions.AccountNames, Second, catalogue, prior: First);

        Assert.AreEqual(second.FileCount, second.FilesReused);
        Assert.AreNotEqual(catalogue.LookupPath(First, "docs")!.ObjectId, catalogue.LookupPath(Second, "docs")!.ObjectId);
        var docs = await TreeAtAsync(second.RootTreeObjectId, "docs");
        CollectionAssert.AreEqual(
            new[] { User(Bob, "robert"), User(Carol, "carol"), Group(Wheel, "wheel") }, docs.AccountNames?.ToArray());
        Assert.AreEqual(SecondRead, docs.Metadata!.AccessedAt);
    }

    [TestMethod]
    public async Task AtFormatEleven_AFoldersTree_NamesItsFilesDescriptorsSids_TheMachinesByNameAlone_ADomainsWithItsDomain_SortedByKindThenSid()
    {
        var source = WindowsNamingSource();
        GiveDescriptor(source, "a.txt", Descriptor(
            Ana, NoneGroup,
            Allow(Dana),
            SecurityDescriptors.Ace(SecurityDescriptors.Allowed, SecurityDescriptors.Inherited, LocalSystem),
            SecurityDescriptors.Ace(SecurityDescriptors.Allowed, SecurityDescriptors.Inherited, Administrators)));
        GiveDescriptor(source, "b.txt", SecurityDescriptors.Build(
            Ana, NoneGroup,
            SecurityDescriptors.Acl(Deny(Eve), Allow(DomainUsers), Allow(Everyone)),
            sacl: SecurityDescriptors.Acl(SecurityDescriptors.Ace(SecurityDescriptors.Audit, SecurityDescriptors.AuditSuccess, Auditors))));
        source.AddFile("c.txt", [3]);

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        var root = await TreeAtAsync(published.RootTreeObjectId, string.Empty);
        CollectionAssert.AreEqual(
            new[]
            {
                Windows(AccountNameKind.WindowsMachineAccount, Ana, "ana"),
                Windows(AccountNameKind.WindowsMachineGroup, NoneGroup, "None"),
                Windows(AccountNameKind.WindowsMachineGroup, Auditors, "Auditors"),
                Windows(AccountNameKind.WindowsDomainAccount, Dana, @"CORP\dana"),
                Windows(AccountNameKind.WindowsDomainAccount, Eve, @"CORP\eve"),
                Windows(AccountNameKind.WindowsDomainGroup, DomainUsers, @"CORP\Domain Users"),
            },
            root.AccountNames?.ToArray());

        Assert.AreEqual(1, source.SidsAsked.Count(asked => asked == Hex(Ana)), "asked once a walk, however many descriptors name it");
        Assert.IsTrue(
            source.SidsAsked.All(asked => AccountName.IsNameableSid(Convert.FromHexString(asked))),
            "a built-in or well-known SID is never asked about");
    }

    [TestMethod]
    public async Task AFoldersOwnDescriptor_IsNamedInItsOwnTree_AndASubFoldersEntriesDescriptors_InTheSubFoldersTreeAlone()
    {
        var source = WindowsNamingSource();
        GiveDescriptor(source, "top.txt", Descriptor(Ana, null));
        GiveDescriptor(source, "docs/report.txt", Descriptor(Dana, null));
        source.Folders[string.Empty] = source.Folders[string.Empty] with
        {
            WindowsSecurityDescriptor = Descriptor(null, NoneGroup, Allow(LocalSystem)),
        };
        source.Folders["docs"] = new EntryMetadata
        {
            ModifiedAt = 1_721_000_000_000,
            AccessedAt = FirstRead,
            WindowsSecurityDescriptor = Descriptor(Eve, DomainUsers),
        };

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        CollectionAssert.AreEqual(
            new[]
            {
                Windows(AccountNameKind.WindowsMachineAccount, Ana, "ana"),
                Windows(AccountNameKind.WindowsMachineGroup, NoneGroup, "None"),
            },
            (await TreeAtAsync(published.RootTreeObjectId, string.Empty)).AccountNames?.ToArray(),
            "the root names its own file's owner and its own descriptor's group, and nothing of docs");
        CollectionAssert.AreEqual(
            new[]
            {
                Windows(AccountNameKind.WindowsDomainAccount, Dana, @"CORP\dana"),
                Windows(AccountNameKind.WindowsDomainAccount, Eve, @"CORP\eve"),
                Windows(AccountNameKind.WindowsDomainGroup, DomainUsers, @"CORP\Domain Users"),
            },
            (await TreeAtAsync(published.RootTreeObjectId, "docs")).AccountNames?.ToArray(),
            "docs names its file's owner and its own descriptor's owner and group");
    }

    [TestMethod]
    public async Task ASidThisMachineDoesNotName_IsLeftOut_AndSoIsANameKeySixCannotHold()
    {
        const string Empty = "S-1-5-21-10-20-30-1107";
        const string TooLong = "S-1-5-21-10-20-30-1108";
        const string Unpaired = "S-1-5-21-10-20-30-1109";
        const string Longest = "S-1-5-21-10-20-30-1110";
        var source = WindowsNamingSource();
        NameSid(source, Empty, AccountNameKind.WindowsDomainAccount, string.Empty);
        NameSid(source, TooLong, AccountNameKind.WindowsDomainAccount, @"CORP\" + new string('\u00e9', 254));
        NameSid(source, Unpaired, AccountNameKind.WindowsDomainAccount, "CORP\\h\ud800l");
        NameSid(source, Longest, AccountNameKind.WindowsDomainAccount, @"CORP\" + new string('\u00e9', 253) + "x");
        GiveDescriptor(source, "shared.txt", Descriptor(
            Ana, null, Allow(Departed), Allow(Empty), Allow(TooLong), Allow(Unpaired), Allow(Longest)));
        GiveDescriptor(source, "quiet/only-departed.txt", Descriptor(Departed, null));

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        CollectionAssert.AreEqual(
            new[]
            {
                Windows(AccountNameKind.WindowsMachineAccount, Ana, "ana"),
                Windows(AccountNameKind.WindowsDomainAccount, Longest, @"CORP\" + new string('\u00e9', 253) + "x"),
            },
            (await TreeAtAsync(published.RootTreeObjectId, string.Empty)).AccountNames?.ToArray(),
            "a name of 512 UTF-8 bytes is kept; one of 513, an empty one and one with half a surrogate pair are not");
        Assert.IsNull(
            (await TreeAtAsync(published.RootTreeObjectId, "quiet")).AccountNames,
            "a folder whose only SID has no name names nobody");
        Assert.AreEqual(1, source.SidsAsked.Count(asked => asked == Hex(Departed)), "a SID with no name is asked about once too");
    }

    [TestMethod]
    public async Task AFolderWhoseDescriptorsNameOnlyBuiltInSids_OrDoNotRead_HasNoKeySix_AndAsksNoName()
    {
        var source = WindowsNamingSource();
        GiveDescriptor(source, "system.txt", Descriptor(Administrators, LocalSystem, Allow(Everyone), Allow("S-1-15-2-1")));
        var unreadable = Descriptor(Ana, NoneGroup, Allow(Dana));
        unreadable[(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(unreadable.AsSpan(16)) + 8] = 0x03;
        GiveDescriptor(source, "unreadable.txt", unreadable);

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        Assert.IsNull((await TreeAtAsync(published.RootTreeObjectId, string.Empty)).AccountNames);
        Assert.IsEmpty(source.SidsAsked);
    }

    [TestMethod]
    public async Task AtFormatTen_NoTreeNamesADescriptorsSids_AndNoSidIsAskedFor()
    {
        var source = WindowsNamingSource();
        GiveDescriptor(source, "top.txt", Descriptor(Ana, NoneGroup, Allow(Dana)));
        source.Folders["docs"] = new EntryMetadata
        {
            ModifiedAt = 1_721_000_000_000,
            WindowsSecurityDescriptor = Descriptor(Eve, DomainUsers),
        };
        GiveDescriptor(source, "docs/report.txt", Descriptor(Ana, NoneGroup));

        var published = await PublishAsync(source, FormatVersions.PaddedRecords);

        var trees = await EveryTreeAsync(published.RootTreeObjectId);
        Assert.HasCount(2, trees);
        Assert.IsTrue(trees.All(tree => tree.AccountNames is null), "a reader of format 10 refuses key 6");
        Assert.IsEmpty(source.SidsAsked);
    }

    [TestMethod]
    public async Task AChainsManifests_EachNameTheirOwnEntriesSids_AndTheHeadTheFoldersOwnToo()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var source = WindowsNamingSource();
        for (var i = 0u; i < 12; i++)
        {
            var owner = $"S-1-5-21-1-2-3-{3000 + i}";
            NameSid(source, owner, AccountNameKind.WindowsMachineAccount, $"user-{i:D2}");
            GiveDescriptor(source, $"wide/f-{i:D2}.txt", Descriptor(owner, NoneGroup));
        }

        source.Folders["wide"] = new EntryMetadata
        {
            ModifiedAt = 1_721_000_000_000,
            WindowsSecurityDescriptor = Descriptor(null, null, Allow(DomainUsers)),
        };

        var published = await PublishAsync(source, FormatVersions.AccountNames);

        var chain = await ChainAtAsync(published.RootTreeObjectId, "wide");
        Assert.IsGreaterThan(2, chain.Count, "a budget this small writes twelve entries as a chain");
        for (var at = 0; at < chain.Count; at++)
        {
            var own = chain[at].Entries
                .Select(entry => uint.Parse(Encoding.UTF8.GetString(entry.Name.Span)[2..4], System.Globalization.CultureInfo.InvariantCulture))
                .Select(i => Windows(AccountNameKind.WindowsMachineAccount, $"S-1-5-21-1-2-3-{3000 + i}", $"user-{i:D2}"))
                .Append(Windows(AccountNameKind.WindowsMachineGroup, NoneGroup, "None"));
            var expected = (at == 0 ? own.Append(Windows(AccountNameKind.WindowsDomainGroup, DomainUsers, @"CORP\Domain Users")) : own)
                .Order(AccountName.IdOrder).ToArray();
            CollectionAssert.AreEqual(expected, chain[at].AccountNames?.ToArray(), $"manifest {at} of the chain");
        }

        Assert.HasCount(14, TreeChain.AccountNamesOf(chain));
    }

    [TestMethod]
    public async Task ASecondBackupOfUnchangedFilesWithDescriptors_TakesEveryVersionFromTheFirst_AndItsTreeStillNamesTheSids()
    {
        var source = WindowsNamingSource();
        GiveDescriptor(source, "a.txt", Descriptor(Ana, NoneGroup, Allow(Dana)));
        GiveDescriptor(source, "b.txt", Descriptor(Eve, DomainUsers));
        using var catalogue = OpenCatalogue();

        var first = await PublishAsync(source, FormatVersions.AccountNames, First, catalogue);
        var opened = source.OpenCount;
        var second = await PublishAsync(source, FormatVersions.AccountNames, Second, catalogue, prior: First);

        Assert.AreEqual(2, second.FileCount);
        Assert.AreEqual(second.FileCount, second.FilesReused, "a folder's names are not in a file's metadata");
        Assert.AreEqual(opened, source.OpenCount, "no file was read again");
        Assert.AreEqual(first.RootTreeObjectId, second.RootTreeObjectId);
        Assert.HasCount(5, (await TreeAtAsync(second.RootTreeObjectId, string.Empty)).AccountNames!);
    }
}
