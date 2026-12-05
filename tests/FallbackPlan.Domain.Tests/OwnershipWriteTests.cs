using System.Runtime.Versioning;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// The writer gives a restored file its owner and group in one call where the
/// restore's account may give both, and apart wherever it may not or that one
/// call is refused, so a refused owner never takes with it a group the
/// account could give (FR-RST-004; ADR-0085 Amendment 2).
/// </summary>
/// <remarks>
/// Which way the writer went is not seen in the file, only in what the
/// system was asked; the census in phase-0 §8 counts that. These hold what
/// lands, whichever way it went, including where the account's rule expects
/// a write the system then refuses.
/// </remarks>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class OwnershipWriteTests : IDisposable
{
    /// <summary>An id no account or group is given on any machine the suite runs on.</summary>
    private const uint Unclaimed = 54_321;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-ownership-write-tests", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a POSIX file's owner and group are accounts the machine names")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void AnOwnerAndGroupTheAccountMayGive_BothLand()
    {
        var path = Landed("ours.bin");
        var made = FileOwner.Of(path).GroupId;
        var given = Environment.IsPrivilegedProcess
            ? Unclaimed
            : PosixAccount.Groups.FirstOrDefault(group => group != made, made);
        var writer = Writer(RestoreAccount.OfThisProcess()!, PosixAccount.UserId, given);

        var written = writer.Write(path, Captured);

        Assert.AreEqual(CapturedMetadata.Owner | CapturedMetadata.Group, written.Applied & (CapturedMetadata.Owner | CapturedMetadata.Group));
        Assert.AreEqual((PosixAccount.UserId, given), FileOwner.Of(path));
    }

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Posix, "only a privileged restore may give a file to another account")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void WithPrivilege_AnotherAccountAndGroup_BothLand()
    {
        var path = Landed("theirs.bin");
        var writer = Writer(RestoreAccount.OfThisProcess()!, Unclaimed, Unclaimed + 1);

        var written = writer.Write(path, Captured);

        Assert.AreEqual(CapturedMetadata.Owner | CapturedMetadata.Group, written.Applied & (CapturedMetadata.Owner | CapturedMetadata.Group));
        Assert.AreEqual((Unclaimed, Unclaimed + 1), FileOwner.Of(path));
    }

    [TestMethod]
    [UnprivilegedPlatformCondition(TestPlatforms.Posix, "only an unprivileged restore is refused another account")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void AnOwnerTheAccountMayNotGive_IsLeft_AndTheGroupItMayGiveLands()
    {
        var path = Landed("refused.bin");
        var given = AGroupOtherThanItsOwn(path);
        var writer = Writer(RestoreAccount.OfThisProcess()!, 0, given);

        var written = writer.Write(path, Captured);

        Assert.AreEqual(CapturedMetadata.Group, written.Applied & (CapturedMetadata.Owner | CapturedMetadata.Group));
        Assert.AreEqual((PosixAccount.UserId, given), FileOwner.Of(path));
    }

    [TestMethod]
    [UnprivilegedPlatformCondition(TestPlatforms.Posix, "only an unprivileged restore is refused another account")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void WhereTheAccountsRuleExpectsBoth_AndTheOwnerIsRefused_TheGroupStillLands_FileAfterFile()
    {
        // An account that claims it may give any file away, as a rule the
        // system then disagrees with: the one call is refused, and the
        // owner and group go apart.
        var account = RestoreAccount.OfThisProcess()! with { MayGiveFilesAway = true };
        var first = Landed("first.bin");
        var second = Landed("second.bin");
        var given = AGroupOtherThanItsOwn(first);
        var writer = Writer(account, 0, given);

        foreach (var path in new[] { first, second })
        {
            var written = writer.Write(path, Captured);

            Assert.AreEqual(
                CapturedMetadata.Group, written.Applied & (CapturedMetadata.Owner | CapturedMetadata.Group), Path.GetFileName(path));
            Assert.AreEqual((PosixAccount.UserId, given), FileOwner.Of(path), Path.GetFileName(path));
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A straggling handle on a temp directory is not a test failure.
        }
    }

    private static EntryMetadata Captured { get; } = new() { OwnerName = "ana", GroupName = "staff" };

    private static MetadataWriter Writer(RestoreAccount account, uint userId, uint groupId) => new(new MetadataTarget
    {
        SupportsPosixMetadata = true,
        Account = account with
        {
            ResolveUser = name => name == "ana" ? userId : null,
            ResolveGroup = name => name == "staff" ? groupId : null,
        },
    });

    /// <summary>A group the account is in other than the one <paramref name="path"/> was made with, where it is in one; else that one.</summary>
    private static uint AGroupOtherThanItsOwn(string path)
    {
        var made = FileOwner.Of(path).GroupId;
        return PosixAccount.Groups.FirstOrDefault(group => group != made, made);
    }

    private string Landed(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }
}
