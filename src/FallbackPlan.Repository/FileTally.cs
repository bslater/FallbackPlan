namespace FallbackPlan.Repository;

/// <summary>
/// One planned file's share of what a run has backed up, from
/// <see cref="BackedUpTally.BeginFile"/> to <see cref="BackedUpTally.EndFile"/>:
/// its segments count against its own planned length, whatever other files
/// are in flight beside it (ADR-0229 §6).
/// </summary>
/// <remarks>Read and changed only under the tally's lock.</remarks>
internal sealed class FileTally
{
    internal FileTally(BackedUpTally owner, long budget)
    {
        Owner = owner;
        Budget = budget;
    }

    /// <summary>The tally this file's share is of.</summary>
    internal BackedUpTally Owner { get; }

    /// <summary>The file's length as the walk planned it.</summary>
    internal long Budget { get; }

    /// <summary>How much of <see cref="Budget"/> its segments have counted.</summary>
    internal long Counted { get; set; }

    /// <summary>Whether the rest of it was content the store already held.</summary>
    internal bool AlreadyStored { get; set; }

    /// <summary>
    /// The records appended by the end of this file's own last record, or of
    /// the record it last reused: where its end goes while later files are
    /// in flight.
    /// </summary>
    internal long Through { get; set; }

    /// <summary>
    /// Whether it reused a record another segment claimed and had not yet
    /// appended, whose place in the archive order this share does not know.
    /// </summary>
    internal bool AwaitedClaimant { get; set; }

    /// <summary>Which file this was to begin, counting from the run's first.</summary>
    internal long BegunAt { get; init; }

    /// <summary>Whether no other file was open when this one began.</summary>
    internal bool BegunAlone { get; init; }
}
