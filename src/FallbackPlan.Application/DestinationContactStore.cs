using Bodu;
using FallbackPlan.Domain;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FallbackPlan.Application;

/// <summary>When the service first saw a destination and when it last answered (ADR-0233 §4).</summary>
public sealed record DestinationContact
{
    /// <summary>The destination's identifier, which a rename keeps.</summary>
    [JsonPropertyName("destination")]
    public required string DestinationId { get; init; }

    /// <summary>When the service first saw the destination declared, Unix milliseconds.</summary>
    [JsonPropertyName("first_seen_at")]
    public required ulong FirstSeenAt { get; init; }

    /// <summary>When a probe last reached it, Unix milliseconds; null when none has.</summary>
    [JsonPropertyName("answered_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ulong? AnsweredAt { get; init; }
}

/// <summary>The on-disk shape of <c>destination-contacts.json</c>.</summary>
internal sealed record DestinationContactFile
{
    /// <summary>The shape this file was written under.</summary>
    [JsonPropertyName("schema_version")]
    public required int SchemaVersion { get; init; }

    /// <summary>One record per destination.</summary>
    [JsonPropertyName("destinations")]
    public required List<DestinationContact>? Destinations { get; init; }
}

/// <summary>
/// When each destination was first seen and last reached by a probe:
/// <c>destination-contacts.json</c> beside the destination ledger, what the
/// offline warning measures from (ADR-0233 §4).
/// </summary>
/// <remarks>
/// A sync that reached a destination is on the ledger already, as a pair's
/// last success, and is not written again here. Sacrificial, as everything
/// beside the ledger is: losing it starts each destination's clock again
/// from the next pass, which delays a warning and never raises a false one.
/// </remarks>
public sealed class DestinationContactStore
{
    /// <summary>The shape this build writes.</summary>
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly List<DestinationContact> _records;
    private readonly Lock _gate = new();

    private DestinationContactStore(string path, List<DestinationContact> records)
    {
        _path = path;
        _records = records;
    }

    /// <summary>Opens (or creates) the store in <paramref name="stateDirectory"/>.</summary>
    /// <param name="stateDirectory">The directory holding <c>destination-contacts.json</c>.</param>
    public static DestinationContactStore Open(string stateDirectory)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(stateDirectory);
        Directory.CreateDirectory(stateDirectory);
        var path = Path.Combine(stateDirectory, "destination-contacts.json");
        if (!File.Exists(path))
        {
            return new DestinationContactStore(path, []);
        }

        try
        {
            var file = JsonSerializer.Deserialize<DestinationContactFile>(AtomicFile.ReadAllText(path), SerializerOptions);
            if (file is not null && file.SchemaVersion <= CurrentSchemaVersion)
            {
                return new DestinationContactStore(path, file.Destinations ?? []);
            }
        }
        catch (JsonException)
        {
            // Unreadable: started again, as a newer build's file is.
        }

        return new DestinationContactStore(path, []);
    }

    /// <summary>The destination's record, or null when the service has never seen it.</summary>
    /// <param name="destinationId">The destination.</param>
    public DestinationContact? Find(string destinationId)
    {
        lock (_gate)
        {
            return _records.Find(record => record.DestinationId == destinationId);
        }
    }

    /// <summary>Records that the destination is declared, keeping the first time it was.</summary>
    /// <param name="destinationId">The destination.</param>
    /// <param name="nowUnixMilliseconds">The clock.</param>
    /// <returns>The destination's record.</returns>
    public DestinationContact Seen(string destinationId, ulong nowUnixMilliseconds)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(destinationId);
        lock (_gate)
        {
            if (_records.Find(record => record.DestinationId == destinationId) is { } known)
            {
                return known;
            }

            var seen = new DestinationContact { DestinationId = destinationId, FirstSeenAt = nowUnixMilliseconds };
            _records.Add(seen);
            SaveLocked();
            return seen;
        }
    }

    /// <summary>Records that a probe reached the destination; an earlier time than the one held is ignored.</summary>
    /// <param name="destinationId">The destination.</param>
    /// <param name="nowUnixMilliseconds">The clock.</param>
    public void Answered(string destinationId, ulong nowUnixMilliseconds)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(destinationId);
        lock (_gate)
        {
            var index = _records.FindIndex(record => record.DestinationId == destinationId);
            if (index < 0)
            {
                _records.Add(new DestinationContact
                {
                    DestinationId = destinationId, FirstSeenAt = nowUnixMilliseconds, AnsweredAt = nowUnixMilliseconds,
                });
            }
            else if (_records[index].AnsweredAt is not { } held || held < nowUnixMilliseconds)
            {
                _records[index] = _records[index] with { AnsweredAt = nowUnixMilliseconds };
            }
            else
            {
                return;
            }

            SaveLocked();
        }
    }

    private void SaveLocked()
    {
        var file = new DestinationContactFile { SchemaVersion = CurrentSchemaVersion, Destinations = _records };
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(file, SerializerOptions));
    }
}
