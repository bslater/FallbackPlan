using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// The identity of <c>fixture-repository-v11</c>
/// ([ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md);
/// NFR-COMP-004): the repository of <see cref="FixtureRepositoryV10"/>,
/// written at format 11. Its file carries a Linux access ACL granting uid
/// 1001 and gid 1002 by number, and the root tree's key 6 names them
/// <c>fixture-user</c> and <c>fixture-group</c>. Its records are padded and
/// its blobs stamped 9, as format 10's are, and its descriptor declares
/// <c>account-names</c> as required.
/// </summary>
public static class FixtureRepositoryV11
{
    /// <summary>The 200 000-byte deterministic file: concatenated SHA-256(BE64(i)).</summary>
    public static byte[] FileContent() => FixtureRepositoryBuilder.FileContent();

    /// <summary>The file of two runs: the file's first segment, 262,143 zeroes, and its second.</summary>
    public static byte[] RunsFileContent() => FixtureRepositoryBuilder.RunsFileContent();

    public const string Passphrase = "fallbackplan-fixture-v11-passphrase";

    public static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("b1b2b3b4b5b6b7b8b9babbbcbdbebfc0"));

    public static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("e0e1e2e3e4e5e6e7e8e9eaebecedeeef"));

    public static readonly byte[] DeviceId = [.. Enumerable.Repeat((byte)0x9D, 16)];
    public static readonly byte[] BackupSetId = [.. Enumerable.Repeat((byte)0xAD, 16)];
    public static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0xBD, 16)];

    public static readonly Argon2Parameters FixtureKdf = new() { MemoryKiB = 8 * 1024, Iterations = 1, Parallelism = 1 };
    public static readonly byte[] KdfSalt = [.. Enumerable.Range(0xC0, 16).Select(value => (byte)value)];

    internal static FixtureRepositoryBuilder.Identity Identity { get; } = new(
        Passphrase, Repo, Writer, DeviceId, BackupSetId, SnapshotId, FixtureKdf, KdfSalt,
        FormatVersions.AccountNames, "fbp-fixture-v11-spool");

    /// <summary>The fixture passphrase as a disposable value.</summary>
    public static Passphrase CreatePassphrase() => Crypto.Passphrase.Create(Passphrase);

    /// <summary>The full authority the fixture passphrase derives.</summary>
    public static RepositoryReadAuthority DeriveAuthority() => FixtureRepositoryBuilder.DeriveAuthority(Identity);

    /// <summary>Generates the complete fixture store under <paramref name="rootDirectory"/>.</summary>
    public static Task GenerateAsync(string rootDirectory, CancellationToken cancellationToken) =>
        FixtureRepositoryBuilder.GenerateAsync(Identity, rootDirectory, cancellationToken);
}
