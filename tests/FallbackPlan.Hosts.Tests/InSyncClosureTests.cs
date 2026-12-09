using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Protocol;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A sync records a destination in sync only once the destination holds the
/// newest backup whole (FR-DEST-004, ADR-0198 Amendment 2): every blob a
/// restore of that backup reads, by what the destination listed before the
/// pass and acknowledged during it. A copy can only carry what its source
/// lists, so a source short of a blob leaves the destination short of it too,
/// and the pass records that rather than a watermark that would say the
/// destination holds a backup it cannot restore. Nor does it send the
/// destination that backup's record (ADR-0198 Amendment 3): a record's
/// presence is what says the backup is there, so a destination left short
/// lists no backup it cannot restore.
/// Nor is any older backup the same pass carries (ADR-0198 Amendment 4): a
/// destination that missed several backups is checked for each of them, and
/// is sent the record of none it is short of.
/// </summary>
/// <remarks>
/// Every backup reaches the vault; the other destination, a second path or a
/// peer, is away for the backups it misses, and the sync that brings it
/// current reads the vault (ADR-0233 §3). Each case takes one blob of a
/// backup it missed away from the vault, never from the destination, and asks
/// what the ledger then says of the destination.
/// </remarks>
[TestClass]
public sealed class InSyncClosureTests : IAsyncDisposable
{
    private readonly HostHarness _harness = new();
    private readonly string _peersRoot = Path.Combine(Path.GetTempPath(), "fbp-in-sync-closure", Guid.NewGuid().ToString("n"));
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly List<LoopbackPeer> _peers = [];

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string SecondVault => Path.Combine(_harness.WorkPath, "vault-two");

    [TestMethod]
    [DataRow("data")]
    [DataRow("meta")]
    public async Task APathThatMissedABackup_CopiedFromACopyShortOfABlob_IsFailed_NamingIt_AndKeepsItsWatermark(string blobClass)
    {
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var before = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.InSync, before.State, "the premise: both paths took the first backup");

