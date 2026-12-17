# WCAG coverage review — where the console's automated audit stands

**Subject:** the local web console as it stands after [ADR-0036](../adr/0036-local-web-console.md) Amendment 38, read against every success criterion of WCAG 2.2 at levels A and AA
**Purpose:** say, criterion by criterion, what NFR-UX-001's automated audit holds, what nothing in the console could fail, what does not apply, and what is left for the manual audit
**Outcome:** of the 55 criteria: 25 held; 9 held in part; 9 met by construction; 8 not applicable; 4 not yet judged. The audit holds what a browser can measure. What is left is mostly what needs a person to judge words: whether a link's name says where it goes, whether a heading says what it heads, whether instructions are enough. NFR-UX-001 stays unmet until the manual audit is done.

---

## Why this pass exists

NFR-UX-001 asks for the console to meet WCAG 2.2 at level AA, checked by an automated audit and then by a manual one. The automated audit has been built one rule at a time, each rule an amendment to ADR-0036 and each held by a test in `Web.DomTests`. Thirty-eight amendments in, nothing yet said which criteria those rules cover and which they leave. Without that, the manual audit would start with no map. This review is the map.

WCAG 2.2 has 56 criteria at levels A and AA. One of them, parsing (4.1.1), is obsolete and always satisfied, so 55 are read here.

## How each criterion is graded

- **Held**: a rule of the automated audit holds the criterion, as far as a browser can measure it. The rule's amendment is linked, and names the test that holds it.
- **Held in part**: a rule holds part of the criterion. The part it does not hold is named.
- **Met by construction**: nothing the console draws could fail the criterion, for the reason given. No test holds it, so a change could break it unseen.
- **Not applicable**: the console has no content of the kind the criterion is about.
- **Not yet judged**: no rule holds any of it. It is left for the manual audit.

"Held" is a claim about the automated audit, in Chromium. It is not a claim that a person using assistive technology has tried the console. That is what the manual audit is for.

## The criteria

