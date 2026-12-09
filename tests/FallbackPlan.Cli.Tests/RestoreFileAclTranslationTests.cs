using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using FallbackPlan.Cli;
using FallbackPlan.Domain;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// <c>restore-file</c>, given a snapshot another installation captured,
/// gives back a Linux ACL that names accounts by number translated by the
/// names the tree it found the file in gives those numbers, where each is an
/// account or group of its own here, its entries in the order Linux keeps
/// them, and says nothing of it (FR-RST-004;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// Amendment 5). Where a name does not resolve here, or the tree gives a
/// number none, it holds the ACL back and its line names it with why, in
/// the receipt's words. A tree that names nobody, as one written at format
/// 10 does, holds it back as before, and so does a manifest named alone,
/// which names no folder. Where this installation captured the snapshot, the
/// ACL is written as captured (ADR-0154).
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class RestoreFileAclTranslationTests : IDisposable
{
    /// <summary>A uid no account is given on any machine the suite runs on, granted reading and writing.</summary>
    private const uint Writer = 54_321;

    /// <summary>A uid no account is given, granted reading.</summary>
    private const uint Reader = 54_323;

    /// <summary>A gid no group is given, granted reading and writing.</summary>
    private const uint WritingGroup = 54_322;

    /// <summary>A gid no group is given, granted reading.</summary>
    private const uint ReadingGroup = 54_324;

    /// <summary>What a restore says of an ACL naming accounts by number where it has no names for them, as before format 11.</summary>
    private const string Today = "names accounts by number, and this installation did not capture the snapshot";

    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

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

    /// <summary>Two accounts and two groups this machine has by name, each pair in the order of its numbers here.</summary>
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
    /// What the machine that backed up called the writer, the reader and the
    /// two groups: by default this machine's higher account and its lower,
    /// and its groups likewise, so that translating reverses each pair's
    /// order. A null is a number it did not name.
    /// </summary>
    private static Dictionary<(AccountNameKind Kind, uint Number), string> Names(
        string? writer, string? reader, string? writingGroup, string? readingGroup)
    {
        var names = new Dictionary<(AccountNameKind Kind, uint Number), string>();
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
                names[(kind, number)] = name;
            }
        }

        return names;
    }

    private static Dictionary<(AccountNameKind Kind, uint Number), string> AsThisMachineWouldOtherwise()
    {
        var here = Here();
        return Names(here.High.Name, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux keeps a POSIX ACL as an extended attribute")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RestoreFile_ASnapshotAnotherInstallationCaptured_TranslatesItsAclByItsFoldersNames_InTheOrderLinuxKeeps()
    {
        var here = Here();
        var snapshot = await BackUpAsync(AsThisMachineWouldOtherwise());
        var destination = Path.Combine(_cli.WorkPath, "translated.txt");

        var restore = await _cli.RunAsAnotherInstallationAsync("restore-file", "--snapshot", snapshot, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        CollectionAssert.AreEqual(
            Granting(here.High.Id, here.Low.Id, here.HighGroup.Id, here.LowGroup.Id),
            Xattr.Get(destination, "system.posix_acl_access"),
            restore.All);
        Assert.DoesNotContain("extended_attributes", restore.All, StringComparison.Ordinal);
        Assert.DoesNotContain("posix_mode", restore.All, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux keeps a POSIX ACL as an extended attribute")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RestoreFile_AnAclNamingAnAccountThisMachineDoesNotHave_IsHeldBack_AndItsLineSaysWhich()
    {
        var here = Here();
        var stranger = "no-such-account-" + Guid.NewGuid().ToString("n")[..12];
        var snapshot = await BackUpAsync(Names(stranger, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name));
        var destination = Path.Combine(_cli.WorkPath, "stranger.txt");

        var restore = await _cli.RunAsAnotherInstallationAsync("restore-file", "--snapshot", snapshot, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        Assert.IsNull(Xattr.Get(destination, "system.posix_acl_access"), restore.All);
        Assert.Contains(
            $"extended attribute(s) not applied: system.posix_acl_access (names account {stranger}, which this machine does not have)",
            restore.All,
            StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux keeps a POSIX ACL as an extended attribute")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RestoreFile_AnAclNamingANumberItsFolderDoesNotName_IsHeldBack_AndItsLineSaysWhich()
    {
        var here = Here();
        var snapshot = await BackUpAsync(Names(writer: null, here.Low.Name, here.HighGroup.Name, here.LowGroup.Name));
        var destination = Path.Combine(_cli.WorkPath, "unnamed.txt");

        var restore = await _cli.RunAsAnotherInstallationAsync("restore-file", "--snapshot", snapshot, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        Assert.IsNull(Xattr.Get(destination, "system.posix_acl_access"), restore.All);
        Assert.Contains(
            "system.posix_acl_access (names account 54321 by number, which its folder does not name)", restore.All, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux keeps a POSIX ACL as an extended attribute")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RestoreFile_ASnapshotWrittenAtFormatTen_NamesNobody_AndHoldsTheAclBackAsBefore()
    {
        var snapshot = await BackUpAsync(AsThisMachineWouldOtherwise(), formatVersion: FormatVersions.PaddedRecords);
        var destination = Path.Combine(_cli.WorkPath, "format-ten.txt");

        var restore = await _cli.RunAsAnotherInstallationAsync("restore-file", "--snapshot", snapshot, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        Assert.IsNull(Xattr.Get(destination, "system.posix_acl_access"), restore.All);
        Assert.Contains($"system.posix_acl_access ({Today})", restore.All, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux keeps a POSIX ACL as an extended attribute")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RestoreFile_AManifestNamedAlone_NamesNoFolder_AndHoldsTheAclBackAsBefore()
    {
        await BackUpAsync(AsThisMachineWouldOtherwise());
        var destination = Path.Combine(_cli.WorkPath, "by-manifest.txt");

        var restore = await _cli.RunAsAnotherInstallationAsync(
            "restore-file", "--manifest", await _cli.OnlyFileVersionAsync(), "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        Assert.IsNull(Xattr.Get(destination, "system.posix_acl_access"), restore.All);
        Assert.Contains($"system.posix_acl_access ({Today})", restore.All, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux keeps a POSIX ACL as an extended attribute")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task RestoreFile_ASnapshotThisInstallationCaptured_WritesItsAclAsCaptured_HoweverItsFolderNamesItsAccounts()
    {
        var snapshot = await BackUpAsync(AsThisMachineWouldOtherwise());
        var destination = Path.Combine(_cli.WorkPath, "here.txt");

        var restore = await _cli.RunAsync("restore-file", "--snapshot", snapshot, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        CollectionAssert.AreEqual(Granting(), Xattr.Get(destination, "system.posix_acl_access"), restore.All);
        Assert.DoesNotContain("extended_attributes", restore.All, StringComparison.Ordinal);
        Assert.DoesNotContain("posix_mode", restore.All, StringComparison.Ordinal);
    }

    /// <summary>
    /// Backs up one file carrying <see cref="Granting"/> from this
    /// installation, at <paramref name="formatVersion"/>, its walk naming the
    /// ACL's numbers as <paramref name="names"/> says, and answers the
    /// snapshot's id.
    /// </summary>
    private async Task<string> BackUpAsync(
        Dictionary<(AccountNameKind Kind, uint Number), string> names, ushort formatVersion = FormatVersions.AccountNames)
    {
        var created = await _cli.RunWithoutStateAsync(
            "init", "--acknowledge-loss", "--format-version", formatVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual(0, created.ExitCode, created.All);
        var source = _cli.WriteFile("acl/a.txt", "restore-file acl translation");
        Xattr.Set(source, "system.posix_acl_access", Granting());

        DirectGateway.SourceInFlow = inner => new NamingSource(inner, names);
        var backup = await _cli.RunAsync("backup", Path.GetDirectoryName(source)!);
        Assert.AreEqual(0, backup.ExitCode, backup.All);
        var snapshots = await _cli.RunAsync("snapshots");
        var snapshot = Regex.Match(snapshots.Output, @"\b[0-9a-f]{32}\b");
        Assert.IsTrue(snapshot.Success, snapshots.All);
        return snapshot.Value;
    }
}
