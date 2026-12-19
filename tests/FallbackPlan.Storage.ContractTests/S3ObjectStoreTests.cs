using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.S3;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Storage.ContractTests;

/// <summary>
/// What the S3-compatible provider does beyond the shared contract, because
/// the S3 API does it differently (FR-REP-002, NFR-REL-001, ADR-0091): every
/// put is create-only whatever its conditions say, since the copier writes
/// unconditionally and the API would otherwise overwrite; a transient refusal
/// is retried from content read once, so the factory is never asked again; a
/// store that refuses the credentials is a fault that names its code and
/// never the secret; a store too busy through every attempt, one with no
/// room and one whose quota a put would cross are each a fault of its own
/// (FR-QUOTA-001); a body cut short is an IOException rather than a short
/// object; a listing spans pages, resumes where it is asked to, and sees only
/// its own root; and nothing is spoken in clear to anywhere but this machine.
/// An object a lifecycle rule moved to an archival storage class is said to
/// be archived until a restore of it finishes, and a read of it is refused as
/// archived, never as a fault of the credentials (FR-RST-003, ADR-0103).
/// A delete in a bucket that keeps versions is a delete that says how many
/// bytes the bucket kept as an earlier version (FR-GC-010, ADR-0171
/// Amendment 2). A directory bucket, which lists out of key order and cannot
/// resume a listing after a key, is refused by its name before any request
/// (FR-DEST-005, ADR-0091 Amendment 2).
/// </summary>
[TestClass]
public sealed class S3ObjectStoreTests : IAsyncDisposable
{
    private readonly S3CompatibleTestServer _server = new();

    private static readonly S3StoreOptions QuickRetries = new() { RetryDelay = TimeSpan.FromMilliseconds(5) };

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [TestMethod]
    public async Task Put_WithNoConditions_StillAsksTheStoreToCreateOnly()
    {
        var store = Store();

        await store.PutAsync(Key("blobs/data/ab/one"), Content("sealed"u8.ToArray()), PutConditions.None, CancellationToken.None);

        var put = Assert.ContainsSingle(_server.Requests.Where(request => request.Method == "PUT"));
        Assert.AreEqual("*", put.Headers["if-none-match"], "an unconditional put would let the API overwrite a sealed object");
    }

    [TestMethod]
    public async Task Put_ATransientRefusal_IsRetriedFromTheContentReadOnce()
    {
        var store = Store();
        var invocations = 0;
        _server.FailNext(2, 503, "SlowDown");

        var put = await store.PutAsync(
            Key("blobs/data/ab/retried"),
            _ =>
            {
                invocations++;
                return ValueTask.FromResult<Stream>(new MemoryStream("blob bytes"u8.ToArray()));
            },
            PutConditions.IfNotExists,
            CancellationToken.None);

        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        Assert.AreEqual(1, invocations, "the content is read once and resent, never fetched again");
        Assert.HasCount(3, _server.Requests.Where(request => request.Method == "PUT"));
        SequenceAssert.AreEqual("blob bytes"u8.ToArray(), _server.ObjectIn(Bucket, "root/blobs/data/ab/retried")!);
    }

    [TestMethod]
    public async Task Put_AConnectionDroppedUnanswered_IsRetried()
    {
        var store = Store();
        _server.DropNext();

        var put = await store.PutAsync(
            Key("index/delta/0001"), Content("delta"u8.ToArray()), PutConditions.IfNotExists, CancellationToken.None);

        Assert.AreEqual(PutOutcome.Created, put.Outcome);
    }

    [TestMethod]
    public async Task Put_ContentThatCannotSeek_IsReadOnce_AndArrivesWhole()
    {
        var store = Store();
        var payload = Enumerable.Range(0, 300_000).Select(value => (byte)(value * 7)).ToArray();
        _server.FailNext(1, 500, "InternalError");

        var put = await store.PutAsync(
            Key("blobs/data/cd/streamed"),
            _ => ValueTask.FromResult<Stream>(new ForwardOnlyStream(payload)),
            PutConditions.IfNotExists,
            CancellationToken.None);

        Assert.AreEqual(PutOutcome.Created, put.Outcome);
        SequenceAssert.AreEqual(payload, _server.ObjectIn(Bucket, "root/blobs/data/cd/streamed")!);
    }

