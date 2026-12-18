using System.Net;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Protocol;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A peer's replica re-read in full over the retrieval session, on a cadence
/// its source's operator states for it and never otherwise: every blob read
/// back and checked against the digest sealed into its own footer, a circuit
/// carried on every pass, a segment bounded by what the peer's link can spare.
/// What it finds is held against the pair until it has gone, and a peer that
/// will not serve the session is said to be unreadable, never blamed
/// (FR-VER-008, ADR-0035 Amendment 2). Its row in the status matrix reports
/// the cadence, or that only a person's request reads it (FR-VER-003).
/// </summary>
/// <remarks>
/// <para>
/// What it finds is replaced from a copy here proven sound, where the peer's
/// build takes a repair and its own check of its copy agrees that copy is
/// damaged (ADR-0100), and proven again over the retrieval session where it
/// landed. What the peer will not take — and all of it at a peer whose build
/// takes no repair — is named with the remedy that remains: the peer's owner
/// removes the objects, and the next sync sends them again whole, which is
/// what clears them.
/// </para>
/// <para>
/// A peer gone between syncs is met by the sweep's own dial before any sync
/// meets it, and is recorded unreachable as the fan-out records one, so the
/// next pass does not dial it again. One that drops a read stalls the circuit
/// as a local bad sector does (ADR-0035 Amendment 1).
/// </para>
/// </remarks>
[TestClass]
public sealed class PeerDeepSweepTests : IDisposable
{
    private const ulong PairedAt = 1_722_600_000_000;

    /// <summary>What a peer whose build predates repair offers (ADR-0100).</summary>
    private static readonly string[] TakesNoRepair =
        [.. PeerSessionNegotiation.SupportedFeatures.Where(feature => feature != PeerSessionNegotiation.ReplicaRepairFeature)];

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly VirtualPacing _pacing = new();

    private readonly string _destinationState =
        Path.Combine(Path.GetTempPath(), "fbp-peer-sweep", Guid.NewGuid().ToString("n"));

    private readonly string _neighbourState =
        Path.Combine(Path.GetTempPath(), "fbp-peer-sweep", Guid.NewGuid().ToString("n"));

    private RemoteServiceListener? _listener;
    private PeerKeypair? _listenerKeypair;
    private RemoteServiceListener? _neighbour;
    private PeerKeypair? _neighbourKeypair;

    private CancellationToken Timeout => _timeout.Token;

    /// <summary>A local path beside the peer, where a case needs a copy here to repair from.</summary>
    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string VaultReplica => Assert.ContainsSingle(Directory.GetDirectories(Vault));

    [TestMethod]
    public async Task AScheduledPass_NeverSweepsAPeerWhoseOperatorStatedNoCadence()
    {
        // The drill's rule, for the drill's reason: re-reading all of a
        // replica is a standing cost on somebody else's link, and this
        // service does not put one there by default.
        await using var runtime = await StartAsync(cadenceDays: null);
        await BackUpAsync(runtime);

        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        await PassAsync(runtime, start.AddDays(10));

        Assert.IsNotNull(Row(runtime).LastSuccessAt, "the control: the peer holds the set");
        Assert.IsNull(Row(runtime).SweptAt, "a peer with no stated cadence is never swept");
    }

    [TestMethod]
    public async Task AScheduledPass_SweepsAPeerWithAStatedCadence_ThroughAWholeCircuit()
    {
        ReplicaSweepJob.SegmentBudget = 1;
        await using var runtime = await StartAsync(cadenceDays: 30);
        await BackUpAsync(runtime);
        _harness.WriteSourceFile("docs/second.txt", "a second capture, so the replica spans more blobs");
        await BackUpAsync(runtime);

        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        Assert.IsNotNull(Row(runtime).SweptAt, "the first segment ran in the pass that pushed");

        for (var minute = 1; minute <= 20 && Row(runtime).SweepCompletedAt is null; minute++)
        {
            await PassAsync(runtime, start.AddMinutes(minute));
        }

        var closed = Row(runtime);
        Assert.IsNotNull(closed.SweepCompletedAt, "the peer's circuit is carried on each pass until it closes");
        Assert.AreEqual(DestinationSyncState.InSync, closed.State, closed.LastError);
        Assert.IsFalse(
            runtime.Notices.Unacknowledged.Any(notice => notice.Key.StartsWith("deep-verify", StringComparison.Ordinal)),
            "an intact replica raises nothing");
    }

