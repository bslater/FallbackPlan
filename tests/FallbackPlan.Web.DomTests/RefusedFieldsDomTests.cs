using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The seventeenth rule of NFR-UX-001's automated audit, WCAG 2.2's error
/// identification (3.3.1) with name, role, value (4.1.2) for the state of
/// being refused: a field the console refuses says so, and says why, where a
/// screen reader landing on it hears both (ADR-0036 Amendment 21). Each
/// field the console writes a refusal or its rules beside is described by
/// them, and is marked refused while a refusal or a mismatch stands: the
/// passphrase at the gate, retention's and a deletion's passphrase, the name
/// and password at sign-in and at the first account's creation, and set-up's
/// passphrase, its confirmation, and the first account's password and its
/// confirmation. Tried again and answered otherwise, a field is no longer
/// marked. The check is shown to find a field marked refused that says
/// nothing of why, and one described by an element the page does not have,
/// and to pass over a field that says why, one hidden and one behind a modal.
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class RefusedFieldsDomTests
{
    internal const string PassphraseText = "the console refusal passphrase";

    [TestMethod]
    public async Task TheCheck_FindsAFieldRefusedButNotSaidWhy_OrDescribedByNothing_AndOnlyThat()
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
        await Expect(page.Locator("[data-action=\"browse\"]").First).ToBeVisibleAsync();
        var before = await FieldStates.UnsaidAsync(page);
        Assert.IsEmpty(before, string.Join(Environment.NewLine, before));

        await page.EvaluateAsync(
            """
            () => document.body.insertAdjacentHTML("beforeend", `
              <div id="probes">
                <label>probe unsaid <input type="text" id="probe-unsaid" aria-invalid="true"></label>
                <label>probe empty <input type="text" id="probe-empty" aria-invalid="true" aria-describedby="probe-empty-said"></label>
                <div id="probe-empty-said"></div>
                <label>probe nowhere <input type="text" id="probe-nowhere" aria-describedby="probe-missing"></label>
                <label>probe said <input type="text" id="probe-said" aria-invalid="true" aria-describedby="probe-said-why"></label>
                <div id="probe-said-why">That is not a number.</div>
                <label>probe fine <input type="text" id="probe-fine" aria-invalid="false"></label>
                <label hidden>probe hidden <input type="text" id="probe-hidden" aria-invalid="true" aria-describedby="probe-gone"></label>
              </div>`)
            """);

        var found = (await FieldStates.UnsaidAsync(page)).Where(line => line.Contains("probe", StringComparison.Ordinal)).ToList();
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(found.Where(line => line == "refused but not said why | <input type=\"text\" id=\"probe-unsaid\">"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "refused but not said why | <input type=\"text\" id=\"probe-empty\">"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "described by nothing | <input id=\"probe-nowhere\"> names \"probe-missing\""), all);
        Assert.HasCount(3, found, all);

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync("() => document.getElementById('probes').remove()");
        await page.EvaluateAsync(
            """
            () => {
              document.body.insertAdjacentHTML("beforeend",
                `<label>probe behind <input type="text" id="probe-behind" aria-invalid="true" aria-describedby="probe-gone"></label>`);
              const modal = document.createElement("dialog");
              modal.innerHTML = `<label>a field <input type="text"></label>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await FieldStates.UnsaidAsync(page);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    [TestMethod]
    public async Task AtTheGate_APassphraseRefused_IsMarkedSo_AndSaysWhy()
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
        async Task UnlockAsync()
        {
            await field.FillAsync("not the passphrase");
            await page.ClickAsync("[data-action=\"gate-unlock\"]");
        }

        await RefusedAsync(page, field, "does not open", UnlockAsync);
        harness.Clients.Unreachable = true;
        await NoLongerRefusedAsync(field, page.Locator("#gate-said"), "does not open", UnlockAsync);
    }

    [TestMethod]
    public async Task ApplyingRetention_APassphraseRefused_IsMarkedSo_AndSaysWhy()
    {
        var recipientScalar = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        using var authority = Derive(PassphraseText, salt);
        await using var harness = await DomHarness.StartAsync();
        var busy = false;
        harness.Clients.Client.Respond = Sealed(recipientScalar, salt, authority, command => command switch
        {
            RetentionCommand when busy => new ServiceError(ServiceErrorReason.Refused, "Another pass holds the repository."),
            RetentionCommand => new RetentionResult(["docs: 1 snapshot tombstoned (fake)"]),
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

        await RefusedAsync(page, field, "does not open", () => ApplyAsync("not the passphrase of anything here"));
        busy = true;
        await NoLongerRefusedAsync(field, page.Locator("#retention-said"), "does not open", () => ApplyAsync(PassphraseText));
    }

    [TestMethod]
    public async Task DeletingASnapshot_APassphraseRefused_IsMarkedSo_AndSaysWhy()
    {
        var recipientScalar = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        using var authority = Derive(PassphraseText, salt);
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var harness = await DomHarness.StartAsync();
        var busy = false;
        harness.Clients.Client.Respond = Sealed(recipientScalar, salt, authority, command => command switch
        {
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now, "snap-2")]),
            DeleteSnapshotsCommand when busy => new ServiceError(ServiceErrorReason.Refused, "Another pass holds the repository."),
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

        await RefusedAsync(page, field, "does not open", () => DeleteAsync("not the passphrase of anything here"));
        busy = true;
        await NoLongerRefusedAsync(field, page.Locator("#delete-said"), "does not open", () => DeleteAsync(PassphraseText));
    }

    [TestMethod]
    public async Task SigningIn_APasswordRefused_IsMarkedSo_AndSaysWhy()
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

        var field = page.Locator("#signin-pass");
        var name = page.Locator("#signin-user");
        async Task SignInAsync()
        {
            await name.FillAsync("owner");
            await field.FillAsync("not the password");
            await page.ClickAsync("#signin-go");
        }

        await RefusedAsync(page, field, "open no account", SignInAsync);
        await Expect(name).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(name).ToHaveAccessibleDescriptionAsync(new Regex("open no account"));
        harness.Clients.Unreachable = true;
        await NoLongerRefusedAsync(field, page.Locator("#signin-said"), "open no account", SignInAsync);
        await Expect(name).Not.ToHaveAttributeAsync("aria-invalid", "true");
    }

    [TestMethod]
    public async Task CreatingTheFirstAccount_ANameAndPasswordRefused_AreMarkedSo_AndSayWhy()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("users_required"),
            CreateUserCommand => new ServiceError(ServiceErrorReason.Refused, "That password needs two digits."),
            _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin h1")).ToHaveTextAsync("Create the first account");

        var field = page.Locator("#signin-pass");
        await RefusedAsync(page, field, "two digits", async () =>
        {
            await page.FillAsync("#signin-user", "owner");
            await field.FillAsync("a password");
            await page.ClickAsync("#signin-go");
        });
        await Expect(page.Locator("#signin-user")).ToHaveAttributeAsync("aria-invalid", "true");
    }

    [TestMethod]
    public async Task SettingUp_ThePassphraseSaysWhatItLacks_AndAConfirmationThatDiffers_IsMarkedSo()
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

        var passphrase = page.Locator("#setup-pass");
        await passphrase.FillAsync("short");
        var finding = page.Locator("#setup-found li").First;
        await Expect(finding).ToBeVisibleAsync();
        await Expect(passphrase).ToHaveAccessibleDescriptionAsync(new Regex(Regex.Escape(await finding.InnerTextAsync())));

        var confirmation = page.Locator("#setup-confirm");
        await Expect(confirmation).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await confirmation.FillAsync("s");
        await Expect(confirmation).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(confirmation).ToHaveAccessibleDescriptionAsync("These do not match. Type the same passphrase in both fields.");
        var unsaid = await FieldStates.UnsaidAsync(page);
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));

        await confirmation.FillAsync("short");
        await Expect(confirmation).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(confirmation).ToHaveAccessibleDescriptionAsync("");
    }

    [TestMethod]
    public async Task SettingUp_TheAccountsPasswordSaysItsRules_AndAConfirmationThatDiffers_IsMarkedSo()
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

        var password = page.Locator("#setup-user-pass");
        await password.FillAsync("short");
        var rule = page.Locator("#setup-account-rules li").First;
        await Expect(rule).ToBeVisibleAsync();
        await Expect(password).ToHaveAccessibleDescriptionAsync(new Regex(Regex.Escape(await rule.InnerTextAsync())));

        var confirmation = page.Locator("#setup-user-confirm");
        await Expect(confirmation).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await confirmation.FillAsync("s");
        await Expect(confirmation).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(confirmation).ToHaveAccessibleDescriptionAsync(new Regex("The two passwords do not match\\."));
        var unsaid = await FieldStates.UnsaidAsync(page);
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));

        await confirmation.FillAsync("short");
        await Expect(confirmation).Not.ToHaveAttributeAsync("aria-invalid", "true");
    }

    /// <summary>
    /// The field says nothing is wrong before it is refused; once refused it
    /// is marked so and says why, and the page says nothing unsaid.
    /// </summary>
    private static async Task RefusedAsync(IPage page, ILocator field, string why, Func<Task> refuse)
    {
        await Expect(field).ToBeVisibleAsync();
        await Expect(field).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await refuse();
        await Expect(field).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(field).ToHaveAccessibleDescriptionAsync(new Regex(Regex.Escape(why)));
        var unsaid = await FieldStates.UnsaidAsync(page);
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
    }

    /// <summary>
    /// Tried again and answered with something other than a refusal of what
    /// was typed, a service that cannot be reached or one busy elsewhere, the
    /// field is no longer marked refused, though its slot says what happened.
    /// </summary>
    private static async Task NoLongerRefusedAsync(ILocator field, ILocator said, string why, Func<Task> again)
    {
        await again();
        await Expect(said).ToHaveTextAsync(new Regex($"^(?!.*{Regex.Escape(why)}).*\\S", RegexOptions.Singleline));
        await Expect(field).Not.ToHaveAttributeAsync("aria-invalid", "true");
    }

    internal static RepositoryReadAuthority Derive(string passphraseText, byte[] salt)
    {
        using var passphrase = Passphrase.Create(passphraseText);
        return WriteOnlyDerivation.Derive(
            passphrase, RepositoryCreationSettings.Default.KdfParameters, salt, KdfValidationMode.OpenRepository);
    }

    // A service that can seal a grant for this passphrase, answering the rest
    // as given and acknowledging what is left.
    internal static Func<ServiceCommand, ServiceResult> Sealed(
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
