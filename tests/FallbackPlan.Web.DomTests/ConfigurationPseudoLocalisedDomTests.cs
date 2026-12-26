using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The Configuration view read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 9): a browser asking for <c>qps-ploc</c> reads the view
/// with nothing configured, and with sets kept and not kept, scheduled and not,
/// counting rules; destinations of every kind, a defect in an address, an
/// object store with no key or credential, a lapsed signature and a failure
/// domain declared and derived; the service's own settings with a width not yet
/// running; pairings in their roles, the replicas stored here claimable and
/// not, one held awaiting acknowledgement, and invites pending, redeemed and
/// expired, with no word cut short and none the page wrote in English. An
/// address's defect is the service's; a schedule, a destination's kind and
/// address and a setting's value are the configuration's; a set's, a
/// destination's, a folder's, a device's and an invite's name and a fingerprint
/// are names; a date is the browser's own formatting. The view is read in the
/// words' language, the language the page is declared in (ADR-0237 Amendment
/// 26), and named by a word. A browser naming no language reads the same view
/// in English, a count of one in the singular, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ConfigurationPseudoLocalisedDomTests
{
    private const string Owner = "owner";

    /// <summary>The view as a person reads it: its words on show, each line apart from the next, and each name a control or region is given.</summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-config"); const shown = view.cloneNode(true);
          for (const end of shown.querySelectorAll("br")) end.replaceWith(" ");
          return [shown.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>A date as the browser formats it, which is the platform's to say.</summary>
    private const string WhenScript =
        """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""";

    private const string Defect = "the endpoint does not resolve";

    private static readonly string Laptop = new('1', 64);

    private static readonly string Nas = new('2', 64);

    private static readonly string Repository = new('3', 32);

    private static readonly string Held = new('4', 32);

    /// <summary>The names, spellings and words the view prints as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Owner, "vm", "docs", "photos", "vault", "offsite", "blobbox", "peer-b", "laptop", "nas",
        "/home/docs", "/home/photos", "/home/music", "/vault", "https://s3.example.test", "backups/fp", "acct", "cont/fp",
        "https://peer.example.test:8443", "daily 02:00", "local-path", "azure-blob", "s3", "peer",
        "22:00-06:00", "40 MiB/s", "25%", "256 MiB", "1 GiB", "0 B", Defect,
        "invite-1", "invite-2", "invite-3", "kitchen", "garage", "attic",
        Laptop[..12], Laptop[..10], Nas[..12], Nas[..10], Repository[..12], Held[..12], Laptop, Nas, Repository, Held,
    ];

    private static ServiceSettingsResult Settings() => new("22:00-06:00", "40 MiB/s", 3, 2, "25%", "256 MiB");

    private static BackupSetDescriptor[] Sets() =>
    [
        Wire.Set("docs") with
        {
            Root = "/home/docs", Schedule = "daily 02:00", IncludeRules = ["**/*.doc"], ExcludeRules = ["**/tmp", "**/*.bak"],
            Destinations = ["vault", "offsite"],
            Retention = new RetentionPolicyDescriptor(KeepDaily: 7, KeepWeekly: 4, KeepMonthly: 12, MinGenerations: 3, KeepDeletedDays: 30),
        },
        Wire.Set("photos", new string('b', 32)) with
        {
            Roots = [new BackupRootDescriptor("/home/photos"), new BackupRootDescriptor("/home/music")], ExcludeRules = ["**/cache"],
            Destinations = ["vault"],
        },
    ];

    private static DestinationDescriptor[] Destinations() =>
    [
        new("d1", "vault", "local-path", "/vault", null, null, FailureDomain: "independent"),
        new("d2", "offsite", "s3", null, null, "https://s3.example.test", AddressDefect: Defect, Bucket: "backups", Prefix: "fp",
            AccessKeyStored: false),
        new("d3", "blobbox", "azure-blob", null, null, null, FailureDomain: "same-site", Account: "acct", Container: "cont",
            Prefix: "fp", AccessKeyStored: false, AuthorisedBy: "sas", SignatureExpires: "2020-01-01T00:00:00Z"),
        new("d4", "peer-b", "peer", null, Laptop, "https://peer.example.test:8443", FailureDomain: "same-machine"),
    ];

    private static Func<ServiceCommand, ServiceResult> Answers(bool configured, ulong now) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner) with { SignedInRole = "Owner" },
        ListBackupSetsCommand => new BackupSetsResult(configured ? Sets() : []),
        ListDestinationsCommand => new DestinationsResult(configured ? Destinations() : []),
        ListPairingsCommand => new PairingsResult(configured
            ? [new PairingDescriptor(Laptop, "laptop", "stores-here", now - 86_400_000), new PairingDescriptor(Nas, "nas", "both", now - 3_600_000)]
            : []),
        ListPairingInvitesCommand => new PairingInvitesResult(configured
            ? [new PairingInviteDescriptor("invite-1", "kitchen", "stores-for-us", now + 86_400_000, null),
               new PairingInviteDescriptor("invite-2", "garage", "both", now + 86_400_000, Nas),
               new PairingInviteDescriptor("invite-3", "attic", "stores-here", now - 86_400_000, null)]
            : []),
        ListReplicaAttributionsCommand => new ReplicaAttributionsResult(configured
            ? [new ReplicaAttributionDescriptor(Repository, Laptop, "laptop", Claimable: true),
               new ReplicaAttributionDescriptor(Held, Nas, null, Claimable: false, ClaimAwaitingAcknowledgement: true)]
            : []),
        GetServiceSettingsCommand => configured ? Settings() : new ServiceSettingsResult(null, null, null, 2),
        _ => new AcknowledgedResult(),
    };

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("#svc-window")).ToBeVisibleAsync();
        return page;
    }

    [TestMethod]
    public async Task TheConfigurationView_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var configured = false;
        harness.Clients.Client.Respond = command => Answers(configured, now)(command);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var said = new List<(string Verb, string Line)>();

        var empty = await OpenAsync(context, harness);
        await Expect(empty.Locator("#view-config .card.empty")).ToHaveCountAsync(2);
        said.AddRange((await empty.EvaluateAsync<string[]>(ViewScript)).Select(line => ("empty", line)));

        configured = true;
        var full = await OpenAsync(context, harness);
        await Expect(full.Locator("#view-config tr:has([data-action=\"invite-revoke\"])")).ToHaveCountAsync(2);
        said.AddRange((await full.EvaluateAsync<string[]>(ViewScript)).Select(line => ("full", line)));
        var expires = await full.EvaluateAsync<string>(WhenScript, (double)(now + 86_400_000));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-configuration-nowhere"),
            [.. Supplied.OrderByDescending(name => name.Length), expires]);
        Assert.IsEmpty(english, string.Join(" | ", english));

        // A unit of the retention said in short is a letter, which the reading
        // does not take for a word; the chip holds nothing the page wrote.
        Assert.DoesNotMatchRegex(new System.Text.RegularExpressions.Regex("[A-Za-z]"),
            await full.Locator("#view-config .grid .card h3 .chip").First.TextContentAsync() ?? "");

        var view = full.Locator("#view-config");
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(view), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreNotEqual("Configuration", await view.GetAttributeAsync("aria-label"), "the view is named by a word");
        await Expect(view.Locator("[lang]")).ToHaveCountAsync(0);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(full), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheConfigurationView_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var configured = false;
        harness.Clients.Client.Respond = command => Answers(configured, now)(command);

        await using var context = await BrowserSession.NewContextAsync();

        var empty = await OpenAsync(context, harness);
        await Expect(empty.Locator("#view-config h2")).ToHaveTextAsync("Configuration");
        await Expect(empty.Locator("#view-config .view-sub")).ToHaveTextAsync(
            "Sets, destinations and pairings — edited through the service, validated before anything is saved. Removals never delete data, and they say so.");
        await Expect(empty.Locator("#view-config .card.empty")).ToHaveTextAsync([
            "🗂No backup sets yet.Declare a destination below first — every set needs at least one.",
            "📦No destinations declared. A local folder is the quickest start; a paired peer survives losing this machine.",
        ]);
        await Expect(empty.Locator("[data-action=\"cfg-add-set\"]")).ToHaveAttributeAsync("title", "Declare a destination first (FR-DEST-001)");
        await Expect(empty.Locator("[data-action=\"dest-add-peer\"]")).ToHaveAttributeAsync("title", "Pair with a peer first");

        configured = true;
        var page = await OpenAsync(context, harness);
        var expires = await page.EvaluateAsync<string>(WhenScript, (double)(now + 86_400_000));
        await Expect(page.Locator("#view-config")).ToHaveAttributeAsync("aria-label", "Configuration");
        await Expect(page.Locator("#view-config, #view-config [lang]")).ToHaveCountAsync(1);
        Assert.IsNull(await page.Locator("#view-config").GetAttributeAsync("lang"));

        await Expect(page.Locator("#view-config .cfg-head h3")).ToHaveTextAsync(
            ["Backup sets", "Destinations", "Service settings", "Pairings", "Replicas stored here", "Pairing invites"]);
        await Expect(page.Locator("#view-config .cfg-head").First.Locator("button")).ToHaveTextAsync("＋ Add backup set");
        await Expect(page.Locator("#view-config .cfg-head").Nth(1).Locator("button")).ToHaveTextAsync([
            "＋ Local folder", "＋ Peer destination", "＋ S3-compatible storage", "＋ Azure Blob container", "✉ Invite a peer", "🔗 Pair with a remote service",
        ]);

        var docs = page.Locator("#view-config .grid .card").First;
        await Expect(docs.Locator("h3")).ToHaveTextAsync("docs retention 7d/4w/12m/≥3/30d deleted");
        await Expect(docs.Locator("p.sub").Nth(1)).ToHaveTextAsync("runs daily 02:00 · 1 include rule · 2 exclude rules");
        await Expect(docs.Locator(".chip [role=img]").First).ToHaveAttributeAsync("aria-label", "to");
        await Expect(docs.Locator(".actions-row button")).ToHaveTextAsync(["Edit", "Write-only…", "Remove…"]);
        var photos = page.Locator("#view-config .grid .card").Nth(1);
        await Expect(photos.Locator("h3")).ToHaveTextAsync("photos keeps everything");
        await Expect(photos.Locator("p.sub").Nth(1)).ToHaveTextAsync("manual only · 1 exclude rule");

        await Expect(page.Locator("#view-config table").First.Locator("th")).ToHaveTextAsync(["Name", "Kind", "Address", "Failure domain", ""]);
        await Expect(page.Locator("#view-config table").First.Locator("th").Last).ToHaveAttributeAsync("aria-label", "Actions");
        var rows = page.Locator("#view-config table").First.Locator("tbody tr");
        await Expect(rows.Nth(0).Locator("td").Nth(3)).ToHaveTextAsync("independent");
        await Expect(rows.Nth(0).Locator("td").Last.Locator("button")).ToHaveTextAsync(["Edit", "Find backups…", "Remove…"]);
        await Expect(rows.Nth(1).Locator("td").First).ToHaveTextAsync(
            $"offsite ⚠ address defect {Defect} ⚠ no access key nothing is sent until one is stored");
        await Expect(rows.Nth(1).Locator("td").Nth(3)).ToHaveTextAsync("derived");
        await Expect(rows.Nth(2).Locator("td").First).ToHaveTextAsync(
            "blobbox ⚠ no credential nothing is sent until one is stored ⚠ signature expired nothing is sent until a new one is stored");
        await Expect(rows.Nth(2).Locator("td").Nth(3)).ToHaveTextAsync("same-site");
        await Expect(rows.Nth(3).Locator("td").Nth(3)).ToHaveTextAsync("same-machine");
        await Expect(rows.Nth(3).Locator("td").Last.Locator("button")).ToHaveTextAsync(["Edit", "Remove…"]);

        await Expect(page.Locator("#svc-window").Locator("..")).ToContainTextAsync("background window (two times, e.g. 22:00-06:00; blank = any hour)");
        await Expect(page.Locator("#svc-window")).ToHaveAttributeAsync("placeholder", "any hour — e.g. 22:00-06:00");
        await Expect(page.Locator("#svc-read-limit").Locator("..")).ToContainTextAsync("background read limit (a rate, e.g. 40 MiB/s; blank = unlimited)");
        await Expect(page.Locator("#svc-read-limit")).ToHaveAttributeAsync("placeholder", "unlimited — e.g. 40 MiB/s");
        await Expect(page.Locator("#svc-max-backups").Locator("..")).ToContainTextAsync("max concurrent backups (a whole number; blank = 2)");
        await Expect(page.Locator("#svc-cpu-limit").Locator("..")).ToContainTextAsync(
            "background CPU limit, of this machine's processors (a percentage, e.g. 25%; blank = unlimited)");
        await Expect(page.Locator("#svc-cpu-limit")).ToHaveAttributeAsync("placeholder", "unlimited — e.g. 25%");
        await Expect(page.Locator("#svc-write-behind-room").Locator("..")).ToContainTextAsync(
            "write-behind room, kept for stores beside a peer (a size, e.g. 256 MiB, or 0 B for none; blank = 1 GiB)");
        await Expect(page.Locator("#svc-write-behind-room")).ToHaveAttributeAsync("placeholder", "1 GiB — e.g. 256 MiB, or 0 B for none");
        await Expect(page.GetByText("The pool runs 2 until the service restarts.")).ToBeVisibleAsync();
        await Expect(page.Locator("[data-action=\"svc-settings-save\"]")).ToHaveTextAsync("Save settings");

        var pairings = page.Locator("#view-config .cfg-section:has(h3:text-is(\"Pairings\")) table");
        await Expect(pairings.Locator("th")).ToHaveTextAsync(["Fingerprint", "Label", "Role", "Paired", ""]);
        await Expect(pairings.Locator("tbody tr").First.Locator("td")).ToHaveTextAsync(
            [$"{Laptop[..12]}…", "laptop", "stores-here", "24 h ago", "End the pairing…"]);
        await Expect(pairings.Locator("tbody tr").Nth(1).Locator("td").Nth(2)).ToHaveTextAsync("both");

        var replicas = page.Locator("#view-config .cfg-section:has(h3:text-is(\"Replicas stored here\"))");
        await Expect(replicas.Locator("p.sub")).ToHaveTextAsync("What paired devices keep on this machine, and who may claim each back after losing theirs.");
        await Expect(replicas.Locator("th")).ToHaveTextAsync(["Repository", "Belongs to", "Reclaimable by", ""]);
        await Expect(replicas.Locator("tbody tr").First.Locator("td").Nth(2)).ToHaveTextAsync("its owner, with the passphrase");
        await Expect(replicas.Locator("tbody tr").Nth(1).Locator("td").Nth(1)).ToHaveTextAsync(
            $"no pairing {Nas[..10]}… claim awaiting acknowledgement");
        await Expect(replicas.Locator(".badge")).ToHaveAttributeAsync(
            "title", "Claimed with its owner's passphrase: the claimant reads it now, and deletes nothing from it until the claim is acknowledged");
        await Expect(replicas.Locator("tbody tr").Nth(1).Locator("td").Nth(2)).ToHaveTextAsync("the operator only — no claim key on record");
        await Expect(replicas.Locator("tbody tr").Nth(1).Locator("button")).ToHaveTextAsync(["Acknowledge claim…", "Re-point…"]);

        var invites = page.Locator("#view-config .cfg-section:has(h3:text-is(\"Pairing invites\")) table");
        await Expect(invites.Locator("th")).ToHaveTextAsync(["Id", "For", "Role", "State", ""]);
        await Expect(invites.Locator("tbody tr").Nth(0).Locator("td")).ToHaveTextAsync(
            ["invite-1", "kitchen", "stores-for-us", $"expires {expires}", "Revoke"]);
        await Expect(invites.Locator("tbody tr").Nth(1).Locator("td").Nth(3)).ToHaveTextAsync($"redeemed by {Nas[..10]}…");
        await Expect(invites.Locator("tbody tr").Nth(2).Locator("td").Nth(3)).ToHaveTextAsync("expired");
    }
}
