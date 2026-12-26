using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// The catalogue keeps the blobs each placement hint part names, by the
/// part's store key, so a collector reads a part once (FR-GC-015, ADR-0240
/// Amendment 2). A part is never rewritten, so the first answer kept for a
/// key stands, and a part collected is forgotten.
/// </summary>
[TestClass]
public sealed class PlacementPartCacheTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private const string Key = "hints/placement/aaaaaaaaaaaaaaaaaaaaaaaaaa/0000000000000000";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-placement-part-cache-tests", Guid.NewGuid().ToString("n"));

    private string CataloguePath => Path.Combine(_root, "catalogue.db");

    [TestMethod]
    public void APartKept_IsReadBackInItsOrder_AcrossAReopen_AndOneNeverKeptIsUnknown()
    {
        using (var catalogue = Catalogue.Open(CataloguePath, Repo))
        {
            Assert.IsNull(catalogue.PlacementPartBlobs(Key));
            catalogue.RecordPlacementPart(Key, [Blob(3), Blob(1), Blob(2)]);
        }

        using var reopened = Catalogue.Open(CataloguePath, Repo);
        CollectionAssert.AreEqual(new[] { Blob(3), Blob(1), Blob(2) }, reopened.PlacementPartBlobs(Key)!.ToArray());
        Assert.IsNull(reopened.PlacementPartBlobs(Key[..^1] + "1"));
    }

    [TestMethod]
    public void APartKeptTwice_KeepsTheFirst_AndOnceForgottenIsUnknown()
    {
        using var catalogue = Catalogue.Open(CataloguePath, Repo);
        catalogue.RecordPlacementPart(Key, [Blob(1)]);
        catalogue.RecordPlacementPart(Key, [Blob(2), Blob(3)]);

        CollectionAssert.AreEqual(new[] { Blob(1) }, catalogue.PlacementPartBlobs(Key)!.ToArray());

        catalogue.ForgetPlacementPart(Key);
        Assert.IsNull(catalogue.PlacementPartBlobs(Key));
    }

    private static BlobId Blob(byte seed)
    {
        var bytes = new byte[BlobId.Size];
        bytes[^1] = seed;
        return BlobId.FromBytes(bytes);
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
