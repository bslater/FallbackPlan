using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What the service answers a sync asked of a pair, and what a granted run
/// says of a destination it did or did not converge, are said in their parts
/// (NFR-UX-002, ADR-0238 Amendment 9): the service's own words in the language
/// words said now are in, and why the pair stands where it does in the
/// language its ledger kept those words with. A state the ledger kept no
/// words for is quoted by its name, which is the code's and of no language; a
/// pair with no row is said whole. The answers to a sync, a deletion and a
/// retention pass carry their lines so, and a line's parts joined are the
/// line.
/// </summary>
[TestClass]
public sealed class LedgerQuotesLanguageTests : IDisposable
{
    private const string Quoted = "⟦Ţĥé ðîšķ ŵàš ƒûļļ.⟧";

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    [TestMethod]
    public void ASyncsAnswer_QuotesWhyThePairDidNotSync_InTheLanguageItsLedgerKeptIt()
    {
        var said = InCulture("en-NZ", () => new[]
        {
            ServiceCommandHandler.DescribeSync("docs", "vault", Row(DestinationSyncState.Unavailable, Quoted, "qps-ploc")),
            ServiceCommandHandler.DescribeSync("docs", "vault", Row(DestinationSyncState.Failed, Quoted, "qps-ploc")),
            ServiceCommandHandler.DescribeSync("docs", "vault", Row(DestinationSyncState.NotSupported, "Not served yet.", null)),
        });

        CollectionAssert.AreEqual(
            new[] { new SaidPart("docs -> vault: unavailable — ", "en"), new SaidPart(Quoted, "qps-ploc") }, said[0].ToArray());
        CollectionAssert.AreEqual(
            new[] { new SaidPart("docs -> vault: failed — ", "en"), new SaidPart(Quoted, "qps-ploc") }, said[1].ToArray());
        CollectionAssert.AreEqual(
            new[] { new SaidPart("docs -> vault: not supported — ", "en"), new SaidPart("Not served yet.", null) },
            said[2].ToArray());
    }

    [TestMethod]
    public void ASyncsAnswer_QuotingNothing_IsOnePart_InTheLanguageWordsSaidNowAreIn()
    {
        var said = InCulture("en-NZ", () => new[]
        {
            ServiceCommandHandler.DescribeSync("docs", "vault", Row(DestinationSyncState.InSync, null, null) with { Objects = 3 }),
            ServiceCommandHandler.DescribeSync("docs", "vault", Row(DestinationSyncState.Behind, null, null)),
            ServiceCommandHandler.DescribeSync("docs", "vault", null),
            ServiceCommandHandler.DescribeSync("docs", "vault", Row(DestinationSyncState.Unavailable, null, "qps-ploc")),
        });

        CollectionAssert.AreEqual(new[] { new SaidPart("docs -> vault: in sync (3 object(s) copied)", "en") }, said[0].ToArray());
        CollectionAssert.AreEqual(new[] { new SaidPart("docs -> vault: behind", "en") }, said[1].ToArray());
        CollectionAssert.AreEqual(
            new[] { new SaidPart("docs -> vault: nothing to sync yet — no snapshot has been captured", "en") }, said[2].ToArray());
        CollectionAssert.AreEqual(new[] { new SaidPart("docs -> vault: unavailable — ", "en") }, said[3].ToArray());
    }

    [TestMethod]
    public void AGrantedRunsLine_QuotesWhyADestinationDidNotConverge_InTheLanguageItsLedgerKeptIt()
    {
        var said = InCulture("en-NZ", () => new[]
        {
            FanOut.LocalConvergence("vault", Row(DestinationSyncState.Failed, Quoted, "qps-ploc")),
            FanOut.PeerNotConverged("friend", Row(DestinationSyncState.Unavailable, "The peer refused.", "en")),
            FanOut.PeerNotConverged("friend", Row(DestinationSyncState.Failed, Quoted, "qps-ploc")),
        });

        CollectionAssert.AreEqual(
            new[] { new SaidPart("destination 'vault' did not converge: ", "en"), new SaidPart(Quoted, "qps-ploc") },
            said[0].ToArray());
        CollectionAssert.AreEqual(
            new[] { new SaidPart("peer 'friend' did not converge: ", "en"), new SaidPart("The peer refused.", "en") },
            said[1].ToArray());
        CollectionAssert.AreEqual(
            new[] { new SaidPart("peer 'friend' did not converge: ", "en"), new SaidPart(Quoted, "qps-ploc") },
            said[2].ToArray());
    }

    [TestMethod]
    public void AGrantedRunsLine_QuotesAStateWithNoWordsByItsName_AndSaysAMissingRowOrAConvergenceWhole()
    {
        var said = InCulture("en-NZ", () => new[]
        {
            FanOut.LocalConvergence("vault", Row(DestinationSyncState.Unavailable, null, "en")),
            FanOut.PeerNotConverged("friend", Row(DestinationSyncState.Behind, null, null)),
            FanOut.LocalConvergence("vault", null),
            FanOut.PeerNotConverged("friend", null),
            FanOut.LocalConvergence("vault", Row(DestinationSyncState.InSync, null, null)),
        });

        CollectionAssert.AreEqual(
            new[] { new SaidPart("destination 'vault' did not converge: ", "en"), new SaidPart("Unavailable", null) },
            said[0].ToArray());
        CollectionAssert.AreEqual(
            new[] { new SaidPart("peer 'friend' did not converge: ", "en"), new SaidPart("Behind", null) }, said[1].ToArray());
        CollectionAssert.AreEqual(
            new[] { new SaidPart("destination 'vault' did not converge: no ledger row", "en") }, said[2].ToArray());
        CollectionAssert.AreEqual(new[] { new SaidPart("peer 'friend' did not converge: no ledger row", "en") }, said[3].ToArray());
        CollectionAssert.AreEqual(new[] { new SaidPart("destination 'vault' converged", "en") }, said[4].ToArray());
    }

