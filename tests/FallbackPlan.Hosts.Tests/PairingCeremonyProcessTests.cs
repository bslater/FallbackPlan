using System.Diagnostics;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The pairing ceremony performed by two real operating-system processes
/// (ADR-0030 §2): the shipped Agent and CLI apphosts, each shown the short
/// authentication string and each fed a human's approval on its own standard
/// input. This is the thing every in-process test could not be — the ceremony
/// carried out by two people at two machines, the string compared out of band.
/// </summary>
[TestClass]
public sealed class PairingCeremonyProcessTests : IDisposable
{
    private readonly string _scratch =
        Path.Combine(Path.GetTempPath(), "fbp-pair-process", Guid.NewGuid().ToString("n"));

    private readonly List<Process> _processes = [];

    private static string ApphostPath(string name)
    {
        var fileName = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        Assert.IsTrue(File.Exists(path), $"the {name} apphost is not in the test output directory.");
        return path;
    }

    private Process Start(string apphost, params string[] arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = apphost,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        var process = Process.Start(info)!;
        _processes.Add(process);
        return process;
    }

    [TestMethod]
    public async Task Pairing_TwoRealProcessesApprove_PinEachOther()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        var serviceState = Path.Combine(_scratch, "service-state");
        var consoleState = Path.Combine(_scratch, "console-state");

        // The service waits for a pairing connection on an OS-assigned port and
        // prints which one; the console then dials it.
        var service = Start(
            ApphostPath("FallbackPlan.Agent"),
            "pair", "--state", serviceState, "--remote-interface", "127.0.0.1", "--remote-port", "0", "--label", "service");

        var serviceOutput = new List<string>();
        var port = await ReadUntilAsync(
            service.StandardOutput, serviceOutput, line => TryParsePort(line, out _), timeout.Token);
        Assert.IsTrue(TryParsePort(port, out var boundPort), $"the service never announced a port: {port}");

        var console = Start(
            ApphostPath("FallbackPlan.Cli"),
            "pair", $"127.0.0.1:{boundPort}", "--state", consoleState, "--label", "console");

        // Both humans approve. The approval is buffered into each process's
        // standard input; each consumes it when its ceremony reaches the prompt.
        await service.StandardInput.WriteLineAsync("y");
        await service.StandardInput.FlushAsync(timeout.Token);
        await console.StandardInput.WriteLineAsync("y");
        await console.StandardInput.FlushAsync(timeout.Token);

        var consoleOutput = console.StandardOutput.ReadToEndAsync(timeout.Token);
        var serviceRest = service.StandardOutput.ReadToEndAsync(timeout.Token);

        await service.WaitForExitAsync(timeout.Token);
        await console.WaitForExitAsync(timeout.Token);

        Assert.AreEqual(0, service.ExitCode, await service.StandardError.ReadToEndAsync(timeout.Token));
        Assert.AreEqual(0, console.ExitCode, await console.StandardError.ReadToEndAsync(timeout.Token));

        // Both report a completed pairing, and both wrote a grant file — the
        // ceremony pinned each side to the other.
        Assert.Contains("paired with", await serviceRest, StringComparison.Ordinal);
        Assert.IsTrue(File.Exists(Path.Combine(serviceState, "peers.json")));
        Assert.IsTrue(File.Exists(Path.Combine(consoleState, "peers.json")));

