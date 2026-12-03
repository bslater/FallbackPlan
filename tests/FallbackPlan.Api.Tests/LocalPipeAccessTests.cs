using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Api.Tests;

/// <summary>
/// Who a service's pipe admits on Windows, and which pipe a client takes for
/// the service (ADR-0222; FR-SVC-003). The pipe admits the service's own
/// account and the local administrators, and refuses a network logon
/// outright. A client takes a pipe for the service only when its owner is the
/// client itself, an administrator, the system, or a service's own account,
/// so a pipe a standard user created first is not mistaken for the service.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
[PlatformCondition(TestPlatforms.Windows, "a named pipe's access list is Windows'")]
public sealed class LocalPipeAccessTests
{
    private static SecurityIdentifier Administrators => new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private static SecurityIdentifier Network => new(WellKnownSidType.NetworkSid, null);

    /// <summary>A service's own account, <c>NT SERVICE\&lt;name&gt;</c>, whose identifiers sit under S-1-5-80.</summary>
    private static SecurityIdentifier ServiceAccount => new("S-1-5-80-3141592653-5897932384-6264338327-9502884197-1693993751");

    private static SecurityIdentifier Alice => new("S-1-5-21-1000000000-2000000000-3000000000-1001");

    private static SecurityIdentifier Mallory => new("S-1-5-21-1000000000-2000000000-3000000000-1002");

    [TestMethod]
    public void ThePipe_AdmitsTheServicesAccountAndTheAdministrators_AndRefusesTheNetwork()
    {
        var rules = LocalEndpoint.PipeSecurityFor(ServiceAccount)
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();

        Assert.IsTrue(
            rules.Any(rule => Is(rule, ServiceAccount, AccessControlType.Allow) && rule.PipeAccessRights.HasFlag(PipeAccessRights.FullControl)),
            "the service's own account holds the pipe");
        Assert.IsTrue(
            rules.Any(rule => Is(rule, Administrators, AccessControlType.Allow) && rule.PipeAccessRights.HasFlag(PipeAccessRights.ReadWrite)),
            "an administrator may connect");
        Assert.IsTrue(rules.Any(rule => Is(rule, Network, AccessControlType.Deny)), "no logon over the network may");
        Assert.HasCount(3, rules, "and nobody else is named");
    }

    [TestMethod]
    public void AClient_TakesForTheService_APipeOwnedByItselfAnAdministratorTheSystemOrAServicesOwnAccount()
    {
        Assert.IsTrue(LocalEndpoint.MayBeTheService(Alice, Alice, tokenOwner: null), "its own");
        Assert.IsTrue(LocalEndpoint.MayBeTheService(Administrators, Alice, tokenOwner: Administrators), "an elevated process's");
        Assert.IsTrue(LocalEndpoint.MayBeTheService(Administrators, Alice, tokenOwner: Alice), "an administrator's, whoever asks");
        Assert.IsTrue(LocalEndpoint.MayBeTheService(new(WellKnownSidType.LocalSystemSid, null), Alice, Alice), "the system's");
        Assert.IsTrue(LocalEndpoint.MayBeTheService(new(WellKnownSidType.LocalServiceSid, null), Alice, Alice), "LocalService's");
        Assert.IsTrue(LocalEndpoint.MayBeTheService(new(WellKnownSidType.NetworkServiceSid, null), Alice, Alice), "NetworkService's");
        Assert.IsTrue(LocalEndpoint.MayBeTheService(ServiceAccount, Alice, Alice), "a service's own account");
    }

    [TestMethod]
    public void AClient_DoesNotTakeForTheService_APipeAnotherStandardUserOrAGroupOfThemOwns()
    {
        Assert.IsFalse(LocalEndpoint.MayBeTheService(Mallory, Alice, Alice), "another user's");
        Assert.IsFalse(LocalEndpoint.MayBeTheService(new(WellKnownSidType.BuiltinUsersSid, null), Alice, Alice), "the users'");
        Assert.IsFalse(LocalEndpoint.MayBeTheService(new(WellKnownSidType.WorldSid, null), Alice, Alice), "everyone's");
        Assert.IsFalse(
            LocalEndpoint.MayBeTheService(new("S-1-5-80"), Alice, Alice),
            "the service authority alone names no service's account");
    }

    private static bool Is(PipeAccessRule rule, SecurityIdentifier who, AccessControlType type) =>
        rule.IdentityReference.Equals(who) && rule.AccessControlType == type;
}
