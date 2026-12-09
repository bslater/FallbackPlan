using System.Runtime.Versioning;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Recovery;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The recovery tool gives back a Linux ACL that names accounts by number
/// translated by the names its folder's tree gives those numbers, where each
/// is an account or group of its own on the machine it runs on, its entries
/// in the order Linux keeps them (FR-RST-004;
/// [ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// Amendment 5). The tool has no installation and claims to have captured
/// nothing (ADR-0150 §1), so every such ACL is judged so. It reads an
/// entry's names from the manifest of its folder's chain that holds it, as
/// it walks, and a folder's own from the chain's head. Where a name does not
/// resolve here, or the folder gives a number none, or the tree names nobody,
/// as one written before format 11 does, the ACL is held back as before: the
/// file's group is given no more than the ACL gave it (ADR-0087 §6), and the
/// report counts and names both attributes not applied, in the receipt's
/// words (ADR-0150 Amendment 1).
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class RecoveryAclTranslationTests : IDisposable
{
    private const ulong Modified = 1_722_000_000_000;

    /// <summary>A uid no account is given on any machine the suite runs on, granted reading and writing.</summary>
    private const uint Writer = 54_321;

    /// <summary>A uid no account is given, granted reading.</summary>
    private const uint Reader = 54_323;

    /// <summary>A gid no group is given, granted reading and writing.</summary>
    private const uint WritingGroup = 54_322;

    /// <summary>A gid no group is given, granted reading.</summary>
    private const uint ReadingGroup = 54_324;

    /// <summary><c>rw-rw----</c>: what a file whose ACL masks its group to reading and writing shows.</summary>
    private const int RwRwNone = 0x1B0;

    /// <summary><c>rw-r-----</c>: what that file shows once its group is given only what the ACL gave it.</summary>
    private const int RwRNone = 0x1A0;

    private const string PassphraseText = "recovery-acl-translation-passphrase!!";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-recovery-acl", Guid.NewGuid().ToString("n"));

    public RecoveryAclTranslationTests() => Directory.CreateDirectory(_root);

    /// <summary>
    /// user::rw-, user:54321:rw-, user:54323:r--, group::r--, group:54322:rw-,
    /// group:54324:r--, mask::rw-, other::---, its named entries' numbers
    /// those given, each entry in the place the numbers' order gives it.
    /// </summary>
    private static byte[] Granting(uint writer = Writer, uint reader = Reader, uint writingGroup = WritingGroup, uint readingGroup = ReadingGroup) =>
        Xattr.Acl(
        [
            (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
            .. new[] { (Xattr.AclUser, (ushort)6, writer), (Xattr.AclUser, (ushort)4, reader) }.OrderBy(entry => entry.Item3),
            (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
            .. new[] { (Xattr.AclGroup, (ushort)6, writingGroup), (Xattr.AclGroup, (ushort)4, readingGroup) }.OrderBy(entry => entry.Item3),
            (Xattr.AclMask, 6, Xattr.AclUndefinedId),
            (Xattr.AclOther, 0, Xattr.AclUndefinedId),
        ]);

    /// <summary>A folder's ACL granting account 54321 everything and group 54322 reading and entering.</summary>
    private static byte[] Inherited(uint uid = Writer, uint gid = WritingGroup) => Xattr.Acl(
        (Xattr.AclUserObject, 7, Xattr.AclUndefinedId),
        (Xattr.AclUser, 7, uid),
        (Xattr.AclGroupObject, 5, Xattr.AclUndefinedId),
        (Xattr.AclGroup, 5, gid),
        (Xattr.AclMask, 7, Xattr.AclUndefinedId),
        (Xattr.AclOther, 0, Xattr.AclUndefinedId));

    /// <summary>
    /// Two accounts and two groups this machine has by name, each pair in
    /// the order of its numbers here.
    /// </summary>
    private static ((string Name, uint Id) Low, (string Name, uint Id) High, (string Name, uint Id) LowGroup, (string Name, uint Id) HighGroup) Here()
    {
        var users = PosixAccount.NamedUsers();
        var groups = PosixAccount.NamedGroups();
        if (users.Count < 2 || groups.Count < 2)
        {
            Assert.Inconclusive("This machine names fewer than two accounts or two groups to translate by.");
        }

        return (users[0], users[1], groups[0], groups[1]);
    }

    /// <summary>
    /// A source whose machine named the writer as this machine's higher
    /// account and the reader as its lower, and the groups likewise, so that
    /// translating reverses each pair's order.
    /// </summary>
    private static FakeFileSystemSource Naming(string? writer, string? reader, string? writingGroup, string? readingGroup)
    {
        var source = new FakeFileSystemSource();
        foreach (var (kind, number, name) in new[]
        {
            (AccountNameKind.LinuxAccount, Writer, writer),
            (AccountNameKind.LinuxAccount, Reader, reader),
            (AccountNameKind.LinuxGroup, WritingGroup, writingGroup),
            (AccountNameKind.LinuxGroup, ReadingGroup, readingGroup),
        })
        {
            if (name is not null)
            {
                source.AccountNames[(kind, number)] = name;
            }
        }

        return source;
    }

    private static ExtendedAttributeEntry AccessAcl(byte[] acl) => new("system.posix_acl_access"u8.ToArray(), acl);

    private static ExtendedAttributeEntry DefaultAcl(byte[] acl) => new("system.posix_acl_default"u8.ToArray(), acl);

    private static void GiveAcl(FakeFileSystemSource source, string path, byte[] acl) =>
        source.AddFile(path, Encoding.UTF8.GetBytes(path)).Metadata = new EntryMetadata
        {
            ModifiedAt = Modified, PosixMode = RwRwNone, ExtendedAttributes = [AccessAcl(acl)],
        };

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RecoveryRestore_AFilesAcl_ComesBackTranslatedByItsFoldersNames_InTheOrderLinuxKeeps()
    {
        var here = Here();
        var source = Naming(here.High.Name, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name);
        GiveAcl(source, "docs/shared.bin", Granting());
        GiveAcl(source, "top.bin", Granting());
        var output = OutputUsableForAcls("translated");

        var report = await RestoreAsync(source, FormatVersions.AccountNames, output);

        var translated = Granting(here.High.Id, here.Low.Id, here.HighGroup.Id, here.LowGroup.Id);
        foreach (var path in new[] { "docs/shared.bin", "top.bin" })
        {
            var landed = Path.Combine(output, path);
            CollectionAssert.AreEqual(translated, Xattr.Get(landed, "system.posix_acl_access"), path);
            Assert.AreEqual((UnixFileMode)RwRwNone, File.GetUnixFileMode(landed), path);
        }

        Assert.AreEqual(2, report.Restored);
        Assert.IsNull(report.DescribeNotApplied());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RecoveryRestore_AnAclNamingAnAccountThisMachineDoesNotHave_OrANumberItsFolderDoesNotName_IsHeldBack_AndNamedNotApplied()
    {
        var here = Here();
        var stranger = "no-such-account-" + Guid.NewGuid().ToString("n")[..12];

        // 54325 is a number the capturing machine did not name.
        var source = Naming(stranger, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name);
        GiveAcl(source, "docs/stranger.bin", Granting());
        GiveAcl(source, "docs/unnamed.bin", Granting(writer: 54_325));
        var output = OutputUsableForAcls("held");

        var report = await RestoreAsync(source, FormatVersions.AccountNames, output);

        foreach (var path in new[] { "docs/stranger.bin", "docs/unnamed.bin" })
        {
            var landed = Path.Combine(output, path);
            Assert.IsNull(Xattr.Get(landed, "system.posix_acl_access"), path);
            Assert.AreEqual((UnixFileMode)RwRNone, File.GetUnixFileMode(landed), "the group keeps no more than the ACL gave it");
        }

        CollectionAssert.AreEqual(new[] { "docs/stranger.bin", "docs/unnamed.bin" }, report.NotAppliedTo["extended_attributes"].ToArray());
        CollectionAssert.AreEqual(new[] { "docs/stranger.bin", "docs/unnamed.bin" }, report.NotAppliedTo["posix_mode"].ToArray());
        Assert.AreEqual("metadata not applied: posix_mode to 2 item(s), extended_attributes to 2 item(s)", report.DescribeNotApplied());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RecoveryRestore_AFolderWhoseTreeNamesNobody_HoldsItsFilesAclsBack_AsBefore()
    {
        // Format 10 names nobody, however the capturing machine named them.
        var here = Here();
        var source = Naming(here.High.Name, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name);
        GiveAcl(source, "docs/shared.bin", Granting());
        var output = OutputUsableForAcls("before");

        var report = await RestoreAsync(source, FormatVersions.PaddedRecords, output);

        Assert.IsNull(Xattr.Get(Path.Combine(output, "docs", "shared.bin"), "system.posix_acl_access"));
        CollectionAssert.AreEqual(new[] { "docs/shared.bin" }, report.NotAppliedTo["extended_attributes"].ToArray());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RecoveryRestore_AFoldersOwnAcls_AreTranslatedByItsOwnTreesNames()
    {
        // Nothing in docs names anyone: its own default and access ACLs are
        // named in its own head alone.
        var here = Here();
        var source = Naming(here.High.Name, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name);
        source.AddFile("docs/plain.bin", [1]).Metadata = new EntryMetadata { ModifiedAt = Modified };
        source.Folders["docs"] = new EntryMetadata
        {
            ModifiedAt = Modified,
            PosixMode = 0x1F8,
            ExtendedAttributes = [AccessAcl(Inherited()), DefaultAcl(Inherited())],
        };
        var output = OutputUsableForAcls("folder");

        var report = await RestoreAsync(source, FormatVersions.AccountNames, output);

        var translated = Inherited(here.High.Id, here.HighGroup.Id);
        CollectionAssert.AreEqual(translated, Xattr.Get(Path.Combine(output, "docs"), "system.posix_acl_default"));
        CollectionAssert.AreEqual(translated, Xattr.Get(Path.Combine(output, "docs"), "system.posix_acl_access"));
        Assert.IsNull(report.DescribeNotApplied());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RecoveryRestore_AnEntryOfAFolderWrittenAsAChain_IsTranslatedByTheNamesOfTheManifestThatHoldsIt()
    {
        // Thirty files, each naming a writer of its own, which the capturing
        // machine called this machine's higher account: a file in a
        // continuation is named only there.
        PublicationOrchestrator.TreeShardBudget = 200;
        var here = Here();
        var source = Naming(here.High.Name, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name);
        for (var i = 0u; i < 30; i++)
        {
            source.AccountNames[(AccountNameKind.LinuxAccount, 3000 + i)] = here.High.Name;
            GiveAcl(source, $"wide/f-{i:D2}.bin", Granting(writer: 3000 + i));
        }

        var output = OutputUsableForAcls("chain");

        var report = await RestoreAsync(source, FormatVersions.AccountNames, output, AssertWrittenAsAChain);

        var translated = Granting(here.High.Id, here.Low.Id, here.HighGroup.Id, here.LowGroup.Id);
        for (var i = 0; i < 30; i++)
        {
            var path = $"wide/f-{i:D2}.bin";
            CollectionAssert.AreEqual(translated, Xattr.Get(Path.Combine(output, path), "system.posix_acl_access"), path);
        }

        Assert.AreEqual(30, report.Restored);
        Assert.IsNull(report.DescribeNotApplied());
    }

    /// <summary>Holds a backup to having written the folder <c>wide</c> as a chain whose head names none of its continuation's writers.</summary>
    private static async Task AssertWrittenAsAChain(Func<ObjectId, Task<TreeManifest>> tree, ObjectId root)
    {
        var wide = (await tree(root)).Entries.Single(entry => Encoding.UTF8.GetString(entry.Name.Span) == "wide");
        var head = await tree(wide.ObjectId);
        Assert.IsNotNull(head.Continuation, "a budget this small writes thirty entries as a chain");
        var continuation = await tree(head.Continuation.Value);
        List<AccountName> named = [.. continuation.AccountNames?.Where(name => name.Kind == AccountNameKind.LinuxAccount && name.Number is >= 3000 and < 3030) ?? []];
        Assert.IsNotEmpty(named, "a continuation names its own entries' writers");
        Assert.IsTrue(
            named.All(name => head.AccountNames?.Any(headName => headName.Number == name.Number) != true),
            "the head names none of its continuation's writers, so they are named only there");
    }

    /// <summary>
    /// Backs <paramref name="source"/> up at <paramref name="formatVersion"/>
    /// into a repository made from the passphrase, then restores its one
    /// snapshot into <paramref name="output"/> with the recovery session alone.
    /// </summary>
    private async Task<RecoveryRestoreReport> RestoreAsync(
        FakeFileSystemSource source, ushort formatVersion, string output, Func<Func<ObjectId, Task<TreeManifest>>, ObjectId, Task>? written = null)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "repo-" + Guid.NewGuid().ToString("n")));
        using (var passphrase = Passphrase.Create(PassphraseText))
        {
            var (repository, authority) = await RepositoryLifecycle.CreateFromPassphraseAsync(
                store, passphrase, RepositoryCreationSettings.Default with { FormatVersion = formatVersion },
                createdAtUnixMilliseconds: 1_722_600_000_000, CancellationToken.None);
            using var _repository = repository;
            using var _authority = authority;

            var spool = Directory.CreateDirectory(Path.Combine(_root, "spool-" + Guid.NewGuid().ToString("n"))).FullName;
            var published = await new PublicationOrchestrator(
                    CapturePolicy.Default with { SegmentSize = SegmentSize.Create(64 * 1024) },
                    repository.RepositoryId,
                    WriterId.FromBytes(Enumerable.Repeat((byte)0xA0, 16).ToArray()),
                    repository.CurrentDataGeneration,
                    repository.Keys,
                    repository.Credential,
                    store,
                    new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                    spool,
                    formatVersion)
                .PublishAsync(
                    new SnapshotJob
                    {
                        Source = source,
                        Roots = [new ScanRoot("/")],
                        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                        SnapshotId = Enumerable.Repeat((byte)0x77, 16).ToArray(),
                        NowUnixMilliseconds = 1_722_600_000_001,
                        DeclaredMaxDurationMs = 3_600_000,
                        ExpiryGeneration = 5,
                        ClientVersion = "recovery-acl-translation/1.0",
                    },
                    CancellationToken.None);

            if (written is not null)
            {
                using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store, authority);
                await reader.LoadBlobsAsync(CancellationToken.None);
                await written(
                    async id =>
                    {
                        var read = await reader.ReadSegmentAsync(id, CancellationToken.None);
                        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
                        return TreeManifestCodec.Decode(read.Plaintext!);
                    },
                    published.RootTreeObjectId);
            }
        }

        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(open, store, CancellationToken.None);
        await session.LoadBlobsAsync(CancellationToken.None);
        var snapshot = Assert.ContainsSingle(await session.ListSnapshotsAsync(CancellationToken.None));
        return await session.RestoreTreeAsync(snapshot.Manifest.RootTree, output, CancellationToken.None);
    }

    /// <summary>A folder to restore into, on a volume that keeps a POSIX ACL naming an account and a group this machine has.</summary>
    private string OutputUsableForAcls(string name)
    {
        var output = Path.Combine(_root, $"restored-{name}");
        var probe = Path.Combine(_root, $"probe-{name}");
        File.WriteAllBytes(probe, []);
        var here = Here();
        if (!ExtendedAttributes.TrySet(probe, "system.posix_acl_access", Granting(here.High.Id, here.Low.Id, here.HighGroup.Id, here.LowGroup.Id)))
        {
            Assert.Inconclusive("This volume keeps no POSIX ACL naming an account.");
        }

        return output;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
