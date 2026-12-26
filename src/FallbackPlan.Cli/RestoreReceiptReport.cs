using System.Globalization;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Cli.Resources;
using FallbackPlan.Domain;
using FallbackPlan.Restore;

namespace FallbackPlan.Cli;

/// <summary>
/// What <c>restore-receipts</c> prints (FR-RST-004, ADR-0124): the restore
/// receipts a state directory keeps, by the service or in direct mode alike,
/// each run newest first with what it did and where it wrote, or one run's
/// receipt whole as it was kept. Through a paired service (ADR-0128), the
/// receipts it keeps, and one run's files it did not restore through the
/// passphrase.
/// </summary>
internal static class RestoreReceiptReport
{
    /// <summary>
    /// Writes the receipts kept under <paramref name="stateDirectory"/>, the
    /// newest <paramref name="limit"/> where one is given, and how many are kept.
    /// </summary>
    public static void WriteKept(TextWriter output, string stateDirectory, int? limit)
    {
        var directory = Path.Combine(stateDirectory, "receipts");
        var kept = RestoreReceipt.ReadKept(directory);
        if (kept.Count == 0)
        {
            output.WriteLine(Strings.FormatRestoreReceiptReport_NoneKeptUnder(directory));
            return;
        }

        IReadOnlyList<KeptRestoreReceipt> shown = limit is { } most ? [.. kept.Take(most)] : kept;
        foreach (var entry in shown)
        {
            if (entry.Receipt is not { } receipt)
            {
                output.WriteLine(Strings.FormatRestoreReceiptReport_Unreadable(entry.Run, entry.Problem));
                continue;
            }

            WriteHead(
                output,
                entry.Run,
                receipt.Outcome.ToString(),
                receipt.CompletedAt,
                receipt.SnapshotId,
                receipt.Set,
                Counts(
                    receipt.Items.Count(item => item.Outcome == "restored"),
                    receipt.Items.Count(item => item.FoundInPlace),
                    receipt.Items.Count(item => item.ResumedAt > 0),
                    receipt.Items.Count(item => item.Outcome == "skipped"),
                    receipt.Items.Count(item => item.Outcome == "failed"),
                    receipt.Items.Count(item => item.Outcome == "degraded"),
                    RestoreEarlierVersions.RestoredIn(receipt.Items).Count,
                    receipt.ReadBytes,
                    CopiesOf(receipt)),
                receipt.WrittenTo);
        }

        output.WriteLine(shown.Count == kept.Count
            ? kept.Count == 1
                ? Strings.FormatRestoreReceiptReport_OneKeptUnder(directory)
                : Strings.FormatRestoreReceiptReport_KeptUnder(OperationGateway.Count(kept.Count), directory)
            : Strings.FormatRestoreReceiptReport_NewestKeptUnder(
                OperationGateway.Count(shown.Count), OperationGateway.Count(kept.Count), directory));
    }

    /// <summary>
    /// Writes the receipts kept under <paramref name="stateDirectory"/> as
    /// JSON (ADR-0141), the newest <paramref name="limit"/> where one is
    /// given, each as the service answers it (contract 1.73, ADR-0125), so a
    /// script reads a state directory's listing and a paired service's alike.
    /// </summary>
    public static void WriteKeptJson(TextWriter output, string stateDirectory, int? limit)
    {
        var kept = RestoreReceipt.ReadKept(Path.Combine(stateDirectory, "receipts"));
        var shown = limit is { } most ? kept.Take(most) : kept;
        output.WriteLine(JsonSerializer.Serialize(
            new RestoreReceiptsResult([.. shown.Select(Describe)], kept.Count), FrameCodec.SerializerOptions));
    }

    /// <summary>
    /// Writes the receipts a paired service keeps as JSON, as it answers them
    /// (ADR-0141), the newest <paramref name="limit"/> where one is given.
    /// </summary>
    /// <returns>The exit code.</returns>
    public static async Task<int> WriteServiceKeptJsonAsync(
        TextWriter output, IFallbackPlanClient client, int? limit, CancellationToken cancellationToken)
    {
        var listed = await AskAsync<RestoreReceiptsResult>(client, new ListRestoreReceiptsCommand(limit), cancellationToken)
            .ConfigureAwait(false);
        output.WriteLine(JsonSerializer.Serialize(listed, FrameCodec.SerializerOptions));
        return 0;
    }

