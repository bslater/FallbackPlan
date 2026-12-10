using System.Globalization;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// The snapshot helper's sink (ADR-0043 §1; ADR-0072 Amendment 5): one line a
/// record, the agent's own line less the sequence its ring numbers records by
/// — the time, the level, the event id, the category and the message — written
/// where the helper's output goes, and handed to another sink as well where
/// the host gives one.
/// </summary>
/// <remarks>
/// <para>
/// The agent, as a service, writes its records to a rolling file in its state
/// directory and echoes them to its output. The helper has no state directory,
/// and runs privileged: a file it wrote in a folder the agent's account can
/// change is one that account could point elsewhere. So its output is its log,
/// and each service manager keeps it where only root or the administrators can
/// change it: systemd in the journal, launchd in the file its definition names,
/// and on Windows, where a service's output goes nowhere, the host hands each
/// record to the Application event log instead.
/// </para>
/// <para>
/// No ring and no rotation, and so nothing of <c>FallbackPlan.Diagnostics</c>,
/// which the helper may not reference (ADR-0072 Amendment 3): the managers
/// rotate what they keep. Nothing is redacted, because nothing crosses a
/// boundary: no client reads this log.
/// </para>
/// </remarks>
/// <param name="lines">Where each record's line is written.</param>
/// <param name="time">The clock a record's time is read from.</param>
/// <param name="events">Another sink each record is handed to, by level, event id and line, or null.</param>
internal sealed class HelperLog(TextWriter lines, TimeProvider time, Action<LogLevel, int, string>? events = null) : ILoggerFactory
{
    private static readonly string[] LevelNames = ["trace", "debug", "information", "warning", "error", "critical"];

    private readonly Lock _gate = new();

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    /// <inheritdoc />
    public void AddProvider(ILoggerProvider provider)
    {
        // One sink, the host's; nothing is fanned out to a provider.
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The writer is the host's to close.
    }

    private void Write(LogLevel level, EventId eventId, string category, string message, Exception? exception)
    {
        var text = exception is null ? message : $"{message} [{exception.GetType().FullName}: {exception.Message}]";
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{time.GetUtcNow():u}  {LevelNames[(int)level],-11}  {eventId.Id,-5}  {category}  {text}");
        lock (_gate)
        {
            lines.WriteLine(line);
            lines.Flush();
        }

        events?.Invoke(level, eventId.Id, line);
    }

    private sealed class Logger(HelperLog sink, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is not LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (IsEnabled(logLevel))
            {
                sink.Write(logLevel, eventId, category, formatter(state, exception), exception);
            }
        }
    }
}
