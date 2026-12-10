using System.Security.Cryptography;
using System.Text.Json;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// Drives <c>records-v12.json</c>, and the <c>share_v12</c> cases of
/// <c>aes-gcm.json</c>, through the real sealing, opening and associated-data
/// code (specification 05 §2.2, 03 §5.4;
/// [ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md);
/// NFR-SEC-003, FR-WOR-003, NFR-COMP-004): one agreement from a pinned
/// ephemeral scalar, the same secret from both sides; each record's wrapping
/// key, its object in the derivation, apart from the other's and from formats
/// 3 to 11's; each share, pinned whole, opened by the real opener to its
/// content key and refused for another object, another repository and the
/// other derivation; the two pinned shares, which carry one ephemeral key,
/// opened under the one agreement a restore grant keeps for it and refused
/// under it as without it (Amendment 4); and the real writer's shares opened
/// by the construction the vector states, a second record of one object
/// refused under one agreement.
/// </summary>
[TestClass]
public sealed class SealedRecordKeyV12ConformanceTests
{
    private static JsonDocument Vectors { get; } =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors", "records-v12.json")));

    private static JsonDocument AesGcm { get; } =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors", "aes-gcm.json")));

    private static JsonElement Inputs => Vectors.RootElement.GetProperty("inputs");

    private static JsonElement Agreement => Vectors.RootElement.GetProperty("agreement");

    private static List<JsonElement> Records => [.. Vectors.RootElement.GetProperty("records").EnumerateArray()];

    private static byte[] Hex(JsonElement element, string name) =>
        Convert.FromHexString(element.GetProperty(name).GetString()!);

    private static RepositoryId Repo => RepositoryId.FromBytes(Hex(Inputs, "repository_id"));

    private static ObjectId ObjectOf(JsonElement record) => ObjectId.FromBytes(Hex(record, "object_id"));

    private static ushort Stamp => Inputs.GetProperty("container_version").GetUInt16();

    /// <summary>The record's 80-byte share, as the aes-gcm.json case that seals it pins it.</summary>
    private static byte[] ShareOf(JsonElement record)
    {
        var caseName = record.GetProperty("share_sealed_in").GetString()!.Split(' ').Last();
        var sealedCase = AesGcm.RootElement.GetProperty("cases").EnumerateArray()
            .Single(candidate => candidate.GetProperty("name").GetString() == caseName);

        // The case is the record's own seal, and the share it completes is
        // the agreement's public key and then that seal, nothing else.
        Assert.AreEqual(record.GetProperty("wrapping_key").GetString(), sealedCase.GetProperty("key").GetString());
        Assert.AreEqual(record.GetProperty("content_key").GetString(), sealedCase.GetProperty("plaintext").GetString());
        Assert.AreEqual(record.GetProperty("share_aad").GetString(), sealedCase.GetProperty("aad").GetString());
        Assert.AreEqual("000000000000000000000000", sealedCase.GetProperty("iv").GetString());
        var share = Hex(sealedCase, "share");
        CollectionAssert.AreEqual(
            (byte[])[.. Hex(Agreement, "ephemeral_public_key"), .. Hex(sealedCase, "ciphertext"), .. Hex(sealedCase, "tag")],
            share);
        Assert.HasCount(SealedRecordKey.SealedLength, share);
        return share;
    }

