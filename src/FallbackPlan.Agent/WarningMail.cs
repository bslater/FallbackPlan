using System.Globalization;
using System.Text;
using FallbackPlan.Application;

namespace FallbackPlan.Agent;

/// <summary>
/// Sends each offline warning by email, once, when it is raised (ADR-0233 §4).
/// </summary>
/// <remarks>
/// <para>
/// A warning is owed a message from the pass that raises it until the mail
/// server takes one. The notice keeps when it was sent, so a restart sends
/// nothing again, and a warning acknowledged and raised again is a new
/// warning, owed a message of its own. Every warning a pass owes goes in one
/// message, so a mail server that cannot be reached holds the pass for one
/// send's deadline, not one for each destination.
/// </para>
/// <para>
/// A send that fails is logged and said in a notice beside each warning it
/// carried, in the client's words, and the next pass tries again. The notice
/// goes once the warning is sent, once the warning resolves, and once the
/// installation names no email.
/// </para>
/// </remarks>
internal static class WarningMail
{
    /// <summary>The notice saying a warning was not sent, keyed by the destination the warning names.</summary>
    internal const string FailurePrefix = "destination-offline-email:";

    /// <summary>Sends the offline warnings still owed a message, as of <paramref name="now"/>.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="now">The pass's clock.</param>
    /// <param name="cancellationToken">Abandons the send.</param>
    /// <returns>A task that completes once the warnings are sent, or the send has failed and been said.</returns>
    internal static async Task SendAsync(ServiceRuntime runtime, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var nowMs = (ulong)now.ToUnixTimeMilliseconds();
        var email = runtime.Configuration.Email;
        var owed = email is null
            ? []
            : runtime.Notices.Unacknowledged
                .Where(notice => notice.Key.StartsWith(OfflineWatch.NoticePrefix, StringComparison.Ordinal)
                    && notice.MailedAt is null)
                .ToList();

        var stillOwed = owed.Select(warning => FailurePrefix + DestinationId(warning)).ToHashSet(StringComparer.Ordinal);
        foreach (var failure in runtime.Notices.Unacknowledged.Where(notice =>
            notice.Key.StartsWith(FailurePrefix, StringComparison.Ordinal) && !stillOwed.Contains(notice.Key)))
        {
            runtime.Notices.Resolve(failure.Key, nowMs);
        }

        if (email is null || owed.Count == 0)
        {
            return;
        }

        var log = runtime.LoggerFor(typeof(WarningMail));
        try
        {
            await SmtpMailer.SendAsync(
                email,
                Compose(runtime, owed),
                Environment.GetEnvironmentVariable,
                runtime.Options.EmailCertificateValidation,
                cancellationToken).ConfigureAwait(false);
        }
        catch (EmailNotSentException exception)
        {
            Log.OfflineWarningsNotMailed(log, owed.Count, exception.Message);
            foreach (var warning in owed)
            {
                runtime.Notices.Raise(
                    FailurePrefix + DestinationId(warning),
                    $"The warning that destination '{DestinationName(runtime, warning)}' is away was not sent by email, "
                    + $"and is tried again at each pass until it goes or the destination answers: {exception.Message}",
                    nowMs);
            }

            return;
        }

        foreach (var warning in owed)
        {
            runtime.Notices.MarkMailed(warning.Id, nowMs);
            runtime.Notices.Resolve(FailurePrefix + DestinationId(warning), nowMs);
        }

        Log.OfflineWarningsMailed(log, owed.Count);
    }

    private static EmailMessage Compose(ServiceRuntime runtime, List<Notice> warnings)
    {
        var subject = warnings.Count == 1
            ? $"FallbackPlan: destination '{DestinationName(runtime, warnings[0])}' is away"
            : string.Create(CultureInfo.InvariantCulture, $"FallbackPlan: {warnings.Count} destinations are away");

        var body = new StringBuilder();
        foreach (var warning in warnings)
        {
            body.Append(warning.Message).Append("\n\n");
        }

        body.Append("Each warning is sent once, when it is raised. The service's console shows it until the destination answers.\n");
        return new EmailMessage(subject, body.ToString());
    }

    private static string DestinationId(Notice warning) => warning.Key[OfflineWatch.NoticePrefix.Length..];

    private static string DestinationName(ServiceRuntime runtime, Notice warning)
    {
        var id = DestinationId(warning);
        return runtime.Configuration.Destinations.FirstOrDefault(destination =>
            string.Equals(destination.Id, id, StringComparison.Ordinal))?.Name ?? id;
    }
}
