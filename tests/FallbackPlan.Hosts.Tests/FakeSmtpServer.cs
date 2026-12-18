using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using FallbackPlan.Protocol;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// An SMTP server on the loopback that records each command it is sent and
/// whether it arrived over TLS. It speaks enough of RFC 5321, 3207 and 4954
/// to take one message: EHLO, STARTTLS, AUTH PLAIN and LOGIN, MAIL, RCPT,
/// DATA and QUIT.
/// </summary>
internal sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly Lock _gate = new();
    private readonly List<(string Command, bool Secure)> _commands = [];
    private readonly List<string> _messages = [];
    private int _connections;
    private bool _refusingMail;
    private bool _refusingHello;

    private FakeSmtpServer(
        bool tlsFromTheStart, bool offerStartTls, string authReply, string? refusedRecipient, string greeting, string queuedReply)
    {
        TlsFromTheStart = tlsFromTheStart;
        OfferStartTls = offerStartTls;
        AuthReply = authReply;
        RefusedRecipient = refusedRecipient;
        Greeting = greeting;
        QueuedReply = queuedReply;
        Certificate = EphemeralTlsCertificate.Create(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public EphemeralTlsCertificate Certificate { get; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public bool TlsFromTheStart { get; }

    public bool OfferStartTls { get; }

    public string AuthReply { get; }

    public string? RefusedRecipient { get; }

    /// <summary>The line the server opens a connection with.</summary>
    public string Greeting { get; }

    /// <summary>The reply to a message's closing dot.</summary>
    public string QueuedReply { get; }

    public IReadOnlyList<(string Command, bool Secure)> Commands
    {
        get
        {
            lock (_gate)
            {
                return [.. _commands];
            }
        }
    }

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_gate)
            {
                return [.. _messages];
            }
        }
    }

    public int Connections => Volatile.Read(ref _connections);

    /// <summary>Whether MAIL is refused, as a server short of room refuses it for now (RFC 5321 §4.2.5).</summary>
    public bool RefusingMail
    {
        get => Volatile.Read(ref _refusingMail);
        set => Volatile.Write(ref _refusingMail, value);
    }

    /// <summary>Whether EHLO is refused, as a server refuses a client it will not serve.</summary>
    public bool RefusingHello
    {
        get => Volatile.Read(ref _refusingHello);
        set => Volatile.Write(ref _refusingHello, value);
    }

    /// <summary>Accepts the server's own certificate and no other.</summary>
    public RemoteCertificateValidationCallback Trusting =>
        (_, certificate, _, _) => certificate is not null
            && certificate.GetCertHashString() == Certificate.Certificate.GetCertHashString();

    public static FakeSmtpServer Start(
        bool tlsFromTheStart = false,
        bool offerStartTls = true,
        string authReply = "235 2.7.0 Authentication successful",
        string? refusedRecipient = null,
        string greeting = "220 fake.example.org ESMTP ready",
        string queuedReply = "250 2.0.0 Ok: queued") =>
        new(tlsFromTheStart, offerStartTls, authReply, refusedRecipient, greeting, queuedReply);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _accepting;
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Stopping is not a failure.
        }

        _stop.Dispose();
        Certificate.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            Interlocked.Increment(ref _connections);
            using (client)
            {
                try
                {
                    await ServeAsync(client.GetStream());
                }
                catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException)
                {
                    // A client that hangs up, or refuses the certificate, ends its own session.
                }
            }
        }
    }

    private async Task ServeAsync(Stream network)
    {
        Stream stream = network;
        var secure = false;
        if (TlsFromTheStart)
        {
            stream = await SecureAsync(stream);
            secure = true;
        }

        var reader = new LineReader(stream);
        await WriteAsync(stream, Greeting);
        while (await reader.ReadLineAsync(_stop.Token) is { } line)
        {
            Record(line, secure);
            var verb = line.Split(' ', 2)[0].ToUpperInvariant();
            switch (verb)
            {
                case "EHLO" when RefusingHello:
                    await WriteAsync(stream, "550 5.7.1 Client host rejected");
                    break;
                case "EHLO":
                    var capabilities = new List<string> { "fake.example.org" };
                    if (!secure && OfferStartTls)
                    {
                        capabilities.Add("STARTTLS");
                    }

                    if (secure)
                    {
                        capabilities.Add("AUTH PLAIN LOGIN");
                    }

                    capabilities.Add("8BITMIME");
                    for (var i = 0; i < capabilities.Count; i++)
                    {
                        await WriteAsync(stream, $"250{(i == capabilities.Count - 1 ? ' ' : '-')}{capabilities[i]}");
                    }

                    break;
                case "STARTTLS":
                    await WriteAsync(stream, "220 2.0.0 Ready to start TLS");
                    stream = await SecureAsync(stream);
                    reader = new LineReader(stream);
                    secure = true;
                    break;
                case "AUTH":
                    await WriteAsync(stream, AuthReply);
                    break;
                case "MAIL":
                    await WriteAsync(stream, RefusingMail ? "452 4.3.1 Insufficient system storage" : "250 2.1.0 Ok");
                    break;
                case "RCPT":
                    await WriteAsync(
                        stream,
                        RefusedRecipient is { } refused && line.Contains($"<{refused}>", StringComparison.Ordinal)
                            ? "550 5.1.1 No such user here"
                            : "250 2.1.5 Ok");
                    break;
                case "DATA":
                    await WriteAsync(stream, "354 End data with <CR><LF>.<CR><LF>");
                    var message = new StringBuilder();
                    while (await reader.ReadLineAsync(_stop.Token) is { } dataLine && dataLine != ".")
                    {
                        message.Append(dataLine.StartsWith("..", StringComparison.Ordinal) ? dataLine[1..] : dataLine).Append("\r\n");
                    }

                    lock (_gate)
                    {
                        _messages.Add(message.ToString());
                    }

                    await WriteAsync(stream, QueuedReply);
                    break;
                case "QUIT":
                    await WriteAsync(stream, "221 2.0.0 Bye");
                    return;
                default:
                    await WriteAsync(stream, "502 5.5.2 Command not recognised");
                    break;
            }
        }
    }

    private async Task<Stream> SecureAsync(Stream stream)
    {
        var tls = new SslStream(stream, leaveInnerStreamOpen: false);
        await tls.AuthenticateAsServerAsync(Certificate.Certificate, clientCertificateRequired: false, checkCertificateRevocation: false);
        return tls;
    }

    private void Record(string line, bool secure)
    {
        lock (_gate)
        {
            _commands.Add((line, secure));
        }
    }

    private async Task WriteAsync(Stream stream, string line)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"), _stop.Token);
        await stream.FlushAsync(_stop.Token);
    }

    /// <summary>Reads CRLF-terminated lines without reading past the one asked for.</summary>
    private sealed class LineReader(Stream stream)
    {
        private readonly byte[] _one = new byte[1];

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var line = new List<byte>();
            while (true)
            {
                if (await stream.ReadAsync(_one, cancellationToken) == 0)
                {
                    return line.Count == 0 ? null : Encoding.UTF8.GetString([.. line]);
                }

                if (_one[0] == '\n')
                {
                    if (line.Count > 0 && line[^1] == '\r')
                    {
                        line.RemoveAt(line.Count - 1);
                    }

                    return Encoding.UTF8.GetString([.. line]);
                }

                line.Add(_one[0]);
            }
        }
    }
}
