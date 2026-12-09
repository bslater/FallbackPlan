using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A backup of a real Linux folder at format 11, through the source every
/// backup captures with, names in each folder's tree the accounts and groups
/// its entries' POSIX ACLs name by number, by the names <c>getpwuid</c> and
/// <c>getgrgid</c> give them (FR-MAN-003;
/// [ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §2): a file's access ACL in its folder's tree, and a folder's default ACL
/// in its own. At format 10 the same folder's trees name nobody. On Windows
/// a file's security descriptor names the account running the case, which
/// its folder's tree names as Windows names it, an account of this machine by
/// its name alone and a domain's as <c>DOMAIN\name</c>, and names no SID
/// that is not <c>S-1-5-21-…</c> (ADR-0234 Amendment 6).
/// </summary>
/// <remarks>Does not establish FR-RST-003: nothing here restores an ACL.</remarks>
[TestClass]
public sealed class LocalTreeAccountNamesCaptureTests : ArchiveTestHarness
{
    private readonly string _sourceRoot =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-tree-account-names-tests", Guid.NewGuid().ToString("n"))).FullName;

    private static byte[] Acl(params (ushort Tag, uint Id)[] named) => Xattr.Acl(
        [
            (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
            .. named.Where(entry => entry.Tag == Xattr.AclUser).Select(entry => (entry.Tag, (ushort)4, entry.Id)),
            (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
            .. named.Where(entry => entry.Tag == Xattr.AclGroup).Select(entry => (entry.Tag, (ushort)4, entry.Id)),
            (Xattr.AclMask, 6, Xattr.AclUndefinedId),
            (Xattr.AclOther, 0, Xattr.AclUndefinedId),
        ]);

    /// <summary>
    /// shared.txt's access ACL grants this process's account and group 0, and
    /// the empty folder team's default ACL grants group 0.
    /// </summary>
    private uint GiveAcls()
    {
        var uid = PosixAccount.UserId;
        var shared = Path.Combine(_sourceRoot, "shared.txt");
        File.WriteAllText(shared, "kept with its access list");
        var team = Directory.CreateDirectory(Path.Combine(_sourceRoot, "team")).FullName;
        try
        {
            Xattr.Set(shared, "system.posix_acl_access", Acl((Xattr.AclUser, uid), (Xattr.AclGroup, 0)));
            Xattr.Set(team, "system.posix_acl_default", Acl((Xattr.AclGroup, 0)));
        }
        catch (IOException refused)
        {
            Assert.Inconclusive($"This filesystem keeps no POSIX ACL: {refused.Message}");
        }

        return uid;
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task OnLinux_AtFormatEleven_EachTreeNamesItsAclsAccounts_AsGetpwuidAndGetgrgidNameThem()
    {
        var uid = GiveAcls();
        var user = PosixAccount.UserName(uid);
        var group = PosixAccount.GroupName(0);
        Assert.IsNotNull(user, "the premise: this process's account has a name");
        Assert.IsNotNull(group, "the premise: group 0 has a name");

        var published = await PublishAsync(FormatVersions.AccountNames);

        var root = await TreeAsync(published.RootTreeObjectId);
        CollectionAssert.AreEqual(
            new[] { AccountName.Posix(AccountNameKind.LinuxAccount, uid, user), AccountName.Posix(AccountNameKind.LinuxGroup, 0, group) },
            root.AccountNames?.ToArray(),
            "the root names its file's ACL's account and group, and nothing of team's");

        var team = await TreeAsync(FolderEntry(root, "team"));
        CollectionAssert.AreEqual(
            new[] { AccountName.Posix(AccountNameKind.LinuxGroup, 0, group) }, team.AccountNames?.ToArray());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task OnLinux_AtFormatTen_NoTreeNamesAnyone()
    {
        GiveAcls();

        var published = await PublishAsync(FormatVersions.PaddedRecords);

        var root = await TreeAsync(published.RootTreeObjectId);
        Assert.IsNull(root.AccountNames);
        Assert.IsNull((await TreeAsync(FolderEntry(root, "team"))).AccountNames);
    }

    /// <summary>
    /// shared.txt, whose DACL grants the account running the case reading
    /// besides what its folder gives.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private AccountName GiveDescriptor()
    {
        var account = WindowsAccount.Current();
        if (account is null)
        {
            Assert.Inconclusive("This case runs as an account of no machine or domain, as LocalSystem is.");
        }

        var shared = new FileInfo(Path.Combine(_sourceRoot, "shared.txt"));
        File.WriteAllText(shared.FullName, "kept with its descriptor");
        var security = shared.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(account.Sid.ToArray(), 0), FileSystemRights.Read, AccessControlType.Allow));
        shared.SetAccessControl(security);
        return account;
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows keeps a security descriptor")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public async Task OnWindows_AtFormatEleven_ATreeNamesTheAccountItsFilesDescriptorGrants_AsWindowsNamesIt()
    {
        var account = GiveDescriptor();

        var published = await PublishAsync(FormatVersions.AccountNames);

        var names = (await TreeAsync(published.RootTreeObjectId)).AccountNames;
        Assert.IsNotNull(names, "a descriptor that grants an account of a machine or a domain is named");
        CollectionAssert.Contains(names.ToArray(), account);
        Assert.IsTrue(
            names.All(name => !name.IsLinux && AccountName.IsNameableSid(name.Sid.Span)),
            "only SIDs of the form S-1-5-21 are named");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows keeps a security descriptor")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public async Task OnWindows_AtFormatTen_NoTreeNamesAnyone()
    {
        GiveDescriptor();

        var published = await PublishAsync(FormatVersions.PaddedRecords);

        Assert.IsNull((await TreeAsync(published.RootTreeObjectId)).AccountNames);
    }

    private static ObjectId FolderEntry(TreeManifest tree, string name)
    {
        var entry = tree.Entries.Single(candidate => Encoding.UTF8.GetString(candidate.Name.Span) == name);
        Assert.AreEqual(EntryKind.DirectoryPlaceholder, entry.EntryKind);
        return entry.ObjectId;
    }

    private async Task<PublishedTreeSnapshot> PublishAsync(ushort formatVersion)
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        return await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
                SpoolDirectory, formatVersion)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = new LocalFileSystemSource(),
                    Roots = [new ScanRoot(_sourceRoot)],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat((byte)0x44, 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "tree-account-names-tests/1.0",
                },
                CancellationToken.None);
    }

    private async Task<TreeManifest> TreeAsync(ObjectId treeId)
    {
        using var keys = CreateKeys();
        using var reader = new RepositoryReader(Repo, keys, CreateStore(), Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        var read = await reader.ReadSegmentAsync(treeId, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        var tree = TreeManifestCodec.Decode(read.Plaintext!);
        Assert.IsNull(tree.Continuation, "a folder this small is one tree");
        return tree;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && Directory.Exists(_sourceRoot))
        {
            try
            {
                Directory.Delete(_sourceRoot, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A stale temp directory, never a failed assertion.
            }
        }

        base.Dispose(disposing);
    }
}
