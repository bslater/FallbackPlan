using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The notes the command line writes about where a verb ran and about a
/// session, and what it says when there is nothing to list, read whole
/// (NFR-UX-002, ADR-0031 Amendment 81): an engineering verb holding the
/// writer role itself, one file version verified in this process, a sign-out
/// the service could not hear, and no snapshot known to the catalogue.
/// </summary>
[TestClass]
public sealed class CommandLineNotesSentencesTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    public async Task AnEngineeringVerb_SaysItHoldsTheWriterRoleItself()
    {
        await _cli.InitAsync();
        var source = _cli.WriteFile("notes.txt", "kept");

        var archive = await _cli.RunAsync("archive", source);

        Assert.AreEqual(0, archive.ExitCode, archive.All);
        CollectionAssert.Contains(
            Lines(archive.Error),
            $"mode: direct — 'archive' has no service equivalent, so this command holds the writer role for '{_cli.StatePath}' itself.",
            archive.All);
    }

    [TestMethod]
    public async Task OneFileVersionVerified_SaysItHasNoServiceEquivalent()
    {
        await _cli.InitAsync();
        var archive = await _cli.RunAsync("archive", _cli.WriteFile("notes.txt", "kept"));
        var version = Assert.ContainsSingle(Lines(archive.Output).Where(line => line.StartsWith("file version", StringComparison.Ordinal)))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1];

        var verify = await _cli.RunAsync("verify", "--file", version);

        Assert.AreEqual(0, verify.ExitCode, verify.All);
        CollectionAssert.Contains(Lines(verify.Error), "mode: direct — verifying one file version has no service equivalent.", verify.All);
    }

    [TestMethod]
    public async Task ASignOutTheServiceCouldNotHear_SaysSo_AndWhoSignedOut()
    {
        Directory.CreateDirectory(_cli.StatePath);
        new SessionCache(_cli.StatePath).Save(new SessionResult(new string('a', 64), "ben", "Owner", 0, 0));

        var result = await CliHarness.RunRawAsync("logout", "--state", _cli.StatePath);

        Assert.AreEqual(0, result.ExitCode, result.All);
        CollectionAssert.Contains(
            Lines(result.Error),
            "note: the service could not be reached, so nothing was revoked there. The session is forgotten here, and no session survives a service restart.",
            result.All);
        CollectionAssert.Contains(Lines(result.Output), "signed out ben", result.All);
    }

    [TestMethod]
    public async Task ACatalogueKnowingNoSnapshot_SaysHowToLearnThem()
    {
        await _cli.InitAsync();

        var snapshots = await _cli.RunAsync("snapshots");

        Assert.AreEqual(0, snapshots.ExitCode, snapshots.All);
        CollectionAssert.Contains(
            Lines(snapshots.Output),
            "no snapshots known to the catalogue — run `rebuild-index` to learn them from the store.",
            snapshots.All);
    }

    private static string[] Lines(string text) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
