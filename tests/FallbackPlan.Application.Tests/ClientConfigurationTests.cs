using FallbackPlan.Application;
using FallbackPlan.Domain;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// The v2 configuration schema: a top-level destinations table, per-set
/// destination references with optional retention overrides, and validation
/// that refuses what fan-out could not serve (FR-DEST-001/005/006, FR-GC-010,
/// ADR-0034 §5). The v1 tests here pin the migration refusal, not compatibility
/// — pre-1.0 the old schema is rejected with directions, never guessed at. A
/// set's full walk (FR-SNP-012) is written under its own name, and a file that
/// says nothing of it leaves it daily. So is a set's choice to leave its
/// online-only files to their cloud provider (FR-SNP-015), written only where
/// it is made: a file that says nothing fetches them. A destination's share of
/// a new backup's blobs one pass proves (FR-VER-002) is written under its own
/// name, a file that says nothing of it leaving the service's default, and a
/// share of none is refused naming it. So is its rotating sample a pass
/// (FR-VER-002, ADR-0035 Amendment 4). A destination the hub reads back
/// itself may not decline verification, and the refusal says what declining
/// would cost: a copy never reported verified (FR-VER-006).
/// </summary>
[TestClass]
public sealed class ClientConfigurationTests
{
    private string _directory = null!;

    private string ConfigPath => Path.Combine(_directory, "config.json");

    [TestInitialize]
    public void Initialize()
    {
        _directory = Directory.CreateTempSubdirectory("fp-config-").FullName;
    }

    [TestCleanup]
    public void Cleanup()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static DestinationConfiguration LocalPath(string name, char fill = '1') => new()
    {
        Id = new string(fill, 32),
        Name = name,
        Kind = DestinationKind.LocalPath,
        Path = "/mnt/vault",
    };

    private static DestinationConfiguration Peer(string name, char fill = '2') => new()
    {
        Id = new string(fill, 32),
        Name = name,
        Kind = DestinationKind.Peer,
        Fingerprint = "mgr7e7euwdpfkggmp4astkz5ia",
        Endpoint = "alice.example.com:7040",
    };

    private static BackupSetConfiguration Set(string name, params SetDestinationReference[] destinations) => new()
    {
        Id = new string('a', 32),
        Name = name,
        Roots = [new BackupRootConfiguration { Path = "/data/docs" }],
        Destinations = destinations,
    };

    private static SetDestinationReference Ref(string name, RetentionConfiguration? retention = null) =>
        new() { Ref = name, Retention = retention };

