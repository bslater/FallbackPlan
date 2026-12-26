using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The Snapshots view read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 3): a browser asking for <c>qps-ploc</c> reads every
/// snapshot row in it — complete and partial, each way a capture was taken, a
/// clock in step, behind and ahead in each unit of its span, a capture time out
/// of order either way or a way never heard of, a deletion waiting on copies
/// and one every copy has let go — and the restores left unfinished, each to a
/// folder or to where its files came from, in place, and with each answer to a
/// file in the way, and the filter, and the view with no snapshot to show, with
/// no word cut short and none the page wrote in English. A capture's date is
/// the browser's own formatting; a snapshot's and a run's identity, a set's and
/// a destination's name, a folder and a token the service sent as it came are
/// names. The view is read in the words' language, the language the page is
/// declared in (ADR-0237 Amendment 26). A browser naming no language reads the
/// same view in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SnapshotsPseudoLocalisedDomTests
{
    private const long MiB = 1024 * 1024;

    private const string Owner = "owner";

    private const string Folders = "/restore";

    private const string Docs = "docs";

    private const string Photos = "photos";

    private static readonly string PhotosId = new('b', 32);

    /// <summary>A way of answering a file in the way that the service never sent, and a direction it never named.</summary>
    private const string NeverHeardOf = "merge";

    private const string Sideways = "sideways";

    private const string Live = "0f1e2d3c4b5a69788796a5b4c3d2e1f0";
    private const string Vss = "1a2b3c4d5e6f70819a8b7c6d5e4f3021";
    private const string Frozen = "2b3c4d5e6f708192ab8c7d6e5f403122";
    private const string Quiesced = "3c4d5e6f70819203bc9d8e7f60514233";
    private const string Unknown = "4d5e6f7081920314cdae9f8071625344";
    private const string Unsaid = "5e6f708192031425debfa09182736455";

    /// <summary>
    /// The view as a person reads it: its words on show, each choice of a list
    /// apart from the next, and each name a control or region is given.
    /// </summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-snapshots");
          const shown = view.cloneNode(true);
          for (const choice of shown.querySelectorAll("option")) choice.append(" ");
          return [shown.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>Each capture's and each run's date as the browser formatted it, which is the platform's to say.</summary>
    private const string DatesScript =
        """
        () => [...document.querySelectorAll("#view-snapshots tbody tr > td:first-child > b")].map(el => el.textContent.trim())
          .concat([...document.querySelectorAll("#unfinished-runs [title]")].map(el => el.getAttribute("title")))
        """;

    private static SnapshotDescriptor Snapshot(
        string id, ulong capturedAt, byte status, byte? method, long? skew = null, string? implausible = null,
        IReadOnlyList<string>? pending = null, IReadOnlyList<string>? destinations = null) =>
        new(id, Wire.SetId, capturedAt, status, Files: 1_204, destinations, method, skew, implausible, pending);

    private static SnapshotDescriptor[] Snapshots(ulong now) =>
    [
        Snapshot(Live, now - 60_000, status: 1, method: 1, destinations: ["vault"]),
        Snapshot(Vss, now - 120_000, status: 2, method: 2, skew: 500, implausible: "behind"),
        Snapshot(Frozen, now - 180_000, status: 1, method: 3, skew: 90_000, implausible: "ahead", pending: ["vault", "offsite"]),
        Snapshot(Quiesced, now - 240_000, status: 1, method: 4, skew: -400_000, implausible: Sideways, pending: []),
        Snapshot(Unknown, now - 300_000, status: 1, method: 9, skew: 2 * 86_400_000L + 3 * 3_600_000L + 5 * 60_000L),
        Snapshot(Unsaid, now - 360_000, status: 1, method: null),
    ];

    private static RestoreRunDescriptor[] Runs(ulong now) =>
    [
        new("0123456789abcdef", Live, Docs, $"{Folders}/out", now - 3_600_000, Existing: "rename", InPlace: true, Held: 3 * MiB),
        new("fedcba9876543210", Vss, null, null, now - 120_000, Existing: "overwrite"),
        new("00112233445566ff", Frozen, Photos, $"{Folders}/c", now - 90_000_000, Existing: NeverHeardOf),
        new("0a1b2c3d4e5f6a7b", Quiesced, Docs, $"{Folders}/d", now - 10_000),
    ];

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set(Docs), Wire.Set(Photos, PhotosId)]),
        ListDestinationsCommand => new DestinationsResult([]),
        ListSnapshotsCommand => new SnapshotsResult(Snapshots(now)),
        ListRestoreRunsCommand => new RestoreRunsResult(Runs(now)),
        _ => new AcknowledgedResult(),
    };

    private static ILocator Row(IPage page, string snapshot) =>
        page.Locator("#view-snapshots tbody tr", new() { HasText = snapshot[..16] });

    private static ILocator Run(IPage page, string run) =>
        page.Locator("#unfinished-runs .notice", new() { HasText = run });

    [TestMethod]
    public async Task TheSnapshotsView_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = Answers(now);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await Expect(page.Locator("#view-snapshots tbody tr")).ToHaveCountAsync(Snapshots(now).Length);
        await Expect(page.Locator("#unfinished-runs .notice")).ToHaveCountAsync(Runs(now).Length);

        var said = new List<(string Verb, string Line)>();
        var names = new List<string>([Owner, Docs, Photos, "vault", "offsite", NeverHeardOf, Sideways]);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("listed", line)));
        names.AddRange(await page.EvaluateAsync<string[]>(DatesScript));

        await page.SelectOptionAsync("#snapshot-filter", PhotosId);
        await Expect(page.Locator("#view-snapshots .card.empty")).ToBeVisibleAsync();
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("none", line)));

        Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
        Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(said, Folders, names));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator("#view-snapshots")), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheSnapshotsView_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = Answers(now);

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await Expect(page.Locator("#view-snapshots tbody tr")).ToHaveCountAsync(Snapshots(now).Length);

        var view = page.Locator("#view-snapshots");
        await Expect(view.Locator("h2")).ToHaveTextAsync("Snapshots");
        await Expect(view).ToHaveAccessibleNameAsync("Snapshots");
        await Expect(view.Locator(".view-sub")).ToHaveTextAsync(
            "Every committed point in time. Restores write on the service's machine — content never streams to this page.");
        await Expect(view.Locator("label[for=\"kept-plan-file\"]")).ToHaveTextAsync("Run a kept plan…");
        await Expect(view.Locator("table th").First).ToHaveTextAsync("Captured");
        await Expect(view.Locator("table th[aria-label=\"Actions\"]")).ToHaveCountAsync(1);
        await Expect(view.Locator("label[for=\"snapshot-filter\"]")).ToHaveTextAsync("Backup set");
        await Expect(view.Locator("#snapshot-filter option").First).ToHaveTextAsync("All sets");

        await Expect(Row(page, Live)).ToContainTextAsync("complete");
        await Expect(Row(page, Live)).ToContainTextAsync("live capture");
        await Expect(Row(page, Vss)).ToContainTextAsync("partial");
        await Expect(Row(page, Vss)).ToContainTextAsync("VSS");
        await Expect(Row(page, Vss)).ToContainTextAsync("clock in step with its peer");
        await Expect(Row(page, Vss)).ToContainTextAsync(
            "capture time implausible: dated before snapshots taken ahead of it — kept, never expired");
        await Expect(Row(page, Frozen)).ToContainTextAsync("filesystem snapshot");
        await Expect(Row(page, Frozen)).ToContainTextAsync("clock 1 min 30 s behind its peer");
        await Expect(Row(page, Frozen)).ToContainTextAsync(
            "capture time implausible: dated after snapshots taken after it — kept, never expired");
        await Expect(Row(page, Frozen).Locator("b.warn", new() { HasText = "deletion pending" }))
            .ToHaveTextAsync("deletion pending — waiting on vault, offsite");
        await Expect(Row(page, Quiesced)).ToContainTextAsync("application-quiesced");
        await Expect(Row(page, Quiesced).Locator("b.warn", new() { HasText = "clock" }))
            .ToHaveTextAsync("clock 6 min 40 s ahead of its peer");
        await Expect(Row(page, Quiesced)).ToContainTextAsync($"capture time implausible ({Sideways}) — kept, never expired");
        await Expect(Row(page, Quiesced)).ToContainTextAsync(
            "deletion pending — every copy has let it go; delete it again to finish");
        await Expect(Row(page, Unknown)).ToContainTextAsync("unknown (9)");
        await Expect(Row(page, Unknown)).ToContainTextAsync("clock 2 d 3 h behind its peer");
        await Expect(Row(page, Unsaid)).Not.ToContainTextAsync("clock");
        await Expect(Row(page, Unsaid).Locator("button")).ToHaveTextAsync(["Browse", "Restore…", "Delete…"]);

        var runs = page.Locator("#unfinished-runs");
        await Expect(runs.Locator("h3")).ToHaveTextAsync("Restores left unfinished");
        await Expect(runs).ToContainTextAsync("Each was begun and did not finish.");
        await Expect(Run(page, "0123456789abcdef")).ToContainTextAsync(
            $"Run 0123456789abcdef: the backup {Live[..16]} of docs to /restore/out, in place, rename where a file is in the way");
        await Expect(Run(page, "0123456789abcdef")).ToContainTextAsync("· begun 1 h ago · holds 3.0 MiB it had assembled");
        await Expect(Run(page, "fedcba9876543210")).ToContainTextAsync(
            $"Run fedcba9876543210: the backup {Vss[..16]} to where its files came from, overwrite where a file is in the way");
        await Expect(Run(page, "00112233445566ff")).ToContainTextAsync(
            $"the backup {Frozen[..16]} of photos to /restore/c, {NeverHeardOf} where a file is in the way");
        await Expect(Run(page, "0a1b2c3d4e5f6a7b")).ToContainTextAsync(
            $"Run 0a1b2c3d4e5f6a7b: the backup {Quiesced[..16]} of docs to /restore/d · begun just now");
        await Expect(Run(page, "0a1b2c3d4e5f6a7b").Locator("button")).ToHaveTextAsync(["Restore what is left…", "Let it go…"]);
        await Expect(runs.Locator("[data-action=forget-all-runs]")).ToHaveTextAsync("Let them all go…");

        await page.SelectOptionAsync("#snapshot-filter", PhotosId);
        await Expect(view.Locator(".card.empty")).ToContainTextAsync("No snapshots yet. The first backup creates one.");
        Assert.IsNull(await view.GetAttributeAsync("lang"));
    }
}
