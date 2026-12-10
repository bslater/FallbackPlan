using Bodu;
using FallbackPlan.Filesystem.Local.Resources;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// Where the snapshot helper listens (ADR-0072 Amendment 3): a folder of its
/// own holding its socket on Linux and macOS, a named pipe on Windows.
/// </summary>
/// <remarks>
/// The default folder is under the system's run-time directory, which only
/// root may write, so no other account can listen there first. A pipe's name
/// is first come, so on Windows the agent asks who owns the pipe before it
/// asks anything else.
/// </remarks>
public static class SnapshotHelperAddress
{
    /// <summary>The helper's own address on this platform.</summary>
    public static string Default =>
        OperatingSystem.IsWindows() ? "fallbackplan-snapshot-helper"
        : OperatingSystem.IsMacOS() ? "/var/run/fallbackplan-snapshot-helper"
        : "/run/fallbackplan-snapshot-helper";

    /// <summary>The socket in a helper's folder.</summary>
    /// <param name="directory">The folder, as an address names it on Linux and macOS.</param>
    /// <returns>The socket's path.</returns>
    public static string SocketIn(string directory)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(directory);
        return Path.Combine(directory, "helper.sock");
    }
}

/// <summary>The snapshot helper, as the agent asks it: one request, one answer.</summary>
public interface ISnapshotHelper
{
    /// <summary>Asks the helper one thing.</summary>
    /// <param name="request">A <see cref="HelperMessage.Take"/>, a <see cref="HelperMessage.Release"/> or a <see cref="HelperMessage.Describe"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The helper's answer.</returns>
    /// <exception cref="SnapshotHelperUnavailableException">The helper could not be asked; the message says why.</exception>
    ValueTask<HelperMessage> AskAsync(HelperMessage request, CancellationToken cancellationToken);
}

/// <summary>
/// The snapshot helper could not be asked: none is installed, what listens
/// is not the helper, it does not admit this account, it did not answer in
/// time, or its answer could not be read or answered something else. The
/// message says which, in the words a root read live is logged with.
/// </summary>
public sealed class SnapshotHelperUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    public SnapshotHelperUnavailableException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">Why, in words a person can act on.</param>
    public SnapshotHelperUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">Why, in words a person can act on.</param>
    /// <param name="innerException">What the platform said.</param>
    public SnapshotHelperUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Nothing listens at the helper's address.</summary>
    /// <param name="cause">What the platform said, where it said anything.</param>
    /// <returns>The exception.</returns>
    public static SnapshotHelperUnavailableException NoHelper(Exception? cause = null) =>
        Of(Strings.SnapshotHelperClient_NoHelper, cause);

    /// <summary>The helper's address refused this account.</summary>
    /// <param name="cause">What the platform said.</param>
    /// <returns>The exception.</returns>
    public static SnapshotHelperUnavailableException NotAdmitted(Exception? cause = null) =>
        Of(Strings.SnapshotHelperClient_NotAdmitted, cause);

    /// <summary>What listens at the helper's address runs as an account that could not be the helper.</summary>
    /// <param name="who">That account, as the system names it, or null where it would not.</param>
    /// <returns>The exception.</returns>
    public static SnapshotHelperUnavailableException NotTheHelper(string? who) =>
        new(Strings.FormatSnapshotHelperClient_NotTheHelper(who ?? Strings.SnapshotHelperClient_Unnamed));

    /// <summary>The helper did not answer within the time the agent waits.</summary>
    /// <param name="seconds">That time, in seconds.</param>
    /// <returns>The exception.</returns>
    public static SnapshotHelperUnavailableException NoAnswer(string seconds) =>
        new(Strings.FormatSnapshotHelperClient_NoAnswer(seconds));

    /// <summary>The helper closed the connection without answering.</summary>
    /// <returns>The exception.</returns>
    public static SnapshotHelperUnavailableException ClosedUnanswered() =>
        new(Strings.SnapshotHelperClient_ClosedUnanswered);

    /// <summary>The helper's answer could not be read.</summary>
    /// <param name="cause">Why.</param>
    /// <returns>The exception.</returns>
    public static SnapshotHelperUnavailableException Unreadable(Exception cause)
    {
        ThrowHelper.ThrowIfNull(cause);
        return new(Strings.FormatSnapshotHelperClient_Unreadable(cause.Message), cause);
    }

    /// <summary>The helper answered, but not what was asked.</summary>
    /// <returns>The exception.</returns>
    public static SnapshotHelperUnavailableException AnsweredOtherwise() =>
        new(Strings.SnapshotHelperCapture_AnsweredOtherwise);

    private static SnapshotHelperUnavailableException Of(string message, Exception? cause) =>
        cause is null ? new(message) : new(message, cause);
}
