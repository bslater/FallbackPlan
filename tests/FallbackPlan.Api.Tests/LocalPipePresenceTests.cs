using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Api.Tests;

/// <summary>
/// A client on Windows asks whether the service's pipe exists before it
/// connects, so that a machine with no service answers at once (NFR-OPS-009).
/// The answer must be yes whenever the pipe is there, whatever other pipes on
/// the machine are being made and closed meanwhile: a no sends every CLI verb
/// to "no service is listening" against a service that is (FR-SVC-003).
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
[PlatformCondition(TestPlatforms.Windows, "a named pipe is the local endpoint only on Windows")]
public sealed class LocalPipePresenceTests : IDisposable
{
    private readonly string _state = Path.Combine(
        Path.GetTempPath(), "fbp-api", Guid.NewGuid().ToString("n")[..12]);

    public LocalPipePresenceTests() => Directory.CreateDirectory(_state);

    [TestMethod]
    public async Task AListeningServicesPipe_IsFound_WhilePipesMadeBeforeItAreClosed()
    {
        // Pipes made before the service's and closed while a client looks, as
        // concurrent test classes do to one another's listeners: enough of
        // them that listing the namespace takes many reads, closed a couple of
        // milliseconds apart so that closes fall between those reads.
        var older = new Queue<NamedPipeServerStream>(Enumerable.Range(0, 1024).Select(_ => NewPipe()));
        await using var listener = LocalServiceListener.Start(new FakeService(), _state);

        using var stop = new CancellationTokenSource();
        var churn = Task.Run(() =>
        {
            var clock = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested && older.TryDequeue(out var pipe))
            {
                pipe.Dispose();
                var next = clock.Elapsed + TimeSpan.FromMilliseconds(2);
                while (clock.Elapsed < next)
                {
                    Thread.SpinWait(64);
                }
            }
        });

        var asked = 0;
        var missed = 0;
        try
        {
            while (!churn.IsCompleted || asked < 500)
            {
                asked++;
                if (!LocalEndpoint.Exists(_state))
                {
                    missed++;
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            await churn;
            while (older.TryDequeue(out var pipe))
            {
                pipe.Dispose();
            }
        }

        Assert.AreEqual(0, missed, $"the service's pipe was there for all {asked} asks");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
            // A temporary directory left behind is not this test's failure.
        }
    }

    private static NamedPipeServerStream NewPipe() => new(
        $"fbp-older-{Guid.NewGuid():n}", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
}
