using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Protocol;
using PeerIdentity = FallbackPlan.Protocol.PeerIdentity;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a pairing's ending, a redeemed invite, a re-pointed replica and a
/// claim say is whole sentences of their own (NFR-UX-002, ADR-0031
/// Amendment 13): which role a peer paired as, whether an ending gave a
/// reason or a grace, and whether an owner is still paired here each choose a
/// sentence rather than a clause.
/// </summary>
/// <remarks>
/// A peer is named by its label and fingerprint in holes of their own, and a
/// reason the other house gave or an error stays a hole after a colon or in
/// brackets. Whether an ending is announced and both houses keep it is held
/// in <see cref="PeerReplicationTests"/> and <see cref="UnpairCommandTests"/>,
/// and what a claim or a re-point changes in
/// <see cref="ClaimAcknowledgementTests"/> and
/// <see cref="ReplicaReattributionTests"/>; this class does not establish
/// FR-DEST-008 or FR-DR-005.
/// </remarks>
[TestClass]
public sealed class PairingSentencesTests : IDisposable
{
    private const string RepositoryIdHex = "0123456789abcdef0123456789abcdef";
    private const ulong PairedAt = 1_722_600_000_000;

    private readonly HostHarness _harness = new();
    private readonly List<PeerKeypair> _keypairs = [];

    [TestMethod]
    public void AnUnpairingThatCannotTellThePeer_SaysWhyInOneLine()
    {
        Assert.AreEqual(
            "'friend.example' is not host:port — the peer will learn of the ending at its next dial.",
            PeerUnpairing.NotAnEndpoint("friend.example"));
        Assert.AreEqual(
            "the peer predates termination notices — it will learn at its next dial.",
            PeerUnpairing.PredatesNotices);
        Assert.AreEqual(
            "could not notify the peer (the connection was refused) — it will learn of the ending at its next dial.",
            PeerUnpairing.CouldNotNotify(new IOException("the connection was refused")));
    }

    [TestMethod]
    public void AnUnpairingThatTellsThePeer_NamesItAndGivesTheOperatorsReason()
    {
        Assert.AreEqual("notified site-two that the peering has ended.", PeerUnpairing.Notified("site-two"));
        Assert.AreEqual("the operator ended the pairing", PeerUnpairing.OperatorEnded);
    }

    [TestMethod]
    public async Task AnEndpointThatIsNotHostAndPort_IsAnsweredBeforeAnythingIsDialled()
    {
        var keypair = Keypair("site-two");
        var grants = PeerGrantStore.Open(Directory.CreateDirectory(_harness.StateDirectory).FullName);
        var grant = new PeerGrant(keypair.Identity, "site-two", PeerRole.StoresHere, PeerTerms.None, PairedAt);

        Assert.AreEqual(
            PeerUnpairing.NotAnEndpoint("friend.example"),
            await PeerUnpairing.TryNotifyTerminationAsync(
                _harness.StateDirectory, grants, grant, "friend.example", CancellationToken.None));
    }

    [TestMethod]
    public void ARedeemedInvite_SaysWhichRoleThePeerPairedAs_InASentenceOfItsOwn()
    {
        Assert.AreEqual(
            "'laptop' (ab:cd) redeemed a pairing invite and is now paired as a source whose backups store here.",
            RemoteServiceListener.Redeemed("laptop", "ab:cd", PeerRole.StoresHere));
        Assert.AreEqual(
            "'laptop' (ab:cd) redeemed a pairing invite and is now paired as a destination that stores for this "
            + "device.",
            RemoteServiceListener.Redeemed("laptop", "ab:cd", PeerRole.StoresForUs));
        Assert.AreEqual(
            "'laptop' (ab:cd) redeemed a pairing invite and is now paired as both a source and a destination.",
            RemoteServiceListener.Redeemed("laptop", "ab:cd", PeerRole.Both));
    }

    [TestMethod]
    public void AnEndedPeering_SaysTheReasonAndTheGraceOnlyWhenItWasGivenThem()
    {
        Assert.AreEqual(
            "Peer 'laptop' (ab:cd) ended the peering: the operator ended the pairing. Data stored for it here is "
            + "yours to keep or evict; it suggests a 30-day grace.",
            RemoteServiceListener.Ended("laptop", "ab:cd", new PeeringTermination("the operator ended the pairing", 30)));
        Assert.AreEqual(
            "Peer 'laptop' (ab:cd) ended the peering: moving house. Data stored for it here is yours to keep or "
            + "evict.",
            RemoteServiceListener.Ended("laptop", "ab:cd", new PeeringTermination("moving house", 0)));
        Assert.AreEqual(
            "Peer 'laptop' (ab:cd) ended the peering. Data stored for it here is yours to keep or evict; it "
            + "suggests a 7-day grace.",
            RemoteServiceListener.Ended("laptop", "ab:cd", new PeeringTermination(string.Empty, 7)));
        Assert.AreEqual(
            "Peer 'laptop' (ab:cd) ended the peering. Data stored for it here is yours to keep or evict.",
            RemoteServiceListener.Ended("laptop", "ab:cd", new PeeringTermination(string.Empty, 0)));
    }

