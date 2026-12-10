using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FallbackPlan.TestSupport;
using Microsoft.Win32;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The registry's records (ADR-0072 Amendment 10; FR-SNP-017), held to the
/// records' contract on Windows, elevated, in a key of the test's own beneath
/// <c>HKEY_LOCAL_MACHINE\SOFTWARE</c>, deleted after.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
[MachineRecordsCondition]
public sealed class RegistryShadowCopyRecordsContractTests : ShadowCopyRecordsContract, IDisposable
{
    private readonly string _key = TestRecordKeys.New();

    private protected override IShadowCopyRecords Records => new RegistryShadowCopyRecords(_key);

    public void Dispose() => TestRecordKeys.Delete(_key);
}

/// <summary>
/// The registry's records, beyond the contract (ADR-0072 Amendment 10;
/// FR-SNP-017). A key the helper creates is the administrators', and only the
/// system's account and the administrators may change it; a store over the
/// same key reads what another wrote, as the next helper to start reads what
/// one that died recorded. A key another account may change is refused,
/// naming the account, and nothing in it is read, written or removed: one
/// beneath the machine's software that Users may set values in, elevated, and
/// one beneath the user's own hive, which an unelevated account may make
/// such, wherever the test runs on Windows.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class RegistryShadowCopyRecordsTests : IDisposable
{
    private const string Users = "S-1-5-32-545";
    private const string Planted = "fallbackplan-20261210T000000Z-0badf00d";

    private readonly List<string> _keys = [];

    public void Dispose()
    {
        foreach (var key in _keys)
        {
            TestRecordKeys.Delete(key);
        }
    }

    [TestMethod]
    [MachineRecordsCondition]
    public void AKeyItCreates_IsTheAdministrators_AndOnlyTheSystemAndTheAdministratorsMayChangeIt()
    {
        var key = Mine(TestRecordKeys.New());

        new RegistryShadowCopyRecords(key).Write(Planted, Guid.NewGuid());

        using var opened = TestRecordKeys.Open(key);
        var security = opened.GetAccessControl();
        Assert.AreEqual(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), security.GetOwner(typeof(SecurityIdentifier)));
        Assert.IsTrue(security.AreAccessRulesProtected, "it takes nothing from the key above it");
        CollectionAssert.AreEquivalent(
            new IdentityReference[]
            {
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            },
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<RegistryAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow)
                .Select(rule => rule.IdentityReference)
                .ToList());
    }

    [TestMethod]
    [MachineRecordsCondition]
    public void AStoreOverTheSameKey_ReadsWhatAnotherWrote()
    {
        var key = Mine(TestRecordKeys.New());
        var snapshot = Guid.NewGuid();

        new RegistryShadowCopyRecords(key).Write(Planted, snapshot);

        Assert.AreEqual(snapshot, new RegistryShadowCopyRecords(key).Read()[Planted]);
    }

    [TestMethod]
    [MachineRecordsCondition]
    public void AKeyBeneathTheMachinesSoftwareThatUsersMaySetValuesIn_IsRefused_NamingUsers_AndNothingInItIsUsed()
    {
        var key = Mine(TestRecordKeys.New());
        var planted = TestRecordKeys.MakeChangeableByUsers(key);

        AssertRefusedAndUnused(key, planted);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the registry is Windows's")]
    public void AKeyBeneathTheUsersOwnHiveThatUsersMaySetValuesIn_IsRefused_NamingUsers_AndNothingInItIsUsed()
    {
        var key = Mine(TestRecordKeys.NewForUser());
        var planted = TestRecordKeys.MakeChangeableByUsers(key);

        AssertRefusedAndUnused(key, planted);
    }

    private static void AssertRefusedAndUnused(string key, Guid planted)
    {
        var records = new RegistryShadowCopyRecords(key);

        foreach (var (call, use) in new (string, Action)[]
        {
            ("read", () => records.Read()),
            ("write", () => records.Write("fallbackplan-20261210T000001Z-0000aaaa", Guid.NewGuid())),
            ("remove", () => records.Remove(Planted)),
        })
        {
            var refused = Assert.ThrowsExactly<IOException>(use, call);
            Assert.Contains(key, refused.Message, StringComparison.Ordinal, call);
            Assert.Contains(Users, refused.Message, StringComparison.Ordinal, call);
        }

        using var opened = TestRecordKeys.Open(key);
        Assert.AreEqual(Planted, Assert.ContainsSingle(opened.GetValueNames()), "nothing was written or removed");
        Assert.AreEqual(planted.ToString("D"), opened.GetValue(Planted));
    }

    private string Mine(string key)
    {
        _keys.Add(key);
        return key;
    }
}

