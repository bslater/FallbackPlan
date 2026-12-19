using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The command line's last refusals, read whole (NFR-UX-002, ADR-0031
/// Amendment 91): a kept plan asked for another run names that run — what of
/// the snapshot it restores, where to, and how — in clauses of its own, and a
/// destination credential refused before anything is sent names the secret by
/// what it is, in a sentence written for that secret.
/// </summary>
/// <remarks>
/// Each credential refusal comes before the service is asked anything, so it
/// is read without one; a variable that holds nothing is one no process sets.
/// </remarks>
[TestClass]
public sealed class KeptPlanAndCredentialSentencesTests : IDisposable
{
    private readonly CliHarness _cli = new();

    [TestMethod]
    public async Task APlanKeptForAllOfIt_AskedForOnePath_NamesTheRunItWasKeptFor()
    {
        var snapshot = await BackUpAsync();
        var approved = Path.Combine(_cli.WorkPath, "approved");
        var file = Path.Combine(_cli.WorkPath, "plan.json");
        Assert.AreEqual(0, (await _cli.RunAsync("restore", snapshot, "--output", approved, "--export", file)).ExitCode);

        var run = await _cli.RunAsync(
            "restore", snapshot, "nested", "--output", Path.Combine(_cli.WorkPath, "elsewhere"), "--as-planned", file);

        Assert.AreEqual(
            $"'{file}' keeps the plan of another run: snapshot {KeptSnapshot(file)}, all of it, to {approved}. "
            + "Restore that run as planned, or plan this one again.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task APlanKeptForOnePath_NamesThePath()
    {
        var snapshot = await BackUpAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");
        var file = await KeepAsync(new PlanRestoreCommand(
            snapshot, null, Paths: ["nested"], OutputDirectory: destination, Target: "folder"));

        var run = await _cli.RunAsync("restore", snapshot, "one.txt", "--output", destination, "--as-planned", file);

        Assert.AreEqual(
            $"'{file}' keeps the plan of another run: snapshot {snapshot}, path nested, to {destination}. "
            + "Restore that run as planned, or plan this one again.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task APlanKeptForSeveralPaths_WithAPolicyAndInPlace_NamesThemAll()
    {
        var snapshot = await BackUpAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");
        var file = await KeepAsync(new PlanRestoreCommand(
            snapshot, null, Paths: ["one.txt", "nested"], OutputDirectory: destination, Target: "folder",
            Existing: "overwrite", InPlace: true));

        var run = await _cli.RunAsync(
            "restore", snapshot, "one.txt", "nested", "--output", destination, "--existing", "rename", "--in-place",
            "--as-planned", file);

        Assert.AreEqual(
            $"'{file}' keeps the plan of another run: snapshot {snapshot}, paths one.txt, nested, to {destination}, "
            + "--existing overwrite, in place. Restore that run as planned, or plan this one again.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task APlanKeptForTheOriginalLocation_NamesWhereItsFilesCameFrom()
    {
        var snapshot = await BackUpAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");
        var file = await KeepAsync(new PlanRestoreCommand(
            snapshot, null, Paths: ["one.txt"], OutputDirectory: string.Empty, Target: "original", InPlace: true));

        var run = await _cli.RunAsync(
            "restore", snapshot, "one.txt", "--output", destination, "--in-place", "--as-planned", file);

        Assert.AreEqual(
            $"'{file}' keeps the plan of another run: snapshot {snapshot}, path one.txt, to where its files came from, "
            + "in place. Restore that run as planned, or plan this one again.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task APlanKeptWithNoFolder_SaysItNamedNone()
    {
        var snapshot = await BackUpAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");
        var file = await KeepAsync(new PlanRestoreCommand(snapshot, null, Target: "folder"));

        var run = await _cli.RunAsync("restore", snapshot, "--output", destination, "--as-planned", file);

        Assert.AreEqual(
            $"'{file}' keeps the plan of another run: snapshot {snapshot}, all of it, to nowhere named. "
            + "Restore that run as planned, or plan this one again.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task AnAccessKeyIdBesideAnAccountKey_IsRefused_NamingTheAccountKey()
    {
        var run = await CredentialsAsync(
            "--access-key-id", "FBPKEYID0001", "--account-key-env", Unset());

        Assert.AreEqual(
            "--access-key-id goes with --secret-env only; an account key (--account-key-env) is stored without one.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task AnAccessKeyIdBesideASharedAccessSignature_IsRefused_NamingTheSignature()
    {
        var run = await CredentialsAsync(
            "--access-key-id", "FBPKEYID0001", "--sas-env", Unset());

        Assert.AreEqual(
            "--access-key-id goes with --secret-env only; a shared access signature (--sas-env) is stored without one.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task AVariableHoldingNoSecretAccessKey_IsRefused_SayingWhoIssuesOne()
    {
        var variable = Unset();

        var run = await CredentialsAsync(
            "--access-key-id", "FBPKEYID0001", "--secret-env", variable);

        Assert.AreEqual(
            $"the environment variable '{variable}' holds no secret access key; set it to the one the provider "
            + "issued for this key id.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task AVariableHoldingNoAccountKey_IsRefused_SayingWhoIssuesOne()
    {
        var variable = Unset();

        var run = await CredentialsAsync("--account-key-env", variable);

        Assert.AreEqual(
            $"the environment variable '{variable}' holds no account key; set it to the one the storage account issued.",
            RefusalOf(run));
    }

    [TestMethod]
    public async Task AVariableHoldingNoSharedAccessSignature_IsRefused_SayingWhoIssuesOne()
    {
        var variable = Unset();

        var run = await CredentialsAsync("--sas-env", variable);

        Assert.AreEqual(
            $"the environment variable '{variable}' holds no shared access signature; set it to the one the storage "
            + "account issued.",
            RefusalOf(run));
    }

    public void Dispose() => _cli.Dispose();

    /// <summary>The one refusal a run printed, without its prefix.</summary>
    private static string RefusalOf(CliHarness.Invocation run)
    {
        Assert.AreNotEqual(0, run.ExitCode, run.All);
        var line = Assert.ContainsSingle(
            run.Error.Split('\n').Where(line => line.StartsWith("error: ", StringComparison.Ordinal)));
        return line["error: ".Length..].TrimEnd('\r');
    }

    /// <summary>
    /// Stores a credential for destination 'vault', with only the command's
    /// own options: it reads no repository and asks no passphrase.
    /// </summary>
    private static Task<CliHarness.Invocation> CredentialsAsync(params string[] options) =>
        CliHarness.RunRawAsync(["destination-credentials", "vault", .. options]);

    /// <summary>A variable no process sets.</summary>
    private static string Unset() => "FBP_CLI_TEST_UNSET_" + Guid.NewGuid().ToString("N");

    /// <summary>The snapshot a plan the command line kept names.</summary>
    private static string KeptSnapshot(string file) =>
        RestorePlanFile.Read(File.ReadAllText(file)).Request.SnapshotId;

    /// <summary>A plan of the given run, kept as the console keeps one.</summary>
    private async Task<string> KeepAsync(PlanRestoreCommand request)
    {
        var file = Path.Combine(_cli.WorkPath, "console-plan.json");
        await File.WriteAllTextAsync(file, RestorePlanFile.Serialize(
            request, new RestorePlanResult(1, 5, []), DateTimeOffset.UtcNow));
        return file;
    }

    private async Task<string> BackUpAsync()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");

        var backup = await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        Assert.AreEqual(0, backup.ExitCode, backup.All);

        var snapshots = await _cli.RunAsync("snapshots");
        Assert.AreEqual(0, snapshots.ExitCode, snapshots.All);

        // The identifier is the leading hex token of the listing line.
        var first = snapshots.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        Assert.IsNotNull(first);
        return first.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
    }
}