    [TestMethod]
    public async Task ASweep_FindsRotAtAPeerWhoseBuildTakesNoRepair_AndHoldsThePairFailedThroughASync()
    {
        await using var runtime = await StartAsync(cadenceDays: 30, offeredFeatures: TakesNoRepair);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var (key, victim) = Rot(await PeerReplicaAsync());
        var damaged = await File.ReadAllBytesAsync(victim, Timeout);

        var outcome = await SweepAsync(runtime);

        Assert.AreEqual(1, outcome.Damaged);
        Assert.AreEqual(0, outcome.Repaired, "nothing here can replace an object at a peer that takes no repair");
        CollectionAssert.AreEqual(damaged, await File.ReadAllBytesAsync(victim, Timeout));

        var found = Row(runtime);
        Assert.AreEqual(key, Assert.ContainsSingle(found.DamagedKeys!));
        Assert.AreEqual(DestinationSyncState.Failed, found.State);

        // The notice names the objects and the one remedy there is.
        var notice = DeepVerifyNotice(runtime).Message;
        Assert.Contains("'friend'", notice, StringComparison.Ordinal);
        Assert.Contains("no longer match what was sealed", notice, StringComparison.Ordinal);
        Assert.Contains(key, notice, StringComparison.Ordinal);
        Assert.Contains("sends them again", notice, StringComparison.Ordinal);

        // A push succeeds around the damage and does not unsay it.
        await PassAsync(runtime, DateTimeOffset.Now.AddHours(2));
        Assert.AreEqual(DestinationSyncState.Failed, Row(runtime).State, "the peer still holds what was found damaged");
    }

