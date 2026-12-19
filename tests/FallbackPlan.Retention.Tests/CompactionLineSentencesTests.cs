using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// What a retention pass says of compaction is one whole line for each
/// thing it says (NFR-UX-002, ADR-0031 Amendment 56).
/// </summary>
/// <remarks>
/// Each was a literal of the retention project's, a line of the pass's
/// report, with or without apply. Each is now a resource of that project's
/// own, with its numbers written invariantly whatever the process's
/// culture. The lines below the first are indented as the report's
/// sub-lines are. What compaction selects, and why, is held by
/// <see cref="CompactionPolicyTests"/>.
/// </remarks>
[TestClass]
public sealed class CompactionLineSentencesTests
{
    private const long MiB = 1024 * 1024;

    private static readonly CompactionPolicy Policy = new(0.5, 4 * MiB, 256 * MiB);

    private const string Upgrade =
        "compaction would reclaim 8,388,608 byte(s) here, and this set is at format 2: relocating a sealed record "
        + "is a format-3 property, and below it a rewrite needs a content key this service does not hold. "
        + "Run upgrade_set_format to make the next pass able to do it.";

    private static readonly string[] Report =
    [
        "compaction would rewrite: 1 blob(s), reclaiming 20,971,520 byte(s)",
        "  1 blob(s) left whole: below the threshold (50 % dead and 4,194,304 byte(s) reclaimed), "
            + "or past this pass's budget of 268,435,456 byte(s) read",
        "  1 metadata blob(s) left whole: compaction rewrites data blobs only, and the collector condemns a "
            + "metadata blob once nothing in it is live",
    ];

    private static int _next;

    [TestMethod]
    public void WhatARewriteTakes_AndWhatItLeavesWhole_IsOneLineEach()
    {
        var backlog = Backlog();

        SequenceAssert.AreEqual(Report, Policy.Describe(backlog, Policy.SelectCandidates(backlog)));
    }

    [TestMethod]
    public void TheReportsNumbers_AreWrittenInvariantly_WhateverTheCulture()
    {
        var backlog = Backlog();
        var blob = Blob(liveBytes: 8 * MiB, deadBytes: 8 * MiB);
        foreach (var culture in new[] { "de-DE", "fr-FR", "ar-SA" })
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                SequenceAssert.AreEqual(Report, Policy.Describe(backlog, Policy.SelectCandidates(backlog)));
                Assert.AreEqual(
                    Upgrade, Assert.ContainsSingle(Policy.Select(FormatVersions.SealedDataPlane, [blob]).Lines), culture);
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }
    }

    [TestMethod]
    public void ABlobAnotherWriterOutranks_IsLeftWhole_InOneLine()
    {
        var held = Blob(liveBytes: 8 * MiB, deadBytes: 8 * MiB, liveObject: 0x11);
        var heldObject = held.Live[0].ObjectId;

        var selection = Policy.Select(
            FormatVersions.RelocatableRecords, [held], relocationStands: objectId => !objectId.Equals(heldObject));

        Assert.Contains(
            "  1 blob(s) left whole: another writer's entries would outrank the rewrite, and the next pass would undo it",
            selection.Lines);
    }

    [TestMethod]
    public void ASetBelowTheFormatThatRelocates_IsOfferedTheUpgrade_InOneLine()
    {
        var blob = Blob(liveBytes: 8 * MiB, deadBytes: 8 * MiB);

        Assert.AreEqual(Upgrade, Assert.ContainsSingle(Policy.Select(FormatVersions.SealedDataPlane, [blob]).Lines));
    }

    private static CompactableBlob[] Backlog() =>
    [
        Blob(liveBytes: 1024, deadBytes: 20 * MiB),
        Blob(liveBytes: 90 * MiB, deadBytes: 10 * MiB),
        Blob(liveBytes: 8 * MiB, deadBytes: 8 * MiB, "meta"),
    ];

    private static CompactableBlob Blob(long liveBytes, long deadBytes, string blobClass = "data", byte liveObject = 7)
    {
        var n = Interlocked.Increment(ref _next);
        var bytes = new byte[BlobId.Size];
        BitConverter.TryWriteBytes(bytes, n);
        return new CompactableBlob(
            ObjectKey.Parse($"blobs/{blobClass}/abcd/line{n}"),
            BlobId.FromBytes(bytes),
            [new RecordTableEntry(
                ObjectId.FromBytes([.. Enumerable.Repeat(liveObject, 32)]),
                Ordinal: 0,
                PhysicalOffset: 0,
                StoredLength: (uint)liveBytes,
                LogicalLength: (ulong)liveBytes,
                CompressionProfileValue: 0,
                EncryptionProfileValue: 1,
                ObjectType.SegmentRecord)],
            liveBytes,
            deadBytes,
            DeadRecords: 1);
    }
}
