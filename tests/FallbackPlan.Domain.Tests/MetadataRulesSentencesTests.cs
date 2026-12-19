using System.Runtime.Versioning;
using System.Text;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Why a restore does not keep one piece of an item's metadata is one whole
/// clause for each reason (NFR-UX-002, ADR-0031 Amendment 40).
/// </summary>
/// <remarks>
/// Each was a literal of the domain project's. Each is now a resource of the
/// domain project's own, with a limit's number or the flags' names in holes,
/// the number written invariantly. Which metadata a target keeps is held by
/// the extended-attribute, stream and file-flag tests beside this one; this
/// class does not establish FR-RST-004.
/// </remarks>
[TestClass]
public sealed class MetadataRulesSentencesTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-metadata-rules-sentences", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    public void WhyAStreamIsNotKeptAsAnAttribute_IsOneClauseEach()
    {
        Assert.AreEqual(
            "it has no name in the user namespace, the only one Linux gives a file's own attributes",
            MetadataRules.RefusedStreamAsAttribute("Zone.Identifier"u8, namespaced: true));
        Assert.AreEqual(
            "its name is longer than the 255 bytes an attribute's name may have here",
            MetadataRules.StreamTooLargeForAttribute(300, 4, maxNameBytes: 255, maxValueBytes: 65_536));
        Assert.AreEqual(
            "it is larger than the 65536 bytes an attribute may hold here",
            MetadataRules.StreamTooLargeForAttribute(8, 70_000, maxNameBytes: 255, maxValueBytes: 65_536));
    }

    [TestMethod]
    public void WhyAnAttributeIsNotKeptAsAStream_IsOneClauseEach()
    {
        var metadata = new EntryMetadata
        {
            ExtendedAttributes = [Attribute("system.posix_acl_access"), Attribute("notes"), Attribute("Tag"), Attribute("tag")],
            AlternateStreams = [new AlternateStreamEntry("notes"u8.ToArray(), ObjectId.FromBytes(new byte[32]), 4)],
        };

        CollectionAssert.AreEqual(
            new[]
            {
                "only Linux's kernel reads it, so it is not kept as a stream",
                "the file was captured with a stream of that name",
                null,
                "another of the file's attributes has that name, as Windows compares names",
            },
            MetadataRules.AsStreams(metadata).Select(kept => kept.Why).ToArray());
    }

    [TestMethod]
    public void WhatARestoreSaysOfFlagsAndAJunction_IsOneSentenceEach()
    {
        Assert.AreEqual(
            "file flag(s) not applied: immutable, encrypted",
            MetadataRules.FileFlagsNotApplied(FileFlagBits.Immutable | FileFlagBits.Encrypted, landed: FileFlagBits.None));
        Assert.AreEqual("made as a symbolic link: this target makes no junction", MetadataRules.JunctionMadeAsALink);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux keeps neither an ACL nor a user attribute on a symlink")]
    [PlatformTrait(TestPlatforms.Linux)]
    [UnsupportedOSPlatform("windows")]
    public void OnLinux_WhatASymlinkCannotKeep_IsOneClauseEach()
    {
        var link = Path.Combine(_root, "link");
        File.CreateSymbolicLink(link, "target");
        var metadata = new EntryMetadata
        {
            ExtendedAttributes = [Attribute("system.posix_acl_access"), Attribute("user.note")],
        };

        var written = new MetadataWriter(MetadataTarget.ForLocalPlatform()).Write(link, metadata, EntryKind.Symlink);

        Assert.AreEqual(
            "extended attribute(s) not applied: system.posix_acl_access (Linux keeps no access control list on a symlink); "
            + "user.note (Linux keeps no user attributes on a symlink)",
            written.Detail);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "only Linux keeps an attribute that only root may write")]
    [PlatformTrait(TestPlatforms.Linux)]
    [UnsupportedOSPlatform("windows")]
    public void OnLinux_AnAttributeOnlyRootMayWrite_IsOneClause()
    {
        var file = Path.Combine(_root, "file.bin");
        File.WriteAllText(file, "main");
        var notRoot = new RestoreAccount { UserId = 54321, GroupIds = new HashSet<uint>(), MayGiveFilesAway = false };

        var written = new MetadataWriter(MetadataTarget.ForLocalPlatform() with { Account = notRoot })
            .Write(file, new EntryMetadata { ExtendedAttributes = [Attribute("trusted.origin")] });

        Assert.AreEqual("extended attribute(s) not applied: trusted.origin (writable only by root)", written.Detail);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.MacOs, "macOS writes extended attributes and keeps no POSIX ACL")]
    [PlatformTrait(TestPlatforms.MacOs)]
    [UnsupportedOSPlatform("windows")]
    public void OnMacOs_APosixAcl_IsOneClause()
    {
        var file = Path.Combine(_root, "file.bin");
        File.WriteAllText(file, "main");

        var written = new MetadataWriter(MetadataTarget.ForLocalPlatform())
            .Write(file, new EntryMetadata { ExtendedAttributes = [Attribute("system.posix_acl_access")] });

        Assert.AreEqual("extended attribute(s) not applied: system.posix_acl_access (no POSIX access control lists on this target)", written.Detail);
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

    private static ExtendedAttributeEntry Attribute(string name) => new(Encoding.UTF8.GetBytes(name), "value"u8.ToArray());
}
