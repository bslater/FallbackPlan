using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// A restore grant opens record keys ahead of their reads
/// ([ADR-0228](../../../docs/adr/0228-a-restore-opens-record-keys-ahead-of-their-reads.md)):
/// a format-3 data record's sealed key is an X25519 agreement to open, and
/// a restore read them one at a time on its serial path. Opened together,
/// across the processor, the keys wait for the reads that ask. A read takes
/// one only for the very share it was opened from, and a share that did not
/// open ahead is opened at the read as before, so what it says is unchanged.
/// What waits is bounded by a stated number (NFR-PERF-001), and is no more
/// than the grant's scalar already opens. FR-WOR-003: the grant opens the
/// content plane and nothing short of it does.
/// </summary>
[TestClass]
public sealed class RecordKeysOpenedAheadTests
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    [TestMethod]
    public void KeysOpenedAhead_AnswerTheReadsThatAsk()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var records = Enumerable.Range(0, 40).Select(ordinal => Sealed(authority, ordinal)).ToList();

        opener.OpenRecordKeysAhead(records.Select(record => (record.Share, record.ObjectId)).ToList());
        Assert.AreEqual(40, opener.KeysHeldAhead);

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId));
        }

        Assert.AreEqual(40, opener.KeysAnsweredAhead);
        Assert.AreEqual(0, opener.KeysHeldAhead, "a key is taken by its read, not kept for another");
    }

    [TestMethod]
    public void AReadOfAnotherShare_IsOpenedAtTheRead()
    {
        // The same object sealed twice, as two copies of a record would be:
        // what was opened ahead answers only the share it was opened from.
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var first = Sealed(authority, 1);
        var second = Sealed(authority, 1, keySeed: 0x55);

        opener.OpenRecordKeysAhead([(first.Share, first.ObjectId)]);

        SequenceAssert.AreEqual(second.Key, opener.OpenRecordKey(second.Share.Span, second.ObjectId));
        Assert.AreEqual(0, opener.KeysAnsweredAhead);
    }

    [TestMethod]
    public void AShareThatDoesNotOpenAhead_IsRefusedAtTheReadAsBefore()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var record = Sealed(authority, 1);
        var damaged = record.Share.ToArray();
        damaged[^1] ^= 0x01;

        opener.OpenRecordKeysAhead([(damaged, record.ObjectId)]);

        Assert.AreEqual(0, opener.KeysHeldAhead);
        Assert.ThrowsExactly<SealedContentException>(() => opener.OpenRecordKey(damaged, record.ObjectId));
    }

    [TestMethod]
    public void KeysOpenedAhead_AreHeldToTheirBound_TheOldestLetGoFirst()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo, keysAheadCapacity: 8);
        var records = Enumerable.Range(0, 12).Select(ordinal => Sealed(authority, ordinal)).ToList();

        opener.OpenRecordKeysAhead(records.Select(record => (record.Share, record.ObjectId)).ToList());
        Assert.AreEqual(8, opener.KeysHeldAhead);

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId));
        }

        Assert.AreEqual(8, opener.KeysAnsweredAhead, "the four opened first were let go and opened at their reads");
    }

    [TestMethod]
    public void AKeyAlreadyHeld_IsNotOpenedAgain()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var record = Sealed(authority, 1);

        opener.OpenRecordKeysAhead([(record.Share, record.ObjectId)]);
        opener.OpenRecordKeysAhead([(record.Share, record.ObjectId)]);

        Assert.AreEqual(1, opener.KeysOpenedAhead);
        Assert.AreEqual(1, opener.KeysHeldAhead);
    }

    private static (ObjectId ObjectId, ReadOnlyMemory<byte> Share, byte[] Key) Sealed(
        RepositoryReadAuthority authority, int ordinal, byte keySeed = 0x33)
    {
        var objectId = ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));
        var key = SHA256.HashData([keySeed, .. BitConverter.GetBytes(ordinal)]);
        return (objectId, SealedRecordKey.Seal(authority.Credential.SealingPublicKey, key, Repo, objectId), key);
    }
}
