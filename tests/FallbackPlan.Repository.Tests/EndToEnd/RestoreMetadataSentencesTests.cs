using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Restore;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a restore plan says a target cannot keep of captured metadata, and how
/// many files, folders and symlinks each line covers, are one whole sentence
/// or phrase for each case (NFR-UX-002, ADR-0031 Amendment 29).
/// </summary>
/// <remarks>
/// A line's count was joined from its parts with "and" in the code, a line's
/// reason was a phrase set in the middle of a sentence, and two lines added a
/// clause where it held. Each is now a resource of the restore project's own.
/// Which metadata a target keeps, and which items each line counts, are held
/// by the restore metadata tests; this class does not establish FR-RST-003.
/// </remarks>
[TestClass]
public sealed class RestoreMetadataSentencesTests
{
    private static RestoreTargetProfile Bare => new()
    {
        CaseSensitive = true,
        SupportsPosixMetadata = false,
        SupportsSymlinks = true,
    };

    [TestMethod]
    public void ALinesCount_IsOneWholePhrase_ForEachMixOfFilesFoldersAndSymlinks()
    {
        Assert.AreEqual("2 file(s)", CountOf(EntryKind.File, EntryKind.File));
        Assert.AreEqual("1 folder(s)", CountOf(EntryKind.DirectoryPlaceholder));
        Assert.AreEqual("1 symlink(s)", CountOf(EntryKind.Symlink));
        Assert.AreEqual("1 file(s) and 2 folder(s)", CountOf(EntryKind.File, EntryKind.DirectoryPlaceholder, EntryKind.DirectoryPlaceholder));
        Assert.AreEqual("1 file(s) and 2 symlink(s)", CountOf(EntryKind.File, EntryKind.Symlink, EntryKind.Symlink));
        Assert.AreEqual("2 folder(s) and 1 symlink(s)", CountOf(EntryKind.DirectoryPlaceholder, EntryKind.DirectoryPlaceholder, EntryKind.Symlink));
        Assert.AreEqual(
            "3 file(s), 2 folder(s) and 1 symlink(s)",
            CountOf(
                EntryKind.File, EntryKind.File, EntryKind.File,
                EntryKind.DirectoryPlaceholder, EntryKind.DirectoryPlaceholder, EntryKind.Symlink));

        static string CountOf(params EntryKind[] kinds)
        {
            const string Before = "Creation times captured on ";
            var line = LineOf(Bare, "creation-times", [.. kinds.Select(kind => (kind, new RestoreItemFacts(kind, 0, CapturedMetadata.CreatedAt)))]);
            Assert.StartsWith(Before, line, StringComparison.Ordinal);
            return line[Before.Length..line.IndexOf(" will not be applied", StringComparison.Ordinal)];
        }
    }

    [TestMethod]
    public void EachLineOfWhatATargetCannotKeep_IsOneSentence()
    {
        var file = new RestoreItemFacts(EntryKind.File, 0, CapturedMetadata.None);

        Assert.AreEqual(
            "Creation times captured on 1 file(s) will not be applied; this target cannot set them.",
            LineOf(Bare, "creation-times", (EntryKind.File, file with { Captured = CapturedMetadata.CreatedAt })));
        Assert.AreEqual(
            "Security descriptors captured on 1 file(s) will not be applied; they will take the permissions of the folder "
            + "they land in.",
            LineOf(Bare, "security-descriptors", (EntryKind.File, file with { Captured = CapturedMetadata.SecurityDescriptor })));
        Assert.AreEqual(
            "Extended attributes captured on 1 file(s) will not be written back.",
            LineOf(Bare, "extended-attributes", (EntryKind.File, file with { Captured = CapturedMetadata.ExtendedAttributes })));
        Assert.AreEqual(
            "File attributes (read-only, hidden, system, archive) captured on 1 file(s) will not be applied.",
            LineOf(Bare, "file-attributes", (EntryKind.File, file with { Captured = CapturedMetadata.FileAttributes, FileAttributes = 1 })));
        Assert.AreEqual(
            "Alternate streams captured on 1 file(s) include one whose name no stream may be written under: joined to the "
            + "file's path, it would name another file or the file itself. That stream will not be written, and the file "
            + "will be restored degraded.",
            LineOf(
                Bare with { SupportsAlternateStreams = true },
                "alternate-stream-names",
                (EntryKind.File, file with { Captured = CapturedMetadata.AlternateStreams, RefusedStreams = 1 })));
        Assert.AreEqual(
            "Symlinks cannot be created on this target; 1 symlink(s) will be reported as skipped.",
            LineOf(Bare with { SupportsSymlinks = false, MakesJunctions = true }, "symlinks", (EntryKind.Symlink, file with { Kind = EntryKind.Symlink })));
        Assert.AreEqual(
            "1 symlink(s) captured as Windows junctions will be made as symbolic links to the same path: this target makes no junction.",
            LineOf(Bare, "junctions", (EntryKind.Symlink, file with { Kind = EntryKind.Symlink, Junction = true })));
    }

