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
/// [ADR-0197](../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md),
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md),
/// [ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)).
/// Format 3 was built over two slices and nothing live wrote it: the only
/// opt-in was the CLI's <c>--format-version</c>, and the service created at
/// format 2, so no installation published a Merkle commitment and no peer
/// could be challenged by chunk. A product that can read a format creates at
/// it, and that is format 12 now, which seals a data blob's record keys under
/// one key agreement, and whose folders name the accounts their files' access
/// lists name by number, as format 11's do, and whose records' stored lengths
/// are padded to a Padmé length, as format 10's are
/// ([ADR-0224](../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)).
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
            FormatVersions.BlobSealingAgreements, descriptor.FormatVersion,
            "a set created today is a format-12 repository, or every small file it archives pays a key agreement of its own");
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
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureUnstatedRecordLengths,
            descriptor.RequiredFeatures,
            "and this one makes a reader that would take a header stating no length for damage refuse by name (ADR-0223)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeaturePaddedRecords,
            descriptor.RequiredFeatures,
            "and this one makes a reader that does not know a padded record's profile refuse by name (ADR-0224)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureAccountNames,
            descriptor.RequiredFeatures,
            "and this one makes a reader that would refuse a folder naming accounts as damage refuse by name (ADR-0234)");
        Assert.Contains(
            RepositoryDescriptorCodec.FeatureBlobSealingAgreements,
            descriptor.RequiredFeatures,
            "and this one makes a reader that would open a stamp-12 share by the wrong derivation refuse by name (ADR-0235)");
    }

    [TestMethod]
    public void TheCreationDefault_IsTheLatestThisBuildCanRead() =>
        // The two constants say different things: one what a reader accepts,
        // the other what a writer creates. They agree again since format 12
        // became the default (ADR-0235, Building it, step 2), and the day they
        // diverge again is a decision somebody must take deliberately rather
        // than inherit.
        Assert.AreEqual(FormatLimits.LatestFormatVersion, FormatLimits.FormatVersion);

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }
}
