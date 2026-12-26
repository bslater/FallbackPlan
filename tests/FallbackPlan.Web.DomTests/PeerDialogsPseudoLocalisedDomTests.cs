using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The peers' dialogs read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 14): a browser asking for <c>qps-ploc</c> issues an
/// invite, shown with the address to pair against and with the warning that
/// stands in for one; copies its code, and is refused the clipboard; revokes an
/// invite the page lists and one it does not; pairs with a remote service,
/// granted a quota and none; ends a pairing; re-points a replica, to a device
/// that stores here and where none does; and acknowledges a claim, from the
/// replica's row and for a replica whose owner has no name here; each dialog
/// checked, refused and done. No word is cut short and none is English the page
/// wrote. What the service says is its own; an invite's code and id, a peer's
/// name and fingerprint, an address, a port, a replica's id, a role as the
/// configuration spells it, a size and a date are as they came, and so is each
/// word a person types to confirm, which the page checks as it spells it. Each
/// dialog, its reports and each toast it raises are read in the words'
/// language, the language the page is declared in (ADR-0237 Amendment 26), and
/// nothing inside them marks itself. A browser naming no language reads the
/// same parts in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class PeerDialogsPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each choice in a list apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const choice of shown.querySelectorAll("option")) choice.textContent = ` ${choice.textContent} `;
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    private const string Anna = "a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1";

    private const string Nas = "b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2";

    private const string Lab = "c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3";

    private const string Gone = "d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4";

    private const string Kept = "e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5";

    private const string Orphan = "f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6f6";

    private const string Claimed = "a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7";

    private const string Code = "abcd-efgh-ijkl-mnop-qrst-uvwx-yzab-cdef-gh";

    private const string Endpoint = "0.0.0.0:9420";

    private const string NoBinding = "the remote binding is off";

    private const string Refusal = "the service is read-only now";

    private const string Ended = "pairing with anna ended; its grant is tombstoned";

    private const string Repointed = "replica re-pointed to lab";

    private const string Acknowledged = "claim acknowledged for anna";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Code, NoBinding, Refusal, Ended, Repointed, Acknowledged, Endpoint, "invite-1", "invite-9", "anna", "nas", "lab", "far",
        "re-point", "acknowledge", "stores-here", "stores-for-us", "both", "203.0.113.7", "vault.example", "192.168.1.20:9420",
        "xxxx-xxxx-xxxx-xxxx-xxxx-xxxx-xxxx-xxxx-xx", "GiB", "MiB", "KiB",
        Anna[..12], Anna[..10], Lab[..12], Gone[..10], Kept[..12], Orphan[..12], Claimed[..12], Claimed[..10],
    ];

    /// <summary>How the fake service answers, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool Refuses { get; set; }

        public bool NoEndpoint { get; set; }

        public bool Quota { get; set; }

        public bool FewPeers { get; set; }
    }

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand => new DestinationsResult([]),
        ListPairingsCommand => new PairingsResult(service.FewPeers
            ? [new PairingDescriptor(Anna, "anna", "stores-here", now), new PairingDescriptor(Nas, "nas", "stores-for-us", now)]
            : [new PairingDescriptor(Anna, "anna", "stores-here", now), new PairingDescriptor(Nas, "nas", "stores-for-us", now),
               new PairingDescriptor(Lab, "lab", "both", now)]),
        ListPairingInvitesCommand => new PairingInvitesResult([new PairingInviteDescriptor("invite-1", "far", "stores-here", now + 86_400_000, null)]),
        ListReplicaAttributionsCommand => new ReplicaAttributionsResult(
        [
            new ReplicaAttributionDescriptor(Kept, Anna, "anna", Claimable: false),
            new ReplicaAttributionDescriptor(Orphan, Gone, null, Claimable: false),
            new ReplicaAttributionDescriptor(Claimed, Anna, "anna", Claimable: true, ClaimAwaitingAcknowledgement: true),
        ]),
        _ when service.Refuses && command is CreatePairingInviteCommand or RevokePairingInviteCommand or PairWithInviteCommand
            or UnpairCommand or ReattributeReplicaCommand or AcknowledgeReplicaClaimCommand => new ServiceError(ServiceErrorReason.Refused, Refusal),
        CreatePairingInviteCommand => new PairingInviteResult(Code, "invite-2", now + 86_400_000,
            service.NoEndpoint ? null : Endpoint, service.NoEndpoint ? NoBinding : null),
        PairWithInviteCommand pair => new PairingCompletedResult(Lab, pair.Label, "stores-for-us", service.Quota ? 5UL * 1024 * 1024 * 1024 : null),
        UnpairCommand => new ConfigurationChangeResult([Ended]),
        ReattributeReplicaCommand => new ConfigurationChangeResult([Repointed]),
        AcknowledgeReplicaClaimCommand => new ConfigurationChangeResult([Acknowledged]),
        _ => new AcknowledgedResult(),
    };

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("#view-config [data-action=\"unpair-open\"]")).ToHaveCountAsync(3);
        await Expect(page.Locator("#view-config [data-action=\"reattribute-open\"]")).ToHaveCountAsync(2);
        return page;
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Asks for a control the page does not draw just now, as a stale listing or a notice would.</summary>
    private static async Task AskAsync(IPage page, string action, string name, string value)
    {
        await page.EvaluateAsync(
            "([action, name, value]) => { const ask = document.createElement('button'); ask.dataset.action = action;"
            + " ask.setAttribute(`data-${name}`, value); document.body.append(ask); ask.click(); ask.remove(); }",
            new[] { action, name, value });
    }

    /// <summary>Each toast on show, its words and its Dismiss, each let go once read.</summary>
    private static async Task<List<string>> ToastsAsync(IPage page, bool pseudo, int count = 1)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(count);
        var said = new List<string>();
        for (var at = 0; at < count; at++)
        {
            var toast = shown.Nth(at);
            if (pseudo) Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(toast), ignoreCase: true, CultureInfo.InvariantCulture);
            else Assert.IsNull(await toast.GetAttributeAsync("lang"));
            await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
            said.Add(await toast.TextContentAsync() ?? "");
        }
        while (await shown.CountAsync() > 0) await shown.First.Locator(".toast-dismiss").ClickAsync();
        return said;
    }

    /// <summary>Walks every dialog, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo,
        Func<string, string, Task> read)
    {
        var said = new List<string>();

        await page.ClickAsync("[data-action=\"invite-open\"]");
        await read("invite", "#invite-editor");
        await page.ClickAsync("[data-action=\"invite-create\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        await page.FillAsync("#inv-label", "far");
        await page.FillAsync("#inv-quota", "2");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"invite-create\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"invite-create\"]");
        await read("invite issued", "#invite-issued");
        await page.EvaluateAsync("() => { navigator.clipboard.writeText = () => Promise.resolve(); }");
        await page.ClickAsync("[data-action=\"invite-copy\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        await page.EvaluateAsync("() => { navigator.clipboard.writeText = () => Promise.reject(new Error('refused')); }");
        await page.ClickAsync("[data-action=\"invite-copy\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        await CloseAsync(page);
        service.NoEndpoint = true;
        await page.ClickAsync("[data-action=\"invite-open\"]");
        await page.FillAsync("#inv-label", "far");
        await page.ClickAsync("[data-action=\"invite-create\"]");
        await read("invite issued, no binding", "#invite-issued");
        await CloseAsync(page);
        service.NoEndpoint = false;

        await page.ClickAsync("[data-action=\"invite-revoke\"][data-id=\"invite-1\"]");
        await read("revoke", "#invite-revoke");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"invite-revoke-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"invite-revoke-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        await AskAsync(page, "invite-revoke", "id", "invite-9");
        await read("revoke, not listed", "#invite-revoke");
        await CloseAsync(page);

        await page.ClickAsync("[data-action=\"pair-open\"]");
        await read("pair", "#pair-editor");
        await page.ClickAsync("[data-action=\"pair-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        await page.FillAsync("#pair-code", Code);
        await page.FillAsync("#pair-host", "203.0.113.7");
        await page.FillAsync("#pair-port", "9420");
        await page.FillAsync("#pair-label", "lab");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"pair-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"pair-go\"]");
        await read("paired", "#pair-done");
        await CloseAsync(page);
        service.Quota = true;
        await page.ClickAsync("[data-action=\"pair-open\"]");
        await page.FillAsync("#pair-code", Code);
        await page.FillAsync("#pair-host", "203.0.113.7");
        await page.FillAsync("#pair-port", "9420");
        await page.FillAsync("#pair-label", "lab");
        await page.ClickAsync("[data-action=\"pair-go\"]");
        await read("paired, a quota", "#pair-done");
        service.Quota = false;
        await page.ClickAsync("[data-action=\"pair-add-dest\"]");
        await Expect(page.Locator("#dest-editor")).ToBeVisibleAsync();
        await CloseAsync(page);

        await page.ClickAsync("[data-action=\"unpair-open\"][data-label=\"anna\"]");
        await read("unpair", "#unpair-editor");
        await page.FillAsync("#confirm-word", "anna");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"unpair-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"unpair-go\"]");
        await read("unpaired", "#report");
        await CloseAsync(page);

        await page.ClickAsync($"[data-action=\"reattribute-open\"][data-repository=\"{Kept}\"]");
        await read("re-point", "#reattribute-editor");
        await CloseAsync(page);
        await page.ClickAsync($"[data-action=\"reattribute-open\"][data-repository=\"{Orphan}\"]");
        await read("re-point, no label", "#reattribute-editor");
        await page.FillAsync("#confirm-word", "re-point");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"reattribute-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"reattribute-go\"]");
        await read("re-pointed", "#report");
        await CloseAsync(page);

        await page.ClickAsync($"[data-action=\"claim-ack-open\"][data-repository=\"{Claimed}\"]");
        await read("acknowledge", "#claim-ack");
        await page.FillAsync("#confirm-word", "acknowledge");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"claim-ack-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"claim-ack-go\"]");
        await read("acknowledged", "#report");
        await CloseAsync(page);
        await AskAsync(page, "claim-ack-open", "repository", Orphan);
        await read("acknowledge, its owner unnamed", "#claim-ack");
        await CloseAsync(page);

        service.FewPeers = true;
        await page.ReloadAsync();
        await Expect(page.Locator("#view-config [data-action=\"unpair-open\"]")).ToHaveCountAsync(2);
        await page.ClickAsync($"[data-action=\"reattribute-open\"][data-repository=\"{Kept}\"]");
        await read("re-point, none stores here", "#reattribute-editor");
        await CloseAsync(page);
        service.FewPeers = false;
        return said;
    }

    [TestMethod]
    public async Task ThePeersDialogs_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness);
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            await Expect(page.Locator(selector)).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator(selector)), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(page.Locator($"{selector} [lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-peer-dialogs-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task ThePeersDialogs_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);
        var expires = await page.EvaluateAsync<string>(
            """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""", (double)(now + 86_400_000));

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            switch (part)
            {
                case "invite":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Invite a peer");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Issuing the invite is your approval: you choose now what the redeeming machine will be to this one. "
                        + "Read the code to the other operator over a call — it is spoken once, never sent.");
                    await Expect(region.Locator(".dlg-sub b")).ToHaveTextAsync("your approval");
                    await Expect(region.Locator("label[for=\"inv-label\"]")).ToHaveTextAsync("What to call them here");
                    await Expect(region.Locator("#inv-label")).ToHaveAttributeAsync("placeholder", "anna's laptop");
                    await Expect(region.Locator("#inv-role-said")).ToHaveTextAsync("Their role");
                    await Expect(region.Locator(".radio-row label")).ToHaveTextAsync(
                        ["they back up to this machine", "this machine backs up to them", "both ways"]);
                    await Expect(region.Locator("label:has(#inv-quota)")).ToHaveTextAsync("quota (GiB, blank = none)");
                    await Expect(region.Locator("label:has(#inv-ttl)")).ToHaveTextAsync("valid for (hours)");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Issue invite"]);
                    break;
                case "invite issued":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Invite issued");
                    await Expect(region.Locator(".dlg-sub").First).ToHaveTextAsync(
                        "Read this to the other operator. It is shown once — the service keeps only what it needs to recognise it, "
                        + "not the code itself.");
                    await Expect(region.Locator(".dlg-sub b").First).ToHaveTextAsync("once");
                    await Expect(region.Locator("#invite-code")).ToHaveTextAsync(Code);
                    await Expect(region.Locator("[data-action=\"invite-copy\"]")).ToHaveTextAsync("⧉ Copy code");
                    await Expect(region.Locator(".dlg-sub").Last).ToHaveTextAsync(
                        $"They should pair against {Endpoint} (use this machine's reachable address with that port). Expires {expires}.");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync("Close");
                    break;
                case "invite issued, no binding":
                    await Expect(region.Locator(".dlg-sub").Last).ToHaveTextAsync($"Expires {expires}.");
                    await Expect(region.Locator(".warnings li")).ToHaveTextAsync(NoBinding);
                    break;
                case "revoke":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Revoke the invite");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "The invite for far stops working: its code will no longer pair with this service. Nothing brings it back; "
                        + "pairing them later takes a new invite and a new code.");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Revoke the invite"]);
                    break;
                case "revoke, not listed":
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "The invite invite-9 stops working: its code will no longer pair with this service. Nothing brings it back; "
                        + "pairing them later takes a new invite and a new code.");
                    await Expect(region.Locator(".dlg-sub .mono")).ToHaveTextAsync("invite-9");
                    break;
                case "pair":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Pair with a remote service");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Entering the code is your approval. This service dials theirs, both prove they hold the invite, and each pins "
                        + "the other's key — the code is spent the moment it works.");
                    await Expect(region.Locator("label[for=\"pair-code\"]")).ToHaveTextAsync("Invite code — as the other operator read it");
                    await Expect(region.Locator("label[for=\"pair-host\"]")).ToHaveTextAsync("Their address — an IP address or host name");
                    await Expect(region.Locator("#pair-host")).ToHaveAttributeAsync("placeholder", "203.0.113.7 or vault.example");
                    await Expect(region.Locator("label[for=\"pair-port\"]")).ToHaveTextAsync("Port");
                    await Expect(region.Locator("label[for=\"pair-label\"]")).ToHaveTextAsync("What to call them here");
                    await Expect(region.Locator("#pair-label")).ToHaveAttributeAsync("placeholder", "the vault");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Pair"]);
                    break;
                case "paired":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("✔ Paired");
                    await Expect(region.Locator(".dlg-sub").First).ToHaveTextAsync(
                        $"lab is pinned as {Lab}. They recorded this machine as stores-for-us.");
                    await Expect(region.Locator(".dlg-sub").Last).ToHaveTextAsync(
                        "To back up to them, add them as a destination and reference it from a set.");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Close", "Add as destination"]);
                    break;
                case "paired, a quota":
                    await Expect(region.Locator(".dlg-sub").First).ToHaveTextAsync(
                        $"lab is pinned as {Lab}. They recorded this machine as stores-for-us with a 5.0 GiB quota.");
                    break;
                case "unpair":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("End the pairing with 'anna'");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "The peer is told while the pairing still authenticates the session, then the grant is revoked here with a "
                        + "tombstone — its next dial reads 'revoked', never 'never paired'. Nothing is deleted anywhere: what it stores "
                        + "for you, and what you store for it, stays put. A destination that references this peer must be removed first "
                        + "— the service refuses otherwise.");
                    await Expect(region.Locator("label[for=\"unpair-endpoint\"]")).ToHaveTextAsync(
                        "Peer address for the announcement — host:port, optional");
                    await Expect(region.Locator(".check-row")).ToHaveTextAsync("Tell the peer now — otherwise it learns at its next dial");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type anna to confirm");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "End the pairing"]);
                    break;
                case "re-point":
                    await Expect(region.Locator("h3")).ToHaveTextAsync($"Re-point replica {Kept[..12]}…");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "This replica was recorded before its owner published a claim key, so the passphrase alone cannot claim it "
                        + "back: the machine it belonged to is gone, and only you can say which paired device is that owner's rebuilt "
                        + "one. From then on the old identity's offers and retrievals for it are refused, and the new device reads it "
                        + "under its own pairing. Nothing at rest changes.");
                    await Expect(region.Locator("p.sub")).ToHaveTextAsync($"Currently attributed to anna {Anna[..10]}…");
                    await Expect(region.Locator("label[for=\"reattribute-to\"]")).ToHaveTextAsync("Now belongs to");
                    await Expect(region.Locator("#reattribute-to option")).ToHaveTextAsync($"lab — {Lab[..12]}…");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type re-point to confirm");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Re-point the replica"]);
                    break;
                case "re-point, none stores here":
                    await Expect(region.Locator("p.sub").Last).ToHaveTextAsync(
                        "No other paired device stores here. Pair the rebuilt machine first — as one that stores here — then re-point.");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync("Cancel");
                    break;
                case "acknowledge":
                    await Expect(region.Locator("h3")).ToHaveTextAsync($"Acknowledge the claim on replica {Claimed[..12]}…");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "A paired device proved it holds this replica's owner's passphrase and claimed it. It can read the replica "
                        + "already; until you acknowledge the claim, it cannot delete anything from it. Acknowledging lets it instruct "
                        + "deletions like any owner, still held to its pairing's retention floor. Acknowledge only if you know the claim "
                        + "is the owner's own — their rebuilt machine, say. If you were not expecting one, the passphrase may be in the "
                        + "wrong hands: cancel, leave the claim unacknowledged, and end the pairing with the claimant.");
                    await Expect(region.Locator("p.sub")).ToHaveTextAsync("Claimed by anna");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type acknowledge to confirm");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Acknowledge the claim"]);
                    break;
                case "acknowledge, its owner unnamed":
                    await Expect(region.Locator("p.sub")).ToHaveTextAsync($"Claimed by {Gone[..10]}…");
                    break;
                case "unpaired":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Pairing ended");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Ended);
                    break;
                case "re-pointed":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Replica re-pointed");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Repointed);
                    break;
                case "acknowledged":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Claim acknowledged");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Acknowledged);
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                "Name the peer this invite is for.Dismiss",
                $"The service refused the invite: {Refusal}Dismiss",
                "Code copied.Dismiss",
                "The browser refused the clipboard — select the code and copy it by hand.Dismiss",
                $"Revoke refused: {Refusal}Dismiss",
                "Invite revoked.Dismiss",
                "The code, the address and the port are all needed.Dismiss",
                $"Pairing failed: {Refusal}Dismiss",
                $"The service refused to end the pairing: {Refusal}Dismiss",
                $"The service refused to re-point the replica: {Refusal}Dismiss",
                $"The service refused to acknowledge the claim: {Refusal}Dismiss",
            },
            await WalkAsync(page, service, pseudo: false, ReadAsync));
    }
}
