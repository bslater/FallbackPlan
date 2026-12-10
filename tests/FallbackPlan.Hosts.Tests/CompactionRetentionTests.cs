using System.Security.Cryptography;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using CompactionStep = FallbackPlan.Repository.CompactionStep;
using ICompactionObserver = FallbackPlan.Repository.ICompactionObserver;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Compaction as a phase of <c>retention --apply</c>
/// ([ADR-0067](../../docs/adr/0067-the-keyless-compactor.md); ADR-0025's
/// twelve criteria, run against the product rather than a fixture): the pass
/// rewrites what the collector's plan chose, the space comes back once the
/// next pass condemns the drained blobs and their grace runs, and the set is
/// a whole restorable repository throughout. Establishes FR-GC-011 and
/// FR-MAN-019, and the service's half of FR-MAN-015: a blob whose relocation
/// would not stand is left whole. In a set upgraded to format 12 a record is
/// carried only into a blob of its own container's stamp
/// ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md) §4).
/// </summary>
/// <remarks>
/// The direct-ship case is the one worth having. Its candidates are read
/// back through the ship sink from the destinations that hold them and the
/// blobs it produces are written out through the same sink, so a source
/// machine keeping no archive of its own still compacts — which is the shape
/// every new local-path set has.
/// </remarks>
[TestClass]
public sealed class CompactionRetentionTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(5));

    private CancellationToken Timeout => _timeout.Token;

    private string VaultA => Path.Combine(_harness.WorkPath, "vault-a");

    /// <summary>
    /// Six mebibytes that do not compress, so a blob holding one dead copy
    /// of it is past the policy's four-mebibyte floor. Repeated bytes would
    /// leave a backlog of about a kilobyte and prove nothing.
    /// </summary>
    private string WriteIncompressible(string relativePath, int seed)
    {
        var bytes = new byte[6 * 1024 * 1024];
        new Random(seed).NextBytes(bytes);
        var full = Path.Combine(
            _harness.SourceRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
        return full;
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ADirectShipSet_CompactsThroughTheSink_AndTheSpaceComesBackAfterTheGrace()
    {
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);

        // One file that never changes and one that changes every run: the
        // steady file's records keep an early blob alive while the churning
        // file's die in it, which is the whole shape of a compaction
        // candidate.
        WriteIncompressible("docs/steady.bin", seed: 1);
        WriteIncompressible("docs/churn.bin", seed: 2);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 3);
        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 4);
        await BackUpAsync(runtime);

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));

        // Enough passes for the whole rhythm to play out: the ordinary
        // collection first, then the pass that compacts, then the pass that
        // condemns what it drained, then the grace and the sweep. The
        // replica's blob files are watched across the compacting pass
        // itself, because what this case is named for is the rewrite going
        // out through the sink rather than into a local archive the set does
        // not have.
        var lines = new List<string>();
        List<string>? beforeCompaction = null;
        List<string>? afterCompaction = null;

        for (var pass = 0; pass < 6; pass++)
        {
            var before = BlobObjects(replica);
            var passLines = await RetainAsync(handler, grant);
            lines.AddRange(passLines);

            if (beforeCompaction is null
                && passLines.Any(line => line.Contains("compacted:", StringComparison.Ordinal)))
            {
                beforeCompaction = before;
                afterCompaction = BlobObjects(replica);
            }

            WriteIncompressible("docs/churn.bin", seed: 10 + pass);
            await BackUpAsync(runtime);
        }

        var report = string.Join(Environment.NewLine, lines);
        Assert.IsNotNull(afterCompaction, $"no pass compacted anything:{Environment.NewLine}{report}");

        // The rewrite landed at the destination, put there by the same sink
        // its candidates were read back through — no archive was involved on
        // this machine at any point.
        Assert.IsNotEmpty(
            afterCompaction.Except(beforeCompaction!, StringComparer.Ordinal).ToList(),
            "the compacted blob never reached the destination");

        // And it was compacted ONCE. A blob whose records the index has moved
        // is condemned by the next pass and swept after its grace; a pass
        // that could not see the move would find the same live minority in
        // the same blob for ever and rewrite it again on every run, which is
        // the shape this assertion is really watching for.
        Assert.HasCount(
            1,
            lines.Where(line => line.Contains("compacted:", StringComparison.Ordinal)).ToList(),
            $"the same backlog was rewritten more than once:{Environment.NewLine}{report}");

        Assert.EndsWith(
            "0 blob(s), reclaiming 0 byte(s)",
            lines.Last(line => line.Contains("compaction would rewrite", StringComparison.Ordinal)),
            StringComparison.Ordinal);

        await AssertRestoresAsync(handler, "steady.bin", seed: 1);
    }

    /// <summary>
    /// A compaction beside a backup of the same set (ADR-0025 exit criterion
    /// 11, against the product): a person's apply parks the set's scheduled
    /// backup mid-capture and compacts while it waits. The two are one writer,
    /// drawing on one sequence, publishing into one index. The pass compacts,
    /// the backup resumes and commits, and every later pass, the sweep of
    /// what the rewrite drained among them, leaves the newest snapshot
    /// restoring whole.
    /// </summary>
    [TestMethod]
    public async Task ACompactionBesideTheSetsParkedBackup_LeavesBothWhole()
    {
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);
        WriteIncompressible("docs/steady.bin", seed: 1);
        WriteIncompressible("docs/churn.bin", seed: 2);

        // One writer worker, so the apply runs only once the backup parks.
        await using var runtime = await StartAsync(maxConcurrentBackups: 1);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 3);
        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 4);
        await BackUpAsync(runtime);
        Assert.Contains(
            line => line.Contains("compaction would rewrite: 1 blob(s)", StringComparison.Ordinal),
            await DryRunAsync(handler),
            "the premise: the next apply compacts");

        // Enough files that the capture is still scanning when the apply
        // arrives: the pause gate is checked between scan events.
        for (var i = 0; i < 1500; i++)
        {
            _harness.WriteSourceFile($"many/file-{i:d5}.txt", $"contents of file {i}");
        }

        WriteIncompressible("docs/churn.bin", seed: 20);
        var set = runtime.Configuration.BackupSets.Single();
        var backup = Scheduler.Enqueue(runtime, set, DateTimeOffset.Now.AddMinutes(5 * ++_runs), userInitiated: false);
        while (!runtime.Jobs.Jobs.Any(job =>
            job.BackupSetId == set.Id && job.State is JobState.Scanning or JobState.Publishing))
        {
            Assert.IsFalse(backup.IsCompleted, "the backup finished before the apply could arrive beside it");
            await Task.Delay(10, Timeout);
        }

        var beside = await RetainAsync(handler, grant);
        var report = string.Join(Environment.NewLine, beside);
        Assert.Contains(line => line.Contains("compacted:", StringComparison.Ordinal), beside, report);
        Assert.Contains(line => line.Contains("held beside a backup:", StringComparison.Ordinal), beside, report);

        var outcome = await backup.WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);

        // The rhythm after a rewrite: a pass condemns what it drained, the
        // grace runs, and a later pass sweeps it.
        for (var pass = 0; pass < 3; pass++)
        {
            await RetainAsync(handler, grant);
            _harness.WriteSourceFile("docs/note.txt", $"pass {pass}");
            await BackUpAsync(runtime);
        }

        await AssertRestoresAsync(handler, "steady.bin", seed: 1);
        await AssertRestoresAsync(handler, "churn.bin", seed: 20);
    }

    /// <summary>
    /// A set upgraded from format 11 to 12 holds data blobs stamped 9, sealed
    /// before the upgrade, and 12, sealed after it, and a record's associated
    /// data names its container's stamp, so it opens only in a blob of that
    /// stamp (ADR-0235 §4, ADR-0223 §5). One pass compacts a candidate of each
    /// stamp into a blob of each, and every file, the one the set kept from
    /// format 11 and the one it wrote at 12, restores byte for byte after.
    /// </summary>
    [TestMethod]
    public async Task ASetUpgradedToFormatTwelve_CompactsEachStampIntoABlobOfItsOwn_AndEveryFileRestores()
    {
        ServiceRuntime.ArchiveFormatVersion = FormatVersions.AccountNames;
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);
        WriteIncompressible("docs/steady.bin", seed: 1);
        WriteIncompressible("docs/churn.bin", seed: 2);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        // At 11: a stamp-9 blob that keeps the steady file alive once the
        // churning file's copy in it dies.
        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 3);
        await BackUpAsync(runtime);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(new UpgradeSetFormatCommand("docs"), Timeout), out _);

        // At 12: a stamp-12 blob of the same shape, a file that stays and a
        // copy of the churning one that dies.
        WriteIncompressible("docs/later.bin", seed: 5);
        WriteIncompressible("docs/churn.bin", seed: 4);
        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 6);
        await BackUpAsync(runtime);

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        var stamps = DataBlobStamps(replica, BlobObjects(replica));
        Assert.Contains(FormatVersions.UnstatedRecordLengths, stamps, "the set sealed nothing at 11");
        Assert.Contains(FormatVersions.BlobSealingAgreements, stamps, "the backups after the upgrade sealed nothing at 12");

        var lines = new List<string>();
        List<ushort>? compactedInto = null;
        var lastChurn = 6;
        for (var pass = 0; pass < 6; pass++)
        {
            var before = BlobObjects(replica);
            var passLines = await RetainAsync(handler, grant);
            lines.AddRange(passLines);
            if (compactedInto is null && passLines.Any(line => line.Contains("compacted:", StringComparison.Ordinal)))
            {
                compactedInto = DataBlobStamps(replica, BlobObjects(replica).Except(before, StringComparer.Ordinal));
            }

            lastChurn = 10 + pass;
            WriteIncompressible("docs/churn.bin", seed: lastChurn);
            await BackUpAsync(runtime);
        }

        var report = string.Join(Environment.NewLine, lines);
        var compacted = Assert.ContainsSingle(
            lines.Where(line => line.Contains("compacted:", StringComparison.Ordinal)).ToList(), report);
        Assert.Contains("out of 2 blob(s) into 2", compacted, StringComparison.Ordinal, report);

        // One blob of each stamp, each holding only records of its own: a
        // record carried into a blob of the other stamp would never open, and
        // the restores below would say so.
        Assert.IsNotNull(compactedInto);
        CollectionAssert.AreEquivalent(
            new[] { FormatVersions.UnstatedRecordLengths, FormatVersions.BlobSealingAgreements },
            compactedInto,
            report);

        await AssertRestoresAsync(handler, "steady.bin", seed: 1);
        await AssertRestoresAsync(handler, "later.bin", seed: 5);
        await AssertRestoresAsync(handler, "churn.bin", seed: lastChurn);
    }

    /// <summary>
    /// The mandatory dry run (FR-GC-005) says what it would rewrite and
    /// rewrites nothing — through the service, where the <c>apply</c> guard
    /// on the phase actually lives.
    /// </summary>
    [TestMethod]
    public async Task ADryRunThroughTheService_SaysWhatItWouldRewrite_AndRewritesNothing()
    {
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);
        WriteIncompressible("docs/steady.bin", seed: 1);
        WriteIncompressible("docs/churn.bin", seed: 2);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 3);
        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 4);
        await BackUpAsync(runtime);

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        var before = BlobObjects(replica);

        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: false), Timeout), out var result);

        Assert.IsNotEmpty(
            result.Lines.Where(line =>
                line.Contains("compaction would rewrite: 1 blob(s)", StringComparison.Ordinal)).ToList(),
            $"the dry run did not say what it would rewrite:{Environment.NewLine}"
            + string.Join(Environment.NewLine, result.Lines));

        Assert.IsEmpty(result.Lines.Where(line => line.Contains("compacted:", StringComparison.Ordinal)).ToList());
        CollectionAssert.AreEquivalent(before, BlobObjects(replica), "a dry run wrote to the destination");
    }

    /// <summary>
    /// The service judges a candidate by the rule its compaction pass uses
    /// (ADR-0017 Amendment 2; FR-MAN-015). Its catalogue is given a second
    /// writer's entries for every object, at the locations its own entries
    /// name and under an id that sorts above any it could hold: the standing
    /// an adopted archive's other writer has, without a second machine. At
    /// format 3, where every entry ranks at one generation, the blob the dry
    /// run offered is then left whole and said to be, and the pass that
    /// applies rewrites nothing.
    /// </summary>
    [TestMethod]
    public async Task AtFormatThree_UnderAHigherWritersEntries_TheServiceLeavesTheBlobWhole_SaysWhy_AndRewritesNothing()
    {
        ServiceRuntime.ArchiveFormatVersion = FormatVersions.RelocatableRecords;
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);
        WriteIncompressible("docs/steady.bin", seed: 1);
        WriteIncompressible("docs/churn.bin", seed: 2);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 3);
        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 4);
        await BackUpAsync(runtime);

        // The control: under its own entries alone the blob is offered.
        Assert.Contains(
            line => line.Contains("compaction would rewrite: 1 blob(s)", StringComparison.Ordinal),
            await DryRunAsync(handler));

        await GiveEveryObjectToAHigherWriterAsync(runtime);

        var dry = await DryRunAsync(handler);
        var said = string.Join(Environment.NewLine, dry);
        Assert.Contains(
            line => line.Contains("compaction would rewrite: 0 blob(s)", StringComparison.Ordinal), dry, said);
        Assert.Contains(
            line => line.Contains(
                "1 blob(s) left whole: another writer's entries would outrank the rewrite", StringComparison.Ordinal),
            dry,
            said);

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultA));
        var before = BlobObjects(replica);
        var applied = await RetainAsync(handler, grant);

        // Neither started nor declined: the plan offered the pass nothing.
        Assert.IsEmpty(
            applied.Where(line => line.Contains("compacted:", StringComparison.Ordinal)
                || line.Contains("compaction declined", StringComparison.Ordinal)
                || line.Contains("compaction did not run", StringComparison.Ordinal)).ToList(),
            string.Join(Environment.NewLine, applied));
        Assert.IsEmpty(
            BlobObjects(replica).Except(before, StringComparer.Ordinal).ToList(),
            "the pass wrote a blob it should have declined to produce");
        await AssertRestoresAsync(handler, "steady.bin", seed: 1);
    }

    /// <summary>
    /// The same second writer at format 4 (ADR-0096). The compactor publishes
    /// at one more than the highest index generation its catalogue holds, so
    /// its relocations outrank every entry they relocate, whichever writer
    /// published either. The blob is compacted once, and the next pass finds
    /// nothing to undo.
    /// </summary>
    [TestMethod]
    public async Task AtFormatFour_UnderAHigherWritersEntries_TheServiceCompacts_AndTheNextPassDoesNotUndoIt()
    {
        ServiceRuntime.ArchiveFormatVersion = FormatVersions.IndexGenerations;
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);
        WriteIncompressible("docs/steady.bin", seed: 1);
        WriteIncompressible("docs/churn.bin", seed: 2);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 3);
        await BackUpAsync(runtime);
        WriteIncompressible("docs/churn.bin", seed: 4);
        await BackUpAsync(runtime);

        await GiveEveryObjectToAHigherWriterAsync(runtime);

        var dry = await DryRunAsync(handler);
        var said = string.Join(Environment.NewLine, dry);
        Assert.Contains(
            line => line.Contains("compaction would rewrite: 1 blob(s)", StringComparison.Ordinal), dry, said);
        Assert.DoesNotContain(
            line => line.Contains("another writer's entries would outrank the rewrite", StringComparison.Ordinal),
            dry,
            said);

        var lines = new List<string>();
        for (var pass = 0; pass < 3; pass++)
        {
            lines.AddRange(await RetainAsync(handler, grant));
        }

        Assert.HasCount(
            1,
            lines.Where(line => line.Contains("compacted:", StringComparison.Ordinal)).ToList(),
            $"the relocation was undone and the blob rewritten again:{Environment.NewLine}"
            + string.Join(Environment.NewLine, lines));
        await AssertRestoresAsync(handler, "steady.bin", seed: 1);
    }

    /// <summary>
    /// A direct-ship set whose destination is away compacts nothing and says
    /// nothing — the sink lists no blobs, so the plan has no backlog. It must
    /// not be an error: retention runs on a schedule and an unplugged drive
    /// is an ordinary Tuesday.
    /// </summary>
    [TestMethod]
    public async Task WithTheDestinationAway_ThePassPlansNothingAndDoesNotFail()
    {
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);
        WriteIncompressible("docs/steady.bin", seed: 1);

        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        await BackUpAsync(runtime);
        Directory.Move(VaultA, VaultA + "-away");

        var lines = await RetainAsync(handler, grant);

        Assert.IsEmpty(lines.Where(line => line.Contains("compacted:", StringComparison.Ordinal)).ToList());
        Assert.IsEmpty(lines.Where(line => line.Contains("compaction did not run", StringComparison.Ordinal)).ToList());
    }

    /// <summary>
    /// FR-GC-006 through the sink: a direct-ship set's compaction, cut after
    /// each of its steps, leaves the set restoring from its destination, and
    /// the next pass leaves nothing for compaction to rewrite.
    /// </summary>
    /// <remarks>
    /// The staging archive's cuts are CompactionInterruptionTests'. This is
    /// the shape where the candidates are read back from a destination and
    /// the produced blobs, the index deltas and the retirement are all
    /// written out through the ship sink, so a cut between two steps leaves
    /// the metadata store and the destination each partly written.
    /// A pass cut after its upload leaves the blob it produced at the
    /// destination with no index entry naming it. Its unretired intent
    /// covers that blob (ADR-0067 §2) until the intent expires, and the
    /// collector takes it as garbage after that; the next pass compacts again
    /// into a blob of its own.
    /// </remarks>
    [TestMethod]
    public async Task ADirectShipCompaction_CutAfterEachStep_LeavesTheSetRestorable_AndTheNextPassFinishesIt()
    {
        Directory.CreateDirectory(VaultA);
        WriteConfiguration(directShip: true);
        WriteIncompressible("docs/steady.bin", seed: 1);
        WriteIncompressible("docs/churn.bin", seed: 2);

        await using (var runtime = await StartAsync())
        {
            await BackUpAsync(runtime);
            WriteIncompressible("docs/churn.bin", seed: 3);
            await BackUpAsync(runtime);
            WriteIncompressible("docs/churn.bin", seed: 4);
            await BackUpAsync(runtime);
        }

        var pristine = Path.Combine(_harness.WorkPath, "pristine");
        CopyDirectory(_harness.StateDirectory, Path.Combine(pristine, "state"));
        CopyDirectory(VaultA, Path.Combine(pristine, "vault-a"));

        CompactionStep[] cuts =
        [
            CompactionStep.PublishIntent,
            CompactionStep.SealBlobs,
            CompactionStep.UploadBlobs,
            CompactionStep.PublishIndex,
            CompactionStep.RetireIntent,
        ];
        foreach (var cut in cuts)
        {
            ResetTo(Path.Combine(pristine, "state"), _harness.StateDirectory);
            ResetTo(Path.Combine(pristine, "vault-a"), VaultA);

            // Set before the runtime starts, so its writer lane carries it.
            var kill = new KillCompactionAfter(cut);
            ServiceCommandHandler.CompactionObserver = kill;
            await using (var runtime = await StartAsync())
            {
                var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
                var grant = await _harness.ReclaimGrantAsync(handler, Timeout);
                try
                {
                    _ = await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout);
                }
                catch (CompactionKilledException)
                {
                    // The death this case is about.
                }

                Assert.IsTrue(kill.Killed, $"cut after {cut}: the pass never compacted");
            }

            ServiceCommandHandler.CompactionObserver = null;
            await using (var runtime = await StartAsync())
            {
                var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
                var grant = await _harness.ReclaimGrantAsync(handler, Timeout);
                await AssertRestoresAsync(handler, "steady.bin", seed: 1);
                await AssertRestoresAsync(handler, "churn.bin", seed: 4);

                var next = await RetainAsync(handler, grant);
                Assert.IsEmpty(
                    next.Where(line => line.Contains("compaction did not run", StringComparison.Ordinal)).ToList(),
                    $"cut after {cut}: {string.Join(" | ", next)}");

                Assert.IsInstanceOfType<RetentionResult>(
                    await handler.ExecuteAsync(new RetentionCommand(Apply: false), Timeout), out var dry);
                Assert.EndsWith(
                    "0 blob(s), reclaiming 0 byte(s)",
                    dry.Lines.Last(line => line.Contains("compaction would rewrite", StringComparison.Ordinal)),
                    StringComparison.Ordinal,
                    $"cut after {cut}: the next pass left a backlog: {string.Join(" | ", next)}");
                await AssertRestoresAsync(handler, "steady.bin", seed: 1);
            }
        }
    }

    private sealed class KillCompactionAfter(CompactionStep step) : ICompactionObserver
    {
        public bool Killed { get; private set; }

        public void AfterStep(CompactionStep completedStep)
        {
            if (completedStep == step)
            {
                Killed = true;
                throw new CompactionKilledException(step);
            }
        }
    }

    private sealed class CompactionKilledException(CompactionStep step)
        : Exception($"killed after compaction step {step}");

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    private static void ResetTo(string pristine, string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(path, recursive: true);
        CopyDirectory(pristine, path);
    }

    private async Task<IReadOnlyList<string>> RetainAsync(ServiceCommandHandler handler, string grant)
    {
        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout),
            out var result);
        return result.Lines;
    }

    private async Task<IReadOnlyList<string>> DryRunAsync(ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: false), Timeout), out var result);
        return result.Lines;
    }

    /// <summary>
    /// Applies to the set's catalogue one delta from a writer whose id sorts
    /// above every other, re-inserting each object at the location the index
    /// resolves it to, at the highest index generation the index holds: a tie
    /// on generation, which the writer id then decides in its favour.
    /// </summary>
    private async Task GiveEveryObjectToAHigherWriterAsync(ServiceRuntime runtime)
    {
        var archive = await runtime.ArchiveForAsync(runtime.Configuration.BackupSets.Single(), Timeout);
        var index = await new IndexLoader(
            archive.Store, archive.Repository.RepositoryId, archive.Repository.Credential)
            .LoadAsync(
                currentGeneration: 0, gapPatienceGenerations: 0, isSequenceAccountedAsync: null, blobState: null,
                Timeout);
        Assert.IsNotEmpty(index.Resolved);

        var highest = index.Resolved.Values.Max(entry => entry.Generation);
        using var catalogue = archive.OpenWritableCatalogue();
        catalogue.ApplyDelta(
            DeltaId.FromBytes(RandomNumberGenerator.GetBytes(DeltaId.Size)),
            new IndexDelta
            {
                WriterId = WriterId.FromBytes([.. Enumerable.Repeat((byte)0xFF, 16)]),
                Sequence = 1,
                Generation = 0,
                IndexGeneration = highest == 0 ? null : highest,
                Entries = [.. index.Resolved.Values.Select(entry => entry.Entry with
                {
                    EntryType = IndexEntryType.Insertion,
                })],
            });
    }

    private async Task AssertRestoresAsync(ServiceCommandHandler handler, string file, int seed)
    {
        var expected = new byte[6 * 1024 * 1024];
        new Random(seed).NextBytes(expected);

        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
        var newest = listed.Snapshots.OrderByDescending(snapshot => snapshot.CapturedAt).First();
        var output = Path.Combine(_harness.WorkPath, $"restored-{Guid.NewGuid():n}");

        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(
                new RunRestoreCommand(
                    newest.SnapshotId,
                    null,
                    output,
                    Source: (await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout)).SourceId),
                Timeout),
            out var restored);

        Assert.AreEqual("complete", restored.Outcome);
        var recovered = Assert.ContainsSingle(Directory.GetFiles(output, file, SearchOption.AllDirectories));
        var actual = await File.ReadAllBytesAsync(recovered, Timeout);
        Assert.IsTrue(
            expected.AsSpan().SequenceEqual(actual),
            $"{file} did not come back byte for byte after compaction");
    }

    private int _runs;

    private async Task BackUpAsync(ServiceRuntime runtime)
    {
        var set = runtime.Configuration.BackupSets.Single();
        var when = DateTimeOffset.Now.AddMinutes(5 * ++_runs);
        var outcome = await Scheduler.Enqueue(runtime, set, when, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    /// <summary>The stamp of each data blob among <paramref name="files"/>, read off its envelope.</summary>
    private static List<ushort> DataBlobStamps(string replica, IEnumerable<string> files)
    {
        var data = Path.Combine(replica, "blobs", "data") + Path.DirectorySeparatorChar;
        return [.. files
            .Where(file => file.StartsWith(data, StringComparison.Ordinal))
            .Select(file =>
            {
                using var stream = File.OpenRead(file);
                var envelope = new byte[Math.Min(BlobEnvelope.MaxLength, stream.Length)];
                stream.ReadExactly(envelope);
                return BlobEnvelope.Parse(envelope).FormatVersion;
            })];
    }

    private static List<string> BlobObjects(string replica) =>
        Directory.Exists(Path.Combine(replica, "blobs"))
            ? [.. Directory.GetFiles(Path.Combine(replica, "blobs"), "*", SearchOption.AllDirectories)]
            : [];

    private void WriteConfiguration(bool directShip)
    {
        CaptureDay.HoldToOneDay();
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32),
                    Name = "vault-a",
                    Kind = DestinationKind.LocalPath,
                    Path = VaultA,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 4h",
                    Retention = new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
                    Destinations = [new SetDestinationReference { Ref = "vault-a" }],
                    DirectShip = directShip,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    private async Task<ServiceRuntime> StartAsync(int? maxConcurrentBackups = null)
    {
        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                MaxConcurrentBackupsOverride = maxConcurrentBackups,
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
