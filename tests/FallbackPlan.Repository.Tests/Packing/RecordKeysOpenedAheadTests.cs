using System.Security.Cryptography;
using FallbackPlan.Domain;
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
/// content plane and nothing short of it does. A share is opened by the
/// derivation its container's stamp names, format 12's with the object in it
/// (ADR-0235); a key opened ahead of a stamp not yet known opens by either
/// from one agreement, and answers only a read whose stamp names the
/// derivation that opened it. A read ahead asks whether a key is held for an
/// object before it looks for the object's share (ADR-0228 Amendment 1); the
/// asking takes nothing, and the key found is still given only to a read of
/// the share it came from.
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
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId, StampNine));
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

        SequenceAssert.AreEqual(second.Key, opener.OpenRecordKey(second.Share.Span, second.ObjectId, StampNine));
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
        Assert.ThrowsExactly<SealedContentException>(() => opener.OpenRecordKey(damaged, record.ObjectId, StampNine));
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
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId, StampNine));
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

    [TestMethod]
    public void AKeyHeldAhead_IsFoundByItsObject_AndTheAskingTakesNothing()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var records = Enumerable.Range(0, 3).Select(ordinal => Sealed(authority, ordinal)).ToList();
        var neverOpened = Sealed(authority, 9);

        opener.OpenRecordKeysAhead(records.Select(record => (record.Share, record.ObjectId)).ToList());

        foreach (var record in records)
        {
            Assert.IsTrue(opener.HoldsKeyAhead(record.ObjectId));
            Assert.IsTrue(opener.HoldsKeyAhead(record.ObjectId), "asked twice, still held");
        }

        Assert.IsFalse(opener.HoldsKeyAhead(neverOpened.ObjectId));
        Assert.AreEqual(3, opener.KeysHeldAhead);
        Assert.AreEqual(0, opener.KeysAnsweredAhead);

        SequenceAssert.AreEqual(records[0].Key, opener.OpenRecordKey(records[0].Share.Span, records[0].ObjectId, StampNine));
        Assert.IsFalse(opener.HoldsKeyAhead(records[0].ObjectId), "its read took it");
        Assert.IsTrue(opener.HoldsKeyAhead(records[1].ObjectId));
        Assert.AreEqual(1, opener.KeysAnsweredAhead);
    }

    [TestMethod]
    public void AKeyFoundByItsObject_IsStillGivenToNoReadOfAnotherShare()
    {
        // Two copies of a record, sealed apart: the opener answers by object
        // whether it holds a key, and the key it holds still goes only to a
        // read of the share it was opened from.
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var first = Sealed(authority, 1);
        var second = Sealed(authority, 1, keySeed: 0x55);

        opener.OpenRecordKeysAhead([(first.Share, first.ObjectId)]);
        Assert.IsTrue(opener.HoldsKeyAhead(second.ObjectId), "one object");

        SequenceAssert.AreEqual(second.Key, opener.OpenRecordKey(second.Share.Span, second.ObjectId, StampNine));
        Assert.AreEqual(0, opener.KeysAnsweredAhead);
        Assert.IsFalse(opener.HoldsKeyAhead(first.ObjectId), "the key a read of another share would not take is let go");
        SequenceAssert.AreEqual(first.Key, opener.OpenRecordKey(first.Share.Span, first.ObjectId, StampNine));
        Assert.AreEqual(0, opener.KeysAnsweredAhead);
    }

    [TestMethod]
    public void KeysOpenedAheadOfAnUnknownStamp_AnswerStampTwelveReads()
    {
        // What a restore's read ahead has before it has read a blob's
        // envelope: shares and objects, and no stamp.
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var records = Enumerable.Range(0, 6).Select(ordinal => SealedUnder(agreement, authority, ordinal)).ToList();

        opener.OpenRecordKeysAhead(records.Select(record => (record.Share, record.ObjectId)).ToList());
        Assert.AreEqual(6, opener.KeysHeldAhead);

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId, StampTwelve));
        }

        Assert.AreEqual(6, opener.KeysAnsweredAhead);
    }

    [TestMethod]
    public void AKeyOpenedAheadByOneDerivation_DoesNotAnswerAReadOfTheOthersStamp()
    {
        // A key is given only to a read whose stamp names the derivation that
        // opened it: read as the other stamp's, the share is opened afresh by
        // that one, and refused.
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var blobAgreed = SealedUnder(agreement, authority, 1);
        var perRecord = Sealed(authority, 2);

        opener.OpenRecordKeysAhead([(blobAgreed.Share, blobAgreed.ObjectId), (perRecord.Share, perRecord.ObjectId)]);
        Assert.AreEqual(2, opener.KeysHeldAhead);

        Assert.ThrowsExactly<SealedContentException>(() =>
            opener.OpenRecordKey(blobAgreed.Share.Span, blobAgreed.ObjectId, StampNine));
        Assert.ThrowsExactly<SealedContentException>(() =>
            opener.OpenRecordKey(perRecord.Share.Span, perRecord.ObjectId, StampTwelve));
        Assert.AreEqual(0, opener.KeysAnsweredAhead);
        Assert.AreEqual(0, opener.KeysHeldAhead, "a key its read would not take is let go, zeroed");
    }

    [TestMethod]
    public void KeysOpenedAheadOfAKnownStamp_OpenByItsDerivationAlone()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var blobAgreed = SealedUnder(agreement, authority, 1);
        var perRecord = Sealed(authority, 2);

        // Each named with the other's stamp opens nothing ahead.
        opener.OpenRecordKeysAhead(
            [(blobAgreed.Share, blobAgreed.ObjectId, (ushort?)StampNine), (perRecord.Share, perRecord.ObjectId, StampTwelve)]);
        Assert.AreEqual(0, opener.KeysHeldAhead);

        opener.OpenRecordKeysAhead(
            [(blobAgreed.Share, blobAgreed.ObjectId, (ushort?)StampTwelve), (perRecord.Share, perRecord.ObjectId, StampNine)]);
        Assert.AreEqual(2, opener.KeysHeldAhead);
        SequenceAssert.AreEqual(blobAgreed.Key, opener.OpenRecordKey(blobAgreed.Share.Span, blobAgreed.ObjectId, StampTwelve));
        SequenceAssert.AreEqual(perRecord.Key, opener.OpenRecordKey(perRecord.Share.Span, perRecord.ObjectId, StampNine));
        Assert.AreEqual(2, opener.KeysAnsweredAhead);
    }

    [TestMethod]
    public void AReadOfAStampFromNine_TakesTheStampTheShareOpensBy()
    {
        // A read before its blob's envelope knows from the header only that
        // the stamp is 9 or later; the share's derivation says which.
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var blobAgreed = SealedUnder(agreement, authority, 1);
        var perRecord = Sealed(authority, 2);

        SequenceAssert.AreEqual(
            blobAgreed.Key, opener.OpenRecordKeyOfStampNineOrLater(blobAgreed.Share.Span, blobAgreed.ObjectId, out var twelve));
        Assert.AreEqual(StampTwelve, twelve);
        SequenceAssert.AreEqual(
            perRecord.Key, opener.OpenRecordKeyOfStampNineOrLater(perRecord.Share.Span, perRecord.ObjectId, out var nine));
        Assert.AreEqual(StampNine, nine);

        // And the same answer from a key opened ahead.
        opener.OpenRecordKeysAhead([(blobAgreed.Share, blobAgreed.ObjectId)]);
        SequenceAssert.AreEqual(
            blobAgreed.Key, opener.OpenRecordKeyOfStampNineOrLater(blobAgreed.Share.Span, blobAgreed.ObjectId, out var held));
        Assert.AreEqual(StampTwelve, held);
        Assert.AreEqual(1, opener.KeysAnsweredAhead);
    }

    private const ushort StampNine = FormatVersions.UnstatedRecordLengths;

    private const ushort StampTwelve = 12;

    private static (ObjectId ObjectId, ReadOnlyMemory<byte> Share, byte[] Key) SealedUnder(
        BlobSealingAgreement agreement, RepositoryReadAuthority authority, int ordinal)
    {
        var objectId = ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));
        var key = SHA256.HashData([0x44, .. BitConverter.GetBytes(ordinal)]);
        var share = new byte[SealedRecordKey.SealedLength];
        SealedRecordKey.Seal(agreement, authority.Credential.SealingPublicKey, key, Repo, objectId, share);
        return (objectId, share, key);
    }

    private static (ObjectId ObjectId, ReadOnlyMemory<byte> Share, byte[] Key) Sealed(
        RepositoryReadAuthority authority, int ordinal, byte keySeed = 0x33)
    {
        var objectId = ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));
        var key = SHA256.HashData([keySeed, .. BitConverter.GetBytes(ordinal)]);
        return (objectId, SealedRecordKey.Seal(authority.Credential.SealingPublicKey, key, Repo, objectId), key);
    }
}
