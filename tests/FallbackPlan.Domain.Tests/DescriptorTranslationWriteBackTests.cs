using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FallbackPlan.TestSupport;
using static FallbackPlan.TestSupport.SecurityDescriptors;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// The writer every way of restoring shares gives a file back its captured
/// Windows security descriptor translated by its folder's names, where the
/// descriptor names an account this machine does not know and every such
/// account's name is one of its sort here (FR-RST-004;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3, Amendment 7). A name of the capturing machine's own is looked up as
/// one of this machine's account domain, and a domain's by its
/// <c>DOMAIN\name</c>. Where a name is no account here the descriptor is
/// held back as before, and the receipt names the account by its name.
/// Whether a write would translate, and so whether a restore reads its
/// folder's names, is asked only where the target writes descriptors, and is
/// so only where one names an account the machine does not know.
/// </summary>
/// <remarks>
/// The lookups and the writes run on Windows alone; off Windows no name
/// resolves and nothing a restore writes is translated.
/// </remarks>
[TestClass]
public sealed class DescriptorTranslationWriteBackTests : IDisposable
{
    /// <summary>A SID no machine the suite runs on knows, which the capturing machine called by a name.</summary>
    private const string Gone = "S-1-5-21-1111-2222-3333-1001";

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-descriptor-translation-tests", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    public void AWrite_WouldTranslate_OnlyWhereTheTargetWritesDescriptors_AndOneNamesAnAccountTheMachineDoesNotKnow()
    {
        var strange = new EntryMetadata { WindowsSecurityDescriptor = Build(Gone, null, Acl(Ace(Allowed, 0, Gone))) };
        var audited = new EntryMetadata
        {
            WindowsSecurityDescriptor = Build("S-1-5-18", null, Acl(Ace(Allowed, 0, "S-1-5-18")), sacl: Acl(Ace(Audit, AuditSuccess, Gone))),
        };
        var known = new EntryMetadata { WindowsSecurityDescriptor = Build("S-1-5-18", null, Acl(Ace(Allowed, 0, "S-1-1-0"))) };
        var writes = new MetadataWriter(MetadataTarget.ForLocalPlatform() with
        {
            SupportsSecurityDescriptors = true,
            KnowsAccount = sid => sid != Gone,
        });

        Assert.AreEqual(OperatingSystem.IsWindows(), writes.NamesUnknownAccount(strange));
        Assert.AreEqual(OperatingSystem.IsWindows(), writes.NamesUnknownAccount(audited));
        Assert.IsFalse(writes.NamesUnknownAccount(known));
        Assert.IsFalse(writes.NamesUnknownAccount(new EntryMetadata()));
        Assert.IsFalse(writes.NamesUnknownAccount(new EntryMetadata { WindowsSecurityDescriptor = new byte[] { 1, 2, 3 } }));
        Assert.IsFalse(
            new MetadataWriter(MetadataTarget.ForLocalPlatform() with { SupportsSecurityDescriptors = false, KnowsAccount = sid => sid != Gone })
                .NamesUnknownAccount(strange),
            "a target that writes no descriptor translates none");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows names an account by a SID")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void OnWindows_TheAccountRunningTheTest_ResolvesByItsName_AsTheKindItsDomainPartSays_AndNotAsAGroup()
    {
        var current = WindowsAccount.Current();
        if (current is null)
        {
            Assert.Inconclusive("This test runs as an account of no machine or domain, as LocalSystem is.");
        }

        var sid = new SecurityIdentifier(current.Sid.ToArray(), 0).Value;
        var asGroup = current.Kind == AccountNameKind.WindowsMachineAccount ? AccountNameKind.WindowsMachineGroup : AccountNameKind.WindowsDomainGroup;
        var asTheOther = current.Kind == AccountNameKind.WindowsMachineAccount ? AccountNameKind.WindowsDomainAccount : AccountNameKind.WindowsMachineAccount;

        Assert.AreEqual(sid, WindowsAccounts.Resolve(current.Kind, current.Name));
        Assert.AreEqual(sid, MetadataTarget.ForLocalPlatform().ResolveAccount(current.Kind, current.Name));
        Assert.IsNull(WindowsAccounts.Resolve(asGroup, current.Name));
        Assert.IsNull(WindowsAccounts.Resolve(current.Kind, "no-such-account-" + Guid.NewGuid().ToString("n")[..12]));
        if (current.Kind == AccountNameKind.WindowsDomainAccount)
        {
            Assert.IsNull(WindowsAccounts.Resolve(asTheOther, current.Name), "a domain's DOMAIN\\name is no name of this machine's own");
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows names an account by a SID")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void OnWindows_AGroupOfThisMachine_ResolvesAsOne_AndNotAsAnAccount()
    {
        // Every workstation's account domain holds its group 513, "None"
        // where Windows speaks English, which its local accounts are in.
        var current = WindowsAccount.Current();
        if (current is not { Kind: AccountNameKind.WindowsMachineAccount })
        {
            Assert.Inconclusive("This test finds this machine's account domain by the account running it, which is no account of this machine.");
        }

        var domain = new SecurityIdentifier(current.Sid.ToArray(), 0).AccountDomainSid!;
        var none = new SecurityIdentifier($"{domain.Value}-513");
        string name;
        try
        {
            var account = ((NTAccount)none.Translate(typeof(NTAccount))).Value;
            name = account[(account.IndexOf('\\', StringComparison.Ordinal) + 1)..];
        }
        catch (IdentityNotMappedException)
        {
            Assert.Inconclusive("This machine's account domain holds no group 513.");
            return;
        }

        Assert.AreEqual(none.Value, WindowsAccounts.Resolve(AccountNameKind.WindowsMachineGroup, name));
        Assert.IsNull(WindowsAccounts.Resolve(AccountNameKind.WindowsMachineAccount, name));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows keeps a file's security descriptor")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void Write_OnWindows_ADescriptorNamingAnAccountThisMachineDoesNotKnow_ComesBackGrantingTheAccountItsNameHasHere()
    {
        // Captured on a machine since rebuilt: the file was owned by, and
        // granted only to, an account whose SID this machine does not know,
        // and its folder called that account by the name of the account
        // running this test.
        var current = Current();
        var file = Landed("translated.bin");

        var written = Writer().Write(file, Captured(), EntryKind.File, Names(current.Kind, current.Name));

        Assert.IsNull(written.Detail);
        Assert.IsTrue(written.Applied.HasFlag(CapturedMetadata.SecurityDescriptor));
        var security = new FileInfo(file).GetAccessControl();
        var me = new SecurityIdentifier(current.Sid.ToArray(), 0);
        Assert.IsTrue(security.AreAccessRulesProtected);
        Assert.AreEqual(me, security.GetOwner(typeof(SecurityIdentifier)));
        var rule = Assert.ContainsSingle(security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>());
        Assert.AreEqual(me, rule.IdentityReference);
        Assert.AreEqual(FileSystemRights.FullControl, rule.FileSystemRights);
        Assert.AreEqual(AccessControlType.Allow, rule.AccessControlType);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows keeps a file's security descriptor")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void Write_OnWindows_ADescriptorWhoseAccountsNameIsNoAccountHere_IsHeldBack_AndNamesIt()
    {
        var current = Current();
        var stranger = "no-such-account-" + Guid.NewGuid().ToString("n")[..12];
        var file = Landed("held.bin");
        var before = new FileInfo(file).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner);

        var written = Writer().Write(file, Captured(), EntryKind.File, Names(current.Kind, stranger));

        Assert.IsFalse(written.Applied.HasFlag(CapturedMetadata.SecurityDescriptor));
        Assert.AreEqual($"security descriptor not applied: it names account {stranger}, which this machine does not have", written.Detail);
        Assert.AreEqual(
            before, new FileInfo(file).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows keeps a file's security descriptor")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void Write_OnWindows_GivenNoNames_HoldsTheDescriptorBack_AsItAlwaysDid()
    {
        var written = Writer().Write(Landed("unnamed.bin"), Captured());

        Assert.IsFalse(written.Applied.HasFlag(CapturedMetadata.SecurityDescriptor));
        Assert.AreEqual($"security descriptor not applied: it names {Gone}, which this machine does not know", written.Detail);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    private static MetadataWriter Writer() => new(MetadataTarget.ForLocalPlatform() with { SupportsSecurityDescriptors = true });

    /// <summary>The account running the test, as a format-11 tree names it.</summary>
    [SupportedOSPlatform("windows")]
    private static AccountName Current()
    {
        var current = WindowsAccount.Current();
        if (current is null)
        {
            Assert.Inconclusive("This test runs as an account of no machine or domain, as LocalSystem is.");
        }

        return current;
    }

    /// <summary>A folder that names <see cref="Gone"/> as <paramref name="name"/>, of <paramref name="kind"/>.</summary>
    private static FolderAccountNames Names(AccountNameKind kind, string name) =>
        FolderAccountNames.Of([AccountName.Windows(kind, Sid(Gone), name)]);

    /// <summary>A protected descriptor owned by <see cref="Gone"/> and granting it alone everything.</summary>
    [SupportedOSPlatform("windows")]
    private static EntryMetadata Captured()
    {
        var security = new FileSecurity();
        security.SetOwner(new SecurityIdentifier(Gone));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(Gone), FileSystemRights.FullControl, AccessControlType.Allow));
        return new EntryMetadata { WindowsSecurityDescriptor = security.GetSecurityDescriptorBinaryForm() };
    }

    private string Landed(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "landed");
        return path;
    }
}
