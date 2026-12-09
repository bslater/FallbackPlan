using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What an archive session writes at format 12
/// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)):
/// every data blob is stamped 12 and its records' keys are sealed under one
/// key agreement, so every share in a blob carries one ephemeral public key,
/// and a file restores byte for byte from them. At format 11 nothing changes:
/// each record's share carries an ephemeral key of its own. Establishes
/// FR-ARCH-012 for format 12, and NFR-PERF-002's sealing at it: the session
/// takes no share from a pool, because one agreement serves a blob.
/// </summary>
/// <remarks>
/// The shares are read from the stored bytes, located through the index the
/// test holds the keys for; a store reads the same 32 bytes at the same
/// offsets without any key, which is the grouping ADR-0235 states a store
/// sees (threat model T-11).
/// </remarks>
[TestClass]
public sealed class AgreementSealedArchiveTests : ArchiveTestHarness
{
    [TestMethod]
    public async Task AtFormatTwelve_EachDataBlobsRecordsShareOneEphemeralKey_AndTheFileRestores()
    {
        var shares = await SharesByBlobAsync(BuildTestFile(), repositoryFormatVersion: 12);

        Assert.IsGreaterThan(1, shares.Count, "the file spans several blobs");
        Assert.IsTrue(shares.Values.Any(blob => blob.Shares.Count > 1), "and some blob holds several records");
        foreach (var (stamp, blobShares) in shares.Values)
        {
            Assert.AreEqual((ushort)12, stamp, "a format-12 repository stamps its data blobs 12");
            Assert.HasCount(1, blobShares.Select(Ephemeral).Distinct(), "one agreement seals a blob's records");
            Assert.HasCount(blobShares.Count, blobShares.Select(Convert.ToHexString).Distinct());
        }

        Assert.HasCount(
            shares.Count, shares.Values.Select(blob => Ephemeral(blob.Shares[0])).Distinct(),
            "and each blob makes an agreement of its own");
    }

    [TestMethod]
    public async Task AtFormatEleven_EachRecordsShareCarriesAnEphemeralKeyOfItsOwn()
    {
        var shares = await SharesByBlobAsync(BuildTestFile(), FormatVersions.AccountNames);

        var all = shares.Values.SelectMany(blob => blob.Shares).ToList();
        Assert.IsGreaterThan(1, all.Count);
        Assert.IsTrue(shares.Values.All(blob => blob.Stamp == FormatVersions.UnstatedRecordLengths));
        Assert.HasCount(all.Count, all.Select(Ephemeral).Distinct(), "a fresh agreement to every record");
    }

    private static string Ephemeral(byte[] share) => Convert.ToHexString(share, 0, 32);

    /// <summary>
    /// Archives <paramref name="content"/> at a format, restores it byte for
    /// byte, and answers each data blob's stamp and its records' shares as
    /// the store holds them.
    /// </summary>
    private async Task<Dictionary<string, (ushort Stamp, List<byte[]> Shares)>> SharesByBlobAsync(
        byte[] content, ushort repositoryFormatVersion)
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        ArchiveResult archived;
        using (var source = new MemoryStream(content))
        {
            archived = await CreateArchiver(store, keys, SmallBlobPolicy, firstCounter: 1, repositoryFormatVersion)
                .ArchiveAsync(source, CancellationToken.None);
        }

        var byBlob = new Dictionary<string, (ushort Stamp, List<byte[]> Shares)>(StringComparer.Ordinal);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);

        using (var restored = new MemoryStream())
        {
            var restore = await reader.RestoreAsync(archived.SegmentReferences, restored, CancellationToken.None);
            Assert.IsTrue(restore.Success, restore.FailureDetail);
            SequenceAssert.AreEqual(content, restored.ToArray());
        }

        foreach (var objectId in archived.SegmentReferences.Select(reference => reference.ObjectId).Distinct())
        {
            Assert.IsTrue(reader.TryLocateRecord(objectId, out var blobStoreKey, out var entry));
            var bytes = await File.ReadAllBytesAsync(
                Path.Combine(StoreRoot, blobStoreKey.Value.Replace('/', Path.DirectorySeparatorChar)),
                CancellationToken.None);

            if (!byBlob.TryGetValue(blobStoreKey.Value, out var blob))
            {
                blob = (BlobEnvelope.Parse(bytes).FormatVersion, []);
                byBlob[blobStoreKey.Value] = blob;
            }

            blob.Shares.Add(bytes.AsSpan(
                (int)entry.PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset,
                SealedRecordKey.SealedLength).ToArray());
        }

        return byBlob;
    }
}
