using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-ninth rule of NFR-UX-001's automated audit, WCAG 2.2's meaningful
/// sequence (1.3.2): the console's words are read in the order they are drawn,
/// left to right and down the page, in every view filled with sets, snapshots
/// and jobs, in every dialog the views open, at every step of the new-set
/// wizard and at every screen of the restore wizard to its result (ADR-0036
/// Amendment 47), at 1 280 and at 320 pixels wide, signed in as the
/// installation's owner (ADR-0036 Amendment 45). The tab-order rule holds this
/// for what the keyboard reaches; this holds it for every word on show. The
/// check is shown to find words the layout lifts above those before them, a
/// line laid out right to left, even in parts that draw no box, words placed
/// over those before them and words positioned up out of the part that holds
/// them, and to pass words that run on into the next line, a row, a row that
/// wraps, a column beside another that begins higher than its foot, a table,
/// blocks one under another, words set straight into a part that draws no box
/// and words scrolled past the foot of a box that scrolls, and to leave out
/// words hidden from assistive technology and words drawn above the page. This
/// does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ReadingOrderDomTests
{
    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task EveryView_FilledWithSetsSnapshotsAndJobs_ReadsInTheOrderItIsDrawn(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var found = new List<string>();
        var runs = 0;
        foreach (var view in TextSpacingDomTests.Views)
        {
            await TextSpacingDomTests.ShowAsync(page, view);
            var reading = await ReadingOrder.ReadAsync(page);
            runs += reading.Runs;
            found.AddRange(reading.Found.Select(step => $"{view}: {step}"));
        }

        Assert.IsGreaterThan(300, runs, "the views drew too few words to judge");
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task EveryDialogTheViewsOpen_ReadsInTheOrderItIsDrawn(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var found = new List<string>();
        var opened = 0;
        foreach (var view in TextSpacingDomTests.Views)
        {
            await TextSpacingDomTests.ShowAsync(page, view);
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await TextSpacingDomTests.OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await TextSpacingDomTests.NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                var reading = await ReadingOrder.ReadAsync(page, "#dialog");
                found.AddRange(reading.Found.Select(step => $"{view} {opener}: {step}"));
                await TextSpacingDomTests.CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task TheNewSetWizard_ReadsInTheOrderItIsDrawn_AtEveryStep(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await TextSpacingDomTests.OpenAsync(harness, context, expectSet: false);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var found = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            switch (section)
            {
                case "name":
                    await page.FillAsync("#set-name", "docs");
                    break;
                case "sources":
                    await Expect(step).ToContainTextAsync("data");
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            var reading = await ReadingOrder.ReadAsync(page, "#dialog");
            found.AddRange(reading.Found.Select(read => $"{section}: {read}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task TheRestoreWizard_ReadsInTheOrderItIsDrawn_AtEveryScreen(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(TextSpacingDomTests.NowMs));
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var found = new List<string>();
        var runs = 0;
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
        {
            var reading = await ReadingOrder.ReadAsync(page, "#dialog");
            runs += reading.Runs;
            found.AddRange(reading.Found.Select(read => $"{screen}: {read}"));
        });

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsGreaterThan(100, runs, "the wizard drew too few words to judge");
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task TheCheck_FindsWordsReadOutOfTheOrderTheyAreDrawn_AndOnlyThose()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        // The samples sit below every view, which the page re-renders as it
        // polls, and are styled through the object model, as the page's policy
        // refuses style written into markup.
        await page.EvaluateAsync(
            """
            () => {
              const make = (tag, style, ...children) => {
                const element = document.createElement(tag);
                Object.assign(element.style, style);
                element.append(...children);
                return element;
              };
              const sample = (id, ...children) => {
                const element = make("div", { width: "300px", margin: "8px 0", position: "relative" }, ...children);
                element.id = id;
                return element;
              };
              const hidden = (text) => {
                const element = make("span", {}, text);
                element.setAttribute("aria-hidden", "true");
                return element;
              };
              const cell = (tag, text) => make(tag, {}, text);
              const probes = make("div", {});
              probes.id = "probes";
              probes.append(
                // Read forward: words that run on into the next line, a row, a
                // row that wraps, a column beside the last that begins higher
                // than its foot, a table, blocks one under another, words set
                // straight into a part that draws no box, and words scrolled
                // past the foot of a box that scrolls.
                sample("probe-runs-on", make("p", { width: "120px", margin: "0" },
                  "some words that wrap ", make("b", {}, "onto"), " the next line and on")),
                sample("probe-row", make("div", { display: "flex", gap: "8px" },
                  make("span", {}, "one"), make("span", {}, "two"), make("span", {}, "three"))),
                sample("probe-wraps", make("div", { display: "flex", flexWrap: "wrap", width: "120px" },
                  make("span", { width: "55px" }, "one"), make("span", { width: "55px" }, "two"), make("span", { width: "55px" }, "three"))),
                sample("probe-columns", make("div", { display: "flex", gap: "8px" },
                  make("div", { paddingTop: "40px" }, make("div", {}, "left one"), make("div", {}, "left two")),
                  make("div", {}, make("div", {}, "right one"), make("div", {}, "right two")))),
                sample("probe-table", make("table", {},
                  make("tr", {}, cell("th", "name"), cell("th", "size")),
                  make("tr", {}, cell("td", "notes.txt"), cell("td", "42 bytes")))),
                sample("probe-blocks", make("div", {}, "first"), make("div", {}, "second")),
                sample("probe-contents", make("span", { display: "contents" }, "first"), make("div", {}, "second")),
                sample("probe-scrolled", make("div", { height: "40px", overflow: "auto" },
                  make("div", {}, "one"), make("div", {}, "two"), make("div", {}, "three"), make("div", {}, "four")),
                  make("div", {}, "after")),
                // Read out of order: words the layout lifts above those before
                // them, a line laid out right to left, the same line with each
                // run in a part that draws no box of its own, words placed
                // over those before them, and words positioned up out of the
                // part that holds them.
                sample("probe-lifted", make("div", { display: "flex", flexDirection: "column" },
                  make("span", {}, "one"), make("span", {}, "two"), make("span", { order: "-1" }, "lifted"))),
                sample("probe-reversed", make("div", { display: "flex", flexDirection: "row-reverse", justifyContent: "flex-end", gap: "8px" },
                  make("span", {}, "first"), make("span", {}, "second"))),
                sample("probe-unboxed", make("div", { display: "flex", flexDirection: "row-reverse", justifyContent: "flex-end", gap: "8px" },
                  make("span", { display: "contents" }, make("b", {}, "first")), make("span", { display: "contents" }, make("b", {}, "second")))),
                sample("probe-placed", make("span", {}, "first"), make("span", { position: "absolute", left: "0", top: "0" }, "second")),
                sample("probe-lifted-out", make("div", { marginTop: "60px" }, "first"),
                  make("div", { position: "relative" }, make("span", { position: "absolute", top: "-77px" }, "lifted"), make("span", {}, "after"))),
                // Not judged: words hidden from assistive technology, and
                // words drawn above the page, where no one sees them.
                sample("probe-hidden", make("div", { display: "flex", flexDirection: "row-reverse", justifyContent: "flex-end", gap: "8px" },
                  hidden("first"), hidden("second"))),
                sample("probe-above", make("span", {}, "first"), make("span", { position: "absolute", left: "0", top: "-100000px" }, "second")));
              document.body.append(probes);
            }
            """);

        async Task<ReadingOrder.Reading> ReadAsync(string id) => await ReadingOrder.ReadAsync(page, $"#{id}");

        foreach (var id in new[] { "probe-runs-on", "probe-row", "probe-wraps", "probe-columns", "probe-table", "probe-blocks", "probe-contents", "probe-scrolled" })
        {
            var reading = await ReadAsync(id);
            Assert.IsGreaterThan(1, reading.Runs, $"{id} drew too few words to judge");
            Assert.IsEmpty(reading.Found, $"{id}: {string.Join(Environment.NewLine, reading.Found)}");
        }

        Assert.Contains("\"two\" → \"lifted\": goes up", Assert.ContainsSingle((await ReadAsync("probe-lifted")).Found), StringComparison.Ordinal);
        Assert.Contains("\"first\" → \"second\": goes back to the left", Assert.ContainsSingle((await ReadAsync("probe-reversed")).Found), StringComparison.Ordinal);
        Assert.Contains("\"first\" → \"second\": goes back to the left", Assert.ContainsSingle((await ReadAsync("probe-unboxed")).Found), StringComparison.Ordinal);
        Assert.Contains("\"first\" → \"second\": lands on what it left", Assert.ContainsSingle((await ReadAsync("probe-placed")).Found), StringComparison.Ordinal);
        Assert.Contains("\"first\" → \"lifted\": goes up", Assert.ContainsSingle((await ReadAsync("probe-lifted-out")).Found), StringComparison.Ordinal);

        var hidden = await ReadAsync("probe-hidden");
        Assert.AreEqual(0, hidden.Runs);
        var above = await ReadAsync("probe-above");
        Assert.AreEqual(1, above.Runs);
        Assert.IsEmpty(above.Found);
    }
}
