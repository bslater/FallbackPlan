using System.Globalization;
using System.Runtime.InteropServices;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// What the helper's VSS binding takes from the public <c>vsbackup.h</c> and
/// <c>vss.h</c>, and decides without asking VSS anything (ADR-0072
/// Amendment 9): the vtable slots it calls, the values it passes, the
/// HRESULTs it names, how a shadow copy's properties are read and freed, and
/// the paths it hands VSS and answers its caller. None of it calls Windows,
/// so all of it is tested on every platform; the calls are
/// <see cref="VssBackupComponents"/>'.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing checks a slot at compile time.</b> A COM interface is called
/// through its vtable by index, so a wrong index calls another method with
/// these arguments. Each index below is the method's position in the
/// interface's declaration, IUnknown's three first, as the public headers
/// declare it: <c>vsbackup.h</c> and <c>vss.h</c> of mingw-w64, and Wine's
/// <c>vsbackup.idl</c>, which agree; and, for <c>IVssAsync</c>, the Windows
/// SDK's own metadata.
/// </para>
/// <para>
/// <b>A context with no writers that goes with its requester.</b>
/// <see cref="FileShareBackup"/> is <c>VSS_CTX_FILE_SHARE_BACKUP</c>, which is
/// <c>VSS_VOLSNAP_ATTR_NO_WRITERS</c> alone: no writer is told of the shadow
/// copy, and, being neither persistent nor kept from release, it goes when
/// the components that took it are released or their process ends.
/// </para>
/// </remarks>
internal static class Vss
{
    /// <summary><c>VSS_VOLSNAP_ATTR_PERSISTENT</c>: a shadow copy that outlives its requester.</summary>
    public const int Persistent = 0x1;

    /// <summary><c>VSS_VOLSNAP_ATTR_NO_AUTO_RELEASE</c>: one its requester's release does not delete.</summary>
    public const int NoAutoRelease = 0x8;

    /// <summary><c>VSS_VOLSNAP_ATTR_NO_WRITERS</c>: one no writer is involved in.</summary>
    public const int NoWriters = 0x10;

    /// <summary><c>VSS_CTX_FILE_SHARE_BACKUP</c>: the context the helper takes in.</summary>
    public const int FileShareBackup = NoWriters;

    /// <summary><c>VSS_BT_COPY</c>: a backup that changes no application's backup history.</summary>
    public const int CopyBackup = 5;

    /// <summary><c>VSS_OBJECT_SNAPSHOT</c>: one shadow copy, named by its id.</summary>
    public const int SnapshotObject = 3;

    /// <summary><c>VSS_S_ASYNC_PENDING</c>: an asynchronous call still running.</summary>
    public const int AsyncPending = 0x00042309;

    /// <summary><c>VSS_S_ASYNC_FINISHED</c>: an asynchronous call that succeeded.</summary>
    public const int AsyncFinished = 0x0004230A;

