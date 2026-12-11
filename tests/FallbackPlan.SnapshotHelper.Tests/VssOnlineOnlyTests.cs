using System.Runtime.Versioning;
using System.Text;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// An online-only file met through a shadow copy (ADR-0072 Amendment 13;
/// FR-SNP-016, FR-SNP-009). The file is a placeholder of a sync root the
/// test provides, so it holds none of its bytes: a backup that records it
/// whole read it from its provider, and one that records it whole while its
/// provider served nothing read something other than the file. Read through
/// the shadow copy, the cloud files filter refuses it as on a read-only
/// volume, which the test prints, so the walk opens it where it is declared.
/// </summary>
/// <remarks>
/// Run as <see cref="VssBackupTests"/> are, and alone for their reason and
/// for <see cref="CloudSyncRoot"/>'s.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("windows")]
public sealed class VssOnlineOnlyTests
{
    private const int Length = 10_000;

    [TestMethod]
    [VssCondition]
    public async Task AnOnlineOnlyFileMetThroughAShadowCopy_IsBackedUpWhole_AsItsProviderServesIt_AndIsFreedWhereItWasFetched()
    {
        var folder = VssVolume.NewFolder();
        var cloud = Path.Combine(folder, "cloud");
        Directory.CreateDirectory(cloud);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "a file of the volume's own");
        var content = Filler(Length, 0x5a);
        await using var helper = await VssHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            using (var provider = CloudSyncRoot.Connect(cloud, new() { ["far.txt"] = content }))
            {
                var far = Path.Combine(cloud, "far.txt");
                var live = await EntryAsync(folder, Path.Combine("cloud", "far.txt"));
                Console.WriteLine($"live: {File.GetAttributes(far)}; the walk says online-only {live.OnlineOnly}");
                Assert.IsTrue(live.OnlineOnly, "the live walk meets a placeholder its provider holds");

                // What a read through a shadow copy meets: refused, as on a
                // read-only volume, which is why the walk reads it live.
                var taken = await helper.TakeAsync(folder);
                var through = SnapshotHelperCapture.ReadPath(folder, taken.Root, taken.Base, windows: true);
                Assert.IsNotNull(through, $"{folder} is not beneath {taken.Base}");
                Console.WriteLine($"through the shadow copy: {Describe(Path.Combine(through, "cloud", "far.txt"))}");
                Console.WriteLine($"the provider served {provider.ServedOf("far.txt")} bytes for that read");
                await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);
                provider.Forget();

                var (published, id) = await rig.BackUpAsync(folder, helper.Provider());

                Console.WriteLine(
                    $"failures: {string.Join("; ", published.Failures.Select(Describe))}; not fetched: {published.NotFetched}; "
                    + $"served: {string.Join(", ", provider.Served)}; provider faults: {string.Join("; ", provider.Faults)}; "
                    + $"live now: {File.GetAttributes(far)}");
                Assert.IsEmpty(provider.Faults, string.Join("; ", provider.Faults));
                Assert.IsEmpty(published.ReadLiveBecause, string.Join("; ", published.ReadLiveBecause));
                var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
                Assert.AreEqual((byte)ConsistencyMethod.Vss, snapshot.ConsistencyMethod, "read through the shadow copy");
                Assert.IsEmpty(published.Failures, string.Join("; ", published.Failures.Select(Describe)));
                Assert.AreEqual((ulong)Length, rig.Catalogue.LookupPath(id, "cloud/far.txt")?.LogicalLength);
                Assert.AreEqual(
                    (long)Length, provider.ServedOf("far.txt"),
                    "its provider served it whole: a placeholder online-only holds none of its bytes to read");
                Assert.IsTrue(
                    File.GetAttributes(far).HasFlag(CloudSyncRoot.Unpinned),
                    $"freed where it was fetched: {File.GetAttributes(far)}");
            }
        }
        finally
        {
            // A placeholder left by a provider that failed part way may refuse
            // deletion; what the test found matters more than its folder.
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException exception)
            {
                Console.WriteLine($"left {folder}: {exception.Message}");
            }
        }
    }

    private static async Task<ScanEntry> EntryAsync(string root, string relative)
    {
        await foreach (var scanEvent in new LocalFileSystemSource().ScanAsync(root, new ScanOptions(), CancellationToken.None))
        {
            if (scanEvent is ScanEvent.Leaf leaf && leaf.Entry.RelativePath == relative.Replace('\\', '/'))
            {
                return leaf.Entry;
            }
        }

        Assert.Fail($"the walk of {root} met no {relative}");
        return null!;
    }

    // What opening and reading the file says: its attributes and length, and
    // whether its bytes are the provider's, all zeros, or refused.
    private static string Describe(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            var bytes = File.ReadAllBytes(path);
            var zeros = bytes.All(value => value == 0);
            return $"{attributes}, {bytes.Length} bytes read, {(zeros ? "all zeros" : "not all zeros")}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"{exception.GetType().Name} 0x{exception.HResult:X8}: {exception.Message}";
        }
    }

    private static string Describe(Repository.Format.Manifests.CaptureFailure failure) =>
        $"{string.Join('/', failure.PathComponents.Select(component => Encoding.UTF8.GetString(component.Span)))}: {failure.Reason}, {failure.Detail}";

    private static byte[] Filler(int length, byte seed)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            bytes[i] = (byte)(seed + (i * 31));
        }

        return bytes;
    }
}
