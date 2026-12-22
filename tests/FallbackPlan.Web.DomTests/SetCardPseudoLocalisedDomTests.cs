using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// A set's card on the Overview read in the pseudo-localised culture
/// (NFR-UX-002, ADR-0237 Amendment 7): a browser asking for <c>qps-ploc</c>
/// reads each set's glance and its derived state in every protection state,
/// what its next backup takes and when it walks in full, the online-only
/// files and folders its last backup missed in each way it says so, why it
/// read live, a run starting, scanning, backing up, finishing and counted,
/// and the card's actions, with no word cut short and none the page wrote in
/// English. Why a backup walks in full, missed a file or read live is the
/// service's; a date is the browser's own formatting; a set's, a
/// destination's and a folder's name are names. Each part moved is marked
/// with the words' language where it is drawn, while the card itself, its
/// destinations and the service's warnings are not (ADR-0036 Amendment 57). A
/// browser naming no language reads the same card in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SetCardPseudoLocalisedDomTests
{
    private const string Owner = "owner";

    private const long MiB = 1024 * 1024;

    /// <summary>
    /// Each part of the set cards said in the words, as a person reads it: its
    /// words on show and each name a control or region is given.
    /// </summary>
    private const string PartsScript =
        """
        () => [...document.querySelectorAll("#view-overview details.set [lang]")].flatMap(part =>
          [part.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))])
        """;

    /// <summary>A date as the browser formats it, which is the platform's to say.</summary>
    private const string WhenScript =
        """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""";

    private const string WalksInFullBecause = "the change journal was reset";

    private const string DownloadRefused = "the provider refused the download";

    private const string ListingRefused = "the provider refused the listing.";

    private const string ReadLive = "the volume refused a snapshot";

    private const string Warning = "Retention could not run.";

    private static readonly string[] Running = ["games", "hikes", "inks", "jams", "kites"];

    private static readonly string[] Idle = ["attic", "books", "cards", "dance", "earth", "films"];

    /// <summary>The folders and files the cards name.</summary>
    private static readonly string[] Paths =
        ["/src", "/books", "/cards/letters", "/cards/photos", "/books/cloud/draft.docx", "/cards/cloud/shared", "/dance/cloud/tax.pdf", "/earth/cloud/maps"];

    private static string Id(char glyph) => new(glyph, 32);

    private static string Iso(ulong ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)ms).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private sealed record Moments(ulong Now)
    {
        public ulong Counted => Now - 600_000;

        public ulong NextRun => Now + 3_600_000;

        public ulong WalkedLongAgo => Now - 25 * 3_600_000UL;

        public ulong Walked => Now - 3 * 3_600_000UL;

        public ulong NextWalk => Now + 21 * 3_600_000UL;

        public ulong Missed => Now - 3 * 3_600_000UL;
    }

    private static BackupSetStatus State(ProtectionState state, VerificationDetail? verification = null, string[]? warnings = null) =>
        new(state, verification, warnings ?? []);

    private static StatusResult Status(Moments at) => new(
        "vm",
        [
            new BackupSetStatusDescriptor("attic", State(ProtectionState.NeverBackedUp), NextRun: null, Destinations: []),
            new BackupSetStatusDescriptor(
                "books", State(ProtectionState.Captured), Iso(at.NextRun), [],
                LastFullWalkAt: at.WalkedLongAgo, NextFullWalkAt: at.Now - 3_600_000,
                PendingChanges: new PendingChangesDescriptor(null, WalksInFullBecause, at.Counted),
                NotFetched: new NotFetchedDescriptor(1, 1, at.Missed, Paths[4], DownloadRefused)),
            new BackupSetStatusDescriptor(
                "cards", State(ProtectionState.Protected, new VerificationDetail(0.4, at.Walked), [Warning]), NextRun: null,
                [new DestinationStatusDescriptor("vault", "local-path", "in-sync", at.Walked, null, "independent", "verified",
                    FilesHeld: 10, FilesTotal: 10, HoldsNewest: true)],
                LastFullWalkAt: at.Walked, NextFullWalkAt: at.NextWalk,
                PendingChanges: new PendingChangesDescriptor(0, null, at.Counted),
                NotFetched: new NotFetchedDescriptor(2, 0, at.Missed, Paths[5], ListingRefused, Folders: 1, FoldersKeptEarlier: 1, Listing: true)),
            new BackupSetStatusDescriptor(
                "dance", State(ProtectionState.Verified), NextRun: null, [],
                PendingChanges: new PendingChangesDescriptor(3, null, at.Counted, FilesToFetch: 3, BytesToFetch: 3 * MiB),
                NotFetched: new NotFetchedDescriptor(3, 1, at.Missed, Paths[6], DownloadRefused, Folders: 2, FoldersKeptEarlier: 0, Listing: false)),
            new BackupSetStatusDescriptor(
                "earth", State(ProtectionState.Degraded), NextRun: null, [],
                PendingChanges: new PendingChangesDescriptor(1, null, at.Counted, FilesToFetch: 1, BytesToFetch: MiB),
                NotFetched: new NotFetchedDescriptor(0, 0, at.Missed, Paths[7], ListingRefused, Folders: 3, FoldersKeptEarlier: 1, Listing: true)),
            new BackupSetStatusDescriptor(
                "films", State(ProtectionState.Unrecoverable), NextRun: null, [],
                PendingChanges: new PendingChangesDescriptor(5, null, at.Counted, FilesToFetch: 2, BytesToFetch: 2 * MiB),
                LeavesOnlineOnly: true, ReadLiveBecause: [ReadLive]),
            .. Running.Select(name => new BackupSetStatusDescriptor(
                name, State(ProtectionState.Protected), NextRun: null, [],
                PendingChanges: name == "kites" ? new PendingChangesDescriptor(2, null, at.Counted) : null)),
        ],
        at.Now - 120_000,
        []);

    private static BackupSetDescriptor[] Sets() =>
    [
        Wire.Set("books", Id('b')) with { Root = Paths[1] },
        Wire.Set("cards", Id('c')) with { Roots = [new BackupRootDescriptor(Paths[2]), new BackupRootDescriptor(Paths[3])] },
        .. Running.Select((name, at) => Wire.Set(name, Id((char)('1' + at)))),
    ];

    private static JobDescriptor[] Jobs(ulong now) =>
        [.. Running.Select((name, at) => new JobDescriptor($"job-{name}", Id((char)('1' + at)), JobState.Packing, now, now, null, null))];

    /// <summary>A scan under way, a run with no plan yet, a run finishing and a run counted, in that order.</summary>
    private static JobProgress[] Progress() =>
    [
        new("job-inks", JobState.Reading, FilesSeen: 7, FilesDone: 7, FilesReused: 0, FilesFailed: 0, BytesSeen: MiB, BytesStored: MiB),
        new("job-hikes", JobState.Scanning, FilesSeen: 412, FilesDone: 0, FilesReused: 0, FilesFailed: 0, BytesSeen: 0, BytesStored: 0),
        new("job-jams", JobState.Publishing, FilesSeen: 100, FilesDone: 100, FilesReused: 0, FilesFailed: 0,
            BytesSeen: 100 * MiB, BytesStored: 100 * MiB, TotalFiles: 100, TotalBytes: 100 * MiB,
            BytesBackedUp: 100 * MiB, HintsWritten: 347, HintsTotal: 912, FilesBackedUp: 100),
        new("job-kites", JobState.Packing, FilesSeen: 100, FilesDone: 50, FilesReused: 10, FilesFailed: 0,
            BytesSeen: 20 * MiB, BytesStored: 20 * MiB, TotalFiles: 100, TotalBytes: 100 * MiB,
            BytesBackedUp: 20 * MiB, FilesBackedUp: 20),
    ];

    private static Func<ServiceCommand, ServiceResult> Answers(StatusResult status, ulong now) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
        GetStatusCommand => status,
        ListBackupSetsCommand => new BackupSetsResult(Sets()),
        ListJobsCommand => new JobsResult(Jobs(now)),
        _ => new AcknowledgedResult(),
    };

    private static ILocator Card(IPage page, string set) => page.Locator($"#view-overview details.set[data-set=\"{set}\"]");

    /// <summary>Opens the Overview on every set, with each run's progress drawn.</summary>
    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(page.Locator("#view-overview details.set")).ToHaveCountAsync(11);
        await Expect(Card(page, "kites").Locator(".set-body .set-live")).ToBeAttachedAsync();
        foreach (var progress in Progress())
        {
            harness.Clients.Client.Emit(progress);
        }

        await Expect(Card(page, "kites").Locator(".set-live .meter")).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("indeterminate"));
        return page;
    }

    [TestMethod]
    public async Task ASetsCard_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var at = new Moments((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        harness.Clients.Client.Respond = Answers(Status(at), at.Now);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(harness, context);

        var said = (await page.EvaluateAsync<string[]>(PartsScript)).Select(line => ("overview", line)).ToList();
        var dates = new List<string>();
        foreach (var ms in new[] { at.Counted, at.NextRun, at.WalkedLongAgo, at.Walked, at.NextWalk })
        {
            dates.Add(await page.EvaluateAsync<string>(WhenScript, (double)ms));
        }

        // Each card's summary, state and run line, its online-only lines, the
        // actions, a live run's row, and the empty stack's line.
        Assert.IsGreaterThanOrEqualTo(11 * 4, said.Count, "each card says its parts in the words");
        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        // Longest first, so a folder is not set aside from the start of a path beneath it.
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-set-card-nowhere"),
            [Owner, "vault", .. Paths.OrderByDescending(path => path.Length), .. Idle, .. Running,
             WalksInFullBecause, DownloadRefused, ListingRefused, ReadLive, .. dates]);
        Assert.IsEmpty(english, string.Join(" | ", english));

        foreach (var set in Idle.Concat(Running))
        {
            var card = Card(page, set);
            Assert.IsNull(await card.GetAttributeAsync("lang"), $"{set}'s card is marked by its parts");
            Assert.AreEqual("qps-ploc", await card.Locator(":scope > summary").GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
            foreach (var part in await card.Locator(".set-body > :not(.dest-stack):not(.warnings)").AllAsync())
            {
                Assert.AreEqual("qps-ploc", await part.GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
            }
        }

        await Expect(Card(page, "cards").Locator(".warnings")).ToHaveTextAsync(Warning);
        Assert.IsNull(await Card(page, "cards").Locator(".warnings").GetAttributeAsync("lang"), "a warning is the service's");
        await Expect(Card(page, "cards").Locator(".dest-stack")).ToHaveCountAsync(1);
        Assert.IsNull(await Card(page, "cards").Locator(".dest-stack").GetAttributeAsync("lang"), "a destination's row is not moved yet");
        await Expect(Card(page, "cards").Locator(".dest-stack [lang]")).ToHaveCountAsync(0);
        Assert.AreEqual("en", await page.EvaluateAsync<string>("document.documentElement.lang"));
    }

    [TestMethod]
    public async Task ASetsCard_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var at = new Moments((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        harness.Clients.Client.Respond = Answers(Status(at), at.Now);

        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        var when = new Dictionary<ulong, string>();
        foreach (var ms in new[] { at.Counted, at.NextRun, at.WalkedLongAgo, at.Walked, at.NextWalk })
        {
            when[ms] = await page.EvaluateAsync<string>(WhenScript, (double)ms);
        }

        await Expect(page.Locator("#view-overview [lang]")).ToHaveCountAsync(0);

        var attic = Card(page, "attic");
        await Expect(attic.Locator(":scope > summary .badge")).ToHaveTextAsync("○ Never backed up");
        await Expect(attic.Locator(".set-body > p.sub").First).ToHaveTextAsync("○ Never backed up No committed snapshot exists for this set yet.");
        await Expect(attic.Locator(".set-body > p.sub").Nth(1)).ToHaveTextAsync("manual only");
        await Expect(attic.Locator(".set-body > p.sub").Last).ToHaveTextAsync("No destinations declared for this set.");
        await Expect(attic.Locator(".actions-row button")).ToHaveTextAsync(["⛊ Back up now", "⇄ Sync destinations", "Δ What changed?", "Walk every folder", "Full…"]);
        await Expect(attic.Locator("[data-action=\"backup-walk\"]")).ToHaveAttributeAsync(
            "title", "Back up now, looking in every folder for a change the change journal missed. A file that did not change is not read again.");

        var books = Card(page, "books");
        await Expect(books.Locator(":scope > summary .badge")).ToHaveTextAsync("▲ Needs attention");
        await Expect(books.Locator(".set-body > p.sub").First).ToHaveTextAsync(
            "◐ Captured Committed, but only on the drive the files live on — no defence against losing it.");
        await Expect(books.Locator(".set-body > p.sub").Nth(1)).ToHaveTextAsync(
            $"/books · next run {when[at.NextRun]} · next backup walks in full · walked in full 25 h ago; the next backup walks in full");
        await Expect(books.Locator("[data-pending]")).ToHaveAttributeAsync("title", "The next backup walks in full: the change journal was reset.");
        await Expect(books.Locator("[data-not-fetched]")).ToHaveTextAsync(
            "1 online-only file was not downloaded by the last backup; it keeps the version backed up before · first missed 3 h ago");
        await Expect(books.Locator("[data-not-fetched]")).ToHaveAttributeAsync(
            "title",
            "/books/cloud/draft.docx could not be downloaded: the provider refused the download. No other online-only file was asked for after it. "
            + "The set's Other settings can leave online-only files to their cloud provider instead: none is downloaded, and one new or changed there is kept only by its provider.");
        await Expect(books.Locator(":scope > summary")).ToContainTextAsync("1 not downloaded");

        var cards = Card(page, "cards");
        await Expect(cards.Locator(":scope > summary .badge")).ToHaveTextAsync("● Healthy");
        await Expect(cards.Locator(":scope > summary .set-ring")).ToHaveAttributeAsync("title", "Files backed up across all destinations");
        await Expect(cards.Locator(":scope > summary")).ToContainTextAsync("2 not downloaded, 1 not listed");
        await Expect(cards.Locator(".set-body > p.sub").First).ToHaveTextAsync("● Protected Durable at a replica on its own drive — or beyond.");
        await Expect(cards.Locator(".set-body > p.sub").Nth(1)).ToHaveTextAsync(
            "2 folders · manual only · nothing changed since the last backup · walked in full 3 h ago, next in 21 h 40% verified 3 h ago");
        await Expect(cards.Locator(".set-body > p.sub").Nth(1).Locator("span[title]").First).ToHaveAttributeAsync("title", "/cards/letters\n/cards/photos");
        await Expect(cards.Locator("[data-pending]")).ToHaveAttributeAsync("title", $"Counted {when[at.Counted]}");
        await Expect(cards.Locator($"span[title=\"Every folder last looked at {when[at.Walked]}\"]")).ToHaveTextAsync("walked in full 3 h ago");
        await Expect(cards.Locator($"span[title=\"Every folder looked at again at the first backup from {when[at.NextWalk]}\"]")).ToHaveTextAsync("next in 21 h");
        await Expect(cards.Locator(".chip[title=\"Verification coverage and age — never a bare tick\"]")).ToHaveTextAsync("40% verified 3 h ago");
        await Expect(cards.Locator("[data-not-fetched]")).ToHaveTextAsync(
            "2 online-only files were not downloaded by the last backup; none of them is in that backup. "
            + "1 online-only folder could not be listed by the last backup; it keeps what was backed up before · first missed 3 h ago");
        await Expect(cards.Locator("[data-not-fetched]")).ToHaveAttributeAsync(
            "title",
            "/cards/cloud/shared could not be listed: the provider refused the listing. No other online-only file or folder was asked for after it. "
            + "The set's Other settings can leave online-only files to their cloud provider instead: none is downloaded, and one new or changed there is kept only by its provider.");

        var dance = Card(page, "dance");
        await Expect(dance.Locator(":scope > summary .badge")).ToHaveTextAsync("● Healthy");
        await Expect(dance.Locator(":scope > summary")).ToContainTextAsync("3 changed");
        await Expect(dance.Locator(":scope > summary [title=\"Changed files the next backup will take\"]")).ToHaveTextAsync("3 changed");
        await Expect(dance.Locator(":scope > summary [title=\"Online-only files the last backup could not download, and folders it could not list\"]"))
            .ToHaveTextAsync("3 not downloaded, 2 not listed");
        await Expect(dance.Locator(".set-body > p.sub").First).ToHaveTextAsync("✔ Verified Independently confirmed at a destination.");
        await Expect(dance.Locator("[data-pending]")).ToHaveTextAsync(
            "3 changed files will be backed up next; all of them, 3.0 MiB, must be downloaded from the cloud first");
        await Expect(dance.Locator("[data-not-fetched]")).ToHaveTextAsync(
            "3 online-only files were not downloaded by the last backup: 1 keeps the version backed up before, 2 are not in it at all. "
            + "2 online-only folders could not be listed by the last backup; each is empty in that backup · first missed 3 h ago");
        await Expect(dance.Locator("[data-not-fetched]")).ToHaveAttributeAsync(
            "title",
            "/dance/cloud/tax.pdf could not be downloaded: the provider refused the download. No other online-only file was asked for after it. "
            + "The set's Other settings can leave online-only files to their cloud provider instead: none is downloaded, and one new or changed there is kept only by its provider.");

        var earth = Card(page, "earth");
        await Expect(earth.Locator(":scope > summary .badge")).ToHaveTextAsync("▲ Needs attention");
        await Expect(earth.Locator(":scope > summary")).ToContainTextAsync("3 not listed");
        await Expect(earth.Locator(":scope > summary")).Not.ToContainTextAsync("not downloaded");
        await Expect(earth.Locator(".set-body > p.sub").First).ToHaveTextAsync("▲ Degraded Recoverable, but below policy — act soon.");
        await Expect(earth.Locator("[data-pending]")).ToHaveTextAsync(
            "1 changed file will be backed up next; it, 1.0 MiB, must be downloaded from the cloud first");
        await Expect(earth.Locator("[data-not-fetched]")).ToHaveTextAsync(
            "3 online-only folders could not be listed by the last backup: 1 keeps what was backed up before, 2 are empty in it · first missed 3 h ago");

        var films = Card(page, "films");
        await Expect(films.Locator(":scope > summary .badge")).ToHaveTextAsync("✖ Unrecoverable");
        await Expect(films.Locator(".set-body > p.sub").First).ToHaveTextAsync(
            "✖ Unrecoverable Required objects are missing or damaged with no replica able to heal them.");
        await Expect(films.Locator("[data-pending]")).ToHaveTextAsync(
            "5 changed files will be backed up next; 2 of them, 2.0 MiB, must be downloaded from the cloud first");
        await Expect(films.Locator("[data-leaves-online-only]")).ToHaveTextAsync(
            "Online-only files are left to their cloud provider: one new or changed there is not downloaded, and is kept only by its provider.");
        await Expect(films.Locator("[data-read-live]")).ToHaveTextAsync(
            "The last backup read live rather than through a volume snapshot: the volume refused a snapshot.");

        await Expect(Card(page, "games").Locator(":scope > summary .badge")).ToHaveTextAsync("◐ Backing up");
        await Expect(Card(page, "games").Locator(".set-live .detail")).ToHaveTextAsync("Backup starting…");
        await Expect(Card(page, "games").Locator("[data-action=\"backup\"]")).ToHaveAttributeAsync(
            "title", "A backup for this set is already running — a new trigger would attach to it");
        await Expect(Card(page, "hikes").Locator(".set-live .detail")).ToHaveTextAsync("Scanning for files… 412 found");
        await Expect(Card(page, "inks").Locator(".set-live .detail")).ToHaveTextAsync("Backing up…");
        await Expect(Card(page, "jams").Locator(":scope > summary .badge")).ToHaveTextAsync("◐ Finishing");
        await Expect(Card(page, "jams").Locator(":scope > summary .set-live-mini .detail")).ToHaveTextAsync("99%");
        await Expect(Card(page, "jams").Locator(".set-live .detail")).ToHaveTextAsync("Finishing: recording file identities · 347 of 912 · 99%");
        await Expect(Card(page, "kites").Locator(".set-live .detail")).ToHaveTextAsync("50 processed · 20 of 100 files stored · 56% · estimating…");
        await Expect(Card(page, "kites").Locator("[data-pending]")).ToHaveTextAsync("2 changed files will be backed up next");
    }
}
