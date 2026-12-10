using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A backup read through a shadow copy, the agent's real client and provider
/// asking the real helper with its VSS mechanism (ADR-0072 Amendment 9;
/// FR-SNP-016, FR-SNP-017). Both walks read the folder beneath the shadow
/// copy's device, so the backup captures a file as it was when the shadow
/// copy was taken, though it changed before the walk, leaves out one made
/// since, records method 2, and releases what it took.
/// </summary>
/// <remarks>
/// It reads as the test's own elevated account. Whether the agent's own
/// account, a service's virtual account, reads through the device is step
/// 5b's question. A walk through a shadow copy names each entry as the live
/// walk does, by the declared volume's identity and the file's own, so a
/// second backup through a fresh shadow copy reads no file left alone and
/// finds one renamed (ADR-0072 Amendment 11; NFR-PERF-003). Run as
/// <see cref="VssVolumeSnapshotTests"/> are, and alone for their reason.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("windows")]
public sealed class VssBackupTests
{
    [TestMethod]
    [VssCondition]
    public async Task ABackupThroughTheHelper_CapturesAFileAsItWasWhenTheShadowCopyWasTaken_AndRecordsMethod2()
    {
        var folder = VssVolume.NewFolder();
        await using var helper = await VssHelper.StartAsync();
        using var rig = new BackupRig();
        string? root = null;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[3_000]);
            var changing = new ThenChanging(helper.Provider(), taken =>
            {
                root = taken.Roots[0].Root.ReadPath;
                File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[4_000]);
                File.WriteAllText(Path.Combine(folder, "made-since.txt"), "after the shadow copy");
            });

            var (published, id) = await rig.BackUpAsync(folder, changing);

            Assert.IsEmpty(published.ReadLiveBecause, string.Join("; ", published.ReadLiveBecause));
            Assert.IsNotNull(root);
            Assert.StartsWith(@"\\?\FallbackPlan-ShadowCopy-", root, StringComparison.Ordinal, "read beneath the shadow copy's name");
            var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
            Assert.AreEqual((byte)ConsistencyMethod.Vss, snapshot.ConsistencyMethod);
            Assert.AreEqual(3_000UL, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "as it was when the shadow copy was taken");
            Assert.IsNull(rig.Catalogue.LookupPath(id, "made-since.txt"));
            Assert.AreEqual(4_000, new FileInfo(Path.Combine(folder, "notes.txt")).Length, "though it is not so now");
            Assert.IsFalse(Directory.Exists(root), $"released as the backup ended: {root}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [VssCondition]
    public async Task AWalkThroughAShadowCopy_NamesEveryEntryAsTheLiveWalkDoes()
    {
        var folder = VssVolume.NewFolder();
        await using var helper = await VssHelper.StartAsync();
        try
        {
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "a file");
            Directory.CreateDirectory(Path.Combine(folder, "docs"));
            File.WriteAllText(Path.Combine(folder, "docs", "plan.txt"), "another");
            var taken = await helper.TakeAsync(folder);
            var through = SnapshotHelperCapture.ReadPath(folder, taken.Root, taken.Base, windows: true);
            Assert.IsNotNull(through, $"{folder} is not beneath {taken.Base}");
            var source = new LocalFileSystemSource();

            var read = await EntriesAsync(source, through, new ScanOptions { DeclaredRoot = folder });
            var live = await EntriesAsync(source, folder, new ScanOptions());
            var unnamed = await EntriesAsync(source, through, new ScanOptions());

            // What the shadow copy itself reports, for the record of what the
            // naming had to do.
            Console.WriteLine(
                $"live device {live["notes.txt"].Identity?.Device:X}, file {live["notes.txt"].Identity?.FileId:X}; "
                + $"the shadow copy's device {unnamed["notes.txt"].Identity?.Device:X}, file {unnamed["notes.txt"].Identity?.FileId:X}");
            SequenceAssert.AreEqual(live.Keys, read.Keys);
            foreach (var (path, entry) in read)
            {
                var expected = live[path];
                Assert.AreEqual(expected.Identity?.Device, entry.Identity?.Device, $"'{path}' names the live volume");
                Assert.AreEqual(expected.Identity?.FileId, entry.Identity?.FileId, $"'{path}' keeps its file's identity");
                Assert.AreEqual(expected.Metadata.ModifiedAt, entry.Metadata.ModifiedAt, $"'{path}' keeps its modification time");
                Assert.AreEqual(string.Join('|', expected.Diagnostics), string.Join('|', entry.Diagnostics), $"'{path}' says what the live walk says of it");
            }

            await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [VssCondition]
    public async Task ASecondBackupThroughAFreshShadowCopy_ReadsNoFileItDidNotChange_AndFindsAFileRenamed()
    {
        var folder = VssVolume.NewFolder();
        await using var helper = await VssHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "docs"));
            File.WriteAllBytes(Path.Combine(folder, "a.bin"), Filler(40_000, 1));
            File.WriteAllBytes(Path.Combine(folder, "b.bin"), Filler(50_000, 2));
            File.WriteAllBytes(Path.Combine(folder, "docs", "c.bin"), Filler(60_000, 3));
            List<string> roots = [];
            void Observe(VolumeSnapshotSet set) => roots.Add(set.Roots[0].Root.ReadPath);

            // The first shadow copy is held until the second is taken, so the
            // two are two shadow copies at once.
            await using (var holding = new HoldingOn(helper.Provider()))
            {
                var (first, firstId) = await rig.BackUpAsync(folder, new ThenChanging(holding, Observe));
                Assert.AreEqual(150_000, first.BytesArchived);

                File.Move(Path.Combine(folder, "b.bin"), Path.Combine(folder, "renamed.bin"));
                var (second, secondId) = await rig.BackUpAsync(folder, new ThenChanging(helper.Provider(), Observe), prior: firstId);

                Assert.AreEqual(
                    (byte)ConsistencyMethod.Vss,
                    rig.Catalogue.EnumerateSnapshots().Single(snapshot => snapshot.SnapshotId.Span.SequenceEqual(secondId)).ConsistencyMethod);
                Assert.AreEqual(3, second.FileCount);
                Assert.AreEqual(2, second.FilesReused, "the two left alone are taken as they were");
                Assert.AreEqual(0, second.BytesArchived, "and the one renamed is found by its identity: no file is read");
                Assert.AreEqual(50_000UL, rig.Catalogue.LookupPath(secondId, "renamed.bin")?.LogicalLength);
            }

            Assert.HasCount(2, roots);
            Assert.AreNotEqual(roots[0], roots[1], "two shadow copies, each read beneath its own name");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Every entry a walk emits, the root's included, by its path relative to the root.</summary>
    private static async Task<Dictionary<string, ScanEntry>> EntriesAsync(LocalFileSystemSource source, string root, ScanOptions options)
    {
        Dictionary<string, ScanEntry> entries = new(StringComparer.Ordinal);
        await foreach (var scanEvent in source.ScanAsync(root, options, CancellationToken.None))
        {
            switch (scanEvent)
            {
                case ScanEvent.EnterDirectory enter:
                    entries[enter.Entry.RelativePath] = enter.Entry;
                    break;
                case ScanEvent.Leaf leaf:
                    entries[leaf.Entry.RelativePath] = leaf.Entry with { ContentHandle = null };
                    break;
                case ScanEvent.Failure failure:
                    Assert.Fail($"{failure.Detail.RelativePath}: {failure.Detail.Detail}");
                    break;
                default:
                    break;
            }
        }

        return entries;
    }

    private static byte[] Filler(int length, byte seed)
    {
        var bytes = new byte[length];
        for (var index = 0; index < length; index++)
        {
            bytes[index] = (byte)((seed * 131) + (index * 31) + (index >> 9));
        }

        return bytes;
    }
}
