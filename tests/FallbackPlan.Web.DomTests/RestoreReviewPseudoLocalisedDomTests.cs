using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The restore wizard's review, read in the pseudo-localised culture
/// (NFR-UX-002, ADR-0237 Amendment 23): a browser asking for <c>qps-ploc</c>
/// plans a restore while the plan is on its way, with a plan that says all a
/// plan can — the room each volume needs and one short of it, the files and the
/// folders a target would open wider, what is missing, archived and restored as
/// an earlier version, what the set's other copies serve, and a backup not
/// proven where it is read, its check counted, failed, under way, of another
/// backup and unknown — to a folder and to where its files came from, and with
/// no plan made; keeps the plan, the console process dropping it, refusing it
/// in its words and in none, and keeping it; is refused the run; and reads a
/// run complete with all a result can say, failed, cancelled, partial and of an
/// outcome this page has no word for, with the resume a result offers on its
/// way, planned and not planned, and refused. A kept plan is held to one made
/// now: on its way, the console process dropping it, refusing it in its words
/// and in none, changed with its time and without it, as kept, with its folder
/// opening a file wider, its run refused and the resume its failed run offers
/// refused, and as kept of all of a backup to where its files came from, its
/// time unread. A resume of a run left unfinished is planned, on its way,
/// planned and not planned, refused, and resumed again from its result, whose
/// offer names the check under way of another backup, counted and not. No word
/// is cut short and none is English the page wrote. What the service and the
/// console process say is their own; a set's, a destination's and a file's
/// name, a path, a backup's and a run's identity, the word typed to confirm, a
/// date and a time are as they came. On every step the wizard is read in the
/// words' language, the language the page is declared in (ADR-0237 Amendment
/// 26), and nothing inside it marks itself but what a backup said of a file
/// restored as an earlier version, kept in its snapshot in no language it
/// names, marked as of a language not known apart from the words the page says
/// around it of a folder, and the whole of a line a service before 1.121 sent,
/// which tells the two apart nowhere (ADR-0238 Amendment 5); each toast said
/// from the words is read in them whole, and so is one wholly the console
/// process's words, as a console beside a service at 1.117 answers in the
/// words' language (ADR-0238 §4). Each heading, line, label, figure, button and
/// toast said from the words is one word whole. A browser naming no language
/// reads the same parts in English, unmarked. This does not establish
/// FR-RST-003, which <see cref="RestoreWizardDomTests"/> holds.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class RestoreReviewPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each line apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const line of shown.querySelectorAll("p, li, label, button, h3, .rst-step, .rst-line, .fig, pre, .field")) line.append(" ");
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>The wizard as a person reads it, its whitespace closed up, for the English twin.</summary>
    private const string ShownScript =
        """
        () => { const shown = document.querySelector("#rst").cloneNode(true);
          for (const line of shown.querySelectorAll("p, li, label, button, h3, .rst-step, .rst-line, .fig, pre, .field")) line.append(" ");
          return shown.textContent.replace(/\s+/g, " ").trim(); }
        """;

    /// <summary>The words of each line <see cref="WholeParts"/> names, without the signs beside them that a reader of the words does not hear.</summary>
    private const string LinesScript =
        """
        selector => [...document.querySelectorAll(selector)].map(line => { const heard = line.cloneNode(true);
          heard.querySelectorAll("[aria-hidden=true]").forEach(sign => sign.remove()); return heard.textContent.trim(); })
        """;

    /// <summary>The lines of a part said from the words, each of which is one word whole.</summary>
    private const string WholeParts =
        ":is(h3, .dlg-sub, p.subtle:not(#rst-degradations):not(:has(> br)), .rst-line, .warnings li:not(#rst-kept-changes li), "
        + "label.field, label.check, label.check-row, .fig > span, .dlg-actions button, #rst-not-proven button)";

    /// <summary>A date and time as the browser formats them, which is the platform's to say.</summary>
    private const string WhenScript = """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""";

    private const string Refusal = "the service is read-only now";

    private const string PlanRefusal = "the output folder is not writable";

    private const string ConsoleSays = "the console could not reach the service";

    private const string Degradation = "Security descriptors captured on notes.txt will not be applied";

    private const string EarlierDetail = "the provider served an older copy";

    /// <summary>A line of the run's sample from a service before 1.121, the backup's words and the restore's in one.</summary>
    private const string OlderSample = "photos/d/e.jpg — its folder photos/d: " + EarlierDetail;

    private const string KeptName = "approved.json";

    private const string KeptFileName = "plan-snap-1.json";

    private static readonly string[] Samples =
    [
        "/restore/out/notes.txt", "notes.txt: read failed", "photos/a.jpg", "photos/b.jpg", "notes.txt: owner not applied",
        "notes.txt — " + EarlierDetail, OlderSample, "missing now: notes.txt", "files: 2 kept, 1 now",
    ];

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, PlanRefusal, ConsoleSays, Degradation, EarlierDetail, .. Samples, KeptName, KeptFileName,
        "/restore/out/receipt.json", "/restore/.work", "obj-k", "/restore/out", "/restore", "obj-missing-1", "blob-7", "site-b", "vault",
        "photos/d/e.jpg", "photos/c.jpg", "photos/d", "docs", "notes.txt", "photos", "snap-0", "snap-1", "snap-9", "snap-x", "run-1", "run-2", "run-3", "restore --export", "restore", "stopped",
    ];

    private static readonly RestorePlanResult Plain = new(1, 42, []);

    /// <summary>How the fake service and the console process answer, changed as the test goes.</summary>
    private sealed class Service
    {
        public RestorePlanResult? Plan { get; set; }

        public bool PlanRefused { get; set; }

        /// <summary>Held, the service answers no plan until it is released.</summary>
        public TaskCompletionSource? HeldPlan { get; set; }

        public ApiRestoreResult? Result { get; set; }

        public bool RunRefused { get; set; }

        public RestorePlanResult? ResumePlan { get; set; }

        public bool ResumePlanRefused { get; set; }

        /// <summary>Held, the service answers no resume's plan until it is released.</summary>
        public TaskCompletionSource? HeldResumePlan { get; set; }

        /// <summary>How the console process answers a kept plan's keeping: <c>dropped</c>, <c>said</c>, <c>silent</c>, or kept.</summary>
        public string? Keep { get; set; }

        /// <summary>How the console process answers a kept plan held to one made now: <c>dropped</c>, <c>said</c>, <c>silent</c>, or its own.</summary>
        public string? Held { get; set; }
    }

    private static SnapshotDescriptor Whole(ulong now) => Wire.Snapshot(now);

    private static SnapshotDescriptor Earlier(ulong now) => Wire.Snapshot(now - (10UL * 86_400_000), id: "snap-0");

    private static Func<ServiceCommand, ServiceResult> Answers(Service service, ulong now) => command =>
    {
        if (command is PlanRestoreCommand) service.HeldPlan?.Task.Wait(TimeSpan.FromSeconds(30));
        if (command is PlanResumeRestoreCommand) service.HeldResumePlan?.Task.Wait(TimeSpan.FromSeconds(30));
        return command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { ContractVersion = Wire.Contract },
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult([new DestinationDescriptor("d1", "vault", "local-path", "/backups", null, null)]),
            ListSnapshotsCommand => new SnapshotsResult([Earlier(now), Whole(now)]),
            ListRestoreRunsCommand => new RestoreRunsResult([new RestoreRunDescriptor("run-1", "snap-1", "docs", "/restore/out", now)]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Earlier(now), Whole(now)], []),
            ListDirectoryCommand => new DirectoryResult("", [new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "same")]),
            PlanRestoreCommand when service.PlanRefused => new ServiceError(ServiceErrorReason.Refused, PlanRefusal),
            PlanRestoreCommand => service.Plan ?? Plain,
            RunRestoreCommand when service.RunRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
            RunRestoreCommand => service.Result!,
            PlanResumeRestoreCommand when service.ResumePlanRefused => new ServiceError(ServiceErrorReason.Refused, PlanRefusal),
            PlanResumeRestoreCommand => service.ResumePlan!,
            ResumeRestoreCommand when service.RunRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
            ResumeRestoreCommand => service.Result!,
            _ => new AcknowledgedResult(),
        };
    };

    /// <summary>The console process's answer for a kept plan, as the test has set it to give it, or its own.</summary>
    private static async Task ConsoleAsync(IRoute route, string? mode, Func<Task> kept)
    {
        Task Answer(int status, object? body) => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status, ContentType = "application/json", Body = body is null ? "" : JsonSerializer.Serialize(body),
        });

        switch (mode)
        {
            case null:
                await kept();
                return;
            case "dropped":
                await route.AbortAsync();
                return;
            case "said":
                await Answer(500, new Dictionary<string, string> { ["message"] = ConsoleSays });
                return;
            default:
                await Answer(500, null);
                return;
        }
    }

    /// <summary>Asks for what a control in the wizard asks for, as clicking it does.</summary>
    private static async Task AskAsync(IPage page, string action, Dictionary<string, string> data) =>
        await page.EvaluateAsync(
            """
            ([action, data]) => { const ask = document.createElement("button"); ask.dataset.action = action;
              Object.assign(ask.dataset, data); (document.querySelector("#dialog[open]") ?? document.body).append(ask);
              ask.click(); ask.remove(); }
            """,
            new object[] { action, data });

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

    /// <summary>
    /// What a backup said that a part draws, as its snapshot keeps it: the
    /// only words inside the wizard that mark themselves, each as of a
    /// language not known.
    /// </summary>
    private static async Task MarkedWithinAsync(ILocator region, string part)
    {
        var marked = region.Locator("[lang]");
        string[] unknown = part switch
        {
            "review" or "result" => [EarlierDetail, EarlierDetail],
            "result, partial" => [OlderSample],
            _ => [],
        };
        await Expect(marked).ToHaveCountAsync(unknown.Length);
        for (var at = 0; at < unknown.Length; at++)
        {
            await Expect(marked.Nth(at)).ToHaveTextAsync(unknown[at]);
            Assert.AreEqual("", await marked.Nth(at).GetAttributeAsync("lang"), part);
        }
    }

    /// <summary>The one toast on show, its words and its Dismiss, let go once read; one wholly the console process's words is marked whole too, from a service at 1.117.</summary>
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
            Assert.AreEqual(ConsoleSays, await shown.Locator(".toast-text").TextContentAsync());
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

    private static async Task CloseAsync(IPage page)
    {
        await page.ClickAsync("#rst [data-action=\"close-dialog\"]");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    private static readonly PlanRestoreCommand KeptRun = new(
        "snap-1", null, Paths: ["notes.txt", "photos"], OutputDirectory: "/restore/out", Target: "folder", Existing: "rename", InPlace: true);

    /// <summary>The plan kept of the kept run: one missing, two archived and one conflict among its two files.</summary>
    private static readonly RestorePlanResult KeptPlan = new(2, 42, ["obj-k"], Conflicts: 1, ArchivedObjects: ["photos/a.jpg", "photos/b.jpg"]);

    /// <summary>A kept plan's file, of <paramref name="run"/> planned as <paramref name="plan"/> at <paramref name="at"/>, or at a time this build does not read.</summary>
    private static byte[] Kept(ulong? at, PlanRestoreCommand run, RestorePlanResult plan)
    {
        var time = at is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : DateTimeOffset.UnixEpoch;
        var text = RestorePlanFile.Serialize(run, plan, time);
        return Encoding.UTF8.GetBytes(at is null ? Regex.Replace(text, "\"planned_at\": \"[^\"]+\"", "\"planned_at\": \"sometime\"") : text);
    }

    /// <summary>Walks the review, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, ulong now, Func<string, Task> read)
    {
        var said = new List<string>();
        var next = page.Locator("#rst [data-action=\"rst-continue\"]");
        var back = page.Locator("#rst [data-action=\"rst-back\"]");
        async Task StepAsync(ILocator control)
        {
            await page.EvaluateAsync("() => { document.getElementById('rst').dataset.stale = ''; }");
            await control.ClickAsync();
            await Expect(page.Locator("#rst:not([data-stale])")).ToHaveCountAsync(1);
        }

        async Task PlanAsync(RestorePlanResult? plan, string part)
        {
            service.Plan = plan;
            await StepAsync(next);
            await Expect(page.Locator("#rst .plan-figures")).ToBeVisibleAsync();
            await read(part);
        }

        // A result offers no way back, so the run is asked again from the target, as going back from the review does.
        async Task RunAsync(ApiRestoreResult result, string part)
        {
            await AskAsync(page, "rst-back", new());
            await Expect(page.Locator("#rst-output")).ToBeVisibleAsync();
            await PlanAsync(null, "");
            await page.FillAsync("#confirm-word", "restore");
            service.Result = result;
            await page.ClickAsync("#rst-run-go");
            await Expect(page.Locator("#rst .dlg-actions .primary[data-action=\"close-dialog\"]")).ToBeVisibleAsync();
            await read(part);
        }

        await page.RouteAsync("**/api/restore-plan-file", route => ConsoleAsync(route, service.Keep, () => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 200, ContentType = "application/json", Body = "{}",
            Headers = new Dictionary<string, string> { ["Content-Disposition"] = $"attachment; filename=\"{KeptFileName}\"" },
        })));
        await page.RouteAsync("**/api/restore-plan-held", route => ConsoleAsync(route, service.Held, () => route.ContinueAsync()));

        await page.ClickAsync("[data-action=\"restore\"][data-snapshot=\"snap-1\"]");
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await StepAsync(next);
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await StepAsync(next);
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await StepAsync(next);
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await StepAsync(next);
        await page.FillAsync("#rst-output", "/restore/out");

        service.HeldPlan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await StepAsync(next);
        await read("review, planning");
        service.HeldPlan.SetResult();
        service.HeldPlan = null;
        await Expect(page.Locator("#rst .plan-figures")).ToBeVisibleAsync();
        await StepAsync(back);

        var earlier = Earlier(now).CapturedAt;
        await PlanAsync(
            new RestorePlanResult(
                3, 3072, ["obj-missing-1"], Conflicts: 2, ConflictSample: ["/restore/out/notes.txt"], Degradations: [Degradation],
                WriteBytes: 2048, Space: [new("/restore", 4096, 1024), new("/restore/.work", 2048, null, Working: true)],
                ReadBytes: 4L << 20, ArchivedObjects: ["photos/a.jpg", "photos/b.jpg"], OpenedWider: 2, OpenedWiderFolders: 3,
                EarlierVersions:
                [
                    new("notes.txt", EarlierDetail, EarlierDetail),
                    new("photos/c.jpg", "its folder photos: " + EarlierDetail, EarlierDetail, "photos"),
                ],
                NotProvenAt: new("vault", new NewBackupProofDescriptor("snap-0", earlier, "snap-1", now, BlobsProven: 4, BlobsLeft: 6)),
                Blobs: 10, ReadFrom: [new("vault", 3, 2L << 20), new("site-b", 1, 1L << 20)]),
            "review");
        await StepAsync(back);
        await page.CheckAsync("input[name=\"rst-target\"][value=\"original\"]");
        await page.CheckAsync("input[name=\"rst-existing\"][value=\"overwrite\"]");
        await PlanAsync(
            Plain with { OpenedWider = 1, NotProvenAt = new("vault", new NewBackupProofDescriptor(null, null, "snap-1", now, FailedBlob: "blob-7")) },
            "review, where they came from");
        await StepAsync(back);
        await page.CheckAsync("input[name=\"rst-target\"][value=\"folder\"]");
        await page.CheckAsync("input[name=\"rst-existing\"][value=\"rename\"]");
        await PlanAsync(
            Plain with
            {
                OpenedWiderFolders = 1, Blobs = 5, ReadFrom = [new("vault", 2)],
                NotProvenAt = new("vault", new NewBackupProofDescriptor("snap-0", null, "snap-1", now)),
            },
            "review, under way");
        await StepAsync(back);
        await PlanAsync(
            Plain with { NotProvenAt = new("vault", new NewBackupProofDescriptor("snap-x", now, "snap-9", now)) },
            "review, another's check");
        await StepAsync(back);
        await PlanAsync(Plain with { NotProvenAt = new("vault", null) }, "review, unknown");
        await StepAsync(back);
        service.PlanRefused = true;
        await StepAsync(next);
        said.Add(await ToastAsync(page, pseudo));
        await read("review, no plan");
        service.PlanRefused = false;
        await StepAsync(back);

        await PlanAsync(null, "review, plain");
        foreach (var keep in new[] { "dropped", "said", "silent", null })
        {
            service.Keep = keep;
            await page.ClickAsync("#rst-keep-plan");
            said.Add(await ToastAsync(page, pseudo, fromTheWords: keep != "said"));
        }
        await page.FillAsync("#confirm-word", "restore");
        service.RunRefused = true;
        await page.ClickAsync("#rst-run-go");
        said.Add(await ToastAsync(page, pseudo));
        service.RunRefused = false;
        service.Result = new ApiRestoreResult(
            3, 1, "/restore/out", "complete", Displaced: 1, WrittenBeside: 2, ReceiptPath: "/restore/out/receipt.json",
            FailedSample: ["notes.txt: read failed"], ReadAround: 1, ReadAroundSample: ["photos/a.jpg"],
            NotApplied: ["notes.txt: owner not applied"], FoundInPlace: 1, ResumedWithin: 2, EarlierVersions: 3,
            EarlierVersionsSample: ["photos/b.jpg — " + EarlierDetail, OlderSample], ReadFrom: [new("vault", 3, 2L << 20), new("site-b", 1)],
            ReadBytes: 3L << 20,
            EarlierVersionsListed:
            [
                new("photos/b.jpg", EarlierDetail, EarlierDetail),
                new("photos/d/e.jpg", "its folder photos/d: " + EarlierDetail, EarlierDetail, "photos/d"),
            ]);
        await page.ClickAsync("#rst-run-go");
        await Expect(page.Locator("#rst-run-read")).ToBeVisibleAsync();
        await read("result");

        var failed = new ApiRestoreResult(1, 1, "/restore/out", "failed", Run: "run-2");
        await RunAsync(failed, "result, failed");
        service.HeldResumePlan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ResumePlan = Plain with { Landed = 1 };
        await page.ClickAsync("#rst-resume");
        await Expect(page.Locator("#rst-resume-confirm")).ToBeDisabledAsync();
        await read("result, resume planning");
        service.HeldResumePlan.SetResult();
        service.HeldResumePlan = null;
        await Expect(page.Locator("#rst-landed")).ToBeVisibleAsync();
        await read("result, resume planned");
        service.RunRefused = true;
        await page.ClickAsync("#rst-resume-confirm");
        said.Add(await ToastAsync(page, pseudo));
        service.RunRefused = false;
        await RunAsync(failed, "");
        service.ResumePlanRefused = true;
        await page.ClickAsync("#rst-resume");
        said.Add(await ToastAsync(page, pseudo));
        await Expect(page.Locator("#rst-ack-wider")).ToBeVisibleAsync();
        await read("result, resume not planned");
        service.ResumePlanRefused = false;
        await RunAsync(new ApiRestoreResult(0, 0, "/restore/out", "cancelled", Run: "run-3"), "result, cancelled");
        await RunAsync(new ApiRestoreResult(1, 0, "/restore/out", "partial", EarlierVersions: 1, EarlierVersionsSample: [OlderSample]), "result, partial");
        await RunAsync(new ApiRestoreResult(1, 0, "/restore/out", "stopped"), "result, unknown");
        await CloseAsync(page);

        async Task KeptAsync(byte[] file)
        {
            await page.SetInputFilesAsync("#kept-plan-file", new FilePayload { Name = KeptName, MimeType = "application/json", Buffer = file });
            await page.FillAsync("#rst-passphrase", Wire.Passphrase);
            await StepAsync(next);
            await Expect(page.Locator("#rst-set")).ToBeDisabledAsync();
        }

        service.Plan = KeptPlan;
        await KeptAsync(Kept(earlier, KeptRun, KeptPlan));
        service.HeldPlan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await StepAsync(next);
        await read("kept, planning");
        service.HeldPlan.SetResult();
        service.HeldPlan = null;
        await Expect(page.Locator("#rst-kept-summary")).ToBeVisibleAsync();
        foreach (var held in new[] { "dropped", "said", "silent" })
        {
            await StepAsync(back);
            service.Held = held;
            await StepAsync(next);
            said.Add(await ToastAsync(page, pseudo, fromTheWords: held != "said"));
            await read($"kept, {held}");
        }
        service.Held = null;
        await StepAsync(back);
        service.Plan = KeptPlan with { Files = 1 };
        await StepAsync(next);
        await Expect(page.Locator("#rst-kept-changes")).ToBeVisibleAsync();
        await read("kept, changed");
        await StepAsync(back);
        service.Plan = KeptPlan with { OpenedWider = 1 };
        await StepAsync(next);
        await Expect(page.Locator("#rst-kept-summary")).ToBeVisibleAsync();
        await read("kept");
        await page.FillAsync("#confirm-word", "restore");
        await page.CheckAsync("#rst-ack-wider");
        service.RunRefused = true;
        await page.ClickAsync("#rst-kept-go");
        said.Add(await ToastAsync(page, pseudo));
        service.RunRefused = false;
        service.Result = new ApiRestoreResult(0, 1, "/restore/out", "failed", Run: "run-2");
        await page.ClickAsync("#rst-kept-go");
        await Expect(page.Locator("#rst-resume")).ToBeVisibleAsync();
        service.ResumePlan = Plain;
        await page.ClickAsync("#rst-resume");
        await Expect(page.Locator("#rst-resume-confirm")).ToBeEnabledAsync();
        service.RunRefused = true;
        await page.ClickAsync("#rst-resume-confirm");
        said.Add(await ToastAsync(page, pseudo));
        service.RunRefused = false;
        await CloseAsync(page);
        service.Plan = new RestorePlanResult(1, 42, ["notes.txt"]);
        await KeptAsync(Kept(null, new PlanRestoreCommand("snap-1", null, Target: "original"), Plain));
        await StepAsync(next);
        await Expect(page.Locator("#rst-kept-changes")).ToBeVisibleAsync();
        await read("kept, untimed, changed");
        await StepAsync(back);
        service.Plan = Plain;
        await StepAsync(next);
        await Expect(page.Locator("#rst-kept-summary")).ToBeVisibleAsync();
        await read("kept, all of it");
        await CloseAsync(page);
        service.Plan = null;

        await AskAsync(page, "resume-run", new() { ["run"] = "run-1" });
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await StepAsync(next);
        await Expect(page.Locator("#rst-set")).ToBeDisabledAsync();
        service.HeldResumePlan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ResumePlan = Plain with { Landed = 2 };
        await StepAsync(next);
        await read("resume, planning");
        service.HeldResumePlan.SetResult();
        service.HeldResumePlan = null;
        await Expect(page.Locator("#rst-landed")).ToBeVisibleAsync();
        await read("resume");
        service.RunRefused = true;
        await page.ClickAsync("#rst-resume-go");
        said.Add(await ToastAsync(page, pseudo));
        service.RunRefused = false;
        await StepAsync(back);
        service.ResumePlanRefused = true;
        await StepAsync(next);
        said.Add(await ToastAsync(page, pseudo));
        await read("resume, not planned");
        service.ResumePlanRefused = false;
        await StepAsync(back);
        await StepAsync(next);
        await Expect(page.Locator("#rst-landed")).ToBeVisibleAsync();
        service.Result = new ApiRestoreResult(0, 1, "/restore/out", "failed", Run: "run-1");
        await page.ClickAsync("#rst-resume-go");
        await Expect(page.Locator("#rst-resume")).ToBeVisibleAsync();
        service.ResumePlan = Plain with
        {
            NotProvenAt = new("vault", new NewBackupProofDescriptor("snap-0", earlier, "snap-0", earlier, BlobsProven: 1, BlobsLeft: 2)),
        };
        await page.ClickAsync("#rst-resume");
        await Expect(page.Locator("#rst-not-proven")).ToBeVisibleAsync();
        await read("resume, result, offer");
        service.ResumePlan = Plain with { NotProvenAt = new("vault", new NewBackupProofDescriptor(null, null, "snap-0", earlier)) };
        await page.EvaluateAsync("() => { document.getElementById('rst').dataset.stale = ''; }");
        await AskAsync(page, "rst-resume", new());
        await Expect(page.Locator("#rst:not([data-stale]) #rst-not-proven")).ToBeVisibleAsync();
        await read("resume, result, offer, uncounted");
        await CloseAsync(page);
        return said;
    }

    private static async Task<(IBrowserContext Context, IPage Page, Service Service, ulong Now)> OpenAsync(DomHarness harness, string? culture)
    {
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service, now);
        var context = culture is null ? await BrowserSession.NewContextAsync() : await BrowserSession.NewContextAsync(culture);
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await Expect(page.Locator("[data-action=\"restore\"][data-snapshot=\"snap-1\"]")).ToBeVisibleAsync();
        return (context, page, service, now);
    }

    [TestMethod]
    public async Task TheRestoreWizardsReview_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service, now) = await OpenAsync(harness, "qps-ploc");
        await using var owned = context;
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part)
        {
            if (part.Length == 0) return;
            var region = page.Locator("#rst");
            await Expect(region).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(region), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await MarkedWithinAsync(region, part);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, "#rst")).Select(line => (part, line)));
            foreach (var line in await page.EvaluateAsync<string[]>(LinesScript, $"#rst {WholeParts}")) WholeWord(line);
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, now, ReadAsync)).Select(line => ("toast", line)));

        var whens = new List<string>();
        foreach (var at in new[] { now, Earlier(now).CapturedAt }) whens.Add(await page.EvaluateAsync<string>(WhenScript, (double)at));
        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-restore-review-nowhere"),
            [.. Supplied.Concat(whens).OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheRestoreWizardsReview_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service, now) = await OpenAsync(harness, null);
        await using var owned = context;
        var when = await page.EvaluateAsync<string>(WhenScript, (double)now);
        var earlier = await page.EvaluateAsync<string>(WhenScript, (double)Earlier(now).CapturedAt);

        async Task ReadAsync(string part)
        {
            if (part.Length == 0) return;
            var region = page.Locator("#rst");
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await MarkedWithinAsync(region, part);
            var text = (await page.EvaluateAsync<string>(ShownScript)).Replace(when, "{when}", StringComparison.Ordinal)
                .Replace(earlier, "{earlier}", StringComparison.Ordinal);
            Assert.AreEqual(Expected(part), text, part);
            if (await page.Locator("#rst-keep-plan").CountAsync() > 0)
            {
                Assert.AreEqual("Save this plan as a file, in the shape restore --export writes", await page.GetAttributeAsync("#rst-keep-plan", "title"), part);
            }
        }

        var toasts = await WalkAsync(page, service, pseudo: false, now, ReadAsync);
        CollectionAssert.AreEqual(ExpectedToasts, toasts.Select(line => line.Trim()).ToArray(), string.Join(" | ", toasts));
    }

    private static readonly string[] ExpectedToasts =
    [
        "The plan refused: the output folder is not writableDismiss",
        "The console process stopped answering.Dismiss",
        "the console could not reach the serviceDismiss",
        "The plan was not kept.Dismiss",
        "Plan kept as plan-snap-1.json.Dismiss",
        "Restore refused: the service is read-only nowDismiss",
        "Resume refused: the service is read-only nowDismiss",
        "The resume was not planned: the output folder is not writableDismiss",
        "The console process stopped answering.Dismiss",
        "the console could not reach the serviceDismiss",
        "The kept plan could not be read.Dismiss",
        "Restore refused: the service is read-only nowDismiss",
        "Resume refused: the service is read-only nowDismiss",
        "Resume refused: the service is read-only nowDismiss",
        "The resume was not planned: the output folder is not writableDismiss",
    ];

    /// <summary>The wizard as the English twin reads it at <paramref name="part"/>, with the browser's own way of saying a time left as a hole.</summary>
    private static string Expected(string part) => part switch
    {
        "review, planning" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to /restore/out, keeping existing files (restored copies beside them). Planning… Type restore to confirm Cancel ‹ Back Restore",
        "review" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to /restore/out, keeping existing files (restored copies beside them). 3files 2.0 KiBto write 4.0 MiBto read 1missing objects 2conflicts Reads 6 of 10 blobs (1.0 MiB of 4.0 MiB) from the copy this restore reads, 3 (2.0 MiB) from vault, 1 (1.0 MiB) from site-b: the set's other copies serve what that one does not hold. Needs 4.0 KiB on the disk holding /restore — 1.0 KiB free. Needs 2.0 KiB of working space, to assemble files one at a time, in /restore/.work — free space unknown. The restore will not fit where it writes, so nothing will be written unless you choose to restore anyway. Free some space or go back and choose another folder. Restore anyway — a disk that compresses what it stores can hold more than this estimate 2 files and 3 folders would be open to more accounts than they were: their own permissions name accounts this machine does not know, so they take the folder's, which give more. Nothing will be written unless you choose to restore anyway. Go back and choose another folder, or restore anyway. Restore anyway — I accept that these will be open to more accounts than they were 1 object the plan needs cannot be found — the files that need it will fail. 2 files are held only in the store's archival tier, which serves nothing until they are rehydrated there — rehydrate them first, or those files will fail. photos/a.jpg photos/b.jpg 2 files will be restored as the version backed up before: when the backup ran, their cloud provider did not deliver the one on the device. They restore; what they restore is older. notes.txt — the provider served an older copy photos/c.jpg — its folder photos: the provider served an older copy This backup is not proven at vault: its check there has proven 4 of 10 blobs; the newest backup proven there is the backup of {earlier}. It restores as any backup does, each file checked as it is written. Choose the backup of {earlier} instead /restore/out/notes.txt Security descriptors captured on notes.txt will not be applied Type restore to confirm Cancel ‹ Back Keep plan Restore",
        "review, where they came from" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to the original location, overwriting existing files. 1files 42 Bto write 0missing objects 0conflicts 1 file would be open to more accounts than it was: its own permissions name accounts this machine does not know, so it takes the folder's, which give more. Nothing will be written unless you choose to restore anyway. Go back and choose another folder, or restore anyway. Restore anyway — I accept that these will be open to more accounts than they were This backup is not proven at vault: its check there failed at blob-7; no backup is proven there yet. It restores as any backup does, each file checked as it is written. Type restore to confirm Cancel ‹ Back Keep plan Restore",
        "review, under way" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to /restore/out, keeping existing files (restored copies beside them). 1files 42 Bto write 0missing objects 0conflicts Reads 3 of 5 blobs from the copy this restore reads, 2 from vault: the set's other copies serve what that one does not hold. 1 folder would be open to more accounts than it was: its own permissions name accounts this machine does not know, so it takes the folder's, which give more. Nothing will be written unless you choose to restore anyway. Go back and choose another folder, or restore anyway. Restore anyway — I accept that these will be open to more accounts than they were This backup is not proven at vault: its check there is under way; the newest backup proven there is backup snap-0. It restores as any backup does, each file checked as it is written. Choose backup snap-0 instead Type restore to confirm Cancel ‹ Back Keep plan Restore",
        "review, another's check" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to /restore/out, keeping existing files (restored copies beside them). 1files 42 Bto write 0missing objects 0conflicts This backup is not proven at vault: no check of it there has finished; the newest backup proven there is the backup of {when}. It restores as any backup does, each file checked as it is written. Type restore to confirm Cancel ‹ Back Keep plan Restore",
        "review, unknown" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to /restore/out, keeping existing files (restored copies beside them). 1files 42 Bto write 0missing objects 0conflicts This backup is not proven at vault: no check of it there has finished; no backup is proven there yet. It restores as any backup does, each file checked as it is written. Type restore to confirm Cancel ‹ Back Keep plan Restore",
        "review, no plan" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to /restore/out, keeping existing files (restored copies beside them). No plan could be made, so there is nothing to confirm. Go back and continue to plan again. Type restore to confirm Cancel ‹ Back Restore",
        "review, plain" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restoring the backup of {when} from this machine's staging archive to /restore/out, keeping existing files (restored copies beside them). 1files 42 Bto write 0missing objects 0conflicts Type restore to confirm Cancel ‹ Back Keep plan Restore",
        "result" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ✔ Restore complete 3files written 1failures 2kept beside 1moved aside 3.0 MiBread Written on the service's machine to /restore/out. Receipt: /restore/out/receipt.json notes.txt: read failed 1 file was read from another copy, because a copy it was first read from was damaged or would not read. It was verified like any other, and a notice says where the damage is. photos/a.jpg Read from the set's other copies: 3 blobs (2.0 MiB) from vault, 1 blob from site-b. The files came back without some of what was captured with them; the receipt names it file by file. notes.txt: owner not applied 1 file was already in place, holding the snapshot's content, and was left as it stood. 2 files were resumed from what the run had assembled of them, reading again only what was left. 3 files were restored as the version backed up before, since their backup could not download the one on the device; the receipt names each. photos/b.jpg — the provider served an older copy photos/d/e.jpg — its folder photos/d: the provider served an older copy Close",
        "result, failed" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore failed 1files written 1failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — A resume restores what is left: each file already holding the snapshot's content stays as it stands. Restore what is left Close",
        "result, resume planning" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore failed 1files written 1failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — A resume restores what is left: each file already holding the snapshot's content stays as it stands. Planning the resume… Restore what is left Close",
        "result, resume planned" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore failed 1files written 1failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — A resume restores what is left: each file already holding the snapshot's content stays as it stands. 1files 1already landed 42 Bto write 0missing objects 0conflicts Restore what is left Close",
        "result, resume not planned" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore failed 1files written 1failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — A resume restores what is left: each file already holding the snapshot's content stays as it stands. The resume was not planned; it is still measured before it writes anything. Restore even if the destination looks too small — a volume that compresses what it stores can hold more than the estimate Restore even where a folder would open a file to more accounts than it was — its own permissions name accounts this machine does not know Restore what is left Close",
        "result, cancelled" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore cancelled 0files written 0failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — A resume restores what is left: each file already holding the snapshot's content stays as it stands. Restore what is left Close",
        "result, partial" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore partial 1files written 0failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — 1 file was restored as the version backed up before, since its backup could not download the one on the device; the receipt names it. photos/d/e.jpg — its folder photos/d: the provider served an older copy Close",
        "result, unknown" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore stopped 1files written 0failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — Close",
        "kept, planning" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Planning the kept run again, to hold it to the plan… Cancel ‹ Back",
        "kept, dropped" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore The plan was not made again, and nothing can be run without it: The console process stopped answering. Cancel ‹ Back",
        "kept, said" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore The plan was not made again, and nothing can be run without it: the console could not reach the service Cancel ‹ Back",
        "kept, silent" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore The plan was not made again, and nothing can be run without it: The kept plan could not be read. Cancel ‹ Back",
        "kept, changed" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore The plan is no longer as kept in approved.json, planned {earlier}: files: 2 kept, 1 now Nothing can be run: the plan has changed since it was approved. Plan the restore again. Cancel ‹ Back",
        "kept" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore The plan is as kept in approved.json, planned {earlier}: 2 files, 1 missing, 2 archived, 1 conflict. It restores notes.txt, photos of the backup snap-1 to /restore/out, in place, rename where a file is in the way. Restore even if the destination looks too small — a volume that compresses what it stores can hold more than the estimate 1 file would be open to more accounts than it was: its own permissions name accounts this machine does not know, so it takes the folder's, which give more. Nothing will be written unless you choose to restore anyway. Go back and choose another folder, or restore anyway. Restore anyway — I accept that these will be open to more accounts than they were Type restore to confirm Cancel ‹ Back Restore as planned",
        "kept, untimed, changed" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore The plan is no longer as kept in approved.json: missing now: notes.txt Nothing can be run: the plan has changed since it was approved. Plan the restore again. Cancel ‹ Back",
        "kept, all of it" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore The plan is as kept in approved.json: 1 file, 0 missing, 0 archived, 0 conflicts. It restores all of it of the backup snap-1 to where its files came from. Restore even if the destination looks too small — a volume that compresses what it stores can hold more than the estimate Type restore to confirm Cancel ‹ Back Restore as planned",
        "resume, planning" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restore what is left of Run run-1: the backup snap-1 of docs to /restore/out. Each file already holding the snapshot's content stays as it stands, and the rest are restored. A resume that will not fit is refused before anything is written. Planning the resume… Cancel ‹ Back Restore what is left",
        "resume" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restore what is left of Run run-1: the backup snap-1 of docs to /restore/out. Each file already holding the snapshot's content stays as it stands, and the rest are restored. A resume that will not fit is refused before anything is written. 1files 2already landed 42 Bto write 0missing objects 0conflicts Cancel ‹ Back Restore what is left",
        "resume, not planned" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore Restore what is left of Run run-1: the backup snap-1 of docs to /restore/out. Each file already holding the snapshot's content stays as it stands, and the rest are restored. A resume that will not fit is refused before anything is written. The resume was not planned; it is still measured before it writes anything. Restore even if the destination looks too small — a volume that compresses what it stores can hold more than the estimate Restore even where a folder would open a file to more accounts than it was — its own permissions name accounts this machine does not know Cancel ‹ Back Restore what is left",
        "resume, result, offer" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore failed 0files written 1failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — A resume restores what is left: each file already holding the snapshot's content stays as it stands. 1files 42 Bto write 0missing objects 0conflicts This backup is not proven at vault: the check under way there is of the backup of {earlier}, 1 of 3 blobs proven; the newest backup proven there is the backup of {earlier}. It restores as any backup does, each file checked as it is written. Restore what is left Close",
        "resume, result, offer, uncounted" => "Restore 1. Unlock ✓ 2. Source ✓ 3. Date ✓ 4. Files ✓ 5. Target ✓ 6. Restore ◐ Restore failed 0files written 1failures 0kept beside 0moved aside Written on the service's machine to /restore/out. Receipt: — A resume restores what is left: each file already holding the snapshot's content stays as it stands. 1files 42 Bto write 0missing objects 0conflicts This backup is not proven at vault: the check under way there is of the backup of {earlier}; no backup is proven there yet. It restores as any backup does, each file checked as it is written. Restore what is left Close",
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "a part the walk does not read"),
    };
}
