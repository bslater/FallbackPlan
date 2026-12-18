using System.Text;
using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The service's own SMTP client (FR-DEST-023, ADR-0233 §4): one message to
/// the configured recipients, over STARTTLS or TLS from the first byte and
/// never in clear, the server's certificate checked, signing in only once the
/// connection is secured, and the password read from the environment
/// variable the configuration names. A send that cannot be made says why, in
/// the server's words where the server refused.
/// </summary>
[TestClass]
public sealed class SmtpMailerTests : IDisposable
{
    private const string Password = "correct horse battery staple";

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(1));

    private static EmailMessage Message => new(
        "FallbackPlan: destination 'vault' has not answered for 8 days",
        "Destination 'vault' has not answered for 8 days.\nA line that starts with a dot:\n.like this one");

    public void Dispose() => _timeout.Dispose();

    [TestMethod]
    public async Task OverStartTls_SignsInAndSends_OnlyOnceTheConnectionIsSecured()
    {
        await using var server = FakeSmtpServer.Start();

        await SendAsync(server, Email(server) with { To = ["owner@example.org", "deputy@example.org"] });

        var commands = server.Commands;
        Assert.IsFalse(commands.Any(command => !command.Secure && !IsClearAllowed(command.Command)),
            $"only EHLO and STARTTLS may cross in clear: {Transcript(commands)}");
        var auth = Assert.ContainsSingle(commands.Where(command => command.Command.StartsWith("AUTH ", StringComparison.Ordinal)));
        Assert.AreEqual("\0backups@example.org\0" + Password, DecodePlain(auth.Command));
        Assert.IsTrue(commands.Any(command => command.Command == "MAIL FROM:<backups@example.org>"), Transcript(commands));
        Assert.IsTrue(commands.Any(command => command.Command == "RCPT TO:<owner@example.org>"), Transcript(commands));
        Assert.IsTrue(commands.Any(command => command.Command == "RCPT TO:<deputy@example.org>"), Transcript(commands));

        var message = Assert.ContainsSingle(server.Messages);
        Assert.Contains("From: backups@example.org\r\n", message, StringComparison.Ordinal);
        Assert.Contains("To: owner@example.org, deputy@example.org\r\n", message, StringComparison.Ordinal);
        Assert.AreEqual(Message.Subject, Subject(message));
        Assert.AreEqual(Message.Body.ReplaceLineEndings("\r\n"), Body(message));
    }

    [TestMethod]
    public async Task OverTlsFromTheFirstByte_SendsNothingInClear()
    {
        await using var server = FakeSmtpServer.Start(tlsFromTheStart: true);

        await SendAsync(server, Email(server) with { Security = "tls" });

        Assert.IsTrue(server.Commands.All(command => command.Secure), Transcript(server.Commands));
        Assert.ContainsSingle(server.Messages);
    }

    [TestMethod]
    public async Task AServerOfferingNoStartTls_IsRefused_AndNeitherPasswordNorMessageCrosses()
    {
        await using var server = FakeSmtpServer.Start(offerStartTls: false);

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(() => SendAsync(server, Email(server)));

        Assert.Contains("STARTTLS", refusal.Message, StringComparison.Ordinal);
        Assert.IsFalse(server.Commands.Any(command => !IsClearAllowed(command.Command) && command.Command != "QUIT"),
            Transcript(server.Commands));
        Assert.IsEmpty(server.Messages);
    }

    [TestMethod]
    public async Task AServerWhoseCertificateIsNotTrusted_IsRefused_AndNeitherPasswordNorMessageCrosses()
    {
        await using var server = FakeSmtpServer.Start();

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(
            () => SmtpMailer.SendAsync(Email(server), Message, Variables, validation: null, _timeout.Token));

        Assert.Contains("certificate", refusal.Message, StringComparison.Ordinal);
        Assert.IsFalse(server.Commands.Any(command => command.Command.StartsWith("AUTH", StringComparison.Ordinal)),
            Transcript(server.Commands));
        Assert.IsEmpty(server.Messages);
    }

    [TestMethod]
    public async Task ARefusedSignIn_IsSaidInTheServersWords_AndNoMessageIsSent()
    {
        await using var server = FakeSmtpServer.Start(authReply: "535 5.7.8 Authentication credentials invalid");

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(() => SendAsync(server, Email(server)));

        Assert.Contains("535 5.7.8 Authentication credentials invalid", refusal.Message, StringComparison.Ordinal);
        Assert.IsFalse(server.Commands.Any(command => command.Command.StartsWith("MAIL", StringComparison.Ordinal)),
            Transcript(server.Commands));
        Assert.IsEmpty(server.Messages);
    }

    [TestMethod]
    public async Task ARefusedRecipient_IsNamed_InTheServersWords()
    {
        await using var server = FakeSmtpServer.Start(refusedRecipient: "deputy@example.org");

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(
            () => SendAsync(server, Email(server) with { To = ["owner@example.org", "deputy@example.org"] }));

        Assert.Contains("deputy@example.org", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("550 5.1.1 No such user here", refusal.Message, StringComparison.Ordinal);
        Assert.IsEmpty(server.Messages);
    }

    [TestMethod]
    public async Task ARefusedSender_IsNamed_InTheServersWords()
    {
        await using var server = FakeSmtpServer.Start();
        server.RefusingMail = true;

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(() => SendAsync(server, Email(server)));

        Assert.AreEqual(
            "'localhost' refused the sender 'backups@example.org': 452 4.3.1 Insufficient system storage",
            refusal.Message);
        Assert.IsEmpty(server.Messages);
    }

    [TestMethod]
    public async Task AServerRefusingAtItsGreeting_IsSaidToHaveRefused_InItsWords()
    {
        await using var server = FakeSmtpServer.Start(greeting: "554 5.3.2 Not accepting mail now");

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(() => SendAsync(server, Email(server)));

        Assert.AreEqual("'localhost' refused greeting: 554 5.3.2 Not accepting mail now", refusal.Message);
        Assert.IsEmpty(server.Messages);
    }

    [TestMethod]
    public async Task ARefusedCommand_IsNamedByItsVerb_InTheServersWords()
    {
        await using var server = FakeSmtpServer.Start();
        server.RefusingHello = true;

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(() => SendAsync(server, Email(server)));

        Assert.AreEqual("'localhost' refused EHLO: 550 5.7.1 Client host rejected", refusal.Message);
        Assert.IsEmpty(server.Messages);
    }

    [TestMethod]
    public async Task AMessageTheServerRefuses_IsSaidToBeRefused_InItsWords()
    {
        await using var server = FakeSmtpServer.Start(queuedReply: "554 5.6.0 Message rejected");

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(() => SendAsync(server, Email(server)));

        Assert.AreEqual("'localhost' refused the message: 554 5.6.0 Message rejected", refusal.Message);
    }

    [TestMethod]
    public async Task APasswordVariableThatIsNotSet_IsNamed_AndNothingIsConnected()
    {
        await using var server = FakeSmtpServer.Start();

        var refusal = await Assert.ThrowsExactlyAsync<EmailNotSentException>(
            () => SmtpMailer.SendAsync(Email(server), Message, _ => null, server.Trusting, _timeout.Token));

        Assert.Contains("FALLBACKPLAN_SMTP_PASSWORD", refusal.Message, StringComparison.Ordinal);
        Assert.AreEqual(0, server.Connections);
    }

    [TestMethod]
    public async Task NoAccount_SendsWithoutSigningIn()
    {
        await using var server = FakeSmtpServer.Start();

        await SendAsync(server, Email(server) with { User = null, PasswordEnv = null });

        Assert.IsFalse(server.Commands.Any(command => command.Command.StartsWith("AUTH", StringComparison.Ordinal)),
            Transcript(server.Commands));
        Assert.ContainsSingle(server.Messages);
    }

    [TestMethod]
    public async Task ASubjectBeyondAscii_ArrivesAsWritten()
    {
        await using var server = FakeSmtpServer.Start();
        const string Subject = "FallbackPlan: destination 'Sauvegarde été' has not answered for 8 days";

        await SmtpMailer.SendAsync(Email(server), Message with { Subject = Subject }, Variables, server.Trusting, _timeout.Token);

        // The client never asks for SMTPUTF8, so a server may take only
        // seven-bit text; the fake reads UTF-8 and would pass a raw subject.
        var message = Assert.ContainsSingle(server.Messages);
        Assert.IsTrue(message.All(char.IsAscii), "the message crosses as seven-bit ASCII");
        Assert.AreEqual(Subject, SmtpMailerTests.Subject(message));
    }

    private static string? Variables(string name) =>
        name == "FALLBACKPLAN_SMTP_PASSWORD" ? Password : null;

    private static EmailConfiguration Email(FakeSmtpServer server) => new()
    {
        Server = "localhost",
        Port = server.Port,
        From = "backups@example.org",
        To = ["owner@example.org"],
        User = "backups@example.org",
        PasswordEnv = "FALLBACKPLAN_SMTP_PASSWORD",
    };

    private static bool IsClearAllowed(string command) =>
        command.StartsWith("EHLO ", StringComparison.Ordinal) || command == "STARTTLS";

    private static string Transcript(IEnumerable<(string Command, bool Secure)> commands) =>
        string.Join(" | ", commands.Select(command => (command.Secure ? "tls " : "clear ") + command.Command));

    private static string DecodePlain(string auth)
    {
        var parts = auth.Split(' ');
        Assert.AreEqual("PLAIN", parts[1], "AUTH PLAIN where the server offers it");
        return Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
    }

    internal static string Subject(string message)
    {
        // A header may be folded onto lines that begin with white space.
        var headers = message[..message.IndexOf("\r\n\r\n", StringComparison.Ordinal)].Replace("\r\n ", " ", StringComparison.Ordinal);
        var header = headers.Split("\r\n").Single(line => line.StartsWith("Subject: ", StringComparison.Ordinal))["Subject: ".Length..];
        return DecodeEncodedWords(header);
    }

    private static string DecodeEncodedWords(string header)
    {
        var words = header.Split(' ');
        if (words.All(word => !word.StartsWith("=?", StringComparison.Ordinal)))
        {
            return header;
        }

        // White space between encoded words is not text (RFC 2047 §6.2), so
        // every word must be encoded or none.
        return string.Concat(words.Select(word =>
        {
            Assert.IsTrue(word.StartsWith("=?utf-8?B?", StringComparison.OrdinalIgnoreCase) && word.EndsWith("?=", StringComparison.Ordinal), word);
            return Encoding.UTF8.GetString(Convert.FromBase64String(word["=?utf-8?B?".Length..^2]));
        }));
    }

    internal static string Body(string message)
    {
        var split = message.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Assert.IsGreaterThan(0, split, "a message has headers, an empty line, then its body");
        Assert.Contains("Content-Transfer-Encoding: base64\r\n", message[..(split + 2)], StringComparison.Ordinal);
        return Encoding.UTF8.GetString(Convert.FromBase64String(message[(split + 4)..].Replace("\r\n", string.Empty, StringComparison.Ordinal)));
    }

    private Task SendAsync(FakeSmtpServer server, EmailConfiguration email) =>
        SmtpMailer.SendAsync(email, Message, Variables, server.Trusting, _timeout.Token);
}
