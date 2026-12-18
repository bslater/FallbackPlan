using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a run behind kept of what it missed, and why a file it read changed
/// under it, are one whole sentence for each case (NFR-UX-002, ADR-0031
/// Amendment 30).
/// </summary>
/// <remarks>
/// What a run behind kept was three literals of the repository project's,
/// which a run's result and its status line take as a reason; a failure's
/// detail is kept in the snapshot's record of what it could not capture.
/// Each is now a resource of the repository project's own, with the counts in
/// the invariant form as before and the platform's own fault in a hole.
/// Which files a run keeps from before, and when a read is said to have
/// changed, are held by the capture tests; this class does not establish
/// FR-SNP-014.
/// </remarks>
[TestClass]
public sealed class RunBehindSentencesTests : ArchiveTestHarness
{
    [TestMethod]
    public void WhatARunBehindKept_IsOneSentence_ForFilesForFoldersAndForBoth()
    {
        Assert.AreEqual(
            "2 online-only file(s) not downloaded keep the version backed up before",
            new NotFetchedFiles(3, 2, "drive.cloud", "the provider timed out").KeptInWords);
        Assert.AreEqual(
            "4 online-only folder(s) not listed keep what was backed up before",
            new NotFetchedFiles(0, 0, "drive.cloud", "the provider timed out", Folders: 5, FoldersKept: 4).KeptInWords);
        Assert.AreEqual(
            "2 online-only file(s) not downloaded keep the version backed up before, and 4 online-only folder(s) not "
            + "listed keep what was backed up before",
            new NotFetchedFiles(3, 2, "drive.cloud", "the provider timed out", Folders: 5, FoldersKept: 4).KeptInWords);
    }

    [TestMethod]
    public async Task AFileThatChangedWhileNoReadCompleted_SaysSo_BeforeTheFaultItsLastReadMet()
    {
        var source = new FakeFileSystemSource();
        var restless = source.AddFile("restless.bin", Deterministic(200_000, 20));
        restless.FailReadAfterBytes = 8 * 1024;
        restless.RevalidationChangesRemaining = 5;

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var published = await new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane).PublishAsync(new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0x44, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "run-behind-sentences/1.0",
            }, CancellationToken.None);

        var failure = Assert.ContainsSingle(published.Failures);
        Assert.AreEqual(CaptureFailureReason.ChangedDuringRead, failure.Reason);
        Assert.StartsWith(
            "The file changed while it was being read and no read completed: ", failure.Detail, StringComparison.Ordinal);
    }

    private static byte[] Deterministic(int length, byte seed)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = (byte)(seed + i * 31);
        }

        return data;
    }
}
