using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The whole-file hash an archive gives a file version (FR-MAN-003;
/// specification 06 §4.2): the SHA-256 of the file's bytes in their order,
/// whichever path each segment takes through the staged pipeline (ADR-0029
/// §1). A segment may be written as a new record, reused from the prior
/// version by position or by content, or reused from another segment of the
/// same run, at one upload worker or many. Restore checks its reassembly
/// against this hash, so a hash that missed a reused segment, or took one
/// twice or out of order, would fail every restore of the file.
/// </summary>
[TestClass]
public sealed class WholeFileHashTests : ArchiveTestHarness
{
    private const int Mebibyte = 1024 * 1024;

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(false, 8)]
    [DataRow(true, 1)]
    [DataRow(true, 8)]
    public async Task ANewFile_HashesAsItsBytes(bool cdc, int concurrency)
    {
        var content = RandomBytes((3 * Mebibyte) + 4321, seed: 11);

        var result = await ArchiveAsync(SmallPolicy(cdc), concurrency, content, prior: null, firstCounter: 1);

        Assert.IsGreaterThan(8, result.SegmentReferences.Count, "the file is many segments");
        AssertHashesAs(content, result);
    }

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(false, 8)]
    [DataRow(true, 1)]
    [DataRow(true, 8)]
    public async Task AFileWhoseSegmentsRepeat_HashesAsItsBytes_ThoughMostAreReusedWithinTheRun(bool cdc, int concurrency)
    {
        var block = RandomBytes(256 * 1024, seed: 3);
        var content = new byte[(block.Length * 12) + 777];
        for (var copy = 0; copy < 12; copy++)
        {
            block.CopyTo(content, copy * block.Length);
        }

        RandomBytes(777, seed: 4).CopyTo(content, block.Length * 12);

        var result = await ArchiveAsync(SmallPolicy(cdc), concurrency, content, prior: null, firstCounter: 1);

        Assert.IsLessThan(result.SegmentReferences.Count / 2, result.RecordsWritten, "most segments are reused within the run");
        AssertHashesAs(content, result);
    }

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(false, 8)]
    [DataRow(true, 1)]
    [DataRow(true, 8)]
    public async Task AChangedFile_HashesAsItsBytes_ThoughMostSegmentsAreReusedFromThePriorVersion(bool cdc, int concurrency)
    {
        var original = RandomBytes((2 * Mebibyte) + 99, seed: 21);
        var first = await ArchiveAsync(SmallPolicy(cdc), concurrency, original, prior: null, firstCounter: 1);

        // fixed-v1 reuses by position, so a byte changes in place; cdc-v1
        // reuses by content, so bytes go in and shift everything after them.
        byte[] changed;
        if (cdc)
        {
            changed = [.. original.AsSpan(0, Mebibyte), .. RandomBytes(1000, seed: 22), .. original.AsSpan(Mebibyte)];
        }
        else
        {
            changed = (byte[])original.Clone();
            changed[Mebibyte + 100] ^= 0xFF;
        }

        var second = await ArchiveAsync(SmallPolicy(cdc), concurrency, changed, first, firstCounter: 5_000);

        Assert.IsLessThan(second.SegmentReferences.Count / 2, second.RecordsWritten, "most segments are reused from the prior version");
        AssertHashesAs(changed, second);
    }

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(false, 8)]
    [DataRow(true, 1)]
    [DataRow(true, 8)]
    public async Task ANewFileOfMebibyteSegments_HashesAsItsBytes(bool cdc, int concurrency)
    {
        // The specification's segment sizes, which the cases above cut far
        // below: a mebibyte at fixed-v1, cdc-v1's defaults, and a tail of a
        // few kilobytes. A segment this large is not one the barrier hashes
        // alone; the tail is.
        var content = RandomBytes((13 * Mebibyte) + 4321, seed: 31);

        var result = await ArchiveAsync(MebibytePolicy(cdc), concurrency, content, prior: null, firstCounter: 1);

        Assert.IsGreaterThan(4, result.SegmentReferences.Count, "the file is many segments");
        Assert.IsGreaterThan(1, result.Blobs.Count, "the file spans blobs");
        AssertHashesAs(content, result);
    }

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(false, 8)]
    [DataRow(true, 1)]
    [DataRow(true, 8)]
    public async Task AChangedFileOfMebibyteSegments_HashesAsItsBytes_ThoughMostAreReusedFromThePriorVersion(
        bool cdc, int concurrency)
    {
        var original = RandomBytes((9 * Mebibyte) + 99, seed: 41);
        var first = await ArchiveAsync(MebibytePolicy(cdc), concurrency, original, prior: null, firstCounter: 1);

        byte[] changed;
        if (cdc)
        {
            changed = [.. original.AsSpan(0, 4 * Mebibyte), .. RandomBytes(1000, seed: 42), .. original.AsSpan(4 * Mebibyte)];
        }
        else
        {
            changed = (byte[])original.Clone();
            changed[(4 * Mebibyte) + 100] ^= 0xFF;
        }

        var second = await ArchiveAsync(MebibytePolicy(cdc), concurrency, changed, first, firstCounter: 5_000);

        Assert.IsLessThan(second.SegmentReferences.Count / 2, second.RecordsWritten, "most segments are reused from the prior version");
        AssertHashesAs(changed, second);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnEmptyFile_HashesAsNothing(bool cdc)
    {
        var result = await ArchiveAsync(SmallPolicy(cdc), concurrency: 4, [], prior: null, firstCounter: 1);

        Assert.IsEmpty(result.SegmentReferences);
        AssertHashesAs([], result);
    }

    private static CapturePolicy SmallPolicy(bool cdc) => cdc ? CdcPolicy : SmallBlobPolicy;

    /// <summary>
    /// The specification's segmentation: fixed-v1 at a mebibyte, or cdc-v1 at
    /// its defaults, in blobs small enough that a file of a few segments spans
    /// several.
    /// </summary>
    private static CapturePolicy MebibytePolicy(bool cdc) => CapturePolicy.Default with
    {
        SegmentationProfile = cdc ? Domain.Profiles.SegmentationProfile.CdcV1 : Domain.Profiles.SegmentationProfile.FixedV1,
        CdcParameters = cdc ? CdcParameters.Default : null,
        BlobWriteProfile = BlobWriteProfile.LocalDefault with
        {
            TargetSizeBytes = 4 * Mebibyte,
            MaximumSizeBytes = 16 * Mebibyte,
        },
    };

    private async Task<ArchiveResult> ArchiveAsync(
        CapturePolicy policy, int concurrency, byte[] content, ArchiveResult? prior, ulong firstCounter)
    {
        using var keys = CreateKeys();
        var archiver = CreateArchiver(CreateStore(), keys, policy with { Concurrency = concurrency }, firstCounter);
        using var source = new MemoryStream(content, writable: false);
        return prior is null
            ? await archiver.ArchiveAsync(source, CancellationToken.None)
            : await archiver.ArchiveAsync(source, prior, CancellationToken.None);
    }

    private static void AssertHashesAs(byte[] content, ArchiveResult result) =>
        SequenceAssert.AreEqual(SHA256.HashData(content), [.. result.WholeFileHash]);

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