    [TestMethod]
    public void ARePointedReplica_SaysWhoseItIsNowAndWhoseItWas_OnTheRecordAndInTheAnswer()
    {
        var (owners, grants, notices) = Stores();
        var gone = Keypair("gone").Identity.Fingerprint;
        Assert.IsTrue(owners.TryAttribute(RepositoryIdHex, gone));
        var rebuilt = Pair(grants, "rebuilt");

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            ReplicaReattribution.Apply(owners, grants, notices, RepositoryIdHex, rebuilt.Fingerprint, PairedAt),
            out var changed);
        CollectionAssert.AreEqual(
            new[]
            {
                $"Replica {RepositoryIdHex} now belongs to rebuilt ({rebuilt.Fingerprint}); it was attributed to "
                + $"{gone}.",
                $"The next offer or retrieval from {gone} for this repository is refused as stored here for another "
                + "peer.",
                "The recorded reclaim and claim keys, if any, are unchanged — the new owner's passphrase re-derives "
                + "them.",
            },
            changed.Lines.ToArray());
        Assert.AreEqual(
            $"Replica {RepositoryIdHex} was re-pointed by the operator: it now belongs to rebuilt "
            + $"({rebuilt.Fingerprint}) and was attributed to {gone}. The former owner's offers and retrievals for it "
            + "are refused from now on.",
            Assert.ContainsSingle(notices.Unacknowledged).Message);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            ReplicaReattribution.Apply(owners, grants, notices, RepositoryIdHex, rebuilt.Fingerprint, PairedAt),
            out var same);
        Assert.AreEqual(
            $"Replica {RepositoryIdHex} already belongs to rebuilt ({rebuilt.Fingerprint}); nothing changed.",
            Assert.ContainsSingle(same.Lines));
    }

    [TestMethod]
    public void AClaim_NamesTheClaimantAndTheFormerOwner_ByLabelWhilePairedAndByFingerprintAfter()
    {
        var (owners, grants, notices) = Stores();
        var old = Pair(grants, "old laptop");
        var rebuilt = Pair(grants, "rebuilt");
        var rebuiltGrant = grants.Find(rebuilt)!;
        Assert.IsTrue(owners.TryAttribute(RepositoryIdHex, old.Fingerprint));
        Assert.AreEqual(old.Fingerprint, owners.Claim(RepositoryIdHex, rebuilt.Fingerprint));

        ReplicaReattribution.RaiseClaimed(notices, grants, rebuiltGrant, RepositoryIdHex, old.Fingerprint, PairedAt);
        Assert.AreEqual(
            $"'rebuilt' ({rebuilt.Fingerprint}) proved it holds the owner's passphrase and claimed replica "
            + $"{RepositoryIdHex}, which was stored here for old laptop ({old.Fingerprint}). It can read the replica "
            + "now; it cannot delete from it until you acknowledge the claim itself, from the console or with the "
            + "agent's `acknowledge-claim` verb. Acknowledging this notice only dismisses it. If you were not "
            + "expecting a claim, the passphrase may be in the wrong hands: leave the claim unacknowledged and end "
            + "the pairing with 'rebuilt'.",
            Assert.ContainsSingle(notices.Unacknowledged).Message);

        Assert.IsTrue(grants.Revoke(old));
        ReplicaReattribution.RaiseClaimed(notices, grants, rebuiltGrant, RepositoryIdHex, old.Fingerprint, PairedAt);
        Assert.Contains(
            $"which was stored here for {old.Fingerprint}. It can read",
            Assert.ContainsSingle(notices.Unacknowledged).Message,
            StringComparison.Ordinal);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            ReplicaReattribution.AcknowledgeClaim(owners, grants, notices, RepositoryIdHex, PairedAt),
            out var acknowledged);
        CollectionAssert.AreEqual(
            new[]
            {
                $"Acknowledged the claim on replica {RepositoryIdHex}: rebuilt ({rebuilt.Fingerprint}) may now "
                + "instruct retention for it, held to its grant's retention floor like any owner.",
                "Reading it was never held. Nothing else changed.",
            },
            acknowledged.Lines.ToArray());

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            ReplicaReattribution.AcknowledgeClaim(owners, grants, notices, RepositoryIdHex, PairedAt),
            out var again);
        Assert.AreEqual(
            $"No claim on replica {RepositoryIdHex} awaits acknowledgement, so nothing changed; it belongs to "
            + $"rebuilt ({rebuilt.Fingerprint}).",
            Assert.ContainsSingle(again.Lines));

        Assert.IsTrue(grants.Revoke(rebuilt));
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            ReplicaReattribution.AcknowledgeClaim(owners, grants, notices, RepositoryIdHex, PairedAt),
            out var unpaired);
        Assert.AreEqual(
            $"No claim on replica {RepositoryIdHex} awaits acknowledgement, so nothing changed; it belongs to "
            + $"{rebuilt.Fingerprint}.",
            Assert.ContainsSingle(unpaired.Lines));
    }

    public void Dispose()
    {
        foreach (var keypair in _keypairs)
        {
            keypair.Dispose();
        }

        _harness.Dispose();
    }

    private (ReplicaOwnerStore Owners, PeerGrantStore Grants, NoticeStore Notices) Stores()
    {
        var state = Directory.CreateDirectory(_harness.StateDirectory).FullName;
        return (ReplicaOwnerStore.Open(state), PeerGrantStore.Open(state), NoticeStore.Open(state));
    }

    private PeerKeypair Keypair(string label)
    {
        var keypair = PeerKeypairStore.Open(Directory.CreateDirectory(Path.Combine(_harness.WorkPath, label)).FullName);
        _keypairs.Add(keypair);
        return keypair;
    }

    private PeerIdentity Pair(PeerGrantStore grants, string label)
    {
        var identity = Keypair(label).Identity;
        grants.Pin(new PeerGrant(identity, label, PeerRole.StoresHere, PeerTerms.None, PairedAt));
        return identity;
    }
}
