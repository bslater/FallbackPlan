using System.Security.Cryptography;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a store reads from a record without any key (threat-model T-11,
/// open question Q29). This does not establish NFR-SEC-004, whose acceptance
/// names identifiers and not lengths: it pins a channel that requirement
/// leaves open. A record's header is cleartext so
/// that a recovery scan can walk a blob before choosing a key
/// (spec 04 §2), and it states the plaintext length of what the record
/// holds. A file no larger than one segment is one record, so a store learns
/// its exact size, compressed or not; with compression off the stored length
/// says the same again. Padding the stored bytes alone could not hide it.
/// </summary>
/// <remarks>
/// The record is located through the index, which the test holds the keys
/// for. A store finds the same offset without them, by walking the framing
/// from the end of the cleartext envelope, each header giving the length of
/// the record after it.
/// </remarks>
[TestClass]
public sealed class RecordHeaderLengthTests : ArchiveTestHarness
{
    /// <summary>Smaller than the harness's 64 KiB segment, so the file is one record.</summary>
    private const int FileSize = 12_345;

    [TestMethod]
    public async Task AFileOfOneSegment_ThatCompresses_HasItsExactSizeInItsRecordsCleartextHeader()
    {
        var header = await HeaderOfOnlyRecordAsync(new byte[FileSize]);

        Assert.AreEqual((ulong)FileSize, header.LogicalLength, "the file's exact size, read without any key");
        Assert.AreNotEqual(CompressionProfile.None, header.CompressionProfile, "and it compressed");
        Assert.IsLessThan((uint)FileSize, header.StoredLength, "so what is stored is smaller than what it states");
    }

    [TestMethod]
    public async Task AFileOfOneSegment_ThatDoesNotCompress_HasItsExactSizeTwiceInItsRecordsCleartextHeader()
    {
        var header = await HeaderOfOnlyRecordAsync(RandomNumberGenerator.GetBytes(FileSize));

        Assert.AreEqual((ulong)FileSize, header.LogicalLength, "the file's exact size, read without any key");
        Assert.AreEqual(CompressionProfile.None, header.CompressionProfile, "stored as it is");
        Assert.AreEqual((uint)FileSize, header.StoredLength, "so the stored length states it too");
    }

    private async Task<RecordHeader> HeaderOfOnlyRecordAsync(byte[] content)
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var source = new MemoryStream(content);
        var archived = await CreateArchiver(store, keys).ArchiveAsync(source, CancellationToken.None);
        var segment = Assert.ContainsSingle(archived.SegmentReferences);

        RecordTableEntry entry;
        string blobFile;
        using (var probe = new RepositoryReader(Repo, keys, store, Authority))
        {
            await probe.LoadBlobsAsync(CancellationToken.None);
            Assert.IsTrue(probe.TryLocateRecord(segment.ObjectId, out var blobStoreKey, out entry));
            blobFile = Path.Combine(StoreRoot, blobStoreKey.Value.Replace('/', Path.DirectorySeparatorChar));
        }

        // Only the stored bytes from here: no key, no index, no catalogue.
        var stored = await File.ReadAllBytesAsync(blobFile, CancellationToken.None);
        return RecordHeader.Parse(stored.AsSpan((int)entry.PhysicalOffset, RecordHeader.Length));
    }
}
