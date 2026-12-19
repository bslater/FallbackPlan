using System.Globalization;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Profiles;

namespace FallbackPlan.Domain.Tests.Configuration;

/// <summary>
/// What a new repository's key-derivation costs, its compression settings,
/// its creation settings and its blob-write profile are refused for is one
/// whole sentence for each defect (NFR-UX-002, ADR-0031 Amendment 35).
/// </summary>
/// <remarks>
/// Each was a literal of the domain project's, with the value refused and
/// the limit it fails set into it. Each is now a resource of the domain
/// project's own, with those numbers in holes; each defect's code is
/// unchanged. Which values are refused is held by
/// <see cref="Argon2ParameterValidationTests"/> and
/// <see cref="BlobWriteProfileTests"/>; this class does not establish
/// FR-ARCH-007.
/// </remarks>
[TestClass]
public sealed class SettingsDefectSentencesTests
{
    [TestMethod]
    public void EachKeyDerivationCostBelowACreationMinimum_IsOneSentence()
    {
        var parameters = new Argon2Parameters { MemoryKiB = 1024, Iterations = 1, Parallelism = 0 };

        CollectionAssert.AreEqual(
            new[]
            {
                "Argon2id memory is 1024 KiB; a new repository requires at least 65536 KiB.",
                "Argon2id iteration count is 1; a new repository requires at least 3.",
                "Argon2id parallelism is 0; a new repository requires at least 4.",
                "Argon2id parallelism of zero is not computable in any mode.",
            },
            MessagesOf(parameters.ValidateCreationMinimums()));
    }

    [TestMethod]
    public void EachCompressionSettingOutOfRange_IsOneSentence()
    {
        var settings = CompressionSettings.Default with { Profile = CompressionProfile.ZstdV1, ZstdLevel = 22, ThresholdPermille = 1001 };

        CollectionAssert.AreEqual(
            new[]
            {
                "zstd level 22 is outside 1–19 (specification 10 §4).",
                "Threshold 1001 permille exceeds 1000 (specification 10 §3).",
            },
            MessagesOf(settings.Validate()));
    }

    [TestMethod]
    public void EachCreationSettingRefused_IsOneSentence()
    {
        var settings = RepositoryCreationSettings.Default with { FormatVersion = 1, CreatedBy = " " };

        CollectionAssert.AreEqual(
            new[]
            {
                "Format 1 cannot be created; formats 2 to "
                + FormatLimits.LatestFormatVersion.ToString(CultureInfo.InvariantCulture)
                + " can (specification 00 §5).",
                "The created_by identification must not be empty (specification 01 §3.2).",
            },
            MessagesOf(settings.Validate()));
    }

    [TestMethod]
    public void EachBlobWriteLimitExceeded_IsOneSentence()
    {
        var profile = new BlobWriteProfile
        {
            TargetSizeBytes = 0,
            MaximumSizeBytes = 600L * 1024 * 1024,
            MaximumRecordCount = 0,
            OpenBlobMaximumAge = TimeSpan.Zero,
        };

        CollectionAssert.AreEqual(
            new[]
            {
                "Target size 0 must be positive and no greater than the maximum 629145600.",
                "Maximum size 629145600 exceeds the format's blob limit of 536870912 (specification 00 §8).",
                "Record count 0 is outside 1–65536 (specification 00 §8).",
                "The open-blob maximum age must be positive.",
            },
            MessagesOf(profile.Validate()));
    }

    [TestMethod]
    public void ABlobMaximumAboveAProvidersObjectSize_IsOneSentence() =>
        Assert.AreEqual(
            "The blob maximum of 536870912 bytes exceeds the provider's maximum object size of 268435456 bytes.",
            Assert.ContainsSingle(BlobWriteProfile.ObjectStoreDefault.ValidateAgainstStore(256L * 1024 * 1024).Defects).Message);

    private static string[] MessagesOf(ConfigurationValidationResult result) => [.. result.Defects.Select(defect => defect.Message)];
}
