using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Recovery;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What the recovery tool notes of an item it could not recover, what it
/// says a restore did not apply, and why it refuses a log level it is given,
/// are one whole sentence each (NFR-UX-002, ADR-0031 Amendments 42 and 43).
/// </summary>
/// <remarks>
/// Each was a literal of the recovery project's. Each is now a resource of
/// the recovery project's own, with the path, the blob, the record, the
/// outcome and a reason from elsewhere in holes. An alternate stream's note
/// now sets the reason after a dash, as the others do. What the tool
/// recovers, and which notes it leaves, is held by the recovery tests; this
/// class does not establish FR-RST-002.
/// </remarks>
[TestClass]
public sealed class RecoveryNoteSentencesTests
{
    private static readonly ObjectId Id = ObjectId.FromBytes(Enumerable.Repeat((byte)0xab, 32).ToArray());

    [TestMethod]
    public void EachNoteOfAnItemThatFailed_IsOneSentence()
    {
        var hex = Id.ToString();

        Assert.AreEqual("FAILED docs/a.txt: refused — it is outside the output", Note(RecoveryNoteKind.Refused, reason: "it is outside the output"));
        Assert.AreEqual($"FAILED docs/a.txt: segment {hex} is in no readable blob", Note(RecoveryNoteKind.SegmentMissing, record: Id));
        Assert.AreEqual(
            "FAILED docs/a.txt: segment read AuthenticationFailed — the tag does not verify",
            Note(RecoveryNoteKind.SegmentUnreadable, outcome: Outcome.AuthenticationFailed, detail: "the tag does not verify"));
        Assert.AreEqual("FAILED docs/a.txt: the whole-file hash does not verify (FR-RST-002)", Note(RecoveryNoteKind.HashMismatch));
        Assert.AreEqual(
            "FAILED docs/a.txt: the output would not take it — the disk is full", Note(RecoveryNoteKind.WriteFailed, detail: "the disk is full"));
    }

    [TestMethod]
    public void ARecordThatWillNotRead_IsOneSentence_NamingTheRootTreeWhereThereIsNoPath()
    {
        var hex = Id.ToString();

        Assert.AreEqual($"FAILED <root tree>: metadata record {hex} is in no readable blob", new RecoveryNote(RecoveryNoteKind.RecordMissing, Record: Id).ToString());
        Assert.AreEqual($"FAILED docs: metadata record {hex} is in no readable blob", new RecoveryNote(RecoveryNoteKind.RecordMissing, "docs", Record: Id).ToString());
        Assert.AreEqual(
            "FAILED <root tree>: record read NotHeld — the blob is gone",
            new RecoveryNote(RecoveryNoteKind.RecordUnreadable, Outcome: Outcome.NotHeld, Detail: "the blob is gone").ToString());
    }

    [TestMethod]
    public void EachNoteOfAnItemThatCameBackDifferently_IsOneSentence()
    {
        Assert.AreEqual(
            "blob 'blobs/data/abab/one' skipped: its footer does not verify",
            new RecoveryNote(RecoveryNoteKind.BlobSkipped, Blob: ObjectKey.Parse("blobs/data/abab/one"), Detail: "its footer does not verify").ToString());
        Assert.AreEqual(
            "skipped docs/a.txt: Special materialisation is the full client's job", Note(RecoveryNoteKind.SkippedSpecial, outcome: EntryKind.Special));
        Assert.AreEqual(
            "docs/a.txt: restored as a file of its own, not linked to its group — the output would not make a hard link here",
            Note(RecoveryNoteKind.NotLinked, reason: "the output would not make a hard link here"));
        Assert.AreEqual(
            "docs/a.txt: alternate stream — 'Zone.Identifier' was not written back: alternate data streams are kept only on Windows",
            Note(RecoveryNoteKind.StreamNotWritten, reason: "'Zone.Identifier' was not written back: alternate data streams are kept only on Windows"));
    }

    [TestMethod]
    public void WhatARestoreDidNotApply_IsOneSentence_AndEachAttributesItemsOneLine_SayingHowManyMore()
    {
        var report = new RecoveryRestoreReport(
            4, 0, 0, [], [new RecoveryNotApplied("posix_mode", 3), new RecoveryNotApplied("extended_attributes", 1)])
        {
            NotAppliedTo = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["posix_mode"] = ["docs/a", "docs/b", "docs/c"],
                ["extended_attributes"] = ["docs/d"],
            },
        };

        Assert.AreEqual("metadata not applied: posix_mode to 3 item(s), extended_attributes to 1 item(s)", report.DescribeNotApplied());
        CollectionAssert.AreEqual(
            new[] { "  posix_mode: docs/a, docs/b and 1 more", "  extended_attributes: docs/d" },
            report.DescribeNotAppliedTo(shown: 2).ToArray());
    }

    [TestMethod]
    public void ALogLevelThatIsNone_IsRefusedInOneSentence_NamingTheLevels()
    {
        Assert.IsFalse(ConsoleLogging.TryResolveLevel("loud", out _, out var refusal));
        Assert.AreEqual(
            "--log-level 'loud' is not a log level — the levels are trace, debug, information, warning, error, critical, none.", refusal);
    }

    private static string Note(RecoveryNoteKind kind, ObjectId? record = null, Enum? outcome = null, string? reason = null, string? detail = null) =>
        new RecoveryNote(kind, "docs/a.txt", Record: record, Outcome: outcome, Reason: reason, Detail: detail).ToString();

    private enum Outcome
    {
        NotHeld,
        AuthenticationFailed,
    }
}
