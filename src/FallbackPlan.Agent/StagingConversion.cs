using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Agent;

/// <summary>
/// Makes every staging set direct-ship (ADR-0233 §2), as a person's flip of
/// the storage shape does: the set's next open migrates its metadata, its
/// staging archive stays as a seed source, and the catch-up seeds its
/// destinations from it.
/// </summary>
internal static class StagingConversion
{
    /// <summary>
    /// Converts the staging sets <paramref name="configuration"/> names that
    /// <paramref name="isLive"/> does not hold, and saves the configuration.
    /// </summary>
    /// <param name="configurationPath">Where the configuration is saved.</param>
    /// <param name="configuration">The configuration as it was read.</param>
    /// <param name="isLive">Whether a set has a run in progress, which holds it until the run settles.</param>
    /// <param name="logger">Where each conversion is recorded.</param>
    /// <returns>The configuration as saved, and the sets it converted; the configuration unchanged when none.</returns>
    internal static (ClientConfiguration Configuration, IReadOnlyList<BackupSetConfiguration> Converted) Convert(
        string configurationPath,
        ClientConfiguration configuration,
        Func<string, bool> isLive,
        ILogger logger)
    {
        // The shape rule a person's flip meets holds here too. A live run's
        // archive would be swapped out beneath it, so such a set waits for a
        // pass after the run has settled. A set naming nowhere a run can
        // write would back up nothing once converted, where its staging
        // archive still takes each backup, so it keeps its shape until it
        // names somewhere.
        List<BackupSetConfiguration> converted =
        [
            .. configuration.BackupSets
                .Where(set => !set.DirectShip
                    && !isLive(set.Id)
                    && set.Destinations.Any(reference =>
                        ServiceCommandHandler.ShipsDirectly(configuration.FindDestination(reference.Ref))))
                .Select(set => set with { DirectShip = true }),
        ];
        if (converted.Count == 0)
        {
            return (configuration, []);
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
            return (configuration, []);
        }

        foreach (var set in converted)
        {
            Log.StagingSetConverted(logger, new LogLabel(set.Name));
        }

        return (saved, converted);
    }

    /// <summary>
    /// Converts at a pass: the sets with no live run, each let go of so its
    /// next open migrates it. The pass's own catch-up then seeds it, as every
    /// pass does a direct-ship set whose staging archive remains.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="configuration">The configuration the pass read.</param>
    /// <param name="cancellationToken">Cancels the letting go.</param>
    /// <returns>The configuration the rest of the pass works from.</returns>
    internal static async ValueTask<ClientConfiguration> ConvertAsync(
        ServiceRuntime runtime, ClientConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!runtime.Options.ConvertsStagingSets)
        {
            return configuration;
        }

        var (_, converted) = Convert(
            runtime.ConfigurationPath,
            configuration,
            setId => Scheduler.LiveBackupOf(runtime, setId) is not null,
            runtime.LoggerFor<ServiceRuntime>());

        // An archive a person's run opened as staging would otherwise go on
        // serving the converted set unmigrated.
        foreach (var set in converted)
        {
            await runtime.EvictArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
        }

        return converted.Count == 0 ? configuration : runtime.LoadConfiguration();
    }
}
