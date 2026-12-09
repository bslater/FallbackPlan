using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Agent;

/// <summary>
/// Writes every staging set back into the configuration as shipping straight
/// to its destinations (ADR-0233 §2). Nothing the service does with a set
/// reads its shape from the file (§1), so this keeps the file saying what the
/// service does: the set's first open migrates the staging archive an older
/// build left, which stays as a seed source the catch-up seeds its
/// destinations from.
/// </summary>
internal static class StagingConversion
{
    /// <summary>
    /// Converts the staging sets <paramref name="configuration"/> names, and
    /// saves the configuration.
    /// </summary>
    /// <param name="configurationPath">Where the configuration is saved.</param>
    /// <param name="configuration">The configuration as it was read.</param>
    /// <param name="logger">Where each conversion is recorded.</param>
    /// <returns>The configuration as saved; the configuration unchanged when it names none, or will not save.</returns>
    internal static ClientConfiguration Convert(
        string configurationPath, ClientConfiguration configuration, ILogger logger)
    {
        // A set naming nowhere a run can write is converted all the same: no
        // set stages (ADR-0233 §1), and its scheduled runs are skipped until
        // it names somewhere (§3).
        List<BackupSetConfiguration> converted =
        [
            .. configuration.BackupSets
                .Where(set => !set.DirectShip)
                .Select(set => set with { DirectShip = true }),
        ];
        if (converted.Count == 0)
        {
            return configuration;
        }

        var byId = converted.ToDictionary(set => set.Id, StringComparer.Ordinal);
        var saved = configuration with
        {
            BackupSets = [.. configuration.BackupSets.Select(set => byId.GetValueOrDefault(set.Id, set))],
        };

        try
        {
            saved.Save(configurationPath);
        }
        catch (Exception exception) when (exception is ClientStateException or IOException or UnauthorizedAccessException)
        {
            Log.StagingSetsNotConverted(logger, converted.Count, exception.Message);
            return configuration;
        }

        foreach (var set in converted)
        {
            Log.StagingSetConverted(logger, new LogLabel(set.Name));
        }

        return saved;
    }
}
