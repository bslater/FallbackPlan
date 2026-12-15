using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The fourteenth rule of NFR-UX-001's automated audit, WCAG 2.2's status
/// messages (4.1.3): what the console writes into the page in answer to an
/// action, where focus does not go, is announced without the person looking
/// for it. Each message lands in a live region the page already had, so a
/// screen reader hears the change, and the same message said again is
/// written again (ADR-0036 Amendment 16).
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class StatusMessagesDomTests
{
    private const string PassphraseText = "the console status passphrase";

    [TestMethod]
    public async Task TheCheck_FindsAMessageNoLiveRegionCarries_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(page.Locator("#view-overview")).ToBeVisibleAsync();

        // The page's policy refuses style and script written into markup, so
        // the samples are made through the object model, and below every view.
        await page.EvaluateAsync(
            """
            () => {
              const make = (id, attributes) => {
                const element = document.createElement("div");
                element.id = id;
                for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
                return element;
              };
              document.body.append(
                make("probe-plain", {}),
                make("probe-status", { role: "status" }),
                make("probe-polite", { "aria-live": "polite" }),
                make("probe-off", { "aria-live": "polite" }),
                make("probe-hidden", { role: "status", "aria-hidden": "true" }),
                make("probe-host", {}));
              document.getElementById("probe-off").append(make("probe-off-inner", { "aria-live": "off" }));
            }
            """);
        await StatusMessages.WatchAsync(page);
        await page.EvaluateAsync(
            """
            () => {
              const say = (id, text) => {
                const line = document.createElement("p");
                line.textContent = text;
                document.getElementById(id).append(line);
                return line;
              };
              say("probe-plain", "said where nothing announces it");
              say("probe-status", "said in a status region");
              say("probe-polite", "said in a polite region");
              say("probe-off-inner", "said where announcing is turned off");
              say("probe-hidden", "said where assistive technology is kept out");
              const late = document.createElement("div");
              late.setAttribute("role", "status");
              late.id = "probe-late";
              document.getElementById("probe-host").append(late);
              say("probe-late", "said in a region written with it");
            }
            """);

        Assert.StartsWith("in no live region", await StatusMessages.UnannouncedAsync(page.Locator("#probe-plain p")));
        Assert.IsNull(await StatusMessages.UnannouncedAsync(page.Locator("#probe-status p")));
        Assert.IsNull(await StatusMessages.UnannouncedAsync(page.Locator("#probe-polite p")));
        Assert.StartsWith("in a live region turned off", await StatusMessages.UnannouncedAsync(page.Locator("#probe-off-inner p")));
        Assert.StartsWith("hidden from assistive technology", await StatusMessages.UnannouncedAsync(page.Locator("#probe-hidden p")));
        Assert.StartsWith("in a live region written with it", await StatusMessages.UnannouncedAsync(page.Locator("#probe-late p")));
    }

    [TestMethod]
    public async Task ApplyingRetention_WithTheWrongPassphrase_SaysSoWhereItIsHeard()
    {
        var recipientScalar = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        using var authority = Derive(PassphraseText, salt);
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Sealed(recipientScalar, salt, authority, command => command switch
        {
            RetentionCommand => new RetentionResult(["docs: 1 snapshot tombstoned (fake)"]),
            _ => null,
        });
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");

        await page.ClickAsync("[data-action=\"retention-apply\"]");
        await page.FillAsync("#retention-passphrase", "not the passphrase of anything here");
        await page.FillAsync("#confirm-word", "apply");
        await StatusMessages.WatchAsync(page);
        await page.ClickAsync("#retention-apply-go");

        var said = page.Locator("#retention-said li");
        await Expect(said).ToContainTextAsync("does not open");
        var why = await StatusMessages.UnannouncedAsync(said);
        Assert.IsNull(why, why);

        await SaidAgainAsync(page, said, "#retention-apply-go");
    }

    [TestMethod]
    public async Task DeletingASnapshot_WithTheWrongPassphrase_SaysSoWhereItIsHeard()
    {
        var recipientScalar = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        using var authority = Derive(PassphraseText, salt);
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Sealed(recipientScalar, salt, authority, command => command switch
        {
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now, "snap-2")]),
            DeleteSnapshotsCommand preview => new DeleteSnapshotsResult(
                preview.SetId, Applied: false,
                [.. preview.SnapshotIds.Select(id => new SnapshotDeletionOutcome(id, "would-delete", ["vault"]))],
                ["docs: snap-2 would be deleted (fake)"]),
            _ => null,
        });
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");

        var row = page.Locator("#view-snapshots tr", new() { HasText = "snap-2" });
        await row.Locator("[data-action=\"delete-snapshot\"]").ClickAsync();
        await Expect(page.Locator("#dialog")).ToContainTextAsync("would be deleted");
        await page.FillAsync("#delete-passphrase", "not the passphrase of anything here");
        await page.FillAsync("#confirm-word", "delete");
        await StatusMessages.WatchAsync(page);
        await page.ClickAsync("#delete-snapshot-go");

        var said = page.Locator("#delete-said li");
        await Expect(said).ToContainTextAsync("does not open");
        var why = await StatusMessages.UnannouncedAsync(said);
        Assert.IsNull(why, why);

        await SaidAgainAsync(page, said, "#delete-snapshot-go");
    }

    [TestMethod]
    public async Task UnlockingABackup_WithTheWrongPassphrase_SaysSoWhereItIsHeard()
    {
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now)]),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");

        await page.ClickAsync("[data-action=\"browse\"]");
        await page.FillAsync("#gate-passphrase", "not the passphrase");
        await StatusMessages.WatchAsync(page);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");

        var said = page.Locator("#dialog .warnings li");
        await Expect(said).ToContainTextAsync("does not open");
        var why = await StatusMessages.UnannouncedAsync(said);
        Assert.IsNull(why, why);

        // The gate takes the passphrase afresh each time it is refused.
        await page.FillAsync("#gate-passphrase", "nor this one");
        await SaidAgainAsync(page, said, "[data-action=\"gate-unlock\"]");
    }

    // The same refusal a second time is said a second time: written afresh
    // where it is heard, not left standing as it was.
    private static async Task SaidAgainAsync(IPage page, ILocator said, string go)
    {
        await said.EvaluateAsync("line => { line.dataset.heard = \"\"; }");
        await StatusMessages.WatchAsync(page);
        await page.ClickAsync(go);

        var again = said.And(page.Locator("li:not([data-heard])"));
        await Expect(again).ToContainTextAsync("does not open");
        var why = await StatusMessages.UnannouncedAsync(again);
        Assert.IsNull(why, why);
    }

    private static RepositoryReadAuthority Derive(string passphraseText, byte[] salt)
    {
        using var passphrase = Passphrase.Create(passphraseText);
        return WriteOnlyDerivation.Derive(
            passphrase, RepositoryCreationSettings.Default.KdfParameters, salt, KdfValidationMode.OpenRepository);
    }

    // A service that can seal a grant for this passphrase, answering the rest
    // as given and acknowledging what is left.
    private static Func<ServiceCommand, ServiceResult> Sealed(
        byte[] recipientScalar, byte[] salt, RepositoryReadAuthority authority, Func<ServiceCommand, ServiceResult?> rest)
    {
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        var description = Wire.Describe("ready", signedInUser: "owner") with
        {
            RestoreGrantRecipient = Convert.ToHexStringLower(ContentSealing.PublicKeyOf(recipientScalar)),
            KdfSalt = Convert.ToHexStringLower(salt),
            KdfMemoryKib = parameters.MemoryKiB,
            KdfIterations = parameters.Iterations,
            KdfParallelism = parameters.Parallelism,
            SealingPublicKey = Convert.ToHexStringLower(authority.Credential.SealingPublicKey),
        };
        return command => command switch
        {
            DescribeServiceCommand => description,
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([]),
            _ => rest(command) ?? new AcknowledgedResult(),
        };
    }
}
