using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.Agent;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// What the sweep does when a delete will not happen (ledger O1 — a failed
/// delete leaving durable state inconsistent).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="StagingSweep.SweepAsync"/> promises that it "deletes in bounded
/// order; every refusal is a finding". Two things have to hold for that to be
/// true, and neither is about the happy path.
/// </para>
/// <para>
/// The first is that one object's refusal is <em>local</em>. The sweep walks
/// tombstones in ordinal key order, so an exception escaping the loop does not
/// merely lose that object — it abandons every object sorting after it, for
/// as long as the fault persists, while the counters and findings the caller
/// was going to report are lost with the frame.
/// </para>
/// <para>
/// The second is that the counters count deletions rather than attempts. A
/// store reporting <see cref="DeleteOutcome.NotFound"/> for an object that is
/// still present is the quiet half of the same defect: the report says the
/// space was reclaimed, the operator believes it, and the object stays.
/// </para>
/// </remarks>
[TestClass]
public sealed class SweepFailureTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-sweep-failure-tests", Guid.NewGuid().ToString("n"));

    private const string PassphraseText = "sweep-failure-tests-passphrase!!";
    private static readonly string SetId = new('a', 32);
    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private string ArchivesRoot => Path.Combine(_root, "archives");

    /// <summary>
    /// The vault's copy of the set's archive, where this suite reads what a
    /// pass left: the set ships straight there, and what changes the archive
    /// goes through the set's own store (<see cref="SetArchive"/>).
    /// </summary>
    private string RepoPath => Directory.GetDirectories(Path.Combine(_root, "vault")).Single();

    private string StateDirectory => Path.Combine(_root, "state");

    /// <summary>The set's store, which the faults this suite arms are wrapped around.</summary>
    private SetStore SetStore => _setStore ??= new SetStore(ArchivesRoot, StateDirectory, SetId);

    private SetStore? _setStore;

    private string SourceRoot => Path.Combine(_root, "source");

    public SweepFailureTests()
    {
        Directory.CreateDirectory(StateDirectory);
        WriteOnlyInstallation.Provision(StateDirectory, PassphraseText);
        Directory.CreateDirectory(SourceRoot);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "sweep fodder");

        CaptureDay.HoldToOneDay();
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('d', 32),
                    Name = "vault",
                    Kind = DestinationKind.LocalPath,
                    Path = Directory.CreateDirectory(Path.Combine(_root, "vault")).FullName,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = SetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = SourceRoot }],
                    Schedule = "every 4h",
                    Retention = new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
                    // The vault states no rules of its own, so a pass carries
                    // every snapshot there and leaves collecting them to
                    // retention, which this suite drives (FR-GC-010).
                    Destinations = [new SetDestinationReference { Ref = "vault", Retention = new RetentionConfiguration() }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(StateDirectory, "config.json"));
    }

    /// <summary>
    /// A delete that throws is a finding and the pass carries on. Today the
    /// exception escapes the sweep, so the whole retention pass fails and the
    /// objects after this one in listing order are never even considered.
    /// </summary>
    [TestMethod]
    public async Task ADeleteThatThrows_IsAFindingAndTheRestOfThePassStillRuns()
    {
        var faulting = await ArmedAtSweepAsync();

        // The first snapshot object the sweep reaches refuses; nothing else does.
        faulting.Store.ArmThrow(FirstSnapshotOnly());

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        Assert.IsNotNull(report.Swept, "the sweep did not complete — a single stubborn object aborted the pass");
        Assert.Contains(
            finding => finding.Contains("could not be deleted", StringComparison.Ordinal),
            report.Swept.Findings,
            "a delete failed and nothing said so");

        // The refused object is still there, and the sweep counted it nowhere.
        Assert.HasCount(3, await ListAsync(faulting.Inner, "snapshots/"));

        // And the pass got past it: the other expired snapshot went, with the
        // blobs it held alone.
        Assert.IsGreaterThan(0, report.Swept.Deleted, "the pass stopped at the first refusal");
    }

    /// <summary>
    /// A refused snapshot delete holds back the blobs only that snapshot
    /// reaches (FR-GC-006). The snapshot is still listed, so it must still
    /// restore until its own delete succeeds; a blob it needs going first
    /// leaves a snapshot on the list that nothing can bring back. The backups
    /// carry a file large enough to have a data blob of its own each day,
    /// because a walk reads only metadata and would not see that blob go.
    /// </summary>
    [TestMethod]
    public async Task ARefusedSnapshotDelete_HoldsTheBlobsOnlyItReaches_SoItStillRestores()
    {
        var faulting = await ArmedAtSweepAsync(bulky: true);
        var dayOf = await DaysBySnapshotAsync(faulting.Inner);
        string? refused = null;
        faulting.Store.ArmThrow(key => key.StartsWith("snapshots/", StringComparison.Ordinal)
            && (Interlocked.CompareExchange(ref refused, key, null) ?? key) == key);

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));
        Assert.IsNotNull(refused, "the premise: a snapshot delete was refused");
        Assert.IsGreaterThan(0, report.Swept!.Deleted, "the premise: the other expired snapshot went");

        using var opened = await WriteOnlyInstallation.OpenAsync(faulting.Inner, PassphraseText, CancellationToken.None);
        var survey = await StagingMark.SurveyAsync(faulting.Inner, opened.Repository, CancellationToken.None);
        var standing = Assert.ContainsSingle(
            survey.Snapshots.Where(snapshot => snapshot.StoreKey.Value == refused),
            "the refused snapshot is no longer listed");
        Assert.IsFalse(
            report.Swept.DeletedSnapshots.Any(fact => fact.SnapshotId == standing.Fact.SnapshotId),
            "the refused snapshot was reported deleted, so the service would forget it while it is still there");

        var target = Path.Combine(_root, "restored");
        var restored = await RestoreAsync(standing.Fact.SnapshotId, target);
        Assert.AreEqual(0, restored.Failed, restored.Outcome);

        var found = Assert.ContainsSingle(Directory.GetFiles(target, "bulk.bin", SearchOption.AllDirectories));
        CollectionAssert.AreEqual(
            Bulk(dayOf[standing.Fact.SnapshotId]), File.ReadAllBytes(found), "the refused snapshot restored other bytes");
    }

    /// <summary>
    /// A refused snapshot whose closure will not walk holds back every blob
    /// (FR-GC-006). Nothing can say which blobs it reaches, so none may go
    /// while it is still listed.
    /// </summary>
    [TestMethod]
    public async Task ARefusedSnapshotWhoseTreeWillNotRead_HoldsBackEveryBlob()
    {
        var faulting = await ArmedAtSweepAsync(bulky: true);
        var dayOf = await DaysBySnapshotAsync(faulting.Inner);
        await CorruptRootTreeAsync(faulting.Inner, dayOf.Single(pair => pair.Value == 0).Key);
        faulting.Store.ArmThrow(key => key.StartsWith("snapshots/", StringComparison.Ordinal));
        var blobsBefore = await ListAsync(faulting.Inner, "blobs/");

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        Assert.AreEqual(0, report.Swept!.Deleted, string.Join(" | ", report.Lines));
        Assert.IsGreaterThan(0, report.Swept.HeldBlobs, "the premise: a blob's grace had run");
        CollectionAssert.AreEquivalent(blobsBefore, await ListAsync(faulting.Inner, "blobs/"));
    }

    /// <summary>
    /// A tombstoning pass that stops partway leaves no blob's grace ahead of
    /// the snapshot that reaches it (FR-GC-006). Snapshot tombstones go first,
    /// so a pass stopped at one has written nothing. Blob tombstones first
    /// would leave the blobs condemned a publication earlier than their
    /// snapshot, and the next pass but one would delete them while the
    /// snapshot was still listed.
    /// </summary>
    [TestMethod]
    public async Task ATombstoningPassCutBetweenItsWrites_LeavesEveryListedSnapshotRestorable()
    {
        await BackUpAsync(Day1, Bulk(0));
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
        await BackUpAsync(Day1.AddDays(1), Bulk(1));

        var inner = new LocalFileSystemObjectStore(RepoPath);
        var dayOf = await DaysBySnapshotAsync(inner);
        var faulting = new PutFaultingObjectStore(SetStore);
        faulting.Arm(key => key.StartsWith("tombstones/04/", StringComparison.Ordinal));
        await Assert.ThrowsExactlyAsync<IOException>(
            async () => await RunAsync(faulting, apply: true, now: Day1.AddDays(1).AddHours(1)));

        // A publication, then a pass over a healthy store, then another
        // publication and pass: every tombstone written so far has had its
        // grace.
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day three content");
        await BackUpAsync(Day1.AddDays(2), Bulk(2));
        await RunAsync(SetStore, apply: true, now: Day1.AddDays(2).AddHours(1));

        var oldest = dayOf.Single(pair => pair.Value == 0).Key;
        using (var opened = await WriteOnlyInstallation.OpenAsync(inner, PassphraseText, CancellationToken.None))
        {
            var survey = await StagingMark.SurveyAsync(inner, opened.Repository, CancellationToken.None);
            Assert.IsTrue(
                survey.Snapshots.Any(snapshot => snapshot.Fact.SnapshotId == oldest),
                "the premise: day one's snapshot, condemned a pass late, is still listed");
        }

        var target = Path.Combine(_root, "restored");
        var restored = await RestoreAsync(oldest, target);
        Assert.AreEqual(0, restored.Failed, restored.Outcome);
        var found = Assert.ContainsSingle(Directory.GetFiles(target, "bulk.bin", SearchOption.AllDirectories));
        CollectionAssert.AreEqual(Bulk(0), File.ReadAllBytes(found), "the listed snapshot restored other bytes");
    }

    /// <summary>
    /// A store that reports "not found" for an object it did not remove must
    /// not be counted as a deletion. Today the outcome is discarded and the
    /// counter increments on the call.
    /// </summary>
    [TestMethod]
    public async Task ADeleteReportingNotFound_CountsNothing()
    {
        var faulting = await ArmedAtSweepAsync();
        faulting.Store.ArmNotFound();

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        Assert.IsNotNull(report.Swept);
        Assert.AreEqual(
            0,
            report.Swept.Deleted,
            "the report claimed deletions the store never performed");

        // The proof that "not found" was a lie rather than a description.
        Assert.HasCount(4, await ListAsync(faulting.Inner, "snapshots/"));
    }

    /// <summary>
    /// A refusal defers; it does not condemn. The tombstone survives the
    /// failed pass, so the next pass — over a healed store — completes the
    /// collection the first one could not.
    /// </summary>
    [TestMethod]
    public async Task AnObjectRefusedOnce_IsSweptOnTheNextPass()
    {
        var faulting = await ArmedAtSweepAsync();
        faulting.Store.ArmThrow(key => key.StartsWith("snapshots/", StringComparison.Ordinal));

        var refused = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));
        Assert.IsNotEmpty(refused.Swept!.Findings);
        Assert.HasCount(4, await ListAsync(faulting.Inner, "snapshots/"));

        // The tombstones are still standing: the decision was not withdrawn
        // and its grace clock was not restarted.
        Assert.IsNotEmpty(await ListAsync(faulting.Inner, "tombstones/"));

        faulting.Store.Heal();
        var healed = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(2));

        // The two whose grace had already run go. Day three's snapshot was
        // tombstoned during the refused pass, so its own grace is still
        // waiting on the next publication — it stays, and that is the
        // resumption being correct rather than merely eventual.
        Assert.IsGreaterThanOrEqualTo(2, healed.Swept!.Deleted);
        Assert.HasCount(2, await ListAsync(faulting.Inner, "snapshots/"));
    }

    /// <summary>
    /// The findings reach the operator. <see cref="RetentionRunner"/> already
    /// appends <see cref="SweepOutcome.Findings"/> to the report — this pins
    /// that a deferral is not silently dropped between the sweep and the page
    /// a human reads.
    /// </summary>
    [TestMethod]
    public async Task ADeferredDelete_AppearsInTheOperatorsReport()
    {
        var faulting = await ArmedAtSweepAsync();
        faulting.Store.ArmThrow(key => key.StartsWith("snapshots/", StringComparison.Ordinal));

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        Assert.Contains(
            line => line.Contains("could not be deleted", StringComparison.Ordinal),
            report.Lines,
            "the sweep found something and the report did not carry it");
    }

    /// <summary>
    /// What a deferral leaves unreclaimed is counted, in objects and in
    /// bytes, on the pass's own line of the report (the prior-art review's
    /// T-12): a store under a write-once policy refuses every delete, and
    /// a report that says only that something could not be deleted does not
    /// say how much space the policy is holding.
    /// </summary>
    [TestMethod]
    public async Task ADeferredDelete_IsCountedInTheReport_InObjectsAndBytes()
    {
        var faulting = await ArmedAtSweepAsync();
        var refused = new HashSet<string>(StringComparer.Ordinal);
        faulting.Store.ArmThrow(key =>
        {
            if (!key.StartsWith("snapshots/", StringComparison.Ordinal))
            {
                return false;
            }

            lock (refused)
            {
                refused.Add(key);
            }

            return true;
        });

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        Assert.IsNotEmpty(refused, "the premise: the pass tried to delete a snapshot and was refused");
        var bytes = 0L;
        foreach (var key in refused)
        {
            bytes += (await faulting.Inner.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Metadata!.Length;
        }

        Assert.AreEqual(refused.Count, report.Swept!.Deferred);
        Assert.AreEqual(bytes, report.Swept.DeferredBytes);
        Assert.Contains(
            line => line.StartsWith("swept: ", StringComparison.Ordinal)
                && line.Contains(
                    string.Create(CultureInfo.InvariantCulture, $"{refused.Count} deferred ({bytes:N0} byte(s) not reclaimed)"),
                    StringComparison.Ordinal),
            report.Lines,
            string.Join(" | ", report.Lines));
    }

    /// <summary>
    /// The blobs held behind a snapshot whose delete did not happen are
    /// counted and sized on the pass's own line too (ADR-0171 Amendment 6).
    /// A refused snapshot is a few hundred bytes; what waits behind it can be
    /// a whole day's data, and is what the next pass, refused nothing,
    /// reclaims.
    /// </summary>
    [TestMethod]
    public async Task TheBlobsHeldBehindARefusedSnapshot_AreCountedInTheReport_InObjectsAndBytes()
    {
        var faulting = await ArmedAtSweepAsync(bulky: true);
        faulting.Store.ArmThrow(FirstSnapshotOnly());

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));
        var swept = report.Swept!;
        Assert.IsGreaterThan(0, swept.HeldForStanding, "the premise: a blob waits behind the refused snapshot");
        var sizes = await SizesAsync(faulting.Inner, "blobs/");

        faulting.Store.Heal();
        await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(2));
        var reclaimed = sizes.Keys.Except(await ListAsync(faulting.Inner, "blobs/"), StringComparer.Ordinal).ToList();
        Assert.HasCount(swept.HeldForStanding, reclaimed, "the premise: the next pass reclaims what was held, and only that");

        var bytes = reclaimed.Sum(key => sizes[key]);
        Assert.AreEqual(bytes, swept.HeldForStandingBytes);
        Assert.AreEqual(swept.HeldForStanding, swept.HeldBlobs, "nothing else was held");
        Assert.Contains(
            line => line.StartsWith("swept: ", StringComparison.Ordinal)
                && line.Contains(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{swept.HeldForStanding} blob(s) held behind them ({bytes:N0} byte(s) not reclaimed)"),
                    StringComparison.Ordinal),
            report.Lines,
            string.Join(" | ", report.Lines));
        var reclaimable = bytes.ToString("N0", CultureInfo.InvariantCulture);
        Assert.Contains(
            $"deferred: {swept.HeldForStanding} blob(s) ({reclaimable} byte(s)) wait for 1 snapshot(s) still listed "
                + "after a delete that did not happen; they go once those snapshots do",
            report.Lines,
            string.Join(" | ", report.Lines));
    }

    /// <summary>
    /// What a sweep says of an object it could not delete is one whole
    /// sentence for each kind of object and each way its delete failed
    /// (NFR-UX-002, ADR-0031 Amendment 59). The store's own words for a
    /// fault, and its name for a refusal, are holes.
    /// </summary>
    [TestMethod]
    [DataRow("snapshots/", false, @"deferred: snapshot [0-9a-f]{12}… could not be deleted — Injected fault: the delete of 'snapshots/[^']+' failed\.; the tombstone stands for the next pass")]
    [DataRow("snapshots/", true, @"deferred: snapshot [0-9a-f]{12}… was refused by the store \(PreconditionFailed\); not deleted")]
    [DataRow("blobs/", false, @"deferred: blob [0-9a-f]+ could not be deleted — Injected fault: the delete of 'blobs/[^']+' failed\.; the tombstone stands for the next pass")]
    [DataRow("blobs/", true, @"deferred: blob [0-9a-f]+ was refused by the store \(PreconditionFailed\); not deleted")]
    public async Task ADeleteThatFails_IsOneSentence_ForWhatItWasAndHowItFailed(string prefix, bool refused, string sentence)
    {
        var faulting = await ArmedAtSweepAsync();
        Arm(faulting.Store, prefix, refused);

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        AssertSaid(sentence, report);
    }

    /// <summary>
    /// A tombstone the sweep cannot clear is said the same way, once the
    /// object it named is gone and its generation has passed.
    /// </summary>
    [TestMethod]
    [DataRow(false, @"deferred: tombstone tombstones/\S+ could not be deleted — Injected fault: the delete of 'tombstones/[^']+' failed\.; the tombstone stands for the next pass")]
    [DataRow(true, @"deferred: tombstone tombstones/\S+ was refused by the store \(PreconditionFailed\); not deleted")]
    public async Task ATombstoneThatWillNotClear_IsOneSentence_ForHowItsDeleteFailed(bool refused, string sentence)
    {
        var faulting = await ArmedAtSweepAsync();
        var swept = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));
        Assert.IsGreaterThan(0, swept.Swept!.Deleted, "the premise: the objects the tombstones name are gone");

        // The publication after which a tombstone whose object is gone clears.
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day five content");
        await BackUpAsync(Day1.AddDays(4));
        Arm(faulting.Store, "tombstones/", refused);

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(4).AddHours(1));

        AssertSaid(sentence, report);
    }

    /// <summary>
    /// A snapshot tombstoned under one policy and protected again by the
    /// next is damage the sweep reports and does not act on, and so is each
    /// blob it still reaches; each is one whole sentence (FR-GC-006,
    /// NFR-UX-002, ADR-0031 Amendment 60).
    /// </summary>
    [TestMethod]
    public async Task ATombstonedSnapshotProtectedAgain_IsDamage_AndSoIsEachBlobItStillReaches()
    {
        var faulting = await ArmedAtSweepAsync();

        var report = await RunAsync(
            faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1),
            new RetentionConfiguration { KeepDaily = 1, MinGenerations = 10 });

        Assert.HasCount(4, await ListAsync(faulting.Inner, "snapshots/"), "the premise: the policy keeps every snapshot now");
        AssertSaid(@"damage: tombstoned snapshot [0-9a-f]{12}… is protected again — not deleted", report);
        AssertSaid(@"damage: tombstoned blob [0-9a-f]+ is still reachable — not deleted", report);
    }

    private static void Arm(DeleteFaultingObjectStore store, string prefix, bool refused)
    {
        if (refused)
        {
            store.ArmRefuse(key => key.StartsWith(prefix, StringComparison.Ordinal));
        }
        else
        {
            store.ArmThrow(key => key.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    private static void AssertSaid(string sentence, RetentionReport report)
    {
        var whole = new Regex("^" + sentence + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        Assert.Contains(finding => whole.IsMatch(finding), report.Swept!.Findings, string.Join(" | ", report.Swept.Findings));
        Assert.Contains(line => whole.IsMatch(line), report.Lines, "the report carries the sweep's findings");
    }

    /// <summary>
    /// A pass that refuses nothing holds nothing behind a snapshot, and its
    /// line says nothing of it.
    /// </summary>
    [TestMethod]
    public async Task APassThatRefusesNothing_HoldsNothingBehindASnapshot()
    {
        var faulting = await ArmedAtSweepAsync(bulky: true);

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        Assert.IsGreaterThan(0, report.Swept!.Deleted, "the premise: the pass had work to do");
        Assert.AreEqual(0, report.Swept.HeldForStanding);
        Assert.AreEqual(0L, report.Swept.HeldForStandingBytes);
        Assert.DoesNotContain(line => line.Contains("held behind", StringComparison.Ordinal), report.Lines);
    }

    /// <summary>
    /// The deferral posture holds for fault types no local store throws.
    /// Today's only store fails with <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/>; the first remote store will
    /// fail with something else, and a catch list sized to the local
    /// filesystem would let that something escape the sweep and abort the
    /// pass — the exact defect this suite exists to prevent. A refusal is
    /// always deferrable, whatever its type: the tombstone stands and the
    /// next pass retries.
    /// </summary>
    [TestMethod]
    public async Task ADeleteThrowingAFaultTypeNoLocalStoreThrows_IsStillAFindingNotAnAbort()
    {
        var faulting = await ArmedAtSweepAsync();
        faulting.Store.ArmThrow(
            key => new TimeoutException($"Injected fault: the delete of '{key}' timed out."),
            FirstSnapshotOnly());

        var report = await RunAsync(faulting.Store, apply: true, now: Day1.AddDays(3).AddHours(1));

        Assert.IsNotNull(report.Swept, "an unlisted fault type aborted the pass");
        Assert.Contains(
            finding => finding.Contains("could not be deleted", StringComparison.Ordinal),
            report.Swept.Findings,
            "a delete failed and nothing said so");
        Assert.HasCount(3, await ListAsync(faulting.Inner, "snapshots/"));
        Assert.IsGreaterThan(0, report.Swept.Deleted, "the pass stopped at the first refusal");
    }

    /// <summary>
    /// Cancellation is not a fault to be absorbed. A cancelled sweep must
    /// still throw, or a stop request reads as a completed pass.
    /// </summary>
    [TestMethod]
    public async Task ACancelledSweep_StillThrows()
    {
        var faulting = await ArmedAtSweepAsync();

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        using var opened = await WriteOnlyInstallation.OpenAsync(faulting.Inner, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await SetStore.OpenForAsync(() => RetentionRunner.RunAsync(
                faulting.Store, repository, Policy, [new SetDestinationReference { Ref = "vault" }],
                _ => null, Writer, apply: true,
                (ulong)Day1.AddDays(3).AddHours(1).ToUnixTimeMilliseconds(), cancellation.Token, reclaim: opened.Reclaim)));
    }

    private static RetentionConfiguration Policy => new() { KeepDaily = 1, MinGenerations = 1 };

    /// <summary>
    /// Refuses the first snapshot delete the sweep asks for and no other. With
    /// every snapshot refused, the blobs each one reaches are held back with
    /// it and the pass has nothing left to do, which would prove nothing about
    /// whether it got past a refusal. A sweep sends its snapshot deletes
    /// eight at once, so the first is claimed in one step: two deletes that
    /// each found none refused yet would otherwise both be refused.
    /// </summary>
    private static Func<string, bool> FirstSnapshotOnly()
    {
        string? refused = null;
        return key => key.StartsWith("snapshots/", StringComparison.Ordinal)
            && (Interlocked.CompareExchange(ref refused, key, null) ?? key) == key;
    }

    private WriterId Writer => WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId);

    /// <summary>
    /// Four daily backups, then one apply pass to lay the tombstones and one
    /// publication to run their grace out — so the next pass this test arms
    /// is a pass whose sweep has real work to refuse. A bulky fixture also
    /// writes each day a file of its own content, large enough that the
    /// day's snapshot alone reaches a data blob.
    /// </summary>
    private async Task<(DeleteFaultingObjectStore Store, LocalFileSystemObjectStore Inner)> ArmedAtSweepAsync(
        bool bulky = false)
    {
        await BackUpAsync(Day1, bulky ? Bulk(0) : null);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
        await BackUpAsync(Day1.AddDays(1), bulky ? Bulk(1) : null);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day three content");
        await BackUpAsync(Day1.AddDays(2), bulky ? Bulk(2) : null);

        var inner = new LocalFileSystemObjectStore(RepoPath);
        var tombstoned = await RunAsync(SetStore, apply: true, now: Day1.AddDays(2).AddHours(1));
        Assert.IsGreaterThanOrEqualTo(2, tombstoned.TombstonesWritten);
        Assert.AreEqual(0, tombstoned.Swept!.Deleted, "the grace cannot have run yet");

        // The publication the grace waits for.
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day four content");
        await BackUpAsync(Day1.AddDays(3), bulky ? Bulk(3) : null);

        return (new DeleteFaultingObjectStore(SetStore), inner);
    }

    /// <summary>
    /// Each snapshot's day in the fixture, in the order its writer published
    /// them. A capture is stamped by the live clock, not the day a backup was
    /// told it is, so its capture time cannot say.
    /// </summary>
    private static async Task<Dictionary<string, int>> DaysBySnapshotAsync(LocalFileSystemObjectStore store)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var survey = await StagingMark.SurveyAsync(store, opened.Repository, CancellationToken.None);
        return survey.Snapshots
            .OrderBy(snapshot => snapshot.Fact.PublicationSequence)
            .Select((snapshot, day) => (snapshot.Fact.SnapshotId, day))
            .ToDictionary(pair => pair.SnapshotId, pair => pair.day, StringComparer.Ordinal);
    }

    /// <summary>
    /// Flips a byte in the middle of a snapshot's root tree record, so the
    /// record no longer authenticates while its blob's footer still loads.
    /// </summary>
    private async Task CorruptRootTreeAsync(LocalFileSystemObjectStore store, string snapshotId)
    {
        string blobKey;
        long position;
        using (var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None))
        {
            var survey = await StagingMark.SurveyAsync(store, opened.Repository, CancellationToken.None);
            var rootTree = survey.Snapshots.Single(snapshot => snapshot.Fact.SnapshotId == snapshotId).Manifest.RootTree;

            using var reader = new RepositoryReader(opened.Repository.RepositoryId, opened.Repository.Keys, store);
            await reader.LoadBlobsAsync(CancellationToken.None);
            var (blob, record) = reader.Blobs
                .SelectMany(candidate => candidate.Records.Select(entry => (Blob: candidate, Record: entry)))
                .Single(pair => pair.Record.ObjectId.Equals(rootTree));
            blobKey = blob.StoreKey.Value;
            position = (long)record.PhysicalOffset + (record.StoredLength / 2);
        }

        // Opened only once nothing else holds the blob, which Windows would
        // refuse a writer while a reader still had it open.
        await using var file = new FileStream(Path.Combine(RepoPath, blobKey), FileMode.Open, FileAccess.ReadWrite);
        file.Position = position;
        var original = file.ReadByte();
        file.Position = position;
        file.WriteByte((byte)(original ^ 0xFF));
    }

    private static byte[] Bulk(int day)
    {
        var bytes = new byte[200 * 1024];
        new Random(day + 1).NextBytes(bytes);
        return bytes;
    }

    private async Task BackUpAsync(DateTimeOffset now, byte[]? bulk = null)
    {
        if (bulk is not null)
        {
            File.WriteAllBytes(Path.Combine(SourceRoot, "bulk.bin"), bulk);
        }

        using var passphrase = Passphrase.Create(PassphraseText);
        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, now, CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));
    }

    /// <summary>
    /// One pass over <paramref name="store"/>: the set's store, or a fault
    /// wrapped around it, with the set's archive open under it for the pass.
    /// </summary>
    private async Task<RetentionReport> RunAsync(
        IObjectStore store, bool apply, DateTimeOffset now, RetentionConfiguration? policy = null)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(
            new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);
        var repository = opened.Repository;

        var sync = DestinationSyncStore.Open(StateDirectory);
        return await SetStore.OpenForAsync(() => RetentionRunner.RunAsync(
            store, repository, policy ?? Policy, [new SetDestinationReference { Ref = "vault" }],
            name => sync.Find(SetId, name), Writer, apply,
            (ulong)now.ToUnixTimeMilliseconds(), CancellationToken.None, reclaim: opened.Reclaim));
    }

    private async Task<ApiRestoreResult> RestoreAsync(string snapshotId, string outputDirectory)
    {
        using var passphrase = Passphrase.Create(PassphraseText);
        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = ArchivesRoot, StateDirectory = StateDirectory },
            CancellationToken.None);

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var description = (ServiceDescriptionResult)await handler.ExecuteAsync(
            new DescribeServiceCommand(), CancellationToken.None);
        var opened = await handler.ExecuteAsync(
            new OpenRestoreSourceCommand(
                "docs",
                Envelope: WriteOnlyInstallation.RestoreGrant(
                    StateDirectory, PassphraseText, description.RestoreGrantRecipient!)),
            CancellationToken.None);
        var source = opened as RestoreSourceOpenedResult
            ?? throw new InvalidOperationException($"restore source refused: {(opened as ServiceError)?.Message ?? opened.ToString()}");
        var result = await handler.ExecuteAsync(
            new RunRestoreCommand(snapshotId, null, outputDirectory, Source: source.SourceId), CancellationToken.None);

        return result as ApiRestoreResult
            ?? throw new InvalidOperationException($"restore refused: {result}");
    }

    private static async Task<Dictionary<string, long>> SizesAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            sizes[entry.Key.Value] = entry.Length;
        }

        return sizes;
    }

    private static async Task<List<string>> ListAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return keys;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }
}
