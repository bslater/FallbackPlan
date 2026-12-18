using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The configuration surface (ADR-0037): set and destination CRUD, the folder
/// browser, and draft validation — every refusal asserted on the reason and
/// the file left byte-identical, because the page branches on reasons and the
/// scheduler reads the file.
/// Establishes FR-DEST-007, FR-DEST-011 and FR-DEST-012 alongside FR-SVC-015,
/// FR-SVC-020, a destination's half of FR-SVC-021, and the service's half of
/// FR-GC-014: an edit that cannot see the deleted-file duration keeps it. A
/// set's full walk (FR-SNP-012) is edited here too: kept where an edit is
/// silent, cleared back to daily where it speaks empty, refused where it does
/// not read, and named as a draft's defect in the save's words before it is
/// saved (ADR-0189 Amendment 4). So is a set's choice to leave its online-only files to their
/// cloud provider (FR-SNP-015): kept where an edit is silent, listed, and
/// let go of where an edit says false. So is a set's setting to capture
/// through a volume snapshot (FR-SNP-018, ADR-0072 Amendment 7): kept where
/// an edit is silent, listed, set by true or false, and off for a new set
/// that says nothing of it. And a destination's share of a new
/// backup's blobs one pass proves (FR-VER-002): kept where an edit is silent,
/// listed, removed by zero and refused below it; its rotating sample a
/// pass (FR-VER-002, ADR-0035 Amendment 4), the same way; and how long it may
/// be away before it is warned of (FR-DEST-022, ADR-0233 Amendment 7), the
/// same way again.
/// </summary>
[TestClass]
public sealed class ConfigurationCommandTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    private string ConfigurationPath => Path.Combine(_harness.StateDirectory, "config.json");

    [TestMethod]
    public async Task UpsertBackupSet_CarryingRetentionAndOverrides_WritesBoth()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var result = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 4h", [], [], ["vault"],
                new RetentionPolicyDescriptor(KeepDaily: 14, MinGenerations: 3),
                new Dictionary<string, RetentionPolicyDescriptor>
                {
                    ["vault"] = new(KeepDaily: 7),
                })),
            _timeout.Token);

        Assert.IsInstanceOfType<AcknowledgedResult>(result);

        var reloaded = ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!;
        Assert.AreEqual(14, reloaded.Retention?.KeepDaily);
        Assert.AreEqual(3, reloaded.Retention?.MinGenerations);
        Assert.AreEqual(7, reloaded.Destinations.Single().Retention?.KeepDaily);

        // And the round trip carries both back out over the contract.
        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token), out var listed);
        var descriptor = Assert.ContainsSingle(listed.Sets);
        Assert.AreEqual(14, descriptor.Retention?.KeepDaily);
        Assert.AreEqual(7, descriptor.DestinationRetention?["vault"].KeepDaily);
    }

    [TestMethod]
    public async Task UpsertBackupSet_SpeakingAnEmptyPolicy_ClearsWhereSilencePreserves()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        // Seed a policy through the command surface itself.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 4h", [], [], ["vault"],
                new RetentionPolicyDescriptor(KeepDaily: 14))),
            _timeout.Token));

        // Silence preserves: a 1.6-shaped upsert names no retention at all.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"])),
            _timeout.Token));
        Assert.AreEqual(14, ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.Retention?.KeepDaily);

        // Speaking an empty policy clears it.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"],
                new RetentionPolicyDescriptor())),
            _timeout.Token));
        Assert.IsNull(ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.Retention);
    }

    [TestMethod]
    public async Task UpsertBackupSet_TheDeletedFileDuration_SurvivesAnOlderClientsEdit_AndZeroClearsIt()
    {
        // FR-GC-014, contract 1.62: a client before 1.62 cannot see the
        // duration, so a policy it sends back has none. That is "keep what
        // stands", at the set and in a destination's override alike; zero is
        // how a client that can see it says "none".
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 4h", [], [], ["vault"],
                new RetentionPolicyDescriptor(KeepDaily: 14, KeepDeletedDays: 90),
                new Dictionary<string, RetentionPolicyDescriptor> { ["vault"] = new(KeepMonthly: 4, KeepDeletedDays: 30) })),
            _timeout.Token));

        var seeded = ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!;
        Assert.AreEqual(90, seeded.Retention?.KeepDeletedDays);
        Assert.AreEqual(30, seeded.Destinations.Single().Retention?.KeepDeletedDays);

        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token), out var listed);
        var descriptor = Assert.ContainsSingle(listed.Sets);
        Assert.AreEqual(90, descriptor.Retention?.KeepDeletedDays);
        Assert.AreEqual(30, descriptor.DestinationRetention?["vault"].KeepDeletedDays);

        // An older client edits both policies' other rules.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 4h", [], [], ["vault"],
                new RetentionPolicyDescriptor(KeepDaily: 7),
                new Dictionary<string, RetentionPolicyDescriptor> { ["vault"] = new(KeepMonthly: 6) })),
            _timeout.Token));

        var edited = ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!;
        Assert.AreEqual(new RetentionConfiguration { KeepDaily = 7, KeepDeletedDays = 90 }, edited.Retention);
        Assert.AreEqual(
            new RetentionConfiguration { KeepMonthly = 6, KeepDeletedDays = 30 }, edited.Destinations.Single().Retention);

        // A 1.62 client clears both, and the other rules stand.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 4h", [], [], ["vault"],
                new RetentionPolicyDescriptor(KeepDaily: 7, KeepDeletedDays: 0),
                new Dictionary<string, RetentionPolicyDescriptor> { ["vault"] = new(KeepMonthly: 6, KeepDeletedDays: 0) })),
            _timeout.Token));

        var cleared = ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!;
        Assert.AreEqual(new RetentionConfiguration { KeepDaily = 7 }, cleared.Retention);
        Assert.AreEqual(new RetentionConfiguration { KeepMonthly = 6 }, cleared.Destinations.Single().Retention);
    }

    [TestMethod]
    public async Task UpsertBackupSet_WithAnUnparseableSchedule_IsRefusedNamingTheDefect()
    {
        // Unvalidated, this saves cleanly and fails permanently at the next
        // pass — at two in the morning, once per pass, forever (ADR-0037 §2).
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var before = await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "hourly", [], [], ["vault"])),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("hourly", error.Message, StringComparison.Ordinal);
        Assert.AreEqual(before, await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertBackupSet_EditingTheFirstOfTwoSets_KeepsItsPosition()
    {
        // The first set is what RunBackupCommand(null) runs and status renders
        // declaration order — an edit must not reshuffle either (ADR-0037 §5).
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        // A new set answers with its queued first backup (ADR-0047); the
        // existing set's schedule edit stays a plain acknowledgement.
        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "second", _harness.SourceRoot, null, [], [], ["vault"])),
            _timeout.Token));

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 8h", [], [], ["vault"])),
            _timeout.Token));

        var names = ClientConfiguration.Load(ConfigurationPath).BackupSets.Select(set => set.Name).ToList();
        SequenceAssert.AreEqual(["docs", "second"], names);
    }

    [TestMethod]
    public async Task DeleteBackupSet_RemovesTheEntry_AndNamesItsMetadataStoreAndDestinations()
    {
        // The what-remains reply must describe what actually remains: a set
        // has no staging archive — its local remainder is the metadata store
        // at <state>/sets/<id> (ADR-0046), and the rest is at its
        // destinations. Pointing the operator at a staging path that never
        // existed invites deleting the wrong directory by hand.
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var result = await handler.ExecuteAsync(new DeleteBackupSetCommand("docs"), _timeout.Token);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(result, out var change);
        Assert.IsNull(ClientConfiguration.Load(ConfigurationPath).FindSet("docs"));

        // ADR-0037 §4: a config edit, never an erasure — and it says so.
        Assert.IsTrue(change.Lines.Any(line => line.Contains("no data was deleted", StringComparison.Ordinal)));
        Assert.IsTrue(change.Lines.Any(line => line.Contains("'vault'", StringComparison.Ordinal)));
        var metadata = Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId);
        Assert.IsTrue(
            change.Lines.Any(line => line.Contains(metadata, StringComparison.Ordinal)),
            $"the remainder line must name the metadata store: {string.Join(" | ", change.Lines)}");
        Assert.IsFalse(
            change.Lines.Any(line => line.Contains("staging archive", StringComparison.Ordinal)),
            "a set that ships direct has no staging archive to point at");
    }

    [TestMethod]
    public async Task DeleteBackupSet_NamingNoConfiguredSet_IsNotFound()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(new DeleteBackupSetCommand("nothere"), _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.NotFound, error.Reason);
        Assert.Contains("nothere", error.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Destinations_UpsertListAndDelete_RoundTrip()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var second = Path.Combine(_harness.WorkPath, "second-vault");
        Directory.CreateDirectory(second);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "second-vault", "local-path", second, null, null, "same-machine")),
            _timeout.Token));

        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var listed);
        Assert.HasCount(2, listed.Destinations);
        var added = listed.Destinations.Single(destination => destination.Name == "second-vault");
        Assert.AreEqual("local-path", added.Kind);
        Assert.AreEqual("same-machine", added.FailureDomain);
        Assert.IsNotNull(added.Id);
        Assert.IsNull(added.AddressDefect);

        // Unreferenced, so deletable — and the result reports what remains.
        var deleted = await handler.ExecuteAsync(new DeleteDestinationCommand("second-vault"), _timeout.Token);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(deleted, out var change);
        Assert.IsTrue(change.Lines.Any(line => line.Contains(second, StringComparison.Ordinal)));
        Assert.ContainsSingle(ClientConfiguration.Load(ConfigurationPath).Destinations);
    }

    [TestMethod]
    public async Task UpsertDestination_WithoutAPriority_PreservesTheStoredOne()
    {
        // Null on an upsert preserves (contract 1.17): a pre-1.17 client
        // edits nothing it cannot see, so re-saving a destination without
        // the priority field must not silently reset the transfer order.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, Priority: 7)),
            _timeout.Token));
        Assert.AreEqual(7, ClientConfiguration.Load(ConfigurationPath).Destinations.Single().Priority);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null)),
            _timeout.Token));
        Assert.AreEqual(
            7, ClientConfiguration.Load(ConfigurationPath).Destinations.Single().Priority,
            "an upsert that says nothing about priority must preserve the stored one");
    }

    /// <summary>
    /// What a destination's descriptor carries (ADR-0037), by the name each
    /// field is stored under. Everything else a destination persists has no
    /// wire field and lives in the configuration file alone.
    /// </summary>
    private static readonly string[] DestinationWireFields =
    [
        "id", "name", "kind", "path", "fingerprint", "endpoint",
        "failure_domain", "deep_verify_interval_days", "priority",
        "transfer_limit", "drill_interval_days", "new_backup_proof_share", "rotation_sample",
        "offline_warning_days",
        "bucket", "region", "prefix", "addressing",
        "account", "container",
    ];

    /// <summary>
    /// Every field a destination persists that no client can see, with a value
    /// the harness's local-path destination may hold: an edit through the
    /// service cannot speak for these, so it must leave them as the file says.
    /// </summary>
    private static readonly Dictionary<string, JsonNode> DestinationKeptFields = new(StringComparer.Ordinal)
    {
        ["verification"] = JsonValue.Create("required"),
    };

    [TestMethod]
    public async Task UpsertDestination_EditingIt_KeepsEverySettingNoClientCanSee()
    {
        // The console's destination form saves through upsert_destination
        // and carries only the descriptor. Adjusting the deep-verify
        // interval must not erase what only the file can hold. Before
        // contract 1.44 that included a peer's drill cadence (ADR-0054
        // Amendment 3) and a transfer limit (ADR-0074); both are on the wire
        // now, where null preserves them (the test after this one).
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var file = JsonNode.Parse(File.ReadAllText(ConfigurationPath))!;
        var stored = file["destinations"]![0]!.AsObject();
        foreach (var (name, value) in DestinationKeptFields)
        {
            stored[name] = value.DeepClone();
        }

        File.WriteAllText(ConfigurationPath, file.ToJsonString());

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, DeepVerifyIntervalDays: 14)),
            _timeout.Token));

        var saved = JsonNode.Parse(File.ReadAllText(ConfigurationPath))!["destinations"]![0]!.AsObject();
        Assert.AreEqual(14, saved["deep_verify_interval_days"]!.GetValue<int>(), "the edit itself must land");
        var lost = DestinationKeptFields
            .Where(pair => !JsonNode.DeepEquals(pair.Value, saved[pair.Key]))
            .Select(pair => $"{pair.Key} (held {pair.Value.ToJsonString()}, "
                + $"now {saved[pair.Key]?.ToJsonString() ?? "nothing"})")
            .ToList();
        Assert.IsEmpty(lost, $"an edit that cannot see a field must keep it; lost: {string.Join("; ", lost)}");
    }

    [TestMethod]
    public async Task UpsertDestination_WithoutTheSettings_PreservesTheStoredOnes()
    {
        // Null preserves (contract 1.44): a client older than the fields,
        // the console's form among them until it learned them, re-saves a
        // destination without them, and must not clear what the file says.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        WithTheStoredDestination(vault => vault with
        {
            TransferLimit = "2 MiB/s", DrillIntervalDays = 3, NewBackupProofShare = 32, RotationSample = 48,
            OfflineWarningDays = 3,
        });

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, DeepVerifyIntervalDays: 14)),
            _timeout.Token));

        var saved = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();
        Assert.AreEqual(14, saved.DeepVerifyIntervalDays, "the edit itself must land");
        Assert.AreEqual("2 MiB/s", saved.TransferLimit);
        Assert.AreEqual(3, saved.DrillIntervalDays);
        Assert.AreEqual(32, saved.NewBackupProofShare);
        Assert.AreEqual(48, saved.RotationSample);
        Assert.AreEqual(3, saved.OfflineWarningDays);
    }

    [TestMethod]
    public async Task UpsertDestination_CarryingALimitAndACadence_WritesAndListsBoth()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null,
                TransferLimit: "2 MiB/s", DrillIntervalDays: 7)),
            _timeout.Token));

        var saved = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();
        Assert.AreEqual("2 MiB/s", saved.TransferLimit);
        Assert.AreEqual(7, saved.DrillIntervalDays);

        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var listed);
        var listedVault = Assert.ContainsSingle(listed.Destinations);
        Assert.AreEqual("2 MiB/s", listedVault.TransferLimit);
        Assert.AreEqual(7, listedVault.DrillIntervalDays);
    }

    [TestMethod]
    public async Task UpsertDestination_AnEmptyLimitAndAZeroCadence_ClearBoth()
    {
        // The wire's spelling of "remove it": an empty limit is unlimited,
        // and a zero cadence returns a local path to the default and a peer
        // to never being drilled — what absence has always meant.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        WithTheStoredDestination(vault => vault with { TransferLimit = "2 MiB/s", DrillIntervalDays = 3 });

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null,
                TransferLimit: "", DrillIntervalDays: 0)),
            _timeout.Token));

        var saved = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();
        Assert.IsNull(saved.TransferLimit);
        Assert.IsNull(saved.DrillIntervalDays);
    }

    [TestMethod]
    public async Task UpsertDestination_CarryingAProofShare_WritesAndListsIt_AndZeroRemovesIt()
    {
        // The most of a new backup's blobs one pass proves there (contract
        // 1.94, ADR-0199 Amendment 13). Zero is the wire's spelling of
        // "remove it", as for the drill cadence: the service's default again.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, NewBackupProofShare: 32)),
            _timeout.Token));

        Assert.AreEqual(32, ClientConfiguration.Load(ConfigurationPath).Destinations.Single().NewBackupProofShare);
        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var listed);
        Assert.AreEqual(32, Assert.ContainsSingle(listed.Destinations).NewBackupProofShare);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, NewBackupProofShare: 0)),
            _timeout.Token));

        Assert.IsNull(ClientConfiguration.Load(ConfigurationPath).Destinations.Single().NewBackupProofShare);
        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var cleared);
        Assert.IsNull(Assert.ContainsSingle(cleared.Destinations).NewBackupProofShare);
    }

    [TestMethod]
    [DataRow("10 MB/s", null, null, "transfer_limit")]
    [DataRow("fast", null, null, "transfer_limit")]
    [DataRow(null, -1, null, "drill_interval_days")]
    [DataRow(null, null, -1, "new_backup_proof_share")]
    public async Task UpsertDestination_AnUnreadableSetting_IsRefusedNamingItAndTheDestination(
        string? limit, int? cadence, int? share, string field)
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();
        var before = await File.ReadAllBytesAsync(ConfigurationPath, _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new UpsertDestinationCommand(new DestinationDescriptor(
                    vault.Id, "vault", "local-path", vault.Path, null, null,
                    TransferLimit: limit, DrillIntervalDays: cadence, NewBackupProofShare: share)),
                _timeout.Token),
            out var error);

        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains("vault", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ConfigurationPath, error.Message, StringComparison.Ordinal);
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertDestination_CarryingARotationSample_WritesAndListsIt_AndZeroRemovesIt()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, RotationSample: 48)),
            _timeout.Token));

        Assert.AreEqual(48, ClientConfiguration.Load(ConfigurationPath).Destinations.Single().RotationSample);
        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var listed);
        Assert.AreEqual(48, Assert.ContainsSingle(listed.Destinations).RotationSample);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, RotationSample: 0)),
            _timeout.Token));

        Assert.IsNull(ClientConfiguration.Load(ConfigurationPath).Destinations.Single().RotationSample);
    }

    [TestMethod]
    public async Task UpsertDestination_CarryingAnOfflineWarningTime_WritesAndListsIt_AndZeroRemovesIt()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, OfflineWarningDays: 3)),
            _timeout.Token));

        Assert.AreEqual(3, ClientConfiguration.Load(ConfigurationPath).Destinations.Single().OfflineWarningDays);
        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var listed);
        Assert.AreEqual(3, Assert.ContainsSingle(listed.Destinations).OfflineWarningDays);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, OfflineWarningDays: 0)),
            _timeout.Token));

        Assert.IsNull(ClientConfiguration.Load(ConfigurationPath).Destinations.Single().OfflineWarningDays);
        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var cleared);
        Assert.IsNull(Assert.ContainsSingle(cleared.Destinations).OfflineWarningDays);
    }

    [TestMethod]
    public async Task UpsertDestination_ANegativeOfflineWarningTime_IsRefusedNamingTheWiresWayBackToTheDefault()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();
        var before = await File.ReadAllBytesAsync(ConfigurationPath, _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new UpsertDestinationCommand(new DestinationDescriptor(
                    vault.Id, "vault", "local-path", vault.Path, null, null, OfflineWarningDays: -1)),
                _timeout.Token),
            out var error);

        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("offline_warning_days", error.Message, StringComparison.Ordinal);
        Assert.Contains("vault", error.Message, StringComparison.Ordinal);
        Assert.Contains("or 0 to take the default again", error.Message, StringComparison.Ordinal);
        Assert.Contains("-1 is neither", error.Message, StringComparison.Ordinal);
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertDestination_ANegativeRotationSample_IsRefusedNamingTheWiresWayBackToTheDefault()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();
        var before = await File.ReadAllBytesAsync(ConfigurationPath, _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new UpsertDestinationCommand(new DestinationDescriptor(
                    vault.Id, "vault", "local-path", vault.Path, null, null, RotationSample: -1)),
                _timeout.Token),
            out var error);

        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("rotation_sample", error.Message, StringComparison.Ordinal);
        Assert.Contains("vault", error.Message, StringComparison.Ordinal);
        Assert.Contains("or 0 to take the default again", error.Message, StringComparison.Ordinal);
        Assert.Contains("-1 is neither", error.Message, StringComparison.Ordinal);
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertDestination_ANegativeProofShare_IsRefusedNamingTheWiresWayBackToTheDefault()
    {
        // The configuration file has no zero, but the wire does: a client
        // told only "positive" would not learn that zero returns the share
        // to the default.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var vault = ClientConfiguration.Load(ConfigurationPath).Destinations.Single();

        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new UpsertDestinationCommand(new DestinationDescriptor(
                    vault.Id, "vault", "local-path", vault.Path, null, null, NewBackupProofShare: -1)),
                _timeout.Token),
            out var error);

        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("or 0 to take the default again", error.Message, StringComparison.Ordinal);
        Assert.Contains("-1 is neither", error.Message, StringComparison.Ordinal);
    }

    private void WithTheStoredDestination(Func<DestinationConfiguration, DestinationConfiguration> edit)
    {
        var loaded = ClientConfiguration.Load(ConfigurationPath);
        (loaded with { Destinations = [.. loaded.Destinations.Select(edit)] }).Save(ConfigurationPath);
    }

    [TestMethod]
    public void DestinationConfiguration_EveryPersistedField_IsCarriedOnTheWireOrKeptByAnEdit()
    {
        // The test above holds the kept fields; this one makes the next field
        // a destination learns to persist choose which it is, instead of
        // being dropped by the first edit nobody thought to check.
        var persisted = typeof(DestinationConfiguration).GetProperties()
            .Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var accounted = DestinationWireFields.Concat(DestinationKeptFields.Keys).ToHashSet(StringComparer.Ordinal);

        var unaccounted = persisted.Except(accounted).Order(StringComparer.Ordinal).ToList();
        Assert.IsEmpty(
            unaccounted,
            $"persisted but neither on the wire nor kept by an edit: {string.Join(", ", unaccounted)}");
        var stale = accounted.Except(persisted).Order(StringComparer.Ordinal).ToList();
        Assert.IsEmpty(stale, $"listed but no longer persisted: {string.Join(", ", stale)}");
    }

    [TestMethod]
    public async Task DeleteDestination_StillReferenced_IsRefusedNamingTheSets()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var before = await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(new DeleteDestinationCommand("vault"), _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.Refused, error.Reason);
        Assert.Contains("'docs'", error.Message, StringComparison.Ordinal);
        Assert.AreEqual(before, await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertDestination_RenamingIt_FollowsThroughToReferencingSets()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var existing = ClientConfiguration.Load(ConfigurationPath).FindDestination("vault")!;

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                existing.Id, "renamed-vault", "local-path", existing.Path, null, null)),
            _timeout.Token));

        var reloaded = ClientConfiguration.Load(ConfigurationPath);
        Assert.IsNotNull(reloaded.FindDestination("renamed-vault"));
        Assert.AreEqual("renamed-vault", reloaded.FindSet("docs")!.Destinations.Single().Ref);
    }

    [TestMethod]
    public async Task UpsertDestination_WithAnUnknownKind_IsRefusedNamingTheVocabulary()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "tape", "tape-robot", "/mnt/tape", null, null)),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("local-path", error.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task BrowseFolders_WalksRootsAndChildren_DirectoriesOnly()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        _harness.WriteSourceFile("photos/summer/beach.jpg", "pixels");
        _harness.WriteSourceFile("docs/notes.txt", "words");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<FolderListingResult>(
            await handler.ExecuteAsync(new BrowseFoldersCommand(null), _timeout.Token), out var roots);
        Assert.IsNull(roots.Path);
        Assert.IsTrue(roots.Folders.Count > 0);

        Assert.IsInstanceOfType<FolderListingResult>(
            await handler.ExecuteAsync(new BrowseFoldersCommand(_harness.SourceRoot), _timeout.Token),
            out var listing);
        SequenceAssert.AreEqual(
            ["docs", "photos"],
            [.. listing.Folders.Select(folder => folder.Name)]);
        Assert.IsFalse(listing.Folders.Any(folder => folder.Name.Contains("notes", StringComparison.Ordinal)),
            "files must never appear — this is a folder picker, not a content browser");

        var refused = await handler.ExecuteAsync(
            new BrowseFoldersCommand(Path.Combine(_harness.SourceRoot, "absent")), _timeout.Token);
        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.NotFound, error.Reason);
    }

    [TestMethod]
    public async Task ValidateSetDraft_NamesRuleAndScheduleDefects_AndPreviewsAGoodSchedule()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(
                new ValidateSetDraftCommand("hourly", ["a**b"], ["/absolute"]), _timeout.Token),
            out var bad);
        Assert.HasCount(3, bad.Defects);
        Assert.IsTrue(bad.Defects.Any(defect => defect.Contains("a**b", StringComparison.Ordinal)));
        Assert.IsTrue(bad.Defects.Any(defect => defect.Contains("/absolute", StringComparison.Ordinal)));
        Assert.IsTrue(bad.Defects.Any(defect => defect.Contains("hourly", StringComparison.Ordinal)));
        Assert.IsEmpty(bad.NextRuns);

        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(
                new ValidateSetDraftCommand("every 4h", ["photos/**"], ["*.iso"]), _timeout.Token),
            out var good);
        Assert.IsEmpty(good.Defects);
        Assert.HasCount(3, good.NextRuns);

        // The overflow Schedule.TryParse lets escape must come back as a
        // defect, not a fault (ADR-0037).
        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(
                new ValidateSetDraftCommand("every 4294967295d", [], []), _timeout.Token),
            out var overflow);
        Assert.ContainsSingle(overflow.Defects);
    }

    [TestMethod]
    public async Task UpsertDestination_ARelativeLocalPath_IsStoredAbsolute()
    {
        // Stored verbatim, a relative path resolves against whatever working
        // directory the service happens to have — which is how a replica tree
        // appeared beside the logs in the 2026-08 report. The path is pinned
        // to an absolute one at the boundary, and the reply says where it
        // pinned, because the resolution is the part the operator did not type.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var result = await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "portable", "local-path", "portable-vault", null, null)),
            _timeout.Token);

        var stored = ClientConfiguration.Load(ConfigurationPath).FindDestination("portable")!;
        Assert.IsTrue(Path.IsPathRooted(stored.Path), $"'{stored.Path}' should have been made absolute");
        Assert.AreEqual(Path.GetFullPath("portable-vault"), stored.Path);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(result, out var change);
        Assert.IsTrue(change.Lines.Any(line => line.Contains(stored.Path!, StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task UpsertBackupSet_ARootContainingADeclaredDestination_IsRefusedNamingBoth()
    {
        // The circular capture (FR-DEST-011): a root over a destination backs
        // the backup up into itself, growing without bound. Refused at the
        // boundary, naming both paths, with the config file untouched.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var inside = Path.Combine(_harness.WorkPath, "vault2");
        Directory.CreateDirectory(inside);
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "vault2", "local-path", inside, null, null)),
            _timeout.Token));

        var before = await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token);

        var refused = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "work", _harness.WorkPath, "every 4h", [], [], ["vault"])),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("vault2", error.Message, StringComparison.Ordinal);
        Assert.Contains(_harness.WorkPath, error.Message, StringComparison.Ordinal);
        Assert.AreEqual(before, await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertBackupSet_ARootContainingAnExcludedDestination_IsAccepted()
    {
        // The carve-out the owner chose: a destination the set's own exclude
        // rules provably fence off is not captured, so the layout is allowed.
        // The judgement is the scanner's own rule evaluation, not a second
        // opinion.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var inside = Path.Combine(_harness.WorkPath, "vault2");
        Directory.CreateDirectory(inside);
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "vault2", "local-path", inside, null, null)),
            _timeout.Token));

        // A new set answers with its queued first backup (ADR-0047,
        // FR-SVC-015), so the acceptance here is the configuration-change
        // report.
        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "work", _harness.WorkPath, "every 4h", [], ["vault2"], ["vault"])),
            _timeout.Token));

        Assert.IsNotNull(ClientConfiguration.Load(ConfigurationPath).FindSet("work"));
    }

    [TestMethod]
    public async Task UpsertBackupSet_ARuleEditThatReincludesTheDestination_IsRefused()
    {
        // The carve-out's drift risk, closed at the moment it would open:
        // rules change independently of destinations, so the edit that stops
        // excluding the destination is the edit that gets refused.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var inside = Path.Combine(_harness.WorkPath, "vault2");
        Directory.CreateDirectory(inside);
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "vault2", "local-path", inside, null, null)),
            _timeout.Token));
        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "work", _harness.WorkPath, "every 4h", [], ["vault2"], ["vault"])),
            _timeout.Token));

        var refused = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "work", _harness.WorkPath, "every 4h", [], [], ["vault"])),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("vault2", error.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task UpsertDestination_APathInsideASetRoot_IsRefusedNamingTheSet()
    {
        // The same circle entered from the other door: declaring a
        // destination inside a set's captured sources.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var before = await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "external", "local-path", Path.Combine(_harness.SourceRoot, "external-drive"), null, null)),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("docs", error.Message, StringComparison.Ordinal);
        Assert.AreEqual(before, await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertDestination_AnExcludedPathInsideASetRoot_IsAccepted()
    {
        // The carve-out holds from this door too: the set already excludes
        // the folder, so the declaration is sound.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        // A rules change on the existing set is material, so the answer is
        // the configuration-change report rather than a bare acknowledgement.
        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 4h", [], ["external-drive"], ["vault"])),
            _timeout.Token));

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "external", "local-path", Path.Combine(_harness.SourceRoot, "external-drive"), null, null)),
            _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertBackupSet_ARootContainingTheStateDirectory_IsRefused()
    {
        // The service's own state directory inside a root is the same circle
        // wearing a different coat — only the agent knows where that is, so
        // only this boundary can refuse it.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var before = await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "everything", _harness.StateDirectory, "every 4h", [], [], ["vault"])),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("state directory", error.Message, StringComparison.Ordinal);
        Assert.AreEqual(before, await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertBackupSet_ARootContainingTheArchivesRoot_IsRefused()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "archives", _harness.ArchivesRoot, "every 4h", [], [], ["vault"])),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("archives", error.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ValidateSetDraft_ARootContainingADeclaredDestination_NamesTheDefect()
    {
        // The editor's live surface: a defect, not a warning, because the
        // save it previews would be refused (defects refuse, warnings advise).
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var inside = Path.Combine(_harness.WorkPath, "vault2");
        Directory.CreateDirectory(inside);
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "vault2", "local-path", inside, null, null)),
            _timeout.Token));

        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(
                new ValidateSetDraftCommand("every 4h", [], [], [_harness.WorkPath]), _timeout.Token),
            out var flagged);
        Assert.IsTrue(flagged.Defects.Any(defect => defect.Contains("vault2", StringComparison.Ordinal)));

        // And the same draft with the exclude in place is clean.
        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(
                new ValidateSetDraftCommand("every 4h", [], ["vault2"], [_harness.WorkPath]), _timeout.Token),
            out var clean);
        Assert.IsEmpty(clean.Defects);
    }

    [TestMethod]
    public async Task UpsertConfiguration_CarryingPriorities_RoundTripsAndPreservesOnSilence()
    {
        // Contract 1.17 (ADR-0047): priorities ride the descriptors; a
        // pre-1.17 upsert says nothing and must change nothing.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var vault = ClientConfiguration.Load(ConfigurationPath).FindDestination("vault")!;
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                vault.Id, "vault", "local-path", vault.Path, null, null, Priority: 7)),
            _timeout.Token));
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 1h", [], [], ["vault"], Priority: 5)),
            _timeout.Token));

        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token), out var destinations);
        Assert.AreEqual(7, Assert.ContainsSingle(destinations.Destinations).Priority);

        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token), out var sets);
        Assert.AreEqual(5, Assert.ContainsSingle(sets.Sets).Priority);

        // Silence preserves: an upsert that says nothing about priority.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"])),
            _timeout.Token));
        Assert.AreEqual(5, ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.Priority);
    }

    [TestMethod]
    public async Task ValidateSetDraft_AFullWalkThatDoesNotRead_IsADefectInTheSavesWords_AndOneThatReadsOrIsUnspokenIsNot()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(new ValidateSetDraftCommand("every 4h", [], [], FullWalk: "fortnightly"), _timeout.Token),
            out var bad);
        var defect = Assert.ContainsSingle(bad.Defects);
        Assert.StartsWith("The full walk ", defect, StringComparison.Ordinal);
        Assert.Contains("fortnightly", defect, StringComparison.Ordinal);
        Assert.HasCount(3, bad.NextRuns, "the schedule still previews: only the full walk is wrong");

        // The save's own words, so the draft says what the save would refuse with.
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new UpsertBackupSetCommand(new BackupSetDescriptor(
                    _harness.DocsSetId, "docs", _harness.SourceRoot, "every 1h", [], [], ["vault"], FullWalk: "fortnightly")),
                _timeout.Token),
            out var refused);
        Assert.AreEqual(defect, refused.Message);

        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(new ValidateSetDraftCommand("every 4h", [], [], FullWalk: "daily at 02:00"), _timeout.Token),
            out var good);
        Assert.IsEmpty(good.Defects);
        Assert.IsInstanceOfType<SetDraftValidationResult>(
            await handler.ExecuteAsync(new ValidateSetDraftCommand("every 4h", [], []), _timeout.Token),
            out var unspoken);
        Assert.IsEmpty(unspoken.Defects, "a draft that names no full walk, as a client before 1.100 sends, asks nothing of it");
    }

    [TestMethod]
    public async Task UpsertBackupSet_TheFullWalk_IsKeptWhereUnspoken_AndSpeakingEmptyGoesBackToDaily()
    {
        // Contract 1.82 (ADR-0189): a client before it cannot see the full
        // walk, so an edit that says nothing of it changes nothing.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 1h", [], [], ["vault"], FullWalk: " daily at 02:00 ")),
            _timeout.Token));
        Assert.AreEqual("daily at 02:00", ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.FullWalk);
        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token), out var sets);
        Assert.AreEqual("daily at 02:00", Assert.ContainsSingle(sets.Sets).FullWalk);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"])),
            _timeout.Token));
        Assert.AreEqual("daily at 02:00", ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.FullWalk);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"], FullWalk: "")),
            _timeout.Token));
        Assert.IsNull(ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.FullWalk, "empty is the default, a week");
    }

    [TestMethod]
    public async Task UpsertBackupSet_LeavingOnlineOnlyFiles_IsKeptWhereUnspoken_AndFalseFetchesThemAgain()
    {
        // Contract 1.89 (ADR-0195): a client before it cannot see the choice,
        // so an edit that says nothing of it changes nothing.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token), out var before);
        Assert.IsFalse(Assert.ContainsSingle(before.Sets).LeaveOnlineOnly, "a set fetches them unless it says otherwise");

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 1h", [], [], ["vault"], LeaveOnlineOnly: true)),
            _timeout.Token));
        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.LeaveOnlineOnly);
        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token), out var sets);
        Assert.IsTrue(Assert.ContainsSingle(sets.Sets).LeaveOnlineOnly);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"])),
            _timeout.Token));
        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.LeaveOnlineOnly);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 2h", [], [], ["vault"], LeaveOnlineOnly: false)),
            _timeout.Token));
        Assert.IsFalse(ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.LeaveOnlineOnly);
    }

    [TestMethod]
    public async Task UpsertBackupSet_CapturingThroughAVolumeSnapshot_IsKeptWhereUnspoken_AndTrueOrFalseSetsIt()
    {
        // Contract 1.113 (ADR-0072 Amendment 7): a client before it cannot
        // see the setting, so an edit that says nothing of it changes nothing.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsFalse(Assert.ContainsSingle(await ListSetsAsync(handler)).CaptureThroughVolumeSnapshot, "a set does not ask unless it says so");

        await SaveDocsAsync(handler, "every 1h", asks: true);
        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.CaptureThroughVolumeSnapshot);
        Assert.IsTrue(Assert.ContainsSingle(await ListSetsAsync(handler)).CaptureThroughVolumeSnapshot);

        await SaveDocsAsync(handler, "every 2h", asks: null);
        var kept = ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!;
        Assert.AreEqual("every 2h", kept.Schedule, "the edit landed");
        Assert.IsTrue(kept.CaptureThroughVolumeSnapshot, "and kept what the set had");

        await SaveDocsAsync(handler, "every 2h", asks: false);
        Assert.IsFalse(ClientConfiguration.Load(ConfigurationPath).FindSet("docs")!.CaptureThroughVolumeSnapshot);
        Assert.IsFalse(Assert.ContainsSingle(await ListSetsAsync(handler)).CaptureThroughVolumeSnapshot, "a listing says false, not nothing");
    }

    [TestMethod]
    public async Task UpsertBackupSet_ANewSetThatSaysNothingOfAVolumeSnapshot_DoesNotAsk()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var photos = Path.Combine(_harness.WorkPath, "photos-src");
        Directory.CreateDirectory(photos);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var photosSetId = new string('c', 32);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(photosSetId, "photos", photos, null, [], [], ["vault"])),
            _timeout.Token));

        Assert.IsFalse(ClientConfiguration.Load(ConfigurationPath).FindSet("photos")!.CaptureThroughVolumeSnapshot);

        // Its first backup was queued as it was saved; let it settle before
        // the runtime goes.
        while (!runtime.Jobs.Jobs.Any(job => job.BackupSetId == photosSetId
            && job.State is FallbackPlan.Domain.Jobs.JobState.Complete or FallbackPlan.Domain.Jobs.JobState.CompletedWithFailures))
        {
            await Task.Delay(50, _timeout.Token);
        }
    }

    private async Task<IReadOnlyList<BackupSetDescriptor>> ListSetsAsync(ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token), out var sets);
        return sets.Sets;
    }

    private async Task SaveDocsAsync(ServiceCommandHandler handler, string schedule, bool? asks) =>
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, schedule, [], [], ["vault"],
                CaptureThroughVolumeSnapshot: asks)),
            _timeout.Token));

    [TestMethod]
    public async Task UpsertBackupSet_AFullWalkThatDoesNotRead_IsRefusedNamingTheDefect()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        var before = await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var refused = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 1h", [], [], ["vault"], FullWalk: "fortnightly")),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(refused, out var error);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, error.Reason);
        Assert.Contains("full walk", error.Message, StringComparison.Ordinal);
        Assert.Contains("fortnightly", error.Message, StringComparison.Ordinal);
        Assert.AreEqual(before, await File.ReadAllTextAsync(ConfigurationPath, _timeout.Token));
    }

    [TestMethod]
    public async Task UpsertBackupSet_ANewSet_QueuesItsFirstCaptureAndFanOut()
    {
        // The owner's rule (ADR-0047): saving a new set IS asking for its
        // first backup — the destination populates without waiting for a
        // schedule or a person remembering to run one.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));
        var photos = Path.Combine(_harness.WorkPath, "photos-src");
        Directory.CreateDirectory(photos);
        await File.WriteAllTextAsync(Path.Combine(photos, "one.jpg"), "pixels", _timeout.Token);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var photosSetId = new string('c', 32);

        var result = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                photosSetId, "photos", photos, "every 4h", [], [], ["vault"])),
            _timeout.Token);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(result, out var change);
        Assert.Contains(
            $"First backup queued as job {Scheduler.LatestJobFor(runtime, photosSetId)}; its destinations receive the "
            + "archive when it completes.",
            change.Lines,
            "the reply must say the first backup was queued: " + string.Join(" | ", change.Lines));

        while (!runtime.Jobs.Jobs.Any(job =>
            job.BackupSetId == photosSetId && job.State == FallbackPlan.Domain.Jobs.JobState.Complete))
        {
            await Task.Delay(50, _timeout.Token);
        }

        while (runtime.DestinationSync.Find(photosSetId, "vault")?.LastSuccessAt is null)
        {
            await Task.Delay(50, _timeout.Token);
        }
    }

    [TestMethod]
    public async Task UpsertBackupSet_AnExistingSetGainingADestination_QueuesItsSync()
    {
        // Same rule from the other side: referencing a destination IS asking
        // it to hold the set — the seed starts now, flagged needs-full until
        // the copy lands.
        await _harness.CreateRepositoryAsync();
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));
        var second = Path.Combine(_harness.WorkPath, "second-vault");
        Directory.CreateDirectory(second);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "second-vault", "local-path", second, null, null)),
            _timeout.Token));

        var result = await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _harness.DocsSetId, "docs", _harness.SourceRoot, "every 1h", [], [], ["vault", "second-vault"])),
            _timeout.Token);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(result, out var change);
        Assert.IsTrue(
            change.Lines.Any(line => line.Contains("second-vault", StringComparison.Ordinal)),
            "the reply must name the destination whose seed was queued");

        while (runtime.DestinationSync.Find(_harness.DocsSetId, "second-vault")?.LastSuccessAt is null)
        {
            await Task.Delay(50, _timeout.Token);
        }
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume — the vaults are
                // told apart by name, the compliant install's shape.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            _timeout.Token);
    }
}
