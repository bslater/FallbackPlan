using System.Text.RegularExpressions;
using FallbackPlan.Protocol;

namespace FallbackPlan.Protocol.Tests;

/// <summary>
/// Why a receipt filed on this machine cannot be read is one whole sentence
/// for each way it fails (NFR-UX-002, FR-GC-008, ADR-0031 Amendment 63).
/// </summary>
/// <remarks>
/// Each is the problem a receipt report prints for the file, and each was a
/// literal of the protocol project's; each is now a resource of that
/// project's own. A fault's own words, and the kind a misfiled receipt names
/// itself, stay holes. That a broken file is reported rather than skipped is
/// held by <see cref="DeletionReceiptStoreTests"/> and
/// <see cref="ReplicationReceiptStoreTests"/>.
/// </remarks>
[TestClass]
public sealed class FiledReceiptProblemSentencesTests : IDisposable
{
    private readonly string _state =
        Path.Combine(Path.GetTempPath(), "fbp-filed-receipt-problems", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public void BytesThatAreNotAReceipt_SayWhichReceiptTheyAreNot()
    {
        Assert.AreEqual(
            "These bytes are not a deletion receipt (06 §4.2).",
            Assert.ThrowsExactly<PeerProtocolException>(() => DeletionReceipt.Parse(new byte[64])).Message);
        Assert.AreEqual(
            "These bytes are not a replication receipt (03 §3.5).",
            Assert.ThrowsExactly<PeerProtocolException>(() => ReplicationReceipt.Parse(new byte[64])).Message);
    }

    [TestMethod]
    [DataRow("{ not json", "not a receipt envelope: .+")]
    [DataRow("{}", "the envelope is missing the signed bytes, the signature or the signer")]
    [DataRow(
        """{"signed_bytes":"zz","signature":"00","signer_public_key":"00"}""",
        "the envelope's hex does not decode: .+")]
    [DataRow(
        """{"signed_bytes":"00","signature":"00","signer_public_key":"0000"}""",
        "the signer's key is not 32 bytes")]
    public void AnEnvelopeThatWillNotRead_SaysWhy_InOneSentence(string text, string problem)
    {
        var directory = Path.Combine(_state, "receipts", "deletions", "00");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "stray.json"), text);

        var filed = Assert.ContainsSingle(DeletionReceiptStore.Open(_state).List());

        Assert.IsTrue(
            Regex.IsMatch(filed.Problem ?? string.Empty, "^" + problem + "$", RegexOptions.None, TimeSpan.FromSeconds(1)),
            filed.Problem);
    }

    [TestMethod]
    public void AReceiptFiledAmongTheOtherKind_SaysWhichKindItIs()
    {
        using var signer = PeerKeypair.Generate();
        var deletion = Deletion().EncodeForSigning();
        var deletionPath = DeletionReceiptStore.Open(_state).File(
            DeletionReceiptRole.Destination, deletion, signer.Sign(deletion), signer.Identity, null, null);
        var replication = Replication().EncodeForSigning();
        var replicationPath = ReplicationReceiptStore.Open(_state).File(
            DeletionReceiptRole.Destination, replication, signer.Sign(replication), signer.Identity, null, null);
        Misfile(deletionPath, "deletions", "replications");
        Misfile(replicationPath, "replications", "deletions");

        Assert.Contains(
            "a replication receipt filed among the deletion receipts",
            DeletionReceiptStore.Open(_state).List().Select(filed => filed.Problem));
        Assert.Contains(
            "a deletion receipt filed among the replication receipts",
            ReplicationReceiptStore.Open(_state).List().Select(filed => filed.Problem));
    }

    public void Dispose()
    {
        if (Directory.Exists(_state))
        {
            Directory.Delete(_state, recursive: true);
        }
    }

    private static void Misfile(string path, string from, string to)
    {
        var misfiled = path.Replace(
            Path.Combine("receipts", from), Path.Combine("receipts", to), StringComparison.Ordinal);
        Directory.CreateDirectory(Path.GetDirectoryName(misfiled)!);
        File.Copy(path, misfiled);
    }

    private static DeletionReceipt Deletion() => new(
        SessionId: Enumerable.Repeat((byte)0xAB, DeletionReceipt.SessionIdLength).ToArray(),
        RepositoryId: Enumerable.Repeat((byte)0x01, ReplicationOffer.RepositoryIdLength).ToArray(),
        CommanderPublicKey: Enumerable.Repeat((byte)0xC0, PeerIdentity.KeyLength).ToArray(),
        IssuedAtUnixMilliseconds: 1_000,
        FloorGenerations: 0,
        ReclaimPublicKey: ReadOnlyMemory<byte>.Empty,
        PageDigests: [new byte[DeletionReceipt.DigestLength]],
        DeletedCount: 0,
        Deleted: [],
        NotHeld: 0);

    private static ReplicationReceipt Replication() => new(
        SessionId: Enumerable.Repeat((byte)0xCD, ReplicationReceipt.SessionIdLength).ToArray(),
        RepositoryId: Enumerable.Repeat((byte)0x01, ReplicationOffer.RepositoryIdLength).ToArray(),
        CommanderPublicKey: Enumerable.Repeat((byte)0xC0, PeerIdentity.KeyLength).ToArray(),
        IssuedAtUnixMilliseconds: 2_000,
        CommittedCount: 0,
        Committed: [],
        HeldObjects: 0,
        HeldBytes: 0);
}
