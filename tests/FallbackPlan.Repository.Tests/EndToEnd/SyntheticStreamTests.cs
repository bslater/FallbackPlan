using System.Security.Cryptography;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The synthetic input the memory measurements archive. Content that
/// repeated would be measured as deduplication rather than processing: a
/// repeated segment is hashed, found, and never compressed, encrypted,
/// packed or uploaded, so a pipeline that leaked on any of those paths
/// would look bounded. Its bytes are its definition however they are asked
/// for, and a read of them is answered where it is asked, since the reader
/// awaits each one before it scans and a read handed to the thread pool would
/// measure the instrument as the pipeline's serial cost. This is the
/// instrument, and does not establish FR-ARCH-002 or NFR-PERF-007 itself.
/// </summary>
[TestClass]
public sealed class SyntheticStreamTests
{
    private const int Mebibyte = 1024 * 1024;

    [TestMethod]
    public void BeyondItsFirst256MiB_TheStreamDoesNotRepeatWhatItAlreadyGave()
    {
        using var stream = new SyntheticStream(257L * Mebibyte, seed: 42);
        var first = ReadMebibyte(stream);
        SkipMebibytes(stream, 255);
        var after = ReadMebibyte(stream);

        Assert.IsFalse(first.AsSpan().SequenceEqual(after), "the 257th mebibyte repeats the first");
    }

    [TestMethod]
    public void ItsFirst256MiB_AreTheBytesTheSmallerSuitesAlreadyArchive()
    {
        // Every suite that archives this stream takes less than 256 MiB of
        // it; their sizes and boundaries were measured on these bytes.
        using var stream = new SyntheticStream(256L * Mebibyte, seed: 42);
        var first = ReadMebibyte(stream);
        SkipMebibytes(stream, 254);
        var last = ReadMebibyte(stream);

        Assert.AreEqual("68363F11DBA58B158E9EA2EF283E59CCC6E1F6788D347BE36EA814E7E315F3E4", Convert.ToHexString(SHA256.HashData(first)));
        Assert.AreEqual("667AC64B672F614485303C59EE32D33D30103595690C77E825D31F623C1FEE6B", Convert.ToHexString(SHA256.HashData(last)));
    }

    [TestMethod]
    public async Task ItsBytes_AreItsDefinition_HoweverTheyAreAskedFor()
    {
        // Past every mebibyte's edge and a 256 MiB stretch's, to an end that
        // is not a mebibyte's, in reads of every size and alignment.
        const long Length = (257L * Mebibyte) + 13;
        var block = new byte[Mebibyte];
        new Random(42).NextBytes(block);
        using var stream = new SyntheticStream(Length, seed: 42);
        var random = new Random(5);
        var buffer = new byte[300_000];
        long position = 0;
        while (true)
        {
            var ask = random.Next(1, buffer.Length);
            var offset = random.Next(0, buffer.Length - ask + 1);
            var read = random.Next(3) switch
            {
                0 => stream.Read(buffer, offset, ask),
                1 => stream.Read(buffer.AsSpan(offset, ask)),
                _ => await stream.ReadAsync(buffer.AsMemory(offset, ask)),
            };
            if (read == 0)
            {
                break;
            }

            for (var index = 0; index < read; index++)
            {
                if (buffer[offset + index] != Definition(block, position + index))
                {
                    Assert.Fail($"byte {position + index} is not its definition's");
                }
            }

            position += read;
        }

        Assert.AreEqual(Length, position);
    }

    [TestMethod]
    public async Task AnAsynchronousRead_IsAnsweredWhereItIsAsked()
    {
        using var stream = new SyntheticStream(4L * Mebibyte, seed: 42);
        var buffer = new byte[Mebibyte];

        var asMemory = stream.ReadAsync(buffer.AsMemory()).AsTask();
        var memoryAnsweredInPlace = asMemory.IsCompletedSuccessfully;
        Assert.AreEqual(Mebibyte, await asMemory);

        var asArray = stream.ReadAsync(buffer, 0, buffer.Length);
        var arrayAnsweredInPlace = asArray.IsCompletedSuccessfully;
        Assert.AreEqual(Mebibyte, await asArray);

        Assert.IsTrue(memoryAnsweredInPlace, "a read into memory went to the thread pool");
        Assert.IsTrue(arrayAnsweredInPlace, "a read into an array went to the thread pool");
    }

    /// <summary>
    /// The stream's byte at <paramref name="absolute"/>, written out plainly:
    /// its block's byte, under a salt of the mebibyte it lies in and of the
    /// key of its 256 MiB stretch, the first stretch keyed by zero.
    /// </summary>
    private static byte Definition(byte[] block, long absolute)
    {
        var stretch = absolute >> 28;
        var key = 0UL;
        if (stretch != 0)
        {
            key = (ulong)stretch * 0x9E3779B97F4A7C15UL;
            key = (key ^ (key >> 30)) * 0xBF58476D1CE4E5B9UL;
            key = (key ^ (key >> 27)) * 0x94D049BB133111EBUL;
            key ^= key >> 31;
        }

        var salt = (byte)(((absolute >> 20) * 31) ^ (long)(key >> (int)((absolute & 7) << 3)));
        return (byte)(block[absolute % block.Length] ^ salt);
    }

    private static byte[] ReadMebibyte(Stream stream)
    {
        var buffer = new byte[Mebibyte];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static void SkipMebibytes(Stream stream, int count)
    {
        var buffer = new byte[Mebibyte];
        for (var index = 0; index < count; index++)
        {
            stream.ReadExactly(buffer);
        }
    }
}
