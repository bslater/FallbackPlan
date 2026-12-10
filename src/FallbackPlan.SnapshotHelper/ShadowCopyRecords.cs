using System.Runtime.Versioning;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using FallbackPlan.SnapshotHelper.Resources;
using Microsoft.Win32;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// Where the VSS mechanism records each shadow copy it holds, by the keeper's
/// name, so that the next helper to start deletes what one that died left
/// (ADR-0072 Amendment 10). VSS keeps a dead requester's shadow copy for as
/// long as it likes and names none, so the record is the only way back to it.
/// </summary>
internal interface IShadowCopyRecords
{
    /// <summary>Every shadow copy recorded, by the keeper's name.</summary>
    /// <returns>The records; none where nothing was ever recorded.</returns>
    /// <exception cref="IOException">The records cannot be read, or are kept where another account may change them.</exception>
    IReadOnlyDictionary<string, Guid> Read();

    /// <summary>Records a shadow copy under the keeper's name, replacing any record of that name.</summary>
    /// <param name="name">The keeper's name.</param>
    /// <param name="snapshot">The shadow copy's id.</param>
    /// <exception cref="IOException">The record cannot be written, or would be kept where another account may change it.</exception>
    void Write(string name, Guid snapshot);

    /// <summary>Removes the record of a name. Removing one not recorded does nothing.</summary>
    /// <param name="name">The keeper's name.</param>
    /// <exception cref="IOException">The record cannot be removed, or is kept where another account may change it.</exception>
    void Remove(string name);
}

/// <summary>A rule of a registry key's access list, as its record key is judged by.</summary>
/// <param name="Account">The account it names, by its security identifier, as <c>S-1-5-32-545</c>.</param>
/// <param name="Rights">The access mask it carries.</param>
/// <param name="Allows">Whether it allows; a rule that denies grants nothing.</param>
internal sealed record KeyAccessRule(string Account, int Rights, bool Allows);

/// <summary>An account that may change the record key though it is not trusted to.</summary>
/// <param name="Account">Its security identifier; empty where the key has no owner.</param>
/// <param name="Owns">Whether it may as the key's owner, rather than by a rule granting it.</param>
internal sealed record UntrustedAccount(string Account, bool Owns);

/// <summary>
/// The registry key VSS's records are kept in, and whom the helper trusts
/// with it (ADR-0072 Amendment 10). Decided apart from the platform and
/// tested everywhere; the registry itself is
/// <see cref="RegistryShadowCopyRecords"/>'.
/// </summary>
/// <remarks>
/// A record names a shadow copy the helper, as LocalSystem, will delete, so an
/// account that could write one could have it delete any shadow copy it
/// named: a person's restore point, or another product's. Beneath
/// <c>HKEY_LOCAL_MACHINE\SOFTWARE</c> only the system's account and the
/// administrators may set values or make keys by default, and the helper does
/// not take that default on trust: it uses a key only where its owner is the
/// system's account or the administrators and no other account but the
/// installer is granted a right that changes it or what it holds. The
/// creator's own rule is trusted too, since it applies only to what is made
/// beneath a key, as whoever makes it.
/// </remarks>
internal static class ShadowCopyRecordKey
{
    /// <summary>Where the helper records what it holds unless it is started naming another key.</summary>
    public const string Default = @"HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies";

    /// <summary>The root of the machine's own keys.</summary>
    public const string Machine = "HKEY_LOCAL_MACHINE";

    /// <summary>The root of the keys of the account the helper runs as.</summary>
    public const string User = "HKEY_CURRENT_USER";

    /// <summary>The system's account, <c>NT AUTHORITY\SYSTEM</c>.</summary>
    public const string LocalSystem = "S-1-5-18";

    /// <summary>The administrators, <c>BUILTIN\Administrators</c>.</summary>
    public const string Administrators = "S-1-5-32-544";

