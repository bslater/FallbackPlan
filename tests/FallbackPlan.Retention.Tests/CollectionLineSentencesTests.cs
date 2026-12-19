using System.Globalization;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// What a retention pass says of collection, and why it deletes nothing,
/// is one whole line for each thing it says (NFR-UX-002, FR-GC-005,
/// ADR-0031 Amendment 57).
/// </summary>
/// <remarks>
/// Each was a literal of the retention project's, a line of the pass's
/// report or a veto the report and the log both carry. Each is now a
/// resource of that project's own, with its numbers written invariantly
/// whatever the process's culture. What the planner keeps, holds and
/// condemns, and when a veto stands, is held by the suites that drive a
/// pass, <see cref="EventualListingTests"/> and
/// <see cref="RetentionCycleTests"/> among them.
/// </remarks>
[TestClass]
public sealed class CollectionLineSentencesTests
{
    private static readonly SnapshotFact Kept = new(new string('a', 64), 1_000);
    private static readonly SnapshotFact Waiting = new(new string('b', 64), 2_000);
    private static readonly SnapshotFact Lagging = new(new string('c', 64), 3_000);
    private static readonly SnapshotFact Requested = new(new string('d', 64), 4_000);

    private static readonly string[] Report =
    [
        "protected: 1 snapshot(s)",
        "  keep aaaaaaaaaaaa… — daily 2026-08-11, min-generations",
        "  held bbbbbbbbbbbb… — awaiting offsite, vault",
        "  held cccccccccccc… — awaiting offsite (deferral bound exceeded — needs action)",
        "  held dddddddddddd… — deletion requested, awaiting vault to converge",
        "would delete: 2 snapshot object(s), 1 blob(s)",
        "kept whole for a live minority: 2 blob(s), 3,145,728 dead byte(s) in them",
        "NO DELETION — snapshot object would not decode: snapshots/ab/abcdef",
    ];

    [TestMethod]
    public void WhatAPassWouldDo_IsOneLineEach_InTheOrderAPersonReadsIt()
    {
        SequenceAssert.AreEqual(Report, CollectionPlanner.Describe(Plan(), Held()));
    }

    [TestMethod]
    public void TheReportsNumbers_AreWrittenInvariantly_WhateverTheCulture()
    {
        foreach (var culture in new[] { "de-DE", "fr-FR", "ar-SA" })
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                SequenceAssert.AreEqual(Report, CollectionPlanner.Describe(Plan(), Held()));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }
    }

    [TestMethod]
    public void AStoreWhoseListingsMayLag_VetoesThePass_InOneSentenceForWhatItPromises()
    {
        Assert.AreEqual(
            "the store does not promise that a listing reflects what it holds (listing consistency: eventual), "
                + "and every condemnation in this pass rests on an object's absence from one",
            Assert.ContainsSingle(CollectionPlanner.Vetoes(ListingConsistency.Eventual, [], [], [])));
        Assert.AreEqual(
            "the store does not promise that a listing reflects what it holds (listing consistency: unstated), "
                + "and every condemnation in this pass rests on an object's absence from one",
            Assert.ContainsSingle(CollectionPlanner.Vetoes(ListingConsistency.Unknown, [], [], [])));
        Assert.IsEmpty(CollectionPlanner.Vetoes(ListingConsistency.Strong, [], [], []));
    }

    [TestMethod]
    public void DamageVetoesThePass_InOneLineForEachThingDamaged()
    {
        SequenceAssert.AreEqual(
            [
                "snapshot object would not decode: snapshots/ab/abcdef",
                "protected closure would not walk: tree 0123abcd: object missing",
                "blob would not open: blobs/data/abcd/blob1 — footer did not authenticate",
            ],
            CollectionPlanner.Vetoes(
                ListingConsistency.Strong,
                ["snapshots/ab/abcdef"],
                ["tree 0123abcd: object missing"],
                [new SkippedBlob(ObjectKey.Parse("blobs/data/abcd/blob1"), "footer did not authenticate")]));
    }

    private static CollectionPlan Plan() => new(
        [new SnapshotKeep(Kept, ["daily 2026-08-11", "min-generations"])],
        [ObjectKey.Parse("snapshots/aa/one"), ObjectKey.Parse("snapshots/aa/two")],
        [new DeletableBlob(ObjectKey.Parse("blobs/data/abcd/gone"), Blob(9), Records: 3, TombstoneReason.Unreferenced)],
        [Compactable(1, deadBytes: 1024 * 1024), Compactable(2, deadBytes: 2 * 1024 * 1024)],
        ["snapshot object would not decode: snapshots/ab/abcdef"]);

    private static HeldSnapshot[] Held() =>
    [
        new(Waiting, ["offsite", "vault"], DeferralExceeded: false),
        new(Lagging, ["offsite"], DeferralExceeded: true),
        new(Requested, ["vault"], DeferralExceeded: false) { DeletionPending = true },
    ];

    private static CompactableBlob Compactable(byte n, long deadBytes) => new(
        ObjectKey.Parse($"blobs/data/abcd/kept{n}"), Blob(n), [], LiveBytes: 1024, deadBytes, DeadRecords: 1);

    private static BlobId Blob(byte n)
    {
        var bytes = new byte[BlobId.Size];
        bytes[0] = n;
        return BlobId.FromBytes(bytes);
    }
}
