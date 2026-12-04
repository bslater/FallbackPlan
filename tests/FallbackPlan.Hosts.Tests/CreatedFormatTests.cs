using FallbackPlan.Domain;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What format a repository is born at (FR-ARCH-012, NFR-COMP-004;
/// [ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md),
/// [ADR-0096](../../docs/adr/0096-format-4-an-index-generation-per-delta.md),
/// [ADR-0097](../../docs/adr/0097-format-5-a-checkpoint-carries-its-deltas.md),
/// [ADR-0184](../../docs/adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md),
/// [ADR-0197](../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md)).
/// Format 3 was built over two slices and nothing live wrote it: the only
/// opt-in was the CLI's <c>--format-version</c>, and the service created at
/// format 2, so no installation published a Merkle commitment and no peer
/// could be challenged by chunk. A product that can read a format creates at
/// it, as a rule. Format 9 is the one exception, taken deliberately: this
/// build reads and writes it and creates format 8 until format 9's fixture is
/// committed (ADR-0223 §7).
/// </summary>
/// <remarks>
/// These assert the <b>literal</b> version rather than
/// <see cref="FormatLimits.FormatVersion"/>, which is the constant under test;
/// a test written against the constant would follow it wherever it went and
/// prove nothing.
/// </remarks>
[TestClass]
public sealed class CreatedFormatTests : IDisposable
{
    private readonly HostHarness _harness = new();

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    [TestMethod]
    public async Task ARepositoryTheServiceCreates_IsAtTheCreationDefault()
    {
        await _harness.SetupAsync();
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        await _harness.CreateRepositoryAsync();

        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(
            new LocalFileSystemObjectStore(_harness.RepositoryPath), _timeout.Token);

        Assert.AreEqual(
            FormatVersions.ReferenceRuns, descriptor.FormatVersion,
            "a set created today is a format-8 repository, or a file too large for one manifest has nowhere to be backed up");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureRelocatableRecords,
            descriptor.RequiredFeatures,
            "the required feature is what makes a reader that cannot relocate refuse by name (ADR-0014)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureIndexGenerations,
            descriptor.RequiredFeatures,
            "and this one makes a reader that cannot rank by index generation refuse by name (ADR-0096)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureDeltaCheckpoints,
            descriptor.RequiredFeatures,
            "and this one makes a reader that cannot open a checkpoint's deltas refuse by name (ADR-0097)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureFileFlagsAndLinkForms,
            descriptor.RequiredFeatures,
            "and this one makes a reader that cannot read a file's flags or a link's form refuse by name (ADR-0184)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureStandInFailures,
            descriptor.RequiredFeatures,
            "and this one makes a reader that cannot read what stands in a failure's place refuse by name (ADR-0197)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureReferenceRuns,
            descriptor.RequiredFeatures,
            "and this one makes a reader that cannot follow a large file's reference runs refuse by name (ADR-0202)");
    }

    [TestMethod]
    public void TheCreationDefault_IsOneBelowTheLatestThisBuildCanRead_UntilFormatNinesFixtureIsCommitted()
    {
        // The two constants say different things: one what a reader accepts,
        // the other what a writer creates. They diverged here by decision
        // (ADR-0223 §7), and agree again once format 9 is the default.
        Assert.AreEqual((ushort)8, FormatLimits.FormatVersion);
        Assert.AreEqual((ushort)9, FormatLimits.LatestFormatVersion);
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }
}
