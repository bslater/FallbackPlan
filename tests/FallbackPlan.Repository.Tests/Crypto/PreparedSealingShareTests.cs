using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Crypto;

/// <summary>
/// A sealing share prepared ahead of its seal
/// ([ADR-0226](../../../docs/adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md);
/// specification 05 §2.2): the ephemeral key and its agreement with the
/// recipient are made before the record is, so the seal itself is the key
/// derivation and the AEAD alone. What it seals is the construction
/// <see cref="ContentSealing.Seal(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>
/// makes, and the private key opens it the same way (FR-WOR-003: the
/// write-only holder seals what it cannot open). Each share seals once and
/// only to the recipient it was made for, and a pool of them hands each out
/// once, ready ahead or made at the take (NFR-PERF-002: the key agreement
/// leaves the ordered stage).
/// </summary>
[TestClass]
public sealed class PreparedSealingShareTests
{
    private static readonly byte[] Aad = Enumerable.Range(0, 48).Select(value => (byte)value).ToArray();

    private static readonly byte[] ContentKey = Enumerable.Range(0, 32).Select(value => (byte)(value ^ 0xA5)).ToArray();

    [TestMethod]
    public void APreparedShare_SealsAKeyThePrivateKeyOpens()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var share = PreparedSealingShare.Prepare(authority.Credential.SealingPublicKey);

        var sealedBytes = new byte[ContentSealing.SealedLength];
        ContentSealing.Seal(share, authority.Credential.SealingPublicKey, ContentKey, Aad, sealedBytes);

