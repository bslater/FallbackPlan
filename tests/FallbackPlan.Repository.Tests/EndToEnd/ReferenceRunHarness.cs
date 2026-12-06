using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A snapshot built by hand whose one file lists two reference runs
/// (ADR-0202), for the tests that readers follow them: no writer in this build
/// writes runs. The first run is the file's first segment and 262,143 holes,
/// which is full, and the second is its second segment. The holes are one
/// byte each but the last, which is 32 MiB: twice the shortest hole APFS
/// keeps, so that whether a restore left them as holes shows in what the file
/// allocates on every platform (<c>Domain.Tests/SparseFileTests</c>). The
/// segments are archived as any are, each in a data blob of its own, and the
/// runs are written to a metadata blob of their own, so that damage to either
/// is told apart from damage to the tree and the manifest.
/// </summary>
public abstract class ReferenceRunHarness : ArchiveTestHarness
{
    protected const int Holes = ReferenceRunCodec.MaxPieces - 1;

    /// <summary>The first run's last hole, which APFS keeps.</summary>
    private const int LastHole = 32 * 1024 * 1024;

    /// <summary>The zeroes the file's holes read as, between its two segments.</summary>
    protected const int ZeroBytes = Holes - 1 + LastHole;

    protected static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x5A, 16)];

    private static byte[] Random(int length, byte seed)
    {
        var bytes = new byte[length];
        new System.Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>What the hand-built snapshot is made of, and the file its version restores to.</summary>
    protected sealed record Built(
        SnapshotManifest Snapshot,
        FileVersionManifest Manifest,
        byte[] Content,
        ObjectId Version,
        ObjectId FirstRun,
        ObjectId SecondRun,
        ObjectId FirstSegment,
        ObjectId SecondSegment,
        ArchivedBlob FirstData,
        ArchivedBlob SecondData,
        ArchivedBlob Runs,
        IReadOnlyList<ArchivedBlob> Blobs);

    /// <summary>
    /// Writes the snapshot. <paramref name="writeSecondRun"/> false lists the
    /// second run in the manifest and never writes it;
    /// <paramref name="gapBeforeSecondRun"/> starts the second run a byte
    /// after the first ends, a run sound on its own that does not follow.
    /// <paramref name="repository"/> names the repository the keys are, the
    /// harness's own by default. <paramref name="twoFolders"/> names the
    /// version in two folders of the root, as <c>a/huge.bin</c> and
    /// <c>b/copy.bin</c>, rather than as <c>huge.bin</c> in the root.
    /// <paramref name="snapshots"/> writes that many snapshots holding the
    /// same root tree, the first with <see cref="SnapshotId"/>, each later
    /// one with that id's last byte one higher.
    /// </summary>
    protected async Task<Built> BuildAsync(
        LocalFileSystemObjectStore store,
        RepositoryKeySet keys,
        bool writeSecondRun = true,
        bool gapBeforeSecondRun = false,
        RepositoryId? repository = null,
        bool twoFolders = false,
        int snapshots = 1)
    {
        var repositoryId = repository ?? Repo;
        var first = Random(40_000, 1);
        var second = Random(30_000, 2);
        ArchiveResult firstArchive;
        using (var source = new MemoryStream(first))
        {
            firstArchive = await Archiver(store, keys, repositoryId, firstCounter: 1).ArchiveAsync(source, CancellationToken.None);
        }

        ArchiveResult secondArchive;
        using (var source = new MemoryStream(second))
        {
            secondArchive = await Archiver(store, keys, repositoryId, firstCounter: 100).ArchiveAsync(source, CancellationToken.None);
        }

        var firstSegment = Assert.ContainsSingle(firstArchive.SegmentReferences);
        var secondSegment = Assert.ContainsSingle(secondArchive.SegmentReferences);
        var holesStart = (ulong)first.Length;
        var secondStart = holesStart + ZeroBytes;
        var length = secondStart + (ulong)second.Length;

        var firstRun = new ReferenceRun
        {
            Start = 0,
            Length = secondStart,
            SegmentReferences = [firstSegment],
            SparseExtents =
            [
                .. Enumerable.Range(0, Holes - 1).Select(hole => new SparseExtent(holesStart + (ulong)hole, 1)),
                new SparseExtent(holesStart + Holes - 1, LastHole),
            ],
        };
        var secondRunStart = gapBeforeSecondRun ? secondStart + 1 : secondStart;
        var secondRun = new ReferenceRun
        {
            Start = secondRunStart,
            Length = (ulong)second.Length,
            SegmentReferences = [new SegmentReference((long)secondRunStart, second.Length, secondSegment.ObjectId)],
        };

        using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        whole.AppendData(first);
        whole.AppendData(new byte[ZeroBytes]);
        whole.AppendData(second);

        var builder = new ManifestBuilder(
            repositoryId, Writer, KeyGeneration.Zero, keys, store,
            new MonotonicBlobCounterAllocator(500), SpoolDirectory, BlobWriteProfile.LocalDefault,
            FormatVersions.SealedDataPlane);
        await using (builder.ConfigureAwait(false))
        {
            var firstRunId = await builder.AppendManifestAsync(ObjectType.ReferenceRun, ReferenceRunCodec.Encode(firstRun), CancellationToken.None);
            var secondRunBytes = ReferenceRunCodec.Encode(secondRun);
            var secondRunId = writeSecondRun
                ? await builder.AppendManifestAsync(ObjectType.ReferenceRun, secondRunBytes, CancellationToken.None)
                : DeriveRunId(keys, secondRunBytes);
            await builder.FlushAsync(CancellationToken.None);

            var manifest = new FileVersionManifest
            {
                EntryKind = EntryKind.File,
                Name = "huge.bin"u8.ToArray(),
                NameNormalisation = NameNormalisation.Nfc,
                LogicalLength = length,
                SegmentReferences = [],
                ReferenceRuns = [firstRunId, secondRunId],
                WholeFileHash = whole.GetHashAndReset(),
                SegmentationProfile = SegmentationProfile.FixedV1.Value,
                Metadata = new EntryMetadata { ModifiedAt = 1_722_600_000_000 },
            };
            var version = await builder.AppendManifestAsync(
                ObjectType.FileVersionManifest, FileVersionManifestCodec.Encode(manifest), CancellationToken.None);
            ObjectId tree;
            if (twoFolders)
            {
                var a = await builder.AppendManifestAsync(
                    ObjectType.TreeManifest,
                    TreeManifestCodec.Encode(new TreeManifest { Entries = [new TreeEntry("huge.bin"u8.ToArray(), version, EntryKind.File)] }),
                    CancellationToken.None);
                var b = await builder.AppendManifestAsync(
                    ObjectType.TreeManifest,
                    TreeManifestCodec.Encode(new TreeManifest { Entries = [new TreeEntry("copy.bin"u8.ToArray(), version, EntryKind.File)] }),
                    CancellationToken.None);
                tree = await builder.AppendManifestAsync(
                    ObjectType.TreeManifest,
                    TreeManifestCodec.Encode(new TreeManifest
                    {
                        Entries =
                        [
                            new TreeEntry("a"u8.ToArray(), a, EntryKind.DirectoryPlaceholder),
                            new TreeEntry("b"u8.ToArray(), b, EntryKind.DirectoryPlaceholder),
                        ],
                    }),
                    CancellationToken.None);
            }
            else
            {
                tree = await builder.AppendManifestAsync(
                    ObjectType.TreeManifest,
                    TreeManifestCodec.Encode(new TreeManifest { Entries = [new TreeEntry("huge.bin"u8.ToArray(), version, EntryKind.File)] }),
                    CancellationToken.None);
            }

            await builder.FlushAsync(CancellationToken.None);

            var snapshot = new SnapshotManifest
            {
                SnapshotId = SnapshotId,
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                CaptureStartedAt = 1_722_600_000_000,
                CaptureCompletedAt = 1_722_600_001_000,
                RootTree = tree,
                PolicyManifest = ObjectId.FromBytes(Enumerable.Repeat((byte)9, 32).ToArray()),
                ConsistencyMethod = 1,
                CaptureStatus = 1,
                SourceFilesystem = new SourceFilesystem(true, true, "ext4"),
                PublicationGeneration = 0,
                ClientVersion = "reference-run-harness/1.0",
            };
            await builder.WriteStandaloneSnapshotAsync(
                snapshot, SnapshotManifestCodec.Encode(snapshot, new byte[64]), intentSequence: 601, CancellationToken.None);
            for (var later = 1; later < snapshots; later++)
            {
                byte[] laterId = [.. SnapshotId];
                laterId[^1] += (byte)later;
                var held = snapshot with
                {
                    SnapshotId = laterId,
                    CaptureStartedAt = snapshot.CaptureStartedAt + (ulong)later * 60_000,
                    CaptureCompletedAt = snapshot.CaptureCompletedAt + (ulong)later * 60_000,
                };
                await builder.WriteStandaloneSnapshotAsync(
                    held, SnapshotManifestCodec.Encode(held, new byte[64]), intentSequence: 601 + (ulong)later, CancellationToken.None);
            }

            var firstData = Assert.ContainsSingle(firstArchive.Blobs);
            var secondData = Assert.ContainsSingle(secondArchive.Blobs);
            return new Built(
                snapshot, manifest, [.. first, .. new byte[ZeroBytes], .. second], version, firstRunId, secondRunId, firstSegment.ObjectId, secondSegment.ObjectId,
                firstData, secondData, builder.Blobs[0], [firstData, secondData, .. builder.Blobs]);
        }
    }

    private FileArchiver Archiver(LocalFileSystemObjectStore store, RepositoryKeySet keys, RepositoryId repositoryId, ulong firstCounter) => new(
        SmallBlobPolicy,
        repositoryId,
        Writer,
        KeyGeneration.Zero,
        keys,
        store,
        new MonotonicBlobCounterAllocator(firstCounter),
        SpoolDirectory,
        FormatVersions.SealedDataPlane);

    private static ObjectId DeriveRunId(RepositoryKeySet keys, byte[] encoded)
    {
        using var deriver = new FallbackPlan.Repository.Crypto.ObjectIdDeriver(keys.ContentIdKey);
        return deriver.Derive(ObjectType.ReferenceRun, FallbackPlan.Repository.Crypto.ContentHasher.Hash(encoded));
    }
}
