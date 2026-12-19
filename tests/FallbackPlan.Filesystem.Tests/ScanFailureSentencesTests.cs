using System.Runtime.Versioning;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// What a scan says of an entry it could not capture is one whole sentence
/// for each reason (NFR-UX-002, ADR-0031 Amendment 46).
/// </summary>
/// <remarks>
/// Each was a literal of the local file system project's, kept with the
/// entry's path in the snapshot's list of what is missing and read back to a
/// person as why it is. Each is now a resource of that project's own. A name
/// with no faithful form is read whole by <see cref="LocalScanTests"/>, where
/// the fixture that makes one is.
/// </remarks>
[TestClass]
public sealed class ScanFailureSentencesTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-scan-failure-sentences", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    public async Task AnEntryGoneBetweenItsListingAndItsStat_IsOneSentence()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "a");
        File.WriteAllText(Path.Combine(_root, "b.txt"), "b");

        var failures = new List<ScanFailure>();
        await foreach (var scanEvent in new LocalFileSystemSource().ScanAsync(_root, new ScanOptions(), CancellationToken.None))
        {
            // A folder is listed whole before its first entry is given, so
            // the second is still listed once it is gone.
            if (scanEvent is ScanEvent.Leaf { Entry.RelativePath: "a.txt" })
            {
                File.Delete(Path.Combine(_root, "b.txt"));
            }
            else if (scanEvent is ScanEvent.Failure failure)
            {
                failures.Add(failure.Detail);
            }
        }

        var gone = Assert.ContainsSingle(failures);
        Assert.AreEqual("b.txt", gone.RelativePath);
        Assert.AreEqual(CaptureFailureReason.NotFound, gone.Reason);
        Assert.AreEqual("The entry vanished between listing and stat.", gone.Detail);
    }

    [TestMethod]
    [UnprivilegedPlatformCondition(TestPlatforms.Posix, "the walk opens through a folder's descriptor only on POSIX, and denial is expressed here with chmod")]
    [PlatformTrait(TestPlatforms.Posix)]
    [UnsupportedOSPlatform("windows")]
    public async Task AFileOrAFolderThatWillNotOpen_IsOneSentenceEach()
    {
        var file = Path.Combine(_root, "file.txt");
        File.WriteAllText(file, "x");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "folder")).FullName;
        File.SetUnixFileMode(file, UnixFileMode.None);
        File.SetUnixFileMode(folder, UnixFileMode.None);

        try
        {
            var failures = new Dictionary<string, ScanFailure>(StringComparer.Ordinal);
            await foreach (var scanEvent in new LocalFileSystemSource().ScanAsync(_root, new ScanOptions(), CancellationToken.None))
            {
                if (scanEvent is ScanEvent.Failure failure)
                {
                    failures.Add(failure.Detail.RelativePath, failure.Detail);
                }
            }

            Assert.HasCount(2, failures);
            Assert.AreEqual(CaptureFailureReason.Permission, failures["file.txt"].Reason);
            Assert.AreEqual("The file could not be opened without following a link.", failures["file.txt"].Detail);
            Assert.AreEqual(CaptureFailureReason.Permission, failures["folder"].Reason);
            Assert.AreEqual("The directory could not be opened without following a link.", failures["folder"].Detail);
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }
}
