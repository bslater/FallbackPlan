using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

/// <summary>
/// What a forensic walk holds of the blobs it frames is bounded, and keeps
/// those it used most recently (NFR-PERF-001, NFR-PERF-012; ADR-0214). A
/// framing is a few keys and a decompressor's context, so the bound is what
/// keeps a walk over a repository of many blobs to a configured limit, and
/// keeping the most recently used is what frames a folder's blobs once.
/// </summary>
[TestClass]
public sealed class HeldFramingsTests
{
    [TestMethod]
    public void ABlobHeld_IsNotFramedAgain()
    {
        using var held = new HeldFramings<Framing>(2);
        List<long> framed = [];

        var first = held.Take(7, blob => Frame(blob, framed));
        var again = held.Take(7, blob => Frame(blob, framed));

        Assert.AreSame(first, again);
        SequenceAssert.AreEqual([7L], framed);
        Assert.AreEqual(1L, held.Opened);
    }

    [TestMethod]
    public void OneMoreThanTheBound_LetsGoOfTheLeastRecentlyUsed_AndDisposesIt()
    {
        using var held = new HeldFramings<Framing>(2);
        List<long> framed = [];

        var one = held.Take(1, blob => Frame(blob, framed));
        var two = held.Take(2, blob => Frame(blob, framed));
        held.Take(1, blob => Frame(blob, framed));
        var three = held.Take(3, blob => Frame(blob, framed));

        // The first was used since the second, so the second goes.
        Assert.IsTrue(two.Disposed);
        Assert.IsFalse(one.Disposed);
        Assert.IsFalse(three.Disposed);
        Assert.AreEqual(2, held.Count);
        Assert.AreSame(one, held.Take(1, blob => Frame(blob, framed)));
        SequenceAssert.AreEqual([1L, 2L, 3L], framed);

        // And taking the second again frames it again, letting go of the third.
        held.Take(2, blob => Frame(blob, framed));
        Assert.IsTrue(three.Disposed);
        Assert.IsFalse(one.Disposed);
        Assert.AreEqual(4L, held.Opened);
    }

    [TestMethod]
    public void ManyBlobs_AreHeldNoMoreThanTheBound()
    {
        using var held = new HeldFramings<Framing>(3);
        List<long> framed = [];

        var taken = Enumerable.Range(0, 10).Select(blob => held.Take(blob, number => Frame(number, framed))).ToList();

        Assert.AreEqual(3, held.Count);
        Assert.AreEqual(7, taken.Count(framing => framing.Disposed));
        Assert.IsTrue(taken.TakeLast(3).All(framing => !framing.Disposed));
    }

    [TestMethod]
    public void LettingGo_DisposesEachHeld_AndHoldsNone_TillOneIsTakenAgain()
    {
        using var held = new HeldFramings<Framing>(4);
        var taken = Enumerable.Range(0, 3).Select(blob => held.Take(blob, number => new Framing(number))).ToList();

        held.Clear();

        Assert.AreEqual(0, held.Count);
        Assert.IsTrue(taken.All(framing => framing.Disposed));
        var again = held.Take(0, number => new Framing(number));
        Assert.AreNotSame(taken[0], again);
        Assert.AreEqual(4L, held.Opened);
    }

    [TestMethod]
    public void Disposing_LetsGoOfEachHeld()
    {
        var held = new HeldFramings<Framing>(2);
        var taken = held.Take(5, number => new Framing(number));

        held.Dispose();

        Assert.IsTrue(taken.Disposed);
        Assert.AreEqual(0, held.Count);
    }

    [TestMethod]
    public void HoldingNoFraming_IsRefused() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new HeldFramings<Framing>(0));

    private static Framing Frame(long blob, List<long> framed)
    {
        framed.Add(blob);
        return new Framing(blob);
    }

    /// <summary>A framing that says whether it was let go of.</summary>
    private sealed class Framing(long blob) : IDisposable
    {
        public long Blob { get; } = blob;

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}
