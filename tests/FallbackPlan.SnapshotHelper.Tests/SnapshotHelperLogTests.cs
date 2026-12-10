using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper's log (ADR-0072 Amendment 5; ADR-0043; FR-SNP-017):
/// events of its own, 4200 to 4299, for its start and its stop, a caller it
/// does not admit, named as the system names it, each volume snapshot it
/// takes, releases or reaps, by name, and each request it refuses, with the
/// reason it answered. Its host writes each record as one line, the agent's
/// line less the sequence its ring numbers records by, where the helper's
/// output goes. Nothing it logs is a file's content or a secret: it reads
/// neither.
/// </summary>
[TestClass]
public sealed partial class SnapshotHelperLogTests
{
    private const string Ext4 = "this root is on ext4 with no volume manager; captures will be live";

    [TestMethod]
    public async Task ItsStart_ATake_ARelease_AndItsStop_AreLogged_EachByItsEventId()
    {
        var log = new RecordingLogger();
        var helper = await RunningHelper.StartAsync(configure: options => options with { Logging = log });
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();
        var path = Path.Combine(volume, "docs");

        var taken = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(path), CancellationToken.None);
        await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);
        await helper.DisposeAsync();

        var started = Single(log, 4200);
        Assert.AreEqual(new LogPath(helper.Address), started.Value("Address"));
        Assert.AreEqual(Self.Account, started.Value("Admitted"));

        var took = Single(log, 4203);
        Assert.AreEqual(taken.Name, took.Value("Name"));
        Assert.AreEqual(new LogPath(path), took.Value("RequestedPath"));
        Assert.AreEqual(new LogPath(taken.Root), took.Value("ShownRoot"));

        Assert.AreEqual(taken.Name, Single(log, 4204).Value("Name"));
        Assert.AreEqual(0, Single(log, 4201).Value("Released"), "nothing was held as it stopped");
        SequenceAssert.AreEqual([4200, 4203, 4204, 4201], [.. log.Records.Select(record => record.EventId)]);
    }

    [TestMethod]
    public async Task ADescription_ChangesNothing_AndIsNotLogged_WhetherItTakesTheKindOrNot()
    {
        // A description is asked as a person types a draft (ADR-0072
        // Amendment 8), so one logged would fill the log with nothing done.
        var log = new RecordingLogger();
        var helper = await RunningHelper.StartAsync(configure: options => options with { Logging = log });
        var client = helper.Client();

        Assert.IsInstanceOfType<HelperMessage.Takes>(await client.AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None));
        Assert.IsInstanceOfType<HelperMessage.Refused>(await client.AskAsync(new HelperMessage.Describe("vss"), CancellationToken.None));
        await helper.DisposeAsync();

        SequenceAssert.AreEqual([4200, 4201], [.. log.Records.Select(record => record.EventId)]);
    }

    [TestMethod]
    [UnprivilegedPlatformCondition(
        TestPlatforms.Any, "root and an administrator are admitted by design, so a refusal is seen only from an account that is neither")]
    public async Task ACallerItDoesNotAdmit_IsLoggedRefused_ByTheNameTheSystemGaveIt()
    {
        var log = new RecordingLogger();
        await using var helper = await RunningHelper.StartAsync(admit: Self.Another, configure: options => options with { Logging = log });

        var answer = await helper.Client().AskAsync(new HelperMessage.Release("anything"), CancellationToken.None);
        Assert.IsInstanceOfType<HelperMessage.Refused>(answer);

        await SnapshotHelperSurfaceTests.Eventually(() => log.Records.Any(record => record.EventId == 4202));
        var refused = Single(log, 4202);
        Assert.AreEqual(LogLevel.Warning, refused.Level);
        Assert.Contains(Self.Account, (string)refused.Value("Peer")!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ATakeOrAReleaseItRefuses_IsLoggedWithTheReasonItAnswered()
    {
        var log = new RecordingLogger();
        await using var helper = await RunningHelper.StartAsync(configure: options => options with { Logging = log });
        var plain = helper.Volumes.None(Path.Combine(helper.Directory, "plain"), Ext4);
        var client = helper.Client();

        var take = (HelperMessage.Refused)await client.AskAsync(new HelperMessage.Take(plain), CancellationToken.None);
        var release = (HelperMessage.Refused)await client.AskAsync(new HelperMessage.Release("fallbackplan-never-taken"), CancellationToken.None);

        var takeRefused = Single(log, 4207);
        Assert.AreEqual(new LogPath(plain), takeRefused.Value("RequestedPath"));
        Assert.AreEqual(take.Reason, takeRefused.Value("Reason"));
        var releaseRefused = Single(log, 4208);
        Assert.AreEqual("fallbackplan-never-taken", releaseRefused.Value("Name"));
        Assert.AreEqual(release.Reason, releaseRefused.Value("Reason"));
    }

    [TestMethod]
    public async Task ARequestOutsideItsProtocol_IsLoggedRefusedWithTheReasonItAnswered()
    {
        var log = new RecordingLogger();
        await using var helper = await RunningHelper.StartAsync(configure: options => options with { Logging = log });

        HelperMessage? answer;
        await using (var raw = await RunningHelper.ConnectRawAsync(helper.Address))
        {
            var body = "{\"version\":1,\"take\":\"/x\",\"device\":\"/dev/sda\"}"u8.ToArray();
            await raw.WriteAsync(new byte[] { 0, 0, 0, (byte)body.Length });
            await raw.WriteAsync(body);
            answer = await SnapshotHelperProtocol.ReadAnswerAsync(raw, CancellationToken.None);
        }

        Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
        await SnapshotHelperSurfaceTests.Eventually(() => log.Records.Any(record => record.EventId == 4209));
        Assert.AreEqual(refused.Reason, Single(log, 4209).Value("Reason"));
    }

    [TestMethod]
    public async Task Reaping_IsLoggedByName_WhatAHelperBeforeItLeft_AndWhatOutlivedADay()
    {
        var log = new RecordingLogger();
        var time = new ManualTime(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        const string Left = "fallbackplan-20261209T000000Z-0000aaaa";
        await using var helper = await RunningHelper.StartAsync(
            configure: options => options with { Logging = log, Time = time, SweepEvery = TimeSpan.FromMilliseconds(20) },
            before: mechanism => mechanism.Leave(Left));
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));

        var held = (HelperMessage.Taken)await helper.Client().AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        time.Advance(TimeSpan.FromHours(25));
        await SnapshotHelperSurfaceTests.Eventually(() => log.Records.Any(record => record.EventId == 4206));

        Assert.AreEqual(Left, Single(log, 4205).Value("Name"));
        Assert.AreEqual(held.Name, Single(log, 4206).Value("Name"));
    }

    [TestMethod]
    public async Task Stopping_ReleasesWhatItHolds_LoggingEach_AndOneItCannotRelease_LeftForTheNextStart()
    {
        var log = new RecordingLogger();
        var helper = await RunningHelper.StartAsync(configure: options => options with { Logging = log });
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();
        var first = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        var second = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        helper.Mechanism.FailReleasesOf = second.Name;

        await helper.DisposeAsync();

        Assert.AreEqual(first.Name, Single(log, 4204).Value("Name"));
        var notReleased = Single(log, 4211);
        Assert.AreEqual(second.Name, notReleased.Value("Name"));
        Assert.IsNotNull(notReleased.Exception);
        Assert.AreEqual(1, Single(log, 4201).Value("Released"));
    }

    [TestMethod]
    public async Task ItsHost_WritesEachRecordAsALine_TheAgentsLessItsSequence_WhereItsOutputGoes()
    {
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var stop = new CancellationTokenSource();
        var output = new SharedWriter();
        var running = SnapshotHelperHost.RunAsync(["--admit", Self.Account, "--address", address], output, TextWriter.Null, stop.Token);
        await SnapshotHelperSurfaceTests.Eventually(() => output.ToString().Contains("  4200 ", StringComparison.Ordinal));
        await stop.CancelAsync();
        Assert.AreEqual(0, await running);
        if (!OperatingSystem.IsWindows())
        {
            Directory.Delete(address, recursive: true);
        }

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var started = Line().Match(Assert.ContainsSingle(lines.Where(line => line.Contains("  4200 ", StringComparison.Ordinal))));
        Assert.IsTrue(started.Success, string.Join('\n', lines));
        Assert.IsTrue(DateTimeOffset.TryParse(started.Groups["time"].Value, CultureInfo.InvariantCulture, out _));
        Assert.AreEqual("information", started.Groups["level"].Value);
        Assert.AreEqual("FallbackPlan.SnapshotHelper.SnapshotHelperServer", started.Groups["category"].Value);
        Assert.Contains(address, started.Groups["message"].Value, StringComparison.Ordinal);
        Assert.ContainsSingle(lines.Where(line => line.Contains("  4201 ", StringComparison.Ordinal)));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a socket's folder is a file system's")]
    [UnsupportedOSPlatform("windows")]
    public async Task ItsHost_AStartThatFails_IsLoggedWithWhy_AsWellAsSaidOnItsErrorStream()
    {
        var directory = RunningHelper.ShortDirectory();
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, (UnixFileMode)0b111_111_111);
        try
        {
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await SnapshotHelperHost.RunAsync(["--admit", Self.Account, "--address", directory], output, error, bound.Token);

            Assert.AreEqual(1, code);
            Assert.Contains(directory, error.ToString(), StringComparison.Ordinal);
            var line = Assert.ContainsSingle(output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains("  4212 ", line, StringComparison.Ordinal);
            Assert.Contains(directory, line, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static RecordedLog Single(RecordingLogger log, int eventId) =>
        Assert.ContainsSingle(log.Records.Where(record => record.EventId == eventId));

    [GeneratedRegex(@"^(?<time>\S+ \S+)  (?<level>\w+)\s+(?<id>\d+)\s+(?<category>\S+)  (?<message>.*)$")]
    private static partial Regex Line();

    /// <summary>A writer two threads may write at once, as the console's is.</summary>
    private sealed class SharedWriter : StringWriter
    {
        private readonly Lock _gate = new();

        public override void Write(char value)
        {
            lock (_gate)
            {
                base.Write(value);
            }
        }

        public override void Write(string? value)
        {
            lock (_gate)
            {
                base.Write(value);
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_gate)
            {
                base.WriteLine(value);
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return base.ToString();
            }
        }
    }
}
