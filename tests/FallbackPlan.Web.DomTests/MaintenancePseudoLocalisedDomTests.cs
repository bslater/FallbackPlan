using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The Maintenance view read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 5): a browser asking for <c>qps-ploc</c> reads every
/// card: verification at each depth, a destination's and a sync's, retention,
/// this service with its remote binding on and off, the receipts filed here in
/// each kind, role and state and one in a state never heard of, and the
/// restores kept in each outcome, one never heard of and one that will not
/// read, with what became of their files and what they read from each copy;
/// then both cards empty, and both while they are read; with no word cut short
/// and none the page wrote in English. A depth's name is the command line's
/// spelling; a receipt's problem and a token the service sent as it came are
/// the service's; a date is the browser's own formatting; a set's, a
/// destination's and the machine's name, the service's version and a folder are
/// names. The view is read in the words' language, the language the page is
/// declared in (ADR-0237 Amendment 26). A browser naming no language reads the
/// same view in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class MaintenancePseudoLocalisedDomTests
{
    private const long MiB = 1024 * 1024;

    private const string Owner = "owner";

    private const string Folders = "/restore";

    private static readonly string PhotosId = new('b', 32);

    /// <summary>
    /// The view as a person reads it: its words on show, each choice of a list
    /// and each line apart from the next, and each name a control or region is
    /// given.
    /// </summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-maintenance");
          const shown = view.cloneNode(true);
          for (const choice of shown.querySelectorAll("option")) choice.append(" ");
          for (const end of shown.querySelectorAll("br")) end.replaceWith(" ");
          return [shown.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>Each receipt's and each restore's date as the browser formatted it, which is the platform's to say.</summary>
    private const string DatesScript =
        """() => [...document.querySelectorAll("#view-maintenance tbody tr > td:first-child")].map(el => el.textContent.trim())""";

    /// <summary>
    /// What the run supplied: names, the command line's spellings of a depth,
    /// the tokens the service sent that the page does not know, and the
    /// problems it gave in its words; a longer name before the shorter one it
    /// begins with, so each is set aside whole.
    /// </summary>
    private static readonly string[] Supplied =
    [
        Owner, "docs", "photos", "vault", "offsite", "vm", "test", "/state",
        "locator", "digest", "records", "probe", "sample", "full", "revoked", "unheard", "aborted",
        "The receipt's signature block is truncated.", "The receipt file is not JSON.",
    ];

    private static ReceiptDescriptor Receipt(
        string kind, string role, string status, ulong at, string? problem = null, string? set = "docs",
        ulong? deleted = null, ulong? notHeld = null, ulong? committed = null, ulong? objects = null, ulong? bytes = null) =>
        new(kind, role, at, status, Verified: status == "verified", problem, "fp-peer", set, set is null ? null : "vault",
            "0a1b2c3d4e5f60718293a4b5", status == "unreadable" ? null : at, SessionPrefix: null,
            deleted, notHeld, committed, objects, bytes);

    private static ReceiptDescriptor[] Receipts(ulong now) =>
    [
        Receipt("deletion", "destination", "verified", now, deleted: 12, notHeld: 3),
        Receipt("deletion", "commander", "verified", now - 1_000, deleted: 1),
        Receipt("replication", "commander", "signature-invalid", now - 2_000, committed: 2, objects: 40, bytes: 4 * MiB),
        Receipt("replication", "destination", "verified", now - 3_000, committed: 1, objects: 1, bytes: 512),
        Receipt("replication", "commander", "unreadable", now - 4_000, problem: "The receipt's signature block is truncated."),
        Receipt("deletion", "destination", "unreadable", now - 5_000),
        Receipt("unheard", "commander", "revoked", now - 6_000, set: null, committed: 2, objects: 3, bytes: 100),
    ];

    private static RestoreReceiptDescriptor[] RestoreReceipts(ulong now) =>
    [
        new("0123456789abcdef", "complete", now, "snap-1", $"{Folders}/out", 3, 1, 2, 1, 1, Set: "docs", SetId: Wire.SetId,
            ResumedWithin: 1, EarlierVersions: 2, ReadBytes: 3 * MiB,
            ReadFrom: [new RestoreCopyDescriptor("vault", 4, MiB), new RestoreCopyDescriptor("offsite", 1, MiB / 2)]),
        new("1123456789abcdef", "partial", now - 1_000, "snap-1", $"{Folders}/partial", 1, 0, 1, 0, 0, Set: "photos", SetId: PhotosId),
        new("2123456789abcdef", "failed", now - 2_000, "snap-1", $"{Folders}/failed", 0, 0, 0, 1, 0, ReadBytes: 0),
        new("3123456789abcdef", "cancelled", now - 3_000, "snap-1", $"{Folders}/cancelled", 1, 0, 0, 0, 0, Set: "docs"),
        new("4123456789abcdef", "aborted", now - 4_000, "snap-1", $"{Folders}/aborted", 1, 0, 0, 0, 0),
        new("5123456789abcdef", null, null, null, null, 0, 0, 0, 0, 0, Problem: "The receipt file is not JSON."),
    ];

    /// <summary>An answer given only once <paramref name="held"/> is let go, so a card can be read while it waits.</summary>
    private static Func<ServiceResult> Held(ManualResetEventSlim held, ServiceResult answer) => () =>
    {
        held.Wait(TimeSpan.FromSeconds(30));
        return answer;
    };

    private static Func<ServiceCommand, ServiceResult> Answers(
        ulong now, bool binding, Func<ServiceResult> receipts, Func<ServiceResult> restores) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner) with
        {
            SignedInRole = "Owner", RemoteBindingEnabled = binding, ActiveJobs = 2,
        },
        ListBackupSetsCommand => new BackupSetsResult(
            [Wire.Set("docs") with { Destinations = ["vault", "offsite"] }, Wire.Set("photos", PhotosId)]),
        ListReceiptsCommand => receipts(),
        ListRestoreReceiptsCommand => restores(),
        _ => new AcknowledgedResult(),
    };

    /// <summary>Each of a row's cells holds the text given, in the order given.</summary>
    private static async Task Cells(ILocator row, params string[] said)
    {
        var cells = (await row.Locator("td").AllTextContentsAsync()).Select(cell => string.Join(' ', cell.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).ToList();
        var at = 0;
        foreach (var text in said)
        {
            at = cells.FindIndex(at, cell => cell.Contains(text, StringComparison.Ordinal));
            Assert.IsGreaterThanOrEqualTo(0, at, $"no cell from there on says '{text}': {string.Join(" | ", cells)}");
            at++;
        }
    }

    private static ILocator Row(IPage page, string card, string has) =>
        page.Locator($"#{card} tbody tr", new() { HasText = has });

    [TestMethod]
    public async Task TheMaintenanceView_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Func<ServiceResult> receipts = () => new ReceiptsResult(Receipts(now), 12);
        Func<ServiceResult> restores = () => new RestoreReceiptsResult(RestoreReceipts(now), 9);
        var binding = true;
        harness.Clients.Client.Respond = command => Answers(now, binding, () => receipts(), () => restores())(command);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(page.Locator("#receipts-card tbody tr")).ToHaveCountAsync(Receipts(now).Length);
        await Expect(page.Locator("#restore-receipts-card tbody tr")).ToHaveCountAsync(RestoreReceipts(now).Length);
        await Expect(page.Locator("[data-action=restart-service]")).ToBeVisibleAsync();

        var said = new List<(string Verb, string Line)>();
        var names = new List<string>(Supplied);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("filed", line)));
        names.AddRange(await page.EvaluateAsync<string[]>(DatesScript));

        receipts = () => new ReceiptsResult([], 0);
        restores = () => new RestoreReceiptsResult([], 0);
        binding = false;
        var empty = await context.NewPageAsync();
        await empty.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(empty.Locator("#receipts-card tbody tr")).ToHaveCountAsync(0);
        await Expect(empty.Locator("#restore-receipts-card .sub")).ToHaveCountAsync(2);
        await Expect(empty.Locator("#view-maintenance .badge:not(.accent)")).ToHaveCountAsync(1);
        said.AddRange((await empty.EvaluateAsync<string[]>(ViewScript)).Select(line => ("none", line)));

        using var held = new ManualResetEventSlim();
        receipts = Held(held, new ReceiptsResult([], 0));
        restores = Held(held, new RestoreReceiptsResult([], 0));
        var reading = await context.NewPageAsync();
        await reading.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(reading.Locator("#receipts-card .sub")).ToHaveCountAsync(2);
        await Expect(reading.Locator("#restore-receipts-card .sub")).ToHaveCountAsync(2);
        said.AddRange((await reading.EvaluateAsync<string[]>(ViewScript)).Select(line => ("reading", line)));
        held.Set();

        Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
        Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(said, Folders, names));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator("#view-maintenance")), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheMaintenanceView_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Func<ServiceResult> receipts = () => new ReceiptsResult(Receipts(now), 12);
        Func<ServiceResult> restores = () => new RestoreReceiptsResult(RestoreReceipts(now), 9);
        var binding = true;
        harness.Clients.Client.Respond = command => Answers(now, binding, () => receipts(), () => restores())(command);

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(page.Locator("#receipts-card tbody tr")).ToHaveCountAsync(Receipts(now).Length);
        await Expect(page.Locator("#restore-receipts-card tbody tr")).ToHaveCountAsync(RestoreReceipts(now).Length);

        // The view drew before the sets arrived; entered again, its lists name them.
        await page.EvaluateAsync("location.hash = '#jobs'");
        await Expect(page.Locator("#view-jobs")).ToBeVisibleAsync();
        await page.EvaluateAsync("location.hash = '#maintenance'");
        await Expect(page.Locator("#vd-set option")).ToHaveCountAsync(3);
        await Expect(page.Locator("#restore-receipts-card tbody tr")).ToHaveCountAsync(RestoreReceipts(now).Length);

        var view = page.Locator("#view-maintenance");
        await Expect(view.Locator("h2")).ToHaveTextAsync("Maintenance");
        await Expect(view).ToHaveAccessibleNameAsync("Maintenance");
        await Expect(view.Locator(".view-sub")).ToHaveTextAsync(
            "Verification reads and reports; retention's apply is the one destructive act here, and it asks twice.");
        await Expect(view.Locator("h3")).ToHaveTextAsync(
            ["🔍 Verify every set's backups", "🎯 Verify a destination", "⇄ Sync destinations", "🗓 Retention", "ℹ️ This service",
             "🧾 Receipts", "📥 Restores"]);
        await Expect(view).ToContainTextAsync("Re-reads each set's stored blobs against their seals, where its destinations keep them.");
        await Expect(view.Locator("#verify-level option")).ToHaveTextAsync(
            ["locator — headers and footers", "digest — whole-blob digests", "records — every record decrypted"]);
        await Expect(view.Locator("label[for=verify-level]")).ToHaveTextAsync("Depth");
        await Expect(view.Locator("[data-action=verify]")).ToHaveTextAsync("Verify");
        await Expect(view.Locator("[data-action=check]")).ToHaveTextAsync("Full health check");
        await Expect(view).ToContainTextAsync("Asks what a destination can still be trusted for (FR-VER-002).");
        await Expect(view.Locator("#vd-set option")).ToHaveTextAsync(["Every set", "docs", "photos"]);
        await Expect(view.Locator("#vd-dest option")).ToHaveTextAsync(["Every destination", "vault", "offsite"]);
        await Expect(view.Locator("label[for=vd-set]")).ToHaveTextAsync("Set");
        await Expect(view.Locator("label[for=vd-dest]")).ToHaveTextAsync("Destination");
        await Expect(view.Locator("#vd-depth-said")).ToHaveTextAsync("Depth");
        await Expect(view.Locator(".radio-row label")).ToHaveTextAsync(
            ["probe — reachable and writable, reads nothing", "sample — one bounded segment", "full — every stored object"]);
        await Expect(view.Locator("[data-action=verify-destination]")).ToHaveTextAsync("Run");
        await Expect(view).ToContainTextAsync("Converges declared destinations now, outside the schedule.");
        await Expect(view.Locator("#sync-set option").First).ToHaveTextAsync("Every set");
        await Expect(view.Locator("[data-action=sync-explicit]")).ToHaveTextAsync("Sync now");
        await Expect(view).ToContainTextAsync(
            "The dry run is always produced; apply tombstones the condemned and sweeps the grace-expired (FR-GC-005).");
        await Expect(view.Locator("[data-action=retention-dry]")).ToHaveTextAsync("Dry run");
        await Expect(view.Locator("[data-action=retention-apply]")).ToHaveTextAsync("Apply…");
        await Expect(view.Locator("th[scope=row]")).ToHaveTextAsync(
            ["Machine", "Service version", "Contract", "State directory", "Remote binding", "Active jobs"]);
        await Expect(view.Locator("tr:has(th:text-is(\"Remote binding\"))")).ToContainTextAsync("enabled");
        await Expect(view.Locator("[data-action=show-config]")).ToHaveTextAsync("View configuration");
        await Expect(view.Locator("[data-action=restart-service]")).ToHaveTextAsync("↻ Restart service");

        var filed = page.Locator("#receipts-card");
        await Expect(filed).ToContainTextAsync(
            "What peers attested under their own signatures — deletions on this installation's instruction, and what they hold after each push (ADR-0063, ADR-0064). Every signature re-checked as it is read. Showing the newest 7 of 12 on file.");
        await Expect(filed.Locator("thead th")).ToHaveTextAsync(["When", "Kind", "Set → destination", "Role", "Summary", "Status"]);
        await Expect(filed.Locator("[role=img][aria-label=to]")).ToHaveCountAsync(1 + 6);
        await Cells(filed.Locator("tbody tr").Nth(0), "deletion", "docs → vault", "destination", "12 deleted, 3 not held", "verified");
        await Cells(filed.Locator("tbody tr").Nth(1), "deletion", "commander", "1 deleted", "verified");
        await Expect(filed.Locator("tbody tr").Nth(2)).ToContainTextAsync("replication");
        await Expect(filed.Locator("tbody tr").Nth(2)).ToContainTextAsync("2 committed · holds 40 objects, 4.0 MiB");
        await Expect(filed.Locator("tbody tr").Nth(2)).ToContainTextAsync("signature invalid");
        await Expect(filed.Locator("tbody tr").Nth(3)).ToContainTextAsync("1 committed · holds 1 object, 512 B");
        await Cells(filed.Locator("tbody tr").Nth(4), "The receipt's signature block is truncated.", "unreadable");
        await Expect(filed.Locator("tbody tr").Nth(5)).ToContainTextAsync("could not be read as a receipt");
        await Cells(filed.Locator("tbody tr").Nth(6), "unheard", "0a1b2c3d4e5f", "commander", "2 committed · holds 3 objects, 100 B", "revoked");

        var kept = page.Locator("#restore-receipts-card");
        await Expect(kept).ToContainTextAsync(
            "Each restore this service ran, newest first, as its receipt keeps it: what became of its files and where it wrote them (ADR-0125). Showing the newest 6 of 9 kept.");
        await Expect(kept.Locator("thead th")).ToHaveTextAsync(["Ended", "Run", "Set", "Outcome", "Files", "Written to", ""]);
        await Expect(kept.Locator("thead th").Last).ToHaveAttributeAsync("aria-label", "Actions");
        await Cells(Row(page, "restore-receipts-card", "0123456789abcdef"), "docs", "complete",
            "3 restored (1 found in place, 1 resumed within), 2 skipped, 1 failed, 1 degraded; 2 restored as the version backed up before; read 3.0 MiB, 1.0 MiB of it from vault, 512 KiB from offsite");
        await Expect(Row(page, "restore-receipts-card", "0123456789abcdef").Locator("button")).ToHaveTextAsync(["Not restored…", "Let go…"]);
        await Cells(Row(page, "restore-receipts-card", "1123456789abcdef"), "partial", "1 restored, 1 skipped, 0 failed");
        await Cells(Row(page, "restore-receipts-card", "2123456789abcdef"), "failed", "0 restored, 0 skipped, 1 failed; read 0 B");
        await Expect(Row(page, "restore-receipts-card", "2123456789abcdef").Locator("button")).ToHaveTextAsync(["Let go…"]);
        // Each outcome in its own column: a run's folder may hold the same word.
        string[] outcomes = ["complete", "partial", "failed", "cancelled", "aborted"];
        for (var at = 0; at < outcomes.Length; at++)
        {
            await Expect(Row(page, "restore-receipts-card", $"{at}123456789abcdef").Locator("td").Nth(3)).ToHaveTextAsync(outcomes[at]);
        }
        await Cells(Row(page, "restore-receipts-card", "5123456789abcdef"), "unreadable", "The receipt file is not JSON.");
        await Expect(kept.Locator("[data-action=forget-all-receipts]")).ToHaveTextAsync("Let them all go…");

        receipts = () => new ReceiptsResult([], 0);
        restores = () => new RestoreReceiptsResult([], 0);
        binding = false;
        var empty = await context.NewPageAsync();
        await empty.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(empty.Locator("tr:has(th:text-is(\"Remote binding\"))")).ToContainTextAsync("off (default)");
        await Expect(empty.Locator("#receipts-card .sub").Last).ToContainTextAsync(
            "Nothing filed yet. A peer's signed statement — of what it deleted on this installation's instruction, or of what it holds after a push — is filed here as it arrives, and this installation's own statements to its peers beside them.");
        await Expect(empty.Locator("#restore-receipts-card .sub").Last).ToContainTextAsync(
            "No restore has kept a receipt here yet. Each restore keeps one as it ends, saying what became of every file it was asked for.");

        using var held = new ManualResetEventSlim();
        receipts = Held(held, new ReceiptsResult([], 0));
        restores = Held(held, new RestoreReceiptsResult([], 0));
        var reading = await context.NewPageAsync();
        await reading.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(reading.Locator("#receipts-card .sub").Last).ToHaveTextAsync("Reading the receipts filed here…");
        await Expect(reading.Locator("#restore-receipts-card .sub").Last).ToHaveTextAsync("Reading the restores kept here…");
        held.Set();
        Assert.IsNull(await view.GetAttributeAsync("lang"));
    }
}
