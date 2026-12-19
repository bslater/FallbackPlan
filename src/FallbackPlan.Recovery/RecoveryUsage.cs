namespace FallbackPlan.Recovery;

/// <summary>The recovery tool's help, as <c>--help</c> prints it.</summary>
internal static class RecoveryUsage
{
    /// <summary>Every verb with its options, and what the passphrase is.</summary>
    internal const string Text = """
        FallbackPlan standalone recovery tool

        usage:
          fallbackplan-recover open      --repo <path> --passphrase-env <VAR>
          fallbackplan-recover snapshots --repo <path> --passphrase-env <VAR>
                                         (newest first)
          fallbackplan-recover restore   --repo <path> --passphrase-env <VAR>
                                         --snapshot <hex> --output <dir>

        The passphrase is the whole credential: the archive's own descriptor
        carries everything else the derivation needs, so one passphrase opens
        every archive it wrote, wherever that archive is now — a destination
        folder, a drive, or a replica copied back from a peer.

        Every verb accepts --log-level <trace|debug|information|warning|
        error|critical|none>, which also reads FALLBACKPLAN_LOG_LEVEL. Logs
        go to standard error and nowhere else — this tool writes no file it
        was not asked to write (ADR-0043 §6).

        Every verb also accepts --diagnostic-bundle <file>, which writes one
        zip describing the run, however it ended: what the archive said, how
        far the run got and why it stopped, for whoever is helping. It holds
        no passphrase, key or salt, shortens identifiers and turns paths into
        short digests; add --include-paths to keep paths as they are, which
        the tool says before it starts. It never writes over a file that is
        already there.
        """;
}
