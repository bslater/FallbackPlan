using System.Text;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Why a captured name is no stream's is one whole clause for each defect,
/// and why a stream was not written back, or not kept as an attribute, is one
/// whole sentence naming it (NFR-UX-002, ADR-0031 Amendment 34).
/// </summary>
/// <remarks>
/// Each was a literal of the domain project's. Each is now a resource of the
/// domain project's own, with the stream's name and a reason from elsewhere
/// in holes: why its record would not read, why the platform's calls refused
/// it, or why the attribute rules refuse it. Which streams are written back,
/// and where, is held by <see cref="AlternateStreamsTests"/>; this class does
/// not establish FR-RST-004.
/// </remarks>
[TestClass]
public sealed class AlternateStreamsSentencesTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-alternate-streams-sentences", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    public void EachReasonANameIsNoStreamsName_IsOneClause()
    {
        Assert.AreEqual("the name is not UTF-8", WhyNot([0x6E, 0xFF]));
        Assert.AreEqual("the name is empty", WhyNot([]));
        Assert.AreEqual(
            "the name is longer than the 255 UTF-16 units Windows holds in a stream's name",
            WhyNot(Encoding.UTF8.GetBytes(new string('n', 256))));
        Assert.AreEqual(
            "the name holds a separator, a colon or a NUL, so joined to the file's path it names something else",
            WhyNot("other:$DATA"u8.ToArray()));
        Assert.AreEqual("the name ends in a space or a period, which Windows strips from a path", WhyNot("notes."u8.ToArray()));
    }

    [TestMethod]
    public async Task AStreamThatWasNotWrittenBack_IsNamed_WithWhy_InOneSentence()
    {
        var left = await AlternateStreams.WriteBackAsync(
            "carrier.bin",
            [Stream("other:$DATA", 1), Stream("Zone.Identifier", 2), Stream("notes", 3)],
            (objectId, _) => ValueTask.FromResult<(byte[]?, string?)>(
                objectId == IdOf(2) ? (null, "its record read AuthenticationFailed") : (new byte[4], null)),
            new Refusing("the volume keeps no streams"),
            CancellationToken.None);

        CollectionAssert.AreEqual(
            new[]
            {
                "'other:$DATA' was not written back: the name holds a separator, a colon or a NUL, so joined to the file's path it names something else",
                "'Zone.Identifier' was not written back: its record read AuthenticationFailed",
                "'notes' was not written back: the volume keeps no streams",
            },
            left.ToArray());
    }

    [TestMethod]
    public async Task AStreamThatWasNotKeptAsAnAttribute_IsNamed_WithWhy_InOneSentence()
    {
        var metadata = new EntryMetadata
        {
            AlternateStreams = [Stream("Zone.Identifier", 1), Stream("user.tag", 2), Stream("user.origin", 3)],
            ExtendedAttributes = [new ExtendedAttributeEntry("user.tag"u8.ToArray(), "own"u8.ToArray())],
        };

        var left = await AlternateStreams.WriteBackAsAttributesAsync(
            "carrier.bin",
            metadata,
            (_, _) => ValueTask.FromResult<(byte[]?, string?)>((null, "its record read AuthenticationFailed")),
            new AttributeLimits(TakesNamespaces: true),
            CancellationToken.None);

        CollectionAssert.AreEqual(
            new[]
            {
                $"'Zone.Identifier' was not kept as an attribute: {MetadataRules.RefusedStreamAsAttribute("Zone.Identifier"u8, namespaced: true)}",
                "'user.tag' was not kept as an attribute: the file's own captured attribute has its name",
                "'user.origin' was not kept as an attribute: its record read AuthenticationFailed",
            },
            left.ToArray());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "Linux refuses an attribute named in no namespace")]
    [PlatformTrait(TestPlatforms.Linux)]
    public async Task OnLinux_AnAttributeTheVolumeRefuses_IsNamed_InOneSentence()
    {
        var file = Path.Combine(_root, "carrier.bin");
        File.WriteAllText(file, "main");

        var left = await AlternateStreams.WriteBackAsAttributesAsync(
            file,
            new EntryMetadata { AlternateStreams = [Stream("Zone.Identifier", 1)] },
            (_, _) => ValueTask.FromResult<(byte[]?, string?)>((new byte[4], null)),
            new AttributeLimits(TakesNamespaces: false),
            CancellationToken.None);

        Assert.AreEqual("'Zone.Identifier' was not kept as an attribute: the volume refused it", Assert.ContainsSingle(left));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "POSIX keeps no alternate data streams")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void OnPosix_WhyAStreamIsNotWritten_IsOneClause() =>
        Assert.AreEqual(
            "alternate data streams are kept only on Windows",
            AlternateStreams.OfThisPlatform.Write(Path.Combine(_root, "carrier.bin"), "Zone.Identifier", "[ZoneTransfer]"u8));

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

    private static string WhyNot(byte[] captured)
    {
        Assert.IsFalse(AlternateStreams.TryName(captured, out var name, out var why));
        Assert.IsEmpty(name);
        return why;
    }

    private static ObjectId IdOf(byte seed) => ObjectId.FromBytes(Enumerable.Repeat(seed, 32).ToArray());

    private static AlternateStreamEntry Stream(string name, byte seed) => new(Encoding.UTF8.GetBytes(name), IdOf(seed), 4);

    private sealed class Refusing(string refusal) : IAlternateStreams
    {
        public byte[]? Read(string file, string name, ulong length) => null;

        public string? Write(string file, string name, ReadOnlySpan<byte> content) => refusal;
    }
}
