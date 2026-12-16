using FallbackPlan.Api;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// A walk's service as the installation's owner meets it, so that the walk
/// judges what the console shows the owner alone: the restart, the re-point
/// of a replica recorded before its owner published a claim key, and the
/// acknowledgement of a claim, from its replica's row and from the notice it
/// raised (ADR-0036 Amendment 44). What the wrapped service answers stands;
/// the owner's role is added to its description, and the replicas, the
/// devices a re-point can name and the claim's notice to what it lists.
/// </summary>
internal static class InstallationOwner
{
    /// <summary>The replica a claim moved here, waiting on the owner's acknowledgement.</summary>
    internal const string ClaimedReplica = "5c1a0d2e7b3f4a6981c0d2e3f4a5b6c7";

    /// <summary>The replica recorded before its owner published a claim key, which only a re-point moves.</summary>
    internal const string UnclaimableReplica = "9e8d7c6b5a4f3e2d1c0b9a8f7e6d5c4b";

    private const string OldLaptop = "MZXW6YTBOI2DCMRTGQ3TQOJQGE";

    private const string RebuiltLaptop = "NBSWY3DPEB3W64TMMQQGC3DFOI";

    internal static Func<ServiceCommand, ServiceResult> Sees(Func<ServiceCommand, ServiceResult> service)
    {
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        PairingDescriptor[] pairings =
        [
            new(OldLaptop, "old-laptop", "stores-here", now - (90 * 86_400_000UL)),
            new(RebuiltLaptop, "rebuilt-laptop", "stores-here", now - 86_400_000UL),
        ];
        ReplicaAttributionDescriptor[] replicas =
        [
            new(ClaimedReplica, RebuiltLaptop, "rebuilt-laptop", Claimable: true, ClaimAwaitingAcknowledgement: true),
            new(UnclaimableReplica, OldLaptop, "old-laptop", Claimable: false),
        ];
        var claim = new NoticeDescriptor(
            "n-claim", $"replica-claimed:{ClaimedReplica}",
            "A paired device proved the owner's passphrase and claimed a replica stored here.",
            now - 3_600_000UL, null);

        return command => service(command) switch
        {
            ServiceDescriptionResult { SignedInUser: not null } described => described with { SignedInRole = "Owner" },
            PairingsResult listed => new PairingsResult([.. listed.Pairings, .. pairings]),
            ReplicaAttributionsResult listed => new ReplicaAttributionsResult([.. listed.Attributions, .. replicas]),
            NoticesResult listed => new NoticesResult([.. listed.Notices, claim]),
            var answered => command switch
            {
                ListPairingsCommand => new PairingsResult(pairings),
                ListReplicaAttributionsCommand => new ReplicaAttributionsResult(replicas),
                ListNoticesCommand => new NoticesResult([claim]),
                _ => answered,
            },
        };
    }
}
