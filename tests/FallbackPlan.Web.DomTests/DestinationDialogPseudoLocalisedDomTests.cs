using System.Globalization;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// A destination's dialog read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 13): a browser asking for <c>qps-ploc</c> opens the
/// dialog to declare each kind of destination and to change one of each
/// kind, an object store's with its credential held or not and a signature
/// honoured until a day, past it or with no day; browses for a folder, into
/// one with none in it and one that will not list; and meets each thing the
/// dialog checks before it saves, a save refused, a save the service answers
/// with lines and one it does not, each way a credential is or is not
/// stored, and a destination's removal, refused and done. No word is cut
/// short and none is English the page wrote. What the service and the
/// console process say is their own; a destination's, a peer's and a
/// folder's name, a path, an address, a fingerprint, a day, a rate and the
/// configuration's spellings are as they came. The dialog, its removal, its
/// reports and each toast it raises are marked with the words' language and
/// nothing inside them marks itself, while the page is declared English
/// (ADR-0036 Amendment 57); a toast that is wholly the console process's
/// words is not. The folder picker takes the mark of the dialog it is drawn
/// in, the restore wizard's among them. A browser naming
/// no language reads the same parts in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class DestinationDialogPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each choice in a list apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const choice of shown.querySelectorAll("option")) choice.textContent = ` ${choice.textContent} `;
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    private const string Refusal = "the name is taken by another destination";

    private const string RemoveRefusal = "a set still names it";

    private const string Resolved = "path resolved to /srv/backups";

    private const string Removed = "Destination 'vault' removed; its copies stay where they are.";

    private const string NoListing = "permission denied";

    private const string Stored = "access key sealed and held for 'cloud'";

    private const string NotTaken = "the service would not take the key";

    private const string Fingerprint = "ab12cd34ef56ab12cd34ef56ab12cd34";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, RemoveRefusal, Resolved, Removed, NoListing, Stored, NotTaken, Fingerprint[..12],
        "vault", "cloud", "blob-sas", "blob-old", "blob-plain", "blob-key", "far", "anna", "stores-for-us",
        "data", "docs", "attic", "locked", "/data", "/data/docs", "https://…", "https://objects.example.net", "us-east-1",
        "2 MiB/s", "2099-01-31", "2020-01-31", "path", "virtual-host", "same-volume", "same-machine", "same-site", "independent",
    ];

    /// <summary>How the fake service answers, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool UpsertRefused { get; set; }

        public bool UpsertSays { get; set; }

        public bool RemoveRefused { get; set; }

        /// <summary>How the console process answers a credential: stored, refused, refused without a word, or not at all.</summary>
        public string Credential { get; set; } = "stored";
    }

    private static DestinationDescriptor[] Destinations() =>
    [
        new("d-vault", "vault", "local-path", "/backups", null, null, FailureDomain: "same-machine", Priority: 2,
            TransferLimit: "2 MiB/s", DrillIntervalDays: 7),
        new("d-cloud", "cloud", "s3", null, null, "https://s3.example.org", Bucket: "fbp-bucket", Region: "eu-west-1",
            Prefix: "hub/", Addressing: "virtual-host", AccessKeyStored: true),
        new("d-sas", "blob-sas", "azure-blob", null, null, null, Account: "acct", Container: "cont", AccessKeyStored: true,
            AuthorisedBy: "sas", SignatureExpires: "2099-01-31T00:00:00Z"),
        new("d-old", "blob-old", "azure-blob", null, null, null, Account: "acct", Container: "cont", AccessKeyStored: true,
            AuthorisedBy: "sas", SignatureExpires: "2020-01-31T00:00:00Z"),
        new("d-plain", "blob-plain", "azure-blob", null, null, null, Account: "acct", Container: "cont", AccessKeyStored: true,
            AuthorisedBy: "sas"),
        new("d-key", "blob-key", "azure-blob", null, null, null, Account: "acct", Container: "cont", AccessKeyStored: true,
            AuthorisedBy: "shared-key"),
        new("d-far", "far", "peer", null, Fingerprint, "far.example:7443"),
    ];

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand => new DestinationsResult(Destinations()),
        ListPairingsCommand => new PairingsResult([new PairingDescriptor(Fingerprint, "anna", "stores-for-us", now)]),
        BrowseFoldersCommand { Path: null } => new FolderListingResult(null, null,
            [new FolderDescriptor("data", "/data", false, false), new FolderDescriptor("locked", "/locked", false, false)], []),
        BrowseFoldersCommand { Path: "/data" } => new FolderListingResult("/data", "",
            [new FolderDescriptor("docs", "/data/docs", false, false), new FolderDescriptor("attic", "/data/attic", false, true)], []),
        BrowseFoldersCommand { Path: "/data/docs" } => new FolderListingResult("/data/docs", "/data", [], []),
        BrowseFoldersCommand { Path: "/locked" } => new ServiceError(ServiceErrorReason.Refused, NoListing),
        UpsertDestinationCommand when service.UpsertRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
        UpsertDestinationCommand when service.UpsertSays => new ConfigurationChangeResult([Resolved]),
        DeleteDestinationCommand when service.RemoveRefused => new ServiceError(ServiceErrorReason.Refused, RemoveRefusal),
        DeleteDestinationCommand => new ConfigurationChangeResult([Removed]),
        ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now)]),
        OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Wire.Snapshot(now)], []),
        ListDirectoryCommand => new DirectoryResult("", [new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "same")]),
        _ => new AcknowledgedResult(),
    };

    /// <summary>The console process's answer to a credential, as the service has been set to give it.</summary>
    private static async Task CredentialAsync(IRoute route, Service service)
    {
        if (service.Credential == "dropped")
        {
            await route.AbortAsync();
            return;
        }
        var stored = service.Credential == "stored";
        var body = stored ? new Dictionary<string, object> { ["outcome"] = "stored", ["lines"] = new[] { Stored } }
            : service.Credential == "refused" ? new Dictionary<string, object> { ["outcome"] = "refused", ["detail"] = NotTaken }
            : new Dictionary<string, object> { ["outcome"] = "refused" };
        await route.FulfillAsync(new RouteFulfillOptions
        {
            Status = stored ? 200 : 400, ContentType = "application/json", Body = JsonSerializer.Serialize(body),
        });
    }

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness, Service service)
    {
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/destination-credentials", route => CredentialAsync(route, service));
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("#view-config [data-action=\"cfg-edit-dest\"]")).ToHaveCountAsync(7);
        await Expect(page.Locator("[data-action=\"dest-add-peer\"]")).ToBeEnabledAsync();
        return page;
    }

    private static async Task AddAsync(IPage page, string kind)
    {
        await page.ClickAsync($"[data-action=\"dest-add-{kind}\"]");
        await Expect(page.Locator("#dest-editor")).ToBeVisibleAsync();
    }

    private static async Task EditAsync(IPage page, string id)
    {
        await page.ClickAsync($"[data-action=\"cfg-edit-dest\"][data-id=\"{id}\"]");
        await Expect(page.Locator("#dest-editor")).ToBeVisibleAsync();
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Each toast on show, its words and its Dismiss, each let go once read; a toast not said from the words marks only its Dismiss.</summary>
    private static async Task<List<string>> ToastsAsync(IPage page, bool pseudo, params bool[] fromTheWords)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(fromTheWords.Length);
        var said = new List<string>();
        for (var at = 0; at < fromTheWords.Length; at++)
        {
            var toast = shown.Nth(at);
            if (pseudo && fromTheWords[at])
            {
                Assert.AreEqual("qps-ploc", await toast.GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
                await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
            }
            else if (pseudo)
            {
                Assert.IsNull(await toast.GetAttributeAsync("lang"), "a toast wholly the console process's words is not said from the words");
                Assert.AreEqual("qps-ploc", await toast.Locator(".toast-dismiss").GetAttributeAsync("lang"),
                    ignoreCase: true, CultureInfo.InvariantCulture);
            }
            else
            {
                Assert.IsNull(await toast.GetAttributeAsync("lang"));
                await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
            }
            said.Add(await toast.TextContentAsync() ?? "");
        }
        while (await shown.CountAsync() > 0) await shown.First.Locator(".toast-dismiss").ClickAsync();
        return said;
    }

    private static async Task SaveAsync(IPage page) => await page.ClickAsync("#dest-editor [data-action=\"dest-save\"]");

    /// <summary>Browse from this machine's top: the folder field emptied, so the picker opens where nothing is chosen yet.</summary>
    private static async Task BrowseAsync(IPage page)
    {
        await page.FillAsync("#dest-path", "");
        await page.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
    }

    /// <summary>What the dialog tells a person in passing, in the order it is told, and the words of each.</summary>
    private static async Task<List<string>> TellAsync(IPage page, Service service, bool pseudo)
    {
        var said = new List<string>();
        await EditAsync(page, "d-vault");
        await BrowseAsync(page);
        await Expect(page.Locator("#dest-browser .picker-row")).ToHaveCountAsync(2);
        await page.ClickAsync("#dest-browser [data-action=\"picker-to\"][data-path=\"/locked\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await Expect(page.Locator("#dest-browser")).ToBeHiddenAsync();

        await page.FillAsync("#dest-name", "");
        await SaveAsync(page);
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await page.FillAsync("#dest-name", "vault");
        foreach (var field in new[] { "#dest-drill", "#dest-proof-share", "#dest-rotation-sample", "#dest-offline-days", "#dest-priority" })
        {
            var before = await page.InputValueAsync(field);
            await page.FillAsync(field, "x");
            await SaveAsync(page);
            said.AddRange(await ToastsAsync(page, pseudo, true));
            await page.FillAsync(field, before);
        }
        service.UpsertRefused = true;
        await SaveAsync(page);
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.UpsertRefused = false;
        await SaveAsync(page);
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);

        await EditAsync(page, "d-cloud");
        await page.FillAsync("#dest-secret", "s3cr3t");
        await SaveAsync(page);
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await CloseAsync(page);
        foreach (var (answer, fromTheWords) in new[] { ("refused", false), ("bare", true), ("dropped", true) })
        {
            service.Credential = answer;
            await EditAsync(page, "d-cloud");
            await page.FillAsync("#dest-key-id", "key-1");
            await page.FillAsync("#dest-secret", "s3cr3t");
            await SaveAsync(page);
            said.AddRange(await ToastsAsync(page, pseudo, true, fromTheWords));
        }
        foreach (var kind in new[] { "shared-key", "sas" })
        {
            foreach (var answer in new[] { "bare", "dropped" })
            {
                service.Credential = answer;
                await EditAsync(page, "d-key");
                await page.SelectOptionAsync("#dest-credential-kind", kind);
                await page.FillAsync("#dest-secret", "s3cr3t");
                await SaveAsync(page);
                said.AddRange(await ToastsAsync(page, pseudo, true, true));
            }
        }
        service.Credential = "stored";

        await page.ClickAsync("[data-action=\"cfg-delete-dest\"][data-name=\"vault\"]");
        service.RemoveRefused = true;
        await page.ClickAsync("[data-action=\"cfg-delete-dest-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.RemoveRefused = false;
        await CloseAsync(page);
        return said;
    }

    [TestMethod]
    public async Task ADestinationsDialog_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness, service);
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            Assert.AreEqual("qps-ploc", await page.Locator(selector).GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(page.Locator($"{selector} [lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
        }

        foreach (var kind in new[] { "local", "peer", "s3", "azure-blob" })
        {
            await AddAsync(page, kind);
            await ReadAsync($"new {kind}", "#dest-editor");
            await CloseAsync(page);
        }
        foreach (var id in new[] { "d-cloud", "d-sas", "d-old", "d-plain", "d-key", "d-far" })
        {
            await EditAsync(page, id);
            await ReadAsync(id, "#dest-editor");
            await CloseAsync(page);
        }

        await EditAsync(page, "d-vault");
        await ReadAsync("d-vault", "#dest-editor");
        await BrowseAsync(page);
        await Expect(page.Locator("#dest-browser .picker-row")).ToHaveCountAsync(2);
        await ReadAsync("picker, this machine", "#dest-editor");
        await page.ClickAsync("#dest-browser [data-action=\"picker-to\"][data-path=\"/data\"]");
        await Expect(page.Locator("#dest-browser .picker-row .detail")).ToHaveCountAsync(1);
        await ReadAsync("picker, a folder", "#dest-editor");
        await page.ClickAsync("#dest-browser [data-action=\"picker-to\"][data-path=\"/data/docs\"]");
        await Expect(page.Locator("#dest-browser .picker-row")).ToHaveCountAsync(0);
        await ReadAsync("picker, no folders", "#dest-editor");
        service.UpsertSays = true;
        await SaveAsync(page);
        said.AddRange((await ToastsAsync(page, pseudo: true, true)).Select(line => ("saved, said", line)));
        await Expect(page.Locator("#report")).ToBeVisibleAsync();
        await ReadAsync("saved, said", "#report");
        await CloseAsync(page);
        service.UpsertSays = false;

        await EditAsync(page, "d-cloud");
        await page.FillAsync("#dest-key-id", "key-1");
        await page.FillAsync("#dest-secret", "s3cr3t");
        await SaveAsync(page);
        said.AddRange((await ToastsAsync(page, pseudo: true, true)).Select(line => ("stored", line)));
        await Expect(page.Locator("#report")).ToBeVisibleAsync();
        await ReadAsync("stored", "#report");
        await CloseAsync(page);

        await page.ClickAsync("[data-action=\"cfg-delete-dest\"][data-name=\"vault\"]");
        await Expect(page.Locator("#dest-remove")).ToBeVisibleAsync();
        await ReadAsync("remove", "#dest-remove");
        await page.ClickAsync("[data-action=\"cfg-delete-dest-go\"]");
        await Expect(page.Locator("#report")).ToBeVisibleAsync();
        await ReadAsync("removed", "#report");
        await CloseAsync(page);

        said.AddRange((await TellAsync(page, service, pseudo: true)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-destination-dialog-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("en", await page.EvaluateAsync<string>("document.documentElement.lang"));
    }

    [TestMethod]
    public async Task TheRestoreWizardsFolderPicker_SaysItsWordsInTheWords_UnderTheWizardsMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = Answers(now, new Service());

        foreach (var pseudo in new[] { true, false })
        {
            await using var context = pseudo ? await BrowserSession.NewContextAsync("qps-ploc") : await BrowserSession.NewContextAsync();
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
            await browse.ClickAsync();
            var picker = page.Locator("#rst-browser .picker");
            await Expect(picker.Locator(".picker-row")).ToHaveCountAsync(2);
            Assert.IsNull(await page.Locator("#rst-browser").GetAttributeAsync("lang"), "the picker takes the wizard's mark");
            Assert.IsNull(await browse.GetAttributeAsync("lang"), "the wizard's Browse takes its mark");

            var said = new List<(string Part, string Line)>();
            async Task ReadAsync(string part)
            {
                var wizard = await page.Locator("#rst").GetAttributeAsync("lang");
                if (pseudo) Assert.AreEqual("qps-ploc", wizard, ignoreCase: true, CultureInfo.InvariantCulture, part);
                else Assert.IsNull(wizard, part);
                Assert.IsNull(await picker.GetAttributeAsync("lang"), part);
                await Expect(picker.Locator("[lang]")).ToHaveCountAsync(0);
                said.Add((part, await picker.TextContentAsync() ?? ""));
            }

            await ReadAsync("this machine");
            if (!pseudo)
            {
                await Expect(picker.Locator(".picker-head .mono")).ToHaveTextAsync("This machine");
                await Expect(picker.Locator(".picker-row [data-action=\"picker-choose\"]")).ToHaveTextAsync(["choose", "choose"]);
            }
            await picker.Locator("[data-action=\"picker-to\"][data-path=\"/data\"]").ClickAsync();
            await Expect(picker.Locator(".picker-row .detail")).ToHaveCountAsync(1);
            await ReadAsync("a folder");
            if (!pseudo)
            {
                await Expect(picker.Locator(".picker-head button")).ToHaveTextAsync(["↑ up", "choose this folder"]);
                await Expect(picker.Locator(".picker-row .detail")).ToHaveTextAsync("not readable");
            }
            await picker.Locator("[data-action=\"picker-to\"][data-path=\"/data/docs\"]").ClickAsync();
            await Expect(picker.Locator(".picker-row")).ToHaveCountAsync(0);
            await ReadAsync("no folders");
            if (!pseudo) await Expect(picker.Locator("p.subtle")).ToHaveTextAsync("No folders in here.");

            if (pseudo)
            {
                Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
                var english = PseudoLocalisedReading.EnglishWords(
                    said, Path.Combine(Path.GetTempPath(), "fbp-restore-picker-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
                Assert.IsEmpty(english, string.Join(" | ", english));
            }
        }
    }

    [TestMethod]
    public async Task ADestinationsDialog_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness, service);
        var editor = page.Locator("#dest-editor");

        var titles = new Dictionary<string, string>
        {
            ["local"] = "New local destination", ["peer"] = "New peer destination",
            ["s3"] = "New S3-compatible destination", ["azure-blob"] = "New Azure Blob destination",
        };
        foreach (var (kind, title) in titles)
        {
            await AddAsync(page, kind);
            Assert.IsNull(await editor.GetAttributeAsync("lang"));
            await Expect(editor.Locator("[lang]")).ToHaveCountAsync(0);
            await Expect(editor.Locator("h3")).ToHaveTextAsync(title);
            await Expect(editor.Locator("label[for=\"dest-name\"]")).ToHaveTextAsync("Name — what sets reference");
            await Expect(editor.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Declare destination"]);
            await Expect(editor.Locator("#dest-domain option").First).ToHaveTextAsync("derive by kind");
            await Expect(editor.Locator("#dest-domain option").Nth(1)).ToHaveTextAsync("same-volume");
            await Expect(editor.Locator("label:has(#dest-sweep)")).ToHaveTextAsync(
                kind == "local" ? "deep-verify every (days; blank = the default)" : "deep-verify every (days; blank = never)");
            await Expect(editor.Locator("#dest-sweep")).ToHaveAttributeAsync("placeholder", kind == "local" ? "default" : "never");
            await Expect(editor.Locator("label:has(#dest-drill)")).ToHaveTextAsync(
                kind == "local" ? "drill every (days; blank = the default)" : "drill every (days; blank = never)");
            await Expect(editor.Locator("label:has(#dest-priority)")).ToHaveTextAsync("priority (a whole number; higher goes first)");
            await Expect(editor.Locator("label:has(#dest-limit)")).ToHaveTextAsync("transfer limit (a rate, e.g. 2 MiB/s; blank = unlimited)");
            await Expect(editor.Locator("#dest-limit")).ToHaveAttributeAsync("placeholder", "unlimited — e.g. 2 MiB/s");
            await Expect(editor.Locator("label:has(#dest-proof-share)")).ToHaveTextAsync(
                "new-backup blobs proven a pass (a whole number; blank = the default)");
            await Expect(editor.Locator("label:has(#dest-rotation-sample)")).ToHaveTextAsync(
                "keys sampled a pass (a whole number; blank = the default)");
            await Expect(editor.Locator("label:has(#dest-offline-days)")).ToHaveTextAsync(
                "warn after this many days away (blank = the default)");
            await Expect(editor.Locator("#dest-offline-days")).ToHaveAttributeAsync("placeholder", "default");
            await Expect(editor.Locator("> p.subtle").Last).ToHaveTextAsync(
                "Among waiting transfers, the higher-priority destination ships first; a prioritised backup writes to its destinations "
                + "in priority order. A pass proves at most the share of a new backup's blobs here: a larger share proves a first backup "
                + "in fewer passes, with more reads in each. A destination that answers nothing for longer than its days away is warned of here.");
            await CloseAsync(page);
        }

        await AddAsync(page, "local");
        await Expect(editor.Locator("label[for=\"dest-path\"]")).ToHaveTextAsync("Folder — on the service's machine");
        await Expect(editor.Locator("[data-action=\"picker-browse\"]")).ToHaveTextAsync("Browse…");
        await CloseAsync(page);

        await AddAsync(page, "peer");
        await Expect(editor.Locator(".dlg-sub")).ToHaveTextAsync(
            "A peer destination points a set at a machine you have paired with. The grant holds the key; this holds the address (FR-DEST-006).");
        await Expect(editor.Locator("label[for=\"dest-fp\"]")).ToHaveTextAsync("Paired peer");
        await Expect(editor.Locator("#dest-fp option")).ToHaveTextAsync($"anna — {Fingerprint[..12]}… (stores-for-us)");
        await Expect(editor.Locator("label[for=\"dest-endpoint\"]")).ToHaveTextAsync("Endpoint host:port");
        await CloseAsync(page);

        await AddAsync(page, "s3");
        await Expect(editor.Locator(".dlg-sub")).ToHaveTextAsync(
            "A bucket at any store that speaks the S3 API. Everything written there is sealed before it leaves this machine; the access "
            + "key is sealed to the service here and held in its state directory, never in the configuration (ADR-0091).");
        await Expect(editor.Locator("label[for=\"dest-endpoint\"]")).ToHaveTextAsync("Endpoint — the store's base URL, https://…");
        await Expect(editor.Locator("#dest-endpoint")).ToHaveAttributeAsync("placeholder", "https://objects.example.net");
        await Expect(editor.Locator("label:has(#dest-bucket)")).ToHaveTextAsync("bucket");
        await Expect(editor.Locator("label:has(#dest-region)")).ToHaveTextAsync("region (as the store names it, e.g. us-east-1)");
        await Expect(editor.Locator("label:has(#dest-prefix)")).ToHaveTextAsync("prefix (blank = the whole bucket)");
        await Expect(editor.Locator("#dest-prefix")).ToHaveAttributeAsync("placeholder", "the bucket's top");
        await Expect(editor.Locator("#dest-addressing option")).ToHaveTextAsync(["path", "virtual-host"]);
        await Expect(editor.Locator("#dest-key-held")).ToHaveTextAsync("No access key is held yet: nothing is sent to the store until one is.");
        await Expect(editor.Locator("label:has(#dest-key-id)")).ToHaveTextAsync("access key id");
        await Expect(editor.Locator("label:has(#dest-secret)")).ToHaveTextAsync("secret access key");
        await CloseAsync(page);

        await AddAsync(page, "azure-blob");
        await Expect(editor.Locator(".dlg-sub")).ToHaveTextAsync(
            "A container in a storage account that speaks the Azure Blob API. Everything written there is sealed before it leaves this "
            + "machine; the account key or shared access signature is sealed to the service here and held in its state directory, never "
            + "in the configuration (ADR-0093).");
        await Expect(editor.Locator("label:has(#dest-account)")).ToHaveTextAsync("storage account");
        await Expect(editor.Locator("label:has(#dest-container)")).ToHaveTextAsync("container");
        await Expect(editor.Locator("label:has(#dest-prefix)")).ToHaveTextAsync("prefix (blank = the whole container)");
        await Expect(editor.Locator("#dest-prefix")).ToHaveAttributeAsync("placeholder", "the container's top");
        await Expect(editor.Locator("label[for=\"dest-endpoint\"]")).ToHaveTextAsync(
            "Endpoint — a URL, https://…, only for an account the public service does not host; blank = the public service");
        await Expect(editor.Locator("#dest-endpoint")).ToHaveAttributeAsync("placeholder", "the account at the public service");
        await Expect(editor.Locator("#dest-key-held")).ToHaveTextAsync(
            "No account key or shared access signature is held yet: nothing is sent to the container until one is.");
        await Expect(editor.Locator("label:has(#dest-credential-kind)")).ToContainTextAsync("credential");
        await Expect(editor.Locator("#dest-credential-kind option")).ToHaveTextAsync(["account key", "shared access signature"]);
        await Expect(editor.Locator("label:has(#dest-secret)")).ToHaveTextAsync("secret");
        await CloseAsync(page);

        var held = new Dictionary<string, string>
        {
            ["d-cloud"] = "An access key is held. Type a new one only to replace it.",
            ["d-sas"] = "A shared access signature is held, honoured until 2099-01-31. Type a credential only to replace it.",
            ["d-old"] = "A shared access signature is held, honoured until 2020-01-31 — it has expired, and nothing is sent under it. "
                + "Type a credential only to replace it.",
            ["d-plain"] = "A shared access signature is held. Type a credential only to replace it.",
            ["d-key"] = "The account key is held. Type a credential only to replace it.",
        };
        foreach (var (id, text) in held)
        {
            await EditAsync(page, id);
            await Expect(editor.Locator("h3")).ToHaveTextAsync("Edit destination");
            await Expect(editor.Locator("#dest-key-held")).ToHaveTextAsync(text);
            await Expect(editor.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Save changes"]);
            await CloseAsync(page);
        }

        await EditAsync(page, "d-vault");
        await BrowseAsync(page);
        var picker = page.Locator("#dest-browser .picker");
        await Expect(picker.Locator(".picker-row")).ToHaveCountAsync(2);
        Assert.IsNull(await picker.GetAttributeAsync("lang"));
        await Expect(picker.Locator(".picker-head .mono")).ToHaveTextAsync("This machine");
        await page.ClickAsync("#dest-browser [data-action=\"picker-to\"][data-path=\"/data\"]");
        await Expect(picker.Locator(".picker-row .detail")).ToHaveTextAsync("not readable");
        await page.ClickAsync("#dest-browser [data-action=\"picker-to\"][data-path=\"/data/docs\"]");
        await Expect(picker.Locator("p.subtle")).ToHaveTextAsync("No folders in here.");
        service.UpsertSays = true;
        await SaveAsync(page);
        CollectionAssert.AreEqual(new[] { "Destination 'vault' saved.Dismiss" }, await ToastsAsync(page, false, true));
        var report = page.Locator("#report");
        Assert.IsNull(await report.GetAttributeAsync("lang"));
        await Expect(report.Locator("h3")).ToHaveTextAsync("Destination 'vault' saved");
        await Expect(report.Locator("pre.report")).ToHaveTextAsync(Resolved);
        await CloseAsync(page);
        service.UpsertSays = false;

        await EditAsync(page, "d-cloud");
        await page.FillAsync("#dest-key-id", "key-1");
        await page.FillAsync("#dest-secret", "s3cr3t");
        await SaveAsync(page);
        CollectionAssert.AreEqual(new[] { "Destination 'cloud' saved.Dismiss" }, await ToastsAsync(page, false, true));
        await Expect(report.Locator("h3")).ToHaveTextAsync("Destination 'cloud' saved");
        await Expect(report.Locator("pre.report")).ToHaveTextAsync(Stored);
        await CloseAsync(page);

        await page.ClickAsync("[data-action=\"cfg-delete-dest\"][data-name=\"vault\"]");
        var remove = page.Locator("#dest-remove");
        Assert.IsNull(await remove.GetAttributeAsync("lang"));
        await Expect(remove.Locator("h3")).ToHaveTextAsync("Remove destination");
        await Expect(remove.Locator(".dlg-sub")).ToHaveTextAsync(
            "This stops the hub managing 'vault'. Nothing stored there is deleted — the copies it holds stay until you deal with them "
            + "where they live (FR-DEST-007).");
        await Expect(remove.Locator(".dlg-sub b")).ToHaveTextAsync("vault");
        await Expect(remove.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Remove destination"]);
        await page.ClickAsync("[data-action=\"cfg-delete-dest-go\"]");
        await Expect(report.Locator("h3")).ToHaveTextAsync("Destination removed");
        await Expect(report.Locator("pre.report")).ToHaveTextAsync(Removed);
        Assert.IsNull(await report.GetAttributeAsync("lang"));
        await CloseAsync(page);

        CollectionAssert.AreEqual(
            new[]
            {
                $"Listing refused: {NoListing}Dismiss",
                "A destination needs a name.Dismiss",
                "A drill cadence is a whole number of days.Dismiss",
                "A proof share is a whole number of blobs.Dismiss",
                "A rotating sample is a whole number of keys.Dismiss",
                "An offline warning is a whole number of days.Dismiss",
                "Priority is a whole number.Dismiss",
                $"The service refused the destination: {Refusal}Dismiss",
                "Destination 'vault' saved.Dismiss",
                "An access key needs its id too.Dismiss",
                "Destination 'cloud' saved.Dismiss",
                $"{NotTaken}Dismiss",
                "Destination 'cloud' saved.Dismiss",
                "The access key was not stored.Dismiss",
                "Destination 'cloud' saved.Dismiss",
                "The console process stopped answering; the access key was not stored.Dismiss",
                "Destination 'blob-key' saved.Dismiss",
                "The account key was not stored.Dismiss",
                "Destination 'blob-key' saved.Dismiss",
                "The console process stopped answering; the account key was not stored.Dismiss",
                "Destination 'blob-key' saved.Dismiss",
                "The shared access signature was not stored.Dismiss",
                "Destination 'blob-key' saved.Dismiss",
                "The console process stopped answering; the shared access signature was not stored.Dismiss",
                $"The service refused to remove the destination: {RemoveRefusal}Dismiss",
            },
            await TellAsync(page, service, pseudo: false));
    }
}
