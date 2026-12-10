using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// <c>FILE_ID_DESCRIPTOR</c> as <c>OpenFileById</c> reads it (winbase.h):
/// its size, the kind of identity, and the identity in a sixteen-byte union,
/// 24 bytes in all. It sits outside <see cref="WindowsChangeJournal"/> because
/// a layout is not a platform call, so the test that pins it runs everywhere.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FileIdDescriptor
{
    /// <summary><c>FileIdType</c>: a 64-bit identity, as NTFS gives.</summary>
    public const int FileIdType = 0;

    /// <summary><c>ExtendedFileIdType</c>: a 128-bit identity, as ReFS gives (ADR-0187 Amendment 1).</summary>
    public const int ExtendedFileIdType = 2;

    public uint Size;
    public int Type;
    public ulong FileId;
    public ulong FileIdHigh;

    /// <summary>
    /// The descriptor that opens <paramref name="id"/>: by 64 bits where it
    /// fits, as NTFS's always does, and by all 128 where it does not.
    /// </summary>
    public static FileIdDescriptor For(UInt128 id) => new()
    {
        Size = (uint)Marshal.SizeOf<FileIdDescriptor>(),
        Type = id > ulong.MaxValue ? ExtendedFileIdType : FileIdType,
        FileId = (ulong)id,
        FileIdHigh = (ulong)(id >> 64),
    };
}

