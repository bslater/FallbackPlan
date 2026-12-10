using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// One <c>IVssBackupComponents</c>, the object a VSS requester takes shadow
/// copies through, called through its vtable by function pointer (ADR-0072
/// Amendment 9). Releasing it releases every non-persistent shadow copy it
/// took, so the helper holds it for as long as it holds the shadow copy.
/// </summary>
/// <remarks>
/// <para>
/// <b>No interop library.</b> <c>vssapi.dll</c> exports
/// <c>CreateVssBackupComponentsInternal</c>, which the SDK's
/// <c>CreateVssBackupComponents</c> wraps inline; each method after it is a
/// slot of the object's vtable (<see cref="Vss.BackupComponentsSlot"/>),
/// called as <c>delegate* unmanaged[Stdcall]</c>, the convention COM declares
/// as <c>STDMETHODCALLTYPE</c>. Every HRESULT is checked, and a failure names
/// the call and the HRESULT (<see cref="Vss.Failed"/>).
/// </para>
/// <para>
/// <b>A <c>VSS_ID</c> is passed by value where the header passes it by
/// value</b>, as a <see cref="Guid"/>, so the runtime lays the sixteen bytes
/// out as each platform's convention does: by a pointer to a copy on x64, in
/// two registers on ARM64. A <c>bool</c> of <c>SetBackupState</c> is passed as
/// a 32-bit 0 or 1, which reads as the same truth whatever width the callee
/// reads of its register or stack slot.
/// </para>
/// <para>
/// <b>COM in the multithreaded apartment.</b> The object and the proxies to
/// the VSS service it holds belong to the apartment they were made in, and a
/// release can come on another thread long after a take. The process keeps
/// the multithreaded apartment for its whole life
/// (<c>CoIncrementMTAUsage</c>), so every thread-pool thread, which no code
/// here puts in a single-threaded one, is in it. <c>CoInitializeSecurity</c>
/// is not called: its purpose for a requester is to let writers call back
/// into it, and the context taken in involves no writer.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class VssBackupComponents : IDisposable
{
    private const string Components = "IVssBackupComponents::";

    private static readonly Lock ApartmentGate = new();
    private static bool _apartmentKept;

    private nint _self;

    private VssBackupComponents(nint self) => _self = self;

    /// <summary>Makes one, in the multithreaded apartment the process keeps.</summary>
    /// <returns>The components.</returns>
    /// <exception cref="IOException">VSS refused, naming the call and the HRESULT.</exception>
    public static VssBackupComponents Create()
    {
        KeepTheMultithreadedApartment();
        nint self;
        var created = Native.CreateVssBackupComponentsInternal(&self);
        if (created < 0)
        {
            throw Vss.Failed("vssapi!CreateVssBackupComponentsInternal", created);
        }

        return new VssBackupComponents(self);
    }

    /// <summary>Readies it to take a backup's shadow copies, with no backup document of an earlier run.</summary>
    public void InitializeForBackup() =>
        Check("InitializeForBackup", ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(Vss.BackupComponentsSlot.InitializeForBackup))(Self, 0));

    /// <summary>Sets the context the shadow copies it takes are made in.</summary>
    /// <param name="context">A <c>VSS_CTX_</c> value.</param>
    public void SetContext(int context) =>
        Check("SetContext", ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(Vss.BackupComponentsSlot.SetContext))(Self, context));

    /// <summary>Says what kind of backup this is: no components selected, no bootable system state, no partial files.</summary>
    /// <param name="backupType">A <c>VSS_BT_</c> value.</param>
    public void SetBackupState(int backupType) =>
        Check(
            "SetBackupState",
            ((delegate* unmanaged[Stdcall]<nint, int, int, int, int, int>)Slot(Vss.BackupComponentsSlot.SetBackupState))(
                Self, 0, 0, backupType, 0));

    /// <summary>Begins a shadow copy set.</summary>
    /// <returns>The set's id.</returns>
    public Guid StartSnapshotSet()
    {
        Guid set;
        Check("StartSnapshotSet", ((delegate* unmanaged[Stdcall]<nint, Guid*, int>)Slot(Vss.BackupComponentsSlot.StartSnapshotSet))(Self, &set));
        return set;
    }

    /// <summary>Adds a volume to the set, for the system's default provider.</summary>
    /// <param name="volumeName">The volume, ending in a separator (<see cref="Vss.VolumeNameOf"/>).</param>
    /// <returns>The id its shadow copy will have.</returns>
    public Guid AddToSnapshotSet(string volumeName)
    {
        Guid snapshot;
        int added;
        fixed (char* name = volumeName)
        {
            added = ((delegate* unmanaged[Stdcall]<nint, char*, Guid, Guid*, int>)Slot(Vss.BackupComponentsSlot.AddToSnapshotSet))(
                Self, name, Guid.Empty, &snapshot);
        }

        Check($"AddToSnapshotSet({volumeName})", added);
        return snapshot;
    }

    /// <summary>Prepares the set, and waits for it.</summary>
    /// <param name="within">The longest it waits before it cancels.</param>
    public void PrepareForBackup(TimeSpan within) => Asynchronously("PrepareForBackup", Vss.BackupComponentsSlot.PrepareForBackup, within);

    /// <summary>Takes the set's shadow copies, and waits for them.</summary>
    /// <param name="within">The longest it waits before it cancels.</param>
    public void DoSnapshotSet(TimeSpan within) => Asynchronously("DoSnapshotSet", Vss.BackupComponentsSlot.DoSnapshotSet, within);

    /// <summary>The properties of a shadow copy it took, its strings freed once read.</summary>
    /// <param name="snapshot">The shadow copy's id.</param>
    /// <returns>Its properties.</returns>
    public ShadowCopyProperties GetSnapshotProperties(Guid snapshot)
    {
        VssSnapshotProp properties = default;
        Check(
            "GetSnapshotProperties",
            ((delegate* unmanaged[Stdcall]<nint, Guid, VssSnapshotProp*, int>)Slot(Vss.BackupComponentsSlot.GetSnapshotProperties))(
                Self, snapshot, &properties));
        return Vss.ReadAndFree(ref properties, Marshal.FreeCoTaskMem);
    }

    /// <summary>Deletes one shadow copy it took, by its id.</summary>
    /// <param name="snapshot">The shadow copy's id.</param>
    /// <exception cref="IOException">VSS refused, or deleted none.</exception>
    public void DeleteSnapshot(Guid snapshot)
    {
        int deleted = 0;
        Guid notDeleted;
        Check(
            "DeleteSnapshots",
            ((delegate* unmanaged[Stdcall]<nint, Guid, int, int, int*, Guid*, int>)Slot(Vss.BackupComponentsSlot.DeleteSnapshots))(
                Self, snapshot, Vss.SnapshotObject, 1, &deleted, &notDeleted));
        if (deleted < 1)
        {
            throw new IOException(Strings.FormatVss_NoneDeleted(snapshot));
        }
    }

    /// <summary>Deletes one shadow copy it took, saying how that failed rather than throwing, as a failed take gives back what it made.</summary>
    /// <param name="snapshot">The shadow copy's id.</param>
    /// <returns>Null where it was deleted; otherwise why not.</returns>
    public string? TryDeleteSnapshot(Guid snapshot)
    {
        try
        {
            DeleteSnapshot(snapshot);
            return null;
        }
        catch (IOException failure)
        {
            return failure.Message;
        }
    }

    /// <summary>Tells VSS a backup begun with a set ended before the set was taken, saying how that failed rather than throwing.</summary>
    /// <returns>Null where VSS took it; otherwise why not.</returns>
    public string? TryAbortBackup()
    {
        var aborted = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(Vss.BackupComponentsSlot.AbortBackup))(Self);
        return aborted < 0 ? Vss.Failed(Components + "AbortBackup", aborted).Message : null;
    }

    /// <summary>Releases it, and with it every non-persistent shadow copy it holds. A second release does nothing.</summary>
    public void Dispose()
    {
        var self = Interlocked.Exchange(ref _self, nint.Zero);
        if (self != nint.Zero)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)self)[Vss.UnknownSlot.Release])(self);
        }
    }

    /// <summary>
    /// Keeps the multithreaded apartment for the process's life, once:
    /// components made in it hold proxies that a release on another thread,
    /// much later, still uses.
    /// </summary>
    private static void KeepTheMultithreadedApartment()
    {
        lock (ApartmentGate)
        {
            if (_apartmentKept)
            {
                return;
            }

            nint cookie;
            var kept = Native.CoIncrementMTAUsage(&cookie);
            if (kept < 0)
            {
                throw Vss.Failed("ole32!CoIncrementMTAUsage", kept);
            }

            _apartmentKept = true;
        }
    }

    private static void Check(string method, int hresult)
    {
        if (hresult < 0)
        {
            throw Vss.Failed(Components + method, hresult);
        }
    }

    /// <summary>
    /// Waits for an <c>IVssAsync</c> a call answered, and releases it. The
    /// call succeeded only where the wait and the status query did and the
    /// status says it finished; one still running after
    /// <paramref name="within"/> is cancelled.
    /// </summary>
    private static void Await(string call, nint pending, TimeSpan within)
    {
        var vtable = *(void***)pending;
        try
        {
            var waited = ((delegate* unmanaged[Stdcall]<nint, uint, int>)vtable[Vss.AsyncSlot.Wait])(pending, (uint)within.TotalMilliseconds);
            int status = 0;
            int reserved = 0;
            var queried = ((delegate* unmanaged[Stdcall]<nint, int*, int*, int>)vtable[Vss.AsyncSlot.QueryStatus])(pending, &status, &reserved);
            if (queried < 0)
            {
                throw Vss.Failed($"IVssAsync::QueryStatus after {call}", queried);
            }

            if (status == Vss.AsyncPending)
            {
                var notFinished = Strings.FormatVss_NotFinished(call, within.TotalSeconds.ToString(CultureInfo.InvariantCulture));
                var cancelled = ((delegate* unmanaged[Stdcall]<nint, int>)vtable[Vss.AsyncSlot.Cancel])(pending);
                throw new IOException(cancelled < 0
                    ? Strings.FormatVss_AndThen(notFinished, Vss.Failed("IVssAsync::Cancel", cancelled).Message)
                    : notFinished);
            }

            if (waited < 0)
            {
                throw Vss.Failed($"IVssAsync::Wait after {call}", waited);
            }

            // VSS_S_ASYNC_FINISHED is the status of one that succeeded; S_OK
            // is success too, and anything else is why it did not.
            if (status != Vss.AsyncFinished && status != 0)
            {
                throw Vss.Failed(call, status);
            }
        }
        finally
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)vtable[Vss.UnknownSlot.Release])(pending);
        }
    }

    /// <summary>The object itself, which a call is made on.</summary>
    private nint Self => _self != nint.Zero ? _self : throw new ObjectDisposedException(nameof(VssBackupComponents));

    /// <summary>The function in a slot of the object's vtable.</summary>
    private void* Slot(int index) => (*(void***)Self)[index];

    /// <summary>Makes a call that answers an <c>IVssAsync</c>, and waits for it.</summary>
    private void Asynchronously(string method, int slot, TimeSpan within)
    {
        nint pending = 0;
        Check(method, ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(slot))(Self, &pending));
        Await(Components + method, pending, within);
    }

    private static partial class Native
    {
        [LibraryImport("vssapi", EntryPoint = "CreateVssBackupComponentsInternal")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static partial int CreateVssBackupComponentsInternal(nint* backupComponents);

        [LibraryImport("ole32", EntryPoint = "CoIncrementMTAUsage")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static partial int CoIncrementMTAUsage(nint* cookie);
    }
}
