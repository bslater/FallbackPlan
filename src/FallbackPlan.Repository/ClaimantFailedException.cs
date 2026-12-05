using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>
/// A file reused a segment another file in flight had claimed, and that file
/// failed before it appended the segment (ADR-0229 §5). The file's reference
/// would name a record nobody wrote, so none is returned; archived again, the
/// file writes the segment itself.
/// </summary>
/// <remarks>
/// An <see cref="IOException"/>, so that a walk that does not yet archive
/// again records it as the file's own failure and goes on, as it does any
/// read of the file that failed.
/// </remarks>
public sealed class ClaimantFailedException : IOException
{
    /// <summary>Creates the exception with no message.</summary>
    public ClaimantFailedException()
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/>.</summary>
    public ClaimantFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/> and the failure behind it.</summary>
    public ClaimantFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for the segment whose claimant failed.</summary>
    /// <param name="objectId">The segment's object.</param>
    public ClaimantFailedException(ObjectId objectId)
        : base(Strings.FormatArchiveSession_ClaimantFailed(objectId))
    {
        ObjectId = objectId;
    }

    /// <summary>The segment whose claimant failed.</summary>
    public ObjectId ObjectId { get; }
}
