using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-seventh rule of NFR-UX-001's automated audit, WCAG 2.2's link
/// purpose in context (2.4.4): every link the console shows, and every button
/// it draws as a link, is named by words, words that say where it goes or
/// what it opens rather than "here" or "more", and no two named alike in the
/// same words around them go to different places (ADR-0036 Amendment 55).
/// Every place <see cref="EveryPlace"/> walks is read, and so is the one link
/// set among words that walk does not reach: the overview of a console with
/// no backup set, which sends a person to the configuration. Each place a
/// link goes, the seven views, the link past the bar, a job's details, a
/// folder chosen in the picker and a step through a backup's folders, must
/// be seen somewhere. The check is shown to find a link named by no words,
/// links named "here" and "More", and two links named alike that go to
/// different places, and to pass over a link named by its words or by its
/// label, links named alike whose words around them tell them apart, links
/// named alike that go to the same place, a hidden link and every link
/// behind an open modal dialog. Whether the words chosen say it well is left
/// for the manual audit. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class LinkPurposeDomTests
{
    /// <summary>Every place the walk's links go, by address or by what a button drawn as a link does.</summary>
    private static readonly string[] Destinations =
    [
        "#overview", "#snapshots", "#jobs", "#notices", "#config", "#maintenance", "#diagnostics", "#main",
        "job-details", "picker-to", "browse-to",
    ];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryLinkTheWalkReaches_SaysWhereItGoes()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var places = 0;
        await EveryPlace.WalkAsync(async (page, where) =>
        {
            places++;
            found.AddRange(await LinkPurpose.FindAsync(page, where, seen));
        });

        Assert.IsGreaterThan(80, places, $"the walk reached {places} places, too few to judge");
        found.AddRange(Destinations.Where(goesTo => !seen.Contains(goesTo)).Select(goesTo => $"no place showed a link to {goesTo}"));
        Assert.IsEmpty(found, $"in {places} places:" + Environment.NewLine + string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task TheLinkAmongWordsOfAConsoleWithNoSet_SaysWhereItGoes()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            GetStatusCommand => new StatusResult("vm", [], NowMs, []),
            ListBackupSetsCommand => new BackupSetsResult([]),
            ListJobsCommand => new JobsResult([]),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        var link = page.Locator("#view-overview .card.empty a");
        await Expect(link).ToHaveAttributeAsync("href", "#config");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var found = await LinkPurpose.FindAsync(page, "a console with no set", seen);
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        Assert.Contains("#config", seen);
    }

    [TestMethod]
    public async Task TheCheck_FindsALinkNamedByNothing_OrByWordsThatSayNothing_AndLinksNamedAlikeGoingApart()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync(
            """
            <main>
              <p>The report is <a href="#report" id="probe-here">here</a>.</p>
              <p><a href="#arrow" id="probe-mute"><span aria-hidden="true">→</span></a></p>
              <p><button type="button" class="link-button" id="probe-more" data-action="expand" data-row="1">More</button></p>
              <p>Either <a href="#june">Report</a> or <a href="#july">Report</a>.</p>
              <ul>
                <li>June: <a href="#june-sales">Sales</a></li>
                <li>July: <a href="#july-sales">Sales</a></li>
              </ul>
              <p>Go to <a href="#config">Configuration</a>, and from there to <a href="#config">Configuration</a>.</p>
              <p><a href="#labelled" aria-label="The labelled report">here</a></p>
              <p><button type="button" class="link-button" data-action="open-row" data-row="2">Job of 1 June</button></p>
              <p hidden><a href="#gone">here</a></p>
            </main>
            """);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var found = await LinkPurpose.FindAsync(page, "planted", seen);
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(found.Where(line => line == "planted: a#probe-here, \"here\", says nothing of where it goes"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "planted: a#probe-mute is named by no words"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "planted: button#probe-more.link-button, \"More\", says nothing of where it goes"), all);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: \"Report\" names links that go to #july and #june in \"Either Report or Report.\""), all);
        Assert.HasCount(4, found, all);
        Assert.Contains("expand", seen);
        Assert.Contains("open-row", seen);
        Assert.DoesNotContain("#gone", seen);

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.innerHTML = `<p>Nothing to follow</p>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await LinkPurpose.FindAsync(page, "behind", seen);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }
}
