using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The helper's pipe on Windows is never without an instance a caller can take
/// while the helper listens (ADR-0072 Amendment 10; FR-SNP-017). A pipe exists
/// only while one of its instances does, and the agent reads a pipe it cannot
/// find as no helper installed, so a helper that offered its next instance only
/// after handing the last one on could be read as absent by an agent asking
/// again as soon as it was answered, on a machine busy enough to delay the
/// helper's accept loop.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
[PlatformCondition(TestPlatforms.Windows, "a named pipe's instances are Windows'")]
public sealed class HelperPipeInstanceTests
{
    /// <summary>Every connection the helper serves at once, free: the one just handed on has been answered and closed.</summary>
    private const int AllConnectionsFree = 4;

    [TestMethod]
    public async Task AnAgentAskingAgainAsSoonAsItIsAnswered_WhileTheHelperIsLateToListenAgain_IsAnswered()
    {
        using var handedOn = new ManualResetEventSlim();
        using var late = new ManualResetEventSlim();
        var handOns = 0;
        SnapshotHelperServer.AfterHandingOn = () =>
        {
            if (Interlocked.Increment(ref handOns) == 1)
            {
                handedOn.Set();
                late.Wait(TimeSpan.FromSeconds(30));
            }
        };

        // The loop is let go once the second ask has connected, so that ask
        // is served only through an instance offered before the loop was held.
        var asks = 0;
        SnapshotHelperClient.BeforeAsking = _ =>
        {
            if (Interlocked.Increment(ref asks) == 2)
            {
                late.Set();
            }

            return Task.CompletedTask;
        };

        await using var helper = await RunningHelper.StartAsync();
        try
        {
            var client = helper.Client();
            Assert.AreEqual(
                new HelperMessage.Takes("btrfs"), await client.AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None));
            Assert.IsTrue(handedOn.Wait(TimeSpan.FromSeconds(10)), "the helper handed the first connection on");
            await SnapshotHelperSurfaceTests.Eventually(() => helper.Server.FreeConnections == AllConnectionsFree);

            var again = await client.AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None);

            Assert.AreEqual(new HelperMessage.Takes("btrfs"), again);
        }
        finally
        {
            late.Set();
            SnapshotHelperClient.BeforeAsking = null;
        }
    }

    [TestMethod]
    public async Task ACallerThatLeavesTheInstanceItTookBeforeTheHelperComesBackForIt_LeavesTheHelperAnswering()
    {
        using var handedOn = new ManualResetEventSlim();
        using var late = new ManualResetEventSlim();
        var handOns = 0;
        SnapshotHelperServer.AfterHandingOn = () =>
        {
            if (Interlocked.Increment(ref handOns) == 1)
            {
                handedOn.Set();
                late.Wait(TimeSpan.FromSeconds(30));
            }
        };

        await using var helper = await RunningHelper.StartAsync();
        try
        {
            var client = helper.Client();
            await client.AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None);
            Assert.IsTrue(handedOn.Wait(TimeSpan.FromSeconds(10)), "the helper handed the first connection on");

            // Takes the instance offered ahead and leaves it while the loop is
            // held, so the loop comes back to an instance whose caller has gone.
            await (await RunningHelper.ConnectRawAsync(helper.Address)).DisposeAsync();
            late.Set();

            var next = await client.AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None);

            Assert.AreEqual(new HelperMessage.Takes("btrfs"), next);
        }
        finally
        {
            late.Set();
        }
    }
}
