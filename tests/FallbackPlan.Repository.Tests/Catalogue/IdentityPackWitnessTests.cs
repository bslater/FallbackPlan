using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// The catalogue keeps one held version for each source-identity pack a
/// collector kept, by the pack's store key, so the collector reads the pack
/// again only once that version goes (FR-GC-016, ADR-0090 Amendment 1). A
/// later witness replaces an earlier one, and a pack collected is forgotten.
/// </summary>
[TestClass]
public sealed class IdentityPackWitnessTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private const string Key =
        "hints/identity-pack/aaaaaaaaaaaaaaaaaaaaaaaaaa/0000000000001000/bbbbbbbbbbbbbbbbbbbbbbbbbb/0000000000000000";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-identity-pack-witness-tests", Guid.NewGuid().ToString("n"));

    private string CataloguePath => Path.Combine(_root, "catalogue.db");

    [TestMethod]
    public void AWitnessKept_IsReadBackAcrossAReopen_AndAPackNeverWitnessedHasNone()
    {
        using (var catalogue = Catalogue.Open(CataloguePath, Repo))
        {
            Assert.IsNull(catalogue.IdentityPackWitness(Key));
            catalogue.RecordIdentityPackWitness(Key, Version(1));
        }

        using var reopened = Catalogue.Open(CataloguePath, Repo);
        Assert.AreEqual(Version(1), reopened.IdentityPackWitness(Key));
        Assert.IsNull(reopened.IdentityPackWitness(Key[..^1] + "1"));
    }

    [TestMethod]
    public void ALaterWitness_ReplacesTheEarlier_AndOnceForgottenThereIsNone()
    {
        using var catalogue = Catalogue.Open(CataloguePath, Repo);
        catalogue.RecordIdentityPackWitness(Key, Version(1));
        catalogue.RecordIdentityPackWitness(Key, Version(2));

        Assert.AreEqual(Version(2), catalogue.IdentityPackWitness(Key));

        catalogue.ForgetIdentityPackWitness(Key);
        Assert.IsNull(catalogue.IdentityPackWitness(Key));
    }

    private static ObjectId Version(byte seed)
    {
        var bytes = new byte[ObjectId.Size];
        bytes[^1] = seed;
        return ObjectId.FromBytes(bytes);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }
}
