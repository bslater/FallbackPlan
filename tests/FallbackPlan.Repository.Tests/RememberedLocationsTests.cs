using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Repository.Tests;

/// <summary>
/// What a reader remembers of where records are
/// ([ADR-0227](../../docs/adr/0227-a-restore-asks-the-catalogue-where-a-record-is-once.md)):
/// the answers its location source gave, for the reads that follow the read
/// ahead that asked. It holds a bounded number, the oldest let go first, so
/// what it costs is stated by its capacity and not by the restore's size
/// (NFR-PERF-001). It remembers nothing the source could not answer, so a
/// record the catalogue did not know is asked again rather than taken as
/// known to be nowhere. NFR-PERF-009: located reads, at one catalogue query
/// a record.
/// </summary>
[TestClass]
public sealed class RememberedLocationsTests
{
    [TestMethod]
    public void ALocationRemembered_IsAnsweredWithoutAsking()
    {
        var remembered = new RememberedLocations(capacity: 4);
        remembered.Remember(Object(1), Location(1));

        Assert.IsTrue(remembered.TryRecall(Object(1), out var location));
        Assert.AreEqual(Location(1), location);
        Assert.IsFalse(remembered.TryRecall(Object(2), out _));
    }

    [TestMethod]
    public void PastItsCapacity_TheOldestIsLetGoFirst()
    {
        var remembered = new RememberedLocations(capacity: 3);
        for (var ordinal = 1; ordinal <= 5; ordinal++)
        {
            remembered.Remember(Object(ordinal), Location(ordinal));
        }

        Assert.AreEqual(3, remembered.Count);
        Assert.IsFalse(remembered.TryRecall(Object(1), out _));
        Assert.IsFalse(remembered.TryRecall(Object(2), out _));
        for (var ordinal = 3; ordinal <= 5; ordinal++)
        {
            Assert.IsTrue(remembered.TryRecall(Object(ordinal), out var location));
            Assert.AreEqual(Location(ordinal), location);
        }
    }

    [TestMethod]
    public void TheSameRecordRememberedTwice_HoldsOnePlace()
    {
        var remembered = new RememberedLocations(capacity: 2);
        remembered.Remember(Object(1), Location(1));
        remembered.Remember(Object(1), Location(9));
        remembered.Remember(Object(2), Location(2));

        Assert.AreEqual(2, remembered.Count);
        Assert.IsTrue(remembered.TryRecall(Object(1), out var location));
        Assert.AreEqual(Location(9), location);
    }

    [TestMethod]
    public void Forgetting_EmptiesIt()
    {
        var remembered = new RememberedLocations(capacity: 2);
        remembered.Remember(Object(1), Location(1));
        remembered.Forget();

        Assert.AreEqual(0, remembered.Count);
        Assert.IsFalse(remembered.TryRecall(Object(1), out _));
    }

    [TestMethod]
    public void ACapacityBelowOne_IsRefused() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RememberedLocations(capacity: 0));

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    private static ResolvedLocation Location(int ordinal) => new(
        BlobId.FromBytes(SHA256.HashData(BitConverter.GetBytes(-ordinal)).AsSpan(0, BlobId.Size)),
        null,
        (ulong)(88 + ordinal),
        200,
        1,
        1,
        1,
        WriterId.FromBytes(new byte[16]),
        (ulong)ordinal);
}
