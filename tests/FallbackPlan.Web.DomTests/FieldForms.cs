using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-fifth rule of NFR-UX-001's automated audit (ADR-0036 Amendment
/// 53): a field says what it takes in words that stay on show as a person
/// types. Its label, or the line that describes it, is text on the screen,
/// not a placeholder that goes at the first key nor a name only a screen
/// reader hears; and where the field takes a form a person could not guess,
/// such as a rate, a size, two times or a pattern, or means something when
/// left blank, those words say so.
/// </summary>
/// <remarks>
/// Every field the console shows is judged here: either it takes a form,
/// and <see cref="Forms"/> says what its words must hold, or it is one of
/// <see cref="Plain"/>, whose label says all it takes. A field in neither is
/// a finding, so a field added later is judged before it ships.
/// </remarks>
internal static class FieldForms
{
    /// <summary>A field that takes a form, and what its words on show must say of it.</summary>
    /// <param name="Says">What the words must say, as a finding names it.</param>
    /// <param name="Holds">The patterns the words on show must each hold.</param>
    internal sealed record Form(string Says, params Regex[] Holds);

    /// <summary>The words that say what a field takes when it may be left blank.</summary>
    private static readonly Regex Blank = R(@"\bblank = ");

    private static Regex R(string pattern) => new(pattern, RegexOptions.None);

    /// <summary>Every field that takes a form, by its id.</summary>
    internal static readonly IReadOnlyDictionary<string, Form> Forms = new Dictionary<string, Form>
    {
        ["svc-window"] = new("two times, and what blank means", R(@"\d\d:\d\d-\d\d:\d\d"), Blank),
        ["svc-read-limit"] = new("a rate, and what blank means", R(@"\bMiB/s\b"), Blank),
        ["svc-max-backups"] = new("a whole number, and what blank means", R(@"\bwhole number\b"), Blank),
        ["svc-cpu-limit"] = new("a percentage, and what blank means", R(@"\d+%"), Blank),
        ["svc-write-behind-room"] = new("a size, and what blank means", R(@"\bMiB\b"), Blank),
        ["dest-limit"] = new("a rate, and what blank means", R(@"\bMiB/s\b"), Blank),
        ["dest-sweep"] = new("days, and what blank means", R(@"\bdays\b"), Blank),
        ["dest-drill"] = new("days, and what blank means", R(@"\bdays\b"), Blank),
        ["dest-proof-share"] = new("a whole number, and what blank means", R(@"\bwhole number\b"), Blank),
        ["dest-rotation-sample"] = new("a whole number, and what blank means", R(@"\bwhole number\b"), Blank),
        ["dest-offline-days"] = new("days, and what blank means", R(@"\bdays\b"), Blank),
        ["dest-priority"] = new("a whole number, and which way goes first", R(@"\bwhole number\b"), R(@"\bhigher goes first\b")),
        ["set-priority"] = new("a whole number, and which way goes first", R(@"\bwhole number\b"), R(@"\bhigher goes first\b")),
        ["dest-prefix"] = new("what blank means", Blank),
        ["dest-region"] = new("the store's own name for it", R(@"\bas the store names it\b")),
        ["dest-endpoint"] = new("an address's form", R(@"host:port|https://")),
        ["unpair-endpoint"] = new("an address's form", R(@"host:port")),
        ["pair-host"] = new("an address's form", R(@"\bIP address or host name\b")),
        ["inv-quota"] = new("a size, and what blank means", R(@"\bGiB\b"), R(@"\bblank = none\b")),
        ["inv-ttl"] = new("hours", R(@"\bhours\b")),
        ["ret-daily"] = new("days", R(@"\bdays\b")),
        ["ret-weekly"] = new("weeks", R(@"\bweeks\b")),
        ["ret-monthly"] = new("months", R(@"\bmonths\b")),
        ["ret-min"] = new("backups", R(@"\bbackups\b")),
        ["ret-defer"] = new("days", R(@"\bdays\b")),
        ["ret-deleted"] = new("days", R(@"\bdays\b")),
        ["rule-new"] = new("a name or a pattern, with one of each", R(@"\bnode_modules|Projects\b"), R(@"\*\.\w+")),
        ["diag-category"] = new("a category's start", R(@"\bprefix\b")),
        ["forget-all-runs-days"] = new("days, and what blank means", R(@"\bdays\b"), R(@"\bleft empty\b")),
        ["forget-all-receipts-days"] = new("days, and what blank means", R(@"\bdays\b"), R(@"\bleft empty\b")),
    };