/// <summary>
/// What an NTFS volume's change journal says changed (ADR-0187). The journal
/// is the volume's own, kept whether or not anything is listening, so it
/// holds what changed while the service was not running too. A place in it
/// is answered only where the journal is the same one and still holds every
/// record since; each record's folder is then found by its identity, and a
/// changed file's every name is counted, since a file with several names
/// changes every folder that holds one.
/// </summary>
/// <remarks>
/// Reading a journal takes a handle to the volume, which an administrator
/// or the system account may open. Anything else is no journal, and the
/// caller walks in full.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsChangeJournal : IChangeJournal
{
    /// <summary>The most entries one read names before a walk is the cheaper way to find them.</summary>
    public const int MostEntriesNamed = JournalAnswer.MostEntriesNamed;

    private const uint GenericRead = 0x8000_0000;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x0200_0000;
    private const uint QueryUsnJournal = 0x0009_00F4;
    private const uint ReadUsnJournal = 0x0009_00BB;
    private const uint EveryReason = 0xFFFF_FFFF;
    private const int ReadBufferBytes = 64 * 1024;
    private const uint FileReadAttributes = 0x80;
    private const int FileHardLinkInformation = 46;
    private const int FileHardLinkFullIdInformation = 62;
    private const ushort LowestRecordVersion = 2;
    private const ushort HighestRecordVersion = 3;
    private const int StatusBufferOverflow = unchecked((int)0x8000_0005);
    private const int StatusDeletePending = unchecked((int)0xC000_0056);
    private const int ErrorAccessDenied = 5;
    private const int ErrorDeletePending = 303;

    // FILE_STANDARD_INFO: two 64-bit sizes, the number of links, then
    // whether a delete is pending; 24 bytes as aligned.
    private const int FileStandardInfo = 1;
    private const int StandardInfoLength = 24;
    private const int NumberOfLinksAt = 16;
    private const int DeletePendingAt = 20;
    private const int StatusBufferTooSmall = unchecked((int)0xC000_0023);

    /// <inheritdoc />
    public JournalPosition? PositionOf(string folder) => Locate(folder, out _);

    /// <summary>
    /// Why the volume holding <paramref name="folder"/> gives no place: the
    /// step that failed and the platform's error, or null where it gives one.
    /// Error 1179 is a volume that keeps no journal.
    /// </summary>
    internal static string? WhyNoPosition(string folder)
    {
        Locate(folder, out var why);
        return why;
    }

    private static JournalPosition? Locate(string folder, out string? why)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!Directory.Exists(folder))
        {
            why = "no folder there";
            return null;
        }

        if (VolumeOf(folder) is not { } volume)
        {
            why = Failed("naming its volume");
            return null;
        }

        using var device = OpenVolume(volume);
        if (device.IsInvalid)
        {
            why = Failed($"opening {volume}");
            return null;
        }

        if (Query(device) is not { } journal)
        {
            why = Failed($"asking {volume} for its journal");
            return null;
        }

        why = null;
        return new JournalPosition(volume, journal.Id, journal.Next);
    }

    /// <summary>A step that failed, with the error the last platform call raised.</summary>
    private static string Failed(string step) =>
        string.Create(CultureInfo.InvariantCulture, $"{step}: error {Marshal.GetLastPInvokeError()}");

    /// <inheritdoc />
    public IReadOnlyList<ChangedFolder>? ChangedSince(JournalPosition since, IReadOnlyCollection<string> roots) =>
        ChangedSince(since, roots, out _);

    /// <summary>
    /// As <see cref="ChangedSince(JournalPosition, IReadOnlyCollection{string})"/>,
    /// and where there is no answer, why: the step that doubted, with the
    /// platform's error where one was raised. <paramref name="afterReading"/>
    /// runs once the records are first read and before they are followed, so
    /// a test can delete a folder between the two as another program would.
    /// </summary>
    internal static IReadOnlyList<ChangedFolder>? ChangedSince(
        JournalPosition since, IReadOnlyCollection<string> roots, out string? doubt, Action? afterReading = null)
    {
        ArgumentNullException.ThrowIfNull(since);
        ArgumentNullException.ThrowIfNull(roots);
        doubt = null;
        if (roots.Count == 0)
        {
            return [];
        }

        // Each root as the volume spells it, so a short name or another case
        // is still the root.
        var spelled = new List<(string Root, string OnVolume)>();
        foreach (var root in roots)
        {
            if (!string.Equals(VolumeOf(root), since.Volume, StringComparison.OrdinalIgnoreCase))
            {
                doubt = $"{root} is not on {since.Volume}";
                return null;
            }

            if (FinalPathOf(root) is not { } onVolume)
            {
                doubt = Failed($"finding {root} on its volume");
                return null;
            }

            spelled.Add((root, onVolume.TrimEnd('\\')));
        }

        using var device = OpenVolume(since.Volume);
        if (device.IsInvalid)
        {
            doubt = Failed($"opening {since.Volume}");
            return null;
        }

        using var hint = OpenDirectory(spelled[0].OnVolume);
        if (hint.IsInvalid)
        {
            doubt = Failed($"opening {spelled[0].OnVolume}");
            return null;
        }

        return JournalAnswer.Find(since.Usn, spelled, new Volume(device, hint, since, afterReading), out doubt);
    }

    /// <summary>
    /// The volume an answer asks (ADR-0187 Amendment 4), through a handle to
    /// it and one to a folder on it, which opens an identity there. The
    /// hook, where one is given, runs once the records are first read.
    /// </summary>
    private sealed class Volume(SafeFileHandle device, SafeFileHandle hint, JournalPosition since, Action? afterReading)
        : IJournalVolume
    {
        private Action? _afterReading = afterReading;

        public string? FolderPath(UInt128 id, out int error) => PathOfId(hint, id, out error);

        public IReadOnlyList<UInt128>? LinkParents(UInt128 file, out string? doubt) => LinkParentsOf(hint, file, out doubt);

        public JournalReading? Read(long from, out string? doubt)
        {
            if (Query(device) is not { } journal)
            {
                doubt = Failed($"asking {since.Volume} for its journal");
                return null;
            }

            if (!JournalCoverage.Covers(since with { Usn = from }, journal.Id, journal.LowestValid, journal.Next))
            {
                doubt = "the journal does not hold every record since the place";
                return null;
            }

            if (WindowsChangeJournal.Read(device, since.JournalId, from, journal.Next) is not { } reading)
            {
                doubt = Failed("reading the journal");
                return null;
            }

            doubt = null;
            _afterReading?.Invoke();
            _afterReading = null;
            return reading;
        }

        public void Pause(TimeSpan pause) => Thread.Sleep(pause);
    }

    /// <summary>
    /// Every record of the journal since <paramref name="since"/> that names
    /// <paramref name="id"/>, as the entry or as the folder holding it, or
    /// null where the journal cannot be read. It explains a doubt; no answer
    /// is made from it.
    /// </summary>
    internal static IReadOnlyList<UsnRecord>? RecordsNaming(JournalPosition since, UInt128 id)
    {
        ArgumentNullException.ThrowIfNull(since);
        using var device = OpenVolume(since.Volume);
        if (device.IsInvalid || Query(device) is not { } journal)
        {
            return null;
        }

        var named = new List<UsnRecord>();
        return Read(device, since.JournalId, since.Usn, journal.Next, record =>
        {
            if (record.FileId == id || record.ParentId == id)
            {
                named.Add(record);
            }
        }) is null ? null : named;
    }

    /// <summary>
    /// The error opening the entry <paramref name="id"/> on the volume
    /// <paramref name="folder"/> is on gives, as an answer reads it, 0 where it
    /// opens. It explains a doubt, and holds what an answer reads; no answer is
    /// made from it.
    /// </summary>
    internal static int ErrorOpening(string folder, UInt128 id)
    {
        using var hint = OpenDirectory(folder);
        if (hint.IsInvalid)
        {
            return Marshal.GetLastPInvokeError();
        }

        PathOfId(hint, id, out var error);
        return error;
    }

    /// <summary>
    /// What the records of the journal <paramref name="journalId"/> from
    /// <paramref name="from"/> to at least <paramref name="until"/> name, and
    /// where they end, or null where a read fails.
    /// </summary>
    private static JournalReading? Read(SafeFileHandle device, ulong journalId, long from, long until)
    {
        var changes = new JournalChanges();
        return Read(device, journalId, from, until, changes.Add) is { } end ? new JournalReading(changes, end) : null;
    }

    /// <summary>
    /// Gives <paramref name="take"/> every record of the journal
    /// <paramref name="journalId"/> from <paramref name="from"/> to at least
    /// <paramref name="until"/>, and answers where they end, or null where a
    /// read fails.
    /// </summary>
    private static unsafe long? Read(SafeFileHandle device, ulong journalId, long from, long until, Action<UsnRecord> take)
    {
        var buffer = new byte[ReadBufferBytes];
        var request = new byte[48];
        var start = from;
        while (start < until)
        {
            // READ_USN_JOURNAL_DATA_V1: from where, for every reason, without
            // waiting for more, in this journal and no other, in records of
            // version 2 or 3. ReFS writes only version 3 (ADR-0187 Amendment
            // 1); the struct is padded to eight, so it is 48 bytes long.
            BinaryPrimitives.WriteInt64LittleEndian(request, start);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8), EveryReason);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(12), 0);
            BinaryPrimitives.WriteUInt64LittleEndian(request.AsSpan(16), 0);
            BinaryPrimitives.WriteUInt64LittleEndian(request.AsSpan(24), 0);
            BinaryPrimitives.WriteUInt64LittleEndian(request.AsSpan(32), journalId);
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(40), LowestRecordVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(42), HighestRecordVersion);

            uint returned;
            fixed (byte* input = request)
            fixed (byte* output = buffer)
            {
                if (!DeviceIoControl(device, ReadUsnJournal, input, (uint)request.Length, output, (uint)buffer.Length, out returned, 0))
                {
                    return null;
                }
            }

            if (UsnRecords.Parse(buffer.AsSpan(0, (int)returned)) is not { } read)
            {
                return null;
            }

            foreach (var record in read.Records)
            {
                take(record);
            }

            if (read.NextUsn <= start)
            {
                break;
            }

            start = read.NextUsn;
        }

        return start;
    }

    /// <summary>The journal's identity, the oldest record it holds, and its next, or null where the volume keeps none.</summary>
    private static unsafe (ulong Id, long LowestValid, long Next)? Query(SafeFileHandle device)
    {
        // USN_JOURNAL_DATA_V0 is 56 bytes; a later version is longer and
        // begins the same way.
        var data = new byte[80];
        fixed (byte* output = data)
        {
            if (!DeviceIoControl(device, QueryUsnJournal, null, 0, output, (uint)data.Length, out var returned, 0) || returned < 32)
            {
                return null;
            }
        }

        return (
            BinaryPrimitives.ReadUInt64LittleEndian(data),
            BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(24)),
            BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(16)));
    }

    /// <summary>
    /// The folders holding the names of a file with several, by identity:
    /// none for a file with one, whose folder is its record's, or one gone
    /// since; and null, with why, where they cannot be told.
    /// </summary>
    private static unsafe List<UInt128>? LinkParentsOf(SafeFileHandle hint, UInt128 fileId, out string? doubt)
    {
        doubt = null;
        var descriptor = FileIdDescriptor.For(fileId);
        using var handle = OpenFileById(hint, ref descriptor, FileReadAttributes, ShareAll, 0, FileFlagBackupSemantics);
        if (handle.IsInvalid)
        {
            var error = OpenError();
            if (JournalAnswer.GoneOrGoing(error))
            {
                return [];
            }

            doubt = string.Create(CultureInfo.InvariantCulture, $"opening file {fileId:X}: error {error}");
            return null;
        }

        if (!GetFileInformationByHandle(handle, out var information))
        {
            doubt = Failed(string.Create(CultureInfo.InvariantCulture, $"counting the names of file {fileId:X}"));
            return null;
        }

        if (information.NumberOfLinks <= 1)
        {
            return [];
        }

        // A file whose identity is wider than 64 bits has folders that may
        // be too: their names are listed by full identity.
        var wide = fileId > ulong.MaxValue;
        var buffer = new byte[4096];
        for (var attempt = 0; ; attempt++)
        {
            int status;
            fixed (byte* links = buffer)
            {
                status = NtQueryInformationFile(
                    handle, out _, links, (uint)buffer.Length, wide ? FileHardLinkFullIdInformation : FileHardLinkInformation);
            }

            if ((status == StatusBufferOverflow || status == StatusBufferTooSmall) && attempt < 4)
            {
                buffer = new byte[Math.Max(BinaryPrimitives.ReadUInt32LittleEndian(buffer), (uint)buffer.Length * 2)];
                continue;
            }

            IReadOnlyList<UInt128>? parents = status < 0 ? null
                : wide ? HardLinks.ParentsOfFullIds(buffer)
                : HardLinks.ParentsOf(buffer)?.Select(static parent => (UInt128)parent).ToList();
            if (parents is null)
            {
                doubt = string.Create(CultureInfo.InvariantCulture, $"listing the names of file {fileId:X}: status 0x{status:X8}");
                return null;
            }

            return [.. parents];
        }
    }

    /// <summary>The path of the entry whose identity is <paramref name="id"/>, or null with the platform's error.</summary>
    private static string? PathOfId(SafeFileHandle hint, UInt128 id, out int error)
    {
        var descriptor = FileIdDescriptor.For(id);
        using var handle = OpenFileById(hint, ref descriptor, 0, ShareAll, 0, FileFlagBackupSemantics);
        if (handle.IsInvalid)
        {
            error = OpenError();
            return null;
        }

        return PathOf(handle, out error);
    }

    /// <summary>
    /// The path of the folder <paramref name="handle"/> holds, as the volume
    /// spells it, or null with why: the platform's error reading it, or a
    /// pending deletion where the folder is leaving.
    /// </summary>
    internal static string? PathOf(SafeFileHandle handle, out int error)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (FinalPathOf(handle) is { } path)
        {
            error = 0;
            return path;
        }

        // A folder whose name is removed once it is open stays open with no
        // path to read: its deletion is pending, or it has no names left.
        error = Marshal.GetLastPInvokeError();
        if (Leaving(handle))
        {
            error = ErrorDeletePending;
        }

        return null;
    }

    /// <summary>Whether the entry a handle holds is being deleted or has no names left, as <c>FILE_STANDARD_INFO</c> says.</summary>
    private static unsafe bool Leaving(SafeFileHandle handle)
    {
        var standard = stackalloc byte[StandardInfoLength];
        return GetFileInformationByHandleEx(handle, FileStandardInfo, standard, StandardInfoLength)
            && (standard[DeletePendingAt] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(standard + NumberOfLinksAt, sizeof(uint))) == 0);
    }

    /// <summary>
    /// Why an identity would not open, from the call that just failed: the
    /// platform's error, but a pending deletion as such. Opening an entry
    /// whose deletion is pending is refused with access denied, as opening
    /// one the account may not is; only the status beneath tells them apart.
    /// </summary>
    private static int OpenError()
    {
        var error = Marshal.GetLastPInvokeError();
        return error == ErrorAccessDenied && RtlGetLastNtStatus() == StatusDeletePending ? ErrorDeletePending : error;
    }

    private static string? FinalPathOf(string path)
    {
        using var handle = OpenDirectory(path);
        return handle.IsInvalid ? null : FinalPathOf(handle);
    }

    /// <summary>A handle's path as the volume spells it, with a drive letter and without the <c>\\?\</c> before it.</summary>
    private static unsafe string? FinalPathOf(SafeFileHandle handle)
    {
        var buffer = new char[512];
        while (true)
        {
            uint length;
            fixed (char* path = buffer)
            {
                length = GetFinalPathNameByHandle(handle, path, (uint)buffer.Length, 0);
            }

            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                var path = new string(buffer, 0, (int)length);
                return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? null
                    : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
                    : path;
            }

            buffer = new char[length + 1];
        }
    }

    /// <summary>The volume holding <paramref name="path"/>, as <c>\\?\Volume{…}\</c>, or null.</summary>
    private static unsafe string? VolumeOf(string path)
    {
        if (VolumePathOf(path) is not { } mountPoint)
        {
            return null;
        }

        var buffer = new char[64];
        fixed (char* name = buffer)
        {
            if (!GetVolumeNameForVolumeMountPoint(mountPoint, name, (uint)buffer.Length))
            {
                return null;
            }
        }

        var volume = new string(buffer);
        var end = volume.IndexOf('\0', StringComparison.Ordinal);
        return end < 0 ? volume : volume[..end];
    }

    /// <summary>The folder <paramref name="path"/>'s volume is mounted at, such as <c>C:\</c>, or null.</summary>
    private static unsafe string? VolumePathOf(string path)
    {
        var buffer = new char[1024];
        fixed (char* name = buffer)
        {
            if (!GetVolumePathName(path, name, (uint)buffer.Length))
            {
                return null;
            }
        }

        var mountPoint = new string(buffer);
        var end = mountPoint.IndexOf('\0', StringComparison.Ordinal);
        return end < 0 ? mountPoint : mountPoint[..end];
    }

    /// <summary>The volume itself, which its journal is read through; its name without the trailing separator names the device.</summary>
    private static SafeFileHandle OpenVolume(string volume) =>
        CreateFile(volume.TrimEnd('\\'), GenericRead, ShareAll, 0, OpenExisting, 0, 0);

    private static SafeFileHandle OpenDirectory(string path) =>
        CreateFile(path, 0, ShareAll, 0, OpenExisting, FileFlagBackupSemantics, 0);

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, nint securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode, void* inBuffer, uint inBufferSize,
        void* outBuffer, uint outBufferSize, out uint bytesReturned, nint overlapped);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial SafeFileHandle OpenFileById(
        SafeFileHandle volumeHint, ref FileIdDescriptor fileId, uint desiredAccess, uint shareMode,
        nint securityAttributes, uint flagsAndAttributes);

    [LibraryImport("kernel32", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);

    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumePathName(string fileName, char* volumePathName, uint length);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, char* volumeName, uint length);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, byte* information, uint length);

    [LibraryImport("ntdll")]
    private static partial int RtlGetLastNtStatus();

    [LibraryImport("ntdll")]
    private static unsafe partial int NtQueryInformationFile(
        SafeFileHandle handle, out IoStatusBlock ioStatus, void* information, uint length, int informationClass);

    /// <summary><c>IO_STATUS_BLOCK</c>: a status or pointer, and a count, each pointer-wide.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public nint Status;
        public nint Information;
    }
}