        using (Away(SecondVault))
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
        }

        var taken = TakeAway(VaultBlobs(Vault).Except(VaultBlobs(SecondVault), StringComparer.Ordinal), blobClass, Replica(Vault));
        await SyncAsync(runtime, "vault-two");

        var second = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.Failed, second.State, second.LastError);
        Assert.Contains(taken.Name, second.LastError!, StringComparison.Ordinal);
        Assert.AreEqual(before.SyncedSequence, second.SyncedSequence, "the watermark moved past a backup the path does not hold");
        Assert.AreEqual(before.LastSuccessAt, second.LastSuccessAt, "a pass that left the path short was recorded a success");
    }

    [TestMethod]
    public async Task APathThatMissedABackup_IsInSync_OnceTheBlobIsBackWhereTheSyncReadsIt()
    {
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        using (Away(SecondVault))
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
        }

        var taken = TakeAway(VaultBlobs(Vault).Except(VaultBlobs(SecondVault), StringComparer.Ordinal), "data", Replica(Vault));
        await SyncAsync(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.Failed, Row(runtime, "vault-two").State, "the premise: the path was left short");

        taken.Restore();
        await SyncAsync(runtime, "vault-two");

        var second = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.InSync, second.State, second.LastError);
        Assert.Contains(taken.Key, VaultBlobs(SecondVault));
        Assert.AreEqual(2, VaultSnapshots(SecondVault), "the record did not follow its blobs");
    }

    [TestMethod]
    public async Task APathThatMissedABackup_LeftShort_IsSentNoRecordOfThatBackup()
    {
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        Assert.AreEqual(1, VaultSnapshots(SecondVault), "the premise: the path holds the first backup's record");

        using (Away(SecondVault))
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
        }

        TakeAway(VaultBlobs(Vault).Except(VaultBlobs(SecondVault), StringComparer.Ordinal), "data", Replica(Vault));
        await SyncAsync(runtime, "vault-two");

        Assert.AreEqual(1, VaultSnapshots(SecondVault), "the path was sent the record of a backup it cannot restore");
        Assert.Contains("record was not sent", Row(runtime, "vault-two").LastError!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task APathUnderARetentionPolicyThatMissedABackup_TheConvergeLeftShort_IsSentNoRecordOfThatBackup()
    {
        // A destination under a policy is converged to its keep-set rather
        // than copied to, and the converge holds the record back the same way.
        await using var runtime = await StartWithTwoPathsAsync(new RetentionConfiguration { MinGenerations = 10 });
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        Assert.AreEqual(1, VaultSnapshots(SecondVault), "the premise: the path holds the first backup's record");

        using (Away(SecondVault))
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
        }

        TakeAway(VaultBlobs(Vault).Except(VaultBlobs(SecondVault), StringComparer.Ordinal), "data", Replica(Vault));
        await SyncAsync(runtime, "vault-two");

        Assert.AreEqual(DestinationSyncState.Failed, Row(runtime, "vault-two").State, Row(runtime, "vault-two").LastError);
        Assert.AreEqual(1, VaultSnapshots(SecondVault), "the path was sent the record of a backup it cannot restore");
    }

    [TestMethod]
    public async Task APeerThatMissedABackup_ThePushLeftShort_IsSentNoRecordOfThatBackup()
    {
        var friend = StartPeer("friend");
        await using var runtime = await StartBesideAPeerAsync(friend);
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var recordsBefore = friend.Snapshots().Count;
        Assert.AreEqual(1, recordsBefore, "the premise: the peer holds the first backup's record");

        using (await friend.GoAwayAsync())
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
        }

        TakeAway(VaultBlobs(Vault).Except(friend.Blobs(), StringComparer.Ordinal), "data", Replica(Vault));
        await SyncAsync(runtime, "friend");

        Assert.HasCount(recordsBefore, friend.Snapshots(), "the peer was pushed the record of a backup it cannot restore");
        var row = Row(runtime, "friend");
        Assert.Contains("record was not sent", row.LastError!, StringComparison.Ordinal);
        Assert.IsLessThan(row.OwedBytes, row.HeldBytes, "the peer was counted as holding a record it was not sent");
    }

    [TestMethod]
    public async Task APeerThatMissedABackup_LeftShort_IsStillOwedTheRecordItWasNotSent()
    {
        // What the peer is owed does not shrink for the record held back: once
        // the blob is back, it is owed exactly that blob more than before.
        var friend = StartPeer("friend");
        await using var runtime = await StartBesideAPeerAsync(friend);
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        using (await friend.GoAwayAsync())
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
        }

        var taken = TakeAway(VaultBlobs(Vault).Except(friend.Blobs(), StringComparer.Ordinal), "data", Replica(Vault));
        await SyncAsync(runtime, "friend");
        var shortOwed = Row(runtime, "friend").OwedBytes;

        taken.Restore();
        await SyncAsync(runtime, "friend");

        var whole = Row(runtime, "friend");
        Assert.AreEqual(DestinationSyncState.InSync, whole.State, whole.LastError);
        Assert.AreEqual(whole.OwedBytes, whole.HeldBytes, "the whole peer was not counted as holding all it is owed");
        Assert.AreEqual(shortOwed + new FileInfo(taken.From).Length, whole.OwedBytes, "the held-back record was not counted as owed");
    }

    [TestMethod]
    public async Task APathThatMissedTwoBackups_TheNewestShort_IsSentTheOlderRecord_AndNotTheNewest()
    {
        // The backup before the newest is whole, and its record goes.
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        using (Away(SecondVault))
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
            var afterSecond = VaultBlobs(Vault);
            await BackUpAloneAsync(runtime, start.AddHours(2), "docs/d.txt", 'd');
            var newestOnly = VaultBlobs(Vault).Except(afterSecond, StringComparer.Ordinal);
            TakeAway(newestOnly, "data", Replica(Vault));
        }

        await SyncAsync(runtime, "vault-two");

        Assert.AreEqual(DestinationSyncState.Failed, Row(runtime, "vault-two").State, Row(runtime, "vault-two").LastError);
        Assert.AreEqual(2, VaultSnapshots(SecondVault), "the path was not sent the whole backup's record, or was sent the short one's");
    }

    [TestMethod]
    public async Task APathThatMissedTwoBackups_TheOlderShort_IsSentTheNewestRecord_AndNotTheOlder()
    {
        // The second backup wrote a file the third no longer holds, so a blob
        // of the second's is needed by no backup after it. Taken from what
        // the sync reads, the second backup cannot be restored at the path,
        // and its record must not say it can.
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var before = Row(runtime, "vault-two");
        var held = VaultBlobs(SecondVault);
        (string Older, string Newest, TakenBlob Taken, List<string> NewestOnly) backups;
        using (Away(SecondVault))
        {
            backups = await TwoBackupsTheOlderShortAsync(runtime, start, held);
        }

        await SyncAsync(runtime, "vault-two");

        var records = VaultSnapshotKeys(SecondVault);
        Assert.DoesNotContain(backups.Older, records, "the path was sent the record of an older backup it cannot restore");
        Assert.Contains(backups.Newest, records, "the path was not sent the whole newest backup's record");
        var second = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.Failed, second.State, second.LastError);
        Assert.Contains(backups.Taken.Name, second.LastError!, StringComparison.Ordinal);
        Assert.Contains("record was not sent", second.LastError!, StringComparison.Ordinal);
        Assert.AreEqual(before.SyncedSequence, second.SyncedSequence, "the watermark moved past a backup the path does not hold");
    }

    [TestMethod]
    public async Task APathUnderARetentionPolicyThatMissedTwoBackups_TheConvergeIsSentNoRecordOfTheOlderShort()
    {
        await using var runtime = await StartWithTwoPathsAsync(new RetentionConfiguration { MinGenerations = 10 });
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var held = VaultBlobs(SecondVault);
        (string Older, string Newest, TakenBlob Taken, List<string> NewestOnly) backups;
        using (Away(SecondVault))
        {
            backups = await TwoBackupsTheOlderShortAsync(runtime, start, held);
        }

        await SyncAsync(runtime, "vault-two");

        var records = VaultSnapshotKeys(SecondVault);
        Assert.DoesNotContain(backups.Older, records, "the path was sent the record of an older backup it cannot restore");
        Assert.Contains(backups.Newest, records, "the path was not sent the whole newest backup's record");
        Assert.AreEqual(DestinationSyncState.Failed, Row(runtime, "vault-two").State, Row(runtime, "vault-two").LastError);
    }

    [TestMethod]
    public async Task APathThatMissedTwoBackups_TheOlderShort_IsInSync_OnceTheBlobIsBack_AndItsRecordFollows()
    {
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var held = VaultBlobs(SecondVault);
        (string Older, string Newest, TakenBlob Taken, List<string> NewestOnly) backups;
        using (Away(SecondVault))
        {
            backups = await TwoBackupsTheOlderShortAsync(runtime, start, held);
        }

        await SyncAsync(runtime, "vault-two");
        Assert.DoesNotContain(backups.Older, VaultSnapshotKeys(SecondVault), "the premise: the older record was held back");

        backups.Taken.Restore();
        await SyncAsync(runtime, "vault-two");

        var second = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.InSync, second.State, second.LastError);
        Assert.Contains(backups.Older, VaultSnapshotKeys(SecondVault), "the older record did not follow its blobs");
    }

    [TestMethod]
    public async Task APeerThatMissedTwoBackups_TheOlderShort_IsPushedTheNewestRecord_AndNotTheOlder()
    {
        var friend = StartPeer("friend");
        await using var runtime = await StartBesideAPeerAsync(friend);
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var before = Row(runtime, "friend");
        var held = friend.Blobs();
        (string Older, string Newest, TakenBlob Taken, List<string> NewestOnly) backups;
        using (await friend.GoAwayAsync())
        {
            backups = await TwoBackupsTheOlderShortAsync(runtime, start, held);
        }

        await SyncAsync(runtime, "friend");

        var records = friend.Snapshots();
        Assert.DoesNotContain(backups.Older, records, "the peer was pushed the record of an older backup it cannot restore");
        Assert.Contains(backups.Newest, records, "the peer was not pushed the whole newest backup's record");
        var row = Row(runtime, "friend");
        Assert.AreEqual(DestinationSyncState.Failed, row.State, row.LastError);
        Assert.Contains(backups.Taken.Name, row.LastError!, StringComparison.Ordinal);
        Assert.AreEqual(before.SyncedSequence, row.SyncedSequence, "the watermark moved past a backup the peer does not hold");
        Assert.IsLessThan(row.OwedBytes, row.HeldBytes, "the peer was counted as holding a record it was not sent");
    }

    [TestMethod]
    public async Task APathThatMissedTwoBackups_BothShort_IsSentNeitherRecord_AndIsToldOfBoth()
    {
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var held = VaultBlobs(SecondVault);
        (string Older, string Newest, TakenBlob Taken, List<string> NewestOnly) backups;
        using (Away(SecondVault))
        {
            backups = await TwoBackupsTheOlderShortAsync(runtime, start, held);
        }

        TakeAway(backups.NewestOnly.Except(held, StringComparer.Ordinal), "data", Replica(Vault));
        await SyncAsync(runtime, "vault-two");

        var records = VaultSnapshotKeys(SecondVault);
        Assert.DoesNotContain(backups.Older, records, "the path was sent the record of an older backup it cannot restore");
        Assert.DoesNotContain(backups.Newest, records, "the path was sent the record of the newest backup it cannot restore");
        var second = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.Failed, second.State, second.LastError);
        Assert.Contains("the newest backup needs", second.LastError!, StringComparison.Ordinal);
        Assert.Contains("1 older backup(s)", second.LastError!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task APathThatMissedTwoWholeBackups_IsInSync_HoldingBothRecords()
    {
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        using (Away(SecondVault))
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
            await BackUpAloneAsync(runtime, start.AddHours(2), "docs/d.txt", 'd');
        }

        await SyncAsync(runtime, "vault-two");

        var second = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.InSync, second.State, second.LastError);
        Assert.AreEqual(3, VaultSnapshots(SecondVault), "a whole backup's record was held back");
    }

    [TestMethod]
    public async Task APeer_HoldingTheRecordAlready_KeepsIt_AndIsNotToldItWasHeldBack()
    {
        // The peer took the second backup whole, then lost one of its blobs,
        // which the path has lost too. The record is already there: nothing
        // is held back, and the ledger does not say it was.
        var friend = StartPeer("friend");
        await using var runtime = await StartBesideAPeerAsync(friend);
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var firstBlobs = friend.Blobs();
        await BackUpAloneAsync(runtime, start.AddHours(1));
        await SyncAsync(runtime, "friend");
        Assert.HasCount(2, friend.Snapshots(), "the premise: the peer took the second backup whole");

        var taken = TakeAway(friend.Blobs().Except(firstBlobs, StringComparer.Ordinal), "data", Replica(Vault));
        friend.Lose(taken.Key);
        await SyncAsync(runtime, "friend");

        var row = Row(runtime, "friend");
        Assert.AreEqual(DestinationSyncState.Failed, row.State, row.LastError);
        Assert.HasCount(2, friend.Snapshots(), "the peer lost a record it held");
        Assert.DoesNotContain("record was not sent", row.LastError!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task APeerThatMissedABackup_ThePushLeftShortOfABlob_IsFailed_NamingIt_AndKeepsItsWatermark()
    {
        var friend = StartPeer("friend");
        await using var runtime = await StartBesideAPeerAsync(friend);
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var before = Row(runtime, "friend");
        Assert.AreEqual(DestinationSyncState.InSync, before.State, "the premise: the peer took the first backup");

        using (await friend.GoAwayAsync())
        {
            await BackUpAloneAsync(runtime, start.AddHours(1));
        }

        var taken = TakeAway(VaultBlobs(Vault).Except(friend.Blobs(), StringComparer.Ordinal), "data", Replica(Vault));
        await SyncAsync(runtime, "friend");

        var row = Row(runtime, "friend");
        Assert.AreEqual(DestinationSyncState.Failed, row.State, row.LastError);
        Assert.Contains(taken.Name, row.LastError!, StringComparison.Ordinal);
        Assert.AreEqual(before.SyncedSequence, row.SyncedSequence, "the watermark moved past a backup the peer does not hold");
    }

    [TestMethod]
    public async Task APathThatMissedTheNewestBackup_APersonDeleted_IsInSync_HoldingNoneOfIt()
    {
        // The path was away for the second backup, and a person asked for
        // that backup to go before it came back. Its keep-set leaves the
        // backup out, so the path is owed nothing of it.
        await using var runtime = await StartWithTwoPathsAsync();
        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);

        List<string> unique;
        using (Away(SecondVault))
        {
            var held = VaultBlobs(SecondVault + "-away");
            await BackUpAloneAsync(runtime, start.AddHours(1));
            unique = [.. VaultBlobs(Vault).Except(held, StringComparer.Ordinal)];
            Assert.IsNotEmpty(unique, "the premise: the second backup wrote a blob the path lacks");
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
            var newest = listed.Snapshots.MaxBy(snapshot => snapshot.CapturedAt)!.SnapshotId;
            var grant = await _harness.ReclaimGrantAsync(handler, Timeout);
            Assert.IsInstanceOfType<DeleteSnapshotsResult>(
                await handler.ExecuteAsync(new DeleteSnapshotsCommand(_harness.DocsSetId, [newest], Apply: true, ReclaimGrant: grant), Timeout),
                out var requested);
            Assert.AreEqual("pending", Assert.ContainsSingle(requested.Snapshots).State, "the premise: the deletion waits for the path");
        }

        await SyncAsync(runtime, "vault-two");

        var second = Row(runtime, "vault-two");
        Assert.AreEqual(DestinationSyncState.InSync, second.State, second.LastError);
        Assert.IsEmpty(unique.Intersect(VaultBlobs(SecondVault), StringComparer.Ordinal), "the path was handed the deleted backup's blobs");
    }

    private static DestinationConfiguration Peer(LoopbackPeer peer) => new()
    {
        Id = new string('1', 32),
        Name = peer.Name,
        Kind = DestinationKind.Peer,
        Fingerprint = peer.Fingerprint,
        Endpoint = $"{peer.Endpoint.Address}:{peer.Endpoint.Port}",
    };

    private static DestinationConfiguration LocalPath(string name, string path) => new()
    {
        Id = name == "vault" ? new string('2', 32) : new string('3', 32),
        Name = name,
        Kind = DestinationKind.LocalPath,
        Path = path,
    };

    /// <summary>
    /// Moves one blob of <paramref name="blobClass"/> from among
    /// <paramref name="candidates"/> out of <paramref name="root"/>, the store
    /// the sync reads, keeping it to be put back.
    /// </summary>
    private TakenBlob TakeAway(IEnumerable<string> candidates, string blobClass, string root)
    {
        var key = candidates
            .Where(candidate => candidate.StartsWith($"blobs/{blobClass}/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault()
            ?? throw new AssertFailedException($"the premise: the newest backup wrote a {blobClass} blob the destination lacks");
        var path = Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
        var aside = Path.Combine(_harness.WorkPath, "taken-" + Path.GetFileName(path));
        File.Move(path, aside);
        return new TakenBlob(key, path, aside);
    }

    /// <summary>
    /// Two backups with no sync between them: the second of the run writes a
    /// file the third no longer holds, and one data blob only that second
    /// backup needs is taken from the vault, which the sync reads.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="start">When the first backup ran.</param>
    /// <param name="held">The blobs the destination holds already.</param>
    /// <returns>The two backups' record keys, the blob taken, and the blobs only the newer backup wrote.</returns>
    private async Task<(string Older, string Newest, TakenBlob Taken, List<string> NewestOnly)> TwoBackupsTheOlderShortAsync(
        ServiceRuntime runtime, DateTimeOffset start, IReadOnlyCollection<string> held)
    {
        var recordsBefore = VaultSnapshotKeys(Vault);
        var blobsBefore = VaultBlobs(Vault);
        await BackUpAloneAsync(runtime, start.AddHours(1));
        var older = Assert.ContainsSingle(VaultSnapshotKeys(Vault).Except(recordsBefore, StringComparer.Ordinal));
        var olderOnly = VaultBlobs(Vault).Except(blobsBefore, StringComparer.Ordinal).ToList();

        File.Delete(Path.Combine(_harness.SourceRoot, "docs", "c.txt"));
        var recordsAfterOlder = VaultSnapshotKeys(Vault);
        var blobsAfterOlder = VaultBlobs(Vault);
        await BackUpAloneAsync(runtime, start.AddHours(2), "docs/d.txt", 'd');
        var newest = Assert.ContainsSingle(VaultSnapshotKeys(Vault).Except(recordsAfterOlder, StringComparer.Ordinal));
        var newestOnly = VaultBlobs(Vault).Except(blobsAfterOlder, StringComparer.Ordinal).ToList();

        var taken = TakeAway(olderOnly.Except(held, StringComparer.Ordinal), "data", Replica(Vault));
        return (older, newest, taken, newestOnly);
    }

    /// <summary>The set shipping to the vault and a second path, both of which take the first backup.</summary>
    private async Task<ServiceRuntime> StartWithTwoPathsAsync(RetentionConfiguration? retention = null)
    {
        Directory.CreateDirectory(Vault);
        Directory.CreateDirectory(SecondVault);
        WriteConfiguration(retention, LocalPath("vault", Vault), LocalPath("vault-two", SecondVault));
        WriteFiles();
        return await StartAsync();
    }

    /// <summary>The set shipping to the vault and <paramref name="peer"/>, both of which take the first backup.</summary>
    private async Task<ServiceRuntime> StartBesideAPeerAsync(LoopbackPeer peer)
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(retention: null, LocalPath("vault", Vault), Peer(peer));
        WriteFiles();
        return await StartAsync();
    }

    /// <summary>Moves a path's directory aside until the returned value is disposed, as a drive unplugged.</summary>
    private static PluggedBackIn Away(string path)
    {
        var aside = path + "-away";
        Directory.Move(path, aside);
        return new PluggedBackIn(aside, path);
    }

    /// <summary>Writes the set, each destination under <paramref name="retention"/> where one is given.</summary>
    private void WriteConfiguration(RetentionConfiguration? retention, params DestinationConfiguration[] destinations) =>
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [.. destinations],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations =
                    [
                        .. destinations.Select(destination =>
                            new SetDestinationReference { Ref = destination.Name, Retention = retention }),
                    ],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

    private void WriteFiles()
    {
        _harness.WriteSourceFile("docs/a.txt", "alpha");
        _harness.WriteSourceFile("docs/b.txt", new string('b', 40_000));
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }

    private LoopbackPeer StartPeer(string name)
    {
        var peer = LoopbackPeer.Start(name, Path.Combine(_peersRoot, name));
        _peers.Add(peer);
        PeerGrantStore.Open(_harness.StateDirectory).Pin(
            new PeerGrant(peer.Identity, name, PeerRole.StoresForUs, PeerTerms.None, 1_722_600_000_000));
        peer.Admit(_harness.StateDirectory);
        return peer;
    }

    private async Task PassAsync(ServiceRuntime runtime, DateTimeOffset at)
    {
        var pass = await Scheduler.RunPassAsync(runtime, at, Timeout);
        Assert.AreEqual(1, pass.Ran, "the pass ran no backup");
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
    }

    /// <summary>Another backup, of one more file, with no sync after it.</summary>
    private async Task BackUpAloneAsync(ServiceRuntime runtime, DateTimeOffset at, string file = "docs/c.txt", char fill = 'c')
    {
        _harness.WriteSourceFile(file, new string(fill, 30_000));
        var ran = await Scheduler.Enqueue(runtime, runtime.Configuration.BackupSets.Single(), at, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", ran.Outcome, ran.Detail);
    }

    private async Task SyncAsync(ServiceRuntime runtime, string destination)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var answer = await handler.ExecuteAsync(new SyncCommand("docs", destination), Timeout);
        Assert.IsInstanceOfType<SyncResult>(answer, (answer as ServiceError)?.Message);
    }

    private DestinationSyncRecord Row(ServiceRuntime runtime, string name) =>
        runtime.DestinationSync.Find(_harness.DocsSetId, name) ?? throw new AssertFailedException($"no ledger row for '{name}'");

    /// <summary>The one replica directory a local path holds for the set.</summary>
    private static string Replica(string vault) => Assert.ContainsSingle(Directory.GetDirectories(vault));

    /// <summary>How many snapshot records a local path holds for the set.</summary>
    private static int VaultSnapshots(string vault) =>
        Directory.GetDirectories(vault)
            .Select(replica => Path.Combine(replica, "snapshots"))
            .Where(Directory.Exists)
            .Sum(snapshots => Directory.GetFiles(snapshots, "*", SearchOption.AllDirectories).Length);

    /// <summary>The snapshot records a local path holds for the set, by key.</summary>
    private static List<string> VaultSnapshotKeys(string vault) =>
        Directory.Exists(vault) ? [.. Directory.GetDirectories(vault).SelectMany(SnapshotsUnder)] : [];

    private static IEnumerable<string> SnapshotsUnder(string replica)
    {
        var snapshots = Path.Combine(replica, "snapshots");
        return Directory.Exists(snapshots)
            ? Directory.GetFiles(snapshots, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(replica, path).Replace('\\', '/'))
            : [];
    }

    private static List<string> VaultBlobs(string vault) =>
        Directory.Exists(vault) ? [.. Directory.GetDirectories(vault).SelectMany(BlobsUnder)] : [];

    private static IEnumerable<string> BlobsUnder(string replica)
    {
        var blobs = Path.Combine(replica, "blobs");
        return Directory.Exists(blobs)
            ? Directory.GetFiles(blobs, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(replica, path).Replace('\\', '/'))
            : [];
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var peer in _peers)
        {
            await peer.DisposeAsync();
        }

        _timeout.Dispose();
        _harness.Dispose();
        try
        {
            if (Directory.Exists(_peersRoot))
            {
                Directory.Delete(_peersRoot, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    /// <summary>A blob moved aside from where the sync reads it.</summary>
    private sealed record TakenBlob(string Key, string From, string Aside)
    {
        /// <summary>The blob's keyed store name: the last segment of its key.</summary>
        public string Name => Key[(Key.LastIndexOf('/') + 1)..];

        public void Restore() => File.Move(Aside, From);
    }

    /// <summary>A path's directory put back where the set expects it.</summary>
    private sealed class PluggedBackIn(string aside, string path) : IDisposable
    {
        public void Dispose() => Directory.Move(aside, path);
    }
}
