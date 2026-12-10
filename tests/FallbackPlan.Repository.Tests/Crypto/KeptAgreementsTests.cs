using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Crypto;

/// <summary>
/// A reader keeps the agreement a format-12 share's ephemeral key gives
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
/// Amendment 4). A format-12 writer seals a data blob's records under one
/// agreement, so their shares carry one ephemeral key and give one secret;
/// kept, it opens every one of them with a single X25519 agreement. Only
/// the agreement is reused: each record's wrapping key is still derived with
/// its object and its share checked under its own associated data, so a
/// kept secret opens a share for its own object and repository alone, and
/// a tampered share not at all (FR-WOR-003). A share sealed under an
/// agreement of its own, and a share that does not open, keeps nothing.
/// What is kept is bounded by a stated number, the least recently used let
/// go first, and every secret is zeroed when it is let go and when the
/// reader is disposed (NFR-PERF-001). What is kept is the agreement's HKDF
/// extract, in place of its secret, so a blob's shares open with one extract
/// as with one agreement, and both derivations of a share read before its
/// envelope expand one extract (Amendment 6).
/// </summary>
[TestClass]
public sealed class KeptAgreementsTests
{
    private static readonly byte[] OneRepository = [.. Enumerable.Repeat((byte)0x01, 16)];

    private static readonly byte[] AnotherRepository = [.. Enumerable.Repeat((byte)0x02, 16)];

