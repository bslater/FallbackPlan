using System.Text.Json;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Diagnostics;
using FallbackPlan.Filesystem;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// An object-store destination, served end to end against a store that
/// speaks its API on this machine (FR-DEST-005, FR-REP-002, ADR-0091,
/// ADR-0093): every case here runs once for each store API the product
/// speaks, so a bucket and a container are held to one behaviour rather than
/// two that might drift. A set's repository lands under the destination's
/// prefix and the repository's id, read back and proven as a local path's
/// is, but with part of the sample drawn at random because a provider is on
/// the far side (FR-VER-001); a set's run leaves it to the sync that follows,
/// unless the store is all the set has: then the
/// run ships there as it goes, keeps no data on this machine, puts only what
/// is new, restores from it, and fails saying where when it does not answer
/// (FR-DEST-021, ADR-0196). Beside a local path the run sends its blobs on to
/// the store as it goes and nothing else, never waiting on it: a store that
/// takes no upload does not hold the run, one that refuses an upload is sent
/// nothing more, one whose credential no longer reads does not fail it, a
/// scheduled run's uploads go through the store's transfer limit and a
/// person's do not (NFR-PERF-013), and the store is behind until the sync
/// after the run brings
/// it current (FR-DEST-021, ADR-0196 Amendment 6); a restore and a drill read from it, and the
/// schedule drills it only on a cadence somebody stated (FR-DRL-002); the
/// deep sweep reads it back whole on a cadence somebody stated, or when a
/// person asks, and replaces what the store altered from a sound copy
/// (FR-VER-002, FR-VER-004, FR-VER-007, FR-VER-008); a probe asks it for one
/// key, leaves nothing there and records no success (FR-DEST-009); and what
/// goes wrong is told apart, by a sync, a sweep and a probe alike — no
/// credential, a store that refuses it, a store that does not answer, one too
/// busy to serve (FR-QUOTA-001) — through the faults the store contract
/// names: a link cut partway, a credential refused partway, and listings that
/// lag the store's writes. A restore's plan from the store names what it
/// holds only in an archival tier, and the run says why those files fail
/// (FR-RST-003, ADR-0103); the sweep passes over such a blob rather than
/// stopping at it, a sync's read-back counts it neither way, and either says
/// so in a notice that a circuit meeting none resolves (FR-VER-002,
/// FR-VER-001, ADR-0104). A drill proves such files as far as their content,
/// under a stated limit, and one missing an object still fails, naming no
/// file (FR-DRL-002, ADR-0105). Its status row says what the store was
/// asked, request for request as the store received them where the store is
/// the set's only destination, and beside a local path at least those and at
/// most the one put the run's end cut short, and a restart neither loses the
/// count nor counts it twice (FR-DEST-019, ADR-0111). A
/// store that holds the replica's metadata only in an archival tier is said
/// to restore nothing until that object is rehydrated, whichever reader met
/// it — the sync's look at the replica's format, its read-back, the sweep —
/// and a data blob held so is not (FR-DEST-020, ADR-0112).
/// </summary>
/// <remarks>
/// The credential reaches the service only as an envelope sealed to its
/// recipient key (NFR-SEC-009), lives owner-only in its state directory
/// (NFR-SEC-012), and is in nothing the service says back: not the listing,
/// not the configuration or its export (NFR-OPS-003), not a diagnostic
/// bundle (NFR-SEC-006).
/// </remarks>
public abstract class ObjectStoreDestinationTests : IAsyncDisposable
{
    /// <summary>The bucket or container the destination writes to.</summary>
    protected const string Namespace = "family-backups";

    /// <summary>Where in it the destination writes.</summary>
    protected const string Prefix = "site-a";

    /// <summary>The destination's id, which names its credential's file.</summary>
    protected const string CloudId = "c10dc10dc10dc10dc10dc10dc10dc10d";

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    /// <summary>Starts the suite against a store that already holds the bucket or container.</summary>
    /// <param name="store">The store, speaking the API the subclass is about.</param>
    protected ObjectStoreDestinationTests(ObjectStoreTestServer store) => Store = store;

    /// <summary>The service's harness.</summary>
    protected HostHarness Harness { get; } = new();

    /// <summary>The store the destination names.</summary>
    protected ObjectStoreTestServer Store { get; }

    /// <summary>The test's deadline.</summary>
    protected CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(Harness.WorkPath, "vault");

    /// <summary>The credential the store accepts, as it was typed: what nothing the service says may carry.</summary>
    protected abstract string Secret { get; }

    /// <summary>A credential the store refuses, as it was typed.</summary>
    protected abstract string RefusedSecret { get; }

    /// <summary>The store's word for a credential it refuses.</summary>
    protected abstract string RefusalCode { get; }

    /// <summary>The store's word for a request it is too busy to serve: a throttle, answered with a 503.</summary>
    protected abstract string BusyCode { get; }

    /// <summary>What a destination with no credential stored is told it lacks.</summary>
    protected abstract string MissingCredentialWords { get; }

    /// <summary>What a deletion's answer calls the credential it forgot.</summary>
    protected abstract string CredentialNoun { get; }

    /// <summary>What the notice about an altered object says about who could have altered it.</summary>
    protected abstract string AlterationWords { get; }

    /// <summary>Starts another store that speaks the same API and holds the same bucket or container.</summary>
    protected abstract ObjectStoreTestServer StartAnotherStore();

    /// <summary>The endpoint a destination names for a store listening at <paramref name="origin"/>.</summary>
    /// <param name="origin">The store's scheme, host and port.</param>
    protected abstract string EndpointAt(Uri origin);

    /// <summary>The destination's declaration: its kind, its address, and the cadences given.</summary>
    /// <param name="endpoint">Its endpoint.</param>
    /// <param name="drillIntervalDays">Its drill cadence, if one is stated.</param>
    /// <param name="deepVerifyIntervalDays">Its sweep cadence, if one is stated.</param>
    protected abstract DestinationConfiguration DeclareStore(string endpoint, int? drillIntervalDays, int? deepVerifyIntervalDays);

    /// <summary>Stores the credential the way every client does: sealed to the service, where it was typed.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="secret">The secret to store; the one the store accepts when null.</param>
    protected abstract Task StoreCredentialAsync(ServiceRuntime runtime, string? secret = null);

    /// <summary>Asserts the listing names the destination's address, as the kind spells it.</summary>
    /// <param name="listed">The destination as the listing describes it.</param>
    protected abstract void AssertAddressListed(DestinationDescriptor listed);

