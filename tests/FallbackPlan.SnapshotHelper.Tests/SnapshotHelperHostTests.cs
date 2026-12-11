using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// How the snapshot helper is started (ADR-0072 Amendment 3; FR-SNP-017):
/// naming the one account it admits besides root or the administrators, and
/// optionally an address other than its own. It refuses to start without an
/// account the machine knows, and runs until it is stopped, cleanly even
/// where the stop comes before it listens (ADR-0072 Amendment 5). It gives
/// the helper Btrfs's and ZFS's mechanisms on Linux, VSS's on Windows and
/// APFS's on macOS (ADR-0072 Amendments 4, 9, 14 and 15). It takes the registry key VSS's
/// records are kept in, one beneath the machine's root or the user's, and
/// refuses any other, naming the key it takes by default (ADR-0072
/// Amendment 10).
/// </summary>
[TestClass]
public sealed class SnapshotHelperHostTests
{
    [TestMethod]
    public async Task WithoutAnAccountToAdmit_ItRefusesToStart_AndSaysHowToStartIt()
    {
        var (code, _, error) = await RunAsync([], CancellationToken.None);

        Assert.AreEqual(2, code);
        Assert.Contains("--admit", error, StringComparison.Ordinal);
        Assert.Contains("--records", error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task NamingAnAccountTheMachineDoesNotHave_ItRefusesToStart()
    {
        var (code, _, error) = await RunAsync(["--admit", "no-such-account-fbp-4242"], CancellationToken.None);

        Assert.AreEqual(2, code);
        Assert.Contains("no-such-account-fbp-4242", error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AnArgumentItDoesNotTake_RefusesToStart()
    {
        var (code, _, error) = await RunAsync(["--admit", Self.Account, "--mechanism", "btrfs"], CancellationToken.None);

        Assert.AreEqual(2, code);
        Assert.Contains("--mechanism", error, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow(@"HKEY_USERS\.DEFAULT\Software\FallbackPlan")]
    [DataRow(@"SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies")]
    [DataRow(@"HKEY_LOCAL_MACHINE")]
    public async Task ARecordsKeyItDoesNotRecordIn_RefusesToStart_NamingIt_AndTheKeyItTakesByDefault(string key)
    {
        // At an address of its own and bounded, so a helper that did start
        // ends the test rather than running for ever.
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var (code, _, error) = await RunAsync(["--admit", Self.Account, "--address", address, "--records", key], bound.Token);

        Assert.AreEqual(2, code);
        Assert.Contains(key, error, StringComparison.Ordinal);
        Assert.Contains(ShadowCopyRecordKey.Default, error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task NamingAnAccount_ItListensUntilStopped_AndThenExitsCleanly()
    {
        var directory = RunningHelper.ShortDirectory();
        var address = RunningHelper.AddressFor(directory);
        using var stop = new CancellationTokenSource();
        var output = new StringWriter();
        var error = new StringWriter();

        // Named by its name rather than its number, as a service definition names it.
        var running = SnapshotHelperHost.RunAsync(["--admit", Self.Name, "--address", address], output, error, stop.Token);
        var client = new SnapshotHelperClient(address) { AnswerWithin = TimeSpan.FromSeconds(10) };
        HelperMessage? answer = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (answer is null)
        {
            try
            {
                answer = await client.AskAsync(new HelperMessage.Release("nothing-held"), CancellationToken.None);
            }
            catch (SnapshotHelperUnavailableException) when (DateTime.UtcNow < deadline && !running.IsCompleted)
            {
                await Task.Delay(20);
            }
        }

        Assert.IsInstanceOfType<HelperMessage.Refused>(answer, error.ToString());
        await stop.CancelAsync();

        Assert.AreEqual(0, await running);
        Assert.Contains(address, output.ToString(), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Directory.Delete(address, recursive: true);
        }
    }

    [TestMethod]
    public async Task AsItsHostRunsIt_TheHelperTakesBtrfsZfsAndLvmOnLinux_VssOnWindows_AndApfsOnMacOs()
    {
        // Asked by description, which probes nothing and takes nothing, so
        // an ordinary account learns what the host gave the helper.
        string[] expected = OperatingSystem.IsLinux() ? ["btrfs", "zfs", "lvm"] : OperatingSystem.IsWindows() ? ["vss"] : ["apfs"];
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var stop = new CancellationTokenSource();
        var output = new StringWriter();
        var running = SnapshotHelperHost.RunAsync(["--admit", Self.Account, "--address", address], output, TextWriter.Null, stop.Token);
        try
        {
            var client = new SnapshotHelperClient(address) { AnswerWithin = TimeSpan.FromSeconds(10) };
            foreach (var kind in FallbackPlan.Filesystem.VolumeSnapshotOffer.Kinds)
            {
                var answer = await AskOnceListeningAsync(client, new HelperMessage.Describe(kind), running);

                if (expected.Contains(kind))
                {
                    Assert.AreEqual(new HelperMessage.Takes(kind), answer, output.ToString());
                }
                else
                {
                    Assert.IsInstanceOfType<HelperMessage.Refused>(answer, $"{kind}: {answer}");
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            Assert.AreEqual(0, await running, output.ToString());
            if (!OperatingSystem.IsWindows())
            {
                Directory.Delete(address, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task StoppedBeforeItListens_ItExitsCleanly_AndLeavesNoSocket()
    {
        // A service manager's stop can arrive while the helper is still
        // starting: after it took its address, before it has reaped.
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        var error = new StringWriter();

        var code = await SnapshotHelperHost.RunAsync(
            ["--admit", Self.Account, "--address", address], TextWriter.Null, error, new CancellationToken(canceled: true));

        Assert.AreEqual(0, code, error.ToString());
        if (!OperatingSystem.IsWindows())
        {
            Assert.IsFalse(File.Exists(SnapshotHelperAddress.SocketIn(address)), "no socket is left");
            Directory.Delete(address, recursive: true);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a socket's folder is a file system's")]
    [UnsupportedOSPlatform("windows")]
    public async Task AnAddressItMayNotListenAt_EndsItWithASayingWhy()
    {
        var directory = RunningHelper.ShortDirectory();
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, (UnixFileMode)0b111_111_111);
        try
        {
            // Bounded, so a helper that did start ends the test rather than
            // running for ever.
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var (code, _, error) = await RunAsync(["--admit", Self.Account, "--address", directory], bound.Token);

            Assert.AreEqual(1, code);
            Assert.Contains(directory, error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Asks a helper that is starting, once it listens.</summary>
    /// <param name="client">The client.</param>
    /// <param name="request">The request.</param>
    /// <param name="running">The helper's run, which ends the wait where it did not start.</param>
    /// <returns>The answer.</returns>
    internal static async Task<HelperMessage> AskOnceListeningAsync(SnapshotHelperClient client, HelperMessage request, Task running)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            try
            {
                return await client.AskAsync(request, CancellationToken.None);
            }
            catch (SnapshotHelperUnavailableException) when (DateTime.UtcNow < deadline && !running.IsCompleted)
            {
                await Task.Delay(20);
            }
        }
    }

    private static async Task<(int Code, string Output, string Error)> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await SnapshotHelperHost.RunAsync(args, output, error, cancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
