using FallbackPlan.SnapshotHelper;

// The process entry point, and nothing else: how the operating system starts
// and stops the helper — a console, systemd, launchd, or the Windows SCM — is
// SnapshotHelperProcess's concern (ADR-0072 Amendment 5).
return await SnapshotHelperProcess.RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
