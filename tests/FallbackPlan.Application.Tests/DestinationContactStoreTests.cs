namespace FallbackPlan.Application.Tests;

/// <summary>
/// When each destination was first seen and last answered (FR-DEST-022,
/// ADR-0233 §4): what the offline warning measures from. First seen is kept
/// once; answered only moves forward; both survive the service.
/// </summary>
[TestClass]
public sealed class DestinationContactStoreTests
{
    private const string Vault = "dddddddddddddddddddddddddddddddd";

    private string _state = null!;

    [TestInitialize]
    public void Initialize() => _state = Directory.CreateTempSubdirectory("fbp-contacts-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_state, recursive: true);

    [TestMethod]
    public void ADestinationFirstSeen_KeepsThatTime()
    {
        var store = DestinationContactStore.Open(_state);

        store.Seen(Vault, 1_000);
        store.Seen(Vault, 5_000);

        var contact = store.Find(Vault)!;
        Assert.AreEqual(1_000UL, contact.FirstSeenAt);
        Assert.IsNull(contact.AnsweredAt, "seen is not answered");
    }

    [TestMethod]
    public void AnAnswer_OnlyMovesForward()
    {
        var store = DestinationContactStore.Open(_state);
        store.Seen(Vault, 1_000);

        store.Answered(Vault, 9_000);
        store.Answered(Vault, 4_000);

        Assert.AreEqual(9_000UL, store.Find(Vault)!.AnsweredAt);
    }

    [TestMethod]
    public void AnAnswerFromADestinationNotYetSeen_SeesItThen()
    {
        var store = DestinationContactStore.Open(_state);

        store.Answered(Vault, 7_000);

        var contact = store.Find(Vault)!;
        Assert.AreEqual(7_000UL, contact.FirstSeenAt);
        Assert.AreEqual(7_000UL, contact.AnsweredAt);
    }

    [TestMethod]
    public void WhatWasRecorded_SurvivesTheService()
    {
        var store = DestinationContactStore.Open(_state);
        store.Seen(Vault, 1_000);
        store.Answered(Vault, 3_000);

        var reopened = DestinationContactStore.Open(_state).Find(Vault)!;

        Assert.AreEqual(1_000UL, reopened.FirstSeenAt);
        Assert.AreEqual(3_000UL, reopened.AnsweredAt);
        Assert.IsNull(DestinationContactStore.Open(_state).Find(new string('e', 32)));
    }
}
