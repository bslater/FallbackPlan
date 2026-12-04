using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// The identity of <c>fixture-repository-v10</c>
/// ([ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md);
/// NFR-COMP-004): the repository of <see cref="FixtureRepositoryV9"/>, written
/// at format 10. Every record its writers frame is stored under
/// <c>zstd-padme-v1</c> at its frame's Padmé length — the metadata records
/// compressed and padded, the file's last segment framed raw and padded —
/// except the file's full segments, whose 64 KiB is left as it is. Its blobs
/// are stamped 9, and its descriptor declares <c>padded-records</c> as
/// required.
/// </summary>
public static class FixtureRepositoryV10
{
    /// <summary>The 200 000-byte deterministic file: concatenated SHA-256(BE64(i)).</summary>
    public static byte[] FileContent() => FixtureRepositoryBuilder.FileContent();

    /// <summary>The file of two runs: the file's first segment, 262,143 zeroes, and its second.</summary>
    public static byte[] RunsFileContent() => FixtureRepositoryBuilder.RunsFileContent();

    public const string Passphrase = "fallbackplan-fixture-v10-passphrase";

    public static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("a1a2a3a4a5a6a7a8a9aaabacadaeafb0"));

    public static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("d0d1d2d3d4d5d6d7d8d9dadbdcdddedf"));

    public static readonly byte[] DeviceId = [.. Enumerable.Repeat((byte)0x9F, 16)];
    public static readonly byte[] BackupSetId = [.. Enumerable.Repeat((byte)0xAF, 16)];
    public static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0xBF, 16)];

    public static readonly Argon2Parameters FixtureKdf = new() { MemoryKiB = 8 * 1024, Iterations = 1, Parallelism = 1 };
    public static readonly byte[] KdfSalt = [.. Enumerable.Range(0xB0, 16).Select(value => (byte)value)];

    internal static FixtureRepositoryBuilder.Identity Identity { get; } = new(
        Passphrase, Repo, Writer, DeviceId, BackupSetId, SnapshotId, FixtureKdf, KdfSalt,
        FormatVersions.PaddedRecords, "fbp-fixture-v10-spool");

    /// <summary>The fixture passphrase as a disposable value.</summary>
    public static Passphrase CreatePassphrase() => Crypto.Passphrase.Create(Passphrase);

    /// <summary>The full authority the fixture passphrase derives.</summary>
    public static RepositoryReadAuthority DeriveAuthority() => FixtureRepositoryBuilder.DeriveAuthority(Identity);

    /// <summary>Generates the complete fixture store under <paramref name="rootDirectory"/>.</summary>
    public static Task GenerateAsync(string rootDirectory, CancellationToken cancellationToken) =>
        FixtureRepositoryBuilder.GenerateAsync(Identity, rootDirectory, cancellationToken);
}
