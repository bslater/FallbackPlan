using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-second rule of NFR-UX-001's automated audit (ADR-0036 Amendment
/// 50): what the console says leans on no sense alone. A word of where
/// something is drawn, of its colour, shape or size, or of a sound, is either
/// one of the console's own senses that points at nothing on the screen, or a
/// pointer that names what it points at and leads there, both in the order a
/// screen reader reads and on the screen. "See the message above", said of a
/// toast drawn at the foot of the window and read last, leads nowhere a
/// person can follow.
/// </summary>
/// <remarks>
/// Every occurrence of a <see cref="Word"/> must fall inside what one of
/// <see cref="Entries"/> says. An entry with a <see cref="Entry.Sense"/>
/// covers a use that points at nothing on the screen and says what it means
/// instead; an entry with a <see cref="Entry.Target"/> is a pointer, and the
/// element that says it is followed by a target both in the document and as
/// drawn, as every pointer the console makes points below. No entry covers a colour, a shape or a sound, so
/// the console names none of them. Each entry says the place its test is
/// to see it in, and a test fails an entry of its places that it did not see.
/// </remarks>
internal static class SensoryWords
{
    /// <summary>A word of where something is drawn, of how it looks or of how it sounds.</summary>
    internal static readonly Regex Word = new(
        @"\b(above|below|beneath|underneath|under|beside|next to|left|right|top|bottom|upper|lower|corner|side"
        + @"|red|green|amber|yellow|orange|grey|gray|blue|purple|colou?r(ed|s)?"
        + @"|round|circled?|square|triangle|arrow|star|icon|shape|ring|bold|highlighted|shaded|striped|flashing"
        + @"|big|bigger|large|larger|small|smaller|tiny"
        + @"|sound|beep|chime)\b",
        RegexOptions.IgnoreCase);

    /// <summary>Where the walk of every place the console shows sees an entry.</summary>
    internal const string EveryPlace = "every place";

    /// <summary>Where the configuration, with nothing declared, and the banner of a service gone see an entry.</summary>
    internal const string NothingDeclared = "nothing declared and the service gone";

    /// <summary>Where a kept plan, held now, sees an entry.</summary>
    internal const string KeptPlanHeld = "a kept plan held";

    /// <summary>Where a set's save, and what it did, see an entry.</summary>
    internal const string SetSaved = "a set saved";

    /// <summary>Every use of a <see cref="Word"/> the console makes.</summary>
    internal static readonly Entry[] Entries =
    [
        new("log levels", EveryPlace, @"\b(trace|debug|information|warning|error|critical) and above\b",
            Sense: "a log level and those more severe than it"),
        new("the log's ring", EveryPlace, @"\beverything the ring holds\b",
            Sense: "the records the service's log keeps in memory"),
        new("the log's ring, sized", EveryPlace, @"\bring\s+\d+ records\b",
            Sense: "how many records the service's log keeps in memory"),
        new("a restored copy", EveryPlace, @"\b(restored copies beside them|restored copy is written beside it|kept beside)\b",
            Sense: "a restored copy written in the folder of the file it would replace"),
        new("destinations together", EveryPlace, @"\b(stores? beside a peer|container beside a local path|beside a peer alone)\b",
            Sense: "a set's destinations taken together"),
        new("statements filed together", EveryPlace, @"\bstatements to its peers beside them\b",
            Sense: "filed in the same record"),
        new("what remains", EveryPlace, @"\b(left as (they|it) stood|only what was left|left out)\b",
            Sense: "what stays as it was, what is still to do, or what is not taken"),
        new("a step by name", EveryPlace, @"\bunder Sources\b",
            Sense: "the new-set wizard's step named Sources"),
        new("its own authority", EveryPlace, @"\bunder (its|their) own (pairing|signatures|policies)\b",
            Sense: "by its own pairing, signatures or policies"),
        new("a store's root", EveryPlace, @"\bthe (bucket|container)'s top\b",
            Sense: "the root of a store's names, where an empty prefix writes"),
        new("a set's storage", EveryPlace, @"\bStorage shape\b",
            Sense: "how a set's backups are stored"),
        new("a kept plan's file", EveryPlace, @"\bin the shape restore --export writes\b",
            Sense: "the file's format"),
        new("a share", EveryPlace, @"\ba larger share proves\b",
            Sense: "a greater part of a backup's blobs"),
        new("a volume's room", KeptPlanHeld, @"\blooks too small\b",
            Sense: "a volume with less free room than the run needs"),
        new("the job record", EveryPlace, @"\bthe list below is its authoritative job record\b",
            Target: "#view-jobs .grid, #view-jobs .card"),
        new("as of last contact", NothingDeclared, @"\beverything below is as of last contact\b",
            Target: "#main"),
        new("a destination first", NothingDeclared, @"\bDeclare a destination below first\b",
            Target: "#view-config [data-action=\"dest-add-local\"]"),
        new("what a save did", SetSaved, @"\bWhat the service did with the save is listed below\b",
            Target: "#dialog pre.report"),
    ];

