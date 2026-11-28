using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

/// <summary>
/// The source-identity hints a tree snapshot owes, kept in its session's spool
/// until it publishes them (06 §11.5; ADR-0201 Amendment 5; NFR-PERF-001):
/// each key names the version claimed for it, read back in ascending order of
/// key, and a key claimed for two versions, a hardlink group's two names,
/// names none, however the claims fall across the batches the set writes.
/// </summary>
/// <remarks>Does not establish FR-MAN-006: nothing here is reused.</remarks>
[TestClass]
public sealed class SpooledHintSetTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "fbp-hints-tests", Guid.NewGuid().ToString("n"));

    public SpooledHintSetTests() => Directory.CreateDirectory(_directory);

    private string NewPath() => Path.Combine(_directory, $"{Guid.NewGuid():N}.hints");

    private static byte[] Key(int index)
    {
        var key = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(key.AsSpan(12), index);
        key[0] = (byte)(index % 7);
        return key;
    }

    private static ObjectId Version(int seed)
    {
        var bytes = new byte[ObjectId.Size];
        BitConverter.TryWriteBytes(bytes, seed);
        bytes[^1] = 0x5A;
        return ObjectId.FromBytes(bytes);
    }

    [TestMethod]
    public void EachKey_NamesItsVersion_InAscendingOrderOfKey()
    {
        using var hints = SpooledHintSet.Create(NewPath());

        // Three batches' worth and more, claimed out of order.
        const int Claims = 3_000;
        foreach (var index in Enumerable.Range(0, Claims).Reverse())
        {
            hints.Claim(Key(index), Version(index));
        }

        Assert.AreEqual(Claims, hints.Count);
        var read = hints.Ordered().ToList();
        Assert.HasCount(Claims, read);
        for (var index = 1; index < read.Count; index++)
        {
            Assert.IsLessThan(0, read[index - 1].SourceKey.AsSpan().SequenceCompareTo(read[index].SourceKey));
        }

        var byKey = read.ToDictionary(hint => Convert.ToHexString(hint.SourceKey), hint => hint.ObjectId);
        foreach (var index in new[] { 0, 1_023, 1_024, 2_999 })
        {
            Assert.AreEqual(Version(index), byKey[Convert.ToHexString(Key(index))], $"key {index}");
        }
    }

    [TestMethod]
    public void AKeyClaimedForTwoVersions_NamesNone_InABatchOrAcrossThem()
    {
        using var hints = SpooledHintSet.Create(NewPath());

        // Claimed again for the same version: it stands.
        hints.Claim(Key(1), Version(1));
        hints.Claim(Key(1), Version(1));

        // Claimed for another version within the batch: it names none, and a
        // third claim for the first does not bring it back.
        hints.Claim(Key(2), Version(2));
        hints.Claim(Key(2), Version(20));
        hints.Claim(Key(2), Version(2));

        // Claimed for another only after the first claim has been written.
        hints.Claim(Key(3), Version(3));
        foreach (var index in Enumerable.Range(1_000, 1_100))
        {
            hints.Claim(Key(index), Version(index));
        }

        hints.Claim(Key(3), Version(30));

        var named = hints.Ordered().ToDictionary(hint => Convert.ToHexString(hint.SourceKey), hint => hint.ObjectId);
        Assert.AreEqual(Version(1), named[Convert.ToHexString(Key(1))]);
        Assert.IsFalse(named.ContainsKey(Convert.ToHexString(Key(2))), "a hardlink group's two names answer nothing");
        Assert.IsFalse(named.ContainsKey(Convert.ToHexString(Key(3))), "nor when the second name comes a batch later");
        Assert.AreEqual(1 + 1_100, hints.Count);
    }

    [TestMethod]
    public void OnceItIsDisposed_ItsFileIsGone()
    {
        var path = NewPath();
        var hints = SpooledHintSet.Create(path);
        hints.Claim(Key(1), Version(1));
        Assert.AreEqual(1, hints.Count);
        Assert.IsTrue(File.Exists(path));

        hints.Dispose();

        Assert.IsFalse(File.Exists(path));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
