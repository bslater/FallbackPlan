using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The restore wizard walked from the snapshots view to its result, for the
/// rules of NFR-UX-001's automated audit to judge at every screen it shows
/// (ADR-0036 Amendment 46).
/// </summary>
/// <remarks>
/// The screens are the passphrase, the source, the date, the files, the
/// target, the plan and the result. At the files the walk opens a folder and
/// ticks a file in it and one beside it. At the plan it ticks the
/// acknowledgement a plan that opens files to more accounts asks for, and
/// types the word that confirms the plan, so each screen is judged as a
/// person leaves it. The service it is walked against answers the plan and
/// the run through <see cref="Answering"/>, with every part their screens
/// can draw.
/// </remarks>
internal static class RestoreWizardWalk
{
    /// <summary>The names the walk gives the wizard's screens, in the order it shows them.</summary>
    internal static readonly string[] Screens = ["passphrase", "source", "date", "files", "target", "plan", "result"];

    /// <summary>
    /// <paramref name="service"/>, answering a restore's plan and its run as
    /// <see cref="Plan"/> and <see cref="Result"/> do for <paramref name="tree"/>
    /// (<see cref="RestoreWizardTree.Short"/> when none is given).
    /// </summary>
    internal static Func<ServiceCommand, ServiceResult> Answering(
        Func<ServiceCommand, ServiceResult> service, RestoreWizardTree? tree = null)
    {
        var walked = tree ?? RestoreWizardTree.Short;
        return command => command switch
        {
            PlanRestoreCommand => Plan(walked),
            RunRestoreCommand => Result(walked),
            _ => service(command),
        };
    }

    /// <summary>
    /// A plan with every part the plan's screen draws: the files already in
    /// place, what it reads and from which other copy, the space it needs,
    /// objects missing and archived, files opened to more accounts, earlier
    /// versions, a destination where the backup is not proven, conflicts and
    /// what will not come back. It leaves room enough, so nothing is held
    /// back for space.
    /// </summary>
    internal static RestorePlanResult Plan(RestoreWizardTree tree) => new(
        Files: 3,
        Bytes: 8_192,
        MissingObjects: ["7f3a9c0e5d2b4a61"],
        Conflicts: 2,
        ConflictSample: [tree.Beside, tree.InFolderPath],
        Degradations: ["Owners will not be restored: the service cannot set them on this machine."],
        WriteBytes: 8_192,
        Space:
        [
            new RestoreSpaceDescriptor(tree.Output, 8_192, 1_073_741_824),
            new RestoreSpaceDescriptor(tree.Output + "/.fallbackplan-work", 4_096, null, Working: true),
        ],
        ReadBytes: 3_072,
        ArchivedObjects: [tree.InFolderPath],
        Landed: 1,
        OpenedWider: 1,
        EarlierVersions: [new EarlierVersionDescriptor(tree.Beside, "the cloud provider timed out")],
        NotProvenAt: new NotProvenAtDescriptor(tree.Destination, null),
        Blobs: 5,
        ReadFrom: [new RestoreCopyDescriptor(tree.Copy, 2, 1_024)]);

    /// <summary>
    /// A result with every part the result's screen draws for a run that
    /// finished in part: a failure, files kept beside and moved aside, a file
    /// read around to another copy, what did not come back, files found in
    /// place, resumed and restored as an earlier version, and what was read.
    /// </summary>
    internal static ApiRestoreResult Result(RestoreWizardTree tree) => new(
        Restored: 2,
        Failed: 1,
        OutputDirectory: tree.Output,
        Outcome: "partial",
        Degraded: 1,
        Displaced: 1,
        WrittenBeside: 1,
        ReceiptPath: tree.Output + "/restore-receipt.json",
        FailedSample: [tree.InFolderPath + ": held only in the store's archival tier"],
        ReadAround: 1,
        ReadAroundSample: [tree.InFolderPath],
        NotApplied: [tree.Beside + ": owner"],
        FoundInPlace: 1,
        ResumedWithin: 1,
        EarlierVersions: 1,
        EarlierVersionsSample: [tree.Beside + " — the cloud provider timed out"],
        ReadFrom: [new RestoreCopyDescriptor(tree.Copy, 2, 1_024)],
        ReadBytes: 3_072);

    /// <summary>
    /// Opens the restore wizard from the snapshots view and walks it to its
    /// result through <paramref name="tree"/> (<see cref="RestoreWizardTree.Short"/>
    /// when none is given), handing each screen's name to
    /// <paramref name="judge"/> while it is on show. Answers the names of the
    /// screens judged.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> WalkAsync(
        IPage page, Func<string, Task> judge, RestoreWizardTree? tree = null)
    {
        var walked = tree ?? RestoreWizardTree.Short;
        var judged = new List<string>();
        async Task JudgeAsync(string screen)
        {
            await judge(screen);
            judged.Add(screen);
        }

        await TextSpacingDomTests.ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"restore\"]").First.ClickAsync();
        await Expect(page.Locator("#rst-passphrase")).ToBeVisibleAsync();
        await JudgeAsync("passphrase");

        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await JudgeAsync("source");

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await JudgeAsync("date");

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.Locator("[data-action=\"rst-open\"]").And(page.Locator($"[data-path=\"{walked.Folder}\"]")).ClickAsync();
        await page.Locator("input[data-rst-mark]").And(page.Locator($"[data-rst-mark=\"{walked.InFolderPath}\"]")).CheckAsync();
        await page.Locator("input[data-rst-mark]").And(page.Locator($"[data-rst-mark=\"{walked.Beside}\"]")).CheckAsync();
        await JudgeAsync("files");

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.FillAsync("#rst-output", walked.Output);
        await JudgeAsync("target");

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-read-from")).ToBeVisibleAsync();
        await page.CheckAsync("#rst-ack-wider");
        await page.FillAsync("#confirm-word", "restore");
        await Expect(page.Locator("#rst-run-go")).ToBeEnabledAsync();
        await JudgeAsync("plan");

        await page.ClickAsync("#rst-run-go");
        await Expect(page.Locator("#dialog").GetByRole(AriaRole.Heading, new() { Name = "Restore partial", Exact = true })).ToBeVisibleAsync();
        await Expect(page.Locator("#rst-run-read-from")).ToBeVisibleAsync();
        await JudgeAsync("result");
        return judged;
    }
}

/// <summary>
/// What the restore wizard is walked through: the folder it opens and the
/// file it ticks there, the file beside the folder it ticks too, where it
/// restores to, the destination the plan says the backup is not proven at,
/// and the other copy the plan and run read from. The folder's listing and
/// the file beside it are the walked service's own.
/// </summary>
internal sealed record RestoreWizardTree(
    string Folder, string InFolder, string Beside, string Output, string Destination, string Copy)
{
    /// <summary>The tree the console's other walks show: a photos folder beside a file of notes.</summary>
    internal static readonly RestoreWizardTree Short = new("photos", "beach.jpg", "notes.txt", "/restore/out", "vault", "offsite");

    /// <summary>The path of the file ticked in the folder, as the wizard marks it.</summary>
    internal string InFolderPath => Folder + "/" + InFolder;
}
