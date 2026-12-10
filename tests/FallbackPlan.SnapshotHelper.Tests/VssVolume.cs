using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Restricts a test to an elevated, 64-bit process on Windows, which VSS
/// takes a shadow copy for, as CI's Windows runner runs every test (ADR-0072
/// Amendment 9). Elsewhere it is skipped and says which of those it lacks.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class VssConditionAttribute : ConditionBaseAttribute
{
    private readonly string? _skipReason;

    /// <summary>Restricts the test to an elevated, 64-bit process on Windows.</summary>
    public VssConditionAttribute()
        : base(ConditionMode.Include) =>
        _skipReason = TestPlatform.SkipReason(TestPlatforms.Windows, "VSS is Windows's")
            ?? (!Environment.IsPrivilegedProcess
                ? "Requires an elevated process: VSS takes a shadow copy only for an administrator or a backup operator."
                : !Environment.Is64BitProcess
                    ? "Requires a 64-bit process: VSS takes no shadow copy for a requester under WOW64."
                    : null);

    /// <inheritdoc />
    public override bool ShouldRun => _skipReason is null;

    /// <inheritdoc />
    public override string? IgnoreMessage => _skipReason;

    /// <summary>
    /// A group of its own, so that beside a platform condition it narrows the
    /// test to both rather than running it where either holds.
    /// </summary>
    public override string GroupName => "Vss";
}

