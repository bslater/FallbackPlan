using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// The identity of <c>fixture-repository-v12</c>
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md);
/// NFR-COMP-004): the repository of <see cref="FixtureRepositoryV11"/>,
/// written at format 12. Its data blob is stamped 12, and every record's
/// share in it carries the one ephemeral key its writer agreed for the blob,
/// each record's wrapping key derived with its object. Its metadata blob is
/// stamped 9, and its records are padded, as format 11's are. Its file's
/// access ACL and the names its tree gives them are format 11's, and its
/// descriptor declares <c>blob-sealing-agreements</c> as required.
/// </summary>
public static class FixtureRepositoryV12
{
    /// <summary>The 200 000-byte deterministic file: concatenated SHA-256(BE64(i)).</summary>
    public static byte[] FileContent() => FixtureRepositoryBuilder.FileContent();

    /// <summary>The file of two runs: the file's first segment, 262,143 zeroes, and its second.</summary>
    public static byte[] RunsFileContent() => FixtureRepositoryBuilder.RunsFileContent();

    public const string Passphrase = "fallbackplan-fixture-v12-passphrase";

    public static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("c1c2c3c4c5c6c7c8c9cacbcccdcecfd0"));

    public static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("909192939495969798999a9b9c9d9e9f"));

    public static readonly byte[] DeviceId = [.. Enumerable.Repeat((byte)0x9B, 16)];
    public static readonly byte[] BackupSetId = [.. Enumerable.Repeat((byte)0xAB, 16)];
    public static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0xBB, 16)];

    public static readonly Argon2Parameters FixtureKdf = new() { MemoryKiB = 8 * 1024, Iterations = 1, Parallelism = 1 };
    public static readonly byte[] KdfSalt = [.. Enumerable.Range(0xD0, 16).Select(value => (byte)value)];

    internal static FixtureRepositoryBuilder.Identity Identity { get; } = new(
        Passphrase, Repo, Writer, DeviceId, BackupSetId, SnapshotId, FixtureKdf, KdfSalt,
        FormatVersions.BlobSealingAgreements, "fbp-fixture-v12-spool");

    /// <summary>The fixture passphrase as a disposable value.</summary>
    public static Passphrase CreatePassphrase() => Crypto.Passphrase.Create(Passphrase);

    /// <summary>The full authority the fixture passphrase derives.</summary>
    public static RepositoryReadAuthority DeriveAuthority() => FixtureRepositoryBuilder.DeriveAuthority(Identity);

    /// <summary>Generates the complete fixture store under <paramref name="rootDirectory"/>.</summary>
    public static Task GenerateAsync(string rootDirectory, CancellationToken cancellationToken) =>
        FixtureRepositoryBuilder.GenerateAsync(Identity, rootDirectory, cancellationToken);
}
