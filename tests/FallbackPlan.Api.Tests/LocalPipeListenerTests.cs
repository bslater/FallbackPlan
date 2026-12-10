using System.IO.Pipes;
using System.Runtime.Versioning;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Api.Tests;

/// <summary>
/// A service's pipe on Windows is never without an instance a client can take
/// while the service listens (FR-SVC-003, ADR-0028 §5). A pipe exists only
/// while one of its instances does, and a client finding none is told at once
/// that no service is listening (NFR-OPS-009), so a listener that offered its
/// next instance only after handing the last one on could be reported absent,
/// to a command run a moment after another, by a machine busy enough to delay
/// its accept loop.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
[PlatformCondition(TestPlatforms.Windows, "a named pipe's instances are Windows'")]
public sealed class LocalPipeListenerTests : IDisposable
{
    private readonly string _state = Path.Combine(
        Path.GetTempPath(), "fbp-api", Guid.NewGuid().ToString("n")[..12]);

    public LocalPipeListenerTests() => Directory.CreateDirectory(_state);

    [TestMethod]
    public async Task AClient_ArrivingWhileTheListenerIsLateToListenAgain_FindsAnInstanceToConnectTo()
    {
        using var handedOn = new ManualResetEventSlim();
        using var late = new ManualResetEventSlim();
        LocalServiceListener.AfterHandingOn = () =>
        {
            handedOn.Set();
            late.Wait(TimeSpan.FromSeconds(30));
        };

        await using var listener = LocalServiceListener.Start(new FakeService(), _state);
        try
        {
            using var first = new NamedPipeClientStream(".", listener.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
            await first.ConnectAsync(5_000);
            Assert.IsTrue(handedOn.Wait(TimeSpan.FromSeconds(10)), "the listener handed the first connection on");

            // The loop is held where a busy machine would hold it. The first
            // client still has its instance, so only an instance the listener
            // offered before handing that one on can take this one.
            using var second = new NamedPipeClientStream(".", listener.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
            await second.ConnectAsync(1_000);

            Assert.IsTrue(second.IsConnected);
        }
        finally
        {
            late.Set();
        }
    }

    [TestMethod]
    public async Task AClient_ThatLeavesTheInstanceItTookBeforeTheListenerComesBackForIt_LeavesTheServiceListening()
    {
        using var handedOn = new ManualResetEventSlim();
        using var late = new ManualResetEventSlim();
        var handOns = 0;
        LocalServiceListener.AfterHandingOn = () =>
        {
            if (Interlocked.Increment(ref handOns) == 1)
            {
                handedOn.Set();
                late.Wait(TimeSpan.FromSeconds(30));
            }
        };

        await using var listener = LocalServiceListener.Start(new FakeService(), _state);
        using var first = new NamedPipeClientStream(".", listener.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
        await first.ConnectAsync(5_000);
        Assert.IsTrue(handedOn.Wait(TimeSpan.FromSeconds(10)), "the listener handed the first connection on");

        // Takes the instance offered ahead and leaves it while the loop is
        // held, so the loop comes back to an instance whose client has gone.
        using (var leaving = new NamedPipeClientStream(".", listener.Address, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await leaving.ConnectAsync(1_000);
        }

        late.Set();

        using var next = new NamedPipeClientStream(".", listener.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
        await next.ConnectAsync(5_000);
        Assert.IsTrue(next.IsConnected);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
            // A pipe's directory may still be held as the listener goes.
        }
    }
}
