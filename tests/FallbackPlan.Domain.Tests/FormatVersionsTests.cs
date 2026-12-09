namespace FallbackPlan.Domain.Tests;

/// <summary>
/// The questions code asks of a format version (NFR-COMP-004, FR-MAN-015;
/// specification 00 §5; ADR-0096, ADR-0097). Format 4 changes the index
/// delta and nothing else: it ranks entries by an index generation, and its
/// records and blobs are format 3's byte for byte. Format 5 adds a
/// checkpoint that carries deltas verbatim and changes nothing else. Format 6
/// adds two manifest keys, a file's flags and a link's form, and keeps
/// format 5's index and format 3's blobs (ADR-0184). Format 7 adds a key
/// to a capture failure, saying what stands in its place, and keeps format
/// 6's manifests, format 5's index and format 3's blobs (ADR-0197). Format 8
/// adds a large file's reference runs, an object and a manifest key, and keeps
/// everything format 7 wrote (ADR-0202). Format 9 stops a record's cleartext
/// header stating the plaintext length of what it holds, and stamps its
/// containers 9 because the stamp is associated data and the header rule
/// follows it (ADR-0223). Format 10 pads every record a writer frames and
/// keeps format 9's containers (ADR-0224). Format 11 lets a tree manifest
/// name, in key 6, the accounts its entries' access lists name by number,
/// and keeps everything format 10 wrote; it is the format this build
/// creates (ADR-0234). Format 12 seals a data blob's record keys under one
/// key agreement, each record's wrapping key derived with its object, and
/// stamps its data blobs 12 because which derivation a share takes is the
/// container's to say; its metadata blobs keep stamp 9, whose records seal
/// no key. This build reads and writes it and still creates format 11
/// (ADR-0235). A
/// version above the newest this build knows is never written (NFR-COMP-003;
/// specification 11 §5.3): what such a repository's objects must carry is the
/// newer build's to say.
/// </summary>
[TestClass]
public sealed class FormatVersionsTests
{
    [TestMethod]
    public void FormatFour_HasIndexGenerations_AndNoEarlierFormatDoes()
    {
        Assert.IsTrue(FormatVersions.HasIndexGenerations(FormatVersions.IndexGenerations));
        Assert.IsFalse(FormatVersions.HasIndexGenerations(FormatVersions.RelocatableRecords));
        Assert.IsFalse(FormatVersions.HasIndexGenerations(FormatVersions.SealedDataPlane));
    }