| Criterion | Name | Level | Standing | Why |
|---|---|---|---|---|
| 1.1.1 | Non-text content | A | Held | Every control and dialog is named ([1](../adr/0036-local-web-console.md#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named)); a symbol that only decorates is hidden and one that carries meaning says it in words ([23](../adr/0036-local-web-console.md#amendment-23-2026-12--a-symbol-that-only-decorates-is-hidden-and-one-that-carries-meaning-says-it-in-words)). |
| 1.2.1 | Audio-only and video-only (prerecorded) | A | Not applicable | The console has no audio or video. |
| 1.2.2 | Captions (prerecorded) | A | Not applicable | No audio or video. |
| 1.2.3 | Audio description or media alternative (prerecorded) | A | Not applicable | No audio or video. |
| 1.2.4 | Captions (live) | AA | Not applicable | No audio or video. |
| 1.2.5 | Audio description (prerecorded) | AA | Not applicable | No audio or video. |
| 1.3.1 | Info and relationships | A | Held in part | Groups of choices are named and a label labels its control ([19](../adr/0036-local-web-console.md#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over)); a table says what each column and row holds ([22](../adr/0036-local-web-console.md#amendment-22-2026-12--a-table-says-what-each-column-and-row-holds)). The headings' outline is not judged: the console's views open at a second-level heading under no first. |
| 1.3.2 | Meaningful sequence | A | Held in part | Tab follows the order the console reads in ([11](../adr/0036-local-web-console.md#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads)). Nothing in the stylesheet reorders what is drawn, so the order read aloud is the order drawn, but no test holds that for text a keyboard does not reach. |
| 1.3.3 | Sensory characteristics | A | Not yet judged | No test reads the console's instructions for words of shape, place or colour. |
| 1.3.4 | Orientation | AA | Met by construction | Nothing in the page, stylesheet or script locks an orientation, and the console is laid out at 320 pixels wide ([7](../adr/0036-local-web-console.md#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide)). |
| 1.3.5 | Identify input purpose | AA | Held | [24](../adr/0036-local-web-console.md#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which). |
| 1.4.1 | Use of colour | A | Held in part | A link among words is marked by more than its colour ([32](../adr/0036-local-web-console.md#amendment-32-2026-12--a-link-among-words-is-marked-by-more-than-its-colour)), and a symbol that carries meaning says it in words ([23](../adr/0036-local-web-console.md#amendment-23-2026-12--a-symbol-that-only-decorates-is-hidden-and-one-that-carries-meaning-says-it-in-words)). Colour on a state's dot, chip or meter is not judged beyond that. |
| 1.4.2 | Audio control | A | Not applicable | The console plays no sound. |
| 1.4.3 | Contrast (minimum) | AA | Held | [2](../adr/0036-local-web-console.md#amendment-2-2026-12--the-consoles-text-stands-out-from-what-is-behind-it). |
| 1.4.4 | Resize text | AA | Held in part | The console is laid out at 320 pixels wide, which is 1 280 pixels at 400% ([7](../adr/0036-local-web-console.md#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide)), and with text spaced out ([9](../adr/0036-local-web-console.md#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room), [13](../adr/0036-local-web-console.md#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room), [14](../adr/0036-local-web-console.md#amendment-14-2026-12--a-long-name-or-path-is-shown-whole), [15](../adr/0036-local-web-console.md#amendment-15-2026-12--a-box-that-scrolls-shows-enough-of-itself-to-read)). Text enlarged on its own, at 200% with the layout left as it is, is not judged. |
| 1.4.5 | Images of text | AA | Met by construction | The console draws no image: every word is text, and its one drawing, the brand mark, is hidden beside the name it stands for. |
| 1.4.10 | Reflow | AA | Held | [7](../adr/0036-local-web-console.md#amendment-7-2026-12--the-console-fits-a-window-320-pixels-wide), [14](../adr/0036-local-web-console.md#amendment-14-2026-12--a-long-name-or-path-is-shown-whole). |
| 1.4.11 | Non-text contrast | AA | Held | [2](../adr/0036-local-web-console.md#amendment-2-2026-12--the-consoles-text-stands-out-from-what-is-behind-it), [3](../adr/0036-local-web-console.md#amendment-3-2026-12--a-field-and-whatever-has-focus-can-be-told-from-what-is-around-it). |
| 1.4.12 | Text spacing | AA | Held | [9](../adr/0036-local-web-console.md#amendment-9-2026-12--nothing-is-lost-when-text-is-given-more-room), [13](../adr/0036-local-web-console.md#amendment-13-2026-12--nothing-is-lost-in-any-dialog-or-wizard-step-when-text-is-given-more-room), [15](../adr/0036-local-web-console.md#amendment-15-2026-12--a-box-that-scrolls-shows-enough-of-itself-to-read). |
| 1.4.13 | Content on hover or focus | AA | Held | [36](../adr/0036-local-web-console.md#amendment-36-2026-12--what-a-pointer-or-focus-shows-covers-nothing-and-stays-until-both-leave). |
| 2.1.1 | Keyboard | A | Held | [4](../adr/0036-local-web-console.md#amendment-4-2026-12--whatever-a-click-does-in-the-console-a-keyboard-can-do). |
| 2.1.2 | No keyboard trap | A | Held | [38](../adr/0036-local-web-console.md#amendment-38-2026-12--every-dialog-can-be-left-from-the-keyboard). |
| 2.1.4 | Character key shortcuts | A | Met by construction | The console's only key handler acts on Enter in the exclusion-rule field. It has no shortcut of a single character. |
| 2.2.1 | Timing adjustable | A | Held | [30](../adr/0036-local-web-console.md#amendment-30-2026-12--a-restore-source-stays-open-while-a-person-is-still-choosing), [31](../adr/0036-local-web-console.md#amendment-31-2026-12--a-toast-stays-until-the-person-lets-it-go), [35](../adr/0036-local-web-console.md#amendment-35-2026-12--a-console-left-open-keeps-its-session-while-its-person-may-come-back). |
| 2.2.2 | Pause, stop, hide | A | Held in part | Nothing moves of itself for more than five seconds ([37](../adr/0036-local-web-console.md#amendment-37-2026-12--nothing-in-the-console-moves-of-itself-for-more-than-five-seconds)). A run's figures update with every poll; whether a person should be able to hold them still is not judged. |
| 2.3.1 | Three flashes or below threshold | A | Met by construction | The only animations are a pressed button's spinner and a toast's rise as it arrives, and nothing flashes. [37](../adr/0036-local-web-console.md#amendment-37-2026-12--nothing-in-the-console-moves-of-itself-for-more-than-five-seconds)'s check lists every animation on a view. |
| 2.4.1 | Bypass blocks | A | Not yet judged | The page has landmarks: the bar, the sections it names, and the main region, whose views are each a named section. It has no link past the bar. Whether the landmarks are enough is not judged. |
| 2.4.2 | Page titled | A | Held | [26](../adr/0036-local-web-console.md#amendment-26-2026-12--the-pages-title-says-which-screen-is-on-show). |
| 2.4.3 | Focus order | A | Held | [8](../adr/0036-local-web-console.md#amendment-8-2026-12--focus-an-action-takes-away-is-given-back), [10](../adr/0036-local-web-console.md#amendment-10-2026-12--focus-inside-a-dialog-stays-inside-it-as-its-screens-change), [11](../adr/0036-local-web-console.md#amendment-11-2026-12--tab-moves-through-the-console-in-the-order-it-reads), [12](../adr/0036-local-web-console.md#amendment-12-2026-12--a-screen-that-gives-way-gives-focus-back-to-the-control-that-opened-it), [34](../adr/0036-local-web-console.md#amendment-34-2026-12--the-folder-picker-keeps-the-keyboards-place-and-says-when-it-is-open). |
| 2.4.4 | Link purpose (in context) | A | Held in part | Every link is named ([1](../adr/0036-local-web-console.md#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named)) by the words it shows ([25](../adr/0036-local-web-console.md#amendment-25-2026-12--a-controls-name-holds-the-words-it-shows)). Whether each name says where its link goes is not judged. |
| 2.4.5 | Multiple ways | AA | Not yet judged | Every view is reached from the bar, which every view shows. Whether a console of seven views needs a second way to them is not judged. |
| 2.4.6 | Headings and labels | AA | Held in part | A label labels its control ([19](../adr/0036-local-web-console.md#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over)), and a field says what it asks for ([24](../adr/0036-local-web-console.md#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which)). Whether headings describe what they head is not judged. |
| 2.4.7 | Focus visible | AA | Held | [3](../adr/0036-local-web-console.md#amendment-3-2026-12--a-field-and-whatever-has-focus-can-be-told-from-what-is-around-it). |
| 2.4.11 | Focus not obscured (minimum) | AA | Held | [6](../adr/0036-local-web-console.md#amendment-6-2026-12--what-the-keyboard-moves-to-is-never-hidden-behind-what-stays-over-the-page), [27](../adr/0036-local-web-console.md#amendment-27-2026-12--a-control-with-focus-is-moved-clear-of-a-toast-that-arrives-over-it). |
| 2.5.1 | Pointer gestures | A | Met by construction | Every action is a single press. The console listens for no path or multi-point gesture. |
| 2.5.2 | Pointer cancellation | A | Met by construction | Every action runs on the click, when the pointer is released, through one listener. Pressing down only notes the time and lets go of the keyboard's place. |
| 2.5.3 | Label in name | A | Held | [25](../adr/0036-local-web-console.md#amendment-25-2026-12--a-controls-name-holds-the-words-it-shows). |
| 2.5.4 | Motion actuation | A | Not applicable | The console reads no device motion. |
| 2.5.7 | Dragging movements | AA | Met by construction | Nothing in the console is dragged. |
| 2.5.8 | Target size (minimum) | AA | Held | [5](../adr/0036-local-web-console.md#amendment-5-2026-12--whatever-a-pointer-acts-on-in-the-console-is-large-enough-to-hit). |
| 3.1.1 | Language of page | A | Held | [26](../adr/0036-local-web-console.md#amendment-26-2026-12--the-pages-title-says-which-screen-is-on-show). |
| 3.1.2 | Language of parts | AA | Met by construction | The console writes in English only. The names and paths it shows are a person's own. |
| 3.2.1 | On focus | A | Held | [28](../adr/0036-local-web-console.md#amendment-28-2026-12--focusing-or-changing-a-control-changes-nothing-else). |
| 3.2.2 | On input | A | Held | [28](../adr/0036-local-web-console.md#amendment-28-2026-12--focusing-or-changing-a-control-changes-nothing-else). |
| 3.2.3 | Consistent navigation | AA | Met by construction | The bar is drawn once, by the page itself, and stays in place for every view. No test holds it. |
| 3.2.4 | Consistent identification | AA | Not yet judged | Whether controls that do the same thing are named the same way across the console is not judged. |
| 3.2.6 | Consistent help | A | Not applicable | The console offers no help mechanism: no contact details, help link or assistant. |
| 3.3.1 | Error identification | A | Held | [18](../adr/0036-local-web-console.md#amendment-18-2026-12--a-refusal-at-sign-in-is-heard-and-the-screen-keeps-what-a-person-types), [21](../adr/0036-local-web-console.md#amendment-21-2026-12--a-field-the-console-refuses-says-so-and-says-why). |
| 3.3.2 | Labels or instructions | A | Held in part | A label labels its control ([19](../adr/0036-local-web-console.md#amendment-19-2026-12--a-group-of-choices-is-named-and-a-label-labels-what-it-stands-over)), and a field says what it asks for ([24](../adr/0036-local-web-console.md#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which)). Whether instructions are given where a field needs them is not judged. |
| 3.3.3 | Error suggestion | AA | Held in part | A field the console refuses says why ([21](../adr/0036-local-web-console.md#amendment-21-2026-12--a-field-the-console-refuses-says-so-and-says-why)). Whether that suggests what to enter instead is not judged. |
| 3.3.4 | Error prevention (legal, financial, data) | AA | Held | [29](../adr/0036-local-web-console.md#amendment-29-2026-12--what-cannot-be-had-back-is-asked-first). |
| 3.3.7 | Redundant entry | A | Held | [33](../adr/0036-local-web-console.md#amendment-33-2026-12--what-a-person-entered-is-there-again-when-they-go-back). |
| 3.3.8 | Accessible authentication (minimum) | AA | Held | [24](../adr/0036-local-web-console.md#amendment-24-2026-12--a-field-that-asks-for-an-account-name-a-password-or-a-passphrase-says-which). |
| 4.1.2 | Name, role, value | A | Held | [1](../adr/0036-local-web-console.md#amendment-1-2026-12--every-control-and-dialog-the-console-shows-is-named), [20](../adr/0036-local-web-console.md#amendment-20-2026-12--where-a-person-is-in-the-console-is-said-as-well-as-shown), [21](../adr/0036-local-web-console.md#amendment-21-2026-12--a-field-the-console-refuses-says-so-and-says-why), [34](../adr/0036-local-web-console.md#amendment-34-2026-12--the-folder-picker-keeps-the-keyboards-place-and-says-when-it-is-open). |
| 4.1.3 | Status messages | AA | Held | [16](../adr/0036-local-web-console.md#amendment-16-2026-12--what-the-console-says-in-answer-to-an-action-is-heard), [17](../adr/0036-local-web-console.md#amendment-17-2026-12--what-the-console-says-as-a-person-types-or-ticks-is-heard-once-as-it-changes), [18](../adr/0036-local-web-console.md#amendment-18-2026-12--a-refusal-at-sign-in-is-heard-and-the-screen-keeps-what-a-person-types). |

## What is left

**For the manual audit**, the 4 criteria not yet judged and the unheld parts of the 9 held in part. Most of these are judgements about words, which a browser cannot make:

- whether a link's name says where it goes (2.4.4);
- whether a heading says what it heads (2.4.6);
- whether instructions are given where a field needs them (3.3.2);
- whether a refusal suggests what to enter instead (3.3.3);
- whether controls that do the same thing are named the same way (3.2.4);
- whether any instruction leans on shape, place or colour (1.3.3).

**That a further automated rule could hold.** Two gaps are structural, and a rule could hold each:

- **Bypass blocks (2.4.1).** The console has landmarks but no link past its bar and no first-level heading. The manual audit should judge whether the landmarks are enough. Adding the heading and the link would settle it either way.
- **Text enlarged on its own (1.4.4).** The reflow rule lays the console out narrow, which a browser's page zoom also does. A browser set to enlarge only its text is a different case, and no rule lays the console out that way.

**That a test could pin.** The 9 criteria met by construction hold only while nothing changes them. A key handler that acts on a single letter, a drag, an orientation lock or an image of text would each go unseen. One test that lists the console's key handlers, its pointer listeners and its images would turn each of those into a rule.

> **Since this review (2026-12):** [ADR-0036 Amendment 39](../adr/0036-local-web-console.md#amendment-39-2026-12--what-the-console-was-found-not-to-do-is-held) holds seven of the nine: character key shortcuts (2.1.4), pointer gestures (2.5.1), pointer cancellation (2.5.2), dragging movements (2.5.7), orientation (1.3.4), images of text (1.4.5) and consistent navigation (3.2.3). The table above is left as the review found it.

> **Since this review (2026-12):** [ADR-0036 Amendment 40](../adr/0036-local-web-console.md#amendment-40-2026-12--a-link-past-the-bar-and-one-first-level-heading) settles bypass blocks (2.4.1): a link past the bar is the first thing Tab reaches on every view, and the brand's name is the page's one first-level heading. Signing in and creating the first account were headed at the second level, and now head at the first.

> **Since this review (2026-12):** [ADR-0036 Amendment 41](../adr/0036-local-web-console.md#amendment-41-2026-12--nothing-is-lost-with-only-the-text-enlarged) lays the console out with only its text enlarged (1.4.4). At twice its size, two boxes sized in pixels around a glyph spilled; they now grow with it, and nothing else in any view, dialog or step of the new-set wizard was lost.

**Not judged anywhere yet.** A run's figures update with every poll (2.2.2). WCAG counts content that updates of itself as moving unless the updating is essential. Whether a person should be able to hold a run's figures still is a decision, not a measurement.

> **Since this review (2026-12):** [ADR-0036 Amendment 42](../adr/0036-local-web-console.md#amendment-42-2026-12--a-person-can-hold-the-consoles-figures-still) takes that decision (2.2.2): a person can hold the console's figures still. A button in the bar stops every poll and progress event from redrawing the page until it is let go.

> **Since this review (2026-12):** [ADR-0036 Amendment 43](../adr/0036-local-web-console.md#amendment-43-2026-12--the-headings-outline-every-dialog-and-every-view-filled) walks the headings' outline (1.3.1) where Amendment 40 left it: every dialog the views open, every step of the new-set wizard and every view filled with sets, snapshots and jobs. Each already kept to it: a dialog leads with its title at the third level, and no level is passed over.

> **Since this review (2026-12):** [ADR-0036 Amendment 44](../adr/0036-local-web-console.md#amendment-44-2026-12--the-audit-walks-what-the-installations-owner-sees) has eighteen of the automated rules walk as the installation's owner, with a replica's claim and re-point to show, so the controls and dialogs only the owner is offered are judged too. Walked that way, a notice carrying more than one control did not fit a window 320 pixels wide (1.4.10), and now does.

> **Since this review (2026-12):** [ADR-0036 Amendment 45](../adr/0036-local-web-console.md#amendment-45-2026-12--the-consoles-words-are-read-in-the-order-they-are-drawn) holds meaningful sequence (1.3.2) for the words a keyboard does not reach: every run of words on show is read in the order it is drawn, in the views, the dialogs and the new-set wizard, at 1 280 and 320 pixels wide. Nothing in the console was found out of order. Whether that order makes sense is left for the manual audit.

> **Since this review (2026-12):** [ADR-0036 Amendment 46](../adr/0036-local-web-console.md#amendment-46-2026-12--the-restore-wizard-is-walked-to-its-result) walks the restore wizard from its passphrase to its result with the rules that judge what is drawn. Walked that way, the plan's and the result's figures did not fit a window 320 pixels wide (1.4.10), and a name or path with nowhere to break ran past the dialog's edge in four of its screens (1.4.10, 1.4.12). Both now fit.

> **Since this review (2026-12):** [ADR-0036 Amendment 47](../adr/0036-local-web-console.md#amendment-47-2026-12--the-restore-wizard-is-read-to-its-result) walks the restore wizard to its result with the rules that judge what is read as well: headings and groups of choices (1.3.1), reading order (1.3.2), tab order (2.4.3), names (4.1.2) and the focus ring (2.4.7). Each passed at every screen.

> **Since this review (2026-12):** [ADR-0036 Amendment 48](../adr/0036-local-web-console.md#amendment-48-2026-12--whatever-the-console-does-it-names-the-same-way-wherever-it-offers-it) judges consistent identification (3.2.4) in part: each action is named one way wherever it is offered, or by the names listed for it with their reasons, and both wizards and the set-up name moving on and back alike. The invite's and the pairing's reports were left by Done and Later, and the restore wizard moved on by Continue; all three now take the console's other names. Whether two actions that do alike are named alike, beyond the steps on and back, is not judged.

> **Since this review (2026-12):** [ADR-0036 Amendment 49](../adr/0036-local-web-console.md#amendment-49-2026-12--an-action-asked-about-first-is-named-by-one-word-from-what-opens-the-asking-to-what-does-it) judges consistent identification (3.2.4) and labels (2.4.6) further, for the actions the console asks about first: the control that opens the asking, its title and the control that does it say one word. A destination's and a set's removal were opened and titled Delete, and the end of a pairing was opened by Unpair…; all three now say the word their other places say. Whether the word is the right one for what the action does is not judged.

> **Since this review (2026-12):** [ADR-0036 Amendment 50](../adr/0036-local-web-console.md#amendment-50-2026-12--what-the-console-says-leans-on-no-sense-alone) judges sensory characteristics (1.3.3) in the places the audit walks: every word of place, colour, shape, size or sound is a sense that points at nothing on the screen, or a pointer that names its target and leads to it as read and as drawn. Three failures said "see the message above" of a toast read last, one warning pointed at consequences below that were not drawn, and one report was said to be above when it is below; all five now lead where they say. Whether an instruction that names its target is clear enough is not judged.

> **Since this review (2026-12):** [ADR-0036 Amendment 51](../adr/0036-local-web-console.md#amendment-51-2026-12--every-view-is-reached-two-ways) judges multiple ways (2.4.5): every view is reached from the bar and from its own address, which the browser keeps. Opened directly, opened before signing in, reloaded, and stepped through with back and forward, each address shows its view. The address works in the tab the console was opened in, and in a copy of it; a fresh tab asks for the service's address first. Whether a view's address serves as a second way is left to the manual audit to confirm; if it does not, a list of the views on the overview is the plain addition.

> **Since this review (2026-12):** [ADR-0036 Amendment 52](../adr/0036-local-web-console.md#amendment-52-2026-12--a-refused-field-says-what-to-enter-instead) judges error suggestion (3.3.3): a field the console refuses says what to enter instead where it knows. A passphrase refused at the gate, at retention and at a deletion says which passphrase it takes; a confirmation that differs says to type the same in both fields; a password that is the installation passphrase says to choose another; and each thing set-up finds against a passphrase says what to change. Nine refusals said only what was wrong, and now say what to do. A refused sign-in suggests nothing, under the criterion's exception for security. What the service says of a set or destination draft it refuses is shown in its own words and not judged here.

> **Since this review (2026-12):** [ADR-0036 Amendment 53](../adr/0036-local-web-console.md#amendment-53-2026-12--a-field-says-what-it-takes-in-words-on-show) judges labels or instructions (3.3.2) where a field needs them: every field on show is named by words that stay on show as a person types, and a field that takes a form a person could not guess (two times, a rate, a size, a percentage, a whole number, days, an address, a pattern) says that form, and what blank means, in its label or the line that describes it. Six fields were named by no words on show (by a placeholder, by a name only a screen reader hears, or by nothing), and eighteen said their form or the meaning of blank only in a placeholder or not at all; each now says it. Whether the words chosen are the clearest is left for the manual audit.

> **Since this review (2026-12):** [ADR-0036 Amendment 54](../adr/0036-local-web-console.md#amendment-54-2026-12--a-state-told-by-colour-is-also-told-in-words) judges use of colour (1.4.1) beyond links and symbols: every element drawn in one of the console's four state colours tells its state in words a person sees and a screen reader speaks, as its family says, and every rule of the stylesheet that draws in a state colour belongs to a family. A step done in each of the three wizards, the passphrase's strength, a draft's defect and its warning, an exclusion and the connection's dot while updates are held were told by colour alone; each is now told in words. Whether the words tell the state well is left for the manual audit.

> **Since this review (2026-12):** [ADR-0036 Amendment 55](../adr/0036-local-web-console.md#amendment-55-2026-12--a-link-says-where-it-goes) judges link purpose (2.4.4): every link on show, and every button drawn as one, is named by words that say where it goes rather than words such as "here" or "more", and no two named alike in the same words around them go to different places. Every link the console shows already did; the rule holds it so. Whether the words chosen say it well is left for the manual audit.

> **Since this review (2026-12):** [ADR-0036 Amendment 56](../adr/0036-local-web-console.md#amendment-56-2026-12--a-heading-says-what-it-heads-and-a-label-tells-its-field-apart) judges headings and labels (2.4.6) further: every heading is named by words that say something alone and heads something, no two at one level beneath the same heading are named alike, and no two fields named alike are left without a named group, dialog, region or row to tell them apart. Two of the Maintenance view's cards asked for a set and a destination in fields named alike, and the restore wizard's folder field was named like the choice beside it; both are told apart now. Whether the words chosen say it well is left for the manual audit.
