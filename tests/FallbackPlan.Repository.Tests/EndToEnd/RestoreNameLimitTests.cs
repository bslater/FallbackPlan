using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Restore;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The local target judges a name as the volume a restore writes to takes it
/// (FR-RST-003; ADR-0170 Amendment 13): a name the volume holds, the plan
/// passes, and a name the volume refuses as too long, the plan names, on
/// every platform. Linux's own volume holds a name to 255 bytes and Windows'
/// to 255 UTF-16 units; the names tried lie on either side of each count, in
/// one-byte, three-byte and four-byte characters, and composed and
/// decomposed.
/// </summary>
/// <remarks>
/// Held to the volume the tests write on, as the longest path is held to the
/// platform (ADR-0170 Amendment 10), so a figure stated for a platform is
/// one its own volume keeps.
/// </remarks>
[TestClass]
public sealed class RestoreNameLimitTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-name-limit", Guid.NewGuid().ToString("n"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A straggling handle on a temp directory is not a test failure.
        }
    }

    [TestMethod]
    public void TheLocalTarget_JudgesEachNameAsTheVolumeItWritesToTakesIt()
    {
        var target = RestoreTargetProfile.ForLocalPlatform().AsWrittenTo([_root]);
        var said = new List<string>();
        var wrong = 0;
        foreach (var (shape, name) in Names())
        {
            var held = Holds(name);
            var passed = Passes(target, name);
            wrong += held == passed ? 0 : 1;
            said.Add(
                $"{shape}, {Encoding.UTF8.GetByteCount(name)} bytes, {name.Length} units, {name.EnumerateRunes().Count()} characters: "
                + $"the volume {(held ? "holds it" : "refuses it")}, the plan {(passed ? "passes it" : "names it")}");
        }

        Assert.AreEqual(0, wrong, string.Join(Environment.NewLine, said));
    }

    private static IEnumerable<(string Shape, string Name)> Names()
    {
        foreach (var count in new[] { 255, 256 })
        {
            yield return ("one-byte", new string('n', count));
        }

        foreach (var count in new[] { 85, 86, 255, 256 })
        {
            yield return ("three-byte", new string('語', count));
        }

        foreach (var count in new[] { 63, 64, 127, 128, 255, 256 })
        {
            yield return ("four-byte", string.Concat(Enumerable.Repeat("\U0001F600", count)));
        }

        foreach (var count in new[] { 127, 128, 255, 256 })
        {
            yield return ("composed", new string('é', count));
        }

        foreach (var count in new[] { 85, 86, 127, 128 })
        {
            yield return ("decomposed", string.Concat(Enumerable.Repeat("é", count)));
        }
    }

    private bool Holds(string name)
    {
        var path = Path.Combine(_root, name);
        try
        {
            File.WriteAllBytes(path, [1]);
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>What the plan judges of a name's length, in the order it judges it.</summary>
    private static bool Passes(RestoreTargetProfile target, string name) =>
        (!target.WindowsNamingRules || RestorePaths.IsWindowsName(name, out _))
        && (target.MaxNameBytes is not { } bytes || Encoding.UTF8.GetByteCount(name) <= bytes)
        && (target.MaxNameUnits is not { } units || name.Length <= units);
}
