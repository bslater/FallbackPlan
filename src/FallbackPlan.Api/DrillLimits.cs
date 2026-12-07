namespace FallbackPlan.Api;

/// <summary>
/// The words a drill's stated limit opens with on the status matrix's
/// <c>drill_limit</c> (contract 1.27, ADR-0054 Amendment 2), where a client
/// tells one limit from another.
/// </summary>
/// <remarks>
/// The limit is the drill's own sentence, not a code, so a client that draws
/// a write-only set's limit apart from any other reads it by how it opens.
/// The console's destination row matches the same words.
/// </remarks>
public static class DrillLimits
{
    /// <summary>
    /// How a write-only set's limit opens: the service holds no content key,
    /// so its drill proves the road back as far as the sealed content.
    /// </summary>
    public const string SealedContentPrefix = "content sealed:";
}
