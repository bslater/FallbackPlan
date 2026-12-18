namespace FallbackPlan.Agent;

/// <summary>The agent's help, as <c>--help</c> prints it.</summary>
internal static class AgentUsage
{
    /// <summary>Every verb with its options, and what the service does with none.</summary>
    internal const string Text = """
        FallbackPlan service — scheduled backups, and the command surface clients talk to

        usage:
          fallbackplan-agent [run]  [--archives <root>] [--state <dir>]
                                    [--once] [--poll-seconds <n>]   (default 60)
                                    [--remote-interface <ip> --remote-port <n>]
          fallbackplan-agent setup  --archives <root> --state <dir> --passphrase-env <VAR>
                                    --acknowledge-loss --user <name> --password-env <VAR>
          fallbackplan-agent pair   --state <dir> --remote-interface <ip> --remote-port <n>
                                    [--label <name>] [--role stores-here|stores-for-us|both] [--quota <bytes>]
          fallbackplan-agent pairings --state <dir>
          fallbackplan-agent unpair --state <dir> --fingerprint <fp> [--to <host:port>] [--no-notify]
          fallbackplan-agent reattribute --state <dir> --repository <hex> --to <fingerprint>
          fallbackplan-agent acknowledge-claim --state <dir> --repository <hex>
          fallbackplan-agent install --archives <root> --state <dir> [--user <account>]
                                    [--name <svc>] [--target systemd|launchd|windows]
                                    [--remote-interface <ip> --remote-port <n>]
          fallbackplan-agent install --snapshot-helper [--user <account>] [--name <svc>]
                                    [--target systemd|launchd|windows]
          fallbackplan-agent sync   --archives <root> --state <dir>
                                    [--set <name>] [--destination <name>]
          fallbackplan-agent verify-destination --archives <root> --state <dir>
                                    [--set <name>] [--destination <name>] [--probe | --full]
          fallbackplan-agent drill  --archives <root> --state <dir>
                                    [--set <name>] [--destination <name>]
          fallbackplan-agent retention --archives <root> --state <dir> [--passphrase-env <VAR>] [--apply]
          fallbackplan-agent delete-snapshots --archives <root> --state <dir> --set <name>
                                    --snapshot <id> [--snapshot <id> ...] [--passphrase-env <VAR>] [--apply]
          fallbackplan-agent notices --state <dir> [--ack <id>]
          fallbackplan-agent receipts --state <dir> [--kind deletion|replication] [--set <name>]
                                    [--repository <hex>] [--limit <n>] [--json]
          fallbackplan-agent upgrade-format --state <dir> --set <name>

        Every verb accepts --log-level <trace|debug|information|warning|
        error|critical|none>, which also reads from FALLBACKPLAN_LOG_LEVEL
        when the flag is absent (ADR-0043 §6). Logs go to <state>/logs;
        `run` echoes them to the console as well.

        With no arguments the service simply starts: --archives and
        --state default to the machine's data directory —
        %ProgramData%\FallbackPlan on Windows, /var/lib/fallbackplan
        on Linux, /Library/Application Support/FallbackPlan on macOS
        (falling back to the user profile only where that cannot be
        created) — overridable by FALLBACKPLAN_ARCHIVES and
        FALLBACKPLAN_STATE. Every process of the installation shares
        the same default, so the web console and the CLI find this
        service with no path arguments either. Name the paths only
        to aim at a specific installation.

        Backup sets, their destinations and their schedules come from
        <state>/config.json. A set keeps only its metadata on this
        machine, under <state>/sets/<set id> (ADR-0046); --archives
        names where an older build kept a set's staging archive, as
        <root>/<set id>, which the service migrates and retires
        (ADR-0233). Missed runs coalesce to one catch-up run per set
        (ADR-0027 §1).

        `setup` gives a fresh installation the passphrase everything derives
        from (ADR-0044). It is for headless installs with no browser; the
        console runs the same ceremony with the warnings spelled out.
        Derivation happens here and only the sealed bundle reaches the
        service, so the passphrase is named by environment variable and
        never appears on the command line. It runs exactly once: a v2
        passphrase can never be changed, so a second attempt is refused
        rather than obeyed. --acknowledge-loss is required, because losing
        the passphrase makes every backup unrecoverable and there is no
        reset, no export and no support path. The passphrase is the whole
        recovery credential (ADR-0060): there is no kit to write, and a
        recovery needs only the passphrase and reach to an archive.

        The service never holds the passphrase (ADR-0042 §5): after
        `setup` it opens every archive with the stored write credential,
        which publishes and cannot read content back. Scheduled backups
        therefore run with nobody present and nothing to unlock.

        While it runs the service holds the writer role for <dir> exclusively,
        and listens on a local socket or named pipe there. It listens on no
        network port: the remote binding is off until explicitly enabled
        (ADR-0028 §5).

        `install` prints the definition that registers this agent with the
        operating system's service manager — a systemd unit, a launchd job,
        or the Windows `sc.exe` commands (default: this platform). It only
        prints it; nothing is changed. Run `setup` first, as the account
        the service will run as, so the credential it leaves behind is
        readable at boot (ADR-0033). With --snapshot-helper it prints the
        snapshot helper's instead: a second service, beside this one,
        running as root or LocalSystem and admitting the account this
        service runs as by the same --user, --name and --target. It is
        optional: only a set that asks reads through a volume snapshot,
        and it reads live where the helper cannot give it one (ADR-0072).

        `sync` converges declared destinations now, outside the schedule
        (ADR-0034 §3): one pass per matching (set, destination) pair,
        reported from the sync ledger. `retention` runs one pass per set
        — the report either way, tombstones and sweep only with --apply
        (FR-GC-005). On a set-up installation --apply needs
        --passphrase-env: the service holds the key that publishes, not
        the key that authorises a deletion, and the passphrase derives
        that authority for the one run (ADR-0055).

        `delete-snapshots` deletes the snapshots named, by the hex ids
        the console and `fallbackplan snapshots` list, from this machine
        and from every copy of the set (ADR-0080): without --apply it says
        what would go and where each is held; with it, it needs
        --passphrase-env as `retention --apply` does. A set keeps at
        least one complete snapshot, and a copy that cannot be reached
        holds the deletion until it can; asking again finishes it.

        `reattribute` is this machine's operator re-pointing a replica a
        peer stores here at a different paired device (ADR-0053 §3) —
        for a replica attributed before its owner's claim key was
        published, which the passphrase alone cannot claim back. A
        replica that carries a claim key is refused: its owner claims it
        with the passphrase. Through the running service when one is
        listening; directly on the ledger otherwise.

        `acknowledge-claim` is this machine's operator accepting a claim
        that moved a replica stored here to a rebuilt machine
        (FR-DR-005). The claimant could read it at once; until the
        claim is acknowledged, its retention instructions are refused
        and nothing is deleted. Acknowledge only a claim you recognise:
        a claim proves the passphrase, and a passphrase can be stolen.
        Routed like `reattribute`.
        """;
}