    [TestMethod]
    [DataRow("SlowDown")]
    [DataRow("SlowDownWrite")]
    public async Task Put_ThrottledUntilTheRetriesRunOut_IsABusyStore_NamingTheStoresCode(string code)
    {
        // A throttle that outlasts this request's attempts is still a store
        // asking to be asked later: the next pass may find it serving, so it
        // is a gap that closes itself rather than a refusal (FR-QUOTA-001).
        // SlowDown is the API's own word; SlowDownWrite is one an
        // S3-compatible store uses for the same answer.
        var store = Store(options: new S3StoreOptions { MaxAttempts = 3, RetryDelay = TimeSpan.FromMilliseconds(5) });
        _server.FailNext(3, 503, code);

        var fault = await Assert.ThrowsExactlyAsync<StoreBusyException>(async () => await store.PutAsync(
            Key("blobs/data/ab/never"), Content([1, 2, 3]), PutConditions.IfNotExists, CancellationToken.None));

        Assert.IsInstanceOfType<StoreUnavailableException>(fault, "a busy store is unavailable, as one that does not answer is");
        Assert.Contains(code, fault.Message, StringComparison.Ordinal);
        Assert.HasCount(3, _server.Requests.Where(request => request.Method == "PUT"));
    }

    [TestMethod]
    [DataRow("XMinioStorageFull")]
    [DataRow("InsufficientCapacity")]
    public async Task Put_ToAStoreOutOfRoom_IsAFullStore_AndIsNotRetried(string code)
    {
        // 507, Insufficient Storage: the store has no room for the object,
        // which another attempt will not make. XMinioStorageFull is one
        // S3-compatible store's word for it and InsufficientCapacity
        // another's; the status is what they share (FR-QUOTA-001).
        var store = Store();
        _server.FailNext(1, 507, code);

        var fault = await Assert.ThrowsExactlyAsync<StoreFullException>(async () => await store.PutAsync(
            Key("blobs/data/ab/never"), Content([1, 2, 3]), PutConditions.IfNotExists, CancellationToken.None));

        Assert.IsInstanceOfType<StoreUnavailableException>(fault, "room made at the store lets the next pass go on, as at a full disk");
        Assert.Contains(code, fault.Message, StringComparison.Ordinal);
        Assert.ContainsSingle(_server.Requests.Where(request => request.Method == "PUT"));
        Assert.IsNull(_server.ObjectIn(Bucket, "root/blobs/data/ab/never"), "a refused put leaves no object, partial or whole");
    }

    [TestMethod]
    [DataRow(403, "QuotaExceeded")]
    [DataRow(400, "XMinioAdminBucketQuotaExceeded")]
    public async Task Put_OverTheStoresQuota_IsAQuota_AndIsNotRetried(int status, string code)
    {
        // A quota is a limit the store's owner set, and it holds until a
        // person raises it or keeps less there: a decision, not a gap, so it
        // is told apart from a full store and from a throttle
        // (FR-QUOTA-001). Each S3-compatible store that has one names it
        // with its own code and status.
        var store = Store();
        _server.FailNext(1, status, code);

        var fault = await Assert.ThrowsExactlyAsync<StoreQuotaExceededException>(async () => await store.PutAsync(
            Key("blobs/data/ab/never"), Content([1, 2, 3]), PutConditions.IfNotExists, CancellationToken.None));

        Assert.IsNotInstanceOfType<StoreUnavailableException>(fault, "a quota does not lift by itself");
        Assert.Contains(code, fault.Message, StringComparison.Ordinal);
        Assert.ContainsSingle(_server.Requests.Where(request => request.Method == "PUT"));
        Assert.IsNull(_server.ObjectIn(Bucket, "root/blobs/data/ab/never"), "a refused put leaves no object, partial or whole");
    }

