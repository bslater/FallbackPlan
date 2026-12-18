using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A capture of the service's own storage is refused in a whole sentence for
/// each thing it would capture (NFR-UX-002, ADR-0031 Amendment 16).
/// </summary>
/// <remarks>
/// A destination, the service's state directory and its archives root each
/// have their own sentence, rather than a description and a remedy dropped
/// into one; the set it belongs to is named before it, after a colon. Which
/// layouts are refused is held where the configuration is edited, in
/// <see cref="ConfigurationCommandTests"/>; this class does not establish
/// FR-DEST-011.
/// </remarks>
[TestClass]
public sealed class CircularCaptureSentencesTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "circle-root");

    private static readonly string Vault = Path.Combine(Root, "vault");

    private static readonly string State = Path.Combine(Root, "state");

    private static readonly string Archives = Path.Combine(Root, "archives");

    private static readonly BackupSetConfiguration Set = new()
    {
        Id = new string('a', 32),
        Name = "docs",
        Roots = [new BackupRootConfiguration { Path = Root }],
    };

    private static readonly DestinationConfiguration Destination = new()
    {
        Id = "d1",
        Name = "vault",
        Kind = DestinationKind.LocalPath,
        Path = Vault,
    };

    [TestMethod]
    public void EachThingCaptured_IsRefusedInASentenceOfItsOwn()
    {
        var defects = CircularCapture.Defects(
            [Set],
            [Destination],
            [(ServiceStorageKind.StateDirectory, State), (ServiceStorageKind.ArchivesRoot, Archives)],
            named: false);

        CollectionAssert.AreEqual(
            new[]
            {
                $"destination 'vault' at '{Vault}' lies inside root '{Root}' and is not excluded — the backup would "
                + "capture its own archive. Exclude that folder from the set, or move it outside the sources.",
                $"this service's state directory at '{State}' lies inside root '{Root}' and is not excluded — the "
                + "backup would capture the service's state directory. Exclude that folder from the set, or move it "
                + "outside the sources.",
                $"this service's archives root at '{Archives}' lies inside root '{Root}' and is not excluded — the "
                + "backup would capture the service's archives root. Exclude that folder from the set, or move it "
                + "outside the sources.",
            },
            defects);
    }

    [TestMethod]
    public void AFindingNamed_NamesItsSetBeforeIt()
    {
        var defects = CircularCapture.Defects([Set], [Destination], [], named: true);

        Assert.AreEqual(
            $"backup set 'docs': destination 'vault' at '{Vault}' lies inside root '{Root}' and is not excluded — the "
            + "backup would capture its own archive. Exclude that folder from the set, or move it outside the sources.",
            Assert.ContainsSingle(defects));
    }
}
