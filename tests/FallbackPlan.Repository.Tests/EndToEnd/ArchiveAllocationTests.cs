using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What archiving allocates for each byte it archives (NFR-PERF-001: memory
/// bounded by configuration, not by input size). The live set a capture holds
/// is bounded, but a buffer allocated for each segment and let go is garbage
/// the collector must reach, and the working set holds it until it does: at a
/// segment of about a mebibyte each is a large object, which only a full
/// collection takes back. This holds what a session allocates for each
/// mebibyte of unique content, at the default policy, past what it sets up
/// once, to a small part of the content;
/// and, at cdc-v1's default parameters, what it allocates for each file it
/// archives and for each run between a sparse file's holes, to a small part of
/// the maximum segment: a buffer of that size made for each would be 8 MiB of
/// garbage a file, however short.
/// </summary>
/// <remarks>
/// <para>
/// Allocation is counted process-wide, since the pipeline's stages run on
/// threads of their own, so the class runs alone.
/// </para>
/// <para>
/// What is held is the median file and the median mebibyte, not the mean. A
/// session makes a segment buffer the first time its pipeline holds that many
/// in flight, which turns on how its threads are scheduled, so one can be made
/// in any file, however warm the session: at cdc-v1's defaults each is 8 MiB.
/// The buffers are bounded by configuration, so there are only a few such
/// files, never half of them, while a cost of each file or mebibyte is in every
/// one.
/// </para>
/// </remarks>
[DoNotParallelize] // Counts every allocation the process makes.
[TestClass]
public sealed class ArchiveAllocationTests : ArchiveTestHarness
{
    private const int Mebibyte = 1024 * 1024;

    /// <summary>Enough content for many segments and two blobs' worth of records at the default policy.</summary>
    private const int ArchivedMebibytes = 160;

    /// <summary>
    /// What a session may allocate for the median mebibyte it archives, once a
    /// first file has set it up: a thirty-second of it. Sealing a record into
    /// a buffer of its own allocated a mebibyte a mebibyte; with the record
    /// buffer kept, what is left is about 6 KB, the blobs' own and small
    /// objects for each record. The bound is under what one more allocation
    /// of 64 KiB a segment would add.
    /// </summary>
    private const double BytesPerArchivedMebibyte = 32 * 1024;

    /// <summary>Files a session archives, long enough that most carry bytes past their first segment.</summary>
    private const int Files = 32;

    private const int FileMebibytes = 2;

    /// <summary>Stretches of a sparse file's data, a hole after each.</summary>
    private const int Runs = 64;

    private const int RunBytes = 64 * 1024;

    /// <summary>
    /// What archiving may allocate for the median file, or each run between
    /// holes, at cdc-v1's default parameters: an eighth of the 8 MiB maximum
    /// segment.
    /// </summary>
    private const double BytesPerFileOrRun = 1024 * 1024;

    /// <summary>cdc-v1 at its default parameters: a maximum segment of 8 MiB.</summary>
    private static CapturePolicy CdcDefaultPolicy { get; } = CapturePolicy.Default with
    {
        SegmentationProfile = SegmentationProfile.CdcV1,
        CdcParameters = CdcParameters.Default,
    };

    /// <summary>
    /// Unique content, made a mebibyte at a time as it is read, so the test
    /// holds none of it; streams that start at different blocks share none.
    /// Streams read in turn may make their blocks in one buffer. Given
    /// readings, it notes what the process has allocated as it starts each
    /// mebibyte.
    /// </summary>
    private sealed class UniqueContent(int mebibytes, long firstBlock = 0, byte[]? block = null, long[]? readings = null)
        : Stream
    {
        private readonly byte[] _block = block ?? new byte[Mebibyte];
        private long _position;
        private long _filled = -1;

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

        // Answered in place: the base class's asynchronous read allocates for
        // every call, which would be counted as the pipeline's.
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override int Read(Span<byte> buffer)
        {
            if (_position >= Length)
            {
                return 0;
            }

            var block = firstBlock + (_position / Mebibyte);
            if (block != _filled)
            {
                if (readings is not null)
                {
                    readings[block - firstBlock] = GC.GetTotalAllocatedBytes(precise: true);
                }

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

    /// <summary>The middle of <paramref name="values"/>, which it sorts.</summary>
    private static long Median(long[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    /// <summary>A sparse file of <see cref="Runs"/> stretches of unique data, each followed by a hole of its length.</summary>
    private static (byte[] Content, SparseExtent[] Holes) SparseFile(int seed)
    {
        var content = new byte[Runs * RunBytes * 2];
        var holes = new SparseExtent[Runs];
        var random = new Random(seed);
        for (var run = 0; run < Runs; run++)
        {
            random.NextBytes(content.AsSpan(run * RunBytes * 2, RunBytes));
            holes[run] = new SparseExtent((ulong)(((run * 2) + 1) * RunBytes), RunBytes);
        }

        return (content, holes);
    }

    [TestMethod]
    public async Task ArchivingUniqueContent_AllocatesLittleForEachMebibyteItArchives()
    {
        using var keys = CreateKeys();
        var archiver = new FileArchiver(
            CapturePolicy.Default, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
            new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

        // Through one session, set up by a first file: a session's buffers,
        // its record buffer and its writer are made once whatever it archives,
        // and a file archived alone pays for them, which spread over the file
        // would read as a cost of each mebibyte.
        var session = archiver.OpenSession();
        await using (session)
        {
            var block = new byte[Mebibyte];
            await using (var warm = new UniqueContent(8, firstBlock: 0, block))
            {
                await session.ArchiveFileAsync(warm, priorVersion: null, CancellationToken.None);
            }

            var readings = new long[ArchivedMebibytes];
            await using (var content = new UniqueContent(ArchivedMebibytes, firstBlock: 8, block, readings))
            {
                var archived = await session.ArchiveFileAsync(content, priorVersion: null, CancellationToken.None);
                Assert.AreEqual((long)ArchivedMebibytes * Mebibyte, archived.LogicalLength);
            }

            // Between the starts of each mebibyte and the next, as the
            // pipeline reads it.
            var perMebibyte = new long[ArchivedMebibytes - 1];
            for (var at = 0; at < perMebibyte.Length; at++)
            {
                perMebibyte[at] = readings[at + 1] - readings[at];
            }

            var allocated = readings[^1] - readings[0];
            var median = Median(perMebibyte);
            Assert.IsLessThan(
                BytesPerArchivedMebibyte,
                (double)median,
                string.Create(CultureInfo.InvariantCulture,
                    $"archiving {ArchivedMebibytes} MiB of unique content allocated {median} bytes for the median mebibyte, {allocated} in all"));
        }
    }

    [TestMethod]
    public async Task ArchivingManyFiles_AtTheCdcDefaults_AllocatesNoMaximumSegmentForEachFile()
    {
        using var keys = CreateKeys();
        var archiver = new FileArchiver(
            CdcDefaultPolicy, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
            new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

        var session = archiver.OpenSession();
        await using (session)
        {
            // Once, so that what the session sets up for its first file is not counted.
            await using (var warm = new UniqueContent(FileMebibytes, firstBlock: 0))
            {
                await session.ArchiveFileAsync(warm, priorVersion: null, CancellationToken.None);
            }

            var segments = 0;
            var block = new byte[Mebibyte];
            var perFile = new long[Files];
            for (var file = 0; file < Files; file++)
            {
                var before = GC.GetTotalAllocatedBytes(precise: true);
                await using (var content = new UniqueContent(FileMebibytes, firstBlock: (file + 1) * FileMebibytes, block))
                {
                    var archived = await session.ArchiveFileAsync(content, priorVersion: null, CancellationToken.None);
                    segments += archived.SegmentReferences.Count;
                }

                perFile[file] = GC.GetTotalAllocatedBytes(precise: true) - before;
            }

            Assert.IsGreaterThan(Files, segments, "the files are cut");
            var allocated = perFile.Sum();
            var median = Median(perFile);
            Assert.IsLessThan(
                BytesPerFileOrRun,
                (double)median,
                string.Create(CultureInfo.InvariantCulture,
                    $"archiving {Files} files of {FileMebibytes} MiB at cdc-v1 allocated {median} bytes for the median file, {allocated} in all"));
        }
    }

    [TestMethod]
    public async Task ArchivingASparseFile_AtTheCdcDefaults_AllocatesNoMaximumSegmentForEachRun()
    {
        var (warmContent, warmHoles) = SparseFile(seed: 1);
        var (content, holes) = SparseFile(seed: 2);

        using var keys = CreateKeys();
        var archiver = new FileArchiver(
            CdcDefaultPolicy, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
            new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

        var session = archiver.OpenSession();
        await using (session)
        {
            await using (var warm = new MemoryStream(warmContent, writable: false))
            {
                await session.ArchiveSparseFileAsync(warm, warmHoles, warmContent.Length, CancellationToken.None);
            }

            await using var stream = new MemoryStream(content, writable: false);
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var archived = await session.ArchiveSparseFileAsync(stream, holes, content.Length, CancellationToken.None);
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

            Assert.HasCount(Runs, archived.Holes);

            // A sparse file is one file, however many runs it has.
            Assert.IsLessThan(
                BytesPerFileOrRun,
                (double)allocated,
                string.Create(CultureInfo.InvariantCulture,
                    $"archiving a sparse file of {Runs} runs at cdc-v1 allocated {allocated} bytes, more than a file may"));

            var perRun = allocated / (double)Runs;
            Assert.IsLessThan(
                BytesPerFileOrRun,
                perRun,
                string.Create(CultureInfo.InvariantCulture,
                    $"archiving a sparse file of {Runs} runs at cdc-v1 allocated {allocated} bytes, {perRun:f0} for each run"));
        }
    }
}
