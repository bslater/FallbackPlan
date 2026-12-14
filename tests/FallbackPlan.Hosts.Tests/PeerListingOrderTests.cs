using FallbackPlan.Agent;
using FallbackPlan.Protocol;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A peer's listing is held to its promises as it is read (NFR-COMP-005,
/// ADR-0012 Amendment 14). A peer is another machine, running another build or
/// none of ours, and its pages arrive over the wire as it sends them. Every
/// reader of a listing reads it as the contract states it: in ordinal key
/// order, starting after the point asked. A copy reads a peer's listing in
/// step with the source's, and a listing resumes after the last key of each
/// page.
/// </summary>
/// <remarks>
/// The session here is scripted, page by page, because a peer of this build
/// lists its own local replica in order, and so cannot be made to break the
/// contract. A peer that sends a page again, ignoring where it was asked to
/// resume, ran the hub's listing forever. The scripted session refuses its
/// thousandth page, so a listing that never ends fails as one.
/// </remarks>
[TestClass]
public sealed class PeerListingOrderTests
{
    private static readonly ObjectPrefix Blobs = ObjectPrefix.Parse("blobs/");

    [TestMethod]
    public async Task List_OverSeveralPages_YieldsEveryKey_AndResumesAfterEachPagesLast()
    {
        var session = new ScriptedSession((_, after) => after switch
        {
            "" => Page(more: true, "blobs/a", "blobs/b"),
            "blobs/b" => Page(more: false, "blobs/c"),
            _ => throw new AssertFailedException($"asked to resume after '{after}'"),
        });

        var keys = await ListAsync(new PeerRetrievalObjectStore(session), ListOptions.Default);

        CollectionAssert.AreEqual(new[] { "blobs/a", "blobs/b", "blobs/c" }, keys);
        CollectionAssert.AreEqual(new[] { "", "blobs/b" }, session.Asked);
    }

    [TestMethod]
    public async Task List_FromAPeerThatSendsAPageAgain_IsRefused_NamingThePeerAndTheKeys()
    {
        var session = new ScriptedSession((_, _) => Page(more: true, "blobs/a", "blobs/b"));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            () => ListAsync(new PeerRetrievalObjectStore(session), ListOptions.Default));

        Assert.Contains(session.Peer, refused.Message, StringComparison.Ordinal);
        Assert.Contains("'blobs/a' after 'blobs/b'", refused.Message, StringComparison.Ordinal);
        Assert.HasCount(2, session.Asked, "refused at the first key of the page sent again");
    }

    [TestMethod]
    public async Task List_FromAPeerThatListsOutOfKeyOrder_IsRefused_AndGivesNothingPastTheFault()
    {
        var session = new ScriptedSession((_, _) => Page(more: false, "blobs/a", "blobs/c", "blobs/b", "blobs/d"));
        var store = new PeerRetrievalObjectStore(session);
        var listed = new List<string>();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () =>
        {
            await foreach (var entry in store.ListAsync(Blobs, ListOptions.Default, CancellationToken.None))
            {
                listed.Add(entry.Key.Value);
            }
        });

        CollectionAssert.AreEqual(new[] { "blobs/a", "blobs/c" }, listed);
        Assert.Contains(session.Peer, refused.Message, StringComparison.Ordinal);
        Assert.Contains("'blobs/b' after 'blobs/c'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("key order", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task List_FromAPeerThatIgnoresWhereToResume_StillStartsAfterThePointAsked()
    {
        var session = new ScriptedSession((_, _) => Page(more: false, "blobs/a", "blobs/b", "blobs/c", "blobs/d"));

        var keys = await ListAsync(
            new PeerRetrievalObjectStore(session), new ListOptions { ResumeAfter = "blobs/b" });

        CollectionAssert.AreEqual(new[] { "blobs/c", "blobs/d" }, keys);
        CollectionAssert.AreEqual(new[] { "blobs/b" }, session.Asked, "the peer is still asked to resume there");
    }

    [TestMethod]
    public void APeer_IsNamedByItsDestinationAndItsAddress()
    {
        var named = PeerRetrievalClient.Describe("site-b", "peer.example", 7300);

        Assert.Contains("'site-b'", named, StringComparison.Ordinal);
        Assert.Contains("peer.example:7300", named, StringComparison.Ordinal);
    }

    private static async Task<List<string>> ListAsync(PeerRetrievalObjectStore store, ListOptions options)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(Blobs, options, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return keys;
    }

    private static RetrieveListPage Page(bool more, params string[] keys) =>
        new(keys, [.. keys.Select(_ => 16UL)], more);

    /// <summary>A retrieval session whose pages a test writes, and which refuses its thousandth.</summary>
    private sealed class ScriptedSession(Func<string, string, RetrieveListPage> pages) : IRetrievalSession
    {
        private const int MostPages = 1_000;

        public List<string> Asked { get; } = [];

        public string Peer => "The peer 'site-b' at peer.example:7300";

        public ValueTask<RetrieveListPage> ListPageAsync(string prefix, string after, CancellationToken cancellationToken)
        {
            Asked.Add(after);
            if (Asked.Count >= MostPages)
            {
                throw new InvalidOperationException(
                    $"The peer was asked for page {Asked.Count}, past the {MostPages} it answers in a test: a listing that does not end.");
            }

            return ValueTask.FromResult(pages(prefix, after));
        }

        public ValueTask<RetrieveData> ReadAsync(string key, ulong offset, ulong length, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new RetrieveData(false, 0, ReadOnlyMemory<byte>.Empty));
    }
}
