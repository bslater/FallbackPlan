namespace FallbackPlan.Cli;

/// <summary>
/// What a verb asks that names a backup's files (FR-WOR-007), so the refusal
/// when no passphrase is named can say it in a sentence of its own.
/// </summary>
internal enum PassphraseAsk
{
    /// <summary>A restore, or a restore run resumed.</summary>
    Restore,

    /// <summary>A restore's plan, or a resumed run's.</summary>
    RestorePlan,

    /// <summary>The files a notice names.</summary>
    NoticeFiles,

    /// <summary>A comparison of a set with its last backup.</summary>
    Comparison,

    /// <summary>What a run changed.</summary>
    RunChanges,

    /// <summary>What a run could not read.</summary>
    RunFailures,

    /// <summary>A snapshot's directory listing.</summary>
    SnapshotListing,

    /// <summary>A restore run's receipt.</summary>
    Receipt,
}
