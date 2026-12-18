using System.Text;
using FallbackPlan.Agent.Resources;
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
                    Strings.FormatWarningMail_WarningNotSent(DestinationName(runtime, warning), exception.Message),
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
        return new EmailMessage(
            Subject(warnings.Count, DestinationName(runtime, warnings[0])),
            Body(warnings.Select(warning => warning.Message)));
    }

    /// <summary>The mail's subject: the one destination away, or how many are.</summary>
    /// <param name="count">How many destinations the mail warns of; at least one.</param>
    /// <param name="firstName">The first one's name.</param>
    internal static string Subject(int count, string firstName) =>
        count == 1
            ? Strings.FormatWarningMail_SubjectDestinationAway(firstName)
            : Strings.FormatWarningMail_SubjectDestinationsAway(count);

    /// <summary>The mail's body: each warning, then what the mail is.</summary>
    /// <param name="messages">The warnings' texts.</param>
    internal static string Body(IEnumerable<string> messages)
    {
        var body = new StringBuilder();
        foreach (var message in messages)
        {
            body.Append(message).Append("\n\n");
        }

        return body.Append(Strings.WarningMail_EachWarningSentOnce).Append('\n').ToString();
    }

    private static string DestinationId(Notice warning) => warning.Key[OfflineWatch.NoticePrefix.Length..];

    private static string DestinationName(ServiceRuntime runtime, Notice warning)
    {
        var id = DestinationId(warning);
        return runtime.Configuration.Destinations.FirstOrDefault(destination =>
            string.Equals(destination.Id, id, StringComparison.Ordinal))?.Name ?? id;
    }
}
