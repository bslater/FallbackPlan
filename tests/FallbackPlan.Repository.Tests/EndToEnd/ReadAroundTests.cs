using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore that meets a record its own store will not serve reads that
/// record from another copy of the same blob (FR-RST-007): a record whose
/// bytes fail their checks, a blob the store holds but will not read, or one
/// it no longer holds, a segment only a file's reference runs name among
/// them (ADR-0202). The other copy passes the same checks as the first,
/// is opened only once every earlier copy has failed, and each copy passed
/// over is named with what was wrong. With every copy failed, the record still
/// fails (FR-RST-005), naming each one tried; and a reader given no other
/// copies reads exactly as it did. A blob the own store does not hold, or
/// stops holding, is asked for once, however many of its records are read.
/// </summary>
/// <remarks>
/// A copy is found by the record's location, and the location does not
/// depend on the store: blobs are immutable and a replica holds them key for
/// key, byte for byte, so the same record sits at the same offset of the same
/// blob wherever that blob is held.
/// </remarks>
[TestClass]
public sealed class ReadAroundTests : ArchiveTestHarness
{
    private const string Own = "the staging archive";

    private const string Sibling = "destination 'spare'";

    private string SpareRoot => Path.Combine(StoreRoot, "..", "spare");

    [TestMethod]
    public async Task ARecordItsOwnStoreHoldsDamaged_IsReadFromTheNextCopy_AndVerifiedThere()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        var victim = RotRecord(StoreRoot, keys, location);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        using (var direct = new RepositoryReader(Repo, keys, spare, Authority))
        {
            direct.UseLocationSource(catalogue.ResolveLocation);
            var sound = await direct.ReadSegmentAsync(segment, CancellationToken.None);
            CollectionAssert.AreEqual(sound.Plaintext, read.Plaintext, "the sibling's verified record must be what was served");
        }

