using System.Text.RegularExpressions;
using FallbackPlan.Domain;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// A catalogue rebuild says what it applied, each finding by its kind, and
/// where the catalogue is, in words of its own (NFR-UX-002, FR-MAN-012,
/// ADR-0031 Amendment 101).
/// </summary>
/// <remarks>
/// A finding's kind is said in the words FR-MAN-012 names the fault classes
/// in, so each fault is told apart in every culture; a kind this build has
/// never heard of is said by its number rather than guessed at. The
/// pseudo-localised run reads the rebuild's lines whole; these read each in
/// English.
/// </remarks>
[TestClass]
public sealed partial class RebuildReportWordsTests : IDisposable
{
    private readonly CliHarness _cli = new();

    [TestMethod]
    [DataRow(DamageKind.CatalogueCorruption, "catalogue corruption")]
    [DataRow(DamageKind.MissingIndexObject, "missing index object")]
    [DataRow(DamageKind.MissingBlob, "missing blob")]
    [DataRow(DamageKind.CorruptRecord, "corrupt record")]
    [DataRow(DamageKind.OrphanData, "orphan data")]
    [DataRow(DamageKind.SecurityFinding, "security finding")]
    public void EachKindOfDamage_IsSaidInWordsOfItsOwn(DamageKind kind, string words) =>
        Assert.AreEqual(words, CliApplication.DamageWords(kind));

    [TestMethod]
    public void AKindOfDamageThisBuildHasNeverHeardOf_IsSaidByItsNumber() =>
        Assert.AreEqual("9", CliApplication.DamageWords((DamageKind)9));

    [TestMethod]
    public async Task ARebuild_SaysWhatItApplied_AndWhereTheCatalogueIs()
    {
        await BackUpAsync();

        var rebuild = await _cli.RunAsync("rebuild-index");

        Assert.AreEqual(0, rebuild.ExitCode, rebuild.All);
        var lines = Lines(rebuild.Output);
        Assert.ContainsSingle(lines.Where(line => Applied().IsMatch(line)), rebuild.Output);
        var catalogue = Assert.ContainsSingle(lines.Where(line => line.StartsWith("catalogue: ", StringComparison.Ordinal)));
        Assert.IsTrue(File.Exists(catalogue["catalogue: ".Length..]), catalogue);
    }

    [TestMethod]
    public async Task AForensicRebuildMeetingMissingBlobs_SaysEachFindingByItsKind()
    {
        await BackUpAsync();
        Directory.Delete(Path.Combine(_cli.RepositoryPath, "blobs", "data"), recursive: true);

        var rebuild = await _cli.RunAsync("rebuild-index", "--forensic");

        Assert.AreEqual(2, rebuild.ExitCode, rebuild.All);
        var findings = Lines(rebuild.Output).Where(line => line.StartsWith("finding: ", StringComparison.Ordinal)).ToArray();
        Assert.IsNotEmpty(findings, rebuild.Output);
        Assert.IsTrue(
            findings.All(line => line.StartsWith("finding: missing blob: ", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, findings));
    }

    public void Dispose() => _cli.Dispose();

    private async Task BackUpAsync()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        Assert.AreEqual(0, (await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"))).ExitCode);
    }

    private static string[] Lines(string text) =>
        text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToArray();

    [GeneratedRegex(@"^rebuild: \d+ delta\(s\) \+ \d+ checkpoint\(s\) applied, \d+ location\(s\)$")]
    private static partial Regex Applied();
}
