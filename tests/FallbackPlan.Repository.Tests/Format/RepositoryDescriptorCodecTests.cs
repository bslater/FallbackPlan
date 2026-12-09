using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// The repository descriptor codec (specification 01 §3; FR-REP-002,
/// NFR-COMP-003): round-trips canonically, distinguishes "not a repository"
/// from damage, verifies the digest before interpreting the body, ignores
/// the reserved field, and refuses unknown required features by name.
/// Establishes NFR-COMP-001 and NFR-COMP-002.
/// </summary>
[TestClass]
public sealed class RepositoryDescriptorCodecTests
{
    private static RepositoryDescriptor Sample(bool unstable = true) => new(
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10")),
        FallbackPlan.Domain.FormatVersions.SealedDataPlane,
        RequiredFeatures: [RepositoryDescriptorCodec.FeatureSealedDataPlane],
        OptionalFeatures: [7],
        new Argon2Parameters { MemoryKiB = 65536, Iterations = 3, Parallelism = 4 },
        KdfSalt: Enumerable.Range(0, 16).Select(value => (byte)value).ToArray(),
        CreatedAt: 1_722_600_000_000,
        CreatedBy: "fallbackplan-tests/1.0",
        UnstableFormat: unstable,
        SealingPublicKey: Enumerable.Repeat((byte)0xAB, 32).ToArray());