    /// <summary>
    /// The wrapping key as the specification's text gives it (05 §2.2), with
    /// <paramref name="info"/> the vector's: written here, not taken from the
    /// product, which is what lets it judge the product's shares.
    /// </summary>
    private static byte[] WrappingKey(ReadOnlySpan<byte> shared, ReadOnlySpan<byte> ephemeralPublic, ReadOnlySpan<byte> info)
    {
        var salt = new byte[64];
        ephemeralPublic.CopyTo(salt);
        Hex(Inputs, "sealing_public_key").CopyTo(salt, 32);
        var key = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, key, salt, info);
        return key;
    }

    private static RepositoryReadAuthority Authority()
    {
        using var vectors = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors", "write-only.json")));
        return WriteOnlyDerivation.FromRoot(
            Convert.FromHexString(vectors.RootElement.GetProperty("inputs").GetProperty("root").GetString()!));
    }

    [TestMethod]
    public void TheSealingKeys_AreTheConformanceRootsAndTheAgreement_IsOneSecretFromBothSides()
    {
        using var authority = Authority();
        Assert.AreEqual(Inputs.GetProperty("sealing_scalar").GetString(), Convert.ToHexStringLower(authority.SealingPrivateKey));
        Assert.AreEqual(
            Inputs.GetProperty("sealing_public_key").GetString(), Convert.ToHexStringLower(authority.Credential.SealingPublicKey));

        using var ephemeral = Bodu.Security.Cryptography.X25519.Create();
        ephemeral.ImportPrivateKey(Hex(Inputs, "ephemeral_scalar"));
        var ephemeralPublic = ephemeral.ExportPublicKey();
        Assert.AreEqual(Agreement.GetProperty("ephemeral_public_key").GetString(), Convert.ToHexStringLower(ephemeralPublic));
        Assert.AreEqual(
            Agreement.GetProperty("shared_secret").GetString(),
            Convert.ToHexStringLower(ephemeral.DeriveSharedSecret(authority.Credential.SealingPublicKey)));

        using var recipient = Bodu.Security.Cryptography.X25519.Create();
        recipient.ImportPrivateKey(authority.SealingPrivateKey);
        Assert.AreEqual(
            Agreement.GetProperty("shared_secret").GetString(),
            Convert.ToHexStringLower(recipient.DeriveSharedSecret(ephemeralPublic)));
        Assert.AreEqual(
            Agreement.GetProperty("hkdf_salt").GetString(),
            Convert.ToHexStringLower((byte[])[.. ephemeralPublic, .. authority.Credential.SealingPublicKey]));
    }

    [TestMethod]
    public void EachRecordsWrappingKey_IsTheAgreementWithItsObjectInTheInfo_AndNoOtherKey()
    {
        var shared = Hex(Agreement, "shared_secret");
        var ephemeralPublic = Hex(Agreement, "ephemeral_public_key");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in Records)
        {
            var info = Hex(record, "hkdf_info");
            CollectionAssert.AreEqual((byte[])[.. "fbp/seal-record/v12"u8, .. Hex(record, "object_id")], info);
            var wrapping = Convert.ToHexStringLower(WrappingKey(shared, ephemeralPublic, info));
            Assert.AreEqual(record.GetProperty("wrapping_key").GetString(), wrapping);
            Assert.IsTrue(keys.Add(wrapping), "two objects under one agreement took one wrapping key");

            // The content key a share seals is the writer's, expanded from
            // the blob's seed with the object (03 §5.4), as at formats 3 to 11.
            var contentKey = new byte[RecordKeyDeriver.RecordKeyLength];
            RecordKeyDeriver.DeriveFromSeed(Hex(Inputs, "seed"), ObjectOf(record), contentKey);
            Assert.AreEqual(record.GetProperty("content_key").GetString(), Convert.ToHexStringLower(contentKey));
        }

        var perRecord = Convert.ToHexStringLower(WrappingKey(shared, ephemeralPublic, "fbp/seal-content/v2"u8));
        Assert.AreEqual(
            Vectors.RootElement.GetProperty("separation_checks").GetProperty("per_record_aead_key").GetString(), perRecord);
        Assert.DoesNotContain(perRecord, keys, "formats 3 to 11's key from one agreement is no record's wrapping key");
    }

    [TestMethod]
    public void TheAssociatedData_IsTheRealWritersBytes_TheShareAndTheRecordUnderTheStampTwelve()
    {
        foreach (var record in Records)
        {
            var shareAad = new byte[SealedRecordKey.AadLength];
            SealedRecordKey.WriteAad(Repo, ObjectOf(record), shareAad);
            Assert.AreEqual(record.GetProperty("share_aad").GetString(), Convert.ToHexStringLower(shareAad));

            var recordAad = new byte[RecordAad.RelocatableLength];
            RecordAad.WriteRelocatable(Repo, Stamp, (ObjectType)Inputs.GetProperty("object_type").GetByte(), ObjectOf(record), recordAad);
            Assert.AreEqual(record.GetProperty("record_aad").GetString(), Convert.ToHexStringLower(recordAad));
        }
    }

    [TestMethod]
    public void EachPinnedShare_OpensThroughTheRealOpener_ToItsContentKey()
    {
        using var authority = Authority();
        foreach (var record in Records)
        {
            var share = ShareOf(record);
            var contentKey = SealedRecordKey.Open(authority.SealingPrivateKey, share, Repo, ObjectOf(record), Stamp);
            Assert.AreEqual(record.GetProperty("content_key").GetString(), Convert.ToHexStringLower(contentKey));

            // A reader holding no envelope opens it by either derivation, and
            // the one that opens it is format 12's.
            var either = SealedRecordKey.OpenUnderEitherDerivation(
                authority.SealingPrivateKey, share, Repo, ObjectOf(record), out var underBlobAgreement);
            Assert.AreEqual(record.GetProperty("content_key").GetString(), Convert.ToHexStringLower(either));
            Assert.IsTrue(underBlobAgreement);
        }
    }

    [TestMethod]
    public void APinnedShare_IsRefusedForAnotherObject_AnotherRepository_AndTheOtherDerivation()
    {
        using var authority = Authority();
        var byName = Records.ToDictionary(record => record.GetProperty("name").GetString()!, StringComparer.Ordinal);
        var refusals = Vectors.RootElement.GetProperty("refusals").EnumerateArray()
            .Where(refusal => refusal.TryGetProperty("open", out _))
            .ToList();
        Assert.HasCount(3, refusals);
        foreach (var refusal in refusals)
        {
            var record = byName[refusal.GetProperty("open").GetString()!];
            var share = ShareOf(record);
            var objectId = refusal.TryGetProperty("object_id_of", out var other)
                ? ObjectOf(byName[other.GetString()!])
                : ObjectOf(record);
            var repository = refusal.TryGetProperty("repository_id", out _)
                ? RepositoryId.FromBytes(Hex(refusal, "repository_id"))
                : Repo;
            var stamp = refusal.TryGetProperty("container_version", out var container) ? container.GetUInt16() : Stamp;

            Assert.ThrowsExactly<SealedContentException>(
                () => SealedRecordKey.Open(authority.SealingPrivateKey, share, repository, objectId, stamp),
                refusal.GetProperty("why").GetString() ?? string.Empty);
        }
    }

    [TestMethod]
    public void ThePinnedShares_OpenUnderOneKeptAgreement_AndAreRefusedUnderItAsWithout()
    {
        // Both pinned shares carry the vector's one ephemeral key. A restore
        // grant keeps the agreement the first gives and opens the second
        // under it, and what it refuses without a kept agreement it refuses
        // with one: only the agreement is reused, not a wrapping key.
        using var authority = Authority();
        using var kept = new KeptAgreements(authority.SealingPrivateKey);
        foreach (var record in Records)
        {
            var contentKey = SealedRecordKey.Open(kept, ShareOf(record), Repo, ObjectOf(record), Stamp);
            Assert.AreEqual(record.GetProperty("content_key").GetString(), Convert.ToHexStringLower(contentKey));
        }

        Assert.AreEqual(1L, kept.AgreementsMade);
        Assert.AreEqual(1, kept.Count);

        var byName = Records.ToDictionary(record => record.GetProperty("name").GetString()!, StringComparer.Ordinal);
        var refusals = Vectors.RootElement.GetProperty("refusals").EnumerateArray()
            .Where(refusal => refusal.TryGetProperty("open", out _))
            .ToList();
        var opensOfTheirOwn = 0;
        foreach (var refusal in refusals)
        {
            var record = byName[refusal.GetProperty("open").GetString()!];
            var objectId = refusal.TryGetProperty("object_id_of", out var other)
                ? ObjectOf(byName[other.GetString()!])
                : ObjectOf(record);
            var repository = refusal.TryGetProperty("repository_id", out _)
                ? RepositoryId.FromBytes(Hex(refusal, "repository_id"))
                : Repo;
            var stamp = refusal.TryGetProperty("container_version", out var container) ? container.GetUInt16() : Stamp;
            opensOfTheirOwn += FormatVersions.HasBlobSealingAgreements(stamp) ? 0 : 1;

            Assert.ThrowsExactly<SealedContentException>(
                () => SealedRecordKey.Open(kept, ShareOf(record), repository, objectId, stamp),
                refusal.GetProperty("why").GetString() ?? string.Empty);
        }

        Assert.AreEqual(1, opensOfTheirOwn, "the other derivation's refusal is the only one that agrees afresh");
        Assert.AreEqual(1L + opensOfTheirOwn, kept.AgreementsMade);
    }

    [TestMethod]
    public void TheRealWritersShares_OpenByTheConstructionTheVectorStates_AndASecondSealOfOneObjectIsRefused()
    {
        using var authority = Authority();
        var sealingPublic = Hex(Inputs, "sealing_public_key");
        using var agreement = BlobSealingAgreement.Make(sealingPublic);

        var ephemeralKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in Records)
        {
            var share = new byte[SealedRecordKey.SealedLength];
            SealedRecordKey.Seal(agreement, sealingPublic, Hex(record, "content_key"), Repo, ObjectOf(record), share);
            var ephemeralPublic = share.AsSpan(0, ContentSealing.KeyLength).ToArray();
            ephemeralKeys.Add(Convert.ToHexStringLower(ephemeralPublic));

            // Opened as an independent reader would open it: the agreement
            // from the sealing scalar's side, the info the vector states, the
            // share's associated data, and AES-256-GCM under the zero nonce.
            using var recipient = Bodu.Security.Cryptography.X25519.Create();
            recipient.ImportPrivateKey(authority.SealingPrivateKey);
            var shared = recipient.DeriveSharedSecret(ephemeralPublic);
            var wrapping = WrappingKey(shared, ephemeralPublic, Hex(record, "hkdf_info"));
            var opened = new byte[32];
            using (var aead = new AesGcm(wrapping, tagSizeInBytes: 16))
            {
                aead.Decrypt(new byte[12], share.AsSpan(32, 32), share.AsSpan(64, 16), opened, Hex(record, "share_aad"));
            }

            Assert.AreEqual(record.GetProperty("content_key").GetString(), Convert.ToHexStringLower(opened));
        }

        Assert.HasCount(1, ephemeralKeys, "one agreement sealed both records");

        var twice = Vectors.RootElement.GetProperty("refusals").EnumerateArray()
            .Single(refusal => refusal.TryGetProperty("seal", out _));
        var first = Records.Single(record => record.GetProperty("name").GetString() == twice.GetProperty("seal").GetString());
        Assert.ThrowsExactly<InvalidOperationException>(
            () => SealedRecordKey.Seal(
                agreement, sealingPublic, Hex(first, "content_key"), Repo, ObjectOf(first), new byte[SealedRecordKey.SealedLength]),
            twice.GetProperty("why").GetString() ?? string.Empty);
    }
}
