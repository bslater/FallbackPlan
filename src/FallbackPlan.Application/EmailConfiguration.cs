using System.Text.Json.Serialization;

namespace FallbackPlan.Application;

/// <summary>How a connection to the mail server is secured. There is no third way: mail is never sent in clear.</summary>
public enum EmailSecurity
{
    /// <summary>A plain connection made secure by STARTTLS before anything but the greeting crosses it (RFC 3207).</summary>
    StartTls,

    /// <summary>TLS from the first byte (RFC 8314).</summary>
    Tls,
}

/// <summary>
/// Where the service sends its warnings by email (ADR-0233 §4, FR-DEST-023):
/// the SMTP server, how the connection is secured, the sender, the
/// recipients, and the account it signs in as.
/// </summary>
/// <remarks>
/// The password is never in the file. <see cref="PasswordEnv"/> names the
/// environment variable that holds it, read when a message is sent, as every
/// secret here is read.
/// </remarks>
public sealed record EmailConfiguration
{
    /// <summary>The port where the configuration names none and the security is STARTTLS (RFC 6409).</summary>
    public const int DefaultStartTlsPort = 587;

    /// <summary>The port where the configuration names none and the security is TLS (RFC 8314).</summary>
    public const int DefaultTlsPort = 465;

    /// <summary>The SMTP server's host name, which its certificate must name.</summary>
    [JsonPropertyName("server")]
    public required string Server { get; init; }

    /// <summary>The server's port, or null for the security's own.</summary>
    [JsonPropertyName("port")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Port { get; init; }

    /// <summary><c>starttls</c> or <c>tls</c>; null is <c>starttls</c>.</summary>
    [JsonPropertyName("security")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Security { get; init; }

    /// <summary>The address the mail is from.</summary>
    [JsonPropertyName("from")]
    public required string From { get; init; }

    /// <summary>The addresses the mail is sent to; at least one.</summary>
    [JsonPropertyName("to")]
    public IReadOnlyList<string> To { get; init; } = [];

    /// <summary>The account to sign in as, or null to send without signing in.</summary>
    [JsonPropertyName("user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? User { get; init; }

    /// <summary>The environment variable holding the account's password; named exactly when <see cref="User"/> is.</summary>
    [JsonPropertyName("password_env")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PasswordEnv { get; init; }

    /// <summary>How the connection is secured, the default applied.</summary>
    /// <remarks>Meaningful only once the configuration has been validated, which refuses any other spelling.</remarks>
    [JsonIgnore]
    public EmailSecurity EffectiveSecurity =>
        string.Equals(Security, "tls", StringComparison.Ordinal) ? EmailSecurity.Tls : EmailSecurity.StartTls;

    /// <summary>The port connected to, the security's own where none is stated.</summary>
    [JsonIgnore]
    public int EffectivePort =>
        Port ?? (EffectiveSecurity == EmailSecurity.Tls ? DefaultTlsPort : DefaultStartTlsPort);

    /// <summary>The defect that keeps this configuration from being used, or null where there is none.</summary>
    /// <returns>The defect, naming the field it is in.</returns>
    internal string? Defect()
    {
        if (string.IsNullOrWhiteSpace(Server))
        {
            return "'server' names no SMTP server.";
        }

        if (Security is not (null or "starttls" or "tls"))
        {
            return $"'security' is '{Security}', which this build does not send with; it is 'starttls' or 'tls', "
                + "because mail is never sent in clear.";
        }

        if (Port is { } port and (< 1 or > 65535))
        {
            return $"'port' is {port}, which is not a TCP port (1 to 65535).";
        }

        if (!IsAddress(From))
        {
            return $"'from' is '{From}', which is not a mail address.";
        }

        if (To.Count == 0)
        {
            return "'to' names no recipient.";
        }

        if (To.FirstOrDefault(address => !IsAddress(address)) is { } recipient)
        {
            return $"'to' names '{recipient}', which is not a mail address.";
        }

        if (User is not null && PasswordEnv is null)
        {
            return "'user' is named but 'password_env' is not; the password is read from the environment "
                + "variable 'password_env' names, never from this file.";
        }

        if (User is null && PasswordEnv is not null)
        {
            return "'password_env' is named but 'user' is not; a password is for signing in as an account.";
        }

        if (PasswordEnv is { } variable && !IsVariableName(variable))
        {
            return $"'password_env' is '{variable}', which is not an environment variable name "
                + "(letters, digits and '_', not starting with a digit).";
        }

        return null;
    }

    /// <summary>
    /// A local part, one '@', and a domain, with nothing a mail command would
    /// take for its own syntax. Deliverability is the server's to judge.
    /// </summary>
    private static bool IsAddress(string? address)
    {
        if (address is null)
        {
            return false;
        }

        var at = address.IndexOf('@', StringComparison.Ordinal);
        return at > 0
            && at < address.Length - 1
            && address.IndexOf('@', at + 1) < 0
            && !address.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)
                || character is '<' or '>' or ',' or ';' or '"');
    }

    private static bool IsVariableName(string name) =>
        name.Length > 0
        && !char.IsAsciiDigit(name[0])
        && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