    [TestMethod]
    public async Task AnyRequest_SignedWithTheWrongSecret_IsAFaultNamingTheCode_AndNeverTheSecret()
    {
        var store = new S3ObjectStore(
            new S3Location(_server.Endpoint, Bucket, _server.Region, "root"),
            new S3Credentials(_server.AccessKeyId, "not-the-secret-anyone-configured"),
            options: QuickRetries);

        // A read, because the API's answer to one carries the error's code;
        // its answer to a HEAD carries no body to say it in.
        var fault = await Assert.ThrowsAsync<IOException>(async () =>
            await store.OpenReadAsync(Key("descriptor"), range: null, CancellationToken.None));

        Assert.Contains("SignatureDoesNotMatch", fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not-the-secret", fault.ToString(), StringComparison.Ordinal);
        Assert.ContainsSingle(_server.Requests, "a refusal of the credentials is not retried: it will not change");
    }

    [TestMethod]
    public async Task OpenRead_ARangeStartingPastTheEnd_IsRangeNotSatisfiable()
    {
        var store = Store();
        await store.PutAsync(Key("blobs/data/ab/small"), Content(new byte[10]), PutConditions.IfNotExists, CancellationToken.None);

        using var read = await store.OpenReadAsync(Key("blobs/data/ab/small"), new ObjectRange(20, 5), CancellationToken.None);

        Assert.AreEqual(OpenReadOutcome.RangeNotSatisfiable, read.Outcome);
    }

    [TestMethod]
    public async Task OpenRead_ABodyCutShort_IsAnIOException_NeverAShortObject()
    {
        // A body that ends early must not read as a smaller object: the
        // reader treats an IOException as transient and a short blob as
        // damage, and only one of those is true here.
        var store = Store();
        var payload = Enumerable.Range(0, 64_000).Select(value => (byte)value).ToArray();
        await store.PutAsync(Key("blobs/data/ab/whole"), Content(payload), PutConditions.IfNotExists, CancellationToken.None);
        _server.TruncateNextBody();

        using var read = await store.OpenReadAsync(Key("blobs/data/ab/whole"), range: null, CancellationToken.None);
        Assert.AreEqual(OpenReadOutcome.Found, read.Outcome);

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer);
        });
    }

    [TestMethod]
    public async Task List_SpanningPages_ReturnsEveryKeyOnce_InOrdinalOrder()
    {
        var store = Store();
        _server.ListPageLimit = 2;
        string[] keys = ["index/delta/0005", "index/delta/0001", "index/delta/0003", "index/delta/0002", "index/delta/0004"];
        foreach (var key in keys)
        {
            await store.PutAsync(Key(key), Content([1]), PutConditions.IfNotExists, CancellationToken.None);
        }

        List<string> listed = [];
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("index/"), ListOptions.Default, CancellationToken.None))
        {
            listed.Add(entry.Key.Value);
        }

        SequenceAssert.AreEqual(keys.Order(StringComparer.Ordinal).ToArray(), listed.ToArray());
        Assert.IsGreaterThan(2, _server.Requests.Count(request => request.Method == "GET"), "the listing went past its first page");
    }

    [TestMethod]
    public async Task List_ResumedAfterAKey_AsksTheStoreToStartAfterIt()
    {
        // Resuming is a parameter of the request, not a walk from the first
        // page: a caller that resumes a long listing pays for the pages after
        // its position, never for the ones before it.
        var store = Store();
        foreach (var key in new[] { "blobs/data/aa/one", "blobs/data/bb/two", "blobs/data/cc/three" })
        {
            await store.PutAsync(Key(key), Content([1]), PutConditions.IfNotExists, CancellationToken.None);
        }

        List<string> listed = [];
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse("blobs/"), new ListOptions { ResumeAfter = "blobs/data/aa/one" }, CancellationToken.None))
        {
            listed.Add(entry.Key.Value);
        }

        SequenceAssert.AreEqual(["blobs/data/bb/two", "blobs/data/cc/three"], listed.ToArray());
        var asked = Assert.ContainsSingle(_server.Listings);
        Assert.Contains("start-after=root/blobs/data/aa/one", Uri.UnescapeDataString(asked.Target), StringComparison.Ordinal);
    }


    [TestMethod]
    public async Task List_FromAStoreThatIgnoresWhereToResume_StillStartsAfterThePointAsked()
    {
        // The request asks the store to start after the point. One that
        // lists from the start anyway costs the reading of what it repeats,
        // never a key the caller has passed (ADR-0012 Amendment 13).
        var store = Store();
        _server.ListPageLimit = 2;
        foreach (var key in new[] { "blobs/data/aa/one", "blobs/data/bb/two", "blobs/data/cc/three" })
        {
            await store.PutAsync(Key(key), Content([1]), PutConditions.IfNotExists, CancellationToken.None);
        }

        _server.IgnoresWhereToResume = true;
        List<string> listed = [];
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse("blobs/"), new ListOptions { ResumeAfter = "blobs/data/aa/one" }, CancellationToken.None))
        {
            listed.Add(entry.Key.Value);
        }

        SequenceAssert.AreEqual(["blobs/data/bb/two", "blobs/data/cc/three"], listed.ToArray());
    }

    [TestMethod]
    public async Task List_FromAStoreThatListsOutOfKeyOrder_IsRefused_NamingTheBucketAndTheKeys()
    {
        var store = Store();
        foreach (var key in new[] { "index/delta/0001", "index/delta/0002", "index/delta/0003" })
        {
            await store.PutAsync(Key(key), Content([1]), PutConditions.IfNotExists, CancellationToken.None);
        }

        _server.ListsOutOfOrder = true;
        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () =>
        {
            await foreach (var _ in store.ListAsync(ObjectPrefix.Parse("index/"), ListOptions.Default, CancellationToken.None))
            {
            }
        });

        Assert.StartsWith($"The bucket '{Bucket}' at ", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            " listed 'index/delta/0002' after 'index/delta/0003', out of the key order every listing must keep, so no listing of it can be read in step with another store's or resumed where it stopped. Use a store that lists its objects in key order for this destination.",
            refused.Message,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task List_Refused_IsTheBucketsRefusal_SaidWhole()
    {
        // A listing names no object, so a refusal of one is said of the
        // bucket in a sentence of its own, never with words in brackets where
        // an object's key would stand (NFR-UX-002, ADR-0031 Amendment 66).
        var store = Store();
        _server.FailNext(1, 403, "AccessDenied");

        var fault = await Assert.ThrowsExactlyAsync<IOException>(async () => await ListAllAsync(store));

        Assert.AreEqual(
            "The S3-compatible store refused a list of the bucket: 403 AccessDenied. Fault served by the test.",
            fault.Message);
    }

    [TestMethod]
    public async Task List_ThrottledUntilTheRetriesRunOut_IsABusyStore_SaidOfTheBucket()
    {
        var store = Store(options: new S3StoreOptions { MaxAttempts = 3, RetryDelay = TimeSpan.FromMilliseconds(5) });
        _server.FailNext(3, 503, "SlowDown");

        var fault = await Assert.ThrowsExactlyAsync<StoreBusyException>(async () => await ListAllAsync(store));

        Assert.AreEqual(
            "The S3-compatible store was too busy to serve a list of the bucket on any attempt: 503 SlowDown. "
            + "Fault served by the test. The next pass asks again.",
            fault.Message);
    }

    [TestMethod]
    public async Task List_FromAStoreOutOfRoom_IsAFullStore_SaidOfTheBucket()
    {
        var store = Store();
        _server.FailNext(1, 507, "XMinioStorageFull");

        var fault = await Assert.ThrowsExactlyAsync<StoreFullException>(async () => await ListAllAsync(store));

        Assert.AreEqual(
            "The S3-compatible store has no room: it answered a list of the bucket with 507 XMinioStorageFull. "
            + "Fault served by the test. Once room is made there, the next pass goes on from where this one stopped.",
            fault.Message);
    }

    [TestMethod]
    public async Task List_OverTheStoresQuota_IsAQuota_SaidOfTheBucket()
    {
        var store = Store();
        _server.FailNext(1, 403, "QuotaExceeded");

        var fault = await Assert.ThrowsExactlyAsync<StoreQuotaExceededException>(async () => await ListAllAsync(store));

        Assert.AreEqual(
            "The S3-compatible store's quota is crossed: it answered a list of the bucket with 403 QuotaExceeded. "
            + "Fault served by the test. Raise the quota, or keep less at this destination.",
            fault.Message);
    }

    [TestMethod]
    public async Task List_AnsweredWithAnArchivedObjectsCode_IsARefusalOfTheBucket_NeverAnArchivedObject()
    {
        // An archival storage class is an object's, and a listing names none,
        // so the code an archived object is refused with is, for a listing, a
        // refusal like any other (ADR-0103).
        var store = Store();
        _server.FailNext(1, 403, "InvalidObjectState");

        var fault = await Assert.ThrowsExactlyAsync<IOException>(async () => await ListAllAsync(store));

        Assert.AreEqual(
            "The S3-compatible store refused a list of the bucket: 403 InvalidObjectState. Fault served by the test.",
            fault.Message);
    }

    [TestMethod]
    public async Task List_SeesOnlyItsOwnRoot_AndAnswersKeysWithoutIt()
    {
        var mine = Store("site-a/repo-1");
        var theirs = Store("site-a/repo-10");
        await mine.PutAsync(Key("descriptor"), Content([1]), PutConditions.IfNotExists, CancellationToken.None);
        await theirs.PutAsync(Key("descriptor"), Content([2]), PutConditions.IfNotExists, CancellationToken.None);

        List<string> listed = [];
        await foreach (var entry in mine.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None))
        {
            listed.Add(entry.Key.Value);
        }

        Assert.AreEqual("descriptor", Assert.ContainsSingle(listed), "a sibling whose name begins with this root's is not under it");
    }

    [TestMethod]
    public async Task ListChildren_NamesEachFolderUnderTheRoot_Once()
    {
        var root = Store("site-a");
        await Store("site-a/aaaa").PutAsync(Key("descriptor"), Content([1]), PutConditions.IfNotExists, CancellationToken.None);
        await Store("site-a/aaaa").PutAsync(Key("blobs/data/ab/x"), Content([1]), PutConditions.IfNotExists, CancellationToken.None);
        await Store("site-a/bbbb").PutAsync(Key("descriptor"), Content([1]), PutConditions.IfNotExists, CancellationToken.None);

        List<string> children = [];
        await foreach (var child in root.ListChildrenAsync(CancellationToken.None))
        {
            children.Add(child);
        }

        SequenceAssert.AreEqual(new[] { "aaaa", "bbbb" }, children.ToArray());
    }

    [TestMethod]
    public void Location_ADirectoryBucket_IsRefused_NamingItAndWhatToUse()
    {
        var endpoint = new Uri("https://objects.example.net");
        var defect = S3Location.DefectOf(endpoint, "family-backups--usw2-az1--x-s3", "us-west-2", null);

        Assert.IsNotNull(defect);
        Assert.Contains("family-backups--usw2-az1--x-s3", defect, StringComparison.Ordinal);
        Assert.Contains("directory bucket", defect, StringComparison.Ordinal);
        Assert.Contains("general purpose bucket", defect, StringComparison.Ordinal);
        Assert.ThrowsExactly<ArgumentException>(() => new S3Location(endpoint, "family-backups--usw2-az1--x-s3", "us-west-2"));

        Assert.IsNull(S3Location.DefectOf(endpoint, "family--backups", "us-west-2", null));
        Assert.IsNull(S3Location.DefectOf(endpoint, "family-backups-x-s3", "us-west-2", null));
    }

    [TestMethod]
    public void Location_InClear_IsRefused_UnlessTheStoreIsThisMachine()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            new S3Location(new Uri("http://objects.example.net"), Bucket, "us-east-1"));

        _ = new S3Location(new Uri("http://127.0.0.1:9000"), Bucket, "us-east-1");
        _ = new S3Location(new Uri("http://localhost:9000"), Bucket, "us-east-1");
        _ = new S3Location(new Uri("https://objects.example.net"), Bucket, "us-east-1");
    }

    [TestMethod]
    public void Location_AddressesTheBucketByPathOrByHost_AsDeclared()
    {
        var endpoint = new Uri("https://objects.example.net:8443");

        Assert.AreEqual(
            "https://objects.example.net:8443/backups/site-a/descriptor",
            new S3Location(endpoint, "backups", "us-east-1", "site-a").ObjectUri("site-a/descriptor").AbsoluteUri);
        Assert.AreEqual(
            "https://backups.objects.example.net:8443/site-a/descriptor",
            new S3Location(endpoint, "backups", "us-east-1", "site-a", S3Addressing.VirtualHost)
                .ObjectUri("site-a/descriptor").AbsoluteUri);
    }

    [TestMethod]
    public async Task AnyRequest_ToAStoreNobodyAnswers_IsUnreachable_AfterItsRetries()
    {
        var store = new S3ObjectStore(
            new S3Location(new Uri($"http://127.0.0.1:{LoopbackPorts.Refused}"), Bucket, _server.Region),
            new S3Credentials(_server.AccessKeyId, _server.SecretAccessKey),
            options: QuickRetries);

        var fault = await Assert.ThrowsAsync<S3StoreUnreachableException>(async () =>
            await store.GetMetadataAsync(Key("descriptor"), CancellationToken.None));

        Assert.IsInstanceOfType<IOException>(fault, "unreachable is a fault every caller already handles");
    }

    [TestMethod]
    [DataRow("GLACIER")]
    [DataRow("DEEP_ARCHIVE")]
    [DataRow("INTELLIGENT_TIERING")]
    public async Task GetMetadata_AnObjectHeldOnlyInAnArchivalTier_IsArchived(string storageClass)
    {
        var store = Store();
        await store.PutAsync(Key("blobs/data/ab/cold"), Content(new byte[10]), PutConditions.IfNotExists, CancellationToken.None);
        _server.Archive(Bucket, "root/blobs/data/ab/cold", tier: storageClass);

        var held = await store.GetMetadataAsync(Key("blobs/data/ab/cold"), CancellationToken.None);

        Assert.IsTrue(held.Found);
        Assert.AreEqual(10L, held.Metadata!.Length);
        Assert.IsTrue(held.Metadata.Archived);
    }

    [TestMethod]
    public async Task GetMetadata_AnObjectWhoseRestoreIsUnderWay_IsStillArchived()
    {
        var store = Store();
        await store.PutAsync(Key("blobs/data/ab/cold"), Content(new byte[10]), PutConditions.IfNotExists, CancellationToken.None);
        _server.Archive(Bucket, "root/blobs/data/ab/cold", ArchiveState.Rehydrating);

        var held = await store.GetMetadataAsync(Key("blobs/data/ab/cold"), CancellationToken.None);

        Assert.IsTrue(held.Metadata!.Archived);
    }

    [TestMethod]
    public async Task GetMetadata_AnObjectWhoseRestoreHasFinished_IsNotArchived_AndReads()
    {
        var store = Store();
        await store.PutAsync(Key("blobs/data/ab/cold"), Content([1, 2, 3]), PutConditions.IfNotExists, CancellationToken.None);
        _server.Archive(Bucket, "root/blobs/data/ab/cold", ArchiveState.Rehydrated);

        var held = await store.GetMetadataAsync(Key("blobs/data/ab/cold"), CancellationToken.None);
        using var read = await store.OpenReadAsync(Key("blobs/data/ab/cold"), range: null, CancellationToken.None);

        Assert.IsFalse(held.Metadata!.Archived);
        using var copy = new MemoryStream();
        await read.Content!.CopyToAsync(copy);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, copy.ToArray());
    }

    [TestMethod]
    public async Task GetMetadata_AnObjectNeverArchived_IsNotArchived()
    {
        var store = Store();
        await store.PutAsync(Key("blobs/data/ab/warm"), Content(new byte[10]), PutConditions.IfNotExists, CancellationToken.None);

        Assert.IsFalse((await store.GetMetadataAsync(Key("blobs/data/ab/warm"), CancellationToken.None)).Metadata!.Archived);
    }

    [TestMethod]
    public async Task OpenRead_AnObjectHeldOnlyInAnArchivalTier_IsRefusedAsArchived_AndAskedOnce()
    {
        var store = Store();
        await store.PutAsync(Key("blobs/data/ab/cold"), Content(new byte[10]), PutConditions.IfNotExists, CancellationToken.None);
        _server.Archive(Bucket, "root/blobs/data/ab/cold");

        var refused = await Assert.ThrowsExactlyAsync<StoreObjectArchivedException>(
            () => store.OpenReadAsync(Key("blobs/data/ab/cold"), new ObjectRange(0, 5), CancellationToken.None).AsTask());

        Assert.Contains("archival", refused.Message, StringComparison.Ordinal);
        Assert.Contains("blobs/data/ab/cold", refused.Message, StringComparison.Ordinal);
        Assert.ContainsSingle(_server.Requests.Where(request => request.Method == "GET"));
    }

    [TestMethod]
    public async Task Delete_InABucketThatKeepsVersions_IsDeleted_AndSaysHowManyBytesItKept()
    {
        // Versioning, or the object lock that needs it: the API answers the
        // delete with success and a delete marker, and the bytes stay as an
        // earlier version that nothing lists or reads.
        var store = Store();
        await store.PutAsync(Key("snapshots/ab/old"), Content(new byte[37]), PutConditions.IfNotExists, CancellationToken.None);
        _server.KeepVersions(Bucket);

        var deleted = await store.DeleteAsync(Key("snapshots/ab/old"), DeleteConditions.None, CancellationToken.None);

        Assert.AreEqual(DeleteOutcome.Deleted, deleted.Outcome);
        Assert.AreEqual(37L, deleted.RetainedBytes, "the object's bytes are kept, and the store said so");
        Assert.IsFalse((await store.GetMetadataAsync(Key("snapshots/ab/old"), CancellationToken.None)).Found);
        Assert.AreEqual(37L, _server.EarlierVersionBytesIn(Bucket));
    }

    [TestMethod]
    public async Task Delete_InABucketThatKeepsNoVersions_KeepsNothing()
    {
        var store = Store();
        await store.PutAsync(Key("snapshots/ab/old"), Content(new byte[37]), PutConditions.IfNotExists, CancellationToken.None);

        var deleted = await store.DeleteAsync(Key("snapshots/ab/old"), DeleteConditions.None, CancellationToken.None);

        Assert.AreEqual(new DeleteResult(DeleteOutcome.Deleted), deleted);
        Assert.IsNull(deleted.RetainedBytes);
    }

    [TestMethod]
    public void Capabilities_DeclareWhatTheApiPromises()
    {
        var declared = S3ObjectStore.DeclaredCapabilities;

        Assert.IsTrue(declared.ArchivalTiers, "a lifecycle rule can move an object to an archival storage class");

        Assert.IsTrue(declared.ConditionalCreate);
        Assert.IsTrue(declared.RangedReads);
        Assert.AreEqual(ListingConsistency.Strong, declared.ListingConsistency);
        Assert.AreEqual(5L * 1024 * 1024 * 1024, declared.MaximumObjectSize, "one PUT carries at most 5 GiB");
        Assert.IsFalse(declared.MultipartUpload);
    }

    private const string Bucket = "provider-tests";

    private S3ObjectStore Store(string prefix = "root", S3StoreOptions? options = null)
    {
        _server.CreateBucket(Bucket);
        return new S3ObjectStore(
            new S3Location(_server.Endpoint, Bucket, _server.Region, prefix),
            new S3Credentials(_server.AccessKeyId, _server.SecretAccessKey),
            options: options ?? QuickRetries);
    }

    private static ObjectKey Key(string value) => ObjectKey.Parse(value);

    private static async Task ListAllAsync(S3ObjectStore store)
    {
        await foreach (var _ in store.ListAsync(ObjectPrefix.Parse("index/"), ListOptions.Default, CancellationToken.None))
        {
        }
    }

    private static Func<CancellationToken, ValueTask<Stream>> Content(byte[] bytes) =>
        _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false));

    /// <summary>Content that can be read once, front to back, as a pipe would give it.</summary>
    private sealed class ForwardOnlyStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes, writable: false);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