    /// <summary>The HRESULTs a requester meets, by the names the public headers give them.</summary>
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x00000000] = "S_OK",
        [0x00000001] = "S_FALSE",
        [unchecked((int)0x80004001)] = "E_NOTIMPL",
        [unchecked((int)0x80004002)] = "E_NOINTERFACE",
        [unchecked((int)0x80004003)] = "E_POINTER",
        [unchecked((int)0x80004004)] = "E_ABORT",
        [unchecked((int)0x80004005)] = "E_FAIL",
        [unchecked((int)0x8000FFFF)] = "E_UNEXPECTED",
        [unchecked((int)0x80070005)] = "E_ACCESSDENIED",
        [unchecked((int)0x80070006)] = "E_HANDLE",
        [unchecked((int)0x8007000E)] = "E_OUTOFMEMORY",
        [unchecked((int)0x80070057)] = "E_INVALIDARG",
        [unchecked((int)0x800401F0)] = "CO_E_NOTINITIALIZED",
        [unchecked((int)0x80010105)] = "RPC_E_SERVERFAULT",
        [unchecked((int)0x80010106)] = "RPC_E_CHANGED_MODE",
        [unchecked((int)0x80010108)] = "RPC_E_DISCONNECTED",
        [unchecked((int)0x80010119)] = "RPC_E_TOO_LATE",
        [unchecked((int)0x80042301)] = "VSS_E_BAD_STATE",
        [unchecked((int)0x80042302)] = "VSS_E_UNEXPECTED",
        [unchecked((int)0x80042303)] = "VSS_E_PROVIDER_ALREADY_REGISTERED",
        [unchecked((int)0x80042304)] = "VSS_E_PROVIDER_NOT_REGISTERED",
        [unchecked((int)0x80042306)] = "VSS_E_PROVIDER_VETO",
        [unchecked((int)0x80042307)] = "VSS_E_PROVIDER_IN_USE",
        [unchecked((int)0x80042308)] = "VSS_E_OBJECT_NOT_FOUND",
        [AsyncPending] = "VSS_S_ASYNC_PENDING",
        [AsyncFinished] = "VSS_S_ASYNC_FINISHED",
        [0x0004230B] = "VSS_S_ASYNC_CANCELLED",
        [unchecked((int)0x8004230C)] = "VSS_E_VOLUME_NOT_SUPPORTED",
        [unchecked((int)0x8004230D)] = "VSS_E_OBJECT_ALREADY_EXISTS",
        [unchecked((int)0x8004230E)] = "VSS_E_VOLUME_NOT_SUPPORTED_BY_PROVIDER",
        [unchecked((int)0x8004230F)] = "VSS_E_UNEXPECTED_PROVIDER_ERROR",
        [unchecked((int)0x80042312)] = "VSS_E_MAXIMUM_NUMBER_OF_VOLUMES_REACHED",
        [unchecked((int)0x80042313)] = "VSS_E_FLUSH_WRITES_TIMEOUT",
        [unchecked((int)0x80042314)] = "VSS_E_HOLD_WRITES_TIMEOUT",
        [unchecked((int)0x80042315)] = "VSS_E_UNEXPECTED_WRITER_ERROR",
        [unchecked((int)0x80042316)] = "VSS_E_SNAPSHOT_SET_IN_PROGRESS",
        [unchecked((int)0x80042317)] = "VSS_E_MAXIMUM_NUMBER_OF_SNAPSHOTS_REACHED",
        [unchecked((int)0x80042318)] = "VSS_E_WRITER_INFRASTRUCTURE",
        [unchecked((int)0x80042319)] = "VSS_E_WRITER_NOT_RESPONDING",
        [unchecked((int)0x8004231B)] = "VSS_E_UNSUPPORTED_CONTEXT",
        [unchecked((int)0x8004231D)] = "VSS_E_VOLUME_IN_USE",
        [unchecked((int)0x8004231E)] = "VSS_E_MAXIMUM_DIFFAREA_ASSOCIATIONS_REACHED",
        [unchecked((int)0x8004231F)] = "VSS_E_INSUFFICIENT_STORAGE",
        [unchecked((int)0x80042325)] = "VSS_E_REVERT_IN_PROGRESS",
        [unchecked((int)0x80042327)] = "VSS_E_REBOOT_REQUIRED",
        [unchecked((int)0x80042328)] = "VSS_E_TRANSACTION_FREEZE_TIMEOUT",
        [unchecked((int)0x80042329)] = "VSS_E_TRANSACTION_THAW_TIMEOUT",
        [unchecked((int)0x8004232A)] = "VSS_E_UNSELECTED_VOLUME",
        [unchecked((int)0x8004232B)] = "VSS_E_SNAPSHOT_NOT_IN_SET",
        [unchecked((int)0x8004232C)] = "VSS_E_NESTED_VOLUME_LIMIT",
        [unchecked((int)0x8004232D)] = "VSS_E_VOLUME_NOT_LOCAL",
        [unchecked((int)0x8004232F)] = "VSS_E_NOT_SUPPORTED",
    };

    /// <summary>
    /// An HRESULT as the headers name it, with its code: a name where one is
    /// known, <c>HRESULT_FROM_WIN32(n)</c> for any other Win32 error, and the
    /// code alone otherwise.
    /// </summary>
    /// <param name="hresult">The HRESULT.</param>
    /// <returns>Its name and code, as <c>VSS_E_OBJECT_NOT_FOUND (0x80042308)</c>.</returns>
    public static string Named(int hresult)
    {
        var code = string.Create(CultureInfo.InvariantCulture, $"0x{hresult:X8}");
        if (Names.TryGetValue(hresult, out var name))
        {
            return $"{name} ({code})";
        }

        // FACILITY_WIN32 with the failure bit set: the error is its low word.
        return (hresult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000)
            ? string.Create(CultureInfo.InvariantCulture, $"HRESULT_FROM_WIN32({hresult & 0xFFFF}) ({code})")
            : code;
    }

    /// <summary>The failure of a call, naming the call and the HRESULT it answered, which it carries.</summary>
    /// <param name="call">The call, as <c>IVssBackupComponents::DoSnapshotSet</c>.</param>
    /// <param name="hresult">What it answered.</param>
    /// <returns>The exception to throw.</returns>
    public static IOException Failed(string call, int hresult) => new(Strings.FormatVss_Failed(call, Named(hresult)), hresult);

    /// <summary>
    /// The root the helper answers for a shadow copy: its device, as a folder.
    /// The device itself, with no separator after it, opens the volume rather
    /// than its root folder, and a root at the volume's mount point is read at
    /// the answered root exactly.
    /// </summary>
    /// <param name="deviceObject">The device <c>GetSnapshotProperties</c> names, as <c>\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7</c>.</param>
    /// <returns>The root.</returns>
    public static string RootOf(string deviceObject) => deviceObject.TrimEnd('\\') + '\\';

    /// <summary>A volume as <c>AddToSnapshotSet</c> takes it, which must end in a separator.</summary>
    /// <param name="volumeGuidPath">The volume GUID path the probe's offer carries.</param>
    /// <returns>The path, ending in a separator.</returns>
    public static string VolumeNameOf(string volumeGuidPath) => volumeGuidPath.TrimEnd('\\') + '\\';

    /// <summary>Refuses a process that is not 64-bit: VSS refuses a requester under WOW64.</summary>
    /// <param name="is64BitProcess">Whether the process is 64-bit.</param>
    /// <exception cref="PlatformNotSupportedException">It is not.</exception>
    public static void Require64Bit(bool is64BitProcess)
    {
        if (!is64BitProcess)
        {
            throw new PlatformNotSupportedException(Strings.Vss_Not64Bit);
        }
    }

    /// <summary>
    /// Reads a shadow copy's properties, then frees each string they hold,
    /// as the SDK's <c>VssFreeSnapshotProperties</c> does, and clears it, so
    /// none is reached or freed again.
    /// </summary>
    /// <param name="properties">What <c>GetSnapshotProperties</c> filled.</param>
    /// <param name="free">Frees one string: <c>CoTaskMemFree</c>, or a test's recorder.</param>
    /// <returns>What the helper keeps of them.</returns>
    public static ShadowCopyProperties ReadAndFree(ref VssSnapshotProp properties, Action<nint> free)
    {
        ArgumentNullException.ThrowIfNull(free);
        try
        {
            return new ShadowCopyProperties(
                properties.SnapshotId,
                properties.SnapshotSetId,
                Marshal.PtrToStringUni(properties.SnapshotDeviceObject),
                Marshal.PtrToStringUni(properties.OriginalVolumeName),
                properties.SnapshotAttributes);
        }
        finally
        {
            Free(ref properties.SnapshotDeviceObject, free);
            Free(ref properties.OriginalVolumeName, free);
            Free(ref properties.OriginatingMachine, free);
            Free(ref properties.ServiceMachine, free);
            Free(ref properties.ExposedName, free);
            Free(ref properties.ExposedPath, free);
        }
    }

    private static void Free(ref nint text, Action<nint> free)
    {
        if (text != nint.Zero)
        {
            free(text);
            text = nint.Zero;
        }
    }

    /// <summary>IUnknown's slots, first in every COM vtable.</summary>
    internal static class UnknownSlot
    {
        /// <summary><c>ULONG Release()</c>.</summary>
        public const int Release = 2;
    }

    /// <summary>The slots of <c>IVssBackupComponents</c> the helper calls, in <c>vsbackup.h</c>'s order.</summary>
    internal static class BackupComponentsSlot
    {
        /// <summary><c>HRESULT InitializeForBackup(BSTR bstrXML)</c>.</summary>
        public const int InitializeForBackup = 5;

        /// <summary><c>HRESULT SetBackupState(bool, bool, VSS_BACKUP_TYPE, bool)</c>.</summary>
        public const int SetBackupState = 6;

        /// <summary><c>HRESULT PrepareForBackup(IVssAsync **ppAsync)</c>.</summary>
        public const int PrepareForBackup = 14;

        /// <summary><c>HRESULT AbortBackup()</c>.</summary>
        public const int AbortBackup = 15;

        /// <summary><c>HRESULT SetContext(LONG lContext)</c>.</summary>
        public const int SetContext = 35;

        /// <summary><c>HRESULT StartSnapshotSet(VSS_ID *pSnapshotSetId)</c>.</summary>
        public const int StartSnapshotSet = 36;

        /// <summary><c>HRESULT AddToSnapshotSet(VSS_PWSZ pwszVolumeName, VSS_ID ProviderId, VSS_ID *pidSnapshot)</c>.</summary>
        public const int AddToSnapshotSet = 37;

        /// <summary><c>HRESULT DoSnapshotSet(IVssAsync **ppAsync)</c>.</summary>
        public const int DoSnapshotSet = 38;

        /// <summary><c>HRESULT DeleteSnapshots(VSS_ID, VSS_OBJECT_TYPE, BOOL, LONG *, VSS_ID *)</c>.</summary>
        public const int DeleteSnapshots = 39;

        /// <summary><c>HRESULT GetSnapshotProperties(VSS_ID SnapshotId, VSS_SNAPSHOT_PROP *pProp)</c>.</summary>
        public const int GetSnapshotProperties = 42;
    }

    /// <summary>The slots of <c>IVssAsync</c>, in <c>vss.h</c>'s order.</summary>
    internal static class AsyncSlot
    {
        /// <summary><c>HRESULT Cancel()</c>.</summary>
        public const int Cancel = 3;

        /// <summary><c>HRESULT Wait(DWORD dwMilliseconds)</c>.</summary>
        public const int Wait = 4;

        /// <summary><c>HRESULT QueryStatus(HRESULT *pHrResult, INT *pReserved)</c>.</summary>
        public const int QueryStatus = 5;
    }
}

