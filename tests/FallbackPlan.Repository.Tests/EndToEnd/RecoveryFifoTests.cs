using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Recovery;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The recovery tool makes a FIFO again where the platform makes one, as the
/// executor does (FR-RST-004; ADR-0026 §4 and its 2026-12 amendments): it
/// replaces a file or a link at its name as a link does (ADR-0155), is given
/// its captured mode and times by path and never opened, and is counted
/// restored. Its flags, which the platform sets only through a descriptor,
/// are noted as not given. A socket and a device stay skipped with a note,
/// and so does a FIFO on a platform that makes none. The restored entry is
/// read back by the product's own scanner, which is what says a FIFO is a
/// FIFO.
/// </summary>
/// <remarks>
/// A folder at a FIFO's name fails that entry alone (FR-RST-005). Where the
/// output's volume takes a FIFO's name and a file's the tool restored for
/// one, the FIFO is refused naming the file, which keeps its content
/// (ADR-0170 Amendment 4); only a volume that folds names, as macOS's does
/// by default, can show that.
/// </remarks>
[TestClass]
public sealed class RecoveryFifoTests : IDisposable
{
    /// <summary><c>rw-r-----</c>: a FIFO its owner writes and its group reads.</summary>
    private const uint CapturedMode = 0x1A0;

    /// <summary>When the FIFO was modified: 2024-07-22.</summary>
    private const ulong CapturedModifiedAt = 1_721_606_400_000;

    private const string PassphraseText = "recovery-fifos-passphrase!!";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-recovery-fifos", Guid.NewGuid().ToString("n"));

