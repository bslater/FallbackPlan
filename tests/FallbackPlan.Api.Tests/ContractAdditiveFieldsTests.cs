using System.Text.Json;
using FallbackPlan.Api.Transport;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Status;

namespace FallbackPlan.Api.Tests;

/// <summary>
/// The additive fields of contracts 1.17, 1.19 and 1.20 (ADR-0047,
/// ADR-0048), proven on the bytes: the priorities on the two configuration
/// descriptors, the full-backup facts on the status matrix, and the counted
/// plan plus the session-carrying watch on the progress surface. Additive
/// means two promises at once — a new service's fields survive the trip to
/// a new client, and an OLD service's frames, which never mention them,
/// read as the stated defaults rather than failing to parse. Establishes
/// the wire half of FR-SVC-013, FR-DEST-014's status surface, and
/// FR-SVC-006's plan. Later additions ride here too, among them contract
/// 1.40's adoption answer naming the retention an archive recorded, the wire
/// half of FR-DR-006, and 1.42's adoption preview and confirmation, the wire
/// half of FR-DR-009, 1.44's destination settings, the wire half of
/// FR-SVC-021, 1.46's deep sweep on each destination row, the wire half
/// of FR-VER-003's report of a circuit, 1.47's observed clock skew on
/// each snapshot, the wire half of NFR-TIME-002's "queryable per snapshot",
/// 1.48's implausible capture time on each snapshot, the wire half of
/// FR-GC-012's "the snapshot list says which are flagged and why",
/// 1.54's bytes backed up and finishing count on the progress surface,
/// 1.59's withheld names on a notice and the look that names them, the wire
/// half of FR-WOR-007's notices, 1.62's deleted-file duration on a
/// retention policy, the wire half of FR-GC-014, 1.63's staging sweep on
/// each set's status, which 1.111 withdrew with the sweep itself,
/// 1.64's bytes a restore plan says its run reads, the wire half of
/// FR-RST-003's physical transfer size, and 1.65's paths a plan names as
/// held only in an archival tier, the wire half of FR-RST-003's report of
/// them; 1.66's count of blobs a closed circuit passed over held only
/// there, the wire half of FR-VER-003's report of a circuit that did not
/// read them; 1.69's requests a cloud destination's store was sent, the
/// wire half of FR-DEST-019; 1.70's replica object a store holds only
/// archived without which nothing restores, the wire half of FR-DEST-020;
/// 1.82's full walk on a set and when its status says it last walked in
/// full, the wire half of FR-SNP-012; 1.89's choice of a set to leave its
/// online-only files to their cloud provider, on the set and in its status,
/// the wire half of FR-SNP-015; 1.90's folders a set's last backup could
/// not list, with how many kept what was backed up before and whether the
/// failure named was a listing, the wire half of FR-SNP-014's amendment;
/// 1.94's share of a new backup's blobs one pass proves at a destination, the
/// wire half of FR-VER-002's amendment by ADR-0199 Amendment 13; 1.95's
/// passes a proof under way still needs, the wire half of FR-VER-003's
/// amendment by ADR-0199 Amendment 14; 1.96's rotating sample a pass
/// draws at a destination, the wire half of FR-VER-002's amendment by
/// ADR-0035 Amendment 4; 1.97's share of the machine's processors
/// background work is held to, the wire half of NFR-PERF-013's CPU limit
/// (ADR-0200); and 1.110's time a destination may be away before it is
/// warned of, the wire half of FR-DEST-022's amendment by ADR-0233
/// Amendment 7; and 1.112's full walk a backup may be asked for, the wire
/// half of FR-SNP-012's amendment by ADR-0189 Amendment 6; and 1.113's
/// setting of a set to capture through a volume snapshot, on the set and in
/// its status, with why its last backup read live, the wire half of
/// FR-SNP-018's amendment by ADR-0072 Amendment 7; and 1.114's report of a
/// draft's roots, each root's volume, what it offers and what the setting
/// would give it, the wire half of FR-SNP-018's amendment by ADR-0072
/// Amendment 8; and 1.115's mark on a refusal for want of a session, the
/// wire half of FR-USR-001's amendment by ADR-0045's 2026-12 amendment; and
/// 1.116's mark on a drill whose limit is the sealed content, the wire half
/// of FR-DRL-002's amendment by ADR-0054 Amendment 13; and 1.118's language a
/// notice was said in, the wire half of NFR-UX-002's amendment by ADR-0238
/// Amendment 2; and 1.119's language a job's detail was said in, by its
/// Amendment 3; and 1.120's language a restore receipt's files were said in,
/// by its Amendment 4; and 1.121's backup's words of a file restored as an
/// earlier version, apart from the restore's, by its Amendment 5; and
/// 1.122's log record said as its template's words and what fills them, by
/// its Amendment 6; and 1.123's language a destination's detail and its last
/// drill's words were said in, by its Amendment 7.
/// </summary>
/// <remarks>
/// The wire names are asserted literally. They are derived from C# property
/// names by the snake-case policy, so a rename compiles cleanly, upsets no
/// analyzer, and silently breaks every client that spelled the old name —
/// the same trap <c>DiagnosticsRelayTests</c> documents for the console's
/// camelCase relay.
/// </remarks>
[TestClass]
public sealed class ContractAdditiveFieldsTests : IDisposable
{
    private readonly string _state = Path.Combine(
        Path.GetTempPath(), "fbp-contract-tests", Guid.NewGuid().ToString("n"));

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

    public ContractAdditiveFieldsTests() => Directory.CreateDirectory(_state);

