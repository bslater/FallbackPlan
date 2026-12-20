using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The snapshot listing's tokens are resources: how far a capture's clock
/// stood from its peer's, and a capture time retention keeps a snapshot on
/// account of (NFR-UX-002, NFR-TIME-002, ADR-0031 Amendment 105).
/// </summary>
/// <remarks>
/// In English each reads as it did, which <c>SnapshotClockTokenTests</c> and
/// <c>SnapshotImplausibleTimeTokenTests</c> hold. The clock's words are the
/// domain's, since the standalone recovery tool prints the same token. Each
/// is read here in the pseudo culture as that culture's own, with its span or
/// its direction kept as it came.
/// </remarks>
[TestClass]
public sealed partial class SnapshotTokenWordsTests
{
    private static readonly Dictionary<string, Func<string>> Tokens = new(StringComparer.Ordinal)
    {
        ["a clock in step"] = () => CliApplication.DescribeClock(0)!,
        ["seconds behind"] = () => CliApplication.DescribeClock(2_000)!,
        ["minutes and seconds behind"] = () => CliApplication.DescribeClock(252_000)!,
        ["minutes ahead"] = () => CliApplication.DescribeClock(-240_000)!,
        ["hours behind, shouted"] = () => CliApplication.DescribeClock(10_800_000)!,
        ["hours and minutes behind, shouted"] = () => CliApplication.DescribeClock(7_500_000)!,
        ["days and hours ahead, shouted"] = () => CliApplication.DescribeClock(-93_600_000)!,
        ["days ahead, shouted"] = () => CliApplication.DescribeClock(-172_800_000)!,
        ["a capture dated behind"] = () => Implausible("behind"),
        ["a capture dated ahead"] = () => Implausible("ahead"),
        ["a direction never heard of"] = () => Implausible("sideways"),
    };

    /// <summary>The name of each token read here.</summary>
    public static IEnumerable<object[]> Names => Tokens.Keys.Select(name => new object[] { name });

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void InAnotherCulture_EachTokenIsThatCulturesOwn_ItsValueKept(string name)
    {
        var english = Tokens[name]();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = PseudoLocalisedReading.Culture;
        string said;
        try
        {
            said = Tokens[name]();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Assert.AreNotEqual(english, said, "a token the code writes itself");
        Assert.StartsWith("\u27e6", said, StringComparison.Ordinal);
        foreach (Match value in Value().Matches(english))
        {
            Assert.Contains(value.Value, said, StringComparison.Ordinal);
        }
    }

    private static string Implausible(string direction)
    {
        var line = CliApplication.DescribeSnapshot(
            new SnapshotDescriptor(new string('e', 32), new string('a', 32), 42UL, 1, 3, ImplausibleCaptureTime: direction));
        return line[(line.LastIndexOf("  ", StringComparison.Ordinal) + 2)..];
    }

    [GeneratedRegex(@"\d+|SIDEWAYS")]
    private static partial Regex Value();
}
