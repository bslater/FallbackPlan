using System.Text.RegularExpressions;
using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Recovery;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The standalone recovery tool's command line (architecture 08 §5;
/// FR-DRL-001; ADR-0060), driven against a repository built the ordinary
/// way: the passphrase alone opens it, lists its snapshots, and restores its
/// files — with no catalogue, no state directory, no kit and no Agent.
/// </summary>
/// <remarks>
/// This is the last line of defence, so its failure modes matter as much as
/// its success: a wrong passphrase, a folder that is not an archive and an
/// unknown snapshot must each produce a stated reason and a non-zero exit,
/// never a stack trace an operator has to interpret during a disaster.
/// </remarks>
[TestClass]
public sealed class RecoveryHostTests : IDisposable
{
    private readonly HostHarness _harness = new();

    private static Task<HostHarness.Invocation> RunAsync(params string[] args) =>
        HostHarness.RunAsync(RecoveryHost.RunAsync, args);

    private async Task PrepareAsync()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "recovery drill");
        _harness.WriteSourceFile("nested/data.bin", new string('x', 4_000));
        await _harness.BackUpAsync();
    }

    private string[] Arguments(string command) =>
    [
        command,
        "--repo", _harness.RepositoryPath,
        "--passphrase-env", _harness.PassphraseVariable,
    ];

    [TestMethod]
    [DataRow("--help")]
    [DataRow("-h")]
    [DataRow("help")]
    public async Task RecoveryHost_EachHelpFlag_PrintsTheUsageAndSucceeds(string flag)
    {
        var result = await RunAsync(flag);

        Assert.AreEqual(0, result.ExitCode);
        Assert.Contains("--passphrase-env", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("--kit", result.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Open_ThePassphrase_ReportsTheRepositoryItOpens()
    {
        await PrepareAsync();

        var result = await RunAsync(Arguments("open"));

        Assert.AreEqual(0, result.ExitCode);
        Assert.Contains("repository", result.Output, StringComparison.Ordinal);
        Assert.Contains(
            "derivation     reproduced — this passphrase opens this archive, and every other archive this installation wrote",
            result.Output,
            StringComparison.Ordinal);
        Assert.IsTrue(
            Regex.IsMatch(result.Output, @"^blobs {10}\d+ readable\r?$", RegexOptions.Multiline),
            result.Output);
    }

    [TestMethod]
    public async Task Open_OfferedAKit_RefusesByNameRatherThanIgnoringIt()
    {
        // The kit is withdrawn (ADR-0060). A flag from that era is refused
        // with the remedy, not silently skipped: somebody following an old
        // note must learn the ceremony changed.
        await PrepareAsync();

        var result = await RunAsync([.. Arguments("open"), "--kit", Path.Combine(_harness.WorkPath, "kit.bin")]);

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("--kit", result.Error, StringComparison.Ordinal);
        Assert.Contains("passphrase", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task Snapshots_ThePassphraseAndItsStore_ListsWhatTheStoreHolds()
    {
        await PrepareAsync();

        var result = await RunAsync(Arguments("snapshots"));

        Assert.AreEqual(0, result.ExitCode);
        Assert.Contains("verified", result.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Snapshots_TwoSnapshots_AreListedNewestFirstWhateverTheirKeysSortLike()
    {
        // The listing is what a person reads under pressure and what the
        // operator drill's "restore the newest" reads by machine, so its
        // order is a contract: newest first. The store lists keys in ordinal
        // order, and a snapshot's key is its device id and snapshot id —
        // both random — so an order taken from the store is a coin toss
        // that happened to come up heads for as long as it was relied on.
        await PrepareAsync();
        await Task.Delay(1_100);
        _harness.WriteSourceFile("notes.txt", "recovery drill, revised");
        await _harness.BackUpAsync();

        AssertNewestFirst((await RunAsync(Arguments("snapshots"))).Output);

        // The same two manifests under each other's keys: the store now
        // lists them in the opposite order, and the tool must not.
        var files = Directory.GetFiles(Path.Combine(_harness.RepositoryPath, "snapshots"), "*", SearchOption.AllDirectories);
        Assert.HasCount(2, files);
        var (first, second) = (File.ReadAllBytes(files[0]), File.ReadAllBytes(files[1]));
        File.WriteAllBytes(files[0], second);
        File.WriteAllBytes(files[1], first);

        AssertNewestFirst((await RunAsync(Arguments("snapshots"))).Output);
    }

    private static void AssertNewestFirst(string listing)
    {
        var rows = listing.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.HasCount(2, rows, listing);
        var times = rows.Select(row => row.Split("  ", StringSplitOptions.RemoveEmptyEntries)[1]).ToList();
        Assert.IsTrue(
            string.CompareOrdinal(times[0], times[1]) > 0,
            $"the newest snapshot must be listed first: {listing}");
    }

    [TestMethod]
    public async Task Restore_ThePassphraseAlone_WritesTheFilesBack()
    {
        await PrepareAsync();

        var listing = await RunAsync(Arguments("snapshots"));
        var snapshot = listing.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        var destination = Path.Combine(_harness.WorkPath, "recovered");
        var result = await RunAsync([.. Arguments("restore"), "--snapshot", snapshot, "--output", destination]);

        Assert.IsTrue(result.ExitCode == 0, result.All);
        Assert.Contains($"restored 2 file(s), 0 failed, 0 skipped, to {destination}", result.Output, StringComparison.Ordinal);
        Assert.AreEqual("recovery drill", File.ReadAllText(Path.Combine(destination, "notes.txt")));
        Assert.AreEqual(new string('x', 4_000), File.ReadAllText(Path.Combine(destination, "nested", "data.bin")));
    }

    [TestMethod]
    public async Task Restore_ThePassphraseAlone_GivesTheFilesAndFoldersTheirCapturedMetadataBack()
    {
        // The tool writes back by the executor's rule (ADR-0150): a file's
        // once it has landed, a folder's once everything in it has.
        var fileModified = new DateTime(2021, 3, 4, 5, 6, 7, 890, DateTimeKind.Utc);
        var folderModified = new DateTime(2020, 9, 13, 12, 26, 40, DateTimeKind.Utc);
        await _harness.CreateRepositoryAsync();
        var file = _harness.WriteSourceFile("nested/notes.txt", "recovery drill");
        File.SetLastWriteTimeUtc(file, fileModified);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        }

        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(file)!, folderModified);
        await _harness.BackUpAsync();

        var listing = await RunAsync(Arguments("snapshots"));
        var snapshot = listing.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        var destination = Path.Combine(_harness.WorkPath, "recovered");
        var result = await RunAsync([.. Arguments("restore"), "--snapshot", snapshot, "--output", destination]);

        Assert.IsTrue(result.ExitCode == 0, result.All);
        var restored = Path.Combine(destination, "nested", "notes.txt");
        Assert.AreEqual(fileModified, File.GetLastWriteTimeUtc(restored));
        Assert.AreEqual(folderModified, Directory.GetLastWriteTimeUtc(Path.Combine(destination, "nested")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(restored));
        }
    }

    [TestMethod]
    public async Task Restore_AFolderAlreadyInTheOutput_KeepsItsOwn_AndTheToolSaysWhatWasNotApplied()
    {
        await PrepareAsync();

        var listing = await RunAsync(Arguments("snapshots"));
        var snapshot = listing.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        // A folder's modification time is captured on every platform, and a
        // folder already in the output keeps its own (ADR-0150).
        var destination = Path.Combine(_harness.WorkPath, "recovered");
        Directory.CreateDirectory(Path.Combine(destination, "nested"));
        var result = await RunAsync([.. Arguments("restore"), "--snapshot", snapshot, "--output", destination]);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains("metadata not applied: ", result.Error, StringComparison.Ordinal);
        Assert.Contains("modified_at to 1 item(s)", result.Error, StringComparison.Ordinal);
        Assert.Contains("  modified_at: nested", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("not applied", result.Output, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ failures

    [TestMethod]
    public async Task Open_PassphraseIsWrong_RefusesWithAStatedReason()
    {
        await PrepareAsync();

        const string variable = "FBP_RECOVERY_WRONG_PASSPHRASE";
        Environment.SetEnvironmentVariable(variable, "not the passphrase");
        try
        {
            var result = await RunAsync(
                "open", "--repo", _harness.RepositoryPath, "--passphrase-env", variable);

            Assert.AreEqual(1, result.ExitCode);
            Assert.Contains(
                "error: the passphrase does not reproduce this archive's keys — wrong passphrase, or an archive another installation wrote.",
                result.Error,
                StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", result.Error, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [TestMethod]
    [DataRow("trace")]
    [DataRow("verbose")]
    [DataRow("debug")]
    [DataRow("info")]
    [DataRow("information")]
    [DataRow("warn")]
    [DataRow("warning")]
    [DataRow("error")]
    [DataRow("critical")]
    [DataRow("fatal")]
    [DataRow("none")]
    [DataRow("off")]
    public async Task RecoveryHost_EachSpellingOfALevel_IsAccepted(string level)
    {
        // The recovery tool carries its own forty-line sink rather than the
        // shared composition (ADR-0043 §1), so its level vocabulary is a
        // second implementation of the same promise. A spelling the service
        // accepts and this tool rejects is a difference nobody would find
        // until the day it matters.
        await PrepareAsync();

        var result = await RunAsync([.. Arguments("open"), "--log-level", level]);

        Assert.AreEqual(0, result.ExitCode, result.Error);
    }

    [TestMethod]
    public async Task RecoveryHost_AnUnknownLevel_IsRefusedNamingTheOnesThatExist()
    {
        var result = await RunAsync("open", "--log-level", "chatty");

        // Refused before anything is opened, and refused with the list — a
        // tool used once every few years cannot assume the operator remembers
        // the vocabulary.
        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("chatty", result.Error, StringComparison.Ordinal);
        Assert.Contains("--log-level", result.Error, StringComparison.Ordinal);
        Assert.Contains("warning", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RecoveryHost_AtInformation_WritesItsProgressToStandardError()
    {
        await PrepareAsync();

        var result = await RunAsync([.. Arguments("open"), "--log-level", "information"]);

        Assert.AreEqual(0, result.ExitCode, result.Error);

        // Event ids, not prose: 3100 is the descriptor read and 3101 the
        // keys derived, and those are what an operator quotes back down a
        // phone. Each is matched as a word of its own: the repository id is
        // random hex, and may hold either number inside it.
        Assert.MatchesRegex(@"\b3100\b", result.Error);
        Assert.MatchesRegex(@"\b3101\b", result.Error);

        // Diagnostics never contaminate the answer. `open` prints a report
        // somebody may be reading or redirecting.
        Assert.DoesNotMatchRegex(@"\b3100\b", result.Output);
    }

    [TestMethod]
    public async Task RecoveryHost_AtTheDefaultLevel_KeepsInformationToItself()
    {
        await PrepareAsync();

        // Warning is the floor when nobody asks (ADR-0043 §6): the tool's own
        // report is its output, and a wall of Information on top of it during
        // a recovery is noise at the worst moment.
        var result = await RunAsync(Arguments("open"));

        Assert.AreEqual(0, result.ExitCode, result.Error);
        Assert.DoesNotMatchRegex(@"\b3100\b", result.Error);
    }

    [TestMethod]
    public async Task RecoveryHost_AtNone_SaysNothingEvenWhenSomethingIsWrong()
    {
        await PrepareAsync();
        var variable = "FBP_RECOVERY_WRONG_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, "not the passphrase at all");

        try
        {
            var result = await RunAsync(
                "open",
                "--repo", _harness.RepositoryPath,
                "--passphrase-env", variable,
                "--log-level", "none");

            // The refusal itself still reaches the operator — that is the
            // tool's answer, not its log. What `none` silences is 3102.
            Assert.AreEqual(1, result.ExitCode);
            Assert.DoesNotMatchRegex(@"\b3102\b", result.Error);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [TestMethod]
    public async Task RecoveryHost_AWrongPassphraseAtWarning_RecordsTheRefusal()
    {
        await PrepareAsync();
        var variable = "FBP_RECOVERY_WRONG_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, "not the passphrase at all");

        try
        {
            // 3102 is a Warning, so it clears the default floor without
            // anybody asking — which is the point of it being a Warning.
            var result = await RunAsync(
                "open",
                "--repo", _harness.RepositoryPath,
                "--passphrase-env", variable);

            Assert.AreEqual(1, result.ExitCode);
            Assert.Contains("3102", result.Error, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [TestMethod]
    public async Task RecoveryHost_PassphraseVariableIsUnset_RefusesNamingTheVariable()
    {
        await PrepareAsync();

        var result = await RunAsync(
            "open", "--repo", _harness.RepositoryPath,
            "--passphrase-env", "FBP_VARIABLE_THAT_IS_NOT_SET");

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("FBP_VARIABLE_THAT_IS_NOT_SET", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RecoveryHost_ARequiredOptionIsMissing_RefusesNamingIt()
    {
        var result = await RunAsync("open", "--repo", _harness.RepositoryPath);

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("--passphrase-env", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Open_AnArchiveRequiringAFeatureThisToolLacks_NamesTheFeatureAndTheRemedy()
    {
        // ADR-0014's rule at the one place a person reads it under pressure:
        // an archive from a newer build names the feature this tool does not
        // implement and says to update — never "does not read", which sends
        // them to check a disk that is fine.
        await PrepareAsync();
        var path = Path.Combine(_harness.RepositoryPath, "repository-format");
        Assert.IsInstanceOfType<FallbackPlan.Repository.Format.Descriptor.DescriptorParseResult.Ok>(
            FallbackPlan.Repository.Format.Descriptor.RepositoryDescriptorCodec.Parse(await File.ReadAllBytesAsync(path)),
            out var parsed);
        await File.WriteAllBytesAsync(
            path,
            FallbackPlan.Repository.Format.Descriptor.RepositoryDescriptorCodec.Serialize(parsed.Descriptor with
            {
                RequiredFeatures = [.. parsed.Descriptor.RequiredFeatures, (ushort)0x0042],
            }));

        var result = await RunAsync(Arguments("open"));

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("0x0042", result.Error, StringComparison.Ordinal);
        Assert.Contains("update", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("does not read", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Open_AFolderThatIsNotAnArchive_SaysSoRatherThanBlamingThePassphrase()
    {
        // The two refusals a person can meet are different questions: "not
        // an archive" sends them to check the path, "wrong passphrase" to
        // retype. Collapsing them would leave somebody retyping a
        // passphrase that was right all along.
        var empty = Path.Combine(_harness.WorkPath, "not-an-archive");
        Directory.CreateDirectory(empty);

        var result = await RunAsync(
            "open", "--repo", empty, "--passphrase-env", _harness.PassphraseVariable);

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("archive", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wrong passphrase", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("   at ", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Restore_SnapshotIsUnknown_RefusesWithAMessage()
    {
        await PrepareAsync();

        var result = await RunAsync(
        [
            .. Arguments("restore"),
            "--snapshot", new string('f', 32),
            "--output", Path.Combine(_harness.WorkPath, "nothing"),
        ]);

        Assert.AreEqual(1, result.ExitCode);
        Assert.DoesNotContain("   at ", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RecoveryHost_VerbIsUnknown_RefusesWithNonZeroExit()
    {
        await PrepareAsync();

        var result = await RunAsync(Arguments("liberate"));

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("liberate", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Restore_ADirectShipSetAfterTheMachineIsGone_ComesBackFromTheDestinationAlone()
    {
        // The shape a set created today actually has (ADR-0046): content
        // ships straight to the destinations and the agent's state holds
        // metadata only. So deleting the state directory is not a stand-in
        // for losing the machine — for this set it IS the loss, and the
        // destination is the only complete copy left in the world.
        //
        // NFR-OPS-005 and FR-DRL-001 are about exactly that morning. The
        // earlier proof of them ran against a staging archive in the
        // archives root, which a direct-ship installation never writes, so
        // this is the first time the claim is held to the default shape.
        var passphrase = "The one long Passphrase 42 of this installation!";
        var password = "The-0wner-passw0rd";
        var passwordVariable = "FBP_RECOVERY_OWNER_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(_harness.PassphraseVariable, passphrase);
        Environment.SetEnvironmentVariable(passwordVariable, password);

        var vault = Path.Combine(_harness.WorkPath, "vault");
        Directory.CreateDirectory(vault);

        try
        {
            var setup = await HostHarness.RunAsync(
                AgentHost.RunAsync,
                "setup", "--archives", _harness.ArchivesRoot, "--state", _harness.StateDirectory,
                "--passphrase-env", _harness.PassphraseVariable, "--acknowledge-loss",
                "--user", "ben", "--password-env", passwordVariable);
            Assert.AreEqual(0, setup.ExitCode, setup.Error);

            _harness.WriteSourceFile("docs/notes.txt", "the words worth keeping");
            _harness.WriteSourceFile("docs/big.bin", new string('r', 300_000));
            WriteDirectShipConfiguration(vault);

            await using (var runtime = await StartAsync())
            {
                var set = runtime.Configuration.BackupSets.Single();
                var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
                    .WaitAsync(TestContext.CancellationTokenSource.Token);
                Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
            }

            var replica = Assert.ContainsSingle(Directory.GetDirectories(vault));

            // The machine is gone. Everything the installation knew — the
            // metadata store, the catalogue, the credential — goes with it.
            Directory.Delete(_harness.StateDirectory, recursive: true);
            Directory.Delete(_harness.SourceRoot, recursive: true);
            Assert.IsTrue(
                !Directory.Exists(_harness.ArchivesRoot)
                    || Directory.GetFiles(_harness.ArchivesRoot, "*", SearchOption.AllDirectories).Length == 0,
                "a direct-ship installation stages nothing, so the archives root cannot be a fallback");

            // The trailing separator is what a shell's tab-completion gives a
            // person typing this path, and it used to make every key resolve
            // "outside the store root" — found by the recovery drill.
            var listed = await RunAsync(
                "snapshots", "--repo", replica + Path.DirectorySeparatorChar,
                "--passphrase-env", _harness.PassphraseVariable);
            Assert.AreEqual(0, listed.ExitCode, listed.Error);
            Assert.DoesNotContain("SIGNATURE-FAILED", listed.Output, StringComparison.Ordinal);

            var snapshot = listed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Split(' ')[0];
            var output = Path.Combine(_harness.WorkPath, "recovered");
            var restored = await RunAsync(
                "restore", "--repo", replica,
                "--passphrase-env", _harness.PassphraseVariable,
                "--snapshot", snapshot, "--output", output);

            Assert.AreEqual(0, restored.ExitCode, restored.Error);
            Assert.Contains(", 0 failed,", restored.Output, StringComparison.Ordinal);

            var notes = Assert.ContainsSingle(
                Directory.GetFiles(output, "notes.txt", SearchOption.AllDirectories));
            Assert.AreEqual("the words worth keeping", await File.ReadAllTextAsync(notes));
            var big = Assert.ContainsSingle(
                Directory.GetFiles(output, "big.bin", SearchOption.AllDirectories));
            Assert.AreEqual(300_000, new FileInfo(big).Length);
        }
        finally
        {
            Environment.SetEnvironmentVariable(passwordVariable, null);
        }
    }

    /// <summary>One direct-ship set against one local vault, written straight to config.</summary>
    /// <param name="vault">Where the destination's replicas land.</param>
    private void WriteDirectShipConfiguration(string vault) =>
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32), Name = "vault",
                    Kind = DestinationKind.LocalPath, Path = vault,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

    private async Task<ServiceRuntime> StartAsync()
    {
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                // The fixture's paths share one real volume; the vault is
                // told apart by name, which is the compliant shape ADR-0051
                // describes.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            TestContext.CancellationTokenSource.Token);
    }

    /// <summary>MSTest's per-test context, for its cancellation token.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <inheritdoc />
    public void Dispose() => _harness.Dispose();
}
