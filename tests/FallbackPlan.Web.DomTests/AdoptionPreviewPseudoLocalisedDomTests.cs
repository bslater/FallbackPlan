using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What an adoption's preview says of the set an archive recorded, read in the
/// pseudo-localised culture (NFR-UX-002, ADR-0237 Amendment 10): a browser
/// asking for <c>qps-ploc</c> reads the preview of an archive that recorded
/// folders here and not here, a schedule, rules, a retention and several
/// backups, adopted under a name of the person's choosing; and of one that
/// recorded no folder, no schedule, no retention and one backup. No word is cut
/// short and none is English the page wrote. What the service says is its own;
/// a schedule, a rule, a folder, a label and a set's and a destination's name
/// are the configuration's; an archive's identity is a name; a date is the
/// browser's own formatting. The preview is read in the words' language, the
/// language the page is declared in (ADR-0237 Amendment 26). A browser naming
/// no language reads the same previews in English, a count of one in the
/// singular, unmarked. This does not establish FR-DR-009, which <see
/// cref="ConfigEditingDomTests"/> holds.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class AdoptionPreviewPseudoLocalisedDomTests
{
    private const string PassphraseText = "Harbour-Kestrel-19-Vault-Door";

    /// <summary>The preview as a person reads it: its words on show, and each name a control in it is given.</summary>
    private const string PreviewScript =
        """
        () => { const part = document.getElementById("adopt-preview");
          return [part.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>A date as the browser formats it, which is the platform's to say.</summary>
    private const string WhenScript = """ms => new Date(ms).toLocaleString()""";

    private const ulong Newest = 1_700_000_000_000;

    private const string Absent = "Recorded root folder '/old/documents' is not on this machine.";

    private static readonly string Recorded = new('c', 32);

    private static readonly string Empty = new('d', 32);

    /// <summary>The names, spellings and words the preview prints as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Absent, "docs", "papers", "vault", "documents", "/old/documents", "/home/photos", "**/*.doc", "**/*.tmp",
        Recorded[..12], Empty[..12],
    ];

    private static Func<ServiceCommand, ServiceResult> Answers()
    {
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        string sealingKey;
        using (var passphrase = Passphrase.Create(PassphraseText))
        using (var authority = WriteOnlyDerivation.Derive(passphrase, parameters, salt, KdfValidationMode.OpenRepository))
        {
            sealingKey = Convert.ToHexStringLower(authority.Credential.SealingPublicKey);
        }
        DiscoveredArchiveDescriptor Archive(string repositoryId) => new(
            repositoryId, 2, Newest, "fallbackplan-agent/0.1", Convert.ToHexStringLower(salt),
            parameters.MemoryKiB, parameters.Iterations, parameters.Parallelism, sealingKey,
            SnapshotObjects: 3, HighestPublicationSequence: 12, OwnedBySet: null, SameInstallation: false);

        return command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            ListDestinationsCommand => new DestinationsResult([new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            ListBackupSetsCommand => new BackupSetsResult([]),
            DiscoverArchivesCommand => new ArchivesDiscoveredResult("vault", [Archive(Recorded), Archive(Empty)], []),
            PreviewAdoptionCommand { RepositoryId: var id } when id == Recorded => new AdoptionPreviewResult(
                "vault", Recorded, Wire.SetId, "docs",
                [new RecoveredRootDescriptor("/old/documents", "documents", Resolves: false),
                 new RecoveredRootDescriptor("/home/photos", null, Resolves: true)],
                "every 1h", ["**/*.doc"], ["**/*.tmp"], new RetentionPolicyDescriptor(KeepDaily: 7), 3,
                new string('5', 32), Newest, AlreadyAdopted: false, Confirmation: new string('9', 64), Lines: [Absent]),
            PreviewAdoptionCommand => new AdoptionPreviewResult(
                "vault", Empty, Wire.SetId, "docs", [], null, [], [], null, 1, null, null,
                AlreadyAdopted: false, Confirmation: new string('8', 64), Lines: []),
            _ => new AcknowledgedResult(),
        };
    }

    private static async Task<ILocator> PreviewAsync(IPage page, string repositoryId, string? setName)
    {
        await page.ClickAsync("[data-action=\"dest-discover\"]");
        await page.ClickAsync($"[data-action=\"dest-adopt\"][data-repo=\"{repositoryId}\"]");
        await page.FillAsync("#adopt-passphrase", PassphraseText);
        if (setName is not null) await page.FillAsync("#adopt-name", setName);
        await page.CheckAsync("#adopt-ack");
        await page.ClickAsync("[data-action=\"dest-adopt-go\"]");
        var preview = page.Locator("#adopt-preview");
        await Expect(preview).ToBeVisibleAsync();
        return preview;
    }

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("[data-action=\"dest-discover\"]")).ToBeVisibleAsync();
        return page;
    }

    [TestMethod]
    public async Task AnAdoptionsPreview_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers();
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness);
        var said = new List<(string Part, string Line)>();

        var recorded = await PreviewAsync(page, Recorded, "papers");
        await Expect(recorded.Locator("#adopt-root-1")).ToBeVisibleAsync();
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(recorded), ignoreCase: true, CultureInfo.InvariantCulture);
        await Expect(recorded.Locator("[lang]")).ToHaveCountAsync(0);
        said.AddRange((await page.EvaluateAsync<string[]>(PreviewScript)).Select(line => ("recorded", line)));
        var newest = await page.EvaluateAsync<string>(WhenScript, (double)Newest);
        await page.ClickAsync("#adopt-preview [data-action=\"close-dialog\"]");

        var empty = await PreviewAsync(page, Empty, null);
        await Expect(empty.Locator("table")).ToHaveCountAsync(0);
        said.AddRange((await page.EvaluateAsync<string[]>(PreviewScript)).Select(line => ("empty", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-adoption-nowhere"), [.. Supplied.OrderByDescending(name => name.Length), newest]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task AnAdoptionsPreview_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var recorded = await PreviewAsync(page, Recorded, "papers");
        var newest = await page.EvaluateAsync<string>(WhenScript, (double)Newest);
        Assert.IsNull(await recorded.GetAttributeAsync("lang"));
        await Expect(recorded.Locator("h3")).ToHaveTextAsync("Adopt set 'papers' from 'vault'?");
        await Expect(recorded.Locator(".dlg-sub")).ToHaveTextAsync(
            $"Nothing has been adopted yet. This is the set as archive {Recorded[..12]}… recorded it; adopting takes it back as shown, "
            + "and its next backup is incremental against this archive. It recorded the name 'docs'; it comes back as 'papers'. "
            + "A folder that lives somewhere else on this machine can be re-pointed here — a backup refuses a folder that is not there.");
        await Expect(recorded.Locator("th")).ToHaveTextAsync(["Folder", "Path on this machine", ""]);
        await Expect(recorded.Locator("th").Last).ToHaveAttributeAsync("aria-label", "Actions");
        await Expect(recorded.Locator("tbody tr").First.Locator("td")).ToHaveTextAsync(
            ["documents", "recorded as /old/documents", "not on this machine"]);
        await Expect(recorded.Locator("#adopt-root-0")).ToHaveAttributeAsync("aria-label", "Path of the folder recorded as /old/documents");
        await Expect(recorded.Locator("tbody tr").Nth(1).Locator("td").Last).ToHaveTextAsync("on this machine");
        Assert.AreEqual(
            $"schedule   every hour\ninclude    **/*.doc\nexclude    **/*.tmp\nretention  keep 7 daily versions\nhistory    3 snapshots, the newest {newest}",
            await recorded.Locator("pre.report").First.TextContentAsync());
        await Expect(recorded.Locator("pre.report").Last).ToHaveTextAsync(Absent);
        await Expect(recorded.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Adopt as shown"]);
        await page.ClickAsync("#adopt-preview [data-action=\"close-dialog\"]");

        var empty = await PreviewAsync(page, Empty, null);
        await Expect(empty.Locator("h3")).ToHaveTextAsync("Adopt set 'docs' from 'vault'?");
        await Expect(empty.Locator(".dlg-sub")).Not.ToContainTextAsync("It recorded the name");
        await Expect(empty.Locator("p.detail")).ToHaveTextAsync("The archive records no folders.");
        Assert.AreEqual(
            "schedule   manual — runs only when you start it\nretention  keeps everything — no rule ever expires a backup\nhistory    1 snapshot",
            await empty.Locator("pre.report").First.TextContentAsync());
    }
}
