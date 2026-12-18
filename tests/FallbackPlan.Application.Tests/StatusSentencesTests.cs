using FallbackPlan.Domain.Status;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// Why a destination's row reads as it does, and each warning a set's status
/// carries, are one whole sentence or clause for each case (NFR-UX-002,
/// ADR-0031 Amendment 26).
/// </summary>
/// <remarks>
/// The warnings once chose a destination kind's article in code, added whether
/// a copy had ever been proven as a phrase, and named a row's state from a
/// table of words. Each case is now a resource of the application project's
/// own. Which state a set is derived to be in, and which demotion a row
/// carries, are held by <see cref="DestinationStatusTests"/> and the tests of
/// the derivation; the kinds, domains and verification states a row names
/// stay the words of the contract.
/// </remarks>
[TestClass]
public sealed class StatusSentencesTests
{
    private const ulong Now = 100_000_000_000;

    private static readonly IReadOnlyList<string> SetRoot = ["/home/someone/documents"];

    private static readonly DestinationConfiguration Vault = new()
    {
        Id = new string('1', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = "/mnt/vault",
    };

    private static DestinationSyncRecord Row(DestinationSyncState state, ulong? lastSuccessAt = null) => new()
    {
        SetId = new string('a', 32),
        Destination = "vault",
        State = state,
        LastAttemptAt = 1_000,
        LastSuccessAt = lastSuccessAt,
    };

    private static string? DetailOf(DestinationConfiguration? declared, DestinationSyncRecord? record, bool hasSnapshot) =>
        DestinationStatus.Describe(
            "vault", declared, SetRoot, record, lastCompletedAt: 5_000, Now, path => (ulong)path.Length, hasSnapshot)
        .Detail;

    private static DestinationStatusInput Store(
        DestinationSyncState sync = DestinationSyncState.InSync,
        FailureDomain domain = FailureDomain.Independent,
        DestinationKind kind = DestinationKind.S3) => new()
        {
            Name = "cloud",
            Kind = kind,
            Sync = sync,
            Domain = domain,
            VerifiedAt = 1_000,
            VerifiedObjects = 10,
            VerifiedPopulation = 10,
        };

    private static IReadOnlyList<string> WarningsOf(params DestinationStatusInput[] destinations) =>
        StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = 1_000,
            Destinations = destinations,
            DamageFindings = 0,
            RequiredObjectsMissing = false,
        }).Warnings;

    [TestMethod]
    public void EachReasonARowCarries_IsOneClause()
    {
        Assert.AreEqual("no longer declared", DetailOf(null, null, hasSnapshot: true));
        Assert.AreEqual(
            "waiting for the set's first backup — nothing is copied here until one completes",
            DetailOf(Vault, null, hasSnapshot: false));
        Assert.AreEqual(
            "never synced — no sync has been attempted for this destination yet", DetailOf(Vault, null, hasSnapshot: true));
        Assert.AreEqual(
            "owed its full backup — incrementals skip this destination until the seed lands",
            DetailOf(Vault, Row(DestinationSyncState.InSync) with { NeedsFull = true }, hasSnapshot: true));
        Assert.AreEqual(
            "a backup completed after this destination's last sync — it catches up on the next sync pass",
            DetailOf(Vault, Row(DestinationSyncState.InSync, lastSuccessAt: 1_000), hasSnapshot: true));
    }

    [TestMethod]
    public void ASetsOwnWarnings_AreOneSentenceEach()
    {
        var never = StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = null, Destinations = [], DamageFindings = 0, RequiredObjectsMissing = false,
        });
        CollectionAssert.AreEqual(new[] { "No snapshot has ever committed for this set." }, never.Warnings.ToArray());

        var lost = StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = 1_000, Destinations = [Store()], DamageFindings = 0, RequiredObjectsMissing = true,
        });
        CollectionAssert.AreEqual(
            new[] { "Required objects are missing or damaged with no replica able to heal them." }, lost.Warnings.ToArray());

        var damaged = StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = 1_000,
            LatestCaptureStatus = 2,
            Destinations = [Store()],
            DamageFindings = 3,
            RequiredObjectsMissing = false,
        });
        CollectionAssert.AreEqual(
            new[]
            {
                "The latest snapshot is PARTIAL — its error manifest names what was not captured.",
                "3 damage finding(s) are open — run `check`.",
            },
            damaged.Warnings.ToArray());

        CollectionAssert.AreEqual(new[] { "No destination holds this set's data yet." }, WarningsOf().ToArray());
    }

    [TestMethod]
    public void AnOverdueProof_IsOneSentenceForEachKind()
    {
        var expected = new Dictionary<DestinationKind, string>
        {
            [DestinationKind.LocalPath] = "a local-path",
            [DestinationKind.Peer] = "a peer",
            [DestinationKind.S3] = "an s3",
            [DestinationKind.AzureBlob] = "an azure-blob",
            [DestinationKind.Dropbox] = "a dropbox",
        };
        foreach (var kind in Enum.GetValues<DestinationKind>())
        {
            var overdue = Store(kind: kind) with { VerificationAgeDays = 40, VerificationBoundDays = 30 };
            CollectionAssert.AreEqual(
                new[]
                {
                    $"'cloud' was last proven 40 days ago, past the 30-day bound for {expected[kind]} destination — "
                    + "the proof still covers what was sent, but nothing has re-read those bytes since.",
                },
                WarningsOf(overdue).ToArray(),
                kind.ToString());
        }
    }

    [TestMethod]
    public void ADestinationsOwnWarnings_AreOneSentenceEach()
    {
        CollectionAssert.AreEqual(
            new[] { "'cloud' cannot be reached as declared: no endpoint or bucket is declared." },
            WarningsOf(Store() with { AddressDefect = "no endpoint or bucket is declared." }).ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                "'cloud' is in sync but cannot be proven — it was knowingly accepted unverifiable, so it never counts "
                + "as verified and never licenses reclaiming local space.",
            },
            WarningsOf(Store() with { VerifiedAt = null, VerifiedObjects = 0, RequiresVerification = false }).ToArray());
        CollectionAssert.AreEqual(
            new[] { "'cloud' is in sync but its copy is not proven — no challenge has ever succeeded there." },
            WarningsOf(Store() with { VerifiedAt = null, VerifiedObjects = 0 }).ToArray());
        CollectionAssert.AreEqual(
            new[] { "'cloud' is in sync but its copy is not proven for what it was last sent." },
            WarningsOf(Store() with { SyncedSequence = 2, VerifiedSequence = 1 }).ToArray());
        CollectionAssert.AreEqual(
            new[] { "'cloud' shares the source's volume (same-volume) — a safeguard against mistakes, none against losing the drive." },
            WarningsOf(Store(domain: FailureDomain.SameVolume)).ToArray());
        CollectionAssert.AreEqual(
            new[] { "'cloud' is not served yet: a Dropbox destination is not served yet.", "No destination holds this set's data yet." },
            WarningsOf(Store(DestinationSyncState.NotSupported) with { Detail = "a Dropbox destination is not served yet" }).ToArray());
        CollectionAssert.AreEqual(
            new[] { "'cloud' is not served yet: kind not supported.", "No destination holds this set's data yet." },
            WarningsOf(Store(DestinationSyncState.NotSupported)).ToArray());
    }

    [TestMethod]
    public void ARowsState_IsOneSentenceForEachState_WithItsReasonOrWithout()
    {
        CollectionAssert.AreEqual(
            new[] { "'cloud' is behind.", "'cloud' is unreachable.", "'cloud' is failing." },
            WarningsOf(
                Store(DestinationSyncState.Behind),
                Store(DestinationSyncState.Unavailable),
                Store(DestinationSyncState.Failed)).ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                "'cloud' is behind: never synced.",
                "'cloud' is unreachable: the host did not answer.",
                "'cloud' is failing: the disk is full.",
            },
            WarningsOf(
                Store(DestinationSyncState.Behind) with { Detail = "never synced" },
                Store(DestinationSyncState.Unavailable) with { Detail = "the host did not answer" },
                Store(DestinationSyncState.Failed) with { Detail = "the disk is full" }).ToArray());
    }

    [TestMethod]
    public void AHeldPreviousBackup_AndWhereProtectionRests_AreOneSentenceEach()
    {
        var catchingUp = Store(DestinationSyncState.Behind) with { Cause = SyncCause.CatchingUp, LastSuccessAt = 1_000 };
        const string holds =
            "'cloud' holds the previous backup; the newest is still replicating — it catches up on the next sync pass.";
        CollectionAssert.AreEqual(new[] { holds }, WarningsOf(catchingUp).ToArray());
        CollectionAssert.AreEqual(
            new[] { holds }, WarningsOf(catchingUp with { Domain = FailureDomain.SameVolume }).ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                "Protection rests on a second drive in this machine — it survives drive failure, not fire, theft, or "
                + "losing the machine.",
            },
            WarningsOf(Store(domain: FailureDomain.SameMachine)).ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                "Protection rests on same-site destination(s) — a copy at the same site survives losing this machine, "
                + "not losing the site.",
            },
            WarningsOf(Store(domain: FailureDomain.SameSite)).ToArray());
    }
}
