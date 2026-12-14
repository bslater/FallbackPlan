using System.Globalization;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Storage.ContractTests;

/// <summary>
/// A listing read from a store the product does not control is held to the
/// promises every listing makes, as it is read (NFR-COMP-005, FR-DEST-005;
/// ADR-0012 Amendment 13). What lies at or before the point a listing was
/// asked to resume after is passed over, whatever the store sent. A key that
/// comes at or before the one listed ahead of it ends the listing with the
/// store's name and both keys, because neither the in-step reading of a pass
/// nor a resumption after a key can be made of a listing out of key order.
/// </summary>
[TestClass]
public sealed class ListingContractTests
{
    private const string Store = "'family-backups' at https://store.example/";

    [TestMethod]
    public async Task AListingInKeyOrder_IsListedWhole_AsTheStoreSentIt()
    {
        CollectionAssert.AreEqual(
            new[] { "blobs/data/a", "blobs/data/b", "index/delta/1" },
            await KeysAsync(ListOptions.Default, "blobs/data/a", "blobs/data/b", "index/delta/1"));
    }

    [TestMethod]
    public async Task AListingFromAStoreThatIgnoresWhereToResume_StartsAfterThePointAsked()
    {
        CollectionAssert.AreEqual(
            new[] { "blobs/data/c", "blobs/data/d" },
            await KeysAsync(
                new ListOptions { ResumeAfter = "blobs/data/b" },
                "blobs/data/a", "blobs/data/b", "blobs/data/c", "blobs/data/d"));
    }

    [TestMethod]
    public async Task AListingResumedAfterAPointNoKeyHolds_StartsAtTheFirstKeyAfterIt()
    {
        // The point is any string (ADR-0012 Amendment 11): "blobs/~" lies
        // after every key under blobs/.
        CollectionAssert.AreEqual(
            new[] { "index/delta/1" },
            await KeysAsync(
                new ListOptions { ResumeAfter = "blobs/~" },
                "blobs/data/a", "blobs/meta/a", "index/delta/1"));
    }

    [TestMethod]
    public async Task AKeyBeforeTheOneListedAheadOfIt_EndsTheListing_NamingTheStoreAndBothKeys()
    {
        var listed = new List<string>();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            () => ReadAsync(ListOptions.Default, listed, "blobs/data/b", "blobs/data/a", "blobs/data/c"));

        CollectionAssert.AreEqual(new[] { "blobs/data/b" }, listed, "nothing is listed past the fault");
        Assert.Contains(Store, refused.Message, StringComparison.Ordinal);
        Assert.Contains("'blobs/data/a'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("'blobs/data/b'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("key order", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AKeyListedTwice_EndsTheListing()
    {
        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            () => ReadAsync(ListOptions.Default, [], "blobs/data/a", "blobs/data/a"));

        Assert.Contains("'blobs/data/a'", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AKeyOutOfOrderAmongThoseBeforeTheResumptionPoint_EndsTheListingToo()
    {
        // Passed over or not, a key out of order says the store keeps no
        // order, so nothing after it can be trusted to be in its place.
        await Assert.ThrowsExactlyAsync<IOException>(
            () => ReadAsync(
                new ListOptions { ResumeAfter = "blobs/data/m" },
                [],
                "blobs/data/b", "blobs/data/a", "blobs/data/z"));
    }

    [TestMethod]
    public async Task AListingComparesKeysOrdinally_WhateverTheCulture()
    {
        // A digit sorts before an underscore ordinally; a culture's
        // collation puts punctuation first.
        Assert.IsGreaterThan(
            0,
            CultureInfo.InvariantCulture.CompareInfo.Compare("blobs/0", "blobs/_", CompareOptions.None),
            "the premise: a culture orders these otherwise");
        CollectionAssert.AreEqual(
            new[] { "blobs/0", "blobs/_" },
            await KeysAsync(ListOptions.Default, "blobs/0", "blobs/_"));
    }

    private static async Task<List<string>> KeysAsync(ListOptions options, params string[] keys)
    {
        var listed = new List<string>();
        await ReadAsync(options, listed, keys);
        return listed;
    }

    private static async Task ReadAsync(ListOptions options, List<string> listed, params string[] keys)
    {
        await foreach (var entry in ListingContract.HeldToKeyOrder(Listing(keys), options, Store))
        {
            listed.Add(entry.Key.Value);
        }
    }

    private static async IAsyncEnumerable<ObjectEntry> Listing(string[] keys)
    {
        foreach (var key in keys)
        {
            await Task.Yield();
            yield return new ObjectEntry(ObjectKey.Parse(key), 1, key);
        }
    }
}
