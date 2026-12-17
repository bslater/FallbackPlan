using FallbackPlan.TestSupport;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-eighth rule of NFR-UX-001's automated audit, WCAG 2.2's headings
/// and labels (2.4.6): every heading the console shows is named by words that
/// say something alone, heads something, and is not named like another at its
/// level beneath the same heading; and no two fields are named alike with
/// nothing around them, no group, dialog, region or row of their own, to tell
/// them apart (ADR-0036 Amendment 56). Every place <see cref="EveryPlace"/>
/// walks is read from the accessibility tree Chromium builds. The check is
/// shown to find a heading named by no words, a heading named "Details", a
/// heading with nothing beneath it, two headings named alike beneath one,
/// two fields named alike in one region, a text field named like the choice
/// beside it and a field named "Value", and to pass over headings named alike
/// beneath different headings, fields named alike in groups named apart, a
/// hidden heading and all that is behind an open modal dialog. Whether the
/// words chosen say it well is left for the manual audit. This does not
/// establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class HeadingsAndLabelsDomTests
{
    [TestMethod]
    public async Task EveryHeadingAndFieldTheWalkReaches_SaysWhatItHeadsOrIsFor_AndIsToldApart()
    {
        var found = new List<string>();
        var judged = new HeadingsAndLabels.Judged();
        var places = 0;
        await EveryPlace.WalkAsync(async (page, where) =>
        {
            places++;
            found.AddRange(await HeadingsAndLabels.FindAsync(page, where, judged));
        });

        Assert.IsGreaterThan(80, places, $"the walk reached {places} places, too few to judge");
        Assert.IsGreaterThan(100, judged.Headings, $"the walk read {judged.Headings} headings, too few to judge");
        Assert.IsGreaterThan(150, judged.Fields, $"the walk read {judged.Fields} fields, too few to judge");
        Assert.IsEmpty(found, $"in {places} places:" + Environment.NewLine + string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task TheCheck_FindsHeadingsAndFieldsThatSayNothingOrAreNotToldApart()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync(
            """
            <main>
              <h1>Console</h1>
              <section aria-labelledby="maintenance">
                <h2 id="maintenance">Maintenance</h2>
                <h3><span aria-hidden="true">🔧</span></h3><p>Mended</p>
                <h3>Details</h3><p>Of the run</p>
                <h3>Empty</h3>
                <h3>Verify</h3><p>The sets</p>
                <h3>Verify</h3><p>The destinations</p>
                <label for="first-set">Set</label><select id="first-set"><option>docs</option></select>
                <label for="second-set">Set</label><select id="second-set"><option>docs</option></select>
                <div role="group" aria-labelledby="where">
                  <span id="where">Where the files land</span>
                  <label><input type="radio" name="target"> <b id="folder">A folder</b></label>
                  <input type="text" aria-labelledby="folder">
                </div>
                <label for="value">Value</label><input id="value">
                <div role="group" aria-labelledby="sync">
                  <h3 id="sync">Sync</h3>
                  <label for="sync-to">Destination</label><select id="sync-to"><option>vault</option></select>
                </div>
                <div role="group" aria-labelledby="copy">
                  <h3 id="copy">Copy</h3>
                  <label for="copy-to">Destination</label><select id="copy-to"><option>vault</option></select>
                </div>
                <h3 hidden>Details</h3>
              </section>
              <section aria-labelledby="jobs">
                <h2 id="jobs">Jobs</h2>
                <h3>Verify</h3><p>The last run</p>
              </section>
            </main>
            """);

        var judged = new HeadingsAndLabels.Judged();
        var found = await HeadingsAndLabels.FindAsync(page, "planted", judged);
        var all = string.Join(Environment.NewLine, found);
        string[] expected =
        [
            "planted: a heading at level 3 is named by no words",
            "planted: the heading \"Details\" says nothing of what it heads",
            "planted: the heading \"Empty\" heads nothing",
            "planted: the textbox \"Value\" says nothing of what it is for",
            "planted: 2 headings at level 3 beneath \"Maintenance\" are named \"Verify\" in region \"Maintenance\"",
            "planted: 2 fields are named \"A folder\" with nothing to tell them apart in group \"Where the files land\" in region \"Maintenance\"",
            "planted: 2 fields are named \"Set\" with nothing to tell them apart in region \"Maintenance\"",
        ];
        foreach (var line in expected)
        {
            _ = Assert.ContainsSingle(found.Where(finding => finding == line), all);
        }

        Assert.HasCount(expected.Length, found, all);
        Assert.AreEqual(11, judged.Headings, all);
        Assert.AreEqual(7, judged.Fields, all);

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.setAttribute("aria-labelledby", "rename");
              modal.innerHTML = `<h3 id="rename">Rename the set</h3><label>New name <input></label>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await HeadingsAndLabels.FindAsync(page, "behind", new HeadingsAndLabels.Judged());
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }
}