    /// <summary>What the store keeps once the hub lets it go, as the removal says it.</summary>
    /// <param name="prefix">Where in the bucket or container the destination wrote; null at its root.</param>
    protected abstract string KeepsEveryObject(string? prefix);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Store.DisposeAsync();
        _timeout.Dispose();
        Harness.Dispose();
        GC.SuppressFinalize(this);
    }

    [TestMethod]
    public async Task Sync_ToTheStore_LandsTheArchiveUnderItsPrefix_InSyncAndProven()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", cloud.State, cloud.Detail);
        Assert.AreEqual("proven", cloud.Verification, "read back off the store, never taken on the write's word");
        Assert.AreEqual("independent", cloud.FailureDomain);

        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        var root = $"{Prefix}/{archive!.Repository.RepositoryId}/";
        var keys = Store.KeysIn(Namespace);
        Assert.IsNotEmpty(keys);
        Assert.IsTrue(keys.All(key => key.StartsWith(root, StringComparison.Ordinal)), string.Join(", ", keys));
        Assert.Contains(root + Repository.RepositoryLifecycle.DescriptorKey.Value, keys);

        var writes = Store.Requests.Where(request => request.Method == "PUT").ToList();
        Assert.IsNotEmpty(writes);
        Assert.IsTrue(
            writes.All(request => request.Headers.GetValueOrDefault("if-none-match") == "*"),
            "every write is a create: nothing at the store is ever overwritten");
    }

    [TestMethod]
    public async Task Status_SaysWhatTheStoreWasAsked_RequestForRequest()
    {
        // FR-DEST-019, ADR-0111: a store bills by the request, so its row
        // says how many it was sent and of what, as the store received them,
        // with the bytes they carried. The store is the set's only
        // destination, so the run ships straight to it and cuts no request
        // short: every one it counts, the store received.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var requests = (await SettledRowAsync(runtime, "cloud")).Requests;
        Assert.IsNotNull(requests);
        Assert.AreEqual(30, requests.Days);
        Assert.AreEqual(Store.Requests.Count(request => request.Method == "PUT"), requests.Puts);
        var received = Store.Requests;
        Assert.AreEqual(
            received.Count,
            requests.Puts + requests.Gets + requests.Heads + requests.Lists + requests.Deletes,
            $"every request the store received is counted, and nothing it did not: the store received {Received(received)}; "
            + $"the row counts {requests.Puts} put, {requests.Gets} get, {requests.Heads} head, {requests.Lists} list, {requests.Deletes} delete; "
            + $"in order: {string.Join("; ", received.Select(request => $"{request.Method} {request.Target} {request.Status}"))}");
        Assert.IsGreaterThan(0L, requests.BytesSent);

        // And the command line says it, under the store's row.
        var status = await StatusAsync(runtime);
        Assert.HasCount(1, status.Split('\n').Where(line => line.Contains("requests (30 days", StringComparison.Ordinal)));
        Assert.Contains($"{requests.Puts} put, {requests.Gets} get", status, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Status_SaysNothingOfRequests_ForALocalPathBesideTheStore()
    {
        // A local path bills nothing by the request, so its row says nothing
        // of it, and the command line says requests under the store's row
        // alone. Beside a local path the store is fed by the run's
        // write-behind, whose upload in flight the run's end cuts short
        // (ADR-0196 Amendment 6); one cut once its body was read whole is
        // counted, as the store may have taken it, so the row counts at least
        // what the store received and may count one it never did. The
        // write-behind sends one upload at a time and one run ends, so the
        // row counts at most one put more (ADR-0111 Amendment 2).
        WriteConfiguration(directShip: true, withVault: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var requests = (await RowAsync(runtime, "cloud")).Requests;
        Assert.IsNotNull(requests);
        var storePuts = Store.Requests.Count(request => request.Method == "PUT");
        Assert.IsGreaterThanOrEqualTo(storePuts, requests.Puts, "no put the store received goes uncounted");
        Assert.IsLessThanOrEqualTo(storePuts + 1, requests.Puts, "only the one upload the run's end cut short may be counted unreceived");
        Assert.IsNull((await RowAsync(runtime, "vault")).Requests);

        var status = await StatusAsync(runtime);
        Assert.HasCount(1, status.Split('\n').Where(line => line.Contains("requests (30 days", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task WhatTheStoreWasAsked_OutlivesTheService()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        StoreRequestsDescriptor? before;
        await using (var runtime = await StartAsync())
        {
            await StoreCredentialAsync(runtime);
            await BackUpAsync(runtime);
            before = (await SettledRowAsync(runtime, "cloud")).Requests;
        }

        await using var restarted = await StartAsync();
        var after = (await RowAsync(restarted, "cloud")).Requests;

        Assert.IsNotNull(before);
        Assert.AreEqual(before, after, "a restart neither loses what was counted nor counts it twice");
    }

    [TestMethod]
    public async Task Sync_ToAStoreThatArchivedTheReplicasFormat_SaysNothingRestoresFromThere_UntilItIsRehydrated()
    {
        // FR-DEST-020, ADR-0112: a lifecycle rule that moves every object past
        // an age moves the replica's format first, the oldest object it holds
        // and the first any opening of the replica reads. Nothing restores
        // from there then, not one file and not the set on a clean machine,
        // while every sync goes on landing its copy in sync.
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        Assert.IsNull((await RowAsync(runtime, "cloud")).ArchivedMetadata, "the premise: a store that archived nothing");
        var format = Store.KeysIn(Namespace).Single(key => key.EndsWith("/repository-format", StringComparison.Ordinal));
        Store.Archive(Namespace, format);

        var asked = Store.Requests.Count;
        await SyncAsync(runtime);

        var row = await RowAsync(runtime, "cloud");
        Assert.AreEqual("repository-format", row.ArchivedMetadata);
        Assert.IsNotNull(row.ArchivedMetadataSince);
        Assert.AreEqual(
            1,
            Store.Requests.Skip(asked).Count(request => request.Method == "HEAD" && request.Target.EndsWith("/repository-format", StringComparison.Ordinal)),
            "one head a pass is what it costs to know");
        var notice = ArchivedMetadataNotice(runtime);
        Assert.IsNotNull(notice, "a person learns before a restore does");
        Assert.Contains("repository-format", notice.Message, StringComparison.Ordinal);
        Assert.Contains("nothing can be restored", notice.Message, StringComparison.Ordinal);
        Assert.Contains("blobs/data/", notice.Message, StringComparison.Ordinal);

        await using (var listener = LocalServiceListener.Start(
            new ServiceCommandHandler(runtime, RemoteBindingState.Off), Harness.StateDirectory))
        {
            var status = await HostHarness.RunAsync(
                (a, o, e, c) => Cli.CliApplication.RunAsync(
                    a, new System.CommandLine.InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
                "status", "--state", Harness.StateDirectory);
            Assert.AreEqual(0, status.ExitCode, status.All);
            Assert.Contains("nothing restores from here", status.All, StringComparison.Ordinal);
        }

        Store.Archive(Namespace, format, ArchiveState.Rehydrated);
        await SyncAsync(runtime);

        Assert.IsNull((await RowAsync(runtime, "cloud")).ArchivedMetadata, "the object it named is served again");
        Assert.IsNull(ArchivedMetadataNotice(runtime));
    }

    [TestMethod]
    public async Task Sweep_ThatPassesOverAnArchivedMetadataBlob_SaysNothingRestoresFromThere_AndADataBlobDoesNot()
    {
        // FR-DEST-020, ADR-0112: a data blob held only archived costs the
        // files that need it, which a restore's plan names; a metadata blob
        // costs every restore, since a backup's tree is read from it.
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        foreach (var key in Store.KeysIn(Namespace).Where(key => key.Contains("/blobs/data/", StringComparison.Ordinal)))
        {
            Store.Archive(Namespace, key);
        }

        await VerifyAsync(runtime);
        Assert.IsNull((await RowAsync(runtime, "cloud")).ArchivedMetadata, "data held archived leaves the replica open");
        Assert.IsNull(ArchivedMetadataNotice(runtime));

        var meta = Store.KeysIn(Namespace).First(key => key.Contains("/blobs/meta/", StringComparison.Ordinal));
        Store.Archive(Namespace, meta);
        await VerifyAsync(runtime);

        Assert.AreEqual(meta[(meta.IndexOf("/blobs/meta/", StringComparison.Ordinal) + 1)..], (await RowAsync(runtime, "cloud")).ArchivedMetadata);
        Assert.IsNotNull(ArchivedMetadataNotice(runtime));

        Store.Archive(Namespace, meta, ArchiveState.Rehydrated);
        await SyncAsync(runtime);
        Assert.IsNull((await RowAsync(runtime, "cloud")).ArchivedMetadata, "the next sync asks after the object it named");
        Assert.IsNull(ArchivedMetadataNotice(runtime));
    }

    [TestMethod]
    public async Task Sync_WhoseReadBackMeetsAMetadataBlobArchivedOnArrival_SaysNothingRestoresFromThere()
    {
        // FR-DEST-020, ADR-0112: a rule on the replica's blobs moves its
        // metadata blobs with its data, and the first sync's read-back is the
        // first reader to meet one.
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        Store.ArchiveOnArrival = key => key.Contains("/blobs/", StringComparison.Ordinal);

        await BackUpAsync(runtime);

        StringAssert.StartsWith((await RowAsync(runtime, "cloud")).ArchivedMetadata, "blobs/meta/");
        Assert.IsNotNull(ArchivedMetadataNotice(runtime));
    }

    [TestMethod]
    public async Task Sync_AgainWithNothingNew_WritesNothing()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        var writesBefore = Store.Requests.Count(request => request.Method == "PUT");

        await SyncAsync(runtime);

        Assert.AreEqual("in-sync", (await RowAsync(runtime, "cloud")).State);
        Assert.AreEqual(
            writesBefore, Store.Requests.Count(request => request.Method == "PUT"),
            "a store that already holds everything is sent nothing");
    }

    [TestMethod]
    public async Task Sync_ToAStoreThatListsOutOfKeyOrder_IsFailed_NamingIt_AndDeletesNothing()
    {
        // A pass reads both stores' listings in step, and a key the store
        // lists out of its place would be read as one it does not hold
        // (ADR-0012 Amendment 13, ADR-0056 Amendment 3).
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        Assert.AreEqual("in-sync", (await RowAsync(runtime, "cloud")).State, "the premise: the store was in step before");
        var deletesBefore = Store.Requests.Count(request => request.Method == "DELETE");

        Store.ListsOutOfOrder = true;
        await SyncAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("failed", cloud.State);
        Assert.Contains("key order", cloud.Detail!, StringComparison.Ordinal);
        Assert.AreEqual(
            deletesBefore, Store.Requests.Count(request => request.Method == "DELETE"),
            "nothing is deleted on the strength of a listing out of order");
    }

    [TestMethod]
    public async Task Sync_WithNoCredentialStored_IsFailed_AndSaysHowToStoreOne()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await BackUpAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("failed", cloud.State);
        Assert.Contains(MissingCredentialWords, cloud.Detail!, StringComparison.Ordinal);
        Assert.Contains("destination-credentials", cloud.Detail!, StringComparison.Ordinal);
        Assert.IsEmpty(Store.Requests, "nothing is sent to a store the service cannot sign for");
    }

    [TestMethod]
    public async Task Sync_ToAnEndpointNothingAnswers_IsUnavailable_NotFailed()
    {
        // Unavailable is the gap closing itself when the store comes back
        // (FR-DEST-003); nothing here needs a person.
        WriteConfiguration(directShip: true, endpoint: EndpointAt(new Uri($"http://127.0.0.1:{LoopbackPorts.Refused}")));
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("unavailable", cloud.State, cloud.Detail);
    }

    [TestMethod]
    public async Task Sync_WithACredentialTheStoreRefuses_IsFailed_InTheStoresWords_AndNeverTheSecret()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime, RefusedSecret);
        await BackUpAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("failed", cloud.State, "a refused credential needs a person, not a retry");
        Assert.Contains(RefusalCode, cloud.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(RefusedSecret, cloud.Detail!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Probe_OfAStoreThatServes_IsViable_LeavesNothingThere_AndRecordsNoSuccess()
    {
        // FR-DEST-009: the store could take a backup, confirmed without
        // sending one, and reaching it is not syncing to it.
        WriteConfiguration(directShip: true);

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var line = await ProbeAsync(runtime);

        // A bucket and a container are each named as their kind is.
        Assert.EndsWith(
            DestinationProbe.ObjectStoreReached(runtime.Configuration.FindDestination("cloud")!), line, StringComparison.Ordinal);
        Assert.Contains("the credential is taken", line, StringComparison.Ordinal);
        Assert.IsNotEmpty(Store.Listings, "the probe asked the store");
        Assert.IsEmpty(Store.KeysIn(Namespace), "a probe leaves nothing there");
        Assert.IsNull(runtime.DestinationSync.Find(Harness.DocsSetId, "cloud")?.LastSuccessAt);
    }

    [TestMethod]
    public async Task Probe_WithNoCredentialStored_IsFailed_AndSaysHowToStoreOne()
    {
        WriteConfiguration(directShip: true);

        await using var runtime = await StartAsync();
        var line = await ProbeAsync(runtime);

        Assert.Contains(MissingCredentialWords, line, StringComparison.Ordinal);
        Assert.Contains("destination-credentials", line, StringComparison.Ordinal);
        Assert.AreEqual(DestinationSyncState.Failed, Pair(runtime, "cloud").State);
        Assert.IsEmpty(Store.Requests, "nothing is sent to a store the service cannot sign for");
    }

    [TestMethod]
    public async Task Probe_OfAnEndpointNothingAnswers_IsUnavailable_NotFailed()
    {
        WriteConfiguration(directShip: true, endpoint: EndpointAt(new Uri($"http://127.0.0.1:{LoopbackPorts.Refused}")));

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var line = await ProbeAsync(runtime);

        Assert.Contains("could not reach", line, StringComparison.Ordinal);
        var record = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Unavailable, record.State, record.LastError);
    }

    [TestMethod]
    public async Task Probe_OfAStoreTooBusyToServe_IsUnavailable_NotFailed()
    {
        // The probe records what the sync would (ADR-0035): a store too busy
        // to serve is a gap that closes itself (FR-DEST-003, FR-QUOTA-001),
        // and nobody is sent looking for a fault to fix.
        WriteConfiguration(directShip: true);

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        Store.FailFrom(servedFirst: 0, 503, BusyCode);
        var line = await ProbeAsync(runtime);

        Assert.Contains("did not serve the probe", line, StringComparison.Ordinal);
        Assert.Contains(BusyCode, line, StringComparison.Ordinal);
        var record = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Unavailable, record.State, record.LastError);
    }

    [TestMethod]
    public async Task Probe_WithACredentialTheStoreRefuses_IsFailed_InTheStoresWords_AndNeverTheSecret()
    {
        WriteConfiguration(directShip: true);

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime, RefusedSecret);
        var line = await ProbeAsync(runtime);

        Assert.Contains(RefusalCode, line, StringComparison.Ordinal);
        Assert.DoesNotContain(RefusedSecret, line, StringComparison.Ordinal);
        var record = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Failed, record.State, "a refused credential needs a person, not a retry");
    }

    [TestMethod]
    public async Task Restore_AfterThisMachinesMetadataIsLost_FindsTheReplicaUnderThePrefix_AndBringsTheFilesBack()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        string snapshotId;
        await using (var runtime = await StartAsync())
        {
            await StoreCredentialAsync(runtime);
            await BackUpAsync(runtime);
            Assert.AreEqual("in-sync", (await RowAsync(runtime, "cloud")).State);

            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            var set = await Harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout);
            snapshotId = Assert.ContainsSingle(set.Snapshots).SnapshotId;
            await handler.ExecuteAsync(new CloseRestoreSourceCommand(set.SourceId), Timeout);
        }

        // Nothing local maps the set to its repository any more: the replica
        // is found by listing what the prefix holds.
        Directory.Delete(Harness.MetadataPath, recursive: true);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        await using (var runtime = await StartAsync())
        {
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            var replica = await Harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", "cloud", Timeout);
            Assert.AreEqual("cloud", replica.Location);
            Assert.AreEqual(snapshotId, Assert.ContainsSingle(replica.Snapshots).SnapshotId);

            var restored = Path.Combine(Harness.WorkPath, "from-cloud");
            Assert.IsInstanceOfType<RestoreResult>(
                await handler.ExecuteAsync(
                    new RunRestoreCommand(snapshotId, null, restored, Source: replica.SourceId, InPlace: true),
                    Timeout),
                out var restore);
            Assert.AreEqual("complete", restore.Outcome);
            Assert.AreEqual("alpha", File.ReadAllText(Path.Combine(restored, "docs", "a.txt")));
            Assert.AreEqual(new string('b', 40_000), File.ReadAllText(Path.Combine(restored, "docs", "b.txt")));
        }
    }

    [TestMethod]
    public async Task Plan_FromTheStore_NamesWhatItHoldsOnlyInAnArchivalTier_AndTheRunSaysWhyItFails()
    {
        // A lifecycle rule that moves old objects to an archival tier is a
        // line in the store's settings; the restore that meets them comes
        // months later, and a plan is where a person can still do something
        // about it (FR-RST-003, ADR-0103).
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        Assert.AreEqual("in-sync", (await RowAsync(runtime, "cloud")).State);
        foreach (var key in Store.KeysIn(Namespace).Where(key => key.Contains("/blobs/data/", StringComparison.Ordinal)))
        {
            Store.Archive(Namespace, key);
        }

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var replica = await Harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", "cloud", Timeout);
        var snapshotId = Assert.ContainsSingle(replica.Snapshots).SnapshotId;
        Assert.IsInstanceOfType<RestorePlanResult>(
            await handler.ExecuteAsync(new PlanRestoreCommand(snapshotId, null, Source: replica.SourceId), Timeout),
            out var plan);

        Assert.IsEmpty(plan.MissingObjects, "an archived object is held, not lost");
        CollectionAssert.AreEquivalent(new[] { "docs/a.txt", "docs/b.txt" }, plan.ArchivedObjects?.ToArray());

        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(
                new RunRestoreCommand(snapshotId, null, Path.Combine(Harness.WorkPath, "from-cold"), Source: replica.SourceId, InPlace: true),
                Timeout),
            out var restore);
        Assert.AreNotEqual("complete", restore.Outcome);
        Assert.Contains(line => line.Contains("archival", StringComparison.Ordinal), restore.FailedSample ?? []);
    }

    [TestMethod]
    public async Task Sync_RetiresAtTheStore_TheDeltasItsCheckpointCarries_AndTheStoreAloneStillRestoresThem()
    {
        // FR-MAN-017: the store decides from what it holds itself, after the
        // copy has brought it level, and lets go only what a checkpoint there
        // carries.
        WriteConfiguration(directShip: true);
        var at = DateTimeOffset.Now;

        string firstSnapshot;
        await using (var runtime = await StartAsync(checkpointThreshold: 2))
        {
            await StoreCredentialAsync(runtime);
            Harness.WriteSourceFile("docs/a.txt", "alpha");
            await BackUpAsync(runtime, at);
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            var set = await Harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout);
            firstSnapshot = Assert.ContainsSingle(set.Snapshots).SnapshotId;
            await handler.ExecuteAsync(new CloseRestoreSourceCommand(set.SourceId), Timeout);

            Harness.WriteSourceFile("docs/b.txt", "bravo");
            await BackUpAsync(runtime, at.AddHours(2));
            var deltasBefore = Store.KeysIn(Namespace).Count(key => key.Contains("/index/delta/", StringComparison.Ordinal));

            Harness.WriteSourceFile("docs/c.txt", "charlie");
            await BackUpAsync(runtime, at.AddHours(4));

            Assert.AreEqual("in-sync", (await RowAsync(runtime, "cloud")).State);
            var deltasAfter = Store.KeysIn(Namespace).Count(key => key.Contains("/index/delta/", StringComparison.Ordinal));
            Assert.AreEqual(
                deltasBefore + 1 - 2, deltasAfter,
                "The third run's delta arrives, and the two the second run's checkpoint carries go.");
            Assert.IsTrue(
                Store.Requests.Any(request => request.Method == "DELETE" && request.Target.Contains("/index/delta/", StringComparison.Ordinal)),
                "The deltas went from the store by being deleted there.");
        }

        Directory.Delete(Harness.MetadataPath, recursive: true);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        await using (var runtime = await StartAsync())
        {
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            var replica = await Harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", "cloud", Timeout);
            var restored = Path.Combine(Harness.WorkPath, "from-cloud");
            Assert.IsInstanceOfType<RestoreResult>(
                await handler.ExecuteAsync(
                    new RunRestoreCommand(firstSnapshot, null, restored, Source: replica.SourceId, InPlace: true),
                    Timeout),
                out var restore);
            Assert.AreEqual("complete", restore.Outcome);
            Assert.AreEqual("alpha", File.ReadAllText(Path.Combine(restored, "docs", "a.txt")));
        }
    }

    [TestMethod]
    public async Task Sync_ThatSkips_ListsNoDeltaAtTheStore()
    {
        // A pass with nothing published since costs its sequence read, and
        // retirement adds nothing to that: whatever the plane let go was
        // already let go here by the pass that copied its checkpoint.
        WriteConfiguration(directShip: true);
        var at = DateTimeOffset.Now;
        await using var runtime = await StartAsync(checkpointThreshold: 2);
        await StoreCredentialAsync(runtime);
        foreach (var name in (string[])["a", "b", "c"])
        {
            Harness.WriteSourceFile($"docs/{name}.txt", $"the {name} run");
            await BackUpAsync(runtime, at);
            at = at.AddHours(2);
        }

        Assert.IsTrue(
            Store.Requests.Any(request => request.Method == "DELETE" && request.Target.Contains("/index/delta/", StringComparison.Ordinal)),
            "the premise: the store retired in a sync");
        var reconciledAt = Pair(runtime, "cloud").LastReconciledAt;
        var mark = Store.Listings.Count;

        var sync = FanOut.Enqueue(runtime, Assert.ContainsSingle(runtime.Configuration.BackupSets), "cloud", at, userInitiated: true);
        Assert.IsNotNull(sync);
        await sync.WaitAsync(Timeout);

        var row = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.InSync, row.State, row.LastError);
        Assert.AreEqual(reconciledAt, row.LastReconciledAt, "the premise: the pass skipped");
        Assert.AreEqual((ulong)at.ToUnixTimeMilliseconds(), row.LastAttemptAt);
        var deltaListings = Store.Listings.Skip(mark)
            .Count(listing => Uri.UnescapeDataString(listing.Target).Contains("index/delta/", StringComparison.Ordinal));
        Assert.AreEqual(0, deltaListings, "a skipping pass listed the store's deltas");
    }

    [TestMethod]
    public async Task DirectShip_TheRunLeavesTheStore_ToTheSyncThatFollowsIt()
    {
        // The run writes through the destinations it can ship to and leaves
        // the store behind rather than failed; the catch-up after it copies
        // what the run shipped, so the store is current when the pass ends.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        Assert.AreEqual("in-sync", (await RowAsync(runtime, "vault")).State);
        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", cloud.State, cloud.Detail);
        Assert.IsTrue(cloud.HoldsNewest, "the store holds the newest backup whole");
        Assert.IsNotEmpty(Store.KeysIn(Namespace));
    }

    [TestMethod]
    public async Task DirectShip_BesideALocalPath_TheRunSendsItsBlobsOnToTheStore_AsItGoes()
    {
        // The run alone, with no pass after it. It lands on the local path
        // and sends each blob on to the store behind it: the local path's
        // snapshot waits until a blob is at the store, which only an upload
        // made during the run can have put there. The snapshot and the index
        // are the sync's to send, so the store never holds a backup whose
        // blobs it lacks, and the store stays behind until that sync.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        WriteFiles();
        var aBlobWentUpFirst = false;

        await using var runtime = await StartAsync(replicaStoreDecorator: (name, store) => name == "vault"
            ? new DeferringObjectStore(store, IsSnapshotKey, async () =>
                aBlobWentUpFirst = await EventuallyAsync(() => Store.KeysIn(Namespace).Any(IsDataBlob)))
            : store);
        await StoreCredentialAsync(runtime);
        var outcome = await RunAloneAsync(runtime);

        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.IsTrue(aBlobWentUpFirst, "a data blob reached the store while the run went on");
        var others = Store.KeysIn(Namespace).Where(key => !key.Contains("/blobs/", StringComparison.Ordinal)).ToList();
        Assert.IsEmpty(others, $"only blobs go up with the run: {string.Join(", ", others)}");
        Assert.AreEqual(DestinationSyncState.InSync, Pair(runtime, "vault").State, Pair(runtime, "vault").LastError);
        var cloud = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Behind, cloud.State, cloud.LastError);
        Assert.Contains("went up as the run went", cloud.LastError!, StringComparison.Ordinal);
        Assert.IsEmpty(MetadataBlobsHere(), "beside a local path the trees are read there, and none is kept here");
    }

    [TestMethod]
    public async Task DirectShip_BesideALocalPath_AStoreThatTakesNoUpload_NeverHoldsTheRun()
    {
        // The store holds every upload unanswered, and the local path's
        // snapshot waits until one is being held, so the run reaches its end
        // with an upload in flight. It ends all the same, the store behind;
        // the sync after it brings the store current once it answers.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        WriteFiles();
        Store.HoldPuts();

        await using var runtime = await StartAsync(replicaStoreDecorator: (name, store) => name == "vault"
            ? new DeferringObjectStore(store, IsSnapshotKey, () => WithinAsync(Store.APutIsHeld))
            : store);
        await StoreCredentialAsync(runtime);
        var outcome = await RunAloneAsync(runtime, TimeSpan.FromMinutes(1));

        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.IsTrue(Store.APutIsHeld.IsCompleted, "the run sent the store a blob as it went");
        Assert.AreEqual(DestinationSyncState.InSync, Pair(runtime, "vault").State, Pair(runtime, "vault").LastError);
        Assert.AreEqual(DestinationSyncState.Behind, Pair(runtime, "cloud").State, Pair(runtime, "cloud").LastError);

        Store.ReleasePuts();
        await SyncAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", cloud.State, cloud.Detail);
        Assert.IsTrue(cloud.HoldsNewest, "the store holds the newest backup whole");
    }

    [TestMethod]
    public async Task DirectShip_BesideALocalPath_AStoreThatRefusesAnUpload_IsSentNothingMore_AndTheRunGoesOn()
    {
        // The store refuses the first blob the run sends it, and the local
        // path's snapshot waits until it has. The run sends the store nothing
        // more, ends as it would have, and leaves the store behind saying
        // why; once the store takes uploads again the sync brings it current.
        // The refusal reaches the client a while after the store recorded
        // it, so the snapshot waits on the run having said it stopped
        // sending: a run ended first cuts the upload short, and that says
        // nothing of why.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        WriteFiles();
        Store.FailFrom(servedFirst: 0, 403, RefusalCode, method: "PUT");
        Store.AnswerFaultsAfter(TimeSpan.FromSeconds(2));
        using var logging = LoggingComposition.Create(new LoggingOptions { Default = LogLevel.Information, RingCapacity = 4096 });

        await using var runtime = await StartAsync(
            replicaStoreDecorator: (name, store) => name == "vault"
                ? new DeferringObjectStore(store, IsSnapshotKey, () => EventuallyAsync(() =>
                    logging.Ring.Read(0, 4096, LogLevel.Information).Records.Any(record => record.EventId == WriteBehindStopped)))
                : store,
            logging: logging);
        await StoreCredentialAsync(runtime);
        var outcome = await RunAloneAsync(runtime);

        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.AreEqual(DestinationSyncState.InSync, Pair(runtime, "vault").State, Pair(runtime, "vault").LastError);
        var behind = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Behind, behind.State, behind.LastError);
        Assert.Contains(RefusalCode, behind.LastError!, StringComparison.Ordinal);
        var sent = Store.Requests.Where(request => request.Method == "PUT")
            .Select(request => request.Target).Distinct(StringComparer.Ordinal).ToList();
        Assert.ContainsSingle(sent, $"the run sent nothing more once the store refused a blob: {string.Join(", ", sent)}");
        Assert.IsEmpty(Store.KeysIn(Namespace), "the store took nothing");

        Store.Recover();
        await SyncAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", cloud.State, cloud.Detail);
        Assert.IsTrue(cloud.HoldsNewest, "the store holds the newest backup whole");
    }

    [TestMethod]
    public async Task DirectShip_BesideALocalPath_ABackgroundRunsUploadsToTheStore_GoThroughItsTransferLimit_AndAPersonsDoNot()
    {
        // What a scheduled run sends the store as it goes is that job's
        // traffic to the store, so it goes through the store's one limiter,
        // as the sync's would (NFR-PERF-013); a person's run is never paced.
        // The limit is generous, so nothing waits on the clock: what the
        // limiter counts is what went through it. The local path's snapshot
        // waits for an upload to land, so each run is seen to send.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true, storeTransferLimit: "64 MiB/s");
        WriteFiles();
        var dataBlobsBefore = 0;

        await using var runtime = await StartAsync(replicaStoreDecorator: (name, store) => name == "vault"
            ? new DeferringObjectStore(store, IsSnapshotKey, () => EventuallyAsync(() =>
                Store.KeysIn(Namespace).Count(IsDataBlob) > Volatile.Read(ref dataBlobsBefore)))
            : store);
        await StoreCredentialAsync(runtime);
        var limiter = runtime.Pacing.ForDestination(runtime.Configuration.FindDestination("cloud")!);
        Assert.IsNotNull(limiter, "the premise: the store has a transfer limit");

        var scheduled = await RunAloneAsync(runtime, userInitiated: false);
        Assert.AreEqual("ran", scheduled.Outcome, scheduled.Detail);
        Assert.IsGreaterThan(0, Store.KeysIn(Namespace).Count(IsDataBlob), "the premise: the scheduled run sent the store a blob");
        var paced = limiter.BytesPaced;
        Assert.IsGreaterThan(0L, paced, "a scheduled run's uploads to the store went through its limit");

        Volatile.Write(ref dataBlobsBefore, Store.KeysIn(Namespace).Count(IsDataBlob));
        Harness.WriteSourceFile("docs/c.txt", new string('c', 30_000));
        var persons = await RunAloneAsync(runtime);
        Assert.AreEqual("ran", persons.Outcome, persons.Detail);
        Assert.IsGreaterThan(dataBlobsBefore, Store.KeysIn(Namespace).Count(IsDataBlob), "the premise: the person's run sent the store a blob");
        Assert.AreEqual(paced, limiter.BytesPaced, "a person's run is never paced");
    }

    [TestMethod]
    public async Task DirectShip_BesideALocalPath_AStoreWhoseCredentialIsDamaged_DoesNotFailTheRun()
    {
        // The run opens the store to send it blobs, and a credential that no
        // longer reads is the store's fault, never the run's: the sync after
        // the run is where it is met and said. Before the run sent the store
        // anything it never opened it, and a run beside a local path must not
        // have gained a way to fail that it did not have.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        File.WriteAllText(
            Path.Combine(Harness.StateDirectory, "destination-credentials", $"{CloudId}.json"), "{ not a credential");
        var outcome = await RunAloneAsync(runtime);

        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.AreEqual(DestinationSyncState.InSync, Pair(runtime, "vault").State, Pair(runtime, "vault").LastError);
        Assert.AreEqual(DestinationSyncState.Behind, Pair(runtime, "cloud").State, Pair(runtime, "cloud").LastError);
        Assert.IsEmpty(Store.Requests, "nothing is sent under a credential that does not read");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ShipsTheBackupThere_AndKeepsNoDataHere()
    {
        // A set whose only destination is the store: the run writes its blobs
        // there as it goes, and the machine keeps the metadata alone. With
        // nowhere else to land, a run that did not write through would fail.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var cloud = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", cloud.State, cloud.Detail);
        Assert.IsTrue(cloud.HoldsNewest, "the store holds the newest backup whole");
        Assert.IsTrue(Store.KeysIn(Namespace).Any(IsDataBlob), "the data is at the store");
        var here = DataBlobsHere();
        Assert.IsEmpty(here, $"no data blob is kept on this machine: {string.Join(", ", here)}");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ABackupAfterAnother_PutsOnlyWhatIsNew()
    {
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        var before = Store.KeysIn(Namespace).ToHashSet(StringComparer.Ordinal);
        var mark = Store.Requests.Count;

        Harness.WriteSourceFile("docs/c.txt", new string('c', 30_000));
        await BackUpAsync(runtime, start.AddHours(1));

        var put = Store.Requests.Skip(mark).Where(Landed).Select(request => Uri.UnescapeDataString(request.Target)).ToList();
        Assert.IsTrue(put.Any(IsDataBlob), $"the new file's blob went to the store: {string.Join(", ", put)}");
        Assert.IsFalse(
            put.Any(target => before.Any(key => target.EndsWith(key, StringComparison.Ordinal))),
            $"nothing the store already held was put again: {string.Join(", ", put)}");
        Assert.IsEmpty(DataBlobsHere());
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ABackupAfterAnother_ReadsNoFolderTreeFromTheStore()
    {
        // The folder trees a backup builds on are metadata blobs. A set whose
        // stores are all it has keeps a copy of each one it ships here
        // (ADR-0196 Amendment 3), so the next backup reads them here and asks
        // the store for none. The data stays at the store alone.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        var mark = Store.Requests.Count;

        Harness.WriteSourceFile("docs/c.txt", new string('c', 30_000));
        await BackUpAsync(runtime, start.AddHours(1));

        var asked = Store.Requests.Skip(mark)
            .Select(request => $"{request.Method} {Uri.UnescapeDataString(request.Target)}")
            .ToList();
        Assert.IsFalse(
            asked.Any(request => request.StartsWith("GET ", StringComparison.Ordinal) && IsMetadataBlob(request)),
            $"the backup read a folder tree from the store: {string.Join(", ", asked)}");
        var here = MetadataBlobsHere();
        Assert.IsNotEmpty(here, "the set's metadata blobs are kept here");
        CollectionAssert.AreEquivalent(
            MetadataBlobsAtTheStore(), here, "each metadata blob at the store is kept here, and nothing else");
        Assert.IsEmpty(DataBlobsHere(), "the data stays at the store alone");

        // A copy here is never listed: a listing of the set's archive says
        // what the store holds, each key once.
        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        var listed = new List<string>();
        await foreach (var entry in archive!.Store.ListAsync(ObjectPrefix.All, ListOptions.Default, Timeout))
        {
            listed.Add(entry.Key.Value);
        }

        Assert.HasCount(
            listed.Distinct(StringComparer.Ordinal).Count(), listed, "a key is listed twice, a copy here beside the store's");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_AMetadataBlobPutOutsideARun_IsKeptHereToo()
    {
        // Compaction writes the blobs it packs through the sink outside a
        // run, and a tree it moves is read at its new key after it. The copy
        // of one put then is kept here as a backup's is.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        var key = ObjectKey.Parse("blobs/meta/aaaa/" + new string('a', 26));
        var put = await archive!.Store.PutAsync(
            key, _ => ValueTask.FromResult<Stream>(new MemoryStream([1, 2, 3])), PutConditions.IfNotExists, Timeout);

        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        Assert.Contains(key.Value, MetadataBlobsAtTheStore(), "the premise: the put reached the store");
        Assert.Contains(key.Value, MetadataBlobsHere(), "a metadata blob put outside a run is kept here too");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ATreeWithNoCopyHere_IsKeptOnceReadFromTheStore()
    {
        // A set made direct-ship before it kept its trees, or healed from a
        // replica, has none of the trees it built on here. Each one a backup
        // reads from the store is kept once it verifies, so the backup after
        // reads none (ADR-0196 Amendment 5).
        //
        // A backup reads the trees it builds on where it takes the folders
        // its change journal did not name as its last snapshot held them; one
        // that walks in full reads none. The journal here always answers, as
        // one that can say what changed does: a real one on a volume where
        // other tests make and delete folders may doubt, and its backup walk
        // in full (ADR-0187 Amendment 2), which leaves this test nothing to
        // keep.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync(changeJournal: new NamingJournal("docs"));
        await StoreCredentialAsync(runtime);
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        Directory.Delete(Path.Combine(Harness.StateDirectory, "sets", Harness.DocsSetId, "blobs"), recursive: true);
        Assert.IsEmpty(MetadataBlobsHere(), "the premise: no tree is kept here");

        Harness.WriteSourceFile("docs/c.txt", new string('c', 30_000));
        var mark = Store.Requests.Count;
        await BackUpAsync(runtime, start.AddHours(1));
        Assert.IsTrue(
            Store.Requests.Skip(mark).Any(request =>
                request.Method == "GET" && IsMetadataBlob(Uri.UnescapeDataString(request.Target))),
            "the premise: the backup read the trees it builds on from the store");
        var readAgain = Store.Requests.Skip(mark)
            .Where(request => request.Method == "GET" && IsMetadataBlob(Uri.UnescapeDataString(request.Target)))
            .GroupBy(request => Uri.UnescapeDataString(request.Target), StringComparer.Ordinal)
            .Where(reads => reads.Count() > 1)
            .Select(reads => $"{reads.Key} ({reads.Count()} times)")
            .ToList();
        Assert.IsEmpty(readAgain, "a tree once kept is read here, not from the store again");
        CollectionAssert.AreEquivalent(
            MetadataBlobsAtTheStore(), MetadataBlobsHere(), "each tree read from the store is kept here, with those shipped");

        Harness.WriteSourceFile("docs/d.txt", new string('d', 30_000));
        mark = Store.Requests.Count;
        await BackUpAsync(runtime, start.AddHours(2));
        var asked = Store.Requests.Skip(mark)
            .Select(request => $"{request.Method} {Uri.UnescapeDataString(request.Target)}")
            .ToList();
        Assert.IsFalse(
            asked.Any(request => request.StartsWith("GET ", StringComparison.Ordinal) && IsMetadataBlob(request)),
            $"the backup after read a folder tree from the store: {string.Join(", ", asked)}");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ADamagedTreeReadFromTheStore_IsNotKeptHere()
    {
        // A copy is answered before the store, so one kept damaged would be
        // read for ever, even once the store's object was repaired. A tree
        // read from the store is kept only once it verifies.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        Directory.Delete(Path.Combine(Harness.StateDirectory, "sets", Harness.DocsSetId, "blobs"), recursive: true);

        var stored = Store.KeysIn(Namespace).First(IsMetadataBlob);
        var damaged = Store.ObjectIn(Namespace, stored)!;
        damaged[damaged.Length / 2] ^= 0x5A;
        Store.Overwrite(Namespace, stored, damaged);
        var key = ObjectKey.Parse(stored[stored.IndexOf("blobs/meta/", StringComparison.Ordinal)..]);

        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        using (var read = await archive!.Store.OpenReadAsync(key, range: null, Timeout))
        {
            Assert.AreEqual(OpenReadOutcome.Found, read.Outcome, "the read is still answered, from the store");
        }

        Assert.DoesNotContain(key.Value, MetadataBlobsHere(), "a tree that does not verify is not kept here");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ASoundTreeUnderAnotherTreesKey_IsNotKeptHere()
    {
        // Whole and authentic is not enough: a store that answers one tree's
        // key with another sound tree would have the wrong tree kept under
        // it, and read for ever. The check binds a tree to the key it is read
        // under.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var start = DateTimeOffset.Now;
        await BackUpAsync(runtime, start);
        Harness.WriteSourceFile("docs/c.txt", new string('c', 30_000));
        await BackUpAsync(runtime, start.AddHours(1));
        Directory.Delete(Path.Combine(Harness.StateDirectory, "sets", Harness.DocsSetId, "blobs"), recursive: true);

        var trees = Store.KeysIn(Namespace).Where(IsMetadataBlob).ToList();
        Assert.IsGreaterThanOrEqualTo(2, trees.Count, "the premise: two trees at the store");
        Store.Overwrite(Namespace, trees[1], Store.ObjectIn(Namespace, trees[0])!);
        var key = ObjectKey.Parse(trees[1][trees[1].IndexOf("blobs/meta/", StringComparison.Ordinal)..]);

        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        using (var read = await archive!.Store.OpenReadAsync(key, range: null, Timeout))
        {
            Assert.AreEqual(OpenReadOutcome.Found, read.Outcome, "the read is still answered, from the store");
        }

        Assert.DoesNotContain(key.Value, MetadataBlobsHere(), "a tree read under another tree's key is not kept here");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ARetentionTrim_DeletesTheFolderTreesItDrops_HereAsAtTheStore()
    {
        // What retention drops is deleted at the store and here alike, so
        // the copies kept here are never more than the store holds.
        WriteConfiguration(
            directShip: true, storeOnly: true,
            setRetention: new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 });
        WriteFiles();

        CaptureDay.HoldToOneDay();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await Harness.ReclaimGrantAsync(handler, Timeout);

        // As ADR-0046's drill: an apply tombstones what expired, a later
        // backup is its grace, and the next apply sweeps it.
        var start = DateTimeOffset.Now;
        var peak = 0;
        for (var run = 0; run < 4; run++)
        {
            Harness.WriteSourceFile("docs/a.txt", $"the words of run {run}");
            await BackUpAsync(runtime, start.AddHours(run));
            peak = Math.Max(peak, MetadataBlobsAtTheStore().Count);
            if (run > 0)
            {
                Assert.IsInstanceOfType<RetentionResult>(
                    await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout));
            }
        }

        var atTheStore = MetadataBlobsAtTheStore();
        Assert.IsLessThan(peak, atTheStore.Count, "the premise: the trim deleted folder trees at the store");
        CollectionAssert.AreEquivalent(
            atTheStore, MetadataBlobsHere(), "what the trim deleted at the store is deleted here, and what it kept is kept");
    }

    [TestMethod]
    public async Task Staging_ToTheStoreAlone_MadeDirectShip_KeepsTheStagingArchivesTrees()
    {
        // The staging archive holds every folder tree the set wrote, so the
        // switch copies them into the metadata store with the metadata, and
        // the backups after it read their trees here, not at the store.
        WriteConfiguration(directShip: false);
        WriteFiles();
        var start = DateTimeOffset.Now;
        await OlderBuildStaging.BackUpAsync(Harness);

        // The backup alone, with no pass around it: while the staging archive
        // remains, the sync after each run reads the store back to prove it
        // holds what was shipped, which is the store's to answer.
        WriteConfiguration(directShip: true, storeOnly: true);
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);

        // The store holds the staging archive's history, as the older build's
        // sync left it.
        var seeding = await Scheduler.RunPassAsync(runtime, start.AddMinutes(30), Timeout);
        await seeding.Transfers.WaitAsync(Timeout);
        Harness.WriteSourceFile("docs/c.txt", new string('c', 30_000));
        var mark = Store.Requests.Count;
        var outcome = await Scheduler.Enqueue(
            runtime, runtime.Configuration.BackupSets.Single(), start.AddHours(1), userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);

        var asked = Store.Requests.Skip(mark)
            .Select(request => $"{request.Method} {Uri.UnescapeDataString(request.Target)}")
            .ToList();
        Assert.IsFalse(
            asked.Any(request => request.StartsWith("GET ", StringComparison.Ordinal) && IsMetadataBlob(request)),
            $"the backup after the switch read a folder tree from the store: {string.Join(", ", asked)}");
        CollectionAssert.AreEquivalent(
            MetadataBlobsAtTheStore(), MetadataBlobsHere(), "each tree at the store is kept here, and nothing else");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_RestoresFromIt()
    {
        // Nothing on this machine holds the data, so the set's own archive is
        // read from the store.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var source = await Harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout);
        var snapshotId = Assert.ContainsSingle(source.Snapshots).SnapshotId;
        var restored = Path.Combine(Harness.WorkPath, "from-the-set");
        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(
                new RunRestoreCommand(snapshotId, null, restored, Source: source.SourceId, InPlace: true), Timeout),
            out var restore);
        Assert.AreEqual("complete", restore.Outcome);
        Assert.AreEqual(0L, restore.ReadAround, "every record came from the set's own archive, not read around as missing");
        Assert.AreEqual("alpha", File.ReadAllText(Path.Combine(restored, "docs", "a.txt")));
        Assert.AreEqual(new string('b', 40_000), File.ReadAllText(Path.Combine(restored, "docs", "b.txt")));
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_ARetentionReport_WalksTheFolderTreesKeptHere()
    {
        // Retention's walk reads the folder trees out of metadata blobs, and
        // outside a run it reads them through the sink alone, with no copies
        // of the set's to fall back on. They are kept here (ADR-0196
        // Amendment 3), so the walk asks the store for none.
        WriteConfiguration(directShip: true, storeOnly: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var mark = Store.Requests.Count;
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: false), Timeout), out var report);

        var lines = string.Join(" | ", report.Lines);
        Assert.DoesNotContain("would not walk", lines, StringComparison.Ordinal);
        Assert.DoesNotContain("could not", lines, StringComparison.OrdinalIgnoreCase);
        Assert.IsFalse(
            Store.Requests.Skip(mark).Any(request =>
                request.Method == "GET" && IsMetadataBlob(Uri.UnescapeDataString(request.Target))),
            "the report read a folder tree from the store");
    }

    [TestMethod]
    public async Task DirectShip_ToTheStoreAlone_WhenNothingAnswers_TheRunFails_AndSaysWhere()
    {
        // The trade a set with no local copy makes (ADR-0046): with its one
        // destination away there is nowhere to write, and the run says so.
        WriteConfiguration(directShip: true, storeOnly: true, endpoint: EndpointAt(new Uri($"http://127.0.0.1:{LoopbackPorts.Refused}")));
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);

        Assert.AreEqual("failed", outcome.Outcome);
        Assert.Contains("cloud", outcome.Detail!, StringComparison.Ordinal);
        Assert.IsEmpty(DataBlobsHere());
    }

    [TestMethod]
    public async Task Drill_OnTheStore_BringsASampleBackFromIt()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<DrillResult>(
            await handler.ExecuteAsync(new RunDrillCommand("docs", "cloud"), Timeout), out var drilled);

        Assert.AreEqual(0, drilled.Failed, string.Join(" | ", drilled.Lines));
        Assert.AreEqual(0, drilled.NotDrilled, string.Join(" | ", drilled.Lines));
        var record = runtime.DestinationSync.Find(Harness.DocsSetId, "cloud");
        Assert.IsNotNull(record?.DrilledAt);
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
        Assert.DoesNotContain("archival tier", record.DrillLimit ?? string.Empty, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Drill_OfAStoreHoldingTheSampledContentOnlyArchived_PassesWithAStatedLimit_AskingForNoneOfIt()
    {
        // A lifecycle rule moved the replica's data blobs to an archival tier
        // (ADR-0105). A restore of the sample would be refused, which is no
        // damage: the road back is proved as far as the content, and the
        // drill says what it could not read.
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        var data = Store.KeysIn(Namespace).Where(key => key.Contains("/blobs/data/", StringComparison.Ordinal)).ToList();
        foreach (var key in data)
        {
            Store.Archive(Namespace, key);
        }

        var asked = Store.Requests.Count;
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<DrillResult>(
            await handler.ExecuteAsync(new RunDrillCommand("docs", "cloud"), Timeout), out var drilled);

        Assert.AreEqual(0, drilled.Failed, string.Join(" | ", drilled.Lines));
        var record = Pair(runtime, "cloud");
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
        Assert.IsNotNull(record.DrillLimit, "a pass that read none of the content says so");
        Assert.Contains("archival tier", record.DrillLimit, StringComparison.Ordinal);
        Assert.IsFalse(record.DrillContentSealed, "a sample held only archived is a limit, and not the sealed content");
        Assert.IsGreaterThan(0, record.DrillFiles, "the sampled files are proved as far as their content");
        Assert.IsFalse(
            Store.Requests.Skip(asked).Any(request => request.Method == "GET" && data.Any(key => request.Target.Contains(key, StringComparison.Ordinal))),
            "nothing asks the store for what it said it will not serve");
        Assert.IsFalse(
            runtime.Notices.Unacknowledged.Any(notice => notice.Key.StartsWith("drill-failed:", StringComparison.Ordinal)),
            "an archived sample is not a drill that could not restore");
        Assert.IsNotNull(ArchivedNotice(runtime), "the drill is one of the replica's readers");
    }

    [TestMethod]
    public async Task Drill_OfAStoreMissingAnObjectASampledFileNeeds_StillFails()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        foreach (var key in Store.KeysIn(Namespace).Where(key => key.Contains("/blobs/data/", StringComparison.Ordinal)).ToList())
        {
            Store.Remove(Namespace, key);
        }

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<DrillResult>(
            await handler.ExecuteAsync(new RunDrillCommand("docs", "cloud"), Timeout), out var drilled);

        Assert.AreEqual(1, drilled.Failed, string.Join(" | ", drilled.Lines));
        var record = Pair(runtime, "cloud");
        Assert.IsNotNull(record.DrillFailure, "an object gone is damage, however the drill finds it");
        Assert.Contains("missing", record.DrillFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("a.txt", record.DrillFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("b.txt", record.DrillFailure, StringComparison.Ordinal);
        Assert.IsNull(record.DrillLimit);
    }

    [TestMethod]
    public async Task Drill_TheScheduleLeavesAStoreWithNoStatedCadence_Alone()
    {
        // A drill reads from the store, and every read is a request the
        // provider may charge for: a standing cost the person who declared
        // the store chooses, so it is never defaulted onto one the way it is
        // onto a local path. Absent means never.
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);

        var record = runtime.DestinationSync.Find(Harness.DocsSetId, "cloud");
        Assert.IsNotNull(record?.LastSuccessAt, "the sync must have reached the store, or the case proves nothing");
        Assert.IsNull(record.DrilledAt, "a store with no stated cadence must not be drilled");
        Assert.IsNull(record.DrillFailure, "and must not be blamed for it either");
    }

    [TestMethod]
    public async Task Drill_AStoreWithAStatedCadence_IsDrilledByTheSchedule_ThenLeftAloneInsideIt()
    {
        WriteConfiguration(directShip: true, drillIntervalDays: 7);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);

        var record = runtime.DestinationSync.Find(Harness.DocsSetId, "cloud");
        Assert.IsNotNull(record?.DrilledAt, $"a store with a stated cadence is due its first drill: error={record?.DrillFailure}");
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
        Assert.IsGreaterThan(0, record.DrillFiles, "a drill that brought no file back from the store has proved nothing");

        var soon = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddDays(2), Timeout);
        await soon.Transfers.WaitAsync(Timeout);
        await soon.Drills.WaitAsync(Timeout);
        Assert.AreEqual(record.DrilledAt, runtime.DestinationSync.Find(Harness.DocsSetId, "cloud")!.DrilledAt);
    }

    [TestMethod]
    public async Task ReadBack_DrawsPartOfTheStoresSampleAtRandom_WhereALocalPathFollowsTheRotationAlone()
    {
        // A provider can see which objects a read-back asks for, and a
        // rotation is predictable from the one before: a store that kept only
        // what it expected to be asked about would pass every pass. So the
        // store's sample spends a share drawn at random from the whole
        // replica, as a peer's does, and its rotation walks that much less
        // far per pass than a local path's, which has nobody on the other
        // side to game it. Both pairs start the second pass at the beginning
        // of the key space, so how far each rotation got is the share's
        // measure.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true, withVault: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);

        await PassAsync(runtime, DateTimeOffset.Now);
        Assert.IsNull(Pair(runtime, "cloud").SampleCursor, "the premise: one pass reads the whole first backup back");
        Assert.IsNull(Pair(runtime, "vault").SampleCursor, "the premise: one pass reads the whole first backup back");

        Harness.WriteSourceFile("docs/c.txt", new string('c', 30_000));
        await PassAsync(runtime, DateTimeOffset.Now.AddHours(2));

        var store = Pair(runtime, "cloud").SampleCursor;
        var local = Pair(runtime, "vault").SampleCursor;
        Assert.IsNotNull(store, "the second backup must hold more than one pass's rotation, or the case proves nothing");
        Assert.IsTrue(
            local is null || string.CompareOrdinal(store, local) < 0,
            $"the store's rotation must stop short of the local path's: store at {store}, local path at {local ?? "the end"}");
    }

    [TestMethod]
    public async Task Sweep_TheScheduleLeavesAStoreWithNoStatedCadence_Unread()
    {
        // Re-reading a whole replica is a request per object its provider may
        // charge for: a standing cost the person who declared the store
        // chooses, so absent means never, as for a peer (ADR-0091
        // Amendment 1).
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var record = Pair(runtime, "cloud");
        Assert.IsNotNull(record.LastSuccessAt, "the sync must have reached the store, or the case proves nothing");
        Assert.IsNull(record.SweptAt, "a store with no stated cadence must not be swept");
    }

    [TestMethod]
    public async Task Sweep_AStoreWithAStatedCadence_ReadsTheWholeReplica_ThenLeavesItAloneInsideIt()
    {
        WriteConfiguration(directShip: true, deepVerifyIntervalDays: 30);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var record = Pair(runtime, "cloud");
        Assert.IsNotNull(record.SweepCompletedAt, $"a store with a stated cadence is due its first circuit: {record.LastError}");
        Assert.IsNull(record.SweepCursor, "a small replica closes its circuit in one segment");
        Assert.AreEqual(DestinationSyncState.InSync, record.State, record.LastError);

        var soon = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddDays(2), Timeout);
        await soon.Transfers.WaitAsync(Timeout);
        Assert.AreEqual(record.SweptAt, Pair(runtime, "cloud").SweptAt, "inside its cadence the store is not read again");
    }

    [TestMethod]
    public async Task Sweep_PassesOverWhatTheStoreHoldsOnlyInAnArchivalTier_SaysSo_UntilACircuitMeetsNone()
    {
        // A lifecycle rule moved the replica's data blobs to an archival tier
        // (ADR-0104). The sweep would stop at the first of them for good, and
        // the sync's read-back would fail every sample it drew from them.
        WriteConfiguration(directShip: true, deepVerifyIntervalDays: 30);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        var first = Pair(runtime, "cloud");
        Assert.IsNotNull(first.SweepCompletedAt, $"the premise: a first circuit closed: {first.LastError}");
        var data = Store.KeysIn(Namespace).Where(key => key.Contains("/blobs/data/", StringComparison.Ordinal)).ToList();
        foreach (var key in data)
        {
            Store.Archive(Namespace, key);
        }

        var asked = Store.Requests.Count;
        var due = DateTimeOffset.Now.AddDays(31);
        var pass = await Scheduler.RunPassAsync(runtime, due, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        var swept = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.InSync, swept.State, swept.LastError);
        Assert.AreEqual(0, swept.SweepStalls, "an archived blob is no stall");
        Assert.IsGreaterThan(first.SweepCompletedAt!.Value, swept.SweepCompletedAt!.Value, "the circuit closed past them");
        Assert.AreEqual(
            data.Count,
            ServiceCommandHandler.DescribeSweep(runtime.Configuration.FindDestination("cloud"), swept)!.CircuitArchived,
            "the status row says how many the closed circuit did not read");
        var notice = ArchivedNotice(runtime);
        Assert.IsNotNull(notice, "a person learns the store holds some of the set only archived");
        Assert.Contains("archival tier", notice.Message, StringComparison.Ordinal);
        Assert.IsFalse(
            Store.Requests.Skip(asked).Any(request => request.Method is "PUT" or "DELETE" && data.Any(key => request.Target.Contains(key, StringComparison.Ordinal))),
            "nothing archived is repaired: a re-put would bring it back out of the tier at the owner's cost");

        foreach (var key in data)
        {
            Store.Archive(Namespace, key, ArchiveState.Rehydrated);
        }

        var later = await Scheduler.RunPassAsync(runtime, due.AddDays(31), Timeout);
        await later.Transfers.WaitAsync(Timeout);

        Assert.IsNull(ArchivedNotice(runtime), "a circuit that met nothing archived resolves it");
        Assert.AreEqual(
            0, ServiceCommandHandler.DescribeSweep(runtime.Configuration.FindDestination("cloud"), Pair(runtime, "cloud"))!.CircuitArchived);

        foreach (var key in data)
        {
            Store.Archive(Namespace, key);
        }

        var again = await Scheduler.RunPassAsync(runtime, due.AddDays(62), Timeout);
        await again.Transfers.WaitAsync(Timeout);

        Assert.IsNotNull(ArchivedNotice(runtime), "a run that begins after an earlier one ended is news again");
    }

    [TestMethod]
    public async Task Sweep_ThatPassesOverWhatIsArchived_AndThenStopsAtABlobThatWillNotRead_SaysWhatItPassedOver()
    {
        WriteConfiguration(directShip: true, deepVerifyIntervalDays: 30);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        foreach (var key in Store.KeysIn(Namespace).Where(key => key.Contains("/blobs/data/", StringComparison.Ordinal)))
        {
            Store.Archive(Namespace, key);
        }

        // Every metadata blob's key sorts after every data blob's, so the
        // segment passes over the archived ones before it reaches one the
        // store will not serve.
        Store.FailFrom(servedFirst: 0, 403, RefusalCode, method: "GET", targetContains: "/blobs/meta/");
        var set = Assert.ContainsSingle(runtime.Configuration.BackupSets);
        await ReplicaSweepJob.SweepAsync(
            runtime, set, "cloud", (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userInitiated: false, Timeout);
        Store.Recover();

        var record = Pair(runtime, "cloud");
        Assert.IsNotNull(record.SweepStalledOn, $"the premise: the segment stopped at a blob: {record.LastError}");
        Assert.IsGreaterThan(0, record.SweepArchived);
        Assert.IsNotNull(ArchivedNotice(runtime), "what it passed over before it stopped is said");
    }

    [TestMethod]
    public async Task Sync_WhoseReadBackMeetsWhatTheStoreArchivedOnArrival_StaysInSync_AndSaysSo()
    {
        // A store whose data objects land archived: the newest snapshot, which
        // every read-back covers, is in an archival tier from the start.
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        Store.ArchiveOnArrival = key => key.Contains("/blobs/data/", StringComparison.Ordinal);

        await BackUpAsync(runtime);

        var record = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.InSync, record.State, record.LastError);
        Assert.IsNotNull(ArchivedNotice(runtime));
    }

    [TestMethod]
    public async Task VerifyDestination_OnAStoreHoldingSomeOfItsBlobsArchived_SaysHowManyItCouldNotRead()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        var data = Store.KeysIn(Namespace).Where(key => key.Contains("/blobs/data/", StringComparison.Ordinal)).ToList();
        foreach (var key in data)
        {
            Store.Archive(Namespace, key);
        }

        var line = await VerifyAsync(runtime);

        Assert.Contains($"{data.Count} held only in an archival tier", line, StringComparison.Ordinal);
        Assert.DoesNotContain("every stored object has now been checked", line, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestination_OnTheStore_ReadsEveryObjectWhenAPersonAsks()
    {
        // No cadence is stated: a person asking is consent for the reads, as
        // it is at a peer (ADR-0035 Amendment 2).
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var line = await VerifyAsync(runtime);
        Assert.Contains("object(s) confirmed", line, StringComparison.Ordinal);
        Assert.Contains("every stored object has now been checked", line, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestination_APartialReadOfAStoreWithNoCadence_NamesVerifyDestination_NotTheSweep()
    {
        // Nothing scheduled carries on a read of a store nobody stated a
        // cadence for, so the line names what does, and calls it what it is.
        ReplicaSweepJob.SegmentBudget = 1;
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand("docs", "cloud", Full: false), Timeout),
            out var verified);

        var line = Assert.ContainsSingle(verified.Lines);
        Assert.Contains("more remain", line, StringComparison.Ordinal);
        Assert.Contains("nothing sweeps this destination on a schedule", line, StringComparison.Ordinal);
        Assert.Contains("verify-destination", line, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestination_AnObjectTheStoreAltered_IsFound_AndReplacedFromASoundCopy()
    {
        // The repair a local path gets (FR-VER-007): what the store holds is
        // replaced by deleting it and creating it again from a copy proved
        // sound, so no write overwrites anything at the store.
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        var root = $"{Prefix}/{archive!.Repository.RepositoryId}/";
        var key = Store.KeysIn(Namespace).First(key => key.StartsWith(root + "blobs/data/", StringComparison.Ordinal));
        var sound = Store.ObjectIn(Namespace, key)!;
        var altered = (byte[])sound.Clone();
        altered[altered.Length / 2] ^= 0x5A;
        Store.Overwrite(Namespace, key, altered);

        var line = await VerifyAsync(runtime);
        Assert.Contains("1 damaged object(s)", line, StringComparison.Ordinal);
        Assert.Contains("each was replaced from a sound copy and re-verified", line, StringComparison.Ordinal);
        CollectionAssert.AreEqual(sound, Store.ObjectIn(Namespace, key), "the store holds what was sealed again");

        // Nothing this service writes alters an object at a store, so the
        // notice points at what can.
        var notice = runtime.Notices.Unacknowledged.Single(notice =>
            notice.Key.StartsWith("deep-verify-failed:", StringComparison.Ordinal)).Message;
        Assert.Contains(AlterationWords, notice, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestination_OfAStoreWithNoCredentialStored_SaysWhyNothingWasRead()
    {
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await BackUpAsync(runtime);

        var line = await VerifyAsync(runtime);
        Assert.Contains("its replica could not be read", line, StringComparison.Ordinal);
        Assert.Contains(MissingCredentialWords, line, StringComparison.Ordinal);
        Assert.IsEmpty(Store.Requests, "nothing is sent to a store the service cannot sign for");
    }

    [TestMethod]
    public async Task Sweep_OfAStoreThatStoppedAnswering_IsUnavailable_NotAStall()
    {
        // A store that does not answer is a gap that closes itself, as at a
        // sync (FR-DEST-003): recorded as unavailable, never counted as a
        // stall on a blob nothing was read from.
        var dying = StartAnotherStore();
        WriteConfiguration(directShip: true, endpoint: EndpointAt(dying.Origin), deepVerifyIntervalDays: 30);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        Assert.IsNotNull(Pair(runtime, "cloud").SweepCompletedAt, "the premise: the store was read while it answered");

        await dying.DisposeAsync();
        var set = Assert.ContainsSingle(runtime.Configuration.BackupSets);
        var segment = await ReplicaSweepJob.SweepAsync(
            runtime, set, "cloud", (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userInitiated: false, Timeout);

        Assert.IsNotNull(segment.Unreadable, "nothing was read");
        var record = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Unavailable, record.State, record.LastError);
        Assert.AreEqual(0, record.SweepStalls, "a store that does not answer has stalled on nothing");
    }

    [TestMethod]
    public async Task Sweep_OfAStoreTooBusyToServe_IsUnavailable_NotAStall()
    {
        // A store that answers every attempt that it is busy is a gap that
        // closes itself just as one that does not answer is (FR-DEST-003,
        // FR-QUOTA-001): never a stall waited out under the back-off, as a
        // refusal is.
        WriteConfiguration(directShip: true, deepVerifyIntervalDays: 30);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        Assert.IsNotNull(Pair(runtime, "cloud").SweepCompletedAt, "the premise: the store was read while it served");

        Store.FailFrom(servedFirst: 0, 503, BusyCode);
        var set = Assert.ContainsSingle(runtime.Configuration.BackupSets);
        var segment = await ReplicaSweepJob.SweepAsync(
            runtime, set, "cloud", (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userInitiated: false, Timeout);

        Assert.IsNotNull(segment.Unreadable, "nothing was read");
        var record = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Unavailable, record.State, record.LastError);
        Assert.Contains(BusyCode, record.LastError!, StringComparison.Ordinal);
        Assert.AreEqual(0, record.SweepStalls, "a store too busy to serve has stalled on nothing");
    }

    [TestMethod]
    public async Task Sweep_AStoreLastFoundUnreachable_IsNotAskedForItsSweep()
    {
        // A request to a store that does not answer holds the one transfer
        // worker through every retry, so a store the fan-out last found
        // unreachable waits for a sync to reach it before its sweep goes on,
        // as a peer does.
        WriteConfiguration(directShip: true, deepVerifyIntervalDays: 30);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        // A circuit under way, whose next segment is due at once, on a pair
        // the last sync found unreachable.
        var now = DateTimeOffset.Now;
        var nowMs = (ulong)now.ToUnixTimeMilliseconds();
        runtime.DestinationSync.RecordSweep(
            Harness.DocsSetId, "cloud", cursor: "blobs/", examined: 1, completedCircuit: false, nowMs);
        runtime.DestinationSync.RecordFailure(
            Harness.DocsSetId, "cloud", DestinationSyncState.Unavailable, "not answering", nowMs);

        var asked = Store.Requests.Count;
        var pass = await Scheduler.RunPassAsync(runtime, now.AddMinutes(1), Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        Assert.AreEqual(asked, Store.Requests.Count, "nothing reads a store last found unreachable for its sweep");
    }

    [TestMethod]
    public async Task Sweep_OfAStoreThatRefusesTheRead_StallsUnderTheBackOff_RatherThanAskingEveryPass()
    {
        // A refusal lasts until a person changes something, and every attempt
        // is a request the provider may charge for. So it is what a listing
        // that fails is at a local path: a stall with no blob to name, waited
        // out under the back-off rather than met again on every pass.
        WriteConfiguration(directShip: true, deepVerifyIntervalDays: 30);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);
        Assert.IsNotNull(Pair(runtime, "cloud").SweepCompletedAt, "the premise: the store was read while it took the credential");

        await StoreCredentialAsync(runtime, RefusedSecret);
        var due = DateTimeOffset.Now.AddDays(31);
        var pass = await Scheduler.RunPassAsync(runtime, due, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        var refused = Pair(runtime, "cloud");
        Assert.AreEqual(1, refused.SweepStalls, $"the refusal is counted as a stall: {refused.LastError}");
        Assert.IsNull(refused.SweepStalledOn, "nothing was read, so no blob is named");

        var asked = Store.Requests.Count;
        var next = await Scheduler.RunPassAsync(runtime, due.AddMinutes(1), Timeout);
        await next.Transfers.WaitAsync(Timeout);
        Assert.AreEqual(asked, Store.Requests.Count, "inside the back-off nothing asks the store again");
        Assert.AreEqual(1, Pair(runtime, "cloud").SweepStalls);
    }

    [TestMethod]
    public async Task Sweep_OfAStoreWhoseReplicaHasGone_WaitsOutTheBackOff_RatherThanAskingEveryPass()
    {
        // A local path's missing directory costs nothing to look for again.
        // At a store each look is a request, so until the sync puts the
        // replica back a scheduled segment waits the back-off between looks.
        WriteConfiguration(directShip: true, deepVerifyIntervalDays: 30);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        await BackUpAsync(runtime);

        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        var root = $"{Prefix}/{archive!.Repository.RepositoryId}/";
        foreach (var key in Store.KeysIn(Namespace).Where(key => key.StartsWith(root, StringComparison.Ordinal)))
        {
            Store.Remove(Namespace, key);
        }

        var set = Assert.ContainsSingle(runtime.Configuration.BackupSets);
        var segment = await ReplicaSweepJob.SweepAsync(
            runtime, set, "cloud", (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userInitiated: false, Timeout);

        Assert.AreEqual(0, segment.Examined);
        var record = Pair(runtime, "cloud");
        Assert.AreEqual(1, record.SweepStalls, "the next look waits the back-off");
        Assert.IsNull(record.SweepStalledOn, "nothing was read, so no blob is named");
    }

    [TestMethod]
    public async Task SetDestinationCredentials_HoldsTheCredentialOwnerOnly_AndNothingTheServiceSaysCarriesIt()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true, withVault: true);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), Timeout), out var before);
        Assert.IsFalse(before.Destinations.Single(destination => destination.Name == "cloud").AccessKeyStored);

        await StoreCredentialAsync(runtime);

        Assert.IsInstanceOfType<DestinationsResult>(
            await handler.ExecuteAsync(new ListDestinationsCommand(), Timeout), out var after);
        var cloud = after.Destinations.Single(destination => destination.Name == "cloud");
        Assert.IsTrue(cloud.AccessKeyStored);
        Assert.AreEqual(Prefix, cloud.Prefix);
        AssertAddressListed(cloud);
        Assert.IsNull(
            after.Destinations.Single(destination => destination.Name == "vault").AccessKeyStored,
            "a kind that signs nothing holds no credential, and is not said to lack one");

        var held = Path.Combine(Harness.StateDirectory, "destination-credentials", $"{CloudId}.json");
        Assert.IsTrue(File.Exists(held), "held in the service's own state directory, by the destination's id");
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(held));
        }

        Assert.DoesNotContain(Secret, JsonSerializer.Serialize<ServiceResult>(after, FrameCodec.SerializerOptions), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, File.ReadAllText(Path.Combine(Harness.StateDirectory, "config.json")), StringComparison.Ordinal);
        Assert.IsInstanceOfType<ConfigurationResult>(
            await handler.ExecuteAsync(new ExportConfigurationCommand(), Timeout), out var exported);
        Assert.DoesNotContain(Secret, exported.Json, StringComparison.Ordinal);

        Assert.IsInstanceOfType<DiagnosticBundleResult>(
            await handler.ExecuteAsync(new ExportDiagnosticsCommand(IncludePaths: true), Timeout), out var bundle);
        BundleInspection.AssertNowhere(
            "the credential", Secret, bundle.FileName,
            BundleInspection.Open(Convert.FromBase64String(bundle.ContentBase64)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DeleteDestination_SaysWhatTheStoreKeeps(bool atTheRoot)
    {
        WriteConfiguration(directShip: true, referenced: false, atTheRoot: atTheRoot);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(new DeleteDestinationCommand("cloud"), Timeout), out var deleted);

        Assert.Contains(KeepsEveryObject(atTheRoot ? null : Prefix), deleted.Lines, string.Join(" | ", deleted.Lines));
    }

    [TestMethod]
    public async Task DeleteDestination_ForgetsItsCredential()
    {
        WriteConfiguration(directShip: true, referenced: false);

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var held = Path.Combine(Harness.StateDirectory, "destination-credentials", $"{CloudId}.json");
        Assert.IsTrue(File.Exists(held));

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(new DeleteDestinationCommand("cloud"), Timeout), out var deleted);

        Assert.IsFalse(File.Exists(held), "a credential for a destination nobody declares is one nobody needs");
        Assert.IsTrue(
            deleted.Lines.Any(line => line.Contains(CredentialNoun, StringComparison.Ordinal)),
            string.Join(" | ", deleted.Lines));
    }

    [TestMethod]
    public async Task Sync_WhileTheStoreKeepsAskingToSlowDown_IsUnavailable_AndTheNextSyncFinishesIt()
    {
        // A store throttling every attempt of a request is still a store
        // asking to be asked later: a gap that closes itself (FR-DEST-003),
        // told apart from a refusal a person must act on (FR-QUOTA-001).
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        Store.FailFrom(servedFirst: 0, 503, BusyCode);
        await BackUpAsync(runtime);

        var busy = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Unavailable, busy.State, busy.LastError);
        Assert.Contains(BusyCode, busy.LastError!, StringComparison.Ordinal);

        Store.Recover();
        await SyncAsync(runtime);
        var synced = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", synced.State, synced.Detail);
    }

    [TestMethod]
    public async Task Sync_CutOffPartway_IsUnavailable_AndTheNextSyncFinishesTheReplica()
    {
        // A link that goes down in the middle of a copy leaves the objects
        // already put, each one whole, because a put lands whole or not at
        // all; the next sync puts the rest and the replica proves (Phase 3's
        // "large interrupted uploads resume or safely restart").
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        Store.DropFrom(servedFirst: 2, method: "PUT");
        await BackUpAsync(runtime);

        var cut = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Unavailable, cut.State, cut.LastError);
        Assert.HasCount(2, Store.Requests.Where(Landed), "the premise: two objects were put before the link went down");

        Store.Recover();
        await SyncAsync(runtime);
        var synced = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", synced.State, synced.Detail);
        Assert.AreEqual("proven", synced.Verification);
    }

    [TestMethod]
    public async Task Sync_TheCredentialRefusedPartway_FailsNamingTheRefusal_AndTheNextSyncFinishesIt()
    {
        // A credential the store stops taking in the middle of a sync, as one
        // revoked or lapsed then would be: what was put stays, whole, and the
        // refusal is a failure, not a gap, because only a person can store a
        // credential the store takes (ADR-0012's credential expiry
        // mid-operation).
        WriteConfiguration(directShip: true);
        WriteFiles();

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        Store.FailFrom(servedFirst: 2, 403, RefusalCode, method: "PUT");
        await BackUpAsync(runtime);

        var refused = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.Failed, refused.State, refused.LastError);
        Assert.Contains(RefusalCode, refused.LastError!, StringComparison.Ordinal);
        Assert.HasCount(2, Store.Requests.Where(Landed), "the premise: two objects were put before the refusals began");

        Store.Recover();
        await SyncAsync(runtime);
        var synced = await RowAsync(runtime, "cloud");
        Assert.AreEqual("in-sync", synced.State, synced.Detail);
    }

    [TestMethod]
    public async Task Sync_ToAStoreThatRefusesEveryDelete_StaysInSync_KeepsWhatItRefused_AndSaysSo()
    {
        // A store under a write-once policy, or a credential without the
        // right to delete: every delete is refused. The store's retention
        // asks for deletes all the same once a newer snapshot supersedes the
        // first, and a refusal is not an outage: the sync goes on, what was
        // refused and what it reaches stays, and a notice says so.
        WriteConfiguration(directShip: true, retention: new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 });
        WriteFiles();

        CaptureDay.HoldToOneDay();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var now = DateTimeOffset.Now;
        await BackUpAsync(runtime, now);

        Store.FailFrom(0, 403, "AccessDenied", method: "DELETE");
        Harness.WriteSourceFile("docs/c.txt", "written after the first backup, so held by the second snapshot alone");
        var mark = Store.Requests.Count;
        await BackUpAsync(runtime, now.AddHours(1));

        Assert.IsTrue(
            Store.Requests.Skip(mark).Any(request => request.Method == "DELETE"),
            "the premise: the store's retention asked for a delete");
        var refused = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.InSync, refused.State, refused.LastError);
        var notice = DeletesRefusedNotice(runtime);
        Assert.IsNotNull(notice, "a refused delete is said, not just logged");
        Assert.Contains("refused", notice.Message, StringComparison.Ordinal);
        var held = System.Text.RegularExpressions.Regex.Match(notice.Message, @"holding ([\d,]+) byte\(s\)");
        Assert.IsTrue(held.Success, $"the notice says how much space the refusal holds: {notice.Message}");
        Assert.IsGreaterThan(0L, long.Parse(held.Groups[1].Value, System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsTrue(
            System.Text.RegularExpressions.Regex.IsMatch(notice.Message, @"held back [\d,]+ object\(s\), [\d,]+ byte\(s\),"),
            $"the notice says what the pass held back beneath what was refused: {notice.Message}");
        Assert.DoesNotContain("on top of that figure", notice.Message, StringComparison.Ordinal);

        // Nothing the store kept is short of what it reaches.
        var line = await VerifyAsync(runtime);
        Assert.DoesNotContain("damaged", line, StringComparison.Ordinal);

        // Once the store will delete, the next sync does, and the notice goes.
        Store.Recover();
        Harness.WriteSourceFile("docs/d.txt", "written once the store would delete again");
        await BackUpAsync(runtime, now.AddHours(2));
        Assert.AreEqual(DestinationSyncState.InSync, Pair(runtime, "cloud").State, Pair(runtime, "cloud").LastError);
        Assert.IsNull(DeletesRefusedNotice(runtime));
    }

    [TestMethod]
    public async Task Sync_WhileTheStoresListingsLagItsWrites_DeletesNothingAKeptSnapshotNeeds()
    {
        // A store whose listings lag its writes (ADR-0012's eventual
        // visibility). The sync deletes only what the store's listing shows
        // and the set's keep-set rejects, so an object the
        // listing hides is offered again rather than judged absent. Hidden
        // here: the snapshots alone, the one shape in which a keep-set read
        // off the store's own listing would take a new snapshot's blobs for
        // garbage.
        WriteConfiguration(directShip: true, retention: new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 });
        WriteFiles();

        CaptureDay.HoldToOneDay();
        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var now = DateTimeOffset.Now;
        await BackUpAsync(runtime, now);

        var archive = await runtime.ExistingArchiveAsync(Harness.DocsSetId, Timeout);
        var snapshots = $"{Prefix}/{archive!.Repository.RepositoryId}/snapshots/";
        var before = Store.KeysIn(Namespace).Count(key => key.StartsWith(snapshots, StringComparison.Ordinal));
        Store.LagListings(under: snapshots);

        Harness.WriteSourceFile("docs/c.txt", "written after the first backup, so held by the second snapshot alone");
        var mark = Store.Requests.Count;
        await BackUpAsync(runtime, now.AddHours(1));

        var lagged = Pair(runtime, "cloud");
        Assert.AreEqual(DestinationSyncState.InSync, lagged.State, lagged.LastError);
        Assert.IsTrue(
            Store.Requests.Skip(mark).Any(request => request.Method == "DELETE"),
            "the premise: the policy deleted at the store while its listing lagged");
        Assert.IsTrue(
            Store.KeysIn(Namespace).Count(key => key.StartsWith(snapshots, StringComparison.Ordinal)) >= before,
            "the premise: the second snapshot reached the store, where no listing showed it");

        // Caught up, the store is read back whole: a blob the second snapshot
        // names that the sync had deleted would be found missing here.
        Store.CatchUpListings();
        var line = await VerifyAsync(runtime);
        Assert.Contains("object(s) confirmed", line, StringComparison.Ordinal);
        Assert.DoesNotContain("damaged", line, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Sweep_AWholeCircuit_ListsFromItsCursor_NotTheWholeStoreForEachSegment()
    {
        // A segment reads a few blobs. One that listed every blob to find
        // where it resumes would make a circuit over n blobs ask for n
        // listings of n entries, and at a store each page of a listing is a
        // request its owner pays for: the cost would grow with the square of
        // the archive.
        ReplicaSweepJob.SegmentBudget = 1;
        WriteConfiguration(directShip: true);

        await using var runtime = await StartAsync();
        await StoreCredentialAsync(runtime);
        var now = DateTimeOffset.Now;
        for (var backup = 0; backup < 5; backup++)
        {
            Harness.WriteSourceFile($"docs/part-{backup}.bin", new string((char)('k' + backup), 20_000 + backup));
            await BackUpAsync(runtime, now.AddHours(backup));
        }

        var blobs = Store.KeysIn(Namespace).Count(key => key.Contains("/blobs/", StringComparison.Ordinal));
        Assert.IsGreaterThanOrEqualTo(5, blobs, "the premise: a replica of several blobs, each a segment");

        // Pages of three: room for a segment's one blob, the key past it that
        // says the circuit goes on, and the key a store that starts a listing
        // at the cursor itself answers with.
        Store.ListPageLimit = 3;
        var mark = Store.Listings.Count;
        var set = Assert.ContainsSingle(runtime.Configuration.BackupSets);
        var circuit = await ReplicaSweepJob.RunFullAsync(
            runtime, set, "cloud", (ulong)now.ToUnixTimeMilliseconds(), Timeout);
        Assert.AreEqual(blobs, circuit.Examined, "the circuit read every blob");

        // A segment per blob and one that finds the circuit closed. Each
        // looks for the replica (a page) and lists from its cursor (a page):
        // the cost grows with the segments, not with segments times blobs.
        var listings = Store.Listings.Count - mark;
        Assert.IsLessThanOrEqualTo(2 * (blobs + 1), listings, $"{listings} listing page(s) for {blobs} blob(s)");
    }

    /// <summary>Writes the set's two source files.</summary>
    protected void WriteFiles()
    {
        Harness.WriteSourceFile("docs/a.txt", "alpha");
        Harness.WriteSourceFile("docs/b.txt", new string('b', 40_000));
    }

    /// <summary>Runs a pass that backs the set up and waits for its transfers.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="at">The pass clock; now when not given.</param>
    protected async Task BackUpAsync(ServiceRuntime runtime, DateTimeOffset? at = null)
    {
        var pass = await Scheduler.RunPassAsync(runtime, at ?? DateTimeOffset.Now, Timeout);
        Assert.AreEqual(1, pass.Ran, "the pass ran no backup");
        await pass.Transfers.WaitAsync(Timeout);
    }

    private async Task PassAsync(ServiceRuntime runtime, DateTimeOffset now)
    {
        var pass = await Scheduler.RunPassAsync(runtime, now, Timeout);
        Assert.AreEqual(1, pass.Ran, "the pass ran no backup");
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
        Assert.AreEqual(DestinationSyncState.InSync, Pair(runtime, "cloud").State, Pair(runtime, "cloud").LastError);
        Assert.AreEqual(DestinationSyncState.InSync, Pair(runtime, "vault").State, Pair(runtime, "vault").LastError);
    }

    /// <summary>Runs the set's backup at a person's asking, with no pass after it, and returns how it ended.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="within">How long the run may take, when not the test's own deadline.</param>
    /// <param name="userInitiated">Whether a person asked for the run, as against the schedule.</param>
    private async Task<BackupOutcome> RunAloneAsync(ServiceRuntime runtime, TimeSpan? within = null, bool userInitiated = true)
    {
        var set = runtime.Configuration.BackupSets.Single();
        var run = Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated);
        return within is { } bound ? await run.WaitAsync(bound, Timeout) : await run.WaitAsync(Timeout);
    }

    /// <summary>
    /// Waits, as long as a run could reasonably take, for a condition another
    /// actor brings about, and says whether it came about: false is the
    /// answer a test then fails on, never a hang.
    /// </summary>
    /// <param name="condition">The condition.</param>
    private async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        var giveUp = DateTimeOffset.UtcNow + Patience;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > giveUp)
            {
                return false;
            }

            await Task.Delay(20, Timeout);
        }

        return true;
    }

    /// <summary>As <see cref="EventuallyAsync"/>, for a task another actor completes.</summary>
    /// <param name="task">The task.</param>
    private async Task WithinAsync(Task task)
    {
        try
        {
            await task.WaitAsync(Patience, Timeout);
        }
        catch (TimeoutException)
        {
            // The test asks the task itself whether it completed.
        }
    }

    /// <summary>The event a run logs when it stops sending a store its blobs as it goes.</summary>
    private const int WriteBehindStopped = 3701;

    /// <summary>How long a test waits on another actor before it goes on without it.</summary>
    private static TimeSpan Patience => TimeSpan.FromSeconds(20);

    /// <summary>Whether a key a replica's store is asked to write is a snapshot's.</summary>
    /// <param name="key">The key, from the replica's root.</param>
    private static bool IsSnapshotKey(string key) => key.StartsWith("snapshots/", StringComparison.Ordinal);

    /// <summary>Whether an object key, or a request target naming one, is a data blob's.</summary>
    /// <param name="key">The key or target.</param>
    private static bool IsDataBlob(string key) => key.Contains("blobs/data/", StringComparison.Ordinal);

    /// <summary>Every data blob this machine holds for the set, under its state and its archives.</summary>
    private List<string> DataBlobsHere() =>
        [.. new[] { Harness.StateDirectory, Harness.ArchivesRoot }
            .Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            .Where(path => IsDataBlob(path.Replace('\\', '/')))];

    /// <summary>Whether an object key, a path, or a request target naming one, is a metadata blob's.</summary>
    /// <param name="key">The key, path or target.</param>
    private static bool IsMetadataBlob(string key) => key.Contains("blobs/meta/", StringComparison.Ordinal);

    /// <summary>Each metadata blob kept in the set's metadata store, by its key from <c>blobs/meta/</c> on.</summary>
    private List<string> MetadataBlobsHere()
    {
        var store = Path.Combine(Harness.StateDirectory, "sets", Harness.DocsSetId);
        return Directory.Exists(store)
            ? [.. Directory.EnumerateFiles(store, "*", SearchOption.AllDirectories)
                .Select(path => path.Replace('\\', '/'))
                .Where(IsMetadataBlob)
                .Select(path => path[path.IndexOf("blobs/meta/", StringComparison.Ordinal)..])]
            : [];
    }

    /// <summary>Each metadata blob the store holds, by its key from <c>blobs/meta/</c> on.</summary>
    private List<string> MetadataBlobsAtTheStore() =>
        [.. Store.KeysIn(Namespace)
            .Where(IsMetadataBlob)
            .Select(key => key[key.IndexOf("blobs/meta/", StringComparison.Ordinal)..])];

    /// <summary>Whether a request was a put the store took.</summary>
    /// <param name="request">The request as the store answered it.</param>
    private static bool Landed(ObjectStoreTestServer.RecordedRequest request) =>
        request.Method == "PUT" && request.Status is >= 200 and < 300;

    /// <summary>The notice that the store refused deletes its retention asked for, or null.</summary>
    /// <param name="runtime">The service.</param>
    private Notice? DeletesRefusedNotice(ServiceRuntime runtime) =>
        runtime.Notices.Unacknowledged.SingleOrDefault(notice => notice.Key == $"destination-deletes-refused:{Harness.DocsSetId}:cloud");

    /// <summary>The notice that the store holds some of the set's objects only in an archival tier, or null.</summary>
    /// <param name="runtime">The service.</param>
    private Notice? ArchivedNotice(ServiceRuntime runtime) =>
        runtime.Notices.Unacknowledged.SingleOrDefault(notice => notice.Key == $"replica-archived:{Harness.DocsSetId}:cloud");

    /// <summary>The notice that the store holds the replica's metadata only in an archival tier, or null.</summary>
    /// <param name="runtime">The service.</param>
    private Notice? ArchivedMetadataNotice(ServiceRuntime runtime) =>
        runtime.Notices.Unacknowledged.SingleOrDefault(notice => notice.Key == $"replica-metadata-archived:{Harness.DocsSetId}:cloud");

    /// <summary>The ledger's row for the set and the named destination.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="name">The destination.</param>
    protected DestinationSyncRecord Pair(ServiceRuntime runtime, string name) =>
        runtime.DestinationSync.Find(Harness.DocsSetId, name)
        ?? throw new AssertFailedException($"no ledger row for '{name}'");

    /// <summary>Reads the store's replica back whole, as <c>verify-destination --full</c> does, and returns what it said.</summary>
    /// <param name="runtime">The service.</param>
    protected async Task<string> VerifyAsync(ServiceRuntime runtime)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand("docs", "cloud", Full: true), Timeout),
            out var verified);
        return Assert.ContainsSingle(verified.Lines);
    }

    /// <summary>Probes the store, as <c>verify-destination --probe</c> does, and returns what it said.</summary>
    /// <param name="runtime">The service.</param>
    private async Task<string> ProbeAsync(ServiceRuntime runtime)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand("docs", "cloud", Full: false, Probe: true), Timeout),
            out var probed);
        return Assert.ContainsSingle(probed.Lines);
    }

    /// <summary>Syncs the set to the store at a person's asking.</summary>
    /// <param name="runtime">The service.</param>
    protected async Task SyncAsync(ServiceRuntime runtime)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<SyncResult>(await handler.ExecuteAsync(new SyncCommand("docs", "cloud"), Timeout));
    }

    /// <summary>The service's published recipient key, which every client seals a credential to.</summary>
    /// <param name="handler">The service's command handler.</param>
    protected static async Task<byte[]> RecipientAsync(ServiceCommandHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), CancellationToken.None), out var description);
        return Convert.FromHexString(description.RestoreGrantRecipient!);
    }

    /// <summary>What a store received, by method and answer, in the order it first received each.</summary>
    /// <param name="received">The store's requests.</param>
    private static string Received(IReadOnlyCollection<ObjectStoreTestServer.RecordedRequest> received) =>
        string.Join(", ", received
            .GroupBy(request => $"{request.Method}{(request.Target.Contains("comp=list", StringComparison.Ordinal) || request.Target.Contains("list-type=", StringComparison.Ordinal) ? " (list)" : string.Empty)} {request.Status}")
            .Select(group => $"{group.Count()} {group.Key}"));

    /// <summary>What the command line's status prints, the service listening for it.</summary>
    /// <param name="runtime">The service.</param>
    private async Task<string> StatusAsync(ServiceRuntime runtime)
    {
        await using var listener = LocalServiceListener.Start(
            new ServiceCommandHandler(runtime, RemoteBindingState.Off), Harness.StateDirectory);
        var status = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new System.CommandLine.InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", Harness.StateDirectory);
        Assert.AreEqual(0, status.ExitCode, status.All);
        return status.All;
    }

    /// <summary>
    /// The set's status row for the named destination once the count of
    /// changes not yet backed up that reading it asks for has been done. That
    /// count reads the newest backup's failures from the store (ADR-0088
    /// Amendment 2), so a row read while it runs counts fewer requests than
    /// the store has received by the time the test looks.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="name">The destination.</param>
    private async Task<DestinationStatusDescriptor> SettledRowAsync(ServiceRuntime runtime, string name)
    {
        _ = await RowAsync(runtime, name);
        if (runtime.PendingChanges.Counting(Assert.ContainsSingle(runtime.Configuration.BackupSets).Id) is { } counting)
        {
            await counting.WaitAsync(Timeout);
        }

        return await RowAsync(runtime, name);
    }

    /// <summary>The set's status row for the named destination.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="name">The destination.</param>
    protected async Task<DestinationStatusDescriptor> RowAsync(ServiceRuntime runtime, string name)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<StatusResult>(await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);
        return Assert.ContainsSingle(Assert.ContainsSingle(status.Sets).Destinations.Where(row => row.Name == name));
    }

    /// <summary>Writes a configuration with one set referencing the store, and a local path beside it where asked.</summary>
    /// <param name="directShip">Whether the set ships directly.</param>
    /// <param name="endpoint">The store's endpoint, when not the suite's own store's.</param>
    /// <param name="withVault">Whether the set copies to a local path as well.</param>
    /// <param name="referenced">Whether the set references the store at all.</param>
    /// <param name="storeOnly">Whether the store is the set's only destination, whatever its shape.</param>
    /// <param name="drillIntervalDays">The store's drill cadence, if one is stated.</param>
    /// <param name="deepVerifyIntervalDays">The store's sweep cadence, if one is stated.</param>
    /// <param name="retention">The retention policy the set keeps at the store, if any.</param>
    /// <param name="setRetention">The set's own retention policy, if any.</param>
    /// <param name="storeTransferLimit">The store's transfer limit, if one is stated.</param>
    protected void WriteConfiguration(
        bool directShip,
        string? endpoint = null,
        bool withVault = false,
        bool referenced = true,
        int? drillIntervalDays = null,
        int? deepVerifyIntervalDays = null,
        RetentionConfiguration? retention = null,
        bool storeOnly = false,
        RetentionConfiguration? setRetention = null,
        string? storeTransferLimit = null,
        bool atTheRoot = false)
    {
        var store = DeclareStore(endpoint ?? EndpointAt(Store.Origin), drillIntervalDays, deepVerifyIntervalDays)
            with { TransferLimit = storeTransferLimit };
        List<DestinationConfiguration> destinations = [atTheRoot ? store with { Prefix = null } : store];
        List<SetDestinationReference> references =
            referenced ? [new SetDestinationReference { Ref = "cloud", Retention = retention }] : [];

        // A local path beside the store, which the set copies to as well: a
        // set that does not reference the store still protects something.
        if (!storeOnly && (directShip || withVault || !referenced))
        {
            Directory.CreateDirectory(Vault);
            destinations.Add(new DestinationConfiguration
            {
                Id = new string('d', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
            });
            references.Insert(0, new SetDestinationReference { Ref = "vault" });
        }

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = destinations,
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = Harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = Harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = references,
                    DirectShip = directShip,
                    Retention = setRetention,
                },
            ],
        }.Save(Path.Combine(Harness.StateDirectory, "config.json"));
    }

    /// <summary>Starts the service over the harness.</summary>
    /// <param name="checkpointThreshold">How many deltas make a checkpoint due, when not the default.</param>
    /// <param name="replicaStoreDecorator">Wraps a local path's replica store, by the destination's name, when given.</param>
    /// <param name="changeJournal">The change journal backups are told what changed by, when not the platform's own.</param>
    /// <param name="logging">Where the service's diagnostics go, when a test reads them; the test disposes it.</param>
    protected async Task<ServiceRuntime> StartAsync(
        int? checkpointThreshold = null,
        Func<string, IObjectStore, IObjectStore>? replicaStoreDecorator = null,
        IChangeJournal? changeJournal = null,
        LoggingComposition? logging = null)
    {
        await Harness.SetupAsync();

        var options = new ServiceOptions
        {
            ArchivesRoot = Harness.ArchivesRoot,
            StateDirectory = Harness.StateDirectory,
            VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            CheckpointThresholdOverride = checkpointThreshold,
            ReplicaStoreDecorator = replicaStoreDecorator,
            Logging = logging,
        };

        return await ServiceRuntime.StartAsync(
            changeJournal is null ? options : options with { ChangeJournal = changeJournal }, Timeout);
    }
}
