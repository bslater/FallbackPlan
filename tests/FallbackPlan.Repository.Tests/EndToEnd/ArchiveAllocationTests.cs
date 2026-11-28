using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What archiving allocates for each byte it archives (NFR-PERF-001: memory
/// bounded by configuration, not by input size). The live set a capture holds
/// is bounded, but a buffer allocated for each segment and let go is garbage
/// the collector must reach, and the working set holds it until it does: at a
/// segment of about a mebibyte each is a large object, which only a full
/// collection takes back. This holds what the pipeline allocates per mebibyte
/// of unique content, at the default policy, to a small part of the content.
/// </summary>
/// <remarks>
/// Allocation is counted process-wide, since the pipeline's stages run on
/// threads of their own, so the class runs alone.
/// </remarks>
[DoNotParallelize] // Counts every allocation the process makes.
[TestClass]
public sealed class ArchiveAllocationTests : ArchiveTestHarness
{
    private const int Mebibyte = 1024 * 1024;

    /// <summary>Enough content for many segments and two blobs' worth of records at the default policy.</summary>
    private const int ArchivedMebibytes = 160;

    /// <summary>
    /// What archiving may allocate for each mebibyte it archives: an eighth
    /// of it. Sealing a record into a buffer of its own allocated a mebibyte
    /// a mebibyte; with the record buffer kept, what is left is about 60 KB.
    /// </summary>
    private const double BytesPerArchivedMebibyte = 128 * 1024;

    /// <summary>Unique content, made a mebibyte at a time as it is read, so the test holds none of it.</summary>
    private sealed class UniqueContent(int mebibytes) : Stream
    {
        private readonly byte[] _block = new byte[Mebibyte];
        private long _position;
        private int _filled = -1;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => (long)mebibytes * Mebibyte;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position >= Length)
            {
                return 0;
            }

            var block = (int)(_position / Mebibyte);
            if (block != _filled)
            {
                // A counter in counter mode: different everywhere, the same each run.
                Span<byte> seed = stackalloc byte[8];
                for (var at = 0; at < Mebibyte; at += 32)
                {
                    BitConverter.TryWriteBytes(seed, ((long)block * Mebibyte) + at);
                    SHA256.HashData(seed, _block.AsSpan(at, 32));
                }

                _filled = block;
            }

            var within = (int)(_position % Mebibyte);
            var count = Math.Min(buffer.Length, Mebibyte - within);
            _block.AsSpan(within, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [TestMethod]
    public async Task ArchivingUniqueContent_AllocatesLittleForEachMebibyteItArchives()
    {
        using var keys = CreateKeys();
        var archiver = new FileArchiver(
            CapturePolicy.Default, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
            new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

        // Once, so that what the pipeline sets up the first time is not counted.
        await using (var warm = new UniqueContent(8))
        {
            await archiver.ArchiveAsync(warm, CancellationToken.None);
        }

        var before = GC.GetTotalAllocatedBytes(precise: true);
        await using (var content = new UniqueContent(ArchivedMebibytes))
        {
            var archived = await archiver.ArchiveAsync(content, CancellationToken.None);
            Assert.AreEqual((long)ArchivedMebibytes * Mebibyte, archived.LogicalLength);
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        var perMebibyte = allocated / (double)ArchivedMebibytes;
        Assert.IsLessThan(
            BytesPerArchivedMebibyte,
            perMebibyte,
            string.Create(CultureInfo.InvariantCulture,
                $"archiving {ArchivedMebibytes} MiB of unique content allocated {allocated} bytes, {perMebibyte:f0} for each mebibyte"));
    }
}