/// <summary>
/// <c>VSS_SNAPSHOT_PROP</c>, as <c>vss.h</c> lays it out: two
/// <c>VSS_ID</c>s, a <c>LONG</c>, six <c>VSS_PWSZ</c>s, a <c>VSS_ID</c>, a
/// <c>LONG</c>, a <c>VSS_TIMESTAMP</c> and a <c>VSS_SNAPSHOT_STATE</c>, each
/// aligned as C aligns it, 128 bytes in a 64-bit process.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct VssSnapshotProp
{
    public Guid SnapshotId;
    public Guid SnapshotSetId;
    public int SnapshotsCount;
    public nint SnapshotDeviceObject;
    public nint OriginalVolumeName;
    public nint OriginatingMachine;
    public nint ServiceMachine;
    public nint ExposedName;
    public nint ExposedPath;
    public Guid ProviderId;
    public int SnapshotAttributes;
    public long CreationTimestamp;
    public int Status;
}

/// <summary>What the helper keeps of a shadow copy's properties.</summary>
/// <param name="SnapshotId">The shadow copy's id.</param>
/// <param name="SnapshotSetId">The id of the set it was taken in.</param>
/// <param name="DeviceObject">Its device, as <c>\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7</c>; null where none was named.</param>
/// <param name="OriginalVolumeName">The volume it copies, by its volume GUID path; null where none was named.</param>
/// <param name="Attributes">Its <c>VSS_VOLSNAP_ATTR_</c> flags.</param>
internal sealed record ShadowCopyProperties(
    Guid SnapshotId, Guid SnapshotSetId, string? DeviceObject, string? OriginalVolumeName, int Attributes);