        SequenceAssert.AreEqual(ContentKey, ContentSealing.Open(authority.SealingPrivateKey, sealedBytes, Aad));
        var otherAad = Aad.ToArray();
        otherAad[^1] ^= 0x01;
        Assert.ThrowsExactly<SealedContentException>(() =>
            ContentSealing.Open(authority.SealingPrivateKey, sealedBytes, otherAad));
    }

    [TestMethod]
    public void APreparedShare_SealsOnce()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var share = PreparedSealingShare.Prepare(authority.Credential.SealingPublicKey);
        var sealedBytes = new byte[ContentSealing.SealedLength];
        ContentSealing.Seal(share, authority.Credential.SealingPublicKey, ContentKey, Aad, sealedBytes);

        // A second seal under the same share would reuse its AEAD key and its
        // zero nonce: two keys sealed under one keystream.
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            ContentSealing.Seal(share, authority.Credential.SealingPublicKey, ContentKey, Aad, new byte[ContentSealing.SealedLength]));
    }

    [TestMethod]
    public void ADisposedShare_SealsNothing()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        var share = PreparedSealingShare.Prepare(authority.Credential.SealingPublicKey);
        share.Dispose();

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            ContentSealing.Seal(share, authority.Credential.SealingPublicKey, ContentKey, Aad, new byte[ContentSealing.SealedLength]));
    }

    [TestMethod]
    public void APreparedShare_ForAnotherRecipient_IsRefused()
    {
        using var ours = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var theirs = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x78, 32).ToArray());
        using var share = PreparedSealingShare.Prepare(theirs.Credential.SealingPublicKey);

        Assert.ThrowsExactly<ArgumentException>(() =>
            ContentSealing.Seal(share, ours.Credential.SealingPublicKey, ContentKey, Aad, new byte[ContentSealing.SealedLength]));
        Assert.IsFalse(share.IsFor(ours.Credential.SealingPublicKey));
        Assert.IsTrue(share.IsFor(theirs.Credential.SealingPublicKey));
    }

    [TestMethod]
    public void APreparedShare_ToALowOrderPoint_IsRefused() =>
        Assert.ThrowsExactly<ArgumentException>(() => PreparedSealingShare.Prepare(new byte[ContentSealing.KeyLength]));

    [TestMethod]
    public void APreparedShare_IntoADestinationOfTheWrongLength_IsRefused()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var share = PreparedSealingShare.Prepare(authority.Credential.SealingPublicKey);

        Assert.ThrowsExactly<ArgumentException>(() =>
            ContentSealing.Seal(share, authority.Credential.SealingPublicKey, ContentKey, Aad, new byte[ContentSealing.SealedLength - 1]));
    }

    [TestMethod]
    public void EachPreparedShare_HasAnEphemeralKeyOfItsOwn()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        var ephemerals = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < 64; index++)
        {
            using var share = PreparedSealingShare.Prepare(authority.Credential.SealingPublicKey);
            var sealedBytes = new byte[ContentSealing.SealedLength];
            ContentSealing.Seal(share, authority.Credential.SealingPublicKey, ContentKey, Aad, sealedBytes);
            Assert.IsTrue(ephemerals.Add(Convert.ToHexString(sealedBytes, 0, ContentSealing.KeyLength)));
        }
    }

    [TestMethod]
    public async Task APool_HasItsDepthReadyBeforeItIsAsked()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var pool = new SealingSharePool(authority.Credential.SealingPublicKey, depth: 8);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (pool.Ready < 8)
        {
            await Task.Delay(10, timeout.Token);
        }

        for (var index = 0; index < 8; index++)
        {
            using var share = pool.Take();
            SealAndOpen(authority, share);
        }

        Assert.AreEqual(8, pool.Taken);
        Assert.AreEqual(0, pool.PreparedOnTake);
    }

    [TestMethod]
    public void AnEmptyPool_PreparesAShareAtTheTake()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var pool = new SealingSharePool(authority.Credential.SealingPublicKey, depth: 0);

        for (var index = 0; index < 3; index++)
        {
            using var share = pool.Take();
            SealAndOpen(authority, share);
        }

        Assert.AreEqual(3, pool.Taken);
        Assert.AreEqual(3, pool.PreparedOnTake);
        Assert.AreEqual(0, pool.Ready);
    }

    [TestMethod]
    public void APool_HandsOutEachShareOnce()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var pool = new SealingSharePool(authority.Credential.SealingPublicKey, depth: 4);
        var ephemerals = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < 200; index++)
        {
            using var share = pool.Take();
            var sealedBytes = SealAndOpen(authority, share);
            Assert.IsTrue(ephemerals.Add(Convert.ToHexString(sealedBytes, 0, ContentSealing.KeyLength)));
        }

        Assert.AreEqual(200, pool.Taken);
    }

    [TestMethod]
    public void APool_SaysWhichRecipientItPreparesFor()
    {
        using var ours = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        using var theirs = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x78, 32).ToArray());
        using var pool = new SealingSharePool(ours.Credential.SealingPublicKey, depth: 0);

        Assert.IsTrue(pool.IsFor(ours.Credential.SealingPublicKey));
        Assert.IsFalse(pool.IsFor(theirs.Credential.SealingPublicKey));
    }

    [TestMethod]
    public void ADisposedPool_HandsOutNothing()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        var pool = new SealingSharePool(authority.Credential.SealingPublicKey, depth: 4);
        pool.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => pool.Take());
        Assert.AreEqual(0, pool.Ready);
    }

    [TestMethod]
    public void APool_ForALowOrderRecipient_IsRefused() =>
        Assert.ThrowsExactly<ArgumentException>(() => new SealingSharePool(new byte[ContentSealing.KeyLength], depth: 4));

    [TestMethod]
    public void APool_OfNegativeDepth_IsRefused()
    {
        using var authority = WriteOnlyDerivation.FromRoot(Enumerable.Repeat((byte)0x77, 32).ToArray());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new SealingSharePool(authority.Credential.SealingPublicKey, depth: -1));
    }

    private static byte[] SealAndOpen(RepositoryReadAuthority authority, PreparedSealingShare share)
    {
        var sealedBytes = new byte[ContentSealing.SealedLength];
        ContentSealing.Seal(share, authority.Credential.SealingPublicKey, ContentKey, Aad, sealedBytes);
        SequenceAssert.AreEqual(ContentKey, ContentSealing.Open(authority.SealingPrivateKey, sealedBytes, Aad));
        return sealedBytes;
    }
}
