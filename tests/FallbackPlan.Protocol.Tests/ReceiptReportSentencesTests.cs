using System.Globalization;
using FallbackPlan.Protocol;

namespace FallbackPlan.Protocol.Tests;

/// <summary>
/// What a receipt report says of the receipts filed on this machine, beyond
/// a field's name and value, is one whole line for each thing it says
/// (NFR-UX-002, FR-GC-008, ADR-0031 Amendment 61).
/// </summary>
/// <remarks>
/// Each was a literal of the protocol project's, some joined from a clause
/// chosen in code. Each is now a resource of that project's own, with its
/// numbers written invariantly whatever the process's culture. The indent a
/// line takes under its receipt is the report's layout, and stays in code.
/// What a receipt holds and whether it verifies is held by
/// <see cref="DeletionReceiptStoreTests"/> and
/// <see cref="ReplicationReceiptStoreTests"/>.
/// </remarks>
[TestClass]
public sealed class ReceiptReportSentencesTests : IDisposable
{
    private readonly string _state =
        Path.Combine(Path.GetTempPath(), "fbp-receipt-report-tests", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public void NoReceipts_IsOneSentence_ForTheKindAskedFor()
    {
        Assert.AreEqual("no receipts.", Written(kind: null));
        Assert.AreEqual("no deletion receipts.", Written(DeletionReceiptStore.Kind));
        Assert.AreEqual("no replication receipts.", Written(ReplicationReceiptStore.Kind));
    }

    [TestMethod]
    public void ADeletionReceipt_SaysWhatItDeleted_InWholeLines()
    {
        var lines = Report(deletion: Deletion(reclaimKey: false), replication: null);

        Assert.Contains("  issued:      1970-01-01 00:00:01Z   floor: 3 generation(s)   reclaim key: none recorded   pages: 1", lines);
        Assert.Contains("  deleted:     12 object(s), 2 not held", lines);
        Assert.Contains("    ... and 2 more listed", lines);
        Assert.Contains("    ... and 2 more counted but not listed", lines);
    }

    [TestMethod]
    public void ADeletionReceiptUnderAReclaimKey_SaysTheKeyIsInForce()
    {
        var lines = Report(deletion: Deletion(reclaimKey: true), replication: null);

        Assert.Contains("  issued:      1970-01-01 00:00:01Z   floor: 3 generation(s)   reclaim key: in force   pages: 1", lines);
    }

    [TestMethod]
    public void AReplicationReceipt_SaysWhatItCommitted_InWholeLines()
    {
        var lines = Report(deletion: null, replication: Replication());

        Assert.Contains("  committed:   12 object(s) this session; holds 40 object(s), 1048576 bytes", lines);
        Assert.Contains("    ... and 2 more listed", lines);
        Assert.Contains("    ... and 2 more counted but not listed", lines);
    }

    [TestMethod]
    public void TheReportsNumbers_AreWrittenInvariantly_WhateverTheCulture()
    {
        var deletion = Deletion(reclaimKey: false);
        var replication = Replication();
        var expected = Report(deletion, replication);
        foreach (var culture in new[] { "de-DE", "fr-FR" })
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                CollectionAssert.AreEqual(expected, Report(deletion, replication), culture);
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }
    }

    private static string Written(string? kind)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        ReceiptReport.Write(output, [], [], kind);
        return output.ToString().TrimEnd();
    }

    private string[] Report(DeletionReceipt? deletion, ReplicationReceipt? replication)
    {
        using var signer = PeerKeypair.Generate();
        if (deletion is not null && !DeletionReceiptStore.Open(_state).List(null, null).Any())
        {
            var signed = deletion.EncodeForSigning();
            DeletionReceiptStore.Open(_state).File(
                DeletionReceiptRole.Commander, signed, signer.Sign(signed), signer.Identity, "docs", "friend");
        }

        if (replication is not null && !ReplicationReceiptStore.Open(_state).List(null, null).Any())
        {
            var signed = replication.EncodeForSigning();
            ReplicationReceiptStore.Open(_state).File(
                DeletionReceiptRole.Commander, signed, signer.Sign(signed), signer.Identity, "docs", "friend");
        }

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        ReceiptReport.Write(
            output,
            DeletionReceiptStore.Open(_state).List(null, null),
            ReplicationReceiptStore.Open(_state).List(null, null));
        return output.ToString().Split(Environment.NewLine);
    }

    private static DeletionReceipt Deletion(bool reclaimKey) => new(
        SessionId: Enumerable.Repeat((byte)0xAB, DeletionReceipt.SessionIdLength).ToArray(),
        RepositoryId: Enumerable.Repeat((byte)0x01, ReplicationOffer.RepositoryIdLength).ToArray(),
        CommanderPublicKey: Enumerable.Repeat((byte)0xC0, PeerIdentity.KeyLength).ToArray(),
        IssuedAtUnixMilliseconds: 1_000,
        FloorGenerations: 3,
        ReclaimPublicKey: reclaimKey ? Enumerable.Repeat((byte)0xEE, PeerIdentity.KeyLength).ToArray() : ReadOnlyMemory<byte>.Empty,
        PageDigests: [new byte[DeletionReceipt.DigestLength]],
        DeletedCount: 12,
        Deleted: [.. Enumerable.Range(0, 10).Select(n => $"snapshots/aa/bb/gone{n}")],
        NotHeld: 2);

    private static ReplicationReceipt Replication() => new(
        SessionId: Enumerable.Repeat((byte)0xCD, ReplicationReceipt.SessionIdLength).ToArray(),
        RepositoryId: Enumerable.Repeat((byte)0x01, ReplicationOffer.RepositoryIdLength).ToArray(),
        CommanderPublicKey: Enumerable.Repeat((byte)0xC0, PeerIdentity.KeyLength).ToArray(),
        IssuedAtUnixMilliseconds: 2_000,
        CommittedCount: 12,
        Committed: [.. Enumerable.Range(0, 10).Select(n => $"blobs/data/aa/kept{n}")],
        HeldObjects: 40,
        HeldBytes: 1_048_576);

    public void Dispose()
    {
        if (Directory.Exists(_state))
        {
            Directory.Delete(_state, recursive: true);
        }
    }
}
