using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// A set's destinations on the Overview read in the pseudo-localised culture
/// (NFR-UX-002, ADR-0237 Amendment 8): a browser asking for <c>qps-ploc</c>
/// reads each destination's row in every state and reason it is drawn in, its
/// caption in each form, a run writing there, finishing there or not writing
/// there, its full backup, the bytes it holds, its failure domain and
/// possession in each of their tokens, its restore drill, its proof of new
/// backups, its deep verify and its requests in each form they take, and a
/// store holding the replica's own metadata only in an archival tier, with no
/// word cut short and none the page wrote in English. A destination's kind is
/// the configuration's spelling; the drill's failure and limit are the
/// service's words, said here in the language the browser asks for, and the
/// object archived is the service's too; a backup's, a blob's, a set's and a
/// destination's name, a verb's and a store's prefix are names; a date is the
/// browser's own formatting. With every part of it moved the view is read in
/// the words' language, the language the page is declared in (ADR-0237
/// Amendment 26), and named by a word, and no part inside marks itself. A
/// browser naming no language reads the same rows in English, a count of one in
/// the singular, unmarked. What a destination's ledger kept of its last sync
/// and its last drill is marked with the language it was said in where that is
/// not the page's words', and as of a language not known from a service before
/// 1.123 (ADR-0238 Amendment 7). A set's warning quoting those words marks them
/// apart from its own, each part with the language it is said in, and one from
/// a service before 1.124 is marked whole as of a language not known (ADR-0238
/// Amendment 8).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class DestinationRowPseudoLocalisedDomTests
{
    private const string Owner = "owner";

    private const long KiB = 1024;

    private const long MiB = 1024 * KiB;

    private const long GiB = 1024 * MiB;

    /// <summary>The view as a person reads it: its words on show, each line apart from the next, and each name a control or region is given.</summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-overview"); const shown = view.cloneNode(true);
          for (const end of shown.querySelectorAll("br")) end.replaceWith(" ");
          return [shown.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>A date as the browser formats it, which is the platform's to say.</summary>
    private const string WhenScript =
        """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""";

    private const string DrillRefused = "the replica refused the key";

    private const string SealedLimit = "content sealed: a write-only set restores no plaintext";

    private const string CapLimit = "a peer's byte cap of 1.0 GiB";

    private const string BytesCapLimit = "the drill read up to its byte budget";

    private static readonly string Proven = new('a', 64);

    private static readonly string Proving = new('b', 64);

    /// <summary>The names, spellings and words the rows print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Owner, "vm", "docs", "runs", "seal",
        "alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet",
        "local-path", "azure-blob", "s3", "peer", "/src",
        DrillRefused, SealedLimit, CapLimit, BytesCapLimit,
        "index/0001", "index/0002", "blobs/data/", "verify-destination", "blob-9", Proven, Proving,
    ];

    private sealed record Moments(ulong Now)
    {
        public ulong Hour => Now - 3_600_000;

        public ulong Hours2 => Now - 2 * 3_600_000UL;

        public ulong Hours3 => Now - 3 * 3_600_000UL;

        public ulong Days2 => Now - 2 * 86_400_000UL;

        public ulong Days3 => Now - 3 * 86_400_000UL;

        public ulong Days10 => Now - 10 * 86_400_000UL;
    }

    private static string Id(char glyph) => new(glyph, 32);

    private static DestinationStatusDescriptor Row(string name, string kind, string state, string domain, string possession, ulong? lastSuccessAt) =>
        new(name, kind, state, lastSuccessAt, null, domain, possession);

    /// <summary>The rows, with what each last drill said in <paramref name="language"/>.</summary>
    private static StatusResult Status(Moments at, string language) => new(
        "vm",
        [
            new BackupSetStatusDescriptor("docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
            [
                Row("alpha", "local-path", "in-sync", "independent", "proven", at.Hour) with
                {
                    BaselineCompletedAt = at.Days10, HeldBytes = 10 * MiB, OwedBytes = 20 * MiB, MeasuredAt = at.Hour,
                    FilesHeld = 40, FilesTotal = 40, HoldsNewest = true, VerifiedSealed = 3, VerifiedDigest = 2, VerifiedChunk = 1,
                    Requests = new StoreRequestsDescriptor(30, 1_200, 3_400, 50, 6, 2, GiB, 2 * GiB),
                    NewBackupProof = new NewBackupProofDescriptor(Proven, at.Days10),
                },
                Row("bravo", "s3", "behind", "same-site", "stale", at.Hours2) with
                {
                    NeedsFull = true, FilesHeld = 30, FilesTotal = 40, DrilledAt = at.Hours3, DrillFailure = DrillRefused, DrillLanguage = language,
                    DeepSweep = new DeepSweepDescriptor(14, at.Days3, Stalls: 2, StalledOn: "blob-9"),
                    Requests = new StoreRequestsDescriptor(1, 1, 1, 1, 1, 1, KiB, KiB, Since: at.Days2),
                    NewBackupProof = new NewBackupProofDescriptor(null, null, Proving, at.Days2, BlobsProven: 3, BlobsLeft: 5, PassesLeft: 2),
                },
                Row("charlie", "peer", "unavailable", "same-machine", "unproven", at.Hours2) with
                {
                    FilesTotal = 40, DrilledAt = at.Hours3, DrillFiles = 3, DrillLimit = SealedLimit, DrillContentSealed = true, DrillLanguage = language,
                    DrillReadBytes = 1_843,
                    DeepSweep = new DeepSweepDescriptor(14, null, Stalls: 1),
                    NewBackupProof = new NewBackupProofDescriptor(Proven, null, Proving, at.Days2, BlobsProven: 1, BlobsLeft: 2, FailedBlob: "blob-9", PassesLeft: 1),
                },
                Row("delta", "azure-blob", "failed", "same-volume", "unprovable (accepted)", null) with
                {
                    DrilledAt = at.Hours3, DrillLimit = CapLimit, DrillContentSealed = false, DrillLanguage = language,
                    DeepSweep = new DeepSweepDescriptor(7, at.Days2, ReadThisCircuit: 4, CircuitArchived: 2),
                    ArchivedMetadata = "index/0001", ArchivedMetadataSince = at.Days3,
                },
                Row("echo", "local-path", "not-supported", "independent", "proven", at.Hour) with
                {
                    DrilledAt = at.Hours3,
                    DeepSweep = new DeepSweepDescriptor(null, null, LastReadAt: at.Hour),
                    ArchivedMetadata = "index/0002",
                    NewBackupProof = new NewBackupProofDescriptor(Proven, null, Proving, at.Days2),
                },
                Row("foxtrot", "s3", "behind", "independent", "proven", at.Hour) with
                {
                    Reason = "catching-up", Syncing = true, FilesHeld = 20, FilesTotal = 40, DrilledAt = at.Hours3, DrillFiles = 3,
                    DrillReadBytes = 2 * KiB, DeepSweep = new DeepSweepDescriptor(1, null),
                },
                Row("golf", "s3", "behind", "independent", "proven", null) with
                {
                    Reason = "awaiting-first-backup", DrilledAt = at.Hours3, DrillLimit = SealedLimit, DrillLanguage = language,
                    DeepSweep = new DeepSweepDescriptor(30, at.Days2),
                },
            ], LastCompletedAt: at.Days2),
            new BackupSetStatusDescriptor("runs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
            [
                Row("hotel", "local-path", "in-sync", "independent", "proven", at.Hour) with
                {
                    InRun = true, FilesHeld = 100, FilesTotal = 100, HoldsNewest = true, DrilledAt = at.Hours3, DrillFiles = 2,
                    DrillLimit = BytesCapLimit, DrillContentSealed = false, DrillLanguage = language,
                    DeepSweep = new DeepSweepDescriptor(14, at.Days3, Stalls: 1, StalledOn: "blob-9", CircuitArchived: 1),
                },
                Row("india", "peer", "in-sync", "same-site", "proven", at.Hour) with { FilesHeld = 100, FilesTotal = 100, HoldsNewest = true },
            ]),
            new BackupSetStatusDescriptor("seal", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
            [
                Row("juliet", "local-path", "in-sync", "independent", "proven", at.Hour) with
                {
                    InRun = true, FilesHeld = 100, FilesTotal = 100, HoldsNewest = true,
                },
            ]),
        ],
        at.Now - 120_000,
        []);

    private static BackupSetDescriptor[] Sets() => [Wire.Set("runs", Id('1')), Wire.Set("seal", Id('2'))];

    private static JobDescriptor[] Jobs(ulong now) =>
    [
        new("job-runs", Id('1'), JobState.Packing, now, now, null, null),
        new("job-seal", Id('2'), JobState.Publishing, now, now, null, null),
    ];

    /// <summary>A run storing, then a run finishing, in that order.</summary>
    private static JobProgress[] Progress() =>
    [
        new("job-runs", JobState.Packing, FilesSeen: 100, FilesDone: 50, FilesReused: 10, FilesFailed: 0,
            BytesSeen: 20 * MiB, BytesStored: 20 * MiB, TotalFiles: 100, TotalBytes: 100 * MiB, BytesBackedUp: 20 * MiB, FilesBackedUp: 20),
        new("job-seal", JobState.Publishing, FilesSeen: 100, FilesDone: 100, FilesReused: 0, FilesFailed: 0,
            BytesSeen: 100 * MiB, BytesStored: 100 * MiB, TotalFiles: 100, TotalBytes: 100 * MiB, BytesBackedUp: 100 * MiB, FilesBackedUp: 100),
    ];

    private static Func<ServiceCommand, ServiceResult> Answers(StatusResult status, ulong now) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
        GetStatusCommand => status,
        ListBackupSetsCommand => new BackupSetsResult(Sets()),
        ListJobsCommand => new JobsResult(Jobs(now)),
        ListDestinationsCommand => new DestinationsResult([new DestinationDescriptor(null, "alpha", "local-path", "/vault", null, null, Priority: 2)]),
        _ => new AcknowledgedResult(),
    };

    private static ILocator Dest(IPage page, string set, string destination) =>
        page.Locator($"#view-overview details.dest[data-dest=\"{set}|{destination}\"]");

    private static ILocator Line(ILocator destination, string label) =>
        destination.Locator($".dest-body > div:has(> span.detail:text-is(\"{label}\")) > span").Nth(1);

    /// <summary>
    /// Opens the Overview once the configuration has named each destination's
    /// priority, which the Overview reads from the destinations the
    /// Configuration view asked for, with each run's progress drawn.
    /// </summary>
    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("#view-config td", new() { HasTextString = "alpha" }).First).ToBeVisibleAsync();
        await page.EvaluateAsync("() => { location.hash = '#overview'; }");
        await Expect(page.Locator("#view-overview details.dest")).ToHaveCountAsync(10);
        await Expect(page.Locator("#view-overview details.set[data-set=\"seal\"] .set-live")).ToBeAttachedAsync();
        foreach (var progress in Progress())
        {
            harness.Clients.Client.Emit(progress);
        }

        await Expect(page.Locator("#view-overview details.set[data-set=\"seal\"] .set-live .meter"))
            .Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("indeterminate"));
        return page;
    }

    [TestMethod]
    public async Task ADestinationsRow_IsSaidInTheLanguageTheBrowserAsksFor_AndTheViewIsMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var at = new Moments((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        harness.Clients.Client.Respond = Answers(Status(at, "qps-ploc"), at.Now);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(harness, context);

        var said = (await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("overview", line)).ToList();
        var dates = new List<string>();
        foreach (var ms in new[] { at.Days2, at.Days10 })
        {
            dates.Add(await page.EvaluateAsync<string>(WhenScript, (double)ms));
        }

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-destination-row-nowhere"), [.. Supplied, .. dates]);
        Assert.IsEmpty(english, string.Join(" | ", english));

        var view = page.Locator("#view-overview");
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(view), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreNotEqual("Overview", await view.GetAttributeAsync("aria-label"), "the view is named by a word");
        await Expect(view.Locator("[lang]")).ToHaveCountAsync(0);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task ADestinationsRow_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var at = new Moments((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        harness.Clients.Client.Respond = Answers(Status(at, "en"), at.Now);

        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        var when = new Dictionary<ulong, string>();
        foreach (var ms in new[] { at.Days2, at.Days10 })
        {
            when[ms] = await page.EvaluateAsync<string>(WhenScript, (double)ms);
        }

        await Expect(page.Locator("#view-overview")).ToHaveAttributeAsync("aria-label", "Overview");
        await Expect(page.Locator("#view-overview, #view-overview [lang]")).ToHaveCountAsync(1);
        Assert.IsNull(await page.Locator("#view-overview").GetAttributeAsync("lang"));

        var alpha = Dest(page, "docs", "alpha");
        await Expect(alpha.Locator("summary .dest-title")).ToHaveTextAsync("alpha local-path ● in-sync priority 2");
        await Expect(alpha.Locator("summary .chip")).ToHaveAttributeAsync("title", "Backups ship to destinations in priority order");
        await Expect(alpha.Locator(".dest-caption")).ToHaveTextAsync("holds all 40 files · last synced 1 h ago");
        await Expect(Line(alpha, "Full backup")).ToHaveTextAsync("✓ since 10 d ago");
        await Expect(Line(alpha, "Full backup").Locator("span[title]")).ToHaveAttributeAsync("title", $"First held a full backup {when[at.Days10]}");
        await Expect(Line(alpha, "Full backup").Locator("[role=img]")).ToHaveAttributeAsync("aria-label", "held");
        await Expect(Line(alpha, "Bytes held")).ToHaveTextAsync("10.0 MiB of 20.0 MiB it keeps · 50%");
        await Expect(Line(alpha, "Failure domain")).ToHaveTextAsync("independent");
        await Expect(Line(alpha, "Possession")).ToHaveTextAsync("proven · 3 by tag, 2 by digest, 1 by chunk");
        await Expect(Line(alpha, "Restore drill")).ToHaveTextAsync("never drilled Run restore drill");
        await Expect(alpha.Locator("[data-action=\"drill\"]")).ToHaveAttributeAsync(
            "title", "Restore a sample of files from this destination's own copy now, and record the answer here");
        await Expect(Line(alpha, "Proven backup")).ToHaveTextAsync($"the backup of {when[at.Days10]}");
        await Expect(Line(alpha, "Requests")).ToHaveTextAsync(
            "1,200 put · 3,400 get · 50 head · 6 list · 2 delete in the last 30 days · 1.0 GiB sent, 2.0 GiB received");
        await Expect(Line(alpha, "Last sync")).ToHaveTextAsync("1 h ago");

        var bravo = Dest(page, "docs", "bravo");
        await Expect(bravo.Locator("summary .badge")).ToHaveTextAsync(["◐ behind", "◐ awaiting seed"]);
        await Expect(bravo.Locator(".dest-caption")).ToHaveTextAsync("30 of 40 files · 10 not backed up · last synced 2 h ago");
        await Expect(Line(bravo, "Full backup")).ToHaveTextAsync("◐ awaiting seed");
        await Expect(Line(bravo, "Failure domain")).ToHaveTextAsync("same-site");
        await Expect(Line(bravo, "Possession")).ToHaveTextAsync("stale");
        await Expect(Line(bravo, "Restore drill")).ToHaveTextAsync("could not restore 3 h ago — the replica refused the key Run restore drill");
        await Expect(Line(bravo, "Deep verify")).ToHaveTextAsync(
            "stopped 2 times in a row at a blob that will not read · every stored object last read back 3 d ago");
        await Expect(Line(bravo, "Requests")).ToHaveTextAsync(
            $"1 put · 1 get · 1 head · 1 list · 1 delete in the last 1 day, counted since {when[at.Days2]} · 1.0 KiB sent, 1.0 KiB received");
        await Expect(Line(bravo, "Proven backup")).ToHaveTextAsync(
            $"checking the backup of {when[at.Days2]} 3 of 8 blobs proven · at least 2 more passes · no backup proven here yet");

        var charlie = Dest(page, "docs", "charlie");
        await Expect(charlie.Locator("summary .badge")).ToHaveTextAsync("◌ unavailable");
        await Expect(charlie.Locator(".dest-caption")).ToHaveTextAsync("not counted yet — no pass has reached it");
        await Expect(Line(charlie, "Full backup")).ToHaveTextAsync("never");
        await Expect(Line(charlie, "Failure domain")).ToHaveTextAsync("same-machine");
        await Expect(Line(charlie, "Possession")).ToHaveTextAsync("unproven");
        await Expect(Line(charlie, "Restore drill")).ToHaveTextAsync(
            $"3 files proved to the sealed content, read 1.8 KiB 3 h ago — {SealedLimit} Run restore drill");
        await Expect(Line(charlie, "Deep verify")).ToHaveTextAsync("stopped 1 time in a row because nothing there could be read");
        await Expect(Line(charlie, "Proven backup")).ToHaveTextAsync(
            $"the backup of {when[at.Days2]} failed its check blob-9 did not prove · 1 of 3 blobs proven · backup {Proven} proven before it");

        var delta = Dest(page, "docs", "delta");
        await Expect(delta.Locator("summary .badge")).ToHaveTextAsync(["✖ failed", "✖ restores nothing"]);
        await Expect(delta.Locator(".dest-caption")).ToHaveTextAsync("nothing backed up yet");
        await Expect(Line(delta, "Failure domain")).ToHaveTextAsync("same-volume");
        await Expect(Line(delta, "Possession")).ToHaveTextAsync("unprovable (accepted)");
        await Expect(Line(delta, "Restore drill")).ToHaveTextAsync($"restored 3 h ago — {CapLimit} Run restore drill");
        await Expect(Line(delta, "Deep verify")).ToHaveTextAsync(
            "every stored object but 2 held only in an archival tier read back 2 d ago 4 blobs read of the next · every 7 days");
        await Expect(Line(delta, "Last sync")).ToHaveTextAsync("never");
        await Expect(delta.Locator(".dest-note").First).ToHaveTextAsync(
            "Nothing can be restored from here. The store has held index/0001 only in an archival tier since 3 d ago, and every restore opens the replica through it. "
            + "Rehydrate it at the store, and keep everything but blobs/data/ out of the store's lifecycle rule: only the data blobs may be held archived.");

        var echo = Dest(page, "docs", "echo");
        await Expect(echo.Locator("summary .badge")).ToHaveTextAsync(["– not-supported", "✖ restores nothing"]);
        await Expect(Line(echo, "Restore drill")).ToHaveTextAsync("restored 3 h ago Run restore drill");
        await Expect(Line(echo, "Deep verify")).ToHaveTextAsync("first full read under way only when asked — verify-destination reads it in full");
        await Expect(Line(echo, "Proven backup")).ToHaveTextAsync($"checking the backup of {when[at.Days2]} under way · backup {Proven} proven before it");
        await Expect(echo.Locator(".dest-note").First).ToHaveTextAsync(
            "Nothing can be restored from here. The store has held index/0002 only in an archival tier, and every restore opens the replica through it. "
            + "Rehydrate it at the store, and keep everything but blobs/data/ out of the store's lifecycle rule: only the data blobs may be held archived.");

        var foxtrot = Dest(page, "docs", "foxtrot");
        await Expect(foxtrot.Locator("summary .badge")).ToHaveTextAsync("↻ syncing");
        await Expect(foxtrot.Locator(".dest-caption")).ToHaveTextAsync("50% of 40 files backed up · 20 not backed up — syncing");
        await Expect(Line(foxtrot, "Restore drill")).ToHaveTextAsync("3 files restored, read 2.0 KiB 3 h ago Run restore drill");
        await Expect(Line(foxtrot, "Deep verify")).ToHaveTextAsync("not read back in full yet · every 1 day");
        await Expect(foxtrot.Locator(".dest-note")).ToHaveTextAsync(
            $"last backup finished {when[at.Days2]}; this destination last synced 1 h ago — heals on the next sync pass");

        var golf = Dest(page, "docs", "golf");
        await Expect(golf.Locator("summary .badge")).ToHaveTextAsync("○ waiting for first backup");
        await Expect(Line(golf, "Restore drill")).ToHaveTextAsync($"proved to the sealed content 3 h ago — {SealedLimit} Run restore drill");
        await Expect(Line(golf, "Deep verify")).ToHaveTextAsync("every stored object read back 2 d ago every 30 days");

        var hotel = Dest(page, "runs", "hotel");
        await Expect(hotel.Locator(".dest-caption")).ToHaveTextAsync("70% of 100 files backed up · 30 not backed up — backing up");
        await Expect(Line(hotel, "Restore drill")).ToHaveTextAsync($"2 files restored 3 h ago — {BytesCapLimit} Run restore drill");
        await Expect(Line(hotel, "Deep verify")).ToHaveTextAsync(
            "stopped 1 time in a row at a blob that will not read · every stored object but 1 held only in an archival tier last read back 3 d ago");
        await Expect(Dest(page, "runs", "india").Locator(".dest-caption")).ToContainTextAsync("— syncs once this backup is published");
        await Expect(Dest(page, "seal", "juliet").Locator(".dest-caption")).ToContainTextAsync("— finishing");
    }

    [TestMethod]
    public async Task WhatTheLedgerKept_IsMarkedWithTheLanguageItWasSaidIn_AndAnOlderServicesAsOfALanguageNotKnown()
    {
        await using var harness = await DomHarness.StartAsync();
        var at = new Moments((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
            GetStatusCommand => KeptWords(at),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set("docs", Id('1'))]),
            ListJobsCommand => new JobsResult([]),
            ListDestinationsCommand => new DestinationsResult([]),
            _ => new AcknowledgedResult(),
        };

        await using (var context = await BrowserSession.NewContextAsync())
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#overview");
            await Expect(page.Locator("#view-overview details.dest")).ToHaveCountAsync(4);

            // Said in another language: the words alone are marked with it.
            var pseudo = Dest(page, "docs", "alpha");
            await Expect(pseudo.Locator(".dest-note.detail")).ToHaveTextAsync(Refused);
            await Expect(pseudo.Locator(".dest-note.detail")).ToHaveAttributeAsync("lang", "qps-ploc");
            await Expect(Line(pseudo, "Restore drill")).ToHaveTextAsync($"could not restore 3 h ago — {WouldNotOpen} Run restore drill");
            await Expect(Line(pseudo, "Restore drill").Locator("[lang]")).ToHaveTextAsync(WouldNotOpen);
            await Expect(Line(pseudo, "Restore drill").Locator("[lang]")).ToHaveAttributeAsync("lang", "qps-ploc");

            // Said in the page's words' language: nothing is marked.
            var english = Dest(page, "docs", "bravo");
            await Expect(english.Locator(".dest-note.detail")).ToHaveTextAsync("The peer refused.");
            await Expect(english.Locator("[lang]")).ToHaveCountAsync(0);
            await Expect(Line(english, "Restore drill")).ToHaveTextAsync($"2 files restored 3 h ago — {BytesCapLimit} Run restore drill");

            // A sync and a drill said in different languages: each is marked with its own.
            var apart = Dest(page, "docs", "delta");
            Assert.IsNull(await apart.Locator(".dest-note.detail").GetAttributeAsync("lang"), "the sync's words were said in English");
            await Expect(Line(apart, "Restore drill").Locator("[lang]")).ToHaveTextAsync(WouldNotOpen);
            await Expect(Line(apart, "Restore drill").Locator("[lang]")).ToHaveAttributeAsync("lang", "qps-ploc");

            // From a service before 1.123: as of a language not known.
            var older = Dest(page, "docs", "charlie");
            await Expect(older.Locator(".dest-note.detail")).ToHaveAttributeAsync("lang", "");
            await Expect(Line(older, "Restore drill").Locator("[lang]")).ToHaveTextAsync(SealedLimit);
            await Expect(Line(older, "Restore drill").Locator("[lang]")).ToHaveAttributeAsync("lang", "");
        }

        await using (var context = await BrowserSession.NewContextAsync("qps-ploc"))
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#overview");
            await Expect(page.Locator("#view-overview details.dest")).ToHaveCountAsync(4);

            // What was said in English is marked so where the page's words are not.
            var english = Dest(page, "docs", "bravo");
            await Expect(english.Locator(".dest-note.detail")).ToHaveAttributeAsync("lang", "en");
            await Expect(english.Locator(".dest-body [lang]")).ToHaveCountAsync(2);
            Assert.IsNull(
                await Dest(page, "docs", "alpha").Locator(".dest-note.detail").GetAttributeAsync("lang"),
                "words said in the page's words' language are not marked");
        }
    }

    [TestMethod]
    public async Task AWarningQuotingWhatTheLedgerKept_MarksTheQuoteWithItsLanguage_AndAnOlderServicesWholeAsOfALanguageNotKnown()
    {
        await using var harness = await DomHarness.StartAsync();
        var at = new Moments((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
            GetStatusCommand => QuotedWords(at),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set("docs", Id('1')), Wire.Set("older", Id('2'))]),
            ListJobsCommand => new JobsResult([]),
            ListDestinationsCommand => new DestinationsResult([]),
            _ => new AcknowledgedResult(),
        };

        await using (var context = await BrowserSession.NewContextAsync())
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#overview");
            var warnings = page.Locator("#view-overview details.set[data-set=\"docs\"] ul.warnings > li");
            await Expect(warnings).ToHaveCountAsync(3);

            // The quote alone is marked with the language it was kept in.
            await Expect(warnings.Nth(0)).ToHaveTextAsync($"'alpha' is failing: {Refused}.");
            await Expect(warnings.Nth(0).Locator("[lang]")).ToHaveTextAsync(Refused);
            await Expect(warnings.Nth(0).Locator("[lang]")).ToHaveAttributeAsync("lang", "qps-ploc");

            // Quoted in the page's words' language, or quoting nothing: unmarked.
            await Expect(warnings.Nth(1)).ToHaveTextAsync("'bravo' is failing: The peer refused.");
            await Expect(warnings.Nth(2)).ToHaveTextAsync("'charlie' is unreachable.");
            await Expect(warnings.Nth(1).Locator("[lang]")).ToHaveCountAsync(0);
            await Expect(warnings.Nth(2).Locator("[lang]")).ToHaveCountAsync(0);
            Assert.IsNull(await warnings.Nth(1).GetAttributeAsync("lang"));

            // From a service before 1.124: the whole warning, as of a language not known.
            var older = page.Locator("#view-overview details.set[data-set=\"older\"] ul.warnings > li");
            await Expect(older).ToHaveCountAsync(1);
            await Expect(older.Locator("[lang]")).ToHaveTextAsync("'delta' is failing: The peer is busy.");
            await Expect(older.Locator("[lang]")).ToHaveAttributeAsync("lang", "");
        }

        await using (var context = await BrowserSession.NewContextAsync("qps-ploc"))
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#overview");
            var warnings = page.Locator("#view-overview details.set[data-set=\"docs\"] ul.warnings > li");
            await Expect(warnings).ToHaveCountAsync(3);

            // Said in English where the page's words are not: each part so.
            var english = warnings.Nth(1).Locator("[lang]");
            await Expect(english).ToHaveCountAsync(2);
            await Expect(english.Nth(0)).ToHaveTextAsync("'bravo' is failing: ");
            await Expect(english.Nth(1)).ToHaveTextAsync("The peer refused.");
            await Expect(english.Nth(1)).ToHaveAttributeAsync("lang", "en");

            // Quoted in the page's words' language, the quote is not marked; the words around it are.
            await Expect(warnings.Nth(0).Locator("[lang=\"en\"]")).ToHaveCountAsync(2);
            await Expect(warnings.Nth(0).Locator("[lang]", new() { HasText = Refused })).ToHaveCountAsync(0);
        }
    }

    private const string Refused = "⟦Ţĥé þééŕ ŕéƒûšéð.⟧";

    private const string WouldNotOpen = "⟦Ţĥé ŕéþļîçà ŵöûļð ñöţ öþéñ.⟧";

    /// <summary>
    /// A set whose warnings quote words its destinations' ledgers kept in two
    /// languages, and one more, quoting nothing; and a set whose service said
    /// its warnings whole.
    /// </summary>
    private static StatusResult QuotedWords(Moments at)
    {
        var warnings = new[]
        {
            new[] { new SaidPart("'alpha' is failing: ", "en"), new SaidPart(Refused, "qps-ploc"), new SaidPart(".", "en") },
            [new SaidPart("'bravo' is failing: ", "en"), new SaidPart("The peer refused.", "en")],
            [new SaidPart("'charlie' is unreachable.", "en")],
        };
        return new(
            "vm",
            [
                new BackupSetStatusDescriptor(
                    "docs",
                    new BackupSetStatus(
                        ProtectionState.Degraded,
                        null,
                        [.. warnings.Select(parts => string.Concat(parts.Select(part => part.Text)))],
                        warnings),
                    NextRun: null,
                    [Row("alpha", "local-path", "failed", "independent", "proven", at.Hour)]),
                new BackupSetStatusDescriptor(
                    "older",
                    new BackupSetStatus(ProtectionState.Degraded, null, ["'delta' is failing: The peer is busy."]),
                    NextRun: null,
                    [Row("delta", "local-path", "failed", "independent", "proven", at.Hour)]),
            ],
            at.Now - 120_000,
            []);
    }

    /// <summary>
    /// Destinations whose ledgers said their words in each of two languages,
    /// one whose sync and drill said theirs in different ones, and one whose
    /// service said none.
    /// </summary>
    private static StatusResult KeptWords(Moments at) => new(
        "vm",
        [
            new BackupSetStatusDescriptor("docs", new BackupSetStatus(ProtectionState.Captured, null, []), NextRun: null,
            [
                Row("alpha", "local-path", "failed", "independent", "proven", at.Hour) with
                {
                    Detail = Refused, DetailLanguage = "qps-ploc", Reason = "reported",
                    DrilledAt = at.Hours3, DrillFailure = WouldNotOpen, DrillLanguage = "qps-ploc",
                },
                Row("bravo", "local-path", "failed", "independent", "proven", at.Hour) with
                {
                    Detail = "The peer refused.", DetailLanguage = "en", Reason = "reported",
                    DrilledAt = at.Hours3, DrillFiles = 2, DrillLimit = BytesCapLimit, DrillContentSealed = false, DrillLanguage = "en",
                },
                Row("charlie", "local-path", "failed", "independent", "proven", at.Hour) with
                {
                    Detail = "The peer is busy.", Reason = "reported",
                    DrilledAt = at.Hours3, DrillFiles = 2, DrillLimit = SealedLimit, DrillContentSealed = true,
                },
                Row("delta", "local-path", "failed", "independent", "proven", at.Hour) with
                {
                    Detail = "The peer is away.", DetailLanguage = "en", Reason = "reported",
                    DrilledAt = at.Hours3, DrillFailure = WouldNotOpen, DrillLanguage = "qps-ploc",
                },
            ]),
        ],
        at.Now - 120_000,
        []);
}
