using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What the helper's VSS binding decides without asking VSS anything
/// (ADR-0072 Amendment 9; FR-SNP-017): the vtable slots it calls, which
/// nothing checks at compile time, pinned to those of the public
/// <c>vsbackup.h</c> and <c>vss.h</c>; the context, one with no writers that
/// is not persistent; a failed call named with its HRESULT; the shadow copy's
/// properties read as the header lays them out, each string freed once; the
/// root answered, a name of the shadow copy's own that the object manager
/// links to its device, and on Windows a root every file API keeps, as the
/// device as a folder is not; a failure saying VSS has no such object, and
/// no other, taken for a shadow copy already gone; and a process that is not
/// 64-bit refused. Pure,
/// but for the one that asks Windows's own path rules, so they run on every
/// platform. What VSS does with them is <see cref="VssVolumeSnapshotTests"/>',
/// on Windows, and what the object manager does with a name is
/// <see cref="ShadowCopyNameTests"/>'.
/// </summary>
[TestClass]
public sealed class VssBindingTests
{
    private const string Device = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7";
    private const string VolumeGuid = @"\\?\Volume{0b1e5d1a-7c3e-4f6a-9d2b-1e0f3a5c7b9d}\";

    [TestMethod]
    public void TheSlotsCalled_AreThoseThePublicHeadersDeclare()
    {
        // IUnknown's three come first in every COM vtable.
        Assert.AreEqual(2, Vss.UnknownSlot.Release);

        // IVssBackupComponents, in vsbackup.h's order.
        Assert.AreEqual(5, Vss.BackupComponentsSlot.InitializeForBackup);
        Assert.AreEqual(6, Vss.BackupComponentsSlot.SetBackupState);
        Assert.AreEqual(15, Vss.BackupComponentsSlot.AbortBackup);
        Assert.AreEqual(35, Vss.BackupComponentsSlot.SetContext);
        Assert.AreEqual(36, Vss.BackupComponentsSlot.StartSnapshotSet);
        Assert.AreEqual(37, Vss.BackupComponentsSlot.AddToSnapshotSet);
        Assert.AreEqual(38, Vss.BackupComponentsSlot.DoSnapshotSet);
        Assert.AreEqual(39, Vss.BackupComponentsSlot.DeleteSnapshots);
        Assert.AreEqual(42, Vss.BackupComponentsSlot.GetSnapshotProperties);

        // IVssAsync, in vss.h's.
        Assert.AreEqual(3, Vss.AsyncSlot.Cancel);
        Assert.AreEqual(4, Vss.AsyncSlot.Wait);
        Assert.AreEqual(5, Vss.AsyncSlot.QueryStatus);
    }

    [TestMethod]
    public void TheContext_IsFileShareBackup_WhichInvolvesNoWriter_AndGoesWithItsRequester()
    {
        Assert.AreEqual(0x10, Vss.FileShareBackup, "VSS_CTX_FILE_SHARE_BACKUP");
        Assert.AreEqual(Vss.NoWriters, Vss.FileShareBackup & Vss.NoWriters, "no writer is involved");
        Assert.AreEqual(0, Vss.FileShareBackup & Vss.Persistent, "not persistent");
        Assert.AreEqual(0, Vss.FileShareBackup & Vss.NoAutoRelease, "released with the components that took it");
        Assert.AreEqual(5, Vss.CopyBackup, "VSS_BT_COPY: no application's backup history changes");
        Assert.AreEqual(3, Vss.SnapshotObject, "VSS_OBJECT_SNAPSHOT: one shadow copy, by its id");
    }