    [TestMethod]
    public void ALineWithAClauseThatMayHold_IsOneSentenceWithItAndOneWithout()
    {
        var flagged = new RestoreItemFacts(EntryKind.File, 0, CapturedMetadata.None, Flags: FileFlagBits.Immutable);
        var flags = string.Join(", ", MetadataRules.FileFlagNamesOf(FileFlagBits.Immutable));
        Assert.AreEqual(
            $"File flags captured on 1 file(s) will not be applied: {flags}. This target does not set them.",
            LineOf(Bare, "file-flags", (EntryKind.File, flagged)));
        Assert.AreEqual(
            $"File flags captured on 1 file(s) will not be applied: {flags}. This target does not set them; setting immutable "
            + "and append-only needs root or CAP_LINUX_IMMUTABLE, which the account running the restore does not hold.",
            LineOf(Bare with { FlagsNeedingPrivilege = FileFlagBits.Immutable }, "file-flags", (EntryKind.File, flagged)));

        const uint Encrypted = 0x4000;
        var attributed = new RestoreItemFacts(EntryKind.File, 0, CapturedMetadata.FileAttributes, FileAttributes: Encrypted);
        var unset = string.Join(", ", MetadataRules.UnsetFileAttributes(Encrypted));
        Assert.AreEqual(
            $"File attributes captured on 1 file(s) include bits no restore sets: {unset}. Those will not be applied; the "
            + "read-only, hidden, system, archive and not-content-indexed bits will.",
            LineOf(Bare with { SupportsFileAttributes = true }, "unset-file-attributes", (EntryKind.File, attributed)));
        Assert.AreEqual(
            $"File attributes captured on 1 file(s) include bits no restore sets: {string.Join(", ", MetadataRules.UnsetFileAttributes(Encrypted, compresses: true))}. "
            + "Those will not be applied; the read-only, hidden, system, archive and not-content-indexed bits will, and so "
            + "will compression.",
            LineOf(Bare with { SupportsFileAttributes = true, SupportsCompression = true }, "unset-file-attributes", (EntryKind.File, attributed)));
    }

    [TestMethod]
    public void WhatARestoreWouldOpenWider_IsOneSentence_ForFilesForFoldersAndForBoth()
    {
        const string Rest = " will not be applied, and the folder they take their access from (/srv, /home) gives them access their own "
            + "did not, to S-1-5-32-545.";
        Assert.AreEqual(
            "Security descriptors captured on 2 file(s)" + Rest,
            new WiderAccess(2, ["/srv", "/home"], ["S-1-5-32-545"]).Describe());
        Assert.AreEqual(
            "Security descriptors captured on 3 folder(s)" + Rest,
            new WiderAccess(0, ["/srv", "/home"], ["S-1-5-32-545"], OpenedFolders: 3).Describe());
        Assert.AreEqual(
            "Security descriptors captured on 2 file(s) and 3 folder(s)" + Rest,
            new WiderAccess(2, ["/srv", "/home"], ["S-1-5-32-545"], OpenedFolders: 3).Describe());
    }

    [TestMethod]
    public void WhatARunDidNotApply_IsOneLineForEachName_AndOwnershipSaysWhatItNeeds()
    {
        var owner = MetadataRules.Vocabulary.Single(entry => entry.Attribute == CapturedMetadata.Owner).Name;
        var created = MetadataRules.Vocabulary.Single(entry => entry.Attribute == CapturedMetadata.CreatedAt).Name;
        ReceiptItem[] items =
        [
            new() { Path = "a", Outcome = "degraded", Bytes = 0, NotApplied = [owner, created] },
            new() { Path = "b", Outcome = "degraded", Bytes = 0, NotApplied = [created] },
        ];

        var said = RestoreMetadata.Summarise(items, Bare with { SupportsPosixMetadata = true });

        CollectionAssert.AreEquivalent(
            new[] { $"{owner} not applied to 1 item(s); applying ownership needs root or CAP_CHOWN", $"{created} not applied to 2 item(s)" },
            said.ToArray());
        Assert.Contains($"{owner} not applied to 1 item(s)", RestoreMetadata.Summarise(items, Bare));
    }

    private static string LineOf(RestoreTargetProfile target, string capability, params (EntryKind Kind, RestoreItemFacts Facts)[] items)
    {
        var plan = new RestorePlan
        {
            SnapshotId = new byte[16],
            Items = [.. items.Select((item, at) => new RestorePlanItem($"item{at}", item.Kind, Id(at), 0))],
            Conflicts = [],
            Degradations = [],
        };
        var facts = items.Select((item, at) => (Id(at), item.Facts)).ToDictionary(pair => pair.Item1, pair => pair.Item2);
        return RestoreMetadata.Declare(plan, facts, target).Single(line => line.Capability == capability).Detail;
    }

    private static ObjectId Id(int at)
    {
        var bytes = new byte[32];
        bytes[0] = (byte)(at + 1);
        return ObjectId.FromBytes(bytes);
    }
}
