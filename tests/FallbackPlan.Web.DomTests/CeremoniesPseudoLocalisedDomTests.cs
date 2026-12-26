using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Making a set write-only, finding the backups a destination holds, and
/// adopting one, read in the pseudo-localised culture (NFR-UX-002, ADR-0237
/// Amendment 19): a browser asking for <c>qps-ploc</c> makes a set write-only,
/// without a passphrase, without the acknowledgement, with the console process
/// not answering, refusing in its words and in none, answering in its words and
/// in none, and provisioned; finds a destination's backups, refused, with none,
/// and with one a set owns, one this installation wrote and one nobody has yet;
/// and adopts one, without a passphrase, without the acknowledgement, with each
/// of the console process's answers, with a folder left without a path, refused
/// at the confirmation in its words and in none, and adopted with a folder not
/// found here. No word is cut short and none is English the page wrote. What
/// the service and the console process say is their own; a set's and a
/// destination's name, an archive's identity, a folder, what wrote an archive
/// and a date are as they came. Each dialog, each report and each toast said
/// from the words is read in the words' language, the language the page is
/// declared in (ADR-0237 Amendment 26), and nothing inside it marks itself; a
/// toast wholly the console process's words is read in the words' language too,
/// as a console beside a service at 1.117 answers in the words' language
/// (ADR-0238 §4). Each toast said from the words is one word whole. A browser
/// naming no language reads the same parts in English, unmarked. This does not
/// establish FR-DR-009, which <see cref="ConfigEditingDomTests"/> holds.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class CeremoniesPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each cell and line apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const broken of shown.querySelectorAll("br")) broken.replaceWith(" ");
          for (const cell of shown.querySelectorAll("th, td")) cell.textContent = ` ${cell.textContent} `;
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>A date as the browser formats it, which is the platform's to say.</summary>
    private const string WhenScript = """ms => new Date(ms).toLocaleString()""";

    private const string PassphraseText = "Harbour-Kestrel-19-Vault-Door";

    private const ulong Written = 1_700_000_000_000;

    private const string Refusal = "the service is read-only now";

    private const string ConsoleSays = "the console could not reach the service";

    private const string ConsoleDetail = "that passphrase is too short";

    private const string Provisioned = "'docs' is write-only from here on.";

    private const string Adopted = "Adopted archive 'cccc' as set 'docs'.";

    private const string Unread = "vault: one descriptor did not read";

    private const string Absent = "Recorded root folder '/old/documents' is not on this machine.";

    private const string Writer = "fallbackplan-agent/0.1";

    private static readonly string Nobody = new('c', 32), Owned = new('e', 32), Ours = new('f', 32);

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, ConsoleSays, ConsoleDetail, Provisioned, Adopted, Unread, Absent, Writer, "/old/documents", "docs", "vault",
        Nobody[..12], Owned[..12], Ours[..12],
    ];

    /// <summary>How the fake service and the console process answer, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool Refuses { get; set; }

        public bool NoArchives { get; set; }

        /// <summary>How the console process answers a ceremony itself, or null to let it answer.</summary>
        public string? Console { get; set; }
    }

    private static Func<ServiceCommand, ServiceResult> Answers(Service service)
    {
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        string sealingKey;
        using (var passphrase = Passphrase.Create(PassphraseText))
        using (var authority = WriteOnlyDerivation.Derive(passphrase, parameters, salt, KdfValidationMode.OpenRepository))
        {
            sealingKey = Convert.ToHexStringLower(authority.Credential.SealingPublicKey);
        }
        DiscoveredArchiveDescriptor Archive(string repositoryId, string? ownedBySet = null, bool ours = false) => new(
            repositoryId, 2, Written, Writer, Convert.ToHexStringLower(salt),
            parameters.MemoryKiB, parameters.Iterations, parameters.Parallelism, sealingKey,
            SnapshotObjects: 3, HighestPublicationSequence: 12, OwnedBySet: ownedBySet, SameInstallation: ours);
        var archives = Path.Combine(Path.GetTempPath(), "fbp-none", Guid.NewGuid().ToString("n")[..12]);

        return command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner", archivesRoot: archives) with { SignedInRole = "Owner", ContractVersion = Wire.Contract },
            ListDestinationsCommand => new DestinationsResult([new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            DiscoverArchivesCommand when service.Refuses => new ServiceError(ServiceErrorReason.Refused, Refusal),
            DiscoverArchivesCommand when service.NoArchives => new ArchivesDiscoveredResult("vault", [], []),
            DiscoverArchivesCommand => new ArchivesDiscoveredResult(
                "vault", [Archive(Nobody), Archive(Owned, ownedBySet: "docs"), Archive(Ours, ours: true)], [Unread]),
            ProvisionWriteOnlySetCommand => new ConfigurationChangeResult([Provisioned]),
            PreviewAdoptionCommand => new AdoptionPreviewResult(
                "vault", Nobody, Wire.SetId, "docs",
                [new RecoveredRootDescriptor("/old/documents", "documents", Resolves: false)],
                "every 1h", [], ["**/*.tmp"], new RetentionPolicyDescriptor(KeepDaily: 7), 3,
                new string('5', 32), Written, AlreadyAdopted: false, Confirmation: new string('9', 64), Lines: [Absent]),
            AdoptArchiveCommand => new ArchiveAdoptedResult(
                Wire.SetId, "docs", Nobody, [new BackupRootDescriptor("/old/documents", "documents")], ["/old/documents"],
                "every 1h", [], ["**/*.tmp"], 3, null, null, WriterIdentityResumed: true, AlreadyAdopted: false, Lines: [Adopted]),
            _ => new AcknowledgedResult(),
        };
    }

    /// <summary>The console process's answer to a ceremony, as the test has set it to give it, or its own.</summary>
    private static async Task CeremonyAsync(IRoute route, Service service)
    {
        var console = service.Console;
        switch (console)
        {
            case null:
                await route.ContinueAsync();
                return;
            case "dropped":
                await route.AbortAsync();
                return;
            case "silent":
                await route.FulfillAsync(new RouteFulfillOptions { Status = 503, Body = "" });
                return;
            case "said":
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 503, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["kind"] = "service_unreachable", ["message"] = ConsoleSays }),
                });
                return;
            case "mute":
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["outcome"] = "refused" }),
                });
                return;
            default:
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["outcome"] = "wrong", ["detail"] = ConsoleDetail }),
                });
                return;
        }
    }

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness, Service service)
    {
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/provision-write-only", route => CeremonyAsync(route, service));
        await page.RouteAsync("**/api/adopt-archive", route => CeremonyAsync(route, service));
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("[data-action=\"dest-discover\"]")).ToBeVisibleAsync();
        return page;
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Holds a line said from the words to one word, whatever its holes hold, so none of its sentences is joined to the next outside the words.</summary>
    private static void WholeWord(string said)
    {
        Assert.StartsWith("\u27e6", said, StringComparison.Ordinal);
        var depth = 0;
        for (var at = 0; at < said.Length; at++)
        {
            depth += said[at] == '\u27e6' ? 1 : said[at] == '\u27e7' ? -1 : 0;
            if (depth == 0) Assert.AreEqual(said.Length - 1, at, $"the word that opens '{said}' closes before its end");
        }
    }

    /// <summary>The one toast on show, its words and its Dismiss, let go once read; one wholly an answer is marked whole too, from a service at 1.117.</summary>
    private static async Task<string> ToastAsync(IPage page, bool pseudo, bool fromTheWords = true)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(1);
        if (pseudo && fromTheWords)
        {
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(shown), ignoreCase: true, CultureInfo.InvariantCulture);
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
            WholeWord(await shown.Locator(".toast-text").TextContentAsync() ?? "");
        }
        else if (pseudo)
        {
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(shown), ignoreCase: true, CultureInfo.InvariantCulture,
                "a toast wholly the console process's answer is in the words' language");
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
        }
        else
        {
            Assert.IsNull(await shown.GetAttributeAsync("lang"));
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
        }
        var said = await shown.TextContentAsync() ?? "";
        await shown.Locator(".toast-dismiss").ClickAsync();
        await Expect(shown).ToHaveCountAsync(0);
        return said;
    }

    /// <summary>Asks the ceremony at <paramref name="go"/> once for each of the console process's answers but its own, reading each toast.</summary>
    private static async Task EveryConsoleAnswerAsync(IPage page, Service service, bool pseudo, string go, List<string> said)
    {
        foreach (var (console, fromTheWords) in new[] { ("dropped", true), ("said", false), ("silent", true), ("detail", false), ("mute", true) })
        {
            service.Console = console;
            await page.ClickAsync(go);
            said.Add(await ToastAsync(page, pseudo, fromTheWords));
        }
        service.Console = null;
    }

    /// <summary>Walks every ceremony, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, Func<string, string, Task> read)
    {
        var said = new List<string>();

        await page.ClickAsync("[data-action=\"cfg-write-only\"]");
        await read("write-only", "#write-only-confirm");
        const string provision = "[data-action=\"cfg-write-only-go\"]";
        await page.ClickAsync(provision);
        said.Add(await ToastAsync(page, pseudo));
        await page.FillAsync("#wo-passphrase", PassphraseText);
        await page.ClickAsync(provision);
        said.Add(await ToastAsync(page, pseudo));
        await page.CheckAsync("#wo-ack");
        await EveryConsoleAnswerAsync(page, service, pseudo, provision, said);
        await page.ClickAsync(provision);
        await read("write-only, provisioned", "#report");
        await CloseAsync(page);

        service.Refuses = true;
        await page.ClickAsync("[data-action=\"dest-discover\"]");
        said.Add(await ToastAsync(page, pseudo));
        service.Refuses = false;
        service.NoArchives = true;
        await page.ClickAsync("[data-action=\"dest-discover\"]");
        await read("discovery, none", "#discovery");
        await CloseAsync(page);
        service.NoArchives = false;
        await page.ClickAsync("[data-action=\"dest-discover\"]");
        await read("discovery", "#discovery");

        await page.ClickAsync($"[data-action=\"dest-adopt\"][data-repo=\"{Nobody}\"]");
        await read("adoption", "#adopt-ask");
        const string show = "[data-action=\"dest-adopt-go\"]";
        await page.ClickAsync(show);
        said.Add(await ToastAsync(page, pseudo));
        await page.FillAsync("#adopt-passphrase", PassphraseText);
        await page.ClickAsync(show);
        said.Add(await ToastAsync(page, pseudo));
        await page.CheckAsync("#adopt-ack");
        await EveryConsoleAnswerAsync(page, service, pseudo, show, said);
        await page.ClickAsync(show);
        await Expect(page.Locator("#adopt-preview")).ToBeVisibleAsync();
        await page.FillAsync("#adopt-root-0", "");
        await page.ClickAsync("[data-action=\"dest-adopt-confirm\"]");
        said.Add(await ToastAsync(page, pseudo));
        await page.FillAsync("#adopt-root-0", "/old/documents");
        service.Console = "mute";
        await page.ClickAsync("[data-action=\"dest-adopt-confirm\"]");
        said.Add(await ToastAsync(page, pseudo));
        service.Console = "detail";
        await page.ClickAsync("[data-action=\"dest-adopt-confirm\"]");
        said.Add(await ToastAsync(page, pseudo, fromTheWords: false));
        service.Console = null;
        await page.ClickAsync("[data-action=\"dest-adopt-confirm\"]");
        await read("adopted", "#report");
        await CloseAsync(page);
        return said;
    }

    [TestMethod]
    public async Task TheCeremonies_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness, service);
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            await Expect(page.Locator(selector)).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator(selector)), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(page.Locator($"{selector} [lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
            foreach (var line in await page.Locator($"{selector} :is(h3, .dlg-sub)").AllTextContentsAsync()) WholeWord(line.Trim());
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var written = await page.EvaluateAsync<string>(WhenScript, (double)Written);
        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-ceremonies-nowhere"), [.. Supplied.OrderByDescending(name => name.Length), written]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheCeremonies_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness, service);
        var written = await page.EvaluateAsync<string>(WhenScript, (double)Written);
        const string Warning = "The passphrase can never change, and there is no reset and no export. If it is lost, this backup is unrecoverable.";
        const string Understand = "I understand that losing this passphrase loses the backup, permanently.";

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            switch (part)
            {
                case "write-only":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Make 'docs' write-only");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "One long passphrase becomes the set's only key: the service keeps a sealing public key and a metadata key, "
                        + "and can add to the backup but never read file contents back. Restoring — or moving the archive to another "
                        + "machine — means entering the passphrase again.");
                    await Expect(region.Locator(".dlg-sub b")).ToHaveTextAsync("never read file contents back");
                    await Expect(region.Locator("label[for=\"wo-passphrase\"]")).ToHaveTextAsync("Passphrase");
                    await Expect(region.Locator(".warnings li")).ToHaveTextAsync(Warning);
                    await Expect(region.Locator(".warnings b")).ToHaveTextAsync("If it is lost, this backup is unrecoverable.");
                    await Expect(region.Locator("label.check-row")).ToHaveTextAsync(Understand);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Provision write-only"]);
                    break;
                case "write-only, provisioned":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Write-only provisioned");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Provisioned);
                    break;
                case "discovery, none":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Backups at 'vault'");
                    await Expect(region.Locator("p.detail")).ToHaveTextAsync("No archives here.");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Close"]);
                    break;
                case "discovery":
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Every archive this destination holds, read from its descriptor alone. Adopting one takes it back under its "
                        + "original ids with the passphrase it was written with; the next backup is then incremental, not a fresh copy.");
                    await Expect(region.Locator("th")).ToHaveTextAsync(["Archive", "Written by", "Snapshots", "Owned by", ""]);
                    await Expect(region.Locator("th").Nth(4)).ToHaveAttributeAsync("aria-label", "Actions");
                    await Expect(region.Locator("tbody tr").Nth(0).Locator("td")).ToHaveTextAsync(
                        [$"{Nobody[..12]}…", $"{Writer}{written}", "3", "nobody yet", "Adopt…"]);
                    await Expect(region.Locator("tbody tr").Nth(1).Locator("td").Nth(3)).ToHaveTextAsync("set 'docs'");
                    await Expect(region.Locator("tbody tr").Nth(1).Locator("button")).ToHaveCountAsync(0);
                    await Expect(region.Locator("tbody tr").Nth(2).Locator("td").Nth(3)).ToHaveTextAsync("this installation");
                    await Expect(region.Locator(".warnings li")).ToHaveTextAsync([Unread]);
                    break;
                case "adoption":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Adopt a backup from 'vault'");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        $"Archive {Nobody[..12]}…. Enter the passphrase the backup was written with; it is checked here, on this machine, "
                        + "before anything is sent. Next you see the set as the archive recorded it — name, folders, schedule, rules, "
                        + "retention — and nothing is adopted until you confirm it.");
                    await Expect(region.Locator("label[for=\"adopt-passphrase\"]")).ToHaveTextAsync("Passphrase");
                    await Expect(region.Locator("label[for=\"adopt-name\"]")).ToHaveTextAsync("Set name (leave blank to use the recorded name)");
                    await Expect(region.Locator(".warnings li")).ToHaveTextAsync(Warning);
                    await Expect(region.Locator("label.check-row")).ToHaveTextAsync(Understand);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Show what it recorded"]);
                    break;
                case "adopted":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Backup set 'docs' adopted");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync($"{Adopted}\nFolders not found on this machine: /old/documents");
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                "Enter the passphrase.Dismiss",
                "Provisioning needs the loss acknowledgement.Dismiss",
                "The console process stopped answering.Dismiss",
                $"{ConsoleSays}Dismiss",
                "The ceremony refused.Dismiss",
                $"{ConsoleDetail}Dismiss",
                "The ceremony refused.Dismiss",
                $"Discovery refused: {Refusal}Dismiss",
                "Enter the passphrase.Dismiss",
                "Adoption needs the loss acknowledgement.Dismiss",
                "The console process stopped answering.Dismiss",
                $"{ConsoleSays}Dismiss",
                "The ceremony refused.Dismiss",
                $"{ConsoleDetail}Dismiss",
                "The ceremony refused.Dismiss",
                "Every folder needs a path.Dismiss",
                "The ceremony refused.Dismiss",
                $"{ConsoleDetail}Dismiss",
            },
            await WalkAsync(page, service, pseudo: false, ReadAsync));
    }
}
