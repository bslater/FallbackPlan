using FallbackPlan.Domain.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Diagnostics.Tests;

/// <summary>
/// A record's message as its template's words and what fills its holes,
/// apart (NFR-UX-002, ADR-0238 Amendment 6): the template is the log's own,
/// written in English, and a value names no language, so a reader can mark
/// each as what it is. Each part is rendered under the same rule as the
/// message (NFR-PRIV-003), so the parts withhold whatever the message does.
/// </summary>
[TestClass]
public sealed class LogRecordPartsTests
{
    private const string Secret = "/home/someone/a-folder-named-for-a-diagnosis";

    private static readonly string Denied = $"Access to the path '{Secret}' is denied.";

    private static LogRecord Record(
        string? template,
        IReadOnlyList<KeyValuePair<string, object?>> values,
        Exception? exception = null) => new(
            Sequence: 9,
            TimestampUnixMilliseconds: 1_722_600_000_000,
            Level: LogLevel.Warning,
            EventId: 4242,
            Category: "FallbackPlan.Test",
            Values: template is null ? values : [.. values, new(LogRecord.OriginalFormatKey, template)],
            ExceptionType: exception?.GetType().FullName,
            ExceptionMessage: exception?.Message);

    private static LogRecord Unreadable() => Record(
        "could not list {Directory} ({Reason})",
        [new("Directory", new LogPath(Secret)), new("Reason", Denied)],
        new UnauthorizedAccessException(Denied));

    [TestMethod]
    public void TheParts_AreTheTemplatesWordsInEnglish_AndEachValueInNoLanguage()
    {
        var parts = LogRecordRenderer.RenderParts(Unreadable(), RenderMode.Full);

        CollectionAssert.AreEqual(
            new RenderedPart[]
            {
                new("could not list ", "en"),
                new(Secret, null),
                new(" (", "en"),
                new(Denied, null),
                new(")", "en"),
            },
            parts.ToArray());
        Assert.AreEqual("en", LogRecordRenderer.TemplateLanguage);
    }

    [TestMethod]
    public void TheParts_Joined_AreTheMessage_WithoutItsException_InEveryMode()
    {
        // The exception is a reader's to show apart, as the descriptor
        // carries it apart; the line for the file keeps it at its end.
        var record = Unreadable();

        foreach (var mode in new[] { RenderMode.Full, RenderMode.Redacted, RenderMode.RedactedWithPaths })
        {
            var joined = string.Concat(LogRecordRenderer.RenderParts(record, mode).Select(part => part.Text));

            Assert.AreEqual(
                $"{joined} [{record.ExceptionType}: {LogRecordRenderer.RenderExceptionMessage(record, mode)}]",
                LogRecordRenderer.Render(record, mode),
                mode.ToString());
        }
    }

    [TestMethod]
    public void TheParts_Redacted_WithholdWhatTheMessageWithholds()
    {
        var parts = LogRecordRenderer.RenderParts(Unreadable(), RenderMode.Redacted);

        Assert.IsFalse(parts.Any(part => part.Text.Contains("a-folder-named-for-a-diagnosis", StringComparison.Ordinal)));
        Assert.AreEqual(new RenderedPart(RedactedRendering.Withheld, null), parts[3]);
        Assert.IsNull(parts[1].Language);
    }

    [TestMethod]
    public void AHoleNoValueFills_IsTheTemplatesOwnWords_AsWritten()
    {
        var parts = LogRecordRenderer.RenderParts(Record("saw {Missing} and {Count:N0}", [new("Count", 3)]), RenderMode.Full);

        CollectionAssert.AreEqual(
            new RenderedPart[] { new("saw {Missing} and ", "en"), new("3", null) },
            parts.ToArray());
    }

    [TestMethod]
    public void ATemplateWithAnUnclosedHole_KeepsTheRestAsWritten()
    {
        var parts = LogRecordRenderer.RenderParts(Record("{Count} left {open", [new("Count", 2)]), RenderMode.Full);

        CollectionAssert.AreEqual(
            new RenderedPart[] { new("2", null), new(" left {open", "en") },
            parts.ToArray());
    }

    [TestMethod]
    public void ARecordWithoutATemplate_IsOnePart_InNoLanguage()
    {
        var record = Record(null, [new("Count", 3), new("Reason", "full")]);

        var part = Assert.ContainsSingle(LogRecordRenderer.RenderParts(record, RenderMode.Full));

        Assert.AreEqual(new RenderedPart(LogRecordRenderer.Render(record, RenderMode.Full), null), part);
    }
}