    /// <summary>The installer's service, <c>NT SERVICE\TrustedInstaller</c>, which owns much of the machine's software keys.</summary>
    public const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    /// <summary><c>CREATOR OWNER</c>, whose rule applies only to what is made beneath a key, as its maker.</summary>
    public const string CreatorOwner = "S-1-3-0";

    /// <summary>
    /// The rights that change a key or what it holds: <c>KEY_SET_VALUE</c>,
    /// <c>KEY_CREATE_SUB_KEY</c>, <c>DELETE</c>, <c>WRITE_DAC</c> and
    /// <c>WRITE_OWNER</c>, and <c>GENERIC_WRITE</c> and <c>GENERIC_ALL</c>,
    /// which carry them in a rule not yet mapped to a key's own rights.
    /// </summary>
    public const int Changing = 0x0000_0002 | 0x0000_0004 | 0x0001_0000 | 0x0004_0000 | 0x0008_0000 | 0x4000_0000 | 0x1000_0000;

    private static readonly HashSet<string> Owners = new(StringComparer.Ordinal) { LocalSystem, Administrators };

    private static readonly HashSet<string> Trusted = new(StringComparer.Ordinal) { LocalSystem, Administrators, TrustedInstaller, CreatorOwner };

    /// <summary>A key's path as the root it is beneath and its path there.</summary>
    /// <param name="key">The key, as <c>HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies</c>.</param>
    /// <returns>
    /// <see cref="Machine"/> or <see cref="User"/>, and the path beneath it;
    /// null where the key is beneath another root, or names no key beneath one.
    /// </returns>
    public static (string Root, string Path)? Split(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var separator = key.IndexOf('\\', StringComparison.Ordinal);
        if (separator < 0)
        {
            return null;
        }

        var root = key[..separator];
        var path = key[(separator + 1)..].Trim('\\');
        var known = string.Equals(root, Machine, StringComparison.OrdinalIgnoreCase) ? Machine
            : string.Equals(root, User, StringComparison.OrdinalIgnoreCase) ? User
            : null;
        return known is not null && path.Length > 0 ? (known, path) : null;
    }

    /// <summary>
    /// Whether a key may be trusted with the records, judged by its owner and
    /// its access list: the rules first, then the owner.
    /// </summary>
    /// <param name="owner">Its owner's security identifier, or null where it has none.</param>
    /// <param name="rules">Every rule of its access list, inherited or its own.</param>
    /// <returns>Null where it may; otherwise the account that may change it.</returns>
    public static UntrustedAccount? Judge(string? owner, IEnumerable<KeyAccessRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var rule in rules)
        {
            if (rule.Allows && (rule.Rights & Changing) != 0 && !Trusted.Contains(rule.Account))
            {
                return new UntrustedAccount(rule.Account, Owns: false);
            }
        }

        return owner is not null && Owners.Contains(owner) ? null : new UntrustedAccount(owner ?? string.Empty, Owns: true);
    }
}

