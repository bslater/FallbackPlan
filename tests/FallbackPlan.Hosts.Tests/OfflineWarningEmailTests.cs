using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// An offline warning is sent by email, once, when it is raised (FR-DEST-023,
/// ADR-0233 §4). The pass that raises it sends it to the installation's
/// recipients, and no later pass sends it again, after a restart neither;
/// every warning one pass raises goes in one message. A send that fails is
/// logged, said in a notice beside the warning it was for, and tried again at
/// each pass until it goes or the warning resolves. An installation naming no
/// email sends none, and says no failure.
/// </summary>
[TestClass]
public sealed class OfflineWarningEmailTests : IDisposable
{
    private const string VaultId = "11111111111111111111111111111111";
    private const string SpareId = "55555555555555555555555555555555";

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly LoggingComposition _logging =
        LoggingComposition.Create(new LoggingOptions { Default = LogLevel.Information, RingCapacity = 4096 });

    private readonly DateTimeOffset _start = DateTimeOffset.Now;

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string Spare => Path.Combine(_harness.WorkPath, "spare");

    public void Dispose()
    {
        _timeout.Dispose();
        _logging.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task AWarningRaised_IsSentOnce_NamingTheDestinationHowLongAndItsSets()
    {
        await using var server = FakeSmtpServer.Start();
        await using var runtime = await StartAsync(server, email: true, "vault");
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);

        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));

        // A day on, the warning's text says nine days; it is the same warning.
        await PassAsync(runtime, _start.AddDays(9).AddMinutes(1));

        var message = Assert.ContainsSingle(server.Messages);
        Assert.Contains("'vault'", SmtpMailerTests.Subject(message), StringComparison.Ordinal);
        var body = SmtpMailerTests.Body(message);
        Assert.Contains("'vault'", body, StringComparison.Ordinal);
        Assert.Contains("8 days", body, StringComparison.Ordinal);
        Assert.Contains("'docs'", body, StringComparison.Ordinal);
        Assert.Contains("RCPT TO:<owner@example.org>", string.Join("\n", server.Commands.Select(command => command.Command)), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task WithNoEmailNamed_NothingIsSent_AndTheWarningStandsAlone()
    {
        await using var server = FakeSmtpServer.Start();
        await using var runtime = await StartAsync(server, email: false, "vault");
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);

        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));

        Assert.IsTrue(Standing(runtime, Warning(VaultId)), "the premise: warned");
        Assert.AreEqual(0, server.Connections);
        Assert.IsFalse(Standing(runtime, Failure(VaultId)));
    }

    [TestMethod]
    public async Task ASendThatFails_IsLoggedAndSaidBesideTheWarning_AndTriedAgainUntilItGoes()
    {
        await using var server = FakeSmtpServer.Start();
        await using var runtime = await StartAsync(server, email: true, "vault");
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        server.RefusingMail = true;

        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));

        Assert.IsEmpty(server.Messages);
        var failure = Assert.ContainsSingle(runtime.Notices.Unacknowledged.Where(notice => notice.Key == Failure(VaultId)));
        Assert.Contains("'vault'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("452 4.3.1 Insufficient system storage", failure.Message, StringComparison.Ordinal);
        Assert.IsTrue(Records().Any(record => record.EventId == 3805), "the failure is logged\n" + ServiceLog());

        server.RefusingMail = false;
        await PassAsync(runtime, _start.AddDays(8).AddHours(1));

        Assert.ContainsSingle(server.Messages);
        Assert.IsFalse(Standing(runtime, Failure(VaultId)), "a warning that went is no longer said to have failed");
    }

    [TestMethod]
    public async Task AFailedSend_WhoseWarningResolves_IsNotTriedAgain_AndItsNoticeGoes()
    {
        await using var server = FakeSmtpServer.Start();
        await using var runtime = await StartAsync(server, email: true, "vault");
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        server.RefusingMail = true;
        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        Assert.IsTrue(Standing(runtime, Failure(VaultId)), "the premise: the send failed");
        var tried = server.Connections;

        Directory.CreateDirectory(Vault);
        await PassAsync(runtime, _start.AddDays(9));

        Assert.IsFalse(Standing(runtime, Warning(VaultId)), "the premise: the destination answered");
        Assert.IsFalse(Standing(runtime, Failure(VaultId)));
        Assert.AreEqual(tried, server.Connections, "a warning that resolved is not sent");
    }

    [TestMethod]
    public async Task AFailedSend_IsNoLongerSaid_OnceTheInstallationNamesNoEmail()
    {
        await using var server = FakeSmtpServer.Start();
        await using var runtime = await StartAsync(server, email: true, "vault");
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        server.RefusingMail = true;
        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        Assert.IsTrue(Standing(runtime, Failure(VaultId)), "the premise: the send failed");
        var tried = server.Connections;

        WriteConfiguration(server, email: false, ["vault"]);
        await PassAsync(runtime, _start.AddDays(8).AddHours(1));

        Assert.IsTrue(Standing(runtime, Warning(VaultId)), "the premise: still warned");
        Assert.IsFalse(Standing(runtime, Failure(VaultId)));
        Assert.AreEqual(tried, server.Connections, "nothing is sent where no email is named");
    }

    [TestMethod]
    public async Task AWarningSent_IsNotSentAgain_AfterTheServiceRestarts()
    {
        await using var server = FakeSmtpServer.Start();
        var first = await StartAsync(server, email: true, "vault");
        await using (first)
        {
            await PassAsync(first, _start);
            Directory.Delete(Vault, recursive: true);
            await PassAsync(first, _start.AddDays(8).AddMinutes(1));
            Assert.ContainsSingle(server.Messages, "the premise: sent");
        }

        await using var second = await RunAsync(server);
        await PassAsync(second, _start.AddDays(8).AddHours(1));

        Assert.IsTrue(Standing(second, Warning(VaultId)), "the premise: still warned");
        Assert.ContainsSingle(server.Messages);
    }

    [TestMethod]
    public async Task AWarningAcknowledged_AndRaisedAgain_IsSentAgain()
    {
        await using var server = FakeSmtpServer.Start();
        await using var runtime = await StartAsync(server, email: true, "vault");
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        var warning = Assert.ContainsSingle(runtime.Notices.Unacknowledged.Where(notice => notice.Key == Warning(VaultId)));
        Assert.IsTrue(runtime.Notices.Acknowledge(warning.Id, (ulong)_start.AddDays(8).AddMinutes(2).ToUnixTimeMilliseconds()));

        await PassAsync(runtime, _start.AddDays(8).AddHours(1));

        Assert.IsTrue(Standing(runtime, Warning(VaultId)), "the premise: raised again");
        Assert.HasCount(2, server.Messages);
    }

    [TestMethod]
    public async Task TheWarningsOnePassRaises_GoInOneMessage()
    {
        await using var server = FakeSmtpServer.Start();
        await using var runtime = await StartAsync(server, email: true, "vault", "spare");
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        Directory.Delete(Spare, recursive: true);

        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));

        Assert.IsTrue(Standing(runtime, Warning(VaultId)) && Standing(runtime, Warning(SpareId)), "the premise: both warned");
        var message = Assert.ContainsSingle(server.Messages);
        Assert.Contains("2 destinations", SmtpMailerTests.Subject(message), StringComparison.Ordinal);
        var body = SmtpMailerTests.Body(message);
        Assert.Contains("'vault'", body, StringComparison.Ordinal);
        Assert.Contains("'spare'", body, StringComparison.Ordinal);
    }

    private static string Warning(string destinationId) => OfflineWatch.NoticePrefix + destinationId;

    private static string Failure(string destinationId) => $"destination-offline-email:{destinationId}";

    private static bool Standing(ServiceRuntime runtime, string key) =>
        runtime.Notices.Unacknowledged.Any(notice => notice.Key == key);

    private IReadOnlyList<LogRecord> Records() => _logging.Ring.Read(0, 4096, LogLevel.Information).Records;

    private string ServiceLog() => string.Join(
        Environment.NewLine,
        Records().Select(record =>
            $"{record.EventId} {record.Category}: {string.Join(", ", record.Values.Select(value => $"{value.Key}={value.Value}"))}"));

    private async Task PassAsync(ServiceRuntime runtime, DateTimeOffset now)
    {
        var pass = await Scheduler.RunPassAsync(runtime, now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        // The pass's drill reads the vault after its transfers, and Windows
        // will not delete a folder holding a file that is open.
        await pass.Drills.WaitAsync(Timeout);
    }

    private async Task<ServiceRuntime> StartAsync(FakeSmtpServer server, bool email, params string[] setRefs)
    {
        Directory.CreateDirectory(Vault);
        Directory.CreateDirectory(Spare);
        _harness.WriteSourceFile("docs/report.txt", "worth keeping");
        WriteConfiguration(server, email, setRefs);
        await _harness.SetupAsync();
        return await RunAsync(server);
    }

    private ValueTask<ServiceRuntime> RunAsync(FakeSmtpServer server) =>
        ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                Logging = _logging,
                VolumeIdentityOverride = path =>
                    path.Contains("vault", StringComparison.Ordinal) ? 2UL
                    : path.Contains("spare", StringComparison.Ordinal) ? 3UL
                    : 1UL,
                EmailCertificateValidation = server.Trusting,
            },
            Timeout);

    private void WriteConfiguration(FakeSmtpServer server, bool email, string[] setRefs) =>
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new() { Id = SpareId, Name = "spare", Kind = DestinationKind.LocalPath, Path = Spare },
                new() { Id = VaultId, Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = [.. setRefs.Select(name => new SetDestinationReference { Ref = name })],
                    DirectShip = true,
                },
            ],
            Email = email
                ? new EmailConfiguration
                {
                    Server = "localhost",
                    Port = server.Port,
                    From = "backups@example.org",
                    To = ["owner@example.org"],
                }
                : null,
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
}
