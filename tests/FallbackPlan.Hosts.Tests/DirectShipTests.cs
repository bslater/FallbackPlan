using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Diagnostics;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Direct-to-destination publication (ADR-0046): a set flagged
/// <c>direct_ship</c> captures straight into its destinations — every blob
/// ships to every in-scope destination, metadata lands both locally (the
/// planning copy) and at the destinations, and the agent's state holds no
/// file content at all. Each destination is a whole, independently
/// restorable repository; a destination that missed a run is caught up from
/// a sibling, because every committed snapshot's closure exists at at least
/// one destination by construction. Establishes FR-DEST-013 and
/// FR-DEST-015, and the direct-ship shape of FR-DEST-002, FR-DEST-003,
/// FR-DEST-004 and FR-DEST-014. A delete through the sink that a
/// destination refuses is not done, and what was refused stays listed for
/// the next pass: the sink's half of FR-GC-010. A set naming only object
/// stores may be direct-ship (FR-DEST-021). Every new set is born
/// direct-ship whatever it names, a peer-only one too, and a save that would
/// make a set stage is refused (ADR-0233 §1, FR-DEST-015). Its retention
/// takes no blob from its destinations for being held there (FR-GC-009).
/// </summary>
[TestClass]
public sealed class DirectShipTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string VaultA => Path.Combine(_harness.WorkPath, "vault-a");

    private string VaultB => Path.Combine(_harness.WorkPath, "vault-b");

    private string MetadataRoot => Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId);

    private LoggingComposition? _logging;

    public void Dispose()
    {
        _logging?.Dispose();
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task DirectShipSet_ABackup_PopulatesEveryDestinationAndKeepsNoLocalBlobs()
    {
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        _harness.WriteSourceFile("docs/big.bin", new string('b', 300_000));

        await using (var runtime = await StartAsync())
        {
            var set = runtime.Configuration.BackupSets.Single();
            var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
                .WaitAsync(Timeout);
            Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        }

        // Each destination holds a whole repository under its repository id.
        var replicaA = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        var replicaB = Assert.ContainsSingle(Directory.GetDirectories(VaultB));
        foreach (var replica in new[] { replicaA, replicaB })
        {
            Assert.IsTrue(File.Exists(Path.Combine(replica, "repository-format")), $"{replica} has no descriptor");
            Assert.IsTrue(
                Directory.Exists(Path.Combine(replica, "blobs")) && Directory
                    .GetFiles(Path.Combine(replica, "blobs"), "*", SearchOption.AllDirectories).Length > 0,
                $"{replica} holds no blobs — the content never shipped");
            Assert.IsTrue(
                Directory.GetFiles(Path.Combine(replica, "snapshots"), "*", SearchOption.AllDirectories).Length == 1,
                $"{replica} does not hold the snapshot");
        }

        // The agent keeps metadata only: descriptor, journal, index, snapshot
        // — and NO file content.
        Assert.IsTrue(File.Exists(Path.Combine(MetadataRoot, "repository-format")));
        Assert.IsTrue(Directory.Exists(Path.Combine(MetadataRoot, "snapshots")));
        var localBlobs = Path.Combine(MetadataRoot, "blobs");
        Assert.IsTrue(
            !Directory.Exists(localBlobs)
                || Directory.GetFiles(localBlobs, "*", SearchOption.AllDirectories).Length == 0,
            "the agent's state must hold no blob content");
        Assert.IsFalse(
            Directory.Exists(Path.Combine(_harness.ArchivesRoot, _harness.DocsSetId)),
            "a direct-ship set must not grow a staging archive");

        // Independently openable: each replica unlocks with the passphrase
        // alone — no agent state, no sibling, no kit.
        foreach (var replica in new[] { replicaA, replicaB })
        {
            await AssertOpensAloneAsync(replica);
        }
    }

    [TestMethod]
    public async Task DirectShipSet_ASecondBackup_ReusesInsteadOfReshipping()
    {
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "unchanged content between the two runs");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();

        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);
        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        var dataBlobsAfterFirst = Directory
            .GetFiles(Path.Combine(replica, "blobs", "data"), "*", SearchOption.AllDirectories).Length;
        Assert.IsTrue(dataBlobsAfterFirst > 0);

        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(5), userInitiated: true)
                .WaitAsync(Timeout)).Outcome);

        // The reuse decision consults the destination (the presence probe has
        // nowhere else to look), so an unchanged source ships no new data.
        Assert.AreEqual(
            dataBlobsAfterFirst,
            Directory.GetFiles(Path.Combine(replica, "blobs", "data"), "*", SearchOption.AllDirectories).Length,
            "an unchanged source must reuse, not re-ship");
        Assert.AreEqual(
            2,
            Directory.GetFiles(Path.Combine(replica, "snapshots"), "*", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    public async Task DirectShipSet_ADestinationOfflineDuringCapture_IsCaughtUpFromItsSibling()
    {
        Directory.CreateDirectory(VaultA);
        // Vault B does not exist yet — a drive that is not plugged in.
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/report.txt", "captured while B was away");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();

        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, "one reachable destination is enough to capture");

        var missedRow = runtime.DestinationSync.Find(_harness.DocsSetId, "vault-b");
        Assert.IsNotNull(missedRow);
        Assert.IsNull(missedRow.BaselineCompletedAt, "a destination that received nothing holds no baseline");

        // The drive returns; the scheduler pass catches the pair up from its
        // sibling — the sink reads blobs from whoever holds them.
        Directory.CreateDirectory(VaultB);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        var caughtUp = runtime.DestinationSync.Find(_harness.DocsSetId, "vault-b");
        Assert.IsNotNull(caughtUp?.LastSuccessAt, "the pass is the retry pump for direct-ship pairs too");

        var replicaB = Assert.ContainsSingle(Directory.GetDirectories(VaultB));
        Assert.IsTrue(
            Directory.GetFiles(Path.Combine(replicaB, "snapshots"), "*", SearchOption.AllDirectories).Length == 1,
            "the caught-up replica must hold the snapshot it missed");
        await AssertOpensAloneAsync(replicaB);
    }

    [TestMethod]
    public async Task DirectShipSet_ARestoreOverTheService_ComesBackByteIdentical()
    {
        // The read path with no local content: the restore reads blobs
        // through the sink, which answers from whichever destination holds
        // them — the same routing the dedupe probe uses.
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration();
        var payload = new string('r', 120_000) + "…and the tail that proves the bytes";
        _harness.WriteSourceFile("docs/precious.txt", payload);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
        var snapshotId = Assert.ContainsSingle(listed.Snapshots).SnapshotId;

        var output = Path.Combine(_harness.WorkPath, "restored");
        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(new RunRestoreCommand(snapshotId, null, output, Source: (await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout)).SourceId), Timeout),
            out var restored);
        Assert.AreEqual("complete", restored.Outcome);
        Assert.AreEqual(0, restored.Failed);

        var recovered = Assert.ContainsSingle(
            Directory.GetFiles(output, "precious.txt", SearchOption.AllDirectories));
        Assert.AreEqual(payload, await File.ReadAllTextAsync(recovered, Timeout));
    }

    [TestMethod]
    public async Task DirectShipSet_ItsRestoreSource_IsNamedTheMetadataStoreRatherThanStaging()
    {
        // What the operator is told has to be true of the shape they chose.
        // A direct-ship set stages nothing, so reporting its source as
        // "staging" — which the console renders verbatim into "restoring …
        // from staging" — describes a copy that does not exist, and points
        // anyone diagnosing a restore at an empty archives root.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/kept.txt", "a file worth naming honestly");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        var opened = await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout);

        Assert.AreNotEqual("staging", opened.Location, "a set that never stages has no staging archive to restore from");
        Assert.Contains("metadata", opened.Location, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task DirectShipSet_NeverCaptured_IsRefusedByTheNameOfItsMetadataStore()
    {
        // The same honesty on the failure side: before the first run there
        // is nothing to restore from, and the thing that is missing is the
        // metadata store, not a staging archive nobody was ever going to
        // write.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration();

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(new OpenRestoreSourceCommand("docs"), Timeout), out var error);

        Assert.AreEqual(ServiceErrorReason.NotFound, error.Reason);
        Assert.DoesNotContain("staging", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task DirectShipSet_VerifyDestination_ReadsEachReplicaAgainstItsSealsCleanly()
    {
        // The deep sweep for a direct-ship pair: replica bytes re-read
        // against their seals, with the "source" length comparison answered
        // through the sink. Zero damage on an honest replica; verification
        // must not silently narrow just because staging holds nothing.
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/report.txt", new string('v', 50_000));

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(
                new VerifyDestinationCommand("docs", null, Full: true), Timeout),
            out var verified);
        Assert.AreEqual(0, verified.Damaged, string.Join(" | ", verified.Lines));
    }

    [TestMethod]
    public async Task DirectShipSet_ARetentionReport_TraversesTheSinkWithoutAStagingCopy()
    {
        // Retention's closure walk (mark, keeps) reads manifests out of
        // metadata blobs — which live at the destinations. The report must
        // traverse cleanly through the sink.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", new string('k', 30_000));

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: false), Timeout), out var report);
        Assert.IsFalse(
            report.Lines.Any(line => line.Contains("could not", StringComparison.OrdinalIgnoreCase)),
            string.Join(" | ", report.Lines));
    }

    [TestMethod]
    public async Task DirectShipSet_RetentionTrimsNothingFromTheDestinations()
    {
        // The staging trim deleted, from a staging archive, historic data
        // blobs every destination proved it held (ADR-0034 §6). A
        // direct-ship set's store is the sink, whose delete reaches the
        // destinations themselves, so retention must take nothing from them
        // for being held there, or an older snapshot loses its data at the
        // only places it is kept.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", new string('p', 40_000));

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);
        _harness.WriteSourceFile("docs/report.txt", new string('q', 40_000));
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        var before = Directory.GetFiles(Path.Combine(replica, "blobs", "data"), "*", SearchOption.AllDirectories).Length;

        // The destination's row as a proven sync leaves it, covering
        // everything published.
        var now = (ulong)DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds();
        runtime.DestinationSync.RecordSuccess(set.Id, "vault-a", 0, now, syncedSequence: 1_000_000);
        runtime.DestinationSync.RecordVerification(
            set.Id, "vault-a", objects: 4, population: 12, verifiedSequence: 1_000_000, sampleCursor: null, now);

        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);
        var applied = await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout);
        Assert.IsInstanceOfType<RetentionResult>(applied, out var report, (applied as ServiceError)?.Message);

        var after = Directory.GetFiles(Path.Combine(replica, "blobs", "data"), "*", SearchOption.AllDirectories).Length;
        Assert.AreEqual(before, after, string.Join(" | ", report.Lines));
        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand("docs", null, Full: true), Timeout),
            out var verified);
        Assert.AreEqual(0, verified.Damaged, string.Join(" | ", verified.Lines));
    }

    [TestMethod]
    public async Task DirectShipSet_NoReachableDestination_RefusesTheCaptureAsAStatedFailure()
    {
        // The stated consequence of holding no local copy (ADR-0046): with
        // every destination away there is nowhere to write, and the capture
        // says so instead of pretending.
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/report.txt", "nowhere to go");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();

        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("failed", outcome.Outcome);
        Assert.Contains("destination", outcome.Detail!, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task DirectShipSet_AFailingDestination_IsDroppedNamedAndHealed()
    {
        // ADR-0046 §3: a destination that fails during a run is dropped and
        // named — in the ledger and in the log (event 3758) — while the run
        // completes to the surviving sibling; the next catch-up heals it.
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/report.txt", "before the failure");

        await using var runtime = await StartAsync(withLogging: true);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        // Break vault-b: a file where its replica directory was, so every
        // write into it refuses while the destination itself still "exists".
        var replicaB = Assert.ContainsSingle(Directory.GetDirectories(VaultB));
        Directory.Delete(replicaB, recursive: true);
        await File.WriteAllTextAsync(replicaB, "not a directory", Timeout);

        _harness.WriteSourceFile("docs/second.txt", "written while vault-b is broken");
        var outcome = await Scheduler
            .Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(5), userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);

        // Vault-a carried the run; vault-b is named in the ledger and the log.
        var replicaA = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        Assert.HasCount(2, Directory.GetFiles(Path.Combine(replicaA, "snapshots"), "*", SearchOption.AllDirectories));
        var row = runtime.DestinationSync.Find(set.Id, "vault-b");
        Assert.IsNotNull(row);
        Assert.AreEqual(DestinationSyncState.Failed, row.State);
        Assert.IsNotNull(row.LastError);
        Assert.IsNotNull(row.BaselineCompletedAt, "a drop must not erase the baseline");

        // A destination refusing writes has failed; it has not lost the set's
        // data, and is not named as having lost it (ADR-0035 Amendment 5).
        Assert.IsFalse(
            runtime.Notices.Unacknowledged.Any(notice =>
                notice.Key.StartsWith("destination-shortfall:", StringComparison.Ordinal)),
            "a replica root a file squats on is a failure, not a loss");

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<LogRecordsResult>(
            await handler.ExecuteAsync(new ReadLogCommand(0, int.MaxValue), Timeout), out var log);
        Assert.IsTrue(
            log.Records.Any(record => record.EventId == 3758 && record.Message.Contains(
                "vault-b", StringComparison.Ordinal)),
            "the drop must be one log line (event 3758) naming the destination");

        // Heal: unblock, and the pass's catch-up carries the missed run out.
        File.Delete(replicaB);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(10), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        var healed = Assert.ContainsSingle(Directory.GetDirectories(VaultB));
        Assert.HasCount(2, Directory.GetFiles(Path.Combine(healed, "snapshots"), "*", SearchOption.AllDirectories));
        await AssertOpensAloneAsync(healed);
    }

    [TestMethod]
    public async Task DirectShipSet_TheLastDestinationFailing_FailsRecoverablyAndStillNamesTheDrop()
    {
        // When the LAST destination fails the run fails through ordinary
        // interruption safety — and the ledger still carries the drop, so
        // status can say why and the retry arms (ADR-0046 §3).
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "the only copy's content");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        Directory.Delete(replica, recursive: true);
        await File.WriteAllTextAsync(replica, "not a directory", Timeout);

        _harness.WriteSourceFile("docs/second.txt", "will not land anywhere");
        var outcome = await Scheduler
            .Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(5), userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("failed", outcome.Outcome);

        var row = runtime.DestinationSync.Find(set.Id, "vault-a");
        Assert.IsNotNull(row);
        Assert.IsTrue(
            row.State is DestinationSyncState.Failed or DestinationSyncState.Unavailable,
            $"the failed run must still name the drop in the ledger (state was {row.State})");
        Assert.IsTrue((row.LastAttemptAt) >= (ulong)DateTimeOffset.Now.AddMinutes(4).ToUnixTimeMilliseconds(),
            "the drop must be recorded by THIS run, not left at the previous success");

        // Unblocked, the next run completes clean.
        File.Delete(replica);
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(10), userInitiated: true)
                .WaitAsync(Timeout)).Outcome);
    }

    [TestMethod]
    public async Task DirectShipSet_ABehindDestination_IsSkippedUntilCaughtUp()
    {
        // The scope rule that keeps every replica independently restorable:
        // a destination that missed a run holds an incomplete history, and an
        // incremental would hand it a snapshot without its closure — because
        // the dedupe probe is satisfied by ANY holder, its blobs would never
        // ship. It is skipped and healed by catch-up instead (ADR-0046 §3).
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/report.txt", "era one");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        // Vault-b misses run 2 entirely.
        var away = VaultB + ".away";
        Directory.Move(VaultB, away);
        _harness.WriteSourceFile("docs/era-two.txt", "content vault-b never saw");
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(5), userInitiated: true)
                .WaitAsync(Timeout)).Outcome);

        // Vault-b returns — behind. Run 3 must NOT include it: no run-3
        // snapshot may appear there while run 2's closure is missing.
        Directory.Move(away, VaultB);
        _harness.WriteSourceFile("docs/era-three.txt", "content shipped while vault-b is behind");
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(10), userInitiated: true)
                .WaitAsync(Timeout)).Outcome);

        var replicaB = Assert.ContainsSingle(Directory.GetDirectories(VaultB));
        Assert.HasCount(
            1,
            Directory.GetFiles(Path.Combine(replicaB, "snapshots"), "*", SearchOption.AllDirectories));

        // Catch-up heals the gap, and only then is vault-b a run target again.
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(15), Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        Assert.HasCount(
            3,
            Directory.GetFiles(Path.Combine(replicaB, "snapshots"), "*", SearchOption.AllDirectories));
        await AssertOpensAloneAsync(replicaB);

        _harness.WriteSourceFile("docs/era-four.txt", "vault-b is current again");
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(20), userInitiated: true)
                .WaitAsync(Timeout)).Outcome);
        Assert.HasCount(
            4,
            Directory.GetFiles(Path.Combine(replicaB, "snapshots"), "*", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task DirectShipSet_ADestinationPluggedBackIn_AnswersReadsWithoutARestart()
    {
        // Reads outside a run resolve fresh from the configuration — a run's
        // scope must not outlive the run, or a destination plugged back in
        // stays invisible until a service restart (ADR-0046 §2).
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/history.txt", "the first era's bytes, worth restoring");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);
        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
        var firstSnapshot = Assert.ContainsSingle(listed.Snapshots).SnapshotId;

        // Run 2 happens while vault-a is away: the run's scope is vault-b.
        var awayA = VaultA + ".away";
        Directory.Move(VaultA, awayA);
        _harness.WriteSourceFile("docs/era-two.txt", "second era");
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(5), userInitiated: true)
                .WaitAsync(Timeout)).Outcome);

        // Vault-a comes back; vault-b goes away entirely. A restore of the
        // first snapshot must be answered by vault-a — the only holder left.
        Directory.Move(awayA, VaultA);
        Directory.Move(VaultB, VaultB + ".away");

        var output = Path.Combine(_harness.WorkPath, "restored");
        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(new RunRestoreCommand(firstSnapshot, null, output, Source: (await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout)).SourceId), Timeout),
            out var restored);
        Assert.AreEqual("complete", restored.Outcome);
        var recovered = Assert.ContainsSingle(
            Directory.GetFiles(output, "history.txt", SearchOption.AllDirectories));
        Assert.Contains(
            "the first era's bytes", await File.ReadAllTextAsync(recovered, Timeout), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectShipSet_AGainedDestination_KeepsTheFlagAndIsSeededThenIncluded()
    {
        // The whole gained-destination story over the command surface: the
        // edit that adds a destination must not erase the direct_ship flag or
        // the references' priorities (an upsert preserves what the command
        // does not carry), the new pair is owed its seed, catch-up delivers
        // it, and the next run ships there directly.
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration(vaultBToo: false, vaultAReferencePriority: 3);
        _harness.WriteSourceFile("docs/report.txt", "the seedable history");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('2', 32), "vault-b", "local-path", VaultB, null, null)),
            Timeout));
        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], ["vault-a", "vault-b"])),
            Timeout), out var edited);

        // The edit preserved what it did not carry.
        var saved = ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json"))
            .FindSet("docs");
        Assert.IsNotNull(saved);
        Assert.IsTrue(saved.DirectShip, "an upsert must never silently un-flag a direct-ship set");
        Assert.AreEqual(
            3,
            saved.Destinations.Single(reference => reference.Ref == "vault-a").Priority,
            "an upsert must never silently erase a reference's priority");

        // The gained pair is owed its seed, and the queued seed delivers it.
        // The upsert's answer is what says it was owed: the ledger's flag is
        // cleared by the very seed the upsert queued, which may already have
        // run by the time the ledger is read.
        Assert.Contains(
            line => line.StartsWith(
                "Destination 'vault-b' is newly referenced; seeding its full copy was queued", StringComparison.Ordinal),
            edited.Lines);
        await WaitForAsync(() => !runtime.Queue.IsActive(FanOut.JobIdFor(set.Id, "vault-b")), Timeout);
        var replicaB = Assert.ContainsSingle(Directory.GetDirectories(VaultB));
        await AssertOpensAloneAsync(replicaB);
        var seeded = runtime.DestinationSync.Find(set.Id, "vault-b");
        Assert.IsNotNull(seeded?.BaselineCompletedAt);
        Assert.IsFalse(seeded.NeedsFull, "the seed that established the baseline paid what the pair was owed");

        // And the next capture ships to vault-b directly.
        _harness.WriteSourceFile("docs/second.txt", "lands at both directly");
        var second = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, second, DateTimeOffset.Now.AddMinutes(5), userInitiated: true)
                .WaitAsync(Timeout)).Outcome);
        Assert.HasCount(
            2,
            Directory.GetFiles(Path.Combine(replicaB, "snapshots"), "*", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task UpsertBackupSet_FlippingDirectShipOn_MigratesOnTheNextOpenWithoutARestart()
    {
        // The flag reaches the contract (1.23): flipping it from the console
        // must take effect in THIS process. The archive handle cache used to
        // swallow the flip until a manual service restart — the silent trap
        // that made "edit config.json and bounce the service" the only
        // working ceremony.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        var configurationPath = Path.Combine(_harness.StateDirectory, "config.json");
        var staged = ClientConfiguration.Load(configurationPath);
        (staged with
        {
            BackupSets = [.. staged.BackupSets.Select(set => set with { DirectShip = false })],
        }).Save(configurationPath);
        _harness.WriteSourceFile("docs/history.txt", "the staged era");

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);
        Assert.IsTrue(
            File.Exists(Path.Combine(_harness.ArchivesRoot, set.Id, "repository-format")),
            "the unflagged set must have staged — the fixture proves the wrong mode otherwise");

        // A shape flip is not a material edit (roots and rules unchanged),
        // so the reply is the plain acknowledgement.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], ["vault-a"], DirectShip: true)),
            Timeout));

        // The flip queues the seed itself — a person who just flipped will
        // press "Back up now" before any scheduler pass, and a capture
        // refuses until a destination holds the history. Seeding done, the
        // very next run — same process — ships directly.
        await WaitForAsync(
            () => runtime.DestinationSync.Find(set.Id, "vault-a")?.BaselineCompletedAt is not null, Timeout);

        _harness.WriteSourceFile("docs/second.txt", "the direct era");
        var flipped = runtime.Configuration.BackupSets.Single();
        var second = await Scheduler.Enqueue(runtime, flipped, DateTimeOffset.Now.AddMinutes(5), userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", second.Outcome, second.Detail);

        Assert.IsTrue(
            File.Exists(Path.Combine(MetadataRoot, "repository-format")),
            "the metadata store was not created — the flip did not take effect in-process");
        Assert.IsTrue(
            runtime.Notices.Unacknowledged.Any(notice => notice.Key == $"staging-retirable:{set.Id}"),
            "migration must leave the standing retirement notice");
        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        Assert.IsTrue(
            Directory.GetFiles(Path.Combine(replica, "snapshots"), "*", SearchOption.AllDirectories).Length >= 1,
            "the flipped set's run did not ship to the destination");
    }

    [TestMethod]
    public async Task UpsertBackupSet_ANewSetWithALocalPathDestination_IsBornDirectShip()
    {
        // The default flips (ADR-0046's own "done"): a new set whose
        // destinations include a local path ships straight to them —
        // staging is the explicit opt-out, no local copy of the data by
        // default. Null from the client means "the default", and existing
        // sets never change shape without an explicit value.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "born shipping");
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('b', 32), "media", _harness.SourceRoot, null, [], [], ["vault-a"])),
            Timeout));

        var saved = ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json"))
            .FindSet("media");
        Assert.IsNotNull(saved);
        Assert.IsTrue(saved.DirectShip, "a new local-path set must be born direct-ship");
    }

    [TestMethod]
    public async Task UpsertBackupSet_ANewPeerOnlySet_IsBornDirectShip()
    {
        // No set stages (ADR-0233 §1). A set whose only destination is a
        // peer used to default to staging (ADR-0058 §9); it is now born
        // shipping straight to the peer, as every new set is.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "peer-bound");
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('8', 32), "friend", "peer", null,
                "mgr7e7euwdpfkggmp4astkz5ia", "friend.example:9443")),
            Timeout));

        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('c', 32), "outbound", _harness.SourceRoot, null, [], [], ["friend"])),
            Timeout));

        var saved = ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json"))
            .FindSet("outbound");
        Assert.IsNotNull(saved);
        Assert.IsTrue(saved.DirectShip, "a new peer-only set ships straight to the peer");
    }

    [TestMethod]
    public async Task UpsertBackupSet_ANewSetNamingOnlyStores_IsBornDirectShip()
    {
        // A store a set has alone is written through as the run goes
        // (ADR-0196), and a put lands whole or not at all, so what a peer-only
        // set's staging archive buys does not arise for it. A new one that
        // names no shape ships straight to its stores.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await DeclareStoresAsync(handler);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('d', 32), "cloud-only", _harness.SourceRoot, null, [], [], ["bucket", "container"])),
            Timeout));

        var saved = ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json"))
            .FindSet("cloud-only");
        Assert.IsNotNull(saved);
        Assert.IsTrue(saved.DirectShip, "a new set naming only stores is born direct-ship");
    }

    [TestMethod]
    public async Task UpsertBackupSet_ANewSetNamingAStoreAndAPeer_IsBornDirectShip()
    {
        // Beside a peer a store is sent each backup's data from a copy kept
        // here in a bounded room (ADR-0196 Amendment 8), and the run ships to
        // the peer: no staging archive for it either (ADR-0233 §1).
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        await DeclareStoresAsync(handler);
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('6', 32), "friend", "peer", null,
                "mgr7e7euwdpfkggmp4astkz5ia", "friend.example:9443")),
            Timeout));

        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('e', 32), "outbound", _harness.SourceRoot, null, [], [], ["bucket", "friend"])),
            Timeout));

        var saved = ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json"))
            .FindSet("outbound");
        Assert.IsNotNull(saved);
        Assert.IsTrue(saved.DirectShip, "a new set naming a store and a peer ships straight to them");
    }

    [TestMethod]
    public async Task UpsertBackupSet_ANewSetAskingToStage_IsRefusedAndNotSaved()
    {
        // No set stages (ADR-0233 §1): a save that names the staged shape
        // for a new set is refused, and says that no set stages.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<ServiceError>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('f', 32), "staged", _harness.SourceRoot, null, [], [], ["vault-a"], DirectShip: false)),
            Timeout), out var refused);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, refused.Reason);
        Assert.Contains("No set stages", refused.Message, StringComparison.Ordinal);
        Assert.Contains("ADR-0233", refused.Message, StringComparison.Ordinal);
        Assert.IsNull(
            ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json")).FindSet("staged"),
            "a refused save leaves no set behind");
    }

    [TestMethod]
    public async Task UpsertBackupSet_ADirectShipSetAskedToStage_IsRefusedAndKeepsItsShape()
    {
        // A set that ships straight to its destinations is not turned back
        // into a staging set (ADR-0233 §1).
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();
        Assert.IsTrue(set.DirectShip, "the fixture ships straight to its destination");

        Assert.IsInstanceOfType<ServiceError>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], ["vault-a"], DirectShip: false)),
            Timeout), out var refused);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, refused.Reason);
        Assert.Contains("No set stages", refused.Message, StringComparison.Ordinal);
        Assert.IsTrue(
            ClientConfiguration.Load(Path.Combine(_harness.StateDirectory, "config.json")).BackupSets.Single().DirectShip,
            "the set keeps shipping straight to its destination");
    }

    [TestMethod]
    public async Task UpsertBackupSet_AStagingSetSavedAsItStands_IsAccepted()
    {
        // A set made before ADR-0233 may still stage until it is converted
        // (ADR-0233 §2). A save that keeps its shape asks for no new staging
        // set, so it is not refused for it.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        var configurationPath = Path.Combine(_harness.StateDirectory, "config.json");
        var staged = ClientConfiguration.Load(configurationPath);
        (staged with
        {
            BackupSets = [.. staged.BackupSets.Select(set => set with { DirectShip = false })],
        }).Save(configurationPath);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, "every 2h", [], [], ["vault-a"], DirectShip: false)),
            Timeout));
        var saved = ClientConfiguration.Load(configurationPath).BackupSets.Single();
        Assert.AreEqual("every 2h", saved.Schedule);
        Assert.IsFalse(saved.DirectShip);
    }

    /// <summary>Declares a bucket and a container.</summary>
    private async Task DeclareStoresAsync(ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('7', 32), "bucket", "s3", null, null, "https://objects.example.net",
                Bucket: "family-backups")),
            Timeout));
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('8', 32), "container", "azure-blob", null, null, null,
                Prefix: "site-a", Account: "fbptestaccount", Container: "family-backups")),
            Timeout));
    }

    [TestMethod]
    public async Task UpsertBackupSet_DirectShipToAStoreAlone_IsAccepted()
    {
        // A bucket or a container is written through during a run when it is
        // all the set has (ADR-0196), so a set naming only one ships directly.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('7', 32), "bucket", "s3", null, null, "https://objects.example.net",
                Bucket: "family-backups")),
            Timeout));
        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                new string('8', 32), "container", "azure-blob", null, null, null,
                Prefix: "site-a", Account: "fbptestaccount", Container: "family-backups")),
            Timeout));

        var set = runtime.Configuration.BackupSets.Single();
        foreach (var store in new[] { "bucket", "container" })
        {
            Assert.IsInstanceOfType<ConfigurationChangeResult>(await handler.ExecuteAsync(
                new UpsertBackupSetCommand(new BackupSetDescriptor(
                    set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], [store], DirectShip: true)),
                Timeout), store);
            var saved = runtime.Configuration.BackupSets.Single();
            Assert.IsTrue(saved.DirectShip, store);
            Assert.AreEqual(store, Assert.ContainsSingle(saved.Destinations).Ref);
        }
    }

    [TestMethod]
    public async Task UpsertBackupSet_DirectShipWithNoServableDestination_IsRefusedByName()
    {
        // A direct-ship set with nowhere to ship saves cleanly and then
        // refuses every capture, which is a failure discovered at the worst
        // possible moment. The configuration boundary is where that dies —
        // and the rule is about what the sink can write to, not about one
        // kind: a reserved kind (FR-DEST-005) is served by nothing.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(new string('9', 32), "reserved", "dropbox", null, null, null)),
            Timeout));

        var set = runtime.Configuration.BackupSets.Single();
        Assert.IsInstanceOfType<ServiceError>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], ["reserved"], DirectShip: true)),
            Timeout), out var refused);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, refused.Reason);
        Assert.Contains("nowhere to ship", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task UpsertBackupSet_FlippingTheShapeMidRun_IsRefusedUntilTheRunSettles()
    {
        // Changing the storage shape swaps the set's archive out from under
        // it; a live run must finish or be cancelled first — the delete-set
        // rule, applied to the one edit that re-homes the repository.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        var configurationPath = Path.Combine(_harness.StateDirectory, "config.json");
        var staged = ClientConfiguration.Load(configurationPath);
        (staged with
        {
            BackupSets = [.. staged.BackupSets.Select(set => set with { DirectShip = false })],
        }).Save(configurationPath);
        for (var i = 0; i < 24; i++)
        {
            _harness.WriteSourceFile($"docs/bulk-{i:d2}.bin", RandomText(seed: i, length: 1_000_000));
        }

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();

        Assert.IsInstanceOfType<JobAcceptedResult>(
            await handler.ExecuteAsync(new RunBackupCommand(null, Full: false), Timeout), out var accepted);
        await WaitForAsync(() => runtime.Queue.IsActive(accepted.JobId), Timeout);

        Assert.IsInstanceOfType<ServiceError>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], ["vault-a"], DirectShip: true)),
            Timeout), out var refused);
        Assert.AreEqual(ServiceErrorReason.Refused, refused.Reason);
        Assert.Contains("run", refused.Message, StringComparison.OrdinalIgnoreCase);

        Assert.IsInstanceOfType<AcknowledgedResult>(
            await handler.ExecuteAsync(new CancelJobCommand(accepted.JobId), Timeout));
        await WaitForAsync(() => !runtime.Queue.IsActive(accepted.JobId), Timeout);
    }

    private static string RandomText(int seed, int length)
    {
        var random = new Random(seed);
        var buffer = new char[length];
        for (var i = 0; i < length; i++)
        {
            buffer[i] = (char)('a' + random.Next(26));
        }

        return new string(buffer);
    }

    [TestMethod]
    public async Task DirectShipSink_AShortPrefix_StillAnswersMetadataBesideTheBlobUnion()
    {
        // The router must not let a prefix that merely SHARES letters with
        // "blobs/" bypass the metadata store: a listing for "b" is a listing
        // of everything under "b", wherever it lives.
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "router fodder");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        var archive = await runtime.ArchiveForAsync(set, Timeout);
        var marker = Storage.Abstractions.ObjectKey.Parse("banner/router-proof");
        _ = await archive.Store.PutAsync(
            marker,
            _ => ValueTask.FromResult<Stream>(new MemoryStream("metadata beside the blobs"u8.ToArray())),
            Storage.Abstractions.PutConditions.None,
            Timeout);

        var keys = new List<string>();
        await foreach (var entry in archive.Store.ListAsync(
            Storage.Abstractions.ObjectPrefix.Parse("b"), Storage.Abstractions.ListOptions.Default, Timeout))
        {
            keys.Add(entry.Key.Value);
        }

        Assert.IsTrue(keys.Any(key => key.StartsWith("blobs/", StringComparison.Ordinal)),
            "the blob union answers under its prefix");
        Assert.Contains("banner/router-proof", keys,
            "a metadata key under the same first letter must not vanish from the listing");

        // The metadata store is the planning copy — it answers even with the
        // destination away, which is exactly when routing "b" to the blob
        // union alone would lose it.
        Directory.Move(VaultA, VaultA + ".away");
        var withoutDestination = new List<string>();
        await foreach (var entry in archive.Store.ListAsync(
            Storage.Abstractions.ObjectPrefix.Parse("b"), Storage.Abstractions.ListOptions.Default, Timeout))
        {
            withoutDestination.Add(entry.Key.Value);
        }

        Assert.Contains("banner/router-proof", withoutDestination,
            "the planning copy must answer a short prefix with every destination away");
    }

    /// <summary>Proves a replica is a whole repository: it unlocks alone.</summary>
    [TestMethod]
    public async Task DirectShipSet_AnUnpairedPeerBesideALocalPath_NamesThePairingAndLetsTheSiblingRun()
    {
        // The peer here is declared and not paired, which since the write
        // adapter ([ADR-0058](../../docs/adr/0058-peer-write-adapter.md)) is
        // an ordinary unreachable destination rather than a shape this build
        // does not serve. It must be a ledger row naming the reason
        // (FR-DEST-005's rule — never a silent skip) and it must not stop the
        // local-path sibling carrying the run.
        Directory.CreateDirectory(VaultA);
        WritePeerConfiguration(vaultAToo: true);
        _harness.WriteSourceFile("docs/report.txt", "served by the local sibling");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);

        var peer = runtime.DestinationSync.Find(set.Id, "offsite-peer");
        Assert.IsNotNull(peer, "the failure must be a ledger row, not silence");
        Assert.AreNotEqual(
            DestinationSyncState.NotSupported, peer.State,
            "a peer this build can ship to is never an incapacity of the build");
        Assert.Contains("pairing", peer.LastError!, StringComparison.Ordinal);

        Assert.AreEqual(
            DestinationSyncState.InSync, runtime.DestinationSync.Find(set.Id, "vault-a")!.State);
        await AssertOpensAloneAsync(Assert.ContainsSingle(Directory.GetDirectories(VaultA)));
    }

    [TestMethod]
    public async Task DirectShipSet_OnlyAnUnpairedPeer_RefusesTheCaptureAsAStatedFailure()
    {
        // With the one destination unreachable there is nowhere to write; the
        // refusal is stated, and the peer's row still says why. A peer that IS
        // reachable is `Hosts.Tests/DirectShipPeerTests`' subject — this holds
        // the other half, that an unreachable one refuses rather than letting
        // a capture believe it shipped.
        WritePeerConfiguration(vaultAToo: false);
        _harness.WriteSourceFile("docs/report.txt", "nowhere serviceable");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();

        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("failed", outcome.Outcome);
        Assert.Contains("destination", outcome.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "pairing", runtime.DestinationSync.Find(set.Id, "offsite-peer")!.LastError!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DirectShipSet_ADedupeCandidateLostFromTheDestination_IsReShippedNotAssumedPresent()
    {
        // The stale-catalogue negative, at the layer the architecture
        // defends it: the catalogue is a cache whose row can outlive the
        // store's object, so the reuse gate probes blob presence before
        // referencing (DedupTrustGate) — and on a direct-ship set that probe
        // reads THROUGH the sink to the destination, the only place the
        // bytes live. A new file whose content matches a blob no destination
        // holds any more must be written again, never referenced into a
        // dangling manifest. (The unchanged-file short-circuit deliberately
        // stays catalogue-trusting — NFR-PERF-003's "the content is never
        // opened" — with verification and catch-up owning loss discovery.)
        Directory.CreateDirectory(VaultA);
        WriteDirectShipConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", new string('r', 50_000) + "bytes that will go missing");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        var data = Path.Combine(replica, "blobs", "data");
        var shipped = Directory.GetFiles(data, "*", SearchOption.AllDirectories);
        Assert.IsTrue(shipped.Length > 0);
        foreach (var blob in shipped)
        {
            File.Delete(blob);
        }

        // A SECOND file with the same content: its segments dedupe against
        // the first capture's catalogue rows, whose blobs are now gone.
        _harness.WriteSourceFile("docs/copy.txt", new string('r', 50_000) + "bytes that will go missing");
        var outcome = await Scheduler
            .Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(5), userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.IsTrue(
            Directory.GetFiles(data, "*", SearchOption.AllDirectories).Length > 0,
            "content whose catalogue row points at a blob no destination holds must be re-shipped");
    }

    [TestMethod]
    public async Task TwoDirectShipSets_ShareAWidthTwoPoolWithoutCrossTalk()
    {
        // Two direct-ship sets, two destinations, a pool wide enough to run
        // them together (FR-SVC-012): each set's run scope, metadata store
        // and replica stay its own — the sink state is per set, not per
        // service.
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        _harness.WriteSourceFile("docs/one.txt", "the first set's bytes");
        _harness.WriteSourceFile("pics/two.bin", new string('p', 120_000));
        WriteTwoSetConfiguration();

        await _harness.SetupAsync();
        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume — the vaults are
                // told apart by name, the compliant install's shape.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
                MaxConcurrentBackupsOverride = 2,
            },
            Timeout);

        var docs = runtime.Configuration.BackupSets.Single(set => set.Name == "docs");
        var pics = runtime.Configuration.BackupSets.Single(set => set.Name == "pics");
        var first = Scheduler.Enqueue(runtime, docs, DateTimeOffset.Now, userInitiated: true);
        var second = Scheduler.Enqueue(runtime, pics, DateTimeOffset.Now, userInitiated: true);

        var outcomes = await Task.WhenAll(first, second).WaitAsync(Timeout);
        Assert.IsTrue(outcomes.All(outcome => outcome.Outcome == "ran"),
            string.Join(" | ", outcomes.Select(outcome => $"{outcome.SetName}: {outcome.Outcome} {outcome.Detail}")));

        // One replica per vault, each a whole repository of ITS set.
        await AssertOpensAloneAsync(Assert.ContainsSingle(Directory.GetDirectories(VaultA)));
        await AssertOpensAloneAsync(Assert.ContainsSingle(Directory.GetDirectories(VaultB)));
        Assert.IsTrue(File.Exists(Path.Combine(
            _harness.StateDirectory, "sets", docs.Id, "repository-format")));
        Assert.IsTrue(File.Exists(Path.Combine(
            _harness.StateDirectory, "sets", pics.Id, "repository-format")));
    }

    /// <summary>A declared peer destination — with or without a local-path sibling.</summary>
    private void WritePeerConfiguration(bool vaultAToo)
    {
        List<DestinationConfiguration> destinations =
        [
            new()
            {
                Id = new string('9', 32), Name = "offsite-peer", Kind = DestinationKind.Peer,
                Fingerprint = new string('f', 52), Endpoint = "203.0.113.9:7423",
            },
        ];
        List<SetDestinationReference> references = [new() { Ref = "offsite-peer" }];
        if (vaultAToo)
        {
            destinations.Insert(0, new()
            {
                Id = new string('1', 32), Name = "vault-a", Kind = DestinationKind.LocalPath, Path = VaultA,
            });
            references.Insert(0, new() { Ref = "vault-a" });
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
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    /// <summary>Two direct-ship sets on disjoint roots and disjoint vaults.</summary>
    private void WriteTwoSetConfiguration() => new ClientConfiguration
    {
        SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
        Destinations =
        [
            new()
            {
                Id = new string('1', 32), Name = "vault-a", Kind = DestinationKind.LocalPath, Path = VaultA,
            },
            new()
            {
                Id = new string('2', 32), Name = "vault-b", Kind = DestinationKind.LocalPath, Path = VaultB,
            },
        ],
        BackupSets =
        [
            new BackupSetConfiguration
            {
                Id = _harness.DocsSetId,
                Name = "docs",
                Roots = [new BackupRootConfiguration { Path = Path.Combine(_harness.SourceRoot, "docs") }],
                Schedule = "every 1h",
                Destinations = [new SetDestinationReference { Ref = "vault-a" }],
                DirectShip = true,
            },
            new BackupSetConfiguration
            {
                Id = new string('b', 32),
                Name = "pics",
                Roots = [new BackupRootConfiguration { Path = Path.Combine(_harness.SourceRoot, "pics") }],
                Schedule = "every 1h",
                Destinations = [new SetDestinationReference { Ref = "vault-b" }],
                DirectShip = true,
            },
        ],
    }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

    private async Task AssertOpensAloneAsync(string replica)
    {
        using var passphrase = Passphrase.Create(
            Environment.GetEnvironmentVariable(_harness.PassphraseVariable)!);
        var (opened, authority) = await Repository.RepositoryLifecycle.OpenForReadAsync(
            new Storage.Local.LocalFileSystemObjectStore(replica), passphrase, Timeout);
        using (opened)
        using (authority)
        {
            Assert.IsNotNull(opened.Descriptor);
        }
    }

    /// <summary>Two local destinations and one direct-ship set over them.</summary>
    [TestMethod]
    public async Task ASinkDeleteOneDestinationRefuses_AfterAnotherDeleted_IsNotDone_AndTheNextDeleteFinishesIt()
    {
        // The sink deletes at each destination it can reach, priority first,
        // and at the metadata store last. vault-a is first, so it has
        // deleted by the time vault-b refuses. Whatever a destination
        // refuses has to read as not done, and the object has to stay
        // listed, so the next pass condemns it again: a metadata object by
        // the planning copy, a blob by the union of what the destinations
        // hold (prior-art review T-12).
        Directory.CreateDirectory(VaultA);
        Directory.CreateDirectory(VaultB);
        WriteDirectShipConfiguration();
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");

        var refusing = false;
        await using var runtime = await StartAsync(decorate: (name, store) =>
        {
            var faulting = new DeleteFaultingObjectStore(store);
            if (refusing && string.Equals(name, "vault-b", StringComparison.Ordinal))
            {
                faulting.ArmThrow();
            }

            return faulting;
        });
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual(
            "ran",
            (await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout)).Outcome);

        var sink = (await runtime.ArchiveForAsync(set, Timeout)).Store;
        var replicaA = new LocalFileSystemObjectStore(Assert.ContainsSingle(Directory.GetDirectories(VaultA)));
        var replicaB = new LocalFileSystemObjectStore(Assert.ContainsSingle(Directory.GetDirectories(VaultB)));
        var metadata = new LocalFileSystemObjectStore(MetadataRoot);

        var snapshot = (await KeysAsync(sink, "snapshots/")).First();
        var blob = (await KeysAsync(sink, "blobs/")).First();
        foreach (var key in new[] { snapshot, blob })
        {
            Assert.IsTrue(await HoldsAsync(replicaA, key) && await HoldsAsync(replicaB, key), key.Value);
        }

        Assert.IsTrue(await HoldsAsync(metadata, snapshot), "the planning copy holds the snapshot");

        refusing = true;
        foreach (var key in new[] { snapshot, blob })
        {
            await Assert.ThrowsExactlyAsync<IOException>(
                async () => await sink.DeleteAsync(key, DeleteConditions.None, Timeout));

            Assert.IsFalse(await HoldsAsync(replicaA, key), $"vault-a, first, deleted {key}");
            Assert.IsTrue(await HoldsAsync(replicaB, key), $"vault-b refused {key}, and keeps it");
            Assert.Contains(
                key.Value, (await KeysAsync(sink, key.Value[..key.Value.IndexOf('/', StringComparison.Ordinal)] + "/"))
                    .Select(listed => listed.Value).ToList(),
                $"{key} must stay listed, or no later pass condemns it again");
        }

        Assert.IsTrue(await HoldsAsync(metadata, snapshot), "the planning copy goes last, so a refusal leaves it");

        refusing = false;
        foreach (var key in new[] { snapshot, blob })
        {
            Assert.AreEqual(DeleteOutcome.Deleted, (await sink.DeleteAsync(key, DeleteConditions.None, Timeout)).Outcome);
            Assert.IsFalse(await HoldsAsync(replicaA, key) || await HoldsAsync(replicaB, key), key.Value);
        }

        Assert.IsFalse(await HoldsAsync(metadata, snapshot));
    }

    private async Task<List<ObjectKey>> KeysAsync(IObjectStore store, string prefix)
    {
        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, Timeout))
        {
            keys.Add(entry.Key);
        }

        return keys;
    }

    private async Task<bool> HoldsAsync(LocalFileSystemObjectStore store, ObjectKey key) =>
        (await store.GetMetadataAsync(key, Timeout)).Found;

    private void WriteDirectShipConfiguration(bool vaultBToo = true, int? vaultAReferencePriority = null)
    {
        List<DestinationConfiguration> destinations =
        [
            new()
            {
                Id = new string('1', 32), Name = "vault-a", Kind = DestinationKind.LocalPath,
                Path = VaultA, Priority = 5,
            },
        ];
        List<SetDestinationReference> references = [new() { Ref = "vault-a", Priority = vaultAReferencePriority }];
        if (vaultBToo)
        {
            destinations.Add(new()
            {
                Id = new string('2', 32), Name = "vault-b", Kind = DestinationKind.LocalPath, Path = VaultB,
            });
            references.Add(new() { Ref = "vault-b" });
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
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    private async Task<ServiceRuntime> StartAsync(
        bool withLogging = false, Func<string, IObjectStore, IObjectStore>? decorate = null)
    {
        if (withLogging && _logging is null)
        {
            _logging = LoggingComposition.Create(new LoggingOptions
            {
                Default = LogLevel.Debug,
                RingCapacity = 256,
            });
        }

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
                Logging = withLogging ? _logging : null,
                ReplicaStoreDecorator = decorate,
            },
            Timeout);
    }

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(25, cancellationToken);
        }
    }
}
