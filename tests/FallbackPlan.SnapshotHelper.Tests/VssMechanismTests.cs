using FallbackPlan.Filesystem;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What the VSS mechanism decides around VSS (ADR-0072 Amendments 9 and 10;
/// FR-SNP-017), with VSS stood in for and its records kept in memory: it takes
/// a VSS offer and no other, under the kind <c>vss</c>. A take records its
/// shadow copy by the keeper's name before the shadow copy is made, and one
/// whose record cannot be written fails, saying why, and holds nothing. It
/// names what it holds and what is recorded, each once, passing over records
/// it cannot read. A release of a name it holds releases the shadow copy and
/// then removes its record; of a name only recorded, as a helper that died
/// left it, deletes the shadow copy by its id and then removes the record; a
/// shadow copy VSS no longer has counts as gone, and a delete that fails
/// fails the release and leaves the record for the next start or sweep. A
/// helper starting over the records reaps what a helper before it recorded,
/// and logs it. What VSS does is <see cref="VssVolumeSnapshotTests"/>', on
/// Windows.
/// </summary>
[TestClass]
public sealed class VssMechanismTests
{
    private const string Name = "fallbackplan-20261210T000000Z-0badf00d";
    private const string Left = "fallbackplan-20261209T000000Z-0000aaaa";
    private const string VolumeGuid = @"\\?\Volume{0b1e5d1a-7c3e-4f6a-9d2b-1e0f3a5c7b9d}\";

    private readonly MemoryShadowCopyRecords _records = new();
    private readonly StandInVss _vss;
    private readonly VssMechanism _mechanism;

    public VssMechanismTests()
    {
        _vss = new StandInVss(_records);
        _mechanism = new VssMechanism(_records, _vss.Take, _vss.Delete);
    }

    [TestMethod]
    public void ItTakes_AVssOffer_AndNoOther_AsTheKindVss()
    {
        Assert.AreEqual("vss", _mechanism.Kind);
        Assert.IsTrue(_mechanism.Takes(new VolumeSnapshotOffer.Vss(VolumeGuid)));
        Assert.IsFalse(_mechanism.Takes(new VolumeSnapshotOffer.Btrfs(@"C:\")));
        Assert.IsFalse(_mechanism.Takes(new VolumeSnapshotOffer.Apfs("disk1s1")));
        Assert.IsFalse(_mechanism.Takes(new VolumeSnapshotOffer.None("a network drive offers no volume snapshot; captures will be live")));
    }

    [TestMethod]
    public async Task ATake_RecordsItsShadowCopy_ByTheKeepersName_BeforeTheShadowCopyIsMade()
    {
        var taken = await _mechanism.TakeAsync(Volume(), Name, CancellationToken.None);

        var made = Assert.ContainsSingle(_vss.Made);
        Assert.AreEqual(VolumeGuid, _vss.Volumes.Single(), "the volume the offer names, with its separator");
        Assert.AreEqual(made, _vss.RecordedWhenMade?[Name], "recorded before VSS was asked to make it");
        Assert.AreEqual(made, _records.Read()[Name], "and still recorded while it is held");
        Assert.AreEqual(made, _mechanism.ShadowCopyOf(Name)?.SnapshotId, "held by the keeper's name");
        Assert.AreEqual(ShadowCopyName.RootOf(made), taken.Root);
        Assert.AreEqual(@"C:\", taken.Base);
    }

    [TestMethod]
    public async Task ATake_WhoseRecordCannotBeWritten_Fails_SayingWhy_AndMakesAndHoldsNothing()
    {
        _records.Refusing = "the records' key may be changed by BUILTIN\\Users";

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await _mechanism.TakeAsync(Volume(), Name, CancellationToken.None));

        Assert.AreEqual(_records.Refusing, refused.Message);
        Assert.IsEmpty(_vss.Made, "no shadow copy is made that nothing records");
        Assert.IsNull(_mechanism.ShadowCopyOf(Name));
        Assert.IsEmpty(await _mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task HoldingAndRecordingNothing_ItNamesNothing()
    {
        Assert.IsEmpty(await _mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task ItNames_WhatItHolds_AndWhatIsRecorded_EachOnce()
    {
        _records.Write(Left, Guid.NewGuid());
        await _mechanism.TakeAsync(Volume(), Name, CancellationToken.None);

        var names = await _mechanism.NamesAsync(CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { Name, Left }, names.ToList());
    }

    [TestMethod]
    public async Task RecordsItCannotRead_ArePassedOver_AndItNamesWhatItHolds()
    {
        _records.Write(Left, Guid.NewGuid());
        await _mechanism.TakeAsync(Volume(), Name, CancellationToken.None);
        _records.Refusing = "the records' key may be changed by Everyone";

        Assert.AreEqual(Name, Assert.ContainsSingle(await _mechanism.NamesAsync(CancellationToken.None)));
    }

    [TestMethod]
    public async Task AReleaseOfANameItHolds_ReleasesTheShadowCopy_ThenRemovesItsRecord()
    {
        await _mechanism.TakeAsync(Volume(), Name, CancellationToken.None);
        var made = _vss.Made.Single();

        await _mechanism.ReleaseAsync(Name, CancellationToken.None);

        Assert.AreEqual(made, Assert.ContainsSingle(_vss.Released), "released through what took it");
        Assert.IsEmpty(_vss.DeletedById, "not deleted again from components of its own");
        Assert.AreEqual(made, _vss.RecordedWhenReleased?[Name], "its record kept until the shadow copy went");
        Assert.IsEmpty(_records.Read());
        Assert.IsEmpty(_vss.Existing);
        Assert.IsNull(_mechanism.ShadowCopyOf(Name));
        Assert.IsEmpty(await _mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task AReleaseOfANameOnlyRecorded_AsAHelperThatDiedLeftIt_DeletesItsShadowCopyById_ThenRemovesTheRecord()
    {
        var left = _vss.Leave();
        _records.Write(Left, left);

        await _mechanism.ReleaseAsync(Left, CancellationToken.None);

        Assert.AreEqual(left, Assert.ContainsSingle(_vss.DeletedById));
        Assert.AreEqual(left, _vss.RecordedWhenDeleted?[Left], "its record kept until the shadow copy went");
        Assert.IsEmpty(_vss.Existing);
        Assert.IsEmpty(_records.Read());
    }

    [TestMethod]
    [DataRow(true, DisplayName = "held")]
    [DataRow(false, DisplayName = "only recorded")]
    public async Task AShadowCopyVssNoLongerHas_CountsAsGone_AndItsRecordIsRemoved(bool held)
    {
        if (held)
        {
            await _mechanism.TakeAsync(Volume(), Left, CancellationToken.None);
            _vss.Existing.Clear();
        }
        else
        {
            _records.Write(Left, Guid.NewGuid());
        }

        await _mechanism.ReleaseAsync(Left, CancellationToken.None);

        Assert.IsEmpty(_records.Read());
        Assert.IsEmpty(await _mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "held")]
    [DataRow(false, DisplayName = "only recorded")]
    public async Task ADeleteThatFails_FailsTheRelease_SayingWhy_AndLeavesTheRecord_SoALaterReleaseDeletesIt(bool held)
    {
        Guid snapshot;
        if (held)
        {
            await _mechanism.TakeAsync(Volume(), Left, CancellationToken.None);
            snapshot = _vss.Made.Single();
        }
        else
        {
            snapshot = _vss.Leave();
            _records.Write(Left, snapshot);
        }

        _vss.DeleteFails = Vss.Failed("IVssBackupComponents::DeleteSnapshots", unchecked((int)0x80070005));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await _mechanism.ReleaseAsync(Left, CancellationToken.None));

        Assert.AreEqual(_vss.DeleteFails.Message, refused.Message);
        Assert.AreEqual(snapshot, _records.Read()[Left], "recorded still, for the next start or sweep");
        Assert.AreEqual(Left, Assert.ContainsSingle(await _mechanism.NamesAsync(CancellationToken.None)));

        _vss.DeleteFails = null;
        await _mechanism.ReleaseAsync(Left, CancellationToken.None);

        Assert.AreEqual(snapshot, _vss.DeletedById.Last(), "deleted by its id from components of its own");
        Assert.IsEmpty(_vss.Existing);
        Assert.IsEmpty(_records.Read());
    }

    [TestMethod]
    public async Task AReleaseOfANameItNeitherHoldsNorRecorded_DeletesNothing()
    {
        _records.Write(Left, _vss.Leave());

        await _mechanism.ReleaseAsync(Name, CancellationToken.None);

        Assert.IsEmpty(_vss.Released);
        Assert.IsEmpty(_vss.DeletedById);
        Assert.AreEqual(Left, Assert.ContainsSingle(_records.Read()).Key);
    }

    [TestMethod]
    public async Task AHelperStartingOverTheRecords_ReapsWhatAHelperBeforeItRecorded_ByItsId_AndLogsIt()
    {
        var left = _vss.Leave();
        var anothers = _vss.Leave();
        _records.Write(Left, left);
        _records.Write("another-20261209T000000Z-0000aaaa", anothers);
        var log = new RecordingLogger();
        using var keeper = new SnapshotKeeper([_mechanism], _ => VolumeDescription.NotIdentified, TimeProvider.System, log);

        await keeper.ReapAsync(CancellationToken.None);

        Assert.AreEqual(left, Assert.ContainsSingle(_vss.DeletedById), "its own prefix's, and no other");
        Assert.AreEqual(anothers, Assert.ContainsSingle(_vss.Existing));
        Assert.AreEqual("another-20261209T000000Z-0000aaaa", Assert.ContainsSingle(_records.Read()).Key);
        var reaped = Assert.ContainsSingle(log.Records.Where(record => record.EventId == 4205));
        Assert.AreEqual(Left, reaped.Value("Name"));
    }

    private static VolumeDescription Volume() => new(@"C:\", "NTFS", VolumeGuid, new VolumeSnapshotOffer.Vss(VolumeGuid));

    /// <summary>
    /// VSS, as these tests stand in for it: a take that asks for its record,
    /// as the binding does once the set is begun and its shadow copy has an
    /// id, and then makes the shadow copy; a release of one it holds; and a
    /// delete by id, from components of its own. Each deletes only a shadow
    /// copy it has, answering any other as VSS does, not found, and fails
    /// where told to.
    /// </summary>
    private sealed class StandInVss(MemoryShadowCopyRecords records)
    {
        public HashSet<Guid> Existing { get; } = [];

        public List<Guid> Made { get; } = [];

        public List<string> Volumes { get; } = [];

        public List<Guid> Released { get; } = [];

        public List<Guid> DeletedById { get; } = [];

        public IReadOnlyDictionary<string, Guid>? RecordedWhenMade { get; private set; }

        public IReadOnlyDictionary<string, Guid>? RecordedWhenReleased { get; private set; }

        public IReadOnlyDictionary<string, Guid>? RecordedWhenDeleted { get; private set; }

        public IOException? DeleteFails { get; set; }

        /// <summary>A shadow copy VSS has that no helper holds, as one a helper that died leaves.</summary>
        /// <returns>Its id.</returns>
        public Guid Leave()
        {
            var left = Guid.NewGuid();
            Existing.Add(left);
            return left;
        }

        public HeldShadowCopy Take(string volumeName, Action<Guid> record)
        {
            var snapshot = Guid.NewGuid();
            Volumes.Add(volumeName);
            record(snapshot);
            RecordedWhenMade = records.Read();
            Made.Add(snapshot);
            Existing.Add(snapshot);
            var properties = new ShadowCopyProperties(
                snapshot, Guid.NewGuid(), @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7", volumeName, Vss.NoWriters);
            return new HeldShadowCopy(properties, ShadowCopyName.RootOf(snapshot), () =>
            {
                RecordedWhenReleased = records.Read();
                Released.Add(snapshot);
                DeleteOrFail(snapshot);
            });
        }

        public void Delete(Guid snapshot)
        {
            RecordedWhenDeleted = records.Read();
            DeleteOrFail(snapshot);
            DeletedById.Add(snapshot);
        }

        private void DeleteOrFail(Guid snapshot)
        {
            if (DeleteFails is { } failure)
            {
                throw failure;
            }

            if (!Existing.Remove(snapshot))
            {
                throw Vss.Failed("IVssBackupComponents::DeleteSnapshots", unchecked((int)0x80042308));
            }
        }
    }
}
