using System.Net;
using System.Text;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Filesystem;
using FallbackPlan.Protocol;
using FallbackPlan.Recovery;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Lifecycle;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The peer write adapter: a direct-ship set (ADR-0046) ships its capture
/// straight to a peer destination over the replication exchange, instead of
/// being told that peer shipping follows later. Establishes the peer shape of
/// FR-DEST-013 and FR-DEST-015, the direct-ship shape of FR-REP-001, and
/// FR-VER-001's rule that a pass with no evidence independent of the
/// destination claims nothing. Holds FR-GC-006 and FR-GC-005 for a set that
/// names a peer and no local path: its retention walks the folder trees kept
/// here, reading each record where the catalogue locates it, and lets an
/// expired backup go here; a backup whose trees are nowhere here
/// still stops the pass, and the report says why (ADR-0232 §3 and §4). Holds
/// FR-DEST-021's copies for such a set: it keeps a
/// copy of each metadata blob it ships, each folder tree a run reads from the
/// peer once it verifies, and its staging archive's trees when it is made
/// direct-ship, where a set with a local path keeps none (ADR-0232 §1 and §2).
/// Holds FR-GC-010 for such a set: its peer lets go of the snapshots its
/// policy drops by where the catalogue places what the keep-set reaches, and
/// is sent a whole copy, with a notice that says why, where the catalogue
/// places a reached object nowhere (ADR-0232 Amendment 4). The peer lets go
/// of a blob the catalogue places something in and the keep-set does not
/// keep, and keeps one the catalogue knows nothing of (ADR-0232 Amendment 6).
/// </summary>
/// <remarks>
/// <para>
/// Before this suite a direct-ship set refused every peer destination in
/// <c>BeginRunAsync</c>, so a set whose only destination was a peer could not
/// capture at all — the run found nowhere to write and failed. The shape is
/// not exotic: a household that keeps its backups at a friend's house and
/// nowhere else is exactly the configuration the peer protocol exists for,
/// and direct-ship is the default for a new set.
/// </para>
/// <para>
/// The assertion that matters is the last one in each test: the standalone
/// recovery tool restores the captured file from the replica, with only the
/// passphrase. A replica that merely has the right object count
/// is not a backup.
/// </para>
/// </remarks>
[TestClass]
public sealed class DirectShipPeerTests : IDisposable
{
    private readonly HostHarness _harness = new();

