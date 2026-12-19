using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Cli.Resources;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Cli;

/// <summary>
/// The CLI's half of the passphrase gate (FR-WOR-007, ADR-0089; ADR-0042 §5):
/// a restore grant per set, derived here from the passphrase
/// <c>--passphrase-env</c> names under the facts the service publishes, proved
/// against each set's sealing key before anything is sent, and a restore
/// source opened under the grant of the set asked about. That source is what
/// the service asks of any verb that names a backup's files — the console's
/// ceremony, at the shell.
/// </summary>
internal static class GrantedSources
{
    /// <summary>
    /// Opens a source of the first set <paramref name="wanted"/> accepts whose
    /// grant the passphrase derives.
    /// </summary>
    /// <param name="client">The service.</param>
    /// <param name="passphraseEnvironmentVariable">The variable naming the passphrase; null when none was named.</param>
    /// <param name="ask">What was asked, for the refusal when no passphrase is named.</param>
    /// <param name="wanted">Which sets may answer, in the service's order.</param>
    /// <param name="cancellationToken">Cancels the open.</param>
    /// <returns>The opened source.</returns>
    /// <exception cref="CliFailureException">No passphrase named, none published to derive under, or it opens no wanted set.</exception>
    public static async ValueTask<RestoreSourceOpenedResult> OpenAsync(
        IFallbackPlanClient client,
        string? passphraseEnvironmentVariable,
        PassphraseAsk ask,
        Func<BackupSetDescriptor, bool> wanted,
        CancellationToken cancellationToken)
    {
        var opened = await OpenFirstAsync(
            client, passphraseEnvironmentVariable, ask, wanted, _ => true, cancellationToken).ConfigureAwait(false);
        return opened ?? throw new CliFailureException(Strings.GrantedSources_NoBackupSetAnswers);
    }

    /// <summary>
    /// Opens a source of whichever set's archive holds <paramref name="snapshotId"/>:
    /// a snapshot names no set a client can rely on — one a direct-mode backup
    /// wrote carries the archive's own identity — so each set the passphrase
    /// opens is tried in turn, and every source opened on the way is closed.
    /// </summary>
    /// <param name="client">The service.</param>
    /// <param name="passphraseEnvironmentVariable">The variable naming the passphrase; null when none was named.</param>
    /// <param name="ask">What was asked, for the refusal when no passphrase is named.</param>
    /// <param name="snapshotId">The snapshot, hex.</param>
    /// <param name="destination">
    /// The destination whose copy to open, as the console's source step opens
    /// it (ADR-0199 Amendment 9); null opens each set's own archive.
    /// </param>
    /// <param name="cancellationToken">Cancels the open.</param>
    /// <returns>The opened source.</returns>
    /// <exception cref="CliFailureException">
    /// No passphrase named, it opens no set, the service refuses the
    /// destination, or no copy holds the snapshot.
    /// </exception>
    public static async ValueTask<RestoreSourceOpenedResult> OpenHoldingAsync(
        IFallbackPlanClient client,
        string? passphraseEnvironmentVariable,
        PassphraseAsk ask,
        string snapshotId,
        string? destination,
        CancellationToken cancellationToken)
    {
        var opened = await OpenFirstAsync(
            client, passphraseEnvironmentVariable, ask, _ => true,
            source => source.Snapshots.Any(
                candidate => string.Equals(candidate.SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase)),
            cancellationToken, destination).ConfigureAwait(false);
        return opened ?? throw new CliFailureException(destination is null
            ? Strings.FormatGrantedSources_NoConfiguredSetsArchive(snapshotId)
            : Strings.FormatGrantedSources_DestinationHoldsNoSnapshot(destination, snapshotId));
    }