    /// <summary>
    /// Writes the receipt <paramref name="run"/> kept under
    /// <paramref name="stateDirectory"/>, whole and as it was kept.
    /// </summary>
    /// <exception cref="CliFailureException">When the name is not a run's, or the run kept no receipt there.</exception>
    public static void WriteRun(TextWriter output, string stateDirectory, string run)
    {
        // Checked before it is joined to a path: what is not a run's name
        // could name any file the state directory holds, or one outside it.
        RefuseUnlessARun(run);

        var directory = Path.Combine(stateDirectory, "receipts");
        var path = Path.Combine(directory, $"{run}.json");
        if (!File.Exists(path))
        {
            throw new CliFailureException(Strings.FormatRestoreReceiptReport_NoReceiptKept(run, directory));
        }

        output.WriteLine(AtomicFile.ReadAllText(path).TrimEnd());
    }

    /// <summary>
    /// Lets the receipt <paramref name="run"/> kept under
    /// <paramref name="stateDirectory"/> go, and says so (ADR-0139).
    /// </summary>
    /// <exception cref="CliFailureException">When the name is not a run's, or the run kept no receipt there.</exception>
    public static void LetGo(TextWriter output, string stateDirectory, string run)
    {
        RefuseUnlessARun(run);

        var directory = Path.Combine(stateDirectory, "receipts");
        if (!RestoreReceipt.LetGo(directory, run))
        {
            throw new CliFailureException(Strings.FormatRestoreReceiptReport_NoReceiptKept(run, directory));
        }

        output.WriteLine(Strings.FormatRestoreReceiptReport_LetGoKeptUnder(run, directory));
    }

    /// <summary>
    /// Asks a paired service to let the receipt it keeps of
    /// <paramref name="run"/> go (contract 1.79, ADR-0140), and says so.
    /// </summary>
    /// <returns>The exit code.</returns>
    /// <exception cref="CliFailureException">When the service keeps no receipt of the run, or refuses it.</exception>
    public static async Task<int> LetGoThroughServiceAsync(
        TextWriter output, IFallbackPlanClient client, string run, CancellationToken cancellationToken)
    {
        RefuseUnlessARun(run);
        _ = await AskAsync<AcknowledgedResult>(client, new ForgetRestoreReceiptCommand(run), cancellationToken).ConfigureAwait(false);
        output.WriteLine(Strings.FormatRestoreReceiptReport_LetGoServiceKept(run));
        return 0;
    }

    /// <summary>
    /// Lets every run's receipt kept under <paramref name="stateDirectory"/>
    /// go at once (ADR-0161), or only those of runs that ended more than
    /// <paramref name="olderThanDays"/> days ago (ADR-0164), and says each and
    /// how many.
    /// </summary>
    /// <exception cref="CliFailureException">When one was not removed.</exception>
    public static void LetGoAll(TextWriter output, string stateDirectory, int? olderThanDays)
    {
        var directory = Path.Combine(stateDirectory, "receipts");
        if (olderThanDays is { } days)
        {
            LetGoOlder(output, directory, days);
            return;
        }

        var outcomes = RestoreReceipt.LetGoAll(directory);
        if (outcomes.Count == 0)
        {
            output.WriteLine(Strings.FormatRestoreReceiptReport_NoneKeptUnder(directory));
            return;
        }

        foreach (var outcome in outcomes.Where(outcome => outcome.Problem is null))
        {
            output.WriteLine(Strings.FormatRestoreReceiptReport_LetGoKeptUnder(outcome.Run, directory));
        }

        output.WriteLine(LetGoCountKeptUnder(outcomes.Count(outcome => outcome.Problem is null), directory));
        RefuseUnlessAllLetGo([.. outcomes.Where(outcome => outcome.Problem is not null).Select(outcome => $"{outcome.Run}: {outcome.Problem}")]);
    }

