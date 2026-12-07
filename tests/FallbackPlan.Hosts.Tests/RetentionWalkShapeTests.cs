using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Which sets a retention pass explains when it cannot walk them (Q31,
/// FR-GC-005): a set that ships straight to its destinations and names a peer
/// and no local path. Outside a run such a set's archive reads no peer and no
/// store beside one. A local path anywhere in the set is what the archive
/// reads, and a staged set walks its staging archive, so neither is that
/// shape.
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
    [DataRow(false, new[] { "friend" }, false, DisplayName = "staged, a peer alone")]
    public void TheShapeRetentionCannotWalk_IsADirectShipSetNamingAPeerAndNoLocalPath(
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