    public RecoveryFifoTests() => Directory.CreateDirectory(_root);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task RecoveryRestore_AFifo_IsMadeAgain_WithItsModeAndTime_AndCountedRestored()
    {
        var output = Path.Combine(_root, "restored");

        var report = await RestoreIntoAsync(Source(), output);

        Assert.AreEqual((2, 0, 0), (report.Restored, report.Failed, report.Skipped));
        Assert.IsEmpty(report.Notes);
        Assert.IsEmpty(report.NotApplied);
        var made = await ScanOneAsync(Path.Combine(output, "data"), "pipe");
        Assert.AreEqual(ScanEntryKind.Special, made.Kind);
        Assert.Contains(SpecialFiles.FifoDiagnostic, made.Diagnostics);
        Assert.AreEqual(CapturedMode, made.Metadata.PosixMode!.Value & 0xFFF);
        Assert.AreEqual(CapturedModifiedAt, made.Metadata.ModifiedAt);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task RecoveryRestore_AFileStandingAtAFifosName_IsReplacedByTheFifo()
    {
        var output = Directory.CreateDirectory(Path.Combine(_root, "restored", "data")).Parent!.FullName;
        File.WriteAllBytes(Path.Combine(output, "data", "pipe"), [9, 9]);

        var report = await RestoreIntoAsync(Source(), output);

        Assert.AreEqual((2, 0, 0), (report.Restored, report.Failed, report.Skipped));
        Assert.AreEqual(ScanEntryKind.Special, (await ScanOneAsync(Path.Combine(output, "data"), "pipe")).Kind);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task RecoveryRestore_AFolderStandingAtAFifosName_FailsThatEntryAlone_AndIsLeftAsItWas()
    {
        var output = Path.Combine(_root, "restored");
        var kept = Path.Combine(Directory.CreateDirectory(Path.Combine(output, "data", "pipe")).FullName, "kept.txt");
        File.WriteAllBytes(kept, [8]);

        var report = await RestoreIntoAsync(Source(), output);

        Assert.AreEqual((1, 1, 0), (report.Restored, report.Failed, report.Skipped));
        var note = Assert.ContainsSingle(report.Notes);
        Assert.AreEqual((RecoveryNoteKind.WriteFailed, "data/pipe"), (note.Kind, note.Path));
        CollectionAssert.AreEqual(new byte[] { 8 }, File.ReadAllBytes(kept));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(output, "data", "plain.bin")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task RecoveryRestore_AFifoWhoseCaptureNamesFlags_IsMade_AndTheFlagsAreNotedAsNotGiven()
    {
        var output = Path.Combine(_root, "restored");

        var report = await RestoreIntoAsync(Source([SpecialFiles.FifoDiagnostic, "file-flags: no-dump"]), output);

        Assert.AreEqual((2, 0, 0), (report.Restored, report.Failed, report.Skipped));
        var note = Assert.ContainsSingle(report.Notes);
        Assert.AreEqual((RecoveryNoteKind.FlagsNotApplied, "data/pipe"), (note.Kind, note.Path));
        Assert.AreEqual(ScanEntryKind.Special, (await ScanOneAsync(Path.Combine(output, "data"), "pipe")).Kind);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task RecoveryRestore_AFifosOwner_WhomNoAccountHereNames_IsCountedAndNamedInWhatDidNotLand()
    {
        var source = Source(metadata: new EntryMetadata
        {
            ModifiedAt = CapturedModifiedAt, PosixMode = CapturedMode, OwnerName = "fallbackplan-no-such-user",
        });
        var output = Path.Combine(_root, "restored");

        var report = await RestoreIntoAsync(source, output);

        Assert.AreEqual((2, 0, 0), (report.Restored, report.Failed, report.Skipped));
        Assert.AreEqual(1, report.NotApplied.Single(entry => entry.Attribute == "owner").Items);
        Assert.AreEqual("data/pipe", Assert.ContainsSingle(report.NotAppliedTo["owner"]));
        Assert.AreEqual(CapturedMode, (await ScanOneAsync(Path.Combine(output, "data"), "pipe")).Metadata.PosixMode!.Value & 0xFFF);
    }

    [TestMethod]
    [DataRow("special-kind: socket", DisplayName = "socket")]
    [DataRow("special-kind: chardev", DisplayName = "character device")]
    [DataRow("special-kind: blockdev", DisplayName = "block device")]
    public async Task RecoveryRestore_ASocketOrADevice_IsStillSkippedWithANote(string kind)
    {
        var output = Path.Combine(_root, "restored");

        var report = await RestoreIntoAsync(Source([kind]), output);

        Assert.AreEqual((1, 0, 1), (report.Restored, report.Failed, report.Skipped));
        var note = Assert.ContainsSingle(report.Notes);
        Assert.AreEqual((RecoveryNoteKind.SkippedSpecial, "data/pipe"), (note.Kind, note.Path));
        Assert.IsFalse(Path.Exists(Path.Combine(output, "data", "pipe")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows makes no FIFO")]
    [PlatformTrait(TestPlatforms.Windows)]
    public async Task RecoveryRestore_OnWindows_AFifo_IsSkippedWithANote()
    {
        Assert.IsFalse(SpecialFiles.CanMakeFifos);
        var output = Path.Combine(_root, "restored");

        var report = await RestoreIntoAsync(Source(), output);

        Assert.AreEqual((1, 0, 1), (report.Restored, report.Failed, report.Skipped));
        var note = Assert.ContainsSingle(report.Notes);
        Assert.AreEqual((RecoveryNoteKind.SkippedSpecial, "data/pipe"), (note.Kind, note.Path));
        Assert.IsFalse(Path.Exists(Path.Combine(output, "data", "pipe")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task RecoveryRestore_AFifoTheVolumeTakesForAFileTheToolRestored_IsRefusedNamingIt_AndTheFileKeepsItsContent()
    {
        // The file's name sorts first, so it lands first.
        var source = Source();
        source.AddFile("data/Pipe", [5, 5, 5]);
        var output = Path.Combine(_root, "restored");

        var report = await RestoreIntoAsync(source, output);

        // Judged by the volume the tool wrote to, which is the test's own.
        if (!VolumeFoldsCase())
        {
            Assert.AreEqual((3, 0, 0), (report.Restored, report.Failed, report.Skipped));
            Assert.IsEmpty(report.Notes);
            Assert.AreEqual(ScanEntryKind.Special, (await ScanOneAsync(Path.Combine(output, "data"), "pipe")).Kind);
        }
        else
        {
            Assert.AreEqual((2, 1, 0), (report.Restored, report.Failed, report.Skipped));
            var note = Assert.ContainsSingle(report.Notes);
            Assert.AreEqual((RecoveryNoteKind.Refused, "data/pipe"), (note.Kind, note.Path));
            Assert.AreEqual("the output takes this name and data/Pipe for one, and the tool restored data/Pipe there", note.Reason);
        }

        CollectionAssert.AreEqual(new byte[] { 5, 5, 5 }, File.ReadAllBytes(Path.Combine(output, "data", "Pipe")));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A scratch directory that will not delete is not a test failure.
        }
    }

    /// <summary>A FIFO, or the special file <paramref name="diagnostics"/> name, beside a plain file.</summary>
    private static FakeFileSystemSource Source(IReadOnlyList<string>? diagnostics = null, EntryMetadata? metadata = null)
    {
        var source = new FakeFileSystemSource();
        source.AddNode(new FakeFileSystemSource.Node
        {
            RelativePath = "data/pipe",
            Kind = ScanEntryKind.Special,
            Diagnostics = diagnostics ?? [SpecialFiles.FifoDiagnostic],
            Metadata = metadata ?? new EntryMetadata { ModifiedAt = CapturedModifiedAt, PosixMode = CapturedMode },
        });
        source.AddFile("data/plain.bin", [1, 2, 3, 4]);
        return source;
    }

    /// <summary>What the product's scanner reads of one entry in a folder, without opening it.</summary>
    private static async Task<ScanEntry> ScanOneAsync(string folder, string name)
    {
        await foreach (var scanned in new LocalFileSystemSource().ScanAsync(folder, new ScanOptions(), CancellationToken.None))
        {
            if (scanned is ScanEvent.Leaf leaf && leaf.Entry.RelativePath == name)
            {
                return leaf.Entry;
            }
        }

        throw new AssertFailedException($"{name} was not found in {folder}");
    }

    /// <summary>Whether this test's volume finds a file written in one case when asked for in another.</summary>
    private bool VolumeFoldsCase()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, $"folds-{Guid.NewGuid():N}")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "Probe.txt"), []);
        return File.Exists(Path.Combine(folder, "probe.txt"));
    }

    /// <summary>
    /// Backs <paramref name="source"/> up into a repository made from the
    /// passphrase, then restores its one snapshot into
    /// <paramref name="output"/> with the recovery session alone.
    /// </summary>
    private async Task<RecoveryRestoreReport> RestoreIntoAsync(FakeFileSystemSource source, string output)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "repo-" + Guid.NewGuid().ToString("n")));
        using (var passphrase = Passphrase.Create(PassphraseText))
        {
            var (repository, authority) = await RepositoryLifecycle.CreateFromPassphraseAsync(
                store, passphrase, RepositoryCreationSettings.Default,
                createdAtUnixMilliseconds: 1_722_600_000_000, CancellationToken.None);
            using var _repository = repository;
            using var _authority = authority;

            var spool = Directory.CreateDirectory(Path.Combine(_root, "spool-" + Guid.NewGuid().ToString("n"))).FullName;
            await new PublicationOrchestrator(
                    CapturePolicy.Default with { SegmentSize = SegmentSize.Create(64 * 1024) },
                    repository.RepositoryId,
                    WriterId.FromBytes(Enumerable.Repeat((byte)0xA1, 16).ToArray()),
                    repository.CurrentDataGeneration,
                    repository.Keys,
                    repository.Credential,
                    store,
                    new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                    spool,
                    FormatVersions.SealedDataPlane)
                .PublishAsync(
                    new SnapshotJob
                    {
                        Source = source,
                        Roots = [new ScanRoot("/")],
                        DeviceId = Enumerable.Repeat((byte)0x23, 16).ToArray(),
                        BackupSetId = Enumerable.Repeat((byte)0x34, 16).ToArray(),
                        SnapshotId = Enumerable.Repeat((byte)0x69, 16).ToArray(),
                        NowUnixMilliseconds = 1_722_600_000_001,
                        DeclaredMaxDurationMs = 3_600_000,
                        ExpiryGeneration = 5,
                        ClientVersion = "recovery-fifos/1.0",
                    },
                    CancellationToken.None);
        }

        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(open, store, CancellationToken.None);
        await session.LoadBlobsAsync(CancellationToken.None);
        var snapshot = Assert.ContainsSingle(await session.ListSnapshotsAsync(CancellationToken.None));
        return await session.RestoreTreeAsync(snapshot.Manifest.RootTree, output, CancellationToken.None);
    }
}
