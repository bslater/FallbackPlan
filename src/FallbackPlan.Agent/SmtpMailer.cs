using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using FallbackPlan.Application;

namespace FallbackPlan.Agent;

/// <summary>A message the service sends: a subject and a plain-text body.</summary>
/// <param name="Subject">The subject line.</param>
/// <param name="Body">The body, as plain text.</param>
internal sealed record EmailMessage(string Subject, string Body);

/// <summary>A message that was not sent, and why: in the server's own words where the server refused it.</summary>
public sealed class EmailNotSentException : Exception
{
    /// <summary>Initializes a new instance with no stated reason.</summary>
    public EmailNotSentException()
    {
    }

    /// <summary>Initializes a new instance with a stated reason.</summary>
    /// <param name="message">Why the message was not sent.</param>
    public EmailNotSentException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance with a stated reason and its cause.</summary>
    /// <param name="message">Why the message was not sent.</param>
    /// <param name="innerException">What failed.</param>
    public EmailNotSentException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The service's own SMTP client (ADR-0233 §4): one message, over STARTTLS
/// or TLS from the first byte, never in clear.
/// </summary>
/// <remarks>
/// <para>
/// The server's certificate must be one this machine trusts and must name
/// the server, as any TLS client's must. A server that offers no STARTTLS is
/// not sent to: the alternative is the password and the message in clear.
/// Nothing but the greeting, EHLO and STARTTLS crosses before TLS.
/// </para>
/// <para>
/// The client introduces itself by its own address literal rather than the
/// machine's name, which is the server's to need and not the message's to
/// carry. The body is sent as base64 UTF-8, so no line of it can be read as
/// the end of the message or as a header.
/// </para>
/// </remarks>
internal static class SmtpMailer
{
    /// <summary>How long one message may take, from connecting to the server's acceptance.</summary>
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

