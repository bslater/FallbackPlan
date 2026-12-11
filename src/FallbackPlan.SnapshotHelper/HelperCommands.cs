using System.ComponentModel;
using System.Diagnostics;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>What a program the helper ran answered.</summary>
/// <param name="ExitCode">Its exit code.</param>
/// <param name="Output">What it wrote to its standard output.</param>
/// <param name="Error">What it wrote to its standard error.</param>
internal sealed record CommandOutcome(int ExitCode, string Output, string Error)
{
    /// <summary>Whether it exited 0.</summary>
    public bool Succeeded => ExitCode == 0;

    /// <summary>Everything it said, its error first, each trimmed, for a failure's words.</summary>
    public string Said => string.Join(" ", new[] { Error.Trim(), Output.Trim() }.Where(part => part.Length > 0)) is { Length: > 0 } said
        ? said
        : $"exit code {ExitCode}";
}

/// <summary>
/// Runs a program for the helper (ADR-0072 Amendment 14): by its full path,
/// with each argument passed as it is, no shell between.
/// </summary>
internal interface IHelperCommands
{
    /// <summary>Runs a program to its end.</summary>
    /// <param name="program">The program's full path.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="cancellationToken">Cancels the run, ending the program.</param>
    /// <returns>What it answered.</returns>
    ValueTask<CommandOutcome> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>
/// Runs programs as processes of the helper's own. One that cannot be started
/// is an <see cref="IOException"/> naming it, as a program's failure is.
/// </summary>
internal sealed class ProcessCommands : IHelperCommands
{
    /// <inheritdoc />
    public async ValueTask<CommandOutcome> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process? started;
        try
        {
            started = Process.Start(start);
        }
        catch (Win32Exception notStarted)
        {
            throw new IOException(Strings.FormatHelperCommands_NotStarted(program, notStarted.Message), notStarted);
        }

        using var process = started ?? throw new IOException(program);
        process.StandardInput.Close();

        // Both read at once: a program that fills one pipe while the other is
        // waited on never ends.
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new CommandOutcome(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }
}
