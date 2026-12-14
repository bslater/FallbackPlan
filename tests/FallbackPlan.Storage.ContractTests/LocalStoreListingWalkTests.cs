using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Storage.ContractTests;

/// <summary>
/// The local provider answers a listing as it walks its folders, in the
/// keys' ordinal order, reading a folder only once the listing reaches the
/// keys under it (ADR-0012 Amendment 10). A pass that reads a listing in step
/// with another holds no key set of its own, and a store that collected the
/// listing first would hold one for it (NFR-PERF-016); a listing is a stream
/// its reader may stop or resume (NFR-PORT-004).
/// </summary>
[TestClass]
public sealed class LocalStoreListingWalkTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-listing-walk-tests", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public async Task List_AFileBesideAFolderItsNameBegins_ComesInTheKeysOrdinalOrder()
    {
        // A folder's keys go on past its name with a '/', which sorts after
        // '.' and '-' and before every digit and letter: so a folder's keys
        // fall between its siblings as the whole keys do, not where the
        // folder's name alone would put them.
        string[] keys =
        [
            "a/x", "a.b", "a-c", "a0", "a_b", "ab", "a/b/c", "a/b.c", "a/b-c", "a/b0", "a/b/-", "a/-", "a/b_c",
        ];
        var store = await StoreHoldingAsync(keys);

        var listed = await ListAsync(store, ObjectPrefix.All, ListOptions.Default);

        SequenceAssert.AreEqual(keys.Order(StringComparer.Ordinal).ToArray(), listed);
    }

    [TestMethod]
    public async Task List_GivesItsFirstEntry_BeforeItReadsALaterFolder()
    {
        var read = new List<string>();
        var store = await StoreHoldingAsync(["a/1", "m/1", "z/1"], read);

        await using var listing = store.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None)
            .GetAsyncEnumerator();
        Assert.IsTrue(await listing.MoveNextAsync());

        Assert.AreEqual("a/1", listing.Current.Key.Value);
        SequenceAssert.AreEqual(["", "a/"], read);
    }

    [TestMethod]
    public async Task List_ResumedAfterAKey_ReadsNoFolderWhollyBeforeIt()
    {
        var read = new List<string>();
        var store = await StoreHoldingAsync(["a/1", "b/x/1", "m/1", "m/9", "z/1"], read);

        var listed = await ListAsync(store, ObjectPrefix.All, new ListOptions { ResumeAfter = "m/1" });

        SequenceAssert.AreEqual(["m/9", "z/1"], listed);
        SequenceAssert.AreEqual(["", "m/", "z/"], read);
    }

    [TestMethod]
    public async Task List_ResumedAfterAFoldersName_StillListsTheKeysUnderIt()
    {
        // "m" sorts before every key under "m/", so none of them may be
        // passed over as wholly before it.
        var read = new List<string>();
        var store = await StoreHoldingAsync(["a/1", "m/1", "m/9", "z/1"], read);

        var listed = await ListAsync(store, ObjectPrefix.All, new ListOptions { ResumeAfter = "m" });

        SequenceAssert.AreEqual(["m/1", "m/9", "z/1"], listed);
        SequenceAssert.AreEqual(["", "m/", "z/"], read);
    }

    [TestMethod]
    public async Task List_UnderAPrefix_ReadsNoFolderThePrefixRulesOut()
    {
        var read = new List<string>();
        var store = await StoreHoldingAsync(["blobs/data/aa/1", "blobs/dat", "blobs/dz", "blobs/meta/aa/2", "hints/x"], read);

        var listed = await ListAsync(store, ObjectPrefix.Parse("blobs/da"), ListOptions.Default);

        SequenceAssert.AreEqual(["blobs/dat", "blobs/data/aa/1"], listed);
        SequenceAssert.AreEqual(["blobs/", "blobs/data/", "blobs/data/aa/"], read);
    }

    [TestMethod]
    public async Task List_ANameOutsideTheKeyGrammar_IsNeitherListedNorEntered()
    {
        var read = new List<string>();
        var store = await StoreHoldingAsync(["ok/1"], read);
        Lay(".fbp-tmp/stray");
        Lay("Upper/1");
        Lay("Bad.Name");

        var listed = await ListAsync(store, ObjectPrefix.All, ListOptions.Default);

        SequenceAssert.AreEqual(["ok/1"], listed);
        SequenceAssert.AreEqual(["", "ok/"], read);
    }

    [TestMethod]
    public async Task List_AFolderRemovedWhileTheListingIsOpen_DoesNotEndIt()
    {
        var store = await StoreHoldingAsync(["a/1", "b/1", "c/1"]);

        var listed = new List<string>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None))
        {
            listed.Add(entry.Key.Value);
            if (entry.Key.Value == "a/1")
            {
                Directory.Delete(Path.Combine(_root, "b"), recursive: true);
            }
        }

        Assert.AreEqual("a/1", listed[0]);
        Assert.AreEqual("c/1", listed[^1]);
    }

    [TestMethod]
    public async Task List_StoppedEarly_ReadsNoFolderPastWhereItStopped()
    {
        var read = new List<string>();
        var store = await StoreHoldingAsync(["a/1", "a/2", "m/1", "z/1"], read);

        await foreach (var entry in store.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None))
        {
            if (entry.Key.Value == "a/2")
            {
                break;
            }
        }

        SequenceAssert.AreEqual(["", "a/"], read);
    }

    [TestMethod]
    public async Task List_AFolderThatIsALink_IsNotEntered()
    {
        // A read or a put through a linked folder is refused (§4.1), so a key
        // under one names an object nobody can reach through this store.
        var read = new List<string>();
        var store = await StoreHoldingAsync(["a/1", "z/1"], read);
        var outside = _root + "-outside";
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "1"), [0x01]);

        try
        {
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(_root, "m"), outside);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The platform or account cannot create links; nothing to test.
                return;
            }

            var listed = await ListAsync(store, ObjectPrefix.All, ListOptions.Default);

            SequenceAssert.AreEqual(["a/1", "z/1"], listed);
            SequenceAssert.AreEqual(["", "a/", "z/"], read);
            await Assert.ThrowsExactlyAsync<IOException>(async () =>
                await store.OpenReadAsync(ObjectKey.Parse("m/1"), range: null, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [TestMethod]
    public async Task List_EachEntry_CarriesItsObjectsLength()
    {
        var store = new LocalFileSystemObjectStore(_root);
        await store.PutAsync(ObjectKey.Parse("a/one"), Content(new byte[3]), PutConditions.None, CancellationToken.None);
        await store.PutAsync(ObjectKey.Parse("b/two"), Content(new byte[7]), PutConditions.None, CancellationToken.None);

        var lengths = new List<long>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None))
        {
            lengths.Add(entry.Length);
        }

        SequenceAssert.AreEqual([3L, 7L], lengths);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static Func<CancellationToken, ValueTask<Stream>> Content(byte[] bytes) =>
        _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false));

    private static async Task<List<string>> ListAsync(LocalFileSystemObjectStore store, ObjectPrefix prefix, ListOptions options)
    {
        var listed = new List<string>();
        await foreach (var entry in store.ListAsync(prefix, options, CancellationToken.None))
        {
            listed.Add(entry.Key.Value);
        }

        return listed;
    }

    private async Task<LocalFileSystemObjectStore> StoreHoldingAsync(string[] keys, List<string>? read = null)
    {
        var store = new LocalFileSystemObjectStore(_root) { FolderRead = read is null ? null : read.Add };
        foreach (var key in keys)
        {
            await store.PutAsync(ObjectKey.Parse(key), Content([0x01]), PutConditions.None, CancellationToken.None);
        }

        return store;
    }

    private void Lay(string relative)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0x01]);
    }
}
