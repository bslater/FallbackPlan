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
/// screen reader hears the change, and the same refusal said again is
/// written again (ADR-0036 Amendment 16). What it says as a person types or
/// ticks is heard too, and a live region is written only when what it says
/// changes (ADR-0036 Amendment 17), and so is a refusal at sign-in, whose
/// screen keeps what a person types as the service is asked again (ADR-0036
/// Amendment 18).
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

        await SaidAgainAsync(page, said, "#retention-apply-go", "does not open");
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

        await SaidAgainAsync(page, said, "#delete-snapshot-go", "does not open");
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
        await SaidAgainAsync(page, said, "[data-action=\"gate-unlock\"]", "does not open");
    }

    [TestMethod]
    public async Task TheCount_CountsEachChangeInsideALiveRegion_AndNothingElse()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(page.Locator("#view-overview")).ToBeVisibleAsync();
        await page.EvaluateAsync(
            """
            () => {
              for (const [id, role] of [["probe-said", "status"], ["probe-still", "status"], ["probe-quiet", null]]) {
                const element = document.createElement("div");
                element.id = id;
                if (role) element.setAttribute("role", role);
                element.innerHTML = "<p>as it stood</p>";
                document.body.append(element);
              }
            }
            """);

        await StatusMessages.WatchAsync(page);
        await page.EvaluateAsync(
            """
            () => {
              const said = document.getElementById("probe-said");
              said.innerHTML = "<p>as it stood</p>";
              said.innerHTML = "<p>as it stood</p>";
              document.getElementById("probe-quiet").innerHTML = "<p>changed where nothing is heard</p>";
            }
            """);

        Assert.AreEqual(2, await StatusMessages.WritesAsync(page.Locator("#probe-said p")), "the same words written twice are said twice");
        Assert.AreEqual(0, await StatusMessages.WritesAsync(page.Locator("#probe-still p")));
        Assert.AreEqual(0, await StatusMessages.WritesAsync(page.Locator("#probe-quiet p")), "a change no region carries is said nowhere");
    }

    [TestMethod]
    public async Task TheNewSetWizardsSources_SayWhatIsTicked_AndWhatABackupWouldCapture_WhereItIsHeard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Editing(_ => new SetDraftValidationResult([], []));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenWizardAsync(harness, context);
        await page.FillAsync("#set-name", "docs");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "sources");

        await StatusMessages.WatchAsync(page);
        await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");

        var summary = page.Locator("#sel-summary");
        await Expect(summary).ToContainTextAsync("1 folder selected");
        var why = await StatusMessages.UnannouncedAsync(summary);
        Assert.IsNull(why, why);

        var capture = page.Locator("#change-preview p");
        await Expect(capture).ToBeVisibleAsync();
        why = await StatusMessages.UnannouncedAsync(capture);
        Assert.IsNull(why, why);
    }

    [TestMethod]
    public async Task TheNewSetWizardsDestinations_SayARefusal_WhereItIsHeard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Editing(draft => new SetDraftValidationResult(
            draft.Destinations?.Contains("vault") == true ? [PlacementRefusal] : [], []));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenWizardAsync(harness, context);
        await page.FillAsync("#set-name", "docs");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "destinations");

        await StatusMessages.WatchAsync(page);
        await page.CheckAsync("[data-dest-check=\"vault\"]");

        var refusal = page.Locator("#draft-defects li");
        await Expect(refusal).ToContainTextAsync("shares a volume");
        var why = await StatusMessages.UnannouncedAsync(refusal);
        Assert.IsNull(why, why);
    }

    [TestMethod]
    public async Task TheNewSetWizardsLastStep_SaysTheNextRunsAndWhatEachRootWouldGet_OnceAsEachChanges()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Editing(draft => new SetDraftValidationResult(
            [],
            [draft.Schedule == "every 6h" ? "2026-12-16T06:00:00Z" : "2026-12-16T12:00:00Z"],
            Warnings: ["The set is kept at one destination."],
            RootVolumes: [new RootVolumeDescriptor(
                "/data", "/data", "btrfs", "btrfs",
                ThroughVolumeSnapshot: draft.CaptureThroughVolumeSnapshot == true ? true : null, LiveBecause: null)]));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenWizardAsync(harness, context);
        await page.FillAsync("#set-name", "docs");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("[data-dest-check=\"vault\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "other");
        await page.CheckAsync("input[name=sched-mode][value=every]");
        await page.FillAsync("#sched-n", "12");

        var runs = page.Locator("#sched-preview");
        var volume = page.Locator("[data-root-volume]");
        var warning = page.Locator("#draft-defects li");
        await Expect(runs).ToContainTextAsync("Next runs");
        await Expect(volume).ToHaveTextAsync("/data — btrfs at /data, which offers a Btrfs volume snapshot.");
        await Expect(warning).ToContainTextAsync("one destination");
        var before = await runs.TextContentAsync();

        // A changed schedule is said where it is heard; what it did not change
        // is not said again.
        await StatusMessages.WatchAsync(page);
        await page.FillAsync("#sched-n", "6");
        await Expect(runs).Not.ToHaveTextAsync(before!);
        var why = await StatusMessages.UnannouncedAsync(runs);
        Assert.IsNull(why, why);
        Assert.AreEqual(0, await StatusMessages.WritesAsync(volume), "the volume report did not change");
        Assert.AreEqual(0, await StatusMessages.WritesAsync(warning), "the warning did not change");

        // And so is the tick.
        await StatusMessages.WatchAsync(page);
        await page.CheckAsync("#set-capture-volume-snapshot");
        await Expect(volume).ToContainTextAsync("captures will be through a volume snapshot");
        why = await StatusMessages.UnannouncedAsync(volume);
        Assert.IsNull(why, why);
        Assert.AreEqual(0, await StatusMessages.WritesAsync(runs), "the next runs did not change");
        Assert.AreEqual(0, await StatusMessages.WritesAsync(warning), "the warning did not change");
    }

    [TestMethod]
    public async Task SettingUp_ThePassphrasesFindingsAndMatch_AreHeard_OnceAsEachChanges()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("setup_required"),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await page.CheckAsync("#setup-ack");
        await page.ClickAsync("[data-action=\"setup-begin\"]");
        await Expect(page.Locator("#setup-pass")).ToBeFocusedAsync();

        await StatusMessages.WatchAsync(page);
        await page.FillAsync("#setup-pass", "short");
        var finding = page.Locator("#setup-strength li").First;
        await Expect(finding).ToBeVisibleAsync();
        var why = await StatusMessages.UnannouncedAsync(finding);
        Assert.IsNull(why, why);

        await StatusMessages.WatchAsync(page);
        await page.FillAsync("#setup-confirm", "s");
        var mismatch = page.Locator("#setup-match p");
        await Expect(mismatch).ToHaveTextAsync("These do not match. Type the same passphrase in both fields.");
        why = await StatusMessages.UnannouncedAsync(mismatch);
        Assert.IsNull(why, why);
        Assert.AreEqual(0, await StatusMessages.WritesAsync(finding), "typing the confirmation does not change what is found of the passphrase");

        // Another letter in the confirmation changes neither.
        await StatusMessages.WatchAsync(page);
        await page.FillAsync("#setup-confirm", "sh");
        await Expect(mismatch).ToHaveTextAsync("These do not match. Type the same passphrase in both fields.");
        Assert.AreEqual(0, await StatusMessages.WritesAsync(mismatch), "the confirmation still does not match");
        Assert.AreEqual(0, await StatusMessages.WritesAsync(finding));
    }

    [TestMethod]
    public async Task SettingUp_TheFirstAccountsRules_AreHeard_OnceAsTheyChange()
    {
        await using var harness = await DomHarness.StartAsync();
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
        await Expect(page.GetByText("Create the first account")).ToBeVisibleAsync();

        await StatusMessages.WatchAsync(page);
        await page.FillAsync("#setup-user-pass", "short");
        var rule = page.Locator("#setup-account-rules li").First;
        await Expect(rule).ToBeVisibleAsync();
        var why = await StatusMessages.UnannouncedAsync(rule);
        Assert.IsNull(why, why);

        await StatusMessages.WatchAsync(page);
        await page.FillAsync("#setup-user-confirm", "s");
        var mismatch = page.Locator("#setup-account-rules li", new() { HasText = "do not match" });
        await Expect(mismatch).ToBeVisibleAsync();
        why = await StatusMessages.UnannouncedAsync(mismatch);
        Assert.IsNull(why, why);

        // Another letter in the confirmation changes nothing the rules say.
        await StatusMessages.WatchAsync(page);
        await page.FillAsync("#setup-user-confirm", "sh");
        await Expect(mismatch).ToBeVisibleAsync();
        Assert.AreEqual(0, await StatusMessages.WritesAsync(mismatch), "the rules did not change");
    }

    [TestMethod]
    public async Task SigningIn_WithAPasswordTheServiceRefuses_SaysSoWhereItIsHeard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.100" },
            LoginCommand => new ServiceError(ServiceErrorReason.Refused, "That name and password open no account here."),
            _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin")).ToBeVisibleAsync();

        await page.FillAsync("#signin-user", "owner");
        await page.FillAsync("#signin-pass", "not the password");
        await StatusMessages.WatchAsync(page);
        await page.ClickAsync("#signin-go");

        var said = page.Locator("#signin .warn");
        await Expect(said).ToContainTextAsync("open no account");
        var why = await StatusMessages.UnannouncedAsync(said);
        Assert.IsNull(why, why);

        // The password is taken afresh, from the name on, as the screen drawn
        // again used to take it.
        Assert.AreEqual("", await page.InputValueAsync("#signin-pass"));
        Assert.AreEqual("signin-user", await page.EvaluateAsync<string>("() => document.activeElement?.id"));

        await page.FillAsync("#signin-pass", "nor this one");
        await SaidAgainAsync(page, said, "#signin-go", "open no account");
    }

    [TestMethod]
    public async Task SigningIn_AsTheServiceIsAskedAgain_ARefusalIsNotSaidAgain_AndWhatIsTypedStays()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.100" },
            LoginCommand => new ServiceError(ServiceErrorReason.Refused, "That name and password open no account here."),
            _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin")).ToBeVisibleAsync();
        await page.FillAsync("#signin-user", "owner");
        await page.FillAsync("#signin-pass", "not the password");
        await page.ClickAsync("#signin-go");
        var said = page.Locator("#signin .warn");
        await Expect(said).ToContainTextAsync("open no account");

        // Signed out, the console asks the service again every thirty
        // seconds and draws the sign-in screen from its answer. A person
        // typing a password meanwhile keeps what they typed and where they
        // typed it, and the refusal already said is not said again.
        await page.FocusAsync("#signin-pass");
        await page.Keyboard.TypeAsync("half");
        await StatusMessages.WatchAsync(page);
        var answered = page.WaitForResponseAsync(response =>
            response.Url.EndsWith("/api/command", StringComparison.Ordinal)
            && (response.Request.PostData?.Contains("describe_service", StringComparison.Ordinal) ?? false));
        await page.Clock.RunForAsync(31_000);
        await answered;
        await Task.Delay(500);

        Assert.AreEqual(0, await StatusMessages.WritesAsync(said), "the refusal standing was said again");
        Assert.AreEqual("half", await page.InputValueAsync("#signin-pass"));
        Assert.AreEqual("signin-pass", await page.EvaluateAsync<string>("() => document.activeElement?.id"));
    }

    // The same refusal a second time is said a second time: written afresh
    // where it is heard, not left standing as it was.
    private static async Task SaidAgainAsync(IPage page, ILocator said, string go, string words)
    {
        await said.EvaluateAsync("line => { line.dataset.heard = \"\"; }");
        await StatusMessages.WatchAsync(page);
        await page.ClickAsync(go);

        var again = said.And(page.Locator(":not([data-heard])"));
        await Expect(again).ToContainTextAsync(words);
        var why = await StatusMessages.UnannouncedAsync(again);
        Assert.IsNull(why, why);
    }

    private const string PlacementRefusal =
        "Destination 'vault' shares a volume with root '/data' — a backup on the drive the files live on dies "
        + "with them. Choose a local destination on a different drive (ADR-0051).";

    private static async Task<IPage> OpenWizardAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();
        return page;
    }

    // A service a set is drafted against: one folder to tick, two places to
    // keep it, a draft judged as given, and a preview of what it captures.
    private static Func<ServiceCommand, ServiceResult> Editing(
        Func<ValidateSetDraftCommand, SetDraftValidationResult> validate) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListDestinationsCommand => new DestinationsResult(
            [new("dest-1", "vault", "local-path", "/backups", null, null), new("dest-2", "spare", "local-path", "/media/spare", null, null)]),
        ListBackupSetsCommand => new BackupSetsResult([]),
        BrowseFoldersCommand { Path: null } => new FolderListingResult(
            null, null, [new FolderDescriptor("data", "/data", false, false)], []),
        BrowseFoldersCommand => new FolderListingResult("/data", null, [], []),
        ValidateSetDraftCommand draft => validate(draft),
        PreviewSetChangesCommand => new SetChangePreviewResult(
            "docs", null, null, 0,
            New: new ChangeBucketDescriptor(3, ["a.txt", "b.txt", "c.txt"]),
            Updated: new ChangeBucketDescriptor(0, []),
            MetadataOnly: new ChangeBucketDescriptor(0, []),
            Moved: new ChangeBucketDescriptor(0, []),
            Deleted: new ChangeBucketDescriptor(0, []),
            NoLongerIncluded: new ChangeBucketDescriptor(0, []),
            Failures: 0, SampleLimit: 20),
        _ => new AcknowledgedResult(),
    };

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