    [TestMethod]
    public void SaveThenLoad_PrioritiesAndConcurrency_RoundTrip()
    {
        // ADR-0047 (FR-SVC-012): a set and a destination each carry a
        // priority, a set's reference may override the destination's, and
        // the pool width is a configured number. Absent everywhere means default — a v4 file is a
        // valid v5 file that simply says nothing.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            MaxConcurrentBackups = 3,
            Destinations = [LocalPath("vault") with { Priority = 7 }],
            BackupSets =
            [
                Set("docs", Ref("vault") with { Priority = 2 }) with { Priority = 5 },
            ],
        }.Save(ConfigPath);

        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.AreEqual(3, loaded.MaxConcurrentBackups);
        Assert.AreEqual(7, loaded.Destinations.Single().Priority);
        var set = loaded.BackupSets.Single();
        Assert.AreEqual(5, set.Priority);
        Assert.AreEqual(2, set.Destinations.Single().Priority);
    }

    [TestMethod]
    public void SaveThenLoad_TheFullWalk_RoundTripsUnderItsName_AndIsNotWrittenWhereUnset()
    {
        // ADR-0189: a set says when it is walked in full in the grammar its
        // schedule uses; a file that says nothing is walked in full daily.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("vault")],
            BackupSets =
            [
                Set("docs", Ref("vault")) with { FullWalk = "daily at 02:00" },
                Set("photos", Ref("vault")) with { Id = new string('b', 32) },
            ],
        }.Save(ConfigPath);

        var text = File.ReadAllText(ConfigPath);
        Assert.Contains("\"full_walk\": \"daily at 02:00\"", text, StringComparison.Ordinal);
        Assert.AreEqual(1, text.Split("full_walk").Length - 1, "a set that sets none writes none");
        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.AreEqual("daily at 02:00", loaded.FindSet("docs")!.FullWalk);
        Assert.IsNull(loaded.FindSet("photos")!.FullWalk);
    }

    [TestMethod]
    public void SaveThenLoad_LeavingOnlineOnlyFiles_RoundTripsUnderItsName_AndIsNotWrittenWhereUnset()
    {
        // ADR-0195: a set may leave its online-only files to their cloud
        // provider; a file that says nothing fetches them, as every file
        // written before the choice existed does.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("vault")],
            BackupSets =
            [
                Set("docs", Ref("vault")) with { LeaveOnlineOnly = true },
                Set("photos", Ref("vault")) with { Id = new string('b', 32) },
            ],
        }.Save(ConfigPath);

        var text = File.ReadAllText(ConfigPath);
        Assert.Contains("\"leave_online_only\": true", text, StringComparison.Ordinal);
        Assert.AreEqual(1, text.Split("leave_online_only").Length - 1, "a set that fetches them writes nothing");
        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.IsTrue(loaded.FindSet("docs")!.LeaveOnlineOnly);
        Assert.IsFalse(loaded.FindSet("photos")!.LeaveOnlineOnly);
    }

    [TestMethod]
    public void Save_WritesTheStorageShapeExplicitly()
    {
        // With the default now context-dependent at the command boundary
        // (a new local-path set is born direct-ship, ADR-0046), a written
        // configuration must state each set's shape rather than lean on
        // omission — an omitted flag in an old file keeps meaning staging,
        // and a file this build writes says what it means.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("vault")],
            BackupSets = [Set("docs", Ref("vault"))],
        }.Save(ConfigPath);

        Assert.Contains(
            "\"direct_ship\": false", File.ReadAllText(ConfigPath), StringComparison.Ordinal,
            "the shape must be written even at its default — omission is a pre-1.23 file's dialect");
    }

    [TestMethod]
    public void Validate_ConcurrencyOutsideOneToFive_IsRefused()
    {
        foreach (var invalid in new[] { 0, 6, -1 })
        {
            var refused = Assert.ThrowsExactly<ClientStateException>(() => new ClientConfiguration
            {
                SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
                MaxConcurrentBackups = invalid,
                Destinations = [LocalPath("vault")],
                BackupSets = [Set("docs", Ref("vault"))],
            }.Save(ConfigPath));

            Assert.Contains("max_concurrent_backups", refused.Message, StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public void Load_RecordsTheLoadAtDebug()
    {
        // The scheduler reads through this path every pass — every ten to
        // sixty seconds for the life of the service. At Information that one
        // message was 98% of the tier an operator reads (the 2026-08-24/25
        // service log: 347 of 353 Information records). The record stays, at
        // the level of routine mechanics; "the configuration changed" is the
        // operator-facing event, and the host that can see change logs it.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb-vault")],
            BackupSets = [Set("docs", Ref("usb-vault"))],
        }.Save(ConfigPath);

        var log = new FallbackPlan.TestSupport.RecordingLogger();
        ClientConfiguration.Load(ConfigPath, log);

        var record = Assert.ContainsSingle(log.Records.Where(record => record.EventId == 3400));
        Assert.AreEqual(Microsoft.Extensions.Logging.LogLevel.Debug, record.Level);
    }

    [TestMethod]
    [FallbackPlan.TestSupport.PlatformCondition(FallbackPlan.TestSupport.TestPlatforms.Windows,
        "a rename holds the file it renamed open for deletion until it returns, and only Windows refuses "
        + "a reader that does not share deletion with that handle")]
    public void Load_WhileASaveHoldsTheFileForDeletion_StillLoads()
    {
        // The service reads this file afresh on every use, from its scheduler,
        // its jobs and every command, while a client may be saving it. A save
        // renames the new file into place and holds it open for deletion until
        // the rename returns, and a load in that moment must still read the
        // old file or the new one rather than fail whatever asked.
        //
        // The handle below is that moment held still, as in AtomicFileTests;
        // delete-on-close is how .NET asks for deletion access.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("vault")],
            BackupSets = [Set("docs", Ref("vault"))],
        }.Save(ConfigPath);

        using (File.OpenHandle(
            ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.DeleteOnClose))
        {
            Assert.AreEqual("docs", Assert.ContainsSingle(ClientConfiguration.Load(ConfigPath).BackupSets).Name);
        }
    }

    [TestMethod]
    public void SaveThenLoad_DestinationsAndRetention_RoundTrip()
    {
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb-vault"), Peer("alice")],
            BackupSets =
            [
                Set("docs", Ref("usb-vault"), Ref("alice", new RetentionConfiguration { KeepMonthly = 4 })) with
                {
                    Retention = new RetentionConfiguration { KeepDaily = 14, KeepWeekly = 8, MinGenerations = 3 },
                },
            ],
        }.Save(ConfigPath);

        var loaded = ClientConfiguration.Load(ConfigPath);

        var set = Assert.ContainsSingle(loaded.BackupSets);
        Assert.AreEqual(2, loaded.Destinations.Count);
        Assert.AreEqual(DestinationKind.Peer, loaded.FindDestination("alice")!.Kind);
        Assert.AreEqual("alice.example.com:7040", loaded.FindDestination("alice")!.Endpoint);
        Assert.AreEqual(14, set.Retention!.KeepDaily);
        Assert.AreEqual("usb-vault", set.Destinations[0].Ref);
        Assert.IsNull(set.Destinations[0].Retention);
        Assert.AreEqual(4, set.Destinations[1].Retention!.KeepMonthly);
    }

    [TestMethod]
    public void Load_PlainStringReference_ReadsAndWritesTheShortForm()
    {
        File.WriteAllText(ConfigPath, $$"""
            { "schema_version": 2,
              "destinations": [ { "id": "{{new string('1', 32)}}", "name": "usb", "kind": "local-path", "path": "/mnt/u" } ],
              "backup_sets": [ { "id": "{{new string('a', 32)}}", "name": "docs", "root": "/d", "destinations": [ "usb" ] } ] }
            """);

        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.AreEqual("usb", Assert.ContainsSingle(loaded.BackupSets).Destinations[0].Ref);

        // A reference with no override serialises back to the bare string.
        Assert.Contains("\"usb\"", loaded.ExportJson(), StringComparison.Ordinal);
    }

    [TestMethod]
    public void SaveThenLoad_ADeclaredFailureDomain_RoundTrips()
    {
        // The declaration wins over any derived default (FR-SNP-007,
        // ADR-0018 Amendment 2): only the user knows where the NAS sits.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("alice") with { FailureDomain = FailureDomain.Independent }],
            BackupSets = [Set("docs", Ref("alice"))],
        }.Save(ConfigPath);

        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.AreEqual(FailureDomain.Independent, loaded.FindDestination("alice")!.FailureDomain);
        Assert.Contains("\"independent\"", loaded.ExportJson(), StringComparison.Ordinal);

        // Undeclared stays undeclared — the default is derived at status
        // time by kind, never written back into the file.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("bob", '3')],
            BackupSets = [Set("docs", Ref("bob"))],
        }.Save(ConfigPath);
        Assert.IsNull(ClientConfiguration.Load(ConfigPath).FindDestination("bob")!.FailureDomain);
    }

    [TestMethod]
    public void SaveThenLoad_TheVerificationPolicy_DefaultsToRequiredAndRoundTripsTheAcknowledgement()
    {
        // FR-VER-006: the safe answer is the one you get by not thinking
        // about it, and excusing a destination from proving itself takes a
        // word nobody types by accident.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("alice")],
            BackupSets = [Set("docs", Ref("alice"))],
        }.Save(ConfigPath);

        var byDefault = ClientConfiguration.Load(ConfigPath).FindDestination("alice")!;
        Assert.IsNull(byDefault.Verification, "an unstated policy stays unstated in the file");
        Assert.IsTrue(byDefault.RequiresVerification, "and an unstated policy means proof is required");

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("bob", '3') with { Verification = VerificationPolicy.AcknowledgedNone }],
            BackupSets = [Set("docs", Ref("bob"))],
        }.Save(ConfigPath);

        var acknowledged = ClientConfiguration.Load(ConfigPath);
        Assert.AreEqual(VerificationPolicy.AcknowledgedNone, acknowledged.FindDestination("bob")!.Verification);
        Assert.IsFalse(acknowledged.FindDestination("bob")!.RequiresVerification);
        Assert.Contains("\"acknowledged-none\"", acknowledged.ExportJson(), StringComparison.Ordinal);
    }

    [TestMethod]
    public void Load_AMistypedEndpoint_LoadsAnywayAndReportsTheDefect()
    {
        // The load path is hot: `ServiceRuntime.Configuration` re-reads and
        // re-validates this file on every property access, several times per
        // scheduler pass. Throwing over one destination's typo would stop
        // every set backing up and stop `status` answering — including for
        // sets that do not use the destination at all. The defect is a report
        // instead, and the blast radius stays where it already was: one
        // (set, destination) pair.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("alice") with { Endpoint = "alice.example.com" }],
            BackupSets = [Set("docs", Ref("alice"))],
        }.Save(ConfigPath);

        var loaded = ClientConfiguration.Load(ConfigPath);

        Assert.Contains(
            "host:port", loaded.FindDestination("alice")!.AddressDefect ?? "", StringComparison.Ordinal);
        Assert.HasCount(1, loaded.BackupSets, "the rest of the configuration is untouched by one bad address");
    }

    [TestMethod]
    public void Load_ALocalPathDestinationDecliningVerification_IsRefused()
    {
        // The acknowledgement is for destinations that genuinely cannot be
        // challenged. A directory this hub owns is not one: it reads it back
        // itself, at a cost of sixteen ranges of a few kilobytes. Accepting
        // the excuse would buy nothing and leave the destination unprovable
        // for good, so it is refused at load rather than regretted later. The
        // refusal says that, and names no staging trim: no set stages
        // (ADR-0233), so there is none to forfeit.
        var declining = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { Verification = VerificationPolicy.AcknowledgedNone }],
            BackupSets = [Set("docs", Ref("usb"))],
        };

        var refusal = Assert.ThrowsExactly<ClientStateException>(() => declining.Save(ConfigPath));
        Assert.Contains("usb", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("acknowledged-none", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("could never be reported verified", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("staging", refusal.Message, StringComparison.OrdinalIgnoreCase);

        // Stating the default explicitly is fine — it is the same policy.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { Verification = VerificationPolicy.Required }],
            BackupSets = [Set("docs", Ref("usb"))],
        }.Save(ConfigPath);
        Assert.IsTrue(ClientConfiguration.Load(ConfigPath).FindDestination("usb")!.RequiresVerification);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-3)]
    public void Save_ANonPositiveDrillCadence_IsRefusedNamingTheDrillCadence(int days)
    {
        // The refusal must name the field that is wrong: sharing the
        // deep-verify interval's message sent the operator to fix a setting
        // they had not written.
        var zero = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { DrillIntervalDays = days }],
            BackupSets = [Set("docs", Ref("usb"))],
        };

        var refusal = Assert.ThrowsExactly<ClientStateException>(() => zero.Save(ConfigPath));
        Assert.Contains("usb", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("drill_interval_days", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("deep_verify_interval_days", refusal.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-3)]
    public void Save_ANonPositiveProofShare_IsRefusedNamingTheProofShare(int share)
    {
        // A pass that proves none of a new backup's blobs would carry the
        // pair due for ever with the proof never moving on.
        var none = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { NewBackupProofShare = share }],
            BackupSets = [Set("docs", Ref("usb"))],
        };

        var refusal = Assert.ThrowsExactly<ClientStateException>(() => none.Save(ConfigPath));
        Assert.Contains("usb", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("new_backup_proof_share", refusal.Message, StringComparison.Ordinal);
        Assert.IsFalse(File.Exists(ConfigPath), "a refused save wrote the file");
    }

    [TestMethod]
    public void AProofShare_IsWrittenUnderItsName_AndAFileSilentOnItLeavesTheDefault()
    {
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { NewBackupProofShare = 32 }, Peer("nas")],
            BackupSets = [Set("docs", Ref("usb"), Ref("nas"))],
        }.Save(ConfigPath);

        var text = File.ReadAllText(ConfigPath);
        Assert.Contains("\"new_backup_proof_share\": 32", text, StringComparison.Ordinal);
        Assert.AreEqual(1, text.Split("new_backup_proof_share").Length - 1, "a destination that says nothing wrote the field");
        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.AreEqual(32, loaded.FindDestination("usb")!.NewBackupProofShare);
        Assert.IsNull(loaded.FindDestination("nas")!.NewBackupProofShare);
        Assert.AreEqual(256, DestinationConfiguration.DefaultNewBackupProofShare, "the default ADR-0199 decision 3 states");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-3)]
    public void Save_ANonPositiveRotationSample_IsRefusedNamingIt(int sample)
    {
        // A pass whose rotation asked about nothing would stamp the
        // destination verified on the newest record's word alone.
        var none = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { RotationSample = sample }],
            BackupSets = [Set("docs", Ref("usb"))],
        };

        var refusal = Assert.ThrowsExactly<ClientStateException>(() => none.Save(ConfigPath));
        Assert.Contains("usb", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("rotation_sample", refusal.Message, StringComparison.Ordinal);
        Assert.IsFalse(File.Exists(ConfigPath), "a refused save wrote the file");
    }

    [TestMethod]
    public void ARotationSample_IsWrittenUnderItsName_AndAFileSilentOnItLeavesTheDefault()
    {
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { RotationSample = 48 }, Peer("nas")],
            BackupSets = [Set("docs", Ref("usb"), Ref("nas"))],
        }.Save(ConfigPath);

        var text = File.ReadAllText(ConfigPath);
        Assert.Contains("\"rotation_sample\": 48", text, StringComparison.Ordinal);
        Assert.AreEqual(1, text.Split("rotation_sample").Length - 1, "a destination that says nothing wrote the field");
        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.AreEqual(48, loaded.FindDestination("usb")!.RotationSample);
        Assert.IsNull(loaded.FindDestination("nas")!.RotationSample);
        Assert.AreEqual(16, DestinationConfiguration.DefaultRotationSample, "the default ADR-0035 §5 states");
    }

    [TestMethod]
    public void Load_AVerificationPolicyOutsideTheVocabulary_IsRefused()
    {
        // Notably including the plausible-looking ones: there is no "none",
        // no "off", no "false" — only the word that carries its own
        // acknowledgement.
        foreach (var word in new[] { "none", "off", "optional", "false" })
        {
            File.WriteAllText(ConfigPath, $$"""
                { "schema_version": 2,
                  "destinations": [ { "id": "{{new string('1', 32)}}", "name": "usb", "kind": "local-path",
                                      "path": "/mnt/u", "verification": "{{word}}" } ],
                  "backup_sets": [ { "id": "{{new string('a', 32)}}", "name": "docs", "root": "/d", "destinations": [ "usb" ] } ] }
                """);

            Assert.ThrowsExactly<ClientStateException>(
                () => ClientConfiguration.Load(ConfigPath), $"'{word}' must not be accepted");
        }
    }

    [TestMethod]
    public void Load_AFailureDomainOutsideTheVocabulary_IsRefused()
    {
        File.WriteAllText(ConfigPath, $$"""
            { "schema_version": 2,
              "destinations": [ { "id": "{{new string('1', 32)}}", "name": "usb", "kind": "local-path",
                                  "path": "/mnt/u", "failure_domain": "very-safe" } ],
              "backup_sets": [ { "id": "{{new string('a', 32)}}", "name": "docs", "root": "/d", "destinations": [ "usb" ] } ] }
            """);

        Assert.ThrowsExactly<ClientStateException>(() => ClientConfiguration.Load(ConfigPath));
    }

    [TestMethod]
    public void Load_SchemaVersion1_IsRefusedWithTheMigration()
    {
        File.WriteAllText(ConfigPath, """{ "schema_version": 1, "backup_sets": [] }""");

        var exception = Assert.ThrowsExactly<ClientStateException>(() => ClientConfiguration.Load(ConfigPath));

        // Not a bare refusal: the message says what to do (ADR-0034).
        Assert.Contains("destinations", exception.Message, StringComparison.Ordinal);
        Assert.Contains("schema_version", exception.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Validate_ASetWithNoDestinations_IsRefusedNamingTheSet()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb")],
            BackupSets = [Set("docs")],
        };

        var exception = Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
        Assert.Contains("docs", exception.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Validate_APeerOnlySet_IsValid()
    {
        // Local is not mandatory (FR-DEST-001): the founding scenario —
        // backed up only to a friend's machine — must validate.
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("alice")],
            BackupSets = [Set("docs", Ref("alice"))],
        }.Save(ConfigPath);

        Assert.AreEqual(DestinationKind.Peer, ClientConfiguration.Load(ConfigPath).Destinations[0].Kind);
    }

    [TestMethod]
    public void Validate_AnUnknownDestinationReference_IsRefused()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb")],
            BackupSets = [Set("docs", Ref("nas"))],
        };

        var exception = Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
        Assert.Contains("nas", exception.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Validate_ADuplicateDestinationReference_IsRefused()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb")],
            BackupSets = [Set("docs", Ref("usb"), Ref("usb"))],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void Validate_DuplicateDestinationNames_AreRefused()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb", '1'), LocalPath("usb", '3')],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void Validate_ALocalPathDestinationWithoutAPath_IsRefused()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb") with { Path = null }],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void Validate_APeerDestinationWithoutItsIdentity_IsRefused()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("alice") with { Endpoint = null }],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void Validate_AFieldForAnotherKind_IsRefused()
    {
        // A peer carrying a path is a misread configuration, not extra data.
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [Peer("alice") with { Path = "/mnt/x" }],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void Validate_TheReservedCloudKind_IsAcceptedBySchema()
    {
        // FR-DEST-005: configuration models the cloud kind still reserved;
        // the runtime refuses to serve it until a provider exists — but that
        // is the runtime's stated incapacity, never a configuration error.
        // The S3 and Azure Blob kinds are served now and declare an address
        // (S3DestinationConfigurationTests, AzureBlobDestinationConfigurationTests).
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration { Id = new string('6', 32), Name = "db", Kind = DestinationKind.Dropbox },
            ],
        }.Save(ConfigPath);

        Assert.AreEqual(DestinationKind.Dropbox, Assert.ContainsSingle(ClientConfiguration.Load(ConfigPath).Destinations).Kind);
    }

    [TestMethod]
    public void Validate_AnUnknownKind_IsRefusedAtParse()
    {
        File.WriteAllText(ConfigPath, $$"""
            { "schema_version": 2,
              "destinations": [ { "id": "{{new string('1', 32)}}", "name": "x", "kind": "carrier-pigeon" } ],
              "backup_sets": [] }
            """);

        Assert.ThrowsExactly<ClientStateException>(() => ClientConfiguration.Load(ConfigPath));
    }

    [TestMethod]
    public void Validate_NonPositiveRetention_IsRefused()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb")],
            BackupSets = [Set("docs", Ref("usb")) with
            {
                Retention = new RetentionConfiguration { KeepDaily = 0 },
            }],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void Load_AnUnknownFieldInAReference_IsRejectedRatherThanIgnored()
    {
        File.WriteAllText(ConfigPath, $$"""
            { "schema_version": 2,
              "destinations": [ { "id": "{{new string('1', 32)}}", "name": "usb", "kind": "local-path", "path": "/mnt/u" } ],
              "backup_sets": [ { "id": "{{new string('a', 32)}}", "name": "docs", "root": "/d",
                "destinations": [ { "ref": "usb", "retenshun": {} } ] } ] }
            """);

        Assert.ThrowsExactly<ClientStateException>(() => ClientConfiguration.Load(ConfigPath));
    }

    [TestMethod]
    public void Load_ASchemaTwoRoot_MigratesToRootsAndStaysThere()
    {
        // The shape every existing install wrote. It must read as schema 3
        // without an edit, and the next save must write the new form
        // (ADR-0040).
        File.WriteAllText(ConfigPath, $$"""
            { "schema_version": 2,
              "destinations": [ { "id": "{{new string('1', 32)}}", "name": "usb", "kind": "local-path", "path": "/mnt/u" } ],
              "backup_sets": [ { "id": "{{new string('a', 32)}}", "name": "docs", "root": "/data/docs", "destinations": [ "usb" ] } ] }
            """);

        var loaded = ClientConfiguration.Load(ConfigPath);

        Assert.AreEqual(ClientConfiguration.CurrentSchemaVersion, loaded.SchemaVersion);
        var set = Assert.ContainsSingle(loaded.BackupSets);
        Assert.IsNull(set.Root);
        Assert.AreEqual("/data/docs", Assert.ContainsSingle(set.Roots).Path);

        loaded.Save(ConfigPath);
        var written = File.ReadAllText(ConfigPath);
        Assert.Contains("\"roots\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\"root\":", written, StringComparison.Ordinal);
        Assert.AreEqual("/data/docs", ClientConfiguration.Load(ConfigPath).BackupSets[0].Roots[0].Path);
    }

    [TestMethod]
    public void Load_ASetSpeakingBothRootForms_IsRefused()
    {
        // Both forms at once is a misread, not extra information — guessing
        // which wins would capture the wrong folders silently.
        File.WriteAllText(ConfigPath, $$"""
            { "schema_version": 3,
              "destinations": [ { "id": "{{new string('1', 32)}}", "name": "usb", "kind": "local-path", "path": "/mnt/u" } ],
              "backup_sets": [ { "id": "{{new string('a', 32)}}", "name": "docs", "root": "/data/docs",
                "roots": [ { "path": "/data/docs" } ], "destinations": [ "usb" ] } ] }
            """);

        var exception = Assert.ThrowsExactly<ClientStateException>(() => ClientConfiguration.Load(ConfigPath));
        Assert.Contains("both", exception.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Validate_AMultiRootSetWithoutLabels_IsRefused()
    {
        // Labels are the roots' snapshot coordinates; a multi-root set cannot
        // be saved without them (they are materialized at edit time, never
        // derived on read).
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb")],
            BackupSets = [Set("docs", Ref("usb")) with
            {
                Roots =
                [
                    new BackupRootConfiguration { Path = "/data/docs" },
                    new BackupRootConfiguration { Path = "/data/pics" },
                ],
            }],
        };

        var exception = Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
        Assert.Contains("label", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void Validate_LabelsDifferingOnlyInCase_AreRefused()
    {
        // A case-insensitive restore target would collapse the two into one
        // folder, so uniqueness is case-insensitive on purpose.
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb")],
            BackupSets = [Set("docs", Ref("usb")) with
            {
                Roots =
                [
                    new BackupRootConfiguration { Path = "/data/docs", Label = "Docs" },
                    new BackupRootConfiguration { Path = "/backup/docs", Label = "docs" },
                ],
            }],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void Validate_DuplicateRootPaths_AreRefused()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [LocalPath("usb")],
            BackupSets = [Set("docs", Ref("usb")) with
            {
                Roots =
                [
                    new BackupRootConfiguration { Path = "/data/docs", Label = "a" },
                    new BackupRootConfiguration { Path = "/data/docs", Label = "b" },
                ],
            }],
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
    }

    [TestMethod]
    public void LabelDefect_EachPathology_IsNamed()
    {
        Assert.IsNotNull(ClientConfiguration.LabelDefect(""));
        Assert.IsNotNull(ClientConfiguration.LabelDefect("."));
        Assert.IsNotNull(ClientConfiguration.LabelDefect(".."));
        Assert.IsNotNull(ClientConfiguration.LabelDefect("a/b"));
        Assert.IsNotNull(ClientConfiguration.LabelDefect(@"a\b"));
        Assert.IsNotNull(ClientConfiguration.LabelDefect("c:"));
        Assert.IsNotNull(ClientConfiguration.LabelDefect("a*b"));
        Assert.IsNotNull(ClientConfiguration.LabelDefect("a?b"));
        Assert.IsNotNull(ClientConfiguration.LabelDefect("e\u0301"), "a decomposed sequence is not NFC");
        Assert.IsNotNull(ClientConfiguration.LabelDefect(new string('x', 256)));

        Assert.IsNull(ClientConfiguration.LabelDefect("Documents"));
        Assert.IsNull(ClientConfiguration.LabelDefect("caf\u00e9"));
    }

    [TestMethod]
    public void DeriveLabels_LeafNamesWithACollision_GetNumericSuffixes()
    {
        var derived = ClientConfiguration.DeriveLabels(
        [
            new BackupRootConfiguration { Path = "/data/docs" },
            new BackupRootConfiguration { Path = "/backup/docs" },
            new BackupRootConfiguration { Path = "/pics/", Label = "Photos" },
        ]);

        Assert.AreEqual("docs", derived[0].Label);
        Assert.AreEqual("docs-2", derived[1].Label);
        Assert.AreEqual("Photos", derived[2].Label, "an explicit label is never rewritten");
    }

    [TestMethod]
    public void DeriveLabels_ASingleRoot_IsLeftAlone()
    {
        // One root keeps the legacy snapshot shape; its label is unused and
        // must not be invented.
        var roots = new[] { new BackupRootConfiguration { Path = "/data/docs" } };

        Assert.IsNull(Assert.ContainsSingle(ClientConfiguration.DeriveLabels(roots)).Label);
    }

    [TestMethod]
    public void DeriveLabels_ADriveRoot_FallsBackRatherThanEmittingAnEmptyLabel()
    {
        var derived = ClientConfiguration.DeriveLabels(
        [
            new BackupRootConfiguration { Path = "C:\\" },
            new BackupRootConfiguration { Path = "/" },
        ]);

        // "C:" strips to "C"; a bare "/" has no leaf at all and takes the
        // fallback. Both must satisfy LabelDefect afterwards.
        Assert.AreEqual("C", derived[0].Label);
        Assert.AreEqual("root", derived[1].Label);
        Assert.IsNull(ClientConfiguration.LabelDefect(derived[0].Label!));
        Assert.IsNull(ClientConfiguration.LabelDefect(derived[1].Label!));
    }

    [TestMethod]
    public void EffectivePriority_ResolvesTheOverrideThenTheDeclarationThenZero()
    {
        // One resolution rule for a pair's transfer priority (ADR-0047): the
        // set's per-reference override, else the destination's declaration,
        // else 0. Ship order, restore-read order and the transfer queue all
        // call this one method, so they can never disagree about which copy
        // comes first.
        var declared = new DestinationConfiguration
        {
            Id = new string('1', 32),
            Name = "vault",
            Kind = DestinationKind.LocalPath,
            Path = "/mnt/vault",
            Priority = 3,
        };

        Assert.AreEqual(9, SetDestinationReference.EffectivePriority(
            new SetDestinationReference { Ref = "vault", Priority = 9 }, declared));
        Assert.AreEqual(3, SetDestinationReference.EffectivePriority(
            new SetDestinationReference { Ref = "vault" }, declared));
        Assert.AreEqual(0, SetDestinationReference.EffectivePriority(
            new SetDestinationReference { Ref = "vault" }, declared with { Priority = null }));
        Assert.AreEqual(3, SetDestinationReference.EffectivePriority(reference: null, declared));
        Assert.AreEqual(0, SetDestinationReference.EffectivePriority(reference: null, destination: null));
    }
}
