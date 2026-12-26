namespace FallbackPlan.Diagnostics;

/// <summary>
/// A piece of a record's rendered message: its template's words, or what
/// filled one of its holes (ADR-0238 Amendment 6).
/// </summary>
/// <param name="Text">The piece as rendered for the destination.</param>
/// <param name="Language">
/// The language the piece is said in, by name: the template's words are
/// <see cref="LogRecordRenderer.TemplateLanguage"/>, and what fills a hole
/// names none.
/// </param>
public readonly record struct RenderedPart(string Text, string? Language);