    private readonly string _destinationState =
        Path.Combine(Path.GetTempPath(), "fbp-direct-peer", Guid.NewGuid().ToString("n"));

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private const ulong PairedAt = 1_722_600_000_000;

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string MetadataRoot => Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId);

    private IPEndPoint? _endpoint;
    private RemoteServiceListener? _listener;
    private PeerKeypair? _listenerKeypair;
    private PeerGrantStore? _destinationGrants;

    private string DestinationAddress => $"{_endpoint!.Address}:{_endpoint.Port}";

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_CapturesStraightToTheReplica()
    {
        // No local path anywhere in this set: the peer is the whole of its
        // durability, which is the configuration the old refusal made
        // impossible.
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        _harness.WriteSourceFile("docs/big.bin", new string('b', 300_000));

        await RunOnceAsync();

        // The agent kept the planning copy and no file content at all — the
        // direct-ship promise, unchanged by the destination's kind.
        Assert.IsTrue(File.Exists(Path.Combine(MetadataRoot, "repository-format")));
        Assert.IsEmpty(DataBlobsHere(), "the agent's state must hold no file content");

        var replica = await ReplicaPathAsync();
        Assert.IsTrue(
            Directory.GetFiles(Path.Combine(replica, "blobs"), "*", SearchOption.AllDirectories).Length > 0,
            "the peer holds no blobs — the content never shipped");
        await AssertReplicaHoldsTheMetadataPlaneAsync(replica);

        var record = DestinationSyncStore.Open(_harness.StateDirectory).Find(_harness.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.AreEqual(
            DestinationSyncState.InSync, record.State, $"state={record.State} error={record.LastError}");

        await AssertRestoresFromAsync(replica, "docs/report.txt", "the words worth keeping");
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_KeepsACopyOfEachMetadataBlobItShips()
    {
        // Outside a run nothing reads the peer, so the folder trees the set's
        // backups build on are kept here, as a set of stores alone keeps them
        // (ADR-0232 §1). The data stays at the peer alone.
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        _harness.WriteSourceFile("docs/big.bin", new string('b', 300_000));

        await RunOnceAsync();

        var shipped = BlobsUnder(await ReplicaPathAsync(), MetadataPlane);
        Assert.IsNotEmpty(shipped, "the premise: the run shipped metadata blobs");
        CollectionAssert.AreEquivalent(
            shipped, MetadataBlobsHere(), "each metadata blob the peer took is kept here, and nothing else");
        Assert.IsEmpty(DataBlobsHere(), "no data blob is kept here");
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_ATreeWithNoCopyHere_IsKeptOnceReadFromThePeer()
    {
        // A set made direct-ship before it kept its trees has none of them
        // here. A backup reads the trees it builds on from the peer, over the
        // run's session, and keeps each once it verifies (ADR-0232 §2). The
        // journal names only the folder that changed, so the backup builds on
        // the others' trees rather than walking them again.
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the first draft");
        _harness.WriteSourceFile("notes/list.txt", "the same in both backups");
        await RunOnceAsync(new NamingJournal("docs"));

        var replica = await ReplicaPathAsync();
        var first = BlobsUnder(replica, MetadataPlane);
        Assert.IsNotEmpty(first, "the premise: the first backup shipped metadata blobs");
        var kept = Path.Combine(MetadataRoot, "blobs");
        if (Directory.Exists(kept))
        {
            Directory.Delete(kept, recursive: true);
        }

        Assert.IsEmpty(MetadataBlobsHere(), "the premise: no tree is kept here");

        _harness.WriteSourceFile("docs/report.txt", "the second draft");
        await RunOnceAsync(new NamingJournal("docs"));

        CollectionAssert.IsSubsetOf(
            first, MetadataBlobsHere(), "each tree the second backup read from the peer is kept here");
        CollectionAssert.AreEquivalent(
            BlobsUnder(replica, MetadataPlane), MetadataBlobsHere(), "with those it shipped, and nothing else");
        Assert.IsEmpty(DataBlobsHere(), "no data blob is kept here");
    }

    [TestMethod]
    public async Task StagingSet_ItsOnlyDestinationAPeer_MadeDirectShip_KeepsTheStagingArchivesTrees()
    {
        // The staging archive holds every folder tree the set wrote, so the
        // switch copies them into the metadata store with the metadata, as
        // it does for a set of stores alone (ADR-0232 §1, ADR-0196
        // Amendment 4).
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false, directShip: false);
        _harness.WriteSourceFile("docs/report.txt", "written through staging");
        await OlderBuildStaging.BackUpAsync(_harness);
        var staged = BlobsUnder(Path.Combine(_harness.ArchivesRoot, _harness.DocsSetId), MetadataPlane);
        Assert.IsNotEmpty(staged, "the premise: the staging archive holds the set's trees");

        WriteConfiguration(fingerprint, withVault: false, directShip: true);
        await using var runtime = await StartRuntimeAsync();
        Assert.IsNotNull(await runtime.ExistingArchiveAsync(_harness.DocsSetId, Timeout));

        CollectionAssert.AreEquivalent(staged, MetadataBlobsHere(), "each tree the staging archive holds is kept here");
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_RetentionWalksTheTreesKeptHere()
    {
        // Outside a run the archive reads no peer, and a copy here is never
        // listed. The pass reads each record where the catalogue says it is,
        // and the archive answers a metadata blob from the copy here
        // (ADR-0232 §3).
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        await RunOnceAsync();

        var lines = await RetentionDryRunAsync();

        var report = string.Join(" | ", lines);
        Assert.DoesNotContain("would not walk", report, StringComparison.Ordinal);
        Assert.DoesNotContain("names a peer and no local path", report, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_ABackupWhoseTreesAreNowhereHere_StopsThePass_AndSaysWhy()
    {
        // A backup kept from before this build named trees only the peer
        // holds. Its walk fails, the pass lets nothing go, and the report
        // says why beside what the walk failed on (ADR-0232 §4).
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        await RunOnceAsync();
        Directory.Delete(Path.Combine(MetadataRoot, "blobs"), recursive: true);

        var lines = await RetentionDryRunAsync();

        Assert.IsTrue(
            lines.Any(line => line.Contains("protected closure would not walk", StringComparison.Ordinal)),
            "the premise: the walk fails for a backup whose trees are nowhere here. " + string.Join(" | ", lines));
        var cause = Assert.ContainsSingle(
            lines.Where(line => line.Contains("names a peer and no local path", StringComparison.Ordinal)));
        Assert.StartsWith("docs: ", cause, StringComparison.Ordinal);
        Assert.Contains("lets nothing go", cause, StringComparison.Ordinal);
        Assert.Contains("neither written nor read here since", cause, StringComparison.Ordinal);
        Assert.DoesNotContain("Q31", cause, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_RetentionLetsExpiredBackupsGoHereAndAtThePeer()
    {
        // Three backups of one day, of which the policy keeps the newest. The
        // first pass tombstones the two older, a fourth backup is the grace
        // they wait out, and the second deletes them here. The peer's
        // keep-set is drawn from where the catalogue places what it reaches,
        // so the peer lets their snapshots go too, and what it keeps still
        // restores (ADR-0232 §3). Outside a run this machine lists no data
        // blob for this set, so the catalogue vouches for each it places
        // something in: the peer lets go of the data and the trees only the
        // expired backups held (ADR-0232 Amendment 6).
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(
            fingerprint, withVault: false, retention: new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 });
        CaptureDay.HoldToOneDay();
        await _harness.SetupAsync();
        await using var runtime = await StartRuntimeAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        await BackUpAsync(runtime, "first");
        var first = SnapshotsUnder(MetadataRoot).Single();
        var replica = await ReplicaPathAsync();
        var dataAfterFirst = BlobsUnder(replica, DataPlane);
        var treesAfterFirst = BlobsUnder(replica, MetadataPlane);
        await BackUpAsync(runtime, "second");
        var second = SnapshotsUnder(MetadataRoot).Except([first]).Single();
        var secondsOwnData = BlobsUnder(replica, DataPlane).Except(dataAfterFirst).ToList();
        var secondsOwnTrees = BlobsUnder(replica, MetadataPlane).Except(treesAfterFirst).ToList();
        Assert.IsNotEmpty(secondsOwnData, "the premise: the second backup shipped data of its own");
        Assert.IsNotEmpty(secondsOwnTrees, "the premise: the second backup shipped trees of its own");
        await BackUpAsync(runtime, "third");
        Assert.HasCount(3, SnapshotsUnder(MetadataRoot), "the premise: three snapshots before any pass");

        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout), out var firstPass);
        await BackUpAsync(runtime, "fourth");
        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout), out var secondPass);

        var report = string.Join(" | ", firstPass.Lines.Concat(secondPass.Lines));
        Assert.DoesNotContain("would not walk", report, StringComparison.Ordinal);
        Assert.HasCount(2, SnapshotsUnder(MetadataRoot), "the second pass deleted the two older snapshots: " + report);
        var atThePeer = SnapshotsUnder(replica);
        CollectionAssert.IsSubsetOf(atThePeer, SnapshotsUnder(MetadataRoot), "the peer holds no snapshot the set let go: " + report);
        CollectionAssert.DoesNotContain(atThePeer, first, "the peer let the first backup go: " + report);
        CollectionAssert.DoesNotContain(atThePeer, second, "the peer let the second backup go: " + report);
        Assert.IsEmpty(
            secondsOwnData.Intersect(BlobsUnder(replica, DataPlane)),
            "the peer let go of the data only the second backup held: " + report);
        Assert.IsEmpty(
            secondsOwnTrees.Intersect(BlobsUnder(replica, MetadataPlane)),
            "the peer let go of the trees only the second backup held: " + report);
        var restored = await RestoredFromEachAsync(replica, "docs/a.txt");
        CollectionAssert.Contains(restored, "fourth", "the newest backup restores from the peer");
        CollectionAssert.IsSubsetOf(restored, new[] { "third", "fourth" }, "each backup the peer keeps restores");
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_ABlobTheCatalogueKnowsNothingOf_StaysAtThePeer()
    {
        // The catalogue vouches only for a blob it places something in
        // (ADR-0232 Amendment 6). One it knows nothing of may hold the only
        // copy of something trimmed here, or be another machine's, so the
        // peer keeps it though no backup it keeps reaches it. Here the
        // catalogue forgets the data only the second backup held, and the
        // peer still lets the second backup's snapshot go.
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(
            fingerprint, withVault: false, retention: new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 });
        CaptureDay.HoldToOneDay();
        await _harness.SetupAsync();
        await using var runtime = await StartRuntimeAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        await BackUpAsync(runtime, "first");
        var replica = await ReplicaPathAsync();
        var dataAfterFirst = BlobsUnder(replica, DataPlane);
        await BackUpAsync(runtime, "second");
        var secondsOwnData = BlobsUnder(replica, DataPlane).Except(dataAfterFirst).ToList();
        Assert.IsNotEmpty(secondsOwnData, "the premise: the second backup shipped data of its own");
        await BackUpAsync(runtime, "third");
        Assert.AreEqual(secondsOwnData.Count, await ForgetBlobsAsync(runtime, secondsOwnData), "the premise: the catalogue forgot them");

        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout), out var firstPass);
        await BackUpAsync(runtime, "fourth");
        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout), out var secondPass);

        var report = string.Join(" | ", firstPass.Lines.Concat(secondPass.Lines));
        CollectionAssert.IsSubsetOf(
            SnapshotsUnder(replica), SnapshotsUnder(MetadataRoot), "the peer holds no snapshot the set let go: " + report);
        CollectionAssert.IsSubsetOf(
            secondsOwnData, BlobsUnder(replica, DataPlane), "the peer keeps a blob the catalogue knows nothing of: " + report);
        CollectionAssert.Contains(
            await RestoredFromEachAsync(replica, "docs/a.txt"), "fourth", "the newest backup restores from the peer");
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_APersonsDeletionWalksTheTreesKeptHere()
    {
        // A person's deletion runs a pass of its own, and it reads each
        // record where the catalogue says it is, as an expiry's does
        // (ADR-0232 §3).
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        await _harness.SetupAsync();
        await using var runtime = await StartRuntimeAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);
        await BackUpAsync(runtime, "first");
        await BackUpAsync(runtime, "second");
        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
        var oldest = listed.Snapshots
            .Where(snapshot => snapshot.BackupSetId == _harness.DocsSetId)
            .MinBy(snapshot => snapshot.CapturedAt)!.SnapshotId;

        Assert.IsInstanceOfType<DeleteSnapshotsResult>(
            await handler.ExecuteAsync(
                new DeleteSnapshotsCommand(_harness.DocsSetId, [oldest], Apply: true, ReclaimGrant: grant), Timeout),
            out var requested);

        var report = string.Join(" | ", requested.Lines);
        Assert.DoesNotContain("would not walk", report, StringComparison.Ordinal);
        Assert.DoesNotContain("names a peer and no local path", report, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectShipSet_ItsOnlyDestinationAPeer_AKeepSetReachingAnObjectPlacedNowhere_SendsAWholeCopyAndSaysWhy()
    {
        // The peer's keep-set is drawn from where the catalogue places what
        // it reaches. With the data blobs' locations forgotten, the trees
        // still walk, but the file content they reach is placed nowhere: no
        // blob that holds it can be named, so the peer is sent a whole copy
        // and lets nothing go, and the notice says why (ADR-0232 Amendment 4).
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(
            fingerprint, withVault: false, retention: new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 });
        CaptureDay.HoldToOneDay();
        await _harness.SetupAsync();
        await using var runtime = await StartRuntimeAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);
        await BackUpAsync(runtime, "first");
        await BackUpAsync(runtime, "second");
        var replica = await ReplicaPathAsync();
        var held = SnapshotsUnder(replica);
        Assert.HasCount(2, held, "the premise: the peer holds both backups");
        Assert.IsGreaterThan(0, await ForgetWhereDataIsAsync(runtime), "the premise: the catalogue placed file content");

        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout), out var pass);

        var report = string.Join(" | ", pass.Lines);
        CollectionAssert.AreEquivalent(held, SnapshotsUnder(replica), "the peer let nothing go: " + report);
        var notice = Assert.ContainsSingle(
            runtime.Notices.Unacknowledged.Where(notice => notice.Key == $"convergence-unavailable:{_harness.DocsSetId}:friend"),
            report);
        Assert.Contains("received a whole copy", notice.Message, StringComparison.Ordinal);
        Assert.Contains("places in no blob", notice.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectShipSet_APeerBesideALocalPath_RetentionWalksAndNamesNoSuchCause()
    {
        // The local path is what the archive reads outside a run, so the
        // walk succeeds and there is no cause to name.
        Directory.CreateDirectory(Vault);
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: true);
        _harness.WriteSourceFile("docs/report.txt", "kept in two places");
        await RunOnceAsync();

        var lines = await RetentionDryRunAsync();

        Assert.IsFalse(
            lines.Any(line => line.Contains("would not walk", StringComparison.Ordinal)), string.Join(" | ", lines));
        Assert.IsFalse(
            lines.Any(line => line.Contains("Q31", StringComparison.Ordinal)), string.Join(" | ", lines));
    }

    [TestMethod]
    public async Task DirectShipSet_APeerBesideALocalPath_ShipsToBoth()
    {
        // The mixed set: the two destination kinds advance independently and
        // each ends a whole repository, which is ADR-0046's fan-out promise
        // with one of the fans now being a peer.
        Directory.CreateDirectory(Vault);
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: true);
        _harness.WriteSourceFile("docs/report.txt", "kept in two places");

        await RunOnceAsync();

        var local = Assert.ContainsSingle(Directory.GetDirectories(Vault));
        var replica = await ReplicaPathAsync();
        await AssertReplicaHoldsTheMetadataPlaneAsync(replica);
        Assert.IsEmpty(MetadataBlobsHere(), "a set with a local path reads its trees there, and keeps none here");

        var ledger = DestinationSyncStore.Open(_harness.StateDirectory);
        foreach (var name in new[] { "vault", "friend" })
        {
            var record = ledger.Find(_harness.DocsSetId, name);
            Assert.IsNotNull(record, $"'{name}' has no ledger row");
            Assert.AreEqual(
                DestinationSyncState.InSync, record.State, $"{name}: state={record.State} error={record.LastError}");
        }

        await AssertRestoresFromAsync(local, "docs/report.txt", "kept in two places");
        await AssertRestoresFromAsync(replica, "docs/report.txt", "kept in two places");
    }

    [TestMethod]
    public async Task DirectShipSet_ASecondCapture_AddsToTheReplicaWithoutDisturbingTheFirst()
    {
        // The incremental shape over a live session. The second run opens a
        // second exchange, learns from the inventory what the peer already has,
        // and ships only the new work — and both snapshots must still restore,
        // because a replica that holds the newest snapshot and has lost the
        // closure of an older one is a replica that lies about its history.
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the first draft");

        await RunOnceAsync();
        var replica = await ReplicaPathAsync();

        _harness.WriteSourceFile("docs/report.txt", "the second draft");
        _harness.WriteSourceFile("docs/appendix.txt", "and something new");
        await RunOnceAsync();

        await AssertReplicaHoldsTheMetadataPlaneAsync(replica);
        Assert.HasCount(
            2,
            Directory.GetFiles(Path.Combine(replica, "snapshots"), "*", SearchOption.AllDirectories),
            "the peer holds one snapshot, so the second capture shipped nothing or replaced the first");

        var listing = await RunRecoveryAsync(
            "snapshots", "--repo", replica, "--passphrase-env", _harness.PassphraseVariable);
        Assert.AreEqual(0, listing.ExitCode, listing.Error);
        var snapshots = listing.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])
            .ToList();
        Assert.HasCount(2, snapshots);

        // Both, restored out of the peer's replica alone.
        var drafts = new List<string>();
        foreach (var snapshot in snapshots)
        {
            var into = Path.Combine(_harness.WorkPath, "recovered-" + snapshot[..8]);
            var restore = await RunRecoveryAsync(
                "restore", "--repo", replica, "--passphrase-env", _harness.PassphraseVariable,
                "--snapshot", snapshot, "--output", into);
            Assert.AreEqual(0, restore.ExitCode, restore.Error);
            drafts.Add(await File.ReadAllTextAsync(
                Path.Combine(into, "docs", "report.txt"), Timeout));
        }

        Assert.Contains("the first draft", drafts);
        Assert.Contains("the second draft", drafts);
    }

    [TestMethod]
    public async Task DirectShipSet_ThePeerIsUnreachable_TheLocalSiblingStillReceives()
    {
        // The drop rule, unchanged for a peer: one destination that cannot be
        // dialled is that destination's failure and never the capture's, while
        // a healthy sibling remains (ADR-0046 §3). The peer is declared at an
        // address nothing is listening on.
        Directory.CreateDirectory(Vault);
        var fingerprint = await StartDestinationAsync();
        var unreachable = new IPEndPoint(IPAddress.Loopback, _endpoint!.Port);
        await _listener!.DisposeAsync();
        _listener = null;

        WriteConfiguration(fingerprint, withVault: true, address: $"{unreachable.Address}:{unreachable.Port}");
        _harness.WriteSourceFile("docs/report.txt", "the sibling still gets it");

        await RunOnceAsync();

        var local = Assert.ContainsSingle(Directory.GetDirectories(Vault));
        await AssertRestoresFromAsync(local, "docs/report.txt", "the sibling still gets it");

        var record = DestinationSyncStore.Open(_harness.StateDirectory).Find(_harness.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.AreNotEqual(
            DestinationSyncState.InSync, record.State, "a peer nothing answered for cannot be in sync");
        Assert.AreNotEqual(
            DestinationSyncState.NotSupported, record.State,
            "an unreachable peer is unreachable, never an incapacity of this build");
    }

    [TestMethod]
    public async Task DirectShipSet_AWholeSchedulerPass_LeavesThePeerHoldingWhatItWasSent()
    {
        await _harness.SetupAsync();
        // Capture is only the first half of a pass: the fan-out and the
        // verification cadence run behind it, both of them written against a
        // source that holds the bytes. A peer-only direct-ship set has no such
        // source — the peer holds the only copy — so this test exists to hold
        // the outcome that matters whatever those phases decide they can do:
        // the replica the capture shipped is still there afterwards, whole,
        // and the pair is not recorded as failed.
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "one pass, end to end");

        var run = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "run", "--archives", _harness.ArchivesRoot, "--state", _harness.StateDirectory,
            "--once");
        Assert.AreEqual(0, run.ExitCode, run.Error);

        var replica = await ReplicaPathAsync();
        await AssertReplicaHoldsTheMetadataPlaneAsync(replica);
        Assert.IsTrue(
            Directory.GetFiles(Path.Combine(replica, "blobs"), "*", SearchOption.AllDirectories).Length > 0,
            "the pass left the peer holding no blobs — something after the capture took them away");

        var record = DestinationSyncStore.Open(_harness.StateDirectory).Find(_harness.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.AreNotEqual(
            DestinationSyncState.Failed, record.State,
            $"the pass recorded the peer as failed: {record.LastError}");

        // And the proof. The fan-out phase behind the capture cannot challenge
        // this peer against this side's own bytes, because for this set there
        // are none — so it reads the replica back instead and authenticates a
        // record inside a sampled blob under the repository's own key, which
        // needs no second copy at all
        // ([ADR-0058](../../docs/adr/0058-peer-write-adapter.md) §8).
        Assert.IsNotNull(
            record.VerifiedAt,
            "the pass left the only copy of this set's content unexamined");
        Assert.IsGreaterThan(0, record.VerifiedObjects);
        Assert.IsEmpty(
            FallbackPlan.Application.NoticeStore.Open(_harness.StateDirectory).Unacknowledged
                .Where(entry => entry.Message.Contains("unchecked", StringComparison.Ordinal)),
            "the set was proved, so nothing should be telling the operator it was not");

        await AssertRestoresFromAsync(replica, "docs/report.txt", "one pass, end to end");
    }

    [TestMethod]
    public async Task DirectShipSet_AnUpgradeRecordWrittenAtTheSource_ReachesTheReplicaOnTheNextPass()
    {
        // The descriptor cannot carry a format upgrade to a peer: 03 §5 has
        // the destination commit an object it lacks and keep the one it has,
        // and 06 §3 forbids deleting `repository-format` by instruction, so a
        // rewritten descriptor would reach no replica ever. An append-only
        // record needs no protocol change at all — the commit path validates
        // that the key parses and nothing else, so an unfamiliar immutable
        // object rides the exchange the blobs ride.
        ServiceRuntime.ArchiveFormatVersion = FallbackPlan.Domain.FormatVersions.SealedDataPlane;
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the first draft");
        await RunOnceAsync();

        var replica = await ReplicaPathAsync();
        var upgradeKey = FormatUpgradeRecordCodec.KeyFor(FallbackPlan.Domain.FormatVersions.RelocatableRecords);
        var replicaStore = new LocalFileSystemObjectStore(replica);
        Assert.IsNull(await ReadAsync(replicaStore, ObjectKey.Parse(upgradeKey)));

        await WriteUpgradeAsync(FallbackPlan.Domain.FormatVersions.RelocatableRecords);

        _harness.WriteSourceFile("docs/report.txt", "the second draft");
        var pass = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "run", "--archives", _harness.ArchivesRoot, "--state", _harness.StateDirectory,
            "--once");
        Assert.AreEqual(0, pass.ExitCode, pass.Error);

        var carried = await ReadAsync(replicaStore, ObjectKey.Parse(upgradeKey));
        Assert.IsNotNull(carried, "the upgrade record never reached the peer's replica");
        Assert.AreEqual(
            FallbackPlan.Domain.FormatVersions.RelocatableRecords,
            FormatUpgradeRecordCodec.Decode(carried).Value.ToVersion);
    }

    /// <summary>
    /// Writes a signed upgrade record into this set's own metadata plane —
    /// which for a direct-ship set is the state directory — exactly as the
    /// service's own upgrade path will.
    /// </summary>
    private async Task WriteUpgradeAsync(ushort toVersion)
    {
        var store = new LocalFileSystemObjectStore(MetadataRoot);
        using var passphrase = Passphrase.Create(
            Environment.GetEnvironmentVariable(_harness.PassphraseVariable)!);
        var (repository, authority) = await RepositoryLifecycle.OpenForReadAsync(store, passphrase, Timeout);
        using (repository)
        using (authority)
        {
            await RepositoryLifecycle.WriteFormatUpgradeAsync(
                store, repository.Descriptor, repository.Credential, toVersion,
                new byte[16],
                (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Timeout);
        }
    }

    /// <summary>
    /// Every object the planning copy holds is at the peer, byte for byte —
    /// the metadata plane is what makes the replica openable on its own.
    /// </summary>
    [TestMethod]
    public async Task DirectShipSet_ItsRunAcknowledged_FilesAndCountsTheReceiptThePeerSigned()
    {
        // ADR-0064 left this as its own named follow-up: the adapter "receives
        // the receipt with the run's acknowledgement and reads only its
        // count", leaving the peer's strongest statement about what it holds
        // — made at the moment the capture reached it — on the floor, and the
        // pair counted only if a later sync pass happened to fall due.
        var fingerprint = await StartDestinationAsync();
        WriteConfiguration(fingerprint, withVault: false);
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");

        await RunOnceAsync();

        var filed = Assert.ContainsSingle(
            ReplicationReceiptStore.Open(_harness.StateDirectory).List());
        Assert.IsTrue(filed.Verified, filed.Problem);
        Assert.AreEqual(DeletionReceiptRole.Commander, filed.Role);
        Assert.AreEqual("docs", filed.Set);
        Assert.AreEqual("friend", filed.Destination);
        Assert.IsNotNull(filed.Receipt);
        Assert.AreEqual(fingerprint, filed.SignerFingerprint);
        Assert.IsTrue(
            filed.Receipt!.CommittedCount > 0,
            "the run shipped this capture, and the receipt is the peer's statement of committing it");
        Assert.IsTrue(filed.Receipt.HeldObjects >= filed.Receipt.CommittedCount);

        // The destination filed its own copy of the same exchange, and the two
        // sides' files share a name because they share a session and an issue
        // time — neither depends on the other's.
        var theirs = Assert.ContainsSingle(ReplicationReceiptStore.Open(_destinationState).List());
        Assert.AreEqual(Path.GetFileName(filed.Path), Path.GetFileName(theirs.Path));

        // Counted on the strength of what the peer signed for, without a sync
        // pass: a source cannot cheaply list a peer's replica, so the run's
        // own acknowledgement is the only measurement it will get today.
        var record = DestinationSyncStore.Open(_harness.StateDirectory).Find(_harness.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.IsNotNull(record.MeasuredAt, "the pair is counted complete under the receipt it verified");
        Assert.IsTrue(record.HeldBytes > 0);
        Assert.AreEqual(record.OwedBytes, record.HeldBytes);
    }

    private async Task AssertReplicaHoldsTheMetadataPlaneAsync(string replicaPath)
    {
        var metadata = new LocalFileSystemObjectStore(MetadataRoot);
        var replica = new LocalFileSystemObjectStore(replicaPath);
        await foreach (var entry in metadata.ListAsync(ObjectPrefix.All, ListOptions.Default, Timeout))
        {
            var mine = await ReadAsync(metadata, entry.Key);
            var theirs = await ReadAsync(replica, entry.Key);
            Assert.IsNotNull(theirs, $"the replica is missing {entry.Key.Value}");
            Assert.IsTrue(
                mine.AsSpan().SequenceEqual(theirs),
                $"the replica's {entry.Key.Value} is not byte-identical to the planning copy");
        }
    }

    /// <summary>The headline: the standalone tool restores the file from this repository alone.</summary>
    private async Task AssertRestoresFromAsync(string repositoryPath, string relativePath, string expected)
    {
        var listing = await RunRecoveryAsync(
            "snapshots", "--repo", repositoryPath, "--passphrase-env", _harness.PassphraseVariable);
        Assert.AreEqual(0, listing.ExitCode, listing.Error);
        var snapshot = listing.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        var into = Path.Combine(_harness.WorkPath, "recovered-" + Guid.NewGuid().ToString("n")[..8]);
        var restore = await RunRecoveryAsync(
            "restore", "--repo", repositoryPath, "--passphrase-env", _harness.PassphraseVariable,
            "--snapshot", snapshot, "--output", into);
        Assert.AreEqual(0, restore.ExitCode, restore.Error);
        Assert.AreEqual(
            expected,
            await File.ReadAllTextAsync(Path.Combine(into, relativePath.Replace('/', Path.DirectorySeparatorChar)), Timeout));
    }

    /// <summary>What <paramref name="relativePath"/> holds in each snapshot the repository lists, restored from it.</summary>
    private async Task<List<string>> RestoredFromEachAsync(string repositoryPath, string relativePath)
    {
        var listing = await RunRecoveryAsync(
            "snapshots", "--repo", repositoryPath, "--passphrase-env", _harness.PassphraseVariable);
        Assert.AreEqual(0, listing.ExitCode, listing.Error);
        var restored = new List<string>();
        foreach (var line in listing.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var snapshot = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            var into = Path.Combine(_harness.WorkPath, "recovered-" + Guid.NewGuid().ToString("n")[..8]);
            var restore = await RunRecoveryAsync(
                "restore", "--repo", repositoryPath, "--passphrase-env", _harness.PassphraseVariable,
                "--snapshot", snapshot, "--output", into);
            Assert.AreEqual(0, restore.ExitCode, restore.Error);
            restored.Add(await File.ReadAllTextAsync(
                Path.Combine(into, relativePath.Replace('/', Path.DirectorySeparatorChar)), Timeout));
        }

        return restored;
    }

    /// <summary>
    /// Forgets every location the set's catalogue holds in a data blob, so the
    /// trees still read but the file content they reach is placed nowhere.
    /// </summary>
    /// <returns>How many locations were forgotten.</returns>
    private async Task<int> ForgetWhereDataIsAsync(ServiceRuntime runtime)
    {
        var archive = await runtime.ExistingArchiveAsync(_harness.DocsSetId, Timeout);
        Assert.IsNotNull(archive, "the premise: the set has an archive");
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={archive.CataloguePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM object_locations WHERE blob_ref IN (
                SELECT n.blob_ref FROM location_blobs n JOIN blobs b ON b.blob_id = n.blob_id WHERE b.blob_class = 1);
            """;
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Forgets each of <paramref name="blobKeys"/> in the set's catalogue: the
    /// blob, the number its locations name it by, and every location in it.
    /// </summary>
    /// <returns>How many of the blobs the catalogue had known.</returns>
    private async Task<int> ForgetBlobsAsync(ServiceRuntime runtime, IReadOnlyCollection<string> blobKeys)
    {
        var archive = await runtime.ExistingArchiveAsync(_harness.DocsSetId, Timeout);
        Assert.IsNotNull(archive, "the premise: the set has an archive");
        var names = blobKeys.Select(key => key[(key.LastIndexOf('/') + 1)..]).ToHashSet(StringComparer.Ordinal);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={archive.CataloguePath}");
        connection.Open();
        var forgotten = new List<byte[]>();
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT blob_id, store_blob_key FROM blobs;";
            using var rows = read.ExecuteReader();
            while (rows.Read())
            {
                if (names.Contains(Domain.Identifiers.StoreBlobKey.FromBytes((byte[])rows.GetValue(1)).ToBase32()))
                {
                    forgotten.Add((byte[])rows.GetValue(0));
                }
            }
        }

        foreach (var blobId in forgotten)
        {
            using var forget = connection.CreateCommand();
            forget.CommandText = """
                DELETE FROM object_locations WHERE blob_ref IN (SELECT blob_ref FROM location_blobs WHERE blob_id = $blob);
                DELETE FROM location_blobs WHERE blob_id = $blob;
                DELETE FROM blobs WHERE blob_id = $blob;
                """;
            forget.Parameters.AddWithValue("$blob", blobId);
            forget.ExecuteNonQuery();
        }

        return forgotten.Count;
    }

    private async Task<byte[]?> ReadAsync(LocalFileSystemObjectStore store, ObjectKey key)
    {
        using var read = await store.OpenReadAsync(key, range: null, Timeout);
        if (read.Outcome != OpenReadOutcome.Found || read.Content is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await read.Content.CopyToAsync(buffer, Timeout);
        return buffer.ToArray();
    }

    /// <summary>
    /// The replica directory, waited for: the destination finishes committing
    /// its side after the sender has already returned.
    /// </summary>
    private async Task<string> ReplicaPathAsync()
    {
        var replicas = Path.Combine(_destinationState, "replicas");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (true)
        {
            var directories = Directory.Exists(replicas) ? Directory.GetDirectories(replicas) : [];
            if (directories.Length == 1
                && File.Exists(Path.Combine(directories[0], "repository-format"))
                && Directory.Exists(Path.Combine(directories[0], "snapshots")))
            {
                return directories[0];
            }

            Assert.IsTrue(
                DateTimeOffset.UtcNow < deadline,
                $"the peer holds {directories.Length} replica(s) and none of them is a whole repository");
            await Task.Delay(100, Timeout);
        }
    }

    private const string MetadataPlane = "blobs/meta/";

    /// <summary>Each snapshot object in the repository at <paramref name="root"/>, by its key from <c>snapshots/</c> on.</summary>
    private static List<string> SnapshotsUnder(string root)
    {
        var snapshots = Path.Combine(root, "snapshots");
        return Directory.Exists(snapshots)
            ? [.. Directory.GetFiles(snapshots, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))]
            : [];
    }

    private async Task BackUpAsync(ServiceRuntime runtime, string content)
    {
        // At the clock's time: a run dated ahead of it would leave the peer's
        // last success behind the last completed run, and the next run would
        // leave the peer to catch-up.
        _harness.WriteSourceFile("docs/a.txt", content);
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    private const string DataPlane = "blobs/data/";

    /// <summary>Each metadata blob kept in the set's metadata store, by its key from <c>blobs/</c> on.</summary>
    private List<string> MetadataBlobsHere() => BlobsUnder(MetadataRoot, MetadataPlane);

    private List<string> DataBlobsHere() => BlobsUnder(MetadataRoot, DataPlane);

    /// <summary>Each blob of one plane in the repository at <paramref name="root"/>, by its key from <c>blobs/</c> on.</summary>
    private static List<string> BlobsUnder(string root, string plane)
    {
        var blobs = Path.Combine(root, "blobs");
        return Directory.Exists(blobs)
            ? [.. Directory.GetFiles(blobs, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(key => key.StartsWith(plane, StringComparison.Ordinal))]
            : [];
    }

    private async Task<ServiceRuntime> StartRuntimeAsync(IChangeJournal? changeJournal = null)
    {
        var options = new ServiceOptions
        {
            ArchivesRoot = _harness.ArchivesRoot,
            StateDirectory = _harness.StateDirectory,
            VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
        };
        return await ServiceRuntime.StartAsync(
            changeJournal is null ? options : options with { ChangeJournal = changeJournal }, Timeout);
    }

    private async Task RunOnceAsync(IChangeJournal? changeJournal = null)
    {
        await _harness.SetupAsync();
        await using var runtime = await StartRuntimeAsync(changeJournal);

        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    private async Task<IReadOnlyList<string>> RetentionDryRunAsync()
    {
        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
        Assert.IsInstanceOfType<RetentionResult>(
            await new ServiceCommandHandler(runtime, RemoteBindingState.Off)
                .ExecuteAsync(new RetentionCommand(Apply: false), Timeout),
            out var result);
        return result.Lines;
    }

    private void WriteConfiguration(
        string fingerprint, bool withVault, string? address = null, bool directShip = true,
        RetentionConfiguration? retention = null)
    {
        List<DestinationConfiguration> destinations =
        [
            new()
            {
                Id = new string('1', 32),
                Name = "friend",
                Kind = DestinationKind.Peer,
                Fingerprint = fingerprint,
                Endpoint = address ?? DestinationAddress,
                Priority = 5,
            },
        ];
        List<SetDestinationReference> references = [new() { Ref = "friend" }];
        if (withVault)
        {
            destinations.Add(new()
            {
                Id = new string('2', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
            });
            references.Add(new() { Ref = "vault" });
        }

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = destinations,
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = references,
                    DirectShip = directShip,
                    Retention = retention,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    private async Task<string> StartDestinationAsync()
    {
        using var sourceKeypair = PeerKeypairStore.Open(_harness.StateDirectory);
        using var destinationKeypair = PeerKeypairStore.Open(_destinationState);

        _destinationGrants = PeerGrantStore.Open(_destinationState);
        _destinationGrants.Pin(new PeerGrant(
            sourceKeypair.Identity, "source", PeerRole.StoresHere, PeerTerms.None, PairedAt));

        var sourceGrants = PeerGrantStore.Open(_harness.StateDirectory);
        sourceGrants.Pin(new PeerGrant(
            destinationKeypair.Identity, "destination", PeerRole.StoresForUs, PeerTerms.None, PairedAt));

        _listenerKeypair = PeerKeypairStore.Open(_destinationState);
        _listener = RemoteServiceListener.Start(
            _listenerKeypair, _destinationGrants, new IPEndPoint(IPAddress.Loopback, 0), "fallbackplan-agent/test",
            log: null, replicationStateDirectory: _destinationState);
        _listener.Bind(new UnusedService());
        _endpoint = _listener.Endpoint;

        await Task.CompletedTask;
        return destinationKeypair.Identity.Fingerprint;
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunRecoveryAsync(params string[] args)
    {
        var output = new StringWriter(new StringBuilder(), System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(new StringBuilder(), System.Globalization.CultureInfo.InvariantCulture);
        var exit = await RecoveryHost.RunAsync(args, output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>The Bind contract needs a service; the replication path never calls it.</summary>
    private sealed class UnusedService : IFallbackPlanService
    {
        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a replication peer must not reach the command surface");

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a replication peer must not reach the command surface");
    }

    public void Dispose()
    {
        _listener?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _listenerKeypair?.Dispose();
        _timeout.Dispose();
        _harness.Dispose();

        try
        {
            if (Directory.Exists(_destinationState))
            {
                Directory.Delete(_destinationState, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }
}
