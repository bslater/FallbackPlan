using System.Text;
using System.Text.Json;
using Bodu;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Domain;

namespace FallbackPlan.Agent;

/// <summary>
/// Why each set's last backup read a root live rather than through a volume
/// snapshot (ADR-0072 Amendment 7): one file per set under
/// <c>&lt;state&gt;/read-live/</c>, by the set's id, replaced atomically, and
/// none where that backup gave no reason. A file that does not read says
/// nothing, which costs the set's status the reasons until its next backup.
/// </summary>
internal sealed class ReadLiveStore(string stateDirectory)
{
    private string Root => Path.Combine(stateDirectory, "read-live");

    /// <summary>The reasons the set's last backup gave, or null where it gave none or nothing reads.</summary>
    public IReadOnlyList<string>? Read(string setId)
    {
        var path = PathFor(setId);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(AtomicFile.ReadAllText(path));
            var reasons = document.RootElement.GetProperty("reasons").EnumerateArray()
                .Select(reason => reason.GetString() ?? throw new FormatException(Strings.ReadLiveStore_ReasonNotText))
                .ToList();
            return reasons.Count > 0 ? reasons : null;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps the reasons a backup gave for reading live, or lets go of what an
    /// earlier one kept where this one gave none.
    /// </summary>
    public void Keep(string setId, IReadOnlyList<string> reasons)
    {
        var path = PathFor(setId);
        if (reasons.Count == 0)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("reasons");
            foreach (var reason in reasons)
            {
                writer.WriteStringValue(reason);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        AtomicFile.WriteAllText(path, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    private string PathFor(string setId)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(setId);
        if (setId.Length != 32 || !setId.All(Uri.IsHexDigit))
        {
            throw new ArgumentException(Strings.FormatReadLiveStore_SetIdNotHex(setId), nameof(setId));
        }

        return Path.Combine(Root, $"{setId.ToLowerInvariant()}.json");
    }
}