/// <summary>
/// VSS's records in the registry (ADR-0072 Amendment 10): one value of one
/// key for each shadow copy the helper holds, named by the keeper's name and
/// holding the shadow copy's id.
/// </summary>
/// <remarks>
/// <para>
/// Each call opens the key, reads its owner and access list through the
/// handle it opened, and refuses, naming the account, a key another account
/// may change (<see cref="ShadowCopyRecordKey.Judge"/>); only then does it
/// read, set or delete a value through the same handle, so nothing changes
/// the key between the judging and the use but an account it trusts. A key
/// not there reads as no record, and is made by the first record written:
/// owned by the administrators, its access list taking nothing from the key
/// above it and granting the system's account and the administrators alone,
/// whatever the machine would have given it. The registry's view is the
/// 64-bit one, the only one a helper runs in.
/// </para>
/// <para>
/// A value set is the kernel's once the call returns, so a helper that dies
/// a moment later leaves it. A machine that stops before the hive is written
/// may lose it, and the shadow copies it named with it, since a restart
/// keeps none that is not persistent.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class RegistryShadowCopyRecords : IShadowCopyRecords
{
    private readonly string _key;
    private readonly RegistryHive _hive;
    private readonly string _path;

    /// <summary>Records in a key.</summary>
    /// <param name="key">The key, beneath <c>HKEY_LOCAL_MACHINE</c> or <c>HKEY_CURRENT_USER</c>.</param>
    /// <exception cref="ArgumentException">The key is not beneath either.</exception>
    public RegistryShadowCopyRecords(string key)
    {
        var (root, path) = ShadowCopyRecordKey.Split(key)
            ?? throw new ArgumentException(Strings.FormatShadowCopyRecords_NotAKey(key, ShadowCopyRecordKey.Default), nameof(key));
        _key = key;
        _hive = root == ShadowCopyRecordKey.Machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        _path = path;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, Guid> Read() =>
        Use(create: false, writable: false, key =>
        {
            var records = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var name in key?.GetValueNames() ?? [])
            {
                // A value that holds no id is no record of the helper's.
                if (key!.GetValue(name) is string text && Guid.TryParse(text, out var snapshot))
                {
                    records[name] = snapshot;
                }
            }

            return records;
        });

    /// <inheritdoc />
    public void Write(string name, Guid snapshot) =>
        Use(create: true, writable: true, key =>
        {
            key!.SetValue(name, snapshot.ToString("D"), RegistryValueKind.String);
            return true;
        });

    /// <inheritdoc />
    public void Remove(string name) =>
        Use(create: false, writable: true, key =>
        {
            key?.DeleteValue(name, throwOnMissingValue: false);
            return true;
        });

    /// <summary>The access list a key the helper makes is given: the administrators' own, and theirs and the system's alone.</summary>
    private static RegistrySecurity Made()
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var security = new RegistrySecurity();
        security.SetOwner(administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new RegistryAccessRule(
            system, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new RegistryAccessRule(
            administrators, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    /// <summary>An account by the name Windows gives it and its identifier, or the identifier alone where Windows names none.</summary>
    private static string Named(string account)
    {
        try
        {
            return $"{new SecurityIdentifier(account).Translate(typeof(NTAccount)).Value} ({account})";
        }
        catch (Exception unnamed) when (unnamed is IdentityNotMappedException or ArgumentException or SystemException)
        {
            return account;
        }
    }

    /// <summary>Opens the key, or makes it, refuses it where it may not be trusted, and uses it.</summary>
    private T Use<T>(bool create, bool writable, Func<RegistryKey?, T> use)
    {
        using var hive = RegistryKey.OpenBaseKey(_hive, RegistryView.Registry64);
        using var key = Attempt(() => create
            ? hive.CreateSubKey(_path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.None, Made())
            : hive.OpenSubKey(_path, writable));
        if (key is not null && Attempt(() => Distrusted(key)) is { } untrusted)
        {
            throw new IOException(untrusted.Owns
                ? Strings.FormatShadowCopyRecords_Owned(_key, Named(untrusted.Account))
                : Strings.FormatShadowCopyRecords_Changeable(_key, Named(untrusted.Account)));
        }

        return Attempt(() => use(key));
    }

    private T Attempt<T>(Func<T> call)
    {
        try
        {
            return call();
        }
        catch (Exception unusable) when (unusable is UnauthorizedAccessException or SecurityException or IOException)
        {
            throw new IOException(Strings.FormatShadowCopyRecords_Unusable(_key, unusable.Message), unusable);
        }
    }

    private static UntrustedAccount? Distrusted(RegistryKey key)
    {
        var security = key.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        return ShadowCopyRecordKey.Judge(
            security.GetOwner(typeof(SecurityIdentifier))?.Value,
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<RegistryAccessRule>()
                .Select(rule => new KeyAccessRule(
                    rule.IdentityReference.Value, (int)rule.RegistryRights, rule.AccessControlType == AccessControlType.Allow)));
    }
}