        // The console says each step in a line of its own, the approval's
        // answer after the question it asked on the same line.
        var said = Lines(await consoleOutput);
        var serviceFingerprint = Fingerprint(serviceState);
        Assert.AreEqual($"do the strings match, and do you approve? [y/N] paired with service ({serviceFingerprint}).", said[^1], string.Join(" | ", said));
        AssertCeremony(said, Fingerprint(consoleState), boundPort, serviceFingerprint);
    }

    [TestMethod]
    public async Task Pairing_TheConsoleDeclines_SaysThePairingDidNotComplete()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        var serviceState = Path.Combine(_scratch, "service-state");
        var consoleState = Path.Combine(_scratch, "console-state");
        var service = Start(
            ApphostPath("FallbackPlan.Agent"),
            "pair", "--state", serviceState, "--remote-interface", "127.0.0.1", "--remote-port", "0", "--label", "service");
        var port = await ReadUntilAsync(service.StandardOutput, [], line => TryParsePort(line, out _), timeout.Token);
        Assert.IsTrue(TryParsePort(port, out var boundPort), $"the service never announced a port: {port}");

        var console = Start(
            ApphostPath("FallbackPlan.Cli"),
            "pair", $"127.0.0.1:{boundPort}", "--state", consoleState, "--label", "console");
        await service.StandardInput.WriteLineAsync("y");
        await service.StandardInput.FlushAsync(timeout.Token);
        await console.StandardInput.WriteLineAsync("n");
        await console.StandardInput.FlushAsync(timeout.Token);

        var consoleOutput = console.StandardOutput.ReadToEndAsync(timeout.Token);
        var serviceRest = service.StandardOutput.ReadToEndAsync(timeout.Token);
        await console.WaitForExitAsync(timeout.Token);
        await service.WaitForExitAsync(timeout.Token);

        // The refusal is the declining side's own sentence, quoted as it
        // came. The service approved, and sends its confirmation as the
        // console closes, so it hears the decline or the connection closing
        // first; either is a pairing that did not complete, quoted as the
        // protocol words it.
        const string Answered = "do the strings match, and do you approve? [y/N] pairing did not complete: ";
        Assert.AreEqual(1, console.ExitCode, await consoleOutput);
        var said = Lines(await consoleOutput);
        Assert.AreEqual(Answered + "The operator declined the pairing.", said[^1], string.Join(" | ", said));
        CollectionAssert.Contains(
            new[] { Answered + "The operator declined the pairing.", Answered + "The peer closed before completing the ceremony." },
            Lines(await serviceRest)[^1],
            await serviceRest);
        AssertCeremony(said, Fingerprint(consoleState), boundPort, Fingerprint(serviceState));
        Assert.IsFalse(File.Exists(Path.Combine(consoleState, "peers.json")), "a declined pairing pins nobody");
    }

    private static void AssertCeremony(string[] said, string console, int port, string service)
    {
        Assert.HasCount(6, said, string.Join(" | ", said));
        Assert.AreEqual($"this console is peer {console}", said[0]);

        // A pipe on Windows carries the console's code page, which has no
        // ellipsis: the step ends in the one character it becomes there.
        Assert.AreEqual($"dialling 127.0.0.1:{port} ", said[1][..^1], said[1]);
        Assert.AreEqual($"pairing with service (peer {service})", said[2]);
        Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(said[4], "^compare this string on both devices: .+$"), said[4]);

        // The role is named with what it means, as the agent names it, not
        // by the protocol's name for it.
        Assert.AreEqual("they will record this console as: stores-for-us (this console is a client or a source they store for)", said[3]);
    }

    private static string Fingerprint(string state)
    {
        using var keypair = FallbackPlan.Protocol.PeerKeypairStore.Open(state);
        return keypair.Identity.Fingerprint;
    }

    private static string[] Lines(string text) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    [TestMethod]
    public async Task Cleanup_AfterATestThatLeftAPairingProcessRunning_StopsIt()
    {
        // A test that fails part-way can leave its processes running, and the
        // service's `pair` never stops by itself: it waits for a console for
        // as long as it is left. Cleanup is what stops it. A second instance
        // of this class stands in for the failed test: it starts the service's
        // pairing, sees it announce its port, and is disposed while the
        // service is still waiting.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        Process service;
        using (var failed = new PairingCeremonyProcessTests())
        {
            var started = failed.Start(
                ApphostPath("FallbackPlan.Agent"),
                "pair", "--state", Path.Combine(failed._scratch, "service-state"),
                "--remote-interface", "127.0.0.1", "--remote-port", "0", "--label", "service");
            await ReadUntilAsync(started.StandardOutput, [], line => TryParsePort(line, out _), timeout.Token);

            // A Process of this test's own, which the failed test's cleanup
            // does not dispose, so it can still say whether the process exited.
            service = Process.GetProcessById(started.Id);
        }

        using (service)
        {
            var survived = !service.HasExited;
            if (survived)
            {
                service.Kill(entireProcessTree: true);
                service.WaitForExit(TimeSpan.FromSeconds(30));
            }

            Assert.IsFalse(survived, "cleanup left running the process its test started");
        }
    }

    private static bool TryParsePort(string? line, out int port)
    {
        port = 0;
        if (line is null)
        {
            return false;
        }

        var colon = line.LastIndexOf(':');
        if (colon < 0)
        {
            return false;
        }

        // The tail after the last colon, trimming the trailing " …".
        var tail = new string(line[(colon + 1)..].Where(char.IsDigit).ToArray());
        return int.TryParse(tail, out port) && port is > 0 and <= 65535;
    }

    private static async Task<string> ReadUntilAsync(
        StreamReader reader, List<string> collected, Func<string, bool> predicate, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            collected.Add(line);
            if (predicate(line))
            {
                return line;
            }
        }

        throw new InvalidOperationException(
            $"the process ended before the expected line. Saw:\n{string.Join('\n', collected)}");
    }

    public void Dispose()
    {
        // Every process a test started is stopped here, whether or not the
        // test got as far as its end: the service's pair waits for a console
        // for as long as it is left. Before the scratch directory, which a
        // running process may still hold.
        foreach (var process in _processes)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(30));
            }

            process.Dispose();
        }

        if (Directory.Exists(_scratch))
        {
            try
            {
                Directory.Delete(_scratch, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }
}
