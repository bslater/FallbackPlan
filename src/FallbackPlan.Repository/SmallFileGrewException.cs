using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>
/// A file in flight read longer than the small-file bound (ADR-0229 §7): it
/// was scanned at no more than the bound and grew before it was read. It is
/// refused before anything of it is claimed, and archived again, alone, as
/// any other file is.
/// </summary>
/// <remarks>
/// Not an <see cref="IOException"/>: the file read without fault, and a walk
/// that took it for one would record it as the file's own failure, where it
/// is to be archived again.
/// </remarks>
public sealed class SmallFileGrewException : Exception
{
    /// <summary>Creates the exception with no message.</summary>
    public SmallFileGrewException()
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/>.</summary>
    public SmallFileGrewException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/> and the failure behind it.</summary>
    public SmallFileGrewException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a file that read longer than <paramref name="bound"/>.</summary>
    /// <param name="bound">The most a file in flight may hold, in bytes.</param>
    public SmallFileGrewException(int bound)
        : base(Strings.FormatArchiveSession_SmallFileGrew(bound))
    {
        Bound = bound;
    }

    /// <summary>The most a file in flight may hold, in bytes.</summary>
    public int Bound { get; }
}