    [TestMethod]
    [DataRow(unchecked((int)0x80042301), "VSS_E_BAD_STATE (0x80042301)")]
    [DataRow(unchecked((int)0x80042302), "VSS_E_UNEXPECTED (0x80042302)")]
    [DataRow(unchecked((int)0x80042306), "VSS_E_PROVIDER_VETO (0x80042306)")]
    [DataRow(unchecked((int)0x80042308), "VSS_E_OBJECT_NOT_FOUND (0x80042308)")]
    [DataRow(unchecked((int)0x8004230C), "VSS_E_VOLUME_NOT_SUPPORTED (0x8004230C)")]
    [DataRow(unchecked((int)0x8004230E), "VSS_E_VOLUME_NOT_SUPPORTED_BY_PROVIDER (0x8004230E)")]
    [DataRow(unchecked((int)0x8004230F), "VSS_E_UNEXPECTED_PROVIDER_ERROR (0x8004230F)")]
    [DataRow(unchecked((int)0x80042312), "VSS_E_MAXIMUM_NUMBER_OF_VOLUMES_REACHED (0x80042312)")]
    [DataRow(unchecked((int)0x80042313), "VSS_E_FLUSH_WRITES_TIMEOUT (0x80042313)")]
    [DataRow(unchecked((int)0x80042314), "VSS_E_HOLD_WRITES_TIMEOUT (0x80042314)")]
    [DataRow(unchecked((int)0x80042316), "VSS_E_SNAPSHOT_SET_IN_PROGRESS (0x80042316)")]
    [DataRow(unchecked((int)0x80042317), "VSS_E_MAXIMUM_NUMBER_OF_SNAPSHOTS_REACHED (0x80042317)")]
    [DataRow(unchecked((int)0x8004231B), "VSS_E_UNSUPPORTED_CONTEXT (0x8004231B)")]
    [DataRow(unchecked((int)0x8004231F), "VSS_E_INSUFFICIENT_STORAGE (0x8004231F)")]
    [DataRow(0x00042309, "VSS_S_ASYNC_PENDING (0x00042309)")]
    [DataRow(0x0004230A, "VSS_S_ASYNC_FINISHED (0x0004230A)")]
    [DataRow(0x0004230B, "VSS_S_ASYNC_CANCELLED (0x0004230B)")]
    [DataRow(unchecked((int)0x80070005), "E_ACCESSDENIED (0x80070005)")]
    [DataRow(unchecked((int)0x80070057), "E_INVALIDARG (0x80070057)")]
    [DataRow(unchecked((int)0x8000FFFF), "E_UNEXPECTED (0x8000FFFF)")]
    [DataRow(unchecked((int)0x800401F0), "CO_E_NOTINITIALIZED (0x800401F0)")]
    [DataRow(unchecked((int)0x80010106), "RPC_E_CHANGED_MODE (0x80010106)")]
    [DataRow(unchecked((int)0x80070422), "HRESULT_FROM_WIN32(1058) (0x80070422)", DisplayName = "a Win32 error no table names, by its number")]
    [DataRow(unchecked((int)0x8004FFFF), "0x8004FFFF", DisplayName = "a code nothing names, by its code alone")]
    public void AnHResult_IsNamed_WithItsCode(int hresult, string named) =>
        Assert.AreEqual(named, Vss.Named(hresult));

    [TestMethod]
    public void AFailedCall_SaysWhichCallFailed_AndWithWhatCode()
    {
        var failure = Vss.Failed("IVssBackupComponents::DoSnapshotSet", unchecked((int)0x80042317));

        Assert.AreEqual(
            "IVssBackupComponents::DoSnapshotSet failed with VSS_E_MAXIMUM_NUMBER_OF_SNAPSHOTS_REACHED (0x80042317)",
            failure.Message);
        Assert.AreEqual(unchecked((int)0x80042317), failure.HResult);
    }

    [TestMethod]
    public void AFailureSayingVssHasNoSuchObject_IsAShadowCopyAlreadyGone_AndNoOtherFailureIs()
    {
        // ADR-0072 Amendment 10: a release or a reap that finds the shadow
        // copy gone has nothing left to delete.
        Assert.IsTrue(Vss.IsNotFound(Vss.Failed("IVssBackupComponents::DeleteSnapshots", unchecked((int)0x80042308))));
        Assert.IsFalse(Vss.IsNotFound(Vss.Failed("IVssBackupComponents::DeleteSnapshots", unchecked((int)0x80070005))));
        Assert.IsFalse(Vss.IsNotFound(Vss.Failed("IVssBackupComponents::DeleteSnapshots", unchecked((int)0x80042301))));
        Assert.IsFalse(Vss.IsNotFound(new IOException("IVssBackupComponents::DeleteSnapshots reported deleting nothing")));
    }

