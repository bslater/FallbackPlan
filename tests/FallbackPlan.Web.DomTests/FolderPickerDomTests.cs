using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twenty-ninth rule of NFR-UX-001's automated audit, from WCAG 2.2's
/// focus order (2.4.3) and name, role, value (4.1.2), for the folder picker
/// a destination's folder and a restore's target are chosen with (ADR-0036
/// Amendment 34). Browse says whether the picker beneath it is open. Opening
/// a folder from the keyboard leaves focus on the first folder in it, or on
/// the way back up where it holds none; going up leaves focus on the folder
/// just come out of; choosing a folder shuts the picker and leaves focus on
/// the field it filled; and a listing the service refuses shuts the picker
/// and leaves focus on Browse. Focus is never left on the page itself, and
/// focus the person has put elsewhere while a listing was on its way is left
/// where they put it. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class FolderPickerDomTests
{
    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static Func<ServiceCommand, ServiceResult> Service(ulong now) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now)]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging", [Wire.Snapshot(now)], []),
            ListDirectoryCommand => new DirectoryResult(
                "", [new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "same")]),
            BrowseFoldersCommand { Path: "/data" } => new FolderListingResult(
                "/data", "",
                [new FolderDescriptor("docs", "/data/docs", false, false), new FolderDescriptor("music", "/data/music", false, false)],
                []),
            BrowseFoldersCommand { Path: "/data/docs" } => new FolderListingResult(
                "/data/docs", "/data", [], [new FileEntryDescriptor("readme.txt", 42, false)]),
            BrowseFoldersCommand { Path: "/data/music" } => new FolderListingResult("/data/music", "/data", [], []),
            BrowseFoldersCommand { Path: "/locked" } => new ServiceError(ServiceErrorReason.Refused, "That folder cannot be listed."),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [
                    new FolderDescriptor("data", "/data", false, false),
                    new FolderDescriptor("locked", "/locked", false, false),
                    new FolderDescriptor(".cache", "/.cache", true, false),
                ],
                []),
            _ => new AcknowledgedResult(),
        };

    /// <summary>The add-a-local-destination dialog, its picker opened from the keyboard.</summary>
    private static async Task<(IPage Page, ILocator Browse, ILocator Picker)> OpenThePickerAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        var add = page.Locator("[data-action=\"dest-add-local\"]");
        await Expect(add).ToBeVisibleAsync();
        await PressAsync(add);
        var browse = page.Locator("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        await Expect(browse).ToBeVisibleAsync();
        await PressAsync(browse);
        var picker = page.Locator("#dest-browser");
        await Expect(picker).ToContainTextAsync(".cache");
        return (page, browse, picker);
    }

    private static async Task PressAsync(ILocator control)
    {
        await control.FocusAsync();
        await control.PressAsync("Enter");
    }

    /// <summary>
    /// Chooses a folder from the keyboard: its choose control shows once its
    /// row holds focus, so Tab reaches it from the folder beside it.
    /// </summary>
    private static async Task ChooseAsync(IPage page, ILocator picker, string path)
    {
        await Folder(picker, path).FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(picker.Locator($"[data-action=\"picker-choose\"][data-path=\"{path}\"]")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
    }

    private static ILocator Folder(ILocator picker, string path) =>
        picker.Locator($".picker-row [data-action=\"picker-to\"][data-path=\"{path}\"]");

    private static ILocator Up(ILocator picker) =>
        picker.Locator(".picker-head [data-action=\"picker-to\"]");

    [TestMethod]
    public async Task Browse_SaysWhetherThePickerBeneathItIsOpen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await PressAsync(page.Locator("[data-action=\"dest-add-local\"]"));
        var browse = page.Locator("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        await Expect(browse).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(browse).ToHaveAttributeAsync("aria-controls", "dest-browser");

        await PressAsync(browse);
        var picker = page.Locator("#dest-browser");
        await Expect(picker).ToContainTextAsync(".cache");
        await Expect(browse).ToHaveAttributeAsync("aria-expanded", "true");

        await ChooseAsync(page, picker, "/data");
        await Expect(picker).ToBeHiddenAsync();
        await Expect(browse).ToHaveAttributeAsync("aria-expanded", "false");
    }

    [TestMethod]
    public async Task OpeningAFolder_FromTheKeyboard_LeavesFocusOnTheFirstFolderInIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var (_, _, picker) = await OpenThePickerAsync(harness, context);

        await PressAsync(Folder(picker, "/data"));

        await Expect(Folder(picker, "/data/docs")).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task OpeningAFolderWithNoFoldersIn_LeavesFocusOnTheWayBackUp()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var (_, _, picker) = await OpenThePickerAsync(harness, context);
        await PressAsync(Folder(picker, "/data"));
        await Expect(Folder(picker, "/data/docs")).ToBeVisibleAsync();

        await PressAsync(Folder(picker, "/data/docs"));

        await Expect(picker).ToContainTextAsync("No folders in here.");
        await Expect(Up(picker)).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task GoingUp_LeavesFocusOnTheFolderJustComeOutOf()
    {
        // The second of two folders, so it is not the first one Up reaches.
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var (_, _, picker) = await OpenThePickerAsync(harness, context);
        await PressAsync(Folder(picker, "/data"));
        await PressAsync(Folder(picker, "/data/music"));
        await Expect(picker).ToContainTextAsync("No folders in here.");

        await PressAsync(Up(picker));

        await Expect(Folder(picker, "/data/music")).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task FocusPutElsewhereWhileAFolderOpens_IsLeftThere()
    {
        await using var harness = await DomHarness.StartAsync();
        var answers = Service(NowMs);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Clients.Client.Respond = command =>
        {
            if (command is BrowseFoldersCommand { Path: "/data" })
            {
                released.Task.Wait(TimeSpan.FromSeconds(30));
            }

            return answers(command);
        };

        try
        {
            await using var context = await BrowserSession.NewContextAsync();
            var (page, _, picker) = await OpenThePickerAsync(harness, context);
            await PressAsync(Folder(picker, "/data"));
            await page.Locator("#dest-name").FocusAsync();
            released.SetResult();

            await Expect(Folder(picker, "/data/docs")).ToBeVisibleAsync();
            await Expect(page.Locator("#dest-name")).ToBeFocusedAsync();
        }
        finally
        {
            released.TrySetResult();
        }
    }

    [TestMethod]
    public async Task FocusPutElsewhereWhileAListingIsRefused_IsLeftThere()
    {
        await using var harness = await DomHarness.StartAsync();
        var answers = Service(NowMs);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Clients.Client.Respond = command =>
        {
            if (command is BrowseFoldersCommand { Path: "/locked" })
            {
                released.Task.Wait(TimeSpan.FromSeconds(30));
            }

            return answers(command);
        };

        try
        {
            await using var context = await BrowserSession.NewContextAsync();
            var (page, browse, picker) = await OpenThePickerAsync(harness, context);
            await PressAsync(Folder(picker, "/locked"));
            await page.Locator("#dest-name").FocusAsync();
            released.SetResult();

            await Expect(picker).ToBeHiddenAsync();
            await Expect(browse).ToHaveAttributeAsync("aria-expanded", "false");
            await Expect(page.Locator("#dest-name")).ToBeFocusedAsync();
        }
        finally
        {
            released.TrySetResult();
        }
    }

    [TestMethod]
    public async Task ChoosingAFolder_ShutsThePicker_AndLeavesFocusOnTheFieldItFilled()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var (page, _, picker) = await OpenThePickerAsync(harness, context);
        await PressAsync(Folder(picker, "/data"));
        await Expect(Folder(picker, "/data/docs")).ToBeVisibleAsync();

        await ChooseAsync(page, picker, "/data/docs");

        await Expect(picker).ToBeHiddenAsync();
        await Expect(page.Locator("#dest-path")).ToHaveValueAsync("/data/docs");
        await Expect(page.Locator("#dest-path")).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task AListingRefused_ShutsThePicker_AndLeavesFocusOnBrowse()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var (_, browse, picker) = await OpenThePickerAsync(harness, context);

        await PressAsync(Folder(picker, "/locked"));

        await Expect(picker).ToBeHiddenAsync();
        await Expect(browse).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(browse).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task TheRestoreWizardsPicker_SaysItIsOpen_AndChoosingLeavesFocusOnTheFolderField()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await page.ClickAsync("[data-action=\"restore\"]");
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        var browse = page.Locator("[data-action=\"picker-browse\"][data-browser=\"rst-browser\"]");
        await Expect(browse).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(browse).ToHaveAttributeAsync("aria-controls", "rst-browser");

        await PressAsync(browse);
        var picker = page.Locator("#rst-browser");
        await Expect(picker).ToContainTextAsync(".cache");
        await Expect(browse).ToHaveAttributeAsync("aria-expanded", "true");
        await ChooseAsync(page, picker, "/data");

        await Expect(picker).ToBeHiddenAsync();
        await Expect(browse).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(page.Locator("#rst-output")).ToHaveValueAsync("/data");
        await Expect(page.Locator("#rst-output")).ToBeFocusedAsync();
    }
}
