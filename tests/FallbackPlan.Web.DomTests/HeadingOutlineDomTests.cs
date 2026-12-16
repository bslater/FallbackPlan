using System.Text.Json;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-eighth rule of NFR-UX-001's automated audit, WCAG 2.2's info and
/// relationships (1.3.1) for the outline the headings draw, where the link past
/// the bar left it unwalked (ADR-0036 Amendment 43): in views filled with sets,
/// snapshots and jobs, in every dialog the views open, at every step of the
/// new-set wizard and at every screen of the restore wizard to its result
/// (ADR-0036 Amendment 47), signed in as the installation's owner. Every view
/// has one first-level heading, its own heading at the second level, and no
/// heading more than one level below the one before. Every dialog leads with
/// its title at the third level, holds no heading above it and passes over no
/// level beneath it. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class HeadingOutlineDomTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Each heading on show within what the selector names, in the order it
    /// reads: its level, its words and its id. With no selector, the page
    /// outside any open dialog.
    /// </summary>
    private const string HeadingsScript =
        """
        scope => JSON.stringify([...(scope ? document.querySelector(scope) : document).querySelectorAll("h1, h2, h3, h4, h5, h6, [role=heading]")]
          .filter(heading => heading.checkVisibility() && (scope || !heading.closest("dialog")))
          .map(heading => ({
            level: Number(heading.getAttribute("aria-level") ?? heading.tagName.slice(1)),
            text: heading.textContent.replace(/\s+/g, " ").trim(),
            id: heading.id,
          })))
        """;

    [TestMethod]
    public async Task EveryView_FilledWithSetsSnapshotsAndJobs_HasOneFirstLevelHeading_AndPassesOverNoLevel()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var found = new List<string>();
        var beneath = 0;
        foreach (var view in TextSpacingDomTests.Views)
        {
            await TextSpacingDomTests.ShowAsync(page, view);
            var headings = await HeadingsAsync(page, null);
            var top = headings.Where(heading => heading.Level == 1).ToList();
            if (top.Count != 1 || top[0].Text != "FallbackPlan")
            {
                found.Add($"{view}: first-level headings [{string.Join(", ", top.Select(heading => heading.Text))}]");
            }

            var own = await HeadingsAsync(page, $"#view-{view}");
            if (own.Count == 0 || own[0].Level != 2)
            {
                found.Add($"{view}: the view opens {(own.Count == 0 ? "with no heading" : $"with \"{own[0].Text}\" at level {own[0].Level}")}");
            }

            beneath += own.Count(heading => heading.Level > 2);
            found.AddRange(Passed(view, headings));
        }

        Assert.IsGreaterThan(10, beneath, "the views drew too few headings beneath their own to judge");
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task EveryDialogTheViewsOpen_LeadsWithItsTitleAtTheThirdLevel_AndPassesOverNoLevel()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync();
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
                found.AddRange(Judged($"{view} {opener}", await HeadingsAsync(page, "#dialog")));
                await TextSpacingDomTests.CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task TheNewSetWizard_LeadsWithItsTitleAtTheThirdLevel_AndPassesOverNoLevel_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync();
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

            found.AddRange(Judged(section, await HeadingsAsync(page, "#dialog")));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task TheRestoreWizard_LeadsWithItsTitleAtTheThirdLevel_AndPassesOverNoLevel_AtEveryScreen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(TextSpacingDomTests.NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var found = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(
            page, async screen => found.AddRange(Judged(screen, await HeadingsAsync(page, "#dialog"))));

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    /// <summary>
    /// What is wrong with a dialog's outline: a title that does not lead it or
    /// sits at another level than the third, a heading above the title, or a
    /// level passed over.
    /// </summary>
    private static IEnumerable<string> Judged(string screen, IReadOnlyList<Heading> headings)
    {
        if (headings.Count == 0)
        {
            yield return $"{screen}: no heading";
            yield break;
        }

        if (headings[0].Id != "dialog-title" || headings[0].Level != 3)
        {
            yield return $"{screen}: leads with \"{headings[0].Text}\" at level {headings[0].Level}{(headings[0].Id == "dialog-title" ? "" : ", not its title")}";
        }

        foreach (var heading in headings.Skip(1).Where(heading => heading.Level < 3))
        {
            yield return $"{screen}: \"{heading.Text}\" at level {heading.Level} is above the title";
        }

        foreach (var passed in Passed(screen, headings))
        {
            yield return passed;
        }
    }

    /// <summary>Each heading more than one level below the one before it.</summary>
    private static IEnumerable<string> Passed(string screen, IReadOnlyList<Heading> headings)
    {
        for (var i = 1; i < headings.Count; i++)
        {
            if (headings[i].Level > headings[i - 1].Level + 1)
            {
                yield return $"{screen}: \"{headings[i].Text}\" at level {headings[i].Level} follows \"{headings[i - 1].Text}\" at level {headings[i - 1].Level}";
            }
        }
    }

    private static async Task<IReadOnlyList<Heading>> HeadingsAsync(IPage page, string? scope)
    {
        var json = await page.EvaluateAsync<string>(HeadingsScript, scope);
        return JsonSerializer.Deserialize<Heading[]>(json, Json) ?? [];
    }

    private sealed record Heading(int Level, string Text, string Id);
}
