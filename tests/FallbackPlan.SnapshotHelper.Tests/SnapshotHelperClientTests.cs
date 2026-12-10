using System.Net.Sockets;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The agent's end of the snapshot helper's boundary (ADR-0072 Amendment 3;
/// FR-SNP-017). On a Unix socket the helper knows its caller as it connects,
/// so it refuses one it does not admit before reading anything, and may close
/// before the request has gone. The agent still reads what it was told.
/// </summary>
[TestClass]
public sealed class SnapshotHelperClientTests
{
    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux | TestPlatforms.MacOs, "a Unix socket names its caller as it connects; a pipe does not")]
    public async Task AHelperThatAnswersAndClosesBeforeTheRequestIsSent_IsHeard_NotTakenForUnreadable()
    {
        var address = Path.Combine(Path.GetTempPath(), "fbp-shc-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(address);
        try
        {
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(SnapshotHelperAddress.SocketIn(address)));
            listener.Listen(1);

            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var serving = Task.Run(async () =>
            {
                using var accepted = await listener.AcceptAsync();
                await using var stream = new NetworkStream(accepted, ownsSocket: false);
                await SnapshotHelperProtocol.WriteAsync(
                    stream, new HelperMessage.Refused("the snapshot helper does not admit this account"), CancellationToken.None);
                accepted.Close();
                closed.SetResult();
            });

            // The agent connects, and the helper has answered and closed
            // before the request is written: what a busy machine does when
            // the helper refuses at once.
            SnapshotHelperClient.BeforeAsking = cancellationToken => closed.Task.WaitAsync(cancellationToken);
            try
            {
                var answer = await new SnapshotHelperClient(address).AskAsync(
                    new HelperMessage.Take("/somewhere"), CancellationToken.None);

                Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
                Assert.Contains("does not admit", refused.Reason, StringComparison.Ordinal);
            }
            finally
            {
                SnapshotHelperClient.BeforeAsking = null;
            }

            await serving;
        }
        finally
        {
            Directory.Delete(address, recursive: true);
        }
    }
}
