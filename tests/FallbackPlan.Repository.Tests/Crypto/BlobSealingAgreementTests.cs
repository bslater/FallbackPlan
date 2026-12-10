using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Crypto;

/// <summary>
/// Format 12's seal
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md);
/// specification 05 §2.2, 03 §5.4): one X25519 agreement a data blob, and
/// each record's wrapping key derived from it with the record's object
/// identifier in the HKDF info. The share keeps format 3's 80 bytes and
/// carries the ephemeral public key, so the sealing private key opens a
/// record from its own share alone. Establishes NFR-SEC-003 for the share's
/// zero nonce: no two records are sealed under one agreement and one object,
/// which the agreement itself refuses, so no two share a wrapping key.
/// FR-WOR-003: whoever holds only the public key seals what it cannot open.
/// HKDF's extract depends on the agreement alone, so an agreement makes it
/// once, expands it once a record to the key the whole derivation gives,
/// holds it in place of the secret and zeroes it when disposed (Amendment 6).
/// </summary>
[TestClass]
public sealed class BlobSealingAgreementTests
{
    private static readonly ObjectId First = ObjectId.FromBytes(Enumerable.Repeat((byte)0x11, 32).ToArray());
    private static readonly ObjectId Second = ObjectId.FromBytes(Enumerable.Repeat((byte)0x22, 32).ToArray());

    private static readonly byte[] ContentKey = Enumerable.Range(0, 32).Select(value => (byte)(value ^ 0xA5)).ToArray();

    /// <summary>The associated data a record's share is pinned to: a repository id and the object (05 §2.2).</summary>
    private static byte[] AadFor(ObjectId objectId) =>
        [.. Enumerable.Repeat((byte)0x01, 16), .. objectId.ToArray()];