/// <summary>
/// Record keys of a test's own, so that helpers run at once never reap each
/// other's shadow copies: beneath <c>HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\Tests</c>,
/// or the user's own hive, each named by a new id.
/// </summary>
internal static class TestRecordKeys
{
    /// <summary>A key of the test's own beneath the machine's software, which only an elevated process may make.</summary>
    /// <returns>Its path, root and all.</returns>
    public static string New() => @"HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\Tests\" + Guid.NewGuid().ToString("N");

    /// <summary>A key of the test's own beneath the user's own hive, which any account may make.</summary>
    /// <returns>Its path, root and all.</returns>
    public static string NewForUser() => @"HKEY_CURRENT_USER\Software\FallbackPlan\SnapshotHelper\Tests\" + Guid.NewGuid().ToString("N");

    /// <summary>Opens a key to look at.</summary>
    /// <param name="key">Its path, root and all.</param>
    /// <returns>The key.</returns>
    [SupportedOSPlatform("windows")]
    public static RegistryKey Open(string key)
    {
        var (root, path) = ShadowCopyRecordKey.Split(key)!.Value;
        using var hive = Hive(root);
        var opened = hive.OpenSubKey(path, writable: false);
        Assert.IsNotNull(opened, $"{key} is not there");
        return opened;
    }

    /// <summary>What a key records, as the helper's own store reads it; none where the key is not there.</summary>
    /// <param name="key">Its path, root and all.</param>
    /// <returns>The records.</returns>
    [SupportedOSPlatform("windows")]
    public static IReadOnlyDictionary<string, Guid> Read(string key) => new RegistryShadowCopyRecords(key).Read();

    /// <summary>Makes a key that Users may set values in, holding one record, as another account could plant one.</summary>
    /// <param name="key">Its path, root and all.</param>
    /// <returns>The shadow copy the planted record names.</returns>
    [SupportedOSPlatform("windows")]
    public static Guid MakeChangeableByUsers(string key)
    {
        var (root, path) = ShadowCopyRecordKey.Split(key)!.Value;
        using var hive = Hive(root);
        using var made = hive.CreateSubKey(path, writable: true);
        var security = made.GetAccessControl();
        security.AddAccessRule(new RegistryAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), RegistryRights.SetValue, AccessControlType.Allow));
        made.SetAccessControl(security);
        var planted = Guid.NewGuid();
        made.SetValue("fallbackplan-20261210T000000Z-0badf00d", planted.ToString("D"), RegistryValueKind.String);
        return planted;
    }

    /// <summary>Deletes a key of the test's own, and all beneath it. Deleting one not there does nothing.</summary>
    /// <param name="key">Its path, root and all.</param>
    [SupportedOSPlatform("windows")]
    public static void Delete(string key)
    {
        var (root, path) = ShadowCopyRecordKey.Split(key)!.Value;
        using var hive = Hive(root);
        hive.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
    }

    [SupportedOSPlatform("windows")]
    private static RegistryKey Hive(string root) =>
        RegistryKey.OpenBaseKey(root == "HKEY_LOCAL_MACHINE" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
}

/// <summary>
/// Restricts a test to an elevated process on Windows, which alone may make a
/// key beneath <c>HKEY_LOCAL_MACHINE\SOFTWARE</c>, as CI's Windows runner runs
/// every test. Elsewhere it is skipped and says which it lacks.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class MachineRecordsConditionAttribute : ConditionBaseAttribute
{
    private readonly string? _skipReason;

    /// <summary>Restricts the test to an elevated process on Windows.</summary>
    public MachineRecordsConditionAttribute()
        : base(ConditionMode.Include) =>
        _skipReason = TestPlatform.SkipReason(TestPlatforms.Windows, "the registry is Windows's")
            ?? (Environment.IsPrivilegedProcess
                ? null
                : "Requires an elevated process: only the system's account and the administrators may make a key beneath HKEY_LOCAL_MACHINE\\SOFTWARE.");

    /// <inheritdoc />
    public override bool ShouldRun => _skipReason is null;

    /// <inheritdoc />
    public override string? IgnoreMessage => _skipReason;

    /// <inheritdoc />
    public override string GroupName => "MachineRecords";
}
