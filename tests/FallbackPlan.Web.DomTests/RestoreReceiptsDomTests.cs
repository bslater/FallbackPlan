using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The restores the service kept receipts for, in the console's Maintenance
/// view (FR-RST-004, ADR-0125), walked in a real browser: each run with its
/// outcome, when it ended, what became of its files and where it wrote them,
/// the newest under the limit the console asks with and how many are kept; a
/// receipt the service could not read said to be unreadable; and a service
/// before contract 1.73 an empty card, not an error. Each names the set it
/// restored where its receipt does (ADR-0126). What a run did not restore is
/// shown only once the passphrase of the set its receipt records has
/// unlocked a source, which is closed after (ADR-0127), and a run that
/// restored everything offers nothing to show. A run says how many of its
/// files were resumed within (ADR-0134), and how many it restored as the
/// version backed up before (ADR-0194 Amendment 2). A receipt is let go by its run once
/// a person confirms, asking no passphrase, and the list is asked again
/// (ADR-0140). Where more than one is kept, every one is let go at once once
/// a person confirms, those the card does not show too, each by its run as
/// the service names them then; one the service will not let go is named
/// with its words while the rest go (ADR-0163). Given days, only the
/// receipts of runs that ended longer ago than that go; how many ended within
/// stay is said, and one that does not say when its run ended stays and is
/// named (ADR-0169). The dialog lists each receipt the card shows, ticked;
/// one the person unticks stays and is counted, while the rest go, those the
/// card does not show too (ADR-0169 Amendment 1).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class RestoreReceiptsDomTests
{
    [TestMethod]
    public async Task TheMaintenanceView_SaysWhatEachRunRead_WhereItsReceiptKeptIt_AndNothingWhereItDidNot()
    {
        // ADR-0075 Amendment 7: what a run read, as its receipt keeps it, after
        // what became of its files, as the command line says it.
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
            [
                new RestoreReceiptDescriptor(
                    "0123456789abcdef", "complete", 1_700_000_000_000, new string('e', 32), "/srv/restored",
                    Restored: 3, FoundInPlace: 0, Skipped: 0, Failed: 0, Degraded: 0, ReadBytes: 3 * 1024 * 1024),
                new RestoreReceiptDescriptor(
                    "fedcba9876543210", "complete", 1_700_000_000_000, new string('e', 32), "/srv/restored",
                    Restored: 1, FoundInPlace: 0, Skipped: 0, Failed: 0, Degraded: 0),
            ],
            Total: 2),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        var card = page.Locator("#restore-receipts-card");
        await Expect(card.Locator("tr", new() { HasText = "0123456789abcdef" })).ToContainTextAsync("3 restored, 0 skipped, 0 failed; read 3.0 MiB");
        await Expect(card.Locator("tr", new() { HasText = "fedcba9876543210" })).ToContainTextAsync("1 restored, 0 skipped, 0 failed");
        await Expect(card.Locator("tr", new() { HasText = "fedcba9876543210" })).Not.ToContainTextAsync("read");
    }

    [TestMethod]
    public async Task TheMaintenanceView_ListsEachRestore_WithWhatBecameOfItsFiles_AndWhereItWrote()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
            [
                new RestoreReceiptDescriptor(
                    "0123456789abcdef", "partial", 1_700_000_000_000, new string('e', 32), "/srv/restored",
                    Restored: 3, FoundInPlace: 1, Skipped: 2, Failed: 1, Degraded: 1, Set: "photos", ResumedWithin: 1,
                    EarlierVersions: 2),
                new RestoreReceiptDescriptor(
                    "fedcba9876543210", null, null, null, null, 0, 0, 0, 0, 0, Problem: "not a receipt"),
            ],
            Total: 60),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        var card = page.Locator("#restore-receipts-card");
        await Expect(card).ToContainTextAsync("0123456789abcdef");
        await Expect(card.Locator("tr", new() { HasText = "0123456789abcdef" })).ToContainTextAsync("photos");
        await Expect(card).ToContainTextAsync("partial");
        await Expect(card).ToContainTextAsync(
            "3 restored (1 found in place, 1 resumed within), 2 skipped, 1 failed, 1 degraded; 2 restored as the version backed up before");
        await Expect(card).ToContainTextAsync("/srv/restored");
        await Expect(card).ToContainTextAsync("fedcba9876543210");
        await Expect(card).ToContainTextAsync("unreadable");
        await Expect(card).ToContainTextAsync("not a receipt");
        await Expect(card).ToContainTextAsync("Showing the newest 2 of 60 kept.");
        var asked = await harness.ReceivedAsync<ListRestoreReceiptsCommand>();
        Assert.AreEqual(50, asked.Limit);
    }

    [TestMethod]
    public async Task TheMaintenanceView_SaysHowMuchOfARunsReadEachOtherCopyServed()
    {
        // ADR-0075 Amendment 9: each other copy a run read from, with the
        // bytes it gave, as its receipt keeps them.
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
            [
                new RestoreReceiptDescriptor(
                    "0123456789abcdef", "complete", 1_700_000_000_000, new string('e', 32), "/srv/restored",
                    Restored: 3, FoundInPlace: 0, Skipped: 0, Failed: 0, Degraded: 0,
                    ReadBytes: 3 * 1024 * 1024,
                    ReadFrom: [new RestoreCopyDescriptor("vault", 2, 2 * 1024 * 1024), new RestoreCopyDescriptor("offsite", 1, 512 * 1024)]),
            ],
            Total: 1),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        await Expect(page.Locator("#restore-receipts-card"))
            .ToContainTextAsync("3 restored, 0 skipped, 0 failed; read 3.0 MiB, 2.0 MiB of it from vault, 512 KiB from offsite");
    }

    [TestMethod]
    public async Task WhatARunDidNotRestore_IsShownOnlyThroughThePassphrase_AndTheSourceIsClosedAfter()
    {
        await using var harness = await DomHarness.StartAsync();
        var receipt = new RestoreReceiptDescriptor(
            "0123456789abcdef", "partial", 1_700_000_000_000, new string('e', 32), "/srv/restored",
            Restored: 3, FoundInPlace: 0, Skipped: 1, Failed: 1, Degraded: 0, Set: "docs", SetId: Wire.SetId);
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
            [
                receipt,
                new RestoreReceiptDescriptor(
                    "fedcba9876543210", "complete", 1_600_000_000_000, new string('e', 32), "/srv/whole",
                    Restored: 2, FoundInPlace: 0, Skipped: 0, Failed: 0, Degraded: 0, Set: "docs", SetId: Wire.SetId),
            ],
            Total: 2),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [], []),
            GetRestoreReceiptCommand { Source: "src-1" } => new RestoreReceiptResult(
                receipt,
                [
                    new RestoreReceiptItemDescriptor("kept.txt", "skipped", "a newer file was in the way"),
                    new RestoreReceiptItemDescriptor("lost.txt", "failed", "no copy would read"),
                ],
                Unlisted: 4),
            GetRestoreReceiptCommand => new ServiceError(ServiceErrorReason.Refused, "A receipt's files need the set's passphrase."),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        await Expect(page.Locator("[data-action=\"restore-receipt-files\"][data-run=\"fedcba9876543210\"]"))
            .ToHaveCountAsync(0);
        await page.ClickAsync("[data-action=\"restore-receipt-files\"][data-run=\"0123456789abcdef\"]");
        await Expect(page.Locator("#gate-passphrase")).ToBeVisibleAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");

        var dialog = page.Locator("#dialog");
        await Expect(dialog).ToContainTextAsync("failed lost.txt — no copy would read");
        await Expect(dialog).ToContainTextAsync("skipped kept.txt — a newer file was in the way");
        await Expect(dialog).ToContainTextAsync("and 4 more");
        var asked = await harness.ReceivedAsync<GetRestoreReceiptCommand>();
        Assert.AreEqual("0123456789abcdef", asked.Run);
        Assert.AreEqual("src-1", asked.Source);
        Assert.AreEqual("src-1", (await harness.ReceivedAsync<CloseRestoreSourceCommand>()).SourceId);
    }

    [TestMethod]
    public async Task EveryReceiptKept_Shown_SaysNothingOfTheRest()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
            [
                new RestoreReceiptDescriptor(
                    "0123456789abcdef", "complete", 1_700_000_000_000, new string('e', 32), "/srv/restored",
                    Restored: 2, FoundInPlace: 0, Skipped: 0, Failed: 0, Degraded: 0),
            ],
            Total: 1),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        var card = page.Locator("#restore-receipts-card");
        await Expect(card).ToContainTextAsync("2 restored, 0 skipped, 0 failed");
        await Expect(card).Not.ToContainTextAsync("found in place");
        await Expect(card).Not.ToContainTextAsync("degraded");
        await Expect(card).Not.ToContainTextAsync("Showing the newest");
    }

    [TestMethod]
    public async Task AReceipt_IsLetGoByItsRun_AfterAPersonConfirms_AndTheListIsAskedAgain()
    {
        await using var harness = await DomHarness.StartAsync();
        var forgot = false;
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
                forgot
                    ? []
                    : [
                        new RestoreReceiptDescriptor(
                            "0123456789abcdef", "complete", 1_700_000_000_000, new string('e', 32), "/srv/restored",
                            Restored: 3, FoundInPlace: 0, Skipped: 0, Failed: 0, Degraded: 0),
                    ],
                Total: forgot ? 0 : 1),
            ForgetRestoreReceiptCommand => Forgot(),
            _ => new AcknowledgedResult(),
        };
        ServiceResult Forgot()
        {
            forgot = true;
            return new AcknowledgedResult();
        }

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        await page.ClickAsync("[data-action=\"forget-receipt\"][data-run=\"0123456789abcdef\"]");
        await Expect(page.Locator("#dialog")).ToContainTextAsync("0123456789abcdef");
        Assert.IsEmpty(harness.Clients.Client.Received.OfType<ForgetRestoreReceiptCommand>(), "nothing is let go before the person confirms");
        await page.ClickAsync("#forget-receipt-go");

        Assert.AreEqual("0123456789abcdef", (await harness.ReceivedAsync<ForgetRestoreReceiptCommand>()).Run);
        await Expect(page.Locator("#restore-receipts-card")).ToContainTextAsync("No restore has kept a receipt here yet.");
        Assert.IsEmpty(harness.Clients.Client.Received.OfType<OpenRestoreSourceCommand>(), "letting a receipt go asks no passphrase");
    }

    [TestMethod]
    public async Task EveryReceiptKept_IsLetGoAtOnce_ThoseNotShownToo_OnceAPersonConfirms()
    {
        await using var harness = await DomHarness.StartAsync();
        var kept = new KeptReceipts("0123456789abcdef", "fedcba9876543210", "00112233445566ff");
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            // Asked under a limit, the service answers fewer than it keeps.
            ListRestoreReceiptsCommand listed => kept.Listed(listed.Limit is null ? null : 2),
            ForgetRestoreReceiptCommand forget => kept.LetGo(forget.Run),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(page.Locator("#restore-receipts-card")).ToContainTextAsync("Showing the newest 2 of 3 kept.");

        await page.ClickAsync("[data-action=\"forget-all-receipts\"]");
        await Expect(page.Locator("#dialog")).ToContainTextAsync("The 3 receipts the service keeps");
        Assert.IsEmpty(harness.Clients.Client.Received.OfType<ForgetRestoreReceiptCommand>(), "nothing is let go before the person confirms");
        await page.ClickAsync("#forget-all-receipts-go");

        await Expect(page.Locator("#toasts")).ToContainTextAsync("Let go 3.");
        await Expect(page.Locator("#restore-receipts-card")).ToContainTextAsync("No restore has kept a receipt here yet.");
        CollectionAssert.AreEquivalent(
            new[] { "0123456789abcdef", "fedcba9876543210", "00112233445566ff" },
            harness.Clients.Client.Received.OfType<ForgetRestoreReceiptCommand>().Select(forget => forget.Run).ToList());
        Assert.IsEmpty(harness.Clients.Client.Received.OfType<OpenRestoreSourceCommand>(), "letting receipts go asks no passphrase");
    }

    [TestMethod]
    public async Task AReceiptTheServiceWillNotLetGo_IsNamedWithItsWords_AndTheRestGo()
    {
        await using var harness = await DomHarness.StartAsync();
        var kept = new KeptReceipts("0123456789abcdef", "fedcba9876543210");
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => kept.Listed(null),
            ForgetRestoreReceiptCommand { Run: "fedcba9876543210" } =>
                new ServiceError(ServiceErrorReason.NotFound, "the service keeps no such receipt"),
            ForgetRestoreReceiptCommand forget => kept.LetGo(forget.Run),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await page.ClickAsync("[data-action=\"forget-all-receipts\"]");
        await page.ClickAsync("#forget-all-receipts-go");

        var dialog = page.Locator("#dialog");
        await Expect(dialog).ToContainTextAsync("Let go 1 of 2.");
        await Expect(dialog).ToContainTextAsync("fedcba9876543210 — the service keeps no such receipt");
        var card = page.Locator("#restore-receipts-card");
        await Expect(card).Not.ToContainTextAsync("0123456789abcdef");
        await Expect(card).ToContainTextAsync("fedcba9876543210");
    }

    [TestMethod]
    public async Task OnlyTheReceiptsWhoseRunEndedLongerAgo_AreLetGo_TheRestStay_AndOneThatSaysNotWhenIsNamed()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var kept = new KeptReceipts("0123456789abcdef", "fedcba9876543210", "00112233445566ff")
            .Ended("fedcba9876543210", now - 3_600_000)
            .Ended("00112233445566ff", null);
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand listed => kept.Listed(listed.Limit is null ? null : 2),
            ForgetRestoreReceiptCommand forget => kept.LetGo(forget.Run),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        await page.ClickAsync("[data-action=\"forget-all-receipts\"]");
        await page.FillAsync("#forget-all-receipts-days", "30");
        await page.ClickAsync("#forget-all-receipts-go");

        var dialog = page.Locator("#dialog");
        await Expect(dialog).ToContainTextAsync("Let go 1. 1 whose run ended within 30 days stays.");
        await Expect(dialog).ToContainTextAsync("00112233445566ff — does not say when its run ended, so it stays");
        CollectionAssert.AreEqual(
            new[] { "0123456789abcdef" },
            harness.Clients.Client.Received.OfType<ForgetRestoreReceiptCommand>().Select(forget => forget.Run).ToList());
        var card = page.Locator("#restore-receipts-card");
        await Expect(card).ToContainTextAsync("fedcba9876543210");
        await Expect(card).Not.ToContainTextAsync("0123456789abcdef");
    }

    [TestMethod]
    public async Task AReceiptUnticked_Stays_WhileTheRestGo_ThoseNotShownToo()
    {
        await using var harness = await DomHarness.StartAsync();
        var kept = new KeptReceipts("0123456789abcdef", "fedcba9876543210", "00112233445566ff");
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand listed => kept.Listed(listed.Limit is null ? null : 2),
            ForgetRestoreReceiptCommand forget => kept.LetGo(forget.Run),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(page.Locator("#restore-receipts-card")).ToContainTextAsync("Showing the newest 2 of 3 kept.");

        await page.ClickAsync("[data-action=\"forget-all-receipts\"]");
        await Expect(page.Locator("#dialog input[data-pick]:checked")).ToHaveCountAsync(2);
        await page.UncheckAsync("#dialog input[data-pick=\"fedcba9876543210\"]");
        await page.ClickAsync("#forget-all-receipts-go");

        await Expect(page.Locator("#toasts")).ToContainTextAsync("Let go 2. 1 you unticked stays.");
        CollectionAssert.AreEquivalent(
            new[] { "0123456789abcdef", "00112233445566ff" },
            harness.Clients.Client.Received.OfType<ForgetRestoreReceiptCommand>().Select(forget => forget.Run).ToList());
        var card = page.Locator("#restore-receipts-card");
        await Expect(card).ToContainTextAsync("fedcba9876543210");
        await Expect(card).Not.ToContainTextAsync("0123456789abcdef");
    }

    [TestMethod]
    public async Task AReceiptKeptAlone_OffersOnlyItsOwnLetGo()
    {
        await using var harness = await DomHarness.StartAsync();
        var kept = new KeptReceipts("0123456789abcdef");
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => kept.Listed(null),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        var card = page.Locator("#restore-receipts-card");
        await Expect(card.Locator("[data-action=\"forget-receipt\"][data-run=\"0123456789abcdef\"]")).ToBeVisibleAsync();
        await Expect(card.Locator("[data-action=\"forget-all-receipts\"]")).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task AServiceThatKeptNone_SaysSo()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult([], Total: 0),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        await Expect(page.Locator("#restore-receipts-card")).ToContainTextAsync("No restore has kept a receipt here yet.");
    }

    [TestMethod]
    public async Task AServiceBeforeTheListing_IsAnEmptyCard_AndNoError()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListRestoreReceiptsCommand => new ServiceError(ServiceErrorReason.InvalidArgument, "unknown command"),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        await Expect(page.Locator("#restore-receipts-card")).ToContainTextAsync("No restore has kept a receipt here yet.");
        await harness.ReceivedAsync<ListRestoreReceiptsCommand>();
        await Expect(page.Locator("#toasts")).Not.ToContainTextAsync("unknown command");
    }

    /// <summary>The receipts a scripted service keeps, newest first, less those it has let go.</summary>
    private sealed class KeptReceipts(params string[] runs)
    {
        private readonly Lock _gate = new();
        private readonly HashSet<string> _letGo = [];
        private readonly Dictionary<string, ulong?> _ended = [];

        /// <summary>Says when <paramref name="run"/> ended, or that its receipt does not say.</summary>
        public KeptReceipts Ended(string run, ulong? at)
        {
            _ended[run] = at;
            return this;
        }

        public RestoreReceiptsResult Listed(int? limit)
        {
            lock (_gate)
            {
                var kept = runs.Where(run => !_letGo.Contains(run)).ToList();
                return new RestoreReceiptsResult(
                    [.. kept.Take(limit ?? kept.Count).Select(Receipt)], kept.Count);
            }
        }

        public AcknowledgedResult LetGo(string run)
        {
            lock (_gate)
            {
                _letGo.Add(run);
            }

            return new AcknowledgedResult();
        }

        private RestoreReceiptDescriptor Receipt(string run) =>
            new(run, "complete", _ended.TryGetValue(run, out var at) ? at : 1_700_000_000_000, new string('e', 32), "/srv/restored",
                Restored: 3, FoundInPlace: 0, Skipped: 0, Failed: 0, Degraded: 0);
    }
}
