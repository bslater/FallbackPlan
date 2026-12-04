using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a store reads from a record without any key (threat-model T-11,
/// open question Q29). This does not establish NFR-SEC-004, whose acceptance
/// names identifiers and not lengths: it pins a channel that requirement
/// leaves open. A record's header is cleartext so
/// that a recovery scan can walk a blob before choosing a key
/// (spec 04 §2), and up to format 8 it states the plaintext length of what
/// the record holds. A file no larger than one segment is one record, so a
/// store learns its exact size, compressed or not; with compression off the
/// stored length says the same again. Padding the stored bytes alone could
/// not hide it.
/// <para>
/// From format 9 the header states none (ADR-0223), and a file that
/// compresses shows only its compressed size. One that does not compress is
/// stored as it is, so its stored length is still its size: format 9 closes
/// the header's channel and leaves that one to padding (Q10).
/// </para>
/// <para>
/// From format 10 every record a writer frames is padded to a Padmé length
/// (ADR-0224), so a file of one segment shows a store a length it shares with
/// every file near its size, whether it compressed or not.
/// </para>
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

    [TestMethod]
    public async Task AtFormatNine_AFileOfOneSegment_ThatCompresses_StatesNoSizeInItsRecordsCleartextHeader()
    {
        var content = new byte[FileSize];

        var header = await HeaderOfOnlyRecordAsync(content, FormatVersions.UnstatedRecordLengths);

        Assert.IsFalse(header.StatesLogicalLength, "nothing in the cleartext states the file's size");
        Assert.AreEqual(0UL, header.LogicalLength);
        Assert.AreNotEqual(CompressionProfile.None, header.CompressionProfile, "it compressed");
        Assert.IsLessThan((uint)FileSize, header.StoredLength, "so all a store sees is its compressed size");
    }

    [TestMethod]
    public async Task AtFormatNine_AFileOfOneSegment_ThatDoesNotCompress_ShowsItsSizeAsItsStoredLength()
    {
        // The channel format 9 leaves open, pinned so that it stays stated:
        // stored as it is, the record's stored length is the file's size.
        var header = await HeaderOfOnlyRecordAsync(
            RandomNumberGenerator.GetBytes(FileSize), FormatVersions.UnstatedRecordLengths);

        Assert.IsFalse(header.StatesLogicalLength);
        Assert.AreEqual(CompressionProfile.None, header.CompressionProfile);
        Assert.AreEqual((uint)FileSize, header.StoredLength, "the size, read from the stored length");
    }

    [TestMethod]
    public async Task AtFormatTen_AFileOfOneSegment_ThatDoesNotCompress_ShowsOnlyItsPaddedLength()
    {
        var header = await HeaderOfOnlyRecordAsync(
            RandomNumberGenerator.GetBytes(FileSize), FormatVersions.PaddedRecords);

        Assert.IsFalse(header.StatesLogicalLength);
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1, header.CompressionProfile);
        Assert.AreNotEqual((uint)FileSize, header.StoredLength, "the size is no longer its stored length");
        Assert.AreEqual(header.StoredLength, (uint)RecordPadding.Padme(header.StoredLength), "a Padmé length");

        var near = await HeaderOfOnlyRecordAsync(
            RandomNumberGenerator.GetBytes(FileSize + 200), FormatVersions.PaddedRecords, firstCounter: 2);
        Assert.AreEqual(header.StoredLength, near.StoredLength, "and a file of a nearby size shows the same one");
    }

    [TestMethod]
    public async Task AtFormatTen_AFileOfOneSegment_ThatCompresses_ShowsOnlyItsPaddedCompressedLength()
    {
        var header = await HeaderOfOnlyRecordAsync(new byte[FileSize], FormatVersions.PaddedRecords);

        Assert.IsFalse(header.StatesLogicalLength);
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1, header.CompressionProfile);
        Assert.IsLessThan((uint)FileSize, header.StoredLength, "it compressed");
        Assert.AreEqual(header.StoredLength, (uint)RecordPadding.Padme(header.StoredLength), "a Padmé length");
    }

    private async Task<RecordHeader> HeaderOfOnlyRecordAsync(
        byte[] content, ushort repositoryFormatVersion = FormatVersions.SealedDataPlane, ulong firstCounter = 1)
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        ArchiveResult archived;
        using (var source = new MemoryStream(content))
        {
            archived = await CreateArchiver(store, keys, SmallBlobPolicy, firstCounter, repositoryFormatVersion)
                .ArchiveAsync(source, CancellationToken.None);
        }

        var segment = Assert.ContainsSingle(archived.SegmentReferences);

        RecordTableEntry entry;
        string blobFile;
        using (var probe = new RepositoryReader(Repo, keys, store, Authority))
        {
            await probe.LoadBlobsAsync(CancellationToken.None);
            Assert.IsTrue(probe.TryLocateRecord(segment.ObjectId, out var blobStoreKey, out entry));
            blobFile = Path.Combine(StoreRoot, blobStoreKey.Value.Replace('/', Path.DirectorySeparatorChar));

            // And what the header no longer states, the footer still does:
            // the file restores whole.
            Assert.AreEqual((ulong)content.Length, entry.LogicalLength);
            using var restored = new MemoryStream();
            var restore = await probe.RestoreAsync(archived.SegmentReferences, restored, CancellationToken.None);
            Assert.IsTrue(restore.Success, restore.FailureDetail);
            SequenceAssert.AreEqual(content, restored.ToArray());
        }

        // Only the stored bytes from here: no key, no index, no catalogue.
        var stored = await File.ReadAllBytesAsync(blobFile, CancellationToken.None);
        return RecordHeader.Parse(
            stored.AsSpan((int)entry.PhysicalOffset, RecordHeader.Length),
            FormatVersions.ContainerVersion(repositoryFormatVersion, dataClass: true));
    }
}