    [TestMethod]
    public void TheSnapshotProperties_AreLaidOutAsTheHeaderDeclaresThem()
    {
        Assert.IsTrue(Environment.Is64BitProcess, "the helper runs only as a 64-bit process, whose layout this is");

        // VSS_SNAPSHOT_PROP: two VSS_IDs, a LONG and padding, six string
        // pointers, a VSS_ID, a LONG and padding, a VSS_TIMESTAMP and an enum.
        Assert.AreEqual(128, Unsafe.SizeOf<VssSnapshotProp>());
        (string Field, int Offset)[] expected =
        [
            (nameof(VssSnapshotProp.SnapshotId), 0),
            (nameof(VssSnapshotProp.SnapshotSetId), 16),
            (nameof(VssSnapshotProp.SnapshotsCount), 32),
            (nameof(VssSnapshotProp.SnapshotDeviceObject), 40),
            (nameof(VssSnapshotProp.OriginalVolumeName), 48),
            (nameof(VssSnapshotProp.OriginatingMachine), 56),
            (nameof(VssSnapshotProp.ServiceMachine), 64),
            (nameof(VssSnapshotProp.ExposedName), 72),
            (nameof(VssSnapshotProp.ExposedPath), 80),
            (nameof(VssSnapshotProp.ProviderId), 88),
            (nameof(VssSnapshotProp.SnapshotAttributes), 104),
            (nameof(VssSnapshotProp.CreationTimestamp), 112),
            (nameof(VssSnapshotProp.Status), 120),
        ];
        foreach (var (field, offset) in expected)
        {
            Assert.AreEqual(offset, (int)Marshal.OffsetOf<VssSnapshotProp>(field), field);
        }
    }

