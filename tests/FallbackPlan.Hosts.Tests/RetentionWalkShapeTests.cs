using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Which sets a retention pass explains when it cannot walk them (Q31,
/// FR-GC-005): a set that names a peer and no local path. Outside a run such a
/// set's archive reads no peer and no store beside one, and a local path
/// anywhere in the set is what the archive reads. Every set ships straight
/// to its destinations (ADR-0233 Amendment 16), so a set the configuration
/// file says stages is that shape too.
/// </summary>
[TestClass]
public sealed class RetentionWalkShapeTests
{
    private static readonly ClientConfiguration Configuration = new()
    {
        SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
        Destinations =
        [
            new DestinationConfiguration { Id = new string('1', 32), Name = "friend", Kind = DestinationKind.Peer },
            new DestinationConfiguration { Id = new string('2', 32), Name = "vault", Kind = DestinationKind.LocalPath },
            new DestinationConfiguration { Id = new string('3', 32), Name = "cloud", Kind = DestinationKind.S3 },
        ],
    };

    [TestMethod]
    [DataRow(true, new[] { "friend" }, true, DisplayName = "direct-ship, a peer alone")]
    [DataRow(true, new[] { "friend", "cloud" }, true, DisplayName = "direct-ship, a store beside a peer")]
    [DataRow(true, new[] { "friend", "vault" }, false, DisplayName = "direct-ship, a local path beside a peer")]
    [DataRow(true, new[] { "vault" }, false, DisplayName = "direct-ship, a local path alone")]
    [DataRow(true, new[] { "cloud" }, false, DisplayName = "direct-ship, a store alone")]
    [DataRow(false, new[] { "friend" }, true, DisplayName = "the file says it stages, a peer alone")]
    public void TheShapeRetentionCannotWalk_IsASetNamingAPeerAndNoLocalPath(
        bool directShip, string[] destinations, bool expected)
    {
        var set = new BackupSetConfiguration
        {
            Id = new string('a', 32),
            Name = "docs",
            DirectShip = directShip,
            Destinations = [.. destinations.Select(name => new SetDestinationReference { Ref = name })],
        };

        Assert.AreEqual(expected, ServiceCommandHandler.NamesAPeerAndNoLocalPath(Configuration, set));
    }
}