    /// <summary>Sends <paramref name="message"/> as <paramref name="email"/> says.</summary>
    /// <param name="email">The server, the security, the sender, the recipients and the account.</param>
    /// <param name="message">What to send.</param>
    /// <param name="readVariable">Reads an environment variable; the account's password is read through it.</param>
    /// <param name="validation">
    /// How the server's certificate is judged, or null for this machine's trust and the server's name.
    /// Only a test passes one.
    /// </param>
    /// <param name="cancellationToken">Abandons the send.</param>
    /// <exception cref="EmailNotSentException">The message was not sent; the exception says why.</exception>
    internal static async Task SendAsync(
        EmailConfiguration email,
        EmailMessage message,
        Func<string, string?> readVariable,
        RemoteCertificateValidationCallback? validation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(readVariable);

        string? password = null;
        if (email.User is { } user)
        {
            password = readVariable(email.PasswordEnv!);
            if (string.IsNullOrEmpty(password))
            {
                throw new EmailNotSentException(
                    $"The environment variable '{email.PasswordEnv}', which holds the password for '{user}', is not set.");
            }
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var where = $"{email.Server}:{email.EffectivePort.ToString(CultureInfo.InvariantCulture)}";
        try
        {
            await SendCoreAsync(email, password, message, validation, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EmailNotSentException(
                $"'{where}' did not take the message within {Deadline.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds.");
        }
        catch (SocketException exception)
        {
            throw new EmailNotSentException($"'{where}' could not be reached: {exception.Message}", exception);
        }
        catch (AuthenticationException exception)
        {
            throw new EmailNotSentException(
                $"The TLS connection to '{where}' was not made: {exception.Message} The server's certificate must "
                + "be one this machine trusts, naming the server.",
                exception);
        }
        catch (IOException exception)
        {
            throw new EmailNotSentException($"The connection to '{where}' failed: {exception.Message}", exception);
        }
    }

    private static async Task SendCoreAsync(
        EmailConfiguration email,
        string? password,
        EmailMessage message,
        RemoteCertificateValidationCallback? validation,
        CancellationToken cancellationToken)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(email.Server, email.EffectivePort, cancellationToken).ConfigureAwait(false);
        var greeting = AddressLiteral(tcp.Client.LocalEndPoint);

        var stream = (Stream)tcp.GetStream();
        if (email.EffectiveSecurity == EmailSecurity.Tls)
        {
            stream = await SecureAsync(stream, email.Server, validation, cancellationToken).ConfigureAwait(false);
        }

        await using (stream.ConfigureAwait(false))
        {
            var session = new Session(stream, email.Server);
            await session.ExpectAsync(220, "greeting", cancellationToken).ConfigureAwait(false);
            var capabilities = await session.CommandAsync($"EHLO {greeting}", 250, cancellationToken).ConfigureAwait(false);

            if (email.EffectiveSecurity == EmailSecurity.StartTls)
            {
                if (!capabilities.Offers("STARTTLS"))
                {
                    throw new EmailNotSentException(
                        $"'{email.Server}' does not offer STARTTLS, and mail is never sent in clear. Name a server "
                        + "that does, or one that takes TLS from the first byte with \"security\": \"tls\".");
                }

                await session.CommandAsync("STARTTLS", 220, cancellationToken).ConfigureAwait(false);
                stream = await SecureAsync(stream, email.Server, validation, cancellationToken).ConfigureAwait(false);
                session = new Session(stream, email.Server);
                capabilities = await session.CommandAsync($"EHLO {greeting}", 250, cancellationToken).ConfigureAwait(false);
            }

            if (email.User is { } user)
            {
                await SignInAsync(session, capabilities, user, password!, cancellationToken).ConfigureAwait(false);
            }

            await session.CommandAsync($"MAIL FROM:<{email.From}>", 250, cancellationToken).ConfigureAwait(false);
            foreach (var recipient in email.To)
            {
                var accepted = await session.SendAsync($"RCPT TO:<{recipient}>", cancellationToken).ConfigureAwait(false);
                if (accepted.Code is not (250 or 251))
                {
                    throw new EmailNotSentException(
                        $"'{email.Server}' refused the recipient '{recipient}': {accepted.Text}");
                }
            }

            await session.CommandAsync("DATA", 354, cancellationToken).ConfigureAwait(false);
            await session.WriteMessageAsync(Compose(email, message, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
            await session.ExpectAsync(250, "the message", cancellationToken).ConfigureAwait(false);

            // The message is the server's now; a goodbye that goes wrong takes nothing from that.
            try
            {
                await session.SendAsync("QUIT", cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task SignInAsync(
        Session session, Reply capabilities, string user, string password, CancellationToken cancellationToken)
    {
        Reply answer;
        if (capabilities.OffersAuth("PLAIN"))
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{user}\0{password}"));
            answer = await session.SendAsync($"AUTH PLAIN {credentials}", cancellationToken).ConfigureAwait(false);
        }
        else if (capabilities.OffersAuth("LOGIN"))
        {
            answer = await session.SendAsync("AUTH LOGIN", cancellationToken).ConfigureAwait(false);
            if (answer.Code == 334)
            {
                answer = await session.SendAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(user)), cancellationToken)
                    .ConfigureAwait(false);
            }

            if (answer.Code == 334)
            {
                answer = await session.SendAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(password)), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            throw new EmailNotSentException(
                $"'{session.Server}' offers no way of signing in this build makes (PLAIN or LOGIN) over TLS.");
        }

        if (answer.Code != 235)
        {
            throw new EmailNotSentException($"'{session.Server}' refused the sign-in as '{user}': {answer.Text}");
        }
    }

    private static async Task<Stream> SecureAsync(
        Stream stream, string server, RemoteCertificateValidationCallback? validation, CancellationToken cancellationToken)
    {
        var tls = new SslStream(stream, leaveInnerStreamOpen: false);
        try
        {
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = server,
                    RemoteCertificateValidationCallback = validation,
                },
                cancellationToken).ConfigureAwait(false);
            return tls;
        }
        catch
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The message as DATA carries it: headers, an empty line, and the body as base64 UTF-8.</summary>
    internal static string Compose(EmailConfiguration email, EmailMessage message, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.Append("Date: ").Append(Rfc5322Date(now)).Append("\r\n");
        text.Append("From: ").Append(email.From).Append("\r\n");
        text.Append("To: ").Append(string.Join(", ", email.To)).Append("\r\n");
        text.Append("Subject: ").Append(EncodeHeader(message.Subject)).Append("\r\n");
        text.Append("Message-ID: <").Append(Guid.NewGuid().ToString("N")).Append('@')
            .Append(email.From[(email.From.IndexOf('@', StringComparison.Ordinal) + 1)..]).Append(">\r\n");
        text.Append("MIME-Version: 1.0\r\n");
        text.Append("Content-Type: text/plain; charset=utf-8\r\n");
        text.Append("Content-Transfer-Encoding: base64\r\n");
        text.Append("\r\n");

        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(message.Body.ReplaceLineEndings("\r\n")));
        for (var start = 0; start < body.Length; start += 76)
        {
            text.Append(body.AsSpan(start, Math.Min(76, body.Length - start))).Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// A header value as written where it is printable ASCII, otherwise as
    /// RFC 2047 encoded words, each whole characters and at most 75 long.
    /// Encoding also keeps a line break in a name from ending the header.
    /// </summary>
    private static string EncodeHeader(string value)
    {
        if (value.All(character => character is >= ' ' and <= '~'))
        {
            return value;
        }

        var words = new List<string>();
        var chunk = new StringBuilder();
        var chunkBytes = 0;
        for (var index = 0; index < value.Length; index++)
        {
            var length = char.IsSurrogatePair(value, index) ? 2 : 1;
            var piece = value.AsSpan(index, length);
            var bytes = Encoding.UTF8.GetByteCount(piece);

            // 45 bytes are 60 base64 characters, which with "=?utf-8?B?" and
            // "?=" make 72, inside an encoded word's 75.
            if (chunkBytes + bytes > 45)
            {
                words.Add(EncodedWord(chunk.ToString()));
                chunk.Clear();
                chunkBytes = 0;
            }

            chunk.Append(piece);
            chunkBytes += bytes;
            index += length - 1;
        }

        words.Add(EncodedWord(chunk.ToString()));
        return string.Join("\r\n ", words);
    }

    private static string EncodedWord(string text) => $"=?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}?=";

    private static string Rfc5322Date(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return utc.ToString("ddd, dd MMM yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " +0000";
    }

    private static string AddressLiteral(EndPoint? local) => local switch
    {
        IPEndPoint { Address.AddressFamily: AddressFamily.InterNetworkV6 } endpoint => $"[IPv6:{endpoint.Address}]",
        IPEndPoint endpoint => $"[{endpoint.Address}]",
        _ => "[127.0.0.1]",
    };

    /// <summary>A reply: its code, and the text of each of its lines after the code.</summary>
    private sealed record Reply(int Code, IReadOnlyList<string> Lines)
    {
        /// <summary>The reply as the server wrote it, its lines joined.</summary>
        public string Text => string.Join(" ", Lines.Select(line => $"{Code.ToString(CultureInfo.InvariantCulture)} {line}"));

        public bool Offers(string extension) =>
            Lines.Skip(1).Any(line => string.Equals(line.Trim(), extension, StringComparison.OrdinalIgnoreCase));

        public bool OffersAuth(string mechanism) =>
            Lines.Skip(1)
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("AUTH ", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("AUTH=", StringComparison.OrdinalIgnoreCase))
                .SelectMany(line => line[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Any(offered => string.Equals(offered, mechanism, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Commands and replies over one stream, read a line at a time so nothing past a reply is consumed.</summary>
    private sealed class Session(Stream stream, string server)
    {
        private readonly byte[] _one = new byte[1];

        public string Server => server;

        public async Task<Reply> CommandAsync(string command, int expected, CancellationToken cancellationToken)
        {
            var reply = await SendAsync(command, cancellationToken).ConfigureAwait(false);
            if (reply.Code != expected)
            {
                throw new EmailNotSentException($"'{server}' refused {Verb(command)}: {reply.Text}");
            }

            return reply;
        }

        public async Task<Reply> SendAsync(string command, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(command + "\r\n"), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return await ReadReplyAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task ExpectAsync(int expected, string what, CancellationToken cancellationToken)
        {
            var reply = await ReadReplyAsync(cancellationToken).ConfigureAwait(false);
            if (reply.Code != expected)
            {
                throw new EmailNotSentException($"'{server}' refused {what}: {reply.Text}");
            }
        }

        public async Task WriteMessageAsync(string message, CancellationToken cancellationToken)
        {
            var lines = message.Split("\r\n");
            var data = new StringBuilder(message.Length + 8);
            foreach (var line in lines.Take(lines.Length - 1))
            {
                // A line that starts with a dot is doubled, so that only the
                // lone dot below ends the message (RFC 5321 §4.5.2).
                data.Append(line.StartsWith('.') ? "." : string.Empty).Append(line).Append("\r\n");
            }

            data.Append(".\r\n");
            await stream.WriteAsync(Encoding.UTF8.GetBytes(data.ToString()), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private static string Verb(string command) =>
            command.StartsWith("EHLO ", StringComparison.Ordinal) ? "EHLO" : command.Split(' ', 2)[0] switch
            {
                "MAIL" => $"the sender ({command[5..]})",
                var verb => verb,
            };

        private async Task<Reply> ReadReplyAsync(CancellationToken cancellationToken)
        {
            var lines = new List<string>();
            while (true)
            {
                var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new EmailNotSentException($"'{server}' closed the connection without answering.");
                if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                {
                    throw new EmailNotSentException($"'{server}' answered with something that is not SMTP: '{line}'.");
                }

                lines.Add(line.Length > 4 ? line[4..] : string.Empty);
                if (line.Length == 3 || line[3] != '-')
                {
                    return new Reply(code, lines);
                }
            }
        }

        private async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var line = new List<byte>();
            while (true)
            {
                if (await stream.ReadAsync(_one, cancellationToken).ConfigureAwait(false) == 0)
                {
                    return line.Count == 0 ? null : Encoding.UTF8.GetString([.. line]);
                }

                if (_one[0] == '\n')
                {
                    return Encoding.UTF8.GetString([.. line]).TrimEnd('\r');
                }

                // A reply line is at most 512 octets (RFC 5321 §4.5.3.1.5); one
                // far past it is a server that will never end its line.
                if (line.Count > 4096)
                {
                    throw new EmailNotSentException($"'{server}' sent a reply line longer than SMTP allows.");
                }

                line.Add(_one[0]);
            }
        }
    }
}
