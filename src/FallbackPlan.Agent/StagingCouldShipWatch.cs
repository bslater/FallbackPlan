using FallbackPlan.Application;

namespace FallbackPlan.Agent;

/// <summary>
/// Resolves the notice ADR-0196 Amendment 4 raised for a staging set whose
/// destinations were all object stores, saying it could ship straight. No
/// set stages now (ADR-0233 §1), so none is raised, and one raised before
/// the upgrade does not stand after it.
/// </summary>
internal static class StagingCouldShipWatch
{
    private const string NoticeKind = "staging-could-ship";

    /// <summary>Resolves every such notice still standing.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="now">The clock.</param>
    public static void Observe(ServiceRuntime runtime, DateTimeOffset now)
    {
        var nowMs = (ulong)now.ToUnixTimeMilliseconds();
        foreach (var notice in runtime.Notices.Unacknowledged)
        {
            if (notice.Kind == NoticeKind)
            {
                runtime.Notices.Resolve(notice.Key, nowMs);
            }
        }
    }
}
