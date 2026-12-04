using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// The identity of <c>fixture-repository-v9</c>
/// ([ADR-0223](../../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md);
/// NFR-COMP-004): the repository of <see cref="FixtureRepositoryV8"/>, written
/// at format 9. Its blobs are stamped 9 and no record's header states its
/// plaintext length; its metadata records are compressed where it saves, so
/// the fixture holds records whose length only the footer and their own
/// frames state. Its descriptor declares <c>unstated-record-lengths</c> as
/// required.
/// </summary>
public static class FixtureRepositoryV9
{
    /// <summary>The 200 000-byte deterministic file: concatenated SHA-256(BE64(i)).</summary>
    public static byte[] FileContent() => FixtureRepositoryBuilder.FileContent();

    /// <summary>The file of two runs: the file's first segment, 262,143 zeroes, and its second.</summary>
    public static byte[] RunsFileContent() => FixtureRepositoryBuilder.RunsFileContent();

    public const string Passphrase = "fallbackplan-fixture-v9-passphrase";

    public static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("9192939495969798999a9b9c9d9e9fa0"));

    public static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("c0c1c2c3c4c5c6c7c8c9cacbcccdcecf"));

    public static readonly byte[] DeviceId = [.. Enumerable.Repeat((byte)0x9E, 16)];
    public static readonly byte[] BackupSetId = [.. Enumerable.Repeat((byte)0xAE, 16)];
    public static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0xBE, 16)];

    public static readonly Argon2Parameters FixtureKdf = new() { MemoryKiB = 8 * 1024, Iterations = 1, Parallelism = 1 };
    public static readonly byte[] KdfSalt = [.. Enumerable.Range(0xA0, 16).Select(value => (byte)value)];

    internal static FixtureRepositoryBuilder.Identity Identity { get; } = new(
        Passphrase, Repo, Writer, DeviceId, BackupSetId, SnapshotId, FixtureKdf, KdfSalt,
        FormatVersions.UnstatedRecordLengths, "fbp-fixture-v9-spool");

    /// <summary>The fixture passphrase as a disposable value.</summary>
    public static Passphrase CreatePassphrase() => Crypto.Passphrase.Create(Passphrase);

    /// <summary>The full authority the fixture passphrase derives.</summary>
    public static RepositoryReadAuthority DeriveAuthority() => FixtureRepositoryBuilder.DeriveAuthority(Identity);

    /// <summary>Generates the complete fixture store under <paramref name="rootDirectory"/>.</summary>
    public static Task GenerateAsync(string rootDirectory, CancellationToken cancellationToken) =>
        FixtureRepositoryBuilder.GenerateAsync(Identity, rootDirectory, cancellationToken);
}
