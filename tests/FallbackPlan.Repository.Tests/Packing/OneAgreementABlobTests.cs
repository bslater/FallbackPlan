using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// A restore grant opens a format-12 blob's records with one key agreement,
/// not one a record
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
/// Amendment 4). The opener keeps the secret its agreement with a stamp-12
/// share's ephemeral key gave, and opens the blob's other records, whose
/// shares carry the same key, under it: at a read with the stamp in hand,
/// at a read before the envelope, and ahead of the reads. A record of a
/// stamp below 12 still makes an agreement of its own and keeps nothing.
/// What the opener keeps is bounded by a stated number and let go when it
/// is disposed (NFR-PERF-001), and no more than its grant's scalar already
/// opens (FR-WOR-003).
/// </summary>
[TestClass]
public sealed class OneAgreementABlobTests
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private const ushort StampTwelve = FormatVersions.BlobSealingAgreements;

    [TestMethod]
    public void TheRecordsOfOneStampTwelveBlob_MakeOneAgreement()
    {
        using var authority = Authority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var records = Enumerable.Range(0, 8).Select(ordinal => SealedUnder(agreement, authority, ordinal)).ToList();

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId, StampTwelve));
        }

        Assert.AreEqual(1L, opener.AgreementsMade, "one agreement for the blob's eight records");
        Assert.AreEqual(1, opener.AgreementsKept);
    }

    [TestMethod]
    [DataRow(FormatVersions.RelocatableRecords)]
    [DataRow(FormatVersions.UnstatedRecordLengths)]
    public void TheRecordsOfAStampBelowTwelve_MakeAnAgreementEach_AndKeepNone(ushort stamp)
    {
        // Stamps 3 and 9 are the ones formats 3 to 11 write: every record's
        // share carries an ephemeral key of its own.
        using var authority = Authority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var records = Enumerable.Range(0, 8).Select(ordinal => SealedAlone(authority, ordinal)).ToList();

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId, stamp));
        }

        Assert.AreEqual(8L, opener.AgreementsMade);
        Assert.AreEqual(0, opener.AgreementsKept);
    }

    [TestMethod]
    public void TheRecordsOfTwoStampTwelveBlobs_ReadInTurn_MakeTwoAgreements()
    {
        using var authority = Authority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var first = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        using var second = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var records = Enumerable.Range(0, 6)
            .SelectMany(ordinal => new[] { SealedUnder(first, authority, ordinal), SealedUnder(second, authority, 100 + ordinal) })
            .ToList();

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId, StampTwelve));
        }

        Assert.AreEqual(2L, opener.AgreementsMade);
        Assert.AreEqual(2, opener.AgreementsKept);
    }

    [TestMethod]
    public void ARecordReadBeforeItsEnvelope_KeepsTheAgreementOfAStampTwelveShareAlone()
    {
        using var authority = Authority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var blobAgreed = Enumerable.Range(0, 6).Select(ordinal => SealedUnder(agreement, authority, ordinal)).ToList();
        var ownAgreed = Enumerable.Range(10, 6).Select(ordinal => SealedAlone(authority, ordinal)).ToList();

        foreach (var record in blobAgreed)
        {
            SequenceAssert.AreEqual(
                record.Key, opener.OpenRecordKeyOfStampNineOrLater(record.Share.Span, record.ObjectId, out var stamp));
            Assert.AreEqual(StampTwelve, stamp);
        }

        Assert.AreEqual(1L, opener.AgreementsMade);

        foreach (var record in ownAgreed)
        {
            SequenceAssert.AreEqual(
                record.Key, opener.OpenRecordKeyOfStampNineOrLater(record.Share.Span, record.ObjectId, out var stamp));
            Assert.AreEqual(FormatVersions.UnstatedRecordLengths, stamp);
        }

        Assert.AreEqual(7L, opener.AgreementsMade);
        Assert.AreEqual(1, opener.AgreementsKept, "the stamp-9 shares' agreements are not kept");
    }

    [TestMethod]
    public void KeysOpenedAheadOfAStampTwelveBlobsReads_MakeOneAgreement()
    {
        // The batch is opened across the processor, its shares carrying one
        // ephemeral key opened one first, so the rest find its agreement kept
        // rather than each making it at once.
        using var authority = Authority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        using var known = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        using var unknown = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var ofKnownStamp = Enumerable.Range(0, 40).Select(ordinal => SealedUnder(known, authority, ordinal)).ToList();
        var ofUnknownStamp = Enumerable.Range(100, 40).Select(ordinal => SealedUnder(unknown, authority, ordinal)).ToList();

        opener.OpenRecordKeysAhead(
            [.. ofKnownStamp.Select(record => (record.Share, record.ObjectId, (ushort?)StampTwelve))]);
        Assert.AreEqual(1L, opener.AgreementsMade, "one blob of a known stamp");

        opener.OpenRecordKeysAhead([.. ofUnknownStamp.Select(record => (record.Share, record.ObjectId))]);
        Assert.AreEqual(2L, opener.AgreementsMade, "and one whose stamp is not known");
        Assert.AreEqual(80, opener.KeysHeldAhead);

        foreach (var record in ofKnownStamp.Concat(ofUnknownStamp))
        {
            SequenceAssert.AreEqual(record.Key, opener.OpenRecordKey(record.Share.Span, record.ObjectId, StampTwelve));
        }

        Assert.AreEqual(80L, opener.KeysAnsweredAhead);
        Assert.AreEqual(2L, opener.AgreementsMade);
    }

    [TestMethod]
    public void KeysOpenedAheadOfStampNineReads_MakeAnAgreementEach()
    {
        using var authority = Authority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var records = Enumerable.Range(0, 40).Select(ordinal => SealedAlone(authority, ordinal)).ToList();

        opener.OpenRecordKeysAhead(
            [.. records.Select(record => (record.Share, record.ObjectId, (ushort?)FormatVersions.UnstatedRecordLengths))]);
        opener.OpenRecordKeysAhead(
            [.. Enumerable.Range(40, 40).Select(ordinal => SealedAlone(authority, ordinal)).Select(record => (record.Share, record.ObjectId))]);

        Assert.AreEqual(80L, opener.AgreementsMade);
        Assert.AreEqual(80, opener.KeysHeldAhead);
        Assert.AreEqual(0, opener.AgreementsKept);
    }

    [TestMethod]
    public void TheAgreementsKept_AreSixtyFourAtMost_AndABlobLetGoIsAgreedAgain()
    {
        using var authority = Authority();
        using var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var blobs = Enumerable.Range(0, 65).Select(_ => BlobSealingAgreement.Make(authority.Credential.SealingPublicKey)).ToList();
        try
        {
            var records = blobs
                .Select((agreement, blob) => (First: SealedUnder(agreement, authority, blob * 10), Then: SealedUnder(agreement, authority, (blob * 10) + 1)))
                .ToList();
            foreach (var (first, _) in records)
            {
                SequenceAssert.AreEqual(first.Key, opener.OpenRecordKey(first.Share.Span, first.ObjectId, StampTwelve));
            }

            Assert.AreEqual(65L, opener.AgreementsMade);
            Assert.AreEqual(64, opener.AgreementsKept);

            var (_, lastThen) = records[64];
            SequenceAssert.AreEqual(lastThen.Key, opener.OpenRecordKey(lastThen.Share.Span, lastThen.ObjectId, StampTwelve));
            Assert.AreEqual(65L, opener.AgreementsMade, "the newest blob's agreement is kept");

            var (_, firstThen) = records[0];
            SequenceAssert.AreEqual(firstThen.Key, opener.OpenRecordKey(firstThen.Share.Span, firstThen.ObjectId, StampTwelve));
            Assert.AreEqual(66L, opener.AgreementsMade, "the first blob's was let go, and is made again");
            Assert.AreEqual(64, opener.AgreementsKept);
        }
        finally
        {
            blobs.ForEach(agreement => agreement.Dispose());
        }
    }

    [TestMethod]
    public void DisposingTheOpener_ZeroesAndLetsGoEveryAgreementKept()
    {
        using var authority = Authority();
        var opener = new SealedContentKeyOpener(authority.SealingPrivateKey, Repo);
        var blobs = Enumerable.Range(0, 3).Select(_ => BlobSealingAgreement.Make(authority.Credential.SealingPublicKey)).ToList();
        try
        {
            foreach (var (agreement, blob) in blobs.Select((agreement, blob) => (agreement, blob)))
            {
                var record = SealedUnder(agreement, authority, blob);
                _ = opener.OpenRecordKey(record.Share.Span, record.ObjectId, StampTwelve);
            }

            var secrets = opener.Agreements.KeptSecrets();
            Assert.HasCount(3, secrets);

            opener.Dispose();

            Assert.AreEqual(0, opener.AgreementsKept);
            Assert.IsTrue(secrets.All(secret => secret.All(value => value == 0)));
        }
        finally
        {
            blobs.ForEach(agreement => agreement.Dispose());
        }
    }

    private static RepositoryReadAuthority Authority() =>
        WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());

    private static ObjectId ObjectOf(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    private static (ObjectId ObjectId, ReadOnlyMemory<byte> Share, byte[] Key) SealedUnder(
        BlobSealingAgreement agreement, RepositoryReadAuthority authority, int ordinal)
    {
        var objectId = ObjectOf(ordinal);
        var key = SHA256.HashData([0x44, .. BitConverter.GetBytes(ordinal)]);
        var share = new byte[SealedRecordKey.SealedLength];
        SealedRecordKey.Seal(agreement, authority.Credential.SealingPublicKey, key, Repo, objectId, share);
        return (objectId, share, key);
    }

    private static (ObjectId ObjectId, ReadOnlyMemory<byte> Share, byte[] Key) SealedAlone(
        RepositoryReadAuthority authority, int ordinal)
    {
        var objectId = ObjectOf(ordinal);
        var key = SHA256.HashData([0x33, .. BitConverter.GetBytes(ordinal)]);
        return (objectId, SealedRecordKey.Seal(authority.Credential.SealingPublicKey, key, Repo, objectId), key);
    }
}
