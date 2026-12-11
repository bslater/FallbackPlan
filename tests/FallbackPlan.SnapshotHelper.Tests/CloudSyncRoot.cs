using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A cloud provider of the test's own: a folder registered as a sync root
/// with the Windows cloud files API, whose files are placeholders made
/// online-only and served, when something reads one, from bytes the test
/// holds. It keeps every range it served. A placeholder made online-only holds
/// none of its bytes, so a read of one that its provider did not serve read
/// something other than the file. No runner has a provider of its own, and the
/// stand-in Hosts.Tests uses names files online-only without the platform
/// knowing, which a shadow copy would not see (ADR-0072 step 5b).
/// </summary>
/// <remarks>
/// The callback the platform calls is a static one, so one sync root is
/// connected at a time; the tests that make one run alone.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class CloudSyncRoot : IDisposable
{
    /// <summary>A file's attribute once its pin state is unpinned: freed to its provider.</summary>
    public const FileAttributes Unpinned = (FileAttributes)0x0010_0000;

    /// <summary>A file's attribute while its content is its provider's to fetch.</summary>
    public const FileAttributes RecallOnDataAccess = (FileAttributes)0x0040_0000;

    private const int CallbackTypeFetchData = 0;
    private const int CallbackTypeNone = unchecked((int)0xffff_ffff);
    private const int OperationTypeTransferData = 0;
    private const ushort HydrationFull = 2;
    private const ushort PopulationAlwaysFull = 3;
    private const uint RegisterDisableOnDemandPopulationOnRoot = 0x2;
    private const uint PlaceholderMarkInSync = 0x2;
    private const uint FileAttributeNormal = 0x80;
    private const int StatusUnsuccessful = unchecked((int)0xC000_0001);

    private static readonly Guid ProviderId = new("6f1a3c52-8e0d-4b7a-9c41-2d5e7f0a9b13");
    private static CloudSyncRoot? s_connected;

    private readonly string _path;
    private readonly Dictionary<string, byte[]> _files;
    private readonly ConcurrentQueue<(string Name, long Offset, long Length)> _served = new();
    private readonly ConcurrentQueue<string> _faults = new();
    private long _connection;
    private bool _registered;

    private CloudSyncRoot(string path, Dictionary<string, byte[]> files)
    {
        _path = path;
        _files = files;
    }

    /// <summary>What the provider served, by file name, offset and length, in the order it served them.</summary>
    public IReadOnlyList<(string Name, long Offset, long Length)> Served => [.. _served];

    /// <summary>What went wrong inside the provider's callback, which cannot throw to its caller.</summary>
    public IReadOnlyList<string> Faults => [.. _faults];

    /// <summary>
    /// Registers <paramref name="path"/>, an empty folder, as a sync root,
    /// connects to it, and makes each of <paramref name="files"/> in it a
    /// placeholder online-only.
    /// </summary>
    /// <param name="path">The folder.</param>
    /// <param name="files">Each file's name and the bytes the provider serves for it.</param>
    /// <returns>The connected sync root.</returns>
    public static CloudSyncRoot Connect(string path, Dictionary<string, byte[]> files)
    {
        Assert.IsNull(s_connected, "one sync root is connected at a time");
        var root = new CloudSyncRoot(path, files);
        try
        {
            root.Register();
            root.ConnectRoot();
            root.CreatePlaceholders();
            return root;
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    /// <summary>How many of a file's bytes the provider served.</summary>
    /// <param name="name">The file's name.</param>
    /// <returns>The bytes served for it, however many times it was asked.</returns>
    public long ServedOf(string name) => _served.Where(served => served.Name == name).Sum(served => served.Length);

    /// <summary>Forgets what was served so far.</summary>
    public void Forget() => _served.Clear();

    /// <inheritdoc />
    public void Dispose()
    {
        if (_connection != 0)
        {
            _ = CfDisconnectSyncRoot(_connection);
            _connection = 0;
        }

        if (ReferenceEquals(s_connected, this))
        {
            s_connected = null;
        }

        if (_registered)
        {
            _ = CfUnregisterSyncRoot(_path);
            _registered = false;
        }
    }

    private void Register()
    {
        fixed (char* name = "FallbackPlan test provider")
        fixed (char* version = "1.0")
        {
            var registration = new SyncRegistration
            {
                StructSize = (uint)sizeof(SyncRegistration),
                ProviderName = name,
                ProviderVersion = version,
                ProviderId = ProviderId,
            };
            var policies = new SyncPolicies
            {
                StructSize = (uint)sizeof(SyncPolicies),
                HydrationPrimary = HydrationFull,
                PopulationPrimary = PopulationAlwaysFull,
            };
            var result = CfRegisterSyncRoot(_path, &registration, &policies, RegisterDisableOnDemandPopulationOnRoot);
            if (result < 0)
            {
                // The cloud files filter may not be loaded on a server
                // edition; load it once and ask again.
                var loaded = Run("fltmc.exe", "load CldFlt");
                result = CfRegisterSyncRoot(_path, &registration, &policies, RegisterDisableOnDemandPopulationOnRoot);
                Assert.IsGreaterThanOrEqualTo(0, result, $"CfRegisterSyncRoot: 0x{result:X8}, after 'fltmc load CldFlt' said: {loaded}");
            }
        }

        _registered = true;
    }

    private void ConnectRoot()
    {
        var table = stackalloc CallbackRegistration[2];
        table[0] = new CallbackRegistration { Type = CallbackTypeFetchData, Callback = &OnFetchData };
        table[1] = new CallbackRegistration { Type = CallbackTypeNone, Callback = null };
        long key;
        s_connected = this;
        var result = CfConnectSyncRoot(_path, table, null, 0, &key);
        Assert.IsGreaterThanOrEqualTo(0, result, $"CfConnectSyncRoot: 0x{result:X8}");
        _connection = key;
    }

    private void CreatePlaceholders()
    {
        var now = DateTime.UtcNow.ToFileTimeUtc();
        foreach (var (name, content) in _files)
        {
            var identity = Encoding.Unicode.GetBytes(name);
            fixed (char* relative = name)
            fixed (byte* identityBytes = identity)
            {
                var info = new PlaceholderCreateInfo
                {
                    RelativeFileName = relative,
                    CreationTime = now,
                    LastAccessTime = now,
                    LastWriteTime = now,
                    ChangeTime = now,
                    FileAttributes = FileAttributeNormal,
                    FileSize = content.Length,
                    FileIdentity = identityBytes,
                    FileIdentityLength = (uint)identity.Length,
                    Flags = PlaceholderMarkInSync,
                };
                uint processed;
                var result = CfCreatePlaceholders(_path, &info, 1, 0, &processed);
                Assert.IsGreaterThanOrEqualTo(0, result, $"CfCreatePlaceholders('{name}'): 0x{result:X8}, its own 0x{info.Result:X8}");
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFetchData(CallbackInfo* info, FetchDataParameters* parameters)
    {
        var root = s_connected;
        if (root is null)
        {
            return;
        }

        try
        {
            var name = Encoding.Unicode.GetString((byte*)info->FileIdentity, (int)info->FileIdentityLength);
            var status = root._files.TryGetValue(name, out var content) ? 0 : StatusUnsuccessful;
            content ??= [];

            // The whole file, whatever range was asked: a transfer that ends
            // at the file's end needs no alignment.
            fixed (byte* bytes = content)
            {
                var operation = new OperationInfo
                {
                    StructSize = (uint)sizeof(OperationInfo),
                    Type = OperationTypeTransferData,
                    ConnectionKey = info->ConnectionKey,
                    TransferKey = info->TransferKey,
                    RequestKey = info->StructSize >= (uint)sizeof(CallbackInfo) ? info->RequestKey : 0,
                };
                var transfer = new TransferDataParameters
                {
                    ParamSize = (uint)sizeof(TransferDataParameters),
                    CompletionStatus = status,
                    Buffer = status == 0 ? bytes : null,
                    Offset = 0,
                    Length = status == 0 ? content.Length : parameters->RequiredLength,
                };
                var result = CfExecute(&operation, &transfer);
                if (result < 0)
                {
                    root._faults.Enqueue($"CfExecute for '{name}': 0x{result:X8}");
                }
                else if (status == 0)
                {
                    root._served.Enqueue((name, 0, content.Length));
                }
                else
                {
                    root._faults.Enqueue($"asked for '{name}', which it does not hold");
                }
            }
        }
        catch (Exception exception)
        {
            root._faults.Enqueue(exception.ToString());
        }
    }

    private static string Run(string file, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        var said = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return $"exit {process.ExitCode}: {said.Trim()}";
    }

    [LibraryImport("cldapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfRegisterSyncRoot(string syncRootPath, SyncRegistration* registration, SyncPolicies* policies, uint registerFlags);

    [LibraryImport("cldapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfUnregisterSyncRoot(string syncRootPath);

    [LibraryImport("cldapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfConnectSyncRoot(
        string syncRootPath, CallbackRegistration* callbackTable, void* callbackContext, uint connectFlags, long* connectionKey);

    [LibraryImport("cldapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfDisconnectSyncRoot(long connectionKey);

    [LibraryImport("cldapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfCreatePlaceholders(
        string baseDirectoryPath, PlaceholderCreateInfo* placeholders, uint count, uint createFlags, uint* entriesProcessed);

    [LibraryImport("cldapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfExecute(OperationInfo* operation, TransferDataParameters* parameters);

    // CF_SYNC_REGISTRATION.
    [StructLayout(LayoutKind.Sequential)]
    private struct SyncRegistration
    {
        public uint StructSize;
        public char* ProviderName;
        public char* ProviderVersion;
        public void* SyncRootIdentity;
        public uint SyncRootIdentityLength;
        public void* FileIdentity;
        public uint FileIdentityLength;
        public Guid ProviderId;
    }

    // CF_SYNC_POLICIES: hydration and population each a primary and a modifier.
    [StructLayout(LayoutKind.Sequential)]
    private struct SyncPolicies
    {
        public uint StructSize;
        public ushort HydrationPrimary;
        public ushort HydrationModifier;
        public ushort PopulationPrimary;
        public ushort PopulationModifier;
        public uint InSync;
        public uint HardLink;
        public uint PlaceholderManagement;
    }

    // CF_CALLBACK_REGISTRATION.
    [StructLayout(LayoutKind.Sequential)]
    private struct CallbackRegistration
    {
        public int Type;
        public delegate* unmanaged<CallbackInfo*, FetchDataParameters*, void> Callback;
    }

    // CF_CALLBACK_INFO, through RequestKey.
    [StructLayout(LayoutKind.Sequential)]
    private struct CallbackInfo
    {
        public uint StructSize;
        public long ConnectionKey;
        public void* CallbackContext;
        public char* VolumeGuidName;
        public char* VolumeDosName;
        public uint VolumeSerialNumber;
        public long SyncRootFileId;
        public void* SyncRootIdentity;
        public uint SyncRootIdentityLength;
        public long FileId;
        public long FileSize;
        public void* FileIdentity;
        public uint FileIdentityLength;
        public char* NormalizedPath;
        public long TransferKey;
        public byte PriorityHint;
        public void* CorrelationVector;
        public void* ProcessInfo;
        public long RequestKey;
    }

    // CF_CALLBACK_PARAMETERS, its FetchData member: the union is 8-aligned.
    [StructLayout(LayoutKind.Explicit)]
    private struct FetchDataParameters
    {
        [FieldOffset(0)]
        public uint ParamSize;

        [FieldOffset(8)]
        public uint Flags;

        [FieldOffset(16)]
        public long RequiredFileOffset;

        [FieldOffset(24)]
        public long RequiredLength;
    }

    // CF_OPERATION_INFO, through RequestKey.
    [StructLayout(LayoutKind.Sequential)]
    private struct OperationInfo
    {
        public uint StructSize;
        public int Type;
        public long ConnectionKey;
        public long TransferKey;
        public void* CorrelationVector;
        public void* SyncStatus;
        public long RequestKey;
    }

    // CF_OPERATION_PARAMETERS, its TransferData member: the union is 8-aligned.
    [StructLayout(LayoutKind.Explicit)]
    private struct TransferDataParameters
    {
        [FieldOffset(0)]
        public uint ParamSize;

        [FieldOffset(8)]
        public uint Flags;

        [FieldOffset(12)]
        public int CompletionStatus;

        [FieldOffset(16)]
        public void* Buffer;

        [FieldOffset(24)]
        public long Offset;

        [FieldOffset(32)]
        public long Length;
    }

    // CF_PLACEHOLDER_CREATE_INFO, its CF_FS_METADATA inline: FILE_BASIC_INFO's
    // four times and attributes, then the size, 8-aligned.
    [StructLayout(LayoutKind.Sequential)]
    private struct PlaceholderCreateInfo
    {
        public char* RelativeFileName;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
        public long FileSize;
        public void* FileIdentity;
        public uint FileIdentityLength;
        public uint Flags;
        public int Result;
        public long CreateUsn;
    }
}
