using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Packing;

/// <summary>
/// The C1 acceptance criteria (specification 05 §6; FR-ARCH-011,
/// NFR-REL-001, NFR-REL-005): resume re-emits the spooled sealed bytes
/// verbatim — byte-identical to an uninterrupted run — and <b>any</b> pinned
/// field mismatch, the codec version above all, forces a restart under a
/// fresh salt rather than a resume.
/// </summary>
/// <remarks>
/// The resume point comes from authenticating each spooled record, so the
/// tests below also pin the failures that authentication is what catches: a
/// torn tail, damage inside a structurally valid record, and a spool from
/// another repository. Every one of them restarts, because restart is the
/// safe failure (05 §6.2) and is what keeps an ordinal from being re-used
/// under a salt that already covered it.
/// <para>
/// A blob sealed for its upload to force to disk keeps its checkpoint until it
/// is: a crash before then leaves resumable state that nothing has uploaded,
/// and only bytes already on disk are ever opened for a put.
/// </para>
/// <para>
/// A checkpoint whose spool's envelope never reached the disk restarts the
/// blob, whether the spool is gone, empty or never filled in, so a writer need
/// force nothing to disk as it opens.
/// </para>
/// </remarks>
[TestClass]
public sealed class SpoolCheckpointTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private static readonly byte[] Salt = [.. Enumerable.Repeat((byte)0x5A, 32)];

    private static readonly byte[] ClassKey = [.. Enumerable.Range(100, 32).Select(value => (byte)value)];

    private static readonly SpoolPinnedConfiguration Pinned = new(
        SegmentationProfile.FixedV1.Value,
        64 * 1024,
        0,
        0,
        CompressionProfile.ZstdV1.Value,
        ZstdSegmentCodec.CodecVersion,
        EncryptionProfile.Aes256GcmV1.Value);

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-spool-tests", Guid.NewGuid().ToString("n"));

    private string SpoolDirectory(string name) => Path.Combine(_root, name);

    private static BlobWriter CreateWriter(string directory, SpoolPinnedConfiguration? pinned) =>
        BlobWriter.Create(
            Repo,
            Writer,
            KeyGeneration.Zero,
            BlobClass.Data,
            ClassKey,
            blobCounter: 7,
            EncryptionProfile.Aes256GcmV1,
            BlobWriteProfile.LocalDefault,
            directory,
            FormatVersions.Symmetric,
            Salt,
            pinned);

    private static ResumeResult Resume(string directory, SpoolPinnedConfiguration current) =>
        BlobWriter.TryResume(
            directory,
            Repo,
            Writer,
            KeyGeneration.Zero,
            BlobClass.Data,
            ClassKey,
            EncryptionProfile.Aes256GcmV1,
            BlobWriteProfile.LocalDefault,
            current);

    private static (ObjectId Id, byte[] Payload) Record(int seed)
    {
        var payload = new byte[10_000 + seed];
        new Random(seed).NextBytes(payload);
        var id = ObjectId.FromBytes(SHA256.HashData(payload));
        return (id, payload);
    }

    private static async Task AppendAsync(BlobWriter writer, int seed)
    {
        var (id, payload) = Record(seed);
        await writer.AppendRecordAsync(
            ObjectType.SegmentRecord, id, CompressionProfile.None, (ulong)payload.Length, payload, CancellationToken.None);
    }

    [TestMethod]
    public async Task SpoolResume_TheMerkleCommitment_IsRebuiltByTheWalkAndNotByARereadOfTheSpool()
    {
        // The tree rides the resume hand-over exactly as the digest does
        // (05 §5): a writer that resumed must seal to the same root as one
        // that never stopped, or the commitment a delta publishes would
        // depend on whether the machine happened to crash.
        var directory = SpoolDirectory("merkle-resume");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 11);
        await AppendAsync(writer, 12);
        await writer.AbandonAsync();

        var result = Resume(directory, Pinned);
        Assert.IsInstanceOfType<ResumeResult.Resumed>(result, out var resumed);
        await AppendAsync(resumed.Writer, 13);

        byte[] resumedRoot;
        long resumedLength;
        string spoolPath;
        await using (var sealedBlob = await resumed.Writer.SealAsync(CancellationToken.None))
        {
            resumedRoot = [.. sealedBlob.MerkleRoot];
            resumedLength = sealedBlob.Length;
            spoolPath = Path.Combine(directory, $"blob-{sealedBlob.BlobId}.spool");
            Assert.HasCount(BlobMerkle.RootLength, resumedRoot);

            // The published root is the tree over exactly the digest's
            // preimage — everything before the sixteen-byte locator.
            var bytes = await File.ReadAllBytesAsync(spoolPath, CancellationToken.None);
            Assert.AreEqual(resumedLength, bytes.LongLength);
            CollectionAssert.AreEqual(
                BlobMerkle.Root(bytes.AsSpan(0, bytes.Length - FooterLocator.Length)), resumedRoot);
        }
    }

    [TestMethod]
    public async Task SpoolResume_AfterAnInterruption_ProducesAByteIdenticalSealedBlob()
    {
        // Uninterrupted reference run: five records, sealed.
        var referenceDirectory = SpoolDirectory("reference");
        string referenceBytesPath;
        var reference = CreateWriter(referenceDirectory, Pinned);
        await using (reference.ConfigureAwait(false))
        {
            for (var seed = 0; seed < 5; seed++)
            {
                await AppendAsync(reference, seed);
            }

            var sealedReference = await reference.SealAsync(CancellationToken.None);
            await using (sealedReference.ConfigureAwait(false))
            {
                referenceBytesPath = Path.Combine(_root, "reference.sealed");
                var content = await sealedReference.OpenContentAsync(CancellationToken.None);
                await using (content.ConfigureAwait(false))
                {
                    using var output = File.Create(referenceBytesPath);
                    await content.CopyToAsync(output);
                }
            }
        }

        // Interrupted run: three records, then a crash — handles released,
        // spool and checkpoint left on disk.
        var interruptedDirectory = SpoolDirectory("interrupted");
        var interrupted = CreateWriter(interruptedDirectory, Pinned);
        for (var seed = 0; seed < 3; seed++)
        {
            await AppendAsync(interrupted, seed);
        }

        await interrupted.AbandonAsync();

        // Resume, append the remaining two records, seal.
        var resume = Resume(interruptedDirectory, Pinned);
        Assert.IsInstanceOfType<ResumeResult.Resumed>(resume, out var resumed);

        Assert.AreEqual(3, resumed.Writer.RecordCount);

        await AppendAsync(resumed.Writer, 3);
        await AppendAsync(resumed.Writer, 4);

        var sealedResumed = await resumed.Writer.SealAsync(CancellationToken.None);
        byte[] resumedBytes;
        await using (sealedResumed.ConfigureAwait(false))
        {
            using var memory = new MemoryStream();
            var content = await sealedResumed.OpenContentAsync(CancellationToken.None);
            await using (content.ConfigureAwait(false))
            {
                await content.CopyToAsync(memory);
            }

            resumedBytes = memory.ToArray();
        }

        await resumed.Writer.DisposeAsync();

        // 05 §6.3: byte-identical to the uninterrupted blob — same salt, same
        // records, same ordinals, and the checkpointed bytes re-emitted
        // verbatim rather than recomputed.
        SequenceAssert.AreEqual(await File.ReadAllBytesAsync(referenceBytesPath), resumedBytes);
    }

    [TestMethod]
    public async Task SpoolResume_CodecVersionChanged_RestartsAndDiscardsTheSpool()
    {
        var directory = SpoolDirectory("codec");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 1);
        await writer.AbandonAsync();

        var result = Resume(directory, Pinned with { CodecVersion = "ZstdSharp.Port 9.9.9" });

        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual("codec_version_changed", restart.Reason);
        Assert.IsEmpty(Directory.GetFiles(directory));
    }

    [TestMethod]
    [DataRow("segmentation_profile_changed")]
    [DataRow("segmentation_parameters_changed")]
    [DataRow("compression_profile_changed")]
    public async Task SpoolResume_AnyPinnedFieldChanged_Restarts(string expectedReason)
    {
        var directory = SpoolDirectory(expectedReason);
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 2);
        await writer.AbandonAsync();

        var mutated = expectedReason switch
        {
            "segmentation_profile_changed" => Pinned with { SegmentationProfile = SegmentationProfile.CdcV1.Value },
            "segmentation_parameters_changed" => Pinned with { SegmentationParameter1 = 128 * 1024 },
            "compression_profile_changed" => Pinned with { CompressionProfile = CompressionProfile.None.Value },
            _ => throw new InvalidOperationException(),
        };

        var result = Resume(directory, mutated);

        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual(expectedReason, restart.Reason);
    }

    [TestMethod]
    public async Task SpoolResume_ALargeSpool_IsWalkedWithoutBufferingIt()
    {
        // NFR-PERF-001 and FR-ARCH-002 say memory is bounded by configured
        // concurrency, segment size and blob-buffer limits — "not by file
        // size, file count, version count, or repository size". Resume used
        // to read the whole spool into one array, so the bound it actually
        // honoured was FormatLimits.MaxBlobSize: 512 MiB against an agent
        // budget of 256, reached by nothing more exotic than a crash during
        // a large blob. The walk is sequential and authenticates one record
        // at a time, so it never needed the whole file at once.
        //
        // The assertion is about the SPOOL's size, which is why the records
        // are small and numerous: what must not scale is the bytes, and a
        // bound of one record plus the reader's own buffers is the point.
        const int RecordSize = 64 * 1024;
        const int RecordCount = 64;

        var directory = SpoolDirectory("bounded");
        var writer = CreateWriter(directory, Pinned);
        var payload = new byte[RecordSize];
        for (var seed = 0; seed < RecordCount; seed++)
        {
            new Random(seed).NextBytes(payload);
            await writer.AppendRecordAsync(
                ObjectType.SegmentRecord,
                ObjectId.FromBytes(SHA256.HashData(payload)),
                CompressionProfile.None,
                (ulong)payload.Length,
                payload,
                CancellationToken.None);
        }

        await writer.AbandonAsync();

        var spoolPath = Directory.GetFiles(directory, "*.spool").Single();
        var spoolLength = new FileInfo(spoolPath).Length;
        Assert.IsGreaterThanOrEqualTo(RecordSize * RecordCount, spoolLength);

        // Thread-local allocation, measured across the synchronous resume
        // alone. A buffering walk allocates the spool exactly once, so the
        // failure this catches is unambiguous rather than a tolerance.
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Resume(directory, Pinned);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsInstanceOfType<ResumeResult.Resumed>(result, out var resumed);
        Assert.AreEqual(RecordCount, resumed.Writer.RecordCount);
        await resumed.Writer.AbandonAsync();

        // Generous by an order of magnitude against what a buffering walk
        // costs, and still far under it: the honest bound is one record's
        // ciphertext plus its plaintext plus the reader's buffer, and the
        // slack absorbs the record table and the harness around it.
        var ceiling = spoolLength / 4;
        Assert.IsTrue(
            allocated < ceiling,
            $"resume allocated {allocated} bytes walking a {spoolLength}-byte spool, "
            + $"which is not bounded independently of its length (ceiling {ceiling})");
    }

    [TestMethod]
    public async Task SpoolResume_KeyGenerationChanged_Restarts()
    {
        var directory = SpoolDirectory("generation");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 3);
        await writer.AbandonAsync();

        var result = BlobWriter.TryResume(
            directory, Repo, Writer, new KeyGeneration(1), BlobClass.Data, ClassKey,
            EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, Pinned);

        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual("key_generation_changed", restart.Reason);
    }

    /// <summary>
    /// What a power loss can leave of a spool whose writer forced nothing to
    /// disk as it opened: the checkpoint written, and the envelope before it
    /// gone, empty, or never filled in.
    /// </summary>
    [TestMethod]
    [DataRow("spool_missing")]
    [DataRow("spool_shorter_than_envelope")]
    [DataRow("envelope_unreadable")]
    public async Task SpoolResume_ACheckpointWhoseEnvelopeNeverReachedTheDisk_RestartsTheBlob(string expectedReason)
    {
        var directory = SpoolDirectory("envelope-" + expectedReason);
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 9);
        await writer.AbandonAsync();

        var spoolPath = Directory.GetFiles(directory, "*.spool").Single();
        switch (expectedReason)
        {
            case "spool_missing":
                File.Delete(spoolPath);
                break;
            case "spool_shorter_than_envelope":
                await File.WriteAllBytesAsync(spoolPath, []);
                break;
            default:
                await File.WriteAllBytesAsync(spoolPath, new byte[BlobEnvelope.MaxLength + 4096]);
                break;
        }

        var result = Resume(directory, Pinned);

        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual(expectedReason, restart.Reason);
        Assert.IsEmpty(Directory.GetFiles(directory), "nothing of the blob is left to resume");
    }

    [TestMethod]
    public async Task SpoolResume_TheCheckpointIsTorn_Restarts()
    {
        var directory = SpoolDirectory("torn");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 4);
        await writer.AbandonAsync();

        var checkpointPath = Directory.GetFiles(directory, "*.checkpoint").Single();
        var bytes = await File.ReadAllBytesAsync(checkpointPath);
        bytes[^1] ^= 0x01;
        await File.WriteAllBytesAsync(checkpointPath, bytes);

        var result = Resume(directory, Pinned);

        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual("checkpoint_unreadable", restart.Reason);
    }

    [TestMethod]
    public async Task SpoolResume_TheSpoolTailIsTorn_RestartsAndDiscardsTheSpool()
    {
        var directory = SpoolDirectory("tail");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 5);
        await writer.AbandonAsync();

        // A torn write a crash left behind: bytes past the last whole record
        // that are not themselves a record.
        var spoolPath = Directory.GetFiles(directory, "*.spool").Single();
        using (var spool = new FileStream(spoolPath, FileMode.Append, FileAccess.Write))
        {
            spool.Write(new byte[137]);
        }

        var result = Resume(directory, Pinned);

        // Not truncated and resumed: truncating would return the ordinal the
        // torn bytes already used to the pool, and re-using it under the same
        // salt is the one mistake 05 §6.1 calls catastrophic. Restart draws a
        // fresh salt instead, so nothing is reused.
        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual("spool_tail_unauthenticated", restart.Reason);
        Assert.IsEmpty(Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task SpoolResume_ACiphertextByteIsFlipped_Restarts()
    {
        var directory = SpoolDirectory("flipped");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 6);
        await AppendAsync(writer, 7);
        await writer.AbandonAsync();

        // Damage inside an already-written record, where the framing stays
        // structurally perfect. A walk that trusted a durable watermark could
        // not see this at all; authenticating every record is what does.
        var spoolPath = Directory.GetFiles(directory, "*.spool").Single();
        var bytes = await File.ReadAllBytesAsync(spoolPath);
        bytes[BlobEnvelope.Length + RecordHeader.Length + 16] ^= 0x01;
        await File.WriteAllBytesAsync(spoolPath, bytes);

        var result = Resume(directory, Pinned);

        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual("spool_tail_unauthenticated", restart.Reason);
        Assert.IsEmpty(Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task SpoolResume_TheSpoolBelongsToAnotherRepository_Restarts()
    {
        var directory = SpoolDirectory("foreign");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 8);
        await writer.AbandonAsync();

        // The repository identifier is bound into every record's AAD (04 §4),
        // so it is now checked by the walk rather than carried unverified.
        var result = BlobWriter.TryResume(
            directory,
            RepositoryId.FromBytes(Convert.FromHexString("ffeeddccbbaa99887766554433221100")),
            Writer,
            KeyGeneration.Zero,
            BlobClass.Data,
            ClassKey,
            EncryptionProfile.Aes256GcmV1,
            BlobWriteProfile.LocalDefault,
            Pinned);

        Assert.IsInstanceOfType<ResumeResult.MustRestart>(result, out var restart);
        Assert.AreEqual("spool_tail_unauthenticated", restart.Reason);
    }

    [TestMethod]
    public void SpoolResume_TheSpoolDirectoryIsEmpty_ReportsNoSpool()
    {
        var directory = SpoolDirectory("empty");
        Directory.CreateDirectory(directory);

        Assert.IsInstanceOfType<ResumeResult.NoSpool>(Resume(directory, Pinned));
    }

    [TestMethod]
    public async Task SpoolRestart_ANewBlob_DrawsAFreshSaltAndADifferentKey()
    {
        // Restart is the safe failure precisely because a fresh CSPRNG salt
        // makes the new blob a different key (05 §6.2-§6.3) — ordinals
        // beginning again at zero reuse nothing. Two Create calls without a
        // caller-pinned salt must never share one.
        var firstSalt = await AbandonAndReadSaltAsync("salt-a");
        var secondSalt = await AbandonAndReadSaltAsync("salt-b");

        Assert.AreNotEqual(firstSalt, secondSalt);
    }

    private async Task<byte[]> AbandonAndReadSaltAsync(string name)
    {
        var writer = BlobWriter.Create(
            Repo, Writer, KeyGeneration.Zero, BlobClass.Data, ClassKey, blobCounter: 7,
            EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, SpoolDirectory(name),
            FormatVersions.Symmetric, blobSalt: default, pinned: Pinned);
        await writer.AbandonAsync();

        var spoolPath = Directory.GetFiles(SpoolDirectory(name), "*.spool").Single();
        var envelope = new byte[BlobEnvelope.Length];
        using var stream = File.OpenRead(spoolPath);
        await stream.ReadExactlyAsync(envelope);
        return BlobEnvelope.Parse(envelope).BlobSalt.ToArray();
    }

    /// <inheritdoc />
    [TestMethod]
    public async Task ABlobSealedForItsUpload_KeepsItsCheckpointUntilItIsMadeDurable_AndThenHoldsWhatItSealed()
    {
        var directory = SpoolDirectory("deferred");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 21);
        await AppendAsync(writer, 22);

        await using var sealedBlob = await writer.SealDeferringFlushAsync(CancellationToken.None);
        await writer.DisposeAsync();
        var spoolPath = Path.Combine(directory, $"blob-{sealedBlob.BlobId}.spool");

        // Sealed, and not yet forced to disk: still state a resume may take.
        Assert.IsTrue(File.Exists(SpoolCheckpoint.PathFor(spoolPath)), "the checkpoint before the blob is durable");

        sealedBlob.EnsureDurable();
        Assert.IsFalse(File.Exists(SpoolCheckpoint.PathFor(spoolPath)), "the checkpoint once the blob is durable");

        // What is on disk is the blob its seal described.
        var bytes = await File.ReadAllBytesAsync(spoolPath, CancellationToken.None);
        Assert.AreEqual(sealedBlob.Length, bytes.LongLength);
        CollectionAssert.AreEqual(
            SHA256.HashData(bytes.AsSpan(0, bytes.Length - FooterLocator.Length)), sealedBlob.Digest.ToArray());

        // Made durable again, it does nothing more.
        sealedBlob.EnsureDurable();
        Assert.IsTrue(File.Exists(spoolPath));
    }

    [TestMethod]
    public async Task ABlobSealedForItsUpload_OpenedForAPut_IsMadeDurableFirst()
    {
        var directory = SpoolDirectory("deferred-open");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 31);

        await using var sealedBlob = await writer.SealDeferringFlushAsync(CancellationToken.None);
        await writer.DisposeAsync();
        var spoolPath = Path.Combine(directory, $"blob-{sealedBlob.BlobId}.spool");

        await using (var content = await sealedBlob.OpenContentAsync(CancellationToken.None))
        {
            Assert.IsFalse(File.Exists(SpoolCheckpoint.PathFor(spoolPath)), "a blob opened for a put is durable");
            Assert.AreEqual(sealedBlob.Length, content.Length);
        }
    }

    [TestMethod]
    public async Task ABlobSealedForItsUpload_DisposedBeforeItIsDurable_LeavesNothingToResume()
    {
        var directory = SpoolDirectory("deferred-dropped");
        var writer = CreateWriter(directory, Pinned);
        await AppendAsync(writer, 41);

        var sealedBlob = await writer.SealDeferringFlushAsync(CancellationToken.None);
        await writer.DisposeAsync();
        await sealedBlob.DisposeAsync();

        Assert.IsEmpty(Directory.GetFiles(directory), "neither the spool nor its checkpoint");
        Assert.IsInstanceOfType<ResumeResult.NoSpool>(Resume(directory, Pinned));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