    [TestMethod]
    public void TheSharesOfOneBlobAgreement_OpenWithOneAgreement()
    {
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var records = Enumerable.Range(0, 8).Select(ordinal => SealedUnder(agreement, authority, ordinal)).ToList();

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, kept.OpenUnderBlobAgreement(record.Share, record.ObjectId, record.Aad));
        }

        Assert.AreEqual(1L, kept.AgreementsMade, "one agreement for the blob, not one for each record");
        Assert.AreEqual(1, kept.Count);
    }

    [TestMethod]
    public void TheSharesOfOneBlobAgreement_OpenWithOneExtract_ByEitherDerivationToo()
    {
        // The extract depends on the agreement alone, so the one kept for a
        // blob's ephemeral key serves all its shares, each expanded with its
        // own object, whichever way the share is read.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var records = Enumerable.Range(0, 8).Select(ordinal => SealedUnder(agreement, authority, ordinal)).ToList();

        foreach (var record in records.Take(4))
        {
            SequenceAssert.AreEqual(record.Key, kept.OpenUnderBlobAgreement(record.Share, record.ObjectId, record.Aad));
        }

        foreach (var record in records.Skip(4))
        {
            SequenceAssert.AreEqual(
                record.Key, kept.OpenUnderEitherDerivation(record.Share, record.ObjectId, record.Aad, out var underBlobAgreement));
            Assert.IsTrue(underBlobAgreement);
        }

        Assert.AreEqual(1L, kept.AgreementsMade);
        Assert.AreEqual(1L, kept.ExtractsMade, "one extract for the blob's agreement, not one for each record");
    }

    [TestMethod]
    public void ASharesBothDerivations_ExpandOneExtract()
    {
        // Formats 3 to 11's derivation takes the same secret and salt as
        // format 12's, so a share read before its envelope is tried by both
        // from one extract, as it is from one agreement.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        var records = Enumerable.Range(0, 6).Select(ordinal => SealedAlone(authority, ordinal)).ToList();

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(
                record.Key, kept.OpenUnderEitherDerivation(record.Share, record.ObjectId, record.Aad, out var underBlobAgreement));
            Assert.IsFalse(underBlobAgreement);
        }

        Assert.AreEqual(6L, kept.AgreementsMade);
        Assert.AreEqual(6L, kept.ExtractsMade, "one extract for each agreement, both derivations expanding it");
        Assert.AreEqual(0, kept.Count);
    }

    [TestMethod]
    public void WhatIsKept_IsTheAgreementsExtract_AndNotItsSecret()
    {
        // What is kept for an ephemeral key is the agreement's HKDF extract,
        // in place of its secret, so the tests below that see what is kept
        // zeroed when it is let go and when the reader is disposed see the
        // extract zeroed.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var record = SealedUnder(agreement, authority, 1);

        _ = kept.OpenUnderBlobAgreement(record.Share, record.ObjectId, record.Aad);

        using var recipient = Bodu.Security.Cryptography.X25519.Create();
        recipient.ImportPrivateKey(authority.SealingPrivateKey);
        var shared = recipient.DeriveSharedSecret(record.Share.AsSpan(0, ContentSealing.KeyLength));
        var extract = new byte[32];
        HKDF.Extract(
            HashAlgorithmName.SHA256, shared, [.. record.Share.AsSpan(0, ContentSealing.KeyLength), .. authority.Credential.SealingPublicKey],
            extract);

        var keptKey = Assert.ContainsSingle(kept.KeptSecrets());
        SequenceAssert.AreEqual(extract, keptKey);
        SequenceAssert.AreNotEqual(shared, keptKey);
    }

    [TestMethod]
    public void SharesSealedUnderAgreementsOfTheirOwn_MakeOneEach_AndKeepNone()
    {
        // Formats 3 to 11 seal every record under an agreement of its own:
        // no other share carries its ephemeral key, so keeping it would only
        // hold a secret longer.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        var records = Enumerable.Range(0, 6).Select(ordinal => SealedAlone(authority, ordinal)).ToList();

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(record.Key, kept.Open(record.Share, record.Aad));
        }

        Assert.AreEqual(6L, kept.AgreementsMade);
        Assert.AreEqual(0, kept.Count);

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(
                record.Key, kept.OpenUnderEitherDerivation(record.Share, record.ObjectId, record.Aad, out var underBlobAgreement));
            Assert.IsFalse(underBlobAgreement);
        }

        Assert.AreEqual(12L, kept.AgreementsMade, "read before the envelope, each still makes its own");
        Assert.AreEqual(0, kept.Count, "and none is kept");
    }

    [TestMethod]
    public void ASharesReadByEitherDerivation_KeepsTheAgreementOfAFormatTwelveShare()
    {
        // A read that holds no envelope opens a share by either derivation
        // from one agreement, and the derivation that opens it says whether
        // its agreement is a blob's.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var records = Enumerable.Range(0, 6).Select(ordinal => SealedUnder(agreement, authority, ordinal)).ToList();

        foreach (var record in records)
        {
            SequenceAssert.AreEqual(
                record.Key, kept.OpenUnderEitherDerivation(record.Share, record.ObjectId, record.Aad, out var underBlobAgreement));
            Assert.IsTrue(underBlobAgreement);
        }

        Assert.AreEqual(1L, kept.AgreementsMade);
        Assert.AreEqual(1, kept.Count);

        // And a share of the blob read with its stamp in hand takes it too.
        var next = SealedUnder(agreement, authority, 6);
        SequenceAssert.AreEqual(next.Key, kept.OpenUnderBlobAgreement(next.Share, next.ObjectId, next.Aad));
        Assert.AreEqual(1L, kept.AgreementsMade);
    }

    [TestMethod]
    public void AKeptSecret_OpensAShareForItsOwnObjectAndRepositoryAlone()
    {
        // Every share below carries the blob's one ephemeral key, so each
        // finds the secret kept: what refuses it is the object in the
        // derivation and the associated data, as it was with no secret kept.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var first = SealedUnder(agreement, authority, 1);
        var second = SealedUnder(agreement, authority, 2);
        var elsewhere = SealedUnder(agreement, authority, 3, AnotherRepository);

        _ = kept.OpenUnderBlobAgreement(first.Share, first.ObjectId, first.Aad);
        Assert.AreEqual(1, kept.Count);

        Assert.ThrowsExactly<SealedContentException>(
            () => kept.OpenUnderBlobAgreement(second.Share, first.ObjectId, first.Aad), "another record's object");
        Assert.ThrowsExactly<SealedContentException>(
            () => kept.OpenUnderBlobAgreement(second.Share, second.ObjectId, first.Aad), "another record's associated data");
        Assert.ThrowsExactly<SealedContentException>(
            () => kept.OpenUnderBlobAgreement(elsewhere.Share, elsewhere.ObjectId, AadFor(elsewhere.ObjectId, OneRepository)),
            "a share sealed for another repository");
        Assert.ThrowsExactly<SealedContentException>(
            () => kept.OpenUnderEitherDerivation(second.Share, first.ObjectId, first.Aad, out _), "another object, by either");

        Assert.AreEqual(1L, kept.AgreementsMade, "each refusal was made under the kept secret");
        SequenceAssert.AreEqual(second.Key, kept.OpenUnderBlobAgreement(second.Share, second.ObjectId, second.Aad));
        SequenceAssert.AreEqual(
            elsewhere.Key, kept.OpenUnderBlobAgreement(elsewhere.Share, elsewhere.ObjectId, elsewhere.Aad));
        Assert.AreEqual(1L, kept.AgreementsMade);
    }

    [TestMethod]
    public void ATamperedShare_IsRefusedUnderAKeptSecret_AndTheSecretStillOpensTheRest()
    {
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var first = SealedUnder(agreement, authority, 1);
        var second = SealedUnder(agreement, authority, 2);
        _ = kept.OpenUnderBlobAgreement(first.Share, first.ObjectId, first.Aad);

        foreach (var at in new[] { ContentSealing.KeyLength, ContentSealing.KeyLength + 31, ContentSealing.SealedLength - 1 })
        {
            var tampered = second.Share.ToArray();
            tampered[at] ^= 0x01;
            Assert.ThrowsExactly<SealedContentException>(
                () => kept.OpenUnderBlobAgreement(tampered, second.ObjectId, second.Aad), $"a byte of the seal changed at {at}");
        }

        Assert.AreEqual(1L, kept.AgreementsMade);

        // A changed ephemeral key is another agreement, made and refused, and
        // not kept.
        var otherKey = second.Share.ToArray();
        otherKey[0] ^= 0x01;
        Assert.ThrowsExactly<SealedContentException>(
            () => kept.OpenUnderBlobAgreement(otherKey, second.ObjectId, second.Aad));
        Assert.AreEqual(2L, kept.AgreementsMade);
        Assert.AreEqual(1, kept.Count);

        SequenceAssert.AreEqual(second.Key, kept.OpenUnderBlobAgreement(second.Share, second.ObjectId, second.Aad));
        Assert.AreEqual(2L, kept.AgreementsMade);
    }

    [TestMethod]
    public void AShareThatDoesNotOpen_KeepsNoSecret()
    {
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        using var agreement = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var first = SealedUnder(agreement, authority, 1);
        var second = SealedUnder(agreement, authority, 2);

        Assert.ThrowsExactly<SealedContentException>(
            () => kept.OpenUnderBlobAgreement(first.Share, second.ObjectId, second.Aad));
        Assert.AreEqual(1L, kept.AgreementsMade);
        Assert.AreEqual(0, kept.Count, "a secret is kept only once a share has opened under it");

        SequenceAssert.AreEqual(first.Key, kept.OpenUnderBlobAgreement(first.Share, first.ObjectId, first.Aad));
        Assert.AreEqual(2L, kept.AgreementsMade);
        Assert.AreEqual(1, kept.Count);
    }

    [TestMethod]
    public void TheSecretsKept_AreBounded_TheLeastRecentlyUsedLetGoFirst()
    {
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey, capacity: 4);
        var blobs = Enumerable.Range(0, 5).Select(_ => BlobSealingAgreement.Make(authority.Credential.SealingPublicKey)).ToList();
        try
        {
            var records = blobs
                .Select((agreement, blob) => Enumerable.Range(0, 3)
                    .Select(ordinal => SealedUnder(agreement, authority, (blob * 10) + ordinal))
                    .ToList())
                .ToList();
            void Read(int blob, int record)
            {
                var (objectId, share, aad, key) = records[blob][record];
                SequenceAssert.AreEqual(key, kept.OpenUnderBlobAgreement(share, objectId, aad));
            }

            for (var blob = 0; blob < 4; blob++)
            {
                Read(blob, 0);
            }

            Assert.AreEqual(4L, kept.AgreementsMade);
            Assert.AreEqual(4, kept.Count);

            Read(0, 1);
            Read(4, 0);
            Assert.AreEqual(5L, kept.AgreementsMade);
            Assert.AreEqual(4, kept.Count, "the bound holds");

            Read(0, 2);
            Assert.AreEqual(5L, kept.AgreementsMade, "the first blob was used since the second, and is kept");
            Read(1, 1);
            Assert.AreEqual(6L, kept.AgreementsMade, "the second blob was the least recently used, and was let go");
            Read(3, 1);
            Assert.AreEqual(6L, kept.AgreementsMade);
            Read(2, 1);
            Assert.AreEqual(7L, kept.AgreementsMade);
            Assert.AreEqual(4, kept.Count);
        }
        finally
        {
            blobs.ForEach(agreement => agreement.Dispose());
        }
    }

    [TestMethod]
    public void ASecretLetGo_IsZeroed()
    {
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey, capacity: 1);
        using var first = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        using var second = BlobSealingAgreement.Make(authority.Credential.SealingPublicKey);
        var a = SealedUnder(first, authority, 1);
        var b = SealedUnder(second, authority, 2);

        _ = kept.OpenUnderBlobAgreement(a.Share, a.ObjectId, a.Aad);
        var secret = Assert.ContainsSingle(kept.KeptSecrets());
        Assert.IsTrue(secret.Any(value => value != 0));

        _ = kept.OpenUnderBlobAgreement(b.Share, b.ObjectId, b.Aad);

        Assert.AreEqual(1, kept.Count);
        Assert.IsTrue(secret.All(value => value == 0), "the secret let go is zeroed");
    }

    [TestMethod]
    public void Disposing_ZeroesAndLetsGoEverySecretKept()
    {
        using var authority = Authority();
        var kept = new KeptAgreements(authority.SealingPrivateKey);
        var blobs = Enumerable.Range(0, 3).Select(_ => BlobSealingAgreement.Make(authority.Credential.SealingPublicKey)).ToList();
        try
        {
            var records = blobs
                .Select((agreement, blob) => (First: SealedUnder(agreement, authority, blob * 10), Then: SealedUnder(agreement, authority, (blob * 10) + 1)))
                .ToList();
            foreach (var (first, _) in records)
            {
                _ = kept.OpenUnderBlobAgreement(first.Share, first.ObjectId, first.Aad);
            }

            var secrets = kept.KeptSecrets();
            Assert.HasCount(3, secrets);

            kept.Dispose();

            Assert.AreEqual(0, kept.Count);
            Assert.IsTrue(secrets.All(secret => secret.All(value => value == 0)), "every secret kept is zeroed");

            // Nothing kept answers a share after, and nothing is kept again.
            var (_, then) = records[0];
            Assert.ThrowsExactly<SealedContentException>(() => kept.OpenUnderBlobAgreement(then.Share, then.ObjectId, then.Aad));
            Assert.AreEqual(0, kept.Count);
        }
        finally
        {
            blobs.ForEach(agreement => agreement.Dispose());
        }
    }

    [TestMethod]
    public void SharesOpenedFromManyThreads_EachOpenToTheirOwnKey_WhileSecretsAreLetGo()
    {
        // One secret kept for four blobs read at once: secrets are let go
        // while other threads open under them, and a read never meets one
        // half zeroed or kept under another blob's key.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey, capacity: 1);
        var blobs = Enumerable.Range(0, 4).Select(_ => BlobSealingAgreement.Make(authority.Credential.SealingPublicKey)).ToList();
        try
        {
            var records = blobs
                .SelectMany((agreement, blob) => Enumerable.Range(0, 64)
                    .Select(ordinal => SealedUnder(agreement, authority, (blob * 100) + ordinal)))
                .OrderBy(record => record.ObjectId.ToString(), StringComparer.Ordinal)
                .ToList();

            var opened = new byte[records.Count][];
            Parallel.For(0, records.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, index =>
            {
                var (objectId, share, aad, _) = records[index];
                opened[index] = index % 2 == 0
                    ? kept.OpenUnderBlobAgreement(share, objectId, aad)
                    : kept.OpenUnderEitherDerivation(share, objectId, aad, out _);
            });

            for (var index = 0; index < records.Count; index++)
            {
                SequenceAssert.AreEqual(records[index].Key, opened[index]);
            }

            Assert.AreEqual(1, kept.Count);
        }
        finally
        {
            blobs.ForEach(agreement => agreement.Dispose());
        }
    }

    private static RepositoryReadAuthority Authority() =>
        WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());

    private static byte[] AadFor(ObjectId objectId, byte[] repository) => [.. repository, .. objectId.ToArray()];

    private static ObjectId ObjectOf(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    private static (ObjectId ObjectId, byte[] Share, byte[] Aad, byte[] Key) SealedUnder(
        BlobSealingAgreement agreement, RepositoryReadAuthority authority, int ordinal, byte[]? repository = null)
    {
        var objectId = ObjectOf(ordinal);
        var aad = AadFor(objectId, repository ?? OneRepository);
        var key = SHA256.HashData([0x44, .. BitConverter.GetBytes(ordinal)]);
        var share = new byte[ContentSealing.SealedLength];
        ContentSealing.Seal(agreement, authority.Credential.SealingPublicKey, key, objectId, aad, share);
        return (objectId, share, aad, key);
    }

    private static (ObjectId ObjectId, byte[] Share, byte[] Aad, byte[] Key) SealedAlone(
        RepositoryReadAuthority authority, int ordinal)
    {
        var objectId = ObjectOf(ordinal);
        var aad = AadFor(objectId, OneRepository);
        var key = SHA256.HashData([0x33, .. BitConverter.GetBytes(ordinal)]);
        return (objectId, ContentSealing.Seal(authority.Credential.SealingPublicKey, key, aad), aad, key);
    }
}
