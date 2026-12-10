namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The records kept in memory, which the VSS mechanism's tests stand in for
/// the registry with (ADR-0072 Amendment 10; FR-SNP-017), held to the
/// records' contract on every platform.
/// </summary>
[TestClass]
public sealed class MemoryShadowCopyRecordsTests : ShadowCopyRecordsContract
{
    private readonly MemoryShadowCopyRecords _records = new();

    private protected override IShadowCopyRecords Records => _records;
}

/// <summary>
/// Records kept in memory, as the VSS mechanism's tests keep them, which
/// refuse every call, saying why, where told to, as the registry's refuse a
/// key another account may change.
/// </summary>
internal sealed class MemoryShadowCopyRecords : IShadowCopyRecords
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Guid> _records = new(StringComparer.Ordinal);

    /// <summary>Why every call is refused, where it is.</summary>
    public string? Refusing { get; set; }

    public IReadOnlyDictionary<string, Guid> Read()
    {
        lock (_gate)
        {
            Refuse();
            return new Dictionary<string, Guid>(_records, StringComparer.Ordinal);
        }
    }

    public void Write(string name, Guid snapshot)
    {
        lock (_gate)
        {
            Refuse();
            _records[name] = snapshot;
        }
    }

    public void Remove(string name)
    {
        lock (_gate)
        {
            Refuse();
            _records.Remove(name);
        }
    }

    private void Refuse()
    {
        if (Refusing is { } why)
        {
            throw new IOException(why);
        }
    }
}
