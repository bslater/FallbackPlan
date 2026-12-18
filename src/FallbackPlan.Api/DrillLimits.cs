namespace FallbackPlan.Api;

/// <summary>
/// The words a drill's stated limit opens with on the status matrix's
/// <c>drill_limit</c> (contract 1.27, ADR-0054 Amendment 2), where a client
/// tells one limit from another.
/// </summary>
/// <remarks>
/// The limit is the drill's own sentence, not a code. From contract 1.116 the
/// status row says whether it is the sealed content
/// (<see cref="DestinationStatusDescriptor.DrillContentSealed"/>), so these
/// words are read only from an older service, and from a pair's row written
/// before ledger schema 17, whose limits are in English (ADR-0054 Amendment
/// 13). The console's destination row matches the same words. The drill
/// writes its limit from its resources, whose English opens with these words
/// (ADR-0031 Amendment 9).
/// </remarks>
public static class DrillLimits
{
    /// <summary>
    /// How a write-only set's limit opens: the service holds no content key,
    /// so its drill proves the road back as far as the sealed content.
    /// </summary>
    public const string SealedContentPrefix = "content sealed:";
}