    [TestMethod]
    public void TheSnapshotProperties_AreRead_AndEachStringTheyHoldIsFreedOnce()
    {
        var id = Guid.NewGuid();
        var set = Guid.NewGuid();
        var device = Marshal.StringToCoTaskMemUni(Device);
        var original = Marshal.StringToCoTaskMemUni(VolumeGuid);
        var machine = Marshal.StringToCoTaskMemUni("runner");
        var service = Marshal.StringToCoTaskMemUni("runner");
        var properties = new VssSnapshotProp
        {
            SnapshotId = id,
            SnapshotSetId = set,
            SnapshotsCount = 1,
            SnapshotDeviceObject = device,
            OriginalVolumeName = original,
            OriginatingMachine = machine,
            ServiceMachine = service,
            SnapshotAttributes = 0x10 | 0x20000,
        };
        List<nint> freed = [];

        var read = Vss.ReadAndFree(ref properties, freed.Add);

        Assert.AreEqual(new ShadowCopyProperties(id, set, Device, VolumeGuid, 0x10 | 0x20000), read);
        CollectionAssert.AreEquivalent(
            new[] { device, original, machine, service }, freed, "each string it holds, once, and none it does not");
        foreach (var pointer in new[]
        {
            properties.SnapshotDeviceObject, properties.OriginalVolumeName, properties.OriginatingMachine,
            properties.ServiceMachine, properties.ExposedName, properties.ExposedPath,
        })
        {
            Assert.AreEqual(nint.Zero, pointer, "a string freed is never reached again");
        }

        foreach (var pointer in freed)
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    [TestMethod]
    public void ShadowCopyPropertiesWithNoDeviceObject_AreReadAsNone()
    {
        var properties = new VssSnapshotProp { SnapshotId = Guid.NewGuid() };

        var read = Vss.ReadAndFree(ref properties, _ => Assert.Fail("nothing to free"));

        Assert.IsNull(read.DeviceObject);
        Assert.IsNull(read.OriginalVolumeName);
    }

    [TestMethod]
    public void TheRootAnswered_IsANameOfTheShadowCopysOwn_AsAFolder()
    {
        var snapshot = Guid.Parse("6f1d3c2b-8a4e-4b5d-9c7f-0e1a2b3c4d5e");

        Assert.AreEqual("FallbackPlan-ShadowCopy-6f1d3c2b8a4e4b5d9c7f0e1a2b3c4d5e", ShadowCopyName.NameOf(snapshot));
        Assert.AreEqual(@"\\?\FallbackPlan-ShadowCopy-6f1d3c2b8a4e4b5d9c7f0e1a2b3c4d5e\", ShadowCopyName.RootOf(snapshot));
    }

    [TestMethod]
    [DataRow(Device, @"\Device\HarddiskVolumeShadowCopy7")]
    [DataRow(Device + @"\", @"\Device\HarddiskVolumeShadowCopy7")]
    [DataRow(@"\\?\globalroot\Device\HarddiskVolumeShadowCopy7", @"\Device\HarddiskVolumeShadowCopy7")]
    public void TheNamesTarget_IsTheShadowCopysDevice_AsTheObjectManagerNamesIt(string deviceObject, string target) =>
        Assert.AreEqual(target, ShadowCopyName.TargetOf(deviceObject));

    [TestMethod]
    [DataRow(@"\Device\HarddiskVolumeShadowCopy7")]
    [DataRow(@"\\?\Volume{0b1e5d1a-7c3e-4f6a-9d2b-1e0f3a5c7b9d}\")]
    [DataRow(@"\\?\GLOBALROOT\")]
    public void ADeviceTheObjectManagerDoesNotName_IsRefused(string deviceObject)
    {
        var refused = Assert.ThrowsExactly<IOException>(() => ShadowCopyName.TargetOf(deviceObject));
        Assert.Contains(deviceObject, refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "Windows's own path rules")]
    public void TheRootAnswered_IsARootToEveryFileApi_WhereTheDeviceAsAFolderIsNot()
    {
        // A file API trims a separator that ends a path unless the path is a
        // root, and takes \\?\GLOBALROOT\ for the root of the device's path:
        // the device as a folder loses its separator, and opens the volume
        // rather than its root folder. A name of its own is a root, as a
        // volume GUID path is.
        var root = ShadowCopyName.RootOf(Guid.NewGuid());

        Assert.AreEqual(root, Path.GetPathRoot(root));
        Assert.AreEqual(root, Path.TrimEndingDirectorySeparator(root));
        Assert.AreEqual(Device, Path.TrimEndingDirectorySeparator(Device + @"\"));
    }

    [TestMethod]
    [DataRow(@"D:\", @"D:\", "", DisplayName = "a root at the mount point, read at the shadow copy's root")]
    [DataRow(@"D:\a\_temp\tmp\fbp-vss-1", @"D:\", @"a\_temp\tmp\fbp-vss-1", DisplayName = "a root beneath it")]
    [DataRow(@"C:\mnt\data\x", @"C:\mnt\data\", "x", DisplayName = "a root beneath a volume mounted at a folder")]
    public void ARoot_IsReadBeneathTheRootAnswered(string declared, string mountPoint, string beneath)
    {
        var root = ShadowCopyName.RootOf(Guid.NewGuid());

        Assert.AreEqual(root + beneath, SnapshotHelperCapture.ReadPath(declared, root, mountPoint, windows: true));
    }

    [TestMethod]
    [DataRow(VolumeGuid, VolumeGuid)]
    [DataRow(@"\\?\Volume{0b1e5d1a-7c3e-4f6a-9d2b-1e0f3a5c7b9d}", VolumeGuid)]
    public void AVolumeIsNamedToVss_WithTheTrailingSeparatorItRequires(string offered, string named) =>
        Assert.AreEqual(named, Vss.VolumeNameOf(offered));

    [TestMethod]
    public void AProcessThatIsNot64Bit_IsRefused_SinceVssTakesNoShadowCopyForARequesterUnderWow64()
    {
        var refused = Assert.ThrowsExactly<PlatformNotSupportedException>(() => Vss.Require64Bit(is64BitProcess: false));

        Assert.Contains("64-bit", refused.Message, StringComparison.Ordinal);
        Vss.Require64Bit(is64BitProcess: true);
    }
}
