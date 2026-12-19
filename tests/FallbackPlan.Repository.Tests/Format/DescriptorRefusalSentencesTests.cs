using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Descriptor;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// Why a repository's descriptor is refused is one whole sentence for each
/// reason (NFR-UX-002, ADR-0031 Amendment 53).
/// </summary>
/// <remarks>
/// Each was a literal of the format project's, the reason a person is given
/// when a location will not open as a repository. Each is now a resource of
/// that project's own, with its numbers written invariantly; a refusal that
/// added one of two closing sentences to a shared opening is two whole
/// sentences. A feature a format must or must not list, and a format this
/// build does not read, are read whole by
/// <see cref="RepositoryDescriptorCodecTests"/>, beside the rule each holds.
/// </remarks>
[TestClass]
public sealed class DescriptorRefusalSentencesTests
{
    private static readonly RepositoryDescriptor Sample = new(
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10")),
        FormatVersions.SealedDataPlane,
        RequiredFeatures: [RepositoryDescriptorCodec.FeatureSealedDataPlane],
        OptionalFeatures: [7],
        new Argon2Parameters { MemoryKiB = 65536, Iterations = 3, Parallelism = 4 },
        KdfSalt: Enumerable.Range(0, 16).Select(value => (byte)value).ToArray(),
        CreatedAt: 1_722_600_000_000,
        CreatedBy: "fallbackplan-tests/1.0",
        UnstableFormat: true,
        SealingPublicKey: Enumerable.Repeat((byte)0xAB, 32).ToArray());

    [TestMethod]
    public void ADescriptorShorterThanItsFraming_NamesBothLengths()
    {
        byte[] bytes = [.. RepositoryDescriptorCodec.Serialize(Sample).AsSpan(0, 8), .. new byte[10]];

        Assert.AreEqual("A descriptor is at least 48 bytes; got 18 (specification 01 §3.1).", Violation(bytes));
    }

    [TestMethod]
    public void ABodyDeclaredPastTheLimit_IsRefusedBeforeAllocation()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), 70_000);

        Assert.AreEqual(
            "The declared body length 70000 exceeds the 65 536-byte limit (specification 01 §3.1) — refused before allocation.",
            Violation(bytes));
    }

    [TestMethod]
    public void AnObjectOfAnotherLengthThanItsFraming_NamesBoth()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample);

        Assert.AreEqual(
            $"The object is {bytes.Length - 1} bytes; the framing declares {bytes.Length} (specification 01 §3.1).",
            Violation(bytes[..^1]));
    }

    [TestMethod]
    public void ABodyWithAnotherCountOfKeys_NamesIt()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample);
        Assert.AreEqual(0xA9, bytes[RepositoryDescriptorCodec.HeaderLength]);
        bytes[RepositoryDescriptorCodec.HeaderLength] = 0xA8;

        Assert.AreEqual("The descriptor body carries 8 keys; specification 01 §3.2 defines 9.", Violation(Resealed(bytes)));
    }

    [TestMethod]
    public void ABodyWithAKeyPastTheNine_NamesIt()
    {
        // The last key is 9, the sealing public key: a byte string of 32.
        var bytes = RepositoryDescriptorCodec.Serialize(Sample);
        var lastKey = bytes.Length - RepositoryDescriptorCodec.DigestLength - 32 - 2 - 1;
        Assert.AreEqual(0x09, bytes[lastKey]);
        bytes[lastKey] = 0x0A;

        Assert.AreEqual(
            "The descriptor body carries unknown key 10; specification 01 §3.2 assigns keys 1-9 only.", Violation(Resealed(bytes)));
    }

    [TestMethod]
    public void ABodyWhoseVersionIsNotTheFramings_NamesBoth()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample);
        bytes[9] = (byte)FormatVersions.RelocatableRecords;

        Assert.AreEqual(
            "The body's format_version 2 disagrees with the framing's 3 — the corruption check specification 01 §3.2 defines this field for.",
            Violation(Resealed(bytes)));
    }

    private static string Violation(byte[] bytes)
    {
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        return violation.Message;
    }

    private static byte[] Resealed(byte[] bytes)
    {
        SHA256.HashData(
            bytes.AsSpan(0, bytes.Length - RepositoryDescriptorCodec.DigestLength),
            bytes.AsSpan(bytes.Length - RepositoryDescriptorCodec.DigestLength));
        return bytes;
    }
}