    private static WriteOnlyAuthority Authority() => new(WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray()));

    private static byte[] SealUnder(BlobSealingAgreement agreement, WriteOnlyAuthority authority, ObjectId objectId, byte[]? contentKey = null)
    {
        var share = new byte[ContentSealing.SealedLength];
        ContentSealing.Seal(
            agreement, authority.PublicKey, contentKey ?? ContentKey, objectId, AadFor(objectId), share);
        return share;
    }

    [TestMethod]
    public void AShareSealedUnderABlobsAgreement_OpensWithTheSealingPrivateKey()
    {
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);

        var share = SealUnder(agreement, authority, First);

        Assert.HasCount(ContentSealing.SealedLength, share);
        SequenceAssert.AreEqual(
            ContentKey, ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, share, First, AadFor(First)));
    }

    [TestMethod]
    public void TwoRecordsOfOneBlob_CarryOneEphemeralKey_AndDifferentCiphertexts()
    {
        // The same content key sealed for two objects under one agreement and
        // the zero nonce: were the wrapping keys one key, the ciphertexts
        // would be equal byte for byte. The object in the derivation is what
        // makes them two.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);

        var first = SealUnder(agreement, authority, First);
        var second = SealUnder(agreement, authority, Second);

        SequenceAssert.AreEqual(first[..32], second[..32]);
        CollectionAssert.AreNotEqual(first[32..64], second[32..64]);
        CollectionAssert.AreNotEqual(first[64..], second[64..]);
        SequenceAssert.AreEqual(
            ContentKey, ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, second, Second, AadFor(Second)));
    }

    [TestMethod]
    public void EachAgreement_MakesAnEphemeralKeyOfItsOwn()
    {
        using var authority = Authority();
        using var one = BlobSealingAgreement.Make(authority.PublicKey);
        using var other = BlobSealingAgreement.Make(authority.PublicKey);

        CollectionAssert.AreNotEqual(SealUnder(one, authority, First)[..32], SealUnder(other, authority, First)[..32]);
    }

    [TestMethod]
    public void AShareMovedOntoAnotherObjectsRecord_DoesNotOpen_ByItsAssociatedDataOrItsDerivation()
    {
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        var share = SealUnder(agreement, authority, First);

        // Opened as the other record would open it: both the derivation and
        // the associated data name the other object.
        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, share, Second, AadFor(Second)));

        // Each alone is enough: the derivation names its own object and only
        // the associated data names the other, then the other way round.
        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, share, First, AadFor(Second)));
        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, share, Second, AadFor(First)));
    }

    [TestMethod]
    public void AShareWhoseDerivationNamesAnotherObject_DoesNotOpen()
    {
        // The object in the HKDF info is the whole of what keeps two records
        // of one blob under two keys; a reader deriving for any other object
        // holds a key the share was never sealed under, whatever the
        // associated data says.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        var share = SealUnder(agreement, authority, First);

        var near = First.ToArray();
        near[^1] ^= 0x01;
        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, share, ObjectId.FromBytes(near), AadFor(First)));
    }

    [TestMethod]
    public void TheConstruction_IsTheOneTheSpecificationStates()
    {
        // Replicated from 05 §2.2's text, the way a reader written from it
        // alone would: the agreement, HKDF-SHA256 over it with both public
        // keys as salt and the label and the object as info, and AES-256-GCM
        // under the zero nonce with the record's associated data.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        var share = SealUnder(agreement, authority, First);

        using var recipient = Bodu.Security.Cryptography.X25519.Create();
        recipient.ImportPrivateKey(authority.PrivateKey);
        var shared = recipient.DeriveSharedSecret(share.AsSpan(0, 32));
        byte[] salt = [.. share.AsSpan(0, 32), .. authority.PublicKey];

        Assert.IsTrue(OpensUnder(shared, salt, [.. "fbp/seal-record/v12"u8, .. First.ToArray()], share, AadFor(First)));

        // And not under anything near it: the label alone, format 3's label,
        // or the label with another object.
        Assert.IsFalse(OpensUnder(shared, salt, [.. "fbp/seal-record/v12"u8], share, AadFor(First)));
        Assert.IsFalse(OpensUnder(shared, salt, [.. "fbp/seal-content/v2"u8], share, AadFor(First)));
        Assert.IsFalse(OpensUnder(shared, salt, [.. "fbp/seal-record/v12"u8, .. Second.ToArray()], share, AadFor(First)));
    }

    [TestMethod]
    public void AShareOfOneConstruction_DoesNotOpenByTheOther()
    {
        // Formats 3 to 11 seal with a fresh agreement and a fixed info string;
        // format 12 with a blob's agreement and the object in the info. A
        // reader that took one for the other would hold a key neither sealed
        // under, so which it uses is the container's stamp to say.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        var blobAgreed = SealUnder(agreement, authority, First);
        var perRecord = ContentSealing.Seal(authority.PublicKey, ContentKey, AadFor(First));

        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.Open(authority.PrivateKey, blobAgreed, AadFor(First)));
        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, perRecord, First, AadFor(First)));
    }

    [TestMethod]
    public void AShareOfEitherConstruction_OpensByOneAgreement_SayingWhichSealedIt()
    {
        // What a reader does with a share whose container it has not read:
        // one agreement, and the derivation that opens it names the
        // construction, which the record's own associated data then checks.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        var blobAgreed = SealUnder(agreement, authority, First);
        var perRecord = ContentSealing.Seal(authority.PublicKey, ContentKey, AadFor(First));

        SequenceAssert.AreEqual(
            ContentKey,
            ContentSealing.OpenUnderEitherDerivation(
                authority.PrivateKey, blobAgreed, First, AadFor(First), out var blobAgreedOpened));
        Assert.IsTrue(blobAgreedOpened);

        SequenceAssert.AreEqual(
            ContentKey,
            ContentSealing.OpenUnderEitherDerivation(
                authority.PrivateKey, perRecord, First, AadFor(First), out var perRecordOpened));
        Assert.IsFalse(perRecordOpened);

        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.OpenUnderEitherDerivation(authority.PrivateKey, blobAgreed, Second, AadFor(First), out _));
    }

    [TestMethod]
    public void AnAgreement_RefusesASecondRecordOfOneObject()
    {
        // The zero nonce is sound because no two records are sealed under one
        // agreement and one object; the agreement holds that itself rather
        // than trusting every writer's deduplication to.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        SealUnder(agreement, authority, First);

        var untouched = new byte[ContentSealing.SealedLength];
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            ContentSealing.Seal(
                agreement, authority.PublicKey, Enumerable.Repeat((byte)0x5A, 32).ToArray(), First, AadFor(First),
                untouched));
        Assert.IsTrue(untouched.All(value => value == 0), "nothing of the refused seal is written");

        // Another object still seals under it.
        var second = SealUnder(agreement, authority, Second);
        SequenceAssert.AreEqual(
            ContentKey, ContentSealing.OpenUnderBlobAgreement(authority.PrivateKey, second, Second, AadFor(Second)));
    }

    [TestMethod]
    public void AnAgreement_SealsOnlyToItsOwnRecipient_AndNothingOnceDisposed()
    {
        using var authority = Authority();
        using var stranger = new WriteOnlyAuthority(WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x78, 32).ToArray()));
        var agreement = BlobSealingAgreement.Make(authority.PublicKey);

        Assert.IsTrue(agreement.IsFor(authority.PublicKey));
        Assert.IsFalse(agreement.IsFor(stranger.PublicKey));
        Assert.ThrowsExactly<ArgumentException>(() =>
            ContentSealing.Seal(
                agreement, stranger.PublicKey, ContentKey, First, AadFor(First), new byte[ContentSealing.SealedLength]));

        // Refused for another recipient, the object was not spent on it.
        SealUnder(agreement, authority, First);

        agreement.Dispose();
        Assert.ThrowsExactly<InvalidOperationException>(() => SealUnder(agreement, authority, Second));
    }

    [TestMethod]
    public void AnAgreement_IsNeverMadeWithALowOrderPoint_NorSealsIntoTheWrongLength()
    {
        using var authority = Authority();
        Assert.ThrowsExactly<ArgumentException>(() => BlobSealingAgreement.Make(new byte[32]));
        Assert.ThrowsExactly<ArgumentException>(() => BlobSealingAgreement.Make(new byte[31]));

        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        Assert.ThrowsExactly<ArgumentException>(() =>
            ContentSealing.Seal(
                agreement, authority.PublicKey, ContentKey, First, AadFor(First), new byte[ContentSealing.SealedLength - 1]));
        Assert.ThrowsExactly<ArgumentException>(() =>
            ContentSealing.Seal(
                agreement, authority.PublicKey, new byte[31], First, AadFor(First), new byte[ContentSealing.SealedLength]));

        // Neither refusal spent the object.
        SealUnder(agreement, authority, First);
    }

    [TestMethod]
    public void AnAgreement_ExtractsOnce_AndEachRecordsKeyIsTheWholeDerivations()
    {
        // HKDF's extract takes the agreement's secret and both public keys
        // and nothing of a record, so one extract serves every record and
        // each expands it with its own object. What each share is sealed
        // under is still the whole derivation 05 §2.2 states.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        var objects = Enumerable.Range(0, 8).Select(ObjectOf).ToList();

        var shares = objects.Select(objectId => SealUnder(agreement, authority, objectId)).ToList();

        Assert.AreEqual(1L, agreement.ExtractsMade, "one extract for the agreement, not one for each record");
        for (var index = 0; index < objects.Count; index++)
        {
            var share = shares[index];
            Assert.IsTrue(OpensUnder(
                SharedOf(authority, share), SaltOf(authority, share), [.. "fbp/seal-record/v12"u8, .. objects[index].ToArray()],
                share, AadFor(objects[index])));
        }
    }

    [TestMethod]
    public void AnAgreement_HoldsItsExtract_AndNotItsSecret()
    {
        // The extract is a function of the secret, and the secret is not
        // needed once it is made: the agreement holds the one in place of
        // the other, so it has nothing to extract from again.
        using var authority = Authority();
        using var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        var share = SealUnder(agreement, authority, First);

        var shared = SharedOf(authority, share);
        var extract = new byte[32];
        HKDF.Extract(HashAlgorithmName.SHA256, shared, SaltOf(authority, share), extract);

        SequenceAssert.AreEqual(extract, agreement.HeldExtract());
        SequenceAssert.AreNotEqual(shared, agreement.HeldExtract());
    }

    [TestMethod]
    public void DisposingAnAgreement_ZeroesTheExtractItHeld()
    {
        using var authority = Authority();
        var agreement = BlobSealingAgreement.Make(authority.PublicKey);
        SealUnder(agreement, authority, First);
        var held = agreement.HeldExtract();
        Assert.IsTrue(held.Any(value => value != 0));

        agreement.Dispose();

        Assert.IsTrue(held.All(value => value == 0), "the extract is zeroed with the agreement");
        Assert.ThrowsExactly<InvalidOperationException>(() => SealUnder(agreement, authority, Second));
    }

    private static ObjectId ObjectOf(int index) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(index)));

    /// <summary>The secret the share's ephemeral key agrees with the sealing key, from the sealing private key's side.</summary>
    private static byte[] SharedOf(WriteOnlyAuthority authority, byte[] share)
    {
        using var recipient = Bodu.Security.Cryptography.X25519.Create();
        recipient.ImportPrivateKey(authority.PrivateKey);
        return recipient.DeriveSharedSecret(share.AsSpan(0, 32));
    }

    private static byte[] SaltOf(WriteOnlyAuthority authority, byte[] share) => [.. share.AsSpan(0, 32), .. authority.PublicKey];

    private static bool OpensUnder(byte[] shared, byte[] salt, byte[] info, byte[] share, byte[] aad)
    {
        var key = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, key, salt, info);
        using var aead = new AesGcm(key, tagSizeInBytes: 16);
        var opened = new byte[32];
        try
        {
            aead.Decrypt(new byte[12], share.AsSpan(32, 32), share.AsSpan(64, 16), opened, aad);
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }

        SequenceAssert.AreEqual(ContentKey, opened);
        return true;
    }

    /// <summary>The sealing keypair a passphrase derives, held for one test.</summary>
    private sealed class WriteOnlyAuthority(RepositoryReadAuthority authority) : IDisposable
    {
        public byte[] PublicKey { get; } = authority.Credential.SealingPublicKey.ToArray();

        public ReadOnlySpan<byte> PrivateKey => authority.SealingPrivateKey;

        public void Dispose() => authority.Dispose();
    }
}
