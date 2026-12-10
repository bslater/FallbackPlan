using System.Runtime.InteropServices;
using FallbackPlan.SnapshotHelper;

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stopping.Cancel();
};
using var terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
{
    signal.Cancel = true;
    stopping.Cancel();
});

return await SnapshotHelperHost.RunAsync(args, Console.Out, Console.Error, stopping.Token).ConfigureAwait(false);
