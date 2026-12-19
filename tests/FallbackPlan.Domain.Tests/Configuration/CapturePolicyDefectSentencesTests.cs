using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Profiles;

namespace FallbackPlan.Domain.Tests.Configuration;

/// <summary>
/// What a capture policy is refused for is one whole sentence for each
/// defect (NFR-UX-002, ADR-0031 Amendment 36).
/// </summary>
/// <remarks>
/// Each was a literal of the domain project's, two of them joined from
/// parts, with the value refused and its bound set into it. Each is now a
/// resource of the domain project's own, with those numbers in holes; each
/// defect's code is unchanged. Which policies are refused is held by
/// <see cref="CapturePolicyValidationTests"/>. The sentences name the
/// requirements they rest on, so this class does not establish FR-DED-004,
/// NFR-PERF-001 or FR-ARCH-007.
/// </remarks>
[TestClass]
public sealed class CapturePolicyDefectSentencesTests
{
    [TestMethod]
    public void ContentDefinedSegmentingWithoutItsParameters_IsOneSentence() =>
        Assert.AreEqual(
            "cdc-v1 requires validated parameters; construct them via CdcParameters.Create (specification 09 §3.1; ADR-0023).",
            Assert.ContainsSingle(MessagesOf(CapturePolicy.Default with { SegmentationProfile = SegmentationProfile.CdcV1 })));

    [TestMethod]
    public void AFixedSegmentWithNoSize_OrWithContentDefinedParameters_IsOneSentenceEach() =>
        CollectionAssert.AreEqual(
            new[]
            {
                "The segment size is unset; construct it via SegmentSize.Create (specification 09 §2.2).",
                "cdc parameters are set but the segmentation profile is not cdc-v1 — one of the two is a mistake.",
            },
            MessagesOf(CapturePolicy.Default with { SegmentSize = default, CdcParameters = CdcParameters.Default }));

    [TestMethod]
    public void AConcurrencyOutOfRange_AndATrustDomainNotDefined_AreOneSentenceEach() =>
        CollectionAssert.AreEqual(
            new[]
            {
                "Concurrency 65 is outside 1..64; memory is bounded by concurrency × segment size (NFR-PERF-001), "
                + "so an unbounded setting makes the bound unstatable.",
                "Trust domain 9 is not defined (specification 09 §5).",
            },
            MessagesOf(CapturePolicy.Default with { Concurrency = 65, DedupTrustDomain = (DedupTrustDomain)9 }));

    [TestMethod]
    public void TheUnverifiedTrustDomainUnacknowledged_IsOneMessage() =>
        Assert.AreEqual(
            "The repository-unverified trust domain reuses other writers' segments without reading them, so a faulty or "
            + "hostile writer can corrupt this device's backups. It cannot be enabled without acknowledging that risk (FR-DED-004).",
            Assert.ContainsSingle(MessagesOf(CapturePolicy.Default with { DedupTrustDomain = DedupTrustDomain.RepositoryUnverified })));

    private static string[] MessagesOf(CapturePolicy policy) => [.. policy.Validate().Defects.Select(defect => defect.Message)];
}
