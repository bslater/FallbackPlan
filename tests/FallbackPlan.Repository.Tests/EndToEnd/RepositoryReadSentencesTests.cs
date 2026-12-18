using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// Why a record will not read and why a file's segments will not assemble are
/// one whole sentence for each case (NFR-UX-002, ADR-0031 Amendment 31).
/// </summary>
/// <remarks>
/// Each was a literal of the repository project's; each is now a resource of
/// its own, with the object, the offsets, the lengths and a read's outcome in
/// holes. When a read or an assembly is refused is held by the reader's and
/// the restore's tests; this class does not establish FR-RST-002.
/// </remarks>
[TestClass]
public sealed class RepositoryReadSentencesTests : ArchiveTestHarness
{
    private static readonly ObjectId Ghost = ObjectId.FromBytes(Enumerable.Repeat((byte)0xEE, 32).ToArray());

    [TestMethod]
    public async Task EachReasonAFileWillNotAssemble_IsOneSentence()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var file = new MemoryStream([.. Enumerable.Range(0, 4_096).Select(at => (byte)at)]);
        var archived = await CreateArchiver(store, keys).ArchiveAsync(file, CancellationToken.None);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var first = archived.SegmentReferences[0];

        Assert.AreEqual(
            $"No loaded blob carries a record for object {Ghost}.",
            (await reader.ReadSegmentAsync(Ghost, CancellationToken.None)).Detail);
        Assert.AreEqual(
            "Segment references must cover the file contiguously; expected offset 0, got 5 (specification 06 §3.2).",
            await FailureOfAsync(reader, [first with { LogicalOffset = 5 }]));
        Assert.AreEqual(
            $"Segment at offset 0: FormatViolation — No loaded blob carries a record for object {Ghost}.",
            await FailureOfAsync(reader, [new SegmentReference(0, first.LogicalLength, Ghost)]));
        Assert.AreEqual(
            $"Segment at offset 0 restored {first.LogicalLength} bytes; the reference declares {first.LogicalLength + 1}.",
            await FailureOfAsync(reader, [first with { LogicalLength = first.LogicalLength + 1 }]));
        Assert.AreEqual(
            "The assembled content does not match the expected whole-file hash; every segment verified individually, so "
            + "the reference list assembles a different file (architecture 08 §3).",
            await FailureOfAsync(reader, archived.SegmentReferences, new byte[32]));
    }

    private static async Task<string?> FailureOfAsync(
        RepositoryReader reader, IReadOnlyList<SegmentReference> references, byte[]? expectedHash = null)
    {
        using var sink = new MemoryStream();
        var result = await reader.RestoreAsync(
            references, sink, expectedHash ?? ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.IsFalse(result.Success);
        return result.FailureDetail;
    }
}