    // A receipt that does not read says nothing of when its run ended, and
    // when its file was written is not that, so it stays.
    private static void LetGoOlder(TextWriter output, string directory, int days)
    {
        var kept = RestoreReceipt.ReadKept(directory);
        if (kept.Count == 0)
        {
            output.WriteLine(Strings.FormatRestoreReceiptReport_NoneKeptUnder(directory));
            return;
        }

        var before = OlderThanDays.Cutoff(days);
        var letGo = 0;
        var younger = 0;
        var notLetGo = new List<string>();
        foreach (var entry in kept)
        {
            if (entry.Receipt is not { } receipt)
            {
                output.WriteLine(Undated(entry.Run));
                continue;
            }

            if (receipt.CompletedAt >= before)
            {
                younger++;
                continue;
            }

            try
            {
                if (RestoreReceipt.LetGo(directory, entry.Run))
                {
                    output.WriteLine(Strings.FormatRestoreReceiptReport_LetGoKeptUnder(entry.Run, directory));
                    letGo++;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                notLetGo.Add($"{entry.Run}: {exception.Message}");
            }
        }

        output.WriteLine(LetGoCountKeptUnder(letGo, directory));
        SayYounger(output, younger, days);
        RefuseUnlessAllLetGo(notLetGo);
    }

    /// <summary>
    /// Asks a paired service to let every receipt it keeps go (ADR-0161), or
    /// only those of runs that ended more than <paramref name="olderThanDays"/>
    /// days ago (ADR-0164): each is let go by its run's name (contract 1.79,
    /// ADR-0140), and says each and how many.
    /// </summary>
    /// <returns>The exit code.</returns>
    /// <exception cref="CliFailureException">When the service let one it listed not go.</exception>
    public static async Task<int> LetGoAllThroughServiceAsync(
        TextWriter output, IFallbackPlanClient client, int? olderThanDays, CancellationToken cancellationToken)
    {
        var listed = await AskAsync<RestoreReceiptsResult>(client, new ListRestoreReceiptsCommand(), cancellationToken)
            .ConfigureAwait(false);
        if (listed.Receipts.Count == 0)
        {
            output.WriteLine(Strings.RestoreReceiptReport_NoneKeptByService);
            return 0;
        }

        var before = olderThanDays is { } days ? OlderThanDays.Cutoff(days) : (ulong?)null;
        var letGo = 0;
        var younger = 0;
        var refused = new List<string>();
        foreach (var receipt in listed.Receipts)
        {
            if (before is { } cutoff)
            {
                if (receipt.EndedAt is not { } endedAt)
                {
                    output.WriteLine(Undated(receipt.Run));
                    continue;
                }

                if (endedAt >= cutoff)
                {
                    younger++;
                    continue;
                }
            }

            try
            {
                _ = await AskAsync<AcknowledgedResult>(client, new ForgetRestoreReceiptCommand(receipt.Run), cancellationToken)
                    .ConfigureAwait(false);
                output.WriteLine(Strings.FormatRestoreReceiptReport_LetGoServiceKept(receipt.Run));
                letGo++;
            }
            catch (CliFailureException refusal)
            {
                refused.Add($"{receipt.Run}: {refusal.Message}");
            }
        }

        output.WriteLine(LetGoCountServiceKept(letGo));
        if (olderThanDays is { } asked)
        {
            SayYounger(output, younger, asked);
        }

        RefuseUnlessAllLetGo(refused);
        return 0;
    }

    private static string LetGoCountKeptUnder(int letGo, string directory) => letGo == 1
        ? Strings.FormatRestoreReceiptReport_LetGoCountKeptUnderOne(directory)
        : Strings.FormatRestoreReceiptReport_LetGoCountKeptUnder(OperationGateway.Count(letGo), directory);

    private static string LetGoCountServiceKept(int letGo) => letGo == 1
        ? Strings.RestoreReceiptReport_LetGoCountServiceKeptOne
        : Strings.FormatRestoreReceiptReport_LetGoCountServiceKept(OperationGateway.Count(letGo));

    private static string Undated(string run) => Strings.FormatRestoreReceiptReport_Undated(run);

    private static void SayYounger(TextWriter output, int younger, int days)
    {
        if (younger > 0)
        {
            output.WriteLine(younger == 1
                ? Strings.FormatRestoreReceiptReport_StayOne(OlderThanDays.Days(days))
                : Strings.FormatRestoreReceiptReport_Stay(OperationGateway.Count(younger), OlderThanDays.Days(days)));
        }
    }

    private static void RefuseUnlessAllLetGo(List<string> notLetGo)
    {
        if (notLetGo.Count > 0)
        {
            throw new CliFailureException(Strings.FormatRestoreReceiptReport_NotAllLetGo(notLetGo.Count, string.Join("; ", notLetGo)));
        }
    }

    /// <summary>Refuses what is not a run's name.</summary>
    /// <exception cref="CliFailureException">When it is not.</exception>
    public static void RefuseUnlessARun(string run)
    {
        if (!RestoreReceipt.IsRunName(run))
        {
            throw new CliFailureException(Strings.RestoreReceiptReport_NotARunsName);
        }
    }

    /// <summary>
    /// Writes the receipts a paired service keeps (ADR-0128), the newest
    /// <paramref name="limit"/> where one is given, as <see cref="WriteKept"/>
    /// writes a state directory's: none of the backup's files is named, so no
    /// passphrase is asked.
    /// </summary>
    /// <returns>The exit code.</returns>
    public static async Task<int> WriteServiceKeptAsync(
        TextWriter output, IFallbackPlanClient client, int? limit, CancellationToken cancellationToken)
    {
        var listed = await AskAsync<RestoreReceiptsResult>(client, new ListRestoreReceiptsCommand(limit), cancellationToken)
            .ConfigureAwait(false);
        if (listed.Total == 0)
        {
            output.WriteLine(Strings.RestoreReceiptReport_NoneKeptByService);
            return 0;
        }

        foreach (var receipt in listed.Receipts)
        {
            WriteHead(output, receipt);
        }

        output.WriteLine(listed.Receipts.Count == listed.Total
            ? listed.Total == 1
                ? Strings.RestoreReceiptReport_OneKeptByService
                : Strings.FormatRestoreReceiptReport_KeptByService(OperationGateway.Count(listed.Total))
            : Strings.FormatRestoreReceiptReport_NewestKeptByService(
                OperationGateway.Count(listed.Receipts.Count), OperationGateway.Count(listed.Total)));
        return 0;
    }

    /// <summary>
    /// Writes what the receipt the service keeps of <paramref name="run"/>
    /// says, and the files its run did not restore, at most
    /// <paramref name="limit"/> of them, through a source of the set the
    /// receipt records: its paths are the backup's file names, which only that
    /// set's passphrase shows (FR-WOR-007). The source is closed after.
    /// </summary>
    /// <returns>The exit code.</returns>
    /// <exception cref="CliFailureException">
    /// When the service keeps no receipt of the run, it does not read, it records no set, or the passphrase is
    /// not named or does not open that set.
    /// </exception>
    public static async Task<int> WriteServiceRunAsync(
        TextWriter output,
        IFallbackPlanClient client,
        string? passphraseEnvironmentVariable,
        string run,
        int? limit,
        CancellationToken cancellationToken)
    {
        // Which set the receipt records is the service's to say, and a receipt
        // whose set no passphrase is known to open is refused before one is asked.
        var listed = await AskAsync<RestoreReceiptsResult>(client, new ListRestoreReceiptsCommand(), cancellationToken)
            .ConfigureAwait(false);
        var named = listed.Receipts.FirstOrDefault(receipt => string.Equals(receipt.Run, run, StringComparison.Ordinal))
            ?? throw new CliFailureException(Strings.FormatRestoreReceiptReport_NoReceiptTheServiceKeeps(run));
        if (named.Problem is { } problem)
        {
            throw new CliFailureException(Strings.FormatRestoreReceiptReport_ReceiptDoesNotRead(run, problem));
        }

        if (named.SetId is not { } setId)
        {
            throw new CliFailureException(Strings.FormatRestoreReceiptReport_ReceiptRecordsNoSet(run));
        }

        var source = (await GrantedSources.OpenAsync(
            client,
            passphraseEnvironmentVariable,
            PassphraseAsk.Receipt,
            set => string.Equals(set.Id, setId, StringComparison.Ordinal),
            cancellationToken).ConfigureAwait(false)).SourceId;
        try
        {
            var read = await AskAsync<RestoreReceiptResult>(
                client, new GetRestoreReceiptCommand(run, source, limit), cancellationToken).ConfigureAwait(false);
            WriteHead(output, read.Receipt);
            if (read.Items.Count == 0 && read.Unlisted == 0)
            {
                output.WriteLine(Strings.RestoreReceiptReport_EveryFileRestored);
            }

            foreach (var item in read.Items)
            {
                output.WriteLine(item.Detail is { } why
                    ? $"  {ItemOutcomeWord(item.Outcome)}  {item.Path} — {why}"
                    : $"  {ItemOutcomeWord(item.Outcome)}  {item.Path}");
            }

            if (read.Unlisted > 0)
            {
                output.WriteLine(Strings.FormatRestoreReceiptReport_More(OperationGateway.Count(read.Unlisted)));
            }

            return 0;
        }
        finally
        {
            await GrantedSources.CloseAsync(client, source).ConfigureAwait(false);
        }
    }

    internal static void WriteHead(TextWriter output, RestoreReceiptDescriptor receipt)
    {
        if (receipt.Problem is { } problem)
        {
            output.WriteLine(Strings.FormatRestoreReceiptReport_Unreadable(receipt.Run, problem));
            return;
        }

        WriteHead(
            output,
            receipt.Run,
            receipt.Outcome,
            receipt.EndedAt ?? 0,
            receipt.SnapshotId,
            receipt.Set,
            Counts(receipt.Restored, receipt.FoundInPlace, receipt.ResumedWithin, receipt.Skipped, receipt.Failed, receipt.Degraded, receipt.EarlierVersions, receipt.ReadBytes, receipt.ReadFrom),
            receipt.WrittenTo);
    }

    private static void WriteHead(
        TextWriter output,
        string run,
        string? outcome,
        ulong endedAt,
        string? snapshotId,
        string? set,
        string counts,
        string? writtenTo)
    {
        var ended = DateTimeOffset.FromUnixTimeMilliseconds((long)endedAt).ToString("u", CultureInfo.InvariantCulture);
        output.WriteLine(set is { } name
            ? Strings.FormatRestoreReceiptReport_HeadOfSet(run, OutcomeWord(outcome), ended, snapshotId, name)
            : Strings.FormatRestoreReceiptReport_Head(run, OutcomeWord(outcome), ended, snapshotId));
        output.WriteLine($"  {counts}");
        output.WriteLine(Strings.FormatRestoreReceiptReport_WrittenTo(writtenTo));
    }

    /// <summary>
    /// The word a restore's outcome is said in, whether the receipt was kept
    /// here, naming it as <see cref="RestoreOutcome"/> does, or described by
    /// the service; one no word is known for is said as it was recorded.
    /// </summary>
    internal static string OutcomeWord(string? recorded) =>
        recorded is not null && OutcomeWords.TryGetValue(recorded, out var word) ? word() : recorded ?? string.Empty;

    /// <summary>The word an item's outcome is said in; one no word is known for is said as it was recorded.</summary>
    internal static string ItemOutcomeWord(string recorded) =>
        ItemOutcomeWords.TryGetValue(recorded, out var word) ? word() : recorded;

    private static readonly Dictionary<string, Func<string>> OutcomeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(RestoreOutcome.Complete)] = () => Strings.RestoreReceiptReport_OutcomeComplete,
        [nameof(RestoreOutcome.Partial)] = () => Strings.RestoreReceiptReport_OutcomePartial,
        [nameof(RestoreOutcome.Failed)] = () => Strings.RestoreReceiptReport_OutcomeFailed,
        [nameof(RestoreOutcome.Cancelled)] = () => Strings.RestoreReceiptReport_OutcomeCancelled,
    };

    private static readonly Dictionary<string, Func<string>> ItemOutcomeWords = new(StringComparer.Ordinal)
    {
        ["restored"] = () => Strings.RestoreReceiptReport_ItemRestored,
        ["skipped"] = () => Strings.RestoreReceiptReport_ItemSkipped,
        ["failed"] = () => Strings.RestoreReceiptReport_ItemFailed,
        ["degraded"] = () => Strings.RestoreReceiptReport_ItemDegraded,
    };

    private static async Task<TResult> AskAsync<TResult>(
        IFallbackPlanClient client, ServiceCommand command, CancellationToken cancellationToken)
        where TResult : ServiceResult
    {
        var result = await client.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            ServiceError error => throw new CliFailureException(error.Message),
            TResult expected => expected,
            _ => throw new CliFailureException(
                Strings.FormatRestoreReceiptReport_ServiceAnswered(result.GetType().Name)),
        };
    }

    /// <summary>
    /// A kept receipt as the service describes it (ADR-0125): what became of
    /// its run's files and where it wrote them, never the paths, which are the
    /// backup's file names. A receipt that does not read says why.
    /// </summary>
    private static RestoreReceiptDescriptor Describe(KeptRestoreReceipt kept) => kept.Receipt is not { } receipt
        ? new(kept.Run, null, null, null, null, 0, 0, 0, 0, 0, kept.Problem)
        : new(
            kept.Run,
            receipt.Outcome.ToString().ToLowerInvariant(),
            receipt.CompletedAt,
            receipt.SnapshotId,
            receipt.WrittenTo,
            Restored: receipt.Items.Count(item => item.Outcome == "restored"),
            FoundInPlace: receipt.Items.Count(item => item.FoundInPlace),
            Skipped: receipt.Items.Count(item => item.Outcome == "skipped"),
            Failed: receipt.Items.Count(item => item.Outcome == "failed"),
            Degraded: receipt.Items.Count(item => item.Outcome == "degraded"),
            Set: receipt.Set,
            SetId: receipt.SetId,
            ResumedWithin: receipt.Items.Count(item => item.ResumedAt > 0),
            EarlierVersions: RestoreEarlierVersions.RestoredIn(receipt.Items).Count,
            ReadBytes: receipt.ReadBytes,
            ReadFrom: CopiesOf(receipt),
            Language: receipt.Language);

    /// <summary>The other copies a receipt's run read from, as the service describes them (ADR-0075 Amendment 9).</summary>
    private static List<RestoreCopyDescriptor>? CopiesOf(RestoreReceipt receipt) =>
        receipt.CopiesRead?.Select(copy => new RestoreCopyDescriptor(copy.Copy, copy.Blobs, copy.ReadBytes)).ToList();

    /// <summary>
    /// The items' outcomes, counted. A file a resume found in place is counted
    /// restored, as its receipt counts it, and said to be.
    /// </summary>
    private static string Counts(
        long restored, long found, long resumed, long skipped, long failed, long degraded, long earlier, long? read, IReadOnlyList<RestoreCopyDescriptor>? from)
    {
        // Both are among the files restored: one found in place was left as
        // it stood, and one resumed within was written from its run's part.
        string?[] among =
        [
            found > 0 ? Strings.FormatRestoreReceiptReport_FoundInPlace(OperationGateway.Count(found)) : null,
            resumed > 0 ? Strings.FormatRestoreReceiptReport_ResumedWithin(OperationGateway.Count(resumed)) : null,
        ];
        var restoredAmong = among.OfType<string>().ToList();
        string?[] counts =
        [
            restoredAmong.Count > 0
                ? Strings.FormatRestoreReceiptReport_RestoredAmong(OperationGateway.Count(restored), string.Join(", ", restoredAmong))
                : Strings.FormatRestoreReceiptReport_Restored(OperationGateway.Count(restored)),
            Strings.FormatRestoreReceiptReport_Skipped(OperationGateway.Count(skipped)),
            Strings.FormatRestoreReceiptReport_Failed(OperationGateway.Count(failed)),
            degraded > 0 ? Strings.FormatRestoreReceiptReport_Degraded(OperationGateway.Count(degraded)) : null,
        ];

        // Apart from the counts: a degraded file may be one, and a file is
        // counted only where its content was written (ADR-0194 Amendment 2).
        // What the run read is as its receipt kept it (ADR-0075 Amendment 7):
        // a receipt that kept no figure says nothing, which is not nothing
        // read.
        string?[] parts =
        [
            string.Join(", ", counts.OfType<string>()),
            earlier > 0 ? Strings.FormatRestoreReceiptReport_EarlierVersions(OperationGateway.Count(earlier)) : null,
            read is { } bytes ? Read(bytes, from ?? []) : null,
        ];
        return string.Join("; ", parts.OfType<string>());
    }

    /// <summary>
    /// What a receipt's run read, and how much of it each other copy gave
    /// (ADR-0075 Amendment 9); the store the run restored from gave the rest.
    /// </summary>
    private static string Read(long bytes, IReadOnlyList<RestoreCopyDescriptor> from)
    {
        IEnumerable<string> served = from.Select((copy, at) => copy.ReadBytes is { } given
            ? at == 0
                ? Strings.FormatRestoreReceiptReport_ReadOfThemFrom(OperationGateway.Count(given), copy.Name)
                : Strings.FormatRestoreReceiptReport_ReadFrom(OperationGateway.Count(given), copy.Name)
            : Strings.FormatRestoreReceiptReport_ReadBlobsFrom(OperationGateway.Count(copy.Blobs), copy.Name));
        return string.Join(", ", served.Prepend(Strings.FormatRestoreReceiptReport_Read(OperationGateway.Count(bytes))));
    }
}
