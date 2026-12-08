namespace FallbackPlan.Agent;

/// <summary>
/// A direct-ship run could reach none of its set's destinations, so there is
/// nowhere to write a backup (ADR-0046 §4).
/// </summary>
/// <remarks>
/// An <see cref="IOException"/>, so a run a person asked for fails
/// recoverably, as a destination that would not take a write does. A
/// scheduled run is skipped over instead (ADR-0233 §3).
/// </remarks>
public sealed class NoDestinationReachableException : IOException
{
    /// <summary>Creates the exception with no message.</summary>
    public NoDestinationReachableException()
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/>.</summary>
    public NoDestinationReachableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/> and the failure behind it.</summary>
    public NoDestinationReachableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception naming each destination the run tried.</summary>
    /// <param name="message">What a person who asked for the run is told.</param>
    /// <param name="tried">Each destination tried, and why it could not be written.</param>
    public NoDestinationReachableException(string message, IReadOnlyList<string> tried)
        : base(message)
    {
        Tried = tried;
    }

    /// <summary>
    /// Each destination the run tried and why it could not be written, as
    /// <c>'name': why</c>.
    /// </summary>
    public IReadOnlyList<string> Tried { get; } = [];
}
