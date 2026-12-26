using Bodu;

namespace FallbackPlan.Domain;

/// <summary>
/// The lines an answer says, kept both ways (ADR-0238 Amendment 9): each as a
/// plain reader prints it, and in the pieces a page marks with the languages
/// they were said in.
/// </summary>
public sealed class SaidLines
{
    private readonly List<IReadOnlyList<SaidPart>> _said = [];

    /// <summary>Each line, its pieces joined, in the order said.</summary>
    public IReadOnlyList<string> Lines => [.. _said.Select(SaidPart.Joined)];

    /// <summary>Each line's pieces, in the order said.</summary>
    public IReadOnlyList<IReadOnlyList<SaidPart>> Parts => [.. _said];

    /// <summary>A line said now that quotes nothing.</summary>
    /// <param name="line">The line.</param>
    public void Add(string line) => _said.Add(SaidPart.Whole(line));

    /// <summary>A line already in its pieces.</summary>
    /// <param name="line">The line's pieces, in order.</param>
    public void Add(IReadOnlyList<SaidPart> line)
    {
        ThrowHelper.ThrowIfNull(line);
        _said.Add(line);
    }

    /// <summary>Lines said now that quote nothing.</summary>
    /// <param name="lines">The lines, in order.</param>
    public void AddRange(IEnumerable<string> lines)
    {
        ThrowHelper.ThrowIfNull(lines);
        foreach (var line in lines)
        {
            Add(line);
        }
    }

    /// <summary>Lines already in their pieces.</summary>
    /// <param name="lines">Each line's pieces, in order.</param>
    public void AddRange(IEnumerable<IReadOnlyList<SaidPart>> lines)
    {
        ThrowHelper.ThrowIfNull(lines);
        foreach (var line in lines)
        {
            Add(line);
        }
    }
}
