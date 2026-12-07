using FallbackPlan.Filesystem;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A change journal that always answers, naming one folder below each
/// root as changed since any place it gave.
/// </summary>
/// <remarks>
/// A backup reads the trees it builds on where it takes the folders its
/// change journal did not name as its last snapshot held them; one that
/// walks in full reads none. A real journal on a volume where other tests
/// make and delete folders may doubt, and its backup walk in full
/// (ADR-0187 Amendment 2), so a test about the trees a backup reads names
/// its changes with this one.
/// </remarks>
/// <param name="folder">The folder named, below each root.</param>
internal sealed class NamingJournal(string folder) : IChangeJournal
{
    private long _next = 100;

    public JournalPosition? PositionOf(string root) => new(@"\\?\Volume{test}\", 7, Interlocked.Increment(ref _next));

    public IReadOnlyList<ChangedFolder>? ChangedSince(JournalPosition since, IReadOnlyCollection<string> roots) =>
        [.. roots.Select(root => new ChangedFolder(root, folder))];
}
