using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static FallbackPlan.Web.DomTests.RefusedFieldsDomTests;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-fourth rule of NFR-UX-001's automated audit, WCAG 2.2's error
/// suggestion (3.3.3): where the console refuses what was typed in a field
/// and knows what would be taken, it says so in the words that describe the
/// field (ADR-0036 Amendment 52). A passphrase refused at the gate, at
/// retention and at a deletion says which passphrase it takes; a
/// confirmation that differs, in set-up, says to type the same in both; a
/// first account's password that is the installation passphrase says to
/// choose another; and each thing set-up finds against a passphrase says
/// what to change. A refusal that is not of what was typed asks for nothing
/// again. A refused sign-in is not held here: it says neither which of the
/// name and password was wrong nor what to type, since either would tell a
/// stranger which account names exist, and the criterion excepts what would
/// weaken security.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ErrorSuggestionDomTests
{
    private const string Installation = "Vault-Door-19-Kestrel-Harbour";

    [TestMethod]
    public async Task AtTheGate_APassphraseRefused_SaysWhichPassphraseItTakes()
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

        var field = page.Locator("#gate-passphrase");
        await field.FillAsync("not the passphrase");
        await page.ClickAsync("[data-action=\"gate-unlock\"]");

        await SuggestsAsync(field, "does not open this backup", "Enter the passphrase this backup was set up with");
    }

    [TestMethod]
    public async Task ApplyingRetention_APassphraseRefused_SaysWhichPassphraseItTakes()
    {
        var recipientScalar = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        using var authority = Derive(PassphraseText, salt);
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Sealed(recipientScalar, salt, authority, command => command switch
        {
            RetentionCommand => new ServiceError(ServiceErrorReason.Refused, "Another pass holds the repository."),
            _ => null,
        });
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await page.ClickAsync("[data-action=\"retention-apply\"]");

        var field = page.Locator("#retention-passphrase");
        async Task ApplyAsync(string passphrase)
        {
            await field.FillAsync(passphrase);
            await page.FillAsync("#confirm-word", "apply");
            await page.ClickAsync("#retention-apply-go");
        }

        await ApplyAsync("not the passphrase of anything here");
        await SuggestsAsync(field, "does not open", "Enter the passphrase the backup sets here were set up with");
        await ApplyAsync(PassphraseText);
        await SuggestsNothingAsync(field, page.Locator("#retention-said"), "Another pass holds the repository");
    }

    [TestMethod]
    public async Task DeletingASnapshot_APassphraseRefused_SaysWhichPassphraseItTakes()
    {
        var recipientScalar = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        using var authority = Derive(PassphraseText, salt);
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Sealed(recipientScalar, salt, authority, command => command switch
        {
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now, "snap-2")]),
            DeleteSnapshotsCommand { Apply: true } => new ServiceError(ServiceErrorReason.Refused, "Another pass holds the repository."),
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

        var field = page.Locator("#delete-passphrase");
        async Task DeleteAsync(string passphrase)
        {
            await field.FillAsync(passphrase);
            await page.FillAsync("#confirm-word", "delete");
            await page.ClickAsync("#delete-snapshot-go");
        }

        await DeleteAsync("not the passphrase of anything here");
        await SuggestsAsync(field, "does not open", "Enter the passphrase the set docs was set up with");
        await DeleteAsync(PassphraseText);
        await SuggestsNothingAsync(field, page.Locator("#delete-said"), "Another pass holds the repository");
    }

    [TestMethod]
    public async Task SettingUp_AConfirmationThatDiffers_SaysToTypeTheSamePassphraseInBoth()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("setup_required"),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await BeginSetUpAsync(harness, context);

        await page.FillAsync("#setup-pass", Installation);
        var confirmation = page.Locator("#setup-confirm");
        await confirmation.FillAsync("V");

        await SuggestsAsync(confirmation, "These do not match", "Type the same passphrase in both fields");
    }

    [TestMethod]
    public async Task SettingUp_AnAccountsConfirmationThatDiffers_SaysToTypeTheSamePasswordInBoth()
    {
        await using var harness = await DomHarness.StartAsync();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await FirstAccountStepAsync(harness, context);

        await page.FillAsync("#setup-user-pass", "Harbour-Lamp-42-Quiet!");
        var confirmation = page.Locator("#setup-user-confirm");
        await confirmation.FillAsync("H");

        await SuggestsAsync(confirmation, "The two passwords do not match", "Type the same password in both fields");
    }

    [TestMethod]
    public async Task SettingUp_AnAccountsPasswordThatIsTheInstallationPassphrase_SaysToChooseAnother()
    {
        await using var harness = await DomHarness.StartAsync();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await FirstAccountStepAsync(harness, context);

        var password = page.Locator("#setup-user-pass");
        await password.FillAsync(Installation);

        await SuggestsAsync(password, "must not be the installation passphrase", "Choose another password");
    }

    [TestMethod]
    public async Task SettingUp_EachThingFoundAgainstAPassphrase_SaysWhatToChange()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("setup_required"),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await BeginSetUpAsync(harness, context);
        var passphrase = page.Locator("#setup-pass");

        (string Typed, string Found, string Suggested)[] cases =
        [
            ("Short-1!", "Too short", "use at least 16 characters"),
            ("aaaaaaaaaaaaaaaaaaaa", "one character repeated", "Use several different words instead"),
            ("Ab1!Ab1!Ab1!Ab1!", "repeats a short run", "Use words that do not repeat"),
            ("Aa1!aA!1a1A!!Aa1", "very few different characters", "Use more different letters, digits or punctuation"),
            ("abcdefghijklmnopq", "Only one kind of character", "make it longer, or mix in capitals"),
            ("abcdefghijklmnopq", "uppercase letter", "Add at least one uppercase letter"),
            ("abcdefghijklmnopq", "two digits", "Add at least two digits"),
            ("abcdefghijklmnopq", "special character", "Add at least one special character"),
        ];
        foreach (var (typed, found, suggested) in cases)
        {
            await passphrase.FillAsync(typed);
            var finding = page.Locator("#setup-found li", new() { HasText = found });
            await Expect(finding).ToHaveCountAsync(1);
            await Expect(finding).ToHaveTextAsync(new Regex(Regex.Escape(suggested)));
            await Expect(passphrase).ToHaveAccessibleDescriptionAsync(new Regex(Regex.Escape(suggested)));
        }
    }

    /// <summary>
    /// The field is described by what refused it, followed by what to enter
    /// instead, so a screen reader landing on the field hears both.
    /// </summary>
    private static async Task SuggestsAsync(ILocator field, string refused, string suggested)
    {
        await Expect(field).ToHaveAccessibleDescriptionAsync(
            new Regex($"{Regex.Escape(refused)}.*{Regex.Escape(suggested)}", RegexOptions.Singleline));
    }

    /// <summary>
    /// A refusal that is not of what was typed, such as a service busy with
    /// another pass, says what happened and does not ask for the field again.
    /// </summary>
    private static async Task SuggestsNothingAsync(ILocator field, ILocator said, string happened)
    {
        await Expect(said).ToContainTextAsync(happened);
        await Expect(said).Not.ToContainTextAsync("Enter the passphrase");
        await Expect(field).Not.ToHaveAttributeAsync("aria-invalid", "true");
    }

    private static async Task<IPage> BeginSetUpAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await page.CheckAsync("#setup-ack");
        await page.ClickAsync("[data-action=\"setup-begin\"]");
        return page;
    }

    // Set-up taken to its first account, with the installation passphrase
    // set: the account step can then tell a password that is that passphrase.
    private static async Task<IPage> FirstAccountStepAsync(DomHarness harness, IBrowserContext context)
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
        var page = await BeginSetUpAsync(harness, context);
        await page.FillAsync("#setup-pass", Installation);
        await page.FillAsync("#setup-confirm", Installation);
        var finish = page.Locator("[data-action=\"setup-finish\"]");
        await Expect(finish).ToBeEnabledAsync();
        await finish.ClickAsync();
        await Expect(page.GetByText("Create the first account")).ToBeVisibleAsync();
        return page;
    }
}