    [TestMethod]
    public async Task ASweepFindingAtAPeerThatTakesNoRepair_CountsWhatNeedsTheObjects_AndNamesTheCopyHereThatHoldsThemSound()
    {
        // FR-VER-005: damage with a scope a person can act on. Nothing here
        // can replace an object at a peer that takes no repair, so what
        // matters to the person reading is what needs it and whether a copy
        // they can reach is sound — which the vault, here, is. The file is
        // counted in the words and named only behind the set's passphrase
        // (FR-WOR-007, ADR-0089 Amendment 1).
        await using var runtime = await StartAsync(cadenceDays: 30, offeredFeatures: TakesNoRepair, vault: true);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        Rot(await PeerReplicaAsync());

        await SweepAsync(runtime);

        var notice = DeepVerifyNotice(runtime);
        Assert.Contains("1 snapshot(s)", notice.Message, StringComparison.Ordinal);
        Assert.Contains("held sound by destination 'vault'", notice.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("big.bin", notice.Message, StringComparison.Ordinal);
        Assert.IsTrue(notice.Names?.Any(name => name.EndsWith("docs/big.bin", StringComparison.Ordinal)), string.Join(" | ", notice.Names ?? []));
    }

    [TestMethod]
    public async Task ASweepFindingAtAPeer_ThatNoCopyHereHoldsSound_IsHeld_AndSaysSo()
    {
        await using var runtime = await StartAsync(cadenceDays: 30, vault: true);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var (key, _) = Rot(await PeerReplicaAsync());
        var here = PathOf(VaultReplica, key);
        Assert.IsTrue(File.Exists(here), "the vault holds the newest snapshot's blobs");
        var bytes = await File.ReadAllBytesAsync(here, Timeout);
        bytes[bytes.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(here, bytes, Timeout);

        var outcome = await SweepAsync(runtime);

        Assert.AreEqual(0, outcome.Repaired, "with no sound copy here there is nothing to offer the peer");
        Assert.AreEqual(key, Assert.ContainsSingle(Row(runtime).DamagedKeys!));
        var notice = DeepVerifyNotice(runtime).Message;
        Assert.Contains("No other copy of the set here holds them sound", notice, StringComparison.Ordinal);
        Assert.Contains("sends them again", notice, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ASweep_FindsRotAtAPeersReplica_ReplacesItFromACopyHere_AndTheNextSyncFindsThePairInSync()
    {
        // The peer's own check of its copy fails where the rot is, so it takes
        // the vault's copy, proven sound here before it was offered and proven
        // again over the retrieval session where it landed (ADR-0100). The
        // finding still fails the pair, as a local path's does, and its notice
        // stands; the next sync finds nothing held.
        await using var runtime = await StartAsync(cadenceDays: 30, vault: true);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var (key, victim) = Rot(await PeerReplicaAsync());

        var outcome = await SweepAsync(runtime);

        Assert.AreEqual(1, outcome.Damaged);
        Assert.AreEqual(1, outcome.Repaired);
        CollectionAssert.AreEqual(
            await File.ReadAllBytesAsync(PathOf(VaultReplica, key), Timeout),
            await File.ReadAllBytesAsync(victim, Timeout),
            "the peer holds the bytes that were sealed under the key again");
        var found = Row(runtime);
        Assert.IsNull(found.DamagedKeys, "a replacement proven where it landed leaves nothing held");
        Assert.AreEqual(DestinationSyncState.Failed, found.State, "the segment that finds damage records it, repaired or not");

        var notice = DeepVerifyNotice(runtime).Message;
        Assert.Contains("no longer match what was sealed", notice, StringComparison.Ordinal);
        Assert.Contains("replaced from a sound copy (destination 'vault')", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("Ask the owner", notice, StringComparison.Ordinal, "nothing is left for the peer's owner to do");

        await PassAsync(runtime, DateTimeOffset.Now.AddHours(2));
        var synced = Row(runtime);
        Assert.AreEqual(DestinationSyncState.InSync, synced.State, synced.LastError);
        Assert.IsNotNull(DeepVerifyNotice(runtime), "the finding stands until a person acknowledges it");
    }

    [TestMethod]
    public async Task AWellFormedBlobUnderAnotherBlobsKeyAtAPeer_IsNotReplaced_AndIsHeldWithTheRemedy()
    {
        // What the peer's own check cannot see: another blob's bytes, whole
        // and consistent with themselves, under this key. Only the keyed
        // sweep here finds them wrong, and a peer acts on no word but its own
        // check (ADR-0100), so the objects stay held for its owner.
        await using var runtime = await StartAsync(cadenceDays: 30, vault: true);
        await BackUpAsync(runtime);
        WriteRandomSourceFile("docs/other.bin", 200_000);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var replica = await PeerReplicaAsync();
        var blobs = BlobKeys(replica).Where(key => key.StartsWith("blobs/data/", StringComparison.Ordinal)).ToList();
        Assert.IsGreaterThanOrEqualTo(2, blobs.Count, "the control: two data blobs to swap");
        var key = blobs.First(blob => File.Exists(PathOf(VaultReplica, blob)));
        var victim = PathOf(replica, key);
        await File.WriteAllBytesAsync(
            victim, await File.ReadAllBytesAsync(PathOf(replica, blobs.First(blob => blob != key)), Timeout), Timeout);
        var swapped = await File.ReadAllBytesAsync(victim, Timeout);

        var outcome = await SweepAsync(runtime);

        Assert.AreEqual(1, outcome.Damaged);
        Assert.AreEqual(0, outcome.Repaired, "the peer's check finds its copy whole, or of another length");
        CollectionAssert.AreEqual(swapped, await File.ReadAllBytesAsync(victim, Timeout));
        Assert.AreEqual(key, Assert.ContainsSingle(Row(runtime).DamagedKeys!));
        var notice = DeepVerifyNotice(runtime).Message;
        Assert.Contains("would not take a replacement", notice, StringComparison.Ordinal);
        Assert.Contains(key, notice, StringComparison.Ordinal);
        Assert.Contains("sends them again", notice, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DamageAtAPeerNoCopyHereCouldReplace_IsReplacedByASync_OnceACopyHereIsSound()
    {
        // The repair sync's half (ADR-0100): damage held because nothing here
        // was sound when the sweep found it is offered again by each sync of
        // the pair, which is failed and so retried under its back-off.
        await using var runtime = await StartAsync(cadenceDays: 30, vault: true);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var (key, victim) = Rot(await PeerReplicaAsync());
        var here = PathOf(VaultReplica, key);
        var sound = await File.ReadAllBytesAsync(here, Timeout);
        var rotted = (byte[])sound.Clone();
        rotted[rotted.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(here, rotted, Timeout);
        Assert.AreEqual(0, (await SweepAsync(runtime)).Repaired, "the control: nothing here was sound");
        await File.WriteAllBytesAsync(here, sound, Timeout);

        await PassAsync(runtime, DateTimeOffset.Now.AddHours(2));

        CollectionAssert.AreEqual(sound, await File.ReadAllBytesAsync(victim, Timeout));
        var repaired = Row(runtime);
        Assert.IsNull(repaired.DamagedKeys, "the sync that replaced it and proved it where it landed clears it");
        Assert.AreEqual(DestinationSyncState.InSync, repaired.State, repaired.LastError);
    }

    [TestMethod]
    public async Task APeersRepair_DialsNoOtherPeer_ThoughOneHoldsTheBlobSound()
    {
        // ADR-0100 §3: a peer is repaired from the copies this installation
        // reads without dialling a peer. A finding at one peer is no reason to
        // put a session on another's link, and a refusal the first peer's own
        // copy decides would spend that link again on every sync that offered
        // the repair.
        await using var runtime = await StartAsync(cadenceDays: 30, neighbour: true, vault: true);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var (key, victim) = Rot(await PeerReplicaAsync());
        Assert.IsTrue(
            File.Exists(PathOf(await ReplicaAsync(_neighbourState), key)), "the control: the other peer holds the blob");
        var here = PathOf(VaultReplica, key);
        var rotted = await File.ReadAllBytesAsync(here, Timeout);
        rotted[rotted.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(here, rotted, Timeout);
        var damaged = await File.ReadAllBytesAsync(victim, Timeout);

        var outcome = await SweepAsync(runtime);

        Assert.AreEqual(1, outcome.Damaged);
        Assert.AreEqual(0, outcome.Repaired, "the other peer's copy is not one a peer's repair reads");
        CollectionAssert.AreEqual(damaged, await File.ReadAllBytesAsync(victim, Timeout));
        Assert.AreEqual(key, Assert.ContainsSingle(Row(runtime).DamagedKeys!));
    }

    [TestMethod]
    public async Task OnceThePeersOwnerRemovesTheDamagedObject_TheNextSyncSendsItAgain_AndThePairRecovers()
    {
        // The remedy that remains where nothing here can replace the object.
        await using var runtime = await StartAsync(cadenceDays: 30, offeredFeatures: TakesNoRepair, vault: true);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var peerReplica = await PeerReplicaAsync();
        var (key, victim) = Rot(peerReplica);
        await SweepAsync(runtime);
        Assert.IsNotNull(Row(runtime).DamagedKeys, "the control: the damage is on the ledger");

        // The remedy the notice names, done by the peer's owner.
        File.Delete(victim);
        await PassAsync(runtime, DateTimeOffset.Now.AddHours(2));

        var recovered = Row(runtime);
        Assert.IsTrue(File.Exists(victim), "the push sends the removed object again");
        CollectionAssert.AreEqual(
            await File.ReadAllBytesAsync(PathOf(VaultReplica, key), Timeout),
            await File.ReadAllBytesAsync(victim, Timeout),
            "what arrives is the vault's copy");
        Assert.IsNull(recovered.DamagedKeys, "the push that re-sent the object is what clears it");
        Assert.AreEqual(DestinationSyncState.InSync, recovered.State, recovered.LastError);
    }

    [TestMethod]
    public async Task VerifyDestination_APeer_ReadsItsWholeReplicaOverTheRetrievalSession()
    {
        // A person asking is consent for the read, as a restore is: no
        // cadence is needed, and the answer is the local path's answer.
        await using var runtime = await StartAsync(cadenceDays: null);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: true), Timeout),
            out var result);

        Assert.AreEqual(0L, result.Damaged);
        var line = Assert.ContainsSingle(result.Lines);
        Assert.Contains("object(s) confirmed", line, StringComparison.Ordinal);
        Assert.Contains("every stored object has now been checked", line, StringComparison.Ordinal);
        Assert.IsNotNull(Row(runtime).SweepCompletedAt);
    }

    [TestMethod]
    public async Task APeerThatWillNotServeTheSession_IsNotBlamed_SaysSo_AndIsNotDialledEveryPass()
    {
        await using var runtime = await StartAsync(
            cadenceDays: 30,
            offeredFeatures: [.. PeerSessionNegotiation.SupportedFeatures.Where(feature =>
                feature != PeerSessionNegotiation.RetrievalFeature)]);
        await BackUpAsync(runtime);

        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);

        var tried = Row(runtime);
        Assert.AreNotEqual(DestinationSyncState.Failed, tried.State, "a peer that cannot be read has not been found wanting");
        Assert.IsNull(tried.DamagedKeys);
        Assert.IsNotNull(tried.SweptAt, "the attempt is stamped, so the next waits its interval");
        var notice = runtime.Notices.Unacknowledged.SingleOrDefault(entry =>
            entry.Key.StartsWith("deep-verify-unavailable:", StringComparison.Ordinal));
        Assert.IsNotNull(notice, "a cadence that reads nothing must be said, not silently skipped");
        Assert.Contains("'friend'", notice.Message, StringComparison.Ordinal);

        await PassAsync(runtime, start.AddMinutes(2));
        Assert.AreEqual(tried.SweptAt, Row(runtime).SweptAt, "not redialled on every pass");

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: false), Timeout),
            out var result);
        Assert.AreEqual(0L, result.Damaged);
        Assert.Contains("not deeply verifiable", Assert.ContainsSingle(result.Lines), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AScheduledSegmentOfALimitedPeer_ReadsAboutAMinutesWorth_AndAPersonsReadsThrough()
    {
        // As at a local path, and more so: the worker a segment holds is the
        // one every other transfer waits on, and at a peer's limit sixty-four
        // blobs is most of a day.
        WriteRandomSourceFile("docs/large.bin", 8 * 1024 * 1024);
        await using var runtime = await StartAsync(cadenceDays: 30, transferLimit: "64 KiB/s");
        await BackUpAsync(runtime);
        var person = await PersonPassThenSweepAsync(runtime);
        Assert.IsTrue(person.CompletedCircuit, "the control: a person's segment reads the whole small replica");

        var scheduled = await SweepAsync(runtime);

        Assert.IsFalse(scheduled.CompletedCircuit, "a minute at the peer's limit is less than this replica");
        Assert.IsNotNull(scheduled.Cursor);
        Assert.IsLessThan(person.Examined, scheduled.Examined);
        Assert.IsGreaterThanOrEqualTo(1, scheduled.Examined);
    }

    [TestMethod]
    public async Task APeerThatHasGoneAway_IsRecordedUnreachable_KeepsItsCircuit_AndIsNotRedialledEveryPass()
    {
        // Gone between syncs: the pair in sync, nothing owed, its challenge
        // hours off, so no sync will meet the outage for a while. The sweep's
        // own dial meets it instead — refused at the socket, which is not an
        // I/O error — and records it as the fan-out records one: unreachable.
        // So the next pass does not spend the one transfer worker dialling
        // again; the sync's back-off decides when the peer is next tried, and
        // the circuit waits where it stopped.
        WriteRandomSourceFile("docs/large.bin", 8 * 1024 * 1024);
        await using var runtime = await StartAsync(cadenceDays: 30, transferLimit: "64 KiB/s");
        await BackUpAsync(runtime);

        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);
        var open = Row(runtime);
        Assert.IsNotNull(open.SweepCursor, "the control: a minute at the peer's limit leaves the circuit open");
        Assert.AreEqual(DestinationSyncState.InSync, open.State, open.LastError);

        await StopPeerAsync();
        await PassAsync(runtime, start.AddMinutes(1));

        var gone = Row(runtime);
        Assert.AreEqual(DestinationSyncState.Unavailable, gone.State, "an unreached peer is recorded as the fan-out records one");
        Assert.IsNotNull(gone.LastError);
        Assert.AreEqual(open.SweepCursor, gone.SweepCursor, "the circuit resumes where it stopped once the peer is back");
        Assert.AreEqual(0, gone.SweepStalls, "a peer not reached has not stalled a read");
        Assert.IsNull(gone.DamagedKeys);
        Assert.IsFalse(
            runtime.Notices.Unacknowledged.Any(notice => notice.Key.StartsWith("deep-verify-", StringComparison.Ordinal)),
            "unreached is neither a finding, a refusal nor a stall");

        await PassAsync(runtime, start.AddMinutes(2));
        var after = Row(runtime);
        Assert.AreEqual(gone.LastAttemptAt, after.LastAttemptAt, "not dialled again on the next pass");
        Assert.AreEqual(gone.ConsecutiveFailures, after.ConsecutiveFailures);
    }

    [TestMethod]
    public async Task VerifyDestination_APeerThatHasGoneAway_SaysItCouldNotBeRead_AndCountsNothingAgainstIt()
    {
        await using var runtime = await StartAsync(cadenceDays: null);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        await StopPeerAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: true), Timeout),
            out var result);

        Assert.AreEqual(0L, result.Damaged, "a replica that could not be read has not been found damaged");
        var line = Assert.ContainsSingle(result.Lines);
        Assert.Contains("not deeply verifiable now", line, StringComparison.Ordinal);
        Assert.Contains("could not be read", line, StringComparison.Ordinal);
        Assert.AreEqual(
            DestinationSyncState.InSync, Row(runtime).State,
            "a person's read records no outage: whether the peer is there is the sync's to say");
    }