        var around = Assert.ContainsSingle(reader.ReadAround);
        Assert.AreEqual(segment, around.ObjectId);
        Assert.AreEqual(Sibling, around.ReadFrom);
        var passed = Assert.ContainsSingle(around.PassedOver);
        Assert.AreEqual(Own, passed.Source);
        Assert.AreEqual(CopyFault.Damaged, passed.Fault);
        Assert.AreEqual(victim, passed.BlobKey, "the damaged copy is named by the blob it is in, so it can be put right");
    }

    [TestMethod]
    public async Task EveryCopyDamaged_TheRecordStillFails_NamingEachCopyTried()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        RotRecord(StoreRoot, keys, location);
        RotRecord(SpareRoot, keys, location);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.AuthenticationFailed, read.Outcome, "a second bad copy is no reason to call it something else");
        Assert.Contains(Own, read.Detail!, StringComparison.Ordinal);
        Assert.Contains(Sibling, read.Detail!, StringComparison.Ordinal);
        Assert.IsEmpty(reader.ReadAround);
        Assert.HasCount(2, reader.Refusals.Where(refusal => refusal.Fault == CopyFault.Damaged).ToList());
    }

    [TestMethod]
    public async Task AnotherCopy_IsOpenedOnlyWhenTheOwnCopyFails_AndOnlyAsFarAsNeeded()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);

        var spareOpens = 0;
        var farOpens = 0;
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own,
        [
            new CopySource(Sibling, _ =>
            {
                spareOpens++;
                return ValueTask.FromResult<IObjectStore?>(spare);
            }),
            new CopySource("destination 'far'", _ =>
            {
                // A peer, in the service: opening it means dialling it.
                farOpens++;
                return ValueTask.FromResult<IObjectStore?>(spare);
            }),
        ]);

        Assert.AreEqual(RecordReadOutcome.Ok, (await reader.ReadSegmentAsync(segment, CancellationToken.None)).Outcome);
        Assert.AreEqual(0, spareOpens, "a sound own copy opens no other");

        RotRecord(StoreRoot, keys, location);
        Assert.AreEqual(RecordReadOutcome.Ok, (await reader.ReadSegmentAsync(segment, CancellationToken.None)).Outcome);
        Assert.AreEqual(RecordReadOutcome.Ok, (await reader.ReadSegmentAsync(segment, CancellationToken.None)).Outcome);

        Assert.AreEqual(1, spareOpens, "a copy is opened once however many records it serves");
        Assert.AreEqual(0, farOpens, "a copy past the one that served is never opened");
    }

    [TestMethod]
    public async Task AnOwnCopyThatWillNotRead_IsReadAround_AndIsNotCalledDamage()
    {
        // One read cannot tell a bad sector from a device going away, which
        // is why the sweep will not call an unreadable blob damaged
        // (ADR-0035 Amendment 1). A restore reads around it all the same.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        var victim = BlobKey(keys, location, BlobClass.Data);

        using var reader = new RepositoryReader(
            Repo, keys, new UnreadableObjectStore(store, key => key == victim), Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        var passed = Assert.ContainsSingle(Assert.ContainsSingle(reader.ReadAround).PassedOver);
        Assert.AreEqual(CopyFault.Unreadable, passed.Fault);
        Assert.Contains(UnreadableObjectStore.Refusal, passed.Detail, StringComparison.Ordinal);
        Assert.IsEmpty(reader.Refusals.Where(refusal => refusal.Fault == CopyFault.Damaged).ToList());
    }

    [TestMethod]
    public async Task ABlobItsOwnStoreNoLongerHolds_IsReadFromACopyThatDoes_AndIsNoFinding()
    {
        // What a staging trim leaves (ADR-0034 §6): the history's data blobs
        // are gone from staging on purpose, because every destination
        // provably holds them.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        File.Delete(PathOf(StoreRoot, BlobKey(keys, location, BlobClass.Data)));

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        var passed = Assert.ContainsSingle(Assert.ContainsSingle(reader.ReadAround).PassedOver);
        Assert.AreEqual(CopyFault.NotHeld, passed.Fault);
        Assert.IsEmpty(reader.Refusals.Where(refusal => refusal.Fault == CopyFault.Damaged).ToList());
    }

    [TestMethod]
    public async Task AReadPathOverTheCopies_IsNotItselfNamedAmongThoseReadAround()
    {
        // A direct-ship set's own store answers from the first of its
        // destinations holding a blob. It is not one copy but a way of
        // reading them, and every copy it reads is among the others, so the
        // damaged one is named when it is tried in its own right.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        RotRecord(StoreRoot, keys, location);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(ownName: null, [Serve("destination 'vault'", store), Serve(Sibling, spare)]);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        var around = Assert.ContainsSingle(reader.ReadAround);
        Assert.AreEqual(Sibling, around.ReadFrom);
        Assert.AreEqual("destination 'vault'", Assert.ContainsSingle(around.PassedOver).Source);
    }

    [TestMethod]
    public async Task ALocationPointingAtAnotherBlob_IsNotTakenForDamage_AtAnyCopy()
    {
        // The catalogue is a cache, never authoritative. A location naming
        // the wrong blob fails at every copy alike, and each copy's own
        // authenticated footer says why: that blob does not hold the record.
        // Calling that damage would hold a sound destination failed and tell
        // its owner to check a device that is fine.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        var elsewhere = await SegmentInAnotherBlobAsync(plan, catalogue, store, keys, location.BlobId);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(objectId => objectId == segment
            ? location with { BlobId = elsewhere.BlobId, StoreBlobKey = elsewhere.StoreBlobKey }
            : catalogue.ResolveLocation(objectId));
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreNotEqual(RecordReadOutcome.Ok, read.Outcome, "nothing says where the record really is");
        Assert.IsEmpty(
            reader.Refusals.Where(refusal => refusal.Fault == CopyFault.Damaged).ToList(),
            string.Join(" | ", reader.Refusals.Select(refusal => $"{refusal.Source}: {refusal.Fault} {refusal.Detail}")));
    }

    [TestMethod]
    public async Task WithNoOtherCopies_ADamagedRecordFailsExactlyAsItDid()
    {
        // A restore from a named source reads that source alone: a drill of a
        // destination exists to prove that copy restores (ADR-0054), and one
        // that read around its damage would pass it.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        RotRecord(StoreRoot, keys, location);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.AuthenticationFailed, read.Outcome);
        Assert.DoesNotContain("copy", read.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.IsEmpty(reader.ReadAround);
        Assert.IsEmpty(reader.Refusals);
    }

    [TestMethod]
    public async Task ARestoredFileReadAroundDamage_SaysWhereItCameFrom_AndWhatItWasReadAround()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (_, location, path) = await FirstSegmentWithPathAsync(plan, catalogue, store, keys);
        RotRecord(StoreRoot, keys, location);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var output = Path.Combine(SpoolDirectory, "read-around-out");
        var receipt = await RestoreAsync(reader, plan, output);

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        var item = receipt.Items.Single(candidate => candidate.Path == path);
        Assert.AreEqual("restored", item.Outcome);
        Assert.AreEqual(Sibling, Assert.ContainsSingle(item.ReadFrom!));
        Assert.Contains(Own, Assert.ContainsSingle(item.ReadAround!), StringComparison.Ordinal);

        // Every other file came from its own store, and says nothing.
        Assert.IsTrue(receipt.Items.Where(other => other.Path != path).All(other => other.ReadFrom is null && other.ReadAround is null));

        var json = receipt.ToJson();
        Assert.Contains("\"read_from\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"read_around\": [", json, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ARestoredFileOfReferenceRuns_ReadAroundASegmentOnlyItsRunsName_SaysWhereItCameFrom()
    {
        var (plan, catalogue, store, keys, path, segment) = await PublishRunFileAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        RotRecord(StoreRoot, keys, catalogue.ResolveLocation(segment)!);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var receipt = await RestoreAsync(reader, plan, Path.Combine(SpoolDirectory, "read-around-runs-out"));

        // The file's manifest names its runs and none of its segments, and
        // the segment was read from the spare, so the spare is named all
        // the same.
        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        var item = receipt.Items.Single(candidate => candidate.Path == path);
        Assert.AreEqual("restored", item.Outcome);
        Assert.IsNotNull(item.ReadFrom, "the receipt names no copy the file's segments came from");
        Assert.AreEqual(Sibling, Assert.ContainsSingle(item.ReadFrom));
        Assert.Contains(Own, Assert.ContainsSingle(item.ReadAround!), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AFileWhoseBlobsItsOwnStoreNoLongerHolds_NamesTheCopy_AndNothingItWasReadAround()
    {
        // Routine after a staging trim, so nothing to warn about: the receipt
        // says where the bytes came from, and that is all.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        foreach (var blob in Directory.GetFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories))
        {
            File.Delete(blob);
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var receipt = await RestoreAsync(reader, plan, Path.Combine(SpoolDirectory, "trimmed-out"));

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        var files = receipt.Items.Where(item => item.Bytes > 0).ToList();
        Assert.IsNotEmpty(files);
        Assert.IsTrue(files.All(item => item.ReadFrom is [Sibling]), "every file's content came from the sibling");
        Assert.IsTrue(files.All(item => item.ReadAround is null), "a blob that was never there to be damaged is nothing to warn about");
    }

    [TestMethod]
    public async Task ARunThatReadsAround_SaysHowManyBlobsAndBytesItReadFromEachCopy()
    {
        // ADR-0075 Amendment 4: what the run read from each other copy,
        // measured where it was read. The blobs are those the copy served a
        // record from; the bytes are every byte its store gave the run.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = new CountingObjectStore(await MirrorAsync(store, SpareRoot));
        var data = Directory.GetFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories);
        foreach (var blob in data)
        {
            File.Delete(blob);
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var receipt = await RestoreAsync(reader, plan, Path.Combine(SpoolDirectory, "served-out"));

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        var served = Assert.ContainsSingle(reader.CopiesRead);
        Assert.AreEqual(Sibling, served.Copy);
        Assert.AreEqual(data.Length, served.Blobs, "every data blob, and nothing staging still holds");
        Assert.IsGreaterThan(0L, spare.BytesRead, "the premise: the run read the sibling");
        Assert.AreEqual((ulong)spare.BytesRead, served.Bytes, "every byte the sibling gave the run, as its store counts them");
    }

    [TestMethod]
    public async Task ACopyPassedOverForDamage_IsNotNamedAmongThoseTheRunReadFrom()
    {
        // A copy the run asked and whose record failed its checks served it
        // nothing; the copy that did is named, with the one blob it served.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var later = new CountingObjectStore(await MirrorAsync(store, Path.Combine(SpoolDirectory, "later")));
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        RotRecord(StoreRoot, keys, location);
        RotRecord(SpareRoot, keys, location);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare), Serve("destination 'later'", later)]);

        Assert.AreEqual(RecordReadOutcome.Ok, (await reader.ReadSegmentAsync(segment, CancellationToken.None)).Outcome);

        var served = Assert.ContainsSingle(reader.CopiesRead);
        Assert.AreEqual("destination 'later'", served.Copy);
        Assert.AreEqual(1, served.Blobs);
        Assert.AreEqual((ulong)later.BytesRead, served.Bytes);
    }

    [TestMethod]
    public async Task ARecordACopyServesThroughItsFooter_CountsTheBlobItCameFrom()
    {
        // A location the catalogue holds wrong within the right blob: the
        // copy's own footer finds the record, and that copy served it.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (segment, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        foreach (var blob in Directory.GetFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories))
        {
            File.Delete(blob);
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(objectId => objectId == segment
            ? location with { PhysicalOffset = location.PhysicalOffset + 1 }
            : catalogue.ResolveLocation(objectId));
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);

        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        var served = Assert.ContainsSingle(reader.CopiesRead);
        Assert.AreEqual(Sibling, served.Copy);
        Assert.AreEqual(1, served.Blobs);
    }

    [TestMethod]
    public async Task ARunItsOwnStoreServesWhole_SaysItReadFromNoOtherCopy()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var receipt = await RestoreAsync(reader, plan, Path.Combine(SpoolDirectory, "whole-out"));

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        Assert.IsEmpty(reader.CopiesRead);
    }

    [TestMethod]
    public async Task APlanWhoseBlobsItsOwnStoreNoLongerHolds_CallsNothingMissing_WhenAnotherCopyHoldsThem()
    {
        // The plan answers for the run it plans (FR-RST-003): a run that will
        // read what staging trimmed from a destination must not be announced
        // as one whose files will fail.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        foreach (var blob in Directory.GetFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories))
        {
            File.Delete(blob);
        }

        var alone = await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None);
        Assert.IsNotEmpty(alone.Missing, "the control: its own store cannot serve the plan");

        var withCopies = await RestoreBlobSet.ResolveAsync(
            catalogue, plan, store, [Serve(Sibling, spare)], Repo, keys, CancellationToken.None);
        Assert.IsEmpty(withCopies.Missing, string.Join(", ", withCopies.Missing));
    }

    [TestMethod]
    public async Task APlanThatReadsAround_NamesEachCopyItReadsFrom_WithTheBlobsThatCopyServes()
    {
        // FR-RST-003's replicas: the data blobs staging no longer holds come
        // from the first copy that holds them, and the metadata blobs it still
        // holds from staging itself. A later copy holding them too serves
        // none, because the run never asks it.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var later = await MirrorAsync(store, Path.Combine(SpoolDirectory, "later"));
        var data = Directory.GetFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories);
        foreach (var blob in data)
        {
            File.Delete(blob);
        }

        var probed = await RestoreBlobSet.ResolveAsync(
            catalogue, plan, store, [Serve(Sibling, spare), Serve("later", later)], Repo, keys, CancellationToken.None);

        var served = Assert.ContainsSingle(probed.ReadFrom);
        Assert.AreEqual(Sibling, served.Copy);
        Assert.AreEqual(data.Length, served.Blobs, "every data blob the plan needs, and nothing staging still holds");
        Assert.IsGreaterThan(data.Length, probed.Blobs.Count, "the metadata blobs come from staging");
    }

    [TestMethod]
    public async Task APlanThatReadsAround_SaysHowManyBytesEachCopyServes_OfTheSameReadFigure()
    {
        // ADR-0075 Amendment 3: the plan's read figure is split by copy. The
        // whole is the same wherever the blobs are read from, and what staging
        // alone still serves is what the plan reads with no other copy.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var whole = await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None);
        foreach (var blob in Directory.GetFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories))
        {
            File.Delete(blob);
        }

        var stagingAlone = await RestoreBlobSet.ResolveAsync(catalogue, plan, store, Repo, keys, CancellationToken.None);
        var probed = await RestoreBlobSet.ResolveAsync(
            catalogue, plan, store, [Serve(Sibling, spare)], Repo, keys, CancellationToken.None);

        Assert.AreEqual(whole.ReadBytes, probed.ReadBytes, "the read figure does not move with the copy that serves it");
        var served = Assert.ContainsSingle(probed.ReadFrom);
        Assert.IsGreaterThan(0UL, stagingAlone.ReadBytes, "the premise: staging still serves the metadata");
        Assert.AreEqual(whole.ReadBytes - stagingAlone.ReadBytes, served.ReadBytes, "the copy serves the rest, to the byte");
    }

    [TestMethod]
    public async Task APlanWhoseOwnStoreHoldsEverything_NamesNoOtherCopy()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);

        var probed = await RestoreBlobSet.ResolveAsync(
            catalogue, plan, store, [Serve(Sibling, spare)], Repo, keys, CancellationToken.None);

        Assert.IsEmpty(probed.ReadFrom);
    }

    [TestMethod]
    public async Task ABlobItsOwnStoreDoesNotHold_IsAskedForOnce_HoweverManyOfItsRecordsTheRunReads()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var lost = new HashSet<string>(StringComparer.Ordinal);
        foreach (var blob in Directory.GetFiles(Path.Combine(StoreRoot, "blobs", "data"), "*", SearchOption.AllDirectories))
        {
            lost.Add(BlobPart(Path.GetRelativePath(StoreRoot, blob).Replace(Path.DirectorySeparatorChar, '/')));
            File.Delete(blob);
        }

        var counted = new CountingObjectStore(store);
        using var reader = new RepositoryReader(Repo, keys, counted, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);

        var receipt = await RestoreAsync(reader, plan, Path.Combine(SpoolDirectory, "asked-once"));

        Assert.AreEqual(RestoreOutcome.Complete, receipt.Outcome);
        Assert.IsGreaterThan(lost.Count, reader.ReadAround.Count, "the premise: more records read around than blobs lost");
        var asked = counted.MetadataKeys.Where(key => lost.Contains(BlobPart(key))).ToList();
        Assert.IsLessThanOrEqualTo(
            2 * lost.Count, asked.Count,
            $"{asked.Count} asks of the own store for {lost.Count} blobs it does not hold, over {reader.ReadAround.Count} records read around");
        Assert.IsTrue(asked.GroupBy(key => key).All(key => key.Count() == 1), "no key of a blob the store lacks is asked for twice");
    }

    [TestMethod]
    public async Task ABlobThatGoesFromItsOwnStoreDuringARun_IsNotAskedForAgain_AtTheRecordsAfter()
    {
        // What the collector converging beside a restore leaves (ADR-0172
        // Amendment 1): the store held the blob when the run first read it.
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var spare = await MirrorAsync(store, SpareRoot);
        var (_, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        var segments = await SegmentsInAsync(plan, catalogue, store, keys, location.BlobId);
        Assert.IsGreaterThan(2, segments.Count, "the fixture must put three segments or more in one blob");
        var gone = BlobKey(keys, location, BlobClass.Data);

        var counted = new CountingObjectStore(store);
        using var reader = new RepositoryReader(Repo, keys, counted, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        reader.UseOtherCopies(Own, [Serve(Sibling, spare)]);
        var first = await reader.ReadSegmentAsync(segments[0], CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, first.Outcome, first.Detail);
        Assert.IsEmpty(reader.ReadAround);

        File.Delete(PathOf(StoreRoot, gone));
        var before = counted.MetadataKeys.Count;
        foreach (var segment in segments.Skip(1))
        {
            var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);
        }

        Assert.HasCount(segments.Count - 1, reader.ReadAround);
        Assert.IsTrue(
            reader.ReadAround.All(around => around.PassedOver.All(passed => passed.Fault == CopyFault.NotHeld)),
            "a blob that went is not held, and never damage");
        var asked = counted.MetadataKeys.Skip(before).Where(key => BlobPart(key) == BlobPart(gone)).ToList();
        Assert.IsLessThanOrEqualTo(
            1, asked.Count,
            $"{asked.Count} asks of the own store for a blob gone, over {segments.Count - 1} records read after it went");
    }

    [TestMethod]
    public async Task WithNoOtherCopies_EachRecordOfABlobItsOwnStoreDoesNotHold_FailsAsNotHeld_AskingOnce()
    {
        var (plan, catalogue, store, keys) = await PublishAsync();
        using var held = keys;
        using var _ = catalogue;
        var (_, location) = await FirstSegmentAsync(plan, catalogue, store, keys);
        var segments = await SegmentsInAsync(plan, catalogue, store, keys, location.BlobId);
        Assert.IsGreaterThan(2, segments.Count, "the fixture must put three segments or more in one blob");
        var lost = BlobKey(keys, location, BlobClass.Data);
        File.Delete(PathOf(StoreRoot, lost));

        var counted = new CountingObjectStore(store);
        using var reader = new RepositoryReader(Repo, keys, counted, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        foreach (var segment in segments)
        {
            var read = await reader.ReadSegmentAsync(segment, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.NotHeld, read.Outcome, read.Detail);
            Assert.Contains(location.BlobId.ToString(), read.Detail!, StringComparison.Ordinal);
        }

        var asked = counted.MetadataKeys.Where(key => BlobPart(key) == BlobPart(lost)).ToList();
        Assert.IsLessThanOrEqualTo(2, asked.Count, $"{asked.Count} asks for one blob over {segments.Count} records");
    }

    private static CopySource Serve(string name, IObjectStore store) =>
        new(name, _ => ValueTask.FromResult<IObjectStore?>(store));

    private static async Task<RestoreReceipt> RestoreAsync(RepositoryReader reader, RestorePlan plan, string output) =>
        await new RestoreExecutor(reader, RestoreTargetProfile.ForLocalPlatform()).ExecuteAsync(
            plan, output,
            new RestoreExecutionOptions
            {
                DestinationMode = RestoreDestinationMode.InPlace,
                RunId = "read-around-run",
                NowUnixMilliseconds = 1_722_700_000_000,
            },
            CancellationToken.None);

    /// <summary>
    /// Four incompressible files with their catalogue, so the records land
    /// across several data blobs and every file has segments of its own.
    /// </summary>
    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, LocalFileSystemObjectStore Store, RepositoryKeySet Keys)>
        PublishAsync()
    {
        var source = new FakeFileSystemSource();
        for (var index = 0; index < 4; index++)
        {
            var content = new byte[200_000];
            new Random(90 + index).NextBytes(content);
            source.AddFile($"data/file-{index}.bin", content, fileId: (ulong)(9_400 + index));
        }

        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "catalogue-read-around.db"), Repo);
        var spool = Path.Combine(SpoolDirectory, "read-around");
        Directory.CreateDirectory(spool);
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool, FormatVersions.SealedDataPlane, observer: null, catalogue)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat((byte)0xEA, 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "read-around-tests/1.0",
                },
                CancellationToken.None);

        var plan = RestorePlanner.Plan(
            catalogue, Enumerable.Repeat((byte)0xEA, 16).ToArray(), string.Empty,
            RestoreTargetProfile.ForLocalPlatform());
        return (plan, catalogue, store, keys);
    }

    /// <summary>
    /// A format-8 snapshot of one file of 280,000 pieces, one-byte stretches
    /// of data with a hole after each, so its manifest lists two reference
    /// runs and names none of its segments; the first segment its first run
    /// names, and the file's path.
    /// </summary>
    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, LocalFileSystemObjectStore Store, RepositoryKeySet Keys, string Path, ObjectId Segment)>
        PublishRunFileAsync()
    {
        const int stretches = 140_000;
        var content = new byte[stretches * 2];
        for (var stretch = 0; stretch < stretches; stretch++)
        {
            content[stretch * 2] = (byte)(1 + (stretch % 251));
        }

        var source = new FakeFileSystemSource();
        source.AddNode(new FakeFileSystemSource.Node
        {
            RelativePath = "data/runs.bin",
            Content = content,
            Identity = new ScanIdentity(Device: 7, FileId: 9_500, LinkCount: 1),
            Metadata = new EntryMetadata { ModifiedAt = 1_722_000_000_000, PosixMode = 0x1A4 },
            SparseExtents = [.. Enumerable.Range(0, stretches).Select(hole => new SparseExtent((ulong)((hole * 2) + 1), 1))],
        });

        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "catalogue-read-around-runs.db"), Repo);
        var spool = Path.Combine(SpoolDirectory, "read-around-runs");
        Directory.CreateDirectory(spool);
        var published = await new PublicationOrchestrator(
                SmallBlobPolicy with { BlobWriteProfile = BlobWriteProfile.LocalDefault }, Repo, Writer, KeyGeneration.Zero,
                keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool, FormatVersions.ReferenceRuns, observer: null, catalogue)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat((byte)0xEB, 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "read-around-tests/1.0",
                },
                CancellationToken.None);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        var manifest = Assert.ContainsSingle(await FilesOfAsync(reader, published.RootTreeObjectId)).Manifest;
        Assert.HasCount(2, manifest.ReferenceRuns);
        Assert.IsEmpty(manifest.SegmentReferences);
        var run = await reader.ReadReferenceRunAsync(manifest.ReferenceRuns[0], CancellationToken.None);
        var segment = ReferenceRunCodec.Decode(run!.Value).SegmentReferences[0].ObjectId;

        var plan = RestorePlanner.Plan(
            catalogue, Enumerable.Repeat((byte)0xEB, 16).ToArray(), string.Empty,
            RestoreTargetProfile.ForLocalPlatform());
        return (plan, catalogue, store, keys, "data/runs.bin", segment);
    }

    private static async Task<(ObjectId Segment, Repository.Catalogue.ResolvedLocation Location)> FirstSegmentAsync(
        RestorePlan plan, CatalogueDb catalogue, IObjectStore store, RepositoryKeySet keys)
    {
        var (segment, location, _) = await FirstSegmentWithPathAsync(plan, catalogue, store, keys);
        return (segment, location);
    }

    /// <summary>The first segment of the plan's first file, where it sits, and the file's path.</summary>
    private static async Task<(ObjectId Segment, Repository.Catalogue.ResolvedLocation Location, string Path)>
        FirstSegmentWithPathAsync(RestorePlan plan, CatalogueDb catalogue, IObjectStore store, RepositoryKeySet keys)
    {
        var item = plan.Items.First(entry => entry.Kind == EntryKind.File);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        var read = await reader.ReadSegmentAsync(item.ObjectId, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, read.Detail);

        var segment = FileVersionManifestCodec.Decode(read.Plaintext!).SegmentReferences[0].ObjectId;
        return (segment, catalogue.ResolveLocation(segment)!, item.Path);
    }

    /// <summary>Where a segment of some file sits, in a blob other than <paramref name="not"/>.</summary>
    private static async Task<Repository.Catalogue.ResolvedLocation> SegmentInAnotherBlobAsync(
        RestorePlan plan, CatalogueDb catalogue, IObjectStore store, RepositoryKeySet keys, BlobId not)
    {
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        foreach (var item in plan.Items.Where(entry => entry.Kind == EntryKind.File))
        {
            var read = await reader.ReadSegmentAsync(item.ObjectId, CancellationToken.None);
            foreach (var reference in FileVersionManifestCodec.Decode(read.Plaintext!).SegmentReferences)
            {
                if (catalogue.ResolveLocation(reference.ObjectId) is { } located && !located.BlobId.Equals(not))
                {
                    return located;
                }
            }
        }

        Assert.Fail("the fixture must spread its segments across more than one data blob");
        return null!;
    }

    /// <summary>Every segment of the plan's files that the catalogue places in <paramref name="blob"/>, in plan order.</summary>
    private static async Task<List<ObjectId>> SegmentsInAsync(
        RestorePlan plan, CatalogueDb catalogue, IObjectStore store, RepositoryKeySet keys, BlobId blob)
    {
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        reader.UseLocationSource(catalogue.ResolveLocation);
        var segments = new List<ObjectId>();
        foreach (var item in plan.Items.Where(entry => entry.Kind == EntryKind.File))
        {
            var read = await reader.ReadSegmentAsync(item.ObjectId, CancellationToken.None);
            segments.AddRange(FileVersionManifestCodec.Decode(read.Plaintext!).SegmentReferences
                .Select(reference => reference.ObjectId)
                .Where(segment => catalogue.ResolveLocation(segment) is { } located && located.BlobId.Equals(blob))
                .Distinct());
        }

        return segments;
    }

    /// <summary>What a blob's store key says after its class, the same for either class's key.</summary>
    private static string BlobPart(string key) => key[(key.IndexOf('/', "blobs/".Length) + 1)..];

    private static string BlobKey(RepositoryKeySet keys, Repository.Catalogue.ResolvedLocation location, BlobClass blobClass)
    {
        using var deriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
        return BlobStoreKeys.ForBlob(blobClass, location.StoreBlobKey ?? deriver.Derive(location.BlobId)).Value;
    }

    private static string PathOf(string root, string key) =>
        Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Flips one byte inside the record's ciphertext in the store at
    /// <paramref name="root"/> alone, where its tag will catch it.
    /// </summary>
    /// <returns>The damaged blob's store key.</returns>
    private static string RotRecord(string root, RepositoryKeySet keys, Repository.Catalogue.ResolvedLocation location)
    {
        var key = BlobKey(keys, location, BlobClass.Data);
        using var file = File.Open(PathOf(root, key), FileMode.Open, FileAccess.ReadWrite);
        file.Seek((long)location.PhysicalOffset + RecordHeader.Length + 4, SeekOrigin.Begin);
        var original = file.ReadByte();
        file.Seek(-1, SeekOrigin.Current);
        file.WriteByte((byte)(original ^ 0xFF));
        return key;
    }

    private static async Task<LocalFileSystemObjectStore> MirrorAsync(LocalFileSystemObjectStore from, string root)
    {
        Directory.CreateDirectory(root);
        var mirror = new LocalFileSystemObjectStore(root);
        await foreach (var entry in from.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None))
        {
            using var read = await from.OpenReadAsync(entry.Key, range: null, CancellationToken.None);
            var bytes = new byte[entry.Length];
            await read.Content!.ReadExactlyAsync(bytes, CancellationToken.None);
            await mirror.PutAsync(
                entry.Key,
                _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false)),
                PutConditions.None,
                CancellationToken.None);
        }

        return mirror;
    }
}
