using System.Text.Json.Serialization;
using FallbackPlan.Application.Resources;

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
            return Strings.EmailConfiguration_NoServer;
        }

        if (Security is not (null or "starttls" or "tls"))
        {
            return Strings.FormatEmailConfiguration_SecurityInClear(Security);
        }

        if (Port is { } port and (< 1 or > 65535))
        {
            return Strings.FormatEmailConfiguration_PortNotTcp(port);
        }

        if (!IsAddress(From))
        {
            return Strings.FormatEmailConfiguration_FromNotAnAddress(From);
        }

        if (To.Count == 0)
        {
            return Strings.EmailConfiguration_NoRecipient;
        }

        if (To.FirstOrDefault(address => !IsAddress(address)) is { } recipient)
        {
            return Strings.FormatEmailConfiguration_RecipientNotAnAddress(recipient);
        }

        if (User is not null && PasswordEnv is null)
        {
            return Strings.EmailConfiguration_UserWithoutPassword;
        }

        if (User is null && PasswordEnv is not null)
        {
            return Strings.EmailConfiguration_PasswordWithoutUser;
        }

        if (PasswordEnv is { } variable && !IsVariableName(variable))
        {
            return Strings.FormatEmailConfiguration_PasswordEnvNotAName(variable);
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