/// <summary>
/// What a VSS test reads and looks at: a folder of its own under the
/// temporary folder, which CI keeps on the runner's local NTFS disk; the
/// volume the probe finds it on; a file read through a shadow copy's root;
/// the device a root's name links to, as the object manager says; and the
/// shadow copies <c>vssadmin</c> lists, an oracle independent of the helper's
/// own binding.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class VssVolume
{
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>A new folder of the test's own.</summary>
    /// <returns>Its path.</returns>
    public static string NewFolder() => Directory.CreateTempSubdirectory("fbp-vss-").FullName;

    /// <summary>The volume a path is on, as the helper's own probe finds it, failing the test where it offers no shadow copy.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The volume.</returns>
    public static VolumeDescription Describe(string path)
    {
        var volume = new LocalFileSystemSource().DescribeVolume(path);
        Assert.IsInstanceOfType<VolumeSnapshotOffer.Vss>(
            volume.Offer, $"{path} is on {volume.FileSystem} at {volume.MountPoint}, which offers {volume.Offer}");
        return volume;
    }

    /// <summary>A file read through a shadow copy, where the agent would read it.</summary>
    /// <param name="file">The file, where it is declared.</param>
    /// <param name="root">The root the helper answered.</param>
    /// <param name="base">The mount point it answered.</param>
    /// <returns>What the file held when the shadow copy was taken.</returns>
    public static string ReadThrough(string file, string root, string @base)
    {
        var read = SnapshotHelperCapture.ReadPath(file, root, @base, windows: true);
        Assert.IsNotNull(read, $"{file} is not beneath {@base}");
        return File.ReadAllText(read);
    }

    /// <summary>
    /// The device a root's name links to, as the object manager names it, as
    /// <c>\Device\HarddiskVolumeShadowCopy7</c>; null where the name is not
    /// there.
    /// </summary>
    /// <param name="root">A root, as <c>\\?\FallbackPlan-ShadowCopy-...\</c> or <c>D:\</c>.</param>
    /// <returns>The device, or null.</returns>
    public static string? DeviceOf(string root)
    {
        var name = (root.StartsWith(@"\\?\", StringComparison.Ordinal) ? root[4..] : root).TrimEnd('\\');
        var target = new char[1024];
        while (true)
        {
            if (QueryDosDevice(name, target, target.Length) > 0)
            {
                return new string(target, 0, Array.IndexOf(target, '\0'));
            }

            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
            {
                return null;
            }

            target = new char[target.Length * 2];
        }
    }

    /// <summary>Whether <c>vssadmin list shadows</c> lists a shadow copy at a device.</summary>
    /// <param name="device">The device, as the object manager names it, as <see cref="DeviceOf"/> answers.</param>
    /// <returns>Whether it is listed.</returns>
    public static bool Listed(string device) =>
        Shadows()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Contains(@"\\?\GLOBALROOT" + device, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The id of the shadow copy <c>vssadmin list shadows</c> lists at a
    /// device, from the id it lists before the device; null where it lists
    /// none there.
    /// </summary>
    /// <param name="device">The device, as the object manager names it.</param>
    /// <returns>The shadow copy's id, or null.</returns>
    public static Guid? ShadowCopyIdOf(string device)
    {
        Guid? last = null;
        foreach (var line in Shadows().Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("Shadow Copy ID:", StringComparison.Ordinal)
                && Guid.TryParse(line["Shadow Copy ID:".Length..].Trim(), out var id))
            {
                last = id;
            }
            else if (line.StartsWith("Shadow Copy Volume:", StringComparison.Ordinal)
                && string.Equals(line["Shadow Copy Volume:".Length..].Trim(), @"\\?\GLOBALROOT" + device, StringComparison.OrdinalIgnoreCase))
            {
                return last;
            }
        }

        return null;
    }

    /// <summary>The id of every shadow copy <c>vssadmin list shadows</c> lists.</summary>
    /// <returns>The ids.</returns>
    public static IReadOnlySet<Guid> ShadowCopyIds() =>
        Shadows()
            .Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("Shadow Copy ID:", StringComparison.Ordinal))
            .Select(line => Guid.TryParse(line["Shadow Copy ID:".Length..].Trim(), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToHashSet();

    /// <summary>What <c>vssadmin list shadows</c> says, for a failure's message.</summary>
    /// <returns>Its output.</returns>
    public static string Shadows()
    {
        var start = new ProcessStartInfo("vssadmin")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("list");
        start.ArgumentList.Add("shadows");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.IsTrue(process.WaitForExit(TimeSpan.FromSeconds(60)), "vssadmin list shadows did not finish");

        // It exits non-zero where it lists none, so what it says is the answer.
        return output.Result + error.Result;
    }

    [LibraryImport("kernel32", EntryPoint = "QueryDosDeviceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int QueryDosDevice(string deviceName, [Out] char[] targetPath, int max);
}

/// <summary>
/// The helper with its VSS mechanism, running in this process as the test's
/// own elevated account, at a pipe of its own, recording in a key of its own,
/// its probe the real one.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class VssHelper : IAsyncDisposable
{
    private readonly string _records;
    private bool _stopped;

    private VssHelper(string address, string records, SnapshotHelperServer server)
    {
        Address = address;
        _records = records;
        Server = server;
    }

    /// <summary>The helper's pipe.</summary>
    public string Address { get; }

    public SnapshotHelperServer Server { get; }

    /// <summary>A client of this helper, as the agent asks it, waiting as long as a shadow copy may take.</summary>
    /// <returns>The client.</returns>
    public SnapshotHelperClient Client() => new(Address) { AnswerWithin = TimeSpan.FromMinutes(3) };

    /// <summary>The agent's provider, asking this helper, over the real probe.</summary>
    /// <returns>The provider.</returns>
    public SnapshotHelperCapture Provider() => new(new LocalFileSystemSource().DescribeVolume, Client());

    /// <summary>Starts a helper at a pipe of its own.</summary>
    /// <returns>The helper.</returns>
    public static async Task<VssHelper> StartAsync()
    {
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        var records = TestRecordKeys.New();
        var server = await SnapshotHelperServer.StartAsync(
            new SnapshotHelperOptions(address, Self.Account) { Mechanisms = [new VssMechanism(new RegistryShadowCopyRecords(records))] },
            CancellationToken.None);
        return new VssHelper(address, records, server);
    }

    /// <summary>Takes a shadow copy of the volume holding a path, failing the test where it is refused.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The answer.</returns>
    public async Task<HelperMessage.Taken> TakeAsync(string path)
    {
        var answer = await Client().AskAsync(new HelperMessage.Take(path), CancellationToken.None);
        Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
        return taken;
    }

    /// <summary>Stops the helper, which releases what it holds, and deletes its records' key. A second stop does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_stopped)
        {
            _stopped = true;
            await Server.DisposeAsync();
            TestRecordKeys.Delete(_records);
        }
    }
}