    /// <summary>Closes a source, best effort: the service's idle sweep reclaims one this never reaches.</summary>
    /// <param name="client">The service.</param>
    /// <param name="sourceId">The source.</param>
    public static async ValueTask CloseAsync(IFallbackPlanClient client, string sourceId)
    {
        try
        {
            await client.ExecuteAsync(new CloseRestoreSourceCommand(sourceId), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (ServiceConnectionException)
        {
        }
    }

    /// <summary>What the command line says when <paramref name="ask"/> is made with no passphrase named.</summary>
    /// <param name="ask">What was asked.</param>
    /// <returns>A sentence saying what the ask names, then how to name the passphrase.</returns>
    internal static string NeedsPassphrase(PassphraseAsk ask) => ask switch
    {
        PassphraseAsk.Restore => Strings.GrantedSources_RestoreNeedsPassphrase,
        PassphraseAsk.RestorePlan => Strings.GrantedSources_RestorePlanNeedsPassphrase,
        PassphraseAsk.NoticeFiles => Strings.GrantedSources_NoticeFilesNeedPassphrase,
        PassphraseAsk.Comparison => Strings.GrantedSources_ComparisonNeedsPassphrase,
        PassphraseAsk.RunChanges => Strings.GrantedSources_RunChangesNeedPassphrase,
        PassphraseAsk.RunFailures => Strings.GrantedSources_RunFailuresNeedPassphrase,
        PassphraseAsk.SnapshotListing => Strings.GrantedSources_SnapshotListingNeedsPassphrase,
        PassphraseAsk.Receipt => Strings.GrantedSources_ReceiptNeedsPassphrase,
        _ => throw new ArgumentOutOfRangeException(nameof(ask), ask, null),
    };

    /// <summary>What the command line says when the service will not open the copy at a destination named.</summary>
    /// <param name="destination">The destination named.</param>
    /// <param name="reason">The service's own words for why.</param>
    /// <returns>A sentence naming the destination, ending in the service's reason.</returns>
    internal static string RefusedAt(string destination, string reason) =>
        Strings.FormatGrantedSources_RefusedAtDestination(destination, reason);

    private static async ValueTask<RestoreSourceOpenedResult?> OpenFirstAsync(
        IFallbackPlanClient client,
        string? passphraseEnvironmentVariable,
        PassphraseAsk ask,
        Func<BackupSetDescriptor, bool> wanted,
        Func<RestoreSourceOpenedResult, bool> fits,
        CancellationToken cancellationToken,
        string? destination = null)
    {
        if (passphraseEnvironmentVariable is null)
        {
            throw new CliFailureException(NeedsPassphrase(ask));
        }

        var description = await AskAsync<ServiceDescriptionResult>(
            client, new DescribeServiceCommand(), cancellationToken).ConfigureAwait(false);
        if (description.RestoreGrantRecipient is not { Length: > 0 } recipientHex)
        {
            throw new CliFailureException(
                Strings.GrantedSources_ServicePublishesNoGrant);
        }

        var sets = await AskAsync<BackupSetsResult>(client, new ListBackupSetsCommand(), cancellationToken)
            .ConfigureAwait(false);

        // One derivation per distinct salt and cost, so the ordinary
        // installation runs Argon2id once; a set adopted from a destination
        // keeps the salt it was born under (ADR-0061) and is derived under it.
        var recipient = Convert.FromHexString(recipientHex);
        var bySalt = new Dictionary<string, (byte[] SealingPublicKey, string Grant)>(StringComparer.OrdinalIgnoreCase);
        using var passphrase = CliSession.ReadPassphrase(passphraseEnvironmentVariable);
        var derivedAny = false;
        var openedAny = false;
        foreach (var set in sets.Sets.Where(wanted))
        {
            if (FactsOf(set, description) is not { } facts)
            {
                continue;
            }

            derivedAny = true;
            var key = $"{facts.Salt}/{facts.Parameters.MemoryKiB}/{facts.Parameters.Iterations}/{facts.Parameters.Parallelism}";
            if (!bySalt.TryGetValue(key, out var derived))
            {
                using var authority = WriteOnlyDerivation.Derive(
                    passphrase, facts.Parameters, Convert.FromHexString(facts.Salt), KdfValidationMode.OpenRepository);
                derived = (
                    authority.Credential.SealingPublicKey.ToArray(),
                    Convert.ToHexStringLower(WriteOnlyProvisioning.SealGrant(recipient, authority.SealingPrivateKey)));
                bySalt[key] = derived;
            }

            if (!derived.SealingPublicKey.AsSpan().SequenceEqual(Convert.FromHexString(facts.SealingPublicKey)))
            {
                // Not this set's passphrase; the next may be adopted from
                // elsewhere and answer to it.
                continue;
            }

            openedAny = true;
            var answer = await client.ExecuteAsync(
                new OpenRestoreSourceCommand(set.Name, destination, Envelope: derived.Grant), cancellationToken)
                .ConfigureAwait(false);

            // A destination named and refused is the person's to hear in the
            // service's words, not a set passed over in silence.
            if (destination is not null && answer is ServiceError refused)
            {
                throw new CliFailureException(
                    RefusedAt(destination, refused.Message));
            }

            if (answer is not RestoreSourceOpenedResult opened)
            {
                continue;
            }

            if (fits(opened))
            {
                return opened;
            }

            await CloseAsync(client, opened.SourceId).ConfigureAwait(false);
        }

        if (derivedAny && !openedAny)
        {
            throw new CliFailureException(
                Strings.GrantedSources_PassphraseDoesNotReproduce);
        }

        return null;
    }

    /// <summary>The facts a set derives under: its own when it publishes them, the installation's otherwise.</summary>
    private static (string Salt, Argon2Parameters Parameters, string SealingPublicKey)? FactsOf(
        BackupSetDescriptor set, ServiceDescriptionResult description) =>
        set is { KdfSalt.Length: > 0, KdfMemoryKib: { } memory, KdfIterations: { } iterations, KdfParallelism: { } lanes, SealingPublicKey.Length: > 0 }
            ? (set.KdfSalt, new Argon2Parameters { MemoryKiB = memory, Iterations = iterations, Parallelism = lanes }, set.SealingPublicKey)
            : description is { KdfSalt.Length: > 0, KdfMemoryKib: { } installationMemory, KdfIterations: { } installationIterations, KdfParallelism: { } installationLanes, SealingPublicKey.Length: > 0 }
                ? (description.KdfSalt,
                    new Argon2Parameters { MemoryKiB = installationMemory, Iterations = installationIterations, Parallelism = installationLanes },
                    description.SealingPublicKey)
                : null;

    private static async ValueTask<TResult> AskAsync<TResult>(
        IFallbackPlanClient client, ServiceCommand command, CancellationToken cancellationToken)
        where TResult : ServiceResult
    {
        var result = await client.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            ServiceError error => throw new CliFailureException(error.Message),
            TResult expected => expected,
            _ => throw new CliFailureException(Strings.FormatGrantedSources_ServiceAnswered(result.GetType().Name)),
        };
    }
}
