using System.Text.RegularExpressions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-first rule of NFR-UX-001's automated audit (ADR-0036 Amendment
/// 49): an action the console asks about before it does it is named by one
/// word at each of three places, the control that opens the asking, the
/// asking's title and the control that does the action. A person who pressed
/// Remove… is to be asked to remove, and to press Remove; a control that
/// opens on Delete and does Remove names one action two ways.
/// </summary>
/// <remarks>
/// <see cref="Asks"/> lists every such action by the control that opens it,
/// with the control that does it and the word all three say, in any of the
/// forms the word takes. <see cref="NotAsking"/> lists every other dialog a
/// view opens, and says why it asks about no one action.
/// </remarks>
internal static class AskedActions
{
    /// <summary>The three places an asking is named, in the order a person meets them.</summary>
    internal static readonly string[] Places = ["opener", "title", "doer"];

    /// <summary>
    /// Every action the console asks about first, by the action of the
    /// control that opens the asking.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, Asking> Asks = new Dictionary<string, Asking>(StringComparer.Ordinal)
    {
        ["delete-snapshot"] = new("delete-snapshot-go", "Delete", @"\bdelet(e|ed|es|ing|ion)\b"),
        ["forget-run"] = new("forget-run-go", "Let it go", @"\blet\b.*\bgo\b"),
        ["forget-all-runs"] = new("forget-all-runs-go", "Let them all go", @"\blet\b.*\bgo\b"),
        ["forget-receipt"] = new("forget-receipt-go", "Let it go", @"\blet\b.*\bgo\b"),
        ["forget-all-receipts"] = new("forget-all-receipts-go", "Let them all go", @"\blet\b.*\bgo\b"),
        ["backup-full"] = new("backup-full-go", "Full", @"\bfull\b"),
        ["restart-service"] = new("restart-service-go", "Restart", @"\brestart(s|ed)?\b"),
        ["unpair-open"] = new("unpair-go", "End the pairing", @"\bend(s|ed)?\b.*\bpairing\b|\bpairing\b.*\bended\b"),
        ["reattribute-open"] = new("reattribute-go", "Re-point", @"\bre-point(s|ed)?\b"),
        ["claim-ack-open"] = new("claim-ack-go", "Acknowledge", @"\backnowledg(e|ed|es|ement)\b"),
        ["cfg-delete-set"] = new("cfg-delete-set-go", "Remove", @"\bremov(e|ed|es|al)\b"),
        ["cfg-delete-dest"] = new("cfg-delete-dest-go", "Remove", @"\bremov(e|ed|es|al)\b"),
        ["cfg-write-only"] = new("cfg-write-only-go", "Write-only", @"\bwrite-only\b"),
        ["invite-revoke"] = new("invite-revoke-go", "Revoke", @"\brevok(e|ed|es)\b"),
        ["invite-open"] = new("invite-create", "Invite", @"\binvit(e|ed|es)\b"),
        ["pair-open"] = new("pair-go", "Pair", @"\bpair(ed|ing)?\b"),
        ["retention-apply"] = new("retention-apply-go", "Apply", @"\bappl(y|ied|ies)\b"),
        ["restore"] = new("rst-run", "Restore", @"\brestor(e|ed|es)\b"),
        ["resume-run"] = new("rst-resume-go", "Restore", @"\brestor(e|ed|es)\b"),
        ["dest-adopt"] = new("dest-adopt-confirm", "Adopt", @"\badopt(ed|s|ion)?\b"),
    };

    /// <summary>
    /// The dialogs a view opens that ask about no one action, by the action
    /// of the control that opens them, and why each does not.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> NotAsking = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["cfg-add-set"] = "the new-set wizard gathers what a set is to be, and is named for what it makes",
        ["dest-add-local"] = "gathers what a destination is to be, and is named for what it makes",
        ["dest-add-peer"] = "gathers what a destination is to be, and is named for what it makes",
        ["dest-add-s3"] = "gathers what a destination is to be, and is named for what it makes",
        ["dest-add-azure-blob"] = "gathers what a destination is to be, and is named for what it makes",
        ["cfg-edit-set"] = "a set's settings, named for what they hold",
        ["cfg-edit-dest"] = "a destination's settings, named for what they hold",
        ["what-changed"] = "the passphrase, asked on the way to what was pressed for",
        ["browse"] = "the passphrase, asked on the way to what was pressed for",
        ["job-details"] = "says what a run did",
        ["dest-discover"] = "lists what a destination holds",
    };

    /// <summary>
    /// Every place in <paramref name="seen"/> whose name does not say its
    /// action's word, every action read that the rule does not list, and every
    /// place of a listed action that was not read at all.
    /// </summary>
    /// <param name="seen">What a walk read: an asking's action, the place, and the name the place was given.</param>
    internal static IReadOnlyList<string> Unalike(IEnumerable<(string Action, string Place, string Name)> seen)
    {
        var found = new List<string>();
        var read = new HashSet<(string, string)>();
        foreach (var (action, place, name) in seen)
        {
            if (!Asks.TryGetValue(action, out var asking))
            {
                found.Add($"{action}: an asking the rule does not list, its {place} named '{name}'");
                continue;
            }

            read.Add((action, place));
            if (!asking.Says(name))
            {
                found.Add($"{action}: its {place} is named '{name}', which does not say {asking.Word}");
            }
        }

        found.AddRange(
            from action in Asks.Keys
            from place in Places
            where !read.Contains((action, place))
            select $"{action}: its {place} was not read");
        return found;
    }
}

/// <summary>
/// One action asked about first: the action of the control that does it, and
/// the word the opener, the title and the doer all say.
/// </summary>
/// <param name="Doer">The action of the control that does what was asked.</param>
/// <param name="Word">The word, as a person reads it.</param>
/// <param name="Forms">The forms the word takes in a name, as a pattern matched without regard to case.</param>
internal sealed record Asking(string Doer, string Word, string Forms)
{
    /// <summary>The word in any of its forms, matched without regard to case.</summary>
    internal Regex Said { get; } = new(Forms, RegexOptions.IgnoreCase);

    /// <summary>Whether <paramref name="name"/> says the word in one of its forms.</summary>
    internal bool Says(string name) => Said.IsMatch(name);
}
