using System.Globalization;
using System.Net.Sockets;
using FallbackPlan.Agent;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The mail the agent sends of a destination away, and the notices beside it,
/// in the pseudo-localised culture (NFR-UX-002, ADR-0031 Amendment 110): what
/// a person reads in their inbox, read as the command line's runs are.
/// </summary>
/// <remarks>
/// <para>
/// The service runs in this process, started inside the culture, with local
/// destinations and a mail server of the test's own. A first pass backs the
/// set up to each destination. In the run that mails, two are then taken away
/// together, so the pass eight days on mails one warning of both; the third is
/// taken away after it, and the pass eight days later mails a warning of its
/// own. The agent then lists the notices.
/// </para>
/// <para>
/// In the run that is refused, the mail server refuses the recipient: nothing
/// is sent, and the notice beside the warning says why in the server's own
/// words. Those are quoted as they came, so the run hands them to the reading
/// with the names it gave its set, its destinations and its mail.
/// </para>
/// <para>
/// In the run that cannot connect, the mail server has stopped before the
/// warning is raised, and the notice beside it says so with the platform's own
/// words for the failed connection. The run asks the platform for those words
/// itself, by the same connection, and hands them to the reading as quoted.
/// </para>
/// <para>
/// The words the code still writes are owed, each by the verb that says it.
/// The list is exact: a word added fails, and one put right leaves the list.
/// </para>
/// </remarks>
[TestClass]
public sealed class MailPseudoLocalisedRunTests : IDisposable
{
    private const string ServerRefusal = "No such user here";

    private static readonly string[] Owed = [];

    private static readonly (string Id, string Name)[] Destinations =
    [
        ("11111111111111111111111111111111", "vault"),
        ("55555555555555555555555555555555", "spare"),
        ("77777777777777777777777777777777", "attic"),
    ];

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly DateTimeOffset _start = DateTimeOffset.Now;

    [TestMethod]
    public async Task ThePseudoLocalisedMail_SaysOnlyItsMessages_AndCutsNoneShort()
    {
        await using var server = FakeSmtpServer.Start();
        var said = await RunAsync(server, async runtime =>
        {
            TakeAway("vault", "spare");
            await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
            TakeAway("attic");
            await PassAsync(runtime, _start.AddDays(16).AddMinutes(2));
        });

        Assert.HasCount(2, server.Messages, "the premise: one mail of the two taken away together, and one of the third");
        foreach (var (_, name) in Destinations)
        {
            Assert.IsTrue(
                said.Any(entry => entry.Verb == "notices" && entry.Line.Contains($"'{name}'", StringComparison.Ordinal)),
                $"the premise: the notices list the warning that '{name}' is away");
        }

        AssertSaysOnlyItsMessages(said, []);
    }

    [TestMethod]
    public async Task ThePseudoLocalisedRefusal_SaysOnlyItsMessages_AndQuotesTheServer()
    {
        await using var server = FakeSmtpServer.Start(refusedRecipient: "owner@example.org");
        var said = await RunAsync(server, async runtime =>
        {
            TakeAway("vault");
            await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        });

        Assert.IsEmpty(server.Messages, "the premise: the server took no mail");
        Assert.IsTrue(
            said.Any(entry => entry.Verb == "notices" && entry.Line.Contains(ServerRefusal, StringComparison.Ordinal)),
            "the premise: the notices say the server's refusal");

        AssertSaysOnlyItsMessages(said, [ServerRefusal]);
    }

    [TestMethod]
    public async Task ThePseudoLocalisedUnreachableServer_SaysOnlyItsMessages_AndQuotesThePlatform()
    {
        var server = FakeSmtpServer.Start();
        var port = server.Port;
        var stopped = false;
        var platform = string.Empty;
        try
        {
            var said = await RunAsync(server, async runtime =>
            {
                await server.DisposeAsync();
                stopped = true;
                platform = await RefusedConnectionAsync(port);
                TakeAway("vault");
                await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
            });

            Assert.IsTrue(
                said.Any(entry => entry.Verb == "notices" && entry.Line.Contains(platform, StringComparison.Ordinal)),
                "the premise: the notices say the platform's words for the failed connection");

            AssertSaysOnlyItsMessages(said, [platform]);
        }
        finally
        {
            if (!stopped)
            {
                await server.DisposeAsync();
            }
        }
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    private void AssertSaysOnlyItsMessages(List<(string Verb, string Line)> said, string[] quoted)
    {
        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, "messages cut short: " + string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said,
            Path.GetDirectoryName(_harness.StateDirectory)!,
            ["docs", "localhost", "owner@example.org", "backups@example.org", .. Destinations.Select(destination => destination.Name), .. quoted]);
        CollectionAssert.AreEqual(
            Owed,
            english,
            "the words the code writes itself: " + string.Join(", ", english.Select(word => $"\"{word}\"")));
    }