    /// <summary>
    /// Everything the page shows that is read: each line of its text, and the
    /// title, label, description and placeholder of every element drawn.
    /// </summary>
    private const string Shown =
        """
        () => {
          const lines = document.body.innerText.split("\n");
          for (const element of document.querySelectorAll("[title], [aria-label], [aria-description], [placeholder]")) {
            if (!element.checkVisibility()) continue;
            for (const name of ["title", "aria-label", "aria-description", "placeholder"]) {
              const value = element.getAttribute(name);
              if (value) lines.push(value);
            }
          }
          return lines.map(line => line.trim()).filter(line => line.length > 0);
        }
        """;

    /// <summary>
    /// For each element drawn that says a pointer, and none of whose children
    /// says it whole, the words it says where no target follows it both in the
    /// document and as drawn; empty words for one that leads where it says.
    /// </summary>
    private const string Leads =
        """
        ({ said, target }) => {
          const pattern = new RegExp(said, "i");
          const drawn = element => element.checkVisibility();
          const says = element => pattern.test(element.innerText ?? "");
          const holders = [...document.querySelectorAll("body *")]
            .filter(element => drawn(element) && says(element) && ![...element.children].some(says));
          const targets = [...document.querySelectorAll(target)].filter(drawn);
          return holders.map(holder => {
            const box = holder.getBoundingClientRect();
            const led = targets.some(found => {
              if (found.contains(holder) || holder.contains(found)) return false;
              const order = holder.compareDocumentPosition(found);
              const at = found.getBoundingClientRect();
              return (order & Node.DOCUMENT_POSITION_FOLLOWING) !== 0 && at.top >= box.bottom - 1;
            });
            return led ? "" : holder.innerText.trim();
          });
        }
        """;

    /// <summary>
    /// What the page now on show says that leans on a sense alone, each fault
    /// named with <paramref name="where"/>; the names of the entries it met are
    /// added to <paramref name="seen"/>.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> FaultsAsync(IPage page, string where, ISet<string> seen)
    {
        var faults = new List<string>();
        var pointers = new HashSet<Entry>();
        foreach (var line in await page.EvaluateAsync<string[]>(Shown))
        {
            foreach (Match word in Word.Matches(line))
            {
                var covering = Entries.Where(entry => entry.Said.Matches(line).Any(said =>
                    said.Index <= word.Index && word.Index + word.Length <= said.Index + said.Length)).ToList();
                if (covering.Count == 0)
                {
                    faults.Add($"{where}: '{word.Value}' in \"{line}\" leans on a sense, and no entry says what it means or where it leads");
                }

                foreach (var entry in covering)
                {
                    seen.Add(entry.Name);
                    if (entry.Target is not null)
                    {
                        pointers.Add(entry);
                    }
                }
            }
        }

        foreach (var pointer in pointers)
        {
            var holders = await page.EvaluateAsync<string[]>(
                Leads, new { said = pointer.Said.ToString(), target = pointer.Target });
            if (holders.Length == 0)
            {
                faults.Add($"{where}: '{pointer.Name}' is said, but by no element drawn");
            }

            faults.AddRange(holders.Where(holder => holder.Length > 0).Select(holder =>
                $"{where}: \"{holder}\" points below, but no {pointer.Target} follows it, read and drawn"));
        }

        return faults;
    }

    /// <summary>The entries of <paramref name="places"/> that <paramref name="seen"/> does not hold.</summary>
    internal static IReadOnlyList<string> Unseen(ISet<string> seen, params string[] places) =>
        [.. Entries.Where(entry => places.Contains(entry.Place, StringComparer.Ordinal) && !seen.Contains(entry.Name))
            .Select(entry => $"'{entry.Name}' was not seen in {entry.Place}")];

    /// <summary>
    /// One use of a <see cref="Word"/>: what says it, and either what it means
    /// that is not on the screen, or the target it leads to below it.
    /// </summary>
    internal sealed record Entry(string Name, string Place, string Pattern, string? Sense = null, string? Target = null)
    {
        /// <summary>What says the word, matched without regard to case.</summary>
        internal Regex Said { get; } = new(Pattern, RegexOptions.IgnoreCase);
    }
}