    [TestMethod]
    public void FormatFour_KeepsFormatThreesRecordsAndBlobs()
    {
        // A format-4 repository's blobs are stamped 3, because nothing in a
        // blob changed. A stamp of 4 would make every blob unreadable to a
        // format-3 reader for no reason, and the stamp is associated data.
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.IndexGenerations));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.IndexGenerations, dataClass: true));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.IndexGenerations, dataClass: false));
    }

    [TestMethod]
    public void FormatFive_HasDeltaCheckpoints_AndNoEarlierFormatDoes()
    {
        Assert.AreEqual((ushort)5, FormatVersions.DeltaCheckpoints);
        Assert.IsTrue(FormatVersions.HasDeltaCheckpoints(FormatVersions.DeltaCheckpoints));
        Assert.IsFalse(FormatVersions.HasDeltaCheckpoints(FormatVersions.IndexGenerations));
        Assert.IsFalse(FormatVersions.HasDeltaCheckpoints(FormatVersions.RelocatableRecords));
    }

    [TestMethod]
    public void FormatFive_KeepsFormatFoursDeltasAndFormatThreesBlobs()
    {
        // Format 5 adds a checkpoint that carries deltas and changes nothing
        // they or the blobs carry (ADR-0097).
        Assert.IsTrue(FormatVersions.HasIndexGenerations(FormatVersions.DeltaCheckpoints));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.DeltaCheckpoints));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.DeltaCheckpoints, dataClass: true));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.DeltaCheckpoints, dataClass: false));
    }

    [TestMethod]
    public void FormatSix_HasFileFlagsAndLinkForms_AndNoEarlierFormatDoes()
    {
        Assert.AreEqual((ushort)6, FormatVersions.FileFlagsAndLinkForms);
        Assert.IsTrue(FormatVersions.HasFileFlagsAndLinkForms(FormatVersions.FileFlagsAndLinkForms));
        Assert.IsFalse(FormatVersions.HasFileFlagsAndLinkForms(FormatVersions.DeltaCheckpoints));
        Assert.IsFalse(FormatVersions.HasFileFlagsAndLinkForms(FormatVersions.RelocatableRecords));
    }

    [TestMethod]
    public void FormatSix_KeepsFormatFivesIndexAndFormatThreesBlobs()
    {
        // Format 6 adds two keys a manifest may carry and changes nothing a
        // delta, a checkpoint or a blob's container carries (ADR-0184).
        Assert.IsTrue(FormatVersions.HasDeltaCheckpoints(FormatVersions.FileFlagsAndLinkForms));
        Assert.IsTrue(FormatVersions.HasIndexGenerations(FormatVersions.FileFlagsAndLinkForms));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.FileFlagsAndLinkForms));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.FileFlagsAndLinkForms, dataClass: true));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.FileFlagsAndLinkForms, dataClass: false));
    }

    [TestMethod]
    public void FormatSeven_HasStandInFailures_AndNoEarlierFormatDoes()
    {
        Assert.AreEqual((ushort)7, FormatVersions.StandInFailures);
        Assert.IsTrue(FormatVersions.HasStandInFailures(FormatVersions.StandInFailures));
        Assert.IsFalse(FormatVersions.HasStandInFailures(FormatVersions.FileFlagsAndLinkForms));
        Assert.IsFalse(FormatVersions.HasStandInFailures(FormatVersions.RelocatableRecords));
    }

    [TestMethod]
    public void FormatSeven_KeepsFormatSixsManifestsFormatFivesIndexAndFormatThreesBlobs()
    {
        // Format 7 adds a key a failure may carry and changes nothing a
        // manifest, a delta, a checkpoint or a blob's container carries
        // (ADR-0197).
        Assert.IsTrue(FormatVersions.HasFileFlagsAndLinkForms(FormatVersions.StandInFailures));
        Assert.IsTrue(FormatVersions.HasDeltaCheckpoints(FormatVersions.StandInFailures));
        Assert.IsTrue(FormatVersions.HasIndexGenerations(FormatVersions.StandInFailures));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.StandInFailures));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.StandInFailures, dataClass: true));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.StandInFailures, dataClass: false));
    }

    [TestMethod]
    public void FormatEight_HasReferenceRuns_AndNoEarlierFormatDoes()
    {
        Assert.AreEqual((ushort)8, FormatVersions.ReferenceRuns);
        Assert.IsTrue(FormatVersions.HasReferenceRuns(FormatVersions.ReferenceRuns));
        Assert.IsFalse(FormatVersions.HasReferenceRuns(FormatVersions.StandInFailures));
        Assert.IsFalse(FormatVersions.HasReferenceRuns(FormatVersions.RelocatableRecords));
    }

    [TestMethod]
    public void FormatEight_KeepsFormatSevensFailuresFormatSixsManifestsFormatFivesIndexAndFormatThreesBlobs()
    {
        // Format 8 adds an object and a manifest key, a large file's runs
        // (ADR-0202), and changes nothing an earlier format wrote.
        Assert.IsTrue(FormatVersions.HasStandInFailures(FormatVersions.ReferenceRuns));
        Assert.IsTrue(FormatVersions.HasFileFlagsAndLinkForms(FormatVersions.ReferenceRuns));
        Assert.IsTrue(FormatVersions.HasDeltaCheckpoints(FormatVersions.ReferenceRuns));
        Assert.IsTrue(FormatVersions.HasIndexGenerations(FormatVersions.ReferenceRuns));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.ReferenceRuns));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.ReferenceRuns, dataClass: true));
        Assert.AreEqual(
            FormatVersions.RelocatableRecords, FormatVersions.ContainerVersion(FormatVersions.ReferenceRuns, dataClass: false));
    }

    [TestMethod]
    public void FormatNine_HasUnstatedRecordLengths_AndNoEarlierFormatDoes()
    {
        Assert.AreEqual((ushort)9, FormatVersions.UnstatedRecordLengths);
        Assert.IsTrue(FormatVersions.HasUnstatedRecordLengths(FormatVersions.UnstatedRecordLengths));
        Assert.IsFalse(FormatVersions.HasUnstatedRecordLengths(FormatVersions.ReferenceRuns));
        Assert.IsFalse(FormatVersions.HasUnstatedRecordLengths(FormatVersions.RelocatableRecords));
        Assert.IsFalse(FormatVersions.HasUnstatedRecordLengths(FormatVersions.Symmetric));
    }

    [TestMethod]
    public void FormatNine_StampsItsContainersNine_AndKeepsEverythingElseFormatEightWrote()
    {
        // The one format since 3 whose change is to a blob. Its containers
        // carry 9, because the stamp is associated data: a record sealed in
        // one cannot be presented as format 3's, where its header would be
        // read under the other rule (ADR-0223).
        Assert.IsTrue(FormatVersions.HasReferenceRuns(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.HasStandInFailures(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.HasFileFlagsAndLinkForms(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.HasDeltaCheckpoints(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.HasIndexGenerations(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.SealsContentPerRecord(FormatVersions.UnstatedRecordLengths, dataClass: true));
        Assert.AreEqual(
            FormatVersions.UnstatedRecordLengths,
            FormatVersions.ContainerVersion(FormatVersions.UnstatedRecordLengths, dataClass: true));
        Assert.AreEqual(
            FormatVersions.UnstatedRecordLengths,
            FormatVersions.ContainerVersion(FormatVersions.UnstatedRecordLengths, dataClass: false));
    }

    [TestMethod]
    public void FormatTen_PadsRecords_AndNoEarlierFormatDoes()
    {
        Assert.AreEqual((ushort)10, FormatVersions.PaddedRecords);
        Assert.IsTrue(FormatVersions.HasPaddedRecords(FormatVersions.PaddedRecords));
        Assert.IsFalse(FormatVersions.HasPaddedRecords(FormatVersions.UnstatedRecordLengths));
        Assert.IsFalse(FormatVersions.HasPaddedRecords(FormatVersions.RelocatableRecords));
        Assert.IsFalse(FormatVersions.HasPaddedRecords(FormatVersions.Symmetric));
    }

    [TestMethod]
    public void FormatTen_KeepsFormatNinesContainers_AndEverythingElseItWrote()
    {
        // Format 10 changes what a writer puts in a record, not how a reader
        // frames one: a padded record says so by its compression profile, so
        // its container is format 9's and a read before the envelope frames
        // it as it frames any other (ADR-0224).
        Assert.IsTrue(FormatVersions.HasUnstatedRecordLengths(FormatVersions.PaddedRecords));
        Assert.IsTrue(FormatVersions.HasReferenceRuns(FormatVersions.PaddedRecords));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.PaddedRecords));
        Assert.IsTrue(FormatVersions.SealsContentPerRecord(FormatVersions.PaddedRecords, dataClass: true));
        Assert.AreEqual(
            FormatVersions.UnstatedRecordLengths,
            FormatVersions.ContainerVersion(FormatVersions.PaddedRecords, dataClass: true));
        Assert.AreEqual(
            FormatVersions.UnstatedRecordLengths,
            FormatVersions.ContainerVersion(FormatVersions.PaddedRecords, dataClass: false));
    }

    [TestMethod]
    public void FormatEleven_NamesAccounts_AndNoEarlierFormatDoes()
    {
        Assert.AreEqual((ushort)11, FormatVersions.AccountNames);
        Assert.IsTrue(FormatVersions.HasAccountNames(FormatVersions.AccountNames));
        Assert.IsFalse(FormatVersions.HasAccountNames(FormatVersions.PaddedRecords));
        Assert.IsFalse(FormatVersions.HasAccountNames(FormatVersions.RelocatableRecords));
        Assert.IsFalse(FormatVersions.HasAccountNames(FormatVersions.Symmetric));
    }

    [TestMethod]
    public void FormatEleven_KeepsFormatTensContainers_AndEverythingElseItWrote()
    {
        // Format 11 adds a key a tree manifest may carry and changes nothing
        // a record, a container or the index carries: its containers are
        // format 10's, stamped 9, and its records are padded (ADR-0234 §5).
        Assert.IsTrue(FormatVersions.HasPaddedRecords(FormatVersions.AccountNames));
        Assert.IsTrue(FormatVersions.HasUnstatedRecordLengths(FormatVersions.AccountNames));
        Assert.IsTrue(FormatVersions.HasReferenceRuns(FormatVersions.AccountNames));
        Assert.IsTrue(FormatVersions.HasFileFlagsAndLinkForms(FormatVersions.AccountNames));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.AccountNames));
        Assert.IsTrue(FormatVersions.SealsContentPerRecord(FormatVersions.AccountNames, dataClass: true));
        Assert.AreEqual(
            FormatVersions.UnstatedRecordLengths,
            FormatVersions.ContainerVersion(FormatVersions.AccountNames, dataClass: true));
        Assert.AreEqual(
            FormatVersions.UnstatedRecordLengths,
            FormatVersions.ContainerVersion(FormatVersions.AccountNames, dataClass: false));
    }

    [TestMethod]
    public void FormatTwelve_SealsABlobsRecordKeysUnderOneAgreement_AndNoEarlierContainerDoes()
    {
        // Asked of a container's stamp: a repository upgraded to 12 still
        // holds stamp-9 data blobs, whose shares each took an agreement of
        // their own (05 §2.2).
        Assert.AreEqual((ushort)12, FormatVersions.BlobSealingAgreements);
        Assert.IsTrue(FormatVersions.HasBlobSealingAgreements(FormatVersions.BlobSealingAgreements));
        Assert.IsFalse(FormatVersions.HasBlobSealingAgreements(FormatVersions.AccountNames));
        Assert.IsFalse(FormatVersions.HasBlobSealingAgreements(FormatVersions.UnstatedRecordLengths));
        Assert.IsFalse(FormatVersions.HasBlobSealingAgreements(FormatVersions.RelocatableRecords));
        Assert.IsFalse(FormatVersions.HasBlobSealingAgreements(FormatVersions.SealedDataPlane));
    }

    [TestMethod]
    public void FormatTwelve_StampsItsDataBlobsTwelve_AndKeepsFormatElevensEverywhereElse()
    {
        // The stamp is associated data, and the share's derivation follows
        // it, so a data blob is stamped 12. A metadata record seals no key,
        // and is format 9's byte for byte, so its blob keeps stamp 9, and a
        // read before its envelope guesses it as it always has (ADR-0235 §4).
        Assert.AreEqual(
            FormatVersions.BlobSealingAgreements,
            FormatVersions.ContainerVersion(FormatVersions.BlobSealingAgreements, dataClass: true));
        Assert.AreEqual(
            FormatVersions.UnstatedRecordLengths,
            FormatVersions.ContainerVersion(FormatVersions.BlobSealingAgreements, dataClass: false));
        Assert.IsTrue(FormatVersions.HasAccountNames(FormatVersions.BlobSealingAgreements));
        Assert.IsTrue(FormatVersions.HasPaddedRecords(FormatVersions.BlobSealingAgreements));
        Assert.IsTrue(FormatVersions.HasUnstatedRecordLengths(FormatVersions.BlobSealingAgreements));
        Assert.IsTrue(FormatVersions.HasRelocatableRecords(FormatVersions.BlobSealingAgreements));
        Assert.IsTrue(FormatVersions.SealsContentPerRecord(FormatVersions.BlobSealingAgreements, dataClass: true));
        Assert.IsFalse(FormatVersions.SealsContentPerBlob(FormatVersions.BlobSealingAgreements, dataClass: true));
    }

    [TestMethod]
    public void ThisBuild_ReadsFormatsTwoToTwelve_AndNothingAfter()
    {
        Assert.IsFalse(FormatVersions.IsReadable(1));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.SealedDataPlane));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.RelocatableRecords));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.IndexGenerations));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.DeltaCheckpoints));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.FileFlagsAndLinkForms));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.StandInFailures));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.ReferenceRuns));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.PaddedRecords));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.AccountNames));
        Assert.IsTrue(FormatVersions.IsReadable(FormatVersions.BlobSealingAgreements));
        Assert.IsFalse(FormatVersions.IsReadable(13));
        Assert.AreEqual((ushort)12, FormatLimits.LatestFormatVersion);
    }

    [TestMethod]
    public void ThisBuild_CreatesFormatEleven_WhileItReadsAndWritesTwelve()
    {
        // Format 12 lands in steps, as formats 9, 10 and 11 did: this build
        // reads and writes it and still creates at 11, so no repository is
        // made at a format the build before cannot read (ADR-0235, Building
        // it).
        Assert.AreEqual(FormatVersions.AccountNames, FormatLimits.FormatVersion);
        Assert.AreEqual(FormatVersions.BlobSealingAgreements, FormatLimits.LatestFormatVersion);
    }

    [TestMethod]
    public void ThisBuild_WritesFormatsTwoToTwelve_AndNothingAfter()
    {
        Assert.IsFalse(FormatVersions.IsWritable(FormatVersions.Symmetric));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.SealedDataPlane));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.RelocatableRecords));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.IndexGenerations));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.DeltaCheckpoints));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.FileFlagsAndLinkForms));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.StandInFailures));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.ReferenceRuns));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.UnstatedRecordLengths));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.PaddedRecords));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.AccountNames));
        Assert.IsTrue(FormatVersions.IsWritable(FormatVersions.BlobSealingAgreements));
        Assert.IsTrue(FormatVersions.IsWritable(FormatLimits.LatestFormatVersion));
        Assert.IsFalse(FormatVersions.IsWritable(FormatLimits.LatestFormatVersion + 1));
    }

    [TestMethod]
    public void ContainerVersion_OfAFormatThisBuildDoesNotKnow_IsRefused()
    {
        // Answering 12 for a format-13 repository, as every version from 3 up
        // once answered 3, would stamp a container this build cannot vouch
        // for into a repository whose rules it has never seen.
        const ushort unknown = FormatLimits.LatestFormatVersion + 1;

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => FormatVersions.ContainerVersion(unknown, dataClass: true));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => FormatVersions.ContainerVersion(unknown, dataClass: false));
    }
}