    /// <summary>
    /// Every line the mail and the agent's notices say, each with its verb, in
    /// the pseudo-localised culture: the set backed up once to every
    /// destination, then <paramref name="script"/>'s passes.
    /// </summary>
    private async Task<List<(string Verb, string Line)>> RunAsync(FakeSmtpServer server, Func<ServiceRuntime, Task> script)
    {
        var said = new List<(string Verb, string Line)>();
        void Heard(string verb, string text) =>
            said.AddRange(text.Split('\n').Select(line => (verb, line.TrimEnd('\r'))).Where(entry => entry.Item2.Length > 0));

        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = PseudoLocalisedReading.Culture;
        try
        {
            foreach (var (_, name) in Destinations)
            {
                Directory.CreateDirectory(Path.Combine(_harness.WorkPath, name));
            }

            _harness.WriteSourceFile("docs/report.txt", "worth keeping");
            WriteConfiguration(server);
            await _harness.SetupAsync();
            await using var runtime = await ServiceRuntime.StartAsync(
                new ServiceOptions
                {
                    ArchivesRoot = _harness.ArchivesRoot,
                    StateDirectory = _harness.StateDirectory,
                    VolumeIdentityOverride = path =>
                        Array.FindIndex(Destinations, destination => path.Contains(destination.Name, StringComparison.Ordinal)) is var index and >= 0
                            ? (ulong)index + 2
                            : 1UL,
                    EmailCertificateValidation = server.Trusting,
                },
                _timeout.Token);
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            await PassAsync(runtime, _start);
            await script(runtime);

            foreach (var message in server.Messages)
            {
                Heard("mail", SmtpMailerTests.Subject(message));
                Heard("mail", SmtpMailerTests.Body(message));
            }

            Heard("notices", await AgentAsync("notices", "--state", _harness.StateDirectory));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        return said;
    }

    /// <summary>What the platform says of a connection to a port nothing listens on, by the call the mailer makes.</summary>
    private static async Task<string> RefusedConnectionAsync(int port)
    {
        using var tcp = new TcpClient();
        var refused = await Assert.ThrowsExactlyAsync<SocketException>(() => tcp.ConnectAsync("localhost", port));
        return refused.Message;
    }

    private void TakeAway(params string[] names)
    {
        foreach (var name in names)
        {
            Directory.Delete(Path.Combine(_harness.WorkPath, name), recursive: true);
        }
    }

    private async Task PassAsync(ServiceRuntime runtime, DateTimeOffset now)
    {
        var pass = await Scheduler.RunPassAsync(runtime, now, _timeout.Token);
        await pass.Transfers.WaitAsync(_timeout.Token);

        // The pass's drill reads a destination after its transfers, and Windows
        // will not delete a folder holding a file that is open.
        await pass.Drills.WaitAsync(_timeout.Token);
    }

    private async Task<string> AgentAsync(params string[] args)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);
        await AgentHost.RunAsync(args, output, error, _timeout.Token);
        return output.ToString() + error.ToString();
    }

    private void WriteConfiguration(FakeSmtpServer server) =>
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                .. Destinations.Select(destination => new DestinationConfiguration
                {
                    Id = destination.Id,
                    Name = destination.Name,
                    Kind = DestinationKind.LocalPath,
                    Path = Path.Combine(_harness.WorkPath, destination.Name),
                }),
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = [.. Destinations.Select(destination => new SetDestinationReference { Ref = destination.Name })],
                    DirectShip = true,
                },
            ],
            Email = new EmailConfiguration
            {
                Server = "localhost",
                Port = server.Port,
                From = "backups@example.org",
                To = ["owner@example.org"],
            },
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
}