    [TestMethod]
    public async Task TheServicesAnswerToASync_SaysWhatTheLedgerKept_ApartFromItsOwnWords()
    {
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime, "docs/a.txt", "alpha");
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Directory.Move(Vault, Vault + "-away");

        var answer = await InCultureAsync("qps-ploc", () => handler.ExecuteAsync(new SyncCommand("docs", "vault"), Timeout).AsTask());

        Assert.IsInstanceOfType<SyncResult>(answer, out var synced, (answer as ServiceError)?.Message);
        var row = Row(runtime);
        Assert.IsNotNull(row.LastError, $"the premise: the ledger kept why the pair did not sync ({row.State})");
        var parts = Assert.ContainsSingle(synced.LineParts!);
        Assert.AreEqual(Assert.ContainsSingle(synced.Lines), SaidPart.Joined(parts));
        Assert.AreEqual(row.LastErrorLanguage, parts.Single(part => part.Text == row.LastError).Language);
        AllSaidIn("qps-ploc", parts.Where(part => part.Text != row.LastError));
    }

    [TestMethod]
    public async Task ADeletionsReport_SaysWhatTheLedgerKept_ApartFromItsOwnWords_AndItsOtherLinesWhole()
    {
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime, "docs/a.txt", "alpha");
        await BackUpAsync(runtime, "docs/b.txt", "bravo");
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<SnapshotsResult>(await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
        var newest = listed.Snapshots.MaxBy(snapshot => snapshot.CapturedAt)!.SnapshotId;
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);

        var preview = await InCultureAsync(
            "qps-ploc", () => handler.ExecuteAsync(new DeleteSnapshotsCommand(_harness.DocsSetId, [newest]), Timeout).AsTask());
        Assert.IsInstanceOfType<DeleteSnapshotsResult>(preview, out var previewed, (preview as ServiceError)?.Message);
        EachLineItsParts(previewed.Lines, previewed.LineParts);
        AllSaidIn("qps-ploc", previewed.LineParts!.SelectMany(parts => parts));

        Directory.Move(Vault, Vault + "-away");
        var answer = await InCultureAsync(
            "qps-ploc",
            () => handler.ExecuteAsync(
                new DeleteSnapshotsCommand(_harness.DocsSetId, [newest], Apply: true, ReclaimGrant: grant), Timeout).AsTask());

        Assert.IsInstanceOfType<DeleteSnapshotsResult>(answer, out var deleted, (answer as ServiceError)?.Message);
        EachLineItsParts(deleted.Lines, deleted.LineParts);
        var row = Row(runtime);
        var why = row.LastError ?? row.State.ToString();
        var quoting = deleted.LineParts!.Single(parts => parts.Count > 1);
        Assert.AreEqual(row.LastError is null ? null : row.LastErrorLanguage, quoting.Single(part => part.Text == why).Language);
        AllSaidIn("qps-ploc", quoting.Where(part => part.Text != why));
        AllSaidIn("qps-ploc", deleted.LineParts!.Where(parts => parts != quoting).Select(parts => Assert.ContainsSingle(parts)));
    }

    [TestMethod]
    public async Task ARetentionPassReport_IsSaidInParts_EachLineWholeInTheLanguageItIsReadIn()
    {
        await using var runtime = await StartAsync();
        await BackUpAsync(runtime, "docs/a.txt", "alpha");
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var answer = await InCultureAsync("qps-ploc", () => handler.ExecuteAsync(new RetentionCommand(Apply: false), Timeout).AsTask());

        Assert.IsInstanceOfType<RetentionResult>(answer, out var report, (answer as ServiceError)?.Message);
        Assert.IsNotEmpty(report.Lines);
        EachLineItsParts(report.Lines, report.LineParts);
        AllSaidIn("qps-ploc", report.LineParts!.Select(parts => Assert.ContainsSingle(parts)));
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    private static DestinationSyncRecord Row(DestinationSyncState state, string? error, string? language) =>
        new() { SetId = "s", Destination = "vault", State = state, LastAttemptAt = 1, LastError = error, LastErrorLanguage = language };

    private static void EachLineItsParts(IReadOnlyList<string> lines, IReadOnlyList<IReadOnlyList<SaidPart>>? parts)
    {
        Assert.IsNotNull(parts, "the answer said no parts");
        Assert.HasCount(lines.Count, parts);
        for (var line = 0; line < lines.Count; line++)
        {
            Assert.AreEqual(lines[line], SaidPart.Joined(parts[line]));
        }
    }

    private static void AllSaidIn(string language, IEnumerable<SaidPart> parts)
    {
        foreach (var part in parts)
        {
            Assert.AreEqual(language, part.Language, ignoreCase: true, CultureInfo.InvariantCulture, part.Text);
        }
    }

    private static T InCulture<T>(string name, Func<T> said)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            return said();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static async Task<T> InCultureAsync<T>(string name, Func<Task<T>> said)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
        return await said();
    }

    private DestinationSyncRecord Row(ServiceRuntime runtime) =>
        runtime.DestinationSync.Find(_harness.DocsSetId, "vault") ?? throw new AssertFailedException("no ledger row for 'vault'");

    private async Task BackUpAsync(ServiceRuntime runtime, string file, string content)
    {
        _harness.WriteSourceFile(file, content);
        var ran = await Scheduler.Enqueue(runtime, runtime.Configuration.BackupSets[0], DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", ran.Outcome, ran.Detail);
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        Directory.CreateDirectory(Vault);
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('d', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = null,
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }
}
