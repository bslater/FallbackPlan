using System.Collections.Concurrent;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using Microsoft.Data.Sqlite;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic rebuild cut short resumes where it last committed, rather than
/// from the first blob (FR-MAN-009, NFR-PERF-012; architecture 02 §8.2:
/// scanning must be resumable and locally checkpointed; ADR-0209).
/// </summary>
/// <remarks>
/// <para>
/// A rebuild cut short in its metadata footers lists them again after the
/// last it checkpointed. One cut short in its walk walks again without
/// reading the metadata footers again. One cut short in its data footers
/// neither lists the metadata footers nor walks, and lists the data footers
/// after the last it checkpointed. Each records what a rebuild never cut
/// short records, counts what it counts, and reports missing what it
/// reports missing.
/// </para>
/// <para>
/// A walk cut short resumes too, at the folders it had not committed: a
/// tree is noted as walked once its folders and versions are recorded, and
/// the scan commits what it noted only after the catalogue has committed
/// what that covers (ADR-0209 Amendment 1). So a walk cut partway through a
/// snapshot, or killed with neither file's last transaction committed,
/// records what one never cut short records, and reads less than a walk
/// from the start.
/// </para>
/// <para>
/// What it resumes is bound to the catalogue it was cut short in and to its
/// target. A rebuild for another target, one into a catalogue created since,
/// one into a catalogue a backup or another rebuild has written since, and
/// one into a catalogue that names another scan, each start over, as does
/// one whose scan file will not read or was laid out by an earlier build; a
/// rebuild that finishes leaves nothing to resume.
/// </para>
/// <para>
/// A rebuild locates nothing in the catalogue while it scans: what each
/// footer locates waits in its scan file, and is written into the
/// catalogue in key order once the scan has read every footer it will
/// (ADR-0216). One cut short while it writes them resumes there, neither
/// listing nor walking again, and locates what one never cut short does.
/// </para>
/// <para>
/// Nor does a walk record a file version in the catalogue: each version's
/// row and its contents wait in the scan file as the walk records them, and
/// are written into the catalogue in key order beside the locations
/// (ADR-0218). One cut short while it writes them resumes there too.
/// </para>
/// <para>
/// The suite cuts a walk at one of its reads and garbles a record at the
/// read of it, so the walk here reads each record alone. A run reads a
/// folder's manifests together (ADR-0210), and a cut or a garbled record
/// placed by reads would then be no finer than a folder.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicResumeTests : ArchiveTestHarness
{
    private static readonly byte[] FirstSnapshot = [.. Enumerable.Repeat((byte)0x71, 16)];
    private static readonly byte[] SecondSnapshot = [.. Enumerable.Repeat((byte)0x72, 16)];

    private static CapturePolicy ManyBlobsPolicy { get; } = SmallBlobPolicy with
    {
        BlobWriteProfile = SmallBlobPolicy.BlobWriteProfile with { TargetSizeBytes = 32 * 1024 },
    };

    [TestMethod]
    public async Task ACutInTheDataFooters_ResumesAfterTheLastFooterApplied_NeitherListingTheMetadataNorWalking()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var data = await KeysAsync(store, "blobs/data/");
        Assert.IsGreaterThan(8, data.Count, "the scenario needs several data blobs");
        var (whole, wholeCatalogue) = await RebuildWholeAsync(store, credential);
        using var _whole = wholeCatalogue;

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 6);
        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsFalse(watched.Listed("blobs/meta/"), "the metadata footers were listed again");
        Assert.IsFalse(watched.Listed("snapshots/"), "the snapshots were walked again");
        Assert.AreEqual(data[4], watched.ResumedAfter("blobs/data/"), "the data footers resumed somewhere other than after the fifth");
        Assert.AreEqual(data.Count - 5, watched.Opened("blobs/data/"));
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
    }

    [TestMethod]
    public async Task ACutInTheMetadataFooters_ResumesAfterTheLastFooterApplied()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var metadata = await KeysAsync(store, "blobs/meta/");
        Assert.IsGreaterThan(3, metadata.Count, "the scenario needs several metadata blobs");
        var (whole, wholeCatalogue) = await RebuildWholeAsync(store, credential);
        using var _whole = wholeCatalogue;

        await CutShortAsync(store, credential, "blobs/meta/", cutAt: 3);
        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.AreEqual(metadata[1], watched.ResumedAfter("blobs/meta/"));
        Assert.IsNull(watched.ResumedAfter("blobs/data/"), "the data footers are read from the first");
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
    }

    [TestMethod]
    public async Task ACutInTheWalk_ResumesWithoutListingTheMetadataFootersOrReadingWhatItWalked()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var wholeWatch = new ResumeWatch(store);
        using var wholeCatalogue = Open("whole");
        var whole = await RebuildAsync(wholeWatch, credential, wholeCatalogue);

        // The second snapshot read is the walk's second, so the first has
        // been walked whole and committed when it is cut.
        await CutShortAsync(store, credential, "snapshots/", cutAt: 2);
        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsFalse(watched.Listed("blobs/meta/"), "the metadata footers were listed again");
        Assert.IsTrue(watched.Listed("snapshots/"));
        Assert.IsNull(watched.ResumedAfter("blobs/data/"));
        Assert.IsLessThan(wholeWatch.WalkReads / 2, watched.WalkReads, "the walk read again what it had walked");
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
    }

    [TestMethod]
    public async Task ACutWithinASnapshotsWalk_ResumesAtTheFoldersItHadNotCommitted()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var wholeWatch = new ResumeWatch(store);
        using var wholeCatalogue = Open("whole");
        var whole = await RebuildAsync(wholeWatch, credential, wholeCatalogue);

        // Cut a fifth of the way into the first snapshot's walk, with every
        // row the scan writes allowed a commit of its own: what the walk
        // noted must still wait for the catalogue.
        var cutting = new ResumeWatch(store) { CutInWalkAt = 80 };
        using (var cut = Open("cut"))
        {
            using var rebuilder = new ForensicRebuilder(cutting, Repo, credential) { FootersInFlight = 1, FootersPerCheckpoint = 1, ScanWritesPerCommit = 1, ManifestRunBytes = 0 };
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                rebuilder.RebuildAsync(cut, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
        }

        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsLessThan(wholeWatch.WalkReads, watched.WalkReads, "the walk read again every folder it had walked");
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
    }

    [TestMethod]
    public async Task AResumedWalk_CountsTheFindingsItMetBeforeTheCutOnce_WhereverItWasCut()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        // A metadata blob whose footer will not read is a finding before the
        // walk, and each manifest in it a finding wherever the walk meets it:
        // in folders it had walked whole when it was cut, in the folder it
        // was in, and in a folder of the first snapshot met again in the
        // second.
        var corrupt = (await KeysAsync(store, "blobs/meta/"))[1];
        File.WriteAllBytes(Path.Combine(StoreRoot, corrupt), new byte[new FileInfo(Path.Combine(StoreRoot, corrupt)).Length]);
        var wholeWatch = new ResumeWatch(store);
        using var wholeCatalogue = Open("whole");
        var whole = await RebuildAsync(wholeWatch, credential, wholeCatalogue);
        Assert.IsGreaterThan(1, whole.FindingsRecorded, "the scenario needs findings in the walk");

        for (var cutAt = 15; cutAt < wholeWatch.WalkReads; cutAt += 37)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"cut-{cutAt}");
            var cutting = new ResumeWatch(store) { CutInWalkAt = cutAt };
            using (var cut = Open(name))
            {
                using var rebuilder = new ForensicRebuilder(cutting, Repo, credential) { FootersInFlight = 1, FootersPerCheckpoint = 1, ManifestRunBytes = 0 };
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    rebuilder.RebuildAsync(cut, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
            }

            using var catalogue = Open(name);
            var resumed = await RebuildAsync(store, credential, catalogue);

            Assert.IsTrue(resumed.Resumed);
            Assert.AreEqual(whole.FindingsRecorded, resumed.FindingsRecorded, $"cut at the walk's read {cutAt}");
            CollectionAssert.AreEquivalent(wholeCatalogue.Findings().ToList(), catalogue.Findings().ToList(), $"cut at the walk's read {cutAt}");
        }
    }

    [TestMethod]
    public async Task AFindingMetBeforeTheCut_IsCountedOnce_InTheFolderTheWalkWasIn_AndInOneItHadWalked()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        using var probe = Open("probe");
        await RebuildAsync(store, credential, probe);

        // A file in the middle of d3 whose manifest comes back garbled: one
        // finding, met partway through the folder.
        var file = Assert.ContainsSingle(entry => entry.Path == "d3/f147.bin", probe.ListDirectory(FirstSnapshot, "d3")).ObjectId;
        var garble = await RecordAsync(store, file);
        var wholeWatch = new ResumeWatch(store) { Garble = garble };
        using var wholeCatalogue = Open("whole");
        var whole = await RebuildAsync(wholeWatch, credential, wholeCatalogue);
        Assert.AreEqual(1, whole.FindingsRecorded);

        // Cut two reads later, still in d3; and in the second snapshot, with
        // d3 and the first snapshot walked whole.
        foreach (var cutAt in new[] { wholeWatch.GarbledAt + 2, wholeWatch.WalkReads - 20 })
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"cut-{cutAt}");
            using (var cut = Open(name))
            {
                using var rebuilder = new ForensicRebuilder(new ResumeWatch(store) { Garble = garble, CutInWalkAt = cutAt }, Repo, credential)
                {
                    FootersInFlight = 1,
                    FootersPerCheckpoint = 1,
                    ManifestRunBytes = 0,
                };
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    rebuilder.RebuildAsync(cut, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
            }

            using var catalogue = Open(name);
            var resumed = await RebuildAsync(new ResumeWatch(store) { Garble = garble }, credential, catalogue);

            Assert.IsTrue(resumed.Resumed);
            Assert.AreEqual(1, resumed.FindingsRecorded, $"cut at the walk's read {cutAt}");
            Assert.ContainsSingle(catalogue.Findings());
        }
    }

    [TestMethod]
    public async Task AFolderBothSnapshotsHoldThatWillNotRead_IsOneFinding()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        using var probe = Open("probe");
        await RebuildAsync(store, credential, probe);

        // d1 is unchanged in the second snapshot, so both name its tree, and
        // the walk's read of that tree's record comes back garbled.
        var folder = Assert.ContainsSingle(entry => entry.Path == "d1", probe.ListDirectory(FirstSnapshot, string.Empty)).ObjectId;
        var garbling = new ResumeWatch(store) { Garble = await RecordAsync(store, folder) };
        using var catalogue = Open("unreadable");
        var report = await RebuildAsync(garbling, credential, catalogue);

        Assert.ContainsSingle(finding => finding.Detail == $"The tree manifest {folder} is not present in any metadata blob.", catalogue.Findings());
        Assert.AreEqual(catalogue.Findings().Count, report.FindingsRecorded);
    }

    [TestMethod]
    public async Task AWalkKilledPartway_ResumesFromWhatEachFileHadCommitted()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var wholeWatch = new ResumeWatch(store);
        using var wholeCatalogue = Open("whole");
        var whole = await RebuildAsync(wholeWatch, credential, wholeCatalogue);

        // The second snapshot changed two folders, which its walk reads
        // last. Partway into the second of them, with the first walked whole,
        // the catalogue and the scan are copied as a process killed there
        // would leave them: what each had committed, and nothing of the
        // transactions each had open.
        var killing = new ResumeWatch(store)
        {
            AtWalkRead = (wholeWatch.WalkReads - 20, () =>
            {
                foreach (var suffix in new[] { ".db", ".db-wal", ".db.forensic", ".db.forensic-wal" })
                {
                    File.Copy(Path.Combine(SpoolDirectory, "running" + suffix), Path.Combine(SpoolDirectory, "killed" + suffix));
                }
            }),
        };
        using (var running = Open("running"))
        {
            using var rebuilder = new ForensicRebuilder(killing, Repo, credential) { FootersInFlight = 1, FootersPerCheckpoint = 1, ScanWritesPerCommit = 1, ManifestRunBytes = 0 };
            await rebuilder.RebuildAsync(running, new ForensicTarget.Everything(), CancellationToken.None);
        }

        var watched = new ResumeWatch(store);
        using var catalogue = Open("killed");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsLessThan(wholeWatch.WalkReads, watched.WalkReads, "the walk read again every folder it had walked");
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
    }

    [TestMethod]
    public async Task AResumedRebuild_ReportsMissingWhatOneNeverCutShortReports()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var data = await KeysAsync(store, "blobs/data/");
        foreach (var lost in data.Where((_, index) => index % 3 == 0))
        {
            await store.DeleteAsync(ObjectKey.Parse(lost), DeleteConditions.None, CancellationToken.None);
        }

        // A blob whose footer will not read is a finding the scan meets
        // before it is cut, and the resumed rebuild counts it too.
        var corrupt = (await KeysAsync(store, "blobs/data/"))[1];
        File.WriteAllBytes(Path.Combine(StoreRoot, corrupt), new byte[new FileInfo(Path.Combine(StoreRoot, corrupt)).Length]);

        var (whole, wholeCatalogue) = await RebuildWholeAsync(store, credential);
        using var _whole = wholeCatalogue;
        Assert.IsGreaterThan(0, whole.FindingsRecorded, "the scenario needs content reported missing");

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 4);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(store, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsFalse(resumed.TargetSatisfied);
        Assert.Contains(finding => finding.Kind == DamageKind.CorruptRecord, wholeCatalogue.Findings());
        Assert.DoesNotContain(finding => finding.Kind == DamageKind.CorruptRecord, resumed.Findings);
        Assert.AreEqual(whole.FindingsRecorded, resumed.FindingsRecorded);
        SequenceAssert.AreEqual(wholeCatalogue.Findings(), catalogue.Findings());
    }

    [TestMethod]
    public async Task AMetadataFooterAppliedAgainOnResuming_RecordsWhatOneNeverCutShortRecords()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var metadata = await KeysAsync(store, "blobs/meta/");
        Assert.IsGreaterThan(3, metadata.Count, "the scenario needs several metadata blobs");
        var (whole, wholeCatalogue) = await RebuildWholeAsync(store, credential);
        using var _whole = wholeCatalogue;

        // Two footers to a checkpoint, and the scan's writes committed as it
        // makes them: what it found in the third footer is in its file, and
        // resuming after the second applies the third again.
        await CutShortAsync(store, credential, "blobs/meta/", cutAt: 4, footersPerCheckpoint: 2, scanWritesPerCommit: 1);
        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.AreEqual(metadata[1], watched.ResumedAfter("blobs/meta/"));
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
    }

    [TestMethod]
    public async Task AScanCheckpointsEveryFewFooters_AndResumesAfterTheLastCheckpoint()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var data = await KeysAsync(store, "blobs/data/");

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 7, footersPerCheckpoint: 4);
        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        // Six were applied, and the fourth was the last checkpointed.
        Assert.IsTrue(resumed.Resumed);
        Assert.AreEqual(data[3], watched.ResumedAfter("blobs/data/"));
        Assert.AreEqual(data.Count, resumed.DataBlobsScanned);
    }

    [TestMethod]
    public void AScan_CheckpointsEverySixtyFourFooters_UnlessToldOtherwise_AndRefusesFewerThanOne()
    {
        using var credential = CreateCredential();
        using var rebuilder = new ForensicRebuilder(CreateStore(), Repo, credential);
        Assert.AreEqual(64, rebuilder.FootersPerCheckpoint);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ForensicRebuilder(CreateStore(), Repo, credential) { FootersPerCheckpoint = 0 });
    }

    [TestMethod]
    public async Task ARebuildForAnotherTarget_StartsOver()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 6);
        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        using var rebuilder = new ForensicRebuilder(watched, Repo, credential) { ManifestRunBytes = 0 };
        var targeted = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Snapshot(FirstSnapshot), CancellationToken.None);

        Assert.IsFalse(targeted.Resumed);
        Assert.IsTrue(watched.Listed("blobs/meta/"));
        Assert.IsNull(watched.ResumedAfter("blobs/meta/"));
        Assert.IsTrue(targeted.TargetSatisfied);
    }

    [TestMethod]
    public async Task ARebuildThatFinished_LeavesNothingToResume_AndNothingBesideTheCatalogue()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        using var catalogue = Open("finished");

        var first = await RebuildAsync(store, credential, catalogue);
        var watched = new ResumeWatch(store);
        var second = await RebuildAsync(watched, credential, catalogue);

        Assert.IsFalse(first.Resumed);
        Assert.IsFalse(second.Resumed);
        Assert.IsTrue(watched.Listed("blobs/meta/"));
        Assert.IsNull(watched.ResumedAfter("blobs/meta/"));
        SequenceAssert.AreEqual(
            ["finished.db", "finished.db-shm", "finished.db-wal"],
            Directory.EnumerateFiles(SpoolDirectory, "finished*").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [TestMethod]
    public async Task ACatalogueCreatedSinceTheCut_DoesNotResumeTheScanCutShortIntoTheOneBefore()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var (whole, wholeCatalogue) = await RebuildWholeAsync(store, credential);
        using var _whole = wholeCatalogue;

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 6);
        foreach (var file in new[] { "cut.db", "cut.db-wal", "cut.db-shm" })
        {
            File.Delete(Path.Combine(SpoolDirectory, file));
        }

        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var rebuilt = await RebuildAsync(watched, credential, catalogue);

        Assert.IsFalse(rebuilt.Resumed);
        Assert.IsNull(watched.ResumedAfter("blobs/meta/"));
        AssertSameRebuild(store, whole, wholeCatalogue, rebuilt, catalogue);
    }

    [TestMethod]
    public async Task ACatalogueWrittenSinceTheCut_StartsTheScanOver()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 6);
        using var catalogue = Open("cut");

        // What a backup's publication, or a rebuild finishing, says of the
        // catalogue it wrote.
        catalogue.SetSource("live");
        var watched = new ResumeWatch(store);
        var rebuilt = await RebuildAsync(watched, credential, catalogue);

        Assert.IsFalse(rebuilt.Resumed);
        Assert.IsNull(watched.ResumedAfter("blobs/meta/"));
        Assert.IsTrue(rebuilt.TargetSatisfied);
    }

    [TestMethod]
    public async Task ACatalogueThatNamesAnotherScan_DoesNotResumeTheOneBesideIt()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        // Two rebuilds cut short, each into a catalogue of its own; then the
        // second catalogue takes the first's place, beside the first's scan.
        await CutShortAsync(store, credential, "blobs/data/", cutAt: 6);
        await CutShortAsync(store, credential, "blobs/data/", cutAt: 3, name: "other");
        foreach (var suffix in new[] { ".db-wal", ".db-shm" })
        {
            File.Delete(Path.Combine(SpoolDirectory, "cut" + suffix));
        }

        File.Copy(Path.Combine(SpoolDirectory, "other.db"), Path.Combine(SpoolDirectory, "cut.db"), overwrite: true);

        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var rebuilt = await RebuildAsync(watched, credential, catalogue);

        Assert.IsFalse(rebuilt.Resumed);
        Assert.IsNull(watched.ResumedAfter("blobs/meta/"));
        Assert.IsTrue(rebuilt.TargetSatisfied);
    }

    [TestMethod]
    public async Task AScanFileThatWillNotRead_IsStartedOver()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 6);
        File.WriteAllText(Path.Combine(SpoolDirectory, "cut.db.forensic"), "not a database");
        File.Delete(Path.Combine(SpoolDirectory, "cut.db.forensic-wal"));
        File.Delete(Path.Combine(SpoolDirectory, "cut.db.forensic-shm"));

        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var rebuilt = await RebuildAsync(watched, credential, catalogue);

        Assert.IsFalse(rebuilt.Resumed);
        Assert.IsNull(watched.ResumedAfter("blobs/meta/"));
        Assert.IsTrue(rebuilt.TargetSatisfied);
    }

    [TestMethod]
    public async Task TheFooters_LocateNothingInTheCatalogue_UntilTheScanEnds_ThenEveryRecordByItsBlob()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        long? locatedAsTheWalkBegan = null;
        long? locatedAsTheDataFootersBegan = null;
        var watched = new ResumeWatch(store)
        {
            OnListing = prefix =>
            {
                if (prefix == "snapshots/")
                {
                    locatedAsTheWalkBegan = Located("ordered");
                }
                else if (prefix == "blobs/data/")
                {
                    locatedAsTheDataFootersBegan = Located("ordered");
                }
            },
        };

        using var catalogue = Open("ordered");
        var report = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual(0L, locatedAsTheWalkBegan, "the metadata footers located records in the catalogue as they were read");
        Assert.AreEqual(0L, locatedAsTheDataFootersBegan, "the scan located records in the catalogue before it read the data footers");
        var named = (await EveryRecordByBlobAsync(store))
            .Select(pair => $"{pair.Record} {pair.Blob}")
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.IsGreaterThan(100, named.Count, "the scenario needs a few hundred records");
        SequenceAssert.AreEqual(named, LocatedPairs("ordered"));
    }

    [TestMethod]
    public async Task ACutWhileItWritesItsLocations_ResumesThere_NeitherListingNorWalkingAgain()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var records = (await EveryRecordAsync(store)).Count;
        var (whole, wholeCatalogue) = await RebuildWholeAsync(store, credential);
        using var _whole = wholeCatalogue;

        // A hundred locations to a commit, and the rebuild cut short once it
        // has committed two hundred: the catalogue then holds some of them.
        using (var cut = Open("cut"))
        {
            using var rebuilder = new ForensicRebuilder(store, Repo, credential)
            {
                FootersInFlight = 1,
                FootersPerCheckpoint = 1,
                ManifestRunBytes = 0,
                LocationsPerCommit = 100,
                LocationsCommitted = written =>
                {
                    if (written >= 200)
                    {
                        throw new OperationCanceledException("cut short writing locations");
                    }
                },
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                rebuilder.RebuildAsync(cut, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
        }

        Assert.AreEqual(200L, Located("cut"), "the premise: the cut came part of the way through the locations");
        Assert.IsGreaterThan(200, records, "the premise: there were more locations to write");

        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsFalse(watched.Listed("blobs/meta/"), "the metadata footers were listed again");
        Assert.IsFalse(watched.Listed("snapshots/"), "the snapshots were walked again");
        Assert.IsFalse(watched.Listed("blobs/data/"), "the data footers were listed again");
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
        Assert.AreEqual(Located("whole"), Located("cut"));
    }

    [TestMethod]
    public async Task TheWalk_RecordsNoFileVersionInTheCatalogue_UntilTheScanEnds_ThenEveryOneItWalked()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        long? versionsAsTheDataFootersBegan = null;
        long? contentsAsTheDataFootersBegan = null;
        var watched = new ResumeWatch(store)
        {
            OnListing = prefix =>
            {
                if (prefix == "blobs/data/")
                {
                    versionsAsTheDataFootersBegan = Rows("kept", "file_versions");
                    contentsAsTheDataFootersBegan = Rows("kept", "version_contents");
                }
            },
        };

        using var catalogue = Open("kept");
        var report = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual(0L, versionsAsTheDataFootersBegan, "the walk recorded file versions in the catalogue as it read them");
        Assert.AreEqual(0L, contentsAsTheDataFootersBegan, "the walk recorded versions' contents in the catalogue as it read them");
        var versions = (await EveryRecordOfTypeAsync(store, ObjectType.FileVersionManifest))
            .Select(id => id.ToString())
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.HasCount(400, versions, "the premise: three hundred files, a third of them changed, each version once however many blobs hold it");
        SequenceAssert.AreEqual(versions, Column("kept", "SELECT object_id FROM file_versions"));
        SequenceAssert.AreEqual(versions, Column("kept", "SELECT DISTINCT version_id FROM version_contents"));
    }

    [TestMethod]
    public async Task ACutWhileItWritesItsFileVersions_ResumesThere_NeitherListingNorWalkingAgain()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var (whole, wholeCatalogue) = await RebuildWholeAsync(store, credential);
        using var _whole = wholeCatalogue;

        // Ten versions to a commit, and the rebuild cut short once it has
        // committed twenty: the catalogue then holds some of them.
        using (var cut = Open("cut"))
        {
            using var rebuilder = new ForensicRebuilder(store, Repo, credential)
            {
                FootersInFlight = 1,
                FootersPerCheckpoint = 1,
                ManifestRunBytes = 0,
                VersionsPerCommit = 10,
                VersionsCommitted = written =>
                {
                    if (written >= 20)
                    {
                        throw new OperationCanceledException("cut short writing file versions");
                    }
                },
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                rebuilder.RebuildAsync(cut, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
        }

        Assert.AreEqual(20L, Rows("cut", "file_versions"), "the premise: the cut came part of the way through the versions");

        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var resumed = await RebuildAsync(watched, credential, catalogue);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsFalse(watched.Listed("blobs/meta/"), "the metadata footers were listed again");
        Assert.IsFalse(watched.Listed("snapshots/"), "the snapshots were walked again");
        Assert.IsFalse(watched.Listed("blobs/data/"), "the data footers were listed again");
        AssertSameRebuild(store, whole, wholeCatalogue, resumed, catalogue);
        foreach (var query in new[]
        {
            "SELECT * FROM file_versions ORDER BY object_id",
            "SELECT * FROM version_contents ORDER BY version_id, block",
        })
        {
            CollectionAssert.AreEqual(Column("whole", query), Column("cut", query), query);
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    public async Task AScanFileAnEarlierBuildLaidOut_IsStartedOver(int layout)
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        await CutShortAsync(store, credential, "blobs/data/", cutAt: 6);

        // An earlier build kept where it found a record as its blob alone,
        // and said nothing of its file's layout (ADR-0214); the one after it
        // kept no mark of the versions its walk had read (ADR-0215); and the
        // one after that located each footer's records in the catalogue as it
        // read it, keeping none of them for the end (ADR-0216); and the one
        // after that kept what the walk needed by identifier as it noted it
        // (ADR-0217); and the one after that recorded each file version in
        // the catalogue as the walk read it (ADR-0218); and the one after
        // that kept what the metadata footers found by identifier as each
        // was read (ADR-0219).
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(SpoolDirectory, "cut.db.forensic"),
            Pooling = false,
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = string.Create(CultureInfo.InvariantCulture, $"PRAGMA user_version = {layout};");
            command.ExecuteNonQuery();
        }

        var watched = new ResumeWatch(store);
        using var catalogue = Open("cut");
        var rebuilt = await RebuildAsync(watched, credential, catalogue);

        Assert.IsFalse(rebuilt.Resumed);
        Assert.IsNull(watched.ResumedAfter("blobs/meta/"));
        Assert.IsTrue(rebuilt.TargetSatisfied);
    }

    private static void AssertSameRebuild(
        LocalFileSystemObjectStore store, ForensicReport whole, CatalogueDb wholeCatalogue, ForensicReport resumed, CatalogueDb catalogue)
    {
        Assert.AreEqual(whole.MetadataBlobsScanned, resumed.MetadataBlobsScanned);
        Assert.AreEqual(whole.DataBlobsScanned, resumed.DataBlobsScanned);
        Assert.AreEqual(whole.RecordsIndexed, resumed.RecordsIndexed);
        Assert.AreEqual(whole.TargetSatisfied, resumed.TargetSatisfied);
        Assert.AreEqual(whole.FindingsRecorded, resumed.FindingsRecorded);

        foreach (var objectId in EveryRecordAsync(store).GetAwaiter().GetResult())
        {
            Assert.AreEqual(
                wholeCatalogue.ResolveLocation(objectId)?.BlobId,
                catalogue.ResolveLocation(objectId)?.BlobId,
                $"{objectId} is located differently");
        }

        foreach (var snapshot in new[] { FirstSnapshot, SecondSnapshot })
        {
            var expected = Listing(wholeCatalogue, snapshot);
            Assert.IsNotEmpty(expected);
            SequenceAssert.AreEqual(expected, Listing(catalogue, snapshot));
        }
    }

    private static List<string> Listing(CatalogueDb catalogue, byte[] snapshot)
    {
        List<string> paths = [];
        Queue<string> folders = new([string.Empty]);
        while (folders.TryDequeue(out var folder))
        {
            foreach (var entry in catalogue.ListDirectory(snapshot, folder))
            {
                paths.Add(string.Create(CultureInfo.InvariantCulture, $"{entry.Path} {entry.ObjectId} {entry.LogicalLength}"));
                if (entry.EntryKind == EntryKind.DirectoryPlaceholder)
                {
                    folders.Enqueue(entry.Path);
                }
            }
        }

        return paths;
    }

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    /// <summary>How many locations the catalogue <paramref name="name"/> has committed, read beside its own connection.</summary>
    private long Located(string name)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(SpoolDirectory, name + ".db"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM object_locations;";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>How many rows the catalogue <paramref name="name"/> has committed to <paramref name="table"/>, read beside its own connection.</summary>
    private long Rows(string name, string table) =>
        long.Parse(Column(name, $"SELECT COUNT(*) FROM {table}").Single(), CultureInfo.InvariantCulture);

    /// <summary>
    /// What <paramref name="query"/> reads from the catalogue
    /// <paramref name="name"/> beside its own connection, a row a line, in
    /// order: identifiers as object identifiers are written, other values as
    /// they read.
    /// </summary>
    private List<string> Column(string name, string query)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(SpoolDirectory, name + ".db"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = query + ";";
        using var reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(column => reader.GetValue(column) switch
            {
                byte[] { Length: ObjectId.Size } id => ObjectId.FromBytes(id).ToString(),
                byte[] bytes => Convert.ToHexString(bytes),
                var value => Convert.ToString(value, CultureInfo.InvariantCulture),
            })));
        }

        if (!query.Contains("ORDER BY", StringComparison.Ordinal))
        {
            rows.Sort(StringComparer.Ordinal);
        }

        return rows;
    }

    private async Task<(ForensicReport Report, CatalogueDb Catalogue)> RebuildWholeAsync(
        LocalFileSystemObjectStore store, RepositoryWriteCredential credential)
    {
        var catalogue = Open("whole");
        return (await RebuildAsync(store, credential, catalogue), catalogue);
    }

    private static async Task<ForensicReport> RebuildAsync(IObjectStore store, RepositoryWriteCredential credential, CatalogueDb catalogue)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential) { FootersInFlight = 1, FootersPerCheckpoint = 1, ManifestRunBytes = 0 };
        return await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
    }

    /// <summary>
    /// Rebuilds into the catalogue <paramref name="name"/>, reading one footer at a time,
    /// and cuts the rebuild short as it opens the <paramref name="cutAt"/>th
    /// object under <paramref name="prefix"/>.
    /// </summary>
    private async Task CutShortAsync(
        LocalFileSystemObjectStore store, RepositoryWriteCredential credential, string prefix, int cutAt, int footersPerCheckpoint = 1, string name = "cut", int scanWritesPerCommit = 262_144)
    {
        var cutting = new ResumeWatch(store) { CutAt = (prefix, cutAt) };
        using var catalogue = Open(name);
        using var rebuilder = new ForensicRebuilder(cutting, Repo, credential)
        {
            FootersInFlight = 1, FootersPerCheckpoint = footersPerCheckpoint, ScanWritesPerCommit = scanWritesPerCommit, ManifestRunBytes = 0,
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
    }

    /// <summary>The key of the metadata blob whose footer names <paramref name="record"/>, and where the record starts.</summary>
    private static async Task<(string Key, long Offset)> RecordAsync(LocalFileSystemObjectStore store, ObjectId record)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            foreach (var held in reader.RecordTable.Where(held => held.ObjectId.Equals(record)))
            {
                return (entry.Key.ToString(), (long)held.PhysicalOffset);
            }
        }

        throw new InvalidOperationException($"no metadata blob holds {record}");
    }

    private static async Task<List<string>> KeysAsync(LocalFileSystemObjectStore store, string prefix)
    {
        List<string> keys = [];
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.ToString());
        }

        return keys;
    }

    /// <summary>Every record every blob holds, read from the footers directly.</summary>
    private static async Task<List<ObjectId>> EveryRecordAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var records = new List<ObjectId>();
        foreach (var prefix in new[] { "blobs/meta/", "blobs/data/" })
        {
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
            {
                using var reader = await BlobReader.OpenAsync(
                    store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
                records.AddRange(reader.RecordTable.Select(record => record.ObjectId));
            }
        }

        return records;
    }

    /// <summary>Every record of <paramref name="type"/> every metadata blob holds, read from the footers directly.</summary>
    private static async Task<List<ObjectId>> EveryRecordOfTypeAsync(LocalFileSystemObjectStore store, ObjectType type)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var records = new List<ObjectId>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            records.AddRange(reader.RecordTable.Where(record => record.ObjectType == type).Select(record => record.ObjectId));
        }

        return records;
    }

    /// <summary>
    /// Each record the catalogue <paramref name="name"/> locates and the blob
    /// it locates it in, one line a location, in order.
    /// </summary>
    private List<string> LocatedPairs(string name)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(SpoolDirectory, name + ".db"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT object_id, blob_id FROM located;";
        using var reader = command.ExecuteReader();
        List<string> pairs = [];
        while (reader.Read())
        {
            pairs.Add($"{ObjectId.FromBytes((byte[])reader.GetValue(0))} {BlobId.FromBytes((byte[])reader.GetValue(1))}");
        }

        pairs.Sort(StringComparer.Ordinal);
        return pairs;
    }

    /// <summary>Every record every blob holds, and the blob, read from the footers directly.</summary>
    private static async Task<List<(ObjectId Record, BlobId Blob)>> EveryRecordByBlobAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var records = new List<(ObjectId, BlobId)>();
        foreach (var prefix in new[] { "blobs/meta/", "blobs/data/" })
        {
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
            {
                using var reader = await BlobReader.OpenAsync(
                    store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
                records.AddRange(reader.RecordTable.Select(record => (record.ObjectId, reader.Envelope.BlobId)));
            }
        }

        return records;
    }

    /// <summary>
    /// Publishes two snapshots of three hundred files of a kibibyte each in
    /// six folders, a third of the files changed in the second, into blobs
    /// of 32 KiB, so that each plane is several blobs; then deletes every
    /// index object.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        var credential = CreateCredential();
        var random = new Random(20261202);
        var source = new FakeFileSystemSource();
        for (var file = 0; file < 300; file++)
        {
            var bytes = new byte[1024];
            random.NextBytes(bytes);
            source.AddFile(string.Create(CultureInfo.InvariantCulture, $"d{file % 6}/f{file:D3}.bin"), bytes);
        }

        await PublishAsync(store, keys, credential, source, FirstSnapshot);
        for (var file = 0; file < 300; file += 3)
        {
            var bytes = new byte[1024];
            random.NextBytes(bytes);
            source.AddFile(string.Create(CultureInfo.InvariantCulture, $"d{file % 6}/f{file:D3}.bin"), bytes);
        }

        await PublishAsync(store, keys, credential, source, SecondSnapshot);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return (store, credential);
    }

    private async Task PublishAsync(
        LocalFileSystemObjectStore store, RepositoryKeySet keys, RepositoryWriteCredential credential, FakeFileSystemSource source, byte[] snapshotId)
    {
        var orchestrator = new PublicationOrchestrator(
            ManyBlobsPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);
        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = snapshotId,
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-resume-tests/1.0",
            },
            CancellationToken.None);
    }

    /// <summary>
    /// Passes everything through, and notes each prefix listed and the key it
    /// was resumed after, and each object opened. Told to, it cuts a rebuild
    /// short as it opens the nth object under a prefix.
    /// </summary>
    private sealed class ResumeWatch(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentDictionary<string, string?> _listed = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _opened = new(StringComparer.Ordinal);

        private int _walkReads;

        public (string Prefix, int Count)? CutAt { get; init; }

        /// <summary>Cuts the rebuild short at this read of a metadata blob once the snapshots are listed.</summary>
        public int? CutInWalkAt { get; init; }

        /// <summary>Does something, once, at this read of a metadata blob once the snapshots are listed.</summary>
        public (int Read, Action Act)? AtWalkRead { get; init; }

        /// <summary>Does something as each prefix is first listed, before the listing begins.</summary>
        public Action<string>? OnListing { get; init; }

        /// <summary>A read the walk makes starting here in this object comes back with a byte flipped.</summary>
        public (string Key, long Offset)? Garble { get; init; }

        /// <summary>Which of the walk's reads came back garbled, the last if more than one.</summary>
        public int GarbledAt { get; private set; }

        /// <summary>How many times a metadata blob was read once the snapshots were listed: what the walk read.</summary>
        public int WalkReads => Volatile.Read(ref _walkReads);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public bool Listed(string prefix) => _listed.ContainsKey(prefix);

        public string? ResumedAfter(string prefix) => _listed.TryGetValue(prefix, out var after) ? after : null;

        public int Opened(string prefix) => _opened.Keys.Count(key => key.StartsWith(prefix, StringComparison.Ordinal));

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var name = key.ToString();
            if (Listed("snapshots/") && name.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                var read = Interlocked.Increment(ref _walkReads);
                if (read == CutInWalkAt)
                {
                    throw new OperationCanceledException("cut short in the walk");
                }

                if (AtWalkRead is { } at && read == at.Read)
                {
                    at.Act();
                }
            }

            if (_opened.TryAdd(name, true)
                && CutAt is { } cut
                && name.StartsWith(cut.Prefix, StringComparison.Ordinal)
                && Opened(cut.Prefix) == cut.Count)
            {
                throw new OperationCanceledException("cut short");
            }

            if (Garble is { } garble && name == garble.Key && range?.Offset == garble.Offset && Listed("snapshots/"))
            {
                GarbledAt = WalkReads;
                return GarbledAsync(key, range, cancellationToken);
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
        }

        private async ValueTask<OpenReadResult> GarbledAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            using var read = await inner.OpenReadAsync(key, range, cancellationToken);
            using var bytes = new MemoryStream();
            await read.Content!.CopyToAsync(bytes, cancellationToken);
            var garbled = bytes.ToArray();
            garbled[garbled.Length / 2] ^= 0xFF;
            return new OpenReadResult(new MemoryStream(garbled));
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken)
        {
            if (_listed.TryAdd(prefix.Value, options.ResumeAfter))
            {
                OnListing?.Invoke(prefix.Value);
            }

            return inner.ListAsync(prefix, options, cancellationToken);
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