    /// <summary>
    /// Every field whose label says all it takes: a passphrase, a name, the
    /// word to confirm with, a choice from a list, a date or a time the
    /// browser asks for in its own form, or a folder on the service's machine.
    /// </summary>
    internal static readonly IReadOnlySet<string> Plain = new HashSet<string>(StringComparer.Ordinal)
    {
        "gate-passphrase", "rst-passphrase", "wo-passphrase", "retention-passphrase", "setup-pass", "setup-confirm",
        "confirm-word", "set-name", "dest-name", "dest-key-id", "dest-secret", "dest-account", "dest-container",
        "dest-bucket", "inv-label", "pair-label", "pair-code", "pair-port",
        "sched-n", "sched-unit", "sched-time", "fw-n", "fw-unit", "fw-time", "rule-list",
        "dest-domain", "dest-fp", "dest-addressing", "dest-credential-kind", "reattribute-to",
        "verify-level", "vd-set", "vd-dest", "sync-set", "sync-dest", "diag-level", "diag-filter",
        "rst-set", "rst-date", "rst-output", "dest-path", "signin-user", "signin-pass", "setup-user",
        "setup-user-pass", "setup-user-confirm", "delete-passphrase", "adopt-passphrase", "adopt-name", "snapshot-filter",
    };

    /// <summary>Every field judged here, by its id.</summary>
    internal static IEnumerable<string> Judged => Forms.Keys.Concat(Plain);

    /// <summary>
    /// Each field on show in <paramref name="place"/>, behind no open modal
    /// dialog, that is named by no words on show, is judged nowhere, or does
    /// not say what its form says it must; every field on show is added to
    /// <paramref name="seen"/>.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> FindAsync(IPage page, string place, ISet<string> seen)
    {
        var fields = await page.EvaluateAsync<string[][]>(Script);
        var found = new List<string>();
        foreach (var (id, shown, described) in fields.Select(field => (field[0], field[1], field[2])))
        {
            _ = seen.Add(id);
            var words = $"{shown} {described}".Trim();
            if (shown.Length == 0)
            {
                found.Add($"{place}: {id} is named by no words on show");
            }

            if (Forms.TryGetValue(id, out var form))
            {
                if (!form.Holds.All(pattern => pattern.IsMatch(words)))
                {
                    found.Add($"{place}: {id} does not say {form.Says} — \"{words}\"");
                }
            }
            else if (!Plain.Contains(id))
            {
                found.Add($"{place}: {id} is a field nobody has judged — \"{words}\"");
            }
        }

        return found;
    }

    /// <summary>Each of <paramref name="judged"/> that no place showed, so a judgement nothing checks is a finding.</summary>
    internal static IEnumerable<string> Unseen(IReadOnlySet<string> seen, IEnumerable<string> judged) =>
        judged.Where(id => !seen.Contains(id)).Select(id => $"{id} is judged here, but no place showed it");

    // Each field on show, as its id, the words on show that name it and the
    // words on show that describe it. A label on show names the field: one
    // that points at it or wraps it, or the text aria-labelledby names, with
    // the field's own text and any control inside the label left out. A
    // placeholder goes at the first key and aria-label is heard but never
    // seen, so neither counts.
    private const string Script = """
        () => {
          const shown = e => {
            if (!e) return false;
            const box = e.getBoundingClientRect();
            return box.width > 0 && box.height > 0 && getComputedStyle(e).visibility !== 'hidden';
          };
          const words = e => {
            if (!shown(e)) return '';
            const copy = e.cloneNode(true);
            copy.querySelectorAll('input, select, textarea, option').forEach(c => c.remove());
            return copy.textContent.replace(/\s+/g, ' ').trim();
          };
          const modal = document.querySelector('dialog[open]');
          const out = [];
          for (const field of document.querySelectorAll('input, textarea, select')) {
            if (['checkbox', 'radio', 'hidden', 'file', 'button', 'submit'].includes(field.type)) continue;
            if (!shown(field) || (modal && !modal.contains(field))) continue;
            const named = [];
            if (field.id) document.querySelectorAll(`label[for="${CSS.escape(field.id)}"]`).forEach(l => named.push(words(l)));
            const wrapping = field.closest('label');
            if (wrapping) named.push(words(wrapping));
            for (const id of (field.getAttribute('aria-labelledby') ?? '').split(/\s+/).filter(Boolean))
              named.push(words(document.getElementById(id)));
            const described = (field.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean)
              .map(id => words(document.getElementById(id))).join(' ');
            out.push([field.id || '(no id)', named.filter(Boolean).join(' '), described]);
          }
          return out;
        }
        """;
}
