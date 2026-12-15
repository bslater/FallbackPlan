using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twentieth rule of NFR-UX-001's automated audit, WCAG 2.2's identify
/// input purpose (1.3.5) and accessible authentication (3.3.8): a field that
/// asks for an account name, a password or a passphrase says which, in the
/// words a browser and a password manager read, and no field refuses what is
/// pasted into it (ADR-0036 Amendment 24). The passphrase a backup was set up
/// with is asked for as one already held wherever it is asked for again: at
/// the gate to a snapshot's file names, to unlock a restore, to apply
/// retention, to delete a snapshot and to adopt an archive. The account name
/// at sign-in and at the first account's creation says it is one; sign-in's
/// password is one held, the first account's is one being chosen, and so are
/// set-up's passphrase, the first account's password and a write-only set's
/// passphrase, with their confirmations. The check is shown to find a
/// password field that says neither, a token no browser reads and a field
/// that cancels a paste, and to pass over the rest and what is hidden.
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class InputPurposeDomTests
{
    private const string Held = "current-password";
    private const string Chosen = "new-password";

    private static DestinationDescriptor Vault => new("dest-1", "vault", "local-path", "/backups", null, null);

    [TestMethod]
    public async Task TheCheck_FindsAPasswordSayingNeither_ATokenNoBrowserReads_AndARefusedPaste_AndOnlyThose()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready(DateTimeOffset.UtcNow);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await Expect(page.Locator("[data-action=\"browse\"]").First).ToBeVisibleAsync();
        await NothingUnsaidAsync(page);

        await page.EvaluateAsync(
            """
            () => {
              document.body.insertAdjacentHTML("beforeend", `
                <div id="probes">
                  <label>probe off <input type="password" id="probe-off" autocomplete="off"></label>
                  <label>probe none <input type="password" id="probe-none"></label>
                  <label>probe held <input type="password" id="probe-held" autocomplete="current-password"></label>
                  <label>probe chosen <input type="password" id="probe-chosen" autocomplete="section-a new-password"></label>
                  <label>probe passkey <input type="password" id="probe-passkey" autocomplete="current-password webauthn"></label>
                  <label>probe shipping <input type="text" id="probe-shipping" autocomplete="section-b shipping street-address"></label>
                  <label>probe name <input type="text" id="probe-name" autocomplete="username"></label>
                  <label>probe word <input type="text" id="probe-word" autocomplete="off"></label>
                  <label>probe mail <input type="email" id="probe-mail" autocomplete="work email"></label>
                  <label>probe misspelt <input type="text" id="probe-misspelt" autocomplete="current_password"></label>
                  <label>probe work name <input type="text" id="probe-work-name" autocomplete="work username"></label>
                  <label>probe pasteless <textarea id="probe-pasteless"></textarea></label>
                  <label hidden>probe hidden <input type="password" id="probe-hidden" autocomplete="off"></label>
                  <input type="hidden" id="probe-carried" autocomplete="off">
                </div>`);
              document.getElementById("probe-pasteless").addEventListener("paste", event => event.preventDefault());
            }
            """);

        var found = (await InputPurpose.UnsaidAsync(page)).Where(line => line.Contains("probe", StringComparison.Ordinal)).ToList();
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(found.Where(line => line == "a password that says \"off\" | <input type=\"password\" id=\"probe-off\">"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "a password that says nothing | <input type=\"password\" id=\"probe-none\">"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "said \"current_password\", which no browser reads | <input type=\"text\" id=\"probe-misspelt\">"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "said \"work username\", which no browser reads | <input type=\"text\" id=\"probe-work-name\">"), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "refuses a paste | <textarea id=\"probe-pasteless\">"), all);
        Assert.HasCount(5, found, all);
    }

    [TestMethod]
    public async Task AtTheGate_ThePassphraseIsAskedForAsOneAlreadyHeld()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready(DateTimeOffset.UtcNow);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await page.ClickAsync("[data-action=\"browse\"]");

        await Expect(page.Locator("#gate-passphrase")).ToHaveAttributeAsync("autocomplete", Held);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task UnlockingARestore_ThePassphraseIsAskedForAsOneAlreadyHeld()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready(DateTimeOffset.UtcNow);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await page.Locator("#view-snapshots [data-action=\"restore\"]").First.ClickAsync();

        await Expect(page.Locator("#rst-passphrase")).ToHaveAttributeAsync("autocomplete", Held);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task ApplyingRetention_ThePassphraseIsAskedForAsOneAlreadyHeld()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready(DateTimeOffset.UtcNow);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await page.ClickAsync("[data-action=\"retention-apply\"]");

        await Expect(page.Locator("#retention-passphrase")).ToHaveAttributeAsync("autocomplete", Held);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task DeletingASnapshot_ThePassphraseIsAskedForAsOneAlreadyHeld()
    {
        await using var harness = await DomHarness.StartAsync();
        var ready = Ready(DateTimeOffset.UtcNow);
        harness.Clients.Client.Respond = command => command switch
        {
            DeleteSnapshotsCommand preview => new DeleteSnapshotsResult(
                preview.SetId, Applied: false,
                [.. preview.SnapshotIds.Select(id => new SnapshotDeletionOutcome(id, "would-delete", ["vault"]))],
                ["docs: snap-1 would be deleted (fake)"]),
            _ => ready(command),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await page.Locator("#view-snapshots [data-action=\"delete-snapshot\"]").First.ClickAsync();
        await Expect(page.Locator("#dialog")).ToContainTextAsync("would be deleted");

        await Expect(page.Locator("#delete-passphrase")).ToHaveAttributeAsync("autocomplete", Held);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task SigningIn_TheNameSaysItIsOne_AndThePasswordIsOneAlreadyHeld()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.100" },
            _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin h2")).ToHaveTextAsync("Sign in");

        await Expect(page.Locator("#signin-user")).ToHaveAttributeAsync("autocomplete", "username");
        await Expect(page.Locator("#signin-pass")).ToHaveAttributeAsync("autocomplete", Held);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task CreatingTheFirstAccount_TheNameSaysItIsOne_AndThePasswordIsOneBeingChosen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("users_required"),
            _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin h2")).ToHaveTextAsync("Create the first account");

        await Expect(page.Locator("#signin-user")).ToHaveAttributeAsync("autocomplete", "username");
        await Expect(page.Locator("#signin-pass")).ToHaveAttributeAsync("autocomplete", Chosen);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task SettingUp_ThePassphraseAndTheFirstAccountsPasswordAreBeingChosen_AndTheNameSaysItIsOne()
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

        await Expect(page.Locator("#setup-pass")).ToHaveAttributeAsync("autocomplete", Chosen);
        await Expect(page.Locator("#setup-confirm")).ToHaveAttributeAsync("autocomplete", Chosen);
        await NothingUnsaidAsync(page);

        await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
        await page.FillAsync("#setup-confirm", "Vault-Door-19-Kestrel-Harbour");
        var finish = page.Locator("[data-action=\"setup-finish\"]");
        await Expect(finish).ToBeEnabledAsync();
        await finish.ClickAsync();
        await Expect(page.GetByText("Create the first account")).ToBeVisibleAsync();

        await Expect(page.Locator("#setup-user")).ToHaveAttributeAsync("autocomplete", "username");
        await Expect(page.Locator("#setup-user-pass")).ToHaveAttributeAsync("autocomplete", Chosen);
        await Expect(page.Locator("#setup-user-confirm")).ToHaveAttributeAsync("autocomplete", Chosen);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task MakingASetWriteOnly_ThePassphraseIsOneBeingChosen()
    {
        var archives = Path.Combine(Path.GetTempPath(), "fbp-none", Guid.NewGuid().ToString("n")[..12]);
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner", archivesRoot: archives),
            ListDestinationsCommand => new DestinationsResult([Vault]),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await page.ClickAsync("[data-action=\"cfg-write-only\"]");

        await Expect(page.Locator("#wo-passphrase")).ToHaveAttributeAsync("autocomplete", Chosen);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task AdoptingAnArchive_ThePassphraseIsAskedForAsOneAlreadyHeld()
    {
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            ListDestinationsCommand => new DestinationsResult([Vault]),
            ListBackupSetsCommand => new BackupSetsResult([]),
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
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await page.ClickAsync("[data-action=\"dest-discover\"]");
        await page.ClickAsync("[data-action=\"dest-adopt\"]");

        await Expect(page.Locator("#adopt-passphrase")).ToHaveAttributeAsync("autocomplete", Held);
        await NothingUnsaidAsync(page);
    }

    [TestMethod]
    public async Task AddingAnObjectStore_ItsSecretKeyTakesWhatIsPasted()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListDestinationsCommand => new DestinationsResult([]),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await page.ClickAsync("[data-action=\"dest-add-s3\"]");

        await Expect(page.Locator("#dest-secret")).ToBeVisibleAsync();
        await NothingUnsaidAsync(page);
    }

    // A service with one set and one snapshot of it, acknowledging the rest.
    private static Func<ServiceCommand, ServiceResult> Ready(DateTimeOffset now)
    {
        var at = (ulong)now.ToUnixTimeMilliseconds();
        return command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(at)]),
            ListDestinationsCommand => new DestinationsResult([Vault]),
            _ => new AcknowledgedResult(),
        };
    }

    private static async Task NothingUnsaidAsync(IPage page)
    {
        var unsaid = await InputPurpose.UnsaidAsync(page);
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
    }
}
