using Bodu;
using FallbackPlan.Application;

namespace FallbackPlan.Retention;

/// <summary>A snapshot the gate is holding, and why.</summary>
/// <param name="Snapshot">The policy-expired snapshot the set's archive must keep for now.</param>
/// <param name="AwaitingDestinations">The declared destinations that have not received it.</param>
/// <param name="DeferralExceeded">
/// Whether a laggard has been behind longer than the configured bound — the
/// point at which holding quietly becomes hiding a problem, and the gap is
/// raised as a warning requiring action (FR-GC-009).
/// </param>
public sealed record HeldSnapshot(
    SnapshotFact Snapshot, IReadOnlyList<string> AwaitingDestinations, bool DeferralExceeded)
{
    /// <summary>
    /// Whether this is a person's deletion waiting on its copies (FR-GC-013)
    /// rather than expired history a destination has not received. The
    /// destinations named are the ones that have not converged since the
    /// request, and the hold has no deferral bound.
    /// </summary>
    public bool DeletionPending { get; init; }
}

/// <summary>The gate's verdict over a policy's expire-set.</summary>
/// <param name="Expirable">Snapshots every configured destination holds — safe to expire from the set's archive.</param>
/// <param name="Held">Snapshots some destination still lacks — kept, each with its laggards named.</param>
public sealed record GateResult(IReadOnlyList<SnapshotFact> Expirable, IReadOnlyList<HeldSnapshot> Held);

/// <summary>
/// Retention must not outrun replication (FR-GC-009, ADR-0011 Amendment 2):
/// a snapshot leaves the set's archive only when every configured destination of its
/// set holds it. The comparison is publication sequence against synced sequence —
/// a destination whose last successful sync began at or after a snapshot's
/// publication holds it by construction, and no clock is consulted
/// (ADR-0009's posture). Holding extra snapshots costs disk; expiring them
/// costs history that exists nowhere else. The cheaper failure is the
/// default, and the bound on it is a warning, never a silent expiry.
/// </summary>
public static class ReplicationGate
{
    /// <summary>The deferral bound when the policy does not set one.</summary>
    public const int DefaultDeferralDays = 30;

    /// <summary>Applies the gate to a policy's expire-set.</summary>
    /// <param name="expire">What the policy no longer protects (<see cref="RetentionPlanner"/>).</param>
    /// <param name="destinations">The set's declared destination names — all of them, whatever their kind.</param>
    /// <param name="recordFor">The sync ledger row for a destination, or null when never attempted.</param>
    /// <param name="deferralDays">The configured bound, or null for the default.</param>
    /// <param name="nowUnixMilliseconds">The clock — used only to measure how long a laggard has lagged.</param>
    /// <returns>The verdict.</returns>
    public static GateResult Apply(
        IReadOnlyList<SnapshotFact> expire,
        IReadOnlyList<string> destinations,
        Func<string, DestinationSyncRecord?> recordFor,
        int? deferralDays,
        ulong nowUnixMilliseconds) =>
        Apply(expire, destinations, recordFor, keptBy: static (_, _) => true, deferralDays, nowUnixMilliseconds);

    /// <summary>
    /// Applies the gate with per-destination keep-awareness (FR-GC-010): a
    /// destination whose own policy drops a snapshot will never hold it, so
    /// it must never hold up that snapshot's expiry from the set's archive either —
    /// otherwise one narrow destination pins the archive forever.
    /// </summary>
    /// <remarks>
    /// A snapshot a person asked to delete (FR-GC-013) is held on a different
    /// question: not whether a destination has it, but whether one could
    /// still. Any declared destination whose last converge began before the
    /// request may hold the snapshot, or part of it from a pass that was cut
    /// short, and so may one the ledger has no row for: a renamed destination
    /// starts a new row, and a ledger that could not be read starts empty,
    /// while the copy itself is untouched. Only a converge that runs while
    /// the set's archive still lists those keys removes them (ADR-0034 §6), so the archive
    /// keeps the snapshot until each has run one. A destination's own policy
    /// does not excuse it, and there is no deferral bound: a copy left behind
    /// would be kept for ever.
    /// </remarks>
    /// <param name="expire">What the set's policy no longer protects.</param>
    /// <param name="destinations">The set's declared destination names.</param>
    /// <param name="recordFor">The sync ledger row for a destination.</param>
    /// <param name="keptBy">Whether a destination's effective policy keeps a snapshot.</param>
    /// <param name="deferralDays">The configured bound, or null for the default.</param>
    /// <param name="nowUnixMilliseconds">The clock — laggard lag only.</param>
    /// <returns>The verdict.</returns>
    public static GateResult Apply(
        IReadOnlyList<SnapshotFact> expire,
        IReadOnlyList<string> destinations,
        Func<string, DestinationSyncRecord?> recordFor,
        Func<string, SnapshotFact, bool> keptBy,
        int? deferralDays,
        ulong nowUnixMilliseconds)
    {
        ThrowHelper.ThrowIfNull(expire);
        ThrowHelper.ThrowIfNull(destinations);
        ThrowHelper.ThrowIfNull(recordFor);
        ThrowHelper.ThrowIfNull(keptBy);

        var boundMs = (ulong)(deferralDays ?? DefaultDeferralDays) * 24UL * 3_600_000UL;
        var records = destinations.ToDictionary(name => name, recordFor, StringComparer.Ordinal);

        var expirable = new List<SnapshotFact>();
        var held = new List<HeldSnapshot>();
        foreach (var snapshot in expire)
        {
            if (snapshot.DeletionRequest is { } requested)
            {
                var unconverged = destinations
                    .Where(name => (records[name]?.ConvergedSequence ?? 0) < requested)
                    .ToList();
                if (unconverged.Count == 0)
                {
                    expirable.Add(snapshot);
                }
                else
                {
                    held.Add(new HeldSnapshot(snapshot, unconverged, DeferralExceeded: false) { DeletionPending = true });
                }

                continue;
            }

            var awaiting = destinations
                .Where(name => keptBy(name, snapshot)
                    && (records[name]?.SyncedSequence ?? 0) < snapshot.PublicationSequence)
                .ToList();

            if (awaiting.Count == 0)
            {
                expirable.Add(snapshot);
                continue;
            }

            // The laggard's lag, not the snapshot's age: a destination that
            // synced yesterday and misses only this morning's snapshot has
            // lagged a day, however old the archive is. A destination that
            // has never synced has lagged for as long as the snapshot has
            // existed to miss.
            var exceeded = awaiting.Any(name =>
            {
                var since = Math.Max(
                    records[name]?.LastSuccessAt ?? 0, snapshot.CapturedAtUnixMilliseconds);
                return nowUnixMilliseconds > since && nowUnixMilliseconds - since > boundMs;
            });

            held.Add(new HeldSnapshot(snapshot, awaiting, exceeded));
        }

        return new GateResult(expirable, held);
    }
}
