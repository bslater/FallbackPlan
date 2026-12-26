# ADR-0036 — The local web console: a browser front end without a second writer

**Status:** Accepted
**Date:** 2026-08
**Requirements:** FR-SVC-001, FR-SVC-003, FR-SVC-005, FR-SVC-006, NFR-OPS-006, NFR-UX-001, NFR-UX-002
**Related:** [ADR-0028](0028-service-boundary-and-deployment-topologies.md), [ADR-0029](0029-pipeline-and-service-concurrency.md), [ADR-0019](0019-third-party-dependency-policy.md), [ADR-0031](0031-exception-messages-are-resources.md), [architecture 11 §2](../architecture/11-solution-structure.md#2-dependency-rules), [Q18](../open-questions.md#q18--streaming-restored-content-to-a-remote-client), [Q19](../open-questions.md#q19--console-identity-and-multi-operator-access), [T-16](../threat-model.md)

---

## Context

Every front end is a client of the service over one command contract — FR-SVC-001,
built and enforced since Phase 2. The CLI is that client today. The roadmap has
promised a web front end since the original proposal, `FallbackPlan.Web` has held
a reserved line in the solution layout, and the contract already carries
everything a dashboard needs: the status matrix, snapshots, directory listings,
jobs, per-job progress events, and the full action surface.

What no document had decided is how a **browser** joins a trust model built on
operating-system peer credentials. The local binding authenticates by filesystem
permissions on a socket only the operator can reach (FR-SVC-003, T-16). A browser
cannot speak to a Unix domain socket or a named pipe; it speaks HTTP to a port —
and a listening port is reachable by every process on the machine, every other
local user, and (through a hostile web page the operator happens to have open)
by script running in the browser itself. Two classes of attack exist against
local web consoles specifically: cross-site requests from a page the operator is
visiting, and DNS rebinding, where an attacker's hostname resolves to
`127.0.0.1` so the hostile page's requests arrive same-origin. Both are well
documented against development servers and local tools; neither has anything to
do with how well the UI is built.

Two open questions sit next to this and must not be quietly answered by an
implementation: [Q18](../open-questions.md#q18--streaming-restored-content-to-a-remote-client)
(may restored *content* stream to a client?) and
[Q19](../open-questions.md#q19--console-identity-and-multi-operator-access)
(are a console's actions attributable to a person?).

## Decision

### 1. The console is a separate client process, and it can never write

`FallbackPlan.Web` builds to `fallbackplan-web`, a process the operator runs
beside the service. It references `FallbackPlan.Api` and nothing below it — not
`Application`, not the engine — so the architecture 11 §2 rule for UIs holds by
construction and `ArchitectureTests` holds it by assertion. It talks to the
running service through `LocalServiceClient` exactly as any client does, and the
service applies the same queueing, the same refusals, and the same writer-role
discipline it applies to every caller.

There is **no direct mode**. The CLI's direct mode exists because a person at a
terminal may legitimately take the writer role when no service runs; a web
server holding the writer role would be a second writer with a network face.
When no service is listening, the console starts, says exactly that, and keeps
retrying — a person who starts the service then sees the console attach without
restarting anything.

### 2. Loopback only, alive only while the operator runs it

The listener binds `127.0.0.1` and nothing else, with no flag to widen it.
Remote access to a service is the paired remote binding's job (ADR-0028 §5,
ADR-0030): it authenticates devices, pins identity, and refuses strangers —
none of which an HTTP listener on a LAN interface would do. Offering the weaker
path would make it the used path.

FR-SVC-003's "a default install listens on no port" survives untouched: the
console is not installed as a service, not started by the agent, and listens
only between its launch and its Ctrl+C. The port is ephemeral by default
(`--port` to fix it), printed at start.

### 3. A per-run token stands in for the socket's peer credentials

At start the console draws a 256-bit token and prints one URL:
`http://127.0.0.1:<port>/?token=…`. Every request to the API and the event
stream must present that token as a bearer credential; the page exchanges the
URL's query form for session storage on first load. Comparison is
constant-time. Requests whose `Host` is not loopback are refused outright,
which closes DNS rebinding; requiring the token on every data request closes
cross-site requests, because another origin cannot read or send it.

This is deliberately the Jupyter posture, chosen over three alternatives (§
below): the operator who launched the process is the operator holding the URL,
which answers Q19 for this surface **without deciding it** — one operator, the
launcher, no identity model invented. Q18 is likewise left closed in practice:
the console never requests file content, and a restore commanded from it writes
on the service's machine with the console told counts and a path (FR-SVC-005's
posture, applied to the local console too).

### 4. The console relays; it never derives

Endpoints map one-to-one onto `ServiceCommand`s and return the service's
results; the status view renders `StatusResult` as sent. The one thing the
console adds is honesty about its own connection, which NFR-OPS-006 requires of
any client: when the service stops answering, every panel is marked stale with
the age of last contact — never left green, never painted failed.

Progress arrives by bridging `WatchAsync` onto a server-sent-events stream.
Completion is confirmed from the job list, not inferred from the stream, which
drops events for a slow watcher by design (ADR-0029 §5).

### 5. The page is self-contained and first-party

Hand-written HTML, CSS and JavaScript, embedded in the assembly — no CDN, no
package manager, no framework, nothing fetched at runtime. The HTTP host is
Kestrel via the in-box ASP.NET Core shared framework: first-party, so
ADR-0019's third-party surface grows by nothing. User-facing strings follow
ADR-0031 (resources, generated accessors); layout and contrast aim at
NFR-UX-001's WCAG 2.2 AA bar from the start rather than retrofitting it at
Phase 6.

> **2026-12 ([Amendment 1](#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named)).**
> One rule of that bar is now checked rather than aimed at: every control and
> dialog the console shows has an accessible name, read from the browser's own
> accessibility tree. Contrast and the rest of the bar are still aimed at only.

> **2026-12 ([Amendment 2](#amendment-2-2026-12--the-consoles-text-stands-out-from-what-is-behind-it)).**
> Contrast is checked too: the console's text stands out from what is behind
> it by what WCAG 2.2 asks, in both themes. The rest of the bar is still aimed
> at only.

> **2026-12 ([Amendment 3](#amendment-3-2026-12--a-field-and-whatever-has-focus-can-be-told-from-what-is-around-it)).**
> So is what is not text: every field can be told from what is around it, and
> wherever a keyboard moves focus, what it lands on shows it. The rest of the
> bar is still aimed at only.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--whatever-a-click-does-in-the-console-a-keyboard-can-do)).**
> And the keyboard: whatever a click does, a keyboard can do, and a view that
> draws again keeps the keyboard's place. The rest of the bar is still aimed
> at only.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--whatever-a-pointer-acts-on-in-the-console-is-large-enough-to-hit)).**
> And the pointer: whatever it acts on is large enough to hit, or has room
> around it. The rest of the bar is still aimed at only.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--what-the-keyboard-moves-to-is-never-hidden-behind-what-stays-over-the-page)).**
> And focus: what the keyboard moves to is never hidden behind what stays over
> the page. The rest of the bar is still aimed at only.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide)).**
> And reflow: in a window 320 pixels wide, nothing needs scrolling across but
> a table in a box of its own. The rest of the bar is still aimed at only.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--focus-an-action-takes-away-is-given-back)).**
> And focus after an action: what an action takes from the keyboard is given
> back, never left on the page itself. The rest of the bar is still aimed at
> only.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room)).**
> And text spacing: with its text given the room WCAG asks a page to bear,
> the console loses nothing. The rest of the bar is still aimed at only.