    [TestMethod]
    public async Task VerifyDestination_OneSegmentOfAPeerWithNoCadence_DoesNotPromiseTheSweepResumesIt()
    {
        // Nothing sweeps a peer whose operator stated no cadence, so a
        // person's segment that stops short says what continues it: the next
        // time a person asks.
        ReplicaSweepJob.SegmentBudget = 1;
        await using var runtime = await StartAsync(cadenceDays: null);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: false), Timeout),
            out var result);

        var line = Assert.ContainsSingle(result.Lines);
        Assert.AreEqual(
            $"docs -> friend: {line.Split(' ')[3]} object(s) confirmed — more remain; nothing sweeps this destination "
            + "on a schedule, so the next verify-destination continues",
            line,
            "nothing sweeps a peer with no cadence");
    }

    [TestMethod]
    public async Task VerifyDestination_OneSegmentOfAPeerWithACadence_SaysTheSweepResumesIt()
    {
        // A sync and no pass, so no scheduled segment has read any of it yet.
        ReplicaSweepJob.SegmentBudget = 1;
        await using var runtime = await StartAsync(cadenceDays: 30);
        await BackUpAsync(runtime);
        await SyncAsync(runtime);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: false), Timeout),
            out var result);

        var line = Assert.ContainsSingle(result.Lines);
        Assert.AreEqual(
            $"docs -> friend: {line.Split(' ')[3]} object(s) confirmed — more remain; the sweep resumes next pass", line);
    }

    [TestMethod]
    public async Task VerifyDestination_APeerWithNoCadence_WhoseBlobWillNotRead_DoesNotPromiseTheSweepTriesAgain()
    {
        string? unreadable = null;
        ReplicaSweepJob.ReplicaDecorator = replica => new UnreadableObjectStore(replica, key => key == unreadable);
        await using var runtime = await StartAsync(cadenceDays: null);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        unreadable = BlobKeys(await PeerReplicaAsync())[0];
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: true), Timeout),
            out var result);

        Assert.AreEqual(0L, result.Damaged);
        var line = Assert.ContainsSingle(result.Lines);
        Assert.Contains(unreadable, line, StringComparison.Ordinal);
        Assert.StartsWith("docs -> friend: nothing confirmed — ", line, StringComparison.Ordinal);
        Assert.EndsWith(
            "; nothing sweeps this destination on a schedule, so the next verify-destination tries it again",
            line,
            StringComparison.Ordinal,
            "nothing sweeps a peer with no cadence");
    }

    [TestMethod]
    public async Task VerifyDestination_APeerWithACadence_WhoseBlobWillNotRead_SaysTheSweepTriesAgain()
    {
        string? unreadable = null;
        ReplicaSweepJob.ReplicaDecorator = replica => new UnreadableObjectStore(replica, key => key == unreadable);
        await using var runtime = await StartAsync(cadenceDays: 30);
        await BackUpAsync(runtime);
        await SyncAsync(runtime);
        unreadable = BlobKeys(await PeerReplicaAsync())[0];
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: true), Timeout),
            out var result);

        Assert.AreEqual(0L, result.Damaged);
        var line = Assert.ContainsSingle(result.Lines);
        Assert.Contains(unreadable, line, StringComparison.Ordinal);
        Assert.StartsWith("docs -> friend: nothing confirmed — ", line, StringComparison.Ordinal);
        Assert.EndsWith("; the sweep tries it again after a pause", line, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestination_RotAtAPeerThatTakesNoRepair_SaysWhyTheDamageStandsThere()
    {
        // Damage at a peer stands for want of a sound copy here or because
        // the peer's build takes no repair; at a store, only for the first.
        await using var runtime = await StartAsync(cadenceDays: null, offeredFeatures: TakesNoRepair);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        Rot(await PeerReplicaAsync());
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<VerifyDestinationResult>(
            await handler.ExecuteAsync(new VerifyDestinationCommand(null, "friend", Full: true), Timeout),
            out var result);

        Assert.AreEqual(1L, result.Damaged);
        var line = Assert.ContainsSingle(result.Lines);
        Assert.StartsWith("docs -> friend: 1 damaged object(s) of ", line, StringComparison.Ordinal);
        Assert.Contains(
            " read — 0 replaced from a sound copy, 1 not: no sound copy here, or the peer would not take one",
            line,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task APeerBlobThatWillNotRead_StallsTheCircuitUnderBackOff_AsALocalOneDoes()
    {
        // Across the wire as off a disk: the segment stops at the blob, what
        // it read stands, and the retry waits the sync's back-off instead of
        // redialling the peer on every pass to meet the same blob.
        string? unreadable = null;
        ReplicaSweepJob.ReplicaDecorator = replica => new UnreadableObjectStore(replica, key => key == unreadable);
        await using var runtime = await StartAsync(cadenceDays: 30);
        await BackUpAsync(runtime);
        await SyncAsync(runtime);
        unreadable = BlobKeys(await PeerReplicaAsync())[0];

        var start = DateTimeOffset.Now;
        await PassAsync(runtime, start);

        var stalled = Row(runtime);
        Assert.AreEqual(1, stalled.SweepStalls);
        Assert.AreEqual(unreadable, stalled.SweepStalledOn);
        Assert.AreNotEqual(DestinationSyncState.Failed, stalled.State, "a blob that would not be read has not been found altered");

        await PassAsync(runtime, start.AddMinutes(1));
        Assert.AreEqual(stalled.SweepStalledAt, Row(runtime).SweepStalledAt, "not redialled on the next pass");
    }

    public void Dispose()
    {
        _listener?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _listenerKeypair?.Dispose();
        _neighbour?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _neighbourKeypair?.Dispose();
        _timeout.Dispose();
        _harness.Dispose();

        foreach (var state in new[] { _destinationState, _neighbourState })
        {
            try
            {
                if (Directory.Exists(state))
                {
                    Directory.Delete(state, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best effort: a test directory that will not delete is not a test failure.
            }
        }
    }

    [TestMethod]
    public async Task Status_APeerWhoseOperatorStatedNoCadence_ReportsASweepOnlyAPersonRuns()
    {
        // A peer with no stated cadence is never swept on a schedule (FR-VER-008).
        // Its row says so, rather than reading like a sweep that is overdue.
        await using var runtime = await StartAsync(cadenceDays: null);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);

        var sweep = (await StatusRowAsync(runtime)).DeepSweep;
        Assert.IsNotNull(sweep, "a person can still have a peer read in full, so its row reports the sweep");
        Assert.IsNull(sweep.IntervalDays, "nothing sweeps this peer on a schedule");
        Assert.IsNull(sweep.LastReadAt);
        Assert.IsNull(sweep.CircuitClosedAt);
    }

    [TestMethod]
    public async Task Status_APeerWithAStatedCadence_ReportsThatCadence_AndTheCircuitItClosed()
    {
        await using var runtime = await StartAsync(cadenceDays: 30);
        await BackUpAsync(runtime);
        await PassAsync(runtime, DateTimeOffset.Now);
        Assert.IsNotNull(Row(runtime).SweepCompletedAt, "the control: one segment reads a replica this small whole");

        var sweep = (await StatusRowAsync(runtime)).DeepSweep;
        Assert.IsNotNull(sweep);
        Assert.AreEqual(30, sweep.IntervalDays);
        Assert.AreEqual(Row(runtime).SweepCompletedAt, sweep.CircuitClosedAt);
    }

    /// <summary>The peer's row as the status matrix answers it, through the command handler.</summary>
    private async Task<DestinationStatusDescriptor> StatusRowAsync(ServiceRuntime runtime)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<StatusResult>(await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);
        return status.Sets.Single().Destinations.Single(row => row.Name == "friend");
    }

    private static DestinationSyncRecord Row(ServiceRuntime runtime) =>
        runtime.DestinationSync.Find(runtime.Configuration.BackupSets.Single().Id, "friend")
        ?? throw new AssertFailedException("'friend' has no ledger row");

    private static Notice DeepVerifyNotice(ServiceRuntime runtime) =>
        runtime.Notices.Unacknowledged.SingleOrDefault(notice =>
            notice.Key.StartsWith("deep-verify-failed:", StringComparison.Ordinal))
        ?? throw new AssertFailedException("no deep-verification notice stands");

    private Task<(int Examined, int Damaged, int Repaired, string? Cursor, bool CompletedCircuit)> SweepAsync(
        ServiceRuntime runtime) =>
        ReplicaSweepJob.RunAsync(
            runtime, runtime.Configuration.BackupSets.Single(), "friend",
            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userInitiated: false, Timeout);

    /// <summary>A person's pass reaches the peer unpaced; then a person's segment reads it.</summary>
    private async Task<(int Examined, int Damaged, int Repaired, string? Cursor, bool CompletedCircuit)>
        PersonPassThenSweepAsync(ServiceRuntime runtime)
    {
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout, userInitiated: true);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
        return await ReplicaSweepJob.RunAsync(
            runtime, runtime.Configuration.BackupSets.Single(), "friend",
            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userInitiated: true, Timeout);
    }

    private async Task BackUpAsync(ServiceRuntime runtime)
    {
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    private async Task PassAsync(ServiceRuntime runtime, DateTimeOffset now)
    {
        var pass = await Scheduler.RunPassAsync(runtime, now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
    }

    /// <summary>One sync and no sweep, so a test can choose what the sweep will meet.</summary>
    private async Task SyncAsync(ServiceRuntime runtime)
    {
        var sync = FanOut.Enqueue(
            runtime, runtime.Configuration.BackupSets.Single(), "friend", DateTimeOffset.Now, userInitiated: true);
        Assert.IsNotNull(sync, "nothing else was syncing, so the sync cannot have been coalesced away");
        await sync.WaitAsync(Timeout);
        Assert.AreEqual(DestinationSyncState.InSync, Row(runtime).State, Row(runtime).LastError);
    }

    /// <summary>The peer goes away: its listener closes, so a dial is refused at the socket.</summary>
    private async Task StopPeerAsync()
    {
        await _listener!.DisposeAsync();
        _listener = null;
    }

    /// <summary>The replica's blob keys, in the order a circuit reads them.</summary>
    private static List<string> BlobKeys(string replicaRoot) =>
        [.. Directory.GetFiles(Path.Combine(replicaRoot, "blobs"), "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(replicaRoot, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)];

    private static string PathOf(string root, string key) =>
        Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Flips one byte in the middle of the replica's first data blob.</summary>
    private static (string Key, string Path) Rot(string replicaRoot)
    {
        var victim = Directory
            .GetFiles(Path.Combine(replicaRoot, "blobs", "data"), "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .First();
        var bytes = File.ReadAllBytes(victim);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(victim, bytes);
        return (Path.GetRelativePath(replicaRoot, victim).Replace(Path.DirectorySeparatorChar, '/'), victim);
    }

    private void WriteRandomSourceFile(string relativePath, int length)
    {
        var path = _harness.WriteSourceFile(relativePath, string.Empty);
        var content = new byte[length];
        Random.Shared.NextBytes(content);
        File.WriteAllBytes(path, content);
    }

    private async Task<ServiceRuntime> StartAsync(
        int? cadenceDays, string? transferLimit = null, IReadOnlyList<string>? offeredFeatures = null,
        bool neighbour = false, bool vault = false)
    {
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        _harness.WriteSourceFile("docs/big.bin", new string('b', 300_000));
        var fingerprint = StartPeer(offeredFeatures);
        List<DestinationConfiguration> destinations =
        [
            new DestinationConfiguration
            {
                Id = new string('f', 32), Name = "friend", Kind = DestinationKind.Peer,
                Fingerprint = fingerprint, Endpoint = $"{_listener!.Endpoint.Address}:{_listener.Endpoint.Port}",
                DeepVerifyIntervalDays = cadenceDays, TransferLimit = transferLimit,
            },
        ];
        if (neighbour)
        {
            var theirs = StartNeighbour();
            destinations.Add(new DestinationConfiguration
            {
                Id = new string('e', 32), Name = "neighbour", Kind = DestinationKind.Peer,
                Fingerprint = theirs, Endpoint = $"{_neighbour!.Endpoint.Address}:{_neighbour.Endpoint.Port}",
            });
        }

        if (vault)
        {
            Directory.CreateDirectory(Vault);
            destinations.Add(new DestinationConfiguration
            {
                Id = new string('d', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
            });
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
                    Destinations = [.. destinations.Select(destination => new SetDestinationReference { Ref = destination.Name })],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                PacingClock = _pacing.Clock,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume: the vault is
                // told apart by name.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
                // Every backup walks in full. Tests that write a file and back
                // up again need the second backup to take it, whatever the
                // host's change journal would have said.
                ChangeJournal = null,
            },
            Timeout);
    }

    /// <summary>A paired destination listening on loopback, as the peer suites stand one up.</summary>
    private string StartPeer(IReadOnlyList<string>? offeredFeatures)
    {
        using var sourceKeypair = PeerKeypairStore.Open(_harness.StateDirectory);
        using var destinationKeypair = PeerKeypairStore.Open(_destinationState);

        var destinationGrants = PeerGrantStore.Open(_destinationState);
        destinationGrants.Pin(new PeerGrant(
            sourceKeypair.Identity, "source", PeerRole.StoresHere, PeerTerms.None, PairedAt));
        PeerGrantStore.Open(_harness.StateDirectory).Pin(new PeerGrant(
            destinationKeypair.Identity, "destination", PeerRole.StoresForUs, PeerTerms.None, PairedAt));

        _listenerKeypair = PeerKeypairStore.Open(_destinationState);
        _listener = RemoteServiceListener.Start(
            _listenerKeypair, destinationGrants, new IPEndPoint(IPAddress.Loopback, 0), "fallbackplan-agent/test",
            log: null, replicationStateDirectory: _destinationState, offeredFeatures: offeredFeatures);
        _listener.Bind(new UnusedService());
        return destinationKeypair.Identity.Fingerprint;
    }

    /// <summary>A second paired peer, which holds the set too and is swept on no cadence.</summary>
    private string StartNeighbour()
    {
        using var sourceKeypair = PeerKeypairStore.Open(_harness.StateDirectory);
        using var neighbourKeypair = PeerKeypairStore.Open(_neighbourState);

        var neighbourGrants = PeerGrantStore.Open(_neighbourState);
        neighbourGrants.Pin(new PeerGrant(
            sourceKeypair.Identity, "source", PeerRole.StoresHere, PeerTerms.None, PairedAt));
        PeerGrantStore.Open(_harness.StateDirectory).Pin(new PeerGrant(
            neighbourKeypair.Identity, "neighbour", PeerRole.StoresForUs, PeerTerms.None, PairedAt));

        _neighbourKeypair = PeerKeypairStore.Open(_neighbourState);
        _neighbour = RemoteServiceListener.Start(
            _neighbourKeypair, neighbourGrants, new IPEndPoint(IPAddress.Loopback, 0), "fallbackplan-agent/test",
            log: null, replicationStateDirectory: _neighbourState);
        _neighbour.Bind(new UnusedService());
        return neighbourKeypair.Identity.Fingerprint;
    }

    /// <summary>
    /// The peer's replica directory, waited for: the destination finishes
    /// committing its side after the sender has already returned.
    /// </summary>
    private Task<string> PeerReplicaAsync() => ReplicaAsync(_destinationState);

    private async Task<string> ReplicaAsync(string state)
    {
        var replicas = Path.Combine(state, "replicas");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (true)
        {
            var directories = Directory.Exists(replicas) ? Directory.GetDirectories(replicas) : [];
            if (directories.Length == 1 && Directory.Exists(Path.Combine(directories[0], "blobs", "data")))
            {
                return directories[0];
            }

            Assert.IsTrue(DateTimeOffset.UtcNow < deadline, "the peer never held the set's blobs");
            await Task.Delay(100, Timeout);
        }
    }

    /// <summary>The Bind contract needs a service; the replication path never calls it.</summary>
    private sealed class UnusedService : IFallbackPlanService
    {
        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a replication peer must not reach the command surface");

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a replication peer must not reach the command surface");
    }

    /// <summary>
    /// A clock whose waits complete at once and advance virtual time by what
    /// was asked, so a limited peer's segments cost no wall time.
    /// </summary>
    private sealed class VirtualPacing
    {
        private readonly Lock _gate = new();
        private long _now;

        public VirtualPacing() =>
            Clock = new PacingClock(
                () =>
                {
                    lock (_gate)
                    {
                        return _now;
                    }
                },
                (wait, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    lock (_gate)
                    {
                        _now += wait.Ticks;
                    }

                    return Task.CompletedTask;
                });

        public PacingClock Clock { get; }
    }
}
