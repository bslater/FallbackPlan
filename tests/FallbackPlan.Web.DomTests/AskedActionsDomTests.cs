using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static FallbackPlan.Web.DomTests.TextSpacingDomTests;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-first rule of NFR-UX-001's automated audit, WCAG 2.2's
/// consistent identification (3.2.4) and labels that say what they are for
/// (2.4.6), as they bear on an action the console asks about first: the
/// control that opens the asking, the asking's title and the control that
/// does the action name it by one word (ADR-0036 Amendment 49). Every view,
/// filled with sets, snapshots, restores left unfinished, kept receipts,
/// pairings, an invite, a replica and a destination holding another
/// installation's backup, is walked as the installation's owner; every dialog
/// its controls open is read, and every one is either an asking
/// <see cref="AskedActions"/> lists or a dialog it says asks about no one
/// action. A snapshot's deletion is read on the screen its dry run moves to,
/// the restore wizard and its resume of a restore left unfinished on their
/// passphrase and plan screens, and an adoption on the screen that shows what
/// the backup recorded. A destination's and a set's removal, and the end of a
/// pairing, also say what was done and what was refused in their word. The check is shown to find an opener, a title
/// and a doer that name an action another way, an asking it does not list
/// and a place it did not read. Whether the word is the right one is left for
/// the manual audit. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class AskedActionsDomTests
{
    private const string ArchivePassphrase = "Harbour-Kestrel-19-Vault-Door";

    private const string Refusal = "not now (fake)";

    [TestMethod]
    public async Task EveryActionAskedFirst_IsNamedByOneWord_FromWhatOpensTheAskingToWhatDoesIt()
    {
        var archive = Archive();
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Asked(Service(NowMs), archive));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var seen = new List<(string Action, string Place, string Name)>();
        var unlisted = new List<string>();
        foreach (var view in Views)
        {
            await CloseAsync(page);
            await ShowAsync(page, view);
            var count = await SettledCountAsync(page, $"#view-{view} [data-action]");
            for (var index = 0; index < count; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                var action = await page.Locator($"#view-{view} [data-action]").Nth(index).GetAttributeAsync("data-action") ?? "";
                if (AskedActions.NotAsking.ContainsKey(action) || action is "restore" or "resume-run")
                {
                    continue;
                }

                if (!AskedActions.Asks.TryGetValue(action, out var asking))
                {
                    unlisted.Add($"{view}: {action} opens '{await TitleAsync(page)}'");
                    continue;
                }

                seen.Add((action, "title", await TitleAsync(page)));
                seen.AddRange(await DoersAsync(page, action, asking));
            }

            await CloseAsync(page);
            seen.AddRange(await OpenersAsync(page));
        }

        await CloseAsync(page);
        await RestoreWizardWalk.WalkAsync(page, async screen =>
        {
            if (screen == "passphrase")
            {
                seen.Add(("restore", "title", await TitleAsync(page)));
            }
            else if (screen == "plan")
            {
                seen.AddRange(await DoersAsync(page, "restore", AskedActions.Asks["restore"]));
            }
        });

        await CloseAsync(page);
        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"resume-run\"]").First.ClickAsync();
        seen.Add(("resume-run", "title", await TitleAsync(page)));
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        seen.AddRange(await DoersAsync(page, "resume-run", AskedActions.Asks["resume-run"]));

        await CloseAsync(page);
        await ShowAsync(page, "config");
        await page.Locator("#view-config [data-action=\"dest-discover\"]").First.ClickAsync();
        await Expect(page.Locator("#dialog [data-action=\"dest-adopt\"]")).ToBeVisibleAsync();
        seen.AddRange(await OpenersAsync(page));
        await page.Locator("#dialog [data-action=\"dest-adopt\"]").First.ClickAsync();
        seen.Add(("dest-adopt", "title", await TitleAsync(page)));
        await page.FillAsync("#adopt-passphrase", ArchivePassphrase);
        await page.CheckAsync("#adopt-ack");
        await page.ClickAsync("[data-action=\"dest-adopt-go\"]");
        seen.AddRange(await DoersAsync(page, "dest-adopt", AskedActions.Asks["dest-adopt"]));

        Assert.IsEmpty(unlisted, string.Join(Environment.NewLine, unlisted));
        var unalike = AskedActions.Unalike(seen);
        Assert.IsEmpty(unalike, string.Join(Environment.NewLine, unalike));
    }

    [TestMethod]
    [DataRow("cfg-delete-dest", DisplayName = "a destination's removal")]
    [DataRow("cfg-delete-set", DisplayName = "a set's removal")]
    [DataRow("unpair-open", DisplayName = "the end of a pairing")]
    public async Task WhatWasDone_AndWhatWasRefused_IsSaidInTheWordItWasAskedIn(string action)
    {
        var refuse = false;
        await using var harness = await DomHarness.StartAsync();
        var service = Service(NowMs);
        harness.Clients.Client.Respond = command => command switch
        {
            DeleteDestinationCommand or DeleteBackupSetCommand or UnpairCommand => refuse
                ? new ServiceError(ServiceErrorReason.Refused, Refusal)
                : new ConfigurationChangeResult(["done (fake)"]),
            _ => service(command),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        var asking = AskedActions.Asks[action];

        await DoAsync(page, action, asking);
        await Expect(page.Locator("#dialog-title")).ToHaveTextAsync(asking.Said, new() { IgnoreCase = true });

        refuse = true;
        await CloseAsync(page);
        await DoAsync(page, action, asking);
        await Expect(page.Locator("#toasts > *").Filter(new() { HasText = Refusal }).Last).ToContainTextAsync(asking.Said, new() { IgnoreCase = true });
    }

    [TestMethod]
    public void TheCheck_FindsAPlaceNamedAnotherWay_AnAskingItDoesNotList_AndAPlaceNotRead()
    {
        var alike = AskedActions.Asks
            .SelectMany(asked => AskedActions.Places.Select(place => (asked.Key, place, $"{asked.Value.Word}…")))
            .ToList();
        Assert.IsEmpty(AskedActions.Unalike(alike), "every place named by its action's word");

        var unalike = alike
            .Select(read => read is ("cfg-delete-dest", "opener", _) ? (read.Key, read.place, "Delete…") : read)
            .Where(read => read is not ("unpair-open", "doer", _))
            .Append(("forget-everything", "title", "Forget everything"))
            .ToList();

        Assert.AreEqual(
            string.Join(" | ",
                "cfg-delete-dest: its opener is named 'Delete…', which does not say Remove",
                "forget-everything: an asking the rule does not list, its title named 'Forget everything'",
                "unpair-open: its doer was not read"),
            string.Join(" | ", AskedActions.Unalike(unalike).Order(StringComparer.Ordinal)));
    }

    /// <summary>
    /// The opener of every asking the page offers outside a dialog, or inside
    /// the one open, by the name Chromium gives it.
    /// </summary>
    private static async Task<IEnumerable<(string, string, string)>> OpenersAsync(IPage page) =>
        (await ConsistentIdentification.NamedAsync(page))
            .Where(named => AskedActions.Asks.ContainsKey(named.Action))
            .Select(named => (named.Action, "opener", named.Name));

    /// <summary>
    /// The control that does <paramref name="asking"/>, once the open dialog
    /// shows it, by the name Chromium gives it; nothing when the dialog never
    /// shows it.
    /// </summary>
    private static async Task<IEnumerable<(string, string, string)>> DoersAsync(IPage page, string action, Asking asking)
    {
        try
        {
            await Expect(page.Locator($"#dialog [data-action=\"{asking.Doer}\"]").First).ToBeVisibleAsync(new() { Timeout = 15_000 });
        }
        catch (PlaywrightException)
        {
            return [];
        }

        return (await ConsistentIdentification.NamedAsync(page))
            .Where(named => named.Action == asking.Doer)
            .Select(named => (action, "doer", named.Name));
    }

    /// <summary>
    /// How many elements match once two readings agree: a view's cards can
    /// arrive after the control <see cref="ShowAsync"/> waits for.
    /// </summary>
    private static async Task<int> SettledCountAsync(IPage page, string selector)
    {
        var count = -1;
        for (var reading = 0; reading < 20; reading++)
        {
            await page.WaitForTimeoutAsync(300);
            var now = await page.Locator(selector).CountAsync();
            if (now == count)
            {
                return now;
            }

            count = now;
        }

        return count;
    }

    private static async Task<string> TitleAsync(IPage page)
    {
        await Expect(page.Locator("#dialog-title")).ToBeVisibleAsync();
        return Words(await page.Locator("#dialog-title").TextContentAsync());
    }

    private static string Words(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Opens <paramref name="action"/>'s asking from the configuration view,
    /// types the word it asks for where it asks for one, and presses the
    /// control that does it.
    /// </summary>
    private static async Task DoAsync(IPage page, string action, Asking asking)
    {
        await ShowAsync(page, "config");
        await page.Locator($"#view-config [data-action=\"{action}\"]").First.ClickAsync();
        var typed = page.Locator("#dialog #confirm-word");
        if (await typed.CountAsync() > 0)
        {
            await typed.FillAsync(await typed.GetAttributeAsync("data-word") ?? "");
        }

        await page.Locator($"#dialog [data-action=\"{asking.Doer}\"]").ClickAsync();
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
    }

    /// <summary>
    /// <paramref name="service"/>, filled so that every asking the views
    /// offer is offered: no backup under way, so a full one can be asked
    /// for; two restores left unfinished and two receipts kept, each with a
    /// way to let all go; an invite not yet taken; a snapshot's deletion
    /// answered by its dry run; and a destination holding
    /// <paramref name="archive"/>, which the passphrase opens.
    /// </summary>
    private static Func<ServiceCommand, ServiceResult> Asked(Func<ServiceCommand, ServiceResult> service, DiscoveredArchiveDescriptor archive)
    {
        var now = NowMs;
        return command => command switch
        {
            ListJobsCommand => new JobsResult(
                [new JobDescriptor("job-0", Wire.SetId, JobState.Complete, now - 3_600_000, now - 3_500_000, null, null)]),
            ListRestoreRunsCommand => new RestoreRunsResult(
                [
                    new RestoreRunDescriptor("0123456789abcdef", "snap-1", "docs", "/restore/out", now - 3_600_000, Existing: "rename"),
                    new RestoreRunDescriptor("fedcba9876543210", "snap-2", "docs", "/restore/again", now - 7_200_000, Existing: "rename"),
                ]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
                [
                    new RestoreReceiptDescriptor("00112233445566ff", "complete", now, "snap-2", "/srv/restored", 3, 0, 0, 0, 0, Set: "docs"),
                    new RestoreReceiptDescriptor("ffeeddccbbaa9988", "complete", now, "snap-1", "/srv/restored", 1, 0, 0, 0, 0, Set: "docs"),
                ],
                Total: 2),
            ListPairingInvitesCommand => new PairingInvitesResult(
                [new PairingInviteDescriptor("inv-1", "laptop", "stores-here", now + 3_600_000, null)]),
            DeleteSnapshotsCommand { Apply: false } preview => new DeleteSnapshotsResult(
                preview.SetId, Applied: false,
                [.. preview.SnapshotIds.Select(id => new SnapshotDeletionOutcome(id, "would-delete", ["vault"]))],
                ["docs: the snapshot would be deleted from vault (fake)"]),
            PlanResumeRestoreCommand => new RestorePlanResult(
                2, 42, [], WriteBytes: 21, Space: [new RestoreSpaceDescriptor("/restore/out", 8_192, 1L << 30, false)], Landed: 1),
            DiscoverArchivesCommand discover => new ArchivesDiscoveredResult(discover.DestinationName, [archive], []),
            PreviewAdoptionCommand => new AdoptionPreviewResult(
                "vault", archive.RepositoryId, Wire.SetId, "docs",
                [new RecoveredRootDescriptor("/old/documents", "documents", Resolves: false)],
                "every 1h", [], ["**/*.tmp"], new RetentionPolicyDescriptor(KeepDaily: 7), 3,
                new string('5', 32), 1_700_000_000_000, AlreadyAdopted: false, Confirmation: new string('9', 64),
                Lines: ["Recorded root folder '/old/documents' is not on this machine."]),
            _ => service(command),
        };
    }

    /// <summary>
    /// A backup another installation left at a destination, written under
    /// <see cref="ArchivePassphrase"/>: the console proves the passphrase against
    /// its salt and sealing key before it asks the service anything.
    /// </summary>
    private static DiscoveredArchiveDescriptor Archive()
    {
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        using var passphrase = Passphrase.Create(ArchivePassphrase);
        using var authority = WriteOnlyDerivation.Derive(passphrase, parameters, salt, KdfValidationMode.OpenRepository);
        return new DiscoveredArchiveDescriptor(
            new string('c', 32), 2, 1_700_000_000_000, "fallbackplan-agent/0.1", Convert.ToHexStringLower(salt),
            parameters.MemoryKiB, parameters.Iterations, parameters.Parallelism,
            Convert.ToHexStringLower(authority.Credential.SealingPublicKey),
            SnapshotObjects: 3, HighestPublicationSequence: 12, OwnedBySet: null, SameInstallation: false);
    }
}