    public void Dispose()
    {
        _timeout.Dispose();
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private static readonly StatusResult FullStatus = new(
        MachineName: "hub",
        Sets:
        [
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Degraded, Verification: null, Warnings: []), NextRun: null,
                [
                    new DestinationStatusDescriptor(
                        "vault-b", "local-path", "behind", LastSuccessAt: null, Detail: "awaiting full backup",
                        "same-machine", "unproven", BaselineCompletedAt: null, NeedsFull: true),
                    new DestinationStatusDescriptor(
                        "vault-a", "local-path", "in-sync", LastSuccessAt: 9_000, Detail: null,
                        "same-machine", "proven", BaselineCompletedAt: 5_000, NeedsFull: false),
                ]),
        ],
        ObservedAt: 10_000,
        Notices: []);

    [TestMethod]
    public async Task TheStatusMatrix_CarriesTheFullBackupFacts_AcrossALocalConnection()
    {
        var service = new FakeService { Respond = _ => FullStatus };
        await using var listener = LocalServiceListener.Start(service, _state);
        await using var client = await LocalServiceClient.ConnectAsync(_state, "test", _timeout.Token);

        var result = await client.ExecuteAsync(new GetStatusCommand(), _timeout.Token);

        Assert.IsInstanceOfType<StatusResult>(result, out var status);
        var rows = Assert.ContainsSingle(status.Sets).Destinations;
        Assert.HasCount(2, rows);
        Assert.IsTrue(rows[0].NeedsFull);
        Assert.IsNull(rows[0].BaselineCompletedAt);
        Assert.IsFalse(rows[1].NeedsFull);
        Assert.AreEqual(5_000UL, rows[1].BaselineCompletedAt);
    }

    [TestMethod]
    public async Task ThePriorities_CarryAcrossALocalConnection()
    {
        var service = new FakeService
        {
            Respond = command => command switch
            {
                ListBackupSetsCommand => new BackupSetsResult(
                [
                    new BackupSetDescriptor(
                        new string('a', 32), "docs", "/src", "every 4h", [], [], ["vault"], Priority: 7),
                ]),
                _ => new DestinationsResult(
                [
                    new DestinationDescriptor(
                        new string('d', 32), "vault", "local-path", "/mnt/vault", null, null, Priority: -2),
                ]),
            },
        };
        await using var listener = LocalServiceListener.Start(service, _state);
        await using var client = await LocalServiceClient.ConnectAsync(_state, "test", _timeout.Token);

        var sets = await client.ExecuteAsync(new ListBackupSetsCommand(), _timeout.Token);
        Assert.IsInstanceOfType<BackupSetsResult>(sets, out var setsResult);
        Assert.AreEqual(7, Assert.ContainsSingle(setsResult.Sets).Priority);

        var destinations = await client.ExecuteAsync(new ListDestinationsCommand(), _timeout.Token);
        Assert.IsInstanceOfType<DestinationsResult>(destinations, out var destinationsResult);
        Assert.AreEqual(-2, Assert.ContainsSingle(destinationsResult.Destinations).Priority);
    }

    [TestMethod]
    public void TheWireNames_AreThePublishedOnes()
    {
        // The names a pre-existing client spelled, pinned on the serialized
        // bytes so a C# rename cannot drift them.
        var json = JsonSerializer.Serialize<ServiceResult>(FullStatus, FrameCodec.SerializerOptions);

        Assert.Contains("\"baseline_completed_at\":5000", json, StringComparison.Ordinal);
        Assert.Contains("\"needs_full\":true", json, StringComparison.Ordinal);

        var sets = JsonSerializer.Serialize<ServiceResult>(
            new BackupSetsResult(
                [new BackupSetDescriptor(new string('a', 32), "docs", "/src", null, [], [], [], Priority: 7)]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"priority\":7", sets, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheReplicaAttributionWireNames_AreThePublishedOnes()
    {
        // Contract 1.31 (ADR-0053 §3): the operator's view of the replicas
        // stored here, pinned on the bytes. `claimable` is the whole
        // decision — whether the passphrase can move a replica or only the
        // operator can — and the key itself never crosses.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new ReplicaAttributionsResult(
                [new ReplicaAttributionDescriptor(new string('c', 32), "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "laptop", true)]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"result\":\"replica_attributions\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"repository_id\":\"cccc", listed, StringComparison.Ordinal);
        Assert.Contains("\"owner_fingerprint\":\"ABCDEFGHIJ", listed, StringComparison.Ordinal);
        Assert.Contains("\"owner_label\":\"laptop\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"claimable\":true", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("claim_public_key", listed, StringComparison.Ordinal);

        var command = JsonSerializer.Serialize<ServiceCommand>(
            new ReattributeReplicaCommand(new string('c', 32), "ABCDEF"), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"reattribute_replica\"", command, StringComparison.Ordinal);
        Assert.Contains("\"fingerprint\":\"ABCDEF\"", command, StringComparison.Ordinal);
        Assert.Contains(
            "\"command\":\"list_replica_attributions\"",
            JsonSerializer.Serialize<ServiceCommand>(new ListReplicaAttributionsCommand(), FrameCodec.SerializerOptions),
            StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheClaimAcknowledgementWireNames_AreThePublishedOnes()
    {
        // Contract 1.41 (FR-DR-005): a replica a claim moved is held until
        // this destination's operator acknowledges it, and the listing says
        // which. The command names the replica and nothing else; the flag is
        // additive with a false default, which a pre-1.41 service never sent
        // because it never held a claim.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new ReplicaAttributionsResult(
            [
                new ReplicaAttributionDescriptor(
                    new string('c', 32), "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "laptop", true, ClaimAwaitingAcknowledgement: true),
            ]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"claim_awaiting_acknowledgement\":true", listed, StringComparison.Ordinal);

        var older = (ReplicaAttributionsResult)JsonSerializer.Deserialize<ServiceResult>(
            $$"""{"result":"replica_attributions","attributions":[{"repository_id":"{{new string('c', 32)}}","owner_fingerprint":"ABCDEF","owner_label":null,"claimable":true}]}""",
            FrameCodec.SerializerOptions)!;
        Assert.IsFalse(Assert.ContainsSingle(older.Attributions).ClaimAwaitingAcknowledgement);

        var command = JsonSerializer.Serialize<ServiceCommand>(
            new AcknowledgeReplicaClaimCommand(new string('c', 32)), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"acknowledge_replica_claim\"", command, StringComparison.Ordinal);
        Assert.Contains("\"repository_id\":\"cccc", command, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheReceiptsWireNames_AreThePublishedOnes()
    {
        // Contract 1.33 (ADR-0063, ADR-0064): the receipts filed here, both
        // kinds, as facts only — the status is the service's verdict on the
        // bytes on disk now, and neither a path nor a signed byte crosses.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new ReceiptsResult(
            [
                new ReceiptDescriptor(
                    "replication", "commander", 5, "verified", true, null, "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
                    "docs", "friend", new string('c', 32), 4, "0123456789abcdef",
                    DeletedCount: null, NotHeld: null, CommittedCount: 2, HeldObjects: 7, HeldBytes: 1234),
                new ReceiptDescriptor(
                    "deletion", "destination", 3, "signature-invalid", false, "edited", "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
                    null, null, new string('c', 32), 2, "0123456789abcdef",
                    DeletedCount: 1, NotHeld: 2, CommittedCount: null, HeldObjects: null, HeldBytes: null),
            ]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"result\":\"receipts_listed\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"replication\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"role\":\"commander\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"filed_at\":5", listed, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"signature-invalid\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"verified\":false", listed, StringComparison.Ordinal);
        Assert.Contains("\"problem\":\"edited\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"signer_fingerprint\":\"ABCDEFGHIJ", listed, StringComparison.Ordinal);
        Assert.Contains("\"destination\":\"friend\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"repository_id\":\"cccc", listed, StringComparison.Ordinal);
        Assert.Contains("\"issued_at\":4", listed, StringComparison.Ordinal);
        Assert.Contains("\"session_prefix\":\"0123456789abcdef\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"committed_count\":2", listed, StringComparison.Ordinal);
        Assert.Contains("\"held_objects\":7", listed, StringComparison.Ordinal);
        Assert.Contains("\"held_bytes\":1234", listed, StringComparison.Ordinal);
        Assert.Contains("\"deleted_count\":1", listed, StringComparison.Ordinal);
        Assert.Contains("\"not_held\":2", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("path", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("signed", listed, StringComparison.Ordinal);

        var command = JsonSerializer.Serialize<ServiceCommand>(
            new ListReceiptsCommand("deletion", "docs", new string('c', 32), 50), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"list_receipts\"", command, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"deletion\"", command, StringComparison.Ordinal);
        Assert.Contains("\"set\":\"docs\"", command, StringComparison.Ordinal);
        Assert.Contains("\"repository\":\"cccc", command, StringComparison.Ordinal);
        Assert.Contains("\"limit\":50", command, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheAdoptionWireNames_AreThePublishedOnes()
    {
        // Contract 1.30 (ADR-0061): the discovery row and the adoption
        // answer, pinned on the bytes so a C# rename cannot drift them.
        var discovered = JsonSerializer.Serialize<ServiceResult>(
            new ArchivesDiscoveredResult(
                "vault",
                [
                    new DiscoveredArchiveDescriptor(
                        new string('c', 32), 2, 1234, "fallbackplan-agent/0.1", new string('0', 32), 65536, 3, 4,
                        new string('1', 64), 1, 7, OwnedBySet: null, SameInstallation: false),
                ],
                []),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"repository_id\":\"cccc", discovered, StringComparison.Ordinal);
        Assert.Contains("\"kdf_salt\":", discovered, StringComparison.Ordinal);
        Assert.Contains("\"kdf_memory_kib\":65536", discovered, StringComparison.Ordinal);
        Assert.Contains("\"sealing_public_key\":", discovered, StringComparison.Ordinal);
        Assert.Contains("\"snapshot_objects\":1", discovered, StringComparison.Ordinal);
        Assert.Contains("\"highest_publication_sequence\":7", discovered, StringComparison.Ordinal);
        Assert.Contains("\"owned_by_set\":null", discovered, StringComparison.Ordinal);
        Assert.Contains("\"same_installation\":false", discovered, StringComparison.Ordinal);

        var adopted = JsonSerializer.Serialize<ServiceResult>(
            new ArchiveAdoptedResult(
                new string('a', 32), "docs", new string('c', 32), [new BackupRootDescriptor("/src")], [],
                "every 1h", [], ["**/*.tmp"], 1, new string('5', 32), 9000,
                WriterIdentityResumed: true, AlreadyAdopted: false, Lines: []),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"set_id\":\"aaaa", adopted, StringComparison.Ordinal);
        Assert.Contains("\"missing_roots\":[]", adopted, StringComparison.Ordinal);
        Assert.Contains("\"writer_identity_resumed\":true", adopted, StringComparison.Ordinal);
        Assert.Contains("\"already_adopted\":false", adopted, StringComparison.Ordinal);
        Assert.Contains("\"newest_snapshot_at\":9000", adopted, StringComparison.Ordinal);

        var sets = JsonSerializer.Serialize<ServiceResult>(
            new BackupSetsResult(
                [
                    new BackupSetDescriptor(
                        new string('a', 32), "docs", "/src", null, [], [], [],
                        KdfSalt: new string('0', 32), KdfMemoryKib: 65536, KdfIterations: 3, KdfParallelism: 4,
                        SealingPublicKey: new string('1', 64)),
                ]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"kdf_salt\":\"0000", sets, StringComparison.Ordinal);
        Assert.Contains("\"kdf_parallelism\":4", sets, StringComparison.Ordinal);
        Assert.Contains("\"sealing_public_key\":\"1111", sets, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheAdoptionPreviewWireNames_AreThePublishedOnes()
    {
        // Contract 1.42 (FR-DR-009): the preview verb, its answer, and the
        // confirmation adoption now carries, pinned on the bytes.
        var preview = JsonSerializer.Serialize<ServiceCommand>(
            new PreviewAdoptionCommand("vault", new string('c', 32), "ab"), FrameCodec.SerializerOptions);
        Assert.Contains("\"preview_adoption\"", preview, StringComparison.Ordinal);
        Assert.Contains("\"destination_name\":\"vault\"", preview, StringComparison.Ordinal);
        Assert.Contains("\"repository_id\":\"cccc", preview, StringComparison.Ordinal);
        Assert.Contains("\"envelope\":\"ab\"", preview, StringComparison.Ordinal);

        var adopt = JsonSerializer.Serialize<ServiceCommand>(
            new AdoptArchiveCommand("vault", new string('c', 32), "ab", Confirmation: new string('9', 64)),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"confirmation\":\"9999", adopt, StringComparison.Ordinal);

        var answered = JsonSerializer.Serialize<ServiceResult>(
            new AdoptionPreviewResult(
                "vault", new string('c', 32), new string('a', 32), "docs",
                [new RecoveredRootDescriptor("/src", "src", Resolves: false)],
                "every 1h", [], ["**/*.tmp"], new RetentionPolicyDescriptor(KeepDaily: 7), 1,
                new string('5', 32), 9000, AlreadyAdopted: false, Confirmation: new string('9', 64), Lines: []),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"adoption_preview\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"recorded_path\":\"/src\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"label\":\"src\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"resolves\":false", answered, StringComparison.Ordinal);
        Assert.Contains("\"retention\":{", answered, StringComparison.Ordinal);
        Assert.Contains("\"already_adopted\":false", answered, StringComparison.Ordinal);
        Assert.Contains("\"confirmation\":\"9999", answered, StringComparison.Ordinal);

        // And both survive the round trip as themselves.
        Assert.IsInstanceOfType<PreviewAdoptionCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(preview, FrameCodec.SerializerOptions));
        Assert.IsInstanceOfType<AdoptionPreviewResult>(
            JsonSerializer.Deserialize<ServiceResult>(answered, FrameCodec.SerializerOptions), out var read);
        Assert.IsFalse(Assert.ContainsSingle(read.Roots).Resolves);
    }

    [TestMethod]
    public void AFrameFromBeforeTheFields_ReadsAsTheStatedDefaults()
    {
        // A 1.16-era status row: no priority, no baseline, no needs_full.
        // Additive means this parses — to null and false, the values that
        // made the fields safe to add (ContractVersion 1.17/1.19 notes).
        var row = JsonSerializer.Deserialize<DestinationStatusDescriptor>(
            """
            { "name": "vault", "kind": "local-path", "state": "in-sync",
              "last_success_at": 9000, "detail": null,
              "failure_domain": "same-machine", "verification": "proven" }
            """,
            FrameCodec.SerializerOptions)!;
        Assert.IsNull(row.BaselineCompletedAt);
        Assert.IsFalse(row.NeedsFull);

        var set = JsonSerializer.Deserialize<BackupSetDescriptor>(
            """
            { "id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "name": "docs", "root": "/src",
              "schedule": null, "include_rules": [], "exclude_rules": [], "destinations": [] }
            """,
            FrameCodec.SerializerOptions)!;
        Assert.IsNull(set.Priority);

        var destination = JsonSerializer.Deserialize<DestinationDescriptor>(
            """
            { "id": null, "name": "vault", "kind": "local-path", "path": "/mnt/vault",
              "fingerprint": null, "endpoint": null }
            """,
            FrameCodec.SerializerOptions)!;
        Assert.IsNull(destination.Priority);
    }

    [TestMethod]
    public void TheCountedPlan_WireNamesAndPre120Defaults()
    {
        // Contract 1.20's progress fields, on the bytes. The old-frame JSON
        // is the modern one with the additions stripped, so the fixture
        // cannot drift from the real serialization.
        var modern = JsonSerializer.Serialize(
            new FallbackPlan.Domain.Jobs.JobProgress(
                "job-1", FallbackPlan.Domain.Jobs.JobState.Packing, 10, 4, 1, 0, 4096, 2048,
                TotalFiles: 500, TotalBytes: 1_000_000),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"total_files\":500", modern, StringComparison.Ordinal);
        Assert.Contains("\"total_bytes\":1000000", modern, StringComparison.Ordinal);

        var old = modern
            .Replace(",\"total_files\":500", "", StringComparison.Ordinal)
            .Replace(",\"total_bytes\":1000000", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        var parsed = JsonSerializer.Deserialize<FallbackPlan.Domain.Jobs.JobProgress>(
            old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(parsed.TotalFiles);
        Assert.IsNull(parsed.TotalBytes);
        Assert.AreEqual(10, parsed.FilesSeen);
    }

    [TestMethod]
    public void TheBackedUpMeasure_WireNamesAndPre154Defaults()
    {
        // Contract 1.54 (FR-SVC-006, ADR-0088): what the run has backed up,
        // and the finishing work's count, on the bytes. An old service's
        // frame never mentions them and reads as null, which is what tells a
        // client to keep dividing by files.
        var modern = JsonSerializer.Serialize(
            new FallbackPlan.Domain.Jobs.JobProgress(
                "job-1", FallbackPlan.Domain.Jobs.JobState.Publishing, 10, 10, 1, 0, 4096, 2048,
                TotalFiles: 10, TotalBytes: 4096, BytesBackedUp: 4096, HintsWritten: 6, HintsTotal: 9),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"bytes_backed_up\":4096", modern, StringComparison.Ordinal);
        Assert.Contains("\"hints_written\":6", modern, StringComparison.Ordinal);
        Assert.Contains("\"hints_total\":9", modern, StringComparison.Ordinal);

        var old = modern
            .Replace(",\"bytes_backed_up\":4096", "", StringComparison.Ordinal)
            .Replace(",\"hints_written\":6", "", StringComparison.Ordinal)
            .Replace(",\"hints_total\":9", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        var parsed = JsonSerializer.Deserialize<FallbackPlan.Domain.Jobs.JobProgress>(
            old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(parsed.BytesBackedUp);
        Assert.IsNull(parsed.HintsWritten);
        Assert.IsNull(parsed.HintsTotal);
        Assert.AreEqual(4096L, parsed.TotalBytes);
    }

    [TestMethod]
    public void TheFilesBackedUp_WireNamesAndPre155Defaults()
    {
        // Contract 1.55 (FR-SVC-006, ADR-0088 Amendment 1): the files the run
        // has backed up, the third of a job's three stages, on the live report
        // and on the job row. An old service's frames never mention it and
        // read as null, which tells a client to stand the bytes in for it.
        var modern = JsonSerializer.Serialize(
            new FallbackPlan.Domain.Jobs.JobProgress(
                "job-1", FallbackPlan.Domain.Jobs.JobState.Packing, 10, 6, 1, 0, 4096, 2048,
                TotalFiles: 10, TotalBytes: 4096, BytesBackedUp: 2048, FilesBackedUp: 4),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"files_backed_up\":4", modern, StringComparison.Ordinal);

        var old = modern.Replace(",\"files_backed_up\":4", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        var parsed = JsonSerializer.Deserialize<FallbackPlan.Domain.Jobs.JobProgress>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(parsed.FilesBackedUp);
        Assert.AreEqual(2048L, parsed.BytesBackedUp);

        var row = JsonSerializer.Serialize(
            new JobDescriptor(
                "job-1", new string('a', 32), FallbackPlan.Domain.Jobs.JobState.Complete, 1_000, 2_000,
                SnapshotId: null, Detail: null, TotalFiles: 10, BytesBackedUp: 4096, FilesBackedUp: 9),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"files_backed_up\":9", row, StringComparison.Ordinal);

        var oldRow = row.Replace(",\"files_backed_up\":9", "", StringComparison.Ordinal);
        Assert.AreNotEqual(row, oldRow, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<JobDescriptor>(oldRow, FrameCodec.SerializerOptions)!.FilesBackedUp);
    }

    [TestMethod]
    public void TheDestinationsFiles_WireNamesAndPre155Defaults()
    {
        // Contract 1.55 (FR-SVC-006, ADR-0088 Amendment 1): how many of the
        // set's newest backup's files each destination holds, whether it holds
        // that backup whole, whether the set's live run writes to it, and
        // whether a sync to it is under way, which makes the count a live one.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null, "other-drive", "proven",
                FilesHeld: 3_676, FilesTotal: 9_190, HoldsNewest: false, InRun: true, Syncing: true),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"files_held\":3676", modern, StringComparison.Ordinal);
        Assert.Contains("\"files_total\":9190", modern, StringComparison.Ordinal);
        Assert.Contains("\"holds_newest\":false", modern, StringComparison.Ordinal);
        Assert.Contains("\"in_run\":true", modern, StringComparison.Ordinal);
        Assert.Contains("\"syncing\":true", modern, StringComparison.Ordinal);

        // A pre-1.55 frame counts no files: null, which a client draws as not
        // counted rather than as holding none, and nothing live.
        var old = modern
            .Replace(",\"files_held\":3676", "", StringComparison.Ordinal)
            .Replace(",\"files_total\":9190", "", StringComparison.Ordinal)
            .Replace(",\"holds_newest\":false", "", StringComparison.Ordinal)
            .Replace(",\"in_run\":true", "", StringComparison.Ordinal)
            .Replace(",\"syncing\":true", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        var row = JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(row.FilesHeld);
        Assert.IsNull(row.FilesTotal);
        Assert.IsFalse(row.HoldsNewest);
        Assert.IsFalse(row.InRun);
        Assert.IsFalse(row.Syncing);
    }

    [TestMethod]
    public void TheGatedVerbsSource_AndThePreviewsWithheldNames_WireNamesAndPre156Defaults()
    {
        // Contract 1.56 (FR-WOR-007, ADR-0089): a run's changes and failures,
        // and a set's change preview, name the restore source the caller
        // unlocked with the passphrase; the preview says when it left out the
        // names only the backup holds.
        ServiceCommand[] unlocked =
        [
            new JobChangesCommand("job-1", Source: "0123456789abcdef"),
            new JobFailuresCommand("job-1", Source: "0123456789abcdef"),
            new PreviewSetChangesCommand("docs", Source: "0123456789abcdef"),
        ];
        foreach (var command in unlocked)
        {
            var modern = JsonSerializer.Serialize(command, FrameCodec.SerializerOptions);
            Assert.Contains("\"source\":\"0123456789abcdef\"", modern, StringComparison.Ordinal);

            // A pre-1.56 frame names none: null, which the service answers
            // as a caller who has not proved the passphrase.
            var old = modern.Replace(",\"source\":\"0123456789abcdef\"", "", StringComparison.Ordinal);
            Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
            var parsed = JsonSerializer.Deserialize<ServiceCommand>(old, FrameCodec.SerializerOptions)!;
            Assert.IsNull(parsed switch
            {
                JobChangesCommand changes => changes.Source,
                JobFailuresCommand failures => failures.Source,
                PreviewSetChangesCommand comparison => comparison.Source,
                _ => "unexpected",
            });
        }

        var empty = new ChangeBucketDescriptor(0, []);
        var withheld = JsonSerializer.Serialize<ServiceResult>(
            new SetChangePreviewResult(
                "docs", null, null, 0, empty, empty, empty, empty, new ChangeBucketDescriptor(4, []), empty, 0, 20,
                NamesWithheld: true),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"names_withheld\":true", withheld, StringComparison.Ordinal);

        var before = withheld.Replace(",\"names_withheld\":true", "", StringComparison.Ordinal);
        Assert.AreNotEqual(withheld, before, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsInstanceOfType<SetChangePreviewResult>(
            JsonSerializer.Deserialize<ServiceResult>(before, FrameCodec.SerializerOptions), out var preview);
        Assert.IsFalse(preview.NamesWithheld);
    }

    [TestMethod]
    public void TheSessionACommandCameFrom_NeverCrossesTheWire()
    {
        // The session a command came from is the connection's gate's to say
        // (FR-WOR-007): it decides whose unlocked source a command may use, so
        // a frame that names one is not believed, and none is ever written.
        var stamped = new ListDirectoryCommand(new string('e', 64), null, Source: "0123456789abcdef")
        {
            SessionId = "somebody-else",
        };
        var frame = JsonSerializer.Serialize<ServiceCommand>(stamped, FrameCodec.SerializerOptions);
        Assert.DoesNotContain("somebody-else", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("session_id", frame, StringComparison.Ordinal);

        var forged = frame.Replace(
            "\"command\":\"list_directory\"", "\"command\":\"list_directory\",\"session_id\":\"somebody-else\"",
            StringComparison.Ordinal);
        Assert.AreNotEqual(frame, forged, "the forgery must have landed, or it proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<ServiceCommand>(forged, FrameCodec.SerializerOptions)!.SessionId);
    }

    [TestMethod]
    public void TheJobRowsRunStats_WireNamesAndPre122Defaults()
    {
        // Contract 1.22: the run's terminal numbers ride the job row. The
        // old frame is the modern one with the additions stripped, so the
        // fixture cannot drift from the real serialization.
        var modern = JsonSerializer.Serialize(
            new JobDescriptor(
                "job-1", new string('a', 32), FallbackPlan.Domain.Jobs.JobState.Complete, 1_000, 2_000,
                SnapshotId: new string('e', 64), Detail: "120 file(s), 100 unchanged",
                FilesSeen: 120, FilesDone: 118, FilesReused: 100, FilesFailed: 2,
                BytesSeen: 4_096_000, BytesStored: 512_000,
                TotalFiles: 120, TotalBytes: 4_096_000),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"files_done\":118", modern, StringComparison.Ordinal);
        Assert.Contains("\"files_reused\":100", modern, StringComparison.Ordinal);
        Assert.Contains("\"files_failed\":2", modern, StringComparison.Ordinal);
        Assert.Contains("\"bytes_stored\":512000", modern, StringComparison.Ordinal);
        Assert.Contains("\"total_files\":120", modern, StringComparison.Ordinal);

        var old = modern
            .Replace(",\"files_seen\":120", "", StringComparison.Ordinal)
            .Replace(",\"files_done\":118", "", StringComparison.Ordinal)
            .Replace(",\"files_reused\":100", "", StringComparison.Ordinal)
            .Replace(",\"files_failed\":2", "", StringComparison.Ordinal)
            .Replace(",\"bytes_seen\":4096000", "", StringComparison.Ordinal)
            .Replace(",\"bytes_stored\":512000", "", StringComparison.Ordinal)
            .Replace(",\"total_files\":120", "", StringComparison.Ordinal)
            .Replace(",\"total_bytes\":4096000", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        var parsed = JsonSerializer.Deserialize<JobDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(parsed.FilesDone);
        Assert.IsNull(parsed.BytesStored);
        Assert.IsNull(parsed.TotalFiles);
        Assert.AreEqual("job-1", parsed.Id);
    }

    [TestMethod]
    public void ListJobsLimit_WireNameAndPre122Default()
    {
        // Contract 1.22: `list_jobs` takes an optional bound, because the
        // journal grows for the life of the installation and FrameCodec caps
        // a frame at 8 MiB. Null keeps the old ask-for-everything meaning, so
        // an old client's frame — which never mentions the field — is
        // unchanged in behaviour.
        var modern = JsonSerializer.Serialize<ServiceCommand>(
            new ListJobsCommand(ActiveOnly: false, Limit: 200), FrameCodec.SerializerOptions);
        Assert.Contains("\"limit\":200", modern, StringComparison.Ordinal);

        var parsed = JsonSerializer.Deserialize<ServiceCommand>(
            """{ "command": "list_jobs", "active_only": false }""", FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<ListJobsCommand>(parsed, out var command);
        Assert.IsNull(command.Limit);
    }

    [TestMethod]
    public async Task TheDrillDownVerbs_RoundTripAcrossALocalConnection()
    {
        // Contract 1.22's two read verbs: the run diff and the failure
        // listing, typed end to end.
        var service = new FakeService
        {
            Respond = command => command switch
            {
                JobChangesCommand changes => new JobChangesResult(
                    "docs", new string('e', 64), BaselineSnapshotId: new string('b', 64),
                    BaselineCapturedAt: 5_000, Unchanged: 90,
                    New: new ChangeBucketDescriptor(3, ["fresh.txt"]),
                    Changed: new ChangeBucketDescriptor(2, ["edited.txt"]),
                    Removed: new ChangeBucketDescriptor(1, ["gone.txt"]),
                    SampleLimit: changes.SampleLimit ?? 20),
                _ => new JobFailuresResult(
                    "docs", new string('e', 64), Failures: 2,
                    [new CaptureFailureDescriptor("home/locked.db", "permission", "Access denied.")],
                    SampleLimit: 100),
            },
        };
        await using var listener = LocalServiceListener.Start(service, _state);
        await using var client = await LocalServiceClient.ConnectAsync(_state, "test", _timeout.Token);

        var diff = await client.ExecuteAsync(new JobChangesCommand("job-1", SampleLimit: 5), _timeout.Token);
        Assert.IsInstanceOfType<JobChangesResult>(diff, out var changes);
        Assert.AreEqual(90L, changes.Unchanged);
        Assert.AreEqual(3L, changes.New.Count);
        Assert.AreEqual(5, changes.SampleLimit);

        var failures = await client.ExecuteAsync(new JobFailuresCommand("job-1"), _timeout.Token);
        Assert.IsInstanceOfType<JobFailuresResult>(failures, out var listing);
        Assert.AreEqual(2L, listing.Failures);
        Assert.AreEqual("permission", Assert.ContainsSingle(listing.Sample).Reason);
    }

    [TestMethod]
    public void TheDrillDownVerbs_WireNamesAreThePublishedOnes()
    {
        var command = JsonSerializer.Serialize<ServiceCommand>(
            new JobChangesCommand("job-1", SampleLimit: 5), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"job_changes\"", command, StringComparison.Ordinal);
        Assert.Contains("\"sample_limit\":5", command, StringComparison.Ordinal);

        var result = JsonSerializer.Serialize<ServiceResult>(
            new JobChangesResult(
                "docs", new string('e', 64), null, null, 0,
                new ChangeBucketDescriptor(0, []), new ChangeBucketDescriptor(0, []),
                new ChangeBucketDescriptor(0, []), SampleLimit: 20),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"result\":\"job_changes\"", result, StringComparison.Ordinal);
        Assert.Contains("\"baseline_snapshot_id\":null", result, StringComparison.Ordinal);

        var failures = JsonSerializer.Serialize<ServiceResult>(
            new JobFailuresResult("docs", new string('e', 64), 0, [], SampleLimit: 100),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"result\":\"job_failures\"", failures, StringComparison.Ordinal);
        Assert.Contains("\"sample_limit\":100", failures, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheDirectShipFlag_WireNameAndPre123Default()
    {
        // Contract 1.23: the set descriptor carries the storage shape. Null
        // preserves — the semantics every field this surface adds shares —
        // so a pre-1.23 client's upsert cannot silently convert a set.
        var modern = JsonSerializer.Serialize<ServiceCommand>(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('a', 32), "docs", "/src", null, [], [], ["vault"], DirectShip: true)),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"direct_ship\":true", modern, StringComparison.Ordinal);

        var old = modern.Replace(",\"direct_ship\":true", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        var parsed = JsonSerializer.Deserialize<ServiceCommand>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<UpsertBackupSetCommand>(parsed, out var command);
        Assert.IsNull(command.Set.DirectShip);
    }

    [TestMethod]
    public void TheDestinationSettings_WireNamesAndPre144Default()
    {
        // Contract 1.44: the destination descriptor carries the transfer
        // limit and the drill cadence, both ways. Null preserves, as every
        // field this surface adds does, so a pre-1.44 client's save keeps
        // what the file says rather than clearing it.
        var modern = JsonSerializer.Serialize<ServiceCommand>(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('d', 32), "vault", "local-path", "/backups", null, null,
                TransferLimit: "2 MiB/s", DrillIntervalDays: 7)),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"transfer_limit\":\"2 MiB/s\"", modern, StringComparison.Ordinal);
        Assert.Contains("\"drill_interval_days\":7", modern, StringComparison.Ordinal);

        var old = modern
            .Replace(",\"transfer_limit\":\"2 MiB/s\"", "", StringComparison.Ordinal)
            .Replace(",\"drill_interval_days\":7", "", StringComparison.Ordinal);
        Assert.DoesNotContain("transfer_limit", old, StringComparison.Ordinal, "the strip must have removed the field");
        Assert.DoesNotContain("drill_interval_days", old, StringComparison.Ordinal, "the strip must have removed the field");

        var parsed = JsonSerializer.Deserialize<ServiceCommand>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<UpsertDestinationCommand>(parsed, out var command);
        Assert.IsNull(command.Destination.TransferLimit);
        Assert.IsNull(command.Destination.DrillIntervalDays);
    }

    [TestMethod]
    public void ADestinationsProofShare_WireNameAndPre194Default()
    {
        // Contract 1.94 (FR-VER-002, ADR-0199 Amendment 13): the destination
        // descriptor carries the most of a new backup's blobs one pass proves
        // there, both ways. Null preserves, as every setting on this
        // descriptor does, so a pre-1.94 client's save keeps what the file
        // says, and a pre-1.94 service's listing reads as the default.
        var modern = JsonSerializer.Serialize<ServiceCommand>(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('d', 32), "vault", "local-path", "/backups", null, null,
                NewBackupProofShare: 32)),
            FrameCodec.SerializerOptions);
        const string Field = ",\"new_backup_proof_share\":32";
        Assert.Contains(Field, modern, StringComparison.Ordinal);

        var old = modern.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        var parsed = JsonSerializer.Deserialize<ServiceCommand>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<UpsertDestinationCommand>(parsed, out var command);
        Assert.IsNull(command.Destination.NewBackupProofShare);
    }

    [TestMethod]
    public void ADestinationsRotationSample_WireNameAndPre196Default()
    {
        // Contract 1.96 (FR-VER-002, ADR-0035 Amendment 4): the destination
        // descriptor carries how many keys a pass's rotating sample asks about
        // there, both ways. Null preserves, so a pre-1.96 client's save keeps
        // what the file says, and a pre-1.96 service's listing reads as none
        // stated.
        var modern = JsonSerializer.Serialize<ServiceCommand>(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('d', 32), "vault", "local-path", "/backups", null, null,
                RotationSample: 48)),
            FrameCodec.SerializerOptions);
        const string Field = ",\"rotation_sample\":48";
        Assert.Contains(Field, modern, StringComparison.Ordinal);

        var old = modern.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        var parsed = JsonSerializer.Deserialize<ServiceCommand>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<UpsertDestinationCommand>(parsed, out var command);
        Assert.IsNull(command.Destination.RotationSample);
    }

    [TestMethod]
    public void TheBehindReason_WireNamesAndPre122Defaults()
    {
        // Contract 1.22: the status matrix carries the machine cause beside
        // the prose, and the set row carries the demotion's operand — the
        // last completed backup the destination is compared against.
        var json = JsonSerializer.Serialize<ServiceResult>(
            new StatusResult(
                "hub",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Degraded, null, []), NextRun: null,
                        [
                            new DestinationStatusDescriptor(
                                "local", "local-path", "behind", LastSuccessAt: 1_000, Detail: "a backup completed after this destination's last sync",
                                "same-machine", "unproven", Reason: "catching-up"),
                        ],
                        LastCompletedAt: 5_000),
                ],
                ObservedAt: 10_000,
                Notices: []),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"reason\":\"catching-up\"", json, StringComparison.Ordinal);
        Assert.Contains("\"last_completed_at\":5000", json, StringComparison.Ordinal);

        // A pre-1.22 frame that never mentions either parses to null.
        var row = JsonSerializer.Deserialize<DestinationStatusDescriptor>(
            """
            { "name": "vault", "kind": "local-path", "state": "behind",
              "last_success_at": 9000, "detail": null,
              "failure_domain": "same-machine", "verification": "unproven" }
            """,
            FrameCodec.SerializerOptions)!;
        Assert.IsNull(row.Reason);

        // The set row's old frame is the modern one with the addition
        // stripped, so the fixture cannot drift from the real serialization.
        var modernSet = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Degraded, null, []), NextRun: null, [],
                LastCompletedAt: 5_000),
            FrameCodec.SerializerOptions);
        var oldSet = modernSet.Replace(",\"last_completed_at\":5000", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modernSet, oldSet, "the strip must have removed the field, or the old frame proves nothing");

        var set = JsonSerializer.Deserialize<BackupSetStatusDescriptor>(oldSet, FrameCodec.SerializerOptions)!;
        Assert.IsNull(set.LastCompletedAt);
    }

    [TestMethod]
    public void TheBackgroundWindow_WireNamesAndPre139Default()
    {
        // Contract 1.39 (ADR-0069): the status surface says whether the
        // background window is open and when it next changes, so "why did
        // nothing run last night" is answerable without reading the
        // service's log. One nullable descriptor rather than three loose
        // fields, so a client tests "is there a window" once.
        var json = JsonSerializer.Serialize<ServiceResult>(
            new StatusResult(
                "hub",
                [],
                ObservedAt: 10_000,
                Notices: [],
                BackgroundWindow: new BackgroundWindowDescriptor("22:00-06:00", Open: false, ChangesAt: 20_000)),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"background_window\":", json, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"22:00-06:00\"", json, StringComparison.Ordinal);
        Assert.Contains("\"open\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"changes_at\":20000", json, StringComparison.Ordinal);

        // The old frame is the modern one with the addition stripped, so the
        // fixture cannot drift from the real serialization. A pre-1.39
        // service never mentions the field and a client reads that as "no
        // window" — the same thing a 1.39 service with none configured says,
        // and honestly so: both mean "draw no line".
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new StatusResult("hub", [], 10_000, [], new BackgroundWindowDescriptor("22:00-06:00", true, 20_000)),
            FrameCodec.SerializerOptions);
        var old = modern.Replace(
            ",\"background_window\":{\"text\":\"22:00-06:00\",\"open\":true,\"changes_at\":20000}",
            "",
            StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        var result = JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<StatusResult>(result, out var status);
        Assert.IsNull(status.BackgroundWindow);
    }

    [TestMethod]
    public void TheBackgroundLimits_WireNamesAndPre143Default()
    {
        // Contract 1.43 (NFR-PERF-013): the status surface says which byte
        // rates background work is held to — the source-read limit and each
        // destination's transfer limit — beside the window it already
        // reports, so "why is this sync so slow" is answerable without the
        // configuration file. Text for people, bytes a second for arithmetic.
        var json = JsonSerializer.Serialize<ServiceResult>(
            new StatusResult(
                "hub",
                [],
                ObservedAt: 10_000,
                Notices: [],
                BackgroundLimits: new BackgroundLimitsDescriptor(
                    new ByteRateDescriptor("40 MiB/s", 41_943_040),
                    [new DestinationTransferLimitDescriptor("friend", "2 MiB/s", 2_097_152)])),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"background_limits\":", json, StringComparison.Ordinal);
        Assert.Contains(
            "\"read_limit\":{\"text\":\"40 MiB/s\",\"bytes_per_second\":41943040}", json, StringComparison.Ordinal);
        Assert.Contains("\"transfer_limits\":[", json, StringComparison.Ordinal);
        Assert.Contains(
            "{\"destination_name\":\"friend\",\"text\":\"2 MiB/s\",\"bytes_per_second\":2097152}",
            json,
            StringComparison.Ordinal);

        // A pre-1.43 service never mentions the field, and a 1.43 service
        // with nothing limited sends none either: both mean "draw no line",
        // which is what a client does in both cases. The old frame is the
        // modern one with the addition stripped, so it cannot drift from the
        // real serialization.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new StatusResult(
                "hub", [], 10_000, [],
                BackgroundLimits: new BackgroundLimitsDescriptor(null, [new DestinationTransferLimitDescriptor("friend", "2 MiB/s", 2_097_152)])),
            FrameCodec.SerializerOptions);
        var start = modern.IndexOf(",\"background_limits\":", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, "the modern frame must carry the field");
        Assert.IsTrue(
            modern.EndsWith("],\"cpu_limit\":null}}", StringComparison.Ordinal),
            "the field must be the frame's last (its own last, since 1.97, the CPU limit)");
        var old = modern[..start] + "}";

        var result = JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<StatusResult>(result, out var status);
        Assert.IsNull(status.BackgroundLimits);
    }

    [TestMethod]
    public void TheBackgroundCpuLimit_WireNameAndPre197Default()
    {
        // Contract 1.97 (NFR-PERF-013, ADR-0200): the limits status reports
        // gain the CPU share background work is held to, as the configured
        // text and as the whole percentage of the machine's processors.
        var json = JsonSerializer.Serialize<ServiceResult>(
            new StatusResult(
                "hub", [], 10_000, [],
                BackgroundLimits: new BackgroundLimitsDescriptor(null, [], new CpuShareDescriptor("25%", 25))),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"cpu_limit\":{\"text\":\"25%\",\"percent\":25}", json, StringComparison.Ordinal);

        // A pre-1.97 service never mentions it: its limits are the byte rates
        // alone, and the old frame is the modern one with the field stripped.
        var start = json.IndexOf(",\"cpu_limit\":", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, "the modern frame must carry the field");
        Assert.IsTrue(json.EndsWith("}}}", StringComparison.Ordinal), "the field must be the descriptor's last");
        var old = json[..start] + "}}";

        var result = JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<StatusResult>(result, out var status);
        Assert.IsNotNull(status.BackgroundLimits);
        Assert.IsNull(status.BackgroundLimits.CpuLimit);
    }

    [TestMethod]
    public void TheAdoptedRetention_WireNameAndPre140Default()
    {
        // Contract 1.40 (FR-DR-006): the adoption answer says what the
        // re-declared set will now delete by, because the archive recorded it.
        var json = JsonSerializer.Serialize<ServiceResult>(
            AdoptedWithRetention(new RetentionPolicyDescriptor(KeepDaily: 7, MinGenerations: 3)),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"retention\":{\"keep_daily\":7,", json, StringComparison.Ordinal);
        Assert.Contains("\"min_generations\":3", json, StringComparison.Ordinal);

        // The old frame is the modern one with the addition stripped. A
        // pre-1.40 service never mentions the field, and a client reads that
        // as "the archive recorded none", which is what it could tell.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            AdoptedWithRetention(new RetentionPolicyDescriptor(KeepDaily: 7)), FrameCodec.SerializerOptions);
        var old = modern.Replace(
            ",\"retention\":{\"keep_daily\":7,\"keep_weekly\":null,\"keep_monthly\":null,"
                + "\"min_generations\":null,\"deferral_days\":null,\"keep_deleted_days\":null}",
            "",
            StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        var result = JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<ArchiveAdoptedResult>(result, out var adopted);
        Assert.IsNull(adopted.Retention);
    }

    [TestMethod]
    public void TheDeletedFileDuration_WireNameAndPre162Default()
    {
        // Contract 1.62 (FR-GC-014): a set's retention, and a destination's
        // override of it, say how long a file deleted from the sources stays
        // restorable.
        var modern = JsonSerializer.Serialize(
            new RetentionPolicyDescriptor(KeepDaily: 7, KeepDeletedDays: 90), FrameCodec.SerializerOptions);
        Assert.Contains("\"keep_deleted_days\":90", modern, StringComparison.Ordinal);

        // A pre-1.62 client never mentions it, and the service reads that as
        // null: keep what stands, because the client could not see the
        // duration to send it back.
        var old = modern.Replace(",\"keep_deleted_days\":90", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        var read = JsonSerializer.Deserialize<RetentionPolicyDescriptor>(old, FrameCodec.SerializerOptions);
        Assert.IsNotNull(read);
        Assert.IsNull(read.KeepDeletedDays);
        Assert.AreEqual(7, read.KeepDaily);
    }

    [TestMethod]
    public void ADeletedFileDurationOfZero_ClearsIt_AndAloneIsTheEmptyPolicy()
    {
        // Zero is how a 1.62 client clears the duration, since null already
        // means "keep what stands". A descriptor holding nothing else is
        // therefore still the explicit "no policy".
        Assert.IsTrue(new RetentionPolicyDescriptor(KeepDeletedDays: 0).IsEmpty);
        Assert.IsTrue(new RetentionPolicyDescriptor().IsEmpty);
        Assert.IsFalse(new RetentionPolicyDescriptor(KeepDeletedDays: 30).IsEmpty);
        Assert.IsFalse(new RetentionPolicyDescriptor(KeepDaily: 7, KeepDeletedDays: 0).IsEmpty);
    }

    private static ArchiveAdoptedResult AdoptedWithRetention(RetentionPolicyDescriptor retention) =>
        new(
            new string('a', 32), "docs", new string('c', 32), [new BackupRootDescriptor("/src")], [],
            "every 1h", [], [], 1, null, null,
            WriterIdentityResumed: true, AlreadyAdopted: false, Lines: [], Retention: retention);

    [TestMethod]
    public void TheCurrentFile_WireNameAndPre122Default()
    {
        // Contract 1.22: the live feed names the file being processed. A
        // pre-1.22 frame that never mentions it reads as null — the
        // counts-only feed every earlier client sent.
        var modern = JsonSerializer.Serialize(
            new FallbackPlan.Domain.Jobs.JobProgress(
                "job-1", FallbackPlan.Domain.Jobs.JobState.Publishing, 10, 4, 1, 0, 4096, 2048,
                TotalFiles: 500, TotalBytes: 1_000_000, CurrentFile: "docs/photos/img-001.jpg"),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"current_file\":\"docs/photos/img-001.jpg\"", modern, StringComparison.Ordinal);

        var old = modern.Replace(",\"current_file\":\"docs/photos/img-001.jpg\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        var parsed = JsonSerializer.Deserialize<FallbackPlan.Domain.Jobs.JobProgress>(
            old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(parsed.CurrentFile);
    }

    [TestMethod]
    public void TheSessionCarryingWatch_WireNameAndPre120Default()
    {
        // The watch frame's session (contract 1.20): named on the bytes,
        // and a pre-1.20 frame that never mentions it reads as null — the
        // anonymous watch every earlier client sent.
        var modern = JsonSerializer.Serialize<WireFrame>(new WatchFrame("abc123"), FrameCodec.SerializerOptions);
        Assert.Contains("\"session\":\"abc123\"", modern, StringComparison.Ordinal);

        var old = modern.Replace(",\"session\":\"abc123\"", "", StringComparison.Ordinal)
            .Replace("\"session\":\"abc123\",", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        var frame = JsonSerializer.Deserialize<WireFrame>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<WatchFrame>(frame, out var watch);
        Assert.IsNull(watch.Session);
    }

    [TestMethod]
    public void TheDerivationParameters_WireNamesAndPre128Defaults()
    {
        // Contract 1.28: describe_service carries the installation's public
        // derivation parameters — what a client holding the passphrase
        // derives a restore grant from without holding an archive.
        var modern = JsonSerializer.Serialize(
            new ServiceDescriptionResult(
                "1.28", "test", "machine", "/state", false, 0,
                KdfSalt: "000102030405060708090a0b0c0d0e0f", KdfMemoryKib: 65536, KdfIterations: 3,
                KdfParallelism: 4, SealingPublicKey: new string('9', 64)),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"kdf_salt\":\"000102030405060708090a0b0c0d0e0f\"", modern, StringComparison.Ordinal);
        Assert.Contains("\"kdf_memory_kib\":65536", modern, StringComparison.Ordinal);
        Assert.Contains("\"kdf_iterations\":3", modern, StringComparison.Ordinal);
        Assert.Contains("\"kdf_parallelism\":4", modern, StringComparison.Ordinal);
        Assert.Contains("\"sealing_public_key\":\"" + new string('9', 64) + "\"", modern, StringComparison.Ordinal);

        // A pre-1.28 frame carries none of them, which a client reads as
        // "not published" — the same as a service not yet set up.
        var old = modern
            .Replace(",\"kdf_salt\":\"000102030405060708090a0b0c0d0e0f\"", "", StringComparison.Ordinal)
            .Replace(",\"kdf_memory_kib\":65536", "", StringComparison.Ordinal)
            .Replace(",\"kdf_iterations\":3", "", StringComparison.Ordinal)
            .Replace(",\"kdf_parallelism\":4", "", StringComparison.Ordinal)
            .Replace(",\"sealing_public_key\":\"" + new string('9', 64) + "\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        var row = JsonSerializer.Deserialize<ServiceDescriptionResult>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(row.KdfSalt);
        Assert.IsNull(row.KdfMemoryKib);
        Assert.IsNull(row.KdfIterations);
        Assert.IsNull(row.KdfParallelism);
        Assert.IsNull(row.SealingPublicKey);
    }

    [TestMethod]
    public void TheVerificationTiers_WireNamesAndPre132Defaults()
    {
        // Contract 1.32: which proof the last verification rested on — a
        // record's tag opened at the destination, or the whole sealed blob
        // hashed against the digest the writer signed.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null,
                "other-drive", "proven", VerifiedSealed: 5, VerifiedDigest: 2, VerifiedChunk: 3),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"verified_sealed\":5", modern, StringComparison.Ordinal);
        Assert.Contains("\"verified_digest\":2", modern, StringComparison.Ordinal);

        // Contract 1.34: the chunk tier, counted apart from the digest tier
        // because it samples the blob where the digest reads all of it.
        Assert.Contains("\"verified_chunk\":3", modern, StringComparison.Ordinal);

        // A pre-1.32 frame carries none of them and reads as zero of each:
        // the coverage the row always had, with no claim about which tier.
        var old = modern
            .Replace(",\"verified_sealed\":5", "", StringComparison.Ordinal)
            .Replace(",\"verified_digest\":2", "", StringComparison.Ordinal)
            .Replace(",\"verified_chunk\":3", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        var row = JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.AreEqual(0, row.VerifiedSealed);
        Assert.AreEqual(0, row.VerifiedDigest);
        Assert.AreEqual(0, row.VerifiedChunk);
        Assert.AreEqual("proven", row.Verification);
    }

    [TestMethod]
    public void WhatIsHeldOnlyInAnArchivalTier_WireNameAndPre165Default()
    {
        // Contract 1.65 (FR-RST-003): a plan names the paths every copy holds
        // only in an archival tier, apart from those whose objects are gone.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new RestorePlanResult(2, 9_000, [], ArchivedObjects: ["docs/a.txt"]),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"archived_objects\":[\"docs/a.txt\"]", modern, StringComparison.Ordinal);

        // A pre-1.65 service's plan carries none, and reads as naming none.
        var old = modern.Replace(",\"archived_objects\":[\"docs/a.txt\"]", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        Assert.IsInstanceOfType<RestorePlanResult>(
            JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions), out var read);
        Assert.IsNull(read.ArchivedObjects);
    }

    [TestMethod]
    public void TheEarlierVersions_WireNamesAndPre185Default()
    {
        // Contract 1.85 (FR-RST-003, ADR-0194): a plan names each file whose
        // version is one backed up before, standing in for one its backup
        // could not fetch, with what the backup said of it.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new RestorePlanResult(2, 9_000, [], EarlierVersions: [new EarlierVersionDescriptor("docs/a.docx", "timed out")]),
            FrameCodec.SerializerOptions);

        // Each with what 1.121 adds of it, which this plan does not say.
        const string Field = ",\"earlier_versions\":[{\"path\":\"docs/a.docx\",\"detail\":\"timed out\",\"said\":null,\"folder\":null}]";
        Assert.Contains(Field, modern, StringComparison.Ordinal);

        // A pre-1.85 service's plan carries none, and reads as naming none.
        var old = modern.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        Assert.IsInstanceOfType<RestorePlanResult>(
            JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions), out var read);
        Assert.IsNull(read.EarlierVersions);
    }

    [TestMethod]
    public void TheEarlierVersionsRestored_WireNamesAndPre187Default()
    {
        // Contract 1.87 (FR-RST-004, ADR-0194 Amendment 1): a run says how
        // many files it restored as the version backed up before, and at most
        // twenty of them with what the backup said of each.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(2, 0, "/out", "complete", EarlierVersions: 1, EarlierVersionsSample: ["docs/a.docx — timed out"]),
            FrameCodec.SerializerOptions);

        const string Count = ",\"earlier_versions\":1";
        const string Sample = ",\"earlier_versions_sample\":[\"docs/a.docx \\u2014 timed out\"]";
        Assert.Contains(Count, modern, StringComparison.Ordinal);
        Assert.Contains(Sample, modern, StringComparison.Ordinal);

        // A pre-1.87 service's result carries neither, and reads as none.
        var old = modern.Replace(Count, "", StringComparison.Ordinal).Replace(Sample, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual(0, read.EarlierVersions);
        Assert.IsNull(read.EarlierVersionsSample);
    }

    [TestMethod]
    public void WhatAClosedCircuitPassedOver_WireNameAndPre166Default()
    {
        // Contract 1.66 (FR-VER-003, ADR-0106): a sweep says how many blobs
        // the circuit that last closed passed over because the store holds
        // them only in an archival tier.
        var modern = JsonSerializer.Serialize(
            new DeepSweepDescriptor(IntervalDays: 30, CircuitClosedAt: 5_000, CircuitArchived: 3),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"circuit_archived\":3", modern, StringComparison.Ordinal);

        // A pre-1.66 service sends none, and its circuit reads as having
        // passed over nothing.
        var old = modern.Replace(",\"circuit_archived\":3", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.AreEqual(0, JsonSerializer.Deserialize<DeepSweepDescriptor>(old, FrameCodec.SerializerOptions)!.CircuitArchived);
    }

    [TestMethod]
    public void WhatAStoreArchivedOfTheReplicasMetadata_WireNamesAndPre170Default()
    {
        // Contract 1.70 (FR-DEST-020, ADR-0112): the replica's object a store
        // holds only in an archival tier, without which nothing restores from
        // there, and since when.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "cloud", "s3", "in-sync", null, null, "offsite", "proven",
                ArchivedMetadata: "repository-format", ArchivedMetadataSince: 8_000),
            FrameCodec.SerializerOptions);

        const string Wire = ",\"archived_metadata\":\"repository-format\",\"archived_metadata_since\":8000";
        Assert.Contains(Wire, modern, StringComparison.Ordinal);

        // A pre-1.70 service names none, and its replica reads as open.
        var old = modern.Replace(Wire, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");
        var read = JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(read.ArchivedMetadata);
        Assert.IsNull(read.ArchivedMetadataSince);
    }

    [TestMethod]
    public void WhereANewBackupsProofStands_WireNamesAndPre191Default()
    {
        // Contract 1.91 (FR-VER-003, ADR-0199 Amendment 2): a destination's
        // row names the backup it was last proven through, and the backup
        // whose proof is under way with how many of its blobs are proven and
        // how many are left.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", null, null, "independent", "proven",
                NewBackupProof: new NewBackupProofDescriptor(
                    ProvenSnapshotId: "0a", ProvenCapturedAt: 1_000,
                    ProvingSnapshotId: "0b", ProvingCapturedAt: 2_000, BlobsProven: 3, BlobsLeft: 7)),
            FrameCodec.SerializerOptions);

        // 1.92 added failed_blob and 1.95 passes_left, null here (see the
        // tests below).
        const string Wire = ",\"new_backup_proof\":{\"proven_snapshot_id\":\"0a\",\"proven_captured_at\":1000,"
            + "\"proving_snapshot_id\":\"0b\",\"proving_captured_at\":2000,\"blobs_proven\":3,\"blobs_left\":7,"
            + "\"failed_blob\":null,\"passes_left\":null}";
        Assert.Contains(Wire, modern, StringComparison.Ordinal);

        // A pre-1.91 service says nothing of it, and a client draws nothing,
        // never a destination proven through no backup.
        var old = modern.Replace(Wire, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!.NewBackupProof);
    }

    [TestMethod]
    public void TheBlobThatFailedABackupsProof_WireNameAndPre192Default()
    {
        // Contract 1.92 (FR-VER-005, ADR-0199 Amendment 4): the blob of the
        // backup under proof that did not prove at the last pass that asked.
        var modern = JsonSerializer.Serialize(
            new NewBackupProofDescriptor(
                ProvenSnapshotId: "0a", ProvenCapturedAt: 1_000, ProvingSnapshotId: "0b", ProvingCapturedAt: 2_000,
                BlobsProven: 3, BlobsLeft: 7, FailedBlob: "blobs/data/a/x"),
            FrameCodec.SerializerOptions);

        const string Wire = ",\"failed_blob\":\"blobs/data/a/x\"";
        Assert.Contains(Wire, modern, StringComparison.Ordinal);

        // A pre-1.92 service names none, and the proof reads as under way.
        var old = modern.Replace(Wire, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<NewBackupProofDescriptor>(old, FrameCodec.SerializerOptions)!.FailedBlob);
    }

    [TestMethod]
    public void ThePassesAProofStillNeeds_WireNameAndPre195Default()
    {
        // Contract 1.95 (FR-VER-003, ADR-0199 Amendment 14): at least how
        // many more passes a proof under way needs at the destination's share.
        var modern = JsonSerializer.Serialize(
            new NewBackupProofDescriptor(
                ProvenSnapshotId: "0a", ProvenCapturedAt: 1_000, ProvingSnapshotId: "0b", ProvingCapturedAt: 2_000,
                BlobsProven: 3, BlobsLeft: 7, PassesLeft: 4),
            FrameCodec.SerializerOptions);

        const string Wire = ",\"passes_left\":4";
        Assert.Contains(Wire, modern, StringComparison.Ordinal);

        // A pre-1.95 service counts none, and a client says nothing of them.
        var old = modern.Replace(Wire, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<NewBackupProofDescriptor>(old, FrameCodec.SerializerOptions)!.PassesLeft);
    }

    [TestMethod]
    public void ABackupNotProvenWhereAPlanReadsIt_WireNamesAndPre193Default()
    {
        // Contract 1.93 (FR-RST-003, ADR-0199 Amendment 6): a plan read
        // through a destination names it where the backup it restores is not
        // proven there, with where that destination's proof stands.
        var modern = JsonSerializer.Serialize(
            new RestorePlanResult(
                2, 9_000, [],
                NotProvenAt: new NotProvenAtDescriptor(
                    "vault",
                    new NewBackupProofDescriptor(
                        ProvenSnapshotId: "0a", ProvenCapturedAt: 1_000, ProvingSnapshotId: "0b", ProvingCapturedAt: 2_000,
                        BlobsProven: 3, BlobsLeft: 7))),
            FrameCodec.SerializerOptions);

        const string Field = ",\"not_proven_at\":{\"destination\":\"vault\",\"proof\":{\"proven_snapshot_id\":\"0a\","
            + "\"proven_captured_at\":1000,\"proving_snapshot_id\":\"0b\",\"proving_captured_at\":2000,"
            + "\"blobs_proven\":3,\"blobs_left\":7,\"failed_blob\":null,\"passes_left\":null}}";
        Assert.Contains(Field, modern, StringComparison.Ordinal);

        // A pre-1.93 service says nothing of it, and a client warns of
        // nothing: never a backup called unproven on no word of the service.
        var old = modern.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<RestorePlanResult>(old, FrameCodec.SerializerOptions)!.NotProvenAt);
    }

    [TestMethod]
    public void WhatAStoreWasAsked_WireNamesAndPre169Default()
    {
        // Contract 1.69 (FR-DEST-019, ADR-0111): a cloud destination's row
        // says what its store was sent over the window a bill is read in.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "cloud", "s3", "synced", null, null, "offsite", "unverified",
                Requests: new StoreRequestsDescriptor(
                    Days: 30, Puts: 1, Gets: 2, Heads: 3, Lists: 4, Deletes: 5, BytesSent: 600, BytesReceived: 700,
                    Since: 8_000)),
            FrameCodec.SerializerOptions);

        const string Wire = ",\"requests\":{\"days\":30,\"puts\":1,\"gets\":2,\"heads\":3,\"lists\":4,\"deletes\":5,"
            + "\"bytes_sent\":600,\"bytes_received\":700,\"since\":8000}";
        Assert.Contains(Wire, modern, StringComparison.Ordinal);

        // A pre-1.69 service, or a destination no store bills by the request,
        // carries none, and reads as nothing counted, never as nothing asked.
        var old = modern.Replace(Wire, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!.Requests);
    }

    [TestMethod]
    public void WhatARestoreReads_WireNameAndPre164Default()
    {
        // Contract 1.64 (FR-RST-003): a plan says what its run reads from
        // where it restores from, beside what it writes.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new RestorePlanResult(2, 9_000, [], WriteBytes: 4_096, ReadBytes: 3_000),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"read_bytes\":3000", modern, StringComparison.Ordinal);

        // A pre-1.64 service's plan carries none, and reads as unknown, never
        // as nothing to read.
        var old = modern.Replace(",\"read_bytes\":3000", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        Assert.IsInstanceOfType<RestorePlanResult>(
            JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions), out var read);
        Assert.IsNull(read.ReadBytes);
        Assert.AreEqual(4_096L, read.WriteBytes);
    }

    [TestMethod]
    public void ASetsStatus_CarriesNoStagingSweep_AndReadsPastOneFromAPre1111Service()
    {
        // Contract 1.111 (ADR-0233 Amendment 14): no set has a staging
        // archive to sweep, so a set's status carries no staging sweep, not
        // even as a null.
        var modern = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: []),
            FrameCodec.SerializerOptions);

        Assert.DoesNotContain("staging_sweep", modern, StringComparison.Ordinal);

        // A service from 1.63 to 1.110 still sends one for a staging set, and
        // a client reads past it.
        var old = "{\"staging_sweep\":{\"interval_days\":7,\"circuit_closed_at\":5000,\"read_this_circuit\":0,"
            + "\"last_read_at\":6000,\"stalls\":0,\"stalled_on\":null,\"circuit_archived\":0}," + modern[1..];

        var read = JsonSerializer.Deserialize<BackupSetStatusDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.AreEqual("docs", read.SetName);
        Assert.AreEqual(ProtectionState.Protected, read.Status.State);
    }

    [TestMethod]
    public void ADraftsFullWalk_WireNameAndPre1100Default()
    {
        // Contract 1.100 (ADR-0189 Amendment 4): a draft carries its full
        // walk, so the service can name a defect in it before the save.
        var draft = JsonSerializer.Serialize(
            new ValidateSetDraftCommand("every 4h", [], [], FullWalk: "daily at 02:00"),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"full_walk\":\"daily at 02:00\"", draft, StringComparison.Ordinal);

        // A pre-1.100 client's draft names none, which asks nothing of it.
        var old = draft.Replace(",\"full_walk\":\"daily at 02:00\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(draft, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<ValidateSetDraftCommand>(old, FrameCodec.SerializerOptions)!.FullWalk);
    }

    [TestMethod]
    public void TheFullWalk_WireNamesAndPre182Default()
    {
        // Contract 1.82 (ADR-0189): a set says when it is walked in full, and
        // its status says when it last was.
        var set = JsonSerializer.Serialize(
            new BackupSetDescriptor("a", "docs", "/data", null, [], [], ["vault"], FullWalk: "daily at 02:00"),
            FrameCodec.SerializerOptions);
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                LastFullWalkAt: 5_000),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"full_walk\":\"daily at 02:00\"", set, StringComparison.Ordinal);
        Assert.Contains("\"last_full_walk_at\":5000", status, StringComparison.Ordinal);

        // A pre-1.82 frame says nothing of either: on an upsert that keeps the
        // set's full walk, and on a status it reads as none reported.
        var oldSet = set.Replace(",\"full_walk\":\"daily at 02:00\"", "", StringComparison.Ordinal);
        var oldStatus = status.Replace(",\"last_full_walk_at\":5000", "", StringComparison.Ordinal);
        Assert.AreNotEqual(set, oldSet, "the strip must have removed the field, or the old frame proves nothing");
        Assert.AreNotEqual(status, oldStatus, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetDescriptor>(oldSet, FrameCodec.SerializerOptions)!.FullWalk);
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetStatusDescriptor>(oldStatus, FrameCodec.SerializerOptions)!.LastFullWalkAt);
    }

    [TestMethod]
    public void AFullWalkAskedFor_WireNameAndPre1112Default()
    {
        // Contract 1.112 (ADR-0189 Amendment 6): a backup asked for may walk
        // every folder without the full backup's re-reading.
        var command = JsonSerializer.Serialize<ServiceCommand>(
            new RunBackupCommand("docs", Full: false, WalkInFull: true), FrameCodec.SerializerOptions);

        Assert.Contains("\"command\":\"run_backup\"", command, StringComparison.Ordinal);
        Assert.Contains("\"walk_in_full\":true", command, StringComparison.Ordinal);

        // A pre-1.112 client sends none, which lets the change journal say.
        var old = command.Replace(",\"walk_in_full\":true", "", StringComparison.Ordinal);
        Assert.AreNotEqual(command, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsInstanceOfType<RunBackupCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(old, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("docs", read.SetName);
        Assert.IsFalse(read.Full);
        Assert.IsFalse(read.WalkInFull);
    }

    [TestMethod]
    public void TheNextFullWalk_WireNameAndPre199Default()
    {
        // Contract 1.99 (ADR-0189 Amendment 2): a set's status says when its
        // next full walk falls due.
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                LastFullWalkAt: 5_000, NextFullWalkAt: 86_405_000),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"next_full_walk_at\":86405000", status, StringComparison.Ordinal);

        // A pre-1.99 frame says nothing of it, which reads as none reported.
        var oldStatus = status.Replace(",\"next_full_walk_at\":86405000", "", StringComparison.Ordinal);
        Assert.AreNotEqual(status, oldStatus, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetStatusDescriptor>(oldStatus, FrameCodec.SerializerOptions)!.NextFullWalkAt);
    }

    [TestMethod]
    public void TheChangesWaiting_WireNamesAndPre183Default()
    {
        // Contract 1.83 (ADR-0192): a set's status says how many changed files
        // its next backup will take, or why it will walk in full.
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                PendingChanges: new PendingChangesDescriptor(Files: null, WalksInFullBecause: "its full walk is due", CountedAt: 5_000)),
            FrameCodec.SerializerOptions);

        Assert.Contains(
            "\"pending_changes\":{\"files\":null,\"walks_in_full_because\":\"its full walk is due\",\"counted_at\":5000,",
            status,
            StringComparison.Ordinal);

        // A pre-1.83 frame says nothing: none counted.
        var old = status.Replace(
            ",\"pending_changes\":{\"files\":null,\"walks_in_full_because\":\"its full walk is due\",\"counted_at\":5000,\"files_to_fetch\":null,\"bytes_to_fetch\":null}",
            "",
            StringComparison.Ordinal);
        Assert.AreNotEqual(status, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetStatusDescriptor>(old, FrameCodec.SerializerOptions)!.PendingChanges);
    }

    [TestMethod]
    public void TheNotFetched_WireNamesAndPre184Default()
    {
        // Contract 1.84 (ADR-0193): a set's status says which online-only
        // files its last backup could not fetch, and since when.
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                NotFetched: new NotFetchedDescriptor(Files: 3, KeptEarlier: 2, Since: 5_000, Path: "docs/a.docx", Reason: "timed out")),
            FrameCodec.SerializerOptions);

        Assert.Contains(
            ",\"not_fetched\":{\"files\":3,\"kept_earlier\":2,\"since\":5000,\"path\":\"docs/a.docx\",\"reason\":\"timed out\",",
            status,
            StringComparison.Ordinal);

        // A pre-1.84 frame says nothing: none missed.
        var old = status.Replace(
            ",\"not_fetched\":{\"files\":3,\"kept_earlier\":2,\"since\":5000,\"path\":\"docs/a.docx\",\"reason\":\"timed out\","
                + "\"folders\":null,\"folders_kept_earlier\":null,\"listing\":null}",
            "",
            StringComparison.Ordinal);
        Assert.AreNotEqual(status, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetStatusDescriptor>(old, FrameCodec.SerializerOptions)!.NotFetched);
    }

    [TestMethod]
    public void TheFoldersNotListed_WireNamesAndPre190Default()
    {
        // Contract 1.90 (ADR-0193 Amendment 3): of what a set's last backup
        // missed, how many folders it could not list, how many of them kept
        // what was backed up before, and whether the failure named was a
        // folder's listing rather than a file's fetch.
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                NotFetched: new NotFetchedDescriptor(
                    Files: 0, KeptEarlier: 0, Since: 5_000, Path: "docs/drive", Reason: "timed out",
                    Folders: 2, FoldersKeptEarlier: 1, Listing: true)),
            FrameCodec.SerializerOptions);

        const string Field = ",\"folders\":2,\"folders_kept_earlier\":1,\"listing\":true";
        Assert.Contains(Field, status, StringComparison.Ordinal);

        // A pre-1.90 frame says nothing of folders.
        var old = status.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(status, old, "the strip must have removed the fields, or the old frame proves nothing");
        var read = JsonSerializer.Deserialize<BackupSetStatusDescriptor>(old, FrameCodec.SerializerOptions)!.NotFetched!;
        Assert.IsNull(read.Folders);
        Assert.IsNull(read.FoldersKeptEarlier);
        Assert.IsNull(read.Listing);
    }

    [TestMethod]
    public void TheChangesToFetch_WireNamesAndPre186Default()
    {
        // Contract 1.86 (ADR-0192 Amendment 2): of the changed files the next
        // backup will take, how many are online-only and must be fetched from
        // their provider, and their bytes.
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                PendingChanges: new PendingChangesDescriptor(Files: 12, WalksInFullBecause: null, CountedAt: 5_000, FilesToFetch: 3, BytesToFetch: 2_048)),
            FrameCodec.SerializerOptions);

        const string Field = ",\"files_to_fetch\":3,\"bytes_to_fetch\":2048";
        Assert.Contains(Field, status, StringComparison.Ordinal);

        // A pre-1.86 frame says nothing of them: not counted.
        var old = status.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(status, old, "the strip must have removed the fields, or the old frame proves nothing");
        var read = JsonSerializer.Deserialize<BackupSetStatusDescriptor>(old, FrameCodec.SerializerOptions)!.PendingChanges!;
        Assert.IsNull(read.FilesToFetch);
        Assert.IsNull(read.BytesToFetch);
    }

    [TestMethod]
    public void LeavingOnlineOnlyFiles_WireNamesAndPre189Default()
    {
        // Contract 1.89 (ADR-0195): a set may leave its online-only files to
        // their cloud provider, and its status says that it does.
        var set = JsonSerializer.Serialize(
            new BackupSetDescriptor("a", "docs", "/data", null, [], [], ["vault"], LeaveOnlineOnly: true),
            FrameCodec.SerializerOptions);
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                LeavesOnlineOnly: true),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"leave_online_only\":true", set, StringComparison.Ordinal);
        Assert.Contains("\"leaves_online_only\":true", status, StringComparison.Ordinal);

        // A pre-1.89 frame says nothing of either: on an upsert that keeps
        // what the set has, and on a status it reads as a set that fetches
        // them.
        var oldSet = set.Replace(",\"leave_online_only\":true", "", StringComparison.Ordinal);
        var oldStatus = status.Replace(",\"leaves_online_only\":true", "", StringComparison.Ordinal);
        Assert.AreNotEqual(set, oldSet, "the strip must have removed the field, or the old frame proves nothing");
        Assert.AreNotEqual(status, oldStatus, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetDescriptor>(oldSet, FrameCodec.SerializerOptions)!.LeaveOnlineOnly);
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetStatusDescriptor>(oldStatus, FrameCodec.SerializerOptions)!.LeavesOnlineOnly);
    }

    [TestMethod]
    public void TheDeepSweep_WireNamesAndPre146Default()
    {
        // Contract 1.46 (ADR-0035 Amendment 3): each destination row carries
        // its deep sweep — when a circuit last closed, how far the one under
        // way has read, whether it has stopped, and how often it runs.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null,
                "other-drive", "proven",
                DeepSweep: new DeepSweepDescriptor(
                    IntervalDays: 7, CircuitClosedAt: 5_000, ReadThisCircuit: 12, LastReadAt: 6_000,
                    Stalls: 2, StalledOn: "blobs/data/ab/abcdef")),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"deep_sweep\":{", modern, StringComparison.Ordinal);
        Assert.Contains("\"interval_days\":7", modern, StringComparison.Ordinal);
        Assert.Contains("\"circuit_closed_at\":5000", modern, StringComparison.Ordinal);
        Assert.Contains("\"read_this_circuit\":12", modern, StringComparison.Ordinal);
        Assert.Contains("\"last_read_at\":6000", modern, StringComparison.Ordinal);
        Assert.Contains("\"stalls\":2", modern, StringComparison.Ordinal);
        Assert.Contains("\"stalled_on\":\"blobs/data/ab/abcdef\"", modern, StringComparison.Ordinal);

        var read = JsonSerializer.Deserialize<DestinationStatusDescriptor>(modern, FrameCodec.SerializerOptions)!;
        Assert.AreEqual(5_000UL, read.DeepSweep!.CircuitClosedAt);
        Assert.AreEqual(12, read.DeepSweep.ReadThisCircuit);

        // A destination only a person's request reads in full has a sweep
        // with no interval — which is not a destination nothing can read in
        // full: that one has no sweep at all.
        var manual = JsonSerializer.Deserialize<DestinationStatusDescriptor>(
            JsonSerializer.Serialize(
                new DestinationStatusDescriptor(
                    "friend", "peer", "in-sync", LastSuccessAt: 1_000, Detail: null, "other-site", "proven",
                    DeepSweep: new DeepSweepDescriptor(IntervalDays: null, CircuitClosedAt: null)),
                FrameCodec.SerializerOptions),
            FrameCodec.SerializerOptions)!;
        Assert.IsNotNull(manual.DeepSweep);
        Assert.IsNull(manual.DeepSweep.IntervalDays);
        Assert.AreEqual(0, manual.DeepSweep.Stalls);

        // A pre-1.46 frame carries no sweep and reads as none reported, never
        // as a sweep that has not run.
        var unswept = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null, "other-drive", "proven"),
            FrameCodec.SerializerOptions);
        var old = unswept.Replace(",\"deep_sweep\":null", "", StringComparison.Ordinal);
        Assert.AreNotEqual(unswept, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!.DeepSweep);
    }

    [TestMethod]
    public void TheObservedClockSkew_WireNameAndPre147Default()
    {
        // Contract 1.47 (ADR-0077): a snapshot carries the skew its capture
        // observed — a reference's clock minus the capturing machine's, so a
        // positive value is a clock that was behind its peer.
        var modern = JsonSerializer.Serialize(
            new SnapshotDescriptor(
                new string('e', 32), new string('a', 32), 42UL, 1, 3, ObservedClockSkewMs: 10_800_000),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"observed_clock_skew_ms\":10800000", modern, StringComparison.Ordinal);
        Assert.AreEqual(
            10_800_000L,
            JsonSerializer.Deserialize<SnapshotDescriptor>(modern, FrameCodec.SerializerOptions)!.ObservedClockSkewMs);

        // A clock ahead of its peer is the negative half, and a clock in step
        // is a zero that must survive as a zero.
        foreach (var skew in new long[] { -90_000, 0 })
        {
            var read = JsonSerializer.Deserialize<SnapshotDescriptor>(
                JsonSerializer.Serialize(
                    new SnapshotDescriptor(new string('e', 32), new string('a', 32), 42UL, 1, 3, ObservedClockSkewMs: skew),
                    FrameCodec.SerializerOptions),
                FrameCodec.SerializerOptions)!;
            Assert.AreEqual(skew, read.ObservedClockSkewMs);
        }

        // A capture with no reference, and a pre-1.47 service, both read as
        // no reading at all — never as a clock in step.
        var unobserved = JsonSerializer.Serialize(
            new SnapshotDescriptor(new string('e', 32), new string('a', 32), 42UL, 1, 3),
            FrameCodec.SerializerOptions);
        Assert.IsNull(JsonSerializer.Deserialize<SnapshotDescriptor>(unobserved, FrameCodec.SerializerOptions)!.ObservedClockSkewMs);
        var old = unobserved.Replace(",\"observed_clock_skew_ms\":null", "", StringComparison.Ordinal);
        Assert.AreNotEqual(unobserved, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<SnapshotDescriptor>(old, FrameCodec.SerializerOptions)!.ObservedClockSkewMs);
    }

    [TestMethod]
    public void TheImplausibleCaptureTime_WireNameValuesAndPre148Default()
    {
        // Contract 1.48 (ADR-0078): a snapshot whose capture time does not fit
        // the order its writer published it in says which way it is out of
        // step. "behind" is dated before snapshots published ahead of it, and
        // "ahead" after snapshots published after it.
        foreach (var direction in new[] { "behind", "ahead" })
        {
            var modern = JsonSerializer.Serialize(
                new SnapshotDescriptor(
                    new string('e', 32), new string('a', 32), 42UL, 1, 3, ImplausibleCaptureTime: direction),
                FrameCodec.SerializerOptions);

            Assert.Contains($"\"implausible_capture_time\":\"{direction}\"", modern, StringComparison.Ordinal);
            Assert.AreEqual(
                direction,
                JsonSerializer.Deserialize<SnapshotDescriptor>(modern, FrameCodec.SerializerOptions)!.ImplausibleCaptureTime);
        }

        // A capture that fits, and a pre-1.48 service, both read as nothing to
        // report. Neither is read as a capture found plausible.
        var plausible = JsonSerializer.Serialize(
            new SnapshotDescriptor(new string('e', 32), new string('a', 32), 42UL, 1, 3),
            FrameCodec.SerializerOptions);
        Assert.IsNull(JsonSerializer.Deserialize<SnapshotDescriptor>(plausible, FrameCodec.SerializerOptions)!.ImplausibleCaptureTime);
        var old = plausible.Replace(",\"implausible_capture_time\":null", "", StringComparison.Ordinal);
        Assert.AreNotEqual(plausible, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<SnapshotDescriptor>(old, FrameCodec.SerializerOptions)!.ImplausibleCaptureTime);
    }

    [TestMethod]
    public void TheDrillsRead_WireNameAndPre1108Default()
    {
        // Contract 1.108 (FR-DRL-002, ADR-0054 Amendment 8): what the last
        // drill's restores read from the replica, as the pair's row keeps it.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null,
                "other-drive", "verified", DrilledAt: 7_000, DrillFiles: 3, DrillReadBytes: 1_863),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"drill_read_bytes\":1863", modern, StringComparison.Ordinal);

        var old = modern.Replace(",\"drill_read_bytes\":1863", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!.DrillReadBytes,
            "a pre-1.108 service says nothing of what a drill read, which is not nothing read");
    }

    [TestMethod]
    public void TheDrillsSealedContent_WireNameAndPre1116Default()
    {
        // Contract 1.116 (FR-DRL-002, ADR-0054 Amendment 13): whether the
        // last drill's stated limit is the sealed content, so a client tells
        // it from any other limit without reading the limit's words. A
        // pre-1.116 service says nothing of it, and a client reads its words.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null,
                "other-drive", "verified", DrilledAt: 7_000, DrillFiles: 3, DrillLimit: "contenu scellé.",
                DrillContentSealed: true),
            FrameCodec.SerializerOptions);

        const string Field = ",\"drill_content_sealed\":true";
        Assert.Contains(Field, modern, StringComparison.Ordinal);

        var old = modern.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!.DrillContentSealed);
        Assert.IsFalse(JsonSerializer.Deserialize<DestinationStatusDescriptor>(
            modern.Replace(Field, ",\"drill_content_sealed\":false", StringComparison.Ordinal), FrameCodec.SerializerOptions)!.DrillContentSealed);
    }

    [TestMethod]
    public void ASkippedRun_CrossesAsAStateOfItsOwn()
    {
        // Contract 1.109 (FR-DEST-015, ADR-0233 §3): a scheduled run that
        // could reach none of its set's destinations is skipped, a job state
        // of its own. A person's run is never skipped, so a pre-1.109 client
        // awaiting the job it asked for never meets the new value.
        var row = JsonSerializer.Serialize(
            new JobDescriptor(
                "job-1", new string('a', 32), FallbackPlan.Domain.Jobs.JobState.Skipped, 1_000, 2_000,
                SnapshotId: null, Detail: "skipped"),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"state\":15", row, StringComparison.Ordinal);
        Assert.AreEqual(
            FallbackPlan.Domain.Jobs.JobState.Skipped,
            JsonSerializer.Deserialize<JobDescriptor>(row, FrameCodec.SerializerOptions)!.State);
    }

    [TestMethod]
    public void CapturingThroughAVolumeSnapshot_WireNamesAndPre1113Default()
    {
        // Contract 1.113 (ADR-0072 Amendment 7): a set may ask that its
        // backups capture through a volume snapshot, and its status says that
        // it asks and why its last backup read live.
        const string Why = "no snapshot helper is installed; captures will be live";
        var set = JsonSerializer.Serialize(
            new BackupSetDescriptor("a", "docs", "/data", null, [], [], ["vault"], CaptureThroughVolumeSnapshot: true),
            FrameCodec.SerializerOptions);
        var status = JsonSerializer.Serialize(
            new BackupSetStatusDescriptor(
                "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [],
                CapturesThroughVolumeSnapshot: true, ReadLiveBecause: [Why]),
            FrameCodec.SerializerOptions);

        const string SetField = ",\"capture_through_volume_snapshot\":true";
        const string StatusFields = ",\"captures_through_volume_snapshot\":true,\"read_live_because\":[\"" + Why + "\"]";
        Assert.Contains(SetField, set, StringComparison.Ordinal);
        Assert.Contains(StatusFields, status, StringComparison.Ordinal);

        // A pre-1.113 frame says nothing of either: on an upsert that keeps
        // what the set has, and on a status it reads as a set that does not
        // ask and a backup that said nothing of reading live.
        var oldSet = set.Replace(SetField, "", StringComparison.Ordinal);
        var oldStatus = status.Replace(StatusFields, "", StringComparison.Ordinal);
        Assert.AreNotEqual(set, oldSet, "the strip must have removed the field, or the old frame proves nothing");
        Assert.AreNotEqual(status, oldStatus, "the strip must have removed the fields, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<BackupSetDescriptor>(oldSet, FrameCodec.SerializerOptions)!.CaptureThroughVolumeSnapshot);
        var read = JsonSerializer.Deserialize<BackupSetStatusDescriptor>(oldStatus, FrameCodec.SerializerOptions)!;
        Assert.IsNull(read.CapturesThroughVolumeSnapshot);
        Assert.IsNull(read.ReadLiveBecause);
    }

    [TestMethod]
    public void ADraftsVolumeReport_WireNamesAndPre1114Default()
    {
        // Contract 1.114 (ADR-0072 Amendment 8): a draft says whether it asks
        // to capture through a volume snapshot, and the answer reports, for
        // each root, its volume, what that volume offers, and what the
        // setting would give it.
        const string Why = "no snapshot helper is installed; captures will be live";
        var draft = JsonSerializer.Serialize<ServiceCommand>(
            new ValidateSetDraftCommand(null, [], [], ["/data"], CaptureThroughVolumeSnapshot: true),
            FrameCodec.SerializerOptions);
        var answer = JsonSerializer.Serialize<ServiceResult>(
            new SetDraftValidationResult(
                [], [], RootVolumes:
                [
                    new RootVolumeDescriptor("/data", "/", "btrfs", "btrfs", ThroughVolumeSnapshot: false, LiveBecause: Why),
                    new RootVolumeDescriptor("/srv", "/srv", "btrfs", "btrfs", ThroughVolumeSnapshot: true, LiveBecause: null),
                ]),
            FrameCodec.SerializerOptions);

        const string DraftField = ",\"capture_through_volume_snapshot\":true";
        const string ReportField = ",\"root_volumes\":[{\"root\":\"/data\",\"mount_point\":\"/\",\"file_system\":\"btrfs\","
            + "\"offers\":\"btrfs\",\"through_volume_snapshot\":false,\"live_because\":\"" + Why + "\"},"
            + "{\"root\":\"/srv\",\"mount_point\":\"/srv\",\"file_system\":\"btrfs\",\"offers\":\"btrfs\","
            + "\"through_volume_snapshot\":true,\"live_because\":null}]";
        Assert.Contains(DraftField, draft, StringComparison.Ordinal);
        Assert.Contains(ReportField, answer, StringComparison.Ordinal);
        Assert.IsInstanceOfType<ValidateSetDraftCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(draft, FrameCodec.SerializerOptions), out var asked);
        Assert.IsTrue(asked.CaptureThroughVolumeSnapshot);
        Assert.IsInstanceOfType<SetDraftValidationResult>(
            JsonSerializer.Deserialize<ServiceResult>(answer, FrameCodec.SerializerOptions), out var reported);
        Assert.AreEqual(
            new RootVolumeDescriptor("/data", "/", "btrfs", "btrfs", false, Why), reported.RootVolumes![0]);

        // A pre-1.114 client's draft says nothing, which asks the helper
        // nothing; a pre-1.114 service's answer reports nothing.
        var oldDraft = draft.Replace(DraftField, "", StringComparison.Ordinal);
        var oldAnswer = answer.Replace(ReportField, "", StringComparison.Ordinal);
        Assert.AreNotEqual(draft, oldDraft, "the strip must have removed the field, or the old frame proves nothing");
        Assert.AreNotEqual(answer, oldAnswer, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsInstanceOfType<ValidateSetDraftCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(oldDraft, FrameCodec.SerializerOptions), out var older);
        Assert.IsNull(older.CaptureThroughVolumeSnapshot);
        Assert.IsInstanceOfType<SetDraftValidationResult>(
            JsonSerializer.Deserialize<ServiceResult>(oldAnswer, FrameCodec.SerializerOptions), out var silent);
        Assert.IsNull(silent.RootVolumes);
    }

    [TestMethod]
    public void ASessionRefusal_WireNameAndPre1115Default()
    {
        // Contract 1.115 (FR-USR-001, ADR-0045): the session gate's refusal
        // says which it is, so a client knows to sign in without reading
        // the message's words, which a translation changes. A pre-1.115
        // service's refusal reads as unmarked.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new ServiceError(ServiceErrorReason.Refused, "x") { SessionRefusal = SessionRefusal.NotCurrent },
            FrameCodec.SerializerOptions);
        const string Field = ",\"session_refusal\":1";
        Assert.Contains(Field, modern, StringComparison.Ordinal);

        var old = modern.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        var parsed = JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<ServiceError>(parsed, out var refusal);
        Assert.IsNull(refusal.SessionRefusal);
        Assert.IsInstanceOfType<ServiceError>(
            JsonSerializer.Deserialize<ServiceResult>(
                modern.Replace(Field, ",\"session_refusal\":0", StringComparison.Ordinal),
                FrameCodec.SerializerOptions),
            out var unsigned);
        Assert.AreEqual(SessionRefusal.NotSignedIn, unsigned.SessionRefusal);
    }

    [TestMethod]
    public void ADestinationsOfflineWarningTime_WireNameAndPre1110Default()
    {
        // Contract 1.110 (FR-DEST-022, ADR-0233 Amendment 7): the destination
        // descriptor carries how many days it may be away before it is warned
        // of, both ways. Null preserves, so a pre-1.110 client's save keeps
        // what the file says, and a pre-1.110 service's listing reads as none
        // stated.
        var modern = JsonSerializer.Serialize<ServiceCommand>(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('d', 32), "vault", "local-path", "/backups", null, null,
                OfflineWarningDays: 3)),
            FrameCodec.SerializerOptions);
        const string Field = ",\"offline_warning_days\":3";
        Assert.Contains(Field, modern, StringComparison.Ordinal);

        var old = modern.Replace(Field, "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        var parsed = JsonSerializer.Deserialize<ServiceCommand>(old, FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<UpsertDestinationCommand>(parsed, out var command);
        Assert.IsNull(command.Destination.OfflineWarningDays);
    }

    [TestMethod]
    public void TheDrillLimit_WireNameAndPre127Default()
    {
        // Contract 1.27 (ADR-0054 Amendment 2): a drill on a write-only set
        // passes with a stated limit — the road back proved as far as the
        // sealed content — and the limit rides beside a null failure.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null,
                "other-drive", "verified", DrilledAt: 7_000, DrillFiles: 3, DrillLimit: "content sealed"),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"drill_limit\":\"content sealed\"", modern, StringComparison.Ordinal);
        Assert.Contains("\"drill_failure\":null", modern, StringComparison.Ordinal);

        // A pre-1.27 frame carries no limit and reads as a plain pass — which
        // overstates by exactly the limit it cannot see, and is the honest
        // reading of a field that did not exist.
        var old = modern.Replace(",\"drill_limit\":\"content sealed\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");

        var row = JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(row.DrillLimit);
        Assert.IsNull(row.DrillFailure);
        Assert.AreEqual(7_000UL, row.DrilledAt);
    }

    [TestMethod]
    public void ANoticesWithheldNames_WireNamesAndPre159Defaults()
    {
        // Contract 1.59 (FR-WOR-007, ADR-0089 Amendment 1): a notice says how
        // many of a backup's file names it left out, and whose set they are,
        // so a client knows to offer the passphrase rather than the names.
        var modern = JsonSerializer.Serialize(
            new NoticeDescriptor("n1", "drill-failed:set:vault", "a sampled file would not restore", 1_000, null,
                SetId: "set", NamesWithheld: 2),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"set_id\":\"set\"", modern, StringComparison.Ordinal);
        Assert.Contains("\"names_withheld\":2", modern, StringComparison.Ordinal);

        // A pre-1.59 frame withholds nothing it says it withheld.
        var old = modern
            .Replace(",\"set_id\":\"set\"", "", StringComparison.Ordinal)
            .Replace(",\"names_withheld\":2", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");
        var notice = JsonSerializer.Deserialize<NoticeDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(notice.SetId);
        Assert.AreEqual(0, notice.NamesWithheld);

        // The look itself names its notice and the source that proves the
        // passphrase, and answers the names.
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new NoticeNamesCommand("n1", "src-1"), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"notice_names\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"notice_id\":\"n1\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"src-1\"", asked, StringComparison.Ordinal);
        var answered = JsonSerializer.Serialize<ServiceResult>(
            new NoticeNamesResult(["docs/report.txt"]), FrameCodec.SerializerOptions);
        Assert.Contains("\"result\":\"notice_names\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"names\":[\"docs/report.txt\"]", answered, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ANoticesLanguage_WireNameAndPre118Default()
    {
        // Contract 1.118 (NFR-UX-002, ADR-0238 Amendment 2): a notice says the
        // language its message was said in, so a client can mark it.
        var modern = JsonSerializer.Serialize(
            new NoticeDescriptor("n1", "peer-behind:p", "'vault' is behind.", 1_000, null, Language: "en"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"language\":\"en\"", modern, StringComparison.Ordinal);

        // A pre-1.118 frame, and a notice kept before notices said one, names none.
        var old = modern.Replace(",\"language\":\"en\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<NoticeDescriptor>(old, FrameCodec.SerializerOptions)!.Language);
    }

    [TestMethod]
    public void AJobsDetailLanguage_WireNameAndPre119Default()
    {
        // Contract 1.119 (NFR-UX-002, ADR-0238 Amendment 3): a job says the
        // language its detail was said in, so a client can mark it.
        var modern = JsonSerializer.Serialize(
            new JobDescriptor("j1", "set1", FallbackPlan.Domain.Jobs.JobState.FailedPermanent, 1, 2, null, "The key was refused.", DetailLanguage: "en"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"detail_language\":\"en\"", modern, StringComparison.Ordinal);

        // A pre-1.119 frame, and a row kept before rows said one, names none.
        var old = modern.Replace(",\"detail_language\":\"en\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<JobDescriptor>(old, FrameCodec.SerializerOptions)!.DetailLanguage);
    }

    [TestMethod]
    public void ARestoreReceiptsLanguage_WireNameAndPre120Default()
    {
        // Contract 1.120 (NFR-UX-002, ADR-0238 Amendment 4): a kept receipt
        // says the language its run said its files in, so a client can mark
        // why each was not restored.
        var modern = JsonSerializer.Serialize(
            new RestoreReceiptDescriptor("0123456789abcdef", "partial", 2, new string('e', 32), "/srv", 1, 0, 0, 1, 0, Language: "en"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"language\":\"en\"", modern, StringComparison.Ordinal);

        // A pre-1.120 frame, and a receipt kept before receipt schema 14, names none.
        var old = modern.Replace(",\"language\":\"en\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<RestoreReceiptDescriptor>(old, FrameCodec.SerializerOptions)!.Language);
    }

    [TestMethod]
    public void AnEarlierVersionsWords_WireNamesAndPre121Defaults()
    {
        // Contract 1.121 (NFR-UX-002, ADR-0238 Amendment 5): an earlier
        // version says what the backup said of it apart from what the
        // restore says around it, and the folder whose words they are, so a
        // client can mark the backup's words alone as of a language not known.
        var plan = JsonSerializer.Serialize(
            new EarlierVersionDescriptor("cloud/a.bin", "its folder cloud: timed out", Said: "timed out", Folder: "cloud"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"said\":\"timed out\"", plan, StringComparison.Ordinal);
        Assert.Contains("\"folder\":\"cloud\"", plan, StringComparison.Ordinal);

        var result = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(1, 0, "/srv", "complete", EarlierVersions: 1, EarlierVersionsSample: ["a.bin — timed out"],
                EarlierVersionsListed: [new EarlierVersionDescriptor("a.bin", "timed out", Said: "timed out")]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"earlier_versions_listed\":[{\"path\":\"a.bin\"", result, StringComparison.Ordinal);

        // A pre-1.121 frame names none of them.
        var oldPlan = plan.Replace(",\"said\":\"timed out\",\"folder\":\"cloud\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(plan, oldPlan, "the strip must have removed the fields, or the old frame proves nothing");
        var read = JsonSerializer.Deserialize<EarlierVersionDescriptor>(oldPlan, FrameCodec.SerializerOptions)!;
        Assert.IsNull(read.Said);
        Assert.IsNull(read.Folder);

        var at = result.IndexOf(",\"earlier_versions_listed\"", StringComparison.Ordinal);
        var end = result.IndexOf(']', at) + 1;
        var oldResult = result.Remove(at, end - at);
        Assert.AreNotEqual(result, oldResult);
        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(oldResult, FrameCodec.SerializerOptions), out var restored);
        Assert.IsNull(restored.EarlierVersionsListed);
    }

    [TestMethod]
    public void ALogRecordsParts_WireNamesAndPre122Defaults()
    {
        // Contract 1.122 (NFR-UX-002, ADR-0238 Amendment 6): a record says
        // its template's words apart from what fills its holes, each with
        // the language it is in, so a client can mark the log's English and
        // a value of no language each as what it is.
        var modern = JsonSerializer.Serialize(
            new LogRecordDescriptor(3, 1_000, "warning", 4242, "FallbackPlan.Test", "saw 3",
                Parts: [new LogMessagePart("saw ", "en"), new LogMessagePart("3", null)]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"parts\":[{\"text\":\"saw \",\"language\":\"en\"},{\"text\":\"3\",\"language\":null}]", modern, StringComparison.Ordinal);

        // A pre-1.122 frame names none, and a client reads the message whole.
        var at = modern.IndexOf(",\"parts\"", StringComparison.Ordinal);
        var old = modern.Remove(at, modern.IndexOf(']', at) + 1 - at);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsNull(JsonSerializer.Deserialize<LogRecordDescriptor>(old, FrameCodec.SerializerOptions)!.Parts);
    }

    [TestMethod]
    public void ADestinationsKeptWordsLanguage_WireNamesAndPre123Defaults()
    {
        // Contract 1.123 (NFR-UX-002, ADR-0238 Amendment 7): a destination's
        // row says the language its detail was said in, and the language its
        // last drill said its failure or its limit in, so a client can mark
        // each with it.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "failed", LastSuccessAt: null, Detail: "The peer refused.", "other-drive", "unproven",
                DrilledAt: 7_000, DrillFailure: "⟦Ţĥé ŕéþļîçà ŵöûļð ñöţ öþéñ.⟧", DetailLanguage: "en", DrillLanguage: "qps-ploc"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"detail_language\":\"en\"", modern, StringComparison.Ordinal);
        Assert.Contains("\"drill_language\":\"qps-ploc\"", modern, StringComparison.Ordinal);

        // A pre-1.123 frame, and a row kept before the ledger said one, names none.
        var old = modern
            .Replace(",\"detail_language\":\"en\"", "", StringComparison.Ordinal)
            .Replace(",\"drill_language\":\"qps-ploc\"", "", StringComparison.Ordinal);
        Assert.DoesNotContain("_language", old, StringComparison.Ordinal, "the strip must have removed both fields, or the old frame proves nothing");
        var read = JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(read.DetailLanguage);
        Assert.IsNull(read.DrillLanguage);
    }

    [TestMethod]
    public void ASetsWarningParts_WireNamesAndPre124Defaults()
    {
        // Contract 1.124 (NFR-UX-002, ADR-0238 Amendment 8): a set's warnings
        // say their parts, each with the language it is said in, so a client
        // can mark a destination's words quoted among the service's own.
        var modern = JsonSerializer.Serialize(
            new BackupSetStatus(
                ProtectionState.Degraded,
                null,
                ["vault is failing: The peer refused."],
                [[new SaidPart("vault is failing: ", "qps-ploc"), new SaidPart("The peer refused.", "en")]]),
            FrameCodec.SerializerOptions);
        Assert.Contains(
            "\"warning_parts\":[[{\"text\":\"vault is failing: \",\"language\":\"qps-ploc\"},{\"text\":\"The peer refused.\",\"language\":\"en\"}]]",
            modern,
            StringComparison.Ordinal);

        // A pre-1.124 frame says none.
        var at = modern.IndexOf(",\"warning_parts\"", StringComparison.Ordinal);
        Assert.IsGreaterThan(0, at, modern);
        var old = string.Concat(modern.AsSpan(0, at), "}");
        var read = JsonSerializer.Deserialize<BackupSetStatus>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(read.WarningParts);
        Assert.AreEqual("vault is failing: The peer refused.", Assert.ContainsSingle(read.Warnings));
        var parts = Assert.ContainsSingle(JsonSerializer.Deserialize<BackupSetStatus>(modern, FrameCodec.SerializerOptions)!.WarningParts!);
        Assert.AreEqual(new SaidPart("The peer refused.", "en"), parts[1]);
    }

    [TestMethod]
    public void AnAnswersLineParts_WireNamesAndPre125Defaults()
    {
        // Contract 1.125 (NFR-UX-002, ADR-0238 Amendment 9): a sync's, a
        // retention pass's and a deletion's lines say their parts, each with
        // the language it is said in, so a client can mark a ledger's words
        // quoted among the service's own.
        IReadOnlyList<IReadOnlyList<SaidPart>> parts =
            [[new SaidPart("docs to vault failed: ", "qps-ploc"), new SaidPart("The disk was full.", "en")]];
        const string Wire =
            "\"line_parts\":[[{\"text\":\"docs to vault failed: \",\"language\":\"qps-ploc\"},"
            + "{\"text\":\"The disk was full.\",\"language\":\"en\"}]]";
        string[] lines = ["docs to vault failed: The disk was full."];
        ServiceResult[] answers =
        [
            new SyncResult(lines, parts),
            new RetentionResult(lines, parts),
            new DeleteSnapshotsResult(new string('a', 32), Applied: true, [], lines, parts),
        ];

        foreach (var answer in answers)
        {
            var modern = JsonSerializer.Serialize(answer, FrameCodec.SerializerOptions);
            Assert.Contains(Wire, modern, StringComparison.Ordinal);

            // A pre-1.125 frame says none.
            var at = modern.IndexOf(",\"line_parts\"", StringComparison.Ordinal);
            Assert.IsGreaterThan(0, at, modern);
            var old = string.Concat(modern.AsSpan(0, at), modern.AsSpan(at + Wire.Length + 1));
            var read = JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions)!;
            var (readLines, readParts) = read switch
            {
                SyncResult sync => (sync.Lines, sync.LineParts),
                RetentionResult retention => (retention.Lines, retention.LineParts),
                DeleteSnapshotsResult deletion => (deletion.Lines, deletion.LineParts),
                _ => throw new AssertFailedException(read.GetType().Name),
            };
            Assert.IsNull(readParts, old);
            Assert.AreEqual(lines[0], Assert.ContainsSingle(readLines));

            var again = JsonSerializer.Deserialize<ServiceResult>(modern, FrameCodec.SerializerOptions)!;
            var said = again switch
            {
                SyncResult sync => sync.LineParts,
                RetentionResult retention => retention.LineParts,
                DeleteSnapshotsResult deletion => deletion.LineParts,
                _ => null,
            };
            Assert.AreEqual(new SaidPart("The disk was full.", "en"), Assert.ContainsSingle(said!)[1]);
        }
    }

    [TestMethod]
    public void TheRestoreDrillAnswer_WireNamesAndPre125Defaults()
    {
        // Contract 1.25 (ADR-0054): the status matrix carries when a drill
        // last restored a file out of this destination's own replica, how
        // many it brought back, and why it could not when it could not.
        var modern = JsonSerializer.Serialize(
            new DestinationStatusDescriptor(
                "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null,
                "other-drive", "verified", DrilledAt: 7_000, DrillFiles: 3),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"drilled_at\":7000", modern, StringComparison.Ordinal);
        Assert.Contains("\"drill_files\":3", modern, StringComparison.Ordinal);

        // A pre-1.25 frame reads as never drilled — which a client must show
        // as never drilled, not as a drill that passed. The three states are
        // distinguishable on the bytes: no stamp, a stamp alone, and a stamp
        // with a failure beside it.
        var old = modern
            .Replace(",\"drilled_at\":7000", "", StringComparison.Ordinal)
            .Replace(",\"drill_files\":3", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the fields, or the old frame proves nothing");

        var row = JsonSerializer.Deserialize<DestinationStatusDescriptor>(old, FrameCodec.SerializerOptions)!;
        Assert.IsNull(row.DrilledAt);
        Assert.AreEqual(0, row.DrillFiles);
        Assert.IsNull(row.DrillFailure);

        // A failed drill is a stamp AND a reason, never a bare absence: the
        // client that cannot tell it from "never drilled" reports an
        // unrecoverable destination as merely unexercised.
        var failed = JsonSerializer.Deserialize<DestinationStatusDescriptor>(
            JsonSerializer.Serialize(
                new DestinationStatusDescriptor(
                    "vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null,
                    "other-drive", "verified",
                    DrilledAt: 7_000, DrillFailure: "'docs/a.txt' would not restore"),
                FrameCodec.SerializerOptions),
            FrameCodec.SerializerOptions)!;
        Assert.AreEqual(7_000UL, failed.DrilledAt);
        Assert.AreEqual(0, failed.DrillFiles);
        Assert.IsNotNull(failed.DrillFailure);
    }
}
