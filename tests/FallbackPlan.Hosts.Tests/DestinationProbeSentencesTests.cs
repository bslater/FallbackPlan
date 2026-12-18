using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a probe found, why an object store cannot be opened, and how far a
/// run's write-behind got, is said in whole sentences
/// (NFR-UX-002, ADR-0031 Amendment 15).
/// </summary>
/// <remarks>
/// A bucket and a container are named differently, so each kind has its own
/// sentence rather than an address in words dropped into one; a peer that
/// lends no bound says so in its own sentence, and blobs that found no room
/// are said in sentences of their own rather than a clause appended. A
/// reason from elsewhere stays a hole after a colon. When a signature
/// lapsed is the same universal stamp in every culture. Whether a destination is
/// reachable is held where the probe runs, in
/// <see cref="ObjectStoreDestinationTests"/> and
/// <see cref="DestinationVerificationTests"/>; this class does not establish
/// FR-DEST-003 or FR-DEST-021.
/// </remarks>
[TestClass]
public sealed class DestinationProbeSentencesTests
{
    private static readonly DestinationConfiguration Bucket = new()
    {
        Id = "d1",
        Name = "cloud",
        Kind = DestinationKind.S3,
        Endpoint = "https://s3.example.test",
        Bucket = "vault",
    };

    private static readonly DestinationConfiguration Container = new()
    {
        Id = "d2",
        Name = "blob",
        Kind = DestinationKind.AzureBlob,
        Account = "acct",
        Container = "vault",
    };

    [TestMethod]
    public void APeerReached_SaysWhatItLends_InASentenceForEach()
    {
        Assert.AreEqual(
            "reached peer.example.test:8443, session established, lending 1048576 byte(s)",
            DestinationProbe.PeerReached("peer.example.test", 8443, 1_048_576));
        Assert.AreEqual(
            "reached peer.example.test:8443, session established, lending unbounded space",
            DestinationProbe.PeerReached("peer.example.test", 8443, 0));
    }

    [TestMethod]
    public void AnObjectStoreProbed_IsNamedAsItsKindIsNamed()
    {
        Assert.AreEqual(
            "reached bucket 'vault' at https://s3.example.test, and the credential is taken",
            DestinationProbe.ObjectStoreReached(Bucket));
        Assert.AreEqual(
            "reached container 'vault' of account 'acct', and the credential is taken",
            DestinationProbe.ObjectStoreReached(Container));

        Assert.AreEqual(
            "could not reach bucket 'vault' at https://s3.example.test: no route",
            DestinationProbe.ObjectStoreUnreachable(Bucket, "no route"));
        Assert.AreEqual(
            "could not reach container 'vault' of account 'acct': no route",
            DestinationProbe.ObjectStoreUnreachable(Container, "no route"));

        Assert.AreEqual(
            "bucket 'vault' at https://s3.example.test did not serve the probe: slow down",
            DestinationProbe.ObjectStoreDidNotServe(Bucket, "slow down"));
        Assert.AreEqual(
            "container 'vault' of account 'acct' did not serve the probe: server busy",
            DestinationProbe.ObjectStoreDidNotServe(Container, "server busy"));
    }

    [TestMethod]
    public void AStoreWithNoCredential_SaysWhichItLacks_AndTheTwoWaysToStoreOne()
    {
        Assert.AreEqual(
            "destination 'cloud' has no access key stored — store one in the console's destination editor, or with "
            + "`fallbackplan destination-credentials cloud`",
            StoreComposition.NoCredential(Bucket));
        Assert.AreEqual(
            "destination 'blob' has no account key or shared access signature stored — store one in the console's "
            + "destination editor, or with `fallbackplan destination-credentials blob`",
            StoreComposition.NoCredential(Container));
    }

    [TestMethod]
    public void ALapsedSignature_SaysWhenItLapsed_InUniversalTime_InTheSameStampInEveryCulture()
    {
        var lapsed = new DateTimeOffset(2026, 5, 6, 17, 8, 0, TimeSpan.FromHours(10));
        const string Expected =
            "the shared access signature stored for destination 'blob' expired at 2026-05-06 07:08 UTC, so nothing "
            + "was sent under it — store a new one in the console's destination editor, or with "
            + "`fallbackplan destination-credentials blob --sas-env`";
        Assert.AreEqual(Expected, StoreComposition.SignatureLapsed("blob", lapsed));

        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            Assert.AreEqual(Expected, StoreComposition.SignatureLapsed("blob", lapsed));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [TestMethod]
    public void AWriteBehindFinished_SaysHowFarItGot_InASentenceForEachCase()
    {
        Assert.AreEqual(
            "3 of the 5 blob(s) the run wrote went up as the run went; the sync that follows sends the rest, "
            + "and the snapshot",
            StoreWriteBehind.Finished(3, 5, 0, stoppedBecause: null));
        Assert.AreEqual(
            "3 of the 5 blob(s) the run wrote went up as the run went; 2 found no room on this machine to wait in; "
            + "the sync that follows sends the rest, and the snapshot",
            StoreWriteBehind.Finished(3, 5, 2, stoppedBecause: null));
        Assert.AreEqual(
            "the run stopped sending its blobs on to it after 1 of 5: the store refused; the sync that follows sends "
            + "the rest, and the snapshot",
            StoreWriteBehind.Finished(1, 5, 0, "the store refused"));
        Assert.AreEqual(
            "the run stopped sending its blobs on to it after 1 of 5: the store refused; 2 found no room on this "
            + "machine to wait in; the sync that follows sends the rest, and the snapshot",
            StoreWriteBehind.Finished(1, 5, 2, "the store refused"));
    }
}