    [TestMethod]
    public void RepositoryDescriptor_EncodedAndDecoded_RoundTrips()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);

        Assert.AreEqual(Sample().RepositoryId, ok.Descriptor.RepositoryId);
        Assert.AreEqual(Sample().KdfParameters, ok.Descriptor.KdfParameters);
        SequenceAssert.AreEqual(Sample().KdfSalt.ToArray(), ok.Descriptor.KdfSalt.ToArray());
        Assert.AreEqual(Sample().CreatedBy, ok.Descriptor.CreatedBy);
        Assert.IsTrue(ok.Descriptor.UnstableFormat);
        SequenceAssert.AreEqual<ushort>([7], ok.Descriptor.OptionalFeatures);
    }

    private static RepositoryDescriptor SampleV2() => Sample();

    [TestMethod]
    public void RepositoryDescriptorV2_EncodedAndDecoded_RoundTripsTheSealingKey()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV2());

        // A format-v2 descriptor (ADR-0042 §1): the sealing public key rides
        // key 9, the sealed-data-plane feature is required, and this reader
        // implements it — so the parse proceeds rather than refusing.
        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.SealedDataPlane, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(
            SampleV2().SealingPublicKey.ToArray(), ok.Descriptor.SealingPublicKey.ToArray());
        SequenceAssert.AreEqual<ushort>(
            [RepositoryDescriptorCodec.FeatureSealedDataPlane], ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV2_TheKeyAndVersionDisagreeing_IsRefusedAtSerialize()
    {
        // A descriptor without its verifier is a caller bug — refused before
        // anything is stored. So is a format-1 stamp: format 1 is withdrawn,
        // and nothing writes it.
        Assert.ThrowsExactly<ArgumentException>(() => RepositoryDescriptorCodec.Serialize(
            SampleV2() with { SealingPublicKey = ReadOnlyMemory<byte>.Empty }));
        Assert.ThrowsExactly<ArgumentException>(() => RepositoryDescriptorCodec.Serialize(
            Sample() with { FormatVersion = 1, SealingPublicKey = ReadOnlyMemory<byte>.Empty }));
    }

    [TestMethod]
    public void RepositoryDescriptor_AFormatOneStamp_IsRefusedByNameNotMisread()
    {
        // ADR-0014's rule: refuse, never misread. A stored descriptor stamped
        // format 1 is a distinct finding with its remedy named — not "not a
        // repository", not damage, not an unknown feature. Both copies of the
        // version move (framing at offset 8, body key 2 at offset 36) and the
        // digest is re-sealed, so the refusal is the version's alone.
        var bytes = RepositoryDescriptorCodec.Serialize(Sample());
        bytes[9] = 1;
        const int bodyVersion = RepositoryDescriptorCodec.HeaderLength + 1 + 1 + 1 + 16 + 1;
        Assert.AreEqual(0x02, bytes[bodyVersion]);
        bytes[bodyVersion] = 0x01;
        System.Security.Cryptography.SHA256.HashData(
            bytes.AsSpan(0, bytes.Length - RepositoryDescriptorCodec.DigestLength),
            bytes.AsSpan(bytes.Length - RepositoryDescriptorCodec.DigestLength));

        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("format 1", violation.Message, StringComparison.Ordinal);
        Assert.Contains("withdrawn", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV2_TheSealingKeyTampered_IsAnIntegrityFailure()
    {
        // Self-locating tamper: serialize twice with one sealing-key byte
        // changed, and the first differing offset IS the encoded key. A
        // swapped verifier must never parse as valid — the digest refuses it
        // as damage before any derive-and-compare could be misled.
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV2());
        var mutatedKey = SampleV2().SealingPublicKey.ToArray();
        mutatedKey[5] ^= 0x01;
        var mutated = RepositoryDescriptorCodec.Serialize(SampleV2() with { SealingPublicKey = mutatedKey });

        var keyOffset = Enumerable.Range(0, bytes.Length).First(i => bytes[i] != mutated[i]);
        bytes[keyOffset] ^= 0x01;

        Assert.IsInstanceOfType<DescriptorParseResult.IntegrityFailure>(RepositoryDescriptorCodec.Parse(bytes));
    }

    [TestMethod]
    public void RepositoryDescriptorV2_AnUnknownRequiredFeatureBesideTheSealedPlane_IsRefused()
    {
        // The real sealed-data-plane bit passes; anything unknown beside it
        // still refuses cleanly through the required-features path — a v3
        // capability never half-reads on a v2-only build.
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV2() with
        {
            RequiredFeatures = [RepositoryDescriptorCodec.FeatureSealedDataPlane, 0x7F],
        });

        Assert.IsInstanceOfType<DescriptorParseResult.UnsupportedRequiredFeatures>(
            RepositoryDescriptorCodec.Parse(bytes));
    }

    [TestMethod]
    public void RepositoryDescriptor_EncodedTwice_ProducesIdenticalBytes()
    {
        SequenceAssert.AreEqual(
            RepositoryDescriptorCodec.Serialize(Sample()),
            RepositoryDescriptorCodec.Serialize(Sample()));
    }

    [TestMethod]
    public void RepositoryDescriptor_MagicIsAbsent_SaysItIsNotARepositoryRatherThanAParseError()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample());
        bytes[0] ^= 0x01;

        Assert.IsInstanceOfType<DescriptorParseResult.NotARepository>(RepositoryDescriptorCodec.Parse(bytes));
    }

    [TestMethod]
    public void RepositoryDescriptor_ABodyByteIsFlipped_IsAnIntegrityFailureRatherThanAParseError()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample());
        bytes[RepositoryDescriptorCodec.HeaderLength + 3] ^= 0x01;

        // The digest is verified BEFORE the body is interpreted (01 §3.1) —
        // corruption surfaces as corruption, never as a confusing CBOR error.
        Assert.IsInstanceOfType<DescriptorParseResult.IntegrityFailure>(RepositoryDescriptorCodec.Parse(bytes));
    }

    [TestMethod]
    public void RepositoryDescriptor_Truncated_IsAFormatViolation()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample());

        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(
            RepositoryDescriptorCodec.Parse(bytes.AsMemory(0, bytes.Length - 1)));
    }

    [TestMethod]
    public void RepositoryDescriptor_ReservedFieldIsNonZero_IsIgnoredOnRead()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample());

        // 00 §9: reserved fields are written zero and ignored on read — but
        // the digest covers them, so re-seal the object after the change to
        // isolate exactly the reserved-field rule.
        bytes[10] = 0xFF;
        System.Security.Cryptography.SHA256.HashData(
            bytes.AsSpan(0, bytes.Length - RepositoryDescriptorCodec.DigestLength),
            bytes.AsSpan(bytes.Length - RepositoryDescriptorCodec.DigestLength));

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes));
    }

    private static RepositoryDescriptor SampleV3() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.RelocatableRecords,
        RequiredFeatures =
        [
            RepositoryDescriptorCodec.FeatureSealedDataPlane,
            RepositoryDescriptorCodec.FeatureRelocatableRecords,
        ],
    };

    /// <summary>Moves both version stamps to <paramref name="version"/> and re-seals the digest, as the format-1 case does.</summary>
    private static byte[] Restamped(RepositoryDescriptor descriptor, byte version)
    {
        var bytes = RepositoryDescriptorCodec.Serialize(descriptor);
        bytes[9] = version;
        const int bodyVersion = RepositoryDescriptorCodec.HeaderLength + 1 + 1 + 1 + 16 + 1;
        bytes[bodyVersion] = version;
        System.Security.Cryptography.SHA256.HashData(
            bytes.AsSpan(0, bytes.Length - RepositoryDescriptorCodec.DigestLength),
            bytes.AsSpan(bytes.Length - RepositoryDescriptorCodec.DigestLength));
        return bytes;
    }

    [TestMethod]
    public void RepositoryDescriptorV3_EncodedAndDecoded_RoundTrips()
    {
        // A format-3 descriptor (ADR-0052 Amendment 1): the version and the
        // relocatable-records feature name one fact, this reader implements
        // it, and the parse proceeds.
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV3());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.RelocatableRecords, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual<ushort>(
            [RepositoryDescriptorCodec.FeatureSealedDataPlane, RepositoryDescriptorCodec.FeatureRelocatableRecords],
            ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV3_WithoutTheRelocatableRecordsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-3 descriptor MUST list 0x0003. One that does not
        // was not written by a conforming writer, and reading it either way
        // would be a guess — refused at serialize, and refused as a violation
        // when the bytes arrive from elsewhere.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV3() with
            {
                RequiredFeatures = [RepositoryDescriptorCodec.FeatureSealedDataPlane],
            }));

        var bytes = Restamped(Sample(), version: 3);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0003", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV2_NamingTheRelocatableRecordsFeature_IsAFormatViolation()
    {
        // The other direction of the same rule: a format-2 descriptor MUST
        // NOT claim records it does not have.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(Sample() with
            {
                RequiredFeatures =
                [
                    RepositoryDescriptorCodec.FeatureSealedDataPlane,
                    RepositoryDescriptorCodec.FeatureRelocatableRecords,
                ],
            }));

        var bytes = Restamped(SampleV3(), version: 2);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0003", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV4() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.IndexGenerations,
        RequiredFeatures =
        [
            RepositoryDescriptorCodec.FeatureSealedDataPlane,
            RepositoryDescriptorCodec.FeatureRelocatableRecords,
            RepositoryDescriptorCodec.FeatureIndexGenerations,
        ],
    };

    [TestMethod]
    public void RepositoryDescriptorV4_EncodedAndDecoded_RoundTrips()
    {
        // A format-4 descriptor (ADR-0096): format 4 keeps format 3's records
        // and adds the index generation, so it lists both features.
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV4());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.IndexGenerations, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual<ushort>(
            [
                RepositoryDescriptorCodec.FeatureSealedDataPlane,
                RepositoryDescriptorCodec.FeatureRelocatableRecords,
                RepositoryDescriptorCodec.FeatureIndexGenerations,
            ],
            ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV4_WithoutTheIndexGenerationsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-4 descriptor MUST list 0x0004, so a reader that
        // predates format 4 refuses the repository by that name rather than
        // at its first delta.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV4() with { RequiredFeatures = SampleV3().RequiredFeatures }));

        var bytes = Restamped(SampleV3(), version: 4);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0004", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV3_NamingTheIndexGenerationsFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV3() with { RequiredFeatures = SampleV4().RequiredFeatures }));

        var bytes = Restamped(SampleV4(), version: 3);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0004", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV5() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.DeltaCheckpoints,
        RequiredFeatures =
        [
            RepositoryDescriptorCodec.FeatureSealedDataPlane,
            RepositoryDescriptorCodec.FeatureRelocatableRecords,
            RepositoryDescriptorCodec.FeatureIndexGenerations,
            RepositoryDescriptorCodec.FeatureDeltaCheckpoints,
        ],
    };

    [TestMethod]
    public void RepositoryDescriptorV5_EncodedAndDecoded_RoundTrips()
    {
        // A format-5 descriptor (ADR-0097): format 5 keeps format 4's deltas
        // and adds checkpoints that carry them, so it lists all three.
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV5());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.DeltaCheckpoints, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV5().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV5_WithoutTheDeltaCheckpointsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-5 descriptor MUST list 0x0005, so a reader that
        // predates format 5 refuses the repository by that name rather than
        // reporting its first checkpoint as damage.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV5() with { RequiredFeatures = SampleV4().RequiredFeatures }));

        var bytes = Restamped(SampleV4(), version: 5);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0005", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV4_NamingTheDeltaCheckpointsFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV4() with { RequiredFeatures = SampleV5().RequiredFeatures }));

        var bytes = Restamped(SampleV5(), version: 4);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0005", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV6() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.FileFlagsAndLinkForms,
        RequiredFeatures =
        [
            RepositoryDescriptorCodec.FeatureSealedDataPlane,
            RepositoryDescriptorCodec.FeatureRelocatableRecords,
            RepositoryDescriptorCodec.FeatureIndexGenerations,
            RepositoryDescriptorCodec.FeatureDeltaCheckpoints,
            RepositoryDescriptorCodec.FeatureFileFlagsAndLinkForms,
        ],
    };

    [TestMethod]
    public void RepositoryDescriptorV6_EncodedAndDecoded_RoundTrips()
    {
        // A format-6 descriptor (ADR-0184): format 6 keeps format 5's index
        // and adds two manifest keys, so it lists all four.
        Assert.AreEqual((ushort)0x0006, RepositoryDescriptorCodec.FeatureFileFlagsAndLinkForms);
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV6());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.FileFlagsAndLinkForms, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV6().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV6_WithoutTheFileFlagsAndLinkFormsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-6 descriptor MUST list 0x0006, so a reader that
        // predates format 6 refuses the repository by that name rather than
        // reporting its first manifest carrying a new key as damage.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV6() with { RequiredFeatures = SampleV5().RequiredFeatures }));

        var bytes = Restamped(SampleV5(), version: 6);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0006", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV5_NamingTheFileFlagsAndLinkFormsFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV5() with { RequiredFeatures = SampleV6().RequiredFeatures }));

        var bytes = Restamped(SampleV6(), version: 5);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0006", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV7() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.StandInFailures,
        RequiredFeatures = [.. SampleV6().RequiredFeatures, RepositoryDescriptorCodec.FeatureStandInFailures],
    };

    [TestMethod]
    public void RepositoryDescriptorV7_EncodedAndDecoded_RoundTrips()
    {
        // A format-7 descriptor (ADR-0197): format 7 keeps format 6's
        // manifests and adds a key to a capture failure, so it lists all five.
        Assert.AreEqual((ushort)0x0007, RepositoryDescriptorCodec.FeatureStandInFailures);
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV7());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.StandInFailures, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV7().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV7_WithoutTheStandInFailuresFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-7 descriptor MUST list 0x0007, so a reader that
        // predates format 7 refuses the repository by that name rather than
        // reporting its first failure carrying the new key as damage.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV7() with { RequiredFeatures = SampleV6().RequiredFeatures }));

        var bytes = Restamped(SampleV6(), version: 7);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0007", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV6_NamingTheStandInFailuresFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV6() with { RequiredFeatures = SampleV7().RequiredFeatures }));

        var bytes = Restamped(SampleV7(), version: 6);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0007", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV8() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.ReferenceRuns,
        RequiredFeatures = [.. SampleV7().RequiredFeatures, RepositoryDescriptorCodec.FeatureReferenceRuns],
    };

    [TestMethod]
    public void RepositoryDescriptorV8_EncodedAndDecoded_RoundTrips()
    {
        // A format-8 descriptor (ADR-0202): format 8 keeps format 7's objects
        // and adds a large file's reference runs, so it lists all six.
        Assert.AreEqual((ushort)0x0008, RepositoryDescriptorCodec.FeatureReferenceRuns);
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV8());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.ReferenceRuns, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV8().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV8_WithoutTheReferenceRunsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-8 descriptor MUST list 0x0008, so a reader that
        // predates format 8 refuses the repository by that name rather than
        // reading a large file's manifest as a file of nothing.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV8() with { RequiredFeatures = SampleV7().RequiredFeatures }));

        var bytes = Restamped(SampleV7(), version: 8);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0008", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV7_NamingTheReferenceRunsFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV7() with { RequiredFeatures = SampleV8().RequiredFeatures }));

        var bytes = Restamped(SampleV8(), version: 7);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0008", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV9() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.UnstatedRecordLengths,
        RequiredFeatures = [.. SampleV8().RequiredFeatures, RepositoryDescriptorCodec.FeatureUnstatedRecordLengths],
    };

    [TestMethod]
    public void RepositoryDescriptorV9_EncodedAndDecoded_RoundTrips()
    {
        // A format-9 descriptor (ADR-0223): format 9 keeps format 8's objects
        // and stops a record's header stating its plaintext length, so it
        // lists all seven.
        Assert.AreEqual((ushort)0x0009, RepositoryDescriptorCodec.FeatureUnstatedRecordLengths);
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV9());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.UnstatedRecordLengths, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV9().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV9_WithoutTheUnstatedRecordLengthsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-9 descriptor MUST list 0x0009, so a reader that
        // predates format 9 refuses the repository by that name rather than
        // reading every header that states no length as damage.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV9() with { RequiredFeatures = SampleV8().RequiredFeatures }));

        var bytes = Restamped(SampleV8(), version: 9);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0009", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV8_NamingTheUnstatedRecordLengthsFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV8() with { RequiredFeatures = SampleV9().RequiredFeatures }));

        var bytes = Restamped(SampleV9(), version: 8);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x0009", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV10() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.PaddedRecords,
        RequiredFeatures = [.. SampleV9().RequiredFeatures, RepositoryDescriptorCodec.FeaturePaddedRecords],
    };

    [TestMethod]
    public void RepositoryDescriptorV10_EncodedAndDecoded_RoundTrips()
    {
        // A format-10 descriptor (ADR-0224): format 10 keeps format 9's
        // objects and pads every record a writer frames, so it lists all
        // eight.
        Assert.AreEqual((ushort)0x000A, RepositoryDescriptorCodec.FeaturePaddedRecords);
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV10());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.PaddedRecords, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV10().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV10_WithoutThePaddedRecordsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-10 descriptor MUST list 0x000A, so a reader that
        // predates format 10 refuses the repository by that name rather than
        // meeting a compression profile it does not know in every record.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV10() with { RequiredFeatures = SampleV9().RequiredFeatures }));

        var bytes = Restamped(SampleV9(), version: 10);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x000a", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV9_NamingThePaddedRecordsFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV9() with { RequiredFeatures = SampleV10().RequiredFeatures }));

        var bytes = Restamped(SampleV10(), version: 9);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x000a", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV11() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.AccountNames,
        RequiredFeatures = [.. SampleV10().RequiredFeatures, RepositoryDescriptorCodec.FeatureAccountNames],
    };

    [TestMethod]
    public void RepositoryDescriptorV11_EncodedAndDecoded_RoundTrips()
    {
        // A format-11 descriptor (ADR-0234 §5): format 11 keeps format 10's
        // objects and lets a tree name the accounts its access lists name,
        // so it lists all nine.
        Assert.AreEqual((ushort)0x000B, RepositoryDescriptorCodec.FeatureAccountNames);
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV11());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.AccountNames, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV11().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV11_WithoutTheAccountNamesFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-11 descriptor MUST list 0x000B, so a reader that
        // predates format 11 refuses the repository by that name at open
        // rather than refusing every folder whose tree names an account.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV11() with { RequiredFeatures = SampleV10().RequiredFeatures }));

        var bytes = Restamped(SampleV10(), version: 11);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x000b", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV10_NamingTheAccountNamesFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV10() with { RequiredFeatures = SampleV11().RequiredFeatures }));

        var bytes = Restamped(SampleV11(), version: 10);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x000b", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    private static RepositoryDescriptor SampleV12() => Sample() with
    {
        FormatVersion = FallbackPlan.Domain.FormatVersions.BlobSealingAgreements,
        RequiredFeatures = [.. SampleV11().RequiredFeatures, RepositoryDescriptorCodec.FeatureBlobSealingAgreements],
    };

    [TestMethod]
    public void RepositoryDescriptorV12_EncodedAndDecoded_RoundTrips()
    {
        // A format-12 descriptor (ADR-0235 §5): format 12 keeps format 11's
        // objects and seals a data blob's record keys under one agreement,
        // so it lists all ten.
        Assert.AreEqual((ushort)0x000C, RepositoryDescriptorCodec.FeatureBlobSealingAgreements);
        var bytes = RepositoryDescriptorCodec.Serialize(SampleV12());

        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(bytes), out var ok);
        Assert.AreEqual(FallbackPlan.Domain.FormatVersions.BlobSealingAgreements, ok.Descriptor.FormatVersion);
        SequenceAssert.AreEqual(SampleV12().RequiredFeatures, ok.Descriptor.RequiredFeatures);
    }

    [TestMethod]
    public void RepositoryDescriptorV12_WithoutTheBlobSealingAgreementsFeature_IsAFormatViolation()
    {
        // 01 §3.2: a format-12 descriptor MUST list 0x000C, so a reader that
        // predates format 12 refuses the repository by that name at open
        // rather than finding every data record's share refusing to open.
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV12() with { RequiredFeatures = SampleV11().RequiredFeatures }));

        var bytes = Restamped(SampleV11(), version: 12);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x000c", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptorV11_NamingTheBlobSealingAgreementsFeature_IsAFormatViolation()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RepositoryDescriptorCodec.Serialize(SampleV11() with { RequiredFeatures = SampleV12().RequiredFeatures }));

        var bytes = Restamped(SampleV12(), version: 11);
        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("0x000c", violation.Message, StringComparison.Ordinal);
        Assert.Contains("must not list", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptor_AFormatNewerThanThisBuildReads_IsRefusedNamingTheRange()
    {
        // A version above the newest this build reads is the earlier fact
        // and is named first — before any feature it might also list — with
        // the remedy: update, not re-seed, because nothing is withdrawn.
        var bytes = Restamped(SampleV12(), version: 13);

        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("format 13", violation.Message, StringComparison.Ordinal);
        Assert.Contains("2 to 12", violation.Message, StringComparison.Ordinal);
        Assert.Contains("Update", violation.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("withdrawn", violation.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RepositoryDescriptor_ARequiredFeatureIsUnknown_IsRefusedAndNamed()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample() with { RequiredFeatures = [0x0042] });

        Assert.IsInstanceOfType<DescriptorParseResult.UnsupportedRequiredFeatures>(RepositoryDescriptorCodec.Parse(bytes), out var refused);

        SequenceAssert.AreEqual<ushort>([0x0042], refused.Features);
    }

    [TestMethod]
    public void RepositoryDescriptor_DeclaredBodyLengthExceedsTheLimit_IsRefusedBeforeAllocation()
    {
        var bytes = RepositoryDescriptorCodec.Serialize(Sample());
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), 200_000);

        Assert.IsInstanceOfType<DescriptorParseResult.FormatViolation>(RepositoryDescriptorCodec.Parse(bytes), out var violation);
        Assert.Contains("65 536", violation.Message, StringComparison.Ordinal);
    }
}
