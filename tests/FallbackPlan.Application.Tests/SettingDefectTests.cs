namespace FallbackPlan.Application.Tests;

/// <summary>
/// What is wrong with a peer's address or a background window a person
/// typed, and why a hub refuses more replicas on a full volume, are each one
/// whole sentence or clause for each case (NFR-UX-002, ADR-0031 Amendment 23).
/// </summary>
/// <remarks>
/// What a person typed stands in a hole, and the forms the grammar reads,
/// "host:port", "[address]:port" and "HH:mm-HH:mm", stay in the sentence as a
/// person types them. Which addresses and windows each reads is held by
/// <see cref="PeerEndpointTests"/> and <see cref="BackgroundWindowTests"/>.
/// </remarks>
[TestClass]
public sealed class SettingDefectTests
{
    [TestMethod]
    [DataRow("[::1", "endpoint '[::1' opens an IPv6 literal and never closes it.")]
    [DataRow("fe80::1", "endpoint 'fe80::1' looks like an IPv6 address with no port; write it as [fe80::1]:<port>.")]
    [DataRow("vault.example:70000", "endpoint 'vault.example:70000' names port 70000, which is not a port.")]
    [DataRow("vault.example", "endpoint 'vault.example' is not host:port.")]
    public void APeerAddress_ThatCannotBeRead_SaysWhyInOneSentence(string text, string defect)
    {
        Assert.IsFalse(PeerEndpoint.TryParse(text, out _, out _, out var said));
        Assert.AreEqual(defect, said);
    }

    [TestMethod]
    [DataRow("nightly", "'nightly': a background window is 'HH:mm-HH:mm' (24-hour, local time).")]
    [DataRow("25:00-06:00", "'25:00-06:00': both ends must be HH:mm (24-hour, local time).")]
    [DataRow("22:00-22:00", "'22:00-22:00': a window that opens and closes at the same time says nothing; omit it to run at any hour.")]
    public void ABackgroundWindow_ThatCannotBeRead_SaysWhyInOneSentence(string text, string defect)
    {
        Assert.IsFalse(BackgroundWindow.TryParse(text, out _, out var said));
        Assert.AreEqual(defect, said);
    }

    [TestMethod]
    public void AVolumeUnderTheFloor_IsSaid_WithWhatIsFreeAndTheFloor()
    {
        Assert.AreEqual(
            $"the volume holding '/srv/vault' has 1000 byte(s) free, under the {DestinationCapacity.FreeSpaceFloorBytes}-byte "
            + "floor this hub leaves for the machine that owns it",
            DestinationCapacity.FloorShortfall("/srv/vault", 1_000));
        Assert.IsNull(DestinationCapacity.FloorShortfall("/srv/vault", DestinationCapacity.FreeSpaceFloorBytes));
    }
}
