using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// Each blob writer takes one append at a time, whoever asks (ADR-0229 §4;
/// NFR-PERF-002). The walk is to archive several small files at once through
/// one session, and append their manifests through one builder. A writer's
/// append assigns the record its ordinal, which is its nonce, and is not
/// re-entrant (ADR-0029 §1), so two files appending at once would race to
/// one ordinal. Here many files go through one session at once, some of one
/// segment and some staged across several, and many manifests through one
/// builder. Every record reads back as its bytes, from blobs that load and
/// verify.
/// </summary>
[TestClass]
public sealed class FilesAtOnceTests : ArchiveTestHarness
{
    private const int Kibibyte = 1024;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ManyFilesArchivedAtOnceThroughOneSession_EachReadsBackAsItsBytes(bool cdc)
    {
        // Mostly a segment or less, appended on the file's own task, and one
        // in eight of several segments, appended by its barrier: both kinds of
        // append meet the others. The blobs are small, so many fill and seal
        // while the files append.
        var policy = (cdc ? CdcPolicy : SmallBlobPolicy) with { Concurrency = 4 };
        var contents = Enumerable.Range(0, 64)
            .Select(at => RandomBytes(at % 8 == 0 ? (3 * 64 * Kibibyte) + at : 1_000 + (at * 397), seed: at))
            .ToList();

        var store = CreateStore();
        using var keys = CreateKeys();
        ArchiveResult[] archived;
        var session = CreateArchiver(store, keys, policy, firstCounter: 1).OpenSession();
        await using (session)
        {
            archived = await Task.WhenAll(contents.Select(content => Task.Run(async () =>
            {
                using var source = new MemoryStream(content, writable: false);
                return await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);
            })));
            await session.FlushAsync(CancellationToken.None);

            Assert.IsGreaterThan(1, session.Blobs.Count, "the files fill several blobs, so seals meet appends");
            Assert.AreEqual(
                archived.Sum(result => result.SegmentReferences.Count),
                session.Blobs.Sum(blob => blob.RecordCount),
                "every segment is one record, and none is lost or written twice");
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        for (var at = 0; at < contents.Count; at++)
        {
            var content = contents[at];
            SequenceAssert.AreEqual(SHA256.HashData(content), [.. archived[at].WholeFileHash]);
            foreach (var reference in archived[at].SegmentReferences)
            {
                var read = await reader.ReadSegmentAsync(reference.ObjectId, CancellationToken.None);
                Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome);
                SequenceAssert.AreEqual(
                    content.AsSpan((int)reference.LogicalOffset, (int)reference.LogicalLength).ToArray(), read.Plaintext);
            }
        }
    }

    [TestMethod]
    public async Task ManyManifestsAppendedAtOnceThroughOneBuilder_EachIsOneRecordInBlobsThatLoad()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        var manifests = Enumerable.Range(0, 200).Select(at => RandomBytes(500 + (at * 37), seed: 1_000 + at)).ToList();

        IReadOnlyList<ArchivedBlob> blobs;
        await using (var builder = new ManifestBuilder(
            Repo, Writer, KeyGeneration.Zero, keys, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory, SmallBlobPolicy.BlobWriteProfile, FormatVersions.SealedDataPlane))
        {
            var ids = await Task.WhenAll(manifests.Select(manifest => Task.Run(async () =>
                await builder.AppendManifestAsync(ObjectType.FileVersionManifest, manifest, CancellationToken.None))));
            await builder.FlushAsync(CancellationToken.None);

            Assert.AreEqual(manifests.Count, ids.Distinct().Count());
            blobs = [.. builder.Blobs];
        }

        Assert.IsGreaterThan(1, blobs.Count, "the manifests fill several blobs, so seals meet appends");
        Assert.AreEqual(manifests.Count, blobs.Sum(blob => blob.RecordCount), "every manifest is one record, and none is lost or written twice");
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        Assert.AreEqual(blobs.Count, await reader.LoadBlobsAsync(CancellationToken.None), "every blob's footer and digest verify");
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
