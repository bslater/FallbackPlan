using System.Runtime.Versioning;
using System.Text;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// What a restore says of metadata it did not apply is one whole sentence for
/// each kind of metadata, with the reasons from elsewhere in holes
/// (NFR-UX-002, ADR-0031 Amendment 41).
/// </summary>
/// <remarks>
/// Each was a literal of the domain project's, and a descriptor whose owner
/// the target refused added a clause where it also held an audit list. Each
/// is now a resource of the domain project's own. A security descriptor's
/// sentences are read whole on Windows by
/// <see cref="SecurityDescriptorWriteBackTests"/>; which metadata a restore
/// applies is held there and beside it, so this class does not establish
/// FR-RST-004.
/// </remarks>
[TestClass]
public sealed class MetadataWriterSentencesTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-metadata-writer-sentences", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    public void ACompressionTheTargetRefuses_IsOneSentence_WithItsReason()
    {
        var writer = new MetadataWriter(new MetadataTarget
        {
            SupportsPosixMetadata = false,
            SupportsCompression = true,
            Compression = new Refusing("the volume keeps no compression"),
        });

        var written = writer.Write(Carrier(), new EntryMetadata { FileAttributes = 0x20 | 0x800 });

        Assert.AreEqual("compression not applied (the volume keeps no compression)", written.Detail);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux refuses an attribute named in no namespace")]
    [PlatformTrait(TestPlatforms.Linux)]
    [UnsupportedOSPlatform("windows")]
    public void OnLinux_AttributesNotApplied_AreOneSentence_TheirNamesByReason()
    {
        var notRoot = new RestoreAccount { UserId = 54321, GroupIds = new HashSet<uint>(), MayGiveFilesAway = false };
        var metadata = new EntryMetadata
        {
            ExtendedAttributes = [Attribute("Zone.Identifier"), Attribute("trusted.origin"), Attribute("notes")],
        };

        var written = new MetadataWriter(MetadataTarget.ForLocalPlatform() with { Account = notRoot }).Write(Carrier(), metadata);

        Assert.AreEqual(
            "extended attribute(s) not applied: Zone.Identifier, notes (refused by the target); trusted.origin (writable only by root)",
            written.Detail);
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

    private string Carrier()
    {
        var file = Path.Combine(_root, "carrier.bin");
        File.WriteAllText(file, "main");
        return file;
    }

    private sealed class Refusing(string refusal) : IFileCompression
    {
        public string? Apply(string path, bool compressed) => refusal;
    }
}
