using FallbackPlan.Domain;
using FallbackPlan.Filesystem;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The real source, as a machine that named some accounts and groups
/// otherwise than this one does: each number given here is named so, and
/// every other as this machine names it. A test that restores on the machine
/// that backed up proves an ACL is translated only where its numbers' names
/// land on other numbers, so a direct backup's source is wrapped in this,
/// as <see cref="CloudStandIn"/> wraps it.
/// </summary>
internal sealed class NamingSource(IFileSystemSource inner, IReadOnlyDictionary<(AccountNameKind Kind, uint Number), string> names)
    : IFileSystemSource
{
    public SourceFilesystemInfo Probe(string rootPath) => inner.Probe(rootPath);

    public RevalidationProbe? Revalidate(ScanEntry entry) => inner.Revalidate(entry);

    public IAsyncEnumerable<ScanEvent> ScanAsync(string rootPath, ScanOptions options, CancellationToken cancellationToken) =>
        inner.ScanAsync(rootPath, options, cancellationToken);

    public Stream OpenRead(ScanEntry entry) => inner.OpenRead(entry);

    public Stream OpenAlternateStream(ScanEntry entry, string streamName) => inner.OpenAlternateStream(entry, streamName);

    public ulong? DeviceOf(string path) => inner.DeviceOf(path);

    public ScanEntry Detach(ScanEntry entry) => inner.Detach(entry);

    public string? FreeAgain(ScanEntry entry) => inner.FreeAgain(entry);

    public string? NameAccount(AccountNameKind kind, uint number) =>
        names.TryGetValue((kind, number), out var name) ? name : inner.NameAccount(kind, number);

    public AccountName? NameAccount(ReadOnlySpan<byte> sid) => inner.NameAccount(sid);
}