> **2026-12 ([Amendment 10](#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change)).**
> And focus inside a dialog: whatever a keyboard does in a dialog that
> stays open leaves focus inside it. The rest of the bar is still aimed at
> only.

> **2026-12 ([Amendment 11](#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads)).**
> And focus order: Tab moves through the console in the order it reads.
> The rest of the bar is still aimed at only.

> **2026-12 ([Amendment 12](#amendment-12-2026-12--a-screen-that-gives-way-gives-focus-back-to-the-control-that-opened-it)).**
> And focus given back: a screen opened over another gives focus back to
> the control that opened it when it gives way. The rest of the bar is
> still aimed at only.

> **2026-12 ([Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).**
> And text spacing reaches every dialog and the new-set wizard, and counts
> as lost what a box around it cuts off above or below. The rest of the bar
> is still aimed at only.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--a-long-name-or-path-is-shown-whole)).**
> And a name or a path as long as the console may be given is shown whole,
> in a window 320 pixels wide and with its text spaced out. The rest of the
> bar is still aimed at only.

## Consequences

**Positive** — a browser UI lands with no new writer, no new port by default, no
new dependency tier, and no quiet answers to Q18/Q19; the contract's "every
front end is a client" claim is finally tested by a second front end, which is
the same service the contract rule got from a second storage provider.

**Negative** — a token in a URL is showable over a shoulder and lands in
browser history until the page strips it; the console is single-operator by
design, so a household sharing one machine account shares one console; loopback
only means no phone on the same LAN, which will disappoint before Phase 6
answers it properly; and SSE over one origin costs a browser connection slot
per tab.

**Neutral** — the console process is another thing to start (or not: nothing
depends on it running); the UI polls the service for lists and watches only
progress, so its load on the service is a client's load, bounded by the queue
like everyone else's.

## Alternatives considered

- **Host the UI inside the Agent.** One process, no attach dance — and a
  network listener inside the writer-role process, on by a flag that would
  erode "a default install listens on no port" one release at a time. The
  service's face is the contract; front ends stay clients.
- **OS-credential handshake instead of a token** (browser fetches a nonce, a
  helper on the socket signs it). Stronger in theory, but it reintroduces the
  socket dependency the browser cannot hold, needs per-platform helpers, and
  still ends in a bearer secret in the page. The token is the same trust with
  less machinery.
- **A localhost certificate and HTTPS.** Loopback traffic does not cross a
  network; the threats here are same-machine and same-browser, which TLS does
  not address, and trusting a generated certificate would train operators to
  click through warnings.
- **An off-the-shelf SPA framework.** Faster to a first screen, then a
  dependency tier ADR-0019 would have to carve an exception for, a build
  toolchain in CI, and a supply-chain surface in the one component that holds a
  bearer token. The UI's scope — panels over a small typed contract — does not
  need it.

## Amendment 1 (2026-12) — every control and dialog the console shows is named

§5 aimed the page at NFR-UX-001's WCAG 2.2 AA bar from the start and gave no
way of knowing whether it got there. NFR-UX-001's acceptance asks for an
automated audit and a manual one. This amendment builds the first rule of the
automated audit, and fixes what it found.

**The rule.** Every control a person can act on, and every element that takes
focus, has an accessible name (WCAG 2.2 success criterion 4.1.2, name, role,
value). The name is read from the accessibility tree the browser builds, not
from the markup, because a name is computed. A field inside a `<label>` that
names something else is unnamed to a screen reader, and a check of the markup
would count it named. `Web.DomTests/AccessibleNameDomTests` visits each of the
seven views with something in it, every step of the new-set wizard, and an
existing set's settings and schedule. It fails on any node there without a
name. It is shown to find an unnamed button, a disabled one, a time field, a
list and a dialog, the kinds of control the console has, so the check cannot
pass by seeing nothing. It passes over a control kept from assistive
technology, which is never announced.

**What it found.** Run before each of the 1 102 clicks, ticks and entries the
browser suite makes, the check found two faults. Both are fixed here.

- The console's one dialog, which holds every wizard, confirmation and editor
  it opens, had no name in any of its uses. A screen reader announced
  "dialog" and nothing more. It is now named by its title: `index.html`
  points it at `dialog-title`, and each opening gives that id to the dialog's
  first heading. All 36 of the console's dialogs open with one.
- In a set's schedule, six controls sat inside a radio button's label, which
  names only the radio button: the interval of a backup and of a full walk,
  the unit beside each, and the time of each daily choice. Each is now named
  for what it sets ("Back up every", "Backup interval unit", "Back up daily
  at", "Walk in full every", "Full walk interval unit", "Walk in full daily
  at"), so the two intervals and the two times are told apart by ear.

After the fix the same 1 102 states have no unnamed control.

**What it is not.** One rule of the automated audit, and none of the manual
one. Contrast, focus order, target size, reflow and what a screen reader makes
of the live regions are not checked. NFR-UX-001 stays unmet until they are,
and NFR-UX-002 is untouched.

> **2026-12 ([Amendment 2](#amendment-2-2026-12--the-consoles-text-stands-out-from-what-is-behind-it)).** Contrast is now checked as well, for
> text. Focus order, target size, reflow, the contrast of what is not text and
> the live regions still are not.

## Amendment 2 (2026-12) — the console's text stands out from what is behind it

[Amendment 1](#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named) built the automated audit's first rule and left contrast
unchecked. This amendment builds the second, WCAG 2.2's contrast (minimum),
success criterion 1.4.3, and fixes what it found.

**The rule.** Text stands out from what is behind it by 4.5:1, or by 3:1 where
it is large: 24 CSS pixels, or 18.66 and bold. The ratio is worked out in the
page from the colours the browser computed. A text's colour, its opacity and
the opacity of everything it sits in are laid over the backgrounds beneath it,
translucent ones composited down to the first opaque one. A disabled control's
text is exempt, as the criterion exempts an inactive component, and so is text
still moving into place, which is judged once it has settled. Text over an
image or a gradient cannot be judged from colours, and is reported as
unjudged rather than passed.

`Web.DomTests/TextContrastDomTests` judges four themes: light and dark as the
system prefers them, and each again as chosen by the console's own toggle,
which sets the theme's colours through a second copy of them. In each it
visits the seven views with something in them, including a notice already
acknowledged and a red badge. It also visits a snapshot's listing inside a
folder, showing a file the snapshot no longer holds; a hidden folder in the
folder picker; and a console whose service has stopped answering. The check
is shown to find small and translucent text that falls short, to hold large
text to 3:1, and to pass over a disabled control and text still moving into
place.

**What it found.** Run in light and in dark before each of the 1 102 clicks,
ticks and entries the rest of the browser suite makes, and at the states its
own tests visit, the check found five faults. A reading of the stylesheet for
the same causes found two more, in states the rest of the suite never
reached; the tests above visit them now, and showed both short before the
fix. All seven are fixed here.

- Every table's column headings were set in `--faint`: 2.98:1 in light and
  3.56:1 in dark. They are set in `--muted` now, 5.75:1 and 7.20:1 on a panel.
- The separator between a listing's folder names, and a hidden folder in the
  folder picker, were set in `--faint` too: as little as 2.67:1. Both are
  `--muted` now. `--faint` is left for marks that are not text, such as the
  connection dot.
- A danger button's text was white on the dark theme's red, 3.42:1. It takes
  a new `--bad-ink` now: white in light, 6.27:1, and near-black in dark,
  6.15:1.
- The dark theme's red on its own pale red, used by the "deleted" and
  "restores nothing" badges, was 4.45:1. That red is a shade lighter,
  `#e86b6b` where it was `#e46060`, which makes 4.88:1, and 5.14:1 or more on
  every panel.
- A file the snapshot no longer holds was dimmed to 55 % opacity. That took
  its name to 3.94:1, its badge to 2.38:1 and its button to 3.82:1.
- An acknowledged notice was dimmed the same way, to 3.94:1.

The row and the notice are now dimmed by setting their text in `--muted`,
not by opacity. They still read as set aside, and their text meets 4.5:1.
After the fix, the same states show no text below what it needs, in either
theme.

**What it is not.** Contrast of text only. The contrast of what is not text
(1.4.11: a field's border, a focus ring, the progress ring), focus order,
target size and reflow are not checked, and neither is the manual audit.
NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 3](#amendment-3-2026-12--a-field-and-whatever-has-focus-can-be-told-from-what-is-around-it)).** A field's edge and a focus outline
> are now checked as well. Focus order, target size, reflow and the progress
> ring still are not.

## Amendment 3 (2026-12) — a field, and whatever has focus, can be told from what is around it

[Amendment 2](#amendment-2-2026-12--the-consoles-text-stands-out-from-what-is-behind-it) left the contrast of what is not text unchecked. This
amendment builds the audit's third rule from two of WCAG 2.2's success
criteria, non-text contrast (1.4.11) and focus visible (2.4.7), and fixes
what it found.

**The rule.** A field is found by its edge or by its fill, so one or the
other stands 3:1 from what is around it, worked out from the colours the
browser computed as Amendment 2's ratios are. A field that is disabled is
exempt, as the criterion exempts an inactive component, and so is one behind
an open modal dialog, which cannot be reached until the dialog closes.

Focus is followed the way a keyboard moves it: from nothing focused, one Tab
at a time, until it comes round to where it started. Wherever it lands, what
it lands on has to be shown and has to show that it has focus. The browser's
own ring passes, as the criterion leaves that ring to the browser. So does an
outline the page draws only while the element has focus, if it stands 3:1
from what is around it. An outline the element has anyway does not show
focus. Focus shown some other way, by a shadow, a border or a fill, is
reported rather than passed, since the rule does not judge it; the console
shows focus no such way.

`Web.DomTests/NonTextContrastDomTests` judges the four themes Amendment 2
names. In each it visits the seven views with something in them, every step
of the new-set wizard, an existing set's settings and schedule, and the
passphrase a snapshot's listing asks for. The check is shown to find a field
with a pale edge, focus with no outline, an outline that does not change, a
pale one, and focus on something not shown. It is shown to pass a field
found by its fill or by one edge alone, a disabled field, a field behind an
open modal dialog, the browser's own ring, and an outline that stands out.

**What it found.** Every field the console shows was edged in `--border`, the
colour of the lines between things: 1.30:1 on a panel in light and 1.25:1 in
dark. Its fill is the panel's own, so the edge was all there was to find it
by. Fields now take a new `--field-border`, `#80848c` in light and `#7a7e8a`
in dark: 3.69:1 and 4.28:1 on a panel, and at least 3.14:1 and 3.71:1 on
every surface the stylesheet has. `--border` is left for the lines between
things, which nothing has to find.

Focus was shown everywhere the tests reach. Buttons, the navigation and the
text fields draw the accent outline, 4.80:1 or more in light and 5.59:1 or
more in dark on any surface the stylesheet has. Everything else takes the
browser's own ring.

**What it is not.** Fields and focus only. The progress ring, the connection
dot and the other marks that carry no meaning text does not also carry are
not judged; nor is a control's state, such as a checked box, which the
browser draws. Focus order, a focused element hidden behind something else
(2.4.11), target size and reflow are not checked, and neither is the manual
audit. NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 4](#amendment-4-2026-12--whatever-a-click-does-in-the-console-a-keyboard-can-do)).** Whether a keyboard can
> do what a click does is now checked as well, and so is a view keeping the
> keyboard's place. Focus order, focus hidden behind something else, target
> size and reflow still are not.

## Amendment 4 (2026-12) — whatever a click does in the console, a keyboard can do

[Amendment 3](#amendment-3-2026-12--a-field-and-whatever-has-focus-can-be-told-from-what-is-around-it) followed focus wherever Tab took it, but did not ask
whether Tab could take it everywhere a click goes. This amendment builds the
audit's fourth rule, WCAG 2.2's keyboard criterion (2.1.1), and fixes what
it found.

**The rule.** The console acts on a click through one listener on the
document: an element names its action in `data-action`, or a row names the
action a click anywhere on it takes in `data-action-row`. So every element
that names an action has to be a control a keyboard reaches: a button, a
field, a summary, or a link with somewhere to go, not disabled and not taken
out of the tab order. A row cannot take focus as a row, so it has to hold such
a control that does what the row does, with the same data. A control hidden
until something changes near it is reached only if that change can be focus
on the control beside it. One shown only to a pointer that hovers is
reported. What lies behind an open modal dialog is not judged.

The views draw again as answers and progress arrive, every three seconds for
the overview and the jobs view, and drawing replaces the element a keyboard
was on. So a second rule asks that the keyboard keeps its place: what had
focus is found again by what it does, its id or else its tag and data at the
same position among its likes, and is given focus back.

`Web.DomTests/KeyboardReachDomTests` judges every view, and makes, from the
keyboard alone, each journey a keyboard could not make before: a run's
details, a snapshot's folders and the path back up to its root, and the
folder picker, down into a folder and choosing one inside it. It tabs to a
control in the overview and the jobs view, waits for the view to draw again,
and asks that focus is still on that control. The check is shown to find a
link with nowhere to go, an element that is no control, a control taken out
of the tab order, a row with nothing to reach or with a control that does
something else, and a control shown only to a hovering pointer. It is shown
to pass a control, a link, a disabled control, a row holding its control, a
control revealed when focus comes near, and anything behind an open modal
dialog.

**What it found.** Six faults, all now fixed.

- A run's row in the jobs view opened the run's details only on a click.
  The row now holds a control for it, its start time, labelled "Details of the
  run started …".
- A folder's row in a snapshot's listing opened the folder only on a click.
  The folder's name is now the control that opens it.
- The path above a listing, from the snapshot's root down, was made of links
  with nowhere to go, which a keyboard passes over. They are controls now.
- The folder picker's folders were links of the same kind. They are controls
  now.
- The picker's "choose" beside each folder was shown only while a pointer
  hovered over the row. It is shown as well when focus is in the row, which
  is where Tab takes it after the folder's name.
- Every three seconds the overview and the jobs view drew again and focus
  fell back to the page, taking a keyboard back to the start. The notices,
  snapshots, maintenance, diagnostics and configuration views draw again too,
  less often. Each now keeps the keyboard's place.

The rows still answer a click anywhere on them, as they did. The new controls
read as links, in the accent colour, and take the browser's own focus ring.

**What it is not.** Reach only. Whether focus moves in an order that makes
sense (2.4.3), whether a focused element is hidden behind something else
(2.4.11), where focus goes after an action replaces what had it, target size
and reflow are not checked, and neither is the manual audit. NFR-UX-001 stays
unmet until they are.

> **2026-12 ([Amendment 5](#amendment-5-2026-12--whatever-a-pointer-acts-on-in-the-console-is-large-enough-to-hit)).** Target size is now
> checked as well. Focus order, focus hidden behind something else, where
> focus goes after an action, and reflow still are not.

## Amendment 5 (2026-12) — whatever a pointer acts on in the console is large enough to hit

[Amendment 4](#amendment-4-2026-12--whatever-a-click-does-in-the-console-a-keyboard-can-do) asked whether a keyboard reaches whatever a click
does. This amendment asks whether a pointer can hit it. It builds the audit's
fifth rule, WCAG 2.2's target size (2.5.8), and fixes what it found.

**The rule.** A target is a control, a link with somewhere to go, or an
element that names an action in `data-action`. One at least 24 by 24 CSS
pixels passes. One smaller passes if it has room: a circle 24 pixels across,
centred on it, crosses into no other target and into no other small target's
circle.

A link or button laid out as part of a line of words passes, as the
criterion's inline exception has it, since the words' line sets its height.
Marks between targets, such as the separators of a path, are not words. A
field is not part of the line beside it, whatever words are there, and
neither is a target that a flex or grid container lays out. Such a link still
has a circle that another small target must keep clear of.

A target hidden only by its visibility is judged, since it takes its place
when a pointer reveals it. A disabled control is not a target. What lies
behind an open modal dialog is not judged. A target inside another is judged
against the rest, not against the one that holds it. The criterion's
exception for a size the browser sets is not taken: a native control is
judged like any other.

`Web.DomTests/TargetSizeDomTests` judges twenty states:

- every view, with something in it;
- every step of the new-set wizard;
- an existing set's settings and schedule;
- the passphrase a snapshot's listing asks for, the listing, and a folder in
  it;
- the folder picker, at its top and one folder down.

The check is shown to find:

- a small target too near a large one;
- two small targets whose circles cross, though neither reaches the other's
  box;
- a wide but short target;
- a target laid over another;
- a target hidden until hovered;
- an element that names an action but is no control;
- the parts of a path;
- fields among words;
- buttons that a flex row lays out beside words.

It is shown to pass:

- a target of the least size;
- a small target with exactly enough room;
- two small targets whose circles only touch;
- links in a sentence;
- a disabled control;
- a button held by a larger target;
- something with no size;
- anything behind an open modal dialog.

**What it found.** One crowded place, now fixed. Above a snapshot's listing,
the path from the snapshot's root sits just below the buttons that step to an
older or newer snapshot. Each part of the path was 19.5 pixels tall, its
centre 9.8 pixels from the button above. The button was 23 pixels tall, its
centre 11.5 pixels from the path's circle. Small buttons, and the controls
that read as links, are now at least 24 pixels tall, which takes both out of
the spacing rule. Everywhere else they already had room.

Two kinds of target are still small and pass by their room. One is the
picker's "choose", 17 pixels tall. The other is the 15-pixel box that marks a
folder in the new-set wizard's tree.

**What it is not.** Size and room only, at one window width. These are not
checked:

- whether focus moves in an order that makes sense (2.4.3);
- whether a focused element is hidden behind something else (2.4.11);
- where focus goes after an action replaces what had it;
- reflow (1.4.10).

Neither is the manual audit. NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 6](#amendment-6-2026-12--what-the-keyboard-moves-to-is-never-hidden-behind-what-stays-over-the-page)).** Whether focus is
> hidden behind something else is now checked as well. Focus order, where
> focus goes after an action, and reflow still are not.

## Amendment 6 (2026-12) — what the keyboard moves to is never hidden behind what stays over the page

[Amendment 5](#amendment-5-2026-12--whatever-a-pointer-acts-on-in-the-console-is-large-enough-to-hit) asked whether a pointer can hit
each control. This amendment asks whether someone using the keyboard can see
the control focus lands on. It builds the audit's sixth rule, WCAG 2.2's
focus not obscured (2.4.11), and fixes what it found.

**The rule.** Focus is walked by Tab, then by Shift and Tab, each from
nothing focused until it comes round. Both directions are walked because each
scrolls what it reaches into view from a different side. Wherever focus
lands, fifteen points spread over the part of the element inside the window
are each asked what the browser would hit there. Focus is hidden if no point
hits the element or anything inside it, whatever covers it and however much
of it shows through. Focus on something kept outside the window is reported
too. An element with no size is left to the focus-visible check.

`Web.DomTests/FocusObscuredDomTests` walks:

- every view, in a window 1 280 by 420 pixels, short enough that a view with
  more than a screenful scrolls: thirty runs, thirty snapshots, twelve notices
  and eight destinations;
- every view again, with the banner saying the service stopped answering;
- the folder picker, with thirty folders under its heading.

It also holds that a warning raised again while it is showing is shown once,
for seven seconds from its last showing, counting the times it came.

> **2026-12 ([Amendment 31](#amendment-31-2026-12--a-toast-stays-until-the-person-lets-it-go)).** The seven seconds
> are gone: the test now holds only that the warning is shown once and
> counted.

The check is shown to find:

- a control entirely covered, whichever way focus comes;
- a control kept outside the window;
- the rows of a list that scroll up under a heading that stays put.

It is shown to pass:

- a control covered but for its last fifth;
- a control whose own content is what is hit;
- a control with no size.

**What it found.** A control the keyboard moves to is scrolled only as far
into view as it must be. Going back up a view with Shift and Tab therefore
left each control it reached under the top bar. That happened 40 times, across
six views: snapshots 21, configuration 9, jobs 6, notices 2, maintenance 1 and
diagnostics 1.

With the banner shown there were 73:

- 44 under the top bar;
- 6 under the banner;
- 23 under the warnings in the window's corner.

The console raised a warning each time an action failed while the service
was away, and kept every copy on screen. The copies stacked until, in a short
window, they covered even the top bar's own buttons.

The folder picker's heading covered five folders as Shift and Tab went back
up its list.

All three are fixed:

- **The page.** As it scrolls focus into view, the page leaves room above
  for the top bar and the banner, and below for the warnings. Each is
  measured as it is drawn, since each changes height with its words and the
  window's width.
- **The folder picker.** Each picker leaves room for its heading the same
  way.
- **The warnings.** A warning already showing is not stacked again. It is
  shown once, for seven seconds from the last time it came, and says how many
  times it came. The count matters as well as the room: the warnings are a
  live region, and a message that came again unchanged would not be
  announced again.

> **2026-12 ([Amendment 31](#amendment-31-2026-12--a-toast-stays-until-the-person-lets-it-go)).** A warning is no
> longer taken away after seven seconds. It stays, shown once with its count,
> until the person lets it go.

**What it is not.** Only whether focus can be seen once it lands. These are
not checked:

- whether focus moves in an order that makes sense (2.4.3);
- where focus goes after an action replaces what had it;
- reflow (1.4.10).

A covering element that lets a pointer through is not seen by the check,
since the browser does not hit it. Neither is the manual audit done.
NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 7](#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide)).** Reflow is now
> checked as well. Focus order and where focus goes after an action still are
> not.

## Amendment 7 (2026-12) — the console fits a window 320 pixels wide

[Amendment 6](#amendment-6-2026-12--what-the-keyboard-moves-to-is-never-hidden-behind-what-stays-over-the-page) asked whether the keyboard's place
can be seen. This amendment asks whether the console can be read at four
times the size, or on a narrow screen, without scrolling both ways. It builds
the audit's seventh rule, WCAG 2.2's reflow (1.4.10), and fixes what it
found.

**The rule.** The console is laid out in a window 320 CSS pixels wide, which
is what a window 1 280 pixels wide shows at four times the size. Three things
are reported:

- the page itself scrolling across;
- a box that scrolls across, unless it holds a table, since a table's rows
  and columns are the two-dimensional layout the criterion excepts;
- anything shown that reaches past the window's edge, or past the edge of a
  box that cuts it off. Anything shown is a control, an image, or an element
  with words of its own.

What lies behind an open modal dialog is not judged item by item, since
nothing reaches it until the dialog closes. The page's own width still is,
since the dialog closes onto it.

`Web.DomTests/ReflowDomTests` lays out, in a window 320 by 640:

- every view, once its data has come;
- every view under the banner saying the service stopped answering, with the
  banner just below the top bar as the page scrolls;
- every step of the new-set wizard;
- an existing set's settings and schedule;
- a snapshot's listing, and a folder in it;
- a run's details;
- the folder picker, at its first level and a folder down.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--a-long-name-or-path-is-shown-whole)).** And the
> overview while a run is under way, whose caption under the meter reached
> past the window. These laid the console out with short names; Amendment 14
> lays it out again with names and paths as long as it may be given.

The check is shown to find:

- the page wider than the window;
- a box that scrolls across, holding words;
- a control wider than the box that cuts it off;
- a control held past the window's edge where scrolling cannot reach it,
  though the page does not scroll across.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room)).** The box that
> scrolls across here held its words in a box of its own. A box scrolling
> its own words across went unseen until Amendment 9, which finds it; the
> console had none.

It is shown to pass:

- a control inside the box that cuts it off;
- a box that scrolls across holding a table;
- anything behind an open modal dialog.

**What it found.** Three causes, 84 findings in all:

- **The top bar's tabs.** In a narrow window the tabs took a row of their own
  and scrolled across it, 729 pixels of tabs in 280. That was a finding on
  every view.
- **Cards side by side.** Cards laid two to a row each kept at least 380
  pixels, wider than the window. In the jobs, configuration, maintenance and
  diagnostics views, cards were cut off at the window's edge and the page
  scrolled across at 400 pixels. Maintenance had 32 things cut off and
  diagnostics 15.
- **Labels kept to one line.** Two of the service settings' labels, at 334
  and 314 pixels, pushed their fields past the window's edge. The
  configuration view scrolled across at 373 pixels even where it showed no
  cards, and so did the page under every dialog opened from it: each step of
  the wizard, a set's settings and schedule, the new destination and its
  folder picker. Labels of the same kind made the wizard's last step and the
  new destination's dialog scroll across inside the dialog itself.

All three are fixed, in a narrow window only:

- **The tabs** wrap onto as many rows as they need.
- **Cards side by side** take at least 380 pixels or the whole row,
  whichever is less, so a narrow window lays them one to a row.
- **A label** wraps its words.

The bar grows as its tabs wrap, so the banner can no longer sit at a fixed
96 pixels down. It is held just below the bar, by the bar's height as drawn.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room)).** The tabs now
> wrap at every width, not only in a narrow window: with the text spaced out
> as WCAG's text spacing asks, a wide window could not hold them on one row
> either.

**What it is not.** Only whether the console fits a window 320 pixels wide.
These are not checked:

- whether focus moves in an order that makes sense (2.4.3);
- where focus goes after an action replaces what had it;
- whether text stays readable with more space between its lines, words and
  letters (1.4.12).

The console is laid out with what the tests give it. A name or path longer
than theirs, with nowhere to break, is not tried. Neither is the manual audit
done. NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 8](#amendment-8-2026-12--focus-an-action-takes-away-is-given-back)).** Where focus
> goes after an action is now checked as well. Focus order and text spacing
> still are not.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room)).** Text
> spacing is now checked as well. Focus order still is not.

> **2026-12 ([Amendment 11](#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads)).** Focus
> order is now checked as well. The tabs were given their line in a narrow
> window by moving them after the buttons in the bar's layout, while the
> markup has them first. They now wrap in the markup's order.

> **2026-12 ([Amendment 42](#amendment-42-2026-12--a-person-can-hold-the-consoles-figures-still)).** The controls at the bar's end now
> wrap as well. With the button that holds the figures still among them,
> they no longer fit one line of a window 320 pixels wide.

> **2026-12 ([Amendment 44](#amendment-44-2026-12--the-audit-walks-what-the-installations-owner-sees)).** A notice carrying more than one
> control did not fit either, and no walk at that width had shown one until
> the owner's claim was walked. A notice's controls now go beneath its words
> where the row has no room for them beside.

## Amendment 8 (2026-12) — focus an action takes away is given back

[Amendment 7](#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide) asked whether the console fits a narrow window.
This amendment asks where focus is left once something the keyboard did has
finished. It builds the audit's eighth rule, from WCAG 2.2's focus order
(2.4.3), and fixes what it found.

**The rule.** Whatever a keyboard does in a view, focus is left somewhere it
can go on from, never on the page itself. From the page itself the next Tab
starts again at the top bar, so whoever pressed the control loses their
place. The control that had focus is given focus back if it is still there.
If it is not, the one now at its place in the view's order gets focus.

A person who moves focus away themselves is left where they put it. That
means pressing on words or space, which take no focus, outside an open
dialog.

`Web.DomTests/FocusAfterActionDomTests` holds:

- **Every action.** Every control a view offers is pressed from the keyboard
  in turn. Any dialog it opens is closed with the dialog's own Cancel or
  Close, again from the keyboard. Focus is then looked for.
- **A run's details.** They are closed after the jobs view drew itself again
  with a newly started job above their button, and after a press on the
  dialog's own words. Focus goes back to that button, not to whatever now
  sits at its old place.
- **Notices.** A notice acknowledged gives focus to the next notice. The
  last one acknowledged gives it to the control before the list.
- **A press elsewhere.** While a check is running, a press on a view's
  heading leaves focus off the check's button once the check is done.

**What it found.** Focus was left on the page itself after 13 of the
actions the views offer, and after a notice was acknowledged.

Twelve were actions that disable their control while their work runs, which
the browser answers by taking focus off it:

- syncing a set's destinations;
- cancelling a job;
- acknowledging all notices;
- looking for a destination's backups;
- saving the service settings;
- verifying;
- the full health check;
- verifying a destination;
- syncing now;
- a retention dry run;
- applying a log level;
- downloading the diagnostic bundle.

The thirteenth was a run's details. The jobs view draws itself again every
few seconds, so by the time the dialog closed, the button that opened it
had been replaced. The browser gives focus back only to the element that
had it.

Acknowledging a notice removes its control, so focus had nowhere to go.

All are fixed by one rule:

- The place focus last had in a view is kept as it moves.
- When an action's work ends, and when a dialog closes, focus is given back
  to that place if it has been lost to the page.
- The control is found again by what it does. Failing that, the control now
  at its position in the view's order is used.
- A press on what takes no focus, outside a dialog, forgets the place.

**What it is not.** Only where focus is left once an action is done, in the
views. These are not checked:

- whether the order Tab follows through a view makes sense (2.4.3);
- where focus goes within a dialog as its own steps change it;
- whether text stays readable with more space between its lines, words and
  letters (1.4.12).

Neither is the manual audit done. NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room)).** Text
> spacing is now checked as well.

> **2026-12 ([Amendment 10](#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change)).** Where
> focus goes within a dialog as its steps change is now checked as well.

> **2026-12 ([Amendment 11](#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads)).** The order
> Tab follows is now checked as well.

## Amendment 9 (2026-12) — nothing is lost when text is given more room

[Amendment 8](#amendment-8-2026-12--focus-an-action-takes-away-is-given-back) asked where focus is left once an action is done.
This amendment asks whether the console still shows everything when a
reader's own style gives its text more room. It builds the audit's ninth
rule, WCAG 2.2's text spacing (1.4.12), and fixes what it found.

**The rule.** The criterion's spacing is laid over the console's own style,
as a reader's style sheet would be:

- lines 1.5 times the font size apart;
- paragraphs followed by twice the font size;
- letters 0.12 times the font size apart;
- words 0.16 times the font size apart.

The page's policy refuses a style element added to it, so the spacing goes
on through the document's adopted style sheets, which the policy allows.
With the spacing on, two things are reported:

- whatever [Amendment 7](#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide)'s check reports at the window's own
  width: the page scrolling across, a box other than a table's scrolling
  across, or anything cut off at an edge;
- words that no longer fit their box: spilling past it over what is beside
  or below, or cut short where the box hides what does not fit.

> **2026-12 ([Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).** A third is
> reported now: anything shown that fits its own box but reaches above or
> below a box around it that hides what does not fit, rather than scrolling
> to it.

A box's words are those in it directly, or through elements running inline,
which have no box of their own to measure. Where the words lie is read from
the browser's layout of the words themselves, not from the box's scrolling
size. That way a box is judged by its own words and not by a box inside it,
and words reaching past either side or the top count as well as words
reaching past the end. A box that scrolls its words is the reflow check's to
judge.

> **2026-12 ([Amendment 15](#amendment-15-2026-12--a-box-that-scrolls-shows-enough-of-itself-to-read)).** So long as it shows
> three of its own lines: a box that scrolls up and down, holds more than it
> shows and shows less than that is reported, whatever its height.

`Web.DomTests/TextSpacingDomTests` lays out, with the spacing on:

- every view, once its data has come, in a window 1 280 by 800 and in one
  320 by 640;
- in a window 1 280 by 720, the dialogs with the most words in them: an
  existing set's settings and schedule, a new destination and its folder
  picker, a run's details, and a snapshot's listing.

> **2026-12 ([Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).** Every dialog the
> views open, and every step of the new-set wizard, are now laid out too, at
> 1 280 by 800 and at 320 by 640.

The check is shown to space a 16-pixel font's text as the criterion asks: 24
pixels between lines, 1.92 between letters, 2.56 between words and 32 after a
paragraph. It is shown to find:

- words spilling out of a box of fixed height;
- words cut short by a box that hides them;
- words running inline, spilling out of the box they sit in;
- words reaching past the start of their line, and past the top of their
  box;
- a box scrolling words across.

It is shown to pass:

- words that fit, including in a box with a wide border;
- words inside an inline element, judged by their box;
- a box whose only words are in a taller box of its own;
- words no one is shown;
- anything behind an open modal dialog.

**What it found.** One thing, in the wide window only: the top bar's tabs.
[Amendment 7](#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide) let them scroll across their row in a wide window and wrap only
in a narrow one. With the spacing on, the tabs needed 851 pixels and had
718, so in a window 1 280 pixels wide the last of them scrolled out of view
on every view: seven findings. In the narrow window, where they already
wrapped, and in every dialog, nothing was lost.

The tabs now wrap at every width. Nothing else changed.

**And a box scrolling its own words.** Building this check showed a gap in
Amendment 7's. That check looked for a box that scrolls across only among
the boxes around each word, so a box scrolling its own words across went
unseen. It is found now. The console had none, at either width, with the
spacing on or off.

**What it is not.** Only whether anything is lost with the text spaced out,
in the views and the dialogs above. These are not checked:

- whether the order Tab follows through a view makes sense (2.4.3);
- where focus goes within a dialog as its own steps change it;
- the new-set wizard's steps and the other dialogs, with the text spaced
  out.

The console is laid out with what the tests give it. A name or path longer
than theirs is not tried. Neither is the manual audit done. NFR-UX-001 stays
unmet until they are.
> **2026-12 ([Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).** The new-set
> wizard's steps and every dialog the views open are now checked with the
> text spaced out.

> **2026-12 ([Amendment 10](#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change)).** Where
> focus goes within a dialog as its steps change is now checked as well.

> **2026-12 ([Amendment 11](#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads)).** The order
> Tab follows is now checked as well.

## Amendment 10 (2026-12) — focus inside a dialog stays inside it as its screens change

[Amendment 8](#amendment-8-2026-12--focus-an-action-takes-away-is-given-back) gave focus back once an action in a view was done, or a
dialog closed. This amendment asks the same inside a dialog that stays
open: a wizard going on to its next step, a set's settings giving way to
one section, a restore going on to its next question. It builds the
audit's tenth rule, from WCAG 2.2's focus order (2.4.3), and fixes what it
found.

**The rule.** Whatever a keyboard does inside a dialog that leaves the
dialog open, focus is left inside it, never on the page itself:

- The control pressed keeps focus if the dialog's new screen has it, as a
  wizard's Next does.
- Otherwise the new screen's first control gets focus, as it would if the
  dialog had just opened.
- An action that holds its control while its work runs gives focus back to
  that control when the work ends.

`Web.DomTests/FocusInDialogDomTests` holds:

- **Every action.** Each dialog the views open is opened from the keyboard,
  and each control in it is pressed in turn, in a dialog opened afresh
  each time. Where the dialog stays open, focus is looked for inside it:
  23 actions in all.
- **The new-set wizard.** Its Next, pressed from the keyboard, keeps focus
  as the next step is drawn. It keeps it again when the step holds because
  nothing is ticked. Back to the first step gives focus to the name field,
  as that step always has.
- **A screen taking the dialog over.** A set's schedule, opened from its
  settings, gives focus to its first control. So do the settings when the
  schedule is cancelled.

> **2026-12 ([Amendment 12](#amendment-12-2026-12--a-screen-that-gives-way-gives-focus-back-to-the-control-that-opened-it)).** The settings
> no longer give focus to their first control when the schedule is
> cancelled. They give it back to the schedule's Change… button, the
> control that opened it.

**What it found.** Focus was left on the page itself after 10 of the 23
actions:

- the restore wizard's Continue, from either snapshot;
- the new-set wizard's Next;
- each of the six sections a set's settings open;
- confirming a destination's deletion.

A dialog drawn again replaces the control that had focus, and the browser
gives focus back only to the element that had it. A Next that held its
step lost focus too: the control is disabled while the draft is checked,
and the only place kept was the view's, behind the dialog, which a modal
dialog makes unreachable.

All are fixed by one rule:

- An open dialog keeps the place focus last had inside it, beside the
  view's.
- When an open dialog is drawn again, and when an action's work ends, focus
  lost to the page goes to that place: the same control if the new screen
  has it, otherwise the screen's first control.

**What it is not.** Only where focus is left inside a dialog that stays
open. These are not checked:

- whether the order Tab follows through a view makes sense (2.4.3);
- actions past a dialog's first screen, beyond the wizard and the settings
  above;
- whether focus goes back to the control that opened a screen once that
  screen gives way: Cancel on a section gives focus to the settings' first
  control, not to the section's button;
- the new-set wizard's steps and the other dialogs, with the text spaced
  out (1.4.12).

Neither is the manual audit done. NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 11](#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads)).** The order
> Tab follows is now checked as well.

> **2026-12 ([Amendment 12](#amendment-12-2026-12--a-screen-that-gives-way-gives-focus-back-to-the-control-that-opened-it)).** So is where focus
> goes when a screen gives way to the one that opened it, for a set's
> sections and the step that confirms a material edit.


> **2026-12 ([Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).** The new-set
> wizard's steps and every dialog the views open are now checked with the
> text spaced out.

> **2026-12 ([Amendment 34](#amendment-34-2026-12--the-folder-picker-keeps-the-keyboards-place-and-says-when-it-is-open)).** The folder
> picker's own actions, past the first screen of the dialog it sits in, are
> now checked as well: opening a folder, going up, choosing one, and a
> listing refused.

> **2026-12 ([Amendment 48](#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it)).** The restore wizard's Continue is now
> named Next ›, as the new-set wizard's is. It is the same control.

## Amendment 11 (2026-12) — Tab moves through the console in the order it reads

[Amendment 10](#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change) kept focus inside a dialog as its screens change. This
amendment asks whether the order Tab follows makes sense: whether someone
moving through a view or a dialog from the keyboard meets its parts in the
order they read. It builds the audit's eleventh rule, WCAG 2.2's focus order
(2.4.3), and fixes what it found.

**The rule.** The console reads left to right and down the page. Each press
of Tab is judged where the two controls part: at the nearest element holding
both, between the part of it holding the control left and the part holding
the control reached.

- The move reads forward when the part reached begins below where the other
  ends, or to the right of where it ends.
- It reads backward when it goes up, goes back to the left along a line, or
  lands within the part it left.
- Moving into a control held inside the last reads forward.
- A tabindex above zero puts a control ahead of the page's own order wherever
  it stands. It is reported however the layout falls.

Judging where the controls part, rather than control to control, lets a
column on the right begin higher than the foot of the column on its left. It
also finds a whole group the layout has lifted above the controls that come
before it.

`Web.DomTests/TabOrderDomTests` presses Tab through the console, at 1 280 by
800 and at 320 by 640:

- every view, from the top of the page to its end, once its data has come;
- an existing set's settings and schedule, a new destination and its folder
  picker, a run's details and a snapshot's listing, each from its first
  control until Tab leaves it, as it does past a modal dialog's last
  control;
- every step of the new-set wizard, the same way.

The check is shown to find:

- a move up the page;
- a move back to the left along a line, also between controls whose parts
  draw no box of their own;
- a group the layout lifts above the group before it and to the right of its
  last control, as a top bar that wraps its tabs onto a line of their own
  can. Judged control to control, that move would read as a step into a
  column on the right;
- a control a tabindex puts ahead.

It is shown to pass:

- a line;
- a line that wraps;
- a column beside another that begins higher than its foot;
- a control held inside another.

**What it found.** One cause, found in every view at 320 pixels. To give the
tabs a line of their own in a narrow window, [Amendment 7](#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide) moved them last
in the bar's layout, below the sign-out and theme buttons. The markup has
the tabs first. Tab went through all seven tabs and then back up to the
buttons above them. At 1 280 pixels, in every dialog and at every step of
the wizard, Tab already moved forward.

In a narrow window the bar's parts now wrap in the markup's order: the
name, the tabs, then the buttons on a line of their own. At 320 and 400
pixels the buttons already had a line of their own, under the name, so the
bar keeps its height: 240 and 203 pixels. From 480 to 720 pixels the name
and the buttons shared a line, and the bar is one line taller: 134 pixels
became 167. Wider windows lay the bar out as before. Keeping the buttons on
the name's line would mean putting them before the tabs in the markup, and
in a wide window, where they sit to the right of the tabs, Tab would then
go back to the left.

**What it is not.** Only whether each press of Tab moves forward, in the
views, dialogs and wizard steps above. These are not checked:

- whether the order makes sense beyond reading forward: that a column on the
  right is meant to be read after the one on its left is for the manual
  audit;
- dialogs past their first screen, beyond the wizard and a set's schedule;
- whether focus goes back to the control that opened a screen once that
  screen gives way;
- the new-set wizard's steps and the other dialogs, with the text spaced
  out (1.4.12).

Neither is the manual audit done. NFR-UX-001 stays unmet until they are.

> **2026-12 ([Amendment 12](#amendment-12-2026-12--a-screen-that-gives-way-gives-focus-back-to-the-control-that-opened-it)).** Where focus goes
> when a screen gives way to the one that opened it is now checked as well,
> for a set's sections and the step that confirms a material edit.


> **2026-12 ([Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).** The new-set
> wizard's steps and every dialog the views open are now checked with the
> text spaced out.

> **2026-12 ([Amendment 45](#amendment-45-2026-12--the-consoles-words-are-read-in-the-order-they-are-drawn)).** The words the keyboard never
> reaches are now held to the same order: every run of words on show is
> read in the order it is drawn, in the views, the dialogs and the
> new-set wizard, at 1 280 and 320 pixels wide.

## Amendment 12 (2026-12) — a screen that gives way gives focus back to the control that opened it

[Amendment 10](#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change) kept focus inside a dialog as its screens change,
giving a new screen's first control focus when the control pressed was
gone. This amendment asks where focus goes when a screen opened over
another gives way to it again. Two kinds of screen do: a section of a set's
settings, cancelled or saved, and the step that confirms a material edit,
left by Back to editing. It adds the audit's twelfth rule, from WCAG 2.2's
focus order (2.4.3), and fixes what it found.

**The rule.** A screen opened over another gives focus back, when it gives
way, to the control that opened it:

- A section of a set's settings, cancelled or saved, gives it back to the
  section's Change… or Rename… button.
- The step that confirms a material edit, left by Back to editing, gives it
  back to Confirm changes.

A screen that takes the dialog over still gives focus to its first control,
as Amendment 10 has it, and the confirm step now does too. The confirm step
hides the settings beneath it rather than replacing them, so that Back to
editing loses nothing. Confirm changes is hidden with them, and focus is
never given back to a hidden control.

`Web.DomTests/FocusInDialogDomTests` holds:

- **Every section.** Each of the seven sections of a set's settings is
  opened from the keyboard and left, once by Cancel and once by Save. Focus
  must then be on the button that opened it.
- **The confirm step.** A rule added under Exclusions is a material edit,
  so Confirm changes opens the step that states it. Focus must be inside
  the step once it opens, and still there after the service's comparison
  draws it again. Back to editing must give focus back to Confirm changes.

**What it found.**

- Every section but Rename gave focus to the settings' first control, the
  Rename… button, whether cancelled or saved: 12 of the 14 ways out. Rename
  passed only because its own button is that first control.
- The confirm step left focus on the page itself as it opened. Nothing gave
  it focus once Confirm changes was hidden beneath it.
- Back to editing left focus on the page itself too: the button went with
  the step, and nothing gave focus back.

**The fix.**

- Each section, and the confirm step, keeps the place of the control that
  opened it. Giving way gives focus back to that place.
- The confirm step gives focus to its first control as it opens, and again
  each time the comparison draws it.
- Focus lost inside a dialog is never given back to a hidden control: the
  place kept for it, Confirm changes, is hidden beneath the confirm step.

**What it is not.** Only screens opened over another, in a set's settings.
These are not checked:

- Back in the new-set wizard, the restore wizard and first-run set-up,
  which go to an earlier step rather than giving way to a screen opened
  over it, and keep Amendment 10's rule;
- dialogs past their first screen, beyond a set's settings, its sections,
  its confirm step and the new-set wizard;
- the new-set wizard's steps and the other dialogs, with the text spaced
  out (1.4.12).

Neither is the manual audit done. NFR-UX-001 stays unmet until they are.


> **2026-12 ([Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room)).** The new-set
> wizard's steps and every dialog the views open are now checked with the
> text spaced out.

## Amendment 13 (2026-12) — nothing is lost in any dialog or wizard step when text is given more room

[Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room) laid WCAG's text spacing over every view and the six
dialogs with the most words in them. This amendment lays it over every
dialog the views open and every step of the new-set wizard. Building it
showed that the check could not see content cut off above or below by a box
around it, and the check now can.

**The rule, widened.** With the spacing on, a third thing is reported beside
Amendment 9's two: anything shown, a control or an element with words of its
own, that fits its own box but reaches above or below a box around it that
hides what does not fit, rather than letting it be scrolled to. The nearest
box around it that does not let its overflow show decides. One that scrolls
lets the content be reached; one that hides it loses it. The reflow check
looks only across, and Amendment 9's check measured only a box's own words.
A box whose words fit it, sitting past the foot of a box that hid it, went
unseen by both.

`Web.DomTests/TextSpacingDomTests` now lays out, with the spacing on, at
1 280 by 800 and at 320 by 640:

- every dialog the views open, each opened from the keyboard by the control
  that opens it: 20 at each size;
- every step of the new-set wizard.

The check is shown to find words in a box of their own cut off below, and
above, by a box around them that hides them. It is shown to pass the same
words in a box that scrolls them.

**What it found.** One loss, and only where the browser draws the console's
words with a wider face. A warning's item was laid out as a row, so each
piece of markup in it took a column of its own, and the columns together
could be wider than the item. In the dialog that makes a set write-only, at
320 pixels with the spacing on, the warning's bold sentence ended 26 pixels
past the dialog's edge, and the dialog scrolled across by 5. CI's browser
draws with DejaVu Sans and found it. The machine this was built on draws
with a narrower face, and found nothing until that face was hidden from it.
A warning's sign now hangs in the item's padding, and all that follows it,
words and markup alike, runs as one block of text. With that, every dialog
and every wizard step keeps all it shows at both sizes, in either face.

> **2026-12 ([Amendment 15](#amendment-15-2026-12--a-box-that-scrolls-shows-enough-of-itself-to-read)).** Not every
> step. From the destinations step on, in a window 320 by 640 with the
> spacing on, the wizard left its step 4, 23 and 61 pixels between the row of
> steps and the note on what Create leaves. All of it stayed within reach by
> scrolling, which this check allowed. The note now scrolls with the step,
> and a box that scrolls must show three of its own lines.

Two changes that would lose content went unseen until the check was
widened: a dialog, or the wizard's body, that hides what does not fit rather
than scrolling to it. Each is found now, and so is a dialog's title kept to
one line.

**What it is not.**

- dialogs past their first screen, beyond a set's settings, the new-set
  wizard and the six of Amendment 9;
- a name or path longer than the tests give;
- the manual audit.

> **2026-12 ([Amendment 14](#amendment-14-2026-12--a-long-name-or-path-is-shown-whole)).** A name or a
> path as long as the console may be given is now laid out, in every view,
> every dialog the views open, a set's settings, the new-set wizard, a
> snapshot's listing and the folder picker, and shown whole.

NFR-UX-001 stays unmet until they are.

## Amendment 14 (2026-12) — a long name or path is shown whole

[Amendment 7](#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide) and [Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room)
laid the console out with the short names their tests gave it: a set called
docs, a destination called vault, folders called data and photos. A person
names a set and a destination as they like, and a folder or a file can have
a name of 255 characters with nowhere for a line to break. This amendment
gives the console names that long.

**The rule.** A name or a path the console is given is shown whole. With it,
the console fits a window 320 pixels wide and loses nothing with its text
spaced out, by the checks of Amendments 7, 9 and 13: nothing reaches past
the window or past a box that hides it, nothing scrolls across but a table
in a box of its own, and no words are cut short, spill out of their box or
are cut off above or below.

`Web.DomTests/LongNamesDomTests` gives the console:

- a set and a destination each named with 64 letters and no space;
- the machine named with 63, the most one part of a host name holds;
- folders and files named with 255, the most a common file system holds in
  one name, and a path two such folders deep, as a set's root, a
  destination's path, an exclusion rule, a notice, a failed run's detail, a
  line of the log and the file a run is reading.

It lays them out in a window 320 by 640, and with the text spaced out at
320 by 640 and at 1 280 by 800:

- every view;
- every dialog the views open, each opened from the keyboard;
- a set's settings, section by section;
- every step of the new-set wizard, with the long name typed, the long
  folder ticked and the long destination chosen;
- a snapshot's listing and a folder in it, and the folder picker at its
  first level and a folder down.

**What it found.** In a window 320 pixels wide, a long name or path reached
past the window wherever it was shown. On the overview, the line under a
set's name made the page scroll across at 3 765 pixels, and the set's and
its destination's names reached past the window's edge. So did the
configuration view's cards, their headings and their destination chips; the
heading of the card for a run under way; and in dialogs the title, the line
under it, labels, the summary of what is chosen and the destinations to
choose from. A rule's chip held its pattern on one line, 1 936 pixels wide
in a dialog of 278. The selection tree, and the line naming the file a run
is reading, cut a long name short. With the text spaced out the same
happened at 1 280 pixels: the line under a set's name made the page scroll
across at 4 737 pixels, and a run's dialog title, a rule's chip and the
selection tree lost what they held.

One finding had nothing to do with length. While a run was under way, the
caption under the overview's meter kept to one line and reached 454 pixels
in a window 320 wide. No reflow test had shown the overview with a run under
way. `Web.DomTests/ReflowDomTests` now does, and holds the meter to at least
half its row: squeezed in beside the meter instead, the caption left it no
room at all.

**The change.**

- What carries a name or a path breaks it where it must, rather than reach
  past its box: in the overview a set's and a destination's names and the
  line under a set's name; a card's heading and chips; a dialog's title, the
  line under it and its labels; the summary of what is chosen and the
  destinations to choose from; the selection tree; the file a run is
  reading.
- The selection tree and the file a run is reading wrap a long name rather
  than cut it short. The file a run is reading is still shortened in its
  middle first, as it was.
- A chip wraps what it holds.
- In a window too narrow for both, the caption under the overview's meter
  takes a line of its own beneath it.

The break is kept to what carries a name or a path. Laid on everything, it
moved ordinary words: in a window 320 pixels wide a destination's facts,
which stand a few pixels into the padding of their box, broke words in two
to keep inside it. Laid where it is, it moves nothing with the names the
other tests give. Every view and every dialog the views open lays out the
same under the old style and the new, at both sizes, with the text as it is
and spaced out, but for the caption under the meter.

**What it is not.**

- a path the console shortens in its middle on purpose: the file a run is
  reading, which changes faster than it could be read whole, and the
  folders listed on the first screen of a set's settings, which the section
  they open shows whole;
- a table, which keeps its words and scrolls in a box of its own, as the
  reflow criterion allows;
- dialogs past their first screen, beyond a set's settings, the new-set
  wizard, a snapshot's listing, the folder picker and the six of Amendment 9;
- the manual audit.

NFR-UX-001 stays unmet until they are.

## Amendment 15 (2026-12) — a box that scrolls shows enough of itself to read

[Amendment 9](#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room) left a box that scrolls its words to the reflow check, and
[Amendment 13](#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room) let a box that scrolls keep what it does not show. Both
are right about reach: whatever such a box holds, a person can scroll to.
Neither asked how much of it the box shows. A box squeezed by what is held
still around it can keep all it holds in reach and show a sliver of it.

**The rule.** A box that scrolls up and down shows at least three of its
own lines. `Web.DomTests/TextSpacing`, the check every test of Amendments 9,
13 and 14 runs, reports a box that holds more than it shows and shows less
than that. It judges the box whatever its height, even one too thin to
count as shown by the other checks. Its own test gives it:

- a box that shows 30 pixels of 24-pixel lines, which it reports;
- one that shows 1 pixel, which it also reports;
- a box that scrolls and shows three lines, which it passes.

**What it found.** The new-set wizard holds its heading, its row of steps
and its buttons still, and scrolls only the step between them. From the
destinations step on, a note saying what Create leaves stood still too,
between the step and the buttons. In a window 320 by 640 with the text
spaced out, the row of steps took 144 pixels and the note 169, which left
the step:

- 4 pixels at the destinations step;
- 23 at the exclusions step;
- 61 at the retention step.

Three lines there are 68. It was so in both the face CI draws with and the
build machine's.

The long names of [Amendment 14](#amendment-14-2026-12--a-long-name-or-path-is-shown-whole) found it first. On CI, a destination's
checkbox lay outside the 4 pixels and could not be clicked. Amendment 13's
test passed only because its shorter name kept the checkbox inside them.

**The change.** The note scrolls with the step, at its end. In a window 320
by 640 with the text spaced out, every step from the sources step on now
shows 202 pixels, or 184 at the last step in CI's face.

**What it is not.**

- a box that scrolls across, which the reflow check already judges;
- a box held to a height that is too small without the spacing, which no
  test has found;
- the manual audit.

NFR-UX-001 stays unmet until it is done.

## Amendment 16 (2026-12) — what the console says in answer to an action is heard

The thirteen rules of Amendments 1 to 15 judge what the console shows and
where focus goes. None asked whether a person who cannot see the page hears
what it says back. WCAG 2.2's success criterion 4.1.3 asks that a status
message, one that tells a person how what they did went and is not given
focus, be one that assistive technology can present without it.

**The rule.** The fourteenth: a message the console writes into the page in
answer to an action, where focus does not go, lands in a live region the
page had before the action. A screen reader announces a change inside a
live region it already knows. A region written into the page together with
its message is, to it, part of the page appearing, and is commonly not
announced at all.

`Web.DomTests/StatusMessages` takes note of the live regions on the page
before the action. After it, it says why a message would not be heard:

- it is in no live region;
- the live region around it is turned off;
- it is hidden from assistive technology;
- its live region was written with it.

Its own test gives it a message of each kind, which it reports, and a
message in a status region and one in a polite region that stood before,
which it passes.

A message said again is written again. The same refusal a second time is a
fresh line in its region, not the first one left standing, so it is heard a
second time.

`Web.DomTests/StatusMessagesDomTests` holds the rule where the console
refuses a person in answer to what they did: applying retention, deleting a
snapshot and unlocking a backup, each with a passphrase that opens nothing,
and each twice.

**What it found.** None of the three refusals was heard.

- Retention's and the deletion's were written into a box beside the
  passphrase that no live region carried.
- The passphrase gate drew itself afresh with its refusal in it, so the
  message arrived with the dialog it sat in. Focus moved to the new
  passphrase field, and a screen reader read the field.

**The change.** The retention and deletion dialogs' boxes are alert regions
from the dialog's opening. The gate keeps an alert region from its opening
too, and a refusal is written into it rather than the gate drawn again; the
passphrase field is emptied and given focus, as the gate drawn again did.

The console's toasts, its word on whether the service is reachable and the
banner shown while it is not were live already.

**What it is not.**

- what the console says as a person types or ticks: a set's defects and
  warnings, the schedule's next runs, the summary of what is ticked, the
  preview of what a backup would capture, the passphrase meter and the
  match under it at set-up, and the report beside the volume snapshot's
  tick. None is in a live region yet. Each needs to be said once as it
  changes, not again with every answer that changes nothing;
- a message that takes focus, or a dialog that opens, which a screen
  reader reads as focus moves;
- the manual audit, which hears the console through a screen reader.

NFR-UX-001 stays unmet until they are done.

## Amendment 17 (2026-12) — what the console says as a person types or ticks is heard, once as it changes

[Amendment 16](#amendment-16-2026-12--what-the-console-says-in-answer-to-an-action-is-heard) made the fourteenth rule and
held it where the console refuses a person. It left out what the console
says while a person is still typing or ticking, because each of those
messages needs saying once as it changes, not again with every answer that
changes nothing.

**The rule.** The fourteenth rule now holds what the console says as a
person types or ticks: each message lands in a live region the page had
before. And a live region is written only when what it says changes. A
screen reader announces each change inside a live region, so a region
written again with the words it already holds says them again.

`Web.DomTests/StatusMessages` now also counts the changes made inside each
live region from the moment it takes note of the page. Its own test:

- writes the same words into a status region twice, which it counts twice;
- leaves another status region alone, which it counts as unchanged;
- changes what no live region carries, which it counts nowhere.

`Web.DomTests/StatusMessagesDomTests` holds the rule in two places.

- **In the new-set wizard.**
  - Ticking a folder says what is ticked and what a backup would capture.
  - Choosing a destination the service refuses says why.
  - At the last step, changing the schedule says the next runs, and ticking the volume snapshot says what each root would get. Each writes nothing else again.
- **At set-up.**
  - Typing the passphrase says what was found of it.
  - Typing a confirmation that differs says so.
  - A further letter, which changes neither, writes neither.
  - The first account's password works the same way: its rules are said, then the mismatch, and a further letter writes nothing.

**What it found.** None of these was in a live region:

- a set's defects and warnings, under each section of a set's settings and
  each step of the wizard;
- the schedule's next runs;
- the summary of what is ticked, and the preview of what a backup would
  capture;
- the report beside the volume snapshot's tick;
- the findings under the set-up meter, and the line saying the two
  passphrases do not match;
- the rules under the first account's password.

Some were also written again when nothing had changed:

- the set-up steps wrote their findings, the mismatch line and the
  account's rules at every keystroke in any field;
- a set's defects, warnings, next runs and volume report were written at
  every answer to the draft, whether they had changed or not.

**The change.**

- Each of these messages sits in a status region from the moment its
  section, step or screen is drawn.
- Each is written through one function, which writes a region only when
  its words differ from what that function last wrote there.
- The set-up step draws its meter apart from its findings, so the meter
  can follow each keystroke while the findings are said only when they
  change.
- A refusal in answer to an action, under Amendment 16, is still written
  afresh each time, since the same refusal twice is two answers.

**What it is not.**

- The summary of what is ticked and the live preview already change
  whenever they are written. The summary is drawn again only when what is
  ticked or the rules change, and the preview is asked only for a
  selection it has not shown. So their tests hold only that each is heard.
- The sign-in screen's refusal, which draws the whole screen again with
  it, as the passphrase gate did before Amendment 16. That is the next
  change.
- The manual audit.

NFR-UX-001 stays unmet until they are done.

## Amendment 18 (2026-12) — a refusal at sign-in is heard, and the screen keeps what a person types

[Amendment 17](#amendment-17-2026-12--what-the-console-says-as-a-person-types-or-ticks-is-heard-once-as-it-changes) left one refusal for this change: the
sign-in screen's.

**What it found.** The sign-in screen drew itself again each time the
console drew it. That happened after each attempt, and every thirty seconds
while nobody is signed in, when the console asks the service again. So:

- a refusal arrived with the screen drawn around it, in no live region a
  screen reader already knew;
- every thirty seconds, a password being typed was wiped and focus moved
  back to the name.

**The change.** The screen is drawn once for what it asks: signing in, or
creating the first account. It is drawn afresh only when that changes or
after the screen was put away. Everything else is patched into it:

- a refusal lands in an alert region the screen was drawn with. It is
  written through the function of Amendment 17, and each attempt empties
  it, so every refusal is said, and one still standing is not said again
  when the service is asked again;
- the button says it is working while an attempt runs;
- after an attempt, the password is emptied and focus goes to the name, as
  the screen drawn again left them.

A person who is typing when the service is asked again keeps what they
typed and where they typed it.

The tests that hold this:

- `Web.DomTests/StatusMessagesDomTests` holds the refusal: it is heard, it
  is said again at a second attempt, and it is not said again when the
  service is asked again while a password half typed stays as it was;
- `Web.DomTests/SignInDomTests` holds that signing out draws the screen
  afresh, naming nobody.

**Found beside it.** Once a person began typing, the set-up meter's bar
filled the meter whatever the score, so only its colour told a weak
passphrase from a strong one. The CSP permits the bar's width only as a
value set after drawing. The patch that redraws the meter as a person types
drew the bar without setting it, and the bar, a block with no width of its
own, filled the meter. The patch now sets the width, held by
`Web.DomTests/SetupCeremonyDomTests`.

**What it is not.** The manual audit. NFR-UX-001 stays unmet until it is
done.

## Amendment 19 (2026-12) — a group of choices is named, and a label labels what it stands over

The fifteenth rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's info and relationships (1.3.1): what the
console lays out for the eye as belonging together, it says belongs
together. Two parts of it can be judged by a machine:

- each radio button sits with the others of its name in a group, and the
  group has a name: the words the console shows over the choices, or, where
  it shows none, what they choose;
- each label the console shows labels a control.

A screen reader moving into a group of radio buttons says the group's name.
Without one, "every 12 hours" is heard with nothing to say it is when to back
up. A label is said with the control it labels, so one that labels nothing is
heard, if at all, as words on their own.

`Web.DomTests/Structure` reads the groups from the accessibility tree
Chromium builds, which computes a group's name as a screen reader would hear
it. It reads a label's control as the browser itself gives it. It judges only
what is shown, and behind an open modal dialog nothing. Its own test shows it
finding:

- a radio button in no group;
- one in a group with no name;
- buttons of one name split between two groups;
- a label of nothing, and a label pointing at no field.

It also shows it passing over a group named by its legend, a label of the
field it holds, and whatever an open modal dialog stands over.

**What it found.** None of the console's seven sets of choices was a group:
each was labelled buttons side by side or one under another, and ten labels
labelled nothing.

- Five named a set of choices: a verify's depth, a peer's role, a set's full
  walk, and a restore's source and what to do where a file already exists.
- Five titled a part of a dialog: the new-set wizard's last step titles its
  schedule, and a set's settings title its priority, storage shape,
  online-only files and volume snapshot.
- When to back up and where a restore's files land had no words over them
  that were theirs alone.

**The change.**

- Each set of choices is a group named by the words shown over it. A set of
  choices with no such words is named for what it chooses: "When to back
  up".
- Where the group holds a field as well as the choices, as when to back up
  holds the interval, the full walk holds its interval too, and where the
  files land holds the folder, it is a group rather than a group of radio buttons
  alone. Where the files land is named by the words that open its step.
- The words that title a part of a dialog are a heading one level under the
  dialog's title. The full walk's title is both: it heads its part and names
  its choices.
- Each is drawn as the label over a field was, so nothing a person sees
  changes.

`Web.DomTests/StructureDomTests` holds the rule:

- in every view and every dialog the views open;
- in each section of a set's settings, and every step of the new-set
  wizard;
- in the restore wizard's source and target steps.

> **2026-12 ([Amendment 47](#amendment-47-2026-12--the-restore-wizard-is-read-to-its-result)).** And now in every screen of the
> restore wizard, from its passphrase to its result.

It also checks the names: that each group is found by the name it is heard
by, and that the last step's titles are headings drawn as labels were.

**What it is not.** Tables are not judged here. The console's tables with a
row of headings leave the heading over a column of buttons empty, and
nothing is shown over those columns for the eye either. The snapshot listing
has no row of headings at all, and the two tables that pair a word with a
value mark neither as a heading. Which of these 1.3.1 asks for is not
settled here. Nor is the manual audit: NFR-UX-001 stays unmet until it is
done.

## Amendment 20 (2026-12) — where a person is in the console is said as well as shown

The sixteenth rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's name, role, value (4.1.2) for one state: being
the place a person is. The console draws a person's place in a list with a
mark of its stylesheet:

- the section on show, in the nav along the top;
- the step a wizard is at, in the row of steps over it.

A screen reader hears that place only from `aria-current`. So each item
drawn as the place has to carry it, saying the kind of place it is (`page`
for a section, `step` for a step), and no other item may.

`Web.DomTests/CurrentPlace` reads each such list the console shows, and the
class its stylesheet draws the place with. It judges only what is shown,
and behind an open modal dialog nothing. Its own test shows it finding a
place shown but not said, a place said as the wrong kind, and a place said
but not shown. It passes over a list that says its place, and over one kept
from assistive technology.

**What it found.** Only the new-set wizard said its step. The nav drew the
section on show and said nothing. The set-up ceremony and the restore
wizard drew their step the same way and said nothing either. A person
moving through the nav, or through the steps of either, heard every item
alike.

**The change.**

- The section on show carries `aria-current="page"`. It is taken from every
  other section as the view changes.
- The step the set-up ceremony is at, and the step the restore wizard is at,
  carry `aria-current="step"`, as the new-set wizard's already did.

Nothing a person sees changes.

`Web.DomTests/CurrentPlaceDomTests` holds the rule:

- in the nav at every section;
- in the set-up ceremony at each of its three steps;
- in the new-set wizard at each of its six steps;
- in the restore wizard at each of its six steps.

At each it checks which item is said to be the place.

**What it is not.** A step already passed is drawn in another colour, and
it is not said. Its place before the current step says it. Nor is the
manual audit: NFR-UX-001 stays unmet until it is done.

## Amendment 21 (2026-12) — a field the console refuses says so, and says why

The seventeenth rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's error identification (3.3.1), with name,
role, value (4.1.2) for one state: being refused. When the console refuses
what was typed in a field, it writes why beside the field, and
[Amendment 16](#amendment-16-2026-12--what-the-console-says-in-answer-to-an-action-is-heard)
made those words heard as they arrive. A screen reader that later lands on
the field hears neither that it was refused nor why. It hears both only
when the field is marked `aria-invalid` and is described, through
`aria-describedby`, by what was written.

`Web.DomTests/FieldStates` reads the accessibility tree Chromium builds,
which computes a field's description as a screen reader would hear it. It
finds:

- a field marked refused whose description is empty;
- a field described by an element the page does not have.

It judges only what is shown, and behind an open modal dialog nothing. Its
own test shows it finding each. It passes over a field that says why, a
field marked not refused, one hidden and one behind a modal.

**What it found.** No field the console refuses was marked so, or described
by what the console says of it:

- the passphrase at the gate that opens a backup's names;
- the passphrase that applies retention, and the one that deletes a
  snapshot;
- the name and password at sign-in, and at the first account's creation;
- set-up's passphrase and its confirmation;
- the first account's password and its confirmation, in set-up.

**The change.**

- Each of those fields is described by the slot written beside it: the
  refusal, the passphrase's findings, the account's rules, or "These do not
  match."
- A field is marked refused while what was typed in it stands refused:
  - a passphrase that opens nothing, at the gate, at retention and at a
    deletion. A passphrase that could not be checked is not marked, nor one
    the service then refused for another reason.
  - the name and password at sign-in, together, when the service refuses
    the pair. It says which pair it will not take, not which of the two.
    A service that cannot be reached marks neither.
  - a confirmation that differs from what it confirms, in set-up, until it
    matches.
- The mark is taken away at the next attempt, or as the confirmation comes
  to match.

Words that guide rather than refuse, the passphrase's findings and the
account's rules as a person types, describe the field without marking it.

`Web.DomTests/RefusedFieldsDomTests` holds the rule at each of those
fields:

- before a refusal, it is not marked;
- refused, it is marked, and its description says why;
- tried again and answered otherwise, it is no longer marked.

**What it is not.** It is not a test of every path. If the gate's dialog is
replaced while a passphrase is being checked, a refusal draws the gate
again, and the mark is drawn with it; no test reaches that path. Nor is it
the manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 22 (2026-12) — a table says what each column and row holds

The eighteenth rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's info and relationships (1.3.1) for tables.
[Amendment 19](#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over)
left them aside. A screen reader moving through a table announces each
cell with the headers over it and beside it. So a table with no header
cells reads as a run of unrelated words, and a header cell with no name
announces its column or its row as nothing.

`Web.DomTests/Tables` finds:

- a table shown with no header cells, read from the page;
- a column or row header shown with no name, read from the accessibility
  tree Chromium builds.

A table marked as laid out rather than tabulated is not judged. Only what
is shown is judged, and behind an open modal dialog nothing. Its own test
shows it finding each, and passing over a table that says what it holds,
one laid out, one hidden and one behind a modal.

**What it found.**

- Every column of buttons was headed by an empty cell: in the snapshots
  listing, the restore receipts, the destinations, the pairings, the
  replicas stored here, the pairing invites, a set's folders to adopt and
  the backups at a destination.
- The two tables of labels and values, what this service is and where its
  records go, labelled each row with a plain cell.
- The snapshot browser's listing had no header row at all.

**The change.**

- Each column of buttons is headed "Actions", a name the header carries
  without showing it.
- Each row of a table of labels and values is headed by its label. The
  label is styled as it was, like the value beside it, not like a column's
  header.
- The snapshot browser heads its columns Name, Modified, Size and Actions.

`Web.DomTests/TablesDomTests` holds the rule:

- across every view and every dialog the views open, with the console
  showing a pairing, an invite, a replica stored here, a restore receipt
  and a backup found at a destination;
- in the snapshot browser past its gate.

It also checks each column of buttons by its name, each row by its label,
and that a row's label looks like its value.

**What it is not.** It does not reach the table of a set's folders to adopt, which is drawn only once the adoption ceremony has taken the passphrase; that table is headed as the others are. Nor is it the manual audit: NFR-UX-001 stays unmet
until that is done.

## Amendment 23 (2026-12) — a symbol that only decorates is hidden, and one that carries meaning says it in words

The nineteenth rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's non-text content (1.1.1) for the symbols the
console draws beside its words. A screen reader speaks a symbol by its
Unicode name. So a heading drawn with a pictograph is heard as "page
facing up Receipts", a button drawn with a shield as "shield Back up now",
and an arrow meaning "to" as "right arrow". A symbol beside words that
already say what it shows is hidden from assistive technology. A symbol
that carries meaning of its own is given the words it means.

`Web.DomTests/Glyphs` reads what a screen reader would speak from the
accessibility tree Chromium builds:

- each run of text, including text a style draws;
- each name given by an attribute rather than by content.

Text inside a control or an image named by an attribute is not judged, as
that name is spoken in its place. A symbol is a character from U+2190 on
that Unicode classes as a symbol, an arrow, or the information sign. The
dashes, bullets, quotation marks and textual signs of ordinary prose are
not. A name a person gave, such as a file's, is shown as given and is not
the console's to change. Only what is shown is judged, and behind an open
modal dialog nothing. Its own test shows it finding a symbol in a heading,
a button, a name given by an attribute, text a style draws and prose, and
passing over a symbol hidden, one given words, one inside a control named
by an attribute, one a style draws silently, one hidden from sight, the
signs of ordinary prose, and everything behind a modal.

**What it found.** Across the views and the dialogs they open, and with
nothing yet to show:

- a pictograph before eleven of the maintenance and diagnostics cards'
  headings;
- a symbol before five buttons: back up now, sync destinations, cancel,
  invite a peer, and pair with a remote service;
- the shape before each state's badge, which the badge's words already
  say;
- the picture over each empty state;
- the warning sign a style draws before each warning, the triangles it
  draws on a set's and a destination's disclosure, and the pin it draws
  on a notice;
- the arrow on each of a set's destinations;
- a picture for each entry's kind in the snapshot browser, heard as "file
  folder" or "page facing up" and never as what the entry is.

Reading the console's source found the same where no test then reached:
the folder picker's way up and its folders, the new-set wizard's tree,
the restore wizard's tree and its result's heading, the clock on an entry
gone since the snapshot before, the tick a style draws on a done notice,
the restart button, the arrows of the log level in force and of the peer
receipts, the tick that a destination holds a full backup, the arrows in
the report of a set's edits, and the paired dialog's heading. The format-upgrade report the
service sends said "repository format 11 → 12".

**The change.**

- A symbol that only decorates is drawn inside an element hidden from
  assistive technology. That covers the headings, the buttons, the badges'
  shapes and the pictures over the empty states.
- A symbol a style draws is given empty alternative text, so it is
  silent.
- A symbol that carries meaning is an image named by the words it means:
  an entry's kind as "folder", "file", "link" or "special file", an arrow
  as "to" or, for a log level, "at", and the full-backup tick as "held".
- The report of a set's edits and the service's format-upgrade report say
  "from 3 to 4" and "11 to 12" in words.

`Web.DomTests/GlyphsDomTests` holds the rule:

- across every view, once what it fetched has arrived, and every dialog
  the views open, with an owner signed in and the console showing a peer
  receipt, a log level overridden and a notice acknowledged;
- with nothing yet to show;
- in the snapshot browser past its gate, with an entry gone since the
  snapshot before;
- at each step of the new-set wizard, with a folder opened to show a file;
- at each step of the restore wizard, to its result;
- in the folder picker, a folder in;
- in the confirmation of a material edit to a set.

It also checks the buttons and headings by their words alone, a set's
card open and closed and a destination's opened, and that each symbol
given meaning is named for it.

**What it is not.** It does not reach the pictures the console shows for
a moment while it waits for the service's first answer or for its
configuration, nor the heading of the dialog a finished pairing opens;
each is hidden as the others are. A name a person gave is not judged
apart from the rest, so the tests give none with a symbol in it. Nor is
it the manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 24 (2026-12) — a field that asks for an account name, a password or a passphrase says which

The twentieth rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's identify input purpose (1.3.5) with
accessible authentication (3.3.8). A field that asks a person for their
account name or a secret of theirs says so in the words the HTML standard
gives for filling a form, so that a browser or a password manager can fill
it, or offer to keep what is chosen there. Then nobody has to recall a long
passphrase and type it to get in. Whatever a person pastes, the field
takes.

`Web.DomTests/InputPurpose` reads each field shown:

- a password field says `current-password` for one the person already
  holds, or `new-password` for one they are choosing;
- whatever `autocomplete` a field gives is one the standard names: `on`,
  `off`, or a field's name with only the qualifiers the standard allows
  before it;
- a paste sent to the field is not cancelled.

Which of the two a password field should say, and that an account name
says `username`, is each screen's to state, and its test states it. The
check's own test shows it finding a password field that says `off` and one
that says nothing, a misspelt word, a contact qualifier on an account name,
and a field that cancels a paste. It passes over the rest: a passkey's
word, a section and a shipping qualifier, a typed confirmation that says
`off`, and what is hidden.

**What it found.** The backup's passphrase is asked for again in five
places. Three of them said `current-password`: applying retention,
deleting a snapshot and adopting an archive. The other two said `off`:
the gate to a snapshot's file names, and the restore wizard's first step.
There a password manager was told that nothing it holds belonged.
No field cancels a paste.

**The change.** Both say `current-password`, as the other three do. The
passphrase is still checked in the console process, sent nowhere, and
asked for again next time; a person may now let their password manager
fill it there too.

`Web.DomTests/InputPurposeDomTests` holds the rule:

- the passphrase as one already held at the gate, at the restore
  wizard's first step, to apply retention, to delete a snapshot and to
  adopt an archive;
- at sign-in, the account name as one and the password as one held;
- at the first account's creation, the password as one being chosen;
- at set-up, the passphrase and its confirmation, and the first account's
  name, password and confirmation;
- the passphrase of a set made write-only, as one being chosen;
- and on each of those screens, and adding an object store, every field
  read as above.

**What it is not.** It does not decide what a field asks for that is not
the person's. An object store's access key id and secret are the store's:
the id says `off`, and the secret says `new-password`, which the rule
takes as it stands. The word a typed confirmation asks for says `off`, as
nothing should fill it. Nor is it the manual audit: NFR-UX-001 stays unmet
until that is done.

## Amendment 25 (2026-12) — a control's name holds the words it shows

The twenty-first rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's label in name (2.5.3). A person who drives
the console by speech says the words they see on a control, and a person
who sees the console and hears it too hears each control's name. Both are
let down by a name, set by an attribute, that says something other than
what the control shows. So each control's accessible name holds the words
it shows, whole and in order.

`Web.DomTests/LabelInName` reads each control the browser's accessibility
tree keeps. It takes the name from that tree. It takes the words shown
from the page:

- for a button, a link, a tab or a box drawn as text, its own text;
- for a field, a box, a list, or anything else that holds a value a person
  gives, the text of the labels that label it, as its content is that value;
- for an input drawn as a button, its value.

Only text drawn with a box counts, so words a style hides do not, and nor
do a list's choices, which the browser draws itself. Text inside another
control a label holds, such as a button, is that control's. Case, punctuation and symbols are set aside, as WCAG's
understanding of the rule allows. A field with no label shows no words of
its own to be named by, and is not judged.

The check's own test shows it finding:

- a button named "Close" that shows "Cancel";
- a link named "Help" that shows "Guide";
- an input drawn as a button named "Save changes" whose value is "Apply";
- a field and a box whose labels are not in their names;
- a name that holds a word shown only inside a longer word.

It passes over a name that says more than is shown, a symbol, case and
punctuation, a mark hidden from assistive technology, words a style hides,
a list's choices and a button inside a label, a field with no label, the
hours and minutes a browser draws inside a time field, and a control hidden
or kept from assistive technology.

**What it found.** One field. The new-set wizard's sources step shows its
pattern field under the label "Selection filters (optional)", but the field
was named "New selection filter" by an attribute. A person who said
"selection filters" reached nothing, and a person who heard the field
heard a name the screen does not show.

**The change.** The field takes its name from the label it is shown under.
The exclusions step's field, which has no label in sight, keeps the name
"New exclusion".

`Web.DomTests/LabelInNameDomTests` holds the rule across:

- every view, once what it fetched has arrived, and every dialog the
  views open;
- an existing set's settings, section by section;
- each step of the new-set wizard, with the selection-filter field named
  by its label;
- each step of the restore wizard;
- the folder picker a folder deep;
- sign-in, and set-up through the first account.

**What it is not.** It does not judge whether a name says enough to tell a
control from another; that is the first rule's and the manual audit's. Nor
does it judge a control whose only words are beside it, not in a label: the
schedule's interval and time fields show "every" and "daily at" beside
them, and are named for what they set. Nor is it the manual audit:
NFR-UX-001 stays unmet until that is done.

## Amendment 26 (2026-12) — the page's title says which screen is on show

The twenty-second rule of [NFR-UX-001](../requirements/non-functional.md)'s
automated audit is WCAG 2.2's page titled (2.4.2), with the language of the
page (3.1.1). A tab, a window list and a screen reader arriving at the
page all read its title first. Someone with the console open beside other
work finds it by its title, and someone with more than one machine's
console open tells them apart by it.

**What it found.** The page was titled "FallbackPlan" whatever it showed:
every view, sign-in, the first account's creation, each step of set-up,
and the screen asking for the console's key. Nothing told one screen from
another, or one machine's console from another's.

**The change.** The page's title names the screen on show, then the
product:

- a view by its name, and the machine whose service answers once it has,
  so the snapshots view of a console for "vault-host" is titled
  "Snapshots — FallbackPlan on vault-host";
- an address naming no view by the overview it shows;
- sign-in, the first account's creation, each step of set-up and the
  screen asking for the console's key by their own heading, with no
  machine, as none has answered.

The title follows the screen as it changes: a view chosen, the machine's
answer arriving, a set-up step forward or back, signing in and out. The
page was already declared to be in English, and still is.

`Web.DomTests/PageTitleDomTests` holds the rule:

- every view titled by its name and the machine, with only the machine's
  first answer given, so the title follows the view chosen and not the
  status the console asks for again every few seconds;
- a view before the machine has answered, titled without it;
- an address naming no view, titled as the overview;
- sign-in, then the overview once signed in, then sign-in again after
  signing out;
- the first account's creation;
- set-up's three steps, forward and back;
- the console opened without its key;
- the page's language.

**What it is not.** A dialog opened over a view is part of that view's
page and does not retitle it. Nor is it the manual audit: NFR-UX-001 stays
unmet until that is done.

## Amendment 27 (2026-12) — a control with focus is moved clear of a toast that arrives over it

[Amendment 6](#amendment-6-2026-12--what-the-keyboard-moves-to-is-never-hidden-behind-what-stays-over-the-page)
left room for what stays over the page as focus is scrolled into view. That
room is taken only when focus moves. A toast, or the banner saying the
service stopped answering, that arrives while a control already has focus
lands over it. The control then stays hidden until the keyboard next moves.

**What found it.** The pull request for
[Amendment 26](#amendment-26-2026-12--the-pages-title-says-which-screen-is-on-show)
failed its own CI once, on `Web.DomTests/FocusObscuredDomTests`. With the
banner shown, the configuration view's "Delete…" button was hidden behind the
toasts. The service had stopped answering, so each request the view made came
back as a warning, and one of those warnings arrived just as the Tab walk
reached the button. Six runs here did not meet it; the CI runner did.

**The change.** Whenever the top bar, the banner or the toasts change size,
the page asks whether the control with focus is in the window. If it is, the
page scrolls it into view as far as it must, inside the room it leaves for
them. A control a person has scrolled out of view is left where they put it.

The check now judges where focus lands once the page has drawn twice since
focus moved, as a person would see it, so whatever the page does as it
draws is in place.

`Web.DomTests/FocusObscuredDomTests` holds it:

- a control with focus, in the corner the toasts stand in and just above
  the foot of the window, is moved just clear of a toast that then arrives,
  and no further;
- a control with focus scrolled out of view above the window, or below it
  in a shorter window, stays out of view when a toast arrives.

On the console as it stood, the first was hidden behind the toast in three
runs of three.

**What it is not.** It does not move a control a person has scrolled away
from. Nor is it the manual audit: NFR-UX-001 stays unmet until that is done.

> **2026-12 ([Amendment 49](#amendment-49-2026-12--an-action-asked-about-first-is-named-by-one-word-from-what-opens-the-asking-to-what-does-it)).** The configuration view's Delete… is
> now named Remove…, as the control that carries out the removal is.

## Amendment 28 (2026-12) — focusing or changing a control changes nothing else

The twenty-third rule of NFR-UX-001's automated audit is WCAG 2.2's on focus
(3.2.1) and on input (3.2.2). A control a keyboard reaches changes nothing as
it takes focus. A control a keyboard changes leaves where a person is as it
was: the address, the dialog and the screen it shows, the section of a set's
settings on show, and the gate over the console. It also keeps focus, on
itself or, in a group of choices, on the choice an arrow moved to.

**What was found.** Three boxes lost focus to the page itself as they were
ticked, because ticking each draws again what it sits in:

- a folder in a set's selection tree, in the new-set wizard and in a set's
  settings;
- a destination in a set's settings;
- the acknowledgement on set-up's first screen.

The next Tab then started again from the top of the dialog or the screen.
Nothing changed the address, a dialog or a section as it took focus or as
it was changed.

**The change.** The selection tree, the list of destinations and set-up's
screen each keep the place focus had in them as they are drawn again, as a
view does ([Amendment 4](#amendment-4-2026-12--whatever-a-click-does-in-the-console-a-keyboard-can-do)):
the box drawn in the place of the one ticked is given focus. A field that
changes as focus leaves it is left alone, because by then focus is no longer
in what is drawn again.

A first attempt gave focus back after every change, anywhere on the page.
The check caught it taking focus back from the control a person was moving
to, when a field they had typed in changed as they left it, at the new-set
wizard's first step and the restore wizard's target.

`Web.DomTests/ContextChangeDomTests` holds it. Every control is focused, and
then each one that holds a value is changed: a box by Space, a choice or a
list by an arrow, a field by a character typed or by its own arrows. Each
change is undone before the next. It does this in every view, every dialog
the views open, a set's settings section by section, each step of the
new-set and restore wizards, the folder picker, sign-in, and set-up with the
first account.

The check is shown to find:

- a control that moves the address, moves focus or opens a dialog as it
  takes focus;
- a box whose change moves the address or the section, or brings up the
  gate;
- a box drawn again without focus;
- a list whose change sends focus elsewhere;
- a field that moves focus on as it is typed in.

It is shown to pass over a box drawn again that keeps focus, an arrow moving
among a group's choices, a field that says something as it is typed in, and
a box that shows more as it is ticked.

On the console as it stood, a set's settings, the new-set wizard and set-up
each failed on the boxes above. All twelve mutants were killed: three that
draw the tree, the destination list or set-up's screen without keeping
their place, and nine in the check. Those nine leave the address, the
dialog, the section or the gate unjudged, leave focus unjudged as a control
takes focus or is changed, leave a change of context on input unjudged,
hold a choice to itself under an arrow, or try controls that are hidden.

**What it is not.** It judges only the states the suite visits, and only a
keyboard's way of focusing and changing each control. Nor is it the manual
audit: NFR-UX-001 stays unmet until that is done.

## Amendment 29 (2026-12) — what cannot be had back is asked first

The twenty-fourth rule of NFR-UX-001's automated audit is WCAG 2.2's error
prevention for data (3.3.4). Some of what the console does deletes something,
or changes what is kept beyond having it back. The console asks before it
does any of it, in a dialog that names what will go, and does it only once
that is answered. These are:

- deleting a set, a destination or a snapshot;
- letting retention delete;
- letting a restore's run or receipt go;
- revoking an invite or ending a pairing;
- retiring a staging archive;
- re-pointing or acknowledging a replica;
- upgrading a set's format.

A dry run of retention or of a snapshot's deletion changes nothing, and is
not one.

**What was found.** The configuration view's "Revoke" button revoked a
pairing invite the moment it was pressed. A revoked invite cannot be had
back: its code stops working, and pairing later takes a new invite and a new
code. Every other action in the list above already asked first.

**The change.** "Revoke" opens a dialog that names the invite by what it was
called here. It says the invite's code will stop working and that nothing
brings it back, and it offers Cancel and "Revoke the invite". Only the
second revokes the invite; the dialog then closes and the console says it
is done.

`Web.DomTests/ErrorPreventionDomTests` holds it. Every control in every view
is pressed from the keyboard, once what the view fetched has arrived. The
view is drawn afresh with no dialog open before each press, and no press may
send a command from the list above. The sweep is held to reach the controls
that open the dialogs for deleting a set, a destination and a snapshot,
applying retention, letting a receipt go, ending a pairing and revoking an
invite.

Revoking an invite is held to ask first and to name the invite. It sends
nothing when cancelled, and revokes that invite once confirmed. The check is
shown to find a control in a view that deletes a destination as it is
pressed. It is shown to pass over the control that opens the dialog asking
first, and not to count what an earlier press sent.

On the console as it stood, the sweep found the invite's "Revoke", and the
revoke test found no dialog. Eight of nine mutants were killed:

- four in the console: the revoke sent as the view's button is pressed, the
  dialog left open, the invite unnamed, another invite revoked;
- four in the check: nothing counted as a loss, either dry run counted as
  one, and what an earlier press sent kept.

The ninth counts a view's controls without waiting for two readings to
agree, and survives: here the views have drawn their rows by the time they
show as ready. The wait guards a slower runner, and a row it missed would
fail the reach guard rather than pass.

A first sweep counted each view's controls before showing it. That counted
a view not yet drawn, so it pressed nothing in the configuration view and
passed on the faulty console. The reach guard is there for that.

**What it is not.** It does not hold changes a person can set back, such as
a set's, a destination's or the service's settings. Nor does it hold a
notice acknowledged, which stays listed. Cancelling a run stops it without
touching what is kept, and a run can be started again. Nor is it the manual
audit: NFR-UX-001 stays unmet until that is done.

> **2026-12 ([Amendment 49](#amendment-49-2026-12--an-action-asked-about-first-is-named-by-one-word-from-what-opens-the-asking-to-what-does-it)).** A set's and a destination's removal
> are still asked first, but are now named Remove… and Remove where they
> were named Delete…, since neither deletes what is stored. The control that
> opens the end of a pairing is now named End the pairing… where it was
> named Unpair….

## Amendment 30 (2026-12) — a restore source stays open while a person is still choosing

The twenty-fifth rule of NFR-UX-001's automated audit is WCAG 2.2's timing
adjustable (2.2.1). A time limit the console sets must not run out on a
person who is still at it. It may be turned off, lengthened, or warned of
and extended; or it may be longer than twenty hours.

This amendment holds one such limit, which the console sets through the
service. The restore wizard and a look at
a backup's files each open a restore source, which holds a copy of the
backups open, unlocked, in the service while a person chooses. The service
closes a source that nothing has touched for thirty minutes (ADR-0041), so
that one a wizard abandoned does not stay open.

**What was found.** Neither the wizard nor the browser touched its source
while a person read or chose. One who stepped away for half an hour came
back to a refusal: the restore source had expired and had to be unlocked
again.

**The change.** While the wizard or the browser holds a source, the console
lists the top of the backup it shows every ten minutes, which touches the
source. The wizard lists its newest backup until one is chosen. This
happens whether the page is on show or hidden behind another tab. Once the
dialog closes, the source is closed and nothing touches it.

The touching stops twenty hours after the last key or click in the page,
and the source lapses thirty minutes later, as one abandoned. The criterion
asks no more than twenty hours. Every command also renews the service's
session (ADR-0045). Without the stop, a tab forgotten in the background
would hold the source open, and its session in use, for as long as the
session lasts: up to seven days.

**Held by** `Web.DomTests/TimeLimitDomTests`. Each test moves the page's
clock on five minutes at a time. It notes every command that names the
source by the page's own clock, so it measures the gaps themselves rather
than counting steps with no touch, which can fall short of a gap by up to
two steps. Over two hours, the source is held to go less than thirty minutes
untouched in each of these:

- the wizard at the step that chooses a date;
- the wizard at the step that chooses files, with the page on show and
  with it hidden;
- the browser, on show and hidden.

With the page hidden, the page is also held to have stopped polling. Once
each dialog closes, an hour passes with nothing touching the source.

A page left alone is held to touch its source nineteen hours after the
person's last click, and likewise after their last key. Twenty hours after
it, the source goes thirty minutes untouched. That last click or key comes
two hours after the page opened, so a limit counted from the opening fails.

On the console as it stood, all seven tests failed: each source went the
whole two hours untouched. All twelve mutants were killed:

- no touch started;
- the wizard's source, or the browser's, not touched;
- the wizard's touched only once a date is chosen;
- a touch every thirty minutes;
- touches only while the page is on show;
- a source still touched once its dialog closes;
- no limit, or a limit of eight hours;
- the limit counted from the page's opening;
- only a click, or only a key, counted as the person's.

**What it is not.** It does not hold the service's session, which lapses
after eight hours unused (ADR-0045). A page hidden that long, with no source
held, sends nothing, and its session lapses. Whether that costs a person
work, and whether to warn of it, is not judged here. The twenty-hour stop is
the console's: the service sets no such limit, and another client can still
keep a source open by touching it. Nor does it hold the console's other
time limit: a toast, a refusal among them, is taken away seven seconds after
it arrives, whether or not it has been read. Nor is this the manual audit:
NFR-UX-001 stays unmet until that is done.

> **2026-12 ([Amendment 31](#amendment-31-2026-12--a-toast-stays-until-the-person-lets-it-go)).** That other time
> limit is gone too: a toast stays until the person lets it go.
>
> **2026-12 ([Amendment 35](#amendment-35-2026-12--a-console-left-open-keeps-its-session-while-its-person-may-come-back)).** The
> session is judged now: a page hidden renews it while its person may come
> back, and stops twenty hours after their last key or click.

## Amendment 31 (2026-12) — a toast stays until the person lets it go

The twenty-sixth rule of NFR-UX-001's automated audit is WCAG 2.2's timing
adjustable (2.2.1) again, for the time limit Amendment 30 left open. A toast
is what the console says in answer to an action: that it was done, a
warning, or the service's refusal with its reason. Each was taken away seven
seconds after it last came, whether or not anyone had read it.

**What was found.** A person who reads slowly, who was looking at another
part of the screen, or whose screen reader was still speaking, lost what the
console said. For a refusal, that was the only word on why nothing happened.
Seven seconds could not be turned off or lengthened, came with no warning,
and is far short of twenty hours.

A second fault would have grown worse once toasts stayed. A modal dialog
leaves everything outside it inert: nothing there can be focused or pressed.
The toasts were drawn over an open dialog but sat outside it, so a toast
there, a refusal of what the dialog asked among them, could be read but not
reached.

**The change.**

- A toast stays until the person lets it go. Each has a control of its own,
  a button named Dismiss and described by what the toast says, so a screen
  reader announces both. A message that comes again is still shown once,
  with its count (Amendment 6), and the count is part of the description.
- Letting go a toast whose control has focus moves focus to the next
  toast's control. When none is left, focus goes back to where it was
  before (Amendment 8). Focus on a toast is never kept as the place to come
  back to.
- While a dialog is open the toasts sit inside it, still drawn above it,
  where their controls can be reached. They are put back each time the
  dialog moves to another screen, and go back to the page when it closes.
- An open dialog ends above the toasts, in the room the page already leaves
  for them (Amendment 6), so none of them stands over what the dialog holds.

The reflow check (Amendment 7) judged a toast in a dialog by the dialog's
box, and reported its words as cut off. Something fixed to the window, as
the toasts are, is cut off only by the window, so the check now stops at it.
A probe holds this: a button fixed to the window, inside a narrower box that
cuts off its content, was reported as reaching 250 pixels past an edge at
100 by the old check, and fits now.

**Held by** `Web.DomTests/ToastDomTests`, on the page's own clock:

- the toast saying an invite was revoked is still on show an hour later. Its
  control is named Dismiss and described by the toast's words. Pressed from
  the keyboard, it lets the toast go and gives focus back to the control
  that had it;
- two refusals raised over an open dialog sit in the dialog and are still
  there an hour later. Letting the first go from the keyboard moves focus to
  the second's control. A click lets the second go, the dialog stays open,
  and focus is back where it was;
- a toast raised in a dialog is still there once the dialog has moved to
  its next screen, and is let go there;
- a toast already on show when a dialog opens moves into the dialog, where
  its control can take focus, and is back on the page when the dialog closes;
- in a window 800 by 480 with four refusals held, the dialog and the toasts
  do not overlap.

`Web.DomTests/FocusObscuredDomTests` no longer waits out seven seconds. It
holds that a warning that keeps coming is shown once and counted, and that
its control's description ends with the count.

On the console as it stood, all five toast tests failed, and so did the
repeated-warning test. The test of the dialog's room passed at first in a
window 1 280 by 600, so it was moved to 800 by 480, where the toasts stood
58.75 pixels over the dialog. All eleven mutants were killed:

- a toast taken away after seven seconds;
- its control doing nothing;
- the toasts never moved into the dialog, or never moved back to the page;
- a dialog drawn again leaving its toasts out;
- focus on a toast kept as the place to come back to;
- the dialog taking no room from the toasts;
- focus not given back;
- focus never moved to the next toast;
- the control not described by its message;
- the count standing outside the message.

**What it is not.** No limit is set on how many toasts are held. Each
different message adds one, and a person who never lets them go sees the
stack grow, with room left for it. Whether to cap the stack, or to offer a
control that lets them all go at once, is not judged here. Nor is this the
manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 32 (2026-12) — a link among words is marked by more than its colour

The twenty-seventh rule of NFR-UX-001's automated audit is WCAG 2.2's use of
colour (1.4.1), for the console's links. A link set among words that differs
from them only in colour is lost to a person who cannot tell those colours
apart, and to one who sees no colour at all.

**What was found.** Nothing needed fixing. The console has one link inside
a sentence, in the empty overview: "Create one under Configuration". That
link keeps the browser's underline. Every other link stands apart from
words: the section tabs, the run times in the jobs table (each in a cell of
its own), the snapshot browser's entries and crumbs, and the folder
picker's rows. The buttons the console draws as links are underlined only
under a pointer, which would not be enough among words, but none of them
sits among words. This amendment is therefore a guard. It fails the next
change that sets a link among words with only its colour to set it apart.

**The check.** `Web.DomTests/LinksInText` treats as a link:

- an anchor with an address;
- anything given the link role;
- a button the console draws as a link.

A link is among words when letters or digits outside every link share its
line. That means the inline content of the nearest box around the link that
is not itself inline, leaving out anything in that box that is a box of its
own. A link alone on its line, a flex or grid item, or one beside only
punctuation and other links (as a crumb is) stands apart.

A link among words must be marked, as it is drawn, by one of:

- an underline, on it or on an inline box it sits in;
- a line along its foot;
- a weight at least 300 away from its words' weight, or a slant they lack.

A mark that comes only under a pointer does not count, since keyboard and
touch users never bring a pointer. Nothing behind an open modal dialog is
judged.

**Held by** `Web.DomTests/LinksInTextDomTests`, which visits:

- every view, once what it fetched has arrived;
- every dialog the views open;
- the console with nothing yet to show, where the overview's sentence is;
- the snapshot browser past its gate;
- each step of the new-set and restore wizards;
- the folder picker;
- the confirmation of a material edit.

The check is shown to find a link marked by colour alone, a button drawn as
a link, and a link marked only under a pointer. It is shown to pass over a
link that is underlined, one in bold, one ruled beneath, one on a line of
its own, a flex item, crumbs separated by punctuation, and everything
behind an open modal dialog.

Four mutants of the console were each killed:

- the overview's sentence link drawn without its underline;
- every anchor drawn without its underline;
- that link underlined only under a pointer;
- a run time in the jobs table given a word beside it.

**What it is not.** The contrast between a link's colour and the words
around it is not judged. WCAG accepts that contrast, with a mark on focus
and under a pointer, as another way to meet 1.4.1; this rule asks for a mark
beyond colour instead. Colour used to mean anything else, such as a state's
badge, is not judged here. Nor is this the manual audit: NFR-UX-001 stays
unmet until that is done.

## Amendment 33 (2026-12) — what a person entered is there again when they go back

The twenty-eighth rule of NFR-UX-001's automated audit is WCAG 2.2's
redundant entry (3.3.7). In a process of several steps, what a person has
already entered is filled in again when it is asked for again, so nothing
has to be typed or chosen twice.

**What was found.** The restore wizard
([ADR-0041](0041-guided-restore-and-peer-retrieval.md)) kept a step's
entries only when the person left it by Continue. Back dropped them:

- at the source step, the set chosen and the copy to read from;
- at the date step, the day chosen;
- at the step that says where the files land, the folder typed, the choice
  of a folder or the original location, and what happens to a file already
  there.

Each came back as it was before the person changed it. The files ticked at
step 4 were kept, because a tick is recorded as it is made.

The wizard opened from a backup also put that backup's set and day back
every time it passed the source step. So a day chosen and continued past
was lost by going back to the source and on again, even though Continue
had kept it.

**What changed.** A step now keeps what it holds as it stands whichever way
the person leaves it, Back or Continue. The backup the wizard was opened on
names the set at the first step it is chosen, and the day the first time the
date step is shown. After that, the set and the day are the person's, and
going back past them and on again does not put the backup's back.

A day from which no backup resolves is still refused at Continue, as it was.
A different day that resolves to another backup still clears the files
ticked, since they were ticked in another backup's tree.

**Where else it holds.** The new-set wizard already kept a step's entries
across Back, held by `Web.DomTests/NewSetWizardDomTests`. The set-up
ceremony's fields are recorded as they are typed. Its Back keeps the
passphrase and its confirmation, and this is now held as a guard. The typed
word that confirms a restore is asked again on purpose: WCAG excepts a
re-entry that is essential, and this one is the person's last word before
files are written.

**Held by** `Web.DomTests/RedundantEntryDomTests`. In the restore wizard, it
checks that Back keeps:

- the set and the copy chosen at the source;
- the day chosen at the date step;
- the folder typed, the original location chosen and overwrite chosen at the
  step that says where the files land.

It also checks that a day continued past is still the day chosen after
going back to the source and on again. In the set-up ceremony, it checks
that Back keeps the passphrase, its confirmation and the acknowledgement.

All four restore wizard tests fail on the console before this change, and
the guard passes on both. All eleven mutants of the change were killed:

- Back keeping nothing;
- Back keeping nothing of the source, the date or the target step, one at
  a time;
- the opening backup naming the set every time;
- the opening backup naming the day every time;
- the date step never marked as shown;
- the target, existing-file, copy and set choices each left unkept.

**What it is not.** Entries are kept for as long as the wizard is open.
Closing it and opening it again starts afresh, and WCAG asks for no more
than one process. Nor is this the manual audit: NFR-UX-001 stays unmet until
that is done.

> **2026-12 ([Amendment 48](#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it)).** The restore wizard's Continue is now
> named Next ›, as the new-set wizard's is. It is the same control.

## Amendment 34 (2026-12) — the folder picker keeps the keyboard's place and says when it is open

The twenty-ninth rule of NFR-UX-001's automated audit covers the folder
picker that a local destination's folder and a restore's target are chosen
with. It draws on two parts of WCAG 2.2: focus order (2.4.3), and name,
role, value (4.1.2).

**What was found.** The picker opens beneath its Browse button, inside the
dialog, and draws each folder's listing over the last one. Three things
were wrong:

- **Opening a folder.** Opening a folder from the keyboard replaced the
  control that had focus, so focus fell to the page itself. The next Tab
  started again at the dialog's first field.
- **Choosing a folder.** Choosing shut the picker, taking the choose control
  with it, and focus fell to the page in the same way.
- **Browse.** Browse never said whether the picker beneath it was open, so a
  screen reader heard nothing when it opened.

[Amendment 10](#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change)
held focus inside a dialog as the dialog's own screens change. The picker
redraws only its part of a screen, past the dialog's first step, so that
rule never reached it.

**What changed.**

- Browse says whether the picker beneath it is open, and names the picker
  it controls.
- Opening a folder leaves focus on the first folder in it. In a folder with
  no folders in it, focus goes to the way back up.
- Going up leaves focus on the folder just come out of, so the person is
  where they were.
- Choosing a folder shuts the picker and leaves focus on the field it
  filled.
- A listing the service refuses shuts the picker and leaves focus on
  Browse.
- None of this takes focus from where a person put it. Focus moved
  elsewhere while a listing was on its way is left there.

**Held by** `Web.DomTests/FolderPickerDomTests`, which drives the picker
from the keyboard in the dialog that adds a local destination. It checks:

- Browse says the picker is shut, then open, then shut again once a folder
  is chosen;
- focus after opening a folder;
- focus after opening a folder with no folders in it;
- focus after going up from the second of two folders;
- focus after choosing a folder;
- focus after a listing is refused;
- that focus put elsewhere is left there, both while a folder opens and
  while a listing is refused.

It walks the restore wizard's picker as well, checking that Browse says it
is open and that choosing a folder leaves focus on the folder field.

On the console before this change, eight of the nine tests fail. The
ninth, focus put elsewhere while a folder opens, passes there only because
the old picker never moved focus at all. It holds the new code to the same
restraint.

All twelve mutants of the change were killed. Each takes one of these out:

- what either Browse says;
- the picker being said to be open, or shut;
- focus after opening, going up, finding no folders, choosing or a refusal;
- leaving focus where it was put, for an opened folder or a refusal;
- the note the picker keeps of the folder it shows.

**What it is not.** The picker still has no control of its own that shuts
it without choosing. Browse opens it again with what the field holds, and
Tab leaves it. Nor is this the manual audit: NFR-UX-001 stays unmet until
that is done.

## Amendment 35 (2026-12) — a console left open keeps its session while its person may come back

The thirtieth rule of NFR-UX-001's automated audit is WCAG 2.2's timing
adjustable (2.2.1) once more, for the time limit
[Amendment 30](#amendment-30-2026-12--a-restore-source-stays-open-while-a-person-is-still-choosing) left open: the
service's session. The service lets a session go that nothing has used for
eight hours, and keeps none longer than seven days however much it is used
(ADR-0045 §5).

**What was found.** A page on show polls the service every few seconds, and
every command the console relays renews the session it presents, so a
session on show never idled out. A page hidden behind another tab asks for
nothing it shows, and sent nothing at all. A person who left the console
hidden for eight hours came back to the sign-in screen and had to sign in
again before they could carry on. Amendment 30 noted this and did not judge
it.

**The change.** While the page is hidden and holds a session, it asks the
service for its description in any hour in which it has sent nothing else.
That renews the session, so it never goes eight hours unused. The asking
stops twenty hours after the person's last key or click, the limit
Amendment 30 counts for a restore source, and the session then lapses eight
hours later. A page on show sends nothing more, since its polls already
renew the session.

**Held by** `Web.DomTests/SessionTimeLimitDomTests`. The page holds a
session from its sign-in, and the tests note each request that presents it
by the page's own clock, which they move on twenty minutes at a time:

- with the page hidden for twelve hours, the session never goes eight hours
  unused, the page polls for nothing, and it asks for the description no
  more than once an hour;
- with the person's last click fourteen hours after the page opened, and
  likewise their last key, the session is still used twelve hours after
  it, so it cannot lapse inside twenty, and is not used after twenty.

The last press comes fourteen hours after the page opened, so a limit
counted from the opening, which would end six hours after the press, fails.

On the console as it stood, all three tests failed: hidden, the page sent
nothing for the whole twelve hours. All ten mutants were killed:

- no renewal;
- renewal only while the page is on show;
- renewal every nine hours;
- no limit, or a limit of eight hours;
- the limit counted from the page's opening;
- only a click, or only a key, counted as the person's;
- the page's other requests not noted, so that it asks every ten minutes;
- renewal by a poll for what the page shows.

**What it is not.** The service's limits are unchanged: eight hours unused,
seven days in all, and the console sets neither. A computer asleep runs no
page, so a session can still lapse while it sleeps. A page on show still
keeps its session for as long as it is open, up to the seven days. Nor is
this the manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 36 (2026-12) — what a pointer or focus shows covers nothing and stays until both leave

The thirty-first rule of NFR-UX-001's automated audit is WCAG 2.2's content
on hover or focus (1.4.13). Something that appears when a pointer rests on a
control, or when a control takes focus, can hide what a person was reading,
can vanish as they move the pointer towards it, and can go before they have
read it.

**What was found.** The folder picker draws a choose button for the row
under the pointer, or for the row holding focus, and for no other row. That
is the only thing the console's own styles show this way, and it already
kept to the rule:

- it takes room the row keeps for it whether or not it is drawn, so it
  covers nothing and moves nothing, and needs no way to put it away;
- it stays drawn as the pointer moves from the folder's name onto it,
  since the whole row brings it;
- nothing hides it while the pointer or focus stays in the row.

The style sheet also held a rule that drew a selection tree row's actions
under the pointer. Nothing has drawn those actions since the set editor
came to select folders across the whole machine (ADR-0040), so the rule
was dead. It is removed, with the rule that hid them, so that every rule
left is one a test holds. Otherwise this amendment is a guard.

**The check.** `Web.DomTests/ContentOnHover` lists each rule in the page's
style sheets that, under a pointer or focus, sets whether or where
something is drawn, its size, what it holds or an animation. A rule that
only recolours what is under the pointer shows nothing new and is not
listed.

**Held by** `Web.DomTests/ContentOnHoverDomTests`:

- the console's style sheets show something under a pointer or focus only
  in the folder picker, by its two rules, so that any other such rule fails
  until a test holds it;
- with the pointer on a folder's name, its choose button is drawn, nothing
  in the picker has moved, and the button crosses nothing else drawn there;
- moved in sixteen steps from the folder's name to the button, the pointer
  never sees it go, and a press there chooses the folder;
- with the page's clock moved on an hour, the button stays drawn while the
  pointer stays, and again while focus stays in its row once the pointer
  has gone, with nothing animating it; it goes once both have left.

> **Beside this, [Amendment 40](#amendment-40-2026-12--a-link-past-the-bar-and-one-first-level-heading) (2026-12):** the style sheets now hold a third such rule, for the link past the bar. It is drawn only while it has focus itself, and moves the bar down for it rather than taking room kept for it. It covers nothing, so it needs no way to put it away. What this amendment holds of anything shown beside what a pointer or focus is on is unchanged.

On the console as it stood, the first failed on the dead rule and the
other three passed. All eight mutants were killed:

- the button drawn only while the pointer is on the folder's name;
- the button not drawn under a pointer;
- the button drawn over the folder's name;
- the button given room only once drawn;
- the button put away by a timer while the pointer stays;
- the button put away by an animation while the pointer stays;
- the button not kept drawn for focus;
- another rule that draws something under a pointer, elsewhere.

**What it is not.** A tooltip a browser draws for a title is the browser's
own and outside 1.4.13. Whether what a title says can be had another way
is not judged here. The restore wizard's folder picker is drawn by the same
code and styled by the same rules as the destination's, and only the
destination's is driven. Nor is this the manual audit: NFR-UX-001 stays
unmet until that is done.

## Amendment 37 (2026-12) — nothing in the console moves of itself for more than five seconds

The thirty-second rule of NFR-UX-001's automated audit is WCAG 2.2's pause,
stop, hide (2.2.2). Something that moves of itself, for more than five
seconds, beside the rest of the page draws the eye away from what a person
is reading. A person who cannot keep their attention from it has to be able
to stop it.

**What was found.** While a run had not yet counted its files, the meter that
stands for it slid a bar back and forth for as long as the counting took:

- on the overview's set card;
- on the set's live row beneath it;
- on the jobs view's card for the run.

A run counts its files from the moment it starts until its plan is made,
which on a large set takes minutes. Nothing on the page stopped the bar. The
views are drawn again on every poll, every three or five seconds. So a bar
made to stop after a few swings would only have started again with the next
drawing.

**The change.** A meter for a run not yet counted is drawn still, across its
whole track, in stripes of the accent colour. Drawn still it moves nothing,
and drawn across in stripes it claims no share of the work done, as a bar a
third across would. The words beside it still say what the run is doing:
starting, or scanning for files with how many found.

**The check.** `Web.DomTests/Motion` lists each animation on the page that
is a keyframe animation, or a transition that runs for more than five
seconds. A view the console draws without a press may carry neither, since
a keyframe animation on it starts again with every drawing. A transition
shorter than that is a change settling, not content moving.

**Held by** `Web.DomTests/MotionDomTests`:

- the overview with a run starting, before its first progress;
- the overview with a run scanning for files;
- the jobs view with a run scanning for files.

In each, nothing on the page moves, and every meter for the run is drawn
across its whole track.

On the console as it stood, all three tests failed on the sliding bar. All
seven mutants were killed:

- the bar sliding for as long as the run counts;
- the bar sliding three times, under five seconds, as each drawing starts;
- only the set card's small meter sliding;
- only the jobs view's meter sliding;
- the bar drawn still a third across;
- the live row pulsing;
- the stripes marching along the bar.

**What it is not.** The spinner on a button pressed while its command is
answered starts from the person's own press, so it does not start of itself.
It is not judged here, and it stops when the answer comes. What the views
show of a run is updated as the run goes, with every poll. WCAG counts
updating content under the same rule unless the updating is essential.
Whether a person should be able to hold those figures still is not judged
here. Nor is this the manual audit: NFR-UX-001 stays unmet until that is
done.

> **Beside this, [Amendment 42](#amendment-42-2026-12--a-person-can-hold-the-consoles-figures-still) (2026-12):** a person can now hold those figures still. A button in the bar stops every poll and progress event from redrawing the page until it is let go. What this amendment holds of what moves is unchanged.

## Amendment 38 (2026-12) — every dialog can be left from the keyboard

The thirty-third rule of NFR-UX-001's automated audit is WCAG 2.2's no
keyboard trap (2.1.2). A person who moves into a part of the page with the
keyboard has to be able to move out of it with the keyboard.

The console's one place that holds the keyboard is its dialog. The dialog is
modal, so the page behind it cannot be reached while it is open. Escape does
not close it either, by design: Escape would close the element without the
dialog's own teardown. That teardown lets go of a set's draft, the restore
wizard's source and an adoption's passphrase, and Escape would have left all
three behind. So every screen the dialog shows has to offer its own way out.

**What was found.** Every screen offers one. Nothing was changed.

**The check.** A screen counts as left from the keyboard if one of these,
pressed with Enter, closes the dialog without saving or running anything:

- its close or cancel control;
- its way back, followed by the close or cancel control on the screen it
  leads back to.

The control must be one the keyboard reaches: shown, enabled and in the tab
order. A control that saves, applies, deletes or runs does not count, even
though it closes the dialog.

**Held by** `Web.DomTests/NoKeyboardTrapDomTests`, over 67 screens:

- every dialog the views open, opened from the keyboard;
- every screen one action in such a dialog moves to (54 screens with the
  first);
- each of the new-set wizard's six steps;
- each of the restore wizard's six steps;
- the step that confirms a set's edit.

Each section of a set's settings is left in two presses: its Cancel, then the
settings' Close. The confirm step is left the same way, by Back to editing
and then Discard changes. Every other screen is left in one press.

On the console as it stands, every screen can be left this way. All ten
mutants were killed:

- the restore wizard's steps without Cancel;
- the new-set wizard's steps without Cancel;
- a section of a set's settings without Cancel;
- the confirm step without Back to editing;
- the settings overview without Close;
- the restore wizard's Cancel out of the tab order;
- the delete-destination Cancel disabled;
- Enter swallowed inside the dialog;
- a close pressed from the keyboard ignored;
- Cancel on a set's draft leaving the dialog open.

**What it is not.** Only one action deep is crawled. The two wizards' later
steps and the confirm step are walked on purpose, but a screen three actions
from a view, outside those walks, is not reached. Nor is this the manual
audit: NFR-UX-001 stays unmet until that is done.

## Amendment 39 (2026-12) — what the console was found not to do is held

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) found
nine of WCAG 2.2's criteria met by construction. Nothing the console drew
could fail them, but no test held them, so a change could have undone any of
them unseen. The thirty-fourth rule of NFR-UX-001's automated audit holds
seven of the nine:

- **Character key shortcuts (2.1.4).** No key pressed on its own does
  anything: not a letter, a digit or a mark, and not with focus on the page or
  on the view's place in the bar.
- **Pointer cancellation (2.5.2).** Pressing a pointer down on a control acts
  on nothing. A press taken away before it is released is let go.
- **Pointer gestures (2.5.1) and dragging movements (2.5.7).** The page
  listens for no gesture, drag or motion, and nothing on it can be dragged.
- **Orientation (1.3.4).** Nothing locks the screen's orientation, and no
  rule lays the console out by it.
- **Images of text (1.4.5).** Nothing is drawn as an image or painted as one,
  and every drawing is hidden beside the words it stands for.
- **Consistent navigation (3.2.3).** The bar is the same, and in the same
  place, on every view.

The other two are not tested here. Three flashes (2.3.1) is held already by
Amendment 37's check that nothing moves of itself. Language of parts (3.1.2)
rests on the console writing in English only. Nothing in the page can show
that.

> **Amended 2026-12** ([Amendment 57](#amendment-57-2026-12--a-part-said-in-another-language-says-so)):
> the console no longer writes in English only. A part said in the language
> the browser asks for says so in its own `lang`, and a test holds it.

**What was found.** Each of the seven holds. Nothing was changed.

**The check.** The browser's own debugger lists every listener on the page:
on the window, the document and every element. Only listeners whose handler
is in the console's script are counted, since Playwright adds its own as it
presses. The kinds counted must be among those already judged: click,
change, input, key down, focus in, press down, hash change, visibility
change, cancel and toggle. A new kind is a new way of acting on what a
person does, and must be judged before it joins. Exactly two listeners hear
a key go down:

- Enter in the exclusion-rule field;
- the clock of the last key or click.

Exactly two hear a press go down:

- letting go of the keyboard's place;
- that same clock.

**Held by** `Web.DomTests/ByConstructionDomTests`, in five tests:

- the page's listeners, on every view and in every dialog the views open,
  and nothing that can be dragged;
- every letter, digit and mark, on every view, with focus on the page and on
  the view's place in the bar: nothing opens, moves, changes or is sent to
  the service;
- a press on every control on every view, held down and then taken away
  before release: nothing happens;
- every element on every view and in every dialog, for an image or a painted
  one, with the stylesheets and any orientation lock;
- the bar on every view, against the overview's.

All twelve mutants were killed:

- a question mark that opens a dialog;
- the existing key handler taking g to the overview;
- a press that acts as it goes down;
- the delegated click listening for the press going down instead;
- a touch listener;
- a place in the bar that can be dragged;
- the views hidden in portrait;
- the orientation locked to landscape;
- the brand drawn as an image;
- the brand name painting an image;
- the brand mark read aloud;
- the bar moved on the configuration view.

**What it is not.** The key check presses each key on its own. A shortcut
that needs a modifier, such as Control with a letter, is not a character key
shortcut and is not tried. Nor is this the manual audit: NFR-UX-001 stays
unmet until that is done.

## Amendment 40 (2026-12) — a link past the bar, and one first-level heading

The thirty-fifth rule of NFR-UX-001's automated audit is WCAG 2.2's bypass
blocks (2.4.1), with the headings of info and relationships (1.3.1). Every
view repeats the bar: seven places, the account and the theme. Someone using
only a keyboard pressed Tab up to nine times to get past it, on every view. The
[WCAG coverage review](../review/2026-12-wcag-coverage-review.md) left this
not yet judged. The console had landmarks, but no link past the bar and no
first-level heading.

**What was found.**

- No view had a first-level heading. Each view's own heading was at the
  second level, with nothing above it.
- Signing in, and creating the first account, were headed at the second
  level. The other screens shown before the console (its key, and each step
  of set-up) were already headed at the first.
- No heading anywhere was more than one level below the one before it.

**What changed.**

- **A link past the bar.** The first stop of the keyboard on every view is
  a link, "Skip to the view". Out of focus it sits just above the page at
  its full size, where nothing can hit it. With focus it takes its place
  above the bar, which moves down for it. Following it puts focus on the
  heading of the view on show. That heading now takes focus from a script,
  but not from Tab. The next Tab is the view's own first control.

  Its address names the page's main region. An address naming no view
  shows the overview, so the console follows the link itself rather than
  leaving it to the browser.
- **One first-level heading.** The brand's name in the bar is the page's
  first-level heading. Each view's heading sits under it at the second
  level, and each card under that at the third. Signing in and creating the
  first account are headed at the first level, like the other screens
  shown before the console.

**Beside Amendment 36.** Amendment 36 held that what a pointer or focus
shows takes room kept for it, so that it moves nothing. The link past the
bar is drawn only while it has focus itself, and it moves the bar down
rather than taking kept room. WCAG's content on hover or focus (1.4.13) asks
that shown content which covers something can be put away. This link covers
nothing, so it needs no way to put it away. Amendment 36's rule still holds
for anything shown beside what a pointer or focus is on. Its survey of the
style sheets now lists the link's rule, so a fourth reveal still fails until
a test holds it.

**Held by** `Web.DomTests/BypassBlocksDomTests`, in four tests:

- on every view, the first Tab reaches the link, named "Skip to the view".
  Enter puts focus on the view's heading without changing the address. The
  next Tab reaches the view's first control, not the bar;
- at 1280 and at 320 pixels wide, the link is drawn only while it has
  focus. It is then at least 24 pixels each way, inside the window, with
  nothing drawn over it and the bar below it. Once focus leaves, the link
  is gone and the bar is back at the top;
- every view has one first-level heading, the brand's name, and its own
  heading under it at the second level, with no level passed over;
- the screen asking for the console's key, signing in, creating the first
  account and each step of set-up have one first-level heading each, with
  no level passed over.

`Web.DomTests/ContentOnHoverDomTests` now expects the link's rule beside
the folder picker's two. The tests that found the sign-in screen by its
second-level heading now find it by its first.

A view's heading takes focus from a script, so a click on it now leaves
focus there too, with no ring drawn. `Web.DomTests/FocusAfterActionDomTests`
moved focus away from a running check by clicking words that take no focus.
It clicked the view's heading, and now clicks the line under it instead.

All fourteen mutants were killed:

- no link past the bar;
- the link drawn over the bar;
- the link always drawn;
- following the link changing the address;
- following the link focusing nothing;
- the view headings unable to take focus;
- the brand not a heading;
- signing in headed at the second level;
- the link named only "Skip";
- the link too small to hit;
- the link staying drawn while focus is in the bar;
- the link after the bar;
- the jobs view headed at the third level;
- the link always going to the overview's heading.

**What it is not.** The headings are judged on each view as it is drawn
with nothing configured, and on the screens shown before the console. A
dialog's headings, and a view filled with sets, snapshots and jobs, are not
walked. Whether each heading says what it heads (2.4.6) is a judgement
about words, left to the manual audit. NFR-UX-001 stays unmet until that
audit is done.

> **2026-12 ([Amendment 43](#amendment-43-2026-12--the-headings-outline-every-dialog-and-every-view-filled)).** A dialog's headings, every step of
> the new-set wizard and the views filled with sets, snapshots and jobs are
> now walked as well. They already kept to the outline.

## Amendment 41 (2026-12) — nothing is lost with only the text enlarged

The thirty-sixth rule of NFR-UX-001's automated audit is WCAG 2.2's resize
text (1.4.4). Text can be enlarged to twice its size, without assistive
technology, and nothing is lost. The reflow rule (Amendment 7) lays the
console out narrow, which is what a browser's page zoom does. A browser
set to enlarge only text is a different case: the text grows, but every
box keeps its size. The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md)
found that no rule laid the console out that way.

**How the text is enlarged.** Chromium can only zoom the whole page, so the
test enlarges the text itself:

- every size the console's style sheets give in pixels is doubled, and
  sizes given relative to those follow;
- a form control whose size the console never sets keeps the browser's
  own, which a browser enlarging text would double too, so it is given
  twice that;
- widths, heights, gaps and line heights given in pixels stay as they are.

The enlarging is itself checked: on every view, every word the console
shows is drawn at twice the size it was.

**What was found.** Two boxes were sized in pixels around a glyph:

- the bar's two round buttons, to sign out and to switch the theme, were
  32 pixels across, and their glyphs spilled out of them;
- the selection tree's folder and file marks sat in a box 20 pixels wide,
  and spilled out of it.

Every view, every dialog the views open and every step of the new-set
wizard lost nothing else.

**What changed.** The round buttons are sized in proportion to their glyph:
still 32 pixels across at the glyph's 15, and growing with it. The tree's
marks sit in a box at least 20 pixels wide, which grows to fit them. At
the console's own text size nothing is drawn differently.

**Held by** `Web.DomTests/TextResizeDomTests`, at 1280 pixels wide, with
`Web.DomTests/TextResize` doing the enlarging and
`Web.DomTests/TextSpacing` judging what is lost:

- every word on every view is drawn at twice its size;
- every view loses nothing;
- every dialog the views open loses nothing;
- every step of the new-set wizard loses nothing.

Losing nothing means what the text-spacing rule (Amendments 9, 13 and 15)
means: no text cut off or spilling out of its box, nothing but a table in
a box of its own scrolling across, nothing cut off by a box around it, and
a box that scrolls up and down showing three of its own lines.

`Web.DomTests/TextSpacingDomTests` lends the new tests its service, its
views and its way of opening and closing each dialog.

Eight mutants were run, and all eight were killed in the end:

- an icon button as a fixed circle;
- a tree mark in a box of fixed width;
- the bar a fixed height that hides what does not fit;
- a card's heading on one line that hides what does not fit;
- a dialog's title a fixed height that hides what does not fit;
- a button a fixed height;
- lines a fixed number of pixels apart;
- a place in the bar a fixed height that hides what does not fit.

Two survived as first written, because they lost nothing even at twice the
size: a card heading capped at 420 pixels, and buttons 32 pixels high.
Capped at 260 pixels and set 26 pixels high, they cut the doubled text short,
and both were killed.

**What it is not.** The rule judges 1280 pixels wide only. Narrower windows
are the reflow rule's, which judges them with the text at its own size.
The restore wizard's steps are not walked with the text enlarged. Nor is
this the manual audit: NFR-UX-001 stays unmet until that is done.

> **2026-12 ([Amendment 46](#amendment-46-2026-12--the-restore-wizard-is-walked-to-its-result)).** They are now: the rule walks the
> restore wizard from its passphrase to its result, as do the text-spacing,
> reflow, long-name, target-size and both contrast rules.

> **2026-12 ([ADR-0032 Amendment 5](0032-mstest-as-the-test-framework.md#amendment-5-2026-12-the-browser-suite-runs-its-classes-concurrently)).** The check that every word is drawn at twice its
> size measured each word by a mark that each measuring numbered from
> nought, so an element drawn between the two measurings took a mark already
> given. With the suite's classes run side by side, the notices view drew its
> rows between them, and eleven words were compared with rows drawn later.
> The page now counts the marks it has given, and
> `Web.DomTests/TextResizeTests` holds it.

## Amendment 42 (2026-12) — a person can hold the console's figures still

The thirty-seventh rule of NFR-UX-001's automated audit is WCAG 2.2's pause,
stop, hide (2.2.2), for what updates of itself. Amendment 37 holds the part
that moves: nothing slides or pulses for more than five seconds. What the
views show is also updated of itself, as the service answers and as a run
goes. WCAG counts that as moving too, unless the updating is essential. The
[WCAG coverage review](../review/2026-12-wcag-coverage-review.md) left open
whether a person should be able to hold those figures still.

**The decision.** They should. The updating is not essential: a person
reading a run's figures loses nothing if they stand still while they read,
and can let them go when done. So the console gives a person a way to hold
them, which is what 2.2.2 asks for.

**What updates of itself.** The console:

- asks the service for its status every five seconds and its jobs every
  three;
- asks for its sets and snapshots every thirty seconds;
- draws each progress event a run sends, as it comes;
- asks for everything again when its page is shown after being hidden, and
  when the service answers after not answering;
- while the service does not answer, redraws every ten seconds how long ago
  it last did.

**The change.** The bar holds a button, "Hold updates", beside the name of
the person signed in. It says whether it is pressed. While pressed it is
filled with the accent colour and its glyph takes the panel's, which stands
out from the fill at 5.6 to 1 in the light theme and 6.5 to 1 in the dark.
While it is pressed:

- none of the polls asks;
- a progress event is kept but not drawn;
- a page shown again, or a service answering again, asks for nothing;
- nothing redraws how long ago the service last answered;
- the bar says "updates held" where it said whether the service is
  reachable.

Letting go asks for everything again at once, so the figures catch up
without waiting for each poll to come round. What a person does while the
figures are held still shows its result. A view moved to is drawn from what
the console last had, and fetches what it fetches only when it is opened.
A dialog opens and asks for what it needs.

**What else changed.** On a window 720 pixels wide or less, the bar's tabs
already wrap onto a line of their own (Amendment 7). The controls at the
bar's end shared one line that did not wrap. With the hold among them,
that line no longer fit a window 320 pixels wide: the theme button reached
14 pixels past its edge, or 35 with the text spaced out. Nine of the
reflow, text-spacing and long-name tests failed on it. Those controls now
wrap too, in the order Tab takes through them.

**Held by** `Web.DomTests/HoldUpdatesDomTests`, with the page's clock
installed, so nothing happens of itself until the test moves the clock on:

- on the jobs view, the count of jobs changes as the jobs poll comes round,
  and the view changes as a progress event arrives. While held, a minute of
  polls and an event change none of the count of jobs, the count of notices
  and the view. Let go, all three change at once, without the clock moving;
- on the snapshots view, the view changes as the thirty-second poll comes
  round. While held, a minute changes nothing. Let go, it changes at once;
- the hold is a button in the bar that Tab reaches. Space presses it and
  says it is pressed, the bar then says the updates are held, and Space
  again lets it go. Pressed, no text on the page falls below the contrast
  it needs, in either theme;
- while the figures are held, the configuration view and a set's settings
  dialog still open.

Written first, against the console as it stood, the tests failed for want of
the button. Thirteen mutants were run, and all thirteen were killed:

- the jobs poll redrawing while held;
- the status poll redrawing while held;
- the sets and snapshots poll redrawing while held;
- a progress event drawn while held;
- letting go waiting for each poll to come round;
- the hold not saying it is pressed;
- the bar not saying the updates are held;
- no hold in the bar;
- the hold named for its glyph;
- the hold holding only once;
- the pressed glyph drawn in the accent colour, on the accent;
- a progress event never drawn;
- the sets and snapshots poll never asking.

The last two check the tests themselves: a test that cannot see the figures
move cannot see them held still.

As first written, the checks that a view had changed compared the text it
draws with its text content. On a table the two never match, so those
checks could not fail, and the snapshots test passed with letting go
asking for nothing. They now compare drawn text with drawn text, and that
mutant fails both tests that let go.

**What it is not.** Three of the ways the console updates are held by the
code but by no test: how long ago the service last answered, which is
redrawn only while it does not answer; a page shown again; and a service
answering again. The hold lasts as long as the page: a page loaded again
starts with its figures moving. Nor is this the manual audit: NFR-UX-001
stays unmet until that is done.

## Amendment 43 (2026-12) — the headings outline every dialog and every view filled

The thirty-eighth rule of NFR-UX-001's automated audit is WCAG 2.2's info
and relationships (1.3.1), for the outline a page's headings draw.
Amendment 40 judged each view as it is drawn with nothing configured, and
each screen shown before the console. It left two things unwalked: a
dialog's headings, and a view filled with sets, snapshots and jobs. This
rule walks both, and every step of the new-set wizard.

**The rule.**

- A view, filled, has one first-level heading, the brand's. It opens with
  its own heading at the second level, and no heading on it is more than
  one level below the one before.
- A dialog leads with its title, the heading it is named by, at the third
  level: one under the view it was opened from. No heading in it is above
  its title, and none is more than one level below the one before. The
  titles of its parts sit at the fourth level (Amendment 19).

**What was found.** Nothing. Every view, every dialog the views open and
every step of the new-set wizard already kept to the rule. It holds the
outline as the console grows.

**Held by** `Web.DomTests/HeadingOutlineDomTests`. It uses the text-spacing
rule's service, which answers with sets, snapshots, jobs and notices, and
its way of opening each dialog a view holds. It signs in as the
installation's owner, so the controls only an owner is offered are walked
too:

- every view, filled. The views between them draw more than ten headings
  beneath their own, so there is an outline to judge;
- every dialog the views open, more than ten of them;
- every step of the new-set wizard.

Eight mutants were run, and all eight were killed in the end:

- a card heading at the fourth level;
- the overview headed at the first level;
- the jobs view headed at the third level;
- a dialog titled at the second level;
- a dialog titled at the fourth level;
- the title of a dialog's part a level too deep;
- the dialog's title not marked as its title;
- the new-set wizard titled at the second level.

The dialog titled at the fourth level, the one that restarts the service,
survived as first written. The text-spacing rule's service signs in with
no role, and only an owner is offered the restart. Signed in as the owner,
the walk reaches it, and the mutant was killed.

**What it is not.** The restore wizard's steps past its first are not
walked, nor is a dialog opened from inside another. The text-spacing and
text-resize rules (Amendments 13 and 41) still walk the dialogs signed in
with no role, so the dialogs only an owner opens are not judged by them.
Whether each heading says what it heads (2.4.6) is a judgement about
words, left to the manual audit. Nor is this the manual audit: NFR-UX-001
stays unmet until that is done.

> **2026-12 ([Amendment 44](#amendment-44-2026-12--the-audit-walks-what-the-installations-owner-sees)).** The text-spacing and text-resize
> rules, and sixteen others, now walk as the installation's owner, with a
> replica's claim and re-point to show, so the dialogs only an owner opens
> are judged by them as well.

> **2026-12 ([Amendment 47](#amendment-47-2026-12--the-restore-wizard-is-read-to-its-result)).** The rule now walks the restore
> wizard's screens from its passphrase to its result.

## Amendment 44 (2026-12) — the audit walks what the installation's owner sees

The console offers the installation's owner more than anyone else:

- the control that restarts the service;
- for a replica a paired device stores here that was recorded before its
  owner published a claim key, the re-point that hands it to the owner's
  rebuilt device;
- for a replica a claim has moved, the acknowledgement of that claim,
  offered from the replica's row and from the notice the claim raised.

Eighteen of the audit's rules walk the views and the dialogs they open
with a service that signs in with no role. None of those services held a
replica a claim had moved, or one only a re-point can move. So none of
those rules had judged these controls or their dialogs. Only the tables
rule had shown the table of replicas they sit in. Every check the console makes of the role adds a
control for the owner and takes none away, so walking as the owner walks
everything any role is shown.

**What changes.** One wrapper, `Web.DomTests/InstallationOwner`, shows a
walk's service as the owner meets it. It adds the owner's role to the
service's description. It adds two paired devices that store here, a
replica recorded without a claim key, a replica whose claim waits on the
owner, and the notice that claim raised. Everything else the walk's own
service answers stands. The eighteen rules' walks now go through it:

- names (Amendment 1), text contrast (2), the contrast of what is not
  text (3), the keyboard's reach (4) and target size (5);
- focus not hidden (6), reflow at 320 pixels (7), focus given back (8),
  focus kept in a dialog (10) and tab order (11);
- text spacing (9 and 13), long names (14) and text resize (41);
- groups and labels (19), where a person is (20), tables (22), leaving a
  dialog from the keyboard (38) and what is met by construction (39).

The headings rule (Amendment 43) signed in as the owner already, with no
replica to show. It now goes through the same wrapper.

Seven of those walks judged the configuration view as soon as its first
control showed: names, text contrast, the contrast of what is not text,
the keyboard's reach, target size, focus not hidden and where a person is.
The view draws a second time once the destinations, pairings, replicas
and the service's own settings it asks for have come back, and the table
of replicas is drawn only then. So with the owner's replicas to show,
those walks could still judge the view before the table was there. Two of
the first mutants run survived that way: the re-point button unnamed, and
the re-point button out of the keyboard's reach. The seven now wait for
the second drawing, as the reflow, tab-order and text-spacing walks
already did.

**What was found.** A notice carrying more than one control did not fit
a window 320 pixels wide. The notice a claim raises carries "Acknowledge
claim…" beside "Acknowledge", and the row held both beside its words. It
was 356 pixels wide in a window of 320, and 405 with the text spaced
out. Six tests failed on it, across the reflow, long-name and
text-spacing rules. The notices that offer to retire staging, restore
what is left or upgrade a format carry two controls as well, and no walk
at that width had shown one either. A notice's row now wraps. Its words
take at least 14em before its controls, so where the row has no room the
controls go beneath the words.

Two walks needed changes that are not the console's:

- The walk of what is met by construction presses each control with the
  pointer. A toast an earlier press raised stays until it is let go
  (Amendment 31), and the replica rows put the re-point under it. The
  walk now lets go of any toast still standing as it tidies between
  presses, as a person would. A control the keyboard focuses is moved
  clear of a toast, which Amendment 6 holds.
- One test of focus given back acknowledges its own two notices until
  none is left. It keeps its own service, without the owner's additions,
  because the claim's notice would still be standing after them.

**Held by** the eighteen rules' suites through
`Web.DomTests/InstallationOwner`, and by the headings rule's.

Twelve mutants were run, each against the rule that should catch it, and
all twelve were killed:

- the re-point button with no name (names);
- the claim notice's button shrunk to 14 pixels against its neighbour
  (target size);
- the restart button's words faint on white (text contrast);
- the re-point button out of the keyboard's reach (the keyboard's reach);
- a notice's controls kept beside its words (reflow);
- the re-point button first in the tab order (tab order);
- the replica table's actions column with an unnamed header (tables);
- the claim's dialog titled at the fourth level (headings);
- the restart dialog's words clipped to two lines (text spacing);
- the re-point dialog's choice wider than a phone (long names);
- the re-point label labelling nothing (groups and labels);
- the restart dialog's words made draggable (what is met by
  construction).

Against the suites as they stood before this amendment, ten of the eleven
that apply there survived. The notice the fifth breaks is never shown
there. The tables mutant was killed there too, by the replica the tables
rule's own service holds.

The mutants are written as rules in the style sheet. The console's policy
allows no inline style, so four mutants first written as style attributes
changed nothing. They are not counted.

**What it is not.** The walks press what a view offers and judge the
dialog that opens. They do not type the word a dialog asks for and press
on, so the report a re-point or an acknowledgement answers with is
judged only as every report is. The restore wizard's steps past its first
are still not walked, nor is a dialog opened from inside another. Nor is
this the manual audit: NFR-UX-001 stays unmet until that is done.

> **2026-12 ([Amendment 46](#amendment-46-2026-12--the-restore-wizard-is-walked-to-its-result)).** The rules that judge what is drawn
> now walk the restore wizard to its result. Those that judge what is read
> do not yet.

## Amendment 45 (2026-12) — the console's words are read in the order they are drawn

WCAG 2.2's meaningful sequence (1.3.2) asks that where the order of what is
shown carries meaning, the order it is read in is the same. A screen reader
reads the page's words in the order the document holds them. A person
looking reads them where the style sheet draws them. The tab-order rule
(Amendment 11) holds the two together for what the keyboard reaches. The
coverage review found nothing in the style sheet that moves what is drawn
out of that order, but no test held it for the words the keyboard never
reaches: a heading, a figure, a state, a notice's text.

**The rule.** The audit's thirty-ninth rule reads every run of words on
show, in the order the document holds them. It judges each run against the
one before it as the tab-order rule judges each press of Tab: at the
nearest element holding both, by where the part holding each is drawn. The
second run reads forward when it begins to the right of where the first
ends, or when more than half of its first line lies below that end.
Otherwise it goes up, goes back to the left, or lands on what it left.

- A part that wraps is judged from the last line the first run is drawn on
  to the first line of the second, so words running on into the next line
  read forward.
- Judging at the parting lets a column beside another begin higher than the
  other's foot.
- Words positioned out of the part that holds them are judged where they
  are drawn. The exception is a part between them that clips what
  overflows, as a box that scrolls does: words scrolled past its foot are
  judged where the box is.

Some words are not judged:

- words hidden from assistive technology;
- words drawn above or to the left of the page, as the link past the bar
  is until it has focus;
- the words of a toast, which stand over whatever is on show and are heard
  as they arrive (Amendment 16), so their place in the reading is when they
  come;
- the words in a select or a text area, which the browser draws.

**Walked** in every view filled with sets, snapshots and jobs, in every
dialog the views open and at every step of the new-set wizard. Each walk
runs at 1 280 and at 320 pixels wide, as the installation's owner
(Amendment 44).

**What was found.** Nothing in the console: its words were already read in
the order they are drawn, as the review expected. The rule is a guard.

Two things were found in the check itself while it was written:

- A part that draws no box of its own (`display: contents`) answers that it
  is not visible, though its words are drawn. The check now asks the
  nearest part that does draw a box.
- The first version judged each run only by the box of the part holding
  it, so words positioned out of that part were judged where the part was.
  A mutant that lifted a ring's figure out of its ring survived that
  version.

Each now has a sample in the check's own test.

**How the check was shown to work.** Its own test lays samples out beneath
the views. It finds:

- words the layout lifts above those before them;
- a line laid out right to left, even with each run in a part that draws
  no box;
- words placed over those before them;
- words positioned up out of the part that holds them.

It passes:

- words that run on into the next line;
- a row, and a row that wraps;
- a column beside another that begins higher than its foot;
- a table, and blocks one under another;
- words set straight into a part that draws no box;
- words scrolled past the foot of a box that scrolls.

It leaves out words hidden from assistive technology and words drawn
above the page.

**Held by** `Web.DomTests/ReadingOrderDomTests`, through
`Web.DomTests/ReadingOrder`.

Nine mutants were run, each a rule appended to the style sheet, and the
rule killed all nine:

- the connection's state drawn after the bar's buttons;
- the jobs table's columns laid out right to left;
- a ring's figure lifted above its ring;
- a dialog's words lifted over its title;
- the new-set wizard's steps still to come drawn before those done;
- the wizard's title drawn beneath its step;
- at 320 pixels only, who is signed in drawn before the connection, killed
  by the walk at that width alone;
- a notice's words drawn after its controls;
- a chip in the settings placed over the words before it.

Nine of the suites as they stood before this amendment were run against
the same mutants: tab order, reflow, text spacing, text resize, long
names, focus not hidden, headings, groups and labels, and tables. Eight
of the nine mutants survived them all. The long-name rule killed the chip
placed over the words before it, by what it did to a set's settings at
320 pixels wide.

**What it is not.** The rule judges where words are drawn against the
order they are held in. Whether that order makes sense is a judgement for
the manual audit, as is whether a person would read a table or a card in
the order the rule calls forward. The restore wizard's steps past its
first are still not walked. Nor is this the manual audit: NFR-UX-001 stays
unmet until that is done.

> **2026-12 ([Amendment 47](#amendment-47-2026-12--the-restore-wizard-is-read-to-its-result)).** They are now, at 1 280 and 320
> pixels wide.

## Amendment 46 (2026-12) — the restore wizard is walked to its result

Amendments 41, 43, 44 and 45 each named the same gap: the restore wizard's
screens past its first are not walked. The wizard shows seven screens: the
passphrase, the source, the date, the files, the target, the plan and the
result. Six rules already walked it to its result: the step it is at,
Back, the keyboard leaving it, focus and change, symbols, links among
words and the words a control shows. The rules that judge what is drawn
stopped at the passphrase.

**What changes.** One walk, `Web.DomTests/RestoreWizardWalk`, takes the
wizard from the snapshots view to its result, and hands each screen to the
rule walking it. It leaves each screen as a person does:

- at the files it opens a folder, and ticks a file in it and one beside it;
- at the target it names where to restore to;
- at the plan it ticks the acknowledgement the plan asks for and types the
  word that confirms it.

The service it walks against answers with a plan and a result that fill
every part their screens can draw. The plan has files already in place,
what it reads and from which other copy, the room it needs where it writes
and to work in, a missing object, an archived file, a file opened to more
accounts, an earlier version, a destination where the backup is not
proven, conflicts and what will not come back. The result has a failure,
files kept beside and moved aside, a file read around to another copy,
what did not come back, files found in place and resumed, an earlier
version and what was read.

Seven rules now walk it:

- text spacing, at 1 280 and 320 pixels wide (Amendment 13);
- text at twice its size (Amendment 41);
- reflow, at 320 pixels wide (Amendment 7);
- a long name or path shown whole, at 320 pixels with the text spaced and
  not, and at 1 280 spaced (Amendment 14);
- room for a pointer to hit (Amendment 5);
- the contrast of fields and of where focus is (Amendment 3);
- the contrast of text (Amendment 2).

The two contrast rules walk it in light and in dark, each chosen by the
system and by the toggle.

**What was found.** Two faults, both in the console's style sheet.

- At 320 pixels wide, the plan's row of figures ran past the dialog's edge,
  and so did the result's: the row did not wrap. It now wraps.
- A name or path with nowhere to break ran past the dialog's edge, at every
  width, in four of the wizard's screens: the copies offered as the source,
  the summary of what is chosen, the original location offered as the
  target, and on the plan the copies it reads, the room it needs and the
  warning that a backup is not proven. The wizard now breaks such a word
  where it would overflow. It does so with `break-word`, not `anywhere`, so
  a button among the wizard's actions keeps its own words whole.

**How it was shown to work.** Against the console before its fixes, five of
the sixteen new cases failed (reflow, text spacing at 320 pixels and the
three long-name cases) and eleven passed. With the fixes all sixteen pass.
Both runs came out the same in Inter and in the fonts CI draws with. Nine
mutants of the style sheet, each a fault a person would meet only past the
wizard's first screen, were each killed by the new walks: the plan's figures
held to one row (long names at 320 pixels, reflow, spacing at 320); a name
or path in the wizard kept whole (long names in all three of its cases); the
room a plan needs drawn faint (text contrast, light and light by the
toggle); the word that confirms a restore typed in a field with no edge, and
focus in the target field drawn without a ring (non-text contrast, all four
themes); a folder's twist among the files too small to hit (target size);
what the run read from other copies cut to one line (long names in all three
of its cases, text at twice its size, spacing at 320); the warning that a
backup is not proven kept on one line at 320 pixels (long names at 320,
reflow, spacing at 320); and, in a dark system theme, the copies a plan
reads from drawn dark (text contrast, dark). Run against the 169 earlier
tests of the same sixteen classes, eight of the nine survived; only the
twist was caught, by the file tree's own toggle test.

**What it is not.** The rules that judge what is read still stop at the
wizard's first screen: headings, reading order, tab order, names and groups
of choices, and the focus ring a wizard's clip can cut. Nor are the
screens a kept plan or a resume shows walked. Nor is this the manual
audit: NFR-UX-001 stays unmet until that is done.

> **2026-12 ([Amendment 47](#amendment-47-2026-12--the-restore-wizard-is-read-to-its-result)).** Those rules now walk it to its
> result too.

## Amendment 47 (2026-12) — the restore wizard is read to its result

Amendment 46 took the rules that judge what is drawn through all seven of
the restore wizard's screens, and named what it left: the rules that judge
what is read still stopped at the wizard's first screen. Those are the
headings, reading order, tab order, names, groups of choices, and the focus
ring a part that clips can cut.

**What changes.** The same walk, `Web.DomTests/RestoreWizardWalk`, now takes
six more rules from the wizard's passphrase to its result. It is walked
against the same plan and result, which fill every part their screens draw.

- **Headings** (Amendment 43). Each screen leads with its title at the third
  level and passes over no level.
- **Reading order** (Amendment 45), at 1 280 and at 320 pixels wide.
- **Tab order** (Amendment 11), at 1 280 and at 320 pixels wide. No tabindex
  puts a control ahead of the page's order.
- **Names** (Amendment 1). At every screen the dialog is named by its title,
  and every control has a name.
- **Groups and labels** (Amendment 19). This rule walked the source and the
  target. It now walks every screen, and the source's and the target's
  groups are still found by their names.
- **The focus ring** (Amendment 3). Every control Tab reaches draws its whole
  ring, in a window the wizard fits and in one 600 pixels high. The plan
  and the result scroll in both. The ring is judged against every part
  that clips it, up to and including the dialog itself, which scrolls and
  so clips what it holds.

The new-set wizard's focus-ring check moves to `Web.DomTests/FocusRing`, and
both wizards share it. That wizard's ring is still judged to the edge of
its step content. A Tab walk that has not come round again after sixty
presses is now a finding; before, it ended at forty without one.

**What was found.** Nothing. Each of the six rules passed at every screen of
the console as it stood, so these are guards.

**How it was shown to work.** Eleven faults were planted in turn in the
console's stylesheet and script. The new walks caught ten. Headings caught a
result title drawn two levels below the wizard's. Reading order, at 1 280
pixels, caught the plan's and result's figures laid out right to left, and
the result's figures lifted above its title. Tab order, at both widths,
caught a tabindex on the target's Browse, and the target's field and Browse
laid out right to left. Names caught a file's tick left unnamed, and the
acknowledgement's box named by no label; names and groups both caught that
label pointed at nothing. The focus ring, in both windows, caught the wizard
drawn hard against the dialog's sides, and the file tree and each of its
rows drawn hard against the tree's edge. The eleventh fault took away only
the tree's own padding. It cut no ring, because each row keeps its own and
the browser's ring reaches two pixels, so the walks were right to pass it.
The 238 earlier tests of the 23 suites these rules belong to passed all
eleven faults.

**What it is not.** The screens a kept plan or a resume shows are not
walked. Whether the wizard's headings say what they head, and whether its
order makes sense, are judgements left to the manual audit. Nor is this the
manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 48 (2026-12) — whatever the console does, it names the same way wherever it offers it

The coverage review left consistent identification (3.2.4) not yet judged:
whether controls that do the same thing are named the same way across the
console.

**The rule.** The audit's fortieth rule reads the action each control
carries and the name Chromium gives it, through
`Web.DomTests/ConsistentIdentification`. Two controls of one action do one
thing, so they are to be named alike. The rule walks 88 places, signed in
as the installation's owner, and reads the 88 actions offered in them:

- every view filled with sets, snapshots and jobs, and every dialog the
  views open;
- every screen one action inside a dialog moves to;
- a backup's listing and one of its folders;
- the dialogs that follow issuing an invite and making a pairing;
- every step of both wizards, and both screens of the set-up.

> **2026-12 ([Amendment 50](#amendment-50-2026-12--what-the-console-says-leans-on-no-sense-alone)).** The walk is now
> `Web.DomTests/EveryPlace`, shared with the rule that reads the console's
> words for shape, place and colour.

Some actions are named for what they do where they are offered. Each may
take only the names the rule lists for it, and the list says why:

- **Leaving a dialog.** Cancel where the dialog asks before it acts; Close
  where it says what was done.
- **Leaving the new-set wizard or a set's settings.** The wizard is
  cancelled. The settings are closed until something in them is changed,
  and then the change is discarded.
- **Saving a destination.** A new one is declared; one that exists has its
  changes saved.
- **Adding a pattern rule.** A filter among a new set's sources, an
  exclusion among its exclusions, and a rule in a set's settings, where a
  list beside it says which.
- **Restoring.** A row says Restore… beside the name of what the row holds.
  The foot of a backup's listing says whether it restores the backup or the
  folder on show.

An action named for the one item it acts on keeps its name's form. That
covers a folder expanded or collapsed, a step of the new-set wizard, a
run's details and a place in a listing or a picker. Moving on and back a
step is named one way in both wizards and the set-up, Next › and ‹ Back,
though each has an action of its own for it.

**What was found.** Three controls broke the rule.

- The dialog that follows issuing an invite was left by Done, and the one
  that follows a pairing by Later. Both say what was done, as the dialogs
  left by Close do, and both are now Close.
- The restore wizard moved on by Continue, where the new-set wizard moves
  on by Next ›, though the two share ‹ Back. The restore wizard now moves on
  by Next ›. Its source screen still says Open source, because moving on
  there opens the source.

**How it was shown to work.** Twelve faults were planted in turn in the
console's script, and the new tests caught all twelve. They were the
invite's and the pairing's reports left by Done and Later again; either
wizard moving on by Continue; a destination's removal left by Dismiss; the
set-up, and the restore wizard, moving back by another word; one Browse…
named Choose…; a backup row's restore named Recover by an attribute; a
folder's twist named Open; a set's settings adding a pattern; and the
listing's foot recovering. The 513 earlier tests passed eleven of the
twelve. The one they caught was the row named Recover by an attribute, which
the label-in-name rule finds because the name no longer holds the words the
control shows.

**What it is not.** The rule holds each action to one name. It does not
hold two actions that do alike to one name, unless it lists them together
as it does the steps on and back. Two cases of that kind are left for the
next pass:

- a destination's and a set's removal are opened by Delete… and carried out
  by Remove;
- the control that asks to end a pairing says Unpair…, and the one that
  ends it says End the pairing.

> **2026-12 ([Amendment 49](#amendment-49-2026-12--an-action-asked-about-first-is-named-by-one-word-from-what-opens-the-asking-to-what-does-it)).** Both are now named one way, from
> the control that opens the asking to the one that does it.

Nor does it judge whether a name says what its control does, or one word
used for two things, such as Cancel for leaving a dialog and for stopping a
run. Those are left to the manual audit, and NFR-UX-001 stays unmet until
that is done.

## Amendment 49 (2026-12) — an action asked about first is named by one word from what opens the asking to what does it

[Amendment 48](#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it)
left two cases for the next pass. A destination's and a set's removal were
opened by Delete… and carried out by Remove. The control that asks to end a
pairing said Unpair…, and the one that ends it said End the pairing.

**The rule.** The audit's forty-first rule holds part of WCAG 2.2's
consistent identification (3.2.4) and of labels that say what they are for
(2.4.6). When the console asks before it does something, it names that
action by one word in three places: the control that opens the asking, the
asking's title, and the control that does the action. A person who pressed
Remove… is asked to remove, and presses Remove.

`Web.DomTests/AskedActions` lists the twenty actions the console asks about
first, each with its word, in any of the forms the word takes: remove,
removed and removal are one word. It also lists the eleven other dialogs
the views open, and says why each asks about no one action:

- the new-set wizard and the four new-destination forms gather what
  something is to be, and are named for what they make;
- a set's and a destination's settings are named for what they hold;
- the passphrase is asked on the way to what was pressed for;
- a run's details say what it did;
- a destination's backups list what it holds.

The rule is walked as the installation's owner, through every view filled
with sets, snapshots, two restores left unfinished, two kept receipts,
pairings, an invite, a replica and a destination holding another
installation's backup. It reads every control that opens an asking, by the
name Chromium gives it. It presses every control in every view, and reads
the title of each dialog that opens and the control that does its action. A
dialog the rule lists neither way fails it, and so does a listed action
whose three places were not all read. Four askings show the control that
does the action on a later screen, and are read there:

- a snapshot's deletion, on the screen its dry run moves to;
- the restore wizard, on its plan;
- the resume of a restore left unfinished, on its plan;
- an adoption, on the screen that shows what the backup recorded.

For a destination's removal, a set's removal and the end of a pairing, the
rule also reads what the console says once the service has answered: the
report when it is done, and the warning when it is refused. Both must say
the action's word.

**What was found.** Three actions broke the rule.

- A destination's removal was opened by Delete… and titled Delete
  destination, and carried out by Remove destination. Nothing stored at the
  destination is deleted, as the dialog says. The opener is now Remove…,
  and the title Remove destination.
- A set's removal was opened by Delete… and titled Delete backup set, and
  carried out by Remove from configuration. The set's records and copies
  stay on disk, as the dialog says. The opener is now Remove…, and the
  title Remove backup set.
- The end of a pairing was opened by Unpair…, while its title and the
  control that ends it say End the pairing. The opener now says End the
  pairing… too.

What the console said once the service answered broke the rule as well.
Either removal, refused, said Delete refused; it now says the service
refused to remove the set, or the destination. An end of a pairing, refused,
said the service refused to unpair; it now says the service refused to end
the pairing. What each says when it is done (Destination removed, Backup
set removed, Pairing ended) already said the word. The pairing's dialog said
a destination that references the peer must be deleted first; it now says
removed, as the destination's own controls do.

**How it was shown to work.** On the console as it stood, the walk found
the three openers and two titles named another way, and the refusals of all
three actions failed. The walk's first run read each view's openers before
its cards had drawn, and missed the receipts' let-go; it now reads them once
every control in the view has been pressed.

Twenty faults were planted in turn in the console's script, and the new
tests caught all twenty:

- the three openers, the two titles and the three refusals as they stood
  before;
- a destination's removal reported as deleted, and the end of a pairing
  done by Unpair;
- ten in askings that already kept one word: retention applied by Run, a
  receipt's let-go titled Forget, write-only done by Provision alone, a
  resume done by Resume, an adoption done by Confirm, the restore wizard
  done by Run, a snapshot's deletion done by Erase, a full backup opened by
  Everything…, a pairing done by Connect, and the restart titled Reboot.

Planted all at once, the twenty passed the 517 earlier tests.

**What it is not.** The rule holds the three places of an asking to one
word. It does not judge whether the word is right for what the action does:
Delete stays for a snapshot's deletion, which does delete. What the console
says once the service answers is held only for the three actions renamed
here. A form that gathers what a new or existing thing is to be is not held
to one word, so a new destination is still declared, as Amendment 48
records. Nor is this the manual audit: NFR-UX-001 stays unmet until that is
done.

## Amendment 50 (2026-12) — what the console says leans on no sense alone

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) left
sensory characteristics (1.3.3) not judged: no test read the console's words
for shape, place or colour.

**The rule.** The audit's forty-second rule holds WCAG 2.2's sensory
characteristics. A word of where something is drawn, of its colour, shape or
size, or of a sound, is allowed in one of two uses:

- **A sense of the console's own**, which points at nothing on the screen.
  "Warning and above" names log levels by severity. A restored copy written
  "beside" a file sits in that file's folder. A file "left out" of a backup
  is not taken. Each such use is listed with what it means instead.
- **A pointer**, which names what it points at and leads there. "The list
  below is its authoritative job record" must be followed by the job list
  both in the order a screen reader reads and as drawn.

`Web.DomTests/SensoryWords` lists every use the console makes. It reads each
line of text the page shows, and the title, label, description and
placeholder of every element drawn. Each word of place, colour, shape, size
or sound must fall inside a listed use. For a pointer, the element that says
it must be followed by its target in the document, and the target must be
drawn below it. No use is listed for a colour, a shape or a sound, so the
console names none.

Each listed use names the place its test must see it in, and a test fails a
use of its places that it never saw. The list cannot keep a use the console
no longer makes.

The rule is walked as the installation's owner through every place
`Web.DomTests/EveryPlace` reaches: the walk of
[Amendment 48](#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it),
now shared by both rules. It is also walked through the places a pointer is
said from:

- the configuration with nothing declared, and the banner shown when the
  service is gone;
- a set's change that could not be compared, and the report of a set's save;
- a kept plan held to one made now, and one that could not be made again;
- a backup, and a restore source, that would not open.

**What was found.** Five places pointed where they did not lead.

- A backup that would not open said "see the message above" in its
  passphrase gate. A restore source that would not open said it in the
  restore wizard, and so did a kept plan that could not be made again. The
  message meant was a toast. Toasts sit at the window's foot and are read
  last, so "above" led nowhere a person could follow. Each place now says the
  service's reason itself: "The backup would not open:" and the reason, and
  likewise for the source and the kept plan. The console's `run` helper and
  the kept plan's request now hand the reason to the place that asked, as
  well as to the toast.
- A set's change that could not be compared said "the consequences below
  are unknown". With no comparison there was nothing below. It now says what
  the change would do is unknown.
- A set's save that changed nothing material said "What the service did with
  the save is listed above." The list is drawn below that sentence. It now
  says below.

The banner shown when the service is gone ("everything below is as of last
contact"), the configuration with nothing declared ("Declare a destination
below first") and the jobs view ("the list below is its authoritative job
record") already led where they said.

**How it was shown to work.** On the console as it stood, the gate, the
restore wizard, the kept plan and a set's change failed. The walk of every
place found no other use the list did not hold.

Fifteen faults were planted in turn in the console's script, style and page,
and the new tests caught all fifteen:

- the five places as they stood before, each one alone;
- the gate, the restore source and the kept plan each saying the outcome
  without the reason, and `run` handing no service refusal on;
- the report of a set's save drawn before the sentence that says it is
  below, and the jobs view drawn in reverse, so the job list is drawn above
  the sentence that says it is below;
- the banner moved after the page it says is below it, and the empty
  configuration saying a destination is to be declared above;
- the jobs view telling failed runs by colour, and the restore wizard
  saying a kept copy is written to the left of the file.

Planted all at once, less the two that change a line another changes, the
thirteen failed five of the 522 earlier tests. The jobs view drawn in
reverse broke the reading-order and tab-order rules, and the banner moved
after the page broke the narrow-window rule. The other eleven passed them.

**What it is not.** The rule reads what the walk and the listed places show.
Text drawn only in a state no test reaches is not read, such as a resume
whose plan could not be made, or a change still being compared. A use the
list holds is judged by its words, not by whether its sense is the one a
reader takes. Whether an instruction that names its target is clear enough
is left to the manual audit. Nor is this the manual audit: NFR-UX-001 stays
unmet until that is done.

> **2026-12 ([ADR-0032 Amendment 5](0032-mstest-as-the-test-framework.md#amendment-5-2026-12-the-browser-suite-runs-its-classes-concurrently)).** The walk read the diagnostics view before the
> service had said where its log's records go, so the card that says it was
> never read. With the suite's classes run side by side, it was read once,
> and its "Ring 2048 records" row was a use no entry listed. The step that
> shows a view, which every rule shares, now waits for that card, and the
> row is listed as the log's ring, sized: how many records the service's log
> keeps in memory.

## Amendment 51 (2026-12) — every view is reached two ways

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) left
multiple ways (2.4.5) not judged. Every view is reached from the bar, which
every view shows, and the review asked whether a console of seven views
needs a second way to them.

**The decision.** It has one, and it is held. Each view has an address of
its own, `#jobs` and the like, and the console shows whichever view its
address names: when the page opens, and whenever the address changes. The
browser keeps those addresses as it keeps any page's:

- an address typed or pasted into the tab opens its view;
- the tab's history lists each view visited, titled by its name
  ([Amendment 26](#amendment-26-2026-12--the-pages-title-says-which-screen-is-on-show)),
  and back and forward step through them;
- a reload shows the view it was on;
- an address opened before signing in shows its view once signed in.

WCAG's own examples of a second way are a list of the pages, a table of
contents, a site map and a search. The console holds its views' addresses to
serve as that second way, for seven views that the bar names on every one.
The manual audit may judge otherwise. If it does, the plain addition is a
list of the views on the overview.

**The rule.** The audit's forty-third rule, `Web.DomTests/MultipleWaysDomTests`,
walks every view four ways as the installation's owner:

- opened in a fresh page from its own address;
- opened from its own address before signing in, then signed in to;
- reached from the bar, then reloaded;
- reached from the bar in turn, then stepped back through to the overview
  and forward again.

Each time, the view the address names is the one view on show, the bar says
it is the page on show, and the page is titled by the view's name.

**What was found.** Nothing: the console already shows every view from its
address in each of the four ways. This is a guard.

**How it was shown to work.** Five faults were planted in turn in the
console's script, and the new tests caught all five:

- the address the page opened at ignored, so it opened on the overview;
- the view's name taken out of the address with the service's key;
- the bar replacing the tab's history entry instead of adding one;
- signing in landing on the overview;
- a reload forgetting the view.

The 533 earlier tests caught the first two, through the page-title rule's
view titled before the machine has answered. They passed the other three.
Planted all at once, the five failed at least 157 of the earlier tests
before the run stalled.

**What it is not.** A view's address carries no key, so it works in the tab
where the console was opened, and in a copy of that tab. In a fresh tab the
console asks first for the address the service gave, with its key, as it
always has. The dialogs a view opens have no address of their own and are
reached from their view. Nor is this the manual audit: NFR-UX-001 stays unmet
until that is done.

## Amendment 52 (2026-12) — a refused field says what to enter instead

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) held
error suggestion (3.3.3) in part. A field the console refuses says why
([Amendment 21](#amendment-21-2026-12--a-field-the-console-refuses-says-so-and-says-why)),
but whether it also says what to enter instead was not judged.

**The rule.** The audit's forty-fourth rule,
`Web.DomTests/ErrorSuggestionDomTests`, holds each field the console refuses,
where the console knows what it would take, to say so in the words that
describe the field. A screen reader landing on the field hears what was
refused and then what to enter:

- a passphrase refused at the gate, when applying retention and when
  removing a snapshot says which passphrase it takes;
- a confirmation that differs in set-up says to type the same in both
  fields, for the installation passphrase and for the first account's
  password;
- a first account's password that is the installation passphrase says to
  choose another;
- each thing set-up finds against a passphrase says what to change.

A refusal that is not of what was typed, such as a service busy with another
pass, asks for nothing again.

**What was found.** Nine refusals said what was wrong and not what to do:

- The three passphrase refusals said the passphrase did not open the backup,
  or any backup set here. They did not say which passphrase they take. The
  gate's dialog says it before the field, but the field is described by the
  refusal alone.
- The two confirmations said only "These do not match." and "The two
  passwords do not match."
- A first account's password that is the installation passphrase was only
  refused.
- Three of set-up's findings said what was wrong with a passphrase: one
  character repeated, a short run repeated, and very few different
  characters.

**The change.** Each now ends with what to enter:

- at the gate, "Enter the passphrase this backup was set up with.";
- when applying retention, "Enter the passphrase the backup sets here were
  set up with.";
- when removing a snapshot, "Enter the passphrase the set *name* was set up
  with.", naming the snapshot's set;
- "Type the same passphrase in both fields." and "Type the same password in
  both fields.";
- "Choose another password.";
- "Use several different words instead.", "Use words that do not repeat."
  and "Use more different letters, digits or punctuation."

**How it was shown to work.** On the console as it stood, all seven of the
rule's tests failed, each on the refusal without a suggestion.

Twelve faults were planted in turn, in the console's script and in what
the console host says of a passphrase, and the new tests caught all twelve:

- each of the nine refusals saying only what was wrong, as before;
- the deletion naming no set;
- retention, and a deletion, asking for the passphrase again whatever
  refused it, such as a service busy with another pass.

The 537 earlier tests caught only the set-up confirmation, through the two
tests that now hold its words. Eight of the other eleven put back wording
those tests passed before this change. The remaining three were run against
them and passed all 537.

**What it is not.** A refused sign-in says neither which of the account name
and the password was wrong nor what to type. Either would tell a stranger
which account names exist, and the criterion excepts a suggestion that would
weaken security. What the service says when it refuses a set or a
destination draft (a rule, a schedule, a destination's placement) is shown
in the service's words, and this rule does not judge them. Nor is this the
manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 53 (2026-12) — a field says what it takes in words on show

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) held
labels or instructions (3.3.2) in part. A label labels its control
([Amendment 19](#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over)),
and a field says what it asks for
([Amendment 24](#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which)).
Whether a field says what it takes, where a person could not guess it, was
not judged.

**The rule.** The audit's forty-fifth rule,
`Web.DomTests/FieldInstructionsDomTests`, reads every field on show in every
place `Web.DomTests/EveryPlace.cs` walks. It also reads the places that walk
does not reach: sign-in, the first account's creation at sign-in and at
set-up, a snapshot's removal, an archive's adoption, the timeline of two
sets, and letting every unfinished restore and every kept receipt go.

- Each field is named by words on show: a label that points at it or wraps
  it, or the text its `aria-labelledby` names. A placeholder goes at the
  first key, and a name only a screen reader hears is never seen, so
  neither counts.
- Each field is judged in `Web.DomTests/FieldForms.cs`. Either it takes a
  form a person could not guess (two times, a rate, a size, a percentage, a
  whole number, days, an address, a pattern), and its label or the line
  that describes it says that form, and what blank means where blank means
  something; or it is plain, and its label says all it takes.
- A field judged neither way is a finding, so a field added later is judged
  before it ships. So is a judgement no place showed.

**What was found.** On the console as it stood, the walk found 127 faults
in 88 places, 24 of them different:

- Six fields were named by no words on show. Set-up's passphrase and its
  confirmation, and the restore wizard's folder, had only a placeholder.
  The set editor's new rule had only a placeholder, and its chooser of
  list had nothing. The new-set wizard's exclusion had a name only a
  screen reader heard.
- Sixteen said their form, or what blank means, only in a placeholder or
  not at all: the service's background window, read limit, pool size, CPU
  limit and write-behind room; a destination's deep-verify and drill
  cadences, transfer limit, proof share, key sample and days away; an
  object store's region and prefix; a container's endpoint; a pairing's
  address; and a selection filter.
- The two priorities said neither that they take a whole number nor which
  way goes first, which only the paragraph beside them said.

The places past the walk were already right.

**The change.** Each label now says it, in the form the invite dialog's
"quota (GiB, blank = none)" already used:

- "background window (two times, e.g. 22:00-06:00; blank = any hour)", and
  the same for the read limit, the pool size, the CPU limit and the
  write-behind room;
- "transfer limit (a rate, e.g. 2 MiB/s; blank = unlimited)";
- "deep-verify every (days; blank = never)" for a peer or a store, and
  "blank = the default" for a local path, and the same for the drill;
- "(a whole number; blank = the default)" for the proof share and the key
  sample, and "warn after this many days away (blank = the default)";
- "priority (a whole number; higher goes first)", for a set and for a
  destination;
- "region (as the store names it, e.g. us-east-1)", "prefix (blank = the
  whole bucket)" and "the whole container";
- a container's endpoint is "a URL, https://…", and blank is the public
  service;
- a pairing's address is "an IP address or host name".

A rule's field is labelled: "New rule" in the set editor, with its chooser
labelled "kind", and "New exclusion" in the new-set wizard. A line under
the label, which the field names as its description, says what a rule
takes: a name, such as `node_modules`, or a pattern, such as `*.iso`, and
`Projects` or `*.docx` for a selection filter. Set-up's two passphrase fields
are labelled "Passphrase" and "The same passphrase, again". The restore
wizard's folder is named by the choice it belongs to, "A folder I choose".
The placeholders stay, as examples.

A small label's words now wrap at any width, as they already did below
720 pixels, so a longer label does not push its field past its card or
its dialog.

**How it was shown to work.** On the console as it stood, the walk's test
failed with the 127 faults above. The check's own test, and the test of the
places past the walk, passed.

Twenty-six faults were planted in turn, in the console's script and its
style sheet, and the new tests caught twenty-five of them:

- each of the eighteen labels saying its form, or what blank means, as it
  did before;
- each of the six fields named by no words on show again;
- the line saying what a rule takes left out, its field still pointing at
  it.

The last of these also passed all 544 earlier tests. Most of the others put
back what the console showed before, which those tests passed.

The twenty-sixth, a small label that never wraps, is layout, not words. The
new tests pass over it, but 24 runs of 16 earlier tests catch it: at 320
pixels, with the text spaced out or at twice its size, and with long names.
With the longer labels, a label that never wraps pushes its field past its
card or dialog.

**What it is not.** The rule holds that a form and the meaning of blank are
said, by the patterns `Web.DomTests/FieldForms.cs` holds each field to;
whether the words chosen are the clearest is left for the manual audit. Nor
is this the manual audit: NFR-UX-001 stays unmet until
that is done.

## Amendment 54 (2026-12) — a state told by colour is also told in words

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) held
use of colour (1.4.1) in part. A link among words is marked by more than its
colour
([Amendment 32](#amendment-32-2026-12--a-link-among-words-is-marked-by-more-than-its-colour)),
and a symbol that carries meaning says it in words
([Amendment 23](#amendment-23-2026-12--a-symbol-that-only-decorates-is-hidden-and-one-that-carries-meaning-says-it-in-words)).
Colour on a state's dot, chip or meter was not judged beyond that.

**The rule.** The audit's forty-sixth rule,
`Web.DomTests/ColourStateDomTests`, reads everything drawn in one of the
console's four state colours: ok, warn, serious and bad, and the soft form
of each that a background takes. It reads every place
`Web.DomTests/EveryPlace.cs` walks, and the places that walk does not reach:
the passphrase's strength at set-up; a draft with a defect, a warning, an
exclusion and a root read live; a destination whose drill failed and whose
sweep stopped; the count of notices; updates held; a service gone; and a
log holding a record at warning, with records dropped and a change of level
refused.

- Every rule of the stylesheet that draws in a state colour belongs to a
  family in `Web.DomTests/StateColours.cs`, and every rule a family names
  draws in one. A rule that draws in a state colour and no family names is a
  finding, so a colour added later is judged before it ships.
- A family says where its state is told besides its colour, in the element
  or in the one that holds it, and in what words. A step done says "done";
  the passphrase's strength says its band and whether it is accepted; a
  draft's defect says "To fix" and its warning "Worth knowing"; an exclusion
  says "exclude"; the connection's dot is told by "reachable" or
  "unreachable" beside it. A badge, a toast, a warning and the rest are told
  by their own words.
- Those words are what a person sees and a screen reader speaks. Text hidden
  from assistive technology does not count, and a symbol given words counts
  by its words, so a mark drawn and named is both seen and heard.
- An element drawn in a state colour that no family judges is a finding, and
  so is a family no place showed.

**What was found.** On the console as it stood, the walk found 36 faults in
88 places, the places past it 19 more, and the stylesheet three:

- In each of the three wizards (set-up, a new set and a restore), a step done
  differed from a step to come only by its green text. Nothing drawn or said
  told that it was done.
- The colour of the passphrase's meter was all that told whether the
  passphrase would be accepted: red for too short or weak, amber for fair,
  green for strong. The bar's length showed its score, and what was found of
  the passphrase was said, but neither its band nor whether it passed.
- A draft's defect, which refuses the save, and its warning, which does not,
  stood in one list drawn alike. The stylesheet's note that "the colour says
  so before the wording does" was not so: both were drawn in the warning
  colour.
- An exclusion was told from an inclusion by its colour and a minus sign,
  which a screen reader read as "minus".
- With updates held, the connection's dot kept the colour of the last
  connection while the words beside it said only "updates held".
- The line saying records were dropped had a rule drawing it in the warning
  colour, but a card's subtitle rule outranked it, so the rule drew nothing.

**The change.**

- A step done carries a check mark that a screen reader hears as "done", in
  all three wizards. The green stays, repeating it.
- Beneath the meter the strength is said in words, "Strength: fair —
  accepted.", with what was found of the passphrase, and it is heard as it
  changes
  ([Amendment 17](#amendment-17-2026-12--what-the-console-says-as-a-person-types-or-ticks-is-heard-once-as-it-changes)).
- A draft's defect begins "To fix:" and its warning "Worth knowing:". The
  rule that claimed a colour of its own for a warning is gone.
- An exclusion's sign is heard as "exclude", and an inclusion's as
  "include".
- While updates are held
  ([Amendment 42](#amendment-42-2026-12--a-person-can-hold-the-consoles-figures-still)),
  the dot is drawn in no state colour; when they are let go it shows the
  connection again.
- The dropped-records line is drawn in the warning colour, as its rule
  meant, beside its words.

**How it was shown to work.** On the console as it stood, the walk's test,
the test of the places past it and the stylesheet's test failed with the
faults above; the check's own test passed.

Thirteen faults were planted in turn, in the console's script and its
stylesheet, and the new tests caught all thirteen:

- a step done with no mark, in each of the three wizards;
- a step done marked, but its mark named by no words;
- a step done marked, but its mark hidden from a screen reader;
- a draft's defect, and then its warning, not saying which it is;
- the strength not said, and then said without whether it is accepted;
- an exclusion told by its colour and a bare sign;
- the dot keeping its state while updates are held;
- the dropped-records line's rule outranked again;
- the step on show drawn in a state colour, which no family judges.

Nine of these put back what the console showed before, which the earlier
tests passed. All 547 earlier tests also passed three of the other four:
the hidden mark, the strength without its verdict, and the step on show in
a state colour. One earlier test, the symbol rule's walk of the new-set
wizard
([Amendment 23](#amendment-23-2026-12--a-symbol-that-only-decorates-is-hidden-and-one-that-carries-meaning-says-it-in-words)),
caught the mark named by no words.

**What it is not.** The rule holds that a state drawn in colour is told by
the words its family names; whether those words tell it well is left for
the manual audit. It judges the four state colours. The accent colour, which
marks what is chosen or where a person is, is told by other rules: where a
person is, by
[Amendment 20](#amendment-20-2026-12--where-a-person-is-in-the-console-is-said-as-well-as-shown). Nor is this
the manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 55 (2026-12) — a link says where it goes

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) held
link purpose (2.4.4) in part. Every link is named
([Amendment 1](#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named))
by the words it shows
([Amendment 25](#amendment-25-2026-12--a-controls-name-holds-the-words-it-shows)).
Whether each name says where its link goes was not judged.

**The rule.** The audit's forty-seventh rule,
`Web.DomTests/LinkPurposeDomTests`, reads every link on show, and every
button the console draws as a link, which a person meets as one. It reads
every place `Web.DomTests/EveryPlace.cs` walks. It also reads the one link
that walk does not reach: on the overview of a console with no backup set,
a link set among words sends a person to the configuration.

`Web.DomTests/LinkPurpose.cs` judges each link:

- It is named by words: the text its `aria-labelledby` names, its
  `aria-label`, or the words it holds that a screen reader speaks. A symbol
  given words counts by its words.
- Its name is not one of the words that say nothing of where a link goes on
  their own, such as "here", "click here", "more", "details" or "open".
- No two links named alike in the same words around them (the sentence,
  list item, table cell or navigation that holds them) go to different
  places. Where a link goes is its address, or what a button drawn as a link
  does.

Each place the walk's links go must be seen somewhere: the seven views, the
link past the bar, a job's details, a folder chosen in the picker and a
step through a backup's folders.

**What was found.** Nothing. The console's links are the seven view tabs,
the link past the bar and the configuration link of a console with no set;
its buttons drawn as links are a job's details, the picker's folders and a
backup's folders. Each was named by words that say where it goes, and none
was named like another going elsewhere. The rule is a guard.

**How it was shown to work.** The check's own test plants a link named by
no words, links named "here" and "More", and two links named "Report" in one
sentence that go to different places, and finds each. It passes over a link
named by its words or by its label, links named alike whose words around
them tell them apart, links named alike that go to the same place, a hidden
link and every link behind an open modal dialog. Seven faults were
planted in turn and the new tests caught all seven: the link past the bar
named "Click here", the empty overview's link named "here", two view tabs
named alike, a job's details named "Details", a backup's crumb and a
picker's folder each named by its sign alone, and a backup's folder named
"Open". The 551 earlier tests caught four and passed three: the empty
overview's "here", the two tabs named alike and the folder named "Open".

**What it is not.** The rule holds that a link is named, not by words that
say nothing alone, and not like another going elsewhere; whether the words
chosen say where it goes well is left for the manual audit. Nor is this the
manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 56 (2026-12) — a heading says what it heads, and a label tells its field apart

The [WCAG coverage review](../review/2026-12-wcag-coverage-review.md) held
headings and labels (2.4.6) in part. A label labels its control
([Amendment 19](#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over)),
a field says what it asks for
([Amendment 24](#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which)),
and the headings outline each view and dialog
([Amendment 43](#amendment-43-2026-12--the-headings-outline-every-dialog-and-every-view-filled)).
Whether a heading says what it heads, and whether a field's label tells it
from the fields around it, was not judged.

**The rule.** The audit's forty-eighth rule,
`Web.DomTests/HeadingsAndLabelsDomTests`, reads every heading and every
field on show in every place `Web.DomTests/EveryPlace.cs` walks, from the
accessibility tree the browser builds. A person who moves from heading to
heading, or from field to field, hears each name with little around it: the
group, dialog, region or table row that holds it, and for a heading the
heading above it. `Web.DomTests/HeadingsAndLabels.cs` holds that:

- every heading is named by words, and not by words that say nothing
  alone, such as "Details", "Information" or "Other";
- every heading heads something: something is shown between it and the
  next heading at its level or above;
- no two headings at one level beneath the same heading, in the same
  holder, are named alike;
- no field is named by words that say nothing alone, such as "Value" or
  "Input";
- no two fields, whatever kind each is, are named alike with no group,
  dialog, region or row named apart around them to tell them apart.

**What was found.** Three faults, in two places:

- The Maintenance view's "Verify a destination" and "Sync destinations"
  cards each ask for a set and a destination, in fields named "Set" and
  "Destination". Nothing around them told the two cards' fields apart: a
  person moving through the fields heard "Set" twice and "Destination"
  twice. Each of the view's four action cards is now a group named by its
  heading, so each field is heard with the name of the card that holds it.
- The restore wizard's field for the folder a person chooses was named by
  the choice beside it, "A folder I choose", so the choice and the field
  sounded alike. It now has a label of its own on show, "The folder's
  path".

**How it was shown to work.** The check's own test plants a heading named
by no words, a heading named "Details", a heading with nothing beneath it,
two headings named alike beneath one, two fields named alike in one region,
a text field named like the choice beside it and a field named "Value", and
finds each. It passes over headings named alike beneath different headings,
fields named alike in groups named apart, a hidden heading and all that is
behind an open modal dialog. Eight faults were
planted in turn and the new tests caught all eight: the Maintenance cards
held in no group, the sync card's group named by the card beside it, the
folder's path named as the choice beside it and then named "Value", a
heading named "Details" and then by its sign alone, a heading with nothing
beneath it, and two headings named alike beneath one. The 554 earlier tests
caught three, through the rule that a heading is named by its words, and
passed the other five: both faults of the Maintenance cards, both of the
folder's path, and the heading with nothing beneath it.

**What it is not.** The rule holds that headings and labels are named, not
by words that say nothing alone, and are told apart where they sit; whether
the words chosen say it well is left for the manual audit. Buttons are
judged by the rules for naming an action the same way wherever it is
offered ([Amendment 48](#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it))
and for where a link goes
([Amendment 55](#amendment-55-2026-12--a-link-says-where-it-goes)). Nor is
this the manual audit: NFR-UX-001 stays unmet until that is done.

## Amendment 57 (2026-12) — a part said in another language says so

[Amendment 39](#amendment-39-2026-12--what-the-console-was-found-not-to-do-is-held)
left language of parts (3.1.2) untested: it rested on the console writing in
English only. Since [ADR-0237](0237-the-consoles-words-reach-the-browser-in-its-language.md),
the console says the link past the bar and the bar itself in the language the
browser asks for, and the rest of the page still in English.

**The rule.**

- The page stays declared English while English is most of it.
- Each part said from the words carries their language in its own `lang`.
  Where the words are English, nothing is marked.
- A part is marked whole only where every word in it is the words', or a
  name: the product's, the machine's, or the person's signed in.
- Once the last view moves, the page itself takes the words' language, and
  the parts' marks go.

> **Amended 2026-12** ([Amendment 58](#amendment-58-2026-12--the-page-is-declared-in-its-words-language)):
> the page is declared in its words' language, and no part said from them
> carries a mark of its own. A part in another language says which.

**What holds it.** `Web.DomTests/ShellPseudoLocalisedDomTests` opens the
console in a browser asking for `qps-ploc`, and finds the link past the bar
and the bar marked with it while the page is declared English. A browser
naming no language finds neither marked. `Web.Tests/ConsolePageWordsTests`
holds each part to be marked as one in the markup. Three mutants put back a
fault each, and each failed a test: neither part marked, both marked though
the words are English, and the link past the bar not marked as a part.

## Amendment 58 (2026-12) — the page is declared in its words' language

[Amendment 57](#amendment-57-2026-12--a-part-said-in-another-language-says-so)
kept the page declared English while English was most of it. Since
[ADR-0237 Amendment 25](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-25-2026-12--what-removing-a-set-says-and-the-pages-ways-of-writing-english-gone)
no part of the page writes its own English. Since
[ADR-0238](0238-a-request-is-answered-in-the-language-its-caller-reads.md) the service answers in the page's language and names the
language of what it said before anyone asked. The page now takes its words'
language ([ADR-0237 Amendment 26](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)).

**The rule.**

- The page is declared in its words' language before any part is drawn.
- No part said from the words carries a mark of its own.
- A part in another language says which in its own `lang`. A part of a
  language not known says so with an empty one.
- Beside a service older than contract 1.117, a toast that is wholly an
  answer is of a language not known, whether it is the service's or the
  console host's. The count the page says inside it is marked with the
  words' language.

**What holds it.** `Web.DomTests/ShellPseudoLocalisedDomTests` opens the
console in a browser asking for `qps-ploc`. It finds the page declared in
that language, the link past the bar and the bar reading in it with no mark
of their own, and nothing in the page's body marked. A browser naming no
language finds the page declared English.
`Web.Tests/ConsolePageWordsTests` holds that no part of the markup marks a
language of its own. Every walk of the console in another language reads a
part's language through `Web.DomTests/PageLanguage`. It names the element
nearer than the page that marked the part, so a part marked again with the
page's language fails. ADR-0237 Amendment 26 lists the mutants.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Proposed | Written with the Phase-2 service boundary built and both bindings proven |
| 2026-08 | Accepted | First front end beyond the CLI; Q18/Q19 left open and respected |
| 2026-12 | Accepted | Amendment 1: every control and dialog the console shows has an accessible name, read from the browser's accessibility tree and held by `Web.DomTests/AccessibleNameDomTests`; the dialog is named by its title, and six schedule controls were named |
| 2026-12 | Accepted | Amendment 2: the console's text meets WCAG 2.2's contrast in both themes, worked out from the colours the browser computed and held by `Web.DomTests/TextContrastDomTests`; headings, a danger button, the dark red and three dimmed states were brought up to it |
| 2026-12 | Accepted | Amendment 3: every field the console shows can be told from what is around it, and focus is shown wherever a keyboard moves it, held by `Web.DomTests/NonTextContrastDomTests`; fields take an edge of their own that stands 3:1 in both themes |
| 2026-12 | Accepted | Amendment 4: whatever a click does in the console a keyboard can do, and a view that draws again keeps the keyboard's place, held by `Web.DomTests/KeyboardReachDomTests`; rows hold controls, links with nowhere to go became controls, the picker's choice shows to focus |
| 2026-12 | Accepted | Amendment 5: whatever a pointer acts on in the console is at least 24 pixels or has room around it, held by `Web.DomTests/TargetSizeDomTests`; small buttons and the controls that read as links are 24 pixels tall |
| 2026-12 | Accepted | Amendment 6: what the keyboard moves to in the console is never hidden behind what stays over the page, held by `Web.DomTests/FocusObscuredDomTests`; the page and the folder picker leave room for what stays over them, and a warning that keeps coming is shown once |
| 2026-12 | Accepted | Amendment 7: the console fits a window 320 pixels wide, with nothing scrolling across but a table in a box of its own, held by `Web.DomTests/ReflowDomTests`; in a narrow window the top bar's tabs wrap, cards side by side take one row each, labels wrap, and the banner sits under the bar as drawn |
| 2026-12 | Accepted | Amendment 8: what an action takes from the keyboard is given back, never left on the page itself, held by `Web.DomTests/FocusAfterActionDomTests`; the place focus last had in a view is kept, and a control disabled while its work runs, removed, or replaced while a dialog was open gives focus back to itself or to what took its place |
| 2026-12 | Accepted | Amendment 9: with its text given the room WCAG's text spacing asks for, the console loses nothing, held by `Web.DomTests/TextSpacingDomTests`; the top bar's tabs wrap at every width, and the reflow check finds a box scrolling its own words across |
| 2026-12 | Accepted | Amendment 10: whatever a keyboard does in a dialog that stays open leaves focus inside it, held by `Web.DomTests/FocusInDialogDomTests`; an open dialog keeps a place of its own, and a dialog drawn again gives focus to the same control or to the new screen's first |
| 2026-12 | Accepted | Amendment 11: Tab moves through the console in the order it reads, judged where each two controls part and held by `Web.DomTests/TabOrderDomTests` in every view, the dialogs and the new-set wizard at two widths; in a narrow window the top bar wraps in the markup's order, the tabs before the buttons |
| 2026-12 | Accepted | Amendment 12: a screen opened over another, a set's section or the step that confirms a material edit, gives focus back to the control that opened it when it gives way, held by `Web.DomTests/FocusInDialogDomTests`; the confirm step takes focus as it opens, and focus is never given back to a hidden control |
| 2026-12 | Accepted | Amendment 13: with the text spaced out, every dialog the views open and every step of the new-set wizard lose nothing at either size, held by `Web.DomTests/TextSpacingDomTests`; the check counts as lost what a box around it cuts off above or below; a warning's sign hangs in its padding, so its markup runs as one block of text and no longer pushes the write-only dialog across |
| 2026-12 | Accepted | Amendment 14: a name or a path as long as the console may be given is shown whole, in a window 320 pixels wide and with its text spaced out at 320 and 1 280, held by `Web.DomTests/LongNamesDomTests`; what carries a name or path breaks it where it must, the selection tree, chips and the file a run is reading wrap rather than cut it short, and the caption under the overview's meter takes a line of its own, held by `Web.DomTests/ReflowDomTests` |
| 2026-12 | Accepted | Amendment 15: a box that scrolls up and down shows at least three of its own lines, held by `Web.DomTests/TextSpacingDomTests` through the check every text-spacing test runs; the new-set wizard's note on what Create leaves scrolls with the step, which a window 320 by 640 with the text spaced out had left 4 pixels |
| 2026-12 | Accepted | Amendment 16: a message the console writes in answer to an action, where focus does not go, lands in a live region the page had before it, and is written afresh when said again, held by `Web.DomTests/StatusMessagesDomTests`; a refusal of retention, of a snapshot's deletion and at the passphrase gate is said in an alert region that stands from the dialog's opening, and the gate no longer draws itself again to say one |
| 2026-12 | Accepted | Amendment 17: what the console says as a person types or ticks lands in a live region the page had before, and a live region is written only when what it says changes, held by `Web.DomTests/StatusMessagesDomTests`; a set's defects and warnings, the next runs, the summary of what is ticked, the capture preview, the volume snapshot report, the set-up findings, the mismatch line and the first account's rules are status regions, written through one function that leaves a region alone when its words have not changed |
| 2026-12 | Accepted | Amendment 18: the sign-in screen is drawn once for what it asks and patched after, so its refusal lands in an alert region it was drawn with, is said again at each attempt and not as the service is asked again, and a password being typed is no longer wiped every thirty seconds, held by `Web.DomTests/StatusMessagesDomTests` and `Web.DomTests/SignInDomTests`; the set-up meter's bar, which filled the meter at any score once typing began, is drawn at its score, held by `Web.DomTests/SetupCeremonyDomTests` |
| 2026-12 | Accepted | Amendment 19: each set of radio buttons the console shows is a group named by the words over it, or for what it chooses, and each label it shows labels a control, the titles of a dialog's parts being headings, held by `Web.DomTests/StructureDomTests` |
| 2026-12 | Accepted | Amendment 20: the section on show says it is the page, and the step the set-up ceremony and the restore wizard are at says it is the step, as the new-set wizard's did, held by `Web.DomTests/CurrentPlaceDomTests` |
| 2026-12 | Accepted | Amendment 21: a field the console refuses is marked so while the refusal stands, and is described by what the console says of it, held by `Web.DomTests/RefusedFieldsDomTests` |
| 2026-12 | Accepted | Amendment 22: every column of buttons is headed for what it does, a table of labels and values heads each row with its label, and the snapshot browser heads its columns, held by `Web.DomTests/TablesDomTests` |
| 2026-12 | Accepted | Amendment 23: a symbol the console draws that only decorates is hidden from assistive technology, one a style draws is silent, and one that carries meaning is an image named by the words it means, held by `Web.DomTests/GlyphsDomTests` |
| 2026-12 | Accepted | Amendment 24: a password or passphrase field says whether it asks for one held or one being chosen, an account name says it is one, every autocomplete word is one a browser reads, and no field refuses a paste; the gate and the restore wizard ask for the passphrase as one held, held by `Web.DomTests/InputPurposeDomTests` |
| 2026-12 | Accepted | Amendment 25: each control's accessible name holds the words it shows, its own text or its labels', and the new-set wizard's selection-filter field is named by its label, held by `Web.DomTests/LabelInNameDomTests` |
| 2026-12 | Accepted | Amendment 26: the page's title names the view on show and the machine whose service answers, or the gate on show by its heading, and follows the screen as it changes, held by `Web.DomTests/PageTitleDomTests` |
| 2026-12 | Accepted | Amendment 27: a control with focus that a toast or the banner arrives over is scrolled just clear of it, and one scrolled out of view is left where it is, held by `Web.DomTests/FocusObscuredDomTests` |
| 2026-12 | Accepted | Amendment 28: a control that takes focus or is changed from the keyboard leaves the address, the dialog, the section and the gate as they were and keeps focus, and the selection tree, the destination list and set-up's screen keep focus as they are drawn again, held by `Web.DomTests/ContextChangeDomTests` |
| 2026-12 | Accepted | Amendment 29: what deletes, or changes what is kept beyond having it back, is asked first in a dialog that names it, and revoking an invite, which the configuration view did as its button was pressed, now asks first, held by `Web.DomTests/ErrorPreventionDomTests` |
| 2026-12 | Accepted | Amendment 30: the restore wizard and a look at a backup's files touch their restore source every ten minutes while open, on show or hidden, so that the service's thirty minutes untouched does not close it on a person still choosing, and stop twenty hours after the person's last key or click, held by `Web.DomTests/TimeLimitDomTests` |
| 2026-12 | Accepted | Amendment 31: a toast stays until the person lets it go by a control of its own, named Dismiss and described by its words, and focus goes to the next toast or back where it was; while a dialog is open the toasts sit in it, where they can be reached, and the dialog leaves room for them, held by `Web.DomTests/ToastDomTests` |
| 2026-12 | Accepted | Amendment 32: a link set among words is marked by more than its colour, by an underline, a line along its foot or a weight or slant its words lack, as drawn and not only under a pointer; nothing needed fixing, so the rule stands as a guard, held by `Web.DomTests/LinksInTextDomTests` |
| 2026-12 | Accepted | Amendment 33: what a person entered in a process of several steps is there again when they come back to it; the restore wizard's Back keeps the step's set, copy, day, folder and choices as Continue does, and the backup the wizard was opened on names the set and day once, held by `Web.DomTests/RedundantEntryDomTests` |
| 2026-12 | Accepted | Amendment 34: the folder picker's Browse says whether the picker beneath it is open, and opening a folder, going up, choosing one or a listing refused leaves focus where the person now is, never on the page and never taken from where they put it, held by `Web.DomTests/FolderPickerDomTests` |
| 2026-12 | Accepted | Amendment 35: a page hidden behind another tab renews its session in any hour it has sent nothing else, so the service's eight hours unused do not sign out a person who stepped away, and stops twenty hours after their last key or click, held by `Web.DomTests/SessionTimeLimitDomTests` |
| 2026-12 | Accepted | Amendment 36: what a pointer or focus shows takes room kept for it, covering and moving nothing, stays as the pointer moves onto it and stays until the pointer and focus have both left; the folder picker's choose button already kept to it, a dead rule for the selection tree's row actions is removed, and the style sheets are surveyed so that another such rule is held before it ships, held by `Web.DomTests/ContentOnHoverDomTests` |
| 2026-12 | Accepted | Amendment 37: nothing the console draws of itself moves for more than five seconds; a meter for a run not yet counted, which slid for as long as the counting took, is drawn still and across its whole track, and no view drawn without a press carries a keyframe animation, held by `Web.DomTests/MotionDomTests` |
| 2026-12 | Accepted | Amendment 38: every dialog the console opens, every screen one action in it moves to, every step of its two wizards and the step that confirms a set's edit can be left from the keyboard without saving or running anything, by its close or cancel control or by its way back and then that control; nothing was changed, held by `Web.DomTests/NoKeyboardTrapDomTests` |
| 2026-12 | Accepted | Amendment 39: seven criteria the WCAG coverage review found met by construction are held: no key pressed on its own does anything, a press acts on nothing until it is released, the page listens for no gesture, drag or motion, nothing locks or is laid out by orientation, nothing is drawn as an image, and the bar is the same on every view; nothing was changed, held by `Web.DomTests/ByConstructionDomTests` |
| 2026-12 | Accepted | Amendment 40: the first Tab on every view reaches a link past the bar, drawn only while it has focus, moving the bar down for it rather than covering it, and putting focus on the view's heading; the brand's name is the page's one first-level heading, and signing in and creating the first account are headed at the first level; held by `Web.DomTests/BypassBlocksDomTests` |
| 2026-12 | Accepted | Amendment 41: with only its text at twice its size, the console loses nothing at 1280 pixels wide, in every view, every dialog the views open and every step of the new-set wizard; the bar's round buttons and the selection tree's marks, sized in pixels around a glyph, now grow with it; held by `Web.DomTests/TextResizeDomTests` |
| 2026-12 | Accepted | Amendment 42: a person can hold the console's figures still. A button in the bar, Hold updates, stops every poll and progress event from redrawing the page until it is let go, and letting go asks for everything again at once; held by `Web.DomTests/HoldUpdatesDomTests` |
| 2026-12 | Accepted | Amendment 43: the headings outline every dialog the views open, every step of the new-set wizard and every view filled with sets, snapshots and jobs: a dialog leads with its title at the third level, and no level is passed over; already true, now held by `Web.DomTests/HeadingOutlineDomTests` |
| 2026-12 | Accepted | Amendment 44: the audit walks what the installation's owner sees. Eighteen rules' walks sign in as the owner, with a replica only a re-point moves, a claim waiting on the owner and the notice it raised, through `Web.DomTests/InstallationOwner`; seven view walks wait for the configuration view's second drawing. A notice with more than one control now fits 320 pixels |
| 2026-12 | Accepted | Amendment 45: the console's words are read in the order they are drawn. The audit's thirty-ninth rule judges every run of words on show against the one before it, in the views, the dialogs and the new-set wizard at 1 280 and 320 pixels wide, through `Web.DomTests/ReadingOrder`. Nothing was found; the rule is a guard |
| 2026-12 | Accepted | Amendment 46: the restore wizard is walked to its result by the rules that judge what is drawn: text spacing, text resize, reflow, long names, target size and both contrasts, through `Web.DomTests/RestoreWizardWalk`. The plan's and the result's figures now wrap at 320 pixels, and the wizard breaks a name or path with nowhere to break |
| 2026-12 | Accepted | Amendment 47: the restore wizard is walked to its result by the rules that judge what is read: headings, reading order, tab order, names, groups of choices and the focus ring, through `Web.DomTests/RestoreWizardWalk`; the focus-ring check is `Web.DomTests/FocusRing`, shared with the new-set wizard. Each rule passed as the console stood |
| 2026-12 | Accepted | Amendment 48: whatever the console does, it names the same way wherever it offers it. The audit's fortieth rule reads each control's action and accessible name across the views, dialogs, screens, listings and both wizards through `Web.DomTests/ConsistentIdentification`. The invite's and the pairing's reports were left by Done and Later, and are now left by Close; the restore wizard moved on by Continue, and now moves on by Next › as the new-set wizard does |
| 2026-12 | Accepted | Amendment 49: an action asked about first is named by one word from what opens the asking to what does it. The audit's forty-first rule reads the opener, the title and the control that does each of twenty actions through `Web.DomTests/AskedActions`. A destination's and a set's removal were opened and titled Delete, and are now Remove; the end of a pairing was opened by Unpair…, and is now End the pairing…; their refusals now say the same word |
| 2026-12 | Accepted | Amendment 50: what the console says leans on no sense alone. The audit's forty-second rule reads every place `Web.DomTests/EveryPlace` walks, and the places a pointer is said from, through `Web.DomTests/SensoryWords`. A backup, a restore source and a kept plan that failed said "see the message above" of a toast read last; each now says the service's reason. A comparison that could not be made no longer points at consequences below, and a set's save says its report is below |
| 2026-12 | Accepted | Amendments 41 and 50 noted: with the suite's classes run side by side (ADR-0032 Amendment 5), the text-enlarging check no longer gives an element drawn between its two measurings a mark already given, held by `Web.DomTests/TextResizeTests`, and the walk of every place reads the diagnostics view once the service has said where its log's records go, which lists one more use of a sensory word |
| 2026-12 | Accepted | Amendment 51: every view is reached two ways, from the bar and from its own address. The audit's forty-third rule, `Web.DomTests/MultipleWaysDomTests`, opens every view from its address, from its address before signing in, by reloading it, and by stepping back and forward through the views visited; each time the view named is the one on show, said so in the bar and titled by name. A guard: the console already did all four |
| 2026-12 | Accepted | Amendment 52: a refused field says what to enter instead. The audit's forty-fourth rule, `Web.DomTests/ErrorSuggestionDomTests`, holds the passphrase refused at the gate, at retention and at a deletion to say which passphrase it takes, set-up's confirmations to say to type the same in both fields, a password that is the passphrase to say to choose another, and each thing found against a passphrase to say what to change; nine refusals that said only what was wrong now say it |
| 2026-12 | Accepted | Amendment 53: a field says what it takes in words on show. The audit's forty-fifth rule, `Web.DomTests/FieldInstructionsDomTests`, holds every field to be named by words on show, not a placeholder or a name only a screen reader hears, and each field `Web.DomTests/FieldForms.cs` judges to take a form to say that form, and what blank means, in its label or the line that describes it; six fields were named by no words on show and eighteen said their form only in a placeholder or not at all, and now each says it |
| 2026-12 | Accepted | Amendment 54: a state told by colour is also told in words. The audit's forty-sixth rule, `Web.DomTests/ColourStateDomTests`, holds whatever the console draws in a state colour to tell that state by words a person sees and a screen reader speaks, as its family in `Web.DomTests/StateColours.cs` says, and every rule of the stylesheet that draws in a state colour to belong to a family; a step done in each wizard, the passphrase's strength, a draft's defect and its warning, an exclusion and the connection's dot while updates are held were told by colour alone, and now each is told in words |
| 2026-12 | Accepted | Amendment 55: a link says where it goes. The audit's forty-seventh rule, `Web.DomTests/LinkPurposeDomTests`, holds every link, and every button drawn as a link, to be named by words that say where it goes, judged by `Web.DomTests/LinkPurpose.cs`, and no two named alike in the same words around them to go to different places; a guard: every link the console shows already said where it goes |
| 2026-12 | Accepted | Amendment 56: a heading says what it heads, and a label tells its field apart. The audit's forty-eighth rule, `Web.DomTests/HeadingsAndLabelsDomTests`, holds every heading to be named by words that say something alone, to head something and not to be named like another beneath the same heading, and every field to be told apart from fields named alike, judged by `Web.DomTests/HeadingsAndLabels.cs`; the Maintenance view's action cards became groups named by their headings, and the restore wizard's folder field gained a label of its own |
| 2026-12 | Accepted | Amendment 57: a part said in another language says so. Since ADR-0237 the link past the bar and the bar are said in the language the browser asks for, and each carries it in its own `lang` while the page is declared English, held by `Web.DomTests/ShellPseudoLocalisedDomTests` and `Web.Tests/ConsolePageWordsTests` |
| 2026-12 | Accepted | Amendment 58: the page is declared in its words' language. Since ADR-0237 no part of the page writes its own English, and since ADR-0238 the service names the language of what it said, so the page takes its words' language and no part said from them marks its own; a part in another language says which. Held by `Web.DomTests/ShellPseudoLocalisedDomTests`, `Web.Tests/ConsolePageWordsTests` and every walk in another language through `Web.DomTests/PageLanguage` |
