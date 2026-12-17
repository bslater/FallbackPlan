using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-fifth rule of NFR-UX-001's automated audit, WCAG 2.2's labels or
/// instructions (3.3.2): every field the console shows says what it takes in
/// words that stay on show as a person types, and a field that takes a form
/// a person could not guess, or means something when left blank, says that
/// form and that meaning there too (ADR-0036 Amendment 53). Every place
/// <see cref="EveryPlace"/> walks is read, and so are the places it does not
/// reach: sign-in, the first account's creation at sign-in and at set-up, a
/// snapshot's deletion, an archive's adoption, the filter of a timeline of
/// two sets, and letting every unfinished restore and every kept receipt go.
/// Each field is judged by <see cref="FieldForms"/>, and a field it does not
/// judge, or one it judges that no place showed, is a finding. The check is
/// shown to find a field named only by a placeholder, one named only by a
/// name a screen reader hears, one whose label is hidden, one whose form is
/// only in its placeholder and one nobody judged, and to pass over a form
/// said in a label or in the line that describes a field, a field named by
/// the words another element holds, a tick box, a hidden field and every
/// field behind an open modal dialog. Whether the words chosen read well is
/// left for the manual audit. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class FieldInstructionsDomTests
{
    /// <summary>The fields only the places this class visits itself show.</summary>
    private static readonly string[] OutsideTheWalk =
    [
        "signin-user", "signin-pass", "setup-user", "setup-user-pass", "setup-user-confirm", "delete-passphrase",
        "adopt-passphrase", "adopt-name", "snapshot-filter", "forget-all-runs-days", "forget-all-receipts-days",
    ];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryFieldTheWalkReaches_SaysWhatItTakes_InWordsOnShow()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var places = 0;
        await EveryPlace.WalkAsync(async (page, where) =>
        {
            places++;
            found.AddRange(await FieldForms.FindAsync(page, where, seen));
        });

        Assert.IsGreaterThan(80, places, $"the walk reached {places} places, too few to judge");
        found.AddRange(FieldForms.Unseen(seen, FieldForms.Judged.Except(OutsideTheWalk)));
        Assert.IsEmpty(found, $"in {places} places:" + Environment.NewLine + string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task EveryFieldThePlacesPastTheWalkShow_SaysWhatItTakes_InWordsOnShow()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = command => command switch
            {
                DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.100" },
                _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
            };
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl);
            await Expect(page.Locator("#signin h1")).ToHaveTextAsync("Sign in");
            found.AddRange(await FieldForms.FindAsync(page, "sign-in", seen));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = command => command switch
            {
                DescribeServiceCommand => Wire.Describe("users_required"),
                _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
            };
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl);
            await Expect(page.Locator("#signin h1")).ToHaveTextAsync("Create the first account");
            found.AddRange(await FieldForms.FindAsync(page, "the first account at sign-in", seen));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            var provisioned = false;
            harness.Clients.Client.Respond = command =>
            {
                switch (command)
                {
                    case DescribeServiceCommand:
                        return Wire.Describe(provisioned ? "users_required" : "setup_required");
                    case ProvisionInstallationCommand:
                        provisioned = true;
                        return new ConfigurationChangeResult(["This installation is set up."]);
                    default:
                        return new AcknowledgedResult();
                }
            };
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl);
            await page.CheckAsync("#setup-ack");
            await page.ClickAsync("[data-action=\"setup-begin\"]");
            await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
            await page.FillAsync("#setup-confirm", "Vault-Door-19-Kestrel-Harbour");
            var finish = page.Locator("[data-action=\"setup-finish\"]");
            await Expect(finish).ToBeEnabledAsync();
            await finish.ClickAsync();
            await Expect(page.Locator("#setup-user")).ToBeVisibleAsync();
            found.AddRange(await FieldForms.FindAsync(page, "the first account at set-up", seen));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = Filled(NowMs);
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();

            await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
            await Expect(page.Locator("#snapshot-filter")).ToBeVisibleAsync();
            found.AddRange(await FieldForms.FindAsync(page, "a timeline of two sets", seen));
            await page.Locator("#view-snapshots [data-action=\"delete-snapshot\"]").First.ClickAsync();
            await Expect(page.Locator("#delete-passphrase")).ToBeVisibleAsync();
            found.AddRange(await FieldForms.FindAsync(page, "a snapshot's deletion", seen));

            await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
            await page.ClickAsync("[data-action=\"forget-all-runs\"]");
            await Expect(page.Locator("#forget-all-runs-days")).ToBeVisibleAsync();
            found.AddRange(await FieldForms.FindAsync(page, "letting every unfinished restore go", seen));

            await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
            await page.ClickAsync("[data-action=\"forget-all-receipts\"]");
            await Expect(page.Locator("#forget-all-receipts-days")).ToBeVisibleAsync();
            found.AddRange(await FieldForms.FindAsync(page, "letting every kept receipt go", seen));

            await page.GotoAsync($"{harness.TokenedUrl}#config");
            await page.ClickAsync("[data-action=\"dest-discover\"]");
            await page.ClickAsync("[data-action=\"dest-adopt\"]");
            await Expect(page.Locator("#adopt-passphrase")).ToBeVisibleAsync();
            found.AddRange(await FieldForms.FindAsync(page, "an archive's adoption", seen));
        }

        found.AddRange(FieldForms.Unseen(seen, OutsideTheWalk));
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task TheCheck_FindsAFieldNamedByNoWordsOnShow_AFormSaidOnlyInAPlaceholder_AndAFieldNobodyJudged()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync(
            """
            <main>
              <input type="password" id="setup-pass" placeholder="the passphrase for this installation">
              <input type="password" id="setup-confirm" aria-label="the same passphrase, again">
              <label for="rst-output" hidden>Folder</label><input type="text" id="rst-output">
              <label>background window <input type="text" id="svc-window" placeholder="any hour — e.g. 22:00-06:00"></label>
              <label>probe <input type="text" id="probe-unjudged"></label>
              <label>background read limit (a rate, e.g. 40 MiB/s; blank = unlimited) <input type="text" id="svc-read-limit"></label>
              <label for="dest-region">region</label>
              <input type="text" id="dest-region" aria-describedby="region-form">
              <p id="region-form">as the store names it, e.g. us-east-1</p>
              <span id="port-name">Port</span><input type="text" id="pair-port" aria-labelledby="port-name">
              <label>Set <select id="sync-set"><option>docs</option></select></label>
              <input type="checkbox" id="probe-box">
              <input type="hidden" id="probe-secret">
              <div hidden><input type="text" id="probe-gone"></div>
            </main>
            """);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var found = await FieldForms.FindAsync(page, "planted", seen);
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(found.Where(line => line == "planted: setup-pass is named by no words on show"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "planted: setup-confirm is named by no words on show"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "planted: rst-output is named by no words on show"), all);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: svc-window does not say two times, and what blank means — \"background window\""), all);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: probe-unjudged is a field nobody has judged — \"probe\""), all);
        Assert.HasCount(5, found, all);
        CollectionAssert.AreEquivalent(
            new[] { "setup-pass", "setup-confirm", "rst-output", "svc-window", "probe-unjudged", "svc-read-limit", "dest-region", "pair-port", "sync-set" },
            seen.ToArray());
        _ = Assert.ContainsSingle(FieldForms.Unseen(seen, ["svc-window", "dest-prefix"]));

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.innerHTML = `<label>Port <input type="text" id="pair-port"></label>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await FieldForms.FindAsync(page, "behind", seen);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    /// <summary>
    /// A service with two sets, a snapshot to delete, two unfinished restores,
    /// two kept receipts and an archive to adopt.
    /// </summary>
    private static Func<ServiceCommand, ServiceResult> Filled(ulong now)
    {
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        return command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set("other", new string('b', 32)), Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now)]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            DeleteSnapshotsCommand preview => new DeleteSnapshotsResult(
                preview.SetId, Applied: false,
                [.. preview.SnapshotIds.Select(id => new SnapshotDeletionOutcome(id, "would-delete", ["vault"]))],
                ["docs: snap-1 would be deleted (fake)"]),
            ListRestoreRunsCommand => new RestoreRunsResult(
                [
                    new RestoreRunDescriptor("0123456789abcdef", "snap-1", "docs", "/restore/out", now - 3_600_000),
                    new RestoreRunDescriptor("fedcba9876543210", "snap-1", "docs", "/restore/two", now - 7_200_000),
                ]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
                [
                    new RestoreReceiptDescriptor("run-1", "complete", now, "snap-1", "/restore", 3, 0, 0, 0, 0, Set: "docs"),
                    new RestoreReceiptDescriptor("run-2", "complete", now, "snap-1", "/restore", 3, 0, 0, 0, 0, Set: "docs"),
                ],
                2),
            DiscoverArchivesCommand => new ArchivesDiscoveredResult(
                "vault",
                [
                    new DiscoveredArchiveDescriptor(
                        new string('c', 32), 2, 1_700_000_000_000, "fallbackplan-agent/0.1",
                        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(KekDerivation.SaltLength)),
                        parameters.MemoryKiB, parameters.Iterations, parameters.Parallelism, new string('d', 64),
                        SnapshotObjects: 3, HighestPublicationSequence: 12, OwnedBySet: null, SameInstallation: false),
                ],
                []),
            _ => new AcknowledgedResult(),
        };
    }
}
