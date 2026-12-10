using System.Net;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Web.Tests;

/// <summary>
/// The console relays and never derives (ADR-0036 §4): the browser's JSON
/// becomes exactly one contract command, and the service's result comes back
/// typed, discriminator and all. Transport trouble is an HTTP status; a
/// command-level refusal stays a <c>ServiceResult</c>, because "the service
/// said no" and "no service answered" must never be spelled the same.
/// </summary>
[TestClass]
public sealed class CommandRelayTests
{
    [TestMethod]
    public async Task PostedCommand_ReachesTheServiceVerbatim_AndTheResultComesBackTyped()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new JobAcceptedResult("job-7");

        using var request = harness.Command("""{"command":"run_backup","setName":"documents","full":true}""");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var received = Assert.ContainsSingle(harness.Clients.Client.Received);
        Assert.IsInstanceOfType<RunBackupCommand>(received, out var backup);
        Assert.AreEqual("documents", backup.SetName);
        Assert.IsTrue(backup.Full);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("job_accepted", body.RootElement.GetProperty("result").GetString());
        Assert.AreEqual("job-7", body.RootElement.GetProperty("jobId").GetString());
    }

    [TestMethod]
    public async Task ABackupAskedToWalkInFull_CrossesTheRelayWithItsWord()
    {
        // Contract 1.112 (ADR-0189 Amendment 6, FR-SNP-012): the console's
        // "Walk every folder" asks for a full walk without a full backup.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new JobAcceptedResult("job-8");

        using var request = harness.Command("""{"command":"run_backup","setName":"documents","full":false,"walkInFull":true}""");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsInstanceOfType<RunBackupCommand>(Assert.ContainsSingle(harness.Clients.Client.Received), out var backup);
        Assert.IsTrue(backup.WalkInFull);
        Assert.IsFalse(backup.Full);
    }

    [TestMethod]
    public async Task NoticesVerbs_RelayLikeEveryOther_NoConsoleChangeNeeded()
    {
        // Contract 1.9's verbs reach the page through the same generic relay
        // — the console never enumerates commands, so a new one needs no
        // server change; this pins that for the notices pair.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new NoticesResult(
            [new NoticeDescriptor("ab12cd34", "set-changed:x", "the message", 9UL, null)]);

        using var request = harness.Command("""{"command":"list_notices","includeAcknowledged":true}""");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.ContainsSingle(harness.Clients.Client.Received);
        Assert.IsInstanceOfType<ListNoticesCommand>(received, out var list);
        Assert.IsTrue(list.IncludeAcknowledged);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("notices", body.RootElement.GetProperty("result").GetString());
        var notice = body.RootElement.GetProperty("notices")[0];
        Assert.AreEqual("ab12cd34", notice.GetProperty("id").GetString());
        Assert.AreEqual(9UL, notice.GetProperty("raisedAt").GetUInt64());
    }

    [TestMethod]
    public async Task ReplicaAttributions_RelayLikeEveryOther_NoConsoleChangeNeeded()
    {
        // Contract 1.31 (ADR-0053 §3): the operator's listing and the
        // re-point ride the generic relay — the listing's rows reach the
        // page camelCased, and the command arrives typed with both fields.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command is ListReplicaAttributionsCommand
            ? new ReplicaAttributionsResult(
                [new ReplicaAttributionDescriptor(new string('c', 32), "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "laptop", false)])
            : new ConfigurationChangeResult(["moved"]);

        using var list = harness.Command("""{"command":"list_replica_attributions"}""");
        using var listed = await harness.Http.SendAsync(list);
        Assert.AreEqual(HttpStatusCode.OK, listed.StatusCode);
        using (var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync()))
        {
            Assert.AreEqual("replica_attributions", body.RootElement.GetProperty("result").GetString());
            var row = body.RootElement.GetProperty("attributions")[0];
            Assert.AreEqual("laptop", row.GetProperty("ownerLabel").GetString());
            Assert.IsFalse(row.GetProperty("claimable").GetBoolean());
        }

        using var rePoint = harness.Command(
            $$"""{"command":"reattribute_replica","repositoryId":"{{new string('c', 32)}}","fingerprint":"ABCDEF"}""");
        using var moved = await harness.Http.SendAsync(rePoint);
        Assert.AreEqual(HttpStatusCode.OK, moved.StatusCode);
        Assert.IsInstanceOfType<ReattributeReplicaCommand>(harness.Clients.Client.Received[^1], out var command);
        Assert.AreEqual(new string('c', 32), command.RepositoryId);
        Assert.AreEqual("ABCDEF", command.Fingerprint);
    }

    [TestMethod]
    public async Task ClaimAcknowledgement_RelaysLikeEveryOther_NoConsoleChangeNeeded()
    {
        // Contract 1.41 (FR-DR-005): the listing's held-claim flag reaches
        // the page camelCased, and the acknowledgement arrives typed with the
        // replica it names — the two names the console's control depends on.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command is ListReplicaAttributionsCommand
            ? new ReplicaAttributionsResult(
            [
                new ReplicaAttributionDescriptor(
                    new string('c', 32), "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "rebuilt", true,
                    ClaimAwaitingAcknowledgement: true),
            ])
            : new ConfigurationChangeResult(["acknowledged"]);

        using var list = harness.Command("""{"command":"list_replica_attributions"}""");
        using var listed = await harness.Http.SendAsync(list);
        Assert.AreEqual(HttpStatusCode.OK, listed.StatusCode);
        using (var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync()))
        {
            var row = body.RootElement.GetProperty("attributions")[0];
            Assert.IsTrue(row.GetProperty("claimAwaitingAcknowledgement").GetBoolean());
        }

        using var acknowledge = harness.Command(
            $$"""{"command":"acknowledge_replica_claim","repositoryId":"{{new string('c', 32)}}"}""");
        using var acknowledged = await harness.Http.SendAsync(acknowledge);
        Assert.AreEqual(HttpStatusCode.OK, acknowledged.StatusCode);
        Assert.IsInstanceOfType<AcknowledgeReplicaClaimCommand>(harness.Clients.Client.Received[^1], out var command);
        Assert.AreEqual(new string('c', 32), command.RepositoryId);
    }

    [TestMethod]
    public async Task Receipts_RelayLikeEveryOther_NoConsoleChangeNeeded()
    {
        // Contract 1.33 (ADR-0064): the receipts card rides the generic
        // relay — the rows reach the page camelCased and the command arrives
        // typed with its filters.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command is ListReceiptsCommand
            ? new ReceiptsResult(
            [
                new ReceiptDescriptor(
                    "replication", "commander", 5, "verified", true, null, "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
                    "docs", "friend", new string('c', 32), 4, "0123456789abcdef",
                    DeletedCount: null, NotHeld: null, CommittedCount: 2, HeldObjects: 7, HeldBytes: 1234),
            ])
            : new AcknowledgedResult();

        using var list = harness.Command("""{"command":"list_receipts","kind":"replication","limit":50}""");
        using var listed = await harness.Http.SendAsync(list);
        Assert.AreEqual(HttpStatusCode.OK, listed.StatusCode);
        using (var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync()))
        {
            Assert.AreEqual("receipts_listed", body.RootElement.GetProperty("result").GetString());
            var row = body.RootElement.GetProperty("receipts")[0];
            Assert.AreEqual("replication", row.GetProperty("kind").GetString());
            Assert.AreEqual("ABCDEFGHIJKLMNOPQRSTUVWXYZ", row.GetProperty("signerFingerprint").GetString());
            Assert.AreEqual(7UL, row.GetProperty("heldObjects").GetUInt64());
        }

        Assert.IsInstanceOfType<ListReceiptsCommand>(harness.Clients.Client.Received[^1], out var command);
        Assert.AreEqual("replication", command.Kind);
        Assert.AreEqual(50, command.Limit);
    }

    [TestMethod]
    public async Task JobRunStats_RelayLikeEveryOther_NoConsoleChangeNeeded()
    {
        // Contract 1.22's job-row stats ride the same generic relay: the
        // console never enumerates result fields, so the new numbers reach
        // the page camelCased with no server change.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new JobsResult(
        [
            new JobDescriptor(
                "job-1", new string('a', 32), JobState.Complete, 1_000, 2_000,
                SnapshotId: new string('e', 64), Detail: "120 file(s), 100 unchanged",
                FilesSeen: 120, FilesDone: 118, FilesReused: 100, FilesFailed: 2,
                BytesSeen: 4_096_000, BytesStored: 512_000,
                TotalFiles: 120, TotalBytes: 4_096_000),
        ]);

        using var request = harness.Command("""{"command":"list_jobs","activeOnly":false,"limit":200}""");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.ContainsSingle(harness.Clients.Client.Received);
        Assert.IsInstanceOfType<ListJobsCommand>(received, out var list);
        Assert.AreEqual(200, list.Limit);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var job = body.RootElement.GetProperty("jobs")[0];
        Assert.AreEqual(118, job.GetProperty("filesDone").GetInt64());
        Assert.AreEqual(512_000, job.GetProperty("bytesStored").GetInt64());
        Assert.AreEqual(120, job.GetProperty("totalFiles").GetInt64());
    }

    [TestMethod]
    public async Task TheDirectShipFlag_RidesTheUpsertThroughTheRelay()
    {
        // Contract 1.23's storage shape reaches the service typed.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new AcknowledgedResult();

        using var request = harness.Command("""
            {"command":"upsert_backup_set","set":{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","name":"docs",
             "root":"/src","schedule":null,"includeRules":[],"excludeRules":[],"destinations":["vault"],
             "directShip":true}}
            """);
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.ContainsSingle(harness.Clients.Client.Received);
        Assert.IsInstanceOfType<UpsertBackupSetCommand>(received, out var upsert);
        Assert.IsTrue(upsert.Set.DirectShip);
    }

    [TestMethod]
    public async Task TheFullWalk_RidesTheUpsertThroughTheRelay_AndTheListingCarriesIt()
    {
        // Contract 1.82 (FR-SNP-012): the console names it fullWalk both ways.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command is ListBackupSetsCommand
            ? new BackupSetsResult(
                [new BackupSetDescriptor(new string('a', 32), "docs", "/src", null, [], [], ["vault"], FullWalk: "every 7d")])
            : new AcknowledgedResult();

        using (var request = harness.Command("""
            {"command":"upsert_backup_set","set":{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","name":"docs",
             "root":"/src","schedule":null,"includeRules":[],"excludeRules":[],"destinations":["vault"],
             "fullWalk":"daily at 02:00"}}
            """))
        using (var response = await harness.Http.SendAsync(request))
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.IsInstanceOfType<UpsertBackupSetCommand>(Assert.ContainsSingle(harness.Clients.Client.Received), out var upsert);
        Assert.AreEqual("daily at 02:00", upsert.Set.FullWalk);

        using var list = harness.Command("""{"command":"list_backup_sets"}""");
        using var listed = await harness.Http.SendAsync(list);
        using var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.AreEqual("every 7d", body.RootElement.GetProperty("sets")[0].GetProperty("fullWalk").GetString());
    }

    [TestMethod]
    public async Task LeavingOnlineOnlyFiles_RidesTheUpsertThroughTheRelay_AndTheListingCarriesIt()
    {
        // Contract 1.89 (FR-SNP-015): the console names it leaveOnlineOnly both ways.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command is ListBackupSetsCommand
            ? new BackupSetsResult(
                [new BackupSetDescriptor(new string('a', 32), "docs", "/src", null, [], [], ["vault"], LeaveOnlineOnly: true)])
            : new AcknowledgedResult();

        using (var request = harness.Command("""
            {"command":"upsert_backup_set","set":{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","name":"docs",
             "root":"/src","schedule":null,"includeRules":[],"excludeRules":[],"destinations":["vault"],
             "leaveOnlineOnly":true}}
            """))
        using (var response = await harness.Http.SendAsync(request))
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.IsInstanceOfType<UpsertBackupSetCommand>(Assert.ContainsSingle(harness.Clients.Client.Received), out var upsert);
        Assert.IsTrue(upsert.Set.LeaveOnlineOnly);

        using var list = harness.Command("""{"command":"list_backup_sets"}""");
        using var listed = await harness.Http.SendAsync(list);
        using var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.IsTrue(body.RootElement.GetProperty("sets")[0].GetProperty("leaveOnlineOnly").GetBoolean());
    }

    [TestMethod]
    public async Task CapturingThroughAVolumeSnapshot_RidesTheUpsertThroughTheRelay_AndTheListingCarriesIt()
    {
        // Contract 1.113 (FR-SNP-018, ADR-0072 Amendment 7): the console names
        // it captureThroughVolumeSnapshot both ways.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command is ListBackupSetsCommand
            ? new BackupSetsResult(
                [new BackupSetDescriptor(new string('a', 32), "docs", "/src", null, [], [], ["vault"], CaptureThroughVolumeSnapshot: true)])
            : new AcknowledgedResult();

        using (var request = harness.Command("""
            {"command":"upsert_backup_set","set":{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","name":"docs",
             "root":"/src","schedule":null,"includeRules":[],"excludeRules":[],"destinations":["vault"],
             "captureThroughVolumeSnapshot":true}}
            """))
        using (var response = await harness.Http.SendAsync(request))
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.IsInstanceOfType<UpsertBackupSetCommand>(Assert.ContainsSingle(harness.Clients.Client.Received), out var upsert);
        Assert.IsTrue(upsert.Set.CaptureThroughVolumeSnapshot);

        using var list = harness.Command("""{"command":"list_backup_sets"}""");
        using var listed = await harness.Http.SendAsync(list);
        using var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.IsTrue(body.RootElement.GetProperty("sets")[0].GetProperty("captureThroughVolumeSnapshot").GetBoolean());
    }

    [TestMethod]
    public async Task ADraftsVolumeReport_CrossesTheRelay_InTheConsolesNames()
    {
        // Contract 1.114 (FR-SNP-018, ADR-0072 Amendment 8): the console asks
        // with captureThroughVolumeSnapshot, and reads each root's volume as
        // rootVolumes.
        const string Why = "no snapshot helper is installed; captures will be live";
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new SetDraftValidationResult(
            [], [], RootVolumes: [new RootVolumeDescriptor("/data", "/", "btrfs", "btrfs", ThroughVolumeSnapshot: false, LiveBecause: Why)]);

        using var request = harness.Command("""
            {"command":"validate_set_draft","schedule":null,"includeRules":[],"excludeRules":[],"roots":["/data"],
             "captureThroughVolumeSnapshot":true}
            """);
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsInstanceOfType<ValidateSetDraftCommand>(Assert.ContainsSingle(harness.Clients.Client.Received), out var draft);
        Assert.IsTrue(draft.CaptureThroughVolumeSnapshot);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement.GetProperty("rootVolumes")[0];
        Assert.AreEqual("/data", root.GetProperty("root").GetString());
        Assert.AreEqual("/", root.GetProperty("mountPoint").GetString());
        Assert.AreEqual("btrfs", root.GetProperty("fileSystem").GetString());
        Assert.AreEqual("btrfs", root.GetProperty("offers").GetString());
        Assert.IsFalse(root.GetProperty("throughVolumeSnapshot").GetBoolean());
        Assert.AreEqual(Why, root.GetProperty("liveBecause").GetString());
    }

    [TestMethod]
    public async Task JobDetailVerbs_RelayLikeEveryOther_NoConsoleChangeNeeded()
    {
        // Contract 1.22's drill-down pair rides the same generic relay.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            JobChangesCommand => new JobChangesResult(
                "docs", new string('e', 64), BaselineSnapshotId: new string('b', 64),
                BaselineCapturedAt: 5_000, Unchanged: 90,
                New: new ChangeBucketDescriptor(3, ["fresh.txt"]),
                Changed: new ChangeBucketDescriptor(2, ["edited.txt"]),
                Removed: new ChangeBucketDescriptor(1, ["gone.txt"]),
                SampleLimit: 20),
            _ => new JobFailuresResult(
                "docs", new string('e', 64), Failures: 1,
                [new CaptureFailureDescriptor("home/locked.db", "permission", "Access denied.")],
                SampleLimit: 100),
        };

        using var changesRequest = harness.Command("""{"command":"job_changes","jobId":"job-1"}""");
        using var changesResponse = await harness.Http.SendAsync(changesRequest);
        Assert.AreEqual(HttpStatusCode.OK, changesResponse.StatusCode);
        using (var body = JsonDocument.Parse(await changesResponse.Content.ReadAsStringAsync()))
        {
            Assert.AreEqual("job_changes", body.RootElement.GetProperty("result").GetString());
            Assert.AreEqual(3, body.RootElement.GetProperty("new").GetProperty("count").GetInt64());
            Assert.AreEqual(90, body.RootElement.GetProperty("unchanged").GetInt64());
        }

        using var failuresRequest = harness.Command("""{"command":"job_failures","jobId":"job-1"}""");
        using var failuresResponse = await harness.Http.SendAsync(failuresRequest);
        Assert.AreEqual(HttpStatusCode.OK, failuresResponse.StatusCode);
        using (var body = JsonDocument.Parse(await failuresResponse.Content.ReadAsStringAsync()))
        {
            Assert.AreEqual("job_failures", body.RootElement.GetProperty("result").GetString());
            var failure = body.RootElement.GetProperty("sample")[0];
            Assert.AreEqual("permission", failure.GetProperty("reason").GetString());
            Assert.AreEqual("home/locked.db", failure.GetProperty("path").GetString());
        }
    }

    [TestMethod]
    public async Task RestoreSourceVerbs_RelayLikeEveryOther_NoConsoleChangeNeeded()
    {
        // Contract 1.11's guided-restore verbs ride the same generic relay
        // (ADR-0041) — including the source handle and the run options.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "ab12cd34ef56ab78", "docs", "vault",
                [new SnapshotDescriptor(new string('e', 32), new string('a', 32), 42UL, 1, 3)],
                []),
            _ => new RestoreResult(2, 0, "/roots", "complete", WrittenBeside: 1, ReceiptPath: "/state/receipts/r.json"),
        };

        using var open = harness.Command("""{"command":"open_restore_source","setName":"docs","destinationName":"vault"}""");
        using var opened = await harness.Http.SendAsync(open);
        Assert.AreEqual(HttpStatusCode.OK, opened.StatusCode);
        using (var body = JsonDocument.Parse(await opened.Content.ReadAsStringAsync()))
        {
            Assert.AreEqual("restore_source", body.RootElement.GetProperty("result").GetString());
            Assert.AreEqual(42UL, body.RootElement.GetProperty("snapshots")[0].GetProperty("capturedAt").GetUInt64());
        }

        using var runRequest = harness.Command("""
            {"command":"run_restore","snapshotId":"ee","path":null,"outputDirectory":"",
             "source":"ab12cd34ef56ab78","paths":["docs/a.txt"],"target":"original","existing":"rename","inPlace":true}
            """);
        using var ran = await harness.Http.SendAsync(runRequest);
        Assert.AreEqual(HttpStatusCode.OK, ran.StatusCode);

        Assert.IsInstanceOfType<RunRestoreCommand>(
            harness.Clients.Client.Received.Last(), out var sent);
        Assert.AreEqual("original", sent.Target);
        Assert.AreEqual("rename", sent.Existing);
        Assert.IsTrue(sent.InPlace);
        Assert.AreEqual("docs/a.txt", Assert.ContainsSingle(sent.Paths!));
    }

    [TestMethod]
    public async Task ServiceRefusal_StaysAResult_WithTheReasonAName()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new ServiceError(
            ServiceErrorReason.Refused, "The writer role says no.");

        using var request = harness.Command("""{"command":"retention","apply":true}""");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("error", body.RootElement.GetProperty("result").GetString());
        Assert.AreEqual("Refused", body.RootElement.GetProperty("reason").GetString());
    }

    [TestMethod]
    public async Task EnumFields_TravelAsNames_NotNumbers()
    {
        // The page reads "CompletedWithFailures", never 14 — a number would
        // couple it to the enum's ordinals, which the contract does not pin.
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Client.Respond = _ => new JobsResult(
            [new JobDescriptor("j1", "set1", JobState.CompletedWithFailures, 1, 2, null, null)]);

        using var request = harness.Command("""{"command":"list_jobs","activeOnly":false}""");
        using var response = await harness.Http.SendAsync(request);

        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "CompletedWithFailures");
    }

    [TestMethod]
    public async Task MalformedBody_IsAnsweredBadRequest_AndNeverReachesTheService()
    {
        await using var harness = await ConsoleHarness.StartAsync();

        using var request = harness.Command("{not json");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "malformed_command");
        Assert.IsEmpty(harness.Clients.Client.Received);
    }

    [TestMethod]
    public async Task UnknownCommandName_IsAnsweredBadRequest()
    {
        await using var harness = await ConsoleHarness.StartAsync();

        using var request = harness.Command("""{"command":"drop_everything"}""");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsEmpty(harness.Clients.Client.Received);
    }

    [TestMethod]
    public async Task NoServiceListening_IsServiceUnavailable_NotAnInventedResult()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        harness.Clients.Unreachable = true;

        using var request = harness.Command("""{"command":"get_status"}""");
        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "service_unreachable");
    }

    [TestMethod]
    public async Task AStateDirectoryThatDoesNotExistYet_StillBinds_AndSaysTheServiceIsUnreachable()
    {
        // The console and the service are routinely started together, and the
        // service is what creates the directory. A console that refused to
        // bind until it existed lost that race every time, and it is the same
        // fact as a service that has not opened its endpoint yet — one that
        // the page is already built to display (ADR-0036).
        var absent = Path.Combine(
            Path.GetTempPath(), "fbp-web-absent", Guid.NewGuid().ToString("n")[..12]);
        Assert.IsFalse(Directory.Exists(absent), "the point of the test is that nothing created it");

        var auth = ConsoleAuth.CreateWithRandomToken();
        var clients = new FakeClientFactory { Unreachable = true };
        await using var console = await WebConsoleHost.StartAsync(
            new WebConsoleOptions { StateDirectory = absent, Port = 0 }, clients, auth);

        using var http = new HttpClient { BaseAddress = console.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/command", UriKind.Relative))
        {
            Content = new StringContent(
                """{"command":"get_status"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", auth.Token);
        using var response = await http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "service_unreachable");
        Assert.IsFalse(Directory.Exists(absent), "the console must not create the service's directory either");
    }
}
