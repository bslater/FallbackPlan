using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The eighteenth rule of NFR-UX-001's automated audit, WCAG 2.2's info and
/// relationships (1.3.1) for tables: each table the console shows says what
/// its columns and rows hold, by header cells that each have a name
/// (ADR-0036 Amendment 22). A column of buttons is headed for what they do,
/// a table of labels and values heads each row with its label, and the
/// snapshot browser's listing heads its columns. The console is shown with a
/// pairing, an invite, a replica stored here, a restore receipt and a backup
/// found at a destination, so each of their tables is judged. Every view is visited,
/// every dialog the views open, and the snapshot browser past its gate. The
/// check is shown to find a table with no headers and a column or row header
/// with no name, and to pass over a table that says what it holds, one laid
/// out rather than tabulated, one hidden and one behind an open modal dialog.
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class TablesDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsATableWithNoHeaders_AndAHeaderWithNoName_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "overview");

        await page.EvaluateAsync(
            """
            () => document.body.insertAdjacentHTML("beforeend", `
              <div id="probes">
                <div class="card"><h3>probe bare</h3><table><tbody><tr><td>a</td><td>b</td></tr></tbody></table></div>
                <div class="card"><h3>probe blank column</h3><table><thead><tr><th>Name</th><th></th></tr></thead>
                  <tbody><tr><td>a</td><td><button type="button">Go</button></td></tr></tbody></table></div>
                <div class="card"><h3>probe blank row</h3><table><tbody><tr><th scope="row"></th><td>b</td></tr></tbody></table></div>
                <div class="card"><h3>probe said</h3><table><thead><tr><th>Name</th><th aria-label="Actions"></th></tr></thead>
                  <tbody><tr><th scope="row">a</th><td><button type="button">Go</button></td></tr></tbody></table></div>
                <div class="card"><h3>probe laid out</h3><table role="presentation"><tbody><tr><td>a</td></tr></tbody></table></div>
                <div class="card" hidden><h3>probe hidden</h3><table><tbody><tr><td>a</td></tr></tbody></table></div>
              </div>`)
            """);

        var found = (await Tables.UnsaidAsync(page)).Where(line => line.Contains("probe", StringComparison.Ordinal)).ToList();
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(found.Where(line => line == "table with no headers | under \"probe bare\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "column header with no name | th 2 of row 1, under \"probe blank column\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "row header with no name | th 1 of row 1, under \"probe blank row\""), all);
        Assert.HasCount(3, found, all);

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.innerHTML = `<p>a dialog</p>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await Tables.UnsaidAsync(page);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    [TestMethod]
    public async Task EveryView_AndEveryDialogTheViewsOpen_SayWhatTheirTablesHold()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var unsaid = new List<string>();
        var opened = 0;
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            unsaid.AddRange((await Tables.UnsaidAsync(page)).Select(found => $"{view}: {found}"));
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                unsaid.AddRange((await Tables.UnsaidAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid.Distinct()));
    }

    [TestMethod]
    public async Task AColumnOfButtons_IsHeadedForWhatTheyDo_AndATableOfValues_HeadsEachRowWithItsLabel()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        await ShowAsync(page, "snapshots");
        var snapshots = page.Locator("#view-snapshots table");
        await Expect(snapshots.GetByRole(AriaRole.Columnheader, new() { Name = "Actions", Exact = true })).ToHaveCountAsync(1);

        // So do the restore receipts kept here, and the backups found at a
        // destination.
        await ShowAsync(page, "maintenance");
        await Expect(page.Locator("#view-maintenance table").GetByRole(AriaRole.Columnheader, new() { Name = "Actions", Exact = true }))
            .ToHaveCountAsync(1);

        await ShowAsync(page, "config");
        await page.ClickAsync("[data-action=\"dest-discover\"][data-name=\"vault\"]");
        await Expect(page.Locator("#dialog table").GetByRole(AriaRole.Columnheader, new() { Name = "Actions", Exact = true }))
            .ToHaveCountAsync(1);
        await CloseAsync(page);

        // Destinations, pairings, the replicas stored here and the pairing
        // invites each end in a column of buttons.
        await ShowAsync(page, "config");
        await Expect(page.Locator("#view-config table").GetByRole(AriaRole.Columnheader, new() { Name = "Actions", Exact = true }))
            .ToHaveCountAsync(4);

        await ShowAsync(page, "maintenance");
        var maintenance = page.Locator("#view-maintenance");
        foreach (var label in new[] { "Machine", "Service version", "Contract", "State directory", "Remote binding", "Active jobs" })
        {
            await Expect(maintenance.GetByRole(AriaRole.Rowheader, new() { Name = label, Exact = true })).ToHaveCountAsync(1);
        }

        // A row's label looks as it did as a cell: like the value beside it,
        // not like a column's header.
        var looks = await maintenance.GetByRole(AriaRole.Rowheader, new() { Name = "Service version", Exact = true }).EvaluateAsync<string[]>(
            """
            label => [label, label.nextElementSibling].map(cell => {
              const style = getComputedStyle(cell);
              return [style.fontSize, style.fontWeight, style.textTransform, style.letterSpacing, style.color, style.textAlign,
                style.paddingTop, style.borderBottomWidth].join(" ");
            })
            """);
        Assert.AreEqual(looks[1], looks[0], "a row's label looks unlike the value beside it");

        await ShowAsync(page, "diagnostics");
        var diagnostics = page.Locator("#view-diagnostics");
        foreach (var label in new[] { "Durable file", "Ring" })
        {
            await Expect(diagnostics.GetByRole(AriaRole.Rowheader, new() { Name = label, Exact = true })).ToHaveCountAsync(1);
        }

        var unsaid = await Tables.UnsaidAsync(page);
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
    }

    [TestMethod]
    public async Task TheSnapshotBrowser_HeadsItsColumns()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        var dialog = page.Locator("#dialog");
        await Expect(dialog.Locator("[data-action=\"browse-to\"][data-path=\"photos\"]")).ToBeVisibleAsync();

        var unsaid = await Tables.UnsaidAsync(page);
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
        var headers = await dialog.GetByRole(AriaRole.Columnheader).EvaluateAllAsync<string[]>(
            "cells => cells.map(cell => cell.textContent.trim() || cell.getAttribute('aria-label'))");
        CollectionAssert.AreEqual(new[] { "Name", "Modified", "Size", "Actions" }, headers, string.Join(", ", headers));
    }

    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    /// <summary>Presses a view's control from the keyboard and answers whether a dialog opened.</summary>
    private static async Task<bool> OpenFromAsync(IPage page, string view, int index)
    {
        await CloseAsync(page);
        await ShowAsync(page, view);
        var control = page.Locator($"#view-{view} [data-action]").Nth(index);
        if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync())
        {
            return false;
        }

        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await SettleAsync(page);
        return await page.Locator("#dialog").IsVisibleAsync();
    }

    private static async Task CloseAsync(IPage page)
    {
        for (var attempt = 0; attempt < 3 && await page.Locator("#dialog").IsVisibleAsync(); attempt++)
        {
            var closer = page.Locator("#dialog").Locator(Closers);
            if (await closer.CountAsync() == 0)
            {
                await page.EvaluateAsync("() => { const d = document.getElementById('dialog'); d.close(); d.innerHTML = ''; }");
                break;
            }

            await closer.Last.ClickAsync();
            await SettleAsync(page);
        }
    }

    private static async Task ShowAsync(IPage page, string view)
    {
        if (await page.EvaluateAsync<string>("() => location.hash") != $"#{view}")
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
        }

        await Expect(Controls(page, view)).ToBeVisibleAsync();
        if (view == "config")
        {
            await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
        }
    }

    /// <summary>Waits until nothing the page started is still under way.</summary>
    private static async Task SettleAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(300);
    }

    private static Task<string> NameAsync(ILocator control) =>
        control.EvaluateAsync<string>(
            """
            element => element.tagName.toLowerCase()
              + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
                .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("")
            """);

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, bool expectSet = true)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        if (expectSet)
        {
            await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        }
        else
        {
            await Expect(page.Locator("#theme-toggle")).ToBeVisibleAsync();
        }

        return page;
    }

    /// <summary>The first control a view shows, once it has rendered.</summary>
    private static ILocator Controls(IPage page, string view) =>
        page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First;

    private static Func<ServiceCommand, ServiceResult> Service(ulong now, IReadOnlyList<BackupSetDescriptor>? sets = null) =>
        InstallationOwner.Sees(command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations:
                        [
                            new DestinationStatusDescriptor(
                                "vault", "local-path", "in-sync", now, null, "independent", "verified"),
                        ]),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult(sets ?? [Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult(
                [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging", [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")], []),
            ListDirectoryCommand => new DirectoryResult(
                "",
                [
                    new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "changed"),
                    new DirectoryEntryDescriptor("photos", "directory", 0),
                ]),
            BrowseFoldersCommand { Path: "/data" } => new FolderListingResult(
                "/data", "", [new FolderDescriptor("docs", "/data/docs", false, false)], []),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [new FolderDescriptor("data", "/data", false, false), new FolderDescriptor(".cache", "/.cache", true, false)],
                []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
            ListJobsCommand => new JobsResult(
                [
                    new JobDescriptor("job-0", Wire.SetId, JobState.Complete, now - 3_600_000, now - 3_500_000, null, null),
                    new JobDescriptor("job-1", Wire.SetId, JobState.Packing, now, now, null, null),
                ]),
            ListNoticesCommand => new NoticesResult(
                [new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null)]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            GetDiagnosticsCommand => new DiagnosticsResult(
                "information", new Dictionary<string, string>(), DurableSink: true, RetainFiles: 5,
                MaximumFileBytes: 8 * 1024 * 1024, RingCapacity: 2048, OldestSequence: 0, NextSequence: 2),
            ReadLogCommand => new LogRecordsResult(
                [
                    new LogRecordDescriptor(
                        1, (long)now, "information", 3730, "FallbackPlan.Agent.AgentHost",
                        "Service listening on the local binding"),
                ],
                NextSequence: 2,
                Dropped: false),
            ListPairingsCommand => new PairingsResult([new PairingDescriptor("fp-peer", "office", "peer", now)]),
            ListPairingInvitesCommand => new PairingInvitesResult(
                [new PairingInviteDescriptor("inv-1", "laptop", "peer", now + 3_600_000, null)]),
            ListReplicaAttributionsCommand => new ReplicaAttributionsResult(
                [new ReplicaAttributionDescriptor("repo-1", "fp-peer", "office", Claimable: true)]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
                [new RestoreReceiptDescriptor("run-1", "complete", now, "snap-2", "/restore", 3, 0, 0, 0, 0, Set: "docs")], 1),
            DiscoverArchivesCommand discover => new ArchivesDiscoveredResult(
                discover.DestinationName,
                [
                    new DiscoveredArchiveDescriptor(
                        "repo-found-000000", 12, now, "an earlier installation", "c2FsdA==", 65536, 3, 1, "a2V5",
                        SnapshotObjects: 2, HighestPublicationSequence: 2, OwnedBySet: null, SameInstallation: false),
                ],
                []),
            _ => new AcknowledgedResult(),
        });
}
